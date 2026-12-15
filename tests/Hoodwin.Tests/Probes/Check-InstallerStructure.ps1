# Run in x64 Windows PowerShell with a current worker and the pre-S19-04 507e5d3 worker.
param([Parameter(Mandatory)][string]$Worker, [Parameter(Mandatory)][string]$PreviousWorker)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
$evidence = [IO.Directory]::CreateDirectory((Join-Path $repo ('artifacts/evidence/installer-structure-' + [guid]::NewGuid().ToString('N')))).FullName
[string]$app = Join-Path $evidence 'application'
$checks = New-Object 'System.Collections.Generic.List[string]'
$flags = [Reflection.BindingFlags]'Static,Instance,Public,NonPublic'
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
function Check([bool]$result, [string]$name) {
    if (!$result) { throw $name }
    $checks.Add($name)
}
function Bundle([string]$path) {
    $workerPath = (Resolve-Path -LiteralPath $path).Path
    $assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($workerPath))
    $files = $assembly.GetType('Hoodwin.Setup.ProgramFiles', $true)
    $reader = New-Object IO.StreamReader($assembly.GetManifestResourceStream('languages'))
    try { $lines = $reader.ReadToEnd().TrimEnd() -split '\r?\n' } finally { $reader.Dispose() }
    $dir = Split-Path (Split-Path $workerPath)
    $nsis = @(Get-Content -Encoding UTF8 (Join-Path $dir 'catalog.nsh') | Where-Object { $_ -like 'LangString *' } | Sort-Object)
    return @{Assembly=$assembly; Files=$files.GetConstructor($flags,$null,[type[]]@([string],[string]),$null).Invoke(@($app,[string]$sid)); Lines=$lines; Nsis=$nsis}
}
function Action($bundle,[string]$name) {
    $argsForMethod = @()
    $payload = $null
    if ($name -eq 'Prepare') {
        $payload = $bundle.Assembly.GetManifestResourceStream('payload')
        $argsForMethod = @($payload,$null)
    }
    try { $bundle.Files.GetType().GetMethod($name,$flags).Invoke($bundle.Files,$argsForMethod) }
    finally { if ($payload) { $payload.Dispose() } }
}
$old = Bundle $PreviousWorker
$current = Bundle $Worker
# The previous binary's immutable column order is the independent expectation for the new named catalog.
$oldColumns = ('LanguageTag LangId NsisName NativeName LanguagePrompt Cancel Keep DeleteData SharedData Prerequisite Failure CloseApp Repair UpdateApp LaunchHoodwin DesktopShortcut LaunchFailed StartAsPlayer RemovalSession FileBusy ManualExit CheckAgain WindowsRequired EvergreenDownload ConflictPrompt RememberReplaceAll ReplaceOnce ReplaceAll ProfileCleanupPending OccupiedFile OccupiedDirectory SharedProfile ForeignOwner LinkedPath LocalDirectory OriginalUninstaller OriginalSetup RecoverMaintenance InvalidMaintenance InvalidPackage OK').Split(' ')
$language = $current.Assembly.GetType('Hoodwin.Setup.Language',$true)
$currentTags = @($current.Lines | Where-Object { !$_.StartsWith('#') } | ForEach-Object { $_.Split('|')[0] })
Check ($old.Lines.Count -eq 11 -and $currentTags.Count -eq 11) 'Eleven installer languages'
for ($i=0; $i -lt $old.Lines.Count; $i++) {
    $expected = $old.Lines[$i].Split('|')
    $tag = $expected[0]
    $row = $language.GetMethod('ForTag',$flags).Invoke($null,@([string]$tag))
    Check ($row.Count -eq $oldColumns.Count -and $expected.Count -eq $row.Count -and $currentTags[$i] -ceq $tag) "$tag schema and picker order"
    foreach ($key in $oldColumns) {
        if ($key -eq 'ProfileCleanupPending') { continue }
        Check ($row[$key] -ceq $expected[[Array]::IndexOf($oldColumns,$key)]) "$tag / $key matches the previous packaged caption"
    }
    Check ($current.Nsis -ccontains ('LangString ProfileCleanupPending {0} "{1}"' -f $row['LangId'],$row['ProfileCleanupPending'])) "$tag / Cleanup prompt matches the current catalog"
}
$unchanged = { $_ -notlike 'LangString ProfileCleanupPending *' }
Check ((($current.Nsis | Where-Object $unchanged) -join "`n") -ceq (($old.Nsis | Where-Object $unchanged) -join "`n")) 'Other generated NSIS captions match the previous installer'
Add-Type -Path (Join-Path $PSScriptRoot 'InstallerCatalogDialogs.cs') -ReferencedAssemblies System,System.Core,System.Windows.Forms,System.Drawing
Check ([InstallerCatalogDialogs]::Check($current.Assembly,[string[]]$currentTags) -eq 33) 'All 33 picker, prerequisite and conflict dialogs on the private desktop'

