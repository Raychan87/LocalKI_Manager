# Local KI Manager

Lokale KI auf einem Windows-PC mit NVIDIA-Grafikkarte: Chat-/Code-Modelle und Bilderzeugung über **eine Adresse**, gesteuert von einem kleinen Tray-Programm.

```
  VS Code (Copilot) · Copilot CLI · andere OpenAI-kompatible Clients
                │  OpenAI-API (/v1)          │  MCP (Bild-Werkzeuge)
                ▼                            ▼
  ┌──────────────── llama-swap  :9292 ────────────────┐     ComfyUI-MCP :9294
  │  startet das passende Modell, schaltet die GPU um   │◄────(Rezepte)
  ├──────────────┬────────────────┬─────────────────────┤
  │ Strata       │ llama.cpp      │ ComfyUI             │
  │ Code/Agent   │ GGUF-Modelle   │ Bildmodelle         │
  └──────────────┴────────────────┴─────────────────────┘
        auf der GPU läuft immer nur eins davon
```

## Bildschirmfotos

<table>
<tr>
<td width="68%"><img src="docs/bilder/chat.png" alt="Local KI Chat"></td>
<td width="32%"><img src="docs/bilder/manager.png" alt="Local KI Manager – Statusfenster"></td>
</tr>
<tr>
<td><b>Local KI Chat</b> – eigener Chat für alle Modelle von llama-swap: Markdown, Tabellen, Code und Mermaid-Diagramme, oben live Token/s und Prompt-Fortschritt, rechts oben die Modellliste.</td>
<td><b>Manager</b> – Statusfenster im Tray: geladene Modelle, RAM/VRAM/GPU, Bildfortschritt mit Rezept und Seed, Token/s der letzten Anfrage, Versionen, Modell vorladen/entladen und Knopf zum Chat.</td>
</tr>
</table>

<table>
<tr>
<td width="50%"><img src="docs/bilder/chat_bild_fortschritt.png" alt="Bild wird erzeugt"></td>
<td width="50%"><img src="docs/bilder/chat_bild.png" alt="Fertiges Bild im Chat"></td>
</tr>
<tr>
<td><b>Bilder im Chat</b> – das Modell ruft die Bild-Werkzeuge des ComfyUI-MCP auf; der Fortschritt (Schritt x/y) läuft live mit.</td>
<td>Das fertige Bild erscheint direkt in der Antwort, mit Rezept, Modell und Seed; alle Bilder sammelt der Reiter <i>Bilder</i>.</td>
</tr>
</table>

## Ordner

```
LokalKI\
├─ Local_KI_Manager.exe      Tray-Programm (gebaut aus Manager\)
├─ Local_KI_Chat.exe         Chat-Programm (gebaut aus Chat\, läuft auch allein auf dem Notebook)
├─ Manager\                  Quellcode des Managers (C#, .NET 10), Icon, Bauen.bat
├─ Chat\                     Quellcode des Chats (C# + WebView2, Oberfläche in ui\), Bauen.bat
├─ ComfyUI-MCP\              Bild-MCP: comfy_mcp.py, Rezepte, Figuren, eigene ComfyUI-Knoten (custom_nodes)
├─ Config\
│  ├─ llama-swap\            config.vorlage.yaml (→ config.yaml mit Key, nicht im Repo)
│  ├─ Strata\                strata-serve.ps1 (startet Strata für llama-swap)
│  └─ VSCode\                mcp.json.vorlage, Chat-Agent Schnell.agent.md
├─ Tools\                    extern, nicht im Repo: llama-swap\, llama.cpp\, ComfyUI\, ffmpeg\
└─ Data\                     nicht im Repo: Models\, Strata\, Images\, Logs\, Downloads\
```

Alle Pfade sind **relativ** zum LokalKI-Ordner – er kann überall liegen und kopiert werden. Nur Strata wird fest installiert (Datenordner `Data\Strata`).

