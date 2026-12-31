using System.Collections.Generic;
using System.Text;

namespace SurvivalLog.CraftQueue;

/// <summary>任务状态机（spec §5.1）。快照字符串映射：Queued→queued、Dispatched→making、Blocked→blocked、Done→done。</summary>
public enum TaskStatus
{
    Queued = 0,
    Dispatched = 1,
    Blocked = 2,
    Done = 3,
}

/// <summary>开工临拆记录：仅用于当前在制件的取消/被拒回滚（合并回原堆）。</summary>
public readonly record struct SplitRecord(long SplitId, long SourceId, long SourceOwnerId, int Count);

/// <summary>一条队列任务 = 配方 × 数量，原地记账、逐件派发。</summary>
public sealed class CraftTask
{
    public int TaskId;
    public string RecipeKey = "";
    public string ProductName = "";
    public int ProductIconId;
    public int Left;                                                    // 剩余件数（含在制这 1 件）
    public int Total;                                                   // 总件数
    public readonly Dictionary<int, int> UnitMaterials = new();         // 单件配方需求（ConfigId → 数量）
    public readonly List<long> CurrentIds = new();                      // 当前派发件交给 StartProduction 的实例 id
    public readonly Dictionary<long, int> CurrentExpectedCounts = new();// 当前派发件各实例预期消耗量（完工防吞堆）
    public readonly List<SplitRecord> SplitRecords = new();             // 当前派发件临拆记录（拒绝/取消时回滚）
    public TaskStatus Status = TaskStatus.Queued;
    public string BlockedReason = "";
    public bool IsFurniture;                                            // 家具包裹成品走官方原路送玄关
}

/// <summary>
/// 队列全局状态（会话内存，不入存档——套件红线）。
/// 账本按材料 ConfigId 统计全部 Queued/Dispatched 任务的预占总量，材料原地留存不搬抽屉。
/// </summary>
public static class QueueState
{
    private static int _nextId = 1;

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

    public static bool HasAnyReserved => ReservedCounts.Count > 0;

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

    /// <summary>清空全队列与内存账本（读档/切档重置）。</summary>
    public static void ClearAll()
    {
        Tasks.Clear();
        ReservedCounts.Clear();
        StaminaPaused = false;
        JustFinishedTaskId = 0;
        JustDoneAt = -999f;
    }

    /// <summary>重建全局材料账本 = 全部 Queued/Dispatched 任务 (UnitMaterials × Left) 汇总。Blocked 不占账。</summary>
    public static void SyncReservedCounts()
    {
        ReservedCounts.Clear();
        for (int i = 0; i < Tasks.Count; i++)
        {
            var t = Tasks[i];
            if (t.Left <= 0) continue;
            if (t.Status != TaskStatus.Queued && t.Status != TaskStatus.Dispatched) continue;
            foreach (var kv in t.UnitMaterials)
            {
                if (kv.Value <= 0) continue;
                ReservedCounts.TryGetValue(kv.Key, out var cur);
                ReservedCounts[kv.Key] = cur + kv.Value * t.Left;
            }
        }
    }

    /// <summary>队列快照 JSON（手写拼接，零依赖；QueueUi 直接推送）。</summary>
    public static string SnapshotJson()
    {
        var sb = new StringBuilder(256);
        sb.Append("{\"stamina\":").Append(Stamina.ToString("F1", System.Globalization.CultureInfo.InvariantCulture))
          .Append(",\"staminaMax\":").Append((int)StaminaMax)
          .Append(",\"canMake\":").Append(CanMake)
          .Append(",\"justFinished\":").Append(JustFinishedTaskId)
          .Append(",\"paused\":").Append(StaminaPaused ? "true" : "false")
          .Append(",\"drawerUsed\":").Append(DrawerUsed)
          .Append(",\"drawerCap\":").Append(DrawerCap)
          .Append(",\"tasks\":[");
        for (int i = 0; i < Tasks.Count; i++)
        {
            var t = Tasks[i];
            if (i > 0) sb.Append(',');
            sb.Append("{\"id\":").Append(t.TaskId)
              .Append(",\"name\":\"").Append(Escape(t.ProductName))
              .Append("\",\"icon\":").Append(t.ProductIconId)
              .Append(",\"left\":").Append(t.Left)
              .Append(",\"total\":").Append(t.Total)
              .Append(",\"status\":\"").Append(StatusStr(t.Status))
              .Append("\",\"reason\":\"").Append(Escape(t.BlockedReason))
              .Append("\",\"furniture\":").Append(t.IsFurniture ? "true" : "false")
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
