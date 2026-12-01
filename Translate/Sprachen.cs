using System.Text.RegularExpressions;

namespace LokalKI.Translate;

/// <summary>Eine Sprache. Code wie bei TranslateGemma (ISO 639-1), Englisch = Name im Prompt, Anzeige = Name in der Zielliste.</summary>
internal sealed record Sprache(string Code, string Name, string Englisch, string? ZielName = null)
{
    public string Anzeige => ZielName ?? Name;
    public override string ToString() => Anzeige;
}

/// <summary>
/// Sprachliste und Spracherkennung. Erkannt wird offline und ohne Zusatzpaket: zuerst über die Schrift
/// (Kana, Hangul, Kyrillisch …), bei lateinischer Schrift über häufige Wörter und Sonderzeichen.
/// Bei sehr kurzen oder unklaren Texten liefert die Erkennung null – dann bestimmt das Modell selbst.
/// </summary>
internal static class Sprachen
{
    public const string RomajiCode = "ja-Latn";

    public static readonly Sprache Deutsch = new("de", "Deutsch", "German");
    public static readonly Sprache Englisch = new("en", "Englisch", "English");
    public static readonly Sprache Japanisch = new("ja", "Japanisch", "Japanese", "Japanisch (Kanji)");
    public static readonly Sprache Romaji = new(RomajiCode, "Japanisch (Rōmaji)", "Japanese written in Latin letters (Hepburn romaji)");

    /// <summary>Auswahl der Zielsprachen (kurz gehalten).</summary>
    public static readonly Sprache[] Ziele = { Deutsch, Englisch, Japanisch, Romaji };

    /// <summary>Alle Sprachen, die als Quelle erkannt oder von Hand gewählt werden können.</summary>
    public static readonly Sprache[] Quellen =
    {
        Deutsch, Englisch, Japanisch,
        new("fr", "Französisch", "French"), new("es", "Spanisch", "Spanish"), new("it", "Italienisch", "Italian"),
        new("pt", "Portugiesisch", "Portuguese"), new("nl", "Niederländisch", "Dutch"), new("pl", "Polnisch", "Polish"),
        new("cs", "Tschechisch", "Czech"), new("sv", "Schwedisch", "Swedish"), new("da", "Dänisch", "Danish"),
        new("no", "Norwegisch", "Norwegian"), new("fi", "Finnisch", "Finnish"), new("hu", "Ungarisch", "Hungarian"),
        new("ro", "Rumänisch", "Romanian"), new("tr", "Türkisch", "Turkish"), new("ru", "Russisch", "Russian"),
        new("uk", "Ukrainisch", "Ukrainian"), new("el", "Griechisch", "Greek"), new("zh", "Chinesisch", "Chinese"),
        new("ko", "Koreanisch", "Korean"), new("ar", "Arabisch", "Arabic"), new("he", "Hebräisch", "Hebrew"),
        new("th", "Thailändisch", "Thai"), new("hi", "Hindi", "Hindi"),
    };

    public static Sprache? Quelle(string code) => Quellen.FirstOrDefault(s => s.Code == code);
    public static Sprache Ziel(string code) => Ziele.FirstOrDefault(s => s.Code == code) ?? Deutsch;

    /// <summary>
    /// Ist der Text schon in der Zielsprache, wird in die andere der beiden Standardsprachen übersetzt
    /// (Haupt- ↔ Zweitsprache, z. B. Deutsch ↔ Englisch). Japanisch → Rōmaji bleibt (das ist eine Umschrift).
    /// </summary>
    public static Sprache EffektivesZiel(Sprache? quelle, Sprache ziel, Sprache haupt, Sprache zweit)
    {
        if (quelle == null || quelle.Code != ziel.Code) return ziel;
        return ziel.Code == haupt.Code ? zweit : haupt;
    }

    // ---------------------------------------------------------------- Erkennung

    private static readonly Dictionary<string, HashSet<string>> Woerter = new()
    {
        ["de"] = W("der die und in den von zu das mit sich des auf für ist im dem nicht ein eine als auch es an werden aus er hat dass sie nach wird bei einer um am sind noch wie einem über einen so zum war haben nur oder aber vor zur bis mehr durch man ich wir ihr mir mich kann wenn"),
        ["en"] = W("the of and to in is that for it as was with be by on not he this are or his from at which but have an they you were her she there been has their we will would what all if can my your about"),
        ["fr"] = W("le la les de des et est un une du en que qui dans pour pas sur au avec ce il elle sont ne se plus par je nous vous mais ou cette aux été être"),
        ["es"] = W("el la los las de del y en que es un una por con para no se lo como más pero sus le ya este porque esta son entre cuando muy sin sobre también hay"),
        ["it"] = W("il lo la le gli di del della e che è un una per con non si sono da in al dei come ma più anche ho questo nel alla"),
        ["pt"] = W("o a os as de do da dos das e que é um uma para com não se em no na por mais como mas foi ao ele ela são você também"),
        ["nl"] = W("de het een en van is dat in te op voor niet met zijn er aan ook als bij om maar wat dan nog die was wordt worden heeft"),
        ["pl"] = W("i w się na nie z do jest że to o a jak ale po co tak za od jego przez są czy być może już"),
        ["cs"] = W("a se na je že v to s z do o jako ale pro jsem jsou není by tak jeho když již nebo také"),
        ["sv"] = W("och i att det som en på är av för med till den har de inte om ett men var jag från sig"),
        ["da"] = W("og i at det er en til på med af for den ikke som de har jeg var om et men fra sig"),
        ["no"] = W("og i det er som på til en av for med at ikke den har de jeg var om et men fra seg"),
        ["fi"] = W("ja on ei se että hän oli ovat mutta tai kun niin kuin myös jo vain tämä olla minä sinä"),
        ["hu"] = W("a az és hogy nem is egy van meg de ez csak már mint volt lesz vagy"),
        ["ro"] = W("și în de la cu nu că o pe un este a din care pentru mai sunt ce se"),
        ["tr"] = W("ve bir bu da de için ile çok ne o gibi daha ama var mı ben sen değil olarak kadar"),
    };

