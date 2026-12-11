#requires -Version 7.0
param([string]$KnownLegacyUninstaller, [string]$KnownLegacyInstallWorker)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../../..')).Path
$packaging = Join-Path $repo 'packaging/windows'
$evidence = [IO.Directory]::CreateDirectory((Join-Path $repo ('artifacts/evidence/installer-ownership-' + [guid]::NewGuid().ToString('N')))).FullName
$sdk = (& dotnet --version).Trim()
$compiler = Join-Path $env:ProgramFiles "dotnet/sdk/$sdk/Roslyn/bincore/csc.dll"
$framework = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies/Microsoft/Framework/.NETFramework/v4.8'
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$checks = [Collections.Generic.List[string]]::new()
Write-Output "Installer ownership evidence: $evidence"

function Check([bool]$condition, [string]$description) {
    if (!$condition) { throw "Failed: $description" }
    $checks.Add($description)
}

# Each executable has the production file worker and a genuinely different embedded inventory.
function Build-Worker([string]$version, [string[]]$extraFiles) {
    $build = [IO.Directory]::CreateDirectory((Join-Path $evidence "workers/$version")).FullName
    $names = @('Hoodwin.exe', 'Uninstall.exe', 'common.dll') + $extraFiles
    $inventory = Join-Path $build 'inventory.txt'
    [IO.File]::WriteAllLines($inventory, $names)
    $payload = Join-Path $build 'payload.zip'
    $archive = [IO.Compression.ZipFile]::Open($payload, 'Create')
    try {
        foreach ($name in $names) {
            $entry = $archive.CreateEntry($name.Replace('\', '/'))
            $output = $entry.Open()
            try { $output.Write([Text.Encoding]::UTF8.GetBytes("$version $name")) } finally { $output.Dispose() }
        }
    } finally { $archive.Dispose() }
    $worker = Join-Path $build 'FixtureWorker.exe'
    $arguments = @($compiler, '/nologo', '/nostdlib+', '/target:exe', '/platform:x64', "/out:$worker",
        "/resource:$inventory,inventory", "/resource:$payload,payload")
    foreach ($name in 'mscorlib','System','System.Core','Microsoft.CSharp','System.IO.Compression','System.Drawing','System.Windows.Forms','System.Web.Extensions') {
        $arguments += "/reference:$(Join-Path $framework "$name.dll")"
    }
    $arguments += (Get-ChildItem -LiteralPath $packaging -Filter '*.cs' | Where-Object Name -ne 'DesktopRuntimeCheck.cs').FullName
    $arguments += Join-Path $repo 'src/Hoodwin/Application/ProfileTransition.cs'
    & dotnet @arguments | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Could not compile worker $version." }
    return $worker
}

function Write-FixtureFile([string]$root, [string]$name, [string]$value) {
    $path = Join-Path $root $name
    $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
    [IO.File]::WriteAllText($path, $value)
}

function Snapshot([string]$root) {
    $entries = foreach ($entry in Get-ChildItem -LiteralPath $root -Force -Recurse | Sort-Object FullName) {
        $relative = [IO.Path]::GetRelativePath($root, $entry.FullName)
        if ($entry.PSIsContainer) { "$relative/" }
        else { "$relative $((Get-FileHash -LiteralPath $entry.FullName).Hash)" }
    }
    return $entries -join "`n"
}

function Maintain([string]$worker, [string]$root, [string]$operation, [string[]]$decisions = @(), [string]$finish = 'commit') {
    $pipeName = 'Hoodwin.Setup.' + [guid]::NewGuid().ToString('N')
    $server = [IO.Pipes.NamedPipeServerStream]::new($pipeName, 'InOut', 1, 'Byte', 'Asynchronous')
    $prompts = [Collections.Generic.List[string]]::new()
    $child = $null
    try {
        $connect = $server.WaitForConnectionAsync()
        $child = Start-Process -FilePath $worker -ArgumentList @('files', $pipeName, $sid) -WindowStyle Hidden -PassThru
        if (!$connect.Wait(15000)) { throw "Worker $operation did not connect." }
        $reader = [IO.BinaryReader]::new($server, [Text.Encoding]::UTF8, $true)
        $writer = [IO.BinaryWriter]::new($server, [Text.Encoding]::UTF8, $true)
        $writer.Write($root)
        $writer.Write($operation)
        $writer.Flush()
        $reply = $reader.ReadString()
        while ($reply -ceq 'file-conflict') {
            $path = $reader.ReadString()
            if ($prompts.Count -ge $decisions.Count) { throw "Unexpected conflict prompt for $path during $operation." }
            $writer.Write($decisions[$prompts.Count])
            $writer.Flush()
            $prompts.Add([IO.Path]::GetFileName($path))
            $reply = $reader.ReadString()
        }
        if ($reply -ceq 'ready') {
            if ($finish -eq 'interrupt') {
                # Only this freshly spawned synthetic worker is interrupted, while waiting for commit.
                $child.Kill()
            } else {
                $writer.Write($finish)
                $writer.Flush()
                $reply = $reader.ReadString()
            }
        }
        $busyFile = if ($reply -ceq 'file-in-use') { $reader.ReadString() }
        if ($reply -ceq 'setup-rejected') { $reason = $reader.ReadString(); $argument = $reader.ReadString() }
        if (!$child.WaitForExit(15000)) { throw "Worker $operation did not exit." }
        return [pscustomobject]@{ Reply = $reply; Code = $child.ExitCode; Prompts = $prompts.ToArray(); BusyFile = $busyFile; Reason = $reason; Argument = $argument }
    } finally {
        $server.Dispose()
        if ($child) {
            if (!$child.HasExited) { $child.Kill(); $child.WaitForExit() }
            $child.Dispose()
        }
    }
}

function Completed($result) { return $result.Code -eq 0 -and $result.Reply -ceq 'done' }
function Same-Prompts($result, [string[]]$expected) {
    return (@($result.Prompts | Sort-Object) -join '|') -ceq (@($expected | Sort-Object) -join '|')
}

try {
    $first = Build-Worker 'v1' @('retired\old-only.dll')
    $second = Build-Worker 'v2' @('media\one.dat', 'media\two.dat', 'previously-empty\new-child\added.bin')
    $third = Build-Worker 'v3' @('media\one.dat', 'third\alpha.dat', 'third\beta.dat')
    $fourth = Build-Worker 'v4' @('media\one.dat', 'later\new.dat')
    $root = Join-Path $evidence 'installation with spaces'
    Write-FixtureFile $root 'player.txt' 'unrelated sentinel'
    Check (Completed (Maintain $first $root install)) 'First installation commits its inventory'
    Write-FixtureFile $root 'common.dll' 'locally modified owned bytes'
    Write-FixtureFile $root 'media\one.dat' 'foreign one'
    Write-FixtureFile $root 'media\two.dat' 'foreign two'
    (Get-Item -LiteralPath (Join-Path $root 'media\one.dat')).IsReadOnly = $true
    $null = [IO.Directory]::CreateDirectory((Join-Path $root 'previously-empty'))
    $original = Snapshot $root

    $result = Maintain $second $root install
    Check ($result.Code -ne 0 -and (Snapshot $root) -ceq $original) 'Silent upgrade refuses unowned files and leaves every original byte and directory intact'
    $result = Maintain $second $root install-interactive @('replace', 'cancel')
    Check ($result.Code -eq 31 -and $result.Reply -ceq 'conflict-cancelled' -and (Same-Prompts $result @('one.dat','two.dat'))) 'Replace once still asks about the second collision and Cancel reports cancellation'
    Check ((Snapshot $root) -ceq $original) 'Cancelling the second collision preserves both foreign files, prior runtime and ownership record'

    $lock = [IO.File]::Open((Join-Path $root 'common.dll'), 'Open', 'Read', 'Read')
    try { $result = Maintain $second $root install-interactive @('replace-all') } finally { $lock.Dispose() }
    Check ($result.Code -eq 29 -and $result.BusyFile -ceq 'common.dll' -and (Snapshot $root) -ceq $original) 'A locked owned file rolls back the partial retirement without changing foreign files or policy'

    $result = Maintain $second $root install-interactive @('replace-all') interrupt
    Check ($result.Reply -ceq 'ready' -and $result.Prompts.Count -eq 1 -and !(Test-Path -LiteralPath (Join-Path $root 'retired\old-only.dll'))) 'Prepared upgrade retires the obsolete file before a simulated interruption'
    $cleanupFixture = Join-Path $evidence 'partial scratch marker'
    Write-FixtureFile $cleanupFixture 'player.txt' 'unrelated sentinel'
    $beforeScratch = Snapshot $cleanupFixture
    Write-FixtureFile $cleanupFixture '.hoodwin-stage\.hoodwin-scratch-owner' ''
    Copy-Item -LiteralPath (Join-Path $root '.hoodwin-transaction') -Destination (Join-Path $cleanupFixture '.hoodwin-cleanup')
    Check ((Maintain $third $cleanupFixture uninstall).Code -ne 0 -and (Snapshot $cleanupFixture) -ceq $beforeScratch) 'Recovery clears the recorded scratch folder if the marker write stopped before its first byte'
    Write-FixtureFile $cleanupFixture '.hoodwin-stage\.hoodwin-scratch-owner' ''
    Write-FixtureFile $cleanupFixture '.hoodwin-stage\player.txt' 'unclaimed scratch file'
    Copy-Item -LiteralPath (Join-Path $root '.hoodwin-transaction') -Destination (Join-Path $cleanupFixture '.hoodwin-cleanup')
    $ambiguousScratch = Snapshot $cleanupFixture
    Check ((Maintain $third $cleanupFixture uninstall).Code -ne 0 -and (Snapshot $cleanupFixture) -ceq $ambiguousScratch) 'An incomplete marker with other files in its directory cannot authorize scratch deletion'
    $result = Maintain $third $root uninstall @() rollback
    Check ((Completed $result) -and (Snapshot $root) -ceq $original) 'A different worker recovers the interrupted replacement, including foreign bytes and prior ownership'
    Check ((Get-Item -LiteralPath (Join-Path $root 'media\one.dat')).IsReadOnly -and
        (Test-Path -LiteralPath (Join-Path $root 'previously-empty') -PathType Container) -and
        !(Test-Path -LiteralPath (Join-Path $root 'previously-empty\new-child'))) 'Rollback keeps the foreign read-only attribute and pre-existing empty directory while removing a newly created child'
    Check ((Maintain $second $root install).Code -ne 0 -and (Snapshot $root) -ceq $original) 'The interrupted Replace all decision was rolled back'

    $result = Maintain $second $root install-interactive @('replace', 'replace')
    Check ((Completed $result) -and (Same-Prompts $result @('one.dat','two.dat'))) 'Retry accepts two individual replacements and leaves changed owned files outside the prompt list'
    Check (([IO.File]::ReadAllText((Join-Path $root 'common.dll'))) -ceq 'v2 common.dll' -and
        ([IO.File]::ReadAllText((Join-Path $root 'media\one.dat'))) -ceq 'v2 media\one.dat' -and
        !(Test-Path -LiteralPath (Join-Path $root 'retired'))) 'Commit installs new bytes and removes obsolete files and empty owned directories'
    Write-FixtureFile $root 'third\alpha.dat' 'foreign alpha'
    Write-FixtureFile $root 'third\beta.dat' 'foreign beta'
    $readOnlyFile = Join-Path $root 'third\beta.dat'
    $otherLink = Join-Path $evidence 'readonly-witness.dat'
    $null = New-Item -ItemType HardLink -Path $otherLink -Target $readOnlyFile
    (Get-Item -LiteralPath $readOnlyFile).IsReadOnly = $true
    $beforeThird = Snapshot $root
    $result = Maintain $third $root install
    Check ($result.Code -ne 0 -and (Snapshot $root) -ceq $beforeThird) 'Individual replacements do not create a lasting policy for future conflicts'
    $result = Maintain $third $root install-interactive @('replace-all')
    Check ((Completed $result) -and $result.Prompts.Count -eq 1 -and $result.Prompts[0] -in 'alpha.dat','beta.dat') 'Replace all suppresses the other prompt in the same upgrade'
    Check ([IO.File]::ReadAllText($readOnlyFile) -ceq 'v3 third\beta.dat' -and [IO.File]::ReadAllText($otherLink) -ceq 'foreign beta' -and
        (Get-Item -LiteralPath $otherLink).IsReadOnly) 'Replace all publishes over the read-only filename without modifying the content or attribute on its other hard link'
    [IO.File]::Delete((Join-Path $root 'common.dll'))
    Check ((Completed (Maintain $third $root install-interactive)) -and [IO.File]::ReadAllText((Join-Path $root 'common.dll')) -ceq 'v3 common.dll') 'Repair succeeds without a prompt and restores a missing owned file'
    Write-FixtureFile $root 'later\new.dat' 'foreign later'
    Check ((Completed (Maintain $fourth $root install-interactive)) -and [IO.File]::ReadAllText((Join-Path $root 'later\new.dat')) -ceq 'v4 later\new.dat') 'A later interactive release replaces a new foreign collision without calling the prompt'
    Write-FixtureFile $root 'third\alpha.dat' 'foreign after fourth release'
    Check ((Completed (Maintain $third $root install)) -and [IO.File]::ReadAllText((Join-Path $root 'third\alpha.dat')) -ceq 'v3 third\alpha.dat') 'Silent maintenance honors the committed preference for a newly reintroduced path'

    $other = Join-Path $evidence 'separate installation'
    Check (Completed (Maintain $first $other install)) 'A separate installation is initialized for the same Windows account'
    Write-FixtureFile $other 'media\one.dat' 'belongs to other installation'
    $beforeOther = Snapshot $other
    $result = Maintain $second $other install-interactive @('cancel')
    Check ($result.Code -eq 31 -and (Same-Prompts $result @('one.dat')) -and (Snapshot $other) -ceq $beforeOther) 'The saved replacement preference is scoped to its installation'
    Check ((Completed (Maintain $first $root uninstall)) -and
        @(Get-ChildItem -LiteralPath $root -Force).Count -eq 1 -and [IO.File]::ReadAllText((Join-Path $root 'player.txt')) -ceq 'unrelated sentinel') 'Uninstaller with a different embedded list removes installed files and preserves the unrelated sentinel'

    $fresh = Join-Path $evidence 'unmarked destination'
    Write-FixtureFile $fresh 'Hoodwin.exe' 'foreign executable'
    $beforeFresh = Snapshot $fresh
    $result = Maintain $first $fresh install-interactive
    Check ($result.Code -eq 26 -and $result.Reason -ceq 'OccupiedFile' -and $result.Argument -ceq (Join-Path $fresh 'Hoodwin.exe') -and
        (Snapshot $fresh) -ceq $beforeFresh) 'An unmarked folder always refuses an occupied runtime path'

    $legacy = Join-Path $evidence 'unknown legacy runtime'
    $legacyMarker = "Hoodwin.ClassicInstallerTest`n$sid"
    Write-FixtureFile $legacy '.hoodwin-owner' $legacyMarker
    Write-FixtureFile $legacy 'Uninstall.exe' 'unknown old fingerprint'
    Write-FixtureFile $legacy 'Hoodwin.exe' 'previous executable'
    Write-FixtureFile $legacy 'abandoned.dat' 'unknown ownership'
    $priorLegacy = Snapshot $legacy
    Check ((Maintain $second $legacy uninstall).Code -ne 0 -and (Snapshot $legacy) -ceq $priorLegacy) 'Standalone uninstall leaves an unknown legacy installation untouched'
    Check ((Maintain $second $legacy install).Code -ne 0 -and (Snapshot $legacy) -ceq $priorLegacy) 'Silent upgrade cannot claim ambiguous legacy files'
    Write-FixtureFile $legacy '.hoodwin-transaction' ($legacyMarker + "`nreplace")
    $pendingLegacy = Snapshot $legacy
    Check ((Maintain $second $legacy install-interactive).Code -ne 0 -and (Snapshot $legacy) -ceq $pendingLegacy) 'An unknown interrupted legacy transaction retains its record and files for its original worker'
    [IO.File]::Delete((Join-Path $legacy '.hoodwin-transaction'))
    $result = Maintain $second $legacy install-interactive @('replace','replace')
    Check ((Completed $result) -and (Same-Prompts $result @('Hoodwin.exe','Uninstall.exe'))) 'Interactive migration asks about every ambiguous incoming name in the legacy folder'
    Check ((Completed (Maintain $second $legacy uninstall)) -and [IO.File]::ReadAllText((Join-Path $legacy 'abandoned.dat')) -ceq 'unknown ownership') 'Uninstall after ambiguous migration preserves the unclaimed pre-existing file'

    if ($KnownLegacyUninstaller) {
        $known = Join-Path $evidence 'known legacy runtime'
        Write-FixtureFile $known '.hoodwin-owner' $legacyMarker
        Copy-Item -LiteralPath $KnownLegacyUninstaller -Destination (Join-Path $known 'Uninstall.exe')
        Write-FixtureFile $known 'Hoodwin.exe' 'previous executable'
        Write-FixtureFile $known 'Hoodwin.dll' 'old-only runtime DLL'
        Write-FixtureFile $known 'common.dll' 'unowned incoming name'
        Write-FixtureFile $known 'player.txt' 'unrelated legacy sentinel'
        $beforeKnown = Snapshot $known
        $result = Maintain $second $known install-interactive @('cancel')
        Check ($result.Code -eq 31 -and (Same-Prompts $result @('common.dll')) -and (Snapshot $known) -ceq $beforeKnown) 'Recognized legacy package asks only for names outside its historical inventory'
        $result = Maintain $second $known install-interactive @('replace')
        Check ((Completed $result) -and (Same-Prompts $result @('common.dll')) -and
            !(Test-Path -LiteralPath (Join-Path $known 'Hoodwin.dll')) -and [IO.File]::ReadAllText((Join-Path $known 'player.txt')) -ceq 'unrelated legacy sentinel') 'Recognized legacy migration retires its obsolete DLL and preserves unrelated content'
    }

    if ($KnownLegacyInstallWorker) {
        $historicalWorker = (Resolve-Path -LiteralPath $KnownLegacyInstallWorker).Path
        $historical = Join-Path $evidence 'historical transaction'
        Write-FixtureFile $historical 'player.txt' 'historical sentinel'
        $existingDirectory = [IO.Directory]::CreateDirectory((Join-Path $historical 'runtimes\win-x64\native')).FullName
        $result = Maintain $historicalWorker $historical install @() interrupt
        Check ($result.Reply -ceq 'ready' -and (Maintain $second $historical uninstall).Code -ne 0 -and
            @(Get-ChildItem -LiteralPath $historical -File -Force -Recurse).Count -eq 1 -and
            [IO.File]::ReadAllText((Join-Path $historical 'player.txt')) -ceq 'historical sentinel' -and
            (Test-Path -LiteralPath $existingDirectory -PathType Container)) 'Interrupted first legacy install removes every package file and conservatively preserves pre-existing directories'
        Check (Completed (Maintain $historicalWorker $historical install)) 'Recognized original worker creates a real pre-manifest installation'
        $beforeMaintenance = Snapshot $historical
        foreach ($operation in 'install','uninstall') {
            $result = Maintain $historicalWorker $historical $operation @() interrupt
            Check ($result.Reply -ceq 'ready' -and (Completed (Maintain $second $historical uninstall @() rollback)) -and
                (Snapshot $historical) -ceq $beforeMaintenance) "Current worker recovers interrupted legacy $operation using the historical package inventory"
        }
        foreach ($operation in 'install','uninstall') {
            $result = Maintain $historicalWorker $historical $operation @() interrupt
            Check ($result.Reply -ceq 'ready') "Original worker produced the legacy $operation scratch directories"
            # The legacy commit deletes its journal immediately before clearing its scratch directories.
            [IO.File]::Delete((Join-Path $historical '.hoodwin-transaction'))
            $result = Maintain $second $historical uninstall @() rollback
            if ($operation -eq 'install') {
                Check ((Completed $result) -and (Snapshot $historical) -ceq $beforeMaintenance) 'Journal-free legacy upgrade scratch is retired without touching the committed installation'
            } else {
                Check ($result.Code -ne 0 -and !(Test-Path -LiteralPath (Join-Path $historical '.hoodwin-previous')) -and
                    @(Get-ChildItem -LiteralPath $historical -File -Force -Recurse).Count -eq 1 -and
                    [IO.File]::ReadAllText((Join-Path $historical 'player.txt')) -ceq 'historical sentinel') 'Journal-free legacy removal scratch is recognized from its backup uninstaller and the unrelated sentinel survives'
            }
        }
    }

    Write-Output "Passed $($checks.Count) installer ownership checks."
} finally {
    [ordered]@{completed=$checks.Count; passed=$checks.ToArray(); scope='Synthetic release inventories and production file workers'} |
        ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $evidence 'checks.json') -Encoding utf8
}
