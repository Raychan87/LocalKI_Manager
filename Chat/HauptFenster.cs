using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace LokalKI.Chat;

/// <summary>
/// Fenster mit WebView2: die Oberfläche (ui\, HTML/JS) läuft unter https://app.local/, Chat-Bilder unter https://daten.local/.
/// Alle Netzwerkzugriffe (llama-swap, Bild-MCP, Web) und Dateien macht C#; die Oberfläche schickt Nachrichten {typ:…}.
/// </summary>
internal sealed class HauptFenster : Form
{
    private readonly WebView2 web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(0x1C, 0x1A, 0x22) };
    private readonly Einstellungen einst = Einstellungen.Laden();
    private readonly LlmClient llm = new();
    private readonly McpClient mcp = new();
    private readonly System.Windows.Forms.Timer takt = new() { Interval = 3000 };
    private List<ModellInfo> modelle = new();
    private ChatVerlauf? chat;
    private CancellationTokenSource? laeuft;
    private CancellationTokenSource? bildLaeuft;
    private bool bereit;

    private static string BilderOrdner => Path.Combine(Einstellungen.Ordner, "bilder");
    private static string GalerieDatei => Path.Combine(BilderOrdner, "galerie.json");

    public HauptFenster()
    {
        Text = "Local KI Chat";
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? Application.ExecutablePath); } catch { }
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(Math.Max(800, einst.FensterBreite), Math.Max(600, einst.FensterHoehe));
        MinimumSize = new Size(760, 520);
        BackColor = Color.FromArgb(0x1C, 0x1A, 0x22);
        Controls.Add(web);
        Load += async (_, _) => await StartenAsync();
        FormClosing += (_, _) =>
        {
            laeuft?.Cancel();
            bildLaeuft?.Cancel();
            if (WindowState == FormWindowState.Normal) { einst.FensterBreite = Width; einst.FensterHoehe = Height; }
            try { einst.Speichern(); } catch { }
        };
        takt.Tick += async (_, _) => await StatusAsync();
    }

    // ------------------------------------------------------------------ Start

    private async Task StartenAsync()
    {
        string lokal = Einstellungen.LokalOrdner;
        string ui = Path.Combine(lokal, "ui");
        try
        {
            OberflaecheEntpacken(ui);
            Directory.CreateDirectory(Einstellungen.Ordner);
            CoreWebView2Environment umgebung = await CoreWebView2Environment.CreateAsync(null, Path.Combine(lokal, "WebView2"));
            await web.EnsureCoreWebView2Async(umgebung);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            MessageBox.Show("Für den Chat wird die Microsoft Edge WebView2-Laufzeit benötigt (bei Windows 11 normalerweise vorhanden).\n\n" +
                            "Download: https://developer.microsoft.com/microsoft-edge/webview2/", Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
            return;
        }
        CoreWebView2 w = web.CoreWebView2;
        w.SetVirtualHostNameToFolderMapping("app.local", ui, CoreWebView2HostResourceAccessKind.Deny);
        w.SetVirtualHostNameToFolderMapping("daten.local", Einstellungen.Ordner, CoreWebView2HostResourceAccessKind.Allow);
        w.Settings.AreDevToolsEnabled = Debugger.IsAttached;
        w.Settings.IsStatusBarEnabled = false;
        w.Settings.AreDefaultContextMenusEnabled = true;   // Text kopieren/einfügen; Bilder haben ein eigenes Menü
        w.Settings.IsZoomControlEnabled = true;
        w.WebMessageReceived += async (_, e) => await NachrichtAsync(e.WebMessageAsJson);
        // Links nie im Fenster öffnen, sondern im Standard-Browser
        w.NewWindowRequested += (_, e) => { e.Handled = true; Oeffnen(e.Uri); };
        w.NavigationStarting += (_, e) =>
        {
            if (!e.Uri.StartsWith("https://app.local/", StringComparison.OrdinalIgnoreCase)) { e.Cancel = true; Oeffnen(e.Uri); }
        };
        w.Navigate("https://app.local/index.html");
    }

    /// <summary>Eingebettete Oberfläche (ui\…) bei jedem Start frisch entpacken – so passt sie immer zur exe.</summary>
    private static void OberflaecheEntpacken(string ziel)
    {
        Assembly a = Assembly.GetExecutingAssembly();
        if (Directory.Exists(ziel)) Directory.Delete(ziel, true);
        foreach (string name in a.GetManifestResourceNames().Where(n => n.StartsWith("ui/", StringComparison.Ordinal)))
        {
            string datei = Path.Combine(ziel, name[3..].Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(datei)!);
            using Stream s = a.GetManifestResourceStream(name)!;
            using FileStream f = File.Create(datei);
            s.CopyTo(f);
        }
    }

    private bool llmOk;
    private bool verbindetGerade;
    private DateTime naechsterMcpVersuch = DateTime.MinValue;

    private async Task VerbindenAsync()
    {
        if (verbindetGerade) return;
        verbindetGerade = true;
        try { await VerbindenInnenAsync(); }
        finally { verbindetGerade = false; }
        await StatusAsync();
    }

    private async Task VerbindenInnenAsync()
    {
        llm.Einstellen(einst.SwapBasis, einst.Key);
        mcp.Einstellen(einst.McpBasis, einst.Key);
        string? llmFehler = null;
        try { modelle = await llm.ModelleAsync(); }
        catch (Exception ex) { modelle = new(); llmFehler = Meldung(ex); }
        llmOk = llmFehler == null;
        naechsterMcpVersuch = DateTime.Now.AddSeconds(10);
        bool mcpOk = llmOk && await mcp.VerbindenAsync();
        Senden(new JsonObject
        {
            ["typ"] = "verbindung",
            ["llm"] = llmFehler == null, ["llmFehler"] = llmFehler, ["mcp"] = mcpOk,
            ["server"] = einst.Server, ["keyGesetzt"] = einst.Key.Length > 0,
            ["modelle"] = new JsonArray(modelle.Select(m => (JsonNode)new JsonObject
            {
                ["id"] = m.Id, ["name"] = m.Name, ["bilder"] = m.Bilder,
            }).ToArray()),
            ["letztesModell"] = einst.LetztesModell,
            ["werkzeuge"] = new JsonArray(mcp.Werkzeuge.Select(t => (JsonNode)new JsonObject
            {
                ["name"] = t.Name, ["beschreibung"] = t.Beschreibung, ["schema"] = t.Schema.DeepClone(),
            }).ToArray()),
        });
    }

    private static string Meldung(Exception ex) => ex switch
    {
        HttpRequestException h when h.InnerException is System.Net.Sockets.SocketException => "nicht erreichbar (läuft der Local KI Manager? Firewall?)",
        TaskCanceledException => "keine Antwort (Zeitüberschreitung)",
        _ => ex.Message,
    };

    private DateTime naechsterLlmVersuch = DateTime.MinValue;

    /// <summary>
    /// Alle 3 s: geladene Modelle abfragen – und dabei selbst wieder verbinden: war llama-swap nicht erreichbar
    /// (z. B. Chat vor dem Manager gestartet) und antwortet jetzt, alles neu laden; fehlt nur der Bild-MCP
    /// (startet etwas nach llama-swap), alle 10 s erneut versuchen.
    /// </summary>
    private async Task StatusAsync()
    {
        if (!bereit || verbindetGerade) return;
        try
        {
            List<LaufendesModell> l = await llm.LaufendAsync();
            Senden(new JsonObject
            {
                ["typ"] = "status", ["ok"] = true,
                ["laufend"] = new JsonArray(l.Select(m => (JsonNode)new JsonObject { ["id"] = m.Id, ["zustand"] = m.Zustand, ["name"] = m.Name }).ToArray()),
            });
            if (!llmOk && DateTime.Now >= naechsterLlmVersuch)
            {
                naechsterLlmVersuch = DateTime.Now.AddSeconds(10);   // bei Dauerfehler (z. B. falscher Key) nicht im Kreis
                await VerbindenAsync();
            }
            else if (llmOk && !mcp.Verbunden && laeuft == null && DateTime.Now >= naechsterMcpVersuch)
            {
                naechsterMcpVersuch = DateTime.Now.AddSeconds(10);
                if (await mcp.GesundAsync()) await VerbindenAsync();
            }
        }
        catch
        {
            if (llmOk) { llmOk = false; naechsterLlmVersuch = DateTime.MinValue; }   // Verbindung verloren → neu verbinden, sobald wieder da
            Senden(new JsonObject { ["typ"] = "status", ["ok"] = false, ["server"] = einst.Server });
        }
    }

    // ------------------------------------------------------------------ Nachrichten der Oberfläche

    private void Senden(JsonObject o)
    {
        if (IsDisposed || web.CoreWebView2 == null) return;
        if (InvokeRequired) { BeginInvoke(() => Senden(o)); return; }
        try { web.CoreWebView2.PostWebMessageAsJson(o.ToJsonString()); } catch { }
    }

    private async Task NachrichtAsync(string json)
    {
        JsonNode? m;
        try { m = JsonNode.Parse(json); } catch { return; }
        string typ = m?["typ"]?.GetValue<string>() ?? "";
        try
        {
            switch (typ)
            {
                case "bereit":
                    bereit = true;
                    Senden(new JsonObject
                    {
                        ["typ"] = "init",
                        ["einstellungen"] = new JsonObject
                        {
                            ["server"] = einst.Server, ["swapPort"] = einst.SwapPort, ["mcpPort"] = einst.McpPort,
                            ["keyGesetzt"] = einst.Key.Length > 0, ["systemprompt"] = einst.Systemprompt,
                            ["standardSystemprompt"] = Einstellungen.StandardSystemprompt,
                            ["werkzeugeBilder"] = einst.WerkzeugeBilder, ["werkzeugeWeb"] = einst.WerkzeugeWeb,
                        },
                    });
                    ChatsSenden();
                    NeuerChat();
                    GalerieSenden();
                    takt.Start();
                    await VerbindenAsync();
                    break;
                case "einstellungenSpeichern":
                    einst.Server = (m!["server"]?.GetValue<string>() ?? "127.0.0.1").Trim();
                    einst.SwapPort = m["swapPort"]?.GetValue<int>() ?? 9292;
                    einst.McpPort = m["mcpPort"]?.GetValue<int>() ?? 9294;
                    if (m["key"]?.GetValue<string>() is string k && k.Length > 0) einst.Key = k;
                    if (m["keyLoeschen"]?.GetValue<bool>() == true) einst.KeyVerschluesselt = null;
                    einst.Systemprompt = m["systemprompt"]?.GetValue<string>() is string sp && sp.Trim().Length > 0 ? sp : Einstellungen.StandardSystemprompt;
                    einst.Speichern();
                    await VerbindenAsync();
                    break;
                case "verbinden":
                    await VerbindenAsync();
                    break;
                case "werkzeugSchalter":
                    einst.WerkzeugeBilder = m!["bilder"]?.GetValue<bool>() ?? true;
                    einst.WerkzeugeWeb = m["web"]?.GetValue<bool>() ?? true;
                    einst.Speichern();
                    break;
                case "chatNeu": NeuerChat(); break;
                case "chatOeffnen":
                    if (laeuft != null) break;
                    chat = Verlauf.Laden(m!["id"]!.GetValue<string>()) ?? chat;
                    ChatSenden();
                    break;
                case "chatLoeschen":
                {
                    string id = m!["id"]!.GetValue<string>();
                    if (laeuft != null && chat?.Id == id) break;
                    Verlauf.Loeschen(id);
                    if (chat?.Id == id) NeuerChat();
                    ChatsSenden();
                    break;
                }
                case "chatUmbenennen":
                {
                    string id = m!["id"]!.GetValue<string>();
                    ChatVerlauf? c = chat?.Id == id ? chat : Verlauf.Laden(id);
                    if (c != null && m["titel"]?.GetValue<string>() is string t && t.Trim().Length > 0)
                    {
                        c.Titel = t.Trim();
                        if (c.Nachrichten.Count > 0) Verlauf.Speichern(c);
                    }
                    ChatsSenden();
                    break;
                }
                case "senden": await SendenAsync(m!, Modus.Senden); break;
                case "neuGenerieren": await SendenAsync(m!, Modus.NeuGenerieren); break;
                case "bearbeiten": await SendenAsync(m!, Modus.Bearbeiten); break;
                case "stopp": laeuft?.Cancel(); break;
                case "nachrichtLoeschen": NachrichtLoeschen(m!["index"]!.GetValue<int>()); break;
                case "bildSpeichern": await BildSpeichernAsync(m!["url"]!.GetValue<string>(), m["original"]?.GetValue<string>()); break;
                case "bildKopieren": BildKopieren(m!["url"]!.GetValue<string>()); break;
                case "bildAlsAnhang": BildAlsAnhang(m!["url"]!.GetValue<string>(), m["ziel"]?.GetValue<string>() ?? "chat"); break;
                case "textKopieren": Clipboard.SetText(m!["text"]?.GetValue<string>() ?? " "); break;
                case "link": Oeffnen(m!["url"]!.GetValue<string>()); break;
                case "bildWerkzeug": await BildWerkzeugAsync(m!); break;
                case "bildStopp": bildLaeuft?.Cancel(); break;
                case "galerieLoeschen": GalerieLoeschen(m!["url"]!.GetValue<string>()); break;
            }
        }
        catch (Exception ex)
        {
            Senden(new JsonObject { ["typ"] = "fehler", ["text"] = ex.Message });
        }
    }

    // ------------------------------------------------------------------ Chats

    private void NeuerChat()
    {
        if (laeuft != null) return;
        chat = new ChatVerlauf();
        ChatSenden();
    }

    private void ChatSenden()
    {
        if (chat == null) return;
        Senden(new JsonObject
        {
            ["typ"] = "chat", ["id"] = chat.Id, ["titel"] = chat.Titel, ["modell"] = chat.Modell,
            ["nachrichten"] = new JsonArray(chat.Nachrichten.Select((n, i) => (JsonNode)ChatAblauf.AlsJson(n, i)).ToArray()),
        });
    }

    private void ChatsSenden() => Senden(new JsonObject
    {
        ["typ"] = "chats",
        ["liste"] = new JsonArray(Verlauf.Liste().Select(c => (JsonNode)new JsonObject
        {
            ["id"] = c.Id, ["titel"] = c.Titel, ["geaendert"] = c.Geaendert.ToString("o"),
        }).ToArray()),
    });

    private enum Modus { Senden, NeuGenerieren, Bearbeiten }

    /// <summary>
    /// Senden: neue Nachricht. NeuGenerieren: letzte Antwort verwerfen, gleiche Nachricht erneut.
    /// Bearbeiten: Text der letzten eigenen Nachricht ersetzen (Anhänge bleiben), alles danach verwerfen, erneut senden.
    /// </summary>
    private async Task SendenAsync(JsonNode m, Modus modus)
    {
        if (laeuft != null || chat == null) return;
        string modellId = m["modell"]?.GetValue<string>() ?? "";
        ModellInfo? modell = modelle.FirstOrDefault(x => x.Id == modellId);
        if (modell == null) { Senden(ChatAblauf.Hinweis("Bitte ein Modell wählen.")); return; }
        einst.LetztesModell = modell.Id;
        bool bilder = m["bilder"]?.GetValue<bool>() ?? einst.WerkzeugeBilder;
        bool webAn = m["web"]?.GetValue<bool>() ?? einst.WerkzeugeWeb;

        laeuft = new CancellationTokenSource();
        var ablauf = new ChatAblauf(llm, mcp, einst, Senden);
        try
        {
            if (modus != Modus.Senden)
            {
                // letzte Antwort (samt Werkzeug-Runden und Bildern) verwerfen, bis zur letzten Nachricht des Nutzers
                int letzte = chat.Nachrichten.FindLastIndex(n => n.Rolle == "user");
                if (letzte < 0) return;
                chat.Nachrichten.RemoveRange(letzte + 1, chat.Nachrichten.Count - letzte - 1);
                if (modus == Modus.Bearbeiten)
                {
                    Nachricht n = chat.Nachrichten[letzte];
                    n.Text = m["text"]?.GetValue<string>() ?? "";
                    if (chat.Nachrichten.Count(x => x.Rolle == "user") == 1) chat.Titel = ChatAblauf.TitelAus(n);
                }
                Verlauf.Speichern(chat);
                ChatSenden();
                ChatsSenden();
            }
            else
            {
                var anhaenge = new List<NeuerAnhang>();
                foreach (JsonNode? a in m["anhaenge"]?.AsArray() ?? new JsonArray())
                    anhaenge.Add(new NeuerAnhang(a!["name"]!.GetValue<string>(), a["mime"]?.GetValue<string>() ?? "application/octet-stream",
                                                 Convert.FromBase64String(a["daten"]!.GetValue<string>())));
                Nachricht n = await ablauf.NutzerNachrichtAsync(chat, m["text"]?.GetValue<string>() ?? "", anhaenge, laeuft.Token);
                Senden(new JsonObject { ["typ"] = "nutzer", ["nachricht"] = ChatAblauf.AlsJson(n, chat.Nachrichten.Count - 1), ["titel"] = chat.Titel, ["id"] = chat.Id });
                Verlauf.Speichern(chat);
                ChatsSenden();
            }
            await ablauf.AntwortenAsync(chat, modell, bilder, webAn, laeuft.Token);
        }
        catch (OperationCanceledException) { Senden(ChatAblauf.Hinweis("Abgebrochen.")); }
        catch (Exception ex)
        {
            chat.Nachrichten.Add(new Nachricht { Rolle = "assistant", Text = "**Fehler:** " + Meldung(ex), Fehler = true });
            Senden(new JsonObject { ["typ"] = "antwortEnde", ["nachricht"] = ChatAblauf.AlsJson(chat.Nachrichten[^1], chat.Nachrichten.Count - 1) });
        }
        finally
        {
            laeuft.Dispose();
            laeuft = null;
            if (chat.Nachrichten.Count > 0) Verlauf.Speichern(chat);
            Senden(new JsonObject { ["typ"] = "fertig" });
            ChatsSenden();
        }
    }

    /// <summary>
    /// Eine Nachricht aus dem Verlauf löschen. KI-Antwort: samt ihrer Werkzeug-Ergebnisse (sonst wäre der Verlauf für
    /// das Modell unvollständig). Bild-/Anhangdateien der gelöschten Nachrichten werden mit entfernt.
    /// </summary>
    private void NachrichtLoeschen(int index)
    {
        if (laeuft != null || chat == null || index < 0 || index >= chat.Nachrichten.Count) return;
        Nachricht n = chat.Nachrichten[index];
        var weg = new List<Nachricht> { n };
        if (n.Rolle == "assistant" && n.Aufrufe.Count > 0)
        {
            var ids = n.Aufrufe.Select(a => a.Id).ToHashSet();
            weg.AddRange(chat.Nachrichten.Where(x => x.Rolle == "tool" && x.AufrufId != null && ids.Contains(x.AufrufId)));
        }
        foreach (Nachricht x in weg)
        {
            chat.Nachrichten.Remove(x);
            foreach (string? datei in x.Bilder.Select(b => b.Datei).Concat(x.Anhaenge.Select(a => a.Datei)))
            {
                if (datei == null) continue;
                try { File.Delete(Path.Combine(Einstellungen.Ordner, datei)); } catch { }
            }
        }
        Verlauf.Speichern(chat);
        ChatSenden();
        ChatsSenden();
    }

    // ------------------------------------------------------------------ Bilder: speichern, kopieren, anhängen

    /// <summary>https://daten.local/… → Datei im Datenordner (ohne Ausbruch aus dem Ordner).</summary>
    private static string? Pfad(string url)
    {
        const string vorne = "https://daten.local/";
        if (!url.StartsWith(vorne, StringComparison.OrdinalIgnoreCase)) return null;
        string rel = Uri.UnescapeDataString(url[vorne.Length..].Split('?')[0]).Replace('/', Path.DirectorySeparatorChar);
        string voll = Path.GetFullPath(Path.Combine(Einstellungen.Ordner, rel));
        return voll.StartsWith(Path.GetFullPath(Einstellungen.Ordner), StringComparison.OrdinalIgnoreCase) && File.Exists(voll) ? voll : null;
    }

    private async Task BildSpeichernAsync(string url, string? original)
    {
        string? pfad = Pfad(url);
        if (pfad == null) return;
        string endung = Path.GetExtension(original ?? pfad);
        using var d = new SaveFileDialog
        {
            Title = "Bild speichern unter",
            FileName = Path.GetFileName(original != null ? Uri.UnescapeDataString(original.Split('?')[0].Split('/')[^1]) : pfad),
            Filter = $"Bild (*{endung})|*{endung}|Alle Dateien (*.*)|*.*",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        if (original != null)
        {
            try
            {
                // volle Größe vom Bild-MCP (die Vorschau im Chat ist ggf. verkleinert)
                await File.WriteAllBytesAsync(d.FileName, await mcp.LadenAsync(original, CancellationToken.None));
                return;
            }
            catch (Exception ex) { Senden(ChatAblauf.Hinweis("Original nicht geladen (" + ex.Message + ") – gespeichert wird die Vorschau.")); }
        }
        File.Copy(pfad, d.FileName, true);
    }

    private void BildKopieren(string url)
    {
        if (Pfad(url) is not string p) return;
        using Image bild = Image.FromFile(p);
        Clipboard.SetImage(new Bitmap(bild));
        Senden(ChatAblauf.Hinweis("Bild kopiert."));
    }

    private void BildAlsAnhang(string url, string ziel)
    {
        if (Pfad(url) is not string p) return;
        string endung = Path.GetExtension(p).ToLowerInvariant();
        Senden(new JsonObject
        {
            ["typ"] = "anhang", ["ziel"] = ziel, ["name"] = Path.GetFileName(p),
            ["mime"] = endung switch { ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".webp" => "image/webp", _ => "image/png" },
            ["daten"] = Convert.ToBase64String(File.ReadAllBytes(p)),
        });
    }

    private static void Oeffnen(string url)
    {
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    // ------------------------------------------------------------------ Reiter "Bilder": Bild-MCP direkt

    private async Task BildWerkzeugAsync(JsonNode m)
    {
        if (bildLaeuft != null) return;
        string werkzeug = m["werkzeug"]!.GetValue<string>();
        JsonObject args = m["argumente"] as JsonObject ?? new JsonObject();
        bildLaeuft = new CancellationTokenSource();
        try
        {
            // Eingabebilder (Felder bild/bild2) erst zum PC hochladen
            foreach (var (feld, wert) in (m["bilder"] as JsonObject ?? new JsonObject()).ToList())
                if (wert?["daten"]?.GetValue<string>() is string daten)
                    args[feld] = await mcp.HochladenAsync(Convert.FromBase64String(daten), wert["name"]?.GetValue<string>() ?? "bild.png", bildLaeuft.Token);
            McpErgebnis e = await mcp.AufrufenAsync(werkzeug, (JsonObject)args.DeepClone(),
                f => Senden(ChatAblauf.FortschrittJson("bildFortschritt", null, f)), bildLaeuft.Token);
            List<Bild> bilder = ChatAblauf.BilderSpeichern("bilder", e);
            var galerie = GalerieLesen();
            foreach (Bild b in bilder)
                galerie.Insert(0, new JsonObject
                {
                    ["url"] = ChatAblauf.Url(b.Datei), ["original"] = b.Original, ["werkzeug"] = werkzeug,
                    ["prompt"] = args["prompt"]?.ToString(), ["zeit"] = DateTime.Now.ToString("o"), ["info"] = e.Text,
                });
            File.WriteAllText(GalerieDatei, galerie.ToJsonString());
            Senden(new JsonObject
            {
                ["typ"] = "bildErgebnis", ["text"] = e.Text, ["fehler"] = e.Fehler,
                ["bilder"] = new JsonArray(bilder.Select(b => (JsonNode)new JsonObject { ["url"] = ChatAblauf.Url(b.Datei), ["original"] = b.Original }).ToArray()),
            });
            GalerieSenden();
        }
        catch (OperationCanceledException) { Senden(new JsonObject { ["typ"] = "bildErgebnis", ["text"] = "Abgebrochen.", ["fehler"] = true }); }
        catch (Exception ex) { Senden(new JsonObject { ["typ"] = "bildErgebnis", ["text"] = "Fehler: " + Meldung(ex), ["fehler"] = true }); }
        finally
        {
            bildLaeuft.Dispose();
            bildLaeuft = null;
        }
    }

    private static JsonArray GalerieLesen()
    {
        try { return JsonNode.Parse(File.ReadAllText(GalerieDatei)) as JsonArray ?? new JsonArray(); }
        catch { return new JsonArray(); }
    }

    private void GalerieSenden() => Senden(new JsonObject { ["typ"] = "galerie", ["liste"] = GalerieLesen() });

    private void GalerieLoeschen(string url)
    {
        JsonArray g = GalerieLesen();
        foreach (JsonNode? e in g.ToList())
            if (e?["url"]?.GetValue<string>() == url) g.Remove(e);
        Directory.CreateDirectory(BilderOrdner);
        File.WriteAllText(GalerieDatei, g.ToJsonString());
        if (Pfad(url) is string p) try { File.Delete(p); } catch { }
        GalerieSenden();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { takt.Dispose(); llm.Dispose(); mcp.Dispose(); }
        base.Dispose(disposing);
    }

    // ------------------------------------------------------------------ Dunkle Titelleiste

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Titelleiste dunkel (Windows 10/11) und in den Farben des Chats (Windows 11).</summary>
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            int an = 1;
            DwmSetWindowAttribute(Handle, 20, ref an, sizeof(int));        // DWMWA_USE_IMMERSIVE_DARK_MODE
            int hintergrund = 0x00221A1C;                                   // #1C1A22 als COLORREF (0x00BBGGRR)
            int text = 0x00EDE6E8;                                          // #E8E6ED
            int rand = 0x0045353A;                                          // #3A3545 (Linienfarbe)
            DwmSetWindowAttribute(Handle, 35, ref hintergrund, sizeof(int)); // DWMWA_CAPTION_COLOR (ab Windows 11)
            DwmSetWindowAttribute(Handle, 36, ref text, sizeof(int));        // DWMWA_TEXT_COLOR
            DwmSetWindowAttribute(Handle, 34, ref rand, sizeof(int));        // DWMWA_BORDER_COLOR
        }
        catch { }
    }
}
