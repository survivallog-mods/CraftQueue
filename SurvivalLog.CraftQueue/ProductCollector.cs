using System;
using System.Collections.Generic;
using GameCore.HotUpdate;
using GameCore.HotUpdate.Battle.Logic;

namespace SurvivalLog.CraftQueue;

/// <summary>
/// 成品收尾模块：完成帧对比队列台储物格快照 diff，普通成品入工作台抽屉（满则逐件落地），
/// 家具包裹代发官方 UnpackPackagesToEntrance 拆到玄关（玄关满转抽屉，抽屉满落地）。
/// </summary>
internal static class ProductCollector
{
    private static BattleLogicWorld World()
    {
        if (!BaseSingleton<BattleLogicWorld>.IsInstanceCreated) return null;
        try { return BaseSingleton<BattleLogicWorld>.Instance; } catch { return null; }
    }

    private static ToolTableManager TTM() => World()?._ToolTableManager;
    private static ItemManager IM() => World()?._ItemManager;
    private static DropItemManager DIM() => World()?._DropItemManager;

    private static long DrawerOwner()
    {
        try { return WorkbenchDrawerConfig.DrawerOwnerId; } catch { return 0; }
    }

    internal static Dictionary<long, long> ScanProductIds(int configId, long owner)
    {
        var result = new Dictionary<long, long>();
        var im = IM();
        if (im == null || configId <= 0 || owner == 0) return result;
        try
        {
            var lst = im.GetItemDataList(owner);
            if (lst != null)
                for (int i = 0; i < lst.Count; i++)
                    try { if (lst[i].ItemConfigId == configId) result[lst[i].InstanceId] = owner; } catch { }
        }
        catch (Exception e) { CraftQueuePlugin.Log.LogWarning("[CraftQueue.Runner] 成品扫描异常: " + e.Message); }
        return result;
    }

    internal static void Collect(CraftTask t, long furnId, Dictionary<long, long> preProductIds)
    {
        if (t.ProductIconId <= 0) return;
        if (t.IsFurniture)
        {
            CollectFurniturePackages(t, furnId, preProductIds);
            return;
        }
        var cur = ScanProductIds(t.ProductIconId, furnId);
        var fresh = new List<long>();
        var owners = new Dictionary<long, long>();
        foreach (var kv in cur)
        {
            if (preProductIds != null && preProductIds.ContainsKey(kv.Key)) continue;
            fresh.Add(kv.Key);
            owners[kv.Key] = kv.Value;
        }
        if (fresh.Count == 0)
        {
            CraftQueuePlugin.Log.LogInfo($"[CraftQueue.Runner] 成品 #{t.ProductIconId} 无新增实例（官方未产出/已被取走）");
            return;
        }

        var im = IM();
        var drawerOwner = DrawerOwner();
        var byOwner = new Dictionary<long, List<long>>();
        foreach (var id in fresh)
        {
            if (!byOwner.TryGetValue(owners[id], out var list)) byOwner[owners[id]] = list = new List<long>();
            list.Add(id);
        }
        int movedTotal = 0, droppedTotal = 0;
        foreach (var g in byOwner)
        {
            int moved = 0;
            try { moved = im.TryQuickMoveItems(ToIl2Cpp(g.Value), g.Key, drawerOwner, true); } catch { }
            movedTotal += moved;
            if (moved == g.Value.Count) continue;

            var leftIds = new List<long>();
            var lst = im.GetItemDataList(g.Key);
            if (lst != null)
                for (int i = 0; i < lst.Count; i++)
                {
                    long id = 0;
                    try { id = lst[i].InstanceId; } catch { }
                    if (id != 0 && fresh.Contains(id)) leftIds.Add(id);
                }
            var dim = DIM();
            foreach (var id in leftIds)
                try { if (dim.DropItemFromBag(id)) droppedTotal++; } catch { }
        }
        CraftQueuePlugin.Log.LogInfo($"[CraftQueue.Runner] 成品入抽屉 ×{movedTotal}" + (droppedTotal > 0 ? $"，抽屉满落地 ×{droppedTotal}" : ""));
    }

    private static void CollectFurniturePackages(CraftTask t, long furnId, Dictionary<long, long> preProductIds)
    {
        var fresh = new List<long>();
        foreach (var kv in ScanProductIds(t.ProductIconId, furnId))
        {
            if (preProductIds != null && preProductIds.ContainsKey(kv.Key)) continue;
            fresh.Add(kv.Key);
        }
        if (fresh.Count == 0)
        {
            CraftQueuePlugin.Log.LogWarning($"[CraftQueue.Runner] 家具包裹 #{t.ProductIconId} 无新增实例（官方未产出/已被取走）");
            return;
        }
        int room = 0;
        try { room = TTM().GetEntranceRoom(); } catch { }
        int ok = 0;
        if (room > 0)
        {
            var deliver = new List<long>();
            for (int i = 0; i < fresh.Count && i < room; i++) deliver.Add(fresh[i]);
            try { ok = TTM().UnpackPackagesToEntrance(ToIl2Cpp(deliver)); }
            catch (Exception e) { CraftQueuePlugin.Log.LogWarning("[CraftQueue.Runner] 家具包裹投递异常: " + e.Message); }
        }
        if (ok >= fresh.Count)
        {
            CraftQueuePlugin.Log.LogInfo($"[CraftQueue.Runner] 家具包裹 #{t.ProductIconId} 拆到玄关 ×{ok}");
            return;
        }

        var im = IM();
        var byOwner = new Dictionary<long, List<long>>();
        foreach (var id in fresh)
        {
            try
            {
                var it = im.GetItemData(id);
                if (it == null) continue;
                if (!byOwner.TryGetValue(it.OwnerId, out var list)) byOwner[it.OwnerId] = list = new List<long>();
                list.Add(id);
            }
            catch { }
        }
        var drawerOwner = DrawerOwner();
        int movedTotal = 0, droppedTotal = 0;
        foreach (var g in byOwner)
        {
            int moved = 0;
            try { moved = im.TryQuickMoveItems(ToIl2Cpp(g.Value), g.Key, drawerOwner, true); } catch { }
            movedTotal += moved;
            if (moved == g.Value.Count) continue;
            var dim = DIM();
            foreach (var id in g.Value)
                try { if (im.GetItemData(id) != null && dim.DropItemFromBag(id)) droppedTotal++; } catch { }
        }
        CraftQueuePlugin.Log.LogWarning(
            $"[CraftQueue.Runner] 家具包裹 #{t.ProductIconId} 拆到玄关 ×{ok}，{fresh.Count - ok} 件未投递（玄关满/失败），转抽屉 ×{movedTotal}" +
            (droppedTotal > 0 ? $"，落地 ×{droppedTotal}" : ""));
    }

    private static Il2CppSystem.Collections.Generic.List<long> ToIl2Cpp(List<long> src)
    {
        var dst = new Il2CppSystem.Collections.Generic.List<long>(src.Count);
        foreach (var v in src) dst.Add(v);
        return dst;
    }
}
