# Drittanbieter-Komponenten

Die eigenen Programme stehen unter der MIT-Lizenz des Repos (`LICENSE`). Hier stehen die eingebundenen Komponenten
anderer Anbieter und ihre Lizenzen, je Programm.

## Local KI Translate

Für die Rōmaji-Umschrift sind folgende Komponenten eingebunden (per NuGet beim Bauen, das Wörterbuch eingebettet in
die Kern-Bibliothek `Local_KI_Translate.Core.dll` – unter Windows steckt sie in `Local_KI_Translate.exe`, unter Linux
liegt sie in `/opt/local-ki-translate`):

| Komponente | Zweck | Lizenz | Quelle |
|---|---|---|---|
| **Kawazu** 1.1.4 | Japanisch → Rōmaji/Kana | MIT, © Cutano 2020 | https://github.com/Cutano/Kawazu |
| **LibNMeCab** 0.10.x | Morphologische Analyse (Lesungen der Kanji) | GPL-2.0-or-later **oder** LGPL-2.1-or-later – hier genutzt unter der **LGPL-2.1** | https://github.com/komutan/NMeCab |
| **IPADIC** (über LibNMeCab.IpaDicBin / Kawazu) | Japanisches Wörterbuch | IPADIC-Lizenz (frei weitergebbar, siehe unten) | NAIST / ICOT |

### LGPL-Hinweis zu LibNMeCab

LibNMeCab wird unverändert als eigene Bibliothek genutzt. Der vollständige Quellcode von Local KI Translate liegt im
Ordner `Translate\` dieses Repos; mit `Translate\Windows\build.bat` (Windows) bzw. `Translate/Linux/build.sh` (Linux)
lässt sich das Programm mit einer eigenen oder geänderten Version von LibNMeCab neu bauen (Paketversion in
`Translate\Core\Local_KI_Translate.Core.csproj` ändern bzw. eigenes Paket einbinden). Unter Linux liegt LibNMeCab
als eigene Datei `LibNMeCab.dll` in `/opt/local-ki-translate` und lässt sich dort auch direkt austauschen.
Den Quellcode von LibNMeCab gibt es unter https://github.com/komutan/NMeCab.

### Oberfläche der Linux-Fassung

Nur in der Linux-Fassung (`Translate/Linux`, Paket `local-ki-translate`) eingebunden, per NuGet beim Bauen:

| Komponente | Zweck | Lizenz | Quelle |
|---|---|---|---|
| **Avalonia** 12.2.1 (mit Avalonia.Desktop, .Themes.Fluent, .X11, .FreeDesktop, .Skia, .HarfBuzz u. a.) | Fenster, Bedienelemente, Tray | MIT, © The AvaloniaUI Project | https://github.com/AvaloniaUI/Avalonia |
| **SkiaSharp** 3.119 mit **Skia** | Zeichnen | MIT, © Microsoft (SkiaSharp); BSD-3-Clause, © Google (Skia) | https://github.com/mono/SkiaSharp |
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
