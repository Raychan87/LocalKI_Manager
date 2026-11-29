using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LokalKI.Chat;

/// <summary>Werkzeuge "websuche" (DuckDuckGo, ohne Konto/Key) und "webseite_lesen" (Seite als Text) für das Modell.</summary>
internal static class WebWerkzeuge
{
    private static readonly HttpClient http = Erzeugen();

    private static HttpClient Erzeugen()
    {
        var h = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All, AllowAutoRedirect = true })
        { Timeout = TimeSpan.FromSeconds(25) };
        // DuckDuckGo und viele Seiten liefern nur Browsern vernünftige Antworten
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Safari/537.36");
        h.DefaultRequestHeaders.AcceptLanguage.ParseAdd("de-DE,de;q=0.9,en;q=0.8");
        return h;
    }

    public static JsonArray Definitionen() => new()
    {
        Funktion("websuche", "Sucht im Internet (DuckDuckGo) und liefert die besten Treffer mit Titel, Adresse und Kurztext. " +
                 "Für aktuelle Informationen, Fakten, Preise, Nachrichten. Danach wichtige Treffer mit webseite_lesen öffnen.",
                 new JsonObject { ["anfrage"] = new JsonObject { ["type"] = "string", ["description"] = "Suchbegriffe" } }, "anfrage"),
        Funktion("webseite_lesen", "Lädt eine Webseite und gibt ihren lesbaren Text zurück (gekürzt).",
                 new JsonObject { ["url"] = new JsonObject { ["type"] = "string", ["description"] = "Vollständige Adresse (https://…)" } }, "url"),
    };

    private static JsonObject Funktion(string name, string beschreibung, JsonObject eigenschaften, string pflicht) => new()
    {
        ["type"] = "function",
        ["function"] = new JsonObject
        {
            ["name"] = name, ["description"] = beschreibung,
            ["parameters"] = new JsonObject { ["type"] = "object", ["properties"] = eigenschaften, ["required"] = new JsonArray(pflicht) },
        },
    };

    public static bool Kennt(string name) => name is "websuche" or "webseite_lesen";

    public static async Task<string> AusfuehrenAsync(string name, JsonObject args, CancellationToken ct) => name switch
    {
        "websuche" => await SucheAsync(args["anfrage"]?.ToString() ?? "", ct),
        "webseite_lesen" => await LesenAsync(args["url"]?.ToString() ?? "", ct),
        _ => "Unbekanntes Werkzeug",
    };

    private static async Task<string> SucheAsync(string anfrage, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(anfrage)) return "Keine Suchbegriffe angegeben.";
        using var inhalt = new FormUrlEncodedContent(new Dictionary<string, string> { ["q"] = anfrage, ["kl"] = "de-de" });
        using HttpResponseMessage r = await http.PostAsync("https://html.duckduckgo.com/html/", inhalt, ct);
        string html = await r.Content.ReadAsStringAsync(ct);
        var treffer = new StringBuilder();
        int n = 0;
        foreach (Match m in Regex.Matches(html, @"<a[^>]+class=""result__a""[^>]+href=""([^""]+)""[^>]*>(.*?)</a>(.*?)(?=<a[^>]+class=""result__a""|$)", RegexOptions.Singleline))
        {
            string url = Ziel(WebUtility.HtmlDecode(m.Groups[1].Value));
            if (url.Contains("duckduckgo.com/y.js")) continue;   // Werbung
            string titel = Text(m.Groups[2].Value);
            Match s = Regex.Match(m.Groups[3].Value, @"class=""result__snippet""[^>]*>(.*?)</a>", RegexOptions.Singleline);
            treffer.AppendLine($"{++n}. {titel}\n   {url}\n   {(s.Success ? Text(s.Groups[1].Value) : "")}");
            if (n >= 8) break;
        }
        return n == 0 ? "Keine Treffer (oder die Suche wurde blockiert)." : $"Suchergebnisse für „{anfrage}“:\n" + treffer;
    }

    // DuckDuckGo leitet über //duckduckgo.com/l/?uddg=<ziel> um
    private static string Ziel(string href)
    {
        Match u = Regex.Match(href, @"[?&]uddg=([^&]+)");
        if (u.Success) return Uri.UnescapeDataString(u.Groups[1].Value);
        return href.StartsWith("//") ? "https:" + href : href;
    }

    private static async Task<string> LesenAsync(string url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
            return "Ungültige Adresse – bitte mit https:// angeben.";
        using HttpResponseMessage r = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!r.IsSuccessStatusCode) return $"Seite nicht geladen: HTTP {(int)r.StatusCode}";
        string typ = r.Content.Headers.ContentType?.MediaType ?? "";
        if (!typ.Contains("html") && !typ.StartsWith("text/") && !typ.Contains("json") && !typ.Contains("xml"))
            return $"Die Adresse liefert keinen Text ({typ}).";
        var puffer = new MemoryStream();
        await using (Stream s = await r.Content.ReadAsStreamAsync(ct))
        {
            var b = new byte[81920];
            int n;
            while ((n = await s.ReadAsync(b, ct)) > 0 && puffer.Length < 3_000_000) puffer.Write(b, 0, n);
        }
        Encoding kodierung = Encoding.UTF8;
        try { if (r.Content.Headers.ContentType?.CharSet is string cs && cs.Length > 0) kodierung = Encoding.GetEncoding(cs.Trim('"')); } catch { }
        string roh = kodierung.GetString(puffer.ToArray());
        string titel = Regex.Match(roh, @"<title[^>]*>(.*?)</title>", RegexOptions.Singleline | RegexOptions.IgnoreCase) is { Success: true } t ? Text(t.Groups[1].Value) : "";
        string text = typ.Contains("html") ? HtmlZuText(roh) : roh;
        const int max = 15000;
        if (text.Length > max) text = text[..max] + "\n… (gekürzt)";
        return $"Seite: {uri}\nTitel: {titel}\n\n{text}";
    }

    private static string HtmlZuText(string html)
    {
        string s = Regex.Replace(html, @"<(script|style|noscript|svg|nav|footer|header|form|iframe)[^>]*>.*?</\1>", " ", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"<!--.*?-->", " ", RegexOptions.Singleline);
        s = Regex.Replace(s, @"<(br|/p|/div|/li|/h[1-6]|/tr|/section|/article)[^>]*>", "\n", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"<li[^>]*>", "\n• ", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"<h([1-6])[^>]*>", m => "\n" + new string('#', int.Parse(m.Groups[1].Value)) + " ", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"<[^>]+>", " ");
        s = WebUtility.HtmlDecode(s);
        s = Regex.Replace(s, @"[ \t ]+", " ");
        s = Regex.Replace(s, @"\s*\n\s*(\n\s*)+", "\n\n");
        return s.Trim();
    }

    private static string Text(string html) => Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", "")), @"\s+", " ").Trim();
}
