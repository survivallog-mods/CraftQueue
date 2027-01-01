# 工作台制作队列 CraftQueue — 设计文档

> 本文档随源码存放在 mod 自己的文件夹内；每次迭代改动必须同步更新本文档。
> 初版设计：`../docs/superpowers/specs/2026-11-16-craft-queue-design.md`
> 2026-12-31 原地记账与堆叠兼容升级设计：`../docs/superpowers/specs/2026-12-31-inplace-ledger-and-stack-compat-design.md`
> 2026-12-31 行内入队、子配方一键拆解与队列顺滑度优化：`../docs/superpowers/specs/2026-12-31-recursive-recipe-queue-design.md`

## 1. 功能定位

工作台制作任务排队后台执行：入口内嵌在「制造笔记」每个已解锁配方名称右侧（列表项 + 网格详情抽屉，未解锁不显示）。
点击小图标弹窗选数量，打开瞬间一次算出并缓存最大可做数，自动递归拆解所有中间子配方、优先抵扣现有空闲半成品、合并同名分支需求、按「底层子材料 → 顶层目标」拓扑序一键入队。
入队只做内存记账（不搬入工作台抽屉，同批内部待产自动抵扣且上游挂起不引发下游雪崩），开工按需现场取料并兼容堆叠临拆，关界面继续后台无缝串行制作（0.15s 件间衔接 + 真实制作时长 CSS 平滑进度条），成品自动入工作台抽屉（满则逐件落地），家具包裹拆到玄关，精力不足整队挂起恢复续跑。官方前台制作零改动，与队列双路径并行。

## 2. 机制链

- **零轮询原生事件桥接（`QueueUi`）**：向 `WebUI_ToolTable` 的 `WebUIVm` 原生注册 `"CQ_CMD"` 回调（`WebUIVm.RegisterCallback`），前端点按钮经 `window.vuplex.postMessage` 当帧直达主线程，零 Harmony、不点 0 通信 0 计算；原 0.5s `drain()` 仅作降级兜底。
- **递归拆解与预览（`RecipePlanCore` + `RecipePlanner`）**：点击小图标时 C# 收集可达子树、解锁态（`ToolTableManager.IsProductionCraftUnlocked`）、占格与堆叠上限（`Config_Item.Size` / `StackLimit`）及自由实物库存，一次二分算出 `maxQty` 下发给弹窗缓存；弹窗改数量仅按本次操作轻刷预览清单、缺料/未解锁阻断及抽屉满格风险提醒；确认时 C# 二次实时复核并按拓扑序原子入队（顶层 `1..99`，子任务不截断 99）。
- **同批内部待产账本（`QueueState`）**：`SyncReservedCounts` 按 `(BatchId, ConfigId)` 顺序扣减同批前置子任务待产，防止连点入队产生负余量污染、防止独立囤货被跨批挪用、防止上游 `Blocked` 时下游虚高占账；同时上游 `Blocked` 时同批下游暂缓派发（面板显示「等待前置恢复」），且支持队列面板单条取消与「取消整批」。
- **派发、临拆与无缝衔接（`QueueRunner` + `MaterialPicker` + `ItemSplitOps`）**：件间错峰 `0.15s` 且到点帧级直派（不等 0.5s 轮询）；开工读取 `ToolTableData.MakingTime` / `MakingDuration`（按 `Time.timeScale` 折算墙钟时间，暂停态精确停驻）驱动前端原生 CSS 60fps 线性进度条。大堆按需由 22 参 `ItemManager.AddItem(..., ownStack: true)` 临拆，优先暂存工作台抽屉（合成容器，免受背包整理/一键入箱合并与关台清空影响，且在取料链内余量守恒），其次后台台、原容器、背包；未合并单件亦优先经 `ItemManager.OnMoveItem` 定向暂移至抽屉→后台台隔离（全满安全留原处不阻断开工）；取消或被拒原子回滚。
- **完工防吞堆与材料变动安全网（`CraftConsumeGuard`）**：Harmony 钩住 `ToolTableManager.TryCreateItem(long)` + `ItemManager.ForceRemoveItem(long)`；完工前先核验全部在制材料实例仍在且数量吻合预期（若在制期间被外部整理/搬运变动则静默复位并交队列自动重取，不弹「材料数据异常，无法制作」），被并大堆时 `ForceRemoveItem` 改为 `DecreaseItemCount(expected)` 绝不整堆删除。
- **成品归置（`ProductCollector`）**：完成帧对队列台储物格做「实例 + 堆叠数量」双维度 diff（兼顾后台台已有同名旧堆导致新产成品被堆叠吸收的场景），普通成品入抽屉（旧堆新增件直接抽离入抽屉，满则落地），家具包裹代发 `UnpackPackagesToEntrance` 拆到玄关（满转抽屉/落地）。
- **前台防抢料（`CraftGate`）**：Harmony prefix 拦截 `Ac_ToolTable_RecipeClick` / `Ac_ToolTable_CraftAgain`，按「总可用量 − `QueueState.ReservedCounts`」判定。
- **暂停抵消**：`BattleLogicWorld._lastPauseCaller == "TryCreateItem"` 且队列活跃、前台非收货/失败态时同帧 `OnResume()`。
- **红线**：不改存档、不改游戏文件、不碰 `ItemData.Locked`；读档/切档检测世界重建自动清空队列与账本，材料始终留在原处。

