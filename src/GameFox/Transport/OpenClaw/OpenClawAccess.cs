using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Org.BouncyCastle.Math.EC.Rfc8032;

internal sealed class OpenClawAccess(string directory)
{
    internal const int Protocol = 4;
    const string ClientId = "gateway-client", Mode = "ui", Platform = "win32", Role = "operator";
    static readonly string[] Scopes = ["operator.read", "operator.write"];

    internal static Uri? Endpoint(string value)
    {
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) || uri.UserInfo.Length != 0 ||
            uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.Host.Length == 0) return null;
        bool local = uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            IPAddress.TryParse(uri.DnsSafeHost, out var ip) && IPAddress.IsLoopback(ip);
        return uri.Scheme == "wss" || local && uri.Scheme == "ws" ? uri : null;
    }

    string PathFor(Uri endpoint, string name) => Path.Combine(directory, "openclaw",
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(endpoint.AbsoluteUri))), name);
    byte[]? Read(Uri endpoint, string name)
    {
        var path = PathFor(endpoint, name);
        return File.Exists(path) ? ProtectedData.Unprotect(File.ReadAllBytes(path),
            Encoding.UTF8.GetBytes(endpoint.AbsoluteUri), DataProtectionScope.CurrentUser) : null;
    }
    void Write(Uri endpoint, string name, byte[] plain)
    {
        var path = PathFor(endpoint, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path + ".tmp", ProtectedData.Protect(plain, Encoding.UTF8.GetBytes(endpoint.AbsoluteUri), DataProtectionScope.CurrentUser));
        WindowsFileReplacement.Commit(path);
    }
    internal void SaveCredential(Uri endpoint, string kind, string value) =>
        Write(endpoint, "authorization", JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string> { [kind] = value }));

    static string Base64Url(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    Dictionary<string, string>? Credentials(Uri endpoint)
    {
        if (Read(endpoint, "authorization") is not { } stored) return null;
        var auth = JsonSerializer.Deserialize<Dictionary<string, string>>(stored);
        auth?.Remove("bootstrapToken"); // Earlier builds could save a one-time pairing credential.
        return auth is { Count: > 0 } ? auth : null;
    }

    internal string? MediaCredential(Uri endpoint)
    {
        var auth = Credentials(endpoint);
        return auth?.GetValueOrDefault("deviceToken") ?? auth?.GetValueOrDefault("token") ?? auth?.GetValueOrDefault("password");
    }

    internal object Connect(Uri endpoint, JsonElement challenge)
    {
        if (challenge.Field("nonce") is not { Length: > 0 } nonce || challenge.Number("ts") is not long signedAt || signedAt < 0)
            throw new IOException("OpenClaw returned an invalid device challenge.");
        var secret = Read(endpoint, "signing-key");
        if (secret == null)
        {
            secret = RandomNumberGenerator.GetBytes(Ed25519.SecretKeySize);
            Write(endpoint, "signing-key", secret);
        }
        try
        {
            var auth = Credentials(endpoint);
            var publicKey = new byte[Ed25519.PublicKeySize];
            Ed25519.GeneratePublicKey(secret, 0, publicKey, 0);
            var id = Convert.ToHexStringLower(SHA256.HashData(publicKey));
            var credential = auth?.GetValueOrDefault("token") ?? auth?.GetValueOrDefault("deviceToken");
            var payload = Encoding.UTF8.GetBytes(string.Join("|", "v3", id, ClientId, Mode, Role, string.Join(",", Scopes),
                signedAt.ToString(System.Globalization.CultureInfo.InvariantCulture), credential, nonce, Platform, ""));
            var signature = new byte[Ed25519.SignatureSize];
            Ed25519.Sign(secret, 0, payload, 0, payload.Length, signature, 0);
            return new { minProtocol = Protocol, maxProtocol = Protocol, client = new { id = ClientId, mode = Mode,
                displayName = "GameFox", version = typeof(OpenClawAccess).Assembly.GetName().Version!.ToString(), platform = Platform },
                role = Role, scopes = Scopes, auth, caps = new[] { "session-scoped-events", "roster-message-bodies-optional",
                    "chat-queue-status", "chat-only-assistant-text", "model-selection-policy" },
                device = new { id, publicKey = Base64Url(publicKey), signature = Base64Url(signature), signedAt, nonce } };
        }
        finally { CryptographicOperations.ZeroMemory(secret); }
    }

    internal bool Prompt(Uri endpoint)
    {
        const int FieldWidth = 400;
        using var dialog = new GameFoxForm { Text = "Authorize GameFox · " + endpoint.Authority, StartPosition = FormStartPosition.CenterParent,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimizeBox = false, MaximizeBox = false };
        var panel = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Padding = SettingsLayout.PagePadding };
        var kind = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "OpenClaw credential type" };
        kind.Items.AddRange(["Gateway token", "Gateway password"]); kind.SelectedIndex = 0;
        var value = new TextBox { UseSystemPasswordChar = true, Width = FieldWidth, AccessibleName = "Gateway credential" };
        var ok = new Button { Text = "Use credential", AutoSize = true, Enabled = false, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        value.TextChanged += (_, _) => ok.Enabled = !string.IsNullOrWhiteSpace(value.Text);
        panel.Controls.AddRange([new Label { AutoSize = true, Text = endpoint.AbsoluteUri }, kind, value, ok, cancel]);
        dialog.Controls.Add(panel); dialog.AcceptButton = ok; dialog.CancelButton = cancel;
        if (dialog.ShowDialog() != DialogResult.OK) return false;
        SaveCredential(endpoint, kind.SelectedIndex == 0 ? "token" : "password", value.Text);
        return true;
    }
}
