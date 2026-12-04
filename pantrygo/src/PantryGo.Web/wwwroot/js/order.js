/* PantryGo — customer ordering page.
   Behaviour reproduced from the Power Pages "Order Now Web Template v17":
   - modifier groups per item; Sweetener / Sweetener Level conditional rule
   - cart merges identical item+modifier lines; Remove decrements; Clear All
   - seat number (digits, 1-999) only when the room allocates seats
   The server re-validates everything on submit. */
(function () {
    'use strict';

    var menu = JSON.parse(document.getElementById('menu-data').textContent);
    var ctx = JSON.parse(document.getElementById('order-context').textContent);
    var storageKey = 'pantrygo-cart-' + ctx.roomId;
    var cart = loadCart();
    var activeCategory = null;
    var currentItem = null;

    var $ = function (id) { return document.getElementById(id); };

    function esc(s) {
        return String(s == null ? '' : s).replace(/&/g, '&amp;').replace(/</g, '&lt;')
            .replace(/>/g, '&gt;').replace(/"/g, '&quot;').replace(/'/g, '&#39;');
    }

    function toast(msg, kind) {
        var t = $('toast');
        t.textContent = msg;
        t.style.background = kind === 'error' ? '#c0392b' : '#335940';
        t.classList.add('show');
        clearTimeout(toast._t);
        toast._t = setTimeout(function () { t.classList.remove('show'); }, 3500);
    }

    /* ---------- Menu ---------- */
    function renderChips() {
        var cats = [];
        menu.forEach(function (i) {
            if (!cats.some(function (c) { return c.id === i.categoryId; })) cats.push({ id: i.categoryId, name: i.categoryName });
        });
        var chips = $('category-chips');
        if (cats.length < 2) { chips.classList.add('hidden'); return; }
        var html = '<button type="button" class="chip" data-cat="" aria-pressed="true">All</button>';
        cats.forEach(function (c) {
            html += '<button type="button" class="chip" data-cat="' + c.id + '" aria-pressed="false">' + esc(c.name) + '</button>';
        });
        chips.innerHTML = html;
        chips.addEventListener('click', function (e) {
            var b = e.target.closest('.chip');
            if (!b) return;
            activeCategory = b.getAttribute('data-cat') ? parseInt(b.getAttribute('data-cat'), 10) : null;
            chips.querySelectorAll('.chip').forEach(function (c) { c.setAttribute('aria-pressed', c === b ? 'true' : 'false'); });
            renderMenu();
        });
    }

    function renderMenu() {
        var items = menu.filter(function (i) { return activeCategory === null || i.categoryId === activeCategory; });
        $('menu-grid').innerHTML = items.map(function (i) {
            var img = i.imageVersion
                ? '<img src="/menu-images/' + i.id + '?v=' + i.imageVersion + '" alt="" loading="lazy">'
                : '<div class="no-img">No Image</div>';
            // Same structure as the Power Pages Order Now card: 4:3 image box, then a bold centred label.
            return '<button type="button" class="menu-card" data-id="' + i.id + '">'
                + '<div class="card-image-wrapper">' + img + '</div>'
                + '<div class="card-label"><span class="name">' + esc(i.name) + '</span>'
                + (i.description ? '<span class="desc">' + esc(i.description) + '</span>' : '') + '</div>'
                + '</button>';
        }).join('');
    }

    $('menu-grid').addEventListener('click', function (e) {
        var card = e.target.closest('.menu-card');
        if (card) openItem(parseInt(card.getAttribute('data-id'), 10));
    });

    /* ---------- Item sheet ---------- */
    function openItem(id) {
        currentItem = menu.find(function (i) { return i.id === id; });
        if (!currentItem) return;
        $('item-title').textContent = currentItem.name;
        var html = currentItem.groups.length === 0
            ? '<p class="muted">Standard item — ready to add.</p>'
            : currentItem.groups.map(function (g) {
                var multi = g.selectionType === 2 || g.selectionType === 'Multiple';
                var type = multi ? 'checkbox' : 'radio';
                return '<fieldset class="mod-group" data-group="' + g.id + '" data-name="' + esc(g.name) + '" data-required="' + (g.isRequired ? '1' : '0') + '">'
                    + '<legend>' + esc(g.name)
                    + (g.isRequired ? '<span class="req">Required</span>' : '<span class="opt">Optional</span>')
                    + (multi ? '<span class="opt">Choose any</span>' : '') + '</legend>'
                    + g.modifiers.map(function (m) {
                        return '<label class="mod-option"><input type="' + type + '" name="grp_' + g.id + '" value="' + m.id
                            + '" data-name="' + esc(m.name) + '"> ' + esc(m.name) + '</label>';
                    }).join('')
                    + '</fieldset>';
            }).join('');
        $('item-options').innerHTML = html;
        $('item-overlay').classList.add('active');
        $('item-overlay').setAttribute('aria-hidden', 'false');
        applySweetenerRule();
        validateItem();
        $('item-close').focus();
    }

    function closeItem() {
        $('item-overlay').classList.remove('active');
        $('item-overlay').setAttribute('aria-hidden', 'true');
        currentItem = null;
    }

    function groupEl(name) {
        var found = null;
        $('item-options').querySelectorAll('.mod-group').forEach(function (g) {
            if (g.getAttribute('data-name').trim().toLowerCase() === name) found = g;
        });
        return found;
    }

    /* "Sweetener" = No Sugar forces "Sweetener Level" = None and locks the other levels;
       any other choice (or none yet) makes "None" unavailable. Matched by visible text, as in the source. */
    function applySweetenerRule() {
        var sweetener = groupEl('sweetener');
        var level = groupEl('sweetener level');
        if (!sweetener || !level) return;
        var chosen = sweetener.querySelector('input:checked');
        var noSugar = !!chosen && chosen.getAttribute('data-name').trim().toLowerCase() === 'no sugar';
        level.querySelectorAll('.mod-option').forEach(function (label) {
            var input = label.querySelector('input');
            var isNone = input.getAttribute('data-name').trim().toLowerCase() === 'none';
            var disable = noSugar ? !isNone : isNone;
            input.disabled = disable;
            label.classList.toggle('disabled', disable);
            if (noSugar) input.checked = isNone;
            else if (isNone) input.checked = false;
        });
    }

    function validateItem() {
        var ok = true;
        $('item-options').querySelectorAll('.mod-group').forEach(function (g) {
            if (g.getAttribute('data-required') === '1' && !g.querySelector('input:checked')) ok = false;
        });
        $('add-btn').disabled = !ok;
        return ok;
    }

    $('item-options').addEventListener('change', function (e) {
        var fs = e.target.closest('.mod-group');
        if (fs && fs.getAttribute('data-name').trim().toLowerCase() === 'sweetener') applySweetenerRule();
        validateItem();
    });
    $('item-close').addEventListener('click', closeItem);
    $('item-overlay').addEventListener('click', function (e) { if (e.target === $('item-overlay')) closeItem(); });
    document.addEventListener('keydown', function (e) { if (e.key === 'Escape' && currentItem) closeItem(); });

    $('add-btn').addEventListener('click', function () {
        if (!currentItem || !validateItem()) return;
        var mods = [];
        $('item-options').querySelectorAll('input:checked').forEach(function (inp) {
            mods.push({ id: parseInt(inp.value, 10), name: inp.getAttribute('data-name') });
        });
        mods.sort(function (a, b) { return a.id - b.id; });
        var key = currentItem.id + ':' + mods.map(function (m) { return m.id; }).join(',');
        var line = cart.find(function (l) { return l.key === key; });
        if (line) {
            if (line.qty >= ctx.maxQty) { toast('Maximum ' + ctx.maxQty + ' of the same item.', 'error'); return; }
            line.qty += 1;
        } else {
            if (cart.length >= ctx.maxLines) { toast('Your cart is full.', 'error'); return; }
            // Display modifiers in the item's group order.
            var order = {};
            currentItem.groups.forEach(function (g, gi) { g.modifiers.forEach(function (m) { order[m.id] = gi; }); });
            var display = mods.slice().sort(function (a, b) { return (order[a.id] - order[b.id]) || a.name.localeCompare(b.name); });
            cart.push({ key: key, menuItemId: currentItem.id, name: currentItem.name, mods: display, qty: 1 });
        }
        closeItem();
        saveCart();
        renderCart();
        toast('Added to cart!');
    });

    /* ---------- Cart ---------- */
    function loadCart() {
        try {
            var saved = JSON.parse(sessionStorage.getItem(storageKey) || '[]');
            // Drop lines for items no longer on the menu.
            return saved.filter(function (l) { return menu.some(function (i) { return i.id === l.menuItemId; }); });
        } catch (e) { return []; }
    }
    function saveCart() {
        try { sessionStorage.setItem(storageKey, JSON.stringify(cart)); } catch (e) { /* private mode */ }
    }

    function renderCart() {
        var total = cart.reduce(function (s, l) { return s + l.qty; }, 0);
        $('cart').classList.toggle('hidden', total === 0);
        $('cart-count').textContent = total;
        $('cart-list').innerHTML = cart.map(function (l, idx) {
            var mods = l.mods.map(function (m) { return esc(m.name); }).join(', ');
            return '<div class="cart-line"><div><b>' + esc(l.name) + '</b>' + (mods ? '<small>' + mods + '</small>' : '') + '</div>'
                + '<div class="qty"><button type="button" class="minus" data-idx="' + idx + '" aria-label="Remove one ' + esc(l.name) + '">−</button>'
                + '<span>' + l.qty + '</span>'
                + '<button type="button" class="plus" data-idx="' + idx + '" aria-label="Add one ' + esc(l.name) + '">+</button></div></div>';
        }).join('');
    }

    $('cart-list').addEventListener('click', function (e) {
        var b = e.target.closest('button');
        if (!b) return;
        var idx = parseInt(b.getAttribute('data-idx'), 10);
        var line = cart[idx];
        if (!line) return;
        if (b.classList.contains('minus')) {
            if (line.qty > 1) line.qty -= 1; else cart.splice(idx, 1);
        } else if (line.qty < ctx.maxQty) {
            line.qty += 1;
        }
        saveCart();
        renderCart();
    });
    $('clear-btn').addEventListener('click', function () { cart = []; saveCart(); renderCart(); });

    var seatInput = $('seat-input');
    if (seatInput) {
        seatInput.addEventListener('input', function () {
            seatInput.value = seatInput.value.replace(/\D/g, '').slice(0, 3);
            seatInput.classList.remove('error');
            $('seat-msg').classList.add('hidden');
        });
    }

    function seatError(msg) {
        $('seat-msg').textContent = msg;
        $('seat-msg').classList.remove('hidden');
        seatInput.classList.add('error');
        seatInput.focus();
        seatInput.scrollIntoView({ block: 'center', behavior: 'smooth' });
        toast(msg, 'error');
    }

    function progress(pct, msg) {
        $('progress-bar').style.width = pct + '%';
        $('progress-step').textContent = msg;
    }

    /* ---------- Submit ---------- */
    $('place-btn').addEventListener('click', function () {
        if (cart.length === 0) return;
        var seat = null;
        if (ctx.seatRequired) {
            var raw = seatInput.value.trim();
            var n = /^\d{1,3}$/.test(raw) ? parseInt(raw, 10) : NaN;
            if (isNaN(n) || n < 1 || n > 999) {
                seatError(raw ? 'Seat number must be between 1 and 999.' : 'Seat number is required.');
                return;
            }
            seat = String(n);
        }
        var btn = $('place-btn');
        btn.disabled = true;
        btn.textContent = 'Processing…';
        $('progress-overlay').classList.add('active');
        progress(25, 'Creating order…');

        var token = document.querySelector('#af input[name="__RequestVerificationToken"]').value;
        fetch(ctx.submitUrl, {
            method: 'POST',
            credentials: 'same-origin',
            headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': token },
            body: JSON.stringify({
                d: ctx.d,
                location: ctx.d ? null : ctx.location,
                seat: seat,
                lines: cart.map(function (l) { return { menuItemId: l.menuItemId, quantity: l.qty, modifierIds: l.mods.map(function (m) { return m.id; }) }; })
            })
        })
        .then(function (r) {
            progress(80, 'Saving order items…');
            return r.json().catch(function () { return {}; }).then(function (body) {
                if (!r.ok) {
                    var msg = body.error || (r.status === 429 ? 'Too many orders — please wait a minute.' : 'Order failed (HTTP ' + r.status + ').');
                    throw new Error(msg);
                }
                return body;
            });
        })
        .then(function (body) {
            progress(100, 'Order complete!');
            cart = [];
            saveCart();
            setTimeout(function () { window.location.replace(body.confirmationUrl); }, 400);
        })
        .catch(function (err) {
            $('progress-overlay').classList.remove('active');
            toast('Order failed: ' + err.message, 'error');
            btn.disabled = false;
            btn.textContent = 'Place Order';
        });
    });

    renderChips();
    renderMenu();
    renderCart();
})();
