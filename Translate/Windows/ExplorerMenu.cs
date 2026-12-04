using Microsoft.Win32;

namespace Local_KI_Translate;

/// <summary>
/// Eintrag „Mit Local KI übersetzen“ im Kontextmenü des Explorers für PDF-Dateien (HKCU, keine Adminrechte nötig).
/// Startet das Programm mit „--translate Datei“; läuft es schon, übernimmt die laufende Instanz die Datei.
/// Unter Windows 11 steht der Eintrag unter „Weitere Optionen anzeigen“ (klassisches Kontextmenü).
/// </summary>
internal static class ExplorerMenu
{
    private const string Key = @"Software\Classes\SystemFileAssociations\.pdf\shell\LocalKITranslate";

    private static string Command => $"\"{Environment.ProcessPath}\" --translate \"%1\"";

    public static bool IsEnabled
    {
        get
        {
            try
            {
                using RegistryKey? k = Registry.CurrentUser.OpenSubKey(Key + @"\command");
                return k?.GetValue("") is string;
            }
            catch { return false; }
        }
    }

    public static void Set(bool on)
    {
        if (!on)
        {
            Registry.CurrentUser.DeleteSubKeyTree(Key, false);
            return;
        }
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Key, true))
        {
            k.SetValue("MUIVerb", "Mit Local KI übersetzen", RegistryValueKind.String);
            k.SetValue("Icon", $"\"{Environment.ProcessPath}\",0", RegistryValueKind.String);
            // Mehrere markierte Dateien: Explorer startet das Programm einmal je Datei
            k.SetValue("MultiSelectModel", "Player", RegistryValueKind.String);
        }
        using RegistryKey c = Registry.CurrentUser.CreateSubKey(Key + @"\command", true);
        c.SetValue("", Command, RegistryValueKind.String);
    }

    /// <summary>Programm verschoben/kopiert: vorhandenen Eintrag auf den aktuellen Pfad setzen.</summary>
    public static void UpdatePath()
    {
        try
        {
            using RegistryKey? k = Registry.CurrentUser.OpenSubKey(Key + @"\command", true);
            if (k?.GetValue("") is string old && !string.Equals(old, Command, StringComparison.OrdinalIgnoreCase))
            {
                k.SetValue("", Command, RegistryValueKind.String);
                using RegistryKey? verb = Registry.CurrentUser.OpenSubKey(Key, true);
                verb?.SetValue("Icon", $"\"{Environment.ProcessPath}\",0", RegistryValueKind.String);
            }
        }
        catch { }
    }
}
