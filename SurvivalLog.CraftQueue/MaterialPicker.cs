using System;
using System.Collections.Generic;
using GameCore.HotUpdate;
using GameCore.HotUpdate.Battle.Logic;
using GameCore.HotUpdate.ReduxUI;

namespace SurvivalLog.CraftQueue;

/// <summary>取料/入队失败原因。</summary>
public enum PickFail
{
    None = 0,
    Shortage,     // 链上（刨除记账）材料不足
    Variant,      // 配方含染料变体材料，v1 不支持
    NoRecipe,     // 配方 id 查无
    NoSpace,      // 堆叠材料开工临拆时所有容器无空格
}

/// <summary>单份开工选料计划项（纯数据，可离线单测）。</summary>
internal readonly record struct PickPlanItem(long Id, int ConfigId, int Take, bool NeedSplit);

/// <summary>
/// 取料与账本核算器：
/// - 入队不搬材料，按真实 ItemCount 总和减去 QueueState.ReservedCounts 核算余量；
/// - 开工时现场按「背包 → 柜子 → 抽屉」凑出 1 份精确材料：无堆叠时 0 拆堆 0 搬运，有大堆时交 ItemSplitOps 临拆。
/// </summary>
internal static class MaterialPicker
{
    private static readonly HashSet<int> NonStorageBagIds = new() { 1008, 1009, 1010, 2003 };
    private static readonly HashSet<int> NonStorageFurnitureIds = new()
        { 313, 80033, 80164, 1024, 1025, 1026, 1027, 1028, 42033, 66196, 330, 384, 389, 9126 };

    private static bool _hasUiSnapshot;
    private static List<long> _uiTabs = new();
    private static List<long> _uiHomeStorages = new();
    private static List<long> _cabinetOwners = new();
    private static float _cabinetScanAt = -999f;

    internal static void ResetCache()
    {
        _hasUiSnapshot = false;
        _uiTabs = new List<long>();
        _uiHomeStorages = new List<long>();
        _cabinetOwners = new List<long>();
        _cabinetScanAt = -999f;
    }

    private static ItemManager IM() => BaseSingleton<BattleLogicWorld>.Instance._ItemManager;
    private static AgentManager AM() => BaseSingleton<BattleLogicWorld>.Instance._AgentManager;

    private static ConfigManager CM()
    {
        if (!BaseSingleton<ConfigManager>.IsInstanceCreated) return null;
        try { return BaseSingleton<ConfigManager>.Instance; } catch { return null; }
    }

    private static long DrawerOwner()
    {
        try { return WorkbenchDrawerConfig.DrawerOwnerId; } catch { return 0; }
    }

    private static long BagOwner()
    {
        try { return ActionDispatcher.GetLeadingRoleAgentId(); } catch { return 0; }
    }

    /// <summary>单份材料需求汇总（纯函数）。</summary>
    internal static Dictionary<int, int> BuildUnitMap(IReadOnlyList<int> materialIds)
    {
        var unit = new Dictionary<int, int>();
        if (materialIds == null) return unit;
        for (int i = 0; i < materialIds.Count; i++)
        {
            int cid = materialIds[i];
            unit.TryGetValue(cid, out var cur);
            unit[cid] = cur + 1;
        }
        return unit;
    }

    private static Dictionary<int, int> BuildUnitMap(Il2CppSystem.Collections.Generic.List<int> materialIds)
    {
        var unit = new Dictionary<int, int>();
        if (materialIds == null) return unit;
        for (int i = 0; i < materialIds.Count; i++)
        {
            int cid = materialIds[i];
            unit.TryGetValue(cid, out var cur);
            unit[cid] = cur + 1;
        }
        return unit;
    }

    /// <summary>纯函数：核验 (可用总量 - 已记账总量) 是否够 qty 份；不够时按 unit 键顺序返回缺料 id。</summary>
    internal static bool HasEnoughAfterReserve(
        IReadOnlyDictionary<int, int> avail,
        IReadOnlyDictionary<int, int> reserved,
        IReadOnlyDictionary<int, int> unit,
        int qty,
        out List<int> lackConfigIds)
    {
        lackConfigIds = new List<int>();
        if (unit == null || unit.Count == 0 || qty <= 0) return false;
        foreach (var kv in unit)
        {
            int have = avail != null && avail.TryGetValue(kv.Key, out var h) ? h : 0;
            int res = reserved != null && reserved.TryGetValue(kv.Key, out var r) ? r : 0;
            long need = (long)kv.Value * qty;
            if (have - res < need) lackConfigIds.Add(kv.Key);
        }
        return lackConfigIds.Count == 0;
    }

