using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Local_KI_Chat;

internal sealed record McpTool(string Name, string Description, JsonNode Schema);

internal sealed record McpImage(byte[] Data, string Mime);

/// <summary>Lebenszeichen eines laufenden Bildauftrags (ComfyUI-Stand vom Local KI Manager über den Bild-MCP).</summary>
internal sealed record McpProgress(string Text, string? Comfy, int? Step, int? Max, int? Pass, int? Queued, int? Seconds);

internal sealed class McpResult
{
    public string Text { get; set; } = "";
    public List<McpImage> Images { get; } = new();
    public List<string> Downloads { get; } = new();
    public bool Error { get; set; }
}

/// <summary>
/// Bild-MCP des Local KI Managers über HTTP (Port 9294): Werkzeuge, Aufrufe, Hochladen, Download.
/// Pfade (/gesund, /hochladen, /bilder) und Schlüssel der Fortschrittsmeldungen kommen vom ComfyUI-MCP und werden
/// erst mit ihm umbenannt (siehe docs/todo/comfyui-mcp.md).
/// </summary>
internal sealed class McpClient : IDisposable
{
    private readonly HttpClient http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private string baseUrl = "";
    private int nextId = 1;

    public List<McpTool> Tools { get; private set; } = new();
    public bool Connected { get; private set; }

    public void Configure(string baseAddress, string key)
    {
        baseUrl = baseAddress.TrimEnd('/');
        http.DefaultRequestHeaders.Authorization = key.Length > 0 ? new AuthenticationHeaderValue("Bearer", key) : null;
        Connected = false;
        Tools = new();
    }

    public void Dispose() => http.Dispose();

    public async Task<bool> IsHealthyAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(3000);
            using HttpResponseMessage r = await http.GetAsync(baseUrl + "/gesund", cts.Token);
            return r.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    /// <summary>initialize + tools/list. Gibt false zurück, wenn der Bild-MCP nicht erreichbar ist.</summary>
    public async Task<bool> ConnectAsync()
    {
        try
        {
            await RpcAsync("initialize", new JsonObject
            {
                ["protocolVersion"] = "2025-06-18", ["capabilities"] = new JsonObject(),
                ["clientInfo"] = new JsonObject { ["name"] = "Local KI Chat", ["version"] = "1.0" },
            }, null, CancellationToken.None, 15000);
            JsonNode? r = await RpcAsync("tools/list", new JsonObject(), null, CancellationToken.None, 30000);
            Tools = (r?["tools"]?.AsArray() ?? new JsonArray())
                .Select(t => new McpTool(t?["name"]?.GetValue<string>() ?? "", t?["description"]?.GetValue<string>() ?? "",
                                         t?["inputSchema"]?.DeepClone() ?? new JsonObject { ["type"] = "object" }))
                .Where(t => t.Name.Length > 0).ToList();
            Connected = true;
        }
        catch { Connected = false; Tools = new(); }
        return Connected;
    }

    /// <summary>Werkzeug aufrufen; onProgress bekommt Lebenszeichen wie "läuft seit 45 s".</summary>
    public async Task<McpResult> CallAsync(string name, JsonObject arguments, Action<McpProgress>? onProgress, CancellationToken ct)
    {
        JsonNode? r = await RpcAsync("tools/call", new JsonObject
        {
            ["name"] = name, ["arguments"] = arguments,
            ["_meta"] = new JsonObject { ["progressToken"] = "chat-" + nextId },
        }, onProgress, ct, 0);
        var result = new McpResult { Error = r?["isError"] is JsonValue v && v.TryGetValue(out bool b) && b };
        var text = new StringBuilder();
        foreach (JsonNode? c in r?["content"]?.AsArray() ?? new JsonArray())
        {
            string type = c?["type"]?.GetValue<string>() ?? "";
            if (type == "text") text.AppendLine(c!["text"]?.GetValue<string>());
            else if (type == "image" && c!["data"]?.GetValue<string>() is string d)
                result.Images.Add(new McpImage(Convert.FromBase64String(d), c["mimeType"]?.GetValue<string>() ?? "image/png"));
        }
        result.Text = text.ToString().Trim();
        // Download-Links (volle Größe) aus dem Text – die stellt der Bild-MCP ans Ende
        foreach (Match m in Regex.Matches(result.Text, @"https?://\S+/bilder/\S+"))
            result.Downloads.Add(m.Value.TrimEnd('.', ',', ')'));
        return result;
    }

