const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const totals = new Map(), html = new Map(), jobs = [], requests = [];
const $ = selector => {
    let value = '';
    return { text(v) { if(v!==undefined){value=String(v);totals.set(selector,value);return this;}return value; },
        html(v) { if(v!==undefined){html.set(selector,v);return this;}return value.replaceAll('&','&amp;').replaceAll('<','&lt;').replaceAll('>','&gt;'); },
        on() { return this; } };
};
const malicious = 'Bubu " autofocus onfocus="bad() <img src=x onerror=bad()>';
let data = [{ debt: { id:1, creditor:malicious, description:'Préstamo', principal:1000000,startDate:'2026-08-25',interestMode:1,
    safetyBuffer:1000,rates:[{effectiveFrom:'2026-08-25',annualRate:20}],payments:[],plans:[],originTransactionID:2867,originDescription:'Plata bubu (DEVOLVER)' },
    balance:{total:1040547.95,principal:1000000,interest:40547.95,paid:0} },
    {debt:{id:2,creditor:'Archivada',description:'',principal:500,startDate:'2026-08-25',interestMode:0,safetyBuffer:0,rates:[],payments:[],plans:[],archived:true},balance:{total:500,principal:500,interest:0,paid:0}}];
const window = { planningLoads: { schedule: (_key,task) => jobs.push(task()) } };
vm.runInNewContext(fs.readFileSync('SistemaGastos.WebApp/wwwroot/js/Debts.js','utf8'), {window,$,document:{getElementById:()=>({dataset:{urlDebts:'/Debt'}})},
    URLSearchParams,Intl,Date,crypto:require('node:crypto').webcrypto,
    fetch:async url=>{requests.push(url);return {ok:true,json:async()=>({success:true,data:url.includes('/Accounts')?[{id:1,name:'Banco'}]:data})};} });
(async()=>{
    await jobs[0];
    assert.equal(totals.get('#debt-total'),new Intl.NumberFormat('es-AR',{style:'currency',currency:'ARS'}).format(1040547.95));
    assert.equal(totals.get('#badge-debts'),'1');
    assert.ok(html.get('#debts-grid').includes('Bubu &quot; autofocus'));
    assert.ok(!html.get('#debts-grid').includes('<img src=x'));
    assert.ok(html.get('#debts-grid').includes('sólo referencia'));
    assert.ok(requests.every(url=>url.startsWith('/Debt/')));
    console.log('PASS Debt cards escape stored text, exclude archived balances and read only independent debt endpoints');
    data=[];window.cargarDeudas();await jobs.at(-1);
    assert.ok(html.get('#debts-grid').includes('Nueva deuda'));
    console.log('PASS Empty debt list exposes a clear creation action');
})().catch(e=>{console.error(e);process.exitCode=1;});
