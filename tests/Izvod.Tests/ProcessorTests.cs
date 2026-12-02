using Izvod.Core;

namespace Izvod.Tests;

public class ProcessorTests
{
    private const string NlbAcc = "205000000012345678";
    private const string RbaAcc = "265000000098765432";

    [Test("Пријем извода обе банке: штампа се по један PDF, XML и тело поруке се не штампају")]
    public async Task BothBanksPrintedOnce()
    {
        var r = new Rig();
        r.Mail.AddNlb(r.T(2, 3, 6), NlbAcc, "20261201", FakeMail.Pdf("nlb-1"));
        r.Mail.AddRaiffeisen(r.T(2, 2, 49), RbaAcc, 198, "01.12.2026", FakeMail.Pdf("rba-198"));
        await r.Cycle();

        Assert.Equal(2, r.Printer.Submitted.Count, "број послатих послова");
        Assert.True(r.Printer.Submitted.All(s => s.Printer == FakePrinter.Hp), "само HP");
        Assert.Equal(2, r.Store.All.Count, "евидентирана су само 2 PDF-а (без XML)");
        Assert.True(r.Store.All.All(x => x.Status == StatementStatus.Printed), "статус Предато штампачу");
        var rba = r.Store.All.Single(x => x.Bank == Bank.Raiffeisen);
        Assert.Equal("198", rba.StatementNumber);
        Assert.Equal(new DateOnly(2026, 12, 1), rba.StatementDate);
        // по реду пријема: Raiffeisen (02:49) пре NLB (03:06)
        Assert.Equal($"IZVOD-{rba.Id:D6}-1", r.Printer.Submitted[0].Doc, "прво се штампа раније примљен извод");
    }

    [Test("Canon је подразумевани штампач: штампа иде ИСКЉУЧИВО на HP")]
    public async Task CanonDefaultNeverUsed()
    {
        var r = new Rig();
        Assert.True(r.Printer.Printers[FakePrinter.Canon].IsDefault, "Canon је подразумевани");
        for (var i = 0; i < 3; i++) r.Mail.AddNlb(r.T(2, 3, i), NlbAcc + i, "20261201", FakeMail.Pdf("n" + i));
        await r.Cycle();
        Assert.Equal(3, r.Printer.Submitted.Count);
        Assert.Equal(0, r.Printer.Submitted.Count(s => s.Printer != FakePrinter.Hp), "послови на другим штампачима");
    }

    [Test("HP штампач уклоњен/преименован: ништа се не штампа (ни на Canon), изводи чекају")]
    public async Task MissingHpNoFallback()
    {
        var r = new Rig();
        r.Printer.Printers.Remove(FakePrinter.Hp);
        r.Mail.AddNlb(r.T(2, 3), NlbAcc, "20261201", FakeMail.Pdf("a"));
        await r.Cycle();
        await r.Cycle();
        Assert.Equal(0, r.Printer.Submitted.Count, "нема слања ни на један штампач");
        var rec = r.Store.All.Single();
        Assert.Equal(StatementStatus.Pending, rec.Status);
        Assert.True(rec.Note!.Contains("није пронађен"), "разлог је видљив кориснику: " + rec.Note);
    }

    [Test("Празан назив штампача у подешавањима: ништа се не штампа")]
    public async Task BlankPrinterNoPrint()
    {
        var r = new Rig();
        r.Store.SetSetting(SettingKeys.PrinterName, "");
        r.Mail.AddNlb(r.T(2, 3), NlbAcc, "20261201", FakeMail.Pdf("a"));
        await r.Cycle();
        Assert.Equal(0, r.Printer.Submitted.Count);
    }

    [Test("Промењен драјвер наменског штампача: штампа се блокира до потврде")]
    public async Task DriverChangedBlocks()
    {
        var r = new Rig();
        r.Printer.Printers[FakePrinter.Hp].DriverName = "Canon Generic Plus UFR II";
        r.Mail.AddNlb(r.T(2, 3), NlbAcc, "20261201", FakeMail.Pdf("a"));
        await r.Cycle();
        Assert.Equal(0, r.Printer.Submitted.Count);
        Assert.True(r.Store.All.Single().Note!.Contains("Драјвер"));
    }

