using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LokalKI.Tray;

internal sealed record BildDatei(string Name, string Ordner, string? Url, long Groesse, string? Sha256, string? Seite, string? Lizenz, bool Vorhanden);

internal sealed record BildRezept(string Name, string? Bereich, string Titel, bool Nsfw, List<string> Fehlt);

/// <summary>
/// Bildmodelle für die Rezepte: Welche Dateien fehlen, sagt der Bild-MCP (comfy_mcp.py --fehlende-modelle, eine Quelle
/// für die Regeln). Quellen stehen in ComfyUI-MCP\modelle.json. Geladen wird nach Tools\ComfyUI\ComfyUI\models\&lt;Ordner&gt;,
/// erst als .part, mit SHA256-Prüfung.
/// </summary>
internal static class BildModelle
{
    private static readonly HttpClient http = Erzeugen();

    private static HttpClient Erzeugen()
    {
        var h = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        h.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Local_KI_Manager", "1.0"));
        return h;
    }

    public static async Task<(string ModelsOrdner, List<BildRezept> Rezepte, Dictionary<string, BildDatei> Dateien)> LesenAsync()
    {
        var psi = new ProcessStartInfo(Pfade.Python)
        {
            WorkingDirectory = Pfade.Mcp, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (string a in new[] { "-I", "-X", "utf8", Path.Combine(Pfade.Mcp, "comfy_mcp.py"), "--fehlende-modelle" }) psi.ArgumentList.Add(a);
        using Process p = Process.Start(psi) ?? throw new Exception("Python von ComfyUI startet nicht");
        Task<string> aus = p.StandardOutput.ReadToEndAsync();
        Task<string> err = p.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(60000);
        await p.WaitForExitAsync(cts.Token);
        string text = await aus;
        if (p.ExitCode != 0 || !text.TrimStart().StartsWith('{'))
            throw new Exception("Bild-MCP meldet einen Fehler: " + (await err).Trim().Split('\n').LastOrDefault());

        using JsonDocument doc = JsonDocument.Parse(text);
        JsonElement w = doc.RootElement;
        var dateien = new Dictionary<string, BildDatei>(StringComparer.OrdinalIgnoreCase);
        if (Json.Feld(w, "dateien") is JsonElement d && d.ValueKind == JsonValueKind.Object)
            foreach (JsonProperty x in d.EnumerateObject())
                dateien[x.Name] = new BildDatei(x.Name, Json.Text(x.Value, "ordner") ?? "", Json.Text(x.Value, "url"),
                    (long)(Json.Zahl(x.Value, "groesse") ?? 0), Json.Text(x.Value, "sha256"), Json.Text(x.Value, "seite"),
                    Json.Text(x.Value, "lizenz"), Json.Feld(x.Value, "vorhanden") is JsonElement v && v.ValueKind == JsonValueKind.True);
        var rezepte = new List<BildRezept>();
        if (Json.Feld(w, "rezepte") is JsonElement r && r.ValueKind == JsonValueKind.Array)
            foreach (JsonElement x in r.EnumerateArray())
                rezepte.Add(new BildRezept(Json.Text(x, "name") ?? "?", Json.Text(x, "bereich"), Json.Text(x, "titel") ?? "",
                    Json.Feld(x, "nsfw") is JsonElement n && n.ValueKind == JsonValueKind.True, Json.Liste(x, "fehlt").ToList()));
        return (Json.Text(w, "models_ordner") ?? Path.Combine(Pfade.ComfyUI, "ComfyUI", "models"), rezepte, dateien);
    }

    /// <summary>Eine Datei laden und prüfen. Anmeldung: HF_TOKEN (huggingface.co) bzw. CIVITAI_TOKEN (civitai.com).</summary>
    public static async Task LadenAsync(BildDatei datei, string modelsOrdner, IProgress<(long Gelesen, long Gesamt)> fortschritt, CancellationToken ct)
    {
        if (datei.Url == null) throw new Exception($"Für {datei.Name} ist keine Download-Quelle bekannt.");
        string ziel = Path.Combine(modelsOrdner, datei.Ordner, datei.Name);
        Directory.CreateDirectory(Path.GetDirectoryName(ziel)!);
        using var anfrage = new HttpRequestMessage(HttpMethod.Get, datei.Url);
        string? token = datei.Url.Contains("huggingface.co") ? Umgebung("HF_TOKEN") : datei.Url.Contains("civitai.com") ? Umgebung("CIVITAI_TOKEN") : null;
        if (token != null) anfrage.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage r = await http.SendAsync(anfrage, HttpCompletionOption.ResponseHeadersRead, ct);
        if ((int)r.StatusCode is 401 or 403)
            throw new Exception($"{datei.Name}: Download verlangt eine Anmeldung ({(datei.Url.Contains("civitai") ? "CIVITAI_TOKEN" : "HF_TOKEN")} setzen) – oder von Hand laden: {datei.Seite}");
        r.EnsureSuccessStatusCode();
        long gesamt = r.Content.Headers.ContentLength ?? datei.Groesse;
        string teil = ziel + ".part";
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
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
        if (datei.Sha256 != null && !string.Equals(ist, datei.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(teil);
            throw new Exception($"{datei.Name}: Prüfsumme stimmt nicht (Download beschädigt oder Datei geändert) – gelöscht.");
        }
        File.Move(teil, ziel, true);
    }

    private static string? Umgebung(string name)
    {
        string? w = Environment.GetEnvironmentVariable(name) ?? Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User);
        return string.IsNullOrWhiteSpace(w) ? null : w.Trim();
    }
}
