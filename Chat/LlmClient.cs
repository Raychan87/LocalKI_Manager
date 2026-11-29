using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LokalKI.Chat;

internal sealed record ModellInfo(string Id, string Name, bool Bilder, string? Beschreibung);

internal sealed record LaufendesModell(string Id, string Zustand, string? Name);

internal sealed class AntwortErgebnis
{
    public StringBuilder Text { get; } = new();
    public StringBuilder Denken { get; } = new();
    public List<WerkzeugAufruf> Aufrufe { get; } = new();
    public string? Ende { get; set; }
    public Statistik Statistik { get; } = new();
}

/// <summary>OpenAI-kompatible API von llama-swap (Port 9292) – auch übers Netz.</summary>
internal sealed class LlmClient : IDisposable
{
    private readonly HttpClient http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private string basis = "";

    public void Einstellen(string basisAdresse, string key)
    {
        basis = basisAdresse.TrimEnd('/');
        http.DefaultRequestHeaders.Authorization = key.Length > 0 ? new AuthenticationHeaderValue("Bearer", key) : null;
    }

    public void Dispose() => http.Dispose();

    public async Task<List<ModellInfo>> ModelleAsync(CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(8000);
        using HttpResponseMessage r = await http.GetAsync(basis + "/v1/models", cts.Token);
        if ((int)r.StatusCode == 401) throw new Exception("API-Key falsch oder fehlt (Einstellungen).");
        r.EnsureSuccessStatusCode();
        JsonNode? j = JsonNode.Parse(await r.Content.ReadAsStringAsync(cts.Token));
        var liste = new List<ModellInfo>();
        foreach (JsonNode? m in j?["data"]?.AsArray() ?? new JsonArray())
        {
            string? id = m?["id"]?.GetValue<string>();
            if (id == null || id == "comfyui_auto") continue;   // ComfyUI ist kein Chat-Modell
            // metadata aus config.yaml: llama-swap liefert sie unter meta.llamaswap (ältere Versionen direkt unter meta)
            JsonNode? meta = m!["meta"];
            bool bilder = (meta?["llamaswap"]?["bilder"] ?? meta?["bilder"]) is JsonValue v && v.TryGetValue(out bool b) && b;
            string name = m["name"]?.GetValue<string>() is string n && n.Length > 0 ? n : id;
            liste.Add(new ModellInfo(id, name, bilder, m["description"]?.ToString()));
        }
        return liste.OrderBy(m => m.Name).ToList();
    }

    public async Task<List<LaufendesModell>> LaufendAsync(CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(4000);
        JsonNode? j = JsonNode.Parse(await http.GetStringAsync(basis + "/running", cts.Token));
        return (j?["running"]?.AsArray() ?? new JsonArray())
            .Select(m => new LaufendesModell(m?["model"]?.GetValue<string>() ?? "?", m?["state"]?.GetValue<string>() ?? "?",
                                             m?["name"]?.GetValue<string>() is string n && n.Length > 0 ? n : null)).ToList();
    }

