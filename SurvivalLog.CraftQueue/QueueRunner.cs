using System;
using System.Collections.Generic;
using System.Linq;
using GameCore.HotUpdate;
using GameCore.HotUpdate.Battle.Logic;
using GameCore.HotUpdate.ReduxUI;

namespace SurvivalLog.CraftQueue;

/// <summary>
/// 串行队列 runner：帧级完成检测与无缝衔接、按需现场选料与临拆、支持一键配方树入队与整批取消。
/// </summary>
internal static class QueueRunner
{
    private const float RecoverRetrySeconds = 2f;
    private const float InterCraftGapSeconds = 0.15f;

    private static float _nextPoll;
    private static float _resumeAt;
    private static float _lastQueueActivityAt = -999f;
    private static Dictionary<long, int> _preProductCounts;
    private static long _busyFurnId;
    private static int _dispatchTick;
    private static bool _everMaking;
    private static float _lastPushedDur;
    private static BattleLogicWorld _worldRef;
    private static readonly Dictionary<int, float> _retryAt = new();

    /// <summary>帧入口：同帧抵消完成冻结 + 帧级完成检测 + 到点无缝派发 + 0.5s 节流轮询。</summary>
    internal static void FastPoll()
    {
        float now = UnityEngine.Time.unscaledTime;
        try
        {
            for (int i = 0; i < QueueState.Tasks.Count; i++)
                if (QueueState.Tasks[i].Status == TaskStatus.Dispatched)
                {
                    _lastQueueActivityAt = now;
                    break;
                }
        }
        catch { }

        WorkbenchOps.NeutralizePauseTick(_lastQueueActivityAt);

        if (_busyFurnId != 0)
        {
            try
            {
                var busy = QueueState.Tasks.FirstOrDefault(t => t.Status == TaskStatus.Dispatched);
                if (busy != null)
                {
                    var st = WorkbenchOps.TTM().GetToolTableState(_busyFurnId);
                    if (st == HandMadeState.Making)
                    {
                        _everMaking = true;
                        SyncLiveMakingProgress();
                    }
                    else if (st != HandMadeState.Idle)
                    {
                        Poll();
                        // 若同一任务仍有剩余件且马上 0.15s 后衔接下一件，不急推瞬态 queued 快照防进度条闪跳
                        if (busy.Left <= 0 || busy.Status != TaskStatus.Queued)
                            QueueUi.PushSnapshotNow();
                        return;
                    }
                }
            }
            catch { }
        }
        else if (_worldRef != null && ReferenceEquals(WorkbenchOps.World(), _worldRef) &&
                 !QueueState.StaminaPaused && now >= _resumeAt && HasDispatchableQueued())
        {
            // 件间极短错峰到达后立刻派发下一件（不等 0.5s 轮询门闩），保证连续制作无缝衔接
            _nextPoll = now + 0.5f;
            try
            {
                Poll();
                QueueUi.PushSnapshotNow();
            }
            catch (Exception e) { CraftQueuePlugin.Log.LogWarning("[CraftQueue.Runner] 衔接派发异常: " + e.Message); }
            return;
        }

        if (now < _nextPoll) return;
        _nextPoll = now + 0.5f;
        try { Poll(); }
        catch (Exception e) { CraftQueuePlugin.Log.LogWarning("[CraftQueue.Runner] 轮询异常: " + e.Message); }
    }

    private static bool HasDispatchableQueued()
    {
        for (int i = 0; i < QueueState.Tasks.Count; i++)
        {
            var t = QueueState.Tasks[i];
            if (t.Status == TaskStatus.Queued && !QueueState.HasBlockedPredecessorInBatch(t))
                return true;
        }
        return false;
    }

