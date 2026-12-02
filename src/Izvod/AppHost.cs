using System.Net.NetworkInformation;
using Izvod.Core;
using Izvod.Data;
using Izvod.Windows;
using Microsoft.Win32;

namespace Izvod;

/// <summary>Повезује делове апликације и покреће периодичну обраду у позадини.</summary>
public sealed class AppHost : IDisposable
{
    public SqliteStore Store { get; }
    public WindowsPrinterBackend Printer { get; }
    public GoogleOAuth Auth { get; }
    public GmailClient Gmail { get; }
    public Processor Processor { get; }

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(60) };
    private System.Threading.Timer? _mailTimer;
    private System.Threading.Timer? _printerTimer;
    private int _running;
    private volatile bool _again;
    private volatile bool _againMail;

    public bool Busy => _running == 1;
    public event Action? StateChanged;

    public AppHost()
    {
        Store = new SqliteStore(AppPaths.Database);
        if (Store.GetSetting(SettingKeys.RetentionMonths) is null) Store.SetSetting(SettingKeys.RetentionMonths, "24");
        if (Store.GetSetting(SettingKeys.PollMinutes) is null) Store.SetSetting(SettingKeys.PollMinutes, "3");

        Printer = new WindowsPrinterBackend(() => int.TryParse(Store.GetSetting(SettingKeys.RenderDpi), out var d) && d >= 150 ? d : 600);
        Auth = new GoogleOAuth(_http);
        Gmail = new GmailClient(_http, Auth, () => Store.GetSetting(SettingKeys.MailboxAddress));
        Processor = new Processor(Store, Gmail, Printer, new DpapiArchive(AppPaths.Archive), new SystemClock());
        Processor.Changed += () => StateChanged?.Invoke();
    }

    public bool IsConfigured =>
        Processor.StartDate is not null &&
        !string.IsNullOrWhiteSpace(Processor.PrinterName) &&
        GoogleOAuth.LoadClient() is not null &&
        GoogleOAuth.HasRefreshToken;

    public int PollMinutes => int.TryParse(Store.GetSetting(SettingKeys.PollMinutes), out var m) && m is >= 1 and <= 60 ? m : 3;

    public async Task StartAsync()
    {
        Store.AddActivity("info", "Апликација ИЗВОД је покренута.");
        try { await Processor.RecoverAsync(); }
        catch (Exception ex) { Log("Опоравак после покретања није успео", ex); }

        _mailTimer = new System.Threading.Timer(_ => Trigger(true), null, TimeSpan.FromSeconds(3), TimeSpan.FromMinutes(PollMinutes));
        _printerTimer = new System.Threading.Timer(_ => Trigger(false), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
        NetworkChange.NetworkAvailabilityChanged += OnNetwork;
        SystemEvents.PowerModeChanged += OnPower;
    }

    public void RestartTimers() => _mailTimer?.Change(TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(PollMinutes));

    /// <summary>Покреће циклус обраде у позадини. Ако је циклус већ у току, заказује још један по завршетку.</summary>
    public void Trigger(bool fetchMail)
    {
        if (Interlocked.Exchange(ref _running, 1) == 1)
        {
            _again = true;
            _againMail |= fetchMail;
            return;
        }
        StateChanged?.Invoke();
        _ = Task.Run(async () =>
        {
            try
            {
                var mail = fetchMail;
                do
                {
                    _again = false;
                    try { await Processor.RunCycleAsync(mail); }
                    catch (Exception ex) { Log("Грешка у циклусу обраде", ex); }
                    mail = _againMail;
                    _againMail = false;
                } while (_again);
            }
            finally
            {
                Interlocked.Exchange(ref _running, 0);
                StateChanged?.Invoke();
            }
        });
    }

    public void Log(string what, Exception ex)
    {
        FileLog.Write($"{what}: {ex}");
        try { Store.AddActivity("error", $"{what}: {ex.Message}"); } catch { }
    }

    private void OnNetwork(object? s, NetworkAvailabilityEventArgs e)
    {
        if (e.IsAvailable) Task.Delay(TimeSpan.FromSeconds(10)).ContinueWith(_ => Trigger(true));
    }

    private void OnPower(object? s, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) Task.Delay(TimeSpan.FromSeconds(20)).ContinueWith(_ => Trigger(true));
    }

    public void Dispose()
    {
        NetworkChange.NetworkAvailabilityChanged -= OnNetwork;
        SystemEvents.PowerModeChanged -= OnPower;
        _mailTimer?.Dispose();
        _printerTimer?.Dispose();
        // сачекати текући циклус (највише 30 с) да се не прекине упис у евиденцију
        for (var i = 0; i < 300 && _running == 1; i++) Thread.Sleep(100);
        Store.Dispose();
        _http.Dispose();
    }
}
