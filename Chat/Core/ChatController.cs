using System.Diagnostics;
using System.Reflection;
using System.Text.Json.Nodes;

namespace Local_KI_Chat;

/// <summary>Was das Fenster des jeweiligen Systems für den Chat bereitstellt (Windows: WebView2/WinForms, Linux: Avalonia).</summary>
internal interface IChatHost
{
    /// <summary>Nachricht an die Oberfläche schicken. Darf aus jedem Thread kommen.</summary>
    void Post(JsonObject message);

    /// <summary>„Speichern unter“-Dialog; null = abgebrochen.</summary>
    Task<string?> AskSaveFileAsync(string title, string fileName, string extension);

    Task CopyTextAsync(string text);

    Task CopyImageAsync(string path);

    /// <summary>Die Oberfläche ist jetzt hell bzw. dunkel: Fenster (Titelleiste, Hintergrund) anpassen.</summary>
    void SetDarkMode(bool dark);
}

/// <summary>
/// Der Chat ohne Fenster: verarbeitet die Nachrichten der Oberfläche ({type:…}), spricht mit llama-swap, Bild-MCP und Web
/// und verwaltet Verläufe und Galerie. Aufrufe kommen aus dem UI-Thread (Nachrichten, <see cref="TickAsync"/>).
/// </summary>
internal sealed class ChatController : IDisposable
{
    /// <summary>Adresse der Chat-Bilder in Nachrichten an die Oberfläche (Linux ersetzt sie beim Senden, siehe dort).</summary>
    public const string DataUrlPrefix = "https://data.local/";

    private readonly IChatHost host;
    private readonly Settings settings;
    private readonly LlmClient llm = new();
    private readonly McpClient mcp = new();
    private List<ModelInfo> models = new();
    private Conversation? chat;
    private CancellationTokenSource? running;
    private CancellationTokenSource? imageRunning;
    private bool ready;

    private static string ImagesFolder => Path.Combine(Settings.DataFolder, "images");
    private static string GalleryFile => Path.Combine(ImagesFolder, "gallery.json");

    public ChatController(IChatHost host, Settings settings)
    {
        this.host = host;
        this.settings = settings;
    }

    private void Post(JsonObject o) => host.Post(o);

    /// <summary>Laufende Antwort und Bild-Auftrag abbrechen (beim Schließen des Fensters).</summary>
    public void CancelAll()
    {
        running?.Cancel();
        imageRunning?.Cancel();
    }

    public void Dispose()
    {
        llm.Dispose();
        mcp.Dispose();
    }

