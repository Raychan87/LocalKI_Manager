using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Local_KI_Chat;

/// <summary>
/// Einstellungen in %APPDATA%\Local_KI_Chat\settings.json. Der API-Key liegt dort nur mit Windows-DPAPI
/// verschlüsselt (lesbar nur für diesen Windows-Benutzer); ohne gespeicherten Key gilt LLAMA_SWAP_KEY.
/// </summary>
internal sealed class Settings
{
    /// <summary>Datenordner (Einstellungen, Verläufe, Bilder); mit --data &lt;Ordner&gt; abweichend (z. B. Demo/Test).</summary>
    public static string Folder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Local_KI_Chat");

    /// <summary>Ordner für Oberfläche und WebView2-Cache; bei --data darin, sonst %LOCALAPPDATA%\Local_KI_Chat.</summary>
    public static string LocalFolder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Local_KI_Chat");
    private static string FilePath => Path.Combine(Folder, "settings.json");

    public const string DefaultSystemPrompt =
        "Du bist ein hilfreicher Assistent und läufst lokal auf dem PC des Nutzers. Antworte in der Sprache des Nutzers (meist Deutsch), " +
        "klar und gut gegliedert mit Markdown (Überschriften, Listen, Tabellen, Codeblöcke mit Sprache). Diagramme als ```mermaid-Codeblock. " +
        "Für aktuelle Fakten, Nachrichten oder wenn du unsicher bist: das Werkzeug web_search nutzen und danach wichtige Treffer mit " +
        "web_read öffnen; nenne die Quellen als Links. Bilder erzeugst oder bearbeitest du mit den image_-Werkzeugen – sie erscheinen " +
        "automatisch im Chat, beschreibe sie danach nur kurz (Rezept, Modell, Seed). Angehängte Bilder haben einen Wert upload:…, den du " +
        "bei Bild-Werkzeugen als Parameter image angibst.";

    public string Server { get; set; } = "127.0.0.1";
    public int SwapPort { get; set; } = 9292;
    public int McpPort { get; set; } = 9294;
    public string? EncryptedKey { get; set; }
    public string SystemPrompt { get; set; } = DefaultSystemPrompt;
    public string? LastModel { get; set; }
    public bool ImageToolsEnabled { get; set; } = true;
    public bool WebToolsEnabled { get; set; } = true;
    public int WindowWidth { get; set; } = 1200;
    public int WindowHeight { get; set; } = 820;

    [JsonIgnore]
    public string Key
    {
        get
        {
            if (EncryptedKey != null)
            {
                try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(EncryptedKey), null, DataProtectionScope.CurrentUser)); }
                catch { }
            }
            return (Environment.GetEnvironmentVariable("LLAMA_SWAP_KEY")
                    ?? Environment.GetEnvironmentVariable("LLAMA_SWAP_KEY", EnvironmentVariableTarget.User) ?? "").Trim();
        }
        set
        {
            EncryptedKey = string.IsNullOrWhiteSpace(value) ? null
                : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value.Trim()), null, DataProtectionScope.CurrentUser));
        }
    }

    [JsonIgnore] public string SwapBase => $"http://{Server}:{SwapPort}";
    [JsonIgnore] public string McpBase => $"http://{Server}:{McpPort}";

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new();
        }
        catch { }
        return new Settings();
    }

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Options));
    }
}
