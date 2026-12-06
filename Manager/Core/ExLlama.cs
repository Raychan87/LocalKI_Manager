using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Local_KI_Manager;

/// <summary>Eine EXL3-Variante eines Repos: Zweig (z. B. „4.0bpw“) oder Unterordner, mit ihren Dateien.</summary>
internal sealed record Exl3Variant(string Label, string Revision, string Prefix, List<(string Path, long Size)> Files)
{
    public long Size => Files.Sum(f => f.Size);
    public long Weights => Files.Where(f => f.Path.EndsWith(".safetensors", StringComparison.OrdinalIgnoreCase)).Sum(f => f.Size);
    /// <summary>Bits je Gewicht aus dem Namen („4.0bpw“, „3.05bpw_H6“), sonst null.</summary>
    public double? Bpw => Regex.Match(Label, @"(?i)(\d+(?:\.\d+)?)\s*bpw") is { Success: true } m
        ? double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : null;
    public override string ToString() => $"{Label}   ({Size / 1e9:0.0} GB)";
}

/// <summary>Angaben aus config.json eines EXL3-Modells (für die Speicher-Schätzung).</summary>
internal sealed record Exl3Config(string? Architecture, int Layers, int AttentionLayers, int KvHeads, int HeadDim,
                                  int ContextTrained, bool Vision, double? Bpw)
{
    /// <summary>KV-Cache je Token in Byte: K und V je Attention-Schicht; quantisierter Cache mit etwas Platz für Skalen.</summary>
    public double KvPerToken(string cacheMode)
    {
        (int k, int v) = ExLlama.CacheBits(cacheMode);
        static double Bytes(int bits) => bits >= 16 ? 2 : bits / 8.0 * (1 + 1 / 16.0);
        return (double)AttentionLayers * KvHeads * HeadDim * (Bytes(k) + Bytes(v));
    }
}

/// <summary>Einstellungen eines exllamav3-Modells (TabbyAPI), gelesen aus dem cmd-Block in config.yaml und wieder dorthin geschrieben.</summary>
internal sealed class ExlSettings
{
    public string ProgramName = "${tabby}";
    public string Folder = "";            // Ordner in Data\Models\exl3
    public int Context = 32768;           // --max-seq-len und --cache-size
    public string CacheMode = "8,8";      // FP16 oder k_bits,v_bits
    public bool Vision;
    public List<string> More = new();
    public string Name = "";
    public int Ttl = 1800;

    public ExlSettings Copy()
    {
        var k = (ExlSettings)MemberwiseClone();
        k.More = new List<string>(More);
        return k;
    }

    public string Short => $"{Context / 1024}k · KV {(CacheMode == "FP16" ? "FP16" : CacheMode.Replace(",", "/") + " Bit")}";

    public string FolderPath => Path.Combine(Paths.Exl3Models, Folder);

    public static ExlSettings FromBlock(IReadOnlyList<string> block)
    {
        var e = new ExlSettings { CacheMode = "FP16" };   // ohne Angabe nimmt TabbyAPI FP16
        string b = string.Join("\n", block);
        e.Name = Regex.Match(b, @"(?m)^    name:\s*(.+?)\s*$") is { Success: true } n ? Unquote(Regex.Replace(n.Groups[1].Value, @"\s+#.*$", "")) : "";
        e.Ttl = Regex.Match(b, @"(?m)^    ttl:\s*(-?\d+)") is { Success: true } t ? int.Parse(t.Groups[1].Value) : 0;
        List<string> w = LlamaSettings.Words(LlamaSettings.CmdText(block));
        if (w.Count > 0) e.ProgramName = w[0];
        for (int i = 1; i < w.Count; i++)
        {
            string? Next() => i + 1 < w.Count ? Unquote(w[++i]) : null;
            switch (w[i])
            {
                case "--model-name": e.Folder = Next() ?? ""; break;
                case "--max-seq-len": if (int.TryParse(Next(), out int c) && c > 0) e.Context = c; break;
                case "--cache-size": Next(); break;   // wird immer = Kontext geschrieben
                case "--cache-mode": e.CacheMode = (Next() ?? "FP16").ToUpperInvariant() is var m && m.StartsWith('Q') && m.Length == 2 ? $"{m[1]},{m[1]}" : m; break;
                case "--vision": e.Vision = string.Equals(Next(), "true", StringComparison.OrdinalIgnoreCase); break;
                default: e.More.Add(w[i]); break;
            }
        }
        return e;
    }

    private static string Unquote(string s) => s.Length >= 2 && s[0] == '"' && s[^1] == '"' ? s[1..^1] : s;

