using System.Globalization;
using System.Net.Http;

namespace Izvod.Core;

/// <summary>
/// Срце апликације: преузимање, евиденција, штампа, праћење реда и опоравак после прекида.
/// Сви јавни послови се извршавају један по један (кроз _gate), тако да се исти извод не може
/// истовремено обрађивати из два места.
/// </summary>
public sealed class Processor
{
    private readonly IStore _store;
    private readonly IMailSource _mail;
    private readonly IPrinterBackend _printer;
    private readonly IArchive _archive;
    private readonly IClock _clock;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HashSet<string> _reportedMessageErrors = new();
    private DateOnly _lastCleanup = DateOnly.MinValue;

    public string? LastMailProblem { get; private set; }
    public DateTimeOffset? LastMailSuccess { get; private set; }
    public string? LastPrinterProblem { get; private set; }

    public event Action? Changed;

    public static readonly TimeSpan SyncOverlap = TimeSpan.FromDays(3);

    public Processor(IStore store, IMailSource mail, IPrinterBackend printer, IArchive archive, IClock clock)
    {
        _store = store;
        _mail = mail;
        _printer = printer;
        _archive = archive;
        _clock = clock;
    }

    // ------------------------------------------------------------------ подешавања

    public bool AutoPrintPaused
    {
        get => _store.GetSetting(SettingKeys.AutoPrintPaused) == "1";
        set
        {
            _store.SetSetting(SettingKeys.AutoPrintPaused, value ? "1" : "0");
            _store.AddActivity("info", value ? "Аутоматско штампање је паузирано." : "Аутоматско штампање је поново активно.");
            Changed?.Invoke();
        }
    }

    public string? PrinterName => _store.GetSetting(SettingKeys.PrinterName);

