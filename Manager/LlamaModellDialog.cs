namespace LokalKI.Tray;

/// <summary>
/// "llama.cpp-Modell hinzufügen": GGUF von Hugging Face laden (Repo eingeben → Variante wählen) oder eine
/// vorhandene Datei nehmen; dann Name, GPU/CPU und Kontext – der Eintrag landet in config.yaml.
/// </summary>
internal sealed class LlamaModellDialog : Form
{
    private readonly RadioButton vonHf, vorhanden;
    private readonly TextBox repo, name;
    private readonly Button suchen, durchsuchen, hinzufuegen, abbrechen;
    private readonly ComboBox varianten, dateien, ort, kontext;
    private readonly CheckBox bild;
    private readonly Label status;
    private readonly Panel hfFeld, dateiFeld;
    private List<GgufVariante> mmproj = new();
    private CancellationTokenSource? laeuft;
    private string? fremdeDatei;   // per "Durchsuchen" gewählte Datei außerhalb von Data\Models

    /// <summary>Neue Modell-ID nach erfolgreichem Eintragen.</summary>
    public string? NeueId { get; private set; }

    public LlamaModellDialog(Icon icon)
    {
        Text = "Local KI Manager – llama.cpp-Modell hinzufügen";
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

        vonHf = new RadioButton { Text = "Von Hugging Face herunterladen", Checked = true, AutoSize = true, Font = new Font("Segoe UI Semibold", 10f) };
        vorhanden = new RadioButton { Text = "Vorhandene GGUF-Datei", AutoSize = true, Font = new Font("Segoe UI Semibold", 10f), Margin = new Padding(3, 10, 3, 3) };

        // --- Hugging Face
        hfFeld = Feld();
        repo = Eingabe("z. B. unsloth/Qwen3-8B-GGUF oder https://huggingface.co/…", 380);
        suchen = Knopf("Dateien suchen", Farben.Flaeche);
        varianten = Auswahl(500);
        bild = new CheckBox { Text = "Bildverständnis (mmproj) mitladen", AutoSize = true, Visible = false, ForeColor = Farben.Text };
        hfFeld.Controls.AddRange(new Control[] { Zeile(repo, suchen), varianten, bild });

        // --- vorhandene Datei
        dateiFeld = Feld();
        dateien = Auswahl(380);
        durchsuchen = Knopf("Durchsuchen …", Farben.Flaeche);
        dateiFeld.Controls.Add(Zeile(dateien, durchsuchen));

        // --- Einstellungen
        name = Eingabe("Anzeigename", 380);
        ort = Auswahl(240);
        ort.Items.AddRange(new object[] { "Grafikkarte (GPU)", "Prozessor (CPU)" });
        ort.SelectedIndex = 0;
        kontext = Auswahl(120);
        kontext.Items.AddRange(new object[] { "8k", "16k", "32k", "64k", "128k" });
        kontext.SelectedItem = "32k";

        status = new Label { AutoSize = true, MaximumSize = new Size(520, 0), ForeColor = Farben.Gedimmt, Margin = new Padding(3, 12, 3, 3) };
        hinzufuegen = Knopf("Hinzufügen", Farben.AkzentDunkel);
        abbrechen = Knopf("Abbrechen", Farben.Flaeche);
        var knoepfe = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Margin = new Padding(0, 12, 0, 0) };
        knoepfe.Controls.AddRange(new Control[] { hinzufuegen, abbrechen });

        spalte.Controls.AddRange(new Control[]
        {
            vonHf, hfFeld, vorhanden, dateiFeld,
            Beschriftung("Name"), name,
            Beschriftung("Läuft auf"), Zeile(ort, new Label { Text = "Kontext", AutoSize = true, Margin = new Padding(16, 6, 4, 0), ForeColor = Farben.Gedimmt }, kontext),
            new Label { Text = "GPU: wechselt sich mit Strata/ComfyUI ab.  CPU: läuft daneben, braucht nur Arbeitsspeicher (langsamer).",
                        AutoSize = true, MaximumSize = new Size(520, 0), ForeColor = Farben.Gedimmt, Margin = new Padding(3, 2, 3, 0) },
            status, knoepfe,
        });

