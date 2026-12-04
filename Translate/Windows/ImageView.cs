using System.Diagnostics;

namespace Local_KI_Translate;

/// <summary>
/// Bild im Hauptfenster: ganz sichtbar, auf die Fläche eingepasst (nie größer als 100 %), Rahmen wie die Textfelder.
/// Doppelklick öffnet das Bild in der Bildanzeige von Windows (in voller Größe).
/// </summary>
internal sealed class ImageView : Control
{
    private Image? image;

    public ImageView()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Palette.Surface;
        Cursor = Cursors.Hand;
        DoubleClick += (_, _) => OpenExternally();
    }

    /// <summary>Angezeigtes Bild; das alte wird freigegeben.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Image? Image
    {
        get => image;
        set
        {
            if (ReferenceEquals(image, value)) return;
            image?.Dispose();
            image = value;
            Invalidate();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(BackColor);
        if (image != null)
        {
            Rectangle inner = Rectangle.Inflate(ClientRectangle, -Ui.S(this, 6), -Ui.S(this, 6));
            double scale = Math.Min(1, Math.Min((double)inner.Width / image.Width, (double)inner.Height / image.Height));
            if (scale > 0)
            {
                int w = (int)(image.Width * scale), h = (int)(image.Height * scale);
                var dest = new Rectangle(inner.X + (inner.Width - w) / 2, inner.Y + (inner.Height - h) / 2, w, h);
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                g.DrawImage(image, dest);
            }
        }
        using var pen = new Pen(Palette.Border);
        g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    private void OpenExternally()
    {
        if (image == null) return;
        try
        {
            string file = Path.Combine(Path.GetTempPath(), $"Local KI Translate {DateTime.Now:yyyy-MM-dd HH-mm-ss}.png");
            image.Save(file, System.Drawing.Imaging.ImageFormat.Png);
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
        }
        catch { }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) image?.Dispose();
        base.Dispose(disposing);
    }
}
