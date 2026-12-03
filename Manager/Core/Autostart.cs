using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;

namespace Local_KI_Manager;

/// <summary>
/// Autostart. Windows: über HKCU\...\Run (keine Adminrechte nötig).
/// Linux: Datei ~/.config/autostart/local-ki-manager.desktop (gilt für GNOME, KDE, XFCE, Cinnamon usw.).
/// </summary>
internal static class Autostart
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "Local_KI_Manager";
    private const string OldName = "LokalKI-Tray";   // vor der Umbenennung

    private static string Command => $"\"{Paths.ExePath}\"";

    public static bool Active
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return LinuxActive;
            try
            {
                using RegistryKey? k = Registry.CurrentUser.OpenSubKey(Key);
                return string.Equals(k?.GetValue(Name) as string, Command, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }
    }

    /// <summary>Einmalig nach der Umbenennung: alten Autostart-Eintrag und alte Desktop-Verknüpfung ersetzen.</summary>
    [SupportedOSPlatform("windows")]
    public static void Relocate()
    {
        try
        {
            using RegistryKey? k = Registry.CurrentUser.OpenSubKey(Key, true);
            if (k?.GetValue(OldName) != null)
            {
                k.DeleteValue(OldName, false);
                k.SetValue(Name, Command, RegistryValueKind.String);
            }
            // Ordner umgezogen oder kopiert: vorhandenen Eintrag auf den neuen Pfad setzen
            else if (k?.GetValue(Name) is string oldCommand && !string.Equals(oldCommand, Command, StringComparison.OrdinalIgnoreCase))
            {
                k.SetValue(Name, Command, RegistryValueKind.String);
            }
        }
        catch { }
        try
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string old = Path.Combine(desktop, "LokalKI.lnk");
            if (File.Exists(old))
            {
                DesktopShortcut();
                File.Delete(old);
            }
            // vorhandene Verknüpfung nach einem Umzug neu schreiben, damit sie auf die aktuelle exe zeigt
            else if (File.Exists(Path.Combine(desktop, "Local KI Manager.lnk")))
            {
                DesktopShortcut();
            }
        }
        catch { }
    }

    public static void Set(bool on)
    {
        if (!OperatingSystem.IsWindows()) { LinuxSet(on); return; }
        using RegistryKey k = Registry.CurrentUser.CreateSubKey(Key, true);
        if (on) k.SetValue(Name, Command, RegistryValueKind.String);
        else k.DeleteValue(Name, false);
    }

    /// <summary>Verknüpfung "Local KI Manager.lnk" auf dem Desktop.</summary>
    [SupportedOSPlatform("windows")]
    public static void DesktopShortcut()
    {
        string target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Local KI Manager.lnk");
        Type t = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("WScript.Shell fehlt");
        dynamic shell = Activator.CreateInstance(t) ?? throw new InvalidOperationException("WScript.Shell fehlt");
        dynamic lnk = shell.CreateShortcut(target);
        lnk.TargetPath = Paths.ExePath;
        lnk.WorkingDirectory = Paths.Root;
        lnk.IconLocation = Paths.ExePath + ",0";
        lnk.Description = "Local KI Manager im Infobereich (Tray)";
        lnk.Save();
    }

    // ------------------------------------------------------------------ Linux

    private static string LinuxFile => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is string x && x.Length > 0
            ? x : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"),
        "autostart", "local-ki-manager.desktop");

    /// <summary>Befehl zum Starten: der Befehl aus dem Paket, sonst dieses Programm.</summary>
    private static string LinuxCommand => File.Exists("/usr/bin/local-ki-manager") ? "/usr/bin/local-ki-manager" : Paths.ExePath;

    private static bool LinuxActive
    {
        get
        {
            try
            {
                return File.Exists(LinuxFile)
                       && !File.ReadLines(LinuxFile).Any(l => l.Trim().Equals("Hidden=true", StringComparison.OrdinalIgnoreCase));
            }
            catch { return false; }
        }
    }

    private static void LinuxSet(bool on)
    {
        if (!on)
        {
            if (File.Exists(LinuxFile)) File.Delete(LinuxFile);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(LinuxFile)!);
        string exec = LinuxCommand.Contains(' ') ? $"\"{LinuxCommand}\"" : LinuxCommand;
        File.WriteAllText(LinuxFile,
            "[Desktop Entry]\n" +
            "Type=Application\n" +
            "Name=Local KI Manager\n" +
            "Comment=Lokale KI im Infobereich (Tray)\n" +
            $"Exec={exec}\n" +
            "Icon=local-ki-manager\n" +
            "Terminal=false\n" +
            "X-GNOME-Autostart-enabled=true\n", new UTF8Encoding(false));
    }
}
