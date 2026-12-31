using System;
using SurvivalLog.CraftQueue;

namespace SurvivalLog.CraftQueue.Tests;

internal static class BatchLedgerTests
{
    internal static void Run(Action<string, bool, string> check)
    {
        // 1. 同批内部待产账本全生命周期（入队 -> 部分完工 -> 全部完工）
        {
            QueueState.ClearAll();
            int b1 = QueueState.AllocateBatchId();
            // 仓库已有 3 铁丝，需要造 2 电线(共 6 铁丝 + 4 废塑料) -> 补造 3 铁丝(耗 9 铁皮)
            var sub = new CraftTask
            {
                RecipeKey = "cfg:wire",
                ProductName = "铁丝",
                ProductConfigId = 101,
                ProductYield = 1,
                BatchId = b1,
                IsSubTask = true,
                ForProductName = "电线",
                Left = 3,
                Total = 3,
            };
            sub.UnitMaterials[1] = 3; // 铁皮

            var top = new CraftTask
            {
                RecipeKey = "cfg:cable",
                ProductName = "电线",
                ProductConfigId = 102,
                ProductYield = 1,
                BatchId = b1,
                IsSubTask = false,
                ForProductName = "电线",
                Left = 2,
                Total = 2,
            };
            top.UnitMaterials[101] = 3; // 铁丝
            top.UnitMaterials[2] = 2;   // 废塑料

            int subId = QueueState.Add(sub);
            QueueState.Add(top);
            QueueState.SyncReservedCounts();

            check("账本:同批入队仅锁实际需消耗实物(不负不虚)",
                QueueState.GetReservedCount(1) == 9 &&
                QueueState.GetReservedCount(101) == 3 &&
                QueueState.GetReservedCount(2) == 4,
                $"iron={QueueState.GetReservedCount(1)} wire={QueueState.GetReservedCount(101)} plastic={QueueState.GetReservedCount(2)}");

            // 子任务完成 1 件（Left: 3 -> 2），抽屉刚多出 1 铁丝立刻被锁进账本
            sub.Left = 2;
            QueueState.SyncReservedCounts();
            check("账本:子任务完成1件后铁丝实物占用3->4保护刚造半成品",
                QueueState.GetReservedCount(1) == 6 &&
                QueueState.GetReservedCount(101) == 4,
                $"iron={QueueState.GetReservedCount(1)} wire={QueueState.GetReservedCount(101)}");

            // 子任务全部完成出队 -> 6 铁丝全部转为实物占账
            QueueState.Remove(subId);
            check("账本:子任务出队后父任务全量6铁丝转为实物占账",
                QueueState.GetReservedCount(1) == 0 &&
                QueueState.GetReservedCount(101) == 6 &&
                QueueState.GetReservedCount(2) == 4,
                $"wire={QueueState.GetReservedCount(101)}");
        }

        // 2. 独立囤货任务产出不得被后续批次偷用抵扣
        {
            QueueState.ClearAll();
            int bHoard = QueueState.AllocateBatchId();
            var hoard = new CraftTask
            {
                RecipeKey = "cfg:wire",
                ProductName = "铁丝",
                ProductConfigId = 101,
                ProductYield = 1,
                BatchId = bHoard,
                IsSubTask = false,
                ForProductName = "铁丝",
                Left = 10,
                Total = 10,
            };
            hoard.UnitMaterials[1] = 3;

            int b2 = QueueState.AllocateBatchId();
            var sub2 = new CraftTask
            {
                RecipeKey = "cfg:wire",
                ProductName = "铁丝",
                ProductConfigId = 101,
                ProductYield = 1,
                BatchId = b2,
                IsSubTask = true,
                ForProductName = "电线",
                Left = 2,
                Total = 2,
            };
            sub2.UnitMaterials[1] = 3;

            var top2 = new CraftTask
            {
                RecipeKey = "cfg:cable",
                ProductName = "电线",
                ProductConfigId = 102,
                ProductYield = 1,
                BatchId = b2,
                IsSubTask = false,
                ForProductName = "电线",
                Left = 2,
                Total = 2,
            };
            top2.UnitMaterials[101] = 3; // 需 6，其中 sub2 补 2，应仍锁住仓库现成 4

            QueueState.Add(hoard);
            QueueState.Add(sub2);
            QueueState.Add(top2);
            QueueState.SyncReservedCounts();

            check("账本:独立囤货批次产出不抵消其他批次消耗",
                QueueState.GetReservedCount(101) == 4 && QueueState.GetReservedCount(1) == 36,
                $"wire={QueueState.GetReservedCount(101)} iron={QueueState.GetReservedCount(1)}");
        }

        // 3. 上游 Blocked 时防虚高预占、保住下游直连料，并阻断同批下游但不阻断其他批次；手动移除后解除阻断
        {
            QueueState.ClearAll();
            int b1 = QueueState.AllocateBatchId();
            var sub = new CraftTask
            {
                RecipeKey = "cfg:wire",
                ProductName = "铁丝",
                ProductConfigId = 101,
                ProductYield = 1,
                BatchId = b1,
                IsSubTask = true,
                ForProductName = "电线",
                Left = 3,
                Total = 3,
                Status = TaskStatus.Blocked,
                BlockedReason = "容器无空格拆分堆叠材料",
            };
            sub.UnitMaterials[1] = 3;

            var top = new CraftTask
            {
                RecipeKey = "cfg:cable",
                ProductName = "电线",
                ProductConfigId = 102,
                ProductYield = 1,
                BatchId = b1,
                IsSubTask = false,
                ForProductName = "电线",
                Left = 2,
                Total = 2,
                Status = TaskStatus.Queued,
            };
            top.UnitMaterials[101] = 3;
            top.UnitMaterials[2] = 2;

            int b2 = QueueState.AllocateBatchId();
            var other = new CraftTask
            {
                RecipeKey = "cfg:plank",
                ProductName = "木板",
                ProductConfigId = 103,
                BatchId = b2,
                Left = 1,
                Total = 1,
                Status = TaskStatus.Queued,
            };
            other.UnitMaterials[3] = 3;

            int subId = QueueState.Add(sub);
            QueueState.Add(top);
            QueueState.Add(other);
            QueueState.SyncReservedCounts();

            check("阻断:上游Blocked不占铁皮且不虚记上游待产到实物账、下游废塑料仍被锁",
                QueueState.GetReservedCount(1) == 0 &&
                QueueState.GetReservedCount(101) == 3 &&
                QueueState.GetReservedCount(2) == 4 &&
                QueueState.HasBlockedPredecessorInBatch(top) &&
                !QueueState.HasBlockedPredecessorInBatch(other),
                $"iron={QueueState.GetReservedCount(1)} wire={QueueState.GetReservedCount(101)} plastic={QueueState.GetReservedCount(2)} waitTop={QueueState.HasBlockedPredecessorInBatch(top)}");

            QueueState.Remove(subId);
            check("阻断:手动移除上游后下游解除阻断并转实物占账",
                !QueueState.HasBlockedPredecessorInBatch(top) && QueueState.GetReservedCount(101) == 6,
                $"waitTop={QueueState.HasBlockedPredecessorInBatch(top)} wire={QueueState.GetReservedCount(101)}");

            // RemoveBatch 整批移除
            int b3 = QueueState.AllocateBatchId();
            var x1 = new CraftTask { RecipeKey = "x1", ProductName = "子", BatchId = b3, IsSubTask = true, Left = 2, Total = 2 };
            x1.UnitMaterials[9] = 1;
            var x2 = new CraftTask { RecipeKey = "x2", ProductName = "父", BatchId = b3, IsSubTask = false, Left = 1, Total = 1 };
            x2.UnitMaterials[9] = 2;
            QueueState.Add(x1);
            QueueState.Add(x2);
            QueueState.SyncReservedCounts();
            int removed = QueueState.RemoveBatch(b3);
            check("RemoveBatch 整批移除并释放账本",
                removed == 2 && QueueState.GetReservedCount(9) == 0,
                $"removed={removed} res9={QueueState.GetReservedCount(9)}");
        }

        // 4. SnapshotJson 携带 batchId / sub / forName / waitingDep / makingElapsed / makingDuration
        {
            QueueState.ClearAll();
            int b = QueueState.AllocateBatchId();
            var s1 = new CraftTask { RecipeKey = "a", ProductName = "铁丝", BatchId = b, IsSubTask = true, ForProductName = "电线", Left = 2, Total = 2, Status = TaskStatus.Blocked };
            var s2 = new CraftTask { RecipeKey = "b", ProductName = "电线", BatchId = b, IsSubTask = false, ForProductName = "电线", Left = 1, Total = 1, Status = TaskStatus.Queued };
            QueueState.Add(s1);
            QueueState.Add(s2);
            QueueState.MakingElapsed = 1.25f;
            QueueState.MakingDuration = 3.5f;
            var snap = QueueState.SnapshotJson();
            check("快照含批次与真实进度字段",
                snap.Contains($"\"batchId\":{b}") &&
                snap.Contains("\"sub\":true") &&
                snap.Contains("\"forName\":\"电线\"") &&
                snap.Contains("\"waitingDep\":true") &&
                snap.Contains("\"makingElapsed\":1.25") &&
                snap.Contains("\"makingDuration\":3.50"),
                snap);
        }
    }
}
