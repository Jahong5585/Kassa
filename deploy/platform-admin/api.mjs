export const usernamePattern = /^[A-Za-z0-9._-]{3,64}$/;

export class ApiError extends Error {
  constructor(status, code = "", fields = []) {
    super("Platform request failed");
    this.status = status;
    this.code = code;
    this.fields = fields;
  }
}

const storesPath = "/v1/platform/stores";
const storeKey = store => `${store.organizationId}/${store.storeId}`;
const storePath = store => "/v1/platform/organizations/" +
  encodeURIComponent(store.organizationId) + "/stores/" + encodeURIComponent(store.storeId);

export function createPlatformApi(config, getToken, send = fetch) {
  const base = new URL(config.apiBase);
  if (base.protocol !== "https:" || base.username || base.password) {
    throw new Error("Invalid API origin");
  }
  async function request(path, method = "GET", payload) {
    let token = await getToken(false);
    if (!token) throw new ApiError(401);
    const body = payload ? JSON.stringify(payload) : undefined;
    const execute = current => {
      const headers = {Authorization: `Bearer ${current}`, Accept: "application/json"};
      if (payload) headers["Content-Type"] = "application/json";
      return send(new URL(path, base), {
        method, headers, body,
        cache: "no-store", credentials: "omit", redirect: "error", referrerPolicy: "no-referrer"
      });
    };
    let response = await execute(token);
    if (response.status === 401 && (token = await getToken(true))) response = await execute(token);
    if (!response.ok) {
      const details = await response.json().catch(() => ({}));
      const code = typeof details?.code === "string" ? details.code : "";
      const errors = details?.errors;
      const fields = errors && typeof errors === "object" && !Array.isArray(errors) ? Object.keys(errors) : [];
      throw new ApiError(response.status, code, fields);
    }
    if (response.status === 204) return null;
    const responseBody = await response.text();
    return responseBody ? JSON.parse(responseBody) : null;
  }
  return {
    me: () => request("/v1/platform/me"),
    operations: (path, method = "GET", body) => request("/v1/platform/operations" + path, method, body),
    uploadRelease: async (id, file) => {
      let token = await getToken(false);
      if (!token) throw new ApiError(401);
      const execute=current=>send(new URL("/v1/platform/operations/releases/"+encodeURIComponent(id)+"/file",base),{
        method:"PUT",body:file,headers:{Authorization:"Bearer "+current,"Content-Type":"application/octet-stream"},
        cache:"no-store",credentials:"omit",redirect:"error"
      });
      let response=await execute(token);
      if(response.status===401&&(token=await getToken(true)))response=await execute(token);
      if(!response.ok){const error=await response.json().catch(()=>({}));throw new ApiError(response.status,error.code??"");}
    },
    supplierAccount: body => request("/v1/platform/supplier-accounts", "POST", body),
    list: offset => request(`${storesPath}?offset=${offset}`),
    newStore: input => request(storesPath, "POST", input),
    rename: (store, name, reason) => request(storePath(store) + "/name", "PUT", {
      expectedVersion: store.version, name, reason
    }),
    owner: (store, input) => request(storePath(store) + "/owner-account", "POST", {
      username: input.username, firstName: input.firstName, lastName: input.lastName,
      email: input.email || null, replaceSubject: store.ownerSubject ?? null, reason: input.reason
    })
  };
}

export function newStorePayload(input, uuid = () => crypto.randomUUID()) {
  return {
    organizationId: uuid(), organizationName: input.organizationName,
    storeId: uuid(), storeName: input.storeName, timeZone: input.timeZone,
    ownerSubject: null, reason: input.reason
  };
}

export function readStorePage(page, offset) {
  // The supplied contract specifies item fields but leaves the envelope open.
  const items = Array.isArray(page) ? page : page?.items;
  if (!Array.isArray(items)) throw new Error("Unknown store list format");
  const tentative = offset + items.length;
  const next = Array.isArray(page)
    ? (items.length ? tentative : null)
    : Object.hasOwn(page, "nextOffset") ? page.nextOffset
    : (page.hasMore === true || Number.isInteger(page.total) && tentative < page.total)
      ? tentative : null;
  return {
    items: items.filter(store => store?.isTest === true && typeof store.storeId === "string" &&
      typeof store.organizationId === "string"),
    next: Number.isSafeInteger(next) && next > offset ? next : null
  };
}

