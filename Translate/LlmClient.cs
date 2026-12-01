using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace LokalKI.Translate;

internal sealed record ModellInfo(string Id, string Name)
{
    public override string ToString() => Name == Id ? Id : $"{Name}  ({Id})";
}

internal sealed record LaufendesModell(string Id, string Zustand);

/// <summary>OpenAI-kompatible API von llama-swap (Port 9292) – auch übers Netz (Notebook).</summary>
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
        if ((int)r.StatusCode == 401) throw new LlmFehler(401, "API-Key falsch oder fehlt (Einstellungen).");
        r.EnsureSuccessStatusCode();
        JsonNode? j = JsonNode.Parse(await r.Content.ReadAsStringAsync(cts.Token));
        var liste = new List<ModellInfo>();
        foreach (JsonNode? m in j?["data"]?.AsArray() ?? new JsonArray())
        {
            string? id = m?["id"]?.GetValue<string>();
            if (id == null || id == "comfyui_auto") continue;   // ComfyUI ist kein Textmodell
            string name = m!["name"]?.GetValue<string>() is string n && n.Length > 0 ? n : id;
            liste.Add(new ModellInfo(id, name));
        }
        return liste.OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public async Task<List<LaufendesModell>> LaufendAsync(CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(4000);
        JsonNode? j = JsonNode.Parse(await http.GetStringAsync(basis + "/running", cts.Token));
        return (j?["running"]?.AsArray() ?? new JsonArray())
            .Select(m => new LaufendesModell(m?["model"]?.GetValue<string>() ?? "?", m?["state"]?.GetValue<string>() ?? "?")).ToList();
    }

    /// <summary>
    /// Gestreamte Antwort; text bekommt die Teilstücke. Liefert Token/s, falls der Server sie meldet.
    /// roh = true: /v1/completions mit fertigem Prompt (anfrage["prompt"]) statt /v1/chat/completions.
    /// </summary>
    public async Task<double?> StreamAsync(JsonObject anfrage, Action<string> text, CancellationToken ct, bool roh = false)
    {
        anfrage["stream"] = true;
        using var req = new HttpRequestMessage(HttpMethod.Post, basis + (roh ? "/v1/completions" : "/v1/chat/completions"))
        {
            Content = new StringContent(anfrage.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        using HttpResponseMessage r = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!r.IsSuccessStatusCode)
        {
            string fehler = await r.Content.ReadAsStringAsync(ct);
            if ((int)r.StatusCode == 401) fehler = "API-Key falsch oder fehlt (Einstellungen).";
            throw new LlmFehler((int)r.StatusCode, fehler.Length > 400 ? fehler[..400] + " …" : fehler);
        }
        double? tokS = null;
        using var leser = new StreamReader(await r.Content.ReadAsStreamAsync(ct), Encoding.UTF8);
        while (await leser.ReadLineAsync(ct) is string zeile)
        {
            if (!zeile.StartsWith("data:", StringComparison.Ordinal)) continue;
            string daten = zeile[5..].Trim();
            if (daten == "[DONE]") break;
            JsonNode? j;
            try { j = JsonNode.Parse(daten); } catch { continue; }
            if (j?["error"] is JsonNode err) throw new LlmFehler(500, err["message"]?.ToString() ?? err.ToJsonString());
            if (j?["choices"]?.AsArray() is JsonArray choices && choices.Count > 0
                && (roh ? choices[0]?["text"] : choices[0]?["delta"]?["content"])?.GetValue<string>() is string c && c.Length > 0)
                text(c);
            if (j?["timings"]?["predicted_per_second"] is JsonValue v && v.TryGetValue(out double d)) tokS = d;
        }
        return tokS;
    }
}

internal sealed class LlmFehler : Exception
{
    public int Status { get; }
    public LlmFehler(int status, string text) : base(text) => Status = status;
}
