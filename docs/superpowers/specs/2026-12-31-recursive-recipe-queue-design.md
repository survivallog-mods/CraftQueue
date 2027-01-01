# CraftQueue 制造笔记行内入队与子配方一键拆解设计

> 日期：2026-12-31（原型与核心方案已确认）
> 基线：gamekb `2026-12-30_27783103`、CraftQueue `v1.0.3`

---

## 一页大白话摘要

- **做什么**：
  1. 把原来的工作台底部「加入队列」按钮移到右侧「制造笔记」每一行物品名称的右侧，做成一个小图标按钮（网格视图点开详情抽屉时标题旁也有同款按钮）；**未解锁的配方不显示该按钮**。
  2. 点击小图标会原地弹出「加入制作队列」确认框（不把材料搬到工作台上）：打开弹窗时一次算出最大可做数并缓存，点 `−`/`+`/手填/`最大` 不重复算上限、仅按新数量即时刷新入队清单、基础材料余量及抽屉满格风险提醒，最后确认时 C# 实时复核一次并原子入队。
  3. 确认后，只要基础材料够且相关子配方都已解锁，自动按「先底层子材料、后上层成品」的顺序把所有需要补造的子配方和目标配方一次性加入队列；仓库里已有的空闲半成品优先抵扣，只补缺口；多条分支共用同一种子材料时自动合并累加（如造 A×5 需 B×10、C×15，则按顺序入队 `B×10 → C×15 → A×5`）。
  4. 升级队列账本（同批内部待产抵扣 + 上游挂起防雪崩）并在队列面板增加「取消整批」。
  5. **优化队列衔接与进度条顺滑度**：把每件完工后的历史遗留 3 秒强制停顿缩短为 ~0.15 秒（且到达即派发，不等 0.5 秒轮询）；把前端每 250ms 盲目 `+2%` 的假进度条替换为读取游戏真实 `ToolTableData.MakingTime / MakingDuration` 并用原生 CSS 线性过渡 60fps 匀速推进。
- **不做什么**：
  - 不改变后台逐件串行制作、临拆堆叠、成品入抽屉（满则落地）、家具包裹送玄关的既有机制。
  - 不支持含染料变体的配方（保持现状，弹窗提示暂不支持）。
  - 不修改游戏存档，队列与账本仍在会话内存（读档清空，材料始终在原处）。
  - 不把子任务做成一个折叠树去大改现有队列面板结构；只在子任务上加一句轻量的「用于：XXX」来源标签。
- **你操作什么会看到什么**：
  1. 打开工作台，原底部不再有「加入队列」按钮；右侧制造笔记每一条已解锁配方的名称右侧多出一个淡金色小图标，鼠标悬停显示「加入制作队列」。未解锁的灰色带锁配方没有该图标。
  2. 点任意已解锁配方的小图标 → 立即弹出数量确认框，默认数量 1，可点 `−` / `+` / 手填 / `最大`（上限 99），改数时下方入队顺序预览、基础材料余量、抽屉满格风险警告实时刷新。
  3. 若所需某个子配方还没解锁（且现有库存不够），弹窗标红提示「`XX` 配方未解锁」，确认按钮灰掉；若基础材料不够，标红列出缺什么料、缺多少，确认按钮灰掉。
  4. 若中间产物预计峰值占格超过当前抽屉空位，弹窗出现黄色提示条提醒满格落地风险，但不阻断入队。
  5. 点「确认入队」→ 飘字提示共加入 N 项任务，打开右侧队列面板即可看到按先后顺序排好的任务（子任务带「用于：目标名」副标），可随时关界面后台自动做完。
- **待你确认**：
  - 交互原型（`design-proto/recursive-enqueue-proto.html`）已确认通过；本设计文档已补入「打开弹窗缓存 `maxQty`」「取消整批」「件间 3 秒停顿与真实进度条顺滑优化」。确认无异议后即可按实施计划开工。

---

## 1. 意图与目标

### 1.1 痛点与目标
游戏内高阶配方（如家具、机器人等，最深达 5 层嵌套、303 个配方含共享子材料）需要多层半成品。目前玩家必须先手动找到底层子配方逐个入队或制作，再回到上层配方重复操作，繁琐且容易算错数量。

本次升级的目标：
- **入口顺手**：把入队入口直接做到「制造笔记」的配方条目右侧（列表行 + 网格详情抽屉），无需先点行往工作台摆料再点底部按钮。
- **一步到位**：只要仓库已有半成品 + 底层基础材料总量足够，点击小图标 → 弹窗确认数量 → 自动递归拆解所有中间子配方、合并共享材料数量、按依赖先后顺序一键入队。
- **透明可控**：入队前就能在弹窗里看到完整执行顺序、基础材料消耗、未解锁子配方阻塞原因、以及工作台抽屉满格落地风险。

