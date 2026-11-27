const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
let activeKey = '2026-02';

class Field {
    constructor(value) { this.value = value; this.handlers = {}; this.attributes = {}; this.classes = new Set(); this.length = 1; }
    val(value) { if (arguments.length) { this.value = value; return this; } return this.value; }
    on(event, fn) { this.handlers[event] = fn; return this; }
    off() { return this; }
    trigger(event) { this.handlers[event]?.call(this); return this; }
    prop(key, value) { if (arguments.length > 1) { this.attributes[key] = value; return this; } return this.attributes[key]; }
    text(value) { if (arguments.length) { this.textValue = value; return this; } return this.textValue ?? this.value; }
    removeAttr(key) { delete this.attributes[key]; return this; }
    attr(key, value) { this.attributes[key] = value; return this; }
    toggleClass(key, selected) { if (selected) this.classes.add(key); else this.classes.delete(key); return this; }
    data(key) { return key === 'key' ? activeKey : '/Budget/Test'; }
}
const fields = Object.fromEntries(Object.entries({
    ID: '1', CategoryID: '1', AmountLimit: '100', PeriodYear: '2026', PeriodMonth: '2',
    DistributionMode: 'Selected', DistributionDays: '2, 7'
}).map(([key, value]) => [key, new Field(value)]));
const buttons = Array.from({ length: 28 }, (_, index) => {
    const button = new Field(''); button.dataset = { budgetDay: String(index + 1) }; return button;
});
const collection = {
    length: buttons.length,
    first() { return buttons[0]; },
    each(fn) { buttons.forEach(button => fn.call(button)); return this; },
    on(event, fn) { buttons.forEach(button => button.on(event, fn)); return this; }
};
const form = { find(selector) {
    if (selector === '[data-budget-day]') return collection;
    if (selector === '#CategoryID, #AmountLimit, #DistributionDays') return { removeAttr(key) { ['CategoryID', 'AmountLimit', 'DistributionDays'].forEach(id => fields[id].removeAttr(key)); } };
    const key = selector.slice(1);
    return fields[key] ||= new Field(key === 'CategoryID option:selected' ? 'Alimentos' : '');
} };
const popup = { find() { return form; } };
const document = {};
const container = new Field('');
const $ = value => value instanceof Field ? value : value === 'popup' ? popup : value === '#form-budget' ? form : container;
let config, validation, requestedUrl, confirmation, ajaxRequest;
$.get = (url, callback) => { requestedUrl = url; callback('<form/>'); };
$.ajax = options => { ajaxRequest = options; };
const window = {};
const Swal = {
    fire(options) { config = options; return { then(callback) { confirmation = callback; } }; },
    showLoading() {},
    getPopup() { return 'popup'; },
    showValidationMessage(message) { validation = message; }
};
vm.runInNewContext(fs.readFileSync('SistemaGastos.WebApp/wwwroot/js/Budget.js', 'utf8'),
    { $, window, document, Swal, setTimeout, clearTimeout });
window.abrirModalPresupuesto(1);
config.didOpen();
assert.equal(buttons[1].attributes['aria-pressed'], 'true');
assert.equal(buttons[6].attributes['aria-pressed'], 'true');
assert.equal(fields['budget-selected-days'].prop('hidden'), false);
assert.equal(fields['budget-selected-count'].text(), '2 días seleccionados');
assert.equal(fields['budget-summary-category'].text(), 'Alimentos');
assert.equal(config.showCloseButton, true);
assert.equal(config.customClass.popup, 'budget-dialog');
buttons[9].trigger('click');
assert.equal(fields.DistributionDays.val(), '2, 7, 10');
assert.equal(fields.DistributionMode.val(), 'Selected');
buttons[1].trigger('click');
assert.equal(fields.DistributionDays.val(), '7, 10');
fields.DistributionMode.val('None');
fields.DistributionDays.val('5, 12, 19');
fields.DistributionDays.trigger('input');
assert.equal(fields.DistributionMode.val(), 'Selected');
assert.equal(buttons[11].attributes['aria-pressed'], 'true');
assert.equal(config.preConfirm().DistributionDays, '5, 12, 19');
fields.DistributionDays.val('31');
assert.equal(config.preConfirm(), false);
assert.ok(validation.includes('28'));
fields.DistributionDays.val('');
assert.equal(config.preConfirm(), false);
fields.DistributionMode.val('Weekdays');
fields.DistributionMode.trigger('change');
const weekdays = fields.DistributionDays.val().split(', ').map(Number);
assert.ok(weekdays.every(day => ![0, 6].includes(new Date(2026, 1, day).getDay())));
assert.equal(fields['budget-selected-days'].prop('hidden'), true);
assert.equal(fields['budget-summary-mode'].text(), 'De lunes a viernes');
fields.DistributionMode.val('Daily');
fields.DistributionMode.trigger('change');
assert.equal(fields.DistributionDays.val().split(', ').length, 28);
fields.DistributionMode.val('None');
fields.DistributionMode.trigger('change');
assert.equal(fields.DistributionDays.val(), '');
assert.ok(buttons.every(button => button.attributes['aria-pressed'] === 'false'));
assert.equal(fields['budget-selected-days'].prop('hidden'), true);
fields.DistributionMode.val('Selected'); fields.DistributionDays.val('4, 9'); fields.DistributionMode.trigger('change');
fields['budget-clear-days'].trigger('click');
assert.equal(fields.DistributionDays.val(), '');
assert.equal(config.preConfirm(), false);
assert.equal(fields['budget-selected-days'].prop('hidden'), false);
fields.AmountLimit.val('2500'); fields.AmountLimit.trigger('input');
assert.ok(fields['budget-summary-amount'].text().includes('2.500'));
fields.DistributionDays.val('9');
assert.equal(config.preConfirm().DistributionDays, '9');
fields.CategoryID.val('');
assert.equal(config.preConfirm(), false);
assert.equal(fields.CategoryID.attributes['aria-invalid'], 'true');
fields.CategoryID.val('1'); fields.AmountLimit.val('0');
assert.equal(config.preConfirm(), false);
assert.equal(fields.AmountLimit.attributes['aria-invalid'], 'true');
fields.AmountLimit.val('2500');
assert.equal(config.preConfirm().AmountLimit, 2500);
assert.equal(fields.AmountLimit.attributes['aria-invalid'], undefined);
console.log('PASS Budget picker: restored selection, multi-select, typing, automatic mode, invalid/empty dates, weekdays, daily and clear');
activeKey = '2026-11';
window.abrirModalPresupuesto();
assert.ok(requestedUrl.includes('month=11&year=2026'));
window.eliminarPresupuesto(90);
assert.ok(config.text.includes('11/2026'));
activeKey = '2026-12';
confirmation({ isConfirmed: true });
assert.deepEqual(JSON.parse(ajaxRequest.data), { ID: 90, PeriodMonth: 11, PeriodYear: 2026 });
console.log('PASS Budget period: creation follows active slider and deletion preserves confirmed month after navigation');