    /// <summary>Zeilen unter "cmd: |" (ohne Einrückung).</summary>
    public List<string> CmdLines()
    {
        int ctx = Math.Max(256, (Context + 255) / 256 * 256);   // TabbyAPI: Cache in Schritten von 256
        string folder = Folder.Contains(' ') ? "\"" + Folder + "\"" : Folder;
        var z = new List<string>
        {
            ProgramName,
            "--model-name " + folder,
            $"--max-seq-len {ctx} --cache-size {ctx} --cache-mode {CacheMode}",
        };
        if (Vision) z.Add("--vision true");
        if (More.Count > 0) z.Add(string.Join(" ", More));
        return z;
    }

    /// <summary>name, cmd, ttl, useModelName und metadata.vision setzen; alles andere im Block bleibt.</summary>
    public List<string> ApplyBlock(IReadOnlyList<string> old)
    {
        var helper = new LlamaSettings { Name = Name, Ttl = Ttl, VisionMeta = Vision };
        List<string> b = helper.ApplyBlock(old);   // name, ttl, metadata.vision wie bei llama.cpp
        // cmd ersetzen (ApplyBlock oben hat llama.cpp-Zeilen geschrieben)
        int src = b.FindIndex(1, z => Regex.IsMatch(z, @"^    cmd:"));
        int until = src + 1;
        while (until < b.Count && (b[until].Trim().Length == 0 || b[until].Length - b[until].TrimStart(' ').Length > 4)) until++;
        b.RemoveRange(src, until - src);
        var cmd = new List<string> { "    cmd: |" };
        cmd.AddRange(CmdLines().Select(z => "      " + z));
        b.InsertRange(src, cmd);
        // TabbyAPI kennt das Modell unter seinem Ordnernamen
        string use = "    useModelName: " + LlamaSettings.YamlText(Folder);
        int u = b.FindIndex(1, z => Regex.IsMatch(z, @"^    useModelName:"));
        if (u >= 0) b[u] = use; else b.Insert(src + cmd.Count, use);
        return b;
    }

    public List<string> NewBlock(string id, string? origin) =>
        ApplyBlock(new List<string> { $"  {id}:   # EXL3 {Folder}" + (origin != null ? $" von {origin}" : "") + $", hinzugefügt am {DateTime.Now:dd.MM.yyyy}" });
}

/// <summary>
/// exllamav3 über TabbyAPI: Modelle (Ordner in Data\Models\exl3) in config.yaml, Varianten auf Hugging Face,
/// Speicher-Schätzung und Versionen. TabbyAPI startet über Config\TabbyAPI\tabby-serve.py (Makro ${tabby}).
/// </summary>
internal static class ExLlama
{
    public const string Marker = "  # --- vom Local KI Manager hinzugefügt (exllamav3-Modelle) – darf angepasst werden ---";
    /// <summary>Grafikspeicher neben Gewichten und Cache (CUDA, PyTorch, Arbeitspuffer) – grob.</summary>
    public const long Overhead = 900L << 20;
    public static readonly string[] CacheModes = { "FP16", "8,8", "6,6", "4,4" };

    public static bool IsBlock(string block) =>
        block.Contains("${tabby}") || block.Contains("tabby-serve", StringComparison.OrdinalIgnoreCase);

    /// <summary>Ordnername aus --model-name, oder null.</summary>
    public static string? Folder(string block) =>
        Regex.Match(block, @"--model-name\s+(?:""([^""]+)""|(\S+))") is { Success: true } m
            ? (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value) : null;

