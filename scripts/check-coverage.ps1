# Проверка покрытия бизнес-логики по cobertura-отчёту (используется в CI).
# Считает суммарный line-rate только по перечисленным бизнес-классам
# (инфраструктура/Program/миграции проверяются интеграционными тестами).
#
# Пример: pwsh -File scripts/check-coverage.ps1 -Report TestResults/unit/**/coverage.cobertura.xml

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$Report,

    [double]$Threshold = 60,

    [string[]]$Include = @(
        'MediaManagerService.Infrastructure.MediaFormats',
        'MediaManagerService.Statistics.',
        'MediaManagerService.Security.ClaimsPrincipalExtensions',
        'MediaManagerService.Middleware.ExceptionHandlingMiddleware',
        'IdentityService.Security.PasswordHasher',
        'IdentityService.Security.JwtTokenService',
        'MediaWorkerService.Infrastructure.JobProcessingLimits',
        'MediaWorkerService.MediaProcessing.FfmpegOptions'
    )
)

$ErrorActionPreference = "Stop"

$files = Get-ChildItem -Path $Report -ErrorAction SilentlyContinue
if (-not $files) {
    $files = @(Get-Item $Report)
}

$total = 0
$covered = 0

foreach ($file in $files) {
    $xml = [xml](Get-Content $file.FullName)
    foreach ($package in $xml.coverage.packages.package) {
        foreach ($class in $package.classes.class) {
            $name = [string]$class.name
            $matched = $false
            foreach ($pattern in $Include) {
                if ($name -like "*$pattern*") { $matched = $true; break }
            }
            if (-not $matched) { continue }

            foreach ($line in $class.lines.line) {
                $total++
                if ([int]$line.hits -gt 0) { $covered++ }
            }
        }
    }
}

if ($total -eq 0) {
    Write-Error "No business-logic lines matched the coverage filter (report: $Report)."
    exit 1
}

$rate = [math]::Round(100.0 * $covered / $total, 2)
Write-Host "Business-logic coverage: $rate% ($covered/$total lines). Threshold: $Threshold%."

if ($rate -lt $Threshold) {
    Write-Error "Coverage $rate% is below the required $Threshold%."
    exit 1
}

Write-Host "Coverage check passed."
