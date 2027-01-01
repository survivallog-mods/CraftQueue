using System;
using System.Collections.Generic;
using GameCore.HotUpdate.Battle.Logic;
using HarmonyLib;

namespace SurvivalLog.CraftQueue;

/// <summary>
/// 完工防吞堆安全网：
/// 官方 ToolTableManager.TryCreateItem 完工消耗材料走 ItemManager.ForceRemoveItem（整格删除）。
/// 若在制作进行的几秒内，队列在制材料被玩家整理/堆叠 mod 并大（ItemCount &gt; 预期消耗量），
/// 本钩拦截整堆删除，改为只扣预期消耗量（DecreaseItemCount），绝不误吞整堆材料。
/// 仅在队列自派发家具执行 TryCreateItem 时激活，对官方前台与其他系统零干预。
/// </summary>
internal static class CraftConsumeGuard
{
    private static bool _installed;
    private static long _activeFurnId;
    private static Dictionary<long, int> _activeExpected;

    [ThreadStatic] private static int _guardDepth;
    [ThreadStatic] private static Stack<bool> _pushFlags;

    internal static void Install()
    {
        if (_installed) return;
        try
        {
            var tryCreate = AccessTools.Method(typeof(ToolTableManager), "TryCreateItem", new[] { typeof(long) });
            var forceRemove = AccessTools.Method(typeof(ItemManager), "ForceRemoveItem", new[] { typeof(long) });
            if (tryCreate == null || forceRemove == null)
            {
                CraftQueuePlugin.Log?.LogWarning("[CraftQueue.Guard] 防吞堆钩未装上（TryCreateItem 或 ForceRemoveItem 缺失）");
                return;
            }

            var h = new Harmony("com.local.survivallog.craftqueue.guard");
            h.Patch(
                tryCreate,
                prefix: new HarmonyMethod(typeof(CraftConsumeGuard), nameof(TryCreateItemPrefix)),
                finalizer: new HarmonyMethod(typeof(CraftConsumeGuard), nameof(TryCreateItemFinalizer)));
            h.Patch(
                forceRemove,
                prefix: new HarmonyMethod(typeof(CraftConsumeGuard), nameof(ForceRemoveItemPrefix)));

            _installed = true;
            CraftQueuePlugin.Log?.LogInfo("[CraftQueue.Guard] 完工防吞堆安全网已挂（TryCreateItem + ForceRemoveItem）");
        }
        catch (Exception e)
        {
            CraftQueuePlugin.Log?.LogWarning("[CraftQueue.Guard] 防吞堆钩安装异常: " + e.Message);
        }
    }

    internal static void SetActive(long furnId, Dictionary<long, int> expectedCounts)
    {
        _activeFurnId = furnId;
        _activeExpected = expectedCounts != null && expectedCounts.Count > 0
            ? new Dictionary<long, int>(expectedCounts)
            : null;
    }

    internal static void ClearActive()
    {
        _activeFurnId = 0;
        _activeExpected = null;
    }

    /// <summary>纯函数：核验在制材料实例是否仍在且数量精确吻合预期（防 TryCreateItem 报材料数据异常或配方不匹配）。</summary>
    internal static bool ValidateExpectedCounts(
        IReadOnlyDictionary<long, int> expected,
        Func<long, int?> getCount,
        out long badId,
        out int actualCount,
        out int expectedCount)
    {
        badId = 0;
        actualCount = 0;
        expectedCount = 0;
        if (expected == null || expected.Count == 0 || getCount == null) return true;
        foreach (var kv in expected)
        {
            int? cur = getCount(kv.Key);
            if (!cur.HasValue || cur.Value != kv.Value)
            {
                badId = kv.Key;
                actualCount = cur ?? 0;
                expectedCount = kv.Value;
                return false;
            }
        }
        return true;
    }

    private static bool TryCreateItemPrefix(long __0)
    {
        bool pushed = false;
        try
        {
            if (__0 != 0 && __0 == _activeFurnId && _activeExpected != null)
            {
                var im = WorkbenchOps.IM();
                if (im != null && !ValidateExpectedCounts(
                        _activeExpected,
                        id =>
                        {
                            var it = im.GetItemData(id);
                            return it != null ? it.ItemCount : (int?)null;
                        },
                        out var badId, out var actual, out var expect))
                {
                    CraftQueuePlugin.Log?.LogWarning(
                        $"[CraftQueue.Guard] 后台制作材料在制期间变动（item={badId} 现={actual} 预期={expect}），跳过官方异常弹窗并安全复位");
                    WorkbenchOps.ResetFurnState(__0);
                    return false;
                }
                _guardDepth++;
                pushed = true;
            }
            return true;
        }
        catch (Exception e)
        {
            CraftQueuePlugin.Log?.LogWarning("[CraftQueue.Guard] TryCreateItem 预检异常放行: " + e.Message);
            return true;
        }
        finally
        {
            (_pushFlags ??= new Stack<bool>()).Push(pushed);
        }
    }

    private static Exception TryCreateItemFinalizer(Exception __exception)
    {
        if (_pushFlags != null && _pushFlags.Count > 0 && _pushFlags.Pop() && _guardDepth > 0)
            _guardDepth--;
        return __exception;
    }

    private static bool ForceRemoveItemPrefix(ItemManager __instance, long __0)
    {
        try
        {
            if (_guardDepth <= 0 || _activeExpected == null || __instance == null) return true;
            if (!_activeExpected.TryGetValue(__0, out int expect) || expect <= 0) return true;

            var it = __instance.GetItemData(__0);
            if (it == null || it.ItemCount <= expect) return true;

            int before = it.ItemCount;
            long owner = it.OwnerId;
            __instance.DecreaseItemCount(it, expect);
            ItemSplitOps.NotifyUpdated(it);
            ItemSplitOps.SyncBags(__instance, owner, 0);
            CraftQueuePlugin.Log?.LogInfo($"[CraftQueue.Guard] 防吞堆拦截：item={__0} 原×{before} 仅扣×{expect}");
            return false;
        }
        catch (Exception e)
        {
            CraftQueuePlugin.Log?.LogWarning("[CraftQueue.Guard] ForceRemoveItem 拦截异常放行: " + e.Message);
            return true;
        }
    }
}