        DateienFuellen();
        vonHf.CheckedChanged += (_, _) => Umschalten();
        Umschalten();
        suchen.Click += async (_, _) => await SuchenAsync();
        repo.KeyDown += async (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await SuchenAsync(); } };
        varianten.SelectedIndexChanged += (_, _) => { if (varianten.SelectedItem is GgufVariante v) name.Text = NameAus(v.ErsteDatei); };
        dateien.SelectedIndexChanged += (_, _) => { if (dateien.SelectedItem is string f) name.Text = NameAus(f); };
        durchsuchen.Click += (_, _) => Durchsuchen();
        hinzufuegen.Click += async (_, _) => await HinzufuegenAsync();
        abbrechen.Click += (_, _) => { if (laeuft != null) laeuft.Cancel(); else Close(); };
    }

    // ------------------------------------------------------------------ Aufbau

    private static Panel Feld() => new FlowLayoutPanel
    {
        FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(22, 2, 3, 2),
    };

    private static FlowLayoutPanel Zeile(params Control[] c)
    {
        var z = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, Margin = new Padding(0) };
        z.Controls.AddRange(c);
        return z;
    }

    private static TextBox Eingabe(string hinweis, int breite) => new()
    {
        PlaceholderText = hinweis, Width = breite, BackColor = Farben.Flaeche, ForeColor = Farben.Text, BorderStyle = BorderStyle.FixedSingle,
    };

    private static ComboBox Auswahl(int breite) => new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList, Width = breite, BackColor = Farben.Flaeche, ForeColor = Farben.Text, FlatStyle = FlatStyle.Flat,
    };

    private static Label Beschriftung(string t) => new() { Text = t, AutoSize = true, ForeColor = Farben.Gedimmt, Margin = new Padding(3, 12, 3, 2) };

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

    private void Umschalten()
    {
        hfFeld.Enabled = vonHf.Checked;
        dateiFeld.Enabled = vorhanden.Checked;
        if (vorhanden.Checked && dateien.SelectedItem is string f) name.Text = NameAus(f);
        else if (vonHf.Checked && varianten.SelectedItem is GgufVariante v) name.Text = NameAus(v.ErsteDatei);
    }

    private void DateienFuellen()
    {
        dateien.Items.Clear();
        foreach (string f in LlamaModelle.Unbenutzt()) dateien.Items.Add(f);
        if (dateien.Items.Count > 0) dateien.SelectedIndex = 0;
        else status.Text = "In Data\\Models liegt keine noch ungenutzte GGUF-Datei – „Durchsuchen …“ oder von Hugging Face laden.";
    }

    private static string NameAus(string datei) => LlamaModelle.IdVorschlag(datei).Replace('-', ' ').Replace('_', ' ');

    // ------------------------------------------------------------------ Aktionen

    private async Task SuchenAsync()
    {
        string? r = LlamaModelle.RepoAus(repo.Text);
        if (r == null) { Melden("Bitte ein Repo im Format besitzer/name eingeben.", Farben.Rot); return; }
        suchen.Enabled = false;
        Melden("suche GGUF-Dateien in " + r + " …", Farben.Gelb);
        try
        {
            (List<GgufVariante> modelle, List<GgufVariante> proj) = await LlamaModelle.DateienAsync(r, CancellationToken.None);
            varianten.Items.Clear();
            foreach (GgufVariante v in modelle) varianten.Items.Add(v);
            mmproj = proj;
            bild.Visible = proj.Count > 0;
            bild.Checked = proj.Count > 0;
            if (modelle.Count == 0) { Melden("Keine GGUF-Dateien in " + r + " gefunden.", Farben.Rot); return; }
            // Vorauswahl: Q4_K_M, sonst die mittlere Größe
            int q4 = modelle.FindIndex(v => v.Anzeige.Contains("Q4_K_M", StringComparison.OrdinalIgnoreCase));
            varianten.SelectedIndex = q4 >= 0 ? q4 : modelle.Count / 2;
            Melden($"{modelle.Count} Varianten gefunden. Faustregel GPU: Datei deutlich kleiner als der Grafikspeicher (Kontext braucht zusätzlich Platz).", Farben.Gedimmt);
        }
        catch (Exception ex) { Melden(ex.Message, Farben.Rot); }
        finally { suchen.Enabled = true; }
    }

    private void Durchsuchen()
    {
        using var d = new OpenFileDialog
        {
            Title = "GGUF-Datei wählen", Filter = "GGUF-Modell (*.gguf)|*.gguf",
            InitialDirectory = Directory.Exists(Pfade.Downloads) ? Pfade.Downloads : Pfade.Root,
        };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        if (string.Equals(Path.GetDirectoryName(d.FileName), LlamaModelle.ModellOrdner, StringComparison.OrdinalIgnoreCase))
            fremdeDatei = null;
        else
            fremdeDatei = d.FileName;
        string f = Path.GetFileName(d.FileName);
        if (!dateien.Items.Contains(f)) dateien.Items.Add(f);
        dateien.SelectedItem = f;
        if (fremdeDatei != null) Melden("Die Datei wird beim Hinzufügen nach Data\\Models verschoben.", Farben.Gedimmt);
    }

    private async Task HinzufuegenAsync()
    {
        if (string.IsNullOrWhiteSpace(name.Text)) { Melden("Bitte einen Namen angeben.", Farben.Rot); return; }
        bool gpu = ort.SelectedIndex == 0;
        int ctx = int.Parse(((string)kontext.SelectedItem!).TrimEnd('k')) * 1024;
        string? gewaehlt = vonHf.Checked ? (varianten.SelectedItem as GgufVariante)?.ErsteDatei : dateien.SelectedItem as string;
        if (gewaehlt != null && LlamaModelle.Genutzt().Contains(gewaehlt)
            && MessageBox.Show(this, $"{gewaehlt} ist schon als Modell eingetragen.\n\nTrotzdem ein weiteres Modell mit dieser Datei anlegen " +
                                     "(z. B. als CPU-Variante oder mit anderem Kontext)?", Text,
                               MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        Sperren(true);
        laeuft = new CancellationTokenSource();
        try
        {
            string datei;
            string? proj = null, herkunft = null;
            if (vonHf.Checked)
            {
                if (varianten.SelectedItem is not GgufVariante v) { Melden("Erst „Dateien suchen“ und eine Variante wählen.", Farben.Rot); return; }
                string r = LlamaModelle.RepoAus(repo.Text)!;
                herkunft = r;
                var fortschritt = new Progress<string>(t => Melden(t, Farben.Gelb));
                await LlamaModelle.LadenAsync(r, v.Pfade, Path.GetFileName, fortschritt, laeuft.Token);
                datei = v.ErsteDatei;
                if (bild.Visible && bild.Checked && mmproj.Count > 0)
                {
                    // größte Genauigkeit unter den kleinen: F16 bevorzugt, sonst die erste; eindeutiger Name je Modell
                    GgufVariante p = mmproj.FirstOrDefault(m => m.Anzeige.Contains("F16", StringComparison.OrdinalIgnoreCase)) ?? mmproj[0];
                    proj = LlamaModelle.IdVorschlag(datei) + "-" + p.ErsteDatei;
                    string projName = proj;
                    await LlamaModelle.LadenAsync(r, p.Pfade, _ => projName, fortschritt, laeuft.Token);
                }
            }
            else
            {
                if (dateien.SelectedItem is not string f) { Melden("Bitte eine Datei wählen.", Farben.Rot); return; }
                datei = f;
                if (fremdeDatei != null && Path.GetFileName(fremdeDatei) == f)
                {
                    Melden("verschiebe nach Data\\Models … (über Laufwerke hinweg dauert das)", Farben.Gelb);
                    string ziel = Path.Combine(LlamaModelle.ModellOrdner, f);
                    Directory.CreateDirectory(LlamaModelle.ModellOrdner);
                    string quelle = fremdeDatei;
                    await Task.Run(() => File.Move(quelle, ziel, false), laeuft.Token);
                }
            }
            NeueId = LlamaModelle.Eintragen(LlamaModelle.IdVorschlag(datei), name.Text.Trim(), datei, proj, gpu, ctx, herkunft);
            // Erst "läuft" beenden: sonst hält OnFormClosing das Schließen für einen Abbruch und verhindert es
            laeuft.Dispose();
            laeuft = null;
            DialogResult = DialogResult.OK;   // schließt den Dialog
        }
        catch (OperationCanceledException) { Melden("Abgebrochen. Halb geladene Dateien (.part) liegen in Data\\Models und können gelöscht werden.", Farben.Rot); }
        catch (Exception ex) { Melden(ex.Message, Farben.Rot); }
        finally
        {
            laeuft?.Dispose();
            laeuft = null;
            if (!IsDisposed && DialogResult != DialogResult.OK) Sperren(false);
        }
    }

    private void Sperren(bool an)
    {
        foreach (Control c in new Control[] { vonHf, vorhanden, hfFeld, dateiFeld, name, ort, kontext, hinzufuegen })
            c.Enabled = !an;
        if (!an) Umschalten();
        abbrechen.Text = an ? "Download abbrechen" : "Abbrechen";
    }

    private void Melden(string text, Color farbe)
    {
        status.Text = text;
        status.ForeColor = farbe;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (laeuft != null && e.CloseReason == CloseReason.UserClosing) { laeuft.Cancel(); e.Cancel = true; }
        base.OnFormClosing(e);
    }
}
