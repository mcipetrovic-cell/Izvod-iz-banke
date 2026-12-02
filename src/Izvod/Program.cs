using Izvod.Ui;
using Izvod.Windows;

namespace Izvod;

internal static class Program
{
    private const string MutexName = @"Global\Izvod-SlaviaBrothers-1";
    private const string ShowEventName = @"Global\Izvod-SlaviaBrothers-Show";

    [STAThread]
    private static int Main(string[] args)
    {
        using var mutex = new Mutex(initiallyOwned: true, MutexName, out var created);
        if (!created)
        {
            // Апликација већ ради (можда у позадини) – само приказати њен прозор.
            try
            {
                using var ev = EventWaitHandle.OpenExisting(ShowEventName);
                ev.Set();
            }
            catch
            {
                // друга инстанца ради под другим корисником
            }
            return 0;
        }

        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

        // Режим прегледа интерфејса (за снимке екрана у CI): засебна фасцикла, пробни подаци, без поште и штампе.
        var previewIdx = Array.FindIndex(args, a => a.Equals("--ui-preview", StringComparison.OrdinalIgnoreCase));
        if (previewIdx >= 0)
            return UiPreview.Run(args.Length > previewIdx + 1 ? args[previewIdx + 1] : "main");

        try
        {
            AppPaths.EnsureCreated();
        }
        catch (Exception ex)
        {
            MessageBox.Show("Није могуће направити фасциклу са подацима: " + ex.Message, "ИЗВОД", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }

        Application.ThreadException += (_, e) => FileLog.Write("UI изузетак: " + e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => FileLog.Write("Необрађен изузетак: " + e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) => { FileLog.Write("Task изузетак: " + e.Exception); e.SetObserved(); };

        AppHost host;
        try
        {
            host = new AppHost();
        }
        catch (Exception ex)
        {
            FileLog.Write("Покретање: " + ex);
            MessageBox.Show("Није могуће отворити евиденцију извода: " + ex.Message, "ИЗВОД", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }

        using (host)
        {
            var startHidden = args.Contains("--tray", StringComparer.OrdinalIgnoreCase);
            if (!host.IsConfigured)
            {
                using var setup = new SettingsForm(host, firstRun: true);
                if (setup.ShowDialog() != DialogResult.OK) return 0;
                startHidden = false;
            }

            using var main = new MainForm(host, startHidden);
            using var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            var waiter = new Thread(() =>
            {
                while (showEvent.WaitOne())
                {
                    try { main.BeginInvoke(main.ShowFromTray); } catch { return; }
                }
            }) { IsBackground = true, Name = "Izvod-Show" };
            waiter.Start();

            _ = host.StartAsync();
            Application.Run(main);
        }
        return 0;
    }
}
