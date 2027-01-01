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

    /// <summary>
    /// 临拆暂存容器优先级（纯函数，可单测）：
    /// 优先工作台抽屉（合成容器，免疫 ItemStack 整理/合并且关台不清空，同时在取料链内保证余量账本守恒），
    /// 其次后台制作台，最后才回退原容器与玩家背包（避免在背包产生临拆碎片并被整理/一键入箱回吸）。
    /// </summary>
    internal static List<long> BuildSplitTargetOrder(
        long srcOwner,
        long drawerOwner,
        long bagOwner,
        long fallbackFurnId)
    {
        long[] raw = { drawerOwner, fallbackFurnId, srcOwner, bagOwner };
        var order = new List<long>(raw.Length);
        var seen = new HashSet<long>();
        for (int i = 0; i < raw.Length; i++)
        {
            long owner = raw[i];
            if (owner > 0 && seen.Add(owner)) order.Add(owner);
        }
        return order;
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
        var candidates = BuildSplitTargetOrder(srcOwner, drawerOwner, bagOwner, fallbackFurnId);
        for (int i = 0; i < candidates.Count; i++)
        {
            long owner = candidates[i];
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

    /// <summary>
    /// 未合并单件开工暂移目标序（纯函数，可单测）：
    /// 已在工作台抽屉或后台制作台内无需搬动；其余优先移入工作台抽屉，其次后台制作台，全满则留原处。
    /// </summary>
    internal static List<long> BuildStageTargetOrder(long origOwner, long drawerOwner, long fallbackFurnId)
    {
        var order = new List<long>(2);
        if ((drawerOwner > 0 && origOwner == drawerOwner) || (fallbackFurnId > 0 && origOwner == fallbackFurnId))
            return order;
        if (drawerOwner > 0) order.Add(drawerOwner);
        if (fallbackFurnId > 0 && fallbackFurnId != drawerOwner) order.Add(fallbackFurnId);
        return order;
    }

    internal static bool TryStageForCraft(
        ItemManager im,
        ConfigManager cm,
        long itemId,
        long drawerOwner,
        long fallbackFurnId,
        out StagedMoveRecord record)
    {
        record = default;
        try
        {
            if (im == null || cm == null || itemId <= 0) return false;
            var it = im.GetItemData(itemId);
            if (it == null || it.ItemCount <= 0 || it.Locked) return false;
            long origOwner = it.OwnerId;
            var targets = BuildStageTargetOrder(origOwner, drawerOwner, fallbackFurnId);
            if (targets.Count == 0) return false;
            var cfg = cm.Get_Config_Item(it.ItemConfigId);
            if (cfg == null) return false;

            var origPos = it.BagPos;
            for (int i = 0; i < targets.Count; i++)
            {
                long targetOwner = targets[i];
                if (!im.TryFindStackSplitPos(targetOwner, cfg, out var emptyPos)) continue;
                im.OnMoveItem(origOwner, itemId, targetOwner, emptyPos);
                var after = im.GetItemData(itemId);
                if (after != null && after.OwnerId == targetOwner)
                {
                    SyncBags(im, origOwner, targetOwner);
                    record = new StagedMoveRecord(itemId, origOwner, targetOwner, origPos.x, origPos.y);
                    return true;
                }
            }
            return false;
        }
        catch (Exception e)
        {
            CraftQueuePlugin.Log?.LogWarning("[CraftQueue.Split] 单件暂移异常: " + e.Message);
            return false;
        }
    }

    internal static void RollbackStagedMoves(ItemManager im, ConfigManager cm, List<StagedMoveRecord> moves)
    {
        if (im == null || cm == null || moves == null || moves.Count == 0) return;
        for (int i = moves.Count - 1; i >= 0; i--)
        {
            var rec = moves[i];
            try
            {
                var it = im.GetItemData(rec.ItemId);
                if (it == null || it.ItemCount <= 0 || it.OwnerId != rec.TargetOwnerId) continue;
                var cfg = cm.Get_Config_Item(it.ItemConfigId);
                if (cfg == null) continue;
                if (im.TryGetTargetBagConfig(rec.OrigOwnerId, out _, out float maxW, out bool checkBurden) && checkBurden)
                {
                    int w = ItemWeightRules.GetActualWeight(cfg, it.ItemCount, it.UseTimes, it.InstanceWeight);
                    if (im.GetBagCurrentWeight(rec.OrigOwnerId) + w > maxW) continue;
                }
                Vector2Int pos;
                if (ItemManager.IsMaterialRackOwner(rec.OrigOwnerId))
                    pos = new Vector2Int(rec.OrigX, rec.OrigY);
                else if (!im.TryFindStackSplitPos(rec.OrigOwnerId, cfg, out pos))
                    continue;

                long fromOwner = it.OwnerId;
                im.OnMoveItem(fromOwner, rec.ItemId, rec.OrigOwnerId, pos);
                if (im.GetItemData(rec.ItemId)?.OwnerId == rec.OrigOwnerId)
                    SyncBags(im, fromOwner, rec.OrigOwnerId);
            }
            catch (Exception e)
            {
                CraftQueuePlugin.Log?.LogWarning("[CraftQueue.Split] 单件暂移回滚异常: " + e.Message);
            }
        }
        moves.Clear();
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
