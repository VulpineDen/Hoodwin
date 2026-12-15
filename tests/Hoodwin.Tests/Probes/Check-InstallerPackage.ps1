param([Parameter(Mandatory)][string]$Bundle, [Parameter(Mandatory)][string]$SevenZip,
    [version]$OldVersion = '0.9.99', [version]$NewVersion = '1.0.0',
    [string]$PublicUpdateProbeBundle, [switch]$FileWorkerOnly, [string]$OldBundle)
$ErrorActionPreference = 'Stop'
if ($NewVersion -le $OldVersion) { throw 'Upgrade checks require a higher target version.' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$bundlePath = (Resolve-Path -LiteralPath $Bundle).ProviderPath
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../../..')).ProviderPath
$evidence = [IO.Directory]::CreateDirectory((Join-Path $repo ('artifacts/evidence/installer-' + [guid]::NewGuid().ToString('N')))).FullName
$destination = Join-Path $evidence 'Chosen Hoodwin Folder'
$app = $destination
$profile = [IO.Directory]::CreateDirectory((Join-Path $evidence 'synthetic-player/Hoodwin')).FullName
$settings = Join-Path $profile 'settings.json'
$checks = New-Object 'System.Collections.Generic.List[string]'
$bindings = [Reflection.BindingFlags]'Public,NonPublic,Instance,Static'
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
Write-Output "Installer evidence: $evidence"

function Check($ok, [string]$description) {
    if (!$ok) { throw "Failed: $description" }
    $checks.Add($description)
}
function Read-Bundle($version, $source) {
    $record = Get-Content -Raw -Encoding UTF8 (Join-Path $source "$version/build.json") | ConvertFrom-Json
    $setup = Join-Path $source "$version/$($record.installer)"
    Check ((Get-FileHash $setup).Hash -eq $record.sha256) "$version retained EXE digest"
    Check ((Get-Item $setup).Length -eq $record.bytes) "$version retained EXE length"
    Check ((Get-Item $setup).VersionInfo.FileVersion -eq "$version.0") "$version installer version resource"
    $folder = Join-Path $evidence "outer-$version"
    & $SevenZip x '-y' "-o$folder" $setup | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not extract installer.' }
    $worker = Join-Path $folder '$PLUGINSDIR/Hoodwin.Package.exe'
    $entries = @(Get-ChildItem -LiteralPath $folder -Recurse -File)
    $protected = Join-Path $folder '$PLUGINSDIR/Hoodwin.Files.exe'
    $expectedEntries = 5
    if ($record.packagingInputs.path -match '(^|[\\/])DesktopRuntimeCheck\.cs$') {
        $expectedEntries += 3
        foreach ($name in 'Hoodwin.exe','Hoodwin.dll','Hoodwin.runtimeconfig.json') {
            Check (Test-Path -LiteralPath (Join-Path $folder ('$PLUGINSDIR/desktop/' + $name))) "$version framework check includes $name"
        }
    }
    Check ($entries.Count -eq $expectedEntries -and ($entries.Name -contains 'nsDialogs.dll') -and (Test-Path -LiteralPath $worker) -and (Test-Path -LiteralPath $protected) -and
        ($entries.Name -contains 'nsExec.dll') -and ($entries.Name -contains 'System.dll')) "$version outer NSIS inventory"
    $fileWorker = $worker
    if ($record.dotnetRuntime.selfContained) {
        $playerWorker = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($worker))
        Check ($playerWorker.GetManifestResourceNames() -notcontains 'payload') "$version coordinator does not duplicate the application"
        $nested = Join-Path $folder 'helper'
        & $SevenZip x '-y' "-o$nested" $protected | Out-Null
        if ($LASTEXITCODE) { throw 'File helper extraction failed.' }
        $candidates = @(Get-ChildItem -LiteralPath $nested -Recurse -File -Filter 'Hoodwin.Package.exe')
        Check ($candidates.Count -eq 1 -and (Get-FileHash -LiteralPath $candidates[0].FullName).Hash -eq $record.fileWorkerSha256) "$version embedded file worker matches the build"
        $fileWorker = $candidates[0].FullName
    }
    $assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($fileWorker))
    $fileType = $assembly.GetType('Hoodwin.Setup.ProgramFiles',$true)
    $constructor = $fileType.GetConstructor($bindings,$null,[type[]]@([string],[string]),$null)
    $files = $constructor.Invoke([object[]]@([string]$destination,[string]$sid))
    return @{ record=$record; assembly=$assembly; files=$files; type=$fileType; worker=$worker; helper=$protected }
}
function Action($package,[string]$name) {
    if ($name -eq 'Prepare') {
        $stream = $package.assembly.GetManifestResourceStream('payload')
        try {
            $method = $package.type.GetMethod($name,$bindings)
            $arguments = if ($method.GetParameters().Length -eq 1) { ,([object[]]@($stream)) } else { ,([object[]]@($stream,$null)) }
            $method.Invoke($package.files,$arguments)
        }
        finally { $stream.Dispose() }
    } else { $package.type.GetMethod($name,$bindings).Invoke($package.files,@()) }
}
# With an explicitly selected public rehearsal, run the launcher against the installed
# Hoodwin.dll on both sides of replacement. The test host operates on a synthetic player.
function Test-InstalledUpdate($profileAction, $expected) {
    if (!$PublicUpdateProbeBundle) { return }
    $files = 'Hoodwin.Tests.exe','Hoodwin.Tests.dll','Hoodwin.Tests.deps.json','Hoodwin.Tests.runtimeconfig.json'
    $copied = @()
    try {
        foreach ($name in $files) {
            $target = Join-Path $app $name
            [IO.File]::Copy((Join-Path $PublicUpdateProbeBundle $name),$target)
            $copied += $target
        }
        $runner = Join-Path $app 'Hoodwin.Tests.exe'
        $player = Join-Path $evidence 'update-player'
        & $runner probe $profileAction $player
        Check ($LASTEXITCODE -eq 0) "Installed launcher and retained player data ($profileAction)"
        & $runner probe --public-release $player $expected
        Check ($LASTEXITCODE -eq 0) "Installed launcher reports the expected public release ($expected)"
    } finally {
        foreach ($target in $copied) { [IO.File]::Delete($target) }
    }
}
function Validate-Runtime($package) {
    $version = $package.record.version
    foreach ($file in $package.record.payload) {
        $path = Join-Path $app $file.path
        Check ((Get-FileHash -LiteralPath $path).Hash -eq $file.sha256) "$version payload $($file.path)"
    }
    $runtimeFiles = @(Get-ChildItem -LiteralPath $app -Force -Recurse -File | Where-Object {
        $relative = $_.FullName.Substring($app.Length+1)
        $relative -notmatch '^\.hoodwin-(stage|previous)\\' -and $relative -notin '.hoodwin-transaction','player-file.txt'
    })
    Check ($runtimeFiles.Count -eq $package.record.payload.Count + 1) "$version exact installed inventory plus owner marker"
    Check ((Get-Item (Join-Path $app 'Hoodwin.exe')).VersionInfo.FileVersion -eq "$version.0") "$version installed PE version"
    Check (!(Test-Path -LiteralPath (Join-Path $app 'Hoodwin.Identity.msix'))) "$version installed as unpackaged Win32"

}
function Suggest($windows) {
    return $language.Invoke($null,[object[]]@([string]$settings,[string[]]$windows))
}
function Invoke-FileWorker($package, $root, $operation, $decision, $expectedBusyFile, [switch]$ExpectCollision) {
    $name = 'Hoodwin.Setup.' + [guid]::NewGuid().ToString('N')
    $pipe = [IO.Pipes.NamedPipeServerStream]::new($name,[IO.Pipes.PipeDirection]::InOut,1,
        [IO.Pipes.PipeTransmissionMode]::Byte,[IO.Pipes.PipeOptions]::Asynchronous)
    try {
        $wait = $pipe.BeginWaitForConnection($null,$null)
        $process = if ($package.record.dotnetRuntime.selfContained) {
            Start-Process -FilePath $package.helper -ArgumentList @($name,$sid) -WindowStyle Hidden -PassThru
        } else {
            Start-Process -FilePath $package.worker -ArgumentList @('files',$name,$sid) -WindowStyle Hidden -PassThru
        }
        if (!$wait.AsyncWaitHandle.WaitOne(15000)) { throw 'Packaged file worker did not connect.' }
        $pipe.EndWaitForConnection($wait)
        $read = [IO.BinaryReader]::new($pipe,[Text.Encoding]::UTF8,$true)
        $write = [IO.BinaryWriter]::new($pipe,[Text.Encoding]::UTF8,$true)
        $write.Write([string]$root)
        $write.Write([string]$operation)
        $write.Flush()
        $response = $read.ReadString()
        if ($ExpectCollision) {
            Check ($response -ceq 'setup-rejected' -and $read.ReadString() -ceq 'OccupiedFile' -and
                $read.ReadString() -ceq (Join-Path $root 'Hoodwin.exe') -and $process.WaitForExit(15000) -and
                $process.ExitCode -eq 26) 'Silent packaged worker rejects an occupied unmarked destination'
            return
        }
        if ($expectedBusyFile) {
            Check ($response -ceq 'file-in-use' -and $read.ReadString() -ceq $expectedBusyFile) 'Locked file diagnostic names the actual file'
            Check ($process.WaitForExit(15000) -and $process.ExitCode -eq 29) 'Locked file has a dedicated worker exit code'
            return
        }
        Check ($response -eq 'ready') "Child process prepared $operation"
        $write.Write([string]$decision)
        $write.Flush()
        $result = $read.ReadString()
        Check ($result -eq 'done') "Child process acknowledged $decision for $operation ($result)"
        if (!$process.WaitForExit(15000) -or $process.ExitCode -ne 0) { throw 'Packaged worker failed.' }
    } finally { $pipe.Dispose() }
}
function Check-LocalHost($directory, $label) {
    $traceFile = Join-Path $evidence "$label-host.log"
    $empty = [IO.Directory]::CreateDirectory((Join-Path $evidence 'empty-dotnet-root')).FullName
    # Invalid input reaches the production command parser without reading or writing a player profile.
    $start = [Diagnostics.ProcessStartInfo]::new((Join-Path $directory 'Hoodwin.exe'),'--initialize-language invalid-tag')
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.EnvironmentVariables['DOTNET_DISABLE_GUI_ERRORS'] = '1'
    $start.EnvironmentVariables['DOTNET_ROOT_X64'] = $empty
    $start.EnvironmentVariables['DOTNET_ROOT'] = $empty
    $start.EnvironmentVariables['DOTNET_HOST_TRACE'] = '1'
    $start.EnvironmentVariables['DOTNET_HOST_TRACEFILE'] = $traceFile
    $process = [Diagnostics.Process]::Start($start)
    Check ($process.WaitForExit(15000) -and $process.ExitCode -eq 2) "$label apphost reaches language validation with an empty .NET root"
    $trace = [IO.File]::ReadAllText($traceFile)
    Check ($trace.Contains("Invoked apphost [version: $($new.record.dotnetRuntime.appHostVersion) ")) "$label recorded apphost version"
    foreach ($name in 'hostfxr.dll','hostpolicy.dll','coreclr.dll') {
        Check ($trace.Contains("Loaded library from $directory\$name")) "$label loads local $name"
    }
    foreach ($name in 'PresentationFramework.dll','System.Windows.Forms.dll') {
        Check ($trace.Contains("Adding tpa entry: $directory\$name,")) "$label resolves local $name"
    }
}
function Initialize-FromPackage($tag,$exitCode,[switch]$Confirmed,[string]$ExpectedStartup,[string]$Directory=$app) {
    $arguments = @('--initialize-language', $tag)
    if ($Confirmed) { $arguments += '--replace-existing' }
    # Self-contained hostpolicy resolves beside the entry assembly. Never write the real player's settings.
    $entry = Join-Path $Directory 'InstallerLanguageProbe.dll'
    [IO.File]::Copy($probe,$entry)
    try {
        $startup = & dotnet exec --runtimeconfig (Join-Path $Directory 'Hoodwin.runtimeconfig.json') --depsfile (Join-Path $Directory 'Hoodwin.deps.json') $entry (Join-Path $Directory 'Hoodwin.dll') (Join-Path $evidence 'synthetic-player') @arguments
    } finally { [IO.File]::Delete($entry) }
    Check ($LASTEXITCODE -eq $exitCode) "Packaged language command $arguments returned $exitCode"
    if ($ExpectedStartup) { Check ($startup -ceq $ExpectedStartup) "Next startup loads $ExpectedStartup after $arguments" }
}
try {
    $probe = Join-Path $evidence 'InstallerLanguageProbe.dll'
    $sdk = (& dotnet --version).Trim()
    $refs = (Get-ChildItem (Join-Path $env:ProgramFiles 'dotnet/packs/Microsoft.NETCore.App.Ref') -Directory |
        Where-Object Name -like '10.*' | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1).FullName
    $compilerArgs = @((Join-Path $env:ProgramFiles "dotnet/sdk/$sdk/Roslyn/bincore/csc.dll"),'/nologo','/nostdlib+','/target:exe',"/out:$probe")
    foreach ($name in 'System.Runtime','System.Runtime.Loader','System.Console') { $compilerArgs += "/reference:$(Join-Path $refs "ref/net10.0/$name.dll")" }
    & dotnet @compilerArgs (Join-Path $PSScriptRoot 'InstallerLanguageProbe.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Could not compile external initializer probe.' }
    if ($OldBundle) {
        $old = Read-Bundle $OldVersion (Resolve-Path -LiteralPath $OldBundle).Path
        Check (!$old.record.upgradeFixture -and $old.record.version -eq $OldVersion.ToString()) 'Previous release supplied independently'
    } else {
        $old = Read-Bundle $OldVersion $bundlePath
    }
    $new = Read-Bundle $NewVersion $bundlePath
    $language = $new.assembly.GetType('Hoodwin.Setup.Language').GetMethod('Suggest',$bindings)
    $player = $new.assembly.GetType('Hoodwin.Setup.Player')
    $removalType = $new.assembly.GetType('Hoodwin.Setup.ProfileRemoval')
    if ($removalType) {
        $removal = $removalType.GetConstructor($bindings,$null,[type[]]@([string]),$null).Invoke(@([string]$profile))
    }
    function Stage-ProfileRemoval {
        if ($removalType) { $removalType.GetMethod('Stage',$bindings).Invoke($removal,@([string]$destination)) }
        else { $player.GetMethod('RemoveProfile',$bindings).Invoke($null,@([string]$profile)) }
    }
    # Capture the actual command line from the packaged worker without opening the real player's profile.
    $recorder = [IO.Directory]::CreateDirectory((Join-Path $evidence 'language-command')).FullName
    Add-Type -OutputAssembly (Join-Path $recorder 'Hoodwin.exe') -OutputType WindowsApplication -TypeDefinition @'
using System;
using System.IO;
public class LanguageCommandRecorder {
    public static void Main(string[] args) {
        File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "arguments.txt"), args);
    }
}
'@
    foreach ($confirmed in $false,$true) {
        $player.GetMethod('Initialize',$bindings).Invoke($null,[object[]]@($recorder,'tlh',$confirmed))
        $command = [IO.File]::ReadAllLines((Join-Path $recorder 'arguments.txt'))
        $expectedCommand = if ($confirmed) { '--initialize-language tlh --replace-existing' } else { '--initialize-language tlh' }
        Check (($command -join ' ') -ceq $expectedCommand) "Packaged worker launches Hoodwin with $expectedCommand"
    }
    Check ((Suggest @('fr-FR')) -eq 1036) 'Fresh profile uses French Windows preference'
    Check ((Suggest @('fi-FI','uk-UA')) -eq 1058) 'First offered language in the Windows preference list'
    Check ((Suggest @('fi-FI')) -eq 1033) 'Unsupported Windows language falls back to English'
    Check ((Suggest @('zh-CN')) -eq 2052) 'Simplified Chinese Windows region'
    $expected = @{en=1033;es=1034;de=1031;fr=1036;'zh-Hans'=2052;ru=1049;uk=1058;ko=1042;ja=1041;el=1032;tlh=1536}
    foreach ($tag in $expected.Keys) {
        [IO.File]::WriteAllText($settings,('{"UiLanguage":"' + $tag + '","Extra":true}'))
        $before = (Get-FileHash $settings).Hash
        Check ((Suggest @('fr-FR')) -eq $expected[$tag]) "Saved $tag overrides Windows suggestion"
        Check ((Get-FileHash $settings).Hash -eq $before) "Language picker leaves $tag settings byte-identical"
    }
    [IO.File]::WriteAllText($settings,'{broken')
    Check ((Suggest @('de-DE')) -eq 1031) 'Unreadable JSON falls back to Windows'
    [IO.File]::WriteAllText($settings,'{"UiLanguage":"tlh","UseCtrlEnterToSend":true}')
    $before = (Get-FileHash $settings).Hash
    $marker = Join-Path $profile 'browser-profile/local-marker'
    $attachment = Join-Path $profile 'saved-history/feed/attachment.bin'
    foreach ($path in @($marker,$attachment)) {
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $path))
        [IO.File]::WriteAllText($path,'synthetic data')
    }
    [void][IO.Directory]::CreateDirectory($destination)
    $unrelated = Join-Path $destination 'player-file.txt'
    [IO.File]::WriteAllText($unrelated,'keep')
    Action $old Prepare
    Action $old Commit
    Validate-Runtime $old
    $appHost = Start-Process -FilePath (Join-Path $app 'Hoodwin.exe') -ArgumentList '--initialize-language invalid-tag' -WindowStyle Hidden -Wait -PassThru
    Check ($appHost.ExitCode -eq 2) 'The unpackaged Win32 host launches and reaches language argument validation'
    [IO.File]::Delete($settings)
    Initialize-FromPackage 'uk' 0 -Confirmed -ExpectedStartup 'uk'
    Check ((Get-Content -Raw -Encoding UTF8 $settings | ConvertFrom-Json).UiLanguage -eq 'uk') 'Fresh packaged initializer saved the wizard choice'
    Initialize-FromPackage 'invalid-tag' 2
    [IO.File]::WriteAllText($settings,'{ "UiLanguage":"en", "UseCtrlEnterToSend":true, "PlayerValue":42 }')
    Initialize-FromPackage 'tlh' 0 -Confirmed -ExpectedStartup 'tlh'
    $saved = Get-Content -Raw -Encoding UTF8 $settings | ConvertFrom-Json
    Check ($saved.UiLanguage -ceq 'tlh' -and $saved.UseCtrlEnterToSend -and $saved.PlayerValue -eq 42) 'Selecting Klingon replaces retained English and preserves other fields'
    $before = (Get-FileHash $settings).Hash
    Test-InstalledUpdate '--profile-create' $NewVersion.ToString()
    if ($new.record.dotnetRuntime.selfContained) {
        # Exercise the actual coordinator and its helper on a writable destination.
        # The invalid choice rejects initialization before it can touch a real profile.
        $coordinator = [Reflection.Assembly]::LoadFrom($new.worker).GetType('Hoodwin.Setup.Package',$true)
        $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
        try {
            $coordinator.GetMethod('ApplyFiles',$bindings).Invoke($null,@('install',[string]$app,'invalid-tag',$true,$identity,[IntPtr]::Zero,$null))
            throw 'Invalid package language accepted.'
        } catch {
            if ($_.Exception.GetBaseException().Message -ne 'Invalid package language.') { throw }
        }
        finally { $identity.Dispose() }
        $checks.Add('Coordinator reaches language setup through the packaged file helper')
        Validate-Runtime $old
    }
    Action $new Prepare
    Validate-Runtime $new
    if ($new.record.dotnetRuntime.selfContained) {
        [IO.File]::Delete((Join-Path $app 'coreclr.dll'))
        $start = [Diagnostics.ProcessStartInfo]::new((Join-Path $app 'Hoodwin.exe'),'--initialize-language invalid-tag')
        $start.UseShellExecute = $false
        $start.EnvironmentVariables['DOTNET_DISABLE_GUI_ERRORS'] = '1'
        $broken = [Diagnostics.Process]::Start($start)
        Check ($broken.WaitForExit(15000) -and $broken.ExitCode -notin 0,2) 'Incomplete runtime cannot reach the language initializer'
    }
    Action $new Recover
    Validate-Runtime $old
    Check (!(Test-Path -LiteralPath (Join-Path $destination '.hoodwin-transaction'))) 'Interrupted upgrade rolls back to former installed files'
    Action $new Prepare
    Action $new Commit
    Validate-Runtime $new
    if ($new.record.dotnetRuntime.selfContained) {
        Check-LocalHost $app 'setup'
        $archive = Join-Path $bundlePath "$NewVersion/$($new.record.runtimeArchive.name)"
        Check ((Get-FileHash $archive).Hash -eq $new.record.runtimeArchive.sha256) 'ZIP digest before extraction'
        $extracted = Join-Path $evidence 'ZIP download'
        [IO.Compression.ZipFile]::ExtractToDirectory($archive,$extracted)
        Check-LocalHost $extracted 'zip'
        Initialize-FromPackage 'ru' 0 -ExpectedStartup 'tlh' -Directory $extracted
    }
    Initialize-FromPackage 'ru' 0 -ExpectedStartup 'tlh'
    Check ((Get-FileHash $settings).Hash -eq $before) 'An unattended update preserves the retained language and settings bytes'
    Test-InstalledUpdate '--profile-reopen' 'current'
    Initialize-FromPackage 'ru' 0 -Confirmed -ExpectedStartup 'ru'
    $before = (Get-FileHash $settings).Hash
    [IO.File]::Delete((Join-Path $app 'HdrCaptureNative.dll'))
    if ($new.record.dotnetRuntime.selfContained) {
        foreach ($name in 'hostfxr.dll','coreclr.dll','PresentationFramework.dll','ru/PresentationFramework.resources.dll','WebView2Loader.dll','EULA.txt') {
            $path = Join-Path $app $name
            Check (Test-Path -LiteralPath $path) "Repair fixture has $name"
            [IO.File]::Delete($path)
        }
    }
    Action $new Prepare
    Action $new Commit
    Validate-Runtime $new
    Initialize-FromPackage 'ru' 0 -Confirmed -ExpectedStartup 'ru'
    Check ((Get-FileHash $settings).Hash -eq $before) 'Confirming the same language during repair preserves exact settings bytes'
    Initialize-FromPackage 'de' 0 -Confirmed -ExpectedStartup 'de'
    $before = (Get-FileHash $settings).Hash
    Check ((Test-Path $marker) -and (Test-Path $attachment)) 'File update and repair preserve synthetic profile markers'
    Action $new PrepareRemoval
    Action $new Recover
    Validate-Runtime $new
    Action $new PrepareRemoval
    Action $new Commit
    Check (!(Test-Path (Join-Path $app 'Hoodwin.exe')) -and (Get-FileHash $settings).Hash -eq $before) 'Keep removal removes program files and retains profile'
    Action $new Prepare
    Action $new Commit
    Check ((Suggest @('en-US')) -eq 1031) 'Reinstall suggests the previously confirmed German language'
    Initialize-FromPackage 'tlh' 0 -Confirmed -ExpectedStartup 'tlh'
    $saved = Get-Content -Raw -Encoding UTF8 $settings | ConvertFrom-Json
    Check ($saved.UiLanguage -ceq 'tlh' -and $saved.UseCtrlEnterToSend -and $saved.PlayerValue -eq 42) 'Reinstall applies the confirmed language and retains other settings'
    $lease = [IO.File]::Open((Join-Path $profile 'profile.lock'),'OpenOrCreate','ReadWrite','None')
    try {
        $before = (Get-FileHash $settings).Hash
        Initialize-FromPackage 'fr' 1 -Confirmed
        Check ((Get-FileHash $settings).Hash -eq $before) 'Failed language change leaves settings intact'
        $busy = $false
        try { Stage-ProfileRemoval } catch { $busy = $true }
        Check ($busy -and (Test-Path $attachment)) 'Busy owner prevents profile deletion'
    } finally { $lease.Dispose() }
    $external = [IO.Directory]::CreateDirectory((Join-Path $evidence 'external-workspace')).FullName
    $externalFile = Join-Path $external 'sentinel.txt'
    [IO.File]::WriteAllText($externalFile,'keep')
    New-Item -ItemType Junction -Path (Join-Path $profile 'workspace-link') -Target $external | Out-Null
    Stage-ProfileRemoval
    if ($removalType) {
        Initialize-FromPackage 'de' 1 -Confirmed
        Check (!(Test-Path $profile)) 'The packaged initializer leaves a pending profile available for rollback without creating a new root'
    }
    Action $new PrepareRemoval
    Action $new Commit
    if ($removalType -and $removalType.GetMethod('MarkCommitted',$bindings)) {
        $removalType.GetMethod('MarkCommitted',$bindings).Invoke($removal,@())
        $removalType.GetMethod('Finish',$bindings).Invoke($removal,@([string]$destination))
        Check (!$removalType.GetMethod('Load',$bindings).Invoke($removal,@())) 'Profile cleanup leaves no pending removal'
    } elseif ($removalType) {
        $removalType.GetMethod('Complete',$bindings).Invoke($removal,@())
        $removalType.GetMethod('Acknowledge',$bindings).Invoke($removal,@([string]$destination))
    }
    Check (!(Test-Path $profile) -and !(Test-Path (Join-Path $app 'Hoodwin.exe'))) 'Delete removal clears only the synthetic profile and runtime'
    Check ((Get-Content $externalFile) -eq 'keep' -and (Get-Content $unrelated) -eq 'keep') 'External workspace and unrelated install-directory file survive'
    $ipcRoot = Join-Path $evidence 'worker-process'
    Invoke-FileWorker $old $ipcRoot install commit
    Invoke-FileWorker $new $ipcRoot install rollback
    Check ((Get-Item (Join-Path $ipcRoot 'Hoodwin.exe')).VersionInfo.FileVersion -eq "$OldVersion.0") 'Child process restores older runtime after a rejected upgrade'
    Invoke-FileWorker $new $ipcRoot install commit
    Check ((Get-Item (Join-Path $ipcRoot 'Hoodwin.exe')).VersionInfo.FileVersion -eq "$NewVersion.0") 'Child process commits newer runtime'
    $heldFile = 'Hoodwin.dll'
    $lock = [IO.File]::Open((Join-Path $ipcRoot $heldFile),'Open','Read','Read')
    try { Invoke-FileWorker $new $ipcRoot uninstall commit $heldFile } finally { $lock.Dispose() }
    Check (Test-Path (Join-Path $ipcRoot 'Hoodwin.exe')) 'Failed removal restored the executable before retry'
    Invoke-FileWorker $new $ipcRoot uninstall commit
    Check (!(Test-Path -LiteralPath $ipcRoot)) 'Child process removes the empty installation root'
    # A Windows process holding its current directory prevents removal of that directory.
    # The fixture has no desktop link. Only this test process changes its current directory.
    foreach ($openSubdirectory in $false,$true) {
        $heldRoot = Join-Path $evidence "open-directory-$openSubdirectory"
        Invoke-FileWorker $new $heldRoot install commit
        $subdirectory = if ($new.record.dotnetRuntime.selfContained) { 'ru' } else { 'runtimes\win-x64\native' }
        $heldPath = if ($openSubdirectory) { Join-Path $heldRoot $subdirectory } else { $heldRoot }
        $priorDirectory = [Environment]::CurrentDirectory
        try {
            [Environment]::CurrentDirectory = $heldPath
            Invoke-FileWorker $new $heldRoot uninstall commit
            Check (Test-Path -LiteralPath $heldPath -PathType Container) 'An externally held installation directory is retained'
            Check (@(Get-ChildItem -LiteralPath $heldRoot -File -Force -Recurse).Count -eq 0) 'All owned files were removed despite the held directory'
        } finally { [Environment]::CurrentDirectory = $priorDirectory }
    }
    $collision = [IO.Directory]::CreateDirectory((Join-Path $evidence 'occupied destination')).FullName
    $foreign = Join-Path $collision 'Hoodwin.exe'
    [IO.File]::WriteAllText($foreign,'foreign file')
    if ($FileWorkerOnly) {
        Invoke-FileWorker $new $collision install commit -ExpectCollision
        Check (@(Get-ChildItem -Force -LiteralPath $collision).Count -eq 1 -and [IO.File]::ReadAllText($foreign) -ceq 'foreign file') 'Failed synthetic maintenance preserves the foreign executable and cleans its transaction'
    } else {
        $installationRecord = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Hoodwin.ClassicInstallerTest'
        $existingRoot = (Get-ItemProperty -LiteralPath $installationRecord -ErrorAction SilentlyContinue).InstallLocation
        $setup = Join-Path $bundlePath "$NewVersion/$($new.record.installer)"
        $watch = [IO.FileSystemWatcher]::new($collision,'.hoodwin-maintenance.lock')
        $signal = 'Hoodwin-fixture-' + [guid]::NewGuid().ToString('N')
        try {
            Register-ObjectEvent -InputObject $watch -EventName Created -SourceIdentifier $signal
            $watch.EnableRaisingEvents = $true
            # A registered wizard always uses the player's installed folder. Exercise its worker directly in this fixture.
            $process = if ($existingRoot) {
                Start-Process -FilePath $new.worker -ArgumentList ('install "' + $collision + '" en') -WindowStyle Hidden -PassThru
            } else {
                Start-Process -FilePath $setup -ArgumentList ('/S /ACCEPTMICROSOFTTERMS=1 /D=' + $collision) -WindowStyle Hidden -PassThru
            }
            if (!$process.WaitForExit(60000)) { throw 'Silent installer did not return.' }
            $workerStarted = $null -ne (Wait-Event -SourceIdentifier $signal -Timeout 3)
            Check $workerStarted 'Unpackaged installer reaches the file worker at the custom destination'
            Check ($process.ExitCode -ne 0 -and [IO.File]::ReadAllText($foreign) -ceq 'foreign file') 'Failed setup preserves a colliding executable'
            $afterRoot = (Get-ItemProperty -LiteralPath $installationRecord -ErrorAction SilentlyContinue).InstallLocation
            Check (@(Get-ChildItem -Force -LiteralPath $collision).Count -eq 1 -and $afterRoot -eq $existingRoot) 'Rejected setup preserves foreign files and the original registration state'
        } finally { Unregister-Event -SourceIdentifier $signal; $watch.Dispose() }
    }
    if (!$OldBundle -and $new.record.productCommit -ne $old.record.productCommit) { throw 'Upgrade fixture used different product sources.' }
    Write-Output "Passed $($checks.Count) installer checks."
} catch {
    $_.Exception.ToString() | Set-Content -LiteralPath (Join-Path $evidence 'failure.txt')
    throw
} finally {
    [ordered]@{completed=$checks.Count;passed=$checks.ToArray();bundle=$bundlePath;oldBundle=$OldBundle;scope='Extracted NSIS payload and file/profile fixtures'} |
        ConvertTo-Json -Depth 4 | Set-Content -Encoding UTF8 -LiteralPath (Join-Path $evidence 'checks.json')
}
