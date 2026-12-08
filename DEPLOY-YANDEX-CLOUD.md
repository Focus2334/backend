# Деплой CloudMediaVortex в Yandex Cloud

Инструкция описывает развёртывание production-стека на одной ВМ Yandex Compute Cloud:

```
                 Интернет
                    │  HTTP/HTTPS (80/443)
                    ▼
            ┌───────────────┐
            │     Caddy     │  TLS (Let's Encrypt) + reverse proxy
            └───────┬───────┘
          /api/auth/*│ остальное (включая WebSocket /hubs/jobs)
                    ▼
        ┌───────────────────────┐
        │  IdentityService      │  :8080 (внутри docker-сети)
        │  MediaManagerService  │  :8080
        └───────────┬───────────┘
                    │
      ┌─────────────┼──────────────┐
      ▼             ▼              ▼
 PostgreSQL     RabbitMQ     MediaWorkerService
 (volume или    (volume или   (ffmpeg, volume
  Managed PG)    Yandex MQ)    worker-output)
```

- **Caddy** — единая точка входа: `/api/auth/*` → Identity, всё остальное → Manager. WebSocket для SignalR проксируется автоматически.
- **PostgreSQL и RabbitMQ** по умолчанию запускаются контейнерами на ВМ. Managed PostgreSQL подключается заменой строки в `.env` (раздел 9).
- **Образы приложения** собираются локально и публикуются в Yandex Container Registry.
- **Секреты** хранятся только в `deploy/.env` на ВМ (файл исключён из git).

Артефакты деплоя:

| Файл | Назначение |
|---|---|
| [`Dockerfile`](Dockerfile) | multi-stage сборка любого из трёх сервисов (`SERVICE=...`) |
| [`deploy/docker-compose.yml`](deploy/docker-compose.yml) | production-стек |
| [`deploy/Caddyfile`](deploy/Caddyfile) | маршрутизация и TLS |
| [`deploy/.env.example`](deploy/.env.example) | шаблон конфигурации |
| [`deploy/cloud-init.yaml`](deploy/cloud-init.yaml) | установка Docker на Ubuntu 24.04 |
| [`deploy/build-and-push.ps1`](deploy/build-and-push.ps1) | сборка и публикация образов |
| [`deploy/remote-deploy.ps1`](deploy/remote-deploy.ps1) | копирование стека на ВМ и запуск |
| [`deploy/smoke-test.ps1`](deploy/smoke-test.ps1) | end-to-end проверка развёрнутого стека |

---

## 0. Предварительные требования

- `yc` CLI авторизован: `yc config list` показывает `cloud-id` и `folder-id`.
- Docker Desktop запущен: `docker version` отвечает.
- OpenSSH-клиент Windows: `ssh -V`, `scp -V`.
- (Опционально) домен, управляемый в Yandex DNS или у другого регистратора — для HTTPS.

Проверьте квоты и выберите зону (по умолчанию `ru-central1-a`).

```powershell
$FolderId = (yc config get folder-id)
$Zone     = "ru-central1-a"
```

---

## 1. Создание Container Registry

```powershell
yc container registry create --name cmv

$RegistryId = (yc container registry list --format json | ConvertFrom-Json |
    Where-Object { $_.name -eq "cmv" }).id
$RegistryId
```

Настройте Docker для работы с реестром (добавляет credential helper `yc`):

```powershell
yc container registry configure-docker
```

---

## 2. Сборка и публикация образов

```powershell
.\deploy\build-and-push.ps1 -RegistryId $RegistryId -Tag v1
```

Скрипт собирает три образа (`cmv-identity`, `cmv-manager`, `cmv-worker`) и публикует их с тегами `v1` и `latest`.

- `cmv-worker` собирается с `INSTALL_FFMPEG=true` — в образ устанавливается ffmpeg.
- Флаг `-InstallYandexCa` добавляет корневой сертификат Yandex Cloud (нужен только для Yandex MQ for RabbitMQ, см. раздел 10).

Проверка:

```powershell
yc container registry repository list --registry-id $RegistryId
```

---

## 3. Создание ВМ

### 3.1. Security group (рекомендуется)

