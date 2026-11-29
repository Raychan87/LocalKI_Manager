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

Ganzen Ordner an einen **beliebigen Ort** kopieren (z. B. `robocopy <Quelle> D:\LokalKI /E /MT:8`). Alle Pfade sind relativ zum LokalKI-Ordner – es muss nichts angepasst werden.

Beim ersten Start verknüpft der Local KI Manager die eigenen ComfyUI-Knoten aus `ComfyUI-MCP\custom_nodes` (z. B. Malen nach Zahlen) per Junction mit `Tools\ComfyUI\ComfyUI\custom_nodes` und zieht Autostart und Desktop-Verknüpfung auf den neuen Ort nach.

### Variante: aus GitHub statt Kopie

```powershell
git clone https://github.com/Raychan87/Local_KI_Manager.git D:\LokalKI
```

Das Repo enthält nur die selbst erstellten Dateien (siehe `.gitignore`). Private Teile (eigene Figuren, `*.lokal.json`, `Handbuch.md`) sind nicht dabei. Zusätzlich nötig:

| Fehlt im Repo | Woher / wohin |
|---|---|
| `Tools\llama-swap\llama-swap.exe` | <https://github.com/mostlygeek/llama-swap/releases> (windows_amd64) |
| `Config\llama-swap\config.yaml` | `config.vorlage.yaml` daneben kopieren; Key kommt aus `LLAMA_SWAP_KEY` (Schritt 4, eigenen Key ausdenken, z. B. `sk-` + zufällige Zeichen) |
| `Tools\llama.cpp\` | CUDA-13-Build, siehe „Updates später“ |
| `Tools\ComfyUI\` | ComfyUI Portable (NVIDIA), dazu Custom Node `ComfyUI-MooshieTiledDiffusion` |
| Modelle (`Tools\ComfyUI\ComfyUI\models\…`, `Data\Models\`, `Data\Strata\`) | Dateinamen stehen in `config.yaml` bzw. den Rezept-Workflows; im Chat zeigt `rezepte_liste`, was fehlt. Strata siehe Schritt 3 |
| `Tools\ffmpeg\` | siehe Schritt 8 |
| `Local_KI_Manager.exe` | `Manager\Bauen.bat` (.NET 10 SDK) oder aus dem Release |

## 3. Strata installieren (nicht portabel)

PowerShell:

```powershell
irm -TimeoutSec 120 https://github.com/Niko1221/Strata/releases/latest/download/install.ps1 | iex
```

**Neues** PowerShell-Fenster öffnen, dann die vorhandenen Modelle einbinden und das Preset `Q4` anlegen (es wird nichts neu geladen; `<LokalKI>` = dein Ordner):

```powershell
strata launch --plan --model UD-IQ4_XS --data-dir "<LokalKI>\Data\Strata"
strata launch --model UD-IQ4_XS --data-dir "<LokalKI>\Data\Strata" --context 128k --port 8081 --save-preset "Q4" --yes --no-tui
strata launch --stop
```

Prüfen: `strata launch --list-presets` muss `Q4` zeigen; `strata launch --preset Q4 --plan` muss „Nothing to download“ melden.
Strata ist die einzige feste Installation: Wird der LokalKI-Ordner später verschoben, merkt sich Strata noch den alten Datenordner – dann die Befehle oben mit dem neuen Pfad wiederholen.

## 4. API-Key als Umgebungsvariable

Key aus `Config\llama-swap\config.yaml` (`apiKeys`) übernehmen bzw. bei neuer Einrichtung einen eigenen festlegen:

```powershell
setx LLAMA_SWAP_KEY "<Key aus config.yaml>"
```

Danach abmelden/anmelden (oder VS Code **komplett** neu starten).

## 5. Firewall (nur für Zugriff vom Notebook)

PowerShell **als Administrator**:

```powershell
netsh advfirewall firewall add rule name="LokalKI llama-swap" dir=in action=allow protocol=TCP localport=9292
netsh advfirewall firewall add rule name="LokalKI Bild-MCP" dir=in action=allow protocol=TCP localport=9294
```

9292 = Chat-Modelle (llama-swap), 9294 = Bild-MCP. Fragt Windows beim ersten Start trotzdem nach `python.exe`, nur **Private Netzwerke** erlauben.

## 6. Starten

`Local_KI_Manager.exe` im LokalKI-Ordner starten (Tray-Icon mit LED). Rechtsklick → **Mit Windows starten** und **Verknüpfung auf den Desktop**.
Die exe ist eigenständig, auf dem neuen PC muss dafür nichts installiert werden.

> Fehlt `Local_KI_Manager.exe` oder wurde der Quellcode geändert: .NET 10 SDK installieren (https://dotnet.microsoft.com/download/dotnet/10.0), dann `Manager\Bauen.bat`.

## 7. Clients einrichten

| Client | Einstellung |
|---|---|
| VS Code Copilot – Chat-Modelle | OpenAI-kompatibel, Base-URL `http://127.0.0.1:9292/v1`, Key `LLAMA_SWAP_KEY`, Modell-IDs aus `Config\llama-swap\config.yaml` |
| VS Code – Bild-MCP | `mcp.json`-Eintrag aus `README.md` (Vorlage: `Config\VSCode\mcp.json.vorlage`) |
| Copilot CLI – Bild-MCP | `%USERPROFILE%\.copilot\mcp-config.json`, Eintrag aus `README.md` |
| Notebook | wie VS Code, aber `http://<PC-IP>:9292/v1` bzw. `http://<PC-IP>:9294/mcp`; `LLAMA_SWAP_KEY` auch dort setzen |

