# Drittanbieter-Komponenten

Die eigenen Programme stehen unter der MIT-Lizenz des Repos (`LICENSE`). Hier stehen die eingebundenen Komponenten
anderer Anbieter und ihre Lizenzen, je Programm.

## Local KI Manager

Die Windows-Fassung (`Manager/Windows`, WinForms) bindet keine fremden Bibliotheken ein. Die Linux-Fassung
(`Manager/Linux`, Paket `local-ki-manager`) nutzt dieselben Avalonia-Komponenten wie Local KI Translate (siehe dort,
Abschnitt „Oberfläche der Linux-Fassung“), per NuGet beim Bauen.

Die Programme, die der Manager herunterlädt und startet (llama-swap, llama.cpp, ComfyUI mit PyTorch und den
Zusatzknoten ComfyUI-MooshieTiledDiffusion und ComfyUI_UltimateSDUpscale – beide GPL-3.0 –, ffmpeg, Strata,
exllamav3 über TabbyAPI mit uv), gehören nicht zum Repo und nicht zum Paket: Sie kommen direkt von ihren Anbietern
(GitHub-Releases, PyPI bzw. unter Linux ffmpeg aus dem Systempaket) und stehen unter deren eigenen Lizenzen.

Für exllamav3 lädt der Manager:

| Komponente | Zweck | Lizenz | Quelle |
|---|---|---|---|
| **uv** (neuestes Release) | Python 3.12 holen und die Pakete von TabbyAPI installieren | Apache-2.0 **oder** MIT, © Astral Software | https://github.com/astral-sh/uv |
| **TabbyAPI** (Zweig `main`, als Quelltext) | OpenAI-kompatibler Server für exllamav3 | AGPL-3.0, © theroyallab | https://github.com/theroyallab/tabbyAPI |
| **exllamav3** (Version, die TabbyAPI vorgibt) | führt EXL3-Modelle auf NVIDIA-Grafikkarten aus | MIT, © turboderp | https://github.com/turboderp-org/exllamav3 |
| PyTorch und die übrigen Python-Pakete von TabbyAPI | Laufzeit | je Paket (PyTorch: BSD-3-Clause) | PyPI bzw. download.pytorch.org |

Sie landen in `Tools/uv` und `Tools/TabbyAPI` und werden unverändert ausgeführt. Das Startskript
`Config/TabbyAPI/tabby-serve.py` ist eigener Code (MIT) und enthält nichts aus TabbyAPI.

Bildmodelle (ComfyUI) lädt der Manager nur auf Wunsch, direkt von ihren Quellen; welche Datei woher kommt und unter
welcher Lizenz steht, steht in `ComfyUI-MCP/models.json` (Felder `url`, `page`, `license`). Für animierte Sticker sind das
u. a. Wan 2.2 I2V 14B, Lightning-LoRAs und RIFE 4.26 (Apache-2.0 bzw. MIT, Comfy-Org), AniSora V3.2 (Apache-2.0, Bilibili;
fp8-Fassung von Kijai), ToonOut (MIT, BiRefNet nachtrainiert auf Anime) und die Anime-LoRA „Anime Style [WAN 2.2 I2V]“
von Civitai (**nur nicht-kommerziell**). Der eigene Knoten `comfyui-toonout` (`ComfyUI-MCP/custom_nodes`) enthält keinen
fremden Code; er lädt nur die ToonOut-Gewichte in ComfyUIs eingebautes BiRefNet.

## Local KI Chat

### Oberfläche (Windows und Linux)

Die HTML-Oberfläche (`Chat/ui`) bringt folgende Bibliotheken mit (in `Chat/ui/lib`). Ihre Lizenztexte liegen jeweils als
`LICENSE.txt` daneben; sie werden mit der Oberfläche in das Programm eingebettet und beim Start mit entpackt.

