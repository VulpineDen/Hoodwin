# Run in x64 Windows PowerShell with a local setup package and NSIS-capable 7-Zip.
param([Parameter(Mandatory)][string]$Bundle, [Parameter(Mandatory)][string]$SevenZip)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
$bundlePath = (Resolve-Path $Bundle).Path
$releases = @(Get-ChildItem -Path (Join-Path $bundlePath '*/build.json') -File | ForEach-Object {
    $build = Get-Content -Raw -LiteralPath $_.FullName | ConvertFrom-Json
    if ($build.version -ne $_.Directory.Name) { throw 'Incorrect package version directory.' }
    if ($build.upgradeFixture -eq $false) { $build }
})
if ($releases.Count -ne 1) { throw 'Expected one product build alongside any upgrade fixtures.' }
$record = $releases[0]
$setup = Join-Path $bundlePath "$($record.version)/$($record.installer)"
if ((Get-FileHash $setup).Hash -ne $record.sha256) { throw 'Incorrect setup digest.' }
$evidence = [IO.Directory]::CreateDirectory((Join-Path $bundlePath ('prerequisites-' + [guid]::NewGuid().ToString('N')))).FullName
& $SevenZip x '-y' "-o$evidence" $setup | Out-Null
if ($LASTEXITCODE) { throw 'Setup extraction failed.' }
$worker = [Reflection.Assembly]::LoadFrom((Join-Path $evidence '$PLUGINSDIR/Hoodwin.Package.exe'))
$player = $worker.GetType('Hoodwin.Setup.Player',$true)
$recovery = $worker.GetType('Hoodwin.Setup.Recovery',$true)
$methods = [Reflection.BindingFlags]'Static,NonPublic'
$checks = New-Object 'System.Collections.Generic.List[string]'
function Check($condition, [string]$description) {
    if (!$condition) { throw "Failed: $description" }
    $checks.Add($description)
}
function DetectorCode {
    try { $null = $player.GetMethod('CheckPrerequisites',$methods).Invoke($null,@()); return 0 }
    catch {
        $cause = $_.Exception.GetBaseException()
        if ($cause.GetType().Name -ne 'SetupFailure') { throw }
        return $cause.GetType().GetField('Code','NonPublic,Instance').GetValue($cause)
    }
}
function Descendants($control) {
    foreach ($child in $control.Controls) { $child; Descendants $child }
}
Check ($record.captureRuntime -ceq '/MT' -and $record.captureToolset -and $record.captureCompiler -and
    $record.captureWindowsSdk -and !$record.PSObject.Properties['minimumVcRuntimeX64']) 'Build records static capture tools without a VC++ minimum'
