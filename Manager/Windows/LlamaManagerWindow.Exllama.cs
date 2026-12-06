namespace Local_KI_Manager;

/// <summary>
/// Modellfenster, Teil 2: Reiter (llama.cpp | Strata | exllamav3), Hinweis bei fehlender Engine und alles zu exllamav3 –
/// Einstellungen eines EXL3-Modells, Speicher-Schätzung, Suche und Download von Hugging Face, Ordner übernehmen und löschen.
/// </summary>
internal sealed partial class LlamaManagerWindow
{
    /// <summary>Ordner in Data\Models\exl3, den noch kein Modell nutzt.</summary>
    private sealed class ExlFolderItem : Item { public string Folder = ""; public Exl3Config? Config; public long Weights; }

    private readonly ToolTip leftTips;
    private readonly FlowLayoutPanel exlArea;
    private TextBox xName = null!, xId = null!, xMore = null!;
    private ComboBox xContext = null!, xCache = null!, xVision = null!;
    private Label xContextHint = null!, xVisionHint = null!;
    private NumberBox xTtl = null!;
    private ExlSettings? xEdited;

    // Hugging Face im Reiter exllamav3
    private bool hfExl;
    private FlowLayoutPanel hfSettingsLine = null!;
    private Label hfVariantsHint = null!, hfDescription = null!;
    private Exl3Config? hfExlConfig;

    private bool IsExlCurrent => current is ExlFolderItem || current is ModelItem { IsExl: true };

    /// <summary>Schlüssel einer VRAM-Messung: der cmd-Inhalt (misst neu, sobald sich die Einstellungen ändern).</summary>
    private static string ExlKey(ExlSettings x) => string.Join(" ", x.CmdLines());

    /// <summary>config.json, Größe der Gewichte und Herkunft des gewählten EXL3-Eintrags.</summary>
    private (Exl3Config? Config, long Weights, string? Origin) CurrentExl => current switch
    {
        ModelItem m => (m.XConfig, m.XWeights, m.Origin),
        ExlFolderItem x => (x.Config, x.Weights, null),
        _ => (null, 0, null),
    };

    // ================================================================== Reiter

    private static bool EngineMissing(Engine e) => e switch
    {
        Engine.Llama => !Setup.LlamaCppPresent(),
        Engine.Strata => !Setup.StrataPresent(),
        _ => !Setup.TabbyPresent(),
    };

    private static Tool ToolOf(Engine e) => e switch { Engine.Llama => Tool.LlamaCpp, Engine.Strata => Tool.Strata, _ => Tool.ExLlama };

    /// <summary>Aktiven Reiter hervorheben und die beiden Knöpfe unter der Liste passend beschriften.</summary>
    private void SwitchTabLook()
    {
        for (int i = 0; i < tabs.Length; i++)
        {
            tabs[i].BackColor = i == (int)engine ? ThemeColors.AccentDark : ThemeColors.Surface;
            tabs[i].FlatAppearance.BorderColor = i == (int)engine ? ThemeColors.Accent : ThemeColors.Border;
        }
        (leftA.Text, leftB.Text) = engine switch
        {
            Engine.Llama => ("+ Hugging Face …", "+ GGUF-Datei …"),
            Engine.Strata => ("+ Strata-Launcher …", "Neu einlesen"),
            _ => ("+ Hugging Face …", "+ EXL3-Ordner …"),
        };
        leftTips.SetToolTip(leftA, engine switch
        {
            Engine.Llama => "GGUF-Modell auf Hugging Face suchen, ansehen und herunterladen",
            Engine.Strata => "Strata-Launcher öffnen: Modell einrichten (lädt es herunter) und als Preset speichern",
            _ => "EXL3-Modell auf Hugging Face suchen, ansehen und herunterladen",
        });
        leftTips.SetToolTip(leftB, engine switch
        {
            Engine.Llama => "Eine GGUF-Datei von der Platte wählen (wird nach Data\\Models verschoben)",
            Engine.Strata => "Die Strata-Presets neu lesen",
            _ => "Einen Ordner mit einem EXL3-Modell wählen (wird nach Data\\Models\\exl3 verschoben)",
        });
    }

