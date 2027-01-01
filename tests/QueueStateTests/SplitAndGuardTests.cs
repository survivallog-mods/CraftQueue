using System;
using System.Collections.Generic;
using SurvivalLog.CraftQueue;

namespace SurvivalLog.CraftQueue.Tests;

internal static class SplitAndGuardTests
{
    internal static void Run(Action<string, bool, string> check)
    {
        bool SeqEq(List<long> actual, params long[] expected)
        {
            if (actual == null || actual.Count != expected.Length) return false;
            for (int i = 0; i < expected.Length; i++)
                if (actual[i] != expected[i]) return false;
            return true;
        }

        // 临拆目标容器顺序：优先抽屉（合成容器，免疫 ItemStack 整理合并与 ClearWorkbench）→ 后台制作台 → 原容器 → 背包
        var order1 = ItemSplitOps.BuildSplitTargetOrder(
            srcOwner: 100, drawerOwner: 200, bagOwner: 100, fallbackFurnId: 300);
        check("临拆目标序:优先抽屉与后台台，背包置后",
            SeqEq(order1, 200, 300, 100), string.Join(",", order1));

        var order2 = ItemSplitOps.BuildSplitTargetOrder(
            srcOwner: 500, drawerOwner: 200, bagOwner: 100, fallbackFurnId: 300);
        check("临拆目标序:原容器为柜子时仍优先抽屉→后台台→柜子→背包",
            SeqEq(order2, 200, 300, 500, 100), string.Join(",", order2));

        var order3 = ItemSplitOps.BuildSplitTargetOrder(
            srcOwner: 200, drawerOwner: 0, bagOwner: 100, fallbackFurnId: 0);
        check("临拆目标序:跳过<=0并去重",
            SeqEq(order3, 200, 100), string.Join(",", order3));

        // 未合并单件开工暂移目标序：仅在非安全容器时尝试移到抽屉→后台制作台；已在安全容器内无需搬动
        var stg1 = ItemSplitOps.BuildStageTargetOrder(origOwner: 100, drawerOwner: 200, fallbackFurnId: 300);
        check("单件暂移序:背包物品优先抽屉其次后台台",
            SeqEq(stg1, 200, 300), string.Join(",", stg1));

        var stg2 = ItemSplitOps.BuildStageTargetOrder(origOwner: 200, drawerOwner: 200, fallbackFurnId: 300);
        check("单件暂移序:已在抽屉内无需搬动",
            SeqEq(stg2), string.Join(",", stg2));

        var stg3 = ItemSplitOps.BuildStageTargetOrder(origOwner: 300, drawerOwner: 200, fallbackFurnId: 300);
        check("单件暂移序:已在后台台内无需搬动",
            SeqEq(stg3), string.Join(",", stg3));

        var stg4 = ItemSplitOps.BuildStageTargetOrder(origOwner: 500, drawerOwner: 0, fallbackFurnId: 300);
        check("单件暂移序:抽屉无效时直走后台台",
            SeqEq(stg4, 300), string.Join(",", stg4));

        var stg5 = ItemSplitOps.BuildStageTargetOrder(origOwner: 500, drawerOwner: 0, fallbackFurnId: 0);
        check("单件暂移序:无安全容器时返空留原处",
            SeqEq(stg5), string.Join(",", stg5));

        // 完工前防呆校验：缺失 / 被并大 / 被扣少均拦截
        var exp = new Dictionary<long, int> { [832] = 1, [834] = 1, [836] = 1 };

        var okAll = CraftConsumeGuard.ValidateExpectedCounts(
            exp, id => 1, out var bad0, out var act0, out var need0);
        check("完工预检:全部材料仍在且数量吻合放行",
            okAll && bad0 == 0 && act0 == 0 && need0 == 0,
            $"ok={okAll} bad={bad0}");

        // 复现 8589999832 被整理合并删掉导致 GetItemData 返回 null 的场景
        var okMissing = CraftConsumeGuard.ValidateExpectedCounts(
            exp, id => id == 832 ? null : 1, out var bad1, out var act1, out var need1);
        check("完工预检:材料实例消失拦截并报告缺失ID",
            !okMissing && bad1 == 832 && act1 == 0 && need1 == 1,
            $"ok={okMissing} bad={bad1} act={act1} need={need1}");

        // 复现材料在制作中被外部叠大（ItemCount=5 > 预期 1）导致配方不匹配的场景
        var okGrown = CraftConsumeGuard.ValidateExpectedCounts(
            exp, id => id == 834 ? 5 : 1, out var bad2, out var act2, out var need2);
        check("完工预检:材料堆叠变大拦截",
            !okGrown && bad2 == 834 && act2 == 5 && need2 == 1,
            $"ok={okGrown} bad={bad2} act={act2} need={need2}");

        var okShrunk = CraftConsumeGuard.ValidateExpectedCounts(
            new Dictionary<long, int> { [900] = 3 }, id => 2, out var bad3, out var act3, out var need3);
        check("完工预检:材料数量减少拦截",
            !okShrunk && bad3 == 900 && act3 == 2 && need3 == 3,
            $"ok={okShrunk} bad={bad3} act={act3} need={need3}");

        // 成品回收数量差：兼容后台制作台已有同名旧堆导致新增成品被堆叠吸收（无新 InstanceId）
        var d1 = ProductCollector.DiffProductCounts(
            new Dictionary<long, int>(),
            new Dictionary<long, int> { [501] = 1 });
        check("成品差:全新实例识别为 isNew",
            d1.Count == 1 && d1[0].Id == 501 && d1[0].Delta == 1 && d1[0].IsNew,
            $"count={d1.Count}");

        var d2 = ProductCollector.DiffProductCounts(
            new Dictionary<long, int> { [501] = 2 },
            new Dictionary<long, int> { [501] = 3 });
        check("成品差:旧堆叠吸收+1正确识别 delta=1",
            d2.Count == 1 && d2[0].Id == 501 && d2[0].Delta == 1 && !d2[0].IsNew,
            d2.Count > 0 ? $"id={d2[0].Id} delta={d2[0].Delta} new={d2[0].IsNew}" : "empty");

        var d3 = ProductCollector.DiffProductCounts(
            new Dictionary<long, int> { [501] = 1 },
            new Dictionary<long, int> { [501] = 4 });
        check("成品差:多产配方叠入旧堆识别 delta=3",
            d3.Count == 1 && d3[0].Id == 501 && d3[0].Delta == 3 && !d3[0].IsNew,
            d3.Count > 0 ? $"delta={d3[0].Delta}" : "empty");

        var d4 = ProductCollector.DiffProductCounts(
            new Dictionary<long, int> { [501] = 2 },
            new Dictionary<long, int> { [501] = 2 });
        check("成品差:数量未变返回空",
            d4.Count == 0, $"count={d4.Count}");

        // 缺料明细定位
        var shortPool = new List<(long id, int cid, int cnt)>
        {
            (1, 20102, 2), (2, 20104, 10), (3, 20210, 3)
        };
        var shortUnit = new Dictionary<int, int> { [20102] = 3, [20104] = 3, [20210] = 3 };
        var lacks = MaterialPicker.ComputeShortages(shortPool, shortUnit);
        check("缺料明细:精确报告容器现2需3",
            lacks.Count == 1 && lacks[0].ConfigId == 20102 && lacks[0].Have == 2 && lacks[0].Need == 3,
            $"count={lacks.Count}");
    }
}
