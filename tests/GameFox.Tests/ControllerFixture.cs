// Compose the production ChatGPT provider around each fixture's isolated hosts.
internal static class ControllerFixture
{
    public static SetupController Create(ISetupBrowser browser, SettingsStore store, TimeSpan? recognitionTimeout = null,
        ServiceCoordinator? services = null, GameSessions? games = null, UserConversation? conversation = null, bool manageLifecycle = false,
        TimeSpan? handshakeTimeout = null, StartupTiming? startupTiming = null, ISetupBrowser? gameplayBrowser = null,
        Func<ISetupBrowser>? picker = null)
    {
        ISetupBrowser OpenPicker() => browser is SetupBrowser host ? host.CreateSibling() :
            throw new InvalidOperationException("Supply an isolated picker host for this fixture.");
        var provider = new ChatGptProvider(browser, gameplayBrowser ?? browser, picker ?? OpenPicker, recognitionTimeout);
        return new(new ProviderCatalog(provider), store, services, games, conversation, manageLifecycle, handshakeTimeout, startupTiming);
    }
}