export function ownerConflictFeedback(error, email) {
  if (error.status !== 409 || error.code !== "identity_username_conflict") return null;
  if (email) {
    return {
      message: "Логин или email уже используется. Очистите email или укажите другой адрес. Если ошибка повторится, выберите другой логин.",
      fields: []
    };
  }
  return {message: "Этот логин уже занят. Укажите другой.", fields: ["username"]};
}

export function errorMessage(error) {
  const messages = {
    test_store_not_found: "Магазин больше недоступен. Список будет обновлён.",
    identity_username_conflict: "Учётная запись с такими данными уже существует.",
    platform_owner_already_assigned: "У магазина уже есть владелец. Список будет обновлён. Проверьте данные и подтвердите замену.",
    platform_owner_changed: "Владелец изменился. Список будет обновлён. Проверьте данные и подтвердите замену.",
    identity_provisioning_disabled: "Создание учётных записей отключено на сервере.",
    identity_provisioning_unavailable: "Сервис входа временно недоступен. Попробуйте позже."
  };
  return Object.hasOwn(messages, error.code) ? messages[error.code] : ({
    400: "Проверьте отмеченные поля и повторите сохранение.",
    401: "Сеанс истёк. Войдите снова.",
    403: "У вашей учётной записи нет глобального права на изменение платформы.",
    404: "Операция недоступна. Проверьте версию API и обновите список магазинов.",
    409: "Данные изменились. Обновите магазин и повторите действие.",
    429: "Слишком много запросов. Подождите и повторите вручную.",
    503: "Сервис временно недоступен."
  }[error.status] ?? "Запрос не удалось завершить. Перед повтором обновите список магазинов.");
}

export function makeDemoApi() {
  const seed = [
    ["Чорсу · Касса 1", "Касса Пилот", true],
    ["Сиёб Маркет", "Самарканд Ритейл", true],
    ["Навруз Минимаркет", "Навруз Трейд", false],
    ["Восток · Тест кассы", "Андижан Пилот", false]
  ];
  const stores = seed.map(([storeName, organizationName, owned]) => ({
    storeId: crypto.randomUUID(), organizationId: crypto.randomUUID(), storeName,
    organizationName, isTest: true, timeZone: "Asia/Tashkent", version: 1,
    ownerSubject: owned ? crypto.randomUUID() : null
  }));
  const logins = new Set(["chorsu.owner", "siyob.owner"]);
  const lookup = store => {
    const result = stores.find(item => storeKey(item) === storeKey(store));
    if (!result) throw new ApiError(404, "test_store_not_found");
    return result;
  };
  return {
    me: async () => ({canRead: true, canWrite: true}),
    list: async offset => ({items: structuredClone(stores.slice(offset)), nextOffset: null}),
    newStore: async input => {
      if (!stores.some(item => storeKey(item) === storeKey(input))) {
        const {reason, ...store} = input;
        stores.push({...store, version: 1, isTest: true});
      }
    },
    rename: async (store, name) => {
      const target = lookup(store);
      if (store.version !== target.version) throw new ApiError(409);
      target.storeName = name;
      target.version++;
    },
    owner: async (store, input) => {
      const target = lookup(store);
      if (store.ownerSubject !== target.ownerSubject) {
        throw new ApiError(409, store.ownerSubject ? "platform_owner_changed" : "platform_owner_already_assigned");
      }
      if (logins.has(input.username.toLowerCase())) throw new ApiError(409, "identity_username_conflict");
      logins.add(input.username.toLowerCase());
      target.ownerSubject = crypto.randomUUID();
      target.version++;
      return {
        username: input.username, temporaryPassword: "DEMO-" + crypto.randomUUID().slice(0, 12),
        passwordTemporary: true, requiredActions: ["UPDATE_PASSWORD"]
      };
    }
  };
}
