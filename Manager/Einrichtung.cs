using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LokalKI.Tray;

/// <summary>
/// Erste Einrichtung und modularer Betrieb: Ordner, config.yaml aus der Vorlage, API-Key, welche Teile installiert sind.
/// Fehlt ein Teil (Strata, ComfyUI, llama.cpp) oder eine Modelldatei, startet llama-swap mit config.aktiv.yaml –
/// einer Kopie von config.yaml, in der die betroffenen Modelle "unlisted: true" haben (in keiner Modellliste sichtbar).
/// </summary>
internal static class Einrichtung
{
    public static string SwapVorlage => Path.Combine(Path.GetDirectoryName(Pfade.SwapConfig)!, "config.vorlage.yaml");
    public static string SwapAktiv => Path.Combine(Path.GetDirectoryName(Pfade.SwapConfig)!, "config.aktiv.yaml");
    private static string EinstellungenDatei => Path.Combine(Pfade.Root, "Data", "manager.json");

    // ------------------------------------------------------------------ Ordner, Konfiguration, Key

    public static void OrdnerAnlegen()
    {
        foreach (string d in new[] { "Tools", @"Data\Models", @"Data\Strata", @"Data\Images", @"Data\Logs", @"Data\Downloads\Charaktere" })
        {
            try { Directory.CreateDirectory(Path.Combine(Pfade.Root, d)); } catch { }
        }
    }

    /// <summary>config.yaml aus der Vorlage anlegen, falls sie fehlt. true = neu angelegt.</summary>
    public static bool ConfigAnlegen()
    {
        try
        {
            if (File.Exists(Pfade.SwapConfig) || !File.Exists(SwapVorlage)) return false;
            File.Copy(SwapVorlage, Pfade.SwapConfig);
            return true;
        }
        catch { return false; }
    }

