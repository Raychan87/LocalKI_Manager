namespace Local_KI_Translate;

/// <summary>
/// Tray-Programm: hält Hauptfenster, Einstellungsfenster, Popup und die globalen Auslöser (Hooks, Tastenkürzel).
/// Schließen der Fenster versteckt sie nur; beendet wird über das Tray-Menü.
/// </summary>
internal sealed class TrayApp : ApplicationContext
{
    private readonly Settings settings = Settings.Load();
    private readonly LlmClient llm = new();
    private readonly TextRecognizer recognizer;
    private readonly Icon icon;
    private readonly MainWindow window;
    private readonly Popup popup;
    private readonly Triggers triggers;
    private readonly NotifyIcon tray;
    private readonly ContextMenuStrip menu;
    private SettingsWindow? settingsWindow;
    private bool exiting, fetchingText, snipping;

    public TrayApp(bool trayOnly)
    {
        llm.Configure(settings.SwapBase, settings.Key);
        Autostart.UpdatePath();
        icon = Icons.App();
        Palette.Use(settings.Theme);   // vor dem Anlegen der Fenster: sie übernehmen die Farben beim Erstellen
        recognizer = new TextRecognizer(new WindowsOcr(), new WindowsImageTools(), llm);

        window = new MainWindow(settings, llm, recognizer, icon, OpenSettings);
        _ = window.Handle;   // Handle sofort anlegen: ShowFromOutside marshalt darüber in den UI-Thread
        window.FormClosing += (_, e) =>
        {
            if (exiting || e.CloseReason != CloseReason.UserClosing) return;
            e.Cancel = true;
            window.Hide();
            if (!settings.TrayHintShown)
            {
                settings.TrayHintShown = true;
                settings.Save();
                tray?.ShowBalloonTip(4000, "Local KI Translate", "Läuft im Infobereich weiter. Beenden über Rechtsklick aufs Symbol.", ToolTipIcon.Info);
            }
        };

        popup = new Popup(settings, llm, recognizer, (original, translation, kanji) =>
        {
            window.ShowAndFocus();
            window.ApplyResult(original, translation, kanji);
        });

        menu = new ContextMenuStrip { Renderer = new MenuRenderer(), ShowImageMargin = false };
        menu.Items.Add(MenuItem("Öffnen", () => window.ShowAndFocus()));
        menu.Items.Add(MenuItem("Zwischenablage übersetzen", TranslateClipboard));
        menu.Items.Add(MenuItem("Ausschnitt übersetzen", () => _ = SnipAsync(fromMenu: true)));
        menu.Items.Add(MenuItem("Einstellungen …", OpenSettings));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(MenuItem("Beenden", Exit));
        tray = new NotifyIcon { Icon = icon, Text = "Local KI Translate", ContextMenuStrip = menu, Visible = true };
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) window.ShowAndFocus(); };

        triggers = new Triggers();
        triggers.Fired += async (kind, point, source) => await OnTriggeredAsync(kind, point, source);
        triggers.SnipFired += () => _ = SnipAsync(fromMenu: false);
        triggers.Configure(settings);
        settings.Changed += () =>
        {
            llm.Configure(settings.SwapBase, settings.Key);
            triggers.Configure(settings);
            ApplyTheme();
        };
        // „Wie System“: einem Wechsel in den Windows-Einstellungen sofort folgen
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

        _ = ModelList.LoadAsync(llm, settings);
        if (!trayOnly) window.ShowAndFocus();
    }

    // ================================================================ Design

    private void OnUserPreferenceChanged(object? sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        if (e.Category != Microsoft.Win32.UserPreferenceCategory.General || settings.Theme != AppTheme.System) return;
        if (!window.IsDisposed) window.BeginInvoke(ApplyTheme);   // Ereignis kann aus einem anderen Thread kommen
    }

    /// <summary>Design nach der Einstellung wählen und alle Fenster sowie das Tray-Menü sofort umfärben.</summary>
    private void ApplyTheme()
    {
        ColorScheme old = Palette.Current;
        if (!Palette.Use(settings.Theme)) return;
        foreach (Control? c in new Control?[] { window, popup, settingsWindow, menu })
            if (c is { IsDisposed: false }) Palette.Recolor(c, old, Palette.Current);
    }

    /// <summary>Zweiter Programmstart (z. B. Knopf im Manager): Fenster nach vorn holen. Aus einem Fremd-Thread.</summary>
    public void ShowFromOutside()
    {
        if (window.IsDisposed) return;
        window.BeginInvoke(() => window.ShowAndFocus());
    }

    // ================================================================ Auslöser

    private async Task OnTriggeredAsync(TriggerKind kind, Point point, IntPtr source)
    {
        if (fetchingText) return;   // läuft schon (z. B. Strg+C+C+C)
        fetchingText = true;
        Selection.Result result;
        try
        {
            result = kind == TriggerKind.CtrlCC ? await Selection.FromClipboardAsync() : await Selection.CopyAsync(source);
        }
        finally { fetchingText = false; }

        if (result.Text == null)
        {
            popup.ShowMessage(point, result.Hint ?? "Kein markierter Text gefunden.");
            return;
        }
        string text = settings.JoinLines ? TextLines.Join(result.Text) : result.Text.Trim();
        popup.ShowAt(point, text, source);
    }

    /// <summary>Bildschirmausschnitt wählen; der Text darin wird im Popup am Ausschnitt erkannt und übersetzt.</summary>
    private async Task SnipAsync(bool fromMenu)
    {
        if (snipping) return;
        snipping = true;
        try
        {
            popup.Hide();
            if (fromMenu) await Task.Delay(250);   // Tray-Menü erst ausblenden lassen, sonst ist es mit im Bild
            (Bitmap Image, Rectangle Area)? result = await SnipOverlay.SelectAsync();
            if (result is not (Bitmap image, Rectangle area)) return;
            byte[] png;
            using (image) png = Images.ToPng(image);
            popup.ShowImageAt(area, png);
        }
        finally { snipping = false; }
    }

    // ================================================================ Fenster

    private void OpenSettings()
    {
        if (settingsWindow is { IsDisposed: false })
        {
            if (settingsWindow.WindowState == FormWindowState.Minimized) settingsWindow.WindowState = FormWindowState.Normal;
            settingsWindow.Activate();
            return;
        }
        settingsWindow = new SettingsWindow(settings, llm, recognizer.System, icon);
        settingsWindow.FormClosed += (_, _) => settingsWindow = null;
        settingsWindow.Show();
    }

    private void TranslateClipboard()
    {
        string text = "";
        try { if (Clipboard.ContainsText()) text = Clipboard.GetText(); } catch { }
        byte[]? png = text.Length == 0 ? MainWindow.ClipboardImage() : null;
        window.ShowAndFocus();
        if (text.Trim().Length > 0) window.TranslateText(text);
        else if (png != null) window.TranslateImage(png);
    }

    private void Exit()
    {
        exiting = true;
        tray.Visible = false;
        settingsWindow?.Close();
        popup.Close();
        window.Close();
        ExitThread();
    }

    private static ToolStripMenuItem MenuItem(string text, Action action)
    {
        var item = new ToolStripMenuItem(text) { ForeColor = Palette.Text };
        item.Click += (_, _) => action();
        return item;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            triggers.Dispose();
            tray.Visible = false;
            tray.Dispose();
            llm.Dispose();
        }
        base.Dispose(disposing);
    }
}
