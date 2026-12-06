# Local KI Manager

**English** · [Deutsch](README.de.md)

Local AI on a Windows PC with an NVIDIA graphics card: chat/code models and image generation behind **one address**, controlled by a small tray program.

> The programs' user interface is in German. Button and menu names are quoted here as they appear in the program, followed by an English translation in parentheses.

```
  VS Code (Copilot) · Copilot CLI · other OpenAI-compatible clients
                │  OpenAI API (/v1)          │  MCP (image tools)
                ▼                            ▼
  ┌─────────────────── llama-swap  :9292 ───────────────────┐     ComfyUI-MCP :9294
  │  starts the right model, switches the GPU over          │◄────(recipes)
  ├────────────┬──────────────┬──────────────┬──────────────┤
  │ Strata     │ llama.cpp    │ exllamav3    │ ComfyUI      │
  │ code/agent │ GGUF models  │ EXL3 models  │ image models │
  └────────────┴──────────────┴──────────────┴──────────────┘
        only one of them runs on the GPU at a time
```

## Screenshots

<table>
<tr>
<td width="68%"><img src="docs/images/chat.png" alt="Local KI Chat"></td>
<td width="32%"><img src="docs/images/manager.png" alt="Local KI Manager – status window"></td>
</tr>
<tr>
<td><b>Local KI Chat</b> – a dedicated chat for all llama-swap models: Markdown, tables, code and Mermaid diagrams, live tokens/s and prompt progress at the top, model list at the top right.</td>
<td><b>Manager</b> – status window in the tray: loaded models, RAM/VRAM/GPU, image progress with recipe and seed, tokens/s of the last request, versions, preload/unload a model; buttons for chat, models and ComfyUI.</td>
</tr>
</table>

<table>
<tr>
<td width="50%"><img src="docs/images/chat_bild_fortschritt.png" alt="Image being generated"></td>
<td width="50%"><img src="docs/images/chat_bild.png" alt="Finished image in the chat"></td>
</tr>
<tr>
<td><b>Images in the chat</b> – the model calls the image tools of the ComfyUI-MCP; progress (step x/y) is shown live.</td>
<td>The finished image appears directly in the answer, with recipe, model, LoRA and seed below it; the <i>Bilder</i> (images) tab collects all images.</td>
</tr>
</table>

## Folders

```
LokalKI\
├─ Local_KI_Manager.exe      tray program (built from Manager\)
├─ Local_KI_Chat.exe         chat program (built from Chat\, also runs on its own on a laptop)
├─ Manager\                  source code of the Manager (C#, .NET 10: Core\, Windows\, Linux\), icon, build.bat, build.sh
├─ Chat\                     source code of the chat (C# + WebView2, UI in ui\), build.bat
├─ ComfyUI-MCP\              image MCP: comfy_mcp.py, recipes, characters, extras, custom ComfyUI nodes (custom_nodes)
├─ Config\
│  ├─ llama-swap\            config.vorlage.yaml (→ config.yaml with key, not in the repo)
│  ├─ Strata\                strata-serve.ps1 (starts Strata for llama-swap)
│  ├─ TabbyAPI\              tabby-serve.py (starts TabbyAPI/exllamav3 for llama-swap)
│  └─ VSCode\                mcp.json.vorlage, chat agent Schnell.agent.md
├─ Tools\                    external, not in the repo: llama-swap\, llama.cpp\, ComfyUI\, ffmpeg\, TabbyAPI\, uv\
└─ Data\                     not in the repo: Models\ (GGUF; exl3\ for EXL3), Strata\, Images\, Logs\, Downloads\
```

All paths are **relative** to the LokalKI folder – it can live anywhere and be copied. Only Strata is installed permanently (data folder `Data\Strata`).

