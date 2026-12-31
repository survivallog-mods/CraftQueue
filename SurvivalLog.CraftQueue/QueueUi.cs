using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using GameCore.HotUpdate;
using GameCore.HotUpdate.ReduxUI;
using HarmonyLib;
using Vuplex.WebView;

namespace SurvivalLog.CraftQueue;

/// <summary>
/// WebUI 注入与事件桥接：
/// - 主通道：Harmony Prefix 拦截 WebUILayer.OnMessageFromJS（RVA 0x459AC30，事件委托不可内联），
///   截获 ToolTable 发出的 CQ_CMD（协议 3\x1E...\x1ECQ_CMD\x1Ejson），零轮询直达主线程消费；
/// - 降级兜底：若桥接 Hook 异常未装上，自动回退原有 0.5s window.__CQ__.drain()；
/// - 单参 ExecuteJavaScript 在本机 Vuplex 下静默丢弃，所有推送必须走带回调重载。
/// </summary>
internal static class QueueUi
{
    private const string CmdMarker = "\x1ECQ_CMD\x1E";

    private static readonly ConcurrentQueue<string> _bridgeInbox = new();
    private static bool _bridgeInstalled;
    private static string _bootstrap;
    private static bool _bootstrapFailed;
    private static float _nextPoll;
    private static string _lastSig = "";
    private static Il2CppSystem.Action<string> _ackCb;
    private static Il2CppSystem.Action<string> _drainCb;
    private static Il2CppSystem.Action<string> _probeCb;
    private static bool _live;
    private static bool _uiVisible;
    private static int _ackCount;

    internal static readonly Il2CppSystem.Type ToolTableStateType =
        Il2CppInterop.Runtime.Il2CppType.From(typeof(WebUI_ToolTable));

    private static Il2CppSystem.Action<string> Ack =>
        _ackCb ??= Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Action<string>>(
            new Action<string>(r =>
            {
                _ackCount++;
                if (_ackCount == 1)
                    CraftQueuePlugin.Log.LogInfo("[CraftQueue.Ui] 首次 JS 注入回执: " +
                        (string.IsNullOrEmpty(r) ? "(空)" : r));
                if (r == "CQ_OK") _live = true;
            }));

    /// <summary>挂接 WebUILayer.OnMessageFromJS 截获 CQ_CMD，实现零轮询事件直推。</summary>
    internal static void InstallBridge()
    {
        if (_bridgeInstalled) return;
        try
        {
            var target = AccessTools.Method(
                typeof(WebUILayer),
                "OnMessageFromJS",
                new[] { typeof(Il2CppSystem.Object), typeof(EventArgs<string>) });
            if (target == null)
            {
                CraftQueuePlugin.Log.LogWarning("[CraftQueue.Ui] OnMessageFromJS 未找到，命令通道自动降级为 0.5s drain");
                return;
            }
            var h = new Harmony("com.local.survivallog.craftqueue.uibridge");
            h.Patch(target, prefix: new HarmonyMethod(typeof(QueueUi), nameof(OnMessageFromJsPrefix)));
            _bridgeInstalled = true;
            CraftQueuePlugin.Log.LogInfo("[CraftQueue.Ui] 零轮询事件桥接已装上（WebUILayer.OnMessageFromJS）");
        }
        catch (Exception e)
        {
            CraftQueuePlugin.Log.LogWarning("[CraftQueue.Ui] 事件桥接安装异常（降级 drain）: " + e.Message);
        }
    }

    private static bool OnMessageFromJsPrefix(Il2CppSystem.Object sender, EventArgs<string> eventArgs)
    {
        try
        {
            var raw = eventArgs?.Value;
            if (string.IsNullOrEmpty(raw)) return true;
            int idx = raw.IndexOf(CmdMarker, StringComparison.Ordinal);
            if (idx < 0) return true;
            var json = raw.Substring(idx + CmdMarker.Length);
            if (!string.IsNullOrEmpty(json)) _bridgeInbox.Enqueue(json);
            return false;
        }
        catch { return true; }
    }

    internal static void FastPoll()
    {
        // 主通道收件箱帧级消费：空时 1 次无锁判断，有点击指令时当帧主线程立刻执行（零轮询）
        DrainBridgeInbox();

        if (UnityEngine.Time.unscaledTime < _nextPoll) return;
        _nextPoll = UnityEngine.Time.unscaledTime + 0.5f;
        try { Poll(); }
        catch (Exception e) { CraftQueuePlugin.Log.LogWarning("[CraftQueue.Ui] 轮询异常: " + e.Message); }
    }

