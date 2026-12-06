# Local KI Manager

[English](README.md) · **Deutsch**

Lokale KI auf einem Windows-PC mit NVIDIA-Grafikkarte: Chat-/Code-Modelle und Bilderzeugung über **eine Adresse**, gesteuert von einem kleinen Tray-Programm.

```
  VS Code (Copilot) · Copilot CLI · andere OpenAI-kompatible Clients
                │  OpenAI-API (/v1)          │  MCP (Bild-Werkzeuge)
                ▼                            ▼
  ┌─────────────────── llama-swap  :9292 ───────────────────┐     ComfyUI-MCP :9294
  │  startet das passende Modell, schaltet die GPU um       │◄────(Rezepte)
  ├────────────┬──────────────┬──────────────┬──────────────┤
  │ Strata     │ llama.cpp    │ exllamav3    │ ComfyUI      │
  │ Code/Agent │ GGUF-Modelle │ EXL3-Modelle │ Bildmodelle  │
  └────────────┴──────────────┴──────────────┴──────────────┘
        auf der GPU läuft immer nur eins davon
```

## Bildschirmfotos

<table>
<tr>
<td width="68%"><img src="docs/images/chat.png" alt="Local KI Chat"></td>
<td width="32%"><img src="docs/images/manager.png" alt="Local KI Manager – Statusfenster"></td>
</tr>
<tr>
<td><b>Local KI Chat</b> – eigener Chat für alle Modelle von llama-swap: Markdown, Tabellen, Code und Mermaid-Diagramme, oben live Token/s und Prompt-Fortschritt, rechts oben die Modellliste.</td>
<td><b>Manager</b> – Statusfenster im Tray: geladene Modelle, RAM/VRAM/GPU, Bildfortschritt mit Rezept und Seed, Token/s der letzten Anfrage, Versionen, Modell vorladen/entladen; Knöpfe für Chat, Modelle und ComfyUI.</td>
</tr>
</table>

<table>
<tr>
<td width="50%"><img src="docs/images/chat_bild_fortschritt.png" alt="Bild wird erzeugt"></td>
<td width="50%"><img src="docs/images/chat_bild.png" alt="Fertiges Bild im Chat"></td>
</tr>
<tr>
<td><b>Bilder im Chat</b> – das Modell ruft die Bild-Werkzeuge des ComfyUI-MCP auf; der Fortschritt (Schritt x/y) läuft live mit.</td>
<td>Das fertige Bild erscheint direkt in der Antwort, darunter Rezept, Modell, LoRA und Seed; alle Bilder sammelt der Reiter <i>Bilder</i>.</td>
</tr>
</table>

## Ordner

```
LokalKI\
├─ Local_KI_Manager.exe      Tray-Programm (gebaut aus Manager\)
├─ Local_KI_Chat.exe         Chat-Programm (gebaut aus Chat\, läuft auch allein auf dem Notebook)
├─ Manager\                  Quellcode des Managers (C#, .NET 10: Core\, Windows\, Linux\), Icon, build.bat, build.sh
├─ Chat\                     Quellcode des Chats (C# + WebView2, Oberfläche in ui\), build.bat
├─ ComfyUI-MCP\              Bild-MCP: comfy_mcp.py, Rezepte, Figuren, Extras, eigene ComfyUI-Knoten (custom_nodes)
├─ Config\
│  ├─ llama-swap\            config.vorlage.yaml (→ config.yaml mit Key, nicht im Repo)
│  ├─ Strata\                strata-serve.ps1 (startet Strata für llama-swap)
│  ├─ TabbyAPI\              tabby-serve.py (startet TabbyAPI/exllamav3 für llama-swap)
│  └─ VSCode\                mcp.json.vorlage, Chat-Agent Schnell.agent.md
├─ Tools\                    extern, nicht im Repo: llama-swap\, llama.cpp\, ComfyUI\, ffmpeg\, TabbyAPI\, uv\
└─ Data\                     nicht im Repo: Models\ (GGUF; exl3\ für EXL3), Strata\, Images\, Logs\, Downloads\
```

Alle Pfade sind **relativ** zum LokalKI-Ordner – er kann überall liegen und kopiert werden. Nur Strata wird fest installiert (Datenordner `Data\Strata`).

