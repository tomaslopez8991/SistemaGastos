(function () {
    const root = document.getElementById('planning-container');
    if (!root) return;
    const base = root.dataset.urlDebts;
    if (!base) return;
    const money = new Intl.NumberFormat('es-AR', { style: 'currency', currency: 'ARS' });
    const esc = value => $('<span>').text(value ?? '').html().replaceAll('"', '&quot;').replaceAll("'", '&#39;');
    const iso = value => String(value || '').slice(0, 10);
    const today = () => { const d = new Date(); return `${d.getFullYear()}-${String(d.getMonth()+1).padStart(2,'0')}-${String(d.getDate()).padStart(2,'0')}`; };
    const dateText = value => value ? new Date(iso(value)+'T00:00:00').toLocaleDateString('es-AR') : 'Sin plazo fijo';
    let debts = [], accounts = [], version = 0;
    const pendingPaymentKeys = new Map();
    async function get(action, query = {}) {
        const r = await fetch(`${base}/${action}?${new URLSearchParams(query)}`);
        if (!r.ok) throw new Error('No se pudo consultar la información.');
        const data = await r.json(); if (!data.success) throw new Error(data.message);
        return data.data;
    }
    async function post(action, data) {
        const r = await fetch(`${base}/${action}`, { method: 'POST', headers: { 'Content-Type': 'application/json',
            'RequestVerificationToken': document.querySelector('input[name="__RequestVerificationToken"]').value }, body: JSON.stringify(data) });
        if (!r.ok) throw new Error('No se pudo completar la operación. Actualizá antes de reintentar un pago.');
        const result = await r.json(); if (!result.success) throw new Error(result.message);
        return result.data;
    }
    async function refresh() {
        const request = ++version;
        window.planningLoads.schedule('debts', async () => {
            try {
                const data = await get('GetList');
                if (!accounts.length) accounts = await get('Accounts');
                if (request !== version) return;
                debts = data; render();
            } catch(e) { if (request === version) $('#debts-grid').html(`<div class="alert alert-danger" role="alert">${esc(e.message)} <button type="button" class="btn btn-sm btn-outline-danger debt-retry">Reintentar</button></div>`); }
        });
    }
    window.cargarDeudas = refresh;
    const accountFloor = id => accounts.find(a => a.id === Number(id))?.minimumBalance ?? 0;
    const find = id => debts.find(x => x.debt.id === Number(id));
    function accountOptions(selected) { return accounts.map(a => `<option value="${a.id}" ${Number(selected)===a.id?'selected':''}>${esc(a.name)} · ARS</option>`).join(''); }
    function render() {
        const active = debts.filter(x => !x.debt.archived);
        $('#debt-total').text(money.format(active.reduce((s,x)=>s+x.balance.total,0)));
        $('#debt-interest').text(money.format(active.reduce((s,x)=>s+x.balance.interest,0)));
        $('#badge-debts').text(active.filter(x=>x.balance.total>0).length);
        $('#debts-grid').html(debts.length ? debts.map(row => {
            const d=row.debt, b=row.balance, plans=d.plans.filter(p=>!p.completed).sort((a,b)=>a.date.localeCompare(b.date));
            const rates=[...d.rates].sort((a,b)=>a.effectiveFrom.localeCompare(b.effectiveFrom));
            const rateLabel=['Sin intereses configurados','Interés simple · TNA manual','Capitalización diaria · TNA manual','Interés fijo'][d.interestMode];
            return `<article class="debt-card ${d.archived?'opacity-75':''}">
                <div class="d-flex justify-content-between gap-3 align-items-start"><div><h3 class="h5 mb-1">${esc(d.creditor)}</h3><p class="small text-body-secondary mb-0">${esc(d.description)}</p></div><span class="badge ${d.archived?'text-bg-secondary':b.total<=0?'text-bg-success':'text-bg-warning'}">${d.archived?'Archivada':b.total<=0?'Saldada':'Pendiente'}</span></div>
                <div class="debt-amount">${money.format(b.total)}</div><div class="small text-body-secondary">Saldo pendiente al ${dateText(today())}</div>
                <dl class="debt-breakdown"><div><dt>Capital pendiente</dt><dd>${money.format(b.principal)}</dd></div><div><dt>Intereses pendientes</dt><dd>${money.format(b.interest)}</dd></div><div><dt>Devuelto</dt><dd>${money.format(b.paid)}</dd></div></dl>
                <p class="small mb-2">Desde ${dateText(d.startDate)} · ${d.dueDate?'Devolver hasta '+dateText(d.dueDate):'Devolución flexible'}<br>${esc(rateLabel)}${rates.length && d.interestMode<3 && d.interestMode>0 ? ' · '+rates.at(-1).annualRate+'% anual':''}</p>
                ${d.dueDate && iso(d.dueDate)<today() && b.total>0?'<p class="small text-danger fw-semibold">Plazo vencido: revisá la planificación.</p>':''}
                ${d.archived?'':`<div class="debt-actions"><button class="btn btn-primary" data-debt-action="recommend" data-id="${d.id}" ${b.total<=0?'disabled':''}>Recomendar devolución</button><button class="btn btn-outline-success" data-debt-action="pay" data-id="${d.id}" ${b.total<=0?'disabled':''}>Registrar devolución</button><button class="btn btn-outline-secondary" data-debt-action="plan" data-id="${d.id}" ${b.total<=0?'disabled':''}>Programar pago</button><button class="btn btn-outline-secondary" data-debt-action="edit" data-id="${d.id}">Editar</button></div>`}
                <details class="mt-3"><summary>Detalle, pagos e intereses</summary><div class="small mt-3">Capital original: ${money.format(d.principal)}<br>Saldo mínimo para recomendaciones: ${money.format(d.safetyBuffer)}<br>${d.originTransactionID?'Origen #'+d.originTransactionID+': '+esc(d.originDescription)+' · sólo referencia':'Sin movimiento de origen vinculado'}</div>
                ${rates.length?`<div class="small mt-2">Tasas manuales: ${rates.map(r=>dateText(r.effectiveFrom)+': '+r.annualRate+'% TNA').join(' · ')}</div>`:''}
                <h4 class="h6 mt-3">Pagos previstos</h4>${plans.length?plans.map(p=>`<div class="debt-plan"><div>${dateText(p.date)} · <strong>${money.format(p.amount)}</strong>${iso(p.date)<today()?' <span class="text-danger">Pendiente vencido</span>':''}</div><div class="debt-actions"><button class="btn btn-sm btn-outline-secondary" data-debt-action="plan" data-id="${d.id}" data-plan="${p.id}">Editar fecha/importe</button><button class="btn btn-sm btn-outline-success" data-debt-action="pay" data-id="${d.id}" data-plan="${p.id}">Registrar pago</button><button class="btn btn-sm btn-outline-danger" data-debt-action="remove-plan" data-id="${d.id}" data-plan="${p.id}">Quitar</button></div></div>`).join(''):'<p class="small text-body-secondary">Todavía no hay pagos programados.</p>'}
                <h4 class="h6 mt-3">Devoluciones realizadas</h4>${d.payments.length?d.payments.map(p=>`<p class="small mb-2">${dateText(p.date)} · <strong>${money.format(p.amount)}</strong><br>Capital ${money.format(p.principalPaid)} · intereses ${money.format(p.interestPaid)} · movimiento #${p.transactionID}</p>`).join(''):'<p class="small text-body-secondary">Sin devoluciones registradas.</p>'}
                <button class="btn btn-sm btn-outline-secondary mt-2" data-debt-action="archive" data-id="${d.id}">${d.archived?'Reactivar':'Archivar deuda'}</button></details></article>`;
        }).join('') : '<div class="debt-empty"><i class="fa-solid fa-hand-holding-dollar fa-2x mb-3" aria-hidden="true"></i><h3 class="h5">Organizá lo que tenés que devolver</h3><p>Registrá una deuda, vinculá su origen y elegí cuándo devolverla según tu disponibilidad.</p><button class="btn btn-primary debt-new">Nueva deuda</button></div>');
    }
    function field(id,label,type,value,extra='') { return `<div><label class="form-label" for="${id}">${label}</label><input id="${id}" type="${type}" value="${esc(value)}" class="form-control" ${extra}></div>`; }
    async function done(action,data,message) {
        await post(action,data);
        await Swal.fire({icon:'success',title:message,confirmButtonText:'Aceptar'});
        refresh(); window.reloadCashflowBalances?.(); window.reloadCashflowCalendar?.();
    }
    function saveInput(d) { return {id:d.id,creditor:d.creditor,description:d.description,principal:d.principal,startDate:iso(d.startDate),dueDate:iso(d.dueDate)||null,originTransactionID:d.originTransactionID,accountID:d.accountID,safetyBuffer:d.safetyBuffer,interestMode:d.interestMode,fixedInterest:d.fixedInterest,archived:d.archived}; }
    async function editDebt(id) {
        if (!accounts.length) accounts=await get('Accounts');
        if (!accounts.length) throw new Error('Primero agregá una cuenta disponible en ARS.');
        const d=find(id)?.debt || {id:0,creditor:'',description:'',principal:'',startDate:today(),accountID:accounts[0].id,safetyBuffer:accountFloor(accounts[0].id),interestMode:0,fixedInterest:0,rates:[],payments:[]};
        const latestRate=[...d.rates].sort((a,b)=>a.effectiveFrom.localeCompare(b.effectiveFrom)).at(-1);
        const result=await Swal.fire({title:d.id?'Editar deuda':'Nueva deuda',width:780,customClass:{htmlContainer:'debt-form-body'},showCancelButton:true,confirmButtonText:'Guardar',cancelButtonText:'Cancelar',
            html:`<form id="debt-form" class="text-start"><div class="debt-form-grid">${field('debt-creditor','A quién le debés','text',d.creditor,'maxlength="120" required')}${field('debt-desc','Motivo','text',d.description,'maxlength="500"')}${field('debt-principal','Capital original (ARS)','number',d.principal,'min="0.01" step="0.01" required')}${field('debt-start','Fecha en que recibiste el dinero','date',iso(d.startDate),`max="${today()}" required`)}${field('debt-due','Fecha límite (opcional)','date',iso(d.dueDate))}<div><label for="debt-account" class="form-label">Cuenta para devolver</label><select id="debt-account" class="form-select">${accountOptions(d.accountID)}</select></div>${field('debt-buffer','Saldo mínimo permitido (ARS)','number',d.safetyBuffer,`min="${accountFloor(d.accountID)}" step="0.01"`)}<div><label for="debt-mode" class="form-label">Intereses</label><select id="debt-mode" class="form-select">${['Sin intereses','TNA simple sobre capital pendiente','TNA con capitalización diaria','Importe fijo de interés'].map((t,i)=>`<option value="${i}" ${d.interestMode===i?'selected':''}>${t}</option>`).join('')}</select></div></div>
                <details class="mt-3"><summary>Calcular fecha límite por plazo</summary><div class="debt-form-grid mt-2">${field('debt-term','Cantidad','number','','min="1" max="1200"')}<div><label for="debt-term-unit" class="form-label">Desde que recibiste el dinero</label><select id="debt-term-unit" class="form-select"><option value="days">Días</option><option value="months">Meses</option></select></div></div><button type="button" id="debt-apply-term" class="btn btn-outline-secondary mt-2">Aplicar plazo a fecha límite</button></details>
                <div id="debt-rate-fields" class="debt-form-grid mt-3">${field('debt-rate','TNA manual (%)','number',latestRate?.annualRate ?? '','min="0" max="1000" step="0.0001"')}${field('debt-rate-from','Vigente desde','date',iso(latestRate?.effectiveFrom)||iso(d.startDate),`max="${today()}"`)}</div>
                <div id="debt-fixed-field" class="mt-3">${field('debt-fixed','Importe total de interés fijo (ARS)','number',d.fixedInterest,'min="0" step="0.01"')}</div>
                <p class="small text-body-secondary mt-3">Las tasas se cargan manualmente y quedan fechadas. Una tasa actual aplicada desde agosto es una estimación elegida por vos, no el rendimiento histórico de una billetera. Las devoluciones cancelan primero los intereses pendientes y luego el capital.</p>
                <details><summary>Vincular un ingreso existente (opcional)</summary><p class="small mt-2">Sólo se usa como referencia. El movimiento original y su saldo quedan intactos.</p><div class="debt-form-grid">${field('debt-origin-from','Desde','date',iso(d.startDate).slice(0,7)+'-01')}${field('debt-origin-to','Hasta','date',today())}${field('debt-origin-text','Buscar por descripción','text','')}<button type="button" id="debt-search" class="btn btn-outline-primary align-self-end">Buscar ingresos</button></div><label class="form-label mt-2" for="debt-origin">Movimiento de origen</label><select id="debt-origin" class="form-select"><option value="">Sin vincular</option>${d.originTransactionID?`<option value="${d.originTransactionID}" selected>#${d.originTransactionID} · ${esc(d.originDescription)}</option>`:''}</select><div id="debt-origin-status" role="status" class="small mt-2"></div></details></form>`,
            didOpen:()=>{
                const popup=Swal.getPopup(), mode=popup.querySelector('#debt-mode');
                popup.querySelector('#debt-account').addEventListener('change',e=>{
                    const value=accountFloor(e.target.value), field=popup.querySelector('#debt-buffer');field.min=value;field.value=value;
                });
                const toggle=()=>{popup.querySelector('#debt-rate-fields').hidden=!['1','2'].includes(mode.value);popup.querySelector('#debt-fixed-field').hidden=mode.value!=='3';};mode.addEventListener('change',toggle);toggle();
                popup.querySelector('#debt-apply-term').addEventListener('click',()=>{
                    const count=Number(popup.querySelector('#debt-term').value), start=popup.querySelector('#debt-start').value;
                    if(!Number.isInteger(count)||count<1||count>1200||!start){Swal.showValidationMessage('Ingresá un plazo de 1 a 1200 días o meses.');return;}
                    const date=new Date(start+'T00:00:00');
                    if(popup.querySelector('#debt-term-unit').value==='days')date.setDate(date.getDate()+count);
                    else {const day=date.getDate();date.setDate(1);date.setMonth(date.getMonth()+count);date.setDate(Math.min(day,new Date(date.getFullYear(),date.getMonth()+1,0).getDate()));}
                    popup.querySelector('#debt-due').value=`${date.getFullYear()}-${String(date.getMonth()+1).padStart(2,'0')}-${String(date.getDate()).padStart(2,'0')}`;
                    Swal.resetValidationMessage();
                });
                let origins=[];
                const lock=()=>{const linked=!!popup.querySelector('#debt-origin').value;popup.querySelector('#debt-principal').readOnly=linked||d.payments.length>0;popup.querySelector('#debt-start').readOnly=linked||d.payments.length>0;};lock();
                popup.querySelector('#debt-origin').addEventListener('change',e=>{const row=origins.find(x=>x.id===Number(e.target.value));if(row){popup.querySelector('#debt-principal').value=row.amount;popup.querySelector('#debt-start').value=iso(row.date);if(!d.rates.length)popup.querySelector('#debt-rate-from').value=iso(row.date);}lock();});
                popup.querySelector('#debt-search').addEventListener('click',async e=>{const button=e.target;button.disabled=true;try{origins=await get('SearchOrigin',{text:popup.querySelector('#debt-origin-text').value,from:popup.querySelector('#debt-origin-from').value,to:popup.querySelector('#debt-origin-to').value});const selected=popup.querySelector('#debt-origin').value;const retained=selected&&!origins.some(t=>String(t.id)===selected)?popup.querySelector('#debt-origin').selectedOptions[0].outerHTML:'';popup.querySelector('#debt-origin').innerHTML='<option value="">Sin vincular</option>'+retained+origins.map(t=>`<option value="${t.id}" ${String(t.id)===selected?'selected':''}>${dateText(t.date)} · ${money.format(t.amount)} · ${esc(t.description)}</option>`).join('');popup.querySelector('#debt-origin-status').textContent=origins.length?'Seleccioná un ingreso (máximo 50 resultados).':'No se encontraron ingresos.';lock();}catch(err){popup.querySelector('#debt-origin-status').textContent=err.message;}finally{button.disabled=false;}});
            },preConfirm:()=>{const p=Swal.getPopup(), v=id=>p.querySelector('#'+id).value;
                if(!p.querySelector('form').reportValidity())return false;
                return {id:d.id,creditor:v('debt-creditor'),description:v('debt-desc'),principal:Number(v('debt-principal')),startDate:v('debt-start'),dueDate:v('debt-due')||null,accountID:Number(v('debt-account')),safetyBuffer:Number(v('debt-buffer')),interestMode:Number(v('debt-mode')),fixedInterest:Number(v('debt-fixed')),annualRate:v('debt-rate')===''?null:Number(v('debt-rate')),rateEffectiveFrom:v('debt-rate-from')||null,originTransactionID:Number(v('debt-origin'))||null,archived:d.archived||false};}
        });
        if(result.isConfirmed)await done('Save',result.value,'Deuda guardada');
    }
    async function planDebt(id,planId) {
        const d=find(id).debt,p=d.plans.find(x=>x.id===planId);
        const result=await Swal.fire({title:p?'Editar pago previsto':'Programar devolución',showCancelButton:true,confirmButtonText:'Guardar',cancelButtonText:'Cancelar',html:`<div class="text-start">${field('dp-date','Fecha prevista','date',iso(p?.date)||today(),`min="${today()}"`)}${field('dp-amount','Importe (ARS)','number',p?.amount||'','min="0.01" step="0.01"')}<label for="dp-account" class="form-label mt-2">Cuenta de pago</label><select id="dp-account" class="form-select">${accountOptions(p?.accountID||d.accountID)}</select><p class="small mt-3">Se incorpora al calendario. Todavía no registra una devolución ni mueve dinero.</p></div>`,preConfirm:()=>{const v=id=>Swal.getPopup().querySelector('#'+id).value;return{debtID:d.id,planID:p?.id,date:v('dp-date'),amount:Number(v('dp-amount')),accountID:Number(v('dp-account'))};}});
        if(result.isConfirmed)await done('Plan',result.value,'Pago programado');
    }
    async function payDebt(id,planId) {
        const row=find(id),d=row.debt,p=d.plans.find(x=>x.id===planId);
        const result=await Swal.fire({title:'Registrar devolución realizada',showCancelButton:true,confirmButtonText:'Registrar pago',cancelButtonText:'Cancelar',html:`<div class="text-start"><p>Se descontará de la cuenta elegida y se registrará un movimiento nuevo por esta devolución.</p>${field('pay-amount','Importe devuelto (ARS)','number',p?.amount||row.balance.total,'min="0.01" step="0.01"')}${field('pay-date','Fecha real del pago','date',today(),`max="${today()}" min="${iso(d.startDate)}"`)}<label class="form-label mt-2" for="pay-account">Cuenta desde la que pagaste</label><select id="pay-account" class="form-select">${accountOptions(p?.accountID||d.accountID)}</select></div>`,preConfirm:()=>{const v=id=>Swal.getPopup().querySelector('#'+id).value;return{debtID:d.id,planID:p?.id,amount:Number(v('pay-amount')),date:v('pay-date'),accountID:Number(v('pay-account'))};}});
        if(!result.isConfirmed)return;
        const key=`${id}-${planId||'manual'}`;
        if(!pendingPaymentKeys.has(key))pendingPaymentKeys.set(key,crypto.randomUUID());
        await done('Pay',{...result.value,requestKey:pendingPaymentKeys.get(key)},'Devolución registrada');pendingPaymentKeys.delete(key);
    }
    async function recommend(id) {
        const d=find(id).debt;
        const options=await Swal.fire({title:'Recomendar devolución',showCancelButton:true,confirmButtonText:'Calcular',cancelButtonText:'Cancelar',html:`<div class="text-start"><label class="form-label" for="rec-account">Cuenta de referencia</label><select id="rec-account" class="form-select">${accountOptions(d.accountID)}</select>${field('rec-buffer','Saldo mínimo permitido (ARS)','number',Math.max(d.safetyBuffer,accountFloor(d.accountID)),`min="${accountFloor(d.accountID)}" step="0.01"`)}<button type="button" id="rec-use-account-limit" class="btn btn-outline-secondary mt-2">Usar límite de la cuenta</button><p class="small text-body-secondary mt-2">Podés usar un saldo negativo si esta cuenta tiene descubierto habilitado. La recomendación también contempla sus intereses proyectados.</p>${field('rec-days','Próximos días a revisar (7 a 90)','number',90,'min="7" max="90"')}<p class="small mt-3">Considera gastos, tarjetas, presupuestos y otros pagos ya previstos. Reemplazará los pagos futuros de esta deuda si aceptás la propuesta.</p></div>`,didOpen:()=>{const p=Swal.getPopup(), apply=()=>{const minimum=accountFloor(p.querySelector('#rec-account').value);p.querySelector('#rec-buffer').min=minimum;p.querySelector('#rec-buffer').value=minimum;};p.querySelector('#rec-account').addEventListener('change',apply);p.querySelector('#rec-use-account-limit').addEventListener('click',apply);},preConfirm:()=>{const v=id=>Swal.getPopup().querySelector('#'+id).value;return{debtID:d.id,accountID:Number(v('rec-account')),buffer:Number(v('rec-buffer')),horizon:Number(v('rec-days'))};}});
        if(!options.isConfirmed)return;
        let suggestion;
        await Swal.fire({title:'Revisando tus saldos diarios',text:'Calculando una devolución que conserve tu saldo mínimo permitido.',allowOutsideClick:false,allowEscapeKey:false,showConfirmButton:false,didOpen:async()=>{Swal.showLoading();try{suggestion=await post('Recommend',options.value);Swal.close();}catch(e){Swal.close();suggestion={error:e.message};}}});
        if(suggestion?.error)throw new Error(suggestion.error);if(!suggestion)return;
        const result=await Swal.fire({title:'Propuesta de devolución',width:700,showCancelButton:true,showConfirmButton:suggestion.payments.length>0,confirmButtonText:'Incorporar al calendario',cancelButtonText:'Volver',html:`<div class="text-start"><p>${esc(suggestion.notice)}</p><div class="table-responsive"><table class="table table-sm"><thead><tr><th>Fecha</th><th>Devolver</th><th>Menor saldo posterior*</th></tr></thead><tbody>${suggestion.payments.map(p=>`<tr><td>${dateText(p.date)}</td><td>${money.format(p.amount)}</td><td>${money.format(p.minimumBalanceAfter)}</td></tr>`).join('')}</tbody></table></div><p class="small text-body-secondary">*Dentro de los días revisados, considerando esta propuesta. Depende de que se cumplan los ingresos y gastos proyectados.</p><p>Saldo de deuda estimado al final: <strong>${money.format(suggestion.remainingAtEnd)}</strong></p><p class="small">Los pagos reales se registran cuando los hagas.</p></div>`});
        if(result.isConfirmed)await done('AcceptRecommendation',{...options.value,token:suggestion.token},'Propuesta incorporada');
    }
    $(document).on('click','.debt-new',()=>editDebt().catch(error));
    $(document).on('click','.debt-retry',refresh);
    $(document).on('click','[data-debt-action]',function(){const el=this,id=Number(el.dataset.id),plan=Number(el.dataset.plan)||null;const action=el.dataset.debtAction;
        const run=async()=>{if(action==='edit')return editDebt(id);if(action==='recommend')return recommend(id);if(action==='plan')return planDebt(id,plan);if(action==='pay')return payDebt(id,plan);
            const confirm=await Swal.fire({title:action==='archive'?(find(id).debt.archived?'¿Reactivar deuda?':'¿Archivar deuda?'):'¿Quitar pago previsto?',text:action==='archive'?'Se conserva el historial; al archivar se retiran los pagos pendientes del calendario.':'La deuda y sus devoluciones reales se conservan.',showCancelButton:true,confirmButtonText:'Aceptar',cancelButtonText:'Cancelar'});
            if(!confirm.isConfirmed)return;
            if(action==='archive')return done('Save',{...saveInput(find(id).debt),archived:!find(id).debt.archived},'Estado actualizado');
            return done('Plan',{debtID:id,planID:plan,remove:true},'Pago retirado');};
        run().catch(error);
    });
    function error(e){Swal.fire({icon:'error',title:'No se pudo completar',text:e.message,confirmButtonText:'Aceptar'});}
    window.openDebtPlan = async planID => {try{debts=await get('GetList');if(!accounts.length)accounts=await get('Accounts');const row=debts.find(x=>x.debt.plans.some(p=>p.id===Number(planID)));if(row)await planDebt(row.debt.id,Number(planID));else throw new Error('Actualizá la planificación para consultar ese pago.');}catch(e){error(e);}};
    refresh();
})();
