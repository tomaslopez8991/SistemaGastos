const assert=require('node:assert/strict');
const fs=require('node:fs');
const vm=require('node:vm');
const source=fs.readFileSync('SistemaGastos.WebApp/wwwroot/js/AmountPrivacy.js','utf8');
const context=vm.createContext({});
vm.runInContext("const mask='••••';"+source.slice(source.indexOf('    const gap='),source.indexOf('    function maskText')),context);
for(const value of ['$ 1.234,56','US$52.31','USD 49,85','2.200.000 ARS','-$8,8M','€ 35.20','USDT 10.50']){
 const result=vm.runInContext('redact('+JSON.stringify(value)+')',context);
 assert.ok(!/\d/.test(result),value+' leaked: '+result);
 assert.ok(result.includes('••••'));
}
for(const value of ['24/11/2026','23% TNA','cuota 6/48','18 registros','Pago día 12'])
 assert.equal(vm.runInContext('redact('+JSON.stringify(value)+')',context),value);
console.log('PASS: 12 casos de importes, fechas, porcentajes y conteos.');
