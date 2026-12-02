using System.Text;
using Izvod.Core;

namespace Izvod.Tests;

public sealed class FakeClock : IClock
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 2, 8, 0, 0, TimeSpan.FromHours(1));
}

public sealed class InMemoryStore : IStore
{
    private readonly Dictionary<string, string?> _settings = new();
    private readonly Dictionary<string, string> _seen = new();
    private readonly List<StatementRecord> _rows = new();
    private readonly List<ActivityEntry> _activities = new();
    private long _next = 1;

    public string? GetSetting(string key) => _settings.TryGetValue(key, out var v) ? v : null;
    public void SetSetting(string key, string? value) => _settings[key] = value;
    public bool IsMessageSeen(string id) => _seen.ContainsKey(id);
    public void MarkMessageSeen(string id, string outcome) => _seen[id] = outcome;
    public void ForgetSeen() => _seen.Clear();

    public StatementRecord? Get(long id) => _rows.FirstOrDefault(r => r.Id == id)?.Clone();
    public StatementRecord? FindByMessagePart(string m, string p) => _rows.FirstOrDefault(r => r.GmailMessageId == m && r.PartId == p)?.Clone();
    public StatementRecord? FindBySha(string sha) =>
        _rows.Where(r => r.Sha256 == sha && r.Status != StatementStatus.Duplicate && r.Status != StatementStatus.Rejected)
            .OrderBy(r => r.Id).FirstOrDefault()?.Clone();
    public IReadOnlyList<StatementRecord> FindByLogicalKey(string key) => _rows.Where(r => r.LogicalKey == key).Select(r => r.Clone()).ToList();

    public long Insert(StatementRecord r)
    {
        if (_rows.Any(x => x.GmailMessageId == r.GmailMessageId && x.PartId == r.PartId))
            throw new InvalidOperationException("UNIQUE constraint failed: message/part");
        var c = r.Clone();
        c.Id = _next++;
        _rows.Add(c);
        return c.Id;
    }

    public void Update(StatementRecord r)
    {
        var i = _rows.FindIndex(x => x.Id == r.Id);
        if (i < 0) throw new InvalidOperationException("no row");
        _rows[i] = r.Clone();
    }

    public IReadOnlyList<StatementRecord> GetByStatus(params StatementStatus[] s) =>
        _rows.Where(r => s.Contains(r.Status)).OrderBy(r => r.Id).Select(r => r.Clone()).ToList();

