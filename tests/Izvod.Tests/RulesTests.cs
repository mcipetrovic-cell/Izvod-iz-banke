using System.Text;
using Izvod.Core;

namespace Izvod.Tests;

public class RulesTests
{
    [Test("Препознавање пошиљалаца – тачна адреса, без обзира на велика/мала слова")]
    public void IdentifySenders()
    {
        Assert.Equal(Bank.Nlb, BankRules.Identify("ebankizvod@nlb.rs"));
        Assert.Equal(Bank.Raiffeisen, BankRules.Identify("RaiffeisenOnline@raiffeisenbank.rs"));
        Assert.Null(BankRules.Identify("ebankizvod@nlb.rs.evil.com"));
        Assert.Null(BankRules.Identify("izvod@nlb.rs"));
        Assert.Equal("ebankizvod@nlb.rs", BankRules.ExtractAddress("NLB Banka AD Beograd <ebankizvod@nlb.rs>"));
        Assert.Equal("RaiffeisenOnline@raiffeisenbank.rs", BankRules.ExtractAddress("RaiffeisenOnline@raiffeisenbank.rs"));
    }

    [Test("NLB: датум и рачун из назива „20261201 205000000012345678.pdf“")]
    public void ParseNlb()
    {
        var i = BankRules.Parse(Bank.Nlb, "20261201 205000000012345678.pdf", null, null);
        Assert.Equal("205000000012345678", i.Account);
        Assert.Equal(new DateOnly(2026, 12, 1), i.Date);
        Assert.Equal("NLB|205000000012345678|D20261201", BankRules.LogicalKey(Bank.Nlb, i, DateTimeOffset.Now));
    }

    [Test("Raiffeisen: рачун, број извода и датум из назива и тела поруке")]
    public void ParseRaiffeisen()
    {
        var body = "<table><tr><td><p>Period(Datum)/Period(Date):</p>\r\n</td><td>01.12.2026</td></tr></table>";
        var i = BankRules.Parse(Bank.Raiffeisen, "265000000098765432 Izvod br. 198-Realizovani.PDF",
            "Izvod po dinarskom racunu broj 265000000098765432", body);
        Assert.Equal("265000000098765432", i.Account);
        Assert.Equal("198", i.Number);
        Assert.Equal(new DateOnly(2026, 12, 1), i.Date);
        Assert.Equal("RBA|265000000098765432|N198/2026", BankRules.LogicalKey(Bank.Raiffeisen, i, DateTimeOffset.Now));
    }

    [Test("Штампају се само PDF прилози; XML и остало се одбацују, без обзира на MIME тип")]
    public void CandidatePartsOnlyPdf()
    {
        var m = new MailMessage
        {
            Parts =
            {
                new MailPart { PartId = "1", Filename = "a.PDF", MimeType = "application/pdf" },
                new MailPart { PartId = "2", Filename = "a.XML", MimeType = "application/soap+xml" },
                new MailPart { PartId = "3", Filename = "20261201 1.pdf", MimeType = "application/octet-stream" },
                new MailPart { PartId = "4", Filename = "logo.png", MimeType = "image/png" },
                new MailPart { PartId = "5", Filename = "", MimeType = "text/html" },
            },
        };
        var c = BankRules.CandidateParts(m).Select(p => p.PartId).ToList();
        Assert.Equal("1,3", string.Join(",", c));
    }

    [Test("Провера PDF формата: заглавље %PDF и %%EOF, величина")]
    public void PdfFormatCheck()
    {
        Assert.Null(PdfCheck.Check(FakeMail.Pdf("x")));
        Assert.NotNull(PdfCheck.Check(Encoding.ASCII.GetBytes("<html>не</html>")));
        Assert.NotNull(PdfCheck.Check(Encoding.ASCII.GetBytes("%PDF-1.4 прекинуто")));
        Assert.NotNull(PdfCheck.Check(Array.Empty<byte>()));
        Assert.NotNull(PdfCheck.Check(null));
    }

    [Test("Преглед фонтова у PDF-у (уграђени/неуграђени)")]
    public void FontSummary()
    {
        var pdf = Encoding.ASCII.GetBytes("%PDF-1.4\n<< /Type /Font /BaseFont /ABCDEF+ArialMT /FontDescriptor 5 0 R >>\n<< /FontFile2 9 0 R >>\n<< /BaseFont /Helvetica >>\n%%EOF");
        var s = PdfCheck.FontSummary(pdf);
        Assert.True(s.Contains("ABCDEF+ArialMT") && s.Contains("Helvetica") && s.Contains("Уграђених фонт-датотека: 1"), s);
    }

