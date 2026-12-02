using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Printing;
using System.Management;
using Izvod.Core;
using Izvod.Data;
using Izvod.Windows;

namespace Izvod.Tests;

/// <summary>
/// Тестови на стварном Windows реду за штампу. Пре покретања CI прави три виртуелна штампача
/// (Microsoft Print To PDF, излаз у датотеку):
///   IZVOD-TEST-HP    → C:\izvodtest\hp-out.pdf     (у улози HP LaserJet 1010)
///   IZVOD-TEST-CANON → C:\izvodtest\canon-out.pdf  (у улози Canon-а, ПОДРАЗУМЕВАНИ штампач)
///   IZVOD-TEST-GEN   → C:\izvodtest\gen.pdf        (прави пробне „изводе“ са српским словима)
/// </summary>
public class PrintIntegrationTests
{
    public const string Hp = "IZVOD-TEST-HP";
    public const string Canon = "IZVOD-TEST-CANON";
    public const string Gen = "IZVOD-TEST-GEN";
    public static readonly string Dir = @"C:\izvodtest";
    public static readonly string HpOut = Path.Combine(Dir, "hp-out.pdf");
    public static readonly string CanonOut = Path.Combine(Dir, "canon-out.pdf");
    public static readonly string GenOut = Path.Combine(Dir, "gen.pdf");
    public static string Results => Environment.GetEnvironmentVariable("IZVOD_RESULTS") ?? Path.Combine(Dir, "results");

    private static readonly WindowsPrinterBackend Backend = new();
    private static readonly Dictionary<string, byte[]> Statements = new();

    // ------------------------------------------------------------------ помоћне функције

    private static void WaitQueueEmpty(string printer, int seconds = 90)
    {
        var until = DateTime.Now.AddSeconds(seconds);
        while (DateTime.Now < until)
        {
            if (JobCount(printer) == 0) return;
            Thread.Sleep(500);
        }
        throw new AssertException($"Ред штампача {printer} се није испразнио за {seconds} с.");
    }

    public static int JobCount(string printer)
    {
        using var s = new ManagementObjectSearcher("SELECT Name FROM Win32_PrintJob");
        return s.Get().Cast<ManagementObject>().Count(o => ((o["Name"] as string) ?? "").StartsWith(printer + ",", StringComparison.Ordinal));
    }

    private static byte[] WaitFile(string path, int seconds = 60)
    {
        var until = DateTime.Now.AddSeconds(seconds);
        long last = -1;
        while (DateTime.Now < until)
        {
            if (File.Exists(path))
            {
                var len = new FileInfo(path).Length;
                if (len > 0 && len == last)
                {
                    try { return File.ReadAllBytes(path); } catch (IOException) { }
                }
                last = len;
            }
            Thread.Sleep(700);
        }
        throw new AssertException($"Датотека {path} није настала за {seconds} с.");
    }

    private static void InvokePrinter(string printer, string method)
    {
        using var s = new ManagementObjectSearcher($"SELECT * FROM Win32_Printer WHERE Name = '{printer}'");
        foreach (ManagementObject o in s.Get()) using (o) o.InvokeMethod(method, null);
    }

    private static void Clear(string path) { if (File.Exists(path)) File.Delete(path); }

    /// <summary>Прави PDF „извод“ са векторским текстом (фонтови уграђени) штампањем на Microsoft Print To PDF.</summary>
    private static byte[] MakeStatementPdf(string title, int number)
    {
        Clear(GenOut);
        using var pd = new PrintDocument();
        pd.PrinterSettings.PrinterName = Gen;
        pd.PrintController = new StandardPrintController();
        pd.DocumentName = "gen-" + number;
        pd.PrintPage += (_, e) =>
        {
            var g = e.Graphics!;
            float y = 60;
            void L(string t, float size, FontStyle st = FontStyle.Regular, string fam = "Arial")
            {
                using var f = new Font(fam, size, st);
                g.DrawString(t, f, Brushes.Black, 60, y);
                y += f.GetHeight(g) + 6;
            }
            L(title, 16, FontStyle.Bold);
            L($"IZVOD BR. {number} / ИЗВОД БР. {number}", 12, FontStyle.Bold);
            L("Račun: 265-0000000987654-32   Датум: 01.12.2026", 10);
            L("Ћирилица: А Б В Г Д Ђ Е Ж З И Ј К Л Љ М Н Њ О П Р С Т Ћ У Ф Х Ц Ч Џ Ш", 10);
            L("ћирилица: а б в г д ђ е ж з и ј к л љ м н њ о п р с т ћ у ф х ц ч џ ш", 10);
            L("Latinica: A B C Č Ć D Dž Đ E F G H I J K L Lj M N Nj O P R S Š T U V Z Ž", 10);
            L("latinica: a b c č ć d dž đ e f g h i j k l lj m n nj o p r s š t u v z ž", 10);
            L("Nalogodavac: Đorđe Šćepanović, Čačak – Žiro račun   Iznos: 12.345,67 RSD", 9, FontStyle.Regular, "Courier New");
            L("Сврха: Уплата накнаде – Ђурђевдан, Љубљана, Њујорк, Џеп", 9, FontStyle.Regular, "Times New Roman");
            for (var i = 0; i < 25; i++)
                L($"{i + 1,3}  01.12.2026  Uplata/Исплата  {1000 + i * 37,10:N2}  Šifra 221  Ž-{i:D4}", 8, FontStyle.Regular, "Courier New");
            e.HasMorePages = false;
        };
        pd.Print();
        WaitQueueEmpty(Gen);
        var bytes = WaitFile(GenOut);
        File.Copy(GenOut, Path.Combine(Results, $"ulaz-izvod-{number}.pdf"), true);
        return bytes;
    }

