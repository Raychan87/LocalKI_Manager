using System.Text.RegularExpressions;

namespace LokalKI.Tray;

/// <summary>
/// Modell entfernen: Eintrag aus config.yaml (samt Gruppe, mit Sicherung). llama.cpp: GGUF-Dateien wahlweise in den
/// Papierkorb (nur wenn kein anderes Modell sie nutzt). Strata: das Preset wird mit gelöscht – sonst trägt der Manager
/// es beim nächsten Start wieder ein; die Modelldateien von Strata bleiben in Data\Strata.
/// </summary>
internal sealed class ModellEntfernenDialog : Form
{
    private readonly ListBox liste;
    private readonly Label info;
    private readonly CheckBox dateienWeg;
    private readonly Button entfernen;
    private List<ConfigDatei.Modell> alle = new();

    /// <summary>Entfernte Modell-IDs (leer = nichts geändert).</summary>
    public List<string> Entfernt { get; } = new();

    public ModellEntfernenDialog(Icon icon)
    {
        Text = "Local KI Manager – Modell entfernen";
        Icon = icon;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Farben.Hintergrund;
        ForeColor = Farben.Text;
        Font = new Font("Segoe UI", 10f);
        AutoScaleMode = AutoScaleMode.Font;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(18);

        var spalte = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        Controls.Add(spalte);
        spalte.Controls.Add(new Label { Text = "Welches Modell soll entfernt werden?", AutoSize = true, Font = new Font("Segoe UI Semibold", 11f) });
        liste = new ListBox
        {
            Width = 540, Height = 230, BackColor = Farben.Flaeche, ForeColor = Farben.Text, BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(3, 8, 3, 3),
        };
        info = new Label { AutoSize = true, MaximumSize = new Size(540, 0), ForeColor = Farben.Gedimmt, Margin = new Padding(3, 8, 3, 3) };
        dateienWeg = new CheckBox { AutoSize = true, ForeColor = Farben.Text, Checked = true, Visible = false, MaximumSize = new Size(540, 0) };
        entfernen = Knopf("Entfernen", Farben.Rot);
        var abbrechen = Knopf("Abbrechen", Farben.Flaeche);
        var knoepfe = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Margin = new Padding(0, 12, 0, 0) };
        knoepfe.Controls.AddRange(new Control[] { entfernen, abbrechen });
        spalte.Controls.AddRange(new Control[] { liste, info, dateienWeg, knoepfe });

        Fuellen();
        liste.SelectedIndexChanged += (_, _) => Anzeigen();
        entfernen.Click += async (_, _) => await EntfernenAsync();
        abbrechen.Click += (_, _) => Close();
        Anzeigen();
    }

    private static Button Knopf(string text, Color farbe)
    {
        var b = new Button
        {
            Text = text, AutoSize = true, Padding = new Padding(10, 2, 10, 2), Margin = new Padding(8, 0, 0, 0),
            FlatStyle = FlatStyle.Flat, BackColor = farbe, ForeColor = Farben.Text,
        };
        b.FlatAppearance.BorderColor = Farben.Linie;
        return b;
    }

    private void Fuellen()
    {
        alle = ConfigDatei.Modelle();
        liste.Items.Clear();
        foreach (ConfigDatei.Modell m in alle.Where(m => m.Id != "comfyui_auto")) liste.Items.Add(m);   // ComfyUI braucht der Bild-MCP
        if (liste.Items.Count > 0) liste.SelectedIndex = 0;
    }

    /// <summary>GGUF-Dateien (inkl. aller Teile) dieses Modells, die kein anderes Modell nutzt.</summary>
    private List<string> EigeneDateien(ConfigDatei.Modell m)
    {
        var andere = alle.Where(x => x.Id != m.Id).SelectMany(x => x.Gguf).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var dateien = new List<string>();
        foreach (string f in m.Gguf.Where(f => !andere.Contains(f)))
        {
            Match teil = Regex.Match(f, @"^(.*)-\d{5}-of-(\d{5})\.gguf$", RegexOptions.IgnoreCase);
            IEnumerable<string> treffer = teil.Success
                ? Directory.Exists(LlamaModelle.ModellOrdner) ? Directory.GetFiles(LlamaModelle.ModellOrdner, $"{teil.Groups[1].Value}-*-of-{teil.Groups[2].Value}.gguf") : Array.Empty<string>()
                : new[] { Path.Combine(LlamaModelle.ModellOrdner, f) };
            dateien.AddRange(treffer.Where(File.Exists));
        }
        return dateien.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private void Anzeigen()
    {
        entfernen.Enabled = liste.SelectedItem is ConfigDatei.Modell;
        dateienWeg.Visible = false;
        info.ForeColor = Farben.Gedimmt;
        if (liste.SelectedItem is not ConfigDatei.Modell m) { info.Text = "Keine Modelle in config.yaml."; return; }
        if (m.Art == "Strata")
            info.Text = $"Strata-Preset „{m.StrataPreset}“ wird in Strata mit gelöscht (sonst trägt der Manager es beim nächsten Start wieder ein). " +
                        "Die heruntergeladenen Modelldateien von Strata bleiben in Data\\Strata erhalten.";
        else if (m.Art == "llama.cpp")
        {
            List<string> eigene = EigeneDateien(m);
            long groesse = eigene.Sum(f => new FileInfo(f).Length);
            info.Text = eigene.Count == 0 && m.Gguf.Count > 0
                ? "Die Modelldatei nutzt noch ein anderes Modell (oder sie fehlt) – sie bleibt liegen."
                : "Der Eintrag wird aus config.yaml entfernt (vorher Sicherung).";
            if (eigene.Count > 0)
            {
                dateienWeg.Text = $"Modelldatei(en) in den Papierkorb legen: {string.Join(", ", eigene.Select(Path.GetFileName))} ({groesse / 1e9:0.0} GB)";
                dateienWeg.Visible = true;
            }
        }
        else info.Text = "Der Eintrag wird aus config.yaml entfernt (vorher Sicherung).";
    }

    private async Task EntfernenAsync()
    {
        if (liste.SelectedItem is not ConfigDatei.Modell m) return;
        if (MessageBox.Show(this, $"„{m.Name ?? m.Id}“ ({m.Id}) wirklich entfernen?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return;
        entfernen.Enabled = false;
        try
        {
            if (m.Art == "Strata" && m.StrataPreset != null && Einrichtung.StrataDa())
            {
                info.Text = "lösche Strata-Preset …";
                if (!await Strata.PresetLoeschenAsync(m.StrataPreset))
                    throw new Exception($"Strata-Preset „{m.StrataPreset}“ ließ sich nicht löschen – bitte im Strata-Launcher löschen. Der Eintrag bleibt.");
            }
            List<string> dateien = m.Art == "llama.cpp" && dateienWeg.Visible && dateienWeg.Checked ? EigeneDateien(m) : new();
            ConfigDatei.Entfernen(m.Id);
            foreach (string f in dateien)
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(f, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                                                                   Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            Entfernt.Add(m.Id);
            Fuellen();   // zeigt das nächste Modell an – danach die Erfolgsmeldung
            info.ForeColor = Farben.Gruen;
            info.Text = $"„{m.Id}“ entfernt" + (dateien.Count > 0 ? $", {dateien.Count} Datei(en) im Papierkorb." : ".") +
                        " Weitere entfernen oder schließen – llama-swap startet danach neu.";
        }
        catch (Exception ex)
        {
            info.ForeColor = Farben.Rot;
            info.Text = ex.Message;
        }
        finally { entfernen.Enabled = liste.SelectedItem is ConfigDatei.Modell; }
    }
}
