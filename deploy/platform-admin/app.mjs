import config from "./config.mjs";
import {mountOperations} from "./operations.mjs";
import {createAuth} from "./auth.mjs";
import {createPlatformApi, errorMessage, makeDemoApi, newStorePayload, ownerConflictFeedback, readStorePage, usernamePattern} from "./api.mjs";

const byId = id => document.getElementById(id);
const mode = config.mode;
const demo = mode === "demo";
const auth = createAuth(config);
const api = demo ? makeDemoApi() : createPlatformApi(config, auth.token);
let rights = {};
let stores = [];
let nextOffset = null;
let loading = false;
let editing = null;
let saving = false;
let session = 0;
let closeOperations = () => {};

const editor = byId("editor");
const ownerDialog = byId("credentials");
const fields = byId("fields");
const form = byId("editor-form");
const submit = byId("submit");

const key = store => `${store.organizationId}/${store.storeId}`;
const same = (left, right) => key(left) === key(right);
function element(tag, value = "", className = "") {
  const item = document.createElement(tag);
  item.textContent = value;
  if (className) item.className = className;
  return item;
}

function notify(message = "", error = false) {
  const notice = byId("notice");
  notice.textContent = message;
  notice.classList.toggle("error", error);
  notice.hidden = !message;
}

function renderRows() {
  const search = byId("search").value.trim().toLocaleLowerCase("ru");
  const filter = byId("owner-filter").value;
  const matches = stores.filter(store => {
    const name = `${store.storeName} ${store.organizationName}`.toLocaleLowerCase("ru");
    return name.includes(search) && (filter === "all" || Boolean(store.ownerSubject) === (filter === "owned"));
  });
  const ownedCount = stores.filter(store => store.ownerSubject).length;
  byId("count-all").textContent = stores.length;
  byId("count-owned").textContent = ownedCount;
  byId("count-unowned").textContent = stores.length - ownedCount;
  byId("table-count").textContent = `Показано ${matches.length} из ${stores.length} загруженных`;
  byId("more").hidden = nextOffset === null;
  const rows = byId("rows");
  rows.replaceChildren();
  for (const store of matches) {
    const row = element("tr");
    const storeCell = element("td");
    const title = element("div", "", "store-cell");
    const icon = element("span", store.storeName?.trim().slice(0, 1).toLocaleUpperCase("ru") || "К", "store-icon");
    icon.setAttribute("aria-hidden", "true");
    title.append(icon, element("span", store.storeName));
    storeCell.append(title);
    const status = element("td");
    status.append(element("span", store.ownerSubject ? "Назначен" : "Не назначен",
      store.ownerSubject ? "pill owned" : "pill unowned"));
    const actions = element("td", "", "row-actions");
    if (rights.canWrite === true) {
      const rename = element("button", "Переименовать", "text-button");
      rename.addEventListener("click", () => openEditor("rename", store));
      const owner = element("button", store.ownerSubject ? "Заменить владельца" : "Создать владельца", "text-button");
      owner.addEventListener("click", () => openEditor("owner", store));
      actions.append(rename, owner);
    }
    row.append(storeCell, element("td", store.organizationName), status, element("td", store.timeZone), actions);
    rows.append(row);
  }
  if (!matches.length) {
    const row = element("tr");
    const message = element("td", loading ? "Загрузка магазинов…" :
      (search || filter !== "all" ? "По заданным условиям магазинов нет." : "Тестовых магазинов пока нет."), "empty");
    message.colSpan = 5;
    row.append(message);
    rows.append(row);
  }
}

