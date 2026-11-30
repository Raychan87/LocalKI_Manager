using System.Text;
using System.Text.RegularExpressions;

namespace LokalKI.Tray;

/// <summary>
/// Was im Kopf einer GGUF-Datei steht – genug für Fähigkeiten und eine VRAM-Schätzung. Liest nur den Kopf
/// (Metadaten + Tensorliste), lokal aus der Datei oder als Stream von Hugging Face (meist wenige MB).
/// </summary>
internal sealed class GgufInfo
{
    public string Architektur = "";
    public string? Name, Groessenklasse, Vorlage;
    public int Schichten, KontextTrainiert, Embedding, Vokabular, Experten, ExpertenAktiv, FileType = -1;
    public int[] KopfKv = Array.Empty<int>();   // je Schicht (0 = keine Aufmerksamkeit, z. B. lineare Schichten)
    public int Koepfe, KeyLaenge, ValueLaenge, KvLoraRang, RopeDim, VollAufmerksamkeitAlle, SlidingWindow, SwaMuster;
    public bool[] SwaSchichten = Array.Empty<bool>();   // je Schicht: true = nur Sliding Window (kleiner KV-Cache)
    public int LoopAnzahl = 1, LoopStart, LoopEnde;    // Schichten LoopStart..LoopEnde-1 laufen mehrfach (eigener KV je Durchlauf)

    /// <summary>Nutzt Schicht l nur das Sliding Window?</summary>
    public bool IstSwa(int l) =>
        SlidingWindow > 0 && (SwaSchichten.Length > 0 ? l < SwaSchichten.Length && SwaSchichten[l] : SwaMuster > 1 && (l + 1) % SwaMuster != 0);

    /// <summary>Wie oft Schicht l je Token durchlaufen wird (Loop-Architekturen).</summary>
    public int Durchlaeufe(int l) => LoopAnzahl > 1 && l >= LoopStart && l < LoopEnde ? LoopAnzahl : 1;
    public long ParameterZahl;
    public bool IstMmproj, HatBild, HatAudio;
    public int Teile = 1;

    // Tensorgrößen in Byte
    public long Gesamt, Einbettung, Ausgabe;
    public long[] SchichtBytes = Array.Empty<long>(), ExpertenBytes = Array.Empty<long>();

    public bool IstMoe => Experten > 1;

    /// <summary>Gleiche Architektur, andere Dateigröße (andere Quantisierung): Tensorgrößen anteilig umrechnen.</summary>
    public GgufInfo Skaliert(long groesse)
    {
        var k = (GgufInfo)MemberwiseClone();
        double f = Gesamt > 0 ? (double)groesse / Gesamt : 1;
        k.Gesamt = groesse;
        k.Einbettung = (long)(Einbettung * f);
        k.Ausgabe = (long)(Ausgabe * f);
        k.SchichtBytes = SchichtBytes.Select(x => (long)(x * f)).ToArray();
        k.ExpertenBytes = ExpertenBytes.Select(x => (long)(x * f)).ToArray();
        return k;
    }
    public bool KannWerkzeuge => Vorlage != null && Regex.IsMatch(Vorlage, @"\btools\b");
    public bool KannDenken => Vorlage != null && Regex.IsMatch(Vorlage, @"<think>|enable_thinking|reasoning_content|thinking", RegexOptions.IgnoreCase);

    public string Quantisierung => FileType switch
    {
        0 => "F32", 1 => "F16", 2 => "Q4_0", 3 => "Q4_1", 7 => "Q8_0", 8 => "Q5_0", 9 => "Q5_1", 10 => "Q2_K",
        11 => "Q3_K_S", 12 => "Q3_K_M", 13 => "Q3_K_L", 14 => "Q4_K_S", 15 => "Q4_K_M", 16 => "Q5_K_S", 17 => "Q5_K_M",
        18 => "Q6_K", 19 => "IQ2_XXS", 20 => "IQ2_XS", 21 => "Q2_K_S", 22 => "IQ3_XS", 23 => "IQ3_XXS", 24 => "IQ1_S",
        25 => "IQ4_NL", 26 => "IQ3_S", 27 => "IQ3_M", 28 => "IQ2_S", 29 => "IQ2_M", 30 => "IQ4_XS", 31 => "IQ1_M",
        32 => "BF16", 36 => "TQ1_0", 37 => "TQ2_0", 38 => "MXFP4",
        _ => "",
    };

