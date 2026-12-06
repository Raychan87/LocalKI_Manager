# Local KI Manager auf einem neuen PC einrichten

[English](install.md) · **Deutsch**

Grundidee: Ordner anlegen (aus GitHub oder als Kopie eines bestehenden PCs), `Local_KI_Manager.exe` starten – den Rest richtet der Manager ein. Alles ist portabel, nur Strata (optional) wird fest installiert.

```
 1 Voraussetzungen ─► 2 Ordner ─► 3 Erster Start ─► 4 Modelle ─► 5 Firewall ─► 6 Clients ─► 7 Test
```

## 1. Voraussetzungen

| Was | Hinweis |
|---|---|
| Windows 10/11 x64 | |
| NVIDIA-Grafikkarte + **aktueller Treiber** | llama.cpp ist ein CUDA-13-Build, ComfyUI braucht einen neuen Treiber |
| Visual C++ Redistributable x64 | nur falls ComfyUI mit `c10.dll`-Fehler startet: <https://aka.ms/vc14/vc_redist.x64.exe> |
| Platz | ~300 GB+ (Strata-Modelle allein ~95 GB, Bildmodelle ~80 GB) |
| VS Code + GitHub Copilot | für Chat und Bild-MCP |

## 2. Ordner

**Neu aus GitHub:** Repo klonen oder als ZIP herunterladen und entpacken – an einen beliebigen Ort, z. B.:

```powershell
git clone https://github.com/Raychan87/LocalKI_Manager.git D:\LokalKI
```

