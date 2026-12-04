using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;

namespace Local_KI_Translate;

/// <summary>
/// Übersetzung ins Bild schreiben (Linux, Avalonia): In Sprechblasen wird die Schrift gelöscht (der Umriss bleibt) und die
/// Übersetzung in die Form der Blase eingepasst. Jede andere Textstelle wird mit ihrer Hintergrundfarbe übermalt und die
/// Übersetzung in der Schriftfarbe hineingeschrieben – so groß wie möglich, höchstens so groß wie der Originaltext.
/// Gleiches Vorgehen wie unter Windows; Schrift ist die Standardschrift des Systems (Japanisch/Chinesisch über die
/// Ersatzschriften von Avalonia).
/// </summary>
internal static class ImageRenderer
{
    public static Bitmap Render(Bitmap original, IReadOnlyList<TextRegion> blocks)
    {
        PixelSize size = original.PixelSize;
        var result = new RenderTargetBitmap(size, new Vector(96, 96));
        // Bildpunkte des Originals (für die Farben); im Ergebnis die Schrift in den Blasen löschen
        PixelImage source = LinuxImageTools.Pixels(original);
        byte[] pixels = source.Pixels;
        int stride = source.Stride;
        var erased = source with { Pixels = (byte[])pixels.Clone() };
        foreach (SpeechBubble bubble in blocks.Where(b => b.Translation != null && b.Bubble != null).Select(b => b.Bubble!).Distinct())
            bubble.Erase(erased);
        using WriteableBitmap background = LinuxImageTools.ToBitmap(erased);

        var typeface = new Typeface(FontFamily.Default);
        double Width(string t, double px)
        {
            using var layout = new TextLayout(t, typeface, px, null);
            return layout.WidthIncludingTrailingWhitespace;
        }
        double[] sizes = TextRegions.FontSizes(blocks, Width);
        using (DrawingContext dc = result.CreateDrawingContext())
        {
            dc.DrawImage(background, new Rect(0, 0, size.Width, size.Height));
            for (int i = 0; i < blocks.Count; i++)
            {
                TextRegion b = blocks[i];
                if (b.Translation is null) continue;
                if (b.Vertical) { DrawVertical(dc, source, b, sizes[i], typeface); continue; }
                if (b.Bubble != null) { DrawInBubble(dc, source, b, sizes[i], typeface, Width); continue; }
                string text = TextRegions.Flow(b.Translation);
                (uint back, uint fore) = BlockColors.Sample(pixels, stride, size.Width, size.Height, b.Box, b.LineHeight);
                OcrBox area = b.Box.Inflate(Math.Max(1, b.LineHeight * 0.15), size.Width, size.Height);
                var rect = new Rect(area.X, area.Y, area.Width, area.Height);
                double width = Math.Max(rect.Width, TextRegions.AvailableWidth(blocks, b, size.Width));
                // Die Wortkästen der Erkennung haben keinen Zeilenabstand: die Höhe darf um eine halbe Zeile überstehen
                double allowed = rect.Height + b.LineHeight * 0.6;

                var brush = new SolidColorBrush(Color.FromUInt32(fore));
                TextAlignment align = b.Centered ? TextAlignment.Center : TextAlignment.Left;
                double fontSize = sizes[i], minSize = TextRegions.MinReadableSize(sizes[i]);
                TextLayout Layout() => new(text, typeface, fontSize, brush, align, TextWrapping.Wrap, maxWidth: width);
                TextLayout layout = Layout();
                while (layout.Height > allowed && fontSize > minSize)
                {
                    layout.Dispose();
                    fontSize = Math.Max(minSize, fontSize * 0.92);
                    layout = Layout();
                }
                // Text senkrecht mittig auf der Textstelle; passt er auch in der kleinsten lesbaren Schrift nicht, beginnt er oben
                // und die Fläche wächst nach unten. Mittige Blöcke wachsen nach beiden Seiten; übermalt wird Textstelle und Text
                double y = layout.Height <= allowed ? rect.Y + (rect.Height - layout.Height) / 2 : rect.Y;
                double center = rect.X + rect.Width / 2;
                double needWidth = layout.WidthIncludingTrailingWhitespace;
                Rect textRect = b.Centered
                    ? new Rect(center - needWidth / 2 - 1, y, needWidth + 2, layout.Height)
                    : new Rect(rect.X, y, Math.Min(width, needWidth + 2), layout.Height);
                dc.FillRectangle(new SolidColorBrush(Color.FromUInt32(back)), rect.Union(textRect));
                layout.Draw(dc, new Point(b.Centered ? center - width / 2 : rect.X, y));
                layout.Dispose();
            }
        }
        return result;
    }

