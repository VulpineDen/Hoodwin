[CmdletBinding()]
param([Parameter(Mandatory)][string]$RunDirectory)
$ErrorActionPreference = 'Stop'
$directory = (Resolve-Path -LiteralPath $RunDirectory).ProviderPath
$run = Get-Content -LiteralPath (Join-Path $directory 'report.json') -Raw -Encoding UTF8 | ConvertFrom-Json
if ($run.schemaVersion -ne 1 -or !$run.runId -or !$run.groups.Count) {
    throw 'Expected a Hoodwin schema-version-1 run report with selected groups.'
}

function Format-Text($Value) {
    [Net.WebUtility]::HtmlEncode([string]$Value)
}
function Format-Utc($Value) {
    if ($Value) { ([DateTimeOffset]$Value).UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss 'UTC'") }
}
function Format-Duration([long]$Milliseconds) {
    if ($Milliseconds -lt 1000) { return "$Milliseconds ms" }
    if ($Milliseconds -lt 60000) { return ('{0:0.##} s' -f ($Milliseconds / 1000)) }
    $span = [TimeSpan]::FromMilliseconds($Milliseconds)
    return ('{0} min {1} s' -f [Math]::Floor($span.TotalMinutes), $span.Seconds)
}
function Format-State($Status) {
    $style = if ($Status -in 'passed','failed','timed-out','skipped','incomplete') { $Status } else { 'unknown' }
    "<span class='state $style'>$(Format-Text $Status)</span>"
}
function Format-Field($Label, $Value) {
    if ($null -ne $Value -and [string]$Value -ne '') {
        "<div><dt>$(Format-Text $Label)</dt><dd>$(Format-Text $Value)</dd></div>"
    }
}
function Format-Link($RelativePath, $Label) {
    if (Test-Path -LiteralPath (Join-Path $directory $RelativePath) -PathType Leaf) {
        $href = (($RelativePath -split '/') | ForEach-Object { [Uri]::EscapeDataString($_) }) -join '/'
        "<a href='$(Format-Text $href)'>$(Format-Text $Label)</a>"
    }
}
function Format-Source($Title, $Source) {
    if (!$Source) { return }
    "<h3>$Title</h3><dl class='facts'>"
    Format-Field 'Checkout' $Source.root
    Format-Field 'Revision' $Source.revision
    if ($null -ne $Source.dirty) {
        Format-Field 'Working tree' $(if ($Source.dirty) { 'Modified' } else { 'Clean' })
    }
    Format-Field 'Assembly SHA-256' $Source.assemblySha256
    '</dl>'
    if ($Source.changes.Count) { "<pre>$(Format-Text ($Source.changes -join [Environment]::NewLine))</pre>" }
}

$passedGroups = @($run.groups | Where-Object status -eq 'passed').Count
$passedChecks = 0
$failedChecks = 0
$attention = [Collections.Generic.List[string]]::new()
$groupIndex = 0
$groupBlocks = foreach ($group in $run.groups) {
    $groupIndex++
    $checks = foreach ($check in $group.results) {
        if ($check.pass -eq $true) { $passedChecks++; $state = 'passed' }
        else { $failedChecks++; $state = 'failed' }
        "<li>$(Format-State $state)<span>$(Format-Text $check.name)</span></li>"
    }
    $open = if ($run.groups.Count -eq 1 -or $group.status -in 'failed','timed-out' -or
        ($group.status -eq 'incomplete' -and $null -ne $group.pid)) { ' open' }
    if ($run.build.status -eq 'passed' -and $group.status -ne 'passed' -and $group.reason -ne 'Not started') {
        $attention.Add("<a href='#group-$groupIndex'>$(Format-Text $group.name) ($(Format-Text $group.status))</a>")
    }
    "<details id='group-$groupIndex' class='group'$open><summary><strong>$(Format-Text $group.name)</strong> $(Format-State $group.status)"
    "<span class='metrics'>$($group.results.Count) recorded &middot; $(Format-Duration $group.durationMs)</span></summary><div class='body'>"
    if ($group.reason) { "<pre>$(Format-Text $group.reason)</pre>" }
    if ($null -ne $group.pid) {
        $exit = if ($null -eq $group.exitCode) { 'unavailable' } else { $group.exitCode }
        "<p class='muted'>Worker PID $(Format-Text $group.pid) &middot; Exit code $(Format-Text $exit)</p>"
    }
    if ($group.name -cmatch '^[a-z0-9-]+$') {
        $links = @(
            foreach ($file in 'group.json','checks.jsonl','stdout.log','stderr.log') {
                Format-Link "$($group.name)/$file" $file
            }
            $folder = Join-Path $directory $group.name
            if (Test-Path -LiteralPath $folder -PathType Container) {
                foreach ($image in Get-ChildItem -LiteralPath $folder -Filter '*.png' -File) {
                    Format-Link "$($group.name)/$($image.Name)" $image.Name
                }
            }
        )
        if ($links.Count) { "<div class='links'>$($links -join ' ')</div>" }
    }
    if ($checks) { "<ul class='checks'>$($checks -join [Environment]::NewLine)</ul>" }
    else { '<p class="muted">No checks recorded.</p>' }
    '</div></details>'
}
$productSource = $run.hoodwin
if (!$productSource) {
    # Earlier schema-1 reports also store exactly one top-level checkout record.
    $productSource = $run.PSObject.Properties.Value | Where-Object {
        $_ -is [PSCustomObject] -and $_.PSObject.Properties['root'] -and $_.PSObject.Properties['revision']
    } | Select-Object -First 1
}
$metadata = @(
    '<dl class="facts">'
    Format-Field 'Run ID' $run.runId
    Format-Field 'Started' (Format-Utc $run.startedUtc)
    Format-Field 'Finished' (Format-Utc $run.finishedUtc)
    Format-Field 'Runner version' $run.runner.version
    Format-Field 'Group deadline (seconds)' $run.timeoutSeconds
    Format-Field 'Operating system' $run.environment.os
    Format-Field 'Architecture' $run.environment.architecture
    Format-Field '.NET SDK' $run.environment.sdk
    Format-Field 'PowerShell' $run.environment.powershell
    Format-Field 'Windows session' $run.environment.sessionId
    Format-Field 'Input desktop available' $run.environment.inputDesktop
    '</dl>'
    Format-Source 'Hoodwin' $productSource
    Format-Source 'Test system' $run.runner.source
    '<dl class="facts">'
    Format-Field 'Runner assembly SHA-256' $run.runner.assemblySha256
    Format-Field 'Runner script SHA-256' $run.runner.scriptSha256
    '</dl>'
)
$buildLinks = @(foreach ($file in 'stdout.log','stderr.log') { Format-Link $file $file })
$checkpoint = if (!$run.finishedUtc) { '<p class="notice">Last saved checkpoint. The runner has not recorded a finish time.</p>' }
$problem = if ($run.error) { "<h2>Run error</h2><pre>$(Format-Text $run.error)</pre>" }
$issueLinks = if ($attention.Count) { "<nav class='links' aria-label='Groups needing review'>Review: $($attention -join ' ')</nav>" }
$buildExit = if ($null -ne $run.build.exitCode) { " &middot; Exit code $(Format-Text $run.build.exitCode)" }
$revision = if ($productSource.revision) { Format-Text $productSource.revision.Substring(0, [Math]::Min(12, $productSource.revision.Length)) } else { 'unavailable' }
$tree = if ($productSource.dirty -eq $true) { ' &middot; modified tree' } elseif ($productSource.dirty -eq $false) { ' &middot; clean tree' }

$html = @"
<!doctype html>
<html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
<title>Hoodwin test report | $(Format-Text $run.status) | $(Format-Text $run.runId)</title>
<style>
* { box-sizing: border-box }
body { margin: 0; background: #f4f5f1; color: #1a302d; font: 16px/1.5 Inter, "Segoe UI", sans-serif }
main { width: min(960px, 100%); margin: auto; padding: 32px 20px 60px }
header, .panel, .group { border-radius: 10px; padding: 18px 22px; background: white; border: 1px solid #cdd7ce }
header { background: #163932; color: white; padding: 24px }
.top, .links, summary { display: flex; align-items: center; flex-wrap: wrap; gap: 8px 14px }
h1, h2, h3, p, dl, dd, ul { margin: 0 }
h1 { font-size: clamp(23px, 4vw, 34px); line-height: 1.2 } h2 { font-size: 20px; margin: 22px 0 8px }
h3 { font-size: 16px; margin: 16px 0 4px } header p { color: #e1eee8; margin-top: 10px }
.totals { display: grid; grid-template-columns: repeat(4, 1fr); margin-top: 20px; gap: 12px; border-top: 1px solid #58746d; padding-top: 14px }
.totals dt { font-size: 13px; color: #d3e7dc } .totals dd { font-size: 23px; font-weight: 650 }
.state { font-size: 13px; font-weight: 650; padding: 2px 9px; border-radius: 4px; background: #eef1f0; color: #324744 }
.passed { color: #17563a; background: #dcf2e2 } .failed { color: #8e2038; background: #ffe2e8 }
.timed-out { color: #7d3c0a; background: #ffe5ce } .incomplete { color: #5c4613; background: #fbefbf }
.skipped { color: #3a4f79; background: #e4eaf8 }
.panel, .group { margin-top: 8px } .group { padding: 0 }
summary { cursor: pointer; padding: 13px 18px } summary::before { content: "+"; font: bold 18px monospace }
details[open] > summary::before { content: "-" } summary:focus-visible, a:focus-visible { outline: 3px solid #268274; outline-offset: 2px }
.body { padding: 0 18px 15px } .metrics { margin-left: auto; font-size: 14px; color: #4c605a; font-variant-numeric: tabular-nums }
.links { margin-top: 8px } a { color: #126457; text-underline-offset: 3px }
pre { font: 13px/1.5 Consolas, monospace; background: #f3f4f0; padding: 10px 12px; margin: 8px 0; white-space: pre-wrap; overflow-wrap: anywhere }
.checks { list-style: none; padding: 0; margin-top: 12px } .checks li { display: grid; grid-template-columns: max-content 1fr; gap: 10px; align-items: baseline; padding: 7px 0; border-top: 1px solid #e4e9e3 }
.muted, dt { color: #4c605a; font-size: 14px } .notice { color: #ffe79c }
.facts { display: grid; gap: 6px } .facts div { display: grid; grid-template-columns: minmax(130px, 24%) 1fr; gap: 12px }
dd, strong, .checks li span { overflow-wrap: anywhere }
@media (max-width: 600px) { main { padding: 12px 10px } .totals { grid-template-columns: 1fr 1fr } .metrics { margin: 0 } .facts div { grid-template-columns: 1fr; gap: 0 } }
</style></head><body><main>
<header><div class="top"><h1>Hoodwin test report</h1>$(Format-State $run.status)</div>
<p>Revision $revision$tree &middot; $(Format-Utc $run.startedUtc)</p>$checkpoint
<dl class="totals"><div><dt>Groups passed</dt><dd>$passedGroups / $($run.groups.Count)</dd></div>
<div><dt>Checks passed</dt><dd>$passedChecks</dd></div><div><dt>Checks failed</dt><dd>$failedChecks</dd></div>
<div><dt>Run duration</dt><dd>$(Format-Duration $run.durationMs)</dd></div></dl></header>$problem
<h2>Build</h2><section class="panel"><div class="top"><strong>$(Format-Text $run.build.configuration)</strong>$(Format-State $run.build.status)
<span class="metrics">$(Format-Duration $run.build.durationMs)$buildExit</span></div><div class="links">$($buildLinks -join ' ')</div></section>
<h2>Test groups</h2>$issueLinks$($groupBlocks -join [Environment]::NewLine)
<h2>Run evidence</h2><details class="group"><summary><strong>Environment and source revisions</strong></summary><div class="body">$($metadata -join [Environment]::NewLine)</div></details>
<nav class="links" aria-label="Run files">$(Format-Link 'report.json' 'JSON report') $(Format-Link 'summary.txt' 'Text summary')</nav>
</main></body></html>
"@
$output = Join-Path $directory 'report.html'
if (!('HoodwinReportOutput' -as [type])) {
    Add-Type -Path (Join-Path $PSScriptRoot '../tests/Hoodwin.Tests/Runner/ReportOutput.cs')
}
[HoodwinReportOutput]::WriteFile($output, $html)
Write-Output $output
