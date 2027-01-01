'use strict';
const assert = require('assert');
const fs = require('fs');
const path = require('path');
const vm = require('vm');

const planJsPath = path.resolve(__dirname, '../../SurvivalLog.CraftQueue/queueui.plan.js');
const src = fs.readFileSync(planJsPath, 'utf8');
const sandbox = { window: { __CQ__: {} } };
vm.runInNewContext(src, sandbox);
const rawPlanLocal = sandbox.window.__CQ__.planLocal;
assert.strictEqual(typeof rawPlanLocal, 'function', 'CQ.planLocal should be a function');
const planLocal = (pv, qty) => JSON.parse(JSON.stringify(rawPlanLocal(pv, qty)));

const powerPv = {
    ok: true, rootId: 312, name: '家用储电站包裹', yield: 1, isFurn: true,
    maxQty: 3, drawerFree: 596, drawerCap: 600,
    nodes: [
        { id: 312, prodId: 14013, name: '家用储电站包裹', yield: 1, unlocked: true, hasDye: false, isFurn: true, area: 4, stack: 1, mats: [[20102, 3], [20104, 3], [20210, 3]] },
        { id: 15, prodId: 20210, name: '电器元件', yield: 1, unlocked: true, hasDye: false, isFurn: false, area: 1, stack: 999, mats: [[20103, 1], [20104, 1], [20102, 1]] },
        { id: 2, prodId: 20102, name: '容器', yield: 1, unlocked: true, hasDye: false, isFurn: false, area: 1, stack: 999, mats: [[20002, 3]] }
    ],
    itemNames: { 14013: '家用储电站包裹', 20210: '电器元件', 20102: '容器', 20103: '塑胶片', 20104: '铁丝', 20002: '碎玻璃' },
    freeStock: { 20102: 2, 20104: 25, 20210: 3, 20103: 14, 20002: 39 }
};

// 1. 截图同款：家用储电站包裹 x1，完整列出 3 项直接材料 + 1 项子任务
const p1 = planLocal(powerPv, 1);
assert.strictEqual(p1.ok, true);
assert.strictEqual(p1.subCount, 1);
assert.strictEqual(p1.directMats.length, 3);
assert.deepStrictEqual(
    p1.directMats.map(m => [m.name, m.need, m.have, m.short, m.subCrafts]),
    [['容器', 3, 2, 1, 1], ['铁丝', 3, 25, 0, 0], ['电器元件', 3, 3, 0, 0]]
);
assert.strictEqual(p1.steps[0].name, '容器');
assert.strictEqual(p1.steps[0].totalNeed, 3);
assert.strictEqual(p1.steps[0].usedStock, 2);
assert.strictEqual(p1.steps[0].crafts, 1);

// 2. 调到 x2：容器与铁丝公共子材料叠加（容器共需 9 现有 2 补造 7，铁丝总需 9）
const p2 = planLocal(powerPv, 2);
assert.strictEqual(p2.ok, true);
assert.strictEqual(p2.subCount, 2);
assert.strictEqual(p2.steps[0].name, '容器');
assert.strictEqual(p2.steps[0].totalNeed, 9);
assert.strictEqual(p2.steps[0].usedStock, 2);
assert.strictEqual(p2.steps[0].crafts, 7);
assert.strictEqual(p2.baseNeed[20104], 9);
assert.strictEqual(p2.baseNeed[20002], 21);

// 3. 直用容器够用(6/6)，但子任务电器元件还需 3 个容器 -> subCrafts=3 同步标出
const p3 = planLocal({ ...powerPv, freeStock: { ...powerPv.freeStock, 20102: 6 } }, 2);
const dmContainer = p3.directMats.find(m => m.cid === 20102);
assert.strictEqual(dmContainer.short, 0);
assert.strictEqual(dmContainer.subCrafts, 3);