```powershell
$NetworkId = (yc vpc network list --format json | ConvertFrom-Json |
    Where-Object { $_.name -eq "default" }).id

$Sg = yc vpc security-group create --name cmv-sg --network-id $NetworkId --format json |
    ConvertFrom-Json

yc vpc security-group update-rules $Sg.id --add-rule "direction=ingress,port=22,protocol=tcp,v4-cidrs=0.0.0.0/0"
yc vpc security-group update-rules $Sg.id --add-rule "direction=ingress,port=80,protocol=tcp,v4-cidrs=0.0.0.0/0"
yc vpc security-group update-rules $Sg.id --add-rule "direction=ingress,port=443,protocol=tcp,v4-cidrs=0.0.0.0/0"
```

Исходящий трафик в Yandex Cloud по умолчанию разрешён.

> Если вы не создаёте отдельную security group, уберите `security-group-ids=$($Sg.id)` из команды создания ВМ ниже — будет использована default security group (разрешает весь трафик).

### 3.2. ВМ с Docker

`deploy/cloud-init.yaml` устанавливает Docker Engine и Compose v2 при первом старте.

```powershell
yc compute instance create `
  --name cmv-vm `
  --zone $Zone `
  --network-interface "subnet-name=default-$Zone,nat-ip-version=ipv4,security-group-ids=$($Sg.id)" `
  --create-boot-disk "image-folder-id=standard-images,image-family=ubuntu-2404-lts,size=50,type=network-ssd" `
  --cores 2 `
  --memory 4 `
  --metadata-from-file "user-data=deploy/cloud-init.yaml" `
  --ssh-key "$HOME\.ssh\id_ed25519.pub"
```

Получите публичный IP:

```powershell
$VmIp = (yc compute instance get cmv-vm --format json | ConvertFrom-Json).
    network_interfaces[0].primary_v4_address.one_to_one_nat.address
$VmIp
```

Проверьте, что cloud-init отработал (может занять 1–2 минуты):

```powershell
ssh -i "$HOME\.ssh\id_ed25519" "ubuntu@$VmIp" "docker --version && docker compose version"
```

---

## 4. Конфигурация и запуск стека

Создайте `.env` из шаблона и заполните секреты:

```powershell
Copy-Item deploy\.env.example deploy\.env
```

Минимально нужно заменить:

- `REGISTRY` → `cr.yandex/<registry-id>`;
- `TAG` → тег из шага 2;
- `JWT_SIGNING_KEY` → случайная строка ≥ 32 байт;
- `POSTGRES_PASSWORD`, `RABBITMQ_PASSWORD` и соответствующие пароли в `POSTGRES_CONNECTION`, `RABBITMQ_CONNECTION`;
- `SITE_ADDR` → `:80` (по IP) или ваш домен (см. раздел 5).

Генерация секретов в PowerShell:

```powershell
# JWT-ключ (≥ 32 байт)
[Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(48))

# Пароли без символов, ломающих URI (используются в amqp://user:password@host)
[guid]::NewGuid().ToString("N") + [guid]::NewGuid().ToString("N")
```

`deploy/.env` содержит секреты и не должен попадать в git — добавьте `deploy/.env` в `.gitignore`.

Запуск:

```powershell
.\deploy\remote-deploy.ps1 -VmIp $VmIp -Tag v1
```

Скрипт копирует `docker-compose.yml`, `Caddyfile` и `.env` в `/opt/cloudmediavortex`, нормализует CRLF, выполняет `docker login` с IAM-токеном (реестр приватный), затем `docker compose pull && docker compose up -d`.

Проверка контейнеров:

```powershell
ssh -i "$HOME\.ssh\id_ed25519" "ubuntu@$VmIp" "cd /opt/cloudmediavortex && docker compose ps"
```

Ожидаемо: `postgres`, `rabbitmq`, `identity`, `manager` — `healthy`; `worker`, `caddy` — `running`.

---

## 5. Домен и HTTPS

1. Создайте A-запись домена (например, `cmv.example.com`) на публичный IP ВМ.
2. В `deploy/.env` укажите:

   ```dotenv
   SITE_ADDR=cmv.example.com
   ```

3. Примените конфигурацию:

   ```powershell
   .\deploy\remote-deploy.ps1 -VmIp $VmIp -SkipRegistryLogin
   ```

Caddy автоматически выпустит сертификат Let's Encrypt. Для проверки нужны открытые порты 80/tcp и 443/tcp.

Без домена оставьте `SITE_ADDR=:80` — стек будет доступен по `http://<IP>/`. JWT и пароли в этом режиме передаются без шифрования, поэтому для реального использования включайте HTTPS.

### 5.1. Swagger удалённо (опционально)

В production Swagger выключен (`Swagger:Enabled=false`). Чтобы открыть его на ВМ:

