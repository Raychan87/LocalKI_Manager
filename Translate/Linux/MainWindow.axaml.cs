using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Local_KI_Translate;

/// <summary>
/// Hauptfenster unter Linux: links Eingabe, rechts Übersetzung (live gestreamt), bei Rōmaji darunter die Kanji-Zwischenstufe.
/// Ob Schließen das Fenster nur versteckt (Tray) oder das Programm beendet, entscheidet <see cref="App"/>.
/// </summary>
public partial class MainWindow : Window
{
    private readonly Settings settings = null!;
    private readonly Translator translator = null!;
    private readonly Language autoDetect = new("", "Automatisch erkennen", "");
    private readonly DispatcherTimer typingTimer = new() { Interval = TimeSpan.FromMilliseconds(900) };

    private CancellationTokenSource? run;
    private Language? detected;
    private bool filling, skipAuto;

    /// <summary>Nur für den Avalonia-Designer.</summary>
    public MainWindow() => InitializeComponent();

    internal MainWindow(Settings settings, LlmClient llm, Action openSettings)
    {
        InitializeComponent();
        this.settings = settings;
        translator = new Translator(llm);
        Width = Math.Max(MinWidth, settings.WindowWidth);
        Height = Math.Max(MinHeight, settings.WindowHeight);

        sourceBox.ItemsSource = new[] { autoDetect }.Concat(Languages.Sources).ToArray();
        sourceBox.SelectedIndex = 0;
        targetBox.ItemsSource = Languages.Targets;
        targetBox.SelectedItem = Languages.Target(settings.TargetLanguage);
        ShowKanji(false);

        // ---------- Ereignisse
        settingsButton.Click += (_, _) => openSettings();
        inputBox.TextChanged += (_, _) => OnInputChanged();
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
        translateButton.Click += (_, _) => Start();
        cancelButton.Click += (_, _) => { run?.Cancel(); RunFinished(); SetStatus("Abgebrochen.", "dimmed"); };
        clearButton.Click += (_, _) => { run?.Cancel(); inputBox.Text = ""; inputBox.Focus(); };
        copyButton.Click += async (_, _) => await CopyAsync();
        typingTimer.Tick += (_, _) => Start();
        // Strg+Enter und Esc vor dem Textfeld abfangen (das Textfeld nimmt Enter sonst als Zeilenumbruch)
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);

        ShowModel();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control)) { e.Handled = true; Start(); }
        else if (e.Key == Key.Escape) { e.Handled = true; Close(); }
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
        skipAuto = true;
        inputBox.Text = NormalizeLineBreaks(text);
        Start();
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

    private void OnInputChanged()
    {
        detected = Languages.Detect(InputText);
        detectedLabel.Text = sourceBox.SelectedIndex == 0 && InputText.Length > 0
            ? (detected != null ? "erkannt: " + detected.Name : "Sprache unklar – das Modell bestimmt sie")
            : "";
        typingTimer.Stop();
        if (skipAuto) { skipAuto = false; return; }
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
        typingTimer.Stop();
        skipAuto = false;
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
        if (newText.Length > 0) { skipAuto = true; inputBox.Text = newText; }
        Restart();
    }

    private async Task CopyAsync()
    {
        string text = outputBox.Text ?? "";
        if (text.Length == 0 || Clipboard == null) return;
        try
        {
            await Clipboard.SetTextAsync(text);
            SetStatus("Übersetzung kopiert.", "green");
        }
        catch { }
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
