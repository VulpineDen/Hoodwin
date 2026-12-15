#requires -Version 7.0
param([Parameter(Mandatory)][string]$Path)
$ErrorActionPreference = 'Stop'
$dll = (Resolve-Path -LiteralPath $Path).ProviderPath
$tools = & (Join-Path $PSScriptRoot '../../../scripts/build-capture.ps1') -DescribeToolset
$dumpbin = Join-Path $tools.Path 'bin/Hostx64/x64/dumpbin.exe'
$dump = & $dumpbin /nologo /headers /dependents /exports $dll
if ($LASTEXITCODE -ne 0 -or !($dump -match '^\s*8664\s+.*\(x64\)')) { throw "Expected an x64 PE file: $dll" }

# Include delay-loaded dependencies. A development PC with VC++ installed can mask a bad build.
$dependencies = @($dump -match '^\s+\S+\.dll\s*$' | ForEach-Object { $_.Trim() })
$windows = 'd3d11.dll','dxgi.dll','user32.dll','d2d1.dll','dwmapi.dll','kernel32.dll','oleaut32.dll'
$unexpected = @($dependencies | Where-Object { $_ -notin $windows -and $_ -notmatch '^api-ms-win-core-winrt-(error-)?l\d+-\d+-\d+\.dll$' })
if (!$dependencies.Count -or $unexpected.Count) { throw "Unexpected capture imports: $($unexpected -join ', ')" }

$exports = @(foreach ($line in $dump) {
    if ($line -match '^\s+(\d+)\s+[0-9A-F]+\s+[0-9A-F]{8}\s+(\S+)\s*$') { "$($Matches[1]) $($Matches[2])" }
})
$expected = '1 CaptureWindow','2 ProbeCapture','3 ProbeInfo','4 ProbeWindowsToneMap'
if (($exports -join ',') -cne ($expected -join ',')) { throw "Unexpected capture exports: $($exports -join ', ')" }
[pscustomobject]@{ sha256=(Get-FileHash -LiteralPath $dll).Hash; machine='x64'; imports=$dependencies; exports=$exports }
