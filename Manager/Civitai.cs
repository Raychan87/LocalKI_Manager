using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LokalKI.Tray;

internal sealed class CvDatei
{
    public string Name = "", Url = "";
    public string? Sha256;
    public long Groesse;
    public bool Primaer;
}

internal sealed class CvVersion
{
    public long Id;
    public string Name = "", BaseModel = "";
    public List<string> Trigger = new();
    public List<CvDatei> Dateien = new();
    public List<(string Url, int NsfwStufe)> Bilder = new();
    public DateTime? Datum;
    /// <summary>Unsere Familie (anima, illustrious …) oder null, wenn kein Rezept dazu passt.</summary>
    public string? Familie => Civitai.FamilieVon(BaseModel);
    public CvDatei? Datei => Dateien.FirstOrDefault(d => d.Primaer) ?? Dateien.FirstOrDefault();
}

internal sealed class CvModell
{
    public long Id;
    public string Name = "", Typ = "", Ersteller = "", Beschreibung = "";
    public bool Nsfw;
    public long Downloads, Daumen;
    public List<string> Tags = new();
    public List<CvVersion> Versionen = new();
    public string Seite => $"https://civitai.com/models/{Id}";
}

/// <summary>
/// Civitai-API (öffentlich, ohne Konto): Modelle suchen, Details lesen. Herunterladen geht über die Download-Adresse
/// der Version; manche Modelle verlangen dafür eine Anmeldung → kostenloser API-Key als CIVITAI_TOKEN.
/// </summary>
internal static class Civitai
{
    /// <summary>Unsere Modell-Familie → Basismodell-Namen bei Civitai.</summary>
    public static readonly Dictionary<string, string[]> Basis = new()
    {
        ["anima"] = new[] { "Anima" },
        ["illustrious"] = new[] { "Illustrious", "NoobAI" },
        ["pony"] = new[] { "Pony" },
        ["krea2"] = new[] { "Krea 2" },
        ["moss"] = new[] { "MOSS Image" },
        ["flux2klein"] = new[] { "Flux.2 Klein 4B" },
        ["zimage"] = new[] { "ZImageTurbo" },
        ["ernie"] = new[] { "Ernie" },
    };

    public static string? FamilieVon(string baseModel) =>
        Basis.FirstOrDefault(x => x.Value.Contains(baseModel, StringComparer.OrdinalIgnoreCase)).Key;

    /// <summary>Kategorie bei Civitai (Tag) → unsere Art (kind). "character" legt eine Figur statt eines Extras an.</summary>
    public static readonly (string Tag, string Art, string Anzeige)[] Kategorien =
    {
        ("", "", "Alle Arten"), ("style", "style", "Stil"), ("clothing", "clothing", "Kleidung"), ("character", "character", "Charakter (→ Figur)"),
        ("poses", "pose", "Pose"), ("action", "action", "Aktion"), ("background", "background", "Hintergrund"),
        ("buildings", "building", "Gebäude"), ("vehicle", "vehicle", "Fahrzeug"), ("objects", "object", "Objekt"),
        ("concept", "concept", "Konzept"), ("assets", "asset", "Asset"),
    };

    public static string ArtAusTags(IEnumerable<string> tags)
    {
        var t = tags.Select(x => x.ToLowerInvariant()).ToHashSet();
        foreach (var (tag, art, _) in Kategorien.Skip(1))
            if (t.Contains(tag) || t.Contains(tag.TrimEnd('s'))) return art;
        return "other";
    }

    private static HttpClient Http => LlamaModelle.Http;