    /// <summary>Parameterzahl lesbar: "8.2B", "30B (A3B)".</summary>
    public string? ParameterText
    {
        get
        {
            if (Groessenklasse is { Length: > 0 }) return Groessenklasse;
            return ParameterZahl > 0 ? Gguf.ParameterText(ParameterZahl) : null;
        }
    }
}

internal static class Gguf
{
    private static readonly Dictionary<string, GgufInfo> cache = new(StringComparer.OrdinalIgnoreCase);

    public static string ParameterText(long n) => n >= 1e9 ? $"{n / 1e9:0.#}B" : $"{n / 1e6:0}M";

    /// <summary>Kopf einer lokalen Datei (bei geteilten Modellen Teil 1 + Größe aller Teile). null = unlesbar.</summary>
    public static GgufInfo? Lesen(string pfad)
    {
        try
        {
            var fi = new FileInfo(pfad);
            if (!fi.Exists) return null;
            string schluessel = $"{fi.FullName}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
            lock (cache) if (cache.TryGetValue(schluessel, out GgufInfo? alt)) return alt;
            long gesamt = fi.Length;
            Match teil = Regex.Match(fi.Name, @"^(.*)-\d{5}-of-(\d{5})\.gguf$", RegexOptions.IgnoreCase);
            if (teil.Success)
                gesamt = Directory.GetFiles(fi.DirectoryName!, $"{teil.Groups[1].Value}-*-of-{teil.Groups[2].Value}.gguf").Sum(f => new FileInfo(f).Length);
            using var fs = new FileStream(pfad, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16);
            GgufInfo g = Parsen(fs, fi.Length, gesamt);
            lock (cache) cache[schluessel] = g;
            return g;
        }
        catch { return null; }
    }

