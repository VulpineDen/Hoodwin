#requires -Version 7.0
<#
.SYNOPSIS
Builds the unsigned Windows x64 Hoodwin installer and ready-to-run ZIP.
.DESCRIPTION
Writes both downloads and their build record under artifacts/installer/<run>/<version>.
Requires the application build toolchain, the .NET Framework 4.8 reference assemblies,
NSIS 3.13 (use -NsisDirectory for a custom location) and the project's populated NuGet cache.
With -Revision the selected commit supplies the application, packaging sources and build scripts.
Omit -Revision for local fixture builds with tracked application edits and working-tree packaging.
Use -IncludeNextPatchFixture to also build a simulated update for installer testing.
.EXAMPLE
pwsh -File scripts/build-installer.ps1
#>
param([string]$Revision = 'HEAD', [switch]$IncludeUpgradeFixture,
    [string]$NsisDirectory, [switch]$IncludeNextPatchFixture, [version[]]$UpgradeFixtureVersion)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$packaging = Join-Path $root 'packaging/windows'
$publisher = 'VulpineDen'
if (!$NsisDirectory) { $NsisDirectory = Join-Path $root '.cache/nsis-toolset/nsis-3.13' }
$makeNsis = Join-Path $NsisDirectory 'makensis.exe'
$framework = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies/Microsoft/Framework/.NETFramework/v4.8'
$nuget = Join-Path $root '.cache/nuget'
function Invoke-Tool($command, [string[]]$arguments) {
    & $command @arguments
    if ($LASTEXITCODE -ne 0) { throw "$([IO.Path]::GetFileName($command)) failed ($LASTEXITCODE)." }
}

