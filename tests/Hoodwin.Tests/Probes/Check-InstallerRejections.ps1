# Run in x64 Windows PowerShell with a built .NET Framework installation worker.
param([Parameter(Mandatory)][string]$Worker)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
$workerPath = (Resolve-Path -LiteralPath $Worker).Path
$build = Split-Path (Split-Path $workerPath)
$packaging = Join-Path $repo 'packaging/windows'
$nsis = Join-Path $repo '.cache/nsis-toolset/nsis-3.13/makensis.exe'
$evidence = [IO.Directory]::CreateDirectory((Join-Path $repo ('artifacts/evidence/installer-rejections-' + [guid]::NewGuid().ToString('N')))).FullName
$catalog = Join-Path $evidence 'catalog.nsh'
# A revision build retains its original catalog after moving the temporary checkout.
$klingon = Join-Path $build 'klingon'
$catalogLines = Get-Content -Encoding UTF8 (Join-Path $build 'catalog.nsh') | ForEach-Object {
    if ($_ -match '^!insertmacro MUI_LANGUAGEEX .* Klingon$') { '!insertmacro MUI_LANGUAGEEX "' + $klingon + '" Klingon' } else { $_ }
}
[IO.File]::WriteAllLines($catalog,[string[]]$catalogLines,[Text.UTF8Encoding]::new($true))
$fixtureName = 'Hoodwin ' + [char]0x0416 + [char]0x732B + [char]0x0394
$root = Join-Path $evidence $fixtureName
foreach ($scenario in 'collision','profile','owner','native') {
    $null = [IO.Directory]::CreateDirectory((Join-Path $root $scenario))
}
$paths = @{collision=(Join-Path $root 'collision/Hoodwin.exe'); profile=(Join-Path $root 'profile/child'); owner=(Join-Path $root 'owner/.hoodwin-owner')}
foreach ($scenario in 'collision','owner','profile') {
    [IO.File]::WriteAllText($paths[$scenario], "preserve $scenario")
}
$probe = Join-Path $evidence 'FixtureCoordinator.exe'
$wizard = Join-Path $evidence 'Probe.exe'
Add-Type -Path (Join-Path $PSScriptRoot 'InstallerRejectionProbe.cs') -OutputAssembly $probe -OutputType ConsoleApplication
& $nsis /INPUTCHARSET UTF8 /V2 "/DOUTPUT=$wizard" "/DHOST=$probe" "/DWORKER=$workerPath" "/DPACKAGING=$packaging" "/DCATALOG=$catalog" "/DFIXTURE=$fixtureName" (Join-Path $PSScriptRoot 'InstallerRejectionFixture.nsi')
if ($LASTEXITCODE -ne 0) { throw 'Could not compile the external Unicode wizard.' }
$rows = @(Get-Content -Encoding UTF8 (Join-Path $packaging 'languages.txt') | Where-Object { $_ -and $_[0] -ne '#' })
$checked = 0
foreach ($row in $rows) {
    $fields = $row.Split('|')
    $process = Start-Process -FilePath $wizard -ArgumentList "/lang=$($fields[1])" -Wait -WindowStyle Hidden -PassThru
    if ($process.ExitCode -ne 0) { throw "Unicode wizard failed for $($fields[0])." }
    $expected = @{collision=$fields[29]; profile=$fields[31]; owner=$fields[32]}
    foreach ($scenario in 'collision','profile','owner','native','empty-receipt') {
        $detail = if ($scenario -eq 'empty-receipt') { '' }
            elseif ($scenario -eq 'native') { [IO.File]::ReadAllText((Join-Path $root 'native/native.txt')) }
            else { "$($expected[$scenario])`r`n$($paths[$scenario])" }
        $received = [IO.File]::ReadAllText((Join-Path $evidence "$($fields[0])-$scenario.txt"),[Text.Encoding]::Unicode)
        if ($received -cne "26`r`n$detail") { throw "$($fields[0]) $scenario received [$received], expected [26 / $detail]." }
        $checked++
    }
}
foreach ($scenario in 'collision','owner','profile') {
    $entries = @(Get-ChildItem -LiteralPath (Join-Path $root $scenario) -Force)
    if ($entries.Count -ne 1 -or [IO.File]::ReadAllText($paths[$scenario]) -cne "preserve $scenario") { throw "Changed $scenario data." }
}
if ($checked -ne 55) { throw "Unexpected number of wizard responses: $checked." }
[ordered]@{ responses=$checked; preservedFixtures=3; workerSha256=(Get-FileHash $workerPath).Hash } |
    ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $evidence 'checks.json')
Write-Output "Passed $checked Unicode installer responses and 3 file preservation checks. Evidence: $evidence"