### 1.2 非目标
- 不支持染料变体配方（含 `DyeConfig.IsDyeMaterial` 材料）。
- 不改变 `MaterialPicker` 取料容器链（仍为背包 → 柜子页签 [+ 全屋储物] → 工作台抽屉，不捡地上掉落物）。
- 不改变 `ProductCollector` 成品去向（普通成品入抽屉满则落地，家具包裹拆到玄关）。
- 不做跨读档持久化（遵守套件不改存档红线）。
- 本次不新增队列面板的拖拽排序或折叠树，仅在同批次包含 ≥ 2 条任务时提供轻量的「取消整批」快捷按钮。

### 1.3 反目标（出现即算失败）
- 破坏制造笔记原生交互：列表滚动掉帧、点配方行无法摆料、点星标/展开箭头失效、hover 浮层卡死在屏幕上、弹窗输入数字时误触发游戏快捷键或把工作台关掉。
- 账本出现负数污染或抢料漏拦：一次一键入队后，再连点第二次一键入队或前台点配方时，算错剩余材料、多造或少造。
- 子任务数量被误截断：顶层选 50 个导致子配方需要 150 个时，绝不能把子任务截断成 99。
- 未解锁配方绕过解锁限制：当前配方未解锁时还露出入口，或子配方未解锁却强行入队导致后台被官方拒绝卡死。

---

## 2. 约束条件

- **基线数据实证**（`gamekb/2026-12-30_27783103`）：
  - 全表 987 条配方中可用（`IsUseable == true`）934 条，零循环依赖（DAG），最大嵌套深度 5 层。
  - 所有 33 种作为材料使用的可制造中间物品均为唯一配方、单次产出 1 个；全表仅有 3 个多产配方（弩箭×2、子弹×2/×3）及 1 个多配方物品（子弹×3 配方）。为兼容工坊 mod，拆解算法仍须通用处理环防护、单次多产 `ceil(need / yield)` 与多配方选择。
- **游戏 API 与 WebUI 约束**：
  - Vuplex `ExecuteJavaScript` 单参重载在本机静默丢弃，所有 C#→JS 调用必须走带回调重载；bootstrap 拼接须去掉末尾分号。
  - `ToolTable.html` 的 `renderRecipes` 每次刷新都会重建 `#recipe-list` 全量 DOM，收藏组与分类段可同时出现同一条配方（严禁在条目子元素上使用重复 `id`）。
  - 弹窗 `<input>` 聚焦/失焦必须向官方发 `core.UnitySendEvent('SEARCH_FOCUS', { focused: true/false })`，防止敲数字/退格/`Esc` 触发 Unity 热键。
- **工程约束**：
  - 单文件行数上限：后端 C# 模块 ≤ 500 行、前端 JS 模块 ≤ 500 行、工具模块 ≤ 300 行。
  - 新增纯逻辑模块必须通过 `tests/QueueStateTests` 零依赖单元测试覆盖核心边界。

---

## 3. 方案选型（Approaches）

针对「前端弹窗实时预览 + 后端权威入队」的架构，对比了三种方案：

| 方案 | 做法 | 优点 | 缺点 / 权衡 |
|---|---|---|---|
| **方案 A（已选）：C# 权威规划器 + 弹窗单次下发子树库存快照** | C# 实现 `RecipePlanner`（拆解、库存抵扣、拓扑排序、最大可做数、抽屉占格估算）。玩家点小图标时，C# 一次下发该配方依赖子树的结构与实时自由库存快照（约 1~2KB）；弹窗内调数量（`+`/`−`/手填/`最大`）由 JS 用同源算法 **0ms 瞬时重算预览**；点确认后 C# 用实时库存再核验一遍并原子入队。 | 调数量零延迟不闪烁；C# 保持唯一真值与并发安全（弹窗开着期间后台消耗不会导致超发）；通信流量极低。 | JS 与 C# 各有一份轻量确定性计算逻辑（约 60 行纯函数），需确保公式同源并在单测与 E2E 中对齐。 |
| **方案 B（否决）：每次改数量都往返 C# 重算** | 每次点 `+`/`−` 或输数字都推命令给 C#，C# 重算后再推快照回前端刷新弹窗。 | 只有一份计算代码。 | `QueueUi` 轮询存在往返延迟，连点 `+` 会出现异步竞态、数字跳闪，且频繁敲 WebView 脚本队列。 |
| **方案 C（否决）：全前端 JS 读页面数据拆解** | 仅靠 JS 读取游戏页面 DOM / 内存计算拆解并逐条发 `enqueue`。 | 几乎不改 C#。 | 游戏 `recipeStaticByKey` 在闭包内不可直接访问；前端拿不到 `CraftQueue` 内部预占账本与真实 `Config_Item.StackLimit` / 抽屉格数，且无法保证原子入队与待产记账。 |

