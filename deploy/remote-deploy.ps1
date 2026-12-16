# Copy the production stack to a Yandex Cloud VM and (re)start it.
#
# Requirements:
#   - Ubuntu 24.04 VM with Docker (see deploy/cloud-init.yaml);
#   - filled deploy/.env (template: deploy/.env.example);
#   - SSH key added when the VM was created.
#
# Example:
#   .\deploy\remote-deploy.ps1 -VmIp 203.0.113.10 -Tag v1
#
# -Tag updates TAG in the remote .env (if omitted, the current value is used).

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$VmIp,

    [string]$User = "ubuntu",

    [string]$SshKeyPath = "$HOME\.ssh\id_ed25519",

    [string]$RemoteDir = "/opt/cloudmediavortex",

    [string]$Tag,

    # Skip docker login to cr.yandex (for example, when the registry is already logged in).
    [switch]$SkipRegistryLogin
)

$ErrorActionPreference = "Stop"

function Assert-Command([string]$Name) {
    if (-not (Get-Command $Name -ErrorAction SilentlyContinue)) {
        throw "Command '$Name' was not found in PATH (OpenSSH client is required)."
    }
}

Assert-Command ssh
Assert-Command scp
if (-not $SkipRegistryLogin) { Assert-Command yc }

$envFile = Join-Path $PSScriptRoot ".env"
if (-not (Test-Path $envFile)) {
    throw "Missing $envFile. Copy deploy/.env.example to deploy/.env and fill in the values."
}

if (-not (Test-Path $SshKeyPath)) {
    $fallback = Join-Path $HOME ".ssh\id_rsa"
    if (Test-Path $fallback) {
        $SshKeyPath = $fallback
    }
    else {
        throw "SSH key not found: $SshKeyPath. Pass the correct path with -SshKeyPath."
    }
}

$sshTarget = "$User@$VmIp"

Write-Host "==> Copying files to ${sshTarget}:$RemoteDir (key: $SshKeyPath)" -ForegroundColor Cyan

ssh -i $SshKeyPath -o StrictHostKeyChecking=accept-new $sshTarget "mkdir -p '$RemoteDir'"
if ($LASTEXITCODE -ne 0) { throw "Failed to create $RemoteDir on the VM." }

scp -i $SshKeyPath -o StrictHostKeyChecking=accept-new `
    (Join-Path $PSScriptRoot "docker-compose.yml") `
    (Join-Path $PSScriptRoot "Caddyfile") `
    $envFile `
    "${sshTarget}:$RemoteDir/"
if ($LASTEXITCODE -ne 0) { throw "scp failed." }

# Демонстрационный фронтенд (статика) раздаётся Caddy из $RemoteDir/frontend.
$frontendDir = Join-Path (Split-Path -Parent $PSScriptRoot) "frontend"
if (Test-Path $frontendDir) {
    Write-Host "==> Copying frontend to ${sshTarget}:$RemoteDir/frontend" -ForegroundColor Cyan
    ssh -i $SshKeyPath -o StrictHostKeyChecking=accept-new $sshTarget "mkdir -p '$RemoteDir/frontend'"
    if ($LASTEXITCODE -ne 0) { throw "Failed to create $RemoteDir/frontend on the VM." }

    scp -i $SshKeyPath -o StrictHostKeyChecking=accept-new -r $frontendDir "${sshTarget}:$RemoteDir/"
    if ($LASTEXITCODE -ne 0) { throw "scp of frontend failed." }

    # Production-конфигурация: Identity и Manager доступны по одному origin (Caddy).
    $frontendConfig = Join-Path $PSScriptRoot "frontend.config.js"
    if (Test-Path $frontendConfig) {
        scp -i $SshKeyPath -o StrictHostKeyChecking=accept-new $frontendConfig "${sshTarget}:$RemoteDir/frontend/config.js"
        if ($LASTEXITCODE -ne 0) { throw "scp of frontend config failed." }
    }
}

