(function () {
    const $container = $('#planning-container');
    if ($container.length === 0) return;

    const urlDailyBalances  = $container.data('url-daily-balances');
    const urlSetDayOverride = $container.data('url-set-day-override');
    const urlSetTcScenario  = $container.data('url-set-tc-scenario');
    const urlDismissCalendarItem = $container.data('url-dismiss-calendar-item');
    const urlRescheduleItem = $container.data('url-reschedule-item');
    const urlFixedPay              = $container.data('url-fixed-pay');
    const urlIncomeReceive         = $container.data('url-income-receive');
    const urlConfirmDay            = $container.data('url-confirm-day');
    const urlSettleLoan            = $container.data('url-settle-loan');
    const urlPersonRegisterPayment = $container.data('url-person-register-payment');
    const urlPayTc                 = $container.data('url-pay-tc');
    const urlPersonPaymentAccounts = $container.data('url-person-payment-accounts');
    const fmtCompact = new Intl.NumberFormat('es-AR', {
        style: 'currency', currency: 'ARS', notation: 'compact', maximumFractionDigits: 1
    });
    const fmtArs = new Intl.NumberFormat('es-AR', {
        style: 'currency', currency: 'ARS', minimumFractionDigits: 2
    });
    const todayLocalIso = () => {
        const now = new Date();
        const offset = now.getTimezoneOffset() * 60000;
        return new Date(now.getTime() - offset).toISOString().slice(0, 10);
    };

    const sourceLabels = {
        Planificado:   'Movimiento planificado',
        GastoFijo:     'Gasto fijo',
        IngresoFijo:   'Ingreso fijo',
        TarjetaCredito:'Tarjeta de crédito',
        Personas:      'A cobrar (persona)',
        Deuda:         'Deuda a pagar',
        InteresEstimado:'Cuentas y obligaciones',
        Presupuesto:   'Gasto presupuestado (proyección)',
        Transaccion:   'Transacción registrada'
    };

    let calendar = null;
    let referenceAccountId = null;
    let referenceAccountName = '';
    let monthRequestVersion = 0;
    let requestedMonthKey = null;
    const safeText = value => $('<span>').text(value || '').html();
    $('#cf-reference-account').on('change', function () {
        referenceAccountId = Number(this.value);
        if (calendar) {
            const date = calendar.getDate();
            loadMonth(date.getFullYear(), date.getMonth() + 1, true);
        }
    });
    let balancesByDate = {};
    let budgetsByDate = {};
    let navigatingFromSlider = false;
    let pendingValidRange = null;

    function isCompactViewport() {
        return window.matchMedia('(max-width: 767.98px)').matches;
    }

    // ── Panel lateral ─────────────────────────────────────────
    const $panel   = $('#cf-day-panel');
    const $overlay = $('#cf-panel-overlay');
    let currentPanelDate = null;
    let panelTrigger = null;

    function openPanel(day) {
        panelTrigger = document.activeElement;
        currentPanelDate = day;

        const dateObj = new Date(day.date + 'T00:00:00');
        const dateLabel = dateObj.toLocaleDateString('es-AR', {
            weekday: 'long', day: 'numeric', month: 'long', year: 'numeric'
        });

        $('#cf-panel-date-label').text(
            dateLabel.charAt(0).toUpperCase() + dateLabel.slice(1)
        );

        const $balLabel = $('#cf-panel-balance-label');
        if (day.balanceFmt) {
            const balClass = day.balance >= 0 ? 'text-success' : 'text-danger';
            $balLabel.removeClass('text-success text-danger').addClass(balClass)
                .text('Saldo proyectado · ' + referenceAccountName + ': ' + day.balanceFmt).show();
        } else {
            $balLabel.hide();
        }

        const details = $('#cf-account-details').empty();
        const dailyBudgets = budgetsByDate[day.date] || [];
        if (dailyBudgets.length) {
            details.append('<h4 class="h6 mt-3">Gasto presupuestado para este día</h4>');
            dailyBudgets.forEach(budget => {
                const row = $('<div class="border rounded p-2 mb-2 small">');
                $('<strong>').text(budget.categoryName + ': ' + fmtArs.format(budget.available)).appendTo(row);
                $('<div class="text-body-secondary">').text('Cuenta prevista: ' + (budget.fundingAccountName || 'Sin cuenta ARS disponible')).appendTo(row);
                $('<div class="text-body-secondary">').text('Restante mensual: ' + fmtArs.format(budget.remaining)
                    + ' · Consumido: ' + fmtArs.format(budget.spent)).appendTo(row);
                $('<div class="text-body-secondary">').text('Ya reservado en otros planes: ' + fmtArs.format(budget.committed)).appendTo(row);
                const progress = $('<div class="progress mt-2" role="progressbar" aria-valuemin="0" aria-valuemax="100" style="height:8px">')
                    .attr('aria-label', 'Consumo de ' + budget.categoryName).attr('aria-valuenow', budget.percentage);
                $('<div class="progress-bar bg-danger">').css('width', budget.percentage + '%').appendTo(progress);
                row.append(progress);
                $('<button type="button" class="btn btn-sm btn-outline-secondary mt-2">').text('Editar distribución')
                    .on('click', () => window.abrirModalPresupuesto?.(budget.id)).appendTo(row);
                details.append(row);
            });
            details.append('<p class="small text-body-secondary">Se descuenta del saldo proyectado de la cuenta de referencia asignada. No es un movimiento real; se redistribuye al registrar consumos sin duplicar planes existentes.</p>');
        }
        renderPanelItems(day);
        $panel.addClass('open');
        $overlay.addClass('open');
        $panel.attr('aria-hidden', 'false');
        document.body.classList.add('cf-panel-visible');
        window.requestAnimationFrame(() => $panel.trigger('focus'));
    }

    function closePanel() {
        $panel.removeClass('open');
        $overlay.removeClass('open');
        $panel.attr('aria-hidden', 'true');
        document.body.classList.remove('cf-panel-visible');
        currentPanelDate = null;
        if (panelTrigger && typeof panelTrigger.focus === 'function') {
            panelTrigger.focus();
        }
        panelTrigger = null;
    }

    function renderPanelItems(day) {
        const $body = $('#cf-panel-body');

        const movementItems = (day.items || []).filter(item => item.sourceType !== 'Presupuesto');
        if (movementItems.length === 0) {
            $body.html('<p class="text-body-secondary small mb-0 px-1">Sin movimientos para este día.</p>');
            return;
        }

        function renderItem(item) {
            if (item.tcComponents?.length) {
                const components = item.tcComponents;
                const ids = [...new Set(components.filter(x => x.sourceType === 'GastoFijo' && x.sourceId).map(x => x.sourceId))];
                const canPay = components.every(x => x.sourceType === 'GastoFijo' && x.sourceId);
                const distinctStatements = [...new Map(components.map(x => [x.tcAccountId + ':' + x.sourceId, x])).values()];
                const nativeLines = distinctStatements.map(x => `<div class="d-flex justify-content-between gap-3"><span>Saldo ${safeText(x.tcCurrency)}</span><strong>${new Intl.NumberFormat('es-AR', { style: 'currency', currency: x.tcCurrency }).format(x.tcNativeTotalAmount || 0)}</strong></div>`).join('');
                const rate = components.find(x => x.tcCurrency === 'USD')?.tcExchangeRate;
                return `<div class="cf-panel-item">
                    <div class="d-flex justify-content-between gap-2 flex-wrap"><strong>${safeText(item.description)}</strong><strong class="text-danger">${fmtArs.format(item.tcTotalAmount)} ARS</strong></div>
                    <div class="small text-body-secondary">Saldo pendiente conjunto${Math.abs(item.amount - item.tcTotalAmount) > 0.01 ? ' · previsto este día: ' + fmtArs.format(item.amount) : ''}</div>
                    ${item.isOverdue ? '<span class="badge text-bg-warning mt-2">Pendiente vencido · podés reprogramarlo</span>' : ''}
                    ${item.tcAutomaticMinimumProjection ? '<p class="small text-body-secondary mt-2">Desde el tercer mes se proyecta el mínimo al vencimiento.</p><button type="button" class="btn btn-sm btn-outline-primary open-credit-card-simulation">Simular otros pagos</button>' : `<button type="button" class="btn btn-sm btn-outline-primary mt-2 cf-tc-group-plan" data-tc-id="${item.tcAccountId}">Planificar ambas monedas</button>`}
                    <div class="d-flex gap-2 flex-wrap mt-2">${distinctStatements.filter(x => x.sourceType === 'GastoFijo' && x.sourceId).map(x => `<button type="button" class="btn btn-sm btn-outline-secondary cf-panel-edit-tc-statement" data-id="${x.sourceId}">Editar resumen ${safeText(x.tcCurrency)}</button>`).join('')}</div>
                    <details class="mt-2"><summary class="small">Ver desglose por moneda y planificación</summary>
                        <div class="small border rounded p-2 mt-2">${nativeLines}
                        <div class="text-body-secondary mt-1">USD × MEP ${fmtArs.format(rate)}. Conversión sin impuestos de tarjeta.</div></div>
                        ${components.map(renderItem).join('')}
                    </details>
                    ${canPay ? `<div class="d-flex gap-2 flex-wrap mt-2"><button type="button" class="btn btn-sm btn-outline-danger cf-tc-group-pay" data-tc-id="${item.tcAccountId}" data-ids="${ids.join(',')}" data-mep="${rate || 1}" data-amount="${item.tcTotalAmount}" data-editable="false">Pagar total en ARS</button>
                    <button type="button" class="btn btn-sm btn-outline-secondary cf-tc-group-pay" data-tc-id="${item.tcAccountId}" data-ids="${ids.join(',')}" data-mep="${rate || 1}" data-amount="${item.amount}" data-editable="true">Pagar otro monto</button></div>` : '<div class="small text-body-secondary mt-2">Estimación: el pago conjunto estará disponible al generarse los resúmenes.</div>'}
                </div>`;
            }
            const currencyBreakdown = item.tcCurrency ? `<details class="small mt-2"><summary>Importe original en ${safeText(item.tcCurrency)}</summary><div>Pendiente: ${new Intl.NumberFormat('es-AR', { style: 'currency', currency: item.tcCurrency }).format(item.tcNativeTotalAmount || 0)}${item.tcCurrency === 'USD' ? ' · MEP ' + fmtArs.format(item.tcExchangeRate) + ' · sin impuestos de tarjeta' : ''}</div></details>` : '';
            const cls  = item.isIncome ? 'text-success' : 'text-danger';
            const sign = item.isIncome ? '+' : '-';
            const typeLabel = item.isAutomaticPersonCollection
                ? sourceLabels.Personas
                : (sourceLabels[item.sourceType] || item.sourceType);
            const scenarioMode = item.tcProjectionMode || 'Total';
            const distributionStrategy = String(item.tcDistributionStrategy || 'Weekdays');
            const hasFinancing = Number(item.tcFinancedPrincipal || 0) > 0
                || Number(item.tcFinancingInterest || 0) > 0 || item.tcAccruedInterest != null;
            const financingBreakdown = item.tcStatementDetail && window.renderCreditCardStatementDetail
                ? window.renderCreditCardStatementDetail(item.tcStatementDetail, item.tcAccruedInterest)
                : hasFinancing ? `
                <div class="cf-tc-financing mt-2" aria-label="Desglose estimado de financiación">
                  <div class="d-flex justify-content-between"><span>Saldo anterior impago</span><strong>${fmtArs.format(item.tcFinancedPrincipal || 0)}</strong></div>
                  <div class="d-flex justify-content-between"><span>Consumos de este resumen</span><strong>${fmtArs.format(item.tcStatementPurchases || 0)}</strong></div>
                  <div class="d-flex justify-content-between"><span>Interés incorporado al resumen</span><strong>${fmtArs.format(item.tcFinancingInterest || 0)}</strong></div>
                  ${item.tcAccruedInterest != null ? `<div class="d-flex justify-content-between"><span>Interés devengado del saldo actual</span><strong>${fmtArs.format(item.tcAccruedInterest)}</strong></div>` : ''}
                  <div class="d-flex justify-content-between"><span>IVA sobre interés</span><strong>${fmtArs.format(item.tcFinancingVat || 0)}</strong></div>
                  <div class="d-flex justify-content-between"><span>Sellos estimados</span><strong>${fmtArs.format(item.tcFinancingStampTax || 0)}</strong></div>
                  <div class="d-flex justify-content-between border-top mt-1 pt-1"><span>Total del resumen estimado</span><strong>${fmtArs.format(item.tcStatementOriginalTotal || item.tcTotalAmount || 0)}</strong></div>
                  ${Number(item.tcPaidAmount || 0) > 0 ? `<div class="d-flex justify-content-between"><span>Pagos de este resumen</span><strong class="text-success">- ${fmtArs.format(item.tcPaidAmount)}</strong></div>` : ''}
                  <div class="d-flex justify-content-between"><span>Pendiente de este resumen</span><strong>${fmtArs.format(item.tcTotalAmount || 0)}</strong></div>
                  <small>Financiación estimada hasta el vencimiento, con pagos aplicados por fecha. El interés devengado del saldo actual corresponde al próximo resumen y no se suma nuevamente aquí. El importe definitivo lo determina el banco.</small>
                </div>` : '';
            const scenarioControls = item.tcAutomaticMinimumProjection ? '<p class="small text-body-secondary mt-2">Desde el tercer mes se proyecta el mínimo al vencimiento.</p><button type="button" class="btn btn-sm btn-outline-primary open-credit-card-simulation">Simular otros pagos</button>' : item.tcAccountId ? `
                <div class="cf-tc-scenario mt-2" data-tc-id="${item.tcAccountId}">
                  <div class="small fw-semibold mb-1">Importe a pagar</div>
                  <div class="btn-group btn-group-sm" role="group" aria-label="Importe de tarjeta">
                    <button type="button" class="btn btn-outline-secondary cf-tc-scenario-btn ${scenarioMode === 'Minimo' ? 'active' : ''}"
                            data-tc-id="${item.tcAccountId}" data-mode="1">Mínimo</button>
                    <button type="button" class="btn btn-outline-secondary cf-tc-scenario-btn ${scenarioMode === 'Personalizado' ? 'active' : ''}"
                            data-tc-id="${item.tcAccountId}" data-mode="2" data-current="${item.tcCustomAmount || ''}">Personalizado</button>
                    <button type="button" class="btn btn-outline-secondary cf-tc-scenario-btn ${scenarioMode === 'Total' ? 'active' : ''}"
                            data-tc-id="${item.tcAccountId}" data-mode="0">Total</button>
                  </div>
                  <label class="small fw-semibold mt-2 mb-1 d-block" for="cf-tc-distribution-${item.tcAccountId}">Distribuir saldo pendiente</label>
                  <select id="cf-tc-distribution-${item.tcAccountId}" class="form-select form-select-sm cf-tc-distribution-select"
                          data-tc-id="${item.tcAccountId}" aria-label="Distribución del saldo pendiente">
                    <option value="0" ${distributionStrategy === 'Daily' ? 'selected' : ''}>Todos los días restantes</option>
                    <option value="1" ${distributionStrategy === 'Weekdays' ? 'selected' : ''}>Solo lunes a viernes</option>
                    <option value="2" ${distributionStrategy === 'LumpSumBeforeDueDate' ? 'selected' : ''}>Pago único antes del vencimiento</option>
                    <option value="3" ${distributionStrategy === 'LumpSumBeforeClosingDate' ? 'selected' : ''}>Pago único antes del cierre</option>
                    <option value="4" ${distributionStrategy === 'LumpSumOnClosingDate' ? 'selected' : ''}>Pago único el día del cierre</option>
                  </select>
                  ${financingBreakdown}
                </div>` : '';

            let actions = '';
            if (item.sourceType === 'Deuda' && item.sourceId) {
                actions = `<div class="cf-panel-item-actions mt-2"><button type="button" class="btn btn-sm btn-outline-primary cf-edit-debt-plan" data-id="${item.sourceId}">Editar pago previsto</button><span class="small text-body-secondary d-block mt-2">Registrá la devolución realizada desde Deudas a pagar.</span></div>`;
            } else if (item.sourceType === 'Planificado' && item.sourceId) {
                const overrideBtn = item.isDistributed
                    ? `<button class="btn btn-xs btn-outline-secondary cf-panel-override"
                               data-id="${item.sourceId}" data-day="${item.day}"
                               data-amount="${item.amount}" title="Editar monto de este día">
                           <i class="fas fa-dollar-sign"></i>
                       </button>`
                    : '';
                const confirmLabel = item.isIncome ? 'Cobrar' : 'Pagar';
                const confirmCls   = item.isIncome ? 'btn-outline-success' : 'btn-outline-warning';
                actions = `
                <div class="cf-panel-item-actions d-flex gap-1 mt-2">
                    <button class="btn btn-xs ${confirmCls} cf-panel-confirm"
                            data-id="${item.sourceId}" data-day="${item.day}"
                            ${item.loan && item.loanInstallmentNumber !== item.loan.paidInstallments + 1 ? 'disabled title="Pagá primero la cuota pendiente más antigua"' : `title="${confirmLabel} este movimiento"`}>
                        <i class="fas fa-check me-1"></i>${confirmLabel}
                    </button>
                    <button class="btn btn-xs btn-outline-primary cf-panel-edit"
                            data-id="${item.sourceId}" title="Editar">
                        <i class="fas fa-pen"></i>
                    </button>
                    ${overrideBtn}
                    ${item.loan ? `<button class="btn btn-xs btn-outline-danger cf-panel-settle-loan"
                        data-loan-id="${item.loan.id}" data-currency="${safeText(item.loan.currency)}"
                        data-amount="${item.loan.payoffAmount ?? ''}" data-account="${safeText(item.fundingAccountName)}">Cancelar préstamo</button>` : `<button class="btn btn-xs btn-outline-danger cf-panel-delete"
                            data-id="${item.sourceId}" title="Eliminar">
                        <i class="fas fa-trash"></i>
                    </button>`}
                </div>`;
            } else if (item.sourceType === 'GastoFijo' && item.loan) {
                actions = `<div class="d-flex gap-1 mt-2"><button class="btn btn-xs btn-outline-success" ${item.loanInstallmentNumber !== item.loan.paidInstallments + 1 ? 'disabled' : ''} onclick="payFixedLoanInstallment(${item.sourceId}, ${item.loanInstallmentNumber})">Pagar cuota</button>
                    <button class="btn btn-xs btn-outline-primary" onclick="editExpense(${item.sourceId})">Editar préstamo</button>
                    <button class="btn btn-xs btn-outline-danger" onclick="settleFixedLoan(${item.loan.id}, ${item.loan.payoffAmount ?? 'null'})">Cancelar préstamo</button></div>`;
            } else if (item.sourceType === 'GastoFijo' && item.sourceId && item.tcAccountId) {
                // GastoFijo TC: tres botones de pago
                const minBtn = item.tcMinimumAmount > 0 && !item.tcIsRemainingBalance
                    ? `<button class="btn btn-xs btn-outline-warning cf-panel-tc-pay"
                               data-tc-id="${item.tcAccountId}" data-amount="${item.tcMinimumAmount}" data-label="Pagar mínimo">
                           <i class="fas fa-minus-circle me-1"></i>Mínimo
                       </button>`
                    : '';
                actions = `
                ${scenarioControls}
                <div class="cf-panel-item-actions d-flex gap-1 mt-2 flex-wrap">
                    <button class="btn btn-xs btn-outline-danger cf-panel-tc-pay"
                            data-tc-id="${item.tcAccountId}" data-fixed-expense-id="${item.sourceId}"
                            data-amount="${item.tcTotalAmount || item.amount}" data-label="Pagar total">
                        <i class="fas fa-credit-card me-1"></i>Total
                    </button>
                    ${minBtn}
                    <button class="btn btn-xs btn-outline-secondary cf-panel-tc-pay-custom"
                            data-tc-id="${item.tcAccountId}" data-fixed-expense-id="${item.sourceId}"
                            data-suggested="${item.amount}">
                        <i class="fas fa-pen me-1"></i>Personalizado
                    </button>
                    <button type="button" class="btn btn-xs btn-outline-primary cf-panel-edit-tc-statement" data-id="${item.sourceId}">Editar resumen</button>
                </div>`;
            } else if (item.sourceType === 'GastoFijo' && item.sourceId) {
                actions = `
                <div class="cf-panel-item-actions d-flex gap-1 mt-2">
                    <button type="button" class="btn btn-xs btn-outline-primary cf-panel-edit-fixed" data-kind="Expense" data-id="${item.sourceId}">Editar este mes</button>
                    <button class="btn btn-xs btn-outline-danger cf-panel-pay-fe"
                            data-id="${item.sourceId}" data-occurrence-date="${safeText(item.pendingOriginalDate || day.date)}" title="Registrar pago">
                        <i class="fas fa-check me-1"></i>Pagar
                    </button>
                </div>`;
            } else if (item.sourceType === 'IngresoFijo' && item.sourceId) {
                const amt = item.isDistributed ? item.amount : '';
                actions = `
                <div class="cf-panel-item-actions d-flex gap-1 mt-2">
                    <button type="button" class="btn btn-xs btn-outline-primary cf-panel-edit-fixed" data-kind="Income" data-id="${item.sourceId}">Editar este mes</button>
                    <button class="btn btn-xs btn-outline-success cf-panel-receive-fi"
                            data-id="${item.sourceId}" data-occurrence-date="${safeText(item.pendingOriginalDate || day.date)}" data-amount="${amt}"
                            data-person-collection="${item.isAutomaticPersonCollection ? 'true' : 'false'}"
                            title="Registrar cobro">
                        <i class="fas fa-check me-1"></i>Cobrar
                    </button>
                    <button class="btn btn-xs btn-outline-danger cf-panel-delete-fi"
                            data-id="${item.sourceId}" title="Eliminar este registro">
                        <i class="fas fa-trash"></i>
                    </button>
                </div>`;
            } else if (item.sourceType === 'TarjetaCredito' && item.tcAccountId) {
                const isCompletionPayment = item.description.startsWith('Completar TC');
                if (isCompletionPayment) {
                    actions = `
                    ${scenarioControls}
                    <div class="cf-panel-item-actions d-flex gap-1 mt-2 flex-wrap">
                        <button class="btn btn-xs btn-outline-success cf-panel-tc-pay"
                                data-tc-id="${item.tcAccountId}"
                                data-amount="${item.amount}"
                                data-label="Pagar cuota sugerida">
                            <i class="fas fa-check me-1"></i>Pagar
                        </button>
                        <button class="btn btn-xs btn-outline-secondary cf-panel-tc-pay-custom"
                                data-tc-id="${item.tcAccountId}"
                                data-suggested="${item.amount}">
                            <i class="fas fa-pen me-1"></i>Pagar otro monto
                        </button>
                    </div>`;
                } else {
                const minBtn = item.tcMinimumAmount > 0 && !item.tcIsRemainingBalance
                    ? `<button class="btn btn-xs btn-outline-warning cf-panel-tc-pay"
                               data-tc-id="${item.tcAccountId}"
                               data-amount="${item.tcMinimumAmount}"
                               data-label="Pago mínimo">
                           <i class="fas fa-minus-circle me-1"></i>Pagar mínimo
                       </button>`
                    : '';
                actions = `
                ${scenarioControls}
                <div class="cf-panel-item-actions d-flex gap-1 mt-2 flex-wrap">
                    ${minBtn}
                    <button class="btn btn-xs btn-outline-danger cf-panel-tc-pay-custom"
                            data-tc-id="${item.tcAccountId}"
                            data-suggested="${item.amount}">
                        <i class="fas fa-credit-card me-1"></i>Pagar otro monto
                    </button>
                </div>`;
                }
            } else if (item.sourceType === 'Personas' && item.sourceId) {
                const personName = item.description.replace(/^Cobro:\s*/, '');
                actions = `
                <div class="cf-panel-item-actions d-flex gap-1 mt-2">
                    <button class="btn btn-xs btn-outline-success cf-panel-collect-person"
                            data-id="${item.sourceId}"
                            data-name="${personName}"
                            data-collection-year-month="${(item.pendingOriginalDate || day.date).slice(0, 7)}"
                            data-amount="${item.amount}"
                            title="Registrar cobro">
                        <i class="fas fa-hand-holding-dollar me-1"></i>Cobrar
                    </button>
                </div>`;
            }

            if (item.isOverdue && !item.isRecorded && !item.tcAccountId
                && ['Planificado', 'GastoFijo', 'IngresoFijo', 'Personas'].includes(item.sourceType)) {
                // Avoid the old delete action, which deletes the full source/recurrence.
                actions = actions.replace(/<button[^>]*class="[^"]*cf-panel-delete(?:-fi)?"[^>]*>[\s\S]*?<\/button>/g, '');
                actions += `<button type="button" class="btn btn-xs btn-outline-danger mt-2 cf-panel-dismiss"
                    data-type="${safeText(item.sourceType)}" data-id="${item.sourceId}" data-date="${safeText(item.pendingOriginalDate || day.date)}">
                    <i class="fas fa-trash me-1"></i>Quitar del calendario</button>`;
            }

            let loanDetails = '';
            if (item.loan) {
                const loan = item.loan;
                const money = value => new Intl.NumberFormat('es-AR', { style: 'currency', currency: loan.currency }).format(value);
                loanDetails = `<div class="small mt-2 border rounded p-2">
                    <div>Capital original: <strong>${money(loan.originalPrincipal)}</strong></div>
                    <div>Cuotas: ${loan.paidInstallments} pagadas · ${loan.remainingInstallments} pendientes de ${loan.totalInstallments}</div>
                    <div>Suma de cuotas pendientes: <strong>${money(loan.scheduledRemainingAmount)}</strong></div>
                    <div>Cancelación: ${loan.payoffAmount != null ? money(loan.payoffAmount) + ' · cotización ' + safeText(loan.payoffQuoteDate?.slice(0, 10)) : 'solicitar importe actualizado al banco'}</div>
                    <div class="text-body-secondary">El capital restante no se deduce de la suma de cuotas. Al pagar una cuota, la cotización de cancelación queda pendiente de actualización.</div>
                </div>`;
            }
            return `<div class="cf-panel-item">
                <div class="d-flex justify-content-between align-items-start gap-2">
                    <div class="min-w-0">
                        <div class="cf-panel-item-desc">${safeText(item.description)}</div>
                        ${item.isOverdue ? '<span class="badge text-bg-warning mt-1">Pendiente vencido · no registrado como pago/cobro</span>' : item.isRecorded ? '<span class="badge text-bg-secondary mt-1">Movimiento registrado #' + item.sourceId + '</span>' : ''}
                        <small class="cf-panel-item-source">${typeLabel}</small>
                        <small class="text-body-secondary d-block">${safeText(item.fundingAccountName || 'Sin cuenta de referencia disponible')}${item.fundingAccountAssumed ? ' · cuenta supuesta' : ''}</small>
                        ${loanDetails}
                        ${currencyBreakdown}
                        ${actions}
                    </div>
                    <span class="${cls} fw-semibold text-nowrap">${sign} ${item.amountFmt}</span>
                </div>
            </div>`;
        }
        const rows = movementItems.map(renderItem).join('');

        $body.html(rows);
    }

    // Cerrar panel
    $('#cf-panel-close-btn').on('click', closePanel);
    $overlay.on('click', closePanel);
    $(document).on('keydown', function (event) {
        if (event.key === 'Escape' && $panel.hasClass('open')) closePanel();
    });

    $(document).on('click', '.cf-panel-edit-tc-statement', function () {
        const id = Number($(this).data('id'));
        closePanel();
        window.editExpense?.(id);
    });

    $(document).on('click', '.cf-panel-edit-fixed', function () {
        const date = new Date(currentPanelDate.date + 'T00:00:00');
        const kind = $(this).data('kind');
        const id = Number($(this).data('id'));
        closePanel();
        window[`edit${kind}`]?.(id, date.getFullYear(), date.getMonth() + 1);
    });

    $(document).on('click', '.cf-edit-debt-plan', function () {
        const id = Number($(this).data('id')); closePanel(); window.openDebtPlan?.(id);
    });

    // Editar desde panel
    $(document).on('click', '.cf-panel-edit', function () {
        const id = $(this).data('id');
        closePanel();
        if (window.abrirModalTmpTransaction) window.abrirModalTmpTransaction(id, null);
    });

    $(document).on('click', '.cf-panel-dismiss', async function () {
        const sourceType = $(this).data('type'), sourceID = Number($(this).data('id'));
        const [year, month, day] = String($(this).data('date')).split('-').map(Number);
        const confirmation = await Swal.fire({title:'¿Quitar este pendiente?',
            text:'Se quitará sólo de esta fecha del calendario. No se registrará un pago o cobro ni se borrarán los demás meses.',
            icon:'question',showCancelButton:true,confirmButtonText:'Sí, quitar',cancelButtonText:'Cancelar'});
        if (!confirmation.isConfirmed) return;
        try {
            const response = await $.ajax({url:urlDismissCalendarItem,type:'POST',contentType:'application/json',
                data:JSON.stringify({sourceType,sourceID,year,month,day}),
                headers:{'RequestVerificationToken':$('input[name="__RequestVerificationToken"]').val()}});
            if (!response.success) throw new Error(response.message || 'No se pudo quitar el pendiente.');
            closePanel();
            await Swal.fire({icon:'success',title:'Pendiente quitado',text:response.message});
            if (window.reloadCashflowCalendar) window.reloadCashflowCalendar();
        } catch(error) {
            await Swal.fire('Error',error.message || 'No se pudo quitar el pendiente.','error');
        }
    });

    // Eliminar desde panel
    $(document).on('click', '.cf-panel-delete', function () {
        const id = $(this).data('id');
        closePanel();
        if (window.eliminarTmpTransaction) window.eliminarTmpTransaction([id]);
    });

    // Elimina sólo el ingreso fijo/snapshot mensual seleccionado (por ejemplo,
    // una "Cuenta de ..." amarilla), no la persona ni sus consumos de origen.
    $(document).on('click', '.cf-panel-delete-fi', function () {
        const id = parseInt($(this).data('id'));
        closePanel();
        if (window.deleteIncome) window.deleteIncome(id);
    });

    // Editar monto del día (override distribución)
    $(document).on('click', '.cf-panel-override', function () {
        const txId    = parseInt($(this).data('id'));
        const day     = parseInt($(this).data('day'));
        const current = parseFloat($(this).data('amount')) || 0;
        const fmt     = new Intl.NumberFormat('es-AR', { style: 'currency', currency: 'ARS' });

        Swal.fire({
            title: `Monto del día ${day}`,
            html: `
                <div class="text-start">
                    <p class="text-muted small mb-2">Monto calculado: <strong>${fmt.format(current)}</strong></p>
                    <label class="form-label small fw-semibold">Nuevo monto</label>
                    <div class="input-group">
                        <span class="input-group-text">$</span>
                        <input id="swal-override-amount" type="number" step="0.01" min="0"
                               class="form-control text-end" value="${current.toFixed(2)}">
                    </div>
                    <div class="mt-2">
                        <a href="#" id="swal-clear-override" class="small text-muted">Restaurar automático</a>
                    </div>
                </div>`,
            showCancelButton: true,
            confirmButtonText: 'Guardar',
            cancelButtonText: 'Cancelar',
            didOpen: () => {
                document.getElementById('swal-clear-override').addEventListener('click', function (e) {
                    e.preventDefault();
                    document.getElementById('swal-override-amount').value = '';
                    Swal.clickConfirm();
                });
            },
            preConfirm: () => {
                const val = document.getElementById('swal-override-amount').value;
                return val === '' ? null : (parseFloat(val) || 0);
            }
        }).then(result => {
            if (!result.isConfirmed) return;
            const amount = result.value;  // null = clear override
            closePanel();
            $.ajax({
                url: urlSetDayOverride,
                type: 'POST',
                contentType: 'application/json',
                data: JSON.stringify({ TmpTransactionID: txId, Day: day, Amount: amount }),
                headers: { 'RequestVerificationToken': $('input[name="__RequestVerificationToken"]').val() },
                success: response => {
                    if (response.success) {
                        if (window.reloadCashflowCalendar) window.reloadCashflowCalendar();
                    } else {
                        Swal.fire('Error', response.message || 'No se pudo actualizar', 'error');
                    }
                }
            });
        });
    });

    // Confirmar movimiento planificado desde panel
    $(document).on('click', '.cf-panel-settle-loan', async function () {
        const loanId = Number($(this).data('loan-id'));
        const quoted = $(this).data('amount');
        const currency = $(this).data('currency');
        const account = $(this).data('account');
        closePanel();
        const result = await Swal.fire({
            title: 'Registrar cancelación del préstamo',
            html: `<p>Se debitará el importe de <strong>${safeText(account)}</strong> y se retirarán todas las cuotas pendientes. Confirmá el importe actualizado del banco en ${safeText(currency)}.</p>
                <label for="loan-settle-amount" class="form-label">Monto de cancelación</label>
                <input id="loan-settle-amount" class="form-control mb-3" type="number" min="0.01" step="0.01" value="${quoted || ''}">
                <label for="loan-settle-date" class="form-label">Fecha del pago</label>
                <input id="loan-settle-date" class="form-control" type="date" value="${todayLocalIso()}" max="${todayLocalIso()}">`,
            showCancelButton: true, confirmButtonText: 'Registrar cancelación', cancelButtonText: 'Volver',
            preConfirm: () => {
                const amount = Number(document.getElementById('loan-settle-amount').value);
                const date = document.getElementById('loan-settle-date').value;
                if (!(amount > 0) || !date || date > todayLocalIso()) {
                    Swal.showValidationMessage('Revisá el monto y la fecha del pago.'); return false;
                }
                return { LoanID: loanId, Amount: amount, PaymentDate: date };
            }
        });
        if (!result.isConfirmed) return;
        $.ajax({ url: urlSettleLoan, type: 'POST', contentType: 'application/json', data: JSON.stringify(result.value),
            headers: { 'RequestVerificationToken': $('input[name="__RequestVerificationToken"]').val() },
            success: response => {
                if (!response.success) return Swal.fire('Error', response.message || 'No se pudo cancelar el préstamo', 'error');
                Swal.fire('Cancelación registrada', response.message, 'success');
                window.reloadCashflowCalendar?.(); window.reloadCashflowBalances?.();
            },
            error: xhr => Swal.fire('Error', xhr.responseJSON?.errors?.join(', ') || xhr.responseJSON?.message || 'No se pudo registrar la cancelación', 'error')
        });
    });

    $(document).on('click', '.cf-panel-confirm', function () {
        const id  = parseInt($(this).data('id'));
        const day = parseInt($(this).data('day'));
        const label = $(this).text().trim();
        closePanel();
        Swal.fire({
            title: `¿${label} este movimiento?`,
            text: 'Se registrará como transacción real en la cuenta.',
            icon: 'question',
            showCancelButton: true,
            confirmButtonText: `Sí, ${label.toLowerCase()}`,
            cancelButtonText: 'Cancelar',
            confirmButtonColor: label === 'Cobrar' ? '#198754' : '#fd7e14'
        }).then(result => {
            if (!result.isConfirmed) return;
            $.ajax({
                url: urlConfirmDay,
                type: 'POST',
                contentType: 'application/json',
                data: JSON.stringify({ ID: id, Day: day }),
                headers: { 'RequestVerificationToken': $('input[name="__RequestVerificationToken"]').val() },
                success: response => {
                    if (response.success) {
                        Swal.fire({ toast: true, position: 'top-end', icon: 'success', title: response.message || 'Movimiento confirmado', showConfirmButton: false, timer: 2500 });
                        if (window.reloadCashflowCalendar) window.reloadCashflowCalendar();
                        if (window.reloadCashflowBalances) window.reloadCashflowBalances();
                    } else {
                        Swal.fire('Error', response.message || 'No se pudo confirmar el movimiento', 'error');
                    }
                }
            });
        });
    });

    // Pagar gasto fijo desde panel
    $(document).on('click', '.cf-panel-pay-fe', function () {
        const id = parseInt($(this).data('id'));
        const occurrenceDate = $(this).data('occurrenceDate');
        closePanel();
        Swal.fire({
            title: '¿Registrar pago?',
            text: 'Se registrará el pago de este gasto fijo.',
            icon: 'question',
            showCancelButton: true,
            confirmButtonText: 'Sí, pagar',
            cancelButtonText: 'Cancelar',
            confirmButtonColor: '#dc3545'
        }).then(result => {
            if (!result.isConfirmed) return;
            $.ajax({
                url: urlFixedPay,
                type: 'POST',
                contentType: 'application/json',
                data: JSON.stringify({id, occurrenceDate}),
                headers: { 'RequestVerificationToken': $('input[name="__RequestVerificationToken"]').val() },
                success: response => {
                    if (response.success) {
                        Swal.fire({ toast: true, position: 'top-end', icon: 'success', title: response.message || 'Pago registrado', showConfirmButton: false, timer: 2500 });
                        if (window.reloadCashflowCalendar) window.reloadCashflowCalendar();
                        if (window.reloadCashflowBalances) window.reloadCashflowBalances();
                    } else {
                        Swal.fire('Error', response.message || 'No se pudo registrar el pago', 'error');
                    }
                }
            });
        });
    });

    // Cobrar ingreso fijo desde panel
    $(document).on('click', '.cf-panel-receive-fi', async function () {
        const id = parseInt($(this).data('id'));
        const occurrenceDate = $(this).data('occurrenceDate');
        const rawAmt = $(this).data('amount');
        const amount = rawAmt !== '' && rawAmt != null ? parseFloat(rawAmt) : null;
        const isPersonCollection = String($(this).data('person-collection')).toLowerCase() === 'true';
        const receiptDay = currentPanelDate?.day || null;
        closePanel();

        let accountSelector = '';
        if (isPersonCollection) {
            try {
                const res = await fetch(urlPersonPaymentAccounts, { credentials: 'same-origin' });
                if (!res.ok) throw new Error(`HTTP ${res.status}`);
                const json = await res.json();
                const accounts = json.data || [];
                if (!accounts.length) {
                    Swal.fire('Sin cuentas', 'No hay cuentas disponibles para acreditar el cobro.', 'warning');
                    return;
                }
                accountSelector = `<div class="text-start mt-3">
                    <label class="form-label small fw-semibold">Acreditar en cuenta</label>
                    <select id="cf-fi-receipt-account" class="form-select">
                        ${accounts.map(a => `<option value="${a.id}">${safeText(a.name)} (${safeText(a.currency)})</option>`).join('')}
                    </select>
                </div>`;
            } catch {
                Swal.fire('Error', 'No se pudieron cargar las cuentas disponibles para acreditar el cobro.', 'error');
                return;
            }
        }

        Swal.fire({
            title: '¿Registrar cobro?',
            html: isPersonCollection
                ? `Se registrará el ingreso en la cuenta seleccionada.${accountSelector}`
                : 'Se registrará el ingreso en la cuenta asociada.',
            icon: 'question',
            showCancelButton: true,
            confirmButtonText: 'Sí, cobrar',
            cancelButtonText: 'Cancelar',
            confirmButtonColor: '#198754',
            preConfirm: () => isPersonCollection
                ? parseInt(document.getElementById('cf-fi-receipt-account').value) || null
                : null
        }).then(result => {
            if (!result.isConfirmed) return;
            $.ajax({
                url: urlIncomeReceive,
                type: 'POST',
                contentType: 'application/json',
                data: JSON.stringify({ id, amount, accountID: result.value, day: receiptDay, occurrenceDate }),
                headers: { 'RequestVerificationToken': $('input[name="__RequestVerificationToken"]').val() },
                success: response => {
                    if (response.success) {
                        Swal.fire({ toast: true, position: 'top-end', icon: 'success', title: response.message || 'Cobro registrado', showConfirmButton: false, timer: 2500 });
                        if (window.reloadCashflowCalendar) window.reloadCashflowCalendar();
                        if (window.reloadCashflowBalances) window.reloadCashflowBalances();
                    } else {
                        Swal.fire('Error', response.message || 'No se pudo registrar el cobro', 'error');
                    }
                },
                error: xhr => {
                    const message = xhr.responseJSON?.message || 'No se pudo registrar el cobro.';
                    Swal.fire('Error', message, 'error');
                }
            });
        });
    });

    // Cobrar persona desde panel
    $(document).on('click', '.cf-panel-collect-person', async function () {
        const personId   = parseInt($(this).data('id'));
        const collectionYearMonth = $(this).data('collectionYearMonth');
        const personName = $(this).data('name');
        const netOwed    = parseFloat($(this).data('amount'));
        closePanel();

        let accounts = [];
        try {
            const res  = await fetch(urlPersonPaymentAccounts, { credentials: 'same-origin' });
            if (!res.ok) throw new Error(`HTTP ${res.status}`);
            const json = await res.json();
            accounts   = (json.data || []).filter(a => !fixedExpenseIds || a.currency === 'ARS');
        } catch {
            Swal.fire('Error', 'No se pudieron cargar las cuentas disponibles para acreditar el cobro.', 'error');
            return;
        }

        if (!accounts.length) {
            Swal.fire('Sin cuentas', 'No hay cuentas disponibles para acreditar el cobro.', 'warning');
            return;
        }

        const fmt = new Intl.NumberFormat('es-AR', { style: 'currency', currency: 'ARS' });
        const accountOptions = accounts.map(a => `<option value="${a.id}">${safeText(a.name)} (${safeText(a.currency)})</option>`).join('');

        const { value: formValues, isConfirmed } = await Swal.fire({
            title: `Cobrar a ${personName}`,
            html: `<div class="text-start">
                <div class="mb-3">
                    <label class="form-label small fw-semibold">Monto a cobrar</label>
                    <div class="input-group">
                        <span class="input-group-text">$</span>
                        <input id="cf-collect-amount" type="number" step="0.01"
                               class="form-control text-end fw-bold"
                               value="${netOwed.toFixed(2)}" min="0.01" />
                    </div>
                    <small class="text-muted">Saldo neto: <strong>${fmt.format(netOwed)}</strong></small>
                </div>
                <div class="mb-2">
                    <label class="form-label small fw-semibold">Acreditar en cuenta</label>
                    <select id="cf-collect-account" class="form-select">${accountOptions}</select>
                </div>
            </div>`,
            showCancelButton: true,
            confirmButtonText: '<i class="fas fa-check me-1"></i>Confirmar cobro',
            confirmButtonColor: '#198754',
            cancelButtonText: 'Cancelar',
            preConfirm: () => ({
                amount:    parseFloat(document.getElementById('cf-collect-amount').value) || 0,
                accountId: parseInt(document.getElementById('cf-collect-account').value) || 0
            })
        });

        if (!isConfirmed || !formValues || formValues.amount <= 0) return;

        $.ajax({
            url: urlPersonRegisterPayment,
            type: 'POST',
            contentType: 'application/json',
            data: JSON.stringify({ personID: personId, accountID: formValues.accountId, amount: formValues.amount, collectionYearMonth }),
            headers: { 'RequestVerificationToken': $('input[name="__RequestVerificationToken"]').val() },
            success: response => {
                if (response.success) {
                    Swal.fire({ toast: true, position: 'top-end', icon: 'success', title: 'Cobro registrado', showConfirmButton: false, timer: 2500 });
                    if (window.reloadCashflowCalendar) window.reloadCashflowCalendar();
                    if (window.reloadCashflowBalances) window.reloadCashflowBalances();
                    if (window.cargarCuentas) window.cargarCuentas();
                } else {
                    Swal.fire('Error', response.message || 'No se pudo registrar el cobro', 'error');
                }
            },
            error: xhr => {
                const message = xhr.responseJSON?.message || 'No se pudo registrar el cobro.';
                Swal.fire('Error', message, 'error');
            }
        });
    });

    function saveTcScenario(tcId, mode, customAmount, distributionStrategy, date, applyToGroup = false) {
        return $.ajax({
            url: urlSetTcScenario,
            type: 'POST',
            contentType: 'application/json',
            data: JSON.stringify({
                accountID: tcId,
                year: date.getFullYear(),
                month: date.getMonth() + 1,
                mode,
                customAmount,
                distributionStrategy,
                applyToGroup
            }),
            headers: { 'RequestVerificationToken': $('input[name="__RequestVerificationToken"]').val() }
        });
    }

    $(document).on('click', '.cf-tc-group-plan', async function () {
        const tcId = Number($(this).data('tc-id'));
        const date = new Date((currentPanelDate?.date || todayLocalIso()) + 'T00:00:00');
        const group = currentPanelDate?.items?.find(x => x.tcAccountId === tcId && x.tcComponents?.length);
        const strategies = ['Daily', 'Weekdays', 'LumpSumBeforeDueDate', 'LumpSumBeforeClosingDate', 'LumpSumOnClosingDate'];
        const strategy = Math.max(0, strategies.indexOf(group?.tcComponents[0]?.tcDistributionStrategy || 'Weekdays'));
        const result = await Swal.fire({
            title: 'Planificar tarjeta multimoneda',
            html: `<div class="text-start"><label for="cf-group-mode" class="form-label">Importe para ambas monedas</label>
                <select id="cf-group-mode" class="form-select mb-3"><option value="0">Total de ARS y USD</option><option value="1">Mínimo de cada moneda</option></select>
                <label for="cf-group-strategy" class="form-label">Cuándo proyectar el pago</label><select id="cf-group-strategy" class="form-select">
                <option value="0">Todos los días restantes</option><option value="1">Solo lunes a viernes</option><option value="2">Antes del vencimiento</option><option value="3">Antes del cierre</option><option value="4">El día del cierre</option></select>
                <p class="small text-body-secondary mt-2">Se aplica a ambos saldos de la tarjeta para este mes. Los importes personalizados se pueden ajustar por moneda en el desglose.</p></div>`,
            showCancelButton: true, confirmButtonText: 'Aplicar a ambas', cancelButtonText: 'Cancelar',
            didOpen: () => { document.getElementById('cf-group-strategy').value = String(strategy); },
            preConfirm: () => ({ mode: Number(document.getElementById('cf-group-mode').value), strategy: Number(document.getElementById('cf-group-strategy').value) })
        });
        if (!result.isConfirmed) return;
        try {
            const response = await saveTcScenario(tcId, result.value.mode, null, result.value.strategy, date, true);
            if (!response.success) throw new Error(response.message || 'No se pudo actualizar la tarjeta.');
            closePanel(); window.reloadCashflowCalendar?.(); window.reloadCashflowBalances?.();
        } catch (error) { Swal.fire('Error', error.responseJSON?.message || error.message, 'error'); }
    });

    // Cambiar el importe base del escenario de tarjeta.
    $(document).on('click', '.cf-tc-scenario-btn', async function () {
        const tcId = parseInt($(this).data('tc-id'));
        const mode = parseInt($(this).data('mode'));
        const date = new Date((currentPanelDate?.date || new Date().toISOString().slice(0, 10)) + 'T00:00:00');
        const distributionStrategy = parseInt($(this).closest('.cf-tc-scenario').find('.cf-tc-distribution-select').val());
        let customAmount = null;

        if (mode === 2) {
            const result = await Swal.fire({
                title: 'Monto personalizado',
                input: 'number',
                inputValue: $(this).data('current') || '',
                inputAttributes: { min: '0.01', step: '0.01' },
                showCancelButton: true,
                confirmButtonText: 'Aplicar escenario',
                cancelButtonText: 'Cancelar',
                inputValidator: value => (!value || parseFloat(value) <= 0) ? 'Ingresá un monto mayor a cero.' : null
            });
            if (!result.isConfirmed) return;
            customAmount = parseFloat(result.value);
        }

        try {
            const response = await saveTcScenario(tcId, mode, customAmount, distributionStrategy, date);
            if (!response.success) throw new Error(response.message || 'No se pudo actualizar el escenario.');
            closePanel();
            window.reloadCashflowCalendar?.();
            window.reloadCashflowBalances?.();
        } catch (error) {
            Swal.fire('Error', error.responseJSON?.message || error.message || 'No se pudo actualizar el escenario.', 'error');
        }
    });

    $(document).on('change', '.cf-tc-distribution-select', async function () {
        const $scenario = $(this).closest('.cf-tc-scenario');
        const tcId = parseInt($(this).data('tc-id'));
        const $activeMode = $scenario.find('.cf-tc-scenario-btn.active');
        const mode = parseInt($activeMode.data('mode') ?? 0);
        const customAmount = mode === 2 ? (parseFloat($activeMode.data('current')) || null) : null;
        const distributionStrategy = parseInt($(this).val());
        const date = new Date((currentPanelDate?.date || new Date().toISOString().slice(0, 10)) + 'T00:00:00');

        try {
            const response = await saveTcScenario(tcId, mode, customAmount, distributionStrategy, date);
            if (!response.success) throw new Error(response.message || 'No se pudo actualizar la distribución.');
            closePanel();
            window.reloadCashflowCalendar?.();
            window.reloadCashflowBalances?.();
        } catch (error) {
            Swal.fire('Error', error.responseJSON?.message || error.message || 'No se pudo actualizar la distribución.', 'error');
        }
    });

    $(document).on('click', '.cf-panel-tc-pay', async function () {
        const tcId  = parseInt($(this).data('tc-id'));
        const amount = parseFloat($(this).data('amount'));
        const label  = $(this).data('label') || 'Pago';
        const fixedExpenseId = parseInt($(this).data('fixed-expense-id')) || null;
        const paymentDate = currentPanelDate?.date || todayLocalIso();
        closePanel();
        await openTcPayModal(tcId, amount, label, false, fixedExpenseId, paymentDate);
    });

    // Pagar otro monto TC (monto editable)
    $(document).on('click', '.cf-panel-tc-pay-custom', async function () {
        const tcId     = parseInt($(this).data('tc-id'));
        const suggested = parseFloat($(this).data('suggested')) || 0;
        const fixedExpenseId = parseInt($(this).data('fixed-expense-id')) || null;
        const paymentDate = currentPanelDate?.date || todayLocalIso();
        closePanel();
        await openTcPayModal(tcId, suggested, 'Pagar otro monto', true, fixedExpenseId, paymentDate);
    });

    $(document).on('click', '.cf-tc-group-pay', async function () {
        const ids = String($(this).attr('data-ids')).split(',').map(Number).filter(Number.isInteger);
        const tcId = Number($(this).data('tc-id'));
        const amount = Number($(this).data('amount'));
        const editable = String($(this).attr('data-editable')) === 'true';
        const mepRate = Number($(this).attr('data-mep'));
        const date = currentPanelDate?.date || todayLocalIso();
        closePanel();
        await openTcPayModal(tcId, amount, editable ? 'Pago parcial de tarjeta' : 'Pago total de tarjeta', editable, null, date, ids, mepRate);
    });

    async function openTcPayModal(tcId, amount, label, editable = false, fixedExpenseId = null, paymentDate = null, fixedExpenseIds = null, mepRate = null) {
        let accounts = [];
        try {
            const res  = await fetch(urlPersonPaymentAccounts);
            const json = await res.json();
            accounts   = (json.data || []).filter(a => !fixedExpenseIds || a.currency === 'ARS');
        } catch {}

        if (!accounts.length) {
            Swal.fire('Sin cuentas', 'No hay cuentas disponibles para debitar el pago.', 'warning');
            return;
        }

        const fmt = new Intl.NumberFormat('es-AR', { style: 'currency', currency: 'ARS' });
        const accountOptions = accounts.map(a => `<option value="${a.id}">${safeText(a.name)} (${safeText(a.currency)})</option>`).join('');
        const maxPaymentDate = todayLocalIso();
        // Los vencimientos proyectados suelen estar en un mes futuro, pero el pago
        // que se registra es real y no puede llevar una fecha posterior a hoy.
        const requestedPaymentDate = paymentDate || maxPaymentDate;
        const defaultPaymentDate = requestedPaymentDate > maxPaymentDate
            ? maxPaymentDate
            : requestedPaymentDate;
        const amountInput = editable
            ? `<input id="cf-tc-amount" type="number" step="0.01" min="0.01"
                      class="form-control text-end fw-bold" value="${amount.toFixed(2)}" />`
            : `<div class="form-control-plaintext fw-bold text-danger">${fmt.format(amount)}</div>
               <input type="hidden" id="cf-tc-amount" value="${amount.toFixed(2)}" />`;

        const { value: formValues, isConfirmed } = await Swal.fire({
            title: label,
            html: `<div class="text-start">
                ${fixedExpenseIds ? '<p class="small text-body-secondary">Pago conjunto en ARS: primero se cancela el saldo en pesos y luego el saldo en dólares al MEP vigente, sin recargo impositivo. Podés ver los pagos separados por moneda en el historial. El débito puede ser menor por el redondeo a centavos de USD.</p>' : ''}
                <div class="mb-3">
                    <label class="form-label small fw-semibold">Monto a pagar en ARS</label>
                    ${amountInput}
                </div>
                <div class="mb-2">
                    <label class="form-label small fw-semibold">Débitar de cuenta</label>
                    <select id="cf-tc-account" class="form-select">${accountOptions}</select>
                </div>
                <div class="mt-3">
                    <label class="form-label small fw-semibold">Fecha del pago</label>
                    <input id="cf-tc-payment-date" type="date" class="form-control"
                           value="${defaultPaymentDate}" max="${maxPaymentDate}" />
                </div>
            </div>`,
            showCancelButton: true,
            confirmButtonText: '<i class="fas fa-check me-1"></i>Confirmar pago',
            confirmButtonColor: '#dc3545',
            cancelButtonText: 'Cancelar',
            preConfirm: () => {
                const paymentDate = document.getElementById('cf-tc-payment-date').value;
                if (!paymentDate) {
                    Swal.showValidationMessage('Seleccioná la fecha real del pago.');
                    return false;
                }
                if (paymentDate > maxPaymentDate) {
                    Swal.showValidationMessage('La fecha del pago no puede ser futura.');
                    return false;
                }
                return {
                    amount: parseFloat(document.getElementById('cf-tc-amount').value) || 0,
                    accountId: parseInt(document.getElementById('cf-tc-account').value) || 0,
                    paymentDate
                };
            }
        });

        if (!isConfirmed || !formValues || formValues.amount <= 0) return;

        $.ajax({
            url: urlPayTc,
            type: 'POST',
            contentType: 'application/json',
            data: JSON.stringify({
                tcAccountId: tcId,
                sourceAccountId: formValues.accountId,
                amount: formValues.amount,
                paymentDate: formValues.paymentDate,
                fixedExpenseId,
                fixedExpenseIds,
                mepRate
            }),
            headers: { 'RequestVerificationToken': $('input[name="__RequestVerificationToken"]').val() },
            success: response => {
                if (response.success) {
                    Swal.fire({ toast: true, position: 'top-end', icon: 'success', title: response.message || 'Pago registrado', showConfirmButton: false, timer: 2500 });
                    if (window.reloadCashflowCalendar) window.reloadCashflowCalendar();
                    if (window.reloadCashflowBalances) window.reloadCashflowBalances();
                    if (window.cargarCuentas) window.cargarCuentas();
                } else {
                    Swal.fire('Error', response.message || 'No se pudo registrar el pago', 'error');
                }
            },
            error: xhr => {
                const message = xhr.responseJSON?.message || 'No se pudo registrar el pago en el servidor';
                Swal.fire('Error', message, 'error');
            }
        });
    }

    // Agregar en el día del panel
    $('#cf-panel-add-btn').on('click', function () {
        const date = currentPanelDate ? currentPanelDate.date : null;
        closePanel();
        if (window.abrirModalTmpTransaction) window.abrirModalTmpTransaction(null, date);
    });

    // ── Inicializar calendario ────────────────────────────────
    $(document).ready(function () {
        initCalendar();
    });

    // Reparar dimensiones cuando el tab de Movimientos vuelve a ser visible
    $(document).on('shown.bs.tab', '#planificados-tab', function () {
        if (calendar) calendar.updateSize();
    });

    $('#projectionTodayBtn').on('click', function () {
        if (calendar) calendar.today();
    });

    // Permitir que TmpTransaction.js navegue el calendario al mes activo del slider
    window.cashflowCalendarResize = function () { calendar?.updateSize(); };

    window.cashflowCalendarGotoMonth = function (year, month) {
        if (!calendar) return;
        navigatingFromSlider = true;
        calendar.gotoDate(new Date(year, month - 1, 1));
    };

    // Restringir navegación del calendario al rango del slider
    window.cashflowCalendarSetValidRange = function (start, end) {
        if (calendar) {
            calendar.setOption('validRange', { start, end });
        } else {
            pendingValidRange = { start, end };
        }
    };

    // Recargar el mes visible tras guardar/eliminar/confirmar
    window.reloadCashflowCalendar = function () {
        if (!calendar) return;
        const view = calendar.view;
        const mid = new Date(view.currentStart.getFullYear(), view.currentStart.getMonth(), 15);
        loadMonth(mid.getFullYear(), mid.getMonth() + 1, true);
    };

    function initCalendar() {
        const el = document.getElementById('financialCalendar');
        if (!el) return;

        calendar = new FullCalendar.Calendar(el, {
            initialView: 'dayGridMonth',
            locale: 'es',
            firstDay: 1,
            height: isCompactViewport() ? 820 : 1000,
            fixedWeekCount: true,
            expandRows: true,
            headerToolbar: { left: 'prev,next', center: 'title', right: '' },
            dayHeaderFormat: isCompactViewport() ? { weekday: 'narrow' } : { weekday: 'short' },
            dayMaxEvents: true,
            moreLinkText: count => `+${count} más`,
            eventDisplay: 'block',
            editable: true,
            eventDurationEditable: false,
            eventStartEditable: true,
            datesSet: function (info) {
                const mid = new Date(info.view.currentStart.getFullYear(), info.view.currentStart.getMonth(), 15);
                const year  = mid.getFullYear();
                const month = mid.getMonth() + 1;

                $('#projection-calendar-status').text(info.view.title);

                loadMonth(year, month);

                // Sincronizar slider (solo si no fue disparado por el slider)
                if (!navigatingFromSlider) {
                    const key = `${year}-${String(month).padStart(2, '0')}`;
                    if (window.selectPlanningMonth) window.selectPlanningMonth(key);
                }
                navigatingFromSlider = false;
            },
            eventClick: function (info) {
                const day = balancesByDate[info.event.startStr];
                if (day) openPanel(day);
            },
            eventAllow: function (dropInfo, draggedEvent) {
                const item = draggedEvent.extendedProps.item;
                if (!item?.canReschedule) return false;
                const original = draggedEvent.start;
                return original
                    && original.getFullYear() === dropInfo.start.getFullYear()
                    && original.getMonth() === dropInfo.start.getMonth();
            },
            eventDrop: async function (info) {
                const item = info.event.extendedProps.item;
                if (!item?.canReschedule) {
                    info.revert();
                    return;
                }

                const targetDate = info.event.start;
                const confirmation = await Swal.fire({
                    title: 'Mover movimiento',
                    text: `¿Reprogramar para el día ${targetDate.getDate()}? El cambio se aplicará sólo a este mes.`,
                    icon: 'question',
                    showCancelButton: true,
                    confirmButtonText: 'Mover',
                    cancelButtonText: 'Cancelar'
                });
                if (!confirmation.isConfirmed) {
                    info.revert();
                    return;
                }

                try {
                    const response = await $.ajax({
                        url: urlRescheduleItem,
                        type: 'POST',
                        contentType: 'application/json',
                        data: JSON.stringify({
                            sourceType: item.scheduleSourceType,
                            sourceID: item.scheduleSourceId,
                            year: targetDate.getFullYear(),
                            month: targetDate.getMonth() + 1,
                            originalDay: item.scheduleOriginalDay,
                            targetDay: targetDate.getDate(),
                            isDistributed: item.isDistributed,
                            applyToGroup: !!item.tcComponents?.length
                        }),
                        headers: { 'RequestVerificationToken': $('input[name="__RequestVerificationToken"]').val() }
                    });
                    if (!response.success) throw new Error(response.message || 'No se pudo mover el movimiento.');
                    closePanel();
                    window.cargarGastosFijos?.(targetDate.getFullYear(), targetDate.getMonth() + 1);
                    window.cargarIngresosFijos?.(targetDate.getFullYear(), targetDate.getMonth() + 1);
                    window.reloadCashflowCalendar?.();
                    window.reloadCashflowBalances?.();
                    Swal.fire({ toast: true, position: 'top-end', icon: 'success', title: 'Movimiento reprogramado', showConfirmButton: false, timer: 2200 });
                } catch (error) {
                    info.revert();
                    Swal.fire('Error', error.responseJSON?.message || error.message || 'No se pudo mover el movimiento.', 'error');
                }
            },
            dateClick: function (info) {
                const day = balancesByDate[info.dateStr];
                if (day && day.items.length > 0) {
                    openPanel(day);
                } else if (day) {
                    // Día sin items: abrir directo para agregar
                    if (window.abrirModalTmpTransaction) window.abrirModalTmpTransaction(null, info.dateStr);
                }
            }
        });

        calendar.render();

        let resizeTimer = null;
        $(window).on('resize.projectionCalendar', function () {
            clearTimeout(resizeTimer);
            resizeTimer = setTimeout(function () {
                if (!calendar) return;
                calendar.setOption('dayHeaderFormat', isCompactViewport() ? { weekday: 'narrow' } : { weekday: 'short' });
                calendar.setOption('height', isCompactViewport() ? 820 : 1000);
                calendar.updateSize();
            }, 150);
        });

        if (pendingValidRange) {
            calendar.setOption('validRange', pendingValidRange);
            pendingValidRange = null;
        }
    }

    function loadMonth(year, month, force = false) {
        const key = `${year}-${month}-${referenceAccountId ?? 0}`;
        if (!force && requestedMonthKey === key) return;
        requestedMonthKey = key;
        const version = ++monthRequestVersion;
        window.planningLoads.schedule('calendar', () => loadMonthNow(year, month, version));
    }
    function loadMonthNow(year, month, version) {
        return $.get(urlDailyBalances, { year, month, accountId: referenceAccountId }, function (response) {
            if (version !== monthRequestVersion) return;
            if (!response.success || !response.data) {
                requestedMonthKey = null;
                Swal.fire('Error', 'No se pudo cargar el calendario de saldos', 'error');
                return;
            }
            requestedMonthKey = `${year}-${month}-${response.data.referenceAccountId ?? 0}`;
            renderMonth(response.data);
        }).fail(function () {
            if (version !== monthRequestVersion) return;
            requestedMonthKey = null;
            Swal.fire('Error', 'No se pudo cargar el calendario de saldos', 'error');
        });
    }

    function renderMonth(data) {
        window.cargarPresupuestos?.(data.year, data.month);
        referenceAccountName = data.referenceAccountName;
        referenceAccountId = data.referenceAccountId ?? 0;
        const selector = $('#cf-reference-account').empty();
        $('<option>').val(0).text('Consolidado (ARS)').appendTo(selector);
        (data.accounts || []).forEach(account => $('<option>').val(account.id).text(account.name).appendTo(selector));
        selector.val(referenceAccountId);
        balancesByDate = {};
        budgetsByDate = {};
        const events = [];

        // Banner informativo para meses pasados con ítems
        $('#cf-past-month-banner').remove();
        if (data.isPastMonth && data.hasPendingItems) {
            const banner = `<div id="cf-past-month-banner" class="alert alert-warning alert-dismissible d-flex align-items-center gap-2 mb-2 py-2 px-3" role="alert">
                <i class="fas fa-exclamation-triangle"></i>
                <span>Ítems pendientes de <strong>${data.monthLabel}</strong>. Saldos históricos del mes y movimientos pendientes.</span>
                <button type="button" class="btn-close ms-auto" data-bs-dismiss="alert"></button>
            </div>`;
            $('#financialCalendar').before(banner);
        }

        data.days.forEach(function (day) {
            balancesByDate[day.date] = day;
            day.items.forEach(function (item) {
                if (item.sourceType === 'Presupuesto') {
                    (budgetsByDate[day.date] ||= []).push({ id: item.sourceId, categoryName: item.description.replace('Presupuesto previsto - ', ''),
                        available: item.amount, remaining: item.budgetRemaining, spent: item.budgetSpent,
                        percentage: item.budgetPercentage, committed: item.budgetCommitted, fundingAccountName: item.fundingAccountName });
                    return;
                }
                events.push({
                    title: `${item.isOverdue ? 'Pendiente · ' : item.isRecorded ? '✓ ' : ''}${item.isIncome ? '+' : '-'}${item.amountFmt} ${item.description}`,
                    start: day.date,
                    allDay: true,
                    classNames: [eventClassFor(item), item.canReschedule ? 'cf-evt-draggable' : 'cf-evt-locked'],
                    editable: item.canReschedule,
                    extendedProps: { item }
                });
            });
        });

        Object.entries(budgetsByDate).forEach(([date, budgets]) => events.push({
            title: 'Gasto presupuestado: ' + fmtArs.format(budgets.reduce((sum, b) => sum + b.available, 0)),
            start: date, allDay: true, editable: false, classNames: ['cf-evt-budget']
        }));
        calendar.batchRendering(() => {
            calendar.removeAllEventSources();
            calendar.addEventSource(events);
        });

        if (!data.isPastMonth) {
            setTimeout(function () { injectDayBalances(data.days); }, 60);
        }
    }

    function eventClassFor(item) {
        if (item.sourceType === 'Deuda') return 'cf-evt-debt';
        if (item.isAutomaticPersonCollection)      return 'cf-evt-personas';
        if (item.sourceType === 'Transaccion')    return item.isIncome ? 'cf-evt-hist-income' : 'cf-evt-hist-expense';
        if (item.sourceType === 'TarjetaCredito') return 'cf-evt-tc';
        if (item.sourceType === 'Personas')       return 'cf-evt-personas';
        if (item.sourceType === 'Transaccion')    return item.isIncome ? 'cf-evt-hist-income' : 'cf-evt-hist-expense';
        return item.isIncome ? 'cf-evt-income' : 'cf-evt-expense';
    }

    function injectDayBalances(days) {
        days.forEach(function (day) {
            const $cell = $(`.fc-daygrid-day[data-date="${day.date}"]`);
            if ($cell.length === 0) return;

            $cell.find('.cf-day-balance, .cf-day-warning').remove();
            $cell.toggleClass('cf-balance-warning', !!day.hasBalanceWarning);
            if (day.hasBalanceWarning) {
                $('<span class="cf-day-warning text-danger small fw-semibold">')
                    .text('⚠ Límite de saldo')
                    .attr('title', 'Una cuenta de la selección alcanzó o bajó del umbral configurado en Cuentas.')
                    .appendTo($cell.find('.fc-daygrid-day-top'));
            }

            const cls = day.balance >= 0 ? 'text-success' : 'text-danger';
            $cell.find('.fc-daygrid-day-top').append(
                `<span class="cf-day-balance ${cls}">${fmtCompact.format(day.balance)}</span>`
            );
        });
    }
})();
