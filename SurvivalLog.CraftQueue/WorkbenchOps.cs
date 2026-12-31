using System;
using GameCore.HotUpdate;
using GameCore.HotUpdate.Battle.Logic;

namespace SurvivalLog.CraftQueue;

/// <summary>
/// 工作台底层操作：查找可用后台制作台、状态直写复位、同帧抵消官方完成冻结、运行字段与真实进度刷新。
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

    internal static int ItemCellArea(Config_Item cfg)
    {
        try
        {
            var sz = cfg?.Size;
            if (sz != null && sz.Count >= 2)
                return Math.Max(1, sz[0]) * Math.Max(1, sz[1]);
        }
        catch { }
        return 1;
    }

    internal static (int usedCells, int capCells, int freeCells) GetDrawerFreeCells()
    {
        int used = 0;
        int cap = QueueState.DrawerCap > 0 ? QueueState.DrawerCap : 120;
        try
        {
            var im = IM();
            var cm = CM();
            var drawerOwner = DrawerOwner();
            if (im != null && drawerOwner != 0)
            {
                try
                {
                    var sz = im.GetOwnerBagSize(drawerOwner);
                    int c = sz.x * sz.y;
                    if (c > 0) cap = c;
                }
                catch { }

                var items = im.GetItemDataList(drawerOwner);
                if (items != null)
                {
                    for (int i = 0; i < items.Count; i++)
                    {
                        try
                        {
                            var it = items[i];
                            if (it == null || it.ItemCount <= 0) continue;
                            var cfg = cm?.Get_Config_Item(it.ItemConfigId);
                            used += ItemCellArea(cfg);
                        }
                        catch { }
                    }
                }
            }
        }
        catch { }
        QueueState.DrawerUsed = used;
        QueueState.DrawerCap = cap;
        return (used, cap, Math.Max(0, cap - used));
    }

    /// <summary>
    /// 读取后台队列台的真实制作进度（ToolTableData.MakingTime / MakingDuration，按 timeScale 折算为墙钟秒数）。
    /// 暂停时返回 duration=0、elapsed=当前进度比例(-ratio 语义不用，保持 elapsed∈[0,1] 与 duration=0 停驻)。
    /// </summary>
    internal static bool TryReadMakingProgress(long furnId, out float wallElapsed, out float wallDuration)
    {
        wallElapsed = 0f;
        wallDuration = 0f;
        if (furnId == 0) return false;
        try
        {
            var map = TTM()?.ToolTableMap;
            if (map == null || !map.TryGetValue(furnId, out var data) || data == null) return false;
            if ((HandMadeState)data.State != HandMadeState.Making) return false;
            float rawDur = data.MakingDuration;
            if (rawDur <= 0.001f) return false;
            float rawTime = Math.Clamp(data.MakingTime, 0f, rawDur);
            float ts = UnityEngine.Time.timeScale;
            var w = World();
            if (ts <= 0.05f || (w != null && w.IsPause))
            {
                // 暂停态：用负 duration 传当前精确占比（-ratio），或置 duration=0 且 elapsed=rawTime/rawDur 供前端停驻
                wallElapsed = rawTime / rawDur;
                wallDuration = -1f;
                return true;
            }
            wallElapsed = rawTime / ts;
            wallDuration = rawDur / ts;
            return true;
        }
        catch { return false; }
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

            if (UnityEngine.Time.unscaledTime - _drawerCountAt > 5f)
            {
                _drawerCountAt = UnityEngine.Time.unscaledTime;
                GetDrawerFreeCells();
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
                data.MakingTime = 0f;
                data.MakingDuration = 0f;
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
