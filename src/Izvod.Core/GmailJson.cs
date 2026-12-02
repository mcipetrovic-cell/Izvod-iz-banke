using System.Text;
using System.Text.Json;

namespace Izvod.Core;

/// <summary>Претварање одговора Gmail API-ја (users.messages.get, format=full) у MailMessage.</summary>
public static class GmailJson
{
    public static MailMessage ParseMessage(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return ParseMessage(doc.RootElement);
    }

    public static MailMessage ParseMessage(JsonElement root)
    {
        var msg = new MailMessage
        {
            Id = root.GetProperty("id").GetString() ?? "",
            InternalDate = root.TryGetProperty("internalDate", out var idate) && long.TryParse(idate.GetString(), out var ms)
                ? DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime()
                : DateTimeOffset.MinValue,
        };

        if (!root.TryGetProperty("payload", out var payload)) return msg;

        if (payload.TryGetProperty("headers", out var headers))
            foreach (var h in headers.EnumerateArray())
                msg.Headers.Add(new MailHeader(h.GetProperty("name").GetString() ?? "", h.GetProperty("value").GetString() ?? ""));

        string? html = null, text = null;
        Walk(payload, msg, ref html, ref text);
        msg.BodyText = html ?? text;
        return msg;
    }

    private static void Walk(JsonElement part, MailMessage msg, ref string? html, ref string? text)
    {
        var mime = part.TryGetProperty("mimeType", out var mt) ? mt.GetString() ?? "" : "";
        var filename = part.TryGetProperty("filename", out var fn) ? fn.GetString() ?? "" : "";
        var partId = part.TryGetProperty("partId", out var pid) ? pid.GetString() ?? "" : "";
        part.TryGetProperty("body", out var body);

        if (!string.IsNullOrEmpty(filename))
        {
            var mp = new MailPart { PartId = partId, Filename = filename, MimeType = mime };
            if (body.ValueKind == JsonValueKind.Object)
            {
                if (body.TryGetProperty("attachmentId", out var aid)) mp.AttachmentId = aid.GetString();
                if (body.TryGetProperty("data", out var data) && data.GetString() is { Length: > 0 } d) mp.Data = DecodeBase64Url(d);
                if (body.TryGetProperty("size", out var size) && size.TryGetInt64(out var sz)) mp.Size = sz;
            }
            msg.Parts.Add(mp);
        }
        else if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("data", out var data) && data.GetString() is { Length: > 0 } d)
        {
            if (mime.Equals("text/html", StringComparison.OrdinalIgnoreCase) && html is null)
                html = Encoding.UTF8.GetString(DecodeBase64Url(d));
            else if (mime.Equals("text/plain", StringComparison.OrdinalIgnoreCase) && text is null)
                text = Encoding.UTF8.GetString(DecodeBase64Url(d));
        }

        if (part.TryGetProperty("parts", out var parts))
            foreach (var p in parts.EnumerateArray())
                Walk(p, msg, ref html, ref text);
    }

    public static byte[] DecodeBase64Url(string s)
    {
        var b = s.Replace('-', '+').Replace('_', '/').Replace("=", "");
        b += (b.Length % 4) switch { 2 => "==", 3 => "=", _ => "" };
        return Convert.FromBase64String(b);
    }

    public static (List<string> ids, string? nextPageToken) ParseList(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var ids = new List<string>();
        if (doc.RootElement.TryGetProperty("messages", out var msgs))
            foreach (var m in msgs.EnumerateArray())
                ids.Add(m.GetProperty("id").GetString()!);
        var next = doc.RootElement.TryGetProperty("nextPageToken", out var t) ? t.GetString() : null;
        return (ids, next);
    }

    public static byte[] ParseAttachment(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return DecodeBase64Url(doc.RootElement.GetProperty("data").GetString() ?? "");
    }
}