    private static MailMessage Msg(string from, params string[] authResults)
    {
        var m = new MailMessage();
        foreach (var a in authResults) m.Headers.Add(new MailHeader("Authentication-Results", a));
        m.Headers.Add(new MailHeader("From", from));
        return m;
    }

    [Test("Аутентичност: DMARC/DKIM pass за домен банке се прихвата")]
    public void AuthPass()
    {
        Assert.True(AuthVerifier.Verify(Msg("ebankizvod@nlb.rs", FakeMail.AuthPass("nlb.rs")), "nlb.rs").Ok);
        var dkimOnly = "mx.google.com; dkim=pass header.i=@mail.raiffeisenbank.rs header.s=x; spf=softfail smtp.mailfrom=bounce@other.com; dmarc=none";
        Assert.True(AuthVerifier.Verify(Msg("RaiffeisenOnline@raiffeisenbank.rs", dkimOnly), "raiffeisenbank.rs").Ok, "DKIM поддомен");
    }

    [Test("Аутентичност: лажни пошиљалац (само текст у From) се одбија")]
    public void AuthFail()
    {
        Assert.False(AuthVerifier.Verify(Msg("ebankizvod@nlb.rs", FakeMail.AuthFail("nlb.rs")), "nlb.rs").Ok, "SPF/DMARC fail");
        Assert.False(AuthVerifier.Verify(Msg("ebankizvod@nlb.rs"), "nlb.rs").Ok, "без заглавља");
        var otherDkim = "mx.google.com; dkim=pass header.i=@evil-nlb.rs; spf=pass smtp.mailfrom=a@evil.com; dmarc=fail header.from=nlb.rs";
        Assert.False(AuthVerifier.Verify(Msg("ebankizvod@nlb.rs", otherDkim), "nlb.rs").Ok, "DKIM туђег домена");
    }

    [Test("Аутентичност: подметнуто „pass“ заглавље испод Gmail-овог се игнорише")]
    public void AuthSpoofedHeaderIgnored()
    {
        var m = Msg("ebankizvod@nlb.rs", FakeMail.AuthFail("nlb.rs"), FakeMail.AuthPass("nlb.rs"));
        Assert.False(AuthVerifier.Verify(m, "nlb.rs").Ok, "користи се само највише заглавље");
        var notGoogle = Msg("ebankizvod@nlb.rs", "evil.example; dkim=pass header.i=@nlb.rs; dmarc=pass header.from=nlb.rs");
        Assert.False(AuthVerifier.Verify(notGoogle, "nlb.rs").Ok, "заглавље које није од mx.google.com");
    }

    [Test("Штампач: празан назив, непостојећи штампач, промењен драјвер и неспреман штампач блокирају штампу")]
    public void PrinterGuardRules()
    {
        var installed = new[] { "HP LaserJet 1010", "Canon" };
        var ok = new PrinterState { Exists = true, Ready = true, DriverName = "HP LaserJet 1010 HB" };
        Assert.Null(PrinterGuard.Check("HP LaserJet 1010", "HP LaserJet 1010 HB", installed, ok));
        Assert.NotNull(PrinterGuard.Check("", null, installed, ok), "празан назив = подразумевани штампач – забрањено");
        Assert.NotNull(PrinterGuard.Check("  ", null, installed, ok));
        Assert.NotNull(PrinterGuard.Check("HP LaserJet 1020", null, installed, ok), "непостојећи");
        Assert.NotNull(PrinterGuard.Check("hp laserjet 1010", null, installed, ok), "назив мора бити тачан");
        Assert.NotNull(PrinterGuard.Check("HP LaserJet 1010", "HP LaserJet 1010 HB", installed,
            new PrinterState { Exists = true, Ready = true, DriverName = "Canon Generic Plus UFR II" }), "промењен драјвер");
        Assert.NotNull(PrinterGuard.Check("HP LaserJet 1010", null, installed,
            new PrinterState { Exists = true, Ready = false, Problem = "Нема папира" }), "неспреман");
    }
}
