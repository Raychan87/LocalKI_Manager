using System.Diagnostics;

namespace Local_KI_Manager;

/// <summary>Tray-Icon mit LED, Menü und Statusfenster.</summary>
internal sealed class TrayApp : ApplicationContext
{
    private readonly NotifyIcon tray;
    private readonly ContextMenuStrip menu;
    private readonly ToolStripMenuItem autostartItem;
    private readonly System.Windows.Forms.Timer tick;
    private readonly SwapClient swap = new();
    private readonly ImageMcp imageMcp;
    private readonly ComfyMonitor comfy = new();
    private readonly Updater updater = new();
    private readonly Icon basis;
    private readonly Dictionary<Led, Icon> ledIcons = new();
    private readonly SynchronizationContext ui;
    private readonly RegisteredWaitHandle waitForShow;

    private StatusWindow? window;
    private bool refreshing;
    private Led? currentLed;
    private DateTime startingUntil = DateTime.MinValue;
    private DateTime nextToken = DateTime.MinValue;
    private readonly TextMonitor textMonitor = new();
    private TextLast? lastText;
    private bool textRan;
    private readonly Dictionary<string, string> modelNames = new();      // ID -> Anzeigename
    private readonly HashSet<string> strataModels = new();               // deren Werte kommen direkt von Strata
    private readonly DateTime started = DateTime.Now;
    private DateTime nextModelList = DateTime.MinValue;

