using System.Diagnostics;

namespace LokalKI.Tray;

/// <summary>Tray-Icon mit LED, Menü und Statusfenster.</summary>
internal sealed class TrayApp : ApplicationContext
{
    private readonly NotifyIcon tray;
    private readonly ContextMenuStrip menue;
    private readonly ToolStripMenuItem autostartPunkt;
    private readonly System.Windows.Forms.Timer takt;
    private readonly SwapClient swap = new();
    private readonly BildMcp bildMcp;
    private readonly ComfyMonitor comfy = new();
    private readonly Updater updater = new();
    private readonly Icon basis;
    private readonly Dictionary<Led, Icon> ledIcons = new();
    private readonly SynchronizationContext ui;
    private readonly RegisteredWaitHandle warteAufZeigen;

    private StatusFenster? fenster;
    private bool aktualisiertGerade;
    private Led? aktuelleLed;
    private DateTime startetBis = DateTime.MinValue;
    private DateTime naechsteToken = DateTime.MinValue;
    private readonly TextMonitor textMonitor = new();
    private TextLetzte? letzteText;
    private bool textLief;
    private readonly Dictionary<string, string> modellNamen = new();      // ID -> Anzeigename
    private readonly HashSet<string> strataModelle = new();               // deren Werte kommen direkt von Strata
    private readonly DateTime gestartet = DateTime.Now;
    private DateTime naechsteModellliste = DateTime.MinValue;