    /// <summary>LoRAs suchen. familien = unsere Familien (leer = alle), tag = Civitai-Kategorie.</summary>
    public static async Task<(List<CvModell> Liste, string? Weiter)> SuchenAsync(string text, string tag, IEnumerable<string> familien,
                                                                              string sortierung, bool nsfw, string? weiter, CancellationToken ct)
    {
        string url = weiter ?? Adresse(text, tag, familien, sortierung, nsfw);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(40));
        using HttpResponseMessage r = await Http.GetAsync(url, cts.Token);
        r.EnsureSuccessStatusCode();
        using JsonDocument doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync(cts.Token));
        var liste = new List<CvModell>();
        if (Json.Feld(doc.RootElement, "items") is JsonElement items && items.ValueKind == JsonValueKind.Array)
            foreach (JsonElement m in items.EnumerateArray()) liste.Add(Lesen(m));
        string? naechste = Json.Feld(doc.RootElement, "metadata") is JsonElement md ? Json.Text(md, "nextPage") : null;
        return (liste, naechste);
    }

    private static string Adresse(string text, string tag, IEnumerable<string> familien, string sortierung, bool nsfw)
    {
        var q = new List<string> { "limit=40", "types=LORA", "types=LoCon", "types=DoRA", "sort=" + Uri.EscapeDataString(sortierung) };
        if (!string.IsNullOrWhiteSpace(text)) q.Add("query=" + Uri.EscapeDataString(text.Trim()));
        if (tag.Length > 0) q.Add("tag=" + Uri.EscapeDataString(tag));
        foreach (string f in familien)
            foreach (string b in Basis.GetValueOrDefault(f) ?? Array.Empty<string>()) q.Add("baseModels=" + Uri.EscapeDataString(b));
        if (!nsfw) q.Add("nsfw=false");
        return "https://civitai.com/api/v1/models?" + string.Join("&", q);
    }

    /// <summary>Modell-ID aus einer Adresse wie civitai.com/models/2988535/…?modelVersionId=3396789.</summary>
    public static (long Modell, long? Version)? AusAdresse(string text)
    {
        Match m = Regex.Match(text, @"civitai\.(?:com|green)/models/(\d+)(?:[^?\s]*\?(?:.*&)?modelVersionId=(\d+))?");
        if (!m.Success) return null;
        return (long.Parse(m.Groups[1].Value), m.Groups[2].Success ? long.Parse(m.Groups[2].Value) : null);
    }

    public static async Task<CvModell> ModellAsync(long id, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        using HttpResponseMessage r = await Http.GetAsync($"https://civitai.com/api/v1/models/{id}", cts.Token);
        if ((int)r.StatusCode == 404) throw new Exception($"Modell {id} gibt es auf Civitai nicht (mehr).");
        r.EnsureSuccessStatusCode();
        using JsonDocument doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync(cts.Token));
        return Lesen(doc.RootElement);
    }

    private static CvModell Lesen(JsonElement m)
    {
        var x = new CvModell
        {
            Id = (long)(Json.Zahl(m, "id") ?? 0), Name = Json.Text(m, "name") ?? "", Typ = Json.Text(m, "type") ?? "",
            Nsfw = Json.Feld(m, "nsfw") is JsonElement n && n.ValueKind == JsonValueKind.True, Tags = Json.Liste(m, "tags").ToList(),
            Beschreibung = OhneHtml(Json.Text(m, "description") ?? ""),
        };
        if (Json.Feld(m, "creator") is JsonElement c) x.Ersteller = Json.Text(c, "username") ?? "";
        if (Json.Feld(m, "stats") is JsonElement s)
        {
            x.Downloads = (long)(Json.Zahl(s, "downloadCount") ?? 0);
            x.Daumen = (long)(Json.Zahl(s, "thumbsUpCount") ?? 0);
        }
        if (Json.Feld(m, "modelVersions") is JsonElement vs && vs.ValueKind == JsonValueKind.Array)
            foreach (JsonElement v in vs.EnumerateArray())
            {
                var ver = new CvVersion
                {
                    Id = (long)(Json.Zahl(v, "id") ?? 0), Name = Json.Text(v, "name") ?? "", BaseModel = Json.Text(v, "baseModel") ?? "",
                    Trigger = Json.Liste(v, "trainedWords").Select(t => t.Trim().TrimEnd(',')).Where(t => t.Length > 0).ToList(),
                };
                if (DateTime.TryParse(Json.Text(v, "createdAt"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out DateTime d)) ver.Datum = d.ToLocalTime();
                if (Json.Feld(v, "files") is JsonElement fs && fs.ValueKind == JsonValueKind.Array)
                    foreach (JsonElement f in fs.EnumerateArray())
                    {
                        if (Json.Text(f, "type") is string typ && typ != "Model") continue;
                        ver.Dateien.Add(new CvDatei
                        {
                            Name = Json.Text(f, "name") ?? "", Url = Json.Text(f, "downloadUrl") ?? "",
                            Groesse = (long)((Json.Zahl(f, "sizeKB") ?? 0) * 1024),
                            Sha256 = Json.Feld(f, "hashes") is JsonElement h ? Json.Text(h, "SHA256")?.ToLowerInvariant() : null,
                            Primaer = Json.Feld(f, "primary") is JsonElement p && p.ValueKind == JsonValueKind.True,
                        });
                    }
                if (Json.Feld(v, "images") is JsonElement bs && bs.ValueKind == JsonValueKind.Array)
                    foreach (JsonElement b in bs.EnumerateArray())
                        if (Json.Text(b, "type") is null or "image" && Json.Text(b, "url") is string u)
                            ver.Bilder.Add((u, (int)(Json.Zahl(b, "nsfwLevel") ?? 1)));
                x.Versionen.Add(ver);
            }
        return x;
    }

    /// <summary>Vorschaubild in kleiner Größe laden (Civitai skaliert über "/width=…/" im Pfad).</summary>
    public static async Task<Image?> VorschauAsync(string url, CancellationToken ct)
    {
        try
        {
            string klein = Regex.Replace(url, @"/(original=true|width=\d+)/", "/width=450/");
            if (klein == url) klein = Regex.Replace(url, @"/([^/]+)$", "/width=450/$1");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(20));
            byte[] daten = await Http.GetByteArrayAsync(klein, cts.Token);
            using var ms = new MemoryStream(daten);
            using var bild = Image.FromStream(ms);
            return new Bitmap(bild);
        }
        catch { return null; }
    }

    private static string OhneHtml(string html)
    {
        string t = Regex.Replace(html, @"<(br|/p|/li|/h\d)\s*/?>", "\n", RegexOptions.IgnoreCase);
        t = Regex.Replace(t, "<[^>]+>", "");
        t = System.Net.WebUtility.HtmlDecode(t);
        t = Regex.Replace(t, @"[ \t]+", " ");
        t = Regex.Replace(t, @"\n\s*\n+", "\n\n");
        return t.Trim();
    }

    /// <summary>Kurzname für Ordner und Parameter: "French Maid Dress" → "french_maid_dress".</summary>
    public static string Kurzname(string name)
    {
        string n = name.ToLowerInvariant()
            .Replace("ä", "ae").Replace("ö", "oe").Replace("ü", "ue").Replace("ß", "ss");
        n = Regex.Replace(n, @"\(.*?\)|\[.*?\]", " ");
        n = Regex.Replace(n, "[^a-z0-9]+", "_").Trim('_');
        if (n.Length > 40) n = n[..40].TrimEnd('_');
        return n.Length > 0 ? n : "extra";
    }
}