    private static void SavePng(byte[] pdf, string name)
    {
        using var doc = LoadedPdf.Load(pdf);
        using var bmp = doc.RenderPage(0, 1240); // ~150 dpi за A4
        bmp.Save(Path.Combine(Results, name), ImageFormat.Png);
    }

    private static Rig2 NewRig(string printerName = Hp)
    {
        var db = Path.Combine(Dir, $"test-{Guid.NewGuid():N}.db");
        var store = new SqliteStore(db);
        store.SetSetting(SettingKeys.StartDate, "2026-12-01");
        store.SetSetting(SettingKeys.PrinterName, printerName);
        var mail = new FakeMail();
        var archive = new DpapiArchive(Path.Combine(Dir, "arhiva-" + Guid.NewGuid().ToString("N")));
        var clock = new FakeClock();
        return new Rig2(store, mail, archive, clock, new Processor(store, mail, Backend, archive, clock), db);
    }

    public sealed record Rig2(SqliteStore Store, FakeMail Mail, DpapiArchive Archive, FakeClock Clock, Processor P, string Db);

    // ------------------------------------------------------------------ тестови

    [Test("Окружење: виртуелни „Canon“ је ПОДРАЗУМЕВАНИ штампач, „HP“ постоји")]
    public void Environment_()
    {
        Directory.CreateDirectory(Results);
        var hp = Backend.GetState(Hp);
        var canon = Backend.GetState(Canon);
        Assert.True(hp.Exists, "HP постоји");
        Assert.True(canon.IsDefault, "Canon је подразумевани");
        Assert.False(hp.IsDefault, "HP није подразумевани");
        Assert.True(hp.Ready, "HP спреман: " + hp.Problem);
        File.WriteAllText(Path.Combine(Results, "okruzenje.txt"),
            $"HP: {hp.DriverName} / {hp.PortName}\nCanon: {canon.DriverName} / {canon.PortName} (подразумевани)\nOS: {Environment.OSVersion}\n");
    }

    [Test("Прављење пробних PDF извода са српском ћирилицом и латиницом (уграђени фонтови)")]
    public void MakeInputs()
    {
        Statements["nlb"] = MakeStatementPdf("NLB Banka – izvod (test)", 501);
        Statements["rba"] = MakeStatementPdf("Raiffeisen banka – izvod (test)", 198);
        Statements["rec"] = MakeStatementPdf("Opоравак – izvod (test)", 777);
        Assert.Null(PdfCheck.Check(Statements["nlb"]), "исправан PDF");
        Assert.True(Backend.ValidatePdf(Statements["nlb"]) >= 1, "Windows.Data.Pdf отвара PDF");
        SavePng(Statements["nlb"], "ulaz-izvod-501.png");
    }

    [Test("Штампа извода (растер 600 dpi) иде ИСКЉУЧИВО на HP иако је Canon подразумевани")]
    public void PrintGoesOnlyToHp()
    {
        Clear(HpOut);
        Clear(CanonOut);
        var pages = Backend.Submit(Hp, "IZVOD-TEST-DIRECT-1", Statements["nlb"], CancellationToken.None);
        Assert.Equal(1, pages, "број страна");
        WaitQueueEmpty(Hp);
        var outPdf = WaitFile(HpOut);
        Assert.False(File.Exists(CanonOut), "ништа није отишло на Canon");
        File.Copy(HpOut, Path.Combine(Results, "izlaz-hp-izvod-501.pdf"), true);
        SavePng(outPdf, "izlaz-hp-izvod-501.png");
    }