1. В `deploy/.env` задайте:

   ```dotenv
   SWAGGER_ENABLED=true
   ```

2. Перезапустите Identity и Manager:

   ```powershell
   .\deploy\remote-deploy.ps1 -VmIp $VmIp -SkipRegistryLogin
   ```

   или на ВМ: `cd /opt/cloudmediavortex && docker compose up -d identity manager`.

3. Откройте:

   | Сервис | Swagger UI | OpenAPI |
   |---|---|---|
   | MediaManagerService | `http://<IP>/swagger` | `http://<IP>/openapi/v1.json` |
   | IdentityService | `http://<IP>/identity/swagger` | `http://<IP>/identity/openapi/v1.json` |

   Кнопка **Authorize** работает: вставьте JWT без префикса `Bearer` (токен выдаёт `/api/auth/login`).

Маршрут `/identity/*` уже добавлен в [`deploy/Caddyfile`](deploy/Caddyfile), отдельные порты открывать не нужно.

> Swagger публикует полную схему API. Включайте его на время проверки и возвращайте `SWAGGER_ENABLED=false`. Если публичный доступ нежелателен, используйте SSH-туннель к Caddy:
>
> ```powershell
> ssh -i "$HOME\.ssh\id_ed25519" -L 8080:localhost:80 ubuntu@<IP>
> ```
>
> и открывайте `http://localhost:8080/swagger` (при этом `SWAGGER_ENABLED` всё равно должен быть `true`).

### 5.2. Демо-фронтенд

Caddy раздаёт статический демо-фронтенд из каталога [`frontend/`](frontend/) на корне сайта
(`http://<IP>/`), а API-маршруты (`/api/*`, `/hubs/*`, `/identity/*`, `/health`, `/swagger*`,
`/openapi*`) проксирует на сервисы. Identity и Manager доступны по одному origin, поэтому
[`deploy/frontend.config.js`](deploy/frontend.config.js) задаёт их адреса как `location.origin`
(файл подменяется [`remote-deploy.ps1`](deploy/remote-deploy.ps1) поверх пустого `frontend/config.js`).
CORS при этом не требуется.

> Локально фронтенд по-прежнему открывается через MediaManagerService (`http://localhost:5000/`)
> или статическим сервером; в репозитории `frontend/config.js` пуст и не влияет на значения по умолчанию.

---

## 6. Проверка основного сценария

Самый быстрый способ — готовый скрипт: health → регистрация → `/api/auth/me` → создание задачи → ожидание финального статуса → история задач.

```powershell
.\deploy\smoke-test.ps1 -BaseUrl "http://$VmIp"

# для домена:
# .\deploy\smoke-test.ps1 -BaseUrl "https://cmv.example.com"
```

Успех — `RESULT: PASS` и статус задачи `Completed`.

Ручной вариант:

```powershell
$Base = "http://$VmIp"   # или https://cmv.example.com

# 1. Liveness (Manager)
Invoke-RestMethod "$Base/health"

# 2. Регистрация (Identity)
$auth = Invoke-RestMethod -Method Post -Uri "$Base/api/auth/register" `
    -ContentType "application/json" `
    -Body (@{ email = "user@example.com"; password = "StrongPass123" } | ConvertTo-Json)

$token = $auth.accessToken
$headers = @{ Authorization = "Bearer $token" }

# 3. Создание задачи (Manager)
$job = Invoke-RestMethod -Method Post -Uri "$Base/api/jobs" `
    -Headers $headers `
    -ContentType "application/json" `
    -Body (@{
        sourceUrl    = "https://test-videos.co.uk/vids/bigbuckbunny/mp4/h264/360/Big_Buck_Bunny_360_10s_1MB.mp4"
        targetFormat = "webm"
    } | ConvertTo-Json)

# 4. Статус задачи
Invoke-RestMethod "$Base/api/jobs/$($job.id)" -Headers $headers

# 5. История задач
Invoke-RestMethod "$Base/api/jobs?skip=0&take=10" -Headers $headers

# 6. SignalR: согласование соединения (Bearer)
curl.exe -sS -X POST -H "Authorization: Bearer $token" "$Base/hubs/jobs/negotiate?negotiateVersion=1"

