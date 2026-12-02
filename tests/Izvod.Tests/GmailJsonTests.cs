using System.Text;
using Izvod.Core;

namespace Izvod.Tests;

public class GmailJsonTests
{
    private static string B64Url(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    [Test("Gmail API: структура поруке Raiffeisen (тело HTML + PDF + XML) – заглавља у изворном редоследу")]
    public void ParseRaiffeisenShape()
    {
        var json = $$$"""
        {
          "id": "18f0000000000abc",
          "internalDate": "1795000000000",
          "payload": {
            "partId": "", "mimeType": "multipart/mixed", "filename": "",
            "headers": [
              {"name": "Authentication-Results", "value": "{{{FakeMail.AuthPass("raiffeisenbank.rs")}}}"},
              {"name": "Authentication-Results", "value": "evil; dkim=pass"},
              {"name": "From", "value": "RaiffeisenOnline@raiffeisenbank.rs"},
              {"name": "Subject", "value": "Izvod po dinarskom racunu broj 265000000098765432"}
            ],
            "body": {"size": 0},
            "parts": [
              {"partId": "0", "mimeType": "text/html", "filename": "", "body": {"size": 10, "data": "{{{B64Url("<td>Period(Datum)/Period(Date):</td><td>01.12.2026</td>")}}}"}},
              {"partId": "1", "mimeType": "application/pdf", "filename": "265000000098765432 Izvod br. 198-Realizovani.PDF", "body": {"attachmentId": "ANGjdJ8", "size": 40000}},
              {"partId": "2", "mimeType": "application/soap+xml", "filename": "265000000098765432 Izvod br. 198-Realizovani.XML", "body": {"attachmentId": "ANGjdJ9", "size": 4000}}
            ]
          }
        }
        """;
        var m = GmailJson.ParseMessage(json);
        Assert.Equal("18f0000000000abc", m.Id);
        Assert.Equal(1795000000000L, m.InternalDate.ToUnixTimeMilliseconds());
        Assert.Equal(2, m.Parts.Count);
        Assert.Equal("ANGjdJ8", m.Parts[0].AttachmentId);
        Assert.True(m.HeadersNamed("Authentication-Results").First().StartsWith("mx.google.com"), "прво заглавље је Gmail-ово");
        Assert.True(AuthVerifier.Verify(m, "raiffeisenbank.rs").Ok);
        Assert.Equal(1, BankRules.CandidateParts(m).Count);
        var info = BankRules.Parse(Bank.Raiffeisen, m.Parts[0].Filename, m.Header("Subject"), m.BodyText);
        Assert.Equal(new DateOnly(2026, 12, 1), info.Date);
    }

    [Test("Gmail API: Base64URL декодирање и листа порука са страничењем")]
    public void Base64AndList()
    {
        Assert.Equal("ћирилица?>", Encoding.UTF8.GetString(GmailJson.DecodeBase64Url(B64Url("ћирилица?>"))));
        var (ids, next) = GmailJson.ParseList("""{"messages":[{"id":"a","threadId":"a"},{"id":"b","threadId":"b"}],"nextPageToken":"t2"}""");
        Assert.Equal("a,b", string.Join(",", ids));
        Assert.Equal("t2", next);
        var (empty, none) = GmailJson.ParseList("""{"resultSizeEstimate":0}""");
        Assert.Equal(0, empty.Count);
        Assert.Null(none);
    }
}