    public TrayApp(EventWaitHandle zeigen, string? neuerKey = null)
    {
        Autostart.Umziehen();
        bildMcp = new BildMcp(swap.Key);
        basis = Icons.Basis();
        foreach (Led l in Enum.GetValues<Led>())
            ledIcons[l] = Icons.MitLed(basis, Farben.Von(l));

        menue = new ContextMenuStrip { Renderer = new DunklesMenue(), ShowImageMargin = true, BackColor = Farben.Flaeche, ForeColor = Farben.Text };
        // Das erste Steuerelement richtet den UI-SynchronizationContext ein.
        ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

        ToolStripMenuItem status = Punkt("Statusfenster öffnen", (_, _) => FensterZeigen());
        status.Font = new Font(menue.Font, FontStyle.Bold);
        menue.Items.Add(status);
        menue.Items.Add(Punkt("Chat öffnen", (_, _) => ChatOeffnen()));
        menue.Items.Add(Punkt("Translate öffnen", (_, _) => TranslateOeffnen()));
        menue.Items.Add(new ToolStripSeparator());
        menue.Items.Add(Punkt("Oberfläche öffnen (/ui)", (_, _) => Oeffnen(MitKey("/ui/"))));
        menue.Items.Add(Punkt("ComfyUI öffnen", (_, _) => Oeffnen(MitKey("/comfyui/"))));
        menue.Items.Add(new ToolStripSeparator());
        menue.Items.Add(Punkt("Alle Modelle entladen (GPU frei)", async (_, _) => await EntladenAsync()));
        menue.Items.Add(Punkt("llama-swap starten", (_, _) => SwapStarten()));
        menue.Items.Add(Punkt("Bild-MCP neu starten", (_, _) => BildMcpNeuStarten()));
        menue.Items.Add(Punkt("KI stoppen (Programm bleibt offen)", async (_, _) => await AllesBeendenAsync()));
        menue.Items.Add(new ToolStripSeparator());
        menue.Items.Add(Punkt("Nach Updates suchen", async (_, _) => { await updater.PruefenAsync(); FensterZeigen(); }));
        menue.Items.Add(Punkt("Strata-Modelle verwalten …", async (_, _) => await StrataVerwaltenAsync()));
        menue.Items.Add(Punkt("llama.cpp-Modelle verwalten …", (_, _) => LlamaModelleVerwalten()));
        menue.Items.Add(Punkt("Bilder & Rezepte verwalten …", async (_, _) => await BilderVerwaltenAsync()));
        menue.Items.Add(Punkt("Zugangsschlüssel (Civitai, Hugging Face) …", (_, _) => ZugaengeOeffnen()));
        menue.Items.Add(Punkt("API-Key in die Zwischenablage", (_, _) => KeyKopieren()));
        menue.Items.Add(Punkt("Verknüpfung auf den Desktop", (_, _) => Desktop()));
        autostartPunkt = Punkt("Mit Windows starten", (_, _) => AutostartUmschalten());
        autostartPunkt.Checked = Autostart.Aktiv;
        menue.Items.Add(autostartPunkt);
        menue.Items.Add(new ToolStripSeparator());
        menue.Items.Add(Punkt("Beenden (KI wird gestoppt)", async (_, _) => await BeendenAsync()));
        menue.Opening += (_, _) => autostartPunkt.Checked = Autostart.Aktiv;

        tray = new NotifyIcon
        {
            Icon = ledIcons[Led.Rot],
            Text = "Local KI Manager",
            ContextMenuStrip = menue,
            Visible = true,
        };
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) FensterUmschalten(); };

        // Zweiter Programmstart -> Statusfenster der laufenden Instanz zeigen
        warteAufZeigen = ThreadPool.RegisterWaitForSingleObject(zeigen,
            (_, _) => ui.Post(_ => FensterZeigen(), null), null, Timeout.Infinite, false);

        takt = new System.Windows.Forms.Timer { Interval = 1500 };
        takt.Tick += async (_, _) => await AktualisierenAsync();
        takt.Start();

        Microsoft.Win32.SystemEvents.SessionEnding += SitzungEndet;

        // Eigene ComfyUI-Knoten verknüpfen (auch nach Verschieben/Kopieren des LokalKI-Ordners)
        _ = Task.Run(Knoten.Pruefen).ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully && t.Result.Count > 0) ui.Post(_ => Hinweis(string.Join("\n", t.Result), ToolTipIcon.Warning), null);
        }, TaskScheduler.Default);

        // Fehlende Teile anbieten, dann llama-swap starten (erst nach dem Aufbau der Nachrichtenschleife)
        ui.Post(_ => StartAblauf(neuerKey), null);
        _ = AktualisierenAsync();
    }

    /// <summary>Beim Start: neuen Key zeigen, fehlende Teile anbieten, neue Strata-Presets übernehmen, llama-swap starten.</summary>
    private async void StartAblauf(string? neuerKey)
    {
        if (neuerKey != null)
        {
            try { Clipboard.SetText(neuerKey); } catch { }
            MessageBox.Show("Für den Zugriff auf die lokale KI wurde ein API-Key erzeugt und als Benutzer-Umgebungsvariable " +
                            "LLAMA_SWAP_KEY gesetzt:\n\n" + neuerKey + "\n\nEr ist in der Zwischenablage. Andere Rechner (z. B. das Notebook) " +
                            "brauchen denselben Key. Laufende Programme wie VS Code sehen ihn erst nach einem Neustart.",
                            "Local KI Manager – API-Key", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        HashSet<string> nichtFragen = Einrichtung.NichtFragen;
        List<Werkzeug> fehlend = Updater.Alle.Where(w => !Updater.Vorhanden(w)).ToList();
        if (fehlend.Any(Updater.Pflicht) || fehlend.Any(w => !nichtFragen.Contains(w.ToString())))
        {
            using var dialog = new EinrichtungsDialog(updater, swap, fehlend, basis);
            dialog.ShowDialog();   // installierte Teile prüft der Updater danach selbst neu
        }

        // In Strata (Launcher oder App) neu angelegte Presets gleich als Modell übernehmen
        bool lief = SwapClient.ProzessLaeuft();
        List<string> neu = await StrataAbgleichenAsync();
        if (neu.Count > 0 && lief) await SwapNeuStartenAsync();
        if (!SwapClient.ProzessLaeuft()) SwapStarten();
    }

    private async Task<List<string>> StrataAbgleichenAsync()
    {
        try
        {
            List<StrataPreset>? presets = await Strata.LesenAsync();
            List<string> neu = presets == null ? new() : Strata.Uebernehmen(presets);
            if (neu.Count > 0)
                Hinweis("Neue Strata-Modelle übernommen: " + string.Join(", ", neu), ToolTipIcon.Info);
            return neu;
        }
        catch (Exception ex)
        {
            Hinweis("Strata-Presets nicht übernommen: " + ex.Message, ToolTipIcon.Warning);
            return new();
        }
    }

    /// <summary>
    /// Strata-Launcher öffnen: dort ein Modell einrichten (inkl. Download) und als Preset speichern.
    /// Vorher wird die Grafikkarte frei gemacht, danach werden neue Presets übernommen und llama-swap neu gestartet.
    /// </summary>
    private async Task StrataVerwaltenAsync()
    {
        if (!Einrichtung.StrataDa())
        {
            if (MessageBox.Show("Strata ist nicht installiert (optional). Jetzt installieren?", "Local KI Manager",
                                MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                await UpdateAsync(Werkzeug.Strata);
            return;
        }
        if (MessageBox.Show("Der Strata-Launcher öffnet sich in einem Konsolenfenster.\n\n" +
                            "• Neues Modell: „von vorne einrichten“ wählen, Modell aussuchen (lädt es herunter) und am Ende als Preset speichern.\n" +
                            "• Vorhandene Presets lassen sich dort auch ändern oder löschen.\n\n" +
                            "Vorher werden alle Modelle entladen (Grafikkarte frei). Nach dem Schließen des Fensters übernimmt der Manager " +
                            "neue Presets automatisch als Modell und startet llama-swap neu.",
                            "Local KI Manager – Strata-Modelle", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK)
            return;

        Hinweis("Entlade alle Modelle und öffne den Strata-Launcher …", ToolTipIcon.Info);
        if (SwapClient.ProzessLaeuft()) await swap.EntladenAsync();
        try { await Strata.LauncherAsync(); }
        catch (Exception ex) { Hinweis(ex.Message, ToolTipIcon.Error); return; }
        // Was der Launcher selbst gestartet hat, beenden – sonst belegt es die Grafikkarte neben llama-swap
        await Task.Run(() => SwapClient.Ausfuehren("cmd.exe", "/c strata launch --stop", 30000));

        List<string> neu = await StrataAbgleichenAsync();
        if (neu.Count == 0) Hinweis("Keine neuen Strata-Presets. Geänderte oder gelöschte Presets gelten nach dem Neustart von llama-swap.", ToolTipIcon.Info);
        await SwapNeuStartenAsync();   // auch ohne neue: gelöschte Presets werden ausgeblendet
    }

    private LlamaManagerFenster? llamaFenster;

    /// <summary>
    /// llama.cpp-Modelle verwalten (hinzufügen, einstellen, VRAM, entfernen – auch Strata-Einträge). Das Fenster startet
    /// llama-swap nach jeder Änderung selbst neu; es bleibt offen, ohne das Tray-Menü zu blockieren.
    /// </summary>
    private void LlamaModelleVerwalten()
    {
        if (!File.Exists(Pfade.SwapConfig)) { Hinweis("config.yaml fehlt: " + Pfade.SwapConfig, ToolTipIcon.Error); return; }
        if (llamaFenster is { IsDisposed: false })
        {
            if (llamaFenster.WindowState == FormWindowState.Minimized) llamaFenster.WindowState = FormWindowState.Normal;
            llamaFenster.Activate();
            return;
        }
        llamaFenster = new LlamaManagerFenster(basis, swap, SwapNeuStartenAsync);
        llamaFenster.FormClosed += (_, _) => { llamaFenster = null; _ = AktualisierenAsync(); };
        llamaFenster.Show();
    }

    /// <summary>Local KI Chat starten (liegt neben dem Manager; bauen mit Chat\build.bat).</summary>
    private void ChatOeffnen()
    {
        string exe = Path.Combine(Pfade.Root, "Local_KI_Chat.exe");
        if (!File.Exists(exe)) { Hinweis("Local_KI_Chat.exe fehlt – bauen mit Chat\\build.bat oder aus dem Release.", ToolTipIcon.Warning); return; }
        try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Pfade.Root }); }
        catch (Exception ex) { Hinweis("Chat startet nicht: " + ex.Message, ToolTipIcon.Error); }
    }

    /// <summary>
    /// Local KI Translate starten (liegt neben dem Manager; bauen mit Translate\build.bat).
    /// Läuft er schon im Tray, holt der zweite Start nur sein Fenster nach vorn.
    /// </summary>
    private void TranslateOeffnen()
    {
        string exe = Path.Combine(Pfade.Root, "Local_KI_Translate.exe");
        if (!File.Exists(exe)) { Hinweis("Local_KI_Translate.exe fehlt – bauen mit Translate\\build.bat oder aus dem Release.", ToolTipIcon.Warning); return; }
        try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Pfade.Root }); }
        catch (Exception ex) { Hinweis("Translate startet nicht: " + ex.Message, ToolTipIcon.Error); }
    }

    private BilderFenster? bilderFenster;

    /// <summary>
    /// Bilder &amp; Rezepte (ComfyUI): Rezepte ein-/ausschalten und einstellen, Modelldateien laden/prüfen/löschen, Figuren (LoRAs).
    /// Das Fenster startet den Bild-MCP nach Änderungen selbst neu und blockiert das Tray-Menü nicht.
    /// </summary>
    private async Task BilderVerwaltenAsync()
    {
        if (!Einrichtung.ComfyDa())
        {
            if (MessageBox.Show("ComfyUI ist nicht installiert (optional). Jetzt installieren?", "Local KI Manager",
                                MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                await UpdateAsync(Werkzeug.ComfyUI);
            return;
        }
        if (bilderFenster is { IsDisposed: false })
        {
            if (bilderFenster.WindowState == FormWindowState.Minimized) bilderFenster.WindowState = FormWindowState.Normal;
            bilderFenster.Activate();
            return;
        }
        bilderFenster = new BilderFenster(basis, () => bildMcp.NeuStarten());
        bilderFenster.FormClosed += (_, _) => { bilderFenster = null; _ = AktualisierenAsync(); };
        bilderFenster.Show();
    }

    /// <summary>llama-swap mit frisch erzeugter Konfiguration neu starten (Bild-MCP folgt von selbst).</summary>
    private async Task SwapNeuStartenAsync()
    {
        if (SwapClient.ProzessLaeuft())
        {
            await swap.EntladenAsync();
            await Task.Delay(1500);
            SwapClient.Beenden();
            for (int i = 0; i < 20 && SwapClient.ProzessLaeuft(); i++) await Task.Delay(250);   // wirklich beendet?
        }
        SwapStarten();
        await AktualisierenAsync();
    }

    private ToolStripMenuItem Punkt(string text, EventHandler klick)
    {
        var p = new ToolStripMenuItem(text) { ForeColor = Farben.Text };
        p.Click += klick;
        return p;
    }

    // ------------------------------------------------------------------ Status

    private async Task AktualisierenAsync()
    {
        if (aktualisiertGerade) return;
        aktualisiertGerade = true;
        try
        {
            var z = new Zustand { KeyFehlt = swap.Key.Length == 0 };
            z.SwapLaeuft = await swap.LaeuftAsync();
            z.SwapStartet = !z.SwapLaeuft && DateTime.Now < startetBis;
            if (z.SwapLaeuft)
            {
                startetBis = DateTime.MinValue;
                z.Modelle = await swap.LaufendAsync() ?? new List<LaufendesModell>();
                foreach (LaufendesModell m in z.Modelle)
                {
                    modellNamen[m.Id] = m.Anzeigename;
                    if ((m.Cmd ?? "").Contains("strata", StringComparison.OrdinalIgnoreCase)) strataModelle.Add(m.Id);
                }

                // Textmodelle live: was läuft gerade, Token/s, letzte Anfrage
                (TextLive? live, TextLetzte? letzte) = await textMonitor.AbfragenAsync(z.Modelle);
                z.TextLive = live;
                if (letzte != null && (letzteText == null || letzte.Ende > letzteText.Ende)) letzteText = letzte;
                if (textLief && live == null) naechsteToken = DateTime.MinValue;   // gerade fertig: Werte gleich holen
                textLief = live != null;
            }
            int takte = z.TextLive != null ? 1000 : 1500;    // während einer Antwort schneller aktualisieren
            if (takt.Interval != takte) takt.Interval = takte;

            LaufendesModell? cm = z.ComfyModell;
            z.ComfyGeladen = cm != null;
            comfy.Verbinden(cm is { Bereit: true } ? ComfyAdresse(cm) : null);
            if (cm is { Bereit: true }) z.Comfy = await comfy.StandAsync();
            z.Mcp = McpStatus.Lesen();
            ComfyFortschrittSchreiben(z);

            // Bild-MCP läuft zusammen mit llama-swap (Prozess, nicht /health: kurze Hänger sollen ihn nicht beenden).
            // Während eines ComfyUI-Updates pausiert er, weil pip sonst seine geladenen Pakete nicht ersetzen kann.
            // Ohne ComfyUI (optional) gibt es kein Python dafür und keine Bilder: dann bleibt er aus.
            z.ComfyFehlt = !Einrichtung.ComfyDa();
            await bildMcp.AbgleichenAsync(SwapClient.ProzessLaeuft() && !z.ComfyFehlt && updater.Laeuft != Werkzeug.ComfyUI);
            z.McpDienstLaeuft = bildMcp.Laeuft;
            z.McpDienstBereit = bildMcp.Bereit;
            z.McpDienstFehler = bildMcp.Fehler;
            z.Ausgeblendet = SwapClient.Ausgeblendet;

            bool sichtbar = fenster is { Visible: true };
            (z.RamBelegtGb, z.RamGesamtGb) = SystemInfo.Ram();
            z.CpuProzent = SystemInfo.Cpu();
            if (sichtbar)
            {
                z.Gpu = await SystemInfo.GpuAsync();
                z.GpuFehlt = SystemInfo.NvidiaFehlt;
                if (z.SwapLaeuft && DateTime.Now >= naechsteToken)
                {
                    // llama.cpp-Modelle: Werte der letzten Anfrage aus llama-swap (Strata liefert sie dort nicht)
                    if (await swap.LetzteTokenAsync() is TokenInfo t && !strataModelle.Contains(t.Modell)
                        && (t.Ausgabe > 0 || t.TokensProSek >= 0) && t.Zeit is DateTime zeit)
                    {
                        var neu = new TextLetzte(modellNamen.GetValueOrDefault(t.Modell, t.Modell), t.Eingabe, t.Eingabe, 0,
                            t.PromptProSek >= 0 ? t.PromptProSek : (double?)null, null, t.Ausgabe,
                            t.TokensProSek >= 0 ? t.TokensProSek : (double?)null, null, zeit);
                        if (letzteText == null || neu.Ende > letzteText.Ende.AddSeconds(2)) letzteText = neu;
                    }
                    naechsteToken = DateTime.Now.AddSeconds(5);
                }
                z.TokenNichtVerfuegbar = !swap.TokenVerfuegbar;
                if (z.SwapLaeuft && DateTime.Now >= naechsteModellliste)
                {
                    List<ModellEintrag>? liste = await swap.ModelleAsync();
                    if (liste != null && fenster is { IsDisposed: false })
                    {
                        fenster.SetzeModelle(liste);
                        naechsteModellliste = DateTime.Now.AddSeconds(30);
                    }
                }
            }

            // Versionen: einmal 20 s nach dem Programmstart (und von Hand über das Menü bzw. nach einem Update)
            z.Versionen = updater.Zeilen;
            z.VersionenGeprueft = updater.GeprueftAm;
            z.UpdateLaeuft = updater.Laeuft;
            z.UpdateText = updater.Fortschritt;
            bool faellig = updater.GeprueftAm == DateTime.MinValue && DateTime.Now - gestartet > TimeSpan.FromSeconds(20);
            if (faellig && updater.Laeuft == null) _ = updater.PruefenAsync();

            z.TextLetzte = letzteText;
            z.Led = z.BestimmeLed();
            if (aktuelleLed != z.Led)
            {
                tray.Icon = ledIcons[z.Led];
                aktuelleLed = z.Led;
            }
            tray.Text = z.Kurztext();
            if (sichtbar) fenster!.Anzeigen(z);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
        finally
        {
            aktualisiertGerade = false;
        }
    }

    private string? letzterFortschritt;
    private DateTime fortschrittGeschrieben = DateTime.MinValue;

    /// <summary>
    /// ComfyUI-Fortschritt für den Bild-MCP (der ihn an den Chat weitergibt – auch übers Netz, wo ComfyUI selbst
    /// nicht erreichbar ist): ComfyUI-MCP\comfy_fortschritt.json, bei Änderung sofort, sonst alle 4 s.
    /// </summary>
    private void ComfyFortschrittSchreiben(Zustand z)
    {
        try
        {
            if (!Directory.Exists(Pfade.Mcp)) return;
            LaufendesModell? cm = z.ComfyModell;
            ComfyStand? c = z.Comfy;
            var o = new System.Text.Json.Nodes.JsonObject
            {
                ["comfy"] = cm == null ? "aus" : cm.Bereit ? "bereit" : "lädt",
                ["rechnet"] = c?.Rechnet ?? false, ["schritt"] = c?.Schritt, ["max"] = c?.Max,
                ["durchgang"] = c?.Durchgang ?? 0, ["wartend"] = c?.Wartend ?? 0,
            };
            string inhalt = o.ToJsonString();
            if (inhalt == letzterFortschritt && DateTime.Now - fortschrittGeschrieben < TimeSpan.FromSeconds(4)) return;
            o["zeit"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
            string datei = Path.Combine(Pfade.Mcp, "comfy_fortschritt.json");
            File.WriteAllText(datei + ".tmp", o.ToJsonString());
            File.Move(datei + ".tmp", datei, true);
            letzterFortschritt = inhalt;
            fortschrittGeschrieben = DateTime.Now;
        }
        catch { }   // Datei kurz gesperrt: beim nächsten Takt
    }

    /// <summary>Eigener Port von ComfyUI (aus /running), damit die Abfragen nicht über llama-swap laufen.</summary>
    private static string? ComfyAdresse(LaufendesModell m)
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

    private void FensterUmschalten()
    {
        if (fenster is { Visible: true }) fenster.Hide();
        else FensterZeigen();
    }

    private void FensterZeigen()
    {
        if (fenster == null || fenster.IsDisposed)
        {
            fenster = new StatusFenster(menue, basis);
            fenster.LadenGeklickt += id => _ = ModellLadenAsync(id);
            fenster.ChatGeklickt += ChatOeffnen;
            fenster.TranslateGeklickt += TranslateOeffnen;
            fenster.ModelleGeklickt += LlamaModelleVerwalten;
            fenster.BilderGeklickt += async () => await BilderVerwaltenAsync();
            fenster.EntladenGeklickt += id => _ = ModellEntladenAsync(id);
            fenster.UpdateGeklickt += w => _ = UpdateAsync(w);
            naechsteModellliste = DateTime.MinValue;
        }
        if (!fenster.Visible)
        {
            fenster.PositionUntenRechts();
            fenster.Show();
        }
        if (fenster.WindowState == FormWindowState.Minimized) fenster.WindowState = FormWindowState.Normal;
        fenster.Activate();
        naechsteToken = DateTime.MinValue;
        _ = AktualisierenAsync();
    }

    // ------------------------------------------------------------------ Befehle

    private async void SwapStarten()
    {
        if (SwapClient.ProzessLaeuft()) return;
        try
        {
            startetBis = DateTime.Now.AddSeconds(60);
            // Läuft llama-swap nicht, gehört ein noch laufendes Strata zu keinem llama-swap mehr (z. B. nach
            // Bauen.bat oder Absturz: Strata löst sich beim Start vom Job). Es belegt unsichtbar die Grafikkarte
            // und würde beim nächsten Laden per --restart ersetzt -> vorher sauber beenden.
            await Task.Run(() => SwapClient.Ausfuehren("cmd.exe", "/c strata launch --stop", 30000));
            if (SwapClient.ProzessLaeuft()) return;
            if (!SwapClient.Starten())
            {
                Hinweis(File.Exists(Pfade.SwapConfig) ? "llama-swap.exe nicht gefunden in " + Pfade.SwapOrdner
                                                      : "config.yaml fehlt: " + Pfade.SwapConfig, ToolTipIcon.Error);
                return;
            }
            startetBis = DateTime.Now.AddSeconds(30);
        }
        catch (Exception ex)
        {
            Hinweis("llama-swap startet nicht: " + ex.Message, ToolTipIcon.Error);
        }
    }

    private async Task EntladenAsync()
    {
        Hinweis("Entlade alle Modelle …", ToolTipIcon.Info);
        await swap.EntladenAsync();
        Hinweis("Grafikkarte ist frei.", ToolTipIcon.Info);
        await AktualisierenAsync();
    }

    private async Task ModellLadenAsync(string id)
    {
        Hinweis($"Lade {id} … (andere Modelle auf der GPU werden dafür beendet)", ToolTipIcon.Info);
        _ = AktualisierenAsync();
        string? fehler = await swap.LadenAsync(id);
        Hinweis(fehler == null ? $"{id} ist geladen." : $"{id} konnte nicht geladen werden: {fehler}",
                fehler == null ? ToolTipIcon.Info : ToolTipIcon.Error);
        await AktualisierenAsync();
    }

    private async Task ModellEntladenAsync(string id)
    {
        string? fehler = await swap.EntladenAsync(id);
        if (fehler != null) Hinweis($"{id} nicht entladen: {fehler}", ToolTipIcon.Error);
        await AktualisierenAsync();
    }

    private async Task UpdateAsync(Werkzeug w)
    {
        VersionsZeile? v = updater.Zeilen.FirstOrDefault(x => x.Werkzeug == w);
        string name = updater.NameVon(w);
        bool neu = !Updater.Vorhanden(w);
        string text = neu
            ? $"{name} {v?.Neu ?? ""} installieren?\n\n{Updater.Beschreibung(w)}"
              + (w is Werkzeug.ComfyUI or Werkzeug.Strata ? "\n\nllama-swap wird danach neu gestartet." : "")
            : $"{name} von {v?.Installiert ?? "?"} auf {v?.Neu ?? "die neueste Version"} aktualisieren?\n\n"
              + (w == Werkzeug.ComfyUI ? "ComfyUI wird dafür entladen."
                 : w == Werkzeug.Strata ? "Strata wird dafür beendet."
                 : w == Werkzeug.Ffmpeg ? "Die alte Version bleibt als ffmpeg_alt erhalten."
                 : "Alle Modelle werden entladen und llama-swap kurz beendet.")
              + (w == Werkzeug.LlamaCpp ? "\nDie alte Version bleibt als llama.cpp_alt erhalten." : "")
              + (w == Werkzeug.LlamaSwap ? "\nDie alte Version bleibt als llama-swap.exe.alt erhalten." : "");
        if (MessageBox.Show(text, neu ? "Local KI Manager – Installation" : "Local KI Manager – Update",
                            MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        if (neu && !Updater.Pflicht(w))   // ab jetzt gewollt: wieder im Startdialog anbieten
        {
            HashSet<string> liste = Einrichtung.NichtFragen;
            if (liste.Remove(w.ToString())) Einrichtung.NichtFragen = liste;
        }
        Hinweis($"{name} wird {(neu ? "installiert" : "aktualisiert")} … (Fortschritt im Statusfenster)", ToolTipIcon.Info);
        FensterZeigen();
        string? fehler = await updater.AktualisierenAsync(w, swap);
        if (w is Werkzeug.LlamaSwap or Werkzeug.LlamaCpp || (neu && w is Werkzeug.ComfyUI or Werkzeug.Strata))
            startetBis = DateTime.Now.AddSeconds(30);
        if (fehler == null)
            Hinweis($"{name} ist {(neu ? "installiert" : "aktualisiert")}."
                    + (neu && w == Werkzeug.Strata ? " Modell einrichten: docs\\install.de.md, Schritt 4." : ""), ToolTipIcon.Info);
        else
            MessageBox.Show($"{name}: {(neu ? "Die Installation" : "Das Update")} hat nicht geklappt.\n\n{fehler}",
                            "Local KI Manager", MessageBoxButtons.OK, MessageBoxIcon.Error);
        await updater.PruefenAsync();
        await AktualisierenAsync();
    }

    private async Task AllesBeendenAsync()
    {
        if (SwapClient.ProzessLaeuft()) await swap.EntladenAsync();
        await Task.Delay(1500);   // Modelle sauber beenden lassen, bevor llama-swap geht
        SwapClient.Beenden();
        bildMcp.Stoppen();
        Hinweis("llama-swap, Bild-MCP und alle Modelle beendet.", ToolTipIcon.Info);
        await AktualisierenAsync();
    }

    private void BildMcpNeuStarten()
    {
        bildMcp.NeuStarten();
        Hinweis(SwapClient.ProzessLaeuft() ? "Bild-MCP wird neu gestartet …" : "Bild-MCP startet, sobald llama-swap läuft.",
                ToolTipIcon.Info);
        _ = AktualisierenAsync();
    }

    private ZugaengeDialog? zugaenge;

    private void ZugaengeOeffnen()
    {
        if (zugaenge is { IsDisposed: false }) { zugaenge.Activate(); return; }
        zugaenge = new ZugaengeDialog(basis, swap.Key);
        zugaenge.FormClosed += (_, _) => zugaenge = null;
        zugaenge.Show();
    }

    /// <summary>API-Key von llama-swap (LLAMA_SWAP_KEY) kopieren – für VS Code, den Chat auf dem Notebook usw.</summary>
    private void KeyKopieren()
    {
        if (swap.Key.Length == 0) { Hinweis("Es ist kein API-Key gesetzt.", ToolTipIcon.Warning); return; }
        try
        {
            Clipboard.SetText(swap.Key);
            Hinweis("API-Key in der Zwischenablage.", ToolTipIcon.Info);
        }
        catch (Exception ex) { Hinweis("Kopieren ging nicht: " + ex.Message, ToolTipIcon.Error); }
    }

    private void Desktop()
    {
        try
        {
            Autostart.DesktopVerknuepfung();
            Hinweis("Verknüpfung „Local KI Manager“ liegt auf dem Desktop.", ToolTipIcon.Info);
        }
        catch (Exception ex) { Hinweis("Verknüpfung nicht angelegt: " + ex.Message, ToolTipIcon.Error); }
    }

    private void AutostartUmschalten()
    {
        try
        {
            bool an = !Autostart.Aktiv;
            Autostart.Setzen(an);
            autostartPunkt.Checked = an;
            Hinweis(an ? "Local KI Manager startet jetzt mit Windows." : "Autostart ist aus.", ToolTipIcon.Info);
        }
        catch (Exception ex) { Hinweis("Autostart nicht geändert: " + ex.Message, ToolTipIcon.Error); }
    }

    /// <summary>
    /// Adresse mit dem API-Key als Anmeldung (Basic: Benutzer egal, Passwort = Key), damit der Browser nicht fragt.
    /// llama-swap nimmt den Key so an; der Browser merkt sich die Anmeldung für 127.0.0.1:9292 bis zum Schließen.
    /// </summary>
    private string MitKey(string pfad)
    {
        if (swap.Key.Length == 0) return SwapClient.Basis + pfad;
        return $"http://lokalki:{Uri.EscapeDataString(swap.Key)}@127.0.0.1:{SwapClient.Port}{pfad}";
    }

    private void Oeffnen(string ziel)
    {
        try { Process.Start(new ProcessStartInfo(ziel) { UseShellExecute = true }); }
        catch (Exception ex) { Hinweis("Öffnen fehlgeschlagen: " + ex.Message, ToolTipIcon.Error); }
    }

    private void Hinweis(string text, ToolTipIcon art) => tray.ShowBalloonTip(3000, "Local KI Manager", text, art);

    /// <summary>Programm beenden: vorher alle Modelle entladen und llama-swap stoppen.</summary>
    private async Task BeendenAsync()
    {
        takt.Stop();
        tray.Text = "Local KI Manager – wird beendet …";
        tray.Icon = ledIcons[Led.Gelb];
        fenster?.Hide();
        try
        {
            if (SwapClient.ProzessLaeuft())
            {
                await swap.EntladenAsync();
                await Task.Delay(1500);
                SwapClient.Beenden();
            }
            else
                await Task.Run(() => SwapClient.Ausfuehren("cmd.exe", "/c strata launch --stop", 20000));
            bildMcp.Stoppen();
        }
        catch { }
        Beenden();
    }

    /// <summary>Windows faehrt herunter oder meldet ab: schnell alles stoppen.</summary>
    private void SitzungEndet(object? sender, Microsoft.Win32.SessionEndingEventArgs e)
    {
        try
        {
            SwapClient.Beenden();
            bildMcp.Stoppen();
            SwapClient.Ausfuehren("cmd.exe", "/c strata launch --stop", 5000);
        }
        catch { }
    }

    private void Beenden()
    {
        Microsoft.Win32.SystemEvents.SessionEnding -= SitzungEndet;
        takt.Stop();
        warteAufZeigen.Unregister(null);
        comfy.Dispose();
        bildMcp.Dispose();
        swap.Dispose();
        textMonitor.Dispose();
        updater.Dispose();
        tray.Visible = false;
        tray.Dispose();
        fenster?.Dispose();
        ExitThread();
    }
}