    /// <summary>
    /// 纯函数：从候选池规划 1 份开工材料。
    /// 第一遍优先整格取 cnt &lt;= left（无堆叠时 0 拆堆）；仍有缺口时第二遍从大堆（cnt &gt; left）拆出精确剩余量。
    /// 凑不齐返回 null（零副作用）。
    /// </summary>
    internal static List<PickPlanItem> PlanOnePortion(
        List<(long id, int cid, int cnt)> pool,
        Dictionary<int, int> unit)
    {
        if (pool == null || unit == null || unit.Count == 0) return null;
        var plan = new List<PickPlanItem>();
        var used = new Dictionary<long, int>();

        foreach (var kv in unit)
        {
            int cid = kv.Key;
            int left = kv.Value;
            if (left <= 0) continue;

            // 第一遍：零拆堆优先（整格消耗 avail <= left）
            for (int i = 0; i < pool.Count && left > 0; i++)
            {
                var p = pool[i];
                if (p.cid != cid) continue;
                int avail = p.cnt - (used.TryGetValue(p.id, out var u) ? u : 0);
                if (avail <= 0 || avail > left) continue;
                plan.Add(new PickPlanItem(p.id, cid, avail, NeedSplit: false));
                used[p.id] = p.cnt;
                left -= avail;
            }

            // 第二遍：按需从大堆拆出精确剩余数量（avail > left）
            if (left > 0)
            {
                for (int i = 0; i < pool.Count && left > 0; i++)
                {
                    var p = pool[i];
                    if (p.cid != cid) continue;
                    int avail = p.cnt - (used.TryGetValue(p.id, out var u) ? u : 0);
                    if (avail <= left) continue;
                    plan.Add(new PickPlanItem(p.id, cid, left, NeedSplit: true));
                    used[p.id] = (used.TryGetValue(p.id, out var u2) ? u2 : 0) + left;
                    left = 0;
                }
            }

            if (left > 0) return null;
        }
        return plan;
    }

    /// <summary>入队核验（零搬运）：校验染料变体与链上可用总量（扣除队列已记账）是否够 qty 份。</summary>
    public static bool CanEnqueue(
        Il2CppSystem.Collections.Generic.List<int> materialIds,
        int qty,
        long extraOwner,
        out Dictionary<int, int> unit,
        out PickFail fail,
        out List<int> lackIds)
    {
        unit = new Dictionary<int, int>();
        lackIds = new List<int>();
        fail = PickFail.None;
        if (materialIds == null || materialIds.Count == 0)
        {
            fail = PickFail.NoRecipe;
            return false;
        }
        for (int i = 0; i < materialIds.Count; i++)
        {
            bool isDye = false;
            try { isDye = DyeConfig.IsDyeMaterial(materialIds[i]); } catch { }
            if (isDye) { fail = PickFail.Variant; return false; }
        }
        unit = BuildUnitMap(materialIds);
        var avail = CountAvailMap(unit.Keys, extraOwner);
        if (!HasEnoughAfterReserve(avail, QueueState.ReservedCounts, unit, qty, out lackIds))
        {
            fail = PickFail.Shortage;
            return false;
        }
        return true;
    }

    /// <summary>Blocked 任务恢复核验：刨除其他已记账任务后是否至少够做 1 份。</summary>
    public static bool CanRecoverOne(Dictionary<int, int> unit)
    {
        if (unit == null || unit.Count == 0) return false;
        var avail = CountAvailMap(unit.Keys, 0);
        return HasEnoughAfterReserve(avail, QueueState.ReservedCounts, unit, 1, out _);
    }

    /// <summary>
    /// 派发前现场取 1 份开工材料：
    /// 仅对 PlanOnePortion 标为 NeedSplit 的大堆执行临拆，任一临拆失败自动回滚已拆部分（原子性）。
    /// </summary>
    public static bool AcquireForDispatch(
        Dictionary<int, int> unit,
        long fallbackFurnId,
        ISet<long> busyIds,
        out List<long> itemIds,
        out Dictionary<long, int> expectedCounts,
        out List<SplitRecord> splits,
        out PickFail fail)
    {
        itemIds = new List<long>();
        expectedCounts = new Dictionary<long, int>();
        splits = new List<SplitRecord>();
        fail = PickFail.None;

        var im = IM();
        var cm = CM();
        if (im == null || cm == null || unit == null || unit.Count == 0)
        {
            fail = PickFail.NoRecipe;
            return false;
        }

        var pool = new List<(long id, int cid, int cnt)>();
        foreach (var owner in CollectOwners())
        {
            Il2CppSystem.Collections.Generic.List<ItemData> items = null;
            try { items = im.GetItemDataList(owner); } catch { }
            if (items == null) continue;
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                if (it == null) continue;
                long iid; int cid, cnt; bool locked;
                try { iid = it.InstanceId; cid = it.ItemConfigId; cnt = it.ItemCount; locked = it.Locked; }
                catch { continue; }
                if (locked || cnt <= 0 || !unit.ContainsKey(cid)) continue;
                if (busyIds != null && busyIds.Contains(iid)) continue;
                pool.Add((iid, cid, cnt));
            }
        }

