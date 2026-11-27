const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const source = fs.readFileSync('SistemaGastos.WebApp/wwwroot/js/CreditCardTransactions.js', 'utf8');
const start = source.indexOf('        function _getSingleFormData(');
const end = source.indexOf('        function deleteItems(', start);
let persons = [];
const form = {};
const values = { ID: '0', Description: 'Compra propia', Amount: '1200', CategoryID: '1', AccountID: '12', TransactionDate: '2026-11-07' };
const $ = selector => ({
    find: child => selector === form ? { is: () => false } : { val: () => child === '.sp-person-select' ? selector.personID : selector.percentage },
    each: callback => persons.forEach(person => callback.call(person)),
    is: () => false
});
const context = vm.createContext({ $, config: { selectors: { formTransaction: '#form' } }, document: { querySelector: () => form },
    FormData: class { entries() { return Object.entries(values); } },
    Swal: { showValidationMessage: message => { throw new Error(message); } } });
vm.runInContext(source.slice(start, end), context);
for (const edit of [false, true]) {
    const result = vm.runInContext(`_getSingleFormData(${edit})`, context);
    assert.equal(JSON.stringify(result.SharedWith), '[]');
    assert.equal(result.Amount, 1200);
}
console.log('PASS Individual create and edit serialize no associated persons as an empty list');
persons = [{ personID: '3', percentage: '50' }];
const shared = vm.runInContext('_getSingleFormData(false)', context);
assert.equal(JSON.stringify(shared.SharedWith), '[{"personID":3,"percentage":50}]');
console.log('PASS Individual movement preserves the selected person and percentage');