Action $old Prepare
Action $old Commit
$other = Join-Path $app 'runtimes/win-arm64/native/notes.txt'
[IO.File]::WriteAllText($other,'foreign neighbor')
$retired = @('win-arm64','win-x86','win-x64') | ForEach-Object { Join-Path $app "runtimes/$_/native/WebView2Loader.dll" }
$hashes = @($retired | ForEach-Object { (Get-FileHash -LiteralPath $_).Hash })
$deps = Join-Path $app 'Hoodwin.deps.json'
$oldDeps = (Get-FileHash -LiteralPath $deps).Hash
Action $current Prepare
Check (!(Test-Path $retired[0]) -and !(Test-Path $retired[1]) -and !(Test-Path $retired[2]) -and (Test-Path $other)) 'Upgrade retires just the three former loader files'
Action $current Recover
Action $current Recover
Check ((Get-FileHash $deps).Hash -ceq $oldDeps -and (Get-FileHash $retired[0]).Hash -ceq $hashes[0] -and
    (Get-FileHash $retired[1]).Hash -ceq $hashes[1] -and (Get-FileHash $retired[2]).Hash -ceq $hashes[2] -and [IO.File]::ReadAllText($other) -ceq 'foreign neighbor') 'Repeated rollback restores all old DLLs and the dependency manifest'
Action $current Prepare
Action $current Commit
$declared = Get-Content -Raw -Encoding UTF8 $deps
Check (!(Test-Path $retired[0]) -and !(Test-Path $retired[1]) -and !(Test-Path $retired[2]) -and (Test-Path (Join-Path $app 'WebView2Loader.dll')) -and
    $declared -match 'runtimes/win-x64/native/WebView2Loader.dll' -and $declared -notmatch 'runtimes/win-(arm64|x86)/native/WebView2Loader.dll' -and
    [IO.File]::ReadAllText($other) -ceq 'foreign neighbor') 'Committed runtime and deps.json include only the x64 loader'

$sdk = (& dotnet --version).Trim()
$packs = Join-Path $env:ProgramFiles 'dotnet/packs'
$refs = foreach ($pack in 'Microsoft.NETCore.App.Ref','Microsoft.WindowsDesktop.App.Ref') {
    $ref = (Get-ChildItem (Join-Path $packs $pack) -Directory | Where-Object Name -like '10.*' | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1).FullName
    (Get-ChildItem (Join-Path $ref 'ref/net10.0') -File -Filter '*.dll').FullName
}
$refs = @($refs | Group-Object { [IO.Path]::GetFileName($_) } | ForEach-Object { $_.Group[-1] })
$entry = Join-Path $app 'InstallerX64Probe.dll'
$csc = @((Join-Path $env:ProgramFiles "dotnet/sdk/$sdk/Roslyn/bincore/csc.dll"),'/nologo','/nostdlib+','/target:exe',"/out:$entry") +
    @($refs | ForEach-Object { "/reference:$_" }) + @("/reference:$(Join-Path $app 'Microsoft.Web.WebView2.Core.dll')",
    "/reference:$(Join-Path $app 'Microsoft.Web.WebView2.WinForms.dll')",(Join-Path $PSScriptRoot 'InstallerX64Probe.cs'))
& dotnet @csc
if ($LASTEXITCODE -ne 0) { throw 'Could not compile the external x64 WebView probe.' }
$argsForHost = 'exec --runtimeconfig "{0}" --depsfile "{1}" "{2}" "{3}"' -f (Join-Path $app 'Hoodwin.runtimeconfig.json'),$deps,$entry,(Join-Path $evidence 'webview-profile')
$wpf = Join-Path ([Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) 'WPF'
Add-Type -Path (Join-Path $PSScriptRoot 'InstallerWizardProbe.cs') -ReferencedAssemblies System.Drawing,System.Core,System.Management,"$wpf/UIAutomationClient.dll","$wpf/UIAutomationTypes.dll","$wpf/WindowsBase.dll"
$code = [Hoodwin.Tests.InstallerWizardProbe]::RunOnPrivateDesktop((Get-Command dotnet.exe).Path,$argsForHost,$app,60000)
Check ($code -eq 0) 'Actual installed x64 WebView2 loads and reads a local page'
[ordered]@{completed=$checks.Count; passed=$checks.ToArray(); workerSha256=(Get-FileHash $Worker).Hash} |
    ConvertTo-Json -Depth 3 | Set-Content -Encoding UTF8 (Join-Path $evidence 'checks.json')
Write-Output "Passed $($checks.Count) installer structure checks. Evidence: $evidence"
