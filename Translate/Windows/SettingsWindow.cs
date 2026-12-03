namespace Local_KI_Translate;

/// <summary>
/// Einstellungen als eigenes Fenster (nicht modal, mit Taskleisten-Eintrag). Oben eine Reiterleiste (wie im Manager-Fenster
/// „Bilder &amp; Rezepte“), darunter je Reiter eine zweispaltige Tabelle: links Beschriftungen, rechts Eingaben – alles
/// senkrecht mittig je Zeile, Hinweise brechen um statt hinauszuragen. Ein „Speichern“ unten gilt für alle Reiter.
/// </summary>
internal sealed class SettingsWindow : Form
{
    private static readonly string[] TabNames = { "Verbindung", "Modell & Sprachen", "Markierter Text", "Allgemein" };

    private readonly Settings settings;
    private readonly LlmClient llm;
    private TableLayoutPanel table = null!;   // Tabelle der Seite, die gerade aufgebaut wird
    private readonly List<TableLayoutPanel> tables = new();
    private readonly List<Panel> pages = new();
    private readonly List<Button> tabs = new();
    private int activeTab;
    private readonly Panel content, bar;
    private readonly List<Label> hints = new();
    private readonly int h;

    private readonly TextBox server, key;
    private readonly NumericUpDown port, ccTime;
    private readonly ComboBox model, format, primary, secondary, clickModifier, clickButton, theme;
    private readonly CheckBox ccEnabled, hotkeyEnabled, clickEnabled, joinLines, translateWhileTyping, autostart, showKey;
    private readonly HotkeyBox hotkey;
    private readonly TextBox exclusions;
    private readonly Label connection, formatHint, status;
    private readonly Button saveButton, closeButton;

