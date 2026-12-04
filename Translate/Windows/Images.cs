using System.Drawing.Imaging;

namespace Local_KI_Translate;

/// <summary>Bilder für die Texterkennung holen (Zwischenablage, Dateien, Ziehen &amp; Ablegen) und als PNG liefern.</summary>
internal static class Images
{
    /// <summary>Dateiendungen, die als Bild gelten.</summary>
    private static readonly string[] Extensions = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff" };

    public static bool IsImageFile(string path) => Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>Bild als PNG.</summary>
    public static byte[] ToPng(Image image)
    {
        using var ms = new MemoryStream();
        image.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    /// <summary>Bilddatei als PNG; null, wenn sie sich nicht lesen lässt (z. B. WebP, das System.Drawing nicht kennt).</summary>
    public static byte[]? FromFile(string path)
    {
        try
        {
            using var image = Image.FromFile(path);
            return ToPng(image);
        }
        catch { return null; }
    }

    /// <summary>
    /// Bild aus einer Zwischenablage oder einem Ziehen &amp; Ablegen: erste Bilddatei, sonst das Bild selbst. Null = keins.
    /// Reihenfolge beim Bild: Format „PNG“ (Snipping Tool, Browser; verlustfrei), dann Bitmap. Unter .NET 10 liefert
    /// <c>GetData(DataFormats.Bitmap)</c> für fremde Bilder null – dafür gibt es <c>TryGetData&lt;Bitmap&gt;</c>.
    /// </summary>
    public static byte[]? FromData(IDataObject? data)
    {
        if (data == null) return null;
        try
        {
            if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files)
                foreach (string f in files)
                    if (IsImageFile(f) && FromFile(f) is byte[] png) return png;
        }
        catch { }
        try
        {
            if (data.GetDataPresent("PNG") && data.GetData("PNG") is MemoryStream stream)
            {
                using var image = Image.FromStream(stream);
                return ToPng(image);
            }
        }
        catch { }
        try
        {
            if (data is ITypedDataObject typed && typed.TryGetData(DataFormats.Bitmap, out Bitmap? bitmap) && bitmap != null)
                using (bitmap) return ToPng(bitmap);
            if (data.GetData(DataFormats.Bitmap) is Image image) return ToPng(image);
        }
        catch { }
        return null;
    }

    /// <summary>Enthält die Zwischenablage oder ein gezogenes Objekt ein Bild (bzw. eine Bilddatei)?</summary>
    public static bool HasImage(IDataObject? data)
    {
        if (data == null) return false;
        try
        {
            if (data.GetDataPresent(DataFormats.Bitmap)) return true;
            return data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files && files.Any(IsImageFile);
        }
        catch { return false; }
    }
}

