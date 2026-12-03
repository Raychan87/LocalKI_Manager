using System.Diagnostics;

namespace Local_KI_Manager;

/// <summary>
/// Tray-Icon mit LED, Menü und Statusfenster (Windows). Der Ablauf selbst (Status, Start, Updates, Strata, Beenden)
/// steckt im Kern (ManagerController); hier nur Oberfläche, Meldungen und Fenster.
/// </summary>
internal sealed class TrayApp : ApplicationContext, IManagerHost
{
    private readonly NotifyIcon tray;
    private readonly ContextMenuStrip menu;
    private readonly ToolStripMenuItem autostartItem;
    private readonly System.Windows.Forms.Timer tick;
    private readonly ManagerController controller;
    private readonly Icon basis;
    private readonly Dictionary<Led, Icon> ledIcons = new();
    private readonly SynchronizationContext ui;
    private readonly RegisteredWaitHandle waitForShow;

    private StatusWindow? window;
    private Led? currentLed;

    public TrayApp(EventWaitHandle show, string? newKey = null)
    {
        Autostart.Relocate();
        controller = new ManagerController(this);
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
        menu.Items.Add(Item("Oberfläche öffnen (/ui)", (_, _) => Open(controller.WithKey("/ui/"))));
        menu.Items.Add(Item("ComfyUI öffnen", (_, _) => Open(controller.WithKey("/comfyui/"))));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("Alle Modelle entladen (GPU frei)", async (_, _) => await controller.UnloadAllAsync()));
        menu.Items.Add(Item("llama-swap starten", async (_, _) => await controller.StartSwapAsync()));
        menu.Items.Add(Item("Bild-MCP neu starten", (_, _) => controller.RestartImageMcp()));
        menu.Items.Add(Item("KI stoppen (Programm bleibt offen)", async (_, _) => await controller.ExitAllAsync()));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("Nach Updates suchen", async (_, _) => await controller.CheckUpdatesAsync()));
        menu.Items.Add(Item("Strata-Modelle verwalten …", async (_, _) => await controller.ManageStrataAsync()));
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
        tick.Tick += async (_, _) => await RefreshDisplayAsync();
        tick.Start();

        Microsoft.Win32.SystemEvents.SessionEnding += OnSessionEnding;

        // Eigene ComfyUI-Knoten verknüpfen (auch nach Verschieben/Kopieren des LokalKI-Ordners)
        controller.CheckCustomNodes();

        // Fehlende Teile anbieten, dann llama-swap starten (erst nach dem Aufbau der Nachrichtenschleife)
        ui.Post(async _ => await controller.StartSequenceAsync(newKey), null);
        _ = RefreshDisplayAsync();
    }

    private LlamaManagerWindow? llamaWindow;

    /// <summary>
    /// llama.cpp-Modelle verwalten (hinzufügen, einstellen, VRAM, entfernen – auch Strata-Einträge). Das Fenster startet
    /// llama-swap nach jeder Änderung selbst neu; es bleibt offen, ohne das Tray-Menü zu blockieren.
    /// </summary>
    private void ManageLlamaModels()
    {
        if (!File.Exists(Paths.SwapConfig)) { Hint("config.yaml fehlt: " + Paths.SwapConfig, HintKind.Error); return; }
        if (llamaWindow is { IsDisposed: false })
        {
            if (llamaWindow.WindowState == FormWindowState.Minimized) llamaWindow.WindowState = FormWindowState.Normal;
            llamaWindow.Activate();
            return;
        }
        llamaWindow = new LlamaManagerWindow(basis, controller.Swap, controller.RestartSwapAsync);
        llamaWindow.FormClosed += (_, _) => { llamaWindow = null; _ = RefreshDisplayAsync(); };
        llamaWindow.Show();
    }

    /// <summary>Local KI Chat starten (liegt neben dem Manager; bauen mit Chat\build.bat).</summary>
    private void OpenChat()
    {
        string exe = Path.Combine(Paths.Root, "Local_KI_Chat.exe");
        if (!File.Exists(exe)) { Hint("Local_KI_Chat.exe fehlt – bauen mit Chat\\build.bat oder aus dem Release.", HintKind.Warning); return; }
        try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Paths.Root }); }
        catch (Exception ex) { Hint("Chat startet nicht: " + ex.Message, HintKind.Error); }
    }

    /// <summary>
    /// Local KI Translate starten (liegt neben dem Manager; bauen mit Translate\build.bat).
    /// Läuft er schon im Tray, holt der zweite Start nur sein Fenster nach vorn.
    /// </summary>
    private void OpenTranslate()
    {
        string exe = Path.Combine(Paths.Root, "Local_KI_Translate.exe");
        if (!File.Exists(exe)) { Hint("Local_KI_Translate.exe fehlt – bauen mit Translate\\build.bat oder aus dem Release.", HintKind.Warning); return; }
        try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Paths.Root }); }
        catch (Exception ex) { Hint("Translate startet nicht: " + ex.Message, HintKind.Error); }
    }

    private ImagesWindow? imagesWindow;

    /// <summary>
    /// Bilder &amp; Rezepte (ComfyUI): Rezepte ein-/ausschalten und einstellen, Modelldateien laden/prüfen/löschen, Figuren (LoRAs).
    /// Das Fenster startet den Bild-MCP nach Änderungen selbst neu und blockiert das Tray-Menü nicht.
    /// </summary>
    private async Task ManageImagesAsync()
    {
        if (!await controller.EnsureComfyAsync()) return;
        if (imagesWindow is { IsDisposed: false })
        {
            if (imagesWindow.WindowState == FormWindowState.Minimized) imagesWindow.WindowState = FormWindowState.Normal;
            imagesWindow.Activate();
            return;
        }
        imagesWindow = new ImagesWindow(basis, () => controller.ImageMcp.Restart());
        imagesWindow.FormClosed += (_, _) => { imagesWindow = null; _ = RefreshDisplayAsync(); };
        imagesWindow.Show();
    }

    private ToolStripMenuItem Item(string text, EventHandler click)
    {
        var p = new ToolStripMenuItem(text) { ForeColor = ThemeColors.Text };
        p.Click += click;
        return p;
    }

    // ------------------------------------------------------------------ Status

    public async Task RefreshDisplayAsync()
    {
        bool visible = window is { Visible: true };
        AppState? z = await controller.RefreshAsync(visible);
        if (z == null) return;
        int ticks = z.TextLive != null ? 1000 : 1500;    // während einer Antwort schneller aktualisieren
        if (tick.Interval != ticks) tick.Interval = ticks;
        if (currentLed != z.Led)
        {
            tray.Icon = ledIcons[z.Led];
            currentLed = z.Led;
        }
        tray.Text = z.ShortText();
        if (window is { IsDisposed: false })
        {
            if (z.ModelList != null) window.SetModels(z.ModelList);
            if (window.Visible) window.Display(z);
        }
    }

    // ------------------------------------------------------------------ Fenster

    private void ToggleWindow()
    {
        if (window is { Visible: true }) window.Hide();
        else ShowWindow();
    }

    public void ShowStatus() => ShowWindow();

    private void ShowWindow()
    {
        if (window == null || window.IsDisposed)
        {
            window = new StatusWindow(menu, basis);
            window.LoadClicked += id => _ = controller.LoadModelAsync(id);
            window.ChatClicked += OpenChat;
            window.TranslateClicked += OpenTranslate;
            window.ModelsClicked += ManageLlamaModels;
            window.ImagesClicked += async () => await ManageImagesAsync();
            window.UnloadClicked += id => _ = controller.UnloadModelAsync(id);
            window.UpdateClicked += w => _ = controller.UpdateAsync(w);
        }
        if (!window.Visible)
        {
            window.PositionBottomRight();
            window.Show();
        }
        if (window.WindowState == FormWindowState.Minimized) window.WindowState = FormWindowState.Normal;
        window.Activate();
        controller.WindowOpened();
        _ = RefreshDisplayAsync();
    }

    // ------------------------------------------------------------------ Meldungen (IManagerHost)

    public void Hint(string text, HintKind kind) =>
        tray.ShowBalloonTip(3000, "Local KI Manager", text,
                            kind switch { HintKind.Error => ToolTipIcon.Error, HintKind.Warning => ToolTipIcon.Warning, _ => ToolTipIcon.Info });

    public Task<bool> AskAsync(string title, string text) =>
        Task.FromResult(MessageBox.Show(text, title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes);

    public Task<bool> ConfirmAsync(string title, string text) =>
        Task.FromResult(MessageBox.Show(text, title, MessageBoxButtons.OKCancel, MessageBoxIcon.Information) == DialogResult.OK);

    public Task MessageAsync(string title, string text, HintKind kind)
    {
        MessageBox.Show(text, title, MessageBoxButtons.OK,
                        kind switch { HintKind.Error => MessageBoxIcon.Error, HintKind.Warning => MessageBoxIcon.Warning, _ => MessageBoxIcon.Information });
        return Task.CompletedTask;
    }

    public Task ShowNewKeyAsync(string key)
    {
        try { Clipboard.SetText(key); } catch { }
        MessageBox.Show("Für den Zugriff auf die lokale KI wurde ein API-Key erzeugt und als Benutzer-Umgebungsvariable " +
                        "LLAMA_SWAP_KEY gesetzt:\n\n" + key + "\n\nEr ist in der Zwischenablage. Andere Rechner (z. B. das Notebook) " +
                        "brauchen denselben Key. Laufende Programme wie VS Code sehen ihn erst nach einem Neustart.",
                        "Local KI Manager – API-Key", MessageBoxButtons.OK, MessageBoxIcon.Information);
        return Task.CompletedTask;
    }

    public Task SetupAsync(IReadOnlyList<Tool> missingList)
    {
        using var dialog = new SetupDialog(controller.Updater, controller.Swap, missingList, basis);
        dialog.ShowDialog();
        return Task.CompletedTask;
    }

    // ------------------------------------------------------------------ Befehle

    private AccessKeysDialog? accessKeys;

    private void OpenAccessKeys()
    {
        if (accessKeys is { IsDisposed: false }) { accessKeys.Activate(); return; }
        accessKeys = new AccessKeysDialog(basis, controller.Swap.Key);
        accessKeys.FormClosed += (_, _) => accessKeys = null;
        accessKeys.Show();
    }

    /// <summary>API-Key von llama-swap (LLAMA_SWAP_KEY) kopieren – für VS Code, den Chat auf dem Notebook usw.</summary>
    private void CopyKey()
    {
        if (controller.Swap.Key.Length == 0) { Hint("Es ist kein API-Key gesetzt.", HintKind.Warning); return; }
        try
        {
            Clipboard.SetText(controller.Swap.Key);
            Hint("API-Key in der Zwischenablage.", HintKind.Info);
        }
        catch (Exception ex) { Hint("Kopieren ging nicht: " + ex.Message, HintKind.Error); }
    }

    private void Desktop()
    {
        try
        {
            Autostart.DesktopShortcut();
            Hint("Verknüpfung „Local KI Manager“ liegt auf dem Desktop.", HintKind.Info);
        }
        catch (Exception ex) { Hint("Verknüpfung nicht angelegt: " + ex.Message, HintKind.Error); }
    }

    private void ToggleAutostart()
    {
        try
        {
            bool on = !Autostart.Active;
            Autostart.Set(on);
            autostartItem.Checked = on;
            Hint(on ? "Local KI Manager startet jetzt mit Windows." : "Autostart ist aus.", HintKind.Info);
        }
        catch (Exception ex) { Hint("Autostart nicht geändert: " + ex.Message, HintKind.Error); }
    }

    private void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception ex) { Hint("Öffnen fehlgeschlagen: " + ex.Message, HintKind.Error); }
    }

    /// <summary>Programm beenden: vorher alle Modelle entladen und llama-swap stoppen.</summary>
    private async Task ExitAsync()
    {
        tick.Stop();
        tray.Text = "Local KI Manager – wird beendet …";
        tray.Icon = ledIcons[Led.Yellow];
        window?.Hide();
        await controller.ShutdownAsync();
        Exit();
    }

    /// <summary>Windows faehrt herunter oder meldet ab: schnell alles stoppen.</summary>
    private void OnSessionEnding(object? sender, Microsoft.Win32.SessionEndingEventArgs e) => controller.SessionEnding();

    private void Exit()
    {
        Microsoft.Win32.SystemEvents.SessionEnding -= OnSessionEnding;
        tick.Stop();
        waitForShow.Unregister(null);
        controller.Dispose();
        tray.Visible = false;
        tray.Dispose();
        window?.Dispose();
        ExitThread();
    }
}
