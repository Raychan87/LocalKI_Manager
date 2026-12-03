using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Local_KI_Manager;

/// <summary>Bausteine für die Fenster (im Code aufgebaut, ohne XAML).</summary>
internal static class Ui
{
    public static IBrush Brush(string key) =>
        Application.Current?.TryGetResource(key, Application.Current.ActualThemeVariant, out object? v) == true && v is IBrush b
            ? b : Brushes.Gray;

    public static TextBlock Text(string text, string? cssClass = null, double? size = null, FontWeight? weight = null)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        if (cssClass != null) t.Classes.Add(cssClass);
        if (size is double s) t.FontSize = s;
        if (weight is FontWeight w) t.FontWeight = w;
        return t;
    }

    public static Button Button(string text, Action click, bool accent = false)
    {
        var b = new Button { Content = text };
        if (accent) b.Classes.Add("accent");
        b.Click += (_, _) => click();
        return b;
    }

    public static StackPanel Row(params Control[] items)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (Control c in items) p.Children.Add(c);
        return p;
    }

    /// <summary>Fenster in den Vordergrund holen (auch wenn es minimiert oder versteckt ist).</summary>
    public static void ShowAndFocus(this Window w)
    {
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Show();
        w.Activate();
    }

    public static WindowIcon? AppIcon()
    {
        try
        {
            using Stream png = Avalonia.Platform.AssetLoader.Open(new Uri("avares://Local_KI_Manager.Linux/Assets/local-ki-manager.png"));
            return new WindowIcon(png);
        }
        catch { return null; }
    }
}

/// <summary>Meldungsfenster mit Text und Knöpfen (Avalonia hat kein MessageBox). Ergebnis: Index des Knopfs, -1 = geschlossen.</summary>
internal sealed class MessageWindow : Window
{
    private readonly TaskCompletionSource<int> result = new();

    private MessageWindow(string title, string text, HintKind kind, string[] buttons, int defaultButton)
    {
        Title = title;
        Icon = Ui.AppIcon();
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        MaxWidth = 640;

        var panel = new StackPanel { Margin = new Thickness(20), Spacing = 16 };
        var message = new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 600 };
        if (kind == HintKind.Error) message.Foreground = Ui.Brush("LkRed");
        panel.Children.Add(message);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        for (int i = 0; i < buttons.Length; i++)
        {
            int index = i;
            Button b = Ui.Button(buttons[i], () => { result.TrySetResult(index); Close(); }, i == defaultButton);
            b.IsDefault = i == defaultButton;
            row.Children.Add(b);
        }
        panel.Children.Add(row);
        Content = panel;
        Closed += (_, _) => result.TrySetResult(-1);
    }

    /// <summary>Meldung zeigen und auf einen Knopf warten.</summary>
    public static Task<int> ShowAsync(string title, string text, HintKind kind, string[] buttons, int defaultButton = 0, Action<Window>? opened = null)
    {
        var w = new MessageWindow(title, text, kind, buttons, defaultButton);
        w.Opened += (_, _) => opened?.Invoke(w);
        w.ShowAndFocus();
        return w.result.Task;
    }
}

/// <summary>Erster Start: Datenordner wählen (Standard ~/LocalKI). Ergebnis: Pfad oder null (abgebrochen).</summary>
internal sealed class DataFolderWindow : Window
{
    private readonly TaskCompletionSource<string?> result = new();
    private readonly TextBox path = new() { MinWidth = 440 };

    private DataFolderWindow()
    {
        Title = "Local KI Manager – Datenordner";
        Icon = Ui.AppIcon();
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        path.Text = LinuxSettings.DefaultDataFolder;

        var panel = new StackPanel { Margin = new Thickness(20), Spacing = 12, MaxWidth = 620 };
        panel.Children.Add(Ui.Text("Wo sollen die Daten der lokalen KI liegen?", "section"));
        panel.Children.Add(Ui.Text("Darin liegen Einstellungen (Config), die Programme llama-swap, llama.cpp und ComfyUI (Tools) " +
                                   "sowie Modelle, Bilder und Protokolle (Data). Modelle brauchen viel Platz (oft über 100 GB) – " +
                                   "gern eine große Platte wählen.", "hint"));
        panel.Children.Add(Ui.Row(path, Ui.Button("Auswählen …", () => _ = PickAsync())));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        row.Children.Add(Ui.Button("Beenden", () => { result.TrySetResult(null); Close(); }));
        Button ok = Ui.Button("Weiter", Accept, accent: true);
        ok.IsDefault = true;
        row.Children.Add(ok);
        panel.Children.Add(row);
        Content = panel;
        Closed += (_, _) => result.TrySetResult(null);
    }

