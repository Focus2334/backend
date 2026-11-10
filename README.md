# CloudMediaVortex — инструкция по запуску и проверке

Микросервисная платформа асинхронной конвертации медиафайлов: MediaManagerService (WebAPI) + MediaWorkerService (worker), PostgreSQL, RabbitMQ.

## 0. Предварительные требования

- **.NET SDK 10** (`dotnet --list-sdks` должен показать 10.x).
- **Docker Desktop** запущен (демон отвечает на `docker info`).
- Свободные порты: **5000** (API), **5433** (PostgreSQL), **5673** (RabbitMQ), **15673** (RabbitMQ UI).

> На этой машине порты 5432/5672 заняты локальными сервисами (Windows-PostgreSQL и RabbitMQ в WSL), поэтому используется смещенный маппинг. Креды инфраструктуры: `cmv / cmv_pass_dev`.

## 1. Сборка решения

```bat
dotnet build
```

Ожидаемо: 0 ошибок, 0 предупреждений.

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
> taskkill /F /IM MediaManagerService.exe /T & taskkill /F /IM MediaWorkerService.exe /T
> ```

Терминал 1 — MediaManagerService (применяет EF-миграции при старте, слушает http://localhost:5000):

```bat
dotnet run --project src/MediaManagerService --no-build --urls "http://localhost:5000"
```

Терминал 2 — MediaWorkerService:

```bat
dotnet run --project src/MediaWorkerService --no-build
```

Признаки успешного старта (JSON-логи в stdout):
- Manager: `Now listening on: http://localhost:5000` и `Bus started: rabbitmq://localhost:5673/`;
- Worker: `Bus started: ...` и `StaleJobRecoveryService started (interval=00:05:00, threshold=00:10:00)`.

> Если RabbitMQ был перезапущен после старта сервисов — MassTransit сам переподключается (в логах будут `Retrying: Broker unreachable` до восстановления). При полной недоступности брокера более минуты — проверьте `docker compose ps` и перезапустите сервисы.

## 4. Проверка основного сценария

### 4.1. Создание задачи

```bat
curl -s -X POST http://localhost:5000/api/jobs ^
     -H "Content-Type: application/json" ^
     -d "{\"sourceUrl\":\"https://example.com/video/sample.mp4\",\"targetFormat\":\"webm\"}"
```

Ответ — **201 Created**:

```json
{"id":"<JOB_ID>","status":"Pending","sourceUrl":"...","targetFormat":"webm","attempts":0,...}
```

### 4.2. Наблюдение за жизненным циклом

Сохраните `id` из ответа и опрашивайте статус:

```bat
curl -s http://localhost:5000/api/jobs/<JOB_ID>
```

Ожидаемая последовательность (примерно 5–6 секунд):

1. `Pending` — задача в очереди RabbitMQ;
2. Worker в логе: `Job <JOB_ID> leased, processing started` (Lease: атомарный `UPDATE ... WHERE status='Pending'`, `attempts` инкрементируется);
3. через ~5 сек имитации работы Worker: `JobCompletedEvent published`;
4. Manager: `Job <JOB_ID> transitioned to Completed`;
5. `GET` возвращает `"status":"Completed"`, `"attempts":1`.

### 4.3. Real-time уведомления (SignalR)

Hub: `ws://localhost:5000/hubs/jobs` — методы `SubscribeToJob("<JOB_ID>")` / `UnsubscribeFromJob(...)`. Клиент, подписанный на задачу, получает событие `JobStatusChanged { jobId, status, message }` при каждой смене статуса.

### 4.4. Отрицательные проверки

```bat
:: Неподдерживаемый формат -> 400 ValidationProblem
curl -s -X POST http://localhost:5000/api/jobs -H "Content-Type: application/json" ^
     -d "{\"sourceUrl\":\"https://example.com/f.mp4\",\"targetFormat\":\"exe\"}"

:: Невалидный URL -> 400 ValidationProblem
curl -s -X POST http://localhost:5000/api/jobs -H "Content-Type: application/json" ^
     -d "{\"sourceUrl\":\"not-a-url\",\"targetFormat\":\"mp4\"}"

:: Несуществующая задача -> 404 ProblemDetails
curl -s http://localhost:5000/api/jobs/00000000-0000-0000-0000-000000000000
```

### 4.5. Журнал событий в БД

```bat
docker exec -e PGPASSWORD=cmv_pass_dev cmv-postgres psql -U cmv -d cloudmediavortex ^
     -c "SELECT event_name, left(message,70), timestamp FROM job_events ORDER BY timestamp;"
```

Ожидаемо для каждой задачи: `JobCreated` и `Completed`/`Failed` с CorrelationId.

CorrelationId сквозной: он присутствует в логах Manager (POST), Worker (lease/complete) и Manager (переход в финальный статус) — можно собирать цепочку одним grep'ом по JSON-логам.

## 5. Дополнительные проверки (опционально)

- **Очереди**: в RabbitMQ UI (http://localhost:15673) видно очереди `media-processing-worker` и `media-processing-manager` с активными консьюмерами; `_error`-очереди пусты.
- **Cron-восстановление**: остановить Worker (Ctrl+C), создать задачу — она останется `Processing` (если успела взять lease) или `Pending`; через 10 минут после последнего обновления и на ближайшем тике (5 мин) запущенный Worker сбросит её в `Pending` и обработает повторно (`attempts=2`).
- **Идемпотентность**: повторная доставка команды не приводит к двойной обработке — lease не берет задачи вне статуса `Pending`.

## 6. Остановка

```bat
:: Остановить сервисы: Ctrl+C в их терминалах
docker compose stop      :: остановить инфраструктуру (данные сохраняются)
docker compose down -v   :: остановить и удалить данные (полный сброс)
```

## Сводка эндпоинтов и адресов

| Что | Адрес |
|---|---|
| MediaManagerService API | http://localhost:5000 |
| POST /api/jobs | создание задачи конвертации |
| GET /api/jobs/{id} | статус задачи |
| GET /health | liveness |
| OpenAPI | http://localhost:5000/openapi/v1.json (в Development) |
| SignalR Hub | http://localhost:5000/hubs/jobs |
| RabbitMQ UI | http://localhost:15673 (cmv / cmv_pass_dev) |
| PostgreSQL | localhost:5433, БД `cloudmediavortex` (cmv / cmv_pass_dev) |