| Part | What it does |
|---|---|
| **Local KI Manager** | Tray program: LED status, status window (loaded models, RAM/VRAM/GPU/CPU, image progress, tokens/s), preload a model, install and update llama-swap, llama.cpp, ComfyUI, Strata and exllamav3 (everything except llama-swap is optional), autostart, image MCP as a service, links the custom ComfyUI nodes. The AI only runs while the program is running. |
| **ComfyUI-MCP** | MCP server for VS Code/Copilot (HTTP on port 9294 or stdio): offers image tools and turns them into ComfyUI jobs based on **recipes** (model + workflow + settings). Custom ComfyUI nodes in `custom_nodes\`, e.g. paint by numbers (prints the original line art; A5, A4 or A3, portrait or landscape) and a ToonOut loader (anime cut-out for animated stickers). |
| **Local KI Chat** | Dedicated chat program for llama-swap and the image MCP – on the PC or over the network (see below). |
| **Config** | llama-swap template with all models, start scripts for Strata and TabbyAPI (exllamav3), VS Code templates |

## Setup (short)

In detail: **[docs/install.md](docs/install.md)**.

1. Clone the repo into any folder, or download it as a ZIP and extract it (e.g. `D:\LokalKI`).
2. Put `Local_KI_Manager.exe` from the [release](https://github.com/Raychan87/LocalKI_Manager/releases) into this folder (or build it yourself: `Manager\build.bat`, needs the .NET 10 SDK) and start it.
3. On first start the Manager sets up everything needed:
   - creates `Config\llama-swap\config.yaml` from the template,
   - generates an API key and sets it as the environment variable `LLAMA_SWAP_KEY`,
   - offers to install missing programs: **llama-swap** (required), **llama.cpp**, **ComfyUI** and **ffmpeg** (optional, preselected), **Strata** and **exllamav3** (optional).
4. Add models: GGUF files go to `Data\Models` (names are in `config.yaml`), EXL3 models to `Data\Models\exl3` (one folder per model), image models to `Tools\ComfyUI\ComfyUI\models` (in the chat, `list_recipes` shows what is missing), Strata model see [docs/install.md](docs/install.md).

## Managing

Buttons **Modelle** (models) and **ComfyUI** in the status window (or right-click the tray icon).

### Models

<img src="docs/images/llama_manager.png" alt="Models window" width="800">

One tab per engine: **llama.cpp**, **Strata**, **exllamav3**. If an engine is not installed yet, its tab offers **„Installieren …“** (install). The window has a fixed size; model, settings, memory requirement and test sit in fixed cards, so nothing moves when you switch model or tab. Every field explains itself on hover.

- Search models on **Hugging Face** (capabilities and "does it fit on the graphics card?" shown before downloading) or pick a GGUF file. The „Läuft auf“ (runs on) choice (**Nur VRAM** – VRAM only, **RAM + VRAM**, **Nur CPU** – CPU only) applies to the download; the variant list shows each variant's requirement in VRAM only and with **RAM + VRAM** (VRAM + RAM in GB, only if it does not fit entirely into VRAM), or the RAM for „Nur CPU“.
- Settings: mode, context, KV cache, image understanding (mmproj) and more.
- **Mode** via a switch: **Nur VRAM** (VRAM only), **RAM + VRAM** or **Nur CPU** (CPU only). Each field shows whether the model suits it at this context and KV cache (green/yellow/red). „RAM + VRAM“ sets the ideal split – for MoE models as few experts in RAM as possible, otherwise as many layers on the GPU as possible – and can be fine-tuned below.
- **„Speicherbedarf“** (memory requirement) as a chart with two bars (VRAM and RAM, plus "frei jetzt" – free now); the legend gives each share in GB (weights, context, buffer, image). After **„Testen“** (test) a yellow triangle with its value marks the measured usage. At the top of the card: graphics card, VRAM in use and load.
- **„Testen“** (test) starts the model in the selected mode itself (also unsaved; all models are unloaded first) and measures VRAM, RAM and speed at an 8k prompt + 256-token answer (the context must be at least 10k for this). The results are listed per mode in a table for comparison; **„Test abbrechen“** (cancel test) stops the run. The status window shows the run as "Test: …" with loading, live speed and the result as the last request.
- **ID** = name of the model in the API (`model`); the displayed name can be chosen freely. In the chat and in VS Code the engine is put in front automatically (`[llama.cpp] …`, `[Strata] …`, `[exllamav3] …`); in the models window the tab shows it.
- Two tabs below name and ID: **„Einstellungen“** (settings – how the model starts) and **„Anfrage-Parameter“** (request parameters – sent with every request, in the chat, in VS Code and via the API).
- **Request parameters:** temperature and **„Denken“** (thinking) are fixed; „Denken“ combines thinking mode and reasoning effort and offers only the levels found in the model's chat template (e.g. off, low, high, xhigh). Further parameters (top-p, top-k, min-p, repetition penalty, DRY, XTC, Mirostat, seed …) are added with **„+ Parameter“** (add parameter) – only those the engine understands, each with an explanation on hover. **„Herstellerwerte übernehmen“** (use vendor values) fills in the recommended values (GGUF header, model folder, Strata pack or `generation_config.json` on Hugging Face) and adds the parameters named there automatically. For Strata models also name, image understanding and unload time.
- **„Startparameter“** (start parameters, llama.cpp): **„+“** lists the 20 most common llama-server options with explanations to tick and untick (e.g. MTP speculation, micro-batch, cache reuse); your own can be added by hand.
- **„Alias anlegen …“** (create alias): a copy of a model with its own name, ID and settings (e.g. the same model with a different temperature or more reasoning effort). Listed indented under the model and shown in the chat, in VS Code and via the API as a separate model; switching between model and alias reloads it.
- **Strata models:** details of the preset (context, image understanding, drafting, KV cache, optimized yes/no, last used), the ID to copy, and **„Optimieren …“** (optimize): Strata searches the fastest settings for this PC (`strata tune auto`, quick about 20 minutes or thorough up to 2 hours) and keeps them with the preset.
- Remove entries, including Strata entries. New Strata presets: **„+ Strata-Launcher …“** in the Strata tab or tray → *Strata-Modelle …* (Strata models).
- **exllamav3** (EXL3 models, NVIDIA only): search on Hugging Face – one variant per bpw (bits per weight), with "does it fit?"; for MoE models in two columns: VRAM only and **RAM + VRAM** (VRAM + RAM in GB), plus the „Läuft auf“ (runs on) choice for the download – or take an EXL3 folder (*+ EXL3-Ordner …*). Settings: **mode** via a switch (**Nur VRAM** – VRAM only, or for MoE models **RAM + VRAM**), **„MoE im RAM“** (MoE in RAM) as „Experten je Schicht“ (experts per layer – the rarely used experts of every layer, usually faster) or „Ganze Schichten“ (whole layers), context, KV cache (FP16, 8, 6 or 4 bit), image understanding, unload after. An n-gram table (e.g. Qwen4 "ng8") is read from disk by exllamav3; it does not count towards the memory requirement. Runs via [TabbyAPI](https://github.com/theroyallab/tabbyAPI) with its own Python environment (set up with uv); the status window offers an update whenever TabbyAPI moves to a new exllamav3 version.

### ComfyUI (recipes & models)

<img src="docs/images/bilder_rezepte.png" alt="ComfyUI window" width="800">

A fixed window like „Modelle“ (models): every card has its place, nothing jumps or flickers when switching.

| Tab | Contents |
|---|---|
| **Rezepte** (recipes) | tabs *Modelldateien* (model files), *Einstellungen* (settings: on/off, default, sampler values) and *Prompt-Hinweis* (prompt hint, editable, your own version goes to `recipes.local.json`); card **Grafikspeicher** (graphics memory): whether the recipe fits entirely into VRAM (green), is tight (yellow) or offloads to RAM (red) – estimated from the file sizes per step, also shown on the right in the list; styles; copy a recipe |
| **Modelle** (models) | all files with size, usage and source; load, verify, delete, add by URL |
| **Figuren** (characters) | character LoRAs: trigger words, strength, outfits, link to the source; sorted by name |
| **Extras** | style, clothing, pose, building LoRAs … used in the chat via `extras`; sorted by name within each kind |

**LoRAs from Civitai** can be fetched in the Figuren and Extras tabs with *+ Von Civitai …* (from Civitai); only those matching your models are shown. A LoRA only works with recipes of its model family. Your own adjustments stay private (`ComfyUI-MCP\recipes.local.json`, `characters\`, `extras\`).

### Settings

Tray → *Einstellungen …* (settings), two tabs:

| Tab | Content |
|---|---|
| **Allgemein** (general) | appearance for all LokalKI programs (Design (design) Wie System / Hell / Dunkel – like the system / light / dark; Form (shape) Rund / Eckig – round / square; Akzentfarbe (accent color) Wie Windows (like Windows) or one of ten color sets), start with Windows, desktop shortcut |
| **Zugangsschlüssel** (access keys) | Civitai and Hugging Face – both free and only needed for downloads that require a login |

Copy the API key of the local AI with tray → *API-Key kopieren* (copy API key).

Tray → *VS-Code-Konfiguration …* (VS Code configuration) shows the model entries for VS Code to copy into `"models": [ … ]` – generated from the llama.cpp, Strata and exllamav3 models set up in the Manager, with the local or network address.

New entries are added to a marked section at the end of `models:` in `config.yaml` (with a backup in `Data\Backup\config` first) and may be adjusted afterwards.

If an optional part or a model file is missing, the Manager hides the affected models (they do not appear in any model list). You can install missing parts at any time in the status window under **Versionen → „fehlt → installieren“** (versions → missing → install).

Without ComfyUI, everything that needs it is greyed out, with a hint where to install it: in the Manager the **ComfyUI** button and the menu items *ComfyUI - Rezepte …*, *ComfyUI (Browser)* and *Bild-MCP neu starten* (restart image MCP); in the Chat the **🎨 Bilder** tab, the **🖼 Bilder** switch, **ComfyUI Bilder** in the file area, the agents' image checkbox and **In Bilder übernehmen** (apply to images). The Chat also greys these out while it has no connection to the Local KI Manager.

The **✕** at the end of a line in **Versionen** uninstalls a tool (except llama-swap), after a confirmation that lists what gets deleted. Two checkboxes decide whether its models and its entries in `config.yaml` go as well; both are off by default. For ComfyUI, `custom_nodes`, `output` and `user` always stay, and so do the models unless you tick the box. A later reinstall takes them over. **„alt löschen“** (delete old) removes the old versions an update left behind (`…_alt`).

## Usage

| Purpose | Address / location |
|---|---|
| OpenAI API | `http://127.0.0.1:9292/v1`, key = `LLAMA_SWAP_KEY`, model IDs from `config.yaml` |
| llama-swap UI | `http://127.0.0.1:9292/ui` |
| ComfyUI | `http://127.0.0.1:9292/comfyui/` |
| Image MCP | `http://127.0.0.1:9294/mcp` (runs together with llama-swap, started by the Local KI Manager) |
| Tray | left click = status window, right click = menu (including „Chat öffnen“ (open chat)) |

