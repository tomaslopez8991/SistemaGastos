const fs=require('node:fs');const vm=require('node:vm');const assert=require('node:assert/strict');
const source=fs.readFileSync('SistemaGastos.WebApp/wwwroot/js/Todo.js','utf8');const context=vm.createContext({});
vm.runInContext(source.slice(0,source.indexOf('\n')),context);
for(const payload of ['<img src=x onerror=alert(1)>','<script>alert(1)</script>',"O'Connor & \"hola\""]){
 const output=vm.runInContext('taskText('+JSON.stringify(payload)+')',context);
 assert.ok(!/[<>]/.test(output));assert.ok(!output.includes('\"'));assert.ok(!output.includes("'"));
}
assert.equal(vm.runInContext('taskText("Préstamo José")',context),'Préstamo José');
console.log('PASS Task content is encoded as text while preserving accents');
