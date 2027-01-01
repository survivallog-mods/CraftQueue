// CraftQueue 队列面板核心（注入 Root 主文档，跨 iframe#ToolTable 挂 DOM）。
// 零轮询事件直推主通道：Root 原生 window.vuplex.postMessage('3\x1EToolTable\x1ECQ_CMD\x1E...')；原 drain 仅作降级兜底。
// 真实进度条：由 C# 下发的 ToolTableData 真实 makingElapsed / makingDuration 驱动 CSS 线性动画。
(function () {
    'use strict';
    if (window.__CQ__) return;

    var CSS = [
        '.cq-head-btn{position:absolute;right:14px;top:16px;z-index:5;display:inline-flex;align-items:center;gap:6px;height:26px;padding:0 11px;background:linear-gradient(180deg,rgba(58,58,60,.9),rgba(38,38,40,.92));border:1px solid rgba(255,193,7,.42);border-radius:13px;color:#FFC107;font-size:12px;font-weight:600;cursor:pointer;font-family:inherit}',
        '.cq-head-btn:hover{background:rgba(255,193,7,.12);border-color:#FFC107;box-shadow:0 0 10px rgba(255,193,7,.28)}',
        '.cq-badge{min-width:16px;height:16px;border-radius:8px;padding:0 4px;background:#FFC107;color:#241a02;font-size:11px;font-weight:700;display:inline-flex;align-items:center;justify-content:center}',
        '.cq-badge.zero{background:rgba(255,193,7,.15);color:#FFC107}',
        '.cq-panel{position:fixed;right:14px;top:50%;transform:translateY(-50%);width:302px;max-height:78vh;z-index:60;background:linear-gradient(168deg,rgba(34,34,36,.97),rgba(20,20,22,.98));border:1px solid rgba(255,193,7,.36);border-radius:14px;box-shadow:0 16px 50px rgba(0,0,0,.65);display:none;flex-direction:column;overflow:hidden;font-family:"Microsoft YaHei",sans-serif}',
        '.cq-panel.open{display:flex}',
        '.cq-ph{display:flex;align-items:center;gap:8px;padding:12px 14px 10px;border-bottom:1px solid rgba(255,255,255,.1);color:#eee;font-size:15px;font-weight:700;letter-spacing:1px}',
        '.cq-x{margin-left:auto;background:none;border:none;color:#999;font-size:18px;cursor:pointer;line-height:1;padding:2px 6px;border-radius:5px}',
        '.cq-x:hover{color:#fff;background:rgba(255,255,255,.08)}',
        '.cq-st{padding:8px 14px;border-bottom:1px solid rgba(255,255,255,.08);font-size:11px;color:#999}',
        '.cq-st .r{display:flex;justify-content:space-between;margin-bottom:4px}.cq-st .v{color:#eee}',
        '.cq-st .bar{height:5px;border-radius:3px;background:rgba(0,0,0,.5);overflow:hidden}.cq-st .bar i{display:block;height:100%;background:linear-gradient(90deg,#4d8f4d,#6fbf73)}',
        '.cq-pause{display:none;align-items:center;gap:8px;margin:8px 14px 0;padding:7px 10px;border:1px solid rgba(224,93,93,.45);background:rgba(224,93,93,.1);border-radius:8px;font-size:12px;color:#f0a0a0}',
        '.cq-pause.show{display:flex}',
        '.cq-list{flex:1;overflow-y:auto;padding:8px 10px 12px;display:flex;flex-direction:column;gap:7px}',
        '.cq-empty{color:#999;font-size:12px;text-align:center;padding:28px 8px;line-height:1.8}',
        '.cq-batch-box{border:1px solid rgba(255,193,7,.24);background:rgba(255,193,7,.03);border-radius:10px;padding:6px;display:flex;flex-direction:column;gap:6px}',
        '.cq-batch-head{display:flex;align-items:center;gap:6px;padding:2px 4px 5px;border-bottom:1px dashed rgba(255,255,255,.09);font-size:11.5px;color:#e8cfa0}',
        '.cq-batch-title{flex:1;min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;font-weight:600}',
        '.cq-batch-cancel{flex:none;background:rgba(224,93,93,.1);border:1px solid rgba(224,93,93,.42);color:#f3a6a6;font-size:11px;padding:2px 7px;border-radius:5px;cursor:pointer;font-family:inherit}',
        '.cq-batch-cancel:hover{background:rgba(224,93,93,.22);color:#fff;border-color:#e05d5d}',
        '.cq-task{background:linear-gradient(180deg,#131316,#1d1d20);border:1px solid rgba(255,255,255,.13);border-radius:9px;padding:8px 10px 8px 12px}',
        '.cq-task.enter{animation:cqIn .22s ease-out}@keyframes cqIn{from{opacity:0;transform:translateY(-5px)}to{opacity:1;transform:none}}',
        '.cq-task.making{border-color:rgba(255,193,7,.45)}',
        '.cq-task.blocked{border-color:rgba(224,93,93,.55);background:rgba(224,93,93,.06)}',
        '.cq-task.waiting-dep{border-color:rgba(242,183,73,.34)}',
        '.cq-top{display:flex;align-items:center;gap:8px}.cq-name{font-size:13px;font-weight:600;color:#eee}.cq-cnt{font-size:11px;color:#999;font-variant-numeric:tabular-nums}',
        '.cq-cancel{margin-left:auto;background:none;border:none;color:#999;cursor:pointer;font-size:15px;line-height:1;padding:2px 5px;border-radius:4px}',
        '.cq-cancel:hover{color:#e05d5d;background:rgba(224,93,93,.12)}',
        '.cq-stt{display:flex;align-items:center;gap:6px;margin-top:5px;font-size:11px;color:#999}',
        '.cq-dot{width:7px;height:7px;border-radius:50%;background:#999}.cq-task.making .cq-dot{background:#FFC107;box-shadow:0 0 6px #FFC107;animation:cqPulse 1s infinite}.cq-task.blocked .cq-dot{background:#e05d5d}.cq-task.waiting-dep .cq-dot{background:#f2b749}@keyframes cqPulse{50%{opacity:.35}}',
        '.cq-task.making .cq-stt .s{color:#FFC107}.cq-task.blocked .cq-stt .s{color:#f0a0a0}.cq-task.waiting-dep .cq-stt .s{color:#f6d38b}',
        '.cq-bar{height:4px;border-radius:2px;background:rgba(0,0,0,.52);margin-top:6px;overflow:hidden;display:none}.cq-task.making .cq-bar{display:block}',
        '.cq-bar i{display:block;height:100%;width:0%;background:linear-gradient(90deg,#b8830a,#FFC107);border-radius:2px;will-change:width}',
        '.cq-subnote{font-size:10.5px;margin-top:3px;color:#9d9da8}',
        '.cq-note{font-size:11px;margin-top:4px;color:#b7a6ff;display:none}.cq-note.on{display:block}.cq-task.blocked .cq-note.blk.has{display:block;color:#f0a0a0}',
        '.cq-drawer{padding:9px 14px 12px;border-top:1px solid rgba(255,255,255,.08);font-size:11px;color:#999}',
        '.cq-drawer .r{display:flex;justify-content:space-between;margin-bottom:4px}.cq-drawer .v{color:#eee}',
        '.cq-drawer .bar{height:5px;border-radius:3px;background:rgba(0,0,0,.5);overflow:hidden}.cq-drawer .bar i{display:block;height:100%;background:linear-gradient(90deg,#b8830a,#FFC107);transition:width .3s}'
    ].join('');

    var lastUiState = 0;
    function postBridge(msg) {
        if (!window.__CQ_MSG_BRIDGE__) return false;
        try {
            if (window.vuplex && window.vuplex.postMessage) {
                window.vuplex.postMessage('__CQ__:' + msg);
                return true;
            }
        } catch (e) { }
        return false;
    }
    function reportUi(force) {
        var st = findToolTable() ? 2 : 1;
        if (!force && st === lastUiState) return;
        if (postBridge('ui:' + st)) lastUiState = st;
    }

    var CQ = {
        data: null,
        dataAt: 0,
        structSig: '',
        progKey: '',
        seen: {},
        cmds: [],
        mountHooks: [],
        unmountHooks: [],
        onPreview: null,

        ui: function () { return findToolTable() ? 2 : 1; },
        _notifyReady: function () {
            postBridge('ready');
            reportUi(true);
        },
        drain: function () {
            if (!CQ.cmds.length) return '';
            var out = JSON.stringify(CQ.cmds);
            CQ.cmds.length = 0;
            return out;
        },
        postProto: function (msgType, obj) {
            try {
                if (window.vuplex && window.vuplex.postMessage) {
                    window.vuplex.postMessage('3\x1EToolTable\x1E' + msgType + '\x1E' + JSON.stringify(obj || {}));
                    return true;
                }
            } catch (e) { }
            return false;
        },
        sendCmd: function (win, obj) {
            void win;
            if (window.__CQ_MSG_BRIDGE__ && postBridge('cmd:' + JSON.stringify(obj))) return;
            if (window.__CQ_BRIDGE__ && CQ.postProto('CQ_CMD', obj)) return;
            CQ.cmds.push(obj);
        },
        findToolTable: findToolTable,
        esc: esc,
        setPreview: function (jsonStr) {
            if (!CQ.onPreview) return;
            try { CQ.onPreview(JSON.parse(jsonStr)); } catch (e) { }
        },
        setData: function (jsonStr) {
            try { CQ.data = JSON.parse(jsonStr); CQ.dataAt = Date.now(); } catch (e) { return; }
            var f = findToolTable();
            if (!f) return;
            mount(f.doc, f.win);
            render(f.doc, f.win);
        }
    };
    window.__CQ__ = CQ;

    function findToolTable() {
        try {
            var fs = document.querySelectorAll('iframe');
            for (var i = 0; i < fs.length; i++) {
                if ((fs[i].id || '') !== 'ToolTable') continue;
                if (fs[i].style && fs[i].style.display === 'none') continue;
                var cs = window.getComputedStyle ? window.getComputedStyle(fs[i]) : null;
                if (cs && (cs.display === 'none' || cs.visibility === 'hidden')) continue;
                var doc = fs[i].contentDocument, win = fs[i].contentWindow;
                if (doc && doc.getElementById('btn-craft')) return { doc: doc, win: win };
            }
        } catch (e) { }
        return null;
    }

    function mount(doc, win) {
        var h2 = doc.querySelector('.workbench-section > h2');
        if (!h2) return;
        if (!doc.getElementById('cq-style')) {
            var st = doc.createElement('style'); st.id = 'cq-style'; st.textContent = CSS; doc.head.appendChild(st);
        }
        var oldBtn = doc.getElementById('cq-enqueue');
        if (oldBtn && oldBtn.parentNode) oldBtn.parentNode.removeChild(oldBtn);

        var section = h2.parentNode;
        if (!doc.getElementById('cq-head-btn')) {
            var hb = doc.createElement('button');
            hb.className = 'cq-head-btn'; hb.id = 'cq-head-btn';
            hb.innerHTML = '队列 <span class="cq-badge zero" id="cq-badge">0</span>';
            hb.addEventListener('click', function () {
                var p = doc.getElementById('cq-panel');
                if (!p) return;
                var nowOpen = p.classList.toggle('open');
                if (nowOpen && CQ.data) {
                    // 面板从 display:none 展开时，按已流逝墙钟时间立刻重启动画防进度条卡满 100%
                    CQ.progKey = '';
                    var list = doc.getElementById('cq-list');
                    if (list) syncMakingProgress(list, CQ.data.tasks || [], CQ.data);
                }
            });
            section.appendChild(hb);
        }
        if (!doc.getElementById('cq-panel')) {
            var p = doc.createElement('div');
            p.className = 'cq-panel'; p.id = 'cq-panel';
            p.innerHTML = '<div class="cq-ph">制作队列 <span class="cq-badge zero" id="cq-pbadge">0</span>' +
                '<button class="cq-x" id="cq-x" title="收起（队列继续后台执行）">×</button></div>' +
                '<div class="cq-st" id="cq-st"><div class="r"><span>精力 · 制作消耗</span><span class="v" id="cq-stv">-</span></div><div class="bar"><i id="cq-stf"></i></div></div>' +
                '<div class="cq-pause" id="cq-pause">精力不足，队列已暂停——恢复后自动继续</div>' +
                '<div class="cq-list" id="cq-list"></div>' +
                '<div class="cq-drawer"><div class="r"><span>工作台抽屉</span><span class="v" id="cq-dv">-</span></div><div class="bar"><i id="cq-df"></i></div></div>';
            doc.body.appendChild(p);
            doc.getElementById('cq-x').addEventListener('click', function () { p.classList.remove('open'); });
        }
        for (var i = 0; i < CQ.mountHooks.length; i++) {
            try { CQ.mountHooks[i](doc, win); } catch (e) { }
        }
    }

    function statusTextOf(t) {
        return t.status === 'making' ? '制作中…'
            : t.status === 'blocked' ? '已挂起'
            : t.waitingDep ? '等待前置恢复'
            : t.status === 'done' ? '完成' : '排队中';
    }

    function blockTextOf(t) {
        if (!t.reason) return '';
        return t.reason + (t.reason.indexOf('制作台') >= 0 ? '' : (t.reason.indexOf('空格') >= 0 ? '——腾出空格后自动继续' : '——补料后自动继续'));
    }

    function render(doc, win) {
        var d = CQ.data; if (!d) return;
        var tasks = d.tasks || [];
        var n = tasks.length;
        var bd = doc.getElementById('cq-badge'), pb = doc.getElementById('cq-pbadge');
        if (!bd) return;
        bd.textContent = n; bd.className = 'cq-badge' + (n ? '' : ' zero');
        pb.textContent = n; pb.className = 'cq-badge' + (n ? '' : ' zero');
        doc.getElementById('cq-stv').textContent = d.stamina + ' / ' + d.staminaMax + '（还能做 ' + (d.canMake || 0) + ' 件）';
        doc.getElementById('cq-stf').style.width = (d.staminaMax > 0 ? Math.min(100, d.stamina / d.staminaMax * 100) : 0) + '%';
        doc.getElementById('cq-pause').classList.toggle('show', !!d.paused);
        doc.getElementById('cq-dv').textContent = d.drawerUsed + ' / ' + d.drawerCap + ' 格';
        doc.getElementById('cq-df').style.width = (d.drawerCap > 0 ? Math.min(100, d.drawerUsed / d.drawerCap * 100) : 0) + '%';

        var list = doc.getElementById('cq-list');
        if (!n) {
            if (CQ.structSig !== 'empty') {
                CQ.structSig = 'empty'; CQ.progKey = ''; CQ.seen = {};
                list.innerHTML = '<div class="cq-empty">队列为空<br>点击右侧配方名旁小图标加入队列，可随时关闭界面</div>';
            }
            return;
        }

        // 骨架签名只含 id 与 batchId：同队列结构下状态/件数变化一律原地增量更新，零 innerHTML 重建与闪屏
        var sSig = tasks.map(function (t) { return t.id + ':' + (t.batchId || 0); }).join('|');
        if (sSig !== CQ.structSig) {
            CQ.structSig = sSig;
            CQ.progKey = '';
            list.innerHTML = buildTaskListHtml(tasks);
            bindCancelActions(doc, win);
        } else {
            for (var i = 0; i < tasks.length; i++) {
                var t = tasks[i];
                var card = list.querySelector('.cq-task[data-id="' + t.id + '"]');
                if (!card) continue;
                card.className = 'cq-task' + (t.status === 'making' ? ' making' : t.status === 'blocked' ? ' blocked' : t.waitingDep ? ' waiting-dep' : '');
                var cntEl = card.querySelector('.cq-cnt');
                if (cntEl) cntEl.textContent = (t.total - t.left + (t.status === 'done' ? 0 : 1)) + ' / ' + t.total;
                var stEl = card.querySelector('.cq-stt .s');
                if (stEl) stEl.textContent = statusTextOf(t);
                var blkEl = card.querySelector('.cq-note.blk');
                if (blkEl) {
                    var bt = blockTextOf(t);
                    blkEl.textContent = bt;
                    blkEl.classList.toggle('has', !!bt);
                }
            }
        }
        syncMakingProgress(list, tasks, d);
    }

    function buildTaskListHtml(tasks) {
        var groups = [];
        for (var i = 0; i < tasks.length; i++) {
            var t = tasks[i];
            var last = groups.length ? groups[groups.length - 1] : null;
            if (t.batchId > 0 && last && last.batchId === t.batchId) last.items.push(t);
            else groups.push({ batchId: t.batchId || 0, forName: t.forName || t.name, items: [t] });
        }

        var out = [];
        for (var gi = 0; gi < groups.length; gi++) {
            var g = groups[gi];
            var cards = g.items.map(renderTaskCard).join('');
            if (g.batchId > 0 && g.items.length >= 2) {
                out.push('<div class="cq-batch-box">' +
                    '<div class="cq-batch-head">' +
                    '<span class="cq-batch-title">目标：' + esc(g.forName) + '（' + g.items.length + ' 项）</span>' +
                    '<button type="button" class="cq-batch-cancel" data-batch="' + g.batchId + '" title="取消整批任务">取消整批</button>' +
                    '</div>' + cards + '</div>');
            } else {
                out.push(cards);
            }
        }
        return out.join('');
    }

    function renderTaskCard(t) {
        var cls = t.status === 'making' ? ' making' : t.status === 'blocked' ? ' blocked' : t.waitingDep ? ' waiting-dep' : '';
        var enter = CQ.seen[t.id] ? '' : ' enter'; CQ.seen[t.id] = 1;
        var idx = t.total - t.left + (t.status === 'done' ? 0 : 1);
        var sub = t.sub && t.forName ? '<div class="cq-subnote">用于：' + esc(t.forName) + '</div>' : '';
        var note = t.furniture ? '<div class="cq-note on">家具成品将送玄关</div>' : '';
        var bt = blockTextOf(t);
        var blk = '<div class="cq-note blk' + (bt ? ' has' : '') + '">' + esc(bt) + '</div>';
        return '<div class="cq-task' + cls + enter + '" data-id="' + t.id + '">' +
            '<div class="cq-top"><span class="cq-name">' + esc(t.name) + '</span><span class="cq-cnt">' + idx + ' / ' + t.total + '</span>' +
            '<button type="button" class="cq-cancel" data-id="' + t.id + '" title="取消任务">×</button></div>' +
            '<div class="cq-stt"><span class="cq-dot"></span><span class="s">' + statusTextOf(t) + '</span></div>' +
            sub + '<div class="cq-bar"><i></i></div>' + note + blk + '</div>';
    }

    function syncMakingProgress(list, tasks, d) {
        var mk = null;
        for (var i = 0; i < tasks.length; i++) if (tasks[i].status === 'making') { mk = tasks[i]; break; }
        if (!mk) { CQ.progKey = ''; return; }
        var bar = list.querySelector('.cq-task[data-id="' + mk.id + '"] .cq-bar i');
        if (!bar) return;
        // 面板处于 display:none 时不启动 CSS transition，留待展开瞬间按实时流逝补偿启动
        var panel = list.closest ? list.closest('#cq-panel') : null;
        if (panel && !panel.classList.contains('open')) return;

        var dur = Number(d.makingDuration) || 0;
        var elap = Number(d.makingElapsed) || 0;
        var key = mk.id + ':' + mk.left + ':' + dur.toFixed(1) + ':' + (dur < 0 ? elap.toFixed(2) : '');
        if (key === CQ.progKey) return;
        CQ.progKey = key;

        if (dur < 0) {
            var pausePct = Math.max(0, Math.min(100, elap * 100));
            bar.style.transition = 'none';
            bar.style.width = pausePct.toFixed(1) + '%';
            return;
        }
        if (dur <= 0.01) {
            bar.style.transition = 'none';
            bar.style.width = '0%';
            return;
        }
        var drift = CQ.dataAt > 0 ? Math.max(0, (Date.now() - CQ.dataAt) / 1000) : 0;
        var elapNow = Math.min(dur, elap + drift);
        var pct = Math.max(0, Math.min(100, elapNow / dur * 100));
        var rem = Math.max(0.05, dur - elapNow);
        bar.style.transition = 'none';
        bar.style.width = pct.toFixed(1) + '%';
        void bar.offsetWidth;
        bar.style.transition = 'width ' + rem.toFixed(2) + 's linear';
        bar.style.width = '100%';
    }

    function bindCancelActions(doc, win) {
        var bs = doc.querySelectorAll('.cq-cancel');
        for (var i = 0; i < bs.length; i++) {
            bs[i].addEventListener('click', function (e) {
                var id = parseInt(e.currentTarget.getAttribute('data-id'), 10) || 0;
                if (id > 0) CQ.sendCmd(win, { op: 'cancel', id: id });
            });
        }
        var bbs = doc.querySelectorAll('.cq-batch-cancel');
        for (var j = 0; j < bbs.length; j++) {
            bbs[j].addEventListener('click', function (e) {
                var bid = parseInt(e.currentTarget.getAttribute('data-batch'), 10) || 0;
                if (bid > 0) CQ.sendCmd(win, { op: 'cancelBatch', batchId: bid });
            });
        }
    }

    function esc(s) { return String(s == null ? '' : s).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/"/g, '&quot;'); }

    function syncToolTable() {
        var f = findToolTable();
        reportUi(false);
        if (!f) {
            for (var i = 0; i < CQ.unmountHooks.length; i++) { try { CQ.unmountHooks[i](); } catch (e) { } }
            return;
        }
        if (!f.doc.getElementById('cq-head-btn')) {
            CQ.structSig = ''; CQ.progKey = '';
            mount(f.doc, f.win);
            if (CQ.data) render(f.doc, f.win);
        }
    }

    var _syncRaf = 0;
    function scheduleSync() {
        if (_syncRaf) return;
        _syncRaf = (window.requestAnimationFrame || function (fn) { return setTimeout(fn, 16); })(function () {
            _syncRaf = 0;
            hookToolTableLoad();
            syncToolTable();
        });
    }

    function hookToolTableLoad() {
        try {
            var el = document.getElementById('ToolTable');
            if (el && el.tagName === 'IFRAME' && !el.__cqLoadHooked) {
                el.__cqLoadHooked = true;
                el.addEventListener('load', function () {
                    scheduleSync();
                    setTimeout(scheduleSync, 80);
                });
            }
        } catch (e) { }
    }

    if (typeof MutationObserver === 'function' && document.body) {
        try {
            var obs = new MutationObserver(scheduleSync);
            obs.observe(document.body, { childList: true, subtree: true, attributes: true, attributeFilter: ['style', 'class'] });
        } catch (e) { }
    }
    window.addEventListener('vuplexready', function () {
        if (window.__CQ_MSG_BRIDGE__) CQ._notifyReady();
    });

    // 轻量 500ms 自愈：兜底处理 iframe 异步挂载与重开补挂
    hookToolTableLoad();
    setInterval(function () { hookToolTableLoad(); syncToolTable(); }, 500);
})();