| Teil | Was es macht |
|---|---|
| **Local KI Manager** | Tray-Programm: LED-Status, Statusfenster (geladene Modelle, RAM/VRAM/GPU/CPU, Bild-Fortschritt, Token/s), Modell vorladen, Installation und Updates von llama-swap, llama.cpp, ComfyUI, Strata und exllamav3 (alles außer llama-swap ist optional), Autostart, Bild-MCP als Dienst, verknüpft die eigenen ComfyUI-Knoten. Die KI läuft nur, solange das Programm läuft. |
| **ComfyUI-MCP** | MCP-Server für VS Code/Copilot (HTTP auf Port 9294 oder stdio): bietet Bild-Werkzeuge an und baut daraus ComfyUI-Aufträge nach **Rezepten** (Modell + Workflow + Einstellungen). Eigene ComfyUI-Knoten in `custom_nodes\`, z. B. Malen nach Zahlen (druckt die Linien des Originals mit; A5, A4 oder A3, hoch oder quer) und ToonOut-Lader (Anime-Freistellen für animierte Sticker). |
| **Local KI Chat** | Eigenes Chat-Programm für llama-swap und den Bild-MCP – auf dem PC oder im Netz (siehe unten). |
| **Config** | llama-swap-Vorlage mit allen Modellen, Startskripte für Strata und TabbyAPI (exllamav3), VS-Code-Vorlagen |

## Einrichten (kurz)

Ausführlich: **[docs/install.de.md](docs/install.de.md)**.

1. Repo in einen beliebigen Ordner klonen bzw. als ZIP herunterladen und entpacken (z. B. `D:\LokalKI`).
2. `Local_KI_Manager.exe` aus dem [Release](https://github.com/Raychan87/LocalKI_Manager/releases) in diesen Ordner legen (oder selbst bauen: `Manager\build.bat`, braucht das .NET 10 SDK) und starten.
3. Der Manager richtet beim ersten Start alles Nötige ein:
   - legt `Config\llama-swap\config.yaml` aus der Vorlage an,
   - erzeugt einen API-Key und setzt ihn als Umgebungsvariable `LLAMA_SWAP_KEY`,
   - bietet fehlende Programme zur Installation an: **llama-swap** (Pflicht), **llama.cpp**, **ComfyUI** und **ffmpeg** (optional, vorausgewählt), **Strata** und **exllamav3** (optional).
4. Modelle dazulegen: GGUF-Dateien nach `Data\Models` (Namen stehen in `config.yaml`), EXL3-Modelle nach `Data\Models\exl3` (je Modell ein Ordner), Bildmodelle nach `Tools\ComfyUI\ComfyUI\models` (im Chat zeigt `list_recipes`, was fehlt), Strata-Modell siehe [docs/install.de.md](docs/install.de.md).

## Verwalten

Knöpfe **Modelle** und **ComfyUI** im Statusfenster (oder Rechtsklick aufs Tray-Symbol).

### Modelle

<img src="docs/images/llama_manager.png" alt="Fenster Modelle" width="800">

Je Engine ein Reiter: **llama.cpp**, **Strata**, **exllamav3**. Ist eine Engine noch nicht installiert, bietet ihr Reiter **„Installieren …“** an. Das Fenster hat eine feste Größe; Modell, Einstellungen, Speicherbedarf und Test stehen in festen Karten, beim Wechsel des Modells oder Reiters verschiebt sich nichts. Jedes Feld erklärt sich beim Darüberfahren.

- Modelle von **Hugging Face** suchen (Fähigkeiten und „passt in die Grafikkarte?“ schon vor dem Download) oder eine GGUF-Datei wählen. Die Auswahl „Läuft auf“ (**Nur VRAM**, **RAM + VRAM**, **Nur CPU**) gilt für den Download; die Variantenliste zeigt je Variante den Bedarf nur im VRAM und mit **RAM + VRAM** (VRAM + RAM in GB, nur wenn es nicht ganz in den VRAM passt), bei „Nur CPU“ den RAM.
- Einstellen: Betriebsart, Kontext, KV-Cache, Bildverständnis (mmproj) u. a.
- **Betriebsart** per Umschalter: **Nur VRAM**, **RAM + VRAM** oder **Nur CPU**. Unter jedem Feld steht, ob das Modell bei diesem Kontext und KV-Cache dafür geeignet ist (grün/gelb/rot). „RAM + VRAM“ stellt die ideale Aufteilung ein – bei MoE-Modellen möglichst wenige Experten im RAM, sonst möglichst viele Schichten auf der GPU – und lässt sich darunter feinjustieren.
- **Speicherbedarf** als Grafik mit zwei Balken (VRAM und RAM, dazu „frei jetzt“); die Legende nennt jeden Anteil in GB (Gewichte, Kontext, Puffer, Bild). Nach **„Testen“** zeigt ein gelbes Dreieck mit Wert den gemessenen Bedarf. Oben in der Karte: Grafikkarte, belegter VRAM und Last.
- **„Testen“** startet das Modell in der gewählten Betriebsart selbst (auch ungespeichert, vorher werden alle Modelle entladen), misst VRAM, RAM und das Tempo bei 8k Prompt + 256 Token Antwort (der Kontext muss dafür mindestens 10k betragen). Die Ergebnisse stehen je Betriebsart in einer Tabelle zum Vergleich; **„Test abbrechen“** beendet den Testlauf. Im Statusfenster erscheint der Testlauf als „Test: …“ mit Laden, Live-Tempo und Ergebnis als letzte Anfrage.
- **ID** = Name des Modells in der API (`model`); der angezeigte Name ist frei wählbar. Im Chat und in VS Code steht automatisch die Engine davor (`[llama.cpp] …`, `[Strata] …`, `[exllamav3] …`); im Fenster Modelle zeigt sie der Reiter.
- Zwei Reiter unter Name und ID: **„Einstellungen“** (wie das Modell startet) und **„Anfrage-Parameter“** (was bei jeder Anfrage mitgeht – im Chat, in VS Code und über die API).
- **Anfrage-Parameter:** Temperatur und **Denken** sind fest; „Denken“ fasst Denkmodus und Denktiefe zusammen und bietet nur die Stufen an, die in der Chat-Vorlage des Modells stehen (z. B. Aus, low, high, xhigh). Weitere Parameter (Top-P, Top-K, Min-P, Wiederholungsstrafe, DRY, XTC, Mirostat, Seed …) kommen über **„+ Parameter“** dazu, je Engine nur die passenden und jeweils mit Erklärung beim Darüberfahren. **„Herstellerwerte übernehmen“** trägt die empfohlenen Werte ein (GGUF-Kopf, Modellordner, Strata-Pack oder `generation_config.json` auf Hugging Face) und fügt die genannten Parameter automatisch hinzu. Bei Strata-Modellen außerdem Name, Bildverständnis und Entladen nach.
- **Startparameter** (llama.cpp): **„+“** zeigt die 20 gängigsten llama-server-Optionen mit Erklärung zum An- und Abwählen (z. B. MTP-Vorausschau, Micro-Batch, Cache wiederverwenden); eigene lassen sich von Hand ergänzen.
- **„Alias anlegen …“**: Kopie eines Modells mit eigenem Namen, eigener ID und eigenen Einstellungen (z. B. dasselbe Modell mit anderer Temperatur oder mehr Denktiefe). Steht eingerückt unter dem Modell und erscheint im Chat, in VS Code und über die API als eigenes Modell; der Wechsel zwischen Modell und Alias lädt neu.
- **Strata-Modelle:** Angaben des Presets (Kontext, Bildverständnis, Drafting, KV-Cache, optimiert ja/nein, zuletzt benutzt), die ID zum Kopieren und **„Optimieren …“**: Strata sucht die schnellsten Einstellungen für diesen PC (`strata tune auto`, schnell ca. 20 Minuten oder gründlich bis 2 Stunden) und speichert sie beim Preset.
- Entfernen, auch Strata-Einträge. Neue Strata-Presets: **„+ Strata-Launcher …“** im Reiter Strata oder Tray → *Strata-Modelle …*.
- **exllamav3** (EXL3-Modelle, nur NVIDIA): auf Hugging Face suchen – je bpw (Bits je Gewicht) eine Variante, mit „passt es?“; bei MoE-Modellen in zwei Spalten: nur VRAM und **RAM + VRAM** (VRAM + RAM in GB), dazu die Auswahl „Läuft auf“ für den Download – oder einen EXL3-Ordner übernehmen (*+ EXL3-Ordner …*). Einstellbar: **Betriebsart** per Umschalter (**Nur VRAM** oder bei MoE-Modellen **RAM + VRAM**), **MoE im RAM** als „Experten je Schicht“ (die selten genutzten Experten jeder Schicht, meist schneller) oder „Ganze Schichten“, Kontext, KV-Cache (FP16, 8, 6 oder 4 Bit), Bildverständnis, Entladen nach. Eine n-gram-Tabelle (z. B. Qwen4 „ng8“) liest exllamav3 von der Platte; sie zählt nicht zum Speicherbedarf. Läuft über [TabbyAPI](https://github.com/theroyallab/tabbyAPI) mit eigener Python-Umgebung (eingerichtet per uv); das Statusfenster bietet ein Update an, sobald TabbyAPI eine neue exllamav3-Version vorgibt.

### ComfyUI (Rezepte & Modelle)

<img src="docs/images/bilder_rezepte.png" alt="Fenster ComfyUI" width="800">

Festes Fenster wie „Modelle“: Jede Karte hat ihren Platz, beim Wechsel springt und flackert nichts.

| Reiter | Inhalt |
|---|---|
| **Rezepte** | Reiter *Modelldateien*, *Einstellungen* (ein/aus, Standard, Sampler-Werte) und *Prompt-Hinweis* (bearbeitbar, eigene Fassung in `recipes.local.json`); Karte **Grafikspeicher**: ob das Rezept ganz in den VRAM passt (grün), knapp wird (gelb) oder in den RAM auslagert (rot) – geschätzt aus den Dateigrößen je Schritt, auch rechts in der Liste; Stile; Rezept kopieren |
| **Modelle** | alle Dateien mit Größe, Nutzung und Quelle; laden, prüfen, löschen, per Adresse hinzufügen |
| **Figuren** | Charakter-LoRAs: Auslösewörter, Stärke, Outfits, Link zur Quelle; nach Namen sortiert |
| **Extras** | Stil-, Kleidungs-, Pose-, Gebäude-LoRAs … im Chat über `extras`; je Art nach Namen sortiert |

**LoRAs von Civitai** holst du in den Reitern Figuren und Extras mit *+ Von Civitai …*; gezeigt wird nur, was zu deinen Modellen passt. Eine LoRA wirkt nur mit Rezepten ihrer Modell-Familie. Eigene Anpassungen bleiben privat (`ComfyUI-MCP\recipes.local.json`, `characters\`, `extras\`).

### Einstellungen

Tray → *Einstellungen …*, zwei Reiter:

| Reiter | Inhalt |
|---|---|
| **Allgemein** | Aussehen für alle LokalKI-Programme (Design Wie System / Hell / Dunkel, Form Rund / Eckig, Akzentfarbe Wie Windows oder einer von zehn Farbsätzen), mit Windows starten, Verknüpfung auf dem Desktop |
| **Zugangsschlüssel** | Civitai und Hugging Face – beide kostenlos und nur für Downloads nötig, die eine Anmeldung verlangen |

Den API-Key der lokalen KI kopierst du mit Tray → *API-Key kopieren*.

Tray → *VS-Code-Konfiguration …* zeigt die Modell-Einträge für VS Code zum Kopieren in `"models": [ … ]` – erzeugt aus den im Manager eingerichteten llama.cpp-, Strata- und exllamav3-Modellen, mit lokaler oder Netzwerk-Adresse.

Neue Einträge landen in einem markierten Abschnitt am Ende von `models:` in `config.yaml` (vorher Sicherung in `Data\Backup\config`) und dürfen danach angepasst werden.

Fehlt ein optionales Teil oder eine Modelldatei, blendet der Manager die betroffenen Modelle aus (sie erscheinen in keiner Modellliste). Nachinstallieren geht jederzeit im Statusfenster unter **Versionen → „fehlt → installieren“**.

Ohne ComfyUI ist alles ausgegraut, was es braucht, mit einem Hinweis, wo man es installiert: im Manager der Knopf **ComfyUI** und die Menüeinträge *ComfyUI - Rezepte …*, *ComfyUI (Browser)* und *Bild-MCP neu starten*; im Chat der Reiter **🎨 Bilder**, der Schalter **🖼 Bilder**, **ComfyUI Bilder** im Dateibereich, das Bilder-Häkchen der Agenten und **In Bilder übernehmen**. Der Chat graut diese Teile auch aus, solange er keine Verbindung zum Local KI Manager hat.

Das **✕** am Ende einer Zeile unter **Versionen** deinstalliert ein Werkzeug (außer llama-swap), nach einer Rückfrage, die auflistet, was gelöscht wird. Zwei Häkchen entscheiden, ob auch seine Modelle und seine Einträge in `config.yaml` wegkommen; beide sind zunächst aus. Bei ComfyUI bleiben `custom_nodes`, `output` und `user` immer erhalten, die Modelle ohne Häkchen ebenfalls. Eine spätere Neuinstallation übernimmt sie. **„alt löschen“** entfernt die alten Versionen, die ein Update hinterlassen hat (`…_alt`).

## Benutzen

| Zweck | Adresse / Ort |
|---|---|
| OpenAI-API | `http://127.0.0.1:9292/v1`, Key = `LLAMA_SWAP_KEY`, Modell-IDs aus `config.yaml` |
| llama-swap-Oberfläche | `http://127.0.0.1:9292/ui` |
| ComfyUI | `http://127.0.0.1:9292/comfyui/` |
| Bild-MCP | `http://127.0.0.1:9294/mcp` (läuft zusammen mit llama-swap, startet der Local KI Manager) |
| Tray | Linksklick = Statusfenster, Rechtsklick = Menü (darin auch „Chat öffnen“) |

