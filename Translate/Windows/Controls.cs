namespace Local_KI_Translate;

/// <summary>Einheitliche Bedienelemente: gleiche Schrift, gleiche Höhe, gleiche Farben in allen Fenstern.</summary>
internal static class Ui
{
    public static readonly Font BaseFont = new("Segoe UI", 10f);
    public static readonly Font TextFont = new("Segoe UI", 11f);
    public static readonly Font TitleFont = new("Segoe UI Semibold", 14f);
    public static readonly Font SectionFont = new("Segoe UI Semibold", 11.5f);

    /// <summary>Pixel bei 96 dpi → Pixel auf dem Bildschirm des Elements.</summary>
    public static int S(Control c, int px) => (int)Math.Round(px * c.DeviceDpi / 96f);

    /// <summary>Einheitliche Höhe für Knöpfe, Auswahlfelder und Beschriftungen einer Zeile.</summary>
    public static int RowHeight(Control c) => S(c, 32);

    public static Button NewButton(string text, bool primary = false)
    {
        var b = new Button
        {
            Text = text, Font = BaseFont, AutoSize = false, FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleCenter,
            BackColor = primary ? Palette.AccentDark : Palette.Surface, ForeColor = Palette.Text, Cursor = Cursors.Hand,
            UseMnemonic = false, Padding = Padding.Empty, Margin = Padding.Empty,
        };
        b.FlatAppearance.BorderColor = primary ? Palette.Accent : Palette.Border;
        b.FlatAppearance.MouseOverBackColor = primary ? Palette.AccentHover : Palette.Border;
        b.EnabledChanged += (_, _) => b.ForeColor = b.Enabled ? Palette.Text : Palette.Dimmed;
        return b;
    }

    /// <summary>Breite eines Knopfs passend zum Text.</summary>
    public static int ButtonWidth(Button b) => TextRenderer.MeasureText(b.Text, b.Font).Width + S(b, 28);

    public static ThemedComboBox NewCombo(params object[] items)
    {
        var c = new ThemedComboBox();
        c.Items.AddRange(items);
        if (items.Length > 0) c.SelectedIndex = 0;
        return c;
    }

    /// <summary>Einzeilige Beschriftung mit fester Höhe: senkrecht mittig, zu lang → „…“.</summary>
    public static Label RowLabel(string text, Color? color = null, ContentAlignment alignment = ContentAlignment.MiddleLeft) => new()
    {
        Text = text, Font = BaseFont, AutoSize = false, AutoEllipsis = true, TextAlign = alignment,
        ForeColor = color ?? Palette.Text, BackColor = Color.Transparent, Margin = Padding.Empty, UseMnemonic = false,
    };

    /// <summary>Beschriftung mit eigener Breite (für Tabellen und Reihen).</summary>
    public static Label TextLabel(string text, Color? color = null) => new()
    {
        Text = text, Font = BaseFont, AutoSize = true, ForeColor = color ?? Palette.Text, BackColor = Color.Transparent, UseMnemonic = false,
    };

    public static TextBox NewInput(string placeholder = "") => new()
    {
        PlaceholderText = placeholder, Font = BaseFont, BackColor = Palette.Surface, ForeColor = Palette.Text, BorderStyle = BorderStyle.FixedSingle,
    };

    public static CheckBox NewCheckBox(string text) => new()
    {
        Text = text, Font = BaseFont, AutoSize = true, ForeColor = Palette.Text, FlatStyle = FlatStyle.Flat, Margin = Padding.Empty, UseMnemonic = false,
    };

    public static NumericUpDown NewNumber(int min, int max, int value) => new()
    {
        Minimum = min, Maximum = max, Value = Math.Clamp(value, min, max), Font = BaseFont,
        BackColor = Palette.Surface, ForeColor = Palette.Text, BorderStyle = BorderStyle.FixedSingle,
    };
}

/// <summary>
/// Auswahlfeld in den Farben der Palette: Einträge selbst gezeichnet (keine blaue Systemmarkierung), Pfeil-Bereich übermalt,
/// Höhe exakt einstellbar (<see cref="SetHeight"/>) – damit es so hoch ist wie die Knöpfe daneben.
/// </summary>
internal sealed class ThemedComboBox : ComboBox
{
    private const int WM_PAINT = 0x0F;

    public ThemedComboBox()
    {
        DropDownStyle = ComboBoxStyle.DropDownList;
        DrawMode = DrawMode.OwnerDrawFixed;
        FlatStyle = FlatStyle.Flat;
        Font = Ui.BaseFont;
        BackColor = Palette.Surface;
        ForeColor = Palette.Text;
        Margin = Padding.Empty;
        SetHeight(Ui.RowHeight(this));
        HandleCreated += (_, _) => SetHeight(Ui.RowHeight(this));   // erst mit Handle ist der Rand sicher bekannt
    }

