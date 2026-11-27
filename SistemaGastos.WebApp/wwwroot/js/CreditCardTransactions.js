(function () {
    const escapeText = value => String(value ?? '').replace(/[&<>"']/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
    const $container = $('#credit-card-container');
    if ($container.length === 0) return;

    if (typeof gridjs === 'undefined') {
        console.warn("Grid.js not loaded, retrying...");
        setTimeout(() => location.reload(), 100);
        return;
    }

    const config = {
        urls: {
            list: $container.data('url-list'),
            create: $container.data('url-create'),
            edit: $container.data('url-edit'),
            delete: $container.data('url-delete'),
            form: $container.data('url-form'),
            totals: $container.data('url-totals'),
            formMultiple: $container.data('url-multiple-form'),
            categoryBreakdown: $container.data('url-category-breakdown'),
            compareStatement: $container.data('url-compare-statement'),
            applyStatement: $container.data('url-apply-statement')
        },
        selectors: {
            tableContainer: '#cc-rows-container',
            rowTemplate: '#row-template-cc',
            totalCount: '#lbl-total-count',
            totalAmount: '#lbl-total-amount',
            formTransaction: '#form-transaction'
        }
    };

    // =========================================================
    // HELPERS DE FORMATO
    // =========================================================
    const fmtARS = new Intl.NumberFormat('es-AR', { style: 'currency', currency: 'ARS' });
    const fmtUSD = new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD' });

    function formatAmount(amount, currency) {
        return currency === 'USD' ? fmtUSD.format(amount) : fmtARS.format(amount);
    }

    const filterState = { accountID: '', categoryID: '', categoryName: '', personID: '', installments: '', fixedType: '', dateFrom: '', dateTo: '' };

    function appendActiveFilters(url) {
        const result = new URL(url, window.location.origin);
        Object.entries(filterState).forEach(([key, value]) => {
            if (value !== '' && value !== null) result.searchParams.set(key, value);
        });
        return result.pathname + result.search;
    }

    // =========================================================
    // 1. GRID.JS
    // =========================================================
    const wrapper = document.getElementById('card-grid-wrapper');
    if (wrapper) wrapper.innerHTML = '';

    window.cardGrid = new gridjs.Grid({
        columns: [
            {
                // Checkbox de selección — pasa el id como valor
                id: 'check',
                name: gridjs.html('<input type="checkbox" class="check-all-cards form-check-input" style="cursor:pointer;">'),
                width: '42px',
                sort: false,
                formatter: (cell) => gridjs.html(
                    `<input type="checkbox" class="form-check-input row-checkbox" value="${cell}" style="cursor:pointer;">`
                )
            },
            {
                id: 'fecha',
                name: 'Fecha',
                width: '90px',
                formatter: (cell) => gridjs.html(
                    `<span class="tx-date">${cell}</span>`
                )
            },
            {
                // Descripción + nombre de tarjeta apilados
                id: 'descripcion',
                name: 'Descripción',
                formatter: (cell, row) => {
                    // row.cells[9].data = accountName  (ver mapeo en then:)
                    const accountName = row.cells[9]?.data || '';
                    return gridjs.html(`
                        <div style="line-height:1.3;">
                            <div style="font-size:13px;">${escapeText(cell)}</div>
                            ${accountName
                            ? `<div class="cc-account-name"><i class="fa-regular fa-credit-card" style="font-size:10px;margin-right:3px;"></i>${escapeText(accountName)}</div>`
                            : ''}
                        </div>
                    `);
                }
            },
            {
                id: 'categoria',
                name: 'Categoría',
                width: '140px',
                formatter: (cell) => gridjs.html(
                    `<span class="tx-badge" style="background:var(--bs-secondary-bg);color:var(--bs-secondary-color);border:1px solid var(--bs-border-color);">${escapeText(cell || '—')}</span>`
                )
            },
            {
                id: 'cuotas',
                name: 'Cuotas',
                width: '80px',
                formatter: (cell) => {
                    if (!cell) return '—';
                    const [actual, total] = cell.split('/');
                    return gridjs.html(
                        `<span class="cc-installment"><span class="cc-inst-current">${actual}</span>/${total}</span>`
                    );
                }
            },
            {
                id: 'monto',
                name: 'Monto',
                width: '145px',
                formatter: (cell) => {
                    const { amount, currency, shared } = cell;
                    const cls = currency === 'USD' ? 'cc-amount-usd' : 'cc-amount-ars';
                    const mainHtml = `<span class="${cls}">${formatAmount(amount, currency)}</span>`;

                    if (!shared) return gridjs.html(mainHtml);

                    const fullFormatted = formatAmount(shared.full, currency);
                    const namesTitle = shared.persons.map(s => `${escapeText(s.personName)} (${s.percentage}%)`).join(', ');
                    const badgeText = shared.persons.length === 1
                        ? `${shared.persons[0].percentage}% · ${escapeText(shared.persons[0].personName)}`
                        : `${shared.persons.length} personas`;
                    return gridjs.html(`
                        <div>
                            ${mainHtml}
                            <div class="cc-shared-badge" title="Total: ${fullFormatted} · compartido con ${namesTitle}">
                                <i class="fa-solid fa-user-group"></i> ${badgeText}
                            </div>
                        </div>
                    `);
                }
            },
            {
                id: 'tipo',
                name: 'Tipo',
                width: '100px',
                formatter: (cell) => {
                    return cell
                        ? gridjs.html('<span class="tx-badge cc-badge-fijo"><i class="fa-solid fa-lock" style="font-size:10px;margin-right:3px;"></i>Fijo</span>')
                        : gridjs.html('<span class="tx-badge cc-badge-var"><i class="fa-solid fa-chart-line" style="font-size:10px;margin-right:3px;"></i>Variable</span>');
                }
            },
            // Columnas ocultas de soporte (usadas por formatters via row.cells)
            { id: 'id', name: 'id', hidden: true },
            { id: 'currency', name: 'currency', hidden: true },
            { id: 'accountName', name: 'tarjeta', hidden: true },
            {
                id: 'acciones',
                name: '',
                sort: false,
                width: '80px',
                formatter: (cell, row) => {
                    const id = row.cells[7].data; // columna id oculta
                    return gridjs.html(`
                        <div class="d-flex justify-content-center gap-1">
                            <button class="tx-btn-action edit btn-editar" data-id="${id}" title="Editar">
                                <i class="fa-solid fa-pen"></i>
                            </button>
                            <button class="tx-btn-action del btn-eliminar-single" data-id="${id}" title="Eliminar">
                                <i class="fa-solid fa-trash"></i>
                            </button>
                        </div>
                    `);
                }
            }
        ],
        pagination: {
            limit: 15,
            server: {
                url: (prev, page, limit) =>
                    appendActiveFilters(`${prev}${prev.includes('?') ? '&' : '?'}limit=${limit}&offset=${page * limit}`)
            }
        },
        search: {
            server: {
                url: (prev, keyword) =>
                    appendActiveFilters(`${prev}${prev.includes('?') ? '&' : '?'}keyword=${encodeURIComponent(keyword)}`)
            },
            enabled: true,
            placeholder: 'Buscar...'
        },
        server: {
            url: config.urls.list,
            total: data => data.total,
            then: data => {
                // Actualizar contador de consumos en stat card
                $('#statCount').text(data.total ?? data.results?.length ?? '—');
                actualizarTotalesHeader(data.totals);

                return (data.results || []).map(t => {
                    const accountName = t.accountName || t.account?.name || '';
                    const cuotas = (t.actualInstallment > 0)
                        ? `${String(t.actualInstallment).padStart(2, '0')}/${String(t.installments).padStart(2, '0')}`
                        : null;

                    const sharedList = t.sharedWith || [];
                    const isShared = sharedList.length > 0;
                    const sharedMeta = isShared ? { persons: sharedList, full: t.amount } : null;

                    return [
                        t.id,                                   // [0] check (id)
                        t.transactionDate
                            ? new Date(t.transactionDate).toLocaleDateString('es-AR')
                            : '',                               // [1] fecha
                        t.description || '',                    // [2] descripcion
                        t.categoryName || '—',                  // [3] categoria
                        cuotas,                                 // [4] cuotas
                        { amount: t.amount, currency: t.currency || 'ARS', shared: sharedMeta }, // [5] monto total
                        t.fixed ?? false,                       // [6] tipo
                        t.id,                                   // [7] id oculto (acciones)
                        t.currency || 'ARS',                    // [8] currency oculta
                        accountName                             // [9] accountName oculta
                    ];
                });
            }
        },
        className: {
            table: 'table align-middle mb-0',
            th: '',
            td: ''
        },
        language: {
            'search': { 'placeholder': 'Buscar...' },
            'pagination': {
                'previous': 'Anterior',
                'next': 'Siguiente',
                'showing': 'Mostrando',
                'results': () => 'movimientos',
                'to': 'a',
                'of': 'de'
            },
            'loading': 'Cargando...',
            'noRecordsFound': 'No se encontraron movimientos',
            'error': 'Ocurrió un error al cargar los datos'
        }
    }).render(wrapper);

    // =========================================================
    // 2. TOTALES Y STATS DEL HEADER
    // =========================================================
    async function fetchDolarBolsa() {
        try {
            const r = await fetch('/api/dolar/bolsa');
            return (await r.json()).dolarBolsa || 0;
        } catch { return 0; }
    }

    async function actualizarTotalesHeader(filteredTotals = null) {
        try {
            const [resBackend, dolarBolsa] = await Promise.all([
                $.get(config.urls.totals),
                fetchDolarBolsa()
            ]);

            const detailHtml = (resBackend.statementDetails || []).map(detail =>
                window.renderCreditCardStatementDetail?.(detail) || '').join('');
            $('#ccStatementDetails').html(detailHtml || '<p class="small text-body-secondary">Todavía no hay resúmenes guardados para detallar. Los saldos pueden incluir consumos de ciclos abiertos.</p>');
            const totalArs = filteredTotals?.totalArs ?? ((resBackend.fixedArs ?? resBackend.fijoArs ?? 0) + (resBackend.variableArs ?? resBackend.varArs ?? 0));
            const totalUsd = filteredTotals?.totalUsd ?? ((resBackend.fixedUsd ?? resBackend.fijoUsd ?? 0) + (resBackend.variableUsd ?? resBackend.varUsd ?? 0));
            const totalGlobal = totalArs + (totalUsd * dolarBolsa);
            // Los filtros describen los consumos; el saldo pendiente incluye cierres y pagos.
            const consumptionTotals = filteredTotals ?? resBackend;
            const fijoArs = consumptionTotals.fixedArs ?? consumptionTotals.fijoArs ?? 0;
            const fijoUsd = consumptionTotals.fixedUsd ?? consumptionTotals.fijoUsd ?? 0;
            const variableArs = consumptionTotals.variableArs ?? consumptionTotals.varArs ?? 0;
            const variableUsd = consumptionTotals.variableUsd ?? consumptionTotals.varUsd ?? 0;
            const totalFijo = fijoArs + (fijoUsd * dolarBolsa);
            const totalVar = variableArs + (variableUsd * dolarBolsa);

            // Stat cards
            $('#statTotalArs').text(fmtARS.format(totalArs));
            $('#statTotalUsd').text(fmtUSD.format(totalUsd));
            $('#statTotalGlobal').text(fmtARS.format(totalGlobal));

            // Badge dólar
            if (dolarBolsa > 0) {
                $('#dolarBadge').text(`Dólar bolsa: ${fmtARS.format(dolarBolsa)}`);
            }

            // Leyenda fijo / variable
            $('#hero-total-fijo').text(fmtARS.format(totalFijo));
            $('#hero-total-var').text(fmtARS.format(totalVar));

            // Barra de progreso
            const totalSuma = totalFijo + totalVar;
            if (totalSuma > 0) {
                const pctFijo = Math.round((totalFijo / totalSuma) * 100);
                const pctVar = 100 - pctFijo;
                $('#bar-fijo').css('width', pctFijo + '%');
                $('#bar-variable').css('width', pctVar + '%');
                $('#pct-fijo').text(`(${pctFijo}%)`);
                $('#pct-var').text(`(${pctVar}%)`);
            } else {
                $('#bar-fijo, #bar-variable').css('width', '0%');
            }

        } catch (e) { console.error('Error actualizando totales:', e); }
    }

    function recargarTablaYTotales() {
        window.cardGrid.forceRender();
        $('#deleteSelectedBtn').prop('disabled', true);
    }

    // =========================================================
    // 3. CREDIT CARD MANAGER
    // =========================================================
    const CreditCardManager = (function () {

        function _saveData(data, url, method) {
            Swal.fire({ title: 'Guardando...', didOpen: () => Swal.showLoading() });
            $.ajax({
                url, type: method, contentType: 'application/json',
                data: JSON.stringify(data),
                headers: { 'RequestVerificationToken': $('input[name="__RequestVerificationToken"]').val() },
                success: (res) => {
                    if (res.success) {
                        Swal.fire({ icon: 'success', title: 'Guardado', timer: 1500, showConfirmButton: false });
                        recargarTablaYTotales();
                    } else {
                        Swal.fire('Error', res.message || res.error, 'error');
                    }
                },
                error: (xhr) => {
                    console.error('Save Error:', xhr);
                    Swal.fire('Error', 'Error de servidor: ' + xhr.status, 'error');
                }
            });
        }

        function openMultipleModal() {
            Swal.showLoading();
            $.get(config.urls.formMultiple, function (html) {
                Swal.fire({
                    title: '<i class="fa-solid fa-layer-group me-2"></i> Carga masiva',
                    html, width: '1100px',
                    showCancelButton: true,
                    confirmButtonText: 'Guardar todo',
                    cancelButtonText: 'Cancelar',
                    didOpen: () => {
                        _bindTableEvents();
                        _addRow();
                    },
                    preConfirm: () => _getTableData()
                }).then((res) => {
                    if (res.isConfirmed) _saveData(res.value, config.urls.create, 'POST');
                });
            }).fail(() => Swal.fire('Error', 'No se pudo cargar el formulario.', 'error'));
        }

        function _bindTableEvents() {
            $(document).off('click', '#btn-add-cc-row').on('click', '#btn-add-cc-row', () => _addRow());
            $(document).off('click', '.btn-remove-row').on('click', '.btn-remove-row', function () { _removeRow(this); });
            $(document).off('input', '.input-amount').on('input', '.input-amount', _calculateTotals);
            $(document).off('change', '.input-fixed').on('change', '.input-fixed', function () {
                const $row = $(this).closest('tr');
                if ($(this).is(':checked')) {
                    $row.find('.installments-group').css('visibility', 'hidden');
                    $row.find('.input-actual, .input-total').val('');
                } else {
                    $row.find('.installments-group').css('visibility', 'visible');
                }
            });
        }

        function _addRow() {
            const template = document.querySelector(config.selectors.rowTemplate);
            if (!template) { console.error('Template not found:', config.selectors.rowTemplate); return; }

            const clone = template.content.cloneNode(true);

            // Inyecta las opciones de tarjeta desde data-account-options del contenedor.
            // Usamos dataset en lugar de depender de scripts dentro del partial
            // (SweetAlert2 inyecta HTML con innerHTML y no ejecuta <script> por seguridad).
            const container = document.getElementById('cc-multiple-container');
            const accountOptions = container ? container.dataset.accountOptions : null;
            if (accountOptions) {
                const sel = clone.querySelector('select.input-account');
                if (sel) sel.innerHTML = accountOptions;
            }

            $(config.selectors.tableContainer).append(clone);
            _calculateTotals();
        }

        function _removeRow(btn) {
            const $row = $(btn).closest('tr');
            if ($(config.selectors.tableContainer).find('tr').length > 1) {
                $row.fadeOut(300, function () { $(this).remove(); _calculateTotals(); });
            } else {
                $row.find('input:not([type="checkbox"])').val('');
                $row.find('.input-actual, .input-total').val('');
                $row.find('.input-fixed').prop('checked', false).trigger('change');
                _calculateTotals();
            }
        }

        function _calculateTotals() {
            let total = 0, count = 0;
            $(config.selectors.tableContainer).find('.input-amount').each(function () {
                const val = parseFloat($(this).val()) || 0;
                if (val > 0) { total += val; count++; }
            });
            $(config.selectors.totalCount).text(count);
            $(config.selectors.totalAmount).text('$ ' + total.toLocaleString('es-AR', { minimumFractionDigits: 2 }));
        }

        function _getTableData() {
            const transacciones = [];
            let errorMsg = null;

            $(config.selectors.tableContainer).find('tr').each(function () {
                const $row = $(this);
                const amount = parseFloat($row.find('.input-amount').val()) || 0;
                const desc = $row.find('.input-desc').val()?.trim();

                if (amount > 0 || desc) {
                    const accountId = parseInt($row.find('.input-account').val());
                    const categoryId = parseInt($row.find('.input-category').val());

                    if (!accountId || !categoryId || amount <= 0) {
                        errorMsg = 'Faltan datos (Tarjeta, Categoría o Monto) en una de las filas.';
                        return false;
                    }

                    transacciones.push({
                        AccountID: accountId,
                        TransactionDate: $row.find('.input-date').val(),
                        CategoryID: categoryId,
                        Description: desc,
                        Amount: amount,
                        ActualInstallment: parseInt($row.find('.input-actual').val()) || null,
                        Installments: parseInt($row.find('.input-total').val()) || null,
                        Fixed: $row.find('.input-fixed').is(':checked')
                    });
                }
            });

            if (errorMsg) { Swal.showValidationMessage(errorMsg); return false; }
            if (transacciones.length === 0) { Swal.showValidationMessage('La tabla está vacía o los montos son $0.'); return false; }
            return transacciones;
        }

        function openSingleModal(id = null) {
            let url = config.urls.form;
            if (id) url += '?id=' + id;
            const isEditMode = id !== null;

            $.get(url, function (html) {
                Swal.fire({
                    title: isEditMode ? 'Editar transacción' : 'Nueva transacción',
                    html, width: '600px',
                    showCancelButton: true,
                    confirmButtonText: 'Guardar',
                    cancelButtonText: 'Cancelar',
                    didOpen: () => {
                        _bindSingleCalculator();
                        const scriptEls = $(html).filter('script');
                        scriptEls.each(function () { $.globalEval($(this).text()); });
                        _initSharedPersonsUI();
                    },
                    preConfirm: () => _getSingleFormData(isEditMode)
                }).then((res) => {
                    if (res.isConfirmed) {
                        const dataToSend = isEditMode ? res.value : [res.value];
                        const targetUrl = isEditMode ? config.urls.edit : config.urls.create;
                        const method = isEditMode ? 'PUT' : 'POST';
                        _saveData(dataToSend, targetUrl, method);
                    }
                });
            });
        }

        function _bindSingleCalculator() {
            const $form = $(config.selectors.formTransaction);
            const $inputMonto = $form.find('input[name="Amount"]');
            const $inputCuotas = $form.find('input[name="Installments"]');

            if ($inputMonto.length && $inputCuotas.length) {
                if ($('#info-calculo').length === 0) {
                    $inputMonto.parent().append('<small id="info-calculo" class="text-muted d-block mt-1 text-end"></small>');
                }
                const calcular = () => {
                    const total = parseFloat($inputMonto.val()) || 0;
                    const cuotas = parseInt($inputCuotas.val()) || 1;
                    if ($('#cc-divide-installments').is(':checked') && cuotas > 1 && total > 0) {
                        $('#info-calculo').text(`Total: ${fmtARS.format(total)} ÷ ${cuotas} = ${fmtARS.format(total / cuotas)} / mes`);
                    } else {
                        $('#info-calculo').text('');
                    }
                };
                $inputMonto.off('input').on('input', calcular);
                $inputCuotas.off('input').on('input', calcular);
                $('#cc-divide-installments').on('change', calcular);
                calcular();
            }
        }

        function _buildPersonRow(personID, percentage) {
            const persons = window.__ccPersons || [];
            const total = parseFloat($(config.selectors.formTransaction).find('[name="Amount"]').val()) || 0;
            const initialPercentage = percentage || 100;
            const initialAmount = total * initialPercentage / 100;
            const opts = persons.map(p =>
                `<option value="${p.id}" ${p.id === personID ? 'selected' : ''}>${p.name}</option>`
            ).join('');
            return $(`
                <div class="d-flex flex-wrap gap-2 align-items-center shared-person-row" data-mode="percentage">
                    <select class="form-select form-select-sm flex-grow-1 sp-person-select">
                        <option value="">— Seleccionar —</option>
                        ${opts}
                    </select>
                    <div class="btn-group btn-group-sm" role="group" aria-label="Modo de división">
                        <button type="button" class="btn btn-primary sp-mode-btn" data-mode="percentage" title="Asignar por porcentaje">%</button>
                        <button type="button" class="btn btn-outline-secondary sp-mode-btn" data-mode="amount" title="Asignar un monto fijo">$</button>
                    </div>
                    <div class="input-group input-group-sm" style="width:120px;flex-shrink:0;">
                        <input type="number" min="0.01" max="100" step="0.01"
                               class="form-control text-end sp-pct-input"
                               value="${initialPercentage}" />
                        <span class="input-group-text">%</span>
                    </div>
                    <div class="input-group input-group-sm sp-amount-group d-none" style="width:150px;flex-shrink:0;">
                        <span class="input-group-text">$</span>
                        <input type="number" min="0.01" step="0.01"
                               class="form-control text-end sp-amount-input"
                               value="${initialAmount.toFixed(2)}" />
                    </div>
                    <small class="text-body-secondary sp-calculated-pct d-none" style="min-width:90px;">${initialPercentage}% del gasto</small>
                    <button type="button" class="btn btn-sm btn-outline-danger sp-remove-btn" style="flex-shrink:0;">
                        <i class="fas fa-times"></i>
                    </button>
                </div>
            `);
        }

        function _initSharedPersonsUI() {
            const $list = $('#shared-persons-list');
            if (!$list.length) return;

            $list.empty();
            const existing = window.__ccSharedWith || [];
            existing.forEach(s => $list.append(_buildPersonRow(s.personID, s.percentage)));

            $('#btn-add-shared-person').off('click').on('click', () => {
                $list.append(_buildPersonRow(null, 100));
            });

            $list.off('click', '.sp-remove-btn').on('click', '.sp-remove-btn', function () {
                $(this).closest('.shared-person-row').remove();
            });

            $list.off('click', '.sp-mode-btn').on('click', '.sp-mode-btn', function () {
                const $row = $(this).closest('.shared-person-row');
                const mode = $(this).data('mode');
                $row.attr('data-mode', mode);
                $row.find('.sp-mode-btn').removeClass('btn-primary').addClass('btn-outline-secondary');
                $(this).removeClass('btn-outline-secondary').addClass('btn-primary');
                $row.find('.sp-pct-input').closest('.input-group').toggleClass('d-none', mode !== 'percentage');
                $row.find('.sp-amount-group').toggleClass('d-none', mode !== 'amount');
                $row.find('.sp-calculated-pct').toggleClass('d-none', mode !== 'amount');
                _syncSharedPersonRow($row, mode === 'amount' ? 'percentage' : 'amount');
            });

            $list.off('input', '.sp-pct-input').on('input', '.sp-pct-input', function () {
                _syncSharedPersonRow($(this).closest('.shared-person-row'), 'percentage');
            });

            $list.off('input', '.sp-amount-input').on('input', '.sp-amount-input', function () {
                _syncSharedPersonRow($(this).closest('.shared-person-row'), 'amount');
            });

            $(config.selectors.formTransaction).find('[name="Amount"]')
                .off('input.sharedPersons')
                .on('input.sharedPersons', function () {
                    $list.find('.shared-person-row').each(function () {
                        const $row = $(this);
                        _syncSharedPersonRow($row, $row.attr('data-mode') || 'percentage');
                    });
                });
        }

        function _syncSharedPersonRow($row, source) {
            const total = parseFloat($(config.selectors.formTransaction).find('[name="Amount"]').val()) || 0;
            const $percentage = $row.find('.sp-pct-input');
            const $amount = $row.find('.sp-amount-input');

            if (source === 'amount') {
                const amount = parseFloat($amount.val()) || 0;
                $percentage.val(total > 0 ? (amount * 100 / total).toFixed(2) : '0');
            } else {
                const percentage = parseFloat($percentage.val()) || 0;
                $amount.val((total * percentage / 100).toFixed(2));
            }

            const calculatedPercentage = parseFloat($percentage.val()) || 0;
            $row.find('.sp-calculated-pct').text(`${calculatedPercentage.toFixed(2)}% del gasto`);
        }

        function _getSingleFormData(isEditMode) {
            const form = document.querySelector(config.selectors.formTransaction);
            const data = Object.fromEntries(new FormData(form).entries());

            data.ID = parseInt(data.ID) || 0;
            data.IsStatementCharge = $(form).find('input[name="IsStatementCharge"]').is(':checked');
            data.IsCashAdvance = $(form).find('input[name="IsCashAdvance"]').is(':checked');
            data.Fixed = $(form).find('input[name="Fixed"]').is(':checked');
            if(data.IsStatementCharge && data.IsCashAdvance){Swal.showValidationMessage('Elegí cargo del resumen o adelanto, no ambos.');return false;}
            data.CategoryID = parseInt(data.CategoryID) || 0;
            data.ActualInstallment = parseInt(data.ActualInstallment) || null;
            data.Installments = parseInt(data.Installments) || null;
            const monto = parseFloat(data.Amount) || 0;
            data.Amount = monto;

            const sharedWith = [];
            let invalidSharedAmount = false;
            $('#shared-persons-list .shared-person-row').each(function () {
                const personID = parseInt($(this).find('.sp-person-select').val());
                const pct = parseFloat($(this).find('.sp-pct-input').val()) || 0;
                if (personID && (pct <= 0 || pct > 100)) invalidSharedAmount = true;
                if (personID) sharedWith.push({ personID, percentage: pct });
            });

            if (invalidSharedAmount) {
                Swal.showValidationMessage('El monto atribuido debe ser mayor a cero y no puede superar el total del gasto.');
                return false;
            }
            data.SharedWith = sharedWith;

            if ($('#cc-divide-installments').is(':checked') && data.Installments > 1 && monto > 0) {
                data.Amount = monto / data.Installments;
            }

            if (!data.Description || data.Amount <= 0 || !data.CategoryID) {
                Swal.showValidationMessage('Complete descripción, monto y categoría.');
                return false;
            }
            return data;
        }

        function deleteItems(ids) {
            Swal.fire({
                title: '¿Eliminar?',
                text: ids.length > 1 ? `Se eliminarán ${ids.length} consumos.` : 'Se eliminará el consumo.',
                icon: 'warning',
                showCancelButton: true,
                confirmButtonColor: '#d33',
                confirmButtonText: 'Sí, eliminar',
                cancelButtonText: 'Cancelar'
            }).then((result) => {
                if (result.isConfirmed) {
                    $.ajax({
                        url: config.urls.delete, type: 'DELETE', contentType: 'application/json',
                        data: JSON.stringify(ids),
                        headers: { 'RequestVerificationToken': $('input[name="__RequestVerificationToken"]').val() },
                        success: (res) => {
                            if (res.success) {
                                Swal.fire({ icon: 'success', title: 'Eliminado', timer: 1500, showConfirmButton: false });
                                recargarTablaYTotales();
                            } else {
                                Swal.fire('Error', res.message, 'error');
                            }
                        }
                    });
                }
            });
        }

        return {
            abrirModalIndividual: openSingleModal,
            abrirModalMasivo: openMultipleModal,
            eliminar: deleteItems
        };
    })();

    // =========================================================
    // 4. EVENT LISTENERS
    // =========================================================
    $(document).off('click', '#btnCrear').on('click', '#btnCrear', () => CreditCardManager.abrirModalIndividual());

    $(document).off('click', '.btn-editar').on('click', '.btn-editar', function () {
        CreditCardManager.abrirModalIndividual($(this).data('id'));
    });

    $(document).off('click', '.btn-eliminar-single').on('click', '.btn-eliminar-single', function () {
        CreditCardManager.eliminar([$(this).data('id')]);
    });

    $(document).on('click', '#btnCrearMasivo', () => CreditCardManager.abrirModalMasivo());

    // Selección masiva
    $(document).on('change', '.check-all-cards', function () {
        $('#card-grid-wrapper .row-checkbox').prop('checked', $(this).is(':checked')).trigger('change');
    });

    $(document).on('change', '.row-checkbox', function () {
        const count = $('#card-grid-wrapper .row-checkbox:checked').length;
        $('#deleteSelectedBtn').prop('disabled', count === 0);
    });

    $(document).off('click', '#deleteSelectedBtn').on('click', '#deleteSelectedBtn', function () {
        const ids = [];
        $('#card-grid-wrapper .row-checkbox:checked').each(function () {
            ids.push(parseInt($(this).val()));
        });
        if (ids.length > 0) CreditCardManager.eliminar(ids);
    });

    const filterBindings = {
        '#ccFilterAccount': 'accountID',
        '#ccFilterCategory': 'categoryID',
        '#ccFilterPerson': 'personID',
        '#ccFilterInstallments': 'installments',
        '#ccFilterType': 'fixedType',
        '#ccFilterDateFrom': 'dateFrom',
        '#ccFilterDateTo': 'dateTo'
    };

    Object.entries(filterBindings).forEach(([selector, key]) => {
        $(document).off('change', selector).on('change', selector, function () {
            filterState[key] = $(this).val();
            if (key === 'categoryID') {
                activeCategoryFilter = null;
                filterState.categoryName = '';
                $('#breakdownHint').hide();
            }
            window.cardGrid.forceRender();
        });
    });

    $(document).off('click', '#ccClearFilters').on('click', '#ccClearFilters', function () {
        Object.keys(filterState).forEach(key => { filterState[key] = ''; });
        activeCategoryFilter = null;
        $('.cc-filter-grid select, .cc-filter-grid input').val('');
        $('#breakdownHint').hide();
        const searchInput = document.querySelector('#card-grid-wrapper input[type="search"]');
        if (searchInput) {
            searchInput.value = '';
            searchInput.dispatchEvent(new Event('input', { bubbles: true }));
        } else {
            window.cardGrid.forceRender();
        }
    });

    // =========================================================
    // 5. BREAKDOWN POR CATEGORÍA
    // =========================================================
    const CHART_COLORS = [
        '#378ADD','#EF9F27','#10B981','#EF4444','#8B5CF6',
        '#F59E0B','#06B6D4','#EC4899','#84CC16','#F97316',
        '#6366F1','#14B8A6','#E11D48','#A3E635','#FB923C'
    ];

    let categoryChart = null;
    let activeCategoryFilter = null;

    function renderCategoryBreakdown(data) {
        // ---- subtítulo ----
        const totalCats = data.length;
        $('#breakdownSubtitle').text(totalCats ? `${totalCats} categorías` : '');

        // ---- lista ----
        const $list = $('#categoryList');
        if (!data.length) {
            $list.html('<div class="text-muted text-center py-3" style="font-size:13px;">Sin datos</div>');
            return;
        }

        const maxTotal = Math.max(...data.map(d => d.totalArs + d.totalUsd));

        $list.html(data.map((d, i) => {
            const total = d.totalArs + d.totalUsd;
            const pct = maxTotal > 0 ? Math.round((total / maxTotal) * 100) : 0;
            const color = CHART_COLORS[i % CHART_COLORS.length];
            const isActive = activeCategoryFilter === d.categoryName;
            return `
                <div class="cc-cat-row ${isActive ? 'cc-cat-active' : ''}"
                     data-category="${d.categoryName}" style="cursor:pointer;" title="Filtrar por ${d.categoryName}">
                    <div class="d-flex justify-content-between align-items-center mb-1">
                        <span class="cc-cat-name">
                            <span class="cc-cat-dot" style="background:${color}"></span>
                            ${d.categoryName}
                        </span>
                        <div class="d-flex align-items-center gap-2">
                            ${d.totalUsd > 0 ? `<span class="cc-cat-usd">${fmtUSD.format(d.totalUsd)}</span>` : ''}
                            <span class="cc-cat-ars">${fmtARS.format(d.totalArs)}</span>
                            <span class="cc-cat-count">${d.count} mov.</span>
                        </div>
                    </div>
                    <div class="cc-cat-bar-track">
                        <div class="cc-cat-bar-fill" style="width:${pct}%;background:${color}"></div>
                    </div>
                </div>`;
        }).join(''));

        // ---- chart ----
        const ctx = document.getElementById('categoryChart');
        if (!ctx) return;

        if (categoryChart) categoryChart.destroy();

        categoryChart = new Chart(ctx, {
            type: 'doughnut',
            data: {
                labels: data.map(d => d.categoryName),
                datasets: [{
                    data: data.map(d => d.totalArs + d.totalUsd),
                    backgroundColor: data.map((_, i) => CHART_COLORS[i % CHART_COLORS.length]),
                    borderWidth: 2,
                    borderColor: 'var(--bs-body-bg, #fff)',
                    hoverOffset: 6
                }]
            },
            options: {
                responsive: true,
                cutout: '68%',
                plugins: {
                    legend: { display: false },
                    tooltip: {
                        callbacks: {
                            label: (ctx) => {
                                const d = data[ctx.dataIndex];
                                const parts = [` ${fmtARS.format(d.totalArs)}`];
                                if (d.totalUsd > 0) parts.push(` ${fmtUSD.format(d.totalUsd)}`);
                                parts.push(` · ${d.count} mov.`);
                                return parts;
                            }
                        }
                    }
                },
                onClick: (_, elements) => {
                    if (elements.length) {
                        const idx = elements[0].index;
                        applyCategoryFilter(data[idx].categoryName);
                    }
                }
            }
        });
    }

    function applyCategoryFilter(categoryName) {
        if (activeCategoryFilter === categoryName) {
            clearCategoryFilter();
            return;
        }
        activeCategoryFilter = categoryName;
        filterState.categoryName = categoryName;
        filterState.categoryID = '';
        $('#ccFilterCategory').val('');
        $('#breakdownHintLabel').text(categoryName);
        $('#breakdownHint').show();

        window.cardGrid.forceRender();

        // Re-renderizar lista para marcar activo
        $.get(config.urls.categoryBreakdown, renderCategoryBreakdown);
    }

    function clearCategoryFilter() {
        activeCategoryFilter = null;
        filterState.categoryName = '';
        $('#breakdownHint').hide();
        window.cardGrid.forceRender();
        $.get(config.urls.categoryBreakdown, renderCategoryBreakdown);
    }

    async function fetchCategoryBreakdown() {
        try {
            const data = await $.get(config.urls.categoryBreakdown);
            renderCategoryBreakdown(data);
        } catch (e) { console.error('Error cargando breakdown:', e); }
    }

    // Toggle colapso
    let breakdownOpen = true;
    $('#breakdownToggle').on('click', function () {
        breakdownOpen = !breakdownOpen;
        if (breakdownOpen) {
            $('#breakdownBody').slideDown(200);
            $('#breakdownChevron').css('transform', 'rotate(0deg)');
        } else {
            $('#breakdownBody').slideUp(200);
            $('#breakdownChevron').css('transform', 'rotate(-90deg)');
        }
    });

    // Click en fila de lista
    $(document).on('click', '.cc-cat-row', function () {
        applyCategoryFilter($(this).data('category'));
    });

    // Limpiar filtro
    $(document).on('click', '#clearCategoryFilter', function (e) {
        e.stopPropagation();
        clearCategoryFilter();
    });

    // Carga inicial
    fetchCategoryBreakdown();

    // Recarga breakdown al guardar/eliminar
    const _origRecargar = recargarTablaYTotales;
    window.recargarTablaYTotales = function () {
        _origRecargar();
        fetchCategoryBreakdown();
    };

    // =========================================================
    // 6. CONCILIACIÓN CON EXCEL DEL BANCO
    // =========================================================
    const statementModalElement = document.getElementById('ccStatementModal');
    const statementModal = statementModalElement ? bootstrap.Modal.getOrCreateInstance(statementModalElement) : null;
    let currentStatementData = null;

    function escapeHtml(value) {
        return $('<div>').text(value ?? '').html();
    }

    function formatStatementDate(value) {
        if (!value) return '—';
        return new Date(value).toLocaleDateString('es-AR', { timeZone: 'UTC' });
    }

    function renderReconcileRows(items, showSystemDescription, actionType = null, scope = '') {
        if (!items?.length) {
            return '<div class="cc-reconcile-empty"><i class="fa-regular fa-circle-check"></i><span>Sin registros en este estado.</span></div>';
        }

        return `<div class="table-responsive"><table class="table table-sm align-middle cc-reconcile-table mb-0">
            <thead><tr>${actionType ? '<th>Acción</th>' : ''}<th>Fecha</th><th>Consumo del banco</th>${showSystemDescription ? '<th>Registro del sistema</th>' : ''}<th>Cuenta</th><th>Cuota</th><th>Importe</th><th>Estado</th></tr></thead>
            <tbody>${items.map((item, index) => {
                const installment = item.actualInstallment
                    ? `${item.actualInstallment}/${item.installments}` : '—';
                const pending = item.isPending
                    ? '<span class="badge text-bg-warning">Pendiente</span>' : '<span class="text-body-secondary">Confirmado</span>';
                const systemInstallment = item.systemActualInstallment
                    ? `${item.systemActualInstallment}/${item.systemInstallments}` : '—';
                const confidenceTone = item.matchConfidence === 'Alta' ? 'success'
                    : item.matchConfidence === 'Media' ? 'warning' : 'secondary';
                const audit = item.matchScore != null ? `<div class="cc-reconcile-audit mt-1">
                    <span class="badge text-bg-${confidenceTone}">${item.matchScore}% · ${escapeHtml(item.matchConfidence)}</span>
                    <small>${(item.matchReasons || []).map(escapeHtml).join(' · ')}</small>
                </div>` : '';
                const systemDetail = showSystemDescription ? `<div class="fw-semibold">${escapeHtml(item.systemDescription || 'Sin coincidencia')}</div>
                    ${item.systemDate ? `<small class="text-body-secondary">${formatStatementDate(item.systemDate)} · ${formatAmount(item.systemAmount, item.currency)} · cuota ${systemInstallment}</small>` : ''}${audit}` : '';
                return `<tr>
                    ${actionType ? `<td><select class="form-select form-select-sm cc-reconcile-action" data-scope="${scope}" data-index="${index}">
                        <option value="Ignore">Ignorar</option>
                        <option value="${actionType}">${actionType === 'Create' ? 'Agregar' : 'Actualizar'}</option>
                    </select></td>` : ''}
                    <td class="text-nowrap">${formatStatementDate(item.date)}</td>
                    <td><div class="fw-semibold">${escapeHtml(item.description)}</div>${item.voucher ? `<small class="text-body-secondary">Comp. ${escapeHtml(item.voucher)}</small>` : ''}</td>
                    ${showSystemDescription ? `<td>${systemDetail}</td>` : ''}
                    <td><span class="badge text-bg-light border">${escapeHtml(item.targetAccountName || item.currency)}</span></td>
                    <td class="text-nowrap">${installment}</td>
                    <td class="text-nowrap fw-semibold">${formatAmount(item.amount, item.currency)}</td>
                    <td>${pending}</td>
                </tr>`;
            }).join('')}</tbody></table></div>`;
    }

    function reconcileTab(id, label, icon, items, tone, active = false, showSystemDescription = false, actionType = null, scope = '') {
        return {
            button: `<button class="nav-link ${active ? 'active' : ''}" id="${id}-tab" data-bs-toggle="tab" data-bs-target="#${id}" type="button" role="tab">
                <i class="${icon} me-1"></i>${label}<span class="badge ${tone} ms-2">${items.length}</span>
            </button>`,
            panel: `<div class="tab-pane fade ${active ? 'show active' : ''}" id="${id}" role="tabpanel" aria-labelledby="${id}-tab">
                ${renderReconcileRows(items, showSystemDescription, actionType, scope)}
            </div>`
        };
    }

    function renderStatementResult(data) {
        const tabs = [
            reconcileTab('ccReconMatched', 'Coinciden', 'fa-solid fa-check', data.matched, 'text-bg-success', true, true),
            reconcileTab('ccReconReview', 'Revisar', 'fa-solid fa-triangle-exclamation', data.review, 'text-bg-warning', false, true, 'Update', 'review'),
            reconcileTab('ccReconBank', 'Sólo banco', 'fa-solid fa-building-columns', data.bankOnly, 'text-bg-danger', false, false, 'Create', 'bankOnly'),
            reconcileTab('ccReconSystem', 'Sólo sistema', 'fa-solid fa-database', data.systemOnly, 'text-bg-secondary')
        ];
        const meta = [
            data.closingDate ? `Cierre ${formatStatementDate(data.closingDate)}` : null,
            data.dueDate ? `Vence ${formatStatementDate(data.dueDate)}` : null
        ].filter(Boolean).join(' · ');

        $('#ccStatementResult').html(`
            <div class="cc-reconcile-summary">
                <div class="cc-reconcile-heading">
                    <div><h6 class="mb-1">${escapeHtml(data.accountName)}</h6><small class="text-body-secondary">${escapeHtml(meta || data.cardReference || '')}</small></div>
                    <span class="badge text-bg-light border">ARS + USD</span>
                </div>
                <div class="cc-reconcile-metrics">
                    <div><span>Banco</span><strong>${data.bankCount} consumos</strong><small>${fmtARS.format(data.bankTotalArs)} · ${fmtUSD.format(data.bankTotalUsd)}</small></div>
                    <div><span>Sistema</span><strong>${data.systemCount} consumos</strong><small>${fmtARS.format(data.systemTotalArs)} · ${fmtUSD.format(data.systemTotalUsd)}</small></div>
                    <div><span>Conciliados</span><strong class="text-success">${data.matched.length}</strong><small>Coincidencia de confianza alta</small></div>
                    <div><span>Con diferencias</span><strong class="text-warning">${data.review.length + data.bankOnly.length + data.systemOnly.length}</strong><small>Requieren revisión manual</small></div>
                </div>
            </div>
            <nav class="cc-reconcile-tabs"><div class="nav nav-tabs" role="tablist">${tabs.map(x => x.button).join('')}</div></nav>
            <div class="tab-content cc-reconcile-content">${tabs.map(x => x.panel).join('')}</div>
        `).prop('hidden', false);
        currentStatementData = data;
        $('#ccStatementApplyBar').prop('hidden', data.review.length + data.bankOnly.length === 0);
        updateStatementSelection();
    }

    function updateStatementSelection() {
        const count = $('.cc-reconcile-action').filter(function () { return this.value !== 'Ignore'; }).length;
        $('#ccStatementSelectedCount').text(count);
        $('#ccStatementApply').prop('disabled', count === 0);
    }

    $(document).on('change', '.cc-reconcile-action', updateStatementSelection);

    $('#btnCompareStatement').on('click', function () {
        $('#ccStatementResult').prop('hidden', true).empty();
        $('#ccStatementApplyBar').prop('hidden', true);
        currentStatementData = null;
        $('#ccStatementForm')[0]?.reset();
        statementModal?.show();
    });

    $('#ccStatementForm').on('submit', async function (event) {
        event.preventDefault();
        const button = document.getElementById('ccStatementSubmit');
        const formData = new FormData(this);
        if (!formData.get('accountID') || !formData.get('file')?.name) return;

        button.disabled = true;
        button.innerHTML = '<span class="spinner-border spinner-border-sm me-1"></span>Comparando';
        try {
            const response = await fetch(config.urls.compareStatement, {
                method: 'POST',
                headers: { 'RequestVerificationToken': $('input[name="__RequestVerificationToken"]').val() },
                body: formData
            });
            const result = await response.json();
            if (!response.ok || !result.success) throw new Error(result.message || 'No se pudo comparar el archivo.');
            renderStatementResult(result.data);
        } catch (error) {
            Swal.fire('No se pudo conciliar', error.message || 'Revisá el archivo seleccionado.', 'error');
        } finally {
            button.disabled = false;
            button.innerHTML = '<i class="fas fa-code-compare me-1"></i>Comparar';
        }
    });

    $('#ccStatementApply').on('click', async function () {
        if (!currentStatementData) return;
        const categoryID = parseInt($('#ccStatementCategory').val());
        const selected = $('.cc-reconcile-action').filter(function () { return this.value !== 'Ignore'; }).map(function () {
            const scope = $(this).data('scope');
            const item = currentStatementData[scope][parseInt($(this).data('index'))];
            return {
                action: this.value,
                systemTransactionID: item.systemTransactionID,
                date: item.date,
                description: item.description,
                amount: item.amount,
                currency: item.currency,
                actualInstallment: item.actualInstallment,
                installments: item.installments
            };
        }).get();
        if (!selected.length) return;
        if (selected.some(x => x.action === 'Create') && !categoryID) {
            Swal.fire('Falta la categoría', 'Seleccioná una categoría para los consumos que se agregarán.', 'warning');
            return;
        }

        const confirmation = await Swal.fire({
            title: 'Aplicar conciliación',
            text: `Se procesarán ${selected.length} diferencia(s).`,
            icon: 'question',
            showCancelButton: true,
            confirmButtonText: 'Aplicar cambios',
            cancelButtonText: 'Cancelar'
        });
        if (!confirmation.isConfirmed) return;

        const button = this;
        button.disabled = true;
        try {
            const response = await fetch(config.urls.applyStatement, {
                method: 'POST',
                headers: {
                    'Content-Type': 'application/json',
                    'RequestVerificationToken': $('input[name="__RequestVerificationToken"]').val()
                },
                body: JSON.stringify({
                    accountID: parseInt($('#ccStatementAccount').val()),
                    categoryID: categoryID || 0,
                    items: selected
                })
            });
            const result = await response.json();
            if (!response.ok || !result.success) throw new Error(result.message || 'No se pudieron aplicar los cambios.');
            await Swal.fire({ icon: 'success', title: 'Conciliación aplicada', text: result.message, timer: 2200, showConfirmButton: false });
            recargarTablaYTotales();
            $('#ccStatementForm').trigger('submit');
        } catch (error) {
            Swal.fire('No se pudo aplicar', error.message || 'Revisá las diferencias seleccionadas.', 'error');
        } finally {
            button.disabled = false;
        }
    });

})();
