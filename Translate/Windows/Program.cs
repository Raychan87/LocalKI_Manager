using System.Runtime.InteropServices;

namespace Local_KI_Translate;

internal static class Program
{
    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    /// <summary>--tray: nur das Tray-Symbol, kein Fenster (Autostart).</summary>
    [STAThread]
    private static void Main(string[] args)
    {
        // Nur eine Instanz: ein zweiter Start (z. B. Knopf „Translate“ im Manager) holt das Fenster nach vorn
        const string name = @"Local\Local_KI_Translate";
        using var mutex = new Mutex(true, name, out bool first);
        using var showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-Show");
        if (!first)
        {
            AllowSetForegroundWindow(-1);   // ASFW_ANY: die laufende Instanz darf sich nach vorn holen
            showSignal.Set();
            return;
        }

        Settings.KeyProtector = new DpapiKeyProtector();
        ApplicationConfiguration.Initialize();
        using var app = new TrayApp(trayOnly: args.Contains("--tray", StringComparer.OrdinalIgnoreCase));
        RegisteredWaitHandle wait = ThreadPool.RegisterWaitForSingleObject(showSignal, (_, _) => app.ShowFromOutside(), null, Timeout.Infinite, false);
        Application.Run(app);
        wait.Unregister(null);
        GC.KeepAlive(mutex);
    }
}