# 7. Негативные проверки
# без токена -> 401
Invoke-WebRequest "$Base/api/jobs"
# несуществующая задача -> 404
Invoke-WebRequest "$Base/api/jobs/00000000-0000-0000-0000-000000000000" -Headers $headers
```

Ожидаемая последовательность статуса: `Pending` → `Processing` → `Completed` (или `Failed` при ошибке конвертации/недоступном источнике).

> `sourceUrl` должен быть доступен **из ВМ**. Публичные примеры вроде `example.com` вернут 404, и задача завершится `Failed`; `download.samplelib.com` может быть недоступен из облака. Рабочий вариант — `https://test-videos.co.uk/vids/bigbuckbunny/mp4/h264/360/Big_Buck_Bunny_360_10s_1MB.mp4`.

Логи:

```powershell
ssh -i "$HOME\.ssh\id_ed25519" "ubuntu@$VmIp" "cd /opt/cloudmediavortex && docker compose logs -f worker"
```

---

## 7. Обновление приложения

```powershell
.\deploy\build-and-push.ps1 -RegistryId $RegistryId -Tag v2
.\deploy\remote-deploy.ps1 -VmIp $VmIp -Tag v2
```

`remote-deploy.ps1` меняет `TAG` в `.env` на ВМ, скачивает новые образы и пересоздаёт контейнеры. Миграции EF применяются автоматически при старте Identity и Manager.

---

## 8. Полезные команды на ВМ

```bash
cd /opt/cloudmediavortex

docker compose ps
docker compose logs -f manager
docker compose logs -f worker
docker compose restart manager
docker compose restart caddy   # после правки Caddyfile
docker compose down            # остановить (данные в volume сохраняются)
docker compose down -v         # остановить и удалить данные (полный сброс)
```

Доступ к PostgreSQL:

```bash
docker compose exec postgres psql -U cmv -d cloudmediavortex
```

---

## 9. Опция: Yandex Managed PostgreSQL

Вместо контейнера `postgres` можно использовать managed-кластер. Создание (пароль замените):

```powershell
$PgPassword = "<strong-password>"

yc managed-postgresql cluster create cmv-pg `
  --environment production `
  --network-name default `
  --host "zone-id=$Zone,subnet-name=default-$Zone" `
  --resource-preset s2.micro `
  --disk-size 20 `
  --disk-type network-ssd `
  --postgresql-version 17 `
  --user "name=cmv,password=$PgPassword" `
  --database "name=cloudmediavortex,owner=cmv" `
  --security-group-ids $Sg.id
```

Получите FQDN:

```powershell
$PgHost = (yc managed-postgresql hosts list --cluster-name cmv-pg --format json |
    ConvertFrom-Json)[0].name
```

Разрешите ВМ подключения к кластеру (ingress 5432 от security group ВМ):

```powershell
yc vpc security-group update-rules $Sg.id --add-rule "direction=ingress,port=5432,protocol=tcp,security-group-id=$($Sg.id)"
```

В `deploy/.env` замените строку подключения (порт `5432` — прямое подключение; `6432` — pooler):

```dotenv
POSTGRES_CONNECTION=Host=<FQDN>;Port=5432;Database=cloudmediavortex;Username=cmv;Password=<password>;SSL Mode=Require;Trust Server Certificate=true
```

Контейнер `postgres` можно оставить запущенным (он не будет использоваться) или удалить сервис из compose.

---

## 10. Опция: Yandex MQ for RabbitMQ

В Yandex Cloud есть managed RabbitMQ. В CLI 1.45 группа `managed-rabbitmq` скрыта, поэтому брокер удобнее создать в консоли Yandex Cloud (Managed Service for RabbitMQ). После создания:

1. Создайте пользователя и vhost с правами на него.
2. Получите строку подключения вида `amqps://<user>:<password>@<fqdn>:5671/<vhost>`.
3. Пересоберите образы с корневым сертификатом Yandex:

   ```powershell
   .\deploy\build-and-push.ps1 -RegistryId $RegistryId -Tag v1 -InstallYandexCa
   ```

4. В `deploy/.env` задайте:

   ```dotenv
   RABBITMQ_CONNECTION=amqps://<user>:<password>@<fqdn>:5671/<vhost>
   ```

5. Разрешите в security group ВМ исходящие/входящие соединения с брокером на порт 5671 (и добавьте соответствующее правило в security group брокера).
6. Перезапустите стек: `.\deploy\remote-deploy.ps1 -VmIp $VmIp`.

Контейнер `rabbitmq` после этого можно остановить/удалить.

---

## 11. Если Docker Hub недоступен с ВМ

С ВМ в Yandex Cloud доступ к Docker Hub может быть ограничен. В этом случае опубликуйте базовые образы в свой реестр из сети, где Docker Hub доступен:

