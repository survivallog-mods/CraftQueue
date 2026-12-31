using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using GameCore.HotUpdate;
using GameCore.HotUpdate.Battle.Logic;

namespace SurvivalLog.CraftQueue;

/// <summary>
/// 游戏配方表与实时库存桥接层：
/// - 收集指定 recipeKey 可达子树的配方节点、解锁态、占格/堆叠上限与自由实物库存；
/// - 调用 RecipePlanCore 计算预览快照（含打开弹窗时缓存的 maxQty）与确认入队权威复核。
/// </summary>
internal static class RecipePlanner
{
    private static ConfigManager _cachedCm;
    private static Dictionary<int, List<Config_ProductionList>> _recipesByProduct;

    internal static void ResetCache()
    {
        _cachedCm = null;
        _recipesByProduct = null;
    }

    internal static string BuildPreviewJson(int reqId, string recipeKey)
    {
        try
        {
            if (!TryCollectSubtree(
                    recipeKey,
                    out var root,
                    out var byProd,
                    out var byRecipeId,
                    out var freeStock,
                    out var allItemIds,
                    out _,
                    out var err))
            {
                return BuildErrorPreview(reqId, recipeKey, err);
            }

            var (_, drawerCap, drawerFree) = WorkbenchOps.GetDrawerFreeCells();
            int maxQty = RecipePlanCore.CalcMaxQty(root, byProd, freeStock, 99);

            var sb = new StringBuilder(1024);
            sb.Append("{\"reqId\":").Append(reqId)
              .Append(",\"key\":\"").Append(Esc(recipeKey))
              .Append("\",\"ok\":true")
              .Append(",\"rootId\":").Append(root.RecipeId)
              .Append(",\"name\":\"").Append(Esc(root.ProductName))
              .Append("\",\"yield\":").Append(root.Yield)
              .Append(",\"isFurn\":").Append(root.IsFurniture ? "true" : "false")
              .Append(",\"maxQty\":").Append(maxQty)
              .Append(",\"drawerFree\":").Append(drawerFree)
              .Append(",\"drawerCap\":").Append(drawerCap)
              .Append(",\"nodes\":[");

            int ni = 0;
            foreach (var node in byRecipeId.Values)
            {
                if (ni++ > 0) sb.Append(',');
                sb.Append("{\"id\":").Append(node.RecipeId)
                  .Append(",\"key\":\"").Append(Esc(node.RecipeKey))
                  .Append("\",\"prodId\":").Append(node.ProductId)
                  .Append(",\"name\":\"").Append(Esc(node.ProductName))
                  .Append("\",\"yield\":").Append(node.Yield)
                  .Append(",\"unlocked\":").Append(node.Unlocked ? "true" : "false")
                  .Append(",\"lockReason\":\"").Append(Esc(node.LockReason))
                  .Append("\",\"hasDye\":").Append(node.HasDye ? "true" : "false")
                  .Append(",\"isFurn\":").Append(node.IsFurniture ? "true" : "false")
                  .Append(",\"area\":").Append(node.CellArea)
                  .Append(",\"stack\":").Append(node.StackLimit)
                  .Append(",\"mats\":[");
                int mi = 0;
                foreach (var kv in node.UnitMaterials)
                {
                    if (mi++ > 0) sb.Append(',');
                    sb.Append('[').Append(kv.Key).Append(',').Append(kv.Value).Append(']');
                }
                sb.Append("]}");
            }

            sb.Append("],\"itemNames\":{");
            int ii = 0;
            foreach (var cid in allItemIds)
            {
                if (ii++ > 0) sb.Append(',');
                sb.Append('"').Append(cid).Append("\":\"").Append(Esc(MaterialPicker.ItemName(cid))).Append('"');
            }

            sb.Append("},\"freeStock\":{");
            int si = 0;
            foreach (var cid in allItemIds)
            {
                if (si++ > 0) sb.Append(',');
                int v = freeStock.TryGetValue(cid, out var cnt) ? cnt : 0;
                sb.Append('"').Append(cid).Append("\":").Append(v);
            }
            sb.Append("}}");
            return sb.ToString();
        }
        catch (Exception e)
        {
            CraftQueuePlugin.Log.LogWarning("[CraftQueue.Planner] 预览构建异常: " + e.Message);
            return BuildErrorPreview(reqId, recipeKey, "配方数据读取异常");
        }
    }

