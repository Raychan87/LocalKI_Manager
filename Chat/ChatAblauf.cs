using System.Text;
using System.Text.Json.Nodes;

namespace LokalKI.Chat;

/// <summary>Eingehender Anhang aus der Oberfläche (Datei-Auswahl, Ziehen, Strg+V).</summary>
internal sealed record NeuerAnhang(string Name, string Mime, byte[] Daten);

/// <summary>
/// Eine Runde im Chat: Nachricht speichern, Modell streamen lassen, Werkzeugaufrufe (Web, Bild-MCP) ausführen und
/// ihre Ergebnisse zurückgeben, bis das Modell ohne Aufruf antwortet. Meldungen an die Oberfläche über melden().
/// </summary>
internal sealed class ChatAblauf
{
    private const int MaxRunden = 10;
    private static readonly HashSet<string> TextEndungen = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".csv", ".json", ".xml", ".yaml", ".yml", ".ini", ".log", ".cs", ".py", ".js", ".ts", ".html", ".css",
        ".ps1", ".bat", ".cmd", ".sh", ".c", ".cpp", ".h", ".java", ".go", ".rs", ".sql", ".toml", ".csproj", ".sln", ".tsx", ".jsx",
    };

    private readonly LlmClient llm;
    private readonly McpClient mcp;
    private readonly Einstellungen einst;
    private readonly Action<JsonObject> melden;

    public ChatAblauf(LlmClient llm, McpClient mcp, Einstellungen einst, Action<JsonObject> melden)
    {
        this.llm = llm;
        this.mcp = mcp;
        this.einst = einst;
        this.melden = melden;
    }

    /// <summary>Adresse eines Chat-Bildes für die Oberfläche (virtueller Host daten.local = Datenordner).</summary>
    public static string Url(string relativ) => "https://daten.local/" + relativ.Replace('\\', '/');

    // ------------------------------------------------------------------ Nachricht des Nutzers

    public async Task<Nachricht> NutzerNachrichtAsync(ChatVerlauf chat, string text, List<NeuerAnhang> anhaenge, CancellationToken ct)
    {
        var n = new Nachricht { Rolle = "user", Text = text };
        string ordner = Path.Combine("chats", chat.Id, "anhang");
        Directory.CreateDirectory(Path.Combine(Einstellungen.Ordner, ordner));
        foreach (NeuerAnhang a in anhaenge)
        {
            string sicher = string.Concat(a.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            string rel = Path.Combine(ordner, Guid.NewGuid().ToString("N")[..8] + "_" + sicher);
            await File.WriteAllBytesAsync(Path.Combine(Einstellungen.Ordner, rel), a.Daten, ct);
            var anhang = new Anhang { Name = a.Name, Datei = rel, Mime = a.Mime };
            if (a.Mime.StartsWith("image/"))
            {
                anhang.Art = "bild";
                if (mcp.Verbunden)   // damit die Bild-Werkzeuge das Bild bearbeiten können (auch vom Notebook)
                {
                    try { anhang.Upload = await mcp.HochladenAsync(a.Daten, a.Name, ct); }
                    catch (Exception ex) { melden(Hinweis("Bild nicht zum PC hochgeladen: " + ex.Message)); }
                }
            }
            else if (TextEndungen.Contains(Path.GetExtension(a.Name)) || a.Mime.StartsWith("text/") || IstText(a.Daten))
                anhang.Art = "text";
            else
                anhang.Art = "datei";
            n.Anhaenge.Add(anhang);
        }
        chat.Nachrichten.Add(n);
        if (chat.Titel == "Neuer Chat") chat.Titel = TitelAus(n);
        return n;
    }

    /// <summary>Chat-Titel aus einer Nachricht (Text, sonst Name des ersten Anhangs).</summary>
    public static string TitelAus(Nachricht n)
    {
        string t = (n.Text.Length > 0 ? n.Text : n.Anhaenge.FirstOrDefault()?.Name ?? "Chat").ReplaceLineEndings(" ").Trim();
        return t.Length > 48 ? t[..48].TrimEnd() + " …" : t;
    }

    private static bool IstText(byte[] d)
    {
        int pruef = Math.Min(d.Length, 4096);
        for (int i = 0; i < pruef; i++) if (d[i] == 0) return false;
        return d.Length < 2_000_000;
    }

    // ------------------------------------------------------------------ Antwort

    public async Task AntwortenAsync(ChatVerlauf chat, ModellInfo modell, bool bilder, bool web, CancellationToken ct)
    {
        chat.Modell = modell.Id;
        JsonArray werkzeuge = Werkzeuge(bilder, web);
        for (int runde = 0; runde < MaxRunden; runde++)
        {
            var anfrage = new JsonObject
            {
                ["model"] = modell.Id,
                ["messages"] = ApiNachrichten(chat, modell),
            };
            if (werkzeuge.Count > 0) anfrage["tools"] = werkzeuge.DeepClone();

            var antwort = new Nachricht { Rolle = "assistant" };
            melden(new JsonObject { ["typ"] = "antwortStart" });
            DateTime denkStart = DateTime.Now;
            bool denkt = false;
            AntwortErgebnis erg;
            try
            {
                erg = await llm.StreamAsync(anfrage,
                    t =>
                    {
                        if (denkt) { denkt = false; antwort.DenkSekunden = (DateTime.Now - denkStart).TotalSeconds; }
                        melden(new JsonObject { ["typ"] = "strom", ["art"] = "text", ["t"] = t });
                    },
                    d =>
                    {
                        if (!denkt && antwort.DenkSekunden == null) { denkt = true; denkStart = DateTime.Now; }
                        melden(new JsonObject { ["typ"] = "strom", ["art"] = "denken", ["t"] = d });
                    }, ct);
            }
            catch (OperationCanceledException) { throw; }
            catch (LlmFehler ex) when (ex.Message.Contains("image", StringComparison.OrdinalIgnoreCase) && ex.Status is 400 or 500)
            {
                throw new Exception("Das Modell kann keine Bilder verarbeiten: " + ex.Message);
            }
            antwort.Text = erg.Text.ToString();
            antwort.Denken = erg.Denken.Length > 0 ? erg.Denken.ToString() : null;
            if (antwort.Denken != null && antwort.DenkSekunden == null) antwort.DenkSekunden = (DateTime.Now - denkStart).TotalSeconds;
            antwort.Aufrufe = erg.Aufrufe;
            antwort.Statistik = erg.Statistik;
            erg.Statistik.Modell = modell.Name;
            chat.Nachrichten.Add(antwort);
            melden(new JsonObject { ["typ"] = "antwortEnde", ["nachricht"] = AlsJson(antwort, chat.Nachrichten.Count - 1) });
            Verlauf.Speichern(chat);
            if (antwort.Aufrufe.Count == 0) return;

            foreach (WerkzeugAufruf a in antwort.Aufrufe)
            {
                melden(new JsonObject { ["typ"] = "werkzeugStart", ["id"] = a.Id, ["name"] = a.Name, ["argumente"] = a.Argumente });
                Nachricht ergebnis = await WerkzeugAsync(chat, a, ct);
                chat.Nachrichten.Add(ergebnis);
                melden(new JsonObject { ["typ"] = "werkzeugEnde", ["nachricht"] = AlsJson(ergebnis, chat.Nachrichten.Count - 1) });
                Verlauf.Speichern(chat);
            }
        }
        melden(Hinweis($"Nach {MaxRunden} Werkzeug-Runden angehalten."));
    }

    private JsonArray Werkzeuge(bool bilder, bool web)
    {
        var liste = new JsonArray();
        if (web) foreach (JsonNode? w in WebWerkzeuge.Definitionen()) liste.Add(w!.DeepClone());
        if (bilder && mcp.Verbunden)
            foreach (McpWerkzeug w in mcp.Werkzeuge)
                liste.Add(new JsonObject
                {
                    ["type"] = "function",
                    ["function"] = new JsonObject { ["name"] = w.Name, ["description"] = w.Beschreibung, ["parameters"] = w.Schema.DeepClone() },
                });
        return liste;
    }

    private async Task<Nachricht> WerkzeugAsync(ChatVerlauf chat, WerkzeugAufruf a, CancellationToken ct)
    {
        var n = new Nachricht { Rolle = "tool", AufrufId = a.Id, WerkzeugName = a.Name };
        JsonObject args;
        try { args = JsonNode.Parse(string.IsNullOrWhiteSpace(a.Argumente) ? "{}" : a.Argumente) as JsonObject ?? new JsonObject(); }
        catch { n.Text = "Fehler: Die Argumente sind kein gültiges JSON: " + a.Argumente; n.Fehler = true; return n; }
        try
        {
            if (WebWerkzeuge.Kennt(a.Name))
                n.Text = await WebWerkzeuge.AusfuehrenAsync(a.Name, args, ct);
            else if (mcp.Werkzeuge.Any(w => w.Name == a.Name))
            {
                McpErgebnis e = await mcp.AufrufenAsync(a.Name, args, f => melden(FortschrittJson("werkzeugFortschritt", a.Id, f)), ct);
                n.Fehler = e.Fehler;
                n.Text = e.Text;
                n.Bilder = BilderSpeichern(Path.Combine("chats", chat.Id, "bilder"), e);
            }
            else { n.Text = $"Unbekanntes Werkzeug „{a.Name}“."; n.Fehler = true; }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { n.Text = "Fehler: " + ex.Message; n.Fehler = true; }
        return n;
    }

    /// <summary>Vorschaubilder aus einem MCP-Ergebnis speichern (Original-Adressen für "Speichern unter" merken).</summary>
    public static List<Bild> BilderSpeichern(string relOrdner, McpErgebnis e)
    {
        var liste = new List<Bild>();
        if (e.Bilder.Count == 0) return liste;
        Directory.CreateDirectory(Path.Combine(Einstellungen.Ordner, relOrdner));
        // Downloads in derselben Reihenfolge wie die Bilder, ohne Zusatzformate (webp/ico/emoji) bevorzugt
        var originale = e.Downloads.Where(u => u.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || u.EndsWith(".gif", StringComparison.OrdinalIgnoreCase)
                                               || u.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)).ToList();
        for (int i = 0; i < e.Bilder.Count; i++)
        {
            string endung = e.Bilder[i].Mime switch { "image/gif" => ".gif", "image/jpeg" => ".jpg", "image/webp" => ".webp", _ => ".png" };
            string rel = Path.Combine(relOrdner, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "_" + i + endung);
            File.WriteAllBytes(Path.Combine(Einstellungen.Ordner, rel), e.Bilder[i].Daten);
            liste.Add(new Bild { Datei = rel, Original = i < originale.Count ? originale[i] : null });
        }
        return liste;
    }

    // ------------------------------------------------------------------ Verlauf → API

    private JsonArray ApiNachrichten(ChatVerlauf chat, ModellInfo modell)
    {
        var liste = new JsonArray
        {
            new JsonObject
            {
                ["role"] = "system",
                ["content"] = einst.Systemprompt + $"\n\nHeute ist {DateTime.Now:dddd, dd.MM.yyyy, HH:mm} Uhr."
                              + (mcp.Verbunden ? "" : "\nDer Bild-MCP ist gerade nicht erreichbar – keine Bilder möglich."),
            },
        };
        // Werkzeugaufrufe ohne Antwort (z. B. nach Abbruch) würden die API verwirren: nur vollständige Paare senden
        var beantwortet = chat.Nachrichten.Where(n => n.Rolle == "tool").Select(n => n.AufrufId).ToHashSet();
        foreach (Nachricht n in chat.Nachrichten)
        {
            if (n.Rolle == "user") liste.Add(NutzerApi(n, modell));
            else if (n.Rolle == "assistant")
            {
                var aufrufe = n.Aufrufe.Where(a => beantwortet.Contains(a.Id)).ToList();
                if (aufrufe.Count == 0 && n.Text.Length == 0) continue;
                var m = new JsonObject { ["role"] = "assistant", ["content"] = n.Text };
                if (aufrufe.Count > 0)
                    m["tool_calls"] = new JsonArray(aufrufe.Select(a => (JsonNode)new JsonObject
                    {
                        ["id"] = a.Id, ["type"] = "function",
                        ["function"] = new JsonObject { ["name"] = a.Name, ["arguments"] = a.Argumente },
                    }).ToArray());
                liste.Add(m);
            }
            else if (n.Rolle == "tool")
            {
                string text = n.Text.Length > 20000 ? n.Text[..20000] + "\n… (gekürzt)" : n.Text;
                if (n.Bilder.Count > 0) text += $"\n[{n.Bilder.Count} Bild(er) wurden dem Nutzer im Chat angezeigt.]";
                liste.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = n.AufrufId, ["content"] = text });
            }
        }
        return liste;
    }

    /// <summary>PNG, JPEG, GIF oder BMP (das, was llama.cpp/stb_image sicher liest) – erkannt an den ersten Bytes.</summary>
    private static bool BildFormatLesbar(byte[] d) =>
        d.Length > 8 && (
            (d[0] == 0x89 && d[1] == (byte)'P' && d[2] == (byte)'N' && d[3] == (byte)'G') ||
            (d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF) ||
            (d[0] == (byte)'G' && d[1] == (byte)'I' && d[2] == (byte)'F' && d[3] == (byte)'8') ||
            (d[0] == (byte)'B' && d[1] == (byte)'M'));

    private static JsonObject NutzerApi(Nachricht n, ModellInfo modell)
    {
        var text = new StringBuilder(n.Text);
        var bilder = new List<string>();
        foreach (Anhang a in n.Anhaenge)
        {
            string pfad = Path.Combine(Einstellungen.Ordner, a.Datei ?? "");
            if (a.Art == "bild")
            {
                text.Append($"\n\n[Bild angehängt: {a.Name}" + (a.Upload != null ? $" – für Bild-Werkzeuge: bild=\"{a.Upload}\"" : "") + "]");
                if (modell.Bilder && File.Exists(pfad))
                {
                    byte[] daten = File.ReadAllBytes(pfad);
                    // Ein einziges unlesbares Bild (z. B. WebP aus einem älteren Verlauf) lässt bei llama.cpp die ganze
                    // Anfrage scheitern ("Failed to load image") – solche Bilder nur als Hinweis mitschicken.
                    if (BildFormatLesbar(daten))
                        bilder.Add($"data:{a.Mime ?? "image/png"};base64,{Convert.ToBase64String(daten)}");
                    else
                        text.Append(" [Format nicht unterstützt – das Modell sieht dieses Bild nicht]");
                }
            }
            else if (a.Art == "text" && File.Exists(pfad))
            {
                string inhalt = File.ReadAllText(pfad);
                if (inhalt.Length > 60000) inhalt = inhalt[..60000] + "\n… (gekürzt)";
                text.Append($"\n\nDatei {a.Name}:\n```{Path.GetExtension(a.Name).TrimStart('.')}\n{inhalt}\n```");
            }
            else text.Append($"\n\n[Datei angehängt: {a.Name} – Inhalt kann nicht gelesen werden]");
        }
        if (bilder.Count == 0) return new JsonObject { ["role"] = "user", ["content"] = text.ToString() };
        var teile = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text.ToString() });
        foreach (string b in bilder) teile.Add(new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = b } });
        return new JsonObject { ["role"] = "user", ["content"] = teile };
    }

    // ------------------------------------------------------------------ Für die Oberfläche

    /// <summary>Nachricht für die Oberfläche; index = Position im Verlauf (zum Löschen einzelner Nachrichten).</summary>
    public static JsonObject AlsJson(Nachricht n, int index)
    {
        var o = new JsonObject
        {
            ["index"] = index,
            ["rolle"] = n.Rolle, ["text"] = n.Text, ["denken"] = n.Denken, ["denkSekunden"] = n.DenkSekunden,
            ["fehler"] = n.Fehler, ["aufrufId"] = n.AufrufId, ["werkzeug"] = n.WerkzeugName,
            ["anhaenge"] = new JsonArray(n.Anhaenge.Select(a => (JsonNode)new JsonObject
            {
                ["name"] = a.Name, ["art"] = a.Art, ["url"] = a.Datei != null ? Url(a.Datei) : null,
            }).ToArray()),
            ["aufrufe"] = new JsonArray(n.Aufrufe.Select(a => (JsonNode)new JsonObject
            {
                ["id"] = a.Id, ["name"] = a.Name, ["argumente"] = a.Argumente,
            }).ToArray()),
            ["bilder"] = new JsonArray(n.Bilder.Select(b => (JsonNode)new JsonObject
            {
                ["url"] = Url(b.Datei), ["original"] = b.Original,
            }).ToArray()),
        };
        if (n.Statistik is Statistik s)
            o["statistik"] = new JsonObject
            {
                ["tokS"] = s.TokS, ["promptTokS"] = s.PromptTokS, ["tokenAus"] = s.TokenAus, ["tokenEin"] = s.TokenEin,
                ["sekunden"] = s.Sekunden, ["modell"] = s.Modell,
            };
        return o;
    }

    public static JsonObject Hinweis(string text) => new() { ["typ"] = "hinweis", ["text"] = text };

    /// <summary>Fortschritt eines Bildauftrags für die Oberfläche (Balken wie im Manager).</summary>
    public static JsonObject FortschrittJson(string typ, string? id, McpFortschritt f) => new()
    {
        ["typ"] = typ, ["id"] = id, ["text"] = f.Text, ["comfy"] = f.Comfy, ["schritt"] = f.Schritt, ["max"] = f.Max,
        ["teil"] = f.Teil, ["wartend"] = f.Wartend, ["sekunden"] = f.Sekunden,
    };
}
