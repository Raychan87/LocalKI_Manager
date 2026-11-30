using System.Diagnostics;

namespace LokalKI.Tray;

/// <summary>
/// Gemeinsame Bausteine der großen Verwaltungsfenster (llama.cpp-Modelle, Bilder &amp; Rezepte): dunkles Farbschema,
/// DPI-Skalierung und einheitliche Knöpfe, Auswahlfelder, Abschnitte und Chips.
/// </summary>
internal abstract class FensterBasis : Form
{
    protected FensterBasis(string titel, Icon icon)
    {
        Text = titel;
        Icon = icon;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Farben.Hintergrund;
        ForeColor = Farben.Text;
        Font = new Font("Segoe UI", 10f);
        KeyPreview = true;
        HandleCreated += (_, _) => Dwm.DunkleTitelleiste(Handle);
    }

    /// <summary>
    /// Eingabe-Auswahlfelder (ComboBox mit freiem Text) markieren ihren Text beim Füllen blau – sieht aus wie
    /// „ausgewählt“. Nach dem Aufbau die Markierung aufheben (auch in Unterelementen).
    /// </summary>
    protected void MarkierungAufheben(Control wurzel)
    {
        if (!IsHandleCreated) return;
        BeginInvoke(() =>
        {
            void Rekursiv(Control c)
            {
                if (c is ComboBox { DropDownStyle: ComboBoxStyle.DropDown, Focused: false } cb && cb.IsHandleCreated) cb.SelectionLength = 0;
                foreach (Control k in c.Controls) Rekursiv(k);
            }
            Rekursiv(wurzel);
        });
    }

    /// <summary>Pixel bei 96 dpi → Pixel auf diesem Bildschirm.</summary>
    protected int S(int px) => (int)Math.Round(px * DeviceDpi / 96f);

