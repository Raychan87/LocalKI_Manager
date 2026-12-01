using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LokalKI.Translate;

/// <summary>Ein Übersetzungsauftrag. Quelle null = unbekannt (das Modell bestimmt sie selbst).</summary>
internal sealed record Auftrag(string Text, Sprache? Quelle, Sprache Ziel, string Modell, PromptFormat Format);

/// <summary>
/// Übersetzt über llama-swap: teilt lange Texte in Abschnitte, baut je nach Modell das passende Prompt und
/// streamt das Ergebnis. Rōmaji: erst ins Japanische (Kanji, an <c>neben</c>), dann in lateinische Umschrift.
/// </summary>
internal sealed class Uebersetzer
{
    /// <summary>Höchstlänge eines Abschnitts in Zeichen (passt mit Antwort sicher in 8k Kontext).</summary>
    public const int AbschnittZeichen = 1500;

    private readonly LlmClient llm;

    public Uebersetzer(LlmClient llm) => this.llm = llm;

    public static PromptFormat FormatFuer(string modell, PromptFormat gewaehlt) =>
        gewaehlt != PromptFormat.Automatisch ? gewaehlt
        : modell.Contains("translategemma", StringComparison.OrdinalIgnoreCase) ? PromptFormat.TranslateGemma : PromptFormat.ChatModell;

    /// <param name="text">Teilstücke der Übersetzung.</param>
    /// <param name="neben">Teilstücke der japanischen Zwischenstufe (nur bei Rōmaji).</param>
    /// <param name="meldung">Statusmeldungen („Modell wird geladen …“, „Abschnitt 2/5“).</param>
    /// <returns>Token/s des letzten Abschnitts, falls gemeldet.</returns>
    public async Task<double?> UebersetzenAsync(Auftrag a, Action<string> text, Action<string> neben, Action<string> meldung, CancellationToken ct)
    {
        PromptFormat format = FormatFuer(a.Modell, a.Format);
        await LadenPruefenAsync(a.Modell, meldung, ct);

        List<string> abschnitte = Abschnitte(a.Text);
        bool romaji = a.Ziel.Code == Sprachen.RomajiCode;
        bool schonJapanisch = a.Quelle?.Code == "ja";
        double? tokS = null;
        for (int i = 0; i < abschnitte.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (i > 0)
            {
                text("\n\n");
                if (romaji && !schonJapanisch) neben("\n\n");
            }
            if (abschnitte.Count > 1) meldung($"Übersetze Abschnitt {i + 1}/{abschnitte.Count} …");
            else if (i == 0) meldung("Übersetze …");

            if (romaji)
            {
                string japanisch = abschnitte[i];
                if (!schonJapanisch)
                {
                    var stufe1 = await EinmalAsync(format, abschnitte[i], a.Quelle, Sprachen.Japanisch, a.Modell, neben, ct);
                    japanisch = stufe1.Text;
                }
                tokS = (await EinmalAsync(format, japanisch, Sprachen.Japanisch, Sprachen.Romaji, a.Modell, text, ct)).TokS;
            }
            else
            {
                tokS = (await EinmalAsync(format, abschnitte[i], a.Quelle, a.Ziel, a.Modell, text, ct)).TokS;
            }
        }
        return tokS;
    }