    public IReadOnlyList<StatementRecord> Query(StatementQuery q) =>
        _rows.Where(r =>
                (q.Bank is null || r.Bank == q.Bank) &&
                (q.Status is null || r.Status == q.Status) &&
                (q.ReceivedFrom is null || r.ReceivedAt >= q.ReceivedFrom) &&
                (q.ReceivedTo is null || r.ReceivedAt < q.ReceivedTo) &&
                (q.ActiveSince is null || r.CreatedAt >= q.ActiveSince || r.SubmittedAt >= q.ActiveSince) &&
                (string.IsNullOrEmpty(q.Text) || (r.FileName + " " + r.Account + " " + r.StatementNumber + " " + r.Note)
                    .Contains(q.Text, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(r => r.ReceivedAt).Take(q.Limit).Select(r => r.Clone()).ToList();

    public void AddActivity(string level, string text, long? id = null) => _activities.Add(new ActivityEntry(DateTimeOffset.Now, level, text, id));
    public IReadOnlyList<ActivityEntry> RecentActivities(int n) => _activities.AsEnumerable().Reverse().Take(n).ToList();
    public IReadOnlyList<StatementRecord> All => _rows.Select(r => r.Clone()).ToList();
}

public sealed class MemArchive : IArchive
{
    public Dictionary<string, byte[]> Files { get; } = new();
    public string Save(StatementRecord r, byte[] data)
    {
        var p = $"mem://{r.Sha256}";
        Files[p] = data.ToArray();
        return p;
    }
    public byte[]? Load(string? path) => path is not null && Files.TryGetValue(path, out var d) ? d.ToArray() : null;
    public void Delete(string? path) { if (path is not null) Files.Remove(path); }
}

public sealed class FakeMail : IMailSource
{
    public Dictionary<string, MailMessage> Messages { get; } = new();
    public Dictionary<string, byte[]> Attachments { get; } = new();
    public bool Offline { get; set; }
    public HashSet<string> BrokenMessages { get; } = new();
    public int ListCalls { get; private set; }
    public List<DateTimeOffset> ListAfter { get; } = new();

    public Task<IReadOnlyList<string>> ListBankMessageIdsAsync(DateTimeOffset after, CancellationToken ct)
    {
        ListCalls++;
        ListAfter.Add(after);
        if (Offline) throw new HttpRequestException("No such host is known.");
        IReadOnlyList<string> ids = Messages.Values.Where(m => m.InternalDate > after)
            .OrderByDescending(m => m.InternalDate).Select(m => m.Id).ToList();
        return Task.FromResult(ids);
    }

    public Task<MailMessage> GetMessageAsync(string id, CancellationToken ct)
    {
        if (Offline) throw new HttpRequestException("offline");
        if (BrokenMessages.Contains(id)) throw new FormatException("неочекиван формат поруке");
        return Task.FromResult(Messages[id]);
    }

    public Task<byte[]> GetAttachmentAsync(string messageId, string attachmentId, CancellationToken ct)
    {
        if (Offline) throw new HttpRequestException("offline");
        return Task.FromResult(Attachments[attachmentId]);
    }

    private int _seq;

    public static string AuthPass(string domain) =>
        $"mx.google.com; dkim=pass header.i=@{domain} header.s=s1 header.b=abc; spf=pass (google.com: domain of x@{domain} designates 1.2.3.4 as permitted sender) smtp.mailfrom=x@{domain}; dmarc=pass (p=NONE sp=NONE dis=NONE) header.from={domain}";

    public static string AuthFail(string domain) =>
        $"mx.google.com; spf=fail (google.com: domain of x@{domain} does not designate 6.6.6.6 as permitted sender) smtp.mailfrom=x@{domain}; dmarc=fail (p=NONE) header.from={domain}";

    public MailMessage AddNlb(DateTimeOffset at, string account, string date, byte[] pdf, string? auth = null, string? id = null)
    {
        var mid = id ?? $"nlb{++_seq:D4}";
        var att = $"att-{mid}-1";
        Attachments[att] = pdf;
        var m = new MailMessage
        {
            Id = mid,
            InternalDate = at,
            Headers =
            {
                new MailHeader("Authentication-Results", auth ?? AuthPass("nlb.rs")),
                new MailHeader("From", "NLB Banka AD Beograd <ebankizvod@nlb.rs>"),
                new MailHeader("Subject", "Izvod - platni promet u zemlji"),
                new MailHeader("Message-ID", $"<{mid}@nlb.rs>"),
            },
            BodyText = "Poštovani, U prilogu je izvod po vašem racunu u platnom prometu u zemlji.",
            Parts = { new MailPart { PartId = "1", Filename = $"{date} {account}.pdf", MimeType = "application/octet-stream", AttachmentId = att, Size = pdf.Length } },
        };
        Messages[mid] = m;
        return m;
    }

    public MailMessage AddRaiffeisen(DateTimeOffset at, string account, int number, string date, byte[] pdf, string? auth = null, string? id = null)
    {
        var mid = id ?? $"rba{++_seq:D4}";
        var att1 = $"att-{mid}-1";
        var att2 = $"att-{mid}-2";
        Attachments[att1] = pdf;
        Attachments[att2] = Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><Izvod/>");
        var m = new MailMessage
        {
            Id = mid,
            InternalDate = at,
            Headers =
            {
                new MailHeader("Authentication-Results", auth ?? AuthPass("raiffeisenbank.rs")),
                new MailHeader("From", "RaiffeisenOnline@raiffeisenbank.rs"),
                new MailHeader("Subject", $"Izvod po dinarskom racunu broj {account}"),
            },
            BodyText = $"<table><tr><td><p>Racun/Account:</p></td><td>{account}</td></tr><tr><td><p>Period(Datum)/Period(Date):</p></td><td>{date}</td></tr></table>",
            Parts =
            {
                new MailPart { PartId = "1", Filename = $"{account} Izvod br. {number}-Realizovani.PDF", MimeType = "application/pdf", AttachmentId = att1 },
                new MailPart { PartId = "2", Filename = $"{account} Izvod br. {number}-Realizovani.XML", MimeType = "application/soap+xml", AttachmentId = att2 },
            },
        };
        Messages[mid] = m;
        return m;
    }

    public static byte[] Pdf(string unique) =>
        Encoding.ASCII.GetBytes($"%PDF-1.4\n1 0 obj << /Type /Catalog >> endobj\n% PAGE {unique}\ntrailer\n%%EOF\n");
}

public sealed class FakePrinter : IPrinterBackend
{
    public const string Hp = "HP LaserJet 1010";
    public const string Canon = "Canon iR-ADV C3520";

    public Dictionary<string, PrinterState> Printers { get; } = new()
    {
        [Hp] = new PrinterState { Exists = true, Ready = true, DriverName = "HP LaserJet 1010 HB", PortName = "USB001" },
        [Canon] = new PrinterState { Exists = true, Ready = true, DriverName = "Canon Generic Plus UFR II", PortName = "IP_10.0.0.5", IsDefault = true },
    };

    /// <summary>Сви послови који су икада стигли у неки ред: (штампач, назив посла).</summary>
    public List<(string Printer, string Doc)> Submitted { get; } = new();
    public Dictionary<string, List<SpoolJob>> Queues { get; } = new();
    public bool HoldJobs { get; set; }
    public bool ThrowAfterSpool { get; set; }
    public bool ThrowBeforeSpool { get; set; }
    public bool FindJobsThrows { get; set; }
    private int _jobId = 100;

    public IReadOnlyList<string> InstalledPrinters() => Printers.Keys.ToList();
    public PrinterState GetState(string name) => Printers.TryGetValue(name, out var s) ? s : new PrinterState { Exists = false };

    public IReadOnlyList<SpoolJob> FindJobs(string printer, string doc)
    {
        if (FindJobsThrows) throw new InvalidOperationException("WMI недоступан");
        return Queues.TryGetValue(printer, out var q) ? q.Where(j => j.Document == doc).ToList() : new List<SpoolJob>();
    }

    public int ValidatePdf(byte[] pdf)
    {
        var s = Encoding.ASCII.GetString(pdf);
        if (!s.Contains("PAGE")) throw new InvalidOperationException("оштећен PDF");
        return 1;
    }

    public int Submit(string printerName, string documentName, byte[] pdf, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(printerName)) throw new InvalidOperationException("Празан назив штампача – тест мора да пукне");
        if (!Printers.ContainsKey(printerName)) throw new PrintSubmitException("Штампач не постоји", notSubmitted: true);
        if (ThrowBeforeSpool) throw new PrintSubmitException("Штампач није доступан", notSubmitted: true);
        Submitted.Add((printerName, documentName));
        if (HoldJobs || ThrowAfterSpool)
        {
            if (!Queues.TryGetValue(printerName, out var q)) Queues[printerName] = q = new List<SpoolJob>();
            q.Add(new SpoolJob { JobId = ++_jobId, Document = documentName, StatusText = "Spooling" });
        }
        if (ThrowAfterSpool) throw new InvalidOperationException("Неочекивана грешка драјвера");
        return 1;
    }

    public void CompleteAll() { foreach (var q in Queues.Values) q.Clear(); }
    public int QueueCount(string printer) => Queues.TryGetValue(printer, out var q) ? q.Count : 0;
}

public sealed class Rig
{
    public FakeClock Clock { get; } = new();
    public InMemoryStore Store { get; } = new();
    public FakeMail Mail { get; } = new();
    public FakePrinter Printer { get; } = new();
    public MemArchive Archive { get; } = new();
    public Processor P { get; private set; }

    public Rig(string startDate = "2026-12-01")
    {
        Store.SetSetting(SettingKeys.StartDate, startDate);
        Store.SetSetting(SettingKeys.PrinterName, FakePrinter.Hp);
        Store.SetSetting(SettingKeys.PrinterDriver, "HP LaserJet 1010 HB");
        P = NewProcessor();
    }

    /// <summary>Симулира рестарт апликације (нова инстанца, иста база, архива, ред за штампу).</summary>
    public Processor Restart()
    {
        P = NewProcessor();
        return P;
    }

    private Processor NewProcessor() => new(Store, Mail, Printer, Archive, Clock);

    public Task Cycle() => P.RunCycleAsync(true);

    public DateTimeOffset T(int day, int hour, int minute = 0) => new(2026, 12, day, hour, minute, 0, TimeSpan.FromHours(1));
}
