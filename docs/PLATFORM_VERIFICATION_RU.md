# Отчёт о проверках платформы 049

26 ноября 2026. Ветка: `codex/platform-operations-049`.

Проверки выполнены на созданном локальном изолированном стенде, не на рабочем сервере. Реальные магазины и учётные записи не изменялись. API собран на .NET 10.0.404: 0 ошибок, 0 предупреждений. База: PostgreSQL 17.12; применены миграции 001–049. Каждый запуск использует новый временный кластер с динамическими loopback-портами и удаляет только его после проверки.

| Набор | Результат | Что действительно проверено |
|---|---:|---|
| HTTP + PostgreSQL | 53/53 | Реальные запросы к собранному API, реальные транзакции/блокировки, два магазина, негативные полномочия; список ниже. |
| Preflight миграции | Пройден | На отдельной базе с двумя активными привязками 049 отклонена атомарно и не отозвала ни одну запись. |
| Модульные тесты .NET | 22/22 | Существующий набор Kasa.Api.Tests на финальном коде. |
| Модульные тесты веб-панели | 23/23 | OIDC PKCE/state/issuer, токен в памяти, Bearer, ошибки API, точный subject замены, прежние функции панели. |
| Браузерные UI-тесты | 12/12 | Реальный модуль operations.mjs в Chromium, API-фикстуры; реальные DOM-формы и диалоги. |
| Визуальная проверка с локальным API | Пройдена | Навигация по разделам, карточки кассы/сбоя и создание точки. Устранена передача лишнего поля mode в строгий JSON-контракт. |
| Копирование/восстановление | Пройдено | pg_dump -Fc и pg_restore в отдельную базу; сверка хешей строк shifts, register_device_bindings, platform_incidents, platform_audit, common_products, trade_links. |

Общий каталог дополнительно проверен на непустых products, store_prices, stock_lots, sales, sale_lines: до/после объединения и переименования совпали хеши содержимого. В двух магазинах один штрихкод имеет разные цены и остатки; поставщик получает количество только разрешённого магазина.

## Матрица разделов

| Раздел | Обычный сценарий | Недостаточные права | Изоляция |
|---|---|---|---|
| Магазины | Создание, безопасный повтор, переименование, приостановка/возобновление, восстановление владельца | Обычный владелец, support, release, canWrite=false | Замена владельца не затрагивает его вторую точку; foreign-store запросы отклоняются. |
| Кассы | Гонка двух разных сеансов устройств, свободные назначенные кассы, перенос, отзыв | Недействующий токен привязки и поддержка без scope | Учитываются организация, магазин и операторский сеанс. |
| Сбои | Offline/pending, дедупликация, прежняя телеметрия после переноса, ошибка копии и устранение | Неплатформенный пользователь и support чужой точки | Фильтры и подтверждение сбоя не обходятся даже при совпавшем UUID магазина в другой организации. |
| Поставщики | Создание, приглашение, просмотр своего каталога, приостановка | Чужой supplier principal и обычный владелец для platform API | После отзыва share_stock чтение прекращается на следующем запросе; чужой магазин с тем же штрихкодом не входит в ответ. |
| Поддержка | Выдача, просмотр, отзыв, окончание срока | Мутации магазина запрещены | Только выбранная пара org/store; после срока исчезают инциденты и аудит. |
| Общий каталог | Предложения, согласование, просмотр объединения, объединение, переименование | Магазин не администрирует общий каталог | Чужое предложение отклонено; местные данные двух магазинов неизменны. Глобальные карточки по определению общие. |
| Выпуски | Подпись, checksum, тестовый этап, выбранная группа, остановка | Администратор без release не публикует, release не управляет магазинами | Второй магазин не получает выпуск группы первого; чужой владелец не читает назначения. |
| Копии/аудит | Отчёт backup/restore, узкая DB-роль, фильтры и denied/failed | Обычный владелец не администрирует резервные копии/аудит | Журнал поддержки ограничен магазином. Backup — глобальное состояние платформы, поддержки к нему нет. |

## Список проверок HTTP/PostgreSQL

1. Hardware policy rejects platform token without hardware assurance
2. Store owner cannot enter platform
3. Release manager cannot manage stores
4. Administrator lists both organizations
5. Support sees no stores without an active grant
6. Support sees only granted store
7. Support direct request to other store denied
8. Support cannot change store state
9. Support session expires on the next request
10. Support revocation applies immediately
11. Legacy platform routes cannot bypass support scope
12. Desktop/Android simultaneous claim admits exactly one device
13. Losing client refreshes its assigned free registers
14. Repeated signals are deduplicated into offline and pending incidents
15. Incident card reports stale telemetry, open shift and pending queue
16. Revoking lost device leaves open shift and stored operations untouched
17. Revoked device token cannot submit heartbeat
18. An open shift and reported pending operations prevent abandoning the original register
19. Confirmed transfer reserves the target device and preserves the same open shift
20. Incident retains original device diagnostics after binding transfer
21. Stock consent isolates two stores with matching barcodes and rejects another supplier
22. Supplier stock returns only its own catalogue
23. Revoked supplier stock permission ends on next API request
24. Supplier account suspension blocks existing OIDC principal
25. Confirmed merge preserves non-empty prices, stock, products and sale history in both stores
26. Stale merge preview cannot be replayed
27. Foreign-store catalogue proposal is denied and common rename preserves tenant-local data
28. Suspended store denies owner access until resumed
29. Store owner denied supplier, catalogue, backup and release administration
30. Platform administrator cannot publish releases without release role
31. Tampered release is rejected by checksum and signature validation
32. Release upload verifies SHA-256 and trusted RSA-PSS signature
33. Group rollout requires prior test-store rollout
34. Release group excludes the second store and foreign owners cannot query its assignments
35. Stopping rollout removes update availability and denies further downloads
36. PostgreSQL 17 dump restored to a separate database and reconciled
37. Backup and restore verification results shown through authenticated API
38. Backup failure generates one detailed notification and resolves after a successful backup
39. Audit records author and denied actions without device tokens or signing keys
40. Owner replacement preserves that identity's access to another store
41. Owner recovery requires a verified single-use request and removes previous store access
42. Existing Keycloak provisioner issues temporary password with UPDATE_PASSWORD only, secret excluded from audit
43. Supplier provisioning reuses Keycloak and invitation is account-bound, single-use and excluded from audit
44. Invalid nullable release fields return validation error
45. A read-only platform principal cannot mutate stores even with administrator role
46. Retrying store creation is idempotent and changed-body reuse conflicts
47. All administrator section read endpoints return successful responses
48. Support incident and audit reads and acknowledgements are isolated to the selected store
49. A matching store UUID in another organization cannot bypass support isolation
50. Expired support sessions stop incident and audit visibility on the next request
51. Store rename checks version and owner changes are visible in the unified audit
52. Backup job reports through a narrow database role without developer tokens or store read privileges
53. OpenAPI captured from running stand

