using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Local_KI_Translate;

/// <summary>Dunkles Farbschema mit Lila als Akzent (wie Local KI Manager).</summary>
internal static class Palette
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
}

internal static class Icons
{
    /// <summary>Programm-Icon aus der exe (ApplicationIcon = Manager\LokalKI.ico).</summary>
    public static Icon App()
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
internal sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
{
    public DarkMenuRenderer() : base(new DarkColorTable()) { RoundedEdges = false; }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? Palette.Text : Palette.Dimmed;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        Rectangle r = e.ImageRectangle;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(Palette.Accent, Math.Max(2f, r.Height / 8f));
        e.Graphics.DrawLines(pen, new[]
        {
            new PointF(r.Left + r.Width * 0.2f, r.Top + r.Height * 0.55f),
            new PointF(r.Left + r.Width * 0.42f, r.Top + r.Height * 0.76f),
            new PointF(r.Left + r.Width * 0.82f, r.Top + r.Height * 0.28f),
        });
    }
}

internal sealed class DarkColorTable : ProfessionalColorTable
{
    public override Color ToolStripDropDownBackground => Palette.Surface;
    public override Color ImageMarginGradientBegin => Palette.Surface;
    public override Color ImageMarginGradientMiddle => Palette.Surface;
    public override Color ImageMarginGradientEnd => Palette.Surface;
    public override Color MenuBorder => Palette.Border;
    public override Color MenuItemBorder => Palette.AccentDark;
    public override Color MenuItemSelected => Palette.AccentDark;
    public override Color MenuItemSelectedGradientBegin => Palette.AccentDark;
    public override Color MenuItemSelectedGradientEnd => Palette.AccentDark;
    public override Color MenuItemPressedGradientBegin => Palette.AccentDark;
    public override Color MenuItemPressedGradientEnd => Palette.AccentDark;
    public override Color SeparatorDark => Palette.Border;
    public override Color SeparatorLight => Palette.Border;
    public override Color CheckBackground => Color.Transparent;
    public override Color CheckSelectedBackground => Color.Transparent;
    public override Color CheckPressedBackground => Color.Transparent;
}

/// <summary>Text an ein Textfeld anhängen, ohne dass es nach unten springt, wenn der Nutzer hochgescrollt hat.</summary>
internal static class TextFields
{
    private const int EM_GETFIRSTVISIBLELINE = 0xCE, EM_LINESCROLL = 0xB6, WM_SETREDRAW = 0x0B, SB_VERT = 1, SIF_ALL = 0x17;

    public static void Append(TextBox t, string s)
    {
        s = s.Replace("\r\n", "\n").Replace("\n", "\r\n");
        if (!t.IsHandleCreated || IsAtEnd(t)) { t.AppendText(s); return; }
        IntPtr h = t.Handle;
        int first = (int)Native.SendMessage(h, EM_GETFIRSTVISIBLELINE, 0, 0);
        int start = t.SelectionStart, length = t.SelectionLength;
        Native.SendMessage(h, WM_SETREDRAW, 0, 0);
        try
        {
            t.AppendText(s);
            t.Select(start, length);
            int now = (int)Native.SendMessage(h, EM_GETFIRSTVISIBLELINE, 0, 0);
            Native.SendMessage(h, EM_LINESCROLL, 0, first - now);
        }
        finally
        {
            Native.SendMessage(h, WM_SETREDRAW, 1, 0);
            t.Invalidate();
        }
    }

    /// <summary>Ist die letzte Zeile sichtbar (oder gibt es gar keine Bildlaufleiste)?</summary>
    private static bool IsAtEnd(TextBox t)
    {
        var si = new Native.SCROLLINFO { cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.SCROLLINFO>(), fMask = SIF_ALL };
        if (!Native.GetScrollInfo(t.Handle, SB_VERT, ref si) || si.nPage == 0) return true;
        return si.nPos + (int)si.nPage >= si.nMax;
    }
}

internal static class Dwm
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd, string? app, string? idList);

    /// <summary>Dunkle Titelleiste (Windows 10 ab 20H1 und Windows 11).</summary>
    public static void DarkTitleBar(IntPtr hwnd)
    {
        int on = 1;
        try { DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)); } catch { }
    }

    /// <summary>Dunkle Bildlaufleisten für Textfelder.</summary>
    public static void DarkScrollBars(Control c)
    {
        void Apply() { try { SetWindowTheme(c.Handle, "DarkMode_Explorer", null); } catch { } }
        if (c.IsHandleCreated) Apply();
        else c.HandleCreated += (_, _) => Apply();
    }
}
