using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Izvod.Core;

namespace Izvod.Windows;

/// <summary>
/// OAuth 2.0 пријава на Google (Desktop клијент, PKCE, повратак на 127.0.0.1).
/// Тражи се ИСКЉУЧИВО дозвола gmail.readonly: апликација технички не може да брише, шаље
/// нити мења статус прочитаности порука.
/// </summary>
public sealed class GoogleOAuth
{
    public const string Scope = "https://www.googleapis.com/auth/gmail.readonly";
    private const string SecretClient = "google-client";
    private const string SecretRefresh = "google-refresh";

    private readonly HttpClient _http;
    private string? _accessToken;
    private DateTimeOffset _expires;

    public GoogleOAuth(HttpClient http) => _http = http;

    public static (string id, string secret)? LoadClient()
    {
        var raw = SecretStore.Read(SecretClient);
        if (raw is null) return null;
        var p = raw.Split('\n');
        return p.Length == 2 ? (p[0], p[1]) : null;
    }

    /// <summary>Учитава client_secret_*.json преузет са Google Cloud конзоле (тип „Desktop app“).</summary>
    public static void ImportClientJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement.TryGetProperty("installed", out var inst) ? inst
            : throw new InvalidOperationException("Датотека није Google OAuth клијент типа „Desktop app“ (нема одељка „installed“).");
        var id = inst.GetProperty("client_id").GetString();
        var secret = inst.GetProperty("client_secret").GetString();
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(secret)) throw new InvalidOperationException("Недостаје client_id или client_secret.");
        SecretStore.Write(SecretClient, id + "\n" + secret);
    }

    public static bool HasRefreshToken => SecretStore.Read(SecretRefresh) is not null;

    public static void SignOut() => SecretStore.Write(SecretRefresh, null);

    public async Task AuthorizeInteractiveAsync(string loginHint, CancellationToken ct)
    {
        var client = LoadClient() ?? throw new InvalidOperationException("Прво учитајте Google клијент (JSON).");
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var state = Base64Url(RandomNumberGenerator.GetBytes(16));

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var redirect = $"http://127.0.0.1:{port}/";
            var url = "https://accounts.google.com/o/oauth2/v2/auth" +
                      $"?client_id={Uri.EscapeDataString(client.id)}" +
                      $"&redirect_uri={Uri.EscapeDataString(redirect)}" +
                      "&response_type=code" +
                      $"&scope={Uri.EscapeDataString(Scope)}" +
                      $"&code_challenge={challenge}&code_challenge_method=S256" +
                      $"&state={state}&access_type=offline&prompt=consent" +
                      $"&login_hint={Uri.EscapeDataString(loginHint)}";
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            using var tcp = await listener.AcceptTcpClientAsync(timeout.Token);
            using var stream = tcp.GetStream();
            var buf = new byte[8192];
            var n = await stream.ReadAsync(buf, timeout.Token);
            var requestLine = Encoding.ASCII.GetString(buf, 0, n).Split("\r\n")[0];
            var path = requestLine.Split(' ').ElementAtOrDefault(1) ?? "/";
            var query = ParseQuery(path.Contains('?') ? path[(path.IndexOf('?') + 1)..] : "");

            var ok = query.TryGetValue("code", out var code) && query.GetValueOrDefault("state") == state;
            var html = ok
                ? "<h2>ИЗВОД: пријава је успела.</h2><p>Овај прозор можете затворити.</p>"
                : "<h2>ИЗВОД: пријава није успела.</h2><p>Вратите се у апликацију и покушајте поново.</p>";
            var body = Encoding.UTF8.GetBytes($"<html><head><meta charset='utf-8'></head><body style='font-family:Segoe UI'>{html}</body></html>");
            var head = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(head, timeout.Token);
            await stream.WriteAsync(body, timeout.Token);

            if (!ok) throw new InvalidOperationException("Пријава је одбијена или прекинута: " + query.GetValueOrDefault("error", "непознато"));

            var tokens = await PostTokenAsync(new Dictionary<string, string>
            {
                ["code"] = code!,
                ["client_id"] = client.id,
                ["client_secret"] = client.secret,
                ["redirect_uri"] = redirect,
                ["code_verifier"] = verifier,
                ["grant_type"] = "authorization_code",
            }, ct);
            var refresh = tokens.GetProperty("refresh_token").GetString()
                          ?? throw new InvalidOperationException("Google није вратио refresh token.");
            var scope = tokens.TryGetProperty("scope", out var sc) ? sc.GetString() ?? "" : "";
            if (scope.Split(' ').Any(s => s != Scope && s.Contains("mail", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Добијене су шире дозволе од „само читање“ – пријава је одбачена.");
            SecretStore.Write(SecretRefresh, refresh);
            SetAccess(tokens);
        }
        finally
        {
            listener.Stop();
        }
    }

    public async Task<string> GetAccessTokenAsync(CancellationToken ct, bool forceRefresh = false)
    {
        if (!forceRefresh && _accessToken is not null && DateTimeOffset.UtcNow < _expires) return _accessToken;
        var client = LoadClient() ?? throw new MailAccessException("Google клијент није подешен (Подешавања).");
        var refresh = SecretStore.Read(SecretRefresh) ?? throw new MailAccessException("Апликација није пријављена на Gmail (Подешавања → Пријави се).");
        try
        {
            var tokens = await PostTokenAsync(new Dictionary<string, string>
            {
                ["client_id"] = client.id,
                ["client_secret"] = client.secret,
                ["refresh_token"] = refresh,
                ["grant_type"] = "refresh_token",
            }, ct);
            SetAccess(tokens);
            return _accessToken!;
        }
        catch (OAuthException ex) when (ex.Error is "invalid_grant" or "unauthorized_client" or "invalid_client")
        {
            throw new MailAccessException("Приступ Gmail-у је опозван или је истекао. Поново се пријавите у Подешавањима.", ex);
        }
    }

    private void SetAccess(JsonElement tokens)
    {
        _accessToken = tokens.GetProperty("access_token").GetString();
        var secs = tokens.TryGetProperty("expires_in", out var e) ? e.GetInt32() : 3600;
        _expires = DateTimeOffset.UtcNow.AddSeconds(secs - 120);
    }

    private async Task<JsonElement> PostTokenAsync(Dictionary<string, string> form, CancellationToken ct)
    {
        using var resp = await _http.PostAsync("https://oauth2.googleapis.com/token", new FormUrlEncodedContent(form), ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
        {
            string? err = null;
            try { err = JsonDocument.Parse(text).RootElement.GetProperty("error").GetString(); } catch { }
            if ((int)resp.StatusCode >= 500) throw new HttpRequestException($"Google token: {(int)resp.StatusCode}");
            throw new OAuthException(err ?? resp.StatusCode.ToString());
        }
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static Dictionary<string, string> ParseQuery(string q) =>
        q.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2))
            .ToDictionary(p => Uri.UnescapeDataString(p[0]), p => p.Length > 1 ? Uri.UnescapeDataString(p[1].Replace('+', ' ')) : "");

    private static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

public sealed class OAuthException : Exception
{
    public string Error { get; }
    public OAuthException(string error) : base("OAuth: " + error) => Error = error;
}

/// <summary>Gmail API клијент – искључиво операције читања.</summary>
public sealed class GmailClient : IMailSource
{
    private const string Base = "https://gmail.googleapis.com/gmail/v1/users/me/";
    private readonly HttpClient _http;
    private readonly GoogleOAuth _auth;
    private readonly Func<string?> _expectedMailbox;
    private bool _mailboxVerified;

    public GmailClient(HttpClient http, GoogleOAuth auth, Func<string?> expectedMailbox)
    {
        _http = http;
        _auth = auth;
        _expectedMailbox = expectedMailbox;
    }

    public async Task<string> GetProfileEmailAsync(CancellationToken ct)
    {
        var json = await GetAsync("profile", ct);
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("emailAddress").GetString() ?? "";
    }

    public async Task<IReadOnlyList<string>> ListBankMessageIdsAsync(DateTimeOffset after, CancellationToken ct)
    {
        await VerifyMailboxAsync(ct);
        var all = new List<string>();
        string? page = null;
        var q = Uri.EscapeDataString(BankRules.GmailQuery(after));
        do
        {
            var url = $"messages?q={q}&includeSpamTrash=true&maxResults=100" + (page is null ? "" : $"&pageToken={Uri.EscapeDataString(page)}");
            var (ids, next) = GmailJson.ParseList(await GetAsync(url, ct));
            all.AddRange(ids);
            page = next;
        } while (page is not null && all.Count < 5000);
        return all;
    }

    public async Task<MailMessage> GetMessageAsync(string id, CancellationToken ct) =>
        GmailJson.ParseMessage(await GetAsync($"messages/{Uri.EscapeDataString(id)}?format=full", ct));

    public async Task<byte[]> GetAttachmentAsync(string messageId, string attachmentId, CancellationToken ct) =>
        GmailJson.ParseAttachment(await GetAsync($"messages/{Uri.EscapeDataString(messageId)}/attachments/{Uri.EscapeDataString(attachmentId)}", ct));

    private async Task VerifyMailboxAsync(CancellationToken ct)
    {
        if (_mailboxVerified) return;
        var expected = _expectedMailbox();
        var actual = await GetProfileEmailAsync(ct);
        if (!string.IsNullOrWhiteSpace(expected) && !string.Equals(expected.Trim(), actual, StringComparison.OrdinalIgnoreCase))
            throw new MailAccessException($"Пријављени Gmail налог ({actual}) није подешено сандуче ({expected}).");
        _mailboxVerified = true;
    }

    private async Task<string> GetAsync(string relative, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var token = await _auth.GetAccessTokenAsync(ct, forceRefresh: attempt > 0);
            using var req = new HttpRequestMessage(HttpMethod.Get, Base + relative);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var resp = await _http.SendAsync(req, ct);
            var text = await resp.Content.ReadAsStringAsync(ct);
            if (resp.IsSuccessStatusCode) return text;
            var code = (int)resp.StatusCode;
            if (code == 401 && attempt == 0) continue;
            if (code == 401 || code == 403)
                throw new MailAccessException($"Gmail је одбио приступ ({code}). Проверите пријаву у Подешавањима.");
            if (code == 404) throw new InvalidOperationException("Порука није пронађена у Gmail-у (404).");
            throw new HttpRequestException($"Gmail API: {code}");
        }
    }
}