    [Test("Непостојећи штампач и празан назив: одбијено ПРЕ слања, ништа у редовима, ништа на Canon-у")]
    public void NoFallback()
    {
        Clear(CanonOut);
        var e1 = Assert.Throws<PrintSubmitException>(() => Backend.Submit("HP LaserJet 1010 (не постоји)", "IZVOD-X", Statements["nlb"], CancellationToken.None));
        Assert.True(e1.NotSubmitted, "сигурно није послато");
        var e2 = Assert.Throws<PrintSubmitException>(() => Backend.Submit("", "IZVOD-Y", Statements["nlb"], CancellationToken.None));
        Assert.True(e2.NotSubmitted);
        Thread.Sleep(3000);
        Assert.Equal(0, JobCount(Canon), "Canon ред празан");
        Assert.False(File.Exists(CanonOut), "Canon излаз не постоји");
    }

    [Test("Паузиран штампач се препознаје као неспреман")]
    public void PausedPrinterDetected()
    {
        InvokePrinter(Hp, "Pause");
        try
        {
            Thread.Sleep(1000);
            var st = Backend.GetState(Hp);
            Assert.False(st.Ready, "неспреман");
            Assert.NotNull(st.Problem);
        }
        finally
        {
            InvokePrinter(Hp, "Resume");
        }
    }

    [Test("Цео ток (SQLite + DPAPI архива + Windows ред): штампач паузиран → изводи чекају; наставак → штампају се по једном")]
    public async Task EndToEndPausedThenResumed()
    {
        var r = NewRig();
        r.Mail.AddNlb(r.Clock.Now.AddHours(-5), "205000000012345678", "20261201", Statements["nlb"]);
        r.Mail.AddRaiffeisen(r.Clock.Now.AddHours(-6), "265000000098765432", 198, "01.12.2026", Statements["rba"]);
        Clear(CanonOut);
        InvokePrinter(Hp, "Pause");
        try
        {
            Thread.Sleep(1000);
            await r.P.RunCycleAsync(true);
            Assert.Equal(2, r.Store.GetByStatus(StatementStatus.Pending).Count, "чекају у апликацији");
            Assert.Equal(0, JobCount(Hp), "ништа није послато у ред док је штампач паузиран");
        }
        finally
        {
            InvokePrinter(Hp, "Resume");
        }
        Thread.Sleep(1000);
        await r.P.RunCycleAsync(true);
        WaitQueueEmpty(Hp);
        await r.P.RunCycleAsync(true);
        Assert.Equal(2, r.Store.GetByStatus(StatementStatus.Printed).Count, "оба предата штампачу");
        await r.P.RunCycleAsync(true);
        Assert.Equal(2, r.Store.Query(new StatementQuery()).Sum(x => x.PrintCount), "сваки по једном");
        Assert.False(File.Exists(CanonOut), "ништа на Canon-у");
        // архива је шифрована (у датотеци нема „%PDF“)
        var rec = r.Store.GetByStatus(StatementStatus.Printed)[0];
        var raw = File.ReadAllBytes(rec.ArchivePath!);
        Assert.True(!System.Text.Encoding.ASCII.GetString(raw).Contains("%PDF"), "архива није у читљивом облику");
        Assert.Equal(rec.Sha256, PdfCheck.Sha256(r.Archive.Load(rec.ArchivePath)!), "DPAPI дешифровање");
        r.Store.Dispose();
    }

    [Test("Неочекивано гашење током штампе: после рестарта посао се проналази у Windows реду, без дупликата")]
    public async Task CrashRecoveryWithRealSpooler()
    {
        var r = NewRig();
        r.Mail.AddNlb(r.Clock.Now.AddHours(-1), "205000000012345678", "20261201", Statements["rec"]);
        InvokePrinter(Hp, "Pause");
        try
        {
            // 1) преузимање (штампач паузиран – извод чека)
            await r.P.RunCycleAsync(true);
            var rec = r.Store.GetByStatus(StatementStatus.Pending).Single();
            // 2) симулација: апликација је уписала „Шаље се“, послала посао у ред и пала пре уписа резултата
            rec.Status = StatementStatus.Submitting;
            rec.PrintCount = 1;
            rec.PrinterName = Hp;
            rec.JobName = $"IZVOD-{rec.Id:D6}-1";
            rec.SubmittedAt = DateTimeOffset.Now;
            r.Store.Update(rec);
            Backend.Submit(Hp, rec.JobName, Statements["rec"], CancellationToken.None);
            Assert.Equal(1, Backend.FindJobs(Hp, rec.JobName).Count, "посао је у реду");
            r.Store.Dispose();

            // 3) „рестарт“: нова веза са базом, нови Processor
            using var store2 = new SqliteStore(r.Db);
            var p2 = new Processor(store2, r.Mail, Backend, r.Archive, r.Clock);
            await p2.RecoverAsync();
            await p2.RunCycleAsync(true);
            await p2.RunCycleAsync(true);
            var after = store2.Get(rec.Id)!;
            Assert.Equal(StatementStatus.Queued, after.Status, "праћен као посао у реду");
            Assert.Equal(1, JobCount(Hp), "у Windows реду је тачно један посао");

            InvokePrinter(Hp, "Resume");
            WaitQueueEmpty(Hp);
            await p2.RunCycleAsync(true);
            Assert.Equal(StatementStatus.Printed, store2.Get(rec.Id)!.Status);
            Assert.Equal(1, store2.Get(rec.Id)!.PrintCount);
        }
        finally
        {
            InvokePrinter(Hp, "Resume");
        }
    }