### Local KI Chat

`Local_KI_Chat.exe` – ein schlichter Chat wie bei den großen KI-Diensten, nur lokal. Läuft auf dem PC (Server `127.0.0.1`) oder auf jedem anderen Windows-Rechner im Netz (Server = IP des PCs, Firewall siehe [docs/install.de.md](docs/install.de.md)); dort reicht die eine exe.

- **Eingabeleiste:** Modell wählen (👁 = versteht Bilder), Dateien und Bilder anhängen (📎, Ziehen oder **Strg+V**), Schalter für **Web** und **Bilder**. Enter sendet, Umschalt+Enter = neue Zeile, Esc stoppt.
- **Werkzeuge:** Das Modell kann im Web suchen (DuckDuckGo, ohne Key) und Seiten lesen, und mit dem Bild-MCP Bilder erzeugen oder bearbeiten – Bilder erscheinen im Chat; Rechtsklick: speichern (volle Größe), kopieren, anhängen.
- **Anzeige:** Markdown, Tabellen, Code mit Hervorhebung, Diagramme (` ```mermaid `), „Gedanken“ eingeklappt; unter jeder Antwort Token/s, Prompt-Tempo, Token und Dauer. Statuszeile unter der Eingabe: live Token/s und Token-Anzahl, solange eine Antwort läuft; rechts die geladenen Modelle wie im Manager und „🗂 Dateien“. Die Reiter Chat und Bilder stehen oben in der Seitenleiste. Bildaufträge mit Fortschrittsbalken (Schritt x/y, Teil, Warteschlange – vom Manager über den Bild-MCP, auch übers Netz). Design hell, dunkel oder wie das System, Form rund oder eckig und Akzentfarbe (Einstellungen → Allgemein; gilt für alle LokalKI-Programme), Titelleiste passend.
- **Bild angehängt, Modell sieht keine Bilder:** Der Chat schlägt ein Modell mit Bildverständnis vor (`metadata: {vision: true}` in `config.yaml`).
- **Reiter „Bilder“:** Bild-Werkzeuge direkt, ohne Sprachmodell – Rezept, Prompt, Format, Auflösung (1k–8k), Figur, Stil, Eingabebild; Galerie der Ergebnisse.
- **Prompt-Karten:** Im Reiter „Bilder“ baust du den Prompt aus Karten mit Vorschaubild zusammen – Kategorien wie Haare, Kleidung, Pose, Ort, Licht oder Stil, „Alle“ und eine Suche auf Deutsch und Englisch (rund 7 200 Karten mit deutschen Namen). Farben und Muster sind eigene Karten, die auf ein Kleidungsstück oder einen Gegenstand der Szene gelegt werden (Kimono + Rot = roter Kimono). Klick legt eine Karte in die Szene, Rechtsklick schließt sie aus, Karten lassen sich auf eine Figur ziehen. Jede Figur bekommt ihre eigenen Karten (z. B. Kleidung und Haarfarbe je Figur) und ihr Outfit; Karten, die sich widersprechen (zwei Haarfarben, Klassenzimmer und Wald), ersetzen sich gegenseitig. Eigene Figuren und Extras erscheinen als Karten mit ihrem Bild von Civitai, passend zum gewählten Modell. Die Vorschaubilder der Karten kommen auf Wunsch aus dem Projekt [danbooru_tag_mochi](https://github.com/bosen12/danbooru_tag_mochi) (96 MB, CC BY 4.0). Die Galerie zeigt die Bilder unbeschnitten in bündigen Zeilen wie ein Mosaik; ← und → blättern durch sie, Löschen entfernt das Bild auch auf dem PC. Mit Strg und Umschalt lassen sich mehrere Bilder markieren (anhängen, speichern, löschen). Rechtsklick auf ein fertiges Bild → „Prompt anzeigen“ zeigt Prompt, Seed, Rezept und Einstellungen (sie stehen im PNG) und übernimmt sie auf Wunsch wieder in den Reiter – samt Karten.
- **Animierte Sticker:** Werkzeug „Animation: Sticker“ – eine KI (Wan 2.2 14B oder AniSora V3.2) bewegt die Figur aufwendig (Gesten, Mimik, Haare, Ohren) als nahtlose Schleife bis 3 s, die wieder in der Ausgangshaltung endet. Startbild entweder vorgeben (freigestellter Sticker) oder vorher per Sticker-Rezept mit Prompt-Karten und Figur erzeugen lassen. Jedes Bild wird mit ToonOut und Chroma-Keying freigestellt; Ausgabe 512 px im gewählten Format: animiertes WebP (WhatsApp, Standard), WEBM (Telegram) oder GIF. Wahlweise 16 oder ca. 30 Bilder/s (RIFE) und eine Anime-LoRA für traditionelle Anime-Bewegung.
- **Bearbeiten:** „✎ Bearbeiten“ an der letzten eigenen Nachricht (z. B. nach Stopp) – Text ändern, „Neu senden“; alles danach wird ersetzt. „↻ Neu generieren“ fragt dieselbe Nachricht noch einmal.
- **Löschen:** „🗑 Löschen“ an jeder Nachricht (zweiter Klick bestätigt). Eine KI-Antwort verschwindet samt ihren Werkzeug-Ergebnissen und Bildern – so lassen sich z. B. die letzten Nachrichten einzeln entfernen und an früherer Stelle weiterschreiben.
- **Externe Anbieter:** Neben dem Local KI Manager lassen sich Modelle anderer Dienste mit OpenAI-kompatibler Schnittstelle einbinden (z. B. Blablador, OpenRouter, Ollama, LM Studio) – Einstellungen → Anbieter: Adresse und API-Key angeben, die Modelle werden abgerufen, Bildverständnis und Kontextgröße erkannt und lassen sich je Modell ändern. Welche Modelle in der Auswahl stehen, hakst du selbst an; bei jedem Start wird die Liste abgeglichen – entfernte Modelle verschwinden, neue werden angezeigt, aber erst nach dem Anhaken genutzt. Sie stehen in der Modellauswahl in einer eigenen Gruppe je Anbieter, mit Kontextgröße. Passt ein langer Verlauf nicht mehr in den Kontext, lässt der Chat ältere Runden weg und meldet das. Local KI Translate nutzt dieselbe Liste.
- **Agenten:** Hauptagenten neben dem Modell wählbar – eigene Anweisung und Werkzeug-Vorgaben (Standard: Assistent, Programmierer, Texter & Lektor, Dokumentation, Sicherheitsprüfer – sucht bei autorisierten Prüfungen eigener Programme und Netzwerke wie ein Angreifer nach Sicherheitslücken; eigene anlegen unter Einstellungen → Agenten). Hilfsagenten übernehmen als Sub-Agenten Teilaufgaben und liefern einen kurzen Bericht: Erkunder (durchsucht die Ordner), Recherche (Web), Prüfer (Review). Je Sub-Agent: Modell des Chats oder ein eigenes (z. B. ein kleines CPU-Modell oder ein externer Anbieter), nur lesen oder Ordnerzugriff wie der Chat.
- **Skills:** Anleitungen für bestimmte Aufgaben im Format von Claude und Copilot (Ordner mit `SKILL.md`, bei Bedarf mit Vorlagen oder Beispielen). Die KI sieht nur Name und Beschreibung und lädt einen Skill, wenn er passt. Anlegen, bearbeiten, übernehmen und an-/ausschalten unter Einstellungen → Skills; je Agent alle, ausgewählte oder keine.
- **Ordner:** Ordner des Rechners freigeben (Einstellungen → Ordner) und je Chat unter „📁 Ordner“ auswählen, je Ordner „Nur lesen“ oder „Vollzugriff“. Die KI kann dann auflisten, lesen, suchen, schreiben, ändern, umbenennen und löschen (in den Papierkorb) – nur in diesen Ordnern. Wann sie nachfragt, stellst du je Chat ein (bei Änderungen / nur beim Löschen / nur bei Befehlen / nie). Auf Wunsch darf sie Befehle im Terminal ausführen (PowerShell oder cmd bzw. unter Linux bash, z. B. Python) – auch ohne freigegebenen Ordner (dann im Benutzerordner) – vor jedem Befehl wird gefragt, außer im YOLO-Modus. Die Rückfrage zeigt genau, was passieren soll: Änderungen als Diff (rot/grün), neue Dateien und Befehle vollständig, mit Syntax-Hervorhebung.
- **Dateien:** „🗂 Dateien“ öffnet einen Bereich neben dem Chat: die Ordner des Chats als Baum, was die KI in diesem Chat geändert hat (mit Diff, auch später noch), die Anhänge und die fertigen Bilder auf dem PC (Bilder-Ordner von ComfyUI, über den Bild-MCP – auch vom Notebook; mehrere mit Strg und Umschalt markieren wie im Explorer; Pfeiltasten wechseln das Bild, Klick auf das Bild öffnet die Großansicht; Rechtsklick: Prompt anzeigen, anhängen, als Eingabebild, kopieren, speichern, löschen – gelöschte verschwinden auch aus der Galerie). Dateien öffnen sich mit Syntax-Hervorhebung, Bilder, CSV, Excel (XLSX), Word (DOCX) und – unter Windows – PDF mit Vorschau, alles andere im Standardprogramm; bei Vollzugriff in einem schlichten Editor (Suchen/Ersetzen, Ein-/Ausrücken, Strg+S speichert, „Abbrechen“ verwirft). Markdown und AsciiDoc erscheinen fertig dargestellt wie auf GitHub (mit Bildern aus dem Ordner); „Text“ bzw. „Bearbeiten“ zeigt den Quelltext. Rechtsklick im Baum: umbenennen, duplizieren („Name - Kopie-1“), löschen (in den Papierkorb), als Anhang an den Chat, speichern unter, drucken und – unter Windows – Screenshot der Ansicht (kopieren oder als PNG speichern). Das geht auch bei „Nur lesen“, denn das gilt nur für die KI.
- **Projekte:** Chats in Projekten bündeln (Seitenleiste) – mit Anweisungen, Dateien als Wissen, Agent und Ordnern für neue Chats und einem eigenen Gedächtnis. Chats per Drag & Drop in ein Projekt ziehen oder heraus („↩ Ohne Projekt“), alternativ per Rechtsklick.
- **Gedächtnis:** Die KI merkt sich Dauerhaftes (Vorlieben, Fakten, Absprachen) und weiß es in späteren Chats; global oder je Projekt, einsehbar und bearbeitbar unter Einstellungen → Gedächtnis, gespeichert auf dem Rechner. Auf Wunsch pflegt ein Durchgang im Hintergrund es nach Chat-Ende (ergänzen, korrigieren, zusammenfassen) – mit dem Modell des Chats oder einem eigenen, z. B. einem 4–8B-Modell auf der CPU.
- **Verlauf:** Seitenleiste mit allen Unterhaltungen (umbenennen, löschen). Gespeichert auf dem Rechner, auf dem der Chat läuft: `%APPDATA%\Local_KI_Chat` (der API-Key dort nur verschlüsselt; ohne Eintrag gilt `LLAMA_SWAP_KEY`).
- Braucht die Microsoft Edge WebView2-Laufzeit (bei Windows 10/11 normalerweise vorhanden). Bauen: `Chat\build.bat`.

| LED | Bedeutung |
|---|---|
| 🔴 | aus |
| 🟡 | startet / Modell lädt / Update läuft |
| 🟢 | bereit |
| 🔵 | ComfyUI rechnet ein Bild |

### Bild-MCP

Der Local KI Manager startet den Bild-MCP als Dienst auf Port **9294**, zusammen mit llama-swap. Alle Programme – auf dem PC und im Netz (z. B. Notebook) – nutzen denselben Dienst. Anmeldung mit dem API-Key (`LLAMA_SWAP_KEY`). Auf einem anderen Rechner `127.0.0.1` durch die IP des PCs ersetzen (Firewall-Regel siehe [docs/install.de.md](docs/install.de.md)).

**VS Code** (`Strg+Shift+P` → *MCP: Open User Configuration*; VS Code fragt beim ersten Start nach dem Key und speichert ihn sicher):

```json
{
  "inputs": [
    { "type": "promptString", "id": "lokalki-key", "description": "API-Key der lokalen KI (LLAMA_SWAP_KEY)", "password": true }
  ],
  "servers": {
    "comfyui": {
      "type": "http",
      "url": "http://127.0.0.1:9294/mcp",
      "headers": { "Authorization": "Bearer ${input:lokalki-key}" }
    }
  }
}
```

**Copilot CLI** (`%USERPROFILE%\.copilot\mcp-config.json`):

```json
{
  "mcpServers": {
    "comfyui": {
      "type": "http",
      "url": "http://127.0.0.1:9294/mcp",
      "headers": { "Authorization": "Bearer ${LLAMA_SWAP_KEY}" },
      "tools": ["*"]
    }
  }
}
```

**Eingabebilder von einem anderen Rechner** (Kolorieren, Hochskalieren, Sticker aus Foto …): Der Parameter `image` nimmt einen Pfad auf dem PC, einen http(s)-Link, Base64 oder `upload:<name>`. Hochladen:

```powershell
curl.exe -H "Authorization: Bearer $env:LLAMA_SWAP_KEY" --data-binary "@foto.png" "http://<PC-IP>:9294/upload?name=foto.png"
```

Die Antwort enthält den Wert für `image` (z. B. `upload:3f2a9c1e_foto.png`). Im Agent-Modus erledigt das der Agent selbst. Fertige Bilder kommen als Vorschau in den Chat und als Download-Link `http://<PC-IP>:9294/images/…` (Browser-Anmeldung: Benutzer beliebig, Passwort = Key).

Ohne Manager geht weiterhin der alte Weg über stdio (ein Prozess je Programm, nur auf dem PC): `"type": "stdio"`, `"command": "…\\Tools\\ComfyUI\\python_embeded\\python.exe"`, `"args": ["-I", "…\\ComfyUI-MCP\\comfy_mcp.py"]`.

Danach im Chat (Agent-Modus) einfach beschreiben, was für ein Bild entstehen soll. `list_recipes` zeigt alle Rezepte und welche Modelle noch fehlen. Rezepte ohne vorhandene Modelle blendet der MCP aus.

## Anpassen

| Was | Wo |
|---|---|
| Einstellungen | `ComfyUI-MCP\settings.json`; rechner-eigene Abweichungen in `settings.local.json` (wird nicht eingecheckt) |
| Rezepte | ein Ordner pro Rezept in `ComfyUI-MCP\recipes\` (`recipe.json` + ComfyUI-Workflow im API-Format) |
| Bereiche (= MCP-Werkzeuge) | `ComfyUI-MCP\areas.json`, private Ergänzungen in `areas.local.json` |
| Figuren (Charakter-LoRAs) | LoRA auf `ComfyUI-MCP\setup-character.bat` ziehen (oder *ComfyUI → Figuren → + LoRA-Datei …*); Vorlage: `ComfyUI-MCP\characters\_example\character.json` |

## Hinweise

- Der API-Key steht nur in `Config\llama-swap\config.yaml` bzw. in der Umgebungsvariable – beides nicht einchecken.
- Für Modelle und LoRAs gelten deren eigene Lizenzen.
- Drittanbieter-Komponenten und ihre Lizenzen: [docs/third-party.md](docs/third-party.md).

## Lizenz

[MIT](LICENSE)
