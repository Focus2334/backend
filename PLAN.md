# План работ: CloudMediaVortex (v2 — фокус на конвертацию и БД)

> **Статус (2026-11-23):** Этапы 0–3 и 5 выполнены, основной сценарий работает сквозным прогоном.
> Закрыты P0-замечания: восстановление зависших задач повторно публикует команду, введён лимит попыток (4),
> Retry/DLQ снова активны для сбоев обработки, таймаут ffmpeg (8 мин) меньше порога Cron-воркера,
> публикация команды переведена на MassTransit EF Outbox (атомарно с записью задачи).
> Добавлена авторизация: IdentityService (регистрация/логин, PBKDF2, JWT), защита API и SignalR,
> привязка задач к пользователю и история задач.
> Реальная конвертация проверена на файле: MP4 (H.264/AAC) → WebM (VP9/Opus), результат валиден по ffprobe.
> Локальные порты: IdentityService `5001`, Manager `5000`, PostgreSQL `5433`, RabbitMQ AMQP `5673`, Management UI `15673`
> (стандартные 5432/5672 заняты локальными сервисами на хосте).
> MassTransit — 8.x (v9 требует коммерческую лицензию).

**Текущий фокус:** этапы 0–3, 5–7 выполнены; Этап 6 (статистика конвертаций) реализован.
**Отложено:** Kubernetes, CI/CD, полный объем тестов.

## Основной сценарий (Definition of Done текущего этапа)

1. Клиент регистрируется/логинится в **IdentityService** и получает JWT.
2. Клиент создает задачу конвертации через REST API **MediaManagerService** (Bearer JWT) → задача сохраняется в PostgreSQL со статусом `Pending` и привязкой к `UserId`, команда публикуется в RabbitMQ.
3. **MediaWorkerService** забирает команду из очереди, атомарно переводит задачу в `Processing` (Lease + идемпотентность), выполняет конвертацию, публикует `JobCompletedEvent` / `JobFailedEvent`.
4. **MediaManagerService** потребляет событие, обновляет статус в БД и уведомляет клиента через SignalR.
5. Клиент может получить статус конкретной задачи и историю своих задач через REST API.

## Этапы

### Этап 0. Подготовка инфраструктуры и структуры решения
- [x] Решение `CloudMediaVortex.slnx` с проектами:
  - `IdentityService` (ASP.NET Core WebAPI: регистрация, JWT)
  - `MediaManagerService` (ASP.NET Core WebAPI + SignalR Hub)
  - `MediaWorkerService` (Worker Service)
  - `Contracts` (общая библиотека контрактов сообщений: `ProcessMediaCommand`, `JobCompletedEvent`, `JobFailedEvent`)
  - `Tests` (xUnit)
- [x] `docker-compose.yml` для локальной разработки: PostgreSQL, RabbitMQ (management UI :15672).
- [x] Общая конфигурация: Serilog (JSON в stdout), `appsettings.json` без секретов.

### Этап 1. MediaManagerService — ядро сценария (WebAPI)
- [x] EF Core + PostgreSQL, таблицы:
  - `Jobs` (Id PK, UserId, SourceUrl, TargetFormat, Status, Attempts, CreatedAt, LastUpdated). `UserId` — логическая ссылка на `identity.users` (без cross-service FK).
  - `JobEvents` (Id PK, JobId FK, EventName, Message, Timestamp).
  - Индексы: `IX_Jobs_Status_LastUpdated` (композитный, для Cron-воркера) и `IX_Jobs_UserId` (история задач).
- [x] MassTransit + RabbitMQ: публикация `ProcessMediaCommand` (генерация CorrelationId), консьюмер `JobCompletedEvent` / `JobFailedEvent` (очередь `media-processing-manager`).
- [x] MassTransit EF Outbox (`OutboxMessage` / `OutboxState` / `InboxState`): запись задачи и публикация команды — в одной транзакции.
- [x] REST API (Bearer JWT, только свои задачи):
  - POST `/api/jobs` — валидация поддерживаемых форматов и URL, запись задачи `Pending` с `UserId`, публикация команды.
  - GET `/api/jobs/{id}` — статус конкретной задачи; чужая задача неотличима от несуществующей (404).
  - GET `/api/jobs?skip=&take=` — история задач текущего пользователя.
- [x] SignalR Hub: `[Authorize]`, подписка только на свои задачи; пуш-уведомление при смене статуса (финальный статус; переход в `Processing` пока не публикуется).
- [x] Глобальный Exception Handling Middleware → RFC 7807 ProblemDetails.
- [x] OpenAPI + Swagger UI (`/swagger`), Bearer-схема с кнопкой Authorize для защищённых операций.

