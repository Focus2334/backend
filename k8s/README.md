# Kubernetes (kustomize) — CloudMediaVortex

Деплой стека в Kubernetes. База — в [`base/`](base/), оверлеи — в [`overlays/`](overlays/).
Облачный деплой через Docker Compose (Яндекс Облако) остаётся в [`deploy/`](../deploy/) и не затрагивается.

## Состав (base)

| Ресурс | Файл |
|---|---|
| Namespace | [`base/namespace.yaml`](base/namespace.yaml) |
| ConfigMap (env, не секреты) | [`base/configmap.yaml`](base/configmap.yaml) |
| Secret (шаблон) | [`base/secret.yaml`](base/secret.yaml) |
| PVC общего тома (output/uploads) | [`base/storage.yaml`](base/storage.yaml) |
| PostgreSQL (StatefulSet + headless Service) | [`base/postgres.yaml`](base/postgres.yaml) |
| RabbitMQ (StatefulSet + headless Service) | [`base/rabbitmq.yaml`](base/rabbitmq.yaml) |
| IdentityService (Deployment + Service) | [`base/identity.yaml`](base/identity.yaml) |
| MediaManagerService (Deployment + Service) | [`base/manager.yaml`](base/manager.yaml) |
| MediaWorkerService (Deployment + Service) | [`base/worker.yaml`](base/worker.yaml) |
| Ingress (nginx) | [`base/ingress.yaml`](base/ingress.yaml) |

Все три сервиса отдают:
- **liveness** `GET /health`;
- **readiness** `GET /health/ready` (проверяет PostgreSQL, а Manager/Worker — ещё и RabbitMQ);
- метрики `GET /metrics`.

## Секреты (K8s Secrets)

Секреты не хранятся в git: в [`base/secret.yaml`](base/secret.yaml) только плейсхолдеры.
Создание реального секрета (пример — Яндекс Облако / любой кластер):

```bash
kubectl create secret generic cmv-secrets -n cloudmediavortex \
  --from-literal=JWT_SIGNING_KEY="$(openssl rand -base64 48)" \
  --from-literal=POSTGRES_PASSWORD="<hex>" \
  --from-literal=RABBITMQ_PASSWORD="<hex>" \
  --from-literal=POSTGRES_CONNECTION="Host=postgres;Port=5432;Database=cloudmediavortex;Username=cmv;Password=<hex>;SSL Mode=Disable" \
  --from-literal=RABBITMQ_CONNECTION="amqp://cmv:<hex>@rabbitmq:5672/" \
  --dry-run=client -o yaml > k8s/overlays/cloud/secret.local.yaml
```

Файл `k8s/**/secret.local.yaml` исключён из git ([`.gitignore`](../.gitignore)).

## Локально: minikube

```bash
# одной командой (сборка образов внутри minikube + apply + ожидание rollout)
pwsh -File k8s/minikube-deploy.ps1      # или: make k8s-up

# или вручную
minikube start
minikube addons enable ingress
eval $(minikube docker-env)             # PowerShell: minikube docker-env --shell powershell | Invoke-Expression
docker build --build-arg SERVICE=IdentityService     -t cmv-identity:latest .
docker build --build-arg SERVICE=MediaManagerService -t cmv-manager:latest .
docker build --build-arg SERVICE=MediaWorkerService --build-arg INSTALL_FFMPEG=true -t cmv-worker:latest .
kubectl apply -k k8s/overlays/minikube
```

Оверлей [`overlays/minikube`](overlays/minikube/kustomization.yaml) ставит `imagePullPolicy: Never`
(образы берутся из локального демона minikube). Добавьте в hosts: `$(minikube ip) cmv.local`.

Проверка:

```bash
kubectl -n cloudmediavortex get pods
curl -s http://cmv.local/health
```

## Облако (managed K8s)

```bash
kubectl apply -k k8s/overlays/cloud
```

Оверлей [`overlays/cloud`](overlays/cloud/kustomization.yaml) подставляет образы из `cr.yandex/<registry-id>`
и хост ingress. Замените `REPLACE_REGISTRY_ID` и host. Для многонодового кластера общий том `cmv-data`
должен поддерживать `ReadWriteMany` (NFS/облачный файловый том) — иначе Manager и Worker нужно
размещать на одной ноде (`podAffinity`) либо перейти на объектное хранилище.

## Наблюдаемость (опционально)

```bash
kubectl apply -k k8s/observability
```

Поднимает Jaeger (`/ui` на 16686) и Prometheus (9090). Kibana/Elasticsearch в кластере не разворачиваются —
логи можно смотреть через `kubectl logs` (Serilog JSON) либо подключить внешний ES.
