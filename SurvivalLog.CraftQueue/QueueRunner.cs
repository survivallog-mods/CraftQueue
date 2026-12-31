using System;
using System.Collections.Generic;
using System.Linq;
using GameCore.HotUpdate;
using GameCore.HotUpdate.Battle.Logic;
using GameCore.HotUpdate.ReduxUI;

namespace SurvivalLog.CraftQueue;

/// <summary>
/// 串行队列 runner：0.5s 节流轮询，一次派发一件。
/// 入队仅原地记账不搬进抽屉；派发时按需现场选料（大堆自动临拆独立占格），
/// 完工通过 ProductCollector 归置成品并经 CraftConsumeGuard 防误吞整堆。
/// </summary>
internal static class QueueRunner
{
    private const float RecoverRetrySeconds = 2f;

    private static float _nextPoll;
    private static float _lastPauseProbe = -999f;
    private static float _resumeAt;
    private static float _lastQueueActivityAt = -999f;
    private static Dictionary<long, long> _preProductIds;
    private static long _busyFurnId;
    private static int _dispatchTick;
    private static bool _everMaking;
    private static BattleLogicWorld _worldRef;
    private static readonly Dictionary<int, float> _retryAt = new();

    /// <summary>帧入口：同帧抵消官方完成冻结 + 帧级完成检测 + 0.5s 节流轮询。</summary>
    internal static void FastPoll()
    {
        try
        {
            for (int i = 0; i < QueueState.Tasks.Count; i++)
                if (QueueState.Tasks[i].Status == TaskStatus.Dispatched)
                {
                    _lastQueueActivityAt = UnityEngine.Time.unscaledTime;
                    break;
                }
        }
        catch { }

        WorkbenchOps.NeutralizePauseTick(_lastQueueActivityAt);

        if (_busyFurnId != 0)
        {
            if (UnityEngine.Time.unscaledTime - _lastPauseProbe > 2f)
            {
                _lastPauseProbe = UnityEngine.Time.unscaledTime;
                try { CraftQueuePlugin.Log.LogWarning($"[CraftQueue.Runner][探针2] 制作中：IsPause={WorkbenchOps.World()?.IsPause} timeScale={UnityEngine.Time.timeScale}"); } catch { }
            }
            try
            {
                var busy = QueueState.Tasks.FirstOrDefault(t => t.Status == TaskStatus.Dispatched);
                if (busy != null)
                {
                    var st = WorkbenchOps.TTM().GetToolTableState(_busyFurnId);
                    if (st != HandMadeState.Making && st != HandMadeState.Idle)
                    {
                        var sw0 = System.Diagnostics.Stopwatch.StartNew();
                        Poll();
                        sw0.Stop();
                        CraftQueuePlugin.Log.LogInfo($"[CraftQueue.Runner][探针] 完成帧：mod 收尾 {sw0.ElapsedMilliseconds}ms，本帧 dt={UnityEngine.Time.unscaledDeltaTime * 1000f:F0}ms");
                        return;
                    }
                }
            }
            catch { }
        }

        if (UnityEngine.Time.unscaledTime < _nextPoll) return;
        _nextPoll = UnityEngine.Time.unscaledTime + 0.5f;
        try { Poll(); }
        catch (Exception e) { CraftQueuePlugin.Log.LogWarning("[CraftQueue.Runner] 轮询异常: " + e.Message); }
    }

    private static void Poll()
    {
        var world = WorkbenchOps.World();
        if (world == null) return;
        if (!ReferenceEquals(world, _worldRef))
        {
            _worldRef = world;
            if (QueueState.Tasks.Count > 0 || _busyFurnId != 0)
                CraftQueuePlugin.Log.LogInfo("[CraftQueue.Runner] 世界重建：队列与账本清空（材料留在原处）");
            QueueState.ClearAll();
            MaterialPicker.ResetCache();
            CraftConsumeGuard.ClearActive();
            _retryAt.Clear();
            _busyFurnId = 0;
            _everMaking = false;
        }
        WorkbenchOps.RefreshRuntimeFields();

        var busy = QueueState.Tasks.FirstOrDefault(t => t.Status == TaskStatus.Dispatched);
        if (busy != null)
        {
            CollectIfFinished(busy);
            return;
        }
        if (_busyFurnId != 0) return;

        if (QueueState.StaminaPaused)
        {
            TryRecoverStamina();
            return;
        }

        TryRecoverAllBlocked();

        if (UnityEngine.Time.unscaledTime < _resumeAt) return;
        var next = QueueState.Tasks.FirstOrDefault(t => t.Status == TaskStatus.Queued);
        if (next != null)
        {
            TryDispatch(next);
            if (next.Status == TaskStatus.Queued && UnityEngine.Time.unscaledTime >= _resumeAt)
            {
                next.Status = TaskStatus.Blocked;
                next.BlockedReason = "无可用制作台（需要同型号或有储物格的空闲工作台）";
                QueueState.SyncReservedCounts();
            }
        }
    }

