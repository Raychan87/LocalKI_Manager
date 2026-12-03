using System.Diagnostics;
using System.Net.Sockets;

namespace Local_KI_Translate;

/// <summary>
/// API-Key unter Linux: steht unverändert in settings.json. Die Datei ist nur für den eigenen Benutzer lesbar
/// (Rechte 600, Ordner 700 – siehe <see cref="Settings.Save"/>), wie z. B. die Schlüssel in ~/.ssh.
/// </summary>
internal sealed class FileKeyProtector : IKeyProtector
{
    public string Protect(string key) => key;
    public string Unprotect(string stored) => stored;
}

/// <summary>Kann der Desktop ein Tray-Symbol zeigen? (StatusNotifier über D-Bus, wie es Avalonia unter Linux nutzt)</summary>
internal static class TraySupport
{
    /// <summary>
    /// Fragt den Sitzungsbus, ob ein StatusNotifierWatcher läuft (KDE, Ubuntu-GNOME mit AppIndicator, XFCE, Cinnamon …).
    /// Ohne dbus-send und gdbus oder bei einem Fehler: kein Tray (Schließen beendet dann das Programm).
    /// </summary>
    public static bool IsAvailable()
    {
        if (OperatingSystem.IsWindows()) return true;   // nur zum Ausprobieren der Oberfläche unter Windows
        string? reply =
            Run("dbus-send", "--session", "--print-reply", "--dest=org.freedesktop.DBus", "/org/freedesktop/DBus",
                "org.freedesktop.DBus.NameHasOwner", "string:org.kde.StatusNotifierWatcher")
            ?? Run("gdbus", "call", "--session", "--dest", "org.freedesktop.DBus", "--object-path", "/org/freedesktop/DBus",
                "--method", "org.freedesktop.DBus.NameHasOwner", "org.kde.StatusNotifierWatcher");
        return reply != null && reply.Contains("true", StringComparison.Ordinal);
    }

    /// <summary>Programm starten und die Ausgabe holen; null, wenn es fehlt, scheitert oder länger als 3 s braucht.</summary>
    private static string? Run(string file, params string[] args)
    {
        try
        {
            var info = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (string a in args) info.ArgumentList.Add(a);
            using Process? p = Process.Start(info);
            if (p == null) return null;
            Task<string> output = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(3000)) { try { p.Kill(); } catch { } return null; }
            return p.ExitCode == 0 ? output.Result : null;
        }
        catch { return null; }
    }
}

/// <summary>
/// Nur eine Instanz: Die erste lauscht auf einem Unix-Socket im Laufzeitordner des Benutzers ($XDG_RUNTIME_DIR);
/// ein zweiter Start meldet sich dort und beendet sich, die erste holt ihr Fenster nach vorn.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private Socket? listener;

    private static string SocketPath =>
        Path.Combine(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } dir ? dir : Path.GetTempPath(),
            $"local-ki-translate-{Environment.UserName}.sock");

    /// <summary>true: eine Instanz läuft schon und wurde benachrichtigt.</summary>
    public static bool NotifyRunning()
    {
        try
        {
            using var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            s.Connect(new UnixDomainSocketEndPoint(SocketPath));
            s.Send("show"u8);
            return true;
        }
        catch { return false; }
    }

    /// <summary>Auf weitere Starts lauschen; <paramref name="onShow"/> läuft in einem Fremd-Thread.</summary>
    public void Listen(Action onShow)
    {
        try
        {
            File.Delete(SocketPath);   // Rest eines abgestürzten Laufs
            listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            listener.Bind(new UnixDomainSocketEndPoint(SocketPath));
            listener.Listen(4);
        }
        catch { listener = null; return; }   // ohne Socket läuft das Programm trotzdem, nur ohne „nach vorn holen“

        Socket l = listener;
        _ = Task.Run(async () =>
        {
            while (true)
            {
                try
                {
                    using Socket client = await l.AcceptAsync();
                    onShow();
                }
                catch (ObjectDisposedException) { return; }
                catch { }
            }
        });
    }

    public void Dispose()
    {
        if (listener == null) return;
        listener.Dispose();
        try { File.Delete(SocketPath); } catch { }
    }
}
