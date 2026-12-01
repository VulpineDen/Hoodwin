# Focused Windows runner regression. All locks and synthetic files belong to
# newly allocated runs. Invoke from PowerShell after restoring the test project.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).ProviderPath
$runner = Join-Path $root 'scripts/test.ps1'
$evidence = Join-Path $root ("artifacts/evidence/runner-reporting-" + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($evidence)
Write-Output "Evidence: $evidence"

function Assert-True([bool]$Condition, [string]$Message) {
    if (!$Condition) { throw $Message }
}
function Wait-Until([scriptblock]$Condition) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while (!(& $Condition)) {
        if ($process.HasExited -or $timer.Elapsed.TotalSeconds -gt 90) {
            throw "Runner stopped or timed out waiting for $Condition"
        }
        Start-Sleep -Milliseconds 10
    }
}
function Read-Line {
    $read = $process.StandardOutput.ReadLineAsync()
    if (!$read.Wait(90000) -or $null -eq $read.Result) { throw 'Expected more runner output' }
    $console.Add($read.Result)
    $read.Result
}
function Invoke-Case($Name, $File, $Phase, [switch]$Persist, [switch]$FailCheck, [switch]$ShareDelete) {
    $group = if ($Phase -eq 'worker' -and !$FailCheck) { 'connection-failures' } else { 'runtime-assets' }
    $info = [Diagnostics.ProcessStartInfo]::new('powershell.exe',
        "-NoProfile -ExecutionPolicy Bypass -File `"$runner`" -Group $group -NoRestore -WarningAction Stop")
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $process = [Diagnostics.Process]::Start($info)
    $errors = $process.StandardError.ReadToEndAsync()
    $console = [Collections.Generic.List[string]]::new()
    $handle = $null
    try {
        do { $line = Read-Line } until ($line.StartsWith('Run directory: '))
        $directory = $line.Substring('Run directory: '.Length)
        $path = Join-Path $directory $File
        $json = Join-Path $directory 'report.json'
        $summary = Join-Path $directory 'summary.txt'
        if ($File -eq 'report.html') {
            [IO.File]::WriteAllText($path, '<!doctype html><title>Previous export</title>')
        }
        if ($Phase -eq 'worker') {
            # The build-PID checkpoint is complete once the text file has the revision.
            Wait-Until {
                if (![IO.File]::Exists($summary)) { return $false }
                $stream = [IO.File]::Open($summary, 'Open', 'Read', [IO.FileShare]'ReadWrite, Delete')
                $reader = [IO.StreamReader]::new($stream)
                try { $reader.ReadToEnd() -match 'GameFox [0-9a-f]{40}' }
                finally { $reader.Dispose() }
            }
        }
        Wait-Until { [IO.File]::Exists($path) }
        $sharing = if ($ShareDelete) { [IO.FileShare]'ReadWrite, Delete' } else { [IO.FileShare]::Read }
        $handle = [IO.File]::Open($path, 'Open', 'Read', $sharing)
        $before = (Get-FileHash -LiteralPath $path).Hash
        if ($FailCheck) {
            # The real runtime-assets worker rejects loose JS in its own run bundle.
            $runId = Split-Path $directory -Leaf
            $bin = Join-Path $root "build/tests/runs/$runId/bin"
            [void][IO.Directory]::CreateDirectory($bin)
            [IO.File]::WriteAllText((Join-Path $bin 'reporting-fixture.js'), '')
        }
        if (!$Persist) {
            if ($Phase -eq 'worker') {
                do { $line = Read-Line } until ($line -eq "Running 1/1: $group")
            }
            $diagnostic = ''
            $expected = "Could not save checkpoint: $path (Windows error" -replace '\s', ''
            do { $diagnostic += (Read-Line) -replace '\s', '' } until ($diagnostic.Contains($expected))
            if ($Phase -eq 'build') {
                Assert-True (!([IO.Directory]::Exists((Join-Path $directory $group)))) 'Expected contention during build'
            }
            $handle.Dispose()
            $handle = $null
        }
        $rest = $process.StandardOutput.ReadToEndAsync()
        if (!$process.WaitForExit(90000)) { throw "Runner stalled in $Name" }
        $output = ($console -join [Environment]::NewLine) + [Environment]::NewLine + $rest.Result
        [IO.File]::WriteAllText((Join-Path $evidence "$Name.stdout.txt"), $output)
        [IO.File]::WriteAllText((Join-Path $evidence "$Name.stderr.txt"), $errors.Result)
        $code = $process.ExitCode
        if ($Persist) {
            Assert-True ($before -eq (Get-FileHash -InputStream $handle).Hash) "Open snapshot of $File was modified"
            if (!$ShareDelete) {
                Assert-True ($before -eq (Get-FileHash -LiteralPath $path).Hash) "Previous $File was replaced"
            }
            $handle.Dispose()
            $handle = $null
        }
        $groupReport = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $directory "$group/group.json") | ConvertFrom-Json
        $journal = @(Get-Content -Encoding UTF8 -LiteralPath (Join-Path $directory "$group/checks.jsonl") | ForEach-Object { ConvertFrom-Json $_ })
        $checks = $groupReport.results.Count
        $passed = @($journal | Where-Object pass -eq $true).Count
        $status = if ($FailCheck) { 'failed' } else { 'passed' }
        Assert-True ($checks -gt 0 -and $journal.Count -eq $checks -and $groupReport.status -eq $status) 'Wrong worker outcome'
        $expectedFailures = [int]$FailCheck.IsPresent
        Assert-True ($checks - $passed -eq $expectedFailures) 'Wrong failed check count'
        $requiredFailure = $Persist -and !$ShareDelete -and $File -ne 'report.html'
        $expectedExit = if ($FailCheck) { 1 } elseif ($requiredFailure) { 3 } else { 0 }
        Assert-True ($code -eq $expectedExit) "Unexpected exit $code in $Name"
        $finalJson = !($requiredFailure -and $File -eq 'report.json')
        $record = Get-Content -Raw -Encoding UTF8 -LiteralPath $json | ConvertFrom-Json
        Assert-True ([bool]$record.finishedUtc -eq $finalJson) 'Wrong aggregate checkpoint'
        if ($finalJson) {
            Assert-True ($record.status -eq $status -and $record.build.status -eq 'passed' -and
                $record.groups[0].results.Count -eq $checks -and $record.groups[0].exitCode -eq $expectedFailures) 'Wrong JSON result'
        }
        $row = "$group | $status | $passed/$checks checks passed"
        $plain = [IO.File]::ReadAllText($summary)
        if (!($requiredFailure -and $File -eq 'summary.txt')) {
            Assert-True ($plain.Contains($row)) 'Wrong saved text result'
        }
        $lines = @($output.TrimEnd() -split '\r?\n')
        $heading = [Array]::IndexOf($lines, 'Final summary')
        $progress = [Array]::IndexOf($lines, "Running 1/1: $group")
        Assert-True ($progress -ge 0 -and $heading -gt $progress -and @($lines -eq 'Final summary').Count -eq 1 -and
            @($lines[$progress..($heading-1)] -like "$row*").Count -eq 1 -and
            ($lines[$heading..($lines.Count-1)] -like "$row*").Count -eq 1) 'Wrong console summary or order'
        if ($ShareDelete) {
            Assert-True (!$output.Contains('Could not save') -and !$output.Contains('WARNING:')) 'A compatible reader blocked publication'
        }
        Assert-True (!$output.Contains([char]27) -and !$plain.Contains([char]27)) 'Escape code in redirected or saved output'
        if ($FailCheck) {
            $failedCheck = ($journal | Where-Object pass -eq $false).name
            Assert-True ($output.Contains("Failed check: $failedCheck")) 'Missing failing assertion in the summary'
        }
        if ($requiredFailure) {
            $diagnostic = $output.Substring($output.IndexOf('Could not save final report:')) -replace '\s', ''
            Assert-True ($diagnostic.Contains(($path -replace '\s', '')) -and $diagnostic -match 'Windowserror(5|32|33)\)') 'Missing path or native lock code'
        }
        if ($File -eq 'report.html') {
            Assert-True ($output.Contains('Could not export report.html')) 'Missing optional HTML warning'
        }
        $html = Join-Path $directory 'report.html'
        if ($finalJson -and $File -ne 'report.html') {
            Assert-True ([IO.File]::Exists($html) -and $lines[-1] -eq "HTML report: $html") 'Missing final HTML line'
        } else {
            Assert-True (!($lines -like 'HTML report:*')) 'Misleading HTML success line'
            if (!$finalJson) { Assert-True (![IO.File]::Exists($html)) 'Exported stale JSON' }
        }
        "$Name | exit $code | $row | $directory"
    } finally {
        if ($handle) { $handle.Dispose() }
        if (!$process.HasExited -and !$process.WaitForExit(10000)) { $process.Kill() }
        $process.Dispose()
    }
}

$cases = @(
    Invoke-Case 'reader-allows-replacement' 'summary.txt' 'build' -Persist -ShareDelete
    Invoke-Case 'temporary-build' 'report.json' 'build'
    Invoke-Case 'temporary-worker' 'summary.txt' 'worker'
    Invoke-Case 'temporary-worker-failed-check' 'summary.txt' 'worker' -FailCheck
    Invoke-Case 'persistent-json' 'report.json' 'build' -Persist
    Invoke-Case 'persistent-summary' 'summary.txt' 'build' -Persist
    Invoke-Case 'persistent-summary-failed-check' 'summary.txt' 'build' -Persist -FailCheck
    Invoke-Case 'optional-html' 'report.html' 'build' -Persist
)
$cases | Set-Content -LiteralPath (Join-Path $evidence 'cases.txt') -Encoding UTF8
$cases
