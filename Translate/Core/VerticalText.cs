namespace Local_KI_Translate;

/// <summary>Eine senkrechte Spalte japanischer/chinesischer Schrift: ihr Rahmen, die Zeichengröße und die Zeichen von oben nach unten.</summary>
internal sealed record VerticalColumn(OcrBox Box, double CharSize, List<OcrBox> Cells);

/// <summary>
/// Senkrechter Text. Windows-OCR liest senkrechtes Japanisch nicht: es liefert nur Bruchstücke aus ein bis drei Zeichen,
/// die untereinanderstehen. Aus diesen Bruchstücken wird die Spalte bestimmt (über die Bildpunkte bis zu ihrem Ende
/// verlängert), in einzelne Zeichen zerschnitten und waagerecht neu zusammengesetzt – diesen Streifen liest die OCR dann.
/// Außerdem: gedrehte lateinische Schrift (z. B. „Chapter.01“ am Seitenrand) erkennt die OCR, liefert aber einen hohen,
/// schmalen Kasten – solche Stellen werden ebenfalls senkrecht ins Bild geschrieben.
/// </summary>
internal static class VerticalText
{
    /// <summary>Spalten senkrechter Schrift aus den Bruchstücken der Erkennung.</summary>
    public static List<VerticalColumn> FindColumns(OcrLayout layout, PixelImage pixels)
    {
        // Bruchstücke: Zeilen mit höchstens drei Zeichen Japanisch/Chinesisch, höchstens anderthalb Zeichen breit
        var seeds = new List<OcrBox>();
        foreach (OcrLine line in layout.Lines)
        {
            string text = string.Concat(line.Words.Select(w => w.Text));
            int cjk = text.Count(TextRegions.IsCjk), letters = text.Count(char.IsLetter);
            if (cjk == 0 || cjk < letters) continue;
            OcrBox box = Union(line.Words.Select(w => w.Box));
            // Manchmal liefert die OCR die ganze Spalte als eine hohe Zeile (mit vertauschten Zeichen)
            if (cjk >= 2 && box.Height > 2.2 * box.Width) { seeds.Add(box); continue; }
            if (letters > 3) continue;
            double charSize = line.Words.Min(w => Math.Min(w.Box.Width, w.Box.Height));
            if (box.Width <= Math.Max(charSize, box.Height / Math.Max(1, cjk)) * 1.5) seeds.Add(box);
        }

        // Untereinanderstehende Bruchstücke zu Spalten verbinden (gemeinsame Breite, kleiner Abstand)
        var groups = new List<List<OcrBox>>();
        foreach (OcrBox seed in seeds.OrderBy(s => s.Y))
        {
            List<OcrBox>? group = groups.FirstOrDefault(g =>
            {
                OcrBox last = g[^1];
                double overlap = Math.Min(last.Right, seed.Right) - Math.Max(last.X, seed.X);
                double size = Math.Max(last.Width, seed.Width);
                return overlap >= 0.5 * Math.Min(last.Width, seed.Width) && seed.Y - last.Bottom < 2.5 * size;
            });
            if (group != null) group.Add(seed); else groups.Add(new List<OcrBox> { seed });
        }

        var columns = new List<VerticalColumn>();
        foreach (List<OcrBox> group in groups)
        {
            OcrBox union = Union(group);
            // Ein einzelnes Bruchstück zählt nur, wenn es schon deutlich höher als breit ist (mehrere Zeichen untereinander)
            if (group.Count < 2 && union.Height < 2.2 * union.Width) continue;
            if (Column(pixels, union) is VerticalColumn column && !columns.Any(c => c.Box.Overlaps(column.Box)))
                columns.Add(column);
        }
        return columns;
    }

