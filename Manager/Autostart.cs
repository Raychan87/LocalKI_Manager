using Microsoft.Win32;

namespace Local_KI_Manager;

/// <summary>Autostart über HKCU\...\Run (keine Adminrechte nötig).</summary>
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
            try
            {
                using RegistryKey? k = Registry.CurrentUser.OpenSubKey(Key);
                return string.Equals(k?.GetValue(Name) as string, Command, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }
    }

    /// <summary>Einmalig nach der Umbenennung: alten Autostart-Eintrag und alte Desktop-Verknüpfung ersetzen.</summary>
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
        using RegistryKey k = Registry.CurrentUser.CreateSubKey(Key, true);
        if (on) k.SetValue(Name, Command, RegistryValueKind.String);
        else k.DeleteValue(Name, false);
    }

    /// <summary>Verknüpfung "Local KI Manager.lnk" auf dem Desktop.</summary>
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
}
