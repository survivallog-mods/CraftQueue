using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using GameCore.HotUpdate;
using GameCore.HotUpdate.ReduxUI;
using Vuplex.WebView;

namespace SurvivalLog.CraftQueue;

/// <summary>
/// WebUI 注入与事件桥接：
/// - 主通道：Harmony Prefix 拦截 HandleMessageEmitted 接收 "__CQ__:" 主动消息（ready/ui/cmd）与 Root 重载信号，
///   C#→JS 全部走双参 ExecuteJavaScript(js, null)（type 15），零 type 16、零轮询；
/// - 降级兜底：若主动通知桥安装失败，自动回退 WebUIVm 原生回调与 0.5s ui()/drain() 轮询。
/// </summary>
internal static class QueueUi
{
    private const string CmdType = "CQ_CMD";

    private static readonly ConcurrentQueue<string> _bridgeInbox = new();
    private static IntPtr _lastWebPtr;
    private static WebUIVm _boundVm;
    private static Il2CppSystem.Action<string> _vmCmdCb;
    private static bool _vmBoundEver;
    private static bool _cmdLoggedOnce;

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

    internal static void EnqueueBridgeMessage(string msg)
    {
        if (!string.IsNullOrEmpty(msg)) _bridgeInbox.Enqueue(msg);
    }

    internal static void FastPoll()
    {
        CheckWebViewLifecycle(GetWebView());
        // 工作台打开当帧即向 WebUIVm 原生注册 CQ_CMD 回调（作为降级与兼容通道）
        EnsureVmCallback();
        // 主线程帧级消费收件箱：空时 1 次无锁判断，点击事件与可见态变化当帧立即响应
        DrainBridgeInbox();

        if (UnityEngine.Time.unscaledTime < _nextPoll) return;
        _nextPoll = UnityEngine.Time.unscaledTime + 0.5f;
        try { Poll(); }
        catch (Exception e) { CraftQueuePlugin.Log.LogWarning("[CraftQueue.Ui] 轮询异常: " + e.Message); }
    }

    private static void CheckWebViewLifecycle(IWebView web)
    {
        IntPtr ptr = web != null ? web.Pointer : IntPtr.Zero;
        if (ptr == _lastWebPtr) return;
        _lastWebPtr = ptr;
        _live = false;
        _uiVisible = false;
        _lastSig = "";
        if (ptr != IntPtr.Zero) _nextPoll = 0f;
    }

    private static void EnsureVmCallback()
    {
        try
        {
            if (!BaseSingleton<ReduxUISystem>.IsInstanceCreated) return;
            var layer = BaseSingleton<ReduxUISystem>.Instance?.GetWebUILayer();
            if (layer == null) return;
            if (!layer.GetWebUI(ToolTableStateType, out var vm) || vm == null)
            {
                _boundVm = null;
                return;
            }
            if (ReferenceEquals(vm, _boundVm))
            {
                // 防御 OnClearBinder 后同实例回调被清空
                var map = vm.callbackMap;
                if (map != null && map.ContainsKey(CmdType)) return;
            }

            _vmCmdCb ??= Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Action<string>>(
                new Action<string>(OnVmCommand));
            vm.RegisterCallback(CmdType, _vmCmdCb);
            _boundVm = vm;
            if (!_vmBoundEver)
            {
                _vmBoundEver = true;
                CraftQueuePlugin.Log.LogInfo("[CraftQueue.Ui] 已向 WebUI_ToolTable 原生注册 CQ_CMD 回调（零轮询事件直推）");
            }
        }
        catch (Exception e)
        {
            if (!_vmBoundEver)
                CraftQueuePlugin.Log.LogWarning("[CraftQueue.Ui] WebUIVm 回调注册异常: " + e.Message);
        }
    }

    private static void OnVmCommand(string jsonData)
    {
        if (string.IsNullOrEmpty(jsonData)) return;
        if (!_cmdLoggedOnce)
        {
            _cmdLoggedOnce = true;
            CraftQueuePlugin.Log.LogInfo("[CraftQueue.Ui] 首次收到 CQ_CMD 原生回调");
        }
        _bridgeInbox.Enqueue("cmd:" + jsonData);
    }