## 8. Python-Pakete (ComfyUI Portable)

Normalerweise schon im kopierten Ordner enthalten. Nur bei Fehlermeldungen nachinstallieren:

```powershell
cd <LokalKI>\Tools\ComfyUI
.\python_embeded\python.exe -m pip install scipy pillow numpy
```

| Paket | Wofür | Wann |
|---|---|---|
| `scipy`, `pillow`, `numpy` | Malen nach Zahlen, Eingabebilder | jetzt |
| `psd-tools`, `clipparse` | Zeichnen in Schritten (PSD / Clip Studio) | später (Zeichnen in Schritten ist zurückgestellt) |

ComfyUI selbst aktualisieren: im Local KI Manager (Statusfenster → Versionen) oder `Tools\ComfyUI\update\update_comfyui.bat`.

**ffmpeg** (für animierte Telegram-Sticker) ist portabel und liegt schon in `Tools\ffmpeg\`. Neu holen: `ffmpeg-release-essentials.zip` von <https://www.gyan.dev/ffmpeg/builds/>, entpacken, Ordner in `ffmpeg` umbenennen und nach `Tools\` legen (darin `bin\ffmpeg.exe`).

## 9. Test

| Test | Erwartung |
|---|---|
| `Local_KI_Manager.exe` | LED wird grün, Statusfenster zeigt die Modelle und „Bild-MCP bereit · Port 9294“ |
| Browser `http://127.0.0.1:9294/gesund` | `{"ok": true, …}` |
| Browser `http://127.0.0.1:9292/ui` | llama-swap-Oberfläche |
| VS Code Chat mit `translategemma`: „Übersetze ins Deutsche: good morning“ | Antwort nach wenigen Sekunden |
| VS Code Agent-Modus: „Welche Bild-Rezepte gibt es?“ | Liste über `rezepte_liste` |
| „Erzeuge ein Anime-Bild: Katze mit Hut“ | Bild nach 1–5 Minuten in `Data\Images` |

## Updates später

Am einfachsten im Local KI Manager: Statusfenster → **Versionen** → rote Version anklicken. Von Hand:


| Teil | So geht's |
|---|---|
| llama-swap | neue `llama-swap.exe` (windows_amd64) von <https://github.com/mostlygeek/llama-swap/releases> ersetzen, `config.yaml` bleibt |
| llama.cpp | Ordner umbenennen (Sicherung), neue ZIPs `llama-…-bin-win-cuda-13.x-x64.zip` + `cudart-…` von <https://github.com/ggml-org/llama.cpp/releases> nach `llama.cpp\` entpacken |
| ComfyUI | `Tools\ComfyUI\update\update_comfyui.bat` |
| Strata | Installationsbefehl aus Schritt 3 erneut ausführen |
