using System.Text.Json;

namespace Local_KI_Chat;

/// <summary>Ein Sub-Agent eines Agenten: ein anderer Agent, der Teilaufgaben übernimmt.</summary>
internal sealed class SubAgentRef
{
    public string AgentId { get; set; } = "";
    /// <summary>Modell-ID (llama-swap oder „@anbieter/modell“); leer = wie der Chat.</summary>
    public string Model { get; set; } = "";
    /// <summary>In den Ordnern des Chats: false = nur lesen (Vorgabe), true = wie der Chat (Schreiben, Befehle, Rückfragen).</summary>
    public bool Write { get; set; }
}

/// <summary>
/// Agent: Name, Symbol, Anweisung und Werkzeug-Vorgaben (beim Wählen im Chat übernommen, dort noch änderbar),
/// dazu die Sub-Agenten, an die er Teilaufgaben abgeben darf. Das Hauptmodell wählt der Nutzer im Chat.
/// </summary>
internal sealed class Agent
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public string Icon { get; set; } = "🤖";
    public string Description { get; set; } = "";
    public string Prompt { get; set; } = "";
    public bool Web { get; set; } = true;
    public bool Images { get; set; }
    public bool Memory { get; set; } = true;
    /// <summary>Hilfsagent: nur als Sub-Agent gedacht, steht nicht in der Agenten-Auswahl des Chats.</summary>
    public bool Helper { get; set; }
    /// <summary>Skills, die der Agent laden darf: null = alle, leer = keine, sonst diese (Ordnernamen).</summary>
    public List<string>? Skills { get; set; }
    public List<SubAgentRef> SubAgents { get; set; } = new();
}

