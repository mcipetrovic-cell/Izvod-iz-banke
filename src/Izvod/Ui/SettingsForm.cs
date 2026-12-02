using System.Globalization;
using Izvod.Core;
using Izvod.Windows;

namespace Izvod.Ui;

public sealed class SettingsForm : Form
{
    private readonly AppHost _host;
    private readonly bool _firstRun;

    private readonly TextBox _mailbox = new() { Width = 300 };
    private readonly Label _clientStatus = new() { AutoSize = true };
    private readonly Label _loginStatus = new() { AutoSize = true };
    private readonly ComboBox _printer = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 360 };
    private readonly Label _driver = new() { AutoSize = true, ForeColor = Theme.Muted };
    private readonly DateTimePicker _start = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "dd.MM.yyyy.", Width = 160 };
    private readonly NumericUpDown _retention = new() { Minimum = 0, Maximum = 240, Width = 80 };
    private readonly NumericUpDown _poll = new() { Minimum = 1, Maximum = 60, Width = 80 };
    private readonly CheckBox _autostart = new() { Text = "Покрени ИЗВОД аутоматски при пријави у Windows (препоручено)", AutoSize = true };
    private readonly Button _loginButton;

    public SettingsForm(AppHost host, bool firstRun)
    {
        _host = host;
        _firstRun = firstRun;
        Theme.Apply(this);
        Text = firstRun ? "ИЗВОД – почетно подешавање" : "ИЗВОД – подешавања";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        AutoScroll = true;
        Size = Theme.FitToScreen(760, 780);

        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(20, 12, 20, 12), AutoScroll = true };

        GroupBox Group(string title, params Control[] rows)
        {
            var g = new GroupBox { Text = title, Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(12, 8, 12, 8), Margin = new Padding(0, 0, 0, 12), Font = Theme.Bold };
            var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Font = Theme.Body };
            foreach (var r in rows) flow.Controls.Add(r);
            g.Controls.Add(flow);
            return g;
        }
        Control Line(params Control[] cs)
        {
            var f = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 2, 0, 2) };
            f.Controls.AddRange(cs);
            return f;
        }
        Label Cap(string t, int w = 0) => new() { Text = t, AutoSize = w == 0, Width = w, Margin = new Padding(0, 6, 6, 0) };
        Label Hint(string t) => new() { Text = t, AutoSize = true, MaximumSize = new Size(660, 0), ForeColor = Theme.Muted, Font = Theme.Small, Margin = new Padding(0, 2, 0, 6) };

        _loginButton = Theme.Button("Пријави се на Gmail…", async (_, _) => await Login(), primary: true);

        body.Controls.Add(Group("1. Електронска пошта (Gmail)",
            Line(Cap("Адреса сандучета:", 150), _mailbox),
            Line(Theme.Button("Учитај Google клијент (JSON)…", (_, _) => ImportClient()), _clientStatus),
            Line(_loginButton, _loginStatus),
            Hint("Апликација добија САМО дозволу за читање поште (gmail.readonly). Не може да брише поруке, " +
                 "шаље пошту нити мења да ли је порука прочитана. Приступни подаци се чувају шифровано на овом рачунару.")));

        body.Controls.Add(Group("2. Наменски штампач",
            Line(Cap("Штампач:", 150), _printer),
            Line(Cap("", 150), _driver),
            Line(Theme.Button("Пробна штампа", async (_, _) => await TestPrint())),
            Hint("Изводи се штампају ИСКЉУЧИВО на изабрани штампач. Ако он није доступан, изводи чекају – " +
                 "никада се не шаљу на подразумевани или други штампач.")));

        body.Controls.Add(Group("3. Преузимање и архива",
            Line(Cap("Штампај изводе примљене од:", 230), _start),
            Hint("Изводи примљени пре овог датума се не преузимају нити штампају (спречава штампање целе историје)."),
            Line(Cap("Чувај преузете изводе (месеци):", 230), _retention, Cap("0 = трајно")),
            Line(Cap("Провера поште на сваких (минута):", 230), _poll),
            _autostart));

        var ok = Theme.Button(firstRun ? "Сачувај и покрени" : "Сачувај", (_, _) => Save(), primary: true);
        var cancel = Theme.Button("Откажи", (_, _) => { DialogResult = DialogResult.Cancel; Close(); });
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(20, 8, 20, 8) };
        buttons.Controls.AddRange(new Control[] { cancel, ok });

        Controls.Add(body);
        Controls.Add(Theme.HeaderPanel("ИЗВОД", firstRun ? "Почетно подешавање" : "Подешавања"));
        Controls.Add(buttons);
        Controls.Add(Theme.Footer());

        _printer.SelectedIndexChanged += (_, _) => ShowDriver();
        LoadValues();
    }

    private void LoadValues()
    {
        var s = _host.Store;
        _mailbox.Text = s.GetSetting(SettingKeys.MailboxAddress) ?? "";
        _mailbox.PlaceholderText = "нпр. kancelarija@gmail.com";
        var printers = _host.Printer.InstalledPrinters();
        _printer.Items.AddRange(printers.Cast<object>().ToArray());
        var current = s.GetSetting(SettingKeys.PrinterName);
        var pick = current is not null && printers.Contains(current) ? current
            : printers.FirstOrDefault(p => p.Contains("1010", StringComparison.OrdinalIgnoreCase));
        if (pick is not null) _printer.SelectedItem = pick;
        if (current is not null && !printers.Contains(current))
            _driver.Text = $"Претходно подешени штампач „{current}“ више не постоји у Windows-у.";

        _start.Value = _host.Processor.StartDate?.ToDateTime(TimeOnly.MinValue) ?? DateTime.Today;
        _retention.Value = int.TryParse(s.GetSetting(SettingKeys.RetentionMonths), out var m) ? Math.Clamp(m, 0, 240) : 24;
        _poll.Value = _host.PollMinutes;
        _autostart.Checked = _firstRun || AutoStart.IsEnabled();
        UpdateAuthLabels();
    }

    private void UpdateAuthLabels()
    {
        var client = GoogleOAuth.LoadClient();
        _clientStatus.Text = client is null ? "Клијент није учитан" : "Клијент је учитан ✓";
        _clientStatus.ForeColor = client is null ? Theme.Bad : Theme.Ok;
        _loginStatus.Text = GoogleOAuth.HasRefreshToken ? "Пријављено ✓" : "Није пријављено";
        _loginStatus.ForeColor = GoogleOAuth.HasRefreshToken ? Theme.Ok : Theme.Bad;
        _loginButton.Enabled = client is not null;
    }

    private void ShowDriver()
    {
        if (_printer.SelectedItem is not string name) return;
        try
        {
            var st = _host.Printer.GetState(name);
            _driver.Text = $"Драјвер: {st.DriverName}   Порт: {st.PortName}" + (st.IsDefault ? "   (подразумевани)" : "") +
                           (st.Ready ? "" : $"\nСтање: {st.Problem}");
            _driver.ForeColor = st.Ready ? Theme.Muted : Theme.Warn;
        }
        catch (Exception ex)
        {
            _driver.Text = "Стање штампача није доступно: " + ex.Message;
        }
    }

    private void ImportClient()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Изаберите client_secret_….json преузет са Google Cloud конзоле",
            Filter = "Google OAuth клијент (*.json)|*.json",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            GoogleOAuth.ImportClientJson(File.ReadAllText(dlg.FileName));
            UpdateAuthLabels();
            Theme.Info(this, "Google клијент је учитан и шифровано сачуван.\n\nСада можете да обришете преузету JSON датотеку са диска.");
        }
        catch (Exception ex)
        {
            Theme.Error(this, "Датотека није исправна: " + ex.Message);
        }
    }

    private async Task Login()
    {
        var mailbox = _mailbox.Text.Trim();
        if (mailbox.Length == 0) { Theme.Error(this, "Унесите адресу сандучета."); return; }
        _loginButton.Enabled = false;
        _loginStatus.Text = "Пријава у прегледачу у току…";
        _loginStatus.ForeColor = Theme.Warn;
        try
        {
            await _host.Auth.AuthorizeInteractiveAsync(mailbox, CancellationToken.None);
            var email = await _host.Gmail.GetProfileEmailAsync(CancellationToken.None);
            if (!email.Equals(mailbox, StringComparison.OrdinalIgnoreCase))
            {
                GoogleOAuth.SignOut();
                Theme.Error(this, $"Пријављени сте као {email}, а подешено сандуче је {mailbox}. Пријава је поништена.");
            }
            else
            {
                _host.Store.AddActivity("info", $"Пријава на Gmail ({email}) је успела – дозвола само за читање.");
            }
        }
        catch (Exception ex)
        {
            Theme.Error(this, "Пријава није успела: " + ex.Message);
        }
        UpdateAuthLabels();
    }

    private async Task TestPrint()
    {
        if (_printer.SelectedItem is not string name) { Theme.Error(this, "Изаберите штампач."); return; }
        if (!Theme.Confirm(this, $"Одштампати пробну страну на „{name}“?")) return;
        try
        {
            await Task.Run(() => _host.Printer.PrintTestPage(name, $"IZVOD-PROBA-{DateTime.Now:HHmmss}"));
            _host.Store.AddActivity("info", $"Пробна страна послата на штампач „{name}“.");
            Theme.Info(this, "Пробна страна је послата. Проверите да ли су сва слова (Ђ, Ж, Љ, Њ, Ћ, Џ, Ш, Č, Ć, Đ, Š, Ž) исправна.");
        }
        catch (Exception ex)
        {
            Theme.Error(this, "Пробна штампа није успела: " + ex.Message);
        }
    }

    private void Save()
    {
        var s = _host.Store;
        var mailbox = _mailbox.Text.Trim();
        if (mailbox.Length == 0 || !mailbox.Contains('@')) { Theme.Error(this, "Унесите исправну адресу сандучета."); return; }
        if (_printer.SelectedItem is not string printer) { Theme.Error(this, "Изаберите наменски штампач (HP LaserJet 1010)."); return; }
        if (GoogleOAuth.LoadClient() is null || !GoogleOAuth.HasRefreshToken)
        {
            Theme.Error(this, "Учитајте Google клијент и пријавите се на Gmail пре чувања.");
            return;
        }
        if (!printer.Contains("1010", StringComparison.OrdinalIgnoreCase) &&
            !Theme.Confirm(this, $"Изабрани штампач „{printer}“ у називу нема „1010“. Да ли сте сигурни да је ово HP LaserJet 1010?"))
            return;

        var newStart = DateOnly.FromDateTime(_start.Value.Date);
        var oldStart = _host.Processor.StartDate;
        if (oldStart is not null && newStart < oldStart &&
            !Theme.Confirm(this, $"Померате почетни датум уназад ({oldStart:dd.MM.yyyy} → {newStart:dd.MM.yyyy}).\n" +
                                 "Изводи из тог периода који још нису евидентирани биће ОДШТАМПАНИ. Наставити?"))
            return;
        if (oldStart is null && newStart < DateOnly.FromDateTime(DateTime.Today.AddDays(-7)) &&
            !Theme.Confirm(this, $"Биће одштампани сви изводи примљени од {newStart:dd.MM.yyyy}. Наставити?"))
            return;

        var oldPrinter = s.GetSetting(SettingKeys.PrinterName);
        var driver = _host.Printer.GetState(printer).DriverName;
        s.SetSetting(SettingKeys.MailboxAddress, mailbox);
        s.SetSetting(SettingKeys.PrinterName, printer);
        s.SetSetting(SettingKeys.PrinterDriver, driver);
        s.SetSetting(SettingKeys.StartDate, newStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        if (oldStart is not null && newStart < oldStart) s.SetSetting(SettingKeys.LastSuccessfulSync, null);
        s.SetSetting(SettingKeys.RetentionMonths, ((int)_retention.Value).ToString(CultureInfo.InvariantCulture));
        s.SetSetting(SettingKeys.PollMinutes, ((int)_poll.Value).ToString(CultureInfo.InvariantCulture));
        try { AutoStart.Set(_autostart.Checked); }
        catch (Exception ex) { Theme.Error(this, "Аутоматско покретање није подешено: " + ex.Message); }

        if (oldPrinter != printer) s.AddActivity("info", $"Наменски штампач подешен: „{printer}“ (драјвер: {driver}).");
        s.AddActivity("info", "Подешавања су сачувана.");
        DialogResult = DialogResult.OK;
        Close();
    }
}
