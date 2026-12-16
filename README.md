# CloudMediaVortex — инструкция по запуску и проверке

[![ci](https://github.com/Focus2334/backend/actions/workflows/ci.yml/badge.svg)](https://github.com/Focus2334/backend/actions/workflows/ci.yml)

Микросервисная платформа асинхронной конвертации медиафайлов:
**IdentityService** (регистрация и JWT), **MediaManagerService** (WebAPI + SignalR), **MediaWorkerService** (worker), PostgreSQL, RabbitMQ.

> **Деплой в Yandex Cloud:** пошаговая инструкция — [`DEPLOY-YANDEX-CLOUD.md`](DEPLOY-YANDEX-CLOUD.md)
> (Docker-образы → Yandex Container Registry → ВМ с Docker Compose → Caddy с TLS).
> Готовые артефакты: [`Dockerfile`](Dockerfile), [`deploy/`](deploy/).
>
> **Деплой в Kubernetes:** манифесты kustomize (minikube / облако) и K8s Secrets — [`k8s/README.md`](k8s/README.md).

## 0. Предварительные требования

- **.NET SDK 10** (`dotnet --list-sdks` должен показать 10.x).
- **Docker Desktop** запущен (демон отвечает на `docker info`).
- **ffmpeg** в `PATH` (или укажите путь в `Ffmpeg:BinaryPath`; для прогона без ffmpeg установите `Ffmpeg:Enabled=false` — включится имитация работы).
- Свободные порты: **5000** (Manager API), **5001** (Identity API), **5433** (PostgreSQL), **5673** (RabbitMQ), **15673** (RabbitMQ UI), **9464** (worker `/metrics`), **16686** (Jaeger UI), **4317/4318** (OTLP), **9090** (Prometheus), **3000** (Grafana UI), **9200** (Elasticsearch), **5601** (Kibana), **9600** (Logstash HTTP-вход, опционально).

> На этой машине порты 5432/5672 заняты локальными сервисами (Windows-PostgreSQL и RabbitMQ в WSL), поэтому используется смещенный маппинг. Креды инфраструктуры: `cmv / cmv_pass_dev`.
>
> **JWT-ключ:** в `appsettings.json` только плейсхолдер. Для локального запуска dev-ключ лежит в `appsettings.Development.json` (одинаковый у Identity и Manager). В других средах задавайте `Jwt__SigningKey` (не короче 32 байт) — сервисы должны использовать один и тот же ключ, issuer и audience.

## 1. Сборка решения

```bat
dotnet build
```

Ожидаемо: 0 ошибок, 0 предупреждений. Тесты: `dotnet test`.

### 1.1. Качество кода и локальные команды

В репозитории настроены единые правила качества:

- [`Directory.Build.props`](Directory.Build.props) — `Nullable`, анализаторы .NET и **warnings-as-errors** (сборка падает на предупреждениях).
- [`.editorconfig`](.editorconfig) — стиль C#; EF-миграции помечены как сгенерированный код (не форматируются и не анализируются).
- `dotnet format --verify-no-changes` — проверка форматирования; используется в CI как lint.
- [`global.json`](global.json) — фиксация .NET SDK 10.
- [`Makefile`](Makefile) — типовые команды: `make build`, `make test`, `make lint`, `make infra-up`, `make run-manager` и др.

Уязвимые транзитивные зависимости закрываются явными pin'ами (например, `Microsoft.Bcl.Cryptography` в прикладных проектах); в CI добавлена проверка `dotnet list package --vulnerable`.

### 1.2. Тестирование и покрытие

- **Unit-тесты** (`tests/CloudMediaVortex.Tests`): валидация форматов, хэширование паролей, выпуск JWT, статистика задач, claim'ы, exception-middleware, health-проверки, лимиты обработки, имитация ffmpeg.
- **Интеграционные тесты** (`tests/CloudMediaVortex.IntegrationTests`): `WebApplicationFactory` + Testcontainers (реальные PostgreSQL и RabbitMQ) — REST-эндпоинты Identity/Manager, публикация/потребление RabbitMQ, lease/идемпотентность на БД. При отсутствии Docker тесты автоматически пропускаются.

```bat
dotnet test                                         :: все тесты
dotnet test tests\CloudMediaVortex.Tests            :: только unit
dotnet test tests\CloudMediaVortex.IntegrationTests :: только интеграционные (нужен Docker)
```

Покрытие unit-тестами (исключая EF-миграции и `Program`, см. [`coverlet.runsettings`](coverlet.runsettings)):

```bat
dotnet test tests\CloudMediaVortex.Tests -c Release ^
  --collect:"XPlat Code Coverage" --settings coverlet.runsettings --results-directory TestResults\unit
```

Ключевая бизнес-логика (валидация форматов `MediaFormats`, `PasswordHasher`, `JwtTokenService`, `JobStatsService`, `ClaimsPrincipalExtensions`, `ExceptionHandlingMiddleware`, `JobProcessingLimits`) покрыта на ~100%; инфраструктурные классы (эндпоинты, консьюмеры, хабы, сборщики метрик) проверяются интеграционными тестами.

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

### 4.5. Swagger UI

В окружении `Development` у обоих сервисов доступен интерактивный Swagger UI:

| Сервис | Swagger UI | OpenAPI-документ |
|---|---|---|
| IdentityService | <http://localhost:5001/swagger> | <http://localhost:5001/openapi/v1.json> |
| MediaManagerService | <http://localhost:5000/swagger> | <http://localhost:5000/openapi/v1.json> |

Как пользоваться:

1. Откройте Swagger UI нужного сервиса.
2. Нажмите **Authorize**, вставьте JWT (без префикса `Bearer`) и подтвердите.
3. Защищённые операции (`POST /api/jobs`, `GET /api/jobs`, `GET /api/auth/me`) помечены замком и будут отправлять `Authorization: Bearer <JWT>`.

Схема Bearer добавляется в OpenAPI через document/operation transformer, поэтому `Authorize` появляется только там, где действительно требуется токен (`register`/`login` остаются анонимными).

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

### 5.7. Статистика конвертаций

```bat
:: Сводка + срезы по форматам и дням
curl -s "http://localhost:5000/api/jobs/stats?groupBy=all" ^
     -H "Authorization: Bearer %TOKEN%"

:: Только по форматам (или ?groupBy=day)
curl -s "http://localhost:5000/api/jobs/stats?groupBy=format" ^
     -H "Authorization: Bearer %TOKEN%"

:: Период (по createdAt)
curl -s "http://localhost:5000/api/jobs/stats?from=2026-12-01T00:00:00Z&to=2026-12-31T23:59:59Z" ^
     -H "Authorization: Bearer %TOKEN%"
```

Ответ содержит `totals` (распределение по статусам), `successRate`, `avgProcessingSeconds`, `byFormat[]`, `byDay[]`, `lastJobAt`. Агрегаты строятся только по задачам текущего пользователя. `groupBy` — `all` (по умолчанию), `day` или `format`; неверное значение или `from > to` → **400 ValidationProblem**.

### 5.8. Скачивание результата

Готовый файл отдаёт MediaManagerService: `GET /api/jobs/{id}/result` (JWT + проверка владельца), только для задач в статусе `Completed`. Manager читает тот же каталог, куда пишет воркер (`Storage:OutputDirectory`; в production — общий docker volume `worker-output`, смонтированный в `/data/output`). В ответе задачи (`JobResponse`) появляется поле `downloadUrl` с относительной ссылкой.

```bat
curl -s -L -o result.webm ^
     -H "Authorization: Bearer %TOKEN%" ^
     http://localhost:5000/api/jobs/<JOB_ID>/result
```

Для `Pending`/`Processing` — **409 ProblemDetails**; для чужой/несуществующей задачи — **404**. Демо-панель для завершённых задач показывает ссылку «скачать» (файл забирается через `fetch` с заголовком `Authorization`).

### 5.9. Загрузка своего файла

Кроме конвертации по ссылке можно загрузить локальный файл: `POST /api/jobs/upload` (multipart/form-data, поля `file` и `targetFormat`, JWT). Файл сохраняется в общий каталог (`Storage:UploadsDirectory`; в production — docker volume `uploads`), а воркер читает его как локальный вход ffmpeg (в команде передаётся `SourcePath`).

```bat
curl -s -X POST http://localhost:5000/api/jobs/upload ^
     -H "Authorization: Bearer %TOKEN%" ^
     -F "file=@C:\path\video.mov" ^
     -F "targetFormat=webm"
```

Ограничения: `Storage:MaxUploadBytes` (по умолчанию 512 МБ) и `Kestrel:Limits:MaxRequestBodySize`. В демо-панели для этого есть поле выбора файла и кнопка «Загрузить и конвертировать».

### 5.10. Обновление и удаление задачи

`PATCH /api/jobs/{id}` (Bearer) — частичное обновление задачи в статусе `Pending`:

```bat
:: сменить целевой формат
curl -s -X PATCH http://localhost:5000/api/jobs/<JOB_ID> ^
     -H "Content-Type: application/json" -H "Authorization: Bearer %TOKEN%" ^
     -d "{\"targetFormat\":\"mp4\"}"

:: отменить задачу (status -> Cancelled)
curl -s -X PATCH http://localhost:5000/api/jobs/<JOB_ID> ^
     -H "Content-Type: application/json" -H "Authorization: Bearer %TOKEN%" ^
     -d "{\"cancel\":true}"
```

- разрешено только для `Pending`; иначе → **409**;
- пустое тело (нет `targetFormat` и `cancel`) → **400**; неподдерживаемый формат → **400**;
- при отмене подписчику приходит `JobStatusChanged` со статусом `Cancelled`;
- воркер проигнорирует отменённую задачу (lease берёт только `Pending`).

`DELETE /api/jobs/{id}` (Bearer) — удаляет задачу вместе с её событиями:

```bat
curl -s -X DELETE http://localhost:5000/api/jobs/<JOB_ID> -H "Authorization: Bearer %TOKEN%"
```

- успех → **204 No Content**; задача в `Processing` → **409**; чужая/несуществующая → **404**.

## 6. Дополнительные проверки (опционально)

- **Очереди**: в RabbitMQ UI (http://localhost:15673) видно очереди `media-processing-worker` и `media-processing-manager` с активными консьюмерами; `_error`-очереди пусты при штатной работе.
- **Cron-восстановление**: остановить Worker (Ctrl+C), создать задачу — она останется `Processing` (если успела взять lease) или `Pending`; через 10 минут после последнего обновления и на ближайшем тике (5 мин) запущенный Worker сбросит её в `Pending` **и повторно опубликует `ProcessMediaCommand`** — задача будет обработана заново (`attempts` увеличится).
- **Лимит попыток**: максимум 4 попытки (1 первичная + 3 повтора по 2 сек). Если все неуспешны — публикуется `JobFailedEvent`, статус становится `Failed`, а сообщение уходит в `media-processing-worker_error` (DLQ). Зависшая задача, исчерпавшая попытки, при Cron-скане также переводится в `Failed`.
- **Идемпотентность**: повторная доставка команды не приводит к двойной обработке — lease не берет задачи вне статуса `Pending`; повторные события завершения для финального статуса игнорируются.
- **Таймаут обработки**: `Ffmpeg:TimeoutMinutes` (по умолчанию 8) меньше порога Cron-воркера (10 мин), поэтому восстановление не пересекается с работающим ffmpeg.
- **Изоляция задач**: пользователь видит и может подписаться только на свои задачи; чужие возвращают 404 / `HubException`.

### 6.1. Реальный ffmpeg-прогон

1. Установите ffmpeg так, чтобы `ffmpeg` был в `PATH`, либо укажите полный путь в `Ffmpeg:BinaryPath` (или переменной окружения `Ffmpeg__BinaryPath`). Для проверки результата удобен `ffprobe`.
2. Подготовьте тестовый файл и раздайте его по HTTP:

```bat
ffmpeg -y -f lavfi -i testsrc=size=640x360:rate=25 -f lavfi -i sine=frequency=440 ^
       -t 5 -c:v libx264 -pix_fmt yuv420p -c:a aac -movflags +faststart sample.mp4
python -m http.server 8080
```

3. Создайте задачу: `sourceUrl=http://127.0.0.1:8080/sample.mp4`, `targetFormat=webm`.
4. Ожидаемо: `Processing → Completed` за несколько секунд, в логах воркера `ffmpeg progress` и `ffmpeg finished`, файл `src/MediaWorkerService/output/<jobIdN>.webm`, в `job_events` — `file:///...` URI результата.
5. Проверка результата:

```bat
ffprobe -v error -show_entries format=format_name,duration,size ^
        -show_entries stream=codec_name,codec_type,width,height ^
        -of json src/MediaWorkerService/output/<jobIdN>.webm
```

Ожидаемо для примера выше: `matroska,webm`, `duration ≈ 5`, видео `vp9` 640×360, аудио `opus`.

> ⚠️ Для MP4 по HTTP источник должен поддерживать Range-запросы (S3, nginx) либо иметь `moov` в начале файла (`-movflags +faststart`). `python -m http.server` Range не поддерживает — для локального теста используйте faststart.

## 7. Телеметрия и наблюдаемость (ТЗ п.6)

Телеметрия подключается единым проектом `CloudMediaVortex.Telemetry` для всех сервисов.

| Сигнал | Технология | Локальный UI |
|---|---|---|
| Трассировка | OpenTelemetry → OTLP → Jaeger | <http://localhost:16686> |
| Метрики | OpenTelemetry → Prometheus `/metrics` | <http://localhost:9090> |
| Дашборды/алерты | Grafana (datasource Prometheus) + правила [`prometheus/alerts.yml`](prometheus/alerts.yml) | <http://localhost:3000> |
| Логи | Serilog (JSON) → Elasticsearch | <http://localhost:5601> (Kibana) |
| Логи (опц.) | Serilog HTTP sink → Logstash → Elasticsearch | вход <http://localhost:9600> |

`docker compose up -d` поднимает не только PostgreSQL и RabbitMQ, но и Jaeger, Prometheus, Grafana, Elasticsearch, Kibana и Logstash.

### 7.1. Эндпоинты метрик

| Сервис | URL |
|---|---|
| IdentityService | <http://localhost:5001/metrics> |
| MediaManagerService | <http://localhost:5000/metrics> |
| MediaWorkerService | <http://localhost:9464/metrics> |

Проверка: `curl -s http://localhost:5000/metrics | findstr tasks_pending_total`.

### 7.2. Jaeger (распределённая трассировка)

1. Создайте задачу (раздел 5).
2. Откройте <http://localhost:16686> и выберите сервис `MediaManagerService` или `MediaWorkerService`.
3. В трейсе видна цепочка: `POST /api/jobs` → публикация MassTransit → потребление в воркере → `UPDATE jobs`. `TraceId`/`SpanId` присутствуют в логах всех сервисов (обогащение `ActivityEnricher`).

### 7.3. Prometheus (метрики)

- Бизнес-метрики: `jobs_created_total`, `jobs_completed_total`, `jobs_failed_total`, `job_processing_duration_seconds`, gauge `tasks_pending_total` / `tasks_processing_total`.
- Очереди: gauge `rabbitmq_queue_messages{queue="..."}` (при заданном `Telemetry:RabbitMq:ManagementUri`) + метрики шины MassTransit.
- Стандартные: `http_server_request_duration_*`, `dotnet_*` (GC, куча, потоки), `process_*`.
- Примеры запросов в Prometheus: `tasks_pending_total`, `rate(jobs_completed_total[5m])`, `rabbitmq_queue_messages`.
- Правила алертов: [`prometheus/alerts.yml`](prometheus/alerts.yml) монтируется в контейнер как `/etc/prometheus/alerts.yml` (см. `rule_files` в [`prometheus.yml`](prometheus.yml)). Алерты: `HighHttpErrorRate` (доля 5xx > 5%), `WorkerQueueBacklog` (очередь `media-processing-worker` > 50), `JobsFailingFrequently` (> 5 падений за 10 мин). Сработавшие — Prometheus → **Alerts**.

### 7.4. Kibana (логи)

1. Откройте <http://localhost:5601>.
2. Создайте Data View с индекс-паттерном `cmv-*` (по умолчанию `IndexFormat = cmv-{0:yyyy.MM.dd}`).
3. Логи содержат `TraceId`, `SpanId`, `CorrelationId`, `UserId`, `service.name` — можно искать по одному CorrelationId.

> В локальной среде отправка логов в Elasticsearch включена (`appsettings.Development.json` → `Telemetry:Elasticsearch:Enabled=true`). Управление: `Telemetry:Enabled`, `Telemetry:PrometheusEnabled`, `Telemetry:Elasticsearch:Enabled` в `appsettings.json`.

### 7.5. Health/readiness, метрики очередей и rate limiting

- **Liveness:** `GET /health` — тривиальная проверка «процесс жив» (все сервисы).
- **Readiness:** `GET /health/ready` — проверяет зависимости (тег `ready`): PostgreSQL во всех сервисах и дополнительно RabbitMQ в Manager и Worker. Ответ — JSON со статусом и списком проверок; HTTP `200` при доступных зависимостях, `503` — при недоступных.
- **Метрики очередей:** при заданном `Telemetry:RabbitMq:ManagementUri` публикуется gauge `rabbitmq_queue_messages{queue="..."}` (значение берётся из RabbitMQ Management API). В `appsettings.Development.json` Manager/Worker он указывает на <http://localhost:15673>.
- **Rate limiting:** `POST /api/auth/register` и `/login` ограничены fixed-window лимитом на IP (секция `RateLimiting:Auth`: `PermitLimit`, `WindowSeconds`); при превышении — `429 Too Many Requests`.
- **Трассировки SignalR:** подписка на задачу и отправка уведомления оборачиваются в спаны (`CloudMediaVortex.SignalR`), видимые в Jaeger.

### 7.6. Grafana (дашборды и алерты)

1. Откройте <http://localhost:3000> (в локальной среде `admin / admin`; в production задайте `GRAFANA_PASSWORD`).
2. Источник данных Prometheus (`http://prometheus:9090`) и дашборд **«CloudMediaVortex — обзор»** ([`grafana/dashboards/cmv-overview.json`](grafana/dashboards/cmv-overview.json)) провижнятся автоматически из [`grafana/provisioning`](grafana/provisioning).
3. Панели дашборда: `tasks_pending_total` / `tasks_processing_total`, rate `jobs_completed_total` / `jobs_failed_total`, HTTP p95 (`http_server_request_duration_seconds`), `rabbitmq_queue_messages{queue=...}`.
4. Правила алертов — [`prometheus/alerts.yml`](prometheus/alerts.yml); сработавшие видны в Prometheus → **Alerts**.

### 7.7. Logstash (опциональный канал логов)

Serilog умеет слать логи не напрямую в Elasticsearch, а через Logstash (HTTP sink → `json_lines` → Elasticsearch, индексы `cmv-*`). Это альтернатива прямой отправке (`Telemetry:Elasticsearch:Enabled`).

- Пайплайн: [`logstash/pipeline/logstash.conf`](logstash/pipeline/logstash.conf) — http input (порт 5000 контейнера) → `elasticsearch:9200`.
- Локально контейнер публикует вход на хосте как **9600** (порт 5000 занят Manager). Включение переменными окружения:
  ```bat
  set Telemetry__Logstash__Enabled=true
  set Telemetry__Logstash__Uri=http://localhost:9600
  ```
  В Docker-сети production — `http://logstash:5000`.
- Включайте **один** из каналов — `Telemetry:Elasticsearch:Enabled` **или** `Telemetry:Logstash:Enabled`, чтобы не дублировать логи в индексах.

## 8. Демонстрационный фронтенд

В каталоге [`frontend/`](frontend/) лежит минимальный схематичный SPA-фронтенд (vanilla HTML/CSS/JS, без сборки) для показа работы приложения: регистрация/логин, создание задачи, живой статус через SignalR, статистика и журнал событий.

### 8.1. Запуск

1. Поднимите инфраструктуру и сервисы (разделы 2–3). Обязательны IdentityService (5001) и MediaManagerService (5000); воркер нужен, чтобы задачи реально обрабатывались.
2. Откройте панель одним из способов:
   - **Через MediaManagerService** (рекомендуется, тот же origin): <http://localhost:5000/> — в `Development` сервис сам раздаёт каталог `frontend/`.
   - **Отдельным статическим сервером**, например: `python -m http.server 5500 --directory frontend` → <http://localhost:5500/>.
   - **Прямым открытием файла** `frontend/index.html` (origin `null`; CORS это допускает).

### 8.2. Как пользоваться

1. **Аутентификация:** нажмите «Зарегистрироваться» (или «Войти» при повторном запуске). Токен сохраняется в `sessionStorage`.
2. **Создание задачи:** укажите URL источника и целевой формат → «Создать задачу». Появится строка в таблице со статусом `Pending`.
3. **Наблюдение:** статус обновляется по SignalR (`JobStatusChanged`), плюс каждые 5 секунд идёт резервный опрос REST. Бейдж `SignalR: online` означает установленное соединение.
4. **Статистика и журнал** обновляются автоматически; журнал показывает запросы API и события SignalR.

### 8.3. Конфигурация адресов сервисов

По умолчанию фронтенд обращается к `http://localhost:5001` (Identity) и `http://localhost:5000` (Manager). Переопределение — через query-параметры или `localStorage`:

- `frontend/index.html?identity=http://host:5001&manager=http://host:5000`
- `localStorage.setItem('cmv.config', JSON.stringify({ identity: '...', manager: '...' }))`

CORS настраивается в обоих сервисах секцией `Cors:AllowedOrigins` (`appsettings.json`); `["*"]` — разрешить любой origin (значение по умолчанию для локального демо).

> В production за Caddy панель раздаётся тем же origin, что и API (`http://<IP>/`), а адреса
> сервисов задаются необязательным `config.js` (`window.CMV_CONFIG`). Подробности — в
> [`DEPLOY-YANDEX-CLOUD.md`](DEPLOY-YANDEX-CLOUD.md), раздел 5.2.

## 9. Остановка

```bat
:: Остановить сервисы: Ctrl+C в их терминалах
docker compose stop      :: остановить инфраструктуру (данные сохраняются)
docker compose down -v   :: остановить и удалить данные (полный сброс)
```

## 10. CI/CD (GitHub Actions)

| Workflow | Триггер | Что делает |
|---|---|---|
| [`ci.yml`](.github/workflows/ci.yml) | PR, push в `main` | restore → build (warnings-as-errors) → lint (`dotnet format`) → unit + coverage (порог ≥60% по бизнес-логике, [`scripts/check-coverage.ps1`](scripts/check-coverage.ps1)) → integration (Testcontainers) → audit (`dotnet list package --vulnerable`) |
| [`docker.yml`](.github/workflows/docker.yml) | push в `main`, теги `v*` | сборка 3 образов и публикация в GHCR (`ghcr.io/<owner>/cmv-*`) |
| [`deploy.yml`](.github/workflows/deploy.yml) | вручную / тег `deploy-*` | `kubectl apply -k k8s/<overlay>` + ожидание rollout |

Секреты: `KUBE_CONFIG` (base64 kubeconfig) — в GitHub Secrets; образы публикуются по `GITHUB_TOKEN`. Обновления зависимостей — [`.github/dependabot.yml`](.github/dependabot.yml).

## 11. Топология RabbitMQ (exchange/queue)

MassTransit выстраивает топологию Publish/Subscribe по типам сообщений:

| Сущность | Имя | Назначение |
|---|---|---|
| Exchange | `Contracts:ProcessMediaCommand` | публикуется Manager, потребляется Worker |
| Exchange | `Contracts:JobCompletedEvent`, `Contracts:JobFailedEvent` | публикуются Worker, потребляются Manager |
| Очередь | `media-processing-worker` | команды на обработку (консьюмер Worker) |
| Очередь | `media-processing-manager` | события завершения (консьюмер Manager → SignalR) |
| DLQ | `media-processing-worker_error` | poison-сообщения после исчерпания Retry |

- Тип обмена — fanout (по умолчанию MassTransit); имена exchange соответствуют полным именам контрактов.
- Retry: 3 повторные попытки с интервалом 2 сек ([`JobProcessingLimits`](src/MediaWorkerService/Infrastructure/JobProcessingLimits.cs)); после исчерпания сообщение уходит в DLQ, задача помечается `Failed`.
- Публикация команды при создании задачи атомарна с записью в БД (MassTransit EF Outbox).
- Проверить очереди: RabbitMQ Management UI <http://localhost:15673> (cmv / cmv_pass_dev).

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
| GET /api/jobs/stats | агрегированная статистика своих задач (Bearer) |
| PATCH /api/jobs/{id} | обновление формата / отмена задачи (Bearer) |
| DELETE /api/jobs/{id} | удаление своей задачи (Bearer) |
| GET /health | liveness (все сервисы) |
| GET /health/ready | readiness: PostgreSQL (+ RabbitMQ для Manager/Worker) |
| Демо-фронтенд | http://localhost:5000/ (Development; исходники — `frontend/`) |
| Swagger UI | http://localhost:5001/swagger, http://localhost:5000/swagger (Development) |
| OpenAPI | http://localhost:5001/openapi/v1.json, http://localhost:5000/openapi/v1.json (Development) |
| SignalR Hub | ws://localhost:5000/hubs/jobs?access_token=... |
| RabbitMQ UI | http://localhost:15673 (cmv / cmv_pass_dev) |
| PostgreSQL | localhost:5433, БД `cloudmediavortex` (cmv / cmv_pass_dev); схемы `public`, `identity` |
| Metrics (Prometheus) | /metrics у каждого сервиса: 5001, 5000, 9464 (worker) |
| Jaeger UI | http://localhost:16686 (OTLP: 4317 gRPC, 4318 HTTP) |
| Prometheus UI | http://localhost:9090 |
| Grafana UI | http://localhost:3000 (datasource Prometheus; дашборд «CloudMediaVortex — обзор») |
| Kibana UI | http://localhost:5601 (Elasticsearch: http://localhost:9200) |
| Logstash HTTP-вход | http://localhost:9600 (опционально; `Telemetry:Logstash:Enabled=true`) |
