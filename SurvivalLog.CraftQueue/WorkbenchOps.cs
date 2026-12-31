using System;
using GameCore.HotUpdate;
using GameCore.HotUpdate.Battle.Logic;

namespace SurvivalLog.CraftQueue;

/// <summary>
/// 工作台底层操作：查找可用后台制作台、状态直写复位、同帧抵消官方完成冻结、运行字段刷新。
/// 与 QueueRunner 的串行状态机解耦。
/// </summary>
internal static class WorkbenchOps
{
    private static float _drawerCountAt = -999f;

    internal static BattleLogicWorld World()
    {
        if (!BaseSingleton<BattleLogicWorld>.IsInstanceCreated) return null;
        try { return BaseSingleton<BattleLogicWorld>.Instance; } catch { return null; }
    }

    internal static ToolTableManager TTM() => World()?._ToolTableManager;
    internal static ItemManager IM() => World()?._ItemManager;

    internal static ConfigManager CM()
    {
        if (!BaseSingleton<ConfigManager>.IsInstanceCreated) return null;
        try { return BaseSingleton<ConfigManager>.Instance; } catch { return null; }
    }

    internal static long DrawerOwner()
    {
        try { return WorkbenchDrawerConfig.DrawerOwnerId; } catch { return 0; }
    }

    internal static void NeutralizePauseTick(float lastQueueActivityAt)
    {
        try
        {
            var w = World();
            if (w == null || !w.IsPause) return;
            if (UnityEngine.Time.unscaledTime - lastQueueActivityAt > 2f) return;
            if (w._lastPauseCaller != "TryCreateItem") return;
            var st = QueueUi.ToolTableStatePublic();
            var furn = st?.CurrentFurnitureId ?? 0;
            var cur = HandMadeState.Idle;
            if (furn != 0 && w._ToolTableManager != null)
                cur = w._ToolTableManager.GetToolTableState(furn);
            if (cur == HandMadeState.WaitingReceive || cur == HandMadeState.NoReceive) return;
            w.OnResume();
            CraftQueuePlugin.Log.LogInfo("[CraftQueue.Runner] 官方完成冻结已同帧抵消");
        }
        catch { }
    }

    internal static void RefreshRuntimeFields()
    {
        try
        {
            var ttm = TTM();
            if (ttm.GetCraftStamina(out var cur, out var req))
            {
                QueueState.Stamina = (int)Math.Round(cur);
                if (req > 0) QueueState.CanMake = (int)(cur / req);
            }
            try
            {
                var role = World()?._AgentManager?.GetLeadingRole();
                var ac = role != null
                    ? AgentTools.GetAgentComponent<AttributeComponent>(role)
                    : null;
                int mx = ac?.GetTotalValue_Int((AttrName)103) ?? 0;
                if (mx > 0) QueueState.StaminaMax = mx;
            }
            catch { }

            var im = IM();
            if (UnityEngine.Time.unscaledTime - _drawerCountAt > 5f)
            {
                _drawerCountAt = UnityEngine.Time.unscaledTime;
                var drawerOwner = DrawerOwner();
                var items = im?.GetItemDataList(drawerOwner);
                QueueState.DrawerUsed = items?.Count ?? 0;
                try
                {
                    var sz = im.GetOwnerBagSize(drawerOwner);
                    int cap = sz.x * sz.y;
                    if (cap > 0) QueueState.DrawerCap = cap;
                }
                catch { }
            }
        }
        catch { }
    }

    internal static long FindIdleTable()
    {
        try
        {
            var map = TTM().ToolTableMap;
            var am = World()?._AgentManager;
            var cm = CM();
            var fd = cm?._Config_Furniture_Dict;
            if (map == null || am == null || fd == null) return 0;
            long openFurn = QueueUi.CurrentToolTableFurnitureId();
            int openCfg = 0;
            try
            {
                foreach (var ag in am.agentList)
                {
                    var f0 = ag?.TryCast<Furniture>();
                    if (f0 != null && f0.InstanceId == openFurn) { openCfg = f0.AgentConfigId; break; }
                }
            }
            catch { }
            long sameCfg = 0, anyBag = 0;
            foreach (var kv in map)
            {
                if (kv.Value == null) continue;
                if (kv.Key == openFurn) continue;
                if ((int)kv.Value.State != 0) continue;
                var furn = FindFurniture(am, kv.Key);
                if (furn == null) continue;
                Config_Furniture cfg = null;
                try { fd.TryGetValue(furn.AgentConfigId, out cfg); } catch { }
                var bagId = 0;
                try { if (cfg != null) bagId = cfg.BagId; } catch { }
                if (bagId <= 0) continue;
                if (openCfg != 0 && furn.AgentConfigId == openCfg && sameCfg == 0) sameCfg = kv.Key;
                if (anyBag == 0) anyBag = kv.Key;
            }
            return sameCfg != 0 ? sameCfg : anyBag;
        }
        catch (Exception e) { CraftQueuePlugin.Log.LogWarning("[CraftQueue.Runner] 找空闲台异常: " + e.Message); }
        return 0;
    }

    internal static void ResetFurnState(long furnId)
    {
        if (furnId == 0) return;
        try
        {
            var map = TTM().ToolTableMap;
            if (map != null && map.TryGetValue(furnId, out var data) && data != null)
            {
                data.State = 0;
                data.CachedItemIds?.Clear();
            }
        }
        catch (Exception e) { CraftQueuePlugin.Log.LogWarning("[CraftQueue.Runner] 复位异常: " + e.Message); }
    }

    private static Furniture FindFurniture(AgentManager am, long instanceId)
    {
        try
        {
            foreach (var ag in am.agentList)
            {
                var f = ag?.TryCast<Furniture>();
                if (f != null && f.InstanceId == instanceId) return f;
            }
        }
        catch { }
        return null;
    }
}