    private static void DrainBridgeInbox()
    {
        bool anyMutated = false;
        int guard = 0;
        while (guard++ < 16 && _bridgeInbox.TryDequeue(out var json))
        {
            try
            {
                var op = ExtractStr(json, "op");
                if (HandleSingleCommand(op, json)) anyMutated = true;
            }
            catch (Exception e)
            {
                CraftQueuePlugin.Log.LogWarning("[CraftQueue.Ui] 事件命令处理异常: " + e.Message);
            }
        }
        if (anyMutated) PushSnapshotNow();
    }

    private static void Poll()
    {
        var web = GetWebView();
        if (web == null) return;
        if (_bootstrap == null && !_bootstrapFailed) _bootstrap = ReadBootstrap();
        if (_bootstrap == null) { _bootstrapFailed = true; return; }

        // 仅当事件直推桥未装上时才走 0.5s drain 降级兜底
        if (!_bridgeInstalled)
        {
            if (_drainCb == null)
                _drainCb = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Action<string>>(
                    new Action<string>(OnDrain));
            try { web.ExecuteJavaScript("window.__CQ__&&__CQ__.drain()", _drainCb); } catch { }
        }

        if (_live)
        {
            if (_probeCb == null)
                _probeCb = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Action<string>>(
                    new Action<string>(r =>
                    {
                        if (r != "2" && r != "1") { _live = false; return; }
                        bool visible = r == "2";
                        if (visible != _uiVisible)
                        {
                            _uiVisible = visible;
                            if (visible) _lastSig = "";
                        }
                    }));
            try { web.ExecuteJavaScript("window.__CQ__?__CQ__.ui():0", _probeCb); } catch { _live = false; }
        }
        else
        {
            var bridgeFlag = _bridgeInstalled ? "window.__CQ_BRIDGE__=1," : "window.__CQ_BRIDGE__=0,";
            var boot = _bootstrap.TrimEnd(';', ' ', '\r', '\n', '\t');
            try { web.ExecuteJavaScript("(" + bridgeFlag + "(window.__CQ__||(" + boot + ")),window.__CQ__?'CQ_OK':'CQ_BAD')", Ack); } catch { }
        }

        WatchStateProps();

        if (!_uiVisible) return;
        var sig = BuildSnapshotSig();
        if (sig == _lastSig) return;
        _lastSig = sig;
        var snap = QueueState.SnapshotJson();
        QueueState.JustFinishedTaskId = 0;
        web.ExecuteJavaScript("window.__CQ__&&__CQ__.setData(" + QuoteJs(snap) + ")", Ack);
    }

