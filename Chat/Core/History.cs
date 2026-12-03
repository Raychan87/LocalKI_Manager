using System.Text.Json;
using System.Text.Json.Serialization;

namespace Local_KI_Chat;

internal sealed class Attachment
{
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "file";          // image | text | file
    public string? RelativePath { get; set; }           // relativ zum Datenordner
    public string? Upload { get; set; }                 // upload:… beim Bild-MCP (für Bild-Werkzeuge)
    public string? Mime { get; set; }
}

internal sealed class ToolCall
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Arguments { get; set; } = "{}";
}

internal sealed class Stats
{
    public double? TokPerSec { get; set; }
    public double? PromptTokPerSec { get; set; }
    public int? TokensOut { get; set; }
    public int? TokensIn { get; set; }
    public double Seconds { get; set; }
    public string? Model { get; set; }
}

internal sealed class ChatImage
{
    public string RelativePath { get; set; } = "";      // Vorschau, relativ zum Datenordner (chats/<id>/…)
    public string? Original { get; set; }               // Download-Adresse beim Bild-MCP (volle Größe)
}

internal sealed class Message
{
    public string Role { get; set; } = "user";          // user | assistant | tool
    public string Text { get; set; } = "";
    public string? Thinking { get; set; }
    public double? ThinkingSeconds { get; set; }
    public List<Attachment> Attachments { get; set; } = new();
    public List<ToolCall> ToolCalls { get; set; } = new();
    public string? ToolCallId { get; set; }             // tool: Antwort auf diesen Aufruf
    public string? ToolName { get; set; }
    public List<ChatImage> Images { get; set; } = new();
    public Stats? Stats { get; set; }
    public bool Error { get; set; }
}

internal sealed class Conversation
{
    public string Id { get; set; } = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6];
    public string Title { get; set; } = "Neuer Chat";
    public DateTime Created { get; set; } = DateTime.Now;
    public DateTime Modified { get; set; } = DateTime.Now;
    public string? Model { get; set; }
    public List<Message> Messages { get; set; } = new();
}

/// <summary>Unterhaltungen in %APPDATA%\Local_KI_Chat\chats\&lt;id&gt;.json, Bilder/Anhänge in chats\&lt;id&gt;\.</summary>
internal static class History
{
    public static string ChatsFolder => Path.Combine(Settings.DataFolder, "chats");
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static string FilesFolder(string id) => Path.Combine(ChatsFolder, id);

    public static List<(string Id, string Title, DateTime Modified)> List()
    {
        var list = new List<(string, string, DateTime)>();
        if (!Directory.Exists(ChatsFolder)) return list;
        foreach (string f in Directory.GetFiles(ChatsFolder, "*.json"))
        {
            try
            {
                using JsonDocument d = JsonDocument.Parse(File.ReadAllText(f));
                list.Add((Path.GetFileNameWithoutExtension(f),
                          d.RootElement.TryGetProperty("Title", out JsonElement t) ? t.GetString() ?? "?" : "?",
                          d.RootElement.TryGetProperty("Modified", out JsonElement m) && m.TryGetDateTime(out DateTime z) ? z : File.GetLastWriteTime(f)));
            }
            catch { }
        }
        return list.OrderByDescending(x => x.Item3).ToList();
    }

    public static Conversation? Load(string id)
    {
        try { return JsonSerializer.Deserialize<Conversation>(File.ReadAllText(Path.Combine(ChatsFolder, id + ".json"))); }
        catch { return null; }
    }

    public static void Save(Conversation c)
    {
        Directory.CreateDirectory(ChatsFolder);
        c.Modified = DateTime.Now;
        string target = Path.Combine(ChatsFolder, c.Id + ".json");
        File.WriteAllText(target + ".tmp", JsonSerializer.Serialize(c, Options));
        File.Move(target + ".tmp", target, true);
    }

    public static void Delete(string id)
    {
        if (id.Contains('/') || id.Contains('\\') || id.Contains("..")) return;
        try { File.Delete(Path.Combine(ChatsFolder, id + ".json")); } catch { }
        try { if (Directory.Exists(FilesFolder(id))) Directory.Delete(FilesFolder(id), true); } catch { }
    }
}
