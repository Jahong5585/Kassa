# Интеграция платформенных операций 049

Дата проверки: 27 ноября 2026. Ветка: `codex/platform-operations-049`.

## Итог

Пакет 049 перенесён поверх актуальной серверной линии 0.8.57 (исходный коммит `148457c`) без замены более новых изменений выбора свободной кассы и привязки устройства. После локальной проверки и отдельного разрешения владельца миграция и API развёрнуты в production.

Production API использует образ `sha256:8cbb42e9b72e44bd580b9e5e5dde8c227b4194b9959ddaaa5c73a51b3e35247f`. Предыдущий образ сохранён тегом `kasa-production-api:rollback-pre-049-20261127`. Preflight выявил восемь активных привязок кассы `kassa2`; открытых смен и действующих операторских сессий у неё не было. Сохранена наиболее свежая привязка, семь старых отозваны с технической причиной и семью событиями платформенного аудита. После этого миграция 049 применена, а уникальный индекс допускает только одну действующую привязку на кассу.

## Что существовало и что изменено

| Операция | Существовало | Состояние до 049 | Результат ветки |
|---|---:|---|---|
| `GET /v1/platform/me` | да | рабочая проверка `platform_staff` | повторно используется без ослабления MFA/FIDO2/USB |
| Старые магазины/owner-account | частично | отдельные platform API | переиспользованы provisioner и optimistic concurrency |
| Привязки касс и список свободных касс | да | актуальная реализация 0.8.57 | сохранена; чужая занятая касса исключена из списка |
| `/v1/platform/operations/status`, `team`, `me` | нет | отсутствовали | добавлены, DTO состояния типизирован |
| `/v1/platform/operations/stores*` | нет | отсутствовали | добавлены поиск, создание, имя, статус, владелец, recovery |
| `/v1/platform/operations/stores/{store}/registers*` | нет | отсутствовали | добавлены карточки, отзыв и подтверждённый перенос |
| `/v1/platform/operations/incidents*`, `scan` | нет | отсутствовали | добавлены мониторинг, дедупликация, закрытие и acknowledge |
| `POST /v1/register/heartbeat` | нет | отсутствовал | добавлен для операторской сессии и привязки устройства |
| `/v1/platform/operations/support*` | нет | отсутствовали | добавлен временный доступ строго к org/store |
| Supplier operations/invite | частично | trade_links и supplier API уже были | добавлена platform-обвязка без второй модели разрешений |
| Common catalog operations | нет | отсутствовали | предложения, review, rename, preview+merge |
| Release operations/installations | нет | отсутствовали | подпись, файл, rollout, stop, выдача по магазину |
| Backup results/audit | частично | старые события и backup-команда | добавлены единый read model и узкая DB-функция отчёта |
| Пагинация списков | нет | жёсткие `LIMIT 100/200/500` в пакете | `offset`, `limit` 1..200, `X-Next-Offset` |
| CORS панели | нет | не был настроен | точный allowlist origin, без wildcard и credentials |
| Хранилище выпусков | требовало настройки | локальный каталог контейнера | постоянный приватный volume в production Compose |

Формат существующих бизнес-ответов остаётся camelCase. Диагностические карточки сохраняют ожидаемый панелью snake_case и теперь описаны конкретными схемами `PlatformRegisterCard`, `PlatformIncidentCard` и `PlatformInstallation` в OpenAPI.

## API 049

Префикс панели: `/v1/platform/operations`.

- `GET /me`, `/status`, `/team`
- `GET|POST /stores`
- `PUT /organizations/{org}/stores/{store}/name`
- `POST /organizations/{org}/stores/{store}/status`
- `POST /organizations/{org}/stores/{store}/owner-account`
- `POST /organizations/{org}/stores/{store}/recovery`
- `GET|POST /access-requests`
- `GET /stores/{store}/registers`
- `POST /stores/{store}/registers/{register}/revoke`
- `POST /stores/{store}/registers/{register}/transfer`
- `GET /incidents`, `POST /incidents/{id}/acknowledge`, `POST /scan`
- `GET|POST /support`, `POST /support/{id}/revoke`
- `GET /suppliers`, `POST /suppliers/{id}/status`, `POST /suppliers/{id}/invite`
- `GET /catalog`, `/catalog/proposals`, `/catalog/merge-preview`
- `POST /catalog/proposals/{id}`, `/catalog/merge`; `PUT /catalog/{id}/name`
- `GET|POST /releases`, `PUT /releases/{id}/file`, `POST /releases/{id}/rollout`
- `GET /installations`, `GET|POST /backups`, `GET /audit`

Дополнительные клиентские маршруты:

- `POST /v1/register/heartbeat`
- `POST /v1/common-catalog/proposals`
- `GET /v1/stores/{store}/updates`
- `GET /v1/stores/{store}/updates/{id}/file`
- `POST /v1/supplier-trade/accept-invite`
- `POST /v1/stores/{store}/access-recovery-requests`

Все списки панели принимают `offset` и `limit` там, где объём не ограничен одним объектом. Ответ остаётся массивом для совместимости; наличие следующей страницы передаётся заголовком `X-Next-Offset`. Для 429 сервер и OpenAPI возвращают `Retry-After`; автоматический повтор мутаций запрещён.