    /// <summary>Gestreamte Antwort. text/denken: Teilstücke für die Anzeige.</summary>
    public async Task<AntwortErgebnis> StreamAsync(JsonObject anfrage, Action<string> text, Action<string> denken, CancellationToken ct)
    {
        anfrage["stream"] = true;
        anfrage["stream_options"] = new JsonObject { ["include_usage"] = true };
        using var req = new HttpRequestMessage(HttpMethod.Post, basis + "/v1/chat/completions")
        {
            Content = new StringContent(anfrage.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        var uhr = System.Diagnostics.Stopwatch.StartNew();
        using HttpResponseMessage r = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!r.IsSuccessStatusCode)
        {
            string fehler = await r.Content.ReadAsStringAsync(ct);
            throw new LlmFehler((int)r.StatusCode, Kurz(fehler));
        }
        var erg = new AntwortErgebnis();
        var aufrufe = new SortedDictionary<int, (StringBuilder Id, StringBuilder Name, StringBuilder Args)>();
        double? ersterToken = null;
        using var leser = new StreamReader(await r.Content.ReadAsStreamAsync(ct), Encoding.UTF8);
        while (await leser.ReadLineAsync(ct) is string zeile)
        {
            if (!zeile.StartsWith("data:", StringComparison.Ordinal)) continue;
            string daten = zeile[5..].Trim();
            if (daten == "[DONE]") break;
            JsonNode? j;
            try { j = JsonNode.Parse(daten); } catch { continue; }
            if (j?["error"] is JsonNode err) throw new LlmFehler(500, err["message"]?.ToString() ?? err.ToJsonString());

            if (j?["choices"]?.AsArray() is JsonArray choices && choices.Count > 0)
            {
                JsonNode? delta = choices[0]?["delta"];
                if (delta?["reasoning_content"]?.GetValue<string>() is string rc && rc.Length > 0) { erg.Denken.Append(rc); denken(rc); }
                if (delta?["content"]?.GetValue<string>() is string c && c.Length > 0)
                {
                    ersterToken ??= uhr.Elapsed.TotalSeconds;
                    erg.Text.Append(c);
                    text(c);
                }
                foreach (JsonNode? tc in delta?["tool_calls"]?.AsArray() ?? new JsonArray())
                {
                    int i = tc?["index"]?.GetValue<int>() ?? 0;
                    if (!aufrufe.TryGetValue(i, out var a)) aufrufe[i] = a = (new StringBuilder(), new StringBuilder(), new StringBuilder());
                    if (tc?["id"]?.GetValue<string>() is string id) a.Id.Append(id);
                    if (tc?["function"]?["name"]?.GetValue<string>() is string n) a.Name.Append(n);
                    if (tc?["function"]?["arguments"]?.GetValue<string>() is string ar) a.Args.Append(ar);
                }
                if (choices[0]?["finish_reason"]?.GetValue<string>() is string fr) erg.Ende = fr;
            }
            // Messwerte: llama.cpp/Strata liefern "timings", OpenAI-Stil "usage"
            if (j?["timings"] is JsonNode t)
            {
                erg.Statistik.TokS = Zahl(t["predicted_per_second"]) ?? erg.Statistik.TokS;
                erg.Statistik.PromptTokS = Zahl(t["prompt_per_second"]) ?? erg.Statistik.PromptTokS;
            }
            if (j?["usage"] is JsonNode u)
            {
                erg.Statistik.TokenAus = (int?)Zahl(u["completion_tokens"]) ?? erg.Statistik.TokenAus;
                erg.Statistik.TokenEin = (int?)Zahl(u["prompt_tokens"]) ?? erg.Statistik.TokenEin;
            }
            if (j?["model"]?.GetValue<string>() is string modell) erg.Statistik.Modell = modell;
        }
        erg.Statistik.Sekunden = uhr.Elapsed.TotalSeconds;
        if (erg.Statistik.TokS == null && erg.Statistik.TokenAus is int aus && ersterToken is double t0 && erg.Statistik.Sekunden > t0)
            erg.Statistik.TokS = aus / (erg.Statistik.Sekunden - t0);
        foreach (var (i, a) in aufrufe)
            erg.Aufrufe.Add(new WerkzeugAufruf
            {
                Id = a.Id.Length > 0 ? a.Id.ToString() : "call_" + i + "_" + Guid.NewGuid().ToString("N")[..8],
                Name = a.Name.ToString(),
                Argumente = a.Args.Length > 0 ? a.Args.ToString() : "{}",
            });
        return erg;
    }

    private static double? Zahl(JsonNode? n) => n is JsonValue v && v.TryGetValue(out double d) ? d : null;
    private static string Kurz(string s) => s.Length > 600 ? s[..600] + " …" : s;
}

internal sealed class LlmFehler : Exception
{
    public int Status { get; }
    public LlmFehler(int status, string text) : base(text) => Status = status;
}