    public TrayApp(EventWaitHandle show, string? newKey = null)
    {
        Autostart.Relocate();
        imageMcp = new ImageMcp(swap.Key);
        basis = Icons.Base();
        foreach (Led l in Enum.GetValues<Led>())
            ledIcons[l] = Icons.WithLed(basis, ThemeColors.From(l));

        menu = new ContextMenuStrip { Renderer = new DarkMenu(), ShowImageMargin = true, BackColor = ThemeColors.Surface, ForeColor = ThemeColors.Text };
        // Das erste Steuerelement richtet den UI-SynchronizationContext ein.
        ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

        ToolStripMenuItem status = Item("Statusfenster öffnen", (_, _) => ShowWindow());
        status.Font = new Font(menu.Font, FontStyle.Bold);
        menu.Items.Add(status);
        menu.Items.Add(Item("Chat öffnen", (_, _) => OpenChat()));
        menu.Items.Add(Item("Translate öffnen", (_, _) => OpenTranslate()));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("Oberfläche öffnen (/ui)", (_, _) => Open(WithKey("/ui/"))));
        menu.Items.Add(Item("ComfyUI öffnen", (_, _) => Open(WithKey("/comfyui/"))));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("Alle Modelle entladen (GPU frei)", async (_, _) => await UnloadAsync()));
        menu.Items.Add(Item("llama-swap starten", (_, _) => StartSwap()));
        menu.Items.Add(Item("Bild-MCP neu starten", (_, _) => RestartImageMcp()));
        menu.Items.Add(Item("KI stoppen (Programm bleibt offen)", async (_, _) => await ExitAllAsync()));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("Nach Updates suchen", async (_, _) => { await updater.CheckAsync(); ShowWindow(); }));
        menu.Items.Add(Item("Strata-Modelle verwalten …", async (_, _) => await ManageStrataAsync()));
        menu.Items.Add(Item("llama.cpp-Modelle verwalten …", (_, _) => ManageLlamaModels()));
        menu.Items.Add(Item("Bilder & Rezepte verwalten …", async (_, _) => await ManageImagesAsync()));
        menu.Items.Add(Item("Zugangsschlüssel (Civitai, Hugging Face) …", (_, _) => OpenAccessKeys()));
        menu.Items.Add(Item("API-Key in die Zwischenablage", (_, _) => CopyKey()));
        menu.Items.Add(Item("Verknüpfung auf den Desktop", (_, _) => Desktop()));
        autostartItem = Item("Mit Windows starten", (_, _) => ToggleAutostart());
        autostartItem.Checked = Autostart.Active;
        menu.Items.Add(autostartItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("Beenden (KI wird gestoppt)", async (_, _) => await ExitAsync()));
        menu.Opening += (_, _) => autostartItem.Checked = Autostart.Active;

        tray = new NotifyIcon
        {
            Icon = ledIcons[Led.Red],
            Text = "Local KI Manager",
            ContextMenuStrip = menu,
            Visible = true,
        };
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ToggleWindow(); };

        // Zweiter Programmstart -> Statusfenster der laufenden Instanz zeigen
        waitForShow = ThreadPool.RegisterWaitForSingleObject(show,
            (_, _) => ui.Post(_ => ShowWindow(), null), null, Timeout.Infinite, false);

        tick = new System.Windows.Forms.Timer { Interval = 1500 };
        tick.Tick += async (_, _) => await RefreshAsync();
        tick.Start();

        Microsoft.Win32.SystemEvents.SessionEnding += OnSessionEnding;

        // Eigene ComfyUI-Knoten verknüpfen (auch nach Verschieben/Kopieren des LokalKI-Ordners)
        _ = Task.Run(CustomNodes.Check).ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully && t.Result.Count > 0) ui.Post(_ => Hint(string.Join("\n", t.Result), ToolTipIcon.Warning), null);
        }, TaskScheduler.Default);

        // Fehlende Teile anbieten, dann llama-swap starten (erst nach dem Aufbau der Nachrichtenschleife)
        ui.Post(_ => StartSequence(newKey), null);
        _ = RefreshAsync();
    }

    /// <summary>Beim Start: neuen Key zeigen, fehlende Teile anbieten, neue Strata-Presets übernehmen, llama-swap starten.</summary>
    private async void StartSequence(string? newKey)
    {
        if (newKey != null)
        {
            try { Clipboard.SetText(newKey); } catch { }
            MessageBox.Show("Für den Zugriff auf die lokale KI wurde ein API-Key erzeugt und als Benutzer-Umgebungsvariable " +
                            "LLAMA_SWAP_KEY gesetzt:\n\n" + newKey + "\n\nEr ist in der Zwischenablage. Andere Rechner (z. B. das Notebook) " +
                            "brauchen denselben Key. Laufende Programme wie VS Code sehen ihn erst nach einem Neustart.",
                            "Local KI Manager – API-Key", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        HashSet<string> dontAsk = Setup.DontAsk;
        List<Tool> missingList = Updater.All.Where(w => !Updater.Exists(w)).ToList();
        if (missingList.Any(Updater.Required) || missingList.Any(w => !dontAsk.Contains(w.ToString())))
        {
            using var dialog = new SetupDialog(updater, swap, missingList, basis);
            dialog.ShowDialog();   // installierte Teile prüft der Updater danach selbst neu
        }

        // In Strata (Launcher oder App) neu angelegte Presets gleich als Modell übernehmen
        bool ran = SwapClient.ProcessRunning();
        List<string> updated = await SyncStrataAsync();
        if (updated.Count > 0 && ran) await RestartSwapAsync();
        if (!SwapClient.ProcessRunning()) StartSwap();
    }

    private async Task<List<string>> SyncStrataAsync()
    {
        try
        {
            List<StrataPreset>? presets = await Strata.ReadAsync();
            List<string> updated = presets == null ? new() : Strata.Apply(presets);
            if (updated.Count > 0)
                Hint("Neue Strata-Modelle übernommen: " + string.Join(", ", updated), ToolTipIcon.Info);
            return updated;
        }
        catch (Exception ex)
        {
            Hint("Strata-Presets nicht übernommen: " + ex.Message, ToolTipIcon.Warning);
            return new();
        }
    }

    /// <summary>
    /// Strata-Launcher öffnen: dort ein Modell einrichten (inkl. Download) und als Preset speichern.
    /// Vorher wird die Grafikkarte frei gemacht, danach werden neue Presets übernommen und llama-swap neu gestartet.
    /// </summary>
    private async Task ManageStrataAsync()
    {
        if (!Setup.StrataPresent())
        {
            if (MessageBox.Show("Strata ist nicht installiert (optional). Jetzt installieren?", "Local KI Manager",
                                MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                await UpdateAsync(Tool.Strata);
            return;
        }
        if (MessageBox.Show("Der Strata-Launcher öffnet sich in einem Konsolenfenster.\n\n" +
                            "• Neues Modell: „von vorne einrichten“ wählen, Modell aussuchen (lädt es herunter) und am Ende als Preset speichern.\n" +
                            "• Vorhandene Presets lassen sich dort auch ändern oder löschen.\n\n" +
                            "Vorher werden alle Modelle entladen (Grafikkarte frei). Nach dem Schließen des Fensters übernimmt der Manager " +
                            "neue Presets automatisch als Modell und startet llama-swap neu.",
                            "Local KI Manager – Strata-Modelle", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK)
            return;

        Hint("Entlade alle Modelle und öffne den Strata-Launcher …", ToolTipIcon.Info);
        if (SwapClient.ProcessRunning()) await swap.UnloadAsync();
        try { await Strata.LauncherAsync(); }
        catch (Exception ex) { Hint(ex.Message, ToolTipIcon.Error); return; }
        // Was der Launcher selbst gestartet hat, beenden – sonst belegt es die Grafikkarte neben llama-swap
        await Task.Run(() => SwapClient.Run("cmd.exe", "/c strata launch --stop", 30000));

        List<string> updated = await SyncStrataAsync();
        if (updated.Count == 0) Hint("Keine neuen Strata-Presets. Geänderte oder gelöschte Presets gelten nach dem Neustart von llama-swap.", ToolTipIcon.Info);
        await RestartSwapAsync();   // auch ohne neue: gelöschte Presets werden ausgeblendet
    }

    private LlamaManagerWindow? llamaWindow;

    /// <summary>
    /// llama.cpp-Modelle verwalten (hinzufügen, einstellen, VRAM, entfernen – auch Strata-Einträge). Das Fenster startet
    /// llama-swap nach jeder Änderung selbst neu; es bleibt offen, ohne das Tray-Menü zu blockieren.
    /// </summary>
    private void ManageLlamaModels()
    {
        if (!File.Exists(Paths.SwapConfig)) { Hint("config.yaml fehlt: " + Paths.SwapConfig, ToolTipIcon.Error); return; }
        if (llamaWindow is { IsDisposed: false })
        {
            if (llamaWindow.WindowState == FormWindowState.Minimized) llamaWindow.WindowState = FormWindowState.Normal;
            llamaWindow.Activate();
            return;
        }
        llamaWindow = new LlamaManagerWindow(basis, swap, RestartSwapAsync);
        llamaWindow.FormClosed += (_, _) => { llamaWindow = null; _ = RefreshAsync(); };
        llamaWindow.Show();
    }

    /// <summary>Local KI Chat starten (liegt neben dem Manager; bauen mit Chat\build.bat).</summary>
    private void OpenChat()
    {
        string exe = Path.Combine(Paths.Root, "Local_KI_Chat.exe");
        if (!File.Exists(exe)) { Hint("Local_KI_Chat.exe fehlt – bauen mit Chat\\build.bat oder aus dem Release.", ToolTipIcon.Warning); return; }
        try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Paths.Root }); }
        catch (Exception ex) { Hint("Chat startet nicht: " + ex.Message, ToolTipIcon.Error); }
    }

    /// <summary>
    /// Local KI Translate starten (liegt neben dem Manager; bauen mit Translate\Windows\build.bat).
    /// Läuft er schon im Tray, holt der zweite Start nur sein Fenster nach vorn.
    /// </summary>
    private void OpenTranslate()
    {
        string exe = Path.Combine(Paths.Root, "Local_KI_Translate.exe");
        if (!File.Exists(exe)) { Hint("Local_KI_Translate.exe fehlt – bauen mit Translate\\build.bat oder aus dem Release.", ToolTipIcon.Warning); return; }
        try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Paths.Root }); }
        catch (Exception ex) { Hint("Translate startet nicht: " + ex.Message, ToolTipIcon.Error); }
    }

    private ImagesWindow? imagesWindow;

    /// <summary>
    /// Bilder &amp; Rezepte (ComfyUI): Rezepte ein-/ausschalten und einstellen, Modelldateien laden/prüfen/löschen, Figuren (LoRAs).
    /// Das Fenster startet den Bild-MCP nach Änderungen selbst neu und blockiert das Tray-Menü nicht.
    /// </summary>
    private async Task ManageImagesAsync()
    {
        if (!Setup.ComfyPresent())
        {
            if (MessageBox.Show("ComfyUI ist nicht installiert (optional). Jetzt installieren?", "Local KI Manager",
                                MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                await UpdateAsync(Tool.ComfyUI);
            return;
        }
        if (imagesWindow is { IsDisposed: false })
        {
            if (imagesWindow.WindowState == FormWindowState.Minimized) imagesWindow.WindowState = FormWindowState.Normal;
            imagesWindow.Activate();
            return;
        }
        imagesWindow = new ImagesWindow(basis, () => imageMcp.Restart());
        imagesWindow.FormClosed += (_, _) => { imagesWindow = null; _ = RefreshAsync(); };
        imagesWindow.Show();
    }

    /// <summary>llama-swap mit frisch erzeugter Konfiguration neu starten (Bild-MCP folgt von selbst).</summary>
    private async Task RestartSwapAsync()
    {
        if (SwapClient.ProcessRunning())
        {
            await swap.UnloadAsync();
            await Task.Delay(1500);
            SwapClient.Exit();
            for (int i = 0; i < 20 && SwapClient.ProcessRunning(); i++) await Task.Delay(250);   // wirklich beendet?
        }
        StartSwap();
        await RefreshAsync();
    }

    private ToolStripMenuItem Item(string text, EventHandler click)
    {
        var p = new ToolStripMenuItem(text) { ForeColor = ThemeColors.Text };
        p.Click += click;
        return p;
    }

    // ------------------------------------------------------------------ Status

    private async Task RefreshAsync()
    {
        if (refreshing) return;
        refreshing = true;
        try
        {
            var z = new AppState { KeyMissing = swap.Key.Length == 0 };
            z.SwapRunning = await swap.RunningAsync();
            z.SwapStarting = !z.SwapRunning && DateTime.Now < startingUntil;
            if (z.SwapRunning)
            {
                startingUntil = DateTime.MinValue;
                z.Models = await swap.CurrentAsync() ?? new List<RunningModel>();
                foreach (RunningModel m in z.Models)
                {
                    modelNames[m.Id] = m.DisplayName;
                    if ((m.Cmd ?? "").Contains("strata", StringComparison.OrdinalIgnoreCase)) strataModels.Add(m.Id);
                }

                // Textmodelle live: was läuft gerade, Token/s, letzte Anfrage
                (TextLive? live, TextLast? latest) = await textMonitor.QueryAsync(z.Models);
                z.TextLive = live;
                if (latest != null && (lastText == null || latest.End > lastText.End)) lastText = latest;
                if (textRan && live == null) nextToken = DateTime.MinValue;   // gerade fertig: Werte gleich holen
                textRan = live != null;
            }
            int ticks = z.TextLive != null ? 1000 : 1500;    // während einer Antwort schneller aktualisieren
            if (tick.Interval != ticks) tick.Interval = ticks;

            RunningModel? cm = z.ComfyModel;
            z.ComfyLoaded = cm != null;
            comfy.Connect(cm is { Ready: true } ? ComfyUrl(cm) : null);
            if (cm is { Ready: true }) z.Comfy = await comfy.StateAsync();
            z.Mcp = McpStatus.Read();
            WriteComfyProgress(z);

            // Bild-MCP läuft zusammen mit llama-swap (Prozess, nicht /health: kurze Hänger sollen ihn nicht beenden).
            // Während eines ComfyUI-Updates pausiert er, weil pip sonst seine geladenen Pakete nicht ersetzen kann.
            // Ohne ComfyUI (optional) gibt es kein Python dafür und keine Bilder: dann bleibt er aus.
            z.ComfyMissing = !Setup.ComfyPresent();
            await imageMcp.SyncAsync(SwapClient.ProcessRunning() && !z.ComfyMissing && updater.Running != Tool.ComfyUI);
            z.McpServiceRunning = imageMcp.Running;
            z.McpServiceReady = imageMcp.Ready;
            z.McpServiceError = imageMcp.Error;
            z.Hidden = SwapClient.Hidden;

            bool visible = window is { Visible: true };
            (z.RamUsedGb, z.RamTotalGb) = SystemInfo.Ram();
            z.CpuPercent = SystemInfo.Cpu();
            if (visible)
            {
                z.Gpu = await SystemInfo.GpuAsync();
                z.GpuMissing = SystemInfo.NvidiaMissing;
                if (z.SwapRunning && DateTime.Now >= nextToken)
                {
                    // llama.cpp-Modelle: Werte der letzten Anfrage aus llama-swap (Strata liefert sie dort nicht)
                    if (await swap.LastTokensAsync() is TokenInfo t && !strataModels.Contains(t.Model)
                        && (t.Output > 0 || t.TokensPerSec >= 0) && t.ToTime is DateTime time)
                    {
                        var updated = new TextLast(modelNames.GetValueOrDefault(t.Model, t.Model), t.Input, t.Input, 0,
                            t.PromptPerSec >= 0 ? t.PromptPerSec : (double?)null, null, t.Output,
                            t.TokensPerSec >= 0 ? t.TokensPerSec : (double?)null, null, time);
                        if (lastText == null || updated.End > lastText.End.AddSeconds(2)) lastText = updated;
                    }
                    nextToken = DateTime.Now.AddSeconds(5);
                }
                z.TokenUnavailable = !swap.TokenAvailable;
                if (z.SwapRunning && DateTime.Now >= nextModelList)
                {
                    List<ModelEntry>? list = await swap.ModelsAsync();
                    if (list != null && window is { IsDisposed: false })
                    {
                        window.SetModels(list);
                        nextModelList = DateTime.Now.AddSeconds(30);
                    }
                }
            }

            // Versionen: einmal 20 s nach dem Programmstart (und von Hand über das Menü bzw. nach einem Update)
            z.Versions = updater.Lines;
            z.VersionsChecked = updater.CheckedAt;
            z.UpdateRunning = updater.Running;
            z.UpdateText = updater.ProgressInfo;
            bool due = updater.CheckedAt == DateTime.MinValue && DateTime.Now - started > TimeSpan.FromSeconds(20);
            if (due && updater.Running == null) _ = updater.CheckAsync();

            z.TextLast = lastText;
            z.Led = z.DetermineLed();
            if (currentLed != z.Led)
            {
                tray.Icon = ledIcons[z.Led];
                currentLed = z.Led;
            }
            tray.Text = z.ShortText();
            if (visible) window!.Display(z);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
        finally
        {
            refreshing = false;
        }
    }

    private string? lastProgress;
    private DateTime progressWritten = DateTime.MinValue;

    /// <summary>
    /// ComfyUI-Fortschritt für den Bild-MCP (der ihn an den Chat weitergibt – auch übers Netz, wo ComfyUI selbst
    /// nicht erreichbar ist): ComfyUI-MCP\comfy_progress.json, bei Änderung sofort, sonst alle 4 s.
    /// </summary>
    private void WriteComfyProgress(AppState z)
    {
        try
        {
            if (!Directory.Exists(Paths.Mcp)) return;
            RunningModel? cm = z.ComfyModel;
            ComfyState? c = z.Comfy;
            var o = new System.Text.Json.Nodes.JsonObject
            {
                ["comfy"] = cm == null ? "off" : cm.Ready ? "ready" : "loading",
                ["computing"] = c?.Computing ?? false, ["step"] = c?.Step, ["max"] = c?.Max,
                ["pass"] = c?.Pass ?? 0, ["queued"] = c?.Queued ?? 0,
            };
            string content = o.ToJsonString();
            if (content == lastProgress && DateTime.Now - progressWritten < TimeSpan.FromSeconds(4)) return;
            o["time"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
            string file = Path.Combine(Paths.Mcp, "comfy_progress.json");
            File.WriteAllText(file + ".tmp", o.ToJsonString());
            File.Move(file + ".tmp", file, true);
            lastProgress = content;
            progressWritten = DateTime.Now;
        }
        catch { }   // Datei kurz gesperrt: beim nächsten Takt
    }

    /// <summary>Eigener Port von ComfyUI (aus /running), damit die Abfragen nicht über llama-swap laufen.</summary>
    private static string? ComfyUrl(RunningModel m)
    {
        if (!string.IsNullOrEmpty(m.Proxy) && m.Proxy.StartsWith("http", StringComparison.OrdinalIgnoreCase) && !m.Proxy.Contains("${"))
            return m.Proxy.TrimEnd('/');
        if (m.Cmd != null)
        {
            var t = System.Text.RegularExpressions.Regex.Match(m.Cmd, @"--port\s+(\d+)");
            if (t.Success) return "http://127.0.0.1:" + t.Groups[1].Value;
        }
        return null;
    }

    // ------------------------------------------------------------------ Fenster

    private void ToggleWindow()
    {
        if (window is { Visible: true }) window.Hide();
        else ShowWindow();
    }

    private void ShowWindow()
    {
        if (window == null || window.IsDisposed)
        {
            window = new StatusWindow(menu, basis);
            window.LoadClicked += id => _ = LoadModelAsync(id);
            window.ChatClicked += OpenChat;
            window.TranslateClicked += OpenTranslate;
            window.ModelsClicked += ManageLlamaModels;
            window.ImagesClicked += async () => await ManageImagesAsync();
            window.UnloadClicked += id => _ = UnloadModelAsync(id);
            window.UpdateClicked += w => _ = UpdateAsync(w);
            nextModelList = DateTime.MinValue;
        }
        if (!window.Visible)
        {
            window.PositionBottomRight();
            window.Show();
        }
        if (window.WindowState == FormWindowState.Minimized) window.WindowState = FormWindowState.Normal;
        window.Activate();
        nextToken = DateTime.MinValue;
        _ = RefreshAsync();
    }

    // ------------------------------------------------------------------ Befehle

    private async void StartSwap()
    {
        if (SwapClient.ProcessRunning()) return;
        try
        {
            startingUntil = DateTime.Now.AddSeconds(60);
            // Läuft llama-swap nicht, gehört ein noch laufendes Strata zu keinem llama-swap mehr (z. B. nach
            // build.bat oder Absturz: Strata löst sich beim Start vom Job). Es belegt unsichtbar die Grafikkarte
            // und würde beim nächsten Laden per --restart ersetzt -> vorher sauber beenden.
            await Task.Run(() => SwapClient.Run("cmd.exe", "/c strata launch --stop", 30000));
            if (SwapClient.ProcessRunning()) return;
            if (!SwapClient.Launch())
            {
                Hint(File.Exists(Paths.SwapConfig) ? "llama-swap.exe nicht gefunden in " + Paths.SwapFolder
                                                      : "config.yaml fehlt: " + Paths.SwapConfig, ToolTipIcon.Error);
                return;
            }
            startingUntil = DateTime.Now.AddSeconds(30);
        }
        catch (Exception ex)
        {
            Hint("llama-swap startet nicht: " + ex.Message, ToolTipIcon.Error);
        }
    }

    private async Task UnloadAsync()
    {
        Hint("Entlade alle Modelle …", ToolTipIcon.Info);
        await swap.UnloadAsync();
        Hint("Grafikkarte ist frei.", ToolTipIcon.Info);
        await RefreshAsync();
    }

    private async Task LoadModelAsync(string id)
    {
        Hint($"Lade {id} … (andere Modelle auf der GPU werden dafür beendet)", ToolTipIcon.Info);
        _ = RefreshAsync();
        string? error = await swap.LoadAsync(id);
        Hint(error == null ? $"{id} ist geladen." : $"{id} konnte nicht geladen werden: {error}",
                error == null ? ToolTipIcon.Info : ToolTipIcon.Error);
        await RefreshAsync();
    }

    private async Task UnloadModelAsync(string id)
    {
        string? error = await swap.UnloadAsync(id);
        if (error != null) Hint($"{id} nicht entladen: {error}", ToolTipIcon.Error);
        await RefreshAsync();
    }

    private async Task UpdateAsync(Tool w)
    {
        VersionRow? v = updater.Lines.FirstOrDefault(x => x.Tool == w);
        string name = updater.GetName(w);
        bool updated = !Updater.Exists(w);
        string text = updated
            ? $"{name} {v?.IsNew ?? ""} installieren?\n\n{Updater.Description(w)}"
              + (w is Tool.ComfyUI or Tool.Strata ? "\n\nllama-swap wird danach neu gestartet." : "")
            : $"{name} von {v?.Installed ?? "?"} auf {v?.IsNew ?? "die neueste Version"} aktualisieren?\n\n"
              + (w == Tool.ComfyUI ? "ComfyUI wird dafür entladen."
                 : w == Tool.Strata ? "Strata wird dafür beendet."
                 : w == Tool.Ffmpeg ? "Die alte Version bleibt als ffmpeg_alt erhalten."
                 : "Alle Modelle werden entladen und llama-swap kurz beendet.")
              + (w == Tool.LlamaCpp ? "\nDie alte Version bleibt als llama.cpp_alt erhalten." : "")
              + (w == Tool.LlamaSwap ? "\nDie alte Version bleibt als llama-swap.exe.alt erhalten." : "");
        if (MessageBox.Show(text, updated ? "Local KI Manager – Installation" : "Local KI Manager – Update",
                            MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        if (updated && !Updater.Required(w))   // ab jetzt gewollt: wieder im Startdialog anbieten
        {
            HashSet<string> list = Setup.DontAsk;
            if (list.Remove(w.ToString())) Setup.DontAsk = list;
        }
        Hint($"{name} wird {(updated ? "installiert" : "aktualisiert")} … (Fortschritt im Statusfenster)", ToolTipIcon.Info);
        ShowWindow();
        string? error = await updater.RefreshAsync(w, swap);
        if (w is Tool.LlamaSwap or Tool.LlamaCpp || (updated && w is Tool.ComfyUI or Tool.Strata))
            startingUntil = DateTime.Now.AddSeconds(30);
        if (error == null)
            Hint($"{name} ist {(updated ? "installiert" : "aktualisiert")}."
                    + (updated && w == Tool.Strata ? " Modell einrichten: docs\\install.de.md, Schritt 4." : ""), ToolTipIcon.Info);
        else
            MessageBox.Show($"{name}: {(updated ? "Die Installation" : "Das Update")} hat nicht geklappt.\n\n{error}",
                            "Local KI Manager", MessageBoxButtons.OK, MessageBoxIcon.Error);
        await updater.CheckAsync();
        await RefreshAsync();
    }

    private async Task ExitAllAsync()
    {
        if (SwapClient.ProcessRunning()) await swap.UnloadAsync();
        await Task.Delay(1500);   // Modelle sauber beenden lassen, bevor llama-swap geht
        SwapClient.Exit();
        imageMcp.Stop();
        Hint("llama-swap, Bild-MCP und alle Modelle beendet.", ToolTipIcon.Info);
        await RefreshAsync();
    }

    private void RestartImageMcp()
    {
        imageMcp.Restart();
        Hint(SwapClient.ProcessRunning() ? "Bild-MCP wird neu gestartet …" : "Bild-MCP startet, sobald llama-swap läuft.",
                ToolTipIcon.Info);
        _ = RefreshAsync();
    }

    private AccessKeysDialog? accessKeys;

    private void OpenAccessKeys()
    {
        if (accessKeys is { IsDisposed: false }) { accessKeys.Activate(); return; }
        accessKeys = new AccessKeysDialog(basis, swap.Key);
        accessKeys.FormClosed += (_, _) => accessKeys = null;
        accessKeys.Show();
    }

    /// <summary>API-Key von llama-swap (LLAMA_SWAP_KEY) kopieren – für VS Code, den Chat auf dem Notebook usw.</summary>
    private void CopyKey()
    {
        if (swap.Key.Length == 0) { Hint("Es ist kein API-Key gesetzt.", ToolTipIcon.Warning); return; }
        try
        {
            Clipboard.SetText(swap.Key);
            Hint("API-Key in der Zwischenablage.", ToolTipIcon.Info);
        }
        catch (Exception ex) { Hint("Kopieren ging nicht: " + ex.Message, ToolTipIcon.Error); }
    }

    private void Desktop()
    {
        try
        {
            Autostart.DesktopShortcut();
            Hint("Verknüpfung „Local KI Manager“ liegt auf dem Desktop.", ToolTipIcon.Info);
        }
        catch (Exception ex) { Hint("Verknüpfung nicht angelegt: " + ex.Message, ToolTipIcon.Error); }
    }

    private void ToggleAutostart()
    {
        try
        {
            bool on = !Autostart.Active;
            Autostart.Set(on);
            autostartItem.Checked = on;
            Hint(on ? "Local KI Manager startet jetzt mit Windows." : "Autostart ist aus.", ToolTipIcon.Info);
        }
        catch (Exception ex) { Hint("Autostart nicht geändert: " + ex.Message, ToolTipIcon.Error); }
    }

    /// <summary>
    /// Adresse mit dem API-Key als Anmeldung (Basic: Benutzer egal, Passwort = Key), damit der Browser nicht fragt.
    /// llama-swap nimmt den Key so an; der Browser merkt sich die Anmeldung für 127.0.0.1:9292 bis zum Schließen.
    /// </summary>
    private string WithKey(string path)
    {
        if (swap.Key.Length == 0) return SwapClient.Base + path;
        return $"http://lokalki:{Uri.EscapeDataString(swap.Key)}@127.0.0.1:{SwapClient.Port}{path}";
    }

    private void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception ex) { Hint("Öffnen fehlgeschlagen: " + ex.Message, ToolTipIcon.Error); }
    }

    private void Hint(string text, ToolTipIcon kind) => tray.ShowBalloonTip(3000, "Local KI Manager", text, kind);

    /// <summary>Programm beenden: vorher alle Modelle entladen und llama-swap stoppen.</summary>
    private async Task ExitAsync()
    {
        tick.Stop();
        tray.Text = "Local KI Manager – wird beendet …";
        tray.Icon = ledIcons[Led.Yellow];
        window?.Hide();
        try
        {
            if (SwapClient.ProcessRunning())
            {
                await swap.UnloadAsync();
                await Task.Delay(1500);
                SwapClient.Exit();
            }
            else
                await Task.Run(() => SwapClient.Run("cmd.exe", "/c strata launch --stop", 20000));
            imageMcp.Stop();
        }
        catch { }
        Exit();
    }

    /// <summary>Windows faehrt herunter oder meldet ab: schnell alles stoppen.</summary>
    private void OnSessionEnding(object? sender, Microsoft.Win32.SessionEndingEventArgs e)
    {
        try
        {
            SwapClient.Exit();
            imageMcp.Stop();
            SwapClient.Run("cmd.exe", "/c strata launch --stop", 5000);
        }
        catch { }
    }

    private void Exit()
    {
        Microsoft.Win32.SystemEvents.SessionEnding -= OnSessionEnding;
        tick.Stop();
        waitForShow.Unregister(null);
        comfy.Dispose();
        imageMcp.Dispose();
        swap.Dispose();
        textMonitor.Dispose();
        updater.Dispose();
        tray.Visible = false;
        tray.Dispose();
        window?.Dispose();
        ExitThread();
    }
}
