using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;

namespace LokalKI.Tray;

/// <summary>
/// Bilder &amp; Rezepte (ComfyUI) verwalten – drei Reiter in einem Fenster:
///   Rezepte  – Modelldateien je Rezept (fehlende laden), ein-/ausschalten, Standard im Bereich, Sampler-Werte anpassen
///   Modelle  – alle Dateien unter ComfyUI\models: wer sie nutzt, Quelle/Lizenz, laden, prüfen, löschen; neue per Adresse/Datei
///   Figuren  – Charakter-LoRAs: Namen, Auslösewörter, Stärke, Outfits; neue LoRA einrichten
/// Eigene Rezept-Anpassungen stehen in ComfyUI-MCP\recipes.local.json; nach Änderungen startet der Bild-MCP neu.
/// </summary>
internal sealed class BilderFenster : FensterBasis
{
    private enum Ansicht { Rezepte, Modelle, Figuren, Extras }

    private abstract class Punkt { }
    private sealed class Kopf : Punkt { public string Text = ""; }
    private sealed class RezeptPunkt : Punkt { public BvRezept R = null!; }
    private sealed class DateiPunkt : Punkt { public BvDatei D = null!; }
    private sealed class FigurPunkt : Punkt { public BvFigur F = null!; }
    private sealed class ExtraPunkt : Punkt { public BvExtra X = null!; }

    /// <summary>Ein Eintrag der Lade-Warteschlange (Download, Verschieben, Prüfen).</summary>
    private sealed record Auftrag(string Text, Func<IProgress<(long Gelesen, long Gesamt)>, CancellationToken, Task> Arbeit, bool Neu = true);

    private readonly Action bildMcpNeuStarten;
    private BvDaten daten = new();
    private Ansicht ansicht = Ansicht.Rezepte;

    // links
    private readonly Button[] reiter = new Button[4];
    private readonly TextBox filter;
    private readonly ListBox liste;
    private readonly Button linksA, linksB;
    private readonly Label kopfInfo;
    private readonly Panel rechts;

    // Rezept
    private readonly TableLayoutPanel rezeptPanel;
    private readonly Label rTitel, rUnter, rWofuer, rDateienInfo, rStatus, rFehltZusatz;
    private readonly FlowLayoutPanel rChips;
    private readonly TextBox rHinweis;
    private readonly ListBox rDateien;
    private readonly Button rFehlendeLaden, rSpeichern, rVerwerfen, rOrdner, rRezeptwerte, rKopieren, rEntfernen, rStilDazu;
    private readonly FlowLayoutPanel rStile;
    private readonly ComboBox rStilNeu, rStandardStil;
    private readonly Label rStilHinweis, rStileRezept;
    private List<(string Name, string Extra)> eigeneStile = new();
    private readonly CheckBox rAn, rStandard;
    private readonly TableLayoutPanel rSampler;
    private readonly List<(BvSampler S, string Feld, Control C)> samplerFelder = new();

    // Datei
    private readonly TableLayoutPanel dateiPanel;
    private readonly Label dTitel, dUnter, dQuelle, dStatus;
    private readonly FlowLayoutPanel dChips;
    private readonly ListBox dNutzer;
    private readonly LinkLabel dSeite;
    private readonly Button dLaden, dPruefen, dExplorer, dLoeschen;

    // Figur
    private readonly TableLayoutPanel figurPanel;
    private readonly Label fTitel, fUnter, fStatus;
    private readonly TextBox fAnzeige, fAliase, fBeschreibung, fOutfits;
    private readonly CheckBox fErwachsen;
    private readonly FlowLayoutPanel fLoras;
    private readonly PictureBox fBild;
    private readonly Button fSpeichern, fVerwerfen, fOrdner, fEntfernen;
    private readonly List<(BvLora L, NumericUpDown Staerke, TextBox Trigger, TextBox Quelle)> loraFelder = new();

    // Extra
    private readonly TableLayoutPanel extraPanel;
    private readonly Label xTitel, xUnter, xStatus;
    private readonly TextBox xAnzeige, xBeschreibung, xTags;
    private readonly ComboBox xArt;
    private readonly FlowLayoutPanel xLoras;
    private readonly Button xSpeichern, xVerwerfen, xOrdner, xEntfernen;
    private readonly List<(BvLora L, NumericUpDown Staerke, TextBox Trigger, TextBox Quelle)> extraFelder = new();

    // Lade-Leiste
    private readonly Panel ladeLeiste;
    private readonly Label ladeText;
    private readonly ProgressBar ladeBalken;
    private readonly Button ladeStopp;
    private readonly Queue<Auftrag> warteschlange = new();
    private CancellationTokenSource? laeuft;

    private Punkt? aktuell;
    private bool geaendert, fuellt, wechselt;
    private int letzteAuswahl = -1;

    public BilderFenster(Icon icon, Action bildMcpNeuStarten) : base("Local KI Manager – Bilder & Rezepte (ComfyUI)", icon)
    {
        this.bildMcpNeuStarten = bildMcpNeuStarten;
        Rectangle arbeit = Screen.FromPoint(Cursor.Position).WorkingArea;
        Size = new Size(Math.Min(S(1400), arbeit.Width), Math.Min(S(900), arbeit.Height));
        MinimumSize = new Size(Math.Min(S(1180), arbeit.Width), Math.Min(S(740), arbeit.Height));
        var tipps = new ToolTip();

        // ---------------- oben
        var oben = new Panel { Dock = DockStyle.Top, Height = S(48), Padding = new Padding(S(16), S(10), S(16), 0) };
        kopfInfo = new Label { Dock = DockStyle.Right, AutoSize = true, ForeColor = Farben.Gedimmt, Padding = new Padding(0, S(4), 0, 0) };
        oben.Controls.Add(new Label { Text = "Bilder & Rezepte", UseMnemonic = false, Dock = DockStyle.Left, AutoSize = true, Font = new Font("Segoe UI Semibold", 14f) });
        oben.Controls.Add(kopfInfo);

        // ---------------- links: Reiter, Suche, Liste, zwei Knöpfe
        var links = new Panel { Dock = DockStyle.Left, Width = S(380), Padding = new Padding(S(12), S(4), S(6), S(12)) };
        var reiterLeiste = new TableLayoutPanel { Dock = DockStyle.Top, Height = S(46), ColumnCount = 3, RowCount = 1, Padding = new Padding(0, 0, 0, S(8)) };
        string[] namen = { "Rezepte", "Modelle", "Figuren", "Extras" };
        reiterLeiste.ColumnCount = 4;
        for (int i = 0; i < 4; i++)
        {
            reiterLeiste.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
            var b = Knopf(namen[i], Farben.Flaeche);
            b.AutoSize = false;
            b.Dock = DockStyle.Fill;
            b.Margin = new Padding(i == 0 ? 0 : S(3), 0, i == 3 ? 0 : S(3), 0);
            b.Padding = Padding.Empty;
            int nr = i;
            b.Click += (_, _) => AnsichtWechseln((Ansicht)nr);
            reiter[i] = b;
            reiterLeiste.Controls.Add(b, i, 0);
        }
        filter = Eingabe("Suchen …", S(100));
        filter.Dock = DockStyle.Top;
        var filterRand = new Panel { Dock = DockStyle.Top, Height = filter.PreferredHeight + S(8), Padding = new Padding(0, 0, 0, S(8)) };
        filterRand.Controls.Add(filter);
        liste = new ListBox
        {
            Dock = DockStyle.Fill, DrawMode = DrawMode.OwnerDrawVariable, BackColor = Farben.Flaeche, ForeColor = Farben.Text,
            BorderStyle = BorderStyle.None, IntegralHeight = false,
        };
        var linksKnoepfe = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = S(46), ColumnCount = 2, RowCount = 1, Padding = new Padding(0, S(8), 0, 0) };
        linksKnoepfe.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        linksKnoepfe.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        linksA = Knopf("", Farben.AkzentDunkel);
        linksB = Knopf("", Farben.Flaeche);
        foreach (Button b in new[] { linksA, linksB }) { b.AutoSize = false; b.Dock = DockStyle.Fill; }
        linksA.Margin = new Padding(0, 0, S(4), 0);
        linksB.Margin = new Padding(S(4), 0, 0, 0);
        linksKnoepfe.Controls.Add(linksA, 0, 0);
        linksKnoepfe.Controls.Add(linksB, 1, 0);
        links.Controls.Add(liste);
        links.Controls.Add(filterRand);
        links.Controls.Add(reiterLeiste);
        links.Controls.Add(linksKnoepfe);

        rechts = new Panel { Dock = DockStyle.Fill, Padding = new Padding(S(10), S(4), S(14), S(12)) };

        // ================= Rezept =================
        rTitel = Titel();
        rUnter = Gedimmt("");
        rChips = Chips();
        rWofuer = new Label { AutoSize = true, ForeColor = Farben.Text, Margin = new Padding(0, S(2), 0, 0) };
        rFehltZusatz = new Label { AutoSize = true, ForeColor = Farben.Rot, Margin = new Padding(0, S(4), 0, 0), Visible = false };
        var rKopf = Spalte();
        rKopf.Controls.AddRange(new Control[] { rTitel, rUnter, rChips, rWofuer, rFehltZusatz });

