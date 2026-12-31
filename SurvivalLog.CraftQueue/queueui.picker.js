// CraftQueue 制造笔记行内小图标 + 子配方一键拆解数量确认弹窗。
// 零轮询纪律：仅点击小图标时经 Root 原生 vuplex 通道向 C# 请求一次子树快照（含缓存的 maxQty）；
// 弹窗内点「最大」直接填入缓存 maxQty，点 +/− 或改数仅在本次点击/输入事件轻刷预览。
(function () {
    'use strict';
    var CQ = window.__CQ__;
    if (!CQ || CQ.__pickerLoaded) return;
    CQ.__pickerLoaded = 1;

    var ICON_SVG = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.1" stroke-linecap="round" stroke-linejoin="round"><path d="M4 6h11M4 12h11M4 18h7"/><path d="M18 14v6M15 17h6"/></svg>';

    var PICKER_CSS = [
        '.cq-row-btn{flex:0 0 auto;width:24px;height:22px;padding:0;display:inline-flex;align-items:center;justify-content:center;color:#f3c85c;background:linear-gradient(180deg,rgba(74,58,22,.65),rgba(44,34,14,.78));border:1px solid rgba(255,193,7,.42);border-radius:4px;cursor:pointer;transition:background .15s,border-color .15s,color .15s,box-shadow .15s}',
        '.cq-row-btn svg{width:14px;height:14px;display:block;pointer-events:none}',
        '.cq-row-btn:hover{color:#fff3c4;background:linear-gradient(180deg,rgba(168,118,28,.85),rgba(112,78,16,.9));border-color:#FFC107;box-shadow:0 0 8px rgba(255,193,7,.35)}',
        '.cq-row-btn:focus-visible{outline:2px solid #FFC107;outline-offset:2px}',
        '.cq-modal-mask{position:fixed;inset:0;z-index:120;background:rgba(0,0,0,.62);display:none;align-items:center;justify-content:center;font-family:"Microsoft YaHei",sans-serif}',
        '.cq-modal-mask.open{display:flex}',
        '.cq-modal{width:430px;max-width:92vw;max-height:82vh;background:linear-gradient(168deg,rgba(38,38,42,.98),rgba(20,20,24,.99));border:1px solid rgba(255,193,7,.46);border-radius:13px;box-shadow:0 22px 64px rgba(0,0,0,.78);display:flex;flex-direction:column;overflow:hidden;color:#eee}',
        '.cq-mh{display:flex;align-items:center;gap:10px;padding:12px 15px;border-bottom:1px solid rgba(255,255,255,.09)}',
        '.cq-mico{width:34px;height:34px;border-radius:6px;display:flex;align-items:center;justify-content:center;background:rgba(255,193,7,.08);border:1px solid rgba(255,193,7,.35);flex:none}',
        '.cq-mico img{max-width:86%;max-height:86%;object-fit:contain}',
        '.cq-mtitle{font-size:15px;font-weight:700;color:#fff4d2}.cq-msub{font-size:11.5px;color:#9a9aa2;margin-top:2px}',
        '.cq-mx{margin-left:auto;background:none;border:none;color:#999;font-size:20px;cursor:pointer;padding:2px 7px;border-radius:5px;line-height:1}',
        '.cq-mx:hover{color:#fff;background:rgba(255,255,255,.08)}',
        '.cq-mb{padding:13px 15px;overflow-y:auto;display:flex;flex-direction:column;gap:11px}',
        '.cq-qbar{display:flex;align-items:center;gap:10px;padding:9px 11px;background:rgba(8,8,10,.54);border:1px solid rgba(255,255,255,.08);border-radius:9px}',
        '.cq-qlbl{font-size:13px;color:#ddd;font-weight:600}',
        '.cq-qstep{display:flex;align-items:center;background:#141418;border:1px solid rgba(255,255,255,.16);border-radius:7px;overflow:hidden}',
        '.cq-qstep button{width:30px;height:30px;background:none;border:none;color:#ccc;font-size:16px;cursor:pointer}',
        '.cq-qstep button:hover{color:#FFC107;background:rgba(255,193,7,.08)}',
        '.cq-qstep input{width:50px;height:30px;background:none;border:none;border-left:1px solid rgba(255,255,255,.08);border-right:1px solid rgba(255,255,255,.08);color:#fff;text-align:center;font-size:14px;font-weight:600;font-family:inherit;outline:none}',
        '.cq-qstep input:focus-visible{background:rgba(255,193,7,.12)}',
        '.cq-qmax{margin-left:auto;height:30px;padding:0 11px;background:rgba(255,193,7,.1);border:1px solid rgba(255,193,7,.45);border-radius:6px;color:#FFC107;font-size:12px;font-weight:600;cursor:pointer;font-family:inherit}',
        '.cq-qmax:hover:not(:disabled){background:rgba(255,193,7,.2);border-color:#FFC107}',
        '.cq-qmax:disabled{opacity:.4;cursor:not-allowed}',
        '.cq-qhint{font-size:11.5px;color:#9a9aa2;margin-top:-5px}.cq-qhint b{color:#FFC107}',
        '.cq-alert{padding:9px 11px;border-radius:8px;font-size:12px;line-height:1.55}',
        '.cq-alert.warn{background:rgba(242,183,73,.12);border:1px solid rgba(242,183,73,.52);color:#f6d38b}',
        '.cq-alert.err{background:rgba(224,93,93,.12);border:1px solid rgba(224,93,93,.55);color:#f7b0b0}',
        '.cq-stitle{font-size:12px;color:#cfc5ab;font-weight:600;display:flex;justify-content:space-between;align-items:center;margin-bottom:5px}',
        '.cq-plist{display:flex;flex-direction:column;gap:5px;max-height:190px;overflow-y:auto}',
        '.cq-prow{display:flex;align-items:center;gap:8px;padding:6px 9px;border-radius:6px;background:rgba(10,10,13,.65);border:1px solid rgba(255,255,255,.07);font-size:12.5px}',
        '.cq-prow.target{border-color:rgba(255,193,7,.45);background:rgba(255,193,7,.08)}',
        '.cq-pidx{width:18px;height:18px;border-radius:50%;flex:none;background:rgba(255,255,255,.08);color:#bbb;font-size:11px;display:flex;align-items:center;justify-content:center;font-weight:700}',
        '.cq-prow.target .cq-pidx{background:#FFC107;color:#221702}',
        '.cq-pname{flex:1;color:#eee}.cq-pqty{color:#FFC107;font-weight:700;font-variant-numeric:tabular-nums}',
        '.cq-ptag{font-size:10.5px;padding:1px 5px;border-radius:4px;background:rgba(124,224,135,.12);color:#7CE087}',
        '.cq-ptag.goal{background:rgba(255,193,7,.18);color:#ffd970}',
        '.cq-mats{display:flex;flex-wrap:wrap;gap:6px}',
        '.cq-mpill{padding:4px 8px;border-radius:6px;font-size:11.5px;background:rgba(10,10,13,.65);border:1px solid rgba(255,255,255,.09);color:#d8d8de;font-variant-numeric:tabular-nums}',
        '.cq-mpill.lack{border-color:rgba(224,93,93,.55);background:rgba(224,93,93,.12);color:#f7b0b0}',
        '.cq-mf{display:flex;justify-content:flex-end;align-items:center;gap:10px;padding:11px 15px;border-top:1px solid rgba(255,255,255,.09);background:rgba(12,12,15,.55)}',
        '.cq-bcancel{height:33px;padding:0 15px;border-radius:7px;font-size:13px;background:rgba(255,255,255,.06);border:1px solid rgba(255,255,255,.16);color:#ccc;cursor:pointer;font-family:inherit}',
        '.cq-bcancel:hover{color:#fff;border-color:rgba(255,255,255,.32)}',
        '.cq-bok{height:33px;padding:0 17px;border-radius:7px;font-size:13px;font-weight:700;background:linear-gradient(180deg,rgba(168,118,28,.94),rgba(110,76,16,.96));border:1px solid rgba(255,193,7,.65);color:#fff6d9;cursor:pointer;font-family:inherit}',
        '.cq-bok:hover:not(:disabled){border-color:#FFC107;box-shadow:0 0 12px rgba(255,193,7,.32)}',
        '.cq-bok:disabled{opacity:.38;cursor:not-allowed}',
        '.cq-mx:focus-visible,.cq-bcancel:focus-visible,.cq-bok:focus-visible,.cq-qmax:focus-visible{outline:2px solid #FFC107;outline-offset:2px}'
    ].join('');

    var st = {
        open: false, reqId: 0, key: '', qty: 1, qtyEmpty: false,
        iconSrc: '', fallbackName: '', preview: null,
        focusHeld: false, lastDoc: null, lastWin: null
    };

    function setSearchFocus(on) {
        if (st.focusHeld === !!on) return;
        st.focusHeld = !!on;
        CQ.postProto('SEARCH_FOCUS', { focused: !!on });
    }

    function cleanupStale() {
        if (!st.open && !st.focusHeld && !st.lastDoc) return;
        st.open = false;
        st.preview = null;
        setSearchFocus(false);
        st.lastDoc = null;
        st.lastWin = null;
    }

    function attachPicker(doc, win) {
        if (st.lastDoc && st.lastDoc !== doc) cleanupStale();
        st.lastDoc = doc;
        st.lastWin = win;
        if (win && !win.__cqUnloadBound) {
            win.__cqUnloadBound = 1;
            win.addEventListener('pagehide', cleanupStale);
        }
        if (!doc.getElementById('cq-picker-style')) {
            var s = doc.createElement('style'); s.id = 'cq-picker-style'; s.textContent = PICKER_CSS; doc.head.appendChild(s);
        }
        ensureModal(doc, win);
        var list = doc.getElementById('recipe-list');
        if (list && !list.__cqObs) {
            list.__cqObs = 1;
            var rafPending = false;
            var schedule = function () {
                if (rafPending) return;
                rafPending = true;
                (win.requestAnimationFrame || setTimeout)(function () {
                    rafPending = false;
                    injectRowButtons(doc, win);
                }, 0);
            };
            new MutationObserver(schedule).observe(list, { childList: true, subtree: true });
            injectRowButtons(doc, win);
        }
    }

    function makeRowBtn(doc, win, key, titleName, iconSrc) {
        var btn = doc.createElement('button');
        btn.type = 'button';
        btn.className = 'cq-row-btn';
        btn.title = '加入制作队列（自动拆解子配方）';
        btn.setAttribute('aria-label', '加入制作队列');
        btn.innerHTML = ICON_SVG;
        btn.addEventListener('click', function (e) {
            e.stopPropagation();
            e.preventDefault();
            var tip = doc.getElementById('recipe-tooltip');
            if (tip) tip.style.display = 'none';
            openModal(doc, win, key, titleName, iconSrc);
        });
        return btn;
    }

    function injectRowButtons(doc, win) {
        var list = doc.getElementById('recipe-list');
        if (!list) return;

        var rows = list.querySelectorAll('.recipe-item');
        for (var i = 0; i < rows.length; i++) {
            var row = rows[i];
            if (row.getAttribute('data-cq-btn') === '1') continue;
            row.setAttribute('data-cq-btn', '1');
            if (row.classList.contains('craft-locked')) continue;
            var key = row.dataset ? row.dataset.benchRk : '';
            if (!key) continue;
            var nameEl = row.querySelector('.recipe-item-name');
            var imgEl = row.querySelector('.recipe-icon img');
            var btn = makeRowBtn(doc, win, key, nameEl ? nameEl.textContent : '', imgEl ? imgEl.src : '');
            var anchor = row.querySelector('.recipe-fav') || row.querySelector('.recipe-expand') || row.querySelector('.recipe-exp-ph');
            if (anchor) row.insertBefore(btn, anchor);
            else row.appendChild(btn);
        }

        var drawers = list.querySelectorAll('.note-drawer');
        for (var j = 0; j < drawers.length; j++) {
            var dr = drawers[j];
            if (dr.getAttribute('data-cq-btn') === '1') continue;
            dr.setAttribute('data-cq-btn', '1');
            if (dr.querySelector('.note-drawer-state.locked')) continue;
            var grid = dr.parentNode;
            var sel = grid ? grid.querySelector('.note-cell.sel') : null;
            var anchorAttr = sel && sel.dataset ? sel.dataset.noteAnchor : '';
            var sep = anchorAttr.indexOf('|');
            var gKey = sep >= 0 ? anchorAttr.slice(sep + 1) : '';
            if (!gKey) continue;
            var head = dr.querySelector('.note-drawer-head');
            if (!head) continue;
            var gName = head.querySelector('.note-drawer-name');
            var gImg = head.querySelector('.recipe-icon img');
            var gBtn = makeRowBtn(doc, win, gKey, gName ? gName.textContent : '', gImg ? gImg.src : '');
            var stBadge = head.querySelector('.note-drawer-state');
            if (stBadge) head.insertBefore(gBtn, stBadge);
            else head.appendChild(gBtn);
        }
    }

    function ensureModal(doc, win) {
        if (doc.getElementById('cq-modal-mask')) return;
        var mask = doc.createElement('div');
        mask.className = 'cq-modal-mask';
        mask.id = 'cq-modal-mask';
        mask.setAttribute('role', 'dialog');
        mask.setAttribute('aria-modal', 'true');
        mask.innerHTML =
            '<div class="cq-modal">' +
            '<div class="cq-mh"><div class="cq-mico" id="cq-mico"></div>' +
            '<div><div class="cq-mtitle" id="cq-mtitle"></div><div class="cq-msub" id="cq-msub"></div></div>' +
            '<button type="button" class="cq-mx" id="cq-mx" aria-label="关闭">×</button></div>' +
            '<div class="cq-mb">' +
            '<div class="cq-qbar"><span class="cq-qlbl">制作数量</span>' +
            '<div class="cq-qstep"><button type="button" id="cq-qminus" aria-label="减少">−</button>' +
            '<input type="text" id="cq-qinput" inputmode="numeric" value="1" aria-label="制作数量">' +
            '<button type="button" id="cq-qplus" aria-label="增加">+</button></div>' +
            '<button type="button" class="cq-qmax" id="cq-qmax">最大 -</button></div>' +
            '<div class="cq-qhint" id="cq-qhint"></div>' +
            '<div id="cq-malerts"></div>' +
            '<div id="cq-mplan-wrap"><div class="cq-stitle"><span id="cq-mplan-t"></span><span id="cq-mplan-e" style="color:#9a9aa2;font-weight:400"></span></div><div class="cq-plist" id="cq-mplan"></div></div>' +
            '<div id="cq-mmats-wrap"><div class="cq-stitle"><span>需消耗基础材料</span></div><div class="cq-mats" id="cq-mmats"></div></div>' +
            '</div>' +
            '<div class="cq-mf"><button type="button" class="cq-bcancel" id="cq-mcancel">取消</button>' +
            '<button type="button" class="cq-bok" id="cq-mok" disabled>确认入队</button></div></div>';
        doc.body.appendChild(mask);

        var clampQty = function (v) { var n = parseInt(v, 10); if (!n || n < 1) return 1; return n > 99 ? 99 : n; };
        var inp = doc.getElementById('cq-qinput');

        doc.getElementById('cq-mx').addEventListener('click', function () { closeModal(doc); });
        doc.getElementById('cq-mcancel').addEventListener('click', function () { closeModal(doc); });
        mask.addEventListener('click', function (e) { if (e.target === mask) closeModal(doc); });

        doc.getElementById('cq-qminus').addEventListener('click', function () {
            st.qtyEmpty = false; st.qty = clampQty(st.qty - 1); inp.value = st.qty; renderModal(doc);
        });
        doc.getElementById('cq-qplus').addEventListener('click', function () {
            st.qtyEmpty = false; st.qty = clampQty(st.qty + 1); inp.value = st.qty; renderModal(doc);
        });
        inp.addEventListener('focus', function () { inp.select(); });
        inp.addEventListener('blur', function () {
            st.qtyEmpty = false; st.qty = clampQty(inp.value); inp.value = st.qty; renderModal(doc);
        });
        inp.addEventListener('input', function () {
            var raw = String(inp.value || '').replace(/[^\d]/g, '');
            if (!raw) { st.qtyEmpty = true; renderModal(doc); return; }
            st.qtyEmpty = false;
            var n = clampQty(raw);
            st.qty = n;
            if (String(n) !== inp.value) inp.value = String(n);
            renderModal(doc);
        });
        doc.getElementById('cq-qmax').addEventListener('click', function () {
            if (!st.preview || !st.preview.ok || st.preview.maxQty <= 0) return;
            st.qtyEmpty = false;
            st.qty = clampQty(st.preview.maxQty);
            inp.value = st.qty;
            renderModal(doc);
        });
        doc.getElementById('cq-mok').addEventListener('click', function () { submitModal(doc, win); });

        doc.addEventListener('keydown', function (e) {
            if (!st.open) return;
            if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); closeModal(doc); }
            else if (e.key === 'Enter') {
                var okBtn = doc.getElementById('cq-mok');
                if (okBtn && !okBtn.disabled) { e.preventDefault(); e.stopPropagation(); submitModal(doc, win); }
            }
        }, true);
    }

    function openModal(doc, win, key, name, iconSrc) {
        st.open = true;
        st.reqId++;
        st.key = key;
        st.qty = 1;
        st.qtyEmpty = false;
        st.iconSrc = iconSrc || '';
        st.fallbackName = name || '配方';
        st.preview = null;

        // 弹窗打开期间全程持有 SEARCH_FOCUS，避免点 +/−/最大 失焦导致 Esc/热键穿透到 Unity
        setSearchFocus(true);

        var mask = doc.getElementById('cq-modal-mask');
        if (!mask) return;
        mask.classList.add('open');
        var inp = doc.getElementById('cq-qinput');
        if (inp) inp.value = '1';
        renderModal(doc);
        CQ.sendCmd(win, { op: 'preview', reqId: st.reqId, key: key });
        setTimeout(function () { if (st.open && inp) { inp.focus(); inp.select(); } }, 20);
    }

    function closeModal(doc) {
        st.open = false;
        st.qtyEmpty = false;
        setSearchFocus(false);
        var mask = doc ? doc.getElementById('cq-modal-mask') : null;
        if (mask) mask.classList.remove('open');
    }

    function submitModal(doc, win) {
        if (!st.open || st.qtyEmpty || !st.preview || !st.preview.ok) return;
        var okBtn = doc.getElementById('cq-mok');
        if (!okBtn || okBtn.disabled) return;
        var qty = st.qty, key = st.key, rid = st.reqId;
        closeModal(doc);
        CQ.sendCmd(win, { op: 'enqueueTree', reqId: rid, key: key, qty: qty });
    }

    // 轻量本地拆解预览（与 C# RecipePlanCore 完全同源：区分仓库库存与多产余量）
    function planLocal(pv, qty) {
        var byId = {}, byProd = {};
        var nodes = pv.nodes || [];
        for (var i = 0; i < nodes.length; i++) {
            byId[nodes[i].id] = nodes[i];
            if (nodes[i].id !== pv.rootId && nodes[i].prodId > 0) byProd[nodes[i].prodId] = nodes[i];
        }
        var root = byId[pv.rootId];
        if (!root) return { ok: false, error: '配方不可用', steps: [], baseNeed: {}, missingBase: {}, locked: [], peakCells: 0 };
        if (root.hasDye) return { ok: false, hasDye: true, steps: [], baseNeed: {}, missingBase: {}, locked: [], peakCells: 0 };
        if (!root.unlocked) return { ok: false, steps: [], baseNeed: {}, missingBase: {}, locked: [root.name], peakCells: 0 };

        var stockAvail = {}, craftedLeftover = {};
        var fs = pv.freeStock || {};
        for (var k in fs) if (fs[k] > 0) stockAvail[k] = fs[k];

        var usedStock = {}, planned = {}, orderHint = [], baseNeed = {}, missingBase = {}, locked = [], lockedSeen = {}, visiting = {};
        var hasDye = false;

        function consumeOrCraft(cid, need) {
            if (need <= 0) return;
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
            var short = rem;
            var sub = !visiting[cid] ? byProd[cid] : null;
            if (!sub) {
                baseNeed[cid] = (baseNeed[cid] || 0) + need;
                if (short > 0) missingBase[cid] = (missingBase[cid] || 0) + short;
                return;
            }
            if (short <= 0) return;
            if (sub.hasDye) { hasDye = true; return; }
            if (!sub.unlocked) {
                if (!lockedSeen[sub.name]) { lockedSeen[sub.name] = 1; locked.push(sub.name); }
                return;
            }
            var yld = Math.max(1, sub.yield || 1);
            var crafts = Math.ceil(short / yld);
            var left = crafts * yld - short;
            if (left > 0) craftedLeftover[cid] = (craftedLeftover[cid] || 0) + left;
            if (!planned[sub.id]) orderHint.push(sub.id);
            planned[sub.id] = (planned[sub.id] || 0) + crafts;

            visiting[cid] = 1;
            var ms = sub.mats || [];
            for (var j = 0; j < ms.length; j++) consumeOrCraft(ms[j][0], ms[j][1] * crafts);
            delete visiting[cid];
        }

        visiting[root.prodId] = 1;
        var rms = root.mats || [];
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
            steps.push({ name: node.name, crafts: craftsS, isTarget: isT, usedStock: isT ? 0 : (usedStock[node.prodId] || 0) });
            meta[node.prodId] = { area: Math.max(1, node.area || 1), stack: Math.max(1, node.stack || 1) };
            var msS = node.mats || [];
            for (var mm = 0; mm < msS.length; mm++) {
                var mc = msS[mm][0];
                if (added[mc] > 0) added[mc] = Math.max(0, added[mc] - msS[mm][1] * craftsS);
            }
            if (!node.isFurn) added[node.prodId] = (added[node.prodId] || 0) + craftsS * Math.max(1, node.yield || 1);
            var cells = 0;
            for (var ak in added) {
                if (added[ak] <= 0) continue;
                var info = meta[ak] || { area: 1, stack: 1 };
                cells += Math.ceil(added[ak] / info.stack) * info.area;
            }
            if (cells > peak) peak = cells;
        }
        var ok = !hasDye && locked.length === 0 && Object.keys(missingBase).length === 0;
        return { ok: ok, hasDye: hasDye, steps: steps, baseNeed: baseNeed, missingBase: missingBase, locked: locked, peakCells: peak };
    }

    function renderModal(doc) {
        var esc = CQ.esc;
        var ico = doc.getElementById('cq-mico'), title = doc.getElementById('cq-mtitle'), sub = doc.getElementById('cq-msub');
        var maxBtn = doc.getElementById('cq-qmax'), hint = doc.getElementById('cq-qhint'), alerts = doc.getElementById('cq-malerts');
        var planWrap = doc.getElementById('cq-mplan-wrap'), matsWrap = doc.getElementById('cq-mmats-wrap'), okBtn = doc.getElementById('cq-mok');
        if (!title) return;

        ico.innerHTML = st.iconSrc ? '<img src="' + esc(st.iconSrc) + '">' : '';
        var pv = st.preview;
        if (!pv) {
            title.textContent = st.fallbackName; sub.textContent = '正在读取库存与子配方…';
            maxBtn.textContent = '最大 -'; maxBtn.disabled = true; hint.textContent = ''; alerts.innerHTML = '';
            planWrap.style.display = 'none'; matsWrap.style.display = 'none'; okBtn.disabled = true; okBtn.textContent = '确认入队';
            return;
        }
        if (!pv.ok) {
            title.textContent = st.fallbackName; sub.textContent = '';
            maxBtn.textContent = '最大 0'; maxBtn.disabled = true; hint.textContent = '';
            alerts.innerHTML = '<div class="cq-alert err">' + esc(pv.error || '配方不可用') + '</div>';
            planWrap.style.display = 'none'; matsWrap.style.display = 'none'; okBtn.disabled = true; okBtn.textContent = '无法入队';
            return;
        }

        title.textContent = pv.name || st.fallbackName;
        sub.textContent = (pv.yield > 1 ? '每次产出 ×' + pv.yield + ' · ' : '') + (pv.isFurn ? '家具成品将拆到玄关' : '成品自动入工作台抽屉');
        maxBtn.textContent = '最大 ' + pv.maxQty;
        maxBtn.disabled = pv.maxQty <= 0;
        hint.innerHTML = pv.maxQty > 0
            ? '按当前可用库存与基础材料，最多可做 <b>' + pv.maxQty + '</b> 份'
            : '当前条件下无法制作（请查看下方提示）';

        var plan = planLocal(pv, st.qty);
        var blockedHard = plan.hasDye || plan.locked.length > 0;
        var alertHtml = [];
        if (plan.hasDye) {
            alertHtml.push('<div class="cq-alert err">含染料变体的配方暂不支持制作队列。</div>');
        } else if (plan.locked.length) {
            alertHtml.push('<div class="cq-alert err">' + plan.locked.map(function (n) { return '「<b>' + esc(n) + '</b>」配方未解锁'; }).join('、') + '，无法自动补造子材料。</div>');
        }
        var drawerFree = pv.drawerFree || 0;
        if (plan.ok && plan.peakCells > drawerFree) {
            alertHtml.push('<div class="cq-alert warn"><b>工作台抽屉空位可能不足</b>（当前剩 <b>' + drawerFree + '</b> 格，预计中间产物最多占 <b>' + plan.peakCells + '</b> 格）。抽屉满时成品会掉在地上，后续配方可能因找不到材料而暂停，建议先清理抽屉。</div>');
        }
        alerts.innerHTML = alertHtml.join('');

        planWrap.style.display = (!blockedHard && plan.steps.length) ? '' : 'none';
        if (!blockedHard && plan.steps.length) {
            doc.getElementById('cq-mplan-t').textContent = '将按顺序加入队列（共 ' + plan.steps.length + ' 项）';
            doc.getElementById('cq-mplan-e').textContent = '抽屉余 ' + drawerFree + ' 格 · 预计峰值占 ' + plan.peakCells + ' 格';
            doc.getElementById('cq-mplan').innerHTML = plan.steps.map(function (s, idx) {
                var tag = s.isTarget ? '<span class="cq-ptag goal">目标成品</span>'
                    : (s.usedStock > 0 ? '<span class="cq-ptag">已用库存 ' + s.usedStock + '</span>' : '');
                return '<div class="cq-prow' + (s.isTarget ? ' target' : '') + '">' +
                    '<span class="cq-pidx">' + (idx + 1) + '</span>' +
                    '<span class="cq-pname">' + esc(s.name) + '</span>' + tag +
                    '<span class="cq-pqty">×' + s.crafts + '</span></div>';
            }).join('');
        }

        var baseKeys = Object.keys(plan.baseNeed);
        matsWrap.style.display = (!blockedHard && baseKeys.length) ? '' : 'none';
        if (!blockedHard && baseKeys.length) {
            var names = pv.itemNames || {}, fs = pv.freeStock || {};
            doc.getElementById('cq-mmats').innerHTML = baseKeys.map(function (cid) {
                var need = plan.baseNeed[cid], have = fs[cid] || 0, miss = plan.missingBase[cid] || 0;
                return '<span class="cq-mpill' + (miss > 0 ? ' lack' : '') + '">' + esc(names[cid] || ('#' + cid)) +
                    ' ' + need + '/' + have + (miss > 0 ? '（缺 ' + miss + '）' : '') + '</span>';
            }).join('');
        }

        var canSubmit = plan.ok && !st.qtyEmpty;
        okBtn.disabled = !canSubmit;
        okBtn.textContent = canSubmit ? ('确认入队（' + plan.steps.length + ' 项）') : (st.qtyEmpty ? '请输入数量' : '无法入队');
    }

    CQ.onPreview = function (data) {
        if (!st.open || !data || data.reqId !== st.reqId) return;
        st.preview = data;
        if (st.lastDoc) renderModal(st.lastDoc);
    };

    CQ.mountHooks.push(attachPicker);
    CQ.unmountHooks.push(cleanupStale);
    var cur = CQ.findToolTable();
    if (cur) attachPicker(cur.doc, cur.win);
})();
