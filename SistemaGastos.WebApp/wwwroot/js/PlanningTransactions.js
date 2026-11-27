(function () {
    const root=document.getElementById('planning-container');
    if(!root)return;
    const calendar=document.getElementById('planning-calendar-view');
    const list=document.getElementById('planning-registered-view');
    const calendarButton=document.getElementById('planning-view-calendar');
    const listButton=document.getElementById('planning-view-list');
    const now=new Date();let year=now.getFullYear(),month=now.getMonth()+1;
    let visible=false,initialized=false,dirty=true;
    function load() {
        if(root.isConnected === false || !visible || !document.getElementById('planificados').classList.contains('active'))return;
        if(!initialized) {
            window.initializeRegisteredTransactions(year,month);
            initialized=true;dirty=false;
        } else {window.refreshRegisteredTransactions?.(year,month,dirty);dirty=false;}
    }
    function show(mode,updateUrl=true) {
        visible=mode==='list';calendar.hidden=visible;list.hidden=!visible;
        calendarButton.setAttribute('aria-pressed',String(!visible));listButton.setAttribute('aria-pressed',String(visible));
        calendarButton.classList.toggle('btn-primary',!visible);calendarButton.classList.toggle('btn-outline-primary',visible);
        listButton.classList.toggle('btn-primary',visible);listButton.classList.toggle('btn-outline-primary',!visible);
        if(updateUrl){const url=new URL(window.location.href);if(visible)url.searchParams.set('view','list');else url.searchParams.delete('view');window.history.replaceState(window.history.state,'',url);}
        if(visible)load();else window.cashflowCalendarResize?.();
    }
    const showCalendar=()=>show('calendar'),showList=()=>show('list');
    calendarButton.addEventListener('click',showCalendar);
    listButton.addEventListener('click',showList);
    const monthChanged=event=>{
        const next=event.detail;
        if(year===Number(next.year) && month===Number(next.month))return;
        year=Number(next.year);month=Number(next.month);dirty=true;load();
    };
    document.addEventListener('planning:month-changed',monthChanged);
    window.invalidateRegisteredTransactions=function(){dirty=true;if(visible)window.planningLoads.schedule('registered-transactions',()=>load());};
    window.registeredTransactionsChanged=function(){window.invalidateRegisteredTransactions();window.reloadCashflowCalendar?.();window.reloadCashflowBalances?.();};
    const newButton=document.getElementById('planning-new-registered');
    const createRegistered=()=>{
        bootstrap.Tab.getOrCreateInstance(document.getElementById('planificados-tab')).show();show('list');window.openRegisteredTransactionForm?.();
    };
    newButton.addEventListener('click',createRegistered);
    $(document).off('shown.bs.tab.planningTransactions','#planificados-tab').on('shown.bs.tab.planningTransactions','#planificados-tab',()=>{if(visible)load();else window.cashflowCalendarResize?.();});
    document.addEventListener('turbo:before-cache',()=>{
        calendarButton.removeEventListener('click',showCalendar);listButton.removeEventListener('click',showList);
        newButton.removeEventListener('click',createRegistered);
        document.removeEventListener('planning:month-changed',monthChanged);
        $(document).off('.planningTransactions');
    },{once:true});
    if(new URL(window.location.href).searchParams.get('view')==='list')show('list',false);
})();