**结论**：采用 **方案 A（事件直推、零轮询计算）**。不点按钮时 **0 通信、0 计算**；仅在点击小图标那一刻，通过官方原生消息链路（`core.UnitySendEvent('CQ_CMD', ...)` → Harmony Prefix 拦截 `WebUILayer.OnPageMessage`）当帧直达 C# 算 1 次并回推子树快照；弹窗内每调一次数量前端按点击事件算 1 次（< 0.05ms）；确认时再直达 C# 复核 1 次入队。原有 0.5s `drain()` 保持不变、不做高频轮询，仅作 Hook 异常时的兜底降级。

---

## 4. 核心机制设计

### 4.1 配方图索引与单配方选择（`RecipePlanner`）

从 `ConfigManager._Config_ProductionList_Dict` 懒构建（按 `ConfigManager` 实例或世界重建重置）配方索引：
- 过滤条件：`cfg != null && cfg.IsUseable && cfg.MaterialList != null && cfg.MaterialList.Count > 0 && cfg.ProductID != null && cfg.ProductID.Count > 0`。
- 单次主产出数量 `yield`：与官方 `Reducer_Web_ToolTable.CountMainProduct` 同口径——统计 `cfg.ProductID` 中等于主产出 `prodId = cfg.ProductID[0]` 的元素个数（至少为 1）。
- 染料判定：若 `cfg.MaterialList` 中任一项满足 `DyeConfig.IsDyeMaterial(cid)`，标记 `HasDye = true`（不支持队列）。
- 产生物索引 `prodId -> List<Config_ProductionList>`（仅收录 `HasDye == false` 的配方）。当某中间物品有多个配方时（兼容工坊 mod），选择优先级：
  1. 已解锁（`ToolTableManager.IsProductionCraftUnlocked(cfg) == true`）优先；
  2. 同状态下按 `cfg.ID` 升序取第一条（确定性结果，便于测试与前后端一致）。
- 解锁判定：调用官方 `ToolTableManager.IsProductionCraftUnlocked(cfg)`。若为 `false`，视为未解锁，并附带 `GetProductionCraftLockReason(cfg)`（未达到等级/未学习/挑战限制）。

### 4.2 递归拆解、库存抵扣与拓扑排序算法

给定目标配方 `rootRecipe`、目标制作份数 `qty ∈ [1, 99]`、以及当前各物品的**自由可用实物库存** `freeStock[cid]`（详见 §4.3）：

1. **自顶向下递归需求分解（带局部库存工作副本 `avail` 与访问栈 `visiting` 防环）**：
   - 定义 `ConsumeOrCraft(itemId, needCount, isRoot)`:
     - 若不是根节点：先从 `avail[itemId]` 中尽量抵扣现成库存：`use = min(avail[itemId], needCount)`，`avail[itemId] -= use`，`shortfall = needCount - use`。若 `shortfall == 0`，直接返回（**即使该中间物品的配方未解锁，只要现有库存够用也无需补造，直接放行！**）。
     - 若仍有缺口 `shortfall > 0`：查找 `itemId` 的子配方 `sub`：
       - 若无可用配方（即基础材料）或 `itemId` 已在 `visiting` 中：记录基础材料缺口 `missingBase[itemId] += shortfall`，返回。
       - 若 `sub.HasDye`：标记失败 `Variant`。
       - 若 `!sub.Unlocked`：记录未解锁子配方 `lockedRecipes.Add(sub.ProductName)`，不再继续向下拆解该支路（直接给出明确的“XX配方未解锁”原因），返回。
       - 计算本次补造次数：`crafts = ceil(shortfall / sub.Yield)`；多余产出 `leftover = crafts * sub.Yield - shortfall` 存入 `avail[itemId] += leftover`（供同一批次后续分支复用，绝不重复多造！）。
       - 累加该配方的计划制作次数：`plannedCrafts[sub.RecipeId] += crafts`。
       - 把 `itemId` 压入 `visiting`，对 `sub.UnitMaterials` 的每一项 `(matId, unitCnt)` 递归调用 `ConsumeOrCraft(matId, unitCnt * crafts, false)`，完成后弹出 `visiting`。
   - 对根节点 `rootRecipe`（制作 `qty` 份）：
     - 先校验 `rootRecipe` 自身：不可用 / `HasDye` / `!Unlocked` 直接返回失败。
     - 对 `rootRecipe.UnitMaterials` 的每一项 `(matId, unitCnt)` 调用 `ConsumeOrCraft(matId, unitCnt * qty, false)`。
     - 最后把根节点记为 `plannedCrafts[rootRecipe.RecipeId] = qty`（顶层目标始终按玩家要求制作 `qty` 份，不因仓库里已有成品 A 而少造 A）。

