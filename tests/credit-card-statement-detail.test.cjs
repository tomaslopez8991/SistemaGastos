const fs = require('node:fs');
const vm = require('node:vm');
const assert = require('node:assert/strict');
const context = vm.createContext({ window: {}, Intl });
vm.runInContext(fs.readFileSync('SistemaGastos.WebApp/wwwroot/js/CreditCardStatementDetail.js', 'utf8'), context);
const detail = { accountName: 'VISA <1234>', currency: 'ARS', paymentYearMonth: '2026-11', hasCapturedPurchases: true,
 purchases: 2277782.51, currentModulePurchases: 2703995.28, purchaseDifference: 426212.77,
 carriedPrincipal: 5939854.10, convertedUsdPrincipal: 101031.42, interest: 385399.08, convertedUsdInterest: 6900.03,
 vat: 80933.81, stampTax: 104207.64, convertedUsdVat: 1449.01, convertedUsdStampTax: 1312.57, stampBase: 8574589.04,
 usdConversions: [{ dueDate: '2026-10-09', usdAmount: 65.49, exchangeRate: 1542.70, principalArs: 101031.42, interestArs: 6900.03, vatArs: 1449.01, stampArs: 1312.57 }], grossTotal: 8788177.14, remaining: 8788177.14,
 minimumPayment: 1138311.32, minimumEstimatedPercentage: 12.1777207264, remainingMinimumPayment: 1138311.32,
 annualRate: 77.9, vatRate: 21, stampRate: 1.2, interestFrom: '2026-10-09', interestThrough: '2026-11-10', interestDays: 32 };
const render = context.window.renderCreditCardStatementDetail;
const html = render(detail, 12345.67);
assert.match(html, /8\.788\.177,14/);
assert.match(html, /426\.212,77/);
assert.match(html, /77,9%/);
assert.match(html, /Mínimo estimado del cierre/);
assert.match(html, /1\.138\.311,32/);
assert.match(render({ ...detail, minimumEstimatedPercentage: null }), /Mínimo cargado manualmente/);
assert.match(html, /32 días/);
assert.match(html, /no se agrega al pendiente/);
assert.match(html, /ya están incluidos/);
assert.match(html, /1\.542,70/);
assert.match(html, /Cada componente se redondea a centavos/);
assert.doesNotMatch(html, /Falta el detalle histórico/);
assert.match(html, /VISA &lt;1234&gt;/);
assert.doesNotMatch(html, /VISA <1234>/);
console.log('PASS Statement detail renders exact native components, module difference and financing assumptions');
const projected = render({ ...detail, closingDate: '2026-10-29', dueDate: '2026-11-11', isProjection: true, savedRemaining: 9000000, compositionDifference: 1 });
assert.match(projected, /todavía no son pagos reales/);
assert.match(projected, /Cierre consolidado: 2026-10-29/);
assert.match(projected, /vencimiento: 2026-11-11/);
assert.match(projected, /9\.000\.000,00/);
assert.match(projected, /Requiere conciliar/);
console.log('PASS Simulated payments and composition mismatches remain distinct from saved debt');
if (process.argv.includes('--fixture')) fs.writeFileSync('.dotnet-codex/card-statement-fragment.html', html);
