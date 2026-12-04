/* PantryGo — operator dashboard (from Operator Dashboard v6).
   Today's orders for one pantry in New / In Progress / Completed(+Cancelled) columns; status dropdown
   offers only valid next steps. New: SignalR push for instant updates, with the original 30 s polling
   kept as a fallback. */
(function () {
    'use strict';
    var $ = function (id) { return document.getElementById(id); };
    var cols = $('columns');
    var pantryId = parseInt(cols.getAttribute('data-pantry'), 10);
    var refreshSecs = parseInt(cols.getAttribute('data-refresh'), 10) || 30;
    var countdown = refreshSecs;
    var known = null;           // ids seen on the previous load, to highlight new arrivals
    var loading = false;
    var pending = false;

    function esc(s) {
        if (s === null || s === undefined || s === '') return '—';
        return String(s).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');
    }

    function toast(msg, kind) {
        var t = $('toast');
        t.textContent = msg;
        t.style.background = kind === 'error' ? '#c0392b' : '#335940';
        t.classList.add('show');
        clearTimeout(toast._t);
        toast._t = setTimeout(function () { t.classList.remove('show'); }, 3000);
    }

    function token() { return document.querySelector('#af input[name="__RequestVerificationToken"]').value; }

    function card(o, isNew) {
        var final = o.next.length === 0;
        var options = '<option value="' + o.status + '" selected>' + esc(o.statusLabel) + '</option>'
            + o.next.map(function (n) { return '<option value="' + n.value + '">' + esc(n.label) + '</option>'; }).join('');
        var finalText = o.status === 4 ? (o.cancelledByCustomer ? '❌ Cancelled by customer' : '❌ Cancelled') : '✅ Order Completed';
        var items = o.items.length === 0 ? '<div class="loading-items">No items found</div>' : o.items.map(function (i) {
            return '<div class="order-item"><div class="item-row"><span class="item-name">' + esc(i.name) + '</span><span class="item-qty">x' + i.quantity + '</span></div>'
                + (i.modifiers.length ? '<div class="item-mods">' + i.modifiers.map(function (m) { return '<span class="mod-tag">' + esc(m) + '</span>'; }).join('') + '</div>' : '')
                + '</div>';
        }).join('');
        // Markup follows the Power Pages Operator Dashboard card (card-top / location grid / items / status section).
        return '<article class="order-card' + (isNew ? ' flash' : '') + '" data-id="' + o.id + '">'
            + '<div class="card-top"><div><div class="order-id">Order #' + o.id + '</div><div class="order-time">' + esc(o.orderTime) + '</div></div>'
            + '<span class="status-badge badge-' + o.status + '">' + esc(o.statusLabel) + '</span></div>'
            + '<div class="card-body"><div class="loc-section"><div class="section-title">📍 Location</div><div class="loc-grid">'
            + loc('Building', o.building) + loc('Floor', o.floor) + loc('Room', o.room)
            + loc('Seat', o.seat) + loc('Location Type', o.locationType) + loc('Pantry', o.pantry)
            + '</div></div><div class="items-section"><div class="section-title">🛒 Order Items</div>' + items + '</div></div>'
            + '<div class="status-section">'
            + (final
                ? '<div class="status-label">Update Order Status</div>'
                  + '<select class="status-select" disabled aria-label="Order status"><option>' + esc(o.statusLabel) + '</option></select>'
                  + '<button class="update-btn update-btn-final" type="button" disabled>' + finalText + '</button>'
                : '<label class="status-label" for="sel-' + o.id + '">Update Order Status</label>'
                  + '<select class="status-select" id="sel-' + o.id + '" data-current="' + o.status + '">' + options + '</select>'
                  + '<button class="update-btn" type="button" data-id="' + o.id + '">Update Status</button>')
            + '</div></article>';
    }

    function loc(label, value) {
        return '<div class="loc-item"><div class="loc-label">' + label + '</div><div class="loc-value" title="' + esc(value) + '">' + esc(value) + '</div></div>';
    }

    function render(orders) {
        var seen = {};
        var groups = { 1: [], 2: [], 3: [] };
        orders.forEach(function (o) {
            seen[o.id] = true;
            var isNew = known !== null && !known[o.id];
            (groups[o.status === 4 ? 3 : o.status] || groups[3]).push(card(o, isNew));
        });
        var empty = { 1: 'No new orders', 2: 'No orders in progress', 3: 'No completed orders' };
        [1, 2, 3].forEach(function (s) {
            $('col-' + s).innerHTML = groups[s].length ? groups[s].join('') : '<div class="empty-col">' + empty[s] + '</div>';
            $('count-' + s).textContent = groups[s].length;
        });
        var arrived = known !== null && orders.some(function (o) { return !known[o.id]; });
        known = seen;
        if (arrived) chime();
    }

    function chime() {
        try {
            var C = window.AudioContext || window.webkitAudioContext;
            if (!C) return;
            var ctx = chime.ctx || (chime.ctx = new C());
            var osc = ctx.createOscillator(), gain = ctx.createGain();
            osc.frequency.value = 880; gain.gain.value = 0.08;
            osc.connect(gain); gain.connect(ctx.destination);
            osc.start(); osc.stop(ctx.currentTime + 0.25);
        } catch (e) { /* audio not permitted until the first tap */ }
    }

    function load() {
        if (loading) { pending = true; return; }
        loading = true;
        countdown = refreshSecs;
        fetch('/api/dashboard/orders?pantryId=' + pantryId, { credentials: 'same-origin', headers: { Accept: 'application/json' } })
            .then(function (r) {
                if (r.status === 401 || r.status === 403) { window.location.href = '/Account/Login?returnUrl=' + encodeURIComponent(location.pathname + location.search); throw new Error('signed out'); }
                if (!r.ok) throw new Error('HTTP ' + r.status);
                return r.json();
            })
            .then(function (d) { render(d.orders); })
            .catch(function (e) { if (e.message !== 'signed out') toast('Failed to load orders', 'error'); })
            .finally(function () {
                loading = false;
                if (pending) { pending = false; load(); }
            });
    }

    cols.addEventListener('click', function (e) {
        var btn = e.target.closest('.update-btn');
        if (!btn || btn.disabled) return;
        var id = btn.getAttribute('data-id');
        var sel = $('sel-' + id);
        var current = parseInt(sel.getAttribute('data-current'), 10);
        var next = parseInt(sel.value, 10);
        if (next === current) { toast('Choose a new status first.', 'error'); return; }
        btn.disabled = true;
        btn.textContent = 'Updating…';
        fetch('/api/dashboard/orders/' + id + '/status', {
            method: 'POST',
            credentials: 'same-origin',
            headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': token() },
            body: JSON.stringify({ expected: current, status: next })
        })
            .then(function (r) { return r.json().catch(function () { return {}; }).then(function (b) { return { ok: r.ok, body: b }; }); })
            .then(function (res) {
                if (res.ok) toast('✅ ' + (res.body.message || 'Status updated'));
                else toast('Update failed: ' + (res.body.error || 'error'), 'error');
                load();
            })
            .catch(function () { toast('Update failed', 'error'); btn.disabled = false; btn.textContent = 'Update Status'; });
    });

    /* Fullscreen (auto on first tap, as in the source) */
    function toggleFullscreen() {
        var d = document, el = d.documentElement;
        if (!d.fullscreenElement && !d.webkitFullscreenElement) {
            (el.requestFullscreen ? el.requestFullscreen() : el.webkitRequestFullscreen && el.webkitRequestFullscreen());
        } else {
            (d.exitFullscreen ? d.exitFullscreen() : d.webkitExitFullscreen && d.webkitExitFullscreen());
        }
    }
    function fsText() {
        $('fullscreen-btn').textContent = (document.fullscreenElement || document.webkitFullscreenElement) ? '🗗 Exit Fullscreen' : '⛶ Fullscreen';
    }
    $('fullscreen-btn').addEventListener('click', function (e) { e.stopPropagation(); toggleFullscreen(); });
    document.addEventListener('fullscreenchange', fsText);
    document.addEventListener('webkitfullscreenchange', fsText);
    document.body.addEventListener('click', function () {
        if (!document.fullscreenElement && !document.webkitFullscreenElement) {
            try { toggleFullscreen(); } catch (e) { /* ignore */ }
        }
    }, { once: true });
    $('refresh-btn').addEventListener('click', function (e) { e.stopPropagation(); load(); });

    /* Polling fallback with visible countdown */
    setInterval(function () {
        countdown -= 1;
        $('countdown').textContent = 'Auto-refresh: ' + Math.max(countdown, 0) + 's';
        if (countdown <= 0) load();
    }, 1000);

    /* Real-time push */
    if (window.signalR) {
        var live = $('live');
        var conn = new signalR.HubConnectionBuilder()
            .withUrl('/hubs/orders')
            .withAutomaticReconnect([0, 2000, 5000, 10000, 30000])
            .build();
        conn.on('orderChanged', function () { load(); });
        var setLive = function (on, text) { live.classList.toggle('on', on); live.textContent = text; };
        var join = function () { return conn.invoke('JoinPantry', pantryId); };
        conn.onreconnecting(function () { setLive(false, 'Reconnecting…'); });
        conn.onreconnected(function () { join().then(function () { setLive(true, 'Live'); load(); }); });
        conn.onclose(function () { setLive(false, 'Polling'); setTimeout(start, 15000); });
        var start = function () {
            conn.start().then(join).then(function () { setLive(true, 'Live'); })
                .catch(function () { setLive(false, 'Polling'); setTimeout(start, 15000); });
        };
        start();
    }

    load();
})();