2. **顺序与合并（拓扑排序）**：
   - 上述递归中，所有同名中间配方已经自然**合并叠加**到同一个 `plannedCrafts[recipeId]` 计数里（例如多条分支各缺 3 个和 7 个铁丝，合并后只生成一条 `铁丝×10` 任务，且**不设 99 上限截断**）。
   - 对 `plannedCrafts` 中所有待制作配方构建依赖边 `子配方 -> 父配方`（若父配方的 `UnitMaterials` 包含子配方的 `ProductConfigId`），运行 Kahn 拓扑排序（同层按首次出现顺序稳定打破平手），保证：
     - 所有底层基础子配方排在最前面；
     - 任一父配方一定排在它依赖的所有子配方之后；
     - 目标配方 `rootRecipe` 一定排在最后一位。
   - **例**：A 需 B×2、C×3，做 A×5，仓库 B=0、C=0 → 输出顺序 `[B×10, C×15, A×5]`；若仓库已有 B=3 → 输出 `[B×7, C×15, A×5]`，同时预占 3 个现成 B。

3. **最大可做份数 `maxQty` 计算与缓存**：
   - 仅在**打开弹窗的那一刻**由 C# 在 `[0, 99]` 上对 `CanPlan(rootRecipe, mid)` 做一次二分查找（最多 7 次试算，耗时 < 0.1ms），把结果 `maxQty` 随预览快照一次性发给前端缓存。
   - 弹窗打开期间，点 `最大` 按钮直接填入缓存的 `maxQty`（不再重复做二分查找）；点 `+` / `−` 或修改数字仅在本次点击/输入事件里做一次 O(节点数) 轻量拆解以更新预览清单与抽屉风险条；最终点击「确认入队」时由 C# 用当下最新库存复核一次并原子入队。

### 4.3 批量内部待产账本（`QueueState.SyncReservedCounts` 升级）

为了彻底消除多任务依赖入队时的「负库存污染」和「误挪用独立囤货」问题，给 `CraftTask` 新增以下字段：
- `int ProductConfigId`：主产物 `ConfigId`（便于账本与成品归置统一）。
- `int ProductYield = 1`：单次制作产出件数（默认 1）。
- `int BatchId`：同一次入队生成的批次编号（独立单任务也有自己的唯一 `BatchId`）。
- `bool IsSubTask`：是否为自动拆解补造的子任务（顶层目标为 `false`，前置子配方为 `true`）。
- `string ForProductName = ""`：子任务服务于哪个最终目标成品名（队列面板副标显示 `用于：XXX`）。

**账本计算规则（`QueueState.SyncReservedCounts`，纯函数可单测）**：
按 `Tasks` 的实际执行顺序遍历全部 `Left > 0` 且未完成（`Queued` / `Dispatched` / `Blocked`）的任务，维护按 `(BatchId, ConfigId)` 隔离的内部待产池 `batchPending`：
1. 若当前任务 `t` 为 `Blocked`：
   - 它自己消耗的材料**不计入** `ReservedCounts`（延续原设计：挂起任务不锁死别的任务）。
   - 若 `t.IsSubTask && t.ProductConfigId > 0`，仍将其尚未产出的数量 `t.ProductYield * t.Left` 计入 `batchPending[(t.BatchId, t.ProductConfigId)]`——这样同批下游处于等待态的任务**不会把上游尚未产出的半成品虚记成实物预占**，同时又能保住下游对其他直连材料（如废塑料）和已有现成半成品的正常预占。
2. 若当前任务 `t` 为 `Queued` 或 `Dispatched`：
   - 对 `t` 的每一项消耗 `(cid, unitCnt)`，`need = unitCnt * t.Left`：
     - 若 `batchPending` 中同 `t.BatchId` 且同 `cid` 有余量 `p > 0`：先扣内部待产 `fromPending = min(p, need)`，`batchPending[(t.BatchId, cid)] -= fromPending`，`need -= fromPending`。
     - 剩余 `need > 0` 累加到 `ReservedCounts[cid] += need`（这才是真正需要锁住的**现有实物库存**）。
   - 若 `t.IsSubTask && t.ProductConfigId > 0`：
     - 将本子任务尚未产出的数量加入同批内部池：`batchPending[(t.BatchId, t.ProductConfigId)] += t.ProductYield * t.Left`。
     - （顶层目标任务 `IsSubTask == false` 的产出**不进入**内部池，确保玩家之前单独排队的囤货永远不会被后续任务偷走抵扣。）

