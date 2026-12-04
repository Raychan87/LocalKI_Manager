namespace Local_KI_Translate;

/// <summary>
/// Kleines Übersetzungsfenster am Mauszeiger: erkannte Sprache → Zielsprache (Auswahl wird gespeichert), Übersetzung
/// live, Knöpfe Kopieren / Ersetzen / Im Fenster öffnen. Bleibt offen, bis es mit ✕ oder Esc geschlossen wird (auch wenn
/// man woanders weiterarbeitet); verschieben durch Ziehen am freien Rand.
/// Für einen Bildschirmausschnitt erkennt es zuerst den Text im Bild (dann ohne „Ersetzen“).
/// </summary>
internal sealed class Popup : Form
{
    private readonly Settings settings;
    private readonly Translator translator;
    private readonly TextRecognizer recognizer;
    private readonly Action<string, string, string> openInWindow;

    private readonly Label sourceLabel, status;
    private readonly ComboBox target;
    private readonly Button closeButton, copyButton, replaceButton, openButton;
    private readonly TextFrame output, kanji;
    private readonly Label kanjiTitle;

    private CancellationTokenSource? run;
    private string original = "";
    private IntPtr sourceWindow;
    private bool kanjiVisible, filling, canReplace = true;

    public Popup(Settings settings, LlmClient llm, TextRecognizer recognizer, Action<string, string, string> openInWindow)
    {
        this.settings = settings;
        this.recognizer = recognizer;
        this.openInWindow = openInWindow;
        translator = new Translator(llm);

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Palette.Background;
        ForeColor = Palette.Text;
        Font = Ui.BaseFont;
        AutoScaleMode = AutoScaleMode.None;
        KeyPreview = true;
        DoubleBuffered = true;
        Padding = new Padding(1);

        sourceLabel = Ui.RowLabel("", Palette.Dimmed);
        target = Ui.NewCombo(Languages.Targets.Cast<object>().ToArray());
        closeButton = Ui.NewButton("✕");
        closeButton.FlatAppearance.BorderSize = 0;
        closeButton.BackColor = Palette.Background;
        output = new TextFrame(true);
        kanjiTitle = Ui.RowLabel("Japanisch (Kanji)", Palette.Dimmed);
        kanji = new TextFrame(true);
        copyButton = Ui.NewButton("Kopieren", primary: true);
        replaceButton = Ui.NewButton("Ersetzen");
        openButton = Ui.NewButton("Im Fenster öffnen");
        status = Ui.RowLabel("", Palette.Dimmed);

        Controls.AddRange(new Control[] { sourceLabel, target, closeButton, output, kanjiTitle, kanji, copyButton, replaceButton, openButton, status });

        closeButton.Click += (_, _) => HidePopup();
        copyButton.Click += (_, _) =>
        {
            if (output.Box.TextLength == 0) return;
            try { Clipboard.SetText(output.Box.Text); SetStatus("Kopiert.", Palette.Green); }
            catch { SetStatus("Kopieren hat nicht geklappt.", Palette.Red); }
        };
        replaceButton.Click += async (_, _) => await ReplaceAsync();
        openButton.Click += (_, _) =>
        {
            run?.Cancel();
            openInWindow(original, output.Box.Text, kanjiVisible ? kanji.Box.Text : "");
            HidePopup();
        };
        target.SelectedIndexChanged += (_, _) =>
        {
            if (filling || target.SelectedItem is not Language t) return;
            settings.SetTarget(t.Code);
            Start();
        };
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; HidePopup(); }
            else if (e.Control && e.KeyCode == Keys.C && !output.Box.Focused && !kanji.Box.Focused) { e.SuppressKeyPress = true; copyButton.PerformClick(); }
        };
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ClassStyle |= 0x20000;   // CS_DROPSHADOW
            return cp;
        }
    }

    /// <summary>Freie Flächen des Fensters wirken wie eine Titelleiste: daran lässt sich das Popup verschieben.</summary>
    protected override void WndProc(ref Message m)
    {
        const int WM_NCHITTEST = 0x84, HTCLIENT = 1, HTCAPTION = 2;
        base.WndProc(ref m);
        if (m.Msg == WM_NCHITTEST && (int)m.Result == HTCLIENT) m.Result = HTCAPTION;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Dwm.TitleBar(Handle);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Palette.Accent);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    private int S(int px) => Ui.S(this, px);

    /// <summary>Popup am Punkt zeigen und den Text übersetzen.</summary>
    public void ShowAt(Point point, string text, IntPtr source)
    {
        original = text;
        sourceWindow = source;
        Open(new Rectangle(point, Size.Empty), S(12), S(18), canReplaceText: true);
        Start();
    }

    /// <summary>Popup unter dem Bildschirmausschnitt zeigen, den Text im Bild (PNG) erkennen und übersetzen.</summary>
    public async void ShowImageAt(Rectangle area, byte[] png)
    {
        run?.Cancel();
        original = "";
        sourceWindow = IntPtr.Zero;
        output.Box.Clear();
        kanji.Box.Clear();
        ShowKanji(false);
        sourceLabel.Text = "Text im Bild  →";
        Open(area, 0, S(8), canReplaceText: false);

        var cts = new CancellationTokenSource();
        run = cts;
        bool active() => ReferenceEquals(run, cts) && !cts.IsCancellationRequested;
        SetStatus("Erkenne Text …", Palette.Dimmed);
        try
        {
            string text = await recognizer.RecognizeTextAsync(png, settings.SnipOcr, settings, m => { if (active()) SetStatus(m, Palette.Dimmed); }, cts.Token);
            if (!active()) return;
            if (text.Trim().Length == 0)
            {
                output.Box.Text = recognizer.NothingFound(settings.SnipOcr);
                SetStatus("", Palette.Dimmed);
                return;
            }
            original = text;
            Start();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!ReferenceEquals(run, cts)) return;
            output.Box.Text = TextRecognizer.Describe(ex);
            SetStatus("Texterkennung fehlgeschlagen.", Palette.Red);
        }
    }

    /// <summary>Zielsprache setzen, unter (sonst über) dem Bereich platzieren und anzeigen.</summary>
    private void Open(Rectangle anchor, int dx, int dy, bool canReplaceText)
    {
        canReplace = canReplaceText;
        replaceButton.Visible = canReplaceText;
        filling = true;
        target.SelectedItem = Languages.Target(settings.TargetLanguage);
        filling = false;

        Size = new Size(S(500), S(300));
        Rectangle work = Screen.FromRectangle(anchor).WorkingArea;
        int x = Math.Clamp(anchor.Left + dx, work.Left + S(8), Math.Max(work.Left + S(8), work.Right - Width - S(8)));
        int y = anchor.Bottom + dy;
        if (y + Height > work.Bottom - S(8)) y = anchor.Top - Height - dy;
        if (y < work.Top + S(8)) y = Math.Max(work.Top + S(8), work.Bottom - Height - S(8));   // passt weder darunter noch darüber
        Location = new Point(x, y);
        Show();
        Activate();
        Native.SetForegroundWindow(Handle);
    }

    /// <summary>Kurze Meldung im Popup (z. B. „Kein markierter Text gefunden“).</summary>
    public void ShowMessage(Point point, string text)
    {
        run?.Cancel();
        original = "";
        sourceWindow = IntPtr.Zero;
        sourceLabel.Text = "";
        output.Box.Text = text;
        ShowKanji(false);
        SetStatus("", Palette.Dimmed);
        Size = new Size(S(420), S(150));
        Rectangle area = Screen.FromPoint(point).WorkingArea;
        Location = new Point(Math.Clamp(point.X + S(12), area.Left, area.Right - Width), Math.Clamp(point.Y + S(18), area.Top, area.Bottom - Height));
        Show();
        Activate();
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        Arrange();
    }

    private void Arrange()
    {
        if (status == null) return;
        int r = S(12), g = S(8), h = Ui.RowHeight(this), w = ClientSize.Width, height = ClientSize.Height;
        int sb = h;
        closeButton.SetBounds(w - r - sb, r, sb, h);
        // „Englisch →“ links, gleich daneben die Zielsprache, ganz rechts ✕
        int tw = S(190);
        int lw = Math.Min(TextRenderer.MeasureText(sourceLabel.Text, sourceLabel.Font).Width + S(6), closeButton.Left - 2 * g - tw - r);
        sourceLabel.SetBounds(r, r, Math.Max(0, lw), h);
        target.SetBounds(sourceLabel.Right + g, r, tw, h);

        int yBottom = height - r - h, x = r;
        foreach (Button b in canReplace ? new[] { copyButton, replaceButton, openButton } : new[] { copyButton, openButton })
        {
            b.SetBounds(x, yBottom, Ui.ButtonWidth(b), h);
            x = b.Right + g;
        }
        status.SetBounds(x, yBottom, Math.Max(0, w - r - x), h);

        int y2 = r + h + g, fh = Math.Max(S(40), yBottom - g - y2);
        if (kanjiVisible)
        {
            int kh = Math.Min(S(70), fh / 3), th = S(22);
            output.SetBounds(r, y2, w - 2 * r, fh - kh - th);
            kanjiTitle.SetBounds(r, output.Bottom, w - 2 * r, th);
            kanji.SetBounds(r, kanjiTitle.Bottom, w - 2 * r, kh);
        }
        else output.SetBounds(r, y2, w - 2 * r, fh);
    }

    private void ShowKanji(bool on)
    {
        kanjiVisible = on;
        kanjiTitle.Visible = kanji.Visible = on;
        Arrange();
    }

    private async void Start()
    {
        run?.Cancel();
        output.Box.Clear();
        kanji.Box.Clear();
        if (original.Trim().Length == 0) return;
        var cts = new CancellationTokenSource();
        run = cts;
        bool active() => ReferenceEquals(run, cts) && !cts.IsCancellationRequested;

        Language? source = Languages.Detect(original);
        Language chosen = Languages.Target(settings.TargetLanguage);
        Language effective = Languages.EffectiveTarget(source, chosen, Languages.Target(settings.PrimaryLanguage), Languages.Target(settings.SecondaryLanguage));
        sourceLabel.Text = (source?.Name ?? "Sprache automatisch") + "  →" + (effective != chosen ? $"  {effective.Display} (schon {source!.Name})" : "");
        ShowKanji(effective.Code == Languages.RomajiCode && source?.Code != "ja");
        SetStatus("Übersetze …", Palette.Dimmed);
        try
        {
            await translator.TranslateAsync(new TranslationJob(original, source, effective, settings.Model, settings.Format),
                s => { if (active()) TextFields.Append(output.Box, s); },
                s => { if (active()) TextFields.Append(kanji.Box, s); },
                m => { if (active()) SetStatus(m, Palette.Dimmed); },
                cts.Token);
            if (active()) SetStatus("", Palette.Dimmed);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (ReferenceEquals(run, cts)) SetStatus(Errors.Describe(ex), Palette.Red);
        }
    }

    private async Task ReplaceAsync()
    {
        string text = output.Box.Text;
        if (text.Length == 0 || sourceWindow == IntPtr.Zero) return;
        run?.Cancel();
        Hide();
        bool ok = await Selection.PasteAsync(sourceWindow, text);
        if (!ok)
        {
            Show();
            SetStatus("Einfügen hat nicht geklappt.", Palette.Red);
        }
    }

    private void HidePopup()
    {
        run?.Cancel();
        Hide();
    }

    private void SetStatus(string text, Color color)
    {
        status.Text = text;
        status.ForeColor = color;
    }
}
