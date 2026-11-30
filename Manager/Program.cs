namespace LokalKI.Tray;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // Nur eine Instanz. Ein zweiter Start öffnet das Statusfenster der ersten.
        using var mutex = new Mutex(true, @"Local\Local_KI_Manager", out bool ersteInstanz);
        using var zeigen = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Local_KI_Manager-Zeigen");
        if (!ersteInstanz)
        {
            zeigen.Set();
            return;
        }

        ApplicationConfiguration.Initialize();
        // Erste Einrichtung: Ordner, config.yaml aus der Vorlage, API-Key (vor dem Tray, der den Key liest)
        Einrichtung.OrdnerAnlegen();
        Einrichtung.PfadAuffrischen();
        Einrichtung.ConfigAnlegen();
        try { ConfigDatei.StrataNamenAnpassen(); } catch { }   // „(Strata) …“ vor den Namen
        string? neuerKey = Einrichtung.KeySicherstellen();
        Application.Run(new TrayApp(zeigen, neuerKey));
        GC.KeepAlive(mutex);
    }
}