    private static void DrainBridgeInbox()
    {
        bool anyMutated = false;
        bool needSnapshot = false;
        int guard = 0;
        while (guard++ < 32 && _bridgeInbox.TryDequeue(out var msg))
        {
            try
            {
                if (msg == "reload")
                {
                    _live = false;
                    _uiVisible = false;
                    _lastSig = "";
                    _nextPoll = 0f;
                    continue;
                }
                if (msg == "ready")
                {
                    _ackCount++;
                    if (_ackCount == 1)
                        CraftQueuePlugin.Log.LogInfo("[CraftQueue.Ui] 首次 JS 注入握手确认: CQ_OK");
                    _live = true;
                    if (_uiVisible) { _lastSig = ""; needSnapshot = true; }
                    continue;
                }
                if (msg.StartsWith("ui:", StringComparison.Ordinal) && msg.Length >= 4)
                {
                    _live = true;
                    bool visible = msg[3] == '2';
                    if (visible != _uiVisible)
                    {
                        _uiVisible = visible;
                        if (visible) { _lastSig = ""; needSnapshot = true; }
                    }
                    continue;
                }
                var json = msg.StartsWith("cmd:", StringComparison.Ordinal) ? msg.Substring(4) : msg;
                var op = ExtractStr(json, "op");
                if (HandleSingleCommand(op, json)) anyMutated = true;
            }
            catch (Exception e)
            {
                CraftQueuePlugin.Log.LogWarning("[CraftQueue.Ui] 事件命令处理异常: " + e.Message);
            }
        }
        if (anyMutated || needSnapshot) PushSnapshotNow();
    }

    private static void Poll()
    {
        var web = GetWebView();
        if (web == null) return;
        if (_bootstrap == null && !_bootstrapFailed) _bootstrap = ReadBootstrap();
        if (_bootstrap == null) { _bootstrapFailed = true; return; }

        if (QueueMessageBridge.Installed)
        {
            if (!_live)
            {
                var boot = _bootstrap.TrimEnd(';', ' ', '\r', '\n', '\t');
                Exec(web, "window.__CQ_MSG_BRIDGE__=1;window.__CQ_BRIDGE__=1;if(!window.__CQ__){" + boot + "}if(window.__CQ__&&window.__CQ__._notifyReady)window.__CQ__._notifyReady();");
            }
        }
        else
        {
            // 仅当主动桥未安装且原生回调从未成功绑定时才走 0.5s drain 兜底
            if (!_vmBoundEver)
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
                var boot = _bootstrap.TrimEnd(';', ' ', '\r', '\n', '\t');
                try { web.ExecuteJavaScript("(window.__CQ_BRIDGE__=1,(window.__CQ__||(" + boot + ")),window.__CQ__?'CQ_OK':'CQ_BAD')", Ack); } catch { }
            }
        }

        WatchStateProps();

        if (!_uiVisible) return;
        var sig = BuildSnapshotSig();
        if (sig == _lastSig) return;
        _lastSig = sig;
        var snap = QueueState.SnapshotJson();
        QueueState.JustFinishedTaskId = 0;
        Exec(web, "window.__CQ__&&__CQ__.setData(" + QuoteJs(snap) + ")");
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
            Exec(web, "window.__CQ__&&__CQ__.setPreview&&__CQ__.setPreview(" + QuoteJs(previewJson) + ")");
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
            if (st.IsCrafting != null) st.IsCrafting.Value = false;
            if (st.ResultShow != null) st.ResultShow.Value = false;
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
            Exec(web, "window.__CQ__&&__CQ__.setData(" + QuoteJs(snap) + ")");
        }
        catch { }
    }

    private static void Exec(IWebView web, string js)
    {
        if (web == null) return;
        try { web.ExecuteJavaScript(js, null); }
        catch (Exception e) { CraftQueuePlugin.Log.LogWarning("[CraftQueue.Ui] ExecuteJavaScript 异常: " + e.Message); }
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
            var plan = ReadResource(asm, prefix + "queueui.plan.js");
            var picker = ReadResource(asm, prefix + "queueui.picker.js");
            if (string.IsNullOrEmpty(picker)) return page;
            var body = page.Trim()
                + (string.IsNullOrEmpty(plan) ? "" : "\n" + plan.Trim())
                + "\n" + picker.Trim();
            return "(function(){" + body + "})()";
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
