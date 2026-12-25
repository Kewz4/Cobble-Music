using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace CobbleMusicUpdater;

// The question of PerformanceQuestion.cs as a window in the look of the updater's card (UpdateStatusForm.cs). It belongs to the card, lies
// in front of everything until it is answered, and is as tall as its text needs (English or Spanish, every screen scaling).
internal sealed class PerformanceQuestionForm : Form
{
    private const int CornerRadius = 18;
    private readonly TableLayoutPanel _table;
    private readonly Button _liteButton;
    private readonly Button _fullButton;

    public PerformanceAnswer Answer { get; private set; } = PerformanceAnswer.None;

    internal Button LiteButton => _liteButton;
    internal Button FullButton => _fullButton;

    internal PerformanceQuestionForm(PerformanceQuestionText text)
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Kewz's Cobblemon";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual; // over the card, see OnLoad
        ControlBox = false;
        ShowInTaskbar = false; // the card stands there for both
        TopMost = true;
        KeyPreview = true;
        BackColor = Color.FromArgb(22, 21, 31);
        ForeColor = Color.FromArgb(247, 245, 255);
        Font = new Font("Segoe UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
        DoubleBuffered = true;
        ClientSize = new Size(600, 236);

        Label title = Line("titleLabel", text.Title, 15F, FontStyle.Bold, Color.FromArgb(239, 230, 255), new Padding(0));
        Label question = Line("questionLabel", text.Question, 11F, FontStyle.Regular, Color.FromArgb(251, 249, 255), new Padding(1, 10, 0, 0));
        Label later = Line("laterLabel", text.Later, 8.5F, FontStyle.Regular, Color.FromArgb(166, 160, 185), new Padding(1, 12, 0, 0));
        _liteButton = Choice("liteButton", text.Lite, Color.FromArgb(101, 72, 154), Color.FromArgb(124, 90, 185), Color.FromArgb(77, 53, 120), 0);
        _fullButton = Choice("fullButton", text.Full, Color.FromArgb(57, 53, 73), Color.FromArgb(84, 72, 113), Color.FromArgb(43, 38, 58), 1);
        _liteButton.Margin = new Padding(0, 18, 6, 0);
        _fullButton.Margin = new Padding(6, 18, 0, 0);
        _liteButton.Click += (_, _) => Finish(PerformanceAnswer.Lite);
        _fullButton.Click += (_, _) => Finish(PerformanceAnswer.Full);
        var close = new Button
        {
            Name = "closeQuestionButton",
            Text = "×",
            AccessibleName = text.Close,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(57, 53, 73),
            ForeColor = Color.FromArgb(239, 230, 255),
            Font = new Font("Segoe UI", 9F, FontStyle.Bold, GraphicsUnit.Point),
            Size = new Size(36, 28),
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Margin = new Padding(0),
            TabIndex = 2
        };
        close.FlatAppearance.BorderSize = 0;
        close.FlatAppearance.MouseOverBackColor = Color.FromArgb(150, 68, 88);
        close.FlatAppearance.MouseDownBackColor = Color.FromArgb(110, 46, 62);
        close.Click += (_, _) => Finish(PerformanceAnswer.None);

        _table = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Color.Transparent,
            ColumnCount = 4,
            RowCount = 4,
            Location = new Point(25, 22),
            Margin = new Padding(0)
        };
        _table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 275));
        _table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 235));
        _table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 4));
        _table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 36));
        for (int row = 0; row < 4; row++) _table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _table.Controls.Add(title, 0, 0);
        _table.SetColumnSpan(title, 2);
        _table.Controls.Add(close, 3, 0);
        _table.Controls.Add(question, 0, 1);
        _table.SetColumnSpan(question, 4);
        _table.Controls.Add(_liteButton, 0, 2);
        _table.Controls.Add(_fullButton, 1, 2);
        _table.SetColumnSpan(_fullButton, 3);
        _table.Controls.Add(later, 0, 3);
        _table.SetColumnSpan(later, 4);
        Controls.Add(_table);
        foreach (Control surface in new Control[] { this, _table, title, question, later }) surface.MouseDown += (_, mouse) => UpdateStatusForm.DragWindow(this, mouse);
        ResumeLayout(performLayout: false);
        PerformLayout();
    }

    private static Label Line(string name, string text, float size, FontStyle style, Color color, Padding margin) => new()
    {
        Name = name,
        Text = text,
        AutoSize = true,
        Dock = DockStyle.Fill,
        Font = new Font("Segoe UI", size, style, GraphicsUnit.Point),
        ForeColor = color,
        BackColor = Color.Transparent,
        Margin = margin,
        UseMnemonic = false
    };

    private static Button Choice(string name, string text, Color color, Color over, Color down, int tab)
    {
        var button = new Button
        {
            Name = name,
            Text = text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowOnly,
            MinimumSize = new Size(0, 40),
            Dock = DockStyle.Fill,
            FlatStyle = FlatStyle.Flat,
            BackColor = color,
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 10F, FontStyle.Bold, GraphicsUnit.Point),
            UseMnemonic = false,
            TabIndex = tab
        };
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = over;
        button.FlatAppearance.MouseDownBackColor = down;
        return button;
    }

    // The window is as tall as its rows.
    protected override void OnLayout(LayoutEventArgs layoutEventArgs)
    {
        base.OnLayout(layoutEventArgs);
        if (_table is null) return;
        int margin = _table.Left, height = _table.Bottom + margin * 4 / 5, width = _table.Right + margin;
        if (ClientSize.Height != height || ClientSize.Width != width) ClientSize = new Size(width, height);
    }

    protected override void OnHandleCreated(EventArgs eventArgs)
    {
        base.OnHandleCreated(eventArgs);
        PerformLayout();
        ApplyRoundedRegion();
    }

    protected override void OnSizeChanged(EventArgs eventArgs)
    {
        base.OnSizeChanged(eventArgs);
        ApplyRoundedRegion();
    }

    // In front of the card, wherever the player has moved it; a window that starts off the screen stays there (the tests).
    protected override void OnLoad(EventArgs eventArgs)
    {
        base.OnLoad(eventArgs);
        if (Owner is { } card) Location = new Point(card.Left + (card.Width - Width) / 2, card.Top + (card.Height - Height) / 2);
        if (!OnAScreen()) return;
        Rectangle area = Screen.FromRectangle(Bounds).WorkingArea;
        Location = new Point(Math.Clamp(Left, area.Left, Math.Max(area.Left, area.Right - Width)), Math.Clamp(Top, area.Top, Math.Max(area.Top, area.Bottom - Height)));
    }

    protected override void OnShown(EventArgs eventArgs)
    {
        base.OnShown(eventArgs);
        if (OnAScreen()) Activate();
        ActiveControl = null; // an Enter that was still meant for the launcher answers nothing
    }

    private bool OnAScreen() => Screen.AllScreens.Any(screen => screen.Bounds.IntersectsWith(Bounds));

    protected override bool ProcessCmdKey(ref Message message, Keys keys)
    {
        if (keys != Keys.Escape) return base.ProcessCmdKey(ref message, keys);
        Finish(PerformanceAnswer.None);
        return true;
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        base.OnPaint(eventArgs);
        if (ClientSize.Width <= 1 || ClientSize.Height <= 1) return;
        eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using GraphicsPath path = UpdateStatusForm.CreateRoundedPath(new Rectangle(0, 0, ClientSize.Width - 1, ClientSize.Height - 1), Radius());
        using var border = new Pen(Color.FromArgb(124, 90, 185), 1F);
        eventArgs.Graphics.DrawPath(border, path);
    }

    private int Radius() => Math.Max(1, (int)Math.Round(CornerRadius * DeviceDpi / 96d));

    private void ApplyRoundedRegion()
    {
        if (!IsHandleCreated || ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
        using GraphicsPath path = UpdateStatusForm.CreateRoundedPath(ClientRectangle, Radius());
        Region = new Region(path);
    }

    internal void Finish(PerformanceAnswer answer)
    {
        if (IsDisposed) return;
        Answer = answer;
        Close();
    }
}
