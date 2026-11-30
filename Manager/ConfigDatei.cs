using System.Text;
using System.Text.RegularExpressions;

namespace LokalKI.Tray;

/// <summary>
/// Modelle in Config\llama-swap\config.yaml eintragen, ohne Bestehendes zu ändern: neuer Block in einem markierten
/// Abschnitt am Ende von "models:", Name in eine Gruppe (gpu/cpu), vorher Sicherung config.yaml.bak-&lt;Zeit&gt;.
/// </summary>
internal static class ConfigDatei
{
    /// <summary>Modell-IDs (oberste Schlüssel unter models:).</summary>
    public static HashSet<string> ModellIds(IEnumerable<string> zeilen) =>
        Regex.Matches(string.Join("\n", zeilen), @"(?m)^  ([^\s#][^:]*):").Select(m => m.Groups[1].Value.Trim().Trim('"'))
             .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Freie ID aus einem Vorschlag (klein, nur a-z0-9-, bei Bedarf -2, -3 …).</summary>
    public static string FreieId(string vorschlag, ISet<string> belegt)
    {
        string basis = Regex.Replace(vorschlag.ToLowerInvariant(), "[^a-z0-9._]+", "-").Trim('-', '.');
        if (basis.Length == 0) basis = "modell";
        string id = basis;
        for (int n = 2; belegt.Contains(id); n++) id = basis + "-" + n;
        return id;
    }

    /// <summary>
    /// Blöcke (je Modell die Zeilen ab "  id:") unter der Markierung einfügen und die IDs in groups → gruppe → members eintragen.
    /// </summary>
    public static void Einfuegen(string markierung, IReadOnlyList<(string Id, List<string> Zeilen)> modelle, string gruppe)
    {
        string datei = Pfade.SwapConfig;
        var zeilen = File.ReadAllLines(datei).ToList();

        int models = zeilen.FindIndex(z => z.StartsWith("models:", StringComparison.Ordinal));
        if (models < 0) throw new Exception("config.yaml hat keinen Abschnitt models:");
        // Ende des Abschnitts: unter der eigenen Markierung zuerst deren Ende, sonst das Ende von models:
        int ende = zeilen.FindIndex(models + 1, z => z.Length > 0 && !char.IsWhiteSpace(z[0]) && !z.StartsWith('#'));
        if (ende < 0) ende = zeilen.Count;
        int marke = zeilen.FindIndex(models + 1, z => z == markierung);
        if (marke >= 0 && marke < ende)
        {
            // hinter den letzten Block dieser Markierung (bis zur nächsten Markierung "  # --- " oder Abschnittsende)
            int naechste = zeilen.FindIndex(marke + 1, z => z.StartsWith("  # --- ", StringComparison.Ordinal));
            if (naechste >= 0 && naechste < ende) ende = naechste;
        }
        int einfuegen = ende;
        while (einfuegen > models + 1 && (zeilen[einfuegen - 1].Trim().Length == 0 || zeilen[einfuegen - 1].StartsWith('#')))
            einfuegen--;

        var block = new List<string>();
        if (marke < 0) block.AddRange(new[] { "", markierung });
        foreach (var (_, z) in modelle) { block.Add(""); block.AddRange(z); }
        zeilen.InsertRange(einfuegen, block);

        InGruppe(zeilen, modelle.Select(m => m.Id), gruppe);
        Speichern(zeilen);
    }

    /// <summary>IDs in groups → gruppe → members anhängen.</summary>
    private static void InGruppe(List<string> zeilen, IEnumerable<string> ids, string gruppe)
    {
        int gruppen = zeilen.FindIndex(z => z.StartsWith("groups:", StringComparison.Ordinal));
        int g = gruppen < 0 ? -1 : zeilen.FindIndex(gruppen + 1, z => Regex.IsMatch(z, $@"^  {Regex.Escape(gruppe)}:\s*(#.*)?$"));
        int mitglieder = g < 0 ? -1 : zeilen.FindIndex(g + 1, z => Regex.IsMatch(z, @"^    members:\s*(#.*)?$"));
        if (mitglieder < 0) return;
        int letzte = mitglieder;
        for (int i = mitglieder + 1; i < zeilen.Count && Regex.IsMatch(zeilen[i], @"^\s{6,}-\s"); i++) letzte = i;
        zeilen.InsertRange(letzte + 1, ids.Select(id => $"      - {id}   # vom Local KI Manager"));
    }

    /// <summary>Bereich des Abschnitts groups: (Start, Ende exklusiv) oder (-1, -1).</summary>
    private static (int Von, int Bis) GruppenBereich(IReadOnlyList<string> zeilen)
    {
        int von = -1;
        for (int i = 0; i < zeilen.Count; i++) if (zeilen[i].StartsWith("groups:", StringComparison.Ordinal)) { von = i; break; }
        if (von < 0) return (-1, -1);
        int bis = von + 1;
        while (bis < zeilen.Count && (zeilen[bis].Length == 0 || char.IsWhiteSpace(zeilen[bis][0]) || zeilen[bis].StartsWith('#'))) bis++;
        return (von, bis);
    }