    /// <summary>Kopf aus einem Stream (z. B. HTTP); teilGroesse = Größe dieser Datei, gesamt = alle Teile.</summary>
    public static GgufInfo Parsen(Stream s, long teilGroesse, long gesamt)
    {
        var r = new Leser(s);
        if (r.U32() != 0x46554747) throw new InvalidDataException("keine GGUF-Datei");
        uint version = r.U32();
        if (version < 2) throw new InvalidDataException("GGUF-Version 1 wird nicht unterstützt");
        long tensoren = (long)r.U64();
        long kvAnzahl = (long)r.U64();

        var werte = new Dictionary<string, object?>(StringComparer.Ordinal);
        var g = new GgufInfo { Gesamt = gesamt };
        for (long i = 0; i < kvAnzahl; i++)
        {
            string key = r.Text();
            uint typ = r.U32();
            // Große Arrays (Tokenizer) nur zählen bzw. überspringen
            if (typ == 9)
            {
                uint et = r.U32();
                long n = (long)r.U64();
                if (key == "tokenizer.ggml.tokens") g.Vokabular = (int)n;
                if (et is 4 or 5 && n <= 4096) { var a = new int[n]; for (int k = 0; k < n; k++) a[k] = (int)r.U32(); werte[key] = a; }
                else if (et == 7 && n <= 4096) { var a = new bool[n]; for (int k = 0; k < n; k++) a[k] = r.U8() != 0; werte[key] = a; }
                else for (long k = 0; k < n; k++) r.Ueberspringen(et);
                continue;
            }
            werte[key] = r.Wert(typ);
        }

        string arch = werte.GetValueOrDefault("general.architecture") as string ?? "";
        g.Architektur = arch;
        g.Name = werte.GetValueOrDefault("general.name") as string;
        g.Groessenklasse = werte.GetValueOrDefault("general.size_label") as string;
        g.Vorlage = werte.GetValueOrDefault("tokenizer.chat_template") as string;
        g.FileType = Ganz(werte.GetValueOrDefault("general.file_type")) ?? -1;
        g.Teile = Ganz(werte.GetValueOrDefault("split.count")) ?? 1;
        g.IstMmproj = arch == "clip";
        g.HatBild = werte.GetValueOrDefault("clip.has_vision_encoder") is true;
        g.HatAudio = werte.GetValueOrDefault("clip.has_audio_encoder") is true;
        if (g.IstMmproj && !g.HatAudio && !werte.ContainsKey("clip.has_vision_encoder")) g.HatBild = true;

        int? A(string k) => Ganz(werte.GetValueOrDefault($"{arch}.{k}"));
        g.Schichten = A("block_count") ?? 0;
        g.KontextTrainiert = A("context_length") ?? 0;
        g.Embedding = A("embedding_length") ?? 0;
        g.Experten = A("expert_count") ?? 0;
        g.ExpertenAktiv = A("expert_used_count") ?? 0;
        g.KvLoraRang = A("attention.kv_lora_rank") ?? 0;
        g.RopeDim = A("rope.dimension_count") ?? 0;
        g.VollAufmerksamkeitAlle = A("full_attention_interval") ?? 0;
        g.SlidingWindow = A("attention.sliding_window") ?? 0;
        object? muster = werte.GetValueOrDefault($"{arch}.attention.sliding_window_pattern");
        if (muster is bool[] swa) g.SwaSchichten = swa;
        else g.SwaMuster = Ganz(muster) ?? (arch.StartsWith("gemma3") ? 6 : arch == "gemma2" ? 2 : 0);
        g.LoopAnzahl = Math.Max(1, A("loop.count") ?? 1);
        g.LoopStart = A("loop.start") ?? 0;
        g.LoopEnde = A("loop.end") ?? 0;

        object? koepfe = werte.GetValueOrDefault($"{arch}.attention.head_count");
        g.Koepfe = koepfe is int[] ka ? ka.DefaultIfEmpty(0).Max() : Ganz(koepfe) ?? 0;
        object? kv = werte.GetValueOrDefault($"{arch}.attention.head_count_kv");
        g.KopfKv = new int[Math.Max(0, g.Schichten)];
        for (int i = 0; i < g.KopfKv.Length; i++)
            g.KopfKv[i] = kv is int[] arr ? (i < arr.Length ? arr[i] : 0) : Ganz(kv) ?? g.Koepfe;
        int kopfDim = g.Koepfe > 0 ? g.Embedding / g.Koepfe : 128;
        g.KeyLaenge = A("attention.key_length") ?? kopfDim;
        g.ValueLaenge = A("attention.value_length") ?? kopfDim;

        // Tensorliste: Namen, Typ, Offset → Größen über die Abstände
        var liste = new List<(string Name, ulong Offset, long Elemente)>();
        for (long t = 0; t < tensoren; t++)
        {
            string name = r.Text();
            uint dims = r.U32();
            long el = 1;
            for (int d = 0; d < dims; d++) el *= (long)r.U64();
            r.U32();   // Typ
            liste.Add((name, r.U64(), el));
        }
        long ausrichtung = Ganz(werte.GetValueOrDefault("general.alignment")) ?? 32;
        long datenStart = (r.Position + ausrichtung - 1) / ausrichtung * ausrichtung;
        liste.Sort((a, b) => a.Offset.CompareTo(b.Offset));

        g.ParameterZahl = liste.Sum(t => t.Elemente);
        var schicht = new long[Math.Max(1, g.Schichten)];
        var experten = new long[schicht.Length];
        long gesehen = 0, inSchichten = 0, extraSchichten = 0;
        for (int i = 0; i < liste.Count; i++)
        {
            long ende = i + 1 < liste.Count ? (long)liste[i + 1].Offset : teilGroesse - datenStart;
            long b = Math.Max(0, ende - (long)liste[i].Offset);
            gesehen += b;
            string n = liste[i].Name;
            Match m = Regex.Match(n, @"^blk\.(\d+)\.");
            if (m.Success)
            {
                int l = int.Parse(m.Groups[1].Value);
                if (l < schicht.Length) { schicht[l] += b; if (n.Contains("_exps")) experten[l] += b; inSchichten += b; }
                else extraSchichten += b;   // z. B. MTP-/NextN-Schichten: liegen bei voller Auslagerung auf der GPU
            }
            else if (n.StartsWith("token_embd")) g.Einbettung += b;
            else g.Ausgabe += b;   // output, output_norm, …
        }
        g.Ausgabe += extraSchichten;

        // Geteilte Dateien: Teil 1 kennt nicht alle Tensoren → den Rest gleichmäßig auf die Schichten verteilen
        long rest = gesamt - gesehen;
        if (rest > 0 && g.Schichten > 0 && g.Teile > 1)
        {
            int ungesehen = schicht.Count(x => x == 0);
            double expAnteil = inSchichten > 0 ? (double)experten.Sum() / inSchichten : 0;
            long proSchicht = rest / Math.Max(1, ungesehen);
            for (int l = 0; l < schicht.Length; l++)
                if (schicht[l] == 0) { schicht[l] = proSchicht; experten[l] = (long)(proSchicht * expAnteil); }
        }
        else if (g.Schichten == 0) schicht[0] = gesamt;
        g.SchichtBytes = schicht;
        g.ExpertenBytes = experten;
        return g;
    }

