// Used only on the UI dispatcher. A new control may open while its peer is
// releasing, but must not inherit processes from an unfinished last release.
internal sealed class BrowserProfile(string path, string diagnosticsDirectory)
{
    public BrowserProfile(HoodwinProfile storage) : this(storage.Browser, storage.Diagnostics) { }
    public BrowserProfile(string path) : this(path, System.IO.Path.GetFullPath(System.IO.Path.Combine(path, "..", "diagnostics"))) { }
    public string Path { get; } = path;
    public string DiagnosticsDirectory { get; } = diagnosticsDirectory;
    int owners;
    Task closing = Task.CompletedTask;
    public bool LastOwner => owners == 1;

    public async Task AcquireAsync(CancellationToken token)
    {
        if (!closing.IsCompleted) await closing.WaitAsync(token);
        token.ThrowIfCancellationRequested();
        owners++;
    }

    public void Release(Task released)
    {
        if (--owners == 0) closing = released;
    }
}
