using System;
using System.Collections.Generic;

namespace SurvivalLog.CraftQueue;

internal sealed class RecipeNode
{
    public int RecipeId;
    public string RecipeKey = "";
    public int ProductId;
    public string ProductName = "";
    public int Yield = 1;
    public bool Unlocked = true;
    public string LockReason = "";
    public bool HasDye;
    public bool IsFurniture;
    public int CellArea = 1;
    public int StackLimit = 1;
    public Dictionary<int, int> UnitMaterials = new();
}

internal readonly record struct PlanStep(
    int RecipeId,
    string RecipeKey,
    int ProductId,
    string ProductName,
    int Crafts,
    int Yield,
    bool IsTarget,
    bool IsFurniture,
    int UsedFromStock);

internal sealed class PlanResult
{
    public bool Ok;
    public bool HasDye;
    public readonly List<PlanStep> Steps = new();
    public readonly Dictionary<int, int> BaseNeed = new();
    public readonly Dictionary<int, int> MissingBase = new();
    public readonly List<string> LockedRecipes = new();
    public int PeakDrawerCells;
}

internal static class RecipePlanCore
{
    internal static PlanResult Plan(
        RecipeNode root,
        int qty,
        IReadOnlyDictionary<int, RecipeNode> byProductId,
        IReadOnlyDictionary<int, int> freeStock)
    {
        var result = new PlanResult();
        if (root == null || qty <= 0 || root.UnitMaterials == null || root.UnitMaterials.Count == 0)
            return result;
        if (root.HasDye)
        {
            result.HasDye = true;
            return result;
        }
        if (!root.Unlocked)
        {
            result.LockedRecipes.Add(root.ProductName);
            return result;
        }

        var stockAvail = new Dictionary<int, int>();
        if (freeStock != null)
        {
            foreach (var kv in freeStock)
                if (kv.Value > 0) stockAvail[kv.Key] = kv.Value;
        }

        var craftedLeftover = new Dictionary<int, int>();
        var usedFromStock = new Dictionary<int, int>();
        var plannedCrafts = new Dictionary<int, int>();
        var nodeByRecipeId = new Dictionary<int, RecipeNode> { [root.RecipeId] = root };
        var orderHint = new List<int>();
        var lockedSeen = new HashSet<string>(StringComparer.Ordinal);
        var visiting = new HashSet<int>();

        void ConsumeOrCraft(int itemId, int need)
        {
            if (need <= 0) return;
            int rem = need;
            // 优先消耗本批多产子配方的余量（不计入仓库已有库存抵扣）
            if (craftedLeftover.TryGetValue(itemId, out var lo) && lo > 0)
            {
                int useLo = Math.Min(lo, rem);
                craftedLeftover[itemId] = lo - useLo;
                rem -= useLo;
            }
            int have = stockAvail.TryGetValue(itemId, out var h) ? h : 0;
            int useStock = Math.Min(have, rem);
            if (useStock > 0)
            {
                stockAvail[itemId] = have - useStock;
                usedFromStock[itemId] = (usedFromStock.TryGetValue(itemId, out var u) ? u : 0) + useStock;
                rem -= useStock;
            }
            int shortfall = rem;

            RecipeNode sub = null;
            bool hasSub = byProductId != null && !visiting.Contains(itemId) && byProductId.TryGetValue(itemId, out sub) && sub != null;
            if (!hasSub)
            {
                result.BaseNeed[itemId] = (result.BaseNeed.TryGetValue(itemId, out var bn) ? bn : 0) + need;
                if (shortfall > 0)
                    result.MissingBase[itemId] = (result.MissingBase.TryGetValue(itemId, out var mb) ? mb : 0) + shortfall;
                return;
            }

            if (shortfall <= 0) return;
            if (sub.HasDye) { result.HasDye = true; return; }
            if (!sub.Unlocked)
            {
                if (lockedSeen.Add(sub.ProductName)) result.LockedRecipes.Add(sub.ProductName);
                return;
            }

            int yield = Math.Max(1, sub.Yield);
            int crafts = (shortfall + yield - 1) / yield;
            int leftover = crafts * yield - shortfall;
            if (leftover > 0)
                craftedLeftover[itemId] = (craftedLeftover.TryGetValue(itemId, out var cur) ? cur : 0) + leftover;

            nodeByRecipeId[sub.RecipeId] = sub;
            if (!plannedCrafts.ContainsKey(sub.RecipeId)) orderHint.Add(sub.RecipeId);
            plannedCrafts[sub.RecipeId] = (plannedCrafts.TryGetValue(sub.RecipeId, out var pc) ? pc : 0) + crafts;

            visiting.Add(itemId);
            foreach (var kv in sub.UnitMaterials)
                ConsumeOrCraft(kv.Key, kv.Value * crafts);
            visiting.Remove(itemId);
        }

        visiting.Add(root.ProductId);
        foreach (var kv in root.UnitMaterials)
            ConsumeOrCraft(kv.Key, kv.Value * qty);
        visiting.Remove(root.ProductId);

        plannedCrafts[root.RecipeId] = qty;
        if (!orderHint.Contains(root.RecipeId)) orderHint.Add(root.RecipeId);

        var sortedIds = TopoSort(orderHint, nodeByRecipeId);
        for (int i = 0; i < sortedIds.Count; i++)
        {
            int rid = sortedIds[i];
            var node = nodeByRecipeId[rid];
            bool isTarget = rid == root.RecipeId;
            int used = isTarget ? 0 : (usedFromStock.TryGetValue(node.ProductId, out var u) ? u : 0);
            result.Steps.Add(new PlanStep(
                rid,
                node.RecipeKey,
                node.ProductId,
                node.ProductName,
                plannedCrafts[rid],
                Math.Max(1, node.Yield),
                isTarget,
                node.IsFurniture,
                used));
        }

        result.PeakDrawerCells = EstimatePeakDrawerCells(result.Steps, nodeByRecipeId);
        result.Ok = !result.HasDye && result.LockedRecipes.Count == 0 && result.MissingBase.Count == 0;
        return result;
    }

