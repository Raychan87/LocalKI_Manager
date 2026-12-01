using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LokalKI.Translate;

/// <summary>Wie das Prompt für das gewählte Modell gebaut wird.</summary>
internal enum PromptFormat
{
    /// <summary>An der Modell-ID erkennen (enthält „translategemma“ → TranslateGemma, sonst Chat-Modell).</summary>
    Automatisch,
    /// <summary>Feste Übersetzer-Vorlage von TranslateGemma (Quell- und Zielsprache im Text).</summary>
    TranslateGemma,
    /// <summary>Allgemeines Chat-Modell (Qwen, Gemma …): Systemanweisung „übersetze nur“.</summary>
    ChatModell,
}

/// <summary>
/// Einstellungen in %APPDATA%\Local_KI_Translate\einstellungen.json. Der API-Key liegt dort nur mit Windows-DPAPI
/// verschlüsselt (lesbar nur für diesen Windows-Benutzer); ohne gespeicherten Key gilt LLAMA_SWAP_KEY.
/// </summary>
internal sealed class Einstellungen
{
    public static string Ordner { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Local_KI_Translate");
    private static string Datei => Path.Combine(Ordner, "einstellungen.json");

    // Verbindung zu llama-swap (auf dem Notebook: IP des PCs)
    public string Server { get; set; } = "127.0.0.1";
    public int SwapPort { get; set; } = 9292;
    public string? KeyVerschluesselt { get; set; }

    // Modell
    public string Modell { get; set; } = "translategemma";
    public PromptFormat Format { get; set; } = PromptFormat.Automatisch;

    // Sprachen: Zielsprache bleibt gespeichert; Haupt-/Zweitsprache für „Text ist schon in der Zielsprache“
    public string Zielsprache { get; set; } = "de";
    public string Hauptsprache { get; set; } = "de";
    public string Zweitsprache { get; set; } = "en";

    // Allgemein
    public bool BeimTippenUebersetzen { get; set; } = true;
    public bool TrayHinweisGezeigt { get; set; }
    public int FensterBreite { get; set; } = 1000;
    public int FensterHoehe { get; set; } = 620;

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

    private static readonly JsonSerializerOptions Optionen = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static Einstellungen Laden()
    {
        try
        {
            if (File.Exists(Datei)) return JsonSerializer.Deserialize<Einstellungen>(File.ReadAllText(Datei), Optionen) ?? new();
        }
        catch { }
        return new Einstellungen();
    }

    public void Speichern()
    {
        try
        {
            Directory.CreateDirectory(Ordner);
            File.WriteAllText(Datei, JsonSerializer.Serialize(this, Optionen));
        }
        catch { }
    }
}