    public static (int K, int V) CacheBits(string mode)
    {
        Match m = Regex.Match(mode, @"^(\d+)\s*,\s*(\d+)$");
        return m.Success ? (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)) : (16, 16);
    }

    // ------------------------------------------------------------------ Modellordner

    /// <summary>Ordner in Data\Models\exl3 mit config.json.</summary>
    public static List<string> Folders() =>
        Directory.Exists(Paths.Exl3Models)
            ? Directory.GetDirectories(Paths.Exl3Models).Where(d => File.Exists(Path.Combine(d, "config.json")))
                       .Select(Path.GetFileName).OfType<string>().OrderBy(d => d).ToList()
            : new();

    /// <summary>Ordner, die config.yaml schon nutzt.</summary>
    public static HashSet<string> Used()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (ConfigFile.Model m in ConfigFile.Models().Where(m => m.Kind == "exllamav3"))
                if (ConfigFile.Block(m.Id) is List<string> b && Folder(string.Join("\n", b)) is string f) names.Add(f);
        }
        catch { }
        return names;
    }

    public static List<string> Unused()
    {
        HashSet<string> used = Used();
        return Folders().Where(f => !used.Contains(f)).ToList();
    }

    /// <summary>Gewichte (safetensors) eines Ordners in Byte.</summary>
    public static long WeightBytes(string folder) =>
        Directory.Exists(folder) ? Directory.GetFiles(folder, "*.safetensors", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length) : 0;

    public static Exl3Config? ReadConfig(string folder)
    {
        try
        {
            string file = Path.Combine(folder, "config.json");
            if (!File.Exists(file)) return null;
            Exl3Config c = ParseConfig(File.ReadAllText(file));
            if (c.Bpw == null && File.Exists(Path.Combine(folder, "quantization_config.json")))
            {
                using JsonDocument q = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "quantization_config.json")));
                if (Json.Number(q.RootElement, "bits") is double bits) c = c with { Bpw = bits };
            }
            return c;
        }
        catch { return null; }
    }

    public static Exl3Config ParseConfig(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        JsonElement t = Json.Field(root, "text_config") is JsonElement tc && tc.ValueKind == JsonValueKind.Object ? tc : root;
        int Int(string name) => (int)(Json.Number(t, name) ?? Json.Number(root, name) ?? 0);
        int layers = Int("num_hidden_layers");
        int heads = Int("num_attention_heads");
        int kv = Int("num_key_value_heads");
        if (kv == 0) kv = heads;
        int headDim = Int("head_dim");
        if (headDim == 0 && heads > 0) headDim = Int("hidden_size") / heads;
        // Hybride Modelle (lineare Attention, Mamba): nur die vollen Attention-Schichten haben einen KV-Cache
        int attention = layers;
        List<string> types = Json.Items(t, "layer_types").ToList();
        if (types.Count > 0)
            attention = types.Count(x => x.Contains("attention", StringComparison.OrdinalIgnoreCase) && !x.Contains("linear", StringComparison.OrdinalIgnoreCase));
        else if (Int("full_attention_interval") is int every and > 1)
            attention = layers / every;
        double? bpw = Json.Field(root, "quantization_config") is JsonElement qc ? Json.Number(qc, "bits") : null;
        return new Exl3Config(Json.Items(root, "architectures").FirstOrDefault(), layers, attention, kv, headDim,
                              Int("max_position_embeddings"), Json.Field(root, "vision_config") != null, bpw);
    }

    // ------------------------------------------------------------------ Speicher-Schätzung

    public static Estimate Calculate(long weights, Exl3Config? c, int context, string cacheMode) =>
        new(weights, c == null ? 0 : (long)(c.KvPerToken(cacheMode) * context), Overhead, 0, 0, 0);

    /// <summary>Größter Kontext (Vielfaches von 1024), der mit Gewichten und Puffer ins Budget passt; 0 = gar keiner.</summary>
    public static int MaxContext(long weights, Exl3Config c, string cacheMode, long budget)
    {
        double perToken = c.KvPerToken(cacheMode);
        long free = budget - weights - Overhead;
        if (free <= 0 || perToken <= 0) return 0;
        int k = (int)Math.Min(int.MaxValue / 2, free / perToken) / 1024 * 1024;
        return c.ContextTrained > 0 ? Math.Min(k, c.ContextTrained) : k;
    }

    // ------------------------------------------------------------------ config.yaml

    /// <summary>Makro ${tabby} in config.yaml anlegen, falls es fehlt (ältere Konfigurationen).</summary>
    public static void EnsureMacro()
    {
        var lines = File.ReadAllLines(Paths.SwapConfig).ToList();
        if (lines.Any(z => Regex.IsMatch(z, @"^\s+""?tabby""?\s*:"))) return;
        string python = OperatingSystem.IsWindows() ? "Tools/TabbyAPI/venv/Scripts/python.exe" : "Tools/TabbyAPI/venv/bin/python";
        string macro = $"  \"tabby\": {python} Config/TabbyAPI/tabby-serve.py --host 127.0.0.1 --port ${{PORT}} --disable-auth true";
        int m = lines.FindIndex(z => z.StartsWith("macros:", StringComparison.Ordinal));
        if (m >= 0) lines.Insert(m + 1, macro);
        else
        {
            int models = lines.FindIndex(z => z.StartsWith("models:", StringComparison.Ordinal));
            if (models < 0) throw new Exception("config.yaml hat keinen Abschnitt models:");
            lines.InsertRange(models, new[] { "macros:", macro, "" });
        }
        File.WriteAllLines(Paths.SwapConfig, lines, new UTF8Encoding(false));
    }

    /// <summary>Neues Modell eintragen (Gruppe gpu). Gibt die ID zurück.</summary>
    public static string AddEntry(ExlSettings e, string? origin)
    {
        EnsureMacro();
        HashSet<string> ids = ConfigFile.ModelIds(File.ReadAllLines(Paths.SwapConfig));
        string id = ConfigFile.FreeId(e.Folder, ids);
        ConfigFile.Insert(Marker, new[] { (id, e.NewBlock(id, origin)) }, "gpu");
        return id;
    }

    /// <summary>Vorgaben für ein neues Modell aus seinem Ordner.</summary>
    public static ExlSettings Defaults(string folder, Exl3Config? c, int context) => new()
    {
        Folder = folder,
        Name = Regex.Replace(folder, @"[-_]+", " ").Trim(),
        Context = c?.ContextTrained > 0 ? Math.Min(context, c.ContextTrained) : context,
        CacheMode = "8,8",
        Vision = c?.Vision == true,
        Ttl = 1800,
    };

    /// <summary>Ordnername für eine Variante: „Repo-4.0bpw“, bei „main“ nur der Repo-Name.</summary>
    public static string FolderName(string repo, Exl3Variant v)
    {
        string name = repo.Split('/')[^1];
        if (v.Label != "main") name += "-" + v.Label.Replace('/', '-');
        return Regex.Replace(name, @"[^A-Za-z0-9._-]+", "-").Trim('-', '.');
    }

    // ------------------------------------------------------------------ Hugging Face

    /// <summary>
    /// EXL3-Varianten eines Repos: jeder Zweig außer main (turboderp: ein Zweig je bpw) und in jedem Zweig jeder Ordner mit
    /// config.json und safetensors (manche Repos legen die Varianten als Unterordner in main ab).
    /// </summary>
    public static async Task<List<Exl3Variant>> VariantsAsync(string repo, CancellationToken ct)
    {
        HttpClient http = LlamaModels.Http;
        var branches = new List<string> { "main" };
        using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            cts.CancelAfter(TimeSpan.FromSeconds(30));
            using HttpResponseMessage r = await http.GetAsync($"https://huggingface.co/api/models/{repo}/refs", cts.Token);
            if ((int)r.StatusCode is 401 or 403) throw new Exception("Das Repo verlangt eine Anmeldung bei Hugging Face (Lizenz bestätigen, Token als HF_TOKEN setzen).");
            if ((int)r.StatusCode == 404) throw new Exception($"Repo „{repo}“ nicht gefunden.");
            r.EnsureSuccessStatusCode();
            using JsonDocument doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync(cts.Token));
            if (Json.Field(doc.RootElement, "branches") is JsonElement arr && arr.ValueKind == JsonValueKind.Array)
                foreach (JsonElement b in arr.EnumerateArray())
                    if (Json.Text(b, "name") is string n && n != "main") branches.Add(n);
        }

        using var gate = new SemaphoreSlim(4);
        var tasks = branches.Select(async branch =>
        {
            await gate.WaitAsync(ct);
            try { return (Branch: branch, Files: await TreeAsync(repo, branch, ct)); }
            catch (Exception) when (!ct.IsCancellationRequested) { return (Branch: branch, Files: new List<(string Path, long Size)>()); }
            finally { gate.Release(); }
        }).ToList();

        var list = new List<Exl3Variant>();
        foreach ((string branch, List<(string Path, long Size)> files) in await Task.WhenAll(tasks))
        {
            var folders = files.Where(f => f.Path == "config.json" || f.Path.EndsWith("/config.json", StringComparison.Ordinal))
                               .Select(f => f.Path.Length > 11 ? f.Path[..^11] : "").ToList();
            foreach (string folder in folders)
            {
                string prefix = folder.Length > 0 ? folder + "/" : "";
                // Dateien direkt in diesem Ordner und in Unterordnern, die nicht selbst eine Variante sind
                var own = files.Where(f => f.Path.StartsWith(prefix, StringComparison.Ordinal)
                                           && !folders.Any(o => o.Length > folder.Length && f.Path.StartsWith(o + "/", StringComparison.Ordinal))
                                           && Wanted(f.Path)).ToList();
                if (!own.Any(f => f.Path.EndsWith(".safetensors", StringComparison.OrdinalIgnoreCase))) continue;
                string label = branch == "main" ? (folder.Length > 0 ? folder : "main") : branch + (folder.Length > 0 ? "/" + folder : "");
                list.Add(new Exl3Variant(label, branch, prefix, own));
            }
        }
        return list.OrderBy(v => v.Bpw ?? 99).ThenBy(v => v.Size).ToList();
    }

    /// <summary>Nur Dateien, die TabbyAPI braucht – keine Readme, Bilder oder Git-Dateien.</summary>
    private static bool Wanted(string path)
    {
        string f = Path.GetFileName(path).ToLowerInvariant();
        return !(f.StartsWith('.') || f.EndsWith(".md") || f.EndsWith(".png") || f.EndsWith(".jpg") || f.EndsWith(".jpeg")
                 || f.EndsWith(".gif") || f.EndsWith(".webp") || f.EndsWith(".pdf"));
    }

    private static async Task<List<(string Path, long Size)>> TreeAsync(string repo, string revision, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        using HttpResponseMessage r = await LlamaModels.Http.GetAsync(
            $"https://huggingface.co/api/models/{repo}/tree/{Uri.EscapeDataString(revision)}?recursive=true", cts.Token);
        r.EnsureSuccessStatusCode();
        using JsonDocument doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync(cts.Token));
        var files = new List<(string Path, long Size)>();
        foreach (JsonElement e in doc.RootElement.EnumerateArray())
        {
            if (Json.Text(e, "type") != "file" || Json.Text(e, "path") is not string path) continue;
            double size = (Json.Field(e, "lfs") is JsonElement lfs ? Json.Number(lfs, "size") : null) ?? Json.Number(e, "size") ?? 0;
            files.Add((path, (long)size));
        }
        return files;
    }

    /// <summary>config.json einer Variante lesen (klein, ohne die Gewichte).</summary>
    public static async Task<Exl3Config?> ConfigAsync(string repo, Exl3Variant v, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        string url = $"https://huggingface.co/{repo}/resolve/{Uri.EscapeDataString(v.Revision)}/{string.Join('/', (v.Prefix + "config.json").Split('/').Select(Uri.EscapeDataString))}";
        using HttpResponseMessage r = await LlamaModels.Http.GetAsync(url, cts.Token);
        if (!r.IsSuccessStatusCode) return null;
        Exl3Config c = ParseConfig(await r.Content.ReadAsStringAsync(cts.Token));
        return c.Bpw == null && v.Bpw != null ? c with { Bpw = v.Bpw } : c;
    }

    /// <summary>Variante nach Data\Models\exl3\ordner laden (Dateien erst als .part, vorhandene gleicher Größe bleiben).</summary>
    public static Task LoadAsync(string repo, Exl3Variant v, string folder, IProgress<(string Text, double Share)> progress, CancellationToken ct) =>
        LlamaModels.LoadAsync(repo, v.Files.Select(f => f.Path).ToList(), p => Path.Combine(folder, p[v.Prefix.Length..].Replace('/', Path.DirectorySeparatorChar)),
                              progress, ct, v.Revision, Paths.Exl3Models);

    // ------------------------------------------------------------------ Versionen

    /// <summary>Installierte exllamav3-Version aus dem dist-info-Ordner der venv („v1.7.0“), oder null.</summary>
    public static string? InstalledVersion()
    {
        try
        {
            string venv = Path.Combine(Paths.TabbyApi, "venv");
            IEnumerable<string> sites = OperatingSystem.IsWindows()
                ? new[] { Path.Combine(venv, "Lib", "site-packages") }
                : Directory.Exists(Path.Combine(venv, "lib")) ? Directory.GetDirectories(Path.Combine(venv, "lib"), "python*").Select(p => Path.Combine(p, "site-packages")) : Array.Empty<string>();
            foreach (string site in sites.Where(Directory.Exists))
                foreach (string d in Directory.GetDirectories(site, "exllamav3-*.dist-info"))
                    if (Regex.Match(Path.GetFileName(d), @"^exllamav3-(\d+(?:\.\d+)*)") is { Success: true } m) return "v" + m.Groups[1].Value;
        }
        catch { }
        return null;
    }

    /// <summary>exllamav3-Version, die TabbyAPI (Zweig main) gerade vorgibt („v1.7.0“), aus dessen pyproject.toml.</summary>
    public static async Task<string?> LatestAsync(HttpClient http)
    {
        string text = await http.GetStringAsync("https://raw.githubusercontent.com/theroyallab/tabbyAPI/main/pyproject.toml");
        return Regex.Matches(text, @"exllamav3/releases/download/v(\d+(?:\.\d+)*)/")
                    .Select(m => m.Groups[1].Value).OrderByDescending(v => v, Comparer<string>.Create(Updater.Compare)).FirstOrDefault() is string v
            ? "v" + v : null;
    }
}
