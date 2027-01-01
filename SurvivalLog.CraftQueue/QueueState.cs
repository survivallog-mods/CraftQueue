using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SurvivalLog.CraftQueue;

/// <summary>任务状态机。快照字符串映射：Queued→queued、Dispatched→making、Blocked→blocked、Done→done。</summary>
public enum TaskStatus
{
    Queued = 0,
    Dispatched = 1,
    Blocked = 2,
    Done = 3,
}

/// <summary>开工临拆记录：仅用于当前在制件的取消/被拒回滚（合并回原堆）。</summary>
public readonly record struct SplitRecord(long SplitId, long SourceId, long SourceOwnerId, int Count);

/// <summary>未合并单件开工暂移记录：取消/被拒/中断时原路移回原容器（满格或超重则留原地，零丢物）。</summary>
public readonly record struct StagedMoveRecord(long ItemId, long OrigOwnerId, long TargetOwnerId, int OrigX, int OrigY);

/// <summary>一条队列任务 = 配方 × 数量，原地记账、逐件派发。</summary>
public sealed class CraftTask
{
    public int TaskId;
    public int BatchId;
    public string RecipeKey = "";
    public string ProductName = "";
    public int ProductConfigId;
    public int ProductIconId;
    public int ProductYield = 1;
    public bool IsSubTask;
    public string ForProductName = "";
    public int Left;                                                    // 剩余件数（含在制这 1 件）
    public int Total;                                                   // 总件数
    public readonly Dictionary<int, int> UnitMaterials = new();         // 单件配方需求（ConfigId → 数量）
    public readonly List<long> CurrentIds = new();                      // 当前派发件交给 StartProduction 的实例 id
    public readonly Dictionary<long, int> CurrentExpectedCounts = new();// 当前派发件各实例预期消耗量（完工防吞堆）
    public readonly List<SplitRecord> SplitRecords = new();             // 当前派发件临拆记录（拒绝/取消时回滚）
    public readonly List<StagedMoveRecord> StagedMoves = new();         // 当前派发件单件暂移记录（拒绝/取消时回滚）
    public TaskStatus Status = TaskStatus.Queued;
    public string BlockedReason = "";
    public bool IsFurniture;                                            // 家具包裹成品走官方原路送玄关
}

/// <summary>
/// 队列全局状态（会话内存，不入存档——套件红线）。
/// 账本按材料 ConfigId 统计全部 Queued/Dispatched 任务对现有实物库存的净预占总量（扣除同批前置子任务内部待产）。
/// </summary>
public static class QueueState
{
    private static int _nextId = 1;
    private static int _nextBatchId = 1;

    public static readonly List<CraftTask> Tasks = new();
    public static readonly Dictionary<int, int> ReservedCounts = new();

    public static float Stamina;
    public static float StaminaMax = 100f;
    public static bool StaminaPaused;
    public static int CanMake;                 // 精力还能做几件（runner 按 req 计算，js 直显）
    public static int JustFinishedTaskId;
    public static float JustDoneAt = -999f;    // 最近一次队列完成时刻（弹窗拦截 3s 窗）
    public static int DrawerUsed;
    public static int DrawerCap = 120;
    public static float MakingElapsed;         // 当前在制件已耗时（来自 ToolTableData.MakingTime）
    public static float MakingDuration;        // 当前在制件总时长（来自 ToolTableData.MakingDuration）

    public static bool HasAnyReserved => ReservedCounts.Count > 0;

    public static int AllocateBatchId() => _nextBatchId++;

    public static int GetReservedCount(int configId) =>
        ReservedCounts.TryGetValue(configId, out var count) ? count : 0;

    public static int Add(CraftTask t)
    {
        t.TaskId = _nextId++;
        Tasks.Add(t);
        return t.TaskId;
    }

    public static CraftTask Find(int taskId) => Tasks.Find(t => t.TaskId == taskId);

    /// <summary>出队并重建全局材料账本。</summary>
    public static bool Remove(int taskId)
    {
        var t = Find(taskId);
        if (t == null) return false;
        Tasks.Remove(t);
        SyncReservedCounts();
        return true;
    }

    /// <summary>整批移除同 BatchId 的全部任务并重建账本。</summary>
    public static int RemoveBatch(int batchId)
    {
        if (batchId <= 0) return 0;
        int removed = Tasks.RemoveAll(t => t.BatchId == batchId);
        if (removed > 0) SyncReservedCounts();
        return removed;
    }

    /// <summary>判断同批次内是否存在排在当前任务之前且处于 Blocked 的前置任务（防下游雪崩抢跑）。</summary>
    public static bool HasBlockedPredecessorInBatch(CraftTask task)
    {
        if (task == null || task.BatchId <= 0 || task.Status != TaskStatus.Queued) return false;
        for (int i = 0; i < Tasks.Count; i++)
        {
            var t = Tasks[i];
            if (ReferenceEquals(t, task) || t.TaskId == task.TaskId) return false;
            if (t.BatchId == task.BatchId && t.Status == TaskStatus.Blocked) return true;
        }
        return false;
    }

