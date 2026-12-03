using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Local_KI_Manager;

/// <summary>Art einer Meldung (Sprechblase bzw. Benachrichtigung, Meldungsfenster).</summary>
internal enum HintKind { Info, Warning, Error }

/// <summary>
/// Was der Ablauf vom Tray-Programm braucht: Meldungen, Rückfragen, Einrichtungsdialog, Statusfenster.
/// Windows: TrayApp (WinForms), Linux: App (Avalonia).
/// </summary>
internal interface IManagerHost
{
    /// <summary>Kurze Meldung am Tray-Symbol (Sprechblase bzw. Benachrichtigung).</summary>
    void Hint(string text, HintKind kind);

    /// <summary>Frage mit Ja/Nein. true = Ja.</summary>
    Task<bool> AskAsync(string title, string text);

    /// <summary>Hinweis mit OK/Abbrechen. true = OK.</summary>
    Task<bool> ConfirmAsync(string title, string text);

    /// <summary>Meldungsfenster mit OK.</summary>
    Task MessageAsync(string title, string text, HintKind kind);

    /// <summary>Neu erzeugten API-Key zeigen (und in die Zwischenablage legen).</summary>
    Task ShowNewKeyAsync(string key);

    /// <summary>Einrichtungsdialog für fehlende Teile (kehrt zurück, wenn er geschlossen ist).</summary>
    Task SetupAsync(IReadOnlyList<Tool> missingList);

    /// <summary>Statusfenster zeigen.</summary>
    void ShowStatus();

    /// <summary>Anzeige jetzt aktualisieren (ruft RefreshAsync auf und zeigt das Ergebnis).</summary>
    Task RefreshDisplayAsync();
}

/// <summary>
/// Ablauf des Tray-Programms, gemeinsam für Windows und Linux: Status alle 1–1,5 s erfassen (AppState), llama-swap
/// starten/stoppen, Modelle laden/entladen, Einrichtung und Updates, Strata-Presets übernehmen, Bild-MCP mitführen,
/// ComfyUI-Fortschritt für den Bild-MCP schreiben, beim Beenden alles stoppen.
/// </summary>
internal sealed class ManagerController : IDisposable
{
    private readonly IManagerHost host;
    private readonly ComfyMonitor comfy = new();
    private readonly TextMonitor textMonitor = new();

    public SwapClient Swap { get; } = new();
    public ImageMcp ImageMcp { get; }
    public Updater Updater { get; } = new();

    private bool refreshing;
    private DateTime startingUntil = DateTime.MinValue;
    private DateTime nextToken = DateTime.MinValue;
    private TextLast? lastText;
    private bool textRan;
    private readonly Dictionary<string, string> modelNames = new();      // ID -> Anzeigename
    private readonly HashSet<string> strataModels = new();               // deren Werte kommen direkt von Strata
    private readonly DateTime started = DateTime.Now;
    private DateTime nextModelList = DateTime.MinValue;
    private string? lastProgress;
    private DateTime progressWritten = DateTime.MinValue;

    public ManagerController(IManagerHost host)
    {
        this.host = host;
        ImageMcp = new ImageMcp(Swap.Key);
    }

    /// <summary>Statusfenster wurde geöffnet: Modellliste und Token-Werte gleich neu holen.</summary>
    public void WindowOpened()
    {
        nextModelList = DateTime.MinValue;
        nextToken = DateTime.MinValue;
    }

    // ------------------------------------------------------------------ Start

    /// <summary>Eigene ComfyUI-Knoten verknüpfen (auch nach Verschieben/Kopieren des LokalKI-Ordners), Probleme melden.</summary>
    public void CheckCustomNodes()
    {
        SynchronizationContext? ui = SynchronizationContext.Current;
        _ = Task.Run(CustomNodes.Check).ContinueWith(t =>
        {
            if (!t.IsCompletedSuccessfully || t.Result.Count == 0) return;
            string text = string.Join("\n", t.Result);
            if (ui != null) ui.Post(_ => host.Hint(text, HintKind.Warning), null);
            else host.Hint(text, HintKind.Warning);
        }, TaskScheduler.Default);
    }

