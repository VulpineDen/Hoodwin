using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

internal sealed class CodexCli(Func<IEnumerable<string>>? pathCandidates = null,
    Func<CancellationToken, Task<string?>>? packageCandidate = null)
{
    static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(8);
    readonly SemaphoreSlim searching = new(1);
    public string? ManualPath { get; set; }
    UiMessage notice;
    public string Status => notice.ToString();
    public bool NeedsPath { get; private set; }
    public string? DetectedVersion { get; private set; }
    public event Action? Changed;

    void Report(UiMessage status, bool needsPath = false)
    {
        notice = status;
        NeedsPath = needsPath;
        Changed?.Invoke();
    }

    public async Task<string> FindAsync(CancellationToken token, string? selected = null)
    {
        await searching.WaitAsync(token);
        try
        {
            Report(selected == null ? UiMessage.Resource("CliSearch") : UiMessage.Resource("CliCheck"));
            var candidates = selected == null ? new[] { ManualPath }.Concat((pathCandidates ?? FromPath)()) : [selected];
            foreach (var path in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
                if (await CheckAsync(path, token)) return path!;
            if (selected == null)
            {
                var packaged = await (packageCandidate ?? FromWindowsPackageAsync)(token);
                if (await CheckAsync(packaged, token)) return packaged!;
            }
            DetectedVersion = null;
            Report(selected == null ? UiMessage.Resource("CliMissing") : UiMessage.Resource("CliWrong"), true);
            throw new DestinationUnavailableException(Status);
        }
        finally { searching.Release(); }
    }

    async Task<bool> CheckAsync(string? path, CancellationToken token)
    {
        if (path == null || !Path.IsPathFullyQualified(path) || !File.Exists(path)) return false;
        var output = await ProbeAsync(path, ["--version"], token);
        var match = Regex.Match(output, @"\Acodex-cli ([0-9]+\.[0-9]+\.[0-9]+(?:[-+][0-9A-Za-z.+-]+)?)\z");
        if (!match.Success || !(await ProbeAsync(path, ["app-server", "--help"], token)).Contains("--stdio", StringComparison.Ordinal))
            return false;
        DetectedVersion = match.Groups[1].Value;
        Report(UiMessage.Resource("CliFound", DetectedVersion));
        return true;
    }

    internal async Task LoginAsync(CancellationToken token)
    {
        var executable = await FindAsync(token);
        using var login = Process.Start(Command(executable, "login"))
            ?? throw UiMessage.Resource("CodexLoginLaunch").AsException(text => new IOException(text));
        // Login owns the external browser flow. Its output can contain private login URLs.
        var output = login.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
        var errors = login.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try
        {
            await login.WaitForExitAsync(token);
        }
        finally
        {
            if (!login.HasExited) login.Kill();
            await Task.WhenAll(output, errors);
        }
        if (login.ExitCode != 0)
            throw UiMessage.Resource("LoginExitCode", login.ExitCode).AsException(text => new IOException(text));
    }

    static IEnumerable<string> FromPath() =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(entry => entry.Trim().Trim('"')).Where(Path.IsPathFullyQualified)
            .Select(folder => Path.Combine(folder, "codex.exe"));

    static async Task<string?> FromWindowsPackageAsync(CancellationToken token)
    {
        var shell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        const string query = "(Get-AppxPackage -Name OpenAI.Codex | Select-Object -First 1).InstallLocation";
        var folder = await ProbeAsync(shell, ["-NoProfile", "-NonInteractive", "-Command", query], token);
        return Path.IsPathFullyQualified(folder) ? Path.Combine(folder, "app", "resources", "codex.exe") : null;
    }

    internal static ProcessStartInfo Command(string file, params string[] arguments)
    {
        var info = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        return info;
    }

    static async Task<string> ProbeAsync(string file, string[] arguments, CancellationToken token)
    {
        using var process = new Process { StartInfo = Command(file, arguments) };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(ProbeTimeout);
        try
        {
            process.Start();
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
            await Task.WhenAll(output, errors, process.WaitForExitAsync(timeout.Token)).WaitAsync(timeout.Token);
            return process.ExitCode == 0 ? (await output).Trim() : "";
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            token.ThrowIfCancellationRequested();
            return "";
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException) { return ""; }
    }
}
