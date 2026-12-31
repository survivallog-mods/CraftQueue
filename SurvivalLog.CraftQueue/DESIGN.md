# 工作台制作队列 CraftQueue — 设计文档

> 本文档随源码存放在 mod 自己的文件夹内；每次迭代改动必须同步更新本文档。
> 初版设计：`../docs/superpowers/specs/2026-11-16-craft-queue-design.md`
> 2026-12-31 原地记账与堆叠兼容升级设计：`../docs/superpowers/specs/2026-12-31-inplace-ledger-and-stack-compat-design.md`

## 1. 功能定位

工作台制作任务排队后台执行：入队只做内存记账（不搬入工作台抽屉，材料留在原背包/柜子/抽屉），
轮到开工时按需现场取料（兼容无堆叠与 `ItemStack`/工坊堆叠规则，大堆开工瞬间临拆精确份量），
关界面继续后台串行制作，成品自动入工作台抽屉（满则逐件落地），家具包裹拆到玄关，精力不足整队挂起恢复续跑。
官方前台制作零改动，与队列双路径并行。

## 2. 机制链

- **入队记账**：按「背包 → 柜子页签 [+ 全屋储物] → 抽屉」（排除 `Locked`）汇总各材料真实 `ItemCount` 总数，减去 `QueueState.ReservedCounts`（全部 `Queued`/`Dispatched` 任务的 `UnitMaterials × Left`）核验余量；若台面恰好摆着同配方料，核验通过后调 `Ac_ToolTable_ClearWorkbench.SendAction()` 归还原容器。零搬进抽屉，不再拒绝大堆。
- **派发与临拆**：`MaterialPicker.PlanOnePortion` 先整格取 `cnt ≤ left`（未装堆叠 mod 时 0 拆堆、0 搬运）；仍有缺口再从大堆按需由 `ItemSplitOps.TrySplitForCraft` 调官方 22 参 `ItemManager.AddItem(..., ownStack: true)` 独立占格拆出精确数量（原容器空格优先，满则兜底抽屉/背包/后台制作台），传给 `ToolTableManager.StartProduction`。拆堆失败、开工被拒（精力不足等）、制作中取消均通过 `ItemSplitOps.RollbackSplits` 原子并回原堆。
- **完工防吞堆安全网（`CraftConsumeGuard`）**：Harmony 钩住 `ToolTableManager.TryCreateItem(long)` + `ItemManager.ForceRemoveItem(long)`，仅在队列自派发家具结算期间激活；若在制实例在制作途中被整理/并堆导致 `ItemCount > expected`，改为 `DecreaseItemCount(expected)` 绝不整堆删除。若中途被外部吞失导致官方写回 `Idle`，不扣 `Left`，回滚残留临拆并转挂起自动恢复。
- **成品归置（`ProductCollector`）**：完成帧对队列台储物格做单容器 id diff，普通成品搬进抽屉（满则落地），家具包裹代发 `UnpackPackagesToEntrance` 拆到玄关（满转抽屉/落地）。
- **前台防抢料（`CraftGate`）**：Harmony prefix 拦截 `Ac_ToolTable_RecipeClick` / `Ac_ToolTable_CraftAgain`，按「总可用量 − `QueueState.ReservedCounts`」判定，避免前台动用已记账材料。
- **暂停抵消**：`BattleLogicWorld._lastPauseCaller == "TryCreateItem"` 且队列活跃、前台非收货/失败态时同帧 `OnResume()`。
- **红线**：不改存档、不改游戏文件、不碰 `ItemData.Locked`；读档/切档检测世界重建自动清空队列与账本，材料始终留在原处。

## 3. 模块结构

| 文件 | 职责 |
|---|---|
| `CraftQueuePlugin.cs` | 入口：启用开关、Ticker 注册、安装 `CraftGate` 与 `CraftConsumeGuard` |
| `QueueState.cs` | 数据模型（`CraftTask`、`SplitRecord`）、按 `ConfigId` 汇总的 `ReservedCounts` 账本与快照 JSON |
| `MaterialPicker.cs` | 取料容器链（与官方同源）、总量核算、纯函数选料规划 `PlanOnePortion` 与开工取料编排 |
| `ItemSplitOps.cs` | 开工按需临拆（`TryFindStackSplitPos` + 22 参 `AddItem(..., ownStack: true)`）与原子并回原堆 `RollbackSplits` |
| `CraftConsumeGuard.cs` | `TryCreateItem` + `ForceRemoveItem` 防误吞整堆安全钩 |
| `ProductCollector.cs` | 完成帧单容器 diff 成品入抽屉/落地与家具包裹拆到玄关 |
| `WorkbenchOps.cs` | 工作台底层操作：查找可用后台制作台、状态复位、完成冻结抵消、运行字段刷新 |
| `QueueRunner.cs` | 0.5s 串行调度器：入队、取消、派发、完成收尾、精力恢复、2s 冷却挂起恢复 |
| `CraftGate.cs` | 前台点配方/再造一次记账冲突拦截 |
| `QueueUi.cs` + `queueui.page.js` | WebUI 注入、探活、命令消费、快照推送与官方制作弹窗/遮罩同帧掐断 |

单测：`tests/QueueStateTests`（零依赖 console，`dotnet run`，覆盖账本、余量核算、无堆叠/有堆叠/混合粒度 `PlanOnePortion`、容器链顺序）。
