param([Parameter(Mandatory)][string]$BuildDirectory,[switch]$FromAdministrator)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
$build = (Resolve-Path $BuildDirectory).Path
$test = [IO.Directory]::CreateDirectory((Join-Path $repo ('artifacts/evidence/desktop-uninstall-' + [guid]::NewGuid().ToString('N')))).FullName
$destination = [IO.Directory]::CreateDirectory((Join-Path $test 'Installed Hoodwin')).FullName
$recorder = Join-Path $destination 'Uninstall.exe'
Write-Output "Uninstall handoff evidence: $test"
# The shell opens a recorder, so neither the installed application nor its profile is modified.
Add-Type -OutputAssembly $recorder -OutputType WindowsApplication -TypeDefinition @'
using System;
using System.IO;
using System.Security.Principal;
class Recorder {
    static void Main(string[] args) {
        using (var user = WindowsIdentity.GetCurrent()) {
            bool elevated = new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator);
            File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "observed.txt"),
                new[] { user.User.Value, elevated.ToString(), String.Join(" ",args) });
        }
    }
}
'@
if ($FromAdministrator) {
    # NSIS normally self-copies and passes _?= to its child. Supply the empty
    # synthetic installation as its original directory. It has no owner marker.
    $start = Start-Process (Join-Path $build '1.0.0/publish/Uninstall.exe') -ArgumentList ('_?=' + $destination) -Verb RunAs -PassThru
} else {
    $start = Start-Process (Join-Path $build '1.0.0/RemoveWorker.exe') -ArgumentList ('desktop-uninstall "' + $destination + '"') -WindowStyle Hidden -PassThru
}
if (!$start.WaitForExit(20000) -or $start.ExitCode -ne 0) { throw "Desktop handoff failed ($($start.ExitCode))" }
$mark = Join-Path $destination 'observed.txt'
$timer = [Diagnostics.Stopwatch]::StartNew()
while (!(Test-Path $mark) -and $timer.Elapsed.TotalSeconds -lt 10) { Start-Sleep -Milliseconds 75 }
$result = [IO.File]::ReadAllLines($mark)
if ($result[0] -ne [Security.Principal.WindowsIdentity]::GetCurrent().User.Value -or
    $result[1] -ne 'False' -or $result[2] -cne '/HoodwinDesktop') { throw 'Incorrect player, elevation or relaunch marker' }
[ordered]@{ elevatedUninstaller=[bool]$FromAdministrator;desktopPlayer=$true;elevatedChild=$false;argument=$result[2] } |
    ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $test 'checks.json')
'The shell opened the correct EXE as the desktop player without elevation.'
