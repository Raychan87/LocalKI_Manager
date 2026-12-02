namespace Local_KI_Translate;

/// <summary>
/// Tray-Programm: hält Hauptfenster, Einstellungsfenster, Popup und die globalen Auslöser (Hooks, Tastenkürzel).
/// Schließen der Fenster versteckt sie nur; beendet wird über das Tray-Menü.
/// </summary>
internal sealed class TrayApp : ApplicationContext
{
    private readonly Settings settings = Settings.Load();
    private readonly LlmClient llm = new();
    private readonly Icon icon;
    private readonly MainWindow window;
    private readonly Popup popup;
    private readonly Triggers triggers;
    private readonly NotifyIcon tray;
    private readonly ContextMenuStrip clickMenu;
    private SettingsWindow? settingsWindow;
    private bool exiting, fetchingText;

    public TrayApp(bool trayOnly)
    {
        llm.Configure(settings.SwapBase, settings.Key);
        Autostart.UpdatePath();
        icon = Icons.App();

        window = new MainWindow(settings, llm, icon, OpenSettings);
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

        popup = new Popup(settings, llm, (original, translation, kanji) =>
        {
            window.ShowAndFocus();
            window.ApplyResult(original, translation, kanji);
        });

        var menu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), ShowImageMargin = false };
        menu.Items.Add(MenuItem("Öffnen", () => window.ShowAndFocus()));
        menu.Items.Add(MenuItem("Zwischenablage übersetzen", TranslateClipboard));
        menu.Items.Add(MenuItem("Einstellungen …", OpenSettings));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(MenuItem("Beenden", Exit));
        tray = new NotifyIcon { Icon = icon, Text = "Local KI Translate", ContextMenuStrip = menu, Visible = true };
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) window.ShowAndFocus(); };

        clickMenu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), ShowImageMargin = false };

        triggers = new Triggers();
        triggers.Fired += async (kind, point, source) => await OnTriggeredAsync(kind, point, source);
        triggers.Configure(settings);
        settings.Changed += () =>
        {
            llm.Configure(settings.SwapBase, settings.Key);
            triggers.Configure(settings);
        };

        _ = ModelList.LoadAsync(llm, settings);
        if (!trayOnly) window.ShowAndFocus();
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
        string text = settings.JoinLines ? Selection.JoinLines(result.Text) : result.Text.Trim();

        if (kind == TriggerKind.Click && settings.ClickMenu) ShowClickMenu(point, text, source);
        else popup.ShowAt(point, text, source);
    }

    /// <summary>Kleines Menü an der Klickstelle (statt des Kontextmenüs des Programms).</summary>
    private void ShowClickMenu(Point point, string text, IntPtr source)
    {
        clickMenu.Items.Clear();
        string preview = text.Length > 40 ? text[..40].ReplaceLineEndings(" ") + " …" : text.ReplaceLineEndings(" ");
        var header = new ToolStripMenuItem("„" + preview + "“") { Enabled = false };
        clickMenu.Items.Add(header);
        clickMenu.Items.Add(new ToolStripSeparator());
        var translate = MenuItem("Übersetzen", () => popup.ShowAt(point, text, source));
        translate.Font = new Font(clickMenu.Font, FontStyle.Bold);
        clickMenu.Items.Add(translate);
        clickMenu.Items.Add(MenuItem("Im Fenster übersetzen", () => { window.ShowAndFocus(); window.TranslateText(text); }));
        clickMenu.Items.Add(new ToolStripSeparator());
        clickMenu.Items.Add(MenuItem("Einstellungen …", OpenSettings));
        // Das Menü braucht den Vordergrund, sonst schließt es nicht beim Klick daneben
        Native.SetForegroundWindow(window.Handle);
        clickMenu.Show(point);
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
        settingsWindow = new SettingsWindow(settings, llm, icon);
        settingsWindow.FormClosed += (_, _) => settingsWindow = null;
        settingsWindow.Show();
    }

    private void TranslateClipboard()
    {
        string text = "";
        try { if (Clipboard.ContainsText()) text = Clipboard.GetText(); } catch { }
        window.ShowAndFocus();
        if (text.Trim().Length > 0) window.TranslateText(text);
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
            triggers.Dispose();
            tray.Visible = false;
            tray.Dispose();
            llm.Dispose();
        }
        base.Dispose(disposing);
    }
}
