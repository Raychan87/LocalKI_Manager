using Avalonia;

namespace Local_KI_Translate;

internal static class Program
{
    /// <summary>--tray: nur das Tray-Symbol, kein Fenster (Autostart).</summary>
    [STAThread]
    public static int Main(string[] args)
    {
        // Nur eine Instanz: ein zweiter Start (z. B. aus dem Startmenü) holt das Fenster der laufenden nach vorn
        if (SingleInstance.NotifyRunning()) return 0;

        Settings.KeyProtector = new FileKeyProtector();
        using var instance = new SingleInstance();
        instance.Listen(() => (Application.Current as App)?.ShowFromOutside());
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>Auch vom Avalonia-Designer benutzt.</summary>
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
}