    public SettingsWindow(Settings settings, LlmClient llm, Icon icon)
    {
        this.settings = settings;
        this.llm = llm;
        Text = "Local KI Translate – Einstellungen";
        Icon = icon;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = true;
        BackColor = Palette.Background;
        ForeColor = Palette.Text;
        Font = Ui.BaseFont;
        AutoScaleMode = AutoScaleMode.None;
        KeyPreview = true;
        MinimumSize = new Size(S(600), S(420));
        Size = new Size(S(700), S(560));
        HandleCreated += (_, _) => Dwm.TitleBar(Handle);

        // Steuerelemente
        model = Ui.NewCombo();
        h = Ui.RowHeight(this);   // einheitliche Zeilenhöhe für Knöpfe, Auswahlfelder und Beschriftungen
        model.DropDownStyle = ComboBoxStyle.DropDown;
        server = Ui.NewInput("127.0.0.1 oder IP des PCs");
        port = Ui.NewNumber(1, 65535, 9292);
        key = Ui.NewInput("leer = Umgebungsvariable LLAMA_SWAP_KEY");
        key.UseSystemPasswordChar = true;
        showKey = Ui.NewCheckBox("anzeigen");
        var testButton = Ui.NewButton("Verbindung testen");
        connection = Ui.RowLabel("", Palette.Dimmed);
        var reloadButton = Ui.NewButton("Liste neu laden");
        format = Ui.NewCombo("Automatisch (an der Modell-ID erkennen)", "TranslateGemma", "Chat-Modell (allgemein)");
        formatHint = Ui.RowLabel("", Palette.Dimmed);
        primary = Ui.NewCombo(Languages.Targets.Cast<object>().ToArray());
        secondary = Ui.NewCombo(Languages.Targets.Cast<object>().ToArray());

        ccEnabled = Ui.NewCheckBox("Strg + C + C");
        ccTime = Ui.NewNumber(200, 1500, 400);
        ccTime.Increment = 50;
        hotkeyEnabled = Ui.NewCheckBox("Tastenkürzel");
        hotkey = new HotkeyBox();
        clickEnabled = Ui.NewCheckBox("Taste + Mausklick");
        clickModifier = Ui.NewCombo("Alt", "Strg", "Umschalt");
        clickButton = Ui.NewCombo("Rechtsklick", "Mittelklick");
        theme = Ui.NewCombo("Wie System", "Hell", "Dunkel");   // Reihenfolge wie AppTheme
        exclusions = Ui.NewInput("z. B. game.exe, photoshop.exe");
        joinLines = Ui.NewCheckBox("Zeilenumbrüche aus PDFs zu Absätzen zusammenfügen");
        translateWhileTyping = Ui.NewCheckBox("Im Fenster beim Tippen automatisch übersetzen");
        autostart = Ui.NewCheckBox("Mit Windows starten (nur im Tray)");

        foreach (Control c in new Control[] { server, port, key, model, format, primary, secondary, ccTime, hotkey, clickModifier, clickButton, exclusions, theme })
            c.Margin = new Padding(0, S(3), S(8), S(3));
        server.Width = S(220);
        port.Width = S(90);
        key.Width = S(320);
        model.Width = S(330);
        format.Width = S(320);
        primary.Width = secondary.Width = S(200);
        ccTime.Width = S(90);
        hotkey.Width = S(240);
        clickModifier.Width = S(120);
        clickButton.Width = S(150);
        theme.Width = S(200);
        exclusions.Width = S(380);
        foreach (Button b in new[] { testButton, reloadButton })
        {
            b.Size = new Size(Ui.ButtonWidth(b), h);
            b.Margin = new Padding(0, S(3), S(8), S(3));
        }

        // Seiten (eine je Reiter) im Inhaltsbereich; sichtbar ist immer nur eine
        content = new Panel { Dock = DockStyle.Fill };

        NewPage();   // Verbindung
        Hint("Verbindung zum Local KI Manager. Auf dem PC 127.0.0.1, auf dem Notebook die IP des PCs. " +
             "Den Key kopierst du im Manager: Tray → „API-Key in die Zwischenablage“.");
        Field("Server", server, Caption("Port"), port);
        Field("API-Key", key, showKey);
        Field("", testButton, connection);

        NewPage();   // Modell & Sprachen
        Section("Modell");
        Hint("Alle Modelle des Local KI Managers. Empfohlen: TranslateGemma (läuft auf der CPU, die Grafikkarte bleibt frei). " +
             "GPU-Modelle verdrängen Strata/ComfyUI. Läuft das Modell noch nicht, lädt llama-swap es beim ersten Übersetzen.");
        Field("Modell", model, reloadButton);
        Field("Prompt-Format", format);
        Field("", formatHint);

        Section("Sprachen");
        Hint("Ist der Text schon in der Zielsprache, wird in die jeweils andere dieser beiden übersetzt. " +
             "Rōmaji: das Modell übersetzt ins Japanische, die Umschrift macht ein eingebautes Wörterbuch.");
        Field("Hauptsprache", primary);
        Field("Zweitsprache", secondary);

        NewPage();   // Markierter Text
        Hint("Markierten Text in allen Programmen übersetzen: Text in einem beliebigen Programm markieren und einen der " +
             "Auslöser benutzen – die Übersetzung erscheint am Mauszeiger.");
        Field(ccEnabled, Caption("zweites C innerhalb von"), ccTime, Caption("ms"));
        Field(hotkeyEnabled, hotkey, Caption("(hineinklicken, Kürzel drücken)"));
        Field(clickEnabled, clickModifier, Caption("+"), clickButton);
        Field("", joinLines);
        Field("Ausnahmen", exclusions);
        Hint("Programme, in denen kein Auslöser greift (exe-Namen, mit Komma getrennt). " +
             "Aus Programmen, die als Administrator laufen, kann Windows keinen Text holen.");

        NewPage();   // Allgemein
        Field("", translateWhileTyping);
        Field("", autostart);
        Field("Design", theme);

        content.Resize += (_, _) => WrapHints();

        // Reiterleiste oben
        var tabBar = new TableLayoutPanel
        {
            Dock = DockStyle.Top, Height = h + S(12), ColumnCount = TabNames.Length, RowCount = 1,
            Padding = new Padding(S(20), S(12), S(20), S(0)),
        };
        for (int i = 0; i < TabNames.Length; i++)
        {
            tabBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / TabNames.Length));
            var b = Ui.NewButton(TabNames[i]);
            b.Dock = DockStyle.Fill;
            b.Margin = new Padding(i == 0 ? 0 : S(3), 0, i == TabNames.Length - 1 ? 0 : S(3), 0);
            int index = i;
            b.Click += (_, _) => ShowTab(index);
            tabs.Add(b);
            tabBar.Controls.Add(b, i, 0);
        }

        // Knopfleiste unten
        saveButton = Ui.NewButton("Speichern", primary: true);
        closeButton = Ui.NewButton("Schließen");
        status = Ui.RowLabel("", Palette.Dimmed);
        bar = new Panel { Dock = DockStyle.Bottom, Height = h + S(28), BackColor = Palette.Surface };
        bar.Controls.AddRange(new Control[] { status, saveButton, closeButton });
        bar.Resize += (_, _) => ArrangeBar();
        bar.Paint += (_, e) => { using var p = new Pen(Palette.Border); e.Graphics.DrawLine(p, 0, 0, bar.Width, 0); };

        Controls.Add(content);
        Controls.Add(tabBar);
        Controls.Add(bar);
        ShowTab(0);

        // Ereignisse
        showKey.CheckedChanged += (_, _) => key.UseSystemPasswordChar = !showKey.Checked;
        testButton.Click += async (_, _) => await TestConnectionAsync();
        reloadButton.Click += async (_, _) => await TestConnectionAsync();
        model.TextChanged += (_, _) => UpdateFormatHint();
        format.SelectedIndexChanged += (_, _) => UpdateFormatHint();
        foreach (CheckBox c in new[] { ccEnabled, hotkeyEnabled, clickEnabled }) c.CheckedChanged += (_, _) => UpdateEnabled();
        saveButton.Click += (_, _) => Apply();
        closeButton.Click += (_, _) => Close();
        KeyDown += (_, e) =>
        {
            if (hotkey.Focused) return;
            if (e.KeyCode == Keys.Escape) Close();
            else if (e.KeyCode == Keys.Tab && e.Control)   // Strg+Tab / Strg+Umschalt+Tab: nächster / voriger Reiter
            {
                ShowTab((activeTab + (e.Shift ? pages.Count - 1 : 1)) % pages.Count);
                e.Handled = true;
            }
        };
        ModelList.Changed += OnModelListChanged;
        FormClosed += (_, _) => ModelList.Changed -= OnModelListChanged;

        Fill();
        Shown += (_, _) =>
        {
            WrapHints();
            ActiveControl = null;   // kein vorausgewähltes (blau markiertes) Feld
            _ = TestConnectionAsync();
        };
    }

    private int S(int px) => Ui.S(this, px);

    // ================================================================ Aufbau

    /// <summary>Neue Seite (für den nächsten Reiter) mit eigener Tabelle; Section/Hint/Field füllen ab jetzt diese.</summary>
    private void NewPage()
    {
        table = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2,
            Padding = new Padding(S(20), S(8), S(20), S(16)),
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(170)));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var page = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Visible = false };
        page.Controls.Add(table);
        tables.Add(table);
        pages.Add(page);
        content.Controls.Add(page);
    }

    private void ShowTab(int index)
    {
        activeTab = index;
        for (int i = 0; i < pages.Count; i++)
        {
            bool active = i == index;
            pages[i].Visible = active;
            tabs[i].BackColor = active ? Palette.AccentDark : Palette.Surface;
            tabs[i].FlatAppearance.BorderColor = active ? Palette.Accent : Palette.Border;
            tabs[i].FlatAppearance.MouseOverBackColor = active ? Palette.AccentHover : Palette.Border;
        }
        WrapHints();
    }

    private void Section(string text)
    {
        var l = new Label
        {
            Text = text, AutoSize = true, Font = Ui.SectionFont, ForeColor = Palette.Accent,
            Margin = new Padding(0, S(table.RowCount == 0 ? 8 : 22), 0, S(2)),
        };
        table.Controls.Add(l, 0, table.RowCount);
        table.SetColumnSpan(l, 2);
        table.RowCount++;
    }

    private void Hint(string text)
    {
        var l = new Label { Text = text, AutoSize = true, ForeColor = Palette.Dimmed, Margin = new Padding(0, S(2), 0, S(6)) };
        hints.Add(l);
        table.Controls.Add(l, 0, table.RowCount);
        table.SetColumnSpan(l, 2);
        table.RowCount++;
    }

    private void Field(string label, params Control[] rightSide) =>
        Field(Ui.TextLabel(label), rightSide);

    /// <summary>Zeile: links Beschriftung oder Haken, rechts ein oder mehrere Elemente nebeneinander (senkrecht mittig).</summary>
    private void Field(Control leftSide, params Control[] rightSide)
    {
        leftSide.Anchor = AnchorStyles.Left;   // in einer Tabellenzelle: links und senkrecht mittig
        leftSide.Margin = new Padding(0, S(3), S(8), S(3));
        table.Controls.Add(leftSide, 0, table.RowCount);

        // Alle Elemente der Zeile in einer Reihe mit fester Höhe h, jedes senkrecht mittig darin
        var row = new FlowLayoutPanel
        {
            AutoSize = true, WrapContents = false, Padding = Padding.Empty, Margin = new Padding(0, S(3), 0, S(3)), Anchor = AnchorStyles.Left,
        };
        foreach (Control c in rightSide)
        {
            int rightMargin = S(8);
            switch (c)
            {
                case Label l:
                    l.AutoSize = false;
                    l.Height = h;
                    if (!l.AutoEllipsis) l.Width = TextRenderer.MeasureText(l.Text, l.Font).Width + S(4);
                    l.TextAlign = ContentAlignment.MiddleLeft;
                    c.Margin = new Padding(0, 0, rightMargin, 0);
                    break;
                case Button b:
                    b.Size = new Size(Ui.ButtonWidth(b), h);
                    c.Margin = new Padding(0, 0, rightMargin, 0);
                    break;
                case ThemedComboBox combo:
                    combo.SetHeight(h);
                    c.Margin = new Padding(0, Math.Max(0, (h - combo.Height) / 2), rightMargin, 0);
                    break;
                case CheckBox:
                    c.Margin = new Padding(0, Math.Max(0, (h - c.PreferredSize.Height) / 2), rightMargin, 0);
                    break;
                default:   // Textfelder, Zahlenfelder
                    c.Margin = new Padding(0, Math.Max(0, (h - c.Height) / 2), rightMargin, 0);
                    break;
            }
            row.Controls.Add(c);
        }
        table.Controls.Add(row, 1, table.RowCount);
        table.RowCount++;
    }

    private static Label Caption(string text) => Ui.TextLabel(text, Palette.Dimmed);

    private void WrapHints()
    {
        int width = Math.Max(S(200), content.ClientSize.Width - table.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth);
        foreach (Label l in hints) l.MaximumSize = new Size(width, 0);
        int column2 = width - S(170);
        formatHint.Width = Math.Max(S(100), column2 - S(8));
        connection.Width = Math.Max(S(100), column2 - S(180));
    }

    private void ArrangeBar()
    {
        int r = S(16), g = S(8), y = (bar.Height - h) / 2;
        int cw = Ui.ButtonWidth(closeButton), sw = Ui.ButtonWidth(saveButton);
        closeButton.SetBounds(bar.Width - r - cw, y, cw, h);
        saveButton.SetBounds(closeButton.Left - g - sw, y, sw, h);
        status.SetBounds(r, y, Math.Max(0, saveButton.Left - g - r), h);
    }

    // ================================================================ Werte

    private void Fill()
    {
        server.Text = settings.Server;
        port.Value = Math.Clamp(settings.SwapPort, 1, 65535);
        key.Text = settings.EncryptedKey != null ? settings.Key : "";
        OnModelListChanged();
        format.SelectedIndex = (int)settings.Format;
        primary.SelectedItem = Languages.Target(settings.PrimaryLanguage);
        secondary.SelectedItem = Languages.Target(settings.SecondaryLanguage);
        ccEnabled.Checked = settings.CtrlCCEnabled;
        ccTime.Value = Math.Clamp(settings.CtrlCCWindowMs, 200, 1500);
        hotkeyEnabled.Checked = settings.HotkeyEnabled;
        hotkey.Value = settings.HotkeyKeys;
        clickEnabled.Checked = settings.ClickEnabled;
        clickModifier.SelectedIndex = (int)settings.ClickModifier;
        clickButton.SelectedIndex = (int)settings.ClickButton;
        exclusions.Text = settings.Exclusions;
        joinLines.Checked = settings.JoinLines;
        translateWhileTyping.Checked = settings.TranslateWhileTyping;
        theme.SelectedIndex = (int)settings.Theme;
        autostart.Checked = Autostart.IsEnabled;
        UpdateEnabled();
        UpdateFormatHint();
    }

    private void UpdateEnabled()
    {
        ccTime.Enabled = ccEnabled.Checked;
        hotkey.Enabled = hotkeyEnabled.Checked;
        clickModifier.Enabled = clickButton.Enabled = clickEnabled.Checked;
    }

    private void OnModelListChanged()
    {
        if (IsDisposed) return;
        if (InvokeRequired) { BeginInvoke(OnModelListChanged); return; }
        string current = model.SelectedItem is ModelInfo m ? m.Id : (model.Text.Length > 0 ? ModelId(model.Text) : settings.Model);
        model.BeginUpdate();
        model.Items.Clear();
        model.Items.AddRange(ModelList.Items.Cast<object>().ToArray());
        model.EndUpdate();
        if (ModelList.Items.FirstOrDefault(x => x.Id == current) is ModelInfo match) model.SelectedItem = match;
        else model.Text = current;
        model.SelectionLength = 0;
        if (ModelList.Error != null) SetConnection("Keine Verbindung: " + ModelList.Error, Palette.Red);
        else if (ModelList.Items.Count > 0) SetConnection($"Verbunden – {ModelList.Items.Count} Modelle.", Palette.Green);
    }

    private void SetConnection(string text, Color color)
    {
        connection.Text = text;
        connection.ForeColor = color;
    }

    private string ModelId(string text) =>
        ModelList.Items.FirstOrDefault(x => x.ToString() == text)?.Id ?? text.Trim();

    private string SelectedModel() => model.SelectedItem is ModelInfo m ? m.Id : ModelId(model.Text);

    private void UpdateFormatHint()
    {
        PromptFormat f = Translator.FormatFor(SelectedModel(), (PromptFormat)Math.Max(0, format.SelectedIndex));
        formatHint.Text = f == PromptFormat.TranslateGemma
            ? "→ TranslateGemma-Vorlage (Quell- und Zielsprache stehen im Prompt)"
            : "→ Chat-Modell: Anweisung „übersetze nur“, Denkmodus aus";
    }

    private void ApplyConnection()
    {
        settings.Server = server.Text.Trim().Length > 0 ? server.Text.Trim() : "127.0.0.1";
        settings.SwapPort = (int)port.Value;
        settings.Key = key.Text;
        llm.Configure(settings.SwapBase, settings.Key);
    }

    private async Task TestConnectionAsync()
    {
        ApplyConnection();
        SetConnection("Prüfe …", Palette.Dimmed);
        await ModelList.LoadAsync(llm, settings);
    }

    private void Apply()
    {
        ApplyConnection();
        string id = SelectedModel();
        if (id.Length > 0) settings.Model = id;
        settings.Format = (PromptFormat)Math.Max(0, format.SelectedIndex);
        if (primary.SelectedItem is Language p) settings.PrimaryLanguage = p.Code;
        if (secondary.SelectedItem is Language s) settings.SecondaryLanguage = s.Code;
        settings.CtrlCCEnabled = ccEnabled.Checked;
        settings.CtrlCCWindowMs = (int)ccTime.Value;
        settings.HotkeyEnabled = hotkeyEnabled.Checked && hotkey.Value != Keys.None;
        if (hotkey.Value != Keys.None) settings.HotkeyKeys = hotkey.Value;
        settings.ClickEnabled = clickEnabled.Checked;
        settings.ClickModifier = (ModifierKey)Math.Max(0, clickModifier.SelectedIndex);
        settings.ClickButton = (ClickButton)Math.Max(0, clickButton.SelectedIndex);
        settings.Exclusions = exclusions.Text.Trim();
        settings.JoinLines = joinLines.Checked;
        settings.TranslateWhileTyping = translateWhileTyping.Checked;
        settings.Theme = (AppTheme)Math.Max(0, theme.SelectedIndex);
        settings.Save();

        var problems = new List<string>();
        try { if (autostart.Checked != Autostart.IsEnabled) Autostart.Set(autostart.Checked); }
        catch (Exception ex) { problems.Add("Autostart: " + ex.Message); }
        if (settings.PrimaryLanguage == settings.SecondaryLanguage) problems.Add("Haupt- und Zweitsprache sind gleich.");
        settings.NotifyChanged();   // Tray richtet die Auslöser neu ein, wechselt ggf. das Design und meldet ein belegtes Kürzel
        if (settings.HotkeyEnabled && !Triggers.HotkeyOk) problems.Add($"Kürzel {HotkeyBox.Describe(settings.HotkeyKeys)} ist schon belegt.");
        status.Text = problems.Count == 0 ? "Gespeichert." : "Gespeichert. " + string.Join(" ", problems);
        status.ForeColor = problems.Count == 0 ? Palette.Green : Palette.Yellow;
    }
}

