using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Local_KI_Translate;

/// <summary>
/// Hauptfenster unter Linux: links Eingabe, rechts Übersetzung (live gestreamt), bei Rōmaji darunter die Kanji-Zwischenstufe.
/// Ob Schließen das Fenster nur versteckt (Tray) oder das Programm beendet, entscheidet <see cref="App"/>.
/// Bilder (Strg+V oder hineinziehen): Bildmodus – links das Original, rechts das Bild mit der Übersetzung an Stelle des
/// Textes; „Text anzeigen“ zeigt erkannten Text und Übersetzung als Text.
/// </summary>
public partial class MainWindow : Window
{
    private readonly Settings settings = null!;
    private readonly Translator translator = null!;
    private readonly BlockTranslator blockTranslator = null!;
    /// <summary>Befehl der Hinweisleiste zum Kopieren (z. B. apt install …).</summary>
    private string? hintCommand;
    private readonly TextRecognizer recognizer = null!;
    private readonly Language autoDetect = new("", "Automatisch erkennen", "");
    private readonly DispatcherTimer typingTimer = new() { Interval = TimeSpan.FromMilliseconds(900) };

    private CancellationTokenSource? run;
    private Language? detected;
    private bool filling;
    private int ownChanges;   // vom Programm gesetzte Eingabetexte, deren (nachgereichtes) TextChanged nicht übersetzen soll
    private Bitmap? originalImage;
    private List<TextRegion>? blocks;
    private bool imageMode, imageText;   // imageText: im Bildmodus die Textansicht zeigen

    /// <summary>Nur für den Avalonia-Designer.</summary>
    public MainWindow() => InitializeComponent();

    internal MainWindow(Settings settings, LlmClient llm, TextRecognizer recognizer, Action openSettings)
    {
        InitializeComponent();
        this.settings = settings;
        this.recognizer = recognizer;
        translator = new Translator(llm);
        blockTranslator = new BlockTranslator(llm);
        Width = Math.Max(MinWidth, settings.WindowWidth);
        Height = Math.Max(MinHeight, settings.WindowHeight);

        sourceBox.ItemsSource = new[] { autoDetect }.Concat(Languages.Sources).ToArray();
        sourceBox.SelectedIndex = 0;
        targetBox.ItemsSource = Languages.Targets;
        targetBox.SelectedItem = Languages.Target(settings.TargetLanguage);
        ShowKanji(false);

        // ---------- Ereignisse
        settingsButton.Click += (_, _) => openSettings();
        // Avalonia meldet TextChanged erst nachträglich über den Dispatcher; vom Programm gesetzter Text zählt nicht als Tippen
        inputBox.TextChanged += (_, _) =>
        {
            if (ownChanges > 0) { ownChanges--; ShowDetected(); }
            else OnInputChanged();
        };
        sourceBox.SelectionChanged += (_, _) => { if (!filling) Restart(); };
        targetBox.SelectionChanged += (_, _) =>
        {
            if (filling || targetBox.SelectedItem is not Language t) return;
            filling = true;
            settings.SetTarget(t.Code);
            filling = false;
            Restart();
        };
        settings.TargetChanged += () =>
        {
            if (filling) return;
            filling = true;
            targetBox.SelectedItem = Languages.Target(settings.TargetLanguage);
            filling = false;
        };
        settings.Changed += () => Dispatcher.UIThread.Post(ShowModel);
        ModelList.Changed += () => Dispatcher.UIThread.Post(ShowModel);
        swapButton.Click += (_, _) => Swap();
        hintClose.Click += (_, _) => hintBar.IsVisible = false;
        hintAction.Click += async (_, _) =>
        {
            if (hintCommand == null || Clipboard == null) return;
            try { await Clipboard.SetTextAsync(hintCommand); SetStatus("Befehl kopiert – im Terminal einfügen.", "green"); }
            catch { SetStatus("Kopieren hat nicht geklappt.", "red"); }
        };
        translateButton.Click += (_, _) => Start();
        cancelButton.Click += (_, _) => { run?.Cancel(); RunFinished(); SetStatus("Abgebrochen.", "dimmed"); };
        clearButton.Click += (_, _) => { run?.Cancel(); ExitImageMode(); inputBox.Text = ""; inputBox.Focus(); };
        copyButton.Click += async (_, _) => await CopyAsync();
        viewButton.Click += (_, _) => { imageText = !imageText; UpdateMode(); };
        saveButton.Click += async (_, _) => await SaveImageAsync();
        originalFrame.DoubleTapped += (_, _) => OpenExternally(originalImage);
        translatedFrame.DoubleTapped += (_, _) => OpenExternally(translatedView.Source as Bitmap);
        typingTimer.Tick += (_, _) => Start();
        // Strg+Enter und Esc vor dem Textfeld abfangen (das Textfeld nimmt Enter sonst als Zeilenumbruch)
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        // Bilder hineinziehen (auch über den Textfeldern)
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DropEvent, OnDrop, RoutingStrategies.Bubble, handledEventsToo: true);

