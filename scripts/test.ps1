[CmdletBinding()]
param(
    [string]$HoodwinRoot,
    [string]$Group = 'all',
    [ValidateRange(1, 3600)][int]$TimeoutSeconds = 180,
    [switch]$NoRestore
)
$ErrorActionPreference = 'Stop'
$runnerRoot = Split-Path -Parent $PSScriptRoot
if (!$HoodwinRoot) { $HoodwinRoot = $runnerRoot }
$testProject = Join-Path $runnerRoot 'tests/Hoodwin.Tests/Hoodwin.Tests.csproj'
$headless = @('connection-failures', 'recovery-actions', 'runtime-assets', 'codex', 'hermes', 'openclaw')
$catalog = @(
    'layout', 'hdr', 'clipboard', 'preview', 'preview-placement', 'reconnect', 'connection-failures', 'lifecycle',
    'recovery-actions', 'hdr-native', 'service', 'placement', 'markdown', 'text-render', 'send-shortcut',
    'history-position', 'reopen', 'selection', 'data', 'scroll', 'memory', 'identity',
    'attachment', 'region', 'capture', 'notification', 'notice-placement', 'overlay-palette', 'setup', 'startup', 'preferences', 'gear', 'webview-recovery',
    'webview-transcript', 'webview-host', 'webview-new-chat', 'webview-idle', 'webview-comparison',
    'webview-exchange', 'webview-dom', 'runtime-assets', 'codex', 'hermes', 'openclaw'
)
$requested = @($Group.Split(',') | ForEach-Object { $_.Trim() })
if ($Group -ne 'all' -and @($requested | Where-Object { $_ -notin $catalog }).Count) {
    throw "Unknown group in '$Group'. Available groups: all, $($catalog -join ', ')"
}
$selected = @($catalog | Where-Object { $Group -eq 'all' -or $_ -in $requested })

