# CraftQueue 行内入队、子配方一键拆解与队列顺滑度优化实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

---

## 一页大白话摘要

- **做什么**：
  1. 把入队入口从工作台底部移到右侧「制造笔记」列表每行物品名右（以及网格视图的详情抽屉标题旁），做成一个小图标按钮；未解锁配方不显示该按钮。
  2. 点击小图标后经游戏原生事件通道直达 C#（**零轮询、不点不算**），弹窗打开瞬间一次算出并缓存最大可做数 `maxQty`；点 `+`/`−`/手填/`最大` 仅按本次操作轻刷预览清单、基础材料消耗和抽屉满格风险警告；点「确认入队」时 C# 实时复核一次，按「先底层子材料、后顶层成品」的拓扑顺序合并数量后一键入队（已有半成品库存优先抵扣，子配方未解锁标红禁点并提示 `XX配方未解锁`）。
  3. 升级队列账本（同批内部待产抵扣 + 上游挂起防雪崩）并在队列面板加入同批次分组与 **`取消整批`**。
  4. **彻底修掉“做完一件卡一会儿、进度条抽搐不顺滑”**：把历史遗留的 3 秒件间强制停顿缩至 `0.15` 秒且到点立刻派发，并用游戏真实 `ToolTableData.MakingTime / MakingDuration` 驱动原生 CSS 线性过渡，删掉旧版 250ms 盲加 `+2%` 的假进度条。
- **不做什么**：
  - 不改存档、不改游戏原文件、不支持含染料变体配方、不改普通成品入抽屉 / 家具送玄关去向、不引入任何高频轮询。
- **完成后你会看到什么**：
  - 右侧笔记已解锁行名右多出淡金小图标，点开即弹预览框；一键入队多层配方时队列面板自动归组并支持 `取消整批`；制作进度条按真实耗时丝滑走满，每件完工几乎无缝衔接下一件。
- **待你确认**：
  - 确认本实施计划无遗漏，并告知执行方式（推荐直接在本会话内按任务逐个实现并跑满验证，或按子智能体逐任务实现）。

---

**Goal:** 为 CraftQueue 实现制造笔记行内/网格抽屉小图标入口、零轮询事件直推弹窗预览（打开算一次 `maxQty` 缓存）、多层子配方合并拆解按拓扑序入队、同批待产账本与「取消整批」，并修复件间 3 秒停顿与假进度条不顺滑问题。

**Architecture:** 将纯算法拆入零 IL2CPP 依赖的 `RecipePlanCore.cs` 以便全覆盖离线单测；游戏读表与库存装配放在 `RecipePlanner.cs`；`QueueState.cs` 升级为同批内部待产账本并承载真实制作进度；`QueueUi.cs` 通过 Harmony Prefix 拦截 `WebUILayer.OnPageMessage` 实现零轮询事件直推（原 0.5s `drain` 降级兜底）；前端拆出 `queueui.picker.js` 专门负责行内/网格图标挂载与数量确认弹窗，`queueui.page.js` 聚焦队列面板、批次分组取消与真实 CSS 线性进度条。

**Tech Stack:** C# (.NET 6 / BepInEx IL2CPP / Harmony)、原生 JavaScript (ES5/ES6 兼容 Vuplex Chromium)、零依赖 Console 单元测试 (`tests/QueueStateTests`)。