/// <summary>Feld zum Aufnehmen eines Tastenkürzels: hineinklicken, Kürzel drücken. Entf/Rücktaste löscht.</summary>
internal sealed class HotkeyBox : TextBox
{
    private Keys current;

    public HotkeyBox()
    {
        ReadOnly = true;
        Font = Ui.BaseFont;
        BackColor = Palette.Surface;
        ForeColor = Palette.Text;
        BorderStyle = BorderStyle.FixedSingle;
        Cursor = Cursors.Hand;
        ShortcutsEnabled = false;
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Keys Value
    {
        get => current;
        set { current = value; Text = value == Keys.None ? "" : Describe(value); }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        Keys key = keyData & Keys.KeyCode;
        Keys mods = keyData & Keys.Modifiers;
        if (key is Keys.Tab && mods == Keys.None) return base.ProcessCmdKey(ref msg, keyData);
        if (key is Keys.Back or Keys.Delete && mods == Keys.None) { Value = Keys.None; return true; }
        if (key is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin)
        {
            Text = Describe(mods) + " + …";
            return true;
        }
        if (mods == Keys.None || mods == Keys.Shift) { Text = "Bitte mit Strg und/oder Alt"; return true; }
        Value = keyData;
        return true;
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        Value = current;   // halbe Eingabe („Strg + …“) verwerfen
    }

    public static string Describe(Keys k)
    {
        var parts = new List<string>();
        if (k.HasFlag(Keys.Control)) parts.Add("Strg");
        if (k.HasFlag(Keys.Alt)) parts.Add("Alt");
        if (k.HasFlag(Keys.Shift)) parts.Add("Umschalt");
        Keys key = k & Keys.KeyCode;
        if (key != Keys.None && key is not (Keys.ControlKey or Keys.ShiftKey or Keys.Menu)) parts.Add(Native.KeyName(key));
        return string.Join(" + ", parts);
    }
}
