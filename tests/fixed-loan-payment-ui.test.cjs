const fs=require('node:fs'),vm=require('node:vm'),assert=require('node:assert/strict');
const source=fs.readFileSync('SistemaGastos.WebApp/wwwroot/js/FixedExpense.js','utf8');
const start=source.indexOf('            if (expense.loan) {'),end=source.indexOf('            // Monto a mostrar',start);
const ctx=vm.createContext({expense:{id:54,active:true,loanInstallmentNumber:7,loan:{id:2,paidInstallments:6,remainingInstallments:42,payoffAmount:null}},actionsHtml:'',daysHtml:''});
vm.runInContext(source.slice(start,end),ctx);
assert.match(ctx.actionsHtml,/payFixedLoanInstallment\(54, 7\)/);assert.doesNotMatch(ctx.actionsHtml,/disabled/);
ctx.expense.loanInstallmentNumber=8;vm.runInContext(source.slice(start,end),ctx);assert.match(ctx.actionsHtml,/disabled/);
console.log('PASS Loan button enables the actual oldest unpaid installment and keeps later installments locked');