    /// <summary>Sonderzeichen, die stark auf eine Sprache hindeuten (Zeichen → Sprache).</summary>
    private static readonly (string Zeichen, string Code)[] Hinweise =
    {
        ("äöüß", "de"), ("ñ¿¡", "es"), ("ãõ", "pt"), ("łąężśźćń", "pl"), ("řěů", "cs"), ("ğşı", "tr"),
        ("őű", "hu"), ("ășț", "ro"), ("øæ", "no"), ("å", "sv"), ("èêàç", "fr"),
    };

    private static HashSet<string> W(string s) => new(s.Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static readonly Regex WortRegex = new(@"\p{L}+", RegexOptions.Compiled);

    public static Sprache? Erkennen(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (text.Length > 4000) text = text[..4000];

        // 1. Schrift
        int buchstaben = 0, kana = 0, han = 0, hangul = 0, kyr = 0, arab = 0, hebr = 0, griech = 0, thai = 0, deva = 0;
        bool ukrainisch = false;
        foreach (char c in text)
        {
            if (!char.IsLetter(c)) continue;
            buchstaben++;
            if (c is >= '぀' and <= 'ヿ') kana++;
            else if (c is >= '一' and <= '鿿' or >= '㐀' and <= '䶿') han++;
            else if (c is >= '가' and <= '힯' or >= 'ᄀ' and <= 'ᇿ') hangul++;
            else if (c is >= 'Ѐ' and <= 'ӿ') { kyr++; if ("іїєґІЇЄҐ".Contains(c)) ukrainisch = true; }
            else if (c is >= '؀' and <= 'ۿ') arab++;
            else if (c is >= '֐' and <= '׿') hebr++;
            else if (c is >= 'Ͱ' and <= 'Ͽ') griech++;
            else if (c is >= '฀' and <= '๿') thai++;
            else if (c is >= 'ऀ' and <= 'ॿ') deva++;
        }
        if (buchstaben == 0) return null;
        double anteil(int n) => n / (double)buchstaben;
        if (kana > 0 && anteil(kana + han) > 0.3) return Japanisch;
        if (anteil(han) > 0.3) return Quelle("zh");
        if (anteil(hangul) > 0.3) return Quelle("ko");
        if (anteil(kyr) > 0.3) return Quelle(ukrainisch ? "uk" : "ru");
        if (anteil(arab) > 0.3) return Quelle("ar");
        if (anteil(hebr) > 0.3) return Quelle("he");
        if (anteil(griech) > 0.3) return Quelle("el");
        if (anteil(thai) > 0.3) return Quelle("th");
        if (anteil(deva) > 0.3) return Quelle("hi");

        // 2. Lateinische Schrift: häufige Wörter zählen, Sonderzeichen geben Bonuspunkte
        var punkte = Woerter.Keys.ToDictionary(k => k, _ => 0.0);
        int woerter = 0;
        foreach (Match m in WortRegex.Matches(text.ToLowerInvariant()))
        {
            woerter++;
            foreach (var (code, liste) in Woerter)
                if (liste.Contains(m.Value)) punkte[code] += 1;
        }
        string klein = text.ToLowerInvariant();
        foreach (var (zeichen, code) in Hinweise)
        {
            int n = klein.Count(zeichen.Contains);
            if (n > 0) punkte[code] += Math.Min(3, n) * 0.7;
        }
        // Dänisch/Norwegisch/Schwedisch teilen die meisten Wörter: å kommt in allen dreien vor
        if (klein.Contains('å')) { punkte["da"] += 0.3; punkte["no"] += 0.3; }

        var sortiert = punkte.OrderByDescending(p => p.Value).ToList();
        double best = sortiert[0].Value, zweiter = sortiert[1].Value;
        if (best < 1) return null;                                   // nichts Eindeutiges (z. B. ein einzelnes Wort)
        if (woerter >= 4 && best - zweiter < 0.5 && best < woerter * 0.15) return null;   // zu knapp
        return Quelle(sortiert[0].Key);
    }
}
