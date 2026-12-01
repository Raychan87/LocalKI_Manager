using Microsoft.Win32;

namespace LokalKI.Translate;

/// <summary>Autostart über HKCU\...\Run (keine Adminrechte nötig); startet nur im Tray (--tray).</summary>
internal static class Autostart
{
    private const string Schluessel = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "Local_KI_Translate";

    private static string Befehl => $"\"{Environment.ProcessPath}\" --tray";

    public static bool Aktiv
    {
        get
        {
            try
            {
                using RegistryKey? k = Registry.CurrentUser.OpenSubKey(Schluessel);
                return k?.GetValue(Name) is string;
            }
            catch { return false; }
        }
    }

    public static void Setzen(bool an)
    {
        using RegistryKey k = Registry.CurrentUser.CreateSubKey(Schluessel, true);
        if (an) k.SetValue(Name, Befehl, RegistryValueKind.String);
        else k.DeleteValue(Name, false);
    }

    /// <summary>Programm verschoben/kopiert: vorhandenen Eintrag auf den aktuellen Pfad setzen.</summary>
    public static void PfadNachziehen()
    {
        try
        {
            using RegistryKey? k = Registry.CurrentUser.OpenSubKey(Schluessel, true);
            if (k?.GetValue(Name) is string alt && !string.Equals(alt, Befehl, StringComparison.OrdinalIgnoreCase))
                k.SetValue(Name, Befehl, RegistryValueKind.String);
        }
        catch { }
    }
}