/// <summary>Ausschnitte für das Bildmodell (Windows, System.Drawing).</summary>
internal sealed class WindowsImageTools : IImageTools
{
    public byte[] CropPng(byte[] png, OcrBox box)
    {
        using var source = new Bitmap(new MemoryStream(png));
        var area = Rectangle.Intersect(Rectangle.Round(new RectangleF((float)box.X, (float)box.Y, (float)box.Width, (float)box.Height)),
            new Rectangle(Point.Empty, source.Size));
        if (area.Width < 1 || area.Height < 1) return png;
        // Kleine Ausschnitte vergrößern (Bildmodelle lesen winzige Schrift schlecht)
        double scale = area.Height < 64 ? Math.Min(4, 64.0 / area.Height) : 1;
        using var crop = new Bitmap((int)Math.Ceiling(area.Width * scale), (int)Math.Ceiling(area.Height * scale));
        using (Graphics g = Graphics.FromImage(crop))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(source, new Rectangle(Point.Empty, crop.Size), area, GraphicsUnit.Pixel);
        }
        return Images.ToPng(crop);
    }

    public PixelImage Decode(byte[] png)
    {
        using var bitmap = new Bitmap(new MemoryStream(png));
        return Pixels(bitmap);
    }

    public byte[] Encode(PixelImage image)
    {
        using Bitmap bitmap = ToBitmap(image);
        return Images.ToPng(bitmap);
    }

    /// <summary>Alle Bildpunkte als BGRA.</summary>
    public static PixelImage Pixels(Bitmap bitmap)
    {
        using var copy = bitmap.Clone(new Rectangle(0, 0, bitmap.Width, bitmap.Height), PixelFormat.Format32bppArgb);
        BitmapData data = copy.LockBits(new Rectangle(0, 0, copy.Width, copy.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var pixels = new byte[data.Stride * copy.Height];
        System.Runtime.InteropServices.Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
        copy.UnlockBits(data);
        return new PixelImage(pixels, data.Stride, copy.Width, copy.Height);
    }

    /// <summary>Bildpunkte (BGRA) als Bild.</summary>
    public static Bitmap ToBitmap(PixelImage image)
    {
        var bitmap = new Bitmap(image.Width, image.Height, PixelFormat.Format32bppArgb);
        BitmapData data = bitmap.LockBits(new Rectangle(0, 0, image.Width, image.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        int row = image.Width * 4;
        for (int y = 0; y < image.Height; y++)
            System.Runtime.InteropServices.Marshal.Copy(image.Pixels, y * image.Stride, data.Scan0 + y * data.Stride, row);
        bitmap.UnlockBits(data);
        return bitmap;
    }
}

/// <summary>
/// Übersetzung ins Bild schreiben: In Sprechblasen wird die Schrift gelöscht (der Umriss bleibt) und die Übersetzung in die
/// Form der Blase eingepasst. Jede andere Textstelle wird mit ihrer Hintergrundfarbe übermalt und die Übersetzung in der
/// Schriftfarbe hineingeschrieben – so groß wie möglich, höchstens so groß wie der Originaltext.
/// </summary>
internal static class ImageRenderer
{
    public static Bitmap Render(Bitmap original, IReadOnlyList<TextRegion> blocks)
    {
        if (!blocks.Any(b => b.Translation != null))
        {
            var copy = new Bitmap(original.Width, original.Height, PixelFormat.Format32bppArgb);
            using Graphics c = Graphics.FromImage(copy);
            c.DrawImage(original, new Rectangle(0, 0, original.Width, original.Height));
            return copy;
        }

        // Farben aus dem Original lesen (einmal alle Bildpunkte holen); im Ergebnis die Schrift in den Blasen löschen
        PixelImage source = WindowsImageTools.Pixels(original);
        byte[] pixels = source.Pixels;
        int stride = source.Stride;
        var erased = source with { Pixels = (byte[])pixels.Clone() };
        foreach (SpeechBubble bubble in blocks.Where(b => b.Translation != null && b.Bubble != null).Select(b => b.Bubble!).Distinct())
            bubble.Erase(erased);
        Bitmap result = WindowsImageTools.ToBitmap(erased);
        using Graphics g = Graphics.FromImage(result);

        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
        // Typografisch messen und zeichnen: ohne den Rand, den GDI+ sonst links und rechts zugibt (der ließ kurze Wörter umbrechen)
        double[] sizes = TextRegions.FontSizes(blocks, (t, px) =>
        {
            using var f = new Font(FamilyFor(t), (float)px, GraphicsUnit.Pixel);
            return g.MeasureString(t, f, PointF.Empty, StringFormat.GenericTypographic).Width;
        });
        for (int i = 0; i < blocks.Count; i++)
        {
            TextRegion b = blocks[i];
            if (b.Translation is null) continue;
            if (b.Vertical) { DrawVertical(g, source, b, sizes[i]); continue; }
            if (b.Bubble != null) { DrawInBubble(g, source, b, sizes[i]); continue; }
            string text = TextRegions.Flow(b.Translation);
            (uint back, uint fore) = BlockColors.Sample(pixels, stride, original.Width, original.Height, b.Box, b.LineHeight);
            OcrBox area = b.Box.Inflate(Math.Max(1, b.LineHeight * 0.15), original.Width, original.Height);
            var rect = new RectangleF((float)area.X, (float)area.Y, (float)area.Width, (float)area.Height);
            float width = (float)Math.Max(rect.Width, TextRegions.AvailableWidth(blocks, b, original.Width));
            // Die Wortkästen der Erkennung haben keinen Zeilenabstand: die Höhe darf um eine halbe Zeile überstehen
            float allowed = rect.Height + (float)b.LineHeight * 0.6f;

            string family = FamilyFor(text);
            using var format = (StringFormat)StringFormat.GenericTypographic.Clone();
            format.Alignment = b.Centered ? StringAlignment.Center : StringAlignment.Near;
            float size = (float)sizes[i], minSize = (float)TextRegions.MinReadableSize(sizes[i]);
            Font font = new(family, size, GraphicsUnit.Pixel);
            SizeF need = g.MeasureString(text, font, new SizeF(width, 100000), format);
            while (need.Height > allowed && size > minSize)
            {
                font.Dispose();
                size = Math.Max(minSize, size * 0.92f);
                font = new Font(family, size, GraphicsUnit.Pixel);
                need = g.MeasureString(text, font, new SizeF(width, 100000), format);
            }
            // Text senkrecht mittig auf der Textstelle; passt er auch in der kleinsten lesbaren Schrift nicht, beginnt er oben
            // und die Fläche wächst nach unten. Übermalt wird Textstelle und Text zusammen – das Original ist immer verdeckt.
            // Mittige Blöcke wachsen nach beiden Seiten um die Mitte des Originals
            float y = need.Height <= allowed ? rect.Y + (rect.Height - need.Height) / 2 : rect.Y;
            float center = rect.X + rect.Width / 2;
            var textRect = b.Centered
                ? new RectangleF(center - need.Width / 2 - 1, y, need.Width + 2, need.Height)
                : new RectangleF(rect.X, y, Math.Min(width, need.Width + 2), need.Height);
            var layout = b.Centered
                ? new RectangleF(center - width / 2, y, width, need.Height + 2)
                : new RectangleF(rect.X, y, width, need.Height + 2);
            RectangleF fill = RectangleF.Union(rect, textRect);
            using (var brush = new SolidBrush(Color.FromArgb((int)back))) g.FillRectangle(brush, fill);
            using (var brush = new SolidBrush(Color.FromArgb((int)fore))) g.DrawString(text, font, brush, layout, format);
            font.Dispose();
        }
        return result;
    }

    /// <summary>
    /// Das Original mit einem Rahmen um jede gefundene Textstelle (Farbe nach <see cref="TextRegion.State"/>): zeigt, was
    /// übersetzt wurde, was unverändert blieb – und durch fehlende Rahmen, was nicht gefunden wurde.
    /// </summary>
    public static Bitmap Frames(Bitmap original, IReadOnlyList<TextRegion> blocks)
    {
        var result = new Bitmap(original.Width, original.Height, PixelFormat.Format32bppArgb);
        using Graphics g = Graphics.FromImage(result);
        g.DrawImage(original, new Rectangle(0, 0, original.Width, original.Height));
        float line = (float)TextRegions.FrameWidth(original.Width, original.Height);
        foreach (TextRegion b in blocks)
        {
            OcrBox box = b.Box.Inflate(line * 1.5, original.Width, original.Height);
            using var pen = new Pen(Color.FromArgb((int)TextRegions.FrameColor(b.State)), line);
            g.DrawRectangle(pen, (float)box.X, (float)box.Y, (float)box.Width, (float)box.Height);
        }
        return result;
    }

    /// <summary>Übersetzung zeilenweise in die Blase schreiben (Lage einmal berechnet und am Block gemerkt).</summary>
    /// <summary>
    /// Senkrechte Stelle: die Übersetzung um 90° im Uhrzeigersinn gedreht (liest sich von oben nach unten), in der Spalte
    /// mittig. Passt sie auch in der kleinsten lesbaren Schrift nicht, wird sie einzeilig und läuft über das Ende der Spalte.
    /// </summary>
    private static void DrawVertical(Graphics g, PixelImage source, TextRegion b, double fontSize)
    {
        string text = TextRegions.Flow(b.Translation!);
        (uint back, uint fore) = BlockColors.Sample(source.Pixels, source.Stride, source.Width, source.Height, b.Box, b.LineHeight);
        OcrBox area = b.Box.Inflate(Math.Max(1, b.LineHeight * 0.15), source.Width, source.Height);
        float length = (float)area.Height, across = (float)area.Width * 1.15f;
        string family = FamilyFor(text);
        using var format = (StringFormat)StringFormat.GenericTypographic.Clone();
        format.Alignment = StringAlignment.Center;
        float size = (float)fontSize, minSize = (float)TextRegions.MinReadableSize(fontSize);
        Font font = new(family, size, GraphicsUnit.Pixel);
        SizeF need = g.MeasureString(text, font, new SizeF(length, 100000), format);
        while (need.Height > across && size > minSize)
        {
            font.Dispose();
            size = Math.Max(minSize, size * 0.92f);
            font = new Font(family, size, GraphicsUnit.Pixel);
            need = g.MeasureString(text, font, new SizeF(length, 100000), format);
        }
        float width = length;
        if (need.Height > across)
        {
            format.FormatFlags |= StringFormatFlags.NoWrap;
            need = g.MeasureString(text, font, PointF.Empty, format);
            width = Math.Max(length, need.Width + 2);
        }
        using (var brush = new SolidBrush(Color.FromArgb((int)back)))
            g.FillRectangle(brush, (float)area.X, (float)area.Y, (float)area.Width, (float)area.Height);
        // Mitte der Schrift: mittig in der Spalte; läuft sie über, beginnt sie oben an der Spalte
        float cx = (float)(area.X + area.Width / 2), cy = (float)(width > length ? area.Y + width / 2 : area.Y + area.Height / 2);
        var state = g.Save();
        g.TranslateTransform(cx, cy);
        g.RotateTransform(90);
        var rect = new RectangleF(-width / 2, -need.Height / 2, width, need.Height + 2);
        using (var brush = new SolidBrush(Color.FromArgb((int)back))) g.FillRectangle(brush, -width / 2, -need.Height / 2, width, need.Height);
        using (var brush = new SolidBrush(Color.FromArgb((int)fore))) g.DrawString(text, font, brush, rect, format);
        g.Restore(state);
        font.Dispose();
    }

    private static void DrawInBubble(Graphics g, PixelImage source, TextRegion b, double size)
    {
        string text = TextRegions.Flow(b.Translation!);
        string family = FamilyFor(text);
        if (b.Fitted?.Source != text)
        {
            var fonts = new Dictionary<double, Font>();
            b.Fitted = BubbleLayout.Fit(b.Bubble!, b.Box, text, size * 1.1, (t, px) =>
            {
                if (!fonts.TryGetValue(px, out Font? f)) fonts[px] = f = new Font(family, (float)px, GraphicsUnit.Pixel);
                return g.MeasureString(t, f, PointF.Empty, StringFormat.GenericTypographic).Width;
            });
            foreach (Font f in fonts.Values) f.Dispose();
        }
        BubbleText fit = b.Fitted;
        (_, uint fore) = BlockColors.Sample(source.Pixels, source.Stride, source.Width, source.Height, b.Box, b.LineHeight);
        using var font = new Font(family, (float)fit.FontSize, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(Color.FromArgb((int)fore));
        using var format = (StringFormat)StringFormat.GenericTypographic.Clone();
        format.Alignment = StringAlignment.Center;
        format.LineAlignment = StringAlignment.Center;
        format.FormatFlags |= StringFormatFlags.NoWrap;
        float span = b.Bubble!.Width * 2f;
        foreach (PlacedLine line in fit.Lines)
            g.DrawString(line.Text, font, brush, new RectangleF((float)line.CenterX - span / 2, (float)line.Top, span, (float)fit.LineHeight), format);
    }

    private static string FamilyFor(string text) => text.Any(TextRegions.IsCjk) ? "Yu Gothic UI" : "Segoe UI";
}
