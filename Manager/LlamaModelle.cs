using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LokalKI.Tray;

/// <summary>Eine wählbare GGUF-Variante (bei großen Modellen mehrere Teile "-00001-of-00003").</summary>
internal sealed record GgufVariante(string Anzeige, List<string> Pfade, long Groesse, long ErsteGroesse)
{
    public string ErsteDatei => Path.GetFileName(Pfade[0]);
    /// <summary>Kurzname der Quantisierung, z. B. "Q4_K_M" oder "UD-IQ3_XXS".</summary>
    public string Quant => System.Text.RegularExpressions.Regex.Match(Anzeige, @"(?i)(UD-)?(I?Q\d[\w]*|BF16|F16|F32|MXFP4\w*)$") is { Success: true } m ? m.Value : Anzeige;
    public override string ToString() => $"{Anzeige}   ({Groesse / 1e9:0.0} GB{(Pfade.Count > 1 ? $", {Pfade.Count} Teile" : "")})";
}

/// <summary>
/// llama.cpp-Modelle hinzufügen: GGUF von Hugging Face laden oder vorhandene Datei aus Data\Models nehmen,
/// dann als Modell in config.yaml eintragen (markierter Abschnitt, Gruppe gpu bzw. cpu).
/// </summary>
internal static class LlamaModelle
{
    public const string Markierung = "  # --- vom Local KI Manager hinzugefügt (llama.cpp-Modelle) – darf angepasst werden ---";
    public static string ModellOrdner => Path.Combine(Pfade.Root, "Data", "Models");

    private static readonly HttpClient http = Erzeugen();
    public static HttpClient Http => http;