## Heartbeat и клиенты

`POST /v1/register/heartbeat` требует:

- `Authorization: Bearer <access_token>`;
- `X-Operator-Session`;
- `X-Register-Id`;
- `X-Register-Device-Token`.

Тело: `deviceId`, `platform` (`Desktop` или `Android`), `clientVersion`, `pendingCount`, необязательные `oldestPendingAt`, `errorCode`, `requestId`, `updateError`.

Heartbeat проверяет организацию, магазин, кассу, deviceId, серверную операторскую сессию и действующую привязку. Техническая отправка не выдаёт владельцу, администратору или приёмщику роль кассира. Бизнес-продажа по-прежнему отдельно требует активную роль cashier и назначение кассира. Старые Desktop продолжают использовать `X-Register-Key`; новые клиенты могут использовать отзываемый `X-Register-Device-Token`.

Desktop/Android должны отправлять heartbeat после запуска и периодически, сохранять исходную очередь на исходной кассе, перечитывать список свободных касс после 409 и не считать отсутствие телеметрии исправным состоянием. Клиент обновления обязан дополнительно проверить Authenticode или APK signer; серверная RSA-PSS подпись не заменяет нативную подпись пакета.

## Фактические проверки

| Проверка | Результат |
|---|---:|
| Сборка .NET 10 | 0 ошибок, 0 предупреждений |
| Kasa.Api.Tests | 22/22 |
| HTTP + PostgreSQL 17 | 53/53 |
| Миграция 049 при дубликатах | отклонена атомарно, обе записи сохранены |
| Веб unit | 23/23 |
| Веб Edge/Playwright | 12/12 |
| `pg_dump -Fc` + `pg_restore` | отдельная база, контрольные хеши совпали |
| OpenAPI локального API | HTTP 200, 235 paths, 276 operations |
| Локальный health/site | API 200, сайт 200 |
| Production health/site | API 200, панель 200 |
| Production OpenAPI | 235 paths, 276 operations, 32 platform operations paths |
| Production auth smoke | `/v1/platform/me`, operations `me` и `status` — HTTP 200 |
| Production anonymous checks | platform operations и heartbeat — HTTP 401 |
| Production CORS | exact origin `https://kassa.qr-space.uz`, preflight 204 |

HTTP-набор использует два магазина, разных владельцев, владельца со второй точкой, support/release/administrator и поставщиков. Проверены разрешённые и запрещённые запросы, конкурентный выбор одной кассы, сохранение открытой смены при отзыве/переносе, отзыв supplier stock, истечение support, merge без изменения цен/остатков/продаж, tampered release, stop rollout, аудит без токенов и восстановление базы.

## Настройки

- `Cors:AllowedOrigins:0=https://kassa.qr-space.uz`
- `Platform:ReleaseDirectory=/app/platform-releases`
- `Platform:ReleaseSignerKeys:<key-id>` — только публичный PEM
- `Platform:Monitoring:ScanIntervalSeconds` — 60
- `Platform:Monitoring:OfflineAfterMinutes` — 15
- `Platform:Monitoring:StaleAfterMinutes` — 5
- `Platform:Monitoring:PendingCountThreshold` — 10
- `Platform:Monitoring:PendingAgeMinutes` — 5

Закрытые ключи подписи, пароли, токены, коды приглашений и строки подключения не размещаются в Git, release storage, аудит или отчёт.

## Выполненное развёртывание

1. Предыдущий образ API сохранён, полная PostgreSQL-копия создана и восстановлена в отдельную БД с владельцами и GRANT.
2. На копии подтверждён атомарный отказ 049 при конфликтующих привязках, затем проверено успешное применение после адресного разрешения конфликта.
3. Подготовлен приватный постоянный каталог выпусков и exact CORS origin панели.
4. К рабочей базе применена миграция 049 одной транзакцией.
5. Развёрнут только новый API; gateway, PostgreSQL и Keycloak не заменялись.
6. Платформенному администратору назначены роли `administrator` и `release`.
7. Панель опубликована на `https://kassa.qr-space.uz/platform-admin/`; OIDC callback и авторизованный smoke проверены.
8. Heartbeat в физических Desktop/Android остаётся поэтапной клиентской интеграцией; старый `X-Register-Key` не отключён.

Откат кода: вернуть сохранённый образ API. Миграция 049 аддитивна; таблицы и данные 049 при обычном откате не удалять. Остановить новые rollout/monitor jobs, сохранить release files и записи аудита. Откат БД из копии применять только при подтверждённой порче данных, поскольку он удалит операции после момента копирования.

## Не проверено

- Реальный browser flow Keycloak владельца с временным паролем. В коде provisioner возвращает только `UPDATE_PASSWORD`; фактическое отсутствие TOTP нужно проверить в realm.
- Реальный вход платформенного администратора с аппаратным MFA/FIDO2/USB. Серверные отрицательные тесты без аппаратных признаков проходят.
- Физические Desktop и Android, нативная установка обновления и сохранение локальной офлайн-очереди.
- Настоящее Windows-задание резервного копирования и внешнее защищённое хранилище.
- Физическая отправка heartbeat и телеметрии установленными Desktop/Android.

Тарифы, подписки и оплата не затрагивались.
