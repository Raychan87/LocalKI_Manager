using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Text.RegularExpressions;

namespace Local_KI_Manager;

/// <summary>
/// Modelle verwalten – ein Fenster mit Reitern je Engine: llama.cpp, Strata, exllamav3. Links die Modelle aus config.yaml
/// (und noch nicht eingetragene GGUF-Dateien bzw. EXL3-Ordner), rechts Fähigkeiten, Einstellungen (Kontext, KV-Cache …)
/// und der geschätzte bzw. gemessene Grafikspeicher. „Von Hugging Face“ sucht Modelle, zeigt Infos und je Variante, ob sie
/// in die Grafikkarte passt. Fehlt die Engine eines Reiters, bietet er die Installation an.
/// Die exllamav3-Teile stehen in LlamaManagerWindow.Exllama.cs.
/// </summary>
internal sealed partial class LlamaManagerWindow : WindowBase
{
    private const long Reserve = 800L << 20;   // für Windows/Desktop auf der Grafikkarte freihalten
    private static readonly int[] ContextSteps = { 4, 8, 16, 32, 48, 64, 96, 128, 192, 256, 384, 512, 1024 };

    private readonly SwapClient swap;
    private readonly Func<Task> restartSwap;
    private readonly Func<Task> manageStrata;
    private readonly Func<Tool, Task> install;

    /// <summary>Reiter: welche Engine links in der Liste steht.</summary>
    private enum Engine { Llama, Strata, Exl }
    private Engine engine = Engine.Llama;
    private readonly Button[] tabs = new Button[3];
    private readonly Button leftA, leftB;
    // Rechts, wenn die Engine des Reiters fehlt: Hinweis und „Installieren …“
    private readonly Panel missingPanel;
    private readonly Label missingTitle, missingText;
    private readonly Button missingButton;

    // ------------------------------------------------------------------ Listeneinträge
    private abstract class Item { }
    private sealed class Header : Item { public string Text = ""; }
    private sealed class ModelItem : Item
    {
        public ConfigFile.Model Model = null!;
        public List<string>? Block;
        public LlamaSettings? E;
        public string? Group, Origin;
        public GgufInfo? Info, MmprojInfo;
        public long MmprojSize;
        public bool FileMissing, MmprojMissing;
        public bool IsLlama => Model.Kind == "llama.cpp" && E != null;
        // exllamav3: Einstellungen, config.json und Größe der Gewichte
        public ExlSettings? X;
        public Exl3Config? XConfig;
        public long XWeights;
        public bool IsExl => X != null;
        public string Name => Model.Name ?? Model.Id;
    }
    private sealed class FileItem : Item { public string FileName = ""; public GgufInfo? Info; public long Size; }

    // ------------------------------------------------------------------ Steuerelemente
    private readonly ListBox list;
    private readonly Label gpuText;
    private readonly Panel detail, hf, right;

    // Detail
    private readonly Label title, subtitle, warning, hfRow, runningText;
    private readonly FlowLayoutPanel capabilities;
    private readonly LinkLabel sourceLink;
    private readonly Panel settingsArea, vramArea;
    private readonly TextBox name, additional, idField;
    private readonly ComboBox placement, context, cacheType, flash, mmproj;
    private readonly NumberBox layers, cpuMoe, threads, ttl;
    /// <summary>Schichten des gewählten Modells (0 = unbekannt) – für den Text bei „GPU-Schichten“, wenn nicht einstellbar.</summary>
    private int layerCount;
    private readonly Label layersHint, contextHint, moeHint;
    private readonly Label moeLabel;
    private readonly TableLayoutPanel middle;
    private Dictionary<string, VramMeasurements.Measurement> measurements = new();
    private readonly VramBar bar;
    private readonly Label vramText;
    private readonly Button save, discard, measure, remove, fit, mmprojLoad, tune;
    // Modelle, die kein llama.cpp sind (Strata): ID zum Kopieren und Angaben des Presets
    private readonly Panel infoArea;
    private readonly Label infoSection;
    private readonly TextBox infoId;
    private readonly TableLayoutPanel infoTable;
    private readonly Label detailStatus;

    // Hugging Face
    private readonly TextBox hfSearch;
    private readonly ComboBox hfSort, hfPlacement, hfContext, hfMmproj;
    private readonly ListBox hfResults, hfVariants;
    private readonly Label hfTitle, hfInfo, hfStatus;
    private readonly FlowLayoutPanel hfChips;
    private readonly LinkLabel hfLink;
    private readonly ProgressLine hfProgress;
    private readonly Button hfLoad, hfCancel;

    // ------------------------------------------------------------------ Zustand
    private Item? current;
    private LlamaSettings? edited;
    private bool changed, filling, switchingSelection;
    private int lastSelection = -1;
    private GpuInfo? gpu;
    private HashSet<string> loaded = new();
    private readonly System.Windows.Forms.Timer clock = new() { Interval = 3000 };
    private CancellationTokenSource? hfCts, download;
    private GgufInfo? hfHeader;
    private HfModel? hfModel;
    private List<GgufVariant> hfMmprojList = new();
    private readonly Dictionary<string, HfModel> hfCache = new();

    /// <summary>Ob config.yaml geändert wurde (llama-swap ist dann schon neu gestartet).</summary>
    public bool MarkChanged { get; private set; }

    private long Budget => gpu is { VramTotalMb: > 0 } g ? ((long)g.VramTotalMb << 20) - Reserve : 0;
    public LlamaManagerWindow(Icon icon, SwapClient swap, Func<Task> restartSwap, Func<Task> manageStrata, Func<Tool, Task> install)
        : base("Local KI Manager – Modelle", icon)
    {
        this.swap = swap;
        this.restartSwap = restartSwap;
        this.manageStrata = manageStrata;
        this.install = install;
        // Groß genug, dass nichts scrollen muss – aber nie größer als der Bildschirm
        Rectangle work = Screen.FromPoint(Cursor.Position).WorkingArea;
        Size = new Size(Math.Min(S(1360), work.Width), Math.Min(S(880), work.Height));
        MinimumSize = new Size(Math.Min(S(1140), work.Width), Math.Min(S(740), work.Height));
        KeyPreview = true;
        var tips = Skin.Tip(new ToolTip());

        // ---------------- oben: Titel + Grafikkarte
        var top2 = new Panel { Dock = DockStyle.Top, Height = S(48), Padding = new Padding(S(16), S(10), S(16), 0) };
        // Füllt den Rest rechts vom Titel; zu lange Meldungen enden mit „…“ (voller Text als Tooltip), statt den Titel zu überdecken
        gpuText = new Label
        {
            Dock = DockStyle.Fill, AutoSize = false, AutoEllipsis = true, TextAlign = ContentAlignment.TopRight, ForeColor = ThemeColors.Dimmed,
            Padding = new Padding(S(16), S(4), 0, 0),
        };
        top2.Controls.Add(new Label { Text = "Modelle", Dock = DockStyle.Left, AutoSize = true, Font = new Font("Segoe UI Semibold", 14f) });
        top2.Controls.Add(gpuText);
        gpuText.BringToFront();   // zuletzt andocken: nimmt den Platz neben dem Titel

        // ---------------- links: Reiter, Liste + zwei gleich breite Knöpfe nebeneinander
        var left = new Panel { Dock = DockStyle.Left, Width = S(360), Padding = new Padding(S(12), S(4), S(6), S(12)) };
        var tabBar = new TableLayoutPanel { Dock = DockStyle.Top, Height = S(46), ColumnCount = 3, RowCount = 1, Padding = new Padding(0, 0, 0, S(8)) };
        string[] tabNames = { "llama.cpp", "Strata", "exllamav3" };
        for (int i = 0; i < 3; i++)
        {
            tabBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
            var b = MakeButton(tabNames[i], ThemeColors.Surface);
            b.AutoSize = false;
            b.Dock = DockStyle.Fill;
            b.Margin = new Padding(i == 0 ? 0 : S(3), 0, i == 2 ? 0 : S(3), 0);
            b.Padding = Padding.Empty;
            var nr = (Engine)i;
            b.Click += async (_, _) => await SwitchEngineAsync(nr);
            tabs[i] = b;
            tabBar.Controls.Add(b, i, 0);
        }
        list = new ListBox
        {
            Dock = DockStyle.Fill, DrawMode = DrawMode.OwnerDrawVariable, BackColor = ThemeColors.Surface, ForeColor = ThemeColors.Text,
            BorderStyle = BorderStyle.None, IntegralHeight = false,
        };
        var leftButtons = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = S(46), ColumnCount = 2, RowCount = 1, Padding = new Padding(0, S(8), 0, 0) };
        leftButtons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        leftButtons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        leftA = MakeButton("+ Hugging Face …", ThemeColors.AccentDark);
        leftB = MakeButton("+ GGUF-Datei …", ThemeColors.Surface);
        foreach (Button b in new[] { leftA, leftB }) { b.AutoSize = false; b.Dock = DockStyle.Fill; }
        leftA.Margin = new Padding(0, 0, S(4), 0);
        leftB.Margin = new Padding(S(4), 0, 0, 0);
        leftTips = tips;
        leftButtons.Controls.Add(leftA, 0, 0);
        leftButtons.Controls.Add(leftB, 1, 0);
        left.Controls.Add(list);
        left.Controls.Add(tabBar);
        left.Controls.Add(leftButtons);

        right = new Panel { Dock = DockStyle.Fill, Padding = new Padding(S(10), S(4), S(14), S(12)) };

        // ================= Detail: Kopf / (Einstellungen | Speicherbedarf) / Knöpfe =================
        var detailTable = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        detailTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        detailTable.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        detailTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        detail = detailTable;

