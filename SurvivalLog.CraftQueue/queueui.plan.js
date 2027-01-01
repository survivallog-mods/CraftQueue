// CraftQueue 前端纯算法拆解器（零 DOM，与 C# RecipePlanCore 完全同源）：
// 计算单次确认弹窗所需的：直接材料明细（需要/现有/缺口）、按拓扑序排列的子任务清单（含总需/现用/补造）、
// 全链路基础材料汇总（需/有/缺）及抽屉峰值占格估算。
(function () {
    'use strict';
    var CQ = window.__CQ__;
    if (!CQ || CQ.planLocal) return;

    function emptyPlan(extra) {
        var r = {
            ok: false, hasDye: false, error: '', steps: [], directMats: [],
            baseNeed: {}, missingBase: {}, locked: [], peakCells: 0, subCount: 0
        };
        if (extra) for (var k in extra) r[k] = extra[k];
        return r;
    }

    function buildDirectMats(rms, qty, pv, byProd, totalNeedByProd, planned) {
        var fs = pv.freeStock || {}, names = pv.itemNames || {};
        var list = [];
        for (var i = 0; i < rms.length; i++) {
            var cid = rms[i][0];
            var need = rms[i][1] * qty;
            var have = fs[cid] || 0;
            var subNode = byProd[cid] || null;
            var subCrafts = subNode ? (planned[subNode.id] || 0) : 0;
            list.push({
                cid: cid,
                name: names[cid] || ('#' + cid),
                need: need,
                totalNeed: totalNeedByProd[cid] || need,
                have: have,
                short: Math.max(0, need - have),
                hasSub: !!subNode,
                subUnlocked: subNode ? !!subNode.unlocked : false,
                subCrafts: subCrafts,
                subYield: subNode ? Math.max(1, subNode.yield || 1) : 1
            });
        }
        return list;
    }

    CQ.planLocal = function planLocal(pv, qty) {
        var byId = {}, byProd = {};
        var nodes = pv.nodes || [];
        for (var i = 0; i < nodes.length; i++) {
            byId[nodes[i].id] = nodes[i];
            if (nodes[i].id !== pv.rootId && nodes[i].prodId > 0) byProd[nodes[i].prodId] = nodes[i];
        }
        var root = byId[pv.rootId];
        if (!root) return emptyPlan({ error: '配方不可用' });
        var rms = root.mats || [];
        if (root.hasDye) return emptyPlan({ hasDye: true, directMats: buildDirectMats(rms, qty, pv, byProd, {}, {}) });
        if (!root.unlocked) return emptyPlan({ locked: [root.name], directMats: buildDirectMats(rms, qty, pv, byProd, {}, {}) });

        var stockAvail = {}, craftedLeftover = {};
        var fs = pv.freeStock || {};
        for (var k in fs) if (fs[k] > 0) stockAvail[k] = fs[k];

        var totalNeedByProd = {}, usedStock = {}, planned = {}, orderHint = [];
        var baseNeed = {}, missingBase = {}, locked = [], lockedSeen = {}, visiting = {};
        var hasDye = false;

        function consumeOrCraft(cid, need) {
            if (need <= 0) return;
            totalNeedByProd[cid] = (totalNeedByProd[cid] || 0) + need;
            var rem = need;
            if (craftedLeftover[cid] > 0) {
                var useLo = Math.min(craftedLeftover[cid], rem);
                craftedLeftover[cid] -= useLo;
                rem -= useLo;
            }
            var have = stockAvail[cid] || 0;
            var useStock = Math.min(have, rem);
            if (useStock > 0) {
                stockAvail[cid] = have - useStock;
                usedStock[cid] = (usedStock[cid] || 0) + useStock;
                rem -= useStock;
            }
            var shortAmt = rem;
            var sub = !visiting[cid] ? byProd[cid] : null;
            if (!sub) {
                baseNeed[cid] = (baseNeed[cid] || 0) + need;
                if (shortAmt > 0) missingBase[cid] = (missingBase[cid] || 0) + shortAmt;
                return;
            }
            if (shortAmt <= 0) return;
            if (sub.hasDye) { hasDye = true; return; }
            if (!sub.unlocked) {
                if (!lockedSeen[sub.name]) { lockedSeen[sub.name] = 1; locked.push(sub.name); }
                return;
            }
            var yld = Math.max(1, sub.yield || 1);
            var crafts = Math.ceil(shortAmt / yld);
            var left = crafts * yld - shortAmt;
            if (left > 0) craftedLeftover[cid] = (craftedLeftover[cid] || 0) + left;
            if (!planned[sub.id]) orderHint.push(sub.id);
            planned[sub.id] = (planned[sub.id] || 0) + crafts;

            visiting[cid] = 1;
            var ms = sub.mats || [];
            for (var j = 0; j < ms.length; j++) consumeOrCraft(ms[j][0], ms[j][1] * crafts);
            delete visiting[cid];
        }

        visiting[root.prodId] = 1;
        for (var r = 0; r < rms.length; r++) consumeOrCraft(rms[r][0], rms[r][1] * qty);
        delete visiting[root.prodId];

        planned[root.id] = qty;
        if (orderHint.indexOf(root.id) < 0) orderHint.push(root.id);

        var ridByProd = {}, inDeg = {}, adj = {};
        for (var a = 0; a < orderHint.length; a++) {
            var idA = orderHint[a]; inDeg[idA] = 0; adj[idA] = [];
            ridByProd[byId[idA].prodId] = idA;
        }
        for (var b = 0; b < orderHint.length; b++) {
            var idB = orderHint[b], msB = byId[idB].mats || [];
            for (var m = 0; m < msB.length; m++) {
                var dep = ridByProd[msB[m][0]];
                if (dep && dep !== idB) { adj[dep].push(idB); inDeg[idB]++; }
            }
        }
        var q = [], sorted = [], placed = {};
        for (var c = 0; c < orderHint.length; c++) if (inDeg[orderHint[c]] === 0) q.push(orderHint[c]);
        while (q.length) {
            var cur = q.shift(); sorted.push(cur); placed[cur] = 1;
            for (var d = 0; d < adj[cur].length; d++) {
                var nxt = adj[cur][d]; inDeg[nxt]--;
                if (inDeg[nxt] === 0) q.push(nxt);
            }
        }
        for (var e = 0; e < orderHint.length; e++) if (!placed[orderHint[e]]) sorted.push(orderHint[e]);

        var steps = [], added = {}, meta = {}, peak = 0;
        for (var s = 0; s < sorted.length; s++) {
            var node = byId[sorted[s]];
            var isT = node.id === root.id;
            var craftsS = planned[node.id];
            var yldS = Math.max(1, node.yield || 1);
            steps.push({
                id: node.id,
                prodId: node.prodId,
                name: node.name,
                crafts: craftsS,
                yield: yldS,
                isTarget: isT,
                totalNeed: isT ? qty : (totalNeedByProd[node.prodId] || (craftsS * yldS)),
                usedStock: isT ? 0 : (usedStock[node.prodId] || 0)
            });
            meta[node.prodId] = { area: Math.max(1, node.area || 1), stack: Math.max(1, node.stack || 1) };
            var msS = node.mats || [];
            for (var mm = 0; mm < msS.length; mm++) {
                var mc = msS[mm][0];
                if (added[mc] > 0) added[mc] = Math.max(0, added[mc] - msS[mm][1] * craftsS);
            }
            if (!node.isFurn) added[node.prodId] = (added[node.prodId] || 0) + craftsS * yldS;
            var cells = 0;
            for (var ak in added) {
                if (added[ak] <= 0) continue;
                var info = meta[ak] || { area: 1, stack: 1 };
                cells += Math.ceil(added[ak] / info.stack) * info.area;
            }
            if (cells > peak) peak = cells;
        }

        var directMats = buildDirectMats(rms, qty, pv, byProd, totalNeedByProd, planned);
        var ok = !hasDye && locked.length === 0 && Object.keys(missingBase).length === 0;
        return {
            ok: ok, hasDye: hasDye, error: '', steps: steps, directMats: directMats,
            baseNeed: baseNeed, missingBase: missingBase, locked: locked,
            peakCells: peak, subCount: Math.max(0, steps.length - 1)
        };
    };
})();
