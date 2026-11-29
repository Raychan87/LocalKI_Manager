using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LokalKI.Chat;

/// <summary>
/// Einstellungen in %APPDATA%\Local_KI_Chat\einstellungen.json. Der API-Key liegt dort nur mit Windows-DPAPI
/// verschlüsselt (lesbar nur für diesen Windows-Benutzer); ohne gespeicherten Key gilt LLAMA_SWAP_KEY.
/// </summary>
internal sealed class Einstellungen
{
    /// <summary>Datenordner (Einstellungen, Verläufe, Bilder); mit --daten &lt;Ordner&gt; abweichend (z. B. Demo/Test).</summary>
    public static string Ordner { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Local_KI_Chat");

    /// <summary>Ordner für Oberfläche und WebView2-Cache; bei --daten darin, sonst %LOCALAPPDATA%\Local_KI_Chat.</summary>
    public static string LokalOrdner { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Local_KI_Chat");
    private static string Datei => Path.Combine(Ordner, "einstellungen.json");

    public const string StandardSystemprompt =
        "Du bist ein hilfreicher Assistent und läufst lokal auf dem PC des Nutzers. Antworte in der Sprache des Nutzers (meist Deutsch), " +
        "klar und gut gegliedert mit Markdown (Überschriften, Listen, Tabellen, Codeblöcke mit Sprache). Diagramme als ```mermaid-Codeblock. " +
        "Für aktuelle Fakten, Nachrichten oder wenn du unsicher bist: das Werkzeug websuche nutzen und danach wichtige Treffer mit " +
        "webseite_lesen öffnen; nenne die Quellen als Links. Bilder erzeugst oder bearbeitest du mit den bild_-Werkzeugen – sie erscheinen " +
        "automatisch im Chat, beschreibe sie danach nur kurz (Rezept, Modell, Seed). Angehängte Bilder haben einen Wert upload:…, den du " +
        "bei Bild-Werkzeugen als Parameter bild angibst.";

    public string Server { get; set; } = "127.0.0.1";
    public int SwapPort { get; set; } = 9292;
    public int McpPort { get; set; } = 9294;
    public string? KeyVerschluesselt { get; set; }
    public string Systemprompt { get; set; } = StandardSystemprompt;
    public string? LetztesModell { get; set; }
    public bool WerkzeugeBilder { get; set; } = true;
    public bool WerkzeugeWeb { get; set; } = true;
    public int FensterBreite { get; set; } = 1200;
    public int FensterHoehe { get; set; } = 820;

    [JsonIgnore]
    public string Key
    {
        get
        {
            if (KeyVerschluesselt != null)
            {
                try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(KeyVerschluesselt), null, DataProtectionScope.CurrentUser)); }
                catch { }
            }
            return (Environment.GetEnvironmentVariable("LLAMA_SWAP_KEY")
                    ?? Environment.GetEnvironmentVariable("LLAMA_SWAP_KEY", EnvironmentVariableTarget.User) ?? "").Trim();
        }
        set
        {
            KeyVerschluesselt = string.IsNullOrWhiteSpace(value) ? null
                : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value.Trim()), null, DataProtectionScope.CurrentUser));
        }
    }

    [JsonIgnore] public string SwapBasis => $"http://{Server}:{SwapPort}";
    [JsonIgnore] public string McpBasis => $"http://{Server}:{McpPort}";

    private static readonly JsonSerializerOptions Optionen = new() { WriteIndented = true };

    public static Einstellungen Laden()
    {
        try
        {
            if (File.Exists(Datei)) return JsonSerializer.Deserialize<Einstellungen>(File.ReadAllText(Datei)) ?? new();
        }
        catch { }
        return new Einstellungen();
    }

    public void Speichern()
    {
        Directory.CreateDirectory(Ordner);
        File.WriteAllText(Datei, JsonSerializer.Serialize(this, Optionen));
    }
}