    private async Task SwitchEngineAsync(Engine e)
    {
        if (e == engine) return;
        if (download != null) { HfReport("Erst den Download abwarten oder abbrechen.", ThemeColors.Yellow); return; }
        if (changed && detail.Visible && current is ModelItem &&
            MessageBox.Show(this, "Die Änderungen sind noch nicht gespeichert. Verwerfen?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        changed = false;
        hfCts?.Cancel();
        engine = e;
        SwitchTabLook();
        current = null;
        lastSelection = -1;
        switchingSelection = true;
        list.Items.Clear();
        switchingSelection = false;
        await LoadListAsync();
    }

    private async Task LeftAAsync()
    {
        if (engine == Engine.Strata) await OpenStrataAsync();
        else ShowHf();
    }

    private async Task LeftBAsync()
    {
        switch (engine)
        {
            case Engine.Llama: await ChooseFileAsync(); break;
            case Engine.Strata:
                await Strata.ReadAsync();
                await LoadListAsync();
                break;
            default: await ChooseExlFolderAsync(); break;
        }
    }

    /// <summary>Strata-Launcher (über den Manager: Grafikkarte frei machen, danach neue Presets übernehmen).</summary>
    private async Task OpenStrataAsync()
    {
        leftA.Enabled = missingButton.Enabled = false;
        clock.Stop();
        try { await manageStrata(); }
        finally
        {
            if (!IsDisposed) { leftA.Enabled = missingButton.Enabled = true; clock.Start(); }
        }
        MarkChanged = true;
        if (!IsDisposed && engine == Engine.Strata) await LoadListAsync();
    }

    /// <summary>Nichts gewählt: fehlt die Engine, deren Installation anbieten; sonst Hugging Face bzw. der Strata-Launcher.</summary>
    private void ShowEmpty()
    {
        if (EngineMissing(engine)) { ShowMissing(); return; }
        if (engine == Engine.Strata)
        {
            ShowNote("Noch keine Strata-Modelle",
                "Strata-Modelle richtet der Strata-Launcher ein: „von vorne einrichten“ wählen, ein Modell aussuchen (lädt es " +
                "herunter) und am Ende als Preset speichern. Der Manager übernimmt neue Presets danach automatisch als Modell.",
                "Strata-Launcher …");
            return;
        }
        ShowHf();
    }

    private void ShowMissing()
    {
        string text = engine switch
        {
            Engine.Llama => "llama.cpp führt GGUF-Modelle aus – ganz auf der Grafikkarte, gemischt oder nur auf dem Prozessor. " +
                            "Der Manager lädt den passenden Build (CUDA 13) von GitHub, ca. 600 MB.",
            Engine.Strata => "Strata führt schnelle Code- und Agent-Modelle aus und wird fest installiert (Konsolenfenster). " +
                             "Modelle richtet danach der Strata-Launcher ein.",
            _ => "exllamav3 führt EXL3-Modelle aus – sehr schnell, aber nur auf NVIDIA-Grafikkarten und ganz im Grafikspeicher " +
                 "(kein Auslagern auf den Prozessor). Der Manager installiert dafür TabbyAPI, den Server für exllamav3, mit eigener " +
                 "Python-Umgebung (PyTorch mit CUDA) über uv – im Konsolenfenster, einige Minuten, ca. 6 GB.",
        };
        if (list.Items.Count > 0) text += "\n\nEingetragene Modelle sind so lange ausgeblendet; links lassen sie sich trotzdem ansehen und einstellen.";
        if (engine == Engine.Exl) text += "\n\nEXL3-Modelle lassen sich auch vorher schon herunterladen („+ Hugging Face …“).";
        ShowNote($"{Updater.ToolName(ToolOf(engine))} ist nicht installiert (optional)", text, "Installieren …");
    }

    private void ShowNote(string heading, string text, string? button)
    {
        changed = false;
        detail.Visible = hf.Visible = false;
        missingTitle.Text = heading;
        missingText.Text = text;
        missingButton.Text = button ?? "";
        missingButton.Visible = button != null;
        missingPanel.Visible = true;
        AdjustWidths();
    }

    private async Task InstallEngineAsync()
    {
        if (!EngineMissing(engine))
        {
            if (engine == Engine.Strata) await OpenStrataAsync();
            return;
        }
        Engine tab = engine;
        missingButton.Enabled = false;
        clock.Stop();
        try { await install(ToolOf(tab)); }
        finally
        {
            if (!IsDisposed) { missingButton.Enabled = true; clock.Start(); }
        }
        MarkChanged = true;
        if (!IsDisposed && engine == tab) await LoadListAsync();
    }

    // ================================================================== Einstellungen (exllamav3)

    private FlowLayoutPanel BuildExlArea(ToolTip tips)
    {
        var table = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Margin = new Padding(0, S(2), 0, 0) };
        for (int c = 0; c < 2; c++) table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        int row = 0;
        void Row(string text, Control field, Control? hint = null)
        {
            var l = new Label { Text = text, AutoSize = true, ForeColor = ThemeColors.Dimmed, Anchor = AnchorStyles.Left, Margin = new Padding(0, S(3), S(14), S(3)) };
            Control cell = field;
            if (hint != null)
            {
                var z = new FlowLayoutPanel
                {
                    FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, Padding = Padding.Empty,
                    MinimumSize = new Size(0, field.Height),
                };
                field.Margin = new Padding(0);
                hint.Margin = new Padding(S(8), 0, 0, 0);
                hint.Anchor = AnchorStyles.Left;
                z.Controls.AddRange(new[] { field, hint });
                cell = z;
            }
            cell.Anchor = AnchorStyles.Left;
            cell.Margin = new Padding(0, S(3), 0, S(3));
            table.Controls.Add(l, 0, row);
            table.Controls.Add(cell, 1, row++);
        }

        xName = Input("Anzeigename", S(320));
        xId = Input("", S(240));
        xId.ReadOnly = true;
        xId.ForeColor = ThemeColors.Dimmed;
        var idCopy = FieldButton("Kopieren", xId);
        idCopy.Click += (_, _) => { if (xId.Text.Length > 0 && !xId.Text.StartsWith('(')) Clipboard.SetText(xId.Text); };
        tips.SetToolTip(xId, "Unter dieser ID sprechen VS Code, der Chat und andere Programme das Modell an (Feld „model“ der API). Der Name ist nur die Anzeige – Umbenennen ändert die ID nicht.");
        var place = new Label { Text = "Grafikkarte", AutoSize = true, ForeColor = ThemeColors.Text };
        var placeHint = Dimmed("exllamav3 kann nicht auf den Prozessor auslagern");
        xContext = new ThemedComboBox { DropDownStyle = ComboBoxStyle.DropDown, Width = S(100), BackColor = ThemeColors.Surface, ForeColor = ThemeColors.Text };
        xContextHint = Dimmed("");
        xCache = Dropdown(S(230), "FP16 (genau, groß)", "8 Bit (halb so groß, empfohlen)", "6 Bit", "4 Bit (klein, etwas ungenauer)");
        tips.SetToolTip(xCache, "KV-Cache von TabbyAPI (--cache-mode): Bits je Schlüssel und Wert. 8 Bit ist von FP16 kaum zu unterscheiden.");
        xVision = Dropdown(S(100), "aus", "an");
        xVisionHint = Dimmed("");
        tips.SetToolTip(xVision, "Bilder verstehen (--vision true) – nur, wenn das Modell einen Bild-Encoder hat; braucht etwas mehr Grafikspeicher");
        xTtl = Number(0, 10000);
        xMore = Input("z. B. --chunk-size 1024", S(320));
        tips.SetToolTip(xMore, "Weitere Schalter für TabbyAPI, z. B. --chunk-size 1024 (Übersicht: Tools\\TabbyAPI\\config_sample.yml)");

        Row("Name", xName);
        Row("ID (für die API)", xId, idCopy);
        Row("Läuft auf", place, placeHint);
        Row("Kontext (Token)", xContext, xContextHint);
        Row("KV-Cache", xCache);
        Row("Bildverständnis", xVision, xVisionHint);
        Row("Entladen nach", xTtl, Dimmed("Min. ohne Anfrage (0 = nie)"));
        Row("Weitere Parameter", xMore);

        foreach (Control c in new Control[] { xName, xMore, xContext }) c.TextChanged += (_, _) => ExlFormChanged();
        foreach (ComboBox c in new[] { xCache, xVision }) c.SelectedIndexChanged += (_, _) => ExlFormChanged();
        xTtl.ValueChanged += (_, _) => ExlFormChanged();

        var area = Column();
        area.Margin = new Padding(0, 0, S(28), 0);
        area.Controls.Add(Section("Einstellungen"));
        area.Controls.Add(table);
        area.Visible = false;
        return area;
    }

    /// <summary>EXL3-Modell bzw. -Ordner anzeigen (Teil von Display, läuft mit filling = true).</summary>
    private void DisplayExl(Item p)
    {
        edited = null;
        settingsArea.Visible = infoArea.Visible = tune.Visible = false;
        exlArea.Visible = vramArea.Visible = true;
        save.Visible = discard.Visible = true;
        Exl3Config? cfg;
        long weights;
        string? origin = null;
        if (p is ModelItem mp)
        {
            xEdited = mp.X!.Copy();
            cfg = mp.XConfig;
            weights = mp.XWeights;
            origin = mp.Origin;
            title.Text = mp.Name;
            xId.Text = mp.Model.Id;
            subtitle.Text = $"{mp.Model.Id}  ·  Data\\Models\\exl3\\{mp.X.Folder}" + (weights > 0 ? $"  ·  {Gb(weights)}" : "");
            ShowRunning(mp);
            save.Text = "Speichern";
            measure.Visible = true;
            remove.Text = "Entfernen …";
            changed = false;
        }
        else
        {
            var x = (ExlFolderItem)p;
            cfg = x.Config;
            weights = x.Weights;
            xEdited = ExLlama.Defaults(x.Folder, cfg, 32768);
            FitExl(xEdited, weights, cfg);
            title.Text = xEdited.Name;
            xId.Text = "(wird beim Eintragen vergeben: " + ConfigFile.FreeId(x.Folder, ConfigFile.ModelIds(File.ReadAllLines(Paths.SwapConfig))) + ")";
            subtitle.Text = $"Data\\Models\\exl3\\{x.Folder}  ·  {Gb(weights)}  ·  noch nicht in config.yaml";
            runningText.Text = "";
            save.Text = "Eintragen";
            measure.Visible = false;
            remove.Text = "Ordner löschen …";
            changed = true;
        }
        ShowExlCapabilities(cfg, xEdited, origin);
        FillExlForm(xEdited, cfg);
        save.Enabled = changed;
        discard.Enabled = false;
        if (origin != null) _ = LoadHfRowAsync(origin, p);
        ShowExlEstimate();
        CheckExlWarnings();
        AdjustWidths();
        ClearMarker(right);
    }

    private void FillExlForm(ExlSettings x, Exl3Config? cfg)
    {
        xName.Text = x.Name;
        xContext.Items.Clear();
        int max = cfg?.ContextTrained > 0 ? cfg.ContextTrained : int.MaxValue;
        foreach (int k in ContextSteps.Where(k => k * 1024 <= max)) xContext.Items.Add(k + "k");
        xContext.Text = x.Context % 1024 == 0 ? x.Context / 1024 + "k" : x.Context.ToString();
        xContextHint.Text = cfg?.ContextTrained > 0 ? $"trainiert: {cfg.ContextTrained / 1024}k" : "";
        // Eigene Kombination (z. B. 8,4) als fünfter Eintrag – bleibt, solange er gewählt ist
        while (xCache.Items.Count > 4) xCache.Items.RemoveAt(4);
        int ci = Array.IndexOf(ExLlama.CacheModes, x.CacheMode);
        if (ci < 0)
        {
            (int k, int v) = ExLlama.CacheBits(x.CacheMode);
            xCache.Items.Add($"K {k} / V {v} Bit (eigene)");
            xCache.SelectedIndex = 4;
        }
        else xCache.SelectedIndex = ci;
        xVision.SelectedIndex = x.Vision ? 1 : 0;
        xVisionHint.Text = cfg == null ? "" : cfg.Vision ? "das Modell kann Bilder" : "das Modell kann keine Bilder";
        xTtl.Value = Math.Clamp(x.Ttl / 60, 0, 10000);
        xMore.Text = string.Join(" ", x.More);
    }

    private void ExlFormChanged()
    {
        if (filling || xEdited == null) return;
        ExlSettings x = xEdited;
        x.Name = xName.Text.Trim();
        if (ReadContext(xContext.Text) is int k) x.Context = k;
        if (xCache.SelectedIndex is >= 0 and < 4) x.CacheMode = ExLlama.CacheModes[xCache.SelectedIndex];
        x.Vision = xVision.SelectedIndex == 1;
        x.Ttl = (int)xTtl.Value * 60;
        x.More = LlamaSettings.Words(xMore.Text);
        changed = true;
        save.Enabled = true;
        discard.Enabled = current is ModelItem;
        var (cfg, _, origin) = CurrentExl;
        ShowExlCapabilities(cfg, x, origin);
        ShowExlEstimate();
        CheckExlWarnings();
    }

    private void ShowExlCapabilities(Exl3Config? cfg, ExlSettings x, string? origin)
    {
        capabilities.Controls.Clear();
        capabilities.Controls.Add(Chip("Text", ThemeColors.Text));
        if (x.Vision && cfg?.Vision != false) capabilities.Controls.Add(Chip("Bild ✓", ThemeColors.Green, "Bildverständnis ist eingeschaltet (--vision true)"));
        else if (cfg?.Vision == true) capabilities.Controls.Add(Chip("Bild (aus)", ThemeColors.Yellow, "Das Modell kann Bilder – dafür „Bildverständnis“ einschalten"));
        else capabilities.Controls.Add(Chip("kein Bild", ThemeColors.Dimmed));
        capabilities.Controls.Add(Chip("EXL3 · nur GPU", ThemeColors.Blue, "exllamav3 über TabbyAPI – läuft ganz im Grafikspeicher"));
        if (cfg != null)
        {
            if (cfg.Bpw is double b) capabilities.Controls.Add(Chip($"{b:0.##} bpw", ThemeColors.Text, "Bits je Gewicht (Quantisierung)"));
            if (cfg.Architecture != null) capabilities.Controls.Add(Chip(cfg.Architecture, ThemeColors.Dimmed, "Architektur"));
            if (cfg.Layers > 0) capabilities.Controls.Add(Chip($"{cfg.Layers} Schichten", ThemeColors.Dimmed));
            if (cfg.AttentionLayers > 0 && cfg.AttentionLayers < cfg.Layers)
                capabilities.Controls.Add(Chip($"{cfg.AttentionLayers} mit KV-Cache", ThemeColors.Dimmed, "Hybrides Modell: nur diese Schichten brauchen KV-Cache"));
            if (cfg.ContextTrained > 0) capabilities.Controls.Add(Chip($"max. {cfg.ContextTrained / 1024}k Kontext", ThemeColors.Dimmed, "trainierte Kontextlänge"));
        }
        if (origin != null)
        {
            sourceLink.Text = "Hugging Face: " + origin;
            sourceLink.Tag = "https://huggingface.co/" + origin;
            sourceLink.Visible = true;
        }
    }

    private void ShowExlEstimate()
    {
        if (xEdited == null) return;
        ExlSettings x = xEdited;
        var (cfg, weights, _) = CurrentExl;
        long total = gpu is { VramTotalMb: > 0 } g ? (long)g.VramTotalMb << 20 : 0;
        VramMeasurements.Measurement? meas = current is ModelItem mp ? measurements.GetValueOrDefault(mp.Model.Id) : null;
        bool measFits = meas != null && meas.Cmd == ExlKey(x);
        if (weights <= 0)
        {
            bar.Set(null, total, measFits ? (long)(meas!.Gb * 1073741824) : null);
            vramText.Text = "Der Modellordner fehlt oder enthält keine Gewichte (safetensors) – keine Schätzung möglich.";
            fit.Visible = false;
            return;
        }
        Estimate s = ExLlama.Calculate(weights, cfg, x.Context, x.CacheMode);
        bar.Set(s, total, measFits ? (long)(meas!.Gb * 1073741824) : null);
        var t = new List<string>();
        (string rating, _) = Rating(s.Gpu);
        t.Add($"Grafikkarte ≈ {Gb(s.Gpu)}" + (rating.Length > 0 ? $" – {rating}" : ""));
        long budget = Budget;
        if (budget > 0 && cfg != null)
        {
            int maxK = ExLlama.MaxContext(weights, cfg, x.CacheMode, budget);
            t.Add(maxK == 0
                ? "Passt selbst mit kleinem Kontext nicht in die Grafikkarte – exllamav3 kann nicht auf den Prozessor auslagern. Eine kleinere Variante (weniger bpw) nehmen."
                : $"Mit diesem KV-Cache passt Kontext bis ca. {maxK / 1024}k" + (cfg.ContextTrained > 0 && maxK >= cfg.ContextTrained ? " (= Maximum des Modells)." : "."));
        }
        if (cfg == null) t.Add("config.json ist nicht lesbar – ohne KV-Cache geschätzt.");
        if (meas != null)
            t.Add($"Gemessen: {meas.Gb:0.0} GB am {meas.ToTime:dd.MM. HH:mm} (geladen in {meas.Seconds:0} s)" + (measFits ? "" : " – mit anderen Einstellungen"));
        t.Add("Schätzung aus den Gewichten und config.json (± 10 %), 0,8 GB bleiben für Windows frei.");
        vramText.Text = string.Join("\n", t);
        fit.Visible = budget > 0 && cfg != null && s.Gpu > budget;
    }

    private void CheckExlWarnings()
    {
        if (xEdited == null) return;
        var (cfg, _, _) = CurrentExl;
        var w = new List<string>();
        Color color = ThemeColors.Yellow;
        if (current is ModelItem { FileMissing: true, X: ExlSettings mx })
        {
            w.Add($"Der Modellordner fehlt: Data\\Models\\exl3\\{mx.Folder} (oder darin config.json) – das Modell ist in llama-swap ausgeblendet.");
            color = ThemeColors.Red;
        }
        if (!Setup.TabbyPresent())
            w.Add("exllamav3 ist nicht installiert – das Modell ist ausgeblendet, bis es installiert ist (Statusfenster → Versionen).");
        if (xEdited.Vision && cfg != null && !cfg.Vision)
            w.Add("Bildverständnis ist an, aber das Modell hat keinen Bild-Encoder (vision_config fehlt in config.json).");
        Warn(w.Count > 0 ? string.Join("\n", w) : null, color);
    }

    /// <summary>Passt das Modell nicht: Kontext verkleinern, notfalls KV-Cache auf 4 Bit – bei gleicher Variante.</summary>
    private void FitExl(ExlSettings e, long weights, Exl3Config? cfg)
    {
        long budget = Budget;
        if (budget <= 0 || cfg == null || weights <= 0) return;
        if (ExLlama.Calculate(weights, cfg, e.Context, e.CacheMode).Gpu <= budget) return;
        int max = ExLlama.MaxContext(weights, cfg, e.CacheMode, budget);
        if (max >= Math.Min(8192, e.Context)) { e.Context = max; return; }
        int max4 = ExLlama.MaxContext(weights, cfg, "4,4", budget);
        if (max4 > 0)
        {
            e.CacheMode = "4,4";
            e.Context = Math.Min(e.Context, max4);
        }
    }

    private void FitExl()
    {
        if (xEdited == null) return;
        var (cfg, weights, _) = CurrentExl;
        FitExl(xEdited, weights, cfg);
        filling = true;
        try { FillExlForm(xEdited, cfg); } finally { filling = false; }
        ExlFormChanged();
        bool fits = Budget > 0 && ExLlama.Calculate(weights, cfg, xEdited.Context, xEdited.CacheMode).Gpu <= Budget;
        Status(fits
            ? $"Kontext {xEdited.Context / 1024}k" + (xEdited.CacheMode == "4,4" ? ", KV-Cache 4 Bit" : "") + " – passt jetzt in die Grafikkarte."
            : "Passt auch mit kleinem Kontext nicht – eine kleinere Variante (weniger bpw) nehmen.", fits ? ThemeColors.Dimmed : ThemeColors.Red);
    }

    // ================================================================== Speichern, Entfernen, Ordner übernehmen

    private async Task SaveExlAsync()
    {
        if (xEdited == null || current == null) return;
        ExlSettings x = xEdited;
        if (x.Name.Length == 0) { Status("Bitte einen Namen angeben.", ThemeColors.Red); return; }
        if (ReadContext(xContext.Text) == null) { Status("Kontext bitte als Zahl angeben, z. B. 32k oder 32768.", ThemeColors.Red); return; }
        save.Enabled = false;
        try
        {
            string id;
            ExLlama.EnsureMacro();
            if (current is ModelItem mp)
            {
                id = mp.Model.Id;
                ConfigFile.ReplaceBlock(id, x.ApplyBlock(mp.Block!), null);
            }
            else id = ExLlama.AddEntry(x, null);
            changed = false;
            Status("Gespeichert – llama-swap startet neu …", ThemeColors.Yellow);
            await RestartAsync();
            await LoadListAsync(selectedId: id);
            Status("Gespeichert. llama-swap ist neu gestartet – „Laden & VRAM messen“ zeigt den echten Verbrauch.", ThemeColors.Green);
        }
        catch (Exception ex) { Status(ex.Message, ThemeColors.Red); save.Enabled = true; }
    }

    private async Task RemoveExlAsync()
    {
        if (current is ExlFolderItem f)
        {
            string path = Path.Combine(Paths.Exl3Models, f.Folder);
            if (MessageBox.Show(this, $"Ordner Data\\Models\\exl3\\{f.Folder} ({Gb(f.Weights)}) in den Papierkorb legen?", Text,
                                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            try { await Task.Run(() => ToRecycleBin(path)); }
            catch (Exception ex) { Status(ex.Message, ThemeColors.Red); return; }
            current = null;
            changed = false;
            await LoadListAsync();
            return;
        }
        if (current is not ModelItem { X: ExlSettings x } mp) return;
        ConfigFile.Model m = mp.Model;
        // Den Ordner nur anbieten, wenn kein anderes Modell ihn nutzt
        bool shared = ConfigFile.Models().Where(o => o.Id != m.Id && o.Kind == "exllamav3")
            .Any(o => ConfigFile.Block(o.Id) is List<string> b && string.Equals(ExLlama.Folder(string.Join("\n", b)), x.Folder, StringComparison.OrdinalIgnoreCase));
        bool offer = Directory.Exists(x.FolderPath) && !shared;
        DialogResult response = offer
            ? MessageBox.Show(this,
                $"„{mp.Name}“ ({m.Id}) aus config.yaml entfernen.\n\nAuch den Modellordner in den Papierkorb legen?\n  • Data\\Models\\exl3\\{x.Folder}" +
                (mp.XWeights > 0 ? $" ({Gb(mp.XWeights)})" : "") + "\n\nJa = Eintrag und Ordner   ·   Nein = nur den Eintrag",
                Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning)
            : MessageBox.Show(this, $"„{mp.Name}“ ({m.Id}) wirklich entfernen?", Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) == DialogResult.OK
                ? DialogResult.No : DialogResult.Cancel;
        if (response == DialogResult.Cancel) return;
        remove.Enabled = false;
        try
        {
            if (loaded.Contains(m.Id)) await swap.UnloadAsync(m.Id);
            ConfigFile.Remove(m.Id);
            VramMeasurements.Forget(m.Id);
            current = null;
            changed = false;
            Status("Entfernt – llama-swap startet neu …", ThemeColors.Yellow);
            await RestartAsync();   // TabbyAPI ist danach beendet: der Ordner ist nicht mehr gesperrt
            if (response == DialogResult.Yes) await Task.Run(() => ToRecycleBin(x.FolderPath));
            await LoadListAsync();
            Status($"„{m.Id}“ entfernt" + (response == DialogResult.Yes ? ", Ordner im Papierkorb." : "."), ThemeColors.Green);
        }
        catch (Exception ex) { Status(ex.Message, ThemeColors.Red); }
        finally { remove.Enabled = true; }
    }

    /// <summary>Ordner mit einem EXL3-Modell wählen und nach Data\Models\exl3 verschieben.</summary>
    private async Task ChooseExlFolderAsync()
    {
        using var d = new FolderBrowserDialog
        {
            Description = "Ordner mit einem EXL3-Modell wählen (config.json und .safetensors)",
            UseDescriptionForTitle = true,
            InitialDirectory = Directory.Exists(Paths.Downloads) ? Paths.Downloads : Paths.Root,
        };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        string source = d.SelectedPath.TrimEnd('\\');
        string name = Path.GetFileName(source);
        string config = Path.Combine(source, "config.json");
        if (!File.Exists(config) || Directory.GetFiles(source, "*.safetensors", SearchOption.AllDirectories).Length == 0)
        {
            MessageBox.Show(this, "Der Ordner enthält kein Modell: config.json und .safetensors-Dateien fehlen.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (!File.ReadAllText(config).Contains("exl3", StringComparison.OrdinalIgnoreCase)
            && MessageBox.Show(this, "In config.json steht nichts von EXL3 – das ist vermutlich kein exllamav3-Modell. Trotzdem übernehmen?", Text,
                               MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        if (!string.Equals(Path.GetDirectoryName(source), Paths.Exl3Models, StringComparison.OrdinalIgnoreCase))
        {
            string target = Path.Combine(Paths.Exl3Models, name);
            if (Directory.Exists(target)) { MessageBox.Show(this, $"In Data\\Models\\exl3 liegt schon ein Ordner {name}.", Text); return; }
            if (MessageBox.Show(this, $"{name} nach Data\\Models\\exl3 verschieben (dort sucht TabbyAPI die Modelle)?", Text,
                                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            Directory.CreateDirectory(Paths.Exl3Models);
            Status("verschiebe nach Data\\Models\\exl3 … (über Laufwerke hinweg dauert das)", ThemeColors.Yellow);
            try { await Task.Run(() => Microsoft.VisualBasic.FileIO.FileSystem.MoveDirectory(source, target)); }
            catch (Exception ex) { Status(ex.Message, ThemeColors.Red); return; }
        }
        await LoadListAsync(selectedFile: name);
    }

    // ================================================================== Hugging Face (EXL3)

    /// <summary>Suche umstellen: GGUF (llama.cpp) oder EXL3 (exllamav3). Beim Wechsel wird die alte Suche geleert.</summary>
    private void PrepareHf(bool exl)
    {
        if (hfExl != exl)
        {
            hfExl = exl;
            hfCts?.Cancel();
            hfResults.Items.Clear();
            hfVariants.Items.Clear();
            hfChips.Controls.Clear();
            hfTitle.Text = hfInfo.Text = "";
            hfLink.Visible = false;
            hfModel = null;
            hfHeader = null;
            hfExlConfig = null;
            HfReport("", ThemeColors.Dimmed);
            FillHfContext(0);
        }
        hfDescription.Text = exl
            ? "Nur Repos mit EXL3-Modellen (exllamav3, nur NVIDIA). Ohne Download: Varianten (bpw), Größe und ob sie in die Grafikkarte passen."
            : "Nur Repos mit GGUF-Dateien. Ohne Download: Fähigkeiten, Größe und ob es in die Grafikkarte passt.";
        hfSearch.PlaceholderText = exl
            ? "Suchbegriff (z. B. qwen3) oder Repo/Adresse (turboderp/Qwen3-8B-exl3)"
            : "Suchbegriff (z. B. qwen3 vl) oder Repo/Adresse (unsloth/Qwen3-8B-GGUF)";
        hfVariantsHint.Text = exl
            ? "mehr bpw = genauer, aber größer · 4 bpw ist meist ein guter Kompromiss"
            : "kleiner = weniger Speicher, etwas ungenauer · Q4_K_M ist meist ein guter Kompromiss";
        for (int i = 0; i < 4 && i < hfSettingsLine.Controls.Count; i++) hfSettingsLine.Controls[i].Visible = !exl;
        CheckHfButton();
    }

    private async Task ShowHfExlRepoAsync(HfModel selection)
    {
        hfCts?.Cancel();
        hfCts = new CancellationTokenSource();
        CancellationToken ct = hfCts.Token;
        hfModel = null;
        hfExlConfig = null;
        hfVariants.Items.Clear();
        hfChips.Controls.Clear();
        hfTitle.Text = selection.Id;
        hfInfo.Text = "";
        hfLink.Tag = "https://huggingface.co/" + selection.Id;
        hfLink.Text = "Auf Hugging Face öffnen";
        hfLink.Visible = true;
        CheckHfButton();
        HfReport("lade Angaben und Varianten (Zweige) …", ThemeColors.Yellow);
        try
        {
            Task<HfModel> infoT = HuggingFace.InfoAsync(selection.Id, ct);
            Task<List<Exl3Variant>> variantsT = ExLlama.VariantsAsync(selection.Id, ct);
            HfModel m;
            try { m = await infoT; } catch (Exception ex) when (ex is not OperationCanceledException) { m = selection; HfReport(ex.Message, ThemeColors.Red); }
            List<Exl3Variant> variants = await variantsT;
            if (ct.IsCancellationRequested) return;
            hfModel = m;
            hfCache[m.Id] = m;
            ShowHfExlChips(m, null);
            var info = new List<string>();
            if (m.Base != null) info.Add("Basismodell: " + m.Base);
            if (m.License != null) info.Add("Lizenz: " + m.License);
            if (m.MarkChanged is DateTime d) info.Add("aktualisiert " + d.ToString("dd.MM.yyyy"));
            if (m.Downloads > 0) info.Add($"↓ {HuggingFace.Number(m.Downloads)} Downloads (30 Tage)");
            if (m.Likes > 0) info.Add($"♥ {HuggingFace.Number(m.Likes)}");
            if (m.Locked) info.Add("⚠ Zugang nur nach Anmeldung/Lizenz-Bestätigung (HF_TOKEN)");
            hfInfo.Text = string.Join("   ·   ", info);

            foreach (Exl3Variant v in variants) hfVariants.Items.Add(v);
            if (variants.Count == 0) { HfReport("Keine EXL3-Varianten in diesem Repo (Ordner mit config.json und .safetensors).", ThemeColors.Red); return; }
            Exl3Variant sample = variants.FirstOrDefault(v => v.Bpw is >= 3.9 and <= 4.3) ?? variants[variants.Count / 2];
            hfVariants.SelectedItem = sample;

            HfReport("lese config.json für die Speicher-Schätzung …", ThemeColors.Yellow);
            hfExlConfig = await ExLlama.ConfigAsync(m.Id, sample, ct);
            if (ct.IsCancellationRequested) return;
            ShowHfExlChips(m, hfExlConfig);
            FillHfContext(hfExlConfig?.ContextTrained ?? 0);
            hfVariants.Invalidate();
            // Vorauswahl: größte Variante, die bei gewähltem Kontext ganz in die Grafikkarte passt
            if (Budget > 0 && hfExlConfig != null)
            {
                Exl3Variant? top = variants.Where(v => HfExlEstimate(v)?.Gpu <= Budget * 0.92).OrderByDescending(v => v.Weights).FirstOrDefault();
                if (top != null) hfVariants.SelectedItem = top;
            }
            HfReport(hfExlConfig != null
                ? "Variante wählen. Rechts steht der geschätzte Grafikspeicher bei gewähltem Kontext (KV-Cache 8 Bit)."
                : "Variante wählen. config.json war nicht lesbar – die Schätzung fehlt.", ThemeColors.Dimmed);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { HfReport(ex.Message, ThemeColors.Red); }
        CheckHfButton();
    }

    /// <summary>Kontext-Auswahl unter der Variantenliste: Stufen bis zum trainierten Kontext (0 = unbekannt).</summary>
    private void FillHfContext(int trained)
    {
        string? old = hfContext.SelectedItem as string;
        hfContext.Items.Clear();
        foreach (int k in ContextSteps.Where(k => k <= 256 && (trained <= 0 || k * 1024 <= trained))) hfContext.Items.Add(k + "k");
        if (hfContext.Items.Count == 0) hfContext.Items.Add("4k");
        hfContext.SelectedItem = old != null && hfContext.Items.Contains(old) ? old : hfContext.Items.Contains("32k") ? "32k" : hfContext.Items[^1];
    }

    private void ShowHfExlChips(HfModel m, Exl3Config? cfg)
    {
        hfChips.Controls.Clear();
        hfChips.Controls.Add(Chip("Text", ThemeColors.Text));
        hfChips.Controls.Add(cfg?.Vision == true || (cfg == null && m.Image) ? Chip("Bild ✓", ThemeColors.Green, "Hat einen Bild-Encoder (vision_config)") : Chip("kein Bild", ThemeColors.Dimmed));
        if (m.Tools) hfChips.Controls.Add(Chip("Werkzeuge", ThemeColors.Blue));
        if (m.Thinking) hfChips.Controls.Add(Chip("Denken", ThemeColors.Blue));
        if (cfg?.Architecture != null) hfChips.Controls.Add(Chip(cfg.Architecture, ThemeColors.Dimmed));
        if (cfg?.Layers > 0) hfChips.Controls.Add(Chip($"{cfg.Layers} Schichten", ThemeColors.Dimmed));
        if (cfg?.ContextTrained > 0) hfChips.Controls.Add(Chip($"max. {cfg.ContextTrained / 1024}k Kontext", ThemeColors.Dimmed));
    }

    private Estimate? HfExlEstimate(Exl3Variant v)
    {
        if (hfExlConfig == null) return null;
        int ctx = Math.Min(HfContextValue, hfExlConfig.ContextTrained > 0 ? hfExlConfig.ContextTrained : int.MaxValue);
        return ExLlama.Calculate(v.Weights, hfExlConfig, ctx, "8,8");
    }

    private void DrawHfExlVariant(DrawItemEventArgs e, Exl3Variant v)
    {
        Graphics g = e.Graphics;
        Rectangle r = e.Bounds;
        bool selected = (e.State & DrawItemState.Selected) != 0;
        Skin.FillItem(g, r, this, selected, ThemeColors.Surface);
        var tf = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
        bool exists = hfModel != null && File.Exists(Path.Combine(Paths.Exl3Models, ExLlama.FolderName(hfModel.Id, v), "config.json"));
        TextRenderer.DrawText(g, v.Label + (exists ? "   (schon geladen)" : ""), Font, new Rectangle(r.X + S(10), r.Y, r.Width - S(360), r.Height), ThemeColors.Text, tf);
        TextRenderer.DrawText(g, Gb(v.Size), Font, new Rectangle(r.Right - S(350), r.Y, S(130), r.Height), ThemeColors.Dimmed, tf | TextFormatFlags.Right);
        string text;
        Color color;
        if (HfExlEstimate(v) is Estimate s)
        {
            (string rating, Color f) = Rating(s.Gpu);
            text = $"≈ {Gb(s.Gpu)}" + (rating.Length > 0 ? $"  {(rating == "passt" ? "✓" : rating == "knapp" ? "~" : "✗")} {rating}" : "");
            color = f;
        }
        else { text = hfModel == null ? "…" : ""; color = ThemeColors.Dimmed; }
        TextRenderer.DrawText(g, text, Font, new Rectangle(r.Right - S(210), r.Y, S(200), r.Height), color, tf | TextFormatFlags.Right);
    }

    /// <summary>Gewählte EXL3-Variante: Aufteilung der Schätzung in der Statuszeile.</summary>
    private void HfExlVariantChanged()
    {
        if (!hfExl || download != null || hfVariants.SelectedItem is not Exl3Variant v || HfExlEstimate(v) is not Estimate s) return;
        HfReport($"{v.Label}: Gewichte {Gb(s.Weights)} + KV-Cache {Gb(s.Context)} + Puffer {Gb(s.Buffer)} ≈ {Gb(s.Gpu)}", ThemeColors.Dimmed);
    }

    private async Task HfExlDownloadAsync()
    {
        if (hfModel == null || hfVariants.SelectedItem is not Exl3Variant v) return;
        string repo = hfModel.Id;
        string folder = ExLlama.FolderName(repo, v);
        if (ExLlama.Used().Contains(folder)
            && MessageBox.Show(this, $"{folder} ist schon als Modell eingetragen. Trotzdem ein weiteres Modell damit anlegen (z. B. mit anderem Kontext)?",
                               Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        int ctx = Math.Min(HfContextValue, hfExlConfig?.ContextTrained > 0 ? hfExlConfig.ContextTrained : int.MaxValue);

        download = new CancellationTokenSource();
        hfLoad.Enabled = false;
        hfCancel.Text = "Download abbrechen";
        hfProgress.Visible = true;
        hfProgress.Maximum = 1000;
        hfProgress.Value = 0;
        var progress = new Progress<(string Text, double Share)>(x =>
        {
            HfReport(x.Text, ThemeColors.Yellow);
            if (x.Share >= 0) hfProgress.Value = Math.Clamp((int)(x.Share * 1000), 0, 1000);
        });
        try
        {
            await ExLlama.LoadAsync(repo, v, folder, progress, download.Token);
            string path = Path.Combine(Paths.Exl3Models, folder);
            Exl3Config? cfg = ExLlama.ReadConfig(path) ?? hfExlConfig;
            ExlSettings e = ExLlama.Defaults(folder, cfg, ctx);
            int before = e.Context;
            FitExl(e, ExLlama.WeightBytes(path), cfg);
            string id = ExLlama.AddEntry(e, repo);
            download.Dispose();
            download = null;
            HfReport("Eingetragen – llama-swap startet neu …", ThemeColors.Yellow);
            hfProgress.Visible = false;
            await RestartAsync();
            await LoadListAsync(selectedId: id);
            Status($"„{id}“ ist eingetragen" + (e.Context < before || e.CacheMode != "8,8" ? " – Kontext bzw. KV-Cache automatisch so eingestellt, dass es in die Grafikkarte passt." : ".") +
                   (Setup.TabbyPresent() ? " Einstellungen hier anpassen, dann „Laden & VRAM messen“." : " exllamav3 ist noch nicht installiert – bis dahin bleibt das Modell ausgeblendet."),
                   ThemeColors.Green);
        }
        catch (OperationCanceledException) { HfReport($"Abgebrochen. Halb geladene Dateien (.part) liegen in Data\\Models\\exl3\\{folder} und können gelöscht werden.", ThemeColors.Red); }
        catch (Exception ex) { HfReport(ex.Message, ThemeColors.Red); }
        finally
        {
            download?.Dispose();
            download = null;
            hfCancel.Text = "Abbrechen";
            if (!IsDisposed) { hfProgress.Visible = false; CheckHfButton(); }
        }
    }
}