    [Test("Посао обрисан из Windows реда пре штампе: извод „За проверу“, нема аутоматског поновног слања")]
    public async Task JobCancelledByUser()
    {
        var r = NewRig();
        r.Mail.AddNlb(r.Clock.Now.AddHours(-1), "205000000012345699", "20261201", Statements["nlb"]);
        InvokePrinter(Hp, "Pause");
        try
        {
            await r.P.RunCycleAsync(true); // штампач паузиран → извод чека у апликацији
            var rec = r.Store.GetByStatus(StatementStatus.Pending).Single();
            // посао у реду (паузиран штампач задржава посао)
            rec.Status = StatementStatus.Submitting; rec.PrintCount = 1; rec.PrinterName = Hp; rec.JobName = $"IZVOD-{rec.Id:D6}-1";
            r.Store.Update(rec);
            Backend.Submit(Hp, rec.JobName, Statements["nlb"], CancellationToken.None);
            rec.Status = StatementStatus.Queued;
            r.Store.Update(rec);
            await r.P.RunCycleAsync(false);
            Assert.Equal(StatementStatus.Queued, r.Store.Get(rec.Id)!.Status);
            // корисник брише посао из реда
            using (var s = new ManagementObjectSearcher($"SELECT * FROM Win32_PrintJob WHERE Document = '{rec.JobName}'"))
                foreach (ManagementObject o in s.Get()) using (o) o.Delete();
            Thread.Sleep(1500);
            await r.P.RunCycleAsync(false);
            var after = r.Store.Get(rec.Id)!;
            Assert.Equal(StatementStatus.NeedsReview, after.Status);
            InvokePrinter(Hp, "Resume");
            await r.P.RunCycleAsync(false);
            Assert.Equal(1, r.Store.Get(rec.Id)!.PrintCount, "нема аутоматског поновног слања");
        }
        finally
        {
            InvokePrinter(Hp, "Resume");
            r.Store.Dispose();
        }
    }

    [Test("Више извода истовремено кроз прави ред (5): сваки тачно једном")]
    public async Task ManyThroughRealQueue()
    {
        var r = NewRig();
        for (var i = 0; i < 5; i++)
        {
            var bytes = Statements["nlb"].Concat(System.Text.Encoding.ASCII.GetBytes($"\n%izvod-{i}\n%%EOF\n")).ToArray();
            r.Mail.AddNlb(r.Clock.Now.AddMinutes(-60 + i), $"20500000001234560{i}", "20261201", bytes);
        }
        await r.P.RunCycleAsync(true);
        WaitQueueEmpty(Hp);
        await r.P.RunCycleAsync(true);
        var all = r.Store.Query(new StatementQuery());
        Assert.Equal(5, all.Count);
        Assert.True(all.All(x => x.Status == StatementStatus.Printed && x.PrintCount == 1), string.Join(",", all.Select(x => x.Status)));
        r.Store.Dispose();
    }

    [Test("Пробна страна (сва слова) – штампа на HP и слика за преглед")]
    public void TestPage()
    {
        Clear(HpOut);
        Backend.PrintTestPage(Hp, "IZVOD-PROBA-CI");
        WaitQueueEmpty(Hp);
        var pdf = WaitFile(HpOut);
        File.Copy(HpOut, Path.Combine(Results, "izlaz-hp-proba.pdf"), true);
        SavePng(pdf, "izlaz-hp-proba.png");
    }

    [Test("Шифровано чување тајних података (DPAPI)")]
    public void Secrets()
    {
        AppPaths.OverrideRoot(Path.Combine(Dir, "approot"));
        AppPaths.EnsureCreated();
        SecretStore.Write("probni", "тајна-вредност");
        Assert.Equal("тајна-вредност", SecretStore.Read("probni"));
        var raw = File.ReadAllBytes(Path.Combine(AppPaths.Secrets, "probni.bin"));
        Assert.False(System.Text.Encoding.UTF8.GetString(raw).Contains("тајна"), "није у читљивом облику");
        SecretStore.Write("probni", null);
        Assert.Null(SecretStore.Read("probni"));
    }
}
