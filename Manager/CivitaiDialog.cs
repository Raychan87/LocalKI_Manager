namespace LokalKI.Tray;

/// <summary>
/// LoRAs auf Civitai suchen (ohne Konto) und als Extra oder Figur anlegen. Gesucht wird nur in den Modell-Familien, für
/// die es eingerichtete Rezepte gibt; je Familie wird eine Version gewählt (die neueste vorausgewählt).
/// </summary>
internal sealed class CivitaiDialog : FensterBasis
{
    private readonly List<string> familien;
    private readonly string modelsOrdner;
    private readonly TextBox suche, name;
    private readonly ComboBox art, familie, sortierung, anlegenAls;
    private readonly CheckBox nsfw;
    private readonly ListBox ergebnisse;
    private readonly CheckedListBox versionen;
    private readonly Label titel, info, status, triggerText;
    private readonly TextBox beschreibung;
    private readonly PictureBox bild;
    private readonly LinkLabel seite;
    private readonly Button suchen, mehr, laden, schliessen;
    private readonly ProgressBar balken;
    private string? weiter;
    private CvModell? modell;
    private CancellationTokenSource? suchCts, ladeCts;
    private bool setztHaken;

    /// <summary>Pfad der angelegten extra.json/character.json (null = nichts angelegt).</summary>
    public string? Angelegt { get; private set; }