$commit = & git -C $root rev-parse --verify --end-of-options "$Revision^{commit}"
if ($LASTEXITCODE -ne 0) { throw 'Unknown product revision.' }
if ($PSBoundParameters.ContainsKey('Revision')) {
    # Older revisions have their own builder, compiler inputs and catalog schema. Run that
    # builder outside the checkout so local SDK and MSBuild overrides cannot affect it.
    $temporaryRoot = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())
    $checkout = Join-Path $temporaryRoot ('hoodwin-release-' + [Guid]::NewGuid().ToString('N'))
    $links = [Collections.Generic.List[string]]::new()
    try {
        Invoke-Tool git @('clone','--quiet','--local','--shared','--no-checkout','--',$root,$checkout)
        Invoke-Tool git @('-C',$checkout,'checkout','--quiet','--detach',$commit)
        foreach ($relative in '.cache/nuget','artifacts/installer') {
            $target = [IO.Directory]::CreateDirectory((Join-Path $root $relative)).FullName
            $link = Join-Path $checkout $relative
            $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($link))
            $null = New-Item -ItemType Junction -Path $link -Target $target -ErrorAction Stop
            $links.Add($link)
        }
        $options = @{} + $PSBoundParameters
        $options.Remove('Revision')
        $options['NsisDirectory'] = (Resolve-Path -LiteralPath $NsisDirectory).Path
        Push-Location -LiteralPath $checkout
        try { & (Join-Path $checkout 'scripts/build-installer.ps1') @options }
        finally { Pop-Location }
        # Retain this run's compiled workers for the external package checks.
        $buildOutput = [IO.Directory]::CreateDirectory((Join-Path $root 'build/installer')).FullName
        $checkoutBuild = Join-Path $checkout 'build/installer'
        foreach ($runDirectory in Get-ChildItem -LiteralPath $checkoutBuild -Directory) {
            $from = (Resolve-Path -LiteralPath $runDirectory.FullName).Path
            $destination = [IO.Path]::GetFullPath((Join-Path $buildOutput $runDirectory.Name))
            if ([IO.Path]::GetDirectoryName($from) -ne [IO.Path]::GetFullPath($checkoutBuild) -or
                [IO.Path]::GetDirectoryName($destination) -ne $buildOutput -or (Test-Path -LiteralPath $destination)) {
                throw "Unexpected packaging output path: $destination"
            }
            Move-Item -LiteralPath $from -Destination $destination -ErrorAction Stop
            $releaseDirectory = Join-Path $root "artifacts/installer/$($runDirectory.Name)"
            Write-Host "Release artifacts: $releaseDirectory"
        }
    } finally {
        # Unlink the shared directories before removing the temporary checkout.
        foreach ($link in $links) { [IO.Directory]::Delete($link) }
        if (Test-Path -LiteralPath $checkout) {
            $resolved = (Resolve-Path -LiteralPath $checkout).Path
            if ([IO.Path]::GetDirectoryName($resolved) -ne $temporaryRoot -or $resolved -ne $checkout) {
                throw "Unexpected packaging checkout: $resolved"
            }
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
    return
}

$run = [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmssZ') + '-' + [Guid]::NewGuid().ToString('N').Substring(0,8)
$scratch = [IO.Directory]::CreateDirectory((Join-Path $root "build/installer/$run")).FullName
$retained = [IO.Directory]::CreateDirectory((Join-Path $root "artifacts/installer/$run")).FullName
function Compile-Worker($output, $inventory, $languages, $payload) {
    $argsCsc = @($compiler,'/nologo','/nostdlib+','/target:winexe','/platform:x64','/optimize+','/deterministic+',
        "/out:$output","/win32icon:$icon","/resource:$inventory,inventory","/resource:$languages,languages",
        "/resource:$(Join-Path $source 'src/Hoodwin/Assets/fox-header-preferences.png'),picker-fox")
    foreach ($assembly in 'mscorlib','System','System.Core','Microsoft.CSharp','System.IO.Compression','System.Drawing','System.Windows.Forms','System.Web.Extensions') {
        $argsCsc += "/reference:$(Join-Path $framework "$assembly.dll")"
    }
    if ($payload) { $argsCsc += "/resource:$payload,payload"; $argsCsc += "/resource:$vcVersionFile,vc-minimum" }
    $argsCsc += (Get-ChildItem -LiteralPath $packaging -Filter '*.cs' | Where-Object Name -ne 'DesktopRuntimeCheck.cs').FullName
    $argsCsc += Join-Path $source 'src/Hoodwin/Application/ProfileTransition.cs'
    Invoke-Tool dotnet $argsCsc

}
function Build-Version($version, $fixture) {
    $work = [IO.Directory]::CreateDirectory((Join-Path $scratch $version)).FullName
    $runtime = Join-Path $work 'publish'
    $out = [IO.Directory]::CreateDirectory((Join-Path $retained $version)).FullName
    Invoke-Tool dotnet @('publish',$project,'-c','Release','--no-restore','--no-self-contained','-o',$runtime,
        "-p:Version=$version","-p:Company=$publisher","-p:HoodwinCaptureToolset=$($captureTools.Path)",'-p:HoodwinX64Package=true','-p:CopyOutputSymbolsToPublishDirectory=false','-p:PublishReferencesDocumentationFiles=false','--nologo')
    Copy-Item -LiteralPath (Join-Path $packaging 'WINDOWS-SETUP.txt') -Destination $runtime
    $inventory = Join-Path $work 'inventory.txt'
    $names = @(Get-ChildItem -Recurse -File -LiteralPath $runtime | ForEach-Object { [IO.Path]::GetRelativePath($runtime,$_.FullName) })
    foreach ($required in 'Hoodwin.exe','Hoodwin.dll','Hoodwin.runtimeconfig.json','Hoodwin.deps.json','HdrCaptureNative.dll','runtimes\win-x64\native\WebView2Loader.dll') {
        if ($names -notcontains $required) { throw "Missing runtime file $required" }
    }
    # Archive the clean publish before NSIS adds the installer-only uninstaller.
    $runtimeArchive = Join-Path $out "Hoodwin-$version-win-x64.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory($runtime,$runtimeArchive,[IO.Compression.CompressionLevel]::Optimal,$false)
    [IO.File]::WriteAllLines($inventory,[string[]]($names + 'Uninstall.exe'))
    $removeWorker = Join-Path $work 'RemoveWorker.exe'
    Compile-Worker $removeWorker $inventory $langFile $null
    $generator = Join-Path $work 'GenerateUninstaller.exe'
    $uninstaller = Join-Path $runtime 'Uninstall.exe'
    $common = @('/INPUTCHARSET','UTF8','/V2',"/DVERSION=$version","/DPUBLISHER=$publisher","/DICON=$icon","/DCATALOG=$catalog")
    $nsi = Join-Path $packaging 'Hoodwin.nsi'
    $protectedNsi = Join-Path $packaging 'ProtectedFiles.nsi'
    $protectedRemove = Join-Path $work 'ProtectedRemove.exe'
    Invoke-Tool $makeNsis ($common + @("/DOUTPUT=$protectedRemove","/DWORKER=$removeWorker",$protectedNsi))

    Invoke-Tool $makeNsis ($common + @('/DGENERATOR',"/DUNINSTALLER=$uninstaller","/DOUTPUT=$generator","/DWORKER=$removeWorker","/DPROTECTED_WORKER=$protectedRemove",$nsi))
    $generatorProcess = Start-Process -FilePath $generator -ArgumentList '/S' -Wait -PassThru -WindowStyle Hidden
    if ($generatorProcess.ExitCode -ne 0 -or !(Test-Path -LiteralPath $uninstaller)) { throw 'Could not produce NSIS uninstaller.' }

    $payload = Join-Path $work 'payload.zip'
    [IO.Compression.ZipFile]::CreateFromDirectory($runtime,$payload,[IO.Compression.CompressionLevel]::Optimal,$false)
    $installWorker = Join-Path $work 'InstallWorker.exe'
    Compile-Worker $installWorker $inventory $langFile $payload
    $installer = Join-Path $out "Hoodwin-$version-win-x64-setup.exe"
    $protectedInstall = Join-Path $work 'ProtectedInstall.exe'
    Invoke-Tool $makeNsis ($common + @("/DOUTPUT=$protectedInstall","/DWORKER=$installWorker",$protectedNsi))

    $runtimeKiB = [math]::Ceiling((Get-ChildItem -Recurse -File -LiteralPath $runtime | Measure-Object Length -Sum).Sum / 1KB)
    Invoke-Tool $makeNsis ($common + @("/DRUNTIME_KIB=$runtimeKiB","/DRUNTIME=$runtime","/DDESKTOP_CHECK=$desktopCheck","/DOUTPUT=$installer","/DWORKER=$installWorker","/DPROTECTED_WORKER=$protectedInstall",$nsi))

    $files = Get-ChildItem -Recurse -File -LiteralPath $runtime | ForEach-Object {
        [ordered]@{path=[IO.Path]::GetRelativePath($runtime,$_.FullName);sha256=(Get-FileHash -LiteralPath $_.FullName).Hash;bytes=$_.Length}
    }
    [ordered]@{ version=$version;productCommit=$commit;publisher=$publisher;upgradeFixture=$fixture;profile='unsigned NSIS, unpackaged Win32';
        installer=[IO.Path]::GetFileName($installer);sha256=(Get-FileHash -LiteralPath $installer).Hash;
        bytes=(Get-Item -LiteralPath $installer).Length;
        runtimeArchive=[ordered]@{name=[IO.Path]::GetFileName($runtimeArchive);sha256=(Get-FileHash -LiteralPath $runtimeArchive).Hash;bytes=(Get-Item -LiteralPath $runtimeArchive).Length};
        nsis=$nsisVersion;dotnetSdk=$dotnetVersion;windows=[Environment]::OSVersion.VersionString;
        captureToolset=$captureTools.Version;minimumVcRuntimeX64=$captureTools.MinimumRuntime;
        productPatchSha256=$productPatchSha256;packagingInputs=$inputs;payload=$files } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $out 'build.json') -Encoding utf8
    Write-Host "Built $installer"
    Write-Host "Built $runtimeArchive"
}

$nsisVersion = (& $makeNsis /VERSION | Out-String).Trim()
if ($nsisVersion -notmatch '^v?3\.13$') { throw "Expected NSIS 3.13. Found $nsisVersion" }
$dotnetVersion = (& dotnet --version).Trim()
$compiler = Join-Path $env:ProgramFiles "dotnet/sdk/$dotnetVersion/Roslyn/bincore/csc.dll"
$captureTools = & (Join-Path $PSScriptRoot 'build-capture.ps1') -DescribeToolset
$vcVersionFile = Join-Path $scratch 'vc-minimum.txt'
[IO.File]::WriteAllText($vcVersionFile,$captureTools.MinimumRuntime)
$desktopCheck = Join-Path $scratch 'DesktopRuntimeCheck.dll'
Invoke-Tool dotnet @($compiler,'/nologo','/nostdlib+','/target:exe','/platform:x64','/optimize+','/deterministic+',
    "/reference:$(Join-Path $framework 'mscorlib.dll')","/out:$desktopCheck",(Join-Path $packaging 'DesktopRuntimeCheck.cs'))
$snapshot = Join-Path $retained 'product-source.zip'
Invoke-Tool git @('-C',$root,'archive','--format=zip',"-o",$snapshot,$commit)
$source = Join-Path $scratch 'source'
[IO.Compression.ZipFile]::ExtractToDirectory($snapshot,$source)
$productPatchSha256 = $null
$patch = Join-Path $retained 'product-changes.patch'
Invoke-Tool git @('-C',$root,'diff','--binary','--no-ext-diff','--no-renames',"--output=$patch",$commit,'--',
    'src/Hoodwin','scripts/build-capture.ps1','LICENSE','THIRD-PARTY-NOTICES.md')
if ((Get-Item -LiteralPath $patch).Length) {
    # Match the archived Git blobs, including the original bytes of license documents.
    Invoke-Tool git @('-c','core.autocrlf=false','-c','core.eol=lf','-C',$source,"--work-tree=$source",
        'apply','--whitespace=nowarn',$patch)
    $productPatchSha256 = (Get-FileHash -LiteralPath $patch).Hash
}
$project = Join-Path $source 'src/Hoodwin/Hoodwin.csproj'
$productVersion = ([xml](Get-Content -Raw -LiteralPath $project)).Project.PropertyGroup.Version
foreach ($fixture in $UpgradeFixtureVersion) {
    if ($fixture -le [version]$productVersion -or $fixture.Build -lt 0 -or $fixture.Revision -ge 0 -or
        [Math]::Max([Math]::Max($fixture.Major, $fixture.Minor), $fixture.Build) -gt [uint16]::MaxValue) {
        throw 'The test upgrade requires a higher three-part Windows product version.'
    }
}
$icon = Join-Path $source 'src/Hoodwin/Assets/Hoodwin.ico'
Invoke-Tool dotnet @('restore',$project,'--packages',$nuget,'--source',$nuget,'-p:NuGetAudit=false','--nologo')
$inputs = @(Get-ChildItem -LiteralPath $packaging -File) + @(Get-Item -LiteralPath $PSCommandPath,(Join-Path $PSScriptRoot 'build-capture.ps1')) | ForEach-Object {
    [ordered]@{path=[IO.Path]::GetRelativePath($root,$_.FullName);sha256=(Get-FileHash -LiteralPath $_.FullName).Hash}
}
$packagingSnapshot = [IO.Compression.ZipFile]::Open((Join-Path $retained 'installer-source.zip'),'Create')
try {
    foreach ($inputFile in $inputs) {
        $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($packagingSnapshot,(Join-Path $root $inputFile.path),$inputFile.path.Replace('\','/'))
    }
} finally { $packagingSnapshot.Dispose() }
$langFile = Join-Path $scratch 'languages.txt'
$catalog = Join-Path $scratch 'catalog.nsh'
$klingon = [IO.Directory]::CreateDirectory((Join-Path $scratch 'klingon')).FullName
foreach ($extension in 'nlf','nsh') {
    $name = "Klingon.$extension"
    [IO.File]::WriteAllText((Join-Path $klingon $name),[IO.File]::ReadAllText((Join-Path $packaging $name)),[Text.UTF8Encoding]::new($true))
}
$nsisLines = [Collections.Generic.List[string]]::new()
$catalogSource = Join-Path $packaging 'languages.txt'
$lines = [IO.File]::ReadAllLines($catalogSource)
$columns = $lines[0].TrimStart('#').Split('|')
$nsisKeys = 'LanguageTag','Keep','DeleteData','SharedData','Prerequisite','Failure','CloseApp','Repair','UpdateApp',
    'LaunchHoodwin','DesktopShortcut','LaunchFailed','StartAsPlayer','RemovalSession','FileBusy','ManualExit','WindowsRequired','ProfileCleanupPending'
foreach ($line in $lines | Select-Object -Skip 1) {
    if (!$line -or $line.StartsWith('#')) { continue }
    $values = $line.Split('|')
    if ($values.Count -ne $columns.Count) { throw "Invalid language row $line" }
    $row = @{}
    for ($i = 0; $i -lt $columns.Count; $i++) { $row.Add($columns[$i], $values[$i]) }
    if ($row.NsisName -eq 'Klingon') {
        $nsisLines.Add("!insertmacro MUI_LANGUAGEEX `"$klingon`" Klingon")
    } else { $nsisLines.Add("!insertmacro MUI_LANGUAGE $($row.NsisName)") }
    foreach ($key in $nsisKeys) {
        if (!$row[$key]) { throw "Missing $key in $($row.LanguageTag)" }
        $nsisLines.Add(('LangString {0} {1} "{2}"' -f $key,$row.LangId,$row[$key]))
    }
}
[IO.File]::Copy($catalogSource, $langFile)
[IO.File]::WriteAllLines($catalog,$nsisLines,[Text.UTF8Encoding]::new($true))
if ($IncludeUpgradeFixture) { Build-Version '0.9.99' $true }
Build-Version $productVersion $false
if ($IncludeNextPatchFixture -and !$UpgradeFixtureVersion) {
    $current = [version]$productVersion
    $UpgradeFixtureVersion = [version]::new($current.Major, $current.Minor, $current.Build + 1)
}
foreach ($fixture in ($UpgradeFixtureVersion | Sort-Object -Unique)) { Build-Version $fixture.ToString() $true }
