using Izvod.Core;
using Izvod.Ui;
using Izvod.Windows;

namespace Izvod;

/// <summary>
/// Приказ интерфејса са измишљеним подацима, у засебној привременој фасцикли.
/// Не чита пошту и не штампа. Користи се за снимке екрана при аутоматском тестирању.
/// </summary>
internal static class UiPreview
{
    public static int Run(string which)
    {
        AppPaths.OverrideRoot(Path.Combine(Path.GetTempPath(), "IzvodPreview-" + Guid.NewGuid().ToString("N")));
        AppPaths.EnsureCreated();
        using var host = new AppHost();
        Seed(host);
        Form form = which switch
        {
            "settings" => new SettingsForm(host, firstRun: true),
            "history" => new HistoryForm(host, reprintHint: false),
            _ => new MainForm(host, startHidden: false),
        };
        using (form) Application.Run(form);
        return 0;
    }

    private static void Seed(AppHost host)
    {
        var s = host.Store;
        s.SetSetting(SettingKeys.StartDate, DateTime.Today.ToString("yyyy-MM-dd"));
        s.SetSetting(SettingKeys.MailboxAddress, "kancelarija@example.com");
        var printer = host.Printer.InstalledPrinters().FirstOrDefault(p => p.Contains("HP", StringComparison.OrdinalIgnoreCase));
        if (printer is not null) s.SetSetting(SettingKeys.PrinterName, printer);
        var now = DateTimeOffset.Now;
        void Add(Bank b, string? no, int hoursAgo, StatementStatus st, string? note = null)
        {
            var r = new StatementRecord
            {
                Bank = b, Account = "000000000000000000", StatementNumber = no, StatementDate = DateOnly.FromDateTime(DateTime.Today.AddDays(-1)),
                ReceivedAt = now.AddHours(-hoursAgo), CreatedAt = now.AddHours(-hoursAgo + 1), GmailMessageId = Guid.NewGuid().ToString("N"),
                PartId = "1", FileName = b == Bank.Nlb ? "20261201 000000000000000000.pdf" : $"000000000000000000 Izvod br. {no}-Realizovani.PDF",
                Sha256 = Guid.NewGuid().ToString("N"), Status = st, SubmittedAt = st is StatementStatus.Printed ? now.AddHours(-hoursAgo + 1) : null,
                PrintCount = st is StatementStatus.Printed ? 1 : 0, Note = note, PrinterName = printer,
            };
            r.Id = s.Insert(r);
            s.AddActivity(st == StatementStatus.NeedsReview ? "warn" : "info", $"Преузет {Processor.Describe(r)} – {StatusText.Of(st)}.", r.Id);
        }
        Add(Bank.Raiffeisen, "197", 26, StatementStatus.Printed);
        Add(Bank.Nlb, null, 25, StatementStatus.Printed);
        Add(Bank.Raiffeisen, "198", 3, StatementStatus.Printed);
        Add(Bank.Nlb, null, 2, StatementStatus.NeedsReview, "Пример: рад је прекинут током слања на штампу – исход непознат.");
        s.AddActivity("info", "ПРЕГЛЕД ИНТЕРФЕЈСА – измишљени подаци.");
    }
}