    /// <summary>Gruppe (gpu, cpu, …), in der das Modell steht, oder null.</summary>
    public static string? GruppeVon(string id)
    {
        string[] zeilen = File.ReadAllLines(Pfade.SwapConfig);
        var (von, bis) = GruppenBereich(zeilen);
        string? aktuell = null;
        for (int i = von + 1; von >= 0 && i < bis; i++)
        {
            Match g = Regex.Match(zeilen[i], @"^  ([^\s#][^:]*):");
            if (g.Success) { aktuell = g.Groups[1].Value.Trim(); continue; }
            if (Regex.IsMatch(zeilen[i], $@"^\s{{6,}}-\s+""?{Regex.Escape(id)}""?\s*(#.*)?$")) return aktuell;
        }
        return null;
    }

    /// <summary>Zeilen des Modell-Blocks (ab "  id:"), oder null.</summary>
    public static List<string>? Block(string id)
    {
        string[] zeilen = File.ReadAllLines(Pfade.SwapConfig);
        int i = KopfZeile(zeilen, id);
        return i < 0 ? null : zeilen[i..BlockEnde(zeilen, i)].ToList();
    }

    private static int KopfZeile(IReadOnlyList<string> zeilen, string id)
    {
        int models = -1;
        for (int k = 0; k < zeilen.Count; k++) if (zeilen[k].StartsWith("models:", StringComparison.Ordinal)) { models = k; break; }
        for (int k = models + 1; models >= 0 && k < zeilen.Count; k++)
        {
            if (zeilen[k].Length > 0 && !char.IsWhiteSpace(zeilen[k][0]) && !zeilen[k].StartsWith('#')) break;
            if (Regex.IsMatch(zeilen[k], $@"^  ""?{Regex.Escape(id)}""?:\s*(#.*)?$")) return k;
        }
        return -1;
    }

    /// <summary>Block eines Modells ersetzen und es (falls gruppe != null) in genau diese Gruppe verschieben.</summary>
    public static void BlockErsetzen(string id, List<string> neu, string? gruppe)
    {
        var zeilen = File.ReadAllLines(Pfade.SwapConfig).ToList();
        int i = KopfZeile(zeilen, id);
        if (i < 0) throw new Exception($"Modell {id} steht nicht in config.yaml.");
        int j = BlockEnde(zeilen.ToArray(), i);
        zeilen.RemoveRange(i, j - i);
        zeilen.InsertRange(i, neu);
        if (gruppe != null && GruppeVon(id) != gruppe)
        {
            var (von, bis) = GruppenBereich(zeilen);
            if (von >= 0)
                for (int k = bis - 1; k > von; k--)
                    if (Regex.IsMatch(zeilen[k], $@"^\s{{6,}}-\s+""?{Regex.Escape(id)}""?\s*(#.*)?$")) zeilen.RemoveAt(k);
            InGruppe(zeilen, new[] { id }, gruppe);
        }
        Speichern(zeilen);
    }

    /// <summary>Ein Modell aus config.yaml: ID, Anzeigename, Art und genutzte Dateien.</summary>
    internal sealed record Modell(string Id, string? Name, string Art, string? StrataPreset, List<string> Gguf)
    {
        public override string ToString() => $"{Name ?? Id}   [{Art}: {Id}]";
    }

    /// <summary>Alle Modelle unter models: (Blöcke wie in Einrichtung.AktiveConfig).</summary>
    public static List<Modell> Modelle()
    {
        var liste = new List<Modell>();
        string[] zeilen = File.ReadAllLines(Pfade.SwapConfig);
        int start = Array.FindIndex(zeilen, z => z.StartsWith("models:", StringComparison.Ordinal));
        for (int i = start + 1; start >= 0 && i < zeilen.Length; i++)
        {
            if (zeilen[i].Length > 0 && !char.IsWhiteSpace(zeilen[i][0]) && !zeilen[i].StartsWith('#')) break;
            Match kopf = Regex.Match(zeilen[i], "^  ([^\\s#][^:]*):\\s*(#.*)?$");
            if (!kopf.Success) continue;
            int j = BlockEnde(zeilen, i);
            string b = string.Join("\n", zeilen[(i + 1)..j]);
            Match preset = Regex.Match(b, Strata.PresetMuster);
            string art = preset.Success || b.Contains("strata-serve", StringComparison.OrdinalIgnoreCase) ? "Strata"
                       : b.Contains("${llama}") || b.Contains("llama-server", StringComparison.OrdinalIgnoreCase) ? "llama.cpp"
                       : b.Contains("ComfyUI", StringComparison.OrdinalIgnoreCase) ? "ComfyUI" : "anderes";
            string? name = Regex.Match(b, @"(?m)^\s{4}name:\s*(.+?)\s*$") is { Success: true } n ? n.Groups[1].Value.Trim('"') : null;
            var gguf = Regex.Matches(b, @"(?:-m|--model|--mmproj)\s+(\S+\.gguf)").Select(m => Path.GetFileName(m.Groups[1].Value.Replace('/', '\\'))).ToList();
            liste.Add(new Modell(kopf.Groups[1].Value.Trim().Trim('"'), name, art, preset.Success ? Strata.PresetName(preset) : null, gguf));
            i = j - 1;
        }
        return liste;
    }