    [Test("Пријем више извода истовремено (10): сваки се штампа тачно једном, по реду пријема")]
    public async Task ManyAtOnce()
    {
        var r = new Rig();
        for (var i = 0; i < 10; i++)
            r.Mail.AddRaiffeisen(r.T(2, 1, 50 - i), RbaAcc, 190 + i, "01.12.2026", FakeMail.Pdf("m" + i));
        await r.Cycle();
        Assert.Equal(10, r.Printer.Submitted.Count);
        Assert.Equal(10, r.Printer.Submitted.Select(s => s.Doc).Distinct().Count(), "различити послови");
        var order = r.Printer.Submitted.Select(s => r.Store.Get(long.Parse(s.Doc.Split('-')[1]))!.ReceivedAt).ToList();
        Assert.True(order.SequenceEqual(order.OrderBy(x => x)), "редослед по времену пријема");
        await r.Cycle();
        Assert.Equal(10, r.Printer.Submitted.Count, "други циклус не штампа ништа");
    }

    [Test("Поновни пријем исте поруке и рестарт апликације: нема поновне штампе")]
    public async Task SameMessageAgainAndRestart()
    {
        var r = new Rig();
        r.Mail.AddNlb(r.T(2, 3), NlbAcc, "20261201", FakeMail.Pdf("a"));
        await r.Cycle();
        r.Store.ForgetSeen(); // као да је евиденција прегледаних порука изгубљена
        r.Restart();
        await r.P.RecoverAsync();
        await r.Cycle();
        await r.Cycle();
        Assert.Equal(1, r.Printer.Submitted.Count);
        Assert.Equal(1, r.Store.All.Count);
    }

    [Test("Исти извод (исти садржај) стигне у новој поруци: евидентира се као дупликат и НЕ штампа")]
    public async Task SameContentNewMessage()
    {
        var r = new Rig();
        var pdf = FakeMail.Pdf("same");
        r.Mail.AddNlb(r.T(2, 3), NlbAcc, "20261201", pdf);
        await r.Cycle();
        r.Mail.AddNlb(r.T(2, 9), NlbAcc, "20261201", pdf);
        await r.Cycle();
        Assert.Equal(1, r.Printer.Submitted.Count);
        Assert.Equal(StatementStatus.Duplicate, r.Store.All.Last().Status);
    }

    [Test("Исти број/датум извода, а различит садржај: за проверу, не штампа се аутоматски")]
    public async Task SameKeyDifferentContent()
    {
        var r = new Rig();
        r.Mail.AddRaiffeisen(r.T(2, 2), RbaAcc, 198, "01.12.2026", FakeMail.Pdf("v1"));
        await r.Cycle();
        r.Mail.AddRaiffeisen(r.T(2, 9), RbaAcc, 198, "01.12.2026", FakeMail.Pdf("v2"));
        await r.Cycle();
        Assert.Equal(1, r.Printer.Submitted.Count);
        Assert.Equal(StatementStatus.NeedsReview, r.Store.All.Last().Status);
    }

    [Test("Пад апликације после уписа „Шаље се“, посао ЈЕСТЕ у реду: прати се, без новог посла")]
    public async Task CrashAfterSubmitJobInQueue()
    {
        var r = new Rig();
        r.Printer.HoldJobs = true;
        r.Mail.AddNlb(r.T(2, 3), NlbAcc, "20261201", FakeMail.Pdf("a"));
        await r.Cycle();
        // симулација: апликација је пала пре него што је уписала „У реду“
        var rec = r.Store.All.Single();
        rec.Status = StatementStatus.Submitting;
        r.Store.Update(rec);

        r.Restart();
        await r.P.RecoverAsync();
        await r.Cycle();
        Assert.Equal(StatementStatus.Queued, r.Store.All.Single().Status);
        Assert.Equal(1, r.Printer.Submitted.Count, "нема новог посла");
        Assert.Equal(1, r.Printer.QueueCount(FakePrinter.Hp), "у Windows реду је један посао");
        r.Printer.CompleteAll();
        await r.Cycle();
        Assert.Equal(StatementStatus.Printed, r.Store.All.Single().Status);
    }

