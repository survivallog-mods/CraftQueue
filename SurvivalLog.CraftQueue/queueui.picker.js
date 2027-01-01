// CraftQueue 制造笔记行内小图标 + 三分区数量确认弹窗（本配方材料表 / 需配发子任务 / 全链路底料核对）。
// 零轮询纪律：仅点击小图标时经 Root 原生 vuplex 通道向 C# 请求一次子树快照（含缓存的 maxQty）；
// 弹窗内点「最大」直接填入缓存 maxQty，点 +/− 或改数仅在本次点击/输入事件轻刷预览。
(function () {
    'use strict';
    var CQ = window.__CQ__;
    if (!CQ || CQ.__pickerLoaded) return;
    CQ.__pickerLoaded = 1;

    var SVG = {
        row: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.1" stroke-linecap="round" stroke-linejoin="round"><path d="M4 6h11M4 12h11M4 18h7"/><path d="M18 14v6M15 17h6"/></svg>',
        box: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round"><path d="M21 8a2 2 0 0 0-1-1.73l-7-4a2 2 0 0 0-2 0l-7 4A2 2 0 0 0 3 8v8a2 2 0 0 0 1 1.73l7 4a2 2 0 0 0 2 0l7-4A2 2 0 0 0 21 16Z"/><path d="m3.3 7 8.7 5 8.7-5"/><path d="M12 22V12"/></svg>',
        check: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.6" stroke-linecap="round" stroke-linejoin="round"><path d="M20 6 9 17l-5-5"/></svg>',
        branch: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.3" stroke-linecap="round" stroke-linejoin="round"><path d="M6 3v12"/><circle cx="18" cy="6" r="3"/><circle cx="6" cy="18" r="3"/><path d="M18 9a9 9 0 0 1-9 9"/></svg>',
        alert: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="m21.73 18-8-14a2 2 0 0 0-3.48 0l-8 14A2 2 0 0 0 4 21h16a2 2 0 0 0 1.73-3Z"/><path d="M12 9v4"/><path d="M12 17h.01"/></svg>',
        lock: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><rect width="18" height="11" x="3" y="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/></svg>'
    };

    var PICKER_CSS = [
        '.cq-row-btn{flex:0 0 auto;width:24px;height:22px;padding:0;display:inline-flex;align-items:center;justify-content:center;color:#f3c85c;background:linear-gradient(180deg,rgba(74,58,22,.65),rgba(44,34,14,.78));border:1px solid rgba(255,193,7,.42);border-radius:4px;cursor:pointer;transition:background .15s,border-color .15s,color .15s,box-shadow .15s}',
        '.cq-row-btn svg{width:14px;height:14px;display:block;pointer-events:none}.cq-row-btn:focus-visible{outline:2px solid #FFC107;outline-offset:2px}',
        '.cq-row-btn:hover{color:#fff3c4;background:linear-gradient(180deg,rgba(168,118,28,.85),rgba(112,78,16,.9));border-color:#FFC107;box-shadow:0 0 8px rgba(255,193,7,.35)}',
        '.cq-modal-mask{position:fixed;inset:0;z-index:120;background:rgba(0,0,0,.64);display:none;align-items:center;justify-content:center;font-family:"Microsoft YaHei",sans-serif}.cq-modal-mask.open{display:flex}',
        '.cq-modal{width:486px;max-width:94vw;max-height:86vh;background:linear-gradient(168deg,rgba(36,36,40,.98),rgba(18,18,22,.99));border:1px solid rgba(255,193,7,.46);border-radius:14px;box-shadow:0 24px 68px rgba(0,0,0,.82);display:flex;flex-direction:column;overflow:hidden;color:#f2ede0}',
        '.cq-mh{display:flex;align-items:center;gap:11px;padding:13px 16px;border-bottom:1px solid rgba(255,255,255,.09)}',
        '.cq-mico{width:38px;height:38px;border-radius:8px;display:flex;align-items:center;justify-content:center;background:linear-gradient(180deg,rgba(255,193,7,.14),rgba(255,193,7,.04));border:1px solid rgba(255,193,7,.42);color:#FFC107;flex:none}',
        '.cq-mico img{max-width:86%;max-height:86%;object-fit:contain}.cq-mico svg{width:20px;height:20px}',
        '.cq-mh-txt{min-width:0;flex:1}.cq-mtitle{font-size:16px;font-weight:700;color:#fff5d6;line-height:1.25}.cq-msub{font-size:12px;color:#9f9ca6;margin-top:3px}',
        '.cq-mx{width:30px;height:30px;background:none;border:none;border-radius:6px;color:#9e9ba6;font-size:20px;cursor:pointer;display:inline-flex;align-items:center;justify-content:center;flex:none}.cq-mx:hover{color:#fff;background:rgba(255,255,255,.08)}',
        '.cq-mb{padding:13px 16px 14px;overflow-y:auto;display:flex;flex-direction:column;gap:12px}.cq-mb::-webkit-scrollbar{width:5px}.cq-mb::-webkit-scrollbar-thumb{background:rgba(255,255,255,.18);border-radius:3px}',
        '.cq-qbar{display:flex;align-items:center;gap:10px;padding:9px 12px;background:rgba(10,10,13,.68);border:1px solid rgba(255,255,255,.08);border-radius:10px}.cq-qlbl{font-size:13px;color:#f2ede0;font-weight:600}',
        '.cq-qstep{display:flex;align-items:center;background:#141418;border:1px solid rgba(255,255,255,.16);border-radius:7px;overflow:hidden}',
        '.cq-qstep button{width:32px;height:30px;background:none;border:none;color:#d6d3cb;font-size:16px;cursor:pointer}.cq-qstep button:hover:not(:disabled){color:#FFC107;background:rgba(255,193,7,.1)}',
        '.cq-qstep button:disabled,.cq-qstep input:disabled,.cq-qmax:disabled,.cq-bok:disabled{opacity:.36;cursor:not-allowed}',
        '.cq-qstep input{width:52px;height:30px;background:none;border:none;border-left:1px solid rgba(255,255,255,.09);border-right:1px solid rgba(255,255,255,.09);color:#fff;text-align:center;font-size:14px;font-weight:700;font-family:inherit;font-variant-numeric:tabular-nums;outline:none}.cq-qstep input:focus-visible{background:rgba(255,193,7,.12)}',
        '.cq-qmax{margin-left:auto;height:30px;padding:0 12px;background:rgba(255,193,7,.12);border:1px solid rgba(255,193,7,.45);border-radius:7px;color:#FFC107;font-size:12px;font-weight:600;cursor:pointer;font-family:inherit;font-variant-numeric:tabular-nums}.cq-qmax:hover:not(:disabled){background:rgba(255,193,7,.22);border-color:#FFC107}',
        '.cq-meta-row{display:flex;align-items:center;justify-content:space-between;gap:8px;margin-top:-6px;padding:0 2px;font-size:12px;color:#9f9ca6;font-variant-numeric:tabular-nums}.cq-meta-row b{color:#FFC107;font-weight:700}.cq-meta-row .drawer-warn{color:#f5c058;font-weight:600}',
        '.cq-alert{display:flex;align-items:flex-start;gap:8px;padding:9px 11px;border-radius:9px;font-size:12px;line-height:1.55}.cq-alert svg{width:15px;height:15px;flex:none;margin-top:2px}',
        '.cq-alert.warn{background:rgba(245,192,88,.12);border:1px solid rgba(245,192,88,.48);color:#f8d891}.cq-alert.err{background:rgba(224,93,93,.14);border:1px solid rgba(224,93,93,.55);color:#ffb3b3}',
        '.cq-sec{display:flex;flex-direction:column;gap:6px}.cq-sec-h{display:flex;align-items:center;justify-content:space-between;gap:8px;font-size:12.5px;font-weight:700;color:#dfd3b8}.cq-sec-h .sub-hint{font-size:11.5px;font-weight:400;color:#9f9ca6}',
        '.cq-mat-table{background:rgba(10,10,13,.68);border:1px solid rgba(255,255,255,.08);border-radius:9px;overflow:hidden}',
        '.cq-mt-head,.cq-mt-row{display:grid;grid-template-columns:minmax(0,1.35fr) 54px 58px minmax(124px,1.25fr);align-items:center;gap:6px;padding:6px 10px}',
        '.cq-mt-head{background:rgba(255,255,255,.035);border-bottom:1px solid rgba(255,255,255,.07);font-size:11px;color:#9f9ca6;font-weight:600}',
        '.cq-mt-head .num,.cq-mt-row .num{text-align:right;font-variant-numeric:tabular-nums}.cq-mt-head .st-col,.cq-mt-row .st-col{text-align:right;display:flex;justify-content:flex-end}',
        '.cq-mt-row{font-size:12.5px;border-top:1px solid rgba(255,255,255,.045);padding-top:7px;padding-bottom:7px}.cq-mt-row:first-of-type{border-top:none}',
        '.cq-mt-row.is-lack{background:rgba(224,93,93,.06)}.cq-mt-row.is-sub{background:rgba(110,198,255,.045)}',
        '.cq-mt-name{color:#f2ede0;font-weight:500;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}.cq-mt-need{color:#f4e6c3;font-weight:700}.cq-mt-have{color:#d6d3cb}.cq-mt-have.short{color:#ff9c9c;font-weight:600}',
        '.cq-mbadge{display:inline-flex;align-items:center;gap:4px;padding:2px 7px;border-radius:5px;font-size:11px;font-weight:600;white-space:nowrap;line-height:1.35;font-variant-numeric:tabular-nums}.cq-mbadge svg{width:11px;height:11px;flex:none}',
        '.cq-mbadge.ok{background:rgba(124,224,135,.12);border:1px solid rgba(124,224,135,.34);color:#7CE087}.cq-mbadge.sub{background:rgba(110,198,255,.12);border:1px solid rgba(110,198,255,.38);color:#6ec6ff}',
        '.cq-mbadge.err{background:rgba(224,93,93,.14);border:1px solid rgba(224,93,93,.55);color:#ff9c9c}.cq-mbadge.goal{background:rgba(255,193,7,.12);border:1px solid rgba(255,193,7,.45);color:#ffd970}',
        '.cq-direct-ok{display:flex;align-items:center;gap:8px;padding:9px 11px;border-radius:9px;background:rgba(124,224,135,.07);border:1px solid rgba(124,224,135,.28);font-size:12px;color:#b7ecc0}.cq-direct-ok svg{width:15px;height:15px;color:#7CE087;flex:none}',
        '.cq-sub-list{display:flex;flex-direction:column;gap:5px;max-height:185px;overflow-y:auto;padding-right:2px}.cq-sub-list::-webkit-scrollbar{width:4px}.cq-sub-list::-webkit-scrollbar-thumb{background:rgba(255,255,255,.18);border-radius:2px}',
        '.cq-step-card{display:flex;align-items:center;gap:9px;padding:7px 10px;border-radius:8px;background:rgba(10,10,13,.68);border:1px solid rgba(110,198,255,.24)}.cq-step-card.target{background:rgba(255,193,7,.08);border-color:rgba(255,193,7,.48)}',
        '.cq-step-num{width:20px;height:20px;border-radius:50%;flex:none;display:flex;align-items:center;justify-content:center;font-size:11px;font-weight:700;background:rgba(110,198,255,.16);color:#6ec6ff}.cq-step-card.target .cq-step-num{background:#FFC107;color:#211602}',
        '.cq-step-main{flex:1;min-width:0;display:flex;flex-direction:column;gap:2px}.cq-step-top{display:flex;align-items:center;gap:6px}',
        '.cq-step-name{font-size:13px;font-weight:600;color:#f2ede0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}.cq-step-detail{font-size:11px;color:#9f9ca6;font-variant-numeric:tabular-nums}.cq-step-detail b{color:#d6d3cb;font-weight:600}',
        '.cq-step-qty{flex:none;font-size:14px;font-weight:700;color:#6ec6ff;font-variant-numeric:tabular-nums;padding-left:4px}.cq-step-card.target .cq-step-qty{color:#FFC107}',
        '.cq-base-grid{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:6px}',
        '.cq-base-card{display:flex;align-items:center;justify-content:space-between;gap:6px;padding:6px 9px;border-radius:7px;background:rgba(10,10,13,.68);border:1px solid rgba(255,255,255,.08);font-size:12px;font-variant-numeric:tabular-nums}',
        '.cq-base-card.lack{background:rgba(224,93,93,.14);border-color:rgba(224,93,93,.55)}.cq-base-left{min-width:0;display:flex;flex-direction:column;gap:2px}',
        '.cq-base-name{color:#f2ede0;font-weight:600;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}.cq-base-nums{font-size:11px;color:#9f9ca6}.cq-base-nums b{color:#d6d3cb}.cq-base-card.lack .cq-base-nums b.have-val{color:#ff9c9c}',
        '.cq-mf{display:flex;align-items:center;justify-content:space-between;gap:10px;padding:11px 16px;border-top:1px solid rgba(255,255,255,.09);background:rgba(12,12,15,.62)}',
        '.cq-mf-stat{font-size:11.5px;color:#9f9ca6}.cq-mf-stat b{color:#6ec6ff;font-weight:600}.cq-mf-acts{display:flex;gap:9px}',
        '.cq-bcancel{height:34px;padding:0 15px;border-radius:7px;font-size:13px;background:rgba(255,255,255,.06);border:1px solid rgba(255,255,255,.16);color:#d6d3cb;cursor:pointer;font-family:inherit}.cq-bcancel:hover{color:#fff;border-color:rgba(255,255,255,.32)}',
        '.cq-bok{height:34px;padding:0 18px;border-radius:7px;font-size:13px;font-weight:700;background:linear-gradient(180deg,rgba(168,118,28,.95),rgba(110,76,16,.97));border:1px solid rgba(255,193,7,.68);color:#fff6d9;cursor:pointer;font-family:inherit}.cq-bok:hover:not(:disabled){border-color:#FFC107;box-shadow:0 0 12px rgba(255,193,7,.35)}',
        '.cq-mx:focus-visible,.cq-bcancel:focus-visible,.cq-bok:focus-visible,.cq-qmax:focus-visible{outline:2px solid #FFC107;outline-offset:2px}'
    ].join('');

    var st = {
        open: false, reqId: 0, key: '', qty: 1, qtyEmpty: false,
        iconSrc: '', fallbackName: '', preview: null,
        focusHeld: false, lastDoc: null, lastWin: null, opener: null
    };

    function setSearchFocus(on) {
        if (st.focusHeld === !!on) return;
        st.focusHeld = !!on;
        CQ.postProto('SEARCH_FOCUS', { focused: !!on });
    }

    function cleanupStale() {
        if (!st.open && !st.focusHeld && !st.lastDoc) return;
        st.open = false; st.preview = null; st.opener = null;
        setSearchFocus(false);
        st.lastDoc = null; st.lastWin = null;
    }

    function attachPicker(doc, win) {
        if (st.lastDoc && st.lastDoc !== doc) cleanupStale();
        st.lastDoc = doc; st.lastWin = win;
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
                (win.requestAnimationFrame || setTimeout)(function () { rafPending = false; injectRowButtons(doc, win); }, 0);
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
        btn.innerHTML = SVG.row;
        btn.addEventListener('click', function (e) {
            e.stopPropagation(); e.preventDefault();
            var tip = doc.getElementById('recipe-tooltip');
            if (tip) tip.style.display = 'none';
            openModal(doc, win, key, titleName, iconSrc, btn);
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
            if (anchor) row.insertBefore(btn, anchor); else row.appendChild(btn);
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
            if (stBadge) head.insertBefore(gBtn, stBadge); else head.appendChild(gBtn);
        }
    }

    function ensureModal(doc, win) {
        if (doc.getElementById('cq-modal-mask')) return;
        var mask = doc.createElement('div');
        mask.className = 'cq-modal-mask';
        mask.id = 'cq-modal-mask';
        mask.setAttribute('role', 'dialog');
        mask.setAttribute('aria-modal', 'true');
        mask.setAttribute('aria-labelledby', 'cq-mtitle');
        mask.innerHTML =
            '<div class="cq-modal">' +
            '<div class="cq-mh"><div class="cq-mico" id="cq-mico" aria-hidden="true"></div>' +
            '<div class="cq-mh-txt"><div class="cq-mtitle" id="cq-mtitle"></div><div class="cq-msub" id="cq-msub"></div></div>' +
            '<button type="button" class="cq-mx" id="cq-mx" aria-label="关闭">×</button></div>' +
            '<div class="cq-mb">' +
            '<div class="cq-qbar"><span class="cq-qlbl">制作数量</span>' +
            '<div class="cq-qstep"><button type="button" id="cq-qminus" aria-label="减少数量">−</button>' +
            '<input type="text" id="cq-qinput" inputmode="numeric" value="1" aria-label="制作数量">' +
            '<button type="button" id="cq-qplus" aria-label="增加数量">+</button></div>' +
            '<button type="button" class="cq-qmax" id="cq-qmax">最大 -</button></div>' +
            '<div class="cq-meta-row" id="cq-meta-row"></div>' +
            '<div id="cq-malerts"></div>' +
            '<div class="cq-sec" id="cq-direct-sec"><div class="cq-sec-h"><span id="cq-direct-title">本配方所需材料</span><span class="sub-hint">按当前制作数量计算</span></div><div class="cq-mat-table" id="cq-direct-table"></div></div>' +
            '<div class="cq-sec" id="cq-sub-sec"><div class="cq-sec-h"><span id="cq-sub-title">需配发子任务与执行顺序</span><span class="sub-hint" id="cq-sub-hint"></span></div><div id="cq-sub-body"></div></div>' +
            '<div class="cq-sec" id="cq-base-sec"><div class="cq-sec-h"><span>全部基础材料核对（含子任务消耗）</span><span class="sub-hint" id="cq-base-hint"></span></div><div class="cq-base-grid" id="cq-base-grid"></div></div>' +
            '</div>' +
            '<div class="cq-mf"><div class="cq-mf-stat" id="cq-mf-stat"></div>' +
            '<div class="cq-mf-acts"><button type="button" class="cq-bcancel" id="cq-mcancel">取消</button>' +
            '<button type="button" class="cq-bok" id="cq-mok" disabled>确认入队</button></div></div></div>';
        doc.body.appendChild(mask);

        var qtyCap = function () {
            var pv = st.preview;
            return (pv && pv.ok && pv.maxQty > 0) ? Math.min(99, pv.maxQty) : 1;
        };
        var clampQty = function (v) { var n = parseInt(v, 10), cap = qtyCap(); if (!n || n < 1) return 1; return n > cap ? cap : n; };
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
            st.qtyEmpty = false; st.qty = clampQty(st.preview.maxQty); inp.value = st.qty; renderModal(doc);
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

    function openModal(doc, win, key, name, iconSrc, opener) {
        st.open = true; st.reqId++; st.key = key; st.qty = 1; st.qtyEmpty = false;
        st.iconSrc = iconSrc || ''; st.fallbackName = name || '配方'; st.preview = null; st.opener = opener || null;
        setSearchFocus(true);

        var mask = doc.getElementById('cq-modal-mask');
        if (!mask) return;
        mask.classList.add('open');
        var inp = doc.getElementById('cq-qinput');
        if (inp) inp.value = '1';
        renderModal(doc);
        CQ.sendCmd(win, { op: 'preview', reqId: st.reqId, key: key });
    }

    function closeModal(doc) {
        st.open = false; st.qtyEmpty = false;
        setSearchFocus(false);
        var mask = doc ? doc.getElementById('cq-modal-mask') : null;
        if (mask) mask.classList.remove('open');
        var op = st.opener; st.opener = null;
        try { if (op && op.isConnected && op.focus) op.focus(); } catch (e) { }
    }

    function submitModal(doc, win) {
        if (!st.open || st.qtyEmpty || !st.preview || !st.preview.ok) return;
        var okBtn = doc.getElementById('cq-mok');
        if (!okBtn || okBtn.disabled) return;
        var qty = st.qty, key = st.key, rid = st.reqId;
        closeModal(doc);
        CQ.sendCmd(win, { op: 'enqueueTree', reqId: rid, key: key, qty: qty });
    }

    function renderDirectRow(m, plan, esc) {
        var rowCls = '', badge = '', haveCls = m.short > 0 ? ' short' : '';
        if (m.short <= 0 && m.subCrafts > 0) {
            rowCls = plan.ok ? ' is-sub' : ' is-lack';
            badge = plan.ok
                ? '<span class="cq-mbadge sub">' + SVG.branch + '含子任务 · 补造 ' + (m.subCrafts * m.subYield) + '</span>'
                : '<span class="cq-mbadge err">' + SVG.alert + '含子任务缺料</span>';
        } else if (m.short <= 0) {
            badge = '<span class="cq-mbadge ok">' + SVG.check + '已齐</span>';
        } else if (m.hasSub && !m.subUnlocked) {
            rowCls = ' is-lack';
            badge = '<span class="cq-mbadge err">' + SVG.lock + '缺 ' + m.short + ' · 未解锁</span>';
        } else if (m.hasSub && m.subCrafts > 0 && plan.ok) {
            rowCls = ' is-sub';
            badge = '<span class="cq-mbadge sub">' + SVG.branch + '缺 ' + m.short + ' · 派子任务</span>';
        } else if (m.hasSub && !plan.ok) {
            rowCls = ' is-lack';
            badge = '<span class="cq-mbadge err">' + SVG.alert + '缺 ' + m.short + ' · 底料不足</span>';
        } else {
            rowCls = ' is-lack';
            badge = '<span class="cq-mbadge err">' + SVG.alert + '缺 ' + m.short + '</span>';
        }
        return '<div class="cq-mt-row' + rowCls + '">' +
            '<span class="cq-mt-name" title="' + esc(m.name) + '">' + esc(m.name) + '</span>' +
            '<span class="num cq-mt-need">' + m.need + '</span>' +
            '<span class="num cq-mt-have' + haveCls + '">' + m.have + '</span>' +
            '<span class="st-col">' + badge + '</span></div>';
    }

    function renderModal(doc) {
        var esc = CQ.esc;
        var ico = doc.getElementById('cq-mico'), title = doc.getElementById('cq-mtitle'), sub = doc.getElementById('cq-msub');
        var minusBtn = doc.getElementById('cq-qminus'), plusBtn = doc.getElementById('cq-qplus'), inp = doc.getElementById('cq-qinput');
        var maxBtn = doc.getElementById('cq-qmax'), metaRow = doc.getElementById('cq-meta-row'), alerts = doc.getElementById('cq-malerts');
        var dirSec = doc.getElementById('cq-direct-sec'), subSec = doc.getElementById('cq-sub-sec'), baseSec = doc.getElementById('cq-base-sec');
        var okBtn = doc.getElementById('cq-mok'), mfStat = doc.getElementById('cq-mf-stat');
        if (!title) return;

        ico.innerHTML = st.iconSrc ? '<img src="' + esc(st.iconSrc) + '">' : SVG.box;
        var pv = st.preview;
        if (!pv) {
            title.textContent = st.fallbackName; sub.textContent = '正在读取库存与子配方…';
            minusBtn.disabled = true; plusBtn.disabled = true; inp.disabled = true;
            maxBtn.textContent = '最大 -'; maxBtn.disabled = true;
            metaRow.innerHTML = ''; alerts.innerHTML = '';
            dirSec.style.display = 'none'; subSec.style.display = 'none'; baseSec.style.display = 'none';
            mfStat.textContent = '读取中…'; okBtn.disabled = true; okBtn.textContent = '确认入队';
            return;
        }
        if (!pv.ok) {
            title.textContent = st.fallbackName; sub.textContent = '';
            minusBtn.disabled = true; plusBtn.disabled = true; inp.disabled = true;
            maxBtn.textContent = '最大 0'; maxBtn.disabled = true; metaRow.innerHTML = '';
            alerts.innerHTML = '<div class="cq-alert err">' + SVG.alert + '<div>' + esc(pv.error || '配方不可用') + '</div></div>';
            dirSec.style.display = 'none'; subSec.style.display = 'none'; baseSec.style.display = 'none';
            mfStat.textContent = '配方暂不可用'; okBtn.disabled = true; okBtn.textContent = '无法入队';
            return;
        }

        var cap = pv.maxQty > 0 ? Math.min(99, pv.maxQty) : 0;
        if (cap <= 0) {
            st.qty = 1; st.qtyEmpty = false; inp.value = '1';
            minusBtn.disabled = true; plusBtn.disabled = true; inp.disabled = true;
        } else {
            inp.disabled = false;
            if (!st.qtyEmpty) {
                if (st.qty > cap) { st.qty = cap; inp.value = String(cap); }
                else if (st.qty < 1) { st.qty = 1; inp.value = '1'; }
            }
            minusBtn.disabled = st.qty <= 1;
            plusBtn.disabled = st.qty >= cap;
        }

        var recName = pv.name || st.fallbackName;
        title.textContent = recName;
        sub.textContent = (pv.yield > 1 ? '每次产出 ×' + pv.yield + ' · ' : '') + (pv.isFurn ? '家具成品将拆到玄关' : '成品自动入工作台抽屉');
        maxBtn.textContent = '最大 ' + pv.maxQty;
        maxBtn.disabled = pv.maxQty <= 0;

        var plan = CQ.planLocal(pv, st.qty);
        var drawerFree = pv.drawerFree || 0;
        var drawerRisk = plan.ok && plan.peakCells > drawerFree;
        metaRow.innerHTML =
            '<span>' + (pv.maxQty > 0 ? ('当前最多可做 <b>' + pv.maxQty + '</b> 份') : '当前条件下无法制作') + '</span>' +
            '<span class="' + (drawerRisk ? 'drawer-warn' : '') + '">抽屉余 ' + drawerFree + ' 格 · 预计占 ' + plan.peakCells + ' 格</span>';

        var alertHtml = [];
        if (plan.hasDye) {
            alertHtml.push('<div class="cq-alert err">' + SVG.alert + '<div>含染料变体的配方暂不支持制作队列。</div></div>');
        } else if (plan.locked.length) {
            alertHtml.push('<div class="cq-alert err">' + SVG.lock + '<div>' +
                plan.locked.map(function (n) { return '「<b>' + esc(n) + '</b>」配方未解锁'; }).join('、') +
                '，库存不足时无法自动配发子任务补造。</div></div>');
        }
        if (drawerRisk) {
            alertHtml.push('<div class="cq-alert warn">' + SVG.alert + '<div><b>工作台抽屉空位可能不足</b>（当前剩 <b>' + drawerFree + '</b> 格，预计中间产物最多占 <b>' + plan.peakCells + '</b> 格）。满格时成品会落地，建议先清理抽屉。</div></div>');
        }
        alerts.innerHTML = alertHtml.join('');

        // 分区 1：本配方所需材料（需要 / 现有 / 缺口与处理）
        var showDir = !plan.hasDye && plan.directMats.length > 0;
        dirSec.style.display = showDir ? '' : 'none';
        if (showDir) {
            doc.getElementById('cq-direct-title').textContent = '制作 ' + recName + ' ×' + st.qty + ' 所需材料';
            var rows = '<div class="cq-mt-head"><span>材料名称</span><span class="num">需要</span><span class="num">现有</span><span class="st-col">缺口 / 处理</span></div>';
            for (var dm = 0; dm < plan.directMats.length; dm++) rows += renderDirectRow(plan.directMats[dm], plan, esc);
            doc.getElementById('cq-direct-table').innerHTML = rows;
        }

        // 分区 2：需配发子任务与执行顺序
        var blockedHard = plan.hasDye || plan.locked.length > 0;
        subSec.style.display = blockedHard ? 'none' : '';
        if (!blockedHard) {
            var subBody = doc.getElementById('cq-sub-body'), subHint = doc.getElementById('cq-sub-hint');
            if (plan.subCount === 0) {
                doc.getElementById('cq-sub-title').textContent = '队列配发计划';
                subHint.textContent = '共 1 项';
                subBody.innerHTML = plan.ok
                    ? '<div class="cq-direct-ok">' + SVG.check + '<span>所有材料已有现货，<b>无需配发子任务</b>，将直接加入 1 项制作任务。</span></div>'
                    : '<div class="cq-alert err">' + SVG.alert + '<div>基础材料不足，请先补充上方标红的缺口材料。</div></div>';
            } else {
                doc.getElementById('cq-sub-title').textContent = '需配发子任务与执行顺序';
                subHint.textContent = plan.subCount + ' 项子任务 + 1 项成品';
                subBody.innerHTML = '<div class="cq-sub-list">' + plan.steps.map(function (s, idx) {
                    var badge = s.isTarget
                        ? '<span class="cq-mbadge goal">目标成品</span>'
                        : '<span class="cq-mbadge sub">' + SVG.branch + '子任务</span>';
                    var detail = s.isTarget
                        ? '前置子任务完成后自动制作'
                        : ('共需 <b>' + s.totalNeed + '</b> · 现有 <b>' + s.usedStock + '</b> · 补造 <b>' + (s.crafts * s.yield) + '</b>');
                    return '<div class="cq-step-card' + (s.isTarget ? ' target' : '') + '">' +
                        '<span class="cq-step-num">' + (idx + 1) + '</span>' +
                        '<div class="cq-step-main"><div class="cq-step-top"><span class="cq-step-name">' + esc(s.name) + '</span>' + badge + '</div>' +
                        '<div class="cq-step-detail">' + detail + '</div></div>' +
                        '<span class="cq-step-qty">×' + s.crafts + '</span></div>';
                }).join('') + '</div>';
            }
        }

        // 分区 3：全部基础材料核对（仅存在子任务时展示，避免与上表重复）
        var baseKeys = Object.keys(plan.baseNeed);
        var showBase = !blockedHard && plan.subCount > 0 && baseKeys.length > 0;
        baseSec.style.display = showBase ? '' : 'none';
        if (showBase) {
            var names = pv.itemNames || {}, fs = pv.freeStock || {};
            var lackCount = Object.keys(plan.missingBase).length;
            doc.getElementById('cq-base-hint').textContent = lackCount > 0 ? ('有 ' + lackCount + ' 项底料不足') : '底料全部充足';
            doc.getElementById('cq-base-grid').innerHTML = baseKeys.map(function (cid) {
                var need = plan.baseNeed[cid], have = fs[cid] || 0, miss = plan.missingBase[cid] || 0;
                var stBadge = miss > 0
                    ? '<span class="cq-mbadge err">缺 ' + miss + '</span>'
                    : '<span class="cq-mbadge ok">' + SVG.check + '已齐</span>';
                return '<div class="cq-base-card' + (miss > 0 ? ' lack' : '') + '">' +
                    '<div class="cq-base-left"><span class="cq-base-name">' + esc(names[cid] || ('#' + cid)) + '</span>' +
                    '<span class="cq-base-nums">需 <b>' + need + '</b> · 有 <b class="have-val">' + have + '</b></span></div>' +
                    stBadge + '</div>';
            }).join('');
        }

        var canSubmit = plan.ok && !st.qtyEmpty;
        okBtn.disabled = !canSubmit;
        okBtn.textContent = canSubmit ? ('确认入队（' + plan.steps.length + ' 项）') : (st.qtyEmpty ? '请输入数量' : '无法入队');
        mfStat.innerHTML = st.qtyEmpty
            ? '请输入制作数量'
            : (plan.ok ? (plan.subCount > 0 ? ('含 <b>' + plan.subCount + '</b> 项子任务按序自动补造') : '无需子任务，直接排入队列') : '请先满足上方条件');
    }

    CQ.onPreview = function (data) {
        if (!st.open || !data || data.reqId !== st.reqId) return;
        st.preview = data;
        if (st.lastDoc) {
            renderModal(st.lastDoc);
            if (data.ok && data.maxQty > 0) {
                var inp = st.lastDoc.getElementById('cq-qinput');
                if (inp && !inp.disabled) { inp.focus(); inp.select(); }
            }
        }
    };

    CQ.mountHooks.push(attachPicker);
    CQ.unmountHooks.push(cleanupStale);
    var cur = CQ.findToolTable();
    if (cur) attachPicker(cur.doc, cur.win);
})();