    private static void SyncLiveMakingProgress()
    {
        if (!WorkbenchOps.TryReadMakingProgress(_busyFurnId, out var elapsed, out var dur)) return;
        QueueState.MakingElapsed = elapsed;
        QueueState.MakingDuration = dur;
        // 仅在首次拿到真实时长或倍速/暂停态明显变化时即刻回推，避免每帧刷屏
        bool changed = (_lastPushedDur <= 0f && dur > 0f) ||
                       (_lastPushedDur > 0f && dur < 0f) ||
                       (_lastPushedDur < 0f && dur > 0f) ||
                       (dur > 0f && _lastPushedDur > 0f && Math.Abs(dur - _lastPushedDur) > 0.25f);
        if (changed)
        {
            _lastPushedDur = dur;
            QueueUi.PushSnapshotNow();
        }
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
            RecipePlanner.ResetCache();
            CraftConsumeGuard.ClearActive();
            _retryAt.Clear();
            _busyFurnId = 0;
            _everMaking = false;
            _lastPushedDur = 0f;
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
        var next = QueueState.Tasks.FirstOrDefault(t =>
            t.Status == TaskStatus.Queued && !QueueState.HasBlockedPredecessorInBatch(t));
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

    // ── 一键配方树入队（QueueUi 调，零搬运原地记账）──────────────────

    internal static bool EnqueueTree(
        string recipeKey,
        int qty,
        out int addedCount,
        out string targetName,
        out string failMsg)
    {
        addedCount = 0;
        targetName = "";
        failMsg = "";
        qty = Math.Clamp(qty, 1, 99);

        if (!RecipePlanner.PlanForEnqueue(recipeKey, qty, out var plan, out var nodeById, out var benchMatches, out failMsg))
            return false;

        if (benchMatches)
        {
            try { Ac_ToolTable_ClearWorkbench.SendAction(); }
            catch (Exception e) { CraftQueuePlugin.Log.LogWarning("[CraftQueue.Runner] 归还台面材料异常: " + e.Message); }
        }

        int batchId = QueueState.AllocateBatchId();
        var targetStep = plan.Steps.FirstOrDefault(s => s.IsTarget);
        targetName = string.IsNullOrEmpty(targetStep.ProductName) ? "配方" : targetStep.ProductName;

        for (int i = 0; i < plan.Steps.Count; i++)
        {
            var s = plan.Steps[i];
            if (!nodeById.TryGetValue(s.RecipeId, out var node)) continue;
            var t = new CraftTask
            {
                BatchId = batchId,
                RecipeKey = "cfg:" + s.RecipeId,
                ProductName = s.ProductName,
                ProductConfigId = s.ProductId,
                ProductIconId = s.ProductId,
                ProductYield = Math.Max(1, s.Yield),
                IsSubTask = !s.IsTarget,
                ForProductName = targetName,
                Left = s.Crafts,
                Total = s.Crafts,
                IsFurniture = s.IsFurniture,
                Status = TaskStatus.Queued,
            };
            foreach (var kv in node.UnitMaterials) t.UnitMaterials[kv.Key] = kv.Value;
            QueueState.Add(t);
            addedCount++;
        }

        QueueState.SyncReservedCounts();
        CraftQueuePlugin.Log.LogInfo(
            $"[CraftQueue.Runner] 一键入队 Batch#{batchId} {targetName}×{qty}（共 {addedCount} 项，按拓扑序入队）");
        return addedCount > 0;
    }

    // ── 取消单条 / 取消整批（QueueUi 调）─────────────────────────────

    internal static bool Cancel(int taskId, out string failMsg)
    {
        failMsg = "";
        var t = QueueState.Find(taskId);
        if (t == null) { failMsg = "任务不存在"; return false; }
        if (t.Status == TaskStatus.Dispatched) AbortDispatchedTask(t);
        _retryAt.Remove(taskId);
        QueueState.Remove(taskId);
        return true;
    }

    internal static bool CancelBatch(int batchId, out int removedCount, out string failMsg)
    {
        removedCount = 0;
        failMsg = "";
        if (batchId <= 0) { failMsg = "批次无效"; return false; }

        for (int i = 0; i < QueueState.Tasks.Count; i++)
        {
            var t = QueueState.Tasks[i];
            if (t.BatchId != batchId) continue;
            if (t.Status == TaskStatus.Dispatched) AbortDispatchedTask(t);
            _retryAt.Remove(t.TaskId);
        }

        removedCount = QueueState.RemoveBatch(batchId);
        if (removedCount == 0) { failMsg = "批次不存在"; return false; }
        CraftQueuePlugin.Log.LogInfo($"[CraftQueue.Runner] 已取消整批 Batch#{batchId}（共 {removedCount} 项）");
        return true;
    }

    private static void AbortDispatchedTask(CraftTask t)
    {
        var furn = _busyFurnId;
        try { WorkbenchOps.TTM()?.ForceEndProduction(furn); } catch { }
        WorkbenchOps.ResetFurnState(furn);
        CraftConsumeGuard.ClearActive();
        ItemSplitOps.RollbackSplits(WorkbenchOps.IM(), t.SplitRecords);
        ItemSplitOps.RollbackStagedMoves(WorkbenchOps.IM(), WorkbenchOps.CM(), t.StagedMoves);
        t.CurrentIds.Clear();
        t.CurrentExpectedCounts.Clear();
        _busyFurnId = 0;
        _everMaking = false;
        _lastPushedDur = 0f;
        QueueState.MakingElapsed = 0f;
        QueueState.MakingDuration = 0f;
        CraftQueuePlugin.Log.LogInfo($"[CraftQueue.Runner] 取消制作中 #{t.TaskId}（ForceEnd+复位+临拆回滚）");
    }

    // ── 派发（现场取料 + 按需临拆）────────────────────────────────────

    private static void TryDispatch(CraftTask t)
    {
        var furn = WorkbenchOps.FindIdleTable();
        if (furn == 0) return;

        if (!MaterialPicker.AcquireForDispatch(
                t.UnitMaterials, furn, null, out var ids, out var expected, out var splits, out var staged, out var pf, out var detail))
        {
            t.Status = TaskStatus.Blocked;
            t.BlockedReason = pf == PickFail.NoSpace
                ? "容器无空格拆分堆叠材料"
                : (string.IsNullOrEmpty(detail) ? "材料不足" : $"材料不足（{detail}）");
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
        t.StagedMoves.Clear();
        t.StagedMoves.AddRange(staged);

        CraftConsumeGuard.SetActive(furn, t.CurrentExpectedCounts);
        WorkbenchOps.TTM().StartProduction(furn, ToIl2Cpp(ids));
        _busyFurnId = furn;
        _dispatchTick = 0;
        _everMaking = false;
        _lastPushedDur = 0f;
        _lastQueueActivityAt = UnityEngine.Time.unscaledTime;
        _preProductCounts = t.ProductIconId > 0 ? ProductCollector.ScanProductCounts(t.ProductIconId, furn) : null;
        t.Status = TaskStatus.Dispatched;

        if (WorkbenchOps.TryReadMakingProgress(furn, out var elapsed, out var dur))
        {
            QueueState.MakingElapsed = elapsed;
            QueueState.MakingDuration = dur;
            _lastPushedDur = dur;
        }
        else
        {
            QueueState.MakingElapsed = 0f;
            QueueState.MakingDuration = 0f;
        }

        CraftQueuePlugin.Log.LogInfo(
            $"[CraftQueue.Runner] 派发 #{t.TaskId} {t.ProductName}（选 {ids.Count} 格，临拆 {splits.Count} 格，暂移 {staged.Count} 格）→ 家具 0x{furn:X}");
    }

    // ── 收尾 ─────────────────────────────────────────────────────────

    private static void CollectIfFinished(CraftTask t)
    {
        var ttm = WorkbenchOps.TTM();
        var state = ttm.GetToolTableState(_busyFurnId);
        if (state == HandMadeState.Making)
        {
            _everMaking = true;
            SyncLiveMakingProgress();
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
            ItemSplitOps.RollbackStagedMoves(WorkbenchOps.IM(), WorkbenchOps.CM(), t.StagedMoves);
            t.CurrentIds.Clear();
            t.CurrentExpectedCounts.Clear();
            bool wasMaking = _everMaking;
            _busyFurnId = 0;
            _everMaking = false;
            _lastPushedDur = 0f;
            QueueState.MakingElapsed = 0f;
            QueueState.MakingDuration = 0f;

            if (wasMaking)
            {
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

        WorkbenchOps.ResetFurnState(furn);
        try { ProductCollector.Collect(t, furn, _preProductCounts); }
        catch (Exception e) { CraftQueuePlugin.Log.LogWarning("[CraftQueue.Runner] 收尾异常: " + e.Message); }

        try
        {
            var st = QueueUi.ToolTableStatePublic();
            if (st != null)
            {
                if (st.ResultShow != null) st.ResultShow.Value = false;
                st.PendingCraftAgain = false;
            }
        }
        catch (Exception e) { CraftQueuePlugin.Log.LogWarning("[CraftQueue.Runner] 收下复位异常: " + e.Message); }

        float now = UnityEngine.Time.unscaledTime;
        _lastQueueActivityAt = now;
        _busyFurnId = 0;
        _everMaking = false;
        _lastPushedDur = 0f;
        QueueState.MakingElapsed = 0f;
        QueueState.MakingDuration = 0f;

        t.Left--;
        QueueState.JustFinishedTaskId = t.TaskId;
        QueueState.JustDoneAt = now;
        _resumeAt = now + InterCraftGapSeconds;
        t.CurrentIds.Clear();
        t.CurrentExpectedCounts.Clear();
        t.SplitRecords.Clear();
        t.StagedMoves.Clear();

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
