const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const handlers = new Map();
const elements = new Map();
const document = { activeElement: null, getElementById: id => elements.get(id) || null };
for (const id of ['planning-container', 'planning-loading', 'cf-day-panel']) {
    const element = { hidden: true, inert: false, isConnected: true, attributes: {},
        setAttribute(key, value) { this.attributes[key] = value; }, focus() { document.activeElement = this; } };
    elements.set(id, element);
}
const origin = { isConnected: true, focus() { document.activeElement = this; } };
document.activeElement = origin;
const $ = () => ({ on(name, fn) { handlers.set(name, fn); return this; } });
const window = {};
const errors = [];
vm.runInNewContext(fs.readFileSync('SistemaGastos.WebApp/wwwroot/js/PlanningLoading.js', 'utf8'),
    { window, document, $, setTimeout, clearTimeout, MutationObserver: class { observe() {} }, console: { error: (...args) => errors.push(args) } });
const pause = () => new Promise(resolve => setTimeout(resolve, 15));
(async () => {
    const states = [];
    const queue = window.createPlanningLoadQueue(busy => states.push(busy), 0);
    const calls = [];
    for (let i = 0; i < 30; i++) queue.schedule('calendar', async () => calls.push(i));
    await pause();
    assert.deepEqual(calls, [29]);
    assert.equal(states.at(-1), false);
    console.log('PASS Rapid repeated refreshes load only the latest requested view');
    let release;
    const gate = new Promise(resolve => { release = resolve; });
    queue.schedule('calendar', async () => { calls.push('start'); await gate; calls.push('end'); });
    await pause();
    queue.schedule('balances', async () => calls.push('balances'));
    queue.schedule('calendar', async () => calls.push('old'));
    queue.schedule('calendar', async () => calls.push('latest'));
    await pause();
    assert.equal(calls.at(-1), 'start');
    assert.equal(states.at(-1), true);
    release(); await pause();
    assert.deepEqual(calls.slice(1), ['start', 'end', 'balances', 'latest']);
    console.log('PASS Heavy reads run sequentially and pending changes keep only their latest reload');
    queue.schedule('error', async () => { throw new Error('Network failed'); });
    queue.schedule('recovery', async () => calls.push('recovered'));
    await pause();
    assert.equal(calls.at(-1), 'recovered');
    assert.equal(states.at(-1), false);
    assert.equal(errors.length, 1);
    console.log('PASS A failed request releases the queue and subsequent views still load');
    const xhr = {};
    handlers.get('ajaxSend.planningLoading')(null, xhr, { url: '/TmpTransaction/GetDailyBalances' });
    assert.equal(elements.get('planning-loading').hidden, false);
    assert.equal(elements.get('planning-container').inert, true);
    assert.equal(elements.get('cf-day-panel').inert, true);
    handlers.get('ajaxComplete.planningLoading')(null, xhr);
    assert.equal(elements.get('planning-loading').hidden, true);
    assert.equal(elements.get('planning-container').inert, false);
    assert.equal(document.activeElement, origin);
    console.log('PASS Loading blocks keyboard and pointer actions and restores focus after completion');
    let calendar = 0, balances = 0;
    window.reloadCashflowCalendar = () => calendar++;
    window.reloadCashflowBalances = () => balances++;
    for (const type of ['POST', 'PUT', 'DELETE'])
        handlers.get('ajaxSuccess.planningRefresh')(null, {}, { type, url: '/FixedExpense/Save' }, { success: true });
    handlers.get('ajaxSuccess.planningRefresh')(null, {}, { type: 'POST', url: '/FixedExpense/Save' }, { success: false });
    handlers.get('ajaxSuccess.planningRefresh')(null, {}, { type: 'POST', url: '/FixedExpense/SyncCreditCard' }, { success: true });
    assert.equal(calendar, 3); assert.equal(balances, 3);
    console.log('PASS Successful tab changes update calendar and balances without sync loops or failed saves');
    let dialogOpen = true;
    const delayedCalls = [];
    const delayedQueue = window.createPlanningLoadQueue(() => {}, 0, () => !dialogOpen);
    delayedQueue.schedule('calendar', async () => delayedCalls.push('calendar'));
    delayedQueue.schedule('balances', async () => delayedCalls.push('balances'));
    await pause();
    assert.equal(delayedCalls.length, 0);
    dialogOpen = false;
    await new Promise(resolve => setTimeout(resolve, 130));
    assert.deepEqual(delayedCalls, ['balances', 'calendar']);
    console.log('PASS Refresh waits for SweetAlert dismissal and then resumes once in order');
    window.Swal = { isVisible: () => true };
    const modalXhr = {};
    handlers.get('ajaxSend.planningLoading')(null, modalXhr, { url: '/TmpTransaction/GetDailyBalances' });
    assert.equal(elements.get('planning-loading').hidden, true);
    assert.equal(elements.get('planning-container').inert, false);
    window.Swal = { isVisible: () => false };
    handlers.get('ajaxComplete.planningLoading')(null, modalXhr);
    console.log('PASS An open SweetAlert keeps the loading overlay hidden and focus available');
})().catch(error => { console.error(error); process.exitCode = 1; });

// Run the real month loader to verify stale responses and same-month rerenders.
{
    const source = fs.readFileSync('SistemaGastos.WebApp/wwwroot/js/CashflowCalendar.js', 'utf8');
    const start = source.indexOf('    function loadMonth(year, month, force');
    const end = source.indexOf('    function renderMonth(data)', start);
    const jobs = new Map();
    const requests = [];
    const rendered = [];
    const context = vm.createContext({ window: { planningLoads: { schedule: (key, task) => jobs.set(key, task) } },
        monthRequestVersion: 0, requestedMonthKey: null, referenceAccountId: 0, urlDailyBalances: '/calendar',
        renderMonth: data => rendered.push(data), Swal: { fire: () => {} },
        $: { get(url, args, callback) { requests.push({ args, callback }); return { fail() { return this; } }; } } });
    vm.runInContext(source.slice(start, end), context);
    vm.runInContext('loadMonth(2026, 11); loadMonth(2026, 11);', context);
    jobs.get('calendar')();
    assert.equal(requests.length, 1);
    vm.runInContext('loadMonth(2026, 12);', context);
    requests[0].callback({ success: true, data: { referenceAccountId: 0 } });
    assert.equal(rendered.length, 0);
    jobs.get('calendar')();
    requests[1].callback({ success: true, data: { referenceAccountId: 0, month: 12 } });
    assert.equal(rendered[0].month, 12);
    vm.runInContext('loadMonth(2026, 12);', context);
    assert.equal(requests.length, 2);
    vm.runInContext('loadMonth(2026, 12, true);', context);
    jobs.get('calendar')();
    assert.equal(requests.length, 3);
    console.log('PASS Calendar ignores old responses, skips redundant same-month loads and refreshes after changes');
}
