using System.Text.Json;
using System.Text.Json.Serialization;

// Fractions of available travel, shared by all games; independent of WPF presentation.
internal sealed record ChatPosition(double X, double Y)
{
    [JsonIgnore] public bool Valid => double.IsFinite(X) && double.IsFinite(Y) && X is >= 0 and <= 1 && Y is >= 0 and <= 1;
}

internal enum ResponsePopupPosition { BottomRight, BottomLeft, BottomCenter }

internal sealed record ChatSelection(string? Id, string? Title, ProviderScope? Scope = null, string? WorkingDirectory = null,
    CodexModelChoice? ModelChoice = null, string? ReasoningEffort = null, string? BackingSessionId = null);

internal sealed record ProviderDraft(ProviderScope Scope, string? ChatId, string? BackingSessionId,
    string? ManualInput = null, [property: JsonIgnore] bool NewChat = false, [property: JsonIgnore] string? Folder = null,
    CodexModelChoice? ThreadModel = null, CodexModelChoice? NewModel = null, string? ChatEffort = null, string? NewEffort = null);

internal sealed record HoodwinSettings
{
    const int CurrentVersion = 1;
    public int Version { get; init; } = CurrentVersion;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? UiLanguage { get; init; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalSettings { get; init; }
    public ProviderScope Scope { get; init; } = ChatGptProvider.SignedInAccount;
    public string? LastLauncherProvider { get; init; }
    public Dictionary<string, ProviderDraft> LauncherChoices { get; init; } = [];
    public string? LastOpenClawUrl { get; init; }
    public string? LastHermesUrl { get; init; }
    public string? ConversationId { get; init; }
    public string? ConversationTitle { get; init; }
    public bool NewChatPending { get; init; }
    public bool ConnectOnStartup { get; init; }
    public bool MinimizeToTrayWhenReady { get; init; } = true;
    public bool UseWindowsGraphicsCapture { get; init; }
    public string? OpenClawSessionId { get; init; }
    public string? HermesCreationEffort { get; init; }
    public string? CodexExecutable { get; init; }
    public Dictionary<string, CodexModelChoice> CodexChatModels { get; init; } = [];
    public Dictionary<string, CodexModelChoice> CodexModelDefaults { get; init; } = [];
    public string? WorkingDirectory { get; init; }
    public string? ProvisionalCodexThread { get; init; }
    public bool ConversationTitlePending { get; init; }
    public bool OverlayEnabled { get; init; } = true;
    public bool DebugStartupTimingEnabled { get; init; }
    public bool DebugChatGptHandshakeEnabled { get; init; }
    public bool DebugChatGptDomEnabled { get; init; }
    public int HandshakeTimeoutSeconds { get; init; } = HandshakeLimits.DefaultSeconds;
    public bool CompressImagesBeforeSending { get; init; } = true;
    public bool ChatAutoScrollEnabled { get; init; } = true;
    public bool AnimateResponsePopup { get; init; } = true;
    public bool UseCtrlEnterToSend { get; init; }
    public bool TranslucentMessageBackgrounds { get; init; } = true;
    public bool HideGamePrefix { get; init; } = true;
    public bool ExperimentalTextRender { get; init; }
    public ChatPosition? ChatPosition { get; init; }
    public double ChatHeightDip { get; init; } = ChatPlacement.MinimumHeightDip;
    public bool SaveHistoryEnabled { get; init; } = true;
    public int HistoryDepth { get; init; } = HistoryLimits.DefaultDepth;
    public int HistoryPreload { get; init; } = HistoryLimits.DefaultPreload;
    public int HistoryTextMemoryMiB { get; init; } = HistoryLimits.DefaultTextMiB;
    public int HistoryImageMemoryMiB { get; init; } = HistoryLimits.DefaultImageMiB;
    public HotkeySpec AttachHotkey { get; init; } = new(HotkeySpec.Alt, (int)Keys.H);
    public HotkeySpec ChatHotkey { get; init; } = new(HotkeySpec.Alt, (int)Keys.C);
    public HotkeySpec ScreenshotHotkey { get; init; } = new(HotkeySpec.Alt, (int)Keys.S);
    public HotkeySpec RegionHotkey { get; init; } = new(HotkeySpec.Alt, (int)Keys.T);
    public int RegionDimmingPercent { get; init; } = RegionSelection.DefaultDimmingPercent;
    public bool HdrCorrectionEnabled { get; init; }
    public bool SendEscapeToGame { get; init; }
    public int ResponseNotificationSeconds { get; init; } = ResponseNotification.DefaultSeconds;
    public ResponsePopupPosition ResponsePopupPosition { get; init; } = ResponsePopupPosition.BottomRight;
    [JsonIgnore] public bool HasSelection => ConversationId != null || NewChatPending;

    [JsonIgnore] public ChatSelection? SelectedChat => HasSelection ? new(ConversationId, ConversationTitle, Scope, WorkingDirectory, ReasoningEffort: HermesCreationEffort, BackingSessionId: OpenClawSessionId) : null;

    public static string? ParseConversation(string value) => ChatGptProvider.ParseId(value);

    internal ProviderDraft? LauncherChoice(string providerId)
    {
        if (LauncherChoices.TryGetValue(providerId, out var draft))
        {
            if (draft?.Scope?.ProviderId != providerId || string.IsNullOrWhiteSpace(draft.Scope.AccountOrEndpoint)) return null;
            // A signed-out gateway remembers just its address, before an agent is chosen.
            if (draft.Scope.AgentId == null && draft == new ProviderDraft(draft.Scope, null, null))
            {
                var address = providerId switch
                {
                    OpenClawProvider.Id => OpenClawAccess.Endpoint(draft.Scope.AccountOrEndpoint),
                    HermesProvider.Id => HermesAccess.Endpoint(draft.Scope.AccountOrEndpoint),
                    _ => null
                };
                if (address != null && address.AbsoluteUri == draft.Scope.AccountOrEndpoint) return draft;
            }
            return draft.Scope.AcceptsConversationId(null) ? draft : null;
        }
        // Settings written before per-provider choices contain only the last connected destination.
        return Scope.ProviderId == providerId && PickerStartScope(Scope) == Scope && (ProvisionalCodexThread ?? ConversationId) is { } id
            ? new(Scope, id, OpenClawSessionId) : null;
    }

    internal HoodwinSettings WithLauncherChoice(ProviderDraft choice) => this with
        { LauncherChoices = new(LauncherChoices) { [choice.Scope.ProviderId] = choice } };

    internal HoodwinSettings RememberAssignedChat(string id, string? backingSessionId)
    {
        var draft = LauncherChoices.GetValueOrDefault(Scope.ProviderId);
        if (draft?.Scope != Scope) draft = new(Scope, null, null);
        if (draft.ChatId != id || draft.BackingSessionId != backingSessionId)
            draft = draft with { ManualInput = null, ThreadModel = draft.NewChat ? draft.NewModel : null,
                ChatEffort = draft.NewChat ? draft.NewEffort : null };
        return WithLauncherChoice(draft with { ChatId = id, BackingSessionId = backingSessionId, NewChat = false, Folder = null });
    }

    internal ProviderScope PickerStartScope(ProviderScope fallback)
    {
        if (fallback.ProviderId is not (OpenClawProvider.Id or HermesProvider.Id)) return fallback;
        var address = fallback.ProviderId == OpenClawProvider.Id
            ? OpenClawAccess.Endpoint(LastOpenClawUrl ?? "") : HermesAccess.Endpoint(LastHermesUrl ?? "");
        var confirmed = Scope.ProviderId == fallback.ProviderId ? Scope : fallback;
        return address == null || confirmed.AccountOrEndpoint == address.AbsoluteUri
            ? confirmed : new(fallback.ProviderId, address.AbsoluteUri);
    }

    internal HoodwinSettings RememberGatewayUrl(ProviderScope scope) => scope.ProviderId switch
    {
        OpenClawProvider.Id when LastOpenClawUrl != scope.AccountOrEndpoint => this with { LastOpenClawUrl = scope.AccountOrEndpoint },
        HermesProvider.Id when LastHermesUrl != scope.AccountOrEndpoint => this with { LastHermesUrl = scope.AccountOrEndpoint },
        _ => this
    };

    internal HoodwinSettings WithCodexChoice(string account, string? chat, CodexModelChoice choice)
    {
        var next = this with { CodexModelDefaults = new(CodexModelDefaults) { [account] = choice } };
        return chat == null ? next : next with { CodexChatModels = new(CodexChatModels) { [account + "/" + chat] = choice } };
    }

    public void Validate()
    {
        if (HandshakeTimeoutSeconds is < HandshakeLimits.MinSeconds or > HandshakeLimits.MaxSeconds)
            throw UiMessage.Resource("HandshakeRange", HandshakeLimits.MinSeconds, HandshakeLimits.MaxSeconds).AsException(text => new InvalidDataException(text));
        if (HistoryDepth is < HistoryLimits.MinHistoryTurns or > HistoryLimits.MaxHistoryTurns ||
            HistoryPreload is < HistoryLimits.MinHistoryTurns or > HistoryLimits.MaxHistoryTurns)
            throw UiMessage.Resource("HistoryRange", HistoryLimits.MinHistoryTurns, HistoryLimits.MaxHistoryTurns).AsException(text => new InvalidDataException(text));
        if (HistoryTextMemoryMiB is < HistoryLimits.MinTextMiB or > HistoryLimits.MaxTextMiB ||
            HistoryImageMemoryMiB is < HistoryLimits.MinImageMiB or > HistoryLimits.MaxImageMiB)
            throw UiMessage.Resource("CacheRange", HistoryLimits.MinTextMiB, HistoryLimits.MaxTextMiB, HistoryLimits.MinImageMiB, HistoryLimits.MaxImageMiB).AsException(text => new InvalidDataException(text));
        if (RegionDimmingPercent is < RegionSelection.MinDimmingPercent or > RegionSelection.MaxDimmingPercent)
            throw UiMessage.Resource("DimRange", RegionSelection.MinDimmingPercent, RegionSelection.MaxDimmingPercent).AsException(text => new InvalidDataException(text));
        if (ResponseNotificationSeconds is < ResponseNotification.MinSeconds or > ResponseNotification.MaxSeconds)
            throw UiMessage.Resource("PopupSecondsRange", ResponseNotification.MinSeconds, ResponseNotification.MaxSeconds).AsException(text => new InvalidDataException(text));
        if (!Enum.IsDefined(ResponsePopupPosition))
            throw UiMessage.Resource("PopupInvalid").AsException(text => new InvalidDataException(text));
        HotkeySpec[] hotkeys = [AttachHotkey, ChatHotkey, ScreenshotHotkey, RegionHotkey];
        if (hotkeys.Any(key => key == null || !key.Valid) || hotkeys.Distinct().Count() != hotkeys.Length)
            throw UiMessage.Resource("FourHotkeys").AsException(text => new InvalidDataException(text));
        if (Version != CurrentVersion || Scope?.AcceptsConversationId(ConversationId) != true || ConversationId != null && NewChatPending)
            throw UiMessage.Resource("BadProfileSelection").AsException(text => new InvalidDataException(text));
        if ((Scope.ProviderId == OpenClawProvider.Id && ConversationId != null) != !string.IsNullOrWhiteSpace(OpenClawSessionId))
            throw UiMessage.Resource("ClawDestinationIncomplete").AsException(text => new InvalidDataException(text));
        if (HermesCreationEffort != null && (Scope.ProviderId != HermesProvider.Id || !NewChatPending || !HermesProvider.Efforts.Contains(HermesCreationEffort)))
            throw UiMessage.Resource("BadHermesChatLevel").AsException(text => new InvalidDataException(text));
        if (ProvisionalCodexThread != null && (Scope.ProviderId != CodexProvider.Id || !NewChatPending || !Guid.TryParseExact(ProvisionalCodexThread, "D", out _)))
            throw UiMessage.Resource("BadProvisional").AsException(text => new InvalidDataException(text));
    }
}

internal sealed class SettingsStore(string path)
{
    internal string? ReadLanguage()
    {
        if (!File.Exists(path)) return null;
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.ValueKind == JsonValueKind.Object &&
            document.RootElement.TryGetProperty(nameof(HoodwinSettings.UiLanguage), out var tag) &&
            tag.ValueKind == JsonValueKind.String ? tag.GetString() : null;
    }

