namespace Izvod.Core;

public enum Bank
{
    Nlb = 1,
    Raiffeisen = 2,
}

/// <summary>
/// Стања извода. Бројеви се чувају у бази – не мењати постојеће вредности.
/// </summary>
public enum StatementStatus
{
    /// <summary>Преузет и проверен, чека слање на штампу.</summary>
    Pending = 0,
    /// <summary>Уписано ПРЕ слања у Windows ред. Ако апликација падне у овом стању, исход је непознат.</summary>
    Submitting = 1,
    /// <summary>Посао је у Windows реду за штампу.</summary>
    Queued = 2,
    /// <summary>Windows је предао посао штампачу (физичка потврда није доступна за HP LaserJet 1010).</summary>
    Printed = 3,
    /// <summary>Потребна је провера корисника. Никада се аутоматски не штампа поново.</summary>
    NeedsReview = 4,
    /// <summary>Прилог није исправан PDF – не штампа се.</summary>
    Rejected = 5,
    /// <summary>Исти садржај је већ евидентиран – не штампа се.</summary>
    Duplicate = 6,
}

public static class StatusText
{
    public static string Of(StatementStatus s) => s switch
    {
        StatementStatus.Pending => "Чека штампу",
        StatementStatus.Submitting => "Шаље се на штампу",
        StatementStatus.Queued => "У реду за штампу",
        StatementStatus.Printed => "Предато штампачу",
        StatementStatus.NeedsReview => "За проверу",
        StatementStatus.Rejected => "Одбијено",
        StatementStatus.Duplicate => "Дупликат (није штампан)",
        _ => s.ToString(),
    };
}

public sealed class StatementRecord
{
    public long Id { get; set; }
    public Bank Bank { get; set; }
    public string? Account { get; set; }
    public string? StatementNumber { get; set; }
    public DateOnly? StatementDate { get; set; }
    /// <summary>Логички кључ (банка+рачун+број/датум) за препознавање истог извода у другој датотеци.</summary>
    public string? LogicalKey { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string GmailMessageId { get; set; } = "";
    public string PartId { get; set; } = "";
    public string? RfcMessageId { get; set; }
    public string FileName { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long SizeBytes { get; set; }
    public int PageCount { get; set; }
    public string? ArchivePath { get; set; }
    public StatementStatus Status { get; set; }
    public string? AuthSummary { get; set; }
    public string? PrinterName { get; set; }
    public string? JobName { get; set; }
    public int? JobId { get; set; }
    public string? LastJobState { get; set; }
    public DateTimeOffset? SubmittedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public int PrintCount { get; set; }
    public string? Note { get; set; }

    public StatementRecord Clone() => (StatementRecord)MemberwiseClone();
}

public sealed record ActivityEntry(DateTimeOffset Time, string Level, string Text, long? StatementId);

public sealed class StatementQuery
{
    public string? Text { get; set; }
    public Bank? Bank { get; set; }
    public StatementStatus? Status { get; set; }
    public DateTimeOffset? ReceivedFrom { get; set; }
    public DateTimeOffset? ReceivedTo { get; set; }
    /// <summary>Само записи креирани ИЛИ послати на штампу од овог тренутка.</summary>
    public DateTimeOffset? ActiveSince { get; set; }
    public int Limit { get; set; } = 5000;
}

public sealed record MailHeader(string Name, string Value);

public sealed class MailPart
{
    public string PartId { get; set; } = "";
    public string Filename { get; set; } = "";
    public string MimeType { get; set; } = "";
    public string? AttachmentId { get; set; }
    public byte[]? Data { get; set; }
    public long Size { get; set; }
}

public sealed class MailMessage
{
    public string Id { get; set; } = "";
    public DateTimeOffset InternalDate { get; set; }
    public List<MailHeader> Headers { get; set; } = new();
    public string? BodyText { get; set; }
    public List<MailPart> Parts { get; set; } = new();

    public string? Header(string name) =>
        Headers.FirstOrDefault(h => string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase))?.Value;

    public IEnumerable<string> HeadersNamed(string name) =>
        Headers.Where(h => string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase)).Select(h => h.Value);
}

public sealed class PrinterState
{
    public bool Exists { get; set; }
    public bool Ready { get; set; }
    public string? Problem { get; set; }
    public string? DriverName { get; set; }
    public string? PortName { get; set; }
    public bool IsDefault { get; set; }
}

public sealed class SpoolJob
{
    public int JobId { get; set; }
    public string Document { get; set; } = "";
    public string StatusText { get; set; } = "";
    public bool Error { get; set; }
    public bool Paused { get; set; }
    public bool Offline { get; set; }
    public bool PaperOut { get; set; }
    public bool Printing { get; set; }
    public bool Printed { get; set; }
    public bool Deleting { get; set; }
    public bool Blocked { get; set; }
}

public sealed class StatusSnapshot
{
    public bool AutoPrintActive { get; set; }
    public int DownloadedToday { get; set; }
    public int SentToPrintToday { get; set; }
    public int Waiting { get; set; }
    public int NeedsReview { get; set; }
}