### Local KI Chat

`Local_KI_Chat.exe` – a simple chat like the big AI services, just local. Runs on the PC (server `127.0.0.1`) or on any other Windows computer on the network (server = IP of the PC, firewall see [docs/install.md](docs/install.md)); there the single exe is all you need.

- **Input bar:** choose a model (👁 = understands images), attach files and images (📎, drag and drop or **Ctrl+V**), switches for **Web** and **Bilder** (images). Enter sends, Shift+Enter = new line, Esc stops.
- **Tools:** the model can search the web (DuckDuckGo, no key) and read pages, and create or edit images with the image MCP – images appear in the chat; right click: save (full size), copy, attach.
- **Display:** Markdown, tables, code with highlighting, diagrams (` ```mermaid `), "thoughts" collapsed; below each answer tokens/s, prompt speed, tokens and duration. Status line below the input: live tokens/s and token count while an answer is running; on the right the loaded models as in the Manager and „🗂 Dateien“ (files). The Chat and Bilder (images) tabs sit at the top of the sidebar. Image jobs with a progress bar (step x/y, part, queue – from the Manager via the image MCP, also over the network). Light, dark or system design, round or square shape and accent color (Einstellungen → Allgemein (settings → general); shared by all LokalKI programs), matching title bar.
- **Image attached, model cannot see images:** the chat suggests a model with image understanding (`metadata: {vision: true}` in `config.yaml`).
- **„Bilder“ tab (images):** image tools directly, without a language model – recipe, prompt, format, „Auflösung“ (resolution, 1k–8k), character, style, input image; gallery of results.
- **Prompt cards:** in the „Bilder“ tab (images) you build the prompt from cards with preview pictures – categories such as hair, clothing, pose, place, light or style, „Alle“ (all) and a search in German and English (about 7,200 cards with German names). Colors and patterns are separate cards that apply to a garment or object in the scene (kimono + red = red kimono). A click puts a card into the „Szene“ (scene), a right click excludes it, cards can be dragged onto a character. Every character gets its own cards (e.g. clothing and hair color per character) and its outfit; cards that contradict each other (two hair colors, classroom and forest) replace each other. Your own characters and extras appear as cards with their picture from Civitai, matching the selected model. The card preview pictures come, on request, from the project [danbooru_tag_mochi](https://github.com/bosen12/danbooru_tag_mochi) (96 MB, CC BY 4.0). The gallery shows the images uncropped in flush rows like a mosaic; ← and → browse through them, deleting also removes the image on the PC. Several images can be selected with Ctrl and Shift (attach, save, delete). Right-click on a finished image → „Prompt anzeigen“ (show prompt) shows prompt, seed, recipe and settings (they are stored in the PNG) and, on request, puts them back into the tab – cards included.
- **Animated stickers:** tool „Animation: Sticker“ – an AI (Wan 2.2 14B or AniSora V3.2) moves the character elaborately (gestures, facial expressions, hair, ears) as a seamless loop of up to 3 s that ends in the starting pose again. Either provide the start image (a cut-out sticker) or have a sticker recipe create it first, with prompt cards and character. Every frame is cut out with ToonOut and chroma keying; output 512 px in the format you choose: animated WebP (WhatsApp, default), WEBM (Telegram) or GIF. Optionally 16 or about 30 frames/s (RIFE) and an anime LoRA for traditional anime motion.
- **Edit:** „✎ Bearbeiten“ (edit) on your last message (e.g. after stopping) – change the text, „Neu senden“ (send again); everything after it is replaced. „↻ Neu generieren“ (regenerate) asks the same message again.
- **Delete:** „🗑 Löschen“ (delete) on every message (a second click confirms). An AI answer disappears together with its tool results and images – this way you can, for example, remove the last messages one by one and continue from an earlier point.
- **External providers:** besides the Local KI Manager, models from other services with an OpenAI-compatible API can be added (e.g. Blablador, OpenRouter, Ollama, LM Studio) – Einstellungen → Anbieter (settings → providers): enter the address and API key, the models are fetched, image understanding and context size are detected and can be changed per model. You tick which models appear in the selection; at every start the list is synchronized – removed models disappear, new ones are shown but only used once you tick them. They appear in the model selection in a group per provider, with their context size. If a long history no longer fits into the context, the chat leaves out older rounds and says so. Local KI Translate uses the same list.
- **Agents:** main agents are selectable next to the model – own instructions and tool defaults (defaults: Assistent (assistant), Programmierer (programmer), Texter & Lektor (writer & editor), Dokumentation (documentation), Sicherheitsprüfer (security auditor) – hunts for vulnerabilities like an attacker during authorized tests of your own programs and networks; create your own under Einstellungen → Agenten (settings → agents)). Helper agents take on subtasks as sub-agents and return a short report: Erkunder (explorer, searches the folders), Recherche (research, web), Prüfer (reviewer). Per sub-agent: the chat's model or its own (e.g. a small CPU model or an external provider), and read-only or the chat's folder access.
- **Skills:** instructions for specific tasks in the format used by Claude and Copilot (a folder with `SKILL.md`, plus templates or examples if needed). The AI sees only name and description and loads a skill when it fits. Create, edit, import and switch them on or off under Einstellungen → Skills (settings → skills); per agent all, selected or none.
- **Folders:** share folders of the computer (Einstellungen → Ordner (settings → folders)) and pick them per chat under „📁 Ordner“ (folders), each with „Nur lesen“ (read only) or „Vollzugriff“ (full access). The AI can then list, read, search, write, edit, rename and delete (to the recycle bin) – only in these folders. Per chat you set when it asks first (on changes / only on delete / only on commands / never). Optionally it may run commands in the terminal (PowerShell or cmd, on Linux bash, e.g. Python) – also without a shared folder (then in the user folder) – it asks before every command, except in YOLO mode. The question shows exactly what will happen: changes as a diff (red/green), new files and commands in full, with syntax highlighting.
- **Files:** „🗂 Dateien“ (files) opens a panel next to the chat: the chat's folders as a tree, what the AI changed in this chat (with diff, also later), the attachments and the finished images on the PC (ComfyUI's image folder, via the image MCP – also from the notebook; select several with Ctrl and Shift like in Explorer; arrow keys switch the image, a click on the image opens the large view; right-click: show prompt, attach, use as input image, copy, save, delete – deleted images also disappear from the gallery). Files open with syntax highlighting; images, CSV, Excel (XLSX), Word (DOCX) and – on Windows – PDF with a preview, everything else in the default program; with full access a simple editor (search/replace, indent/outdent, Ctrl+S saves, „Abbrechen“ (cancel) discards). Markdown and AsciiDoc are shown rendered like on GitHub (with images from the folder); „Text“ (text) or „Bearbeiten“ (edit) shows the source. Right-click in the tree: rename, duplicate ("Name - Kopie-1"), delete (to the recycle bin), attach to the chat, save as, print and – on Windows – a screenshot of the view (copy or save as PNG). This also works with „Nur lesen“ (read only), since that only applies to the AI.
- **Projects:** group chats in projects (sidebar) – with instructions, files as knowledge, agent and folders for new chats, and their own memory. Drag chats onto a project or out of it („↩ Ohne Projekt“ (without project)), or right-click a chat.
- **Memory:** the AI remembers lasting things (preferences, facts, agreements) and knows them in later chats; global or per project, viewable and editable under Einstellungen → Gedächtnis (settings → memory), stored on the computer. Optionally a background pass maintains it after a chat ends (adds, corrects, merges) – with the chat's model or its own, e.g. a 4–8B model on the CPU.
- **History:** sidebar with all conversations (rename, delete). Stored on the computer the chat runs on: `%APPDATA%\Local_KI_Chat` (the API key there is only stored encrypted; without an entry `LLAMA_SWAP_KEY` is used).
- Needs the Microsoft Edge WebView2 runtime (usually present on Windows 10/11). Build: `Chat\build.bat`.

| LED | Meaning |
|---|---|
| 🔴 | off |
| 🟡 | starting / model loading / update running |
| 🟢 | ready |
| 🔵 | ComfyUI is rendering an image |

### Image MCP

The Local KI Manager starts the image MCP as a service on port **9294**, together with llama-swap. All programs – on the PC and on the network (e.g. a laptop) – use the same service. Authentication with the API key (`LLAMA_SWAP_KEY`). On another computer replace `127.0.0.1` with the IP of the PC (firewall rule see [docs/install.md](docs/install.md)).

**VS Code** (`Ctrl+Shift+P` → *MCP: Open User Configuration*; VS Code asks for the key on first start and stores it securely):

```json
{
  "inputs": [
    { "type": "promptString", "id": "lokalki-key", "description": "API key of the local AI (LLAMA_SWAP_KEY)", "password": true }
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

**Input images from another computer** (colorizing, upscaling, sticker from a photo …): the parameter `image` takes a path on the PC, an http(s) link, Base64 or `upload:<name>`. Upload:

```powershell
curl.exe -H "Authorization: Bearer $env:LLAMA_SWAP_KEY" --data-binary "@foto.png" "http://<PC-IP>:9294/upload?name=foto.png"
```

The response contains the value for `image` (e.g. `upload:3f2a9c1e_foto.png`). In agent mode the agent does this itself. Finished images come into the chat as a preview and as a download link `http://<PC-IP>:9294/images/…` (browser login: any user name, password = key).

Without the Manager the old way via stdio still works (one process per program, only on the PC): `"type": "stdio"`, `"command": "…\\Tools\\ComfyUI\\python_embeded\\python.exe"`, `"args": ["-I", "…\\ComfyUI-MCP\\comfy_mcp.py"]`.

Then simply describe in the chat (agent mode) what kind of image you want. `list_recipes` shows all recipes and which models are still missing. The MCP hides recipes whose models are not present.

## Customizing

| What | Where |
|---|---|
| Settings | `ComfyUI-MCP\settings.json`; machine-specific overrides in `settings.local.json` (not checked in) |
| Recipes | one folder per recipe in `ComfyUI-MCP\recipes\` (`recipe.json` + ComfyUI workflow in API format) |
| Areas (= MCP tools) | `ComfyUI-MCP\areas.json`, private additions in `areas.local.json` |
| Characters (character LoRAs) | drag a LoRA onto `ComfyUI-MCP\setup-character.bat` (or *ComfyUI → Figuren → + LoRA-Datei …* (characters → + LoRA file)); template: `ComfyUI-MCP\characters\_example\character.json` |

## Notes

- The API key is only stored in `Config\llama-swap\config.yaml` and in the environment variable – never check in either of them.
- Models and LoRAs are subject to their own licenses.
- Third-party components and their licenses: [docs/third-party.md](docs/third-party.md) (German).

## License

[MIT](LICENSE)
