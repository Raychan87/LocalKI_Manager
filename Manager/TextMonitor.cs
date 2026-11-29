using System.Text.Json;
using System.Text.RegularExpressions;

namespace LokalKI.Tray;

/// <summary>Laufende Textanfrage. Phase: "Prompt" (liest die Eingabe) oder "Antwort" (schreibt).</summary>
internal sealed record TextLive(
    string Modell, string Phase,
    int? PromptGelesen, int? PromptGesamt, int Wiederverwendet, double? PromptTokS,
    int Erzeugt, double? TokS, double? TokSMittel, double? Sekunden, int Warteschlange);

/// <summary>Abgeschlossene Textanfrage.</summary>
internal sealed record TextLetzte(
    string Modell, int PromptTokens, int PromptGelesen, int Wiederverwendet, double? PromptTokS, double? PromptSek,
    int Ausgabe, double? TokS, double? AntwortSek, DateTime Ende);

/// <summary>
/// Fragt die geladenen Textmodelle direkt an ihrem eigenen Port ab (nicht über llama-swap, damit die TTL nicht verlängert wird).
/// Strata: GET /metrics (JSON mit "live" und "requests"). llama.cpp: GET /slots (erzeugte Token je Slot, daraus Token/s).
/// </summary>
internal sealed class TextMonitor : IDisposable
{
    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(3) };
    private readonly Dictionary<string, (int N, DateTime Zeit, DateTime Start, double? TokS)> slotStand = new();
    private readonly HashSet<string> ohneSlots = new();

    public async Task<(TextLive? Live, TextLetzte? Letzte)> AbfragenAsync(IEnumerable<LaufendesModell> modelle)
    {
        TextLive? live = null;
        TextLetzte? letzte = null;
        foreach (LaufendesModell m in modelle)
        {
            if (m.Id == "comfyui_auto" || !m.Bereit || Adresse(m) is not string url) continue;
            try
            {
                TextLive? l;
                TextLetzte? e = null;
                if (IstStrata(m)) (l, e) = await StrataAsync(m, url);
                else l = await SlotsAsync(m, url);
                if (l != null && live == null) live = l;
                if (e != null && (letzte == null || e.Ende > letzte.Ende)) letzte = e;
            }
            catch { /* Modell antwortet gerade nicht - beim nächsten Takt wieder */ }
        }
        return (live, letzte);
    }

    private static bool IstStrata(LaufendesModell m) =>
        (m.Cmd ?? "").Contains("strata", StringComparison.OrdinalIgnoreCase);

    /// <summary>Eigener Port des Modells (aus /running, sonst aus der Startzeile).</summary>
    public static string? Adresse(LaufendesModell m)
    {
        if (!string.IsNullOrEmpty(m.Proxy) && m.Proxy.StartsWith("http", StringComparison.OrdinalIgnoreCase) && !m.Proxy.Contains("${"))
            return m.Proxy.TrimEnd('/');
        if (m.Cmd != null)
        {
            Match t = Regex.Match(m.Cmd, @"--?port\s+(\d+)", RegexOptions.IgnoreCase);
            if (t.Success) return "http://127.0.0.1:" + t.Groups[1].Value;
        }
        return null;
    }

    // ------------------------------------------------------------------ Strata

    private async Task<(TextLive?, TextLetzte?)> StrataAsync(LaufendesModell m, string url)
    {
        string text = await http.GetStringAsync(url + "/metrics");
        using JsonDocument doc = JsonDocument.Parse(text);
        JsonElement root = doc.RootElement;

        TextLive? live = null;
        if (Json.Feld(root, "live") is JsonElement l)
        {
            string zustand = Json.Text(l, "state") ?? "idle";
            int erzeugt = (int)(Json.Zahl(l, "generated") ?? 0);
            bool arbeitet = erzeugt > 0 || Json.Zahl(l, "prompt_total") != null || Json.Zahl(l, "prompt_tokens") != null
                            || (Json.Zahl(l, "queued") ?? 0) > 0;
            if (zustand != "idle" && arbeitet)
            {
                string phase = Json.Text(l, "phase") ?? "";
                bool schreibt = erzeugt > 0 || phase.Contains("decod", StringComparison.OrdinalIgnoreCase)
                                || phase.Contains("answer", StringComparison.OrdinalIgnoreCase);
                int? gesamt = Ganz(Json.Zahl(l, "prompt_total") ?? Json.Zahl(l, "prompt_tokens"));
                int? gelesen = Ganz(Json.Zahl(l, "prompt_read"));
                double? sek = Json.Zahl(l, "elapsed_s");
                double? tokSMittel = Positiv(Json.Zahl(l, "tok_s_mean"));
                // prefill_tok_s_mean ist bei manchen Engines ein Mittel über mehrere Anfragen -> selbst rechnen:
                // beim Lesen gelesene Token / Laufzeit, beim Schreiben Prompt / (Laufzeit - Schreibzeit)
                double? promptTokS = null;
                if (!schreibt && gelesen is int gl && gl > 0 && sek is double s1 && s1 > 0.3) promptTokS = gl / s1;
                else if (schreibt && gesamt is int gs && gs > 0 && sek is double s2 && tokSMittel is double tm)
                {
                    double lesen = s2 - erzeugt / tm;
                    if (lesen > 0.3) promptTokS = gs / lesen;
                }
                live = new TextLive(
                    m.Anzeigename, schreibt ? "Antwort" : "Prompt",
                    gelesen, gesamt, (int)(Json.Zahl(l, "reused") ?? 0), promptTokS,
                    erzeugt, Positiv(Json.Zahl(l, "tok_s")), tokSMittel, sek, (int)(Json.Zahl(l, "queued") ?? 0));
            }
        }

        TextLetzte? letzte = null;
        if (Json.Feld(root, "requests") is JsonElement reqs && reqs.ValueKind == JsonValueKind.Array)
        {
            JsonElement? neu = null;
            double best = double.MinValue;
            foreach (JsonElement r in reqs.EnumerateArray())
                if ((Json.Zahl(r, "time") ?? 0) is double t && t > best) { best = t; neu = r; }
            if (neu is JsonElement e)
            {
                int prompt = (int)(Json.Zahl(e, "prompt_tokens") ?? Json.Zahl(e, "prompt_total") ?? 0);
                int gelesen = (int)(Json.Zahl(e, "prompt_read") ?? prompt);
                int ausgabe = (int)(Json.Zahl(e, "output_tokens") ?? 0);
                double? promptMs = Positiv(Json.Zahl(e, "prompt_ms"));
                double? decodeMs = Positiv(Json.Zahl(e, "decode_ms"));
                double? tokS = Positiv(Json.Zahl(e, "decode_tok_s"))
                               ?? (decodeMs is double d && ausgabe > 1 ? ausgabe / (d / 1000) : (double?)null);
                double start = Json.Zahl(e, "time") ?? 0;
                double ende = start + (Json.Zahl(e, "duration_s") ?? 0);
                letzte = new TextLetzte(
                    m.Anzeigename, prompt, gelesen, (int)(Json.Zahl(e, "reused") ?? 0),
                    promptMs is double p && gelesen > 0 ? gelesen / (p / 1000) : (double?)null, promptMs / 1000,
                    ausgabe, tokS, decodeMs / 1000,
                    DateTimeOffset.FromUnixTimeMilliseconds((long)(ende * 1000)).LocalDateTime);
            }
        }
        return (live, letzte);
    }

    // ------------------------------------------------------------------ llama.cpp

    private async Task<TextLive?> SlotsAsync(LaufendesModell m, string url)
    {
        if (ohneSlots.Contains(m.Id)) return null;
        using HttpResponseMessage antwort = await http.GetAsync(url + "/slots");
        if (!antwort.IsSuccessStatusCode)
        {
            if ((int)antwort.StatusCode is 404 or 501) ohneSlots.Add(m.Id);   // mit --no-slots gestartet
            return null;
        }
        using JsonDocument doc = JsonDocument.Parse(await antwort.Content.ReadAsStringAsync());
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;

        bool aktiv = false;
        int erzeugt = 0, prompt = 0;
        foreach (JsonElement s in doc.RootElement.EnumerateArray())
        {
            if (Json.Text(s, "is_processing") != "true") continue;
            aktiv = true;
            JsonElement? nt = Json.Feld(s, "next_token");
            if (nt is JsonElement n && n.ValueKind == JsonValueKind.Array && n.GetArrayLength() > 0) nt = n[0];
            erzeugt += (int)((nt is JsonElement x ? Json.Zahl(x, "n_decoded") : null) ?? Json.Zahl(s, "n_decoded") ?? 0);
            prompt += (int)(Json.Zahl(s, "n_prompt_tokens") ?? 0);
        }

        DateTime jetzt = DateTime.Now;
        if (!aktiv) { slotStand.Remove(m.Id); return null; }

        double? tokS = null;
        DateTime start = jetzt;
        if (slotStand.TryGetValue(m.Id, out var alt) && erzeugt >= alt.N)
        {
            start = alt.Start;
            double sek = (jetzt - alt.Zeit).TotalSeconds;
            tokS = erzeugt > alt.N && sek > 0.2 ? (erzeugt - alt.N) / sek : alt.TokS;
        }
        slotStand[m.Id] = (erzeugt, jetzt, start, tokS);
        return new TextLive(m.Anzeigename, erzeugt > 0 ? "Antwort" : "Prompt",
            null, prompt > 0 ? prompt : null, 0, null, erzeugt, tokS, null, (jetzt - start).TotalSeconds, 0);
    }

    private static int? Ganz(double? d) => d is double x ? (int)x : null;
    private static double? Positiv(double? d) => d is double x && x > 0 && double.IsFinite(x) ? x : null;

    public void Dispose() => http.Dispose();
}
