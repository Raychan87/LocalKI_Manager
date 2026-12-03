using System.Diagnostics;

namespace Local_KI_Manager;

/// <summary>
/// Gemeinsame Bausteine der großen Verwaltungsfenster (llama.cpp-Modelle, Bilder &amp; Rezepte, Einstellungen): Farbschema (hell/dunkel),
/// DPI-Skalierung und einheitliche Knöpfe, Auswahlfelder, Abschnitte und Chips.
/// </summary>
internal abstract class WindowBase : Form
{
    protected WindowBase(string title, Icon icon)
    {
        Text = title;
        Icon = icon;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = ThemeColors.Background;
        ForeColor = ThemeColors.Text;
        Font = new Font("Segoe UI", 10f);
        KeyPreview = true;
        HandleCreated += (_, _) => Dwm.TitleBar(Handle);
        Load += (_, _) => Dwm.ThemedScrollBarsIn(this);
    }

    /// <summary>
    /// Eingabe-Auswahlfelder (ComboBox mit freiem Text) markieren ihren Text beim Füllen blau – sieht aus wie
    /// „ausgewählt“. Nach dem Aufbau die Markierung aufheben (auch in Unterelementen).
    /// </summary>
    protected void ClearMarker(Control root)
    {
        if (!IsHandleCreated) return;
        BeginInvoke(() =>
        {
            void Recursive(Control c)
            {
                if (c is ComboBox { DropDownStyle: ComboBoxStyle.DropDown, Focused: false } cb && cb.IsHandleCreated) cb.SelectionLength = 0;
                foreach (Control k in c.Controls) Recursive(k);
            }
            Recursive(root);
        });
    }

    /// <summary>Pixel bei 96 dpi → Pixel auf diesem Bildschirm.</summary>
    protected int S(int px) => (int)Math.Round(px * DeviceDpi / 96f);

