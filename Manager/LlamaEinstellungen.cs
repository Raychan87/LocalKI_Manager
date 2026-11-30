using System.Text;
using System.Text.RegularExpressions;

namespace LokalKI.Tray;

internal enum Ort { Gpu, Gemischt, Cpu }

/// <summary>
/// Die Einstellungen eines llama.cpp-Modells, gelesen aus dem cmd-Block in config.yaml und wieder dorthin geschrieben.
/// Bekannte Schalter werden zu Feldern, alles andere bleibt unverändert in <see cref="Weitere"/>.
/// </summary>
internal sealed class LlamaEinstellungen
{
    public string Programm = "${llama}";
    public string ModellPfad = "";       // wie in cmd, z. B. ${modelle}/x.gguf
    public string? MmprojPfad;
    public Ort Ort = Ort.Gpu;
    public int GpuSchichten = 99;        // nur bei Gemischt
    public int CpuMoe;                   // Experten der ersten N Schichten im RAM (MoE)
    public int Kontext = 32768;
    public string CacheK = "f16", CacheV = "f16";
    public string FlashAttn = "on";      // on/off/auto
    public int Threads;                  // 0 = Vorgabe von llama.cpp
    public List<string> Weitere = new();

    // aus dem übrigen Block
    public string Name = "";
    public int Ttl = 1800;
    public bool BilderMeta;

    public static readonly string[] CacheTypen = { "f16", "q8_0", "q4_0" };

    public LlamaEinstellungen Kopie()
    {
        var k = (LlamaEinstellungen)MemberwiseClone();
        k.Weitere = new List<string>(Weitere);
        return k;
    }

    /// <summary>Kurzbeschreibung für die Liste: "GPU · 32k · q8".</summary>
    public string Kurz => Ort switch
    {
        Ort.Gpu => "GPU",
        Ort.Gemischt => $"GPU {GpuSchichten} Sch.",
        _ => "CPU",
    } + $" · {Kontext / 1024}k" + (CacheK != "f16" ? $" · KV {CacheK}" : "");

    // ------------------------------------------------------------------ Pfade

    /// <summary>Pfad aus cmd (${modelle}/x.gguf, Data/Models/x.gguf, absolut) → Datei auf der Platte.</summary>
    public static string Aufloesen(string pfad)
    {
        string p = Ohne(pfad).Replace("${modelle}", LlamaModelle.ModellOrdner).Replace('/', '\\');
        return Path.IsPathRooted(p) ? p : Path.GetFullPath(Path.Combine(Pfade.Root, p));
    }

    public string ModellDatei => Aufloesen(ModellPfad);
    public string? MmprojDatei => MmprojPfad == null ? null : Aufloesen(MmprojPfad);

    // ------------------------------------------------------------------ Lesen

    /// <summary>Block eines Modells (Zeilen ab "  id:") auswerten.</summary>
    public static LlamaEinstellungen AusBlock(IReadOnlyList<string> block)
    {
        var e = new LlamaEinstellungen();
        string b = string.Join("\n", block);
        e.Name = Regex.Match(b, @"(?m)^    name:\s*(.+?)\s*$") is { Success: true } n ? YamlWert(n.Groups[1].Value) : "";
        if (Regex.Match(b, @"(?m)^    ttl:\s*(-?\d+)") is { Success: true } t) e.Ttl = int.Parse(t.Groups[1].Value);
        else e.Ttl = 0;
        e.BilderMeta = Regex.IsMatch(b, @"(?m)^      bilder:\s*true");
        e.CmdLesen(CmdText(block));
        return e;
    }

    /// <summary>Inhalt von cmd (Block "cmd: |" oder einzeilig).</summary>
    public static string CmdText(IReadOnlyList<string> block)
    {
        var (von, bis) = CmdBereich(block);
        if (von < 0) return "";
        string erste = block[von].Trim()[4..].Trim();
        if (erste is "|" or ">" or "|-" or ">-") return string.Join(" ", block.Skip(von + 1).Take(bis - von - 1).Select(z => z.Trim()));
        return Ohne(erste);
    }

    private static (int Von, int Bis) CmdBereich(IReadOnlyList<string> block)
    {
        int von = -1;
        for (int i = 1; i < block.Count; i++) if (Regex.IsMatch(block[i], @"^    cmd:")) { von = i; break; }
        if (von < 0) return (-1, -1);
        int bis = von + 1;
        while (bis < block.Count && (block[bis].Trim().Length == 0 || Einzug(block[bis]) > 4)) bis++;
        while (bis > von + 1 && block[bis - 1].Trim().Length == 0) bis--;
        return (von, bis);
    }

