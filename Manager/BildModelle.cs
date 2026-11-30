using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LokalKI.Tray;

internal sealed record BildDatei(string Name, string Ordner, string? Url, long Groesse, string? Sha256, string? Seite, string? Lizenz, bool Vorhanden);

/// <summary>
/// Bildmodelle für die Rezepte laden (Quellen: ComfyUI-MCP\modelle.json; welche fehlen, sagt BildVerwaltung).
/// Geladen wird nach Tools\ComfyUI\ComfyUI\models\&lt;Ordner&gt;, erst als .part, mit SHA256-Prüfung.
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
