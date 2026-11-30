namespace LokalKI.Tray;

/// <summary>
/// Zugangsschlüssel an einer Stelle: Civitai-API-Key (CIVITAI_TOKEN) und Hugging-Face-Token (HF_TOKEN) setzen – als
/// Benutzer-Umgebungsvariable (gilt auch für llama.cpp, Skripte und nach einem Neustart) und sofort für den Manager.
/// Den API-Key von llama-swap (LLAMA_SWAP_KEY) zeigt das Fenster nur an und kopiert ihn.
/// </summary>
internal sealed class ZugaengeDialog : FensterBasis
{
    public static string? Lesen(string name)
    {
        string? w = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(w)) w = Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User);
        return string.IsNullOrWhiteSpace(w) ? null : w.Trim();
    }

    public static void Setzen(string name, string? wert)
    {
        wert = string.IsNullOrWhiteSpace(wert) ? null : wert.Trim();
        Environment.SetEnvironmentVariable(name, wert, EnvironmentVariableTarget.User);
        Environment.SetEnvironmentVariable(name, wert);   // sofort für diesen Prozess
    }

    public ZugaengeDialog(Icon icon, string swapKey) : base("Local KI Manager – Zugangsschlüssel", icon)
    {
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(S(18));

        var s = Spalte();
        var felder = new List<(string Name, TextBox Feld)>();

        void Block(string titel, string variable, string hinweis, string seite, string seitenText)
        {
            var feld = Eingabe("nicht gesetzt", S(440));
            feld.UseSystemPasswordChar = true;
            feld.Text = Lesen(variable) ?? "";
            var zeigen = new CheckBox { Text = "anzeigen", AutoSize = true, ForeColor = Farben.Gedimmt, Margin = new Padding(S(8), S(4), 0, 0) };
            zeigen.CheckedChanged += (_, _) => feld.UseSystemPasswordChar = !zeigen.Checked;
            var kopieren = FeldKnopf("Kopieren", feld);
            kopieren.Click += (_, _) => { if (feld.Text.Trim().Length > 0) Clipboard.SetText(feld.Text.Trim()); };
            var link = new LinkLabel { Text = seitenText, AutoSize = true, LinkColor = Farben.Akzent, ActiveLinkColor = Farben.Text, Margin = new Padding(0, S(4), 0, 0) };
            link.LinkClicked += (_, _) => Oeffnen(seite);
            s.Controls.Add(Abschnitt(titel));
            s.Controls.Add(new Label { Text = hinweis, AutoSize = true, MaximumSize = new Size(S(640), 0), ForeColor = Farben.Gedimmt, Margin = new Padding(0, 0, 0, S(4)) });
            s.Controls.Add(Zeile(feld, kopieren, zeigen));
            s.Controls.Add(link);
            felder.Add((variable, feld));
        }

        Block("Civitai (CIVITAI_TOKEN)", "CIVITAI_TOKEN",
              "Kostenlos. Nötig für LoRAs, deren Ersteller den Download nur angemeldet erlauben. Auf civitai.com anmelden → Einstellungen → „API Keys“ → „Add API key“.",
              "https://civitai.com/user/account", "API-Key auf civitai.com erzeugen");
        Block("Hugging Face (HF_TOKEN)", "HF_TOKEN",
              "Kostenlos. Nötig für Modelle mit Zugangsbeschränkung (Lizenz auf der Modellseite bestätigen). Token mit Leserecht genügt.",
              "https://huggingface.co/settings/tokens", "Token auf huggingface.co erzeugen");

        // llama-swap-Key nur anzeigen/kopieren (wird beim ersten Start erzeugt)
        var key = Eingabe("", S(440));
        key.Text = swapKey;
        key.ReadOnly = true;
        key.UseSystemPasswordChar = true;
        var keyZeigen = new CheckBox { Text = "anzeigen", AutoSize = true, ForeColor = Farben.Gedimmt, Margin = new Padding(S(8), S(4), 0, 0) };
        keyZeigen.CheckedChanged += (_, _) => key.UseSystemPasswordChar = !keyZeigen.Checked;
        var keyKopieren = FeldKnopf("Kopieren", key);
        keyKopieren.Click += (_, _) => { if (swapKey.Length > 0) Clipboard.SetText(swapKey); };
        s.Controls.Add(Abschnitt("Local KI (LLAMA_SWAP_KEY)"));
        s.Controls.Add(new Label { Text = "Der Schlüssel für VS Code, den Chat auf dem Notebook und andere Programme. Wird hier nur angezeigt.", AutoSize = true, MaximumSize = new Size(S(640), 0), ForeColor = Farben.Gedimmt });
        s.Controls.Add(Zeile(key, keyKopieren, keyZeigen));

        var status = new Label { AutoSize = true, ForeColor = Farben.Gedimmt, MaximumSize = new Size(S(640), 0), Margin = new Padding(0, S(10), 0, 0) };
        var ok = Knopf("Speichern", Farben.AkzentDunkel);
        var zu = Knopf("Schließen", Farben.Flaeche);
        ok.Click += (_, _) =>
        {
            try
            {
                foreach (var (name, feld) in felder) Setzen(name, feld.Text);
                status.ForeColor = Farben.Gruen;
                status.Text = "Gespeichert. Gilt sofort für den Manager; andere schon laufende Programme sehen es erst nach ihrem Neustart.";
            }
            catch (Exception ex) { status.ForeColor = Farben.Rot; status.Text = ex.Message; }
        };
        zu.Click += (_, _) => Close();
        CancelButton = zu;
        var k = Zeile(ok, zu);
        k.Margin = new Padding(0, S(16), 0, 0);
        s.Controls.Add(k);
        s.Controls.Add(status);
        Controls.Add(s);
    }
}