    private static string BuildSnapshotSig()
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder(128);
        sb.Append(QueueState.Stamina.ToString("F1", inv)).Append('|')
          .Append(QueueState.CanMake).Append('|')
          .Append(QueueState.StaminaPaused).Append('|')
          .Append(QueueState.DrawerUsed).Append('|')
          .Append(QueueState.DrawerCap).Append('|')
          .Append(QueueState.JustFinishedTaskId).Append('|')
          .Append(QueueState.MakingDuration.ToString("F1", inv)).Append('|');
        for (int i = 0; i < QueueState.Tasks.Count; i++)
        {
            var tk = QueueState.Tasks[i];
            sb.Append(tk.TaskId).Append(':').Append(tk.BatchId).Append(':')
              .Append((int)tk.Status).Append(':').Append(tk.Left).Append(':')
              .Append(QueueState.HasBlockedPredecessorInBatch(tk) ? '1' : '0').Append(';');
        }
        return sb.ToString();
    }

    /// <summary>降级 drain 通道命令消费。</summary>
    private static void OnDrain(string result)
    {
        try
        {
            if (string.IsNullOrEmpty(result) || result == "[]" || result == "\"\"") return;
            var cmds = ParseCommands(result);
            bool anyMutated = false;
            foreach (var (op, seg) in cmds)
                if (HandleSingleCommand(op, seg)) anyMutated = true;
            if (anyMutated) PushSnapshotNow();
        }
        catch (Exception e) { CraftQueuePlugin.Log.LogWarning("[CraftQueue.Ui] 命令解析异常: " + e.Message + " raw=" + result); }
    }

    /// <summary>执行单条前端指令；返回 true 表示队列状态有变更需要立即回推快照。</summary>
    private static bool HandleSingleCommand(string op, string seg)
    {
        if (op == "preview")
        {
            int reqId = ExtractInt(seg, "reqId");
            var key = ExtractStr(seg, "key");
            var previewJson = RecipePlanner.BuildPreviewJson(reqId, key);
            PushPreview(previewJson);
            return false;
        }
        if (op == "enqueueTree" || op == "enqueue")
        {
            int qty = ExtractInt(seg, "qty");
            var key = ExtractStr(seg, "key");
            int count = qty <= 0 ? 1 : qty;
            if (QueueRunner.EnqueueTree(key, count, out var added, out var targetName, out var failMsg))
            {
                var msg = added > 1
                    ? $"已一键入队 {added} 项任务（目标：{targetName}×{count}）"
                    : $"已加入制作队列：{targetName}×{count}（材料留在原处，已记账）";
                Ac_PopText_AddPopText.SendAction(msg);
            }
            else
            {
                CraftQueuePlugin.Log.LogWarning("[CraftQueue.Ui] 入队失败: " + failMsg);
                Ac_PopText_AddPopText.SendAction("入队失败：" + failMsg);
            }
            return true;
        }
        if (op == "cancel")
        {
            int id = ExtractInt(seg, "id");
            if (id > 0) QueueRunner.Cancel(id, out _);
            return true;
        }
        if (op == "cancelBatch")
        {
            int batchId = ExtractInt(seg, "batchId");
            if (batchId > 0 && QueueRunner.CancelBatch(batchId, out var removed, out _))
                Ac_PopText_AddPopText.SendAction($"已取消整批任务（共 {removed} 项）");
            return true;
        }
        return false;
    }

    internal static void PushPreview(string previewJson)
    {
        try
        {
            var web = GetWebView();
            if (web == null || string.IsNullOrEmpty(previewJson)) return;
            web.ExecuteJavaScript("window.__CQ__&&__CQ__.setPreview&&__CQ__.setPreview(" + QuoteJs(previewJson) + ")", Ack);
        }
        catch (Exception e)
        {
            CraftQueuePlugin.Log.LogWarning("[CraftQueue.Ui] 预览回推异常: " + e.Message);
        }
    }

    private static List<(string op, string seg)> ParseCommands(string json)
    {
        var list = new List<(string, string)>();
        int i = 0;
        while (i < json.Length)
        {
            int op = json.IndexOf("\"op\"", i, StringComparison.Ordinal);
            if (op < 0) break;
            int q1 = json.IndexOf('"', op + 4);
            int q2 = q1 >= 0 ? json.IndexOf('"', q1 + 1) : -1;
            if (q2 < 0) break;
            var name = json.Substring(q1 + 1, q2 - q1 - 1);
            int end = json.IndexOf('}', q2);
            if (end < 0) end = json.Length - 1;
            var seg = json.Substring(op, end - op);
            list.Add((name, seg));
            i = end;
        }
        return list;
    }

    private static string ExtractStr(string json, string field)
    {
        var tag = "\"" + field + "\"";
        int p = json.IndexOf(tag, StringComparison.Ordinal);
        if (p < 0) return "";
        int c = json.IndexOf(':', p + tag.Length);
        if (c < 0) return "";
        int q1 = json.IndexOf('"', c + 1);
        if (q1 < 0) return "";
        int q2 = json.IndexOf('"', q1 + 1);
        if (q2 < 0) return "";
        return json.Substring(q1 + 1, q2 - q1 - 1);
    }

    private static IWebView GetWebView()
    {
        try
        {
            if (!BaseSingleton<ReduxUISystem>.IsInstanceCreated) return null;
            var rus = BaseSingleton<ReduxUISystem>.Instance;
            var layer = rus?.GetWebUILayer();
            return layer?.canvasWebViewPrefab?.WebView;
        }
        catch { return null; }
    }

    internal static State_Web_ToolTable ToolTableStatePublic() => ToolTableState();

    private static State_Web_ToolTable _watchedState;
    private static readonly List<Il2CppSystem.IDisposable> _subs = new();

    private static void WatchStateProps()
    {
        try
        {
            var st = ToolTableState();
            if (st == null)
            {
                if (_watchedState != null) { foreach (var d in _subs) d?.Dispose(); _subs.Clear(); _watchedState = null; }
                return;
            }
            if (ReferenceEquals(st, _watchedState)) return;
            foreach (var d in _subs) d?.Dispose();
            _subs.Clear();
            _watchedState = st;
            var cb = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Action<bool>>(
                new Action<bool>(v => { if (v) OnOfficialPopupSwitch(); }));
            Il2CppSystem.IDisposable d1 = null, d2 = null;
            try { if (st.IsCrafting != null) d1 = R3.ObservableSubscribeExtensions.Subscribe<bool>(st.IsCrafting, cb); }
            catch (Exception e) { CraftQueuePlugin.Log.LogWarning("[CraftQueue.Ui] IsCrafting 订阅失败: " + e.Message); }
            try { if (st.ResultShow != null) d2 = R3.ObservableSubscribeExtensions.Subscribe<bool>(st.ResultShow, cb); }
            catch (Exception e) { CraftQueuePlugin.Log.LogWarning("[CraftQueue.Ui] ResultShow 订阅失败: " + e.Message); }
            if (d1 != null) _subs.Add(d1);
            if (d2 != null) _subs.Add(d2);
        }
        catch (Exception e) { CraftQueuePlugin.Log.LogWarning("[CraftQueue.Ui] 弹窗订阅异常: " + e.Message); }
    }

    private static void OnOfficialPopupSwitch()
    {
        try
        {
            bool qActive = QueueState.JustDoneAt > 0 && UnityEngine.Time.unscaledTime - QueueState.JustDoneAt < 3f;
            for (int i = 0; i < QueueState.Tasks.Count; i++)
                if (QueueState.Tasks[i].Status == TaskStatus.Dispatched) { qActive = true; break; }
            if (!qActive) return;
            var st = _watchedState;
            if (st == null) return;
            var world = BaseSingleton<GameCore.HotUpdate.Battle.Logic.BattleLogicWorld>.Instance;
            var ttm = world?._ToolTableManager;
            if (ttm == null) return;
            var cur = ttm.GetToolTableState(st.CurrentFurnitureId);
            if (cur == HandMadeState.Making || cur == HandMadeState.WaitingReceive || cur == HandMadeState.NoReceive)
                return;
            st.IsCrafting.Value = false;
            st.ResultShow.Value = false;
            st.HandMadeState = HandMadeState.Idle;
            CraftQueuePlugin.Log.LogInfo("[CraftQueue.Ui] 队列弹窗已在推送层掐断");
        }
        catch (Exception e) { CraftQueuePlugin.Log.LogWarning("[CraftQueue.Ui] 弹窗拦截异常: " + e.Message); }
    }

    private static State_Web_ToolTable ToolTableState()
    {
        try
        {
            if (!BaseSingleton<ReduxUISystem>.IsInstanceCreated) return null;
            var rus = BaseSingleton<ReduxUISystem>.Instance;
            return rus.GetStateByUI(ToolTableStateType)?.TryCast<State_Web_ToolTable>();
        }
        catch { return null; }
    }

    internal static long CurrentToolTableFurnitureId()
    {
        try { return ToolTableState()?.CurrentFurnitureId ?? 0; } catch { return 0; }
    }

    internal static void PushSnapshotNow()
    {
        try
        {
            var web = GetWebView();
            if (web == null || !_uiVisible) return;
            var snap = QueueState.SnapshotJson();
            _lastSig = BuildSnapshotSig();
            QueueState.JustFinishedTaskId = 0;
            web.ExecuteJavaScript("window.__CQ__&&__CQ__.setData(" + QuoteJs(snap) + ")", Ack);
        }
        catch { }
    }

    internal static int ExtractInt(string json, string field)
    {
        var tag = "\"" + field + "\"";
        int p = json.IndexOf(tag, StringComparison.Ordinal);
        if (p < 0) return 0;
        int c = json.IndexOf(':', p + tag.Length);
        if (c < 0) return 0;
        int s = c + 1;
        while (s < json.Length && (char.IsWhiteSpace(json[s]) || json[s] == '"')) s++;
        int v = 0; bool any = false;
        while (s < json.Length && char.IsDigit(json[s])) { v = v * 10 + (json[s] - '0'); s++; any = true; }
        return any ? v : 0;
    }

    private static string QuoteJs(string s)
    {
        var sb = new StringBuilder(s.Length + 8);
        sb.Append('"');
        foreach (var ch in s)
        {
            switch (ch)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                default: sb.Append(ch); break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }

    private static string ReadBootstrap()
    {
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            var prefix = asm.GetName().Name + ".";
            var page = ReadResource(asm, prefix + "queueui.page.js");
            if (string.IsNullOrEmpty(page)) return null;
            var picker = ReadResource(asm, prefix + "queueui.picker.js");
            if (string.IsNullOrEmpty(picker)) return page;
            return "(function(){" + page.Trim() + "\n" + picker.Trim() + "})()";
        }
        catch (Exception e)
        {
            CraftQueuePlugin.Log.LogWarning("[CraftQueue.Ui] JS 资源读取失败: " + e.Message);
            return null;
        }
    }

    private static string ReadResource(Assembly asm, string fullName)
    {
        using var stream = asm.GetManifestResourceStream(fullName);
        if (stream == null) return null;
        using var sr = new StreamReader(stream);
        return sr.ReadToEnd();
    }
}
