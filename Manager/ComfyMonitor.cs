using System.Net.WebSockets;
using System.Text.Json;

namespace LokalKI.Tray;

internal sealed record ComfyStand(bool Rechnet, int Wartend, int? Schritt, int? Max, int Durchgang, bool Live);

/// <summary>
/// Beobachtet ComfyUI direkt über dessen eigenen Port (nicht über llama-swap),
/// damit die Abfragen den Entlade-Timer (ttl) von llama-swap nicht zurücksetzen.
/// Fortschritt per WebSocket, Warteschlange per /queue.
/// </summary>
internal sealed class ComfyMonitor : IDisposable
{
    private readonly object sperre = new();
    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(3) };
    private readonly string clientId = Guid.NewGuid().ToString("N");
    private CancellationTokenSource? cts;
    private string? adresse;

    private bool wsVerbunden, wsRechnet;
    private int? schritt, max;
    private int durchgang, wsWartend;

    /// <summary>Mit ComfyUI verbinden (Adresse wie http://127.0.0.1:5801) oder mit null trennen.</summary>
    public void Verbinden(string? httpAdresse)
    {
        if (httpAdresse == adresse) return;
        cts?.Cancel();
        cts?.Dispose();
        cts = null;
        adresse = httpAdresse;
        lock (sperre) { wsVerbunden = false; wsRechnet = false; schritt = null; max = null; durchgang = 0; wsWartend = 0; }
        if (httpAdresse == null) return;

        cts = new CancellationTokenSource();
        string ws = httpAdresse.Replace("https://", "wss://").Replace("http://", "ws://").TrimEnd('/') + "/ws?clientId=" + clientId;
        CancellationToken token = cts.Token;
        _ = Task.Run(() => SchleifeAsync(ws, token));
    }

    public async Task<ComfyStand?> StandAsync()
    {
        string? a = adresse;
        if (a == null) return null;
        int laufend = 0, wartend = 0;
        bool queueOk = false;
        try
        {
            string text = await http.GetStringAsync(a.TrimEnd('/') + "/queue");
            using JsonDocument doc = JsonDocument.Parse(text);
            JsonElement? r = Json.Feld(doc.RootElement, "queue_running");
            JsonElement? p = Json.Feld(doc.RootElement, "queue_pending");
            if (r is JsonElement ra && ra.ValueKind == JsonValueKind.Array) laufend = ra.GetArrayLength();
            if (p is JsonElement pa && pa.ValueKind == JsonValueKind.Array) wartend = pa.GetArrayLength();
            queueOk = true;
        }
        catch { }

        lock (sperre)
        {
            bool rechnet = laufend > 0 || wsRechnet;
            if (!queueOk) wartend = Math.Max(0, wsWartend - (rechnet ? 1 : 0));
            return new ComfyStand(rechnet, wartend, rechnet ? schritt : null, rechnet ? max : null, durchgang, wsVerbunden);
        }
    }

    private async Task SchleifeAsync(string ws, CancellationToken ct)
    {
        var puffer = new byte[64 * 1024];
        while (!ct.IsCancellationRequested)
        {
            using (var sock = new ClientWebSocket())
            {
                try
                {
                    await sock.ConnectAsync(new Uri(ws), ct);
                    lock (sperre) wsVerbunden = true;
                    using var text = new MemoryStream();
                    while (sock.State == WebSocketState.Open && !ct.IsCancellationRequested)
                    {
                        text.SetLength(0);
                        WebSocketReceiveResult r;
                        do
                        {
                            r = await sock.ReceiveAsync(new ArraySegment<byte>(puffer), ct);
                            if (r.MessageType == WebSocketMessageType.Text) text.Write(puffer, 0, r.Count);
                        } while (!r.EndOfMessage && r.MessageType != WebSocketMessageType.Close);

                        if (r.MessageType == WebSocketMessageType.Close) break;
                        if (r.MessageType == WebSocketMessageType.Text && text.Length > 0)
                            Verarbeite(text.GetBuffer(), (int)text.Length);   // Binärnachrichten = Vorschaubilder, ignorieren
                    }
                }
                catch (OperationCanceledException) { break; }
                catch { }
            }
            lock (sperre) { wsVerbunden = false; wsRechnet = false; schritt = null; max = null; }
            try { await Task.Delay(3000, ct); } catch { break; }
        }
    }

    private void Verarbeite(byte[] daten, int laenge)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(new ReadOnlyMemory<byte>(daten, 0, laenge));
            JsonElement root = doc.RootElement;
            string? typ = Json.Text(root, "type");
            JsonElement data = Json.Feld(root, "data") ?? default;
            lock (sperre)
            {
                switch (typ)
                {
                    case "status":
                        JsonElement? st = Json.Feld(data, "status");
                        JsonElement? ei = st is JsonElement s ? Json.Feld(s, "exec_info") : null;
                        if (ei is JsonElement e && Json.Zahl(e, "queue_remaining") is double rest)
                        {
                            wsWartend = (int)rest;
                            if (rest == 0) { wsRechnet = false; schritt = null; max = null; }
                        }
                        break;
                    case "execution_start":
                        wsRechnet = true; schritt = null; max = null; durchgang = 0;
                        break;
                    case "executing":
                        if (Json.Feld(data, "node") is null) { wsRechnet = false; schritt = null; max = null; }
                        else wsRechnet = true;
                        break;
                    case "progress":
                        int? v = (int?)Json.Zahl(data, "value"), m = (int?)Json.Zahl(data, "max");
                        if (v is int wert)
                        {
                            if (schritt is null || wert < schritt) durchgang++;   // neuer Sampler-Durchgang (z. B. Hires-Fix)
                            schritt = wert; max = m; wsRechnet = true;
                        }
                        break;
                    case "execution_success":
                    case "execution_error":
                    case "execution_interrupted":
                        wsRechnet = false; schritt = null; max = null;
                        break;
                }
            }
        }
        catch { }
    }

    public void Dispose()
    {
        cts?.Cancel();
        cts?.Dispose();
        http.Dispose();
    }
}
