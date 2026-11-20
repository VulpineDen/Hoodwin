param([switch]$NoRestore)
$ErrorActionPreference = 'Stop'
$gameFoxRoot = Split-Path -Parent $PSScriptRoot
$project = Join-Path $gameFoxRoot 'src/GameFox/GameFox.csproj'
$app = Join-Path $gameFoxRoot 'artifacts/app'
$private = Join-Path $app 'private'
$legacyPrivate = Join-Path $gameFoxRoot 'artifacts/private'
$build = Join-Path $gameFoxRoot 'build/app'
$work = Join-Path $build 'release-update'
$candidate = Join-Path $work 'candidate'
$previous = Join-Path $work 'previous'
$pending = Join-Path $work 'pending.json'

function Assert-OrdinaryPath($path) {
    if ((Test-Path -LiteralPath $path) -and
        ((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Cannot update a linked build or application path: $path"
    }
}

# Old bin/ and runtimes/ may be retired only if all their contents are build outputs.
function Assert-RuntimeEntry($entry, $relative) {
    Assert-OrdinaryPath $entry.FullName
    if ($entry.PSIsContainer) {
        if ($relative -and ![IO.Directory]::Exists((Join-Path $candidate $relative))) {
            throw "Unexpected directory in the old runtime, preserved at $($entry.FullName)"
        }
        foreach ($child in Get-ChildItem -Force -LiteralPath $entry.FullName) {
            Assert-RuntimeEntry $child ([IO.Path]::Combine($relative, $child.Name))
        }
    } elseif (![IO.File]::Exists((Join-Path $candidate $relative)) -and $relative -notin $obsolete) {
        throw "Unexpected file in the old runtime, preserved at $($entry.FullName)"
    }
}

function Move-RuntimeEntry($from, $to, [string]$name) {
    if (!$name -or $name -in '.', '..', 'private' -or [IO.Path]::GetFileName($name) -cne $name) {
        throw "Invalid runtime entry: $name"
    }
    $source = Join-Path $from $name
    $destination = Join-Path $to $name
    if ([IO.Directory]::Exists($source)) { [IO.Directory]::Move($source, $destination) }
    else { [IO.File]::Move($source, $destination) }
}

function Assert-AppStopped {
    $running = Get-Process -Name GameFox,GameFox.Transport.Poc -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and $_.Path.StartsWith("$app\", [StringComparison]::OrdinalIgnoreCase) }
    if ($running) { throw 'Exit GameFox from the tray and run the build again.' }
}

function Restore-PreviousRuntime {
    $transaction = Get-Content -LiteralPath $pending -Raw -Encoding UTF8 | ConvertFrom-Json
    # A missing candidate entry has been renamed into app/. The inverse renames are retryable.
    foreach ($name in $transaction.rollbackOrder) {
        if (!(Test-Path -LiteralPath (Join-Path $candidate $name))) { Move-RuntimeEntry $app $candidate $name }
    }
    if ($transaction.migrate -and ![IO.Directory]::Exists($legacyPrivate)) {
        [IO.Directory]::Move($private, $legacyPrivate)
    }
    foreach ($entry in Get-ChildItem -LiteralPath $previous -Force | Sort-Object { $_.Extension -eq '.exe' }) {
        Move-RuntimeEntry $previous $app $entry.Name
    }
    [IO.File]::Delete($pending)
}

function Remove-ReleaseScratch {
    if ([IO.Directory]::Exists($work)) {
        $scratch = (Resolve-Path -LiteralPath $work).ProviderPath
        if ($scratch -ne (Join-Path (Resolve-Path -LiteralPath $build).ProviderPath 'release-update')) {
            throw "Unexpected release scratch path: $scratch"
        }
        [IO.Directory]::Delete($scratch, $true)
    }
}

foreach ($path in @((Split-Path $app), $app, $private, $legacyPrivate, (Split-Path $build), $build,
        (Join-Path $build 'release.lock'), $work, $previous, $candidate, $pending)) {
    Assert-OrdinaryPath $path
}
[IO.Directory]::CreateDirectory($build) | Out-Null
$lock = [IO.File]::Open((Join-Path $build 'release.lock'), 'OpenOrCreate', 'Write', 'None')
try {
    if ((Test-Path -LiteralPath $legacyPrivate) -and (Test-Path -LiteralPath $private)) {
        throw "Profile conflict: both $legacyPrivate and $private exist. Both have been preserved."
    }
    if ([IO.File]::Exists($pending)) {
        Assert-AppStopped
        Restore-PreviousRuntime
    }
    Remove-ReleaseScratch
    $argsPublish = @('publish', $project, '-c', 'Release', '--no-self-contained', '-o', $candidate,
        '--nologo', '-p:CopyOutputSymbolsToPublishDirectory=false', '-p:PublishReferencesDocumentationFiles=false')
    if ($NoRestore) { $argsPublish += '--no-restore' }
    & dotnet @argsPublish
    if ($LASTEXITCODE -ne 0) { throw 'GameFox publish failed.' }
    foreach ($name in 'GameFox.exe','GameFox.dll','GameFox.deps.json','GameFox.runtimeconfig.json',
            'HdrCaptureNative.dll','runtimes/win-x64/native/WebView2Loader.dll') {
        if (![IO.File]::Exists((Join-Path $candidate $name))) { throw "Missing published file: $name" }
    }

    Assert-AppStopped

    $obsolete = @('ChatAdapter.js', 'InspectPage.js', 'SetupAdapter.js', 'ServiceAdapter.js',
        'GameFox.pdb', 'GameFox.Transport.Poc.exe', 'GameFox.Transport.Poc.dll', 'GameFox.Transport.Poc.pdb',
        'GameFox.Transport.Poc.deps.json', 'GameFox.Transport.Poc.runtimeconfig.json',
        'Microsoft.Web.WebView2.Core.xml', 'Microsoft.Web.WebView2.WinForms.xml',
        'Capture.obj', 'HdrCaptureNative.exp', 'HdrCaptureNative.lib')
    # Remove the old entry point first. Expose the new one only after its data and dependencies are ready.
    $dependencies = @((Get-ChildItem -Force -LiteralPath $candidate).Name | Where-Object { $_ -ne 'GameFox.exe' })
    if ('private' -in $dependencies -or 'bin' -in $dependencies) { throw 'Unexpected data directory in publish output.' }
    $oldNames = @('GameFox.exe', 'bin') + $dependencies + $obsolete
    foreach ($name in $oldNames) {
        $path = Join-Path $app $name
        if (Test-Path -LiteralPath $path) {
            $relative = if ($name -eq 'bin') { '' } else { $name }
            Assert-RuntimeEntry (Get-Item -Force -LiteralPath $path) $relative
        }
    }

    [IO.Directory]::CreateDirectory($app) | Out-Null
    [IO.Directory]::CreateDirectory($previous) | Out-Null
    $migrate = [IO.Directory]::Exists($legacyPrivate)
    $transaction = @{ rollbackOrder = @('GameFox.exe') + $dependencies; migrate = $migrate }
    [IO.File]::WriteAllText("$pending.tmp", ($transaction | ConvertTo-Json))
    [IO.File]::Move("$pending.tmp", $pending)
    try {
        foreach ($name in $oldNames) {
            $path = Join-Path $app $name
            if (Test-Path -LiteralPath $path) {
                Move-RuntimeEntry $app $previous $name
            }
        }
        if ($migrate) {
            [IO.Directory]::Move($legacyPrivate, $private)
        } else {
            [IO.Directory]::CreateDirectory($private) | Out-Null
        }
        foreach ($name in ($dependencies + 'GameFox.exe')) {
            Move-RuntimeEntry $candidate $app $name
        }
        [IO.File]::Delete($pending)
    } catch {
        Restore-PreviousRuntime
        throw
    }
    Write-Host "GameFox is ready: $(Join-Path $app 'GameFox.exe')"
} finally {
    try {
        if ([IO.File]::Exists($pending)) { Write-Warning "Rerun the build to finish rollback from $previous" }
        else { Remove-ReleaseScratch }
    } finally { $lock.Dispose() }
}