    public CivitaiDialog(Icon icon, List<string> familien, string modelsOrdner, string startArt, string? startSuche = null)
        : base("Local KI Manager – LoRA von Civitai", icon)
    {
        this.familien = familien;
        this.modelsOrdner = modelsOrdner;
        StartPosition = FormStartPosition.CenterParent;
        Rectangle arbeit = Screen.FromPoint(Cursor.Position).WorkingArea;
        Size = new Size(Math.Min(S(1240), arbeit.Width), Math.Min(S(840), arbeit.Height));
        MinimumSize = new Size(Math.Min(S(1000), arbeit.Width), Math.Min(S(640), arbeit.Height));
        Padding = new Padding(S(14));
        var tipps = new ToolTip();

        // ---------------- Suchzeile
        suche = Eingabe("Suchbegriff oder Civitai-Adresse (civitai.com/models/…)", S(360));
        art = Auswahl(S(170), Civitai.Kategorien.Select(k => k.Anzeige).ToArray());
        int startIndex = Array.FindIndex(Civitai.Kategorien, k => k.Art == startArt);
        art.SelectedIndex = Math.Max(0, startIndex);
        familie = Auswahl(S(170), new[] { "Alle meine Familien" }.Concat(familien).ToArray());
        tipps.SetToolTip(familie, "Nur LoRAs für Modell-Familien, zu denen du eingerichtete Rezepte hast: " + string.Join(", ", familien));
        sortierung = Auswahl(S(160), "Meiste Downloads", "Am besten bewertet", "Neueste");
        nsfw = new CheckBox { Text = "NSFW zeigen", AutoSize = true, ForeColor = Farben.Gedimmt, Margin = new Padding(S(10), S(4), 0, 0) };
        suchen = Knopf("Suchen", Farben.AkzentDunkel);
        var schluessel = Knopf("API-Key …", Farben.Flaeche);
        tipps.SetToolTip(schluessel, "Civitai-API-Key setzen (kostenlos) – für LoRAs, die nur angemeldet geladen werden dürfen");
        schluessel.Click += (_, _) => { using var z = new ZugaengeDialog(Icon!, ""); z.ShowDialog(this); };
        var zeile = Zeile(suche, art, familie, sortierung, suchen, nsfw, schluessel);
        zeile.Dock = DockStyle.Top;
        zeile.Margin = new Padding(0);

        // ---------------- links: Ergebnisse
        ergebnisse = new ListBox
        {
            Dock = DockStyle.Fill, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = S(50), BackColor = Farben.Flaeche, ForeColor = Farben.Text,
            BorderStyle = BorderStyle.None, IntegralHeight = false,
        };
        mehr = Knopf("Weitere laden", Farben.Flaeche);
        mehr.Dock = DockStyle.Bottom;
        mehr.AutoSize = false;
        mehr.Height = S(34);
        mehr.Enabled = false;
        var links = new Panel { Dock = DockStyle.Left, Width = S(440), Padding = new Padding(0, S(10), S(14), 0) };
        links.Controls.Add(ergebnisse);
        links.Controls.Add(mehr);

        // ---------------- rechts: Details
        titel = new Label { AutoSize = true, Font = new Font("Segoe UI Semibold", 13f), Margin = new Padding(0) };
        info = Gedimmt("");
        seite = new LinkLabel { AutoSize = true, LinkColor = Farben.Akzent, ActiveLinkColor = Farben.Text, Text = "", Margin = new Padding(0, S(4), 0, 0) };
        bild = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Farben.Flaeche };
        beschreibung = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None,
            BackColor = Farben.Flaeche, ForeColor = Farben.Gedimmt,
        };
        versionen = new CheckedListBox
        {
            Dock = DockStyle.Fill, BackColor = Farben.Flaeche, ForeColor = Farben.Text, BorderStyle = BorderStyle.None, CheckOnClick = true, IntegralHeight = false,
        };
        triggerText = Gedimmt("");
        var kopf = Spalte();
        kopf.Controls.AddRange(new Control[] { titel, info, seite });
        var mitte = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, S(8), 0, 0) };
        mitte.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
        mitte.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
        var rechtsSpalte = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Margin = new Padding(S(12), 0, 0, 0) };
        rechtsSpalte.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rechtsSpalte.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
        rechtsSpalte.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rechtsSpalte.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rechtsSpalte.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
        rechtsSpalte.Controls.Add(Abschnitt("Versionen (je Familie eine)"), 0, 0);
        rechtsSpalte.Controls.Add(versionen, 0, 1);
        rechtsSpalte.Controls.Add(triggerText, 0, 2);
        rechtsSpalte.Controls.Add(Abschnitt("Beschreibung"), 0, 3);
        rechtsSpalte.Controls.Add(beschreibung, 0, 4);
        mitte.Controls.Add(bild, 0, 0);
        mitte.Controls.Add(rechtsSpalte, 1, 0);

        anlegenAls = Auswahl(S(200));
        anlegenAls.Items.Add("Figur (Charakter)");
        foreach (var k in Civitai.Kategorien.Where(k => k.Art.Length > 0 && k.Art != "character")) anlegenAls.Items.Add("Extra: " + k.Anzeige);
        anlegenAls.Items.Add("Extra: Sonstiges");
        name = Eingabe("kurzer Name (Parameter im Chat)", S(220));
        laden = Knopf("Herunterladen && anlegen", Farben.AkzentDunkel);
        schliessen = Knopf("Schließen", Farben.Flaeche);
        laden.Enabled = false;
        balken = new ProgressBar { Dock = DockStyle.Top, Height = S(8), Maximum = 1000, Visible = false, Style = ProgressBarStyle.Continuous };
        status = new Label { AutoSize = true, ForeColor = Farben.Gedimmt, Margin = new Padding(0, S(6), 0, 0) };
        var unten = Spalte();
        unten.Controls.AddRange(new Control[]
        {
            Zeile(new Label { Text = "Anlegen als", AutoSize = true, ForeColor = Farben.Gedimmt, Margin = new Padding(0, S(5), S(8), 0) }, anlegenAls,
                  new Label { Text = "Name", AutoSize = true, ForeColor = Farben.Gedimmt, Margin = new Padding(S(12), S(5), S(8), 0) }, name),
            Zeile(laden, schliessen),
            status,
        });
        triggerText.MaximumSize = new Size(S(560), 0);
        status.MaximumSize = new Size(S(700), 0);
        var detail = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(0, S(10), 0, 0) };
        detail.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        detail.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        detail.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        detail.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        detail.Controls.Add(kopf, 0, 0);
        detail.Controls.Add(mitte, 0, 1);
        detail.Controls.Add(balken, 0, 2);
        detail.Controls.Add(unten, 0, 3);

        Controls.Add(detail);
        Controls.Add(links);
        Controls.Add(zeile);

        // ---------------- Ereignisse
        suchen.Click += async (_, _) => await SuchenAsync(false);
        suche.KeyDown += async (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await SuchenAsync(false); } };
        mehr.Click += async (_, _) => await SuchenAsync(true);
        foreach (ComboBox c in new[] { art, familie, sortierung }) c.SelectedIndexChanged += async (_, _) => { if (IsHandleCreated) await SuchenAsync(false); };
        nsfw.CheckedChanged += async (_, _) => await SuchenAsync(false);
        ergebnisse.DrawItem += ErgebnisZeichnen;
        ergebnisse.SelectedIndexChanged += async (_, _) => { if (ergebnisse.SelectedItem is CvModell m) await ZeigenAsync(m.Id, null); };
        versionen.ItemCheck += VersionGehakt;
        versionen.SelectedIndexChanged += (_, _) => TriggerZeigen();
        seite.LinkClicked += (_, _) => { if (seite.Tag is string u) Oeffnen(u); };
        laden.Click += async (_, _) => await LadenAsync();
        schliessen.Click += (_, _) => Close();
        Shown += async (_, _) =>
        {
            if (startSuche != null) suche.Text = startSuche;
            await SuchenAsync(false);
        };
    }

    // ------------------------------------------------------------------ Suche

    private async Task SuchenAsync(bool weitere)
    {
        string t = suche.Text.Trim();
        if (!weitere && Civitai.AusAdresse(t) is { } adr)
        {
            await ZeigenAsync(adr.Modell, adr.Version);
            return;
        }
        suchCts?.Cancel();
        suchCts = new CancellationTokenSource();
        CancellationToken ct = suchCts.Token;
        if (!weitere) { ergebnisse.Items.Clear(); weiter = null; }
        Melden("suche auf Civitai …", Farben.Gelb);
        try
        {
            var fam = familie.SelectedIndex <= 0 ? familien : new List<string> { (string)familie.SelectedItem! };
            string sort = sortierung.SelectedIndex switch { 1 => "Highest Rated", 2 => "Newest", _ => "Most Downloaded" };
            var (liste, naechste) = await Civitai.SuchenAsync(t, Civitai.Kategorien[art.SelectedIndex].Tag, fam, sort, nsfw.Checked, weitere ? weiter : null, ct);
            if (ct.IsCancellationRequested) return;
            weiter = naechste;
            foreach (CvModell m in liste.Where(m => m.Versionen.Any(v => v.Familie != null && familien.Contains(v.Familie))))
                ergebnisse.Items.Add(m);
            mehr.Enabled = weiter != null;
            Melden(ergebnisse.Items.Count == 0 ? "Nichts gefunden." : $"{ergebnisse.Items.Count} LoRAs – eins auswählen.", Farben.Gedimmt);
            if (!weitere && ergebnisse.Items.Count > 0) ergebnisse.SelectedIndex = 0;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Melden("Suche fehlgeschlagen: " + ex.Message, Farben.Rot); }
    }

    private void ErgebnisZeichnen(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || ergebnisse.Items[e.Index] is not CvModell m) return;
        Graphics g = e.Graphics;
        Rectangle r = e.Bounds;
        using (var hg = new SolidBrush((e.State & DrawItemState.Selected) != 0 ? Farben.AkzentDunkel : Farben.Flaeche)) g.FillRectangle(hg, r);
        using var fett = new Font(Font, FontStyle.Bold);
        using var klein = new Font(Font.FontFamily, Font.Size * 0.88f);
        var tf = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        TextRenderer.DrawText(g, m.Name, fett, new Rectangle(r.X + S(10), r.Y + S(6), r.Width - S(20), S(22)), Farben.Text, tf);
        var fams = m.Versionen.Select(v => v.Familie).OfType<string>().Where(familien.Contains).Distinct();
        string z2 = $"{string.Join(", ", fams)}  ·  ↓ {HuggingFace.Zahl(m.Downloads)}  ·  👍 {HuggingFace.Zahl(m.Daumen)}" + (m.Nsfw ? "  ·  NSFW" : "");
        TextRenderer.DrawText(g, z2, klein, new Rectangle(r.X + S(10), r.Y + S(27), r.Width - S(20), S(20)), Farben.Gedimmt, tf);
    }

    // ------------------------------------------------------------------ Details

    private async Task ZeigenAsync(long id, long? version)
    {
        suchCts?.Cancel();
        suchCts = new CancellationTokenSource();
        CancellationToken ct = suchCts.Token;
        Melden("lese Modell …", Farben.Gelb);
        try
        {
            CvModell m = await Civitai.ModellAsync(id, ct);
            if (ct.IsCancellationRequested) return;
            modell = m;
            titel.Text = m.Name;
            info.Text = $"{m.Typ}  ·  von {m.Ersteller}  ·  ↓ {HuggingFace.Zahl(m.Downloads)}  ·  👍 {HuggingFace.Zahl(m.Daumen)}" + (m.Tags.Count > 0 ? "  ·  " + string.Join(", ", m.Tags.Take(8)) : "");
            seite.Text = "Auf Civitai öffnen: " + m.Seite;
            seite.Tag = version is long v0 ? $"{m.Seite}?modelVersionId={v0}" : m.Seite;
            beschreibung.Text = m.Beschreibung.Replace("\n", "\r\n");

            setztHaken = true;
            versionen.Items.Clear();
            var gewaehlt = new HashSet<string>();
            foreach (CvVersion v in m.Versionen)
            {
                bool passt = v.Familie != null && familien.Contains(v.Familie) && v.Datei != null;
                int i = versionen.Items.Add(new VersionEintrag(v, passt));
                // Vorauswahl: die gewünschte Version, sonst die neueste je Familie
                bool haken = passt && (version is long vid ? v.Id == vid : gewaehlt.Add(v.Familie!));
                if (version is long && haken) gewaehlt.Add(v.Familie!);
                versionen.SetItemChecked(i, haken);
            }
            if (version is long && gewaehlt.Count == 0)   // gewünschte Version passt nicht zu den eigenen Familien
                Melden("Diese Version gehört zu keiner deiner Modell-Familien.", Farben.Rot);
            setztHaken = false;
            if (versionen.Items.Count > 0) versionen.SelectedIndex = Enumerable.Range(0, versionen.Items.Count).FirstOrDefault(versionen.GetItemChecked);

            string vorschlagArt = Civitai.ArtAusTags(m.Tags);
            anlegenAls.SelectedIndex = vorschlagArt == "character" ? 0
                : Math.Max(0, anlegenAls.Items.IndexOf("Extra: " + (Civitai.Kategorien.FirstOrDefault(k => k.Art == vorschlagArt).Anzeige ?? "Sonstiges")));
            name.Text = Civitai.Kurzname(m.Name);
            KnopfPruefen();
            if (version is null || gewaehlt.Count > 0) Melden("Versionen für deine Familien sind vorausgewählt. Name = so heißt das Extra im Chat.", Farben.Gedimmt);
            await BildAsync(ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Melden(ex.Message, Farben.Rot); }
    }

    private async Task BildAsync(CancellationToken ct)
    {
        bild.Image?.Dispose();
        bild.Image = null;
        var v = versionen.SelectedItem as VersionEintrag ?? versionen.Items.OfType<VersionEintrag>().FirstOrDefault();
        string? url = v?.V.Bilder.Where(b => nsfw.Checked || b.NsfwStufe <= 1).Select(b => b.Url).FirstOrDefault();
        if (url == null) return;
        Image? b = await Civitai.VorschauAsync(url, ct);
        if (!ct.IsCancellationRequested && !IsDisposed) bild.Image = b; else b?.Dispose();
    }

    private sealed class VersionEintrag
    {
        public CvVersion V { get; }
        public bool Passt { get; }
        public VersionEintrag(CvVersion v, bool passt) { V = v; Passt = passt; }
        public override string ToString() =>
            $"{V.Familie ?? V.BaseModel}  –  {V.Name}" + (V.Datei is CvDatei d ? $"  ({d.Groesse / 1048576.0:0} MB)" : "") +
            (Passt ? "" : "   – passt zu keinem deiner Rezepte") + (V.Datum is DateTime t ? $"  ·  {t:dd.MM.yyyy}" : "");
    }

    /// <summary>Je Familie nur eine Version; nicht passende Versionen lassen sich nicht anhaken.</summary>
    private void VersionGehakt(object? sender, ItemCheckEventArgs e)
    {
        if (setztHaken || versionen.Items[e.Index] is not VersionEintrag v) return;
        if (e.NewValue == CheckState.Checked && !v.Passt) { e.NewValue = CheckState.Unchecked; return; }
        if (e.NewValue == CheckState.Checked)
        {
            setztHaken = true;
            for (int i = 0; i < versionen.Items.Count; i++)
                if (i != e.Index && versionen.Items[i] is VersionEintrag o && o.V.Familie == v.V.Familie) versionen.SetItemChecked(i, false);
            setztHaken = false;
        }
        BeginInvoke(KnopfPruefen);
    }

    private void TriggerZeigen()
    {
        if (versionen.SelectedItem is VersionEintrag v)
        {
            triggerText.Text = v.V.Trigger.Count > 0 ? "Auslöser: " + string.Join(", ", v.V.Trigger) : "Keine Auslösewörter angegeben (wirkt meist auch so).";
            if (suchCts != null) _ = BildAsync(suchCts.Token);
        }
    }

    private void KnopfPruefen() => laden.Enabled = modell != null && ladeCts == null && versionen.CheckedItems.Count > 0;

    // ------------------------------------------------------------------ Laden

    private async Task LadenAsync()
    {
        if (modell == null) return;
        var gewaehlt = versionen.CheckedItems.OfType<VersionEintrag>().Select(v => v.V).ToList();
        string n = Civitai.Kurzname(name.Text);
        if (gewaehlt.Count == 0 || n.Length == 0) return;
        string? artName = anlegenAls.SelectedIndex == 0 ? "character"
            : Civitai.Kategorien.FirstOrDefault(k => "Extra: " + k.Anzeige == (string?)anlegenAls.SelectedItem).Art is { Length: > 0 } a ? a : "other";
        ladeCts = new CancellationTokenSource();
        laden.Enabled = false;
        schliessen.Text = "Abbrechen";
        balken.Visible = true;
        var uhr = System.Diagnostics.Stopwatch.StartNew();
        var fortschritt = new Progress<(string Text, long Gelesen, long Gesamt)>(x =>
        {
            if (x.Gesamt > 0) balken.Value = (int)Math.Clamp(1000 * x.Gelesen / x.Gesamt, 0, 1000);
            Melden($"{x.Text}: {x.Gelesen / 1e6:0} / {x.Gesamt / 1e6:0} MB", Farben.Gelb);
        });
        schliessen.Click -= Abbrechen;
        schliessen.Click += Abbrechen;
        try
        {
            Angelegt = await BildVerwaltung.AusCivitaiAnlegenAsync(modell, gewaehlt, artName, n, modelsOrdner, fortschritt, ladeCts.Token);
            Melden($"„{n}“ angelegt ({string.Join(", ", gewaehlt.Select(v => v.Familie))}). Weitere suchen oder schließen.", Farben.Gruen);
        }
        catch (OperationCanceledException) { Melden("Abgebrochen.", Farben.Rot); }
        catch (Exception ex)
        {
            Melden(ex.Message + (ex.Message.Contains("Anmeldung") ? "  →  Oben „API-Key …“: kostenlosen Civitai-Key eintragen, dann noch einmal laden." : ""), Farben.Rot);
        }
        finally
        {
            schliessen.Click -= Abbrechen;
            ladeCts.Dispose();
            ladeCts = null;
            balken.Visible = false;
            schliessen.Text = "Schließen";
            KnopfPruefen();
        }
    }

    private void Abbrechen(object? sender, EventArgs e) => ladeCts?.Cancel();

    private void Melden(string text, Color farbe)
    {
        status.Text = text;
        status.ForeColor = farbe;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (ladeCts != null) { ladeCts.Cancel(); e.Cancel = true; return; }
        suchCts?.Cancel();
        base.OnFormClosing(e);
    }
}
