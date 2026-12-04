using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;

namespace Local_KI_Translate;

/// <summary>
/// Programm unter Linux: hält Hauptfenster, Einstellungen und das Tray-Symbol.
/// Kann der Desktop ein Tray-Symbol zeigen, versteckt Schließen das Hauptfenster (beendet wird über das Tray-Menü);
/// sonst beendet Schließen das Programm.
/// </summary>
public partial class App : Application
{
    private readonly Settings settings = Settings.Load();
    private readonly LlmClient llm = new();
    private TextRecognizer recognizer = null!;
    private IClassicDesktopStyleApplicationLifetime? desktop;
    private MainWindow? window;
    private SettingsWindow? settingsWindow;
    private TrayIcon? tray;
    private bool exiting;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d)
        {
            desktop = d;
            d.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            ApplyTheme();
            llm.Configure(settings.SwapBase, settings.Key);
            bool hasTray = TraySupport.IsAvailable();

            recognizer = new TextRecognizer(new TesseractOcr(), new LinuxImageTools(), llm);
            window = new MainWindow(settings, llm, recognizer, OpenSettings);
            window.Closing += (_, e) =>
            {
                window.SaveSize();
                if (exiting || e.CloseReason != WindowCloseReason.WindowClosing) return;
                if (hasTray)
                {
                    e.Cancel = true;
                    window.Hide();
                }
                else Exit();
            };
            if (hasTray) CreateTray();

            settings.Changed += () =>
            {
                llm.Configure(settings.SwapBase, settings.Key);
                ApplyTheme();
            };
            _ = ModelList.LoadAsync(llm, settings);

            // --tray: nur das Tray-Symbol (Autostart); ohne Tray wäre das Programm unsichtbar, dann doch das Fenster zeigen
            bool trayOnly = hasTray && (d.Args ?? []).Contains("--tray", StringComparer.OrdinalIgnoreCase);
            if (!trayOnly) window.ShowAndFocus();
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Zweiter Programmstart (z. B. Startmenü): Fenster nach vorn holen. Aus einem Fremd-Thread.</summary>
    internal void ShowFromOutside() => Dispatcher.UIThread.Post(() => window?.ShowAndFocus());

    private void ApplyTheme() => RequestedThemeVariant = settings.Theme switch
    {
        AppTheme.Light => ThemeVariant.Light,
        AppTheme.Dark => ThemeVariant.Dark,
        _ => ThemeVariant.Default,
    };

    private void CreateTray()
    {
        var menu = new NativeMenu();
        menu.Add(MenuItem("Öffnen", () => window?.ShowAndFocus()));
        menu.Add(MenuItem("Zwischenablage übersetzen", () => _ = TranslateClipboardAsync()));
        menu.Add(MenuItem("Einstellungen …", OpenSettings));
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(MenuItem("Beenden", Exit));

        using Stream png = AssetLoader.Open(new Uri("avares://Local_KI_Translate.Linux/Assets/local-ki-translate.png"));
        tray = new TrayIcon { Icon = new WindowIcon(png), ToolTipText = "Local KI Translate", Menu = menu, IsVisible = true };
        tray.Clicked += (_, _) => window?.ShowAndFocus();
        TrayIcon.SetIcons(this, new TrayIcons { tray });
    }

    private static NativeMenuItem MenuItem(string text, Action action)
    {
        var item = new NativeMenuItem(text);
        item.Click += (_, _) => action();
        return item;
    }

    private void OpenSettings()
    {
        if (settingsWindow != null)
        {
            if (settingsWindow.WindowState == WindowState.Minimized) settingsWindow.WindowState = WindowState.Normal;
            settingsWindow.Activate();
            return;
        }
        settingsWindow = new SettingsWindow(settings, llm, recognizer.System);
        settingsWindow.Closed += (_, _) => settingsWindow = null;
        settingsWindow.Show();
    }

    private async Task TranslateClipboardAsync()
    {
        if (window == null) return;
        window.ShowAndFocus();
        string text = "";
        try { if (window.Clipboard != null) text = await window.Clipboard.TryGetTextAsync() ?? ""; } catch { }
        if (text.Trim().Length > 0) window.TranslateText(text);
        else if (await window.ClipboardImageAsync() is byte[] png) window.TranslateImage(png);
    }

    private void Exit()
    {
        if (exiting) return;
        exiting = true;
        if (tray != null) tray.IsVisible = false;
        settingsWindow?.Close();
        window?.Close();
        tray?.Dispose();
        llm.Dispose();
        desktop?.Shutdown();
    }
}
