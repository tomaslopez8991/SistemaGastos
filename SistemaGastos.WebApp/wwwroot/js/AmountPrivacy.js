(function () {
    if(window.amountPrivacy){window.amountPrivacy.refresh();return;}
    const key='sistemaGastos.hideAmounts',mask='••••';
    const root=document.documentElement;
    const texts=new Map(),attributes=new Map(),inputs=new Map(),graphics=new Map();
    let hidden=false;try{hidden=localStorage.getItem(key)==='true';}catch{}
    const gap='[ \u00a0\u202f]*';
    const number='\\d(?:[\\d.,\u00a0\u202f]*\\d)?(?:'+gap+'[KM](?=$|[ \u00a0\u202f·),]))?';
    const currency='(?:US\\$|U\\$S|AR\\$|ARS|USD|USDT|EUR|\\$|€)';
    const money=new RegExp(currency+gap+'[+−-]?'+gap+number+'|'+number+gap+'(?:ARS|USDT|USD|EUR)\\b','gi');
    const numeric=new RegExp(number,'g');
    const scalar='[data-sensitive-amount],.cf-day-balance,.month-info-value,.tx-amount-income,.tx-amount-expense,#statIncome,#statExpense,#statBalance,#statTotalArs,#statTotalUsd,#statTotalGlobal';
    const skip='script,style,noscript,textarea,input,code,pre,[contenteditable="true"]';
    function redact(value){return String(value).replace(money,part=>part.replace(numeric,mask));}
    function maskText(node){
        const parent=node.parentElement;if(!parent || parent.closest(skip))return;
        const state=texts.get(node);if(state && node.data===state.masked)return;
        const value=node.data;let masked=redact(value);
        const separateCurrency=/^(?:US\$|U\$S|AR\$|ARS|USD|USDT|EUR|\$|€)$/.test(parent.previousElementSibling?.textContent.trim()||'');
        if(masked===value && (parent.closest(scalar)||separateCurrency) && /\d/.test(value))masked=value.replace(numeric,mask);
        if(masked!==value){texts.set(node,{original:value,masked});node.data=masked;}
        else texts.delete(node);
    }
    function maskAttributes(element){
        for(const name of ['title','aria-label','data-bs-original-title','data-bs-title']){
            const current=element.getAttribute(name);if(current==null)continue;
            const states=attributes.get(element)||new Map(),state=states.get(name);
            if(state && current===state.masked)continue;
            const masked=redact(current);
            if(masked!==current){states.set(name,{original:current,masked});attributes.set(element,states);element.setAttribute(name,masked);}
            else states.delete(name);
        }
    }
    function maskInput(input){
        if(!['number','text','tel'].includes(input.type))return;
        const name=[input.id,input.name,input.className].join(' ');
        if(/(percentage|percent|pct|rate|paymentday|paymentdate)/i.test(name))return;
        if(!/(amount|balance|saldo|principal|payoff|monto|importe|capital|limit|minimum|interest|CurrentArs|CurrentUsd|PurchasesArs|PurchasesUsd|NewInstallment(?:$|\s)|Payment(?:$|\s))/i.test(name))return;
        if(!inputs.has(input))inputs.set(input,{readOnly:input.readOnly,ariaHidden:input.getAttribute('aria-hidden')});
        input.classList.add('private-amount-input');input.readOnly=true;input.setAttribute('aria-hidden','true');
    }
    function maskGraphic(canvas){
        if(graphics.has(canvas))return;
        const cover=document.createElement('div');cover.className='private-chart-cover';cover.textContent='Gráfico oculto';
        const parent=canvas.parentElement;if(!parent)return;
        if(!getComputedStyle(parent).position || getComputedStyle(parent).position==='static')parent.classList.add('private-chart-host');
        parent.appendChild(cover);graphics.set(canvas,{cover,ariaHidden:canvas.getAttribute('aria-hidden')});
        canvas.classList.add('private-chart');canvas.setAttribute('aria-hidden','true');
    }
    function scan(node){
        if(node.nodeType===Node.TEXT_NODE){maskText(node);return;}
        if(node.nodeType!==Node.ELEMENT_NODE && node.nodeType!==Node.DOCUMENT_NODE)return;
        if(node.nodeType===Node.ELEMENT_NODE && node.closest(skip) && node.tagName!=='INPUT')return;
        const walker=document.createTreeWalker(node,NodeFilter.SHOW_TEXT);const nodes=[];
        while(walker.nextNode())nodes.push(walker.currentNode);nodes.forEach(maskText);
        const elements=node.nodeType===Node.ELEMENT_NODE?[node,...node.querySelectorAll('[title],[aria-label],[data-bs-original-title],[data-bs-title],input,canvas')]:[...node.querySelectorAll('[title],[aria-label],[data-bs-original-title],[data-bs-title],input,canvas')];
        for(const element of elements){if(element.closest(skip) && element.tagName!=='INPUT')continue;maskAttributes(element);if(element.tagName==='INPUT')maskInput(element);if(element.tagName==='CANVAS')maskGraphic(element);}
    }
    function restore(){
        for(const [node,state]of texts)if(node.data===state.masked)node.data=state.original;texts.clear();
        for(const [element,states]of attributes)for(const [name,state]of states)if(element.getAttribute(name)===state.masked)element.setAttribute(name,state.original);attributes.clear();
        for(const [input,state]of inputs){input.classList.remove('private-amount-input');input.readOnly=state.readOnly;if(state.ariaHidden==null)input.removeAttribute('aria-hidden');else input.setAttribute('aria-hidden',state.ariaHidden);}inputs.clear();
        for(const [canvas,state]of graphics){canvas.classList.remove('private-chart');state.cover.remove();if(state.ariaHidden==null)canvas.removeAttribute('aria-hidden');else canvas.setAttribute('aria-hidden',state.ariaHidden);}graphics.clear();
    }
    function updateButton(){
        const button=document.getElementById('amount-privacy-toggle');if(!button)return;
        const label=hidden?'Mostrar importes':'Ocultar importes';button.setAttribute('aria-pressed',String(hidden));button.setAttribute('aria-label',label);button.title=label;
        const icon=button.querySelector('i');if(icon)icon.className='fa-solid '+(hidden?'fa-eye-slash':'fa-eye');
    }
    const observer=new MutationObserver(records=>{
        if(!hidden)return;observer.disconnect();
        for(const record of records){if(record.type==='characterData')maskText(record.target);else if(record.type==='attributes')maskAttributes(record.target);else record.addedNodes.forEach(scan);}
        for(const node of texts.keys())if(!node.isConnected)texts.delete(node);
        for(const element of attributes.keys())if(!element.isConnected)attributes.delete(element);
        for(const input of inputs.keys())if(!input.isConnected)inputs.delete(input);
        for(const [canvas,state]of graphics)if(!canvas.isConnected){state.cover.remove();graphics.delete(canvas);}
        observe();
    });
    function observe(){observer.observe(root,{childList:true,subtree:true,characterData:true,attributes:true,attributeFilter:['title','aria-label','data-bs-original-title','data-bs-title']});}
    function refresh(){observer.disconnect();root.classList.toggle('amounts-private',hidden);if(hidden&&document.body)scan(document.body);updateButton();root.classList.remove('amount-privacy-pending');observe();}
    function setHidden(value){hidden=!!value;observer.disconnect();if(!hidden)restore();try{localStorage.setItem(key,String(hidden));}catch{}refresh();}
    window.amountPrivacy={refresh,setHidden,isHidden:()=>hidden};
    root.classList.toggle('amounts-private',hidden);if(hidden)root.classList.add('amount-privacy-pending');
    document.addEventListener('click',event=>{if(event.target.closest('#amount-privacy-toggle'))setHidden(!hidden);});
    document.addEventListener('DOMContentLoaded',refresh,{once:true});document.addEventListener('turbo:load',refresh);
    document.addEventListener('turbo:before-render',event=>{if(hidden&&event.detail?.newBody){observer.disconnect();scan(event.detail.newBody);observe();}});
    window.addEventListener('storage',event=>{if(event.key===key){hidden=event.newValue==='true';if(!hidden)restore();refresh();}});
    if(document.readyState!=='loading')refresh();
})();