    private async Task PickAsync()
    {
        IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Datenordner wählen", AllowMultiple = false,
        });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is string p) path.Text = Path.Combine(p, "LocalKI");
    }

    private void Accept()
    {
        string p = (path.Text ?? "").Trim();
        if (p.StartsWith('~')) p = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + p[1..];
        if (p.Length == 0 || !Path.IsPathRooted(p)) return;
        try { Directory.CreateDirectory(p); }
        catch (Exception ex)
        {
            _ = MessageWindow.ShowAsync("Local KI Manager", "Der Ordner lässt sich nicht anlegen:\n" + ex.Message, HintKind.Error, ["OK"]);
            return;
        }
        result.TrySetResult(Path.GetFullPath(p));
        Close();
    }

    public static Task<string?> AskAsync()
    {
        var w = new DataFolderWindow();
        w.ShowAndFocus();
        return w.result.Task;
    }
}

/// <summary>
/// Einrichtung, wenn Teile fehlen: je Teil ein Haken (Pflicht = fest an), dann der Reihe nach installieren.
/// Optionale Teile, die abgewählt bleiben, kann man "nicht mehr anbieten" lassen (Data/manager.json). Wie SetupDialog unter Windows.
/// </summary>
internal sealed class SetupWindow : Window
{
    private readonly Updater updater;
    private readonly SwapClient swap;
    private readonly TaskCompletionSource closed = new();
    private readonly List<(Tool W, CheckBox Box)> parts = new();
    private readonly CheckBox dontAskAgain;
    private readonly TextBlock status = Ui.Text("", "yellow");
    private readonly Button install, later;
    private readonly DispatcherTimer label = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private bool running;

    private SetupWindow(Updater updater, SwapClient swap, IReadOnlyList<Tool> missingList)
    {
        this.updater = updater;
        this.swap = swap;
        Title = "Local KI Manager – Einrichtung";
        Icon = Ui.AppIcon();
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var panel = new StackPanel { Margin = new Thickness(20), Spacing = 4, Width = 600 };
        panel.Children.Add(Ui.Text("Es fehlen noch Teile. Was soll jetzt installiert werden?", "section"));
        foreach (Tool w in missingList)
        {
            bool required = Updater.Required(w);
            var box = new CheckBox
            {
                Content = updater.GetName(w) + (required ? "  (Pflicht)" : "  (optional)"),
                IsChecked = required, IsEnabled = !required, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 0),
            };
            panel.Children.Add(box);
            TextBlock d = Ui.Text(Updater.Description(w), "hint");
            d.Margin = new Thickness(28, 0, 0, 0);
            panel.Children.Add(d);
            parts.Add((w, box));
        }
        dontAskAgain = new CheckBox
        {
            Content = new TextBlock { Text = "Abgewählte optionale Teile nicht mehr anbieten (geht später im Statusfenster unter „Versionen“)", TextWrapping = TextWrapping.Wrap },
            Margin = new Thickness(0, 14, 0, 0), IsVisible = missingList.Any(w => !Updater.Required(w)),
        };
        panel.Children.Add(dontAskAgain);
        status.Margin = new Thickness(0, 10, 0, 0);
        panel.Children.Add(status);

        install = Ui.Button("Installieren", () => _ = InstallAsync(), accent: true);
        install.IsDefault = true;
        later = Ui.Button("Später", () => { Remember(); Close(); });
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        row.Children.Add(later);
        row.Children.Add(install);
        panel.Children.Add(row);
        Content = panel;

        label.Tick += (_, _) => { if (updater.ProgressInfo is string f) status.Text = f; };
        Closing += (_, e) => { if (running) e.Cancel = true; };   // nicht mitten in der Installation schließen
        Closed += (_, _) => closed.TrySetResult();
    }

    public static Task ShowAsync(Updater updater, SwapClient swap, IReadOnlyList<Tool> missingList)
    {
        var w = new SetupWindow(updater, swap, missingList);
        w.ShowAndFocus();
        return w.closed.Task;
    }

    private void Remember()
    {
        if (dontAskAgain.IsChecked != true) return;
        HashSet<string> list = Setup.DontAsk;
        foreach (var (w, box) in parts)
            if (!Updater.Required(w) && box.IsChecked != true) list.Add(w.ToString());
        Setup.DontAsk = list;
    }

    private async Task InstallAsync()
    {
        Remember();
        var selection = parts.Where(t => t.Box.IsChecked == true).Select(t => t.W).ToList();
        if (selection.Count == 0) { Close(); return; }
        install.IsEnabled = later.IsEnabled = dontAskAgain.IsEnabled = false;
        foreach (var t in parts) t.Box.IsEnabled = false;
        running = true;
        label.Start();
        var errors = new List<string>();
        foreach (Tool w in selection)
        {
            status.Classes.Set("red", false);
            status.Classes.Set("green", false);
            status.Classes.Set("yellow", true);
            status.Text = updater.GetName(w) + " wird installiert …";
            string? error = await updater.RefreshAsync(w, swap, startSwap: false);
            if (error != null) errors.Add($"{updater.GetName(w)}: {error}");
        }
        label.Stop();
        running = false;
        status.Classes.Set("yellow", false);
        status.Classes.Set(errors.Count == 0 ? "green" : "red", true);
        status.Text = errors.Count == 0 ? "Fertig. llama-swap wird jetzt gestartet." : "Nicht alles hat geklappt:\n" + string.Join("\n", errors);
        later.Content = "Schließen";
        later.IsEnabled = true;
        later.IsDefault = true;
        later.Focus();
    }
}

