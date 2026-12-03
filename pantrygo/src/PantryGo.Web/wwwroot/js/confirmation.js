/* PantryGo — order confirmation (from Order Confirmation v2.7): 30 s auto-close countdown,
   Back suppressed, cancel only while the order is New (enforced on the server too). */
(function () {
    'use strict';
    var $ = function (id) { return document.getElementById(id); };
    var secs = parseInt($('conf').getAttribute('data-countdown'), 10) || 30;
    var timer = null;

    // Browsers cannot truly disable Back; keep re-adding a history entry so the guest stays here.
    history.pushState(null, '', location.href);
    window.addEventListener('popstate', function () { history.pushState(null, '', location.href); });

    function closePage() {
        clearInterval(timer);
        try { sessionStorage.clear(); } catch (e) { /* ignore */ }
        window.close();
        // window.close() only works for script-opened tabs; otherwise show a final message.
        setTimeout(function () {
            if (!window.closed) {
                $('conf').classList.add('hidden');
                $('closed').classList.remove('hidden');
            }
        }, 300);
    }

    function tick() {
        secs -= 1;
        var num = $('countdown-num');
        num.textContent = Math.max(secs, 0);
        num.parentElement.classList.toggle('warn', secs <= 20 && secs > 10);
        num.parentElement.classList.toggle('danger', secs <= 10);
        if (secs <= 0) closePage();
    }
    timer = setInterval(tick, 1000);

    $('close-btn').addEventListener('click', closePage);
    $('cancel-btn').addEventListener('click', function () {
        clearInterval(timer);
        $('cancel-overlay').classList.add('active');
    });
    $('keep-btn').addEventListener('click', function () {
        $('cancel-overlay').classList.remove('active');
        timer = setInterval(tick, 1000);
    });
})();