    // Called while holding the same profile lease as an interactive launch.
    internal void SetInstallerLanguage(string tag, bool confirmedChoice)
    {
        if (!File.Exists(path)) { Save(new HoodwinSettings { UiLanguage = tag }); return; }
        var document = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path)) as System.Text.Json.Nodes.JsonObject
            ?? throw UiMessage.Resource("BadSettingsDoc").AsException(text => new InvalidDataException(text));
        var saved = document[nameof(HoodwinSettings.UiLanguage)];
        if (saved != null && !confirmedChoice) return;
        if (saved?.GetValueKind() == JsonValueKind.String && saved.GetValue<string>() == tag) return;
        document[nameof(HoodwinSettings.UiLanguage)] = tag;
        File.WriteAllText(path + ".tmp", document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        WindowsFileReplacement.Commit(path);
    }
    public string DataDirectory => Path.GetDirectoryName(Path.GetFullPath(path))!;
    public HoodwinSettings Load()
    {
        if (!File.Exists(path)) return new();
        var json = File.ReadAllText(path);
        var value = JsonSerializer.Deserialize<HoodwinSettings>(json) ?? throw UiMessage.Resource("SettingsEmpty").AsException(text => new InvalidDataException(text));
        using var document = JsonDocument.Parse(json);
        if (value.LauncherChoices == null) value = value with { LauncherChoices = [] };
        if (!document.RootElement.TryGetProperty(nameof(HoodwinSettings.SaveHistoryEnabled), out _))
            value = value with { SaveHistoryEnabled = false };
        if (!document.RootElement.TryGetProperty(nameof(HoodwinSettings.ResponseNotificationSeconds), out _))
        {
            const int LegacyResponseNotificationSeconds = 12;
            value = value with { ResponseNotificationSeconds = LegacyResponseNotificationSeconds };
        }
        value = ResolveMissingHotkeyConflicts(value, document.RootElement);
        if (value.ChatPosition is { Valid: false }) value = value with { ChatPosition = null };
        if (!double.IsFinite(value.ChatHeightDip) || value.ChatHeightDip < ChatPlacement.MinimumHeightDip)
            value = value with { ChatHeightDip = ChatPlacement.MinimumHeightDip };
        if (!Enum.IsDefined(value.ResponsePopupPosition))
            value = value with { ResponsePopupPosition = ResponsePopupPosition.BottomRight };
        if (value.HandshakeTimeoutSeconds is < HandshakeLimits.MinSeconds or > HandshakeLimits.MaxSeconds)
            value = value with { HandshakeTimeoutSeconds = HandshakeLimits.DefaultSeconds };
        value.Validate();
        // Older settings kept the URL only as part of the confirmed destination.
        if (value.Scope.ProviderId == OpenClawProvider.Id && value.LastOpenClawUrl == null ||
            value.Scope.ProviderId == HermesProvider.Id && value.LastHermesUrl == null)
            value = value.RememberGatewayUrl(value.Scope);
        return value;
    }