| Komponente | Zweck | Lizenz | Quelle |
|---|---|---|---|
| **marked** 18.3.0 | Markdown → HTML | MIT, © MarkedJS, © Christopher Jeffrey; Markdown © John Gruber (BSD-3-Clause) | https://github.com/markedjs/marked |
| **DOMPurify** 3.5.0 | HTML der Antworten bereinigen | Apache-2.0 **oder** MPL-2.0 – hier genutzt unter der **Apache-2.0**, © Cure53 und Mitwirkende | https://github.com/cure53/DOMPurify |
| **highlight.js** 11.12.0 mit den Stilen „GitHub Dark“ und „GitHub“ (hell), dazu die Sprachen PowerShell, DOS/CMD und AsciiDoc (`lib/cdn-assets/languages/`, aus dem offiziellen `cdn-release`) | Farben in Codeblöcken, Rückfragen und im Dateibereich | BSD-3-Clause, © Ivan Sagalaev, Josh Goebel und Mitwirkende | https://github.com/highlightjs/highlight.js |
| **Asciidoctor.js** 3.0.4 (`lib/asciidoctor/`, Browser-Fassung aus dem npm-Paket `@asciidoctor/core`) | AsciiDoc-Dateien im Dateibereich fertig darstellen | MIT, © Dan Allen, Guillaume Grossetie, Anthonny Quérouil und das Asciidoctor-Projekt | https://github.com/asciidoctor/asciidoctor.js |
| **mermaid** 12.4.0 | Diagramme aus ```` ```mermaid ````-Blöcken | MIT, © Knut Sveidqvist; bündelt weitere Bibliotheken (u. a. d3, ISC-Lizenz) | https://github.com/mermaid-js/mermaid |

### Kartenbilder im Reiter „Bilder“

Die Vorschaubilder der Prompt-Karten gehören nicht zum Repo und nicht zum Programm. Auf Knopfdruck lädt der Chat das
Bildpaket `card-art-thumbs.zip` (Release `card-art-v14`, 8 176 Bilder, 96 MB) von GitHub nach
`<Datenordner>\cards\`.

| Komponente | Zweck | Lizenz | Quelle |
|---|---|---|---|
| **Kartenbilder von danbooru_tag_mochi** (Release `card-art-v14`) | Vorschaubilder der Prompt-Karten | **CC BY 4.0** – Nennung: „card art from danbooru_tag_mochi by bosen12“ (https://creativecommons.org/licenses/by/4.0/) | https://github.com/bosen12/danbooru_tag_mochi |

Nur die Bilder werden genutzt. Der Programmcode und die Tag-Listen des Projekts (GPL-3.0) sind nicht übernommen; der
Kartenkatalog mit den deutschen Namen (`Chat/ui/cards/catalog.json`) ist eine eigene Liste. Die Nennung steht auch in der
Oberfläche unter den Karten.

### Windows-Fassung

| Komponente | Zweck | Lizenz | Quelle |
|---|---|---|---|
| **Microsoft.Web.WebView2** 1.0.4370.26 | Webansicht (WebView2-SDK; die WebView2-Laufzeit selbst gehört zu Windows/Edge und wird nicht mitgeliefert) | BSD-3-Clause, © Microsoft Corporation (Text unten) | https://www.nuget.org/packages/Microsoft.Web.WebView2 |

```
Copyright (C) Microsoft Corporation. All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are
met:

   * Redistributions of source code must retain the above copyright
notice, this list of conditions and the following disclaimer.
   * Redistributions in binary form must reproduce the above
copyright notice, this list of conditions and the following disclaimer
in the documentation and/or other materials provided with the
distribution.
   * The name of Microsoft Corporation, or the names of its contributors
may not be used to endorse or promote products derived from this
software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
"AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT
OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT
LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE,
DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

### Linux-Fassung

Nur in der Linux-Fassung (`Chat/Linux`, Paket `local-ki-chat`) eingebunden, per NuGet beim Bauen. Dazu kommen dieselben
Avalonia-Komponenten wie bei Local KI Translate (siehe dort, Abschnitt „Oberfläche der Linux-Fassung“).

| Komponente | Zweck | Lizenz | Quelle |
|---|---|---|---|
| **Avalonia.Controls.WebView** 12.1.2 | Webansicht für die Chat-Oberfläche (unter Linux mit WebKitGTK des Systems) | MIT, © The AvaloniaUI Project | https://github.com/AvaloniaUI/Avalonia |

WebKitGTK selbst wird nicht mitgeliefert, sondern als Systempaket installiert (`libwebkit2gtk-4.1-0`).

## Local KI Translate

