namespace LokalKI.Tray;

/// <summary>
/// "Bildmodelle laden": Rezepte, denen Modelldateien fehlen, mit Download-Größe; angehakte Rezepte → fehlende Dateien
/// (gemeinsam genutzte nur einmal) laden, mit Fortschritt und SHA256-Prüfung.
/// </summary>
internal sealed class BildModelleDialog : Form
{
    private readonly CheckedListBox liste;
    private readonly CheckBox alle;
    private readonly Label summe, status;
    private readonly Button laden, abbrechen;
    private string modelsOrdner = "";
    private List<BildRezept> rezepte = new();
    private Dictionary<string, BildDatei> dateien = new();
    private CancellationTokenSource? laeuft;
    private bool fuelltGerade;

    /// <summary>Anzahl geladener Dateien (Bild-MCP danach neu starten).</summary>
    public int Geladen { get; private set; }

    public BildModelleDialog(Icon icon)
    {
        Text = "Local KI Manager – Bildmodelle laden";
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
        spalte.Controls.Add(new Label { Text = "Rezepte, denen Modelle fehlen", AutoSize = true, Font = new Font("Segoe UI Semibold", 11f) });
        alle = new CheckBox { Text = "alle auswählen", AutoSize = true, ForeColor = Farben.Gedimmt, Margin = new Padding(3, 6, 3, 0) };
        liste = new CheckedListBox
        {
            Width = 640, Height = 300, CheckOnClick = true, BackColor = Farben.Flaeche, ForeColor = Farben.Text,
            BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(3, 4, 3, 3),
        };
        summe = new Label { AutoSize = true, MaximumSize = new Size(640, 0), Margin = new Padding(3, 8, 3, 0) };
        status = new Label { AutoSize = true, MaximumSize = new Size(640, 0), ForeColor = Farben.Gedimmt, Margin = new Padding(3, 8, 3, 0) };
        var lizenz = new Label
        {
            Text = "Die Modelle stehen unter den Lizenzen ihrer Anbieter (Seite und Lizenz je Datei in ComfyUI-MCP\\modelle.json).",
            AutoSize = true, MaximumSize = new Size(640, 0), ForeColor = Farben.Gedimmt, Margin = new Padding(3, 8, 3, 0),
        };
        laden = Knopf("Laden", Farben.AkzentDunkel);
        abbrechen = Knopf("Schließen", Farben.Flaeche);
        var knoepfe = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Margin = new Padding(0, 12, 0, 0) };
        knoepfe.Controls.AddRange(new Control[] { laden, abbrechen });
        spalte.Controls.AddRange(new Control[] { alle, liste, summe, status, lizenz, knoepfe });

        alle.CheckedChanged += (_, _) => { if (fuelltGerade) return; for (int i = 0; i < liste.Items.Count; i++) liste.SetItemChecked(i, alle.Checked); };
        liste.ItemCheck += (_, _) => BeginInvoke(Summe);
        laden.Click += async (_, _) => await LadenAsync();
        abbrechen.Click += (_, _) => { if (laeuft != null) laeuft.Cancel(); else Close(); };
        Shown += async (_, _) => await FuellenAsync();
        laden.Enabled = false;
        status.Text = "frage den Bild-MCP, welche Modelle fehlen …";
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

    private sealed record Eintrag(BildRezept Rezept, long Fehlt)
    {
        public override string ToString() =>
            $"[{Rezept.Bereich}] {Rezept.Name} – {Rezept.Titel}   (fehlt {Fehlt / 1e9:0.0} GB: {string.Join(", ", Rezept.Fehlt)})";
    }

    private async Task FuellenAsync()
    {
        try
        {
            (modelsOrdner, rezepte, dateien) = await BildModelle.LesenAsync();
        }
        catch (Exception ex) { status.ForeColor = Farben.Rot; status.Text = ex.Message; return; }
        fuelltGerade = true;
        liste.Items.Clear();
        foreach (BildRezept r in rezepte.Where(r => r.Fehlt.Count > 0))
            liste.Items.Add(new Eintrag(r, r.Fehlt.Sum(f => dateien.TryGetValue(f, out BildDatei? d) ? d.Groesse : 0)));
        alle.Checked = false;
        fuelltGerade = false;
        int bereit = rezepte.Count(r => r.Fehlt.Count == 0);
        status.ForeColor = Farben.Gedimmt;
        status.Text = liste.Items.Count == 0
            ? $"Alle {rezepte.Count} Rezepte haben ihre Modelle."
            : $"{bereit} von {rezepte.Count} Rezepten sind bereit. Gemeinsam genutzte Dateien werden nur einmal geladen.";
        Summe();
    }

