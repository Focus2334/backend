# План работ: CloudMediaVortex (v2 — фокус на конвертацию и БД)

> **Статус (2026-11-22):** Этапы 0–3 и 5 выполнены, основной сценарий работает сквозным прогоном.
> Закрыты P0-замечания: восстановление зависших задач повторно публикует команду, введён лимит попыток (4),
> Retry/DLQ снова активны для сбоев обработки, таймаут ffmpeg (8 мин) меньше порога Cron-воркера,
> публикация команды переведена на MassTransit EF Outbox (атомарно с записью задачи).
> Добавлена авторизация: IdentityService (регистрация/логин, PBKDF2, JWT), защита API и SignalR,
> привязка задач к пользователю и история задач.
> Локальные порты: IdentityService `5001`, Manager `5000`, PostgreSQL `5433`, RabbitMQ AMQP `5673`, Management UI `15673`
> (стандартные 5432/5672 заняты локальными сервисами на хосте).
> MassTransit — 8.x (v9 требует коммерческую лицензию).

**Текущий фокус:** сквозной сценарий с авторизацией и JWT.
**Отложено:** телеметрия (ELK, Prometheus, Jaeger/OpenTelemetry), Kubernetes, CI/CD, полный объем тестов.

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

### Этап 2. MediaWorkerService — обработка задач
- [x] MassTransit консьюмер `ProcessMediaCommand` (очередь `media-processing-worker`).
- [x] Lease-механизм: атомарный UPDATE `Pending → Processing` c фиксацией времени начала; идемпотентность — игнорировать задачи в `Processing`/`Completed`/`Failed`.
- [x] Реальная конвертация через ffmpeg CLI (таймаут 8 мин, атомарная запись результата; при `Ffmpeg:Enabled=false` — имитация `Task.Delay`).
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
- [x] Секреты: `Jwt:SigningKey` — плейсхолдер в `appsettings.json`, dev-ключ в `appsettings.Development.json`, в остальных средах — `Jwt__SigningKey` (≥32 байта).
- [ ] Ротация ключей, refresh-token, роли/политики (за пределами текущего этапа).

## Отложено на следующие этапы
- Kubernetes/minikube, ELK Stack, Jaeger/OpenTelemetry, Prometheus, CI/CD, полный объем тестов, Kubernetes Secrets.

## Критерий завершения плана
Основной сценарий (раздел «Основной сценарий») выполняется от начала до конца в локальном окружении (Docker: PostgreSQL + RabbitMQ): создание задачи через WebAPI → обработка воркером → обновление статуса в БД → уведомление через SignalR → получение статуса через GET.
