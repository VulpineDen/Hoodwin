# Run in x64 Windows PowerShell with a built .NET Framework installation worker.
param([Parameter(Mandatory)][string]$Worker)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
$evidence = [IO.Directory]::CreateDirectory((Join-Path $repo ('artifacts/evidence/profile-removal-' + [guid]::NewGuid().ToString('N')))).FullName
[string]$app = Join-Path $evidence 'installed application'
$profile = [IO.Directory]::CreateDirectory((Join-Path $evidence 'synthetic-player/Hoodwin')).FullName
$outside = [IO.Directory]::CreateDirectory((Join-Path $evidence 'external workspace')).FullName
$workerPath = (Resolve-Path -LiteralPath $Worker).Path
$assembly = [Reflection.Assembly]::LoadFrom($workerPath)
$package = $assembly.GetType('Hoodwin.Setup.Package', $true)
$filesType = $assembly.GetType('Hoodwin.Setup.ProgramFiles', $true)
$profileType = $assembly.GetType('Hoodwin.Setup.ProfileRemoval', $true)
$flags = [Reflection.BindingFlags]'Static,Instance,Public,NonPublic'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$files = $filesType.GetConstructor($flags,$null,[type[]]@([string],[string]),$null).Invoke(@($app,[string]$identity.User.Value))
$checks = New-Object 'System.Collections.Generic.List[string]'

function Check([bool]$value, [string]$label) {
    if (!$value) { throw $label }
    $checks.Add($label)
}
function ProfileTransaction {
    $profileType.GetConstructor($flags,$null,[type[]]@([string]),$null).Invoke(@($profile))
}
function Act($object, [string]$method, [object[]]$arguments = @()) {
    $object.GetType().GetMethod($method,$flags).Invoke($object,$arguments)
}
function PublishFixture {
    $payload = $assembly.GetManifestResourceStream('payload')
    try { Act $files Prepare @($payload,$null) } finally { $payload.Dispose() }
    Act $files Commit
}
function RemoveRuntime([string]$choice, $removal) {
    $package.GetMethod('ApplyFiles',$flags).Invoke($null,@('uninstall',$app,$choice,$false,$identity,[IntPtr]::Zero,$removal.PSObject.BaseObject))
}
function Resolve($removal) {
    if (!(Act $removal Load)) { throw 'Expected a durable profile removal record.' }
    $package.GetMethod('ResolveRemoval',$flags).Invoke($null,@($removal.PSObject.BaseObject,$identity))
}