    /// <summary>
    /// Spalte über die Bildpunkte bis zu ihrem Ende verlängern und in Zeichen zerschneiden; null, wenn neben der Spalte
    /// ebenso viel Schrift steht (dann sind es Bruchstücke waagerechter Zeilen, keine Spalte).
    /// </summary>
    private static VerticalColumn? Column(PixelImage pixels, OcrBox seed)
    {
        double size = seed.Width;
        int x0 = Math.Max(0, (int)Math.Floor(seed.X - size * 0.15)), x1 = Math.Min(pixels.Width - 1, (int)Math.Ceiling(seed.Right + size * 0.15));
        if (x1 - x0 < 3) return null;
        bool InkRow(int y)
        {
            for (int x = x0; x <= x1; x++) if (Dark(pixels, x, y)) return true;
            return false;
        }
        int maxGap = (int)Math.Ceiling(size * 1.2), maxLength = (int)(size * 40);
        int top = (int)seed.Y, bottom = (int)Math.Min(pixels.Height - 1, seed.Bottom);
        for (int y = top - 1, gap = 0; y >= 0 && top - y < maxLength && gap <= maxGap; y--)
        {
            if (InkRow(y)) { top = y; gap = 0; } else gap++;
        }
        for (int y = bottom + 1, gap = 0; y < pixels.Height && y - bottom < maxLength && gap <= maxGap; y++)
        {
            if (InkRow(y)) { bottom = y; gap = 0; } else gap++;
        }

        // Schrift links und rechts neben der Spalte: viel davon = waagerechte Zeilen
        int side = Math.Max(2, (int)(size * 0.6));
        int inside = Count(pixels, x0, x1, top, bottom);
        int beside = Count(pixels, x0 - side, x0 - 1, top, bottom) + Count(pixels, x1 + 1, x1 + side, top, bottom);
        if (inside == 0 || beside > inside * 0.25) return null;

        List<OcrBox> cells = Cells(pixels, x0, x1, top, bottom, size);
        if (cells.Count < 2) return null;
        return new VerticalColumn(new OcrBox(x0, top, x1 - x0 + 1, bottom - top + 1), size, cells);
    }

    /// <summary>
    /// Vom Nutzer aufgezogener senkrechter Bereich als eine Spalte (ohne Verlängern und Prüfen): Zeichengröße = Breite der
    /// Schrift darin; null, wenn keine Schrift darin ist.
    /// </summary>
    public static VerticalColumn? ManualColumn(PixelImage pixels, OcrBox box)
    {
        int x0 = Math.Max(0, (int)box.X), x1 = Math.Min(pixels.Width - 1, (int)box.Right);
        int top = Math.Max(0, (int)box.Y), bottom = Math.Min(pixels.Height - 1, (int)box.Bottom);
        if (x1 - x0 < 3 || bottom - top < 3) return null;
        (int left, int right) = InkColumns(pixels, OcrBox.FromEdges(x0, top, x1, bottom));
        if (right <= left) return null;
        double size = right - left + 1;
        List<OcrBox> cells = Cells(pixels, left, right, top, bottom, size);
        if (cells.Count == 0) return null;
        return new VerticalColumn(Union(cells), size, cells);
    }

    /// <summary>
    /// Zeichen: Folgen von Zeilen mit Schrift, zusammengefasst bis etwa zur Höhe eines Zeichens (Zeichen aus mehreren
    /// Teilen wie 三 oder 「 bleiben eins).
    /// </summary>
    private static List<OcrBox> Cells(PixelImage pixels, int x0, int x1, int top, int bottom, double size)
    {
        bool InkRow(int y)
        {
            for (int x = x0; x <= x1; x++) if (Dark(pixels, x, y)) return true;
            return false;
        }
        var runs = new List<(int Start, int End)>();
        for (int y = top, start = -1; y <= bottom + 1; y++)
        {
            bool ink = y <= bottom && InkRow(y);
            if (ink && start < 0) start = y;
            if (!ink && start >= 0) { runs.Add((start, y - 1)); start = -1; }
        }
        var cells = new List<OcrBox>();
        for (int i = 0; i < runs.Count;)
        {
            int start = runs[i].Start, end = runs[i].End;
            i++;
            while (i < runs.Count && runs[i].End - start + 1 <= size * 1.1) { end = runs[i].End; i++; }
            cells.Add(new OcrBox(x0, start, x1 - x0 + 1, end - start + 1));
        }
        return cells;
    }

