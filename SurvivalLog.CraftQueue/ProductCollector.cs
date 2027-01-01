using System;
using System.Collections.Generic;
using GameCore.HotUpdate;
using GameCore.HotUpdate.Battle.Logic;
using UnityEngine;

namespace SurvivalLog.CraftQueue;

/// <summary>后台制作台成品回收差量项（纯数据，可离线单测）。</summary>
internal readonly record struct ProductDelta(long Id, int Delta, bool IsNew);

/// <summary>
/// 成品收尾模块：完成帧对比队列台储物格「实例 + 堆叠数量」快照 diff（兼容后台台已有同名旧堆被堆叠吸收），
/// 普通成品入工作台抽屉（满则逐件落地），家具包裹代发官方 UnpackPackagesToEntrance 拆到玄关（满转抽屉/落地）。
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
    private static ConfigManager CM() => WorkbenchOps.CM();

    private static long DrawerOwner()
    {
        try { return WorkbenchDrawerConfig.DrawerOwnerId; } catch { return 0; }
    }

    internal static Dictionary<long, int> ScanProductCounts(int configId, long owner)
    {
        var result = new Dictionary<long, int>();
        var im = IM();
        if (im == null || configId <= 0 || owner == 0) return result;
        try
        {
            var lst = im.GetItemDataList(owner);
            if (lst != null)
                for (int i = 0; i < lst.Count; i++)
                    try
                    {
                        var it = lst[i];
                        if (it != null && it.ItemConfigId == configId && it.ItemCount > 0)
                            result[it.InstanceId] = it.ItemCount;
                    }
                    catch { }
        }
        catch (Exception e) { CraftQueuePlugin.Log.LogWarning("[CraftQueue.Runner] 成品扫描异常: " + e.Message); }
        return result;
    }

    /// <summary>纯函数：比对完工前后实例数量快照，同时捕获新实例与叠入已有旧堆的新增件数。</summary>
    internal static List<ProductDelta> DiffProductCounts(
        IReadOnlyDictionary<long, int> pre,
        IReadOnlyDictionary<long, int> cur)
    {
        var deltas = new List<ProductDelta>();
        if (cur == null || cur.Count == 0) return deltas;
        foreach (var kv in cur)
        {
            if (kv.Value <= 0) continue;
            if (pre == null || !pre.TryGetValue(kv.Key, out var oldCnt))
                deltas.Add(new ProductDelta(kv.Key, kv.Value, IsNew: true));
            else if (kv.Value > oldCnt)
                deltas.Add(new ProductDelta(kv.Key, kv.Value - oldCnt, IsNew: false));
        }
        return deltas;
    }

    internal static void Collect(CraftTask t, long furnId, Dictionary<long, int> preProductCounts)
    {
        if (t.ProductIconId <= 0) return;
        var cur = ScanProductCounts(t.ProductIconId, furnId);
        var deltas = DiffProductCounts(preProductCounts, cur);
        if (deltas.Count == 0)
        {
            CraftQueuePlugin.Log.LogWarning(
                $"[CraftQueue.Runner] 成品 #{t.ProductIconId} 无新增产出（台 0x{furnId:X}，pre={preProductCounts?.Count ?? 0} cur={cur.Count}）");
            return;
        }
        if (t.IsFurniture)
        {
            CollectFurniturePackages(t, furnId, deltas);
            return;
        }

        var im = IM();
        var drawerOwner = DrawerOwner();
        var newIds = new List<long>();
        var stacked = new List<ProductDelta>();
        for (int i = 0; i < deltas.Count; i++)
        {
            if (deltas[i].IsNew) newIds.Add(deltas[i].Id);
            else stacked.Add(deltas[i]);
        }

        int movedTotal = 0, extractedTotal = 0, droppedTotal = 0;
        if (newIds.Count > 0)
        {
            int moved = 0;
            try { moved = im.TryQuickMoveItems(ToIl2Cpp(newIds), furnId, drawerOwner, true); } catch { }
            movedTotal += moved;
            if (moved < newIds.Count)
            {
                var freshSet = new HashSet<long>(newIds);
                var leftIds = new List<long>();
                var lst = im.GetItemDataList(furnId);
                if (lst != null)
                    for (int i = 0; i < lst.Count; i++)
                    {
                        long id = 0;
                        try { id = lst[i].InstanceId; } catch { }
                        if (id != 0 && freshSet.Contains(id)) leftIds.Add(id);
                    }
                var dim = DIM();
                foreach (var id in leftIds)
                    try { if (dim.DropItemFromBag(id)) droppedTotal++; } catch { }
            }
        }

        for (int i = 0; i < stacked.Count; i++)
        {
            var d = stacked[i];
            if (TryTransferStackedDelta(im, furnId, drawerOwner, d.Id, d.Delta, out bool dropped))
            {
                extractedTotal += d.Delta;
                if (dropped) droppedTotal += d.Delta;
                else movedTotal += d.Delta;
            }
        }

        var extra = extractedTotal > 0 ? $"（含旧堆抽离 ×{extractedTotal}）" : "";
        var dropMsg = droppedTotal > 0 ? $"，抽屉满落地 ×{droppedTotal}" : "";
        CraftQueuePlugin.Log.LogInfo($"[CraftQueue.Runner] 成品入抽屉 ×{movedTotal}{extra}{dropMsg}");
    }

    private static bool TryTransferStackedDelta(
        ItemManager im, long furnId, long drawerOwner, long srcId, int delta, out bool dropped)
    {
        dropped = false;
        try
        {
            var src = im?.GetItemData(srcId);
            if (src == null || src.ItemCount <= delta || delta <= 0) return false;
            bool added = false;
            if (drawerOwner > 0)
            {
                added = im.TryAddItemToBag(
                    drawerOwner, src.ItemConfigId, delta, src.StartTime, src.TimeLeft, src.UseTimes,
                    src.TimeScale, null, src.MaxUseTimes, src.InstanceVD, src.InstanceEffectEnd,
                    src.OriginalTimeLeft, src.InstanceBurnValue, src.Polluted, false, src.NoPackage,
                    false, src.InstanceWeight, src.AnimalState, src.Soaked);
            }
            if (added)
            {
                im.DecreaseItemCount(src, delta);
                ItemSplitOps.NotifyUpdated(src);
                ItemSplitOps.SyncBags(im, furnId, drawerOwner);
                return true;
            }
            // 抽屉满时临拆出独立件并落地，避免成品滞留后台制作台
            if (ItemSplitOps.TrySplitForCraft(im, CM(), srcId, delta, 0, 0, furnId, out var splitId, out _))
            {
                if (DIM().DropItemFromBag(splitId)) { dropped = true; return true; }
            }
        }
        catch (Exception e) { CraftQueuePlugin.Log.LogWarning("[CraftQueue.Runner] 叠堆成品抽离异常: " + e.Message); }
        return false;
    }

    private static void CollectFurniturePackages(CraftTask t, long furnId, List<ProductDelta> deltas)
    {
        var im = IM();
        var cm = CM();
        var fresh = new List<long>();
        for (int i = 0; i < deltas.Count; i++)
        {
            var d = deltas[i];
            if (d.IsNew) { fresh.Add(d.Id); continue; }
            for (int k = 0; k < d.Delta; k++)
                if (ItemSplitOps.TrySplitForCraft(im, cm, d.Id, 1, 0, 0, furnId, out var splitId, out _))
                    fresh.Add(splitId);
        }
        if (fresh.Count == 0)
        {
            CraftQueuePlugin.Log.LogWarning($"[CraftQueue.Runner] 家具包裹 #{t.ProductIconId} 无可投递实例");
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
