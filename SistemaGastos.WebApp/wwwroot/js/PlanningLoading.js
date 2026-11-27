(function () {
    // Keep only the latest pending work for each view. Never overlap expensive reads.
    window.createPlanningLoadQueue = function (onBusy, delay = 120, canRun = () => true) {
        const pending = new Map();
        let running = false;
        let timer = null;
        function signal() { onBusy(running || pending.size > 0 || timer !== null); }
        async function drain() {
            timer = null;
            if (running) return;
            if (!canRun()) {
                timer = setTimeout(drain, 100);
                signal();
                return;
            }
            running = true;
            signal();
            try {
                while (pending.size) {
                    if (!canRun()) {
                        timer = setTimeout(drain, 100);
                        break;
                    }
                    // Balances update the child grids; run them first so pending grid reads merge.
                    const key = pending.has('balances') ? 'balances'
                        : pending.has('calendar') ? 'calendar' : pending.keys().next().value;
                    const task = pending.get(key);
                    pending.delete(key);
                    try { await task(); }
                    catch (error) { console.error('Error actualizando planificación:', error); }
                }
            } finally {
                running = false;
                signal();
            }
        }
        return {
            schedule(key, task) {
                pending.set(key, task);
                if (!running) {
                    if (timer !== null) clearTimeout(timer);
                    timer = setTimeout(drain, delay);
                }
                signal();
            }
        };
    };

    const container = document.getElementById('planning-container');
    if (!container) return;
    const overlay = document.getElementById('planning-loading');
    let queueBusy = false;
    let requests = 0;
    let busy = false;
    let previousFocus = null;
    const previousInert = new Map();
    function updateBusy() {
        const next = (queueBusy || requests > 0) && !window.Swal?.isVisible();
        if (next === busy) return;
        busy = next;
        container.setAttribute('aria-busy', String(busy));
        overlay.hidden = !busy;
        if (busy) {
            previousFocus = document.activeElement;
            for (const element of [container, document.getElementById('cf-day-panel')].filter(Boolean)) {
                previousInert.set(element, element.inert);
                element.inert = true;
            }
            overlay.focus({ preventScroll: true });
        } else {
            for (const [element, value] of previousInert) element.inert = value;
            previousInert.clear();
            if (document.activeElement === overlay && previousFocus?.isConnected)
                previousFocus.focus({ preventScroll: true });
        }
    }
    window.planningLoads = window.createPlanningLoadQueue(
        value => { queueBusy = value; updateBusy(); }, 120, () => !window.Swal?.isVisible());
    // Dialogs can also open while a request is already running (for example an error).
    // Release the overlay/focus immediately; pending refreshes resume after dismissal.
    new MutationObserver(updateBusy).observe(document.body, { childList: true, subtree: true,
        attributes: true, attributeFilter: ['class', 'style', 'aria-hidden'] });

    const readActions = /\/(TmpTransaction\/(GetBalances|GetDailyBalances|GetEarliestPendingMonth|GetTransactionsByMonth)|FixedExpense\/GetList|FixedIncome\/GetList|Budget\/GetBudgetTab)(?:[/?]|$)/i;
    const tracked = new WeakSet();
    $(document).on('ajaxSend.planningLoading', function (_event, xhr, settings) {
        if (!readActions.test(settings.url)) return;
        tracked.add(xhr); requests++; updateBusy();
    }).on('ajaxComplete.planningLoading', function (_event, xhr) {
        if (!tracked.has(xhr)) return;
        tracked.delete(xhr); requests--; updateBusy();
    }).on('ajaxSuccess.planningRefresh', function (_event, _xhr, settings, result) {
        if (!/^(POST|PUT|DELETE|PATCH)$/i.test(settings.type || '')) return;
        if (!/\/(TmpTransaction|FixedExpense|FixedIncome|Budget|Person|Account)\//i.test(settings.url)) return;
        if (/\/SyncCreditCard(?:[/?]|$)/i.test(settings.url)) return;
        if (result?.success !== true && result?.succeeded !== true) return;
        window.reloadCashflowCalendar?.();
        window.reloadCashflowBalances?.();
        window.invalidateRegisteredTransactions?.();
    });
})();