    [Test("Пад апликације током слања, посао НИЈЕ у реду: „За проверу“, никад аутоматско поновно штампање")]
    public async Task CrashAfterSubmitUnknownOutcome()
    {
        var r = new Rig();
        r.Mail.AddNlb(r.T(2, 3), NlbAcc, "20261201", FakeMail.Pdf("a"));
        await r.Cycle();
        var rec = r.Store.All.Single();
        rec.Status = StatementStatus.Submitting;
        r.Store.Update(rec);

        r.Restart();
        await r.P.RecoverAsync();
        for (var i = 0; i < 3; i++) await r.Cycle();
        Assert.Equal(StatementStatus.NeedsReview, r.Store.All.Single().Status);
        Assert.Equal(1, r.Printer.Submitted.Count);
    }

    [Test("Грешка драјвера после почетка слања: ако посао постоји – прати се; ако не постоји – за проверу")]
    public async Task AmbiguousSubmitError()
    {
        var r = new Rig();
        r.Printer.ThrowAfterSpool = true;
        r.Mail.AddNlb(r.T(2, 3), NlbAcc, "20261201", FakeMail.Pdf("a"));
        await r.Cycle();
        Assert.Equal(StatementStatus.Queued, r.Store.All.Single().Status);

        var r2 = new Rig();
        r2.Printer.ThrowAfterSpool = true;
        r2.Printer.FindJobsThrows = true;
        r2.Mail.AddNlb(r2.T(2, 3), NlbAcc, "20261201", FakeMail.Pdf("a"));
        await r2.Cycle();
        r2.Printer.FindJobsThrows = false;
        r2.Printer.ThrowAfterSpool = false;
        await r2.Cycle();
        await r2.Cycle();
        Assert.Equal(StatementStatus.NeedsReview, r2.Store.All.Single().Status);
        Assert.Equal(1, r2.Printer.Submitted.Count, "без поновног слања");
    }

    [Test("Искључен штампач / нема папира пре слања: извод остаје у реду апликације и штампа се кад се проблем отклони")]
    public async Task PrinterOfflineThenOnline()
    {
        var r = new Rig();
        var hp = r.Printer.Printers[FakePrinter.Hp];
        hp.Ready = false;
        hp.Problem = "Штампач нема папира.";
        r.Mail.AddNlb(r.T(2, 3), NlbAcc, "20261201", FakeMail.Pdf("a"));
        await r.Cycle();
        await r.Cycle();
        Assert.Equal(0, r.Printer.Submitted.Count);
        var rec = r.Store.All.Single();
        Assert.Equal(StatementStatus.Pending, rec.Status);
        Assert.Equal("Штампач нема папира.", rec.Note);

        hp.Ready = true;
        hp.Problem = null;
        await r.Cycle();
        await r.Cycle();
        Assert.Equal(1, r.Printer.Submitted.Count);
        Assert.Equal(StatementStatus.Printed, r.Store.All.Single().Status);
    }

    [Test("Грешка штампача док је посао у Windows реду: посао се прати, нема дупликата у реду")]
    public async Task JobErrorInQueueNoDuplicates()
    {
        var r = new Rig();
        r.Printer.HoldJobs = true;
        r.Mail.AddNlb(r.T(2, 3), NlbAcc, "20261201", FakeMail.Pdf("a"));
        await r.Cycle();
        var job = r.Printer.Queues[FakePrinter.Hp].Single();
        job.PaperOut = true;
        job.Error = true;
        for (var i = 0; i < 5; i++) await r.Cycle();
        var rec = r.Store.All.Single();
        Assert.Equal(StatementStatus.Queued, rec.Status);
        Assert.True(rec.Note!.Contains("папира"), rec.Note);
        Assert.Equal(1, r.Printer.QueueCount(FakePrinter.Hp));
        Assert.Equal(1, r.Printer.Submitted.Count);

        var (ok, msg) = await r.P.ManualReprintAsync(rec.Id);
        Assert.False(ok, "ручна штампа одбијена док је посао у реду");

        r.Printer.CompleteAll();
        await r.Cycle();
        Assert.Equal(StatementStatus.Printed, r.Store.All.Single().Status);
    }