async function loadStores(offset = 0, preserveLoaded = false) {
  if (loading || rights.canRead !== true) return;
  loading = true;
  const activeSession = session;
  const merge = offset > 0 || preserveLoaded;
  byId("reload").disabled = true;
  byId("more").disabled = true;
  renderRows();
  try {
    const page = readStorePage(await api.list(offset), offset);
    if (activeSession !== session) return;
    const current = new Map((merge ? stores : []).map(store => [key(store), store]));
    for (const item of page.items) current.set(key(item), item);
    stores = [...current.values()];
    nextOffset = page.next;
  } catch (error) {
    if (activeSession !== session) return;
    if (error.status === 401) endSession("Сеанс истёк. Войдите снова.");
    else if (error.status === 403) {
      rights = {};
      stores = [];
      nextOffset = null;
      closeEditor();
      closeCredentials();
      notify();
      showGate("Нет доступа к платформе", "Сервер отказал в доступе к списку магазинов.", false);
    }
    else notify(errorMessage(error), true);
  } finally {
    loading = false;
    byId("reload").disabled = false;
    byId("more").disabled = false;
    renderRows();
  }
}

function showGate(title, description, signIn) {
  byId("gate-title").textContent = title;
  byId("gate-copy").textContent = description;
  byId("gate").hidden = false;
  byId("gate-action").hidden = !signIn;
  byId("gate-action").textContent = "Войти в платформу";
  byId("content").hidden = true;
  byId("create").hidden = true;
}

function cleanCredentials() {
  for (const id of ["credential-store", "credential-login", "credential-password", "copy-status"]) {
    byId(id).textContent = "";
  }
}

function closeCredentials() {
  cleanCredentials();
  if (ownerDialog.open) ownerDialog.close();
}

function endSession(message) {
  session++;
  closeOperations();
  auth.clear();
  rights = {};
  stores = [];
  nextOffset = null;
  editing = null;
  editor.close();
  fields.replaceChildren();
  closeCredentials();
  renderRows();
  notify();
  byId("mode").hidden = true;
  byId("logout").hidden = true;
  showGate("Вход в платформу", message, true);
}

async function start() {
  if (!demo && mode !== "api") {
    showGate("Ошибка настройки", "Укажите режим работы панели.", false);
    return;
  }
  try {
    if (!demo) {
      await auth.callback();
      if (!await auth.token()) {
        showGate("Вход в платформу", "Войдите через сервис идентификации «Кассы».", true);
        return;
      }
    }
    rights = await api.me();
    byId("logout").hidden = demo;
    if (rights?.canRead !== true) {
      showGate("Нет доступа к платформе", "Для просмотра требуется глобальное право чтения платформы.", false);
      return;
    }
    byId("mode").textContent = demo ? "Демо-режим" : (rights.canWrite === true ? "Тестовые магазины" : "Только чтение");
    byId("mode").hidden = false;
    byId("create").hidden = rights.canWrite !== true;
    byId("gate").hidden = true;
    byId("content").hidden = false;
    const operations = await mountOperations(api, endSession);
    if (operations) {
      closeOperations = operations;
      byId("gate").hidden = true;
      byId("create").hidden = true;
    } else {
      await loadStores();
    }
  } catch (error) {
    if (error.status === 401) endSession("Сеанс истёк. Войдите снова.");
    else showGate("Не удалось открыть платформу", error.status === 403
      ? "Сервер отказал в доступе к платформе."
      : "Вход или проверка прав не завершились. Проверьте настройки подключения и повторите вход.", !demo);
  }
}

function addField(name, title, initial = "", options = {}) {
  const label = element("label", title);
  const input = document.createElement("input");
  input.name = name;
  input.value = initial;
  input.required = options.required !== false;
  input.type = options.type ?? "text";
  input.autocomplete = "off";
  if (options.max) input.maxLength = options.max;
  if (options.pattern) input.pattern = options.pattern;
  label.append(input);
  if (options.hint) label.append(element("small", options.hint));
  fields.append(label);
  return input;
}

function writeFormError(message = "", fieldNames = []) {
  const warning = byId("form-error");
  warning.textContent = message;
  warning.hidden = !message;
  for (const input of fields.querySelectorAll("input")) {
    if (fieldNames.some(name => name.toLowerCase().split(".").at(-1) === input.name.toLowerCase())) {
      input.setAttribute("aria-invalid", "true");
      input.setAttribute("aria-describedby", "form-error");
    } else {
      input.removeAttribute("aria-invalid");
      input.removeAttribute("aria-describedby");
    }
  }
}