    private void CmdLesen(string cmd)
    {
        List<string> t = Woerter(cmd);
        if (t.Count == 0) return;
        Programm = t[0];
        int? ngl = null;
        bool keinGeraet = false;
        bool faGesehen = false;
        for (int i = 1; i < t.Count; i++)
        {
            string w = t[i];
            string? Wert() => i + 1 < t.Count ? t[++i] : null;
            int? Zahl() { string? v = Wert(); return int.TryParse(Ohne(v ?? ""), out int z) ? z : null; }
            switch (w)
            {
                case "-m": case "--model": ModellPfad = Wert() ?? ""; break;
                case "-mm": case "--mmproj": MmprojPfad = Wert(); break;
                case "-ngl": case "--n-gpu-layers": case "--gpu-layers":
                    string? v = Wert();
                    ngl = v is "auto" or "all" ? 999 : int.TryParse(v, out int z) ? z : 999;
                    break;
                case "-dev": case "--device":
                    string? d = Wert();
                    if (d == "none") keinGeraet = true; else { Weitere.Add(w); if (d != null) Weitere.Add(d); }
                    break;
                case "-c": case "--ctx-size": Kontext = Zahl() ?? Kontext; break;
                case "-ctk": case "--cache-type-k": CacheK = Wert() ?? "f16"; break;
                case "-ctv": case "--cache-type-v": CacheV = Wert() ?? "f16"; break;
                case "-fa": case "--flash-attn":
                    faGesehen = true;
                    if (i + 1 < t.Count && t[i + 1] is "on" or "off" or "auto" or "1" or "0") { string f = t[++i]; FlashAttn = f == "1" ? "on" : f == "0" ? "off" : f; }
                    else FlashAttn = "on";   // alte Form ohne Wert
                    break;
                case "-t": case "--threads": Threads = Zahl() ?? 0; break;
                case "-ncmoe": case "--n-cpu-moe": CpuMoe = Zahl() ?? 0; break;
                case "-cmoe": case "--cpu-moe": CpuMoe = 999; break;
                default: Weitere.Add(w); break;
            }
        }
        if (!faGesehen) FlashAttn = "auto";
        if (keinGeraet || ngl == 0) Ort = Ort.Cpu;
        else if (ngl is null or >= 99) Ort = Ort.Gpu;
        else { Ort = Ort.Gemischt; GpuSchichten = ngl.Value; }
    }

    /// <summary>Wörter wie in einer Befehlszeile; Anführungszeichen bleiben erhalten (werden so zurückgeschrieben).</summary>
    public static List<string> Woerter(string s)
    {
        var liste = new List<string>();
        var w = new StringBuilder();
        bool inQ = false;
        foreach (char c in s)
        {
            if (c == '"') { inQ = !inQ; w.Append(c); continue; }
            if (char.IsWhiteSpace(c) && !inQ) { if (w.Length > 0) { liste.Add(w.ToString()); w.Clear(); } continue; }
            w.Append(c);
        }
        if (w.Length > 0) liste.Add(w.ToString());
        return liste;
    }

    private static string Ohne(string s) => s.Length >= 2 && s[0] == '"' && s[^1] == '"' ? s[1..^1] : s;
    private static int Einzug(string z) => z.Length - z.TrimStart(' ').Length;

    private static string YamlWert(string s)
    {
        s = Regex.Replace(s, @"\s+#.*$", "");
        if (s.Length >= 2 && (s[0] == '"' && s[^1] == '"')) return s[1..^1].Replace("\\\"", "\"");
        if (s.Length >= 2 && (s[0] == '\'' && s[^1] == '\'')) return s[1..^1].Replace("''", "'");
        return s;
    }

    public static string YamlText(string s) =>
        Regex.IsMatch(s, @"^[\s\-?:,\[\]{}#&*!|>'""%@`]|: | #|\s$") ? "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"" : s;

    // ------------------------------------------------------------------ Schreiben

