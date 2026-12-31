using System;
using System.Collections.Generic;
using System.Linq;
using SurvivalLog.CraftQueue;

namespace SurvivalLog.CraftQueue.Tests;

internal static class RecipePlanTests
{
    internal static void Run(Action<string, bool, string> check)
    {
        static Dictionary<int, int> M(params (int cid, int n)[] kv)
        {
            var d = new Dictionary<int, int>();
            foreach (var (cid, n) in kv) d[cid] = n;
            return d;
        }

        static RecipeNode N(
            int rid,
            int pid,
            string name,
            Dictionary<int, int> mats,
            int yield = 1,
            bool unlocked = true,
            bool hasDye = false,
            bool isFurn = false,
            int area = 1,
            int stack = 1) => new()
            {
                RecipeId = rid,
                RecipeKey = "k:" + rid,
                ProductId = pid,
                ProductName = name,
                Yield = yield,
                Unlocked = unlocked,
                LockReason = unlocked ? "" : "未解锁",
                HasDye = hasDye,
                IsFurniture = isFurn,
                CellArea = area,
                StackLimit = stack,
                UnitMaterials = mats,
            };

        static Dictionary<int, RecipeNode> ByProd(params RecipeNode[] nodes)
        {
            var d = new Dictionary<int, RecipeNode>();
            foreach (var n in nodes) d[n.ProductId] = n;
            return d;
        }

        // 1. 基本双子配方叠加：A 需 B×2、C×3，做 A×5 -> B×10, C×15, A×5
        {
            var nB = N(1, 101, "B", M((1, 2)));
            var nC = N(2, 102, "C", M((2, 1)));
            var nA = N(3, 103, "A", M((101, 2), (102, 3)));
            var byP = ByProd(nB, nC, nA);
            var stock = M((1, 100), (2, 100));

            var res = RecipePlanCore.Plan(nA, 5, byP, stock);
            check("拆解:双子配方叠加 A×5 -> B×10, C×15, A×5",
                res.Ok && res.Steps.Count == 3 &&
                res.Steps[0].ProductId == 101 && res.Steps[0].Crafts == 10 && !res.Steps[0].IsTarget &&
                res.Steps[1].ProductId == 102 && res.Steps[1].Crafts == 15 && !res.Steps[1].IsTarget &&
                res.Steps[2].ProductId == 103 && res.Steps[2].Crafts == 5 && res.Steps[2].IsTarget &&
                res.BaseNeed[1] == 20 && res.BaseNeed[2] == 15,
                $"ok={res.Ok} steps={string.Join(",", res.Steps.Select(s => s.ProductName + "x" + s.Crafts))}");
        }

        // 2. 5 层菱形依赖：同名子配方合并累加 + 拓扑序所有子节点先于父节点
        {
            // 基础: 1=铁皮, 2=废塑料, 3=碎玻璃
            // L1: 10=铁丝(铁皮3), 11=塑胶片(废塑料3), 12=容器(碎玻璃3)
            // L2: 20=电线(铁丝3+废塑料2), 21=电器元件(塑胶片1+铁丝1+容器1)
            // L3: 30=集成电路(电器元件3)
            // L4: 40=核心(电线2+集成电路1)
            // L5: 50=机器人(核心1+电线1+铁丝2)
            var r10 = N(10, 10, "铁丝", M((1, 3)));
            var r11 = N(11, 11, "塑胶片", M((2, 3)));
            var r12 = N(12, 12, "容器", M((3, 3)));
            var r20 = N(20, 20, "电线", M((10, 3), (2, 2)));
            var r21 = N(21, 21, "电器元件", M((11, 1), (10, 1), (12, 1)));
            var r30 = N(30, 30, "集成电路", M((21, 3)));
            var r40 = N(40, 40, "核心", M((20, 2), (30, 1)));
            var r50 = N(50, 50, "机器人", M((40, 1), (20, 1), (10, 2)), isFurn: true);
            var byP = ByProd(r10, r11, r12, r20, r21, r30, r40, r50);
            var stock = M((1, 500), (2, 500), (3, 500));

            var res = RecipePlanCore.Plan(r50, 1, byP, stock);
            // 需求验算：电线=2+1=3; 集成电路=1 -> 电器元件=3 -> 塑胶片=3, 容器=3; 铁丝=电线3*3 + 电器元件3*1 + 机器人直接2 = 14
            var pos = new Dictionary<int, int>();
            for (int i = 0; i < res.Steps.Count; i++) pos[res.Steps[i].ProductId] = i;
            bool topoOk =
                pos[10] < pos[20] && pos[10] < pos[21] && pos[10] < pos[50] &&
                pos[11] < pos[21] && pos[12] < pos[21] &&
                pos[21] < pos[30] && pos[20] < pos[40] && pos[30] < pos[40] &&
                pos[40] < pos[50] && pos[20] < pos[50];
            var byStep = res.Steps.ToDictionary(s => s.ProductId, s => s.Crafts);
            check("拆解:5层菱形合并与拓扑序",
                res.Ok && res.Steps.Count == 8 && topoOk &&
                byStep[10] == 14 && byStep[20] == 3 && byStep[21] == 3 && byStep[30] == 1 && byStep[40] == 1 && byStep[50] == 1,
                $"ok={res.Ok} cnt={res.Steps.Count} topo={topoOk} wire={(byStep.TryGetValue(10, out var w) ? w : -1)} cable={(byStep.TryGetValue(20, out var c) ? c : -1)}");
        }

        // 3. 大数量子任务严禁截断 99
        {
            var nB = N(1, 101, "铁丝", M((1, 1)));
            var nA = N(2, 102, "电线", M((101, 3)));
            var res = RecipePlanCore.Plan(nA, 50, ByProd(nB, nA), M((1, 500)));
            check("拆解:大数量子任务不截断99",
                res.Ok && res.Steps.Count == 2 && res.Steps[0].Crafts == 150 && res.Steps[1].Crafts == 50,
                $"b={(res.Steps.Count > 0 ? res.Steps[0].Crafts : -1)}");
        }

        // 4. 库存优先抵扣 + 库存足够时跳过未解锁子配方，不足时报未解锁
        {
            var nB = N(1, 101, "超导线圈", M((1, 2)), unlocked: false);
            var nA = N(2, 102, "高能电池", M((101, 2)));
            var byP = ByProd(nB, nA);

            var okRes = RecipePlanCore.Plan(nA, 1, byP, M((101, 2), (1, 10)));
            check("拆解:库存够用跳过未解锁子配方",
                okRes.Ok && okRes.Steps.Count == 1 && okRes.Steps[0].ProductId == 102 && okRes.LockedRecipes.Count == 0,
                $"ok={okRes.Ok} steps={okRes.Steps.Count}");

            var lockRes = RecipePlanCore.Plan(nA, 2, byP, M((101, 2), (1, 10)));
            check("拆解:库存不够时未解锁子配方阻断并指名",
                !lockRes.Ok && lockRes.LockedRecipes.Count == 1 && lockRes.LockedRecipes[0] == "超导线圈",
                $"ok={lockRes.Ok} locked={string.Join(",", lockRes.LockedRecipes)}");

            var partialB = N(1, 101, "铁丝", M((1, 3)));
            var partialA = N(2, 102, "电线", M((101, 2)));
            var partRes = RecipePlanCore.Plan(partialA, 5, ByProd(partialB, partialA), M((101, 3), (1, 30)));
            check("拆解:现成库存部分抵扣只补缺口",
                partRes.Ok && partRes.Steps[0].Crafts == 7 && partRes.Steps[0].UsedFromStock == 3 && partRes.Steps[1].Crafts == 5,
                $"crafts={(partRes.Steps.Count > 0 ? partRes.Steps[0].Crafts : -1)} used={(partRes.Steps.Count > 0 ? partRes.Steps[0].UsedFromStock : -1)}");
        }

        // 5. 多产配方 ceil 与同批菱形余量复用（不重复多造，且多产余量不误计入 UsedFromStock）
        {
            var nS = N(1, 100, "双产部件", M((1, 1)), yield: 2);
            var nX = N(2, 101, "部件X", M((100, 1)));
            var nY = N(3, 102, "部件Y", M((100, 1)));
            var nA = N(4, 103, "成品A", M((101, 1), (102, 1)));
            var res = RecipePlanCore.Plan(nA, 1, ByProd(nS, nX, nY, nA), M((1, 10)));
            var sStep = res.Steps.FirstOrDefault(s => s.ProductId == 100);
            check("拆解:单次多产余量在同批菱形分支复用且不误计已用库存",
                res.Ok && sStep.Crafts == 1 && sStep.UsedFromStock == 0 && res.BaseNeed[1] == 1,
                $"sCrafts={sStep.Crafts} used={sStep.UsedFromStock} base1={(res.BaseNeed.TryGetValue(1, out var b1) ? b1 : -1)}");

            // 混合：仓库现成 1 个 + 需总共 3 个 -> 补造 1 次(yield=2)产 2 个，UsedFromStock 精确为 1
            var nX2 = N(2, 101, "部件X", M((100, 2)));
            var resMix = RecipePlanCore.Plan(nA, 1, ByProd(nS, nX2, nY, nA), M((100, 1), (1, 10)));
            var sMix = resMix.Steps.FirstOrDefault(s => s.ProductId == 100);
            check("拆解:现成库存1+多产余量复用时UsedFromStock精确为1",
                resMix.Ok && sMix.Crafts == 1 && sMix.UsedFromStock == 1,
                $"sCrafts={sMix.Crafts} used={sMix.UsedFromStock}");
        }

        // 6. 染料变体拒绝与循环依赖防死循环
        {
            var nDyeSub = N(1, 101, "染色布", M((1, 1)), hasDye: true);
            var nTop = N(2, 102, "沙发", M((101, 1)));
            var dyeRes = RecipePlanCore.Plan(nTop, 1, ByProd(nDyeSub, nTop), M((1, 10)));
            check("拆解:含染料子配方拒绝", !dyeRes.Ok && dyeRes.HasDye, $"ok={dyeRes.Ok} dye={dyeRes.HasDye}");

            var cA = N(10, 201, "环A", M((202, 1)));
            var cB = N(11, 202, "环B", M((201, 1)));
            var cycRes = RecipePlanCore.Plan(cA, 1, ByProd(cA, cB), M());
            check("拆解:环依赖防死循环并报缺料", !cycRes.Ok && cycRes.MissingBase.ContainsKey(201), $"ok={cycRes.Ok}");
        }

        // 7. CalcMaxQty 二分计算（库存混合 + 未解锁返 0 + 上限 99）
        {
            var nB = N(1, 101, "铁丝", M((1, 3)));
            var nA = N(2, 102, "电线", M((101, 2)));
            var byP = ByProd(nB, nA);
            // 现有 3 铁丝 + 12 铁皮(可造 4 铁丝) = 总共 7 铁丝 -> 可做 3 份电线
            int max1 = RecipePlanCore.CalcMaxQty(nA, byP, M((101, 3), (1, 12)));
            check("最大可做数:混合现成半成品与基础料精确为3", max1 == 3, $"max1={max1}");

            int maxCap = RecipePlanCore.CalcMaxQty(nA, byP, M((1, 99999)));
            check("最大可做数:上限钳位99", maxCap == 99, $"maxCap={maxCap}");

            var nLock = N(1, 101, "锁料", M((1, 1)), unlocked: false);
            var nNeedLock = N(2, 102, "成品", M((101, 2)));
            int maxLock = RecipePlanCore.CalcMaxQty(nNeedLock, ByProd(nLock, nNeedLock), M((1, 99)));
            check("最大可做数:必造子配方未解锁返0", maxLock == 0, $"maxLock={maxLock}");
        }

        // 8. 抽屉峰值占格模拟（无堆叠 vs 有堆叠 vs 家具包裹不占抽屉）
        {
            // B(area=2)x4 -> 8格(无堆叠) / 2格(堆叠99); A(家具包裹) 消耗 B 后进玄关不占抽屉 -> 峰值=B刚造完时的占格
            var nBNoStack = N(1, 101, "木板", M((1, 1)), area: 2, stack: 1);
            var nAFurn = N(2, 102, "木柜包裹", M((101, 4)), isFurn: true, area: 4, stack: 1);
            var rNoStack = RecipePlanCore.Plan(nAFurn, 1, ByProd(nBNoStack, nAFurn), M((1, 10)));
            check("抽屉峰值:无堆叠木板4x2=8格且家具不占抽屉", rNoStack.Ok && rNoStack.PeakDrawerCells == 8, $"peak={rNoStack.PeakDrawerCells}");

            var nBStack = N(1, 101, "木板", M((1, 1)), area: 2, stack: 99);
            var rStack = RecipePlanCore.Plan(nAFurn, 1, ByProd(nBStack, nAFurn), M((1, 10)));
            check("抽屉峰值:堆叠99时4块木板仅占2格", rStack.Ok && rStack.PeakDrawerCells == 2, $"peak={rStack.PeakDrawerCells}");
        }
    }
}