    /// <summary>清空全队列与内存账本（读档/切档重置）。</summary>
    public static void ClearAll()
    {
        Tasks.Clear();
        ReservedCounts.Clear();
        StaminaPaused = false;
        JustFinishedTaskId = 0;
        JustDoneAt = -999f;
        MakingElapsed = 0f;
        MakingDuration = 0f;
    }

    /// <summary>
    /// 重建全局实物材料账本：
    /// - Queued/Dispatched 任务消耗先抵扣同批前置子任务的内部待产，剩余记入实物 ReservedCounts；
    /// - Blocked 任务自身消耗不占账，但若为子任务仍把其未完成待产计入同批内部池，防止同批下游虚高占用实物账；
    /// - 顶层任务（IsSubTask == false）产出绝不进内部池，避免独立囤货被其他批次偷用。
    /// </summary>
    public static void SyncReservedCounts()
    {
        ReservedCounts.Clear();
        var batchPending = new Dictionary<(int batchId, int cid), int>();

        for (int i = 0; i < Tasks.Count; i++)
        {
            var t = Tasks[i];
            if (t.Left <= 0 || t.Status == TaskStatus.Done) continue;

            if (t.Status == TaskStatus.Blocked)
            {
                if (t.IsSubTask && t.BatchId > 0 && t.ProductConfigId > 0)
                    AddPending(batchPending, t.BatchId, t.ProductConfigId, Math.Max(1, t.ProductYield) * t.Left);
                continue;
            }

            if (t.Status != TaskStatus.Queued && t.Status != TaskStatus.Dispatched) continue;

            foreach (var kv in t.UnitMaterials)
            {
                if (kv.Value <= 0) continue;
                int need = kv.Value * t.Left;
                if (t.BatchId > 0 && batchPending.TryGetValue((t.BatchId, kv.Key), out var pend) && pend > 0)
                {
                    int take = Math.Min(pend, need);
                    batchPending[(t.BatchId, kv.Key)] = pend - take;
                    need -= take;
                }
                if (need > 0)
                {
                    ReservedCounts.TryGetValue(kv.Key, out var cur);
                    ReservedCounts[kv.Key] = cur + need;
                }
            }

            if (t.IsSubTask && t.BatchId > 0 && t.ProductConfigId > 0)
                AddPending(batchPending, t.BatchId, t.ProductConfigId, Math.Max(1, t.ProductYield) * t.Left);
        }
    }

    private static void AddPending(Dictionary<(int batchId, int cid), int> map, int batchId, int cid, int count)
    {
        if (count <= 0) return;
        var key = (batchId, cid);
        map.TryGetValue(key, out var cur);
        map[key] = cur + count;
    }

    /// <summary>队列快照 JSON（手写拼接，零依赖；QueueUi 直接推送）。</summary>
    public static string SnapshotJson()
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder(320);
        sb.Append("{\"stamina\":").Append(Stamina.ToString("F1", inv))
          .Append(",\"staminaMax\":").Append((int)StaminaMax)
          .Append(",\"canMake\":").Append(CanMake)
          .Append(",\"justFinished\":").Append(JustFinishedTaskId)
          .Append(",\"paused\":").Append(StaminaPaused ? "true" : "false")
          .Append(",\"drawerUsed\":").Append(DrawerUsed)
          .Append(",\"drawerCap\":").Append(DrawerCap)
          .Append(",\"makingElapsed\":").Append(MakingElapsed.ToString("F2", inv))
          .Append(",\"makingDuration\":").Append(MakingDuration.ToString("F2", inv))
          .Append(",\"tasks\":[");
        for (int i = 0; i < Tasks.Count; i++)
        {
            var t = Tasks[i];
            if (i > 0) sb.Append(',');
            bool waitDep = HasBlockedPredecessorInBatch(t);
            sb.Append("{\"id\":").Append(t.TaskId)
              .Append(",\"batchId\":").Append(t.BatchId)
              .Append(",\"name\":\"").Append(Escape(t.ProductName))
              .Append("\",\"icon\":").Append(t.ProductIconId)
              .Append(",\"left\":").Append(t.Left)
              .Append(",\"total\":").Append(t.Total)
              .Append(",\"status\":\"").Append(StatusStr(t.Status))
              .Append("\",\"reason\":\"").Append(Escape(t.BlockedReason))
              .Append("\",\"furniture\":").Append(t.IsFurniture ? "true" : "false")
              .Append(",\"sub\":").Append(t.IsSubTask ? "true" : "false")
              .Append(",\"forName\":\"").Append(Escape(t.ForProductName))
              .Append("\",\"waitingDep\":").Append(waitDep ? "true" : "false")
              .Append('}');
        }
        sb.Append("]}");
        return sb.ToString();
    }

    private static string StatusStr(TaskStatus s) => s switch
    {
        TaskStatus.Queued => "queued",
        TaskStatus.Dispatched => "making",
        TaskStatus.Blocked => "blocked",
        _ => "done",
    };

    private static string Escape(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            if (c == '"' || c == '\\') sb.Append('\\');
            sb.Append(c);
        }
        return sb.ToString();
    }
}
