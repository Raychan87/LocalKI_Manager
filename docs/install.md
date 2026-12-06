# Setting up Local KI Manager on a new PC

**English** · [Deutsch](install.de.md)

Basic idea: create the folder (from GitHub or as a copy from an existing PC), start `Local_KI_Manager.exe` – the Manager sets up the rest. Everything is portable; only Strata (optional) is installed permanently.

> The programs' user interface is in German. Button and menu names are quoted here as they appear in the program, followed by an English translation in parentheses.

```
 1 Requirements ─► 2 Folder ─► 3 First start ─► 4 Models ─► 5 Firewall ─► 6 Clients ─► 7 Test
```

## 1. Requirements

| What | Note |
|---|---|
| Windows 10/11 x64 | |
| NVIDIA graphics card + **current driver** | llama.cpp is a CUDA 13 build, ComfyUI needs a recent driver |
| Visual C++ Redistributable x64 | only if ComfyUI starts with a `c10.dll` error: <https://aka.ms/vc14/vc_redist.x64.exe> |
| Disk space | ~300 GB+ (Strata models alone ~95 GB, image models ~80 GB) |
| VS Code + GitHub Copilot | for chat and image MCP |

## 2. Folder

**New from GitHub:** clone the repo or download it as a ZIP and extract it – to any location, e.g.:

```powershell
git clone https://github.com/Raychan87/LocalKI_Manager.git D:\LokalKI
```

The repo contains the project's own files and the empty folder structure (`Tools\`, `Data\…`, each with a `LIESMICH.txt`). Put `Local_KI_Manager.exe` from the release into the folder (or run `Manager\build.bat`, needs the .NET 10 SDK).

**Copy of an existing PC:** copy the whole folder to any location (e.g. `robocopy <source> D:\LokalKI /E /MT:8`). All paths are relative – nothing needs to be adjusted. Only Strata remembers its data folder (see step 4).

## 3. First start

Start `Local_KI_Manager.exe`. The Manager