    /// <summary>Modell-Eintrag samt Gruppen-Zeilen entfernen; leere Markierung "vom Local KI Manager" fällt mit weg.</summary>
    public static void Entfernen(string id)
    {
        var zeilen = File.ReadAllLines(Pfade.SwapConfig).ToList();
        int i = zeilen.FindIndex(z => Regex.IsMatch(z, $@"^  ""?{Regex.Escape(id)}""?:\s*(#.*)?$"));
        if (i < 0) throw new Exception($"Modell {id} steht nicht in config.yaml.");
        int j = BlockEnde(zeilen.ToArray(), i);
        // Kommentarzeilen direkt darüber (Beschreibung des Modells, Einrückung 2) und eine Leerzeile gehören dazu
        int von = i;
        while (von > 0 && zeilen[von - 1].StartsWith("  #", StringComparison.Ordinal) && !zeilen[von - 1].StartsWith("  # --- ", StringComparison.Ordinal)) von--;
        if (von > 0 && zeilen[von - 1].Trim().Length == 0) von--;
        zeilen.RemoveRange(von, j - von);

        zeilen.RemoveAll(z => Regex.IsMatch(z, $@"^\s{{6,}}-\s+""?{Regex.Escape(id)}""?\s*(#.*)?$"));

        // Markierung ohne Modelle darunter entfernen
        for (int k = zeilen.Count - 1; k >= 0; k--)
        {
            if (!zeilen[k].StartsWith("  # --- vom Local KI Manager", StringComparison.Ordinal)) continue;
            int n = k + 1;
            while (n < zeilen.Count && zeilen[n].Trim().Length == 0) n++;
            bool leer = n >= zeilen.Count || !Regex.IsMatch(zeilen[n], "^  [^\\s#]");
            if (leer)
            {
                zeilen.RemoveAt(k);
                if (k > 0 && k <= zeilen.Count && zeilen[k - 1].Trim().Length == 0) zeilen.RemoveAt(k - 1);
            }
        }
        Speichern(zeilen);
    }

    private static int BlockEnde(string[] zeilen, int kopf)
    {
        int j = kopf + 1;
        while (j < zeilen.Length && (zeilen[j].Trim().Length == 0 || zeilen[j].Length - zeilen[j].TrimStart(' ').Length > 2)) j++;
        // Leerzeilen am Ende gehören zum Abstand, nicht zum Block
        while (j > kopf + 1 && zeilen[j - 1].Trim().Length == 0) j--;
        return j;
    }

    /// <summary>
    /// Strata-Modelle heißen immer „(Strata) …“, damit man sofort sieht, woher sie kommen. Ältere Einträge
    /// („Strata X“ oder ohne Vorsilbe) werden einmalig umbenannt. Gibt die Zahl der geänderten Namen zurück.
    /// </summary>
    public static int StrataNamenAnpassen()
    {
        if (!File.Exists(Pfade.SwapConfig)) return 0;
        var strata = Modelle().Where(m => m.Art == "Strata").Select(m => m.Id).ToHashSet();
        if (strata.Count == 0) return 0;
        var zeilen = File.ReadAllLines(Pfade.SwapConfig).ToList();
        int geaendert = 0;
        foreach (string id in strata)
        {
            int k = KopfZeile(zeilen, id);
            if (k < 0) continue;
            int ende = BlockEnde(zeilen.ToArray(), k);
            for (int i = k + 1; i < ende; i++)
            {
                Match n = Regex.Match(zeilen[i], @"^(    name:\s*)(""?)(.*?)\2(\s*#.*)?$");
                if (!n.Success) continue;
                string name = n.Groups[3].Value.Trim();
                if (name.StartsWith("(Strata)", StringComparison.Ordinal)) break;
                name = "(Strata) " + Regex.Replace(name, @"^Strata\s+", "");
                zeilen[i] = n.Groups[1].Value + name + n.Groups[4].Value;
                geaendert++;
                break;
            }
        }
        if (geaendert > 0) Speichern(zeilen);
        return geaendert;
    }

/// <summary>Sicherungen von config.yaml – in Data\Backup\config (nie im Repo: config.yaml kann den API-Key enthalten).</summary>
    public static string SicherungsOrdner => Path.Combine(Pfade.Root, "Data", "Backup", "config");

    /// <summary>Sicherung anlegen, schreiben, nur die letzten 10 Sicherungen behalten.</summary>
    private static void Speichern(List<string> zeilen)
    {
        string datei = Pfade.SwapConfig;
        Directory.CreateDirectory(SicherungsOrdner);
        File.Copy(datei, Path.Combine(SicherungsOrdner, "config.yaml.bak-" + DateTime.Now.ToString("yyyyMMdd-HHmmss")), true);
        File.WriteAllLines(datei, zeilen, new UTF8Encoding(false));
        try
        {
            foreach (string alt in Directory.GetFiles(SicherungsOrdner, "config.yaml.bak-*").OrderByDescending(f => f).Skip(10))
                File.Delete(alt);
        }
        catch { }
    }
}