    protected FlowLayoutPanel Spalte() => new()
    {
        FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0),
    };

    /// <summary>Elemente nebeneinander; das erste beginnt bündig links, Knöpfe mit gleichem Abstand.</summary>
    protected FlowLayoutPanel Zeile(params Control[] c)
    {
        var z = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, Margin = new Padding(0, S(6), 0, 0) };
        for (int i = 0; i < c.Length; i++)
            if (c[i] is not Label) c[i].Margin = new Padding(i == 0 ? 0 : S(8), 0, 0, 0);
        z.Controls.AddRange(c);
        return z;
    }

    protected Label Abschnitt(string t) => new()
    {
        Text = t, AutoSize = true, Font = new Font("Segoe UI Semibold", 11.5f), ForeColor = Farben.Akzent, Margin = new Padding(0, S(18), 0, S(2)),
    };

    protected static Label Gedimmt(string t) => new() { Text = t, AutoSize = true, ForeColor = Farben.Gedimmt, Margin = new Padding(0, 6, 8, 0) };

    protected static TextBox Eingabe(string hinweis, int breite) => new()
    {
        PlaceholderText = hinweis, Width = breite, BackColor = Farben.Flaeche, ForeColor = Farben.Text, BorderStyle = BorderStyle.FixedSingle,
    };

    protected static ComboBox Auswahl(int breite, params string[] eintraege)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = breite, BackColor = Farben.Flaeche, ForeColor = Farben.Text, FlatStyle = FlatStyle.Flat };
        c.Items.AddRange(eintraege);
        if (eintraege.Length > 0) c.SelectedIndex = 0;
        return c;
    }

    protected NumericUpDown Zahl(int min, int max) => new()
    {
        Minimum = min, Maximum = max, Width = S(90), BackColor = Farben.Flaeche, ForeColor = Farben.Text, BorderStyle = BorderStyle.FixedSingle,
    };

    protected static Button Knopf(string text, Color farbe)
    {
        var b = new Button
        {
            Text = text, AutoSize = true, Padding = new Padding(10, 3, 10, 3), Margin = new Padding(8, 0, 0, 0),
            FlatStyle = FlatStyle.Flat, BackColor = farbe, ForeColor = Farben.Text, UseMnemonic = true,
        };
        b.FlatAppearance.BorderColor = Farben.Linie;
        return b;
    }

    /// <summary>Knopf in Höhe eines Eingabefelds (z. B. „Kopieren“ neben einem Textfeld).</summary>
    protected static Button FeldKnopf(string text, TextBox feld)
    {
        var b = Knopf(text, Farben.Flaeche);
        b.AutoSize = false;
        b.Padding = Padding.Empty;
        b.TextAlign = ContentAlignment.MiddleCenter;
        // Größe erst, wenn Feld und Knopf ihre endgültige Schrift haben (geerbt vom Fenster)
        bool setzt = false;
        void Anpassen()
        {
            if (setzt) return;
            setzt = true;
            // etwas kleinere Schrift, damit der Text in die Höhe des Eingabefelds passt
            b.Font = new Font(feld.Font.FontFamily, feld.Font.Size * 0.9f);
            b.Height = feld.Height + 2;
            b.Width = TextRenderer.MeasureText(text, b.Font).Width + 24;
            b.Margin = new Padding(b.Margin.Left, Math.Max(0, (feld.Height - b.Height) / 2), 0, 0);
            setzt = false;
        }
        Anpassen();
        feld.SizeChanged += (_, _) => Anpassen();
        feld.FontChanged += (_, _) => Anpassen();
        return b;
    }

    protected Label Chip(string text, Color farbe, string? tipp = null)
    {
        var l = new Label
        {
            Text = text, AutoSize = true, ForeColor = farbe, BackColor = Farben.Flaeche, Padding = new Padding(S(8), S(3), S(8), S(3)),
            Margin = new Padding(0, 0, S(6), S(6)),
        };
        if (tipp != null) new ToolTip().SetToolTip(l, tipp);
        return l;
    }

    protected static void Oeffnen(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    /// <summary>Datei im Explorer markieren (oder den Ordner öffnen).</summary>
    protected static void ImExplorer(string pfad)
    {
        try
        {
            if (File.Exists(pfad)) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{pfad}\"") { UseShellExecute = true });
            else if (Directory.Exists(pfad)) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{pfad}\"") { UseShellExecute = true });
        }
        catch { }
    }

    protected static string Gb(long b) => $"{b / 1073741824.0:0.0} GB";

    protected static void InPapierkorb(string f)
    {
        if (Directory.Exists(f))
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(f, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                                                                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        else
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(f, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                                                               Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
    }

    /// <summary>Gezeichneter Listeneintrag: Hintergrund (gewählt/normal) und zwei Textzeilen, rechts ein kurzer Wert.</summary>
    protected void EintragZeichnen(DrawItemEventArgs e, bool gewaehlt, string zeile1, string zeile2, string rechts, Color rechtsFarbe, Color punkt)
    {
        Graphics g = e.Graphics;
        Rectangle r = e.Bounds;
        using (var hg = new SolidBrush(gewaehlt ? Farben.AkzentDunkel : Farben.Flaeche)) g.FillRectangle(hg, r);
        using var fett = new Font(Font, FontStyle.Bold);
        using var klein = new Font(Font.FontFamily, Font.Size * 0.88f);
        var tf = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        int x = r.X + S(14);
        if (punkt != Color.Empty)
        {
            using var b = new SolidBrush(punkt);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.FillEllipse(b, r.X + S(4), r.Y + S(11), S(6), S(6));
        }
        int rechtsBreite = rechts.Length > 0 ? TextRenderer.MeasureText(rechts, klein).Width + S(10) : 0;
        TextRenderer.DrawText(g, zeile1, fett, new Rectangle(x, r.Y + S(6), r.Width - x - rechtsBreite - S(6), S(22)), Farben.Text, tf);
        TextRenderer.DrawText(g, zeile2, klein, new Rectangle(x, r.Y + S(27), r.Width - x - S(10), S(20)), Farben.Gedimmt, tf);
        if (rechts.Length > 0)
            TextRenderer.DrawText(g, rechts, klein, new Rectangle(r.Right - rechtsBreite - S(6), r.Y + S(8), rechtsBreite, S(20)), rechtsFarbe, tf | TextFormatFlags.Right);
    }

    protected void KopfZeichnen(DrawItemEventArgs e, string text)
    {
        using (var hg = new SolidBrush(Farben.Flaeche)) e.Graphics.FillRectangle(hg, e.Bounds);
        using var klein = new Font(Font.FontFamily, Font.Size * 0.88f);
        TextRenderer.DrawText(e.Graphics, text, klein, new Rectangle(e.Bounds.X + S(10), e.Bounds.Y + S(12), e.Bounds.Width - S(20), S(20)), Farben.Akzent,
                              TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
    }
}
