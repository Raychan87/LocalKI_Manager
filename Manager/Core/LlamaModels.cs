using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Local_KI_Manager;

/// <summary>Eine wählbare GGUF-Variante (bei großen Modellen mehrere Teile "-00001-of-00003").</summary>
internal sealed record GgufVariant(string Label, List<string> FilePaths, long Size, long FirstSize)
{
    public string FirstFile => Path.GetFileName(FilePaths[0]);
    /// <summary>Kurzname der Quantisierung, z. B. "Q4_K_M" oder "UD-IQ3_XXS".</summary>
    public string Quant => System.Text.RegularExpressions.Regex.Match(Label, @"(?i)(UD-)?(I?Q\d[\w]*|BF16|F16|F32|MXFP4\w*)$") is { Success: true } m ? m.Value : Label;
    public override string ToString() => $"{Label}   ({Size / 1e9:0.0} GB{(FilePaths.Count > 1 ? $", {FilePaths.Count} Teile" : "")})";
}

/// <summary>
/// llama.cpp-Modelle hinzufügen: GGUF von Hugging Face laden oder vorhandene Datei aus Data\Models nehmen,
/// dann als Modell in config.yaml eintragen (markierter Abschnitt, Gruppe gpu bzw. cpu).
/// </summary>
internal static class LlamaModels
{
    public const string Marker = "  # --- vom Local KI Manager hinzugefügt (llama.cpp-Modelle) – darf angepasst werden ---";
    public static string ModelFolder => Path.Combine(Paths.Root, "Data", "Models");

    private static readonly HttpClient http = Create();
    public static HttpClient Http => http;

    private static HttpClient Create()
    {
        var h = new HttpClient(new TokenHandler(new SocketsHttpHandler())) { Timeout = Timeout.InfiniteTimeSpan };
        h.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Local_KI_Manager", "1.0"));
        return h;
    }