        ShowModel();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control)) { e.Handled = true; Start(); }
        else if (e.Key == Key.Escape) { e.Handled = true; Close(); }
        else if ((e.Key == Key.V && e.KeyModifiers == KeyModifiers.Control) || (e.Key == Key.Insert && e.KeyModifiers == KeyModifiers.Shift))
            _ = PasteImageAsync();   // Text fügt das Textfeld selbst ein; ein Bild wird hier erkannt
    }

    /// <summary>
    /// Strg+V: enthält die Zwischenablage keinen Text, aber ein Bild (oder eine Bilddatei), dessen Text erkennen.
    /// Im Bildmodus (Eingabe gesperrt) beendet eingefügter Text den Bildmodus.
    /// </summary>
    private async Task PasteImageAsync()
    {
        if (await ClipboardImageAsync() is byte[] png) { TranslateImage(png); return; }
        if (!imageMode || Clipboard == null) return;
        string text = "";
        try { text = await Clipboard.TryGetTextAsync() ?? ""; } catch { }
        if (text.Trim().Length > 0) TranslateText(text);
    }

    /// <summary>Bild aus der Zwischenablage, wenn sie keinen Text enthält; null = keins.</summary>
    internal async Task<byte[]?> ClipboardImageAsync()
    {
        if (Clipboard == null) return null;
        try
        {
            if ((await Clipboard.TryGetTextAsync())?.Trim().Length > 0) return null;
            using (Bitmap? bitmap = await Clipboard.TryGetBitmapAsync())
                if (bitmap != null) return LinuxImages.ToPng(bitmap);
            foreach (IStorageItem item in await Clipboard.TryGetFilesAsync() ?? [])
                if (LinuxImages.FromFile(item.TryGetLocalPath()) is byte[] png) return png;
        }
        catch { }
        return null;
    }

    private static bool HasImage(IDataTransfer data) =>
        data.Contains(DataFormat.Bitmap) || data.Contains(DataFormat.File);

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = HasImage(e.DataTransfer) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        byte[]? png = null;
        try
        {
            using (Bitmap? bitmap = e.DataTransfer.TryGetBitmap())
                if (bitmap != null) png = LinuxImages.ToPng(bitmap);
            if (png == null)
                foreach (IStorageItem item in e.DataTransfer.TryGetFiles() ?? [])
                    if ((png = LinuxImages.FromFile(item.TryGetLocalPath())) != null) break;
        }
        catch { }
        if (png != null) TranslateImage(png);
        else SetStatus("Kein lesbares Bild (unterstützt: PNG, JPG, WebP, BMP, GIF).", "yellow");
    }

    // ================================================================ öffentlich (Tray)

    internal void ShowAndFocus()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        Activate();
        inputBox.Focus();
    }

    /// <summary>Text übernehmen und sofort übersetzen (Tray: „Zwischenablage übersetzen“).</summary>
    internal void TranslateText(string text)
    {
        ExitImageMode();
        SetInput(NormalizeLineBreaks(text));
        Start();
    }

    /// <summary>Bildmodus: Text im Bild (PNG) samt Lage erkennen und die Übersetzung ins Bild schreiben.</summary>
    internal async void TranslateImage(byte[] png)
    {
        Bitmap image;
        try { image = new Bitmap(new MemoryStream(png)); }
        catch { SetStatus("Bild lässt sich nicht lesen.", "yellow"); return; }

        run?.Cancel();
        typingTimer.Stop();
        SetInput("");
        outputBox.Text = "";
        kanjiBox.Text = "";
        SetImages(image, image);
        blocks = null;
        hintBar.IsVisible = false;
        imageMode = true;
        imageText = false;
        UpdateMode();

        var cts = new CancellationTokenSource();
        run = cts;
        bool active() => ReferenceEquals(run, cts) && !cts.IsCancellationRequested;
        translateButton.IsEnabled = false;
        cancelButton.IsEnabled = true;
        SetStatus("Erkenne Text …", "dimmed");
        try
        {
            List<TextRegion> found = await recognizer.RecognizeBlocksAsync(png, settings.ImageOcr, settings,
                m => { if (active()) SetStatus(m, "dimmed"); }, cts.Token);
            if (!active()) return;
            if (recognizer.Hint is OcrHint hint) ShowHint(hint);
            if (found.Count == 0)
            {
                RunFinished();
                outputBox.Text = recognizer.NothingFound(settings.ImageOcr);
                SetStatus("Kein Text erkannt.", "yellow");
                return;
            }
            blocks = found;
            SetInput(NormalizeLineBreaks(TextRegions.Join(found)));   // erkannter Text für die Textansicht (und die Spracherkennung)
            StartImage();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!ReferenceEquals(run, cts)) return;
            RunFinished();
            outputBox.Text = TextRecognizer.Describe(ex);
            SetStatus("Texterkennung fehlgeschlagen.", "red");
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
        Language chosen = targetBox.SelectedItem as Language ?? Languages.German;
        Language effective = Languages.EffectiveTarget(src, chosen, Languages.Target(settings.PrimaryLanguage), Languages.Target(settings.SecondaryLanguage));
        string prefix = effective != chosen ? $"Schon {src!.Name} → {effective.Display}. " : "";
        outputBox.Text = "";
        SetImages(original, original);
        translateButton.IsEnabled = false;
        cancelButton.IsEnabled = true;
        SetStatus(prefix + "Übersetze …", "dimmed");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (TextRegion b in list) b.State = RegionState.Pending;
        ShowFrames(original, list);
        void Show()
        {
            SetImages(original, ImageRenderer.Render(original, list));
            ShowFrames(original, list);
            outputBox.Text = NormalizeLineBreaks(TextRegions.JoinTranslations(list));
        }
        try
        {
            await blockTranslator.TranslateAsync(list, src, effective, settings,
                _ => { if (active()) Show(); },
                m => Dispatcher.UIThread.Post(() => { if (active()) SetStatus(prefix + m, "dimmed"); }),
                cts.Token);
            if (!active()) return;
            Show();
            string done = prefix + $"Fertig in {clock.Elapsed.TotalSeconds:0.0} s · {TextRegions.Summary(list)}";
            SetStatus(done, hintBar.IsVisible || list.Any(b => b.State == RegionState.Failed) ? "yellow" : "dimmed");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (ReferenceEquals(run, cts)) SetStatus("Fehler: " + Errors.Describe(ex), "red");
        }
        finally
        {
            if (ReferenceEquals(run, cts)) RunFinished();
        }
    }

    /// <summary>Bilder links und rechts setzen; nicht mehr angezeigte werden freigegeben (das Original nur beim Wechsel).</summary>
    private void SetImages(Bitmap original, Bitmap translated)
    {
        if (!ReferenceEquals(originalImage, original))
        {
            Bitmap? old = originalImage;
            originalImage = original;
            originalView.Source = original;
            if (old != null && !ReferenceEquals(translatedView.Source, old)) old.Dispose();
        }
        if (!ReferenceEquals(translatedView.Source, translated))
        {
            var old = translatedView.Source as Bitmap;
            translatedView.Source = translated;
            if (old != null && !ReferenceEquals(old, originalImage)) old.Dispose();
        }
    }

    /// <summary>Hinweisleiste über den Bildern; „Befehl kopieren“ nur, wenn es einen Befehl gibt (apt).</summary>
    private void ShowHint(OcrHint hint)
    {
        hintText.Text = "⚠  " + hint.Message;
        hintCommand = hint.Command;
        hintAction.IsVisible = hint.Command != null;
        hintBar.IsVisible = true;
    }

    /// <summary>Links das Original – mit Rahmen um die gefundenen Textstellen, wenn eingeschaltet (Einstellungen → Texterkennung).</summary>
    private void ShowFrames(Bitmap original, IReadOnlyList<TextRegion> list)
    {
        if (!ReferenceEquals(original, originalImage)) return;
        var old = originalView.Source as Bitmap;
        originalView.Source = settings.ShowRegionFrames ? ImageRenderer.Frames(original, list) : original;
        if (old != null && !ReferenceEquals(old, originalImage) && !ReferenceEquals(old, translatedView.Source)) old.Dispose();
    }

    /// <summary>Zurück zur normalen Textansicht (Bild verwerfen).</summary>
    private void ExitImageMode()
    {
        if (!imageMode) return;
        imageMode = imageText = false;
        blocks = null;
        hintBar.IsVisible = false;
        var translated = translatedView.Source as Bitmap;
        originalView.Source = null;
        translatedView.Source = null;
        if (translated != null && !ReferenceEquals(translated, originalImage)) translated.Dispose();
        originalImage?.Dispose();
        originalImage = null;
        UpdateMode();
    }

    /// <summary>Sichtbarkeit nach Modus: Textfelder oder Bilder, Knöpfe des Bildmodus.</summary>
    private void UpdateMode()
    {
        bool images = imageMode && !imageText;
        inputBox.IsVisible = !images;
        outputPanel.IsVisible = !images;
        originalFrame.IsVisible = translatedFrame.IsVisible = images;
        viewButton.IsVisible = saveButton.IsVisible = imageMode;
        viewButton.Content = imageText ? "Bild anzeigen" : "Text anzeigen";
        swapButton.IsEnabled = !imageMode;
        inputBox.IsReadOnly = imageMode;
        if (imageMode) ShowKanji(false);
    }

    private async Task SaveImageAsync()
    {
        if (translatedView.Source is not Bitmap image) return;
        try
        {
            IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Übersetztes Bild speichern",
                SuggestedFileName = "Übersetzung.png",
                DefaultExtension = "png",
                FileTypeChoices = [new FilePickerFileType("PNG-Bild") { Patterns = ["*.png"] }],
            });
            if (file == null) return;
            await using (Stream stream = await file.OpenWriteAsync()) image.Save(stream, PngBitmapEncoderOptions.Default);
            SetStatus("Bild gespeichert.", "green");
        }
        catch (Exception ex) { SetStatus("Speichern hat nicht geklappt: " + ex.Message, "red"); }
    }

    /// <summary>Bild in der Bildanzeige des Systems öffnen (in voller Größe), über eine Datei im Temp-Ordner.</summary>
    private static void OpenExternally(Bitmap? image)
    {
        if (image == null) return;
        try
        {
            string file = Path.Combine(Path.GetTempPath(), $"Local KI Translate {DateTime.Now:yyyy-MM-dd HH-mm-ss}.png");
            File.WriteAllBytes(file, LinuxImages.ToPng(image));
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("xdg-open") { ArgumentList = { file }, UseShellExecute = false });
        }
        catch { }
    }

    /// <summary>Fenstergröße merken (beim Verstecken und Schließen).</summary>
    internal void SaveSize()
    {
        if (WindowState != WindowState.Normal || settings == null) return;
        settings.WindowWidth = (int)Math.Round(Bounds.Width);
        settings.WindowHeight = (int)Math.Round(Bounds.Height);
        settings.Save();
    }

    // ================================================================ Übersetzen

    private string InputText => inputBox.Text ?? "";

    /// <summary>Eingabetext vom Programm setzen (ohne Übersetzen beim Tippen auszulösen).</summary>
    private void SetInput(string text)
    {
        if ((inputBox.Text ?? "") == text) return;
        ownChanges++;
        inputBox.Text = text;
        ShowDetected();
    }

    private void ShowDetected()
    {
        detected = Languages.Detect(InputText);
        detectedLabel.Text = sourceBox.SelectedIndex == 0 && InputText.Length > 0
            ? (detected != null ? "erkannt: " + detected.Name : "Sprache unklar – das Modell bestimmt sie")
            : "";
    }

    private void OnInputChanged()
    {
        ShowDetected();
        typingTimer.Stop();
        if (InputText.Length == 0)
        {
            run?.Cancel();
            RunFinished();
            outputBox.Text = "";
            kanjiBox.Text = "";
            SetStatus("", "dimmed");
            return;
        }
        if (settings.TranslateWhileTyping) typingTimer.Start();
    }

    /// <summary>Nach Wechsel von Quelle/Ziel: neu übersetzen, wenn schon Text da ist.</summary>
    private void Restart()
    {
        OnInputChanged();
        if (InputText.Length > 0) Start();
    }

    private Language? CurrentSource() => sourceBox.SelectedIndex > 0 ? sourceBox.SelectedItem as Language : detected;

    private async void Start()
    {
        if (imageMode) { StartImage(); return; }
        typingTimer.Stop();
        run?.Cancel();
        string text = InputText;
        outputBox.Text = "";
        kanjiBox.Text = "";
        if (string.IsNullOrWhiteSpace(text)) { ShowKanji(false); RunFinished(); return; }

        var cts = new CancellationTokenSource();
        run = cts;
        Language? src = CurrentSource();
        Language chosen = targetBox.SelectedItem as Language ?? Languages.German;
        Language effective = Languages.EffectiveTarget(src, chosen, Languages.Target(settings.PrimaryLanguage), Languages.Target(settings.SecondaryLanguage));
        string prefix = effective != chosen ? $"Schon {src!.Name} → {effective.Display}. " : "";
        ShowKanji(effective.Code == Languages.RomajiCode && src?.Code != "ja");
        bool active() => ReferenceEquals(run, cts) && !cts.IsCancellationRequested;

        translateButton.IsEnabled = false;
        cancelButton.IsEnabled = true;
        SetStatus(prefix + "Übersetze …", "dimmed");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            double? tokS = await translator.TranslateAsync(new TranslationJob(text, src, effective, settings.Model, settings.Format),
                s => Dispatcher.UIThread.Post(() => { if (active()) Append(outputBox, s); }),
                s => Dispatcher.UIThread.Post(() => { if (active()) Append(kanjiBox, s); }),
                m => Dispatcher.UIThread.Post(() => { if (active()) SetStatus(prefix + m, "dimmed"); }),
                cts.Token);
            if (active())
                SetStatus(prefix + $"Fertig in {clock.Elapsed.TotalSeconds:0.0} s" + (tokS is double t ? $" · {t:0} Token/s" : ""), "dimmed");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (ReferenceEquals(run, cts)) SetStatus("Fehler: " + Errors.Describe(ex), "red");
        }
        finally
        {
            if (ReferenceEquals(run, cts)) RunFinished();
        }
    }

    private void RunFinished()
    {
        translateButton.IsEnabled = true;
        cancelButton.IsEnabled = false;
    }

    /// <summary>Quelle ↔ Ziel tauschen, die Übersetzung wird zum neuen Eingabetext.</summary>
    private void Swap()
    {
        Language? src = CurrentSource();
        Language chosen = targetBox.SelectedItem as Language ?? Languages.German;
        Language? newTarget = src == null ? null : Languages.Targets.FirstOrDefault(s => s.Code == src.Code);
        if (newTarget == null)
        {
            SetStatus(src == null ? "Quellsprache unklar – bitte links wählen." : $"{src.Name} ist keine Zielsprache.", "yellow");
            return;
        }
        string newText = outputBox.Text ?? "";
        filling = true;
        sourceBox.SelectedItem = chosen.Code == Languages.RomajiCode ? autoDetect : (object?)Languages.Source(chosen.Code) ?? autoDetect;
        targetBox.SelectedItem = newTarget;
        settings.SetTarget(newTarget.Code);
        filling = false;
        if (newText.Length > 0) SetInput(newText);
        Restart();
    }

    /// <summary>Übersetzung kopieren – im Bildmodus das übersetzte Bild, in der Textansicht den Text.</summary>
    private async Task CopyAsync()
    {
        if (Clipboard == null) return;
        try
        {
            if (imageMode && !imageText && translatedView.Source is Bitmap image)
            {
                await Clipboard.SetBitmapAsync(image);
                SetStatus("Bild kopiert.", "green");
                return;
            }
            string text = outputBox.Text ?? "";
            if (text.Length == 0) return;
            await Clipboard.SetTextAsync(text);
            SetStatus("Übersetzung kopiert.", "green");
        }
        catch { SetStatus("Kopieren hat nicht geklappt.", "red"); }
    }

    private void ShowKanji(bool on) => kanjiTitle.IsVisible = kanjiBox.IsVisible = on;

    private void ShowModel() => modelLabel.Text = "Modell: " + ModelList.DisplayName(settings.Model);

    /// <summary>Statuszeile; die Farbe kommt über die Klasse (dimmed, green, yellow, red) aus dem Design.</summary>
    private void SetStatus(string text, string color)
    {
        statusLabel.Text = text;
        statusLabel.Classes.Set("dimmed", color == "dimmed");
        statusLabel.Classes.Set("green", color == "green");
        statusLabel.Classes.Set("yellow", color == "yellow");
        statusLabel.Classes.Set("red", color == "red");
    }

    /// <summary>Teilstück anhängen; ans Ende scrollen nur, wenn der Nutzer nicht weiter oben liest.</summary>
    private static void Append(TextBox box, string s)
    {
        string current = box.Text ?? "";
        bool atEnd = box.CaretIndex >= current.Length;
        box.Text = current + NormalizeLineBreaks(s);
        if (atEnd) box.CaretIndex = box.Text.Length;
    }

    private static string NormalizeLineBreaks(string s) => s.Replace("\r\n", "\n");
}
