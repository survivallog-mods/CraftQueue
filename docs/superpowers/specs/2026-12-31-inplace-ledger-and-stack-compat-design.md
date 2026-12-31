# CraftQueue 原地记账与堆叠兼容设计

> 日期：2026-12-31（用户已批准）
> 基线：gamekb `2026-12-30_27783103`

## 1. 意图与目标

解决两个问题：
1. 取消入队时把材料搬进工作台抽屉的步骤，改为与 `CookQueue` 一致的「原地记账、轮到再取」，材料留在原背包/柜子/抽屉里。
2. 完整兼容堆叠 mod（`ItemStack`）及官方工坊堆叠规则：无论是否安装堆叠 mod，都能正常取材、按需消耗，不拒大堆、不因并堆丢预占、不整堆误吞。

非目标：不改成品去向（普通成品仍自动入抽屉、满则落地；家具包裹仍拆到玄关）；不改存档结构（队列与账本仍在会话内存）；不修改 `ItemStack` 源码。

## 2. 方案选型

- **已选方案：按材料种类原地记账 + 开工按需临拆 + 完工防吞堆安全网**
  - 入队零搬运，按「`ConfigId -> 预占数量`」记账；若台面恰好摆着本配方材料，核验通过后调官方 `Ac_ToolTable_ClearWorkbench.SendAction()` 退回原容器。
  - 开工派发时现场选料：散件/数量≤需求的堆直接原地交 `StartProduction`（无堆叠 mod 时 0 拆堆、0 搬运）；仅数量>需求的大堆在开工瞬间用 `ItemManager.AddItem(..., ownStack: true)` 原地（或兜底容器）拆出精确份量，取消或被拒时自动并回原堆。
  - 完工防吞堆：Harmony 拦截队列自派发 `ToolTableManager.TryCreateItem` 期间的 `ItemManager.ForceRemoveItem`，若在制实例因中途整理/并堆导致 `ItemCount > 预期消耗量`，改为 `DecreaseItemCount(预期消耗量)`，绝不整堆删除。
- **否决备选**：
  - *仍搬抽屉但屏蔽并堆*：违反取消搬抽屉要求，且仍受抽屉容量限制与取消/读档残留困扰。
  - *重写官方 `StartProduction`/`TryCreateItem` 使其直接吃整堆*：侵入原版核心配方校验与扣料循环，随游戏更新维护风险高。

## 3. 关键行为与边界

- **记账口径**：`Queued` 与 `Dispatched` 任务按 `UnitMaterials[cid] * Left` 计入 `QueueState.ReservedCounts`；`Blocked` 任务不占账（避免死任务锁死其他任务）。
- **前台防抢料（`CraftGate`）**：保持开启；可用量 = `(台面 + 背包 + 关联柜子 + 抽屉，排除 Locked) 真实数量和 - ReservedCounts`。
- **制作中途材料变动**：若 `TryCreateItem` 返回 `NoReceive` 且在制实例已缺失，不扣 `Left`，回滚残留拆堆并转挂起由恢复循环重试。
- **行上限与拆分**：新增 `ItemSplitOps.cs`、`CraftConsumeGuard.cs`、`ProductCollector.cs`，确保所有模块严格符合行数约束。
