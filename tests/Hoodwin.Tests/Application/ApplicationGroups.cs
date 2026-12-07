internal static class ApplicationGroups
{
    internal static Task RunAsync(string group, string directory, Action<string, bool> check) =>
        group switch {
            "hdr" => HdrSelfTest.RunAsync(directory, check),
            "clipboard" => ClipboardSelfTest.RunAsync(directory, check),
            "preview" => ScreenshotAttachmentSelfTest.RunAsync(directory, check),
            "preview-placement" => PreviewPlacementChecks.RunAsync(directory, check),
            "reconnect" => ReconnectSelfTest.RunAsync(directory, check),
            "lifecycle" => LifecycleSelfTest.RunAsync(directory, check),
            "hdr-native" => HdrSelfTest.RunCaptureAsync(directory, check),
            "service" => Stage2SelfTest.RunAsync(directory, check),
            "placement" => PlacementSelfTest.RunAsync(directory, check),
            "markdown" => MarkdownSelfTest.RunAsync(directory, check),
            "text-render" => TextRenderSelfTest.RunAsync(directory, check),
            "send-shortcut" => SendShortcutChecks.RunAsync(directory, check),
            "history-position" => HistoryPositionSelfTest.RunAsync(directory, check),
            "reopen" => ReopenLayoutSelfTest.RunAsync(directory, check),
            "selection" => SelectionSelfTest.RunAsync(directory, check),
            "data" => DataSelfTest.RunAsync(directory, check),
            "scroll" => ScrollSelfTest.RunAsync(directory, check),
            "memory" => MemorySelfTest.RunAsync(directory, check),
            "identity" => IdentitySelfTest.RunAsync(directory, check),
            "attachment" => Stage3SelfTest.RunAsync(directory, check),
            "region" => RegionSelfTest.RunAsync(directory, check),
            "capture" => Stage5SelfTest.RunAsync(directory, check),
            "notification" => Stage4SelfTest.RunAsync(directory, check),
            "notice-placement" => NoticePlacementChecks.RunAsync(directory, check),
            "overlay-palette" => OverlayPaletteChecks.RunAsync(directory, check),
            "setup" => SetupSelfTest.RunAsync(directory, check),
            "preferences" => LauncherChecks.CheckPreferencesAsync(directory, check),
            "gear" => LauncherChecks.CheckGearAsync(directory, check),
            "startup" => LauncherChecks.CheckStartupAsync(directory, check),
            _ => throw new ArgumentException("Unknown application group: " + group)
        };
}