$HoodwinRoot = (Resolve-Path -LiteralPath $HoodwinRoot).ProviderPath
$started = [DateTime]::UtcNow
$runId = $started.ToString('yyyyMMdd-HHmmssZ') + '-' + [guid]::NewGuid().ToString('N')
$runDir = Join-Path $HoodwinRoot "artifacts/test-runs/$runId"
$bin = Join-Path $HoodwinRoot "build/tests/runs/$runId/bin"
[IO.Directory]::CreateDirectory($runDir) | Out-Null
if (!('HoodwinReportOutput' -as [type])) {
    Add-Type -Path (Join-Path $runnerRoot 'tests/Hoodwin.Tests/Runner/ReportOutput.cs')
}
$writeErrors = @{}
$terminal = $Host.Name -eq 'ConsoleHost' -and ![Console]::IsOutputRedirected
$states = @{ passed = 0; failed = 1; skipped = 2; incomplete = 3; 'timed-out' = 124 }
$rows = @(foreach ($name in $selected) {
    [ordered]@{
        name = $name; requiresDesktop = $name -notin $headless; status = 'incomplete'
        reason = 'Not started'; durationMs = 0; exitCode = $null; pid = $null; results = @()
    }
})
$report = [ordered]@{
    schemaVersion = 1; runId = $runId; startedUtc = $started.ToString('o'); finishedUtc = $null
    status = 'incomplete'; durationMs = 0; error = $null; hoodwin = $null
    runner = [ordered]@{ version = ([xml](Get-Content -Raw $testProject)).Project.PropertyGroup.Version
        scriptSha256 = (Get-FileHash $PSCommandPath).Hash; source = $null; assemblySha256 = $null }
    environment = [ordered]@{ os = [Environment]::OSVersion.VersionString; architecture = $env:PROCESSOR_ARCHITECTURE
        powershell = $PSVersionTable.PSVersion.ToString(); sdk = $null
        sessionId = [Diagnostics.Process]::GetCurrentProcess().SessionId; inputDesktop = $null }
    build = [ordered]@{ status = 'incomplete'; configuration = 'Release'; exitCode = $null; durationMs = 0 }
    timeoutSeconds = $TimeoutSeconds; selectedGroups = $selected; groups = $rows
}
function Write-RunFile([string]$Name, [string]$Content, [switch]$Final) {
    $path = Join-Path $runDir $Name
    $retryLimit = if ($Final) { 4 } else { 2 }
    $retryDelayMs = if ($Final) { 50 } else { 20 }
    $previous = $writeErrors[$Name]
    for ($attempt = 0; ; $attempt++) {
        try {
            [HoodwinReportOutput]::WriteFile($path, $Content)
        }
        catch {
            $cause = $_.Exception.GetBaseException()
            $code = if ($cause -is [ComponentModel.Win32Exception]) { $cause.NativeErrorCode }
                    else { $cause.HResult -band 0xffff }
            $contention = $code -in 5,32,33
            if ($attempt -lt $retryLimit -and $contention) {
                Start-Sleep -Milliseconds ($retryDelayMs * ($attempt + 1))
                continue
            }
            $message = "$path (Windows error ${code}): $($cause.Message)"
            if (!$Final -and $previous -ne $message) {
                Write-Warning "Could not save checkpoint: $message" -WarningAction Continue
            }
            $writeErrors[$Name] = $message
            return
        }
        $writeErrors.Remove($Name)
        return
    }
}
function Write-TerminalLine([string]$Text, [ConsoleColor]$Color, [uri]$Link) {
    $previous = [Console]::ForegroundColor
    try {
        [Console]::ForegroundColor = $Color
        if ($Link) { [HoodwinReportOutput]::WriteLinkControl($Link.AbsoluteUri) }
        Write-Output $Text
    } finally {
        if ($Link) { [HoodwinReportOutput]::WriteLinkControl('') }
        [Console]::ForegroundColor = $previous
    }
}
function Write-GroupResult($Row, [switch]$ForTerminal) {
    $ok = @($Row.results | Where-Object { $_.pass -eq $true }).Count
    $line = "$($Row.name) | $($Row.status) | $ok/$($Row.results.Count) checks passed | $($Row.durationMs) ms"
    if (!$ForTerminal) { $line; return }
    $color = switch ($Row.status) {
        'passed' { 'Green' }
        'failed' { 'Red' }
        default  { 'Yellow' }
    }
    Write-TerminalLine $line $color
}
function Get-ReportSummary([switch]$ForTerminal) {
    "Hoodwin tests $($report.runner.version) | $($report.status) | $($report.durationMs) ms"
    "Hoodwin $($report.hoodwin.revision) | dirty=$($report.hoodwin.dirty) | $HoodwinRoot"
    "Build $($report.build.status) | $($report.build.durationMs) ms"
    foreach ($row in $rows) {
        Write-GroupResult $row -ForTerminal:$ForTerminal
        if ($row.reason) { "  $(($row.reason -split '\r?\n', 2)[0])" }
        foreach ($check in @($row.results | Where-Object { !$_.pass } | Select-Object -First 3)) {
            "  Failed check: $($check.name)"
        }
    }
    if ($report.error) { $report.error }
}
function Save-Report([switch]$Final) {
    $report.durationMs = [long]([DateTime]::UtcNow - $started).TotalMilliseconds
    Write-RunFile 'report.json' (ConvertTo-Json -InputObject $report -Depth 20) -Final:$Final
    Write-RunFile 'summary.txt' ((Get-ReportSummary) -join [Environment]::NewLine) -Final:$Final
}
function Get-SourceState([string]$Root, [switch]$Optional) {
    if (!(Test-Path -LiteralPath (Join-Path $Root '.git'))) {
        if ($Optional) { return [ordered]@{ root = $Root; revision = $null; dirty = $null; changes = @() } }
        throw "HoodwinRoot must be the root of a Git checkout: $Root"
    }
    $revision = & git -C $Root rev-parse --verify HEAD
    if ($LASTEXITCODE -ne 0) { throw "Cannot identify the Git revision in $Root" }
    $changes = @(& git -C $Root status --porcelain=v1 --untracked-files=all)
    if ($LASTEXITCODE -ne 0) { throw "Cannot read the Git working tree in $Root" }
    return [ordered]@{ root = $Root; revision = $revision; dirty = $changes.Count -gt 0; changes = $changes }
}