    static HoodwinSettings ResolveMissingHotkeyConflicts(HoodwinSettings settings, JsonElement saved)
    {
        // Deserialization supplies today's defaults for missing fields. A saved shortcut
        // can already own one of those defaults in a partially populated profile.
        HotkeySpec[] bindings = [settings.AttachHotkey, settings.ChatHotkey, settings.ScreenshotHotkey, settings.RegionHotkey];
        var occupied = bindings.ToHashSet();
        if (occupied.Count == bindings.Length) return settings;

        HotkeySpec Resolve(string property, HotkeySpec binding, Keys fallback)
        {
            if (saved.TryGetProperty(property, out _) || bindings.Count(key => key == binding) == 1) return binding;
            return Enumerable.Range((int)fallback, (int)HotkeySpec.LastFunctionKey - (int)fallback + 1)
                .Select(key => new HotkeySpec(HotkeySpec.LegacyFunctionKeyModifiers, key))
                .First(occupied.Add);
        }

        return settings with
        {
            AttachHotkey = Resolve(nameof(settings.AttachHotkey), settings.AttachHotkey, Keys.F8),
            ChatHotkey = Resolve(nameof(settings.ChatHotkey), settings.ChatHotkey, Keys.F9),
            ScreenshotHotkey = Resolve(nameof(settings.ScreenshotHotkey), settings.ScreenshotHotkey, Keys.F10),
            RegionHotkey = Resolve(nameof(settings.RegionHotkey), settings.RegionHotkey, Keys.F11)
        };
    }

    public HoodwinSettings Save(HoodwinSettings settings)
    {
        settings.Validate();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
        WindowsFileReplacement.Commit(path);
        return settings;
    }
}
