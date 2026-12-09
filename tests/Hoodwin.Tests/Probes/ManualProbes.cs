namespace Hoodwin.Tests;

// Historical developer probes. These require explicit invocation outside the synthetic suite.
internal static class ManualProbes
{
    internal static string ArtifactsRoot { get; private set; } = null!;
#if HOODWIN_SHARED_PROFILE
    internal static HoodwinApplication OfflineApplication(HoodwinProfile profile)
    {
#if HOODWIN_RELEASE_UPDATES
        return new HoodwinApplication(profile, new ReleaseUpdates(profile.Root, LauncherChecks.EmptyReleaseFeed));
#else
        return new HoodwinApplication(profile);
#endif
    }
#endif
    internal static Mutex AcquireApplicationMutex(out bool exclusive)
    {
#if HOODWIN_SHARED_PROFILE
        return new Mutex(true, HoodwinProfile.SessionMutexName, out exclusive);
#else
        return new Mutex(true, @"Local\Hoodwin.Stage1", out exclusive);
#endif
    }

    // Explicit saved-data replays retain their own read budget independently of
    // the product feed's depth and per-window preload.
    internal static async Task<List<ChatTurn>> ReadSavedTurnsAsync(string profile, HoodwinSettings settings,
        bool loadText, int? maximumTurns = null, long? maximumBytes = null)
    {
        var entries = await DurableHistory.ForProfile(profile).RestoreAsync(
            Math.Min(maximumTurns ?? settings.HistoryDepth, settings.HistoryDepth), settings.HistoryPreload);
        long remaining = maximumBytes ?? settings.HistoryTextMemoryMiB * 1024L * 1024 / 4;
        var result = new List<ChatTurn>();
        foreach (var turn in entries.AsEnumerable().Reverse()) {
            var source = turn.ArchiveSource!;
            if (source.Entry.TextBytes > remaining) break;
            remaining -= source.Entry.TextBytes;
            result.Add(loadText ? await Task.Run(source.Read) : turn);
        }
        result.Reverse();
        return result;
    }

    internal static int Run(string[] args)
    {
        var mode = args[1];
        ArtifactsRoot = Path.GetFullPath(args[2]);
        TestProgram.InitializeDesktop();
#if HOODWIN_SHARED_PROFILE && HOODWIN_LOCALIZATION
        if (mode == "--maintenance-exit" && args.Length == 5)
            return InstallerExitChecks.RunPlayer(ArtifactsRoot, args[3], args[4]);
#endif
        if (mode == "--deleted-chat-validation")
        {
            using var validation = new TestProgram.FixtureHost();
            TestProgram.RunWindow(validation, () => SetupDiagnostics.ValidateDeletedChatAsync(ArtifactsRoot));
            return 0;
        }
        using Form? form = mode switch {
            "--lifecycle-measure" or "--handshake-measure" => new LifecycleDiagnostics(false),
            "--lifecycle-local" or "--handshake-local" or "--lifecycle-release-local" => new LifecycleDiagnostics(true),
            "--markdown-inspect" or "--markdown-livecheck" => new MarkdownLiveCheck(),
            "--setup-diagnostics" or "--setup-validation" => new SetupDiagnostics(mode == "--setup-validation"),
            "--response-diagnostics" => new ResponseDiagnostics(),
            _ => null
        };
        if (form != null) {
            if (form is LifecycleDiagnostics lifecycle) lifecycle.Start();
            Application.Run(form);
            return 0;
        }

        Func<string, Action<string, bool>, Task> run = mode switch {
#if HOODWIN_RELEASE_UPDATES
            "--public-release" when args.Length == 4 => (directory, check) =>
                LauncherChecks.CheckPublicReleaseAsync(directory, args[3], check),
#endif
#if HOODWIN_SHARED_PROFILE
            "--profile-create" or "--profile-reopen" when args.Length == 3 => (directory, check) =>
                ReleaseProfileChecks.RunAsync(ArtifactsRoot, directory, mode == "--profile-create", check),
#endif
            "--chatgpt-picker" when args.Length == 3 => ChatGptPickerLiveCheck.RunAsync,
            "--chatgpt-sign-out" when args.Length == 3 => ChatGptSignOutLiveCheck.RunAsync,
            "--chatgpt-sign-out-state" when args.Length == 3 => ChatGptSessionStateProbe.RunAsync,
            "--chatgpt-activity" when args.Length == 4 => (directory, check) =>
                ChatGptActivityLiveCheck.RunAsync(directory, args[3], check),
            "--chatgpt-picker-restart" when args.Length == 4 => (directory, check) =>
                ChatGptPickerLiveCheck.CheckRestartAsync(directory, args[3], check),
            "--chatgpt-reply-images" when args.Length == 4 => (directory, check) =>
                ChatGptReplyImageLiveCheck.RunAsync(directory, args[3], check),
            "--provider-reply-images" when args.Length is 4 or 5 => (directory, check) =>
                ProviderReplyImageLiveCheck.RunAsync(directory, args[3], args.ElementAtOrDefault(4) ?? "both", check),
            "--codex-received-image" => CodexImageLiveCheck.RunAsync,
            "--openclaw-folder-policy" when args.Length == 3 => OpenClawReceivedImageLiveCheck.CheckFolderPolicyAsync,
            "--openclaw-received-image" when args.Length is 4 or 5 => (directory, check) =>
                OpenClawReceivedImageLiveCheck.RunAsync(directory, args[3], check, args.ElementAtOrDefault(4)),
            "--hermes-new-chat" => HermesNewChatLiveCheck.RunAsync,
            "--hermes-short-scroll" => HermesShortScrollLiveCheck.RunAsync,
            "--hermes-picker-metadata" when args.Length == 5 => (directory, check) =>
                HermesPickerLiveCheck.RunAsync(directory, args[3], args[4], check),
            "--hermes-received-image" when args.Length is 5 or 6 => (directory, check) =>
                HermesReceivedImageLiveCheck.RunAsync(directory, args[3], args[4], check, args.ElementAtOrDefault(5)),
            "--reopen-selftest" or "--reopen-saved-selftest" => ReopenLayoutSelfTest.RunAsync,
            "--text-render-saved-probe" => TextRenderSelfTest.ReplaySavedAsync,
            "--text-render-selftest" => TextRenderSelfTest.RunAsync,
            "--history-position-mouse-selftest" => HistoryPositionSelfTest.RunAsync,
            "--placement-mouse-selftest" => PlacementSelfTest.RunAsync,
            "--selection-mouse-selftest" => SelectionSelfTest.RunAsync,
            "--preview-selftest" => ScreenshotAttachmentSelfTest.RunAsync,
            "--scroll-selftest" => ScrollSelfTest.RunAsync,
            "--history-preload-selftest" => ScrollSelfTest.ShortHistoryPagesAsync,
            "--region-selftest" => RegionSelfTest.RunAsync,
            _ => throw new ArgumentException("Unknown probe: " + mode)
        };
        var directory = Path.Combine(ArtifactsRoot, "evidence", "probe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var report = new GroupReport(mode, directory);
        using var host = new TestProgram.FixtureHost();
        try { TestProgram.RunWindow(host, () => run(directory, report.Check)); }
        catch (Exception error) { return report.Finish(error); }
        return report.Finish(null);
    }
}