# ProcessStartInfo on Windows PowerShell takes one command line. These arguments
# are catalog names, switches and paths, none of which can contain a double quote.
function Invoke-OwnedProcess($State, $File, [string[]]$Arguments, $Folder, $Limit, [switch]$Desktop) {
    $info = [Diagnostics.ProcessStartInfo]::new()
    $info.FileName = $File
    $info.Arguments = ($Arguments | ForEach-Object { '"' + $_ + '"' }) -join ' '
    $info.WorkingDirectory = $Folder
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.EnvironmentVariables.Remove('WEBVIEW2_USER_DATA_FOLDER')
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $child = $null
    $job = [HoodwinTestJob]::new()
    $output = [IO.File]::Create((Join-Path $Folder 'stdout.log'))
    $errors = [IO.File]::Create((Join-Path $Folder 'stderr.log'))
    try {
        $child = [Diagnostics.Process]::Start($info)
        $deadline = $timer.ElapsedMilliseconds + $Limit * 1000
        $job.Attach($child)
        $streams = [Threading.Tasks.Task[]]@(
            $child.StandardOutput.BaseStream.CopyToAsync($output)
            $child.StandardError.BaseStream.CopyToAsync($errors)
        )
        $State.pid = $child.Id
        if ($Desktop) { [void][HoodwinTestJob]::AllowSetForegroundWindow($child.Id) }
        Save-Report
        $remainingMs = [int][Math]::Max(0L, $deadline - $timer.ElapsedMilliseconds)
        if (!$child.WaitForExit($remainingMs)) {
            $State.status = 'timed-out'
            throw [TimeoutException]::new("PID $($child.Id) exceeded $Limit seconds")
        }
        $State.exitCode = $child.ExitCode
    } finally {
        try {
            $job.Dispose()
            if ($child) {
                if (!$child.HasExited -and !$child.WaitForExit(2000)) {
                    # Also cover a launch that failed before the job could take ownership.
                    $child.Kill()
                    if (!$child.WaitForExit(3000)) { throw "Could not stop owned PID $($child.Id)" }
                }
                if ($streams) { [void][Threading.Tasks.Task]::WaitAll($streams, 3000) }
            }
        } finally {
            if ($child) { $child.Dispose() }
            $output.Dispose()
            $errors.Dispose()
            $State.durationMs = $timer.ElapsedMilliseconds
        }
    }
}
function Read-Group($Row, $Folder) {
    $path = Join-Path $Folder 'group.json'
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing group.json after PID $($Row.pid) exited with $($Row.exitCode)" }
    $data = Get-Content -Raw -Encoding UTF8 -LiteralPath $path | ConvertFrom-Json
    if ($data.group -cne $Row.name -or $data.status -notin @('passed','failed','incomplete','timed-out') -or
        $null -eq $data.results -or $data.hoodwinAssembly -ne (Join-Path $bin 'Hoodwin.dll')) {
        throw 'Invalid group report or unexpected Hoodwin assembly'
    }
    $Row.results = @($data.results)
    foreach ($check in $Row.results) {
        if (!$check.name -or $check.pass -isnot [bool]) { throw 'Malformed check in group report' }
    }
    if ($Row.exitCode -ne $states[$data.status] -or
        ($data.status -eq 'passed' -and (!$Row.results.Count -or $false -in $Row.results.pass))) {
        throw 'Process exit and recorded checks do not confirm the reported outcome'
    }
    $Row.status = $data.status
    $Row.reason = $data.error
}
function Read-PartialChecks($Row, $Folder) {
    $journal = Join-Path $Folder 'checks.jsonl'
    if (!(Test-Path -LiteralPath $journal)) { return }
    $Row.results = @(foreach ($line in [IO.File]::ReadLines($journal)) {
        try { ConvertFrom-Json -InputObject $line } catch { break }
    })
}

