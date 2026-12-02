using Izvod.Core;
#if WITH_SQLITE
using Izvod.Data;
#endif

namespace Izvod.Tests;

public class StoreTests
{
    private static IEnumerable<(string name, Func<IStore> make)> Stores()
    {
        yield return ("InMemory", () => new InMemoryStore());
#if WITH_SQLITE
        yield return ("SQLite", () => new SqliteStore(Path.Combine(Path.GetTempPath(), $"izvod-test-{Guid.NewGuid():N}.db")));
#endif
    }

    private static StatementRecord Rec(string msg, string part, string sha, StatementStatus st = StatementStatus.Pending) => new()
    {
        Bank = Bank.Nlb, GmailMessageId = msg, PartId = part, Sha256 = sha, FileName = "x.pdf",
        ReceivedAt = DateTimeOffset.Now, CreatedAt = DateTimeOffset.Now, Status = st, LogicalKey = "K",
        StatementDate = new DateOnly(2026, 12, 1),
    };

    [Test("Евиденција: исти прилог исте поруке не може се уписати двапут (јединствени кључ)")]
    public void UniqueMessagePart()
    {
        foreach (var (name, make) in Stores())
        {
            var s = make();
            s.Insert(Rec("m1", "1", "aa"));
            Assert.Throws<Exception>(() => s.Insert(Rec("m1", "1", "bb")));
            s.Insert(Rec("m1", "2", "cc"));
            Assert.NotNull(s.FindByMessagePart("m1", "2"), name);
        }
    }

    [Test("Евиденција: претрага по SHA-256 игнорише дупликате; упис/читање свих поља")]
    public void ShaAndRoundTrip()
    {
        foreach (var (name, make) in Stores())
        {
            var s = make();
            var id = s.Insert(Rec("m1", "1", "aa", StatementStatus.Duplicate));
            var id2 = s.Insert(Rec("m2", "1", "aa"));
            Assert.Equal(id2, s.FindBySha("aa")!.Id, name);
            var r = s.Get(id2)!;
            r.Status = StatementStatus.Queued;
            r.JobName = "IZVOD-000002-1";
            r.JobId = 7;
            r.SubmittedAt = DateTimeOffset.Now;
            r.Note = "ћирилица ЂЖЉЊЋЏ čćđšž";
            s.Update(r);
            var back = s.Get(id2)!;
            Assert.Equal(StatementStatus.Queued, back.Status, name);
            Assert.Equal("ћирилица ЂЖЉЊЋЏ čćđšž", back.Note, name);
            Assert.Equal(7, back.JobId ?? 0, name);
            Assert.Equal(new DateOnly(2026, 12, 1), back.StatementDate, name);
            Assert.Equal(1, s.GetByStatus(StatementStatus.Queued).Count, name);
            Assert.Equal(2, s.FindByLogicalKey("K").Count, name);
            Assert.Equal(1, s.Query(new StatementQuery { Text = "ЂЖЉ" }).Count, name + " претрага");
        }
    }

    [Test("Евиденција: подешавања и прегледане поруке")]
    public void SettingsAndSeen()
    {
        foreach (var (name, make) in Stores())
        {
            var s = make();
            s.SetSetting("a", "1");
            s.SetSetting("a", "2");
            Assert.Equal("2", s.GetSetting("a"), name);
            Assert.Null(s.GetSetting("b"), name);
            Assert.False(s.IsMessageSeen("x"), name);
            s.MarkMessageSeen("x", "ok");
            Assert.True(s.IsMessageSeen("x"), name);
        }
    }

#if WITH_SQLITE
    [Test("SQLite: стварно затварање и поновно отварање базе (рестарт рачунара) – нема поновне штампе")]
    public async Task SqliteDurableAcrossRestart()
    {
        var path = Path.Combine(Path.GetTempPath(), $"izvod-dur-{Guid.NewGuid():N}.db");
        var mail = new FakeMail();
        var printer = new FakePrinter { HoldJobs = true };
        var archive = new MemArchive();
        var clock = new FakeClock();
        mail.AddNlb(clock.Now.AddHours(-5), "205000000012345678", "20261201", FakeMail.Pdf("a"));
        mail.AddRaiffeisen(clock.Now.AddHours(-6), "265000000098765432", 198, "01.12.2026", FakeMail.Pdf("b"));

        using (var s1 = new SqliteStore(path))
        {
            s1.SetSetting(SettingKeys.StartDate, "2026-12-01");
            s1.SetSetting(SettingKeys.PrinterName, FakePrinter.Hp);
            var p1 = new Processor(s1, mail, printer, archive, clock);
            await p1.RunCycleAsync(true);
            // „пад“ усред слања другог извода
            var r = s1.GetByStatus(StatementStatus.Queued).Last();
            r.Status = StatementStatus.Submitting;
            s1.Update(r);
        }

        using (var s2 = new SqliteStore(path))
        {
            var p2 = new Processor(s2, mail, printer, archive, clock);
            await p2.RecoverAsync();
            await p2.RunCycleAsync(true);
            await p2.RunCycleAsync(true);
            Assert.Equal(2, printer.Submitted.Count, "укупно послатих послова");
            Assert.Equal(2, s2.GetByStatus(StatementStatus.Queued).Count, "оба посла праћена");
            printer.CompleteAll();
            await p2.RunCycleAsync(true);
            Assert.Equal(2, s2.GetByStatus(StatementStatus.Printed).Count);
        }
    }
#endif
}
