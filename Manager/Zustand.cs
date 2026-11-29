namespace LokalKI.Tray;

/// <summary>Momentaufnahme aller Anzeigen, wird alle 1,5 s neu erstellt.</summary>
internal sealed class Zustand
{
    public bool SwapLaeuft;
    public bool SwapStartet;
    public bool KeyFehlt;
    public List<LaufendesModell> Modelle = new();

    public double RamBelegtGb, RamGesamtGb;
    public double? CpuProzent;
    public GpuInfo? Gpu;
    public bool GpuFehlt;

    public bool ComfyGeladen;
    public ComfyStand? Comfy;
    public McpStand? Mcp;

    public bool ComfyFehlt;              // ComfyUI (optional) nicht installiert
    public List<string> Ausgeblendet = new();   // Modelle, die llama-swap wegen fehlender Teile nicht anbietet

    public bool McpDienstLaeuft;        // Bild-MCP als Dauerdienst (Port 9294)
    public bool McpDienstBereit;
    public string? McpDienstFehler;

    public TextLive? TextLive;          // Anfrage läuft gerade
    public TextLetzte? TextLetzte;      // zuletzt abgeschlossene Anfrage
    public bool TokenNichtVerfuegbar;

    public IReadOnlyList<VersionsZeile> Versionen = Array.Empty<VersionsZeile>();
    public Werkzeug? UpdateLaeuft;
    public string? UpdateText;
    public DateTime VersionenGeprueft;

    public DateTime Zeit = DateTime.Now;
    public Led Led;

    public LaufendesModell? ComfyModell => Modelle.FirstOrDefault(m => m.Id == "comfyui_auto");

    public Led BestimmeLed()
    {
        if (UpdateLaeuft != null) return Led.Gelb;
        if (!SwapLaeuft) return SwapStartet ? Led.Gelb : Led.Rot;
        if (Modelle.Any(m => m.Wechselt)) return Led.Gelb;
        if (Comfy is { Rechnet: true } || Comfy is { Wartend: > 0 } || Mcp is { Laeuft: true }) return Led.Blau;
        return Led.Gruen;
    }

    public string Kurztext()
    {
        string t;
        if (UpdateLaeuft != null) t = "Update: " + (UpdateText ?? "läuft …");
        else if (!SwapLaeuft) t = SwapStartet ? "startet …" : "aus";
        else if (Modelle.FirstOrDefault(m => m.Wechselt) is LaufendesModell w) t = $"{w.Anzeigename} {w.StatusText}";
        else if (Comfy is { Rechnet: true } c)
        {
            string rezept = Mcp is { Laeuft: true } ? Mcp.Rezept + " " : "";
            t = c.Schritt is int sx && c.Max is int mx ? $"Bild {rezept}{sx}/{mx}" : $"Bild {rezept}wird berechnet";
        }
        else if (Mcp is { Laeuft: true }) t = $"Bild {Mcp.Rezept} wird vorbereitet";
        else if (TextLive is TextLive l)
            t = l.Phase == "Antwort"
                ? $"{l.Modell} schreibt" + (l.TokS is double ts ? $" ({ts:0.0} Token/s)" : "")
                : $"{l.Modell} liest den Prompt";
        else if (Modelle.Count == 0) t = "bereit, kein Modell geladen";
        else t = "bereit: " + string.Join(", ", Modelle.Select(m => m.Anzeigename));
        t = "Local KI Manager – " + t;
        return t.Length > 120 ? t[..117] + "…" : t;
    }
}

internal static class Zeitangabe
{
    public static string Dauer(TimeSpan d) =>
        d.TotalHours >= 1 ? $"{(int)d.TotalHours}:{d.Minutes:00}:{d.Seconds:00}" : $"{(int)d.TotalMinutes}:{d.Seconds:00}";

    public static string Vor(DateTime t)
    {
        TimeSpan d = DateTime.Now - t;
        if (d.TotalSeconds < 60) return $"vor {Math.Max(0, (int)d.TotalSeconds)} s";
        if (d.TotalMinutes < 60) return $"vor {(int)d.TotalMinutes} min";
        if (d.TotalHours < 24) return $"vor {(int)d.TotalHours} h";
        return t.ToString("dd.MM. HH:mm");
    }
}