    /// <summary>Bild zum PC schicken (POST /hochladen) → "upload:&lt;name&gt;".</summary>
    public async Task<string> UploadAsync(byte[] data, string name, CancellationToken ct)
    {
        using var content = new ByteArrayContent(data);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using HttpResponseMessage r = await http.PostAsync($"{baseUrl}/hochladen?name={Uri.EscapeDataString(name)}", content, ct);
        string text = await r.Content.ReadAsStringAsync(ct);
        if (!r.IsSuccessStatusCode) throw new Exception("Hochladen fehlgeschlagen: " + text);
        return JsonNode.Parse(text)?["bild"]?.GetValue<string>() ?? throw new Exception("Bild-MCP lieferte keinen Upload-Namen");
    }

    /// <summary>Datei in voller Größe vom Bild-MCP laden (/bilder/…, mit Key).</summary>
    public async Task<byte[]> DownloadAsync(string url, CancellationToken ct)
    {
        // Adresse kann vom Bild-MCP mit einem anderen Hostnamen kommen – Pfad an unsere Adresse hängen
        int i = url.IndexOf("/bilder/", StringComparison.Ordinal);
        return await http.GetByteArrayAsync(i >= 0 ? baseUrl + url[i..] : url, ct);
    }

    private static int? Int(JsonNode? n) => n is JsonValue v && v.TryGetValue(out double d) ? (int)d : null;

    private async Task<JsonNode?> RpcAsync(string method, JsonObject parameters, Action<McpProgress>? onProgress, CancellationToken ct, int timeoutMs)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (timeoutMs > 0) cts.CancelAfter(timeoutMs);
        int id = nextId++;
        var message = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters };
        using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/mcp") { Content = new StringContent(message.ToJsonString(), Encoding.UTF8, "application/json") };
        req.Headers.Accept.ParseAdd("application/json");
        req.Headers.Accept.ParseAdd("text/event-stream");
        using HttpResponseMessage r = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        if ((int)r.StatusCode == 401) throw new Exception("Bild-MCP: API-Key falsch oder fehlt.");
        r.EnsureSuccessStatusCode();
        JsonNode? response = null;
        if (r.Content.Headers.ContentType?.MediaType == "text/event-stream")
        {
            using var reader = new StreamReader(await r.Content.ReadAsStreamAsync(cts.Token), Encoding.UTF8);
            while (await reader.ReadLineAsync(cts.Token) is string line)
            {
                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                JsonNode? j = JsonNode.Parse(line[5..]);
                if (j?["method"]?.GetValue<string>() == "notifications/progress")
                {
                    JsonNode? p = j["params"];
                    onProgress?.Invoke(new McpProgress(p?["message"]?.GetValue<string>() ?? "läuft …", p?["comfy"]?.GetValue<string>(),
                        Int(p?["schritt"]), Int(p?["max"]), Int(p?["durchgang"]), Int(p?["wartend"]), Int(p?["sekunden"])));
                }
                else if (j?["id"] != null) { response = j; break; }
            }
        }
        else response = JsonNode.Parse(await r.Content.ReadAsStringAsync(cts.Token));
        if (response?["error"] is JsonNode e) throw new Exception("Bild-MCP: " + (e["message"]?.ToString() ?? e.ToJsonString()));
        return response?["result"];
    }
}
