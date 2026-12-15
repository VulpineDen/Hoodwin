param([Parameter(Mandatory)][string]$Installer,[Parameter(Mandatory)][string]$Uninstaller,[switch]$CheckForeground,[switch]$CheckElevatedSetup)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../../..')).ProviderPath
$evidence = [IO.Directory]::CreateDirectory((Join-Path $repo ('artifacts/evidence/installer-ui-' + [guid]::NewGuid().ToString('N')))).FullName
$exe = (Resolve-Path -LiteralPath $Installer).ProviderPath
Write-Output "Wizard evidence: $evidence"
$wpf = Join-Path ([Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) 'WPF'
Add-Type -Path (Join-Path $PSScriptRoot 'InstallerWizardProbe.cs') -ReferencedAssemblies System.Drawing,System.Core,System.Management,"$wpf\UIAutomationClient.dll","$wpf\UIAutomationTypes.dll","$wpf\WindowsBase.dll"
$record = Get-Content -Raw -Encoding UTF8 (Join-Path (Split-Path $exe) 'build.json') | ConvertFrom-Json
$catalog = Join-Path $evidence 'languages.txt'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$snapshot = [IO.Compression.ZipFile]::OpenRead((Join-Path (Split-Path (Split-Path $exe)) 'installer-source.zip'))
try {
    [IO.Compression.ZipFileExtensions]::ExtractToFile($snapshot.GetEntry('packaging/windows/languages.txt'),$catalog)
} finally { $snapshot.Dispose() }
$recordedCatalog = $record.packagingInputs | Where-Object { $_.path.Replace('\','/') -eq 'packaging/windows/languages.txt' }
if ((Get-FileHash -LiteralPath $catalog).Hash -ne $recordedCatalog.sha256) { throw 'Wizard catalog differs from the build record.' }
$registration = Get-ItemProperty -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Hoodwin.ClassicInstallerTest' -ErrorAction SilentlyContinue
$installedRoot = [string]$registration.InstallLocation
$repair = $record.version -eq $registration.DisplayVersion
$desktopSetup = if ($CheckElevatedSetup) {
    # Use the shipped binary under a unique download name to identify only our copy.
    # The observed wizard is cancelled on the directory/repair page.
    $name = 'Hoodwin Setup ' + [guid]::NewGuid().ToString('N') + '.exe'
    $download = Join-Path $evidence $name
    Copy-Item -LiteralPath $exe -Destination $download
    $target = Join-Path $evidence ('Selected  folder ' + [char]0x03A9)
    $admin = Start-Process -FilePath $download -ArgumentList ('/D=' + $target) -Verb RunAs -PassThru
    if (!$admin.WaitForExit(20000) -or $admin.ExitCode -ne 0) { throw 'Elevated setup did not hand off to the player.' }
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        $wizard = Get-CimInstance Win32_Process -Filter "Name='$name'" | Where-Object { $_.ExecutablePath -eq $download }
        if (!$wizard) { Start-Sleep -Milliseconds 80 }
    } while (!$wizard -and $timer.Elapsed.TotalSeconds -lt 12)
    if (@($wizard).Count -ne 1 -or !$wizard.CommandLine.EndsWith('/HoodwinDesktop /D=' + $target,[StringComparison]::Ordinal)) {
        throw 'Setup did not reopen the exact download with the requested installation directory.'
    }
    if ((Invoke-CimMethod -InputObject $wizard -MethodName GetOwnerSid).Sid -ne [Security.Principal.WindowsIdentity]::GetCurrent().User.Value) {
        throw 'Relaunched setup is not owned by the desktop player.'
    }
    [Hoodwin.Tests.InstallerWizardProbe]::Run($download,$catalog,(Join-Path $evidence 'elevated-setup'),$installedRoot,$repair,$true,$wizard.ProcessId,$target)
    if (Test-Path -LiteralPath $target) { throw 'Cancelled setup created its requested destination.' }
    'Genuine elevated launch reopened the exact renamed EXE as the desktop player and preserved /D=.'
}
$observations = [Hoodwin.Tests.InstallerWizardProbe]::Run($exe,$catalog,$evidence,$installedRoot,$repair,$false)
$expected = @($record.payload | Where-Object path -eq 'Uninstall.exe')[0].sha256
if ((Get-FileHash -LiteralPath $Uninstaller).Hash -ne $expected) { throw 'Uninstaller differs from the verified payload.' }
$mock = [IO.Directory]::CreateDirectory((Join-Path $evidence 'removal-fixture')).FullName
$removal = Join-Path $mock 'Uninstall.exe'
Copy-Item -LiteralPath $Uninstaller -Destination $removal
[IO.File]::WriteAllText((Join-Path $mock '.hoodwin-owner'),"Hoodwin.ClassicInstallerTest`n" + [Security.Principal.WindowsIdentity]::GetCurrent().User.Value)
$removalObservations = [Hoodwin.Tests.InstallerWizardProbe]::Run($removal,$catalog,(Join-Path $evidence 'removal'),$installedRoot,$repair,$false)
$foreground = if ($CheckForeground) {
    [Hoodwin.Tests.InstallerWizardProbe]::Run($exe,$catalog,(Join-Path $evidence 'foreground'),$installedRoot,$repair,$true)
    [Hoodwin.Tests.InstallerWizardProbe]::Run($removal,$catalog,(Join-Path $evidence 'foreground-removal'),$installedRoot,$repair,$true)
}
$maintenanceButtons = @(Get-ChildItem -LiteralPath $evidence -Filter '*-maintenance.txt' | Sort-Object Name |
    ForEach-Object { [IO.File]::ReadAllText($_.FullName) })
[ordered]@{ installer=(Get-FileHash $exe).Hash;pages=$observations;maintenanceButtons=$maintenanceButtons;removal=$removalObservations;foreground=$foreground;elevatedSetup=$desktopSetup;scope='Actual NSIS picker, Microsoft terms, destination, maintenance caption rendering and removal choices.' } |
    ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $evidence 'wizard.json')
$observations