**Spec:** [2026-12-31-recursive-recipe-queue-design.md](file:///e:/Game/Mod/survivallog-mods/CraftQueue/docs/superpowers/specs/2026-12-31-recursive-recipe-queue-design.md)

## Global Constraints

- 基线：gamekb `2026-12-30_27783103`，不修改游戏存档与游戏文件，队列与账本仅存会话内存。
- 行数上限：单个 C# 业务模块 ≤ 500 行、前端 JS 模块 ≤ 500 行、工具/纯算法模块 ≤ 300 行。
- Vuplex `ExecuteJavaScript` 必须走带回调重载；bootstrap 拼接必须去掉末尾分号；不开启任何高频轮询（原 0.5s `drain` 仅做兜底）。
- 顶层目标数量限制 `1..99`，拆解出的子任务 `Left`/`Total` 严禁截断 99。
- 弹窗输入框 focus/blur 必须发 `core.UnitySendEvent('SEARCH_FOCUS', { focused: true/false })`。
- 收藏组与分类段可能出现同一条配方，严禁在配方行或弹窗按钮上用重复 `id`。
- 真实制作耗时来自 `ToolTableData.MakingTime` / `MakingDuration`，件间错峰 `_resumeAt` 缩至 `0.15f`，独立保留 `QueueState.JustDoneAt` 3s 弹窗拦截窗。

## Review Focus

以下 5 类容易咬人的边界已在对应任务的测试步骤中钉死：
1. **未解锁子配方但现成库存已足够**（如库存已有 2 个未解锁半成品，做 1 份父配方）：应直接消耗库存、跳过补造并允许入队；造 2 份缺口 > 0 时才报 `「XX」配方未解锁`（Task 1）。
2. **多产配方余量在同批菱形分支内复用**（如某子配方单次产出 2 个，分支 A 需 1 个、分支 B 需 1 个）：合并后应只制作 1 次（产出 2 个），不得拆成 2 次（Task 1）。
3. **上游子任务 `Blocked` vs 被手动取消时的账本与派发差异**：上游 `Blocked` 时同批下游不抢跑且不把上游未产出部分虚记到实物占账（同时保住下游自身直连材料占账）；但上游被手动取消移出后，下游不再受阻断、按现有实物正常派发或转挂起（Task 2、Task 3）。
4. **整批取消命中正在制作中（`Dispatched`）的任务**：必须先 `ForceEndProduction` + `ResetFurnState` + `RollbackSplits` 再移除整批任务并重建账本，绝不留残留临拆或卡死制作台（Task 3）。
5. **同任务多件连续制作时 `left` 变化与快速切换弹窗 `reqId` 竞态**：连续制作时进度条必须按新一件的 `makingElapsed / makingDuration` 立即从 0% 平滑重启且不触发整卡闪入动画；快速关闭 A 弹窗再开 B 弹窗时，迟到的 A 预览回包必须被 `reqId` 丢弃（Task 5）。

---

## File Structure

| 文件 | 变更 | 职责与行数控制目标 |
|---|---|---|
| `SurvivalLog.CraftQueue/RecipePlanCore.cs` | 新建 | 零 IL2CPP 依赖纯算法：递归拆解、库存抵扣、多产 `ceil`、合并与 Kahn 拓扑排序、`CalcMaxQty` 二分、`EstimatePeakDrawerCells`（≤ 280 行） |
| `SurvivalLog.CraftQueue/RecipePlanner.cs` | 新建 | 读 `ConfigManager` / `ToolTableManager` / `MaterialPicker` 构建子树快照、输出预览 JSON（含缓存 `maxQty`）、生成入队计划（≤ 260 行） |
| `SurvivalLog.CraftQueue/QueueState.cs` | 修改 | 扩展 `CraftTask`（`ProductConfigId`/`ProductYield`/`BatchId`/`IsSubTask`/`ForProductName`）、升级 `SyncReservedCounts()` 为同批待产抵扣、新增 `HasBlockedPredecessorInBatch` 与 `MakingElapsed`/`MakingDuration`、扩展 `SnapshotJson()`（≤ 260 行） |
| `SurvivalLog.CraftQueue/MaterialPicker.cs` | 修改 | 暴露只读批量库存统计 `CountAvailMapPublic(IEnumerable<int>, long)` 供 `RecipePlanner` 复用同源容器链（保持 ≤ 490 行） |
| `SurvivalLog.CraftQueue/WorkbenchOps.cs` | 修改 | 修正 `DrawerUsed` 为按 `Config_Item.Size` 真实面积求和；新增 `GetDrawerFreeCells()` 与 `TryReadMakingProgress(long, out float, out float)`（≤ 220 行） |
| `SurvivalLog.CraftQueue/QueueRunner.cs` | 修改 | 新增 `EnqueueTree` / `CancelBatch`；调度跳过 `HasBlockedPredecessorInBatch`；件间停顿从 `3f` 缩至 `0.15f` + `FastPoll` 到点直派 + 同步真实进度（≤ 490 行） |
| `SurvivalLog.CraftQueue/QueueUi.cs` | 修改 | Harmony Prefix 拦截 `WebUILayer.OnPageMessage` 接收 `CQ_CMD` 零轮询直推；处理 `preview` / `enqueueTree` / `cancel` / `cancelBatch`；合并注入 `queueui.page.js` + `queueui.picker.js`；回推 `setPreview`（≤ 450 行） |
| `SurvivalLog.CraftQueue/CraftQueuePlugin.cs` | 修改 | `Load()` 中安装 `QueueUi.InstallBridge()` |
| `SurvivalLog.CraftQueue/queueui.picker.js` | 新建 | `MutationObserver` 挂载列表项与网格抽屉小图标（未解锁不渲染）、数量确认弹窗（缓存 `maxQty`、点一次算一次预览、抽屉警告、未解锁提示、`SEARCH_FOCUS`）（≤ 360 行） |
| `SurvivalLog.CraftQueue/queueui.page.js` | 修改 | 移除底部 `#cq-enqueue`；队列面板批次分组与「取消整批」、子任务 `用于：XXX` 与「等待前置恢复」；真实 CSS 线性进度条并移除 250ms 假进度轮询（≤ 290 行） |
| `SurvivalLog.CraftQueue/SurvivalLog.CraftQueue.csproj` | 修改 | 将 `queueui.picker.js` 加入 `EmbeddedResource` |
| `tests/QueueStateTests/Program.cs` | 修改 | 扩充单测覆盖 `RecipePlanCore`、`QueueState` 同批待产账本与阻断判定（或拆 `RecipePlanTests.cs` 保持单文件 ≤ 300 行） |
| `SurvivalLog.CraftQueue/modcenter.json` / `DESIGN.md` / `game-contract.json` | 修改 | 同步使用说明、设计文档与游戏接口契约 |

---

### Task 1: 纯函数配方拆解与抽屉占格估算引擎（`RecipePlanCore.cs`）

**Files:**
- Create: `SurvivalLog.CraftQueue/RecipePlanCore.cs`
- Create: `tests/QueueStateTests/RecipePlanTests.cs`
- Modify: `tests/QueueStateTests/Program.cs`（调用 `RecipePlanTests.Run(Check)`）

**Interfaces:**
- Produces in `SurvivalLog.CraftQueue`:
  - `internal sealed class RecipeNode`（字段：`int RecipeId`, `string RecipeKey`, `int ProductId`, `string ProductName`, `int Yield`, `bool Unlocked`, `string LockReason`, `bool HasDye`, `bool IsFurniture`, `int CellArea`, `int StackLimit`, `Dictionary<int, int> UnitMaterials`）
  - `internal readonly record struct PlanStep(int RecipeId, string RecipeKey, int ProductId, string ProductName, int Crafts, int Yield, bool IsTarget, bool IsFurniture, int UsedFromStock)`
  - `internal sealed class PlanResult`（字段：`bool Ok`, `bool HasDye`, `List<PlanStep> Steps`, `Dictionary<int, int> BaseNeed`, `Dictionary<int, int> MissingBase`, `List<string> LockedRecipes`, `int PeakDrawerCells`）
  - `internal static class RecipePlanCore`:
    - `PlanResult Plan(RecipeNode root, int qty, IReadOnlyDictionary<int, RecipeNode> byProductId, IReadOnlyDictionary<int, int> freeStock)`
    - `int CalcMaxQty(RecipeNode root, IReadOnlyDictionary<int, RecipeNode> byProductId, IReadOnlyDictionary<int, int> freeStock, int cap = 99)`
    - `int EstimatePeakDrawerCells(IReadOnlyList<PlanStep> steps, IReadOnlyDictionary<int, RecipeNode> byRecipeId, IReadOnlyDictionary<int, (int area, int stackLimit, bool isFurniture)> itemMeta)`

- [ ] **Step 1: 编写失败单测 `tests/QueueStateTests/RecipePlanTests.cs` 并挂入 `Program.cs`**

覆盖以下断言（均使用明确测试值）：
- `TestBasicTwoSubRecipesOverlay`：A 需 B×2、C×3，做 A×5，库存全 0 → `Ok == true`，`Steps` 顺序 `B×10 → C×15 → A×5`（且 A 必在最后）。
- `TestDeep5LayerDiamondMergeAndTopo`：模拟 5 层菱形依赖（多条分支共用「铁丝」「塑胶片」），验证同名子配方合并为单条任务、数量累加正确、所有父节点索引严格大于子节点索引。
- `TestLargeSubTaskNotClampedTo99`：A 需 B×3，做 A×50 → `B.Crafts == 150`（不被截断 99）。
- `TestInventoryDeductionAndSkipLockedWhenStockEnough`：A 需 B×2，B 配方 `Unlocked = false`；库存 B=2、做 A×1 → `Ok == true` 且 `Steps` 仅 `[A×1]`；库存 B=2、做 A×2 → `Ok == false` 且 `LockedRecipes` 含 B 名称。
- `TestMultiYieldCeilAndLeftoverReuse`：子配方 S 单次产 2 个；父配方 A 需 X×1、Y×1，X 与 Y 各需 S×1 → 做 A×1 时 S 仅需做 `1` 次（余量复用，不重复做 2 次）。
- `TestDyeVariantRejectedAndCycleProtected`：含 `HasDye == true` 子配方返回 `HasDye == true, Ok == false`；构造 A↔B 环时不死循环、按缺基础料返回 `Ok == false`。
- `TestCalcMaxQtyBinarySearch`：库存现成半成品 3 + 基础材料还能再补 4 个 → `CalcMaxQty` 精确等于对应上限，且上限不超过 99；存在必造未解锁子配方时 `CalcMaxQty == 0`。
- `TestEstimatePeakDrawerCells`：无堆叠（`StackLimit=1`，area=2）下峰值占格准确反映“造完子材料未消耗前峰值”，装堆叠（`StackLimit=99`）时大幅降低；家具包裹（`IsFurniture=true`）不计入抽屉占格。

- [ ] **Step 2: 运行单测确认编译失败（红灯）**

Run: `dotnet run --project tests/QueueStateTests`
Expected: FAIL，报 `RecipePlanCore` / `RecipeNode` 未定义。

- [ ] **Step 3: 实现 `SurvivalLog.CraftQueue/RecipePlanCore.cs`**

按 Spec §4.2、§4.4 实现零 IL2CPP 依赖纯算法：
- `Plan`：复制 `freeStock` 为局部工作副本 `avail`，按自顶向下递归 `ConsumeOrCraft`（带 `HashSet<int> visiting` 防环；非根节点先抵扣 `avail`；多产余量写回 `avail`；锁定支路记录名称并停止下钻；无配方或命中环计入 `BaseNeed` / `MissingBase`），随后用 Kahn 算法对 `plannedCrafts` 按首次出现序稳定拓扑排序并计算 `PeakDrawerCells`。
- `CalcMaxQty`：在 `[0, cap]` 上二分查找最大使 `Plan(...).Ok == true` 的整数。
- `EstimatePeakDrawerCells`：按 `steps` 顺序模拟抽屉中由本批新产出的物品余量（扣消耗、加非家具产出），按 `ceil(cnt / max(1, stackLimit)) * max(1, area)` 求和取峰值。

- [ ] **Step 4: 运行单测确认全绿**

Run: `dotnet run --project tests/QueueStateTests`
Expected: EXIT 0，全部新增与既有测试均输出 `PASS`。

- [ ] **Step 5: 本地存档 commit**

```bash
git add SurvivalLog.CraftQueue/RecipePlanCore.cs tests/QueueStateTests/RecipePlanTests.cs tests/QueueStateTests/Program.cs
git commit -m "feat：新增纯函数配方递归拆解、拓扑排序与抽屉占格估算引擎"
```

---

### Task 2: 批量内部待产账本与进度/批次状态扩展（`QueueState.cs`）

**Files:**
- Modify: `SurvivalLog.CraftQueue/QueueState.cs`
- Modify: `tests/QueueStateTests/Program.cs`

**Interfaces:**
- Produces in `SurvivalLog.CraftQueue`:
  - `CraftTask` 新增字段：`int ProductConfigId`, `int ProductYield = 1`, `int BatchId`, `bool IsSubTask`, `string ForProductName = ""`
  - `QueueState` 新增成员：
    - `public static float MakingElapsed;`
    - `public static float MakingDuration;`
    - `public static int AllocateBatchId()`
    - `public static bool HasBlockedPredecessorInBatch(CraftTask task)`
    - `public static bool RemoveBatch(int batchId)`（从队列移除同 `batchId` 任务并调用 `SyncReservedCounts()`）
    - `SnapshotJson()` 任务对象新增字段：`batchId`, `sub`, `forName`, `waitingDep`；顶层新增：`makingElapsed`, `makingDuration`

- [ ] **Step 1: 在 `tests/QueueStateTests/Program.cs` 新增失败单测**

断言覆盖：
- `BatchPendingLedger_Lifecycle`：同批 `#1 铁丝×3 (子, 耗铁皮3, 产铁丝1)` + `#2 电线×2 (顶, 耗铁丝3+废塑料2)`，入队后 `Reserved(铁皮)==9, Reserved(铁丝)==3, Reserved(废塑料)==4`；`#1.Left` 减为 2（完成 1 个）→ `Reserved(铁丝)==4`；`#1` 完成出队 → `Reserved(铁丝)==6`。
- `BatchPendingLedger_NoCrossBatchSteal`：批 1 `#1 铁丝×10 (顶层囤货, IsSubTask=false)`，批 2 `#2 铁丝×2 (子)` + `#3 电线×2 (顶, 耗6铁丝)` → `Reserved(铁丝) == 4`（批 1 顶层产出不抵消批 2 消耗）。
- `BatchPendingLedger_UpstreamBlockedNoInflateAndBlocksDownstream`：同批 `#1 铁丝×3 (子, Blocked)` + `#2 电线×2 (顶, Queued, 耗6铁丝+4废塑料)` → `Reserved(铁皮)==0`（Blocked 自身不占账），`Reserved(铁丝)==3`（不虚记未产出 3 个），`Reserved(废塑料)==4`（下游直连料仍被保护），且 `HasBlockedPredecessorInBatch(#2) == true`；另起独立批 2 的 `#3 木板` 则 `HasBlockedPredecessorInBatch(#3) == false`。
- `BatchPendingLedger_UpstreamRemovedUnblocksDownstream`：移除 `#1` 后 `HasBlockedPredecessorInBatch(#2) == false`，`Reserved(铁丝)==6`。
- `SnapshotJson_IncludesBatchAndMakingProgress`：校验 JSON 含 `batchId`、`sub`、`forName`、`waitingDep`、`makingElapsed`、`makingDuration`。

- [ ] **Step 2: 运行单测确认失败（红灯）**

Run: `dotnet run --project tests/QueueStateTests`
Expected: FAIL，新字段与方法不存在。

- [ ] **Step 3: 升级 `SurvivalLog.CraftQueue/QueueState.cs`**

按 Spec §4.3 与 §4.5 更新 `CraftTask`、`QueueState.SyncReservedCounts()`（按 `(BatchId, ConfigId)` 内部待产池规则实现，含 `Blocked` 子任务待产防虚高逻辑）、`HasBlockedPredecessorInBatch`、`AllocateBatchId`、`RemoveBatch`、`ClearAll`（顺带复位 `MakingElapsed`/`MakingDuration`）与 `SnapshotJson`。

- [ ] **Step 4: 运行单测确认全绿**

Run: `dotnet run --project tests/QueueStateTests`
Expected: EXIT 0，全部旧测与新测均 `PASS`。

- [ ] **Step 5: 本地存档 commit**

```bash
git add SurvivalLog.CraftQueue/QueueState.cs tests/QueueStateTests/Program.cs
git commit -m "feat：升级队列状态为同批内部待产账本并支持批次依赖与真实进度字段"
```

---

### Task 3: 游戏配方桥接、真实抽屉占格与无缝调度器（`RecipePlanner.cs` + `WorkbenchOps.cs` + `MaterialPicker.cs` + `QueueRunner.cs`）

**Files:**
- Create: `SurvivalLog.CraftQueue/RecipePlanner.cs`
- Modify: `SurvivalLog.CraftQueue/MaterialPicker.cs`
- Modify: `SurvivalLog.CraftQueue/WorkbenchOps.cs`
- Modify: `SurvivalLog.CraftQueue/QueueRunner.cs`

**Interfaces:**
- Consumes: `RecipePlanCore`, `QueueState`, `CraftGate.ResolveRecipe`, `CraftGate.BenchOwner`
- Produces:
  - `MaterialPicker.CountAvailMapPublic(IEnumerable<int> configIds, long extraOwner) -> Dictionary<int, int>`
  - `WorkbenchOps.GetDrawerFreeCells() -> (int usedCells, int capCells, int freeCells)`
  - `WorkbenchOps.TryReadMakingProgress(long furnId, out float elapsed, out float duration) -> bool`
  - `RecipePlanner.BuildPreviewJson(int reqId, string recipeKey) -> string`（含 `maxQty`、`drawerFree`、`drawerCap`、`nodes`、`freeStock`）
  - `RecipePlanner.PlanForEnqueue(string recipeKey, int qty, out PlanResult plan, out Config_ProductionList rootCfg, out bool benchMatches, out string failMsg) -> bool`
  - `RecipePlanner.ResetCache()`
  - `QueueRunner.EnqueueTree(string recipeKey, int qty, out int addedCount, out string targetName, out string failMsg) -> bool`
  - `QueueRunner.CancelBatch(int batchId, out int removedCount, out string failMsg) -> bool`

- [ ] **Step 1: 扩展 `MaterialPicker.cs` 与 `WorkbenchOps.cs`**

1. `MaterialPicker.cs`：将 `CountAvailMap` 暴露为 `internal static Dictionary<int, int> CountAvailMapPublic(IEnumerable<int> configIds, long extraOwner)`。
2. `WorkbenchOps.cs`：
   - 新增内部辅助 `ItemCellArea(Config_Item cfg)`（读 `cfg.Size`，若 `Count >= 2` 返回 `Math.Max(1, Size[0]) * Math.Max(1, Size[1])`，否则 `1`）；
   - 将 `RefreshRuntimeFields()` 中的 `QueueState.DrawerUsed` 改为真实占格面积总和；
   - 新增 `GetDrawerFreeCells()` 实时算 `(usedCells, capCells, Math.Max(0, capCells - usedCells))` 并同步 `QueueState.DrawerUsed/DrawerCap`；
   - 新增 `TryReadMakingProgress(long furnId, out float elapsed, out float duration)`：从 `TTM().ToolTableMap[furnId]` 读取 `MakingTime` 与 `MakingDuration`（若 `MakingDuration > 0` 返回 `true`，处理 `MakingTime` 合法钳位 `0..MakingDuration`）。

- [ ] **Step 2: 新建 `SurvivalLog.CraftQueue/RecipePlanner.cs`**

实现游戏配方树桥接（≤ 260 行）：
- 维护按 `ConfigManager` 缓存的配方表索引（世界重建时由 `QueueRunner` 调 `ResetCache()` 清空）；
- 按 Spec §4.1 构建 `RecipeNode`：过滤 `IsUseable && MaterialList.Count > 0 && ProductID.Count > 0`；统计 `CountMainProduct(cfg.ProductID)` 得 `Yield`；查 `DyeConfig.IsDyeMaterial` 得 `HasDye`；查 `ToolTableManager.IsProductionCraftUnlocked(cfg)` 与 `GetProductionCraftLockReason(cfg)` 得解锁态与锁因文案；查 `Config_Item` 得 `Name`、`CellArea`、`StackLimit`、`IsFurniture`；多配方时优先已解锁、次按 `ID` 升序；
- 仅遍历从 `rootRecipe` 可达的子树节点收集所需 `configIds`，一次性调 `MaterialPicker.CountAvailMapPublic` 减 `QueueState.GetReservedCount` 得 `freeStock`（若工作台当前台面料与 `rootRecipe` 匹配则把 `benchOwner` 计入 `extraOwner`）；
- `BuildPreviewJson(reqId, recipeKey)`：调用 `RecipePlanCore.CalcMaxQty` 算出 `maxQty`，手写零依赖 JSON 返回 `{reqId, key, ok, error, rootId, name, yield, isFurn, maxQty, drawerFree, drawerCap, nodes:[...], freeStock:{...}}`；
- `PlanForEnqueue(recipeKey, qty, ...)`：按当下实时库存调用 `RecipePlanCore.Plan` 做权威复核。

- [ ] **Step 3: 升级 `SurvivalLog.CraftQueue/QueueRunner.cs`**

1. 世界重建时同步调用 `RecipePlanner.ResetCache()`。
2. 新增 `EnqueueTree(string recipeKey, int qty, out int addedCount, out string targetName, out string failMsg)`：
   - 顶层 `qty = Math.Clamp(qty, 1, 99)`；调用 `RecipePlanner.PlanForEnqueue`；
   - 失败按优先级给出明确中文原因（未解锁：`「XX」配方未解锁`；染料变体：`含染料变体的配方暂不支持队列`；缺料：列出缺料名）；
   - 成功时：若 `benchMatches` 先调 `Ac_ToolTable_ClearWorkbench.SendAction()`；分配一个 `batchId = QueueState.AllocateBatchId()`；按 `plan.Steps` 拓扑序逐条构造 `CraftTask`（子任务 `Left = Total = s.Crafts` 不截断 99，`IsSubTask = !s.IsTarget`，`ForProductName = targetName`，`ProductConfigId = s.ProductId`，`ProductYield = s.Yield`）并全部 `QueueState.Add`；最后调一次 `QueueState.SyncReservedCounts()`。
3. 新增 `CancelBatch(int batchId, out int removedCount, out string failMsg)`：
   - 查找同 `batchId` 任务，若其中存在 `Status == TaskStatus.Dispatched` 先执行与 `Cancel` 相同的中断与清理（`ForceEndProduction` + `ResetFurnState` + `CraftConsumeGuard.ClearActive()` + `RollbackSplits` + 清 `_busyFurnId`/`_everMaking`/`MakingElapsed`/`MakingDuration`），随后清理 `_retryAt` 并调用 `QueueState.RemoveBatch(batchId)`。
4. **同批次阻断与件间无缝衔接优化**：
   - `Poll()` 取下一可派发任务改为：`QueueState.Tasks.FirstOrDefault(t => t.Status == TaskStatus.Queued && !QueueState.HasBlockedPredecessorInBatch(t))`；
   - `CollectIfFinished()` 将件间错峰间隔从 `_resumeAt = now + 3f;` 改为 `_resumeAt = now + 0.15f;`（保留 `QueueState.JustDoneAt = now;` 独立供 3s 弹窗拦截使用），清空 `QueueState.MakingElapsed/MakingDuration`；
   - `FastPoll()` 在 `_busyFurnId == 0 && !QueueState.StaminaPaused && now >= _resumeAt` 且存在可派发 `Queued` 任务时立即进 `Poll()` 并 `QueueUi.PushSnapshotNow()`（不等 0.5s 门闩）；
   - `TryDispatch()` 启动制作后立刻尝试读一次 `WorkbenchOps.TryReadMakingProgress` 写入 `QueueState.MakingElapsed/MakingDuration`（若首帧尚未就绪则在 `CollectIfFinished` 的 `Making` 分支每帧刷新 `MakingElapsed/MakingDuration` 并在首次拿到 `MakingDuration > 0` 时主动 `QueueUi.PushSnapshotNow()`）。

- [ ] **Step 4: 编译插件与跑单测验证**

Run: `dotnet build SurvivalLog.CraftQueue/SurvivalLog.CraftQueue.csproj -c Release; dotnet run --project tests/QueueStateTests`
Expected: 0 Error，全部单测 `PASS`。

- [ ] **Step 5: 本地存档 commit**

```bash
git add SurvivalLog.CraftQueue/RecipePlanner.cs SurvivalLog.CraftQueue/MaterialPicker.cs SurvivalLog.CraftQueue/WorkbenchOps.cs SurvivalLog.CraftQueue/QueueRunner.cs
git commit -m "feat：接入配方树规划器、真实抽屉占格、整批取消与无缝件间衔接"
```

---

### Task 4: 零轮询事件直推通道与 C# WebUI 桥接（`QueueUi.cs` + `CraftQueuePlugin.cs`）

**Files:**
- Modify: `SurvivalLog.CraftQueue/QueueUi.cs`
- Modify: `SurvivalLog.CraftQueue/CraftQueuePlugin.cs`

**Interfaces:**
- Consumes: `RecipePlanner.BuildPreviewJson`, `QueueRunner.EnqueueTree`, `QueueRunner.Cancel`, `QueueRunner.CancelBatch`
- Produces:
  - `QueueUi.InstallBridge()`（幂等 Harmony Prefix 拦截 `WebUILayer.OnPageMessage(string, string, string)`）
  - `QueueUi.PushPreview(string previewJson)`（调 `window.__CQ__&&__CQ__.setPreview(...)`）
  - JS→C# 事件契约：`UnitySendEvent('CQ_CMD', payload)`（支持 `op`: `preview` / `enqueueTree` / `cancel` / `cancelBatch`）

- [ ] **Step 1: 在 `QueueUi.cs` 实现零轮询事件直推 `InstallBridge()` 与命令分发**

- 使用 `AccessTools.Method(typeof(WebUILayer), "OnPageMessage", new[] { typeof(string), typeof(string), typeof(string) })` 安装 Harmony Prefix；
- Prefix 判定：`if (messageType != "CQ_CMD") return true;` 截获并入队/同帧调用 `HandleCommand(jsonData)`，返回 `false`（绝不进入游戏日志或原消息分发）；记录 `_bridgeInstalled = true` 并在首次注入时下发状态标记（或让 JS 发 `UnitySendEvent('CQ_CMD', ...)` 优先，若 `_bridgeInstalled == false` 才同时塞 `CQ.cmds` 供原 0.5s `drain` 兜底，避免双发！）；
- 统一 `HandleSingleCommand(string op, string seg)` 处理：
  - `preview`：`reqId`, `key` → `PushPreview(RecipePlanner.BuildPreviewJson(reqId, key))`；
  - `enqueueTree`：`key`, `qty` → `QueueRunner.EnqueueTree(...)` → 成功飘字 `已加入制作队列（共 N 项：目标名×qty）`，失败飘字原因，随后 `PushSnapshotNow()`；
  - `cancel`：`id` → `QueueRunner.Cancel(id, out _)` → `PushSnapshotNow()`；
  - `cancelBatch`：`batchId` → `QueueRunner.CancelBatch(batchId, out var cnt, out _)` → 飘字 `已取消整批任务（共 N 项）`，`PushSnapshotNow()`；
- `ReadBootstrap()` 顺序拼接内嵌资源 `queueui.page.js` 与 `queueui.picker.js`（均去尾分号，作为单次注入，零加载竞态）；
- 快照签名 `sig` 纳入 `waitingDep` 与 `MakingDuration > 0`（精确区分开机拿到真实时长那一刻，但不因小数抖动每帧重推）。

- [ ] **Step 2: 在 `CraftQueuePlugin.cs` 的 `Load()` 注册 `QueueUi.InstallBridge()`**

紧随 `CraftGate.Install()` / `CraftConsumeGuard.Install()` 之后调用 `QueueUi.InstallBridge()`。

- [ ] **Step 3: 编译插件并检查无警告/无错误**

Run: `dotnet build SurvivalLog.CraftQueue/SurvivalLog.CraftQueue.csproj -c Release`
Expected: 0 Error。

- [ ] **Step 4: 本地存档 commit**

```bash
git add SurvivalLog.CraftQueue/QueueUi.cs SurvivalLog.CraftQueue/CraftQueuePlugin.cs
git commit -m "feat：接入 WebUILayer.OnPageMessage 零轮询事件直推通道与预览指令分发"
```

---

### Task 5: 前端行内小图标、数量确认弹窗、批次取消与真实平滑进度条（`queueui.picker.js` + `queueui.page.js` + `.csproj`）

**Files:**
- Create: `SurvivalLog.CraftQueue/queueui.picker.js`
- Modify: `SurvivalLog.CraftQueue/queueui.page.js`
- Modify: `SurvivalLog.CraftQueue/SurvivalLog.CraftQueue.csproj`

**Interfaces:**
- `queueui.page.js` 暴露给 `queueui.picker.js` 的全局轻桥 `window.__CQ__`:
  - `sendCmd(win, obj)`：优先通过 `win.core.UnitySendEvent('CQ_CMD', obj)` 零轮询直发；若桥未就绪（`!CQ.bridgeOn`）则降级压入 `CQ.cmds`
  - `setPreview(jsonStr)`：供 C# 回调，转发给 picker 模块处理
  - `onMount(doc, win)` 钩子：工作台 iframe 挂接完成时初始化 picker 的样式、`MutationObserver` 与弹窗 DOM

- [ ] **Step 1: 新建 `SurvivalLog.CraftQueue/queueui.picker.js`（参考已验收原型 `design-proto/recursive-enqueue-proto.html`）**

严格落实以下细节（≤ 360 行）：
1. **图标注入（列表 + 网格）**：
   - 使用 `MutationObserver` 监听 `#recipe-list` 子节点重建（与首挂扫描一次）；
   - 遍历 `.recipe-item`：若带 `.craft-locked` 或无 `dataset.benchRk` 则**跳过不渲染**；否则在 `.recipe-item-name` 之后、`.recipe-fav`（或锁标）之前插入 `.cq-row-btn`（24×22px SVG 矢量队列+加号图标，`aria-label="加入制作队列"`，`title="加入制作队列（自动拆解子配方）"`）；
   - 遍历网格视图展开的 `.note-drawer`：若 `.note-drawer-state.locked` 存在则跳过；否则从当前 `.note-cell.sel` 的 `dataset.noteAnchor` 截取 `|` 后的 `recipeKey`，在 `.note-drawer-head` 的 `.note-drawer-state` 之前插入同款 `.cq-row-btn`；
   - 点击 `.cq-row-btn` 时 `e.stopPropagation(); e.preventDefault();`，隐藏原生 `#recipe-tooltip`，递增 `reqId`，调用 `CQ.sendCmd(win, { op: 'preview', reqId, key })`，立刻打开弹窗显示轻量加载态。
2. **弹窗渲染与“打开算一次 `maxQty` 缓存，点一次算一次”**：
   - `setPreview(jsonStr)`：校验 `data.reqId === curReqId`（丢弃迟到旧包），缓存 `previewData`（含 C# 算好的 `maxQty`）；
   - 弹窗内 `最大` 按钮直接填入缓存的 `previewData.maxQty`（不再重复二分）；
   - 仅在收到预览或用户点击 `−`/`+`/`最大`、输入数字时执行 1 次轻量拆解预览（与 `RecipePlanCore` 同源逻辑，含库存抵扣、多产 `ceil`、合并与 Kahn 拓扑序、抽屉峰值占格模拟），**无任何 `setInterval`**；
   - 异常与警告：未解锁子配方红框显示 `「XX」配方未解锁` 并禁确认；含染料变体提示暂不支持并禁确认；缺料标红并禁确认；抽屉峰值占格 > `drawerFree` 显示黄色风险警告条（不阻断确认）；
   - 键盘与热键隔离：输入框 focus 发 `win.core.UnitySendEvent('SEARCH_FOCUS', { focused: true })`，blur 或关弹窗发 `{ focused: false }`；`Escape` / 点击遮罩关弹窗，`Enter` 确认入队；
   - 点「确认入队」发 `CQ.sendCmd(win, { op: 'enqueueTree', reqId, key, qty })` 并关闭弹窗。

- [ ] **Step 2: 更新 `SurvivalLog.CraftQueue/queueui.page.js`**

1. **移除旧入口**：删除向 `#qty-row` 注入 `#cq-enqueue` 的 DOM 代码及相关 CSS；更新空队列提示文案。
2. **队列面板批次分组与「取消整批」**：
   - 按原任务顺序将连续同 `batchId` 且数量 ≥ 2 的任务包在 `.cq-batch-box` 内，头部显示 `目标：XXX（N 项）` 与 `.cq-batch-cancel`（点按发 `{ op: 'cancelBatch', batchId }`）；
   - 子任务（`t.sub`）显示 `用于：XXX` 灰字副标；`t.waitingDep` 显示琥珀色 `等待前置恢复`。
3. **真实平滑进度条优化（彻底去除卡顿与闪屏）**：
   - **删掉**旧版 `setInterval(..., 250)` 里每 250ms 盲加 `+2%` 的假进度逻辑（`setInterval` 仅保留轻量的 iframe 重建自愈补挂，间隔可放宽至 500ms 零重排）；
   - 区分**列表结构签名**（任务 id、status、batchId、waitingDep、reason 变化才重建列表）与**件数/进度更新**（同一任务 `left` 递减或拿到真实 `makingDuration` 时原地更新 `.cq-cnt` 与进度条，不销毁重建整张卡片、不重播 `cqIn` 动画！）；
   - 进度条驱动：收到在制任务时读取 `elapsed = d.makingElapsed`、`dur = d.makingDuration`，当 `dur > 0` 时，先同步设 `transition: none; width: (elapsed/dur*100)%`，强制一次 reflow（`void el.offsetWidth`）后设 `transition: width <max(0.05, dur - elapsed)>s linear; width: 100%`，由 Chromium 合成引擎原生 60fps 匀速滑满！

- [ ] **Step 3: 更新 `SurvivalLog.CraftQueue/SurvivalLog.CraftQueue.csproj`**

在 `<ItemGroup>` 内添加 `<EmbeddedResource Include="queueui.picker.js" />`。

- [ ] **Step 4: JS 语法检验 + 插件构建验证**

Run:
```powershell
& 'C:\Users\wangk\AppData\Local\Programs\nodejs\node.exe' --check SurvivalLog.CraftQueue/queueui.page.js; & 'C:\Users\wangk\AppData\Local\Programs\nodejs\node.exe' --check SurvivalLog.CraftQueue/queueui.picker.js; dotnet build SurvivalLog.CraftQueue/SurvivalLog.CraftQueue.csproj -c Release
```
Expected: Node 两次校验退出码 0，dotnet build 0 Error。

- [ ] **Step 5: 本地存档 commit**

```bash
git add SurvivalLog.CraftQueue/queueui.picker.js SurvivalLog.CraftQueue/queueui.page.js SurvivalLog.CraftQueue/SurvivalLog.CraftQueue.csproj
git commit -m "feat：迁移行内入队小图标与确认弹窗、加入取消整批与真实平滑进度条"
```

---

### Task 6: 文档契约同步、行数审计与全量验证

**Files:**
- Modify: `SurvivalLog.CraftQueue/DESIGN.md`
- Modify: `SurvivalLog.CraftQueue/modcenter.json`
- Modify: `SurvivalLog.CraftQueue/game-contract.json`

- [ ] **Step 1: 同步更新 `DESIGN.md`、`modcenter.json`、`game-contract.json`**

- `DESIGN.md`：更新功能定位、机制链与模块清单表（补充 `RecipePlanCore.cs`、`RecipePlanner.cs`、`queueui.picker.js`、零轮询事件直推、同批内部待产账本与真实进度条）。
- `modcenter.json`：更新 `usage.intro` 与 `bullets`（说明点击右侧笔记名旁小图标弹窗入队、自动补造子配方、批次取消与抽屉满格提示）。
- `game-contract.json`：补充 `WebUILayer.OnPageMessage` Hook、`ToolTableManager.IsProductionCraftUnlocked` / `GetProductionCraftLockReason`、`ToolTableData.MakingTime` / `MakingDuration`、`Config_Item.Size` / `StackLimit`、WebUI 锚点（`.recipe-item`, `.recipe-item-name`, `.recipe-fav`, `.note-drawer`, `.note-drawer-head`, `.note-cell.sel`, `data-bench-rk`, `SEARCH_FOCUS`）。

- [ ] **Step 2: 工程行数审计 + 全量单测 + Release 构建 + JSON/JS 校验**

Run:
```powershell
Get-ChildItem SurvivalLog.CraftQueue -Include *.cs,*.js -Recurse | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' } | ForEach-Object { "{0,4}  {1}" -f (Get-Content $_.FullName).Count, $_.Name }
dotnet run --project tests/QueueStateTests
dotnet build SurvivalLog.CraftQueue/SurvivalLog.CraftQueue.csproj -c Release
```
Expected:
- 所有 `.cs` 业务模块 ≤ 500 行、工具模块 ≤ 300 行、`.js` ≤ 500 行；
- `QueueStateTests` 全部 `PASS`，退出码 0；
- `SurvivalLog.CraftQueue` Release 构建 0 Error。

- [ ] **Step 3: 本地存档 commit**

```bash
git add SurvivalLog.CraftQueue/DESIGN.md SurvivalLog.CraftQueue/modcenter.json SurvivalLog.CraftQueue/game-contract.json
git commit -m "docs：同步行内拆解入队与真实进度条的文档与游戏契约"
```

---

## Self-Review Check (Completed)

1. **Spec 覆盖核对**：行内/网格小图标（Task 5）、未解锁隐藏/子配方未解锁提示（Task 1/3/5）、打开弹窗缓存 `maxQty`（Task 3/5）、多层合并+拓扑序+子任务不截断 99（Task 1/3）、同批内部待产账本与上游 `Blocked` 防雪崩（Task 2/3）、抽屉真实占格与峰值风险提醒（Task 1/3/5）、零轮询事件直推 `OnPageMessage`（Task 4/5）、取消整批（Task 2/3/4/5）、件间停顿 `3f→0.15f` 与真实 CSS 平滑进度条（Task 2/3/5）全部有明确任务承接。
2. **接口一致性核对**：`RecipePlanCore.Plan`/`CalcMaxQty`/`EstimatePeakDrawerCells`、`QueueState.HasBlockedPredecessorInBatch`/`RemoveBatch`/`MakingElapsed`/`MakingDuration`、`QueueRunner.EnqueueTree`/`CancelBatch`、`QueueUi.InstallBridge`/`PushPreview`、`window.__CQ__.sendCmd`/`setPreview` 跨任务命名与签名完全一致。
3. **行数约束预检**：拆出 `RecipePlanCore.cs`、`RecipePlanner.cs`、`queueui.picker.js` 后，所有模块均稳稳低于 500/300 行红线。
