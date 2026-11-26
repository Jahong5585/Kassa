# Интеграция платформенных операций 049

Дата проверки: 26 ноября 2026. Ветка: `codex/platform-operations-049`.

## Итог

Пакет 049 перенесён поверх актуальной серверной линии 0.8.57 (исходный коммит `148457c`) без замены более новых изменений выбора свободной кассы и привязки устройства. Production не изменялся. Локально работают API, PostgreSQL 17 и статическая панель.

Текущий production API использует образ `sha256:bc9d2e882fc2bab995e6d3eb18b16daea5812824b92b84a36f1c1817cac9aebc`, созданный 25 ноября 2026. На рабочей базе таблиц 049 ещё нет. Read-only preflight выявил одну группу с несколькими активными привязками одной кассы. Это блокирует применение 049 до ручной сверки с владельцем; сервер не выбирает победителя и не отзывает устройства автоматически. Локальный production gateway возвращает 401 на OpenAPI, а публичные `health` и OpenAPI из текущей среды завершились по тайм-ауту. Production не изменялся.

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

HTTP-набор использует два магазина, разных владельцев, владельца со второй точкой, support/release/administrator и поставщиков. Проверены разрешённые и запрещённые запросы, конкурентный выбор одной кассы, сохранение открытой смены при отзыве/переносе, отзыв supplier stock, истечение support, merge без изменения цен/остатков/продаж, tampered release, stop rollout, аудит без токенов и восстановление базы.

## Настройки

- `Cors:AllowedOrigins:0=https://kassa-platform-admin.svetlane.chatgpt.site`
- `Platform:ReleaseDirectory=/app/platform-releases`
- `Platform:ReleaseSignerKeys:<key-id>` — только публичный PEM
- `Platform:Monitoring:ScanIntervalSeconds` — 60
- `Platform:Monitoring:OfflineAfterMinutes` — 15
- `Platform:Monitoring:StaleAfterMinutes` — 5
- `Platform:Monitoring:PendingCountThreshold` — 10
- `Platform:Monitoring:PendingAgeMinutes` — 5

Закрытые ключи подписи, пароли, токены, коды приглашений и строки подключения не размещаются в Git, release storage, аудит или отчёт.

## Развёртывание после приёмки

1. Сохранить текущий образ API и снять согласованную PostgreSQL-копию.
2. Восстановить копию в отдельную БД и сверить критические таблицы.
3. Выполнить `db/preflight/049_platform_operations.sql`. При любой строке остановиться и согласовать правильное устройство с владельцем.
4. На копии применить 049 и выполнить smoke/integration.
5. Подготовить приватный постоянный каталог выпусков и доверенные публичные ключи; проверить CORS exact origin.
6. Применить 049 к рабочей БД одной транзакцией.
7. Развернуть только новый API, проверить health, публичный OpenAPI и отрицательные запросы.
8. Назначить адресные роли `release` и support; проверить аппаратную MFA администратора.
9. Опубликовать панель после проверки callback CORS/OIDC.
10. Подключать heartbeat в Desktop/Android поэтапно; старый `X-Register-Key` пока не отключать.

Откат кода: вернуть сохранённый образ API. Миграция 049 аддитивна; таблицы и данные 049 при обычном откате не удалять. Остановить новые rollout/monitor jobs, сохранить release files и записи аудита. Откат БД из копии применять только при подтверждённой порче данных, поскольку он удалит операции после момента копирования.

## Не проверено

- Реальный browser flow Keycloak владельца с временным паролем. В коде provisioner возвращает только `UPDATE_PASSWORD`; фактическое отсутствие TOTP нужно проверить в realm.
- Реальный вход платформенного администратора с аппаратным MFA/FIDO2/USB. Серверные отрицательные тесты без аппаратных признаков проходят.
- Физические Desktop и Android, нативная установка обновления и сохранение локальной офлайн-очереди.
- Настоящее Windows-задание резервного копирования и внешнее защищённое хранилище.
- Production-развёртывание и публичный smoke-test — не разрешались этой задачей.

Тарифы, подписки и оплата не затрагивались.