    /// <summary>Die Zeilen unter "cmd: |" (ohne Einrückung). In "cmd: |" ist "#" kein Kommentar – also keine Kommentare.</summary>
    public List<string> CmdZeilen()
    {
        var z = new List<string> { Programm, "-m " + ModellPfad };
        if (MmprojPfad != null) z.Add("--mmproj " + MmprojPfad);
        string fa = FlashAttn is "on" or "off" ? $" -fa {FlashAttn}" : "";
        z.Add(Ort switch
        {
            Ort.Gpu => "-ngl 99" + fa,
            Ort.Gemischt => $"-ngl {GpuSchichten}" + fa,
            _ => "--device none -ngl 0",
        });
        if (CpuMoe > 0 && Ort != Ort.Cpu) z.Add(CpuMoe >= 999 ? "--cpu-moe" : $"--n-cpu-moe {CpuMoe}");
        string kv = $"-c {Kontext}";
        if (CacheK != "f16") kv += $" -ctk {CacheK}";
        if (CacheV != "f16") kv += $" -ctv {CacheV}";
        if (Threads > 0) kv += $" -t {Threads}";
        z.Add(kv);
        // weitere Parameter: Schalter mit ihren Werten zusammen, eine Zeile je Schalter-Gruppe von bis zu ~80 Zeichen
        var zeile = new StringBuilder();
        foreach (string w in Weitere)
        {
            if (w.StartsWith('-') && zeile.Length > 60) { z.Add(zeile.ToString()); zeile.Clear(); }
            if (zeile.Length > 0) zeile.Append(' ');
            zeile.Append(w);
        }
        if (zeile.Length > 0) z.Add(zeile.ToString());
        return z;
    }

    /// <summary>Block mit diesen Einstellungen: name, cmd, ttl und metadata.bilder ersetzen, alles andere (filters, aliases …) bleibt.</summary>
    public List<string> BlockAnwenden(IReadOnlyList<string> alt)
    {
        var b = alt.ToList();

        // cmd
        var (von, bis) = CmdBereich(b);
        var cmd = new List<string> { "    cmd: |" };
        cmd.AddRange(CmdZeilen().Select(z => "      " + z));
        if (von >= 0) { b.RemoveRange(von, bis - von); b.InsertRange(von, cmd); }
        else { b.InsertRange(1, cmd); }

        // name
        int n = b.FindIndex(1, z => Regex.IsMatch(z, @"^    name:"));
        string nameZeile = "    name: " + YamlText(Name.Trim());
        if (n >= 0) b[n] = nameZeile; else b.Insert(1, nameZeile);

        // ttl
        string ttlZeile = $"    ttl: {Ttl}".PadRight(27) + (Ttl == 0 ? "# bleibt geladen" : $"# {Ttl / 60} Minuten ohne Anfrage -> Speicher frei");
        int t = b.FindIndex(1, z => Regex.IsMatch(z, @"^    ttl:"));
        if (t >= 0) b[t] = ttlZeile;
        else { var (cv, cb) = CmdBereich(b); b.Insert(cb > 0 ? cb : b.Count, ttlZeile); }

        // metadata.bilder
        int m = b.FindIndex(1, z => Regex.IsMatch(z, @"^    metadata:"));
        if (m >= 0)
        {
            int ende = m + 1;
            while (ende < b.Count && (b[ende].Trim().Length == 0 || Einzug(b[ende]) > 4)) ende++;
            int bz = b.FindIndex(m + 1, ende - m - 1, z => Regex.IsMatch(z, @"^      bilder:"));
            if (BilderMeta)
            {
                if (bz >= 0) b[bz] = "      bilder: true"; else b.Insert(m + 1, "      bilder: true");
            }
            else if (bz >= 0)
            {
                b.RemoveAt(bz);
                ende--;
                bool leer = Enumerable.Range(m + 1, Math.Max(0, ende - m - 1)).All(k => b[k].Trim().Length == 0);
                if (leer) b.RemoveRange(m, ende - m);
            }
        }
        else if (BilderMeta)
            b.AddRange(new[] { "    metadata:              # für den Local KI Chat: versteht Bilder", "      bilder: true" });
        return b;
    }

    /// <summary>Neuer Block für ein frisch eingetragenes Modell.</summary>
    public List<string> NeuerBlock(string id, string? herkunft, string datei)
    {
        var kopf = new List<string>
        {
            $"  {id}:   # GGUF {datei}" + (herkunft != null ? $" von {herkunft}" : "") + $", hinzugefügt am {DateTime.Now:dd.MM.yyyy}",
        };
        return BlockAnwenden(kopf);
    }

    /// <summary>Herkunft ("besitzer/repo") aus dem Kommentar der Kopfzeile.</summary>
    public static string? Herkunft(IReadOnlyList<string> block) =>
        block.Count > 0 && Regex.Match(block[0], @"#.*\bvon\s+([A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+?)[,\s]") is { Success: true } m ? m.Groups[1].Value : null;
}