**同批次前置阻断保护（`QueueRunner.Poll` 调度防雪崩）**：
- 选择下一个可派发任务时，若某 `Queued` 任务的同一 `BatchId` 中存在**排在它前面且处于 `Blocked` 状态**的任务，则跳过本条任务（不抢跑下游，避免上游临时缺拆堆空格导致下游十几条任务连环报错变红），转而允许**其他独立批次**的 `Queued` 任务继续执行；一旦上游 `Blocked` 任务自动恢复并完成，本批下游自动无缝接续。
- 若玩家**手动取消**了上游子任务（上游已不在队列中），不再阻断下游；轮到下游开工时按现成材料能做几件做几件，不足时自动转 `Blocked` 并退出占账。

**生命周期验证**：
- 刚入队 `[#1 铁丝×3 (子), #2 电线×2 (顶, 需6铁丝)]`（仓库已有 3 铁丝）：`#1` 内部待产 `+3` → `#2` 需 6 扣内部 3 → `ReservedCounts[铁丝] = 3`。自由实物 = `3 - 3 = 0`（现有 3 个被保护，不出现负数）。
- `#1` 做完 1 个铁丝入抽屉（实物变 4，`#1.Left` 变 2）：内部待产 `+2` → `#2` 需 6 扣内部 2 → `ReservedCounts[铁丝] = 4`。自由实物 = `4 - 4 = 0`（刚造出来的铁丝立刻被账本保护，前台抢不走）。
- `#1` 全部做完出队（实物变 6）：`ReservedCounts[铁丝] = 6`，自由实物 = `6 - 6 = 0`。
- `#1` 被手动取消出队（实物仍 3）：`ReservedCounts[铁丝] = 6`；到 `#2` 开工时先消耗完现有 3 个做 1 件，剩 1 件缺料自动转 `Blocked` 并退出占账。

**可用库存查询**：
- 无论是 `RecipePlanner` 拆解还是前台 `CraftGate`，自由实物库存均统一为 `max(0, PhysicalCount(cid) - QueueState.GetReservedCount(cid))`。
- 若入队时工作台台面恰好摆着与当前 `rootRecipe` 匹配的材料（玩家先点了该行再点小图标），与原版一样把台面料计入本次规划可用量，并在原子入队成功后调 `Ac_ToolTable_ClearWorkbench.SendAction()` 归还原容器。

### 4.4 抽屉满格风险估算与真实占格修正

1. **修正 `WorkbenchOps` 抽屉占格统计**：
   - 将 `DrawerUsed` 从原来的 `items.Count`（件数）改为真实占格面积：`sum(itemWidth * itemHeight)`（读取 `Config_Item.Size`，缺省 `1×1`），保证队列面板底部进度条和弹窗空位读数准确。
   - 计算抽屉剩余格数：`drawerFree = max(0, DrawerCap - DrawerUsed)`。
2. **模拟本次入队抽屉峰值新增占格（`EstimatePeakDrawerCells`）**：
   - 已知计划任务序列 `steps[0..k-1]` 及每个产物 `cid` 的 `cellArea = w * h`、`stackLimit = max(1, cfg.StackLimit)`、`isFurniture`：
   - 维护临时抽屉新增量 `addedCount[cid]`，顺序走一遍每个步骤 `s`：
     - 先扣除本步骤消耗掉的、之前由本批次造进抽屉的中间产物：`addedCount[mat] = max(0, addedCount[mat] - matNeed)`；
     - 再加上本步骤产出（家具包裹走玄关，不计入抽屉；普通成品 `addedCount[s.ProductId] += s.Crafts * s.Yield`）；
     - 计算此刻抽屉新增占格 = `sum(ceil(cnt / stackLimit) * cellArea)`，更新峰值 `peakCells = max(peakCells, curCells)`。
   - **触发黄色提示条件**：`peakCells > drawerFree`（或者 `drawerFree == 0 && peakCells > 0`）。
   - 提示文案明确说明原因与后果：
     > 工作台抽屉空位可能不足（当前剩 `X` 格，预计中间产物最多占 `Y` 格）。抽屉满时成品会掉在地上，后续配方可能因找不到材料而暂停，建议先清理抽屉。
   - 提示为**非阻断警告**（玩家仍可点确认入队，比如打算边做边清抽屉）。

### 4.5 件间无缝衔接与真实平滑进度条优化

