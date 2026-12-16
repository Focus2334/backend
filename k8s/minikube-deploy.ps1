# Развернуть CloudMediaVortex в локальном minikube: сборка образов внутри
# minikube Docker daemon и применение kustomize-оверлея.
#
# Пример: .\k8s\minikube-deploy.ps1
#         .\k8s\minikube-deploy.ps1 -SkipBuild   # только применить манифесты

[CmdletBinding()]
param(
    [string]$Profile = "minikube",
    [switch]$SkipBuild
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot

function Assert-Command([string]$Name) {
    if (-not (Get-Command $Name -ErrorAction SilentlyContinue)) {
        throw "Command '$Name' was not found in PATH."
    }
}

Assert-Command minikube
Assert-Command kubectl
Assert-Command docker

Write-Host "==> Ensuring minikube is running (profile: $Profile)" -ForegroundColor Cyan
minikube status --profile $Profile *> $null
if ($LASTEXITCODE -ne 0) {
    minikube start --profile $Profile
}

Write-Host "==> Enabling ingress addon" -ForegroundColor Cyan
minikube addons enable ingress --profile $Profile

if (-not $SkipBuild) {
    Write-Host "==> Building images inside minikube Docker daemon" -ForegroundColor Cyan
    minikube -p $Profile docker-env --shell powershell | Invoke-Expression

    $services = @(
        @{ Image = "cmv-identity"; Project = "IdentityService"; Ffmpeg = "false" },
        @{ Image = "cmv-manager"; Project = "MediaManagerService"; Ffmpeg = "false" },
        @{ Image = "cmv-worker"; Project = "MediaWorkerService"; Ffmpeg = "true" }
    )

    Push-Location $root
    try {
        foreach ($service in $services) {
            Write-Host "==> docker build $($service.Image):latest" -ForegroundColor Cyan
            docker build `
                --file Dockerfile `
                --build-arg "SERVICE=$($service.Project)" `
                --build-arg "INSTALL_FFMPEG=$($service.Ffmpeg)" `
                --tag "$($service.Image):latest" `
                .
            if ($LASTEXITCODE -ne 0) { throw "Build of $($service.Image) failed." }
        }
    }
    finally {
        Pop-Location
    }
}

Write-Host "==> Applying manifests (k8s/overlays/minikube)" -ForegroundColor Cyan
kubectl apply -k (Join-Path $root "k8s/overlays/minikube")
if ($LASTEXITCODE -ne 0) { throw "kubectl apply failed." }

Write-Host "==> Waiting for rollouts" -ForegroundColor Cyan
kubectl -n cloudmediavortex rollout status deployment/identity --timeout=180s
kubectl -n cloudmediavortex rollout status deployment/manager --timeout=180s
kubectl -n cloudmediavortex rollout status deployment/worker --timeout=180s

$ip = (minikube ip --profile $Profile)
Write-Host ""
Write-Host "Done." -ForegroundColor Green
Write-Host "Add to hosts file:  $ip  cmv.local" -ForegroundColor Green
Write-Host "Ingress: http://cmv.local/ (auth: http://cmv.local/api/auth)" -ForegroundColor Green
