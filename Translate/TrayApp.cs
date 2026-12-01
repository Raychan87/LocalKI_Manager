namespace LokalKI.Translate;

/// <summary>
/// Tray-Programm: hält das Hauptfenster (und ab Stufe 2 die Tastatur-/Maus-Hooks). Schließen des Fensters
/// versteckt es nur; beendet wird über das Tray-Menü.
/// </summary>
internal sealed class TrayApp : ApplicationContext
{
    private readonly Einstellungen einst = Einstellungen.Laden();
    private readonly LlmClient llm = new();
    private readonly HauptFenster fenster;
    private readonly NotifyIcon tray;
    private bool beenden;

    public TrayApp(bool nurTray)
    {
        llm.Einstellen(einst.SwapBasis, einst.Key);
        Autostart.PfadNachziehen();
        Icon icon = Icons.Programm();

        fenster = new HauptFenster(einst, llm, icon);
        _ = fenster.Handle;   // Handle sofort anlegen: VonAussenZeigen marshalt darüber in den UI-Thread
        fenster.FormClosing += (_, e) =>
        {
            if (beenden || e.CloseReason != CloseReason.UserClosing) return;
            e.Cancel = true;
            fenster.Hide();
            if (!einst.TrayHinweisGezeigt)
            {
                einst.TrayHinweisGezeigt = true;
                einst.Speichern();
                tray?.ShowBalloonTip(4000, "Local KI Translate", "Läuft im Infobereich weiter. Beenden über Rechtsklick aufs Symbol.", ToolTipIcon.Info);
            }
        };

        var menue = new ContextMenuStrip { Renderer = new DunklesMenue(), ShowImageMargin = false };
        menue.Items.Add(Punkt("Öffnen", () => fenster.Zeigen()));
        menue.Items.Add(Punkt("Zwischenablage übersetzen", ZwischenablageUebersetzen));
        menue.Items.Add(Punkt("Einstellungen …", () => fenster.Zeigen(einstellungen: true)));
        menue.Items.Add(new ToolStripSeparator());
        menue.Items.Add(Punkt("Beenden", Beenden));

        tray = new NotifyIcon { Icon = icon, Text = "Local KI Translate", ContextMenuStrip = menue, Visible = true };
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) fenster.Zeigen(); };

        _ = fenster.ModelleLadenAsync();
        if (!nurTray) fenster.Zeigen();
    }

    /// <summary>Zweiter Programmstart (z. B. Knopf im Manager): Fenster nach vorn holen. Aus einem Fremd-Thread.</summary>
    public void VonAussenZeigen()
    {
        if (fenster.IsDisposed) return;
        fenster.BeginInvoke(() => fenster.Zeigen());
    }

    private void ZwischenablageUebersetzen()
    {
        string text = "";
        try { if (Clipboard.ContainsText()) text = Clipboard.GetText(); } catch { }
        fenster.Zeigen();
        if (text.Trim().Length > 0) fenster.TextUebersetzen(text);
    }

    private void Beenden()
    {
        beenden = true;
        tray.Visible = false;
        fenster.Close();
        ExitThread();
    }

    private static ToolStripMenuItem Punkt(string text, Action aktion)
    {
        var p = new ToolStripMenuItem(text) { ForeColor = Farben.Text };
        p.Click += (_, _) => aktion();
        return p;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            tray.Visible = false;
            tray.Dispose();
            llm.Dispose();
        }
        base.Dispose(disposing);
    }
}