排查旧版「制作完一件要等一会儿才开始下一件、进度条卡顿不顺滑」发现两个明确根因：
1. **3 秒硬编码停顿（真实制作延迟）**：`QueueRunner.CollectIfFinished` 中历史遗留 `_resumeAt = now + 3f`（早期为缓解 40KB 重发与全容器扫描卡顿所加），叠加 `Poll()` 0.5 秒轮询导致每件之间空等 **3.0~3.5 秒**。
   - **优化**：将件间错峰间隔缩至 `0.15f`（仅给游戏官方完成通知让出 1~2 帧，同时不影响 `QueueState.JustDoneAt` 独立的 3 秒弹窗掐断窗口）；并在 `FastPoll()` 中增加到期快通道——只要 `_busyFurnId == 0` 且存在可派发 `Queued` 任务且 `now >= _resumeAt`，立刻触发 `Poll()` 派发下一件（不再傻等 0.5 秒轮询门闩），并立即推送快照给前端。
2. **250ms 盲猜 `+2%` 假进度条（动画卡顿脱节）**：旧版 `queueui.page.js` 未读取游戏真实进度，仅用 `setInterval(..., 250)` 每步盲加 `2%`（走满需 12.5 秒，远慢于实际 2~4 秒制作时间，且每次 `left` 变化触发整块 `innerHTML` 重建把进度条瞬间归零）。
   - **优化**：
     - C# 在任务派发后从游戏 `ToolTableManager.ToolTableMap[_busyFurnId]` 读取原生字段 `MakingTime` 与 `MakingDuration`（存入 `QueueState.MakingElapsed` / `QueueState.MakingDuration` 及开工时间戳，写入快照 `makingElapsed` / `makingDuration` 字段）。
     - 前端收到在制任务时，读取真实剩余时间 `rem = max(0.05, dur - elapsed)` 与当前百分比 `pct = clamp(elapsed / dur * 100, 0, 100)`，直接通过 CSS 线性动画 `transition: width <rem>s linear` 从 `pct%` 丝滑匀速滑至 `100%`（浏览器原生 60fps，移除旧版 250ms 假进度条定时器逻辑）。
     - 同一任务连续制作多件（`left` 递减但任务列表结构未变）时，尽量原地更新件数与进度条而不播放整卡入场动画，避免闪烁。

---

## 5. UI 交互与视觉规范

遵循现有 `ToolTable.html` 与 `queueui.page.js` 的暗底琥珀金（`#FFC107`）风格与 `ui-ux-pro-max` 可用性规范：

### 5.1 入队入口迁移（移除旧按钮，新增行内小图标）
- **移除旧入口**：删除 `queueui.page.js` 中向 `#qty-row` 注入 `#cq-enqueue` 按钮的代码及样式。
- **列表视图小图标（`.cq-row-btn`）**：
  - 通过 `MutationObserver` 监听 `#recipe-list` 子节点变化，遍历所有 `.recipe-item`：
    - 若包含 `.craft-locked`（当前配方未解锁）：**不插入按钮**。
    - 否则从 `el.dataset.benchRk` 取得 `recipeKey`，在 `.recipe-item-name` 之后、`.recipe-fav` 之前插入 `<button type="button" class="cq-row-btn" aria-label="加入制作队列" title="加入制作队列">`（使用精简 SVG 列表+加号图标，尺寸 `22×20px`，暗底微金框，hover 亮金，对齐官方 `.sub-craft` 风格）。
    - 点击时执行 `e.stopPropagation(); e.preventDefault();`，不触发整行的 `RECIPE_CLICK` 摆料，立即打开数量确认弹窗并向 C# 请求该 `recipeKey` 的子树快照。
    - 不单独抢占行的 `mouseenter`/`mouseleave`，避免行浮层闪烁；打开弹窗时主动隐藏原生 `#recipe-tooltip`。
- **网格视图小图标（`.cq-row-btn`）**：
  - 当玩家在网格视图点开任意非锁定配方的详情抽屉（`.note-drawer`）时，在 `.note-drawer-head` 的状态标签（`.note-drawer-state`）之前插入同款小图标（从当前选中的 `.note-cell.sel` 的 `data-note-anchor` 拆出 `recipeKey`；若抽屉状态为 `.note-drawer-state.locked` 则不显示）。

### 5.2 数量选择与确认弹窗（居中模态框）

草图如下：

```text
┌──────────────────────────────────────────────┐
│ [图标]  电线                     [每次产出 ×1]  × │
├──────────────────────────────────────────────┤
│  制作数量   [ − ] [   5   ] [ + ]   [最大 12] │
│  按当前材料最多可做 12 份                       │
├──────────────────────────────────────────────┤
│  ⚠ 抽屉空位可能不足（剩 8 格，预计峰值占 15 格）│  ← 仅超限时显示
│    满格成品会落地，后续配方可能暂停，建议先清理 │
├──────────────────────────────────────────────┤
│  将按顺序加入队列（共 2 项）：                  │
│   1. 铁丝 ×15 （补造，抵扣已有 0）             │
│   2. 电线 ×5  （目标成品）                     │
│                                              │
│  需消耗基础材料：                              │
│   铁皮 45/120  ·  废塑料 10/40                │
├──────────────────────────────────────────────┤
│                           [ 取消 ] [ 确认入队 ] │
└──────────────────────────────────────────────┘
```

