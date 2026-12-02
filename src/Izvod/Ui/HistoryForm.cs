using Izvod.Core;

namespace Izvod.Ui;

public sealed class HistoryForm : Form
{
    private readonly AppHost _host;
    private readonly DataGridView _grid = new();
    private readonly TextBox _search = new() { Width = 220, PlaceholderText = "Рачун, број, датотека, напомена…" };
    private readonly ComboBox _bank = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
    private readonly ComboBox _status = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 190 };
    private readonly DateTimePicker _from = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "dd.MM.yyyy.", ShowCheckBox = true, Checked = false, Width = 140 };
    private readonly DateTimePicker _to = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "dd.MM.yyyy.", ShowCheckBox = true, Checked = false, Width = 140 };
    private readonly Button _reprint;
    private readonly Button _markPrinted;
    private readonly Label _count = new() { AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(0, 10, 0, 0) };
    private List<StatementRecord> _rows = new();

    public HistoryForm(AppHost host, bool reprintHint)
    {
        _host = host;
        Theme.Apply(this);
        Text = "ИЗВОД – историја извода";
        Size = Theme.FitToScreen(1250, 720);
        MinimumSize = new Size(900, 500);

        _bank.Items.AddRange(new object[] { "Све банке", BankRules.DisplayName(Bank.Nlb), BankRules.DisplayName(Bank.Raiffeisen) });
        _bank.SelectedIndex = 0;
        _status.Items.Add("Сви статуси");
        foreach (StatementStatus s in Enum.GetValues(typeof(StatementStatus))) _status.Items.Add(StatusText.Of(s));
        _status.SelectedIndex = 0;

        var filters = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(16, 12, 16, 4), WrapContents = true };
        Control Cap(string t) => new Label { Text = t, AutoSize = true, Margin = new Padding(8, 8, 4, 0), ForeColor = Theme.Muted };
        filters.Controls.AddRange(new Control[]
        {
            Cap("Претрага:"), _search, Cap("Банка:"), _bank, Cap("Статус:"), _status, Cap("Примљено од:"), _from, Cap("до:"), _to,
            Theme.Button("Примени", (_, _) => Reload(), primary: true),
        });
        _search.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { Reload(); e.SuppressKeyPress = true; } };

        _grid.Dock = DockStyle.Fill;
        _grid.ReadOnly = true;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.MultiSelect = false;
        _grid.RowHeadersVisible = false;
        _grid.BackgroundColor = Color.White;
        _grid.BorderStyle = BorderStyle.None;
        _grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
        _grid.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        _grid.ColumnHeadersDefaultCellStyle.Font = Theme.Bold;
        _grid.EnableHeadersVisualStyles = false;
        _grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(232, 236, 241);
        void Col(string name, string header, int width, bool fill = false)
        {
            var c = new DataGridViewTextBoxColumn { Name = name, HeaderText = header, Width = width };
            if (fill) c.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            _grid.Columns.Add(c);
        }
        Col("id", "Р. бр.", 60);
        Col("bank", "Банка", 120);
        Col("no", "Број извода", 85);
        Col("date", "Датум извода", 95);
        Col("received", "Примљено", 125);
        Col("file", "Назив датотеке", 230);
        Col("sent", "Послато на штампу", 125);
        Col("status", "Статус штампања", 150);
        Col("note", "Напомена", 250, fill: true);
        _grid.SelectionChanged += (_, _) => UpdateButtons();
        _grid.CellDoubleClick += (_, _) => ShowDetails();

        _reprint = Theme.Button("Понови штампање…", (_, _) => Reprint(), primary: true);
        _markPrinted = Theme.Button("Означи као одштампан", (_, _) => MarkPrinted());
        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(16, 8, 16, 4) };
        actions.Controls.AddRange(new Control[]
        {
            _reprint, _markPrinted, Theme.Button("Детаљи", (_, _) => ShowDetails()),
            Theme.Button("Освежи", (_, _) => Reload()), Theme.Button("Затвори", (_, _) => Close()), _count,
        });

        var gridPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16, 4, 16, 4) };
        gridPanel.Controls.Add(_grid);

        Controls.Add(gridPanel);
        Controls.Add(filters);
        Controls.Add(actions);
        Controls.Add(Theme.Footer());

        Load += (_, _) =>
        {
            Reload();
            if (reprintHint)
                Theme.Info(this, "Изаберите извод у табели и кликните „Понови штампање…“.");
        };
    }

    private void Reload()
    {
        var q = new StatementQuery
        {
            Text = string.IsNullOrWhiteSpace(_search.Text) ? null : _search.Text.Trim(),
            Bank = _bank.SelectedIndex switch { 1 => Bank.Nlb, 2 => Bank.Raiffeisen, _ => null },
            Status = _status.SelectedIndex > 0 ? (StatementStatus)Enum.GetValues(typeof(StatementStatus)).GetValue(_status.SelectedIndex - 1)! : null,
            ReceivedFrom = _from.Checked ? new DateTimeOffset(_from.Value.Date) : null,
            ReceivedTo = _to.Checked ? new DateTimeOffset(_to.Value.Date.AddDays(1)) : null,
        };
        _rows = _host.Store.Query(q).ToList();
        _grid.Rows.Clear();
        foreach (var r in _rows)
        {
            var i = _grid.Rows.Add(
                r.Id,
                BankRules.DisplayName(r.Bank),
                r.StatementNumber ?? "",
                r.StatementDate?.ToString("dd.MM.yyyy") ?? "",
                r.ReceivedAt.LocalDateTime.ToString("dd.MM.yyyy HH:mm"),
                r.FileName,
                r.SubmittedAt?.LocalDateTime.ToString("dd.MM.yyyy HH:mm") ?? "",
                StatusText.Of(r.Status) + (r.PrintCount > 1 ? $" ({r.PrintCount}×)" : ""),
                r.Note ?? "");
            _grid.Rows[i].Tag = r.Id;
            var color = r.Status switch
            {
                StatementStatus.NeedsReview or StatementStatus.Rejected => Theme.Bad,
                StatementStatus.Pending or StatementStatus.Queued or StatementStatus.Submitting => Theme.Warn,
                StatementStatus.Duplicate => Theme.Muted,
                _ => Color.Black,
            };
            _grid.Rows[i].Cells["status"].Style.ForeColor = color;
        }
        _count.Text = $"Приказано: {_rows.Count}";
        UpdateButtons();
    }

    private StatementRecord? Selected()
    {
        if (_grid.SelectedRows.Count == 0 || _grid.SelectedRows[0].Tag is not long id) return null;
        return _host.Store.Get(id);
    }

    private void UpdateButtons()
    {
        var r = Selected();
        _reprint.Enabled = r is not null && r.Status is not (StatementStatus.Submitting or StatementStatus.Queued or StatementStatus.Rejected);
        _markPrinted.Enabled = r is not null && r.Status == StatementStatus.NeedsReview;
    }

    private async void Reprint()
    {
        var r = Selected();
        if (r is null) return;
        var printer = _host.Processor.PrinterName;
        var warn = r.PrintCount > 0 ? $"\n\nПАЖЊА: овај извод је већ послат на штампу {r.PrintCount} пут(а)." : "";
        var auth = r.Status == StatementStatus.NeedsReview && r.AuthSummary is not null && r.AuthSummary.StartsWith("Пошиљалац није")
            ? "\n\nУПОЗОРЕЊЕ: пошиљалац ове поруке НИЈЕ потврђен. Штампајте само ако сте сигурни да је извод од банке." : "";
        if (!Theme.Confirm(this, $"Одштампати поново {Processor.Describe(r)}?\nДатотека: {r.FileName}\nШтампач: {printer}{warn}{auth}"))
            return;
        _reprint.Enabled = false;
        try
        {
            var id = r.Id;
            var (ok, msg) = await Task.Run(() => _host.Processor.ManualReprintAsync(id));
            if (ok) Theme.Info(this, msg); else Theme.Error(this, msg);
        }
        catch (Exception ex)
        {
            _host.Log("Ручна штампа", ex);
            Theme.Error(this, "Штампа није успела: " + ex.Message);
        }
        Reload();
    }

    private async void MarkPrinted()
    {
        var r = Selected();
        if (r is null) return;
        if (!Theme.Confirm(this, $"Потврђујете да је {Processor.Describe(r)} одштампан (проверили сте папир)?")) return;
        var id = r.Id;
        await Task.Run(() => _host.Processor.MarkAsPrintedAsync(id));
        Reload();
    }

    private static string FontInfo(StatementRecord r)
    {
        try
        {
            var data = new Izvod.Windows.DpapiArchive(Izvod.Windows.AppPaths.Archive).Load(r.ArchivePath);
            return data is null ? "" : PdfCheck.FontSummary(data);
        }
        catch { return ""; }
    }

    private void ShowDetails()
    {
        var r = Selected();
        if (r is null) return;
        Theme.Info(this,
            $"Запис бр. {r.Id}\n" +
            $"Банка: {BankRules.DisplayName(r.Bank)}\n" +
            $"Рачун: {r.Account}\n" +
            $"Број извода: {r.StatementNumber}\nДатум извода: {r.StatementDate:dd.MM.yyyy}\n" +
            $"Примљено: {r.ReceivedAt.LocalDateTime:dd.MM.yyyy HH:mm:ss}\n" +
            $"Датотека: {r.FileName} ({r.SizeBytes / 1024} KB, страна: {r.PageCount})\n" +
            $"SHA-256: {r.Sha256}\n" +
            $"Провера пошиљаоца: {r.AuthSummary}\n" +
            $"Статус: {StatusText.Of(r.Status)}\n" +
            $"Посао штампе: {r.JobName} на „{r.PrinterName}“\n" +
            $"Послато: {r.SubmittedAt?.LocalDateTime:dd.MM.yyyy HH:mm:ss}   Завршено: {r.CompletedAt?.LocalDateTime:dd.MM.yyyy HH:mm:ss}\n" +
            $"Број слања на штампу: {r.PrintCount}\n" +
            $"Архива: {(r.ArchivePath is null ? "уклоњено (рок чувања)" : "сачувано шифровано")}\n" +
            $"{FontInfo(r)}\n\n" +
            $"Напомена: {r.Note}");
    }
}
