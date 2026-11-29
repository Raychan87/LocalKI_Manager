# Local KI Manager

Lokale KI auf einem Windows-PC mit NVIDIA-Grafikkarte: Chat-/Code-Modelle und Bilderzeugung über **eine Adresse**, gesteuert von einem kleinen Tray-Programm.

```
  VS Code (Copilot) · Copilot CLI · andere OpenAI-kompatible Clients
                │  OpenAI-API (/v1)          │  MCP (Bild-Werkzeuge)
                ▼                            ▼
  ┌──────────────── llama-swap  :9292 ────────────────┐     comfy-mcp
  │  startet das passende Modell, schaltet die GPU um   │◄────(Rezepte)
  ├──────────────┬────────────────┬─────────────────────┤
  │ Strata       │ llama.cpp      │ ComfyUI             │
  │ Code/Agent   │ GGUF-Modelle   │ Bildmodelle         │
  └──────────────┴────────────────┴─────────────────────┘
        auf der GPU läuft immer nur eins davon
```

## Bestandteile

| Teil | Ordner | Was es macht |
|---|---|---|
| **Local KI Manager** | `Local_KI_Manager\Tray\` | Tray-Programm (C#, .NET 10): LED-Status, Statusfenster (geladene Modelle, RAM/VRAM/GPU/CPU, Bild-Fortschritt, Token/s), Modell vorladen, Updates von llama-swap, llama.cpp, ComfyUI und Strata, Autostart. Die KI läuft nur, solange das Programm läuft. |
| **llama-swap-Konfiguration** | `llama-swap\` | Vorlage `config.vorlage.yaml` mit allen Modellen, `strata-serve.ps1` startet Strata für llama-swap |
| **comfy-mcp** | `comfy-mcp\` | MCP-Server für VS Code/Copilot: bietet Bild-Werkzeuge an und baut daraus ComfyUI-Aufträge nach **Rezepten** (Modell + Workflow + Einstellungen) |
| **Eigene ComfyUI-Knoten** | `comfy-mcp\custom_nodes\` | z. B. Malen nach Zahlen (Vorlage, Palette, PDF) |

Nicht im Repo: die Programme selbst (llama-swap, llama.cpp, ComfyUI Portable, Strata, ffmpeg), alle Modelle, erzeugte Bilder und eigene Charakter-LoRAs.

## Einrichten (kurz)

Ausführlich: **[Readme-install.md](Readme-install.md)**.

1. Repo nach `C:\Windows-Extras\LokalKI` klonen (andere Pfade gehen, dann `config.yaml` und die MCP-Konfiguration anpassen).
2. llama-swap, llama.cpp (CUDA), ComfyUI Portable und Strata dazulegen bzw. installieren.
3. `llama-swap\config.vorlage.yaml` als `config.yaml` kopieren und anpassen.
4. API-Key als Umgebungsvariable setzen: `setx LLAMA_SWAP_KEY "sk-…"`.
5. `Local_KI_Manager\Knoten-verlinken.bat` (verknüpft die eigenen ComfyUI-Knoten).
6. `Local_KI_Manager\Tray\Bauen.bat` (braucht das .NET 10 SDK) → `Local_KI_Manager\Local_KI_Manager.exe` starten.

## Benutzen

| Zweck | Adresse / Ort |
|---|---|
| OpenAI-API | `http://127.0.0.1:9292/v1`, Key = `LLAMA_SWAP_KEY`, Modell-IDs aus `config.yaml` |
| llama-swap-Oberfläche | `http://127.0.0.1:9292/ui` |
| ComfyUI | `http://127.0.0.1:9292/comfyui/` |
| Tray | Linksklick = Statusfenster, Rechtsklick = Menü |

| LED | Bedeutung |
|---|---|
| 🔴 | aus |
| 🟡 | startet / Modell lädt / Update läuft |
| 🟢 | bereit |
| 🔵 | ComfyUI rechnet ein Bild |

**Bild-MCP in VS Code** (`Strg+Shift+P` → *MCP: Open User Configuration*):

```json
{
  "servers": {
    "comfyui": {
      "type": "stdio",
      "command": "C:\\Windows-Extras\\LokalKI\\ComfyUI\\python_embeded\\python.exe",
      "args": ["-I", "C:\\Windows-Extras\\LokalKI\\comfy-mcp\\comfy_mcp.py"]
    }
  }
}
```

**Bild-MCP in der Copilot CLI** (`%USERPROFILE%\.copilot\mcp-config.json`):

```json
{
  "mcpServers": {
    "comfyui": {
      "type": "local",
      "command": "C:\\Windows-Extras\\LokalKI\\ComfyUI\\python_embeded\\python.exe",
      "args": ["-I", "C:\\Windows-Extras\\LokalKI\\comfy-mcp\\comfy_mcp.py"],
      "tools": ["*"]
    }
  }
}
```

Danach im Chat (Agent-Modus) einfach beschreiben, was für ein Bild entstehen soll. `rezepte_liste` zeigt alle Rezepte und welche Modelle noch fehlen. Rezepte ohne vorhandene Modelle blendet der MCP aus.

## Anpassen

| Was | Wo |
|---|---|
| Einstellungen | `comfy-mcp\einstellungen.json`; rechner-eigene Abweichungen in `einstellungen.lokal.json` (wird nicht eingecheckt) |
| Rezepte | ein Ordner pro Rezept in `comfy-mcp\rezepte\` (`steckbrief.json` + ComfyUI-Workflow im API-Format) |
| Bereiche (= MCP-Werkzeuge) | `comfy-mcp\bereiche.json`, private Ergänzungen in `bereiche.lokal.json` |
| Figuren (Charakter-LoRAs) | LoRA auf `comfy-mcp\Figur-einrichten.bat` ziehen (oder Tray → *Figur (LoRA) einrichten …*); Vorlage: `comfy-mcp\figuren\_beispiel\figur.json` |

## Hinweise

- Der API-Key steht nur in `llama-swap\config.yaml` bzw. in der Umgebungsvariable – beides nicht einchecken.
- Für Modelle und LoRAs gelten deren eigene Lizenzen.

## Lizenz

[MIT](LICENSE)
