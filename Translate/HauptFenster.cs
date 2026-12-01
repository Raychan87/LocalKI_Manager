namespace LokalKI.Translate;

/// <summary>
/// Hauptfenster: Reiter „Text“ (links Eingabe, rechts Übersetzung, live gestreamt) und „Einstellungen“.
/// Schließen versteckt das Fenster nur – das Programm bleibt im Tray.
/// </summary>
internal sealed class HauptFenster : Form
{
    private readonly Einstellungen einst;
    private readonly LlmClient llm;
    private readonly Uebersetzer uebersetzer;
    private List<ModellInfo> modelle = new();

    /// <summary>Einstellungen wurden gespeichert (Tray aktualisiert ggf. Verbindung).</summary>
    public event Action? EinstellungenGeaendert;

    // Kopf
    private readonly Button reiterText, reiterEinst;
    private readonly Panel seiteText = new() { Dock = DockStyle.Fill };
    private readonly Panel seiteEinst = new() { Dock = DockStyle.Fill, AutoScroll = true };

    // Reiter Text
    private readonly ComboBox quelle, ziel;
    private readonly Label erkanntLabel, modellLabel, status, kanjiTitel;
    private readonly TextBox eingabe, ausgabe, kanji;
    private readonly TableLayoutPanel rechts;
    private readonly Button uebersetzen, abbrechen, leeren, kopieren, tauschen;
    private readonly System.Windows.Forms.Timer tippTimer = new() { Interval = 900 };
    private CancellationTokenSource? lauf;
    private Sprache? erkannt;
    private bool fuellt;

    // Reiter Einstellungen
    private TextBox eServer = null!, eKey = null!;
    private NumericUpDown ePort = null!;
    private ComboBox eModell = null!, eFormat = null!, eHaupt = null!, eZweit = null!;
    private CheckBox eTippen = null!, eAutostart = null!;
    private Label eVerbindung = null!, eGespeichert = null!, eFormatHinweis = null!;

    public HauptFenster(Einstellungen einst, LlmClient llm, Icon icon)
    {
        this.einst = einst;
        this.llm = llm;
        uebersetzer = new Uebersetzer(llm);

        Text = "Local KI Translate";
        Icon = icon;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Farben.Hintergrund;
        ForeColor = Farben.Text;
        Font = new Font("Segoe UI", 10f);
        AutoScaleMode = AutoScaleMode.None;
        KeyPreview = true;
        MinimumSize = new Size(S(640), S(420));
        Size = new Size(Math.Max(S(640), S(einst.FensterBreite)), Math.Max(S(420), S(einst.FensterHoehe)));
        HandleCreated += (_, _) => Dwm.DunkleTitelleiste(Handle);

        // ---------- Kopf: Titel + Reiter
        var kopf = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false, Padding = new Padding(S(14), S(10), S(14), S(4)) };
        var titel = new Label
        {
            Text = "Local KI Translate", AutoSize = true, Font = new Font("Segoe UI Semibold", 14f), ForeColor = Farben.Text,
            Margin = new Padding(0, 0, S(16), 0),
        };
        reiterText = Knopf("Text", Farben.Flaeche);
        reiterEinst = Knopf("Einstellungen", Farben.Flaeche);
        reiterText.Margin = new Padding(0, S(4), S(6), 0);
        reiterEinst.Margin = new Padding(0, S(4), 0, 0);
        reiterText.Click += (_, _) => ReiterZeigen(false);
        reiterEinst.Click += (_, _) => ReiterZeigen(true);
        kopf.Controls.AddRange(new Control[] { titel, reiterText, reiterEinst });

