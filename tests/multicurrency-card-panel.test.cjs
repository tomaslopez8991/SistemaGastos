const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const source = fs.readFileSync('SistemaGastos.WebApp/wwwroot/js/CashflowCalendar.js', 'utf8');
const start = source.indexOf('    function renderPanelItems(day)');
const end = source.indexOf('    // Cerrar panel', start);
let rendered = '';
const escape = x => String(x ?? '').replaceAll('&', '&amp;').replaceAll('<', '&lt;').replaceAll('>', '&gt;').replaceAll('"', '&quot;');
const context = vm.createContext({
    $: () => ({ html: value => { rendered = value; } }), Intl,
    fmtArs: new Intl.NumberFormat('es-AR', { style: 'currency', currency: 'ARS' }),
    safeText: escape, sourceLabels: { TarjetaCredito: 'Tarjeta de crédito', GastoFijo: 'Gasto fijo' }
});
vm.runInContext(source.slice(start, end), context);
const leg = (id, currency, amount, native) => ({ tcAccountId: id, tcCurrency: currency, tcExchangeRate: currency === 'USD' ? 1500 : 1,
    tcNativeTotalAmount: native, amount, amountFmt: new Intl.NumberFormat('es-AR', { style: 'currency', currency: 'ARS' }).format(amount), tcTotalAmount: amount,
    sourceType: 'GastoFijo', sourceId: id, description: 'Resumen ' + currency,
    tcProjectionMode: 'Total', tcDistributionStrategy: 'LumpSumBeforeDueDate' });
const card = { tcAccountId: 1, tcTotalAmount: 160000, amount: 160000, description: 'VISA <1234>',
    tcComponents: [leg(1, 'ARS', 10000, 10000), leg(2, 'USD', 150000, 100)] };
context.day = { items: [card] };
vm.runInContext('renderPanelItems(day)', context);
assert.match(rendered, /160\.000,00/);
assert.match(rendered, /Saldo ARS/);
assert.match(rendered, /Saldo USD/);
assert.match(rendered, /USD × MEP/);
assert.match(rendered, /sin impuestos de tarjeta/);
assert.match(rendered, /data-ids="1,2" data-mep="1500"/);
assert.match(rendered, /Planificar ambas monedas/);
assert.match(rendered, /Editar resumen ARS/);
assert.match(rendered, /Editar resumen USD/);
assert.match(rendered, /VISA &lt;1234&gt;/);
assert.doesNotMatch(rendered, /VISA <1234>/);
console.log('PASS Unified card renders total ARS, native breakdown, MEP, joint actions and escaped card name');
if (process.argv.includes('--fixture')) fs.writeFileSync('.dotnet-codex/multicurrency-panel-fragment.html', rendered);
card.tcComponents.forEach(x => { x.sourceType = 'TarjetaCredito'; x.sourceId = null; });
vm.runInContext('renderPanelItems(day)', context);
assert.match(rendered, /al generarse los resúmenes/);
assert.doesNotMatch(rendered, /class="[^"]*cf-tc-group-pay/);
console.log('PASS Future estimates expose planning and defer joint real payment until statements exist');
context.day = { items: [leg(2, 'USD', 150000, 100)] };
vm.runInContext('renderPanelItems(day)', context);
assert.match(rendered, /Importe original en USD/);
assert.match(rendered, /MEP/);
console.log('PASS A single remaining currency retains its native breakdown');
context.day = { items: [{ ...leg(2, 'USD', 150000, 100), isOverdue: true }] };
vm.runInContext('renderPanelItems(day)', context);
assert.match(rendered, /Pendiente vencido/);
console.log('PASS An overdue card payment remains visible with an explicit pending status');
context.day = { items: [{ sourceType:'Transaccion', sourceId:75, isRecorded:true, isIncome:true, amount:700, amountFmt:'$ 700,00', description:'Cobro <img src=x>', fundingAccountName:'Banco' }] };
vm.runInContext('renderPanelItems(day)', context);
assert.match(rendered, /Movimiento registrado #75/);
assert.doesNotMatch(rendered, /<img src=x>/);
assert.doesNotMatch(rendered, /cf-panel-confirm|cf-panel-pay-fe|cf-panel-receive-fi/);
console.log('PASS Recorded history is traceable, escapes its description and cannot be paid or collected again');
context.day = { items: [{ ...card, tcAutomaticMinimumProjection:true, tcComponents:card.tcComponents.map(x=>({...x,tcAutomaticMinimumProjection:true})) }] };
vm.runInContext('renderPanelItems(day)', context);
assert.match(rendered,/Desde el tercer mes/);
assert.match(rendered,/Simular otros pagos/);
assert.doesNotMatch(rendered,/cf-tc-group-plan|cf-tc-mode/);
console.log('PASS Third-month minimum replaces old distribution controls with the separate simulator');
for (const sourceType of ['GastoFijo','IngresoFijo','Planificado']) {
    context.day={date:'2026-11-10',items:[{sourceType,sourceId:8,isOverdue:true,isIncome:sourceType==='IngresoFijo',description:'Pendiente',amount:100,amountFmt:'$100',isDistributed:false}]};
    vm.runInContext('renderPanelItems(day)',context);
    assert.match(rendered,/cf-panel-dismiss/);assert.match(rendered,/data-date="2026-11-10"/);
    assert.doesNotMatch(rendered,/cf-panel-delete(?:-fi)?"/);
}
context.day={date:'2026-11-11',items:[{sourceType:'GastoFijo',sourceId:8,description:'Hoy',amount:100,amountFmt:'$100'}]};
vm.runInContext('renderPanelItems(day)',context);assert.doesNotMatch(rendered,/cf-panel-dismiss/);
console.log('PASS Overdue pending expenses, income and plans offer occurrence dismissal instead of deleting their source; today does not');
context.day={date:'2026-11-12',items:[{sourceType:'Personas',sourceId:1,description:'Cuenta anterior',amount:100,amountFmt:'$100',isIncome:true,isOverdue:true,pendingOriginalDate:'2026-10-01'}]};
vm.runInContext('renderPanelItems(day)',context);
assert.match(rendered,/data-collection-year-month="2026-10"/);assert.match(rendered,/data-date="2026-10-01"/);assert.match(rendered,/cf-panel-dismiss/);
console.log('PASS Carried person balance preserves its original collection month and omission date');