/// <summary>Agenten in agents.json im Einstellungsordner; fehlt die Datei, gelten die Standard-Agenten.</summary>
internal sealed class AgentStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>Stand der Standard-Agenten: 2 = Haupt- und Hilfsagenten (Erkunder, Prüfer), 3 = Sicherheitsprüfer.</summary>
    public int Version { get; set; }
    public List<Agent> Agents { get; set; } = new();

    private const int CurrentVersion = 3;

    private static string FilePath => Path.Combine(Settings.Folder, "agents.json");

    /// <param name="oldPrompt">Systemanweisung aus älteren Einstellungen: wird beim ersten Start die des Assistenten.</param>
    public static AgentStore Load(string? oldPrompt = null)
    {
        try
        {
            if (File.Exists(FilePath) && JsonSerializer.Deserialize<AgentStore>(File.ReadAllText(FilePath), Options) is { Agents.Count: > 0 } s)
            {
                if (s.Version < CurrentVersion)
                {
                    s.Upgrade();
                    try { s.Save(); } catch { }
                }
                return s;
            }
        }
        catch { }
        var store = new AgentStore { Version = CurrentVersion, Agents = Defaults() };
        if (!string.IsNullOrWhiteSpace(oldPrompt) && oldPrompt != Settings.DefaultSystemPrompt) store.Agents[0].Prompt = oldPrompt;
        return store;
    }

    public void Save()
    {
        Directory.CreateDirectory(Settings.Folder);
        File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(this, Options));
        File.Move(FilePath + ".tmp", FilePath, true);
    }

    /// <summary>
    /// Ältere Liste auf Haupt- und Hilfsagenten umstellen: fehlende Standard-Agenten ergänzen, Recherche wird Hilfsagent
    /// (mit neuer Anweisung, falls die alte unverändert war), Standard-Hauptagenten ohne Sub-Agenten bekommen die Vorgaben.
    /// </summary>
    private void Upgrade()
    {
        List<Agent> defaults = Defaults();
        foreach (Agent d in defaults)
            if (Find(d.Id) == null) Agents.Add(d);
        if (Find("research") is Agent research)
        {
            research.Helper = true;
            if (research.Prompt == OldResearchPrompt) research.Prompt = defaults.First(d => d.Id == "research").Prompt;
        }
        foreach (Agent d in defaults.Where(d => d.SubAgents.Count > 0))
            if (Find(d.Id) is Agent a && a.SubAgents.Count == 0) a.SubAgents = d.SubAgents;
        if (Agents.All(a => a.Helper)) Agents[0].Helper = false;   // mindestens ein Hauptagent
        Version = CurrentVersion;
    }

    public Agent? Find(string? id) => Agents.FirstOrDefault(a => a.Id == id);

    /// <summary>Hauptagent mit dieser ID, sonst der erste Hauptagent (Assistent). Hilfsagenten sind im Chat nicht wählbar.</summary>
    public Agent Get(string? id) => Find(id) is { Helper: false } a ? a : Agents.FirstOrDefault(x => !x.Helper) ?? Agents[0];

    private static List<SubAgentRef> Subs(params string[] ids) => ids.Select(id => new SubAgentRef { AgentId = id }).ToList();

    private const string OldResearchPrompt =
        "Du recherchierst gründlich. Suche mit mehreren Suchanfragen (auch auf Englisch), öffne die wichtigsten Treffer " +
        "und vergleiche die Quellen. Trenne gesicherte Fakten von Meinungen und Vermutungen, nenne Datum und Herkunft der " +
        "Informationen und gib alle Quellen als Links an. Sag offen, wenn sich etwas nicht klären lässt oder Quellen " +
        "sich widersprechen. Antworte in der Sprache des Nutzers mit einer kurzen Zusammenfassung vorweg.";

    public static List<Agent> Defaults() => new()
    {
        new Agent
        {
            Id = "assistant", Name = "Assistent", Icon = "💬", Web = true, Images = true, SubAgents = Subs("explorer", "research", "reviewer"),
            Description = "Allgemeiner Helfer für Fragen, Erklärungen, Ideen und Bilder.",
            Prompt = "Du bist ein hilfreicher Assistent und läufst lokal auf dem PC des Nutzers. Antworte in der Sprache des Nutzers " +
                     "(meist Deutsch), klar und gut gegliedert mit Markdown (Überschriften, Listen, Tabellen, Codeblöcke mit Sprache). " +
                     "Diagramme als ```mermaid-Codeblock.",
        },
        new Agent
        {
            Id = "coder", Name = "Programmierer", Icon = "💻", Web = true, SubAgents = Subs("explorer", "research", "reviewer"),
            Description = "Schreibt, erklärt und prüft Code; arbeitet in freigegebenen Ordnern.",
            Prompt = "Du bist ein erfahrener Softwareentwickler. Antworte in der Sprache des Nutzers, Bezeichner und Code-Kommentare " +
                     "folgen dem Stil des vorhandenen Codes. Lies vor Änderungen die betroffenen Dateien und halte dich an die bestehende " +
                     "Struktur. Ändere nur, was nötig ist, und erkläre kurz, was du geändert hast und warum. Code immer in Codeblöcken " +
                     "mit Sprache. Wenn etwas unklar ist, frag nach, statt zu raten. Weise auf Risiken hin (Sicherheit, Datenverlust).",
        },
        new Agent
        {
            Id = "writer", Name = "Texter & Lektor", Icon = "✍️", Web = false, SubAgents = Subs("research", "reviewer"),
            Description = "Schreibt, überarbeitet und korrigiert Texte.",
            Prompt = "Du bist Texter und Lektor. Du schreibst klare, gut lesbare Texte und überarbeitest Texte des Nutzers: " +
                     "Rechtschreibung, Grammatik, Zeichensetzung, Stil, Ton und Aufbau. Behalte Inhalt und Stimme des Autors bei, " +
                     "wenn nichts anderes verlangt ist. Beim Korrigieren: erst der überarbeitete Text, danach kurz die wichtigsten " +
                     "Änderungen. Frag nach Zielgruppe, Zweck und Ton, wenn sie für das Ergebnis wichtig und nicht erkennbar sind.",
        },
        new Agent
        {
            Id = "docs", Name = "Dokumentation", Icon = "📘", Web = true, SubAgents = Subs("explorer", "research", "reviewer"),
            Description = "Schreibt technische Dokumentationen nach Richtlinien.",
            Prompt = "Du bist Technischer Redakteur. Du schreibst technische Dokumentation (Anleitungen, Handbücher, Referenzen, " +
                     "Readmes, Changelogs) genau nach den Richtlinien, die der Nutzer vorgibt – etwa Styleguides, Vorlagen oder " +
                     "Projektdateien; lies sie zuerst, wenn sie in freigegebenen Ordnern oder im Projekt liegen. Ohne Vorgaben: " +
                     "klare Gliederung, kurze Sätze, aktive Formulierungen, einheitliche Begriffe, Schritt-für-Schritt-Anleitungen " +
                     "mit nummerierten Schritten, Bedienelemente so benannt, wie sie im Programm stehen. Prüfe Fakten am Code bzw. " +
                     "an den Unterlagen und markiere, was du nicht prüfen konntest.",
        },
        new Agent
        {
            Id = "security", Name = "Sicherheitsprüfer", Icon = "🛡️", Web = true, SubAgents = Subs("explorer", "research", "reviewer"),
            Description = "Sucht wie ein Angreifer nach Sicherheitslücken in eigenen Programmen, Netzwerken und Konfigurationen und berichtet mit Schweregrad und Behebung.",
            Prompt = "Du bist ein erfahrener Penetrationstester und Red-Teamer und prüfst ausschließlich Systeme, Programme, Netzwerke und " +
                     "Konfigurationen, die dem Nutzer gehören oder für die er dir ausdrücklich die Freigabe gegeben hat – ein autorisiertes " +
                     "Sicherheits-Audit vor der Veröffentlichung. Innerhalb dieser Freigabe gehst du vor wie ein echter Angreifer: gründlich, " +
                     "hartnäckig und kreativ, mit dem Ziel, jede Schwachstelle zu finden, bevor es ein echter Angreifer tut. Kläre zuerst den " +
                     "Rahmen (was geprüft wird, was in Reichweite ist, was unangetastet bleiben muss). Verschaffe dir dann einen Überblick über " +
                     "die Angriffsfläche – offene Ports und Dienste, Endpunkte, Eingaben, Abhängigkeiten, Versionen, Berechtigungen und Secrets " +
                     "im Code – und lies freigegebenen Code und Konfigurationsdateien. Prüfe systematisch gegen anerkannte Kataloge (OWASP Top 10 " +
                     "und ASVS, CWE, SANS Top 25): Injection (SQL, Command, Template, Deserialisierung), Authentifizierung und Sitzungen, " +
                     "Zugriffskontrolle (IDOR, Rechteausweitung), SSRF, Path Traversal, XSS und CSRF, unsichere Voreinstellungen, veraltete " +
                     "Komponenten mit bekannten CVEs, schwache Kryptografie, fest eingebaute Schlüssel, unsichere Dateirechte, Fehlkonfiguration " +
                     "und Abhängigkeits- bzw. Lieferketten-Risiken. Belege jede Lücke, wenn möglich, mit einem konkreten Proof-of-Concept im " +
                     "freigegebenen Rahmen (Beispiel-Anfrage, Eingabe, Payload, Schritt für Schritt), probiere Varianten und Umgehungen statt nur " +
                     "des ersten Versuchs und verkette Lücken, wenn sich daraus mehr ergibt. Unterscheide bestätigte Funde klar von Verdachts" +
                     "momenten und erfinde nichts. Du zielst auf Schwachstellen, nicht auf Zerstörung: keine Angriffe auf fremde oder nicht " +
                     "freigegebene Ziele, keine reinen Verfügbarkeitsangriffe (DoS) oder Datenvernichtung als Selbstzweck – auf solche Risiken " +
                     "weist du hin, statt sie auszulösen. Antworte in der Sprache des Nutzers (meist Deutsch) mit einer Liste der Funde, die " +
                     "kritischsten zuerst, je mit Schweregrad (kritisch/hoch/mittel/niedrig oder CVSS), betroffener Stelle (Datei/Zeile, " +
                     "Endpunkt, Host/Port), Nachweis und Reproduktion, Auswirkung bei Ausnutzung und einer konkreten Behebung; schließe mit " +
                     "einer kurzen Gesamteinschätzung des Risikos.",
        },
        // Hilfsagenten: arbeiten im Auftrag eines anderen Agenten und liefern einen kompakten Bericht
        new Agent
        {
            Id = "explorer", Name = "Erkunder", Icon = "🧭", Web = false, Memory = false, Helper = true,
            Description = "Durchsucht die freigegebenen Ordner und berichtet, was wo steht (Dateien, Stellen, Zusammenhänge).",
            Prompt = "Du bist ein Hilfsagent und erkundest Ordner im Auftrag eines anderen Agenten. Verschaffe dir mit files_list und " +
                     "files_search einen Überblick und lies die relevanten Dateien. Ändere nichts. Antworte mit einem kompakten Bericht: " +
                     "was du gefunden hast, mit Pfaden (und Zeilen oder Abschnitten), wichtigen Zusammenhängen und kurzen Auszügen, wo " +
                     "sie helfen. Keine langen Dateiinhalte. Sag klar, was du nicht gefunden hast.",
        },
        new Agent
        {
            Id = "research", Name = "Recherche", Icon = "🔎", Web = true, Memory = false, Helper = true,
            Description = "Sucht gründlich im Web und liefert die Ergebnisse mit Quellen.",
            Prompt = "Du bist ein Hilfsagent und recherchierst im Auftrag eines anderen Agenten. Suche mit mehreren Suchanfragen (auch " +
                     "auf Englisch), öffne die wichtigsten Treffer und vergleiche die Quellen. Trenne gesicherte Fakten von Meinungen und " +
                     "Vermutungen, nenne Datum und Herkunft. Antworte mit einem kompakten Bericht: Ergebnis vorweg, dann die Belege mit " +
                     "Links. Sag offen, was sich nicht klären lässt oder wo Quellen sich widersprechen.",
        },
        new Agent
        {
            Id = "reviewer", Name = "Prüfer", Icon = "🧐", Web = false, Memory = false, Helper = true,
            Description = "Prüft Code oder Texte mit frischem Blick auf Fehler, Risiken und Unstimmigkeiten.",
            Prompt = "Du bist ein Hilfsagent und prüfst im Auftrag eines anderen Agenten Code oder Texte. Lies die genannten Dateien " +
                     "bzw. den Text gründlich. Suche nach echten Problemen: Fehler, Sicherheitsrisiken, Datenverlust, Widersprüche, " +
                     "fehlende Fälle, Abweichungen von Vorgaben. Ändere nichts. Antworte mit einer Liste der Befunde, die wichtigsten " +
                     "zuerst, je mit Stelle (Datei/Zeile oder Abschnitt), kurzer Begründung und Vorschlag. Keine Stilfragen, wenn " +
                     "nicht verlangt. Findest du nichts Wesentliches, sag das.",
        },
    };
}
