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

function ConvertTo-WindowsArgument {
    param([AllowEmptyString()][string]$Value)

    if ($Value.Length -gt 0 -and $Value -notmatch '[\s"]') {
        return $Value
    }

    $builder = New-Object System.Text.StringBuilder
    [void]$builder.Append('"')
    $backslashes = 0

    foreach ($character in $Value.ToCharArray()) {
        if ($character -eq [char]92) {
            $backslashes++
            continue
        }

        if ($character -eq [char]34) {
            if ($backslashes -gt 0) {
                [void]$builder.Append(('\' * (2 * $backslashes)))
            }
            [void]$builder.Append('\')
            [void]$builder.Append('"')
            $backslashes = 0
            continue
        }

        if ($backslashes -gt 0) {
            [void]$builder.Append(('\' * $backslashes))
            $backslashes = 0
        }
        [void]$builder.Append($character)
    }

    if ($backslashes -gt 0) {
        [void]$builder.Append(('\' * (2 * $backslashes)))
    }
    [void]$builder.Append('"')
    return $builder.ToString()
}

function Invoke-NativeProcess {
    param(
        [Parameter(Mandatory = $true)]
        [string]$FilePath,

        [Parameter(Mandatory = $true)]
        [string[]]$ArgumentList
    )

    # Start-Process redirects OS stdout/stderr directly to files. This avoids
    # PowerShell 5.1 converting native stderr into terminating NativeCommandError.
    $stdoutPath = [System.IO.Path]::GetTempFileName()
    $stderrPath = [System.IO.Path]::GetTempFileName()
    try {
        $argumentText = (($ArgumentList | ForEach-Object {
            ConvertTo-WindowsArgument -Value ([string]$_)
        }) -join ' ')

        $process = Start-Process -FilePath $FilePath -ArgumentList $argumentText `
            -NoNewWindow -Wait -PassThru `
            -RedirectStandardOutput $stdoutPath -RedirectStandardError $stderrPath

        return [pscustomobject]@{
            ExitCode = $process.ExitCode
            StdOut   = [System.IO.File]::ReadAllText($stdoutPath)
            StdErr   = [System.IO.File]::ReadAllText($stderrPath)
        }
    }
    finally {
        Remove-Item -LiteralPath $stdoutPath, $stderrPath -Force -ErrorAction SilentlyContinue
    }
}

$dockerCommand = Get-Command docker.exe -ErrorAction Stop
$dockerPath = $dockerCommand.Source
if ([string]::IsNullOrWhiteSpace($dockerPath)) {
    $dockerPath = $dockerCommand.Definition
}

function Invoke-Compose {
    param([string[]]$Arguments)

    $composeArguments = @(
        "compose",
        "-p", "hrbench",
        "-f", "docker-compose.yml",
        "-f", "docker-compose.loadtest.yml"
    ) + $Arguments

    $result = Invoke-NativeProcess -FilePath $dockerPath -ArgumentList $composeArguments

    if (-not [string]::IsNullOrWhiteSpace($result.StdErr)) {
        Write-Host $result.StdErr.TrimEnd()
    }

    if ($result.ExitCode -ne 0) {
        $details = @($result.StdOut.Trim(), $result.StdErr.Trim()) -join [Environment]::NewLine
        throw "docker compose failed (exit code $($result.ExitCode)): $($Arguments -join ' ')$([Environment]::NewLine)$details"
    }

    if ([string]::IsNullOrWhiteSpace($result.StdOut)) {
        return
    }

    return ($result.StdOut -split '\r?\n' | Where-Object { $_ -ne '' })
}

# Chỉ benchmark source đã commit; không gắn SHA của HEAD cho code chưa commit.
$gitStatus = @(git status --porcelain --untracked-files=all)
if ($LASTEXITCODE -ne 0) {
    throw "Không đọc được trạng thái Git."
}

# Có thể giữ report Workforce từ lượt trước để chạy tiếp mức VU còn lại.
$unexpectedChanges = @(
    foreach ($entry in $gitStatus) {
        if ($entry.Length -lt 4) {
            $entry
            continue
        }

        $status = $entry.Substring(0, 2)
        $path = $entry.Substring(3).Replace('"', '')
        $isWorkforceReport = $path -match '^docs/testing/evidence/dynamic-authorization/workforce-[^/]+-(raw|summary)\.json$'

        if (-not ($isWorkforceReport -and $status -eq "??")) {
            $entry
        }
    }
)
if ($unexpectedChanges.Count -gt 0) {
    $details = [string]::Join([Environment]::NewLine, $unexpectedChanges)
    throw "Working tree có thay đổi ngoài raw/summary Workforce report. Hãy commit hoặc stash trước khi benchmark: $details"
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
    throw "Report path already exists; refusing to overwrite existing evidence."
}

Write-Host "Git SHA : $gitSha"
Write-Host "Workload: $Vus VU, $Duration, PAGE_SIZE=$PageSize, YEAR=$Year"
Write-Host "Reports : $rawReportName ; $summaryReportName"

# Khởi động SQL/Redis nếu chưa chạy; không xóa volume và không reseed dữ liệu.
Invoke-Compose -Arguments @("up", "-d", "sqlserver", "redis")

# Build lại HR/Leave từ source hiện tại rồi recreate hai API.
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
    throw "HR/Leave chưa ready sau 5 phút. Kiểm tra trạng thái Compose project hrbench."
}

# Không benchmark trên fixture khác mốc v4: 1.000 nhân viên / 5.000 đơn / 25 Manager.
# Nếu Approval benchmark vừa seed 5.000 × 20, seed lại Workforce chuẩn trước.
# Pass SQL via a file; avoid nested PowerShell -> Docker -> Bash -> SQL quoting.
$fixtureSqlPath = ".\\scripts\\load-test\\verify-workforce-fixture.sql"
Invoke-Compose -Arguments @("cp", $fixtureSqlPath, "sqlserver:/tmp/verify-workforce-fixture.sql")

# Run sqlcmd through /bin/sh with SQL kept in a file. Avoid a checked-out .sh
# file whose CRLF line endings can break shell parsing in the Linux SQL container.
$sqlCommand = 'exec /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -C -b -d master -h -1 -W -i /tmp/verify-workforce-fixture.sql'
$fixtureOutput = Invoke-Compose -Arguments @("exec", "-T", "sqlserver", "/bin/sh", "-c", $sqlCommand)
$fixtureText = ($fixtureOutput | Out-String)
if ($fixtureText -notmatch 'WORKFORCE_FIXTURE\|(\d+)\|(\d+)\|(\d+)') {
    throw "Không đọc được số lượng fixture từ HR_DB/Leave_DB: $fixtureText"
}
$fixtureEmployees = [int]$Matches[1]
$fixtureRequests = [int]$Matches[2]
$fixtureManagers = [int]$Matches[3]
if ($fixtureEmployees -ne 1000 -or $fixtureRequests -ne 5000 -or $fixtureManagers -ne 25) {
    throw ("Sai fixture Workforce: employees={0}, requests={1}, managers={2}. Yêu cầu 1000/5000/25 để so sánh với baseline v4. " +
        "Hãy seed lại 1000 × 5 bằng scripts/load-test/seed-scale-data.sql (PendingPercent=25) trước khi benchmark." -f
        $fixtureEmployees, $fixtureRequests, $fixtureManagers)
}
Write-Host "Fixture verified: $fixtureEmployees employees, $fixtureRequests requests, $fixtureManagers managers."

# Workforce chỉ đọc dữ liệu; script không seed hoặc thay đổi trạng thái đơn nghỉ.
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
    "-e", "FIXTURE_NAME=workforce-1000x5-v1",
    "-e", "FIXTURE_EMPLOYEES=$fixtureEmployees",
    "-e", "FIXTURE_REQUESTS=$fixtureRequests",
    "-e", "FIXTURE_MANAGERS=$fixtureManagers",
    "-e", "REPORT_JSON=/reports/$rawReportName",
    "-e", "REPORT_SUMMARY_JSON=/reports/$summaryReportName",
    "k6", "run", "/scripts/workforce.js"
)
# Capture native output through Start-Process to avoid PowerShell 5.1 stderr handling.
$k6Result = Invoke-NativeProcess -FilePath $dockerPath -ArgumentList (@("compose") + $k6Arguments)
if (-not [string]::IsNullOrWhiteSpace($k6Result.StdOut)) {
    Write-Host $k6Result.StdOut.TrimEnd()
}
if (-not [string]::IsNullOrWhiteSpace($k6Result.StdErr)) {
    Write-Host $k6Result.StdErr.TrimEnd()
}
$k6ExitCode = $k6Result.ExitCode

# Kiểm tra provenance trên cả raw export và summary, kể cả khi ngưỡng k6 fail.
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

if ($summaryReport.fixture.name -cne "workforce-1000x5-v1" -or
    [int]$summaryReport.fixture.employees -ne 1000 -or
    [int]$summaryReport.fixture.leave_requests -ne 5000 -or
    [int]$summaryReport.fixture.managers -ne 25 -or
    $rawReport.benchmark_metadata.fixture.name -cne "workforce-1000x5-v1" -or
    [int]$rawReport.benchmark_metadata.fixture.employees -ne 1000 -or
    [int]$rawReport.benchmark_metadata.fixture.leave_requests -ne 5000 -or
    [int]$rawReport.benchmark_metadata.fixture.managers -ne 25) {
    throw "Fixture metadata trong raw/summary report không khớp fixture đã xác minh."
}

$currentSha = (& git rev-parse HEAD 2>$null)
if ($LASTEXITCODE -ne 0 -or ($currentSha | Out-String).Trim() -cne $gitSha) {
    throw "HEAD đã thay đổi trong lúc benchmark; không thể xác nhận provenance."
}

Write-Host ""
Write-Host "Đã xác minh Git SHA trong cả raw và summary report."
Write-Host "Git SHA       : $gitSha"
Write-Host "Fixture       : $($summaryReport.fixture.name) ($($summaryReport.fixture.employees) employees / $($summaryReport.fixture.leave_requests) requests / $($summaryReport.fixture.managers) managers)"
Write-Host "Requests      : $($summaryReport.requests)"
Write-Host "RPS           : $($summaryReport.rps)"
Write-Host "P50 / P95 (ms): $($summaryReport.p50_ms) / $($summaryReport.p95_ms)"
Write-Host "HTTP errors   : $($summaryReport.http_errors)"
Write-Host "Raw report    : $rawReportPath"
Write-Host "Summary report: $summaryReportPath"

if ($k6ExitCode -ne 0) {
    throw "k6 kết thúc với exit code $k6ExitCode. Hai report đã được giữ lại; kiểm tra threshold và HTTP errors trước khi dùng kết quả."
}
