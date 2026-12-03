namespace Local_KI_Manager;

/// <summary>
/// Alle Pfade relativ zum LokalKI-Ordner (Local_KI_Manager.exe liegt direkt darin). Der Ordner darf überall liegen
/// und kopiert werden – nur Strata ist fest installiert.
///   Manager\      Quellcode des Managers, Icon            (Projekt)
///   ComfyUI-MCP\  Bild-MCP, Rezepte, Figuren, Knoten       (Projekt)
///   Config\       llama-swap, Strata, VSCode               (Projekt; config.yaml mit Key nicht im Repo)
///   Tools\        llama-swap, llama.cpp, ComfyUI, ffmpeg   (extern, heruntergeladen)
///   Data\         Models, Strata, Images, Logs, Downloads  (nicht im Repo)
/// </summary>
internal static class Paths
{
    public static readonly string ExeFolder = AppContext.BaseDirectory.TrimEnd('\\', '/');
    public static readonly string Root = FindRoot();
    public static string ExePath => Environment.ProcessPath ?? Application.ExecutablePath;

    public static string Manager => Path.Combine(Root, "Manager");
    public static string Mcp => Path.Combine(Root, "ComfyUI-MCP");
    public static string McpStatus => Path.Combine(Mcp, "status.json");

    public static string SwapConfig => Path.Combine(Root, "Config", "llama-swap", "config.yaml");

    public static string SwapFolder => Path.Combine(Root, "Tools", "llama-swap");
    public static string LlamaCpp => Path.Combine(Root, "Tools", "llama.cpp");
    public static string ComfyUI => Path.Combine(Root, "Tools", "ComfyUI");
    public static string Python => Path.Combine(ComfyUI, "python_embeded", "python.exe");

    public static string Logs => Path.Combine(Root, "Data", "Logs");
    public static string Downloads => Path.Combine(Root, "Data", "Downloads");

    /// <summary>Datei in Data\Logs (Ordner wird bei Bedarf angelegt).</summary>
    public static string Log(string file)
    {
        Directory.CreateDirectory(Logs);
        return Path.Combine(Logs, file);
    }

    private static string FindRoot()
    {
        // Nach oben suchen, bis Manager und Config nebeneinander liegen (klappt auch beim Debuggen aus Manager\bin\...).
        var d = new DirectoryInfo(ExeFolder);
        while (d != null)
        {
            if (Directory.Exists(Path.Combine(d.FullName, "Manager")) && Directory.Exists(Path.Combine(d.FullName, "Config")))
                return d.FullName;
            d = d.Parent;
        }
        return ExeFolder;
    }
}
