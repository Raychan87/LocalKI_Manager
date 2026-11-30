using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Text.RegularExpressions;

namespace LokalKI.Tray;

/// <summary>
/// llama.cpp-Modelle verwalten – alles in einem Fenster: links die Modelle aus config.yaml (und noch nicht eingetragene
/// GGUF-Dateien), rechts Fähigkeiten, Einstellungen (GPU/CPU, Kontext, KV-Cache …) und der geschätzte bzw. gemessene
/// Grafikspeicher. „Von Hugging Face“ sucht Modelle, zeigt Infos und je Variante, ob sie in die Grafikkarte passt.
/// </summary>
internal sealed class LlamaManagerFenster : FensterBasis
{
    private const long Reserve = 800L << 20;   // für Windows/Desktop auf der Grafikkarte freihalten
    private static readonly int[] KontextStufen = { 4, 8, 16, 32, 48, 64, 96, 128, 192, 256, 384, 512, 1024 };

    private readonly SwapClient swap;
    private readonly Func<Task> swapNeuStarten;

    // ------------------------------------------------------------------ Listeneinträge
    private abstract class Punkt { }
    private sealed class Kopf : Punkt { public string Text = ""; }
    private sealed class ModellPunkt : Punkt
    {
        public ConfigDatei.Modell Modell = null!;
        public List<string>? Block;
        public LlamaEinstellungen? E;
        public string? Gruppe, Herkunft;
        public GgufInfo? Info, MmprojInfo;
        public long MmprojGroesse;
        public bool DateiFehlt, MmprojFehlt;
        public bool IstLlama => Modell.Art == "llama.cpp" && E != null;
        public string Name => Modell.Name ?? Modell.Id;
    }
    private sealed class DateiPunkt : Punkt { public string Datei = ""; public GgufInfo? Info; public long Groesse; }

    // ------------------------------------------------------------------ Steuerelemente
    private readonly ListBox liste;
    private readonly Label gpuText;
    private readonly Panel detail, hf, rechts;

    // Detail
    private readonly Label titel, unterzeile, warnung, hfZeile, laeuftText;
    private readonly FlowLayoutPanel faehigkeiten;
    private readonly LinkLabel herkunftLink;
    private readonly Panel einstellungsBereich, vramBereich;
    private readonly TextBox name, weitere, idFeld;
    private readonly ComboBox ort, kontext, cacheTyp, flash, mmproj;
    private readonly NumericUpDown schichten, cpuMoe, threads, ttl;
    private readonly Label schichtenHinweis, kontextHinweis, moeHinweis;
    private readonly Label moeBeschriftung;
    private readonly TableLayoutPanel mitte;
    private Dictionary<string, VramMessungen.Messung> messungen = new();
    private readonly VramBalken balken;
    private readonly Label vramText;
    private readonly Button speichern, verwerfen, messen, entfernen, einpassen, mmprojLaden;
    private readonly Label detailStatus;

    // Hugging Face
    private readonly TextBox hfSuche;
    private readonly ComboBox hfSortierung, hfOrt, hfKontext, hfMmproj;
    private readonly ListBox hfErgebnisse, hfVarianten;
    private readonly Label hfTitel, hfInfo, hfStatus;
    private readonly FlowLayoutPanel hfChips;
    private readonly LinkLabel hfLink;
    private readonly ProgressBar hfFortschritt;
    private readonly Button hfLaden, hfAbbrechen;

    // ------------------------------------------------------------------ Zustand
    private Punkt? aktuell;
    private LlamaEinstellungen? bearbeitet;
    private bool geaendert, fuellt, wechseltAuswahl;
    private int letzteAuswahl = -1;
    private GpuInfo? gpu;
    private HashSet<string> geladen = new();
    private readonly System.Windows.Forms.Timer uhr = new() { Interval = 3000 };
    private CancellationTokenSource? hfCts, download;
    private GgufInfo? hfKopf;
    private HfModell? hfModell;
    private List<GgufVariante> hfMmprojListe = new();
    private readonly Dictionary<string, HfModell> hfCache = new();

    /// <summary>Ob config.yaml geändert wurde (llama-swap ist dann schon neu gestartet).</summary>
    public bool Geaendert { get; private set; }

    private long Budget => gpu is { VramGesamtMb: > 0 } g ? ((long)g.VramGesamtMb << 20) - Reserve : 0;
    public LlamaManagerFenster(Icon icon, SwapClient swap, Func<Task> swapNeuStarten)
        : base("Local KI Manager – llama.cpp-Modelle", icon)
    {
        this.swap = swap;
        this.swapNeuStarten = swapNeuStarten;
        // Groß genug, dass nichts scrollen muss – aber nie größer als der Bildschirm
        Rectangle arbeit = Screen.FromPoint(Cursor.Position).WorkingArea;
        Size = new Size(Math.Min(S(1360), arbeit.Width), Math.Min(S(880), arbeit.Height));
        MinimumSize = new Size(Math.Min(S(1140), arbeit.Width), Math.Min(S(740), arbeit.Height));
        KeyPreview = true;
        var tipps = new ToolTip();

        // ---------------- oben: Titel + Grafikkarte
        var oben = new Panel { Dock = DockStyle.Top, Height = S(48), Padding = new Padding(S(16), S(10), S(16), 0) };
        gpuText = new Label { Dock = DockStyle.Right, AutoSize = true, ForeColor = Farben.Gedimmt, Padding = new Padding(0, S(4), 0, 0) };
        oben.Controls.Add(new Label { Text = "llama.cpp-Modelle", Dock = DockStyle.Left, AutoSize = true, Font = new Font("Segoe UI Semibold", 14f) });
        oben.Controls.Add(gpuText);

        // ---------------- links: Liste + zwei gleich breite Knöpfe nebeneinander
        var links = new Panel { Dock = DockStyle.Left, Width = S(360), Padding = new Padding(S(12), S(4), S(6), S(12)) };
        liste = new ListBox
        {
            Dock = DockStyle.Fill, DrawMode = DrawMode.OwnerDrawVariable, BackColor = Farben.Flaeche, ForeColor = Farben.Text,
            BorderStyle = BorderStyle.None, IntegralHeight = false,
        };
        var linksKnoepfe = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = S(46), ColumnCount = 2, RowCount = 1, Padding = new Padding(0, S(8), 0, 0) };
        linksKnoepfe.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        linksKnoepfe.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        Button neuHf = Knopf("+ Hugging Face …", Farben.AkzentDunkel);
        Button neuDatei = Knopf("+ GGUF-Datei …", Farben.Flaeche);
        foreach (Button b in new[] { neuHf, neuDatei }) { b.AutoSize = false; b.Dock = DockStyle.Fill; }
        neuHf.Margin = new Padding(0, 0, S(4), 0);
        neuDatei.Margin = new Padding(S(4), 0, 0, 0);
        tipps.SetToolTip(neuHf, "Modell auf Hugging Face suchen, ansehen und herunterladen");
        tipps.SetToolTip(neuDatei, "Eine GGUF-Datei von der Platte wählen (wird nach Data\\Models verschoben)");
        linksKnoepfe.Controls.Add(neuHf, 0, 0);
        linksKnoepfe.Controls.Add(neuDatei, 1, 0);
        links.Controls.Add(liste);
        links.Controls.Add(linksKnoepfe);

        rechts = new Panel { Dock = DockStyle.Fill, Padding = new Padding(S(10), S(4), S(14), S(12)) };

        // ================= Detail: Kopf / (Einstellungen | Speicherbedarf) / Knöpfe =================
        var detailTabelle = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        detailTabelle.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        detailTabelle.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        detailTabelle.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        detail = detailTabelle;

