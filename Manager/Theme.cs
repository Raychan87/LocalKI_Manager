using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Local_KI_Manager;

internal enum Led { Red, Yellow, Green, Blue }

/// <summary>Dunkles Farbschema mit Lila als Akzent.</summary>
internal static class ThemeColors
{
    public static readonly Color Background = Color.FromArgb(0x1C, 0x1A, 0x22);
    public static readonly Color Surface = Color.FromArgb(0x26, 0x23, 0x2E);
    public static readonly Color Border = Color.FromArgb(0x3A, 0x35, 0x45);
    public static readonly Color Text = Color.FromArgb(0xE8, 0xE6, 0xED);
    public static readonly Color Dimmed = Color.FromArgb(0x9A, 0x95, 0xA6);
    public static readonly Color Accent = Color.FromArgb(0xA6, 0x6B, 0xFF);
    public static readonly Color AccentDark = Color.FromArgb(0x4A, 0x33, 0x75);
    public static readonly Color Red = Color.FromArgb(0xE5, 0x53, 0x4B);
    public static readonly Color Yellow = Color.FromArgb(0xE8, 0xC1, 0x3E);
    public static readonly Color Green = Color.FromArgb(0x3F, 0xC3, 0x80);
    public static readonly Color Blue = Color.FromArgb(0x4B, 0x9B, 0xFF);

    public static Color From(Led led) => led switch
    {
        Led.Red => Red,
        Led.Yellow => Yellow,
        Led.Blue => Blue,
        _ => Green,
    };
}

internal static class Icons
{
    public static Icon Base()
    {
        try
        {
            string p = Path.Combine(Paths.Manager, "LokalKI.ico");
            if (File.Exists(p)) return new Icon(p, 32, 32);
        }
        catch { }
        try
        {
            Icon? i = Icon.ExtractAssociatedIcon(Paths.ExePath);
            if (i != null) return i;
        }
        catch { }
        return SystemIcons.Application;
    }

    /// <summary>Programm-Icon mit LED unten rechts.</summary>
    public static Icon WithLed(Icon basis, Color led)
    {
        const int n = 32;
        using var bmp = new Bitmap(n, n, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.Clear(Color.Transparent);
            g.DrawIcon(basis, new Rectangle(0, 0, n, n));

            var outer = new RectangleF(n - 17, n - 17, 16, 16);
            using (var margin = new SolidBrush(Color.FromArgb(255, 16, 14, 20)))
                g.FillEllipse(margin, outer);
            RectangleF inner = RectangleF.Inflate(outer, -2.5f, -2.5f);
            using var path = new GraphicsPath();
            path.AddEllipse(inner);
            using var history = new PathGradientBrush(path)
            {
                CenterColor = ControlPaint.Light(led, 0.8f),
                SurroundColors = new[] { led },
                CenterPoint = new PointF(inner.X + inner.Width * 0.38f, inner.Y + inner.Height * 0.32f),
            };
            g.FillEllipse(history, inner);
        }
        return Icon.FromHandle(bmp.GetHicon());   // Handle bleibt bis Programmende gültig (nur 4 Icons)
    }
}

/// <summary>Dunkles Kontextmenü.</summary>
internal sealed class DarkMenu : ToolStripProfessionalRenderer
{
    public DarkMenu() : base(new DarkColors()) { RoundedEdges = false; }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? ThemeColors.Text : ThemeColors.Dimmed;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        Rectangle r = e.ImageRectangle;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(ThemeColors.Accent, Math.Max(2f, r.Height / 8f));
        e.Graphics.DrawLines(pen, new[]
        {
            new PointF(r.Left + r.Width * 0.2f, r.Top + r.Height * 0.55f),
            new PointF(r.Left + r.Width * 0.42f, r.Top + r.Height * 0.76f),
            new PointF(r.Left + r.Width * 0.82f, r.Top + r.Height * 0.28f),
        });
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = ThemeColors.Text;
        base.OnRenderArrow(e);
    }
}

internal sealed class DarkColors : ProfessionalColorTable
{
    public override Color ToolStripDropDownBackground => ThemeColors.Surface;
    public override Color ImageMarginGradientBegin => ThemeColors.Surface;
    public override Color ImageMarginGradientMiddle => ThemeColors.Surface;
    public override Color ImageMarginGradientEnd => ThemeColors.Surface;
    public override Color MenuBorder => ThemeColors.Border;
    public override Color MenuItemBorder => ThemeColors.AccentDark;
    public override Color MenuItemSelected => ThemeColors.AccentDark;
    public override Color MenuItemSelectedGradientBegin => ThemeColors.AccentDark;
    public override Color MenuItemSelectedGradientEnd => ThemeColors.AccentDark;
    public override Color MenuItemPressedGradientBegin => ThemeColors.AccentDark;
    public override Color MenuItemPressedGradientEnd => ThemeColors.AccentDark;
    public override Color SeparatorDark => ThemeColors.Border;
    public override Color SeparatorLight => ThemeColors.Border;
    public override Color CheckBackground => Color.Transparent;
    public override Color CheckSelectedBackground => Color.Transparent;
    public override Color CheckPressedBackground => Color.Transparent;
}

internal static class Dwm
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Dunkle Titelleiste (Windows 10 ab 20H1 und Windows 11).</summary>
    public static void DarkTitleBar(IntPtr hwnd)
    {
        int on = 1;
        try { DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)); } catch { }
    }
}