异常态表现：
- **子配方未解锁**：队列预览区改为醒目红底提示卡片，列出全部阻塞项，例如：`「集成电路」配方未解锁`，底部「确认入队」按钮禁用。
- **基础材料不足**：材料清单中缺料项标红（如 `铁皮 45/20（缺 25）`），底部「确认入队」按钮禁用。
- **染料变体配方**：提示「含染料变体的配方暂不支持制作队列」，「确认入队」按钮禁用。

键盘与焦点纪律：
- 打开弹窗后自动聚焦数量输入框并选中文本，同时发送 `core.UnitySendEvent('SEARCH_FOCUS', { focused: true })`；关闭弹窗或输入框失焦时发送 `{ focused: false }`。
- `Enter`：若当前可入队则确认并关闭；`Escape` 或点击遮罩层：关闭弹窗。
- 所有按钮与输入框保留清晰 `:focus-visible` 金色外框。

### 5.3 队列面板微调（含「取消整批」）
- **批次分组与「取消整批」**：当同一 `batchId` 下包含 ≥ 2 条任务时，在队列面板中用轻微金框归组，顶部显示 `目标：XXX（N 项）` 与 **`取消整批`** 按钮，一键原子撤回该批所有任务（含正在制作中的任务中断与临拆回滚）；单条任务仍保留独立 `×` 取消。
- 子任务（`sub: true`, `forName: "HK 整理机器人包裹"`）在卡片内显示一行轻量灰字副标：`用于：HK 整理机器人包裹`，方便玩家识别为什么队列里多了半成品任务。
- 若某条 `Queued` 任务因同批前置子任务处于 `Blocked` 而暂缓派发，状态文案显示为「等待前置恢复」（由快照字段 `waitingDep: true` 驱动），避免玩家误以为队列卡死。
- 空队列提示文案更新为：`队列为空 / 点击右侧配方旁图标加入队列，可随时关闭界面`。

---

## 6. C# ↔ JS 通信协议与性能控制（事件驱动，零轮询计算）

**主通道（零轮询事件直推）**：
- JS 侧点击交互直接复用游戏原生通道 `win.core.UnitySendEvent('CQ_CMD', payload)`（与官方 `RECIPE_CLICK` 同源，点击瞬间即刻送达 Unity 主线程）；
- C# 侧用 Harmony Prefix 拦截 `WebUILayer.OnPageMessage(string source, string messageType, string jsonData)`：仅当 `messageType == "CQ_CMD"` 时截获消费并返回 `false`（不进入游戏原逻辑，零日志污染）。
- **兜底降级**：若未来游戏更新导致 `OnPageMessage` 签名变化而 Hook 未装上，自动回退到原有的 `0.5s` `window.__CQ__.drain()`（绝不开启任何高频轮询，确保零额外帧率损耗）。

**协议命令**：
1. **JS → C# 命令**（仅在点击时触发 1 次）：
   - `{"op":"preview","reqId":12,"key":"..."}`：点小图标时请求该配方的子树与实时自由库存快照（计算 < 0.1ms，发 1 次即停）。
   - `{"op":"enqueueTree","reqId":13,"key":"...","qty":5}`：点确认入队时发给 C# 实时二次校验并原子入队。
   - `{"op":"cancel","id":n}`：取消单条任务。
   - `{"op":"cancelBatch","batchId":b}`：原子取消整批任务（若批次中存在在制任务，执行 `ForceEndProduction` + `ResetFurnState` + `RollbackSplits` 后统一移除并重建账本）。
2. **C# → JS 回推**：
   - `window.__CQ__.setPreview(jsonStr)`：携带 `reqId`、`key`、`rootId`、`name`、`maxQty`（打开弹窗时由 C# 算好并缓存，点 `最大` 直接读取不重复计算）、`drawerFree`、`drawerCap`、`nodes`（该配方子树全部节点：id/prodId/name/yield/unlocked/lockReason/hasDye/isFurn/cellArea/stackLimit/unitMats）、`freeStock`（涉及到的全部 `cid -> 当前自由实物数`，已含同配方台面料）。
   - `reqId` 防乱序：若玩家快速关了 A 弹窗又开了 B 弹窗，JS 只接受与当前最新 `reqId` 匹配的回包。
