namespace Local_KI_Translate;

/// <summary>
/// Hauptfenster: links Eingabe, rechts Übersetzung (live gestreamt). Alle Elemente werden in <see cref="Arrange"/>
/// pixelgenau gesetzt: gleiche Höhe je Zeile, Tausch-Knopf mittig, Beschriftungen senkrecht zentriert, nichts ragt hinaus.
/// Schließen versteckt das Fenster nur – das Programm bleibt im Tray.
/// Bilder (Strg+V oder hineinziehen): Bildmodus – links das Original, rechts das Bild mit der Übersetzung an Stelle des
/// Textes; „Text anzeigen“ wechselt zu erkanntem Text und Übersetzung als Text. „Leeren“ oder neuer Text beendet den Bildmodus.
/// </summary>
internal sealed class MainWindow : Form
{
    private readonly Settings settings;
    private readonly Translator translator;
    private readonly TextRecognizer recognizer;
    private readonly BlockTranslator blockTranslator;

    private readonly Label title;
    private readonly Button settingsButton, swapButton, translateButton, cancelButton, clearButton, copyButton, viewButton, saveButton;
    private readonly ComboBox source, target;
    private readonly Label detectedLabel, modelLabel, status, kanjiTitle;
    private readonly TextFrame left, right, kanjiFrame;
    private readonly ImageView originalView, translatedView;
    private readonly HintBar hintBar;
    private readonly System.Windows.Forms.Timer typingTimer = new() { Interval = 900 };

    private CancellationTokenSource? run;
    private Language? detected;
    private bool filling, skipAuto, kanjiVisible;

    // Bildmodus
    private Bitmap? originalImage;
    private List<TextRegion>? blocks;
    private bool imageMode, imageText;   // imageText: im Bildmodus die Textansicht zeigen

    private TextBox Input => left.Box;
    private TextBox Output => right.Box;

