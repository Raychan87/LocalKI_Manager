namespace LokalKI.Tray;

/// <summary>Alle Pfade relativ zum LokalKI-Ordner. Die exe liegt in LokalKI\Local_KI_Manager.</summary>
internal static class Pfade
{
    public static readonly string ExeOrdner = AppContext.BaseDirectory.TrimEnd('\\', '/');
    public static readonly string Root = FindeRoot();

    public static string SwapOrdner => Path.Combine(Root, "llama-swap");
    public static string StartOrdner => Path.Combine(Root, "Local_KI_Manager");
    public static string McpStatus => Path.Combine(Root, "comfy-mcp", "status.json");
    public static string ExePfad => Environment.ProcessPath ?? Application.ExecutablePath;

    private static string FindeRoot()
    {
        // Nach oben suchen, bis llama-swap und Local_KI_Manager nebeneinander liegen (klappt auch beim Debuggen aus bin\...).
        var d = new DirectoryInfo(ExeOrdner);
        while (d != null)
        {
            if (Directory.Exists(Path.Combine(d.FullName, "llama-swap")) && Directory.Exists(Path.Combine(d.FullName, "Local_KI_Manager")))
                return d.FullName;
            d = d.Parent;
        }
        return Path.GetDirectoryName(ExeOrdner) ?? ExeOrdner;
    }
}
