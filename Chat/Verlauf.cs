using System.Text.Json;
using System.Text.Json.Serialization;

namespace LokalKI.Chat;

internal sealed class Anhang
{
    public string Name { get; set; } = "";
    public string Art { get; set; } = "datei";          // bild | text | datei
    public string? Datei { get; set; }                  // relativ zum Chat-Ordner
    public string? Upload { get; set; }                 // upload:… beim Bild-MCP (für Bild-Werkzeuge)
    public string? Mime { get; set; }
}

internal sealed class WerkzeugAufruf
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Argumente { get; set; } = "{}";
}

internal sealed class Statistik
{
    public double? TokS { get; set; }
    public double? PromptTokS { get; set; }
    public int? TokenAus { get; set; }
    public int? TokenEin { get; set; }
    public double Sekunden { get; set; }
    public string? Modell { get; set; }
}

internal sealed class Bild
{
    public string Datei { get; set; } = "";             // Vorschau, relativ zum Datenordner (chats/<id>/…)
    public string? Original { get; set; }               // Download-Adresse beim Bild-MCP (volle Größe)
}

internal sealed class Nachricht
{
    public string Rolle { get; set; } = "user";         // user | assistant | tool
    public string Text { get; set; } = "";
    public string? Denken { get; set; }
    public double? DenkSekunden { get; set; }
    public List<Anhang> Anhaenge { get; set; } = new();
    public List<WerkzeugAufruf> Aufrufe { get; set; } = new();
    public string? AufrufId { get; set; }               // tool: Antwort auf diesen Aufruf
    public string? WerkzeugName { get; set; }
    public List<Bild> Bilder { get; set; } = new();
    public Statistik? Statistik { get; set; }
    public bool Fehler { get; set; }
}

internal sealed class ChatVerlauf
{
    public string Id { get; set; } = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6];
    public string Titel { get; set; } = "Neuer Chat";
    public DateTime Erstellt { get; set; } = DateTime.Now;
    public DateTime Geaendert { get; set; } = DateTime.Now;
    public string? Modell { get; set; }
    public List<Nachricht> Nachrichten { get; set; } = new();
}

/// <summary>Unterhaltungen in %APPDATA%\Local_KI_Chat\chats\&lt;id&gt;.json, Bilder/Anhänge in chats\&lt;id&gt;\.</summary>
internal static class Verlauf
{
    public static string ChatOrdner => Path.Combine(Einstellungen.Ordner, "chats");
    private static readonly JsonSerializerOptions Optionen = new() { WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static string DateiOrdner(string id) => Path.Combine(ChatOrdner, id);

    public static List<(string Id, string Titel, DateTime Geaendert)> Liste()
    {
        var liste = new List<(string, string, DateTime)>();
        if (!Directory.Exists(ChatOrdner)) return liste;
        foreach (string f in Directory.GetFiles(ChatOrdner, "*.json"))
        {
            try
            {
                using JsonDocument d = JsonDocument.Parse(File.ReadAllText(f));
                liste.Add((Path.GetFileNameWithoutExtension(f),
                           d.RootElement.TryGetProperty("Titel", out JsonElement t) ? t.GetString() ?? "?" : "?",
                           d.RootElement.TryGetProperty("Geaendert", out JsonElement g) && g.TryGetDateTime(out DateTime z) ? z : File.GetLastWriteTime(f)));
            }
            catch { }
        }
        return liste.OrderByDescending(x => x.Item3).ToList();
    }

    public static ChatVerlauf? Laden(string id)
    {
        try { return JsonSerializer.Deserialize<ChatVerlauf>(File.ReadAllText(Path.Combine(ChatOrdner, id + ".json"))); }
        catch { return null; }
    }

    public static void Speichern(ChatVerlauf c)
    {
        Directory.CreateDirectory(ChatOrdner);
        c.Geaendert = DateTime.Now;
        string ziel = Path.Combine(ChatOrdner, c.Id + ".json");
        File.WriteAllText(ziel + ".tmp", JsonSerializer.Serialize(c, Optionen));
        File.Move(ziel + ".tmp", ziel, true);
    }

    public static void Loeschen(string id)
    {
        if (id.Contains('/') || id.Contains('\\') || id.Contains("..")) return;
        try { File.Delete(Path.Combine(ChatOrdner, id + ".json")); } catch { }
        try { if (Directory.Exists(DateiOrdner(id))) Directory.Delete(DateiOrdner(id), true); } catch { }
    }
}