    /// <summary>
    /// Fehlt der API-Key (Umgebung LLAMA_SWAP_KEY oder fester Eintrag in config.yaml), wird einer erzeugt und als
    /// Benutzer-Umgebungsvariable gesetzt. Gibt den neuen Key zurück, sonst null.
    /// </summary>
    public static string? KeySicherstellen()
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LLAMA_SWAP_KEY"))) return null;
        string? benutzer = Environment.GetEnvironmentVariable("LLAMA_SWAP_KEY", EnvironmentVariableTarget.User);
        if (!string.IsNullOrWhiteSpace(benutzer))
        {
            Environment.SetEnvironmentVariable("LLAMA_SWAP_KEY", benutzer);   // gerade erst gesetzt: auch für diesen Prozess
            return null;
        }
        if (KeyAusConfig() != null) return null;
        string key = "sk-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        Environment.SetEnvironmentVariable("LLAMA_SWAP_KEY", key, EnvironmentVariableTarget.User);
        Environment.SetEnvironmentVariable("LLAMA_SWAP_KEY", key);   // llama-swap und Bild-MCP erben ihn
        return key;
    }

    /// <summary>Erster fester Eintrag unter apiKeys in config.yaml (Verweise wie ${env.…} zählen nicht).</summary>
    public static string? KeyAusConfig()
    {
        try
        {
            if (!File.Exists(Pfade.SwapConfig)) return null;
            bool drin = false;
            foreach (string zeile in File.ReadLines(Pfade.SwapConfig))
            {
                if (zeile.StartsWith("apiKeys:", StringComparison.Ordinal)) { drin = true; continue; }
                if (!drin) continue;
                Match m = Regex.Match(zeile, "^\\s*-\\s*\"?([^\"\\s]+)\"?");
                if (m.Success) return m.Groups[1].Value.StartsWith("${", StringComparison.Ordinal) ? null : m.Groups[1].Value;
                if (zeile.Length > 0 && !char.IsWhiteSpace(zeile[0]) && !zeile.StartsWith('#')) break;
            }
        }
        catch { }
        return null;
    }

    // ------------------------------------------------------------------ Was ist installiert?

    public static bool ComfyDa() => File.Exists(Pfade.Python) && File.Exists(Path.Combine(Pfade.ComfyUI, "ComfyUI", "main.py"));
    public static bool LlamaCppDa() => File.Exists(Path.Combine(Pfade.LlamaCpp, "llama-server.exe"));
    public static bool StrataDa() => FindeImPfad("strata") != null;

    /// <summary>Programm im PATH suchen (Prozess, Benutzer und System – auch direkt nach einer Installation).</summary>
    public static string? FindeImPfad(string name)
    {
        string pfad = string.Join(';', Environment.GetEnvironmentVariable("PATH"),
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User),
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine));
        foreach (string ordner in pfad.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            foreach (string endung in new[] { ".cmd", ".exe", ".bat" })
            {
                try
                {
                    string p = Path.Combine(Environment.ExpandEnvironmentVariables(ordner), name + endung);
                    if (File.Exists(p)) return p;
                }
                catch { }
            }
        return null;
    }

    /// <summary>PATH dieses Prozesses um neue Einträge (z. B. nach der Strata-Installation) ergänzen; llama-swap erbt ihn.</summary>
    public static void PfadAuffrischen()
    {
        var eintraege = new List<string>();
        foreach (string? teil in new[] { Environment.GetEnvironmentVariable("PATH"),
                     Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine),
                     Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) })
            foreach (string e in (teil ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (!eintraege.Contains(e, StringComparer.OrdinalIgnoreCase)) eintraege.Add(e);
        Environment.SetEnvironmentVariable("PATH", string.Join(';', eintraege));
    }

    // ------------------------------------------------------------------ Konfiguration für llama-swap

    /// <summary>
    /// Pfad der Konfiguration, mit der llama-swap startet. Fehlt nichts: config.yaml selbst.
    /// Sonst config.aktiv.yaml mit "unlisted: true" für Modelle, deren Teil oder Modelldatei fehlt.
    /// </summary>
    public static string AktiveConfig(out List<string> ausgeblendet)
    {
        ausgeblendet = new List<string>();
        string[] zeilen;
        try { zeilen = File.ReadAllLines(Pfade.SwapConfig); }
        catch { return Pfade.SwapConfig; }

        bool strata = StrataDa(), comfy = ComfyDa(), llama = LlamaCppDa();
        string? modelle = zeilen.Select(z => Regex.Match(z, "^\\s+\"?modelle\"?\\s*:\\s*(.+?)\\s*$"))
                                .FirstOrDefault(m => m.Success)?.Groups[1].Value.Trim('"');
        var einfuegen = new SortedDictionary<int, string>();   // Zeilenindex -> eingerückte Zeile "unlisted: true"

        int start = Array.FindIndex(zeilen, z => z.StartsWith("models:", StringComparison.Ordinal));
        for (int i = start + 1; start >= 0 && i < zeilen.Length; i++)
        {
            string z = zeilen[i];
            if (z.Length > 0 && !char.IsWhiteSpace(z[0]) && !z.StartsWith('#')) break;   // nächster Abschnitt (groups: …)
            Match kopf = Regex.Match(z, "^  ([^\\s#][^:]*):\\s*(#.*)?$");
            if (!kopf.Success) continue;

            int j = i + 1;
            var block = new StringBuilder();
            while (j < zeilen.Length && (zeilen[j].Trim().Length == 0 || Einrueckung(zeilen[j]) > 2))
                block.AppendLine(zeilen[j++]);
            string b = block.ToString();
            string id = kopf.Groups[1].Value.Trim().Trim('"');

            string? grund = null;
            bool istStrata = b.Contains("strata-serve", StringComparison.OrdinalIgnoreCase) || b.Contains("strata launch", StringComparison.OrdinalIgnoreCase);
            Match preset = Regex.Match(b, Strata.PresetMuster);
            if (!strata && istStrata)
                grund = "Strata fehlt";
            else if (istStrata && preset.Success && Strata.Presets is List<StrataPreset> vorhanden
                     && !vorhanden.Any(p => string.Equals(p.Name, Strata.PresetName(preset), StringComparison.OrdinalIgnoreCase)))
                grund = "Strata-Preset fehlt: " + Strata.PresetName(preset);
            else if (!comfy && (id == "comfyui_auto" || b.Contains("Tools/ComfyUI", StringComparison.OrdinalIgnoreCase)))
                grund = "ComfyUI fehlt";
            else if (!llama && (b.Contains("${llama}") || b.Contains("llama-server", StringComparison.OrdinalIgnoreCase)))
                grund = "llama.cpp fehlt";
            else
                foreach (Match m in Regex.Matches(b, "-m\\s+(\\S+\\.gguf)"))
                {
                    string p = m.Groups[1].Value.Replace("${modelle}", modelle ?? "Data/Models");
                    if (!Path.IsPathRooted(p)) p = Path.Combine(Pfade.Root, p);
                    if (!File.Exists(p)) { grund = "Modelldatei fehlt: " + Path.GetFileName(p); break; }
                }

            if (grund != null && !Regex.IsMatch(b, "(?m)^\\s+unlisted:\\s*true"))
            {
                int innen = zeilen.Skip(i + 1).Take(j - i - 1).Where(x => x.Trim().Length > 0).Select(Einrueckung).DefaultIfEmpty(4).First();
                einfuegen[i] = new string(' ', innen) + "unlisted: true   # vom Local KI Manager: " + grund;
                ausgeblendet.Add($"{id} ({grund})");
            }
            i = j - 1;
        }

        try
        {
            if (einfuegen.Count == 0)
            {
                if (File.Exists(SwapAktiv)) File.Delete(SwapAktiv);
                return Pfade.SwapConfig;
            }
            var aus = new List<string>
            {
                "# AUTOMATISCH ERZEUGT vom Local KI Manager - nicht bearbeiten, Änderungen in config.yaml machen.",
                "# Ausgeblendet, weil ein Teil oder eine Modelldatei fehlt: " + string.Join(", ", ausgeblendet),
            };
            for (int i = 0; i < zeilen.Length; i++)
            {
                aus.Add(zeilen[i]);
                if (einfuegen.TryGetValue(i, out string? extra)) aus.Add(extra);
            }
            File.WriteAllLines(SwapAktiv, aus, new UTF8Encoding(false));
            return SwapAktiv;
        }
        catch { return Pfade.SwapConfig; }
    }

    private static int Einrueckung(string z) => z.Length - z.TrimStart(' ').Length;

    // ------------------------------------------------------------------ Einstellungen dieses PCs (Data\manager.json)

    /// <summary>Optionale Teile, die der Startdialog nicht mehr anbieten soll.</summary>
    public static HashSet<string> NichtFragen
    {
        get
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(EinstellungenDatei));
                return Json.Liste(doc.RootElement, "nicht_fragen").ToHashSet(StringComparer.OrdinalIgnoreCase);
            }
            catch { return new HashSet<string>(StringComparer.OrdinalIgnoreCase); }
        }
        set
        {
            try
            {
                File.WriteAllText(EinstellungenDatei,
                    JsonSerializer.Serialize(new Dictionary<string, object> { ["nicht_fragen"] = value.OrderBy(x => x).ToArray() },
                                             new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }
    }
}
