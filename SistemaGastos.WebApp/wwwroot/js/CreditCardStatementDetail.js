(function () {
    const escape = value => String(value ?? '').replaceAll('&', '&amp;').replaceAll('<', '&lt;').replaceAll('>', '&gt;').replaceAll('"', '&quot;');
    window.renderCreditCardStatementDetail = function (detail, accruedArs = null) {
        if (!detail) return '';
        const money = new Intl.NumberFormat('es-AR', { style: 'currency', currency: detail.currency || 'ARS' });
        const ars = new Intl.NumberFormat('es-AR', { style: 'currency', currency: 'ARS' });
        const pct = value => new Intl.NumberFormat('es-AR', { maximumFractionDigits: 3 }).format(value || 0) + '%';
        const row = (label, value, extra = '') => `<div class="d-flex justify-content-between gap-2 ${extra}"><span>${label}</span><strong class="text-nowrap">${money.format(value || 0)}</strong></div>`;
        const hasDifference = Math.abs(detail.compositionDifference || 0) >= 0.005;
        return `<div class="cf-tc-financing small border rounded p-2 mt-2" aria-label="Composición del resumen">
            <div class="fw-semibold mb-2">${escape(detail.accountName)} · ${detail.isProjection ? 'Proyección' : 'Resumen guardado'} ${escape(detail.paymentYearMonth)} · ${escape(detail.currency)}</div>
            ${detail.closingDate ? `<div class="text-body-secondary mb-2">Cierre consolidado: ${escape(detail.closingDate)} · vencimiento: ${escape(detail.dueDate)}. Los consumos de este cierre ya están incluidos en el total.</div>` : ''}
            ${row('Impago anterior (' + escape(detail.currency) + ')', (detail.carriedPrincipal || 0) - (detail.convertedUsdPrincipal || 0))}
            ${detail.convertedUsdPrincipal ? row('USD impago ya convertido a ARS', detail.convertedUsdPrincipal) : ''}
            ${row('Consumos incluidos en este resumen', detail.purchases)}
            ${row('Interés de financiación incluido', (detail.interest || 0) - (detail.penaltyInterest || 0))}
            ${detail.penaltyInterest ? row('Interés punitorio incluido', detail.penaltyInterest) : ''}
            ${detail.convertedUsdInterest ? `<div class="text-body-secondary">Del interés anterior, ${money.format(detail.convertedUsdInterest)} corresponden a USD pesificados; ya están incluidos.</div>` : ''}
            ${row('IVA sobre intereses', detail.vat)}
            ${row('Sellos', detail.stampTax)}
            ${detail.additionalCharges ? row('Otros cargos / percepciones', detail.additionalCharges) : ''}
            ${row('Total del resumen antes de pagos', detail.grossTotal, 'border-top mt-2 pt-2')}
            ${row('Pagos aplicados (se restan)', detail.payments, 'text-success')}
            ${row('Saldo pendiente del resumen', detail.remaining, 'fw-semibold border-top mt-1 pt-1')}
            ${detail.isProjection ? `<div class="text-body-secondary mt-2">Este saldo simula los pagos y escenarios del calendario; todavía no son pagos reales.${detail.savedRemaining != null ? ' Pendiente guardado: ' + money.format(detail.savedRemaining) + '.' : ''}</div>` : ''}
            ${detail.minimumPayment != null ? `<div class="border-top mt-2 pt-2">${row(detail.minimumEstimatedPercentage != null ? 'Mínimo estimado del cierre' : 'Mínimo cargado manualmente', detail.minimumPayment)}${row('Mínimo pendiente después de pagos', detail.remainingMinimumPayment)}<div class="text-body-secondary">${detail.minimumEstimatedPercentage != null ? (detail.minimumBreakdown ? 'Estimación por componentes. ' : 'Estimación proporcional automática (≈ ' + pct(detail.minimumEstimatedPercentage) + '). ') + 'Reemplazala con el mínimo informado por el banco en Cuentas → Pago mínimo manual.' : 'Importe manual del resumen; no constituye un pago registrado.'}</div></div>` : ''}
            ${detail.minimumBreakdown ? `<details class="border-top mt-2 pt-2"><summary>Desglose del mínimo estimado</summary>${detail.minimumBreakdown.lines.map(line => row(escape(line.concept) + ' · ' + pct(line.percentage), line.amount)).join('')}${row('Mínimo base',detail.minimumBreakdown.regularMinimum)}${row('Excedente sobre límite de financiación',detail.minimumBreakdown.financingExcess)}${row('Complemento de excedente no cubierto por el mínimo base',detail.minimumBreakdown.excessTopUp)}${row('Mínimo calculado estimado',detail.minimumBreakdown.minimum)}${detail.minimumPayment!=null ? row('Mínimo guardado / informado',detail.minimumPayment):''}<p class="text-body-secondary mt-2">${escape(detail.minimumBreakdown.notice)}${detail.minimumBreakdown.estimatedComposition?' Distribución de consumos incompleta o ajustada al total capturado.':''}</p></details>` : ''}
            ${hasDifference ? `<div role="status" class="text-warning mt-2">Diferencia de composición: ${money.format(detail.compositionDifference)}. Requiere conciliar el resumen; no se incorpora como consumo.</div>` : '<div class="text-body-secondary mt-1">Impago + consumos + intereses + IVA + sellos + otros cargos − pagos = pendiente.</div>'}
            ${!detail.hasCapturedPurchases ? '<div class="text-warning mt-1">Resumen anterior sin composición capturada: desglose reconstruido, pendiente de conciliación.</div>' : ''}
            <details class="mt-2"><summary>Tasas, fechas y comparación con el módulo</summary>
                <div class="mt-1 text-body-secondary">TNA: ${pct(detail.annualRate)} · base diaria: TNA / 365. IVA: ${pct(detail.vatRate)} · sellos: ${pct(detail.stampRate)}.</div>
                ${detail.interestFrom && detail.interestThrough ? `<div>Período de financiación: ${escape(detail.interestFrom)} hasta ${escape(detail.interestThrough)} (sin incluir el último día), ${detail.interestDays} días. Los pagos reducen el saldo desde su fecha.</div>` : '<div>Sin período anterior disponible para reconstruir los días de financiación.</div>'}
                <div>Base de IVA: intereses ${money.format(detail.interest || 0)}. Base de sellos ARS sin pesificación adicional: ${money.format(detail.stampBase || 0)}.${detail.convertedUsdStampTax ? ' Sellos por USD pesificados: ' + money.format(detail.convertedUsdStampTax) + ', incluidos en el total de sellos.' : ''} Cada componente se redondea a centavos antes de sumarse.</div>
                ${(detail.usdConversions || []).map(x => `<div class="border-top mt-2 pt-2">USD pesificados al vencimiento ${escape(x.dueDate)}: USD ${escape(x.usdAmount)} × MEP ${ars.format(x.exchangeRate)} = ${ars.format(x.principalArs)}. Interés ${ars.format(x.interestArs)} + IVA ${ars.format(x.vatArs)} + sellos ${ars.format(x.stampArs)}. Estos importes ya integran las líneas de arriba.</div>`).join('')}
                ${detail.convertedUsdPrincipal && !detail.usdConversions?.length ? '<div class="text-warning">Falta el detalle histórico de cotización de la pesificación en este resumen.</div>' : ''}
                <div>Vencimiento: ${escape(detail.dueDate || 'sin fecha capturada')}. Cargos calculados con la configuración guardada; el banco puede liquidar bases y redondeos distintos.</div>
                ${detail.currentModulePurchases != null ? row('Consumos que muestra hoy el módulo', detail.currentModulePurchases, 'mt-2') : ''}
                ${detail.purchaseDifference != null ? row('Diferencia módulo − consumos del resumen', detail.purchaseDifference) : ''}
                <div class="text-body-secondary">El módulo es editable y puede representar otro ciclo. Esta diferencia se informa para conciliar; no se suma nuevamente al resumen guardado.</div>
                ${detail.currency === 'USD' && detail.cashPaymentsArs ? `<div>Débitos reales de pagos: ${ars.format(detail.cashPaymentsArs)} ARS. Los USD cancelados conservan su valor original y no se recalculan al MEP de hoy.</div>` : ''}
            </details>
            ${accruedArs != null ? `<div class="border-top mt-2 pt-2 text-body-secondary">Interés devengado hasta hoy para el siguiente resumen: ${ars.format(accruedArs)} ARS. Informativo; no se agrega al pendiente de arriba.</div>` : ''}
        </div>`;
    };
})();
