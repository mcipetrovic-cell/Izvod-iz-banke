using Izvod.Core;
using Izvod.Windows;

namespace Izvod.Ui;

public sealed class MainForm : Form
{
    private readonly AppHost _host;
    private readonly bool _startHidden;
    private bool _exitRequested;
    private bool _shownOnce;

    private readonly NotifyIcon _tray;
    private readonly ToolStripMenuItem _trayPause;
    private readonly Icon _iconOk = Theme.LoadIcon("izvod");
    private readonly Icon _iconPause = Theme.LoadIcon("izvod-pauza");
    private readonly Icon _iconBad = Theme.LoadIcon("izvod-greska");

    private readonly Label _autoValue = new();
    private readonly Label _mailValue = new();
    private readonly Label _printerValue = new();
    private readonly Label _todayValue = new();
    private readonly Label _sentValue = new();
    private readonly Label _waitingValue = new();
    private readonly Label _reviewValue = new();
    private readonly Label _printerCaption = new();
    private readonly Button _pauseButton;
    private readonly Button _checkButton;
    private readonly ListView _activity = new();
    private readonly System.Windows.Forms.Timer _uiTimer = new() { Interval = 10_000 };
    private int _lastReview = -1;

    public MainForm(AppHost host, bool startHidden)
    {
        _host = host;
        _startHidden = startHidden;
        Theme.Apply(this);
        Text = "ИЗВОД";
        MinimumSize = new Size(760, 560);
        Size = Theme.FitToScreen(900, 700);

        // ---- статус
        var status = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Padding = new Padding(20, 16, 20, 8),
            BackColor = Color.White,
        };
        status.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300));
        status.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        void Row(string caption, Label value, Label? captionLabel = null)
        {
            var c = captionLabel ?? new Label();
            c.Text = caption;
            c.AutoSize = true;
            c.ForeColor = Theme.Muted;
            c.Margin = new Padding(0, 4, 0, 4);
            value.AutoSize = true;
            value.Font = Theme.Bold;
            value.Margin = new Padding(0, 4, 0, 4);
            value.MaximumSize = new Size(520, 0);
            status.Controls.Add(c);
            status.Controls.Add(value);
        }
        Row("Аутоматско штампање:", _autoValue);
        Row("Електронска пошта:", _mailValue);
        Row("Штампач:", _printerValue, _printerCaption);
        Row("Данас преузетих извода:", _todayValue);
        Row("Данас послато на штампу:", _sentValue);
        Row("Чека на штампање:", _waitingValue);
        Row("За проверу:", _reviewValue);

        // ---- команде
        _checkButton = Theme.Button("Провери пошту", (_, _) => _host.Trigger(true), primary: true);
        _pauseButton = Theme.Button("Паузирај аутоматско штампање", (_, _) => TogglePause());
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(20, 14, 20, 6), WrapContents = true };
        buttons.Controls.AddRange(new Control[]
        {
            _checkButton,
            Theme.Button("Историја извода", (_, _) => OpenHistory(false)),
            Theme.Button("Понови штампање", (_, _) => OpenHistory(true)),
            Theme.Button("Пробна штампа", (_, _) => TestPrint()),
            _pauseButton,
            Theme.Button("Подешавања", (_, _) => OpenSettings()),
        });

        // ---- последње активности
        var actLabel = new Label { Text = "Последње активности", Dock = DockStyle.Top, Height = 28, Font = Theme.Bold, Padding = new Padding(20, 6, 0, 0), ForeColor = Theme.Header };
        _activity.Dock = DockStyle.Fill;
        _activity.View = View.Details;
        _activity.FullRowSelect = true;
        _activity.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        _activity.Columns.Add("Време", 140);
        _activity.Columns.Add("Опис", 680);
        _activity.BorderStyle = BorderStyle.None;
        var actPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(20, 0, 20, 12) };
        actPanel.Controls.Add(_activity);

        Controls.Add(actPanel);
        Controls.Add(actLabel);
        Controls.Add(buttons);
        Controls.Add(status);
        Controls.Add(Theme.HeaderPanel("ИЗВОД", "Аутоматско преузимање и штампа банковних извода"));
        Controls.Add(Theme.Footer());

        // ---- иконица поред сата
        _trayPause = new ToolStripMenuItem("Паузирај аутоматско штампање", null, (_, _) => TogglePause());
        var menu = new ContextMenuStrip();
        menu.Items.Add("Отвори ИЗВОД", null, (_, _) => ShowFromTray());
        menu.Items.Add("Провери пошту", null, (_, _) => _host.Trigger(true));
        menu.Items.Add(_trayPause);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Затвори програм", null, (_, _) => ExitApp());
        _tray = new NotifyIcon { Icon = _iconOk, Text = "ИЗВОД", Visible = true, ContextMenuStrip = menu };
        _tray.DoubleClick += (_, _) => ShowFromTray();

        _host.StateChanged += () =>
        {
            if (IsHandleCreated && !IsDisposed) BeginInvoke(RefreshView);
        };
        _uiTimer.Tick += (_, _) => RefreshView();
        _uiTimer.Start();
        HandleCreated += (_, _) => RefreshView();
    }

    protected override void SetVisibleCore(bool value)
    {
        if (!_shownOnce && _startHidden)
        {
            _shownOnce = true;
            if (!IsHandleCreated) CreateHandle();
            value = false;
        }
        base.SetVisibleCore(value);
    }

    public void ShowFromTray()
    {
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        RefreshView();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Затварање прозора НЕ гаси програм – наставља рад поред сата.
        if (!_exitRequested && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            _tray.ShowBalloonTip(3000, "ИЗВОД", "Програм наставља рад у позадини (иконица поред сата).", ToolTipIcon.Info);
            return;
        }
        _tray.Visible = false;
        base.OnFormClosing(e);
    }

    private void ExitApp()
    {
        if (!Theme.Confirm(this, "Ако затворите програм, банковни изводи се НЕЋЕ аутоматски штампати до следећег покретања.\n\nДа ли сте сигурни?"))
            return;
        _exitRequested = true;
        _host.Store.AddActivity("info", "Програм је затворен од стране корисника.");
        Close();
    }

    private void TogglePause()
    {
        var paused = !_host.Processor.AutoPrintPaused;
        if (paused && !Theme.Confirm(this, "Паузирати аутоматско штампање? Изводи ће се и даље преузимати, али неће се штампати док не наставите."))
            return;
        _host.Processor.AutoPrintPaused = paused;
        if (!paused) _host.Trigger(false);
        RefreshView();
    }

    private void OpenHistory(bool reprintHint)
    {
        using var f = new HistoryForm(_host, reprintHint);
        f.ShowDialog(this);
        RefreshView();
    }

    private void OpenSettings()
    {
        using var f = new SettingsForm(_host, firstRun: false);
        if (f.ShowDialog(this) == DialogResult.OK)
        {
            _host.RestartTimers();
            _host.Trigger(true);
        }
        RefreshView();
    }

    private async void TestPrint()
    {
        var guard = _host.Processor.CheckPrinter();
        if (guard is not null)
        {
            Theme.Error(this, "Пробна штампа није могућа: " + guard);
            return;
        }
        var name = _host.Processor.PrinterName!;
        if (!Theme.Confirm(this, $"Одштампати пробну страну на штампачу „{name}“?")) return;
        try
        {
            await Task.Run(() => _host.Printer.PrintTestPage(name, $"IZVOD-PROBA-{DateTime.Now:HHmmss}"));
            _host.Store.AddActivity("info", $"Пробна страна послата на штампач „{name}“.");
            Theme.Info(this, "Пробна страна је послата на штампу. Проверите да ли су сва слова исправна.");
        }
        catch (Exception ex)
        {
            _host.Log("Пробна штампа", ex);
            Theme.Error(this, "Пробна штампа није успела: " + ex.Message);
        }
        RefreshView();
    }

    private void RefreshView()
    {
        if (IsDisposed) return;
        try
        {
            var p = _host.Processor;
            var snap = p.Snapshot();
            var printerProblem = p.CheckPrinter();
            var printerName = p.PrinterName ?? "(није подешен)";
            var mailbox = _host.Store.GetSetting(SettingKeys.MailboxAddress);

            Set(_autoValue, snap.AutoPrintActive ? "Активно" : "Паузирано", snap.AutoPrintActive ? Theme.Ok : Theme.Warn);
            if (p.LastMailProblem is not null)
                Set(_mailValue, p.LastMailProblem, Theme.Bad);
            else if (p.LastMailSuccess is not null)
                Set(_mailValue, $"Повезано ({mailbox}) – последња провера {p.LastMailSuccess:HH:mm}", Theme.Ok);
            else
                Set(_mailValue, _host.Busy ? "Провера у току…" : "Чека прву проверу", Theme.Muted);

            _printerCaption.Text = $"Штампач „{printerName}“:";
            Set(_printerValue, printerProblem ?? "Спреман", printerProblem is null ? Theme.Ok : Theme.Bad);
            Set(_todayValue, snap.DownloadedToday.ToString(), Theme.Header);
            Set(_sentValue, snap.SentToPrintToday.ToString(), Theme.Header);
            Set(_waitingValue, snap.Waiting.ToString(), snap.Waiting > 0 ? Theme.Warn : Theme.Header);
            Set(_reviewValue, snap.NeedsReview == 0 ? "0" : $"{snap.NeedsReview} – отворите „Историја извода“", snap.NeedsReview > 0 ? Theme.Bad : Theme.Header);

            _pauseButton.Text = snap.AutoPrintActive ? "Паузирај аутоматско штампање" : "Настави аутоматско штампање";
            _trayPause.Text = _pauseButton.Text;
            _checkButton.Enabled = !_host.Busy;
            _checkButton.Text = _host.Busy ? "Провера у току…" : "Провери пошту";

            var problem = p.LastMailProblem is not null || printerProblem is not null || snap.NeedsReview > 0;
            _tray.Icon = problem ? _iconBad : snap.AutoPrintActive ? _iconOk : _iconPause;
            var tip = problem ? "ИЗВОД – потребна пажња" : snap.AutoPrintActive ? "ИЗВОД – активно" : "ИЗВОД – паузирано";
            _tray.Text = tip.Length > 63 ? tip[..63] : tip;

            if (_lastReview >= 0 && snap.NeedsReview > _lastReview)
                _tray.ShowBalloonTip(8000, "ИЗВОД", "Један или више извода је означено „За проверу“. Отворите Историју извода.", ToolTipIcon.Warning);
            _lastReview = snap.NeedsReview;

            var acts = _host.Store.RecentActivities(40);
            _activity.BeginUpdate();
            _activity.Items.Clear();
            foreach (var a in acts)
            {
                var it = new ListViewItem(a.Time.LocalDateTime.ToString("dd.MM. HH:mm:ss"));
                it.SubItems.Add(a.Text);
                it.ForeColor = a.Level switch { "error" => Theme.Bad, "warn" => Theme.Warn, _ => Color.Black };
                _activity.Items.Add(it);
            }
            _activity.EndUpdate();
        }
        catch (Exception ex)
        {
            FileLog.Write("Освежавање приказа: " + ex);
        }
    }

    private static void Set(Label l, string text, Color color)
    {
        l.Text = text;
        l.ForeColor = color;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _uiTimer.Dispose();
            _tray.Dispose();
        }
        base.Dispose(disposing);
    }
}
