using System;
using System.Collections.Generic;
using SurvivalLog.CraftQueue;

namespace SurvivalLog.CraftQueue.Tests;

// 零依赖 console 测试：失败累积输出，非零退出码=RED。
internal static class Program
{
    private static int _fails;

    private static void Check(string name, bool ok, string detail = "")
    {
        if (ok) { Console.WriteLine($"PASS {name}"); return; }
        _fails++;
        Console.WriteLine($"FAIL {name} {detail}");
    }

    private static void Main()
    {
        // ── Add 自增与内存账本（按材料 ConfigId × Left 汇总）──
        QueueState.ClearAll();
        var t1 = new CraftTask { RecipeKey = "cfg:1", ProductName = "木板", ProductIconId = 3, Left = 3, Total = 3 };
        t1.UnitMaterials[20001] = 2;
        t1.UnitMaterials[20004] = 1;
        var t2 = new CraftTask { RecipeKey = "cfg:2", ProductName = "储物柜", ProductIconId = 9, Left = 2, Total = 2, IsFurniture = true };
        t2.UnitMaterials[20004] = 3;

        var id1 = QueueState.Add(t1);
        var id2 = QueueState.Add(t2);
        Check("Add 自增 TaskId", id1 >= 1 && id2 == id1 + 1, $"id1={id1} id2={id2}");
        Check("Add 回填 TaskId 字段", t1.TaskId == id1 && t2.TaskId == id2);

        QueueState.SyncReservedCounts();
        Check("SyncReservedCounts 累加 Queued 任务",
            QueueState.HasAnyReserved &&
            QueueState.GetReservedCount(20001) == 6 &&
            QueueState.GetReservedCount(20004) == 9,
            $"20001={QueueState.GetReservedCount(20001)} 20004={QueueState.GetReservedCount(20004)}");

        // Dispatched 仍占账（官方完工才扣料）；Blocked 不占账（避免死任务锁死他人）
        t1.Status = TaskStatus.Dispatched;
        t2.Status = TaskStatus.Blocked;
        QueueState.SyncReservedCounts();
        Check("Dispatched 计账且 Blocked 不占账",
            QueueState.GetReservedCount(20001) == 6 &&
            QueueState.GetReservedCount(20004) == 3,
            $"20001={QueueState.GetReservedCount(20001)} 20004={QueueState.GetReservedCount(20004)}");

        t2.Status = TaskStatus.Queued;
        QueueState.SyncReservedCounts();
        Check("Remove 存在任务返回 true 并释放账本",
            QueueState.Remove(id1) &&
            QueueState.GetReservedCount(20001) == 0 &&
            QueueState.GetReservedCount(20004) == 6);
        Check("Remove 不存在任务返回 false", !QueueState.Remove(id1));
        Check("Find 按 id 命中", QueueState.Find(id2) == t2 && QueueState.Find(id1) == null);

        // ── 快照 JSON ──
        t2.Status = TaskStatus.Blocked;
        t2.BlockedReason = "材料不足";
        QueueState.Stamina = 92; QueueState.StaminaMax = 100;
        QueueState.CanMake = 11; QueueState.JustFinishedTaskId = 7;
        QueueState.StaminaPaused = true;
        QueueState.DrawerUsed = 5; QueueState.DrawerCap = 120;
        var json = QueueState.SnapshotJson();
        Console.WriteLine("snapshot: " + json);
        Check("快照含顶层运行字段",
            json.Contains("\"stamina\":92") && json.Contains("\"staminaMax\":100") &&
            json.Contains("\"canMake\":11") && json.Contains("\"justFinished\":7") &&
            json.Contains("\"paused\":true") && json.Contains("\"drawerUsed\":5") && json.Contains("\"drawerCap\":120"));
        Check("快照任务字段",
            json.Contains("\"name\":\"储物柜\"") && json.Contains("\"icon\":9") &&
            json.Contains("\"left\":2") && json.Contains("\"total\":2") &&
            json.Contains("\"status\":\"blocked\"") && json.Contains("\"furniture\":true") &&
            json.Contains("\"reason\":\"材料不足\""));

        // ── ClearAll 与名字转义 ──
        QueueState.ClearAll();
        Check("ClearAll 清空任务与账本", QueueState.Tasks.Count == 0 && !QueueState.HasAnyReserved && !QueueState.StaminaPaused);
        QueueState.Add(new CraftTask { RecipeKey = "x", ProductName = "a\"b\\c", Left = 1, Total = 1 });
        var j2 = QueueState.SnapshotJson();
        Check("ProductName 引号反斜杠转义", j2.Contains("\"name\":\"a\\\"b\\\\c\""), j2);

        // ── 工具构造函数 ──
        Dictionary<int, int> M(params (int cid, int n)[] kv)
        {
            var d = new Dictionary<int, int>();
            foreach (var (cid, n) in kv) d[cid] = n;
            return d;
        }
        List<(long, int, int)> P(params (long id, int cid, int cnt)[] items) => new(items);

        // ── BuildUnitMap 与 HasEnoughAfterReserve ──
        var unit = MaterialPicker.BuildUnitMap(new[] { 20004, 20002, 20004 });
        Check("BuildUnitMap 计数", unit.Count == 2 && unit[20004] == 2 && unit[20002] == 1);

        Check("账本余量:大堆直接够入队",
            MaterialPicker.HasEnoughAfterReserve(M((20004, 99), (20002, 50)), M((20004, 10)), unit, 4, out var lack1) && lack1.Count == 0);
        Check("账本余量:扣除已有记账后不足报缺料",
            !MaterialPicker.HasEnoughAfterReserve(M((20004, 10), (20002, 5)), M((20004, 8)), unit, 2, out var lack2) &&
            lack2.Count == 1 && lack2[0] == 20004);
        Check("账本余量:恰好相等可入队",
            MaterialPicker.HasEnoughAfterReserve(M((20004, 6), (20002, 3)), M((20004, 2), (20002, 1)), unit, 2, out var lack3) && lack3.Count == 0);

        // ── 单份开工选料规划 PlanOnePortion（兼容无堆叠与有堆叠 mod）──
        // ① 无堆叠环境（全 cnt=1）：零拆堆
        var p1 = MaterialPicker.PlanOnePortion(P((1, 10, 1), (2, 10, 1), (3, 10, 1), (4, 11, 1)), M((10, 3), (11, 1)));
        Check("规划:无堆叠单件全程零拆堆",
            p1 != null && p1.Count == 4 && p1.TrueForAll(x => !x.NeedSplit && x.Take == 1));

        // ② 装了堆叠 mod：大堆 99 需 1 → 拆出 1 个
        var p2 = MaterialPicker.PlanOnePortion(P((10, 20004, 99), (11, 20002, 99)), M((20004, 1), (20002, 1)));
        Check("规划:99大堆各拆1件",
            p2 != null && p2.Count == 2 &&
            p2[0].Id == 10 && p2[0].Take == 1 && p2[0].NeedSplit &&
            p2[1].Id == 11 && p2[1].Take == 1 && p2[1].NeedSplit);

        // ③ 装了堆叠 mod：99 大堆需 3 → 一次拆 3（只占 1 个临拆格）
        var p3 = MaterialPicker.PlanOnePortion(P((10, 20001, 99)), M((20001, 3)));
        Check("规划:大堆需3一次拆3",
            p3 != null && p3.Count == 1 && p3[0].Id == 10 && p3[0].Take == 3 && p3[0].NeedSplit);

        // ④ 恰好整份堆 [3] 需 3 → 整格使用，不拆堆
        var p4 = MaterialPicker.PlanOnePortion(P((10, 20001, 3)), M((20001, 3)));
        Check("规划:恰好整份不拆堆",
            p4 != null && p4.Count == 1 && p4[0].Id == 10 && p4[0].Take == 3 && !p4[0].NeedSplit);

        // ⑤ 混合粒度 [2, 50] 需 3 → 先整格吃 2（不拆），再从 50 拆 1
        var p5 = MaterialPicker.PlanOnePortion(P((1, 10, 2), (2, 10, 50)), M((10, 3)));
        Check("规划:混合粒度[2,50]先吃2再拆1",
            p5 != null && p5.Count == 2 &&
            p5[0].Id == 1 && p5[0].Take == 2 && !p5[0].NeedSplit &&
            p5[1].Id == 2 && p5[1].Take == 1 && p5[1].NeedSplit);

        // ⑥ 以前会失败的 [2, 2] 需 3 → 整格吃 2 + 从第二个 2 拆 1
        var p6 = MaterialPicker.PlanOnePortion(P((1, 10, 2), (2, 10, 2)), M((10, 3)));
        Check("规划:双2堆需3自动拿2拆1",
            p6 != null && p6.Count == 2 &&
            p6[0].Id == 1 && p6[0].Take == 2 && !p6[0].NeedSplit &&
            p6[1].Id == 2 && p6[1].Take == 1 && p6[1].NeedSplit);

        // ⑦ 总量不足 [2] 需 3 → null
        var p7 = MaterialPicker.PlanOnePortion(P((1, 10, 2)), M((10, 3)));
        Check("规划:总量不足返回null", p7 == null);

        // ── 容器扫描范围 BuildOwnerChain（与官方 GetAllLinkedOwnerIds 同源）──
        bool SeqEq(List<long> actual, params long[] expected)
        {
            if (actual == null || actual.Count != expected.Length) return false;
            for (int i = 0; i < expected.Length; i++) if (actual[i] != expected[i]) return false;
            return true;
        }
        var o1 = MaterialPicker.BuildOwnerChain(1, 99, true, new long[] { 10, 20 }, false, new long[] { 30 }, new long[] { 10, 40 });
        Check("容器链:UI快照对齐可见页签", SeqEq(o1, 1, 10, 20, 99), string.Join(",", o1));
        var o2 = MaterialPicker.BuildOwnerChain(1, 99, true, new long[] { 10 }, true, new long[] { 20, 30 }, new long[] { 40 });
        Check("容器链:全屋储物开启并入HomeStorages", SeqEq(o2, 1, 10, 20, 30, 99), string.Join(",", o2));
        var o3 = MaterialPicker.BuildOwnerChain(1, 99, true, Array.Empty<long>(), false, new long[] { 30 }, new long[] { 40, 50 });
        Check("容器链:空快照不回退全屋自扫", SeqEq(o3, 1, 99), string.Join(",", o3));
        var o4 = MaterialPicker.BuildOwnerChain(1, 99, false, new long[] { 10 }, true, new long[] { 20 }, new long[] { 40, 50 });
        Check("容器链:无快照走兜底列表", SeqEq(o4, 1, 40, 50, 99), string.Join(",", o4));
        var o5 = MaterialPicker.BuildOwnerChain(1, 99, true, new long[] { 0, 1, 10, 10, 99 }, true, new long[] { 10, 20, 0, 99 }, Array.Empty<long>());
        Check("容器链:去重跳0且抽屉置尾", SeqEq(o5, 1, 10, 20, 99), string.Join(",", o5));

        RecipePlanTests.Run(Check);
        BatchLedgerTests.Run(Check);
        SplitAndGuardTests.Run(Check);

        Console.WriteLine(_fails == 0 ? "ALL GREEN" : $"{_fails} FAILED");
        Environment.Exit(_fails == 0 ? 0 : 1);
    }
}