// 4. 全现货：无需子任务
const p4 = planLocal({ ...powerPv, freeStock: { 20102: 8, 20104: 20, 20210: 6 } }, 1);
assert.strictEqual(p4.ok, true);
assert.strictEqual(p4.subCount, 0);
assert.strictEqual(p4.directMats.every(m => m.short === 0), true);

// 5. 底料不足（腐肉排）
const rotPv = {
    ok: true, rootId: 401, name: '腐肉排', yield: 1, isFurn: false, maxQty: 0, drawerFree: 36, drawerCap: 40,
    nodes: [
        { id: 401, prodId: 50002, name: '腐肉排', yield: 1, unlocked: true, hasDye: false, isFurn: false, area: 1, stack: 10, mats: [[50001, 2], [50003, 1]] },
        { id: 400, prodId: 50001, name: '腐肉块', yield: 1, unlocked: true, hasDye: false, isFurn: false, area: 1, stack: 10, mats: [[50000, 2]] }
    ],
    itemNames: { 50002: '腐肉排', 50001: '腐肉块', 50003: '食盐', 50000: '腐肉条' },
    freeStock: { 50001: 1, 50003: 5, 50000: 0 }
};
const p5 = planLocal(rotPv, 1);
assert.strictEqual(p5.ok, false);
assert.strictEqual(p5.missingBase[50000], 2);
assert.strictEqual(p5.directMats[0].short, 1);

// 6. 子配方未解锁
const lockPv = {
    ok: true, rootId: 500, name: '控制箱', yield: 1, isFurn: false, maxQty: 0, drawerFree: 40, drawerCap: 120,
    nodes: [
        { id: 500, prodId: 30001, name: '控制箱', yield: 1, unlocked: true, hasDye: false, isFurn: false, area: 2, stack: 10, mats: [[20220, 2], [20108, 2]] },
        { id: 30, prodId: 20220, name: '集成电路', yield: 1, unlocked: false, hasDye: false, isFurn: false, area: 1, stack: 99, mats: [[20210, 2]] }
    ],
    itemNames: { 30001: '控制箱', 20220: '集成电路', 20108: '不锈钢板', 20210: '电器元件' },
    freeStock: { 20220: 1, 20108: 6, 20210: 10 }
};
const p6 = planLocal(lockPv, 1);
assert.strictEqual(p6.ok, false);
assert.deepStrictEqual(p6.locked, ['集成电路']);
assert.strictEqual(p6.directMats[0].subUnlocked, false);

// 7. 单次多产余量复用不误计 usedStock
const multiPv = {
    ok: true, rootId: 10, name: '成品', yield: 1, isFurn: false, maxQty: 5, drawerFree: 40, drawerCap: 40,
    nodes: [
        { id: 10, prodId: 100, name: '成品', yield: 1, unlocked: true, hasDye: false, isFurn: false, area: 1, stack: 10, mats: [[200, 1], [300, 1]] },
        { id: 11, prodId: 200, name: '组件A', yield: 1, unlocked: true, hasDye: false, isFurn: false, area: 1, stack: 10, mats: [[400, 2]] },
        { id: 12, prodId: 300, name: '组件B', yield: 1, unlocked: true, hasDye: false, isFurn: false, area: 1, stack: 10, mats: [[400, 1]] },
        { id: 13, prodId: 400, name: '子弹', yield: 2, unlocked: true, hasDye: false, isFurn: false, area: 1, stack: 99, mats: [[500, 1]] }
    ],
    itemNames: { 100: '成品', 200: '组件A', 300: '组件B', 400: '子弹', 500: '火药' },
    freeStock: { 400: 1, 500: 10 }
};
const p7 = planLocal(multiPv, 1);
const bulletStep = p7.steps.find(s => s.prodId === 400);
assert.strictEqual(bulletStep.totalNeed, 3);
assert.strictEqual(bulletStep.usedStock, 1);
assert.strictEqual(bulletStep.crafts, 1);

console.log('JS PLAN TESTS: 7/7 PASS');
