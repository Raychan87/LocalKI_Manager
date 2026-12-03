using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;

namespace Local_KI_Manager;

/// <summary>
/// Local KI Manager unter Linux: Tray-Symbol mit LED und Menü, Statusfenster, Einrichtung. Der Ablauf selbst steckt im
/// Kern (ManagerController), wie unter Windows. Ohne Tray-Symbol hat das Statusfenster einen Menüknopf; Schließen
/// minimiert es dann nur (die KI läuft weiter, beendet wird über „Beenden“ im Menü).
/// </summary>
internal partial class App : Application, IManagerHost
{
    private IClassicDesktopStyleApplicationLifetime? desktop;
    private ManagerController? controller;
    private TrayIcon? tray;
    private NativeMenuItem? autostartItem;
    private readonly Dictionary<Led, WindowIcon> ledIcons = new();
    private readonly DispatcherTimer tick = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private StatusWindow? window;
    private AccessKeysWindow? accessKeys;
    private Led? currentLed;
    private bool hasTray;
    private bool exiting;
    private readonly List<PosixSignalRegistration> signals = new();

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d)
        {
            desktop = d;
            d.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Dispatcher.UIThread.Post(async () => await StartAsync());
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Datenordner festlegen (beim ersten Start fragen), Ordner und Vorlagen anlegen, dann Tray und Ablauf starten.</summary>
    private async Task StartAsync()
    {
        string? folder = LinuxSettings.DataFolder;
        if (folder == null)
        {
            folder = await DataFolderWindow.AskAsync();
            if (folder == null) { desktop?.Shutdown(); return; }
            LinuxSettings.DataFolder = folder;
        }
        Paths.Root = folder;
        Directory.CreateDirectory(folder);

        // Erste Einrichtung: Ordner, Vorlagen, config.yaml aus der Vorlage, API-Key (vor dem Controller, der den Key liest)
        Setup.CreateFolders();
        LinuxSettings.CopyTemplates();
        Setup.RefreshPath();
        AccessKeys.Load();
        Setup.CreateConfig();
        try { ConfigFile.AdjustStrataNames(); } catch { }   // „(Strata) …“ vor den Namen
        string? newKey = Setup.EnsureKey();

        controller = new ManagerController(this);
        hasTray = TraySupport.IsAvailable();
        if (hasTray) CreateTray();

        // Abmelden/Herunterfahren (SIGTERM) und Strg+C: schnell alles stoppen
        foreach (PosixSignal s in new[] { PosixSignal.SIGTERM, PosixSignal.SIGINT, PosixSignal.SIGHUP })
            signals.Add(PosixSignalRegistration.Create(s, _ => controller?.SessionEnding()));

        tick.Tick += async (_, _) => await RefreshDisplayAsync();
        tick.Start();

        controller.CheckCustomNodes();
        if (!hasTray) ShowWindow();   // ohne Tray ist das Statusfenster das Hauptfenster
        _ = RefreshDisplayAsync();
        await controller.StartSequenceAsync(newKey);
    }

    /// <summary>Zweiter Programmstart (z. B. Startmenü): Statusfenster zeigen. Aus einem Fremd-Thread.</summary>
    internal void ShowFromOutside() => Dispatcher.UIThread.Post(() => { if (controller != null) ShowWindow(); });

    // ------------------------------------------------------------------ Tray und Menü

    /// <summary>Alle Befehle des Menüs (Tray, Rechtsklick und Menüknopf im Statusfenster).</summary>
    private List<(string? Text, Action? Action)> Commands()
    {
        ManagerController c = controller!;
        return new()
        {
            ("Statusfenster öffnen", ShowWindow),
            ("Chat öffnen", OpenChat),
            ("Translate öffnen", OpenTranslate),
            (null, null),
            ("Oberfläche öffnen (/ui)", () => Open(c.WithKey("/ui/"))),
            ("ComfyUI öffnen", () => Open(c.WithKey("/comfyui/"))),
            (null, null),
            ("Alle Modelle entladen (GPU frei)", () => _ = c.UnloadAllAsync()),
            ("llama-swap starten", () => _ = c.StartSwapAsync()),
            ("Bild-MCP neu starten", c.RestartImageMcp),
            ("KI stoppen (Programm bleibt offen)", () => _ = c.ExitAllAsync()),
            (null, null),
            ("Nach Updates suchen", () => _ = c.CheckUpdatesAsync()),
            ("Strata-Modelle verwalten …", () => _ = c.ManageStrataAsync()),
            ("Zugangsschlüssel (Civitai, Hugging Face) …", OpenAccessKeys),
            ("API-Key in die Zwischenablage", () => _ = CopyKeyAsync()),
            ("Datenordner öffnen", () => Open(Paths.Root)),
        };
    }

    private void CreateTray()
    {
        using (Stream png = AssetLoader.Open(new Uri("avares://Local_KI_Manager.Linux/Assets/local-ki-manager.png")))
        {
            var basis = new Bitmap(png);
            foreach (Led l in Enum.GetValues<Led>()) ledIcons[l] = WithLed(basis, StatusView.From(l));
        }

        var menu = new NativeMenu();
        foreach (var (text, action) in Commands())
        {
            if (text == null) { menu.Add(new NativeMenuItemSeparator()); continue; }
            var item = new NativeMenuItem(text);
            item.Click += (_, _) => action!();
            menu.Add(item);
        }
        autostartItem = new NativeMenuItem("Mit der Anmeldung starten") { ToggleType = MenuItemToggleType.CheckBox, IsChecked = Autostart.Active };
        autostartItem.Click += (_, _) => ToggleAutostart();
        menu.Add(autostartItem);
        menu.Add(new NativeMenuItemSeparator());
        var exit = new NativeMenuItem("Beenden (KI wird gestoppt)");
        exit.Click += async (_, _) => await ExitAsync();
        menu.Add(exit);

        tray = new TrayIcon { Icon = ledIcons[Led.Red], ToolTipText = "Local KI Manager", Menu = menu, IsVisible = true };
        tray.Clicked += (_, _) => ToggleWindow();
        TrayIcon.SetIcons(this, new TrayIcons { tray });
    }

    /// <summary>Kontextmenü für das Statusfenster (Rechtsklick, ohne Tray auch hinter dem Menüknopf).</summary>
    private ContextMenu WindowMenu()
    {
        var menu = new ContextMenu();
        foreach (var (text, action) in Commands())
        {
            if (text == null) { menu.Items.Add(new Separator()); continue; }
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => action!();
            menu.Items.Add(item);
        }
        var autostart = new MenuItem { Header = "Mit der Anmeldung starten", ToggleType = MenuItemToggleType.CheckBox, IsChecked = Autostart.Active };
        autostart.Click += (_, _) => ToggleAutostart();
        menu.Opening += (_, _) => autostart.IsChecked = Autostart.Active;
        menu.Items.Add(autostart);
        menu.Items.Add(new Separator());
        var exit = new MenuItem { Header = "Beenden (KI wird gestoppt)" };
        exit.Click += async (_, _) => await ExitAsync();
        menu.Items.Add(exit);
        return menu;
    }

    /// <summary>Programm-Icon mit LED unten rechts (wie unter Windows).</summary>
    private static WindowIcon WithLed(Bitmap basis, IBrush led)
    {
        const int n = 64;
        var target = new RenderTargetBitmap(new PixelSize(n, n), new Vector(96, 96));
        using (DrawingContext g = target.CreateDrawingContext())
        {
            g.DrawImage(basis, new Rect(0, 0, n, n));
            var center = new Point(n - 17, n - 17);
            g.DrawEllipse(new SolidColorBrush(Color.FromRgb(16, 14, 20)), null, center, 16, 16);
            g.DrawEllipse(led, null, center, 11, 11);
        }
        return new WindowIcon(target);
    }

    // ------------------------------------------------------------------ Status

    public async Task RefreshDisplayAsync()
    {
        if (controller == null || exiting) return;
        bool visible = window is { IsVisible: true };
        AppState? z = await controller.RefreshAsync(visible);
        if (z == null) return;
        TimeSpan interval = TimeSpan.FromMilliseconds(z.TextLive != null ? 1000 : 1500);   // während einer Antwort schneller
        if (tick.Interval != interval) tick.Interval = interval;
        if (tray != null)
        {
            if (currentLed != z.Led)
            {
                tray.Icon = ledIcons[z.Led];
                currentLed = z.Led;
            }
            tray.ToolTipText = z.ShortText();
        }
        if (window != null)
        {
            if (z.ModelList != null) window.SetModels(z.ModelList);
            if (window.IsVisible) window.Display(z);
            window.Title = hasTray ? "Local KI Manager" : z.ShortText();
        }
    }

    private void ToggleWindow()
    {
        if (window is { IsVisible: true, WindowState: not WindowState.Minimized }) window.Hide();
        else ShowWindow();
    }

    public void ShowStatus() => ShowWindow();

    private void ShowWindow()
    {
        if (controller == null) return;
        if (window == null)
        {
            ManagerController c = controller;
            window = new StatusWindow(WindowMenu, menuButton: !hasTray);
            window.LoadClicked += id => _ = c.LoadModelAsync(id);
            window.UnloadClicked += id => _ = c.UnloadModelAsync(id);
            window.UpdateClicked += w => _ = c.UpdateAsync(w);
            window.ChatClicked += OpenChat;
            window.TranslateClicked += OpenTranslate;
            window.Closing += (_, e) =>
            {
                if (exiting || e.CloseReason != WindowCloseReason.WindowClosing) return;
                e.Cancel = true;
                // mit Tray: verstecken (wie unter Windows); ohne Tray: nur minimieren, die KI läuft weiter
                if (hasTray) window.Hide();
                else window.WindowState = WindowState.Minimized;
            };
        }
        window.ShowAndFocus();
        controller.WindowOpened();
        _ = RefreshDisplayAsync();
    }

    // ------------------------------------------------------------------ Meldungen (IManagerHost)

    public void Hint(string text, HintKind kind)
    {
        if (Shell.Notify("Local KI Manager", text, kind)) return;
        // ohne notify-send: Fehler und Warnungen als Fenster, Hinweise nur im Tooltip bzw. Fenstertitel
        if (kind != HintKind.Info) _ = MessageWindow.ShowAsync("Local KI Manager", text, kind, ["OK"]);
        else if (tray != null) tray.ToolTipText = text;
    }

    public async Task<bool> AskAsync(string title, string text) =>
        await MessageWindow.ShowAsync(title, text, HintKind.Info, ["Nein", "Ja"], 1) == 1;

    public async Task<bool> ConfirmAsync(string title, string text) =>
        await MessageWindow.ShowAsync(title, text, HintKind.Info, ["Abbrechen", "OK"], 1) == 1;

    public Task MessageAsync(string title, string text, HintKind kind) =>
        MessageWindow.ShowAsync(title, text, kind, ["OK"]);

    public Task ShowNewKeyAsync(string key) =>
        MessageWindow.ShowAsync("Local KI Manager – API-Key",
            "Für den Zugriff auf die lokale KI wurde ein API-Key erzeugt:\n\n" + key +
            "\n\nEr ist in der Zwischenablage und steht in Data/keys.json im Datenordner (nur für dich lesbar). " +
            "Andere Rechner (z. B. das Notebook) und Programme wie Chat, Translate oder VS Code brauchen denselben Key.",
            HintKind.Info, ["OK"], 0, async w => { try { if (w.Clipboard != null) await w.Clipboard.SetTextAsync(key); } catch { } });

    public Task SetupAsync(IReadOnlyList<Tool> missingList) =>
        SetupWindow.ShowAsync(controller!.Updater, controller.Swap, missingList);

    // ------------------------------------------------------------------ Befehle

    /// <summary>Local KI Chat bzw. Translate starten (eigene Pakete local-ki-chat / local-ki-translate).</summary>
    private void OpenChat() => StartProgram("local-ki-chat", "Chat");

    private void OpenTranslate() => StartProgram("local-ki-translate", "Translate");

    private void StartProgram(string command, string name)
    {
        string? exe = Setup.FindInPath(command);
        if (exe == null) { Hint($"{name} ist nicht installiert (Paket {command}, gebaut mit {name}/build.sh).", HintKind.Warning); return; }
        if (!Shell.Start(exe)) Hint($"{name} startet nicht.", HintKind.Error);
    }

    private void OpenAccessKeys()
    {
        if (accessKeys != null) { accessKeys.ShowAndFocus(); return; }
        accessKeys = new AccessKeysWindow(controller!.Swap.Key);
        accessKeys.Closed += (_, _) => accessKeys = null;
        accessKeys.ShowAndFocus();
    }

    /// <summary>API-Key von llama-swap (LLAMA_SWAP_KEY) kopieren – für VS Code, den Chat auf dem Notebook usw.</summary>
    private async Task CopyKeyAsync()
    {
        string key = controller!.Swap.Key;
        if (key.Length == 0) { Hint("Es ist kein API-Key gesetzt.", HintKind.Warning); return; }
        // Die Zwischenablage gehört unter Linux zu einem Fenster: das Statusfenster nehmen bzw. öffnen
        ShowWindow();
        try
        {
            if (window?.Clipboard == null) throw new Exception("keine Zwischenablage");
            await window.Clipboard.SetTextAsync(key);
            Hint("API-Key in der Zwischenablage.", HintKind.Info);
        }
        catch (Exception ex) { Hint("Kopieren ging nicht: " + ex.Message, HintKind.Error); }
    }

    private void ToggleAutostart()
    {
        try
        {
            bool on = !Autostart.Active;
            Autostart.Set(on);
            if (autostartItem != null) autostartItem.IsChecked = on;
            Hint(on ? "Local KI Manager startet jetzt mit der Anmeldung." : "Autostart ist aus.", HintKind.Info);
        }
        catch (Exception ex) { Hint("Autostart nicht geändert: " + ex.Message, HintKind.Error); }
    }

    private void Open(string target)
    {
        if (!Shell.Open(target)) Hint("Öffnen fehlgeschlagen (xdg-open fehlt?)", HintKind.Error);
    }

    /// <summary>Programm beenden: vorher alle Modelle entladen und llama-swap stoppen.</summary>
    private async Task ExitAsync()
    {
        if (exiting) return;
        exiting = true;
        tick.Stop();
        if (tray != null)
        {
            tray.ToolTipText = "Local KI Manager – wird beendet …";
            if (ledIcons.TryGetValue(Led.Yellow, out WindowIcon? icon)) tray.Icon = icon;
        }
        window?.Hide();
        if (controller != null) await controller.ShutdownAsync();
        foreach (PosixSignalRegistration s in signals) s.Dispose();
        controller?.Dispose();
        if (tray != null) { tray.IsVisible = false; tray.Dispose(); }
        accessKeys?.Close();
        window?.Close();
        desktop?.Shutdown();
    }
}