## Браузерные сценарии

1. Открытие всех девяти разделов.
2. Отдельные занятость устройства, открытая смена, устаревшие данные и очередь в карточке кассы.
3. Подтверждение отзыва с причиной и точной версией привязки.
4. Переход из уведомления в карточку сбоя и принятие в работу.
5. Создание точки с UUID без ручного subject и без лишних UI-полей в запросе.
6. Временный пароль показывается один раз; копирование только кнопкой; после закрытия нет пароля в DOM и изменений localStorage/sessionStorage; нет TOTP-подсказки.
7. Отображение кандидатов дублей и поиск штрихкода.
8. Ошибка 429 оставляет форму открытой без автоматического повтора POST.
9. Ответ 401 инициирует повторный вход.
10. Завершение сеанса удаляет интерфейс и открытые диалоги секретов.
11. Поддержке не доступны бизнес-операции платформы и раздел выпуска.
12. Ответственный за выпуск видит выпуск, не управление магазинами.

Эти 12 UI-тестов используют явные API-фикстуры. Они не являются доказательством реального OIDC-входа или работы физической кассы. В Linux среде не было исполняемого headless Chromium в обычном shell; тот же переносимый браузерный набор выполнен через доступный браузер стенда. Неудачный запуск необеспеченного headless-драйвера в число пройденных не включён.

## Воспроизведение

Из каталога API, после установки .NET 10 и восстановления NuGet:

```sh
dotnet build src/Kasa.Api
dotnet test tests/Kasa.Api.Tests
DOTNET_BIN=/путь/к/dotnet OPENSSL_BIN=/путь/к/openssl python3 tests/run_platform_docker.py
```

Docker-runner создаёт отдельный PostgreSQL 17, применяет миграции, выполняет preflight дубликатов, тесты и восстановление, затем удаляет только свой контейнер. Тестовая аутентификация включается только для Development; ключи генерируются на время запуска и не печатаются.

В каталоге web:

```sh
node --test tests/*.test.mjs
python3 -m http.server 4173 --bind 127.0.0.1
```

Открыть `/tests/operations.browser.html` в браузере локального HTTP-сервера. Тесты используют только локальные фикстуры; после выполнения появляется JSON с count=12. Для CI также есть operations.ui.mjs: установить Playwright и браузер Chromium, затем `node tests/operations.ui.mjs`; можно указать PLAYWRIGHT_CHROMIUM_EXECUTABLE.

## Что не проверено и что ещё нужно сделать

- **Вход реального владельца через Keycloak не выполнен.** В интеграции использован существующий Keycloak Admin API fixture. Подтверждены возвращаемые UPDATE_PASSWORD и временный пароль; ни настоящая смена пароля, ни отсутствие CONFIGURE_TOTP в живом realm этим не доказаны.
- **Живой MFA-вход разработчика/системного администратора не выполнен.** В исходниках не ослаблены MFA/FIDO2/USB-проверки; отрицательные проверки токенов без аппаратных признаков проходят. Настройки realm необходимо адресно сверить на защищённом стенде.
- **Гонка Desktop/Android — два HTTP-клиента с отдельными deviceId и operator session**, не два физических устройства. Сервер допускает ровно одно; настоящие интерфейсы клиентов и сохранение их локальной очереди требуют проверки на устройствах.
- Новые heartbeat и получение/установка обновлений ещё должны быть подключены в актуальных клиентах Desktop и Android. Веб/API-код и контракт предоставлены; установщики не создавались.
- Проверена отсоединённая RSA-PSS-подпись синтетического файла. Проверки Authenticode/APK signer, настоящий процесс установки, сохранность локальной БД при обновлении и откат версии требуют нативного контура.
- Исходник существующего deploy/Manage-Kassa.ps1 backup подключён к record_platform_backup; добавлены проверки команд и уникальный временный файл. Этот PowerShell-адаптер в Windows не запускался (pwsh в среде отсутствует). Нужно проверить настоящее задание и права его DB principal после применения пакета. Восстановление рабочего дампа и параметры планировщика не менялись.
- Рабочий сервер, настройки Keycloak, внешние уведомления и опубликованная версия панели не изменены. CORS проверен локально и добавлен в production Compose, но не развёрнут. Тарифы исключены.

Пакет следует считать проверенной серверной и веб-реализацией для следующего стендового этапа, а не подтверждённым сквозным выпуском на реальные устройства. Полный регресс всех прежних бизнес-разделов и нагрузочное тестирование в данный отчёт не входят.