3. **计算零轮询纪律**：
   - 不点按钮：**0 通信、0 计算**。
   - 弹窗打开时算出并缓存 `maxQty`；点 `最大` 直接填入缓存值，点 `+`/`−` 或输入数字仅在本次点击/输入事件内做一次轻量清单刷新（< 0.05ms），绝不设 `setInterval` 轮询重算，也不往返 C#；确认入队时 C# 复核一次。

---

## 7. 模块拆分与测试验证计划

为严格满足 500 行 / 300 行约束并保证可测性：

| 模块文件 | 类型 | 职责 |
|---|---|---|
| `RecipePlanner.cs`（新建） | C# 核心（纯函数 + 读表封装） | 配方图构建、递归拆解与库存抵扣、单次多产 `ceil`、合并与 Kahn 拓扑排序、二分 `maxQty`、抽屉峰值占格模拟、预览 JSON 序列化 |
| `QueueState.cs`（修改） | C# 状态与账本 | `CraftTask` 新增 `ProductConfigId`/`ProductYield`/`BatchId`/`IsSubTask`/`ForProductName`；升级 `SyncReservedCounts()` 为同批内部待产抵扣算法（含上游 `Blocked` 防虚高预占）；快照增加 `batchId`/`sub`/`forName`/`waitingDep` |
| `QueueRunner.cs`（修改） | C# 调度器 | 新增 `EnqueueTree(key, qty, ...)` 原子批量入队与 `CancelBatch(batchId, ...)` 原子整批取消；顶层 `qty` 限制 `1..99`、子任务不截断；派发选任务时跳过同批前置处于 `Blocked` 的下游任务 |
| `WorkbenchOps.cs`（修改） | C# 底层工具 | 修正 `DrawerUsed` 为按 `Config_Item.Size` 面积求和，新增 `GetDrawerFreeCells()` |
| `QueueUi.cs`（修改） | C# WebUI 桥接 | Harmony Prefix 拦截 `WebUILayer.OnPageMessage` 实现零轮询事件直推（`preview`/`enqueueTree`/`cancel`/`cancelBatch`），原 0.5s `drain` 仅作降级兜底；回推 `setPreview` |
| `queueui.picker.js`（新建，嵌入式资源） | 前端 JS | `MutationObserver` 挂载列表/网格小图标、数量确认弹窗 DOM/CSS、按点击/输入事件 1 次性本地拆解预览与抽屉警告渲染、`SEARCH_FOCUS` 焦点同步 |
| `queueui.page.js`（修改） | 前端 JS | 移除底部 `#cq-enqueue` 按钮、队列面板支持同批次分组与「取消整批」按钮、展示子任务 `用于：XXX` 与「等待前置恢复」、暴露内部轻桥给 `queueui.picker.js` |
| `modcenter.json` & `DESIGN.md` & `game-contract.json`（同步更新） | 文档与契约 | 更新使用说明、设计文档与新增游戏接口（`IsProductionCraftUnlocked`、`WebUILayer.OnPageMessage`、`Config_Item.Size`/`StackLimit`、`SEARCH_FOCUS`） |

**测试与验证**：
1. **离线单元测试（`tests/QueueStateTests`）**：
   - 覆盖单层/多层（5 层）拆解、共享子材料合并与拓扑序、库存部分/全部抵扣、单次多产出 `ceil` 与余量复用、子配方未解锁阻塞 vs 库存够用跳过未解锁子配方、染料变体拒绝、环保护、`maxQty` 二分、大数量子任务超过 99 不截断、批量内部待产账本全生命周期（入队/子任务部分完成/子任务完成/子任务取消/上游 `Blocked` 时防虚高预占与下游暂缓派发/独立囤货不串台）、抽屉峰值占格计算（无堆叠 vs 有堆叠、家具包裹不占抽屉）。
2. **构建与实机验证**：
   - `dotnet build` 编译部署至游戏目录，配合实机测试列表/网格小图标渲染、锁定配方隐藏、子配方未解锁提示、多层级（如电线 / 集成电路 / 家具）一键入队与后台自动依次完工、抽屉满格风险提示、连点入队账本准确度与前台防抢料。

---

## 8. 留给实现阶段决定的细节

- 小图标具体 SVG 路径与微调像素间距（遵循暗金主题、与官方 `.sub-craft` 视觉统一）。
- `queueui.picker.js` 与 `queueui.page.js` 合并打包成单次 bootstrap 注入或按序内联进同一 IIFE（保证单次注入、无加载竞态）。
- `RecipePlanner` 在 C# 中的预览 JSON 手写拼接辅助方法格式（沿用项目零第三方 JSON 依赖风格）。
