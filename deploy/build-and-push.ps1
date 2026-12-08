# Build the three CloudMediaVortex images and push them to Yandex Container Registry.
#
# Prerequisites:
#   yc config set folder-id <folder-id>
#   yc container registry create --name cmv
#
# Example:
#   .\deploy\build-and-push.ps1 -RegistryId crp1234567890abcdef -Tag v1
#
# -InstallYandexCa adds the Yandex Cloud root CA (required for Yandex MQ for RabbitMQ, amqps).

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$RegistryId,

    [string]$Tag = (Get-Date -Format "yyyyMMdd-HHmmss"),

    [switch]$InstallYandexCa
)

$ErrorActionPreference = "Stop"

function Assert-Command([string]$Name) {
    if (-not (Get-Command $Name -ErrorAction SilentlyContinue)) {
        throw "Command '$Name' was not found in PATH."
    }
}

Assert-Command docker
Assert-Command yc

$root = Split-Path -Parent $PSScriptRoot
$registry = "cr.yandex/$RegistryId"
$installCa = if ($InstallYandexCa) { "true" } else { "false" }

$services = @(
    @{ Image = "cmv-identity"; Project = "IdentityService";     Ffmpeg = "false" },
    @{ Image = "cmv-manager";  Project = "MediaManagerService"; Ffmpeg = "false" },
    @{ Image = "cmv-worker";   Project = "MediaWorkerService";  Ffmpeg = "true"  }
)

Push-Location $root
try {
    Write-Host "==> Configuring docker for Yandex Container Registry" -ForegroundColor Cyan
    yc container registry configure-docker
    if ($LASTEXITCODE -ne 0) { throw "yc container registry configure-docker failed." }

    foreach ($service in $services) {
        $image = "$registry/$($service.Image)"
        Write-Host "==> Building ${image}:$Tag (SERVICE=$($service.Project), ffmpeg=$($service.Ffmpeg))" -ForegroundColor Cyan

        docker build `
            --file Dockerfile `
            --build-arg "SERVICE=$($service.Project)" `
            --build-arg "INSTALL_FFMPEG=$($service.Ffmpeg)" `
            --build-arg "INSTALL_YANDEX_CA=$installCa" `
            --tag "${image}:$Tag" `
            --tag "${image}:latest" `
            .

        if ($LASTEXITCODE -ne 0) { throw "Build of $image failed." }
    }

    foreach ($service in $services) {
        $image = "$registry/$($service.Image)"
        Write-Host "==> Pushing ${image}:$Tag" -ForegroundColor Cyan
        docker push "${image}:$Tag"
        if ($LASTEXITCODE -ne 0) { throw "docker push ${image}:$Tag failed." }

        docker push "${image}:latest"
        if ($LASTEXITCODE -ne 0) { throw "docker push ${image}:latest failed." }
    }

    Write-Host ""
    Write-Host "Done. Images are published with tag '$Tag'." -ForegroundColor Green
    Write-Host "Set these values in deploy/.env on the VM:"
    Write-Host "  REGISTRY=$registry"
    Write-Host "  TAG=$Tag"
}
finally {
    Pop-Location
}
