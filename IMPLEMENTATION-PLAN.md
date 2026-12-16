# План реализации недостающих требований ТЗ — CloudMediaVortex

> Составлен: 2026-12-14 по результатам аудита соответствия ТЗ.
> Репозиторий: `github.com/Focus2334/backend` → CI/CD на **GitHub Actions**.
> Стек: .NET 10 / ASP.NET Core, PostgreSQL, RabbitMQ + MassTransit, SignalR,
> OpenTelemetry (Jaeger/Prometheus), Serilog → Elasticsearch.

## Принципы

- Каждый этап автономен и завершается **зелёным CI**; не ломает существующий сквозной сценарий.
- Секреты — только через env / GitHub Secrets / K8s Secrets; в git — плейсхолдеры.
- После каждого этапа обновляется документация (`README.md`, `DEPLOY-*`, `k8s/`).
- Изменения обратно совместимы; миграции БД — аддитивные.

## Обзор этапов

| Этап | Название | Закрывает требования ТЗ | Приоритет |
|---|---|---|---|
| 0 | Гигиена репозитория и качество кода | lint, стат. анализ, локальные скрипты (make/scripts) | P0 |
| 1 | Health/readiness, rate limiting, пробелы телеметрии | readiness endpoints, rate limiting, метрики очередей, трассировка SignalR | P0 |
| 2 | Тестирование: unit ≥60% + интеграционные | unit >60%, integration (REST / RabbitMQ / БД) | P0 |
| 3 | Kubernetes (kustomize) + minikube | K8s-манифесты, деплой minikube, K8s Secrets, probes | P0 |
| 4 | CI/CD (GitHub Actions) | build/test/lint/docker/push/deploy, CI-secrets | P0 |
| 5 | CRUD API + топология очередей в README | REST CRUD, топология exchange/queue в README | P1 |
| 6 | Наблюдаемость | Logstash / Grafana / алерты / queue-length gauge | P2 |

Зависимости: **0 → 1 → 2 → 3 → 4**, этапы 5 и 6 могут выполняться параллельно после 4.
Этап 0 обязателен до 4 (CI использует lint/анализаторы). Этап 1 обязателен до 3 (probes опираются на `/health/ready`).

---

## Этап 0. Гигиена репозитория и качество кода

**Цель:** подготовить почву для lint/статического анализа и CI.

### Задачи
- [x] Удалить мусор: корневой файл `ERROR`; закоммиченный бинарник `src/MediaWorkerService/output/*.webm`.
- [x] Обновить [`.gitignore`](.gitignore): добавить `src/MediaWorkerService/output/`, `uploads/`, `**/TestResults/`, `coverage*.xml`, `k8s/**/secret.local.yaml`.
- [x] Добавить [`.editorconfig`](.editorconfig): C#-стиль, отступ 4 пробела, `insert_final_newline`; EF-миграции помечены `generated_code`. Кодировка/eol не навязываются (`.gitattributes: * text=auto`).
- [x] Добавить `Directory.Build.props` (корень): `Nullable=enable`, `ImplicitUsings=enable`, `TreatWarningsAsErrors=true`, `AnalysisLevel=latest`, `EnableNETAnalyzers=true`, `EnforceCodeStyleInBuild=false` (стиль проверяет `dotnet format`).
- [x] Добавить `global.json` — SDK `10.0.x`, `rollForward=latestFeature`.
- [x] Добавить `Makefile` с целями: `build`, `test`, `format`, `lint`, `infra-up`, `infra-down`, `run-identity`, `run-manager`, `run-worker`, `docker-build`, `smoke`.
- [x] Закрыть предупреждения при `TreatWarningsAsErrors`: уязвимый транзитивный `Microsoft.Bcl.Cryptography` 10.0.2 запинен до 10.0.16 (GHSA-jhxf-6qff-p2jg); применён `dotnet format` по решению.

