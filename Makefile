# CloudMediaVortex — локальные команды разработки.
# Требуется .NET SDK 10, Docker Desktop, ffmpeg (для воркера).
# На Windows команды можно запускать из Git Bash / WSL; либо используйте dotnet напрямую.

SERVICE ?= MediaWorkerService

.PHONY: help build test integration-test coverage format lint infra-up infra-down run-identity run-manager run-worker docker-build smoke k8s-up k8s-down k8s-apply k8s-validate

help: ## Показать список команд
	@grep -E '^[a-zA-Z_-]+:.*?## .*$$' $(MAKEFILE_LIST) | awk 'BEGIN {FS = ":.*?## "}; {printf "  \033[36m%-16s\033[0m %s\n", $$1, $$2}'

build: ## Собрать решение (Release, warnings as errors)
	dotnet build -c Release

test: ## Запустить тесты
	dotnet test -c Release

format: ## Отформатировать код
	dotnet format

lint: ## Проверить форматирование и анализаторы без изменений
	dotnet format --verify-no-changes

infra-up: ## Поднять инфраструктуру (PostgreSQL, RabbitMQ, Jaeger, Prometheus, Grafana, ELK, Logstash)
	docker compose up -d

infra-down: ## Остановить инфраструктуру
	docker compose down

run-identity: ## Запустить IdentityService (http://localhost:5001)
	dotnet run --project src/IdentityService --urls "http://localhost:5001"

run-manager: ## Запустить MediaManagerService (http://localhost:5000)
	dotnet run --project src/MediaManagerService --urls "http://localhost:5000"

run-worker: ## Запустить MediaWorkerService
	dotnet run --project src/MediaWorkerService

docker-build: ## Собрать Docker-образ сервиса (SERVICE=...)
	docker build --build-arg SERVICE=$(SERVICE) --build-arg INSTALL_FFMPEG=false -t cmv-$(SERVICE):local .

smoke: ## E2E smoke-тест развёрнутого стека (BaseUrl=http://localhost:5000)
	pwsh -File deploy/smoke-test.ps1 -BaseUrl $(BaseUrl)

integration-test: ## Интеграционные тесты (Testcontainers; требуется Docker)
	dotnet test tests/CloudMediaVortex.IntegrationTests -c Release

coverage: ## Покрытие unit-тестами (cobertura в TestResults/unit)
	dotnet test tests/CloudMediaVortex.Tests -c Release --collect:"XPlat Code Coverage" --settings coverlet.runsettings --results-directory TestResults/unit

k8s-up: ## Развернуть стек в minikube (сборка образов + apply)
	pwsh -File k8s/minikube-deploy.ps1

k8s-down: ## Удалить стек из minikube
	kubectl delete -k k8s/overlays/minikube --ignore-not-found

k8s-apply: ## Применить манифесты в текущий кластер
	kubectl apply -k k8s/overlays/minikube

k8s-validate: ## Отрендерить kustomize (проверка манифестов)
	kubectl kustomize k8s/overlays/minikube > /dev/null && kubectl kustomize k8s/overlays/cloud > /dev/null && echo "kustomize OK"
