using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LokalKI.Tray;

/// <summary>Ein einstellbarer Knoten eines Rezept-Workflows (KSampler, Scheduler …) mit Original- und eigenen Werten.</summary>
internal sealed class BvSampler
{
    public string Workflow = "", Id = "", Typ = "", Titel = "";
    public Dictionary<string, object> Werte = new(), Lokal = new();
}

internal sealed class BvRezept
{
    public string Name = "", Ordner = "", Bereich = "", Titel = "", Wofuer = "", PromptHinweis = "", Modell = "", Familie = "", Stufe = "", Status = "";
    public bool Nsfw, StandardRezept, Standard, Aus, Eingabebild, Eigen;
    public string StandardStil = "", StandardStilRezept = "";
    public List<string> Stile = new(), EigeneStile = new(), Dateien = new(), ZusatzFehlt = new();
    public List<BvSampler> Sampler = new();
}

internal sealed class BvDatei
{
    public string Schluessel = "", Ordner = "", Datei = "", Pfad = "";
    public string? Url, Seite, Lizenz, Sha256;
    public bool Vorhanden;
    public long Groesse;
    public List<string> Rezepte = new(), Figuren = new(), Extras = new();
    public string Name => Path.GetFileName(Datei.Replace('/', '\\'));
    /// <summary>Gehört zu ComfyUI selbst (Vorschau-Decoder, Konfiguration) – nicht löschen.</summary>
    public bool Intern => Ordner is "vae_approx" or "configs";
    public bool Genutzt => Rezepte.Count > 0 || Figuren.Count > 0 || Extras.Count > 0;
}

internal sealed class BvLora
{
    public string Familie = "", Datei = "", Trigger = "", Schluessel = "", Quelle = "";
    public double Staerke = 1;
    public bool Vorhanden;
}

internal sealed class BvFigur
{
    public string Name = "", Ordner = "", Anzeige = "";
    public string? Referenz;
    public List<BvLora> Loras = new();
    public string Datei => Path.Combine(Ordner, "figur.json");
}

/// <summary>Ein Extra: Stil-, Kleidungs-, Pose-, Gebäude-LoRA … (ComfyUI-MCP\extras\&lt;name&gt;\extra.json).</summary>
internal sealed class BvExtra
{
    public string Name = "", Ordner = "", Anzeige = "", Art = "";
    public List<BvLora> Loras = new();
    public string Datei => Path.Combine(Ordner, "extra.json");
}

internal sealed class BvDaten
{
    public string ModelsOrdner = "";
    public Dictionary<string, string> Bereiche = new();
    public List<BvRezept> Rezepte = new();
    public Dictionary<string, BvDatei> Dateien = new(StringComparer.OrdinalIgnoreCase);
    public List<BvFigur> Figuren = new();
    public List<BvExtra> Extras = new();
    public Dictionary<string, string> ExtraArten = new();

    /// <summary>Familien, für die mindestens ein eingeschaltetes Rezept alle Dateien hat.</summary>
    public List<string> Familien => Rezepte.Where(r => !r.Aus && DateienVon(r).All(d => d.Vorhanden)).Select(r => r.Familie).Distinct().OrderBy(f => f).ToList();

    public IEnumerable<BvDatei> DateienVon(BvRezept r) => r.Dateien.Select(k => Dateien.GetValueOrDefault(k)).OfType<BvDatei>();
    public IEnumerable<BvDatei> Fehlend => Dateien.Values.Where(d => !d.Vorhanden);
}

/// <summary>
/// Daten für „Bilder &amp; Rezepte“: kommen vom Bild-MCP (comfy_mcp.py --verwaltung – dort stehen die Regeln, welche
/// Dateien ein Workflow braucht). Eigene Rezept-Anpassungen gehen nach ComfyUI-MCP\rezepte.lokal.json (nicht im Repo),
/// Figuren werden direkt in ihrer figur.json geändert.
/// </summary>
internal static class BildVerwaltung
{
    public static string LokalDatei => Path.Combine(Pfade.Mcp, "rezepte.lokal.json");

