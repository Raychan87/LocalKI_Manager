using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LokalKI.Tray;

internal sealed record LaufendesModell(string Id, string Status, string? Proxy, string? Cmd, string? Name = null)
{
    public bool Bereit => Status == "ready";
    public bool Wechselt => Status is "starting" or "stopping";

    public string Anzeigename => !string.IsNullOrWhiteSpace(Name) ? Name! : Id switch
    {
        "comfyui_auto" => "ComfyUI",
        "unsloth-ud-iq4_xs-v31" => "Strata (Qwen3.8 Flash Next)",
        _ => Id,
    };

    public string StatusText => Status switch
    {
        "ready" => "bereit",
        "starting" => "lädt …",
        "stopping" => "wird beendet …",
        "stopped" => "gestoppt",
        "shutdown" => "heruntergefahren",
        _ => Status,
    };
}

internal sealed record ModellEintrag(string Id, string Name)
{
    public override string ToString() => Name == Id ? Id : $"{Name}  ({Id})";
}

internal sealed record TokenInfo(string Modell, double TokensProSek, double PromptProSek, int Ausgabe, int Eingabe, DateTime? Zeit);

/// <summary>Zugriff auf llama-swap (Port 9292) mit dem API-Key wie im Startmenü.</summary>
internal sealed class SwapClient : IDisposable
{
    public const int Port = 9292;
    public static readonly string Basis = $"http://127.0.0.1:{Port}";

    private readonly HttpClient http;
    private readonly HttpClient httpLang;   // Modell vorladen kann mehrere Minuten dauern
    public string Key { get; }
    public bool TokenVerfuegbar { get; private set; } = true;