## 3. 模块结构

| 文件 | 职责 |
|---|---|
| `CraftQueuePlugin.cs` | 入口：启用开关、Ticker 注册、安装 `CraftGate`、`CraftConsumeGuard` 与 `QueueUi` 事件桥接 |
| `RecipePlanCore.cs` | 零 IL2CPP 依赖纯算法：递归拆解、库存抵扣、单次多产 `ceil` 与余量复用、合并与 Kahn 拓扑排序、`CalcMaxQty` 二分、抽屉峰值占格模拟 |
| `RecipePlanner.cs` | 游戏配方表与实时库存桥接：构建可达子树、解锁校验、生成预览 JSON 与确认入队权威复核 |
| `QueueState.cs` | 数据模型（`CraftTask`、`SplitRecord`）、同批内部待产实物账本、上游阻断判定、真实制作进度与快照 JSON |
| `MaterialPicker.cs` + `OwnerChainScanner.cs` | 取料容器链扫描（与官方同源）、批量库存核算、纯函数选料规划 `PlanOnePortion`、缺料明细定位与开工取料编排 |
| `ItemSplitOps.cs` | 开工按需临拆与原子并回原堆 `RollbackSplits` |
| `CraftConsumeGuard.cs` | `TryCreateItem` + `ForceRemoveItem` 防误吞整堆安全钩 |
| `ProductCollector.cs` | 完成帧单容器 diff 成品入抽屉/落地与家具包裹拆到玄关 |
| `WorkbenchOps.cs` | 工作台底层操作：真实抽屉面积占格、读取 `ToolTableData` 制作进度、找空闲后台台、复位与冻结抵消 |
| `QueueRunner.cs` | 串行调度器：一键配方树入队、单条/整批取消、上游阻断保护、0.15s 无缝衔接、真实进度同步与挂起恢复 |
| `CraftGate.cs` | 前台点配方/再造一次记账冲突拦截 |
| `QueueUi.cs` + `queueui.page.js` + `queueui.plan.js` + `queueui.picker.js` | `WebUIVm.RegisterCallback` 零轮询原生桥接、笔记行内/网格小图标挂载、三分区数量确认弹窗（本配方材料表/需配发子任务/全链路底料核对）、批次取消面板、CSS 真实平滑进度条与官方弹窗掐断 |

单测：`tests/QueueStateTests`（零依赖 console，覆盖 `RecipePlanCore` 多层合并/拓扑/多产/未解锁/环/抽屉占格、`QueueState` 同批待产账本与上游阻断、`MaterialPicker` 无堆叠/有堆叠/容器链）。