Check ($worker.GetManifestResourceNames() -notcontains 'vc-minimum' -and !$player.GetMethod('MeetsVcMinimum',$methods)) 'No VC++ minimum resource or version check'
foreach ($code in 23,25) {
    foreach ($method in 'Download','Component') {
        $rejected = $false
        try { $null = $recovery.GetMethod($method,$methods).Invoke($null,@($code)) }
        catch { $rejected = $_.Exception.GetBaseException() -is [ArgumentOutOfRangeException] }
        Check $rejected "Retired recovery code $code has no $method"
    }
}
Check ($worker.GetManifestResourceNames() -notcontains 'payload' -and !(Test-Path -LiteralPath (Join-Path $evidence '$PLUGINSDIR/desktop'))) 'No application payload or shared .NET probe in the player coordinator'
$priorRoot = $env:DOTNET_ROOT_X64
try {
    $env:DOTNET_ROOT_X64 = [IO.Directory]::CreateDirectory((Join-Path $evidence 'empty-dotnet')).FullName
    Check ((DetectorCode) -eq 0) 'Evergreen detector succeeds without a shared .NET installation in the configured root'
} finally { $env:DOTNET_ROOT_X64 = $priorRoot }
$wpf = Join-Path ([Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) 'WPF'
Add-Type -Path (Join-Path $PSScriptRoot 'InstallerWizardProbe.cs') -ReferencedAssemblies System.Drawing,System.Core,System.Management,"$wpf/UIAutomationClient.dll","$wpf/UIAutomationTypes.dll","$wpf/WindowsBase.dll"
$catalog = Join-Path $evidence 'picker.txt'
$stream = $worker.GetManifestResourceStream('languages')
$file = [IO.File]::Create($catalog)
try { $stream.CopyTo($file) } finally { $file.Dispose(); $stream.Dispose() }
# Reserve maintenance so a failed assertion cannot close Hoodwin or change program files.
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$guard = New-Object Threading.Mutex($false,("Local\Hoodwin.Setup." + $sid))
if (!$guard.WaitOne(0)) { $guard.Dispose(); throw 'Another setup is running.' }
try {
    $wizard = [Hoodwin.Tests.InstallerWizardProbe]::Run($setup,$catalog,$evidence,'',$false,$false,0,$null,$true)
    Check ($wizard.Count -eq 1) 'Setup allows cancellation at Microsoft terms before file maintenance'
    foreach ($arguments in '/S','/S /ACCEPTMICROSOFTTERMS=0') {
        $code = [Hoodwin.Tests.InstallerWizardProbe]::RunOnPrivateDesktop($setup,$arguments,$evidence,15000)
        Check ($code -eq 34) "Setup refuses silent installation without explicit agreement ($arguments)"
    }
} finally { $guard.ReleaseMutex(); $guard.Dispose() }
$evergreen = $player.GetMethod('HasEvergreen',$methods)
foreach ($case in @(@('155.0.0.1',$null,$true),@($null,'155.0.0.1',$true),@('0.0.0.0','155.0.0.1',$true),
    @($null,$null,$false),@('','0.0.0.0',$false),@('invalid','invalid',$false))) {
    $perUser = [Func[string]]{ $case[1] }
    Check ($evergreen.Invoke($null,[object[]]@($case[0],$perUser)) -eq $case[2]) "Evergreen machine=$($case[0]) player=$($case[1]) accepted=$($case[2])"
}

$stream = $worker.GetManifestResourceStream('languages')
$reader = New-Object IO.StreamReader($stream)
try { $rows = @($reader.ReadToEnd().TrimEnd() -split '\r?\n' | Where-Object { $_ -and !($_.StartsWith('#')) }) } finally { $reader.Dispose() }
foreach ($line in $rows) {
    $row = $line.Split('|')
    foreach ($retry in $false,$true) {
        $ui = @{ failure=$null; action=$row[9]; retry=$row[21]; cancel=$row[5]; web=$row[23] }
        $timer = New-Object Windows.Forms.Timer
        $timer.Interval = 80
        $timer.add_Tick({
            $timer.Stop()
            $dialog = [Windows.Forms.Application]::OpenForms[0]
            try {
                $controls = @(Descendants $dialog)
                $link = $controls | Where-Object { $_ -is [Windows.Forms.LinkLabel] }
                $url = 'https://developer.microsoft.com/microsoft-edge/webview2/#download-section'
                if (!$dialog.Visible -or $link.Text -cne $url -or !$link.Visible -or $controls.Text -cnotcontains $ui.action -or
                    $dialog.AcceptButton.Text -cne $ui.retry -or $dialog.CancelButton.Text -cne $ui.cancel) { throw 'Missing recovery text, download link or buttons.' }
                if ($controls.Text -cnotcontains $ui.web -or $controls.Text -cnotcontains 'Microsoft Edge WebView2 Evergreen Runtime') { throw 'Missing online and offline choices.' }
                foreach ($c in $controls | Where-Object { $_ -is [Windows.Forms.Label] -or $_ -is [Windows.Forms.Button] }) {
                    $bounds = $dialog.RectangleToClient($c.RectangleToScreen($c.ClientRectangle))
                    if (!$dialog.ClientRectangle.Contains($bounds)) { throw "Clipped control: $($c.Text)" }
                }
                if ($retry) { $dialog.AcceptButton.PerformClick() } else { $dialog.CancelButton.PerformClick() }
            } catch { $ui.failure = $_.Exception.Message; $dialog.Close() }
        })
        try {
            $timer.Start()
            $result = $recovery.GetMethod('Show',$methods).Invoke($null,[object[]]@($row[0],24))
            if ($ui.failure) { throw "$($row[0])/retry=$retry $($ui.failure)" }
            $expected = if ($retry) { 0 } else { 24 }
            Check ($result -eq $expected) "$($row[0])/retry=$retry recovery dialog content, layout and button result"
        } finally { $timer.Dispose() }
    }
}
Check ($rows.Count -eq 11) 'All eleven setup languages exercised'
$os = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
$machineView = Get-ItemProperty 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}' -ErrorAction SilentlyContinue
[ordered]@{packageSha256=$record.sha256;productCommit=$record.productCommit;windows="$($os.EditionID) $($os.DisplayVersion) $($os.CurrentBuild).$($os.UBR)";
    architecture=$env:PROCESSOR_ARCHITECTURE;desktop=$record.dotnetRuntime.appHostVersion;machineWebView=$machineView.pv;
    scope='Real detector on the host, empty .NET root and terms cancellation, registration fixtures and production recovery dialogs';passed=$checks.ToArray()} |
    ConvertTo-Json | Set-Content -Encoding utf8 -LiteralPath (Join-Path $evidence 'report.json')
"Passed $($checks.Count) prerequisite checks. Evidence: $evidence"
