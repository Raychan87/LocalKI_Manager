using System.Runtime.InteropServices;

namespace LokalKI.Chat;

internal static class Program
{
    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int prozess);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [STAThread]
    private static void Main(string[] args)
    {
        // --daten <Ordner>: eigener Datenordner (Verläufe, Einstellungen, Oberfläche) – z. B. für Tests oder Bildschirmfotos
        int i = Array.IndexOf(args, "--daten");
        bool eigeneDaten = i >= 0 && i + 1 < args.Length;
        if (eigeneDaten)
        {
            Einstellungen.Ordner = Path.GetFullPath(args[i + 1]);
            Einstellungen.LokalOrdner = Path.Combine(Einstellungen.Ordner, "_lokal");
        }

        // Nur eine Instanz je Datenordner: ein zweiter Start holt das offene Fenster nach vorn
        string name = @"Local\Local_KI_Chat" + (eigeneDaten ? "-" + (uint)Einstellungen.Ordner.ToLowerInvariant().GetHashCode() : "");
        using var mutex = new Mutex(true, name, out bool erste);
        using var zeigen = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-Zeigen");
        if (!erste)
        {
            AllowSetForegroundWindow(-1);   // ASFW_ANY: die laufende Instanz darf sich nach vorn holen
            zeigen.Set();
            return;
        }

        ApplicationConfiguration.Initialize();
        var fenster = new HauptFenster();
        RegisteredWaitHandle warten = ThreadPool.RegisterWaitForSingleObject(zeigen, (_, _) =>
        {
            if (fenster.IsDisposed || !fenster.IsHandleCreated) return;
            fenster.BeginInvoke(() =>
            {
                if (fenster.WindowState == FormWindowState.Minimized) fenster.WindowState = FormWindowState.Normal;
                fenster.Show();
                fenster.Activate();
                SetForegroundWindow(fenster.Handle);
            });
        }, null, Timeout.Infinite, false);
        Application.Run(fenster);
        warten.Unregister(null);
        GC.KeepAlive(mutex);
    }
}
