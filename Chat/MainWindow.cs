using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Local_KI_Chat;

/// <summary>
/// Fenster mit WebView2: die Oberfläche (ui\, HTML/JS) läuft unter https://app.local/, Chat-Bilder unter https://data.local/.
/// Alle Netzwerkzugriffe (llama-swap, Bild-MCP, Web) und Dateien macht C#; die Oberfläche schickt Nachrichten {type:…}.
/// </summary>
internal sealed class MainWindow : Form
{
    private readonly WebView2 web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(0x1C, 0x1A, 0x22) };
    private readonly Settings settings = Settings.Load();
    private readonly LlmClient llm = new();
    private readonly McpClient mcp = new();
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 3000 };
    private List<ModelInfo> models = new();
    private Conversation? chat;
    private CancellationTokenSource? running;
    private CancellationTokenSource? imageRunning;
    private bool ready;

    private static string ImagesFolder => Path.Combine(Settings.Folder, "images");
    private static string GalleryFile => Path.Combine(ImagesFolder, "gallery.json");

    public MainWindow()
    {
        Text = "Local KI Chat";
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? Application.ExecutablePath); } catch { }
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(Math.Max(800, settings.WindowWidth), Math.Max(600, settings.WindowHeight));
        MinimumSize = new Size(760, 520);
        BackColor = Color.FromArgb(0x1C, 0x1A, 0x22);
        Controls.Add(web);
        Load += async (_, _) => await StartAsync();
        FormClosing += (_, _) =>
        {
            running?.Cancel();
            imageRunning?.Cancel();
            if (WindowState == FormWindowState.Normal) { settings.WindowWidth = Width; settings.WindowHeight = Height; }
            try { settings.Save(); } catch { }
        };
        timer.Tick += async (_, _) => await StatusAsync();
    }

    // ------------------------------------------------------------------ Start

    private async Task StartAsync()
    {
        string local = Settings.LocalFolder;
        string ui = Path.Combine(local, "ui");
        try
        {
            ExtractUi(ui);
            Directory.CreateDirectory(Settings.Folder);
            CoreWebView2Environment environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(local, "WebView2"));
            await web.EnsureCoreWebView2Async(environment);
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
        w.SetVirtualHostNameToFolderMapping("data.local", Settings.Folder, CoreWebView2HostResourceAccessKind.Allow);
        w.Settings.AreDevToolsEnabled = Debugger.IsAttached;
        w.Settings.IsStatusBarEnabled = false;
        w.Settings.AreDefaultContextMenusEnabled = true;   // Text kopieren/einfügen; Bilder haben ein eigenes Menü
        w.Settings.IsZoomControlEnabled = true;
        w.WebMessageReceived += async (_, e) => await HandleMessageAsync(e.WebMessageAsJson);
        // Links nie im Fenster öffnen, sondern im Standard-Browser
        w.NewWindowRequested += (_, e) => { e.Handled = true; OpenInBrowser(e.Uri); };
        w.NavigationStarting += (_, e) =>
        {
            if (!e.Uri.StartsWith("https://app.local/", StringComparison.OrdinalIgnoreCase)) { e.Cancel = true; OpenInBrowser(e.Uri); }
        };
        w.Navigate("https://app.local/index.html");
    }

    /// <summary>Eingebettete Oberfläche (ui\…) bei jedem Start frisch entpacken – so passt sie immer zur exe.</summary>
    private static void ExtractUi(string target)
    {
        Assembly a = Assembly.GetExecutingAssembly();
        if (Directory.Exists(target)) Directory.Delete(target, true);
        foreach (string name in a.GetManifestResourceNames().Where(n => n.StartsWith("ui/", StringComparison.Ordinal)))
        {
            string file = Path.Combine(target, name[3..].Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using Stream s = a.GetManifestResourceStream(name)!;
            using FileStream f = File.Create(file);
            s.CopyTo(f);
        }
    }

    private bool llmOk;
    private bool connecting;
    private DateTime nextMcpAttempt = DateTime.MinValue;

    private async Task ConnectAsync()
    {
        if (connecting) return;
        connecting = true;
        try { await ConnectInnerAsync(); }
        finally { connecting = false; }
        await StatusAsync();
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

    private static string ErrorText(Exception ex) => ex switch
    {
        HttpRequestException h when h.InnerException is System.Net.Sockets.SocketException => "nicht erreichbar (läuft der Local KI Manager? Firewall?)",
        TaskCanceledException => "keine Antwort (Zeitüberschreitung)",
        _ => ex.Message,
    };

    private DateTime nextLlmAttempt = DateTime.MinValue;

    /// <summary>
    /// Alle 3 s: geladene Modelle abfragen – und dabei selbst wieder verbinden: war llama-swap nicht erreichbar
    /// (z. B. Chat vor dem Manager gestartet) und antwortet jetzt, alles neu laden; fehlt nur der Bild-MCP
    /// (startet etwas nach llama-swap), alle 10 s erneut versuchen.
    /// </summary>
    private async Task StatusAsync()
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

    private void Post(JsonObject o)
    {
        if (IsDisposed || web.CoreWebView2 == null) return;
        if (InvokeRequired) { BeginInvoke(() => Post(o)); return; }
        try { web.CoreWebView2.PostWebMessageAsJson(o.ToJsonString()); } catch { }
    }

    private async Task HandleMessageAsync(string json)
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
                        },
                    });
                    PostChatList();
                    NewChat();
                    PostGallery();
                    timer.Start();
                    await ConnectAsync();
                    break;
                case "saveSettings":
                    settings.Server = (m!["server"]?.GetValue<string>() ?? "127.0.0.1").Trim();
                    settings.SwapPort = m["swapPort"]?.GetValue<int>() ?? 9292;
                    settings.McpPort = m["mcpPort"]?.GetValue<int>() ?? 9294;
                    if (m["key"]?.GetValue<string>() is string k && k.Length > 0) settings.Key = k;
                    if (m["deleteKey"]?.GetValue<bool>() == true) settings.EncryptedKey = null;
                    settings.SystemPrompt = m["systemPrompt"]?.GetValue<string>() is string sp && sp.Trim().Length > 0 ? sp : Settings.DefaultSystemPrompt;
                    settings.Save();
                    await ConnectAsync();
                    break;
                case "connect":
                    await ConnectAsync();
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
                case "copyImage": CopyImage(m!["url"]!.GetValue<string>()); break;
                case "imageAsAttachment": ImageAsAttachment(m!["url"]!.GetValue<string>(), m["target"]?.GetValue<string>() ?? "chat"); break;
                case "copyText": Clipboard.SetText(m!["text"]?.GetValue<string>() ?? " "); break;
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
                try { File.Delete(Path.Combine(Settings.Folder, file)); } catch { }
            }
        }
        History.Save(chat);
        PostChat();
        PostChatList();
    }

    // ------------------------------------------------------------------ Bilder: speichern, kopieren, anhängen

    /// <summary>https://data.local/… → Datei im Datenordner (ohne Ausbruch aus dem Ordner).</summary>
    private static string? LocalPath(string url)
    {
        const string prefix = "https://data.local/";
        if (!url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        string rel = Uri.UnescapeDataString(url[prefix.Length..].Split('?')[0]).Replace('/', Path.DirectorySeparatorChar);
        string full = Path.GetFullPath(Path.Combine(Settings.Folder, rel));
        return full.StartsWith(Path.GetFullPath(Settings.Folder), StringComparison.OrdinalIgnoreCase) && File.Exists(full) ? full : null;
    }

    private async Task SaveImageAsync(string url, string? original)
    {
        string? path = LocalPath(url);
        if (path == null) return;
        string extension = Path.GetExtension(original ?? path);
        using var d = new SaveFileDialog
        {
            Title = "Bild speichern unter",
            FileName = Path.GetFileName(original != null ? Uri.UnescapeDataString(original.Split('?')[0].Split('/')[^1]) : path),
            Filter = $"Bild (*{extension})|*{extension}|Alle Dateien (*.*)|*.*",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        if (original != null)
        {
            try
            {
                // volle Größe vom Bild-MCP (die Vorschau im Chat ist ggf. verkleinert)
                await File.WriteAllBytesAsync(d.FileName, await mcp.DownloadAsync(original, CancellationToken.None));
                return;
            }
            catch (Exception ex) { Post(ChatRunner.Notice("Original nicht geladen (" + ex.Message + ") – gespeichert wird die Vorschau.")); }
        }
        File.Copy(path, d.FileName, true);
    }

    private void CopyImage(string url)
    {
        if (LocalPath(url) is not string p) return;
        using Image image = Image.FromFile(p);
        Clipboard.SetImage(new Bitmap(image));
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

    private static void OpenInBrowser(string url)
    {
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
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

    protected override void Dispose(bool disposing)
    {
        if (disposing) { timer.Dispose(); llm.Dispose(); mcp.Dispose(); }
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
            int on = 1;
            DwmSetWindowAttribute(Handle, 20, ref on, sizeof(int));          // DWMWA_USE_IMMERSIVE_DARK_MODE
            int background = 0x00221A1C;                                    // #1C1A22 als COLORREF (0x00BBGGRR)
            int text = 0x00EDE6E8;                                          // #E8E6ED
            int border = 0x0045353A;                                        // #3A3545 (Linienfarbe)
            DwmSetWindowAttribute(Handle, 35, ref background, sizeof(int)); // DWMWA_CAPTION_COLOR (ab Windows 11)
            DwmSetWindowAttribute(Handle, 36, ref text, sizeof(int));       // DWMWA_TEXT_COLOR
            DwmSetWindowAttribute(Handle, 34, ref border, sizeof(int));     // DWMWA_BORDER_COLOR
        }
        catch { }
    }
}