    /// <summary>
    /// Das Original mit einem Rahmen um jede gefundene Textstelle (Farbe nach <see cref="TextRegion.State"/>): zeigt, was
    /// übersetzt wurde, was unverändert blieb – und durch fehlende Rahmen, was nicht gefunden wurde.
    /// </summary>
    public static Bitmap Frames(Bitmap original, IReadOnlyList<TextRegion> blocks)
    {
        PixelSize size = original.PixelSize;
        var result = new RenderTargetBitmap(size, new Vector(96, 96));
        double line = TextRegions.FrameWidth(size.Width, size.Height);
        using (DrawingContext dc = result.CreateDrawingContext())
        {
            dc.DrawImage(original, new Rect(0, 0, size.Width, size.Height));
            foreach (TextRegion b in blocks)
            {
                OcrBox box = b.Box.Inflate(line * 1.5, size.Width, size.Height);
                var pen = new Pen(new SolidColorBrush(Color.FromUInt32(TextRegions.FrameColor(b.State))), line);
                dc.DrawRectangle(null, pen, new Rect(box.X, box.Y, box.Width, box.Height));
            }
        }
        return result;
    }

    /// <summary>
    /// Senkrechte Stelle: die Übersetzung um 90° im Uhrzeigersinn gedreht (liest sich von oben nach unten), in der Spalte
    /// mittig. Passt sie auch in der kleinsten lesbaren Schrift nicht, wird sie einzeilig und läuft über das Ende der Spalte.
    /// </summary>
    private static void DrawVertical(DrawingContext dc, PixelImage source, TextRegion b, double fontSize, Typeface typeface)
    {
        string text = TextRegions.Flow(b.Translation!);
        (uint back, uint fore) = BlockColors.Sample(source.Pixels, source.Stride, source.Width, source.Height, b.Box, b.LineHeight);
        OcrBox area = b.Box.Inflate(Math.Max(1, b.LineHeight * 0.15), source.Width, source.Height);
        double length = area.Height, across = area.Width * 1.15;
        var brush = new SolidColorBrush(Color.FromUInt32(fore));
        double size = fontSize, minSize = TextRegions.MinReadableSize(fontSize);
        TextLayout Layout(TextWrapping wrap) => new(text, typeface, size, brush, TextAlignment.Center, wrap, maxWidth: length);
        TextLayout layout = Layout(TextWrapping.Wrap);
        while (layout.Height > across && size > minSize)
        {
            layout.Dispose();
            size = Math.Max(minSize, size * 0.92);
            layout = Layout(TextWrapping.Wrap);
        }
        double width = length;
        if (layout.Height > across)
        {
            layout.Dispose();
            layout = new TextLayout(text, typeface, size, brush, TextAlignment.Left, TextWrapping.NoWrap);
            width = Math.Max(length, layout.WidthIncludingTrailingWhitespace + 2);
        }
        var backBrush = new SolidColorBrush(Color.FromUInt32(back));
        dc.FillRectangle(backBrush, new Rect(area.X, area.Y, area.Width, area.Height));
        // Mitte der Schrift: mittig in der Spalte; läuft sie über, beginnt sie oben an der Spalte
        double cx = area.X + area.Width / 2, cy = width > length ? area.Y + width / 2 : area.Y + area.Height / 2;
        using (dc.PushTransform(Matrix.CreateRotation(Math.PI / 2) * Matrix.CreateTranslation(cx, cy)))
        {
            dc.FillRectangle(backBrush, new Rect(-width / 2, -layout.Height / 2, width, layout.Height));
            double x = width > length ? -width / 2 : -length / 2;
            layout.Draw(dc, new Point(x, -layout.Height / 2));
        }
        layout.Dispose();
    }

    /// <summary>Übersetzung zeilenweise in die Blase schreiben (Lage einmal berechnet und am Block gemerkt).</summary>
    private static void DrawInBubble(DrawingContext dc, PixelImage source, TextRegion b, double size, Typeface typeface,
        Func<string, double, double> width)
    {
        string text = TextRegions.Flow(b.Translation!);
        if (b.Fitted?.Source != text) b.Fitted = BubbleLayout.Fit(b.Bubble!, b.Box, text, size * 1.1, width);
        BubbleText fit = b.Fitted;
        (_, uint fore) = BlockColors.Sample(source.Pixels, source.Stride, source.Width, source.Height, b.Box, b.LineHeight);
        var brush = new SolidColorBrush(Color.FromUInt32(fore));
        foreach (PlacedLine line in fit.Lines)
        {
            using var layout = new TextLayout(line.Text, typeface, fit.FontSize, brush, TextAlignment.Left, TextWrapping.NoWrap);
            double w = layout.WidthIncludingTrailingWhitespace;
            layout.Draw(dc, new Point(line.CenterX - w / 2, line.Top + (fit.LineHeight - layout.Height) / 2));
        }
    }
}