    /// <summary>
    /// Anmeldung je Dienst, bei jeder Anfrage frisch gelesen (im Manager geänderte Schlüssel gelten sofort):
    /// huggingface.co bekommt HF_TOKEN, civitai.com CIVITAI_TOKEN – nie ein Token an einen anderen Server.
    /// </summary>
    private sealed class TokenHandler : DelegatingHandler
    {
        public TokenHandler(HttpMessageHandler inner) : base(inner) { }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            string host = r.RequestUri?.Host ?? "";
            string? token = host.EndsWith("huggingface.co", StringComparison.OrdinalIgnoreCase) ? AccessKeys.Read("HF_TOKEN")
                          : host.EndsWith("civitai.com", StringComparison.OrdinalIgnoreCase) ? AccessKeys.Read("CIVITAI_TOKEN") : null;
            if (token != null && r.Headers.Authorization == null) r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return base.SendAsync(r, ct);
        }
    }

    /// <summary>"unsloth/Qwen3-8B-GGUF" oder eine huggingface.co-Adresse → "besitzer/repo".</summary>
    public static string? RepoFrom(string input)
    {
        Match m = Regex.Match(input.Trim(), @"(?:huggingface\.co/)?([A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+)");
        return m.Success ? m.Groups[1].Value.TrimEnd('.') : null;
    }

    /// <summary>GGUF-Dateien des Repos: Modell-Varianten (Teile zusammengefasst) und Bild-Projektoren (mmproj).</summary>
    public static async Task<(List<GgufVariant> Models, List<GgufVariant> Mmproj)> FilesAsync(string repo, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        using HttpResponseMessage r = await http.GetAsync($"https://huggingface.co/api/models/{repo}/tree/main?recursive=true", cts.Token);
        if ((int)r.StatusCode is 401 or 403) throw new Exception("Das Repo verlangt eine Anmeldung bei Hugging Face (Lizenz bestätigen, Token als HF_TOKEN setzen).");
        if ((int)r.StatusCode == 404) throw new Exception($"Repo „{repo}“ nicht gefunden.");
        r.EnsureSuccessStatusCode();
        using JsonDocument doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync(cts.Token));

        var files = new List<(string FullPath, long Size)>();
        foreach (JsonElement e in doc.RootElement.EnumerateArray())
        {
            string? path = Json.Text(e, "path");
            if (Json.Text(e, "type") != "file" || path == null || !path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)) continue;
            double size = (Json.Field(e, "lfs") is JsonElement lfs ? Json.Number(lfs, "size") : null) ?? Json.Number(e, "size") ?? 0;
            files.Add((path, (long)size));
        }

        var models2 = new List<GgufVariant>();
        var mmproj = new List<GgufVariant>();
        foreach (var groupName in files.GroupBy(d => Regex.Replace(d.FullPath, @"-\d{5}-of-\d{5}(\.gguf)$", "$1", RegexOptions.IgnoreCase)))
        {
            var parts = groupName.OrderBy(d => d.FullPath).ToList();
            string label = Path.GetFileNameWithoutExtension(groupName.Key);
            if (groupName.Key.Contains('/')) label = groupName.Key[..groupName.Key.LastIndexOf('/')] + "/" + label;
            var v = new GgufVariant(label, parts.Select(t => t.FullPath).ToList(), parts.Sum(t => t.Size), parts[0].Size);
            (Path.GetFileName(groupName.Key).Contains("mmproj", StringComparison.OrdinalIgnoreCase) ? mmproj : models2).Add(v);
        }
        return (models2.OrderBy(v => v.Size).ToList(), mmproj.OrderBy(v => v.Size).ToList());
    }

    /// <summary>
    /// Dateien nach Data\Models (bzw. folder) laden, erst als .part. Vorhandene Datei gleicher Größe wird übersprungen.
    /// targetName darf Unterordner enthalten; revision = Zweig auf Hugging Face (EXL3: einer je Variante).
    /// </summary>
    public static async Task LoadAsync(string repo, IReadOnlyList<string> paths, Func<string, string> targetName,
                                        IProgress<(string Text, double Share)> progress, CancellationToken ct,
                                        string revision = "main", string? folder = null)
    {
        folder ??= ModelFolder;
        Directory.CreateDirectory(folder);
        for (int i = 0; i < paths.Count; i++)
        {
            string target = Path.Combine(folder, targetName(paths[i]));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            string url = $"https://huggingface.co/{repo}/resolve/{Uri.EscapeDataString(revision)}/{string.Join('/', paths[i].Split('/').Select(Uri.EscapeDataString))}";
            using HttpResponseMessage r = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)r.StatusCode is 401 or 403) throw new Exception("Download verweigert – das Modell verlangt eine Anmeldung bei Hugging Face (HF_TOKEN).");
            r.EnsureSuccessStatusCode();
            long total = r.Content.Headers.ContentLength ?? 0;
            if (total > 0 && File.Exists(target) && new FileInfo(target).Length == total) continue;
            string part = target + ".part";
            await using (Stream source = await r.Content.ReadAsStreamAsync(ct))
            await using (FileStream fs = File.Create(part))
            {
                var buffer = new byte[1 << 20];
                long readBytes = 0, latest = 0;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                int n;
                while ((n = await source.ReadAsync(buffer, ct)) > 0)
                {
                    await fs.WriteAsync(buffer.AsMemory(0, n), ct);
                    readBytes += n;
                    if (readBytes - latest > (8 << 20) || readBytes == total)
                    {
                        latest = readBytes;
                        double mbs = readBytes / 1e6 / Math.Max(1, clock.Elapsed.TotalSeconds);
                        string partText = paths.Count > 1 ? $"Teil {i + 1}/{paths.Count}: " : "";
                        double rest = mbs > 0 && total > 0 ? (total - readBytes) / 1e6 / mbs : 0;
                        progress.Report((total > 0
                            ? $"lade {partText}{readBytes / 1e9:0.00} / {total / 1e9:0.00} GB ({100 * readBytes / total} %, {mbs:0} MB/s, noch {TimeSpan.FromSeconds(rest):h\\:mm\\:ss})"
                            : $"lade {partText}{readBytes / 1e9:0.00} GB ({mbs:0} MB/s)",
                            total > 0 ? (i + (double)readBytes / total) / paths.Count : -1));
                    }
                }
            }
            File.Move(part, target, true);
        }
    }

    /// <summary>GGUF-Dateinamen, die config.yaml schon nutzt (-m / --mmproj).</summary>
    public static HashSet<string> Used()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (Match m in Regex.Matches(File.ReadAllText(Paths.SwapConfig), @"(?:-m|--model|--mmproj)\s+(\S+\.gguf)"))
                names.Add(Path.GetFileName(m.Groups[1].Value.Replace('/', '\\')));
        }
        catch { }
        return names;
    }

    /// <summary>GGUF-Dateien in Data\Models, die noch kein Modell nutzt (Zusatzteile und mmproj nicht einzeln).</summary>
    public static List<string> Unused()
    {
        if (!Directory.Exists(ModelFolder)) return new();
        HashSet<string> used = Used();
        return Directory.GetFiles(ModelFolder, "*.gguf")
            .Select(Path.GetFileName).OfType<string>()
            .Where(f => !used.Contains(f) && !f.Contains("mmproj", StringComparison.OrdinalIgnoreCase)
                        && !Regex.IsMatch(f, @"-(?!00001)\d{5}-of-\d{5}\.gguf$", RegexOptions.IgnoreCase))
            .OrderBy(f => f).ToList();
    }

    /// <summary>Vorschlag für die Modell-ID aus dem Dateinamen.</summary>
    public static string SuggestId(string file) =>
        Regex.Replace(Path.GetFileNameWithoutExtension(file), @"-\d{5}-of-\d{5}$", "", RegexOptions.IgnoreCase);

    /// <summary>Neues Modell mit diesen Einstellungen eintragen (Gruppe gpu bzw. cpu). Gibt die ID zurück.</summary>
    public static string AddEntry(string suggestedId, LlamaSettings e, string file, string? origin)
    {
        HashSet<string> ids = ConfigFile.ModelIds(File.ReadAllLines(Paths.SwapConfig));
        string id = ConfigFile.FreeId(suggestedId, ids);
        ConfigFile.Insert(Marker, new[] { (id, e.NewBlock(id, origin, file)) }, e.Placement == Placement.Cpu ? "cpu" : "gpu");
        return id;
    }

    /// <summary>Vorgaben für ein neues Modell.</summary>
    public static LlamaSettings Defaults(string file, string? mmproj, bool gpu, int context) => new()
    {
        ModelPath = "${modelle}/" + file,
        MmprojPath = mmproj == null ? null : "${modelle}/" + mmproj,
        VisionMeta = mmproj != null,
        Placement = gpu ? Placement.Gpu : Placement.Cpu,
        Context = context,
        CacheK = gpu ? "q8_0" : "f16",
        CacheV = gpu ? "q8_0" : "f16",
        FlashAttn = gpu ? "on" : "auto",
        Threads = gpu ? 0 : Math.Clamp(Environment.ProcessorCount / 2, 2, 16),
        Ttl = gpu ? 1800 : 0,
        More = new List<string> { "--jinja" },
        Name = SuggestId(file).Replace('-', ' ').Replace('_', ' '),
    };

    /// <summary>mmproj-Dateien in Data\Models (für die Auswahl „Bildverständnis“).</summary>
    public static List<string> MmprojFiles() =>
        Directory.Exists(ModelFolder)
            ? Directory.GetFiles(ModelFolder, "*.gguf").Select(Path.GetFileName).OfType<string>()
                       .Where(f => f.Contains("mmproj", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f).ToList()
            : new();
}
