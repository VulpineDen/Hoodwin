using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Org.BouncyCastle.Math.EC.Rfc8032;

internal sealed class OpenClawCredential(string kind, string value)
{
    internal string Kind { get; } = kind;
    internal string Value { get; } = value;
}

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
    readonly object authorizationGate = new();
    internal void SaveCredential(Uri endpoint, string kind, string value)
    {
        lock (authorizationGate)
            Write(endpoint, "authorization", JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string> { [kind] = value }));
    }

    internal bool RequiresSignIn(Uri endpoint) => File.Exists(PathFor(endpoint, "signed-out"));
    internal void CompleteSignIn(Uri endpoint)
    {
        if (RequiresSignIn(endpoint)) File.Delete(PathFor(endpoint, "signed-out"));
    }

    internal void ForgetSignIn(Uri endpoint)
    {
        // Keep this Gateway's device identity. A trusted device can receive a new
        // grant without a password, so automatic checks must await explicit sign-in.
        var path = PathFor(endpoint, "authorization");
        lock (authorizationGate)
        {
            File.Delete(path);
            File.Delete(path + ".tmp");
            File.WriteAllText(PathFor(endpoint, "signed-out"), "");
        }
    }

    static string Base64Url(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    Dictionary<string, string>? Credentials(Uri endpoint)
    {
        lock (authorizationGate)
        {
            if (Read(endpoint, "authorization") is not { } stored) return null;
            var auth = JsonSerializer.Deserialize<Dictionary<string, string>>(stored);
            if (auth != null && auth.Remove("bootstrapToken"))
            {
                if (auth.Count > 0) Write(endpoint, "authorization", JsonSerializer.SerializeToUtf8Bytes(auth));
                else
                {
                    var path = PathFor(endpoint, "authorization");
                    File.Delete(path + ".tmp");
                    File.Delete(path);
                }
            }
            return auth is { Count: > 0 } ? auth : null;
        }
    }

    internal string? MediaCredential(Uri endpoint)
    {
        if (RequiresSignIn(endpoint)) return null;
        var auth = Credentials(endpoint);
        return auth?.GetValueOrDefault("deviceToken") ?? auth?.GetValueOrDefault("token") ?? auth?.GetValueOrDefault("password");
    }

    internal object Connect(Uri endpoint, JsonElement challenge, OpenClawCredential? supplied = null)
    {
        if (challenge.Field("nonce") is not { Length: > 0 } nonce || challenge.Number("ts") is not long signedAt || signedAt < 0)
            throw UiMessage.Resource("OpenClawChallenge").AsException(text => new IOException(text));
        var secret = Read(endpoint, "signing-key");
        if (secret == null)
        {
            secret = RandomNumberGenerator.GetBytes(Ed25519.SecretKeySize);
            Write(endpoint, "signing-key", secret);
        }
        try
        {
            var auth = supplied == null ? Credentials(endpoint) : new Dictionary<string, string> { [supplied.Kind] = supplied.Value };
            var publicKey = new byte[Ed25519.PublicKeySize];
            Ed25519.GeneratePublicKey(secret, 0, publicKey, 0);
            var id = Convert.ToHexStringLower(SHA256.HashData(publicKey));
            var credential = auth?.GetValueOrDefault("token") ?? auth?.GetValueOrDefault("deviceToken");
            var payload = Encoding.UTF8.GetBytes(string.Join("|", "v3", id, ClientId, Mode, Role, string.Join(",", Scopes),
                signedAt.ToString(System.Globalization.CultureInfo.InvariantCulture), credential, nonce, Platform, ""));
            var signature = new byte[Ed25519.SignatureSize];
            Ed25519.Sign(secret, 0, payload, 0, payload.Length, signature, 0);
            return new { minProtocol = Protocol, maxProtocol = Protocol, client = new { id = ClientId, mode = Mode,
                displayName = "Hoodwin", version = typeof(OpenClawAccess).Assembly.GetName().Version!.ToString(), platform = Platform },
                role = Role, scopes = Scopes, auth, caps = new[] { "session-scoped-events", "roster-message-bodies-optional",
                    "chat-queue-status", "chat-only-assistant-text", "model-selection-policy", "tool-events" },
                device = new { id, publicKey = Base64Url(publicKey), signature = Base64Url(signature), signedAt, nonce } };
        }
        finally { CryptographicOperations.ZeroMemory(secret); }
    }
}