        // ---------- Reiter Text
        quelle = Auswahl(S(200));
        quelle.Items.Add(new Sprache("", "Automatisch erkennen", ""));
        quelle.Items.AddRange(Sprachen.Quellen.Cast<object>().ToArray());
        quelle.SelectedIndex = 0;
        erkanntLabel = Gedimmt("");
        ziel = Auswahl(S(200));
        ziel.Items.AddRange(Sprachen.Ziele.Cast<object>().ToArray());
        ziel.SelectedItem = Sprachen.Ziel(einst.Zielsprache);
        tauschen = Knopf("⇄", Farben.Flaeche);
        tauschen.Margin = new Padding(0, 0, S(8), 0);
        modellLabel = Gedimmt("");

        eingabe = Textfeld(false);
        eingabe.PlaceholderText = "Text eingeben oder einfügen …  (Strg+Enter übersetzt)";
        ausgabe = Textfeld(true);
        kanji = Textfeld(true);
        kanjiTitel = Gedimmt("Japanisch (Kanji):");

        uebersetzen = Knopf("Übersetzen", Farben.AkzentDunkel);
        uebersetzen.FlatAppearance.BorderColor = Farben.Akzent;
        abbrechen = Knopf("Abbrechen", Farben.Flaeche);
        abbrechen.Enabled = false;
        leeren = Knopf("Leeren", Farben.Flaeche);
        kopieren = Knopf("Kopieren", Farben.Flaeche);
        status = Gedimmt("");
        status.AutoEllipsis = true;

