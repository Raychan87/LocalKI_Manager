using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;

namespace Local_KI_Manager;

/// <summary>
/// Bilder &amp; Rezepte (ComfyUI) verwalten – drei Reiter in einem Fenster:
///   Rezepte  – Modelldateien je Rezept (fehlende laden), ein-/ausschalten, Standard im Bereich, Sampler-Werte anpassen
///   Modelle  – alle Dateien unter ComfyUI\models: wer sie nutzt, Quelle/Lizenz, laden, prüfen, löschen; neue per Adresse/Datei
///   Figuren  – Charakter-LoRAs: Namen, Auslösewörter, Stärke, Outfits; neue LoRA einrichten
/// Eigene Rezept-Anpassungen stehen in ComfyUI-MCP\recipes.local.json; nach Änderungen startet der Bild-MCP neu.
/// </summary>
internal sealed class ImagesWindow : WindowBase
{
    private enum View { Recipes, Models, Characters, Extras }

    private abstract class Item { }
    private sealed class Header : Item { public string Text = ""; }
    private sealed class RecipeItem : Item { public CatalogRecipe R = null!; }
    private sealed class FileItem : Item { public CatalogFile D = null!; }
    private sealed class CharacterItem : Item { public CatalogCharacter F = null!; }
    private sealed class ExtraItem : Item { public CatalogExtra X = null!; }

    /// <summary>Ein Eintrag der Lade-Warteschlange (Download, Verschieben, Prüfen).</summary>
    private sealed record WorkItem(string Text, Func<IProgress<(long Read, long Total)>, CancellationToken, Task> Work, bool IsNew = true);

    private readonly Action restartImageMcp;
    private CatalogData data = new();
    private View view = View.Recipes;

    // links
    private readonly Button[] tabs = new Button[4];
    private readonly TextBox filter;
    private readonly ListBox list;
    private readonly Button linksA, linksB;
    private readonly Label headerInfo;
    private readonly Panel right;

    // Rezept
    private readonly TableLayoutPanel recipePanel;
    private readonly Label rTitle, rSubtitle, rUsage, rFilesInfo, rStatus, rMissingNodes;
    private readonly FlowLayoutPanel rChips;
    private readonly TextBox rHint;
    private readonly ListBox rFiles;
    private readonly Button rLoadMissing, rSave, rDiscard, rFolder, rRecipeValues, rCopy, rRemove, rAddStyle;
    private readonly FlowLayoutPanel rStyles;
    private readonly ComboBox rNewStyle, rDefaultStyle;
    private readonly Label rStyleHint, rRecipeStyles;
    private List<(string Name, string Extra)> ownStyles = new();
    private readonly CheckBox rOn, rDefault;
    private readonly TableLayoutPanel rSampler;
    private readonly List<(CatalogSampler S, string Field, Control C)> samplerFields = new();

    // Datei
    private readonly TableLayoutPanel filePanel;
    private readonly Label dTitle, dSubtitle, dSource, dStatus;
    private readonly FlowLayoutPanel dChips;
    private readonly ListBox dUsers;
    private readonly LinkLabel dPage;
    private readonly Button dLoad, dVerify, dExplorer, dDelete;

    // Figur
    private readonly TableLayoutPanel characterPanel;
    private readonly Label fTitle, fSubtitle, fStatus;
    private readonly TextBox fLabel, fAliases, fDescription, fOutfits;
    private readonly CheckBox fAdult;
    private readonly FlowLayoutPanel fLoras;
    private readonly PictureBox fImage;
    private readonly Button fSave, fDiscard, fFolder, fRemove;
    private readonly List<(CatalogLora L, NumberBox Strength, TextBox Trigger, TextBox Source)> loraFields = new();

    // Extra
    private readonly TableLayoutPanel extraPanel;
    private readonly Label xTitle, xSubtitle, xStatus;
    private readonly TextBox xLabel, xDescription, xTags;
    private readonly ComboBox xKind;
    private readonly FlowLayoutPanel xLoras;
    private readonly Button xSave, xDiscard, xFolder, xRemove;
    private readonly List<(CatalogLora L, NumberBox Strength, TextBox Trigger, TextBox Source)> extraFields = new();

    // Lade-Leiste
    private readonly Panel loadStrip;
    private readonly Label loadText;
    private readonly ProgressLine loadBar;
    private readonly Button loadStop;
    private readonly Queue<WorkItem> queue = new();
    private CancellationTokenSource? running;

    private Item? current;
    private bool changed, filling, switching;
    private int lastSelection = -1;

    public ImagesWindow(Icon icon, Action restartImageMcp) : base("Local KI Manager – Bilder & Rezepte (ComfyUI)", icon)
    {
        this.restartImageMcp = restartImageMcp;
        Rectangle work = Screen.FromPoint(Cursor.Position).WorkingArea;
        Size = new Size(Math.Min(S(1400), work.Width), Math.Min(S(900), work.Height));
        MinimumSize = new Size(Math.Min(S(1180), work.Width), Math.Min(S(740), work.Height));
        var tips = Skin.Tip(new ToolTip());

        // ---------------- oben
        var top2 = new Panel { Dock = DockStyle.Top, Height = S(48), Padding = new Padding(S(16), S(10), S(16), 0) };
        // Füllt den Rest rechts vom Titel; zu lange Meldungen enden mit „…“ (voller Text als Tooltip), statt den Titel zu überdecken
        headerInfo = new Label
        {
            Dock = DockStyle.Fill, AutoSize = false, AutoEllipsis = true, TextAlign = ContentAlignment.TopRight, ForeColor = ThemeColors.Dimmed,
            Padding = new Padding(S(16), S(4), 0, 0),
        };
        top2.Controls.Add(new Label { Text = "Bilder & Rezepte", UseMnemonic = false, Dock = DockStyle.Left, AutoSize = true, Font = new Font("Segoe UI Semibold", 14f) });
        top2.Controls.Add(headerInfo);
        headerInfo.BringToFront();   // zuletzt andocken: nimmt den Platz neben dem Titel

        // ---------------- links: Reiter, Suche, Liste, zwei Knöpfe
        var left = new Panel { Dock = DockStyle.Left, Width = S(380), Padding = new Padding(S(12), S(4), S(6), S(12)) };
        var tabBar = new TableLayoutPanel { Dock = DockStyle.Top, Height = S(46), ColumnCount = 3, RowCount = 1, Padding = new Padding(0, 0, 0, S(8)) };
        string[] names = { "Rezepte", "Modelle", "Figuren", "Extras" };
        tabBar.ColumnCount = 4;
        for (int i = 0; i < 4; i++)
        {
            tabBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
            var b = MakeButton(names[i], ThemeColors.Surface);
            b.AutoSize = false;
            b.Dock = DockStyle.Fill;
            b.Margin = new Padding(i == 0 ? 0 : S(3), 0, i == 3 ? 0 : S(3), 0);
            b.Padding = Padding.Empty;
            int nr = i;
            b.Click += (_, _) => SwitchView((View)nr);
            tabs[i] = b;
            tabBar.Controls.Add(b, i, 0);
        }
        filter = Input("Suchen …", S(100));
        filter.Dock = DockStyle.Top;
        var filterMargin = new Panel { Dock = DockStyle.Top, Height = filter.Height + S(8), Padding = new Padding(0, 0, 0, S(8)) };
        filterMargin.Controls.Add(filter);
        list = new ListBox
        {
            Dock = DockStyle.Fill, DrawMode = DrawMode.OwnerDrawVariable, BackColor = ThemeColors.Surface, ForeColor = ThemeColors.Text,
            BorderStyle = BorderStyle.None, IntegralHeight = false,
        };
        var leftButtons = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = S(8) + BottomButtonHeight, ColumnCount = 2, RowCount = 1, Padding = new Padding(0, S(8), 0, 0) };
        leftButtons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        leftButtons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        linksA = MakeButton("", ThemeColors.AccentDark);
        linksB = MakeButton("", ThemeColors.Surface);
        foreach (Button b in new[] { linksA, linksB }) { b.AutoSize = false; b.Dock = DockStyle.Fill; }
        linksA.Margin = new Padding(0, 0, S(4), 0);
        linksB.Margin = new Padding(S(4), 0, 0, 0);
        leftButtons.Controls.Add(linksA, 0, 0);
        leftButtons.Controls.Add(linksB, 1, 0);
        left.Controls.Add(list);
        left.Controls.Add(filterMargin);
        left.Controls.Add(tabBar);
        left.Controls.Add(leftButtons);

        right = new Panel { Dock = DockStyle.Fill, Padding = new Padding(S(10), S(4), S(14), S(12)) };

        // ================= Rezept =================
        rTitle = Title();
        rSubtitle = Dimmed("");
        rChips = Chips();
        rUsage = new Label { AutoSize = true, ForeColor = ThemeColors.Text, Margin = new Padding(0, S(2), 0, 0) };
        rMissingNodes = new Label { AutoSize = true, ForeColor = ThemeColors.Red, Margin = new Padding(0, S(4), 0, 0), Visible = false };
        var rHeader = Column();
        rHeader.Controls.AddRange(new Control[] { rTitle, rSubtitle, rChips, rUsage, rMissingNodes });