    public MainWindow(Settings settings, LlmClient llm, TextRecognizer recognizer, Icon icon, Action openSettings)
    {
        this.settings = settings;
        this.recognizer = recognizer;
        translator = new Translator(llm);
        blockTranslator = new BlockTranslator(llm);

        Text = "Local KI Translate";
        Icon = icon;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Palette.Background;
        ForeColor = Palette.Text;
        Font = Ui.BaseFont;
        AutoScaleMode = AutoScaleMode.None;
        KeyPreview = true;
        DoubleBuffered = true;
        MinimumSize = new Size(S(780), S(460));
        Size = new Size(Math.Max(S(780), S(settings.WindowWidth)), Math.Max(S(460), S(settings.WindowHeight)));
        HandleCreated += (_, _) => Dwm.TitleBar(Handle);

        title = new Label { Text = "Local KI Translate", Font = Ui.TitleFont, AutoSize = true, ForeColor = Palette.Text, BackColor = Color.Transparent };
        settingsButton = Ui.NewButton("Einstellungen");

        source = Ui.NewCombo();
        source.Items.Add(new Language("", "Automatisch erkennen", ""));
        source.Items.AddRange(Languages.Sources.Cast<object>().ToArray());
        source.SelectedIndex = 0;
        detectedLabel = Ui.RowLabel("", Palette.Dimmed);
        swapButton = Ui.NewButton("⇄");
        swapButton.Font = new Font("Segoe UI Symbol", 12f);
        target = Ui.NewCombo(Languages.Targets.Cast<object>().ToArray());
        target.SelectedItem = Languages.Target(settings.TargetLanguage);
        modelLabel = Ui.RowLabel("", Palette.Dimmed, ContentAlignment.MiddleRight);

        left = new TextFrame(false);
        Input.PlaceholderText = "Text eingeben oder einfügen …  (Strg+Enter übersetzt sofort)\r\n\r\n" +
                                "Oder ein Bild mit Text: mit Strg+V einfügen oder hineinziehen.";
        right = new TextFrame(true);
        kanjiTitle = Ui.RowLabel("Japanisch (Kanji)", Palette.Dimmed);
        kanjiFrame = new TextFrame(true);

        translateButton = Ui.NewButton("Übersetzen", primary: true);
        cancelButton = Ui.NewButton("Abbrechen");
        cancelButton.Enabled = false;
        clearButton = Ui.NewButton("Leeren");
        copyButton = Ui.NewButton("Kopieren");
        viewButton = Ui.NewButton("Text anzeigen");
        saveButton = Ui.NewButton("Bild speichern");
        status = Ui.RowLabel("", Palette.Dimmed);
        originalView = new ImageView();
        translatedView = new ImageView();
        hintBar = new HintBar();

        Controls.AddRange(new Control[]
        {
            title, settingsButton, source, detectedLabel, swapButton, target, modelLabel, left, right, kanjiTitle, kanjiFrame,
            originalView, translatedView, translateButton, cancelButton, clearButton, viewButton, copyButton, saveButton, status, hintBar,
        });
        ShowKanji(false);
        UpdateMode();

        // ---------- Ereignisse
        settingsButton.Click += (_, _) => openSettings();
        Input.TextChanged += (_, _) => OnInputChanged();
        source.SelectedIndexChanged += (_, _) => { if (!filling) Restart(); };
        target.SelectedIndexChanged += (_, _) =>
        {
            if (filling || target.SelectedItem is not Language t) return;
            filling = true;
            settings.SetTarget(t.Code);
            filling = false;
            Restart();
        };
        settings.TargetChanged += () =>
        {
            if (filling) return;
            filling = true;
            target.SelectedItem = Languages.Target(settings.TargetLanguage);
            filling = false;
        };
        settings.Changed += () => BeginInvoke(ShowModel);
        ModelList.Changed += () => { if (IsHandleCreated) BeginInvoke(ShowModel); };
        swapButton.Click += (_, _) => Swap();
        translateButton.Click += (_, _) => Start();
        cancelButton.Click += (_, _) => { run?.Cancel(); RunFinished(); SetStatus("Abgebrochen.", Palette.Dimmed); };
        clearButton.Click += (_, _) => { run?.Cancel(); ExitImageMode(); Input.Clear(); Input.Focus(); };
        copyButton.Click += (_, _) =>
        {
            try
            {
                if (imageMode && !imageText && translatedView.Image != null)
                {
                    Clipboard.SetImage(translatedView.Image);
                    SetStatus("Bild kopiert.", Palette.Green);
                }
                else if (Output.TextLength > 0)
                {
                    Clipboard.SetText(Output.Text);
                    SetStatus("Übersetzung kopiert.", Palette.Green);
                }
            }
            catch { SetStatus("Kopieren hat nicht geklappt.", Palette.Red); }
        };
        viewButton.Click += (_, _) => { imageText = !imageText; UpdateMode(); };
        hintBar.VisibleChanged += (_, _) => Arrange();
        hintBar.Action.Click += (_, _) =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:regionlanguage") { UseShellExecute = true }); }
            catch { SetStatus("Windows-Einstellungen ließen sich nicht öffnen.", Palette.Red); }
        };
        saveButton.Click += (_, _) => SaveImage();
        typingTimer.Tick += (_, _) => Start();
        KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Start(); }
            else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; Close(); }
            else if ((e.Control && !e.Alt && e.KeyCode == Keys.V) || (e.Shift && e.KeyCode == Keys.Insert))
            {
                // Bild in der Zwischenablage (und kein Text): Text darin erkennen statt einzufügen
                if (ClipboardImage() is byte[] png) { e.SuppressKeyPress = true; TranslateImage(png); }
                else if (imageMode)
                {
                    // Text einfügen beendet den Bildmodus
                    e.SuppressKeyPress = true;
                    string text = "";
                    try { if (Clipboard.ContainsText()) text = Clipboard.GetText(); } catch { }
                    if (text.Length > 0) TranslateText(text);
                }
            }
        };
        foreach (Control c in new Control[] { this, left, Input, right, Output, originalView, translatedView })
        {
            c.AllowDrop = true;
            c.DragEnter += (_, e) => e.Effect = Images.HasImage(e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
            c.DragDrop += (_, e) =>
            {
                if (Images.FromData(e.Data) is byte[] png) BeginInvoke(() => TranslateImage(png));   // Quelle (z. B. Explorer) nicht warten lassen
                else SetStatus("Bild lässt sich nicht lesen (unterstützt: PNG, JPG, BMP, GIF, TIFF).", Palette.Yellow);
            };
        }
        ResizeEnd += (_, _) =>
        {
            if (WindowState != FormWindowState.Normal) return;
            settings.WindowWidth = (int)Math.Round(Width * 96f / DeviceDpi);
            settings.WindowHeight = (int)Math.Round(Height * 96f / DeviceDpi);
            settings.Save();
        };

        ShowModel();
    }

    // ================================================================ Anordnung

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        Arrange();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        Arrange();
    }

    private void Arrange()
    {
        if (source == null) return;   // OnLayout kommt schon im Basiskonstruktor
        int r = S(16), g = S(8), h = Ui.RowHeight(this), w = ClientSize.Width, height = ClientSize.Height;
        int gap = S(52), middle = w / 2;
        int leftEnd = middle - gap / 2, rightStart = middle + gap / 2;

        // Kopf: Titel links, „Einstellungen“ rechts – beide senkrecht mittig in derselben Zeile
        int headerH = Math.Max(title.PreferredHeight, h);
        title.Location = new Point(r - S(2), S(12) + (headerH - title.PreferredHeight) / 2);
        settingsButton.SetBounds(w - r - Ui.ButtonWidth(settingsButton), S(12) + (headerH - h) / 2, Ui.ButtonWidth(settingsButton), h);

        // Sprachzeile: Auswahlfelder bündig mit den Textfeldern darunter, Tausch-Knopf genau in der Mitte
        int y1 = S(12) + headerH + S(12);
        int cw = Math.Min(S(220), (leftEnd - r) / 2);
        source.SetBounds(r, y1, cw, h);
        detectedLabel.SetBounds(source.Right + g, y1, Math.Max(0, leftEnd - source.Right - g), h);
        int sw = S(36);
        swapButton.SetBounds(middle - sw / 2, y1, sw, h);
        target.SetBounds(rightStart, y1, cw, h);
        modelLabel.SetBounds(target.Right + g, y1, Math.Max(0, w - r - target.Right - g), h);

        // Knopfzeile unten
        int yBottom = height - r - h;
        int x = r;
        foreach (Button b in imageMode ? new[] { translateButton, cancelButton, clearButton, viewButton } : new[] { translateButton, cancelButton, clearButton })
        {
            b.SetBounds(x, yBottom, Ui.ButtonWidth(b), h);
            x = b.Right + g;
        }
        int xr = w - r;
        foreach (Button b in imageMode ? new[] { copyButton, saveButton } : new[] { copyButton })
        {
            int bw = Ui.ButtonWidth(b);
            b.SetBounds(xr - bw, yBottom, bw, h);
            xr = b.Left - g;
        }
        status.SetBounds(rightStart, yBottom, Math.Max(0, xr - rightStart), h);

        // Hinweisleiste (fehlende Erkennungssprache) über Textfeldern bzw. Bildern
        int y2 = y1 + h + S(10);
        if (hintBar.Visible)
        {
            int hh = hintBar.HeightFor(w - 2 * r);
            hintBar.SetBounds(r, y2, w - 2 * r, hh);
            y2 += hh + S(8);
        }

        // Textfelder
        int fh = Math.Max(S(60), yBottom - S(10) - y2);
        left.SetBounds(r, y2, leftEnd - r, fh);
        originalView.SetBounds(r, y2, leftEnd - r, fh);
        translatedView.SetBounds(rightStart, y2, w - r - rightStart, fh);
        if (kanjiVisible)
        {
            int kh = Math.Min(S(110), fh / 3), th = S(24);
            right.SetBounds(rightStart, y2, w - r - rightStart, fh - kh - th - S(4));
            kanjiTitle.SetBounds(rightStart, right.Bottom + S(4), right.Width, th);
            kanjiFrame.SetBounds(rightStart, kanjiTitle.Bottom, right.Width, kh);
        }
        else
        {
            right.SetBounds(rightStart, y2, w - r - rightStart, fh);
        }
    }

    private void ShowKanji(bool on)
    {
        kanjiVisible = on;
        kanjiTitle.Visible = kanjiFrame.Visible = on;
        Arrange();
    }

    private int S(int px) => Ui.S(this, px);

    // ================================================================ öffentlich (Tray, Popup)

    public void ShowAndFocus()
    {
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Show();
        Activate();
        Input.Focus();
    }

    /// <summary>Text übernehmen und sofort übersetzen (Tray: „Zwischenablage übersetzen“).</summary>
    public void TranslateText(string text)
    {
        ExitImageMode();
        skipAuto = true;
        Input.Text = NormalizeLineBreaks(text);
        Start();
    }

    /// <summary>Bildmodus: Text im Bild (PNG) samt Lage erkennen und die Übersetzung ins Bild schreiben.</summary>
    public async void TranslateImage(byte[] png)
    {
        Bitmap image;
        try
        {
            using var ms = new MemoryStream(png);
            using var loaded = Image.FromStream(ms);
            image = new Bitmap(loaded);
        }
        catch { SetStatus("Bild lässt sich nicht lesen.", Palette.Yellow); return; }

        run?.Cancel();
        typingTimer.Stop();
        if (Input.TextLength > 0) { skipAuto = true; Input.Clear(); }
        Output.Clear();
        kanjiFrame.Box.Clear();
        originalImage?.Dispose();
        originalImage = image;
        blocks = null;
        hintBar.Visible = false;
        originalView.Image = new Bitmap(image);
        translatedView.Image = new Bitmap(image);
        imageMode = true;
        imageText = false;
        UpdateMode();

        var cts = new CancellationTokenSource();
        run = cts;
        bool active() => ReferenceEquals(run, cts) && !cts.IsCancellationRequested;
        translateButton.Enabled = false;
        cancelButton.Enabled = true;
        SetStatus("Erkenne Text …", Palette.Dimmed);
        try
        {
            List<TextRegion> found = await recognizer.RecognizeBlocksAsync(png, settings.ImageOcr, settings,
                m => { if (active()) SetStatus(m, Palette.Dimmed); }, cts.Token);
            if (!active()) return;
            if (recognizer.Hint is OcrHint hint) hintBar.ShowHint(hint.Message, "Spracheinstellungen öffnen");
            if (found.Count == 0)
            {
                RunFinished();
                Output.Text = recognizer.NothingFound(settings.ImageOcr);
                SetStatus("Kein Text erkannt.", Palette.Yellow);
                return;
            }
            blocks = found;
            skipAuto = true;
            Input.Text = NormalizeLineBreaks(TextRegions.Join(found));   // erkannter Text für die Textansicht (und die Spracherkennung)
            StartImage();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!ReferenceEquals(run, cts)) return;
            RunFinished();
            Output.Text = TextRecognizer.Describe(ex);
            SetStatus("Texterkennung fehlgeschlagen.", Palette.Red);
            imageText = true;   // Meldung sichtbar machen
            UpdateMode();
        }
    }

    /// <summary>Erkannte Textblöcke übersetzen; das Bild rechts wird nach jedem Block neu gezeichnet.</summary>
    private async void StartImage()
    {
        if (blocks == null || originalImage == null) return;
        typingTimer.Stop();
        run?.Cancel();
        var cts = new CancellationTokenSource();
        run = cts;
        bool active() => ReferenceEquals(run, cts) && !cts.IsCancellationRequested;
        List<TextRegion> list = blocks;
        Bitmap original = originalImage;

        Language? src = CurrentSource();
        Language chosen = target.SelectedItem as Language ?? Languages.German;
        Language effective = Languages.EffectiveTarget(src, chosen, Languages.Target(settings.PrimaryLanguage), Languages.Target(settings.SecondaryLanguage));
        string prefix = effective != chosen ? $"Schon {src!.Name} → {effective.Display}. " : "";
        Output.Clear();
        translatedView.Image = new Bitmap(original);
        translateButton.Enabled = false;
        cancelButton.Enabled = true;
        SetStatus(prefix + "Übersetze …", Palette.Dimmed);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (TextRegion b in list) b.State = RegionState.Pending;
        ShowFrames(original, list);
        void Show()
        {
            translatedView.Image = ImageRenderer.Render(original, list);
            ShowFrames(original, list);
            Output.Text = NormalizeLineBreaks(TextRegions.JoinTranslations(list));
        }
        try
        {
            await blockTranslator.TranslateAsync(list, src, effective, settings,
                _ => { if (active()) Show(); },
                m => { if (active()) SetStatus(prefix + m, Palette.Dimmed); },
                cts.Token);
            if (!active()) return;
            Show();
            string done = prefix + $"Fertig in {clock.Elapsed.TotalSeconds:0.0} s · {TextRegions.Summary(list)}";
            SetStatus(done, hintBar.Visible || list.Any(b => b.State == RegionState.Failed) ? Palette.Yellow : Palette.Dimmed);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (ReferenceEquals(run, cts)) SetStatus("Fehler: " + Errors.Describe(ex), Palette.Red);
        }
        finally
        {
            if (ReferenceEquals(run, cts)) RunFinished();
        }
    }

    /// <summary>Links das Original – mit Rahmen um die gefundenen Textstellen, wenn eingeschaltet (Einstellungen → Texterkennung).</summary>
    private void ShowFrames(Bitmap original, IReadOnlyList<TextRegion> list)
    {
        if (!ReferenceEquals(original, originalImage)) return;
        originalView.Image = settings.ShowRegionFrames ? ImageRenderer.Frames(original, list) : new Bitmap(original);
    }

    /// <summary>Zurück zur normalen Textansicht (Bild verwerfen).</summary>
    private void ExitImageMode()
    {
        if (!imageMode) return;
        imageMode = imageText = false;
        blocks = null;
        originalView.Image = null;
        translatedView.Image = null;
        originalImage?.Dispose();
        originalImage = null;
        hintBar.Visible = false;
        UpdateMode();
    }

    /// <summary>Sichtbarkeit nach Modus: Textfelder oder Bilder, Knöpfe des Bildmodus.</summary>
    private void UpdateMode()
    {
        bool images = imageMode && !imageText;
        left.Visible = right.Visible = !images;
        originalView.Visible = translatedView.Visible = images;
        viewButton.Visible = saveButton.Visible = imageMode;
        viewButton.Text = imageText ? "Bild anzeigen" : "Text anzeigen";
        swapButton.Enabled = !imageMode;
        Input.ReadOnly = imageMode;
        Input.BackColor = Palette.Surface;   // ReadOnly würde sonst den grauen Systemhintergrund nehmen
        if (imageMode) ShowKanji(false);
        Arrange();
    }

    private void SaveImage()
    {
        if (translatedView.Image is not Image image) return;
        using var dialog = new SaveFileDialog
        {
            Filter = "PNG-Bild (*.png)|*.png", FileName = "Übersetzung.png", Title = "Übersetztes Bild speichern",
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            image.Save(dialog.FileName, System.Drawing.Imaging.ImageFormat.Png);
            SetStatus("Bild gespeichert.", Palette.Green);
        }
        catch (Exception ex) { SetStatus("Speichern hat nicht geklappt: " + ex.Message, Palette.Red); }
    }

    /// <summary>Bild aus der Zwischenablage, wenn sie keinen Text enthält (Text hat Vorrang, z. B. bei Excel-Zellen).</summary>
    public static byte[]? ClipboardImage()
    {
        try
        {
            if (Clipboard.ContainsText()) return null;
            if (Images.FromData(Clipboard.GetDataObject()) is byte[] png) return png;
            if (!Clipboard.ContainsImage()) return null;
            using Image? image = Clipboard.GetImage();   // letzter Versuch (andere Bildformate der Zwischenablage)
            return image == null ? null : Images.ToPng(image);
        }
        catch { return null; }
    }

    /// <summary>Fertige Übersetzung aus dem Popup übernehmen, ohne neu zu übersetzen.</summary>
    public void ApplyResult(string original, string translation, string kanji)
    {
        run?.Cancel();
        ExitImageMode();
        RunFinished();
        skipAuto = true;
        Input.Text = NormalizeLineBreaks(original);
        Output.Text = NormalizeLineBreaks(translation);
        kanjiFrame.Box.Text = NormalizeLineBreaks(kanji);
        ShowKanji(kanji.Length > 0);
        SetStatus("Aus dem Popup übernommen.", Palette.Dimmed);
    }

    // ================================================================ Übersetzen

    private void OnInputChanged()
    {
        detected = Languages.Detect(Input.Text);
        detectedLabel.Text = source.SelectedIndex == 0 && Input.TextLength > 0
            ? (detected != null ? "erkannt: " + detected.Name : "Sprache unklar – das Modell bestimmt sie")
            : "";
        typingTimer.Stop();
        if (skipAuto) { skipAuto = false; return; }
        if (Input.TextLength == 0)
        {
            run?.Cancel();
            RunFinished();
            Output.Clear();
            kanjiFrame.Box.Clear();
            SetStatus("", Palette.Dimmed);
            return;
        }
        if (settings.TranslateWhileTyping) typingTimer.Start();
    }

    /// <summary>Nach Wechsel von Quelle/Ziel: neu übersetzen, wenn schon Text da ist.</summary>
    private void Restart()
    {
        OnInputChanged();
        if (Input.TextLength > 0) Start();
    }

    private Language? CurrentSource() => source.SelectedIndex > 0 ? source.SelectedItem as Language : detected;

    private async void Start()
    {
        if (imageMode) { StartImage(); return; }
        typingTimer.Stop();
        skipAuto = false;
        run?.Cancel();
        string text = Input.Text;
        Output.Clear();
        kanjiFrame.Box.Clear();
        if (string.IsNullOrWhiteSpace(text)) { ShowKanji(false); RunFinished(); return; }

        var cts = new CancellationTokenSource();
        run = cts;
        Language? src = CurrentSource();
        Language chosen = target.SelectedItem as Language ?? Languages.German;
        Language effective = Languages.EffectiveTarget(src, chosen, Languages.Target(settings.PrimaryLanguage), Languages.Target(settings.SecondaryLanguage));
        string prefix = effective != chosen ? $"Schon {src!.Name} → {effective.Display}. " : "";
        ShowKanji(effective.Code == Languages.RomajiCode && src?.Code != "ja");
        bool active() => ReferenceEquals(run, cts) && !cts.IsCancellationRequested;

        translateButton.Enabled = false;
        cancelButton.Enabled = true;
        SetStatus(prefix + "Übersetze …", Palette.Dimmed);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            double? tokS = await translator.TranslateAsync(new TranslationJob(text, src, effective, settings.Model, settings.Format),
                s => { if (active()) TextFields.Append(Output, s); },
                s => { if (active()) TextFields.Append(kanjiFrame.Box, s); },
                m => { if (active()) SetStatus(prefix + m, Palette.Dimmed); },
                cts.Token);
            if (active())
                SetStatus(prefix + $"Fertig in {clock.Elapsed.TotalSeconds:0.0} s" + (tokS is double t ? $" · {t:0} Token/s" : ""), Palette.Dimmed);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (ReferenceEquals(run, cts)) SetStatus("Fehler: " + Errors.Describe(ex), Palette.Red);
        }
        finally
        {
            if (ReferenceEquals(run, cts)) RunFinished();
        }
    }

    private void RunFinished()
    {
        translateButton.Enabled = true;
        cancelButton.Enabled = false;
    }

    /// <summary>Quelle ↔ Ziel tauschen, die Übersetzung wird zum neuen Eingabetext.</summary>
    private void Swap()
    {
        Language? src = CurrentSource();
        Language chosen = target.SelectedItem as Language ?? Languages.German;
        Language? newTarget = src == null ? null : Languages.Targets.FirstOrDefault(s => s.Code == src.Code);
        if (newTarget == null)
        {
            SetStatus(src == null ? "Quellsprache unklar – bitte links wählen." : $"{src.Name} ist keine Zielsprache.", Palette.Yellow);
            return;
        }
        string newText = Output.Text;
        filling = true;
        source.SelectedItem = chosen.Code == Languages.RomajiCode ? source.Items[0] : Languages.Source(chosen.Code) ?? source.Items[0];
        target.SelectedItem = newTarget;
        settings.SetTarget(newTarget.Code);
        filling = false;
        if (newText.Length > 0) { skipAuto = true; Input.Text = newText; }
        Restart();
    }

    private void ShowModel() => modelLabel.Text = "Modell: " + ModelList.DisplayName(settings.Model);

    private void SetStatus(string text, Color color)
    {
        status.Text = text;
        status.ForeColor = color;
    }

    private static string NormalizeLineBreaks(string s) => s.Replace("\r\n", "\n").Replace("\n", "\r\n");
}