function openEditor(action, store = null) {
  if (rights.canWrite !== true || (store && store.isTest !== true)) return;
  editing = {action, store, ids: null};
  fields.replaceChildren();
  writeFormError();
  const replace = Boolean(store?.ownerSubject);
  byId("editor-title").textContent = {
    create: "Создать тестовый магазин", rename: "Переименовать магазин",
    owner: replace ? "Заменить владельца" : "Создать владельца"
  }[action];
  byId("editor-description").textContent = store ? store.storeName : "";
  submit.textContent = action === "create" ? "Создать и продолжить"
    : action === "rename" ? "Сохранить название" : replace ? "Подтвердить замену" : "Создать аккаунт";
  if (action === "create") {
    addField("organizationName", "Название организации");
    addField("storeName", "Название магазина");
    addField("timeZone", "Часовой пояс", "Asia/Tashkent");
  } else if (action === "rename") {
    addField("name", "Новое название", store.storeName);
  } else {
    addField("username", "Логин", "", {pattern: "[A-Za-z0-9._\\-]{3,64}", max: 64,
      hint: "3–64 символа. Латинские буквы, цифры, точка, дефис и подчёркивание."});
    addField("firstName", "Имя");
    addField("lastName", "Фамилия");
    addField("email", "Email владельца (необязательно)", "", {type: "email", required: false});
  }
  const reasons = {
    create: "Создание тестового магазина", rename: "Переименование тестового магазина",
    owner: replace ? "Замена владельца тестового магазина" : "Создание владельца тестового магазина"
  };
  addField("reason", "Причина", reasons[action]);
  editor.showModal();
  fields.querySelector("input").focus();
}

function formValues() {
  const values = Object.fromEntries([...new FormData(form)].map(([name, value]) => [name, value.trim()]));
  const empty = [...fields.querySelectorAll("input[required]")].find(input => !values[input.name]);
  if (empty) {
    writeFormError("Заполните обязательное поле.", [empty.name]);
    empty.focus();
    return null;
  }
  if (values.username && !usernamePattern.test(values.username)) {
    writeFormError("Проверьте формат логина.", ["username"]);
    return null;
  }
  if (values.timeZone) {
    try {
      new Intl.DateTimeFormat("ru", {timeZone: values.timeZone});
    } catch {
      writeFormError("Укажите часовой пояс, например Asia/Tashkent.", ["timeZone"]);
      return null;
    }
  }
  return values;
}

function showCredentials(result, store) {
  byId("credential-store").textContent = store.storeName;
  byId("credential-login").textContent = result.username;
  byId("credential-password").textContent = result.temporaryPassword;
  ownerDialog.showModal();
}

async function handleFailure(error, current, input) {
  if (error.status === 401) {
    endSession("Сеанс истёк. Войдите снова и проверьте результат перед повтором.");
    return;
  }
  if (error.status === 403) {
    rights.canWrite = false;
    byId("create").hidden = true;
    byId("mode").textContent = "Только чтение";
    closeEditor();
    renderRows();
    notify(errorMessage(error), true);
    return;
  }
  if (["test_store_not_found", "platform_owner_already_assigned", "platform_owner_changed"].includes(error.code)
      || (error.status === 409 && current.action === "rename")) {
    closeEditor();
    await loadStores();
    notify(errorMessage(error), true);
    return;
  }
  const conflict = current.action === "owner" ? ownerConflictFeedback(error, input.email) : null;
  const invalid = conflict?.fields ?? error.fields;
  writeFormError(conflict?.message ?? errorMessage(error), invalid);
  if (invalid?.length) fields.querySelector('[aria-invalid="true"]')?.focus();
}

function closeEditor() {
  editing = null;
  editor.close();
  fields.replaceChildren();
}

