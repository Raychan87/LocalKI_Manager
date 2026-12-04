using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace Local_KI_Translate;

/// <summary>Einstellungen unter Linux (nicht modal). Speichern übernimmt alles und meldet Probleme in der Leiste unten.</summary>
public partial class SettingsWindow : Window
{
    private static readonly string[] FormatNames = { "Automatisch (an der Modell-ID erkennen)", "TranslateGemma", "Chat-Modell (allgemein)" };
    private static readonly string[] ThemeNames = { "Wie System", "Hell", "Dunkel" };

    /// <summary>Erster Eintrag der Bildmodell-Auswahl: kein festes Modell.</summary>
    private const string AutoVisionModel = "Automatisch (erstes bildfähiges Modell)";

    private readonly Settings settings = null!;
    private readonly LlmClient llm = null!;
    private readonly ISystemOcr systemOcr = null!;

    /// <summary>Nur für den Avalonia-Designer.</summary>
    public SettingsWindow() => InitializeComponent();

    internal SettingsWindow(Settings settings, LlmClient llm, ISystemOcr systemOcr)
    {
        InitializeComponent();
        this.settings = settings;
        this.llm = llm;
        this.systemOcr = systemOcr;

        formatBox.ItemsSource = FormatNames;
        primaryBox.ItemsSource = Languages.Targets;
        secondaryBox.ItemsSource = Languages.Targets;
        themeBox.ItemsSource = ThemeNames;
        ocrMethodBox.ItemsSource = new[]   // Reihenfolge wie OcrMethod
        {
            systemOcr.Name + " (schnell, offline)", systemOcr.Name + " findet, Bildmodell liest", "Bildmodell liefert Text und Lage (Versuch)",
        };
        ocrLanguageBox.ItemsSource = new[] { new OcrLanguage("", "Automatisch (beste installierte Sprache)") }.Concat(systemOcr.Languages).ToArray();
        ocrLanguageHint.Text = systemOcr.LanguageHint;

        showKeyBox.IsCheckedChanged += (_, _) => keyBox.RevealPassword = showKeyBox.IsChecked == true;
        testButton.Click += async (_, _) => await TestConnectionAsync();
        reloadButton.Click += async (_, _) => await TestConnectionAsync();
        modelBox.SelectionChanged += (_, _) => UpdateFormatHint();
        modelBox.PropertyChanged += (_, e) => { if (e.Property == ComboBox.TextProperty) UpdateFormatHint(); };
        formatBox.SelectionChanged += (_, _) => UpdateFormatHint();
        saveButton.Click += (_, _) => Apply();
        closeButton.Click += (_, _) => Close();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        ModelList.Changed += OnModelListChanged;
        Closed += (_, _) => ModelList.Changed -= OnModelListChanged;

        Fill();
        Opened += async (_, _) => await TestConnectionAsync();
    }

    // ================================================================ Werte

    private void Fill()
    {
        serverBox.Text = settings.Server;
        portBox.Value = Math.Clamp(settings.SwapPort, 1, 65535);
        keyBox.Text = settings.EncryptedKey != null ? settings.Key : "";
        OnModelListChanged();
        formatBox.SelectedIndex = (int)settings.Format;
        primaryBox.SelectedItem = Languages.Target(settings.PrimaryLanguage);
        secondaryBox.SelectedItem = Languages.Target(settings.SecondaryLanguage);
        typingBox.IsChecked = settings.TranslateWhileTyping;
        themeBox.SelectedIndex = (int)settings.Theme;
        ocrMethodBox.SelectedIndex = (int)settings.ImageOcr;
        framesBox.IsChecked = settings.ShowRegionFrames;
        ocrLanguageBox.SelectedItem = ocrLanguageBox.Items.OfType<OcrLanguage>().FirstOrDefault(l => l.Code == settings.OcrLanguage)
                                      ?? ocrLanguageBox.Items[0];
        UpdateFormatHint();
    }

