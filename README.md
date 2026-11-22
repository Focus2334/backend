# CloudMediaVortex — инструкция по запуску и проверке

Микросервисная платформа асинхронной конвертации медиафайлов:
**IdentityService** (регистрация и JWT), **MediaManagerService** (WebAPI + SignalR), **MediaWorkerService** (worker), PostgreSQL, RabbitMQ.

## 0. Предварительные требования

- **.NET SDK 10** (`dotnet --list-sdks` должен показать 10.x).
- **Docker Desktop** запущен (демон отвечает на `docker info`).
- **ffmpeg** в `PATH` (или укажите путь в `Ffmpeg:BinaryPath`; для прогона без ffmpeg установите `Ffmpeg:Enabled=false` — включится имитация работы).
- Свободные порты: **5000** (Manager API), **5001** (Identity API), **5433** (PostgreSQL), **5673** (RabbitMQ), **15673** (RabbitMQ UI).

> На этой машине порты 5432/5672 заняты локальными сервисами (Windows-PostgreSQL и RabbitMQ в WSL), поэтому используется смещенный маппинг. Креды инфраструктуры: `cmv / cmv_pass_dev`.
>
> **JWT-ключ:** в `appsettings.json` только плейсхолдер. Для локального запуска dev-ключ лежит в `appsettings.Development.json` (одинаковый у Identity и Manager). В других средах задавайте `Jwt__SigningKey` (не короче 32 байт) — сервисы должны использовать один и тот же ключ, issuer и audience.

## 1. Сборка решения

```bat
dotnet build
```

Ожидаемо: 0 ошибок, 0 предупреждений. Тесты: `dotnet test`.

## 2. Запуск инфраструктуры

```bat
docker compose up -d
docker compose ps
```

Оба контейнера должны быть в статусе `Up (healthy)`:

| Контейнер | Образ | Порты хоста |
|---|---|---|
| `cmv-postgres` | postgres:17-alpine | 5433 → 5432 |
| `cmv-rabbitmq` | rabbitmq:3.13-management | 5673 → 5672, 15673 → 15672 |

RabbitMQ Management UI: <http://localhost:15673> (логин `cmv`, пароль `cmv_pass_dev`).

**Если контейнеры не стартуют или появляется `28P01 password authentication failed`:**

```bat
docker compose down -v
docker compose up -d
```

(`-v` пересоздает volume — данные PostgreSQL удаляются; допустимо для dev.)

## 3. Запуск сервисов (в отдельных терминалах)

> ⚠️ **Перед `dotnet build` останавливайте запущенные сервисы** (Ctrl+C в их терминалах). Иначе получите `MSB3027/MSB3021: ... блокирует этот файл` — работающий процесс держит `Contracts.dll` в `bin`. Принудительная остановка:
> ```bat
> taskkill /F /IM IdentityService.exe /T & taskkill /F /IM MediaManagerService.exe /T & taskkill /F /IM MediaWorkerService.exe /T
> ```