        titel = new Label { AutoSize = true, Font = new Font("Segoe UI Semibold", 15f), Margin = new Padding(0) };
        unterzeile = Gedimmt("");
        laeuftText = new Label { AutoSize = true, ForeColor = Farben.Gruen, Margin = new Padding(0, S(2), 0, 0) };
        faehigkeiten = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, S(8), 0, 0) };
        warnung = new Label { AutoSize = true, Margin = new Padding(0, S(4), 0, 0), Visible = false };
        herkunftLink = new LinkLabel { AutoSize = true, LinkColor = Farben.Akzent, ActiveLinkColor = Farben.Text, Margin = new Padding(0, S(4), 0, 0) };
        hfZeile = Gedimmt("");
        var kopf = Spalte();
        kopf.Controls.AddRange(new Control[] { titel, unterzeile, laeuftText, faehigkeiten, warnung, herkunftLink, hfZeile });

        // Einstellungen: Beschriftung | Feld (+ Hinweis direkt dahinter) – alle Felder beginnen an derselben Kante
        var tabelle = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Margin = new Padding(0, S(2), 0, 0) };
        for (int c = 0; c < 2; c++) tabelle.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        int reihe = 0;

        name = Eingabe("Anzeigename", S(320));
        ort = Auswahl(S(230), "Grafikkarte (GPU)", "Gemischt (GPU + CPU)", "Prozessor (CPU)");
        schichten = Zahl(0, 999);
        schichtenHinweis = Gedimmt("");
        cpuMoe = Zahl(0, 999);
        moeHinweis = Gedimmt("Schichten");
        tipps.SetToolTip(cpuMoe, "Experten-Gewichte der ersten N Schichten bleiben im Arbeitsspeicher – spart viel VRAM, etwas langsamer");
        kontext = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Width = S(100), BackColor = Farben.Flaeche, ForeColor = Farben.Text, FlatStyle = FlatStyle.Flat };
        kontextHinweis = Gedimmt("");
        cacheTyp = Auswahl(S(230), "f16 (genau, groß)", "q8_0 (halb so groß, empfohlen)", "q4_0 (klein, etwas ungenauer)");
        flash = Auswahl(S(100), "an", "aus", "auto");
        threads = Zahl(0, 256);
        mmproj = Auswahl(S(230));
        mmproj.DropDownWidth = S(560);
        mmprojLaden = Knopf("von HF laden", Farben.Flaeche);
        mmprojLaden.Visible = false;
        tipps.SetToolTip(mmprojLaden, "Die passende mmproj-Datei aus dem Hugging-Face-Repo des Modells laden");
        ttl = Zahl(0, 10000);
        weitere = Eingabe("z. B. --jinja --temp 0.7", S(320));

        Label Reihe(string text, Control feld, Control? hinweis = null)
        {
            var l = new Label { Text = text, AutoSize = true, ForeColor = Farben.Gedimmt, Anchor = AnchorStyles.Left, Margin = new Padding(0, S(3), S(14), S(3)) };
            Control zelle = feld;
            if (hinweis != null)
            {
                var z = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, Padding = Padding.Empty };
                feld.Margin = new Padding(0);
                hinweis.Margin = hinweis is Label ? new Padding(S(8), S(4), 0, 0) : new Padding(S(8), 0, 0, 0);
                z.Controls.AddRange(new[] { feld, hinweis });
                zelle = z;
            }
            zelle.Anchor = AnchorStyles.Left;
            zelle.Margin = new Padding(0, S(3), 0, S(3));
            tabelle.Controls.Add(l, 0, reihe);
            tabelle.Controls.Add(zelle, 1, reihe++);
            return l;
        }
        Reihe("Name", name);
        idFeld = Eingabe("", S(240));
        idFeld.ReadOnly = true;
        idFeld.ForeColor = Farben.Gedimmt;
        var idKopieren = FeldKnopf("Kopieren", idFeld);
        idKopieren.Click += (_, _) => { if (idFeld.Text.Length > 0 && !idFeld.Text.StartsWith('(')) Clipboard.SetText(idFeld.Text); };
        tipps.SetToolTip(idFeld, "Unter dieser ID sprechen VS Code, der Chat und andere Programme das Modell an (Feld „model“ der API). Der Name ist nur die Anzeige – Umbenennen ändert die ID nicht.");
        Reihe("ID (für die API)", idFeld, idKopieren);
        Reihe("Läuft auf", ort);
        Reihe("GPU-Schichten", schichten, schichtenHinweis);
        moeBeschriftung = Reihe("MoE-Experten im RAM", cpuMoe, moeHinweis);
        Reihe("Kontext (Token)", kontext, kontextHinweis);
        Reihe("KV-Cache", cacheTyp);
        Reihe("Flash Attention", flash);
        Reihe("CPU-Threads", threads, Gedimmt("0 = automatisch"));
        Reihe("Bildverständnis", mmproj, mmprojLaden);
        Reihe("Entladen nach", ttl, Gedimmt("Min. ohne Anfrage (0 = nie)"));
        Reihe("Weitere Parameter", weitere);
        einstellungsBereich = Spalte();
        einstellungsBereich.Margin = new Padding(0, 0, S(28), 0);
        einstellungsBereich.Controls.Add(Abschnitt("Einstellungen"));
        einstellungsBereich.Controls.Add(tabelle);

        // Speicherbedarf (rechte Spalte, Breite folgt dem Fenster)
        balken = new VramBalken { Width = S(400), Height = S(58), Margin = new Padding(0, S(6), 0, 0) };
        vramText = new Label { AutoSize = true, ForeColor = Farben.Text, Margin = new Padding(0, S(8), 0, 0) };
        einpassen = Knopf("Passend einstellen", Farben.Flaeche);
        einpassen.Margin = new Padding(0, S(10), 0, 0);
        vramBereich = Spalte();
        vramBereich.Controls.AddRange(new Control[] { Abschnitt("Speicherbedarf"), balken, vramText, einpassen });

        mitte = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        mitte.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        mitte.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        mitte.Controls.Add(einstellungsBereich, 0, 0);
        mitte.Controls.Add(vramBereich, 1, 0);

        // Knöpfe + Meldung
        speichern = Knopf("Speichern", Farben.AkzentDunkel);
        verwerfen = Knopf("Verwerfen", Farben.Flaeche);
        messen = Knopf("Laden && VRAM messen", Farben.Flaeche);
        entfernen = Knopf("Entfernen …", Farben.Rot);
        var detailKnoepfe = Zeile(speichern, verwerfen, messen, entfernen);
        detailKnoepfe.Margin = new Padding(0, S(10), 0, 0);
        detailStatus = new Label { AutoSize = true, ForeColor = Farben.Gedimmt, Margin = new Padding(0, S(8), 0, 0) };
        var unten = Spalte();
        unten.Controls.AddRange(new Control[] { detailKnoepfe, detailStatus });

        detailTabelle.Controls.Add(kopf, 0, 0);
        detailTabelle.Controls.Add(mitte, 0, 1);
        detailTabelle.Controls.Add(unten, 0, 2);

        // ================= Hugging Face: Listen wachsen mit dem Fenster =================
        var hfTabelle = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Visible = false };
        hf = hfTabelle;
        hfSuche = Eingabe("Suchbegriff (z. B. qwen3 vl) oder Repo/Adresse (unsloth/Qwen3-8B-GGUF)", S(470));
        hfSortierung = Auswahl(S(140), "Downloads", "Likes", "Neueste", "Im Trend");
        Button hfSuchen = Knopf("Suchen", Farben.AkzentDunkel);
        hfErgebnisse = new ListBox
        {
            Dock = DockStyle.Fill, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = S(44), BackColor = Farben.Flaeche,
            ForeColor = Farben.Text, BorderStyle = BorderStyle.None, IntegralHeight = false, Margin = new Padding(0, S(8), 0, 0),
        };
        hfTitel = new Label { AutoSize = true, Font = new Font("Segoe UI Semibold", 13f), Margin = new Padding(0, S(10), 0, 0) };
        hfChips = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, S(6), 0, 0) };
        hfInfo = Gedimmt("");
        hfLink = new LinkLabel { AutoSize = true, LinkColor = Farben.Akzent, ActiveLinkColor = Farben.Text, Visible = false, Margin = new Padding(0, S(4), 0, 0) };
        var hfRepo = Spalte();
        hfRepo.Controls.AddRange(new Control[] { hfTitel, hfChips, hfInfo, hfLink });
        hfVarianten = new ListBox
        {
            Dock = DockStyle.Fill, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = S(30), BackColor = Farben.Flaeche,
            ForeColor = Farben.Text, BorderStyle = BorderStyle.None, IntegralHeight = false, Margin = new Padding(0, S(6), 0, 0),
        };
        hfMmproj = Auswahl(S(300));
        hfMmproj.DropDownWidth = S(520);
        hfOrt = Auswahl(S(180), "Grafikkarte (GPU)", "Prozessor (CPU)");
        hfKontext = Auswahl(S(90));
        foreach (int k in KontextStufen.Where(k => k <= 256)) hfKontext.Items.Add(k + "k");
        hfKontext.SelectedItem = "32k";
        hfFortschritt = new ProgressBar { Dock = DockStyle.Fill, Height = S(10), Visible = false, Margin = new Padding(0, S(10), 0, 0), Style = ProgressBarStyle.Continuous };
        hfStatus = new Label { AutoSize = true, ForeColor = Farben.Gedimmt, Margin = new Padding(0, S(6), 0, 0) };
        hfLaden = Knopf("Herunterladen && eintragen", Farben.AkzentDunkel);
        hfAbbrechen = Knopf("Abbrechen", Farben.Flaeche);
        hfLaden.Enabled = false;
        var hfKnoepfe = Zeile(hfLaden, hfAbbrechen);
        hfKnoepfe.Margin = new Padding(0, S(8), 0, 0);
        Label Klein(string t, int links = 0) => new() { Text = t, AutoSize = true, ForeColor = Farben.Gedimmt, Anchor = AnchorStyles.Left, Margin = new Padding(links, S(6), S(8), 0) };
        var hfEinstellungen = Zeile(Klein("Bildverständnis"), hfMmproj, Klein("Läuft auf", S(12)), hfOrt, Klein("Kontext", S(12)), hfKontext);
        hfEinstellungen.Margin = new Padding(0, S(8), 0, 0);
        var variantenKopf = Zeile(Abschnitt("Variante (Quantisierung)"), Klein("kleiner = weniger Speicher, etwas ungenauer · Q4_K_M ist meist ein guter Kompromiss", S(10)));
        variantenKopf.Margin = new Padding(0, S(6), 0, 0);
        ((Control)variantenKopf.Controls[0]).Margin = new Padding(0, S(2), 0, 0);
        ((Control)variantenKopf.Controls[1]).Margin = new Padding(S(10), S(6), 0, 0);

        void HfReihe(Control c, SizeType art, float wert = 0)
        {
            hfTabelle.RowStyles.Add(art == SizeType.Percent ? new RowStyle(art, wert) : new RowStyle(SizeType.AutoSize));
            hfTabelle.Controls.Add(c, 0, hfTabelle.RowStyles.Count - 1);
        }
        hfTabelle.RowCount = 0;
        HfReihe(new Label { Text = "Von Hugging Face hinzufügen", AutoSize = true, Font = new Font("Segoe UI Semibold", 15f), Margin = new Padding(0) }, SizeType.AutoSize);
        HfReihe(Gedimmt("Nur Repos mit GGUF-Dateien. Ohne Download: Fähigkeiten, Größe und ob es in die Grafikkarte passt."), SizeType.AutoSize);
        HfReihe(Zeile(hfSuche, hfSortierung, hfSuchen), SizeType.AutoSize);
        HfReihe(hfErgebnisse, SizeType.Percent, 45);
        HfReihe(hfRepo, SizeType.AutoSize);
        HfReihe(variantenKopf, SizeType.AutoSize);
        HfReihe(hfVarianten, SizeType.Percent, 55);
        HfReihe(hfEinstellungen, SizeType.AutoSize);
        HfReihe(hfFortschritt, SizeType.AutoSize);
        HfReihe(hfStatus, SizeType.AutoSize);
        HfReihe(hfKnoepfe, SizeType.AutoSize);
        hfTabelle.RowCount = hfTabelle.RowStyles.Count;

        rechts.Controls.Add(detail);
        rechts.Controls.Add(hf);
        rechts.SizeChanged += (_, _) => BreitenAnpassen();
        Controls.Add(rechts);
        Controls.Add(links);
        Controls.Add(oben);

        // ---------------- Ereignisse
        liste.MeasureItem += ListeMessen;
        liste.DrawItem += ListeZeichnen;
        liste.SelectedIndexChanged += (_, _) => AuswahlGeaendert();
        neuHf.Click += (_, _) => HfZeigen();
        neuDatei.Click += async (_, _) => await DateiWaehlenAsync();

        foreach (Control c in new Control[] { name, weitere }) c.TextChanged += (_, _) => FormularGeaendert();
        foreach (ComboBox c in new[] { ort, cacheTyp, flash, mmproj }) c.SelectedIndexChanged += (_, _) => FormularGeaendert();
        kontext.TextChanged += (_, _) => FormularGeaendert();
        foreach (NumericUpDown n in new[] { schichten, cpuMoe, threads, ttl }) n.ValueChanged += (_, _) => FormularGeaendert();
        speichern.Click += async (_, _) => await SpeichernAsync();
        verwerfen.Click += (_, _) => { if (aktuell != null) Anzeigen(aktuell); };
        messen.Click += async (_, _) => await MessenAsync();
        entfernen.Click += async (_, _) => await EntfernenAsync();
        einpassen.Click += (_, _) => Einpassen();
        mmprojLaden.Click += async (_, _) => await MmprojNachladenAsync();
        herkunftLink.LinkClicked += (_, _) => { if (herkunftLink.Tag is string u) Oeffnen(u); };

        hfSuchen.Click += async (_, _) => await HfSuchenAsync();
        hfSuche.KeyDown += async (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await HfSuchenAsync(); } };
        hfErgebnisse.DrawItem += HfErgebnisZeichnen;
        hfErgebnisse.SelectedIndexChanged += async (_, _) => { if (hfErgebnisse.SelectedItem is HfModell m) await HfRepoZeigenAsync(m); };
        hfVarianten.DrawItem += HfVarianteZeichnen;
        hfVarianten.SelectedIndexChanged += (_, _) => HfKnopfPruefen();
        foreach (ComboBox c in new[] { hfOrt, hfKontext, hfMmproj }) c.SelectedIndexChanged += (_, _) => hfVarianten.Invalidate();
        hfLaden.Click += async (_, _) => await HfHerunterladenAsync();
        hfAbbrechen.Click += (_, _) => { if (download != null) download.Cancel(); else if (aktuell != null) Anzeigen(aktuell); };
        hfLink.LinkClicked += (_, _) => { if (hfLink.Tag is string u) Oeffnen(u); };

        uhr.Tick += async (_, _) => await LiveAsync();
        Shown += async (_, _) =>
        {
            Dwm.DunkleTitelleiste(Handle);
            BreitenAnpassen();
            await LiveAsync();
            await ListeLadenAsync();
            uhr.Start();
        };
    }

    // ================================================================== Aufbau-Helfer

    /// <summary>Breiten, die vom Fenster abhängen: Umbruch der Texte, Speicher-Balken.</summary>
    private void BreitenAnpassen()
    {
        int w = Math.Max(S(300), rechts.ClientSize.Width - rechts.Padding.Horizontal - S(4));
        foreach (Control c in new Control[] { faehigkeiten, warnung, hfZeile, detailStatus, hfChips, hfInfo, hfStatus })
            c.MaximumSize = new Size(w, 0);
        int v = Math.Max(S(260), w - einstellungsBereich.PreferredSize.Width - einstellungsBereich.Margin.Horizontal - S(6));
        if (balken.Width != v) balken.Width = v;
        vramText.MaximumSize = new Size(v, 0);
    }

    /// <summary>"…-IQ3_XXS-mtp.gguf" → "IQ3_XXS" (zuverlässiger als general.file_type, das manche Spezial-Quants falsch setzen).</summary>
    private static string? QuantAusName(string datei) =>
        Regex.Match(Path.GetFileNameWithoutExtension(datei), @"(?i)(?<![A-Za-z0-9])(UD-)?(I?Q\d_[A-Z0-9_]+?|I?Q\d_\d|BF16|F16|F32|MXFP4)(?=$|[-.]|_(?!K|S|M|L|X|NL|0|1))") is { Success: true } m
            ? m.Value.ToUpperInvariant() : null;

    private static int Ngl(LlamaEinstellungen e) => e.Ort switch { Ort.Gpu => 999, Ort.Gemischt => e.GpuSchichten, _ => 0 };

    // ================================================================== Live: Grafikkarte, geladene Modelle

    private async Task LiveAsync()
    {
        GpuInfo? g = await SystemInfo.GpuAsync();
        if (IsDisposed) return;
        bool neuGesamt = gpu?.VramGesamtMb != g?.VramGesamtMb;
        gpu = g;
        gpuText.Text = g == null
            ? (SystemInfo.NvidiaFehlt ? "keine NVIDIA-Grafikkarte gefunden" : "")
            : $"{g.Name}  ·  VRAM {g.VramBelegtMb / 1024.0:0.0} / {g.VramGesamtMb / 1024.0:0.0} GB belegt  ·  Last {g.Last} %";

        List<LaufendesModell>? lauf = await swap.LaufendAsync();
        var neu = (lauf ?? new()).Where(m => m.Bereit || m.Wechselt).Select(m => m.Id).ToHashSet();
        if (!neu.SetEquals(geladen) || neuGesamt)
        {
            geladen = neu;
            liste.Invalidate();
            hfVarianten.Invalidate();
            if (aktuell is ModellPunkt mp && detail.Visible) { LaeuftAnzeigen(mp); SchaetzungAnzeigen(); }
        }
    }

    private void LaeuftAnzeigen(ModellPunkt p) =>
        laeuftText.Text = geladen.Contains(p.Modell.Id) ? "● gerade geladen" : "";

    // ================================================================== Liste

    private async Task ListeLadenAsync(string? auswahlId = null, string? auswahlDatei = null)
    {
        if (auswahlId == null && auswahlDatei == null)
        {
            if (aktuell is ModellPunkt alt) auswahlId = alt.Modell.Id;
            else if (aktuell is DateiPunkt d) auswahlDatei = d.Datei;
        }
        List<Punkt> punkte;
        messungen = VramMessungen.Alle();
        try { punkte = await Task.Run(Sammeln); }
        catch (Exception ex) { detailStatus.Text = "config.yaml nicht lesbar: " + ex.Message; return; }

        wechseltAuswahl = true;
        liste.BeginUpdate();
        liste.Items.Clear();
        foreach (Punkt p in punkte) liste.Items.Add(p);
        liste.EndUpdate();
        int index = punkte.FindIndex(p => p is ModellPunkt m && m.Modell.Id == auswahlId || p is DateiPunkt d && d.Datei == auswahlDatei);
        if (index < 0) index = punkte.FindIndex(p => p is not Kopf);
        wechseltAuswahl = false;
        letzteAuswahl = -1;
        if (index >= 0) liste.SelectedIndex = index;   // löst Anzeigen aus
        else { aktuell = null; HfZeigen(); }
    }

    private static List<Punkt> Sammeln()
    {
        var gpuListe = new List<ModellPunkt>();
        var cpuListe = new List<ModellPunkt>();
        var andere = new List<ModellPunkt>();
        foreach (ConfigDatei.Modell m in ConfigDatei.Modelle().Where(m => m.Id != "comfyui_auto"))   // ComfyUI braucht der Bild-MCP
        {
            var p = new ModellPunkt { Modell = m, Gruppe = ConfigDatei.GruppeVon(m.Id) };
            if (m.Art == "llama.cpp" && ConfigDatei.Block(m.Id) is List<string> block)
            {
                p.Block = block;
                p.E = LlamaEinstellungen.AusBlock(block);
                p.Herkunft = LlamaEinstellungen.Herkunft(block);
                string f = p.E.ModellDatei;
                p.DateiFehlt = !File.Exists(f);
                if (!p.DateiFehlt) p.Info = Gguf.Lesen(f);
                if (p.E.MmprojDatei is string mm)
                {
                    p.MmprojFehlt = !File.Exists(mm);
                    if (!p.MmprojFehlt) { p.MmprojInfo = Gguf.Lesen(mm); p.MmprojGroesse = new FileInfo(mm).Length; }
                }
                (p.E.Ort == Ort.Cpu ? cpuListe : gpuListe).Add(p);
            }
            else andere.Add(p);
        }
        var dateien = LlamaModelle.Unbenutzt().Select(f =>
        {
            string pfad = Path.Combine(LlamaModelle.ModellOrdner, f);
            GgufInfo? info = Gguf.Lesen(pfad);
            return new DateiPunkt { Datei = f, Info = info, Groesse = info?.Gesamt ?? new FileInfo(pfad).Length };
        }).ToList();

        var punkte = new List<Punkt>();
        void Gruppe(string titel, IEnumerable<Punkt> eintraege)
        {
            var l = eintraege.ToList();
            if (l.Count == 0) return;
            punkte.Add(new Kopf { Text = titel });
            punkte.AddRange(l);
        }
        Gruppe("GRAFIKKARTE", gpuListe.OrderBy(p => p.Name));
        Gruppe("PROZESSOR (CPU)", cpuListe.OrderBy(p => p.Name));
        Gruppe("STRATA UND ANDERE", andere.OrderBy(p => p.Name));
        Gruppe("NICHT EINGETRAGEN (Data\\Models)", dateien);
        return punkte;
    }

    private void ListeMessen(object? sender, MeasureItemEventArgs e)
    {
        e.ItemHeight = e.Index >= 0 && e.Index < liste.Items.Count && liste.Items[e.Index] is Kopf ? S(34) : S(50);
    }

    private void ListeZeichnen(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= liste.Items.Count) return;
        Graphics g = e.Graphics;
        Rectangle r = e.Bounds;
        object item = liste.Items[e.Index];
        bool gewaehlt = (e.State & DrawItemState.Selected) != 0 && item is not Kopf;
        using (var hg = new SolidBrush(gewaehlt ? Farben.AkzentDunkel : Farben.Flaeche)) g.FillRectangle(hg, r);
        using var fett = new Font(Font, FontStyle.Bold);
        using var klein = new Font(Font.FontFamily, Font.Size * 0.88f);
        var tf = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;

        if (item is Kopf k)
        {
            TextRenderer.DrawText(g, k.Text, klein, new Rectangle(r.X + S(10), r.Y + S(12), r.Width - S(20), S(20)), Farben.Akzent, tf);
            return;
        }
        int x = r.X + S(14);
        string zeile1, zeile2, rechtsText = "";
        Color rechtsFarbe = Farben.Gedimmt;
        Color punkt = Color.Empty;
        if (item is ModellPunkt p)
        {
            zeile1 = p.Name;
            if (p.IstLlama)
            {
                var teile = new List<string> { p.E!.Kurz };
                if (p.Info != null) teile.Add(Gb(p.Info.Gesamt));
                if (p.E.MmprojPfad != null && !p.MmprojFehlt) teile.Add("Bild");
                if (p.DateiFehlt) teile.Add("Datei fehlt!");
                zeile2 = string.Join(" · ", teile);
                if (p.E.Ort == Ort.Cpu) rechtsText = "RAM";
                else if (messungen.GetValueOrDefault(p.Modell.Id) is { } mess && mess.Cmd == CmdSchluessel(p.E))
                { rechtsText = $"{mess.Gb:0.0} GB"; rechtsFarbe = Farben.Text; }
                else if (p.Info != null && p.E.Ort != Ort.Cpu)
                {
                    Schaetzung s = Schaetzen(p.Info, p.E, p.MmprojGroesse);
                    rechtsText = "≈ " + Gb(s.Gpu);
                    rechtsFarbe = Bewertung(s.Gpu).Farbe;
                }
                else if (p.Info != null) rechtsText = "RAM";
            }
            else zeile2 = p.Modell.Art + (p.Modell.StrataPreset != null ? $" · Preset {p.Modell.StrataPreset}" : "");
            if (geladen.Contains(p.Modell.Id)) punkt = Farben.Gruen;
            if (p.DateiFehlt || p.MmprojFehlt || (p.E != null && p.E.BilderMeta && p.E.MmprojPfad == null)) punkt = Farben.Rot;
        }
        else
        {
            var d = (DateiPunkt)item;
            zeile1 = LlamaModelle.IdVorschlag(d.Datei);
            zeile2 = $"{Gb(d.Groesse)}" + (d.Info?.ParameterText is string pt ? $" · {pt}" : "") + ((QuantAusName(d.Datei) ?? d.Info?.Quantisierung) is { Length: > 0 } q ? $" · {q}" : "") + " · noch nicht eingetragen";
        }
        if (punkt != Color.Empty)
        {
            using var b = new SolidBrush(punkt);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.FillEllipse(b, r.X + S(4), r.Y + S(11), S(6), S(6));
        }
        int rechtsBreite = rechtsText.Length > 0 ? TextRenderer.MeasureText(rechtsText, klein).Width + S(10) : 0;
        TextRenderer.DrawText(g, zeile1, fett, new Rectangle(x, r.Y + S(6), r.Width - x - rechtsBreite - S(6), S(22)), Farben.Text, tf);
        TextRenderer.DrawText(g, zeile2, klein, new Rectangle(x, r.Y + S(27), r.Width - x - S(10), S(20)), Farben.Gedimmt, tf);
        if (rechtsText.Length > 0)
            TextRenderer.DrawText(g, rechtsText, klein, new Rectangle(r.Right - rechtsBreite - S(6), r.Y + S(8), rechtsBreite, S(20)), rechtsFarbe, tf | TextFormatFlags.Right);
    }

    private void AuswahlGeaendert()
    {
        if (wechseltAuswahl) return;
        int i = liste.SelectedIndex;
        if (i < 0 || i >= liste.Items.Count) return;
        if (liste.Items[i] is Kopf)
        {
            wechseltAuswahl = true;
            liste.SelectedIndex = letzteAuswahl >= 0 && letzteAuswahl < liste.Items.Count ? letzteAuswahl : -1;
            wechseltAuswahl = false;
            return;
        }
        if (geaendert && detail.Visible && i != letzteAuswahl &&
            MessageBox.Show(this, "Die Änderungen sind noch nicht gespeichert. Verwerfen?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
        {
            wechseltAuswahl = true;
            liste.SelectedIndex = letzteAuswahl;
            wechseltAuswahl = false;
            return;
        }
        letzteAuswahl = i;
        Anzeigen((Punkt)liste.Items[i]);
    }

    // ================================================================== Detail anzeigen

    private void Anzeigen(Punkt p)
    {
        aktuell = p;
        hf.Visible = false;
        detail.Visible = true;
        fuellt = true;
        try
        {
            detailStatus.Text = "";
            detailStatus.ForeColor = Farben.Gedimmt;
            faehigkeiten.Controls.Clear();
            herkunftLink.Visible = false;
            hfZeile.Text = "";
            hfZeile.Visible = false;
            mmprojLaden.Visible = false;

            if (p is ModellPunkt m && !m.IstLlama)
            {
                bearbeitet = null;
                titel.Text = m.Name;
                unterzeile.Text = $"{m.Modell.Id}  ·  {m.Modell.Art}" + (m.Gruppe != null ? $"  ·  Gruppe {m.Gruppe}" : "");
                LaeuftAnzeigen(m);
                bool bild = ConfigDatei.Block(m.Modell.Id)?.Any(z => Regex.IsMatch(z, @"^      bilder:\s*true")) ?? false;
                faehigkeiten.Controls.Add(Chip("Text", Farben.Text));
                faehigkeiten.Controls.Add(bild ? Chip("Bild ✓", Farben.Gruen, "In config.yaml als bildfähig markiert (metadata.bilder)") : Chip("kein Bild", Farben.Gedimmt));
                Warnen(m.Modell.Art == "Strata"
                    ? "Strata-Modelle stellt Strata selbst ein (Strata-Launcher). Hier kann der Eintrag nur entfernt werden – das Preset wird in Strata mit gelöscht, die Modelldateien in Data\\Strata bleiben."
                    : "Dieses Modell ist kein llama.cpp-Modell – hier kann es nur entfernt werden.", Farben.Gedimmt);
                einstellungsBereich.Visible = vramBereich.Visible = false;
                speichern.Visible = verwerfen.Visible = messen.Visible = false;
                entfernen.Text = "Entfernen …";
                geaendert = false;
                return;
            }

            einstellungsBereich.Visible = vramBereich.Visible = true;
            speichern.Visible = verwerfen.Visible = true;
            GgufInfo? info;
            string? herkunft = null;
            if (p is ModellPunkt mp)
            {
                bearbeitet = mp.E!.Kopie();
                info = mp.Info;
                herkunft = mp.Herkunft;
                titel.Text = mp.Name;
                idFeld.Text = mp.Modell.Id;
                string datei = Path.GetFileName(mp.E.ModellDatei);
                unterzeile.Text = $"{mp.Modell.Id}  ·  {datei}" + (info != null ? $"  ·  {Gb(info.Gesamt)}" : "");
                LaeuftAnzeigen(mp);
                speichern.Text = "Speichern";
                messen.Visible = true;
                entfernen.Text = "Entfernen …";
            }
            else
            {
                var d = (DateiPunkt)p;
                info = d.Info;
                string? passend = LlamaModelle.MmprojDateien().FirstOrDefault(f => f.StartsWith(LlamaModelle.IdVorschlag(d.Datei), StringComparison.OrdinalIgnoreCase));
                bearbeitet = LlamaModelle.Vorgabe(d.Datei, passend, true, 32768);
                if (info?.KontextTrainiert is > 0 and < 32768) bearbeitet.Kontext = info.KontextTrainiert;
                if (info != null && Budget > 0) Einpassen(bearbeitet, info, MmprojGroesse(bearbeitet));
                titel.Text = bearbeitet.Name;
                idFeld.Text = "(wird beim Eintragen vergeben: " + ConfigDatei.FreieId(LlamaModelle.IdVorschlag(d.Datei), ConfigDatei.ModellIds(File.ReadAllLines(Pfade.SwapConfig))) + ")";
                unterzeile.Text = $"{d.Datei}  ·  {Gb(d.Groesse)}  ·  noch nicht in config.yaml";
                laeuftText.Text = "";
                speichern.Text = "Eintragen";
                messen.Visible = false;
                entfernen.Text = "Datei löschen …";
            }

            FaehigkeitenAnzeigen(info, bearbeitet, herkunft);
            FormularFuellen(bearbeitet, info);
            geaendert = p is DateiPunkt;
            speichern.Enabled = geaendert;
            verwerfen.Enabled = false;
            if (herkunft != null) _ = HfZeileLadenAsync(herkunft, p);
        }
        finally { fuellt = false; }
        SchaetzungAnzeigen();
        WarnungenPruefen();
        BreitenAnpassen();
        MarkierungAufheben(rechts);
    }

    private void FaehigkeitenAnzeigen(GgufInfo? info, LlamaEinstellungen e, string? herkunft)
    {
        faehigkeiten.Controls.Clear();
        faehigkeiten.Controls.Add(Chip("Text", Farben.Text));
        GgufInfo? mm = e.MmprojDatei is string f && File.Exists(f) ? Gguf.Lesen(f) : null;
        if (mm?.HatBild == true) faehigkeiten.Controls.Add(Chip("Bild ✓", Farben.Gruen, "mmproj-Datei mit Bild-Encoder ist eingestellt"));
        else faehigkeiten.Controls.Add(Chip("kein Bild", Farben.Gedimmt, "Ohne mmproj-Datei versteht llama.cpp keine Bilder"));
        if (mm?.HatAudio == true) faehigkeiten.Controls.Add(Chip("Audio ✓", Farben.Gruen));
        if (info != null)
        {
            if (info.KannWerkzeuge) faehigkeiten.Controls.Add(Chip("Werkzeuge", Farben.Blau, "Chat-Vorlage unterstützt Tool-Aufrufe (z. B. Bild-MCP, Websuche)"));
            if (info.KannDenken) faehigkeiten.Controls.Add(Chip("Denken", Farben.Blau, "Chat-Vorlage kennt einen Denk-/Reasoning-Modus"));
            if (info.IstMoe) faehigkeiten.Controls.Add(Chip($"MoE {info.ExpertenAktiv}/{info.Experten} Experten", Farben.Gelb, "Mixture of Experts: viele Gewichte, aber nur wenige je Token aktiv – Experten können in den RAM"));
            if (info.ParameterText is string pt) faehigkeiten.Controls.Add(Chip(pt + " Parameter", Farben.Text));
            string quant = QuantAusName(e.ModellDatei) ?? info.Quantisierung;
            if (quant.Length > 0) faehigkeiten.Controls.Add(Chip(quant, Farben.Text, "Quantisierung (aus dem Dateinamen, sonst aus dem GGUF-Kopf)"));
            faehigkeiten.Controls.Add(Chip(info.Architektur, Farben.Gedimmt, "Architektur"));
            if (info.Schichten > 0) faehigkeiten.Controls.Add(Chip($"{info.Schichten} Schichten", Farben.Gedimmt));
            if (info.KontextTrainiert > 0) faehigkeiten.Controls.Add(Chip($"max. {info.KontextTrainiert / 1024}k Kontext", Farben.Gedimmt, "trainierte Kontextlänge"));
        }
        if (herkunft != null)
        {
            herkunftLink.Text = "Hugging Face: " + herkunft;
            herkunftLink.Tag = "https://huggingface.co/" + herkunft;
            herkunftLink.Visible = true;
        }
    }

    private async Task HfZeileLadenAsync(string repo, Punkt fuer)
    {
        try
        {
            if (!hfCache.TryGetValue(repo, out HfModell? m))
            {
                m = await HuggingFace.InfoAsync(repo, CancellationToken.None);
                hfCache[repo] = m;
            }
            if (aktuell != fuer || IsDisposed) return;
            hfZeile.Text = $"{m.AufgabeText}" + (m.Lizenz != null ? $"  ·  Lizenz {m.Lizenz}" : "") + (m.Basis != null ? $"  ·  Basis {m.Basis}" : "") +
                           $"  ·  ↓ {HuggingFace.Zahl(m.Downloads)}  ·  ♥ {HuggingFace.Zahl(m.Likes)}";
            hfZeile.Visible = true;
            WarnungenPruefen();
        }
        catch { }
    }

    private void FormularFuellen(LlamaEinstellungen e, GgufInfo? info)
    {
        name.Text = e.Name;
        ort.SelectedIndex = (int)e.Ort;
        int n = info?.Schichten ?? 0;
        schichten.Maximum = n > 0 ? n : 999;
        schichten.Value = Math.Clamp(e.Ort == Ort.Gemischt ? e.GpuSchichten : n > 0 ? n : 99, 0, (int)schichten.Maximum);
        schichtenHinweis.Text = n > 0 ? $"von {n}" : "";
        cpuMoe.Maximum = n > 0 ? n : 999;
        cpuMoe.Value = Math.Clamp(e.CpuMoe, 0, (int)cpuMoe.Maximum);
        moeBeschriftung.Visible = cpuMoe.Parent!.Visible = info?.IstMoe == true || e.CpuMoe > 0;

        kontext.Items.Clear();
        int max = info?.KontextTrainiert > 0 ? info.KontextTrainiert : int.MaxValue;
        foreach (int k in KontextStufen.Where(k => k * 1024 <= max)) kontext.Items.Add(k + "k");
        kontext.Text = e.Kontext % 1024 == 0 ? e.Kontext / 1024 + "k" : e.Kontext.ToString();
        kontextHinweis.Text = info?.KontextTrainiert > 0 ? $"trainiert: {info.KontextTrainiert / 1024}k" : "";

        // Eigene Kombination (z. B. -ctk q8_0 -ctv q4_0) als vierter Eintrag – bleibt, solange er gewählt ist
        while (cacheTyp.Items.Count > 3) cacheTyp.Items.RemoveAt(3);
        int ci = Array.IndexOf(LlamaEinstellungen.CacheTypen, e.CacheK);
        if (e.CacheK != e.CacheV || ci < 0) { cacheTyp.Items.Add($"K {e.CacheK} / V {e.CacheV} (eigene)"); cacheTyp.SelectedIndex = 3; }
        else cacheTyp.SelectedIndex = ci;
        flash.SelectedIndex = e.FlashAttn switch { "on" => 0, "off" => 1, _ => 2 };
        threads.Value = Math.Clamp(e.Threads, 0, 256);
        ttl.Value = Math.Clamp(e.Ttl / 60, 0, 10000);
        weitere.Text = string.Join(" ", e.Weitere);

        mmproj.Items.Clear();
        mmproj.Items.Add("keins (nur Text)");
        foreach (string f in LlamaModelle.MmprojDateien()) mmproj.Items.Add(f);
        string? aktuellMm = e.MmprojPfad != null ? Path.GetFileName(e.MmprojDatei!) : null;
        if (aktuellMm != null && !mmproj.Items.Contains(aktuellMm)) mmproj.Items.Add(aktuellMm);
        mmproj.SelectedItem = aktuellMm ?? (object)"keins (nur Text)";
        SichtbarkeitAnpassen();
    }

    private void SichtbarkeitAnpassen()
    {
        bool gemischt = ort.SelectedIndex == 1, cpu = ort.SelectedIndex == 2;
        schichten.Enabled = gemischt;
        cpuMoe.Enabled = !cpu;
        flash.Enabled = true;
    }

    /// <summary>Formular → bearbeitet; dann Schätzung und Warnungen neu.</summary>
    private void FormularGeaendert()
    {
        if (fuellt || bearbeitet == null) return;
        LlamaEinstellungen e = bearbeitet;
        e.Name = name.Text.Trim();
        e.Ort = (Ort)Math.Max(0, ort.SelectedIndex);
        e.GpuSchichten = (int)schichten.Value;
        e.CpuMoe = (int)cpuMoe.Value;
        if (KontextLesen(kontext.Text) is int k) e.Kontext = k;
        if (cacheTyp.SelectedIndex is >= 0 and < 3) e.CacheK = e.CacheV = LlamaEinstellungen.CacheTypen[cacheTyp.SelectedIndex];
        e.FlashAttn = flash.SelectedIndex switch { 0 => "on", 1 => "off", _ => "auto" };
        e.Threads = (int)threads.Value;
        e.Ttl = (int)ttl.Value * 60;
        e.Weitere = LlamaEinstellungen.Woerter(weitere.Text);
        e.MmprojPfad = mmproj.SelectedIndex > 0 ? "${modelle}/" + mmproj.SelectedItem : null;
        GgufInfo? mmInfo = e.MmprojDatei is string mf && File.Exists(mf) ? Gguf.Lesen(mf) : null;
        e.BilderMeta = e.MmprojPfad != null && (mmInfo == null || mmInfo.HatBild);
        SichtbarkeitAnpassen();
        geaendert = true;
        speichern.Enabled = true;
        verwerfen.Enabled = aktuell is ModellPunkt;
        if (aktuell is ModellPunkt mp) FaehigkeitenAnzeigen(mp.Info, e, mp.Herkunft);
        else if (aktuell is DateiPunkt dp) FaehigkeitenAnzeigen(dp.Info, e, null);
        SchaetzungAnzeigen();
        WarnungenPruefen();
    }

    private static int? KontextLesen(string t)
    {
        Match m = Regex.Match(t.Trim().ToLowerInvariant(), @"^(\d+(?:[.,]\d+)?)\s*(k|m)?$");
        if (!m.Success) return null;
        double z = double.Parse(m.Groups[1].Value.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture);
        if (m.Groups[2].Value == "k") z *= 1024;
        if (m.Groups[2].Value == "m") z *= 1024 * 1024;
        int k = (int)z;
        return k is >= 512 and <= 16 << 20 ? k : null;
    }

    private GgufInfo? AktuelleInfo => aktuell switch { ModellPunkt m => m.Info, DateiPunkt d => d.Info, _ => null };

    private static long MmprojGroesse(LlamaEinstellungen e) =>
        e.MmprojDatei is string f && File.Exists(f) ? new FileInfo(f).Length : 0;

    private static Schaetzung Schaetzen(GgufInfo info, LlamaEinstellungen e, long mmproj) =>
        VramSchaetzung.Berechnen(info, e.Kontext, Ngl(e), e.CpuMoe, e.CacheK, e.CacheV, e.FlashAttn != "off", mmproj, e.Ort == Ort.Cpu);

    private static string CmdSchluessel(LlamaEinstellungen e) => string.Join(" ", e.CmdZeilen());

    private (string Text, Color Farbe) Bewertung(long gpuBytes)
    {
        long budget = Budget;
        if (budget <= 0) return ("", Farben.Gedimmt);
        if (gpuBytes <= budget * 0.92) return ("passt", Farben.Gruen);
        if (gpuBytes <= budget + Reserve) return ("knapp", Farben.Gelb);   // passt nur, wenn sonst kaum etwas die Grafikkarte nutzt
        return ("zu groß", Farben.Rot);
    }

    private void SchaetzungAnzeigen()
    {
        if (bearbeitet == null) return;
        GgufInfo? info = AktuelleInfo;
        LlamaEinstellungen e = bearbeitet;
        long gesamt = gpu is { VramGesamtMb: > 0 } g ? (long)g.VramGesamtMb << 20 : 0;
        VramMessungen.Messung? mess = aktuell is ModellPunkt mp ? messungen.GetValueOrDefault(mp.Modell.Id) : null;
        bool messPasst = mess != null && mess.Cmd == CmdSchluessel(e);
        if (info == null)
        {
            balken.Setzen(null, gesamt, messPasst ? (long)(mess!.Gb * 1073741824) : null);
            vramText.Text = "Der Kopf der GGUF-Datei ist nicht lesbar (Datei fehlt?) – keine Schätzung möglich.";
            einpassen.Visible = false;
            return;
        }
        long mm = MmprojGroesse(e);
        Schaetzung s = Schaetzen(info, e, mm);
        balken.Setzen(e.Ort == Ort.Cpu ? null : s, gesamt, messPasst ? (long)(mess!.Gb * 1073741824) : null);

        var t = new List<string>();
        if (e.Ort != Ort.Cpu)
        {
            (string bew, _) = Bewertung(s.Gpu);
            t.Add($"Grafikkarte ≈ {Gb(s.Gpu)}" + (bew.Length > 0 ? $" – {bew}" : ""));   // Aufteilung zeigt die Legende
        }
        else t.Add("Läuft nur auf dem Prozessor – belegt keinen Grafikspeicher.");
        (double ramBelegt, double ramGesamt) = SystemInfo.Ram();
        if (s.Ram > 64L << 20) t.Add($"Arbeitsspeicher ≈ {Gb(s.Ram)} (PC hat {ramGesamt:0} GB)");

        long budget = Budget;
        if (budget > 0 && e.Ort != Ort.Cpu)
        {
            int maxK = VramSchaetzung.MaxKontext(info, budget, Ngl(e), e.CpuMoe, e.CacheK, e.CacheV, e.FlashAttn != "off", mm);
            if (maxK == 0) t.Add("Passt mit diesen Einstellungen selbst mit kleinem Kontext nicht – „Passend einstellen“ verteilt das Modell auf GPU und CPU.");
            else t.Add($"Mit diesen Einstellungen passt Kontext bis ca. {maxK / 1024}k" + (info.KontextTrainiert > 0 && maxK >= info.KontextTrainiert ? " (= Maximum des Modells)." : "."));
        }
        if (mess != null)
            t.Add($"Gemessen: {mess.Gb:0.0} GB am {mess.Zeit:dd.MM. HH:mm} (geladen in {mess.Sekunden:0} s)" + (messPasst ? "" : " – mit anderen Einstellungen"));
        t.Add("Schätzung aus dem GGUF-Kopf (± 10 %), 0,8 GB bleiben für Windows frei.");
        vramText.Text = string.Join("\n", t);
        einpassen.Visible = budget > 0 && e.Ort != Ort.Cpu && s.Gpu > budget;
    }

    private void WarnungenPruefen()
    {
        if (bearbeitet == null) return;
        LlamaEinstellungen e = bearbeitet;
        var w = new List<string>();
        Color farbe = Farben.Gelb;
        mmprojLaden.Visible = false;
        if (aktuell is ModellPunkt { DateiFehlt: true }) { w.Add($"Die Modelldatei fehlt: {e.ModellDatei}"); farbe = Farben.Rot; }
        if (e.MmprojDatei is string mf && !File.Exists(mf)) { w.Add($"Die mmproj-Datei fehlt ({Path.GetFileName(mf)}) – Bilder gehen nicht, llama-server startet evtl. gar nicht."); farbe = Farben.Rot; }
        if (aktuell is ModellPunkt mp && mp.E != null && mp.E.BilderMeta && mp.E.MmprojPfad == null && !geaendert)
        {
            w.Add("In config.yaml als bildfähig markiert (metadata.bilder), aber ohne mmproj – der Chat schickt Bilder, die das Modell nicht lesen kann. Speichern behebt die Markierung.");
            farbe = Farben.Rot;
            speichern.Enabled = true;
        }
        if (aktuell is ModellPunkt mp3 && mp3.E != null && mp3.E.MmprojPfad != null && !mp3.E.BilderMeta && !geaendert)
        {
            w.Add("Hat eine mmproj-Datei, ist aber nicht als bildfähig markiert – der Chat bietet es für Bilder nicht an. Speichern setzt die Markierung.");
            speichern.Enabled = true;
        }
        string? repo = aktuell is ModellPunkt m2 ? m2.Herkunft : null;
        if (e.MmprojPfad == null && repo != null && hfCache.TryGetValue(repo, out HfModell? hm) && hm.Bild)
        {
            w.Add("Laut Hugging Face versteht das Modell Bilder – dafür fehlt nur die mmproj-Datei.");
            mmprojLaden.Visible = true;
        }
        if (e.MmprojPfad != null && e.MmprojDatei is string mf2 && File.Exists(mf2) && Gguf.Lesen(mf2) is { HatBild: false } mmi)
            w.Add(mmi.HatAudio ? "Die gewählte mmproj-Datei kann nur Audio, keine Bilder." : "Die gewählte mmproj-Datei ist kein Bild-Encoder.");
        if (e.MmprojPfad != null && e.MmprojDatei is string mf3 && AktuelleInfo is GgufInfo inf && Gguf.Lesen(mf3) is GgufInfo mmInf
            && mmInf.Name is { Length: >= 4 } && inf.Name != null && !NamenAehnlich(inf.Name, mmInf.Name))
            w.Add($"Die mmproj-Datei („{mmInf.Name}“) gehört evtl. zu einem anderen Modell als „{inf.Name}“ – dann versteht es Bilder falsch oder lädt nicht.");
        Warnen(w.Count > 0 ? string.Join("\n", w) : null, farbe);
    }

    private static bool NamenAehnlich(string a, string b)
    {
        static string Basis(string s) => Regex.Replace(s.ToLowerInvariant(), @"[^a-z0-9]", "");
        string x = Basis(a), y = Basis(b);
        int n = Math.Min(Math.Min(x.Length, y.Length), 6);
        return n == 0 || x[..n] == y[..n];
    }

    private void Warnen(string? text, Color farbe)
    {
        warnung.Visible = text != null;
        warnung.Text = text ?? "";
        warnung.ForeColor = farbe;
    }

    // ================================================================== Passend einstellen

    private void Einpassen()
    {
        if (bearbeitet == null || AktuelleInfo is not GgufInfo info) return;
        Einpassen(bearbeitet, info, MmprojGroesse(bearbeitet));
        fuellt = true;
        try { FormularFuellen(bearbeitet, info); } finally { fuellt = false; }
        FormularGeaendert();
        detailStatus.ForeColor = Farben.Gedimmt;
        detailStatus.Text = bearbeitet.Ort switch
        {
            Ort.Gpu when bearbeitet.CpuMoe > 0 => $"Experten der ersten {bearbeitet.CpuMoe} Schichten liegen jetzt im RAM, der Rest auf der GPU.",
            Ort.Gpu => "Passt ganz auf die Grafikkarte.",
            Ort.Gemischt => $"{bearbeitet.GpuSchichten} von {info.Schichten} Schichten auf der GPU, der Rest auf der CPU (langsamer).",
            _ => "Passt nicht auf die Grafikkarte – läuft jetzt auf der CPU. Kleinerer Kontext oder kleinere Variante hilft.",
        };
    }

    /// <summary>GPU, sonst MoE-Experten in den RAM, sonst Schichten aufteilen, sonst CPU – bei gleichem Kontext.</summary>
    private void Einpassen(LlamaEinstellungen e, GgufInfo g, long mm)
    {
        long budget = Budget;
        if (budget <= 0) return;
        bool fa = e.FlashAttn != "off";
        long Gpu(int ngl, int moe) => VramSchaetzung.Berechnen(g, e.Kontext, ngl, moe, e.CacheK, e.CacheV, fa, mm, false).Gpu;
        if (Gpu(999, 0) <= budget) { e.Ort = Ort.Gpu; e.CpuMoe = 0; return; }
        if (g.IstMoe)
            for (int moe = 1; moe <= g.Schichten; moe++)
                if (Gpu(999, moe) <= budget) { e.Ort = Ort.Gpu; e.CpuMoe = moe; return; }
        for (int ngl = g.Schichten; ngl >= 1; ngl--)
            if (Gpu(ngl, 0) <= budget) { e.Ort = Ort.Gemischt; e.GpuSchichten = ngl; e.CpuMoe = 0; return; }
        e.Ort = Ort.Cpu;
        e.CpuMoe = 0;
    }

    // ================================================================== Speichern, Messen, Entfernen

    private async Task SpeichernAsync()
    {
        if (bearbeitet == null || aktuell == null) return;
        LlamaEinstellungen e = bearbeitet;
        if (e.Name.Length == 0) { Status("Bitte einen Namen angeben.", Farben.Rot); return; }
        if (KontextLesen(kontext.Text) == null) { Status("Kontext bitte als Zahl angeben, z. B. 32k oder 32768.", Farben.Rot); return; }
        speichern.Enabled = false;
        try
        {
            string id;
            if (aktuell is ModellPunkt mp)
            {
                id = mp.Modell.Id;
                List<string> neu = e.BlockAnwenden(mp.Block!);
                // nur zwischen gpu und cpu verschieben – eigene Gruppen bleiben
                string? gruppe = mp.Gruppe is "gpu" or "cpu" or null ? (e.Ort == Ort.Cpu ? "cpu" : "gpu") : null;
                ConfigDatei.BlockErsetzen(id, neu, gruppe);
            }
            else
            {
                var d = (DateiPunkt)aktuell;
                if (LlamaModelle.Genutzt().Contains(d.Datei)
                    && MessageBox.Show(this, $"{d.Datei} ist schon als Modell eingetragen. Trotzdem ein weiteres Modell damit anlegen?", Text,
                                       MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                    return;
                id = LlamaModelle.Eintragen(LlamaModelle.IdVorschlag(d.Datei), e, d.Datei, null);
            }
            geaendert = false;
            Status("Gespeichert – llama-swap startet neu …", Farben.Gelb);
            await NeuStartenAsync();
            await ListeLadenAsync(auswahlId: id);
            Status("Gespeichert. llama-swap ist neu gestartet – „Laden & VRAM messen“ zeigt den echten Verbrauch.", Farben.Gruen);
        }
        catch (Exception ex) { Status(ex.Message, Farben.Rot); speichern.Enabled = true; }
    }

    private async Task NeuStartenAsync()
    {
        Geaendert = true;
        uhr.Stop();
        try { await swapNeuStarten(); }
        finally { if (!IsDisposed) uhr.Start(); }
    }

    private async Task MessenAsync()
    {
        if (aktuell is not ModellPunkt mp || mp.E == null) return;
        if (geaendert) { Status("Erst speichern – gemessen wird, was in config.yaml steht.", Farben.Gelb); return; }
        if (gpu == null) { Status("Keine NVIDIA-Grafikkarte/nvidia-smi gefunden – Messen geht nicht.", Farben.Rot); return; }
        messen.Enabled = speichern.Enabled = entfernen.Enabled = false;
        try
        {
            for (int i = 0; i < 30 && !await swap.LaeuftAsync(); i++)
            {
                Status("warte auf llama-swap …", Farben.Gelb);
                await Task.Delay(1000);
            }
            if (!await swap.LaeuftAsync()) { Status("llama-swap läuft nicht.", Farben.Rot); return; }
            Status("entlade alle Modelle (Grafikkarte frei machen) …", Farben.Gelb);
            await swap.EntladenAsync();
            await Task.Delay(2500);
            GpuInfo? vorher = await SystemInfo.GpuAsync();
            if (vorher == null) { Status("nvidia-smi antwortet nicht.", Farben.Rot); return; }
            Status($"lade „{mp.Name}“ … (Grundlast {vorher.VramBelegtMb / 1024.0:0.0} GB)", Farben.Gelb);
            var zeit = Stopwatch.StartNew();
            string? fehler = await swap.LadenAsync(mp.Modell.Id);
            if (fehler != null) { Status("Laden fehlgeschlagen: " + fehler + " – Details in Data\\Logs\\llama-swap.log", Farben.Rot); return; }
            for (int i = 0; i < 600; i++)
            {
                List<LaufendesModell>? l = await swap.LaufendAsync();
                if (l?.FirstOrDefault(m => m.Id == mp.Modell.Id) is { Bereit: true }) break;
                await Task.Delay(1000);
            }
            zeit.Stop();
            await Task.Delay(1500);
            GpuInfo? nachher = await SystemInfo.GpuAsync();
            if (nachher == null) { Status("nvidia-smi antwortet nicht.", Farben.Rot); return; }
            double gb = Math.Max(0, (nachher.VramBelegtMb - vorher.VramBelegtMb) / 1024.0);
            VramMessungen.Merken(mp.Modell.Id, new VramMessungen.Messung(gb, CmdSchluessel(mp.E), DateTime.Now, zeit.Elapsed.TotalSeconds));
            messungen = VramMessungen.Alle();
            Status($"Gemessen: {gb:0.0} GB Grafikspeicher, geladen in {zeit.Elapsed.TotalSeconds:0} s. Das Modell bleibt geladen.", Farben.Gruen);
            await LiveAsync();
            SchaetzungAnzeigen();
            liste.Invalidate();
        }
        catch (Exception ex) { Status(ex.Message, Farben.Rot); }
        finally
        {
            messen.Enabled = entfernen.Enabled = true;
            speichern.Enabled = geaendert;
        }
    }

    /// <summary>GGUF-Dateien (inkl. aller Teile) dieses Modells, die kein anderes Modell nutzt.</summary>
    private static List<string> EigeneDateien(ConfigDatei.Modell m)
    {
        List<ConfigDatei.Modell> alle = ConfigDatei.Modelle();
        var andere = alle.Where(x => x.Id != m.Id).SelectMany(x => x.Gguf).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var dateien = new List<string>();
        foreach (string f in m.Gguf.Where(f => !andere.Contains(f)))
            dateien.AddRange(DateiTeile(f));
        return dateien.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static IEnumerable<string> DateiTeile(string f)
    {
        Match teil = Regex.Match(f, @"^(.*)-\d{5}-of-(\d{5})\.gguf$", RegexOptions.IgnoreCase);
        IEnumerable<string> treffer = teil.Success
            ? Directory.Exists(LlamaModelle.ModellOrdner) ? Directory.GetFiles(LlamaModelle.ModellOrdner, $"{teil.Groups[1].Value}-*-of-{teil.Groups[2].Value}.gguf") : Array.Empty<string>()
            : new[] { Path.Combine(LlamaModelle.ModellOrdner, f) };
        return treffer.Where(File.Exists);
    }

    private async Task EntfernenAsync()
    {
        if (aktuell is DateiPunkt d)
        {
            List<string> teile = DateiTeile(d.Datei).ToList();
            if (MessageBox.Show(this, $"{string.Join(", ", teile.Select(Path.GetFileName))} ({Gb(d.Groesse)}) in den Papierkorb legen?", Text,
                                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            try { foreach (string f in teile) InPapierkorb(f); }
            catch (Exception ex) { Status(ex.Message, Farben.Rot); return; }
            aktuell = null;
            geaendert = false;
            await ListeLadenAsync();
            return;
        }
        if (aktuell is not ModellPunkt mp) return;
        ConfigDatei.Modell m = mp.Modell;
        List<string> dateien = m.Art == "llama.cpp" ? EigeneDateien(m) : new();
        DialogResult antwort;
        if (dateien.Count > 0)
            antwort = MessageBox.Show(this,
                $"„{mp.Name}“ ({m.Id}) aus config.yaml entfernen.\n\nAuch die Datei(en) in den Papierkorb legen?\n" +
                string.Join("\n", dateien.Select(f => "  • " + Path.GetFileName(f))) + $"\n({Gb(dateien.Sum(f => new FileInfo(f).Length))})\n\n" +
                "Ja = Eintrag und Dateien   ·   Nein = nur den Eintrag", Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
        else
            antwort = MessageBox.Show(this, $"„{mp.Name}“ ({m.Id}) wirklich entfernen?" +
                (m.Art == "Strata" ? $"\n\nDas Strata-Preset „{m.StrataPreset}“ wird mit gelöscht, die Modelldateien in Data\\Strata bleiben." : ""),
                Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) == DialogResult.OK ? DialogResult.No : DialogResult.Cancel;
        if (antwort == DialogResult.Cancel) return;
        entfernen.Enabled = false;
        try
        {
            if (m.Art == "Strata" && m.StrataPreset != null && Einrichtung.StrataDa())
            {
                Status("lösche Strata-Preset …", Farben.Gelb);
                if (!await Strata.PresetLoeschenAsync(m.StrataPreset))
                    throw new Exception($"Strata-Preset „{m.StrataPreset}“ ließ sich nicht löschen – bitte im Strata-Launcher löschen. Der Eintrag bleibt.");
            }
            if (geladen.Contains(m.Id)) await swap.EntladenAsync(m.Id);
            ConfigDatei.Entfernen(m.Id);
            VramMessungen.Vergessen(m.Id);
            if (antwort == DialogResult.Yes) foreach (string f in dateien) InPapierkorb(f);
            aktuell = null;
            geaendert = false;
            Status("Entfernt – llama-swap startet neu …", Farben.Gelb);
            await NeuStartenAsync();
            await ListeLadenAsync();
            Status($"„{m.Id}“ entfernt" + (antwort == DialogResult.Yes && dateien.Count > 0 ? $", {dateien.Count} Datei(en) im Papierkorb." : "."), Farben.Gruen);
        }
        catch (Exception ex) { Status(ex.Message, Farben.Rot); }
        finally { entfernen.Enabled = true; }
    }

    private void Status(string text, Color farbe)
    {
        detailStatus.Text = text;
        detailStatus.ForeColor = farbe;
    }

    // ================================================================== Datei wählen, mmproj nachladen

    private async Task DateiWaehlenAsync()
    {
        using var d = new OpenFileDialog
        {
            Title = "GGUF-Datei wählen", Filter = "GGUF-Modell (*.gguf)|*.gguf",
            InitialDirectory = Directory.Exists(Pfade.Downloads) ? Pfade.Downloads : Pfade.Root,
        };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        string f = Path.GetFileName(d.FileName);
        if (!string.Equals(Path.GetDirectoryName(d.FileName), LlamaModelle.ModellOrdner, StringComparison.OrdinalIgnoreCase))
        {
            string ziel = Path.Combine(LlamaModelle.ModellOrdner, f);
            if (File.Exists(ziel)) { MessageBox.Show(this, $"In Data\\Models liegt schon eine Datei {f}.", Text); return; }
            if (MessageBox.Show(this, $"{f} nach Data\\Models verschieben (dort sucht llama.cpp die Modelle)?", Text,
                                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            Directory.CreateDirectory(LlamaModelle.ModellOrdner);
            Status("verschiebe nach Data\\Models … (über Laufwerke hinweg dauert das)", Farben.Gelb);
            try { await Task.Run(() => File.Move(d.FileName, ziel, false)); }
            catch (Exception ex) { Status(ex.Message, Farben.Rot); return; }
        }
        if (f.Contains("mmproj", StringComparison.OrdinalIgnoreCase))
        {
            Status($"{f} ist ein Bild-Projektor (mmproj) – beim Modell unter „Bildverständnis“ auswählen.", Farben.Gruen);
            if (aktuell != null) Anzeigen(aktuell);
            return;
        }
        await ListeLadenAsync(auswahlDatei: f);
    }

    private async Task MmprojNachladenAsync()
    {
        if (aktuell is not ModellPunkt mp || mp.Herkunft == null || mp.E == null) return;
        string repo = mp.Herkunft;
        mmprojLaden.Enabled = false;
        download = new CancellationTokenSource();
        try
        {
            Status("suche mmproj in " + repo + " …", Farben.Gelb);
            (_, List<GgufVariante> proj) = await LlamaModelle.DateienAsync(repo, download.Token);
            if (proj.Count == 0) { Status("Das Repo hat keine mmproj-Datei. Manche Modelle bekommen sie aus einem anderen Repo (z. B. vom Basismodell).", Farben.Rot); return; }
            GgufVariante p = proj.FirstOrDefault(m => m.Anzeige.Contains("F16", StringComparison.OrdinalIgnoreCase)) ?? proj[0];
            string ziel = LlamaModelle.IdVorschlag(Path.GetFileName(mp.E.ModellDatei)) + "-" + p.ErsteDatei;
            await LlamaModelle.LadenAsync(repo, p.Pfade, _ => ziel, new Progress<(string Text, double Anteil)>(x => Status(x.Text, Farben.Gelb)), download.Token);
            fuellt = true;
            try
            {
                if (!mmproj.Items.Contains(ziel)) mmproj.Items.Add(ziel);
                mmproj.SelectedItem = ziel;
            }
            finally { fuellt = false; }
            FormularGeaendert();
            Status($"{ziel} geladen und ausgewählt – „Speichern“ übernimmt es.", Farben.Gruen);
        }
        catch (OperationCanceledException) { Status("Abgebrochen.", Farben.Rot); }
        catch (Exception ex) { Status(ex.Message, Farben.Rot); }
        finally { download?.Dispose(); download = null; mmprojLaden.Enabled = true; }
    }

    // ================================================================== Hugging Face

    private void HfZeigen()
    {
        if (geaendert && detail.Visible && aktuell is ModellPunkt &&
            MessageBox.Show(this, "Die Änderungen sind noch nicht gespeichert. Verwerfen?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        geaendert = false;
        detail.Visible = false;
        hf.Visible = true;
        wechseltAuswahl = true;
        liste.SelectedIndex = -1;
        letzteAuswahl = -1;
        wechseltAuswahl = false;
        hfSuche.Focus();
    }

    private async Task HfSuchenAsync()
    {
        string t = hfSuche.Text.Trim();
        if (t.Length == 0) return;
        hfCts?.Cancel();
        hfCts = new CancellationTokenSource();
        CancellationToken ct = hfCts.Token;
        hfErgebnisse.Items.Clear();
        try
        {
            if (t.Contains('/') && LlamaModelle.RepoAus(t) is string repo)
            {
                var m = new HfModell { Id = repo };
                hfErgebnisse.Items.Add(m);
                hfErgebnisse.SelectedIndex = 0;
                return;
            }
            HfMelden("suche …", Farben.Gelb);
            string sort = hfSortierung.SelectedIndex switch { 1 => "likes", 2 => "lastModified", 3 => "trendingScore", _ => "downloads" };
            List<HfModell> liste = await HuggingFace.SuchenAsync(t, sort, ct);
            if (ct.IsCancellationRequested) return;
            foreach (HfModell m in liste) hfErgebnisse.Items.Add(m);
            HfMelden(liste.Count == 0 ? "Nichts gefunden." : $"{liste.Count} Repos – eins auswählen.", liste.Count == 0 ? Farben.Rot : Farben.Gedimmt);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { HfMelden("Suche fehlgeschlagen: " + ex.Message, Farben.Rot); }
    }

    private void HfErgebnisZeichnen(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || hfErgebnisse.Items[e.Index] is not HfModell m) return;
        Graphics g = e.Graphics;
        Rectangle r = e.Bounds;
        bool gewaehlt = (e.State & DrawItemState.Selected) != 0;
        using (var hg = new SolidBrush(gewaehlt ? Farben.AkzentDunkel : Farben.Flaeche)) g.FillRectangle(hg, r);
        using var fett = new Font(Font, FontStyle.Bold);
        using var klein = new Font(Font.FontFamily, Font.Size * 0.88f);
        var tf = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        string art = m.Aufgabe == null ? "" : m.Bild ? "Bild + Text" : m.AufgabeText;
        TextRenderer.DrawText(g, m.Id, fett, new Rectangle(r.X + S(10), r.Y + S(4), r.Width - S(150), S(20)), Farben.Text, tf);
        if (art.Length > 0)
            TextRenderer.DrawText(g, art, klein, new Rectangle(r.Right - S(140), r.Y + S(5), S(130), S(20)), m.Bild ? Farben.Gruen : Farben.Gedimmt, tf | TextFormatFlags.Right);
        var teile = new List<string>();
        if (m.Parameter > 0) teile.Add(Gguf.ParameterText(m.Parameter) + " Parameter");
        if (m.Architektur != null) teile.Add(m.Architektur);
        if (m.Downloads > 0) teile.Add("↓ " + HuggingFace.Zahl(m.Downloads));
        if (m.Likes > 0) teile.Add("♥ " + HuggingFace.Zahl(m.Likes));
        if (m.Geaendert is DateTime d) teile.Add(d.ToString("dd.MM.yyyy"));
        TextRenderer.DrawText(g, string.Join("  ·  ", teile), klein, new Rectangle(r.X + S(10), r.Y + S(23), r.Width - S(20), S(18)), Farben.Gedimmt, tf);
    }

    private async Task HfRepoZeigenAsync(HfModell auswahl)
    {
        hfCts?.Cancel();
        hfCts = new CancellationTokenSource();
        CancellationToken ct = hfCts.Token;
        hfModell = null;
        hfKopf = null;
        hfVarianten.Items.Clear();
        hfMmproj.Items.Clear();
        hfChips.Controls.Clear();
        hfTitel.Text = auswahl.Id;
        hfInfo.Text = "";
        hfLink.Tag = "https://huggingface.co/" + auswahl.Id;
        hfLink.Text = "Auf Hugging Face öffnen";
        hfLink.Visible = true;
        HfKnopfPruefen();
        HfMelden("lade Angaben und Dateiliste …", Farben.Gelb);
        try
        {
            Task<HfModell> infoT = HuggingFace.InfoAsync(auswahl.Id, ct);
            Task<(List<GgufVariante> Modelle, List<GgufVariante> Mmproj)> dateienT = LlamaModelle.DateienAsync(auswahl.Id, ct);
            HfModell m;
            try { m = await infoT; } catch (Exception ex) when (ex is not OperationCanceledException) { m = auswahl; HfMelden(ex.Message, Farben.Rot); }
            (List<GgufVariante> modelle, List<GgufVariante> proj) = await dateienT;
            if (ct.IsCancellationRequested) return;
            hfModell = m;
            hfCache[m.Id] = m;
            hfMmprojListe = proj;

            HfChipsZeigen(m, null, proj.Count > 0);
            var info = new List<string>();
            if (m.Basis != null) info.Add("Basismodell: " + m.Basis);
            if (m.Lizenz != null) info.Add("Lizenz: " + m.Lizenz);
            if (m.Geaendert is DateTime d) info.Add("aktualisiert " + d.ToString("dd.MM.yyyy"));
            if (m.Downloads > 0) info.Add($"↓ {HuggingFace.Zahl(m.Downloads)} Downloads (30 Tage)");
            if (m.Likes > 0) info.Add($"♥ {HuggingFace.Zahl(m.Likes)}");
            if (m.Gesperrt) info.Add("⚠ Zugang nur nach Anmeldung/Lizenz-Bestätigung (HF_TOKEN)");
            hfInfo.Text = string.Join("   ·   ", info);

            foreach (GgufVariante v in modelle) hfVarianten.Items.Add(v);
            hfMmproj.Items.Add("keins (nur Text)");
            foreach (GgufVariante p in proj) hfMmproj.Items.Add(p);
            int bevorzugt = proj.FindIndex(p => p.Anzeige.Contains("F16", StringComparison.OrdinalIgnoreCase));
            hfMmproj.SelectedIndex = proj.Count == 0 ? 0 : 1 + Math.Max(0, bevorzugt);
            if (modelle.Count == 0) { HfMelden("Keine GGUF-Modelldateien in diesem Repo.", Farben.Rot); return; }
            int q4 = modelle.FindIndex(v => v.Anzeige.Contains("Q4_K_M", StringComparison.OrdinalIgnoreCase));
            GgufVariante probe = modelle[q4 >= 0 ? q4 : modelle.Count / 2];
            hfVarianten.SelectedItem = probe;

            HfMelden("lese den GGUF-Kopf (nur die ersten MB) für die Speicher-Schätzung …", Farben.Gelb);
            hfKopf = await HuggingFace.KopfAsync(m.Id, probe.Pfade[0], probe.ErsteGroesse, probe.Groesse, ct);
            if (ct.IsCancellationRequested) return;
            HfChipsZeigen(m, hfKopf, proj.Count > 0);
            hfVarianten.Invalidate();
            // Vorauswahl: größte Variante, die bei gewähltem Kontext ganz auf die GPU passt
            if (Budget > 0)
            {
                GgufVariante? beste = modelle.Where(v => HfSchaetzung(v)?.Gpu <= Budget * 0.92).OrderByDescending(v => v.Groesse)
                                             .FirstOrDefault(v => v.Groesse <= probe.Groesse * 1.6);
                if (beste != null) hfVarianten.SelectedItem = beste;
            }
            HfMelden(proj.Count > 0 || !m.Bild
                ? "Variante wählen. Rechts steht der geschätzte Grafikspeicher bei gewähltem Kontext."
                : "Achtung: Laut Hugging Face versteht das Modell Bilder, aber das Repo hat keine mmproj-Datei – ohne sie nur Text.", proj.Count > 0 || !m.Bild ? Farben.Gedimmt : Farben.Gelb);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { HfMelden(ex.Message, Farben.Rot); }
        HfKnopfPruefen();
    }

    private void HfChipsZeigen(HfModell m, GgufInfo? kopf, bool hatMmproj)
    {
        hfChips.Controls.Clear();
        hfChips.Controls.Add(Chip("Text", Farben.Text));
        if (m.Bild && hatMmproj) hfChips.Controls.Add(Chip("Bild ✓", Farben.Gruen, "Versteht Bilder – mit der mmproj-Datei (unten auswählen)"));
        else if (m.Bild) hfChips.Controls.Add(Chip("Bild (mmproj fehlt im Repo)", Farben.Gelb));
        else if (hatMmproj) hfChips.Controls.Add(Chip("Bild ✓ (mmproj vorhanden)", Farben.Gruen));
        else hfChips.Controls.Add(Chip("kein Bild", Farben.Gedimmt));
        if (m.Audio) hfChips.Controls.Add(Chip("Audio", Farben.Gruen));
        if (m.Werkzeuge || kopf?.KannWerkzeuge == true) hfChips.Controls.Add(Chip("Werkzeuge", Farben.Blau));
        if (m.Denken || kopf?.KannDenken == true) hfChips.Controls.Add(Chip("Denken", Farben.Blau));
        if (kopf?.IstMoe == true) hfChips.Controls.Add(Chip($"MoE {kopf.ExpertenAktiv}/{kopf.Experten} Experten", Farben.Gelb));
        if (m.Parameter > 0) hfChips.Controls.Add(Chip(Gguf.ParameterText(m.Parameter) + " Parameter", Farben.Text));
        if (m.Architektur != null) hfChips.Controls.Add(Chip(m.Architektur, Farben.Gedimmt));
        if (kopf?.Schichten > 0) hfChips.Controls.Add(Chip($"{kopf.Schichten} Schichten", Farben.Gedimmt));
        int ctx = kopf?.KontextTrainiert > 0 ? kopf.KontextTrainiert : m.Kontext;
        if (ctx > 0) hfChips.Controls.Add(Chip($"max. {ctx / 1024}k Kontext", Farben.Gedimmt));
    }

    private int HfKontextWert => int.Parse(((string?)hfKontext.SelectedItem ?? "32k").TrimEnd('k')) * 1024;

    private Schaetzung? HfSchaetzung(GgufVariante v)
    {
        if (hfKopf == null) return null;
        GgufInfo g = hfKopf.Skaliert(v.Groesse);
        long mm = hfMmproj.SelectedItem is GgufVariante p ? p.Groesse : 0;
        bool cpu = hfOrt.SelectedIndex == 1;
        int ctx = Math.Min(HfKontextWert, g.KontextTrainiert > 0 ? g.KontextTrainiert : int.MaxValue);
        return VramSchaetzung.Berechnen(g, ctx, cpu ? 0 : 999, 0, cpu ? "f16" : "q8_0", cpu ? "f16" : "q8_0", true, mm, cpu);
    }

    private void HfVarianteZeichnen(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || hfVarianten.Items[e.Index] is not GgufVariante v) return;
        Graphics g = e.Graphics;
        Rectangle r = e.Bounds;
        bool gewaehlt = (e.State & DrawItemState.Selected) != 0;
        using (var hg = new SolidBrush(gewaehlt ? Farben.AkzentDunkel : Farben.Flaeche)) g.FillRectangle(hg, r);
        var tf = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
        bool vorhanden = File.Exists(Path.Combine(LlamaModelle.ModellOrdner, v.ErsteDatei));
        TextRenderer.DrawText(g, v.Anzeige + (vorhanden ? "   (schon geladen)" : ""), Font, new Rectangle(r.X + S(10), r.Y, r.Width - S(360), r.Height), Farben.Text, tf);
        TextRenderer.DrawText(g, Gb(v.Groesse) + (v.Pfade.Count > 1 ? $" ({v.Pfade.Count} Teile)" : ""), Font,
                              new Rectangle(r.Right - S(350), r.Y, S(130), r.Height), Farben.Gedimmt, tf | TextFormatFlags.Right);
        string text;
        Color farbe;
        if (hfOrt.SelectedIndex == 1) { text = "CPU – kein VRAM"; farbe = Farben.Gedimmt; }
        else if (HfSchaetzung(v) is Schaetzung s)
        {
            (string bew, Color f) = Bewertung(s.Gpu);
            text = $"≈ {Gb(s.Gpu)}" + (bew.Length > 0 ? $"  {(bew == "passt" ? "✓" : bew == "knapp" ? "~" : "✗")} {bew}" : "");
            farbe = f;
        }
        else { text = hfKopf == null ? "…" : ""; farbe = Farben.Gedimmt; }
        TextRenderer.DrawText(g, text, Font, new Rectangle(r.Right - S(210), r.Y, S(200), r.Height), farbe, tf | TextFormatFlags.Right);
    }

    private void HfKnopfPruefen() =>
        hfLaden.Enabled = download == null && hfModell != null && hfVarianten.SelectedItem is GgufVariante;

    private void HfMelden(string text, Color farbe)
    {
        hfStatus.Text = text;
        hfStatus.ForeColor = farbe;
    }

    private async Task HfHerunterladenAsync()
    {
        if (hfModell == null || hfVarianten.SelectedItem is not GgufVariante v) return;
        string repo = hfModell.Id;
        GgufVariante? proj = hfMmproj.SelectedItem as GgufVariante;
        bool gpuOrt = hfOrt.SelectedIndex == 0;
        int ctx = Math.Min(HfKontextWert, hfKopf?.KontextTrainiert > 0 ? hfKopf.KontextTrainiert : int.MaxValue);
        if (LlamaModelle.Genutzt().Contains(v.ErsteDatei)
            && MessageBox.Show(this, $"{v.ErsteDatei} ist schon als Modell eingetragen. Trotzdem ein weiteres Modell damit anlegen (z. B. mit anderem Kontext)?",
                               Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;

        download = new CancellationTokenSource();
        hfLaden.Enabled = false;
        hfAbbrechen.Text = "Download abbrechen";
        hfFortschritt.Visible = true;
        hfFortschritt.Value = 0;
        var fortschritt = new Progress<(string Text, double Anteil)>(x =>
        {
            HfMelden(x.Text, Farben.Gelb);
            if (x.Anteil >= 0) hfFortschritt.Value = Math.Clamp((int)(x.Anteil * 1000), 0, 1000);
        });
        hfFortschritt.Maximum = 1000;
        try
        {
            await LlamaModelle.LadenAsync(repo, v.Pfade, Path.GetFileName, fortschritt, download.Token);
            string datei = v.ErsteDatei;
            string? projName = null;
            if (proj != null)
            {
                projName = LlamaModelle.IdVorschlag(datei) + "-" + proj.ErsteDatei;
                string ziel = projName;
                hfFortschritt.Value = 0;
                await LlamaModelle.LadenAsync(repo, proj.Pfade, _ => ziel, fortschritt, download.Token);
            }
            LlamaEinstellungen e = LlamaModelle.Vorgabe(datei, projName, gpuOrt, ctx);
            GgufInfo? info = Gguf.Lesen(Path.Combine(LlamaModelle.ModellOrdner, datei));
            if (info != null && gpuOrt) Einpassen(e, info, MmprojGroesse(e));
            string id = LlamaModelle.Eintragen(LlamaModelle.IdVorschlag(datei), e, datei, repo);
            download.Dispose();
            download = null;
            HfMelden("Eingetragen – llama-swap startet neu …", Farben.Gelb);
            hfFortschritt.Visible = false;
            await NeuStartenAsync();
            await ListeLadenAsync(auswahlId: id);
            Status($"„{id}“ ist eingetragen" + (e.Ort != Ort.Gpu || e.CpuMoe > 0 ? " – automatisch so eingestellt, dass es in die Grafikkarte passt." : ".") +
                   " Einstellungen hier anpassen, dann „Laden & VRAM messen“.", Farben.Gruen);
        }
        catch (OperationCanceledException) { HfMelden("Abgebrochen. Halb geladene Dateien (.part) liegen in Data\\Models und können gelöscht werden.", Farben.Rot); }
        catch (Exception ex) { HfMelden(ex.Message, Farben.Rot); }
        finally
        {
            download?.Dispose();
            download = null;
            hfAbbrechen.Text = "Abbrechen";
            if (!IsDisposed) { hfFortschritt.Visible = false; HfKnopfPruefen(); }
        }
    }

    // ================================================================== Schließen

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (download != null && e.CloseReason == CloseReason.UserClosing)
        {
            if (MessageBox.Show(this, "Ein Download läuft. Abbrechen und schließen?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            { e.Cancel = true; return; }
            download.Cancel();
        }
        else if (geaendert && aktuell is ModellPunkt && e.CloseReason == CloseReason.UserClosing &&
                 MessageBox.Show(this, "Die Änderungen sind noch nicht gespeichert. Trotzdem schließen?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
        { e.Cancel = true; return; }
        uhr.Stop();
        hfCts?.Cancel();
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) uhr.Dispose();
        base.Dispose(disposing);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.S) && detail.Visible && speichern.Enabled) { _ = SpeichernAsync(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // ================================================================== VRAM-Balken

    /// <summary>Gestapelter Balken: Gewichte, Kontext, Puffer, Bild – gegen den gesamten Grafikspeicher.</summary>
    private sealed class VramBalken : Control
    {
        private Schaetzung? s;
        private long gesamt;
        private long? gemessen;

        public VramBalken()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            BackColor = Farben.Hintergrund;
        }

        public void Setzen(Schaetzung? schaetzung, long gesamtBytes, long? gemessenBytes)
        {
            s = schaetzung;
            gesamt = gesamtBytes;
            gemessen = gemessenBytes;
            Invalidate();
        }

        private int S(int px) => (int)Math.Round(px * DeviceDpi / 96f);

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int h = S(18);
            var bahn = new Rectangle(0, S(2), Width - 1, h);
            using (var b = new SolidBrush(Farben.Flaeche)) g.FillRectangle(b, bahn);
            using var klein = new Font(Font.FontFamily, Font.Size * 0.85f);
            if (s == null)
            {
                TextRenderer.DrawText(g, gesamt > 0 ? $"keine Grafikkarte genutzt  ·  VRAM gesamt {gesamt / 1073741824.0:0.0} GB" : "keine Grafikkarte genutzt",
                                      klein, new Rectangle(S(8), bahn.Y, Width, h), Farben.Gedimmt, TextFormatFlags.VerticalCenter);
                return;
            }
            double skala = Math.Max(gesamt, s.Gpu) * 1.02;
            if (skala <= 0) return;
            var teile = new (string Name, long Bytes, Color Farbe)[]
            {
                ("Gewichte", s.Gewichte, Farben.Akzent), ("Kontext", s.Kontext, Farben.Blau),
                ("Puffer", s.Puffer, Color.FromArgb(0x8A, 0x84, 0x99)), ("Bild", s.Bild, Farben.Gruen),
            };
            float x = 0;
            foreach (var (_, bytes, farbe) in teile)
            {
                float w = (float)(bytes / skala * bahn.Width);
                if (w <= 0) continue;
                using var b = new SolidBrush(farbe);
                g.FillRectangle(b, x, bahn.Y, w, h);
                x += w;
            }
            if (gesamt > 0)
            {
                float gx = (float)(gesamt / skala * bahn.Width);
                float rx = (float)((gesamt - Reserve) / skala * bahn.Width);
                if (s.Gpu > gesamt)
                {
                    using var rot = new SolidBrush(Color.FromArgb(120, Farben.Rot));
                    g.FillRectangle(rot, gx, bahn.Y, x - gx, h);
                }
                using var linie = new Pen(Farben.Text, S(2));
                g.DrawLine(linie, gx, bahn.Y - S(2), gx, bahn.Bottom + S(2));
                using var strich = new Pen(Farben.Gedimmt, 1) { DashStyle = DashStyle.Dash };
                g.DrawLine(strich, rx, bahn.Y, rx, bahn.Bottom);
            }
            if (gemessen is long m)
            {
                float mx = (float)(m / skala * bahn.Width);
                using var b = new SolidBrush(Farben.Gelb);
                g.FillPolygon(b, new[] { new PointF(mx - S(5), bahn.Bottom + S(9)), new PointF(mx + S(5), bahn.Bottom + S(9)), new PointF(mx, bahn.Bottom + S(1)) });
            }

            // Legende
            int lx = 0, ly = bahn.Bottom + S(12);
            foreach (var (n, bytes, farbe) in teile)
            {
                if (bytes <= 0) continue;
                using (var b = new SolidBrush(farbe)) g.FillRectangle(b, lx, ly + S(5), S(10), S(10));
                string t = $"{n} {bytes / 1073741824.0:0.0}";
                TextRenderer.DrawText(g, t, klein, new Point(lx + S(14), ly + S(2)), Farben.Gedimmt);
                lx += S(14) + TextRenderer.MeasureText(t, klein).Width + S(10);
            }
            if (gemessen is long gm)
            {
                using (var b = new SolidBrush(Farben.Gelb)) g.FillPolygon(b, new[] { new PointF(lx, ly + S(15)), new PointF(lx + S(10), ly + S(15)), new PointF(lx + S(5), ly + S(5)) });
                string t = $"gemessen {gm / 1073741824.0:0.0}";
                TextRenderer.DrawText(g, t, klein, new Point(lx + S(14), ly + S(2)), Farben.Gedimmt);
                lx += S(14) + TextRenderer.MeasureText(t, klein).Width + S(10);
            }
            if (gesamt > 0)
            {
                string t = $"│ Grafikkarte {gesamt / 1073741824.0:0.0} GB";
                Size sz = TextRenderer.MeasureText(t, klein);
                TextRenderer.DrawText(g, t, klein, new Point(Math.Max(lx, Width - sz.Width), ly + S(2)), Farben.Text);
            }
        }
    }
}
