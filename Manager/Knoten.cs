using System.Diagnostics;

namespace LokalKI.Tray;

/// <summary>
/// Eigene ComfyUI-Knoten: die Dateien liegen in ComfyUI-MCP\custom_nodes (im Repo), in
/// Tools\ComfyUI\ComfyUI\custom_nodes steht nur eine Verknüpfung (Junction, keine Adminrechte nötig).
/// Wird bei jedem Start geprüft – so stimmt die Verknüpfung auch nach dem Verschieben oder Kopieren des LokalKI-Ordners.
/// Ein echter Ordner gleichen Namens (Kopie) wird nicht angefasst, nur gemeldet.
/// </summary>
internal static class Knoten
{
    /// <summary>Gibt Hinweise zurück (leer = alles in Ordnung).</summary>
    public static List<string> Pruefen()
    {
        var hinweise = new List<string>();
        string quelle = Path.Combine(Pfade.Mcp, "custom_nodes");
        string ziel = Path.Combine(Pfade.ComfyUI, "ComfyUI", "custom_nodes");
        if (!Directory.Exists(quelle) || !Directory.Exists(ziel)) return hinweise;

        foreach (string knoten in Directory.GetDirectories(quelle))
        {
            string name = Path.GetFileName(knoten);
            if (name.StartsWith("__", StringComparison.Ordinal)) continue;
            string link = Path.Combine(ziel, name);
            try
            {
                var info = new DirectoryInfo(link);
                if (info.Exists && info.LinkTarget != null)
                {
                    if (string.Equals(Path.GetFullPath(info.LinkTarget).TrimEnd('\\'), knoten.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                        continue;   // stimmt
                    Ausfuehren($"rmdir \"{link}\"");   // zeigt auf den alten Ort: nur die Verknüpfung entfernen
                }
                else if (info.Exists)
                {
                    hinweise.Add($"{name}: in ComfyUI liegt eine Kopie statt einer Verknüpfung – Änderungen in ComfyUI-MCP kommen dort nicht an.");
                    continue;
                }
                Ausfuehren($"mklink /J \"{link}\" \"{knoten}\"");
                if (!Directory.Exists(link)) hinweise.Add($"{name}: Verknüpfung nach ComfyUI konnte nicht angelegt werden.");
            }
            catch (Exception ex)
            {
                hinweise.Add($"{name}: {ex.Message}");
            }
        }
        return hinweise;
    }

    private static void Ausfuehren(string befehl)
    {
        using Process? p = Process.Start(new ProcessStartInfo("cmd.exe", "/c " + befehl)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        });
        p?.WaitForExit(10000);
    }
}