        rFiles = new ListBox
        {
            Dock = DockStyle.Fill, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = S(46), BackColor = ThemeColors.Surface, ForeColor = ThemeColors.Text,
            BorderStyle = BorderStyle.None, IntegralHeight = false, Margin = new Padding(0, S(4), 0, 0),
        };
        tips.SetToolTip(rFiles, "Doppelklick: Datei im Reiter „Modelle“ zeigen");
        rFilesInfo = Dimmed("");
        rLoadMissing = MakeButton("Fehlende laden", ThemeColors.AccentDark);
        rStyles = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, S(4), 0, 0) };
        rNewStyle = Dropdown(S(210));
        rNewStyle.DropDownWidth = S(360);
        rAddStyle = MakeButton("+ Stil", ThemeColors.Surface);
        tips.SetToolTip(rAddStyle, "Stil-Extra (LoRA) diesem Rezept hinzufügen – die KI kann ihn dann mit dem Parameter stil wählen");
        rDefaultStyle = Dropdown(S(210));
        tips.SetToolTip(rDefaultStyle, "Dieser Stil wird immer genommen, wenn im Chat kein anderer genannt wird");
        rStyleHint = Dimmed("");
        rRecipeStyles = Dimmed("");
        var rStyleBlock = Column();
        rStyleBlock.Controls.AddRange(new Control[]
        {
            Section("Stile"), rRecipeStyles, rStyles, TextLine(rNewStyle, rAddStyle),
            TextLine(new Label { Text = "Standard-Stil", AutoSize = true, ForeColor = ThemeColors.Dimmed, Margin = new Padding(0, S(5), S(8), 0) }, rDefaultStyle),
            rStyleHint,
        });
        var rLeft = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Margin = new Padding(0, 0, S(18), 0) };
        rLeft.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rLeft.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        rLeft.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rLeft.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rLeft.Controls.Add(Section("Modelldateien"), 0, 0);
        rLeft.Controls.Add(rFiles, 0, 1);
        rLeft.Controls.Add(TextLine(rFilesInfo, rLoadMissing), 0, 2);
        rLeft.Controls.Add(rStyleBlock, 0, 3);

        rOn = MakeCheckBox("Eingeschaltet – der Bild-MCP bietet das Rezept an");
        rDefault = MakeCheckBox("Standard im Bereich");
        tips.SetToolTip(rDefault, "Wird genommen, wenn im Chat kein Rezept genannt ist. Die anderen Rezepte des Bereichs verlieren dann den Standard.");
        rSampler = new TableLayoutPanel { AutoSize = true, ColumnCount = 6, Margin = new Padding(0, S(4), 0, 0) };
        for (int c = 0; c < 6; c++) rSampler.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        rRecipeValues = MakeButton("Werte aus dem Rezept", ThemeColors.Surface);
        tips.SetToolTip(rRecipeValues, "Eigene Sampler-Werte verwerfen (gilt nach dem Speichern)");
        var rTop = Column();
        rTop.Controls.AddRange(new Control[]
        {
            Section("Einstellungen"), rOn, rDefault,
            Section("Sampler"), Dimmed("Gelb = eigener Wert statt Rezeptwert. Mehr Schritte = genauer, aber langsamer."),
            rSampler, TextLine(rRecipeValues),
        });
        rHint = new TextBox
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, BorderStyle = BorderStyle.None,
            BackColor = ThemeColors.Surface, ForeColor = ThemeColors.Text, Margin = new Padding(0, S(4), 0, 0), MinimumSize = new Size(0, S(60)),
        };
        tips.SetToolTip(rHint, "So schreibt die KI im Chat den Prompt für dieses Rezept (steht in recipe.json, Feld prompt_hint)");
        var rRight = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = new Padding(0) };
        rRight.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rRight.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rRight.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        rRight.Controls.Add(rTop, 0, 0);
        rRight.Controls.Add(Section("Prompt-Hinweis für die KI"), 0, 1);
        rRight.Controls.Add(rHint, 0, 2);

        var rMiddle = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        rMiddle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));
        rMiddle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));
        rMiddle.Controls.Add(rLeft, 0, 0);
        rMiddle.Controls.Add(rRight, 1, 0);

        rSave = MakeButton("Speichern", ThemeColors.AccentDark);
        rDiscard = MakeButton("Verwerfen", ThemeColors.Surface);
        rFolder = MakeButton("Rezept-Ordner öffnen", ThemeColors.Surface);
        rCopy = MakeButton("Kopieren …", ThemeColors.Surface);
        tips.SetToolTip(rCopy, "Eigenes Rezept auf Basis von diesem anlegen (z. B. mit festem Stil oder anderen Sampler-Werten)");
        rRemove = MakeButton("Entfernen …", ThemeColors.Red);
        rStatus = StatusLabel();
        recipePanel = ThreePart(rHeader, rMiddle, BottomBar(rStatus, rSave, rDiscard, rCopy, rFolder, rRemove));

        // ================= Datei =================
        dTitle = Title();
        dSubtitle = Dimmed("");
        dChips = Chips();
        var dHeader = Column();
        dHeader.Controls.AddRange(new Control[] { dTitle, dSubtitle, dChips });
        dUsers = new ListBox
        {
            Dock = DockStyle.Fill, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = S(30), BackColor = ThemeColors.Surface, ForeColor = ThemeColors.Text,
            BorderStyle = BorderStyle.None, IntegralHeight = false, Margin = new Padding(0, S(4), 0, 0),
        };
        tips.SetToolTip(dUsers, "Doppelklick: Rezept bzw. Figur zeigen");
        dSource = new Label { AutoSize = true, ForeColor = ThemeColors.Text, Margin = new Padding(0, S(4), 0, 0) };
        dPage = Link("");
        var dLeft = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = new Padding(0, 0, S(24), 0) };
        dLeft.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        dLeft.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        dLeft.Controls.Add(Section("Genutzt von"), 0, 0);
        dLeft.Controls.Add(dUsers, 0, 1);
        var dRight = Column();
        dRight.Controls.AddRange(new Control[] { Section("Quelle"), dSource, dPage });
        var dMiddle = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        dMiddle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
        dMiddle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
        dMiddle.Controls.Add(dLeft, 0, 0);
        dMiddle.Controls.Add(dRight, 1, 0);
        dLoad = MakeButton("Herunterladen", ThemeColors.AccentDark);
        dVerify = MakeButton("Prüfsumme prüfen", ThemeColors.Surface);
        dExplorer = MakeButton("Im Explorer zeigen", ThemeColors.Surface);
        dDelete = MakeButton("In den Papierkorb …", ThemeColors.Red);
        tips.SetToolTip(dVerify, "SHA256 der Datei mit der bekannten Prüfsumme vergleichen (findet beschädigte Downloads)");
        dStatus = StatusLabel();
        filePanel = ThreePart(dHeader, dMiddle, BottomBar(dStatus, dLoad, dVerify, dExplorer, dDelete));

        // ================= Figur =================
        fTitle = Title();
        fSubtitle = Dimmed("");
        var fHeader = Column();
        fHeader.Controls.AddRange(new Control[] { fTitle, fSubtitle });
        fLabel = Input("Anzeigename", S(420));
        fAliases = Input("weitere Namen, mit Komma getrennt", S(420));
        fAdult = MakeCheckBox("eindeutig erwachsen");
        tips.SetToolTip(fAdult, "Nur dann darf die Figur in NSFW-Rezepten vorkommen.");
        fDescription = Multiline("Tags für Rezepte ohne passende LoRA, z. B. 1girl, short silver hair, green eyes", 2);
        fOutfits = Multiline("je Zeile:  name: tags   (standard: … wird automatisch gesetzt)", 4);
        var fTable = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Margin = new Padding(0, S(4), 0, 0) };
        fTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        fTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        int fr = 0;
        void FRow(string t, Control c)
        {
            fTable.Controls.Add(new Label { Text = t, AutoSize = true, ForeColor = ThemeColors.Dimmed, Anchor = AnchorStyles.Left | AnchorStyles.Top, Margin = new Padding(0, S(6), S(14), S(3)) }, 0, fr);
            c.Margin = new Padding(0, S(3), 0, S(3));
            fTable.Controls.Add(c, 1, fr++);
        }
        FRow("Anzeigename", fLabel);
        FRow("Aliase", fAliases);
        FRow("Alter", fAdult);
        FRow("Beschreibung", fDescription);
        FRow("Outfits", fOutfits);
        fLoras = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
        var fLeft = Column();
        fLeft.Controls.AddRange(new Control[] { Section("Figur"), fTable, Section("LoRAs je Modell-Familie"), fLoras });
        fImage = new PictureBox { Size = new Size(S(300), S(300)), SizeMode = PictureBoxSizeMode.Zoom, BackColor = ThemeColors.Surface, Margin = new Padding(0, S(48), 0, 0) };
        var fMiddle = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        fMiddle.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        fMiddle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        fMiddle.Controls.Add(fLeft, 0, 0);
        fMiddle.Controls.Add(fImage, 1, 0);
        fLeft.Margin = new Padding(0, 0, S(28), 0);
        fSave = MakeButton("Speichern", ThemeColors.AccentDark);
        fDiscard = MakeButton("Verwerfen", ThemeColors.Surface);
        fFolder = MakeButton("Figur-Ordner öffnen", ThemeColors.Surface);
        fRemove = MakeButton("Entfernen …", ThemeColors.Red);
        fStatus = StatusLabel();
        characterPanel = ThreePart(fHeader, fMiddle, BottomBar(fStatus, fSave, fDiscard, fFolder, fRemove));

        // ================= Extra =================
        xTitle = Title();
        xSubtitle = Dimmed("");
        var xHeader = Column();
        xHeader.Controls.AddRange(new Control[] { xTitle, xSubtitle });
        xLabel = Input("Anzeigename", S(420));
        xKind = Dropdown(S(200));
        xDescription = Multiline("Wofür? Hilft der KI beim Auswählen, z. B. „französisches Dienstmädchenkleid mit Rüschen“", 2);
        xTags = Input("Tags für Familien ohne passende LoRA (leer = dann Fehlermeldung an die KI)", S(420));
        var xTable = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Margin = new Padding(0, S(4), 0, 0) };
        xTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        xTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        int xr = 0;
        void XRow(string t, Control c)
        {
            xTable.Controls.Add(new Label { Text = t, AutoSize = true, ForeColor = ThemeColors.Dimmed, Anchor = AnchorStyles.Left | AnchorStyles.Top, Margin = new Padding(0, S(6), S(14), S(3)) }, 0, xr);
            c.Margin = new Padding(0, S(3), 0, S(3));
            xTable.Controls.Add(c, 1, xr++);
        }
        XRow("Anzeigename", xLabel);
        XRow("Art", xKind);
        XRow("Beschreibung", xDescription);
        XRow("Ersatz-Tags", xTags);
        xLoras = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
        var xMiddle = Column();
        xMiddle.Controls.AddRange(new Control[]
        {
            Section("Extra"), xTable, Section("LoRAs je Modell-Familie"), xLoras,
            Dimmed("Im Chat: Parameter extras (z. B. „extras: french_maid_dress“). Bei Figuren auch als Outfit: „maid: extra:french_maid_dress, white thighhighs“."),
        });
        xSave = MakeButton("Speichern", ThemeColors.AccentDark);
        xDiscard = MakeButton("Verwerfen", ThemeColors.Surface);
        xFolder = MakeButton("Extra-Ordner öffnen", ThemeColors.Surface);
        xRemove = MakeButton("Entfernen …", ThemeColors.Red);
        xStatus = StatusLabel();
        extraPanel = ThreePart(xHeader, xMiddle, BottomBar(xStatus, xSave, xDiscard, xFolder, xRemove));

        // ================= Lade-Leiste (unten, nur während eines Auftrags) =================
        loadStrip = new Panel { Dock = DockStyle.Bottom, Height = S(44), Padding = new Padding(S(16), S(6), S(16), S(8)), Visible = false, BackColor = ThemeColors.Surface };
        loadText = new Label { Dock = DockStyle.Top, AutoSize = false, Height = S(20), ForeColor = ThemeColors.Text };
        loadBar = new ProgressLine { Dock = DockStyle.Bottom, Height = S(8), Maximum = 1000, Style = ProgressBarStyle.Continuous };
        loadStop = MakeButton("Abbrechen", ThemeColors.Surface);
        loadStop.Dock = DockStyle.Right;
        loadStop.AutoSize = false;
        loadStop.Width = S(110);
        var loadInner = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 0, S(12), 0) };
        loadInner.Controls.Add(loadText);
        loadInner.Controls.Add(loadBar);
        loadStrip.Controls.Add(loadInner);
        loadStrip.Controls.Add(loadStop);

        foreach (Control c in new Control[] { recipePanel, filePanel, characterPanel, extraPanel }) { c.Visible = false; right.Controls.Add(c); }
        Controls.Add(right);
        Controls.Add(left);
        Controls.Add(top2);
        Controls.Add(loadStrip);

        // ---------------- Ereignisse
        list.MeasureItem += (_, e) => e.ItemHeight = e.Index >= 0 && e.Index < list.Items.Count && list.Items[e.Index] is Header ? S(34) : S(50);
        list.DrawItem += DrawList;
        list.SelectedIndexChanged += (_, _) => SelectionChanged();
        filter.TextChanged += (_, _) => FillList();
        linksA.Click += async (_, _) => await LinksAAsync();
        linksB.Click += async (_, _) => await LinksBAsync();

        rFiles.DrawItem += DrawRecipeFile;
        rFiles.DoubleClick += (_, _) => { if (rFiles.SelectedItem is CatalogFile d) Jump(View.Models, d.Key); };
        rLoadMissing.Click += (_, _) => { if (current is RecipeItem rp) LoadMissing(data.FilesOf(rp.R).Where(d => !d.Exists)); };
        rOn.CheckedChanged += (_, _) => MarkChanged();
        rDefault.CheckedChanged += (_, _) => MarkChanged();
        rRecipeValues.Click += (_, _) => SamplerRecipeValues();
        rSave.Click += async (_, _) => await SaveRecipeAsync();
        rDiscard.Click += (_, _) => { if (current != null) Display(current); };
        rFolder.Click += (_, _) => { if (current is RecipeItem rp) InExplorer(rp.R.Folder); };

        dUsers.DrawItem += DrawUsers;
        dUsers.DoubleClick += (_, _) =>
        {
            if (dUsers.SelectedItem is CatalogRecipe r) Jump(View.Recipes, r.Name);
            else if (dUsers.SelectedItem is CatalogCharacter f) Jump(View.Characters, f.Name);
            else if (dUsers.SelectedItem is CatalogExtra x) Jump(View.Extras, x.Name);
        };
        dPage.LinkClicked += (_, _) => { if (dPage.Tag is string u) Open(u); };
        dLoad.Click += (_, _) => { if (current is FileItem dp) LoadMissing(new[] { dp.D }); };
        dVerify.Click += (_, _) => { if (current is FileItem dp) Check(dp.D); };
        dExplorer.Click += (_, _) => { if (current is FileItem dp) InExplorer(dp.D.FullPath); };
        dDelete.Click += async (_, _) => await DeleteFileAsync();

        foreach (Control c in new Control[] { fLabel, fAliases, fDescription, fOutfits }) c.TextChanged += (_, _) => MarkChanged();
        fAdult.CheckedChanged += (_, _) => MarkChanged();
        fSave.Click += async (_, _) => await SaveCharacterAsync();
        fDiscard.Click += (_, _) => { if (current != null) Display(current); };
        fFolder.Click += (_, _) => { if (current is CharacterItem fp) InExplorer(fp.F.Folder); };
        fRemove.Click += async (_, _) => await RemoveCharacterAsync();

        foreach (Control c in new Control[] { xLabel, xDescription, xTags }) c.TextChanged += (_, _) => MarkChanged();
        xKind.SelectedIndexChanged += (_, _) => MarkChanged();
        xSave.Click += async (_, _) => await SaveExtraAsync();
        xDiscard.Click += (_, _) => { if (current != null) Display(current); };
        xFolder.Click += (_, _) => { if (current is ExtraItem xp) InExplorer(xp.X.Folder); };
        xRemove.Click += async (_, _) => await RemoveExtraAsync();

        rAddStyle.Click += (_, _) => AddStyle();
        rDefaultStyle.SelectedIndexChanged += (_, _) => MarkChanged();
        rCopy.Click += async (_, _) => await CopyRecipeAsync();
        rRemove.Click += async (_, _) => await RemoveRecipeAsync();

        loadStop.Click += (_, _) => { queue.Clear(); running?.Cancel(); };
        right.SizeChanged += (_, _) => AdjustWidths();
        Shown += async (_, _) => { SwitchView(view, false); await ReloadAsync(); };
    }

    /// <summary>Gleich beim Öffnen einen Reiter zeigen (z. B. „Modelle“).</summary>
    public void StartView(string name)
    {
        if (Enum.TryParse(name, out View a)) view = a;
    }

    // ================================================================== Aufbau-Helfer

    private Label Title() => new() { AutoSize = true, Font = new Font("Segoe UI Semibold", 15f), Margin = new Padding(0) };
    private FlowLayoutPanel Chips() => new() { AutoSize = true, WrapContents = true, Margin = new Padding(0, S(8), 0, 0) };
    private Label StatusLabel() => new() { AutoSize = true, ForeColor = ThemeColors.Dimmed, Margin = new Padding(0, S(8), 0, 0) };
    private LinkLabel Link(string t) => new() { Text = t, AutoSize = true, LinkColor = ThemeColors.Accent, ActiveLinkColor = ThemeColors.Text, Margin = new Padding(0, S(4), 0, 0) };
    private CheckBox MakeCheckBox(string t) => new() { Text = t, AutoSize = true, ForeColor = ThemeColors.Text, Margin = new Padding(0, S(6), 0, 0) };

    private TextBox Multiline(string hint, int lines)
    {
        var t = Input(hint, S(420));
        t.Multiline = true;
        t.ScrollBars = ScrollBars.Vertical;
        t.Height = t.Font.Height * lines + S(10);
        return t;
    }

    /// <summary>Höhe der Knöpfe unten – links (unter der Liste) und rechts gleich, damit sie auf einer Linie stehen.</summary>
    private int BottomButtonHeight => S(38);

    /// <summary>Statuszeile, darunter die Knöpfe: so schließen die Knöpfe unten bündig mit denen unter der Liste ab.</summary>
    private FlowLayoutPanel BottomBar(Label status, params Button[] buttons)
    {
        foreach (Button b in buttons) b.MinimumSize = new Size(0, BottomButtonHeight);
        var z = TextLine(buttons);
        z.Margin = new Padding(0, S(6), 0, 0);
        var u = Column();
        u.Controls.AddRange(new Control[] { status, z });
        return u;
    }

    private static TableLayoutPanel ThreePart(Control header, Control middle, Control bottom)
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        t.Controls.Add(header, 0, 0);
        t.Controls.Add(middle, 0, 1);
        t.Controls.Add(bottom, 0, 2);
        return t;
    }

    /// <summary>"civitai.com/models/123 (…), Stärke …" → "https://civitai.com/models/123"; null, wenn keine Adresse drinsteht.</summary>
    private static string? CivitaiUrl(string text)
    {
        var m = System.Text.RegularExpressions.Regex.Match(text, @"(?:https?://)?(?:www\.)?(civitai\.(?:com|green)/[^\s,;)]+|huggingface\.co/[^\s,;)]+)");
        return m.Success ? "https://" + m.Groups[1].Value : null;
    }

    private void AdjustWidths()
    {
        int w = Math.Max(S(300), right.ClientSize.Width - right.Padding.Horizontal - S(4));
        foreach (Control c in new Control[] { rChips, rUsage, rMissingNodes, rStatus, dChips, dStatus, fStatus })
            c.MaximumSize = new Size(w, 0);
        dSource.MaximumSize = new Size(Math.Max(S(250), w * 45 / 100 - S(10)), 0);
        int left = Math.Max(S(250), w * 38 / 100 - S(24));   // linke Spalte des Rezepts (38 %, Abstand rechts)
        rStyles.MaximumSize = new Size(left, 0);
        rRecipeStyles.MaximumSize = new Size(left, 0);
        rStyleHint.MaximumSize = new Size(left, 0);
    }

    private void Report(Label l, string text, Color color)
    {
        l.Text = text;
        l.ForeColor = color;
    }

    // ================================================================== Laden & Liste

    private async Task ReloadAsync(string? selection = null)
    {
        selection ??= Key(current);
        headerInfo.Text = "lese Rezepte und Modelle …";
        try { data = await ImageCatalog.ReadAsync(); }
        catch (Exception ex) { headerInfo.Text = ex.Message; headerInfo.ForeColor = ThemeColors.Red; return; }
        if (IsDisposed) return;
        long sum = data.Files.Values.Where(d => d.Exists).Sum(d => d.Size);
        int missing = data.Missing.Count();
        headerInfo.ForeColor = ThemeColors.Dimmed;
        headerInfo.Text = $"{data.Recipes.Count} Rezepte ({data.Recipes.Count(r => r.Disabled)} aus)  ·  {data.Files.Values.Count(d => d.Exists)} Modelle, {Gb(sum)}" +
                        (missing > 0 ? $"  ·  {missing} fehlen" : "") + $"  ·  {data.Characters.Count} Figuren";
        current = null;
        changed = false;
        FillList(selection);
    }

    private static string? Key(Item? p) => p switch
    {
        RecipeItem r => r.R.Name, FileItem d => d.D.Key, CharacterItem f => f.F.Name, ExtraItem x => "x:" + x.X.Name, _ => null,
    };

    private void SwitchView(View a, bool fill = true)
    {
        if (fill && !DiscardOk()) return;
        view = a;
        for (int i = 0; i < 4; i++)
        {
            tabs[i].BackColor = i == (int)a ? ThemeColors.AccentDark : ThemeColors.Surface;
            tabs[i].FlatAppearance.BorderColor = i == (int)a ? ThemeColors.Accent : ThemeColors.Border;
        }
        (linksA.Text, linksB.Text) = a switch
        {
            View.Recipes => ("Alle fehlenden laden", "Rezepte-Ordner"),
            View.Models => ("+ Von Adresse …", "+ Datei …"),
            View.Characters => ("+ Von Civitai …", "+ LoRA-Datei …"),
            _ => ("+ Von Civitai …", "Extras-Ordner"),
        };
        filter.Text = "";
        changed = false;
        if (fill) FillList();
    }

    private void FillList(string? selection = null)
    {
        selection ??= Key(current);
        string f = filter.Text.Trim();
        bool Fits(params string?[] t) => f.Length == 0 || t.Any(x => x?.Contains(f, StringComparison.OrdinalIgnoreCase) == true);
        var entries = new List<Item>();
        switch (view)
        {
            case View.Recipes:
                foreach (var g in data.Recipes.Where(r => Fits(r.Name, r.Title, r.Model, r.Area)).GroupBy(r => r.Area))
                {
                    entries.Add(new Header { Text = $"{g.Key.ToUpperInvariant().Replace('_', ' ')}  ·  {g.Count()}" });
                    entries.AddRange(g.OrderBy(r => r.Disabled).ThenByDescending(r => r.IsDefault).ThenBy(r => r.Name).Select(r => new RecipeItem { R = r }));
                }
                linksA.Enabled = data.Missing.Any(d => d.Url != null) && running == null;
                break;
            case View.Models:
                foreach (var g in data.Files.Values.Where(d => Fits(d.FileName, d.Folder)).GroupBy(d => d.Folder).OrderBy(g => g.Key))
                {
                    entries.Add(new Header { Text = $"{g.Key.ToUpperInvariant()}  ·  {Gb(g.Where(d => d.Exists).Sum(d => d.Size))}" });
                    entries.AddRange(g.OrderBy(d => d.Exists).ThenBy(d => d.FileName, StringComparer.OrdinalIgnoreCase).Select(d => new FileItem { D = d }));
                }
                linksA.Enabled = running == null;
                break;
            case View.Characters:
                entries.AddRange(data.Characters.Where(x => Fits(x.Name, x.Label)).Select(x => new CharacterItem { F = x }));
                linksA.Enabled = true;
                break;
            default:
                foreach (var g in data.Extras.Where(x => Fits(x.Name, x.Label, x.Kind)).GroupBy(x => x.Kind).OrderBy(g => g.Key))
                {
                    entries.Add(new Header { Text = $"{(data.ExtraKinds.GetValueOrDefault(g.Key) ?? g.Key).ToUpperInvariant()}  ·  {g.Count()}" });
                    entries.AddRange(g.OrderBy(x => x.Label).Select(x => new ExtraItem { X = x }));
                }
                linksA.Enabled = true;
                break;
        }
        switching = true;
        list.BeginUpdate();
        list.Items.Clear();
        foreach (Item p in entries) list.Items.Add(p);
        list.EndUpdate();
        int i = entries.FindIndex(p => Key(p) == selection);
        if (i < 0) i = entries.FindIndex(p => p is not Header);
        lastSelection = -1;
        switching = false;
        if (i >= 0) list.SelectedIndex = i;
        else { current = null; foreach (Control c in new Control[] { recipePanel, filePanel, characterPanel, extraPanel }) c.Visible = false; }
    }

    private void Jump(View a, string key)
    {
        if (!DiscardOk()) return;
        changed = false;
        SwitchView(a, false);
        FillList(key);
    }

    private bool DiscardOk() =>
        !changed || MessageBox.Show(this, "Die Änderungen sind noch nicht gespeichert. Verwerfen?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;

    private void SelectionChanged()
    {
        if (switching) return;
        int i = list.SelectedIndex;
        if (i < 0 || i >= list.Items.Count) return;
        if (list.Items[i] is Header || (i != lastSelection && !DiscardOk()))
        {
            switching = true;
            list.SelectedIndex = lastSelection >= 0 && lastSelection < list.Items.Count ? lastSelection : -1;
            switching = false;
            return;
        }
        lastSelection = i;
        Display((Item)list.Items[i]);
    }

    private void DrawList(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= list.Items.Count) return;
        object item = list.Items[e.Index];
        if (item is Header k) { DrawHeader(e, k.Text); return; }
        bool selected = (e.State & DrawItemState.Selected) != 0;
        switch (item)
        {
            case RecipeItem { R: var r }:
            {
                int missing = data.FilesOf(r).Count(d => !d.Exists) + r.MissingNodes.Count;
                bool adjusted = r.Sampler.Any(s => s.Local.Count > 0);
                string z2 = $"{r.Name}" + (adjusted ? "  ·  angepasst" : "") + (r.Nsfw ? "  ·  NSFW" : "");
                string right = r.Disabled ? "aus" : missing > 0 ? $"fehlt {missing}" : r.IsDefault ? "★ Standard" : "";
                Color color = r.Disabled ? ThemeColors.Dimmed : missing > 0 ? ThemeColors.Red : ThemeColors.Yellow;
                DrawEntry(e, selected, r.Title.Length > 0 ? r.Title : r.Name, z2, right, color, missing > 0 && !r.Disabled ? ThemeColors.Red : Color.Empty);
                break;
            }
            case FileItem { D: var d }:
            {
                string usage2 = !d.Exists ? (d.Url != null ? "fehlt – Quelle bekannt" : "fehlt – keine Quelle")
                               : d.Internal ? "ComfyUI intern"
                               : d.Recipes.Count > 0 ? $"{d.Recipes.Count} Rezept{(d.Recipes.Count == 1 ? "" : "e")}" + (d.Characters.Count > 0 ? $" · Figur {string.Join(", ", d.Characters)}" : "")
                               : d.Characters.Count > 0 ? "Figur " + string.Join(", ", d.Characters)
                               : d.Extras.Count > 0 ? "Extra " + string.Join(", ", d.Extras) : "ungenutzt";
                string sub = d.FileName.Contains('/') ? d.FileName[..d.FileName.LastIndexOf('/')] + "/  ·  " : "";
                Color entry = !d.Exists ? ThemeColors.Red : !d.Used && !d.Internal ? ThemeColors.Yellow : Color.Empty;
                DrawEntry(e, selected, d.Name, sub + usage2, d.Size > 0 ? Gb(d.Size) : "", d.Exists ? ThemeColors.Dimmed : ThemeColors.Red, entry);
                break;
            }
            case CharacterItem { F: var f }:
            {
                bool missing = f.Loras.Any(l => !l.Exists);
                string z2 = f.Loras.Count == 0 ? "keine LoRA – nur Beschreibung" : string.Join(", ", f.Loras.Select(l => l.Family)) + (missing ? "  ·  LoRA fehlt" : "");
                DrawEntry(e, selected, f.Label, z2, f.Name, ThemeColors.Dimmed, missing ? ThemeColors.Red : Color.Empty);
                break;
            }
            case ExtraItem { X: var x }:
            {
                bool missing = x.Loras.Any(l => !l.Exists);
                string z2 = x.Loras.Count == 0 ? "keine LoRA" : string.Join(", ", x.Loras.Select(l => l.Family)) + (missing ? "  ·  LoRA fehlt" : "");
                DrawEntry(e, selected, x.Label, z2, x.Name, ThemeColors.Dimmed, missing ? ThemeColors.Red : Color.Empty);
                break;
            }
        }
    }

    // ================================================================== Anzeigen

    private void Display(Item p)
    {
        current = p;
        filling = true;
        try
        {
            recipePanel.Visible = p is RecipeItem;
            filePanel.Visible = p is FileItem;
            characterPanel.Visible = p is CharacterItem;
            extraPanel.Visible = p is ExtraItem;
            switch (p)
            {
                case RecipeItem rp: ShowRecipe(rp.R); break;
                case FileItem dp: ShowFile(dp.D); break;
                case CharacterItem fp: ShowCharacter(fp.F); break;
                case ExtraItem xp: ShowExtra(xp.X); break;
            }
        }
        finally { filling = false; }
        changed = false;
        rSave.Enabled = rDiscard.Enabled = fSave.Enabled = fDiscard.Enabled = xSave.Enabled = xDiscard.Enabled = false;
        AdjustWidths();
        ClearMarker(right);
    }

    private void MarkChanged()
    {
        if (filling) return;
        changed = true;
        rSave.Enabled = rDiscard.Enabled = fSave.Enabled = fDiscard.Enabled = xSave.Enabled = xDiscard.Enabled = true;
    }

    // ---------------------------------------------------------------- Rezept

    private void ShowRecipe(CatalogRecipe r)
    {
        rTitle.Text = r.Title.Length > 0 ? r.Title : r.Name;
        rSubtitle.Text = $"{r.Name}  ·  Bereich {r.Area}";
        rChips.Controls.Clear();
        rChips.Controls.Add(Chip(r.Family, ThemeColors.Text, "Modell-Familie"));
        rChips.Controls.Add(Chip("Stufe " + (r.Tier == "fast" ? "schnell" : r.Tier),ThemeColors.Text, r.Tier == "high" ? "2K bis 8K, dauert länger" : null));
        rChips.Controls.Add(r.Status == "tested" ? Chip("getestet ✓", ThemeColors.Green) : Chip(r.Status switch { "" or "untested" => "ungetestet", "planned" => "geplant", var s => s }, ThemeColors.Dimmed));
        if (r.InputImage) rChips.Controls.Add(Chip("braucht Eingabebild", ThemeColors.Blue));
        if (r.Nsfw) rChips.Controls.Add(Chip("NSFW", ThemeColors.Red, "Nur über das Werkzeug bild_nsfw und nur mit erwachsenen Figuren"));
        if (r.IsDefault) rChips.Controls.Add(Chip("★ Standard", ThemeColors.Yellow, "Wird genommen, wenn im Chat kein Rezept genannt ist"));
        if (r.Disabled) rChips.Controls.Add(Chip("ausgeschaltet", ThemeColors.Dimmed));
        if (r.Styles.Count > 0) rChips.Controls.Add(Chip("Stile: " + string.Join(", ", r.Styles), ThemeColors.Dimmed));
        rUsage.Text = r.Usage;
        rHint.Text = r.PromptHint.Length > 0 ? r.PromptHint.Replace("\n", "\r\n") : "– kein Hinweis im Steckbrief –";
        rMissingNodes.Visible = r.MissingNodes.Count > 0;
        rMissingNodes.Text = "Es fehlen ComfyUI-Zusatzknoten: " + string.Join(", ", r.MissingNodes) + " (Local KI Manager verknüpft eigene Knoten beim Start; andere über den ComfyUI-Manager installieren).";

        rFiles.Items.Clear();
        List<CatalogFile> files = data.FilesOf(r).ToList();
        foreach (CatalogFile d in files) rFiles.Items.Add(d);
        List<CatalogFile> missing = files.Where(d => !d.Exists).ToList();
        rFilesInfo.Text = $"zusammen {Gb(files.Sum(d => d.Size))}" + (missing.Count > 0 ? $"  ·  es fehlen {missing.Count} ({Gb(missing.Sum(d => d.Size))})" : "  ·  alles da");
        rFilesInfo.ForeColor = missing.Count > 0 ? ThemeColors.Red : ThemeColors.Dimmed;
        rLoadMissing.Visible = missing.Count > 0;
        rLoadMissing.Enabled = missing.Any(d => d.Url != null) && running == null;

        rOn.Checked = !r.Disabled;
        rDefault.Text = $"Standard im Bereich „{r.Area}“";
        rDefault.Checked = r.IsDefault;
        BuildSampler(r);
        ownStyles = r.OwnStyles.Select(n => (n, n)).ToList();
        BuildStyles(r);
        rDefaultStyle.SelectedIndex = r.DefaultStyle == r.DefaultStyleRecipe ? 0
            : r.DefaultStyle.Length == 0 ? 1 : Math.Max(0, rDefaultStyle.Items.IndexOf(r.DefaultStyle));
        rRemove.Visible = r.IsOwn;
        Report(rStatus, "", ThemeColors.Dimmed);
    }

    private void BuildSampler(CatalogRecipe r)
    {
        rSampler.SuspendLayout();
        rSampler.Controls.Clear();
        rSampler.RowStyles.Clear();
        samplerFields.Clear();
        string[] columns = { "Knoten", "Schritte", "CFG", "Sampler", "Scheduler", "Denoise" };
        for (int c = 0; c < columns.Length; c++)
            rSampler.Controls.Add(new Label { Text = columns[c], AutoSize = true, ForeColor = ThemeColors.Dimmed, Margin = new Padding(0, 0, S(6), S(2)) }, c, 0);
        bool multipleWf = r.Sampler.Select(s => s.Workflow).Distinct().Count() > 1;
        int textLine = 1;
        foreach (CatalogSampler s in r.Sampler)
        {
            // Haupt-Workflow ohne Vorsilbe, Varianten (workflow_photo.json) mit "photo: "
            string name = (multipleWf && s.Workflow != "workflow.json" ? Path.GetFileNameWithoutExtension(s.Workflow).Replace("workflow_", "") + ": " : "") + Short(s.NodeType) + " " + s.Id;
            var l = new Label { Text = name, AutoSize = true, ForeColor = ThemeColors.Text, Anchor = AnchorStyles.Left, Margin = new Padding(0, S(3), S(10), S(3)) };
            Skin.Tip(new ToolTip()).SetToolTip(l, $"{s.NodeType} (Knoten {s.Id} in {s.Workflow})");
            rSampler.Controls.Add(l, 0, textLine);
            int column = 1;
            foreach (string fieldControl in new[] { "steps", "cfg", "sampler_name", "scheduler", "denoise" })
            {
                if (s.Values.TryGetValue(fieldControl, out object? original))
                {
                    object val = s.Local.GetValueOrDefault(fieldControl) ?? original;
                    Control c = Field(fieldControl, val);
                    c.Anchor = AnchorStyles.Left;
                    c.Margin = new Padding(0, S(2), S(6), S(2));
                    Mark(c, s, fieldControl);
                    if (c is NumberBox n) n.ValueChanged += (_, _) => { Mark(c, s, fieldControl); MarkChanged(); };
                    else c.TextChanged += (_, _) => { Mark(c, s, fieldControl); MarkChanged(); };
                    rSampler.Controls.Add(c, column, textLine);
                    samplerFields.Add((s, fieldControl, c));
                }
                column++;
            }
            textLine++;
        }
        if (r.Sampler.Count == 0)
            rSampler.Controls.Add(new Label { Text = "Dieses Rezept hat keine einstellbaren Sampler-Werte.", AutoSize = true, ForeColor = ThemeColors.Dimmed }, 0, 1);
        rSampler.ResumeLayout();
        rRecipeValues.Enabled = r.Sampler.Any(s => s.Local.Count > 0);
    }

    private static string Short(string type) => type switch
    {
        "KSamplerSelect" => "Sampler", "CFGGuider" => "CFG", "KSamplerAdvanced" => "KSampler+", _ => type.Replace("Scheduler", "Sched."),
    };

    private Control Field(string fieldControl, object val)
    {
        double z = val is double d ? d : double.TryParse(val.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double p) ? p : 0;
        switch (fieldControl)
        {
            case "steps":
            {
                var n = Number(1, 500);
                n.Width = S(64);
                n.Value = (decimal)Math.Clamp(z, 1, 500);
                return n;
            }
            case "cfg":
            case "denoise":
            {
                var n = Number(0, fieldControl == "cfg" ? 50 : 1);
                n.DecimalPlaces = 2;
                n.Increment = fieldControl == "cfg" ? 0.5m : 0.05m;
                n.Width = S(70);
                n.Value = (decimal)Math.Clamp(z, 0, fieldControl == "cfg" ? 50 : 1);
                return n;
            }
            default:
            {
                var c = new ThemedComboBox { DropDownStyle = ComboBoxStyle.DropDown, Width = S(fieldControl == "sampler_name" ? 120 : 100), BackColor = ThemeColors.Surface, ForeColor = ThemeColors.Text, FlatStyle = FlatStyle.Flat };
                c.Items.AddRange(fieldControl == "sampler_name" ? ImageCatalog.Sampler : ImageCatalog.Scheduler);
                c.Text = val.ToString();
                return c;
            }
        }
    }

    private static object FieldValue(string fieldControl, Control c) => c is NumberBox n ? (object)(double)n.Value : c.Text.Trim();

    private static bool Same(object a, object b) =>
        a is double x && b is double y ? Math.Abs(x - y) < 1e-6 : string.Equals(a.ToString(), b.ToString(), StringComparison.Ordinal);

    /// <summary>Eigene Werte gelb, Rezeptwerte normal.</summary>
    private static void Mark(Control c, CatalogSampler s, string fieldControl) =>
        c.ForeColor = Same(FieldValue(fieldControl, c), s.Values[fieldControl]) ? ThemeColors.Text : ThemeColors.Yellow;

    private void SamplerRecipeValues()
    {
        foreach (var (s, fieldControl, c) in samplerFields)
        {
            object o = s.Values[fieldControl];
            if (c is NumberBox n) n.Value = Math.Clamp((decimal)(o is double d ? d : 0), n.Minimum, n.Maximum);
            else c.Text = o.ToString();
        }
    }

    private async Task SaveRecipeAsync()
    {
        if (current is not RecipeItem { R: var r }) return;
        try
        {
            var nodes = new Dictionary<(string, string), Dictionary<string, object>>();
            foreach (var (s, fieldControl, c) in samplerFields)
            {
                object w = FieldValue(fieldControl, c);
                if (w is string t && t.Length == 0) continue;
                var k = nodes.TryGetValue((s.Workflow, s.Id), out var exists) ? exists : nodes[(s.Workflow, s.Id)] = new();
                if (!Same(w, s.Values[fieldControl])) k[fieldControl] = w;
            }
            bool? isDefault = rDefault.Checked == r.DefaultRecipe ? null : rDefault.Checked;
            string? stdStyle = rDefaultStyle.SelectedIndex switch { <= 0 => null, 1 => "", _ => rDefaultStyle.SelectedItem as string };
            bool likeRecipe = stdStyle == null || stdStyle == r.DefaultStyleRecipe;
            ImageCatalog.SaveOverride(r.Name, !rOn.Checked, isDefault, nodes,
                ownStyles.Select(x => (x.Name, x.Extra, (double?)null)).ToList(), stdStyle, likeRecipe);
            if (rDefault.Checked && !r.IsDefault) ImageCatalog.DefaultExclusive(data, r);
            changed = false;
            restartImageMcp();
            await ReloadAsync(r.Name);
            Report(rStatus, "Gespeichert in ComfyUI-MCP\\recipes.local.json – der Bild-MCP ist neu gestartet (im Chat ggf. die Werkzeugliste neu laden).", ThemeColors.Green);
        }
        catch (Exception ex) { Report(rStatus, ex.Message, ThemeColors.Red); }
    }

    /// <summary>Stil-Chips (eigene mit ✕), Auswahl passender Stil-Extras, Standard-Stil.</summary>
    private void BuildStyles(CatalogRecipe r)
    {
        bool was = filling;
        filling = true;
        try
        {
            rStyles.Controls.Clear();
            var own = ownStyles.Select(x => x.Name).ToHashSet();
            var fromRecipe = r.Styles.Where(x => !own.Contains(x)).ToList();
            rRecipeStyles.Text = fromRecipe.Count > 0 ? "aus dem Rezept: " + string.Join(", ", fromRecipe) : "aus dem Rezept: keine";
            rRecipeStyles.Margin = new Padding(0, S(2), 0, S(2));
            foreach (var (name, extra) in ownStyles)
            {
                var c = Chip(name + "  ✕", ThemeColors.Accent, "Eigener Stil (Extra „" + extra + "“) – klicken zum Entfernen");
                c.Cursor = Cursors.Hand;
                string n = name;
                c.Click += (_, _) => { ownStyles.RemoveAll(x => x.Name == n); BuildStyles(r); MarkChanged(); };
                rStyles.Controls.Add(c);
            }
            rStyles.Visible = rStyles.Controls.Count > 0;

            rNewStyle.Items.Clear();
            foreach (CatalogExtra x in data.Extras.Where(x => x.Kind == "style" && x.Loras.Any(l => l.Family == r.Family && l.Exists) && !own.Contains(x.Name) && !r.Styles.Contains(x.Name)))
                rNewStyle.Items.Add(new ExtraChoice(x));
            rNewStyle.Parent!.Visible = rNewStyle.Items.Count > 0;
            if (rNewStyle.Items.Count > 0) rNewStyle.SelectedIndex = 0;
            rStyleHint.Text = rNewStyle.Items.Count > 0 ? ""
                : $"Keine (weiteren) Stil-Extras für {r.Family}. Reiter „Extras“ → „+ Von Civitai …“ mit Art „Stil“.";

            object? old = rDefaultStyle.SelectedItem;
            rDefaultStyle.Items.Clear();
            rDefaultStyle.Items.Add(r.DefaultStyleRecipe.Length > 0 ? $"wie im Rezept ({r.DefaultStyleRecipe})" : "wie im Rezept (ohne)");
            rDefaultStyle.Items.Add("ohne");
            foreach (string st in r.Styles.Where(x => !own.Contains(x)).Concat(ownStyles.Select(x => x.Name)).Distinct()) rDefaultStyle.Items.Add(st);
            rDefaultStyle.SelectedIndex = old != null && rDefaultStyle.Items.Contains(old) ? rDefaultStyle.Items.IndexOf(old) : 0;
        }
        finally { filling = was; }
    }

    private sealed record ExtraChoice(CatalogExtra X)
    {
        public override string ToString() => $"{X.Label}  ({X.Name})";
    }

    private void AddStyle()
    {
        if (current is not RecipeItem { R: var r } || rNewStyle.SelectedItem is not ExtraChoice w) return;
        ownStyles.Add((w.X.Name, w.X.Name));
        BuildStyles(r);
        MarkChanged();
        Report(rStatus, $"Stil „{w.X.Name}“ hinzugefügt – „Speichern“ übernimmt ihn. Im Chat: stil = {w.X.Name}, oder als Standard-Stil immer.", ThemeColors.Dimmed);
    }

    private async Task CopyRecipeAsync()
    {
        if (current is not RecipeItem { R: var r }) return;
        if (changed) { Report(rStatus, "Bitte erst speichern oder verwerfen – kopiert wird der gespeicherte Stand.", ThemeColors.Yellow); return; }
        string[] t = r.Name.Split('-');
        string basis = t.Length >= 3 ? $"{t[0]}-{string.Join("-", t[1..^1])}_eigen-{t[^1]}" : r.Name + "-eigen";
        string suggestion = basis;
        for (int i = 2; data.Recipes.Any(x => x.Name == suggestion); i++) suggestion = basis.Replace("_eigen", "_eigen" + i);
        using var d = new CopyDialog(Icon!, suggestion, r.Title + " (eigen)", r.Usage, r.Sampler.Any(s => s.Local.Count > 0) || r.OwnStyles.Count > 0 || r.DefaultStyle != r.DefaultStyleRecipe);
        if (d.ShowDialog(this) != DialogResult.OK) return;
        if (data.Recipes.Any(x => x.Name == d.RecipeName)) { Report(rStatus, $"„{d.RecipeName}“ gibt es schon.", ThemeColors.Red); return; }
        try
        {
            ImageCatalog.CopyRecipe(r, d.RecipeName, d.Title, d.Usage, d.Overrides);
            restartImageMcp();
            await ReloadAsync(d.RecipeName);
            Report(rStatus, $"Eigenes Rezept „{d.RecipeName}“ angelegt (Ordner recipes\\{d.RecipeName}). Der Bild-MCP bietet es im Bereich „{r.Area}“ an.", ThemeColors.Green);
        }
        catch (Exception ex) { Report(rStatus, ex.Message, ThemeColors.Red); }
    }

    private async Task RemoveRecipeAsync()
    {
        if (current is not RecipeItem { R: var r } || !r.IsOwn) return;
        if (MessageBox.Show(this, $"Eigenes Rezept „{r.Name}“ entfernen (Ordner in den Papierkorb)?", Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
        try
        {
            ToRecycleBin(r.Folder);
            ImageCatalog.SaveOverride(r.Name, false, null, new(), new(), null, true);
            changed = false;
            restartImageMcp();
            await ReloadAsync();
        }
        catch (Exception ex) { Report(rStatus, ex.Message, ThemeColors.Red); }
    }

    /// <summary>Name, Titel und Zweck für ein kopiertes Rezept.</summary>
    private sealed class CopyDialog : WindowBase
    {
        private readonly TextBox name, title, usage;
        private readonly CheckBox overrides;
        public string RecipeName => name.Text.Trim().ToLowerInvariant();
        public string Title => title.Text.Trim();
        public string Usage => usage.Text.Trim();
        public bool Overrides => overrides.Checked;

        public CopyDialog(Icon icon, string suggestion, string t, string w, bool hasOverrides) : base("Rezept kopieren", icon)
        {
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(S(18));
            name = Input("modell-zweck-stufe", S(420));
            name.Text = suggestion;
            title = Input("Titel", S(420));
            title.Text = t;
            usage = Input("Wofür? (sieht die KI bei der Auswahl)", S(560));
            usage.Multiline = true;
            usage.Height = usage.Font.Height * 3 + S(10);
            usage.Text = w;
            overrides = new CheckBox { Text = "Eigene Anpassungen (Sampler-Werte, Stile, Standard-Stil) fest übernehmen", AutoSize = true, Checked = hasOverrides, ForeColor = ThemeColors.Text, Margin = new Padding(0, S(8), 0, 0) };
            var error = new Label { AutoSize = true, ForeColor = ThemeColors.Red, Margin = new Padding(0, S(6), 0, 0) };
            var ok = MakeButton("Kopieren", ThemeColors.AccentDark);
            var cancelButton = MakeButton("Abbrechen", ThemeColors.Surface);
            ok.Click += (_, _) =>
            {
                if (!System.Text.RegularExpressions.Regex.IsMatch(RecipeName, @"^[a-z0-9][a-z0-9_]*(-[a-z0-9_]+){2,}$"))
                { error.Text = "Name: modell-zweck-stufe, nur a–z, 0–9 und _ (z. B. illustrious-anime_iwamushi-normal)."; return; }
                if (Title.Length == 0) { error.Text = "Bitte einen Titel angeben."; return; }
                DialogResult = DialogResult.OK;
            };
            cancelButton.Click += (_, _) => DialogResult = DialogResult.Cancel;
            CancelButton = cancelButton;
            Label L(string x) => new() { Text = x, AutoSize = true, ForeColor = ThemeColors.Dimmed, Margin = new Padding(0, S(8), 0, S(2)) };
            var s = Column();
            s.Controls.AddRange(new Control[]
            {
                L("Name (Ordner, auch im Chat nutzbar)"), name, L("Titel"), title, L("Wofür"), usage, overrides,
                Dimmed("Das neue Rezept liegt in ComfyUI-MCP\\recipes und gehört zum selben Bereich. Es ist zunächst nicht Standard."),
                error,
            });
            var k = TextLine(ok, cancelButton);
            k.Margin = new Padding(0, S(12), 0, 0);
            s.Controls.Add(k);
            Controls.Add(s);
        }
    }

    private void DrawRecipeFile(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || rFiles.Items[e.Index] is not CatalogFile d) return;
        Graphics g = e.Graphics;
        Rectangle r = e.Bounds;
        Skin.FillItem(g, r, this, (e.State & DrawItemState.Selected) != 0, ThemeColors.Surface);
        var tf = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        TextRenderer.DrawText(g, d.Exists ? "✓" : "✗", Font, new Rectangle(r.X + S(8), r.Y + S(5), S(20), S(22)), d.Exists ? ThemeColors.Green : ThemeColors.Red, tf);
        using var small = new Font(Font.FontFamily, Font.Size * 0.88f);
        string size = d.Size > 0 ? Gb(d.Size) : "";
        int gb = TextRenderer.MeasureText(size, small).Width + S(8);
        TextRenderer.DrawText(g, d.Name, Font, new Rectangle(r.X + S(30), r.Y + S(5), r.Width - S(30) - gb - S(6), S(22)), ThemeColors.Text, tf);
        string sub = d.Folder + (d.Recipes.Count > 1 ? $"  ·  auch in {d.Recipes.Count - 1} weiteren Rezepten" : "") + (d.Exists ? "" : d.Url != null ? "  ·  fehlt, Quelle bekannt" : "  ·  fehlt, keine Quelle");
        TextRenderer.DrawText(g, sub, small, new Rectangle(r.X + S(30), r.Y + S(25), r.Width - S(36), S(18)), d.Exists ? ThemeColors.Dimmed : ThemeColors.Red, tf);
        TextRenderer.DrawText(g, size, small, new Rectangle(r.Right - gb - S(4), r.Y + S(7), gb, S(20)), d.Exists ? ThemeColors.Dimmed : ThemeColors.Red, tf | TextFormatFlags.Right);
    }

    // ---------------------------------------------------------------- Datei

    private void ShowFile(CatalogFile d)
    {
        dTitle.Text = d.Name;
        dSubtitle.Text = $"models\\{d.Folder}\\{d.FileName.Replace('/', '\\')}" + (d.Size > 0 ? $"  ·  {Gb(d.Size)}" : "");
        dChips.Controls.Clear();
        dChips.Controls.Add(d.Exists ? Chip("vorhanden ✓", ThemeColors.Green) : Chip("fehlt", ThemeColors.Red));
        if (d.Internal) dChips.Controls.Add(Chip("ComfyUI intern", ThemeColors.Dimmed, "Gehört zu ComfyUI selbst (z. B. Vorschau-Decoder) – nicht löschen"));
        else if (!d.Used) dChips.Controls.Add(Chip("von keinem Rezept genutzt", ThemeColors.Yellow, "Kann gelöscht werden, wenn du es nicht selbst in ComfyUI brauchst"));
        if (d.Recipes.Count > 0) dChips.Controls.Add(Chip($"{d.Recipes.Count} Rezept{(d.Recipes.Count == 1 ? "" : "e")}", ThemeColors.Text));
        if (d.Characters.Count > 0) dChips.Controls.Add(Chip("Figur-LoRA", ThemeColors.Blue));
        if (d.Extras.Count > 0) dChips.Controls.Add(Chip("Extra-LoRA", ThemeColors.Blue));
        if (d.License != null) dChips.Controls.Add(Chip("Lizenz " + d.License, ThemeColors.Dimmed));

        dUsers.Items.Clear();
        foreach (string n in d.Recipes) if (data.Recipes.FirstOrDefault(r => r.Name == n) is CatalogRecipe r) dUsers.Items.Add(r);
        foreach (string n in d.Characters) if (data.Characters.FirstOrDefault(f => f.Name == n) is CatalogCharacter f) dUsers.Items.Add(f);
        foreach (string n in d.Extras) if (data.Extras.FirstOrDefault(x => x.Name == n) is CatalogExtra x) dUsers.Items.Add(x);
        if (dUsers.Items.Count == 0) dUsers.Items.Add(d.Internal ? "ComfyUI selbst" : "– niemand –");

        var q = new List<string>();
        if (d.Url != null) q.Add("Download: " + d.Url);
        if (d.Sha256 != null) q.Add("SHA256: " + d.Sha256);
        if (d.License != null) q.Add("Lizenz: " + d.License + " (Details auf der Seite)");
        if (q.Count == 0) q.Add("Keine Quelle in models.json bekannt – die Datei wurde von Hand oder über eine Adresse geladen.");
        dSource.Text = string.Join("\n\n", q);
        string? page = d.Page == null ? null : CivitaiUrl(d.Page) ?? (d.Page.StartsWith("http") ? d.Page : null);
        dPage.Visible = page != null;
        dPage.Text = "Seite öffnen: " + page;
        dPage.Tag = page;

        dLoad.Visible = !d.Exists;
        dLoad.Enabled = d.Url != null && running == null;
        dVerify.Visible = d.Exists && d.Sha256 != null;
        dVerify.Enabled = running == null;
        dExplorer.Enabled = d.Exists;
        dDelete.Visible = d.Exists && !d.Internal;
        Report(dStatus, !d.Exists && d.Url == null ? "Keine Download-Quelle bekannt – Datei von Hand nach " + Path.Combine(data.ModelsFolder, d.Folder) + " legen." : "", ThemeColors.Dimmed);
    }

    private void DrawUsers(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        object o = dUsers.Items[e.Index];
        Skin.FillItem(e.Graphics, e.Bounds, this, (e.State & DrawItemState.Selected) != 0, ThemeColors.Surface);
        (string a, string b) = o switch
        {
            CatalogRecipe r => ("Rezept", $"{r.Title}  ({r.Name})"),
            CatalogCharacter f => ("Figur", f.Label),
            CatalogExtra x => ("Extra", $"{x.Label}  ({data.ExtraKinds.GetValueOrDefault(x.Kind) ?? x.Kind})"),
            _ => ("", o.ToString() ?? ""),
        };
        var tf = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
        TextRenderer.DrawText(e.Graphics, a, Font, new Rectangle(e.Bounds.X + S(8), e.Bounds.Y, S(64), e.Bounds.Height), ThemeColors.Dimmed, tf);
        TextRenderer.DrawText(e.Graphics, b, Font, new Rectangle(e.Bounds.X + S(76), e.Bounds.Y, e.Bounds.Width - S(80), e.Bounds.Height), ThemeColors.Text, tf);
    }

    private async Task DeleteFileAsync()
    {
        if (current is not FileItem { D: var d } || !d.Exists || d.Internal) return;
        string text = $"{d.Name} ({Gb(d.Size)}) in den Papierkorb legen?";
        if (d.Recipes.Count > 0) text += $"\n\nAchtung: {d.Recipes.Count} Rezept(e) brauchen die Datei und funktionieren danach nicht mehr:\n" +
                                         string.Join("\n", d.Recipes.Take(8).Select(n => "  • " + n)) + (d.Recipes.Count > 8 ? "\n  • …" : "");
        if (d.Characters.Count > 0) text += "\n\nDie Figur(en) " + string.Join(", ", d.Characters) + " nutzen sie als LoRA.";
        if (MessageBox.Show(this, text, Text, MessageBoxButtons.OKCancel, d.Used ? MessageBoxIcon.Warning : MessageBoxIcon.Question) != DialogResult.OK) return;
        try
        {
            ToRecycleBin(d.FullPath);
            restartImageMcp();
            await ReloadAsync();
        }
        catch (Exception ex) { Report(dStatus, ex.Message, ThemeColors.Red); }
    }

    // ---------------------------------------------------------------- Figur

    private void ShowCharacter(CatalogCharacter f)
    {
        fTitle.Text = f.Label;
        fSubtitle.Text = $"{f.Name}  ·  characters\\{Path.GetFileName(f.Folder)}\\character.json";
        Report(fStatus, "", ThemeColors.Dimmed);
        JsonObject j;
        try { j = ImageCatalog.ReadCharacter(f); }
        catch (Exception ex) { Report(fStatus, ex.Message, ThemeColors.Red); return; }
        fLabel.Text = j["display_name"]?.ToString() ?? "";
        fAliases.Text = j["aliases"] is JsonArray a ? string.Join(", ", a.Select(x => x?.ToString())) : "";
        fAdult.Checked = j["adult"]?.GetValueKind() == System.Text.Json.JsonValueKind.True;
        fDescription.Text = j["description"]?.ToString() ?? "";
        fOutfits.Text = j["outfits"] is JsonObject o ? string.Join("\r\n", o.Select(x => $"{x.Key}: {x.Value}")) : "";

        BuildLoras(fLoras, f.Loras, f.Label, loraFields, 0.9);
        if (f.Loras.Count == 0) fLoras.Controls.Add(Dimmed("Keine LoRA – die Figur wird nur über die Beschreibung gemalt (begrenzte Ähnlichkeit)."));

        fImage.Image?.Dispose();
        fImage.Image = null;
        fImage.Visible = f.Reference != null && File.Exists(f.Reference);
        if (fImage.Visible)
            try { using var s = File.OpenRead(f.Reference!); fImage.Image = Image.FromStream(s); } catch { fImage.Visible = false; }
    }

    private async Task SaveCharacterAsync()
    {
        if (current is not CharacterItem { F: var f }) return;
        if (fLabel.Text.Trim().Length == 0) { Report(fStatus, "Bitte einen Anzeigenamen angeben.", ThemeColors.Red); return; }
        try
        {
            JsonObject j = ImageCatalog.ReadCharacter(f);
            j["display_name"] = fLabel.Text.Trim();
            j["aliases"] = new JsonArray(fAliases.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => (JsonNode)x).ToArray());
            j["adult"] = fAdult.Checked;
            j["description"] = fDescription.Text.Trim();
            var outfits = new JsonObject();
            foreach (string textLine in fOutfits.Lines)
            {
                int i = textLine.IndexOf(':');
                if (i <= 0) continue;
                outfits[textLine[..i].Trim().ToLowerInvariant()] = textLine[(i + 1)..].Trim();
            }
            j["outfits"] = outfits;
            ApplyLoras(j, loraFields);
            ImageCatalog.WriteCharacter(f, j);
            changed = false;
            restartImageMcp();
            await ReloadAsync(f.Name);
            Report(fStatus, "Gespeichert (vorherige Fassung: character.json.bak) – der Bild-MCP ist neu gestartet.", ThemeColors.Green);
        }
        catch (Exception ex) { Report(fStatus, ex.Message, ThemeColors.Red); }
    }

    /// <summary>Je LoRA: Datei (✓/✗), Stärke, Auslöser und Quelle mit Link „Seite öffnen“ bzw. „Auf Civitai suchen“.</summary>
    private void BuildLoras(FlowLayoutPanel target, List<CatalogLora> loras, string searchName, List<(CatalogLora, NumberBox, TextBox, TextBox)> fields, double _)
    {
        target.Controls.Clear();
        fields.Clear();
        foreach (CatalogLora l in loras)
        {
            var header = new Label
            {
                Text = $"{l.Family}   {(l.Exists ? "✓" : "✗ fehlt:")} {l.FileName}", AutoSize = true, Margin = new Padding(0, S(8), 0, S(2)),
                ForeColor = l.Exists ? ThemeColors.Text : ThemeColors.Red,
            };
            var st = Number(0, 3);
            st.DecimalPlaces = 2;
            st.Increment = 0.05m;
            st.Width = S(70);
            st.Value = (decimal)Math.Clamp(l.Strength, 0, 3);
            var tr = Input("Auslösewörter", S(500));
            tr.Text = l.Trigger;
            var qu = Input("Link zur Download-Seite, z. B. https://civitai.com/models/…", S(500));
            qu.Text = l.Source;
            var link = Link("");
            void SetLink()
            {
                string? url = CivitaiUrl(qu.Text);
                link.Text = url != null ? "Seite öffnen" : "Auf Civitai suchen";
                link.Tag = url ?? "https://civitai.com/search/models?sortBy=models_v9&query=" + Uri.EscapeDataString(searchName.Split('(')[0].Trim());
            }
            SetLink();
            link.LinkClicked += (_, _) => { if (link.Tag is string u) Open(u); };
            link.Margin = new Padding(S(10), S(4), 0, 0);
            st.ValueChanged += (_, _) => MarkChanged();
            tr.TextChanged += (_, _) => MarkChanged();
            qu.TextChanged += (_, _) => { SetLink(); MarkChanged(); };
            Label Desc(string t) => new() { Text = t, AutoSize = true, ForeColor = ThemeColors.Dimmed, Margin = new Padding(0, S(4), S(8), 0) };
            target.Controls.Add(header);
            target.Controls.Add(TextLine(Desc("Stärke"), st, new Label { Text = "Auslöser", AutoSize = true, ForeColor = ThemeColors.Dimmed, Margin = new Padding(S(12), S(4), S(8), 0) }, tr));
            target.Controls.Add(TextLine(Desc("Quelle "), qu, link));
            fields.Add((l, st, tr, qu));
        }
    }

    private static void ApplyLoras(JsonObject j, List<(CatalogLora L, NumberBox Strength, TextBox Trigger, TextBox Source)> fields)
    {
        if (j["loras"] is not JsonObject loras) return;
        foreach (var (l, st, tr, qu) in fields)
            if (loras[l.Family] is JsonObject lo)
            {
                lo["strength"] = Math.Round((double)st.Value, 2);
                lo["trigger"] = tr.Text.Trim();
                if (qu.Text.Trim().Length > 0) lo["_source"] = qu.Text.Trim(); else lo.Remove("_source");
            }
    }

    // ---------------------------------------------------------------- Extra

    private void ShowExtra(CatalogExtra x)
    {
        xTitle.Text = x.Label;
        xSubtitle.Text = $"{x.Name}  ·  extras\\{Path.GetFileName(x.Folder)}\\extra.json  ·  im Chat: extras = {x.Name}";
        Report(xStatus, "", ThemeColors.Dimmed);
        JsonObject j;
        try { j = ImageCatalog.ReadJson(x.FileName); }
        catch (Exception ex) { Report(xStatus, ex.Message, ThemeColors.Red); return; }
        xLabel.Text = j["display_name"]?.ToString() ?? "";
        xDescription.Text = j["description"]?.ToString() ?? "";
        xTags.Text = j["tags"]?.ToString() ?? "";
        xKind.Items.Clear();
        foreach (var (k, v) in data.ExtraKinds) xKind.Items.Add(new KindEntry(k, v));
        xKind.SelectedItem = xKind.Items.OfType<KindEntry>().FirstOrDefault(a => a.Key == x.Kind) ?? xKind.Items.OfType<KindEntry>().LastOrDefault();
        BuildLoras(xLoras, x.Loras, x.Label, extraFields, 0.8);
        if (x.Loras.Count == 0) xLoras.Controls.Add(Dimmed("Keine LoRA – es werden nur die Ersatz-Tags genommen."));
    }

    private sealed record KindEntry(string Key, string Label)
    {
        public override string ToString() => Label;
    }

    private async Task SaveExtraAsync()
    {
        if (current is not ExtraItem { X: var x }) return;
        try
        {
            JsonObject j = ImageCatalog.ReadJson(x.FileName);
            j["display_name"] = xLabel.Text.Trim().Length > 0 ? xLabel.Text.Trim() : x.Name;
            j["description"] = xDescription.Text.Trim();
            if (xTags.Text.Trim().Length > 0) j["tags"] = xTags.Text.Trim(); else j.Remove("tags");
            if (xKind.SelectedItem is KindEntry a) j["kind"] = a.Key;
            ApplyLoras(j, extraFields);
            ImageCatalog.WriteJson(x.FileName, j);
            changed = false;
            restartImageMcp();
            await ReloadAsync("x:" + x.Name);
            Report(xStatus, "Gespeichert – der Bild-MCP ist neu gestartet.", ThemeColors.Green);
        }
        catch (Exception ex) { Report(xStatus, ex.Message, ThemeColors.Red); }
    }

    private async Task RemoveExtraAsync()
    {
        if (current is not ExtraItem { X: var x }) return;
        var own = x.Loras.Where(l => l.Exists && data.Files.GetValueOrDefault(l.Key) is CatalogFile d && d.Extras.All(n => n == x.Name) && d.Characters.Count == 0 && d.Recipes.Count == 0)
                            .Select(l => data.Files[l.Key]).ToList();
        var users = data.Recipes.Where(r => r.OwnStyles.Count > 0).Select(r => r.Name).ToList();
        DialogResult a = MessageBox.Show(this,
            $"Extra „{x.Label}“ entfernen (Ordner in den Papierkorb)?" +
            (own.Count > 0 ? "\n\nAuch die LoRA-Datei(en) in den Papierkorb legen?\n" + string.Join("\n", own.Select(d => $"  • {d.Name} ({Gb(d.Size)})")) +
                                "\n\nJa = Extra und LoRA   ·   Nein = nur das Extra" : "") +
            (users.Count > 0 ? "\n\nHinweis: Wird es in einem Rezept als Stil genutzt, dort den Stil entfernen." : ""),
            Text, own.Count > 0 ? MessageBoxButtons.YesNoCancel : MessageBoxButtons.OKCancel, MessageBoxIcon.Warning);
        if (a is DialogResult.Cancel) return;
        try
        {
            ToRecycleBin(x.Folder);
            if (a == DialogResult.Yes) foreach (CatalogFile d in own) ToRecycleBin(d.FullPath);
            changed = false;
            restartImageMcp();
            await ReloadAsync();
        }
        catch (Exception ex) { Report(xStatus, ex.Message, ThemeColors.Red); }
    }

    // ---------------------------------------------------------------- Civitai

    private async Task CivitaiAsync(string kind)
    {
        List<string> fam = data.Families.Where(Civitai.Base.ContainsKey).ToList();
        if (fam.Count == 0) { MessageBox.Show(this, "Keine Rezept-Familie mit vollständigen Modellen gefunden – erst Bildmodelle laden.", Text); return; }
        string? created;
        using (var d = new CivitaiDialog(Icon!, fam, data.ModelsFolder, kind))
        {
            d.ShowDialog(this);
            created = d.CreatedPath;
        }
        if (created == null) return;
        restartImageMcp();
        bool character = created.EndsWith("character.json", StringComparison.OrdinalIgnoreCase);
        string name = Path.GetFileName(Path.GetDirectoryName(created)!);
        SwitchView(character ? View.Characters : View.Extras, false);
        await ReloadAsync(character ? name : "x:" + name);
    }

    private async Task RemoveCharacterAsync()
    {
        if (current is not CharacterItem { F: var f }) return;
        // LoRA-Dateien, die keine andere Figur nutzt
        var own = f.Loras.Where(l => l.Exists && data.Files.GetValueOrDefault(l.Key) is CatalogFile d && d.Characters.All(x => x == f.Name) && d.Recipes.Count == 0)
                            .Select(l => data.Files[l.Key]).ToList();
        DialogResult a = MessageBox.Show(this,
            $"Figur „{f.Label}“ entfernen (Ordner {f.Folder} in den Papierkorb)?" +
            (own.Count > 0 ? "\n\nAuch die LoRA-Datei(en) in den Papierkorb legen?\n" + string.Join("\n", own.Select(d => $"  • {d.Name} ({Gb(d.Size)})")) +
                                "\n\nJa = Figur und LoRA   ·   Nein = nur die Figur" : ""),
            Text, own.Count > 0 ? MessageBoxButtons.YesNoCancel : MessageBoxButtons.OKCancel, MessageBoxIcon.Warning);
        if (a is DialogResult.Cancel) return;
        try
        {
            ToRecycleBin(f.Folder);
            if (a == DialogResult.Yes) foreach (CatalogFile d in own) ToRecycleBin(d.FullPath);
            changed = false;
            restartImageMcp();
            await ReloadAsync();
        }
        catch (Exception ex) { Report(fStatus, ex.Message, ThemeColors.Red); }
    }

    // ================================================================== Knöpfe links

    private async Task LinksAAsync()
    {
        switch (view)
        {
            case View.Recipes:
                LoadMissing(data.Missing);
                break;
            case View.Models:
                using (var d = new UrlDialog(Icon!, FolderList()))
                {
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    string url = d.Address, folder = d.Folder;
                    string? name = d.TargetFileName;
                    Enqueue(new WorkItem($"lade {name ?? Path.GetFileName(new Uri(ImageCatalog.DownloadUrl(url)).AbsolutePath)} nach {folder}",
                        (p, ct) => ImageCatalog.DownloadUrlAsync(url, data.ModelsFolder, folder, name, p, ct)));
                }
                break;
            case View.Characters:
                await CivitaiAsync("character");
                break;
            default:
                await CivitaiAsync("");
                break;
        }
    }

    private async Task LinksBAsync()
    {
        switch (view)
        {
            case View.Recipes:
                InExplorer(Path.Combine(Paths.Mcp, "recipes"));
                break;
            case View.Models:
                using (var dlg = new OpenFileDialog
                {
                    Title = "Modelldatei(en) wählen", Multiselect = true,
                    Filter = "Modelle (*.safetensors;*.ckpt;*.pt;*.pth;*.gguf;*.bin)|*.safetensors;*.ckpt;*.pt;*.pth;*.gguf;*.bin|Alle Dateien (*.*)|*.*",
                    InitialDirectory = Directory.Exists(Paths.Downloads) ? Paths.Downloads : Paths.Root,
                })
                {
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    using var od = new UrlDialog(Icon!, FolderList(), folderOnly: true);
                    if (od.ShowDialog(this) != DialogResult.OK) return;
                    string target = Path.Combine(data.ModelsFolder, od.Folder);
                    foreach (string source in dlg.FileNames)
                    {
                        string q = source;
                        Enqueue(new WorkItem($"verschiebe {Path.GetFileName(q)} nach {od.Folder}", (_, _) => Task.Run(() =>
                        {
                            Directory.CreateDirectory(target);
                            File.Move(q, Path.Combine(target, Path.GetFileName(q)), false);
                        })));
                    }
                }
                break;
            case View.Characters:
                await SetupLoraAsync();
                break;
            default:
                Directory.CreateDirectory(ImageCatalog.ExtraFolder);
                InExplorer(ImageCatalog.ExtraFolder);
                break;
        }
    }

    private List<string> FolderList()
    {
        var l = Directory.Exists(data.ModelsFolder)
            ? Directory.GetDirectories(data.ModelsFolder).Select(Path.GetFileName).OfType<string>().ToList()
            : new List<string>();
        foreach (string s in new[] { "checkpoints", "diffusion_models", "loras", "text_encoders", "vae", "upscale_models", "controlnet" })
            if (!l.Contains(s)) l.Add(s);
        return l.Where(x => x is not "configs" and not "vae_approx").OrderBy(x => x).ToList();
    }

    /// <summary>Neue Charakter-LoRA: Figur-einrichten.bat im Konsolenfenster (fragt Name und Auslöser), danach neu einlesen.</summary>
    private async Task SetupLoraAsync()
    {
        string bat = Path.Combine(Paths.Mcp, "Figur-einrichten.bat");
        if (!File.Exists(bat)) { Report(fStatus, "Figur-einrichten.bat fehlt.", ThemeColors.Red); return; }
        using var dialog = new OpenFileDialog
        {
            Title = "Charakter-LoRA auswählen", Filter = "LoRA (*.safetensors)|*.safetensors", Multiselect = true,
            InitialDirectory = Directory.Exists(Paths.Downloads) ? Paths.Downloads : Paths.Root,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string files = string.Join(" ", dialog.FileNames.Select(f => $"\"{f}\""));
        try
        {
            using Process? p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"\"{bat}\" {files}\"")
            { UseShellExecute = true, WorkingDirectory = Paths.Mcp });
            headerInfo.Text = "Figur wird im Konsolenfenster eingerichtet …";
            if (p != null) await p.WaitForExitAsync();
            restartImageMcp();
            await ReloadAsync();
        }
        catch (Exception ex) { headerInfo.Text = ex.Message; }
    }

    // ================================================================== Warteschlange (Downloads, Prüfen, Verschieben)

    private void LoadMissing(IEnumerable<CatalogFile> files)
    {
        var list = files.Where(d => !d.Exists).DistinctBy(d => d.Key).ToList();
        var without = list.Where(d => d.Url == null).ToList();
        list = list.Where(d => d.Url != null).ToList();
        if (list.Count == 0)
        {
            if (without.Count > 0) MessageBox.Show(this, "Für diese Dateien ist keine Download-Quelle bekannt:\n" + string.Join("\n", without.Select(d => "  • " + d.Name)), Text);
            return;
        }
        long sum = list.Sum(d => d.Size);
        if (list.Count > 1 && MessageBox.Show(this, $"{list.Count} Dateien laden ({Gb(sum)})?\n\n" + string.Join("\n", list.Take(12).Select(d => $"  • {d.Name} ({Gb(d.Size)})")) +
                                               (list.Count > 12 ? "\n  • …" : "") + "\n\nDie Modelle stehen unter den Lizenzen ihrer Anbieter (Seite je Datei im Reiter „Modelle“).",
                                               Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        foreach (CatalogFile d in list)
        {
            CatalogFile x = d;
            var bd = new ImageFile(x.FileName, x.Folder, x.Url, x.Size, x.Sha256, x.Page, x.License, false);
            Enqueue(new WorkItem($"lade {x.Name}", (p, ct) => ImageModels.LoadAsync(bd, data.ModelsFolder, p, ct)));
        }
    }

    private void Check(CatalogFile d)
    {
        Enqueue(new WorkItem($"prüfe {d.Name}", async (p, ct) =>
        {
            string actual = await ImageCatalog.Sha256Async(d.FullPath, p, ct);
            bool ok = string.Equals(actual, d.Sha256, StringComparison.OrdinalIgnoreCase);
            BeginInvoke(() => Report(dStatus, ok ? "Prüfsumme stimmt – die Datei ist unbeschädigt."
                                                  : $"Prüfsumme stimmt NICHT (ist {actual[..16]}…) – Datei beschädigt oder eine andere Version. Löschen und neu laden.",
                                     ok ? ThemeColors.Green : ThemeColors.Red));
        }, IsNew: false));
    }

    private void Enqueue(WorkItem a)
    {
        queue.Enqueue(a);
        if (running == null) _ = ProcessQueueAsync();
    }

    private async Task ProcessQueueAsync()
    {
        running = new CancellationTokenSource();
        loadStrip.Visible = true;
        bool reload = false;
        var error = new List<string>();
        int nr = 0;
        try
        {
            while (queue.Count > 0 && !running.IsCancellationRequested)
            {
                WorkItem a = queue.Dequeue();
                nr++;
                int rest = queue.Count;
                string header = a.Text + (rest > 0 ? $"   (noch {rest} danach)" : "");
                loadText.Text = header;
                loadBar.Value = 0;
                var clock = Stopwatch.StartNew();
                var progress = new Progress<(long Read, long Total)>(x =>
                {
                    double mbs = x.Read / 1e6 / Math.Max(0.5, clock.Elapsed.TotalSeconds);
                    if (x.Total > 0) loadBar.Value = (int)Math.Clamp(1000 * x.Read / x.Total, 0, 1000);
                    string time = x.Total > 0 && mbs > 0 ? $", noch {TimeSpan.FromSeconds((x.Total - x.Read) / 1e6 / mbs):h\\:mm\\:ss}" : "";
                    loadText.Text = $"{header}  –  {x.Read / 1e9:0.00} / {x.Total / 1e9:0.00} GB ({mbs:0} MB/s{time})";
                });
                try
                {
                    await a.Work(progress, running.Token);
                    reload |= a.IsNew;
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { error.Add(ex.Message); }
            }
        }
        finally
        {
            bool cancelled = running.IsCancellationRequested;
            running.Dispose();
            running = null;
            queue.Clear();
            if (!IsDisposed)
            {
                loadStrip.Visible = false;
                if (reload) { restartImageMcp(); await ReloadAsync(); }
                else if (current != null) Display(current);
                if (cancelled) headerInfo.Text = "Abgebrochen. Halb geladene Dateien (.part) liegen noch im models-Ordner.";
                if (error.Count > 0) MessageBox.Show(this, string.Join("\n\n", error), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (running != null && e.CloseReason == CloseReason.UserClosing)
        {
            if (MessageBox.Show(this, "Es läuft noch ein Download. Abbrechen und schließen?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            { e.Cancel = true; return; }
            queue.Clear();
            running.Cancel();
        }
        else if (changed && e.CloseReason == CloseReason.UserClosing && !DiscardOk()) { e.Cancel = true; return; }
        base.OnFormClosing(e);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.S) && changed)
        {
            if (current is RecipeItem) _ = SaveRecipeAsync();
            else if (current is CharacterItem) _ = SaveCharacterAsync();
            else if (current is ExtraItem) _ = SaveExtraAsync();
            return true;
        }
        if (keyData == (Keys.Control | Keys.F)) { filter.Focus(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // ================================================================== Dialog: Adresse / Zielordner

    /// <summary>Kleiner Dialog: Download-Adresse, Zielordner unter models, optional Dateiname (oder nur den Ordner).</summary>
    private sealed class UrlDialog : WindowBase
    {
        private readonly TextBox address, name;
        private readonly ComboBox folder;
        public string Address => address.Text.Trim();
        public string Folder => folder.Text.Trim();
        public string? TargetFileName => name.Text.Trim().Length > 0 ? name.Text.Trim() : null;

        public UrlDialog(Icon icon, List<string> folderList, bool folderOnly = false)
            : base(folderOnly ? "Zielordner wählen" : "Modell von einer Adresse laden", icon)
        {
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(S(18));
            address = Input("https://huggingface.co/…/resolve/main/datei.safetensors oder civitai.com/models/…?modelVersionId=…", S(560));
            name = Input("leer = Name aus der Adresse", S(300));
            folder = new ThemedComboBox { DropDownStyle = ComboBoxStyle.DropDown, Width = S(240), BackColor = ThemeColors.Surface, ForeColor = ThemeColors.Text, FlatStyle = FlatStyle.Flat };
            folder.Items.AddRange(folderList.ToArray());
            folder.Text = folderList.Contains("loras") ? "loras" : folderList.FirstOrDefault() ?? "";
            var ok = MakeButton(folderOnly ? "Übernehmen" : "Laden", ThemeColors.AccentDark);
            var cancelButton = MakeButton("Abbrechen", ThemeColors.Surface);
            ok.Click += (_, _) =>
            {
                if (!folderOnly && !Uri.TryCreate(Address, UriKind.Absolute, out _)) { address.Focus(); return; }
                if (Folder.Length == 0 || Folder.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) { folder.Focus(); return; }
                DialogResult = DialogResult.OK;
            };
            cancelButton.Click += (_, _) => DialogResult = DialogResult.Cancel;
            AcceptButton = ok;
            CancelButton = cancelButton;
            var s = Column();
            if (!folderOnly)
            {
                s.Controls.Add(Dimmed("Adresse der Datei (Hugging Face, Civitai oder direkt). Civitai/HF mit Anmeldung: CIVITAI_TOKEN bzw. HF_TOKEN setzen."));
                s.Controls.Add(address);
            }
            s.Controls.Add(TextLine(new Label { Text = "Zielordner", AutoSize = true, ForeColor = ThemeColors.Dimmed, Margin = new Padding(0, S(4), S(8), 0) }, folder));
            if (!folderOnly)
                s.Controls.Add(TextLine(new Label { Text = "Dateiname", AutoSize = true, ForeColor = ThemeColors.Dimmed, Margin = new Padding(0, S(4), S(8), 0) }, name));
            s.Controls.Add(Dimmed("checkpoints = komplette SDXL/SD-Modelle · diffusion_models = Flux/Qwen/… · loras · text_encoders · vae · upscale_models"));
            var k = TextLine(ok, cancelButton);
            k.Margin = new Padding(0, S(14), 0, 0);
            s.Controls.Add(k);
            Controls.Add(s);
        }
    }
}
