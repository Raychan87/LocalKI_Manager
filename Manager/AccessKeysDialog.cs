namespace Local_KI_Manager;

/// <summary>
/// Zugangsschlüssel an einer Stelle: Civitai-API-Key (CIVITAI_TOKEN) und Hugging-Face-Token (HF_TOKEN) setzen – als
/// Benutzer-Umgebungsvariable (gilt auch für llama.cpp, Skripte und nach einem Neustart) und sofort für den Manager.
/// Den API-Key von llama-swap (LLAMA_SWAP_KEY) zeigt das Fenster nur an und kopiert ihn.
/// </summary>
internal sealed class AccessKeysDialog : WindowBase
{
    public static string? Read(string name)
    {
        string? w = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(w)) w = Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User);
        return string.IsNullOrWhiteSpace(w) ? null : w.Trim();
    }

    public static void Set(string name, string? val)
    {
        val = string.IsNullOrWhiteSpace(val) ? null : val.Trim();
        Environment.SetEnvironmentVariable(name, val, EnvironmentVariableTarget.User);
        Environment.SetEnvironmentVariable(name, val);   // sofort für diesen Prozess
    }

    public AccessKeysDialog(Icon icon, string swapKey) : base("Local KI Manager – Zugangsschlüssel", icon)
    {
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(S(18));

        var s = Column();
        var fields = new List<(string Name, TextBox Field)>();

        void Block(string title, string variable, string hint, string page, string pageText)
        {
            var fieldControl = Input("nicht gesetzt", S(440));
            fieldControl.UseSystemPasswordChar = true;
            fieldControl.Text = Read(variable) ?? "";
            var show = new CheckBox { Text = "anzeigen", AutoSize = true, ForeColor = ThemeColors.Dimmed, Margin = new Padding(S(8), S(4), 0, 0) };
            show.CheckedChanged += (_, _) => fieldControl.UseSystemPasswordChar = !show.Checked;
            var copy = FieldButton("Kopieren", fieldControl);
            copy.Click += (_, _) => { if (fieldControl.Text.Trim().Length > 0) Clipboard.SetText(fieldControl.Text.Trim()); };
            var link = new LinkLabel { Text = pageText, AutoSize = true, LinkColor = ThemeColors.Accent, ActiveLinkColor = ThemeColors.Text, Margin = new Padding(0, S(4), 0, 0) };
            link.LinkClicked += (_, _) => Open(page);
            s.Controls.Add(Section(title));
            s.Controls.Add(new Label { Text = hint, AutoSize = true, MaximumSize = new Size(S(640), 0), ForeColor = ThemeColors.Dimmed, Margin = new Padding(0, 0, 0, S(4)) });
            s.Controls.Add(TextLine(fieldControl, copy, show));
            s.Controls.Add(link);
            fields.Add((variable, fieldControl));
        }

        Block("Civitai (CIVITAI_TOKEN)", "CIVITAI_TOKEN",
              "Kostenlos. Nötig für LoRAs, deren Ersteller den Download nur angemeldet erlauben. Auf civitai.com anmelden → Einstellungen → „API Keys“ → „Add API key“.",
              "https://civitai.com/user/account", "API-Key auf civitai.com erzeugen");
        Block("Hugging Face (HF_TOKEN)", "HF_TOKEN",
              "Kostenlos. Nötig für Modelle mit Zugangsbeschränkung (Lizenz auf der Modellseite bestätigen). Token mit Leserecht genügt.",
              "https://huggingface.co/settings/tokens", "Token auf huggingface.co erzeugen");

        // llama-swap-Key nur anzeigen/kopieren (wird beim ersten Start erzeugt)
        var key = Input("", S(440));
        key.Text = swapKey;
        key.ReadOnly = true;
        key.UseSystemPasswordChar = true;
        var keyShow = new CheckBox { Text = "anzeigen", AutoSize = true, ForeColor = ThemeColors.Dimmed, Margin = new Padding(S(8), S(4), 0, 0) };
        keyShow.CheckedChanged += (_, _) => key.UseSystemPasswordChar = !keyShow.Checked;
        var keyCopy = FieldButton("Kopieren", key);
        keyCopy.Click += (_, _) => { if (swapKey.Length > 0) Clipboard.SetText(swapKey); };
        s.Controls.Add(Section("Local KI (LLAMA_SWAP_KEY)"));
        s.Controls.Add(new Label { Text = "Der Schlüssel für VS Code, den Chat auf dem Notebook und andere Programme. Wird hier nur angezeigt.", AutoSize = true, MaximumSize = new Size(S(640), 0), ForeColor = ThemeColors.Dimmed });
        s.Controls.Add(TextLine(key, keyCopy, keyShow));

        var status = new Label { AutoSize = true, ForeColor = ThemeColors.Dimmed, MaximumSize = new Size(S(640), 0), Margin = new Padding(0, S(10), 0, 0) };
        var ok = MakeButton("Speichern", ThemeColors.AccentDark);
        var closeButton = MakeButton("Schließen", ThemeColors.Surface);
        ok.Click += (_, _) =>
        {
            try
            {
                foreach (var (name, fieldControl) in fields) Set(name, fieldControl.Text);
                status.ForeColor = ThemeColors.Green;
                status.Text = "Gespeichert. Gilt sofort für den Manager; andere schon laufende Programme sehen es erst nach ihrem Neustart.";
            }
            catch (Exception ex) { status.ForeColor = ThemeColors.Red; status.Text = ex.Message; }
        };
        closeButton.Click += (_, _) => Close();
        CancelButton = closeButton;
        var k = TextLine(ok, closeButton);
        k.Margin = new Padding(0, S(16), 0, 0);
        s.Controls.Add(k);
        s.Controls.Add(status);
        Controls.Add(s);
    }
}