    private static int? Ganz(object? o) => o switch
    {
        int i => i, long l => (int)Math.Min(int.MaxValue, l), uint u => (int)Math.Min(int.MaxValue, u),
        ulong ul => (int)Math.Min(int.MaxValue, ul), short s => s, ushort us => us, byte b => b, sbyte sb => sb,
        _ => null,
    };

    /// <summary>Kleiner Binärleser, der auch auf nicht-suchbaren Streams (HTTP) funktioniert.</summary>
    private sealed class Leser
    {
        private readonly Stream s;
        private readonly byte[] puffer = new byte[8];
        public long Position { get; private set; }
        public Leser(Stream s) { this.s = s; }

        private void Fuellen(byte[] ziel, int n)
        {
            int gelesen = 0;
            while (gelesen < n)
            {
                int k = s.Read(ziel, gelesen, n - gelesen);
                if (k <= 0) throw new EndOfStreamException("GGUF-Kopf unvollständig");
                gelesen += k;
            }
            Position += n;
        }

        public byte U8() { Fuellen(puffer, 1); return puffer[0]; }
        public uint U32() { Fuellen(puffer, 4); return BitConverter.ToUInt32(puffer, 0); }
        public ulong U64() { Fuellen(puffer, 8); return BitConverter.ToUInt64(puffer, 0); }

        public void Weiter(long n)
        {
            if (s.CanSeek) { s.Seek(n, SeekOrigin.Current); Position += n; return; }
            var tmp = new byte[Math.Min(n, 1 << 16)];
            while (n > 0) { int k = (int)Math.Min(n, tmp.Length); Fuellen(tmp, k); n -= k; }
        }

        public string Text()
        {
            long n = (long)U64();
            if (n > 64 << 20) throw new InvalidDataException("GGUF-Text zu lang");
            var b = new byte[n];
            Fuellen(b, (int)n);
            return Encoding.UTF8.GetString(b);
        }

        private static int Breite(uint typ) => typ switch { 0 or 1 or 7 => 1, 2 or 3 => 2, 4 or 5 or 6 => 4, 10 or 11 or 12 => 8, _ => -1 };

        public void Ueberspringen(uint typ)
        {
            int b = Breite(typ);
            if (b > 0) { Weiter(b); return; }
            if (typ == 8) { Weiter((long)U64()); return; }
            if (typ == 9) { uint et = U32(); long n = (long)U64(); for (long i = 0; i < n; i++) Ueberspringen(et); return; }
            throw new InvalidDataException("unbekannter GGUF-Typ " + typ);
        }

        public object? Wert(uint typ)
        {
            switch (typ)
            {
                case 0: return U8();
                case 1: return (sbyte)U8();
                case 2: Fuellen(puffer, 2); return BitConverter.ToUInt16(puffer, 0);
                case 3: Fuellen(puffer, 2); return BitConverter.ToInt16(puffer, 0);
                case 4: return U32();
                case 5: return (int)U32();
                case 6: return BitConverter.UInt32BitsToSingle(U32());
                case 7: return U8() != 0;
                case 8: return Text();
                case 10: return U64();
                case 11: return (long)U64();
                case 12: return BitConverter.UInt64BitsToDouble(U64());
                default: Ueberspringen(typ); return null;
            }
        }
    }
}

/// <summary>Geschätzter Speicherbedarf in Byte, aufgeteilt nach Grafikkarte und Arbeitsspeicher.</summary>
internal sealed record Schaetzung(long Gewichte, long Kontext, long Puffer, long Bild, long GewichteRam, long KontextRam)
{
    public long Gpu => Gewichte + Kontext + Puffer + Bild;
    public long Ram => GewichteRam + KontextRam;
}

internal static class VramSchaetzung
{
    /// <summary>Byte je Element für die KV-Cache-Typen von llama.cpp.</summary>
    public static double CacheBytes(string typ) => typ.ToLowerInvariant() switch
    {
        "f32" => 4, "f16" or "bf16" => 2, "q8_0" => 34 / 32.0, "q5_1" => 24 / 32.0, "q5_0" => 22 / 32.0,
        "q4_1" => 20 / 32.0, "q4_0" or "iq4_nl" => 18 / 32.0, _ => 2,
    };