    internal static bool PlanForEnqueue(
        string recipeKey,
        int qty,
        out PlanResult plan,
        out Dictionary<int, RecipeNode> nodeByRecipeId,
        out bool benchMatches,
        out string failMsg)
    {
        plan = null;
        nodeByRecipeId = null;
        benchMatches = false;
        failMsg = "";

        if (!TryCollectSubtree(
                recipeKey,
                out var root,
                out var byProd,
                out nodeByRecipeId,
                out var freeStock,
                out _,
                out benchMatches,
                out failMsg))
        {
            return false;
        }

        plan = RecipePlanCore.Plan(root, qty, byProd, freeStock);
        if (plan.Ok) return true;

        if (plan.HasDye)
            failMsg = "含染料变体的配方暂不支持队列";
        else if (plan.LockedRecipes.Count > 0)
            failMsg = string.Join("、", plan.LockedRecipes.Select(n => $"「{n}」配方未解锁"));
        else if (plan.MissingBase.Count > 0)
            failMsg = "基础材料不足（缺：" + string.Join("、", plan.MissingBase.Select(kv => $"{MaterialPicker.ItemName(kv.Key)}×{kv.Value}")) + "）";
        else
            failMsg = "配方不可用";
        return false;
    }

    private static bool TryCollectSubtree(
        string recipeKey,
        out RecipeNode root,
        out Dictionary<int, RecipeNode> byProductId,
        out Dictionary<int, RecipeNode> byRecipeId,
        out Dictionary<int, int> freeStock,
        out HashSet<int> allItemIds,
        out bool benchMatches,
        out string error)
    {
        root = null;
        byProductId = new Dictionary<int, RecipeNode>();
        byRecipeId = new Dictionary<int, RecipeNode>();
        freeStock = new Dictionary<int, int>();
        allItemIds = new HashSet<int>();
        benchMatches = false;
        error = "";

        var cm = WorkbenchOps.CM();
        var ttm = WorkbenchOps.TTM();
        if (cm == null || ttm == null) { error = "工作台未就绪"; return false; }

        int rootRecipeId = string.IsNullOrEmpty(recipeKey) ? 0 : CraftGate.ResolveRecipe(recipeKey);
        if (rootRecipeId <= 0) { error = "未找到对应配方"; return false; }

        var rootCfg = cm.Get_Config_ProductionList(rootRecipeId);
        if (rootCfg == null || !rootCfg.IsUseable || rootCfg.MaterialList == null || rootCfg.MaterialList.Count == 0)
        {
            error = "配方不可用";
            return false;
        }

        EnsureRecipeIndex(cm);
        root = BuildNode(rootCfg, cm, ttm, recipeKey);
        byRecipeId[root.RecipeId] = root;
        if (root.ProductId > 0) allItemIds.Add(root.ProductId);

        var visitedProds = new HashSet<int>();
        if (root.ProductId > 0) visitedProds.Add(root.ProductId);
        var queue = new Queue<RecipeNode>();
        queue.Enqueue(root);

        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            foreach (var matCid in cur.UnitMaterials.Keys)
            {
                allItemIds.Add(matCid);
                if (!visitedProds.Add(matCid)) continue;
                var subCfg = PickSubRecipe(matCid, ttm);
                if (subCfg == null) continue;
                var subKey = SafeKey(subCfg);
                var subNode = BuildNode(subCfg, cm, ttm, subKey);
                byProductId[matCid] = subNode;
                byRecipeId[subNode.RecipeId] = subNode;
                queue.Enqueue(subNode);
            }
        }

        long benchOwner = CraftGate.BenchOwner();
        benchMatches = benchOwner != 0 && IsBenchMatchingRecipe(benchOwner, cm, rootRecipeId);
        long extraOwner = benchMatches ? benchOwner : 0;