| What | How |
|---|---|
| creates missing folders | `Tools\`, `Data\Models`, `Data\Images`, `Data\Logs` … |
| creates `Config\llama-swap\config.yaml` | copy of `config.vorlage.yaml` (ComfyUI only, no language models yet – the manager sets those up, see 4.); the key in it comes from the environment variable |
| generates an API key | only if `LLAMA_SWAP_KEY` is missing: random key `sk-…`, set as a user environment variable, shown once and copied to the clipboard (for the laptop) |
| offers missing programs | dialog with checkboxes: **llama-swap** (required), **llama.cpp** (optional, preselected), **ComfyUI** (approx. 2 GB, optional), **ffmpeg** (optional), **Strata** (optional, installed permanently), **exllamav3** (optional, approx. 6 GB) |
| links the custom ComfyUI nodes | junction `Tools\ComfyUI\ComfyUI\custom_nodes\…` → `ComfyUI-MCP\custom_nodes\…` |
| hides what is missing | llama-swap does not offer models without an installed program or without a model file (`config.aktiv.yaml`); the status window shows „ausgeblendet (…)“ (hidden) |

Install or update later: status window → **Versionen** (versions) → „fehlt → installieren“ (missing → install) or „→ vX (Update)“. ComfyUI comes with the additional nodes `ComfyUI-MooshieTiledDiffusion` and `ComfyUI_UltimateSDUpscale`, which the “high” recipes need for upscaling.

> Running programs (VS Code, Copilot CLI) only see a newly set key after a restart.

## 4. Models

| Where | What |
|---|---|
| `Data\Models\` | GGUF files for llama.cpp – easiest via **tray → „Modelle …“** (models), tab llama.cpp (searches and downloads from Hugging Face or takes an existing file, adds the model and shows the VRAM requirement); by hand: place the file and add it to `config.yaml` (`-m ${modelle}/…`) |
| `Tools\ComfyUI\ComfyUI\models\…` | image models – easiest via **tray → „ComfyUI - Rezepte …“** (ComfyUI – recipes; „Alle fehlenden laden“ (load all missing) or per recipe; the Manager downloads the files into the right folder and verifies them via SHA256). The image MCP hides recipes without their models; in the chat, `list_recipes` shows what is missing. Sources: `ComfyUI-MCP\models.json` (mind the model licenses). For downloads that require a login: set `HF_TOKEN` or `CIVITAI_TOKEN` |
| `Data\Models\exl3\` | EXL3 models for exllamav3, one folder per model (`config.json` + `.safetensors`) – easiest via **tray → „Modelle …“**, tab exllamav3 (searches Hugging Face, one variant per bpw, or takes an existing folder) |
| `Data\Strata\` | Strata models (only with Strata) |

**Strata (optional):** installed by the Manager (official install script in a console window). Then add models most easily via **tray → „Strata-Modelle …“** (Strata models): this opens the Strata launcher; pick a model there (it gets downloaded) and save it as a preset. After closing, the Manager automatically adds every new preset as a model to `config.yaml` (marked section at the end of `models:` plus GPU group, with a backup in `Data\Backup\config` first) and restarts llama-swap. Deleted presets are hidden.

By hand, e.g. for the preset `Q4` (`<LokalKI>` = your folder; existing files are not downloaded again):

```powershell
strata launch --plan --model UD-IQ4_XS --data-dir "<LokalKI>\Data\Strata"
strata launch --model UD-IQ4_XS --data-dir "<LokalKI>\Data\Strata" --context 128k --port 8081 --save-preset "Q4" --yes --no-tui
strata launch --stop
```

Check: `strata launch --list-presets` must show `Q4`; `strata launch --preset Q4 --plan` must report "Nothing to download".
Strata is the only permanent installation: if the LokalKI folder is moved later, Strata still remembers the old data folder – then repeat the commands above with the new path.

## 5. Firewall (only for access from a laptop)

PowerShell **as administrator**:

```powershell
netsh advfirewall firewall add rule name="LokalKI llama-swap" dir=in action=allow protocol=TCP localport=9292
netsh advfirewall firewall add rule name="LokalKI Bild-MCP" dir=in action=allow protocol=TCP localport=9294
```

9292 = chat models (llama-swap), 9294 = image MCP. If Windows still asks about `python.exe` on first start, only allow **private networks**.

In the tray: right click → **Einstellungen …** (settings) → tab **Allgemein** (general): **Mit Windows starten** (start with Windows) and **Verknüpfung auf dem Desktop anlegen** (create desktop shortcut). The exe is self-contained; nothing needs to be installed for it.

## 6. Setting up clients

| Client | Setting |
|---|---|
| VS Code Copilot – chat models | OpenAI-compatible, base URL `http://127.0.0.1:9292/v1`, key `LLAMA_SWAP_KEY`, model IDs from `Config\llama-swap\config.yaml` |
| VS Code – image MCP | `mcp.json` entry from the [README](../README.md#image-mcp) (template: `Config\VSCode\mcp.json.vorlage`) |
| Copilot CLI – image MCP | `%USERPROFILE%\.copilot\mcp-config.json`, entry from the [README](../README.md#image-mcp) |
| Laptop | like VS Code, but `http://<PC-IP>:9292/v1` or `http://<PC-IP>:9294/mcp`; set `LLAMA_SWAP_KEY` there as well (the same key as on the PC) |
| Local KI Chat | start `Local_KI_Chat.exe` (on the PC also tray → „Chat öffnen“ (open chat)); on first start ⚙ settings: server (`127.0.0.1` or IP of the PC) and key (or leave `LLAMA_SWAP_KEY` set). On the laptop the exe alone is enough |

## 7. Test

| Test | Expected |
|---|---|
| `Local_KI_Manager.exe` | LED turns green, status window shows the models and „Bild-MCP bereit · Port 9294“ (image MCP ready) |
| Browser `http://127.0.0.1:9294/health` | `{"ok": true, …}` |
| Browser `http://127.0.0.1:9292/ui` | llama-swap UI |
| VS Code chat with a model set up in the manager: "Translate into German: good morning" | answer after a few seconds |
| VS Code agent mode: "Which image recipes are there?" | list via `list_recipes` |
| "Create an anime image: cat with a hat" | image after 1–5 minutes in `Data\Images` |

## Python packages (ComfyUI Portable)

Included in ComfyUI Portable. Only install them if you get error messages:

```powershell
cd <LokalKI>\Tools\ComfyUI
.\python_embeded\python.exe -m pip install scipy pillow numpy
```

| Package | Used for | When |
|---|---|---|
| `scipy`, `pillow`, `numpy` | paint by numbers, input images | now |
| `psd-tools`, `clipparse` | drawing in steps (PSD / Clip Studio) | later (drawing in steps is on hold) |

Update ComfyUI itself: in the Local KI Manager (status window → Versionen (versions)) or `Tools\ComfyUI\update\update_comfyui.bat`.

**exllamav3 (optional, NVIDIA only):** installed by the Manager in a console window (several minutes, approx. 6 GB): [uv](https://github.com/astral-sh/uv) into `Tools\uv\`, the source of [TabbyAPI](https://github.com/theroyallab/tabbyAPI) (the server for exllamav3) into `Tools\TabbyAPI\`; uv then fetches Python 3.12 into `Tools\uv\python\` and installs PyTorch, exllamav3 and the other packages into `Tools\TabbyAPI\venv\` – CUDA 13 or 12.8 depending on the driver (at least CUDA 12.8 is required). Nothing is installed permanently. llama-swap starts TabbyAPI via `Config\TabbyAPI\tabby-serve.py` (macro `${tabby}` in `config.yaml`; older configurations get the macro with the first EXL3 model).

**ffmpeg** (for animated Telegram stickers) is installed by the Manager into `Tools\ffmpeg\`. By hand: extract `ffmpeg-…-essentials_build.zip` from <https://github.com/GyanD/codexffmpeg/releases>, rename the folder to `ffmpeg` and put it into `Tools\` (containing `bin\ffmpeg.exe`).

## Updates later

Easiest in the Local KI Manager: status window → **Versionen** (versions) → click the red version (missing parts: „fehlt → installieren“ (missing → install)). By hand:

| Part | How |
|---|---|
| llama-swap | replace `llama-swap.exe` (windows_amd64) from <https://github.com/mostlygeek/llama-swap/releases> in `Tools\llama-swap\`, `config.yaml` stays |
| llama.cpp | rename the folder (backup), extract the new ZIPs `llama-…-bin-win-cuda-13.x-x64.zip` + `cudart-…` from <https://github.com/ggml-org/llama.cpp/releases> into `Tools\llama.cpp\` |
| ComfyUI | `Tools\ComfyUI\update\update_comfyui.bat` |
| Strata | `strata update` or `irm -TimeoutSec 120 https://github.com/Niko1221/Strata/releases/latest/download/install.ps1 \| iex` |
| exllamav3 | update the TabbyAPI source in `Tools\TabbyAPI\` (keep `venv\`), then in that folder: `..\uv\uv.exe pip install --python venv\Scripts\python.exe ".[cu13]"` (`cu12` for drivers below CUDA 13) |