    /// <summary>Beim Start: neuen Key zeigen, fehlende Teile anbieten, neue Strata-Presets übernehmen, llama-swap starten.</summary>
    public async Task StartSequenceAsync(string? newKey)
    {
        if (newKey != null) await host.ShowNewKeyAsync(newKey);

        HashSet<string> dontAsk = Setup.DontAsk;
        List<Tool> missingList = Updater.All.Where(w => !Updater.Exists(w) && Updater.Installable(w)).ToList();
        if (missingList.Any(Updater.Required) || missingList.Any(w => !dontAsk.Contains(w.ToString())))
            await host.SetupAsync(missingList);   // installierte Teile prüft der Updater danach selbst neu

        // In Strata (Launcher oder App) neu angelegte Presets gleich als Modell übernehmen
        bool ran = SwapClient.ProcessRunning();
        List<string> updated = await SyncStrataAsync();
        if (updated.Count > 0 && ran) await RestartSwapAsync();
        if (!SwapClient.ProcessRunning()) await StartSwapAsync();
    }

    public async Task<List<string>> SyncStrataAsync()
    {
        try
        {
            List<StrataPreset>? presets = await Strata.ReadAsync();
            List<string> updated = presets == null ? new() : Strata.Apply(presets);
            if (updated.Count > 0)
                host.Hint("Neue Strata-Modelle übernommen: " + string.Join(", ", updated), HintKind.Info);
            return updated;
        }
        catch (Exception ex)
        {
            host.Hint("Strata-Presets nicht übernommen: " + ex.Message, HintKind.Warning);
            return new();
        }
    }

    /// <summary>
    /// Strata-Launcher öffnen: dort ein Modell einrichten (inkl. Download) und als Preset speichern.
    /// Vorher wird die Grafikkarte frei gemacht, danach werden neue Presets übernommen und llama-swap neu gestartet.
    /// </summary>
    public async Task ManageStrataAsync()
    {
        if (!Setup.StrataPresent())
        {
            if (await host.AskAsync("Local KI Manager", "Strata ist nicht installiert (optional). Jetzt installieren?"))
                await UpdateAsync(Tool.Strata);
            return;
        }
        string window = OperatingSystem.IsWindows() ? "einem Konsolenfenster" : "einem Terminalfenster";
        if (!await host.ConfirmAsync("Local KI Manager – Strata-Modelle",
                $"Der Strata-Launcher öffnet sich in {window}.\n\n" +
                "• Neues Modell: „von vorne einrichten“ wählen, Modell aussuchen (lädt es herunter) und am Ende als Preset speichern.\n" +
                "• Vorhandene Presets lassen sich dort auch ändern oder löschen.\n\n" +
                "Vorher werden alle Modelle entladen (Grafikkarte frei). Nach dem Schließen des Fensters übernimmt der Manager " +
                "neue Presets automatisch als Modell und startet llama-swap neu."))
            return;

        host.Hint("Entlade alle Modelle und öffne den Strata-Launcher …", HintKind.Info);
        if (SwapClient.ProcessRunning()) await Swap.UnloadAsync();
        try { await Strata.LauncherAsync(); }
        catch (Exception ex) { host.Hint(ex.Message, HintKind.Error); return; }
        // Was der Launcher selbst gestartet hat, beenden – sonst belegt es die Grafikkarte neben llama-swap
        await Task.Run(() => Platform.StopStrata(30000));

        List<string> updated = await SyncStrataAsync();
        if (updated.Count == 0) host.Hint("Keine neuen Strata-Presets. Geänderte oder gelöschte Presets gelten nach dem Neustart von llama-swap.", HintKind.Info);
        await RestartSwapAsync();   // auch ohne neue: gelöschte Presets werden ausgeblendet
    }

    /// <summary>ComfyUI vorhanden? Sonst Installation anbieten. true = vorhanden.</summary>
    public async Task<bool> EnsureComfyAsync()
    {
        if (Setup.ComfyPresent()) return true;
        if (await host.AskAsync("Local KI Manager", "ComfyUI ist nicht installiert (optional). Jetzt installieren?"))
            await UpdateAsync(Tool.ComfyUI);
        return false;
    }

    /// <summary>llama-swap mit frisch erzeugter Konfiguration neu starten (Bild-MCP folgt von selbst).</summary>
    public async Task RestartSwapAsync()
    {
        if (SwapClient.ProcessRunning())
        {
            await Swap.UnloadAsync();
            await Task.Delay(1500);
            SwapClient.Exit();
            for (int i = 0; i < 20 && SwapClient.ProcessRunning(); i++) await Task.Delay(250);   // wirklich beendet?
        }
        await StartSwapAsync();
        await host.RefreshDisplayAsync();
    }