        var physical = MaterialPicker.CountAvailMapPublic(allItemIds, extraOwner);
        foreach (var cid in allItemIds)
        {
            int phys = physical.TryGetValue(cid, out var p) ? p : 0;
            int res = QueueState.GetReservedCount(cid);
            freeStock[cid] = Math.Max(0, phys - res);
        }
        return true;
    }

    private static bool IsBenchMatchingRecipe(long benchOwner, ConfigManager cm, int recipeId)
    {
        try
        {
            var im = WorkbenchOps.IM();
            var bench = im?.GetItemDataList(benchOwner);
            if (bench == null || bench.Count == 0) return false;
            var matIds = new Il2CppSystem.Collections.Generic.List<int>();
            for (int i = 0; i < bench.Count; i++)
            {
                int cid = bench[i].ItemConfigId;
                int cnt = bench[i].ItemCount;
                for (int k = 0; k < cnt; k++) matIds.Add(cid);
            }
            if (matIds.Count == 0) return false;
            var cfg = cm.GetProductionByMaterials(matIds)?.Item1;
            return cfg != null && cfg.ID == recipeId;
        }
        catch { return false; }
    }

    private static void EnsureRecipeIndex(ConfigManager cm)
    {
        if (ReferenceEquals(_cachedCm, cm) && _recipesByProduct != null) return;
        _cachedCm = cm;
        _recipesByProduct = new Dictionary<int, List<Config_ProductionList>>();
        var dict = cm._Config_ProductionList_Dict;
        if (dict == null) return;

        foreach (var kv in dict)
        {
            var cfg = kv.Value;
            if (cfg == null || !cfg.IsUseable || cfg.MaterialList == null || cfg.MaterialList.Count == 0) continue;
            if (cfg.ProductID == null || cfg.ProductID.Count == 0) continue;
            if (HasAnyDye(cfg.MaterialList)) continue;
            int prodId = cfg.ProductID[0];
            if (prodId <= 0) continue;
            if (!_recipesByProduct.TryGetValue(prodId, out var list))
                _recipesByProduct[prodId] = list = new List<Config_ProductionList>();
            list.Add(cfg);
        }
        foreach (var list in _recipesByProduct.Values)
            if (list.Count > 1) list.Sort((a, b) => a.ID.CompareTo(b.ID));
    }

    private static Config_ProductionList PickSubRecipe(int prodId, ToolTableManager ttm)
    {
        if (_recipesByProduct == null || !_recipesByProduct.TryGetValue(prodId, out var list) || list.Count == 0)
            return null;
        if (list.Count == 1) return list[0];
        for (int i = 0; i < list.Count; i++)
        {
            try { if (ttm.IsProductionCraftUnlocked(list[i])) return list[i]; } catch { }
        }
        return list[0];
    }

    private static RecipeNode BuildNode(Config_ProductionList cfg, ConfigManager cm, ToolTableManager ttm, string key)
    {
        int prodId = cfg.ProductID != null && cfg.ProductID.Count > 0 ? cfg.ProductID[0] : 0;
        int yield = CountMainProduct(cfg.ProductID, prodId);
        bool unlocked = true;
        string lockReason = "";
        try
        {
            unlocked = ttm.IsProductionCraftUnlocked(cfg);
            if (!unlocked)
            {
                var r = ttm.GetProductionCraftLockReason(cfg);
                lockReason = r switch
                {
                    ProductionCraftLockReason.LevelGated => "制造等级不足",
                    ProductionCraftLockReason.NotLearned => "尚未学习该配方",
                    ProductionCraftLockReason.ChallengeBlocked => "当前挑战限制制作",
                    _ => "配方未解锁",
                };
            }
        }
        catch { }

        Config_Item itemCfg = null;
        try { if (prodId > 0) itemCfg = cm.Get_Config_Item(prodId); } catch { }
        bool isFurn = false;
        try { if (prodId > 0) isFurn = ToolTableManager.IsFurniturePackageItem(prodId); } catch { }

        var unit = new Dictionary<int, int>();
        for (int i = 0; i < cfg.MaterialList.Count; i++)
        {
            int cid = cfg.MaterialList[i];
            unit.TryGetValue(cid, out var cur);
            unit[cid] = cur + 1;
        }

        return new RecipeNode
        {
            RecipeId = cfg.ID,
            RecipeKey = string.IsNullOrEmpty(key) ? ("cfg:" + cfg.ID) : key,
            ProductId = prodId,
            ProductName = prodId > 0 ? MaterialPicker.ItemName(prodId) : "配方",
            Yield = yield,
            Unlocked = unlocked,
            LockReason = lockReason,
            HasDye = HasAnyDye(cfg.MaterialList),
            IsFurniture = isFurn,
            CellArea = WorkbenchOps.ItemCellArea(itemCfg),
            StackLimit = Math.Max(1, itemCfg?.StackLimit ?? 1),
            UnitMaterials = unit,
        };
    }

    private static int CountMainProduct(Il2CppSystem.Collections.Generic.List<int> productIds, int mainId)
    {
        if (productIds == null || productIds.Count == 0 || mainId <= 0) return 1;
        int cnt = 0;
        for (int i = 0; i < productIds.Count; i++)
            if (productIds[i] == mainId) cnt++;
        return Math.Max(1, cnt);
    }

    private static bool HasAnyDye(Il2CppSystem.Collections.Generic.List<int> materialIds)
    {
        if (materialIds == null) return false;
        for (int i = 0; i < materialIds.Count; i++)
        {
            try { if (DyeConfig.IsDyeMaterial(materialIds[i])) return true; } catch { }
        }
        return false;
    }

    private static string SafeKey(Config_ProductionList cfg)
    {
        try { return ToolTableManager.ToProductionKey(cfg) ?? ("cfg:" + cfg.ID); }
        catch { return "cfg:" + cfg.ID; }
    }

    private static string BuildErrorPreview(int reqId, string key, string err) =>
        "{\"reqId\":" + reqId + ",\"key\":\"" + Esc(key) + "\",\"ok\":false,\"error\":\"" + Esc(err) + "\"}";

    private static string Esc(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }
}
