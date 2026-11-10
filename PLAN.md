# План работ: CloudMediaVortex (v2 — фокус на конвертацию и БД)

> **Статус (2026-11-09):** Этапы 0–3 выполнены, основной сценарий работает сквозным прогоном.
> Локальные порты: PostgreSQL `5433`, RabbitMQ AMQP `5673`, Management UI `15673` (стандартные 5432/5672 заняты локальными сервисами на хосте).
> MassTransit — 8.x (v9 требует коммерческую лицензию).

**Текущий фокус:** работает основной сценарий конвертации, имеется WebAPI.
**Отложено:** авторизация (IdentityService, JWT), история задач, телеметрия, Kubernetes.

## Основной сценарий (Definition of Done текущего этапа)

1. Клиент создает задачу конвертации через REST API **MediaManagerService** (без авторизации) → задача сохраняется в PostgreSQL со статусом `Pending`, команда публикуется в RabbitMQ.
2. **MediaWorkerService** забирает команду из очереди, атомарно переводит задачу в `Processing` (Lease + идемпотентность), имитирует работу, публикует `JobCompletedEvent` / `JobFailedEvent`.
3. **MediaManagerService** потребляет событие, обновляет статус в БД и уведомляет клиента через SignalR.
4. Клиент может получить текущий статус конкретной задачи через REST API.

## Этапы

### Этап 0. Подготовка инфраструктуры и структуры решения
- [ ] Решение `CloudMediaVortex.sln` с проектами:
  - `MediaManagerService` (ASP.NET Core WebAPI + SignalR Hub)
  - `MediaWorkerService` (Worker Service)
  - `Contracts` (общая библиотека контрактов сообщений: `ProcessMediaCommand`, `JobCompletedEvent`, `JobFailedEvent`)
  - `Tests` (xUnit)
- [ ] `docker-compose.yml` для локальной разработки: PostgreSQL, RabbitMQ (management UI :15672).
- [ ] Общая конфигурация: Serilog (JSON в stdout), `appsettings.json` без секретов.

### Этап 1. MediaManagerService — ядро сценария (WebAPI)
- [ ] EF Core + PostgreSQL, таблицы:
  - `Jobs` (Id PK, SourceUrl, TargetFormat, Status, Attempts, CreatedAt, LastUpdated). Таблица `Users` и FK `UserId` — отложены до этапа авторизации; в схему задел не закладываем, добавим миграцией позже.
  - `JobEvents` (Id PK, JobId FK, EventName, Message, Timestamp).
  - Индекс `IX_Jobs_Status_LastUpdated` (композитный) — под будущий Cron-воркер; `IX_Jobs_UserId` — отложен.
- [ ] MassTransit + RabbitMQ: публикация `ProcessMediaCommand` (генерация CorrelationId), консьюмер `JobCompletedEvent` / `JobFailedEvent` (очередь `media-processing-manager`).
- [ ] REST API (без авторизации):
  - POST `/api/jobs` — валидация поддерживаемых форматов и URL, запись задачи `Pending`, публикация команды.
  - GET `/api/jobs/{id}` — статус конкретной задачи.
  - GET `/api/jobs` — отложено (история задач без пользователя теряет смысл; вернемся на этапе авторизации).
- [ ] SignalR Hub: пуш-уведомление при смене статуса задачи.
- [ ] Глобальный Exception Handling Middleware → RFC 7807 ProblemDetails.

### Этап 2. MediaWorkerService — обработка задач
- [ ] MassTransit консьюмер `ProcessMediaCommand` (очередь `media-processing-worker`).
- [ ] Lease-механизм: атомарный UPDATE `Pending → Processing` c фиксацией времени начала; идемпотентность — игнорировать задачи в `Processing`/`Completed`.
- [ ] Имитация работы: `Task.Delay` с логированием шагов (опционально ffmpeg CLI).
- [ ] Публикация `JobCompletedEvent` / `JobFailedEvent` по завершении.
- [ ] Resilience: MassTransit Retry (3 попытки, 2 сек) + DLQ (`media-processing-worker_error`).
- [ ] Cron-Worker (раз в 5 мин): сброс зависших `Processing > 10 мин` обратно в `Pending`. *(Опционально — не входит в основной сценарий, но дешево реализовать.)*

### Этап 3. Сквозной прогон основного сценария ✅ (2026-11-09)
- [x] Запуск через `docker compose up -d` + `dotnet run` обоих сервисов (Manager: http://localhost:5000).
- [x] Ручной прогон: POST /api/jobs → `Pending` → воркер взял задачу (Lease, `Processing`, attempts=1) → `Completed`. CorrelationId сквозной во всех логах.
- [x] Проверка отказа на входе: невалидный формат `exe` → 400 ValidationProblem; невалидный URL → 400; несуществующая задача → 404 ProblemDetails.
- [x] `job_events` в БД: JobCreated + Completed зафиксированы.
- Проверка SignalR-пуша и пути `Failed` (через исключение в воркере) — по желанию, не блокирует этап.

### Этап 4. Минимальный контроль качества (по остаточному принципу)
- [ ] Unit-тесты: валидация форматов и URL, Lease/идемпотентность (мок репозитория).
- [ ] (Опционально) Интеграционный тест: WebApplicationFactory + Testcontainers — вызов API → публикация → чтение консьюмером.

## Отложено на следующие этапы
- **Авторизация:** IdentityService, JWT, таблица `Users`, FK `UserId`, `IX_Jobs_UserId`, GET-эндпоинт истории задач.
- Kubernetes/minikube, ELK Stack, Jaeger/OpenTelemetry, Prometheus, CI/CD, полный объем тестов, Kubernetes Secrets.

## Критерий завершения плана
Основной сценарий (раздел «Основной сценарий») выполняется от начала до конца в локальном окружении (Docker: PostgreSQL + RabbitMQ): создание задачи через WebAPI → обработка воркером → обновление статуса в БД → уведомление через SignalR → получение статуса через GET.
