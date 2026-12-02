using System.Runtime.InteropServices;

namespace Local_KI_Chat;

internal static class Program
{
    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [STAThread]
    private static void Main(string[] args)
    {
        // --data <Ordner>: eigener Datenordner (Verläufe, Einstellungen, Oberfläche) – z. B. für Tests oder Bildschirmfotos
        int i = Array.IndexOf(args, "--data");
        bool customData = i >= 0 && i + 1 < args.Length;
        if (customData)
        {
            Settings.Folder = Path.GetFullPath(args[i + 1]);
            Settings.LocalFolder = Path.Combine(Settings.Folder, "_local");
        }

        // Nur eine Instanz je Datenordner: ein zweiter Start holt das offene Fenster nach vorn
        string name = @"Local\Local_KI_Chat" + (customData ? "-" + (uint)Settings.Folder.ToLowerInvariant().GetHashCode() : "");
        using var mutex = new Mutex(true, name, out bool first);
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-Show");
        if (!first)
        {
            AllowSetForegroundWindow(-1);   // ASFW_ANY: die laufende Instanz darf sich nach vorn holen
            show.Set();
            return;
        }

        ApplicationConfiguration.Initialize();
        var window = new MainWindow();
        RegisteredWaitHandle wait = ThreadPool.RegisterWaitForSingleObject(show, (_, _) =>
        {
            if (window.IsDisposed || !window.IsHandleCreated) return;
            window.BeginInvoke(() =>
            {
                if (window.WindowState == FormWindowState.Minimized) window.WindowState = FormWindowState.Normal;
                window.Show();
                window.Activate();
                SetForegroundWindow(window.Handle);
            });
        }, null, Timeout.Infinite, false);
        Application.Run(window);
        wait.Unregister(null);
        GC.KeepAlive(mutex);
    }
}