Терминал 1 — IdentityService (применяет миграции схемы `identity`, слушает http://localhost:5001):

```bat
dotnet run --project src/IdentityService --no-build --urls "http://localhost:5001"
```

Терминал 2 — MediaManagerService (применяет миграции `public`, слушает http://localhost:5000):

```bat
dotnet run --project src/MediaManagerService --no-build --urls "http://localhost:5000"
```

Терминал 3 — MediaWorkerService:

```bat
dotnet run --project src/MediaWorkerService --no-build
```

Признаки успешного старта (JSON-логи в stdout):
- Identity: `Now listening on: http://localhost:5001`;
- Manager: `Now listening on: http://localhost:5000` и `Bus started: rabbitmq://localhost:5673/`;
- Worker: `Bus started: ...` и `StaleJobRecoveryService started (interval=00:05:00, threshold=00:10:00)`.

> `dotnet run` использует профиль `http` из `launchSettings.json`, поэтому окружение — `Development` и dev-JWT-ключ подхватывается автоматически.

## 4. Аутентификация и JWT

### 4.1. Регистрация

```bat
curl -s -X POST http://localhost:5001/api/auth/register ^
     -H "Content-Type: application/json" ^
     -d "{\"email\":\"user@example.com\",\"password\":\"StrongPass123\"}"
```

Ответ — **201 Created**:

```json
{"accessToken":"<JWT>","tokenType":"Bearer","expiresAt":"...","userId":"<USER_ID>","email":"user@example.com","role":"User"}
```

Пароль хэшируется PBKDF2-SHA512 (210 000 итераций); в БД хранится только хэш.

### 4.2. Логин

```bat
curl -s -X POST http://localhost:5001/api/auth/login ^
     -H "Content-Type: application/json" ^
     -d "{\"email\":\"user@example.com\",\"password\":\"StrongPass123\"}"
```

Ответ — **200 OK** с тем же набором полей. Неверные данные → **401 ProblemDetails** (без раскрытия, существует ли пользователь).

### 4.3. Текущий пользователь

```bat
curl -s http://localhost:5001/api/auth/me ^
     -H "Authorization: Bearer <JWT>"
```

```json
{"userId":"<USER_ID>","email":"user@example.com","role":"User"}
```

Сохраните токен — он нужен для всех запросов к Manager и для SignalR:

```bat
set TOKEN=<JWT>
```

### 4.4. Ошибки аутентификации

- повторная регистрация email → **409 Conflict**;
- невалидный email / короткий пароль (< 8 символов) → **400 ValidationProblem**;
- запрос к `/api/jobs` без токена или с истёкшим токеном → **401**.

## 5. Проверка основного сценария

### 5.1. Создание задачи

```bat
curl -s -X POST http://localhost:5000/api/jobs ^
     -H "Content-Type: application/json" ^
     -H "Authorization: Bearer %TOKEN%" ^
     -d "{\"sourceUrl\":\"https://example.com/video/sample.mp4\",\"targetFormat\":\"webm\"}"
```

Ответ — **201 Created**:

```json
{"id":"<JOB_ID>","userId":"<USER_ID>","status":"Pending","sourceUrl":"...","targetFormat":"webm","attempts":0,...}
```

### 5.2. Наблюдение за жизненным циклом

Сохраните `id` из ответа и опрашивайте статус:

```bat
curl -s http://localhost:5000/api/jobs/<JOB_ID> ^
     -H "Authorization: Bearer %TOKEN%"
```

Ожидаемая последовательность:

1. `Pending` — задача и команда `ProcessMediaCommand` атомарно записаны в БД (MassTransit EF Outbox), затем команда доставлена в RabbitMQ;
2. Worker в логе: `Job <JOB_ID> leased, processing started (attempt 1/4)` (Lease: атомарный `UPDATE ... WHERE status='Pending'`, `attempts` инкрементируется);
3. Worker запускает ffmpeg и логирует прогресс (`ffmpeg progress ...`); длительность зависит от размера и кодека файла;
4. Worker: `JobCompletedEvent published`; результат сохраняется в `output/` (по умолчанию);
5. Manager: `Job <JOB_ID> transitioned to Completed`;
6. `GET` возвращает `"status":"Completed"`, `"attempts":1`.

> Без установленного ffmpeg установите `"Ffmpeg": { "Enabled": false }` в `src/MediaWorkerService/appsettings.json` — воркер выполнит имитацию работы (~5 секунд).

### 5.3. История задач

```bat
curl -s "http://localhost:5000/api/jobs?skip=0&take=50" ^
     -H "Authorization: Bearer %TOKEN%"
```

Возвращаются только задачи текущего пользователя (сортировка по `createdAt` по убыванию). `take` ограничен 200.

### 5.4. Real-time уведомления (SignalR)

Hub: `ws://localhost:5000/hubs/jobs?access_token=<JWT>` — методы `SubscribeToJob("<JOB_ID>")` / `UnsubscribeFromJob(...)`.
Hub защищён `[Authorize]`; подписка на чужую задачу отклоняется (`HubException: Job not found.`).
Клиент, подписанный на свою задачу, получает событие `JobStatusChanged { jobId, status, message }` при финальной смене статуса.

### 5.5. Отрицательные проверки

```bat
:: Без токена -> 401
curl -s -X POST http://localhost:5000/api/jobs -H "Content-Type: application/json" ^
     -d "{\"sourceUrl\":\"https://example.com/f.mp4\",\"targetFormat\":\"webm\"}"

:: Неподдерживаемый формат -> 400 ValidationProblem
curl -s -X POST http://localhost:5000/api/jobs -H "Content-Type: application/json" ^
     -H "Authorization: Bearer %TOKEN%" ^
     -d "{\"sourceUrl\":\"https://example.com/f.mp4\",\"targetFormat\":\"exe\"}"

:: Невалидный URL -> 400 ValidationProblem
curl -s -X POST http://localhost:5000/api/jobs -H "Content-Type: application/json" ^
     -H "Authorization: Bearer %TOKEN%" ^
     -d "{\"sourceUrl\":\"not-a-url\",\"targetFormat\":\"mp4\"}"

:: Несуществующая (или чужая) задача -> 404 ProblemDetails
curl -s http://localhost:5000/api/jobs/00000000-0000-0000-0000-000000000000 ^
     -H "Authorization: Bearer %TOKEN%"
```

### 5.6. Журнал событий и пользователи в БД

```bat
docker exec -e PGPASSWORD=cmv_pass_dev cmv-postgres psql -U cmv -d cloudmediavortex ^
     -c "SELECT event_name, left(message,70), timestamp FROM job_events ORDER BY timestamp;"

docker exec -e PGPASSWORD=cmv_pass_dev cmv-postgres psql -U cmv -d cloudmediavortex ^
     -c "SELECT id, email, role, created_at FROM identity.users ORDER BY created_at;"
```

Ожидаемо для каждой задачи: `JobCreated` и `Completed`/`Failed` с CorrelationId.
CorrelationId сквозной: он присутствует в логах Manager (POST), Worker (lease/complete) и Manager (переход в финальный статус).

## 6. Дополнительные проверки (опционально)

- **Очереди**: в RabbitMQ UI (http://localhost:15673) видно очереди `media-processing-worker` и `media-processing-manager` с активными консьюмерами; `_error`-очереди пусты при штатной работе.
- **Cron-восстановление**: остановить Worker (Ctrl+C), создать задачу — она останется `Processing` (если успела взять lease) или `Pending`; через 10 минут после последнего обновления и на ближайшем тике (5 мин) запущенный Worker сбросит её в `Pending` **и повторно опубликует `ProcessMediaCommand`** — задача будет обработана заново (`attempts` увеличится).
- **Лимит попыток**: максимум 4 попытки (1 первичная + 3 повтора по 2 сек). Если все неуспешны — публикуется `JobFailedEvent`, статус становится `Failed`, а сообщение уходит в `media-processing-worker_error` (DLQ). Зависшая задача, исчерпавшая попытки, при Cron-скане также переводится в `Failed`.
- **Идемпотентность**: повторная доставка команды не приводит к двойной обработке — lease не берет задачи вне статуса `Pending`; повторные события завершения для финального статуса игнорируются.
- **Таймаут обработки**: `Ffmpeg:TimeoutMinutes` (по умолчанию 8) меньше порога Cron-воркера (10 мин), поэтому восстановление не пересекается с работающим ffmpeg.
- **Изоляция задач**: пользователь видит и может подписаться только на свои задачи; чужие возвращают 404 / `HubException`.

## 7. Остановка

```bat
:: Остановить сервисы: Ctrl+C в их терминалах
docker compose stop      :: остановить инфраструктуру (данные сохраняются)
docker compose down -v   :: остановить и удалить данные (полный сброс)
```

## Сводка эндпоинтов и адресов

| Что | Адрес |
|---|---|
| IdentityService API | http://localhost:5001 |
| POST /api/auth/register | регистрация + выпуск JWT |
| POST /api/auth/login | логин + выпуск JWT |
| GET /api/auth/me | данные текущего пользователя (Bearer) |
| MediaManagerService API | http://localhost:5000 |
| POST /api/jobs | создание задачи конвертации (Bearer) |
| GET /api/jobs/{id} | статус своей задачи (Bearer) |
| GET /api/jobs | история своих задач (Bearer) |
| GET /health | liveness (оба сервиса) |
| OpenAPI | http://localhost:5001/openapi/v1.json, http://localhost:5000/openapi/v1.json (Development) |
| SignalR Hub | ws://localhost:5000/hubs/jobs?access_token=... |
| RabbitMQ UI | http://localhost:15673 (cmv / cmv_pass_dev) |
| PostgreSQL | localhost:5433, БД `cloudmediavortex` (cmv / cmv_pass_dev); схемы `public`, `identity` |
