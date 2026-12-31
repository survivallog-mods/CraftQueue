using System;
using System.Collections.Generic;
using GameCore.HotUpdate;
using GameCore.HotUpdate.Battle.Logic;
using UnityEngine;

namespace SurvivalLog.CraftQueue;

/// <summary>
/// 开工按需拆堆与回滚工具：
/// - 仅在所选材料堆叠数 &gt; 本次需求时调用，用官方 22 参 AddItem(..., ownStack: true) 独立占格拆出精确数量，
///   不触发原版或 ItemStack 的自动回吸合并；
/// - 拆堆失败、开工被拒（精力不足等）、取消制作中任务时，将临时件安全并回原堆（原堆已不在则原地留给玩家，零丢物）。
/// </summary>
internal static class ItemSplitOps
{
    internal static bool TrySplitForCraft(
        ItemManager im,
        ConfigManager cm,
        long srcId,
        int takeCount,
        long drawerOwner,
        long bagOwner,
        long fallbackFurnId,
        out long newItemId,
        out SplitRecord record)
    {
        newItemId = 0;
        record = default;
        try
        {
            if (im == null || cm == null || srcId <= 0 || takeCount <= 0) return false;
            var src = im.GetItemData(srcId);
            if (src == null || src.ItemCount <= takeCount || src.Locked) return false;
            var cfg = cm.Get_Config_Item(src.ItemConfigId);
            if (cfg == null) return false;

            long srcOwner = src.OwnerId;
            if (!TryFindSplitTarget(im, cfg, srcOwner, drawerOwner, bagOwner, fallbackFurnId, out long targetOwner, out Vector2Int emptyPos))
                return false;

            int origLife = src.OriginalTimeLeft;
            var newItem = im.AddItem(
                targetOwner,
                src.ItemConfigId,
                takeCount,
                src.StartTime,
                src.TimeLeft,
                emptyPos,
                src.UseTimes,
                skipBagPos: false,
                timeScale: src.TimeScale,
                instanceVD: src.InstanceVD,
                instanceEffectEnd: src.InstanceEffectEnd,
                maxUseTimes: src.MaxUseTimes,
                instanceBurnValue: src.InstanceBurnValue,
                polluted: src.Polluted,
                isMapPreset: src.IsMapPreset,
                noPackage: src.NoPackage,
                instanceWeight: src.InstanceWeight,
                animalState: src.AnimalState,
                soaked: src.Soaked,
                originalTimeLeft: origLife,
                plannedLoadPos: new Il2CppSystem.Nullable<Vector2Int>(),
                ownStack: true);

            if (newItem == null || newItem.InstanceId == 0 || newItem.InstanceId == srcId)
                return false;

            newItem.TimeLeftFrac = src.TimeLeftFrac;
            if (origLife > 0) newItem.OriginalTimeLeft = origLife;

            im.DecreaseItemCount(src, takeCount);
            NotifyUpdated(src);
            NotifyUpdated(newItem);
            SyncBags(im, srcOwner, targetOwner);

            newItemId = newItem.InstanceId;
            record = new SplitRecord(newItemId, srcId, srcOwner, takeCount);
            return true;
        }
        catch (Exception e)
        {
            CraftQueuePlugin.Log?.LogWarning("[CraftQueue.Split] 拆堆异常: " + e.Message);
            return false;
        }
    }

    internal static void RollbackSplits(ItemManager im, List<SplitRecord> splits)
    {
        if (im == null || splits == null || splits.Count == 0) return;
        for (int i = splits.Count - 1; i >= 0; i--)
        {
            var rec = splits[i];
            try
            {
                var split = im.GetItemData(rec.SplitId);
                if (split == null || split.ItemCount <= 0) continue;
                var src = im.GetItemData(rec.SourceId);
                // 仅在原堆仍在、同物品且临时件未被外部合并变大时自动并回；否则原地留给玩家绝不误删
                if (src == null || src.ItemCount <= 0 || src.ItemConfigId != split.ItemConfigId || split.ItemCount != rec.Count)
                    continue;

                long splitOwner = split.OwnerId;
                long srcOwner = src.OwnerId;
                im.IncreaseItemCount(src, rec.Count);
                im.ForceRemoveItem(rec.SplitId);
                NotifyUpdated(src);
                SyncBags(im, srcOwner, splitOwner);
            }
            catch (Exception e)
            {
                CraftQueuePlugin.Log?.LogWarning("[CraftQueue.Split] 拆堆回滚异常: " + e.Message);
            }
        }
        splits.Clear();
    }

    private static bool TryFindSplitTarget(
        ItemManager im,
        Config_Item cfg,
        long srcOwner,
        long drawerOwner,
        long bagOwner,
        long fallbackFurnId,
        out long targetOwner,
        out Vector2Int pos)
    {
        long[] candidates = { srcOwner, drawerOwner, bagOwner, fallbackFurnId };
        var seen = new HashSet<long>();
        for (int i = 0; i < candidates.Length; i++)
        {
            long owner = candidates[i];
            if (owner <= 0 || !seen.Add(owner)) continue;
            try
            {
                if (im.TryFindStackSplitPos(owner, cfg, out pos))
                {
                    targetOwner = owner;
                    return true;
                }
            }
            catch { }
        }
        targetOwner = 0;
        pos = default;
        return false;
    }

    internal static void NotifyUpdated(ItemData item)
    {
        if (item == null) return;
        try { EventDispatcherTools.NotifyGlobal(EnumNotify_ItemBag.AddOrNotifyItem, ItemDataExtensions.ToDto(item)); }
        catch { }
    }

    internal static void SyncBags(ItemManager im, long ownerA, long ownerB)
    {
        try
        {
            if (ownerA > 0 && ownerB > 0 && ownerA != ownerB) im.SyncBothBags(ownerA, ownerB);
            else if (ownerA > 0) im.SyncSingleBag(ownerA);
            else if (ownerB > 0) im.SyncSingleBag(ownerB);
        }
        catch { }
    }
}