        rDateien = new ListBox
        {
            Dock = DockStyle.Fill, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = S(46), BackColor = Farben.Flaeche, ForeColor = Farben.Text,
            BorderStyle = BorderStyle.None, IntegralHeight = false, Margin = new Padding(0, S(4), 0, 0),
        };
        tipps.SetToolTip(rDateien, "Doppelklick: Datei im Reiter „Modelle“ zeigen");
        rDateienInfo = Gedimmt("");
        rFehlendeLaden = Knopf("Fehlende laden", Farben.AkzentDunkel);
        rStile = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, S(4), 0, 0) };
        rStilNeu = Auswahl(S(210));
        rStilNeu.DropDownWidth = S(360);
        rStilDazu = Knopf("+ Stil", Farben.Flaeche);
        tipps.SetToolTip(rStilDazu, "Stil-Extra (LoRA) diesem Rezept hinzufügen – die KI kann ihn dann mit dem Parameter stil wählen");
        rStandardStil = Auswahl(S(210));
        tipps.SetToolTip(rStandardStil, "Dieser Stil wird immer genommen, wenn im Chat kein anderer genannt wird");
        rStilHinweis = Gedimmt("");
        rStileRezept = Gedimmt("");
        var rStilBlock = Spalte();
        rStilBlock.Controls.AddRange(new Control[]
        {
            Abschnitt("Stile"), rStileRezept, rStile, Zeile(rStilNeu, rStilDazu),
            Zeile(new Label { Text = "Standard-Stil", AutoSize = true, ForeColor = Farben.Gedimmt, Margin = new Padding(0, S(5), S(8), 0) }, rStandardStil),
            rStilHinweis,
        });
        var rLinks = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Margin = new Padding(0, 0, S(18), 0) };
        rLinks.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rLinks.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        rLinks.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rLinks.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rLinks.Controls.Add(Abschnitt("Modelldateien"), 0, 0);
        rLinks.Controls.Add(rDateien, 0, 1);
        rLinks.Controls.Add(Zeile(rDateienInfo, rFehlendeLaden), 0, 2);
        rLinks.Controls.Add(rStilBlock, 0, 3);

        rAn = Haken("Eingeschaltet – der Bild-MCP bietet das Rezept an");
        rStandard = Haken("Standard im Bereich");
        tipps.SetToolTip(rStandard, "Wird genommen, wenn im Chat kein Rezept genannt ist. Die anderen Rezepte des Bereichs verlieren dann den Standard.");
        rSampler = new TableLayoutPanel { AutoSize = true, ColumnCount = 6, Margin = new Padding(0, S(4), 0, 0) };
        for (int c = 0; c < 6; c++) rSampler.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        rRezeptwerte = Knopf("Werte aus dem Rezept", Farben.Flaeche);
        tipps.SetToolTip(rRezeptwerte, "Eigene Sampler-Werte verwerfen (gilt nach dem Speichern)");
        var rOben = Spalte();
        rOben.Controls.AddRange(new Control[]
        {
            Abschnitt("Einstellungen"), rAn, rStandard,
            Abschnitt("Sampler"), Gedimmt("Gelb = eigener Wert statt Rezeptwert. Mehr Schritte = genauer, aber langsamer."),
            rSampler, Zeile(rRezeptwerte),
        });
        rHinweis = new TextBox
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, BorderStyle = BorderStyle.None,
            BackColor = Farben.Flaeche, ForeColor = Farben.Text, Margin = new Padding(0, S(4), 0, 0), MinimumSize = new Size(0, S(60)),
        };
        tipps.SetToolTip(rHinweis, "So schreibt die KI im Chat den Prompt für dieses Rezept (steht in recipe.json, Feld prompt_hint)");
        var rRechts = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = new Padding(0) };
        rRechts.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rRechts.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rRechts.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        rRechts.Controls.Add(rOben, 0, 0);
        rRechts.Controls.Add(Abschnitt("Prompt-Hinweis für die KI"), 0, 1);
        rRechts.Controls.Add(rHinweis, 0, 2);

        var rMitte = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        rMitte.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));
        rMitte.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));
        rMitte.Controls.Add(rLinks, 0, 0);
        rMitte.Controls.Add(rRechts, 1, 0);

        rSpeichern = Knopf("Speichern", Farben.AkzentDunkel);
        rVerwerfen = Knopf("Verwerfen", Farben.Flaeche);
        rOrdner = Knopf("Rezept-Ordner öffnen", Farben.Flaeche);
        rKopieren = Knopf("Kopieren …", Farben.Flaeche);
        tipps.SetToolTip(rKopieren, "Eigenes Rezept auf Basis von diesem anlegen (z. B. mit festem Stil oder anderen Sampler-Werten)");
        rEntfernen = Knopf("Entfernen …", Farben.Rot);
        rStatus = StatusLabel();
        rezeptPanel = Dreiteilig(rKopf, rMitte, Unten(rStatus, rSpeichern, rVerwerfen, rKopieren, rOrdner, rEntfernen));

        // ================= Datei =================
        dTitel = Titel();
        dUnter = Gedimmt("");
        dChips = Chips();
        var dKopf = Spalte();
        dKopf.Controls.AddRange(new Control[] { dTitel, dUnter, dChips });
        dNutzer = new ListBox
        {
            Dock = DockStyle.Fill, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = S(30), BackColor = Farben.Flaeche, ForeColor = Farben.Text,
            BorderStyle = BorderStyle.None, IntegralHeight = false, Margin = new Padding(0, S(4), 0, 0),
        };
        tipps.SetToolTip(dNutzer, "Doppelklick: Rezept bzw. Figur zeigen");
        dQuelle = new Label { AutoSize = true, ForeColor = Farben.Text, Margin = new Padding(0, S(4), 0, 0) };
        dSeite = Link("");
        var dLinks = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = new Padding(0, 0, S(24), 0) };
        dLinks.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        dLinks.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        dLinks.Controls.Add(Abschnitt("Genutzt von"), 0, 0);
        dLinks.Controls.Add(dNutzer, 0, 1);
        var dRechts = Spalte();
        dRechts.Controls.AddRange(new Control[] { Abschnitt("Quelle"), dQuelle, dSeite });
        var dMitte = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        dMitte.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
        dMitte.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
        dMitte.Controls.Add(dLinks, 0, 0);
        dMitte.Controls.Add(dRechts, 1, 0);
        dLaden = Knopf("Herunterladen", Farben.AkzentDunkel);
        dPruefen = Knopf("Prüfsumme prüfen", Farben.Flaeche);
        dExplorer = Knopf("Im Explorer zeigen", Farben.Flaeche);
        dLoeschen = Knopf("In den Papierkorb …", Farben.Rot);
        tipps.SetToolTip(dPruefen, "SHA256 der Datei mit der bekannten Prüfsumme vergleichen (findet beschädigte Downloads)");
        dStatus = StatusLabel();
        dateiPanel = Dreiteilig(dKopf, dMitte, Unten(dStatus, dLaden, dPruefen, dExplorer, dLoeschen));

        // ================= Figur =================
        fTitel = Titel();
        fUnter = Gedimmt("");
        var fKopf = Spalte();
        fKopf.Controls.AddRange(new Control[] { fTitel, fUnter });
        fAnzeige = Eingabe("Anzeigename", S(420));
        fAliase = Eingabe("weitere Namen, mit Komma getrennt", S(420));
        fErwachsen = Haken("eindeutig erwachsen");
        tipps.SetToolTip(fErwachsen, "Nur dann darf die Figur in NSFW-Rezepten vorkommen.");
        fBeschreibung = Mehrzeilig("Tags für Rezepte ohne passende LoRA, z. B. 1girl, short silver hair, green eyes", 2);
        fOutfits = Mehrzeilig("je Zeile:  name: tags   (standard: … wird automatisch gesetzt)", 4);
        var fTabelle = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Margin = new Padding(0, S(4), 0, 0) };
        fTabelle.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        fTabelle.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        int fr = 0;
        void FReihe(string t, Control c)
        {
            fTabelle.Controls.Add(new Label { Text = t, AutoSize = true, ForeColor = Farben.Gedimmt, Anchor = AnchorStyles.Left | AnchorStyles.Top, Margin = new Padding(0, S(6), S(14), S(3)) }, 0, fr);
            c.Margin = new Padding(0, S(3), 0, S(3));
            fTabelle.Controls.Add(c, 1, fr++);
        }
        FReihe("Anzeigename", fAnzeige);
        FReihe("Aliase", fAliase);
        FReihe("Alter", fErwachsen);
        FReihe("Beschreibung", fBeschreibung);
        FReihe("Outfits", fOutfits);
        fLoras = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
        var fLinks = Spalte();
        fLinks.Controls.AddRange(new Control[] { Abschnitt("Figur"), fTabelle, Abschnitt("LoRAs je Modell-Familie"), fLoras });
        fBild = new PictureBox { Size = new Size(S(300), S(300)), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Farben.Flaeche, Margin = new Padding(0, S(48), 0, 0) };
        var fMitte = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        fMitte.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        fMitte.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        fMitte.Controls.Add(fLinks, 0, 0);
        fMitte.Controls.Add(fBild, 1, 0);
        fLinks.Margin = new Padding(0, 0, S(28), 0);
        fSpeichern = Knopf("Speichern", Farben.AkzentDunkel);
        fVerwerfen = Knopf("Verwerfen", Farben.Flaeche);
        fOrdner = Knopf("Figur-Ordner öffnen", Farben.Flaeche);
        fEntfernen = Knopf("Entfernen …", Farben.Rot);
        fStatus = StatusLabel();
        figurPanel = Dreiteilig(fKopf, fMitte, Unten(fStatus, fSpeichern, fVerwerfen, fOrdner, fEntfernen));

        // ================= Extra =================
        xTitel = Titel();
        xUnter = Gedimmt("");
        var xKopf = Spalte();
        xKopf.Controls.AddRange(new Control[] { xTitel, xUnter });
        xAnzeige = Eingabe("Anzeigename", S(420));
        xArt = Auswahl(S(200));
        xBeschreibung = Mehrzeilig("Wofür? Hilft der KI beim Auswählen, z. B. „französisches Dienstmädchenkleid mit Rüschen“", 2);
        xTags = Eingabe("Tags für Familien ohne passende LoRA (leer = dann Fehlermeldung an die KI)", S(420));
        var xTabelle = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Margin = new Padding(0, S(4), 0, 0) };
        xTabelle.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        xTabelle.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        int xr = 0;
        void XReihe(string t, Control c)
        {
            xTabelle.Controls.Add(new Label { Text = t, AutoSize = true, ForeColor = Farben.Gedimmt, Anchor = AnchorStyles.Left | AnchorStyles.Top, Margin = new Padding(0, S(6), S(14), S(3)) }, 0, xr);
            c.Margin = new Padding(0, S(3), 0, S(3));
            xTabelle.Controls.Add(c, 1, xr++);
        }
        XReihe("Anzeigename", xAnzeige);
        XReihe("Art", xArt);
        XReihe("Beschreibung", xBeschreibung);
        XReihe("Ersatz-Tags", xTags);
        xLoras = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
        var xMitte = Spalte();
        xMitte.Controls.AddRange(new Control[]
        {
            Abschnitt("Extra"), xTabelle, Abschnitt("LoRAs je Modell-Familie"), xLoras,
            Gedimmt("Im Chat: Parameter extras (z. B. „extras: french_maid_dress“). Bei Figuren auch als Outfit: „maid: extra:french_maid_dress, white thighhighs“."),
        });
        xSpeichern = Knopf("Speichern", Farben.AkzentDunkel);
        xVerwerfen = Knopf("Verwerfen", Farben.Flaeche);
        xOrdner = Knopf("Extra-Ordner öffnen", Farben.Flaeche);
        xEntfernen = Knopf("Entfernen …", Farben.Rot);
        xStatus = StatusLabel();
        extraPanel = Dreiteilig(xKopf, xMitte, Unten(xStatus, xSpeichern, xVerwerfen, xOrdner, xEntfernen));

        // ================= Lade-Leiste (unten, nur während eines Auftrags) =================
        ladeLeiste = new Panel { Dock = DockStyle.Bottom, Height = S(44), Padding = new Padding(S(16), S(6), S(16), S(8)), Visible = false, BackColor = Farben.Flaeche };
        ladeText = new Label { Dock = DockStyle.Top, AutoSize = false, Height = S(20), ForeColor = Farben.Text };
        ladeBalken = new ProgressBar { Dock = DockStyle.Bottom, Height = S(8), Maximum = 1000, Style = ProgressBarStyle.Continuous };
        ladeStopp = Knopf("Abbrechen", Farben.Flaeche);
        ladeStopp.Dock = DockStyle.Right;
        ladeStopp.AutoSize = false;
        ladeStopp.Width = S(110);
        var ladeInnen = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 0, S(12), 0) };
        ladeInnen.Controls.Add(ladeText);
        ladeInnen.Controls.Add(ladeBalken);
        ladeLeiste.Controls.Add(ladeInnen);
        ladeLeiste.Controls.Add(ladeStopp);

        foreach (Control c in new Control[] { rezeptPanel, dateiPanel, figurPanel, extraPanel }) { c.Visible = false; rechts.Controls.Add(c); }
        Controls.Add(rechts);
        Controls.Add(links);
        Controls.Add(oben);
        Controls.Add(ladeLeiste);

        // ---------------- Ereignisse
        liste.MeasureItem += (_, e) => e.ItemHeight = e.Index >= 0 && e.Index < liste.Items.Count && liste.Items[e.Index] is Kopf ? S(34) : S(50);
        liste.DrawItem += ListeZeichnen;
        liste.SelectedIndexChanged += (_, _) => AuswahlGeaendert();
        filter.TextChanged += (_, _) => ListeFuellen();
        linksA.Click += async (_, _) => await LinksAAsync();
        linksB.Click += async (_, _) => await LinksBAsync();

        rDateien.DrawItem += RezeptDateiZeichnen;
        rDateien.DoubleClick += (_, _) => { if (rDateien.SelectedItem is BvDatei d) Springen(Ansicht.Modelle, d.Schluessel); };
        rFehlendeLaden.Click += (_, _) => { if (aktuell is RezeptPunkt rp) FehlendeLaden(daten.DateienVon(rp.R).Where(d => !d.Vorhanden)); };
        rAn.CheckedChanged += (_, _) => Geaendert();
        rStandard.CheckedChanged += (_, _) => Geaendert();
        rRezeptwerte.Click += (_, _) => SamplerRezeptwerte();
        rSpeichern.Click += async (_, _) => await RezeptSpeichernAsync();
        rVerwerfen.Click += (_, _) => { if (aktuell != null) Anzeigen(aktuell); };
        rOrdner.Click += (_, _) => { if (aktuell is RezeptPunkt rp) ImExplorer(rp.R.Ordner); };

        dNutzer.DrawItem += NutzerZeichnen;
        dNutzer.DoubleClick += (_, _) =>
        {
            if (dNutzer.SelectedItem is BvRezept r) Springen(Ansicht.Rezepte, r.Name);
            else if (dNutzer.SelectedItem is BvFigur f) Springen(Ansicht.Figuren, f.Name);
            else if (dNutzer.SelectedItem is BvExtra x) Springen(Ansicht.Extras, x.Name);
        };
        dSeite.LinkClicked += (_, _) => { if (dSeite.Tag is string u) Oeffnen(u); };
        dLaden.Click += (_, _) => { if (aktuell is DateiPunkt dp) FehlendeLaden(new[] { dp.D }); };
        dPruefen.Click += (_, _) => { if (aktuell is DateiPunkt dp) Pruefen(dp.D); };
        dExplorer.Click += (_, _) => { if (aktuell is DateiPunkt dp) ImExplorer(dp.D.Pfad); };
        dLoeschen.Click += async (_, _) => await DateiLoeschenAsync();

        foreach (Control c in new Control[] { fAnzeige, fAliase, fBeschreibung, fOutfits }) c.TextChanged += (_, _) => Geaendert();
        fErwachsen.CheckedChanged += (_, _) => Geaendert();
        fSpeichern.Click += async (_, _) => await FigurSpeichernAsync();
        fVerwerfen.Click += (_, _) => { if (aktuell != null) Anzeigen(aktuell); };
        fOrdner.Click += (_, _) => { if (aktuell is FigurPunkt fp) ImExplorer(fp.F.Ordner); };
        fEntfernen.Click += async (_, _) => await FigurEntfernenAsync();

        foreach (Control c in new Control[] { xAnzeige, xBeschreibung, xTags }) c.TextChanged += (_, _) => Geaendert();
        xArt.SelectedIndexChanged += (_, _) => Geaendert();
        xSpeichern.Click += async (_, _) => await ExtraSpeichernAsync();
        xVerwerfen.Click += (_, _) => { if (aktuell != null) Anzeigen(aktuell); };
        xOrdner.Click += (_, _) => { if (aktuell is ExtraPunkt xp) ImExplorer(xp.X.Ordner); };
        xEntfernen.Click += async (_, _) => await ExtraEntfernenAsync();

        rStilDazu.Click += (_, _) => StilHinzufuegen();
        rStandardStil.SelectedIndexChanged += (_, _) => Geaendert();
        rKopieren.Click += async (_, _) => await RezeptKopierenAsync();
        rEntfernen.Click += async (_, _) => await RezeptEntfernenAsync();

        ladeStopp.Click += (_, _) => { warteschlange.Clear(); laeuft?.Cancel(); };
        rechts.SizeChanged += (_, _) => BreitenAnpassen();
        Shown += async (_, _) => { AnsichtWechseln(ansicht, false); await NeuLadenAsync(); };
    }

    /// <summary>Gleich beim Öffnen einen Reiter zeigen (z. B. „Modelle“).</summary>
    public void StartAnsicht(string name)
    {
        if (Enum.TryParse(name, out Ansicht a)) ansicht = a;
    }

    // ================================================================== Aufbau-Helfer

    private Label Titel() => new() { AutoSize = true, Font = new Font("Segoe UI Semibold", 15f), Margin = new Padding(0) };
    private FlowLayoutPanel Chips() => new() { AutoSize = true, WrapContents = true, Margin = new Padding(0, S(8), 0, 0) };
    private Label StatusLabel() => new() { AutoSize = true, ForeColor = Farben.Gedimmt, Margin = new Padding(0, S(8), 0, 0) };
    private LinkLabel Link(string t) => new() { Text = t, AutoSize = true, LinkColor = Farben.Akzent, ActiveLinkColor = Farben.Text, Margin = new Padding(0, S(4), 0, 0) };
    private CheckBox Haken(string t) => new() { Text = t, AutoSize = true, ForeColor = Farben.Text, Margin = new Padding(0, S(6), 0, 0) };

    private TextBox Mehrzeilig(string hinweis, int zeilen)
    {
        var t = Eingabe(hinweis, S(420));
        t.Multiline = true;
        t.ScrollBars = ScrollBars.Vertical;
        t.Height = t.Font.Height * zeilen + S(10);
        return t;
    }

    private FlowLayoutPanel Unten(Label status, params Button[] knoepfe)
    {
        var z = Zeile(knoepfe);
        z.Margin = new Padding(0, S(10), 0, 0);
        var u = Spalte();
        u.Controls.AddRange(new Control[] { z, status });
        return u;
    }

    private static TableLayoutPanel Dreiteilig(Control kopf, Control mitte, Control unten)
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        t.Controls.Add(kopf, 0, 0);
        t.Controls.Add(mitte, 0, 1);
        t.Controls.Add(unten, 0, 2);
        return t;
    }

    /// <summary>"civitai.com/models/123 (…), Stärke …" → "https://civitai.com/models/123"; null, wenn keine Adresse drinsteht.</summary>
    private static string? CivitaiAdresse(string text)
    {
        var m = System.Text.RegularExpressions.Regex.Match(text, @"(?:https?://)?(?:www\.)?(civitai\.(?:com|green)/[^\s,;)]+|huggingface\.co/[^\s,;)]+)");
        return m.Success ? "https://" + m.Groups[1].Value : null;
    }

    private void BreitenAnpassen()
    {
        int w = Math.Max(S(300), rechts.ClientSize.Width - rechts.Padding.Horizontal - S(4));
        foreach (Control c in new Control[] { rChips, rWofuer, rFehltZusatz, rStatus, dChips, dStatus, fStatus })
            c.MaximumSize = new Size(w, 0);
        dQuelle.MaximumSize = new Size(Math.Max(S(250), w * 45 / 100 - S(10)), 0);
        int links = Math.Max(S(250), w * 38 / 100 - S(24));   // linke Spalte des Rezepts (38 %, Abstand rechts)
        rStile.MaximumSize = new Size(links, 0);
        rStileRezept.MaximumSize = new Size(links, 0);
        rStilHinweis.MaximumSize = new Size(links, 0);
    }

    private void Melden(Label l, string text, Color farbe)
    {
        l.Text = text;
        l.ForeColor = farbe;
    }

    // ================================================================== Laden & Liste

    private async Task NeuLadenAsync(string? auswahl = null)
    {
        auswahl ??= Schluessel(aktuell);
        kopfInfo.Text = "lese Rezepte und Modelle …";
        try { daten = await BildVerwaltung.LesenAsync(); }
        catch (Exception ex) { kopfInfo.Text = ex.Message; kopfInfo.ForeColor = Farben.Rot; return; }
        if (IsDisposed) return;
        long summe = daten.Dateien.Values.Where(d => d.Vorhanden).Sum(d => d.Groesse);
        int fehlt = daten.Fehlend.Count();
        kopfInfo.ForeColor = Farben.Gedimmt;
        kopfInfo.Text = $"{daten.Rezepte.Count} Rezepte ({daten.Rezepte.Count(r => r.Aus)} aus)  ·  {daten.Dateien.Values.Count(d => d.Vorhanden)} Modelle, {Gb(summe)}" +
                        (fehlt > 0 ? $"  ·  {fehlt} fehlen" : "") + $"  ·  {daten.Figuren.Count} Figuren";
        aktuell = null;
        geaendert = false;
        ListeFuellen(auswahl);
    }

    private static string? Schluessel(Punkt? p) => p switch
    {
        RezeptPunkt r => r.R.Name, DateiPunkt d => d.D.Schluessel, FigurPunkt f => f.F.Name, ExtraPunkt x => "x:" + x.X.Name, _ => null,
    };

    private void AnsichtWechseln(Ansicht a, bool fuellen = true)
    {
        if (fuellen && !VerwerfenOk()) return;
        ansicht = a;
        for (int i = 0; i < 4; i++)
        {
            reiter[i].BackColor = i == (int)a ? Farben.AkzentDunkel : Farben.Flaeche;
            reiter[i].FlatAppearance.BorderColor = i == (int)a ? Farben.Akzent : Farben.Linie;
        }
        (linksA.Text, linksB.Text) = a switch
        {
            Ansicht.Rezepte => ("Alle fehlenden laden", "Rezepte-Ordner"),
            Ansicht.Modelle => ("+ Von Adresse …", "+ Datei …"),
            Ansicht.Figuren => ("+ Von Civitai …", "+ LoRA-Datei …"),
            _ => ("+ Von Civitai …", "Extras-Ordner"),
        };
        filter.Text = "";
        geaendert = false;
        if (fuellen) ListeFuellen();
    }

    private void ListeFuellen(string? auswahl = null)
    {
        auswahl ??= Schluessel(aktuell);
        string f = filter.Text.Trim();
        bool Passt(params string?[] t) => f.Length == 0 || t.Any(x => x?.Contains(f, StringComparison.OrdinalIgnoreCase) == true);
        var punkte = new List<Punkt>();
        switch (ansicht)
        {
            case Ansicht.Rezepte:
                foreach (var g in daten.Rezepte.Where(r => Passt(r.Name, r.Titel, r.Modell, r.Bereich)).GroupBy(r => r.Bereich))
                {
                    punkte.Add(new Kopf { Text = $"{g.Key.ToUpperInvariant().Replace('_', ' ')}  ·  {g.Count()}" });
                    punkte.AddRange(g.OrderBy(r => r.Aus).ThenByDescending(r => r.Standard).ThenBy(r => r.Name).Select(r => new RezeptPunkt { R = r }));
                }
                linksA.Enabled = daten.Fehlend.Any(d => d.Url != null) && laeuft == null;
                break;
            case Ansicht.Modelle:
                foreach (var g in daten.Dateien.Values.Where(d => Passt(d.Datei, d.Ordner)).GroupBy(d => d.Ordner).OrderBy(g => g.Key))
                {
                    punkte.Add(new Kopf { Text = $"{g.Key.ToUpperInvariant()}  ·  {Gb(g.Where(d => d.Vorhanden).Sum(d => d.Groesse))}" });
                    punkte.AddRange(g.OrderBy(d => d.Vorhanden).ThenBy(d => d.Datei, StringComparer.OrdinalIgnoreCase).Select(d => new DateiPunkt { D = d }));
                }
                linksA.Enabled = laeuft == null;
                break;
            case Ansicht.Figuren:
                punkte.AddRange(daten.Figuren.Where(x => Passt(x.Name, x.Anzeige)).Select(x => new FigurPunkt { F = x }));
                linksA.Enabled = true;
                break;
            default:
                foreach (var g in daten.Extras.Where(x => Passt(x.Name, x.Anzeige, x.Art)).GroupBy(x => x.Art).OrderBy(g => g.Key))
                {
                    punkte.Add(new Kopf { Text = $"{(daten.ExtraArten.GetValueOrDefault(g.Key) ?? g.Key).ToUpperInvariant()}  ·  {g.Count()}" });
                    punkte.AddRange(g.OrderBy(x => x.Anzeige).Select(x => new ExtraPunkt { X = x }));
                }
                linksA.Enabled = true;
                break;
        }
        wechselt = true;
        liste.BeginUpdate();
        liste.Items.Clear();
        foreach (Punkt p in punkte) liste.Items.Add(p);
        liste.EndUpdate();
        int i = punkte.FindIndex(p => Schluessel(p) == auswahl);
        if (i < 0) i = punkte.FindIndex(p => p is not Kopf);
        letzteAuswahl = -1;
        wechselt = false;
        if (i >= 0) liste.SelectedIndex = i;
        else { aktuell = null; foreach (Control c in new Control[] { rezeptPanel, dateiPanel, figurPanel, extraPanel }) c.Visible = false; }
    }

    private void Springen(Ansicht a, string schluessel)
    {
        if (!VerwerfenOk()) return;
        geaendert = false;
        AnsichtWechseln(a, false);
        ListeFuellen(schluessel);
    }

    private bool VerwerfenOk() =>
        !geaendert || MessageBox.Show(this, "Die Änderungen sind noch nicht gespeichert. Verwerfen?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;

    private void AuswahlGeaendert()
    {
        if (wechselt) return;
        int i = liste.SelectedIndex;
        if (i < 0 || i >= liste.Items.Count) return;
        if (liste.Items[i] is Kopf || (i != letzteAuswahl && !VerwerfenOk()))
        {
            wechselt = true;
            liste.SelectedIndex = letzteAuswahl >= 0 && letzteAuswahl < liste.Items.Count ? letzteAuswahl : -1;
            wechselt = false;
            return;
        }
        letzteAuswahl = i;
        Anzeigen((Punkt)liste.Items[i]);
    }

    private void ListeZeichnen(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= liste.Items.Count) return;
        object item = liste.Items[e.Index];
        if (item is Kopf k) { KopfZeichnen(e, k.Text); return; }
        bool gewaehlt = (e.State & DrawItemState.Selected) != 0;
        switch (item)
        {
            case RezeptPunkt { R: var r }:
            {
                int fehlt = daten.DateienVon(r).Count(d => !d.Vorhanden) + r.ZusatzFehlt.Count;
                bool angepasst = r.Sampler.Any(s => s.Lokal.Count > 0);
                string z2 = $"{r.Name}" + (angepasst ? "  ·  angepasst" : "") + (r.Nsfw ? "  ·  NSFW" : "");
                string rechts = r.Aus ? "aus" : fehlt > 0 ? $"fehlt {fehlt}" : r.Standard ? "★ Standard" : "";
                Color farbe = r.Aus ? Farben.Gedimmt : fehlt > 0 ? Farben.Rot : Farben.Gelb;
                EintragZeichnen(e, gewaehlt, r.Titel.Length > 0 ? r.Titel : r.Name, z2, rechts, farbe, fehlt > 0 && !r.Aus ? Farben.Rot : Color.Empty);
                break;
            }
            case DateiPunkt { D: var d }:
            {
                string nutzung = !d.Vorhanden ? (d.Url != null ? "fehlt – Quelle bekannt" : "fehlt – keine Quelle")
                               : d.Intern ? "ComfyUI intern"
                               : d.Rezepte.Count > 0 ? $"{d.Rezepte.Count} Rezept{(d.Rezepte.Count == 1 ? "" : "e")}" + (d.Figuren.Count > 0 ? $" · Figur {string.Join(", ", d.Figuren)}" : "")
                               : d.Figuren.Count > 0 ? "Figur " + string.Join(", ", d.Figuren)
                               : d.Extras.Count > 0 ? "Extra " + string.Join(", ", d.Extras) : "ungenutzt";
                string unter = d.Datei.Contains('/') ? d.Datei[..d.Datei.LastIndexOf('/')] + "/  ·  " : "";
                Color punkt = !d.Vorhanden ? Farben.Rot : !d.Genutzt && !d.Intern ? Farben.Gelb : Color.Empty;
                EintragZeichnen(e, gewaehlt, d.Name, unter + nutzung, d.Groesse > 0 ? Gb(d.Groesse) : "", d.Vorhanden ? Farben.Gedimmt : Farben.Rot, punkt);
                break;
            }
            case FigurPunkt { F: var f }:
            {
                bool fehlt = f.Loras.Any(l => !l.Vorhanden);
                string z2 = f.Loras.Count == 0 ? "keine LoRA – nur Beschreibung" : string.Join(", ", f.Loras.Select(l => l.Familie)) + (fehlt ? "  ·  LoRA fehlt" : "");
                EintragZeichnen(e, gewaehlt, f.Anzeige, z2, f.Name, Farben.Gedimmt, fehlt ? Farben.Rot : Color.Empty);
                break;
            }
            case ExtraPunkt { X: var x }:
            {
                bool fehlt = x.Loras.Any(l => !l.Vorhanden);
                string z2 = x.Loras.Count == 0 ? "keine LoRA" : string.Join(", ", x.Loras.Select(l => l.Familie)) + (fehlt ? "  ·  LoRA fehlt" : "");
                EintragZeichnen(e, gewaehlt, x.Anzeige, z2, x.Name, Farben.Gedimmt, fehlt ? Farben.Rot : Color.Empty);
                break;
            }
        }
    }

    // ================================================================== Anzeigen

    private void Anzeigen(Punkt p)
    {
        aktuell = p;
        fuellt = true;
        try
        {
            rezeptPanel.Visible = p is RezeptPunkt;
            dateiPanel.Visible = p is DateiPunkt;
            figurPanel.Visible = p is FigurPunkt;
            extraPanel.Visible = p is ExtraPunkt;
            switch (p)
            {
                case RezeptPunkt rp: RezeptAnzeigen(rp.R); break;
                case DateiPunkt dp: DateiAnzeigen(dp.D); break;
                case FigurPunkt fp: FigurAnzeigen(fp.F); break;
                case ExtraPunkt xp: ExtraAnzeigen(xp.X); break;
            }
        }
        finally { fuellt = false; }
        geaendert = false;
        rSpeichern.Enabled = rVerwerfen.Enabled = fSpeichern.Enabled = fVerwerfen.Enabled = xSpeichern.Enabled = xVerwerfen.Enabled = false;
        BreitenAnpassen();
        MarkierungAufheben(rechts);
    }

    private void Geaendert()
    {
        if (fuellt) return;
        geaendert = true;
        rSpeichern.Enabled = rVerwerfen.Enabled = fSpeichern.Enabled = fVerwerfen.Enabled = xSpeichern.Enabled = xVerwerfen.Enabled = true;
    }

    // ---------------------------------------------------------------- Rezept

    private void RezeptAnzeigen(BvRezept r)
    {
        rTitel.Text = r.Titel.Length > 0 ? r.Titel : r.Name;
        rUnter.Text = $"{r.Name}  ·  Bereich {r.Bereich}";
        rChips.Controls.Clear();
        rChips.Controls.Add(Chip(r.Familie, Farben.Text, "Modell-Familie"));
        rChips.Controls.Add(Chip("Stufe " + (r.Stufe == "fast" ? "schnell" : r.Stufe),Farben.Text, r.Stufe == "high" ? "2K bis 8K, dauert länger" : null));
        rChips.Controls.Add(r.Status == "tested" ? Chip("getestet ✓", Farben.Gruen) : Chip(r.Status switch { "" or "untested" => "ungetestet", "planned" => "geplant", var s => s }, Farben.Gedimmt));
        if (r.Eingabebild) rChips.Controls.Add(Chip("braucht Eingabebild", Farben.Blau));
        if (r.Nsfw) rChips.Controls.Add(Chip("NSFW", Farben.Rot, "Nur über das Werkzeug bild_nsfw und nur mit erwachsenen Figuren"));
        if (r.Standard) rChips.Controls.Add(Chip("★ Standard", Farben.Gelb, "Wird genommen, wenn im Chat kein Rezept genannt ist"));
        if (r.Aus) rChips.Controls.Add(Chip("ausgeschaltet", Farben.Gedimmt));
        if (r.Stile.Count > 0) rChips.Controls.Add(Chip("Stile: " + string.Join(", ", r.Stile), Farben.Gedimmt));
        rWofuer.Text = r.Wofuer;
        rHinweis.Text = r.PromptHinweis.Length > 0 ? r.PromptHinweis.Replace("\n", "\r\n") : "– kein Hinweis im Steckbrief –";
        rFehltZusatz.Visible = r.ZusatzFehlt.Count > 0;
        rFehltZusatz.Text = "Es fehlen ComfyUI-Zusatzknoten: " + string.Join(", ", r.ZusatzFehlt) + " (Local KI Manager verknüpft eigene Knoten beim Start; andere über den ComfyUI-Manager installieren).";

        rDateien.Items.Clear();
        List<BvDatei> dateien = daten.DateienVon(r).ToList();
        foreach (BvDatei d in dateien) rDateien.Items.Add(d);
        List<BvDatei> fehlt = dateien.Where(d => !d.Vorhanden).ToList();
        rDateienInfo.Text = $"zusammen {Gb(dateien.Sum(d => d.Groesse))}" + (fehlt.Count > 0 ? $"  ·  es fehlen {fehlt.Count} ({Gb(fehlt.Sum(d => d.Groesse))})" : "  ·  alles da");
        rDateienInfo.ForeColor = fehlt.Count > 0 ? Farben.Rot : Farben.Gedimmt;
        rFehlendeLaden.Visible = fehlt.Count > 0;
        rFehlendeLaden.Enabled = fehlt.Any(d => d.Url != null) && laeuft == null;

        rAn.Checked = !r.Aus;
        rStandard.Text = $"Standard im Bereich „{r.Bereich}“";
        rStandard.Checked = r.Standard;
        SamplerAufbauen(r);
        eigeneStile = r.EigeneStile.Select(n => (n, n)).ToList();
        StileAufbauen(r);
        rStandardStil.SelectedIndex = r.StandardStil == r.StandardStilRezept ? 0
            : r.StandardStil.Length == 0 ? 1 : Math.Max(0, rStandardStil.Items.IndexOf(r.StandardStil));
        rEntfernen.Visible = r.Eigen;
        Melden(rStatus, "", Farben.Gedimmt);
    }

    private void SamplerAufbauen(BvRezept r)
    {
        rSampler.SuspendLayout();
        rSampler.Controls.Clear();
        rSampler.RowStyles.Clear();
        samplerFelder.Clear();
        string[] spalten = { "Knoten", "Schritte", "CFG", "Sampler", "Scheduler", "Denoise" };
        for (int c = 0; c < spalten.Length; c++)
            rSampler.Controls.Add(new Label { Text = spalten[c], AutoSize = true, ForeColor = Farben.Gedimmt, Margin = new Padding(0, 0, S(6), S(2)) }, c, 0);
        bool mehrereWf = r.Sampler.Select(s => s.Workflow).Distinct().Count() > 1;
        int zeile = 1;
        foreach (BvSampler s in r.Sampler)
        {
            // Haupt-Workflow ohne Vorsilbe, Varianten (workflow_photo.json) mit "photo: "
            string name = (mehrereWf && s.Workflow != "workflow.json" ? Path.GetFileNameWithoutExtension(s.Workflow).Replace("workflow_", "") + ": " : "") + Kurz(s.Typ) + " " + s.Id;
            var l = new Label { Text = name, AutoSize = true, ForeColor = Farben.Text, Anchor = AnchorStyles.Left, Margin = new Padding(0, S(3), S(10), S(3)) };
            new ToolTip().SetToolTip(l, $"{s.Typ} (Knoten {s.Id} in {s.Workflow})");
            rSampler.Controls.Add(l, 0, zeile);
            int spalte = 1;
            foreach (string feld in new[] { "steps", "cfg", "sampler_name", "scheduler", "denoise" })
            {
                if (s.Werte.TryGetValue(feld, out object? original))
                {
                    object wert = s.Lokal.GetValueOrDefault(feld) ?? original;
                    Control c = Feld(feld, wert);
                    c.Anchor = AnchorStyles.Left;
                    c.Margin = new Padding(0, S(2), S(6), S(2));
                    Markieren(c, s, feld);
                    if (c is NumericUpDown n) n.ValueChanged += (_, _) => { Markieren(c, s, feld); Geaendert(); };
                    else c.TextChanged += (_, _) => { Markieren(c, s, feld); Geaendert(); };
                    rSampler.Controls.Add(c, spalte, zeile);
                    samplerFelder.Add((s, feld, c));
                }
                spalte++;
            }
            zeile++;
        }
        if (r.Sampler.Count == 0)
            rSampler.Controls.Add(new Label { Text = "Dieses Rezept hat keine einstellbaren Sampler-Werte.", AutoSize = true, ForeColor = Farben.Gedimmt }, 0, 1);
        rSampler.ResumeLayout();
        rRezeptwerte.Enabled = r.Sampler.Any(s => s.Lokal.Count > 0);
    }

    private static string Kurz(string typ) => typ switch
    {
        "KSamplerSelect" => "Sampler", "CFGGuider" => "CFG", "KSamplerAdvanced" => "KSampler+", _ => typ.Replace("Scheduler", "Sched."),
    };

    private Control Feld(string feld, object wert)
    {
        double z = wert is double d ? d : double.TryParse(wert.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double p) ? p : 0;
        switch (feld)
        {
            case "steps":
            {
                var n = Zahl(1, 500);
                n.Width = S(64);
                n.Value = (decimal)Math.Clamp(z, 1, 500);
                return n;
            }
            case "cfg":
            case "denoise":
            {
                var n = Zahl(0, feld == "cfg" ? 50 : 1);
                n.DecimalPlaces = 2;
                n.Increment = feld == "cfg" ? 0.5m : 0.05m;
                n.Width = S(70);
                n.Value = (decimal)Math.Clamp(z, 0, feld == "cfg" ? 50 : 1);
                return n;
            }
            default:
            {
                var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Width = S(feld == "sampler_name" ? 120 : 100), BackColor = Farben.Flaeche, ForeColor = Farben.Text, FlatStyle = FlatStyle.Flat };
                c.Items.AddRange(feld == "sampler_name" ? BildVerwaltung.Sampler : BildVerwaltung.Scheduler);
                c.Text = wert.ToString();
                return c;
            }
        }
    }

    private static object FeldWert(string feld, Control c) => c is NumericUpDown n ? (object)(double)n.Value : c.Text.Trim();

    private static bool Gleich(object a, object b) =>
        a is double x && b is double y ? Math.Abs(x - y) < 1e-6 : string.Equals(a.ToString(), b.ToString(), StringComparison.Ordinal);

    /// <summary>Eigene Werte gelb, Rezeptwerte normal.</summary>
    private static void Markieren(Control c, BvSampler s, string feld) =>
        c.ForeColor = Gleich(FeldWert(feld, c), s.Werte[feld]) ? Farben.Text : Farben.Gelb;

    private void SamplerRezeptwerte()
    {
        foreach (var (s, feld, c) in samplerFelder)
        {
            object o = s.Werte[feld];
            if (c is NumericUpDown n) n.Value = Math.Clamp((decimal)(o is double d ? d : 0), n.Minimum, n.Maximum);
            else c.Text = o.ToString();
        }
    }

    private async Task RezeptSpeichernAsync()
    {
        if (aktuell is not RezeptPunkt { R: var r }) return;
        try
        {
            var knoten = new Dictionary<(string, string), Dictionary<string, object>>();
            foreach (var (s, feld, c) in samplerFelder)
            {
                object w = FeldWert(feld, c);
                if (w is string t && t.Length == 0) continue;
                var k = knoten.TryGetValue((s.Workflow, s.Id), out var vorhanden) ? vorhanden : knoten[(s.Workflow, s.Id)] = new();
                if (!Gleich(w, s.Werte[feld])) k[feld] = w;
            }
            bool? standard = rStandard.Checked == r.StandardRezept ? null : rStandard.Checked;
            string? stdStil = rStandardStil.SelectedIndex switch { <= 0 => null, 1 => "", _ => rStandardStil.SelectedItem as string };
            bool wieRezept = stdStil == null || stdStil == r.StandardStilRezept;
            BildVerwaltung.AnpassungSpeichern(r.Name, !rAn.Checked, standard, knoten,
                eigeneStile.Select(x => (x.Name, x.Extra, (double?)null)).ToList(), stdStil, wieRezept);
            if (rStandard.Checked && !r.Standard) BildVerwaltung.StandardExklusiv(daten, r);
            geaendert = false;
            bildMcpNeuStarten();
            await NeuLadenAsync(r.Name);
            Melden(rStatus, "Gespeichert in ComfyUI-MCP\\recipes.local.json – der Bild-MCP ist neu gestartet (im Chat ggf. die Werkzeugliste neu laden).", Farben.Gruen);
        }
        catch (Exception ex) { Melden(rStatus, ex.Message, Farben.Rot); }
    }

    /// <summary>Stil-Chips (eigene mit ✕), Auswahl passender Stil-Extras, Standard-Stil.</summary>
    private void StileAufbauen(BvRezept r)
    {
        bool war = fuellt;
        fuellt = true;
        try
        {
            rStile.Controls.Clear();
            var eigene = eigeneStile.Select(x => x.Name).ToHashSet();
            var ausRezept = r.Stile.Where(x => !eigene.Contains(x)).ToList();
            rStileRezept.Text = ausRezept.Count > 0 ? "aus dem Rezept: " + string.Join(", ", ausRezept) : "aus dem Rezept: keine";
            rStileRezept.Margin = new Padding(0, S(2), 0, S(2));
            foreach (var (name, extra) in eigeneStile)
            {
                var c = Chip(name + "  ✕", Farben.Akzent, "Eigener Stil (Extra „" + extra + "“) – klicken zum Entfernen");
                c.Cursor = Cursors.Hand;
                string n = name;
                c.Click += (_, _) => { eigeneStile.RemoveAll(x => x.Name == n); StileAufbauen(r); Geaendert(); };
                rStile.Controls.Add(c);
            }
            rStile.Visible = rStile.Controls.Count > 0;

            rStilNeu.Items.Clear();
            foreach (BvExtra x in daten.Extras.Where(x => x.Art == "style" && x.Loras.Any(l => l.Familie == r.Familie && l.Vorhanden) && !eigene.Contains(x.Name) && !r.Stile.Contains(x.Name)))
                rStilNeu.Items.Add(new ExtraWahl(x));
            rStilNeu.Parent!.Visible = rStilNeu.Items.Count > 0;
            if (rStilNeu.Items.Count > 0) rStilNeu.SelectedIndex = 0;
            rStilHinweis.Text = rStilNeu.Items.Count > 0 ? ""
                : $"Keine (weiteren) Stil-Extras für {r.Familie}. Reiter „Extras“ → „+ Von Civitai …“ mit Art „Stil“.";

            object? alt = rStandardStil.SelectedItem;
            rStandardStil.Items.Clear();
            rStandardStil.Items.Add(r.StandardStilRezept.Length > 0 ? $"wie im Rezept ({r.StandardStilRezept})" : "wie im Rezept (ohne)");
            rStandardStil.Items.Add("ohne");
            foreach (string st in r.Stile.Where(x => !eigene.Contains(x)).Concat(eigeneStile.Select(x => x.Name)).Distinct()) rStandardStil.Items.Add(st);
            rStandardStil.SelectedIndex = alt != null && rStandardStil.Items.Contains(alt) ? rStandardStil.Items.IndexOf(alt) : 0;
        }
        finally { fuellt = war; }
    }

    private sealed record ExtraWahl(BvExtra X)
    {
        public override string ToString() => $"{X.Anzeige}  ({X.Name})";
    }

    private void StilHinzufuegen()
    {
        if (aktuell is not RezeptPunkt { R: var r } || rStilNeu.SelectedItem is not ExtraWahl w) return;
        eigeneStile.Add((w.X.Name, w.X.Name));
        StileAufbauen(r);
        Geaendert();
        Melden(rStatus, $"Stil „{w.X.Name}“ hinzugefügt – „Speichern“ übernimmt ihn. Im Chat: stil = {w.X.Name}, oder als Standard-Stil immer.", Farben.Gedimmt);
    }

    private async Task RezeptKopierenAsync()
    {
        if (aktuell is not RezeptPunkt { R: var r }) return;
        if (geaendert) { Melden(rStatus, "Bitte erst speichern oder verwerfen – kopiert wird der gespeicherte Stand.", Farben.Gelb); return; }
        string[] t = r.Name.Split('-');
        string basis = t.Length >= 3 ? $"{t[0]}-{string.Join("-", t[1..^1])}_eigen-{t[^1]}" : r.Name + "-eigen";
        string vorschlag = basis;
        for (int i = 2; daten.Rezepte.Any(x => x.Name == vorschlag); i++) vorschlag = basis.Replace("_eigen", "_eigen" + i);
        using var d = new KopierDialog(Icon!, vorschlag, r.Titel + " (eigen)", r.Wofuer, r.Sampler.Any(s => s.Lokal.Count > 0) || r.EigeneStile.Count > 0 || r.StandardStil != r.StandardStilRezept);
        if (d.ShowDialog(this) != DialogResult.OK) return;
        if (daten.Rezepte.Any(x => x.Name == d.RezeptName)) { Melden(rStatus, $"„{d.RezeptName}“ gibt es schon.", Farben.Rot); return; }
        try
        {
            BildVerwaltung.RezeptKopieren(r, d.RezeptName, d.Titel, d.Wofuer, d.Anpassungen);
            bildMcpNeuStarten();
            await NeuLadenAsync(d.RezeptName);
            Melden(rStatus, $"Eigenes Rezept „{d.RezeptName}“ angelegt (Ordner recipes\\{d.RezeptName}). Der Bild-MCP bietet es im Bereich „{r.Bereich}“ an.", Farben.Gruen);
        }
        catch (Exception ex) { Melden(rStatus, ex.Message, Farben.Rot); }
    }

    private async Task RezeptEntfernenAsync()
    {
        if (aktuell is not RezeptPunkt { R: var r } || !r.Eigen) return;
        if (MessageBox.Show(this, $"Eigenes Rezept „{r.Name}“ entfernen (Ordner in den Papierkorb)?", Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
        try
        {
            InPapierkorb(r.Ordner);
            BildVerwaltung.AnpassungSpeichern(r.Name, false, null, new(), new(), null, true);
            geaendert = false;
            bildMcpNeuStarten();
            await NeuLadenAsync();
        }
        catch (Exception ex) { Melden(rStatus, ex.Message, Farben.Rot); }
    }

    /// <summary>Name, Titel und Zweck für ein kopiertes Rezept.</summary>
    private sealed class KopierDialog : FensterBasis
    {
        private readonly TextBox name, titel, wofuer;
        private readonly CheckBox anpassungen;
        public string RezeptName => name.Text.Trim().ToLowerInvariant();
        public string Titel => titel.Text.Trim();
        public string Wofuer => wofuer.Text.Trim();
        public bool Anpassungen => anpassungen.Checked;

        public KopierDialog(Icon icon, string vorschlag, string t, string w, bool hatAnpassungen) : base("Rezept kopieren", icon)
        {
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(S(18));
            name = Eingabe("modell-zweck-stufe", S(420));
            name.Text = vorschlag;
            titel = Eingabe("Titel", S(420));
            titel.Text = t;
            wofuer = Eingabe("Wofür? (sieht die KI bei der Auswahl)", S(560));
            wofuer.Multiline = true;
            wofuer.Height = wofuer.Font.Height * 3 + S(10);
            wofuer.Text = w;
            anpassungen = new CheckBox { Text = "Eigene Anpassungen (Sampler-Werte, Stile, Standard-Stil) fest übernehmen", AutoSize = true, Checked = hatAnpassungen, ForeColor = Farben.Text, Margin = new Padding(0, S(8), 0, 0) };
            var fehler = new Label { AutoSize = true, ForeColor = Farben.Rot, Margin = new Padding(0, S(6), 0, 0) };
            var ok = Knopf("Kopieren", Farben.AkzentDunkel);
            var ab = Knopf("Abbrechen", Farben.Flaeche);
            ok.Click += (_, _) =>
            {
                if (!System.Text.RegularExpressions.Regex.IsMatch(RezeptName, @"^[a-z0-9][a-z0-9_]*(-[a-z0-9_]+){2,}$"))
                { fehler.Text = "Name: modell-zweck-stufe, nur a–z, 0–9 und _ (z. B. illustrious-anime_iwamushi-normal)."; return; }
                if (Titel.Length == 0) { fehler.Text = "Bitte einen Titel angeben."; return; }
                DialogResult = DialogResult.OK;
            };
            ab.Click += (_, _) => DialogResult = DialogResult.Cancel;
            CancelButton = ab;
            Label L(string x) => new() { Text = x, AutoSize = true, ForeColor = Farben.Gedimmt, Margin = new Padding(0, S(8), 0, S(2)) };
            var s = Spalte();
            s.Controls.AddRange(new Control[]
            {
                L("Name (Ordner, auch im Chat nutzbar)"), name, L("Titel"), titel, L("Wofür"), wofuer, anpassungen,
                Gedimmt("Das neue Rezept liegt in ComfyUI-MCP\\recipes und gehört zum selben Bereich. Es ist zunächst nicht Standard."),
                fehler,
            });
            var k = Zeile(ok, ab);
            k.Margin = new Padding(0, S(12), 0, 0);
            s.Controls.Add(k);
            Controls.Add(s);
        }
    }

    private void RezeptDateiZeichnen(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || rDateien.Items[e.Index] is not BvDatei d) return;
        Graphics g = e.Graphics;
        Rectangle r = e.Bounds;
        using (var hg = new SolidBrush((e.State & DrawItemState.Selected) != 0 ? Farben.AkzentDunkel : Farben.Flaeche)) g.FillRectangle(hg, r);
        var tf = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        TextRenderer.DrawText(g, d.Vorhanden ? "✓" : "✗", Font, new Rectangle(r.X + S(8), r.Y + S(5), S(20), S(22)), d.Vorhanden ? Farben.Gruen : Farben.Rot, tf);
        using var klein = new Font(Font.FontFamily, Font.Size * 0.88f);
        string groesse = d.Groesse > 0 ? Gb(d.Groesse) : "";
        int gb = TextRenderer.MeasureText(groesse, klein).Width + S(8);
        TextRenderer.DrawText(g, d.Name, Font, new Rectangle(r.X + S(30), r.Y + S(5), r.Width - S(30) - gb - S(6), S(22)), Farben.Text, tf);
        string unter = d.Ordner + (d.Rezepte.Count > 1 ? $"  ·  auch in {d.Rezepte.Count - 1} weiteren Rezepten" : "") + (d.Vorhanden ? "" : d.Url != null ? "  ·  fehlt, Quelle bekannt" : "  ·  fehlt, keine Quelle");
        TextRenderer.DrawText(g, unter, klein, new Rectangle(r.X + S(30), r.Y + S(25), r.Width - S(36), S(18)), d.Vorhanden ? Farben.Gedimmt : Farben.Rot, tf);
        TextRenderer.DrawText(g, groesse, klein, new Rectangle(r.Right - gb - S(4), r.Y + S(7), gb, S(20)), d.Vorhanden ? Farben.Gedimmt : Farben.Rot, tf | TextFormatFlags.Right);
    }

    // ---------------------------------------------------------------- Datei

    private void DateiAnzeigen(BvDatei d)
    {
        dTitel.Text = d.Name;
        dUnter.Text = $"models\\{d.Ordner}\\{d.Datei.Replace('/', '\\')}" + (d.Groesse > 0 ? $"  ·  {Gb(d.Groesse)}" : "");
        dChips.Controls.Clear();
        dChips.Controls.Add(d.Vorhanden ? Chip("vorhanden ✓", Farben.Gruen) : Chip("fehlt", Farben.Rot));
        if (d.Intern) dChips.Controls.Add(Chip("ComfyUI intern", Farben.Gedimmt, "Gehört zu ComfyUI selbst (z. B. Vorschau-Decoder) – nicht löschen"));
        else if (!d.Genutzt) dChips.Controls.Add(Chip("von keinem Rezept genutzt", Farben.Gelb, "Kann gelöscht werden, wenn du es nicht selbst in ComfyUI brauchst"));
        if (d.Rezepte.Count > 0) dChips.Controls.Add(Chip($"{d.Rezepte.Count} Rezept{(d.Rezepte.Count == 1 ? "" : "e")}", Farben.Text));
        if (d.Figuren.Count > 0) dChips.Controls.Add(Chip("Figur-LoRA", Farben.Blau));
        if (d.Extras.Count > 0) dChips.Controls.Add(Chip("Extra-LoRA", Farben.Blau));
        if (d.Lizenz != null) dChips.Controls.Add(Chip("Lizenz " + d.Lizenz, Farben.Gedimmt));

        dNutzer.Items.Clear();
        foreach (string n in d.Rezepte) if (daten.Rezepte.FirstOrDefault(r => r.Name == n) is BvRezept r) dNutzer.Items.Add(r);
        foreach (string n in d.Figuren) if (daten.Figuren.FirstOrDefault(f => f.Name == n) is BvFigur f) dNutzer.Items.Add(f);
        foreach (string n in d.Extras) if (daten.Extras.FirstOrDefault(x => x.Name == n) is BvExtra x) dNutzer.Items.Add(x);
        if (dNutzer.Items.Count == 0) dNutzer.Items.Add(d.Intern ? "ComfyUI selbst" : "– niemand –");

        var q = new List<string>();
        if (d.Url != null) q.Add("Download: " + d.Url);
        if (d.Sha256 != null) q.Add("SHA256: " + d.Sha256);
        if (d.Lizenz != null) q.Add("Lizenz: " + d.Lizenz + " (Details auf der Seite)");
        if (q.Count == 0) q.Add("Keine Quelle in models.json bekannt – die Datei wurde von Hand oder über eine Adresse geladen.");
        dQuelle.Text = string.Join("\n\n", q);
        string? seite = d.Seite == null ? null : CivitaiAdresse(d.Seite) ?? (d.Seite.StartsWith("http") ? d.Seite : null);
        dSeite.Visible = seite != null;
        dSeite.Text = "Seite öffnen: " + seite;
        dSeite.Tag = seite;

        dLaden.Visible = !d.Vorhanden;
        dLaden.Enabled = d.Url != null && laeuft == null;
        dPruefen.Visible = d.Vorhanden && d.Sha256 != null;
        dPruefen.Enabled = laeuft == null;
        dExplorer.Enabled = d.Vorhanden;
        dLoeschen.Visible = d.Vorhanden && !d.Intern;
        Melden(dStatus, !d.Vorhanden && d.Url == null ? "Keine Download-Quelle bekannt – Datei von Hand nach " + Path.Combine(daten.ModelsOrdner, d.Ordner) + " legen." : "", Farben.Gedimmt);
    }

    private void NutzerZeichnen(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        object o = dNutzer.Items[e.Index];
        using (var hg = new SolidBrush((e.State & DrawItemState.Selected) != 0 ? Farben.AkzentDunkel : Farben.Flaeche)) e.Graphics.FillRectangle(hg, e.Bounds);
        (string a, string b) = o switch
        {
            BvRezept r => ("Rezept", $"{r.Titel}  ({r.Name})"),
            BvFigur f => ("Figur", f.Anzeige),
            BvExtra x => ("Extra", $"{x.Anzeige}  ({daten.ExtraArten.GetValueOrDefault(x.Art) ?? x.Art})"),
            _ => ("", o.ToString() ?? ""),
        };
        var tf = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
        TextRenderer.DrawText(e.Graphics, a, Font, new Rectangle(e.Bounds.X + S(8), e.Bounds.Y, S(64), e.Bounds.Height), Farben.Gedimmt, tf);
        TextRenderer.DrawText(e.Graphics, b, Font, new Rectangle(e.Bounds.X + S(76), e.Bounds.Y, e.Bounds.Width - S(80), e.Bounds.Height), Farben.Text, tf);
    }

    private async Task DateiLoeschenAsync()
    {
        if (aktuell is not DateiPunkt { D: var d } || !d.Vorhanden || d.Intern) return;
        string text = $"{d.Name} ({Gb(d.Groesse)}) in den Papierkorb legen?";
        if (d.Rezepte.Count > 0) text += $"\n\nAchtung: {d.Rezepte.Count} Rezept(e) brauchen die Datei und funktionieren danach nicht mehr:\n" +
                                         string.Join("\n", d.Rezepte.Take(8).Select(n => "  • " + n)) + (d.Rezepte.Count > 8 ? "\n  • …" : "");
        if (d.Figuren.Count > 0) text += "\n\nDie Figur(en) " + string.Join(", ", d.Figuren) + " nutzen sie als LoRA.";
        if (MessageBox.Show(this, text, Text, MessageBoxButtons.OKCancel, d.Genutzt ? MessageBoxIcon.Warning : MessageBoxIcon.Question) != DialogResult.OK) return;
        try
        {
            InPapierkorb(d.Pfad);
            bildMcpNeuStarten();
            await NeuLadenAsync();
        }
        catch (Exception ex) { Melden(dStatus, ex.Message, Farben.Rot); }
    }

    // ---------------------------------------------------------------- Figur

    private void FigurAnzeigen(BvFigur f)
    {
        fTitel.Text = f.Anzeige;
        fUnter.Text = $"{f.Name}  ·  characters\\{Path.GetFileName(f.Ordner)}\\character.json";
        Melden(fStatus, "", Farben.Gedimmt);
        JsonObject j;
        try { j = BildVerwaltung.FigurLesen(f); }
        catch (Exception ex) { Melden(fStatus, ex.Message, Farben.Rot); return; }
        fAnzeige.Text = j["display_name"]?.ToString() ?? "";
        fAliase.Text = j["aliases"] is JsonArray a ? string.Join(", ", a.Select(x => x?.ToString())) : "";
        fErwachsen.Checked = j["adult"]?.GetValueKind() == System.Text.Json.JsonValueKind.True;
        fBeschreibung.Text = j["description"]?.ToString() ?? "";
        fOutfits.Text = j["outfits"] is JsonObject o ? string.Join("\r\n", o.Select(x => $"{x.Key}: {x.Value}")) : "";

        LorasAufbauen(fLoras, f.Loras, f.Anzeige, loraFelder, 0.9);
        if (f.Loras.Count == 0) fLoras.Controls.Add(Gedimmt("Keine LoRA – die Figur wird nur über die Beschreibung gemalt (begrenzte Ähnlichkeit)."));

        fBild.Image?.Dispose();
        fBild.Image = null;
        fBild.Visible = f.Referenz != null && File.Exists(f.Referenz);
        if (fBild.Visible)
            try { using var s = File.OpenRead(f.Referenz!); fBild.Image = Image.FromStream(s); } catch { fBild.Visible = false; }
    }

    private async Task FigurSpeichernAsync()
    {
        if (aktuell is not FigurPunkt { F: var f }) return;
        if (fAnzeige.Text.Trim().Length == 0) { Melden(fStatus, "Bitte einen Anzeigenamen angeben.", Farben.Rot); return; }
        try
        {
            JsonObject j = BildVerwaltung.FigurLesen(f);
            j["display_name"] = fAnzeige.Text.Trim();
            j["aliases"] = new JsonArray(fAliase.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => (JsonNode)x).ToArray());
            j["adult"] = fErwachsen.Checked;
            j["description"] = fBeschreibung.Text.Trim();
            var outfits = new JsonObject();
            foreach (string zeile in fOutfits.Lines)
            {
                int i = zeile.IndexOf(':');
                if (i <= 0) continue;
                outfits[zeile[..i].Trim().ToLowerInvariant()] = zeile[(i + 1)..].Trim();
            }
            j["outfits"] = outfits;
            LorasUebernehmen(j, loraFelder);
            BildVerwaltung.FigurSchreiben(f, j);
            geaendert = false;
            bildMcpNeuStarten();
            await NeuLadenAsync(f.Name);
            Melden(fStatus, "Gespeichert (vorherige Fassung: character.json.bak) – der Bild-MCP ist neu gestartet.", Farben.Gruen);
        }
        catch (Exception ex) { Melden(fStatus, ex.Message, Farben.Rot); }
    }

    /// <summary>Je LoRA: Datei (✓/✗), Stärke, Auslöser und Quelle mit Link „Seite öffnen“ bzw. „Auf Civitai suchen“.</summary>
    private void LorasAufbauen(FlowLayoutPanel ziel, List<BvLora> loras, string suchName, List<(BvLora, NumericUpDown, TextBox, TextBox)> felder, double _)
    {
        ziel.Controls.Clear();
        felder.Clear();
        foreach (BvLora l in loras)
        {
            var kopf = new Label
            {
                Text = $"{l.Familie}   {(l.Vorhanden ? "✓" : "✗ fehlt:")} {l.Datei}", AutoSize = true, Margin = new Padding(0, S(8), 0, S(2)),
                ForeColor = l.Vorhanden ? Farben.Text : Farben.Rot,
            };
            var st = Zahl(0, 3);
            st.DecimalPlaces = 2;
            st.Increment = 0.05m;
            st.Width = S(70);
            st.Value = (decimal)Math.Clamp(l.Staerke, 0, 3);
            var tr = Eingabe("Auslösewörter", S(500));
            tr.Text = l.Trigger;
            var qu = Eingabe("Link zur Download-Seite, z. B. https://civitai.com/models/…", S(500));
            qu.Text = l.Quelle;
            var link = Link("");
            void LinkSetzen()
            {
                string? url = CivitaiAdresse(qu.Text);
                link.Text = url != null ? "Seite öffnen" : "Auf Civitai suchen";
                link.Tag = url ?? "https://civitai.com/search/models?sortBy=models_v9&query=" + Uri.EscapeDataString(suchName.Split('(')[0].Trim());
            }
            LinkSetzen();
            link.LinkClicked += (_, _) => { if (link.Tag is string u) Oeffnen(u); };
            link.Margin = new Padding(S(10), S(4), 0, 0);
            st.ValueChanged += (_, _) => Geaendert();
            tr.TextChanged += (_, _) => Geaendert();
            qu.TextChanged += (_, _) => { LinkSetzen(); Geaendert(); };
            Label Beschr(string t) => new() { Text = t, AutoSize = true, ForeColor = Farben.Gedimmt, Margin = new Padding(0, S(4), S(8), 0) };
            ziel.Controls.Add(kopf);
            ziel.Controls.Add(Zeile(Beschr("Stärke"), st, new Label { Text = "Auslöser", AutoSize = true, ForeColor = Farben.Gedimmt, Margin = new Padding(S(12), S(4), S(8), 0) }, tr));
            ziel.Controls.Add(Zeile(Beschr("Quelle "), qu, link));
            felder.Add((l, st, tr, qu));
        }
    }

    private static void LorasUebernehmen(JsonObject j, List<(BvLora L, NumericUpDown Staerke, TextBox Trigger, TextBox Quelle)> felder)
    {
        if (j["loras"] is not JsonObject loras) return;
        foreach (var (l, st, tr, qu) in felder)
            if (loras[l.Familie] is JsonObject lo)
            {
                lo["strength"] = Math.Round((double)st.Value, 2);
                lo["trigger"] = tr.Text.Trim();
                if (qu.Text.Trim().Length > 0) lo["_source"] = qu.Text.Trim(); else lo.Remove("_source");
            }
    }

    // ---------------------------------------------------------------- Extra

    private void ExtraAnzeigen(BvExtra x)
    {
        xTitel.Text = x.Anzeige;
        xUnter.Text = $"{x.Name}  ·  extras\\{Path.GetFileName(x.Ordner)}\\extra.json  ·  im Chat: extras = {x.Name}";
        Melden(xStatus, "", Farben.Gedimmt);
        JsonObject j;
        try { j = BildVerwaltung.JsonLesen(x.Datei); }
        catch (Exception ex) { Melden(xStatus, ex.Message, Farben.Rot); return; }
        xAnzeige.Text = j["display_name"]?.ToString() ?? "";
        xBeschreibung.Text = j["description"]?.ToString() ?? "";
        xTags.Text = j["tags"]?.ToString() ?? "";
        xArt.Items.Clear();
        foreach (var (k, v) in daten.ExtraArten) xArt.Items.Add(new ArtEintrag(k, v));
        xArt.SelectedItem = xArt.Items.OfType<ArtEintrag>().FirstOrDefault(a => a.Schluessel == x.Art) ?? xArt.Items.OfType<ArtEintrag>().LastOrDefault();
        LorasAufbauen(xLoras, x.Loras, x.Anzeige, extraFelder, 0.8);
        if (x.Loras.Count == 0) xLoras.Controls.Add(Gedimmt("Keine LoRA – es werden nur die Ersatz-Tags genommen."));
    }

    private sealed record ArtEintrag(string Schluessel, string Anzeige)
    {
        public override string ToString() => Anzeige;
    }

    private async Task ExtraSpeichernAsync()
    {
        if (aktuell is not ExtraPunkt { X: var x }) return;
        try
        {
            JsonObject j = BildVerwaltung.JsonLesen(x.Datei);
            j["display_name"] = xAnzeige.Text.Trim().Length > 0 ? xAnzeige.Text.Trim() : x.Name;
            j["description"] = xBeschreibung.Text.Trim();
            if (xTags.Text.Trim().Length > 0) j["tags"] = xTags.Text.Trim(); else j.Remove("tags");
            if (xArt.SelectedItem is ArtEintrag a) j["kind"] = a.Schluessel;
            LorasUebernehmen(j, extraFelder);
            BildVerwaltung.JsonSchreiben(x.Datei, j);
            geaendert = false;
            bildMcpNeuStarten();
            await NeuLadenAsync("x:" + x.Name);
            Melden(xStatus, "Gespeichert – der Bild-MCP ist neu gestartet.", Farben.Gruen);
        }
        catch (Exception ex) { Melden(xStatus, ex.Message, Farben.Rot); }
    }

    private async Task ExtraEntfernenAsync()
    {
        if (aktuell is not ExtraPunkt { X: var x }) return;
        var eigene = x.Loras.Where(l => l.Vorhanden && daten.Dateien.GetValueOrDefault(l.Schluessel) is BvDatei d && d.Extras.All(n => n == x.Name) && d.Figuren.Count == 0 && d.Rezepte.Count == 0)
                            .Select(l => daten.Dateien[l.Schluessel]).ToList();
        var nutzer = daten.Rezepte.Where(r => r.EigeneStile.Count > 0).Select(r => r.Name).ToList();
        DialogResult a = MessageBox.Show(this,
            $"Extra „{x.Anzeige}“ entfernen (Ordner in den Papierkorb)?" +
            (eigene.Count > 0 ? "\n\nAuch die LoRA-Datei(en) in den Papierkorb legen?\n" + string.Join("\n", eigene.Select(d => $"  • {d.Name} ({Gb(d.Groesse)})")) +
                                "\n\nJa = Extra und LoRA   ·   Nein = nur das Extra" : "") +
            (nutzer.Count > 0 ? "\n\nHinweis: Wird es in einem Rezept als Stil genutzt, dort den Stil entfernen." : ""),
            Text, eigene.Count > 0 ? MessageBoxButtons.YesNoCancel : MessageBoxButtons.OKCancel, MessageBoxIcon.Warning);
        if (a is DialogResult.Cancel) return;
        try
        {
            InPapierkorb(x.Ordner);
            if (a == DialogResult.Yes) foreach (BvDatei d in eigene) InPapierkorb(d.Pfad);
            geaendert = false;
            bildMcpNeuStarten();
            await NeuLadenAsync();
        }
        catch (Exception ex) { Melden(xStatus, ex.Message, Farben.Rot); }
    }

    // ---------------------------------------------------------------- Civitai

    private async Task CivitaiAsync(string art)
    {
        List<string> fam = daten.Familien.Where(Civitai.Basis.ContainsKey).ToList();
        if (fam.Count == 0) { MessageBox.Show(this, "Keine Rezept-Familie mit vollständigen Modellen gefunden – erst Bildmodelle laden.", Text); return; }
        string? angelegt;
        using (var d = new CivitaiDialog(Icon!, fam, daten.ModelsOrdner, art))
        {
            d.ShowDialog(this);
            angelegt = d.Angelegt;
        }
        if (angelegt == null) return;
        bildMcpNeuStarten();
        bool figur = angelegt.EndsWith("character.json", StringComparison.OrdinalIgnoreCase);
        string name = Path.GetFileName(Path.GetDirectoryName(angelegt)!);
        AnsichtWechseln(figur ? Ansicht.Figuren : Ansicht.Extras, false);
        await NeuLadenAsync(figur ? name : "x:" + name);
    }

    private async Task FigurEntfernenAsync()
    {
        if (aktuell is not FigurPunkt { F: var f }) return;
        // LoRA-Dateien, die keine andere Figur nutzt
        var eigene = f.Loras.Where(l => l.Vorhanden && daten.Dateien.GetValueOrDefault(l.Schluessel) is BvDatei d && d.Figuren.All(x => x == f.Name) && d.Rezepte.Count == 0)
                            .Select(l => daten.Dateien[l.Schluessel]).ToList();
        DialogResult a = MessageBox.Show(this,
            $"Figur „{f.Anzeige}“ entfernen (Ordner {f.Ordner} in den Papierkorb)?" +
            (eigene.Count > 0 ? "\n\nAuch die LoRA-Datei(en) in den Papierkorb legen?\n" + string.Join("\n", eigene.Select(d => $"  • {d.Name} ({Gb(d.Groesse)})")) +
                                "\n\nJa = Figur und LoRA   ·   Nein = nur die Figur" : ""),
            Text, eigene.Count > 0 ? MessageBoxButtons.YesNoCancel : MessageBoxButtons.OKCancel, MessageBoxIcon.Warning);
        if (a is DialogResult.Cancel) return;
        try
        {
            InPapierkorb(f.Ordner);
            if (a == DialogResult.Yes) foreach (BvDatei d in eigene) InPapierkorb(d.Pfad);
            geaendert = false;
            bildMcpNeuStarten();
            await NeuLadenAsync();
        }
        catch (Exception ex) { Melden(fStatus, ex.Message, Farben.Rot); }
    }

    // ================================================================== Knöpfe links

    private async Task LinksAAsync()
    {
        switch (ansicht)
        {
            case Ansicht.Rezepte:
                FehlendeLaden(daten.Fehlend);
                break;
            case Ansicht.Modelle:
                using (var d = new AdresseDialog(Icon!, OrdnerListe()))
                {
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    string url = d.Adresse, ordner = d.Ordner;
                    string? name = d.Dateiname;
                    Einreihen(new Auftrag($"lade {name ?? Path.GetFileName(new Uri(BildVerwaltung.DownloadAdresse(url)).AbsolutePath)} nach {ordner}",
                        (p, ct) => BildVerwaltung.UrlLadenAsync(url, daten.ModelsOrdner, ordner, name, p, ct)));
                }
                break;
            case Ansicht.Figuren:
                await CivitaiAsync("character");
                break;
            default:
                await CivitaiAsync("");
                break;
        }
    }

    private async Task LinksBAsync()
    {
        switch (ansicht)
        {
            case Ansicht.Rezepte:
                ImExplorer(Path.Combine(Pfade.Mcp, "recipes"));
                break;
            case Ansicht.Modelle:
                using (var dlg = new OpenFileDialog
                {
                    Title = "Modelldatei(en) wählen", Multiselect = true,
                    Filter = "Modelle (*.safetensors;*.ckpt;*.pt;*.pth;*.gguf;*.bin)|*.safetensors;*.ckpt;*.pt;*.pth;*.gguf;*.bin|Alle Dateien (*.*)|*.*",
                    InitialDirectory = Directory.Exists(Pfade.Downloads) ? Pfade.Downloads : Pfade.Root,
                })
                {
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    using var od = new AdresseDialog(Icon!, OrdnerListe(), nurOrdner: true);
                    if (od.ShowDialog(this) != DialogResult.OK) return;
                    string ziel = Path.Combine(daten.ModelsOrdner, od.Ordner);
                    foreach (string quelle in dlg.FileNames)
                    {
                        string q = quelle;
                        Einreihen(new Auftrag($"verschiebe {Path.GetFileName(q)} nach {od.Ordner}", (_, _) => Task.Run(() =>
                        {
                            Directory.CreateDirectory(ziel);
                            File.Move(q, Path.Combine(ziel, Path.GetFileName(q)), false);
                        })));
                    }
                }
                break;
            case Ansicht.Figuren:
                await LoraEinrichtenAsync();
                break;
            default:
                Directory.CreateDirectory(BildVerwaltung.ExtraOrdner);
                ImExplorer(BildVerwaltung.ExtraOrdner);
                break;
        }
    }

    private List<string> OrdnerListe()
    {
        var l = Directory.Exists(daten.ModelsOrdner)
            ? Directory.GetDirectories(daten.ModelsOrdner).Select(Path.GetFileName).OfType<string>().ToList()
            : new List<string>();
        foreach (string s in new[] { "checkpoints", "diffusion_models", "loras", "text_encoders", "vae", "upscale_models", "controlnet" })
            if (!l.Contains(s)) l.Add(s);
        return l.Where(x => x is not "configs" and not "vae_approx").OrderBy(x => x).ToList();
    }

    /// <summary>Neue Charakter-LoRA: Figur-einrichten.bat im Konsolenfenster (fragt Name und Auslöser), danach neu einlesen.</summary>
    private async Task LoraEinrichtenAsync()
    {
        string bat = Path.Combine(Pfade.Mcp, "Figur-einrichten.bat");
        if (!File.Exists(bat)) { Melden(fStatus, "Figur-einrichten.bat fehlt.", Farben.Rot); return; }
        using var dialog = new OpenFileDialog
        {
            Title = "Charakter-LoRA auswählen", Filter = "LoRA (*.safetensors)|*.safetensors", Multiselect = true,
            InitialDirectory = Directory.Exists(Pfade.Downloads) ? Pfade.Downloads : Pfade.Root,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string dateien = string.Join(" ", dialog.FileNames.Select(f => $"\"{f}\""));
        try
        {
            using Process? p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"\"{bat}\" {dateien}\"")
            { UseShellExecute = true, WorkingDirectory = Pfade.Mcp });
            kopfInfo.Text = "Figur wird im Konsolenfenster eingerichtet …";
            if (p != null) await p.WaitForExitAsync();
            bildMcpNeuStarten();
            await NeuLadenAsync();
        }
        catch (Exception ex) { kopfInfo.Text = ex.Message; }
    }

    // ================================================================== Warteschlange (Downloads, Prüfen, Verschieben)

    private void FehlendeLaden(IEnumerable<BvDatei> dateien)
    {
        var liste = dateien.Where(d => !d.Vorhanden).DistinctBy(d => d.Schluessel).ToList();
        var ohne = liste.Where(d => d.Url == null).ToList();
        liste = liste.Where(d => d.Url != null).ToList();
        if (liste.Count == 0)
        {
            if (ohne.Count > 0) MessageBox.Show(this, "Für diese Dateien ist keine Download-Quelle bekannt:\n" + string.Join("\n", ohne.Select(d => "  • " + d.Name)), Text);
            return;
        }
        long summe = liste.Sum(d => d.Groesse);
        if (liste.Count > 1 && MessageBox.Show(this, $"{liste.Count} Dateien laden ({Gb(summe)})?\n\n" + string.Join("\n", liste.Take(12).Select(d => $"  • {d.Name} ({Gb(d.Groesse)})")) +
                                               (liste.Count > 12 ? "\n  • …" : "") + "\n\nDie Modelle stehen unter den Lizenzen ihrer Anbieter (Seite je Datei im Reiter „Modelle“).",
                                               Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        foreach (BvDatei d in liste)
        {
            BvDatei x = d;
            var bd = new BildDatei(x.Datei, x.Ordner, x.Url, x.Groesse, x.Sha256, x.Seite, x.Lizenz, false);
            Einreihen(new Auftrag($"lade {x.Name}", (p, ct) => BildModelle.LadenAsync(bd, daten.ModelsOrdner, p, ct)));
        }
    }

    private void Pruefen(BvDatei d)
    {
        Einreihen(new Auftrag($"prüfe {d.Name}", async (p, ct) =>
        {
            string ist = await BildVerwaltung.Sha256Async(d.Pfad, p, ct);
            bool ok = string.Equals(ist, d.Sha256, StringComparison.OrdinalIgnoreCase);
            BeginInvoke(() => Melden(dStatus, ok ? "Prüfsumme stimmt – die Datei ist unbeschädigt."
                                                  : $"Prüfsumme stimmt NICHT (ist {ist[..16]}…) – Datei beschädigt oder eine andere Version. Löschen und neu laden.",
                                     ok ? Farben.Gruen : Farben.Rot));
        }, Neu: false));
    }

    private void Einreihen(Auftrag a)
    {
        warteschlange.Enqueue(a);
        if (laeuft == null) _ = AbarbeitenAsync();
    }

    private async Task AbarbeitenAsync()
    {
        laeuft = new CancellationTokenSource();
        ladeLeiste.Visible = true;
        bool neuLaden = false;
        var fehler = new List<string>();
        int nr = 0;
        try
        {
            while (warteschlange.Count > 0 && !laeuft.IsCancellationRequested)
            {
                Auftrag a = warteschlange.Dequeue();
                nr++;
                int rest = warteschlange.Count;
                string kopf = a.Text + (rest > 0 ? $"   (noch {rest} danach)" : "");
                ladeText.Text = kopf;
                ladeBalken.Value = 0;
                var uhr = Stopwatch.StartNew();
                var fortschritt = new Progress<(long Gelesen, long Gesamt)>(x =>
                {
                    double mbs = x.Gelesen / 1e6 / Math.Max(0.5, uhr.Elapsed.TotalSeconds);
                    if (x.Gesamt > 0) ladeBalken.Value = (int)Math.Clamp(1000 * x.Gelesen / x.Gesamt, 0, 1000);
                    string zeit = x.Gesamt > 0 && mbs > 0 ? $", noch {TimeSpan.FromSeconds((x.Gesamt - x.Gelesen) / 1e6 / mbs):h\\:mm\\:ss}" : "";
                    ladeText.Text = $"{kopf}  –  {x.Gelesen / 1e9:0.00} / {x.Gesamt / 1e9:0.00} GB ({mbs:0} MB/s{zeit})";
                });
                try
                {
                    await a.Arbeit(fortschritt, laeuft.Token);
                    neuLaden |= a.Neu;
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { fehler.Add(ex.Message); }
            }
        }
        finally
        {
            bool abgebrochen = laeuft.IsCancellationRequested;
            laeuft.Dispose();
            laeuft = null;
            warteschlange.Clear();
            if (!IsDisposed)
            {
                ladeLeiste.Visible = false;
                if (neuLaden) { bildMcpNeuStarten(); await NeuLadenAsync(); }
                else if (aktuell != null) Anzeigen(aktuell);
                if (abgebrochen) kopfInfo.Text = "Abgebrochen. Halb geladene Dateien (.part) liegen noch im models-Ordner.";
                if (fehler.Count > 0) MessageBox.Show(this, string.Join("\n\n", fehler), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (laeuft != null && e.CloseReason == CloseReason.UserClosing)
        {
            if (MessageBox.Show(this, "Es läuft noch ein Download. Abbrechen und schließen?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            { e.Cancel = true; return; }
            warteschlange.Clear();
            laeuft.Cancel();
        }
        else if (geaendert && e.CloseReason == CloseReason.UserClosing && !VerwerfenOk()) { e.Cancel = true; return; }
        base.OnFormClosing(e);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.S) && geaendert)
        {
            if (aktuell is RezeptPunkt) _ = RezeptSpeichernAsync();
            else if (aktuell is FigurPunkt) _ = FigurSpeichernAsync();
            else if (aktuell is ExtraPunkt) _ = ExtraSpeichernAsync();
            return true;
        }
        if (keyData == (Keys.Control | Keys.F)) { filter.Focus(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // ================================================================== Dialog: Adresse / Zielordner

    /// <summary>Kleiner Dialog: Download-Adresse, Zielordner unter models, optional Dateiname (oder nur den Ordner).</summary>
    private sealed class AdresseDialog : FensterBasis
    {
        private readonly TextBox adresse, name;
        private readonly ComboBox ordner;
        public string Adresse => adresse.Text.Trim();
        public string Ordner => ordner.Text.Trim();
        public string? Dateiname => name.Text.Trim().Length > 0 ? name.Text.Trim() : null;

        public AdresseDialog(Icon icon, List<string> ordnerListe, bool nurOrdner = false)
            : base(nurOrdner ? "Zielordner wählen" : "Modell von einer Adresse laden", icon)
        {
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(S(18));
            adresse = Eingabe("https://huggingface.co/…/resolve/main/datei.safetensors oder civitai.com/models/…?modelVersionId=…", S(560));
            name = Eingabe("leer = Name aus der Adresse", S(300));
            ordner = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Width = S(240), BackColor = Farben.Flaeche, ForeColor = Farben.Text, FlatStyle = FlatStyle.Flat };
            ordner.Items.AddRange(ordnerListe.ToArray());
            ordner.Text = ordnerListe.Contains("loras") ? "loras" : ordnerListe.FirstOrDefault() ?? "";
            var ok = Knopf(nurOrdner ? "Übernehmen" : "Laden", Farben.AkzentDunkel);
            var ab = Knopf("Abbrechen", Farben.Flaeche);
            ok.Click += (_, _) =>
            {
                if (!nurOrdner && !Uri.TryCreate(Adresse, UriKind.Absolute, out _)) { adresse.Focus(); return; }
                if (Ordner.Length == 0 || Ordner.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) { ordner.Focus(); return; }
                DialogResult = DialogResult.OK;
            };
            ab.Click += (_, _) => DialogResult = DialogResult.Cancel;
            AcceptButton = ok;
            CancelButton = ab;
            var s = Spalte();
            if (!nurOrdner)
            {
                s.Controls.Add(Gedimmt("Adresse der Datei (Hugging Face, Civitai oder direkt). Civitai/HF mit Anmeldung: CIVITAI_TOKEN bzw. HF_TOKEN setzen."));
                s.Controls.Add(adresse);
            }
            s.Controls.Add(Zeile(new Label { Text = "Zielordner", AutoSize = true, ForeColor = Farben.Gedimmt, Margin = new Padding(0, S(4), S(8), 0) }, ordner));
            if (!nurOrdner)
                s.Controls.Add(Zeile(new Label { Text = "Dateiname", AutoSize = true, ForeColor = Farben.Gedimmt, Margin = new Padding(0, S(4), S(8), 0) }, name));
            s.Controls.Add(Gedimmt("checkpoints = komplette SDXL/SD-Modelle · diffusion_models = Flux/Qwen/… · loras · text_encoders · vae · upscale_models"));
            var k = Zeile(ok, ab);
            k.Margin = new Padding(0, S(14), 0, 0);
            s.Controls.Add(k);
            Controls.Add(s);
        }
    }
}
