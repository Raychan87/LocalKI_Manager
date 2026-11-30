using System.Globalization;
using System.Text.Json;

namespace LokalKI.Tray;

/// <summary>Ein Modell-Repo auf Hugging Face mit den Angaben, die die API ohne Download liefert.</summary>
internal sealed class HfModell
{
    public string Id = "";
    public long Downloads, Likes, Parameter, Speicher;
    public DateTime? Geaendert;
    public string? Aufgabe, Architektur, Vorlage, Lizenz, Basis;
    public int Kontext;
    public bool Gesperrt;
    public List<string> Tags = new();

    /// <summary>Versteht Bilder laut Aufgabe/Tags (die mmproj-Datei entscheidet am Ende).</summary>
    public bool Bild => Aufgabe is "image-text-to-text" or "visual-question-answering" or "any-to-any" or "video-text-to-text"
                        || Tags.Any(t => t is "vision" or "multimodal" or "image-text-to-text");
    public bool Audio => Aufgabe is "audio-text-to-text" or "any-to-any" || Tags.Contains("audio");
    public bool Werkzeuge => Vorlage != null && System.Text.RegularExpressions.Regex.IsMatch(Vorlage, @"\btools\b");
    public bool Denken => Vorlage != null && System.Text.RegularExpressions.Regex.IsMatch(Vorlage, @"<think>|enable_thinking|reasoning_content", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    public string AufgabeText => Aufgabe switch
    {
        "text-generation" => "Text",
        "image-text-to-text" => "Bild + Text",
        "any-to-any" => "Bild/Audio + Text",
        "audio-text-to-text" => "Audio + Text",
        "video-text-to-text" => "Video + Text",
        "visual-question-answering" => "Bild + Text",
        null => "unbekannt",
        _ => Aufgabe!,
    };
}

internal static class HuggingFace
{
    private const string Felder = "&expand[]=pipeline_tag&expand[]=downloads&expand[]=likes&expand[]=lastModified&expand[]=gguf&expand[]=tags";

    private static HttpClient Http => LlamaModelle.Http;

    /// <summary>GGUF-Repos suchen; sortierung: downloads, likes, lastModified, trendingScore.</summary>
    public static async Task<List<HfModell>> SuchenAsync(string text, string sortierung, CancellationToken ct)
    {
        string url = $"https://huggingface.co/api/models?search={Uri.EscapeDataString(text.Trim())}&filter=gguf&sort={sortierung}&direction=-1&limit=40{Felder}";
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        using HttpResponseMessage r = await Http.GetAsync(url, cts.Token);
        r.EnsureSuccessStatusCode();
        using JsonDocument doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync(cts.Token));
        return doc.RootElement.EnumerateArray().Select(Lesen).ToList();
    }

    /// <summary>Angaben zu einem Repo (inkl. Lizenz und Basismodell).</summary>
    public static async Task<HfModell> InfoAsync(string repo, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        using HttpResponseMessage r = await Http.GetAsync($"https://huggingface.co/api/models/{repo}?{Felder[1..]}&expand[]=cardData&expand[]=gated&expand[]=baseModels", cts.Token);
        if ((int)r.StatusCode is 401 or 403) throw new Exception("Das Repo verlangt eine Anmeldung bei Hugging Face (Lizenz bestätigen, Token als HF_TOKEN setzen).");
        if ((int)r.StatusCode == 404) throw new Exception($"Repo „{repo}“ nicht gefunden.");
        r.EnsureSuccessStatusCode();
        using JsonDocument doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync(cts.Token));
        HfModell m = Lesen(doc.RootElement);