        title = new Label { AutoSize = true, Font = new Font("Segoe UI Semibold", 15f), Margin = new Padding(0) };
        subtitle = Dimmed("");
        runningText = new Label { AutoSize = true, ForeColor = ThemeColors.Green, Margin = new Padding(0, S(2), 0, 0) };
        capabilities = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, S(8), 0, 0) };
        warning = new Label { AutoSize = true, Margin = new Padding(0, S(4), 0, 0), Visible = false };
        sourceLink = new LinkLabel { AutoSize = true, LinkColor = ThemeColors.Accent, ActiveLinkColor = ThemeColors.Text, Margin = new Padding(0, S(4), 0, 0) };
        hfRow = Dimmed("");
        var header = Column();
        header.Controls.AddRange(new Control[] { title, subtitle, runningText, capabilities, warning, sourceLink, hfRow });

        // Einstellungen: Beschriftung | Feld (+ Hinweis direkt dahinter) – alle Felder beginnen an derselben Kante
        var table = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Margin = new Padding(0, S(2), 0, 0) };
        for (int c = 0; c < 2; c++) table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        int row = 0;

        name = Input("Anzeigename", S(320));
        placement = Dropdown(S(230), "Grafikkarte (GPU)", "Gemischt (GPU + CPU)", "Prozessor (CPU)");
        layers = Number(0, 999);
        layersHint = Dimmed("");
        cpuMoe = Number(0, 999);
        moeHint = Dimmed("Schichten");
        tips.SetToolTip(cpuMoe, "Experten-Gewichte der ersten N Schichten bleiben im Arbeitsspeicher – spart viel VRAM, etwas langsamer");
        context = new ThemedComboBox { DropDownStyle = ComboBoxStyle.DropDown, Width = S(100), BackColor = ThemeColors.Surface, ForeColor = ThemeColors.Text };
        contextHint = Dimmed("");
        cacheType = Dropdown(S(230), "f16 (genau, groß)", "q8_0 (halb so groß, empfohlen)", "q4_0 (klein, etwas ungenauer)");
        flash = Dropdown(S(100), "an", "aus", "auto");
        threads = Number(0, 256);
        mmproj = Dropdown(S(230));
        mmproj.DropDownWidth = S(560);
        mmprojLoad = MakeButton("von HF laden", ThemeColors.Surface);
        mmprojLoad.Visible = false;
        tips.SetToolTip(mmprojLoad, "Die passende mmproj-Datei aus dem Hugging-Face-Repo des Modells laden");
        ttl = Number(0, 10000);
        additional = Input("z. B. --jinja --temp 0.7", S(320));

        Label Row(string text, Control fieldControl, Control? hint = null)
        {
            var l = new Label { Text = text, AutoSize = true, ForeColor = ThemeColors.Dimmed, Anchor = AnchorStyles.Left, Margin = new Padding(0, S(3), S(14), S(3)) };
            Control cell = fieldControl;
            if (hint != null)
            {
                // Mindesthöhe = Feldhöhe: die Zeile springt nicht, wenn das Feld ausgeblendet ist (dann steht nur der Hinweis da)
                var z = new FlowLayoutPanel
                {
                    FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, Padding = Padding.Empty,
                    MinimumSize = new Size(0, fieldControl.Height),
                };
                fieldControl.Margin = new Padding(0);
                hint.Margin = new Padding(S(8), 0, 0, 0);
                hint.Anchor = AnchorStyles.Left;   // senkrecht mittig zum Feld
                z.Controls.AddRange(new[] { fieldControl, hint });
                cell = z;
            }
            cell.Anchor = AnchorStyles.Left;
            cell.Margin = new Padding(0, S(3), 0, S(3));
            table.Controls.Add(l, 0, row);
            table.Controls.Add(cell, 1, row++);
            return l;
        }
        Row("Name", name);
        idField = Input("", S(240));
        idField.ReadOnly = true;
        idField.ForeColor = ThemeColors.Dimmed;
        var idCopy = FieldButton("Kopieren", idField);
        idCopy.Click += (_, _) => { if (idField.Text.Length > 0 && !idField.Text.StartsWith('(')) Clipboard.SetText(idField.Text); };
        tips.SetToolTip(idField, "Unter dieser ID sprechen VS Code, der Chat und andere Programme das Modell an (Feld „model“ der API). Der Name ist nur die Anzeige – Umbenennen ändert die ID nicht.");
        Row("ID (für die API)", idField, idCopy);
        Row("Läuft auf", placement);
        Row("GPU-Schichten", layers, layersHint);
        moeLabel = Row("MoE-Experten im RAM", cpuMoe, moeHint);
        Row("Kontext (Token)", context, contextHint);
        Row("KV-Cache", cacheType);
        Row("Flash Attention", flash);
        Row("CPU-Threads", threads, Dimmed("0 = automatisch"));
        Row("Bildverständnis", mmproj, mmprojLoad);
        Row("Entladen nach", ttl, Dimmed("Min. ohne Anfrage (0 = nie)"));
        Row("Weitere Parameter", additional);
        exlArea = BuildExlArea(tips);
        settingsArea = Column();
        settingsArea.Margin = new Padding(0, 0, S(28), 0);
        settingsArea.Controls.Add(Section("Einstellungen"));
        settingsArea.Controls.Add(table);

        // Andere Modelle (Strata): ID und Angaben des Presets, nur zum Ansehen
        infoId = Input("", S(240));
        infoId.ReadOnly = true;
        infoId.ForeColor = ThemeColors.Dimmed;
        var infoCopy = FieldButton("Kopieren", infoId);
        infoCopy.Click += (_, _) => { if (infoId.Text.Length > 0) Clipboard.SetText(infoId.Text); };
        tips.SetToolTip(infoId, "Unter dieser ID sprechen VS Code, der Chat und andere Programme das Modell an (Feld „model“ der API).");
        var idLine = TextLine(infoId, infoCopy);
        idLine.Margin = new Padding(0, S(3), 0, S(3));
        infoTable = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Margin = new Padding(0, S(2), 0, 0) };
        for (int c = 0; c < 2; c++) infoTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        infoSection = Section("Strata-Preset");
        var idLabel = new Label { Text = "ID (für die API)", AutoSize = true, ForeColor = ThemeColors.Dimmed, Anchor = AnchorStyles.Left, Margin = new Padding(0, S(3), S(14), S(3)) };
        var idTable = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Margin = new Padding(0, S(2), 0, 0) };
        idTable.Controls.Add(idLabel, 0, 0);
        idTable.Controls.Add(idLine, 1, 0);
        infoArea = Column();
        infoArea.Margin = new Padding(0, 0, S(28), 0);
        infoArea.Controls.AddRange(new Control[] { Section("Modell"), idTable, infoSection, infoTable });
        infoArea.Visible = false;

        // Speicherbedarf (rechte Spalte, Breite folgt dem Fenster)
        bar = new VramBar { Width = S(400), Height = S(58), Margin = new Padding(0, S(6), 0, 0) };
        vramText = new Label { AutoSize = true, ForeColor = ThemeColors.Text, Margin = new Padding(0, S(8), 0, 0) };
        fit = MakeButton("Passend einstellen", ThemeColors.Surface);
        fit.Margin = new Padding(0, S(10), 0, 0);
        vramArea = Column();
        vramArea.Controls.AddRange(new Control[] { Section("Speicherbedarf"), bar, vramText, fit });

        middle = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        middle.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        middle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var leftColumn = Column();
        leftColumn.Controls.AddRange(new Control[] { settingsArea, exlArea, infoArea });
        middle.Controls.Add(leftColumn, 0, 0);
        middle.Controls.Add(vramArea, 1, 0);

        // Knöpfe + Meldung
        save = MakeButton("Speichern", ThemeColors.AccentDark);
        discard = MakeButton("Verwerfen", ThemeColors.Surface);
        measure = MakeButton("Laden && VRAM messen", ThemeColors.Surface);
        remove = MakeButton("Entfernen …", ThemeColors.Red);
        tune = MakeButton("Optimieren …", ThemeColors.Surface);
        tips.SetToolTip(tune, "Strata sucht die schnellsten Einstellungen für diesen PC (strata tune auto) und speichert sie beim Preset");
        tune.Visible = false;
        // Wie in „Bilder & Rezepte“: Statuszeile über den Knöpfen, Knöpfe 38 px – so stehen sie auf einer Linie mit denen unter der Liste
        foreach (Button b in new[] { save, discard, measure, tune, remove }) b.MinimumSize = new Size(0, S(38));
        var detailButtons = TextLine(save, discard, measure, tune, remove);
        detailButtons.Margin = new Padding(0, S(6), 0, 0);
        detailStatus = new Label { AutoSize = true, ForeColor = ThemeColors.Dimmed, Margin = new Padding(0, S(8), 0, 0) };
        var bottom = Column();
        bottom.Controls.AddRange(new Control[] { detailStatus, detailButtons });

        detailTable.Controls.Add(header, 0, 0);
        detailTable.Controls.Add(middle, 0, 1);
        detailTable.Controls.Add(bottom, 0, 2);

        // ================= Hugging Face: Listen wachsen mit dem Fenster =================
        var hfTable = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Visible = false };
        hf = hfTable;
        hfSearch = Input("Suchbegriff (z. B. qwen3 vl) oder Repo/Adresse (unsloth/Qwen3-8B-GGUF)", S(470));
        hfSort = Dropdown(S(140), "Downloads", "Likes", "Neueste", "Im Trend");
        Button hfSearchButton = MakeButton("Suchen", ThemeColors.AccentDark);
        hfResults = new ListBox
        {
            Dock = DockStyle.Fill, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = S(44), BackColor = ThemeColors.Surface,
            ForeColor = ThemeColors.Text, BorderStyle = BorderStyle.None, IntegralHeight = false, Margin = new Padding(0, S(8), 0, 0),
        };
        hfTitle = new Label { AutoSize = true, Font = new Font("Segoe UI Semibold", 13f), Margin = new Padding(0, S(10), 0, 0) };
        hfChips = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, S(6), 0, 0) };
        hfInfo = Dimmed("");
        hfLink = new LinkLabel { AutoSize = true, LinkColor = ThemeColors.Accent, ActiveLinkColor = ThemeColors.Text, Visible = false, Margin = new Padding(0, S(4), 0, 0) };
        var hfRepo = Column();
        hfRepo.Controls.AddRange(new Control[] { hfTitle, hfChips, hfInfo, hfLink });
        hfVariants = new ListBox
        {
            Dock = DockStyle.Fill, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = S(30), BackColor = ThemeColors.Surface,
            ForeColor = ThemeColors.Text, BorderStyle = BorderStyle.None, IntegralHeight = false, Margin = new Padding(0, S(6), 0, 0),
        };
        hfMmproj = Dropdown(S(300));
        hfMmproj.DropDownWidth = S(520);
        hfPlacement = Dropdown(S(180), "Grafikkarte (GPU)", "Prozessor (CPU)");
        hfContext = Dropdown(S(90));
        foreach (int k in ContextSteps.Where(k => k <= 256)) hfContext.Items.Add(k + "k");
        hfContext.SelectedItem = "32k";
        hfProgress = new ProgressLine { Dock = DockStyle.Fill, Height = S(10), Visible = false, Margin = new Padding(0, S(10), 0, 0), Style = ProgressBarStyle.Continuous };
        hfStatus = new Label { AutoSize = true, ForeColor = ThemeColors.Dimmed, Margin = new Padding(0, S(6), 0, 0) };
        hfLoad = MakeButton("Herunterladen && eintragen", ThemeColors.AccentDark);
        hfCancel = MakeButton("Abbrechen", ThemeColors.Surface);
        hfLoad.Enabled = false;
        var hfButtons = TextLine(hfLoad, hfCancel);
        hfButtons.Margin = new Padding(0, S(8), 0, 0);
        Label Small(string t, int left = 0) => new() { Text = t, AutoSize = true, ForeColor = ThemeColors.Dimmed, Anchor = AnchorStyles.Left, Margin = new Padding(left, S(6), S(8), 0) };
        var hfSettings = TextLine(Small("Bildverständnis"), hfMmproj, Small("Läuft auf", S(12)), hfPlacement, Small("Kontext", S(12)), hfContext);
        hfSettingsLine = hfSettings;
        hfSettings.Margin = new Padding(0, S(8), 0, 0);
        var variantsHeader = TextLine(Section("Variante (Quantisierung)"), Small("kleiner = weniger Speicher, etwas ungenauer · Q4_K_M ist meist ein guter Kompromiss", S(10)));
        hfVariantsHint = (Label)variantsHeader.Controls[1];
        variantsHeader.Margin = new Padding(0, S(6), 0, 0);
        ((Control)variantsHeader.Controls[0]).Margin = new Padding(0, S(2), 0, 0);
        ((Control)variantsHeader.Controls[1]).Margin = new Padding(S(10), S(6), 0, 0);

        void HfRow(Control c, SizeType kind, float val = 0)
        {
            hfTable.RowStyles.Add(kind == SizeType.Percent ? new RowStyle(kind, val) : new RowStyle(SizeType.AutoSize));
            hfTable.Controls.Add(c, 0, hfTable.RowStyles.Count - 1);
        }
        hfTable.RowCount = 0;
        HfRow(new Label { Text = "Von Hugging Face hinzufügen", AutoSize = true, Font = new Font("Segoe UI Semibold", 15f), Margin = new Padding(0) }, SizeType.AutoSize);
        hfDescription = Dimmed("Nur Repos mit GGUF-Dateien. Ohne Download: Fähigkeiten, Größe und ob es in die Grafikkarte passt.");
        HfRow(hfDescription, SizeType.AutoSize);
        HfRow(TextLine(hfSearch, hfSort, hfSearchButton), SizeType.AutoSize);
        HfRow(hfResults, SizeType.Percent, 45);
        HfRow(hfRepo, SizeType.AutoSize);
        HfRow(variantsHeader, SizeType.AutoSize);
        HfRow(hfVariants, SizeType.Percent, 55);
        HfRow(hfSettings, SizeType.AutoSize);
        HfRow(hfProgress, SizeType.AutoSize);
        HfRow(hfStatus, SizeType.AutoSize);
        HfRow(hfButtons, SizeType.AutoSize);
        hfTable.RowCount = hfTable.RowStyles.Count;

        // ================= Engine fehlt =================
        missingTitle = new Label { AutoSize = true, Font = new Font("Segoe UI Semibold", 15f), Margin = new Padding(0) };
        missingText = new Label { AutoSize = true, ForeColor = ThemeColors.Text, Margin = new Padding(0, S(10), 0, 0) };
        missingButton = MakeButton("Installieren …", ThemeColors.AccentDark);
        missingButton.Margin = new Padding(0, S(14), 0, 0);
        var missingColumn = Column();
        missingColumn.Controls.AddRange(new Control[] { missingTitle, missingText, missingButton });
        missingPanel = new Panel { Dock = DockStyle.Fill, Visible = false };
        missingPanel.Controls.Add(missingColumn);
        missingButton.Click += async (_, _) => await InstallEngineAsync();

        right.Controls.Add(detail);
        right.Controls.Add(hf);
        right.Controls.Add(missingPanel);
        right.SizeChanged += (_, _) => AdjustWidths();
        Controls.Add(right);
        Controls.Add(left);
        Controls.Add(top2);

        // ---------------- Ereignisse
        list.MeasureItem += MeasureList;
        list.DrawItem += DrawList;
        list.SelectedIndexChanged += (_, _) => SelectionChanged();
        leftA.Click += async (_, _) => await LeftAAsync();
        leftB.Click += async (_, _) => await LeftBAsync();

        foreach (Control c in new Control[] { name, additional }) c.TextChanged += (_, _) => FormChanged();
        foreach (ComboBox c in new[] { placement, cacheType, flash, mmproj }) c.SelectedIndexChanged += (_, _) => FormChanged();
        context.TextChanged += (_, _) => FormChanged();
        foreach (NumberBox n in new[] { layers, cpuMoe, threads, ttl }) n.ValueChanged += (_, _) => FormChanged();
        save.Click += async (_, _) => await SaveAsync();
        discard.Click += (_, _) => { if (current != null) Display(current); };
        measure.Click += async (_, _) => await MeasureAsync();
        remove.Click += async (_, _) => await RemoveAsync();
        tune.Click += async (_, _) => await TuneAsync();
        fit.Click += (_, _) => Fit();
        mmprojLoad.Click += async (_, _) => await LoadMmprojLaterAsync();
        sourceLink.LinkClicked += (_, _) => { if (sourceLink.Tag is string u) Open(u); };

        hfSearchButton.Click += async (_, _) => await HfSearchAsync();
        hfSearch.KeyDown += async (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await HfSearchAsync(); } };
        hfResults.DrawItem += DrawHfResult;
        hfResults.SelectedIndexChanged += async (_, _) =>
        {
            if (hfResults.SelectedItem is not HfModel m) return;
            if (hfExl) await ShowHfExlRepoAsync(m); else await ShowHfRepoAsync(m);
        };
        hfVariants.DrawItem += DrawHfVariant;
        hfVariants.SelectedIndexChanged += (_, _) => CheckHfButton();
        foreach (ComboBox c in new[] { hfPlacement, hfContext, hfMmproj }) c.SelectedIndexChanged += (_, _) => hfVariants.Invalidate();
        hfVariants.SelectedIndexChanged += (_, _) => HfExlVariantChanged();
        hfLoad.Click += async (_, _) => await HfDownloadAsync();
        hfCancel.Click += (_, _) => { if (download != null) download.Cancel(); else if (current != null) Display(current); };
        hfLink.LinkClicked += (_, _) => { if (hfLink.Tag is string u) Open(u); };

        clock.Tick += async (_, _) => await LiveAsync();
        Shown += async (_, _) =>
        {
            Dwm.TitleBar(Handle);
            AdjustWidths();
            SwitchTabLook();
            await LiveAsync();
            await LoadListAsync();
            clock.Start();
        };
    }

    // ================================================================== Aufbau-Helfer

    /// <summary>Breiten, die vom Fenster abhängen: Umbruch der Texte, Speicher-Balken.</summary>
    private void AdjustWidths()
    {
        int w = Math.Max(S(300), right.ClientSize.Width - right.Padding.Horizontal - S(4));
        foreach (Control c in new Control[] { capabilities, warning, hfRow, detailStatus, hfChips, hfInfo, hfStatus, missingText })
            c.MaximumSize = new Size(w, 0);
        Control form = exlArea.Visible ? exlArea : settingsArea;
        int v = Math.Max(S(260), w - form.PreferredSize.Width - form.Margin.Horizontal - S(6));
        if (bar.Width != v) bar.Width = v;
        vramText.MaximumSize = new Size(v, 0);
    }

    /// <summary>"…-IQ3_XXS-mtp.gguf" → "IQ3_XXS" (zuverlässiger als general.file_type, das manche Spezial-Quants falsch setzen).</summary>
    private static string? QuantFromName(string file) =>
        Regex.Match(Path.GetFileNameWithoutExtension(file), @"(?i)(?<![A-Za-z0-9])(UD-)?(I?Q\d_[A-Z0-9_]+?|I?Q\d_\d|BF16|F16|F32|MXFP4)(?=$|[-.]|_(?!K|S|M|L|X|NL|0|1))") is { Success: true } m
            ? m.Value.ToUpperInvariant() : null;

    private static int Ngl(LlamaSettings e) => e.Placement switch { Placement.Gpu => 999, Placement.Mixed => e.GpuLayers, _ => 0 };

    // ================================================================== Live: Grafikkarte, geladene Modelle

    private async Task LiveAsync()
    {
        GpuInfo? g = await SystemInfo.GpuAsync();
        if (IsDisposed) return;
        bool newTotal = gpu?.VramTotalMb != g?.VramTotalMb;
        gpu = g;
        gpuText.Text = g == null
            ? (SystemInfo.NvidiaMissing ? "keine NVIDIA-Grafikkarte gefunden" : "")
            : $"{g.Name}  ·  VRAM {g.VramUsedMb / 1024.0:0.0} / {g.VramTotalMb / 1024.0:0.0} GB belegt  ·  Last {g.Last} %";

        List<RunningModel>? run = await swap.CurrentAsync();
        var updated = (run ?? new()).Where(m => m.Ready || m.Switching).Select(m => m.Id).ToHashSet();
        if (!updated.SetEquals(loaded) || newTotal)
        {
            loaded = updated;
            list.Invalidate();
            hfVariants.Invalidate();
            if (current is ModelItem mp && detail.Visible) { ShowRunning(mp); ShowEstimate(); }
        }
    }

    private void ShowRunning(ModelItem p) =>
        runningText.Text = loaded.Contains(p.Model.Id) ? "● gerade geladen" : "";

    // ================================================================== Liste

    private async Task LoadListAsync(string? selectedId = null, string? selectedFile = null)
    {
        if (selectedId == null && selectedFile == null)
        {
            if (current is ModelItem old) selectedId = old.Model.Id;
            else if (current is FileItem d) selectedFile = d.FileName;
            else if (current is ExlFolderItem x) selectedFile = x.Folder;
        }
        List<Item> entries;
        measurements = VramMeasurements.All();
        Engine tab = engine;
        try { entries = await Task.Run(() => Collect(tab)); }
        catch (Exception ex) { detailStatus.Text = "config.yaml nicht lesbar: " + ex.Message; return; }
        if (IsDisposed || tab != engine) return;   // inzwischen anderer Reiter

        switchingSelection = true;
        list.BeginUpdate();
        list.Items.Clear();
        foreach (Item p in entries) list.Items.Add(p);
        list.EndUpdate();
        int index = entries.FindIndex(p => p is ModelItem m && m.Model.Id == selectedId || p is FileItem d && d.FileName == selectedFile
                                           || p is ExlFolderItem x && x.Folder == selectedFile);
        bool missing = EngineMissing(tab);
        if (index < 0 && !missing) index = entries.FindIndex(p => p is not Header);
        switchingSelection = false;
        lastSelection = -1;
        if (index >= 0) list.SelectedIndex = index;   // löst Anzeigen aus
        else
        {
            switchingSelection = true;
            list.SelectedIndex = -1;
            switchingSelection = false;
            current = null;
            ShowEmpty();
        }
    }

    private static List<Item> Collect(Engine tab)
    {
        var gpuList = new List<ModelItem>();
        var cpuList = new List<ModelItem>();
        var others = new List<ModelItem>();
        foreach (ConfigFile.Model m in ConfigFile.Models().Where(m => m.Id != "comfyui_auto"))   // ComfyUI braucht der Bild-MCP
        {
            bool mine = tab switch
            {
                Engine.Llama => m.Kind is "llama.cpp" or "anderes",
                Engine.Strata => m.Kind == "Strata",
                _ => m.Kind == "exllamav3",
            };
            if (!mine) continue;
            var p = new ModelItem { Model = m, Group = ConfigFile.GroupOf(m.Id) };
            if (m.Kind == "llama.cpp" && ConfigFile.Block(m.Id) is List<string> block)
            {
                p.Block = block;
                p.E = LlamaSettings.FromBlock(block);
                p.Origin = LlamaSettings.Origin(block);
                string f = p.E.ModelFile;
                p.FileMissing = !File.Exists(f);
                if (!p.FileMissing) p.Info = Gguf.Read(f);
                if (p.E.MmprojFile is string mm)
                {
                    p.MmprojMissing = !File.Exists(mm);
                    if (!p.MmprojMissing) { p.MmprojInfo = Gguf.Read(mm); p.MmprojSize = new FileInfo(mm).Length; }
                }
                (p.E.Placement == Placement.Cpu ? cpuList : gpuList).Add(p);
            }
            else if (m.Kind == "exllamav3" && ConfigFile.Block(m.Id) is List<string> xblock)
            {
                p.Block = xblock;
                p.X = ExlSettings.FromBlock(xblock);
                p.Origin = LlamaSettings.Origin(xblock);
                p.FileMissing = !File.Exists(Path.Combine(p.X.FolderPath, "config.json"));
                if (!p.FileMissing) { p.XConfig = ExLlama.ReadConfig(p.X.FolderPath); p.XWeights = ExLlama.WeightBytes(p.X.FolderPath); }
                gpuList.Add(p);
            }
            else others.Add(p);
        }

        var entries = new List<Item>();
        void Group(string title, IEnumerable<Item> entryList)
        {
            var l = entryList.ToList();
            if (l.Count == 0) return;
            entries.Add(new Header { Text = title });
            entries.AddRange(l);
        }
        switch (tab)
        {
            case Engine.Llama:
                var files = LlamaModels.Unused().Select(f =>
                {
                    string path = Path.Combine(LlamaModels.ModelFolder, f);
                    GgufInfo? info = Gguf.Read(path);
                    return new FileItem { FileName = f, Info = info, Size = info?.Total ?? new FileInfo(path).Length };
                }).ToList();
                Group("GRAFIKKARTE", gpuList.OrderBy(p => p.Name));
                Group("PROZESSOR (CPU)", cpuList.OrderBy(p => p.Name));
                Group("ANDERE", others.OrderBy(p => p.Name));
                Group("NICHT EINGETRAGEN (Data\\Models)", files);
                break;
            case Engine.Strata:
                Group("STRATA-PRESETS", others.OrderBy(p => p.Name));
                break;
            default:
                var folders = ExLlama.Unused().Select(f =>
                {
                    string path = Path.Combine(Paths.Exl3Models, f);
                    return new ExlFolderItem { Folder = f, Config = ExLlama.ReadConfig(path), Weights = ExLlama.WeightBytes(path) };
                }).ToList();
                Group("GRAFIKKARTE", gpuList.OrderBy(p => p.Name));
                Group("NICHT EINGETRAGEN (Data\\Models\\exl3)", folders);
                break;
        }
        return entries;
    }

    private void MeasureList(object? sender, MeasureItemEventArgs e)
    {
        e.ItemHeight = e.Index >= 0 && e.Index < list.Items.Count && list.Items[e.Index] is Header ? S(34) : S(50);
    }

    private void DrawList(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= list.Items.Count) return;
        Graphics g = e.Graphics;
        Rectangle r = e.Bounds;
        object item = list.Items[e.Index];
        bool selected = (e.State & DrawItemState.Selected) != 0 && item is not Header;
        Skin.FillItem(g, r, this, selected, ThemeColors.Surface);
        using var bold = new Font(Font, FontStyle.Bold);
        using var small = new Font(Font.FontFamily, Font.Size * 0.88f);
        var tf = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;

        if (item is Header k)
        {
            TextRenderer.DrawText(g, k.Text, small, new Rectangle(r.X + S(10), r.Y + S(12), r.Width - S(20), S(20)), ThemeColors.Accent, tf);
            return;
        }
        int x = r.X + S(14);
        string line1, line2, rightText = "";
        Color rightColor = ThemeColors.Dimmed;
        Color entry = Color.Empty;
        if (item is ModelItem p)
        {
            line1 = p.Name;
            if (p.IsLlama)
            {
                var parts = new List<string> { p.E!.Short };
                if (p.Info != null) parts.Add(Gb(p.Info.Total));
                if (p.E.MmprojPath != null && !p.MmprojMissing) parts.Add("Bild");
                if (p.FileMissing) parts.Add("Datei fehlt!");
                line2 = string.Join(" · ", parts);
                if (p.E.Placement == Placement.Cpu) rightText = "RAM";
                else if (measurements.GetValueOrDefault(p.Model.Id) is { } meas && meas.Cmd == CmdKey(p.E))
                { rightText = $"{meas.Gb:0.0} GB"; rightColor = ThemeColors.Text; }
                else if (p.Info != null && p.E.Placement != Placement.Cpu)
                {
                    Estimate s = EstimateUsage(p.Info, p.E, p.MmprojSize);
                    rightText = "≈ " + Gb(s.Gpu);
                    rightColor = Rating(s.Gpu).Color;
                }
                else if (p.Info != null) rightText = "RAM";
            }
            else if (p.IsExl)
            {
                var parts = new List<string> { p.X!.Short };
                if (p.XWeights > 0) parts.Add(Gb(p.XWeights));
                if (p.X.Vision) parts.Add("Bild");
                if (p.FileMissing) parts.Add("Ordner fehlt!");
                line2 = string.Join(" · ", parts);
                if (measurements.GetValueOrDefault(p.Model.Id) is { } meas && meas.Cmd == ExlKey(p.X))
                { rightText = $"{meas.Gb:0.0} GB"; rightColor = ThemeColors.Text; }
                else if (!p.FileMissing)
                {
                    Estimate s = ExLlama.Calculate(p.XWeights, p.XConfig, p.X.Context, p.X.CacheMode);
                    rightText = "≈ " + Gb(s.Gpu);
                    rightColor = Rating(s.Gpu).Color;
                }
            }
            else line2 = p.Model.Kind + (p.Model.StrataPreset != null ? $" · Preset {p.Model.StrataPreset}" : "");
            if (loaded.Contains(p.Model.Id)) entry = ThemeColors.Green;
            if (p.FileMissing || p.MmprojMissing || (p.E != null && p.E.VisionMeta && p.E.MmprojPath == null)) entry = ThemeColors.Red;
        }
        else if (item is ExlFolderItem ef)
        {
            line1 = ef.Folder;
            line2 = Gb(ef.Weights) + (ef.Config?.Bpw is double bpw ? $" · {bpw:0.##} bpw" : "") + " · noch nicht eingetragen";
        }
        else
        {
            var d = (FileItem)item;
            line1 = LlamaModels.SuggestId(d.FileName);
            line2 = $"{Gb(d.Size)}" + (d.Info?.ParameterText is string pt ? $" · {pt}" : "") + ((QuantFromName(d.FileName) ?? d.Info?.Quantization) is { Length: > 0 } q ? $" · {q}" : "") + " · noch nicht eingetragen";
        }
        if (entry != Color.Empty)
        {
            using var b = new SolidBrush(entry);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.FillEllipse(b, r.X + S(4), r.Y + S(11), S(6), S(6));
        }
        int rightWidth = rightText.Length > 0 ? TextRenderer.MeasureText(rightText, small).Width + S(10) : 0;
        TextRenderer.DrawText(g, line1, bold, new Rectangle(x, r.Y + S(6), r.Width - x - rightWidth - S(6), S(22)), ThemeColors.Text, tf);
        TextRenderer.DrawText(g, line2, small, new Rectangle(x, r.Y + S(27), r.Width - x - S(10), S(20)), ThemeColors.Dimmed, tf);
        if (rightText.Length > 0)
            TextRenderer.DrawText(g, rightText, small, new Rectangle(r.Right - rightWidth - S(6), r.Y + S(8), rightWidth, S(20)), rightColor, tf | TextFormatFlags.Right);
    }

    private void SelectionChanged()
    {
        if (switchingSelection) return;
        int i = list.SelectedIndex;
        if (i < 0 || i >= list.Items.Count) return;
        if (list.Items[i] is Header)
        {
            switchingSelection = true;
            list.SelectedIndex = lastSelection >= 0 && lastSelection < list.Items.Count ? lastSelection : -1;
            switchingSelection = false;
            return;
        }
        if (changed && detail.Visible && i != lastSelection &&
            MessageBox.Show(this, "Die Änderungen sind noch nicht gespeichert. Verwerfen?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
        {
            switchingSelection = true;
            list.SelectedIndex = lastSelection;
            switchingSelection = false;
            return;
        }
        lastSelection = i;
        Display((Item)list.Items[i]);
    }

    // ================================================================== Detail anzeigen

    private void Display(Item p)
    {
        current = p;
        hf.Visible = missingPanel.Visible = false;
        detail.Visible = true;
        filling = true;
        try
        {
            detailStatus.Text = "";
            detailStatus.ForeColor = ThemeColors.Dimmed;
            capabilities.Controls.Clear();
            sourceLink.Visible = false;
            hfRow.Text = "";
            hfRow.Visible = false;
            mmprojLoad.Visible = false;
            exlArea.Visible = false;

            if (p is ExlFolderItem || p is ModelItem { IsExl: true })
            {
                DisplayExl(p);
                return;
            }
            if (p is ModelItem m && !m.IsLlama)
            {
                edited = null;
                title.Text = m.Name;
                subtitle.Text = $"{m.Model.Id}  ·  {m.Model.Kind}" + (m.Group != null ? $"  ·  Gruppe {m.Group}" : "");
                ShowRunning(m);
                bool image = ConfigFile.Block(m.Model.Id)?.Any(z => Regex.IsMatch(z, @"^      vision:\s*true")) ?? false;
                capabilities.Controls.Add(Chip("Text", ThemeColors.Text));
                capabilities.Controls.Add(image ? Chip("Bild ✓", ThemeColors.Green, "In config.yaml als bildfähig markiert (metadata.vision)") : Chip("kein Bild", ThemeColors.Dimmed));
                bool strata = m.Model.Kind == "Strata";
                Warn(strata
                    ? "Strata-Modelle stellt Strata selbst ein (Strata-Launcher). „Optimieren …“ lässt Strata die schnellsten Einstellungen für diesen PC suchen. " +
                      "Entfernen löscht auch das Preset in Strata, die Modelldateien in Data\\Strata bleiben."
                    : "Dieses Modell ist kein llama.cpp-, Strata- oder exllamav3-Modell – hier kann es nur entfernt werden.", ThemeColors.Dimmed);
                settingsArea.Visible = vramArea.Visible = false;
                save.Visible = discard.Visible = measure.Visible = false;
                infoArea.Visible = true;
                infoId.Text = m.Model.Id;
                ShowStrataInfo(m, strata);
                remove.Text = "Entfernen …";
                changed = false;
                return;
            }

            settingsArea.Visible = vramArea.Visible = true;
            save.Visible = discard.Visible = true;
            infoArea.Visible = tune.Visible = false;
            GgufInfo? info;
            string? origin = null;
            if (p is ModelItem mp)
            {
                edited = mp.E!.Copy();
                info = mp.Info;
                origin = mp.Origin;
                title.Text = mp.Name;
                idField.Text = mp.Model.Id;
                string file = Path.GetFileName(mp.E.ModelFile);
                subtitle.Text = $"{mp.Model.Id}  ·  {file}" + (info != null ? $"  ·  {Gb(info.Total)}" : "");
                ShowRunning(mp);
                save.Text = "Speichern";
                measure.Visible = true;
                remove.Text = "Entfernen …";
            }
            else
            {
                var d = (FileItem)p;
                info = d.Info;
                string? matching = LlamaModels.MmprojFiles().FirstOrDefault(f => f.StartsWith(LlamaModels.SuggestId(d.FileName), StringComparison.OrdinalIgnoreCase));
                edited = LlamaModels.Defaults(d.FileName, matching, true, 32768);
                if (info?.ContextTrained is > 0 and < 32768) edited.Context = info.ContextTrained;
                if (info != null && Budget > 0) Fit(edited, info, MmprojSize(edited));
                title.Text = edited.Name;
                idField.Text = "(wird beim Eintragen vergeben: " + ConfigFile.FreeId(LlamaModels.SuggestId(d.FileName), ConfigFile.ModelIds(File.ReadAllLines(Paths.SwapConfig))) + ")";
                subtitle.Text = $"{d.FileName}  ·  {Gb(d.Size)}  ·  noch nicht in config.yaml";
                runningText.Text = "";
                save.Text = "Eintragen";
                measure.Visible = false;
                remove.Text = "Datei löschen …";
            }

            ShowCapabilities(info, edited, origin);
            FillForm(edited, info);
            changed = p is FileItem;
            save.Enabled = changed;
            discard.Enabled = false;
            if (origin != null) _ = LoadHfRowAsync(origin, p);
        }
        finally { filling = false; }
        ShowEstimate();
        CheckWarnings();
        AdjustWidths();
        ClearMarker(right);
    }

    /// <summary>Angaben eines Strata-Presets (aus „strata launch --list-presets“) als Chips und Tabelle; liest die Presets bei Bedarf.</summary>
    private void ShowStrataInfo(ModelItem m, bool strata)
    {
        infoTable.Controls.Clear();
        infoTable.RowCount = 0;
        infoSection.Visible = infoTable.Visible = strata;
        tune.Visible = strata && m.Model.StrataPreset != null && Setup.StrataPresent();
        if (!strata) return;
        StrataPreset? p = Strata.Find(m.Model.StrataPreset);
        if (p == null)
        {
            if (Strata.Presets == null && Setup.StrataPresent())
            {
                InfoRow("Preset", (m.Model.StrataPreset ?? "–") + "  (Angaben werden gelesen …)");
                _ = ReloadStrataAsync(m);
            }
            else InfoRow("Preset", (m.Model.StrataPreset ?? "–") + (Setup.StrataPresent() ? "  (in Strata nicht gefunden)" : "  (Strata ist nicht installiert)"));
            return;
        }
        string Or(string? v, string fallback = "Strata-Standard") => string.IsNullOrWhiteSpace(v) ? fallback : v;
        string vision = p.Images switch { null or "" or "off" => "aus", "cpu" => "ja, Encoder auf der CPU", "gpu" => "ja, Encoder auf der GPU", var v => "ja (" + v + ")" };
        if (p.Context is int k) capabilities.Controls.Add(Chip($"{k / 1024}k Kontext", ThemeColors.Dimmed));
        if (!string.IsNullOrWhiteSpace(p.Drafting)) capabilities.Controls.Add(Chip("Drafting " + p.Drafting, ThemeColors.Blue, "Spekulatives Dekodieren: ein kleiner Entwurf beschleunigt die Ausgabe"));
        capabilities.Controls.Add(p.TunedPreset != null
            ? Chip("optimiert ✓", ThemeColors.Green, "Strata hat die schnellsten Einstellungen für diesen PC gesucht und speichert sie beim Preset")
            : Chip("nicht optimiert", ThemeColors.Yellow, "Mit „Optimieren …“ sucht Strata die schnellsten Einstellungen für diesen PC"));
        InfoRow("Preset", p.Name);
        InfoRow("Familie", Or(p.Family, "–"));
        InfoRow("Modell", Or(p.Model, "–"));
        InfoRow("Kontext (Token)", p.Context is int c ? $"{c:N0} ({c / 1024}k)" : "Strata-Standard");
        InfoRow("Bildverständnis", vision);
        InfoRow("Drafting", Or(p.Drafting));
        InfoRow("KV-Cache", Or(p.KvCache));
        InfoRow("Port (Strata)", p.Port?.ToString() ?? "Strata-Standard");
        InfoRow("Optimiert", p.TunedPreset != null ? "ja" + (p.TunedAt != null ? ", am " + Date(p.TunedAt) : "") : "nein");
        InfoRow("Zuletzt benutzt", p.LastUsed != null ? Date(p.LastUsed) : "–");
        InfoRow("Angelegt", p.Created != null ? Date(p.Created) : "–");
    }

    private void InfoRow(string label, string value)
    {
        int row = infoTable.RowCount++;
        infoTable.Controls.Add(new Label { Text = label, AutoSize = true, ForeColor = ThemeColors.Dimmed, Margin = new Padding(0, S(3), S(14), S(3)) }, 0, row);
        infoTable.Controls.Add(new Label { Text = value, AutoSize = true, ForeColor = ThemeColors.Text, UseMnemonic = false, Margin = new Padding(0, S(3), 0, S(3)) }, 1, row);
    }

    /// <summary>„2026-12-05 11:21:21.45“ bzw. „2026-11-29“ → „05.12.2026 11:21“ bzw. „29.11.2026“.</summary>
    private static string Date(string text) =>
        DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out DateTime d)
            ? (d.TimeOfDay == TimeSpan.Zero ? d.ToString("dd.MM.yyyy") : d.ToString("dd.MM.yyyy HH:mm"))
            : text;

    private async Task ReloadStrataAsync(ModelItem m)
    {
        await Strata.ReadAsync();
        if (!IsDisposed && current == m) Display(m);
    }

    /// <summary>Strata-Preset optimieren (strata tune auto): vorher alle Modelle entladen, läuft im Konsolenfenster.</summary>
    private async Task TuneAsync()
    {
        if (current is not ModelItem { Model.StrataPreset: string preset } m) return;
        var quick = new TaskDialogButton("Schnell (ca. 20 Minuten)");
        var thorough = new TaskDialogButton("Gründlich (bis 2 Stunden)");
        var page = new TaskDialogPage
        {
            Caption = "Strata optimieren",
            Heading = $"Preset „{preset}“ optimieren?",
            Text = "Strata misst die aktuellen Einstellungen, probiert einzelne Änderungen und speichert die schnellste als " +
                   "Optimierung des Presets – sie gilt dann bei jedem Start. Ist es schon am schnellsten, ändert sich nichts.\n\n" +
                   "Vorher werden alle Modelle entladen. Währenddessen keine Modelle benutzen (Chat, Translate, VS Code) und " +
                   "keine Bilder erzeugen – sonst stimmen die Messungen nicht. Der Fortschritt erscheint im Konsolenfenster.",
            Buttons = { quick, thorough, TaskDialogButton.Cancel },
            DefaultButton = quick,
        };
        TaskDialogButton answer = TaskDialog.ShowDialog(this, page);
        if (answer != quick && answer != thorough) return;
        tune.Enabled = remove.Enabled = false;
        try
        {
            Status("entlade alle Modelle …", ThemeColors.Yellow);
            await swap.UnloadAsync();
            Status("Optimierung läuft im Konsolenfenster …", ThemeColors.Yellow);
            await Strata.TuneAsync(preset, answer == thorough);
            if (!IsDisposed && current == m) Display(m);
            Status("Optimierung beendet – das Ergebnis steht im Konsolenfenster.", ThemeColors.Green);
        }
        catch (Exception ex) { Status("Optimieren: " + ex.Message, ThemeColors.Red); }
        finally { if (!IsDisposed) tune.Enabled = remove.Enabled = true; }
    }

    private void ShowCapabilities(GgufInfo? info, LlamaSettings e, string? origin)
    {
        capabilities.Controls.Clear();
        capabilities.Controls.Add(Chip("Text", ThemeColors.Text));
        GgufInfo? mm = e.MmprojFile is string f && File.Exists(f) ? Gguf.Read(f) : null;
        if (mm?.HasImage == true) capabilities.Controls.Add(Chip("Bild ✓", ThemeColors.Green, "mmproj-Datei mit Bild-Encoder ist eingestellt"));
        else capabilities.Controls.Add(Chip("kein Bild", ThemeColors.Dimmed, "Ohne mmproj-Datei versteht llama.cpp keine Bilder"));
        if (mm?.HasAudio == true) capabilities.Controls.Add(Chip("Audio ✓", ThemeColors.Green));
        if (info != null)
        {
            if (info.CanUseTools) capabilities.Controls.Add(Chip("Werkzeuge", ThemeColors.Blue, "Chat-Vorlage unterstützt Tool-Aufrufe (z. B. Bild-MCP, Websuche)"));
            if (info.CanThink) capabilities.Controls.Add(Chip("Denken", ThemeColors.Blue, "Chat-Vorlage kennt einen Denk-/Reasoning-Modus"));
            if (info.IsMoe) capabilities.Controls.Add(Chip($"MoE {info.ExpertsActive}/{info.Experts} Experten", ThemeColors.Yellow, "Mixture of Experts: viele Gewichte, aber nur wenige je Token aktiv – Experten können in den RAM"));
            if (info.ParameterText is string pt) capabilities.Controls.Add(Chip(pt + " Parameter", ThemeColors.Text));
            string quant = QuantFromName(e.ModelFile) ?? info.Quantization;
            if (quant.Length > 0) capabilities.Controls.Add(Chip(quant, ThemeColors.Text, "Quantisierung (aus dem Dateinamen, sonst aus dem GGUF-Kopf)"));
            capabilities.Controls.Add(Chip(info.Architecture, ThemeColors.Dimmed, "Architektur"));
            if (info.Layers > 0) capabilities.Controls.Add(Chip($"{info.Layers} Schichten", ThemeColors.Dimmed));
            if (info.ContextTrained > 0) capabilities.Controls.Add(Chip($"max. {info.ContextTrained / 1024}k Kontext", ThemeColors.Dimmed, "trainierte Kontextlänge"));
        }
        if (origin != null)
        {
            sourceLink.Text = "Hugging Face: " + origin;
            sourceLink.Tag = "https://huggingface.co/" + origin;
            sourceLink.Visible = true;
        }
    }

    private async Task LoadHfRowAsync(string repo, Item purpose)
    {
        try
        {
            if (!hfCache.TryGetValue(repo, out HfModel? m))
            {
                m = await HuggingFace.InfoAsync(repo, CancellationToken.None);
                hfCache[repo] = m;
            }
            if (current != purpose || IsDisposed) return;
            hfRow.Text = $"{m.TaskText}" + (m.License != null ? $"  ·  Lizenz {m.License}" : "") + (m.Base != null ? $"  ·  Basis {m.Base}" : "") +
                           $"  ·  ↓ {HuggingFace.Number(m.Downloads)}  ·  ♥ {HuggingFace.Number(m.Likes)}";
            hfRow.Visible = true;
            CheckWarnings();
        }
        catch { }
    }

    private void FillForm(LlamaSettings e, GgufInfo? info)
    {
        name.Text = e.Name;
        placement.SelectedIndex = (int)e.Placement;
        int n = info?.Layers ?? 0;
        layers.Maximum = n > 0 ? n : 999;
        layers.Value = Math.Clamp(e.Placement == Placement.Mixed ? e.GpuLayers : n > 0 ? n : 99, 0, (int)layers.Maximum);
        layerCount = n;
        cpuMoe.Maximum = n > 0 ? n : 999;
        cpuMoe.Value = Math.Clamp(e.CpuMoe, 0, (int)cpuMoe.Maximum);
        moeLabel.Visible = cpuMoe.Parent!.Visible = info?.IsMoe == true || e.CpuMoe > 0;

        context.Items.Clear();
        int max = info?.ContextTrained > 0 ? info.ContextTrained : int.MaxValue;
        foreach (int k in ContextSteps.Where(k => k * 1024 <= max)) context.Items.Add(k + "k");
        context.Text = e.Context % 1024 == 0 ? e.Context / 1024 + "k" : e.Context.ToString();
        contextHint.Text = info?.ContextTrained > 0 ? $"trainiert: {info.ContextTrained / 1024}k" : "";

        // Eigene Kombination (z. B. -ctk q8_0 -ctv q4_0) als vierter Eintrag – bleibt, solange er gewählt ist
        while (cacheType.Items.Count > 3) cacheType.Items.RemoveAt(3);
        int ci = Array.IndexOf(LlamaSettings.CacheTypes, e.CacheK);
        if (e.CacheK != e.CacheV || ci < 0) { cacheType.Items.Add($"K {e.CacheK} / V {e.CacheV} (eigene)"); cacheType.SelectedIndex = 3; }
        else cacheType.SelectedIndex = ci;
        flash.SelectedIndex = e.FlashAttn switch { "on" => 0, "off" => 1, _ => 2 };
        threads.Value = Math.Clamp(e.Threads, 0, 256);
        ttl.Value = Math.Clamp(e.Ttl / 60, 0, 10000);
        additional.Text = string.Join(" ", e.More);

        mmproj.Items.Clear();
        mmproj.Items.Add("keins (nur Text)");
        foreach (string f in LlamaModels.MmprojFiles()) mmproj.Items.Add(f);
        string? currentMm = e.MmprojPath != null ? Path.GetFileName(e.MmprojFile!) : null;
        if (currentMm != null && !mmproj.Items.Contains(currentMm)) mmproj.Items.Add(currentMm);
        mmproj.SelectedItem = currentMm ?? (object)"keins (nur Text)";
        AdjustVisibility();
    }

    private void AdjustVisibility()
    {
        bool mixed = placement.SelectedIndex == 1, cpu = placement.SelectedIndex == 2;
        // Nicht einstellbare Werte als Text statt als gesperrtes Feld
        layers.Visible = mixed;
        layersHint.Text = mixed ? (layerCount > 0 ? $"von {layerCount}" : "")
            : cpu ? "keine – läuft ganz auf dem Prozessor"
            : layerCount > 0 ? $"alle {layerCount}" : "alle";
        layersHint.ForeColor = mixed ? ThemeColors.Dimmed : ThemeColors.Text;
        layersHint.Margin = new Padding(mixed ? S(8) : 0, 0, 0, 0);
        cpuMoe.Visible = !cpu;
        moeHint.Text = cpu ? "entfällt – läuft ganz auf dem Prozessor" : "Schichten";
        moeHint.ForeColor = cpu ? ThemeColors.Text : ThemeColors.Dimmed;
        moeHint.Margin = new Padding(cpu ? 0 : S(8), 0, 0, 0);
        flash.Enabled = true;
    }

    /// <summary>Formular → bearbeitet; dann Schätzung und Warnungen neu.</summary>
    private void FormChanged()
    {
        if (filling || edited == null) return;
        LlamaSettings e = edited;
        e.Name = name.Text.Trim();
        e.Placement = (Placement)Math.Max(0, placement.SelectedIndex);
        e.GpuLayers = (int)layers.Value;
        e.CpuMoe = (int)cpuMoe.Value;
        if (ReadContext(context.Text) is int k) e.Context = k;
        if (cacheType.SelectedIndex is >= 0 and < 3) e.CacheK = e.CacheV = LlamaSettings.CacheTypes[cacheType.SelectedIndex];
        e.FlashAttn = flash.SelectedIndex switch { 0 => "on", 1 => "off", _ => "auto" };
        e.Threads = (int)threads.Value;
        e.Ttl = (int)ttl.Value * 60;
        e.More = LlamaSettings.Words(additional.Text);
        e.MmprojPath = mmproj.SelectedIndex > 0 ? "${modelle}/" + mmproj.SelectedItem : null;
        GgufInfo? mmInfo = e.MmprojFile is string mf && File.Exists(mf) ? Gguf.Read(mf) : null;
        e.VisionMeta = e.MmprojPath != null && (mmInfo == null || mmInfo.HasImage);
        AdjustVisibility();
        changed = true;
        save.Enabled = true;
        discard.Enabled = current is ModelItem;
        if (current is ModelItem mp) ShowCapabilities(mp.Info, e, mp.Origin);
        else if (current is FileItem dp) ShowCapabilities(dp.Info, e, null);
        ShowEstimate();
        CheckWarnings();
    }

    private static int? ReadContext(string t)
    {
        Match m = Regex.Match(t.Trim().ToLowerInvariant(), @"^(\d+(?:[.,]\d+)?)\s*(k|m)?$");
        if (!m.Success) return null;
        double z = double.Parse(m.Groups[1].Value.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture);
        if (m.Groups[2].Value == "k") z *= 1024;
        if (m.Groups[2].Value == "m") z *= 1024 * 1024;
        int k = (int)z;
        return k is >= 512 and <= 16 << 20 ? k : null;
    }

    private GgufInfo? CurrentInfo => current switch { ModelItem m => m.Info, FileItem d => d.Info, _ => null };

    private static long MmprojSize(LlamaSettings e) =>
        e.MmprojFile is string f && File.Exists(f) ? new FileInfo(f).Length : 0;

    private static Estimate EstimateUsage(GgufInfo info, LlamaSettings e, long mmproj) =>
        VramEstimate.Calculate(info, e.Context, Ngl(e), e.CpuMoe, e.CacheK, e.CacheV, e.FlashAttn != "off", mmproj, e.Placement == Placement.Cpu);

    private static string CmdKey(LlamaSettings e) => string.Join(" ", e.CmdLines());

    private (string Text, Color Color) Rating(long gpuBytes)
    {
        long budget = Budget;
        if (budget <= 0) return ("", ThemeColors.Dimmed);
        if (gpuBytes <= budget * 0.92) return ("passt", ThemeColors.Green);
        if (gpuBytes <= budget + Reserve) return ("knapp", ThemeColors.Yellow);   // passt nur, wenn sonst kaum etwas die Grafikkarte nutzt
        return ("zu groß", ThemeColors.Red);
    }

    private void ShowEstimate()
    {
        if (IsExlCurrent) { ShowExlEstimate(); return; }
        if (edited == null) return;
        GgufInfo? info = CurrentInfo;
        LlamaSettings e = edited;
        long total = gpu is { VramTotalMb: > 0 } g ? (long)g.VramTotalMb << 20 : 0;
        VramMeasurements.Measurement? meas = current is ModelItem mp ? measurements.GetValueOrDefault(mp.Model.Id) : null;
        bool measFits = meas != null && meas.Cmd == CmdKey(e);
        if (info == null)
        {
            bar.Set(null, total, measFits ? (long)(meas!.Gb * 1073741824) : null);
            vramText.Text = "Der Kopf der GGUF-Datei ist nicht lesbar (Datei fehlt?) – keine Schätzung möglich.";
            fit.Visible = false;
            return;
        }
        long mm = MmprojSize(e);
        Estimate s = EstimateUsage(info, e, mm);
        bar.Set(e.Placement == Placement.Cpu ? null : s, total, measFits ? (long)(meas!.Gb * 1073741824) : null);

        var t = new List<string>();
        if (e.Placement != Placement.Cpu)
        {
            (string rating, _) = Rating(s.Gpu);
            t.Add($"Grafikkarte ≈ {Gb(s.Gpu)}" + (rating.Length > 0 ? $" – {rating}" : ""));   // Aufteilung zeigt die Legende
        }
        else t.Add("Läuft nur auf dem Prozessor – belegt keinen Grafikspeicher.");
        (double ramUsed, double ramTotal) = SystemInfo.Ram();
        if (s.Ram > 64L << 20) t.Add($"Arbeitsspeicher ≈ {Gb(s.Ram)} (PC hat {ramTotal:0} GB)");

        long budget = Budget;
        if (budget > 0 && e.Placement != Placement.Cpu)
        {
            int maxK = VramEstimate.MaxContext(info, budget, Ngl(e), e.CpuMoe, e.CacheK, e.CacheV, e.FlashAttn != "off", mm);
            if (maxK == 0) t.Add("Passt mit diesen Einstellungen selbst mit kleinem Kontext nicht – „Passend einstellen“ verteilt das Modell auf GPU und CPU.");
            else t.Add($"Mit diesen Einstellungen passt Kontext bis ca. {maxK / 1024}k" + (info.ContextTrained > 0 && maxK >= info.ContextTrained ? " (= Maximum des Modells)." : "."));
        }
        if (meas != null)
            t.Add($"Gemessen: {meas.Gb:0.0} GB am {meas.ToTime:dd.MM. HH:mm} (geladen in {meas.Seconds:0} s)" + (measFits ? "" : " – mit anderen Einstellungen"));
        t.Add("Schätzung aus dem GGUF-Kopf (± 10 %), 0,8 GB bleiben für Windows frei.");
        vramText.Text = string.Join("\n", t);
        fit.Visible = budget > 0 && e.Placement != Placement.Cpu && s.Gpu > budget;
    }

    private void CheckWarnings()
    {
        if (edited == null) return;
        LlamaSettings e = edited;
        var w = new List<string>();
        Color color = ThemeColors.Yellow;
        mmprojLoad.Visible = false;
        if (current is ModelItem { FileMissing: true }) { w.Add($"Die Modelldatei fehlt: {e.ModelFile}"); color = ThemeColors.Red; }
        if (e.MmprojFile is string mf && !File.Exists(mf)) { w.Add($"Die mmproj-Datei fehlt ({Path.GetFileName(mf)}) – Bilder gehen nicht, llama-server startet evtl. gar nicht."); color = ThemeColors.Red; }
        if (current is ModelItem mp && mp.E != null && mp.E.VisionMeta && mp.E.MmprojPath == null && !changed)
        {
            w.Add("In config.yaml als bildfähig markiert (metadata.vision), aber ohne mmproj – der Chat schickt Bilder, die das Modell nicht lesen kann. Speichern behebt die Markierung.");
            color = ThemeColors.Red;
            save.Enabled = true;
        }
        if (current is ModelItem mp3 && mp3.E != null && mp3.E.MmprojPath != null && !mp3.E.VisionMeta && !changed)
        {
            w.Add("Hat eine mmproj-Datei, ist aber nicht als bildfähig markiert – der Chat bietet es für Bilder nicht an. Speichern setzt die Markierung.");
            save.Enabled = true;
        }
        string? repo = current is ModelItem m2 ? m2.Origin : null;
        if (e.MmprojPath == null && repo != null && hfCache.TryGetValue(repo, out HfModel? hm) && hm.Image)
        {
            w.Add("Laut Hugging Face versteht das Modell Bilder – dafür fehlt nur die mmproj-Datei.");
            mmprojLoad.Visible = true;
        }
        if (e.MmprojPath != null && e.MmprojFile is string mf2 && File.Exists(mf2) && Gguf.Read(mf2) is { HasImage: false } mmi)
            w.Add(mmi.HasAudio ? "Die gewählte mmproj-Datei kann nur Audio, keine Bilder." : "Die gewählte mmproj-Datei ist kein Bild-Encoder.");
        if (e.MmprojPath != null && e.MmprojFile is string mf3 && CurrentInfo is GgufInfo inf && Gguf.Read(mf3) is GgufInfo mmInf
            && mmInf.Name is { Length: >= 4 } && inf.Name != null && !NamesSimilar(inf.Name, mmInf.Name))
            w.Add($"Die mmproj-Datei („{mmInf.Name}“) gehört evtl. zu einem anderen Modell als „{inf.Name}“ – dann versteht es Bilder falsch oder lädt nicht.");
        Warn(w.Count > 0 ? string.Join("\n", w) : null, color);
    }

    private static bool NamesSimilar(string a, string b)
    {
        static string Base(string s) => Regex.Replace(s.ToLowerInvariant(), @"[^a-z0-9]", "");
        string x = Base(a), y = Base(b);
        int n = Math.Min(Math.Min(x.Length, y.Length), 6);
        return n == 0 || x[..n] == y[..n];
    }

    private void Warn(string? text, Color color)
    {
        warning.Visible = text != null;
        warning.Text = text ?? "";
        warning.ForeColor = color;
    }

    // ================================================================== Passend einstellen

    private void Fit()
    {
        if (IsExlCurrent) { FitExl(); return; }
        if (edited == null || CurrentInfo is not GgufInfo info) return;
        Fit(edited, info, MmprojSize(edited));
        filling = true;
        try { FillForm(edited, info); } finally { filling = false; }
        FormChanged();
        detailStatus.ForeColor = ThemeColors.Dimmed;
        detailStatus.Text = edited.Placement switch
        {
            Placement.Gpu when edited.CpuMoe > 0 => $"Experten der ersten {edited.CpuMoe} Schichten liegen jetzt im RAM, der Rest auf der GPU.",
            Placement.Gpu => "Passt ganz auf die Grafikkarte.",
            Placement.Mixed => $"{edited.GpuLayers} von {info.Layers} Schichten auf der GPU, der Rest auf der CPU (langsamer).",
            _ => "Passt nicht auf die Grafikkarte – läuft jetzt auf der CPU. Kleinerer Kontext oder kleinere Variante hilft.",
        };
    }

    /// <summary>GPU, sonst MoE-Experten in den RAM, sonst Schichten aufteilen, sonst CPU – bei gleichem Kontext.</summary>
    private void Fit(LlamaSettings e, GgufInfo g, long mm)
    {
        long budget = Budget;
        if (budget <= 0) return;
        bool fa = e.FlashAttn != "off";
        long Gpu(int ngl, int moe) => VramEstimate.Calculate(g, e.Context, ngl, moe, e.CacheK, e.CacheV, fa, mm, false).Gpu;
        if (Gpu(999, 0) <= budget) { e.Placement = Placement.Gpu; e.CpuMoe = 0; return; }
        if (g.IsMoe)
            for (int moe = 1; moe <= g.Layers; moe++)
                if (Gpu(999, moe) <= budget) { e.Placement = Placement.Gpu; e.CpuMoe = moe; return; }
        for (int ngl = g.Layers; ngl >= 1; ngl--)
            if (Gpu(ngl, 0) <= budget) { e.Placement = Placement.Mixed; e.GpuLayers = ngl; e.CpuMoe = 0; return; }
        e.Placement = Placement.Cpu;
        e.CpuMoe = 0;
    }

    // ================================================================== Speichern, Messen, Entfernen

    private async Task SaveAsync()
    {
        if (IsExlCurrent) { await SaveExlAsync(); return; }
        if (edited == null || current == null) return;
        LlamaSettings e = edited;
        if (e.Name.Length == 0) { Status("Bitte einen Namen angeben.", ThemeColors.Red); return; }
        if (ReadContext(context.Text) == null) { Status("Kontext bitte als Zahl angeben, z. B. 32k oder 32768.", ThemeColors.Red); return; }
        save.Enabled = false;
        try
        {
            string id;
            if (current is ModelItem mp)
            {
                id = mp.Model.Id;
                List<string> updated = e.ApplyBlock(mp.Block!);
                // nur zwischen gpu und cpu verschieben – eigene Gruppen bleiben
                string? groupName = mp.Group is "gpu" or "cpu" or null ? (e.Placement == Placement.Cpu ? "cpu" : "gpu") : null;
                ConfigFile.ReplaceBlock(id, updated, groupName);
            }
            else
            {
                var d = (FileItem)current;
                if (LlamaModels.Used().Contains(d.FileName)
                    && MessageBox.Show(this, $"{d.FileName} ist schon als Modell eingetragen. Trotzdem ein weiteres Modell damit anlegen?", Text,
                                       MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                    return;
                id = LlamaModels.AddEntry(LlamaModels.SuggestId(d.FileName), e, d.FileName, null);
            }
            changed = false;
            Status("Gespeichert – llama-swap startet neu …", ThemeColors.Yellow);
            await RestartAsync();
            await LoadListAsync(selectedId: id);
            Status("Gespeichert. llama-swap ist neu gestartet – „Laden & VRAM messen“ zeigt den echten Verbrauch.", ThemeColors.Green);
        }
        catch (Exception ex) { Status(ex.Message, ThemeColors.Red); save.Enabled = true; }
    }

    private async Task RestartAsync()
    {
        MarkChanged = true;
        clock.Stop();
        try { await restartSwap(); }
        finally { if (!IsDisposed) clock.Start(); }
    }

    private async Task MeasureAsync()
    {
        if (current is not ModelItem mp || (mp.E == null && mp.X == null)) return;
        string key = mp.X != null ? ExlKey(mp.X) : CmdKey(mp.E!);
        if (changed) { Status("Erst speichern – gemessen wird, was in config.yaml steht.", ThemeColors.Yellow); return; }
        if (gpu == null) { Status("Keine NVIDIA-Grafikkarte/nvidia-smi gefunden – Messen geht nicht.", ThemeColors.Red); return; }
        measure.Enabled = save.Enabled = remove.Enabled = false;
        try
        {
            for (int i = 0; i < 30 && !await swap.RunningAsync(); i++)
            {
                Status("warte auf llama-swap …", ThemeColors.Yellow);
                await Task.Delay(1000);
            }
            if (!await swap.RunningAsync()) { Status("llama-swap läuft nicht.", ThemeColors.Red); return; }
            Status("entlade alle Modelle (Grafikkarte frei machen) …", ThemeColors.Yellow);
            await swap.UnloadAsync();
            await Task.Delay(2500);
            GpuInfo? before = await SystemInfo.GpuAsync();
            if (before == null) { Status("nvidia-smi antwortet nicht.", ThemeColors.Red); return; }
            Status($"lade „{mp.Name}“ … (Grundlast {before.VramUsedMb / 1024.0:0.0} GB)", ThemeColors.Yellow);
            var time = Stopwatch.StartNew();
            string? error = await swap.LoadAsync(mp.Model.Id);
            if (error != null) { Status("Laden fehlgeschlagen: " + error + " – Details in Data\\Logs\\llama-swap.log", ThemeColors.Red); return; }
            for (int i = 0; i < 600; i++)
            {
                List<RunningModel>? l = await swap.CurrentAsync();
                if (l?.FirstOrDefault(m => m.Id == mp.Model.Id) is { Ready: true }) break;
                await Task.Delay(1000);
            }
            time.Stop();
            await Task.Delay(1500);
            GpuInfo? afterwards = await SystemInfo.GpuAsync();
            if (afterwards == null) { Status("nvidia-smi antwortet nicht.", ThemeColors.Red); return; }
            double gb = Math.Max(0, (afterwards.VramUsedMb - before.VramUsedMb) / 1024.0);
            VramMeasurements.Remember(mp.Model.Id, new VramMeasurements.Measurement(gb, key, DateTime.Now, time.Elapsed.TotalSeconds));
            measurements = VramMeasurements.All();
            Status($"Gemessen: {gb:0.0} GB Grafikspeicher, geladen in {time.Elapsed.TotalSeconds:0} s. Das Modell bleibt geladen.", ThemeColors.Green);
            await LiveAsync();
            ShowEstimate();
            list.Invalidate();
        }
        catch (Exception ex) { Status(ex.Message, ThemeColors.Red); }
        finally
        {
            measure.Enabled = remove.Enabled = true;
            save.Enabled = changed;
        }
    }

    /// <summary>GGUF-Dateien (inkl. aller Teile) dieses Modells, die kein anderes Modell nutzt.</summary>
    private static List<string> OwnFiles(ConfigFile.Model m)
    {
        List<ConfigFile.Model> all = ConfigFile.Models();
        var others = all.Where(x => x.Id != m.Id).SelectMany(x => x.Gguf).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var files = new List<string>();
        foreach (string f in m.Gguf.Where(f => !others.Contains(f)))
            files.AddRange(FileParts(f));
        return files.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static IEnumerable<string> FileParts(string f)
    {
        Match part = Regex.Match(f, @"^(.*)-\d{5}-of-(\d{5})\.gguf$", RegexOptions.IgnoreCase);
        IEnumerable<string> hits = part.Success
            ? Directory.Exists(LlamaModels.ModelFolder) ? Directory.GetFiles(LlamaModels.ModelFolder, $"{part.Groups[1].Value}-*-of-{part.Groups[2].Value}.gguf") : Array.Empty<string>()
            : new[] { Path.Combine(LlamaModels.ModelFolder, f) };
        return hits.Where(File.Exists);
    }

    private async Task RemoveAsync()
    {
        if (IsExlCurrent) { await RemoveExlAsync(); return; }
        if (current is FileItem d)
        {
            List<string> parts = FileParts(d.FileName).ToList();
            if (MessageBox.Show(this, $"{string.Join(", ", parts.Select(Path.GetFileName))} ({Gb(d.Size)}) in den Papierkorb legen?", Text,
                                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            try { foreach (string f in parts) ToRecycleBin(f); }
            catch (Exception ex) { Status(ex.Message, ThemeColors.Red); return; }
            current = null;
            changed = false;
            await LoadListAsync();
            return;
        }
        if (current is not ModelItem mp) return;
        ConfigFile.Model m = mp.Model;
        List<string> files = m.Kind == "llama.cpp" ? OwnFiles(m) : new();
        DialogResult response;
        if (files.Count > 0)
            response = MessageBox.Show(this,
                $"„{mp.Name}“ ({m.Id}) aus config.yaml entfernen.\n\nAuch die Datei(en) in den Papierkorb legen?\n" +
                string.Join("\n", files.Select(f => "  • " + Path.GetFileName(f))) + $"\n({Gb(files.Sum(f => new FileInfo(f).Length))})\n\n" +
                "Ja = Eintrag und Dateien   ·   Nein = nur den Eintrag", Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
        else
            response = MessageBox.Show(this, $"„{mp.Name}“ ({m.Id}) wirklich entfernen?" +
                (m.Kind == "Strata" ? $"\n\nDas Strata-Preset „{m.StrataPreset}“ wird mit gelöscht, die Modelldateien in Data\\Strata bleiben." : ""),
                Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) == DialogResult.OK ? DialogResult.No : DialogResult.Cancel;
        if (response == DialogResult.Cancel) return;
        remove.Enabled = false;
        try
        {
            if (m.Kind == "Strata" && m.StrataPreset != null && Setup.StrataPresent())
            {
                Status("lösche Strata-Preset …", ThemeColors.Yellow);
                if (!await Strata.DeletePresetAsync(m.StrataPreset))
                    throw new Exception($"Strata-Preset „{m.StrataPreset}“ ließ sich nicht löschen – bitte im Strata-Launcher löschen. Der Eintrag bleibt.");
            }
            if (loaded.Contains(m.Id)) await swap.UnloadAsync(m.Id);
            ConfigFile.Remove(m.Id);
            VramMeasurements.Forget(m.Id);
            if (response == DialogResult.Yes) foreach (string f in files) ToRecycleBin(f);
            current = null;
            changed = false;
            Status("Entfernt – llama-swap startet neu …", ThemeColors.Yellow);
            await RestartAsync();
            await LoadListAsync();
            Status($"„{m.Id}“ entfernt" + (response == DialogResult.Yes && files.Count > 0 ? $", {files.Count} Datei(en) im Papierkorb." : "."), ThemeColors.Green);
        }
        catch (Exception ex) { Status(ex.Message, ThemeColors.Red); }
        finally { remove.Enabled = true; }
    }

    private void Status(string text, Color color)
    {
        detailStatus.Text = text;
        detailStatus.ForeColor = color;
    }

    // ================================================================== Datei wählen, mmproj nachladen

    private async Task ChooseFileAsync()
    {
        using var d = new OpenFileDialog
        {
            Title = "GGUF-Datei wählen", Filter = "GGUF-Modell (*.gguf)|*.gguf",
            InitialDirectory = Directory.Exists(Paths.Downloads) ? Paths.Downloads : Paths.Root,
        };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        string f = Path.GetFileName(d.FileName);
        if (!string.Equals(Path.GetDirectoryName(d.FileName), LlamaModels.ModelFolder, StringComparison.OrdinalIgnoreCase))
        {
            string target = Path.Combine(LlamaModels.ModelFolder, f);
            if (File.Exists(target)) { MessageBox.Show(this, $"In Data\\Models liegt schon eine Datei {f}.", Text); return; }
            if (MessageBox.Show(this, $"{f} nach Data\\Models verschieben (dort sucht llama.cpp die Modelle)?", Text,
                                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            Directory.CreateDirectory(LlamaModels.ModelFolder);
            Status("verschiebe nach Data\\Models … (über Laufwerke hinweg dauert das)", ThemeColors.Yellow);
            try { await Task.Run(() => File.Move(d.FileName, target, false)); }
            catch (Exception ex) { Status(ex.Message, ThemeColors.Red); return; }
        }
        if (f.Contains("mmproj", StringComparison.OrdinalIgnoreCase))
        {
            Status($"{f} ist ein Bild-Projektor (mmproj) – beim Modell unter „Bildverständnis“ auswählen.", ThemeColors.Green);
            if (current != null) Display(current);
            return;
        }
        await LoadListAsync(selectedFile: f);
    }

    private async Task LoadMmprojLaterAsync()
    {
        if (current is not ModelItem mp || mp.Origin == null || mp.E == null) return;
        string repo = mp.Origin;
        mmprojLoad.Enabled = false;
        download = new CancellationTokenSource();
        try
        {
            Status("suche mmproj in " + repo + " …", ThemeColors.Yellow);
            (_, List<GgufVariant> proj) = await LlamaModels.FilesAsync(repo, download.Token);
            if (proj.Count == 0) { Status("Das Repo hat keine mmproj-Datei. Manche Modelle bekommen sie aus einem anderen Repo (z. B. vom Basismodell).", ThemeColors.Red); return; }
            GgufVariant p = proj.FirstOrDefault(m => m.Label.Contains("F16", StringComparison.OrdinalIgnoreCase)) ?? proj[0];
            string target = LlamaModels.SuggestId(Path.GetFileName(mp.E.ModelFile)) + "-" + p.FirstFile;
            await LlamaModels.LoadAsync(repo, p.FilePaths, _ => target, new Progress<(string Text, double Share)>(x => Status(x.Text, ThemeColors.Yellow)), download.Token);
            filling = true;
            try
            {
                if (!mmproj.Items.Contains(target)) mmproj.Items.Add(target);
                mmproj.SelectedItem = target;
            }
            finally { filling = false; }
            FormChanged();
            Status($"{target} geladen und ausgewählt – „Speichern“ übernimmt es.", ThemeColors.Green);
        }
        catch (OperationCanceledException) { Status("Abgebrochen.", ThemeColors.Red); }
        catch (Exception ex) { Status(ex.Message, ThemeColors.Red); }
        finally { download?.Dispose(); download = null; mmprojLoad.Enabled = true; }
    }

    // ================================================================== Hugging Face

    private void ShowHf()
    {
        if (changed && detail.Visible && current is ModelItem &&
            MessageBox.Show(this, "Die Änderungen sind noch nicht gespeichert. Verwerfen?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        changed = false;
        detail.Visible = missingPanel.Visible = false;
        PrepareHf(engine == Engine.Exl);
        hf.Visible = true;
        switchingSelection = true;
        list.SelectedIndex = -1;
        lastSelection = -1;
        switchingSelection = false;
        hfSearch.Focus();
    }

    private async Task HfSearchAsync()
    {
        string t = hfSearch.Text.Trim();
        if (t.Length == 0) return;
        hfCts?.Cancel();
        hfCts = new CancellationTokenSource();
        CancellationToken ct = hfCts.Token;
        hfResults.Items.Clear();
        try
        {
            if (t.Contains('/') && LlamaModels.RepoFrom(t) is string repo)
            {
                var m = new HfModel { Id = repo };
                hfResults.Items.Add(m);
                hfResults.SelectedIndex = 0;
                return;
            }
            HfReport("suche …", ThemeColors.Yellow);
            string sort = hfSort.SelectedIndex switch { 1 => "likes", 2 => "lastModified", 3 => "trendingScore", _ => "downloads" };
            List<HfModel> list = await HuggingFace.SearchAsync(t, sort, ct, hfExl ? "exl3" : "gguf");
            if (ct.IsCancellationRequested) return;
            foreach (HfModel m in list) hfResults.Items.Add(m);
            HfReport(list.Count == 0 ? "Nichts gefunden." : $"{list.Count} Repos – eins auswählen.", list.Count == 0 ? ThemeColors.Red : ThemeColors.Dimmed);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { HfReport("Suche fehlgeschlagen: " + ex.Message, ThemeColors.Red); }
    }

    private void DrawHfResult(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || hfResults.Items[e.Index] is not HfModel m) return;
        Graphics g = e.Graphics;
        Rectangle r = e.Bounds;
        bool selected = (e.State & DrawItemState.Selected) != 0;
        Skin.FillItem(g, r, this, selected, ThemeColors.Surface);
        using var bold = new Font(Font, FontStyle.Bold);
        using var small = new Font(Font.FontFamily, Font.Size * 0.88f);
        var tf = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        string kind = m.PipelineTask == null ? "" : m.Image ? "Bild + Text" : m.TaskText;
        TextRenderer.DrawText(g, m.Id, bold, new Rectangle(r.X + S(10), r.Y + S(4), r.Width - S(150), S(20)), ThemeColors.Text, tf);
        if (kind.Length > 0)
            TextRenderer.DrawText(g, kind, small, new Rectangle(r.Right - S(140), r.Y + S(5), S(130), S(20)), m.Image ? ThemeColors.Green : ThemeColors.Dimmed, tf | TextFormatFlags.Right);
        var parts = new List<string>();
        if (m.Parameter > 0) parts.Add(Gguf.ParameterText(m.Parameter) + " Parameter");
        if (m.Architecture != null) parts.Add(m.Architecture);
        if (m.Downloads > 0) parts.Add("↓ " + HuggingFace.Number(m.Downloads));
        if (m.Likes > 0) parts.Add("♥ " + HuggingFace.Number(m.Likes));
        if (m.MarkChanged is DateTime d) parts.Add(d.ToString("dd.MM.yyyy"));
        TextRenderer.DrawText(g, string.Join("  ·  ", parts), small, new Rectangle(r.X + S(10), r.Y + S(23), r.Width - S(20), S(18)), ThemeColors.Dimmed, tf);
    }

    private async Task ShowHfRepoAsync(HfModel selection)
    {
        hfCts?.Cancel();
        hfCts = new CancellationTokenSource();
        CancellationToken ct = hfCts.Token;
        hfModel = null;
        hfHeader = null;
        hfVariants.Items.Clear();
        hfMmproj.Items.Clear();
        hfChips.Controls.Clear();
        hfTitle.Text = selection.Id;
        hfInfo.Text = "";
        hfLink.Tag = "https://huggingface.co/" + selection.Id;
        hfLink.Text = "Auf Hugging Face öffnen";
        hfLink.Visible = true;
        CheckHfButton();
        HfReport("lade Angaben und Dateiliste …", ThemeColors.Yellow);
        try
        {
            Task<HfModel> infoT = HuggingFace.InfoAsync(selection.Id, ct);
            Task<(List<GgufVariant> Models, List<GgufVariant> Mmproj)> filesT = LlamaModels.FilesAsync(selection.Id, ct);
            HfModel m;
            try { m = await infoT; } catch (Exception ex) when (ex is not OperationCanceledException) { m = selection; HfReport(ex.Message, ThemeColors.Red); }
            (List<GgufVariant> models2, List<GgufVariant> proj) = await filesT;
            if (ct.IsCancellationRequested) return;
            hfModel = m;
            hfCache[m.Id] = m;
            hfMmprojList = proj;

            ShowHfChips(m, null, proj.Count > 0);
            var info = new List<string>();
            if (m.Base != null) info.Add("Basismodell: " + m.Base);
            if (m.License != null) info.Add("Lizenz: " + m.License);
            if (m.MarkChanged is DateTime d) info.Add("aktualisiert " + d.ToString("dd.MM.yyyy"));
            if (m.Downloads > 0) info.Add($"↓ {HuggingFace.Number(m.Downloads)} Downloads (30 Tage)");
            if (m.Likes > 0) info.Add($"♥ {HuggingFace.Number(m.Likes)}");
            if (m.Locked) info.Add("⚠ Zugang nur nach Anmeldung/Lizenz-Bestätigung (HF_TOKEN)");
            hfInfo.Text = string.Join("   ·   ", info);

            foreach (GgufVariant v in models2) hfVariants.Items.Add(v);
            hfMmproj.Items.Add("keins (nur Text)");
            foreach (GgufVariant p in proj) hfMmproj.Items.Add(p);
            int preferred = proj.FindIndex(p => p.Label.Contains("F16", StringComparison.OrdinalIgnoreCase));
            hfMmproj.SelectedIndex = proj.Count == 0 ? 0 : 1 + Math.Max(0, preferred);
            if (models2.Count == 0) { HfReport("Keine GGUF-Modelldateien in diesem Repo.", ThemeColors.Red); return; }
            int q4 = models2.FindIndex(v => v.Label.Contains("Q4_K_M", StringComparison.OrdinalIgnoreCase));
            GgufVariant sample = models2[q4 >= 0 ? q4 : models2.Count / 2];
            hfVariants.SelectedItem = sample;

            HfReport("lese den GGUF-Kopf (nur die ersten MB) für die Speicher-Schätzung …", ThemeColors.Yellow);
            hfHeader = await HuggingFace.HeaderAsync(m.Id, sample.FilePaths[0], sample.FirstSize, sample.Size, ct);
            if (ct.IsCancellationRequested) return;
            ShowHfChips(m, hfHeader, proj.Count > 0);
            hfVariants.Invalidate();
            // Vorauswahl: größte Variante, die bei gewähltem Kontext ganz auf die GPU passt
            if (Budget > 0)
            {
                GgufVariant? top = models2.Where(v => HfEstimate(v)?.Gpu <= Budget * 0.92).OrderByDescending(v => v.Size)
                                             .FirstOrDefault(v => v.Size <= sample.Size * 1.6);
                if (top != null) hfVariants.SelectedItem = top;
            }
            HfReport(proj.Count > 0 || !m.Image
                ? "Variante wählen. Rechts steht der geschätzte Grafikspeicher bei gewähltem Kontext."
                : "Achtung: Laut Hugging Face versteht das Modell Bilder, aber das Repo hat keine mmproj-Datei – ohne sie nur Text.", proj.Count > 0 || !m.Image ? ThemeColors.Dimmed : ThemeColors.Yellow);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { HfReport(ex.Message, ThemeColors.Red); }
        CheckHfButton();
    }

    private void ShowHfChips(HfModel m, GgufInfo? header, bool hasMmproj)
    {
        hfChips.Controls.Clear();
        hfChips.Controls.Add(Chip("Text", ThemeColors.Text));
        if (m.Image && hasMmproj) hfChips.Controls.Add(Chip("Bild ✓", ThemeColors.Green, "Versteht Bilder – mit der mmproj-Datei (unten auswählen)"));
        else if (m.Image) hfChips.Controls.Add(Chip("Bild (mmproj fehlt im Repo)", ThemeColors.Yellow));
        else if (hasMmproj) hfChips.Controls.Add(Chip("Bild ✓ (mmproj vorhanden)", ThemeColors.Green));
        else hfChips.Controls.Add(Chip("kein Bild", ThemeColors.Dimmed));
        if (m.Audio) hfChips.Controls.Add(Chip("Audio", ThemeColors.Green));
        if (m.Tools || header?.CanUseTools == true) hfChips.Controls.Add(Chip("Werkzeuge", ThemeColors.Blue));
        if (m.Thinking || header?.CanThink == true) hfChips.Controls.Add(Chip("Denken", ThemeColors.Blue));
        if (header?.IsMoe == true) hfChips.Controls.Add(Chip($"MoE {header.ExpertsActive}/{header.Experts} Experten", ThemeColors.Yellow));
        if (m.Parameter > 0) hfChips.Controls.Add(Chip(Gguf.ParameterText(m.Parameter) + " Parameter", ThemeColors.Text));
        if (m.Architecture != null) hfChips.Controls.Add(Chip(m.Architecture, ThemeColors.Dimmed));
        if (header?.Layers > 0) hfChips.Controls.Add(Chip($"{header.Layers} Schichten", ThemeColors.Dimmed));
        int ctx = header?.ContextTrained > 0 ? header.ContextTrained : m.Context;
        if (ctx > 0) hfChips.Controls.Add(Chip($"max. {ctx / 1024}k Kontext", ThemeColors.Dimmed));
    }

    private int HfContextValue => int.Parse(((string?)hfContext.SelectedItem ?? "32k").TrimEnd('k')) * 1024;

    private Estimate? HfEstimate(GgufVariant v)
    {
        if (hfHeader == null) return null;
        GgufInfo g = hfHeader.Scaled(v.Size);
        long mm = hfMmproj.SelectedItem is GgufVariant p ? p.Size : 0;
        bool cpu = hfPlacement.SelectedIndex == 1;
        int ctx = Math.Min(HfContextValue, g.ContextTrained > 0 ? g.ContextTrained : int.MaxValue);
        return VramEstimate.Calculate(g, ctx, cpu ? 0 : 999, 0, cpu ? "f16" : "q8_0", cpu ? "f16" : "q8_0", true, mm, cpu);
    }

    private void DrawHfVariant(object? sender, DrawItemEventArgs e)
    {
        if (e.Index >= 0 && hfVariants.Items[e.Index] is Exl3Variant xv) { DrawHfExlVariant(e, xv); return; }
        if (e.Index < 0 || hfVariants.Items[e.Index] is not GgufVariant v) return;
        Graphics g = e.Graphics;
        Rectangle r = e.Bounds;
        bool selected = (e.State & DrawItemState.Selected) != 0;
        Skin.FillItem(g, r, this, selected, ThemeColors.Surface);
        var tf = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
        bool exists = File.Exists(Path.Combine(LlamaModels.ModelFolder, v.FirstFile));
        TextRenderer.DrawText(g, v.Label + (exists ? "   (schon geladen)" : ""), Font, new Rectangle(r.X + S(10), r.Y, r.Width - S(360), r.Height), ThemeColors.Text, tf);
        TextRenderer.DrawText(g, Gb(v.Size) + (v.FilePaths.Count > 1 ? $" ({v.FilePaths.Count} Teile)" : ""), Font,
                              new Rectangle(r.Right - S(350), r.Y, S(130), r.Height), ThemeColors.Dimmed, tf | TextFormatFlags.Right);
        string text;
        Color color;
        if (hfPlacement.SelectedIndex == 1) { text = "CPU – kein VRAM"; color = ThemeColors.Dimmed; }
        else if (HfEstimate(v) is Estimate s)
        {
            (string rating, Color f) = Rating(s.Gpu);
            text = $"≈ {Gb(s.Gpu)}" + (rating.Length > 0 ? $"  {(rating == "passt" ? "✓" : rating == "knapp" ? "~" : "✗")} {rating}" : "");
            color = f;
        }
        else { text = hfHeader == null ? "…" : ""; color = ThemeColors.Dimmed; }
        TextRenderer.DrawText(g, text, Font, new Rectangle(r.Right - S(210), r.Y, S(200), r.Height), color, tf | TextFormatFlags.Right);
    }

    private void CheckHfButton() =>
        hfLoad.Enabled = download == null && hfModel != null && hfVariants.SelectedItem is GgufVariant or Exl3Variant;

    private void HfReport(string text, Color color)
    {
        hfStatus.Text = text;
        hfStatus.ForeColor = color;
    }

    private async Task HfDownloadAsync()
    {
        if (hfExl) { await HfExlDownloadAsync(); return; }
        if (hfModel == null || hfVariants.SelectedItem is not GgufVariant v) return;
        string repo = hfModel.Id;
        GgufVariant? proj = hfMmproj.SelectedItem as GgufVariant;
        bool gpuPlacement = hfPlacement.SelectedIndex == 0;
        int ctx = Math.Min(HfContextValue, hfHeader?.ContextTrained > 0 ? hfHeader.ContextTrained : int.MaxValue);
        if (LlamaModels.Used().Contains(v.FirstFile)
            && MessageBox.Show(this, $"{v.FirstFile} ist schon als Modell eingetragen. Trotzdem ein weiteres Modell damit anlegen (z. B. mit anderem Kontext)?",
                               Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;

        download = new CancellationTokenSource();
        hfLoad.Enabled = false;
        hfCancel.Text = "Download abbrechen";
        hfProgress.Visible = true;
        hfProgress.Value = 0;
        var progress = new Progress<(string Text, double Share)>(x =>
        {
            HfReport(x.Text, ThemeColors.Yellow);
            if (x.Share >= 0) hfProgress.Value = Math.Clamp((int)(x.Share * 1000), 0, 1000);
        });
        hfProgress.Maximum = 1000;
        try
        {
            await LlamaModels.LoadAsync(repo, v.FilePaths, Path.GetFileName, progress, download.Token);
            string file = v.FirstFile;
            string? projName = null;
            if (proj != null)
            {
                projName = LlamaModels.SuggestId(file) + "-" + proj.FirstFile;
                string target = projName;
                hfProgress.Value = 0;
                await LlamaModels.LoadAsync(repo, proj.FilePaths, _ => target, progress, download.Token);
            }
            LlamaSettings e = LlamaModels.Defaults(file, projName, gpuPlacement, ctx);
            GgufInfo? info = Gguf.Read(Path.Combine(LlamaModels.ModelFolder, file));
            if (info != null && gpuPlacement) Fit(e, info, MmprojSize(e));
            string id = LlamaModels.AddEntry(LlamaModels.SuggestId(file), e, file, repo);
            download.Dispose();
            download = null;
            HfReport("Eingetragen – llama-swap startet neu …", ThemeColors.Yellow);
            hfProgress.Visible = false;
            await RestartAsync();
            await LoadListAsync(selectedId: id);
            Status($"„{id}“ ist eingetragen" + (e.Placement != Placement.Gpu || e.CpuMoe > 0 ? " – automatisch so eingestellt, dass es in die Grafikkarte passt." : ".") +
                   " Einstellungen hier anpassen, dann „Laden & VRAM messen“.", ThemeColors.Green);
        }
        catch (OperationCanceledException) { HfReport("Abgebrochen. Halb geladene Dateien (.part) liegen in Data\\Models und können gelöscht werden.", ThemeColors.Red); }
        catch (Exception ex) { HfReport(ex.Message, ThemeColors.Red); }
        finally
        {
            download?.Dispose();
            download = null;
            hfCancel.Text = "Abbrechen";
            if (!IsDisposed) { hfProgress.Visible = false; CheckHfButton(); }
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
        else if (changed && current is ModelItem && e.CloseReason == CloseReason.UserClosing &&
                 MessageBox.Show(this, "Die Änderungen sind noch nicht gespeichert. Trotzdem schließen?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
        { e.Cancel = true; return; }
        clock.Stop();
        hfCts?.Cancel();
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) clock.Dispose();
        base.Dispose(disposing);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.S) && detail.Visible && save.Enabled) { _ = SaveAsync(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // ================================================================== VRAM-Balken

    /// <summary>Gestapelter Balken: Gewichte, Kontext, Puffer, Bild – gegen den gesamten Grafikspeicher.</summary>
    private sealed class VramBar : Control
    {
        private Estimate? s;
        private long total;
        private long? measured;

        public VramBar()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            BackColor = ThemeColors.Background;
        }

        public void Set(Estimate? estimate, long totalBytes, long? measuredBytes)
        {
            s = estimate;
            total = totalBytes;
            measured = measuredBytes;
            Invalidate();
        }

        private int S(int px) => (int)Math.Round(px * DeviceDpi / 96f);

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int h = S(18);
            var track = new Rectangle(0, S(2), Width - 1, h);
            // Rund: Balken als Pille (wie Fortschrittsbalken), Eckig: Rechteck
            using var trackPath = Skin.RoundedRect(track, Skin.ControlRadius(this) > 0 ? h / 2f : 0);
            using (var b = new SolidBrush(ThemeColors.IsDark ? ThemeColors.Surface : ThemeColors.Border)) g.FillPath(b, trackPath);
            using var small = new Font(Font.FontFamily, Font.Size * 0.85f);
            if (s == null)
            {
                TextRenderer.DrawText(g, total > 0 ? $"keine Grafikkarte genutzt  ·  VRAM gesamt {total / 1073741824.0:0.0} GB" : "keine Grafikkarte genutzt",
                                      small, new Rectangle(S(8), track.Y, Width, h), ThemeColors.Dimmed, TextFormatFlags.VerticalCenter);
                return;
            }
            double scale = Math.Max(total, s.Gpu) * 1.02;
            if (scale <= 0) return;
            var parts = new (string Name, long Bytes, Color Color)[]
            {
                ("Gewichte", s.Weights, ThemeColors.Accent), ("Kontext", s.Context, ThemeColors.Blue),
                ("Puffer", s.Buffer, Color.FromArgb(0x8A, 0x84, 0x99)), ("Bild", s.Image, ThemeColors.Green),
            };
            float x = 0;
            g.SetClip(trackPath);
            foreach (var (_, bytes, color) in parts)
            {
                float w = (float)(bytes / scale * track.Width);
                if (w <= 0) continue;
                using var b = new SolidBrush(color);
                g.FillRectangle(b, x, track.Y, w, h);
                x += w;
            }
            if (total > 0)
            {
                float gx = (float)(total / scale * track.Width);
                float rx = (float)((total - Reserve) / scale * track.Width);
                if (s.Gpu > total)
                {
                    using var red = new SolidBrush(Color.FromArgb(120, ThemeColors.Red));
                    g.FillRectangle(red, gx, track.Y, x - gx, h);
                }
                g.ResetClip();
                using var borderColor = new Pen(ThemeColors.Text, S(2));
                g.DrawLine(borderColor, gx, track.Y - S(2), gx, track.Bottom + S(2));
                using var stroke = new Pen(ThemeColors.Dimmed, 1) { DashStyle = DashStyle.Dash };
                g.DrawLine(stroke, rx, track.Y, rx, track.Bottom);
            }
            g.ResetClip();
            if (measured is long m)
            {
                float mx = (float)(m / scale * track.Width);
                using var b = new SolidBrush(ThemeColors.Yellow);
                g.FillPolygon(b, new[] { new PointF(mx - S(5), track.Bottom + S(9)), new PointF(mx + S(5), track.Bottom + S(9)), new PointF(mx, track.Bottom + S(1)) });
            }

            // Legende
            int lx = 0, ly = track.Bottom + S(12);
            foreach (var (n, bytes, color) in parts)
            {
                if (bytes <= 0) continue;
                using (var b = new SolidBrush(color))
                using (var dot = Skin.RoundedRect(new RectangleF(lx, ly + S(5), S(10), S(10)), Skin.ControlRadius(this) > 0 ? S(3) : 0))
                    g.FillPath(b, dot);
                string t = $"{n} {bytes / 1073741824.0:0.0}";
                TextRenderer.DrawText(g, t, small, new Point(lx + S(14), ly + S(2)), ThemeColors.Dimmed);
                lx += S(14) + TextRenderer.MeasureText(t, small).Width + S(10);
            }
            if (measured is long gm)
            {
                using (var b = new SolidBrush(ThemeColors.Yellow)) g.FillPolygon(b, new[] { new PointF(lx, ly + S(15)), new PointF(lx + S(10), ly + S(15)), new PointF(lx + S(5), ly + S(5)) });
                string t = $"gemessen {gm / 1073741824.0:0.0}";
                TextRenderer.DrawText(g, t, small, new Point(lx + S(14), ly + S(2)), ThemeColors.Dimmed);
                lx += S(14) + TextRenderer.MeasureText(t, small).Width + S(10);
            }
            if (total > 0)
            {
                string t = $"│ Grafikkarte {total / 1073741824.0:0.0} GB";
                Size sz = TextRenderer.MeasureText(t, small);
                TextRenderer.DrawText(g, t, small, new Point(Math.Max(lx, Width - sz.Width), ly + S(2)), ThemeColors.Text);
            }
        }
    }
}