    /// <summary>
    /// ngl: Schichten auf der GPU (≥ Schichten+1 = alles, 0 = nur CPU); cpuMoe: Experten der ersten N Schichten im RAM.
    /// Grob nach llama.cpp: Einbettung bleibt im RAM, Ausgabe-Schicht kommt bei voller Auslagerung mit, KV-Cache dort, wo die Schicht liegt.
    /// </summary>
    public static Schaetzung Berechnen(GgufInfo g, int kontext, int ngl, int cpuMoe, string ctk, string ctv, bool flashAttn, long mmproj, bool nurCpu)
    {
        int n = Math.Max(1, g.Schichten);
        if (nurCpu) ngl = 0;
        int aufGpu = Math.Clamp(ngl, 0, n);
        int erste = n - aufGpu;   // Schichten erste..n-1 liegen auf der GPU
        bool ausgabeGpu = ngl > n;

        long gew = 0, gewRam = g.Einbettung;
        for (int l = 0; l < g.SchichtBytes.Length; l++)
        {
            long b = g.SchichtBytes[l], exp = l < g.ExpertenBytes.Length ? g.ExpertenBytes[l] : 0;
            if (l >= erste)
            {
                if (l < cpuMoe) { gew += b - exp; gewRam += exp; }
                else gew += b;
            }
            else gewRam += b;
        }
        if (ausgabeGpu) gew += g.Ausgabe; else gewRam += g.Ausgabe;

        // KV-Cache je Schicht
        double bk = CacheBytes(ctk), bv = CacheBytes(ctv);
        double kv = 0, kvRam = 0;
        for (int l = 0; l < n; l++)
        {
            double proToken;
            if (g.KvLoraRang > 0) proToken = (g.KvLoraRang + g.RopeDim) * bk;   // MLA (DeepSeek): komprimierter Cache
            else
            {
                int kvk = l < g.KopfKv.Length ? g.KopfKv[l] : g.Koepfe;
                if (g.VollAufmerksamkeitAlle > 1 && (l + 1) % g.VollAufmerksamkeitAlle != 0) kvk = 0;   // lineare Schichten
                proToken = kvk * (g.KeyLaenge * bk + g.ValueLaenge * bv);
            }
            int ctx = g.IstSwa(l) ? Math.Min(kontext, g.SlidingWindow + 512) : kontext;
            double b = proToken * ctx * g.Durchlaeufe(l);
            if (l >= erste) kv += b; else kvRam += b;
        }

        long puffer = 0;
        if (aufGpu > 0 || ausgabeGpu)
        {
            // Rechenpuffer: Logits für einen Batch (512) + Grundbedarf; ohne Flash Attention die Aufmerksamkeitsmatrix
            puffer = 300L << 20;                                     // CUDA-Kontext
            puffer += 200L << 20;
            if (ausgabeGpu) puffer += (long)g.Vokabular * 512 * 4;
            if (!flashAttn) puffer += (long)Math.Max(1, g.Koepfe) * kontext * 512 * 4;   // KQ-Matrix f32
        }
        long bild = mmproj > 0 && !nurCpu ? mmproj + (150L << 20) : 0;
        long bildRam = mmproj > 0 && nurCpu ? mmproj : 0;
        return new Schaetzung(gew, (long)kv, puffer, bild, gewRam + bildRam, (long)kvRam);
    }

    /// <summary>Größter Kontext (in 1k-Schritten, höchstens der trainierte), der noch in budget Byte GPU passt.</summary>
    public static int MaxKontext(GgufInfo g, long budget, int ngl, int cpuMoe, string ctk, string ctv, bool fa, long mmproj)
    {
        int ober = Math.Max(1024, g.KontextTrainiert > 0 ? g.KontextTrainiert : 131072);
        if (Berechnen(g, 1024, ngl, cpuMoe, ctk, ctv, fa, mmproj, false).Gpu > budget) return 0;
        int lo = 1, hi = ober / 1024;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (Berechnen(g, mid * 1024, ngl, cpuMoe, ctk, ctv, fa, mmproj, false).Gpu <= budget) lo = mid; else hi = mid - 1;
        }
        return lo * 1024;
    }
}