    // ── 入队（QueueUi 调，零搬运原地记账）─────────────────────────────

    internal static bool Enqueue(int qty, string recipeKey, out string failMsg)
    {
        failMsg = "";
        qty = Math.Clamp(qty, 1, 99);
        var im = WorkbenchOps.IM();
        var cm = WorkbenchOps.CM();
        long benchOwner = CraftGate.BenchOwner();
        if (benchOwner == 0) { failMsg = "工作台未打开"; return false; }

        Il2CppSystem.Collections.Generic.List<ItemData> bench = null;
        try { bench = im.GetItemDataList(benchOwner); } catch { }

        Config_ProductionList benchCfg = null;
        var matIds = new Il2CppSystem.Collections.Generic.List<int>();
        if (bench != null)
        {
            for (int i = 0; i < bench.Count; i++)
            {
                int cid = 0, cnt = 0;
                try { cid = bench[i].ItemConfigId; cnt = bench[i].ItemCount; } catch { continue; }
                for (int k = 0; k < cnt; k++) matIds.Add(cid);
            }
        }
        if (matIds.Count > 0)
        {
            try { benchCfg = cm.GetProductionByMaterials(matIds)?.Item1; } catch { }
        }

        int keyRecipeId = string.IsNullOrEmpty(recipeKey) ? 0 : CraftGate.ResolveRecipe(recipeKey);
        bool benchMatches = benchCfg != null && (keyRecipeId <= 0 || benchCfg.ID == keyRecipeId);
        Config_ProductionList cfg;
        if (benchMatches)
        {
            cfg = benchCfg;
        }
        else
        {
            if (keyRecipeId <= 0)
            {
                failMsg = matIds.Count > 0 ? "台面上的材料不构成配方" : "请先在制造笔记选择配方";
                return false;
            }
            cfg = MaterialPicker.ProductionCfg(keyRecipeId);
        }

        if (cfg?.MaterialList == null) { failMsg = "配方不可用"; return false; }

        // 原地核算余量：台面恰好是本配方时把台面料计入可用量，核算通过后用官方清空归还原容器
        long extraOwner = benchMatches ? benchOwner : 0;
        if (!MaterialPicker.CanEnqueue(cfg.MaterialList, qty, extraOwner, out var unit, out var pf, out var lackIds))
        {
            failMsg = pf switch
            {
                PickFail.Shortage => lackIds.Count > 0
                    ? $"材料不足（需 {qty} 份，缺：{string.Join("、", lackIds.Select(MaterialPicker.ItemName))}）"
                    : $"材料不足（需 {qty} 份）",
                PickFail.Variant => "含染料变体的配方暂不支持队列",
                _ => "配方不可用",
            };
            return false;
        }

        if (benchMatches)
        {
            try { Ac_ToolTable_ClearWorkbench.SendAction(); }
            catch (Exception e) { CraftQueuePlugin.Log.LogWarning("[CraftQueue.Runner] 归还台面材料异常: " + e.Message); }
        }

        string name = ""; int icon = 0; bool isFurn = false;
        try
        {
            var pid = cfg.ProductID != null && cfg.ProductID.Count > 0 ? cfg.ProductID[0] : 0;
            if (pid > 0)
            {
                icon = pid;
                isFurn = ToolTableManager.IsFurniturePackageItem(pid);
                var item = cm.Get_Config_Item(pid);
                if (item != null)
                {
                    name = item.ItemName_Local;
                    if (string.IsNullOrEmpty(name)) name = item.ItemName;
                }
            }
        }
        catch { }

        var t = new CraftTask
        {
            RecipeKey = "cfg:" + cfg.ID,
            ProductName = string.IsNullOrEmpty(name) ? "配方" : name,
            ProductIconId = icon,
            Left = qty,
            Total = qty,
            IsFurniture = isFurn,
            Status = TaskStatus.Queued,
        };
        foreach (var kv in unit) t.UnitMaterials[kv.Key] = kv.Value;

        QueueState.Add(t);
        QueueState.SyncReservedCounts();
        CraftQueuePlugin.Log.LogInfo($"[CraftQueue.Runner] 入队 #{t.TaskId} {t.ProductName}×{qty}（原地记账，未搬入抽屉）");
        return true;
    }

    // ── 取消（QueueUi 调）────────────────────────────────────────────