$lease = $null
$ownsLease = $false
Write-Output "Run directory: $runDir"
try {
    Save-Report
    $report.hoodwin = Get-SourceState $HoodwinRoot
    $report.runner.source = Get-SourceState $runnerRoot -Optional
    $report.environment.sdk = (& dotnet --version)
    if ($LASTEXITCODE -ne 0) { throw 'The .NET SDK is unavailable' }
    if (!('HoodwinTestJob' -as [type])) {
        Add-Type -Path (Join-Path $runnerRoot 'tests/Hoodwin.Tests/Runner/WindowsProcess.cs')
    }
    $report.environment.inputDesktop = [Environment]::UserInteractive -and $report.environment.sessionId -ne 0 -and [HoodwinTestJob]::HasInputDesktop()
    $lease = [Threading.Mutex]::new($false, 'Local\Hoodwin.ExternalTests')
    try { $ownsLease = $lease.WaitOne(0) } catch [Threading.AbandonedMutexException] { $ownsLease = $true }
    if (!$ownsLease) { throw 'Another test runner owns this Windows session' }

    $buildArgs = @('build', $testProject, '-c', 'Release', '-o', $bin, "-p:HoodwinRoot=$HoodwinRoot", '--nologo', '--disable-build-servers')
    if ($HoodwinRoot -ne $runnerRoot) { $buildArgs += '-t:Rebuild' }
    if ($NoRestore) { $buildArgs += '--no-restore' }
    Invoke-OwnedProcess $report.build 'dotnet' $buildArgs $runDir 600
    if ($report.build.exitCode -ne 0) {
        $report.build.status = 'failed'
        throw 'Build failed. See stdout.log and stderr.log.'
    }
    $report.build.status = 'passed'
    $report.hoodwin.assemblySha256 = (Get-FileHash (Join-Path $bin 'Hoodwin.dll')).Hash
    $report.runner.assemblySha256 = (Get-FileHash (Join-Path $bin 'Hoodwin.Tests.dll')).Hash
    $groupNumber = 0
    foreach ($row in $rows) {
        $groupNumber++
        if ($row.requiresDesktop -and !$report.environment.inputDesktop) {
            $row.status = 'skipped'; $row.reason = 'An interactive Windows input desktop is unavailable'
            Write-GroupResult $row -ForTerminal:$terminal
            Save-Report
            continue
        }
        $folder = Join-Path $runDir $row.name
        [IO.Directory]::CreateDirectory($folder) | Out-Null
        $progress = "Running $groupNumber/$($rows.Count): $($row.name)"
        if ($terminal) { Write-TerminalLine $progress Blue }
        else { Write-Output $progress }
        $row.reason = 'Started without a terminal report'
        try {
            $workerArgs = @($row.name, $folder)
            if ($row.name -eq 'runtime-assets') { $workerArgs += $HoodwinRoot }
            Invoke-OwnedProcess $row (Join-Path $bin 'Hoodwin.Tests.exe') $workerArgs $folder $TimeoutSeconds -Desktop:$row.requiresDesktop
            Read-Group $row $folder
        } catch {
            $row.reason = $_.Exception.Message
            Read-PartialChecks $row $folder
        }
        Write-GroupResult $row -ForTerminal:$terminal
        Save-Report
    }
    $report.status = 'passed'
    foreach ($status in 'timed-out','incomplete','failed','skipped') {
        if ($status -in @($rows | ForEach-Object { $_.status })) { $report.status = $status; break }
    }
} catch {
    $report.error = $_.Exception.Message
    $report.status = 'incomplete'
    if ($report.build.status -in 'failed','timed-out') { $report.status = $report.build.status }
} finally {
    if ($ownsLease) { $lease.ReleaseMutex() }
    if ($lease) { $lease.Dispose() }
    $report.finishedUtc = [DateTime]::UtcNow.ToString('o')
    Save-Report -Final
    $htmlPath = $null
    if (!$writeErrors.ContainsKey('report.json')) {
        try {
            $htmlPath = & (Join-Path $PSScriptRoot 'export-test-report.ps1') -RunDirectory $runDir
        } catch {
            Write-Warning "Could not export report.html. The test outcome is in report.json. $($_.Exception.Message)" -WarningAction Continue
        }
    }
}
Write-Output 'Final summary'
Get-ReportSummary -ForTerminal:$terminal
foreach ($message in $writeErrors.Values) {
    Write-Warning "Could not save final report: $message" -WarningAction Continue
}
if ($htmlPath) {
    $line = "HTML report: $htmlPath"
    if ($terminal) {
        # A literal '%20' in a Windows folder name must survive URI decoding.
        $uriPath = $htmlPath.Replace('\','/').Replace('%','%25').Replace('#','%23')
        $prefix = if ($uriPath.StartsWith('//')) { 'file:' } else { 'file:///' }
        Write-TerminalLine $line Cyan ([uri]($prefix + $uriPath))
    }
    else { Write-Output $line }
}
$exitCode = $states[$report.status]
if ($exitCode -eq 0 -and $writeErrors.Count) { $exitCode = $states.incomplete }
exit $exitCode
