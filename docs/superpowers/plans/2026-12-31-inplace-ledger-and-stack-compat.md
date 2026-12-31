# CraftQueue 原地记账与堆叠兼容实施计划

> **For agentic workers:** Executing inline in this session (user approved direct implementation & verification).

**Goal:** 移除入队搬进工作台抽屉的预占步骤，改为按材料种类原地记账，并支持堆叠 mod 下的按需拆堆派发与完工防吞堆保护。

**Architecture:** `QueueState` 维护按 `ConfigId` 汇总的内存账本；`MaterialPicker` 负责总量核算与单份选料规划（纯函数）；`ItemSplitOps` 负责开工临拆（`AddItem(..., ownStack: true)`）与取消/失败回滚；`CraftConsumeGuard` 通过 Harmony 钩住队列在制期间的 `TryCreateItem` / `ForceRemoveItem` 防止误吞整堆；`ProductCollector` 承接成品收尾使 `QueueRunner` 精简在 500 行内。

**Tech Stack:** C# (.NET 6 / BepInEx IL2CPP / HarmonyLib / Il2CppInterop), `dotnet build`, `tests/QueueStateTests`

**Spec:** `docs/superpowers/specs/2026-12-31-inplace-ledger-and-stack-compat-design.md`

## Global Constraints

- 队列与账本仅存会话内存，不改存档、不改游戏文件、不碰 `ItemData.Locked`。
- 成品去向不变：普通成品入工作台抽屉（满则落地），家具包裹拆到玄关。
- 行数约束：后端模块 ≤ 500 行，工具/辅助模块 ≤ 300 行。
- 未安装堆叠 mod 时全程零拆堆、零搬运、零额外占格。
- 同步维护 `game-contract.json` 与 `DESIGN.md`。

## Review Focus

1. 无堆叠环境（所有材料 `cnt == 1`）：`PlanOnePortion` 必须全部产出 `NeedSplit = false`，不触发任何拆堆或搬运。
2. 混合粒度堆（如 `[2, 50]` 需 `3`）：`PlanOnePortion` 必须先消耗 `2`（不拆）再从 `50` 拆 `1`，而非拆出 `3` 浪费拆格。
3. 拆堆部分失败（第一种材料拆成功、第二种容器无空格）：必须回滚第一种已拆出的临时件并回原堆，净库存与格数不变。
4. `StartProduction` 被拒（精力不足）或制作中取消：必须将已拆临时件回滚合并回原堆，且释放 `CraftConsumeGuard`。
5. 制作中玩家整理/并堆：若在制实例被并大（`ItemCount > expect`），`CraftConsumeGuard` 仅扣 `expect`；若在制实例被吞失致 `NoReceive`，不扣 `Left`。

---

### Task 1: 数据模型与内存账本（`QueueState.cs`）

**Files:**
- Modify: `SurvivalLog.CraftQueue/QueueState.cs`
- Test: `tests/QueueStateTests/Program.cs`

**Interfaces:**
- Produces:
  - `SplitRecord(long SplitId, long SourceId, long SourceOwnerId, int Count)`
  - `CraftTask.UnitMaterials` (`Dictionary<int, int>`), `CurrentExpectedCounts` (`Dictionary<long, int>`), `SplitRecords` (`List<SplitRecord>`)
  - `QueueState.ReservedCounts` (`Dictionary<int, int>`), `SyncReservedCounts()`, `GetReservedCount(int)`, `HasAnyReserved`, `ClearAll()`

- [ ] **Step 1:** 在 `tests/QueueStateTests/Program.cs` 更新并新增账本断言（`Queued`/`Dispatched` 计账、`Blocked` 不占账、`Remove` 释放、`ClearAll` 清零）。
- [ ] **Step 2:** 更新 `QueueState.cs` 实现新账本与 `SplitRecord`，删除旧 `ReservedItemIds` / `ReserveGroups`。

### Task 2: 纯算法选料与按需拆堆模块（`MaterialPicker.cs`、`ItemSplitOps.cs`）

**Files:**
- Create: `SurvivalLog.CraftQueue/ItemSplitOps.cs`
- Modify: `SurvivalLog.CraftQueue/MaterialPicker.cs`
- Modify: `SurvivalLog.CraftQueue/CraftGate.cs`
- Test: `tests/QueueStateTests/Program.cs`

