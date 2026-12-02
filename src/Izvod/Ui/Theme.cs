using System.Reflection;

namespace Izvod.Ui;

internal static class Theme
{
    public static readonly Color Header = Color.FromArgb(31, 58, 95);
    public static readonly Color Accent = Color.FromArgb(46, 109, 164);
    public static readonly Color Background = Color.FromArgb(244, 246, 249);
    public static readonly Color Ok = Color.FromArgb(30, 130, 76);
    public static readonly Color Warn = Color.FromArgb(200, 120, 20);
    public static readonly Color Bad = Color.FromArgb(180, 40, 40);
    public static readonly Color Muted = Color.FromArgb(100, 110, 125);

    public static readonly Font Body = new("Segoe UI", 10f);
    public static readonly Font Bold = new("Segoe UI", 10f, FontStyle.Bold);
    public static readonly Font Title = new("Segoe UI Semibold", 18f);
    public static readonly Font Subtitle = new("Segoe UI", 10f);
    public static readonly Font Small = new("Segoe UI", 8.5f);

    public const string Copyright = "© Slavia Brothers, Geneva";

    public static Icon LoadIcon(string name)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream($"Izvod.Resources.{name}.ico");
        return s is null ? SystemIcons.Application : new Icon(s);
    }

    public static Panel HeaderPanel(string title, string subtitle)
    {
        var p = new Panel { Dock = DockStyle.Top, Height = 72, BackColor = Header };
        p.Controls.Add(new Label
        {
            Text = subtitle, ForeColor = Color.FromArgb(200, 215, 235), Font = Subtitle,
            AutoSize = true, Location = new Point(20, 44), BackColor = Color.Transparent,
        });
        p.Controls.Add(new Label
        {
            Text = title, ForeColor = Color.White, Font = Title,
            AutoSize = true, Location = new Point(16, 8), BackColor = Color.Transparent,
        });
        return p;
    }

    public static Label Footer() => new()
    {
        Text = Copyright, Dock = DockStyle.Bottom, Height = 26, TextAlign = ContentAlignment.MiddleCenter,
        ForeColor = Muted, Font = Small, BackColor = Color.FromArgb(232, 236, 241),
    };

    public static Button Button(string text, EventHandler onClick, bool primary = false)
    {
        var b = new Button
        {
            Text = text, AutoSize = true, Padding = new Padding(10, 4, 10, 4), Margin = new Padding(0, 0, 8, 8),
            Font = Body, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, MinimumSize = new Size(0, 36),
            BackColor = primary ? Accent : Color.White, ForeColor = primary ? Color.White : Header,
        };
        b.FlatAppearance.BorderColor = primary ? Accent : Color.FromArgb(190, 200, 212);
        b.Click += onClick;
        return b;
    }

    public static void Apply(Form f)
    {
        f.Font = Body;
        f.BackColor = Background;
        f.Icon = LoadIcon("izvod");
        f.StartPosition = FormStartPosition.CenterScreen;
    }

    /// <summary>Величина прозора ограничена на радну површину екрана.</summary>
    public static Size FitToScreen(int w, int h)
    {
        var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1366, 728);
        return new Size(Math.Min(w, wa.Width - 20), Math.Min(h, wa.Height - 20));
    }

    public static bool Confirm(IWin32Window owner, string text, string title = "ИЗВОД") =>
        MessageBox.Show(owner, text, title, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    public static void Info(IWin32Window? owner, string text) =>
        MessageBox.Show(owner, text, "ИЗВОД", MessageBoxButtons.OK, MessageBoxIcon.Information);

    public static void Error(IWin32Window? owner, string text) =>
        MessageBox.Show(owner, text, "ИЗВОД", MessageBoxButtons.OK, MessageBoxIcon.Warning);
}