    public static readonly string[] Sampler =
    {
        "euler", "euler_ancestral", "euler_cfg_pp", "heun", "dpm_2", "dpm_2_ancestral", "lms", "dpmpp_2s_ancestral", "dpmpp_sde",
        "dpmpp_2m", "dpmpp_2m_sde", "dpmpp_3m_sde", "res_multistep", "er_sde", "seeds_2", "seeds_3", "lcm", "uni_pc", "ddim", "deis", "ipndm",
    };

    public static readonly string[] Scheduler = { "simple", "normal", "karras", "exponential", "sgm_uniform", "beta", "linear_quadratic", "kl_optimal", "ddim_uniform" };

    public static async Task<BvDaten> LesenAsync()
    {
        var psi = new ProcessStartInfo(Pfade.Python)
        {
            WorkingDirectory = Pfade.Mcp, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (string a in new[] { "-I", "-X", "utf8", Path.Combine(Pfade.Mcp, "comfy_mcp.py"), "--verwaltung" }) psi.ArgumentList.Add(a);
        using Process p = Process.Start(psi) ?? throw new Exception("Python von ComfyUI startet nicht");
        Task<string> aus = p.StandardOutput.ReadToEndAsync();
        Task<string> err = p.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(120000);
        await p.WaitForExitAsync(cts.Token);
        string text = await aus;
        if (p.ExitCode != 0 || !text.TrimStart().StartsWith('{'))
            throw new Exception("Bild-MCP meldet einen Fehler: " + (await err).Trim().Split('\n').LastOrDefault());
        return Parsen(text);
    }

    private static BvDaten Parsen(string text)
    {
        using JsonDocument doc = JsonDocument.Parse(text);
        JsonElement w = doc.RootElement;
        var d = new BvDaten { ModelsOrdner = Json.Text(w, "models_ordner") ?? "" };
        if (Json.Feld(w, "bereiche") is JsonElement b && b.ValueKind == JsonValueKind.Object)
            foreach (JsonProperty x in b.EnumerateObject()) d.Bereiche[x.Name] = x.Value.GetString() ?? "";

        static bool Wahr(JsonElement e, string n) => Json.Feld(e, n) is JsonElement v && v.ValueKind == JsonValueKind.True;
        static Dictionary<string, object> Werte(JsonElement? e)
        {
            var w = new Dictionary<string, object>();
            if (e is JsonElement o && o.ValueKind == JsonValueKind.Object)
                foreach (JsonProperty p in o.EnumerateObject())
                    w[p.Name] = p.Value.ValueKind == JsonValueKind.Number ? p.Value.GetDouble() : (object)(p.Value.ToString());
            return w;
        }

        if (Json.Feld(w, "rezepte") is JsonElement rz && rz.ValueKind == JsonValueKind.Array)
            foreach (JsonElement x in rz.EnumerateArray())
            {
                var r = new BvRezept
                {
                    Name = Json.Text(x, "name") ?? "?", Ordner = Json.Text(x, "ordner") ?? "", Bereich = Json.Text(x, "bereich") ?? "",
                    Titel = Json.Text(x, "titel") ?? "", Wofuer = Json.Text(x, "wofuer") ?? "", PromptHinweis = Json.Text(x, "prompt_hinweis") ?? "",
                    Modell = Json.Text(x, "modell") ?? "", Familie = Json.Text(x, "familie") ?? "", Stufe = Json.Text(x, "stufe") ?? "",
                    Status = Json.Text(x, "status") ?? "", Nsfw = Wahr(x, "nsfw"), StandardRezept = Wahr(x, "standard_rezept"),
                    Standard = Wahr(x, "standard"), Aus = Wahr(x, "aus"), Eingabebild = Wahr(x, "eingabebild"),
                    Stile = Json.Liste(x, "stile").ToList(), Dateien = Json.Liste(x, "dateien").ToList(), ZusatzFehlt = Json.Liste(x, "zusatz_fehlt").ToList(),
                    EigeneStile = Json.Liste(x, "eigene_stile").ToList(), StandardStil = Json.Text(x, "standard_stil") ?? "",
                    StandardStilRezept = Json.Text(x, "standard_stil_rezept") ?? "", Eigen = Wahr(x, "eigen"),
                };
                if (Json.Feld(x, "sampler") is JsonElement sa && sa.ValueKind == JsonValueKind.Array)
                    foreach (JsonElement s in sa.EnumerateArray())
                        r.Sampler.Add(new BvSampler
                        {
                            Workflow = Json.Text(s, "workflow") ?? "workflow.json", Id = Json.Text(s, "id") ?? "", Typ = Json.Text(s, "typ") ?? "",
                            Titel = Json.Text(s, "titel") ?? "", Werte = Werte(Json.Feld(s, "werte")), Lokal = Werte(Json.Feld(s, "lokal")),
                        });
                d.Rezepte.Add(r);
            }

        if (Json.Feld(w, "dateien") is JsonElement df && df.ValueKind == JsonValueKind.Object)
            foreach (JsonProperty x in df.EnumerateObject())
            {
                JsonElement v = x.Value;
                d.Dateien[x.Name] = new BvDatei
                {
                    Schluessel = x.Name, Ordner = Json.Text(v, "ordner") ?? "", Datei = Json.Text(v, "datei") ?? "", Pfad = Json.Text(v, "pfad") ?? "",
                    Url = Json.Text(v, "url"), Seite = Json.Text(v, "seite"), Lizenz = Json.Text(v, "lizenz"), Sha256 = Json.Text(v, "sha256"),
                    Vorhanden = Wahr(v, "vorhanden"), Groesse = (long)(Json.Zahl(v, "groesse") ?? 0),
                    Rezepte = Json.Liste(v, "rezepte").ToList(), Figuren = Json.Liste(v, "figuren").ToList(), Extras = Json.Liste(v, "extras").ToList(),
                };
            }

        if (Json.Feld(w, "figuren") is JsonElement fg && fg.ValueKind == JsonValueKind.Array)
            foreach (JsonElement x in fg.EnumerateArray())
            {
                var f = new BvFigur
                {
                    Name = Json.Text(x, "name") ?? "?", Ordner = Json.Text(x, "ordner") ?? "", Anzeige = Json.Text(x, "anzeige") ?? "",
                    Referenz = Json.Text(x, "referenz"),
                };
                if (Json.Feld(x, "loras") is JsonElement lo && lo.ValueKind == JsonValueKind.Object)
                    foreach (JsonProperty l in lo.EnumerateObject())
                        f.Loras.Add(new BvLora
                        {
                            Familie = l.Name, Datei = Json.Text(l.Value, "datei") ?? "", Trigger = Json.Text(l.Value, "trigger") ?? "",
                            Staerke = Json.Zahl(l.Value, "staerke") ?? 1, Vorhanden = Wahr(l.Value, "vorhanden"),
                            Schluessel = Json.Text(l.Value, "schluessel") ?? "", Quelle = Json.Text(l.Value, "_quelle") ?? "",
                        });
                d.Figuren.Add(f);
            }

        if (Json.Feld(w, "extras") is JsonElement ex && ex.ValueKind == JsonValueKind.Array)
            foreach (JsonElement x in ex.EnumerateArray())
            {
                var e = new BvExtra
                {
                    Name = Json.Text(x, "name") ?? "?", Ordner = Json.Text(x, "ordner") ?? "", Anzeige = Json.Text(x, "anzeige") ?? "",
                    Art = Json.Text(x, "art") ?? "sonstiges",
                };
                if (Json.Feld(x, "loras") is JsonElement lo && lo.ValueKind == JsonValueKind.Object)
                    foreach (JsonProperty l in lo.EnumerateObject())
                        e.Loras.Add(new BvLora
                        {
                            Familie = l.Name, Datei = Json.Text(l.Value, "datei") ?? "", Trigger = Json.Text(l.Value, "trigger") ?? "",
                            Staerke = Json.Zahl(l.Value, "staerke") ?? 0.8, Vorhanden = Wahr(l.Value, "vorhanden"),
                            Schluessel = Json.Text(l.Value, "schluessel") ?? "", Quelle = Json.Text(l.Value, "_quelle") ?? "",
                        });
                d.Extras.Add(e);
            }
        if (Json.Feld(w, "extra_arten") is JsonElement ea && ea.ValueKind == JsonValueKind.Object)
            foreach (JsonProperty x in ea.EnumerateObject()) d.ExtraArten[x.Name] = x.Value.GetString() ?? x.Name;
        return d;
    }

    // ------------------------------------------------------------------ Rezept-Anpassungen (rezepte.lokal.json)

    /// <summary>
    /// Anpassungen eines Rezepts speichern: nur, was vom Rezept abweicht. aus/standard null = wie im Rezept.
    /// knoten: (workflow, id) → eigene Werte (leer = keine).
    /// </summary>
    public static void AnpassungSpeichern(string rezept, bool aus, bool? standard, Dictionary<(string Workflow, string Id), Dictionary<string, object>> knoten,
                                          List<(string Name, string Extra, double? Staerke)>? stile = null, string? standardStil = null, bool standardStilWieRezept = true)
    {
        JsonObject alle = LokalLesen();
        var alt = alle[rezept] as JsonObject;
        var e = new JsonObject();
        if (aus) e["aus"] = true;
        if (standard is bool st) e["standard"] = st;
        if (stile != null)
        {
            if (stile.Count > 0)
            {
                var so = new JsonObject();
                foreach (var (n, x, sta) in stile)
                {
                    var o = new JsonObject { ["extra"] = x };
                    if (sta is double d) o["staerke"] = Math.Round(d, 2);
                    so[n] = o;
                }
                e["stile"] = so;
            }
        }
        else if (alt?["stile"] is JsonNode bisher) e["stile"] = bisher.DeepClone();
        if (!standardStilWieRezept) e["standard_stil"] = standardStil ?? "";
        else if (stile == null && alt?["standard_stil"] is JsonNode bs) e["standard_stil"] = bs.DeepClone();
        var k = new JsonObject();
        foreach (var gruppe in knoten.Where(x => x.Value.Count > 0).GroupBy(x => x.Key.Workflow))
        {
            var wf = new JsonObject();
            foreach (var ((_, id), werte) in gruppe)
            {
                var o = new JsonObject();
                foreach (var (name, wert) in werte)
                    o[name] = wert switch
                    {
                        double dz when name == "steps" => JsonValue.Create((int)Math.Round(dz)),
                        double dz => JsonValue.Create(Math.Round(dz, 3)),
                        _ => JsonValue.Create(wert.ToString()),
                    };
                wf[id] = o;
            }
            k[gruppe.Key] = wf;
        }
        if (k.Count > 0) e["knoten"] = k;
        if (e.Count > 0) alle[rezept] = e; else alle.Remove(rezept);
        LokalSchreiben(alle);
    }

    /// <summary>Standard eines Bereichs auf dieses Rezept setzen: bei den anderen des Bereichs aus (nur wo nötig).</summary>
    public static void StandardExklusiv(BvDaten daten, BvRezept neu)
    {
        JsonObject alle = LokalLesen();
        foreach (BvRezept r in daten.Rezepte.Where(r => r.Bereich == neu.Bereich && r.Name != neu.Name))
        {
            var e = alle[r.Name] as JsonObject ?? new JsonObject();
            if (r.StandardRezept) e["standard"] = false; else e.Remove("standard");
            if (e.Count > 0) alle[r.Name] = e; else alle.Remove(r.Name);
        }
        LokalSchreiben(alle);
    }

    private static JsonObject LokalLesen()
    {
        try
        {
            if (File.Exists(LokalDatei) && JsonNode.Parse(File.ReadAllText(LokalDatei)) is JsonObject o) return o;
        }
        catch { }
        return new JsonObject();
    }

    private static void LokalSchreiben(JsonObject alle)
    {
        if (alle.Count == 0) { if (File.Exists(LokalDatei)) File.Delete(LokalDatei); return; }
        File.WriteAllText(LokalDatei, alle.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }),
                          new UTF8Encoding(false));
    }

    // ------------------------------------------------------------------ Figuren (figur.json) und Extras (extra.json)

    public static JsonObject FigurLesen(BvFigur f) => JsonLesen(f.Datei);
    public static void FigurSchreiben(BvFigur f, JsonObject json) => JsonSchreiben(f.Datei, json);

    public static JsonObject JsonLesen(string datei) =>
        JsonNode.Parse(File.ReadAllText(datei)) as JsonObject ?? throw new Exception(datei + " ist kein JSON-Objekt.");

    /// <summary>JSON schreiben (vorher .bak) – unbekannte Felder (z. B. _quelle) bleiben erhalten.</summary>
    public static void JsonSchreiben(string datei, JsonObject json)
    {
        if (File.Exists(datei)) File.Copy(datei, datei + ".bak", true);
        Directory.CreateDirectory(Path.GetDirectoryName(datei)!);
        File.WriteAllText(datei, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }),
                          new UTF8Encoding(false));
    }

    public static string ExtraOrdner => Path.Combine(Pfade.Mcp, "extras");
    public static string FigurOrdner => Path.Combine(Pfade.Mcp, "figuren");

    /// <summary>
    /// Civitai-Modell als Extra (art = stil, kleidung …) oder als Figur (art = "figur") anlegen: je gewählter Version die
    /// LoRA-Datei laden (SHA256 geprüft, schon vorhandene werden nicht neu geladen) und extra.json bzw. figur.json schreiben.
    /// Gibt es das Extra/die Figur schon, kommen nur die Familien dazu. Die Civitai-Adresse der Version wird als _quelle gemerkt.
    /// </summary>
    public static async Task<string> AusCivitaiAnlegenAsync(CvModell m, List<CvVersion> versionen, string art, string name, string modelsOrdner,
                                                          IProgress<(string Text, long Gelesen, long Gesamt)> fortschritt, CancellationToken ct)
    {
        bool figur = art == "figur";
        string unter = figur ? "figuren" : "extras";
        string json = Path.Combine(figur ? FigurOrdner : ExtraOrdner, name, figur ? "figur.json" : "extra.json");
        JsonObject o = File.Exists(json) ? JsonLesen(json) : new JsonObject();
        o["name"] ??= name;
        o["anzeige"] ??= m.Name;
        if (figur)
        {
            o["aliase"] ??= new JsonArray();
            o["erwachsen"] ??= false;
            o["beschreibung"] ??= versionen.SelectMany(v => v.Trigger).FirstOrDefault() ?? "";
            o["outfits"] ??= new JsonObject();
        }
        else
        {
            o["art"] = art;
            o["beschreibung"] ??= m.Name;
        }
        var loras = o["loras"] as JsonObject ?? new JsonObject();
        o["loras"] = loras;
        string ziel = Path.Combine(modelsOrdner, "loras", unter);
        foreach (CvVersion v in versionen)
        {
            CvDatei? d = v.Datei;
            string? fam = v.Familie;
            if (d == null || fam == null) continue;
            string pfad = Path.Combine(ziel, d.Name);
            if (!File.Exists(pfad))
            {
                var p = new Progress<(long Gelesen, long Gesamt)>(x => fortschritt.Report(($"lade {d.Name} ({fam})", x.Gelesen, x.Gesamt)));
                await UrlLadenAsync(d.Url, modelsOrdner, Path.Combine("loras", unter), d.Name, p, ct, d.Sha256);
            }
            loras[fam] = new JsonObject
            {
                ["datei"] = unter + "\\" + d.Name,
                ["staerke"] = figur ? 0.9 : 0.8,
                ["trigger"] = string.Join(", ", v.Trigger.Take(3)),
                ["_quelle"] = $"https://civitai.com/models/{m.Id}?modelVersionId={v.Id}",
            };
        }
        JsonSchreiben(json, o);
        return json;
    }

    // ------------------------------------------------------------------ Rezept kopieren

    /// <summary>
    /// Rezept-Ordner kopieren (steckbrief.json + Workflows) als eigenes Rezept: neuer Name/Titel/Zweck, nicht Standard,
    /// ungetestet, ohne Aliase. Mit anpassungen: eigene Sampler-Werte, Stile und Standard-Stil werden fest übernommen.
    /// </summary>
    public static string RezeptKopieren(BvRezept r, string neu, string titel, string wofuer, bool anpassungen)
    {
        string ziel = Path.Combine(Path.GetDirectoryName(r.Ordner)!, neu);
        if (Directory.Exists(ziel)) throw new Exception($"Ein Rezept „{neu}“ gibt es schon.");
        Directory.CreateDirectory(ziel);
        foreach (string f in Directory.GetFiles(r.Ordner)) File.Copy(f, Path.Combine(ziel, Path.GetFileName(f)));
        JsonObject sb = JsonLesen(Path.Combine(ziel, "steckbrief.json"));
        sb["name"] = neu;
        sb["titel"] = titel;
        sb["wofuer"] = wofuer;
        sb["status"] = "ungetestet";
        sb["_eigen"] = true;
        foreach (string k in new[] { "standard", "aliase", "alte_namen" }) sb.Remove(k);
        if (anpassungen && LokalLesen()[r.Name] is JsonObject lok)
        {
            if (lok["stile"] is JsonObject st)
            {
                var stile = sb["stile"] as JsonObject ?? new JsonObject();
                foreach (var (k, v) in st) stile[k] = v?.DeepClone();
                sb["stile"] = stile;
            }
            if (lok["standard_stil"] is JsonNode ss) { if (ss.ToString().Length > 0) sb["standard_stil"] = ss.ToString(); else sb.Remove("standard_stil"); }
            if (lok["knoten"] is JsonObject kn)
                foreach (var (wfName, knoten) in kn)
                {
                    string wfDatei = Path.Combine(ziel, wfName);
                    if (!File.Exists(wfDatei) || knoten is not JsonObject ko) continue;
                    JsonObject wf = JsonLesen(wfDatei);
                    foreach (var (id, werte) in ko)
                        if (wf[id]?["inputs"] is JsonObject inp && werte is JsonObject wo)
                            foreach (var (feld, wert) in wo)
                                if (inp.ContainsKey(feld)) inp[feld] = wert?.DeepClone();
                    JsonSchreiben(wfDatei, wf);
                    File.Delete(wfDatei + ".bak");
                }
        }
        JsonSchreiben(Path.Combine(ziel, "steckbrief.json"), sb);
        File.Delete(Path.Combine(ziel, "steckbrief.json.bak"));
        return ziel;
    }

    // ------------------------------------------------------------------ Laden per Adresse

    /// <summary>Hugging-Face-Seite (…/blob/…) → Download (…/resolve/…); Civitai-Modellseite → API-Download der Version.</summary>
    public static string DownloadAdresse(string url)
    {
        url = url.Trim();
        if (url.Contains("huggingface.co") && url.Contains("/blob/")) url = url.Replace("/blob/", "/resolve/");
        Match c = Regex.Match(url, @"civitai\.com/models/\d+.*?[?&]modelVersionId=(\d+)");
        if (c.Success) return "https://civitai.com/api/download/models/" + c.Groups[1].Value;
        return url;
    }

    /// <summary>
    /// Datei von einer Adresse nach models\&lt;ordner&gt; laden (erst .part). Name aus dem Feld, sonst aus der Antwort
    /// (Content-Disposition) bzw. der Adresse. Gibt den Zielpfad zurück.
    /// </summary>
    public static async Task<string> UrlLadenAsync(string url, string modelsOrdner, string ordner, string? name,
                                                   IProgress<(long Gelesen, long Gesamt)> fortschritt, CancellationToken ct, string? sha256 = null)
    {
        url = DownloadAdresse(url);
        var anfrage = new HttpRequestMessage(HttpMethod.Get, url);
        string? token = url.Contains("huggingface.co") ? Umgebung("HF_TOKEN") : url.Contains("civitai.com") ? Umgebung("CIVITAI_TOKEN") : null;
        if (token != null) anfrage.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage r = await LlamaModelle.Http.SendAsync(anfrage, HttpCompletionOption.ResponseHeadersRead, ct);
        if ((int)r.StatusCode is 401 or 403)
            throw new Exception("Download verlangt eine Anmeldung (" + (url.Contains("civitai") ? "CIVITAI_TOKEN" : "HF_TOKEN") + " als Umgebungsvariable setzen).");
        r.EnsureSuccessStatusCode();
        if (r.Content.Headers.ContentType?.MediaType is "text/html")
            throw new Exception("Die Adresse liefert eine Webseite, keine Datei. Bei Hugging Face den Link der Datei nehmen (…/resolve/main/…).");
        name = string.IsNullOrWhiteSpace(name)
            ? r.Content.Headers.ContentDisposition?.FileNameStar ?? r.Content.Headers.ContentDisposition?.FileName?.Trim('"')
              ?? Uri.UnescapeDataString(Path.GetFileName(r.RequestMessage?.RequestUri?.AbsolutePath ?? url))
            : name.Trim();
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new Exception("Kein gültiger Dateiname: " + name);
        string ziel = Path.Combine(modelsOrdner, ordner, name);
        if (File.Exists(ziel)) throw new Exception($"{ordner}\\{name} gibt es schon.");
        Directory.CreateDirectory(Path.GetDirectoryName(ziel)!);
        long gesamt = r.Content.Headers.ContentLength ?? 0;
        string teil = ziel + ".part";
        using var sha = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        await using (Stream quelle = await r.Content.ReadAsStreamAsync(ct))
        await using (FileStream fs = File.Create(teil))
        {
            var puffer = new byte[1 << 20];
            long gelesen = 0, letzte = 0;
            int n;
            while ((n = await quelle.ReadAsync(puffer, ct)) > 0)
            {
                await fs.WriteAsync(puffer.AsMemory(0, n), ct);
                sha.AppendData(puffer, 0, n);
                gelesen += n;
                if (gelesen - letzte > (16 << 20)) { letzte = gelesen; fortschritt.Report((gelesen, gesamt)); }
            }
            fortschritt.Report((gelesen, gesamt));
        }
        string ist = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
        if (sha256 != null && !string.Equals(ist, sha256, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(teil);
            throw new Exception($"{name}: Prüfsumme stimmt nicht (Download beschädigt) – gelöscht.");
        }
        File.Move(teil, ziel, true);
        return ziel;
    }

    /// <summary>SHA256 einer Datei (für „Prüfen“).</summary>
    public static async Task<string> Sha256Async(string pfad, IProgress<(long Gelesen, long Gesamt)> fortschritt, CancellationToken ct)
    {
        using var sha = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        await using var fs = new FileStream(pfad, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, true);
        var puffer = new byte[4 << 20];
        long gelesen = 0, letzte = 0, gesamt = fs.Length;
        int n;
        while ((n = await fs.ReadAsync(puffer, ct)) > 0)
        {
            sha.AppendData(puffer, 0, n);
            gelesen += n;
            if (gelesen - letzte > (64 << 20)) { letzte = gelesen; fortschritt.Report((gelesen, gesamt)); }
        }
        return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
    }

    private static string? Umgebung(string name)
    {
        string? w = Environment.GetEnvironmentVariable(name) ?? Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User);
        return string.IsNullOrWhiteSpace(w) ? null : w.Trim();
    }

    public static string Zahl(object o) => o is double d ? d.ToString(d % 1 == 0 ? "0" : "0.###", CultureInfo.InvariantCulture) : o.ToString() ?? "";
}
