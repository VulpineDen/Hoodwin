param([Parameter(Mandatory)][string]$BuildDirectory, [Parameter(Mandatory)][string]$ProbeBundle,
    [Parameter(Mandatory)][version]$OldVersion, [Parameter(Mandatory)][version]$NewVersion, [string]$LegacyRuntime)
$ErrorActionPreference = 'Stop'
$build = (Resolve-Path -LiteralPath $BuildDirectory).Path
$runner = (Resolve-Path -LiteralPath $ProbeBundle).Path
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
$evidence = [IO.Directory]::CreateDirectory((Join-Path $repo ('artifacts/evidence/installer-exit-' + [guid]::NewGuid().ToString('N')))).FullName
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$sessionName = 'Local\Hoodwin.' + $sid
$flags = [Reflection.BindingFlags]'Public,NonPublic,Instance,Static'
$checks = New-Object 'System.Collections.Generic.List[string]'
Write-Output "Maintenance exit evidence: $evidence"

function Check($condition, [string]$description) {
    if (!$condition) { throw $description }
    $checks.Add($description)
}

function Prepare-Runtime($type, $files, $payload, [switch]$ConfirmLegacyFixture) {
    $method = $type.GetMethod('Prepare',$flags)
    if ($method.GetParameters().Length -eq 1) {
        $null = $method.Invoke($files,[object[]]@($payload))
        return
    }
    $resolve = $null
    if ($ConfirmLegacyFixture) {
        # This optional legacy runtime was copied into the synthetic installation by the probe.
        $callback = $method.GetParameters()[1].ParameterType
        $replace = [Enum]::Parse($callback.GenericTypeArguments[1],'Replace')
        $decision = { param($path) $replace }.GetNewClosure()
        $resolve = $decision -as $callback
    }
    $null = $method.Invoke($files,[object[]]@($payload,$resolve))
}