**Interfaces:**
- Consumes: `QueueState.ReservedCounts`, `QueueState.GetReservedCount`, `SplitRecord`
- Produces:
  - `PickPlanItem(long Id, int ConfigId, int Take, bool NeedSplit)`
  - `MaterialPicker.BuildUnitMap(...)`
  - `MaterialPicker.HasEnoughAfterReserve(...)`
  - `MaterialPicker.PlanOnePortion(List<(long id, int cid, int cnt)> pool, Dictionary<int, int> unit)`
  - `MaterialPicker.CanEnqueue(...)` / `CanRecoverOne(...)` / `AcquireForDispatch(...)`
  - `MaterialPicker.CountAvailExcludingReserved(int configId, long extraOwner = 0)`
  - `ItemSplitOps.TrySplitForCraft(...)` / `RollbackSplits(...)`

- [ ] **Step 1:** 在 `tests/QueueStateTests/Program.cs` 添加 `HasEnoughAfterReserve` 与 `PlanOnePortion` 单测（覆盖单件零拆、整堆零拆、大堆拆出、混合粒度 `[2,50]` 需 `3`、多材料组合、不足返回 `null`）。
- [ ] **Step 2:** 创建 `ItemSplitOps.cs`，实现 `AddItem(..., ownStack: true)` 拆分与 `RollbackSplits` 原子回滚。
- [ ] **Step 3:** 改造 `MaterialPicker.cs` 移除抽屉搬运预占与大堆拒绝，改用真实数量记账与 `AcquireForDispatch`；同步更新 `CraftGate.cs` 使用 `QueueState.HasAnyReserved`。

### Task 3: 完工防吞堆安全网与成品收尾拆分（`CraftConsumeGuard.cs`、`ProductCollector.cs`、`QueueRunner.cs`、`CraftQueuePlugin.cs`、`QueueUi.cs`、`queueui.page.js`）

**Files:**
- Create: `SurvivalLog.CraftQueue/CraftConsumeGuard.cs`
- Create: `SurvivalLog.CraftQueue/ProductCollector.cs`
- Modify: `SurvivalLog.CraftQueue/QueueRunner.cs`
- Modify: `SurvivalLog.CraftQueue/CraftQueuePlugin.cs`
- Modify: `SurvivalLog.CraftQueue/QueueUi.cs`
- Modify: `SurvivalLog.CraftQueue/queueui.page.js`

**Interfaces:**
- Consumes: `MaterialPicker.*`, `ItemSplitOps.*`, `QueueState.*`
- Produces:
  - `CraftConsumeGuard.Install()` / `SetActive(long, Dictionary<long, int>)` / `ClearActive()`
  - `ProductCollector.ScanProductIds(int, long)` / `Collect(CraftTask, long, Dictionary<long, long>)`

- [ ] **Step 1:** 创建 `CraftConsumeGuard.cs` 并在 `CraftQueuePlugin.Load()` 安装。
- [ ] **Step 2:** 创建 `ProductCollector.cs` 迁移成品与家具包裹收尾逻辑，缩减 `QueueRunner.cs` 至 ≤ 500 行。
- [ ] **Step 3:** 改造 `QueueRunner.cs`（原地入队 + 台面匹配退回 + 现场 `AcquireForDispatch` + 拒绝/取消/中断回滚拆堆 + 2 秒冷却恢复）。
- [ ] **Step 4:** 更新 `QueueUi.cs` 与 `queueui.page.js` 的提示文案与原因后缀。

### Task 4: 文档同步、单测、编译与部署验证

**Files:**
- Modify: `SurvivalLog.CraftQueue/game-contract.json`
- Modify: `SurvivalLog.CraftQueue/DESIGN.md`

- [ ] **Step 1:** 运行 `dotnet run --project tests/QueueStateTests/QueueStateTests.csproj`，确认全部 PASS。
- [ ] **Step 2:** 运行 `dotnet build SurvivalLog.CraftQueue/SurvivalLog.CraftQueue.csproj -c Release`，确认 0 警告/0 错误。
- [ ] **Step 3:** 检查所有修改/新增文件行数均在上限内，更新 `game-contract.json` 与 `DESIGN.md`。
- [ ] **Step 4:** 检查部署路径并按最新编译产物部署到游戏 `BepInEx\plugins\SurvivalLog.CraftQueue.dll`。
