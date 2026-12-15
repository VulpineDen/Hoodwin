# Hoodwin test environment

Use this guide to run Hoodwin's local Windows tests and review their evidence.
Start with one group during development. For a full verification run, retain the
run directory and its `report.json` for review.

[Run a test](#run-a-test) · [Review the result](#review-the-result) · [Investigate a problem](#investigate-a-problem) · [Choose a group](#fixture-map)

## 1.0.2 regression baseline

On 2026-12-15 the full Windows regression passed on clean product and runner
revision `7760d56`. The x64 Release build completed with zero warnings and
zero errors. All 2,770 checks in 44 groups passed, including 7 native HDR
checks and 103 capture checks. The group list and counts match 1.0.1 at
`d394732`.

Separately, 2,783 focused package checks passed on the development PC.
The owner installed and launched Hoodwin on clean Windows 11 without
additional downloads and also ran the extracted ZIP. This manual check
did not cover Windows 10 or an upgrade from a registered 1.0.1 installation.

## Run a test

1. Open PowerShell in the checkout root on Windows. The runner uses
   Git, the x64 .NET 10 SDK, MSVC x64 build tools and a Windows SDK with the HDR
   tone mapping APIs. Restore uses the configured feeds or the populated NuGet
   cache. WebView fixtures also need the Edge WebView2 Runtime.
2. For a full run, use an available, unlocked interactive desktop. Some groups
   bring their own windows to the foreground or capture their pixels. Let those
   windows finish before switching focus. For a first run without desktop
   interaction, choose `connection-failures`.
3. Run one of the commands below. PowerShell prints the run directory, numbered
   progress and the result of each group as it finishes. In an interactive
   terminal, passing groups are green, failures red and other outcomes yellow.
   The final summary ends with a highlighted link when HTML export succeeds.
   Redirected output is plain text.
4. In the same shell, `$LASTEXITCODE` gives the runner's exit code. Open
   `report.html` in the printed directory to review exactly that run.

**One group**

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\test.ps1 -Group connection-failures
```

**Full suite**

Double-click [Test Hoodwin All.cmd](../Test%20Hoodwin%20All.cmd) in the
checkout you want to test, or run the equivalent PowerShell command.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\test.ps1 -Group all
```

| Parameter | Default | When to use it |
| --- | --- | --- |
| `-Group` | `all` | Select a single name from the [fixture map](#fixture-map) or run every group. |
| `-HoodwinRoot` | Checkout containing the script | Give the root of another compatible Git checkout to test its Hoodwin code. The test code and report generator come from the script's tree. Results are written under the target checkout. |
| `-TimeoutSeconds` | `180` per group | Set a worker deadline of 1–3600 seconds. The build has its own 600-second deadline. |
| `-NoRestore` | Off | Skip NuGet restore if this project graph has already been restored for the selected checkout. The runner still builds the projects. |

### Temporary build files

A direct `dotnet build tests/Hoodwin.Tests/Hoodwin.Tests.csproj` writes binaries
under `build/tests/Hoodwin.Tests/bin/` and compiler and NuGet intermediates
under `build/tests/Hoodwin.Tests/obj/`. These paths are relative to the checkout
containing the test sources. The PowerShell runner uses the same intermediates
and places each run's binaries in `build/tests/runs/<run-id>/bin/` in the
target checkout. Its HTML, JSON and logs stay in `artifacts/test-runs/<run-id>/`.

## Review the result

Open `artifacts/test-runs/<run-id>/report.html`
by double-clicking it. It is a local HTML file with embedded styling. You can
expand groups and follow relative links to evidence in the same run directory.
Keep the directory together when moving it.

1. **Confirm what ran.** Check the revision, clean/modified tree, start time and
   number of selected groups at the top. Expand **Environment and source revisions**
   for the full hashes, Git status entries, runner version, SDK, Windows session
   and desktop availability. If there is a checkpoint notice, the saved JSON
   has no finish time. It can come from an active or interrupted run.
2. **Check the build and the run status.** A `passed` run covers every group
   selected for that invocation. A successful single group only covers that group.
   Look at the overall status even when every recorded assertion passed. A process
   can stop after its last recorded check and before its completion report.
3. **Read the groups.** Each heading gives the status, number of recorded checks
   and duration. Expand it for the check names and outcomes, the worker exit code
   when available and any diagnostic reason. Failed and timed-out groups open
   automatically. The review links above the groups jump to the ones that need
   attention. The two check totals at the top count recorded assertions.
   Skipped or unstarted work contributes no assertions.
4. **Inspect the underlying evidence.** Follow `group.json` for measurements and
   the loaded `Hoodwin.dll` path. For example, `layout` records client and button
   bounds in five window states. In `setup`, the `launcher` subdirectory
   contains screenshots of the signed-out, ready, connected and scaled launcher. The check journal
   shows how far a worker got. Build and worker log links open the relevant logs.
5. **Compare the intended coverage.** Use a previous accepted report for the same
   groups. Match group, check name and outcome for the revisions under review.
   Record new failures, missing checks, skipped groups and incomplete groups separately.

### Locate or regenerate a report

This PowerShell command lists the five newest run directories for the target checkout.

```powershell
Get-ChildItem -Directory '.\artifacts\test-runs' |
    Sort-Object LastWriteTime -Descending |
    Select-Object -First 5 Name, FullName
```

For older schema-version-1 runs or an interrupted runner with a saved
`report.json`, regenerate the HTML from that snapshot. Paste the full run
directory printed by the runner when prompted.

```powershell
$runDirectory = Read-Host 'Full path to the Hoodwin run directory'
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\export-test-report.ps1 -RunDirectory $runDirectory
if ($LASTEXITCODE -eq 0) { Invoke-Item -LiteralPath (Join-Path $runDirectory 'report.html') }
```

Export reads `report.json` and writes `report.html` beside it. It lists available
local evidence files and does not launch tests. An unfinished run's latest worker
journal may contain checks recorded after the aggregate checkpoint. Inspect that
journal directly. If HTML export fails, the runner prints a warning. `report.json`,
`summary.txt` and the test exit code still give the recorded outcome.

### Files in a run

| Location relative to the run directory | Contents |
| --- | --- |
| `report.html` | Browser view for manual review, generated after the final checkpoint. |
| `report.json` | Machine-readable run record. Includes build and environment, both source states, assembly hashes, selection, group timings and individual results. Updated during execution. |
| `summary.txt` | Short plain-text checkpoint and final summary. |
| `stdout.log`, `stderr.log` | Output from the Release build, including restore and compiler diagnostics. |
| `<group>/group.json` | Worker completion report with status, exception if any, individual checks and assembly identity. |
| `<group>/checks.jsonl` | One JSON object per recorded check. The worker appends before moving on. |
| `<group>/stdout.log`, `<group>/stderr.log` | Logs for that worker process. |
| `<group>/` | Synthetic inputs and group-specific evidence. Some groups create screenshots, measurements or isolated WebView profiles. |

Skipped and unstarted groups can have no worker directory. Keep run artifacts
and browser profiles out of commits and distributed outputs. For review, identify
the run ID and share the aggregate JSON or local path. Include the relevant group
journal, logs or images if further diagnosis needs them.

## Investigate a problem

| Run status | Exit code | What to inspect |
| --- | --- | --- |
| `passed` | `0` | Confirm the intended revision and selected groups. |
| `failed` | `1` | If the build failed, open the run-root build logs. Otherwise expand the failing group and read the failed check or exception. |
| `skipped` | `2` | Check desktop availability and the group's reason. Run that group in an interactive session to collect its result. |
| `incomplete` | `3` | Read the run error or group reason. Check worker exit, `group.json` and the last complete journal entry. A missing or inconsistent terminal report prevents a pass even with worker exit 0. |
| `timed-out` | `124` | Check whether the build or a worker reached its deadline. Inspect the corresponding logs, last recorded checks and desktop conditions before a focused rerun. |

When a full run has mixed group outcomes, the overall status uses the first
applicable value from the ordered list `timed-out`, `incomplete`, `failed`,
`skipped`, `passed`.
A build failure stops the groups before they start. If a group fails or times
out, the runner continues with later selected groups. When another runner already
owns the Windows session, wait for its run to finish before starting a new one.
Each retry has its own run ID. Retain the first report for comparison.

A temporary failure to update `report.json` or `summary.txt` produces a
warning with the path and OS error code. The running build or group keeps
its deadline, and the next checkpoint retries with the current results.
If a required final file cannot be saved, the console still shows the
group outcomes. An otherwise passing run exits with code 3. An existing
test failure keeps its exit code. HTML export requires finalized JSON.

## How a run works

The [PowerShell runner](../scripts/test.ps1) captures the target Git revision
and working-tree state and builds [Hoodwin.Tests](../tests/Hoodwin.Tests/Hoodwin.Tests.csproj)
in Release. Its one-way `ProjectReference` targets `src/Hoodwin/Hoodwin.csproj`
in the selected checkout. That checkout must grant friend access to `Hoodwin.Tests`.
The test executable exercises the same `Hoodwin.dll` that accompanies `Hoodwin.exe`.

One runner owns the Windows session at a time. It runs selected groups sequentially,
each in its own working directory and process. Windows jobs bound the lifetime of
the build and worker process trees. The worker writes its journal as it runs and
publishes a final `group.json`. The parent verifies the group name, assembly path,
assertions and matching process exit, then checkpoints the aggregate. On a timeout
or a missing report it retains the available journal. The HTML exporter renders
the saved aggregate after the runner finishes.

## Fixture map

Choose any group in the middle column with `-Group`.

| Fixture origin | External groups | Windows requirements and coverage |
| --- | --- | --- |
| Local build layout | `runtime-assets` | Headless. Checks the embedded browser scripts and shared modules against source, verifies the Windows user profile path and checks for loose scripts. |
| NovaForm layout mode | `layout` | Interactive desktop. Five minimized, normal, minimum-size and restored cases on the actual transport form. The browser stays uninitialized. |
| SetupSelfTest controller and journal fixtures | `connection-failures`, `recovery-actions` | No interactive desktop required. Deadline cancellation, log redaction and file locks, interrupted receipts and explicit recovery using local files and fake transports. |
| Launcher and owned windows | `setup`, `startup`, `preferences`, `gear` | Desktop. Provider selection, startup, tray, settings, shortcuts, live language changes, update checks, About links and sign-out. Local fixtures simulate providers and GitHub responses. |
| Service, attachment, identity and lifecycle | `service`, `attachment`, `identity`, `lifecycle`, `reconnect` | Desktop. Synthetic processes and exchanges exercise switching games during a reply, repeat Attach, connection warnings and recovery. Identity also uses a mapped WebView. |
| Overlay display and input | `preview-placement`, `notice-placement`, `overlay-palette`, `send-shortcut` | Desktop. Preview and notification placement, overlay rendering, message backgrounds and composer shortcuts. |
| History, selection and presentation | `data`, `memory`, `scroll`, `history-position`, `reopen`, `placement`, `selection`, `markdown`, `text-render` | Desktop. Realized WinForms/WPF controls, layout, selection, focus and popup positioning. Markdown includes local DOM extraction. Text rendering includes the composer fixture. |
| Image, region, native capture, stages 4 and 5 | `hdr`, `hdr-native`, `clipboard`, `preview`, `region`, `capture`, `notification` | Desktop. Synthetic frames and clipboard providers, region selection and overlays. Foreground, minimize/restore and pixel capture need an available display. `hdr-native` also needs desktop duplication. |
| WebView harness recovery, hidden transcript, hidden browser and idle phases | `webview-recovery`, `webview-transcript`, `webview-host`, `webview-idle` | Desktop and WebView2. Intercepted or locally mapped pages, isolated profiles, hidden production host, current-turn ownership, images, browser release and recreation. |
| WebView harness comparison, exchange and remaining DOM phases | `webview-comparison`, `webview-exchange`, `webview-dom` | Desktop and WebView2. Response comparisons, service and image exchange, setup detection, transport refusal and incremental repeated-message checks. |
| Provider transports | `codex`, `hermes`, `openclaw` | Headless. Local protocol fixtures cover provider selection, owned turns, streaming, cancellation and image delivery. |
| ChatGPT new conversation | `webview-new-chat` | Desktop and WebView2. New-chat routes, the permanent conversation ID and the connection handshake on intercepted pages. |

The [external project](../tests/Hoodwin.Tests/Hoodwin.Tests.csproj) references
the product through MSBuild. The former WebView harness consumes the embedded adapters
and product types. The [application fixtures](../tests/Hoodwin.Tests/Application/)
own their fake browsers and process sources, visual-tree and rendering helpers,
synthetic HDR frames, clipboard data and window hosts. Lifecycle measurement and Markdown live checks use these helpers from the
[developer probes](../tests/Hoodwin.Tests/Probes/), which have a separate explicit entry point. Saved-history replay, optional native-input probes and live probes
are outside the synthetic suite. The explicit probe root holds its own `private/`
and evidence. Use a separate fixture directory for these probes so that their
outputs stay outside the local application bundle. Agree personal-history reads, real games,
handshakes and sends separately.

## Windows package checks

The [installer builder](../scripts/build-installer.ps1) produces the x64
installer and application ZIP. The [package probes](../tests/Hoodwin.Tests/Probes/)
cover source and payload integrity, prerequisites, setup languages, upgrade
and rollback, file ownership, shortcuts and profile removal. Use disposable
profiles for removal checks. Installed, ZIP and source copies normally
share the same Windows user's data.

Verify that both downloads load their own .NET runtime and the native
capture DLL has no dependency on a system VC++ v14 installation. Compare
the packaged files, Microsoft terms and notices. Check missing WebView2,
agreement and cancellation in Setup, and repair of a missing runtime file.
Use the previous release files when testing an upgrade.

Record the build revision and package hashes with the probe results. Report
interactive setup, repair, removal and clean-Windows observations separately
so the tested download and environment are identifiable.