Für die Rōmaji-Umschrift sind folgende Komponenten eingebunden (per NuGet beim Bauen, das Wörterbuch eingebettet in
die Kern-Bibliothek `Local_KI_Translate.Core.dll` – unter Windows steckt sie in `Local_KI_Translate.exe`, unter Linux
liegt sie in `/opt/local-ki-translate`):

| Komponente | Zweck | Lizenz | Quelle |
|---|---|---|---|
| **Kawazu** 1.1.4 | Japanisch → Rōmaji/Kana | MIT, © Cutano 2020 | https://github.com/Cutano/Kawazu |
| **LibNMeCab** 0.10.x | Morphologische Analyse (Lesungen der Kanji) | GPL-2.0-or-later **oder** LGPL-2.1-or-later – hier genutzt unter der **LGPL-2.1** | https://github.com/komutan/NMeCab |
| **IPADIC** (über LibNMeCab.IpaDicBin / Kawazu) | Japanisches Wörterbuch | IPADIC-Lizenz (frei weitergebbar, siehe unten) | NAIST / ICOT |

Für PDFs (Stufe 4: Dokumente übersetzen) außerdem:

| Komponente | Zweck | Lizenz | Quelle |
|---|---|---|---|
| **Docnet.Core** 2.6.0 | .NET-Anbindung an PDFium (Seiten rendern) | MIT | https://github.com/GowenGit/docnet |
| **PDFium** (in Docnet.Core enthalten, `pdfium.dll` / `pdfium.so`) | PDF-Seiten als Bild rendern | BSD-3-Clause, © The PDFium Authors (enthält Teile unter weiteren freien Lizenzen, siehe LICENSE im Paket) | https://pdfium.googlesource.com/pdfium/ |
| **PDFsharp** 6.2.4 | Übersetzte PDF schreiben | MIT, © empira Software GmbH | https://github.com/empira/PDFsharp |
| **System.Security.Cryptography.Pkcs** 11.0.0 | Abhängigkeit von PDFsharp (neuere Fassung wegen Sicherheitslücken in 8.0.1) | MIT, © .NET Foundation | https://github.com/dotnet/runtime |

PDFsharp bleibt bei 6.2.4: ab Version 6.5 steht PDFsharp unter der AGPL-3.0.

Für Textdokumente (altes Word-Format .doc; DOCX, ODT, TXT, Markdown und AsciiDoc liest und schreibt das Programm ohne
Fremdbibliothek):

| Komponente | Zweck | Lizenz | Quelle |
|---|---|---|---|
| **DocSharp.Binary.Doc** 0.21.0 (mit **DocSharp.Binary.Common** 0.21.0) | .doc (Word 97–2003) in DOCX umwandeln | MIT, © Manfredi Marceca; Weiterentwicklung von b2xtranslator (BSD-3-Clause, © DIaLOGIKa) | https://github.com/manfromarce/DocSharp |

Schrift für Übersetzungen in Bildern und PDF-Seiten (Datei im Repo unter `Translate/Core/Fonts/`, eingebettet in
`Local_KI_Translate.exe` bzw. `Local_KI_Translate.Linux.dll`):

| Komponente | Zweck | Lizenz | Quelle |
|---|---|---|---|
| **Noto Sans Condensed** (Regular, `NotoSans-Condensed.ttf`) | Schmale, gut lesbare Schrift für Lateinisch, Griechisch, Kyrillisch | SIL Open Font License 1.1, © 2022 The Noto Project Authors (Lizenztext: `Translate/Core/Fonts/OFL.txt`) | https://github.com/notofonts/latin-greek-cyrillic |

### LGPL-Hinweis zu LibNMeCab