    private async Task LadenPruefenAsync(string modell, Action<string> meldung, CancellationToken ct)
    {
        try
        {
            List<LaufendesModell> laufend = await llm.LaufendAsync(ct);
            if (!laufend.Any(m => m.Id == modell && m.Zustand == "ready")) meldung($"Modell „{modell}“ wird geladen …");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { /* /running nicht erreichbar: die eigentliche Anfrage meldet den Fehler */ }
    }

    /// <summary>
    /// Rōmaji braucht eine Umschrift: Chat-Modelle können das, TranslateGemma nicht (liefert wieder Kanji).
    /// Offline-Umschrift (Wörterbuch) ist offen – siehe ToDo.md.
    /// </summary>
    public static bool RomajiMoeglich(PromptFormat format) => format == PromptFormat.ChatModell;

    private async Task<(string Text, double? TokS)> EinmalAsync(PromptFormat format, string text, Sprache? q, Sprache z, string modell,
                                                                 Action<string> aus, CancellationToken ct)
    {
        bool roh = format == PromptFormat.TranslateGemma;
        var anfrage = new JsonObject { ["model"] = modell, ["temperature"] = 0.2 };
        if (roh)
        {
            // TranslateGemma: fertiges Prompt über /v1/completions. Die eingebaute Jinja-Vorlage braucht die Sprachcodes als
            // eigene Felder, die llama.cpp nicht weiterreicht – so ist es egal, ob das Modell mit --jinja läuft.
            anfrage["prompt"] = GemmaPrompt(text, q, z);
            anfrage["stop"] = new JsonArray("<end_of_turn>");
            anfrage["max_tokens"] = 4096;
        }
        else
        {
            anfrage["messages"] = ChatNachrichten(text, q, z);
            // Denkende Modelle (Qwen3 u. a.): Denkmodus aus – beim Übersetzen kostet er nur Zeit
            anfrage["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = false };
        }
        var filter = new AusgabeFilter(aus);
        double? tokS = await llm.StreamAsync(anfrage, filter.Rein, ct, roh);
        filter.Ende();
        return (filter.Gesamt.Trim(), tokS);
    }

    /// <summary>Prompt für TranslateGemma im Gemma-Format (Wortlaut der offiziellen Chat-Vorlage).</summary>
    public static string GemmaPrompt(string text, Sprache? q, Sprache z)
    {
        string kopf = q != null
            ? $"You are a professional {q.Englisch} ({q.Code}) to {z.Englisch} ({z.Code}) translator. Your goal is to accurately convey " +
              $"the meaning and nuances of the original {q.Englisch} text while adhering to {z.Englisch} grammar, vocabulary, and cultural " +
              $"sensitivities.\nProduce only the {z.Englisch} translation, without any additional explanations or commentary. " +
              $"Please translate the following {q.Englisch} text into {z.Englisch}:\n\n\n"
            : $"You are a professional translator into {z.Englisch} ({z.Code}). Your goal is to accurately convey the meaning and nuances " +
              $"of the original text while adhering to {z.Englisch} grammar, vocabulary, and cultural sensitivities.\n" +
              $"Produce only the {z.Englisch} translation, without any additional explanations or commentary. " +
              $"Please translate the following text into {z.Englisch}:\n\n\n";
        return "<start_of_turn>user\n" + kopf + text.Trim() + "<end_of_turn>\n<start_of_turn>model\n";
    }

    /// <summary>Nachrichten für allgemeine Chat-Modelle.</summary>
    public static JsonArray ChatNachrichten(string text, Sprache? q, Sprache z)
    {
        string anweisung = z.Code == Sprachen.RomajiCode
            ? "You are a transliteration engine. Rewrite the user's Japanese text in Hepburn romaji (Latin letters), with spaces between words. " +
              "Output only the romaji – no explanations, notes, quotes or preamble. Keep line breaks and punctuation."
            : $"You are a translation engine. Translate the user's text {(q != null ? $"from {q.Englisch} " : "")}into {z.Englisch}. " +
              "Output only the translation – no explanations, notes, quotes or preamble. Keep the formatting, line breaks, names, numbers and code unchanged.";
        return new JsonArray(
            new JsonObject { ["role"] = "system", ["content"] = anweisung },
            new JsonObject { ["role"] = "user", ["content"] = text });
    }

    private static readonly Regex Leerzeilen = new(@"\n[ \t]*\n\s*", RegexOptions.Compiled);
    private static readonly Regex Saetze = new(@"(?<=[.!?。！？])\s+", RegexOptions.Compiled);

    /// <summary>Text in Abschnitte bis <see cref="AbschnittZeichen"/> teilen – an Absätzen, notfalls an Satzenden.</summary>
    public static List<string> Abschnitte(string text)
    {
        text = text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        var teile = new List<string>();
        foreach (string absatz in Leerzeilen.Split(text))
        {
            if (absatz.Length <= AbschnittZeichen) { teile.Add(absatz); continue; }
            var satz = new StringBuilder();
            foreach (string s in Saetze.Split(absatz))
            {
                if (satz.Length > 0 && satz.Length + s.Length + 1 > AbschnittZeichen) { teile.Add(satz.ToString()); satz.Clear(); }
                if (satz.Length > 0) satz.Append(' ');
                satz.Append(s);
            }
            if (satz.Length > 0) teile.Add(satz.ToString());
        }
        // kleine Absätze zusammenfassen (weniger Anfragen, mehr Zusammenhang für das Modell)
        var abschnitte = new List<string>();
        var aktuell = new StringBuilder();
        foreach (string t in teile.Where(t => t.Trim().Length > 0))
        {
            if (aktuell.Length > 0 && aktuell.Length + t.Length + 2 > AbschnittZeichen) { abschnitte.Add(aktuell.ToString()); aktuell.Clear(); }
            if (aktuell.Length > 0) aktuell.Append("\n\n");
            aktuell.Append(t);
        }
        if (aktuell.Length > 0) abschnitte.Add(aktuell.ToString());
        return abschnitte;
    }
}

/// <summary>Entfernt führende Leerzeichen und &lt;think&gt;…&lt;/think&gt;-Blöcke aus der gestreamten Antwort.</summary>
internal sealed class AusgabeFilter
{
    private readonly Action<string> aus;
    private readonly StringBuilder puffer = new();
    private readonly StringBuilder gesamt = new();
    private bool imDenken, begonnen;

    public AusgabeFilter(Action<string> aus) => this.aus = aus;

    public string Gesamt => gesamt.ToString();

    public void Rein(string stueck)
    {
        puffer.Append(stueck);
        while (true)
        {
            string p = puffer.ToString();
            if (imDenken)
            {
                int ende = p.IndexOf("</think>", StringComparison.Ordinal);
                if (ende < 0) return;
                puffer.Remove(0, ende + 8);
                imDenken = false;
                continue;
            }
            if (!begonnen)
            {
                string t = p.TrimStart();
                if (t.Length == 0 || (t.Length < 7 && "<think>".StartsWith(t, StringComparison.Ordinal))) return;   // abwarten
                if (t.StartsWith("<think>", StringComparison.Ordinal))
                {
                    puffer.Clear().Append(t[7..]);
                    imDenken = true;
                    continue;
                }
                begonnen = true;
                p = t;
            }
            puffer.Clear();
            Ausgeben(p);
            return;
        }
    }

    public void Ende()
    {
        if (imDenken || begonnen) return;
        string t = puffer.ToString().TrimStart();
        if (t.Length > 0) Ausgeben(t);
    }

    private void Ausgeben(string s)
    {
        gesamt.Append(s);
        aus(s);
    }
}
