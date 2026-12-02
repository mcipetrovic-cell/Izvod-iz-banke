namespace Izvod.Core;

public interface IClock
{
    DateTimeOffset Now { get; }
}

public sealed class SystemClock : IClock
{
    public DateTimeOffset Now => DateTimeOffset.Now;
}

public static class SettingKeys
{
    public const string StartDate = "StartDate";                 // yyyy-MM-dd, датум од којег се преузимају изводи
    public const string LastSuccessfulSync = "LastSuccessfulSync"; // ISO 8601
    public const string PrinterName = "PrinterName";
    public const string PrinterDriver = "PrinterDriver";           // драјвер забележен при подешавању
    public const string AutoPrintPaused = "AutoPrintPaused";       // "1" / "0"
    public const string RetentionMonths = "RetentionMonths";
    public const string MailboxAddress = "MailboxAddress";
    public const string PollMinutes = "PollMinutes";
    public const string RenderDpi = "RenderDpi";
}

public interface IStore
{
    string? GetSetting(string key);
    void SetSetting(string key, string? value);

    bool IsMessageSeen(string gmailMessageId);
    void MarkMessageSeen(string gmailMessageId, string outcome);

    StatementRecord? Get(long id);
    StatementRecord? FindByMessagePart(string gmailMessageId, string partId);
    /// <summary>Први извод са истом контролном сумом који није сам дупликат.</summary>
    StatementRecord? FindBySha(string sha256);
    IReadOnlyList<StatementRecord> FindByLogicalKey(string logicalKey);
    /// <summary>Уписује нови извод. Мора бацити изузетак ако (GmailMessageId, PartId) већ постоји.</summary>
    long Insert(StatementRecord record);
    void Update(StatementRecord record);
    IReadOnlyList<StatementRecord> GetByStatus(params StatementStatus[] statuses);
    IReadOnlyList<StatementRecord> Query(StatementQuery query);

    void AddActivity(string level, string text, long? statementId = null);
    IReadOnlyList<ActivityEntry> RecentActivities(int count);
}

public interface IMailSource
{
    /// <summary>ID-еви порука банака примљених после датог тренутка (прочитане, непрочитане, архивиране, у отпаду).</summary>
    Task<IReadOnlyList<string>> ListBankMessageIdsAsync(DateTimeOffset after, CancellationToken ct);
    Task<MailMessage> GetMessageAsync(string id, CancellationToken ct);
    Task<byte[]> GetAttachmentAsync(string messageId, string attachmentId, CancellationToken ct);
}

public interface IArchive
{
    string Save(StatementRecord record, byte[] data);
    byte[]? Load(string? path);
    void Delete(string? path);
}

/// <summary>
/// Изузетак при слању на штампу. NotSubmitted = true значи да је ПОУЗДАНО познато
/// да ништа није стигло у Windows ред (нпр. штампач не постоји, PDF не може да се отвори).
/// </summary>
public sealed class PrintSubmitException : Exception
{
    public bool NotSubmitted { get; }
    public PrintSubmitException(string message, bool notSubmitted, Exception? inner = null) : base(message, inner)
        => NotSubmitted = notSubmitted;
}

public interface IPrinterBackend
{
    IReadOnlyList<string> InstalledPrinters();
    PrinterState GetState(string printerName);
    IReadOnlyList<SpoolJob> FindJobs(string printerName, string documentName);
    /// <summary>Проверава да ли PDF може да се прикаже; враћа број страна или баца изузетак.</summary>
    int ValidatePdf(byte[] pdf);
    /// <summary>
    /// Шаље PDF ИСКЉУЧИВО на штампач са тачно датим називом. Никада не користи подразумевани штампач.
    /// Враћа број послатих страна.
    /// </summary>
    int Submit(string printerName, string documentName, byte[] pdf, CancellationToken ct);
}
