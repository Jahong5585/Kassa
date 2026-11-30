const rootPath = "/platform/operations";
const missing = value => value === null || value === undefined ? "Нет свежих данных" : String(value);
const date = value => value ? new Date(value).toLocaleString("ru-RU", {timeZone:"Asia/Tashkent"}) : "Нет свежих данных";
const translated = {
  free:"Свободна",occupied:"Занята устройством",open:"Открыта",closed:"Закрыта",
  active:"Доступ открыт",suspended:"Доступ приостановлен",offline:"Нет связи",pending:"Несверённые операции",
  backup:"Ошибка резервного копирования",ok:"Доступен",unavailable:"Недоступен",
  test:"Тестовые магазины",groups:"Выбранные магазины",stopped:"Распространение остановлено",draft:"Черновик",
  administrator:"Администратор платформы",support:"Поддержка",release:"Ответственный за выпуск",
  succeeded:"Выполнено",failed:"Ошибка",denied:"Отказано",piece:"шт.",kg:"кг",
  unsigned_test:"Тестовый файл без подписи",verified:"Подпись проверена",
  "supplier.created":"Создан поставщик","supplier.invited":"Создано приглашение поставщика",
  "supplier.suspended":"Доступ поставщика приостановлен","supplier.resumed":"Доступ поставщика возобновлён",
  "supplier.credentials_reset":"Изменены логин и временный пароль поставщика",
  "supplier.login_changed":"Изменён логин поставщика","store.created":"Создан магазин",
  "store.renamed":"Переименован магазин","store.location_updated":"Обновлено местоположение магазина",
  "store.suspended":"Доступ магазина приостановлен","store.resumed":"Доступ магазина возобновлён",
  "device.revoked":"Отозвано устройство","support.granted":"Выдан временный доступ поддержки",
  "support.revoked":"Отозван временный доступ поддержки","catalog.renamed":"Исправлено название общей карточки",
  "catalog.merged":"Объединены общие карточки","release.created":"Создан выпуск",
  "release.verified":"Проверен файл выпуска"
};
const text = value => Array.isArray(value) ? value.join(", ") :
  typeof value === "boolean" ? (value ? "Да" : "Нет") : translated[value] ?? missing(value);
