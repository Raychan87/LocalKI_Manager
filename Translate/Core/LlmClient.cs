using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace Local_KI_Translate;

/// <summary>Modell aus llama-swap. Vision = versteht Bilder (metadata „vision: true“ in config.yaml).</summary>
internal sealed record ModelInfo(string Id, string Name, bool Vision = false)
{
    public override string ToString() => Name;
}

internal sealed record RunningModel(string Id, string State);

/// <summary>OpenAI-kompatible API von llama-swap (Port 9292) – auch übers Netz (Notebook).</summary>
internal sealed class LlmClient : IDisposable
{
    private readonly HttpClient http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private string baseUrl = "";

    public void Configure(string baseAddress, string key)
    {
        baseUrl = baseAddress.TrimEnd('/');
        http.DefaultRequestHeaders.Authorization = key.Length > 0 ? new AuthenticationHeaderValue("Bearer", key) : null;
    }

    public void Dispose() => http.Dispose();

    public async Task<List<ModelInfo>> ModelsAsync(CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(8000);
        using HttpResponseMessage r = await http.GetAsync(baseUrl + "/v1/models", cts.Token);
        if ((int)r.StatusCode == 401) throw new LlmException(401, "API-Key falsch oder fehlt (Einstellungen).");
        r.EnsureSuccessStatusCode();
        JsonNode? j = JsonNode.Parse(await r.Content.ReadAsStringAsync(cts.Token));
        var list = new List<ModelInfo>();
        foreach (JsonNode? m in j?["data"]?.AsArray() ?? new JsonArray())
        {
            string? id = m?["id"]?.GetValue<string>();
            if (id == null || id == "comfyui_auto") continue;   // ComfyUI ist kein Textmodell
            string name = m!["name"]?.GetValue<string>() is string n && n.Length > 0 ? n : id;
            // metadata aus config.yaml: llama-swap liefert sie unter meta.llamaswap (ältere Versionen direkt unter meta)
            JsonNode? meta = m["meta"];
            bool vision = (meta?["llamaswap"]?["vision"] ?? meta?["vision"]) is JsonValue v && v.TryGetValue(out bool b) && b;
            list.Add(new ModelInfo(id, name, vision));
        }
        return list.OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public async Task<List<RunningModel>> RunningAsync(CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(4000);
        JsonNode? j = JsonNode.Parse(await http.GetStringAsync(baseUrl + "/running", cts.Token));
        return (j?["running"]?.AsArray() ?? new JsonArray())
            .Select(m => new RunningModel(m?["model"]?.GetValue<string>() ?? "?", m?["state"]?.GetValue<string>() ?? "?")).ToList();
    }

    /// <summary>
    /// Gestreamte Antwort; onText bekommt die Teilstücke. Liefert Token/s, falls der Server sie meldet.
    /// raw = true: /v1/completions mit fertigem Prompt (request["prompt"]) statt /v1/chat/completions.
    /// </summary>
    public async Task<double?> StreamAsync(JsonObject request, Action<string> onText, CancellationToken ct, bool raw = false)
    {
        request["stream"] = true;
        using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl + (raw ? "/v1/completions" : "/v1/chat/completions"))
        {
            Content = new StringContent(request.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        using HttpResponseMessage r = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!r.IsSuccessStatusCode)
        {
            string error = await r.Content.ReadAsStringAsync(ct);
            if ((int)r.StatusCode == 401) error = "API-Key falsch oder fehlt (Einstellungen).";
            throw new LlmException((int)r.StatusCode, error.Length > 400 ? error[..400] + " …" : error);
        }
        double? tokS = null;
        using var reader = new StreamReader(await r.Content.ReadAsStreamAsync(ct), Encoding.UTF8);
        while (await reader.ReadLineAsync(ct) is string line)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            string data = line[5..].Trim();
            if (data == "[DONE]") break;
            JsonNode? j;
            try { j = JsonNode.Parse(data); } catch { continue; }
            if (j?["error"] is JsonNode err) throw new LlmException(500, err["message"]?.ToString() ?? err.ToJsonString());
            if (j?["choices"]?.AsArray() is JsonArray choices && choices.Count > 0
                && (raw ? choices[0]?["text"] : choices[0]?["delta"]?["content"])?.GetValue<string>() is string c && c.Length > 0)
                onText(c);
            if (j?["timings"]?["predicted_per_second"] is JsonValue v && v.TryGetValue(out double d)) tokS = d;
        }
        return tokS;
    }
}

internal sealed class LlmException : Exception
{
    public int Status { get; }
    public LlmException(int status, string text) : base(text) => Status = status;
}
