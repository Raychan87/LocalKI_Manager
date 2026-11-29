using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LokalKI.Chat;

internal sealed record McpWerkzeug(string Name, string Beschreibung, JsonNode Schema);

internal sealed record McpBild(byte[] Daten, string Mime);

/// <summary>Lebenszeichen eines laufenden Bildauftrags (ComfyUI-Stand vom Local KI Manager über den Bild-MCP).</summary>
internal sealed record McpFortschritt(string Text, string? Comfy, int? Schritt, int? Max, int? Teil, int? Wartend, int? Sekunden);

internal sealed class McpErgebnis
{
    public string Text { get; set; } = "";
    public List<McpBild> Bilder { get; } = new();
    public List<string> Downloads { get; } = new();
    public bool Fehler { get; set; }
}

/// <summary>Bild-MCP des Local KI Managers über HTTP (Port 9294): Werkzeuge, Aufrufe, Hochladen, Download.</summary>
internal sealed class McpClient : IDisposable
{
    private readonly HttpClient http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private string basis = "";
    private int naechsteId = 1;

    public List<McpWerkzeug> Werkzeuge { get; private set; } = new();
    public bool Verbunden { get; private set; }

    public void Einstellen(string basisAdresse, string key)
    {
        basis = basisAdresse.TrimEnd('/');
        http.DefaultRequestHeaders.Authorization = key.Length > 0 ? new AuthenticationHeaderValue("Bearer", key) : null;
        Verbunden = false;
        Werkzeuge = new();
    }

    public void Dispose() => http.Dispose();

    public async Task<bool> GesundAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(3000);
            using HttpResponseMessage r = await http.GetAsync(basis + "/gesund", cts.Token);
            return r.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    /// <summary>initialize + tools/list. Gibt false zurück, wenn der Bild-MCP nicht erreichbar ist.</summary>
    public async Task<bool> VerbindenAsync()
    {
        try
        {
            await RpcAsync("initialize", new JsonObject
            {
                ["protocolVersion"] = "2025-06-18", ["capabilities"] = new JsonObject(),
                ["clientInfo"] = new JsonObject { ["name"] = "Local KI Chat", ["version"] = "1.0" },
            }, null, CancellationToken.None, 15000);
            JsonNode? r = await RpcAsync("tools/list", new JsonObject(), null, CancellationToken.None, 30000);
            Werkzeuge = (r?["tools"]?.AsArray() ?? new JsonArray())
                .Select(t => new McpWerkzeug(t?["name"]?.GetValue<string>() ?? "", t?["description"]?.GetValue<string>() ?? "",
                                             t?["inputSchema"]?.DeepClone() ?? new JsonObject { ["type"] = "object" }))
                .Where(t => t.Name.Length > 0).ToList();
            Verbunden = true;
        }
        catch { Verbunden = false; Werkzeuge = new(); }
        return Verbunden;
    }

    /// <summary>Werkzeug aufrufen; fortschritt bekommt Lebenszeichen wie "läuft seit 45 s".</summary>
    public async Task<McpErgebnis> AufrufenAsync(string name, JsonObject argumente, Action<McpFortschritt>? fortschritt, CancellationToken ct)
    {
        JsonNode? r = await RpcAsync("tools/call", new JsonObject
        {
            ["name"] = name, ["arguments"] = argumente,
            ["_meta"] = new JsonObject { ["progressToken"] = "chat-" + naechsteId },
        }, fortschritt, ct, 0);
        var erg = new McpErgebnis { Fehler = r?["isError"] is JsonValue v && v.TryGetValue(out bool b) && b };
        var text = new StringBuilder();
        foreach (JsonNode? c in r?["content"]?.AsArray() ?? new JsonArray())
        {
            string typ = c?["type"]?.GetValue<string>() ?? "";
            if (typ == "text") text.AppendLine(c!["text"]?.GetValue<string>());
            else if (typ == "image" && c!["data"]?.GetValue<string>() is string d)
                erg.Bilder.Add(new McpBild(Convert.FromBase64String(d), c["mimeType"]?.GetValue<string>() ?? "image/png"));
        }
        erg.Text = text.ToString().Trim();
        // Download-Links (volle Größe) aus dem Text – die stellt der Bild-MCP ans Ende
        foreach (Match m in Regex.Matches(erg.Text, @"https?://\S+/bilder/\S+"))
            erg.Downloads.Add(m.Value.TrimEnd('.', ',', ')'));
        return erg;
    }

