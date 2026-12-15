#requires -Version 7.0
param([Parameter(Mandatory)][string]$Bundle,[Parameter(Mandatory)][string]$BuildDirectory,
    [version[]]$Versions = @('0.9.99','1.0.0'))
$ErrorActionPreference = 'Stop'
$bundlePath = (Resolve-Path -LiteralPath $Bundle).ProviderPath
$work = (Resolve-Path -LiteralPath $BuildDirectory).ProviderPath
$checks = [Collections.Generic.List[string]]::new()
$findings = [Collections.Generic.List[object]]::new()
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../../..')).ProviderPath
function Check-UnsignedPe($path) {
    $bytes = [IO.File]::ReadAllBytes($path)
    $header = [BitConverter]::ToInt32($bytes,60) + 24
    $directories = switch ([BitConverter]::ToUInt16($bytes,$header)) { 267 {96} 523 {112} default {throw "Unknown PE type: $path"} }
    $securityDirectory = $header + $directories + 32
    if ([BitConverter]::ToInt64($bytes,$securityDirectory) -ne 0) { throw "Unexpected embedded signature: $path" }
    $checks.Add("$version unsigned PE: $([IO.Path]::GetFileName($path))")
}
function EntryBytes($archive,$name) {
    $stream = $archive.GetEntry($name).Open()
    $bytes = [IO.MemoryStream]::new()
    try { $stream.CopyTo($bytes); return ,$bytes.ToArray() } finally { $bytes.Dispose(); $stream.Dispose() }
}
function Check-LicenseFiles($source, $zip) {
    $required = @('LICENSE', 'THIRD-PARTY-NOTICES.md')
    foreach ($entry in $zip.Entries) {
        if ($entry.FullName -match '(^|/)licen[cs]es/|(^|/)[^/]*(licen[cs]e|notice|copying|copyright)[^/]*$' -and
            $entry.FullName -cnotin $required) { throw "Unexpected ZIP license document: $($entry.FullName)" }
    }
    foreach ($name in $required) {
        $original = Get-FileHash -LiteralPath (Join-Path $source $name)
        if (!$zip.GetEntry($name)) { throw "Missing required ZIP document: $name" }
        $shipped = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData((EntryBytes $zip $name)))
        if ($original.Hash -ne $shipped) { throw "License material differs from source: $name" }
    }
}
function Check-DesktopRuntime($record, $publish) {
    $runtime = $record.dotnetRuntime
    $expected = @{}
    $notices = (Get-Content -Raw -LiteralPath (Join-Path $publish 'THIRD-PARTY-NOTICES.md')) -replace '\s+',' '
    # The Desktop implementations replace Core facades with the same destination name.
    foreach ($id in 'Microsoft.NETCore.App.Runtime.win-x64','Microsoft.WindowsDesktop.App.Runtime.win-x64') {
        $pack = @($runtime.packs | Where-Object id -eq $id)
        if ($pack.Count -ne 1 -or $pack[0].version -ne $runtime.appHostVersion) { throw "Unexpected runtime pack: $id" }
        $patch = $pack[0].version
        $path = Join-Path $repo ".cache/nuget/$id/$patch/$id.$patch.nupkg"
        if ((Get-FileHash -LiteralPath $path).Hash -ne $pack[0].sha256) { throw "Runtime package changed: $id" }
        $archive = [IO.Compression.ZipFile]::OpenRead($path)
        try {
            [xml]$list = [Text.Encoding]::UTF8.GetString((EntryBytes $archive 'data/RuntimeList.xml'))
            foreach ($item in $list.FileList.File) {
                $name = [IO.Path]::GetFileName($item.Path)
                if ($item.Culture) { $name = Join-Path $item.Culture $name }
                $expected[$name] = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData((EntryBytes $archive $item.Path)))
            }
            foreach ($document in $archive.Entries.FullName -match '^(LICENSE(\.TXT)?|THIRD-PARTY-NOTICES\.TXT)$') {
                $text = [Text.Encoding]::UTF8.GetString((EntryBytes $archive $document)).TrimStart([char]0xfeff).Trim()
                if (!$notices.Contains(($text -replace '\s+',' '))) { throw "Missing $id/$document in notices" }
            }
        } finally { $archive.Dispose() }
    }
    $hashes = @{}
    foreach ($file in $record.payload) { $hashes[$file.path] = $file.sha256 }
    foreach ($name in $expected.Keys) {
        if ($hashes[$name] -ne $expected[$name]) { throw "Runtime file differs from its pack: $name" }
    }
    $checks.Add("$version $($expected.Count) runtime assets and pack notices match upstream")
    $tools = & (Join-Path $repo 'scripts/build-capture.ps1') -DescribeToolset
    $dumpbin = Join-Path $tools.Path 'bin/Hostx64/x64/dumpbin.exe'
    $images = @((Get-ChildItem -LiteralPath $publish -File -Recurse | Where-Object Extension -in '.dll','.exe').FullName)
    $images += $setup
    foreach ($helper in 'InstallWorker','RemoveWorker','ProtectedInstall','ProtectedRemove') {
        $images += Join-Path $work "$version/$helper.exe"
    }
    # Keep each dumpbin command below the Windows command line length limit.
    $imports = for ($offset = 0; $offset -lt $images.Count; $offset += 50) {
        $batch = $images[$offset..([Math]::Min($offset + 49, $images.Count - 1))]
        $dump = & $dumpbin /nologo /dependents @batch
        if ($LASTEXITCODE -or ($dump -match '^Dump of file ').Count -ne $batch.Count) { throw 'Incomplete dependency scan.' }
        $dump -match '^\s+(msvcp|msvcr|vcruntime|vccorlib|concrt|vcomp)14\d\w*\.dll\s*$' | ForEach-Object { $_.Trim() }
    }
    $system = @($imports | Where-Object { $_ -ne 'vcruntime140_cor3.dll' })
    if ($system.Count) { throw "System VC++ imports: $($system -join ', ')" }
    $checks.Add("$version $($images.Count) PE files without direct or delayed system VC++ v14 imports")
}
foreach ($version in $Versions) {
    $record = Get-Content -Raw -LiteralPath (Join-Path $bundlePath "$version/build.json") | ConvertFrom-Json
    $setup = Join-Path $bundlePath "$version/$($record.installer)"
    if ((Get-FileHash $setup).Hash -ne $record.sha256) { throw 'Final installer hash mismatch.' }
    Check-UnsignedPe $setup
    foreach ($name in 'InstallWorker.exe','RemoveWorker.exe','ProtectedInstall.exe','ProtectedRemove.exe','publish/Uninstall.exe','publish/Hoodwin.exe','publish/HdrCaptureNative.dll') {
        Check-UnsignedPe (Join-Path $work "$version/$name")
    }
    if (@($record.payload | Where-Object path -match '\.(msix|appx|cer|pfx)$').Count) { throw 'Unexpected identity package or installer certificate.' }
    $hostPath = Join-Path $work "$version/publish/Hoodwin.exe"
    foreach ($file in $setup,$hostPath,(Join-Path $work "$version/publish/Uninstall.exe")) {
        if ([Diagnostics.FileVersionInfo]::GetVersionInfo($file).CompanyName -cne 'VulpineDen') {
            throw "Incorrect company in version resource: $file"
        }
        $checks.Add("$version VulpineDen company: $([IO.Path]::GetFileName($file))")
    }
    $mt = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits/10/bin/10.0.26100.0/x64/mt.exe'
    $manifestPath = Join-Path $work "$version/verified-host.manifest"
    & $mt '-nologo' "-inputresource:$hostPath;#1" "-out:$manifestPath"
    if ($LASTEXITCODE -ne 0) { throw 'Could not extract application manifest.' }
    [xml]$manifest = Get-Content -Raw -LiteralPath $manifestPath
    if ($manifest.SelectSingleNode('//*[namespace-uri()="urn:schemas-microsoft-com:msix.v1"]')) { throw 'Unexpected MSIX identity in the host manifest.' }
    $checks.Add("$version unpackaged host manifest and payload inventory")
    $deps = Get-Content -Raw -LiteralPath (Join-Path $work "$version/publish/Hoodwin.deps.json") | ConvertFrom-Json -AsHashtable
    foreach ($file in $record.payload) {
        $path = Join-Path $work "$version/publish/$($file.path)"
        if ((Get-FileHash -LiteralPath $path).Hash -ne $file.sha256) { throw "Payload mismatch: $($file.path)" }
        $data = [IO.File]::ReadAllBytes($path)
        $pattern = '(?i)[a-z]:[\\/]+users[\\/]+[\w.-]+[\\/]|-----BEGIN (RSA |EC |OPENSSH )?PRIVATE KEY-----|gh[pousr]_[A-Za-z0-9]{25,}'
        $ascii = [Text.Encoding]::ASCII.GetString($data)
        if ($ascii -match $pattern -or [Text.Encoding]::Unicode.GetString($data) -match $pattern) {
            $origin = $null
            foreach ($target in $deps.targets.Values) {
                foreach ($id in $target.Keys) {
                    if ($deps.libraries[$id].type -ne 'package') { continue }
                    foreach ($entry in $target[$id].runtime.Keys) {
                        if ([IO.Path]::GetFileName($entry) -ne $file.path) { continue }
                        $parts = $deps.libraries[$id].path.Split('/')
                        $nupkg = Join-Path $repo ".cache/nuget/$($parts[0])/$($parts[1])/$($parts[0]).$($parts[1]).nupkg"
                        $upstream = [IO.Compression.ZipFile]::OpenRead($nupkg)
                        try {
                            $original = EntryBytes $upstream $entry
                            if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($original)) -eq $file.sha256) { $origin = "$id/$entry" }
                        } finally { $upstream.Dispose() }
                    }
                }
            }
            $classification = 'unclassified match'
            if ($origin -and $ascii -match '(?i)[a-z]:\\users\\[^\x00\r\n]+?\.pdb\x00' -and
                $ascii -notmatch '-----BEGIN (RSA |EC |OPENSSH )?PRIVATE KEY-----|gh[pousr]_[A-Za-z0-9]{25,}') {
                $classification = 'upstream absolute PDB path'
            }
            $findings.Add([ordered]@{version=$version;file=$file.path;match=$classification;byteIdenticalNuGetEntry=$origin})
        }
    }
    $checks.Add("$version payload digests")
    if ($record.captureRuntime -or [version]$version -ge [version]'1.0.2') {
        $publish = Join-Path $work "$version/publish"
        $capture = & (Join-Path $PSScriptRoot 'Check-NativeCapture.ps1') -Path (Join-Path $publish 'HdrCaptureNative.dll')
        $capture | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $bundlePath "$version/native-capture.json") -Encoding utf8
        $checks.Add("$version x64 capture exports and Windows-only imports")
        $instructions = Get-Content -Raw -LiteralPath (Join-Path $publish 'WINDOWS-SETUP.txt')
        if ($instructions -match '(Visual C|VC)\+\+|vc_redist') { throw 'Offline instructions still require VC++.' }
        $checks.Add("$version offline guide has no VC++ prerequisite")
        if ($record.dotnetRuntime.selfContained) { Check-DesktopRuntime $record $publish }
    }
    $zipName = "Hoodwin-$version-win-x64.zip"
    $zipPath = Join-Path $bundlePath "$version/$zipName"
    $hasProjectLicense = Test-Path -LiteralPath (Join-Path $work 'source/LICENSE')
    if ($record.runtimeArchive -or $hasProjectLicense -or (Test-Path -LiteralPath $zipPath)) {
        if ($record.runtimeArchive -and ($record.runtimeArchive.name -cne $zipName -or
            (Get-Item -LiteralPath $zipPath).Length -ne $record.runtimeArchive.bytes -or
            (Get-FileHash -LiteralPath $zipPath).Hash -ne $record.runtimeArchive.sha256)) {
            throw 'Runtime archive differs from its build record.'
        }
        $expected = @($record.payload | Where-Object path -ne 'Uninstall.exe')
        $zip = [IO.Compression.ZipFile]::OpenRead($zipPath)
        try {
            if ($zip.Entries.Count -ne $expected.Count) { throw 'Unexpected runtime ZIP inventory.' }
            if ($hasProjectLicense) {
                Check-LicenseFiles (Join-Path $work 'source') $zip
                $checks.Add("$version runtime ZIP contains the two source license documents")
            }
            if ($record.dotnetRuntime.selfContained) {
                $source = [IO.Compression.ZipFile]::OpenRead((Join-Path $bundlePath 'installer-source.zip'))
                try { $terms = EntryBytes $source 'packaging/windows/EULA.txt' }
                finally { $source.Dispose() }
                if (![Linq.Enumerable]::SequenceEqual($terms,(EntryBytes $zip 'EULA.txt')) -or
                    [Text.Encoding]::UTF8.GetString($terms) -cne [IO.File]::ReadAllText((Join-Path $work 'terms.txt'))) {
                    throw 'Microsoft terms differ between source, wizard input and ZIP.'
                }
                $checks.Add("$version matching Microsoft terms in the wizard input and ZIP")
            }
            foreach ($file in $expected) {
                $entry = $zip.GetEntry($file.path.Replace('\','/'))
                if (!$entry -or $entry.Length -ne $file.bytes) { throw "Missing or incomplete ZIP entry: $($file.path)" }
                $stream = $entry.Open()
                try { $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
                finally { $stream.Dispose() }
                if ($hash -ne $file.sha256) { throw "ZIP entry differs from installer runtime: $($file.path)" }
            }
        } finally { $zip.Dispose() }
        $checks.Add("$version ZIP contains the exact application payload with Hoodwin.exe at the root")
    }
}
[ordered]@{passed=$checks;scope='Unsigned installer, Win32 manifests and retained payload hashes.'} |
    ConvertTo-Json | Set-Content -LiteralPath (Join-Path $bundlePath 'integrity-check.json') -Encoding utf8
"Passed $($checks.Count) integrity checks."
[ordered]@{scope='Pattern scan of the retained payload. Upstream paths require a release disposition.';findings=$findings} |
    ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $bundlePath 'payload-privacy.json') -Encoding utf8
if ($findings.Count) { Write-Warning "$($findings.Count) distribution findings in the checked payloads. See payload-privacy.json." }
if (@($findings | Where-Object match -eq 'unclassified match').Count) { throw 'Unclassified private-data match.' }
