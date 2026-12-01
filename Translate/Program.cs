using System.Runtime.InteropServices;

namespace LokalKI.Translate;

internal static class Program
{
    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int prozess);

    /// <summary>--tray: nur das Tray-Symbol, kein Fenster (Autostart).</summary>
    [STAThread]
    private static void Main(string[] args)
    {
        // Nur eine Instanz: ein zweiter Start (z. B. Knopf „Translate“ im Manager) holt das Fenster nach vorn
        const string name = @"Local\Local_KI_Translate";
        using var mutex = new Mutex(true, name, out bool erste);
        using var zeigen = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-Zeigen");
        if (!erste)
        {
            AllowSetForegroundWindow(-1);   // ASFW_ANY: die laufende Instanz darf sich nach vorn holen
            zeigen.Set();
            return;
        }

        ApplicationConfiguration.Initialize();
        using var app = new TrayApp(nurTray: args.Contains("--tray", StringComparer.OrdinalIgnoreCase));
        RegisteredWaitHandle warten = ThreadPool.RegisterWaitForSingleObject(zeigen, (_, _) => app.VonAussenZeigen(), null, Timeout.Infinite, false);
        Application.Run(app);
        warten.Unregister(null);
        GC.KeepAlive(mutex);
    }
}