    /// <summary>Gesamthöhe in Pixeln (ItemHeight wird passend gewählt).</summary>
    public void SetHeight(int height)
    {
        int border = Height - ItemHeight;
        ItemHeight = Math.Max(Font.Height, height - border);
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        bool inEditField = (e.State & DrawItemState.ComboBoxEdit) != 0;
        bool selected = !inEditField && (e.State & DrawItemState.Selected) != 0;
        using (var bg = new SolidBrush(selected ? Palette.AccentDark : Palette.Surface))
            e.Graphics.FillRectangle(bg, e.Bounds);
        Rectangle r = Rectangle.Inflate(e.Bounds, -Ui.S(this, 4), 0);
        TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]), Font, r, Enabled ? Palette.Text : Palette.Dimmed,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg != WM_PAINT || DropDownStyle == ComboBoxStyle.Simple) return;
        using Graphics g = Graphics.FromHwnd(Handle);
        int bw = SystemInformation.VerticalScrollBarWidth;
        var button = new Rectangle(Width - bw - 1, 1, bw, Height - 2);
        using (var bg = new SolidBrush(Palette.Surface)) g.FillRectangle(bg, button);
        // Pfeil (Chevron)
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        float mx = button.Left + button.Width / 2f, my = button.Top + button.Height / 2f, s = Ui.S(this, 4);
        using (var pen = new Pen(Enabled ? Palette.Dimmed : Palette.Border, Math.Max(1.5f, Ui.S(this, 2) * 0.75f)))
            g.DrawLines(pen, new[] { new PointF(mx - s, my - s / 2), new PointF(mx, my + s / 2), new PointF(mx + s, my - s / 2) });
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
        using var frame = new Pen(Focused || DroppedDown ? Palette.Accent : Palette.Border);
        g.DrawRectangle(frame, 0, 0, Width - 1, Height - 1);
    }
}

/// <summary>
/// Mehrzeiliges Textfeld mit Innenabstand und Rahmen (lila bei Fokus). Eingabe und Übersetzung nutzen dieselbe
/// Klasse – damit sehen beide Seiten exakt gleich aus.
/// </summary>
internal sealed class TextFrame : Panel
{
    public TextBox Box { get; }

    public TextFrame(bool readOnly)
    {
        BackColor = Palette.Surface;
        DoubleBuffered = true;
        Box = new TextBox
        {
            Multiline = true, ScrollBars = ScrollBars.Vertical, WordWrap = true, AcceptsReturn = true, AcceptsTab = false,
            ReadOnly = readOnly, BorderStyle = BorderStyle.None, Font = Ui.TextFont, Dock = DockStyle.Fill,
        };
        // Farben nach ReadOnly setzen (ReadOnly würde sonst den grauen Systemhintergrund nehmen)
        Box.BackColor = Palette.Surface;
        Box.ForeColor = Palette.Text;
        Dwm.ThemedScrollBars(Box);
        Box.GotFocus += (_, _) => Invalidate();
        Box.LostFocus += (_, _) => Invalidate();
        Controls.Add(Box);
        Padding = new Padding(Ui.S(this, 10), Ui.S(this, 8), Ui.S(this, 2), Ui.S(this, 8));
        Click += (_, _) => Box.Focus();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Box.Focused ? Palette.Accent : Palette.Border);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }
}

/// <summary>
/// Hinweisleiste über dem Inhalt (z. B. „Japanisch ist für Windows-OCR nicht installiert“): vollständiger Text mit gelbem
/// Rand, ein Knopf für die Abhilfe und ✕ zum Schließen. Die Höhe richtet sich nach dem umbrochenen Text (<see cref="HeightFor"/>).
/// </summary>
internal sealed class HintBar : Panel
{
    private readonly Label message;
    private readonly Button close;

    public HintBar()
    {
        BackColor = Palette.Surface;
        DoubleBuffered = true;
        Visible = false;
        message = new Label { AutoSize = false, Font = Ui.BaseFont, ForeColor = Palette.Text, BackColor = Color.Transparent, UseMnemonic = false };
        Action = Ui.NewButton("");
        close = Ui.NewButton("✕");
        close.Click += (_, _) => Visible = false;
        Controls.AddRange(new Control[] { message, Action, close });
        Resize += (_, _) => Arrange();
    }

    /// <summary>Knopf für die Abhilfe (z. B. „Spracheinstellungen öffnen“).</summary>
    public Button Action { get; }

    public void ShowHint(string text, string action)
    {
        message.Text = "⚠  " + text;
        Action.Text = action;
        Visible = true;
        Arrange();
    }

    /// <summary>Höhe bei dieser Breite: so viel, dass der ganze Text umbrochen hineinpasst.</summary>
    public int HeightFor(int width)
    {
        int textHeight = TextRenderer.MeasureText(message.Text, message.Font, new Size(Math.Max(50, TextWidth(width)), int.MaxValue),
            TextFormatFlags.WordBreak).Height;
        return Math.Max(Ui.RowHeight(this), textHeight) + 2 * S(10);
    }

    private int TextWidth(int width) => width - S(16) - S(10) - Ui.ButtonWidth(Action) - S(8) - S(36) - S(10);

    private void Arrange()
    {
        int p = S(10), h = Ui.RowHeight(this), cw = S(36), aw = Ui.ButtonWidth(Action);
        close.SetBounds(Width - p - cw, (Height - h) / 2, cw, h);
        Action.SetBounds(close.Left - S(8) - aw, (Height - h) / 2, aw, h);
        message.SetBounds(S(16), p, Math.Max(50, TextWidth(Width)), Height - 2 * p);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Palette.Yellow);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        using var brush = new SolidBrush(Palette.Yellow);
        e.Graphics.FillRectangle(brush, 0, 0, S(4), Height);
    }

    private int S(int px) => Ui.S(this, px);
}