# Наблюдаемость (ТЗ п.6): конфигурация Prometheus, алерты, Grafana и Logstash
# монтируются в контейнеры из $RemoteDir (см. deploy/docker-compose.yml, профиль observability).
Write-Host "==> Copying observability config to ${sshTarget}:$RemoteDir" -ForegroundColor Cyan
ssh -i $SshKeyPath -o StrictHostKeyChecking=accept-new $sshTarget "mkdir -p '$RemoteDir/grafana' '$RemoteDir/logstash'"
if ($LASTEXITCODE -ne 0) { throw "Failed to create observability directories on the VM." }

scp -i $SshKeyPath -o StrictHostKeyChecking=accept-new `
    (Join-Path $PSScriptRoot "prometheus.yml") `
    (Join-Path $PSScriptRoot "alerts.yml") `
    "${sshTarget}:$RemoteDir/"
if ($LASTEXITCODE -ne 0) { throw "scp of Prometheus config failed." }

$grafanaDir = Join-Path $PSScriptRoot "grafana"
if (Test-Path $grafanaDir) {
    scp -i $SshKeyPath -o StrictHostKeyChecking=accept-new -r $grafanaDir "${sshTarget}:$RemoteDir/"
    if ($LASTEXITCODE -ne 0) { throw "scp of grafana failed." }
}

$logstashDir = Join-Path $PSScriptRoot "logstash"
if (Test-Path $logstashDir) {
    scp -i $SshKeyPath -o StrictHostKeyChecking=accept-new -r $logstashDir "${sshTarget}:$RemoteDir/"
    if ($LASTEXITCODE -ne 0) { throw "scp of logstash failed." }
}

# Files created on Windows may use CRLF; Docker Compose, Caddy, Prometheus and
# Grafana provisioning require LF.
Write-Host "==> Normalizing line endings (LF)" -ForegroundColor Cyan
ssh -i $SshKeyPath -o StrictHostKeyChecking=accept-new $sshTarget "cd '$RemoteDir' && sed -i 's/\r$//' .env docker-compose.yml Caddyfile prometheus.yml alerts.yml && find grafana logstash -type f \( -name '*.yml' -o -name '*.yaml' -o -name '*.json' -o -name '*.conf' \) -exec sed -i 's/\r$//' {} +"
if ($LASTEXITCODE -ne 0) { throw "Failed to normalize line endings." }

if (-not $SkipRegistryLogin) {
    Write-Host "==> docker login cr.yandex (IAM token)" -ForegroundColor Cyan
    $iamToken = yc iam create-token
    if ($LASTEXITCODE -ne 0 -or -not $iamToken) { throw "Failed to get an IAM token (yc iam create-token)." }

    $iamToken | ssh -i $SshKeyPath -o StrictHostKeyChecking=accept-new $sshTarget "docker login --username iam --password-stdin cr.yandex"
    if ($LASTEXITCODE -ne 0) { throw "docker login cr.yandex failed." }
}

if ($Tag) {
    Write-Host "==> Setting TAG=$Tag in .env" -ForegroundColor Cyan
    ssh -i $SshKeyPath -o StrictHostKeyChecking=accept-new $sshTarget "sed -i 's/^TAG=.*/TAG=$Tag/' '$RemoteDir/.env'"
    if ($LASTEXITCODE -ne 0) { throw "Failed to update TAG in .env." }
}

Write-Host "==> docker compose pull && up -d" -ForegroundColor Cyan
ssh -i $SshKeyPath -o StrictHostKeyChecking=accept-new $sshTarget "cd '$RemoteDir' && docker compose pull && docker compose up -d --remove-orphans"
if ($LASTEXITCODE -ne 0) { throw "docker compose failed." }

Write-Host "==> Container status" -ForegroundColor Cyan
ssh -i $SshKeyPath -o StrictHostKeyChecking=accept-new $sshTarget "cd '$RemoteDir' && docker compose ps"

Write-Host ""
Write-Host "Check: http://$VmIp/health" -ForegroundColor Green