form.addEventListener("submit", async event => {
  event.preventDefault();
  if (saving || rights.canWrite !== true || !editing) return;
  writeFormError();
  const input = formValues();
  if (!input) return;
  const current = editing;
  const activeSession = session;
  saving = true;
  submit.disabled = true;
  submit.setAttribute("aria-busy", "true");
  try {
    if (current.action === "create") {
      current.ids ??= [crypto.randomUUID(), crypto.randomUUID()];
      let nextId = 0;
      const payload = newStorePayload(input, () => current.ids[nextId++]);
      await api.newStore(payload);
      if (session !== activeSession) return;
      closeEditor();
      notify("Магазин создан. Назначьте владельца сейчас или вернитесь к этому позже.");
      const created = {organizationId: payload.organizationId, organizationName: payload.organizationName,
        storeId: payload.storeId, storeName: payload.storeName, timeZone: payload.timeZone,
        ownerSubject: null, isTest: true};
      const previous = stores.find(item => same(item, created));
      if (!previous) stores.push(created);
      renderRows();
      await loadStores(0, true);
      if (session !== activeSession) return;
      openEditor("owner", stores.find(store => same(store, created)) ?? created);
    } else if (current.action === "rename") {
      await api.rename(current.store, input.name, input.reason);
      if (session !== activeSession) return;
      closeEditor();
      notify("Название магазина обновлено.");
      await loadStores();
    } else {
      const result = await api.owner(current.store, input);
      if (session !== activeSession) return;
      closeEditor();
      if (result?.passwordTemporary === true && typeof result.temporaryPassword === "string" &&
          result.temporaryPassword && typeof result.username === "string") {
        showCredentials(result, current.store);
      } else {
        notify("Сервер не вернул временный пароль в ожидаемом формате. Проверьте статус владельца.", true);
      }
      if (!Array.isArray(result?.requiredActions) ||
          result.requiredActions.length !== 1 || result.requiredActions[0] !== "UPDATE_PASSWORD") {
        notify("Сервер вернул неожиданные требования первого входа. Проверьте настройки учётной записи.", true);
      }
      await loadStores();
    }
  } catch (error) {
    if (session === activeSession) await handleFailure(error, current, input);
  } finally {
    saving = false;
    submit.disabled = false;
    submit.removeAttribute("aria-busy");
  }
});

for (const button of editor.querySelectorAll("[data-close]")) {
  button.addEventListener("click", () => { if (!saving) closeEditor(); });
}
editor.addEventListener("cancel", event => {
  event.preventDefault();
  if (!saving) closeEditor();
});

for (const [button, value, message] of [
  ["copy-login", "credential-login", "Логин скопирован."],
  ["copy-password", "credential-password", "Пароль скопирован."]
]) {
  byId(button).addEventListener("click", async () => {
    if (!ownerDialog.open || !byId(value).textContent) return;
    try {
      await navigator.clipboard.writeText(byId(value).textContent);
      if (ownerDialog.open) byId("copy-status").textContent = message;
    } catch {
      if (ownerDialog.open) byId("copy-status").textContent = "Браузер не разрешил копирование.";
    }
  });
}

ownerDialog.addEventListener("close", cleanCredentials);
ownerDialog.addEventListener("cancel", event => { event.preventDefault(); closeCredentials(); });
byId("close-credentials").addEventListener("click", closeCredentials);
byId("done-credentials").addEventListener("click", closeCredentials);
window.addEventListener("pagehide", closeCredentials);
byId("create").addEventListener("click", () => openEditor("create"));
byId("reload").addEventListener("click", () => { notify(); loadStores(); });
byId("more").addEventListener("click", () => { if (nextOffset !== null) loadStores(nextOffset); });
byId("search").addEventListener("input", renderRows);
byId("owner-filter").addEventListener("change", renderRows);
byId("logout").addEventListener("click", () => endSession("Вы вышли из панели."));
byId("gate-action").addEventListener("click", async event => {
  const button = event.currentTarget;
  button.disabled = true;
  try {
    await auth.signIn();
  } catch {
    notify("Не удалось открыть страницу входа. Проверьте адрес возврата и настройки OIDC.", true);
  } finally {
    button.disabled = false;
  }
});

start();