### Критерии готовности
- `dotnet build -c Release` — 0 ошибок, 0 предупреждений.
- `dotnet format --verify-no-changes` — без изменений.
- `make test` — зелёный.

---

## Этап 1. Health/readiness, rate limiting, пробелы телеметрии

**Цель:** закрыть «health/readiness endpoints» и «rate limiting (опц.)», добрать телеметрию.

### Задачи
- [x] `AddHealthChecks()` в трёх сервисах через собственные `IHealthCheck` в `Telemetry` (Npgsql + RabbitMQ.Client — без конфликта версий с MassTransit): Identity — PostgreSQL; Manager/Worker — PostgreSQL + RabbitMQ.
- [x] Пробы: `/health` — liveness (JSON, без проверок), `/health/ready` — readiness (тег `ready`, `MapHealthChecks`, JSON, 200/503).
- [x] Rate limiting (ASP.NET Core `AddRateLimiter`): политика `auth` (fixed window) на `POST /api/auth/register` и `/login`; `RateLimiting:Auth:PermitLimit`, `RateLimiting:Auth:WindowSeconds`; превышение → `429`.
- [x] Телеметрия: `AddMeter("MassTransit")`; `ActivitySource` `CloudMediaVortex.SignalR` (подписка/отписка в хабе + отправка уведомления) зарегистрирован в трассировке.
- [x] Метрика длины очередей: gauge `rabbitmq_queue_messages{queue=...}` через RabbitMQ Management API (opt-in `Telemetry:RabbitMq:ManagementUri`).
- [x] Обновить `README.md` (раздел 7.5, сводка эндпоинтов) и `appsettings*.json`.
- [x] Unit-тесты health-проверок (Unhealthy при недоступной зависимости).

### Критерии готовности
- `/health/ready` → `200` при доступных зависимостях и `503` — при недоступных (проверка остановкой RabbitMQ).
- Превышение лимита на `/api/auth/login` → `429`.
- Новые метрики/спаны видны в Prometheus/Jaeger.

---

## Этап 2. Тестирование: unit ≥60% + интеграционные

**Цель:** закрыть «Unit >60%» и «Integration: REST endpoints, RabbitMQ publisher/consumer, БД».

### Задачи
- [x] Новый проект `tests/CloudMediaVortex.IntegrationTests` (xUnit):
  - `Microsoft.AspNetCore.Mvc.Testing` (`WebApplicationFactory`),
  - `Testcontainers.PostgreSql`, `Testcontainers.RabbitMq`.
- [x] Интеграционные тесты (авто-пропуск при отсутствии Docker — `DockerFact`):
  - Identity: `register → login → me` (+ негатив: 400/401/409).
  - Manager: создание задачи (Bearer) → 201 `Pending` → GET; негатив 400/401/404.
  - RabbitMQ publisher/consumer: публикация и чтение сообщения из очереди.
  - Lease/идемпотентность на реальном PostgreSQL (две попытки lease: 1 и 0).
- [x] Расширить unit-тесты: `MediaFormats`, `ClaimsPrincipalExtensions`, `ExceptionHandlingMiddleware`, `JobProcessingLimits`, `FfmpegMediaProcessor` (режим имитации), health-проверки.
- [x] Покрытие: `coverlet` + [`coverlet.runsettings`](coverlet.runsettings) (исключены EF-миграции/`Program`); ключевая бизнес-логика ≈100%, отчёт в `TestResults/`. Порог закрепляется в CI (Этап 4).
- [x] Добавить тесты в `CloudMediaVortex.slnx`.
- [x] Передача конфигурации сервисам через env (иначе значения, прочитанные на старте `Program`, не переопределяются).

### Критерии готовности
- `dotnet test` поднимает контейнеры и проходит локально и в CI (runner с Docker).
- Покрытие бизнес-логики ≥60% (подтверждено отчётом).

---

## Этап 3. Kubernetes (kustomize) + minikube