Das Repo enthält die eigenen Dateien und die leere Ordnerstruktur (`Tools\`, `Data\…` mit je einer `LIESMICH.txt`). `Local_KI_Manager.exe` aus dem Release in den Ordner legen (oder `Manager\build.bat`, braucht das .NET 10 SDK).

**Kopie eines bestehenden PCs:** Ganzen Ordner an einen beliebigen Ort kopieren (z. B. `robocopy <Quelle> D:\LokalKI /E /MT:8`). Alle Pfade sind relativ – nichts anpassen. Nur Strata merkt sich seinen Datenordner (siehe Schritt 4).

## 3. Erster Start

`Local_KI_Manager.exe` starten. Der Manager

| Was | Wie |
|---|---|
| legt fehlende Ordner an | `Tools\`, `Data\Models`, `Data\Images`, `Data\Logs` … |
| legt `Config\llama-swap\config.yaml` an | Kopie von `config.vorlage.yaml` (nur ComfyUI, noch keine Sprachmodelle – die richtet der Manager ein, siehe 4.); der Key darin kommt aus der Umgebungsvariable |
| erzeugt einen API-Key | nur wenn `LLAMA_SWAP_KEY` fehlt: zufälliger Key `sk-…`, als Benutzer-Umgebungsvariable gesetzt, einmal angezeigt und in die Zwischenablage kopiert (für das Notebook) |
| bietet fehlende Programme an | Dialog mit Haken: **llama-swap** (Pflicht), **llama.cpp** (optional, vorausgewählt), **ComfyUI** (ca. 2 GB, optional), **ffmpeg** (optional), **Strata** (optional, fest installiert), **exllamav3** (optional, ca. 6 GB) |
| verknüpft die eigenen ComfyUI-Knoten | Junction `Tools\ComfyUI\ComfyUI\custom_nodes\…` → `ComfyUI-MCP\custom_nodes\…` |
| blendet aus, was fehlt | Modelle ohne installiertes Programm oder ohne Modelldatei bietet llama-swap nicht an (`config.aktiv.yaml`); im Statusfenster steht „ausgeblendet (…)“ |

Später nachinstallieren oder aktualisieren: Statusfenster → **Versionen** → „fehlt → installieren“ bzw. „→ vX (Update)“. ComfyUI bringt die Zusatzknoten `ComfyUI-MooshieTiledDiffusion` und `ComfyUI_UltimateSDUpscale` mit, die die Rezepte der Stufe „high“ zum Hochskalieren brauchen.

> Laufende Programme (VS Code, Copilot CLI) sehen einen neu gesetzten Key erst nach einem Neustart.

## 4. Modelle

| Wohin | Was |
|---|---|
| `Data\Models\` | GGUF-Dateien für llama.cpp – am einfachsten **Tray → „Modelle …“**, Reiter llama.cpp (sucht und lädt von Hugging Face oder nimmt eine vorhandene Datei, trägt das Modell ein und zeigt den VRAM-Bedarf); von Hand: Datei ablegen und in `config.yaml` eintragen (`-m ${modelle}/…`) |
| `Tools\ComfyUI\ComfyUI\models\…` | Bildmodelle – am einfachsten **Tray → „ComfyUI - Rezepte …“** („Alle fehlenden laden“ bzw. je Rezept; der Manager lädt die Dateien in den richtigen Ordner und prüft sie per SHA256). Rezepte ohne ihre Modelle blendet der Bild-MCP aus; im Chat zeigt `list_recipes`, was fehlt. Quellen: `ComfyUI-MCP\models.json` (Lizenzen der Modelle beachten). Für Downloads mit Anmeldung: `HF_TOKEN` bzw. `CIVITAI_TOKEN` setzen |
| `Data\Models\exl3\` | EXL3-Modelle für exllamav3, je Modell ein Ordner (`config.json` + `.safetensors`) – am einfachsten **Tray → „Modelle …“**, Reiter exllamav3 (sucht auf Hugging Face, je bpw eine Variante, oder übernimmt einen vorhandenen Ordner) |
| `Data\Strata\` | Strata-Modelle (nur mit Strata) |

**Strata (optional):** installiert der Manager (offizielles Installationsskript im Konsolenfenster). Modelle danach am einfachsten über **Tray → „Strata-Modelle …“**: Das öffnet den Strata-Launcher; dort ein Modell aussuchen (wird geladen) und als Preset speichern. Nach dem Schließen trägt der Manager jedes neue Preset automatisch als Modell in `config.yaml` ein (markierter Abschnitt am Ende von `models:` plus GPU-Gruppe, vorher Sicherung in `Data\Backup\config`) und startet llama-swap neu. Gelöschte Presets werden ausgeblendet.

Von Hand geht es so, z. B. für das Preset `Q4` (`<LokalKI>` = dein Ordner; vorhandene Dateien werden nicht neu geladen):

```powershell
strata launch --plan --model UD-IQ4_XS --data-dir "<LokalKI>\Data\Strata"
strata launch --model UD-IQ4_XS --data-dir "<LokalKI>\Data\Strata" --context 128k --port 8081 --save-preset "Q4" --yes --no-tui
strata launch --stop
```

Prüfen: `strata launch --list-presets` muss `Q4` zeigen; `strata launch --preset Q4 --plan` muss „Nothing to download“ melden.
Strata ist die einzige feste Installation: Wird der LokalKI-Ordner später verschoben, merkt sich Strata noch den alten Datenordner – dann die Befehle oben mit dem neuen Pfad wiederholen.

## 5. Firewall (nur für Zugriff vom Notebook)

PowerShell **als Administrator**:

```powershell
netsh advfirewall firewall add rule name="LokalKI llama-swap" dir=in action=allow protocol=TCP localport=9292
netsh advfirewall firewall add rule name="LokalKI Bild-MCP" dir=in action=allow protocol=TCP localport=9294
```

9292 = Chat-Modelle (llama-swap), 9294 = Bild-MCP. Fragt Windows beim ersten Start trotzdem nach `python.exe`, nur **Private Netzwerke** erlauben.

Im Tray: Rechtsklick → **Einstellungen …** → Reiter **Allgemein**: **Mit Windows starten** und **Verknüpfung auf dem Desktop anlegen**. Die exe ist eigenständig, dafür muss nichts installiert werden.
## 6. Clients einrichten

| Client | Einstellung |
|---|---|
| VS Code Copilot – Chat-Modelle | OpenAI-kompatibel, Base-URL `http://127.0.0.1:9292/v1`, Key `LLAMA_SWAP_KEY`, Modell-IDs aus `Config\llama-swap\config.yaml` |
| VS Code – Bild-MCP | `mcp.json`-Eintrag aus der [README](../README.de.md#bild-mcp) (Vorlage: `Config\VSCode\mcp.json.vorlage`) |
| Copilot CLI – Bild-MCP | `%USERPROFILE%\.copilot\mcp-config.json`, Eintrag aus der [README](../README.de.md#bild-mcp) |
| Notebook | wie VS Code, aber `http://<PC-IP>:9292/v1` bzw. `http://<PC-IP>:9294/mcp`; `LLAMA_SWAP_KEY` auch dort setzen (derselbe Key wie auf dem PC) |
| Local KI Chat | `Local_KI_Chat.exe` starten (auf dem PC auch Tray → „Chat öffnen“); beim ersten Start ⚙ Einstellungen: Server (`127.0.0.1` bzw. IP des PCs) und Key (oder `LLAMA_SWAP_KEY` gesetzt lassen). Auf dem Notebook genügt die exe allein |

## 7. Test

| Test | Erwartung |
|---|---|
| `Local_KI_Manager.exe` | LED wird grün, Statusfenster zeigt die Modelle und „Bild-MCP bereit · Port 9294“ |
| Browser `http://127.0.0.1:9294/health` | `{"ok": true, …}` |
| Browser `http://127.0.0.1:9292/ui` | llama-swap-Oberfläche |
| VS Code Chat mit einem im Manager eingerichteten Modell: „Übersetze ins Deutsche: good morning“ | Antwort nach wenigen Sekunden |
| VS Code Agent-Modus: „Welche Bild-Rezepte gibt es?“ | Liste über `list_recipes` |
| „Erzeuge ein Anime-Bild: Katze mit Hut“ | Bild nach 1–5 Minuten in `Data\Images` |

## Python-Pakete (ComfyUI Portable)

Sind in ComfyUI Portable enthalten. Nur bei Fehlermeldungen nachinstallieren:

```powershell
cd <LokalKI>\Tools\ComfyUI
.\python_embeded\python.exe -m pip install scipy pillow numpy
```

| Paket | Wofür | Wann |
|---|---|---|
| `scipy`, `pillow`, `numpy` | Malen nach Zahlen, Eingabebilder | jetzt |
| `psd-tools`, `clipparse` | Zeichnen in Schritten (PSD / Clip Studio) | später (Zeichnen in Schritten ist zurückgestellt) |

ComfyUI selbst aktualisieren: im Local KI Manager (Statusfenster → Versionen) oder `Tools\ComfyUI\update\update_comfyui.bat`.

**exllamav3 (optional, nur NVIDIA):** installiert der Manager im Konsolenfenster (einige Minuten, ca. 6 GB): [uv](https://github.com/astral-sh/uv) nach `Tools\uv\`, den Quelltext von [TabbyAPI](https://github.com/theroyallab/tabbyAPI) (dem Server für exllamav3) nach `Tools\TabbyAPI\`; uv holt dann Python 3.12 nach `Tools\uv\python\` und installiert PyTorch, exllamav3 und die übrigen Pakete in `Tools\TabbyAPI\venv\` – je nach Treiber CUDA 13 oder 12.8 (mindestens CUDA 12.8 nötig). Fest installiert wird nichts. llama-swap startet TabbyAPI über `Config\TabbyAPI\tabby-serve.py` (Makro `${tabby}` in `config.yaml`; ältere Konfigurationen bekommen das Makro mit dem ersten EXL3-Modell).

**ffmpeg** (für animierte Telegram-Sticker) installiert der Manager nach `Tools\ffmpeg\`. Von Hand: `ffmpeg-…-essentials_build.zip` von <https://github.com/GyanD/codexffmpeg/releases> entpacken, Ordner in `ffmpeg` umbenennen und nach `Tools\` legen (darin `bin\ffmpeg.exe`).

## Updates später

Am einfachsten im Local KI Manager: Statusfenster → **Versionen** → rote Version anklicken (fehlende Teile: „fehlt → installieren“). Von Hand:


| Teil | So geht's |
|---|---|
| llama-swap | neue `llama-swap.exe` (windows_amd64) von <https://github.com/mostlygeek/llama-swap/releases> in `Tools\llama-swap\` ersetzen, `config.yaml` bleibt |
| llama.cpp | Ordner umbenennen (Sicherung), neue ZIPs `llama-…-bin-win-cuda-13.x-x64.zip` + `cudart-…` von <https://github.com/ggml-org/llama.cpp/releases> nach `Tools\llama.cpp\` entpacken |
| ComfyUI | `Tools\ComfyUI\update\update_comfyui.bat` |
| Strata | `strata update` bzw. `irm -TimeoutSec 120 https://github.com/Niko1221/Strata/releases/latest/download/install.ps1 \| iex` |
| exllamav3 | Quelltext von TabbyAPI in `Tools\TabbyAPI\` erneuern (`venv\` behalten), dann in diesem Ordner: `..\uv\uv.exe pip install --python venv\Scripts\python.exe ".[cu13]"` (`cu12` bei Treibern unter CUDA 13) |