    internal static int CalcMaxQty(
        RecipeNode root,
        IReadOnlyDictionary<int, RecipeNode> byProductId,
        IReadOnlyDictionary<int, int> freeStock,
        int cap = 99)
    {
        if (root == null || cap <= 0) return 0;
        int lo = 0, hi = cap;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (Plan(root, mid, byProductId, freeStock).Ok) lo = mid;
            else hi = mid - 1;
        }
        return lo;
    }

    internal static int EstimatePeakDrawerCells(
        IReadOnlyList<PlanStep> steps,
        IReadOnlyDictionary<int, RecipeNode> nodeByRecipeId)
    {
        if (steps == null || steps.Count == 0 || nodeByRecipeId == null) return 0;
        var added = new Dictionary<int, int>();
        var meta = new Dictionary<int, (int area, int stack)>();
        int peak = 0;

        for (int i = 0; i < steps.Count; i++)
        {
            var s = steps[i];
            if (!nodeByRecipeId.TryGetValue(s.RecipeId, out var node)) continue;
            meta[s.ProductId] = (Math.Max(1, node.CellArea), Math.Max(1, node.StackLimit));

            foreach (var kv in node.UnitMaterials)
            {
                if (added.TryGetValue(kv.Key, out var cur) && cur > 0)
                    added[kv.Key] = Math.Max(0, cur - kv.Value * s.Crafts);
            }

            if (!s.IsFurniture)
                added[s.ProductId] = (added.TryGetValue(s.ProductId, out var curP) ? curP : 0) + s.Crafts * Math.Max(1, s.Yield);

            int cells = 0;
            foreach (var kv in added)
            {
                if (kv.Value <= 0) continue;
                var (area, stack) = meta.TryGetValue(kv.Key, out var info) ? info : (1, 1);
                int stacks = (kv.Value + stack - 1) / stack;
                cells += stacks * area;
            }
            if (cells > peak) peak = cells;
        }
        return peak;
    }

    private static List<int> TopoSort(List<int> orderHint, Dictionary<int, RecipeNode> nodeByRecipeId)
    {
        var recipeByProd = new Dictionary<int, int>();
        var inDeg = new Dictionary<int, int>();
        var adj = new Dictionary<int, List<int>>();

        for (int i = 0; i < orderHint.Count; i++)
        {
            int rid = orderHint[i];
            inDeg[rid] = 0;
            adj[rid] = new List<int>();
            recipeByProd[nodeByRecipeId[rid].ProductId] = rid;
        }

        for (int i = 0; i < orderHint.Count; i++)
        {
            int rid = orderHint[i];
            foreach (var matCid in nodeByRecipeId[rid].UnitMaterials.Keys)
            {
                if (recipeByProd.TryGetValue(matCid, out var depRid) && depRid != rid)
                {
                    adj[depRid].Add(rid);
                    inDeg[rid]++;
                }
            }
        }

        var queue = new Queue<int>();
        for (int i = 0; i < orderHint.Count; i++)
            if (inDeg[orderHint[i]] == 0) queue.Enqueue(orderHint[i]);

        var sorted = new List<int>(orderHint.Count);
        var placed = new HashSet<int>();
        while (queue.Count > 0)
        {
            int cur = queue.Dequeue();
            sorted.Add(cur);
            placed.Add(cur);
            var nexts = adj[cur];
            for (int i = 0; i < nexts.Count; i++)
            {
                int nxt = nexts[i];
                inDeg[nxt]--;
                if (inDeg[nxt] == 0) queue.Enqueue(nxt);
            }
        }

        for (int i = 0; i < orderHint.Count; i++)
            if (!placed.Contains(orderHint[i])) sorted.Add(orderHint[i]);
        return sorted;
    }
}