    /// <summary>Bild zum PC schicken (POST /hochladen) → "upload:&lt;name&gt;".</summary>
    public async Task<string> HochladenAsync(byte[] daten, string name, CancellationToken ct)
    {
        using var inhalt = new ByteArrayContent(daten);
        inhalt.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using HttpResponseMessage r = await http.PostAsync($"{basis}/hochladen?name={Uri.EscapeDataString(name)}", inhalt, ct);
        string text = await r.Content.ReadAsStringAsync(ct);
        if (!r.IsSuccessStatusCode) throw new Exception("Hochladen fehlgeschlagen: " + text);
        return JsonNode.Parse(text)?["bild"]?.GetValue<string>() ?? throw new Exception("Bild-MCP lieferte keinen Upload-Namen");
    }

    /// <summary>Datei in voller Größe vom Bild-MCP laden (/bilder/…, mit Key).</summary>
    public async Task<byte[]> LadenAsync(string url, CancellationToken ct)
    {
        // Adresse kann vom Bild-MCP mit einem anderen Hostnamen kommen – Pfad an unsere Adresse hängen
        int i = url.IndexOf("/bilder/", StringComparison.Ordinal);
        return await http.GetByteArrayAsync(i >= 0 ? basis + url[i..] : url, ct);
    }

    private static int? Ganz(JsonNode? n) => n is JsonValue v && v.TryGetValue(out double d) ? (int)d : null;

    private async Task<JsonNode?> RpcAsync(string methode, JsonObject parameter, Action<McpFortschritt>? fortschritt, CancellationToken ct, int timeoutMs)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (timeoutMs > 0) cts.CancelAfter(timeoutMs);
        int id = naechsteId++;
        var nachricht = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = methode, ["params"] = parameter };
        using var req = new HttpRequestMessage(HttpMethod.Post, basis + "/mcp") { Content = new StringContent(nachricht.ToJsonString(), Encoding.UTF8, "application/json") };
        req.Headers.Accept.ParseAdd("application/json");
        req.Headers.Accept.ParseAdd("text/event-stream");
        using HttpResponseMessage r = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        if ((int)r.StatusCode == 401) throw new Exception("Bild-MCP: API-Key falsch oder fehlt.");
        r.EnsureSuccessStatusCode();
        JsonNode? antwort = null;
        if (r.Content.Headers.ContentType?.MediaType == "text/event-stream")
        {
            using var leser = new StreamReader(await r.Content.ReadAsStreamAsync(cts.Token), Encoding.UTF8);
            while (await leser.ReadLineAsync(cts.Token) is string zeile)
            {
                if (!zeile.StartsWith("data:", StringComparison.Ordinal)) continue;
                JsonNode? j = JsonNode.Parse(zeile[5..]);
                if (j?["method"]?.GetValue<string>() == "notifications/progress")
                {
                    JsonNode? p = j["params"];
                    fortschritt?.Invoke(new McpFortschritt(p?["message"]?.GetValue<string>() ?? "läuft …", p?["comfy"]?.GetValue<string>(),
                        Ganz(p?["schritt"]), Ganz(p?["max"]), Ganz(p?["durchgang"]), Ganz(p?["wartend"]), Ganz(p?["sekunden"])));
                }
                else if (j?["id"] != null) { antwort = j; break; }
            }
        }
        else antwort = JsonNode.Parse(await r.Content.ReadAsStringAsync(cts.Token));
        if (antwort?["error"] is JsonNode e) throw new Exception("Bild-MCP: " + (e["message"]?.ToString() ?? e.ToJsonString()));
        return antwort?["result"];
    }
}