    public DateOnly? StartDate =>
        DateOnly.TryParseExact(_store.GetSetting(SettingKeys.StartDate), "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var d) ? d : null;

    public DateTimeOffset? LastSuccessfulSync =>
        DateTimeOffset.TryParse(_store.GetSetting(SettingKeys.LastSuccessfulSync), CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var d) ? d : null;

    private DateTimeOffset StartInstant(DateOnly d) =>
        new(d.ToDateTime(TimeOnly.MinValue), _clock.Now.Offset);

    // ------------------------------------------------------------------ јавни послови

    /// <summary>Позива се једном при покретању апликације: разрешава послове прекинуте током слања.</summary>
    public async Task RecoverAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            foreach (var rec in _store.GetByStatus(StatementStatus.Submitting))
            {
                IReadOnlyList<SpoolJob> jobs;
                try { jobs = _printer.FindJobs(rec.PrinterName ?? PrinterName ?? "", rec.JobName ?? ""); }
                catch { jobs = Array.Empty<SpoolJob>(); }

                if (jobs.Count > 0)
                {
                    rec.Status = StatementStatus.Queued;
                    rec.JobId = jobs[0].JobId;
                    rec.Note = "После прекида рада посао је пронађен у Windows реду – прати се даље.";
                    _store.Update(rec);
                    _store.AddActivity("warn", $"Опоравак: {Describe(rec)} је пронађен у реду за штампу.", rec.Id);
                }
                else
                {
                    rec.Status = StatementStatus.NeedsReview;
                    rec.Note = "Рад је прекинут током слања на штампу. Није могуће поуздано утврдити да ли је извод одштампан. " +
                               "Проверите одштампане папире; по потреби покрените „Понови штампање“ или означите као одштампан.";
                    _store.Update(rec);
                    _store.AddActivity("warn", $"Опоравак: {Describe(rec)} означен за проверу (исход штампе непознат).", rec.Id);
                }
            }
        }
        finally
        {
            _gate.Release();
            Changed?.Invoke();
        }
    }

    /// <summary>Један циклус рада: праћење реда, преузимање поште, штампа, праћење реда, чишћење архиве.</summary>
    public async Task RunCycleAsync(bool fetchMail, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            MonitorQueuedCore();
            if (fetchMail) await SyncCoreAsync(ct);
            await PrintPendingCoreAsync(ct);
            MonitorQueuedCore();
            CleanupArchiveCore();
        }
        finally
        {
            _gate.Release();
            Changed?.Invoke();
        }
    }

    /// <summary>Ручно поновно штампање (позива се тек после потврде корисника).</summary>
    public async Task<(bool ok, string message)> ManualReprintAsync(long id, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var rec = _store.Get(id);
            if (rec is null) return (false, "Извод није пронађен.");
            if (rec.Status is StatementStatus.Submitting or StatementStatus.Queued)
                return (false, "Извод је већ у реду за штампу. Сачекајте да се посао заврши.");
            if (rec.Status == StatementStatus.Rejected)
                return (false, "Прилог није исправан PDF документ и не може се штампати.");

            var printer = PrinterName;
            var guard = CheckPrinter();
            if (guard is not null) return (false, guard);

            var (ok, error) = await SubmitOneAsync(rec, printer!, manual: true, ct);
            return (ok, ok ? "Извод је послат на штампу." : error ?? "Штампа није успела.");
        }
        finally
        {
            _gate.Release();
            Changed?.Invoke();
        }
    }

    /// <summary>Корисник потврђује да је извод „за проверу“ одштампан.</summary>
    public async Task<bool> MarkAsPrintedAsync(long id, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var rec = _store.Get(id);
            if (rec is null || rec.Status is StatementStatus.Submitting or StatementStatus.Queued) return false;
            rec.Status = StatementStatus.Printed;
            rec.CompletedAt ??= _clock.Now;
            rec.Note = "Корисник је потврдио да је извод одштампан.";
            _store.Update(rec);
            _store.AddActivity("info", $"{Describe(rec)}: корисник потврдио да је одштампан.", rec.Id);
            return true;
        }
        finally
        {
            _gate.Release();
            Changed?.Invoke();
        }
    }

    public string? CheckPrinter()
    {
        var name = PrinterName;
        PrinterState? st = null;
        IReadOnlyList<string> installed;
        try
        {
            installed = _printer.InstalledPrinters();
            if (!string.IsNullOrWhiteSpace(name) && installed.Contains(name, StringComparer.Ordinal))
                st = _printer.GetState(name);
        }
        catch (Exception ex)
        {
            return "Није могуће очитати стање штампача: " + ex.Message;
        }
        return PrinterGuard.Check(name, _store.GetSetting(SettingKeys.PrinterDriver), installed, st);
    }

    public StatusSnapshot Snapshot()
    {
        var todayStart = StartInstant(DateOnly.FromDateTime(_clock.Now.DateTime));
        var recent = _store.Query(new StatementQuery { ActiveSince = todayStart });
        return new StatusSnapshot
        {
            AutoPrintActive = !AutoPrintPaused,
            DownloadedToday = recent.Count(r => r.CreatedAt >= todayStart && r.Status != StatementStatus.Duplicate),
            SentToPrintToday = recent.Count(r => r.SubmittedAt >= todayStart),
            Waiting = _store.GetByStatus(StatementStatus.Pending, StatementStatus.Submitting, StatementStatus.Queued).Count,
            NeedsReview = _store.GetByStatus(StatementStatus.NeedsReview).Count,
        };
    }

    // ------------------------------------------------------------------ преузимање

    private async Task SyncCoreAsync(CancellationToken ct)
    {
        var start = StartDate;
        if (start is null)
        {
            SetMailProblem("Није подешен датум од којег се преузимају изводи.");
            return;
        }

        var syncStartedAt = _clock.Now;
        var startInstant = StartInstant(start.Value);
        var last = LastSuccessfulSync;
        var after = last is null ? startInstant : Max(startInstant, last.Value - SyncOverlap);
        var allOk = true;

        try
        {
            var ids = await _mail.ListBankMessageIdsAsync(after, ct);
            foreach (var id in ids)
            {
                ct.ThrowIfCancellationRequested();
                if (_store.IsMessageSeen(id)) continue;
                try
                {
                    var msg = await _mail.GetMessageAsync(id, ct);
                    if (msg.InternalDate < startInstant)
                    {
                        _store.MarkMessageSeen(id, "pre-start");
                        continue;
                    }
                    var outcome = await IngestAsync(msg, ct);
                    _store.MarkMessageSeen(id, outcome);
                }
                catch (Exception ex) when (!IsTransient(ex) && ex is not OperationCanceledException)
                {
                    // Порука НИЈЕ означена као обрађена – покушаће се поново у следећем циклусу.
                    allOk = false;
                    if (_reportedMessageErrors.Add(id))
                        _store.AddActivity("error", $"Грешка при обради поруке {id}: {ex.Message}");
                }
            }

            if (allOk)
                _store.SetSetting(SettingKeys.LastSuccessfulSync, syncStartedAt.ToString("O", CultureInfo.InvariantCulture));
            LastMailSuccess = _clock.Now;
            ClearMailProblem();
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            SetMailProblem(ex is MailAccessException ? ex.Message
                : IsTransient(ex) ? "Нема везе са Gmail-ом: " + ex.Message
                : "Грешка при провери поште: " + ex.Message);
        }
    }

    private async Task<string> IngestAsync(MailMessage msg, CancellationToken ct)
    {
        var fromAddr = BankRules.ExtractAddress(msg.Header("From"));
        var bank = BankRules.Identify(fromAddr);
        if (bank is null) return "not-bank";

        var auth = AuthVerifier.Verify(msg, BankRules.Domain(bank.Value));
        var parts = BankRules.CandidateParts(msg);
        if (parts.Count == 0)
        {
            _store.AddActivity("warn", $"Порука од {BankRules.DisplayName(bank.Value)} нема PDF извод (тема: {msg.Header("Subject")}).");
            return "no-pdf";
        }

        foreach (var part in parts)
        {
            if (_store.FindByMessagePart(msg.Id, part.PartId) is not null) continue;

            var data = part.Data;
            if (data is null && part.AttachmentId is not null)
                data = await _mail.GetAttachmentAsync(msg.Id, part.AttachmentId, ct);

            var info = BankRules.Parse(bank.Value, part.Filename, msg.Header("Subject"), msg.BodyText);
            var rec = new StatementRecord
            {
                Bank = bank.Value,
                Account = info.Account,
                StatementNumber = info.Number,
                StatementDate = info.Date,
                LogicalKey = BankRules.LogicalKey(bank.Value, info, msg.InternalDate),
                ReceivedAt = msg.InternalDate,
                CreatedAt = _clock.Now,
                GmailMessageId = msg.Id,
                PartId = part.PartId,
                RfcMessageId = msg.Header("Message-ID"),
                FileName = SafeFileName(part.Filename),
                Sha256 = data is null ? "" : PdfCheck.Sha256(data),
                SizeBytes = data?.LongLength ?? 0,
                AuthSummary = auth.Summary,
            };

            var problem = PdfCheck.Check(data);
            if (problem is null)
            {
                try { rec.PageCount = _printer.ValidatePdf(data!); }
                catch (Exception ex) { problem = "PDF не може да се прикаже: " + ex.Message; }
                if (problem is null && rec.PageCount <= 0) problem = "PDF нема ниједну страну.";
            }

            if (problem is not null)
            {
                rec.Status = StatementStatus.Rejected;
                rec.Note = problem;
            }
            else
            {
                StatementRecord? sameContent = _store.FindBySha(rec.Sha256);
                var sameKey = rec.LogicalKey is null
                    ? new List<StatementRecord>()
                    : _store.FindByLogicalKey(rec.LogicalKey).Where(r => r.Status != StatementStatus.Duplicate && r.Status != StatementStatus.Rejected).ToList();

                if (sameContent is not null)
                {
                    rec.Status = StatementStatus.Duplicate;
                    rec.Note = $"Исти садржај као запис бр. {sameContent.Id} ({StatusText.Of(sameContent.Status)}) – не штампа се поново.";
                }
                else if (!auth.Ok)
                {
                    rec.Status = StatementStatus.NeedsReview;
                    rec.Note = auth.Summary + " Извод није штампан аутоматски.";
                }
                else if (sameKey.Count > 0)
                {
                    rec.Status = StatementStatus.NeedsReview;
                    rec.Note = $"Извод са истим рачуном и бројем/датумом већ постоји (запис бр. {sameKey[0].Id}), " +
                               "али се садржај разликује. Није штампан аутоматски.";
                }
                else
                {
                    rec.Status = StatementStatus.Pending;
                }
                rec.ArchivePath = _archive.Save(rec, data!);
            }

            rec.Id = _store.Insert(rec);
            var level = rec.Status is StatementStatus.Pending or StatementStatus.Duplicate ? "info" : "warn";
            _store.AddActivity(level, $"Преузет {Describe(rec)} – {StatusText.Of(rec.Status)}.", rec.Id);
        }
        return "ok";
    }

    // ------------------------------------------------------------------ штампа

    private async Task PrintPendingCoreAsync(CancellationToken ct)
    {
        var pending = _store.GetByStatus(StatementStatus.Pending)
            .OrderBy(r => r.ReceivedAt).ThenBy(r => r.Id).ToList();
        if (pending.Count == 0)
        {
            LastPrinterProblem = CheckPrinter();
            return;
        }
        if (AutoPrintPaused) return;

        foreach (var rec in pending)
        {
            ct.ThrowIfCancellationRequested();
            var guard = CheckPrinter();
            if (guard is not null)
            {
                if (LastPrinterProblem != guard)
                    _store.AddActivity("warn", $"Штампа на чекању: {guard}");
                LastPrinterProblem = guard;
                foreach (var p in pending.Where(p => p.Status == StatementStatus.Pending && p.Note != guard))
                {
                    p.Note = guard;
                    _store.Update(p);
                }
                return;
            }
            LastPrinterProblem = null;

            var (ok, _) = await SubmitOneAsync(rec, PrinterName!, manual: false, ct);
            if (!ok && _store.Get(rec.Id)?.Status == StatementStatus.Pending)
                return; // проблем са штампачем – прекинути до следећег циклуса
        }
    }

    private async Task<(bool ok, string? error)> SubmitOneAsync(StatementRecord rec, string printerName, bool manual, CancellationToken ct)
    {
        var data = _archive.Load(rec.ArchivePath);
        if (data is null || PdfCheck.Sha256(data) != rec.Sha256)
        {
            data = await RefetchAsync(rec, ct);
            if (data is null)
            {
                if (!manual)
                {
                    rec.Status = StatementStatus.NeedsReview;
                    rec.Note = "Датотека извода није доступна у архиви нити у пошти.";
                    _store.Update(rec);
                }
                _store.AddActivity("error", $"{Describe(rec)}: датотека није доступна.", rec.Id);
                return (false, "Датотека извода није доступна у архиви нити у пошти.");
            }
            rec.ArchivePath = _archive.Save(rec, data);
        }

        var prevStatus = rec.Status;
        var prevNote = rec.Note;
        rec.PrintCount++;
        rec.JobName = $"IZVOD-{rec.Id:D6}-{rec.PrintCount}";
        rec.PrinterName = printerName;
        rec.Status = StatementStatus.Submitting;
        rec.SubmittedAt = _clock.Now;
        rec.CompletedAt = null;
        rec.JobId = null;
        rec.LastJobState = null;
        rec.Note = manual ? "Ручно поновно штампање." : null;
        _store.Update(rec); // ТРАЈНО уписано ПРЕ слања у ред за штампу

        try
        {
            _printer.Submit(printerName, rec.JobName, data, ct);
        }
        catch (PrintSubmitException ex) when (ex.NotSubmitted)
        {
            rec.PrintCount--;
            rec.Status = manual ? prevStatus : StatementStatus.Pending;
            rec.Note = manual ? prevNote : ex.Message;
            rec.SubmittedAt = manual ? rec.SubmittedAt : null;
            _store.Update(rec);
            _store.AddActivity("warn", $"{Describe(rec)} није послат на штампу: {ex.Message}", rec.Id);
            return (false, ex.Message);
        }
        catch (Exception ex)
        {
            var jobs = FindJobsSafe(printerName, rec.JobName);
            if (jobs is { Count: > 0 })
            {
                rec.Status = StatementStatus.Queued;
                rec.JobId = jobs[0].JobId;
                rec.Note = "Грешка током слања, али је посао у реду за штампу: " + ex.Message;
            }
            else
            {
                rec.Status = StatementStatus.NeedsReview;
                rec.Note = "Грешка током слања на штампу – исход није познат, аутоматско поновно штампање је искључено: " + ex.Message;
            }
            _store.Update(rec);
            _store.AddActivity("error", $"{Describe(rec)}: {rec.Note}", rec.Id);
            return (false, rec.Note);
        }

        var found = FindJobsSafe(printerName, rec.JobName);
        if (found is null || found.Count > 0)
        {
            rec.Status = StatementStatus.Queued;
            rec.JobId = found?.FirstOrDefault()?.JobId;
        }
        else
        {
            // Посао је већ напустио ред (штампач га је примио).
            rec.Status = StatementStatus.Printed;
            rec.CompletedAt = _clock.Now;
        }
        _store.Update(rec);
        _store.AddActivity("info", $"{(manual ? "Ручно послат" : "Послат")} на штампу: {Describe(rec)} ({printerName}).", rec.Id);
        return (true, null);
    }

    private async Task<byte[]?> RefetchAsync(StatementRecord rec, CancellationToken ct)
    {
        try
        {
            var msg = await _mail.GetMessageAsync(rec.GmailMessageId, ct);
            var part = msg.Parts.FirstOrDefault(p => p.PartId == rec.PartId);
            if (part is null) return null;
            var data = part.Data ?? (part.AttachmentId is null ? null : await _mail.GetAttachmentAsync(msg.Id, part.AttachmentId, ct));
            return data is not null && PdfCheck.Sha256(data) == rec.Sha256 ? data : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    private IReadOnlyList<SpoolJob>? FindJobsSafe(string printer, string jobName)
    {
        try { return _printer.FindJobs(printer, jobName); }
        catch { return null; }
    }

    private void MonitorQueuedCore()
    {
        foreach (var rec in _store.GetByStatus(StatementStatus.Queued))
        {
            var jobs = FindJobsSafe(rec.PrinterName ?? PrinterName ?? "", rec.JobName ?? "");
            if (jobs is null) continue;

            if (jobs.Count == 0)
            {
                // Посао је нестао из реда. Ако је при томе штампач паузиран/искључен, посао није могао бити
                // одштампан – вероватно га је неко обрисао.
                PrinterState? pst = null;
                try { pst = _printer.GetState(rec.PrinterName ?? PrinterName ?? ""); } catch { }
                var printerNotReady = pst is { Exists: true, Ready: false };
                if (rec.LastJobState?.Contains("deleting", StringComparison.Ordinal) == true || printerNotReady)
                {
                    rec.Status = StatementStatus.NeedsReview;
                    rec.Note = "Посао је уклоњен из Windows реда пре завршетка штампе. Проверите да ли је извод одштампан.";
                    _store.AddActivity("warn", $"{Describe(rec)}: посао уклоњен из реда – за проверу.", rec.Id);
                }
                else
                {
                    rec.Status = StatementStatus.Printed;
                    rec.CompletedAt = _clock.Now;
                    rec.Note = null;
                    _store.AddActivity("info", $"{Describe(rec)}: предато штампачу.", rec.Id);
                }
                _store.Update(rec);
                continue;
            }

            var j = jobs[0];
            if (j.Printed && !j.Deleting)
            {
                rec.Status = StatementStatus.Printed;
                rec.CompletedAt = _clock.Now;
                rec.Note = null;
                _store.Update(rec);
                _store.AddActivity("info", $"{Describe(rec)}: предато штампачу.", rec.Id);
                continue;
            }

            var flags = string.Join(",", new[]
            {
                j.Deleting ? "deleting" : null, j.Error ? "error" : null, j.PaperOut ? "paperout" : null,
                j.Offline ? "offline" : null, j.Paused ? "paused" : null, j.Blocked ? "blocked" : null,
                j.Printing ? "printing" : null,
            }.Where(x => x is not null));
            var note = DescribeJob(j) + (jobs.Count > 1 ? " (Упозорење: у реду постоји више послова са истим називом.)" : "");
            if (flags != rec.LastJobState || note != rec.Note)
            {
                var wasProblem = rec.LastJobState is { Length: > 0 } s && (s.Contains("error") || s.Contains("paperout") || s.Contains("offline"));
                var isProblem = j.Error || j.PaperOut || j.Offline;
                rec.LastJobState = flags;
                rec.JobId ??= j.JobId;
                rec.Note = note;
                _store.Update(rec);
                if (isProblem && !wasProblem)
                    _store.AddActivity("warn", $"{Describe(rec)}: {note}", rec.Id);
            }
        }
    }

    private void CleanupArchiveCore()
    {
        var today = DateOnly.FromDateTime(_clock.Now.DateTime);
        if (_lastCleanup == today) return;
        _lastCleanup = today;

        if (!int.TryParse(_store.GetSetting(SettingKeys.RetentionMonths), out var months) || months <= 0) return;
        var limit = _clock.Now.AddMonths(-months);
        var old = _store.Query(new StatementQuery { ReceivedTo = limit })
            .Where(r => r.ArchivePath is not null &&
                        r.Status is not (StatementStatus.Pending or StatementStatus.Submitting or StatementStatus.Queued))
            .ToList();
        foreach (var r in old)
        {
            _archive.Delete(r.ArchivePath);
            r.ArchivePath = null;
            _store.Update(r);
        }
        if (old.Count > 0)
            _store.AddActivity("info", $"Из архиве је уклоњено {old.Count} датотека старијих од {months} месеци (евиденција је сачувана).");
    }

    // ------------------------------------------------------------------ помоћно

    public static string Describe(StatementRecord r)
    {
        var bank = BankRules.DisplayName(r.Bank);
        if (r.StatementNumber is not null) return $"извод бр. {r.StatementNumber} ({bank})";
        if (r.StatementDate is not null) return $"извод од {r.StatementDate:dd.MM.yyyy} ({bank})";
        return $"извод „{r.FileName}“ ({bank})";
    }

    public static string DescribeJob(SpoolJob j)
    {
        if (j.PaperOut) return "Штампач нема папира – посао чека у реду.";
        if (j.Offline) return "Штампач је искључен или није повезан – посао чека у реду.";
        if (j.Error) return "Грешка штампача – посао чека у реду. " + j.StatusText;
        if (j.Deleting) return "Посао се брише из реда.";
        if (j.Paused) return "Посао или штампач је паузиран у Windows-у.";
        if (j.Blocked) return "Посао је блокиран у реду.";
        if (j.Printing) return "Штампа се.";
        return "Чека у реду за штампу.";
    }

    private static bool IsTransient(Exception ex) =>
        ex is HttpRequestException or IOException or TimeoutException or TaskCanceledException
            || (ex.InnerException is not null && IsTransient(ex.InnerException));

    private void SetMailProblem(string text)
    {
        if (LastMailProblem != text) _store.AddActivity("warn", text);
        LastMailProblem = text;
    }

    private void ClearMailProblem()
    {
        if (LastMailProblem is not null) _store.AddActivity("info", "Веза са Gmail-ом је поново успостављена.");
        LastMailProblem = null;
    }

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    private static string SafeFileName(string name)
    {
        var n = Path.GetFileName(name.Replace('\\', '/'));
        foreach (var c in Path.GetInvalidFileNameChars().Concat(new[] { '/', '\\', ':' })) n = n.Replace(c, '_');
        return n.Length > 150 ? n[..150] : n;
    }
}

/// <summary>Проблем са приступом пошти који корисник мора да реши (нпр. опозвана дозвола, погрешан налог).</summary>
public sealed class MailAccessException : Exception
{
    public MailAccessException(string message, Exception? inner = null) : base(message, inner) { }
}