    private void OnModelListChanged()
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(OnModelListChanged); return; }
        string current = modelBox.SelectedItem is ModelInfo m ? m.Id : (modelBox.Text is { Length: > 0 } t ? ModelId(t) : settings.Model);
        modelBox.ItemsSource = ModelList.Items.ToArray();
        if (ModelList.Items.FirstOrDefault(x => x.Id == current) is ModelInfo match) modelBox.SelectedItem = match;
        else { modelBox.SelectedItem = null; modelBox.Text = current; }
        FillVisionModels();
        if (ModelList.Error != null) SetLabel(connectionLabel, "Keine Verbindung: " + ModelList.Error, "red");
        else if (ModelList.Items.Count > 0) SetLabel(connectionLabel, $"Verbunden – {ModelList.Items.Count} Modelle.", "green");
    }

    /// <summary>Bildmodell-Auswahl: „Automatisch“ und die bildfähigen Modelle; ein eingetipptes Modell bleibt erhalten.</summary>
    private void FillVisionModels()
    {
        string current = ocrModelBox.ItemsSource == null ? settings.OcrModel : SelectedVisionModel();
        ocrModelBox.ItemsSource = new object[] { AutoVisionModel }.Concat(ModelList.Items.Where(m => m.Vision)).ToArray();
        if (current.Length == 0) ocrModelBox.SelectedIndex = 0;
        else if (ocrModelBox.Items.OfType<ModelInfo>().FirstOrDefault(x => x.Id == current) is ModelInfo match) ocrModelBox.SelectedItem = match;
        else { ocrModelBox.SelectedItem = null; ocrModelBox.Text = current; }
    }

    /// <summary>ID des gewählten Bildmodells; leer = automatisch.</summary>
    private string SelectedVisionModel()
    {
        if (ocrModelBox.SelectedItem is ModelInfo m) return m.Id;
        string text = (ocrModelBox.Text ?? "").Trim();
        return text.Length == 0 || text == AutoVisionModel ? "" : ModelId(text);
    }

    private static string ModelId(string text) =>
        ModelList.Items.FirstOrDefault(x => x.ToString() == text)?.Id ?? text.Trim();

    private string SelectedModel() => modelBox.SelectedItem is ModelInfo m ? m.Id : ModelId(modelBox.Text ?? "");

    private void UpdateFormatHint()
    {
        if (settings == null) return;
        PromptFormat f = Translator.FormatFor(SelectedModel(), (PromptFormat)Math.Max(0, formatBox.SelectedIndex));
        formatHint.Text = f == PromptFormat.TranslateGemma
            ? "→ TranslateGemma-Vorlage (Quell- und Zielsprache stehen im Prompt)"
            : "→ Chat-Modell: Anweisung „übersetze nur“, Denkmodus aus";
    }

    private void ApplyConnection()
    {
        string server = (serverBox.Text ?? "").Trim();
        settings.Server = server.Length > 0 ? server : "127.0.0.1";
        settings.SwapPort = (int)(portBox.Value ?? 9292);
        settings.Key = keyBox.Text ?? "";
        llm.Configure(settings.SwapBase, settings.Key);
    }

    private async Task TestConnectionAsync()
    {
        ApplyConnection();
        SetLabel(connectionLabel, "Prüfe …", "dimmed");
        await ModelList.LoadAsync(llm, settings);
    }

    private void Apply()
    {
        ApplyConnection();
        string id = SelectedModel();
        if (id.Length > 0) settings.Model = id;
        settings.Format = (PromptFormat)Math.Max(0, formatBox.SelectedIndex);
        if (primaryBox.SelectedItem is Language p) settings.PrimaryLanguage = p.Code;
        if (secondaryBox.SelectedItem is Language s) settings.SecondaryLanguage = s.Code;
        settings.TranslateWhileTyping = typingBox.IsChecked == true;
        settings.Theme = (AppTheme)Math.Max(0, themeBox.SelectedIndex);
        settings.ImageOcr = (OcrMethod)Math.Max(0, ocrMethodBox.SelectedIndex);
        settings.ShowRegionFrames = framesBox.IsChecked == true;
        settings.OcrLanguage = (ocrLanguageBox.SelectedItem as OcrLanguage)?.Code ?? "";
        settings.OcrModel = SelectedVisionModel();
        settings.Save();
        settings.NotifyChanged();   // App übernimmt Verbindung und Design, Hauptfenster das Modell

        var problems = new List<string>();
        if (settings.PrimaryLanguage == settings.SecondaryLanguage) problems.Add("Haupt- und Zweitsprache sind gleich.");
        if (settings.ImageOcr != OcrMethod.System && TextRecognizer.VisionModel(settings) == null) problems.Add("Kein bildfähiges Modell gefunden.");
        SetLabel(statusLabel, problems.Count == 0 ? "Gespeichert." : "Gespeichert. " + string.Join(" ", problems), problems.Count == 0 ? "green" : "yellow");
    }

    private static void SetLabel(TextBlock label, string text, string color)
    {
        label.Text = text;
        foreach (string c in new[] { "dimmed", "green", "yellow", "red" }) label.Classes.Set(c, c == color);
    }
}
