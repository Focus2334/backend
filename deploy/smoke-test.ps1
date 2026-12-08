# End-to-end smoke test for a deployed CloudMediaVortex stack.
#
# Example:
#   .\deploy\smoke-test.ps1 -BaseUrl http://84.201.135.19
#   .\deploy\smoke-test.ps1 -BaseUrl https://cmv.example.com -Email user@example.com -Password StrongPass123
#
# Checks: /health -> register (or login) -> /api/auth/me -> POST /api/jobs -> poll status -> GET /api/jobs.

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$BaseUrl,

    [string]$Email,

    [string]$Password = "StrongPass123",

    [string]$SourceUrl = "https://test-videos.co.uk/vids/bigbuckbunny/mp4/h264/360/Big_Buck_Bunny_360_10s_1MB.mp4",

    [string]$TargetFormat = "webm",

    [int]$TimeoutSeconds = 120
)

$ErrorActionPreference = "Stop"
$BaseUrl = $BaseUrl.TrimEnd("/")

function Invoke-Api {
    param(
        [string]$Method = "GET",
        [string]$Path,
        [hashtable]$Headers,
        [object]$Body
    )

    $params = @{
        Method      = $Method
        Uri         = "$BaseUrl$Path"
        TimeoutSec  = 30
        ErrorAction = "Stop"
    }

    if ($Headers) { $params.Headers = $Headers }
    if ($null -ne $Body) {
        $params.ContentType = "application/json"
        $params.Body = ($Body | ConvertTo-Json -Compress)
    }

    return Invoke-RestMethod @params
}

Write-Host "==> Health: $BaseUrl/health" -ForegroundColor Cyan
$health = Invoke-Api -Path "/health"
Write-Host "    OK: $($health.status) / $($health.service)" -ForegroundColor Green

$headers = $null

if (-not $Email) {
    $Email = "smoke-$([guid]::NewGuid().ToString('N').Substring(0, 8))@example.com"
    Write-Host "==> Register: $Email" -ForegroundColor Cyan
    $auth = Invoke-Api -Method Post -Path "/api/auth/register" -Body @{ email = $Email; password = $Password }
}
else {
    Write-Host "==> Login: $Email" -ForegroundColor Cyan
    $auth = Invoke-Api -Method Post -Path "/api/auth/login" -Body @{ email = $Email; password = $Password }
}

Write-Host "    OK: userId=$($auth.userId), token length=$($auth.accessToken.Length)" -ForegroundColor Green
$headers = @{ Authorization = "Bearer $($auth.accessToken)" }

Write-Host "==> Current user: /api/auth/me" -ForegroundColor Cyan
$me = Invoke-Api -Path "/api/auth/me" -Headers $headers
Write-Host "    OK: $($me.email) / $($me.role)" -ForegroundColor Green

Write-Host "==> Create job: $SourceUrl -> $TargetFormat" -ForegroundColor Cyan
$job = Invoke-Api -Method Post -Path "/api/jobs" -Headers $headers -Body @{
    sourceUrl    = $SourceUrl
    targetFormat = $TargetFormat
}
Write-Host "    OK: jobId=$($job.id), status=$($job.status)" -ForegroundColor Green

Write-Host "==> Polling status (timeout ${TimeoutSeconds}s)" -ForegroundColor Cyan
$deadline = (Get-Date).AddSeconds($TimeoutSeconds)
$status = $job.status

while ((Get-Date) -lt $deadline) {
    Start-Sleep -Seconds 5
    $current = Invoke-Api -Path "/api/jobs/$($job.id)" -Headers $headers
    $status = $current.status
    Write-Host "    status=$status attempts=$($current.attempts) updated=$($current.lastUpdated)"

    if ($status -eq "Completed" -or $status -eq "Failed") { break }
}

Write-Host "==> History: /api/jobs" -ForegroundColor Cyan
$history = Invoke-Api -Path "/api/jobs?skip=0&take=10" -Headers $headers
Write-Host "    OK: $(@($history).Count) job(s)" -ForegroundColor Green

Write-Host ""
if ($status -eq "Completed") {
    Write-Host "RESULT: PASS (job $($job.id) completed)" -ForegroundColor Green
    exit 0
}

Write-Host "RESULT: FAIL (job $($job.id) status=$status)" -ForegroundColor Red
exit 1
