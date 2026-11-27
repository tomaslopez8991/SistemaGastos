const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const source = fs.readFileSync('SistemaGastos.WebApp/wwwroot/js/PersonAccounts.js', 'utf8');
const code = source.slice(source.indexOf('    async function loadAccountsNow('), source.indexOf('    function updateCuentasBadge('));
const urls = [];
const grid = { innerHTML: '', querySelectorAll: () => [] };
const ctx = vm.createContext({
    document: { getElementById: () => grid }, URL_ACCOUNTS: '/Person/GetAccounts', activeYear: 2026, activeMonth: 11,
    accountsRequestVersion: 0, accountsLoaded: false, finalInstallmentsCheckbox: { checked: true },
    periodAxis: { value: 'collection' }, updateDashboardCard: () => {}, updateCuentasBadge: () => {}, console,
    fetch: async url => { urls.push(url); return { json: async () => ({ data: [] }) }; }
});
vm.runInContext(code, ctx);
(async () => {
    await vm.runInContext('loadAccountsNow()', ctx);
    assert.match(urls[0], /year=2026&month=11/);
    assert.match(urls[0], /referenceIsCollectionMonth=true/);
    assert.match(urls[0], /includeFinalInstallments=true/);
    const view = fs.readFileSync('SistemaGastos.WebApp/Views/TmpTransaction/Index.cshtml', 'utf8');
    assert.match(view, /value="collection" selected/);
    console.log('PASS Accounts default to calendar collection month while preserving final-installment inclusion');
    ctx.periodAxis.value = 'statement';
    await vm.runInContext('loadAccountsNow()', ctx);
    assert.match(urls[1], /referenceIsCollectionMonth=false/);
    console.log('PASS Statement-month consultation remains selectable without changing collection periods');
})().catch(e => { console.error(e); process.exitCode = 1; });