    private static HttpClient Erzeugen()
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
        public TokenHandler(HttpMessageHandler innen) : base(innen) { }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            string host = r.RequestUri?.Host ?? "";
            string? token = host.EndsWith("huggingface.co", StringComparison.OrdinalIgnoreCase) ? ZugaengeDialog.Lesen("HF_TOKEN")
                          : host.EndsWith("civitai.com", StringComparison.OrdinalIgnoreCase) ? ZugaengeDialog.Lesen("CIVITAI_TOKEN") : null;
            if (token != null && r.Headers.Authorization == null) r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return base.SendAsync(r, ct);
        }
    }

    /// <summary>"unsloth/Qwen3-8B-GGUF" oder eine huggingface.co-Adresse → "besitzer/repo".</summary>
    public static string? RepoAus(string eingabe)
    {
        Match m = Regex.Match(eingabe.Trim(), @"(?:huggingface\.co/)?([A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+)");
        return m.Success ? m.Groups[1].Value.TrimEnd('.') : null;
    }

    /// <summary>GGUF-Dateien des Repos: Modell-Varianten (Teile zusammengefasst) und Bild-Projektoren (mmproj).</summary>
    public static async Task<(List<GgufVariante> Modelle, List<GgufVariante> Mmproj)> DateienAsync(string repo, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        using HttpResponseMessage r = await http.GetAsync($"https://huggingface.co/api/models/{repo}/tree/main?recursive=true", cts.Token);
        if ((int)r.StatusCode is 401 or 403) throw new Exception("Das Repo verlangt eine Anmeldung bei Hugging Face (Lizenz bestätigen, Token als HF_TOKEN setzen).");
        if ((int)r.StatusCode == 404) throw new Exception($"Repo „{repo}“ nicht gefunden.");
        r.EnsureSuccessStatusCode();
        using JsonDocument doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync(cts.Token));

        var dateien = new List<(string Pfad, long Groesse)>();
        foreach (JsonElement e in doc.RootElement.EnumerateArray())
        {
            string? pfad = Json.Text(e, "path");
            if (Json.Text(e, "type") != "file" || pfad == null || !pfad.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)) continue;
            double groesse = (Json.Feld(e, "lfs") is JsonElement lfs ? Json.Zahl(lfs, "size") : null) ?? Json.Zahl(e, "size") ?? 0;
            dateien.Add((pfad, (long)groesse));
        }

        var modelle = new List<GgufVariante>();
        var mmproj = new List<GgufVariante>();
        foreach (var gruppe in dateien.GroupBy(d => Regex.Replace(d.Pfad, @"-\d{5}-of-\d{5}(\.gguf)$", "$1", RegexOptions.IgnoreCase)))
        {
            var teile = gruppe.OrderBy(d => d.Pfad).ToList();
            string anzeige = Path.GetFileNameWithoutExtension(gruppe.Key);
            if (gruppe.Key.Contains('/')) anzeige = gruppe.Key[..gruppe.Key.LastIndexOf('/')] + "/" + anzeige;
            var v = new GgufVariante(anzeige, teile.Select(t => t.Pfad).ToList(), teile.Sum(t => t.Groesse), teile[0].Groesse);
            (Path.GetFileName(gruppe.Key).Contains("mmproj", StringComparison.OrdinalIgnoreCase) ? mmproj : modelle).Add(v);
        }
        return (modelle.OrderBy(v => v.Groesse).ToList(), mmproj.OrderBy(v => v.Groesse).ToList());
    }

    /// <summary>Dateien nach Data\Models laden (erst als .part). Vorhandene Datei gleicher Größe wird übersprungen.</summary>
    public static async Task LadenAsync(string repo, IReadOnlyList<string> pfade, Func<string, string> zielName,
                                        IProgress<(string Text, double Anteil)> fortschritt, CancellationToken ct)
    {
        Directory.CreateDirectory(ModellOrdner);
        for (int i = 0; i < pfade.Count; i++)
        {
            string ziel = Path.Combine(ModellOrdner, zielName(pfade[i]));
            string url = $"https://huggingface.co/{repo}/resolve/main/{string.Join('/', pfade[i].Split('/').Select(Uri.EscapeDataString))}";
            using HttpResponseMessage r = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)r.StatusCode is 401 or 403) throw new Exception("Download verweigert – das Modell verlangt eine Anmeldung bei Hugging Face (HF_TOKEN).");
            r.EnsureSuccessStatusCode();
            long gesamt = r.Content.Headers.ContentLength ?? 0;
            if (gesamt > 0 && File.Exists(ziel) && new FileInfo(ziel).Length == gesamt) continue;
            string teil = ziel + ".part";
            await using (Stream quelle = await r.Content.ReadAsStreamAsync(ct))
            await using (FileStream fs = File.Create(teil))
            {
                var puffer = new byte[1 << 20];
                long gelesen = 0, letzte = 0;
                var uhr = System.Diagnostics.Stopwatch.StartNew();
                int n;
                while ((n = await quelle.ReadAsync(puffer, ct)) > 0)
                {
                    await fs.WriteAsync(puffer.AsMemory(0, n), ct);
                    gelesen += n;
                    if (gelesen - letzte > (8 << 20) || gelesen == gesamt)
                    {
                        letzte = gelesen;
                        double mbs = gelesen / 1e6 / Math.Max(1, uhr.Elapsed.TotalSeconds);
                        string teilText = pfade.Count > 1 ? $"Teil {i + 1}/{pfade.Count}: " : "";
                        double rest = mbs > 0 && gesamt > 0 ? (gesamt - gelesen) / 1e6 / mbs : 0;
                        fortschritt.Report((gesamt > 0
                            ? $"lade {teilText}{gelesen / 1e9:0.00} / {gesamt / 1e9:0.00} GB ({100 * gelesen / gesamt} %, {mbs:0} MB/s, noch {TimeSpan.FromSeconds(rest):h\\:mm\\:ss})"
                            : $"lade {teilText}{gelesen / 1e9:0.00} GB ({mbs:0} MB/s)",
                            gesamt > 0 ? (i + (double)gelesen / gesamt) / pfade.Count : -1));
                    }
                }
            }
            File.Move(teil, ziel, true);
        }
    }

    /// <summary>GGUF-Dateinamen, die config.yaml schon nutzt (-m / --mmproj).</summary>
    public static HashSet<string> Genutzt()
    {
        var namen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (Match m in Regex.Matches(File.ReadAllText(Pfade.SwapConfig), @"(?:-m|--model|--mmproj)\s+(\S+\.gguf)"))
                namen.Add(Path.GetFileName(m.Groups[1].Value.Replace('/', '\\')));
        }
        catch { }
        return namen;
    }

    /// <summary>GGUF-Dateien in Data\Models, die noch kein Modell nutzt (Zusatzteile und mmproj nicht einzeln).</summary>
    public static List<string> Unbenutzt()
    {
        if (!Directory.Exists(ModellOrdner)) return new();
        HashSet<string> genutzt = Genutzt();
        return Directory.GetFiles(ModellOrdner, "*.gguf")
            .Select(Path.GetFileName).OfType<string>()
            .Where(f => !genutzt.Contains(f) && !f.Contains("mmproj", StringComparison.OrdinalIgnoreCase)
                        && !Regex.IsMatch(f, @"-(?!00001)\d{5}-of-\d{5}\.gguf$", RegexOptions.IgnoreCase))
            .OrderBy(f => f).ToList();
    }

    /// <summary>Vorschlag für die Modell-ID aus dem Dateinamen.</summary>
    public static string IdVorschlag(string datei) =>
        Regex.Replace(Path.GetFileNameWithoutExtension(datei), @"-\d{5}-of-\d{5}$", "", RegexOptions.IgnoreCase);

    /// <summary>Neues Modell mit diesen Einstellungen eintragen (Gruppe gpu bzw. cpu). Gibt die ID zurück.</summary>
    public static string Eintragen(string idVorschlag, LlamaEinstellungen e, string datei, string? herkunft)
    {
        HashSet<string> ids = ConfigDatei.ModellIds(File.ReadAllLines(Pfade.SwapConfig));
        string id = ConfigDatei.FreieId(idVorschlag, ids);
        ConfigDatei.Einfuegen(Markierung, new[] { (id, e.NeuerBlock(id, herkunft, datei)) }, e.Ort == Ort.Cpu ? "cpu" : "gpu");
        return id;
    }

    /// <summary>Vorgaben für ein neues Modell.</summary>
    public static LlamaEinstellungen Vorgabe(string datei, string? mmproj, bool gpu, int kontext) => new()
    {
        ModellPfad = "${modelle}/" + datei,
        MmprojPfad = mmproj == null ? null : "${modelle}/" + mmproj,
        BilderMeta = mmproj != null,
        Ort = gpu ? Ort.Gpu : Ort.Cpu,
        Kontext = kontext,
        CacheK = gpu ? "q8_0" : "f16",
        CacheV = gpu ? "q8_0" : "f16",
        FlashAttn = gpu ? "on" : "auto",
        Threads = gpu ? 0 : Math.Clamp(Environment.ProcessorCount / 2, 2, 16),
        Ttl = gpu ? 1800 : 0,
        Weitere = new List<string> { "--jinja" },
        Name = IdVorschlag(datei).Replace('-', ' ').Replace('_', ' '),
    };

    /// <summary>mmproj-Dateien in Data\Models (für die Auswahl „Bildverständnis“).</summary>
    public static List<string> MmprojDateien() =>
        Directory.Exists(ModellOrdner)
            ? Directory.GetFiles(ModellOrdner, "*.gguf").Select(Path.GetFileName).OfType<string>()
                       .Where(f => f.Contains("mmproj", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f).ToList()
            : new();
}
