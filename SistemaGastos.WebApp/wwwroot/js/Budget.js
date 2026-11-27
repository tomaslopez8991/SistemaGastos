(function () {
    // 1. Apuntamos al contenedor principal unificado
    const $container = $('#planning-container');
    if ($container.length === 0) return;

    // 2. Leemos TODAS las URLs que configuramos en el HTML
    const urls = {
        list: $container.data('url-budget-list'),
        form: $container.data('url-budget-form'),
        save: $container.data('url-budget-save'),
        delete: $container.data('url-budget-delete'),
        copy: $container.data('url-budget-copy')
    };

    // 3. FUNCIÓN CLAVE: Leer la fecha directamente del carrusel activo
    let visiblePeriod = null;
    let listVersion = 0;
    let summaryVersion = 0;
    window.cargarResumenPresupuestos = function (year, month) {
        visiblePeriod = { year, month };
        const version = ++summaryVersion;
        $('#cf-budget-summary-body').attr('aria-busy', 'true');
        window.planningLoads.schedule('budget-summary', () => $.get(urls.list, { year, month, compact: true }, function (html) {
            if (version !== summaryVersion) return;
            $('#cf-budget-summary-body').html(html).attr('aria-busy', 'false');
        }).fail(function () {
            if (version !== summaryVersion) return;
            $('#cf-budget-summary-body').text('No se pudo actualizar el presupuesto. Volvé a seleccionar el mes para reintentar.').attr('aria-busy', 'false');
        }));
    };
    function getActiveDate() {
        const activeKey = $('.month-card-slim.active').data('key');
        if (!activeKey) {
            if (visiblePeriod) return visiblePeriod;
            const now = new Date();
            return { month: now.getMonth() + 1, year: now.getFullYear() };
        }
        const [year, month] = activeKey.split('-');
        return { year: parseInt(year), month: parseInt(month) };
    }

    // --- FUNCIONES GLOBALES (Expuestas a window para los onclick) ---

    // CARGAR TARJETAS DE PRESUPUESTO
    window.cargarPresupuestos = function (year, month) {
        // Si no nos pasan año/mes, lo sacamos del carrusel
        if (!year || !month) {
            const date = getActiveDate();
            year = date.year;
            month = date.month;
        }

        $('#budgets-grid').html('<div class="col-12 text-center py-4"><div class="spinner-border text-info spinner-border-sm"></div><span class="text-body-secondary ms-2 small">Calculando límites...</span></div>');

        const version = ++listVersion;
        window.cargarResumenPresupuestos(year, month);
        // Concatenamos los parámetros a la URL base
        const urlList = `${urls.list}?month=${month}&year=${year}`;

        window.planningLoads.schedule('budget-grid', () => $.get(urlList, function (html) {
            if (version !== listVersion) return;
            $('#budgets-grid').html(html);
            const $parsed = $(html);
            const count = parseInt(
                $parsed.filter('[data-budget-count]').attr('data-budget-count')
                ?? $parsed.find('[data-budget-count]').attr('data-budget-count')
                ?? '0'
            ) || 0;
            const $b = $('#badge-presupuestos');
            if (count > 0) { $b.text(count).show(); } else { $b.hide(); }
        }).fail(function () {
            if (version !== listVersion) return;
            $('#budgets-grid').html('<div class="alert alert-danger">Error al cargar presupuestos.</div>');
        }));
    };

    let refreshTimer;
    $(document).on('ajaxSuccess.budgetConsumption', function (_event, _xhr, settings, result) {
        if (String(settings.type || '').toUpperCase() !== 'POST' || result?.success === false) return;
        if (!/\/(Transaction|CreditCardTransaction|FixedExpense|FixedIncome|Person)\//i.test(settings.url)) return;
        clearTimeout(refreshTimer);
        refreshTimer = setTimeout(() => window.cargarPresupuestos(), 150);
    });

    // ABRIR MODAL (NUEVO O EDITAR)
    window.abrirModalPresupuesto = function (id = null) {
        const date = getActiveDate();
        let url = urls.form;
        url += id ? `?id=${id}` : `?month=${date.month}&year=${date.year}`;

        $.get(url, function (html) {
            Swal.fire({
                title: id ? 'Editar presupuesto' : 'Nuevo presupuesto',
                html: html,
                width: '840px',
                heightAuto: false,
                showCloseButton: true,
                closeButtonAriaLabel: 'Cerrar presupuesto',
                focusConfirm: false,
                reverseButtons: true,
                buttonsStyling: false,
                customClass: {
                    container: 'budget-dialog-container',
                    popup: 'budget-dialog',
                    title: 'budget-dialog__title',
                    htmlContainer: 'budget-dialog__body',
                    actions: 'budget-dialog__actions',
                    validationMessage: 'budget-dialog__validation',
                    confirmButton: 'btn btn-primary',
                    cancelButton: 'btn btn-outline-secondary'
                },
                showCancelButton: true,
                confirmButtonText: '<span class="budget-save-full">Guardar presupuesto</span><span class="budget-save-short">Guardar</span>',
                cancelButtonText: 'Cancelar',
                didOpen: () => {
                    const form = $(Swal.getPopup()).find('#form-budget');
                    const input = form.find('#DistributionDays');
                    const mode = form.find('#DistributionMode');
                    const buttons = form.find('[data-budget-day]');
                    const year = Number(form.find('#PeriodYear').val());
                    const month = Number(form.find('#PeriodMonth').val());
                    const money = new Intl.NumberFormat('es-AR', { style: 'currency', currency: 'ARS', maximumFractionDigits: 2 });
                    const descriptions = {
                        None: 'El presupuesto se controla sin repartirlo en el calendario.',
                        Daily: 'El disponible se reparte todos los días, desde hoy.',
                        Weekdays: 'El disponible se reparte de lunes a viernes, desde hoy.',
                        Selected: 'El disponible se reparte entre los días que marques, desde hoy.'
                    };
                    const labels = { None: 'Sin distribución', Daily: 'Todos los días', Weekdays: 'De lunes a viernes', Selected: 'Días elegidos' };
                    function updatePresentation() {
                        const selected = mode.val() === 'Selected';
                        form.find('#budget-selected-days').prop('hidden', !selected);
                        form.find('#budget-mode-help').text(descriptions[mode.val()] || descriptions.None);
                        const count = readDays().size;
                        const countLabel = `${count} día${count === 1 ? '' : 's'} seleccionado${count === 1 ? '' : 's'}`;
                        form.find('#budget-selected-count').text(count ? countLabel : 'Todavía no elegiste días.');
                        form.find('#budget-summary-mode').text(selected ? countLabel : labels[mode.val()] || labels.None);
                        const category = form.find('#CategoryID option:selected').text();
                        form.find('#budget-summary-category').text(category || 'Elegí una categoría');
                        const amount = Number(form.find('#AmountLimit').val()) || 0;
                        form.find('#budget-summary-amount').text(amount > 0 ? money.format(amount) : 'Por definir');
                    }
                    const readDays = () => new Set(String(input.val() || '').split(',').map(x => Number(x.trim())).filter(x => Number.isInteger(x) && x > 0 && x <= buttons.length));
                    function repaint() {
                        const days = readDays();
                        buttons.each(function () {
                            const selected = days.has(Number(this.dataset.budgetDay));
                            $(this).toggleClass('btn-primary', selected).toggleClass('btn-outline-primary', !selected)
                                .attr('aria-pressed', String(selected));
                        });
                        updatePresentation();
                    }
                    function applyMode() {
                        const value = mode.val();
                        if (value !== 'Selected') {
                            const days = [];
                            buttons.each(function () {
                                const day = Number(this.dataset.budgetDay);
                                const weekday = new Date(year, month - 1, day).getDay();
                                if (value === 'Daily' || (value === 'Weekdays' && weekday !== 0 && weekday !== 6)) days.push(day);
                            });
                            input.val(days.join(', '));
                        }
                        repaint();
                    }
                    buttons.on('click', function () {
                        const days = readDays();
                        const day = Number(this.dataset.budgetDay);
                        if (days.has(day)) days.delete(day); else days.add(day);
                        input.val([...days].sort((a, b) => a - b).join(', '));
                        mode.val('Selected');
                        repaint();
                    });
                    input.on('input', () => { mode.val('Selected'); repaint(); });
                    mode.on('change', applyMode);
                    form.find('#CategoryID').on('change', updatePresentation);
                    form.find('#AmountLimit').on('input', updatePresentation);
                    form.find('#budget-clear-days').on('click', () => { input.val(''); repaint(); });
                    applyMode();
                    form.find(id ? '#AmountLimit' : '#CategoryID').trigger('focus');
                },
                preConfirm: () => {
                    const form = $('#form-budget');
                    const catId = parseInt(form.find('#CategoryID').val()) || 0;
                    const limit = parseFloat(form.find('#AmountLimit').val()) || 0;

                    if (catId === 0 || limit <= 0) {
                        const field = form.find(catId === 0 ? '#CategoryID' : '#AmountLimit');
                        field.attr('aria-invalid', 'true').trigger('focus');
                        Swal.showValidationMessage(catId === 0 ? 'Elegí una categoría para el presupuesto.' : 'Ingresá un límite mensual mayor a cero.');
                        return false;
                    }
                    if (form.find('#DistributionMode').val() === 'Selected') {
                        const maxDay = new Date(Number(form.find('#PeriodYear').val()), Number(form.find('#PeriodMonth').val()), 0).getDate();
                        const days = String(form.find('#DistributionDays').val() || '').split(',').map(x => x.trim());
                        if (days.some(x => !/^\d+$/.test(x) || Number(x) < 1 || Number(x) > maxDay)) {
                            form.find('#DistributionDays').attr('aria-invalid', 'true');
                            form.find('#budget-selected-days').prop('hidden', false);
                            form.find('[data-budget-day]').first().trigger('focus');
                            Swal.showValidationMessage(`Elegí al menos un día entre 1 y ${maxDay}, separado por comas.`);
                            return false;
                        }
                    }

                    form.find('#CategoryID, #AmountLimit, #DistributionDays').removeAttr('aria-invalid');
                    return {
                        ID: parseInt(form.find('#ID').val()) || 0,
                        CategoryID: catId,
                        AmountLimit: limit,
                        PeriodMonth: parseInt(form.find('#PeriodMonth').val()),
                        PeriodYear: parseInt(form.find('#PeriodYear').val()),
                        DistributionMode: form.find('#DistributionMode').val(),
                        DistributionDays: form.find('#DistributionDays').val()
                    };
                }
            }).then((res) => {
                if (res.isConfirmed) guardarPresupuesto(res.value);
            });
        });
    };

    // GUARDAR PRESUPUESTO
    function guardarPresupuesto(data) {
        $.ajax({
            url: urls.save,
            type: 'POST',
            contentType: 'application/json',
            data: JSON.stringify(data),
            headers: { 'RequestVerificationToken': $('input[name="__RequestVerificationToken"]').val() },
            success: (res) => {
                if (res.success) {
                    Swal.fire({ icon: 'success', title: 'Guardado', timer: 1000, showConfirmButton: false });
                    window.cargarPresupuestos(); // Refresca las tarjetas sin recargar la página entera
                } else {
                    Swal.fire('Atención', res.message, 'warning');
                }
            },
            error: () => Swal.fire('Error', 'Error de servidor', 'error')
        });
    }

    // ELIMINAR PRESUPUESTO
    window.eliminarPresupuesto = function (id) {
        const date = getActiveDate();
        Swal.fire({
            title: '¿Eliminar presupuesto?',
            text: `Se eliminará sólo el presupuesto de ${date.month}/${date.year}. Los movimientos y presupuestos de otros meses se conservan.`,
            icon: 'warning',
            showCancelButton: true,
            confirmButtonColor: '#d33',
            confirmButtonText: 'Sí, borrar',
            cancelButtonText: 'Cancelar'
        }).then((result) => {
            if (result.isConfirmed) {
                Swal.showLoading();
                $.ajax({
                    url: urls.delete,
                    type: 'POST',
                    contentType: 'application/json',
                    data: JSON.stringify({ ID: id, PeriodMonth: date.month, PeriodYear: date.year }),
                    headers: { 'RequestVerificationToken': $('input[name="__RequestVerificationToken"]').val() },
                    success: (res) => {
                        if (res.success) {
                            Swal.fire({ icon: 'success', title: 'Eliminado', showConfirmButton: false, timer: 1000 });
                            window.cargarPresupuestos(date.year, date.month);
                        } else {
                            Swal.fire('Error', res.message || 'No se pudo eliminar.', 'error');
                        }
                    },
                    error: () => Swal.fire('Error', 'No se pudo eliminar el presupuesto. Intentá nuevamente.', 'error')
                });
            }
        });
    };

    // COPIAR MES ANTERIOR
    window.copiarMesAnterior = function () {
        const date = getActiveDate();

        Swal.fire({
            title: '¿Copiar presupuestos?',
            text: `Traeremos los límites del mes pasado a ${date.month}/${date.year}.`,
            icon: 'question',
            showCancelButton: true,
            confirmButtonText: 'Sí, copiar',
            cancelButtonText: 'Cancelar'
        }).then((result) => {
            if (result.isConfirmed) {
                Swal.showLoading();
                $.ajax({
                    url: urls.copy,
                    type: 'POST',
                    data: { targetMonth: date.month, targetYear: date.year },
                    headers: { 'RequestVerificationToken': $('input[name="__RequestVerificationToken"]').val() },
                    success: (res) => {
                        if (res.success) {
                            Swal.fire({ icon: 'success', title: '¡Copiado!', timer: 1000, showConfirmButton: false });
                            window.cargarPresupuestos();
                        } else {
                            Swal.fire('Atención', res.message, 'warning');
                        }
                    }
                });
            }
        });
    };

    // VER DETALLE
    window.verDetallePresupuesto = function (id) {
        $.get('/Budget/GetDetails?id=' + id, function (html) {
            Swal.fire({ html: html, width: '600px', showConfirmButton: true, confirmButtonText: 'Cerrar', customClass: { popup: 'text-start' } });
        });
    };

    // --- EVENTOS DE INICIALIZACIÓN ---
    $(document).off('click', '#btnNewBudget').on('click', '#btnNewBudget', function (e) {
        e.preventDefault();
        window.abrirModalPresupuesto();
    });

})();
