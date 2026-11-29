# Local KI Manager auf einem neuen PC einrichten

Grundidee: Der Ordner **`LokalKI` wird komplett kopiert**. Fast alles ist portabel – nur Strata, ein paar Windows-Einstellungen und die Clients werden neu eingerichtet.

```
 1 Voraussetzungen ─► 2 Ordner kopieren ─► 3 Strata ─► 4 Key ─► 5 Firewall ─► 6 Start ─► 7 Clients ─► 8 Test
```

## 1. Voraussetzungen

| Was | Hinweis |
|---|---|
| Windows 10/11 x64 | |
| NVIDIA-Grafikkarte + **aktueller Treiber** | llama.cpp ist ein CUDA-13-Build, ComfyUI braucht einen neuen Treiber |
| Visual C++ Redistributable x64 | nur falls ComfyUI mit `c10.dll`-Fehler startet: <https://aka.ms/vc14/vc_redist.x64.exe> |
| Platz | ~300 GB+ (Strata-Modelle allein ~95 GB, Bildmodelle ~80 GB) |
| VS Code + GitHub Copilot | für Chat und Bild-MCP |

## 2. Ordner kopieren

Ganzen Ordner nach **`C:\Windows-Extras\LokalKI`** kopieren (z. B. `robocopy <Quelle> C:\Windows-Extras\LokalKI /E /MT:8`).

> **Gleicher Pfad = keine Anpassung.** Anderer Pfad → diese Stellen ändern:

| Datei | Was |
|---|---|
| `llama-swap\config.yaml` | Pfade in `macros` und allen `cmd:`-Zeilen |
| VS Code / Copilot CLI MCP-Konfiguration | Pfad zu `python.exe` und `comfy_mcp.py` |

Alles andere (`comfy-mcp`, Startmenü, `strata-serve.ps1`) arbeitet mit relativen Pfaden.

Danach einmal **`Local_KI_Manager\Knoten-verlinken.bat`** ausführen. Es verknüpft die eigenen ComfyUI-Knoten aus `comfy-mcp\custom_nodes` (z. B. Malen nach Zahlen) per Junction mit `ComfyUI\ComfyUI\custom_nodes`.

### Variante: aus GitHub statt Kopie

Repo **Local_KI_Manager** in den gewohnten Ordner klonen, damit alle Pfade stimmen:

```powershell
git clone https://github.com/Raychan87/Local_KI_Manager.git C:\Windows-Extras\LokalKI
```

Das Repo enthält nur die selbst erstellten Dateien (siehe `.gitignore`). Private Teile (eigene Figuren, `*.lokal.json`, `Handbuch.md`) sind nicht dabei. Zusätzlich nötig:

| Fehlt im Repo | Woher / wohin |
|---|---|
| `llama-swap\llama-swap.exe` | <https://github.com/mostlygeek/llama-swap/releases> (windows_amd64) |
| `llama-swap\config.yaml` | `config.vorlage.yaml` kopieren; Key kommt aus `LLAMA_SWAP_KEY` (Schritt 4, eigenen Key ausdenken, z. B. `sk-` + zufällige Zeichen) |
| `llama.cpp\` | CUDA-13-Build, siehe „Updates später“ |
| `ComfyUI\` | ComfyUI Portable (NVIDIA), dazu Custom Node `ComfyUI-MooshieTiledDiffusion` |
| Modelle (`ComfyUI\models\…`, `Modelle\`, `Strata-Daten\`) | Dateinamen stehen in `config.yaml` bzw. den Rezept-Workflows; im Chat zeigt `rezepte_liste`, was fehlt. Strata siehe Schritt 3 |
| `ffmpeg\` | siehe Schritt 8 |
| `Local_KI_Manager\Local_KI_Manager.exe` | `Local_KI_Manager\Tray\Bauen.bat` (.NET 10 SDK) |

## 3. Strata installieren (nicht portabel)

PowerShell:

```powershell
irm -TimeoutSec 120 https://github.com/Niko1221/Strata/releases/latest/download/install.ps1 | iex
```

**Neues** PowerShell-Fenster öffnen, dann die vorhandenen Modelle einbinden und das Preset `Q4` anlegen (es wird nichts neu geladen):

```powershell
strata launch --plan --model UD-IQ4_XS --data-dir "C:\Windows-Extras\LokalKI\Strata-Daten"
strata launch --model UD-IQ4_XS --data-dir "C:\Windows-Extras\LokalKI\Strata-Daten" --context 128k --port 8081 --save-preset "Q4" --yes --no-tui
strata launch --stop
```

Prüfen: `strata launch --list-presets` muss `Q4` zeigen.

## 4. API-Key als Umgebungsvariable

Key aus `llama-swap\config.yaml` (`apiKeys`) übernehmen bzw. bei neuer Einrichtung einen eigenen festlegen:

```powershell
setx LLAMA_SWAP_KEY "<Key aus config.yaml>"
```

Danach abmelden/anmelden (oder VS Code **komplett** neu starten).

## 5. Firewall (nur für Zugriff vom Notebook)

PowerShell **als Administrator**:

```powershell
netsh advfirewall firewall add rule name="LokalKI llama-swap" dir=in action=allow protocol=TCP localport=9292
```

## 6. Starten

`Local_KI_Manager\Local_KI_Manager.exe` starten (Tray-Icon mit LED). Rechtsklick → **Mit Windows starten** und **Verknüpfung auf den Desktop**.
Die exe ist eigenständig, auf dem neuen PC muss dafür nichts installiert werden.

> Fehlt `Local_KI_Manager.exe` oder wurde der Quellcode geändert: .NET 10 SDK installieren (https://dotnet.microsoft.com/download/dotnet/10.0), dann `Local_KI_Manager\Tray\Bauen.bat`.

## 7. Clients einrichten

| Client | Einstellung |
|---|---|
| VS Code Copilot – Chat-Modelle | OpenAI-kompatibel, Base-URL `http://127.0.0.1:9292/v1`, Key `LLAMA_SWAP_KEY`, Modell-IDs aus `llama-swap\config.yaml` |
| VS Code – Bild-MCP | `mcp.json`-Eintrag aus `README.md` |
| Copilot CLI – Bild-MCP | `%USERPROFILE%\.copilot\mcp-config.json`, Eintrag aus `README.md` |
| Notebook | wie VS Code, aber Base-URL `http://<PC-IP>:9292/v1` |

## 8. Python-Pakete (ComfyUI Portable)

Normalerweise schon im kopierten Ordner enthalten. Nur bei Fehlermeldungen nachinstallieren:

```powershell
cd C:\Windows-Extras\LokalKI\ComfyUI
.\python_embeded\python.exe -m pip install scipy pillow numpy
```

| Paket | Wofür | Wann |
|---|---|---|
| `scipy`, `pillow`, `numpy` | Malen nach Zahlen, Eingabebilder | jetzt |
| `psd-tools`, `clipparse` | Zeichnen in Schritten (PSD / Clip Studio) | später (Zeichnen in Schritten ist zurückgestellt) |

ComfyUI selbst aktualisieren: `ComfyUI\update\update_comfyui.bat`.

**ffmpeg** (für animierte Telegram-Sticker) ist portabel und liegt schon in `LokalKI\ffmpeg\`. Neu holen: `ffmpeg-release-essentials.zip` von <https://www.gyan.dev/ffmpeg/builds/>, entpacken, Ordner in `ffmpeg` umbenennen (darin `bin\ffmpeg.exe`).

## 9. Test

| Test | Erwartung |
|---|---|
| `Local_KI_Manager.exe` | LED wird grün, Statusfenster zeigt die Modelle |
| Browser `http://127.0.0.1:9292/ui` | llama-swap-Oberfläche |
| VS Code Chat mit `translategemma`: „Übersetze ins Deutsche: good morning“ | Antwort nach wenigen Sekunden |
| VS Code Agent-Modus: „Welche Bild-Rezepte gibt es?“ | Liste über `rezepte_liste` |
| „Erzeuge ein Anime-Bild: Katze mit Hut“ | Bild nach 1–5 Minuten in `comfy-mcp\bilder` |

## Updates später

Am einfachsten im Local KI Manager: Statusfenster → **Versionen** → rote Version anklicken. Von Hand:


| Teil | So geht's |
|---|---|
| llama-swap | neue `llama-swap.exe` (windows_amd64) von <https://github.com/mostlygeek/llama-swap/releases> ersetzen, `config.yaml` bleibt |
| llama.cpp | Ordner umbenennen (Sicherung), neue ZIPs `llama-…-bin-win-cuda-13.x-x64.zip` + `cudart-…` von <https://github.com/ggml-org/llama.cpp/releases> nach `llama.cpp\` entpacken |
| ComfyUI | `ComfyUI\update\update_comfyui.bat` |
| Strata | Installationsbefehl aus Schritt 3 erneut ausführen |
