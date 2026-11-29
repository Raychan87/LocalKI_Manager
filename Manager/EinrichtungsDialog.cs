namespace LokalKI.Tray;

/// <summary>
/// Startdialog, wenn Teile fehlen: je Teil ein Haken (Pflicht = fest an), dann der Reihe nach installieren.
/// Optionale Teile, die abgewählt bleiben, kann man "nicht mehr anbieten" lassen (Data\manager.json).
/// </summary>
internal sealed class EinrichtungsDialog : Form
{
    private readonly Updater updater;
    private readonly SwapClient swap;
    private readonly List<(Werkzeug W, CheckBox Haken)> teile = new();
    private readonly Label status;
    private readonly Button installieren, spaeter;
    private readonly CheckBox nichtMehr;
    private readonly System.Windows.Forms.Timer anzeige = new() { Interval = 400 };

    public List<string> Fehler { get; } = new();
    public bool Installiert { get; private set; }

    public EinrichtungsDialog(Updater updater, SwapClient swap, IReadOnlyList<Werkzeug> fehlend, Icon icon)
    {
        this.updater = updater;
        this.swap = swap;
        Text = "Local KI Manager – Einrichtung";
        Icon = icon;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Farben.Hintergrund;
        ForeColor = Farben.Text;
        Font = new Font("Segoe UI", 10f);
        AutoScaleMode = AutoScaleMode.Font;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(18);

        var spalte = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill,
        };
        Controls.Add(spalte);

        spalte.Controls.Add(new Label
        {
            Text = "Es fehlen noch Teile. Was soll jetzt installiert werden?",
            Font = new Font("Segoe UI Semibold", 11.5f), AutoSize = true, Margin = new Padding(0, 0, 0, 10),
        });
        foreach (Werkzeug w in fehlend)
        {
            bool pflicht = Updater.Pflicht(w);
            var haken = new CheckBox
            {
                Text = updater.NameVon(w) + (pflicht ? "  (Pflicht)" : "  (optional)"),
                Checked = pflicht || w is Werkzeug.ComfyUI or Werkzeug.Ffmpeg,
                Enabled = !pflicht,
                AutoSize = true, ForeColor = Farben.Text, Margin = new Padding(0, 6, 0, 0),
                Font = new Font("Segoe UI Semibold", 10f),
            };
            spalte.Controls.Add(haken);
            spalte.Controls.Add(new Label
            {
                Text = Updater.Beschreibung(w), AutoSize = true, MaximumSize = new Size(520, 0),
                ForeColor = Farben.Gedimmt, Margin = new Padding(22, 0, 0, 2),
            });
            teile.Add((w, haken));
        }

        nichtMehr = new CheckBox
        {
            Text = "Abgewählte optionale Teile nicht mehr anbieten (geht später im Statusfenster unter „Versionen“)",
            AutoSize = true, MaximumSize = new Size(540, 0), ForeColor = Farben.Gedimmt, Margin = new Padding(0, 14, 0, 0),
            Visible = fehlend.Any(w => !Updater.Pflicht(w)),
        };
        spalte.Controls.Add(nichtMehr);

        status = new Label { AutoSize = true, MaximumSize = new Size(540, 0), ForeColor = Farben.Gelb, Margin = new Padding(0, 12, 0, 0) };
        spalte.Controls.Add(status);

        var knoepfe = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Margin = new Padding(0, 14, 0, 0) };
        installieren = Knopf("Installieren", Farben.AkzentDunkel);
        spaeter = Knopf("Später", Farben.Flaeche);
        knoepfe.Controls.Add(installieren);
        knoepfe.Controls.Add(spaeter);
        spalte.Controls.Add(knoepfe);

        installieren.Click += async (_, _) => await InstallierenAsync();
        spaeter.Click += (_, _) => { Merken(); Close(); };
        anzeige.Tick += (_, _) => { if (updater.Fortschritt is string f) status.Text = f; };
        AcceptButton = installieren;
    }

    private static Button Knopf(string text, Color farbe)
    {
        var b = new Button
        {
            Text = text, AutoSize = true, Padding = new Padding(14, 4, 14, 4), Margin = new Padding(8, 0, 0, 0),
            FlatStyle = FlatStyle.Flat, BackColor = farbe, ForeColor = Farben.Text,
        };
        b.FlatAppearance.BorderColor = Farben.Linie;
        return b;
    }

    private void Merken()
    {
        if (!nichtMehr.Checked) return;
        HashSet<string> liste = Einrichtung.NichtFragen;
        foreach (var (w, haken) in teile)
            if (!Updater.Pflicht(w) && !haken.Checked) liste.Add(w.ToString());
        Einrichtung.NichtFragen = liste;
    }

    private async Task InstallierenAsync()
    {
        Merken();
        var auswahl = teile.Where(t => t.Haken.Checked).Select(t => t.W).ToList();
        if (auswahl.Count == 0) { Close(); return; }
        foreach (Control c in new Control[] { installieren, spaeter, nichtMehr }) c.Enabled = false;
        foreach (var t in teile) t.Haken.Enabled = false;
        ControlBox = false;   // nicht mitten in der Installation schließen
        laeuft = true;
        anzeige.Start();
        foreach (Werkzeug w in auswahl)
        {
            status.ForeColor = Farben.Gelb;
            status.Text = updater.NameVon(w) + " wird installiert …";
            string? fehler = await updater.AktualisierenAsync(w, swap, swapStarten: false);
            if (fehler != null) Fehler.Add($"{updater.NameVon(w)}: {fehler}");
        }
        anzeige.Stop();
        laeuft = false;
        Installiert = true;
        ControlBox = true;
        status.ForeColor = Fehler.Count == 0 ? Farben.Gruen : Farben.Rot;
        status.Text = Fehler.Count == 0 ? "Fertig. llama-swap wird jetzt gestartet." : "Nicht alles hat geklappt:\n" + string.Join("\n", Fehler);
        spaeter.Text = "Schließen";
        spaeter.Enabled = true;
        AcceptButton = spaeter;
        spaeter.Focus();
    }

    private bool laeuft;

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (laeuft && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) anzeige.Dispose();
        base.Dispose(disposing);
    }
}
