using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Local_KI_Translate;

/// <summary>Wie das Prompt für das gewählte Modell gebaut wird.</summary>
internal enum PromptFormat
{
    /// <summary>An der Modell-ID erkennen (enthält „translategemma“ → TranslateGemma, sonst Chat-Modell).</summary>
    Auto,
    /// <summary>Feste Übersetzer-Vorlage von TranslateGemma (Quell- und Zielsprache im Text).</summary>
    TranslateGemma,
    /// <summary>Allgemeines Chat-Modell (Qwen, Gemma …): Systemanweisung „übersetze nur“.</summary>
    ChatModel,
}

internal enum ModifierKey { Alt, Ctrl, Shift }

internal enum ClickButton { Right, Middle }

/// <summary>
/// Einstellungen in %APPDATA%\Local_KI_Translate\settings.json. Der API-Key liegt dort nur mit Windows-DPAPI
/// verschlüsselt (lesbar nur für diesen Windows-Benutzer); ohne gespeicherten Key gilt LLAMA_SWAP_KEY.
/// </summary>
internal sealed class Settings
{
    public static string Folder { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Local_KI_Translate");
    private static string FilePath => Path.Combine(Folder, "settings.json");

    // Verbindung zu llama-swap (auf dem Notebook: IP des PCs)
    public string Server { get; set; } = "127.0.0.1";
    public int SwapPort { get; set; } = 9292;
    public string? EncryptedKey { get; set; }

    // Modell
    public string Model { get; set; } = "translategemma";
    public PromptFormat Format { get; set; } = PromptFormat.Auto;

    // Sprachen: Zielsprache bleibt gespeichert; Haupt-/Zweitsprache für „Text ist schon in der Zielsprache“
    public string TargetLanguage { get; set; } = "de";
    public string PrimaryLanguage { get; set; } = "de";
    public string SecondaryLanguage { get; set; } = "en";

    // Auslöser: markierten Text in anderen Programmen übersetzen
    public bool CtrlCCEnabled { get; set; } = true;
    public int CtrlCCWindowMs { get; set; } = 400;
    public bool HotkeyEnabled { get; set; }
    public Keys Hotkey { get; set; } = Keys.Control | Keys.Shift | Keys.Oem1;   // Strg+Umschalt+Ü (deutsche Tastatur)
    public bool ClickEnabled { get; set; } = true;
    public ModifierKey ClickModifier { get; set; } = ModifierKey.Alt;
    public ClickButton ClickButton { get; set; } = ClickButton.Right;
    /// <summary>Bei Taste + Klick erst ein kleines Menü „Übersetzen“ zeigen (sonst sofort übersetzen).</summary>
    public bool ClickMenu { get; set; } = true;
    /// <summary>exe-Namen, getrennt mit Komma/Leerzeichen/Zeilen, in denen kein Auslöser greift.</summary>
    public string Exclusions { get; set; } = "";
    /// <summary>Harte Zeilenumbrüche (z. B. aus PDF-Viewern) innerhalb von Absätzen zusammenfügen.</summary>
    public bool JoinLines { get; set; } = true;

    // Allgemein
    public bool TranslateWhileTyping { get; set; } = true;
    public bool TrayHintShown { get; set; }
    public int WindowWidth { get; set; } = 1000;
    public int WindowHeight { get; set; } = 620;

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

    [JsonIgnore]
    public HashSet<string> ExclusionList => Exclusions
        .Split(new[] { ',', ';', ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries)
        .Select(n => n.Trim().ToLowerInvariant())
        .Select(n => n.EndsWith(".exe", StringComparison.Ordinal) ? n : n + ".exe")
        .ToHashSet();

    /// <summary>Einstellungen wurden gespeichert (Fenster/Tray übernehmen Verbindung, Auslöser, Modell).</summary>
    public event Action? Changed;

    /// <summary>Zielsprache wurde geändert (Hauptfenster und Popup gleichen ihre Auswahl ab).</summary>
    public event Action? TargetChanged;

    public void NotifyChanged() => Changed?.Invoke();

    public void SetTarget(string code)
    {
        if (TargetLanguage == code) return;
        TargetLanguage = code;
        Save();
        TargetChanged?.Invoke();
    }

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Options) ?? new();
        }
        catch { }
        return new Settings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Options));
        }
        catch { }
    }
}
