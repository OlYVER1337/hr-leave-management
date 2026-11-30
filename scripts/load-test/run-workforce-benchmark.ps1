[CmdletBinding()]
param(
    [ValidateSet(50, 100)]
    [int]$Vus = 50,

    [ValidateRange(1, 100)]
    [int]$PageSize = 50,

    [ValidateSet("5m")]
    [string]$Duration = "5m",

    [ValidateRange(2000, 2100)]
    [int]$Year = (Get-Date).Year
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
Set-Location $repoRoot

function Invoke-Compose {
    param([string[]]$Arguments)

    $composeArguments = @(
        "-p", "hrbench",
        "-f", "docker-compose.yml",
        "-f", "docker-compose.loadtest.yml"
    ) + $Arguments

    & docker compose @composeArguments
    if ($LASTEXITCODE -ne 0) {
        throw "docker compose failed (exit code $LASTEXITCODE): $($Arguments -join ' ')"
    }
}

# Chỉ benchmark một commit đã được commit đầy đủ; không gắn SHA của HEAD
# cho source đang có thay đổi chưa commit.
$gitStatus = @(git status --porcelain --untracked-files=all)
if ($LASTEXITCODE -ne 0) {
    throw "Không đọc được trạng thái Git."
}

# Cho phép giữ raw/summary report Workforce từ những lượt trước ở thư mục evidence.
# Mọi thay đổi source và file chưa được quản lý khác vẫn phải commit/stash trước.
$unexpectedChanges = @(
    foreach ($entry in $gitStatus) {
        if ($entry.Length -lt 4) {
            $entry
            continue
        }

        $status = $entry.Substring(0, 2)
        $path = $entry.Substring(3).Replace('"', '')
        $isWorkforceEvidence = $path -match '^docs/testing/evidence/dynamic-authorization/workforce-[^/]+\.json

$gitSha = (& git rev-parse HEAD 2>$null)
if ($LASTEXITCODE -ne 0) {
    throw "Không lấy được Git SHA từ HEAD."
}
$gitSha = ($gitSha | Out-String).Trim()
if ($gitSha -notmatch '^[a-f0-9]{40}$') {
    throw "Git SHA không hợp lệ: cần đủ 40 ký tự hex."
}

if (-not (Test-Path -LiteralPath ".env")) {
    throw "Không tìm thấy .env. Hãy cấu hình credentials cho stack hrbench trước khi chạy."
}

$reportDirectory = Join-Path $repoRoot "docs\testing\evidence\dynamic-authorization"
if (-not (Test-Path -LiteralPath $reportDirectory)) {
    New-Item -ItemType Directory -Path $reportDirectory -Force | Out-Null
}

$timestamp = Get-Date -Format "yyyyMMdd-HHmmss"
$reportPrefix = "workforce-$($Vus)vu-page$($PageSize)-$timestamp"
$rawReportName = "$reportPrefix-raw.json"
$summaryReportName = "$reportPrefix-summary.json"
$rawReportPath = Join-Path $reportDirectory $rawReportName
$summaryReportPath = Join-Path $reportDirectory $summaryReportName

if ((Test-Path -LiteralPath $rawReportPath) -or (Test-Path -LiteralPath $summaryReportPath)) {
    throw "Report path đã tồn tại; không ghi đè evidence cũ."
}

Write-Host "Git SHA : $gitSha"
Write-Host "Workload: $Vus VU, $Duration, PAGE_SIZE=$PageSize, YEAR=$Year"
Write-Host "Reports : $rawReportName ; $summaryReportName"

# Khởi động SQL/Redis nếu chưa chạy; không xóa volume và không reseed dữ liệu.
Invoke-Compose -Arguments @("up", "-d", "sqlserver", "redis")

# Build lại HR/Leave từ working tree hiện tại rồi recreate đúng hai API.
Invoke-Compose -Arguments @("up", "-d", "--build", "--force-recreate", "hr-service", "leave-service")

$readyDeadline = (Get-Date).AddMinutes(5)
$servicesReady = $false
while ((Get-Date) -lt $readyDeadline) {
    try {
        Invoke-RestMethod -Uri "http://localhost:18081/health/ready" -TimeoutSec 5 | Out-Null
        Invoke-RestMethod -Uri "http://localhost:18082/health/ready" -TimeoutSec 5 | Out-Null
        $servicesReady = $true
        break
    }
    catch {
        Start-Sleep -Seconds 5
    }
}
if (-not $servicesReady) {
    throw "HR/Leave chưa ready sau 5 phút. Kiểm tra: docker compose -p hrbench -f docker-compose.yml -f docker-compose.loadtest.yml ps"
}

# Chạy trên stack kiểm thử cô lập. Script workforce chỉ đọc dữ liệu,
# không seed hoặc thay đổi trạng thái đơn nghỉ.
$k6Arguments = @(
    "-p", "hrbench",
    "-f", "docker-compose.yml",
    "-f", "docker-compose.loadtest.yml",
    "--profile", "loadtest",
    "run", "--rm",
    "-e", "GIT_SHA=$gitSha",
    "-e", "VUS=$Vus",
    "-e", "DURATION=$Duration",
    "-e", "PAGE_SIZE=$PageSize",
    "-e", "YEAR=$Year",
    "-e", "REPORT_JSON=/reports/$rawReportName",
    "-e", "REPORT_SUMMARY_JSON=/reports/$summaryReportName",
    "k6", "run", "/scripts/workforce.js"
)
& docker compose @k6Arguments
$k6ExitCode = $LASTEXITCODE

# Kiểm tra provenance trên cả raw export và summary JSON, kể cả khi ngưỡng
# k6 thất bại để vẫn giữ lại report phục vụ điều tra.
if (-not (Test-Path -LiteralPath $rawReportPath)) {
    throw "Thiếu raw report: $rawReportPath"
}
if (-not (Test-Path -LiteralPath $summaryReportPath)) {
    throw "Thiếu summary report: $summaryReportPath"
}

try {
    $rawReport = Get-Content -LiteralPath $rawReportPath -Raw | ConvertFrom-Json
    $summaryReport = Get-Content -LiteralPath $summaryReportPath -Raw | ConvertFrom-Json
}
catch {
    throw "Report không phải JSON hợp lệ: $($_.Exception.Message)"
}

if ($rawReport.benchmark_metadata.git_sha -cne $gitSha) {
    throw "Git SHA trong raw report không khớp HEAD. Expected=$gitSha; Actual=$($rawReport.benchmark_metadata.git_sha)"
}
if ($summaryReport.git_sha -cne $gitSha) {
    throw "Git SHA trong summary report không khớp HEAD. Expected=$gitSha; Actual=$($summaryReport.git_sha)"
}
if ([int]$summaryReport.vus -ne $Vus -or [int]$summaryReport.page_size -ne $PageSize -or $summaryReport.duration -ne $Duration) {
    throw "Workload metadata trong summary report không khớp tham số chạy."
}

$currentSha = (& git rev-parse HEAD 2>$null)
if ($LASTEXITCODE -ne 0 -or ($currentSha | Out-String).Trim() -cne $gitSha) {
    throw "HEAD đã thay đổi trong lúc benchmark; không thể xác nhận provenance."
}

Write-Host ""
Write-Host "Đã xác minh Git SHA trong cả raw và summary report."
Write-Host "Git SHA       : $gitSha"
Write-Host "Requests      : $($summaryReport.requests)"
Write-Host "RPS           : $($summaryReport.rps)"
Write-Host "P50 / P95 (ms): $($summaryReport.p50_ms) / $($summaryReport.p95_ms)"
Write-Host "HTTP errors   : $($summaryReport.http_errors)"
Write-Host "Raw report    : $rawReportPath"
Write-Host "Summary report: $summaryReportPath"

if ($k6ExitCode -ne 0) {
    throw "k6 kết thúc với exit code $k6ExitCode. Hai report đã được giữ lại; kiểm tra thresholds và errors trước khi dùng kết quả."
}


        if (-not ($isWorkforceEvidence -and $status -eq "??")) {
            $entry
        }
    }
)
if ($unexpectedChanges.Count -gt 0) {
    $details = [string]::Join([Environment]::NewLine, $unexpectedChanges)
    throw "Working tree có thay đổi ngoài raw/summary Workforce report. Hãy commit hoặc stash trước khi benchmark để Git SHA đại diện đúng source: $details"
}

$gitSha = (& git rev-parse HEAD 2>$null)
if ($LASTEXITCODE -ne 0) {
    throw "Không lấy được Git SHA từ HEAD."
}
$gitSha = ($gitSha | Out-String).Trim()
if ($gitSha -notmatch '^[a-f0-9]{40}$') {
    throw "Git SHA không hợp lệ: cần đủ 40 ký tự hex."
}

if (-not (Test-Path -LiteralPath ".env")) {
    throw "Không tìm thấy .env. Hãy cấu hình credentials cho stack hrbench trước khi chạy."
}

$reportDirectory = Join-Path $repoRoot "docs\testing\evidence\dynamic-authorization"
if (-not (Test-Path -LiteralPath $reportDirectory)) {
    New-Item -ItemType Directory -Path $reportDirectory -Force | Out-Null
}

$timestamp = Get-Date -Format "yyyyMMdd-HHmmss"
$reportPrefix = "workforce-$($Vus)vu-page$($PageSize)-$timestamp"
$rawReportName = "$reportPrefix-raw.json"
$summaryReportName = "$reportPrefix-summary.json"
$rawReportPath = Join-Path $reportDirectory $rawReportName
$summaryReportPath = Join-Path $reportDirectory $summaryReportName

if ((Test-Path -LiteralPath $rawReportPath) -or (Test-Path -LiteralPath $summaryReportPath)) {
    throw "Report path đã tồn tại; không ghi đè evidence cũ."
}

Write-Host "Git SHA : $gitSha"
Write-Host "Workload: $Vus VU, $Duration, PAGE_SIZE=$PageSize, YEAR=$Year"
Write-Host "Reports : $rawReportName ; $summaryReportName"

# Khởi động SQL/Redis nếu chưa chạy; không xóa volume và không reseed dữ liệu.
Invoke-Compose -Arguments @("up", "-d", "sqlserver", "redis")

# Build lại HR/Leave từ working tree hiện tại rồi recreate đúng hai API.
Invoke-Compose -Arguments @("up", "-d", "--build", "--force-recreate", "hr-service", "leave-service")

$readyDeadline = (Get-Date).AddMinutes(5)
$servicesReady = $false
while ((Get-Date) -lt $readyDeadline) {
    try {
        Invoke-RestMethod -Uri "http://localhost:18081/health/ready" -TimeoutSec 5 | Out-Null
        Invoke-RestMethod -Uri "http://localhost:18082/health/ready" -TimeoutSec 5 | Out-Null
        $servicesReady = $true
        break
    }
    catch {
        Start-Sleep -Seconds 5
    }
}
if (-not $servicesReady) {
    throw "HR/Leave chưa ready sau 5 phút. Kiểm tra: docker compose -p hrbench -f docker-compose.yml -f docker-compose.loadtest.yml ps"
}

# Chạy trên stack kiểm thử cô lập. Script workforce chỉ đọc dữ liệu,
# không seed hoặc thay đổi trạng thái đơn nghỉ.
$k6Arguments = @(
    "-p", "hrbench",
    "-f", "docker-compose.yml",
    "-f", "docker-compose.loadtest.yml",
    "--profile", "loadtest",
    "run", "--rm",
    "-e", "GIT_SHA=$gitSha",
    "-e", "VUS=$Vus",
    "-e", "DURATION=$Duration",
    "-e", "PAGE_SIZE=$PageSize",
    "-e", "YEAR=$Year",
    "-e", "REPORT_JSON=/reports/$rawReportName",
    "-e", "REPORT_SUMMARY_JSON=/reports/$summaryReportName",
    "k6", "run", "/scripts/workforce.js"
)
& docker compose @k6Arguments
$k6ExitCode = $LASTEXITCODE

# Kiểm tra provenance trên cả raw export và summary JSON, kể cả khi ngưỡng
# k6 thất bại để vẫn giữ lại report phục vụ điều tra.
if (-not (Test-Path -LiteralPath $rawReportPath)) {
    throw "Thiếu raw report: $rawReportPath"
}
if (-not (Test-Path -LiteralPath $summaryReportPath)) {
    throw "Thiếu summary report: $summaryReportPath"
}

try {
    $rawReport = Get-Content -LiteralPath $rawReportPath -Raw | ConvertFrom-Json
    $summaryReport = Get-Content -LiteralPath $summaryReportPath -Raw | ConvertFrom-Json
}
catch {
    throw "Report không phải JSON hợp lệ: $($_.Exception.Message)"
}

if ($rawReport.benchmark_metadata.git_sha -cne $gitSha) {
    throw "Git SHA trong raw report không khớp HEAD. Expected=$gitSha; Actual=$($rawReport.benchmark_metadata.git_sha)"
}
if ($summaryReport.git_sha -cne $gitSha) {
    throw "Git SHA trong summary report không khớp HEAD. Expected=$gitSha; Actual=$($summaryReport.git_sha)"
}
if ([int]$summaryReport.vus -ne $Vus -or [int]$summaryReport.page_size -ne $PageSize -or $summaryReport.duration -ne $Duration) {
    throw "Workload metadata trong summary report không khớp tham số chạy."
}

$currentSha = (& git rev-parse HEAD 2>$null)
if ($LASTEXITCODE -ne 0 -or ($currentSha | Out-String).Trim() -cne $gitSha) {
    throw "HEAD đã thay đổi trong lúc benchmark; không thể xác nhận provenance."
}

Write-Host ""
Write-Host "Đã xác minh Git SHA trong cả raw và summary report."
Write-Host "Git SHA       : $gitSha"
Write-Host "Requests      : $($summaryReport.requests)"
Write-Host "RPS           : $($summaryReport.rps)"
Write-Host "P50 / P95 (ms): $($summaryReport.p50_ms) / $($summaryReport.p95_ms)"
Write-Host "HTTP errors   : $($summaryReport.http_errors)"
Write-Host "Raw report    : $rawReportPath"
Write-Host "Summary report: $summaryReportPath"

if ($k6ExitCode -ne 0) {
    throw "k6 kết thúc với exit code $k6ExitCode. Hai report đã được giữ lại; kiểm tra thresholds và errors trước khi dùng kết quả."
}
