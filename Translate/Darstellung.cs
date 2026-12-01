using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace LokalKI.Translate;

/// <summary>Dunkles Farbschema mit Lila als Akzent (wie Local KI Manager).</summary>
internal static class Farben
{
    public static readonly Color Hintergrund = Color.FromArgb(0x1C, 0x1A, 0x22);
    public static readonly Color Flaeche = Color.FromArgb(0x26, 0x23, 0x2E);
    public static readonly Color Linie = Color.FromArgb(0x3A, 0x35, 0x45);
    public static readonly Color Text = Color.FromArgb(0xE8, 0xE6, 0xED);
    public static readonly Color Gedimmt = Color.FromArgb(0x9A, 0x95, 0xA6);
    public static readonly Color Akzent = Color.FromArgb(0xA6, 0x6B, 0xFF);
    public static readonly Color AkzentDunkel = Color.FromArgb(0x4A, 0x33, 0x75);
    public static readonly Color Rot = Color.FromArgb(0xE5, 0x53, 0x4B);
    public static readonly Color Gelb = Color.FromArgb(0xE8, 0xC1, 0x3E);
    public static readonly Color Gruen = Color.FromArgb(0x3F, 0xC3, 0x80);
}

internal static class Icons
{
    /// <summary>Programm-Icon aus der exe (ApplicationIcon = Manager\LokalKI.ico).</summary>
    public static Icon Programm()
    {
        try
        {
            if (Environment.ProcessPath is string p && Icon.ExtractAssociatedIcon(p) is Icon i) return i;
        }
        catch { }
        return SystemIcons.Application;
    }
}

/// <summary>Dunkles Kontextmenü.</summary>
internal sealed class DunklesMenue : ToolStripProfessionalRenderer
{
    public DunklesMenue() : base(new DunkleFarben()) { RoundedEdges = false; }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? Farben.Text : Farben.Gedimmt;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        Rectangle r = e.ImageRectangle;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var stift = new Pen(Farben.Akzent, Math.Max(2f, r.Height / 8f));
        e.Graphics.DrawLines(stift, new[]
        {
            new PointF(r.Left + r.Width * 0.2f, r.Top + r.Height * 0.55f),
            new PointF(r.Left + r.Width * 0.42f, r.Top + r.Height * 0.76f),
            new PointF(r.Left + r.Width * 0.82f, r.Top + r.Height * 0.28f),
        });
    }
}

internal sealed class DunkleFarben : ProfessionalColorTable
{
    public override Color ToolStripDropDownBackground => Farben.Flaeche;
    public override Color ImageMarginGradientBegin => Farben.Flaeche;
    public override Color ImageMarginGradientMiddle => Farben.Flaeche;
    public override Color ImageMarginGradientEnd => Farben.Flaeche;
    public override Color MenuBorder => Farben.Linie;
    public override Color MenuItemBorder => Farben.AkzentDunkel;
    public override Color MenuItemSelected => Farben.AkzentDunkel;
    public override Color MenuItemSelectedGradientBegin => Farben.AkzentDunkel;
    public override Color MenuItemSelectedGradientEnd => Farben.AkzentDunkel;
    public override Color MenuItemPressedGradientBegin => Farben.AkzentDunkel;
    public override Color MenuItemPressedGradientEnd => Farben.AkzentDunkel;
    public override Color SeparatorDark => Farben.Linie;
    public override Color SeparatorLight => Farben.Linie;
    public override Color CheckBackground => Color.Transparent;
    public override Color CheckSelectedBackground => Color.Transparent;
    public override Color CheckPressedBackground => Color.Transparent;
}

internal static class Dwm
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd, string? app, string? idList);

    /// <summary>Dunkle Titelleiste (Windows 10 ab 20H1 und Windows 11).</summary>
    public static void DunkleTitelleiste(IntPtr hwnd)
    {
        int an = 1;
        try { DwmSetWindowAttribute(hwnd, 20, ref an, sizeof(int)); } catch { }
    }

    /// <summary>Dunkle Bildlaufleisten für Textfelder.</summary>
    public static void DunkleLeisten(Control c)
    {
        void Setzen() { try { SetWindowTheme(c.Handle, "DarkMode_Explorer", null); } catch { } }
        if (c.IsHandleCreated) Setzen();
        else c.HandleCreated += (_, _) => Setzen();
    }
}