| Teil | Was es macht |
|---|---|
| **Local KI Manager** | Tray-Programm: LED-Status, Statusfenster (geladene Modelle, RAM/VRAM/GPU/CPU, Bild-Fortschritt, Token/s), Modell vorladen, Updates von llama-swap, llama.cpp, ComfyUI und Strata, Autostart, Bild-MCP als Dienst, verknüpft die eigenen ComfyUI-Knoten. Die KI läuft nur, solange das Programm läuft. |
| **ComfyUI-MCP** | MCP-Server für VS Code/Copilot (HTTP auf Port 9294 oder stdio): bietet Bild-Werkzeuge an und baut daraus ComfyUI-Aufträge nach **Rezepten** (Modell + Workflow + Einstellungen). Eigene ComfyUI-Knoten in `custom_nodes\`, z. B. Malen nach Zahlen. |
| **Local KI Chat** | Eigenes Chat-Programm für llama-swap und den Bild-MCP – auf dem PC oder im Netz (siehe unten). |
| **Config** | llama-swap-Vorlage mit allen Modellen, Strata-Startskript, VS-Code-Vorlagen |

## Einrichten (kurz)

Ausführlich: **[Readme-install.md](Readme-install.md)**.

1. Repo in einen beliebigen Ordner klonen bzw. als ZIP herunterladen und entpacken (z. B. `D:\LokalKI`).
2. `Local_KI_Manager.exe` aus dem [Release](https://github.com/Raychan87/LocalKI_Manager/releases) in diesen Ordner legen (oder selbst bauen: `Manager\Bauen.bat`, braucht das .NET 10 SDK) und starten.
3. Der Manager richtet beim ersten Start alles Nötige ein:
   - legt `Config\llama-swap\config.yaml` aus der Vorlage an,
   - erzeugt einen API-Key und setzt ihn als Umgebungsvariable `LLAMA_SWAP_KEY`,
   - bietet fehlende Programme zur Installation an: **llama-swap** und **llama.cpp** (Pflicht), **ComfyUI** und **ffmpeg** (optional, vorausgewählt), **Strata** (optional).
4. Modelle dazulegen: GGUF-Dateien nach `Data\Models` (Namen stehen in `config.yaml`), Bildmodelle nach `Tools\ComfyUI\ComfyUI\models` (im Chat zeigt `rezepte_liste`, was fehlt), Strata-Modell siehe [Readme-install.md](Readme-install.md).

Neue Modelle über das Tray-Menü:
- **„llama.cpp-Modelle verwalten …“** – ein Fenster für alles: links alle Modelle (GPU, CPU, Strata, noch nicht eingetragene GGUF-Dateien), rechts
  - **Fähigkeiten**: Text, **Bild** (nur mit mmproj-Datei – fehlt sie oder passt die Markierung `metadata.bilder` nicht, warnt das Fenster), Werkzeuge, Denken, MoE, Parameter, Quantisierung, max. Kontext; bei Modellen von Hugging Face auch Lizenz, Basismodell und Downloads,
  - **Einstellungen**: GPU / Gemischt (GPU-Schichten) / CPU, MoE-Experten im RAM, Kontext, KV-Cache, Flash Attention, Threads, mmproj, Entladezeit, weitere Parameter – „Speichern“ schreibt `config.yaml` und startet llama-swap neu,
  - **Speicherbedarf**: Schätzung aus dem GGUF-Kopf (Gewichte, Kontext, Puffer, Bild) gegen den VRAM der Grafikkarte, „passt bis ca. … Kontext“, „Passend einstellen“ und **„Laden & VRAM messen“** für den echten Wert (gespeichert in `Dataram-messungen.json`),
  - **„+ Von Hugging Face …“**: GGUF-Repos suchen (Downloads, Likes, Bild/Text), Infos ansehen und je Variante „passt / knapp / zu groß“ – ohne Download (nur der Kopf der Datei wird gelesen); dann laden und eintragen,
  - **Entfernen** – nimmt ein Modell aus `config.yaml`; bei llama.cpp wahlweise mit Modelldatei (Papierkorb), bei Strata wird das Preset mit gelöscht (die Strata-Modelldateien bleiben).
- **„Strata-Modelle verwalten …“** – öffnet den Strata-Launcher; jedes dort gespeicherte Preset trägt der Manager danach automatisch als Modell ein.
- **„Bilder & Rezepte verwalten …“** (auch Knopf **Bilder** im Statusfenster) – ein Fenster mit drei Reitern:
  - **Rezepte**: je Rezept die Modelldateien (✓/✗, Größe, fehlende laden), ein-/ausschalten, Standard im Bereich, Sampler-Werte (Schritte, CFG, Sampler, Scheduler, Denoise) je Knoten anpassen. Eigene Werte stehen in `ComfyUI-MCPezepte.lokal.json` (nicht im Repo) – die Rezepte selbst bleiben unverändert,
  - **Modelle**: alle Dateien unter `ComfyUI\models` mit Größe, wer sie nutzt (Rezepte, Figuren, „ungenutzt“), Quelle und Lizenz; fehlende laden, Prüfsumme prüfen, in den Papierkorb; neue Modelle per Adresse (Hugging Face, Civitai) oder Datei hinzufügen (Quellen und Prüfsummen in `ComfyUI-MCP\modelle.json`),
  - **Figuren**: Charakter-LoRAs mit Anzeigename, Aliasen, Beschreibung, Outfits, Stärke, Auslösewörtern und Quelle (Link zur Civitai-Seite) je Modell-Familie; neue Figur von Civitai oder aus einer LoRA-Datei, Figur entfernen.
  - **Extras**: Stil-, Kleidungs-, Pose-, Gebäude-, Hintergrund-, Konzept-LoRAs … (`ComfyUI-MCP\extras\<name>\extra.json`, privat wie die Figuren). Im Chat über den Parameter `extras`, bei Figuren auch als Outfit (`maid: extra:french_maid_dress, white thighhighs`). Eine LoRA wirkt nur in Rezepten ihrer Modell-Familie – der Bild-MCP nimmt automatisch die passende Datei.
  - **Von Civitai** (Figuren und Extras): Suche nach Art (Stil, Kleidung, Pose …) nur in den Modell-Familien, für die Rezepte eingerichtet sind; Vorschau, Auslöser, je Familie eine Version; Download mit SHA256-Prüfung, die Adresse der Version wird als Quelle gemerkt. Suchen geht ohne Konto; manche Ersteller erlauben den Download nur angemeldet – dafür ein **kostenloses** Civitai-Konto, dort *Einstellungen → API Keys* einen Key erzeugen und im Manager unter **Zugangsschlüssel** (Tray-Menü oder „API-Key …“ im Civitai-Fenster) eintragen; dort auch das Hugging-Face-Token.
  - **Stile je Rezept**: Stil-Extras per Auswahl an ein Rezept hängen, optional als Standard-Stil. **Rezept kopieren** legt ein eigenes Rezept an (z. B. mit festem Stil oder anderen Sampler-Werten); eigene Rezepte lassen sich wieder entfernen.

Neue Einträge landen in einem markierten Abschnitt am Ende von `models:` in `config.yaml` (vorher Sicherung in `Data\Backup\config`) und dürfen danach angepasst werden.

Fehlt ein optionales Teil oder eine Modelldatei, blendet der Manager die betroffenen Modelle aus (sie erscheinen in keiner Modellliste). Nachinstallieren geht jederzeit im Statusfenster unter **Versionen → „fehlt → installieren“**.

## Benutzen

| Zweck | Adresse / Ort |
|---|---|
| OpenAI-API | `http://127.0.0.1:9292/v1`, Key = `LLAMA_SWAP_KEY`, Modell-IDs aus `config.yaml` |
| llama-swap-Oberfläche | `http://127.0.0.1:9292/ui` |
| ComfyUI | `http://127.0.0.1:9292/comfyui/` |
| Bild-MCP | `http://127.0.0.1:9294/mcp` (läuft zusammen mit llama-swap, startet der Local KI Manager) |
| Tray | Linksklick = Statusfenster, Rechtsklick = Menü (darin auch „Chat öffnen“) |