function Exercise($mode, $runtime, $operation) {
    $case = [IO.Directory]::CreateDirectory((Join-Path $evidence "$operation-$mode")).FullName
    $root = Join-Path $case 'Installed Hoodwin'
    $player = [IO.Directory]::CreateDirectory((Join-Path $case 'synthetic-player')).FullName
    $profile = Join-Path $player 'Hoodwin'
    $runtimeWorker = Join-Path (Split-Path -Parent $runtime) 'InstallWorker.exe'
    if ($mode -eq 'legacy') {
        Copy-Item -LiteralPath $runtime -Destination $root -Recurse
        [IO.File]::WriteAllText((Join-Path $root '.hoodwin-owner'), "Hoodwin.ClassicInstallerTest`n" + $sid)
    } else {
        # Use the packaged installer's ownership record for the runtime whose exit is being tested.
        $installer = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($runtimeWorker))
        $installedType = $installer.GetType('Hoodwin.Setup.ProgramFiles',$true)
        $installedFiles = $installedType.GetConstructor($flags,$null,[type[]]@([string],[string]),$null).Invoke([object[]]@([string]$root,[string]$sid))
        $payload = $installer.GetManifestResourceStream('payload')
        try { Prepare-Runtime $installedType $installedFiles $payload }
        finally { $payload.Dispose() }
        $null = $installedType.GetMethod('Commit',$flags).Invoke($installedFiles,@())
    }
    Get-ChildItem -LiteralPath $runner -Filter 'Hoodwin.Tests.*' -File | Copy-Item -Destination $root
    # The test apphost runs the real HoodwinApplication from this package with an isolated profile.
    $exe = Join-Path $root 'Hoodwin.exe'
    Copy-Item -LiteralPath (Join-Path $root 'Hoodwin.Tests.exe') -Destination $exe -Force
    $workerName = if ($operation -eq 'update') { 'InstallWorker.exe' } else { 'RemoveWorker.exe' }
    $worker = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Join-Path $build "$NewVersion/$workerName")))
    $prepare = $worker.GetType('Hoodwin.Setup.RunningApplication',$true).GetMethod('Prepare',$flags)
    $mutexName = 'Local\Hoodwin.Test.' + [guid]::NewGuid().ToString('N')
    $start = [Diagnostics.ProcessStartInfo]::new($exe, ('probe --maintenance-exit "' + $player + '" ' + $mode + ' ' + $mutexName))
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.WindowStyle = 'Hidden'
    $start.RedirectStandardError = $true
    $child = [Diagnostics.Process]::Start($start)
    $errors = $child.StandardError.ReadToEndAsync()
    try {
        $ready = Join-Path $player 'ready'
        $timer = [Diagnostics.Stopwatch]::StartNew()
        while (!(Test-Path -LiteralPath $ready) -and !$child.HasExited -and $timer.Elapsed.TotalSeconds -lt 30) { Start-Sleep -Milliseconds 100 }
        $state = if ($mode -eq 'visible') { 'visible' } else { 'tray' }
        Check ((Get-Content -Raw -LiteralPath $ready) -ceq $state) "$operation $mode starts the packaged application in the expected state"
        $gate = [Threading.Mutex]::OpenExisting($mutexName)
        try {
            # The fixture has its own single-instance mutex. Its real tray window uses the normal SID and EXE path.
            $parameters = [object[]]@([string]$root,[string]$profile,[string]$sid,[string]$sessionName,[Threading.Mutex]$gate)
            if ($mode -in 'unresponsive','legacy') {
                $code = 0
                try { $null = $prepare.Invoke($null,$parameters) }
                catch {
                    $failure = $_.Exception.GetBaseException()
                    if ($failure.GetType().Name -ne 'SetupFailure') { throw }
                    $code = $failure.GetType().GetField('Code',$flags).GetValue($failure)
                }
                Check ($code -eq 30 -and !$child.HasExited -and (Test-Path -LiteralPath $exe)) "$mode returns the manual exit prompt with the live process and files intact"
                [IO.File]::WriteAllText((Join-Path $player 'manual-exit'),'exit')
                if ($mode -eq 'unresponsive') {
                    $resume = [Threading.EventWaitHandle]::OpenExisting($mutexName + '.Resume')
                    try { $null = $resume.Set() } finally { $resume.Dispose() }
                }
                Check ($child.WaitForExit(15000)) "$mode exits after the fixture is released"
            }
            $null = $prepare.Invoke($null,$parameters)
            $ended = $child.WaitForExit(15000)
            Check ($ended -and $child.ExitCode -eq 0 -and (Test-Path (Join-Path $player 'exited'))) "$operation $mode proceeds only after orderly application exit (exit $($child.ExitCode))"
            $lease = [IO.File]::Open((Join-Path $profile 'profile.lock'),'Open','ReadWrite','None')
            $lease.Dispose()
            $type = $worker.GetType('Hoodwin.Setup.ProgramFiles',$true)
            $files = $type.GetConstructor($flags,$null,[type[]]@([string],[string]),$null).Invoke([object[]]@([string]$root,[string]$sid))
            if ($operation -eq 'update') {
                $payload = $worker.GetManifestResourceStream('payload')
                try { Prepare-Runtime $type $files $payload -ConfirmLegacyFixture:($mode -eq 'legacy') } finally { $payload.Dispose() }
            } else { $null = $type.GetMethod('PrepareRemoval',$flags).Invoke($files,@()) }
            $null = $type.GetMethod('Commit',$flags).Invoke($files,@())
            $complete = if ($operation -eq 'update') { (Get-Item $exe).VersionInfo.FileVersion -eq "$NewVersion.0" } else { !(Test-Path -LiteralPath $exe) }
            Check ($complete -and (Test-Path (Join-Path $profile 'settings.json'))) "$operation $mode finishes with the expected runtime and retained profile"
        } finally { $gate.Dispose() }
    } finally {
        if (!$child.HasExited) { $child.Kill(); $child.WaitForExit() }
        [IO.File]::WriteAllText((Join-Path $case 'stderr.txt'),$errors.Result)
        $child.Dispose()
    }
}

Exercise 'tray' (Join-Path $build "$OldVersion/publish") 'update'
Exercise 'tray' (Join-Path $build "$NewVersion/publish") 'remove'
Exercise 'visible' (Join-Path $build "$OldVersion/publish") 'update'
Exercise 'unresponsive' (Join-Path $build "$NewVersion/publish") 'remove'
if ($LegacyRuntime) { Exercise 'legacy' (Resolve-Path -LiteralPath $LegacyRuntime).Path 'update' }
[ordered]@{completed=$checks.Count;passed=$checks.ToArray();scope='Packaged tray and application exit, isolated profile and mutex, real maintenance workers.'} |
    ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $evidence 'checks.json')
Write-Output "Passed $($checks.Count) maintenance exit checks."