    internal static bool Cancel(int taskId, out string failMsg)
    {
        failMsg = "";
        var t = QueueState.Find(taskId);
        if (t == null) { failMsg = "任务不存在"; return false; }
        if (t.Status == TaskStatus.Dispatched)
        {
            var furn = _busyFurnId;
            try { WorkbenchOps.TTM()?.ForceEndProduction(furn); } catch { }
            WorkbenchOps.ResetFurnState(furn);
            CraftConsumeGuard.ClearActive();
            ItemSplitOps.RollbackSplits(WorkbenchOps.IM(), t.SplitRecords);
            t.CurrentIds.Clear();
            t.CurrentExpectedCounts.Clear();
            _busyFurnId = 0;
            _everMaking = false;
            CraftQueuePlugin.Log.LogInfo($"[CraftQueue.Runner] 取消制作中 #{t.TaskId}（ForceEnd+复位+临拆回滚）");
        }
        _retryAt.Remove(taskId);
        QueueState.Remove(taskId);
        return true;
    }

    // ── 派发（现场取料 + 按需临拆）────────────────────────────────────

    private static void TryDispatch(CraftTask t)
    {
        var furn = WorkbenchOps.FindIdleTable();
        if (furn == 0) return;

        if (!MaterialPicker.AcquireForDispatch(
                t.UnitMaterials, furn, null, out var ids, out var expected, out var splits, out var pf))
        {
            t.Status = TaskStatus.Blocked;
            t.BlockedReason = pf == PickFail.NoSpace ? "容器无空格拆分堆叠材料" : "材料不足";
            _retryAt[t.TaskId] = UnityEngine.Time.unscaledTime;
            QueueState.SyncReservedCounts();
            CraftQueuePlugin.Log.LogInfo($"[CraftQueue.Runner] #{t.TaskId} 开工取料失败（{t.BlockedReason}）→ Blocked");
            return;
        }

        t.CurrentIds.Clear();
        t.CurrentIds.AddRange(ids);
        t.CurrentExpectedCounts.Clear();
        foreach (var kv in expected) t.CurrentExpectedCounts[kv.Key] = kv.Value;
        t.SplitRecords.Clear();
        t.SplitRecords.AddRange(splits);

        CraftConsumeGuard.SetActive(furn, t.CurrentExpectedCounts);
        WorkbenchOps.TTM().StartProduction(furn, ToIl2Cpp(ids));
        _busyFurnId = furn;
        _dispatchTick = 0;
        _everMaking = false;
        _lastQueueActivityAt = UnityEngine.Time.unscaledTime;
        _preProductIds = t.ProductIconId > 0 ? ProductCollector.ScanProductIds(t.ProductIconId, furn) : null;
        t.Status = TaskStatus.Dispatched;
        CraftQueuePlugin.Log.LogInfo(
            $"[CraftQueue.Runner] 派发 #{t.TaskId} {t.ProductName}（选 {ids.Count} 格，临拆 {splits.Count} 格）→ 家具 0x{furn:X}");
    }

    // ── 收尾 ─────────────────────────────────────────────────────────