### Local KI Chat

`Local_KI_Chat.exe` – ein schlichter Chat wie bei den großen KI-Diensten, nur lokal. Läuft auf dem PC (Server `127.0.0.1`) oder auf jedem anderen Windows-Rechner im Netz (Server = IP des PCs, Firewall siehe Readme-install); dort reicht die eine exe.

- **Eingabeleiste:** Modell wählen (👁 = versteht Bilder), Dateien und Bilder anhängen (📎, Ziehen oder **Strg+V**), Schalter für **Web** und **Bilder**. Enter sendet, Umschalt+Enter = neue Zeile, Esc stoppt.
- **Werkzeuge:** Das Modell kann im Web suchen (DuckDuckGo, ohne Key) und Seiten lesen, und mit dem Bild-MCP Bilder erzeugen oder bearbeiten – Bilder erscheinen im Chat; Rechtsklick: speichern (volle Größe), kopieren, anhängen.
- **Anzeige:** Markdown, Tabellen, Code mit Hervorhebung, Diagramme (` ```mermaid `), „Gedanken“ eingeklappt; unter jeder Antwort Token/s, Prompt-Tempo, Token und Dauer. Kopfzeile: neben den Reitern live Token/s und Token-Anzahl, solange eine Antwort läuft; rechts die geladenen Modelle wie im Manager. Bildaufträge mit Fortschrittsbalken (Schritt x/y, Teil, Warteschlange – vom Manager über den Bild-MCP, auch übers Netz). Dunkle Titelleiste.
- **Bild angehängt, Modell sieht keine Bilder:** Der Chat schlägt ein Modell mit Bildverständnis vor (`metadata: {bilder: true}` in `config.yaml`).
- **Reiter „Bilder“:** Bild-Werkzeuge direkt, ohne Sprachmodell – Rezept, Prompt, Format, Figur, Stil, Eingabebild; Galerie der Ergebnisse.
- **Bearbeiten:** „✎ Bearbeiten“ an der letzten eigenen Nachricht (z. B. nach Stopp) – Text ändern, „Neu senden“; alles danach wird ersetzt. „↻ Neu generieren“ fragt dieselbe Nachricht noch einmal.
- **Löschen:** „🗑 Löschen“ an jeder Nachricht (zweiter Klick bestätigt). Eine KI-Antwort verschwindet samt ihren Werkzeug-Ergebnissen und Bildern – so lassen sich z. B. die letzten Nachrichten einzeln entfernen und an früherer Stelle weiterschreiben.
- **Verlauf:** Seitenleiste mit allen Unterhaltungen (umbenennen, löschen). Gespeichert auf dem Rechner, auf dem der Chat läuft: `%APPDATA%\Local_KI_Chat` (der API-Key dort nur verschlüsselt; ohne Eintrag gilt `LLAMA_SWAP_KEY`).
- Braucht die Microsoft Edge WebView2-Laufzeit (bei Windows 10/11 normalerweise vorhanden). Bauen: `Chat\Bauen.bat`.

| LED | Bedeutung |
|---|---|
| 🔴 | aus |
| 🟡 | startet / Modell lädt / Update läuft |
| 🟢 | bereit |
| 🔵 | ComfyUI rechnet ein Bild |

### Bild-MCP

Der Local KI Manager startet den Bild-MCP als Dienst auf Port **9294**, zusammen mit llama-swap. Alle Programme – auf dem PC und im Netz (z. B. Notebook) – nutzen denselben Dienst. Anmeldung mit dem API-Key (`LLAMA_SWAP_KEY`). Auf einem anderen Rechner `127.0.0.1` durch die IP des PCs ersetzen (Firewall-Regel siehe [Readme-install.md](Readme-install.md)).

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

**Eingabebilder von einem anderen Rechner** (Kolorieren, Hochskalieren, Sticker aus Foto …): Der Parameter `bild` nimmt einen Pfad auf dem PC, einen http(s)-Link, Base64 oder `upload:<name>`. Hochladen:

```powershell
curl.exe -H "Authorization: Bearer $env:LLAMA_SWAP_KEY" --data-binary "@foto.png" "http://<PC-IP>:9294/hochladen?name=foto.png"
```

Die Antwort enthält den Wert für `bild` (z. B. `upload:3f2a9c1e_foto.png`). Im Agent-Modus erledigt das der Agent selbst. Fertige Bilder kommen als Vorschau in den Chat und als Download-Link `http://<PC-IP>:9294/bilder/…` (Browser-Anmeldung: Benutzer beliebig, Passwort = Key).

Ohne Manager geht weiterhin der alte Weg über stdio (ein Prozess je Programm, nur auf dem PC): `"type": "stdio"`, `"command": "…\\Tools\\ComfyUI\\python_embeded\\python.exe"`, `"args": ["-I", "…\\ComfyUI-MCP\\comfy_mcp.py"]`.

Danach im Chat (Agent-Modus) einfach beschreiben, was für ein Bild entstehen soll. `rezepte_liste` zeigt alle Rezepte und welche Modelle noch fehlen. Rezepte ohne vorhandene Modelle blendet der MCP aus.

## Anpassen

| Was | Wo |
|---|---|
| Einstellungen | `ComfyUI-MCP\einstellungen.json`; rechner-eigene Abweichungen in `einstellungen.lokal.json` (wird nicht eingecheckt) |
| Rezepte | ein Ordner pro Rezept in `ComfyUI-MCP\rezepte\` (`steckbrief.json` + ComfyUI-Workflow im API-Format) |
| Bereiche (= MCP-Werkzeuge) | `ComfyUI-MCP\bereiche.json`, private Ergänzungen in `bereiche.lokal.json` |
| Figuren (Charakter-LoRAs) | LoRA auf `ComfyUI-MCP\Figur-einrichten.bat` ziehen (oder *Bilder & Rezepte → Figuren → + LoRA einrichten …*); Vorlage: `ComfyUI-MCP\figuren\_beispiel\figur.json` |

## Hinweise

- Der API-Key steht nur in `Config\llama-swap\config.yaml` bzw. in der Umgebungsvariable – beides nicht einchecken.
- Für Modelle und LoRAs gelten deren eigene Lizenzen.

## Lizenz

[MIT](LICENSE)