    public SwapClient()
    {
        Key = LeseKey();
        http = new HttpClient { BaseAddress = new Uri(Basis), Timeout = TimeSpan.FromSeconds(30) };
        httpLang = new HttpClient { BaseAddress = new Uri(Basis), Timeout = TimeSpan.FromMinutes(10) };
        if (Key.Length > 0)
        {
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Key);
            httpLang.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Key);
        }
    }

    public void Dispose()
    {
        http.Dispose();
        httpLang.Dispose();
    }

    /// <summary>Alle Modelle aus /v1/models (für die Auswahl im Statusfenster).</summary>
    public async Task<List<ModellEintrag>?> ModelleAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(4000);
            string text = await http.GetStringAsync("/v1/models", cts.Token);
            using JsonDocument doc = JsonDocument.Parse(text);
            var liste = new List<ModellEintrag>();
            if (Json.Feld(doc.RootElement, "data") is JsonElement daten && daten.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement e in daten.EnumerateArray())
                {
                    string? id = Json.Text(e, "id");
                    if (string.IsNullOrEmpty(id) || liste.Any(m => m.Id == id)) continue;
                    string? name = Json.Text(e, "name");
                    liste.Add(new ModellEintrag(id, string.IsNullOrWhiteSpace(name) ? id : name));
                }
            }
            return liste;
        }
        catch { return null; }
    }

    /// <summary>Modell vorladen, wie der Knopf in der llama-swap-Oberfläche (GET /upstream/&lt;id&gt;/). null = ok.</summary>
    public async Task<string?> LadenAsync(string id)
    {
        try
        {
            using HttpResponseMessage r = await httpLang.GetAsync($"/upstream/{Uri.EscapeDataString(id)}/?_={DateTime.Now.Ticks}");
            return r.IsSuccessStatusCode || (int)r.StatusCode == 404 ? null : $"Status {(int)r.StatusCode}";
        }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>Ein einzelnes Modell entladen. null = ok.</summary>
    public async Task<string?> EntladenAsync(string id)
    {
        try
        {
            using HttpResponseMessage r = await httpLang.PostAsync($"/api/models/unload/{Uri.EscapeDataString(id)}", null);
            return r.IsSuccessStatusCode ? null : $"Status {(int)r.StatusCode}";
        }
        catch (Exception ex) { return ex.Message; }
    }

    // Reihenfolge: Umgebung, Benutzer-Umgebung, erster Eintrag unter apiKeys in config.yaml
    private static string LeseKey()
    {
        string? k = Environment.GetEnvironmentVariable("LLAMA_SWAP_KEY");
        if (string.IsNullOrWhiteSpace(k))
            k = Environment.GetEnvironmentVariable("LLAMA_SWAP_KEY", EnvironmentVariableTarget.User);
        if (!string.IsNullOrWhiteSpace(k)) return k.Trim();

        try
        {
            string cfg = Pfade.SwapConfig;
            if (!File.Exists(cfg)) return "";
            bool drin = false;
            foreach (string zeile in File.ReadLines(cfg))
            {
                if (zeile.StartsWith("apiKeys:", StringComparison.Ordinal)) { drin = true; continue; }
                if (!drin) continue;
                Match m = Regex.Match(zeile, "^\\s*-\\s*\"?([^\"\\s]+)\"?");
                if (m.Success) return m.Groups[1].Value;
                if (zeile.Length > 0 && !char.IsWhiteSpace(zeile[0]) && !zeile.StartsWith('#')) break;
            }
        }
        catch { }
        return "";
    }

    public async Task<bool> LaeuftAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(1500);
            using HttpResponseMessage r = await http.GetAsync("/health", cts.Token);
            return (int)r.StatusCode < 500;
        }
        catch { return false; }
    }

    public async Task<List<LaufendesModell>?> LaufendAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(3000);
            string text = await http.GetStringAsync("/running", cts.Token);
            using JsonDocument doc = JsonDocument.Parse(text);
            JsonElement? liste = Json.Feld(doc.RootElement, "running");
            var ergebnis = new List<LaufendesModell>();
            if (liste is JsonElement arr && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement e in arr.EnumerateArray())
                {
                    string? id = Json.Text(e, "model");
                    if (string.IsNullOrEmpty(id)) continue;
                    ergebnis.Add(new LaufendesModell(id, Json.Text(e, "state") ?? "ready", Json.Text(e, "proxy"), Json.Text(e, "cmd"),
                        Json.Text(e, "name")));   // name aus config.yaml
                }
            }
            return ergebnis;
        }
        catch { return null; }
    }

    /// <summary>Letzte Anfrage an ein Textmodell (llama-swap /api/metrics/activity, wie die Seite "Activity" der Oberfläche).</summary>
    public async Task<TokenInfo?> LetzteTokenAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(4000);
            string? text = null;
            // neuere llama-swap-Versionen: /api/metrics/activity, ältere: /api/metrics
            foreach (string pfad in new[] { "/api/metrics/activity", "/api/metrics" })
            {
                using HttpResponseMessage r = await http.GetAsync(pfad, cts.Token);
                if (!r.IsSuccessStatusCode) continue;
                text = await r.Content.ReadAsStringAsync(cts.Token);
                break;
            }
            TokenVerfuegbar = text != null;
            if (text == null) return null;
            using JsonDocument doc = JsonDocument.Parse(text);
            JsonElement liste = doc.RootElement;
            if (liste.ValueKind == JsonValueKind.Object)
            {
                JsonElement gefunden = default;
                foreach (JsonProperty p in liste.EnumerateObject())
                    if (p.Value.ValueKind == JsonValueKind.Array) { gefunden = p.Value; break; }
                liste = gefunden;
            }
            if (liste.ValueKind != JsonValueKind.Array || liste.GetArrayLength() == 0) return null;

            // neuester Eintrag: höchste id, sonst der letzte
            JsonElement neu = liste[liste.GetArrayLength() - 1];
            double best = double.MinValue;
            foreach (JsonElement e in liste.EnumerateArray())
            {
                double? id = Json.Zahl(e, "id");
                if (id is double d && d > best) { best = d; neu = e; }
            }

            DateTime? zeit = null;
            if (DateTime.TryParse(Json.Text(neu, "timestamp"), out DateTime t)) zeit = t.ToLocalTime();
            JsonElement timings = Json.Feld(neu, "timings") ?? default;   // llama-server-Werte, falls oben fehlend
            return new TokenInfo(
                Json.Text(neu, "model") ?? "?",
                Json.Zahl(neu, "tokens_per_second") ?? Json.Zahl(timings, "predicted_per_second") ?? -1,
                Json.Zahl(neu, "prompt_per_second") ?? Json.Zahl(timings, "prompt_per_second") ?? -1,
                (int)(Json.Zahl(neu, "output_tokens") ?? 0),
                (int)(Json.Zahl(neu, "input_tokens") ?? 0),
                zeit);
        }
        catch { return null; }
    }

    public async Task EntladenAsync()
    {
        try
        {
            using HttpResponseMessage r = await http.PostAsync("/api/models/unload", null);
            if (!r.IsSuccessStatusCode)
            {
                using HttpResponseMessage alt = await http.GetAsync("/unload");   // ältere llama-swap-Versionen
            }
        }
        catch { }
        await Task.Run(() => Ausfuehren("cmd.exe", "/c strata launch --stop", 30000));
    }

    public static bool ProzessLaeuft() => Process.GetProcessesByName("llama-swap").Length > 0;

    private static readonly object logSperre = new();
    private static StreamWriter? swapLog;

    /// <summary>
    /// llama-swap unsichtbar starten (kein Konsolenfenster). Die Ausgabe landet in Data\Logs\llama-swap.log.
    /// Was llama-swap startet (Strata, ComfyUI, llama-server), erbt die unsichtbare Konsole.
    /// Arbeitsordner ist der LokalKI-Ordner: die Pfade in config.yaml (Tools/…, Data/…, Config/…) sind relativ dazu.
    /// </summary>
    public static bool Starten()
    {
        string exe = Path.Combine(Pfade.SwapOrdner, "llama-swap.exe");
        if (!File.Exists(exe) || !File.Exists(Pfade.SwapConfig)) return false;
        lock (logSperre)
        {
            swapLog?.Dispose();
            swapLog = new StreamWriter(Pfade.Log("llama-swap.log"), false,
                                       new System.Text.UTF8Encoding(false)) { AutoFlush = true };
        }
        var p = new Process
        {
            StartInfo = new ProcessStartInfo(exe, $"--config \"{Pfade.SwapConfig}\" --listen 0.0.0.0:{Port}")
            {
                WorkingDirectory = Pfade.Root,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            },
        };
        DataReceivedEventHandler schreiben = (_, e) =>
        {
            if (e.Data == null) return;
            lock (logSperre) { try { swapLog?.WriteLine(e.Data); } catch { } }
        };
        p.OutputDataReceived += schreiben;
        p.ErrorDataReceived += schreiben;
        p.Start();
        Job.Aufnehmen(p);   // endet der Local KI Manager (auch per Task-Manager), endet llama-swap mit
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        return true;
    }

    public static void Beenden()
    {
        foreach (Process p in Process.GetProcessesByName("llama-swap"))
        {
            try { p.Kill(); } catch { }
            p.Dispose();
        }
    }

    public static void Ausfuehren(string datei, string argumente, int warteMs)
    {
        try
        {
            using Process? p = Process.Start(new ProcessStartInfo(datei, argumente)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            p?.WaitForExit(warteMs);
        }
        catch { }
    }
}
