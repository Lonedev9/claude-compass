/* PantryGo — shared staff UI helpers (no inline scripts, CSP friendly). */
(function () {
    'use strict';
    // Close open navigation dropdowns when clicking elsewhere.
    document.addEventListener('click', function (e) {
        document.querySelectorAll('details.nav-group[open]').forEach(function (d) {
            if (!d.contains(e.target)) d.removeAttribute('open');
        });
    });
    // <button data-copy="#selector"> copies the text of the target element.
    document.addEventListener('click', function (e) {
        var b = e.target.closest('[data-copy]');
        if (!b) return;
        var el = document.querySelector(b.getAttribute('data-copy'));
        if (!el) return;
        var text = el.value || el.textContent.trim();
        var done = function () { var t = b.textContent; b.textContent = '✅ Copied'; setTimeout(function () { b.textContent = t; }, 1500); };
        if (navigator.clipboard && window.isSecureContext) navigator.clipboard.writeText(text).then(done);
        else { var ta = document.createElement('textarea'); ta.value = text; document.body.appendChild(ta); ta.select(); document.execCommand('copy'); ta.remove(); done(); }
    });
    // <form data-confirm="message"> asks before submitting.
    document.addEventListener('submit', function (e) {
        var msg = e.target.getAttribute('data-confirm');
        if (msg && !window.confirm(msg)) e.preventDefault();
    });
    // <button data-print> prints the page.
    document.addEventListener('click', function (e) { if (e.target.closest('[data-print]')) window.print(); });
})();
