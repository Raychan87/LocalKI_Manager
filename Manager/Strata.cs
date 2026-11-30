using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LokalKI.Tray;

internal sealed record StrataPreset(string Name, string? Familie, string? Modell, int? Kontext, string? Bilder);

/// <summary>
/// Strata-Modelle: Launcher öffnen (dort Modell einrichten, laden, als Preset speichern) und neue Presets
/// automatisch als Modell in config.yaml übernehmen – in einen markierten Abschnitt am Ende von "models:",
/// dazu in die GPU-Gruppe. Bestehende Einträge werden nie verändert; vorher entsteht config.yaml.bak-&lt;Zeit&gt;.
/// </summary>
internal static class Strata
{
    public const string Markierung = "  # --- vom Local KI Manager hinzugefügt (Strata-Presets) – darf angepasst werden ---";

    /// <summary>"-Preset Name" oder "-Preset \"Name mit Leerzeichen\"" im cmd eines Modells.</summary>
    public const string PresetMuster = @"-Preset\s+(?:""([^""]+)""|([^\s""]+))";
    public static string PresetName(Match m) => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;

    /// <summary>Zuletzt gelesene Presets (null = noch nicht gelesen oder Strata fehlt).</summary>
    public static List<StrataPreset>? Presets { get; private set; }

    /// <summary>Presets über "strata launch --list-presets --output json" lesen.</summary>
    public static async Task<List<StrataPreset>?> LesenAsync()
    {
        if (!Einrichtung.StrataDa()) { Presets = null; return null; }
        try
        {
            using Process p = Process.Start(new ProcessStartInfo("cmd.exe", "/c strata launch --list-presets --output json")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
            }) ?? throw new Exception("strata startet nicht");
            Task<string> aus = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(30000);
            await p.WaitForExitAsync(cts.Token);
            string text = await aus;
            int start = text.IndexOf('{');
            if (start < 0) return Presets;
            using JsonDocument doc = JsonDocument.Parse(text[start..]);
            var liste = new List<StrataPreset>();
            if (Json.Feld(doc.RootElement, "presets") is JsonElement arr && arr.ValueKind == JsonValueKind.Array)
                foreach (JsonElement e in arr.EnumerateArray())
                {
                    string? name = Json.Text(e, "name");
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    double? k = Json.Zahl(e, "context");
                    liste.Add(new StrataPreset(name, Json.Text(e, "family"), Json.Text(e, "model"), k is double d ? (int)d : null, Json.Text(e, "vision")));
                }
            Presets = liste;
            return liste;
        }
        catch { return Presets; }
    }

    /// <summary>Preset in Strata löschen (Modelldateien bleiben). true = danach wirklich weg.</summary>
    public static async Task<bool> PresetLoeschenAsync(string name)
    {
        using Process p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c strata launch --delete-preset \"{name}\" --yes")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        }) ?? throw new Exception("strata startet nicht");
        _ = p.StandardOutput.ReadToEndAsync();
        _ = p.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(30000);
        await p.WaitForExitAsync(cts.Token);
        List<StrataPreset>? danach = await LesenAsync();
        return danach != null && !danach.Any(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Strata-Launcher (geführte Bildschirme) im Konsolenfenster öffnen und warten, bis er geschlossen wird.</summary>
    public static async Task LauncherAsync()
    {
        using Process p = Process.Start(new ProcessStartInfo("cmd.exe", "/c title Strata-Launcher && strata launch")
        {
            UseShellExecute = true, WorkingDirectory = Pfade.Root, WindowStyle = ProcessWindowStyle.Normal,
        }) ?? throw new Exception("Strata-Launcher startet nicht");
        await p.WaitForExitAsync();
    }

    /// <summary>
    /// Neue Presets (in config.yaml noch nirgends mit "-Preset &lt;Name&gt;" genutzt) als Modelle eintragen.
    /// Gibt die neuen Modell-IDs zurück (leer = nichts geändert).
    /// </summary>
    public static List<string> Uebernehmen(IReadOnlyList<StrataPreset> presets)
    {
        var neu = new List<string>();
        string datei = Pfade.SwapConfig;
        if (!File.Exists(datei) || presets.Count == 0) return neu;
        string[] zeilen = File.ReadAllLines(datei);

        var genutzt = Regex.Matches(string.Join("\n", zeilen), PresetMuster).Select(PresetName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        HashSet<string> ids = ConfigDatei.ModellIds(zeilen);
        var fehlend = presets.Where(p => !genutzt.Contains(p.Name)).ToList();
        if (fehlend.Count == 0) return neu;

        var bloecke = new List<(string, List<string>)>();
        foreach (StrataPreset p in fehlend)
        {
            string id = ConfigDatei.FreieId("strata-" + p.Name, ids);
            ids.Add(id);
            string beschreibung = string.Join(" ", new[] { p.Familie, p.Modell }.Where(x => !string.IsNullOrWhiteSpace(x)));
            string kontext = p.Kontext is int k && k > 0 ? (k % 1024 == 0 ? $"{k / 1024}k" : k.ToString()) : "preset";
            bloecke.Add((id, new List<string>
            {
                $"  {id}:   # Strata-Preset {p.Name}" + (beschreibung.Length > 0 ? $" ({beschreibung})" : "") + $", übernommen am {DateTime.Now:dd.MM.yyyy}",
                $"    name: (Strata) {p.Name}",
                $"    cmd: powershell -NoProfile -ExecutionPolicy Bypass -File Config/Strata/strata-serve.ps1 -Port ${{PORT}} -Preset \"{p.Name}\" -Context {kontext} -Set none",
                "    cmdStop: strata launch --stop",
                "    proxy: http://127.0.0.1:${PORT}",
                "    checkEndpoint: /v1/models",
                "    ttl: 0                # bleibt geladen, bis etwas anderes die GPU braucht",
            }));
            // Bildverständnis (vision on/cpu/gpu) für den Local KI Chat kenntlich machen
            if (p.Bilder is string v && v != "off")
                bloecke[^1].Item2.AddRange(new[] { "    metadata:", "      bilder: true" });
            neu.Add(id);
        }
        // GPU-Gruppe: löst andere GPU-Modelle ab statt daneben zu laden
        ConfigDatei.Einfuegen(Markierung, bloecke, "gpu");
        return neu;
    }
}