$settings = Join-Path $profile 'settings.json'
$image = Join-Path $profile 'saved-image.bin'
$externalFile = Join-Path $outside 'source.txt'
$externalLink = Join-Path $outside 'image-hardlink.bin'
[IO.File]::WriteAllText($settings, '{"synthetic":true}')
[IO.File]::WriteAllText($image, 'saved pixels')
[IO.File]::WriteAllText($externalFile, 'external sentinel')
$null = New-Item -ItemType HardLink -Path $externalLink -Target $image
[IO.File]::SetAttributes($image, [IO.FileAttributes]::ReadOnly)
$null = New-Item -ItemType Junction -Path (Join-Path $profile 'external-link') -Target $outside
$siblings = Join-Path $evidence 'synthetic-player/notes.txt'
[IO.File]::WriteAllText($siblings, 'unrelated sibling')
try {
    PublishFixture
    $lease = [IO.File]::Open((Join-Path $profile 'profile.lock'),'OpenOrCreate','ReadWrite','None')
    try {
        $blocked = $false
        try { RemoveRuntime delete (ProfileTransaction) } catch { $blocked = $true }
        Check ($blocked -and (Test-Path (Join-Path $app 'Hoodwin.exe')) -and (Test-Path $settings) -and (Test-Path $image)) 'A busy profile rolls the program back with both profile files intact'
    } finally { $lease.Dispose() }
    Check ((RemoveRuntime keep (ProfileTransaction)) -eq 0 -and [IO.File]::ReadAllText($image) -ceq 'saved pixels') 'Keep removes the runtime and preserves the complete player profile'

    PublishFixture
    Act $files PrepareRemoval
    Act (ProfileTransaction) Stage @($app)
    Check (!(Test-Path -LiteralPath $profile) -and (Test-Path -LiteralPath ($profile + '.remove-pending'))) 'A pending transaction detaches the entire profile before deleting any of its content'
    $busyWorker = [IO.File]::Open((Join-Path $app '.hoodwin-maintenance.lock'),'CreateNew','Write','None')
    try {
        $blocked = $false
        try { Resolve (ProfileTransaction) } catch { $blocked = $true }
        Check ($blocked -and !(Test-Path -LiteralPath $profile) -and (Test-Path -LiteralPath ($profile + '.remove-pending'))) 'Uncertain program ownership retains the recoverable profile until the file worker can lock the installation'
    } finally { $busyWorker.Dispose(); [IO.File]::Delete((Join-Path $app '.hoodwin-maintenance.lock')) }
    # An old source copy may recreate the root while a crashed uninstall is pending.
    $null = [IO.Directory]::CreateDirectory($profile)
    [IO.File]::WriteAllText((Join-Path $profile 'new-source.txt'),'new legacy data')
    Check ((Resolve (ProfileTransaction)) -eq 0 -and (Test-Path (Join-Path $app 'Hoodwin.exe')) -and [IO.File]::ReadAllText($settings) -ceq '{"synthetic":true}' -and [IO.File]::ReadAllText($image) -ceq 'saved pixels') 'Recovery before program commit restores the original runtime and both original files'
    $displaced = @(Get-ChildItem (Split-Path $profile) -Directory -Filter 'Hoodwin.after-removal-*')
    Check ($displaced.Count -eq 1 -and [IO.File]::ReadAllText((Join-Path $displaced[0].FullName 'new-source.txt')) -ceq 'new legacy data') 'Rollback preserves a newer legacy source profile beside the restored original'

    Act $files PrepareRemoval
    Act (ProfileTransaction) Stage @($app)
    $stage = @(Get-ChildItem (Split-Path $profile) -Directory -Filter 'Hoodwin.removed-*')
    Check ($stage.Count -eq 1 -and [IO.File]::ReadAllText((Join-Path $stage[0].FullName 'settings.json')) -ceq '{"synthetic":true}') 'The staged copy contains the original data before commit'
    Act $files Commit
    $locked = [IO.File]::Open((Join-Path $stage[0].FullName 'saved-image.bin'),'Open','Read','Read')
    try {
        $cleanupCode = 0
        try { Resolve (ProfileTransaction) } catch {
            $failure = $_.Exception.GetBaseException()
            $code = $failure.GetType().GetField('Code',$flags)
            if ($code) { $cleanupCode = $code.GetValue($failure) }
        }
        Check ($cleanupCode -eq 32 -and !(Test-Path -LiteralPath $profile) -and !(Test-Path (Join-Path $app 'Hoodwin.exe')) -and (Test-Path -LiteralPath ($profile + '.remove-cleanup'))) 'A lost commit reply and a late file lock report committed removal with retryable cleanup'
    } finally { $locked.Dispose() }
    $null = [IO.Directory]::CreateDirectory($profile)
    [IO.File]::WriteAllText((Join-Path $profile 'next-session.txt'),'keep new session')
    Check ((Resolve (ProfileTransaction)) -eq 33 -and !(Test-Path $stage[0].FullName)) 'A new coordinator finishes an interrupted cleanup after the lock is released'
    Check ([IO.File]::ReadAllText($externalLink) -ceq 'saved pixels' -and ([IO.File]::GetAttributes($externalLink) -band [IO.FileAttributes]::ReadOnly) -and [IO.File]::ReadAllText($externalFile) -ceq 'external sentinel' -and [IO.File]::ReadAllText($siblings) -ceq 'unrelated sibling') 'Read-only hard links, junction targets and unrelated siblings retain their contents and attributes'
    $final = ProfileTransaction
    Check ((Resolve $final) -eq 33 -and [IO.File]::ReadAllText((Join-Path $profile 'next-session.txt')) -ceq 'keep new session') 'Finalization is retryable without deleting a newly created live profile'
    Act $final Acknowledge @($app)
    Check (!(Act (ProfileTransaction) Load)) 'Registration acknowledgement clears the durable removal receipt'
    Write-Output "Passed $($checks.Count) transactional profile removal checks."
} finally {
    $identity.Dispose()
    [ordered]@{completed=$checks.Count; passed=$checks.ToArray(); workerSha256=(Get-FileHash $workerPath).Hash; scope='Synthetic program and player directories with the production file worker'} |
        ConvertTo-Json -Depth 4 | Set-Content -Encoding UTF8 (Join-Path $evidence 'checks.json')
}
