#
# Единый multi-stage Dockerfile для всех сервисов CloudMediaVortex.
# Сервис выбирается build-arg'ом SERVICE:
#   IdentityService | MediaManagerService | MediaWorkerService
#
# Пример:
#   docker build --build-arg SERVICE=MediaWorkerService \
#                --build-arg INSTALL_FFMPEG=true \
#                -t cr.yandex/<registry-id>/cmv-worker:latest .
#
# INSTALL_FFMPEG=true нужен только воркеру.
# INSTALL_YANDEX_CA=true добавляет корневой сертификат Yandex Cloud
# (нужен для подключения к Yandex MQ for RabbitMQ по amqps://).

ARG DOTNET_VERSION=10.0

# ---------- build ----------
FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS build

ARG SERVICE
WORKDIR /src

# Сначала только csproj — слой restore кэшируется между сборками.
COPY src/Contracts/Contracts.csproj src/Contracts/
COPY src/Telemetry/Telemetry.csproj src/Telemetry/
COPY src/IdentityService/IdentityService.csproj src/IdentityService/
COPY src/MediaManagerService/MediaManagerService.csproj src/MediaManagerService/
COPY src/MediaWorkerService/MediaWorkerService.csproj src/MediaWorkerService/

RUN dotnet restore src/Telemetry/Telemetry.csproj \
 && dotnet restore src/IdentityService/IdentityService.csproj \
 && dotnet restore src/MediaManagerService/MediaManagerService.csproj \
 && dotnet restore src/MediaWorkerService/MediaWorkerService.csproj

# Затем исходники и публикация выбранного сервиса.
COPY src/ src/

RUN test -n "$SERVICE" || (echo "SERVICE build-arg is required" >&2; exit 1)
RUN dotnet publish "src/${SERVICE}/${SERVICE}.csproj" \
        -c Release \
        -o /app/publish \
        --no-restore \
        /p:UseAppHost=false

# ---------- runtime ----------
FROM mcr.microsoft.com/dotnet/aspnet:${DOTNET_VERSION} AS runtime

ARG SERVICE
ARG INSTALL_FFMPEG=false
ARG INSTALL_YANDEX_CA=false

ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_RUNNING_IN_CONTAINER=true \
    APP_DLL=${SERVICE}.dll

# curl нужен для healthcheck, ffmpeg — только воркеру.
RUN apt-get update \
 && apt-get install -y --no-install-recommends ca-certificates curl \
 && if [ "$INSTALL_FFMPEG" = "true" ]; then \
        apt-get install -y --no-install-recommends ffmpeg; \
    fi \
 && if [ "$INSTALL_YANDEX_CA" = "true" ]; then \
        curl -fsSL https://storage.yandexcloud.net/cloud-certs/CA.pem \
            -o /usr/local/share/ca-certificates/yandex-cloud-ca.crt \
        && update-ca-certificates; \
    fi \
 && rm -rf /var/lib/apt/lists/*

WORKDIR /app
COPY --from=build /app/publish ./

# Каталоги результатов (/data/output) и загрузок (/data/uploads) монтируются как
# volumes (см. docker-compose). Права app:app нужны, чтобы manager/worker могли
# читать и записывать в эти общие volumes.
RUN mkdir -p /data/output /data/uploads && chown -R app:app /data
USER app

EXPOSE 8080

# exec — чтобы SIGTERM доходил до dotnet (корректный graceful shutdown).
ENTRYPOINT ["sh", "-c", "exec dotnet \"$APP_DLL\""]