/// <summary>
/// Zugangsschlüssel an einer Stelle: Civitai (CIVITAI_TOKEN) und Hugging Face (HF_TOKEN) setzen – gespeichert in
/// Data/keys.json (Rechte 600) und sofort für den Manager. Den API-Key von llama-swap zeigt das Fenster nur an und kopiert ihn.
/// </summary>
internal sealed class AccessKeysWindow : Window
{
    private readonly List<(string Name, TextBox Field)> fields = new();
    private readonly TextBlock status = Ui.Text("", "dimmed");

    public AccessKeysWindow(string swapKey)
    {
        Title = "Local KI Manager – Zugangsschlüssel";
        Icon = Ui.AppIcon();
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var panel = new StackPanel { Margin = new Thickness(20), Spacing = 6, Width = 640 };
        Block(panel, "Civitai (CIVITAI_TOKEN)", "CIVITAI_TOKEN",
              "Kostenlos. Nötig für LoRAs, deren Ersteller den Download nur angemeldet erlauben. Auf civitai.com anmelden → Einstellungen → „API Keys“ → „Add API key“.",
              "https://civitai.com/user/account", "API-Key auf civitai.com erzeugen");
        Block(panel, "Hugging Face (HF_TOKEN)", "HF_TOKEN",
              "Kostenlos. Nötig für Modelle mit Zugangsbeschränkung (Lizenz auf der Modellseite bestätigen). Token mit Leserecht genügt.",
              "https://huggingface.co/settings/tokens", "Token auf huggingface.co erzeugen");

        panel.Children.Add(Section("Local KI (LLAMA_SWAP_KEY)"));
        panel.Children.Add(Ui.Text("Der Schlüssel für VS Code, den Chat auf dem Notebook und andere Programme. Wird hier nur angezeigt.", "hint"));
        var key = new TextBox { Text = swapKey, IsReadOnly = true, PasswordChar = '•', Width = 440 };
        panel.Children.Add(Ui.Row(key, Ui.Button("Kopieren", () => _ = CopyAsync(swapKey)), ShowToggle(key)));

        status.Margin = new Thickness(0, 10, 0, 0);
        panel.Children.Add(status);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        row.Children.Add(Ui.Button("Schließen", Close));
        row.Children.Add(Ui.Button("Speichern", Save, accent: true));
        panel.Children.Add(row);
        Content = panel;
    }

    private static TextBlock Section(string title)
    {
        TextBlock t = Ui.Text(title, "section");
        t.Margin = new Thickness(0, 12, 0, 0);
        return t;
    }

    private static CheckBox ShowToggle(TextBox box)
    {
        var show = new CheckBox { Content = "anzeigen", VerticalAlignment = VerticalAlignment.Center };
        show.IsCheckedChanged += (_, _) => box.PasswordChar = show.IsChecked == true ? '\0' : '•';
        return show;
    }

    private void Block(StackPanel panel, string title, string variable, string hint, string page, string pageText)
    {
        var field = new TextBox { Text = AccessKeys.Read(variable) ?? "", PasswordChar = '•', Width = 440, PlaceholderText = "nicht gesetzt" };
        panel.Children.Add(Section(title));
        panel.Children.Add(Ui.Text(hint, "hint"));
        panel.Children.Add(Ui.Row(field, Ui.Button("Kopieren", () => _ = CopyAsync(field.Text ?? "")), ShowToggle(field)));
        var link = new HyperlinkButton { Content = pageText, Padding = new Thickness(0) };
        link.Click += (_, _) => Shell.Open(page);
        panel.Children.Add(link);
        fields.Add((variable, field));
    }

    private async Task CopyAsync(string text)
    {
        if (text.Trim().Length == 0 || Clipboard == null) return;
        try { await Clipboard.SetTextAsync(text.Trim()); } catch { }
    }

    private void Save()
    {
        try
        {
            foreach (var (name, field) in fields) AccessKeys.Set(name, field.Text);
            status.Text = "Gespeichert (Data/keys.json, nur für dich lesbar). Gilt sofort für den Manager.";
        }
        catch (Exception ex) { status.Text = "Nicht gespeichert: " + ex.Message; }
    }
}