function node(tag, content="", className="") {
  const result=document.createElement(tag);
  result.textContent=content;
  if(className)result.className=className;
  return result;
}
function button(label, action, className="secondary"){
  const result=node("button",label,className);result.type="button";result.addEventListener("click",action);return result;
}
function details(data, mapping) {
  const list=node("dl","","ops-details");
  for(const [key,title] of Object.entries(mapping)){
    list.append(node("dt",title),node("dd",key.endsWith("_at")||key.endsWith("_seen")?date(data[key]):text(data[key])));
  }
  return list;
}
export async function mountOperations(api, signOut) {
  const main=document.querySelector("main"), legacy=document.querySelector("#content");
  const originalTitle=document.querySelector(".page-title");
  const stage=node("section","","ops-stage");stage.hidden=true;main.append(stage);
  const navigation=document.querySelector("nav");const added=[];
  let roles=[],current="stores",timer,closed=false;
  const readCache=new Map(),readCacheTtlMs=20000;
  const allowed=role=>roles.includes(role);
  const get=async(path,method="GET",body)=>{
    const cacheable=method==="GET"&&!body&&!path.includes("/qr")&&
      !["/status","/incidents","/installations","/releases","/backups","/audit"].some(prefix=>path.startsWith(prefix));
    const cached=cacheable?readCache.get(path):null;
    if(cached&&cached.expiresAt>Date.now())return cached.value;
    try{
      const value=await api.operations(path,method,body);
      if(cacheable)readCache.set(path,{value,expiresAt:Date.now()+readCacheTtlMs});
      else if(method!=="GET")readCache.clear();
      return value;
    }
    catch(error){
      if(error.status===401)signOut("Сеанс истёк. Войдите снова.");
      throw error;
    }
  };
  const displayError=error=>{
    const messages={register_binding_changed:"Привязка изменилась. Обновите карточку кассы.",support_scope_expired:"Временный доступ к магазину завершён.",
      release_signature_invalid:"Подпись файла или контрольная сумма не совпадает.",catalog_merge_preview_changed:"Карточки изменились. Получите новый предварительный просмотр."};
    const p=node("p",error.status===403?"Доступ к выбранному разделу запрещён.":messages[error.code]||error.code||"Не удалось получить данные.","notice error");
    p.setAttribute("role","alert");stage.prepend(p);
  };
  try {roles=(await get("/me")).roles;}
  catch(error){if(error.status!==404)displayError(error);stage.remove();return null;}
  function view(title,subtitle="") {
    stage.replaceChildren(node("h1",title));
    document.querySelector(".breadcrumbs strong").textContent=title;
    if(subtitle)stage.append(node("p",subtitle,"ops-description"));
  }
  function table(items, columns, actions, container=stage) {
    const outer=node("div","","panel table-scroll"),t=node("table"),head=node("tr");
    for(const title of Object.values(columns))head.append(node("th",title));
    if(actions)head.append(node("th","Действия"));
    t.append(head);
    for(const item of items){
      const tr=node("tr");
      for(const key of Object.keys(columns))tr.append(node("td",key.endsWith("_at")?date(item[key]):text(item[key])));
      if(actions){const cell=node("td","","ops-actions");actions(item,cell);tr.append(cell);}
      t.append(tr);
    }
    outer.append(t);container.append(outer);
    if(!items.length)outer.append(node("p","Записей нет.","empty"));
    return outer;
  }
  function technical(title,data,keys){
    return button("Технические данные",()=>{
      const modal=node("dialog"),box=node("div","","ops-form");modal.className="ops-dialog";
      box.append(node("h2",title),details(data,Object.fromEntries(keys.map(key=>[key,key]))),button("Закрыть",()=>modal.close(),"primary"));
      modal.append(box);modal.addEventListener("close",()=>modal.remove(),{once:true});document.body.append(modal);modal.showModal();
    },"text-button");
  }
  async function form(title, inputs, submit, confirmLabel="Сохранить") {
    const modal=node("dialog"),f=node("form");modal.className="ops-dialog";
    const requestId=crypto.randomUUID();
    modal.append(f);f.append(node("h2",title));
    const warning=node("p","","form-error");warning.hidden=true;f.append(warning);
    for(const [key,label,value,type="text",optional=false,options=[]] of inputs){
      const l=node("label",label),field=node(type==="textarea"?"textarea":type==="select"?"select":"input");
      field.name=key;
      if(type!=="textarea"&&type!=="select")field.type=type;
      if(type==="select")for(const option of options){const item=node("option",option.label);item.value=option.value;field.append(item);}
      if(type==="checkbox")field.checked=Boolean(value);else field.value=value??"";
      field.required=!optional;
      l.append(field);f.append(l);
    }
    f.className="ops-form";
    const foot=node("div","","dialog-footer"),ok=node("button",confirmLabel,"primary");
    ok.type="submit";foot.append(button("Отмена",()=>modal.close()),ok);f.append(foot);
    modal.addEventListener("close",()=>{f.reset();modal.replaceChildren();modal.remove();},{once:true});
    modal.addEventListener("cancel",e=>{if(ok.disabled)e.preventDefault();});
    f.addEventListener("submit",async e=>{
      e.preventDefault();ok.disabled=true;
      const data=Object.fromEntries(new FormData(f));
      try {await submit(data,requestId);modal.close();}
      catch(error){warning.textContent=error.status===403?"Недостаточно прав.":error.code||"Операцию не удалось завершить. Проверьте данные перед повтором.";warning.hidden=false;}
      finally{ok.disabled=false;}
    });
    document.body.append(modal);modal.showModal();
  }
  function mapPicker(latField,lonField){
    const wrap=node("div","","map-picker"),tiles=node("div","","map-tiles"),marker=node("span","","map-marker");
    let zoom=14,lat=Number(latField.value)||41.311081,lon=Number(lonField.value)||69.240562;
    const project=(a,o,z)=>{const n=2**z,r=a*Math.PI/180;return{x:(o+180)/360*n,y:(1-Math.asinh(Math.tan(r))/Math.PI)/2*n};};
    const unproject=(x,y,z)=>{const n=2**z;return{lon:x/n*360-180,lat:Math.atan(Math.sinh(Math.PI*(1-2*y/n)))*180/Math.PI};};
    function render(){
      tiles.replaceChildren();const p=project(lat,lon,zoom),cx=Math.floor(p.x),cy=Math.floor(p.y),size=256;
      for(let dy=-1;dy<=1;dy++)for(let dx=-1;dx<=1;dx++){
        const image=node("img");const x=(cx+dx+2**zoom)%(2**zoom),y=Math.max(0,Math.min(2**zoom-1,cy+dy));
        image.src=`https://tile.openstreetmap.org/${zoom}/${x}/${y}.png`;image.alt="";image.draggable=false;
        image.style.left=`${384+(cx+dx-p.x)*size}px`;image.style.top=`${192+(cy+dy-p.y)*size}px`;tiles.append(image);
      }
      latField.value=lat.toFixed(6);lonField.value=lon.toFixed(6);
    }
    wrap.append(tiles,marker);wrap.addEventListener("click",event=>{
      if(event.target.closest("button"))return;const box=wrap.getBoundingClientRect(),p=project(lat,lon,zoom);
      const point=unproject(p.x+(event.clientX-box.left-box.width/2)/256,p.y+(event.clientY-box.top-box.height/2)/256,zoom);
      lat=Math.max(-85,Math.min(85,point.lat));lon=point.lon;render();
    });
    const controls=node("div","","map-controls");
    controls.append(button("−",()=>{zoom=Math.max(3,zoom-1);render();}),button("+",()=>{zoom=Math.min(19,zoom+1);render();}),
      button("Моё местоположение",()=>navigator.geolocation?.getCurrentPosition(position=>{lat=position.coords.latitude;lon=position.coords.longitude;zoom=17;render();})));
    wrap.append(controls,node("small","Карта © OpenStreetMap. Нажмите на нужную точку или введите координаты вручную."));
    for(const field of [latField,lonField])field.addEventListener("change",()=>{lat=Number(latField.value)||lat;lon=Number(lonField.value)||lon;render();});
    render();return wrap;
  }
  async function newStoreForm(){
    const modal=node("dialog"),f=node("form","","ops-form");modal.className="ops-dialog wide-dialog";
    f.append(node("h2","Новая торговая точка"));
    const make=(name,label,value="",type="text")=>{const l=node("label",label),i=node("input");i.name=name;i.type=type;i.value=value;i.required=true;l.append(i);f.append(l);return i;};
    const organization=make("organizationName","Название организации"),store=make("storeName","Название точки"),address=make("address","Адрес");
    const coords=node("div","","coordinate-fields"),lat=make("latitude","Широта","41.311081","number"),lon=make("longitude","Долгота","69.240562","number");
    let locationSource="map";const map=mapPicker(lat,lon);
    for(const input of [lat,lon,address])input.addEventListener("input",()=>locationSource="manual");
    map.addEventListener("click",()=>locationSource="map");
    lat.step=lon.step="0.000001";coords.append(lat.closest("label"),lon.closest("label"));f.append(coords,map);
    const reason=make("reason","Причина создания");
    const foot=node("div","","dialog-footer"),save=node("button","Создать","primary");save.type="submit";foot.append(button("Отмена",()=>modal.close()),save);f.append(foot);
    f.addEventListener("submit",async event=>{event.preventDefault();save.disabled=true;try{await mutation("/stores",{
      organizationId:crypto.randomUUID(),organizationName:organization.value,storeId:crypto.randomUUID(),storeName:store.value,isTest:false,
      latitude:Number(lat.value),longitude:Number(lon.value),address:address.value,locationSource,reason:reason.value});modal.close();await show("stores");}
      catch(error){displayError(error);}finally{save.disabled=false;}});
    modal.addEventListener("close",()=>modal.remove(),{once:true});document.body.append(modal);modal.showModal();
  }
  async function releaseForm(){
    const modal=node("dialog"),f=node("form","","ops-form");modal.className="ops-dialog";f.append(node("h2","Новый выпуск"));
    const field=(tag,name,label,value="")=>{const l=node("label",label),i=node(tag);i.name=name;i.value=value;i.required=true;l.append(i);f.append(l);return i;};
    const platform=field("select","platform","Платформа");for(const value of ["Desktop","Android"]){const o=node("option",value);o.value=value;platform.append(o);}
    const version=field("input","version","Версия"),file=field("input","file","Файл EXE или APK");file.type="file";file.accept=".exe,.apk";
    const apiMin=field("input","apiMin","Минимальная версия API","1"),apiMax=field("input","apiMax","Максимальная версия API","1");apiMin.type=apiMax.type="number";
    const changes=field("textarea","changes","Список изменений");f.append(node("p","Неподписанный EXE можно сохранить только как тестовый выпуск. Для рабочего распространения подпись остаётся обязательной.","notice"));
    const foot=node("div","","dialog-footer"),save=node("button","Загрузить файл","primary");save.type="submit";foot.append(button("Отмена",()=>modal.close()),save);f.append(foot);
    f.addEventListener("submit",async event=>{event.preventDefault();const selected=file.files[0];if(!selected)return;save.disabled=true;
      try{const digest=new Uint8Array(await crypto.subtle.digest("SHA-256",await selected.arrayBuffer()));const sha=[...digest].map(v=>v.toString(16).padStart(2,"0")).join("");const id=crypto.randomUUID();
        await mutation("/releases",{id,platform:platform.value,version:version.value,fileName:selected.name,sha256:sha,signature:"",signerKeyId:"",apiMin:Number(apiMin.value),apiMax:Number(apiMax.value),changes:changes.value,allowUnsignedTest:platform.value==="Desktop"});
        await api.uploadRelease(id,selected);modal.close();await show("releases");}catch(error){displayError(error);}finally{save.disabled=false;}});
    modal.addEventListener("close",()=>modal.remove(),{once:true});document.body.append(modal);modal.showModal();
  }
  function secret(title,data){
    const modal=node("dialog"),box=node("div","","ops-form");modal.className="ops-dialog";
    modal.append(box);box.append(node("h2",title),node("p","Пароль показывается один раз. При первом входе его необходимо сменить. Скопируйте данные до закрытия окна."));
    for(const [key,value] of Object.entries(data)){
      const valueNode=node("code",value);box.append(node("label",key),valueNode,
        button("Копировать "+key,async()=>{await navigator.clipboard.writeText(valueNode.textContent);}));
    }
    box.append(button("Готово",()=>modal.close(),"primary"));
    modal.addEventListener("close",()=>{box.replaceChildren();modal.remove();},{once:true});
    document.body.append(modal);modal.showModal();
  }
  function supplierQr(data){
    const modal=node("dialog"),box=node("div","","ops-form supplier-qr");modal.className="ops-dialog";
    const image=node("img");image.alt="QR-код поставщика "+data.supplierCode;
    const blob=new Blob([data.svg],{type:"image/svg+xml"}),url=URL.createObjectURL(blob);image.src=url;
    const code=node("code",data.supplierCode,"supplier-code");
    box.append(node("h2","QR-код поставщика для магазина"),node("p",data.supplierName),
      node("p","Покажите этот QR владельцу магазина. В приложении поставщика его сканировать не нужно: поставщик сканирует отдельное QR-приглашение, созданное магазином.","notice"),
      image,node("p","Код поставщика"),code,
      button("Копировать код",async()=>navigator.clipboard.writeText(data.supplierCode)),
      button("Скачать QR-код",()=>{const link=node("a");link.href=url;link.download="supplier-"+data.supplierCode+".svg";link.click();}),
      button("Готово",()=>modal.close(),"primary"));
    modal.append(box);modal.addEventListener("close",()=>{URL.revokeObjectURL(url);box.replaceChildren();modal.remove();},{once:true});
    document.body.append(modal);modal.showModal();
  }
  async function mutation(path,body,method="POST"){await get(path,method,body);}
  async function withError(action){try{await action();}catch(e){displayError(e);}}
  async function storeCard(store){
    view(store.store_name,store.organization_name);
    stage.append(details(store,{status:"Доступ",is_test:"Тестовый магазин",address:"Адрес",latitude:"Широта",longitude:"Долгота"}));
    if(allowed("administrator")){
      stage.append(button("Переименовать магазин",()=>form("Название магазина",
        [["name","Название",store.store_name],["reason","Причина"]],async d=>{
          await mutation("/organizations/"+store.organization_id+"/stores/"+store.store_id+"/name",{expectedVersion:store.version,...d},"PUT");await show("stores");
        })));
      stage.append(button(store.status==="active"?"Приостановить доступ":"Возобновить доступ",()=>form("Изменить доступ магазина",
        [["reason","Причина"]],async d=>{await mutation("/organizations/"+store.organization_id+"/stores/"+store.store_id+
        "/status?suspended="+(store.status==="active"),{expectedVersion:store.version,...d});await show("stores");})));
      stage.append(button(store.owner_subject?"Восстановить доступ по заявке":"Назначить владельца",()=>form("Учётная запись владельца",
        [["username","Логин"],["firstName","Имя"],["lastName","Фамилия"],["email","Email","","email",true],
         ...(store.owner_subject?[["ticket","Номер заявки"]]:[]),["reason","Причина"]],async d=>{
           const account={username:d.username,firstName:d.firstName,lastName:d.lastName,email:d.email||null,
             replaceSubject:store.owner_subject||null,reason:d.reason};
           const result=await get("/organizations/"+store.organization_id+"/stores/"+store.store_id+
             (store.owner_subject?"/recovery":"/owner-account"),"POST",store.owner_subject?{ticket:d.ticket,reason:d.reason,account}:account);
           secret("Доступ владельца",{Логин:result.username,Пароль:result.temporaryPassword});
           await show("stores");
        })));
      stage.append(button("Изменить местоположение",()=>form("Местоположение магазина",
        [["latitude","Широта",store.latitude??"","number"],["longitude","Долгота",store.longitude??"","number"],
         ["address","Адрес",store.address??""],["source","Источник","manual","select",false,[{value:"manual",label:"Введено вручную"},{value:"map",label:"Выбрано на карте"}]],
         ["reason","Причина"]],async d=>{await mutation("/organizations/"+store.organization_id+"/stores/"+store.store_id+"/location",
          {latitude:Number(d.latitude),longitude:Number(d.longitude),address:d.address,source:d.source,expectedVersion:store.version,reason:d.reason},"PUT");await show("stores");})));
    }
    stage.append(button("Каталог магазина",()=>withError(()=>catalogView("Каталог магазина · "+store.store_name,
      "/stores/"+store.store_id+"/catalog"))));
    const registers=await get("/stores/"+store.store_id+"/registers");
    stage.append(node("h2","Кассы и устройства"));
    table(registers,{name:"Касса",occupancy:"Устройство",shift_status:"Смена",platform:"Платформа",client_version:"Версия",freshness:"Данные"},
      (r,cell)=>cell.append(button("Открыть карточку",()=>withError(()=>registerCard(r)))));
  }
  async function catalogView(title,path){
    view(title);const search=node("input");search.type="search";search.placeholder="Название или штрихкод";
    const holder=node("div");stage.append(node("div","","ops-toolbar"));stage.lastChild.append(search,button("Найти",load));stage.append(holder);
    async function load(){holder.replaceChildren();const items=await get(path+"?q="+encodeURIComponent(search.value));
      table(items,{name:"Название",barcode:"Штрихкод",barcodes:"Штрихкоды",unit:"Единица",unit_price:"Цена",quantity:"Остаток",active:"Активен"},null,holder);}
    await load();
  }
  async function registerCard(r){
    view(r.name);
    stage.append(details(r,{occupancy:"Занятость устройством",shift_status:"Смена",opened_at:"Открыта",
      device_name:"Устройство",platform:"Тип клиента",client_version:"Версия",binding_id:"Привязка",binding_last_seen:"Последняя связь",
      telemetry_at:"Телеметрия",pending_count:"Неподтверждённые операции",oldest_pending_at:"Самая старая операция",
      error_code:"Код ошибки",request_id:"Идентификатор запроса",freshness:"Актуальность"}));
    if(r.binding_id && allowed("administrator"))
      stage.append(button("Отозвать устройство",()=>form("Отзыв потерянного устройства",
        [["reason","Причина"]],async d=>{await mutation("/stores/"+r.store_id+"/registers/"+r.id+"/revoke",{expectedVersion:r.binding_version,...d});await show("stores");},"Подтвердить отзыв")));
    if(r.binding_id && allowed("administrator"))
      stage.append(button("Перенести на новое устройство",()=>form("Подтвердить перенос привязки",
        [["deviceId","ID нового устройства"],["reason","Причина"]],async d=>{
          await mutation("/stores/"+r.store_id+"/registers/"+r.id+"/transfer",{expectedVersion:r.binding_version,...d});
          await show("stores");
        },"Подтвердить перенос")));
  }
  async function incidentCard(i){
    view(text(i.kind));
    stage.append(details(i,{opened_at:"Первый сигнал",last_signal_at:"Последний сигнал",resolved_at:"Устранён",
      acknowledged_at:"Принят в работу",name:"Касса",platform:"Платформа",client_version:"Версия",
      binding_last_seen:"Последняя связь",shift_status:"Смена",pending_count:"Неподтверждённые операции",
      error_code:"Код ошибки",request_id:"Идентификатор запроса",freshness:"Актуальность"}));
    if(!i.acknowledged_at&&!i.resolved_at)stage.append(button("Принять в работу",async()=>withError(async()=>{
      await mutation("/incidents/"+i.id+"/acknowledge",{});await show("incidents");})));
  }
  async function show(section){
    current=section;originalTitle.hidden=true;legacy.hidden=true;stage.hidden=false;
    for(const a of added)a.classList.toggle("selected",a.dataset.section===section);
    try{
      if(section==="stores"){
        view("Организации и магазины");
        const search=node("input");search.type="search";search.placeholder="Название магазина или организации";
        const toolbar=node("div","","ops-toolbar");toolbar.append(search,button("Найти",()=>withError(async()=>{
          await storesList(search.value);
        })));
        if(allowed("administrator"))toolbar.append(button("Создать организацию и точку",()=>newStoreForm()));
        stage.append(toolbar);await storesList("");
      }
      if(section==="incidents"){
        view("Сбои и уведомления","Повторные сигналы объединяются. Проверка выполняется каждые 60 секунд.");
        const toolbar=node("div","","ops-toolbar");
        const filters=["store","register","clientPlatform","version"].map((key,n)=>{
          const input=node("input");input.name=key;input.placeholder=["ID магазина","ID кассы","Desktop или Android","Версия клиента"][n];toolbar.append(input);return input;});
        toolbar.append(button("Применить",()=>withError(async()=>{
          const query=new URLSearchParams(filters.filter(i=>i.value).map(i=>[i.name,i.value]));
          stage.querySelectorAll(".table-scroll").forEach(el=>el.remove());
          await incidentList("?"+query);
        })));stage.append(toolbar);await incidentList("");
      }
      if(section==="status"){
        view("Состояние системы");
        const status=await get("/status");stage.append(details(status,{api:"API",database:"PostgreSQL",identity:"Сервис входа",synchronization:"Синхронизация",checkedAt:"Время проверки"}));
      }
      if(section==="suppliers"){
        view("Поставщики","Подключение к магазину и просмотр остатков подтверждает магазин.");
        stage.append(button("Создать поставщика",()=>form("Учётная запись поставщика",
          [["organizationName","Название поставщика"],["username","Логин"],["firstName","Имя"],["lastName","Фамилия"],
            ["email","Email","","email",true],["phone","Телефон в международном формате","+998","tel",true],["reason","Причина"]],async d=>{
              const result=await api.supplierAccount(d);secret("Доступ поставщика",{"Код поставщика":result.supplierCode,Логин:result.username,Пароль:result.temporaryPassword});await show("suppliers");
            })));
        table(await get("/suppliers"),{supplier_code:"Код",name:"Название",phone:"Телефон",username:"Логин",catalog_count:"Товаров",active:"Доступ",created_at:"Создан"},(supplier,cell)=>{
          cell.append(button(supplier.active?"Приостановить":"Возобновить",()=>form("Доступ поставщика",[["reason","Причина"]],
            async d=>{await mutation("/suppliers/"+supplier.id+"/status?active="+!supplier.active,{expectedVersion:supplier.version,...d});await show("suppliers");})),
          button("Логин и пароль",()=>form("Доступ поставщика",[["username","Новый логин",supplier.username??""],
            ["resetPassword","Выдать новый временный пароль",true,"checkbox",true],["reason","Причина"]],async d=>{
              const result=await get("/suppliers/"+supplier.id+"/credentials","POST",{username:d.username,resetPassword:d.resetPassword==="on",expectedVersion:supplier.version,reason:d.reason});
              if(result.temporaryPassword)secret("Новый доступ поставщика",{Логин:result.username,Пароль:result.temporaryPassword});await show("suppliers");})),
          button("Каталог",()=>withError(()=>catalogView("Каталог поставщика · "+supplier.name,"/suppliers/"+supplier.id+"/catalog"))),
          button("QR для магазина",()=>withError(async()=>supplierQr(await get("/suppliers/"+supplier.id+"/qr")))),
          button("Приглашение",()=>withError(async()=>{const result=await get("/suppliers/"+supplier.id+"/invite","POST",{});secret("Приглашение на 24 часа",{Код:result.code});})),
          technical("Поставщик",supplier,["id","subject"]));
        });
      }
      if(section==="support"){
        view("Поддержка и команда","Состав команды, временный доступ и восстановление разделены по назначению.");
        const [stores,team]=await Promise.all([get("/stores"),allowed("administrator")?get("/team"):Promise.resolve([])]);
        const storeOptions=stores.map(item=>({value:JSON.stringify({organizationId:item.organization_id,storeId:item.store_id}),label:item.organization_name+" · "+item.store_name}));
        const supportMembers=team.filter(item=>item.role==="support").map(item=>({value:JSON.stringify({issuer:item.issuer,subject:item.subject}),label:item.display_name+(item.username?" · "+item.username:"")}));
        if(allowed("administrator")){
          stage.append(node("h2","Команда платформы"));
          table(team,{display_name:"Сотрудник",username:"Логин",role:"Роль",active:"Доступ"},(member,cell)=>cell.append(technical("Сотрудник",member,["issuer","subject"])));
          stage.append(node("h2","Временный доступ поддержки"));
          stage.append(button("Выдать временный доступ",()=>form("Доступ к выбранному магазину",
            [["member","Сотрудник поддержки","","select",false,supportMembers],["store","Магазин","","select",false,storeOptions],
             ["ticket","Номер заявки"],["expiresAt","Окончание доступа",new Date(Date.now()+24*3600*1000-new Date().getTimezoneOffset()*60000).toISOString().slice(0,16),"datetime-local"],
             ["reason","Причина"]],async d=>{const member=JSON.parse(d.member),store=JSON.parse(d.store);
                await mutation("/support",{...member,...store,ticket:d.ticket,id:crypto.randomUUID(),expiresAt:new Date(d.expiresAt).toISOString(),reason:d.reason});await show("support");
             })));
        }
        table(await get("/support"),{display_name:"Сотрудник",store_name:"Магазин",ticket:"Заявка",expires_at:"Доступ до",revoked_at:"Отозван"},
          (grant,cell)=>{if(allowed("administrator")&&!grant.revoked_at)cell.append(button("Отозвать",()=>form("Отозвать поддержку",[["reason","Причина"]],
            async d=>{await mutation("/support/"+grant.id+"/revoke",{expectedVersion:grant.version,...d});await show("support");})));cell.append(technical("Временный доступ",grant,["id","issuer","subject","org_id","store_id"]));});
        if(allowed("administrator")){
          stage.append(node("h2","Восстановление доступа"));
          stage.append(button("Зарегистрировать проверенную заявку",()=>form("Подтверждённая заявка на восстановление",
            [["store","Магазин","","select",false,storeOptions],["ticket","Номер заявки"],["reason","Основание проверки"]],
            async d=>{await mutation("/access-requests",{...JSON.parse(d.store),ticket:d.ticket,reason:d.reason,id:crypto.randomUUID()});await show("support");})));
          table(await get("/access-requests"),{store_name:"Магазин",requested_by_name:"Кто обратился",ticket:"Заявка",created_at:"Создана",used_at:"Исполнена"},
            (request,cell)=>cell.append(technical("Заявка",request,["id","org_id","store_id","requested_by"])));}
      }
      if(section==="catalog"){
        view("Общий каталог");
        stage.append(node("h2","Предложения магазинов"));
        table((await get("/catalog/proposals")).map(item=>({...item,duplicate_names:(item.duplicates||[]).map(card=>card.name+" ("+card.id+")").join(", ")||"Не найдены"})),{name:"Название",barcode:"Штрихкод",unit:"Единица",duplicate_names:"Возможные дубли"},
          (item,cell)=>{for(const approve of [true,false])cell.append(button(approve?"Подтвердить":"Отклонить",()=>form("Решение по предложению",[["reason","Причина"]],
            async d=>{await mutation("/catalog/proposals/"+item.id+"?approve="+approve,{expectedVersion:item.revision,...d});await show("catalog");})));});
        stage.append(node("h2","Общие карточки"));
        const catalogSearch=node("input");catalogSearch.type="search";catalogSearch.placeholder="Название или штрихкод";
        stage.append(catalogSearch,button("Найти карточки",()=>withError(async()=>{
          stage.querySelectorAll(".catalog-results").forEach(el=>el.remove());await catalogList(catalogSearch.value);
        })));
        async function catalogList(query){table(await get("/catalog?q="+encodeURIComponent(query)),{name:"Название",unit:"Единица",revision:"Версия"},(item,cell)=>{
          cell.append(button("Название",()=>form("Исправить название",[["name","Название",item.name],["reason","Причина"]],
            async d=>{await mutation("/catalog/"+item.id+"/name",{expectedVersion:item.revision,...d},"PUT");await show("catalog");})));
        }).classList.add("catalog-results");}
        await catalogList("");
        stage.append(button("Объединить карточки",()=>form("Проверить объединение",[["sourceId","Исходная карточка"],["targetId","Основная карточка"]],
          async d=>{
            const preview=await get("/catalog/merge-preview?"+new URLSearchParams(d));
            view("Подтверждение объединения");for(const card of preview.cards)stage.append(details({...card,barcodes:card.barcodes.join(", ")},{id:"Карточка",name:"Название",barcodes:"Штрихкоды",revision:"Версия"}));
            stage.append(button("Подтвердить объединение",()=>form("Подтверждение",[["reason","Причина"]],async reason=>{
              await mutation("/catalog/merge",{...d,previewHash:preview.previewHash,...reason});await show("catalog");})));
          })));
      }
      if(section==="releases"){
        view("Выпуски Desktop и Android","Выберите EXE или APK — имя файла и SHA-256 будут определены автоматически.");
        stage.append(button("Загрузить новый выпуск",()=>releaseForm()));
        stage.append(node("h2","Установленные версии"));
        const [installations,releases]=await Promise.all([get("/installations"),get("/releases")]);
        table(installations,{name:"Касса",platform:"Платформа",client_version:"Версия",update_error:"Ошибка обновления",freshness:"Данные"});
        stage.append(node("h2","Карточки выпусков"));
        table(releases,{version:"Версия",platform:"Платформа",channel:"Распространение",signature_status:"Проверка",file_size:"Размер, байт"},(release,cell)=>{
          cell.append(button("Карточка",async()=>{view(release.platform+" "+release.version);stage.append(details(release,{file_name:"Файл",signature_status:"Проверка",file_size:"Размер, байт",changes:"Изменения",api_min:"API от",api_max:"API до",channel:"Канал"}));
            if(release.channel==="draft"){
              const file=node("input");file.type="file";file.accept=release.platform==="Desktop"?".exe":".apk";
              stage.append(file,button("Загрузить и проверить",async()=>withError(async()=>{
                if(!file.files[0])return;
                await api.uploadRelease(release.id,file.files[0]);await show("releases");
              })));
            }
            for(const channel of ["test",...(release.signature_status==="verified"?["groups"]:[]),"stopped"])stage.append(button(text(channel),()=>form("Распространение",
              [["stores","ID магазинов через запятую","","text",true],["reason","Причина"]],async d=>{
                await mutation("/releases/"+release.id+"/rollout",{expectedVersion:release.revision,channel,
                  stores:d.stores.split(",").map(v=>v.trim()).filter(Boolean),reason:d.reason});await show("releases");
              })));
          }));
        });
      }
      if(section==="backups"){
        view("Резервные копии и восстановление");
        table(await get("/backups"),{kind:"Проверка",completed_at:"Дата",succeeded:"Результат",checked_database:"База",checksum:"SHA-256",error_code:"Ошибка"});
      }
      if(section==="audit"){
        view("Журнал действий","Имена и действия показаны понятным языком. UUID доступны только в технических данных.");
        const [stores,team]=await Promise.all([get("/stores"),allowed("administrator")?get("/team"):Promise.resolve([])]);
        const filter=node("div","","ops-toolbar"),inputs=[];
        const makeSelect=(name,label,options)=>{const select=node("select");select.name=name;const empty=node("option",label);empty.value="";select.append(empty);
          for(const option of options){const item=node("option",option.label);item.value=option.value;select.append(item);}filter.append(select);inputs.push(select);};
        makeSelect("store","Все магазины",stores.map(item=>({value:item.store_id,label:item.organization_name+" · "+item.store_name})));
        makeSelect("actor","Все сотрудники",team.map(item=>({value:item.subject,label:item.display_name})));
        makeSelect("action","Все действия",Object.entries(translated).filter(([key])=>key.includes(".")).map(([value,label])=>({value,label})));
        makeSelect("result","Все результаты",["succeeded","failed","denied"].map(value=>({value,label:text(value)})));
        for(const [name,label] of [["from","Дата от"],["to","Дата до"]]){const input=node("input");input.name=name;input.type="datetime-local";input.setAttribute("aria-label",label);filter.append(input);inputs.push(input);}
        stage.append(filter);filter.append(button("Применить",()=>withError(async()=>{
          const params=new URLSearchParams(inputs.filter(i=>i.value).map(i=>[i.name,i.type==="datetime-local"?new Date(i.value).toISOString():i.value]));
          stage.querySelectorAll(".table-scroll").forEach(el=>el.remove());await auditList("?"+params);
        })));await auditList("");
      }
    }catch(error){displayError(error);}
  }
  async function storesList(q){
    stage.querySelectorAll(".table-scroll").forEach(el=>el.remove());
    table(await get("/stores?q="+encodeURIComponent(q)),{organization_name:"Организация",store_name:"Точка",status:"Доступ"},
      (store,cell)=>cell.append(button("Карточка магазина",()=>withError(()=>storeCard(store)))));
  }
  async function incidentList(params){
    table(await get("/incidents"+params),{kind:"Сбой",name:"Касса",opened_at:"Первый сигнал",resolved_at:"Устранён",freshness:"Данные"},
      (item,cell)=>cell.append(button("Карточка сбоя",()=>withError(()=>incidentCard(item)))));
  }
  async function auditList(params){
    table(await get("/audit"+params),{occurred_at:"Дата",actor_display_name:"Автор",store_name:"Магазин",action:"Действие",result:"Результат",reason:"Причина"},
      (entry,cell)=>cell.append(technical("Технические данные события",entry,["id","issuer","subject","org_id","store_id","register_id","device_id","request_id"])));
  }
  const sections=[
    ["stores","Магазины",["administrator","support"]],["incidents","Сбои и уведомления",["administrator","support"]],
    ["status","Состояние системы",["administrator","support"]],["suppliers","Поставщики",["administrator"]],
    ["support","Поддержка и команда",["administrator","support"]],["catalog","Общий каталог",["administrator"]],
    ["releases","Выпуски",["release"]],["backups","Резервные копии",["administrator"]],["audit","Журнал",["administrator","support"]]
  ];
  navigation.replaceChildren();
  for(const [key,label,access] of sections)if(access.some(allowed)){
    const link=button(label,()=>show(key),"nav-link ops-nav");link.dataset.section=key;navigation.append(link);added.push(link);
  }
  await show(sections.find(([, , access])=>access.some(allowed))[0]);
  async function poll(){
    if(closed||document.hidden)return;
    try{
      const incidents=await get("/incidents");
      const count=incidents.filter(x=>!x.resolved_at&&!x.acknowledged_at).length;
      const entry=added.find(x=>x.dataset.section==="incidents");
      if(entry)entry.textContent="Сбои и уведомления"+(count?" ("+count+")":"");
    }catch(error){if(error.status===401)signOut("Сеанс истёк. Войдите снова.");}
  }
  if(allowed("administrator")||allowed("support")){await poll();timer=setInterval(poll,60000);}
  return()=>{closed=true;clearInterval(timer);document.querySelectorAll(".ops-dialog").forEach(el=>{el.close();el.replaceChildren();el.remove();});stage.remove();added.forEach(el=>el.remove());};
}