    /// <summary>
    /// Die Zeichen der Spalte nebeneinander auf weißem Grund – so liest die OCR sie wie eine waagerechte Zeile.
    /// </summary>
    public static PixelImage Strip(PixelImage pixels, VerticalColumn column)
    {
        int size = (int)Math.Ceiling(column.Box.Width);
        int pad = Math.Max(2, size / 4), gap = Math.Max(1, size / 8);
        int height = size + 2 * pad;
        int width = 2 * pad + column.Cells.Sum(c => (int)Math.Ceiling(Math.Max(c.Width, c.Height)) + gap);
        var strip = new PixelImage(new byte[width * 4 * height], width * 4, width, height, pixels.Rgba);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++) strip.Set(x, y, 0xFFFFFFFF);
        int left = pad;
        foreach (OcrBox c in column.Cells)
        {
            int cw = (int)Math.Ceiling(c.Width), ch = (int)Math.Ceiling(c.Height);
            // Hoher, schmaler Strich (der senkrechte Längestrich „ー“, senkrechte Klammern): im Streifen quer legen
            (int inkLeft, int inkRight) = InkColumns(pixels, c);
            bool turn = ch > size * 0.5 && inkRight - inkLeft + 1 < ch * 0.45;
            int w = turn ? ch : cw, h = turn ? cw : ch;
            int dy = pad + Math.Max(0, (size - h) / 2);
            for (int y = 0; y < h && dy + y < height; y++)
                for (int x = 0; x < w; x++)
                {
                    // Gedreht: Zeile y des Streifens = Spalte des Originals, Spalte x = Zeile des Originals
                    int sx = (int)c.X + (turn ? y : x), sy = (int)c.Y + (turn ? x : y);
                    if (sx >= pixels.Width || sy >= pixels.Height) continue;
                    (byte r, byte g, byte b) = pixels.At(sx, sy);
                    strip.Set(left + x, dy + y, 0xFF000000u | (uint)r << 16 | (uint)g << 8 | b);
                }
            left += w + gap;
        }
        return strip;
    }

    /// <summary>
    /// Text aus dem Streifen säubern: Der senkrechte Längestrich „ー“ steht im Streifen hochkant und wird als „|“ oder „1“
    /// gelesen; die OCR trennt Japanisch mit Leerzeichen.
    /// </summary>
    public static string Clean(string text)
    {
        text = TextRecognizer.RemoveCjkSpaces(text);
        var chars = text.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
            if ("|｜丨lI1".Contains(chars[i]) && (i > 0 && TextRegions.IsCjk(chars[i - 1]) || i + 1 < chars.Length && TextRegions.IsCjk(chars[i + 1])))
                chars[i] = 'ー';
        return new string(chars).Replace(" ", "");
    }

    /// <summary>Gedrehte lateinische Schrift: mindestens drei Buchstaben, Kasten deutlich höher als breit.</summary>
    public static bool IsRotated(TextRegion b) =>
        b.Bubble == null && b.LineCount == 1 && b.Box.Height > 2.5 * b.Box.Width &&
        b.Text.Count(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z') is int latin && latin >= 3 && latin > b.Text.Count(TextRegions.IsCjk);

    private static bool Dark(PixelImage p, int x, int y)
    {
        (byte r, byte g, byte b) = p.At(x, y);
        return r * 0.299 + g * 0.587 + b * 0.114 < 140;
    }

    /// <summary>Linke und rechte Grenze der Schrift in einem Zeichen.</summary>
    private static (int Left, int Right) InkColumns(PixelImage p, OcrBox c)
    {
        int left = int.MaxValue, right = int.MinValue;
        for (int y = (int)c.Y; y < Math.Min(p.Height, (int)Math.Ceiling(c.Bottom)); y++)
            for (int x = (int)c.X; x < Math.Min(p.Width, (int)Math.Ceiling(c.Right)); x++)
                if (Dark(p, x, y)) { left = Math.Min(left, x); right = Math.Max(right, x); }
        return left > right ? (0, 0) : (left, right);
    }

    private static int Count(PixelImage p, int x0, int x1, int y0, int y1)
    {
        int n = 0;
        x0 = Math.Max(0, x0); x1 = Math.Min(p.Width - 1, x1);
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++) if (Dark(p, x, y)) n++;
        return n;
    }

    private static OcrBox Union(IEnumerable<OcrBox> boxes)
    {
        double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
        foreach (OcrBox b in boxes) { x0 = Math.Min(x0, b.X); y0 = Math.Min(y0, b.Y); x1 = Math.Max(x1, b.Right); y1 = Math.Max(y1, b.Bottom); }
        return new OcrBox(x0, y0, x1 - x0, y1 - y0);
    }
}