    private static void CollectIfFinished(CraftTask t)
    {
        var ttm = WorkbenchOps.TTM();
        var state = ttm.GetToolTableState(_busyFurnId);
        if (state == HandMadeState.Making)
        {
            _everMaking = true;
            return;
        }

        if (state == HandMadeState.Idle)
        {
            if (!_everMaking)
            {
                _dispatchTick++;
                if (_dispatchTick < 2) return;
            }
            CraftConsumeGuard.ClearActive();
            ItemSplitOps.RollbackSplits(WorkbenchOps.IM(), t.SplitRecords);
            t.CurrentIds.Clear();
            t.CurrentExpectedCounts.Clear();
            bool wasMaking = _everMaking;
            _busyFurnId = 0;
            _everMaking = false;

            if (wasMaking)
            {
                // 制作曾进入 Making 后被官方写回 Idle（TryCreateItem 中途查不到材料或配方变动，未扣料未产出）：不扣 Left，等待重取
                t.Status = TaskStatus.Blocked;
                t.BlockedReason = "制作中断：材料在制作中变动";
                _retryAt[t.TaskId] = UnityEngine.Time.unscaledTime;
                QueueState.SyncReservedCounts();
                CraftQueuePlugin.Log.LogWarning($"[CraftQueue.Runner] #{t.TaskId} 制作中途材料变动回 Idle，不扣件数，等待重取");
                return;
            }

            ttm.GetCraftStamina(out var cur, out var req);
            if (cur < req)
            {
                QueueState.StaminaPaused = true;
                t.Status = TaskStatus.Queued;
                CraftQueuePlugin.Log.LogInfo("[CraftQueue.Runner] 精力不足，整队挂起（临拆材料已退回原堆）");
            }
            else
            {
                t.Status = TaskStatus.Blocked;
                t.BlockedReason = "启动制作被拒（材料校验失败）";
                QueueState.SyncReservedCounts();
            }
            return;
        }

        var furn = _busyFurnId;
        CraftConsumeGuard.ClearActive();
        bool bad = state == HandMadeState.NoReceive;

        var sw = System.Diagnostics.Stopwatch.StartNew();
        WorkbenchOps.ResetFurnState(furn);
        if (sw.ElapsedMilliseconds > 300) CraftQueuePlugin.Log.LogWarning($"[CraftQueue.Runner] 收尾耗时 复位={sw.ElapsedMilliseconds}ms");

        var swp = System.Diagnostics.Stopwatch.StartNew();
        try { ProductCollector.Collect(t, furn, _preProductIds); }
        catch (Exception e) { CraftQueuePlugin.Log.LogWarning("[CraftQueue.Runner] 收尾异常: " + e.Message); }
        if (swp.ElapsedMilliseconds > 300) CraftQueuePlugin.Log.LogWarning($"[CraftQueue.Runner] 收尾耗时 成品搬运={swp.ElapsedMilliseconds}ms");

        try
        {
            var st = QueueUi.ToolTableStatePublic();
            if (st != null)
            {
                st.ResultShow.Value = false;
                st.PendingCraftAgain = false;
            }
        }
        catch (Exception e) { CraftQueuePlugin.Log.LogWarning("[CraftQueue.Runner] 收下复位异常: " + e.Message); }

        _lastQueueActivityAt = UnityEngine.Time.unscaledTime;
        _busyFurnId = 0;
        _everMaking = false;

        t.Left--;
        QueueState.JustFinishedTaskId = t.TaskId;
        QueueState.JustDoneAt = UnityEngine.Time.unscaledTime;
        _resumeAt = UnityEngine.Time.unscaledTime + 3f;
        t.CurrentIds.Clear();
        t.CurrentExpectedCounts.Clear();
        t.SplitRecords.Clear();

        if (bad)
        {
            t.Status = TaskStatus.Blocked;
            t.BlockedReason = "产出接收异常（NoReceive）";
            QueueState.SyncReservedCounts();
            return;
        }

        if (t.Left <= 0)
        {
            t.Status = TaskStatus.Done;
            _retryAt.Remove(t.TaskId);
            QueueState.Remove(t.TaskId);
            CraftQueuePlugin.Log.LogInfo($"[CraftQueue.Runner] 完成 #{t.TaskId} {t.ProductName}×{t.Total}");
        }
        else
        {
            t.Status = TaskStatus.Queued;
            QueueState.SyncReservedCounts();
        }
    }

    // ── 挂起恢复 / 阻塞恢复 ──────────────────────────────────────────

    private static void TryRecoverStamina()
    {
        try
        {
            WorkbenchOps.TTM().GetCraftStamina(out var cur, out var req);
            if (cur >= req)
            {
                QueueState.StaminaPaused = false;
                CraftQueuePlugin.Log.LogInfo("[CraftQueue.Runner] 精力恢复，队列续跑");
            }
        }
        catch { }
    }

    private static void TryRecoverAllBlocked()
    {
        float now = UnityEngine.Time.unscaledTime;
        for (int i = 0; i < QueueState.Tasks.Count; i++)
        {
            var t = QueueState.Tasks[i];
            if (t.Status != TaskStatus.Blocked || t.Left <= 0) continue;
            if (t.BlockedReason.Contains("被拒")) continue;
            if (t.BlockedReason.Contains("制作台"))
            {
                t.Status = TaskStatus.Queued;
                QueueState.SyncReservedCounts();
                continue;
            }
            if (_retryAt.TryGetValue(t.TaskId, out var at) && now - at < RecoverRetrySeconds) continue;
            _retryAt[t.TaskId] = now;
            if (!MaterialPicker.CanRecoverOne(t.UnitMaterials)) continue;

            _retryAt.Remove(t.TaskId);
            t.BlockedReason = "";
            t.Status = TaskStatus.Queued;
            QueueState.SyncReservedCounts();
            CraftQueuePlugin.Log.LogInfo($"[CraftQueue.Runner] #{t.TaskId} {t.ProductName} 材料就绪，恢复排队");
        }
    }

    private static Il2CppSystem.Collections.Generic.List<long> ToIl2Cpp(List<long> src)
    {
        var dst = new Il2CppSystem.Collections.Generic.List<long>(src.Count);
        foreach (var v in src) dst.Add(v);
        return dst;
    }
}
