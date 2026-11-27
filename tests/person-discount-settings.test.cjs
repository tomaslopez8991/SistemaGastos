const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const source = fs.readFileSync('SistemaGastos.WebApp/wwwroot/js/PersonAccounts.js', 'utf8');
const escapeCode = source.slice(source.indexOf('    function escHtml('), source.indexOf('    function typeBadge('));
const cardCode = source.slice(source.indexOf('    function buildCard('), source.indexOf('    // ── Modal de configuración'));
const modalCode = source.slice(source.indexOf('    async function openSettingsModal('), source.indexOf('    // ── Cobrar a persona'));
let modal;
let validation;
const fields = {
    'swal-discount-amount': { value: '100' }, 'swal-discount-installments': { value: '3' },
    'swal-discount-start': { value: '2026-10' }, 'swal-discount-description': { value: 'Saldo prestado' },
    'swal-collection-day': { value: '5' }, 'swal-collection-from': { value: '' }
};
const context = vm.createContext({
    activeYear: 2026, activeMonth: 10,
    fmt: new Intl.NumberFormat('es-AR', { style: 'currency', currency: 'ARS' }),
    document: { getElementById: id => fields[id] },
    Swal: { fire: async config => { modal = config; return { isConfirmed: false }; }, showValidationMessage: message => { validation = message; } },
    typeBadge: () => '',
    account: { personID: 1, personName: 'Persona', netOwed: 66.67, netOwedFmt: '$66,67', totalOwedFmt: '$100,00',
        discountAmount: 33.33, discountAmountFmt: '$33,33', discountTotalAmount: 100, discountInstallments: 3,
        discountStartYearMonth: '2026-10', discountDescription: '<img src=x>', discountDetails: 'Cuota 1/3 <img src=x>',
        statementYearMonth: '2026-10', collectionYearMonth: '2026-11', items: [] }
});
vm.runInContext(escapeCode + cardCode + modalCode, context);
(async () => {
    await vm.runInContext('openSettingsModal(account)', context);
    assert.ok(modal.html.includes('value="100"'));
    assert.ok(!modal.html.includes('value="33.33"'));
    assert.ok(modal.html.includes('&lt;img src=x&gt;'));
    const values = modal.preConfirm();
    assert.equal(values.discountAmount, 100);
    assert.equal(values.discountInstallments, 3);
    assert.equal(values.discountStartYearMonth, '2026-10');
    fields['swal-discount-installments'].value = '0';
    assert.equal(modal.preConfirm(), false);
    assert.ok(validation);
    console.log('PASS Discount form edits total debt, persists installment schedule and rejects invalid quotas');
    fields['swal-discount-installments'].value = '3';
    fields['swal-discount-preview'] = { textContent: '' };
    Object.values(fields).forEach(field => { field.events = {}; field.addEventListener = (event, handler) => { field.events[event] = handler; }; });
    modal.didOpen();
    assert.equal(modal.preConfirm().updateDiscountPlan, false);
    fields['swal-discount-installments'].events.input();
    assert.equal(modal.preConfirm().updateDiscountPlan, true);
    console.log('PASS Saving collection settings alone does not reactivate or change a historical discount');
    const html = vm.runInContext('buildCard(account)', context);
    assert.ok(html.includes('Descuento del resumen'));
    assert.ok(html.includes('Cuota 1/3 &lt;img src=x&gt;'));
    context.account.netOwed = -50;
    const credit = vm.runInContext('buildCard(account)', context);
    assert.ok(credit.includes('Saldo a favor de esta persona'));
    assert.ok(!credit.includes('class="btn btn-success btn-sm fw-bold btn-collect-pa"'));
    console.log('PASS Account card distinguishes monthly discount and favorable balance with escaped concept');
})().catch(error => { console.error(error); process.exitCode = 1; });
