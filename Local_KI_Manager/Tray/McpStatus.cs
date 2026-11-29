using System.Text.Json;

namespace LokalKI.Tray;

internal sealed record McpStand(string Zustand, string Rezept, string? Bereich, string[] Modelle, string[] Loras,
                                string? Stil, string? Figur, string? Groesse, string? Seed,
                                DateTime Start, DateTime? Ende, string? Fehler)
{
    /// <summary>"laeuft" ohne Rückmeldung länger als das höchste Zeitlimit von comfy-mcp: vermutlich abgebrochen.</summary>
    public bool Haengt => Zustand == "laeuft" && DateTime.Now - Start > TimeSpan.FromSeconds(2500);
    public bool Laeuft => Zustand == "laeuft" && !Haengt;
}

/// <summary>Liest comfy-mcp\status.json (schreibt comfy-mcp bei jedem Bild-Rezept).</summary>
internal static class McpStatus
{
    private static readonly DateTime programmStart = DateTime.Now;
    private static DateTime gelesenAm = DateTime.MinValue;
    private static McpStand? letzter;

    /// <summary>Stand aus status.json; Bilder, die vor dem Start des Trays fertig wurden, werden nicht angezeigt.</summary>
    public static McpStand? Lesen()
    {
        McpStand? s = LesenRoh();
        if (s == null || s.Laeuft) return s;
        return (s.Ende ?? s.Start) < programmStart ? null : s;
    }

    private static McpStand? LesenRoh()
    {
        try
        {
            var info = new FileInfo(Pfade.McpStatus);
            if (!info.Exists) return null;
            if (info.LastWriteTimeUtc == gelesenAm) return letzter;

            string text;
            using (var fs = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs))
                text = sr.ReadToEnd();

            using JsonDocument doc = JsonDocument.Parse(text);
            JsonElement e = doc.RootElement;
            letzter = new McpStand(
                Json.Text(e, "zustand") ?? "?",
                Json.Text(e, "rezept") ?? "?",
                Json.Text(e, "bereich"),
                Json.Liste(e, "modell"),
                Json.Liste(e, "loras"),
                Json.Text(e, "stil"),
                Json.Text(e, "figur"),
                Json.Text(e, "groesse"),
                Json.Text(e, "seed"),
                Zeit(Json.Zahl(e, "start")) ?? DateTime.Now,
                Zeit(Json.Zahl(e, "ende")),
                Json.Text(e, "fehler"));
            gelesenAm = info.LastWriteTimeUtc;
            return letzter;
        }
        catch
        {
            return letzter;   // Datei wird gerade geschrieben: alten Stand behalten
        }
    }

    private static DateTime? Zeit(double? unix) =>
        unix is double u ? DateTimeOffset.FromUnixTimeMilliseconds((long)(u * 1000)).LocalDateTime : null;
}