**Цель:** закрыть «K8s манифесты», «деплой minikube», «K8s Secrets», probes.

### Задачи
- [x] `k8s/base/`: [`namespace`](k8s/base/namespace.yaml), [`configmap`](k8s/base/configmap.yaml), [`secret`](k8s/base/secret.yaml) (шаблон), [`storage`](k8s/base/storage.yaml) (общий PVC), [`postgres`](k8s/base/postgres.yaml) (StatefulSet), [`rabbitmq`](k8s/base/rabbitmq.yaml) (StatefulSet), [`identity`](k8s/base/identity.yaml)/[`manager`](k8s/base/manager.yaml)/[`worker`](k8s/base/worker.yaml) (Deployment+Service), [`ingress`](k8s/base/ingress.yaml), [`kustomization`](k8s/base/kustomization.yaml).
- [x] В Deployment'ах: `envFrom` (`configMapRef` + точечные `secretKeyRef`), `livenessProbe` `/health`, `readinessProbe` `/health/ready`, `resources.requests/limits`, общий PVC `cmv-data` для `output`/`uploads`, init-контейнеры ожидания зависимостей.
- [x] [`overlays/minikube`](k8s/overlays/minikube/kustomization.yaml): локальные образы (`imagePullPolicy: Never`).
- [x] [`overlays/cloud`](k8s/overlays/cloud/kustomization.yaml): образы `cr.yandex/<registry-id>`, host ingress. Облачный деплой через Compose ([`deploy/`](deploy/)) сохранён.
- [x] Скрипт [`k8s/minikube-deploy.ps1`](k8s/minikube-deploy.ps1) + Makefile-цели `k8s-up`, `k8s-down`, `k8s-apply`, `k8s-validate`.
- [x] Секреты K8s: `JWT_SIGNING_KEY`, `POSTGRES_PASSWORD`, `RABBITMQ_PASSWORD`, строки подключения — шаблон в git, реальные значения через `kubectl create secret` / `secret.local.yaml` (gitignored).
- [x] Опциональный стек наблюдаемости ([`k8s/observability`](k8s/observability/kustomization.yaml)): Jaeger + Prometheus.

### Критерии готовности
- `kubectl apply -k k8s/overlays/minikube` поднимает весь стек; все Pod `Ready`.
- `deploy/smoke-test.ps1` против minikube (через port-forward/ingress) проходит.
- Секреты не содержатся в git (только шаблон).

---

## Этап 4. CI/CD (GitHub Actions)

**Цель:** закрыть «CI: build/test/lint/стат. анализ на каждый PR» и «CD: build → push → apply».

### Задачи
- [x] [`ci.yml`](.github/workflows/ci.yml) (PR + push в main): checkout → setup-dotnet 10 → кэш NuGet → `restore` → `build -c Release` (warnings-as-errors) → `dotnet format --verify-no-changes` (lint) → unit + coverage → проверка порога ≥60% ([`scripts/check-coverage.ps1`](scripts/check-coverage.ps1)) → integration (Testcontainers) → артефакт coverage → `dotnet list package --vulnerable --include-transitive`.
- [x] [`docker.yml`](.github/workflows/docker.yml) (main / теги `v*`): `docker/build-push-action` — сборка 3 образов, push в GHCR с тегами `sha` и `latest` (owner в нижнем регистре).
- [x] [`deploy.yml`](.github/workflows/deploy.yml) (вручную / тег `deploy-*`): `kubectl apply -k k8s/<overlay>` → `kubectl rollout status`.
- [x] GitHub Secrets: `KUBE_CONFIG` (base64 kubeconfig); образы — `GITHUB_TOKEN`.
- [x] Бейдж статуса CI в `README.md`; [`dependabot.yml`](.github/dependabot.yml) (nuget/docker/actions).

### Критерии готовности
- PR → зелёный CI (build+lint+test+coverage).
- Push в `main` → образы опубликованы в GHCR.
- Deploy-job применяет манифесты (minikube/kubeconfig) и дожидается rollout.