    /// <summary>Eingebettete Oberfläche (ui\…) bei jedem Start frisch entpacken – so passt sie immer zum Programm.</summary>
    public static void ExtractUi(string target)
    {
        Assembly a = typeof(ChatController).Assembly;
        if (Directory.Exists(target)) Directory.Delete(target, true);
        foreach (string name in a.GetManifestResourceNames().Where(n => n.StartsWith("ui/", StringComparison.Ordinal)))
        {
            // Unterordner stehen im Ressourcennamen je nach Build-System mit / oder \
            string file = Path.Combine(target, name[3..].Replace('\\', '/').Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using Stream s = a.GetManifestResourceStream(name)!;
            using FileStream f = File.Create(file);
            s.CopyTo(f);
        }
    }

    public static void OpenInBrowser(string url)
    {
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    // ------------------------------------------------------------------ Verbindung

    private bool llmOk;
    private bool connecting;
    private DateTime nextMcpAttempt = DateTime.MinValue;

    private async Task ConnectAsync()
    {
        if (connecting) return;
        connecting = true;
        try { await ConnectInnerAsync(); }
        finally { connecting = false; }
        await TickAsync();
    }

    private async Task ConnectInnerAsync()
    {
        llm.Configure(settings.SwapBase, settings.Key);
        mcp.Configure(settings.McpBase, settings.Key);
        string? llmError = null;
        try { models = await llm.GetModelsAsync(); }
        catch (Exception ex) { models = new(); llmError = ErrorText(ex); }
        llmOk = llmError == null;
        nextMcpAttempt = DateTime.Now.AddSeconds(10);
        bool mcpOk = llmOk && await mcp.ConnectAsync();
        Post(new JsonObject
        {
            ["type"] = "connection",
            ["llm"] = llmError == null, ["llmError"] = llmError, ["mcp"] = mcpOk,
            ["server"] = settings.Server, ["keySet"] = settings.Key.Length > 0,
            ["models"] = new JsonArray(models.Select(m => (JsonNode)new JsonObject
            {
                ["id"] = m.Id, ["name"] = m.Name, ["vision"] = m.Vision,
            }).ToArray()),
            ["lastModel"] = settings.LastModel,
            ["tools"] = new JsonArray(mcp.Tools.Select(t => (JsonNode)new JsonObject
            {
                ["name"] = t.Name, ["description"] = t.Description, ["schema"] = t.Schema.DeepClone(),
            }).ToArray()),
        });
    }

    public static string ErrorText(Exception ex) => ex switch
    {
        HttpRequestException h when h.InnerException is System.Net.Sockets.SocketException => "nicht erreichbar (läuft der Local KI Manager? Firewall?)",
        TaskCanceledException => "keine Antwort (Zeitüberschreitung)",
        _ => ex.Message,
    };

    private DateTime nextLlmAttempt = DateTime.MinValue;

    /// <summary>
    /// Alle 3 s vom Fenster aufgerufen: geladene Modelle abfragen – und dabei selbst wieder verbinden: war llama-swap
    /// nicht erreichbar (z. B. Chat vor dem Manager gestartet) und antwortet jetzt, alles neu laden; fehlt nur der
    /// Bild-MCP (startet etwas nach llama-swap), alle 10 s erneut versuchen.
    /// </summary>
    public async Task TickAsync()
    {
        if (!ready || connecting) return;
        try
        {
            List<RunningModel> l = await llm.GetRunningAsync();
            Post(new JsonObject
            {
                ["type"] = "status", ["ok"] = true,
                ["running"] = new JsonArray(l.Select(m => (JsonNode)new JsonObject { ["id"] = m.Id, ["state"] = m.State, ["name"] = m.Name }).ToArray()),
            });
            if (!llmOk && DateTime.Now >= nextLlmAttempt)
            {
                nextLlmAttempt = DateTime.Now.AddSeconds(10);   // bei Dauerfehler (z. B. falscher Key) nicht im Kreis
                await ConnectAsync();
            }
            else if (llmOk && !mcp.Connected && running == null && DateTime.Now >= nextMcpAttempt)
            {
                nextMcpAttempt = DateTime.Now.AddSeconds(10);
                if (await mcp.IsHealthyAsync()) await ConnectAsync();
            }
        }
        catch
        {
            if (llmOk) { llmOk = false; nextLlmAttempt = DateTime.MinValue; }   // Verbindung verloren → neu verbinden, sobald wieder da
            Post(new JsonObject { ["type"] = "status", ["ok"] = false, ["server"] = settings.Server });
        }
    }

    // ------------------------------------------------------------------ Nachrichten der Oberfläche

    public async Task HandleMessageAsync(string json)
    {
        JsonNode? m;
        try { m = JsonNode.Parse(json); } catch { return; }
        string type = m?["type"]?.GetValue<string>() ?? "";
        try
        {
            switch (type)
            {
                case "ready":
                    ready = true;
                    Post(new JsonObject
                    {
                        ["type"] = "init",
                        ["settings"] = new JsonObject
                        {
                            ["server"] = settings.Server, ["swapPort"] = settings.SwapPort, ["mcpPort"] = settings.McpPort,
                            ["keySet"] = settings.Key.Length > 0, ["systemPrompt"] = settings.SystemPrompt,
                            ["defaultSystemPrompt"] = Settings.DefaultSystemPrompt,
                            ["imageTools"] = settings.ImageToolsEnabled, ["webTools"] = settings.WebToolsEnabled,
                            ["theme"] = settings.Theme,
                        },
                    });
                    PostChatList();
                    NewChat();
                    PostGallery();
                    await ConnectAsync();
                    break;
                case "saveSettings":
                    settings.Server = (m!["server"]?.GetValue<string>() ?? "127.0.0.1").Trim();
                    settings.SwapPort = m["swapPort"]?.GetValue<int>() ?? 9292;
                    settings.McpPort = m["mcpPort"]?.GetValue<int>() ?? 9294;
                    if (m["key"]?.GetValue<string>() is string k && k.Length > 0) settings.Key = k;
                    if (m["deleteKey"]?.GetValue<bool>() == true) settings.EncryptedKey = null;
                    settings.SystemPrompt = m["systemPrompt"]?.GetValue<string>() is string sp && sp.Trim().Length > 0 ? sp : Settings.DefaultSystemPrompt;
                    settings.Theme = m["theme"]?.GetValue<string>() is "light" or "dark" ? m["theme"]!.GetValue<string>() : "system";
                    settings.Save();
                    await ConnectAsync();
                    break;
                case "connect":
                    await ConnectAsync();
                    break;
                case "theme":
                    host.SetDarkMode(m!["dark"]?.GetValue<bool>() ?? true);
                    break;
                case "toolToggles":
                    settings.ImageToolsEnabled = m!["images"]?.GetValue<bool>() ?? true;
                    settings.WebToolsEnabled = m["web"]?.GetValue<bool>() ?? true;
                    settings.Save();
                    break;
                case "newChat": NewChat(); break;
                case "openChat":
                    if (running != null) break;
                    chat = History.Load(m!["id"]!.GetValue<string>()) ?? chat;
                    PostChat();
                    break;
                case "deleteChat":
                {
                    string id = m!["id"]!.GetValue<string>();
                    if (running != null && chat?.Id == id) break;
                    History.Delete(id);
                    if (chat?.Id == id) NewChat();
                    PostChatList();
                    break;
                }
                case "renameChat":
                {
                    string id = m!["id"]!.GetValue<string>();
                    Conversation? c = chat?.Id == id ? chat : History.Load(id);
                    if (c != null && m["title"]?.GetValue<string>() is string t && t.Trim().Length > 0)
                    {
                        c.Title = t.Trim();
                        if (c.Messages.Count > 0) History.Save(c);
                    }
                    PostChatList();
                    break;
                }
                case "send": await SendAsync(m!, SendMode.Send); break;
                case "regenerate": await SendAsync(m!, SendMode.Regenerate); break;
                case "edit": await SendAsync(m!, SendMode.Edit); break;
                case "stop": running?.Cancel(); break;
                case "deleteMessage": DeleteMessage(m!["index"]!.GetValue<int>()); break;
                case "saveImage": await SaveImageAsync(m!["url"]!.GetValue<string>(), m["original"]?.GetValue<string>()); break;
                case "copyImage": await CopyImageAsync(m!["url"]!.GetValue<string>()); break;
                case "imageAsAttachment": ImageAsAttachment(m!["url"]!.GetValue<string>(), m["target"]?.GetValue<string>() ?? "chat"); break;
                case "copyText": await host.CopyTextAsync(m!["text"]?.GetValue<string>() ?? " "); break;
                case "link": OpenInBrowser(m!["url"]!.GetValue<string>()); break;
                case "imageTool": await RunImageToolAsync(m!); break;
                case "imageStop": imageRunning?.Cancel(); break;
                case "deleteFromGallery": DeleteFromGallery(m!["url"]!.GetValue<string>()); break;
            }
        }
        catch (Exception ex)
        {
            Post(new JsonObject { ["type"] = "error", ["text"] = ex.Message });
        }
    }

    // ------------------------------------------------------------------ Chats

    private void NewChat()
    {
        if (running != null) return;
        chat = new Conversation();
        PostChat();
    }

    private void PostChat()
    {
        if (chat == null) return;
        Post(new JsonObject
        {
            ["type"] = "chat", ["id"] = chat.Id, ["title"] = chat.Title, ["model"] = chat.Model,
            ["messages"] = new JsonArray(chat.Messages.Select((n, i) => (JsonNode)ChatRunner.ToJson(n, i)).ToArray()),
        });
    }

    private void PostChatList() => Post(new JsonObject
    {
        ["type"] = "chats",
        ["list"] = new JsonArray(History.List().Select(c => (JsonNode)new JsonObject
        {
            ["id"] = c.Id, ["title"] = c.Title, ["modified"] = c.Modified.ToString("o"),
        }).ToArray()),
    });

    private enum SendMode { Send, Regenerate, Edit }

    /// <summary>
    /// Send: neue Nachricht. Regenerate: letzte Antwort verwerfen, gleiche Nachricht erneut.
    /// Edit: Text der letzten eigenen Nachricht ersetzen (Anhänge bleiben), alles danach verwerfen, erneut senden.
    /// </summary>
    private async Task SendAsync(JsonNode m, SendMode mode)
    {
        if (running != null || chat == null) return;
        string modelId = m["model"]?.GetValue<string>() ?? "";
        ModelInfo? model = models.FirstOrDefault(x => x.Id == modelId);
        if (model == null) { Post(ChatRunner.Notice("Bitte ein Modell wählen.")); return; }
        settings.LastModel = model.Id;
        bool imageTools = m["images"]?.GetValue<bool>() ?? settings.ImageToolsEnabled;
        bool webTools = m["web"]?.GetValue<bool>() ?? settings.WebToolsEnabled;

        running = new CancellationTokenSource();
        var runner = new ChatRunner(llm, mcp, settings, Post);
        try
        {
            if (mode != SendMode.Send)
            {
                // letzte Antwort (samt Werkzeug-Runden und Bildern) verwerfen, bis zur letzten Nachricht des Nutzers
                int last = chat.Messages.FindLastIndex(n => n.Role == "user");
                if (last < 0) return;
                chat.Messages.RemoveRange(last + 1, chat.Messages.Count - last - 1);
                if (mode == SendMode.Edit)
                {
                    Message n = chat.Messages[last];
                    n.Text = m["text"]?.GetValue<string>() ?? "";
                    if (chat.Messages.Count(x => x.Role == "user") == 1) chat.Title = ChatRunner.TitleFrom(n);
                }
                History.Save(chat);
                PostChat();
                PostChatList();
            }
            else
            {
                var attachments = new List<NewAttachment>();
                foreach (JsonNode? a in m["attachments"]?.AsArray() ?? new JsonArray())
                    attachments.Add(new NewAttachment(a!["name"]!.GetValue<string>(), a["mime"]?.GetValue<string>() ?? "application/octet-stream",
                                                      Convert.FromBase64String(a["data"]!.GetValue<string>())));
                Message n = await runner.AddUserMessageAsync(chat, m["text"]?.GetValue<string>() ?? "", attachments, running.Token);
                Post(new JsonObject { ["type"] = "user", ["message"] = ChatRunner.ToJson(n, chat.Messages.Count - 1), ["title"] = chat.Title, ["id"] = chat.Id });
                History.Save(chat);
                PostChatList();
            }
            await runner.RespondAsync(chat, model, imageTools, webTools, running.Token);
        }
        catch (OperationCanceledException) { Post(ChatRunner.Notice("Abgebrochen.")); }
        catch (Exception ex)
        {
            chat.Messages.Add(new Message { Role = "assistant", Text = "**Fehler:** " + ErrorText(ex), Error = true });
            Post(new JsonObject { ["type"] = "responseEnd", ["message"] = ChatRunner.ToJson(chat.Messages[^1], chat.Messages.Count - 1) });
        }
        finally
        {
            running.Dispose();
            running = null;
            if (chat.Messages.Count > 0) History.Save(chat);
            Post(new JsonObject { ["type"] = "done" });
            PostChatList();
        }
    }

    /// <summary>
    /// Eine Nachricht aus dem Verlauf löschen. KI-Antwort: samt ihrer Werkzeug-Ergebnisse (sonst wäre der Verlauf für
    /// das Modell unvollständig). Bild-/Anhangdateien der gelöschten Nachrichten werden mit entfernt.
    /// </summary>
    private void DeleteMessage(int index)
    {
        if (running != null || chat == null || index < 0 || index >= chat.Messages.Count) return;
        Message n = chat.Messages[index];
        var remove = new List<Message> { n };
        if (n.Role == "assistant" && n.ToolCalls.Count > 0)
        {
            var ids = n.ToolCalls.Select(a => a.Id).ToHashSet();
            remove.AddRange(chat.Messages.Where(x => x.Role == "tool" && x.ToolCallId != null && ids.Contains(x.ToolCallId)));
        }
        foreach (Message x in remove)
        {
            chat.Messages.Remove(x);
            foreach (string? file in x.Images.Select(b => b.RelativePath).Concat(x.Attachments.Select(a => a.RelativePath)))
            {
                if (file == null) continue;
                try { File.Delete(Path.Combine(Settings.DataFolder, file)); } catch { }
            }
        }
        History.Save(chat);
        PostChat();
        PostChatList();
    }

    // ------------------------------------------------------------------ Bilder: speichern, kopieren, anhängen

    /// <summary>https://data.local/… → Datei im Datenordner (ohne Ausbruch aus dem Ordner).</summary>
    public static string? LocalPath(string url)
    {
        if (!url.StartsWith(DataUrlPrefix, StringComparison.OrdinalIgnoreCase)) return null;
        string rel = Uri.UnescapeDataString(url[DataUrlPrefix.Length..].Split('?')[0]).Replace('/', Path.DirectorySeparatorChar);
        string root = Path.GetFullPath(Settings.DataFolder);
        string full = Path.GetFullPath(Path.Combine(root, rel));
        StringComparison cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return full.StartsWith(root, cmp) && File.Exists(full) ? full : null;
    }

    private async Task SaveImageAsync(string url, string? original)
    {
        string? path = LocalPath(url);
        if (path == null) return;
        string extension = Path.GetExtension(original ?? path);
        string name = Path.GetFileName(original != null ? Uri.UnescapeDataString(original.Split('?')[0].Split('/')[^1]) : path);
        string? target = await host.AskSaveFileAsync("Bild speichern unter", name, extension);
        if (target == null) return;
        if (original != null)
        {
            try
            {
                // volle Größe vom Bild-MCP (die Vorschau im Chat ist ggf. verkleinert)
                await File.WriteAllBytesAsync(target, await mcp.DownloadAsync(original, CancellationToken.None));
                return;
            }
            catch (Exception ex) { Post(ChatRunner.Notice("Original nicht geladen (" + ex.Message + ") – gespeichert wird die Vorschau.")); }
        }
        File.Copy(path, target, true);
    }

    private async Task CopyImageAsync(string url)
    {
        if (LocalPath(url) is not string p) return;
        await host.CopyImageAsync(p);
        Post(ChatRunner.Notice("Bild kopiert."));
    }

    private void ImageAsAttachment(string url, string target)
    {
        if (LocalPath(url) is not string p) return;
        string extension = Path.GetExtension(p).ToLowerInvariant();
        Post(new JsonObject
        {
            ["type"] = "attachment", ["target"] = target, ["name"] = Path.GetFileName(p),
            ["mime"] = extension switch { ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".webp" => "image/webp", _ => "image/png" },
            ["data"] = Convert.ToBase64String(File.ReadAllBytes(p)),
        });
    }

    // ------------------------------------------------------------------ Reiter "Bilder": Bild-MCP direkt

    private async Task RunImageToolAsync(JsonNode m)
    {
        if (imageRunning != null) return;
        string tool = m["tool"]!.GetValue<string>();
        JsonObject args = m["arguments"] as JsonObject ?? new JsonObject();
        imageRunning = new CancellationTokenSource();
        try
        {
            // Eingabebilder (Felder image/image2 des Bild-MCP) erst zum PC hochladen
            foreach (var (field, value) in (m["images"] as JsonObject ?? new JsonObject()).ToList())
                if (value?["data"]?.GetValue<string>() is string data)
                    args[field] = await mcp.UploadAsync(Convert.FromBase64String(data), value["name"]?.GetValue<string>() ?? "bild.png", imageRunning.Token);
            McpResult e = await mcp.CallAsync(tool, (JsonObject)args.DeepClone(),
                f => Post(ChatRunner.ProgressJson("imageProgress", null, f)), imageRunning.Token);
            List<ChatImage> images = ChatRunner.SaveImages("images", e);
            var gallery = ReadGallery();
            foreach (ChatImage b in images)
                gallery.Insert(0, new JsonObject
                {
                    ["url"] = ChatRunner.Url(b.RelativePath), ["original"] = b.Original, ["tool"] = tool,
                    ["prompt"] = args["prompt"]?.ToString(), ["time"] = DateTime.Now.ToString("o"), ["info"] = e.Text,
                });
            File.WriteAllText(GalleryFile, gallery.ToJsonString());
            Post(new JsonObject
            {
                ["type"] = "imageResult", ["text"] = e.Text, ["error"] = e.Error,
                ["images"] = new JsonArray(images.Select(b => (JsonNode)new JsonObject { ["url"] = ChatRunner.Url(b.RelativePath), ["original"] = b.Original }).ToArray()),
            });
            PostGallery();
        }
        catch (OperationCanceledException) { Post(new JsonObject { ["type"] = "imageResult", ["text"] = "Abgebrochen.", ["error"] = true }); }
        catch (Exception ex) { Post(new JsonObject { ["type"] = "imageResult", ["text"] = "Fehler: " + ErrorText(ex), ["error"] = true }); }
        finally
        {
            imageRunning.Dispose();
            imageRunning = null;
        }
    }

    private static JsonArray ReadGallery()
    {
        try { return JsonNode.Parse(File.ReadAllText(GalleryFile)) as JsonArray ?? new JsonArray(); }
        catch { return new JsonArray(); }
    }

    private void PostGallery() => Post(new JsonObject { ["type"] = "gallery", ["list"] = ReadGallery() });

    private void DeleteFromGallery(string url)
    {
        JsonArray g = ReadGallery();
        foreach (JsonNode? e in g.ToList())
            if (e?["url"]?.GetValue<string>() == url) g.Remove(e);
        Directory.CreateDirectory(ImagesFolder);
        File.WriteAllText(GalleryFile, g.ToJsonString());
        if (LocalPath(url) is string p) try { File.Delete(p); } catch { }
        PostGallery();
    }
}
