using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Local_KI_Chat;

internal sealed record ModelInfo(string Id, string Name, bool Vision, string? Description);

internal sealed record RunningModel(string Id, string State, string? Name);

internal sealed class ResponseResult
{
    public StringBuilder Text { get; } = new();
    public StringBuilder Thinking { get; } = new();
    public List<ToolCall> ToolCalls { get; } = new();
    public string? FinishReason { get; set; }
    public Stats Stats { get; } = new();
}

/// <summary>OpenAI-kompatible API von llama-swap (Port 9292) – auch übers Netz.</summary>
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

    public async Task<List<ModelInfo>> GetModelsAsync(CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(8000);
        using HttpResponseMessage r = await http.GetAsync(baseUrl + "/v1/models", cts.Token);
        if ((int)r.StatusCode == 401) throw new Exception("API-Key falsch oder fehlt (Einstellungen).");
        r.EnsureSuccessStatusCode();
        JsonNode? j = JsonNode.Parse(await r.Content.ReadAsStringAsync(cts.Token));
        var list = new List<ModelInfo>();
        foreach (JsonNode? m in j?["data"]?.AsArray() ?? new JsonArray())
        {
            string? id = m?["id"]?.GetValue<string>();
            if (id == null || id == "comfyui_auto") continue;   // ComfyUI ist kein Chat-Modell
            // metadata aus config.yaml: llama-swap liefert sie unter meta.llamaswap (ältere Versionen direkt unter meta).
            // Der Schlüssel "bilder" wird erst mit dem Manager umbenannt (siehe docs/todo/manager.md).
            JsonNode? meta = m!["meta"];
            bool vision = (meta?["llamaswap"]?["bilder"] ?? meta?["bilder"]) is JsonValue v && v.TryGetValue(out bool b) && b;
            string name = m["name"]?.GetValue<string>() is string n && n.Length > 0 ? n : id;
            list.Add(new ModelInfo(id, name, vision, m["description"]?.ToString()));
        }
        return list.OrderBy(m => m.Name).ToList();
    }

    public async Task<List<RunningModel>> GetRunningAsync(CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(4000);
        JsonNode? j = JsonNode.Parse(await http.GetStringAsync(baseUrl + "/running", cts.Token));
        return (j?["running"]?.AsArray() ?? new JsonArray())
            .Select(m => new RunningModel(m?["model"]?.GetValue<string>() ?? "?", m?["state"]?.GetValue<string>() ?? "?",
                                          m?["name"]?.GetValue<string>() is string n && n.Length > 0 ? n : null)).ToList();
    }

    /// <summary>Gestreamte Antwort. onText/onThinking: Teilstücke für die Anzeige.</summary>
    public async Task<ResponseResult> StreamAsync(JsonObject request, Action<string> onText, Action<string> onThinking, CancellationToken ct)
    {
        request["stream"] = true;
        request["stream_options"] = new JsonObject { ["include_usage"] = true };
        using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/v1/chat/completions")
        {
            Content = new StringContent(request.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        using HttpResponseMessage r = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!r.IsSuccessStatusCode)
        {
            string error = await r.Content.ReadAsStringAsync(ct);
            throw new LlmException((int)r.StatusCode, Truncate(error));
        }
        var result = new ResponseResult();
        var calls = new SortedDictionary<int, (StringBuilder Id, StringBuilder Name, StringBuilder Args)>();
        double? firstToken = null;
        using var reader = new StreamReader(await r.Content.ReadAsStreamAsync(ct), Encoding.UTF8);
        while (await reader.ReadLineAsync(ct) is string line)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            string data = line[5..].Trim();
            if (data == "[DONE]") break;
            JsonNode? j;
            try { j = JsonNode.Parse(data); } catch { continue; }
            if (j?["error"] is JsonNode err) throw new LlmException(500, err["message"]?.ToString() ?? err.ToJsonString());

            if (j?["choices"]?.AsArray() is JsonArray choices && choices.Count > 0)
            {
                JsonNode? delta = choices[0]?["delta"];
                if (delta?["reasoning_content"]?.GetValue<string>() is string rc && rc.Length > 0) { result.Thinking.Append(rc); onThinking(rc); }
                if (delta?["content"]?.GetValue<string>() is string c && c.Length > 0)
                {
                    firstToken ??= clock.Elapsed.TotalSeconds;
                    result.Text.Append(c);
                    onText(c);
                }
                foreach (JsonNode? tc in delta?["tool_calls"]?.AsArray() ?? new JsonArray())
                {
                    int i = tc?["index"]?.GetValue<int>() ?? 0;
                    if (!calls.TryGetValue(i, out var a)) calls[i] = a = (new StringBuilder(), new StringBuilder(), new StringBuilder());
                    if (tc?["id"]?.GetValue<string>() is string id) a.Id.Append(id);
                    if (tc?["function"]?["name"]?.GetValue<string>() is string n) a.Name.Append(n);
                    if (tc?["function"]?["arguments"]?.GetValue<string>() is string ar) a.Args.Append(ar);
                }
                if (choices[0]?["finish_reason"]?.GetValue<string>() is string fr) result.FinishReason = fr;
            }
            // Messwerte: llama.cpp/Strata liefern "timings", OpenAI-Stil "usage"
            if (j?["timings"] is JsonNode t)
            {
                result.Stats.TokPerSec = Number(t["predicted_per_second"]) ?? result.Stats.TokPerSec;
                result.Stats.PromptTokPerSec = Number(t["prompt_per_second"]) ?? result.Stats.PromptTokPerSec;
            }
            if (j?["usage"] is JsonNode u)
            {
                result.Stats.TokensOut = (int?)Number(u["completion_tokens"]) ?? result.Stats.TokensOut;
                result.Stats.TokensIn = (int?)Number(u["prompt_tokens"]) ?? result.Stats.TokensIn;
            }
            if (j?["model"]?.GetValue<string>() is string model) result.Stats.Model = model;
        }
        result.Stats.Seconds = clock.Elapsed.TotalSeconds;
        if (result.Stats.TokPerSec == null && result.Stats.TokensOut is int tokensOut && firstToken is double t0 && result.Stats.Seconds > t0)
            result.Stats.TokPerSec = tokensOut / (result.Stats.Seconds - t0);
        foreach (var (i, a) in calls)
            result.ToolCalls.Add(new ToolCall
            {
                Id = a.Id.Length > 0 ? a.Id.ToString() : "call_" + i + "_" + Guid.NewGuid().ToString("N")[..8],
                Name = a.Name.ToString(),
                Arguments = a.Args.Length > 0 ? a.Args.ToString() : "{}",
            });
        return result;
    }

    private static double? Number(JsonNode? n) => n is JsonValue v && v.TryGetValue(out double d) ? d : null;
    private static string Truncate(string s) => s.Length > 600 ? s[..600] + " …" : s;
}

internal sealed class LlmException : Exception
{
    public int Status { get; }
    public LlmException(int status, string text) : base(text) => Status = status;
}