        var raster = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, Padding = new Padding(S(14), S(6), S(14), S(12)) };
        raster.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        raster.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        raster.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        raster.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        raster.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        raster.Controls.Add(Reihe(quelle, erkanntLabel), 0, 0);
        raster.Controls.Add(Reihe(tauschen, ziel, modellLabel), 1, 0);

        eingabe.Dock = DockStyle.Fill;
        eingabe.Margin = new Padding(0, S(6), S(6), S(6));
        raster.Controls.Add(eingabe, 0, 1);

        rechts = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = new Padding(S(6), S(6), 0, S(6)) };
        rechts.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        rechts.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rechts.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
        ausgabe.Dock = DockStyle.Fill;
        ausgabe.Margin = Padding.Empty;
        kanji.Dock = DockStyle.Fill;
        kanji.Margin = Padding.Empty;
        kanjiTitel.Margin = new Padding(0, S(6), 0, S(2));
        rechts.Controls.Add(ausgabe, 0, 0);
        rechts.Controls.Add(kanjiTitel, 0, 1);
        rechts.Controls.Add(kanji, 0, 2);
        raster.Controls.Add(rechts, 1, 1);
        KanjiZeigen(false);

        var untenLinks = Reihe(uebersetzen, abbrechen, leeren);
        var untenRechts = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, AutoSize = true, Margin = Padding.Empty };
        untenRechts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        untenRechts.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        status.Dock = DockStyle.Fill;
        status.AutoSize = false;
        status.TextAlign = ContentAlignment.MiddleLeft;
        status.Margin = new Padding(S(6), 0, S(8), 0);
        untenRechts.Controls.Add(status, 0, 0);
        untenRechts.Controls.Add(kopieren, 1, 0);
        kopieren.Margin = Padding.Empty;
        raster.Controls.Add(untenLinks, 0, 2);
        raster.Controls.Add(untenRechts, 1, 2);
        seiteText.Controls.Add(raster);

        // ---------- Reiter Einstellungen
        EinstellungenAufbauen();

        Controls.Add(seiteText);
        Controls.Add(seiteEinst);
        Controls.Add(kopf);
        ReiterZeigen(false);

        // ---------- Ereignisse
        eingabe.TextChanged += (_, _) => EingabeGeaendert();
        quelle.SelectedIndexChanged += (_, _) => { if (!fuellt) NeuStarten(); };
        ziel.SelectedIndexChanged += (_, _) =>
        {
            if (fuellt || ziel.SelectedItem is not Sprache z) return;
            einst.Zielsprache = z.Code;
            einst.Speichern();
            NeuStarten();
        };
        tauschen.Click += (_, _) => Tauschen();
        uebersetzen.Click += (_, _) => Starten();
        abbrechen.Click += (_, _) => { lauf?.Cancel(); Melden("Abgebrochen.", Farben.Gedimmt); };
        leeren.Click += (_, _) => { lauf?.Cancel(); eingabe.Clear(); eingabe.Focus(); };
        kopieren.Click += (_, _) =>
        {
            if (ausgabe.TextLength == 0) return;
            try { Clipboard.SetText(ausgabe.Text); Melden("Übersetzung kopiert.", Farben.Gruen); } catch { }
        };
        tippTimer.Tick += (_, _) => Starten();
        KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Starten(); }
            else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; Close(); }
        };
        ResizeEnd += (_, _) =>
        {
            if (WindowState != FormWindowState.Normal) return;
            einst.FensterBreite = (int)Math.Round(Width * 96f / DeviceDpi);
            einst.FensterHoehe = (int)Math.Round(Height * 96f / DeviceDpi);
            einst.Speichern();
        };

        ModellAnzeigen();
    }

    // ================================================================ öffentlich (Tray)

    public void Zeigen(bool einstellungen = false)
    {
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Show();
        Activate();
        ReiterZeigen(einstellungen);
        if (!einstellungen) eingabe.Focus();
    }

    /// <summary>Text übernehmen und sofort übersetzen (später: Popup „Im Fenster öffnen“, Tray).</summary>
    public void TextUebersetzen(string text)
    {
        eingabe.Text = text;
        Starten();
    }

    /// <summary>Modellliste im Hintergrund holen (für Namen und Einstellungen).</summary>
    public async Task ModelleLadenAsync()
    {
        try
        {
            modelle = await llm.ModelleAsync();
            // Eingestelltes Modell gibt es nicht (z. B. Erststart, ID im Manager anders): TranslateGemma suchen
            if (modelle.Count > 0 && !modelle.Any(m => m.Id == einst.Modell)
                && modelle.FirstOrDefault(m => m.Id.Contains("translategemma", StringComparison.OrdinalIgnoreCase)) is ModellInfo tg)
            {
                einst.Modell = tg.Id;
                einst.Speichern();
            }
            ModellAnzeigen();
            if (eModell != null) ModellAuswahlFuellen();
            eVerbindung.Text = $"Verbunden – {modelle.Count} Modelle.";
            eVerbindung.ForeColor = Farben.Gruen;
        }
        catch (Exception ex)
        {
            eVerbindung.Text = "Keine Verbindung: " + Fehlertext(ex);
            eVerbindung.ForeColor = Farben.Rot;
        }
    }

    // ================================================================ Übersetzen

    private void EingabeGeaendert()
    {
        erkannt = Sprachen.Erkennen(eingabe.Text);
        erkanntLabel.Text = quelle.SelectedIndex == 0 && eingabe.TextLength > 0
            ? (erkannt != null ? "erkannt: " + erkannt.Name : "Sprache unklar – das Modell bestimmt sie")
            : "";
        tippTimer.Stop();
        if (eingabe.TextLength == 0) { lauf?.Cancel(); ausgabe.Clear(); kanji.Clear(); Melden("", Farben.Gedimmt); return; }
        if (einst.BeimTippenUebersetzen) tippTimer.Start();
    }

    /// <summary>Nach Wechsel von Quelle/Ziel: neu übersetzen, wenn schon Text da ist.</summary>
    private void NeuStarten()
    {
        EingabeGeaendert();
        if (eingabe.TextLength > 0) Starten();
    }

    private Sprache? AktuelleQuelle() =>
        quelle.SelectedIndex > 0 ? quelle.SelectedItem as Sprache : erkannt;

    private async void Starten()
    {
        tippTimer.Stop();
        lauf?.Cancel();
        string text = eingabe.Text;
        ausgabe.Clear();
        kanji.Clear();
        if (string.IsNullOrWhiteSpace(text)) { KanjiZeigen(false); return; }

        var cts = new CancellationTokenSource();
        lauf = cts;
        Sprache? q = AktuelleQuelle();
        Sprache z = ziel.SelectedItem as Sprache ?? Sprachen.Deutsch;
        Sprache zEff = Sprachen.EffektivesZiel(q, z, Sprachen.Ziel(einst.Hauptsprache), Sprachen.Ziel(einst.Zweitsprache));
        string umgelenkt = zEff != z ? $"Text ist schon {q!.Name} → {zEff.Anzeige}.  " : "";
        if (zEff.Code == Sprachen.RomajiCode && !Uebersetzer.RomajiMoeglich(Uebersetzer.FormatFuer(einst.Modell, einst.Format)))
        {
            zEff = Sprachen.Japanisch;
            umgelenkt = "Rōmaji geht mit TranslateGemma noch nicht – zeige Kanji.  ";
        }
        KanjiZeigen(zEff.Code == Sprachen.RomajiCode && q?.Code != "ja");
        bool aktiv() => ReferenceEquals(lauf, cts) && !cts.IsCancellationRequested;

        uebersetzen.Enabled = false;
        abbrechen.Enabled = true;
        Melden(umgelenkt + "Übersetze …", Farben.Gedimmt);
        var uhr = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var auftrag = new Auftrag(text, q, zEff, einst.Modell, einst.Format);
            double? tokS = await uebersetzer.UebersetzenAsync(auftrag,
                s => { if (aktiv()) ausgabe.AppendText(Zeilen(s)); },
                s => { if (aktiv()) kanji.AppendText(Zeilen(s)); },
                m => { if (aktiv()) Melden(umgelenkt + m, Farben.Gedimmt); },
                cts.Token);
            if (aktiv())
                Melden(umgelenkt + $"Fertig in {uhr.Elapsed.TotalSeconds:0.0} s" + (tokS is double t ? $" · {t:0} Token/s" : ""), Farben.Gedimmt);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (ReferenceEquals(lauf, cts)) Melden("Fehler: " + Fehlertext(ex), Farben.Rot);
        }
        finally
        {
            if (ReferenceEquals(lauf, cts))
            {
                uebersetzen.Enabled = true;
                abbrechen.Enabled = false;
            }
        }
    }

    /// <summary>Quelle ↔ Ziel tauschen, die Übersetzung wird zum neuen Eingabetext.</summary>
    private void Tauschen()
    {
        Sprache? q = AktuelleQuelle();
        Sprache z = ziel.SelectedItem as Sprache ?? Sprachen.Deutsch;
        Sprache? neuesZiel = q == null ? null : Sprachen.Ziele.FirstOrDefault(s => s.Code == q.Code);
        if (neuesZiel == null)
        {
            Melden(q == null ? "Quellsprache unklar – bitte links wählen." : $"{q.Name} ist keine Zielsprache.", Farben.Gelb);
            return;
        }
        string neuerText = ausgabe.Text;
        fuellt = true;
        quelle.SelectedItem = z.Code == Sprachen.RomajiCode ? quelle.Items[0] : Sprachen.Quelle(z.Code) ?? quelle.Items[0];
        ziel.SelectedItem = neuesZiel;
        einst.Zielsprache = neuesZiel.Code;
        einst.Speichern();
        fuellt = false;
        if (neuerText.Length > 0) eingabe.Text = neuerText;
        NeuStarten();
    }

    private void KanjiZeigen(bool an)
    {
        kanjiTitel.Visible = kanji.Visible = an;
        rechts.RowStyles[2].Height = an ? S(110) : 0;
    }

    private void ModellAnzeigen()
    {
        ModellInfo? m = modelle.FirstOrDefault(x => x.Id == einst.Modell);
        modellLabel.Text = "Modell: " + (m?.Name ?? einst.Modell);
    }

    private void Melden(string text, Color farbe)
    {
        status.Text = text;
        status.ForeColor = farbe;
    }

    private static string Zeilen(string s) => s.Replace("\r\n", "\n").Replace("\n", "\r\n");

    private static string Fehlertext(Exception ex) => ex switch
    {
        HttpRequestException => "llama-swap nicht erreichbar (läuft der Local KI Manager? Adresse in den Einstellungen).",
        TaskCanceledException => "Zeitüberschreitung – llama-swap antwortet nicht.",
        LlmFehler { Status: 404 } f => "Modell nicht gefunden (Einstellungen → Modell). " + f.Message,
        _ => ex.Message,
    };

    // ================================================================ Einstellungen

    private void EinstellungenAufbauen()
    {
        var spalte = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(S(14), S(4), S(14), S(14)),
        };

        eServer = Eingabe("127.0.0.1 oder IP des PCs", S(220));
        ePort = new NumericUpDown { Minimum = 1, Maximum = 65535, Width = S(90), BackColor = Farben.Flaeche, ForeColor = Farben.Text, BorderStyle = BorderStyle.FixedSingle };
        eKey = Eingabe("leer = LLAMA_SWAP_KEY", S(320));
        eKey.UseSystemPasswordChar = true;
        var testen = Knopf("Verbindung testen", Farben.Flaeche);
        eVerbindung = Gedimmt("");

        eModell = Auswahl(S(420));
        eModell.DropDownStyle = ComboBoxStyle.DropDown;   // auch freie Eingabe einer ID
        var neuLaden = Knopf("Liste neu laden", Farben.Flaeche);
        eFormat = Auswahl(S(320), "Automatisch (an der Modell-ID erkennen)", "TranslateGemma", "Chat-Modell (allgemein)");
        eFormatHinweis = Gedimmt("");

        eHaupt = Auswahl(S(200));
        eZweit = Auswahl(S(200));
        eHaupt.Items.AddRange(Sprachen.Ziele.Cast<object>().ToArray());
        eZweit.Items.AddRange(Sprachen.Ziele.Cast<object>().ToArray());

        eTippen = Haken("Beim Tippen automatisch übersetzen (nach kurzer Pause)");
        eAutostart = Haken("Mit Windows starten (nur im Tray)");

        var speichern = Knopf("Speichern", Farben.AkzentDunkel);
        speichern.FlatAppearance.BorderColor = Farben.Akzent;
        eGespeichert = Gedimmt("");

        spalte.Controls.AddRange(new Control[]
        {
            Abschnitt("Verbindung zum Local KI Manager"),
            Gedimmt("Auf dem PC 127.0.0.1, auf dem Notebook die IP des PCs. Port von llama-swap (Standard 9292)."),
            Reihe(Beschriftung("Server"), eServer, Beschriftung("Port"), ePort),
            Reihe(Beschriftung("API-Key"), eKey),
            Gedimmt("Den Key kopierst du im Manager: Tray → „API-Key in die Zwischenablage“."),
            Reihe(testen, eVerbindung),

            Abschnitt("Modell"),
            Gedimmt("Alle Modelle des Local KI Managers. Läuft das Modell noch nicht, lädt llama-swap es beim ersten Übersetzen.\n" +
                    "Empfohlen: TranslateGemma (CPU, Grafikkarte bleibt frei). GPU-Modelle verdrängen Strata/ComfyUI."),
            Reihe(eModell, neuLaden),
            Reihe(Beschriftung("Prompt-Format"), eFormat),
            eFormatHinweis,

            Abschnitt("Sprachen"),
            Gedimmt("Ist der Text schon in der Zielsprache, wird in die jeweils andere dieser beiden übersetzt."),
            Reihe(Beschriftung("Hauptsprache"), eHaupt, Beschriftung("Zweitsprache"), eZweit),

            Abschnitt("Allgemein"),
            eTippen,
            eAutostart,

            Reihe(speichern, eGespeichert),
        });
        spalte.Controls[^1].Margin = new Padding(0, S(22), 0, 0);
        seiteEinst.Controls.Add(spalte);

        testen.Click += async (_, _) =>
        {
            Uebernehmen(speichern: false);
            eVerbindung.Text = "Prüfe …";
            eVerbindung.ForeColor = Farben.Gedimmt;
            await ModelleLadenAsync();
        };
        neuLaden.Click += async (_, _) => await ModelleLadenAsync();
        eModell.TextChanged += (_, _) => FormatHinweis();
        eFormat.SelectedIndexChanged += (_, _) => FormatHinweis();
        speichern.Click += (_, _) => Uebernehmen(speichern: true);
    }

    /// <summary>Felder mit den gespeicherten Werten füllen (beim Öffnen des Reiters).</summary>
    private void EinstellungenFuellen()
    {
        eServer.Text = einst.Server;
        ePort.Value = Math.Clamp(einst.SwapPort, 1, 65535);
        eKey.Text = einst.KeyVerschluesselt != null ? einst.Key : "";
        ModellAuswahlFuellen();
        eFormat.SelectedIndex = (int)einst.Format;
        eHaupt.SelectedItem = Sprachen.Ziel(einst.Hauptsprache);
        eZweit.SelectedItem = Sprachen.Ziel(einst.Zweitsprache);
        eTippen.Checked = einst.BeimTippenUebersetzen;
        eAutostart.Checked = Autostart.Aktiv;
        eGespeichert.Text = "";
        FormatHinweis();
    }

    private void ModellAuswahlFuellen()
    {
        string aktuell = eModell.SelectedItem is ModellInfo m ? m.Id : (eModell.Text.Length > 0 ? ModellId(eModell.Text) : einst.Modell);
        eModell.BeginUpdate();
        eModell.Items.Clear();
        eModell.Items.AddRange(modelle.Cast<object>().ToArray());
        eModell.EndUpdate();
        ModellInfo? treffer = modelle.FirstOrDefault(x => x.Id == aktuell);
        if (treffer != null) eModell.SelectedItem = treffer;
        else eModell.Text = aktuell;
    }

    /// <summary>ID aus Auswahl oder freier Eingabe („Name  (id)“ → id).</summary>
    private string ModellId(string text)
    {
        if (modelle.FirstOrDefault(x => x.ToString() == text) is ModellInfo m) return m.Id;
        return text.Trim();
    }

    private void FormatHinweis()
    {
        string id = eModell.SelectedItem is ModellInfo m ? m.Id : ModellId(eModell.Text);
        PromptFormat f = Uebersetzer.FormatFuer(id, (PromptFormat)Math.Max(0, eFormat.SelectedIndex));
        eFormatHinweis.Text = f == PromptFormat.TranslateGemma
            ? "→ TranslateGemma-Vorlage (Quell- und Zielsprache stehen im Prompt)."
            : "→ Chat-Modell: Anweisung „übersetze nur“, Denkmodus wird abgeschaltet.";
    }

    private void Uebernehmen(bool speichern)
    {
        einst.Server = eServer.Text.Trim().Length > 0 ? eServer.Text.Trim() : "127.0.0.1";
        einst.SwapPort = (int)ePort.Value;
        einst.Key = eKey.Text;
        llm.Einstellen(einst.SwapBasis, einst.Key);
        if (!speichern) return;

        string id = eModell.SelectedItem is ModellInfo m ? m.Id : ModellId(eModell.Text);
        if (id.Length > 0) einst.Modell = id;
        einst.Format = (PromptFormat)Math.Max(0, eFormat.SelectedIndex);
        if (eHaupt.SelectedItem is Sprache h) einst.Hauptsprache = h.Code;
        if (eZweit.SelectedItem is Sprache z) einst.Zweitsprache = z.Code;
        einst.BeimTippenUebersetzen = eTippen.Checked;
        einst.Speichern();
        string hinweis = "Gespeichert.";
        try { if (eAutostart.Checked != Autostart.Aktiv) Autostart.Setzen(eAutostart.Checked); }
        catch (Exception ex) { hinweis = "Gespeichert, Autostart aber nicht: " + ex.Message; }
        if (einst.Hauptsprache == einst.Zweitsprache) hinweis += " Haupt- und Zweitsprache sind gleich.";
        eGespeichert.Text = hinweis;
        eGespeichert.ForeColor = hinweis == "Gespeichert." ? Farben.Gruen : Farben.Gelb;
        ModellAnzeigen();
        EinstellungenGeaendert?.Invoke();
    }

    // ================================================================ Bausteine

    private void ReiterZeigen(bool einstellungen)
    {
        if (einstellungen && !seiteEinst.Visible) EinstellungenFuellen();
        seiteEinst.Visible = einstellungen;
        seiteText.Visible = !einstellungen;
        foreach (var (b, an) in new[] { (reiterText, !einstellungen), (reiterEinst, einstellungen) })
        {
            b.BackColor = an ? Farben.AkzentDunkel : Farben.Flaeche;
            b.FlatAppearance.BorderColor = an ? Farben.Akzent : Farben.Linie;
        }
    }

    private int S(int px) => (int)Math.Round(px * DeviceDpi / 96f);

    private FlowLayoutPanel Reihe(params Control[] c)
    {
        var z = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, Margin = new Padding(0, S(6), 0, 0) };
        for (int i = 0; i < c.Length; i++)
            if (c[i] is not Label) c[i].Margin = new Padding(i == 0 ? 0 : S(8), 0, 0, 0);
        z.Controls.AddRange(c);
        return z;
    }

    private Label Abschnitt(string t) => new()
    {
        Text = t, AutoSize = true, Font = new Font("Segoe UI Semibold", 11.5f), ForeColor = Farben.Akzent, Margin = new Padding(0, S(18), 0, S(2)),
    };

    private static Label Gedimmt(string t) => new() { Text = t, AutoSize = true, ForeColor = Farben.Gedimmt, Margin = new Padding(0, 6, 8, 0) };

    private Label Beschriftung(string t) => new() { Text = t, AutoSize = true, ForeColor = Farben.Text, Margin = new Padding(S(8), S(5), 0, 0) };

    private static TextBox Eingabe(string hinweis, int breite) => new()
    {
        PlaceholderText = hinweis, Width = breite, BackColor = Farben.Flaeche, ForeColor = Farben.Text, BorderStyle = BorderStyle.FixedSingle,
    };

    private static TextBox Textfeld(bool nurLesen)
    {
        var t = new TextBox
        {
            Multiline = true, ScrollBars = ScrollBars.Vertical, AcceptsReturn = true, WordWrap = true, ReadOnly = nurLesen,
            BackColor = Farben.Flaeche, ForeColor = Farben.Text, BorderStyle = BorderStyle.FixedSingle, Font = new Font("Segoe UI", 11f),
        };
        Dwm.DunkleLeisten(t);
        return t;
    }

    private static ComboBox Auswahl(int breite, params string[] eintraege)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = breite, BackColor = Farben.Flaeche, ForeColor = Farben.Text, FlatStyle = FlatStyle.Flat };
        c.Items.AddRange(eintraege);
        if (eintraege.Length > 0) c.SelectedIndex = 0;
        return c;
    }

    private static CheckBox Haken(string text) => new() { Text = text, AutoSize = true, ForeColor = Farben.Text, Margin = new Padding(0, 6, 0, 0) };

    private static Button Knopf(string text, Color farbe)
    {
        var b = new Button
        {
            Text = text, AutoSize = true, Padding = new Padding(10, 3, 10, 3),
            FlatStyle = FlatStyle.Flat, BackColor = farbe, ForeColor = Farben.Text, Cursor = Cursors.Hand,
        };
        b.FlatAppearance.BorderColor = Farben.Linie;
        return b;
    }
}