    [Test("Посао обрисан из Windows реда пре штампе: за проверу")]
    public async Task JobDeletedFromQueue()
    {
        var r = new Rig();
        r.Printer.HoldJobs = true;
        r.Mail.AddNlb(r.T(2, 3), NlbAcc, "20261201", FakeMail.Pdf("a"));
        await r.Cycle();
        r.Printer.Queues[FakePrinter.Hp].Single().Deleting = true;
        await r.Cycle();
        r.Printer.CompleteAll();
        await r.Cycle();
        Assert.Equal(StatementStatus.NeedsReview, r.Store.All.Single().Status);
    }

    [Test("Посао нестао из реда док је штампач паузиран/искључен: за проверу (није могао бити одштампан)")]
    public async Task JobVanishedWhilePrinterNotReady()
    {
        var r = new Rig();
        r.Printer.HoldJobs = true;
        r.Mail.AddNlb(r.T(2, 3), NlbAcc, "20261201", FakeMail.Pdf("a"));
        await r.Cycle();
        r.Printer.Printers[FakePrinter.Hp].Ready = false;
        r.Printer.Printers[FakePrinter.Hp].Problem = "Штампач је паузиран у Windows-у.";
        r.Printer.CompleteAll();
        await r.Cycle();
        Assert.Equal(StatementStatus.NeedsReview, r.Store.All.Single().Status);
        Assert.Equal(1, r.Printer.Submitted.Count);
    }

    [Test("Прекид интернет везе: последња провера се не помера; по повратку везе преузима се све пропуштено")]
    public async Task InternetDown()
    {
        var r = new Rig();
        await r.Cycle(); // успешна провера у 08:00
        var lastOk = r.P.LastSuccessfulSync;
        r.Mail.Offline = true;
        r.Clock.Now = r.T(2, 12);
        r.Mail.AddNlb(r.T(2, 10), NlbAcc, "20261201", FakeMail.Pdf("a"));
        await r.Cycle();
        Assert.NotNull(r.P.LastMailProblem, "проблем са поштом је пријављен");
        Assert.Equal(lastOk, r.P.LastSuccessfulSync, "последња успешна провера није померена");
        Assert.Equal(0, r.Printer.Submitted.Count);

        r.Mail.Offline = false;
        r.Clock.Now = r.T(2, 13);
        await r.Cycle();
        Assert.Null(r.P.LastMailProblem);
        Assert.Equal(1, r.Printer.Submitted.Count);
    }

    [Test("Извод стигао док је рачунар искључен: штампа се при следећем покретању")]
    public async Task ComputerOff()
    {
        var r = new Rig();
        r.Clock.Now = r.T(1, 18);
        await r.Cycle(); // рачунар угашен у 18:00
        r.Mail.AddNlb(r.T(2, 3), NlbAcc, "20261201", FakeMail.Pdf("night"));
        r.Mail.AddRaiffeisen(r.T(2, 2), RbaAcc, 198, "01.12.2026", FakeMail.Pdf("night2"));
        r.Clock.Now = r.T(2, 8);
        r.Restart();
        await r.P.RecoverAsync();
        await r.Cycle();
        Assert.Equal(2, r.Printer.Submitted.Count);
        Assert.True(r.Mail.ListAfter.Last() <= r.T(1, 18), "упит почиње од последње успешне провере (уз преклапање)");
    }

    [Test("Почетни датум при инсталацији: старији изводи се не преузимају нити штампају")]
    public async Task StartDateRespected()
    {
        var r = new Rig(startDate: "2026-12-02");
        r.Mail.AddNlb(r.T(1, 3), NlbAcc, "20261130", FakeMail.Pdf("old"));
        r.Mail.AddNlb(r.T(2, 3), NlbAcc, "20261201", FakeMail.Pdf("new"));
        await r.Cycle();
        Assert.Equal(1, r.Printer.Submitted.Count);
        Assert.Equal(1, r.Store.All.Count);
    }

