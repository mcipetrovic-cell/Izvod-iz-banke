using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace Izvod.Core;

public sealed record StatementInfo(string? Account, string? Number, DateOnly? Date);

/// <summary>
/// Правила за препознавање извода. Утврђено на стварним порукама (децембар 2026):
///  - NLB:        ebankizvod@nlb.rs, један PDF прилог „yyyyMMdd РАЧУН.pdf“, MIME application/octet-stream.
///  - Raiffeisen: RaiffeisenOnline@raiffeisenbank.rs, PDF „РАЧУН Izvod br. N-Realizovani.PDF“ + XML (XML се не штампа).
/// </summary>
public static partial class BankRules
{
    public const string NlbAddress = "ebankizvod@nlb.rs";
    public const string RaiffeisenAddress = "raiffeisenonline@raiffeisenbank.rs";

    public static readonly string[] AllowedAttachmentExtensions = { ".pdf" };

    public static Bank? Identify(string? fromAddress)
    {
        if (string.IsNullOrWhiteSpace(fromAddress)) return null;
        var a = fromAddress.Trim();
        if (a.Equals(NlbAddress, StringComparison.OrdinalIgnoreCase)) return Bank.Nlb;
        if (a.Equals(RaiffeisenAddress, StringComparison.OrdinalIgnoreCase)) return Bank.Raiffeisen;
        return null;
    }

    public static string Domain(Bank bank) => bank switch
    {
        Bank.Nlb => "nlb.rs",
        Bank.Raiffeisen => "raiffeisenbank.rs",
        _ => throw new ArgumentOutOfRangeException(nameof(bank)),
    };

    public static string DisplayName(Bank bank) => bank switch
    {
        Bank.Nlb => "NLB Банка",
        Bank.Raiffeisen => "Raiffeisen банка",
        _ => bank.ToString(),
    };

    /// <summary>Gmail упит. Без „is:unread“ – обухвата и прочитане поруке.</summary>
    public static string GmailQuery(DateTimeOffset after) =>
        $"from:({NlbAddress} OR {RaiffeisenAddress}) after:{after.ToUnixTimeSeconds()}";

    /// <summary>Издваја адресу из „Име &lt;adresa@domen&gt;“ облика.</summary>
    public static string? ExtractAddress(string? fromHeader)
    {
        if (string.IsNullOrWhiteSpace(fromHeader)) return null;
        var m = AngleAddr().Match(fromHeader);
        if (m.Success) return m.Groups[1].Value.Trim();
        var t = fromHeader.Trim().Trim('"');
        return t.Contains('@') && !t.Contains(' ') ? t : null;
    }

    /// <summary>Делови поруке који би могли бити извод: само .pdf прилози (без обзира на MIME тип).</summary>
    public static IReadOnlyList<MailPart> CandidateParts(MailMessage msg) =>
        msg.Parts.Where(p =>
                !string.IsNullOrWhiteSpace(p.Filename) &&
                AllowedAttachmentExtensions.Contains(Path.GetExtension(p.Filename).ToLowerInvariant()))
            .ToList();

    public static StatementInfo Parse(Bank bank, string fileName, string? subject, string? bodyText)
    {
        if (bank == Bank.Nlb)
        {
            var m = NlbFile().Match(fileName.Trim());
            if (m.Success)
            {
                DateOnly? d = DateOnly.TryParseExact(m.Groups["d"].Value, "yyyyMMdd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var dd) ? dd : null;
                return new StatementInfo(m.Groups["acc"].Value, null, d);
            }
            return new StatementInfo(null, null, null);
        }

        string? acc = null, no = null;
        DateOnly? date = null;
        var f = RaiffFile().Match(fileName.Trim());
        if (f.Success)
        {
            acc = f.Groups["acc"].Value;
            no = f.Groups["no"].Value;
        }
        if (acc is null && subject is not null)
        {
            var s = RaiffSubject().Match(subject);
            if (s.Success) acc = s.Groups["acc"].Value;
        }
        if (bodyText is not null)
        {
            var b = RaiffBodyDate().Match(StripHtml(bodyText));
            if (b.Success && DateOnly.TryParseExact(b.Groups["d"].Value, "dd.MM.yyyy", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var dd))
                date = dd;
        }
        return new StatementInfo(acc, no, date);
    }

    /// <summary>
    /// Логички кључ: исти извод у другој датотеци/поруци има исти кључ.
    /// NLB: рачун + датум. Raiffeisen: рачун + број извода + година.
    /// </summary>
    public static string? LogicalKey(Bank bank, StatementInfo info, DateTimeOffset receivedAt)
    {
        if (info.Account is null) return null;
        if (bank == Bank.Nlb)
            return info.Date is null ? null : $"NLB|{info.Account}|D{info.Date:yyyyMMdd}";
        if (info.Number is null) return null;
        var year = info.Date?.Year ?? receivedAt.Year;
        return $"RBA|{info.Account}|N{info.Number}/{year}";
    }

    public static string StripHtml(string html)
    {
        var noTags = Tags().Replace(html, " ");
        noTags = WebUtility.HtmlDecode(noTags);
        return Spaces().Replace(noTags, " ").Trim();
    }

    [GeneratedRegex(@"<\s*([^<>\s]+@[^<>\s]+)\s*>")]
    private static partial Regex AngleAddr();

    [GeneratedRegex(@"^(?<d>\d{8})\s+(?<acc>\d{10,20})\.pdf$", RegexOptions.IgnoreCase)]
    private static partial Regex NlbFile();

    [GeneratedRegex(@"^(?<acc>\d{10,20})\s+Izvod\s+br\.?\s*(?<no>\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex RaiffFile();

    [GeneratedRegex(@"ra[cč]unu\s+broj\s+(?<acc>\d{10,20})", RegexOptions.IgnoreCase)]
    private static partial Regex RaiffSubject();

    [GeneratedRegex(@"Period\s*\(Date\)\s*:\s*(?<d>\d{2}\.\d{2}\.\d{4})", RegexOptions.IgnoreCase)]
    private static partial Regex RaiffBodyDate();

    [GeneratedRegex(@"<[^>]*>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
