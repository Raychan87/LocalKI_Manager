namespace LokalKI.Tray;

/// <summary>Kleines Statusfenster. Alles wird selbst gezeichnet (dunkel, ohne Flackern).</summary>
internal sealed class StatusFenster : Form
{
    private const TextFormatFlags Links = TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                                          TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
    private const TextFormatFlags Rechts = TextFormatFlags.Right | TextFormatFlags.VerticalCenter |
                                           TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;

    private readonly Font fKopf = new("Segoe UI Semibold", 13f);
    private readonly Font fTitel = new("Segoe UI Semibold", 9.75f);
    private readonly Font fText = new("Segoe UI", 9.5f);
    private readonly Font fKlein = new("Segoe UI", 8.5f);
    private Zustand z = new();

    // Zeichen-Position
    private Graphics? g;
    private int y, breite;

    // Leiste unten: Modell auswählen und vorladen
    private readonly Panel leiste = new() { Dock = DockStyle.Bottom, BackColor = Farben.Hintergrund };
    private readonly ComboBox auswahl = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList,
        FlatStyle = FlatStyle.Flat,
        DrawMode = DrawMode.OwnerDrawFixed,
        BackColor = Farben.Flaeche,
        ForeColor = Farben.Text,
    };
    private readonly Button laden = new() { Text = "Laden" };
    private readonly Button entladen = new() { Text = "Entladen" };

    // Kopfzeile: Chat starten und Modelle verwalten (rechts neben dem Titel)
    private readonly Button chat = new() { Text = "Chat" };
    private readonly Button modelle = new() { Text = "Modelle" };
    private readonly Button bilder = new() { Text = "Bilder" };
    private readonly Button translate = new() { Text = "Translate" };

    /// <summary>Klick auf "Chat".</summary>
    public event Action? ChatGeklickt;

    /// <summary>Klick auf "Modelle" (llama.cpp-Modelle verwalten).</summary>
    public event Action? ModelleGeklickt;

    /// <summary>Klick auf "Bilder" (Bilder &amp; Rezepte verwalten).</summary>
    public event Action? BilderGeklickt;

    /// <summary>Klick auf "Translate" (Local KI Translate starten bzw. nach vorn holen).</summary>
    public event Action? TranslateGeklickt;

    /// <summary>Klick auf eine rote neue Version: Werkzeug aktualisieren.</summary>
    public event Action<Werkzeug>? UpdateGeklickt;
    private readonly List<(Rectangle Feld, Werkzeug W)> updateFelder = new();

    /// <summary>Klick auf "Laden" bzw. "Entladen" mit der Modell-ID.</summary>
    public event Action<string>? LadenGeklickt;
    public event Action<string>? EntladenGeklickt;

    public StatusFenster(ContextMenuStrip menue, Icon icon)
    {
        Text = "Local KI Manager";
        Icon = icon;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Farben.Hintergrund;
        ForeColor = Farben.Text;
        DoubleBuffered = true;
        ContextMenuStrip = menue;
        AutoScaleMode = AutoScaleMode.None;   // skaliert wird beim Zeichnen über DeviceDpi
        ClientSize = new Size(S(520), S(420));
        SetStyle(ControlStyles.ResizeRedraw, true);

        foreach (Button b in new[] { laden, entladen, chat, modelle, bilder, translate })
        {
            b.FlatStyle = FlatStyle.Flat;
            b.Padding = Padding.Empty;
            b.TextAlign = ContentAlignment.MiddleCenter;
            b.BackColor = Farben.AkzentDunkel;
            b.ForeColor = Farben.Text;
            b.FlatAppearance.BorderColor = Farben.Akzent;
            b.Cursor = Cursors.Hand;
        }
        entladen.BackColor = chat.BackColor = modelle.BackColor = bilder.BackColor = translate.BackColor = Farben.Flaeche;
        entladen.FlatAppearance.BorderColor = chat.FlatAppearance.BorderColor = modelle.FlatAppearance.BorderColor = bilder.FlatAppearance.BorderColor =
            translate.FlatAppearance.BorderColor = Farben.Linie;
        chat.Click += (_, _) => ChatGeklickt?.Invoke();
        modelle.Click += (_, _) => ModelleGeklickt?.Invoke();
        bilder.Click += (_, _) => BilderGeklickt?.Invoke();
        translate.Click += (_, _) => TranslateGeklickt?.Invoke();
        Controls.Add(chat);
        Controls.Add(modelle);
        Controls.Add(bilder);
        Controls.Add(translate);
        auswahl.DrawItem += AuswahlZeichnen;
        laden.Click += (_, _) => { if (auswahl.SelectedItem is ModellEintrag m) LadenGeklickt?.Invoke(m.Id); };
        entladen.Click += (_, _) => { if (auswahl.SelectedItem is ModellEintrag m) EntladenGeklickt?.Invoke(m.Id); };
        auswahl.SelectedIndexChanged += (_, _) => KnoepfePruefen();
        leiste.Controls.AddRange(new Control[] { auswahl, laden, entladen });
        Controls.Add(leiste);
        LeisteAnordnen();
    }

    private void LeisteAnordnen()
    {
        int rand = S(16), luecke = S(8), bb = S(76), h = S(28);
        leiste.Height = h + S(20);
        auswahl.ItemHeight = S(20);
        auswahl.Font = fText;
        laden.Font = entladen.Font = fText;
        int w = ClientSize.Width;
        entladen.SetBounds(w - rand - bb, S(8), bb, h);
        laden.SetBounds(w - rand - 2 * bb - luecke, S(8), bb, h);
        auswahl.SetBounds(rand, S(9), Math.Max(S(80), laden.Left - luecke - rand), h);

        // "Chat", "Modelle", "Bilder" und "Translate" in der Kopfzeile hinter dem Titel: gleich breit, gleich hoch wie Laden/Entladen,
        // senkrecht mittig zum Titel (Titel wird in Kopf() bei y = S(12) gezeichnet)
        chat.Font = modelle.Font = bilder.Font = translate.Font = fText;
        Size titel = TextRenderer.MeasureText("Local KI Manager", fKopf);
        int kb = new[] { chat, modelle, bilder, translate }.Max(b => TextRenderer.MeasureText(b.Text, fText).Width) + S(20);
        int ky = S(12) + (titel.Height - h) / 2;
        chat.SetBounds(rand + titel.Width + S(4), ky, kb, h);
        modelle.SetBounds(chat.Right + S(6), ky, kb, h);
        bilder.SetBounds(modelle.Right + S(6), ky, kb, h);
        translate.SetBounds(bilder.Right + S(6), ky, kb, h);
    }

    /// <summary>Modellliste für die Auswahl aktualisieren (Auswahl bleibt erhalten).</summary>
    public void SetzeModelle(IReadOnlyList<ModellEintrag> modelle)
    {
        string? gewaehlt = (auswahl.SelectedItem as ModellEintrag)?.Id;
        if (auswahl.Items.Cast<ModellEintrag>().Select(m => m.Id).SequenceEqual(modelle.Select(m => m.Id))) return;
        auswahl.BeginUpdate();
        auswahl.Items.Clear();
        foreach (ModellEintrag m in modelle) auswahl.Items.Add(m);
        int i = modelle.ToList().FindIndex(m => m.Id == gewaehlt);
        auswahl.SelectedIndex = i >= 0 ? i : (modelle.Count > 0 ? 0 : -1);
        auswahl.EndUpdate();
        KnoepfePruefen();
    }

    private void KnoepfePruefen()
    {
        string? id = (auswahl.SelectedItem as ModellEintrag)?.Id;
        LaufendesModell? lauf = id == null ? null : z.Modelle.FirstOrDefault(m => m.Id == id);
        laden.Enabled = id != null && z.SwapLaeuft && lauf is not { Bereit: true };
        entladen.Enabled = lauf != null;
        laden.Text = lauf is { Wechselt: true } ? "lädt …" : lauf is { Bereit: true } ? "geladen" : "Laden";
    }

    private void AuswahlZeichnen(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        bool markiert = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
        using (var hg = new SolidBrush(markiert ? Farben.AkzentDunkel : Farben.Flaeche))
            e.Graphics.FillRectangle(hg, e.Bounds);
        if (auswahl.Items[e.Index] is not ModellEintrag m) return;
        bool geladen = z.Modelle.Any(x => x.Id == m.Id);
        Rectangle r = Rectangle.Inflate(e.Bounds, -S(4), 0);
        TextRenderer.DrawText(e.Graphics, (geladen ? "●  " : "") + m, e.Font ?? fText, r,
                              geladen ? Farben.Gruen : Farben.Text, Links);
    }

    private int S(float v) => (int)Math.Round(v * DeviceDpi / 96f);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Dwm.DunkleTitelleiste(Handle);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;   // nur ausblenden, das Tray-Programm läuft weiter
            Hide();
            return;
        }
        base.OnFormClosing(e);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        LeisteAnordnen();
        Invalidate();
    }

    public void PositionUntenRechts()
    {
        Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
        Location = new Point(wa.Right - Width - S(12), wa.Bottom - Height - S(12));
    }

    public void Anzeigen(Zustand neu)
    {
        z = neu;
        KnoepfePruefen();
        auswahl.Invalidate();
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            fKopf.Dispose(); fTitel.Dispose(); fText.Dispose(); fKlein.Dispose();
        }
        base.Dispose(disposing);
    }

    // ------------------------------------------------------------------ Zeichnen

    protected override void OnPaint(PaintEventArgs e)
    {
        g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        breite = ClientSize.Width;
        y = S(12);

        Kopf();
        Modelle();
        Auslastung();
        Bilder();
        TextModelle();
        Versionen();

        y += S(8);
        Abschnitt("Modell vorladen");
        g = null;

        // Höhe an den Inhalt anpassen (wächst nach oben, damit das Fenster am Rand bleibt)
        int soll = y + leiste.Height;   // Platz für die Leiste unten
        if (Math.Abs(soll - ClientSize.Height) > S(2))
        {
            int unten = Bottom;
            ClientSize = new Size(ClientSize.Width, soll);
            if (Visible) Top = unten - Height;
        }
    }

    private void Kopf()
    {
        Color farbe = Farben.Von(z.Led);
        int hoehe = TextRenderer.MeasureText("Ag", fKopf).Height;
        TextRenderer.DrawText(g!, "Local KI Manager", fKopf, new Rectangle(S(16), y, breite * 2 / 3, hoehe), Farben.Text, Links);

        string status = z.Led switch
        {
            Led.Rot => "aus",
            Led.Gelb => z.SwapLaeuft ? "lädt …" : "startet …",
            Led.Blau => "rechnet",
            _ => "bereit",
        };
        Size gr = TextRenderer.MeasureText(status, fText);
        int x = breite - S(16) - gr.Width;
        TextRenderer.DrawText(g!, status, fText, new Rectangle(x, y, gr.Width, hoehe), farbe, Rechts);
        int d = S(10);
        using (var b = new SolidBrush(farbe))
            g!.FillEllipse(b, x - d - S(6), y + (hoehe - d) / 2, d, d);
        y += hoehe + S(2);

        if (z.KeyFehlt)
            Zeile("API-Key fehlt:  setx LLAMA_SWAP_KEY \"<Key>\"", null, Farben.Rot, fKlein);
    }

    private void Modelle()
    {
        Abschnitt("Modelle (llama-swap)");
        if (!z.SwapLaeuft)
        {
            Zeile(z.SwapStartet ? "llama-swap wird gestartet …" : "llama-swap ist aus", null, z.SwapStartet ? Farben.Gelb : Farben.Gedimmt);
            return;
        }
        if (z.Modelle.Count == 0)
            Zeile("kein Modell geladen – Grafikkarte frei", null, Farben.Gedimmt);
        foreach (LaufendesModell m in z.Modelle)
        {
            Color c = m.Bereit ? Farben.Gruen : m.Wechselt ? Farben.Gelb : Farben.Gedimmt;
            Zeile("●  " + m.Anzeigename, m.StatusText, Farben.Text, fText, c);
        }
        // Modelle fehlender Teile bietet llama-swap nicht an (config.aktiv.yaml) – nach Grund zusammengefasst
        foreach (var gruppe in z.Ausgeblendet.Select(a => (Id: a[..Math.Max(0, a.IndexOf(" ("))], Grund: a[(a.IndexOf(" (") + 2)..].TrimEnd(')')))
                                            .GroupBy(a => a.Grund))
            Zeile($"ausgeblendet ({gruppe.Key}): " + string.Join(", ", gruppe.Select(a => a.Id)), null, Farben.Gedimmt, fKlein);
    }

    private void Auslastung()
    {
        Abschnitt("Auslastung");
        double ram = z.RamGesamtGb > 0 ? z.RamBelegtGb / z.RamGesamtGb : 0;
        Balken("RAM", ram, $"{z.RamBelegtGb:0.0} / {z.RamGesamtGb:0} GB");
        if (z.Gpu is GpuInfo gpu)
        {
            double vram = gpu.VramGesamtMb > 0 ? (double)gpu.VramBelegtMb / gpu.VramGesamtMb : 0;
            Balken("VRAM", vram, $"{gpu.VramBelegtMb / 1024.0:0.0} / {gpu.VramGesamtMb / 1024.0:0} GB");
            Balken("GPU", gpu.Last / 100.0, $"{gpu.Last} %");
        }
        Balken("CPU", (z.CpuProzent ?? 0) / 100.0, z.CpuProzent is double cpu ? $"{cpu:0} %" : "…");
        if (z.Gpu is GpuInfo g2)
        {
            string temp = g2.Temperatur is int t ? $"{t} °C" : "– °C";
            string watt = g2.Watt is double w ? $"{w:0} W" : "– W";
            Zeile($"{g2.Name.Replace("NVIDIA ", "")}   ·   {temp}   ·   {watt}", null, Farben.Gedimmt, fKlein);
        }
        else if (z.GpuFehlt)
            Zeile("Grafikkarte: nvidia-smi nicht gefunden", null, Farben.Gedimmt, fKlein);
    }

    private void Bilder()
    {
        Abschnitt("Bilder (ComfyUI)");
        LaufendesModell? cm = z.ComfyModell;
        if (z.ComfyFehlt)
            Zeile("ComfyUI nicht installiert (optional)", null, Farben.Gedimmt);
        else if (cm == null && z.Mcp is { Laeuft: true })
            Zeile("ComfyUI wird gleich gestartet (GPU wird frei gemacht) …", null, Farben.Gelb);
        else if (cm == null)
            Zeile("ComfyUI aus – startet automatisch beim nächsten Bild", null, Farben.Gedimmt);
        else if (!cm.Bereit) Zeile("ComfyUI " + cm.StatusText, null, Farben.Gelb);
        else if (z.Comfy is ComfyStand c)
        {
            if (c.Rechnet && c.Schritt is int s && c.Max is int mx && mx > 0)
                Balken("Schritt", (double)s / mx, $"{s} / {mx}" + (c.Durchgang > 1 ? $"  (Teil {c.Durchgang})" : ""), Farben.Blau);
            else if (c.Rechnet)
                Zeile("rechnet …", null, Farben.Blau);
            else
                Zeile("bereit – wartet auf Aufträge", null, Farben.Gruen);
            if (c.Wartend > 0)
                Zeile($"Warteschlange: {c.Wartend} weitere(r) Auftrag/Aufträge", null, Farben.Text, fKlein);
        }
        else Zeile("ComfyUI bereit", null, Farben.Gruen);

        // Bild-MCP als Dauerdienst (läuft zusammen mit llama-swap)
        if (z.ComfyFehlt)
            Zeile("Bild-MCP aus – ComfyUI ist nicht installiert (optional, siehe Versionen)", null, Farben.Gedimmt, fKlein);
        else if (z.McpDienstFehler != null)
            Zeile($"Bild-MCP (Port {BildMcp.Port}):  " + z.McpDienstFehler, null, Farben.Rot, fKlein);
        else if (z.McpDienstBereit)
            Zeile($"Bild-MCP bereit  ·  Port {BildMcp.Port}", null, Farben.Gedimmt, fKlein);
        else if (z.McpDienstLaeuft)
            Zeile("Bild-MCP startet …", null, Farben.Gelb, fKlein);
        else
            Zeile("Bild-MCP aus (startet mit llama-swap)", null, Farben.Gedimmt, fKlein);

        // Rezept aus comfy-mcp
        McpStand? r = z.Mcp;
        if (r == null) return;
        y += S(4);
        if (r.Laeuft)
        {
            Zeile("Rezept:  " + r.Rezept, "läuft " + Zeitangabe.Dauer(DateTime.Now - r.Start), Farben.Akzent, fText, Farben.Akzent);
        }
        else if (r.Zustand == "fertig")
        {
            string dauer = r.Ende is DateTime ende ? $"{(int)(ende - r.Start).TotalSeconds} s" : "";
            Zeile("Zuletzt:  " + r.Rezept, $"{dauer}  ·  {Zeitangabe.Vor(r.Ende ?? r.Start)}", Farben.Text, fText, Farben.Gedimmt);
        }
        else if (r.Zustand == "fehler")
        {
            Zeile("Fehler:  " + r.Rezept, Zeitangabe.Vor(r.Ende ?? r.Start), Farben.Rot, fText, Farben.Gedimmt);
            if (!string.IsNullOrEmpty(r.Fehler)) Zeile(r.Fehler, null, Farben.Rot, fKlein);
        }
        else if (r.Haengt)
        {
            Zeile("Rezept:  " + r.Rezept, "keine Rückmeldung", Farben.Gelb, fText, Farben.Gelb);
        }

        if (r.Modelle.Length > 0) Zeile("Modell:  " + string.Join(", ", r.Modelle), null, Farben.Gedimmt, fKlein);
        var extra = new List<string>();
        if (r.Loras.Length > 0) extra.Add("LoRA: " + string.Join(", ", r.Loras));
        if (!string.IsNullOrEmpty(r.Stil) && r.Stil != "ohne") extra.Add("Stil: " + r.Stil);
        if (!string.IsNullOrEmpty(r.Figur) && r.Figur != "keine") extra.Add("Figur: " + r.Figur);
        if (extra.Count > 0) Zeile(string.Join("   ·   ", extra), null, Farben.Gedimmt, fKlein);
        var info = new List<string>();
        if (!string.IsNullOrEmpty(r.Groesse)) info.Add(r.Groesse.Replace("Groesse ", ""));
        if (!string.IsNullOrEmpty(r.Seed)) info.Add("Seed " + r.Seed);
        if (info.Count > 0) Zeile(string.Join("   ·   ", info), null, Farben.Gedimmt, fKlein);
    }

    private void TextModelle()
    {
        if (z.TextLive is TextLive l)
        {
            Abschnitt("Text (läuft)");
            string status = l.Phase == "Antwort" ? "schreibt …" : "liest den Prompt …";
            if (l.Warteschlange > 0) status += $"  ·  {l.Warteschlange} warten";
            Zeile(l.Modell, status, Farben.Text, fText, Farben.Akzent);

            if (l.PromptGesamt is int gesamt && gesamt > 0)
            {
                if (l.Phase == "Antwort" || l.PromptGelesen is int)
                {
                    int gelesen = l.Phase == "Antwort" ? gesamt : Math.Min(l.PromptGelesen ?? 0, gesamt);
                    Balken("Prompt", (double)gelesen / gesamt, $"{gelesen:N0} / {gesamt:N0}", Farben.Blau);
                }
                else Zeile("Prompt", $"{gesamt:N0} Token", Farben.Gedimmt, fText, Farben.Text);   // Fortschritt liefert die Engine nicht
            }
            var prompt = new List<string>();
            if (l.PromptTokS is double ps) prompt.Add((l.Phase == "Antwort" ? "ca. " : "") + $"{ps:N0} Token/s");
            if (l.Wiederverwendet > 0) prompt.Add($"{l.Wiederverwendet:N0} aus Cache");
            if (prompt.Count > 0) Zeile("Prompt lesen", string.Join("  ·  ", prompt), Farben.Gedimmt, fKlein, Farben.Text);

            if (l.Phase == "Antwort")
                Zeile($"Antwort   {l.Erzeugt:N0} Token", l.TokS is double ts ? $"{ts:0.0} Token/s" : "…",
                      Farben.Text, fText, Farben.Akzent);
            var info = new List<string>();
            if (l.TokSMittel is double mittel) info.Add($"Mittel {mittel:0.0} Token/s");
            if (l.Sekunden is double sek) info.Add("läuft " + Zeitangabe.Dauer(TimeSpan.FromSeconds(sek)));
            if (info.Count > 0) Zeile(string.Join("   ·   ", info), null, Farben.Gedimmt, fKlein);
            return;
        }

        Abschnitt("Text (letzte Anfrage)");
        if (z.TextLetzte is TextLetzte e)
        {
            Zeile(e.Modell, Zeitangabe.Vor(e.Ende), Farben.Text, fText, Farben.Gedimmt);
            string prompt = $"Prompt lesen   {e.PromptTokens:N0} Token";
            if (e.Wiederverwendet > 0) prompt += $" ({e.Wiederverwendet:N0} aus Cache)";
            if (e.PromptSek is double ps) prompt += $"  ·  {ps:0.0} s";
            Zeile(prompt, e.PromptTokS is double pts ? $"{pts:N0} Token/s" : "–", Farben.Gedimmt, fKlein, Farben.Text);
            string antwort = $"Antwort   {e.Ausgabe:N0} Token";
            if (e.AntwortSek is double asek) antwort += $"  ·  {asek:0.0} s";
            Zeile(antwort, e.TokS is double ts ? $"{ts:0.0} Token/s" : "–", Farben.Gedimmt, fText, Farben.Akzent);
        }
        else if (z.TokenNichtVerfuegbar)
            Zeile("llama-swap liefert keine Token-Werte (/api/metrics/activity fehlt)", null, Farben.Gedimmt, fKlein);
        else
            Zeile(z.SwapLaeuft ? "noch keine Anfrage" : "–", null, Farben.Gedimmt);
    }

    private void Versionen()
    {
        Abschnitt("Versionen");
        updateFelder.Clear();
        if (z.Versionen.Count == 0 || z.VersionenGeprueft == DateTime.MinValue)
        {
            Zeile("wird geprüft …", null, Farben.Gedimmt, fKlein);
            return;
        }
        foreach (VersionsZeile v in z.Versionen)
        {
            int h = TextRenderer.MeasureText("Ag", fText).Height + S(2);
            bool fehlt = !Updater.Vorhanden(v.Werkzeug);
            string inst = fehlt ? (Updater.Pflicht(v.Werkzeug) ? "fehlt" : "fehlt (optional)") : v.Installiert ?? "?";
            int rechtsX = breite - S(16);
            if (z.UpdateLaeuft == v.Werkzeug)
            {
                string t = z.UpdateText ?? "wird aktualisiert …";
                int tw = Math.Min(TextRenderer.MeasureText(t, fKlein).Width, breite - S(140));
                TextRenderer.DrawText(g!, t, fKlein, new Rectangle(rechtsX - tw, y, tw, h), Farben.Gelb, Rechts | TextFormatFlags.EndEllipsis);
                rechtsX -= tw + S(10);
            }
            else if (v.Neu != null || fehlt)
            {
                string t = fehlt ? "→ installieren" : "→ " + v.Neu + " (Update)";
                Size gr = TextRenderer.MeasureText(t, fText);
                var feld = new Rectangle(rechtsX - gr.Width, y, gr.Width, h);
                TextRenderer.DrawText(g!, t, fText, feld, Farben.Rot, Rechts);
                using (var p = new Pen(Farben.Rot, 1))
                    g!.DrawLine(p, feld.Left, feld.Bottom - S(3), feld.Right, feld.Bottom - S(3));
                if (z.UpdateLaeuft == null) updateFelder.Add((feld, v.Werkzeug));
                rechtsX -= gr.Width + S(10);
            }
            Size gi = TextRenderer.MeasureText(inst, fText);
            TextRenderer.DrawText(g!, inst, fText, new Rectangle(rechtsX - gi.Width, y, gi.Width, h),
                                  fehlt ? (Updater.Pflicht(v.Werkzeug) ? Farben.Rot : Farben.Gedimmt)
                                        : v.Neu == null ? Farben.Gruen : Farben.Text, Rechts);
            TextRenderer.DrawText(g!, v.Name, fText, new Rectangle(S(16), y, S(110), h), Farben.Text, Links);
            y += h;
            if (v.Fehler != null && v.Installiert == null && !fehlt)
                Zeile(v.Fehler, null, Farben.Gedimmt, fKlein);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Cursor = updateFelder.Any(f => f.Feld.Contains(e.Location)) ? Cursors.Hand : Cursors.Default;
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left) return;
        foreach (var (feld, w) in updateFelder)
            if (feld.Contains(e.Location)) { UpdateGeklickt?.Invoke(w); return; }
    }

    // ------------------------------------------------------------------ Bausteine

    private void Abschnitt(string titel)
    {
        y += S(12);
        int h = TextRenderer.MeasureText("Ag", fTitel).Height;
        TextRenderer.DrawText(g!, titel.ToUpperInvariant(), fTitel, new Rectangle(S(16), y, breite - S(32), h), Farben.Akzent, Links);
        y += h;
        using (var p = new Pen(Farben.Linie, 1))
            g!.DrawLine(p, S(16), y + S(2), breite - S(16), y + S(2));
        y += S(6);
    }

    private void Zeile(string links, string? rechts, Color farbe, Font? schrift = null, Color? rechtsFarbe = null)
    {
        Font f = schrift ?? fText;
        int h = TextRenderer.MeasureText("Ag", f).Height + S(2);
        int rechtsBreite = 0;
        if (!string.IsNullOrEmpty(rechts))
        {
            rechtsBreite = TextRenderer.MeasureText(rechts, f).Width;
            TextRenderer.DrawText(g!, rechts, f, new Rectangle(breite - S(16) - rechtsBreite, y, rechtsBreite, h),
                                  rechtsFarbe ?? farbe, Rechts);
        }
        int w = breite - S(32) - (rechtsBreite > 0 ? rechtsBreite + S(10) : 0);
        TextRenderer.DrawText(g!, links, f, new Rectangle(S(16), y, Math.Max(10, w), h), farbe, Links);
        y += h;
    }

    private void Balken(string name, double anteil, string wert, Color? farbe = null)
    {
        anteil = Math.Clamp(double.IsFinite(anteil) ? anteil : 0, 0, 1);
        int h = TextRenderer.MeasureText("Ag", fText).Height + S(4);
        int nameBreite = S(58), wertBreite = S(130);
        TextRenderer.DrawText(g!, name, fText, new Rectangle(S(16), y, nameBreite, h), Farben.Gedimmt, Links);
        TextRenderer.DrawText(g!, wert, fText, new Rectangle(breite - S(16) - wertBreite, y, wertBreite, h), Farben.Text, Rechts);

        int x0 = S(16) + nameBreite, x1 = breite - S(16) - wertBreite - S(10);
        int bh = S(8), by = y + (h - bh) / 2;
        Color c = farbe ?? (anteil >= 0.92 ? Farben.Rot : anteil >= 0.75 ? Farben.Gelb : Farben.Akzent);
        using (var hint = new SolidBrush(Farben.Flaeche))
            g!.FillRectangle(hint, x0, by, x1 - x0, bh);
        using (var voll = new SolidBrush(c))
            g!.FillRectangle(voll, x0, by, (int)Math.Round((x1 - x0) * anteil), bh);
        y += h;
    }
}
