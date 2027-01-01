using System;
using System.Collections.Generic;
using GameCore.HotUpdate;
using GameCore.HotUpdate.Battle.Logic;
using GameCore.HotUpdate.ReduxUI;

namespace SurvivalLog.CraftQueue;

/// <summary>
/// 取料容器链扫描器：与官方工作台同源的「背包 → 可见柜子页签（+ 全屋储物）→ 工作台抽屉」发现与缓存。
/// </summary>
internal static class OwnerChainScanner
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

    internal static List<long> CollectOwners(long bagOwner, long drawerOwner)
    {
        TryRefreshUiSnapshot();
        var fallback = _hasUiSnapshot ? null : CabinetOwners();
        return MaterialPicker.BuildOwnerChain(
            bagOwner, drawerOwner, _hasUiSnapshot, _uiTabs, CraftFromHomeStorageEnabled(), _uiHomeStorages, fallback);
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
            var am = BaseSingleton<BattleLogicWorld>.Instance._AgentManager;
            var cm = WorkbenchOps.CM();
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