    protected FlowLayoutPanel Column() => new()
    {
        FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0),
    };

    /// <summary>Elemente nebeneinander; das erste beginnt bündig links, Knöpfe mit gleichem Abstand.</summary>
    protected FlowLayoutPanel TextLine(params Control[] c)
    {
        var z = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, Margin = new Padding(0, S(6), 0, 0) };
        for (int i = 0; i < c.Length; i++)
            if (c[i] is not Label) c[i].Margin = new Padding(i == 0 ? 0 : S(8), 0, 0, 0);
        z.Controls.AddRange(c);
        return z;
    }

    protected Label Section(string t) => new()
    {
        Text = t, AutoSize = true, Font = new Font("Segoe UI Semibold", 11.5f), ForeColor = ThemeColors.Accent, Margin = new Padding(0, S(18), 0, S(2)),
    };

    protected static Label Dimmed(string t) => new() { Text = t, AutoSize = true, ForeColor = ThemeColors.Dimmed, Margin = new Padding(0, 6, 8, 0) };

    protected static TextBox Input(string hint, int width) => new()
    {
        PlaceholderText = hint, Width = width, BackColor = ThemeColors.Surface, ForeColor = ThemeColors.Text, BorderStyle = BorderStyle.FixedSingle,
    };

    protected static ComboBox Dropdown(int width, params string[] entryList)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = width, BackColor = ThemeColors.Surface, ForeColor = ThemeColors.Text, FlatStyle = FlatStyle.Flat };
        c.Items.AddRange(entryList);
        if (entryList.Length > 0) c.SelectedIndex = 0;
        return c;
    }

    protected NumericUpDown Number(int min, int max) => new()
    {
        Minimum = min, Maximum = max, Width = S(90), BackColor = ThemeColors.Surface, ForeColor = ThemeColors.Text, BorderStyle = BorderStyle.FixedSingle,
    };

    protected static Button MakeButton(string text, Color color)
    {
        var b = new Button
        {
            Text = text, AutoSize = true, Padding = new Padding(10, 3, 10, 3), Margin = new Padding(8, 0, 0, 0),
            FlatStyle = FlatStyle.Flat, BackColor = color, UseMnemonic = true,
            // Rote Knöpfe (Entfernen, Papierkorb): weiße Schrift, im hellen Design wäre dunkle Schrift auf Rot schlecht lesbar
            ForeColor = color == ThemeColors.Red ? Color.White : ThemeColors.Text,
        };
        b.FlatAppearance.BorderColor = ThemeColors.Border;
        return b;
    }

    /// <summary>Knopf in Höhe eines Eingabefelds (z. B. „Kopieren“ neben einem Textfeld).</summary>
    protected static Button FieldButton(string text, TextBox fieldControl)
    {
        var b = MakeButton(text, ThemeColors.Surface);
        b.AutoSize = false;
        b.Padding = Padding.Empty;
        b.TextAlign = ContentAlignment.MiddleCenter;
        // Größe erst, wenn Feld und Knopf ihre endgültige Schrift haben (geerbt vom Fenster)
        bool sets = false;
        void Adjust()
        {
            if (sets) return;
            sets = true;
            // etwas kleinere Schrift, damit der Text in die Höhe des Eingabefelds passt
            b.Font = new Font(fieldControl.Font.FontFamily, fieldControl.Font.Size * 0.9f);
            b.Height = fieldControl.Height + 2;
            b.Width = TextRenderer.MeasureText(text, b.Font).Width + 24;
            b.Margin = new Padding(b.Margin.Left, Math.Max(0, (fieldControl.Height - b.Height) / 2), 0, 0);
            sets = false;
        }
        Adjust();
        fieldControl.SizeChanged += (_, _) => Adjust();
        fieldControl.FontChanged += (_, _) => Adjust();
        return b;
    }

    protected Label Chip(string text, Color color, string? tip = null)
    {
        var l = new Label
        {
            Text = text, AutoSize = true, ForeColor = color, BackColor = ThemeColors.Surface, Padding = new Padding(S(8), S(3), S(8), S(3)),
            Margin = new Padding(0, 0, S(6), S(6)),
        };
        if (tip != null) new ToolTip().SetToolTip(l, tip);
        return l;
    }

    protected static void Open(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    /// <summary>Datei im Explorer markieren (oder den Ordner öffnen).</summary>
    protected static void InExplorer(string path)
    {
        try
        {
            if (File.Exists(path)) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            else if (Directory.Exists(path)) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch { }
    }

    protected static string Gb(long b) => $"{b / 1073741824.0:0.0} GB";

    protected static void ToRecycleBin(string f)
    {
        if (Directory.Exists(f))
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(f, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                                                                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        else
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(f, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                                                               Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
    }

    /// <summary>Gezeichneter Listeneintrag: Hintergrund (gewählt/normal) und zwei Textzeilen, rechts ein kurzer Wert.</summary>
    protected void DrawEntry(DrawItemEventArgs e, bool selected, string line1, string line2, string right, Color rightColor, Color entry)
    {
        Graphics g = e.Graphics;
        Rectangle r = e.Bounds;
        using (var hg = new SolidBrush(selected ? ThemeColors.AccentDark : ThemeColors.Surface)) g.FillRectangle(hg, r);
        using var bold = new Font(Font, FontStyle.Bold);
        using var small = new Font(Font.FontFamily, Font.Size * 0.88f);
        var tf = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        int x = r.X + S(14);
        if (entry != Color.Empty)
        {
            using var b = new SolidBrush(entry);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.FillEllipse(b, r.X + S(4), r.Y + S(11), S(6), S(6));
        }
        int rightWidth = right.Length > 0 ? TextRenderer.MeasureText(right, small).Width + S(10) : 0;
        TextRenderer.DrawText(g, line1, bold, new Rectangle(x, r.Y + S(6), r.Width - x - rightWidth - S(6), S(22)), ThemeColors.Text, tf);
        TextRenderer.DrawText(g, line2, small, new Rectangle(x, r.Y + S(27), r.Width - x - S(10), S(20)), ThemeColors.Dimmed, tf);
        if (right.Length > 0)
            TextRenderer.DrawText(g, right, small, new Rectangle(r.Right - rightWidth - S(6), r.Y + S(8), rightWidth, S(20)), rightColor, tf | TextFormatFlags.Right);
    }

    protected void DrawHeader(DrawItemEventArgs e, string text)
    {
        using (var hg = new SolidBrush(ThemeColors.Surface)) e.Graphics.FillRectangle(hg, e.Bounds);
        using var small = new Font(Font.FontFamily, Font.Size * 0.88f);
        TextRenderer.DrawText(e.Graphics, text, small, new Rectangle(e.Bounds.X + S(10), e.Bounds.Y + S(12), e.Bounds.Width - S(20), S(20)), ThemeColors.Accent,
                              TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
    }
}