        var plan = PlanOnePortion(pool, unit);
        if (plan == null)
        {
            fail = PickFail.Shortage;
            return false;
        }

        long drawerOwner = DrawerOwner();
        long bagOwner = BagOwner();
        for (int i = 0; i < plan.Count; i++)
        {
            var p = plan[i];
            if (!p.NeedSplit)
            {
                itemIds.Add(p.Id);
                expectedCounts[p.Id] = p.Take;
                continue;
            }
            if (!ItemSplitOps.TrySplitForCraft(im, cm, p.Id, p.Take, drawerOwner, bagOwner, fallbackFurnId, out var newId, out var rec))
            {
                ItemSplitOps.RollbackSplits(im, splits);
                itemIds.Clear();
                expectedCounts.Clear();
                fail = PickFail.NoSpace;
                return false;
            }
            splits.Add(rec);
            itemIds.Add(newId);
            expectedCounts[newId] = p.Take;
        }
        return true;
    }

    public static Config_ProductionList ProductionCfg(int recipeId) => CM()?.Get_Config_ProductionList(recipeId);

    public static string ItemName(int configId)
    {
        try
        {
            var cfg = CM()?.Get_Config_Item(configId);
            if (cfg != null)
            {
                var local = cfg.ItemName_Local;
                if (!string.IsNullOrEmpty(local)) return local;
                if (!string.IsNullOrEmpty(cfg.ItemName)) return cfg.ItemName;
            }
        }
        catch { }
        return "#" + configId;
    }

    /// <summary>前台拦截用：链上（台面+背包+柜子+抽屉，排除 Locked）真实总数减去队列已记账数量。</summary>
    public static int CountAvailExcludingReserved(int configId, long extraOwner = 0)
    {
        var map = CountAvailMap(new[] { configId }, extraOwner);
        int total = map.TryGetValue(configId, out var v) ? v : 0;
        int avail = total - QueueState.GetReservedCount(configId);
        return avail > 0 ? avail : 0;
    }

    /// <summary>供 RecipePlanner 批量统计指定材料在取料容器链上的真实总数。</summary>
    internal static Dictionary<int, int> CountAvailMapPublic(IEnumerable<int> configIds, long extraOwner = 0) =>
        CountAvailMap(configIds, extraOwner);

    private static Dictionary<int, int> CountAvailMap(IEnumerable<int> configIds, long extraOwner)
    {
        var result = new Dictionary<int, int>();
        var filter = new HashSet<int>(configIds);
        if (filter.Count == 0) return result;
        var im = IM();
        var owners = CollectOwners();
        var seenOwners = new HashSet<long>(owners);
        if (extraOwner != 0 && seenOwners.Add(extraOwner)) owners.Add(extraOwner);

        for (int oi = 0; oi < owners.Count; oi++)
        {
            Il2CppSystem.Collections.Generic.List<ItemData> items = null;
            try { items = im.GetItemDataList(owners[oi]); } catch { }
            if (items == null) continue;
            for (int i = 0; i < items.Count; i++)
            {
                try
                {
                    var it = items[i];
                    if (it == null || it.Locked || it.ItemCount <= 0) continue;
                    int cid = it.ItemConfigId;
                    if (!filter.Contains(cid)) continue;
                    result.TryGetValue(cid, out var cur);
                    result[cid] = cur + it.ItemCount;
                }
                catch { }
            }
        }
        return result;
    }

    private static List<long> CollectOwners()
    {
        var bag = BagOwner();
        var drawer = DrawerOwner();
        TryRefreshUiSnapshot();
        var fallback = _hasUiSnapshot ? null : CabinetOwners();
        return BuildOwnerChain(bag, drawer, _hasUiSnapshot, _uiTabs, CraftFromHomeStorageEnabled(), _uiHomeStorages, fallback);
    }

    /// <summary>汇总取料容器序（纯函数，可单测）：背包最前、抽屉置尾、全程去重跳 0。</summary>
    internal static List<long> BuildOwnerChain(
        long bagOwner,
        long drawerOwner,
        bool hasUiSnapshot,
        IReadOnlyList<long> uiTabs,
        bool includeHomeStorages,
        IReadOnlyList<long> uiHomeStorages,
        IReadOnlyList<long> fallbackCabinets)
    {
        var owners = new List<long>();
        var seen = new HashSet<long>();
        void Append(long id)
        {
            if (id != 0 && seen.Add(id)) owners.Add(id);
        }
        void AppendAll(IReadOnlyList<long> list)
        {
            if (list == null) return;
            for (int i = 0; i < list.Count; i++)
                if (list[i] != 0 && list[i] != drawerOwner) Append(list[i]);
        }

        Append(bagOwner);
        if (hasUiSnapshot)
        {
            AppendAll(uiTabs);
            if (includeHomeStorages) AppendAll(uiHomeStorages);
        }
        else
        {
            AppendAll(fallbackCabinets);
        }
        Append(drawerOwner);
        return owners;
    }

    private static void TryRefreshUiSnapshot()
    {
        try
        {
            if (!BaseSingleton<ReduxUISystem>.IsInstanceCreated) return;
            var rus = BaseSingleton<ReduxUISystem>.Instance;
            if (rus == null || !rus.IsUIActive(QueueUi.ToolTableStateType)) return;
            var st = rus.GetStateByUI(QueueUi.ToolTableStateType)?.TryCast<State_Web_ToolTable>();
            var tabs = st?.CabinetTabs;
            if (tabs == null) return;

            var freshTabs = new List<long>(tabs.Count);
            for (int i = 0; i < tabs.Count; i++)
            {
                long owner = 0;
                try { owner = tabs[i]?.OwnerId?.Value ?? 0; } catch { }
                if (owner != 0) freshTabs.Add(owner);
            }

            var freshHome = new List<long>();
            var homes = st.HomeStorages;
            if (homes != null)
            {
                for (int i = 0; i < homes.Count; i++)
                {
                    long owner = 0;
                    try { var h = homes[i]; if (h != null) owner = h.OwnerId; } catch { }
                    if (owner != 0) freshHome.Add(owner);
                }
            }

            _uiTabs = freshTabs;
            _uiHomeStorages = freshHome;
            _hasUiSnapshot = true;
        }
        catch { }
    }

    private static bool CraftFromHomeStorageEnabled()
    {
        try
        {
            return BaseSingleton<SettingManager>.IsInstanceCreated &&
                   BaseSingleton<SettingManager>.Instance.GetCraftFromHomeStorage();
        }
        catch { return false; }
    }

    private static List<long> CabinetOwners()
    {
        var now = UnityEngine.Time.unscaledTime;
        if (now - _cabinetScanAt < 5f) return _cabinetOwners;
        _cabinetScanAt = now;
        var fresh = new List<long>();
        try
        {
            var am = AM();
            var cm = CM();
            var dict = cm?._Config_Furniture_Dict;
            int mapId = 0;
            try { mapId = am.GetHomeMapId(); } catch { }
            if (mapId == 0 || dict == null) return _cabinetOwners = fresh;
            Il2CppSystem.Collections.Generic.List<Furniture> withBag = null;
            try { withBag = am.GetFurnituresWithBag(mapId, true, true, false); } catch { }
            if (withBag == null) return _cabinetOwners = fresh;
            for (int i = 0; i < withBag.Count; i++)
            {
                Furniture furn = null;
                try { furn = withBag[i]; } catch { continue; }
                if (furn == null) continue;
                long ownerId; int cfgId;
                try { ownerId = furn.InstanceId; cfgId = furn.AgentConfigId; } catch { continue; }
                if (ownerId == 0 || NonStorageFurnitureIds.Contains(cfgId)) continue;
                Config_Furniture cfg = null;
                try { dict.TryGetValue(cfgId, out cfg); } catch { }
                int bagId = 0;
                try { if (cfg != null) bagId = cfg.BagId; } catch { }
                if (bagId <= 0 || NonStorageBagIds.Contains(bagId)) continue;
                fresh.Add(ownerId);
            }
        }
        catch (Exception e)
        {
            CraftQueuePlugin.Log.LogWarning("[CraftQueue.Picker] 柜子扫描异常: " + e.Message);
        }
        return _cabinetOwners = fresh;
    }
}
