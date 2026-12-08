param(
    [Parameter(Mandatory)][string]$ProbeBundle,
    [Parameter(Mandatory)][string]$ReplacementRuntime
)
$ErrorActionPreference = 'Stop'
$bundle = (Resolve-Path -LiteralPath $ProbeBundle).ProviderPath
$replacement = (Resolve-Path -LiteralPath $ReplacementRuntime).ProviderPath
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../../..')).ProviderPath
$evidence = Join-Path $repo ('artifacts/evidence/release-profile-' + [guid]::NewGuid().ToString('N'))
$installed = Join-Path $evidence 'installed'
$playerA = Join-Path $evidence 'user-a'
$playerB = Join-Path $evidence 'user-b'
$probe = 'Hoodwin.Tests.exe'
Write-Output "Evidence: $evidence"

function Run-Probe($runtime, $mode, $userFolder) {
    & (Join-Path $runtime $probe) probe $mode $userFolder
    if ($LASTEXITCODE -ne 0) { throw "$mode failed in $runtime for $userFolder (exit $LASTEXITCODE)" }
}

function Deny-RuntimeWrites {
    $acl = Get-Acl -LiteralPath $installed
    $acl.AddAccessRule($deny)
    Set-Acl -LiteralPath $installed -AclObject $acl
    try { [IO.File]::WriteAllText((Join-Path $installed 'write-probe'), '') }
    catch [UnauthorizedAccessException] { return }
    throw 'The fixture installation is writable.'
}

# Apply the deny rule only to this new copy. Restore its original ACL before replacement and on exit.
[void][IO.Directory]::CreateDirectory($installed)
Get-ChildItem -File -LiteralPath $bundle | Where-Object { $_.Extension -in '.dll','.exe' -or
    $_.Name -like '*.deps.json' -or $_.Name -like '*.runtimeconfig.json' } | Copy-Item -Destination $installed
Copy-Item -LiteralPath (Join-Path $bundle 'runtimes') -Destination $installed -Recurse
$legacy = [IO.Directory]::CreateDirectory((Join-Path $installed 'private')).FullName
$sentinel = Join-Path $legacy 'settings.json'
[IO.File]::WriteAllText($sentinel, '{"UseCtrlEnterToSend":true}')
$original = Get-Acl -LiteralPath $installed
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User
$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
Write-Output "Running with administrator rights: $($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator))"
$deny = [Security.AccessControl.FileSystemAccessRule]::new($sid, 'Write,Delete,DeleteSubdirectoriesAndFiles',
    'ContainerInherit,ObjectInherit', 'None', 'Deny')
try {
    Deny-RuntimeWrites
    Run-Probe $installed '--profile-create' $playerA
    Run-Probe $bundle '--profile-reopen' $playerA
    Run-Probe $installed '--profile-create' $playerB
    Set-Acl -LiteralPath $installed -AclObject $original
    $assembly = Join-Path $installed 'Hoodwin.dll'
    $before = (Get-FileHash -LiteralPath $assembly).Hash
    foreach ($name in 'Hoodwin.exe','Hoodwin.dll','Hoodwin.deps.json','Hoodwin.runtimeconfig.json','HdrCaptureNative.dll') {
        Copy-Item -LiteralPath (Join-Path $replacement $name) -Destination (Join-Path $installed $name) -Force
    }
    $after = (Get-FileHash -LiteralPath $assembly).Hash
    if ($before -eq $after) { throw 'Supply a distinct build of Hoodwin for the binary replacement check.' }
    Write-Output "Hoodwin.dll before replacement: $before"
    Write-Output "Hoodwin.dll after replacement:  $after"
    Deny-RuntimeWrites
    Run-Probe $installed '--profile-reopen' $playerA
    Run-Probe $installed '--profile-reopen' $playerB
    Run-Probe $bundle '--profile-reopen' $playerA
    if ([IO.File]::ReadAllText($sentinel) -cne '{"UseCtrlEnterToSend":true}' -or
        @(Get-ChildItem -LiteralPath $legacy -Force).Count -ne 1) { throw 'The legacy profile changed.' }
    Write-Output 'Passed: read-only runtime, legacy sentinel, restart, source-built copy, independent synthetic roots and binary replacement.'
} finally {
    Set-Acl -LiteralPath $installed -AclObject $original
}