        // Basismodell: bei GGUF-Repos steht die eigentliche Aufgabe (Bild/Text) oft nur dort
        if (m.Basis != null && (m.Aufgabe == null || m.Aufgabe == "text-generation"))
        {
            try
            {
                using var c2 = CancellationTokenSource.CreateLinkedTokenSource(ct);
                c2.CancelAfter(TimeSpan.FromSeconds(10));
                using HttpResponseMessage rb = await Http.GetAsync($"https://huggingface.co/api/models/{m.Basis}?expand[]=pipeline_tag", c2.Token);
                if (rb.IsSuccessStatusCode)
                {
                    using JsonDocument db = JsonDocument.Parse(await rb.Content.ReadAsStringAsync(c2.Token));
                    string? aufgabe = Json.Text(db.RootElement, "pipeline_tag");
                    if (aufgabe != null && aufgabe != "text-generation") m.Aufgabe = aufgabe;
                    else m.Aufgabe ??= aufgabe;
                }
            }
            catch { }
        }
        return m;
    }

    private static HfModell Lesen(JsonElement e)
    {
        var m = new HfModell
        {
            Id = Json.Text(e, "id") ?? "",
            Downloads = (long)(Json.Zahl(e, "downloads") ?? 0),
            Likes = (long)(Json.Zahl(e, "likes") ?? 0),
            Aufgabe = Json.Text(e, "pipeline_tag"),
            Tags = Json.Liste(e, "tags").ToList(),
        };
        if (DateTime.TryParse(Json.Text(e, "lastModified"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out DateTime d)) m.Geaendert = d.ToLocalTime();
        if (Json.Feld(e, "gguf") is JsonElement g)
        {
            m.Parameter = (long)(Json.Zahl(g, "total") ?? 0);
            m.Architektur = Json.Text(g, "architecture");
            m.Kontext = (int)(Json.Zahl(g, "context_length") ?? 0);
            m.Vorlage = Json.Text(g, "chat_template");
            m.Speicher = (long)(Json.Zahl(g, "totalFileSize") ?? 0);
        }
        string? gated = Json.Text(e, "gated");
        m.Gesperrt = gated != null && gated != "false";
        if (Json.Feld(e, "cardData") is JsonElement card)
        {
            m.Lizenz = Json.Text(card, "license_name") ?? Json.Text(card, "license");
            m.Basis = Json.Liste(card, "base_model").FirstOrDefault();
        }
        m.Lizenz ??= m.Tags.FirstOrDefault(t => t.StartsWith("license:"))?[8..];
        m.Basis ??= m.Tags.FirstOrDefault(t => t.StartsWith("base_model:") && !t.StartsWith("base_model:quantized:") && t.Count(c => c == ':') == 1)?[11..];
        return m;
    }

    /// <summary>GGUF-Kopf einer Datei im Repo lesen, ohne sie ganz zu laden (bricht nach dem Kopf ab).</summary>
    public static async Task<GgufInfo> KopfAsync(string repo, string pfad, long teilGroesse, long gesamt, CancellationToken ct)
    {
        string url = $"https://huggingface.co/{repo}/resolve/main/{string.Join('/', pfad.Split('/').Select(Uri.EscapeDataString))}";
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(90));
        using var anfrage = new HttpRequestMessage(HttpMethod.Get, url);
        anfrage.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, Math.Min(teilGroesse, 64L << 20) - 1);
        using HttpResponseMessage r = await Http.SendAsync(anfrage, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        if ((int)r.StatusCode is 401 or 403) throw new Exception("Zugriff verweigert (HF_TOKEN nötig).");
        r.EnsureSuccessStatusCode();
        await using Stream s = await r.Content.ReadAsStreamAsync(cts.Token);
        using var gepuffert = new BufferedStream(s, 1 << 20);
        using var reg = cts.Token.Register(() => { try { s.Dispose(); } catch { } });
        return await Task.Run(() => Gguf.Parsen(gepuffert, teilGroesse, gesamt), cts.Token);
    }

    public static string Zahl(long n) => n >= 1_000_000 ? $"{n / 1e6:0.#} Mio" : n >= 1000 ? $"{n / 1e3:0.#}k" : n.ToString();
}