    /// <summary>Fehlende Dateien der angehakten Rezepte (jede nur einmal).</summary>
    private List<BildDatei> Auswahl() =>
        liste.CheckedItems.OfType<Eintrag>().SelectMany(e => e.Rezept.Fehlt).Distinct(StringComparer.OrdinalIgnoreCase)
             .Select(f => dateien.TryGetValue(f, out BildDatei? d) ? d : new BildDatei(f, "", null, 0, null, null, null, false))
             .ToList();

    private void Summe()
    {
        List<BildDatei> a = Auswahl();
        long gb = a.Sum(d => d.Groesse);
        List<string> ohne = a.Where(d => d.Url == null).Select(d => d.Name).ToList();
        string frei = "";
        try { frei = $"  ·  frei auf dem Laufwerk: {new DriveInfo(Path.GetPathRoot(Pfade.ComfyUI)!).AvailableFreeSpace / 1e9:0} GB"; } catch { }
        summe.ForeColor = Farben.Text;
        summe.Text = a.Count == 0 ? "Nichts ausgewählt." : $"Ausgewählt: {a.Count} Datei(en), {gb / 1e9:0.0} GB{frei}"
                     + (ohne.Count > 0 ? $"\nOhne bekannte Quelle (von Hand holen): {string.Join(", ", ohne)}" : "");
        laden.Enabled = laeuft == null && a.Any(d => d.Url != null);
    }

    private async Task LadenAsync()
    {
        List<BildDatei> a = Auswahl().Where(d => d.Url != null).ToList();
        if (a.Count == 0) return;
        laeuft = new CancellationTokenSource();
        liste.Enabled = alle.Enabled = laden.Enabled = false;
        abbrechen.Text = "Abbrechen";
        var fehler = new List<string>();
        long fertigBytes = 0, gesamtBytes = a.Sum(d => d.Groesse);
        var uhr = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            for (int i = 0; i < a.Count; i++)
            {
                BildDatei d = a[i];
                long basis = fertigBytes;
                var fortschritt = new Progress<(long Gelesen, long Gesamt)>(p =>
                {
                    double mbs = (basis + p.Gelesen) / 1e6 / Math.Max(1, uhr.Elapsed.TotalSeconds);
                    status.ForeColor = Farben.Gelb;
                    status.Text = $"Datei {i + 1}/{a.Count}: {d.Name}  {p.Gelesen / 1e9:0.0}/{p.Gesamt / 1e9:0.0} GB" +
                                  $"  ·  gesamt {(basis + p.Gelesen) / 1e9:0.0}/{gesamtBytes / 1e9:0.0} GB, {mbs:0} MB/s";
                });
                try
                {
                    await BildModelle.LadenAsync(d, modelsOrdner, fortschritt, laeuft.Token);
                    Geladen++;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { fehler.Add(ex.Message); }
                fertigBytes += d.Groesse;
            }
            status.ForeColor = fehler.Count == 0 ? Farben.Gruen : Farben.Rot;
            status.Text = (fehler.Count == 0 ? $"Fertig: {Geladen} Datei(en) geladen und geprüft." : $"{Geladen} geladen, Fehler:\n" + string.Join("\n", fehler))
                          + " Der Bild-MCP wird nach dem Schließen neu gestartet.";
        }
        catch (OperationCanceledException)
        {
            status.ForeColor = Farben.Rot;
            status.Text = $"Abgebrochen ({Geladen} Datei(en) fertig). Halb geladene Dateien enden auf .part und können gelöscht werden.";
        }
        finally
        {
            laeuft.Dispose();
            laeuft = null;
            abbrechen.Text = "Schließen";
            liste.Enabled = alle.Enabled = true;
            if (Geladen > 0)
            {
                (string meldung, Color farbe) = (status.Text, status.ForeColor);
                await FuellenAsync();   // Liste neu: fertige Rezepte verschwinden
                (status.Text, status.ForeColor) = (meldung, farbe);
            }
            Summe();
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (laeuft != null && e.CloseReason == CloseReason.UserClosing) { laeuft.Cancel(); e.Cancel = true; }
        base.OnFormClosing(e);
    }
}