    [Test("Пауза аутоматског штампања: изводи се преузимају, али не штампају до наставка")]
    public async Task PauseResume()
    {
        var r = new Rig();
        r.P.AutoPrintPaused = true;
        r.Mail.AddNlb(r.T(2, 3), NlbAcc, "20261201", FakeMail.Pdf("a"));
        await r.Cycle();
        Assert.Equal(0, r.Printer.Submitted.Count);
        Assert.Equal(1, r.Store.All.Count);
        r.P.AutoPrintPaused = false;
        await r.Cycle();
        Assert.Equal(1, r.Printer.Submitted.Count);
    }

    [Test("Ручно поновно штампање: нови посао са новим називом, само на HP")]
    public async Task ManualReprint()
    {
        var r = new Rig();
        r.Mail.AddNlb(r.T(2, 3), NlbAcc, "20261201", FakeMail.Pdf("a"));
        await r.Cycle();
        var (ok, _) = await r.P.ManualReprintAsync(1);
        Assert.True(ok);
        Assert.Equal(2, r.Printer.Submitted.Count);
        Assert.Equal("IZVOD-000001-2", r.Printer.Submitted[1].Doc);
        Assert.Equal(FakePrinter.Hp, r.Printer.Submitted[1].Printer);
        await r.Cycle();
        Assert.Equal(2, r.Printer.Submitted.Count, "аутоматика не понавља");
    }

    [Test("Непотврђен пошиљалац (лажни From): не штампа се аутоматски, означен за проверу")]
    public async Task SpoofedSender()
    {
        var r = new Rig();
        r.Mail.AddNlb(r.T(2, 3), NlbAcc, "20261201", FakeMail.Pdf("fake"), auth: FakeMail.AuthFail("nlb.rs"));
        await r.Cycle();
        Assert.Equal(0, r.Printer.Submitted.Count);
        Assert.Equal(StatementStatus.NeedsReview, r.Store.All.Single().Status);
    }

    [Test("Прилог који није исправан PDF: одбијен, не штампа се")]
    public async Task InvalidPdfRejected()
    {
        var r = new Rig();
        r.Mail.AddNlb(r.T(2, 3), NlbAcc, "20261201", System.Text.Encoding.ASCII.GetBytes("MZ\x90 not a pdf"));
        await r.Cycle();
        Assert.Equal(0, r.Printer.Submitted.Count);
        Assert.Equal(StatementStatus.Rejected, r.Store.All.Single().Status);
    }

    [Test("Неочекивана грешка у једној поруци: порука се не губи, покушава се поново")]
    public async Task MessageErrorRetried()
    {
        var r = new Rig();
        var m = r.Mail.AddNlb(r.T(2, 3), NlbAcc, "20261201", FakeMail.Pdf("a"));
        r.Mail.BrokenMessages.Add(m.Id);
        await r.Cycle();
        Assert.Equal(0, r.Store.All.Count);
        Assert.Null(r.P.LastSuccessfulSync, "провера није означена као потпуно успешна");
        r.Mail.BrokenMessages.Clear();
        await r.Cycle();
        Assert.Equal(1, r.Printer.Submitted.Count);
    }

    [Test("Рок чувања архиве: стара датотека се брише, а ручна штампа је поново преузима из поште уз проверу SHA-256")]
    public async Task RetentionAndRefetch()
    {
        var r = new Rig();
        r.Store.SetSetting(SettingKeys.RetentionMonths, "1");
        r.Mail.AddNlb(r.T(2, 3), NlbAcc, "20261201", FakeMail.Pdf("a"));
        await r.Cycle();
        r.Clock.Now = r.Clock.Now.AddMonths(2);
        r.Restart();
        await r.Cycle();
        Assert.Null(r.Store.All.Single().ArchivePath, "датотека уклоњена из архиве");
        var (ok, msg) = await r.P.ManualReprintAsync(1);
        Assert.True(ok, msg);
        Assert.Equal(2, r.Printer.Submitted.Count);
    }

    [Test("Апликација не мења поруке: користи се само читање (интерфејс нема операције измене)")]
    public void MailSourceIsReadOnly()
    {
        var methods = typeof(IMailSource).GetMethods().Select(m => m.Name).ToList();
        Assert.True(methods.All(n => n.StartsWith("List") || n.StartsWith("Get")), string.Join(",", methods));
    }
}
