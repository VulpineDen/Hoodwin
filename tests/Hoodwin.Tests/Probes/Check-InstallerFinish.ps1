param([Parameter(Mandatory)][string]$BuildDirectory)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
$build = (Resolve-Path $BuildDirectory).Path
$evidence = [IO.Directory]::CreateDirectory((Join-Path $repo ('artifacts/evidence/installer-finish-' + [guid]::NewGuid().ToString('N')))).FullName
Write-Output "Finish evidence: $evidence"
$packaging = Join-Path $repo 'packaging/windows'
$fixture = Join-Path $evidence 'FinishFixture.exe'
$catalog = Join-Path $build 'catalog.nsh'
$icon = Join-Path $repo 'src/Hoodwin/Assets/Hoodwin.ico'
& (Join-Path $repo '.cache/nsis-toolset/nsis-3.13/makensis.exe') '/V1' '/INPUTCHARSET' 'UTF8' "/DOUTPUT=$fixture" "/DPACKAGING=$packaging" "/DCATALOG=$catalog" "/DICON=$icon" (Join-Path $PSScriptRoot 'InstallerFinishFixture.nsi')
if ($LASTEXITCODE) { throw 'Fixture compilation failed.' }
$wpf = Join-Path ([Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) 'WPF'
Add-Type -Path (Join-Path $PSScriptRoot 'InstallerWizardProbe.cs') -ReferencedAssemblies System.Drawing,System.Core,System.Management,"$wpf\UIAutomationClient.dll","$wpf\UIAutomationTypes.dll","$wpf\WindowsBase.dll"
$recorder = Join-Path $evidence 'Recorder.exe'
Add-Type -OutputAssembly $recorder -OutputType WindowsApplication -TypeDefinition @'
using System;
using System.IO;
public class Recorder {
    public static void Main() {
        File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "launch.txt"), Environment.CurrentDirectory);
    }
}
'@
$shell = New-Object -ComObject WScript.Shell
$checks = New-Object 'System.Collections.Generic.List[string]'
$uncheckedLaunches = @()
function Check($condition, [string]$label) {
    if (!$condition) { throw "Failed: $label" }
    $checks.Add($label)
}
function Run-Silent($path,$arguments) {
    $process = Start-Process -FilePath $path -ArgumentList $arguments -PassThru -WindowStyle Hidden
    if (!$process.WaitForExit(8000)) { $process.Kill(); throw 'Silent fixture timed out.' }
    if ($process.ExitCode) { throw "Silent fixture failed: $($process.ExitCode)" }
}
function Check-Link($path,$target,$directory) {
    Check (Test-Path -LiteralPath $path) "Created $path"
    $shortcut = $shell.CreateShortcut($path)
    Check ($shortcut.TargetPath -eq $target -and $shortcut.WorkingDirectory -eq $directory) "Target and working directory of $path"
}
$rows = @(Get-Content -Encoding UTF8 (Join-Path $packaging 'languages.txt') | Where-Object { $_ -and !($_.StartsWith('#')) })
for ($i = 0; $i -lt $rows.Count; $i++) {
    $row = $rows[$i].Split('|')
    $tag = $row[0]
    $case = Join-Path $evidence $tag
    $app = [IO.Directory]::CreateDirectory((Join-Path $case 'Chosen Folder')).FullName
    $menu = [IO.Directory]::CreateDirectory((Join-Path $case 'Start Menu')).FullName
    $desktop = [IO.Directory]::CreateDirectory((Join-Path $case 'Desktop')).FullName
    $exe = Join-Path $app 'Hoodwin.exe'
    $mark = Join-Path $app 'launch.txt'
    $startLink = Join-Path $menu 'Hoodwin.lnk'
    $desktopLink = Join-Path $desktop 'Hoodwin.lnk'
    $legacy = Join-Path $menu 'Hoodwin (classic test).lnk'
    Copy-Item $recorder $exe
    $test = Join-Path $case 'Setup.exe'
    Copy-Item $fixture $test
    $original = $shell.CreateShortcut($legacy)
    $original.TargetPath = $exe
    $original.Save()
    if ($i -eq 0) {
        Run-Silent $test '/S /lang=1033'
        Check (!(Test-Path $desktopLink) -and !(Test-Path $mark)) 'Silent setup skips interactive finish actions'
    }
    $launch = ($i % 4) -in 0,1
    $shortcut = ($i % 4) -in 0,2
    [Hoodwin.Tests.InstallerWizardProbe]::CheckFinish($test,$row,$launch,$shortcut,(Join-Path $case 'finish.png'))
    Check $true "$tag displayed both localized checkboxes checked by default"
    Check-Link $startLink $exe $app
    Check (!(Test-Path $legacy)) "$tag migrated the classic test shortcut"
    if ($launch) {
        $timer = [Diagnostics.Stopwatch]::StartNew()
        while (!(Test-Path $mark) -and $timer.Elapsed.TotalSeconds -lt 6) { Start-Sleep -Milliseconds 60 }
        Check (([IO.File]::ReadAllText($mark)) -eq $app) "$tag launched from the chosen installation directory"
    } else { $uncheckedLaunches += $mark }
    Check ((Test-Path $desktopLink) -eq $shortcut) "$tag desktop shortcut follows the selection"
    if ($shortcut) { Check-Link $desktopLink $exe $app }
    if ($tag -eq 'en') {
        [IO.File]::Delete($desktopLink)
        Check (!(Test-Path $desktopLink)) 'The player removed the generated desktop shortcut before uninstall'
    }
    if ($tag -eq 'ru') {
        $other = $shell.CreateShortcut($desktopLink)
        $other.TargetPath = $recorder
        $other.Save()
    }
    Run-Silent $test '/S /remove /lang=1033'
    Check (!(Test-Path $startLink)) "$tag removed the installed Start menu shortcut"
    Check ((Test-Path $desktopLink) -eq ($tag -eq 'ru')) "$tag removed only the installed desktop shortcut"
}
foreach ($mark in $uncheckedLaunches) { Check (!(Test-Path $mark)) "Declined launch left no marker at $mark" }
[ordered]@{ checks=$checks;total=$checks.Count;scope='Production NSIS finish page and shortcut macros on private desktops, with a synthetic app and shell folders.' } |
    ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $evidence 'checks.json')
"Passed $($checks.Count) finish checks."