```powershell
$baseImages = @(
    "postgres:17-alpine",
    "rabbitmq:3.13-management-alpine",
    "caddy:2-alpine"
)

foreach ($image in $baseImages) {
    docker pull $image
    docker tag $image "cr.yandex/$RegistryId/$image"
    docker push "cr.yandex/$RegistryId/$image"
}
```

Укажите эти образы в `deploy/.env`:

```dotenv
POSTGRES_IMAGE=cr.yandex/<registry-id>/postgres:17-alpine
RABBITMQ_IMAGE=cr.yandex/<registry-id>/rabbitmq:3.13-management-alpine
CADDY_IMAGE=cr.yandex/<registry-id>/caddy:2-alpine
```

и перезапустите стек. Образы приложения (`cmv-identity`, `cmv-manager`, `cmv-worker`) уже находятся в `cr.yandex` и от Docker Hub не зависят.

---

## 12. Наблюдаемость (Jaeger, Prometheus, ELK)

Сервисы наблюдаемости описаны в [`deploy/docker-compose.yml`](deploy/docker-compose.yml) под профилем `observability`
и не поднимаются при обычном `docker compose up -d`.

Перед запуском в `deploy/.env` задайте:

```dotenv
TELEMETRY_ENABLED=true
OTLP_ENDPOINT=http://jaeger:4317
ELASTICSEARCH_ENABLED=true
```

Запуск вместе с приложением:

```powershell
ssh -i "$HOME\.ssh\id_ed25519" "ubuntu@$VmIp" "cd /opt/cloudmediavortex && docker compose --profile observability up -d"
```

| UI | Адрес | Назначение |
|---|---|---|
| Jaeger | `http://<IP>:16686` | распределённая трассировка |
| Prometheus | `http://<IP>:9090` | метрики `/metrics` (в т.ч. `tasks_pending_total`) |
| Kibana | `http://<IP>:5601` | логи (Data View `cmv-*`) |

> Порты 16686/9090/5601 не предназначены для публичного доступа. Открывайте их только через security group либо через SSH-туннель:
> `ssh -i "$HOME\.ssh\id_ed25519" -L 16686:localhost:16686 -L 9090:localhost:9090 -L 5601:localhost:5601 ubuntu@<IP>`.
> Elasticsearch (9200) и OTLP (4317/4318) наружу не публикуются — доступны только внутри docker-сети `cmv`.

Для экономии ресурсов ВМ наблюдаемость можно держать выключенной: `TELEMETRY_ENABLED=false`, `ELASTICSEARCH_ENABLED=false`.

## 13. Ограничения текущей схемы и следующие шаги

1. **Результаты и загрузки.** Воркер пишет результаты в `/data/output` (docker volume `worker-output`), Manager монтирует тот же volume (`Storage__OutputDirectory=/data/output`) и отдаёт файл по `GET /api/jobs/{id}/result` (JWT + проверка владельца; только для `Completed`). Загруженные пользователем файлы принимает `POST /api/jobs/upload` и хранит в отдельном volume `uploads` (manager — rw, worker — ro; `Storage__UploadsDirectory=/data/uploads`). Для масштабирования на несколько ВМ/внешних клиентов следующий шаг — Object Storage (S3) с presigned URL (изменение [`FfmpegMediaProcessor`](src/MediaWorkerService/MediaProcessing/FfmpegMediaProcessor.cs)).
2. **Один экземпляр Manager.** SignalR без backplane не масштабируется горизонтально. Для нескольких реплик нужны Application Load Balancer со sticky sessions и Redis backplane.
3. **Секреты.** `.env` на ВМ — приемлемо для одного окружения. Для production используйте Yandex Lockbox и выдачу секретов в переменные окружения при старте.
4. **Бэкапы.** Для managed PostgreSQL бэкапы автоматические. Для контейнерного PostgreSQL настройте `pg_dump` по расписанию; volume RabbitMQ — не источник истины.
5. **Логи и метрики.** Реализованы OpenTelemetry (traces → Jaeger), Prometheus `/metrics` и sink логов в Elasticsearch (раздел 12). Для централизованного сбора в Yandex Cloud можно перейти на Cloud Logging (fluent-bit) и Monitoring.
6. **Стоимость.** Ориентировочно: ВМ 2 vCPU / 4 ГБ + 50 ГБ SSD, Container Registry, трафик. Точную оценку смотрите в калькуляторе Yandex Cloud; managed PostgreSQL/RabbitMQ увеличивают стоимость.
