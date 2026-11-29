using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace LokalKI.Tray;

internal enum Led { Rot, Gelb, Gruen, Blau }

/// <summary>Dunkles Farbschema mit Lila als Akzent.</summary>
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
    public static readonly Color Blau = Color.FromArgb(0x4B, 0x9B, 0xFF);

    public static Color Von(Led led) => led switch
    {
        Led.Rot => Rot,
        Led.Gelb => Gelb,
        Led.Blau => Blau,
        _ => Gruen,
    };
}

internal static class Icons
{
    public static Icon Basis()
    {
        try
        {
            string p = Path.Combine(Pfade.StartOrdner, "LokalKI.ico");
            if (File.Exists(p)) return new Icon(p, 32, 32);
        }
        catch { }
        try
        {
            Icon? i = Icon.ExtractAssociatedIcon(Pfade.ExePfad);
            if (i != null) return i;
        }
        catch { }
        return SystemIcons.Application;
    }

    /// <summary>Programm-Icon mit LED unten rechts.</summary>
    public static Icon MitLed(Icon basis, Color led)
    {
        const int n = 32;
        using var bmp = new Bitmap(n, n, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.Clear(Color.Transparent);
            g.DrawIcon(basis, new Rectangle(0, 0, n, n));

            var aussen = new RectangleF(n - 17, n - 17, 16, 16);
            using (var rand = new SolidBrush(Color.FromArgb(255, 16, 14, 20)))
                g.FillEllipse(rand, aussen);
            RectangleF innen = RectangleF.Inflate(aussen, -2.5f, -2.5f);
            using var pfad = new GraphicsPath();
            pfad.AddEllipse(innen);
            using var verlauf = new PathGradientBrush(pfad)
            {
                CenterColor = ControlPaint.Light(led, 0.8f),
                SurroundColors = new[] { led },
                CenterPoint = new PointF(innen.X + innen.Width * 0.38f, innen.Y + innen.Height * 0.32f),
            };
            g.FillEllipse(verlauf, innen);
        }
        return Icon.FromHandle(bmp.GetHicon());   // Handle bleibt bis Programmende gültig (nur 4 Icons)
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

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = Farben.Text;
        base.OnRenderArrow(e);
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

    /// <summary>Dunkle Titelleiste (Windows 10 ab 20H1 und Windows 11).</summary>
    public static void DunkleTitelleiste(IntPtr hwnd)
    {
        int an = 1;
        try { DwmSetWindowAttribute(hwnd, 20, ref an, sizeof(int)); } catch { }
    }
}
