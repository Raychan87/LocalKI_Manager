using Microsoft.Win32;

namespace LokalKI.Tray;

/// <summary>Autostart über HKCU\...\Run (keine Adminrechte nötig).</summary>
internal static class Autostart
{
    private const string Schluessel = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "Local_KI_Manager";
    private const string AlterName = "LokalKI-Tray";   // vor der Umbenennung

    private static string Befehl => $"\"{Pfade.ExePfad}\"";

    public static bool Aktiv
    {
        get
        {
            try
            {
                using RegistryKey? k = Registry.CurrentUser.OpenSubKey(Schluessel);
                return string.Equals(k?.GetValue(Name) as string, Befehl, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }
    }

    /// <summary>Einmalig nach der Umbenennung: alten Autostart-Eintrag und alte Desktop-Verknüpfung ersetzen.</summary>
    public static void Umziehen()
    {
        try
        {
            using RegistryKey? k = Registry.CurrentUser.OpenSubKey(Schluessel, true);
            if (k?.GetValue(AlterName) != null)
            {
                k.DeleteValue(AlterName, false);
                k.SetValue(Name, Befehl, RegistryValueKind.String);
            }
            // Ordner umgezogen (z. B. _start -> Local_KI_Manager): vorhandenen Eintrag auf den neuen Pfad setzen
            else if (k?.GetValue(Name) is string alterBefehl && !string.Equals(alterBefehl, Befehl, StringComparison.OrdinalIgnoreCase))
            {
                k.SetValue(Name, Befehl, RegistryValueKind.String);
            }
        }
        catch { }
        try
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string alt = Path.Combine(desktop, "LokalKI.lnk");
            if (File.Exists(alt))
            {
                DesktopVerknuepfung();
                File.Delete(alt);
            }
            // vorhandene Verknüpfung nach einem Umzug neu schreiben, damit sie auf die aktuelle exe zeigt
            else if (File.Exists(Path.Combine(desktop, "Local KI Manager.lnk")))
            {
                DesktopVerknuepfung();
            }
        }
        catch { }
    }

    public static void Setzen(bool an)
    {
        using RegistryKey k = Registry.CurrentUser.CreateSubKey(Schluessel, true);
        if (an) k.SetValue(Name, Befehl, RegistryValueKind.String);
        else k.DeleteValue(Name, false);
    }

    /// <summary>Verknüpfung "Local KI Manager.lnk" auf dem Desktop.</summary>
    public static void DesktopVerknuepfung()
    {
        string ziel = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Local KI Manager.lnk");
        Type t = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("WScript.Shell fehlt");
        dynamic shell = Activator.CreateInstance(t) ?? throw new InvalidOperationException("WScript.Shell fehlt");
        dynamic lnk = shell.CreateShortcut(ziel);
        lnk.TargetPath = Pfade.ExePfad;
        lnk.WorkingDirectory = Pfade.StartOrdner;
        lnk.IconLocation = Pfade.ExePfad + ",0";
        lnk.Description = "Local KI Manager im Infobereich (Tray)";
        lnk.Save();
    }
}