---

## Этап 5. CRUD API + топология очередей в README

**Цель:** дополнить REST до полного CRUD и задокументировать топологию RabbitMQ.

### Задачи
- [x] [`PATCH /api/jobs/{id}`](src/MediaManagerService/Api/JobsEndpoints.cs) — смена `targetFormat` и/или отмена (`status → Cancelled`), только для `Pending`; уведомление через SignalR при отмене.
- [x] [`DELETE /api/jobs/{id}`](src/MediaManagerService/Api/JobsEndpoints.cs) — удаление своей задачи вместе с `job_events`; запрет удаления в `Processing`.
- [x] Обновлены [`JobDtos`](src/MediaManagerService/Api/JobDtos.cs) (`UpdateJobRequest`, `Cancelled` в `JobStatsTotals`), [`JobStatus`](src/MediaManagerService/Infrastructure/Models/JobStatus.cs), [`JobStatsService`](src/MediaManagerService/Statistics/JobStatsService.cs), тесты (unit + integration).
- [x] `README.md`: раздел [11 «Топология RabbitMQ»](README.md) (exchange/queue/DLQ/Retry) и [5.10 «Обновление и удаление задачи»](README.md); обновлена сводка эндпоинтов.

### Критерии готовности
- Полный CRUD; новые эндпоинты покрыты тестами; топология описана в README.

---

## Этап 6. Наблюдаемость (P2)

- [x] Logstash-пайплайн [`logstash/pipeline/logstash.conf`](logstash/pipeline/logstash.conf) (http input → Elasticsearch, `json_lines`) + opt-in HTTP-sink Serilog (`Telemetry:Logstash:Enabled`). Прямая отправка в Elasticsearch сохранена как альтернатива (включается один из каналов).
- [x] Grafana: провижн datasource (`prometheus`) + дашборд [`grafana/dashboards/cmv-overview.json`](grafana/dashboards/cmv-overview.json); Prometheus-алерты [`prometheus/alerts.yml`](prometheus/alerts.yml) (`HighHttpErrorRate`, `WorkerQueueBacklog`, `JobsFailingFrequently`) и `rule_files` в [`prometheus.yml`](prometheus.yml).
- [x] Метрика длины очередей `rabbitmq_queue_messages{queue=...}` (реализована в Этапе 1; используется панелью Grafana и алертом `WorkerQueueBacklog`).
- [x] Локальный стек: сервисы `grafana` (3000) и `logstash` (9600) в [`docker-compose.yml`](docker-compose.yml); production — профиль `observability` в [`deploy/docker-compose.yml`](deploy/docker-compose.yml) и копирование конфигов в [`deploy/remote-deploy.ps1`](deploy/remote-deploy.ps1).
- [x] README: раздел [7.3 (алерты)](README.md), [7.6 Grafana](README.md), [7.7 Logstash](README.md) и сводка адресов/портов.

---

## Definition of Done проекта (после всех P0)

- [ ] Один PR проходит CI: build + lint + unit + integration + coverage ≥60% (пайплайн настроен в [`ci.yml`](.github/workflows/ci.yml); подтверждается при первом PR).
- [x] Образы собираются и публикуются автоматически ([`docker.yml`](.github/workflows/docker.yml)); деплой применяет K8s-манифесты ([`deploy.yml`](.github/workflows/deploy.yml)).
- [x] Стек поднимается в minikube одной командой (`make k8s-up` / [`kubectl apply -k`](k8s/overlays/minikube/kustomization.yaml)).
- [x] Все сервисы: `/health` (liveness) + `/health/ready` (readiness), метрики `/metrics`, трассировка в Jaeger.
- [x] Секреты — только через GitHub/K8s Secrets (в git — плейсхолдеры).
- [x] README описывает локальный запуск, топологию очередей, деплой и наблюдаемость.
