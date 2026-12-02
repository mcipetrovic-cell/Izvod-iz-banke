using System.Text.RegularExpressions;

namespace Izvod.Core;

public sealed record AuthResult(bool Ok, string Summary);

/// <summary>
/// Провера аутентичности пошиљаоца на основу заглавља Authentication-Results које додаје Gmail (mx.google.com).
/// Користи се САМО највише (прво) заглавље – оно које је Gmail додао при пријему. Заглавља ниже у поруци
/// може да убаци пошиљалац и њима се не верује.
/// Прихвата се: DMARC pass за домен банке, ИЛИ DKIM pass потписан доменом банке,
/// ИЛИ SPF pass за усклађени домен (smtp.mailfrom на домену банке).
/// </summary>
public static partial class AuthVerifier
{
    public static AuthResult Verify(MailMessage msg, string bankDomain)
    {
        var fromAddr = BankRules.ExtractAddress(msg.Header("From"));
        var fromDomain = fromAddr?.Split('@').LastOrDefault();
        if (fromDomain is null || !fromDomain.Equals(bankDomain, StringComparison.OrdinalIgnoreCase))
            return new AuthResult(false, $"Адреса пошиљаоца не припада домену {bankDomain}.");

        var ar = msg.HeadersNamed("Authentication-Results").FirstOrDefault();
        if (ar is null)
            return new AuthResult(false, "Порука нема Gmail заглавље Authentication-Results.");

        var authserv = ar.Split(';', 2)[0].Trim();
        if (!authserv.StartsWith("mx.google.com", StringComparison.OrdinalIgnoreCase))
            return new AuthResult(false, $"Заглавље провере не потиче од Gmail-а ({authserv}).");

        bool dmarc = false, dkim = false, spf = false;
        var parts = new List<string>();
        foreach (var clause in ar.Split(';').Skip(1))
        {
            var m = Method().Match(clause);
            if (!m.Success) continue;
            var method = m.Groups[1].Value.ToLowerInvariant();
            var result = m.Groups[2].Value.ToLowerInvariant();
            var props = clause;
            switch (method)
            {
                case "dmarc":
                    var hf = Prop(props, "header.from");
                    if (result == "pass" && DomainMatches(hf, bankDomain, exact: true)) dmarc = true;
                    parts.Add($"DMARC {result}");
                    break;
                case "dkim":
                    var d = Prop(props, "header.d") ?? Prop(props, "header.i")?.Split('@').LastOrDefault();
                    var ok = result == "pass" && DomainMatches(d, bankDomain, exact: false);
                    if (ok) dkim = true;
                    parts.Add($"DKIM {result}{(d is null ? "" : $" ({d})")}");
                    break;
                case "spf":
                    var mf = Prop(props, "smtp.mailfrom")?.Split('@').LastOrDefault();
                    if (result == "pass" && DomainMatches(mf, bankDomain, exact: false)) spf = true;
                    parts.Add($"SPF {result}");
                    break;
            }
        }

        var summary = parts.Count == 0 ? "Нема резултата провере." : string.Join("; ", parts);
        var okAll = dmarc || dkim || spf;
        return new AuthResult(okAll, okAll ? summary : $"Пошиљалац није потврђен: {summary}");
    }

    private static string? Prop(string clause, string name)
    {
        var m = Regex.Match(clause, Regex.Escape(name) + @"\s*=\s*""?([^\s;""()]+)", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.Trim().TrimStart('@') : null;
    }

    private static bool DomainMatches(string? d, string bankDomain, bool exact)
    {
        if (string.IsNullOrWhiteSpace(d)) return false;
        d = d.Trim().TrimEnd('.');
        if (d.Equals(bankDomain, StringComparison.OrdinalIgnoreCase)) return true;
        return !exact && d.EndsWith("." + bankDomain, StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"^\s*(dkim|spf|dmarc)\s*=\s*(\w+)", RegexOptions.IgnoreCase)]
    private static partial Regex Method();
}