### Этап 2. MediaWorkerService — обработка задач
- [x] MassTransit консьюмер `ProcessMediaCommand` (очередь `media-processing-worker`).
- [x] Lease-механизм: атомарный UPDATE `Pending → Processing` c фиксацией времени начала; идемпотентность — игнорировать задачи в `Processing`/`Completed`/`Failed`.
- [x] Реальная конвертация через ffmpeg CLI (таймаут 8 мин, атомарная запись результата; при `Ffmpeg:Enabled=false` — имитация `Task.Delay`). Проверено на MP4 → WebM (VP9/Opus).
- [x] Публикация `JobCompletedEvent` / `JobFailedEvent` по завершении.
- [x] Resilience: MassTransit Retry (3 попытки, 2 сек) + DLQ (`media-processing-worker_error`); лимит попыток — 4 (1 + 3 повтора).
- [x] Cron-Worker (раз в 5 мин): сброс зависших `Processing > 10 мин` обратно в `Pending` **с повторной публикацией команды**; при исчерпании попыток — перевод в `Failed`.

### Этап 3. Сквозной прогон основного сценария ✅ (2026-11-09)
- [x] Запуск через `docker compose up -d` + `dotnet run` сервисов (Identity: http://localhost:5001, Manager: http://localhost:5000).
- [x] Ручной прогон: регистрация → логин → POST /api/jobs (Bearer) → `Pending` → воркер взял задачу (Lease, `Processing`, attempts=1) → `Completed`. CorrelationId сквозной во всех логах.
- [x] Проверка отказа на входе: невалидный формат `exe` → 400 ValidationProblem; невалидный URL → 400; несуществующая/чужая задача → 404 ProblemDetails; запрос без токена → 401.
- [x] `job_events` в БД: JobCreated + Completed зафиксированы.
- Проверка SignalR-пуша и пути `Failed` (через исключение в воркере) — по желанию, не блокирует этап.

### Этап 4. Минимальный контроль качества (по остаточному принципу)
- [ ] Unit-тесты: валидация форматов и URL, хэширование паролей, Lease/идемпотентность (мок репозитория).
- [ ] (Опционально) Интеграционный тест: WebApplicationFactory + Testcontainers — вызов API → публикация → чтение консьюмером.

### Этап 5. Авторизация и JWT ✅ (2026-11-22)
- [x] `IdentityService` (WebAPI): регистрация и логин, PBKDF2-SHA512 (210 000 итераций), выпуск JWT HS256 (sub, email, role, jti).
- [x] Схема `identity` в PostgreSQL: таблица `users` с уникальным индексом `IX_Users_Email`.
- [x] `MediaManagerService`: JWT Bearer validation, `[Authorize]` на `/api/jobs`, `UserId` в задачах + `IX_Jobs_UserId`.
- [x] История задач: GET `/api/jobs` (только задачи текущего пользователя).
- [x] SignalR: `[Authorize]`, передача токена через `access_token` в query string, проверка владельца задачи при подписке.
- [x] Swagger UI для Identity и Manager, Bearer-схема только на защищённых эндпоинтах.
- [x] Секреты: `Jwt:SigningKey` — плейсхолдер в `appsettings.json`, dev-ключ в `appsettings.Development.json`, в остальных средах — `Jwt__SigningKey` (≥32 байта).
- [ ] Ротация ключей, refresh-token, роли/политики (за пределами текущего этапа).

### Этап 6. Статистика конвертаций (просмотр) ✅ (2026-12-07)
Цель: авторизованный пользователь видит агрегированную статистику по своим задачам конвертации
без ручного подсчёта по истории. Сценарий расширяет основной сценарий (раздел «Основной сценарий»),
опираясь на уже существующие данные таблиц `jobs` / `job_events`.

Сценарий:
1. Клиент регистрируется/логинится в **IdentityService** и получает JWT.
2. Клиент вызывает `GET /api/jobs/stats` (Bearer) — агрегированная сводка по **своим** задачам.
3. Опционально задаёт период и группировку: `?from=&to=` (по `createdAt`) и `?groupBy=day|format`.
4. Получает JSON со сводкой и срезами для отображения (карточки + график).

Состав статистики (выбор):
- `totals`: `total`, `pending`, `processing`, `completed`, `failed` — распределение задач по статусам;
- `successRate` — доля успешных среди завершённых: `completed / (completed + failed)`;
- `avgProcessingSeconds` — среднее время обработки по завершённым задачам (`lastUpdated − createdAt`);
- `byFormat[]`: `{ targetFormat, total, completed, failed }` — популярность целевых форматов и успешность по каждому;
- `byDay[]`: `{ date, created, completed, failed }` — динамика за последние 7/30 дней (для графика);
- `lastJobAt` — время последней задачи (активность пользователя).

Правила и ограничения:
- агрегаты строятся только по задачам текущего пользователя (`UserId` из JWT); чужие задачи не влияют на сводку;
- период фильтруется по `createdAt`; при отсутствии параметров — за всё время;
- фильтр по пользователю покрывается существующим индексом `IX_Jobs_UserId`; срезы по дням/статусам опираются на `IX_Jobs_Status_LastUpdated`.

Реализация:
- [x] Эндпоинт `GET /api/jobs/stats` в [`JobsEndpoints`](src/MediaManagerService/Api/JobsEndpoints.cs) (маршрут `stats` не конфликтует с `/{id:guid}`), защищён `RequireAuthorization`.
- [x] DTO `JobStatsResponse` + срезы (`JobStatsByFormat`, `JobStatsByDay`) в [`JobDtos`](src/MediaManagerService/Api/JobDtos.cs).
- [x] Агрегация на стороне БД через EF Core (`GroupBy`/`Count`/`Max`); логика вынесена в [`JobStatsService`](src/MediaManagerService/Statistics/JobStatsService.cs).
- [ ] (Опционально) поле `StartedAt` в [`Job`](src/MediaManagerService/Infrastructure/Models/Job.cs) + миграция — для точного времени обработки без учёта ожидания в очереди.
- [ ] (Опционально) глобальная статистика по всем задачам для роли `Admin` (`GET /api/jobs/stats?scope=all` + политика авторизации).

Definition of Done этапа ✅:
- [x] `GET /api/jobs/stats` возвращает корректную сводку и срезы для текущего пользователя.
- [x] Агрегаты не включают задачи других пользователей (проверено негативно — unit-тест).
- [x] Параметры `from`/`to` и `groupBy` работают и валидируются (некорректный диапазон/значение → 400 ValidationProblem).
- [x] Без токена → 401; эндпоинт помечен замком и описан в Swagger UI.
- [x] Unit-тест агрегации (EF InMemory) и ручная проверка в сквозном прогоне.

### Этап 7. Телеметрия и наблюдаемость ✅ (2026-12-06)
- [x] Выделенный проект `CloudMediaVortex.Telemetry`: единая конфигурация OpenTelemetry и Serilog для всех сервисов.
- [x] Трассировка: OpenTelemetry SDK (AspNetCore/HttpClient/EF Core/MassTransit) → OTLP → Jaeger; сквозной `TraceId` через HTTP-заголовки и метаданные RabbitMQ.
- [x] Метрики: OpenTelemetry → Prometheus `/metrics` (Runtime/GC/HTTP + кастомный Meter `CloudMediaVortex`).
- [x] Бизнес-метрики: `jobs_created_total`, `jobs_completed_total`, `jobs_failed_total`, `job_processing_duration_seconds`, gauge `tasks_pending_total` / `tasks_processing_total`.
- [x] Логи: Serilog JSON + обогащение `TraceId`/`SpanId` (ActivityEnricher), `CorrelationId`/`UserId` (RequestContextMiddleware); опциональный sink в Elasticsearch.
- [x] Локальный `docker-compose.yml`: Jaeger, Prometheus, Grafana, Elasticsearch, Kibana, Logstash (+ [`prometheus.yml`](prometheus.yml), [`prometheus/alerts.yml`](prometheus/alerts.yml)).
- [x] Production-стек [`deploy/docker-compose.yml`](deploy/docker-compose.yml): сервисы наблюдаемости под профилем `observability`, [`deploy/prometheus.yml`](deploy/prometheus.yml), проброс переменных `Telemetry__*`.
- [x] Воркер переведён на web-хост (Kestrel) ради `/metrics` и `/health`.
- [x] Grafana-дашборд ([`grafana/dashboards/cmv-overview.json`](grafana/dashboards/cmv-overview.json)), алерты Prometheus ([`prometheus/alerts.yml`](prometheus/alerts.yml)) и опциональный канал логов Logstash ([`logstash/pipeline/logstash.conf`](logstash/pipeline/logstash.conf)). Yandex Cloud Logging/Monitoring — вне рамок репозитория.

## Отложено на следующие этапы
- Kubernetes/minikube, CI/CD, полный объем тестов, Kubernetes Secrets.

## Критерий завершения плана
Основной сценарий (раздел «Основной сценарий») выполняется от начала до конца в локальном окружении (Docker: PostgreSQL + RabbitMQ): создание задачи через WebAPI → обработка воркером → обновление статуса в БД → уведомление через SignalR → получение статуса через GET.