    // ------------------------------------------------------------------ Status

    /// <summary>
    /// Alle Anzeigen neu erfassen. windowVisible: Statusfenster ist offen (dann auch GPU, Token-Werte, Modellliste).
    /// null = eine Abfrage läuft schon.
    /// </summary>
    public async Task<AppState?> RefreshAsync(bool windowVisible)
    {
        if (refreshing) return null;
        refreshing = true;
        try
        {
            var z = new AppState { KeyMissing = Swap.Key.Length == 0 };
            z.SwapRunning = await Swap.RunningAsync();
            z.SwapStarting = !z.SwapRunning && DateTime.Now < startingUntil;
            if (z.SwapRunning)
            {
                startingUntil = DateTime.MinValue;
                z.Models = await Swap.CurrentAsync() ?? new List<RunningModel>();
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

            RunningModel? cm = z.ComfyModel;
            z.ComfyLoaded = cm != null;
            comfy.Connect(cm is { Ready: true } ? ComfyUrl(cm) : null);
            if (cm is { Ready: true }) z.Comfy = await comfy.StateAsync();
            z.Mcp = McpStatus.Read();
            WriteComfyProgress(z);

            // Bild-MCP läuft zusammen mit llama-swap (Prozess, nicht /health: kurze Hänger sollen ihn nicht beenden).
            // Während eines ComfyUI-Updates pausiert er, weil pip sonst seine geladenen Pakete nicht ersetzen kann.
            // Ohne ComfyUI (optional) gibt es kein Python dafür und keine Bilder: dann bleibt er aus.
            // Linux: Den Bild-MCP gibt es dort noch nicht (eigener späterer Schritt) – ohne ComfyUI-MCP-Ordner bleibt er aus.
            z.ComfyMissing = !Setup.ComfyPresent();
            z.McpMissing = !OperatingSystem.IsWindows() && !Directory.Exists(Paths.Mcp);
            await ImageMcp.SyncAsync(SwapClient.ProcessRunning() && !z.ComfyMissing && !z.McpMissing && Updater.Running != Tool.ComfyUI);
            z.McpServiceRunning = ImageMcp.Running;
            z.McpServiceReady = ImageMcp.Ready;
            z.McpServiceError = ImageMcp.Error;
            z.Hidden = SwapClient.Hidden;

            (z.RamUsedGb, z.RamTotalGb) = SystemInfo.Ram();
            z.CpuPercent = SystemInfo.Cpu();
            if (windowVisible)
            {
                z.Gpu = await SystemInfo.GpuAsync();
                z.GpuMissing = SystemInfo.NvidiaMissing;
                if (z.SwapRunning && DateTime.Now >= nextToken)
                {
                    // llama.cpp-Modelle: Werte der letzten Anfrage aus llama-swap (Strata liefert sie dort nicht)
                    if (await Swap.LastTokensAsync() is TokenInfo t && !strataModels.Contains(t.Model)
                        && (t.Output > 0 || t.TokensPerSec >= 0) && t.ToTime is DateTime time)
                    {
                        var updated = new TextLast(modelNames.GetValueOrDefault(t.Model, t.Model), t.Input, t.Input, 0,
                            t.PromptPerSec >= 0 ? t.PromptPerSec : (double?)null, null, t.Output,
                            t.TokensPerSec >= 0 ? t.TokensPerSec : (double?)null, null, time);
                        if (lastText == null || updated.End > lastText.End.AddSeconds(2)) lastText = updated;
                    }
                    nextToken = DateTime.Now.AddSeconds(5);
                }
                z.TokenUnavailable = !Swap.TokenAvailable;
                if (z.SwapRunning && DateTime.Now >= nextModelList)
                {
                    z.ModelList = await Swap.ModelsAsync();
                    if (z.ModelList != null) nextModelList = DateTime.Now.AddSeconds(30);
                }
            }

            // Versionen: einmal 20 s nach dem Programmstart (und von Hand über das Menü bzw. nach einem Update)
            z.Versions = Updater.Lines;
            z.VersionsChecked = Updater.CheckedAt;
            z.UpdateRunning = Updater.Running;
            z.UpdateText = Updater.ProgressInfo;
            bool due = Updater.CheckedAt == DateTime.MinValue && DateTime.Now - started > TimeSpan.FromSeconds(20);
            if (due && Updater.Running == null) _ = Updater.CheckAsync();

            z.TextLast = lastText;
            z.Led = z.DetermineLed();
            return z;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            return null;
        }
        finally
        {
            refreshing = false;
        }
    }

    /// <summary>
    /// ComfyUI-Fortschritt für den Bild-MCP (der ihn an den Chat weitergibt – auch übers Netz, wo ComfyUI selbst
    /// nicht erreichbar ist): ComfyUI-MCP/comfy_progress.json, bei Änderung sofort, sonst alle 4 s.
    /// </summary>
    private void WriteComfyProgress(AppState z)
    {
        try
        {
            if (!Directory.Exists(Paths.Mcp)) return;
            RunningModel? cm = z.ComfyModel;
            ComfyState? c = z.Comfy;
            var o = new JsonObject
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
            var t = Regex.Match(m.Cmd, @"--port\s+(\d+)");
            if (t.Success) return "http://127.0.0.1:" + t.Groups[1].Value;
        }
        return null;
    }

    // ------------------------------------------------------------------ Befehle

    public async Task StartSwapAsync()
    {
        if (SwapClient.ProcessRunning()) return;
        try
        {
            startingUntil = DateTime.Now.AddSeconds(60);
            // Läuft llama-swap nicht, gehört ein noch laufendes Strata zu keinem llama-swap mehr (z. B. nach
            // build.bat oder Absturz: Strata löst sich beim Start vom Job). Es belegt unsichtbar die Grafikkarte
            // und würde beim nächsten Laden per --restart ersetzt -> vorher sauber beenden.
            if (Setup.StrataPresent()) await Task.Run(() => Platform.StopStrata(30000));
            if (SwapClient.ProcessRunning()) return;
            if (!SwapClient.Launch())
            {
                host.Hint(File.Exists(Paths.SwapConfig) ? Path.GetFileName(SwapClient.Exe) + " nicht gefunden in " + Paths.SwapFolder
                                                        : "config.yaml fehlt: " + Paths.SwapConfig, HintKind.Error);
                return;
            }
            startingUntil = DateTime.Now.AddSeconds(30);
        }
        catch (Exception ex)
        {
            host.Hint("llama-swap startet nicht: " + ex.Message, HintKind.Error);
        }
    }

    public async Task UnloadAllAsync()
    {
        host.Hint("Entlade alle Modelle …", HintKind.Info);
        await Swap.UnloadAsync();
        host.Hint("Grafikkarte ist frei.", HintKind.Info);
        await host.RefreshDisplayAsync();
    }

    public async Task LoadModelAsync(string id)
    {
        host.Hint($"Lade {id} … (andere Modelle auf der GPU werden dafür beendet)", HintKind.Info);
        _ = host.RefreshDisplayAsync();
        string? error = await Swap.LoadAsync(id);
        host.Hint(error == null ? $"{id} ist geladen." : $"{id} konnte nicht geladen werden: {error}",
                  error == null ? HintKind.Info : HintKind.Error);
        await host.RefreshDisplayAsync();
    }

    public async Task UnloadModelAsync(string id)
    {
        string? error = await Swap.UnloadAsync(id);
        if (error != null) host.Hint($"{id} nicht entladen: {error}", HintKind.Error);
        await host.RefreshDisplayAsync();
    }

    public async Task CheckUpdatesAsync()
    {
        await Updater.CheckAsync();
        host.ShowStatus();
    }

    /// <summary>Werkzeug aktualisieren bzw. installieren – nach Rückfrage, Fortschritt im Statusfenster.</summary>
    public async Task UpdateAsync(Tool w)
    {
        VersionRow? v = Updater.Lines.FirstOrDefault(x => x.Tool == w);
        string name = Updater.GetName(w);
        bool updated = !Updater.Exists(w);
        if (!Updater.Installable(w))
        {
            await host.MessageAsync("Local KI Manager", Updater.Description(w), HintKind.Info);
            return;
        }
        string swapExe = Path.GetFileName(SwapClient.Exe);
        string text = updated
            ? $"{name} {v?.IsNew ?? ""} installieren?\n\n{Updater.Description(w)}"
              + (w is Tool.ComfyUI or Tool.Strata ? "\n\nllama-swap wird danach neu gestartet." : "")
            : $"{name} von {v?.Installed ?? "?"} auf {v?.IsNew ?? "die neueste Version"} aktualisieren?\n\n"
              + (w == Tool.ComfyUI ? "ComfyUI wird dafür entladen."
                 : w == Tool.Strata ? "Strata wird dafür beendet."
                 : w == Tool.Ffmpeg ? "Die alte Version bleibt als ffmpeg_alt erhalten."
                 : "Alle Modelle werden entladen und llama-swap kurz beendet.")
              + (w == Tool.LlamaCpp ? "\nDie alte Version bleibt als llama.cpp_alt erhalten." : "")
              + (w == Tool.LlamaSwap ? $"\nDie alte Version bleibt als {swapExe}.alt erhalten." : "");
        if (!await host.AskAsync(updated ? "Local KI Manager – Installation" : "Local KI Manager – Update", text))
            return;
        if (updated && !Updater.Required(w))   // ab jetzt gewollt: wieder im Startdialog anbieten
        {
            HashSet<string> list = Setup.DontAsk;
            if (list.Remove(w.ToString())) Setup.DontAsk = list;
        }
        host.Hint($"{name} wird {(updated ? "installiert" : "aktualisiert")} … (Fortschritt im Statusfenster)", HintKind.Info);
        host.ShowStatus();
        string? error = await Updater.RefreshAsync(w, Swap);
        if (w is Tool.LlamaSwap or Tool.LlamaCpp || (updated && w is Tool.ComfyUI or Tool.Strata))
            startingUntil = DateTime.Now.AddSeconds(30);
        if (error == null)
            host.Hint($"{name} ist {(updated ? "installiert" : "aktualisiert")}."
                      + (updated && w == Tool.Strata ? " Modell einrichten: docs/install.de.md, Schritt 4." : ""), HintKind.Info);
        else
            await host.MessageAsync("Local KI Manager", $"{name}: {(updated ? "Die Installation" : "Das Update")} hat nicht geklappt.\n\n{error}",
                                    HintKind.Error);
        await Updater.CheckAsync();
        await host.RefreshDisplayAsync();
    }

    /// <summary>KI stoppen, Programm bleibt offen.</summary>
    public async Task ExitAllAsync()
    {
        if (SwapClient.ProcessRunning()) await Swap.UnloadAsync();
        await Task.Delay(1500);   // Modelle sauber beenden lassen, bevor llama-swap geht
        SwapClient.Exit();
        ImageMcp.Stop();
        host.Hint("llama-swap, Bild-MCP und alle Modelle beendet.", HintKind.Info);
        await host.RefreshDisplayAsync();
    }

    public void RestartImageMcp()
    {
        ImageMcp.Restart();
        host.Hint(SwapClient.ProcessRunning() ? "Bild-MCP wird neu gestartet …" : "Bild-MCP startet, sobald llama-swap läuft.",
                  HintKind.Info);
        _ = host.RefreshDisplayAsync();
    }

    /// <summary>
    /// Adresse mit dem API-Key als Anmeldung (Basic: Benutzer egal, Passwort = Key), damit der Browser nicht fragt.
    /// llama-swap nimmt den Key so an; der Browser merkt sich die Anmeldung für 127.0.0.1:9292 bis zum Schließen.
    /// </summary>
    public string WithKey(string path)
    {
        if (Swap.Key.Length == 0) return SwapClient.Base + path;
        return $"http://lokalki:{Uri.EscapeDataString(Swap.Key)}@127.0.0.1:{SwapClient.Port}{path}";
    }

    /// <summary>Beim Beenden des Programms: alle Modelle entladen, llama-swap, Strata und Bild-MCP stoppen.</summary>
    public async Task ShutdownAsync()
    {
        try
        {
            if (SwapClient.ProcessRunning())
            {
                await Swap.UnloadAsync();
                await Task.Delay(1500);
                SwapClient.Exit();
            }
            else if (Setup.StrataPresent())
                await Task.Run(() => Platform.StopStrata(20000));
            ImageMcp.Stop();
        }
        catch { }
    }

    /// <summary>System fährt herunter oder meldet ab: schnell alles stoppen.</summary>
    public void SessionEnding()
    {
        try
        {
            SwapClient.Exit();
            ImageMcp.Stop();
            if (Setup.StrataPresent()) Platform.StopStrata(5000);
        }
        catch { }
    }

    public void Dispose()
    {
        comfy.Dispose();
        ImageMcp.Dispose();
        Swap.Dispose();
        textMonitor.Dispose();
        Updater.Dispose();
    }
}
