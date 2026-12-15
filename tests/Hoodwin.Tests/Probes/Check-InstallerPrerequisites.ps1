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
foreach ($method in 'Download','Component') {
    $rejected = $false
    try { $null = $recovery.GetMethod($method,$methods).Invoke($null,@(25)) }
    catch { $rejected = $_.Exception.GetBaseException() -is [ArgumentOutOfRangeException] }
    Check $rejected "Retired recovery code 25 has no $method"
}
Check ((DetectorCode) -eq 0) 'Extracted production detector accepts all installed components'
$priorRoot = $env:DOTNET_ROOT_X64
try {
    $scratchRoot = [IO.Directory]::CreateDirectory((Join-Path $evidence 'private-dotnet')).FullName
    $env:DOTNET_ROOT_X64 = $scratchRoot
    Check ((DetectorCode) -eq 23) 'Private x64 root without .NET reports missing Desktop Runtime'
    Check ((DetectorCode) -eq 23) 'Rechecking after an unsuccessful installation still reports missing Desktop Runtime'
    $wpf = Join-Path ([Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) 'WPF'
    Add-Type -Path (Join-Path $PSScriptRoot 'InstallerWizardProbe.cs') -ReferencedAssemblies System.Drawing,System.Core,System.Management,"$wpf/UIAutomationClient.dll","$wpf/UIAutomationTypes.dll","$wpf/WindowsBase.dll"
    $catalog = Join-Path $evidence 'picker.txt'
    $stream = $worker.GetManifestResourceStream('languages')
    $file = [IO.File]::Create($catalog)
    try { $stream.CopyTo($file) } finally { $file.Dispose(); $stream.Dispose() }
    # Reserve maintenance so even an unexpected successful check cannot replace files or close Hoodwin.
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $guard = New-Object Threading.Mutex($false,("Local\Hoodwin.Setup." + $sid))
    if (!$guard.WaitOne(0)) { $guard.Dispose(); throw 'Another setup is running.' }
    try {
        $wizard = [Hoodwin.Tests.InstallerWizardProbe]::Run($setup,$catalog,$evidence,'',$false,$false,0,$null,$true)
        Check ($wizard.Count -eq 1) 'Shipped setup shows recovery, rechecks, and cancels before file maintenance'
    } finally { $guard.ReleaseMutex(); $guard.Dispose() }
    $systemRoot = Join-Path $env:ProgramFiles 'dotnet'
    $fxr = Get-ChildItem (Join-Path $systemRoot 'host/fxr') -Directory | Where-Object Name -Match '^\d+\.\d+\.\d+$' | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
    $core = Get-ChildItem (Join-Path $systemRoot 'shared/Microsoft.NETCore.App') -Directory | Where-Object Name -Match '^10\.0\.\d+$' | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
    $desktop = Get-Item (Join-Path $systemRoot ('shared/Microsoft.WindowsDesktop.App/' + $core.Name))
    foreach ($component in @(@('host/fxr',$fxr),@('shared/Microsoft.NETCore.App',$core))) {
        $parent = [IO.Directory]::CreateDirectory((Join-Path $scratchRoot $component[0])).FullName
        Copy-Item -Recurse -LiteralPath $component[1].FullName -Destination $parent
    }
    Check ((DetectorCode) -eq 23) 'Actual x64 .NET host and Core runtime alone cannot start the Desktop apphost'
    $parent = [IO.Directory]::CreateDirectory((Join-Path $scratchRoot 'shared/Microsoft.WindowsDesktop.App')).FullName
    Copy-Item -Recurse -LiteralPath $desktop.FullName -Destination $parent
    Check ((DetectorCode) -eq 0) 'Retry succeeds after Desktop Runtime is supplied in the nondefault x64 root'
    $x86Root = Join-Path ${env:ProgramFiles(x86)} 'dotnet'
    if (Test-Path (Join-Path $x86Root 'host/fxr')) {
        $env:DOTNET_ROOT_X64 = $x86Root
        Check ((DetectorCode) -eq 23) 'An x86-only host cannot satisfy the x64 apphost'
    }
} finally { $env:DOTNET_ROOT_X64 = $priorRoot }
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
    foreach ($code in 23,24) {
        $ui = @{ failure=$null; action=$row[9]; retry=$row[21]; cancel=$row[5]; web=$row[23] }
        $timer = New-Object Windows.Forms.Timer
        $timer.Interval = 80
        $timer.add_Tick({
            $timer.Stop()
            $dialog = [Windows.Forms.Application]::OpenForms[0]
            try {
                $controls = @(Descendants $dialog)
                $link = $controls | Where-Object { $_ -is [Windows.Forms.LinkLabel] }
                $url = @{'23'='https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe';'24'='https://developer.microsoft.com/microsoft-edge/webview2/#download-section'}[[string]$code]
                if (!$dialog.Visible -or $link.Text -cne $url -or !$link.Visible -or $controls.Text -cnotcontains $ui.action -or
                    $dialog.AcceptButton.Text -cne $ui.retry -or $dialog.CancelButton.Text -cne $ui.cancel) { throw 'Missing recovery text, download link or buttons.' }
                if ($code -eq 24 -and $controls.Text -cnotcontains $ui.web) { throw 'Missing online and offline choices.' }
                foreach ($c in $controls | Where-Object { $_ -is [Windows.Forms.Label] -or $_ -is [Windows.Forms.Button] }) {
                    $bounds = $dialog.RectangleToClient($c.RectangleToScreen($c.ClientRectangle))
                    if (!$dialog.ClientRectangle.Contains($bounds)) { throw "Clipped control: $($c.Text)" }
                }
                if ($code -eq 24) { $dialog.AcceptButton.PerformClick() } else { $dialog.CancelButton.PerformClick() }
            } catch { $ui.failure = $_.Exception.Message; $dialog.Close() }
        })
        try {
            $timer.Start()
            $result = $recovery.GetMethod('Show',$methods).Invoke($null,[object[]]@($row[0],$code))
            if ($ui.failure) { throw "$($row[0])/$code $($ui.failure)" }
            $expected = if ($code -eq 24) { 0 } else { $code }
            Check ($result -eq $expected) "$($row[0])/$code recovery dialog content, layout and button result"
        } finally { $timer.Dispose() }
    }
}
Check ($rows.Count -eq 11) 'All eleven setup languages exercised'
$os = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
$machineView = Get-ItemProperty 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}' -ErrorAction SilentlyContinue
[ordered]@{packageSha256=$record.sha256;productCommit=$record.productCommit;windows="$($os.EditionID) $($os.DisplayVersion) $($os.CurrentBuild).$($os.UBR)";
    architecture=$env:PROCESSOR_ARCHITECTURE;desktop=$desktop.Name;machineWebView=$machineView.pv;
    scope='Real detector on the host, isolated .NET installations, registration fixtures and production recovery dialogs';passed=$checks.ToArray()} |
    ConvertTo-Json | Set-Content -Encoding utf8 -LiteralPath (Join-Path $evidence 'report.json')
"Passed $($checks.Count) prerequisite checks. Evidence: $evidence"
