const rootPath = "/platform/operations";
const missing = value => value === null || value === undefined ? "Нет свежих данных" : String(value);
const date = value => value ? new Date(value).toLocaleString("ru-RU", {timeZone:"Asia/Tashkent"}) : "Нет свежих данных";
const translated = {
  free:"Свободна",occupied:"Занята устройством",open:"Открыта",closed:"Закрыта",
  active:"Доступ открыт",suspended:"Доступ приостановлен",offline:"Нет связи",pending:"Несверённые операции",
  backup:"Ошибка резервного копирования",ok:"Доступен",unavailable:"Недоступен",
  test:"Тестовые магазины",groups:"Выбранные магазины",stopped:"Распространение остановлено",draft:"Черновик"
};
const text = value => typeof value === "boolean" ? (value ? "Да" : "Нет") : translated[value] ?? missing(value);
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
  const allowed=role=>roles.includes(role);
  const get=async(path,method,body)=>{
    try{return await api.operations(path,method,body);}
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
  function table(items, columns, actions) {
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
    outer.append(t);stage.append(outer);
    if(!items.length)outer.append(node("p","Записей нет.","empty"));
    return outer;
  }
  async function form(title, inputs, submit, confirmLabel="Сохранить") {
    const modal=node("dialog"),f=node("form");modal.className="ops-dialog";
    const requestId=crypto.randomUUID();
    modal.append(f);f.append(node("h2",title));
    const warning=node("p","","form-error");warning.hidden=true;f.append(warning);
    for(const [key,label,value,type="text",optional=false] of inputs){
      const l=node("label",label),field=node(type==="textarea"?"textarea":"input");
      field.name=key;
      if(type!=="textarea")field.type=type;
      field.value=value??"";field.required=!optional;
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
  async function mutation(path,body,method="POST"){await get(path,method,body);}
  async function withError(action){try{await action();}catch(e){displayError(e);}}
  async function storeCard(store){
    view(store.store_name,store.organization_name);
    stage.append(details(store,{status:"Доступ",is_test:"Тестовый магазин",owner_subject:"Назначенный владелец"}));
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
    }
    const registers=await get("/stores/"+store.store_id+"/registers");
    stage.append(node("h2","Кассы и устройства"));
    table(registers,{name:"Касса",occupancy:"Устройство",shift_status:"Смена",platform:"Платформа",client_version:"Версия",freshness:"Данные"},
      (r,cell)=>cell.append(button("Открыть карточку",()=>withError(()=>registerCard(r)))));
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
        if(allowed("administrator"))toolbar.append(button("Создать организацию и точку",()=>form("Новая торговая точка",
          [["organizationId","ID организации",crypto.randomUUID()],["organizationName","Название организации"],
            ["storeName","Название точки"],["mode","test или production","test"],["reason","Причина"]],async (d,storeId)=>{
              await mutation("/stores",{organizationId:d.organizationId,organizationName:d.organizationName,storeName:d.storeName,reason:d.reason,storeId,isTest:d.mode==="test"});await show("stores");
            })));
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
            ["email","Email","","email",true],["reason","Причина"]],async d=>{
              const result=await api.supplierAccount(d);secret("Доступ поставщика",{Логин:result.username,Пароль:result.temporaryPassword});await show("suppliers");
            })));
        table(await get("/suppliers"),{name:"Название",active:"Доступ",created_at:"Создан"},(supplier,cell)=>{
          cell.append(button(supplier.active?"Приостановить":"Возобновить",()=>form("Доступ поставщика",[["reason","Причина"]],
            async d=>{await mutation("/suppliers/"+supplier.id+"/status?active="+!supplier.active,{expectedVersion:1,...d});await show("suppliers");})),
          button("Приглашение",()=>withError(async()=>{const result=await get("/suppliers/"+supplier.id+"/invite","POST",{});secret("Приглашение на 24 часа",{Код:result.code});})));
        });
      }
      if(section==="support"){
        view("Поддержка и команда");
        if(allowed("administrator")){
          stage.append(button("Выдать временный доступ",()=>form("Доступ к выбранному магазину",
            [["issuer","Issuer Keycloak","https://kassa.qr-space.uz/auth/realms/kasa"],["subject","Сотрудник поддержки"],
             ["organizationId","ID организации"],["storeId","ID магазина"],["ticket","Номер заявки"],
             ["expiresAt","Окончание доступа","","datetime-local"],["reason","Причина"]],async d=>{
               await mutation("/support",{...d,id:crypto.randomUUID(),expiresAt:new Date(d.expiresAt).toISOString()});await show("support");
             })));
          table(await get("/team"),{subject:"Сотрудник",role:"Роль",active:"Доступ"});
        }
        table(await get("/support"),{subject:"Сотрудник",store_id:"Магазин",ticket:"Заявка",expires_at:"Доступ до",revoked_at:"Отозван"},
          (grant,cell)=>{if(allowed("administrator")&&!grant.revoked_at)cell.append(button("Отозвать",()=>form("Отозвать поддержку",[["reason","Причина"]],
            async d=>{await mutation("/support/"+grant.id+"/revoke",{expectedVersion:grant.version,...d});await show("support");})));});
        if(allowed("administrator")){
          stage.append(button("Зарегистрировать проверенную заявку",()=>form("Подтверждённая заявка на восстановление",
            [["organizationId","ID организации"],["storeId","ID магазина"],["ticket","Номер заявки"],["reason","Основание проверки"]],
            async d=>{await mutation("/access-requests",{...d,id:crypto.randomUUID()});await show("support");})));
          stage.append(node("h2","Заявки на восстановление"));table(await get("/access-requests"),{store_id:"Магазин",ticket:"Заявка",created_at:"Создана",used_at:"Исполнена"});}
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
        view("Выпуски Desktop и Android","Загрузка и подпись проверяются сервером до начала распространения.");
        stage.append(button("Новый выпуск",()=>form("Карточка выпуска",
          [["platform","Платформа","Desktop"],["version","Версия"],["fileName","Имя EXE или APK"],["sha256","SHA-256"],
           ["signature","Подпись RSA-PSS"],["signerKeyId","ID доверенного ключа"],["apiMin","Минимальная версия API",1,"number"],
           ["apiMax","Максимальная версия API",1,"number"],["changes","Список изменений","","textarea"]],async d=>{
             await mutation("/releases",{...d,id:crypto.randomUUID(),apiMin:Number(d.apiMin),apiMax:Number(d.apiMax)});await show("releases");
           })));
        stage.append(node("h2","Установленные версии"));
        table(await get("/installations"),{name:"Касса",platform:"Платформа",client_version:"Версия",update_error:"Ошибка обновления",freshness:"Данные"});
        stage.append(node("h2","Карточки выпусков"));
        table(await get("/releases"),{version:"Версия",platform:"Платформа",channel:"Распространение",sha256:"SHA-256"},(release,cell)=>{
          cell.append(button("Карточка",async()=>{view(release.platform+" "+release.version);stage.append(details(release,{file_name:"Файл",sha256:"SHA-256",signer_key_id:"Ключ подписи",changes:"Изменения",api_min:"API от",api_max:"API до",channel:"Канал"}));
            if(release.channel==="draft"){
              const file=node("input");file.type="file";file.accept=release.platform==="Desktop"?".exe":".apk";
              stage.append(file,button("Загрузить и проверить",async()=>withError(async()=>{
                if(!file.files[0])return;
                await api.uploadRelease(release.id,file.files[0]);await show("releases");
              })));
            }
            for(const channel of ["test","groups","stopped"])stage.append(button(text(channel),()=>form("Распространение",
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
        view("Журнал действий");
        const filter=node("div","","ops-toolbar"),inputs=["store","actor","action","result","from","to","device","register"].map((key,i)=>{
          const input=node("input");input.name=key;input.placeholder=["ID магазина","Автор","Действие","Результат","Дата от","Дата до","ID устройства","ID кассы"][i];
          if(i===4||i===5)input.type="datetime-local";filter.append(input);return input;});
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
    table(await get("/audit"+params),{occurred_at:"Дата",subject:"Автор",store_id:"Магазин",action:"Действие",result:"Результат",reason:"Причина"});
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