LibNMeCab wird unverändert als eigene Bibliothek genutzt. Der vollständige Quellcode von Local KI Translate liegt im
Ordner `Translate\` dieses Repos; mit `Translate\build.bat` (Windows) bzw. `Translate/build.sh` (Linux)
lässt sich das Programm mit einer eigenen oder geänderten Version von LibNMeCab neu bauen (Paketversion in
`Translate\Core\Local_KI_Translate.Core.csproj` ändern bzw. eigenes Paket einbinden). Unter Linux liegt LibNMeCab
als eigene Datei `LibNMeCab.dll` in `/opt/local-ki-translate` und lässt sich dort auch direkt austauschen.
Den Quellcode von LibNMeCab gibt es unter https://github.com/komutan/NMeCab.

### Oberfläche der Linux-Fassung

Nur in der Linux-Fassung (`Translate/Linux`, Paket `local-ki-translate`) eingebunden, per NuGet beim Bauen:

| Komponente | Zweck | Lizenz | Quelle |
|---|---|---|---|
| **Avalonia** 12.2.1 (mit Avalonia.Desktop, .Themes.Fluent, .X11, .FreeDesktop, .Skia, .HarfBuzz u. a.) | Fenster, Bedienelemente, Tray | MIT, © The AvaloniaUI Project | https://github.com/AvaloniaUI/Avalonia |
| **SkiaSharp** 3.119 mit **Skia** | Zeichnen; JPEG für die Seiten übersetzter PDFs (Translate) | MIT, © Microsoft (SkiaSharp); BSD-3-Clause, © Google (Skia) | https://github.com/mono/SkiaSharp |
| **HarfBuzzSharp** 8.3 mit **HarfBuzz** | Textsatz (z. B. Japanisch) | MIT, © Microsoft (HarfBuzzSharp); „Old MIT“, © HarfBuzz-Autoren (HarfBuzz) | https://github.com/mono/SkiaSharp |
| **Tmds.DBus.Protocol** 0.94 | D-Bus (Tray-Symbol) | MIT, © Tom Deseyn | https://github.com/tmds/Tmds.DBus |
| **MicroCom.Runtime** 0.11 | Hilfsbibliothek von Avalonia | MIT | https://github.com/kekekeks/MicroCom |

Beim Bauen bringt Avalonia das Paket Avalonia.BuildServices mit, das anonyme Nutzungsdaten an Avalonia senden würde;
`build.sh` schaltet das mit `AVALONIA_TELEMETRY_OPTOUT=1` ab. Es wird nicht mit ausgeliefert.

### IPADIC

```
Copyright 2000, 2001, 2002, 2003 Nara Institute of Science
and Technology.  All Rights Reserved.

Use, reproduction, and distribution of this software is permitted.
Any copy of this software, whether in its original form or modified,
must include both the above copyright notice and the following
paragraphs.

Nara Institute of Science and Technology (NAIST),
the copyright holders, disclaims all warranties with regard to this
software, including all implied warranties of merchantability and
fitness, in no event shall NAIST be liable for
any special, indirect or consequential damages or any damages
whatsoever resulting from loss of use, data or profits, whether in an
action of contract, negligence or other tortuous action, arising out
of or in connection with the use or performance of this software.

A large portion of the dictionary entries
originate from ICOT Free Software.  The following conditions for ICOT
Free Software applies to the current dictionary as well.

Each User may also freely distribute the Program, whether in its
original form or modified, to any third party or parties, PROVIDED
that the provisions of Section 3 ("NO WARRANTY") will ALWAYS appear
on, or be attached to, the Program, which is distributed substantially
in the same form as set out herein and that such intended
distribution, if actually made, will neither violate or otherwise
contravene any of the laws and regulations of the countries having
jurisdiction over the User or the intended distribution itself.

NO WARRANTY

The program was produced on an experimental basis in the course of the
research and development conducted during the project and is provided
to users as so produced on an experimental basis.  Accordingly, the
program is provided without any warranty whatsoever, whether express,
implied, statutory or otherwise.  The term "warranty" used herein
includes, but is not limited to, any warranty of the quality,
performance, merchantability and fitness for a particular purpose of
the program and the nonexistence of any infringement or violation of
any right of any third party.

Each user of the program will agree and understand, and be deemed to
have agreed and understood, that there is no warranty whatsoever for
the program and, accordingly, the entire risk arising from or
otherwise connected with the program is assumed by the user.

Therefore, neither ICOT, the copyright holder, or any other
organization that participated in or was otherwise related to the
development of the program and their respective officials, directors,
officers and other employees shall be held liable for any and all
damages, including, without limitation, general, special, incidental
and consequential damages, arising out of or otherwise in connection
with the use or inability to use the program or any product, material
or result produced or otherwise obtained by using the program,
regardless of whether they have been advised of, or otherwise had
knowledge of, the possibility of such damages at any time during the
project or thereafter.  Each user will be deemed to have agreed to the
foregoing by his or her use of the program.

Copyright

The copyright of the program shall be held by ICOT/NAIST.
```
