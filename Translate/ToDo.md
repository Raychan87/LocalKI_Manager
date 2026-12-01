# ToDo – Local KI Translate

Lokaler Ersatz für DeepL Desktop und das DeepL-Firefox-Plugin, angebunden an den Local KI Manager (llama-swap).
Abarbeiten Stufe für Stufe – jede Stufe ist für sich benutzbar. Erledigtes abhaken: `- [x]`.

## Ziel

- Text in **jedem** Programm markieren → übersetzen (Notepad, Word, PDF-Viewer, Browser …).
- Bildschirmausschnitt oder eingefügtes Bild (Strg+V, z. B. aus dem Snipping Tool) → OCR → übersetzen.
- Dokumente (TXT, MD, DOCX, PDF, auch gescannt) hochladen und übersetzen.
- Eingangssprache wird automatisch erkannt, **Zielsprache bleibt gespeichert**.
- KI-Modell frei wählbar aus den Modellen des Local KI Managers.
- Läuft auf dem PC **und auf dem Notebook** (übers Netz zu llama-swap).

## Aufbau (entschieden)

- Eigenes Programm **`Local_KI_Translate.exe`** (C#, .NET 10, WinForms), Quellcode in `Translate\`, `Bauen.bat` legt die exe in den LokalKI-Ordner – wie beim Chat.
- TargetFramework `net10.0-windows10.0.19041.0` (für Windows-OCR `Windows.Media.Ocr` und PDF-Rendern `Windows.Data.Pdf`).
- Eigenes **Tray-Symbol** (hält die Hooks), **Hauptfenster** mit Reitern *Text*, *Dokument*, *Einstellungen*, kleines **Popup** am Mauszeiger.
- Einstellungen in `%APPDATA%\Local_KI_Translate\einstellungen.json`, API-Key verschlüsselt (DPAPI) wie im Chat.
- Verbindung zu llama-swap: Adresse + Key, Code aus `Chat\LlmClient.cs` / `Chat\Einstellungen.cs` übernehmen.
- Nur **eine Instanz**: zweiter Start holt das laufende Fenster nach vorn.

## Entschieden

- Name: **Local KI Translate**
- Standard-Auslöser: **Strg+C+C**
- Zielsprachen (kurze Auswahl): **Deutsch, Englisch, Japanisch (Kanji), Japanisch (Rōmaji)**; Rōmaji = lateinische Umschrift (Hepburn)
- Haupt-/Zweitsprache: Deutsch ↔ Englisch (einstellbar)

## Erkenntnisse aus Stufe 1

- **TranslateGemma mit `--jinja`:** Die eingebaute Chat-Vorlage braucht `source_lang_code`/`target_lang_code` als eigene Felder,
  die llama.cpp nicht weiterreicht → Sprachen leer, Ergebnis zufällig. Lösung: fertiges Gemma-Prompt über **`/v1/completions`**
  (funktioniert mit und ohne `--jinja`). Chat-Modelle laufen normal über `/v1/chat/completions` (Denkmodus aus).
- **Tempo:** TranslateGemma 4B (CPU) ≈ 1,5–2,5 s je Absatz, ≈ 15 Token/s.
- **Rōmaji:** TranslateGemma kann es nicht (liefert Kanji oder schreibt um, z. B. „namida na inu“). Windows' `JapanesePhoneticAnalyzer`
  ist ohne japanisches Sprachpaket nicht verfügbar. Mit einem Chat-Modell als Übersetzer geht es schon (zweistufig: erst Kanji, dann Umschrift).
- Modell-ID im Manager heißt `translategemma-4b-it.q4_k_m` – der Übersetzer sucht das passende TranslateGemma selbst, wenn die eingestellte ID fehlt.
- Kontext in `config.yaml` steht bei 131072 – auf 8192–16384 senken spart viel Arbeitsspeicher (Abschnitte sind max. 1500 Zeichen).

---

## Stufe 1 – Grundgerüst

- [x] Projekt `Translate\LokalKI.Translate.csproj` + `.sln` + `Bauen.bat` anlegen (Icon aus `Manager\LokalKI.ico` oder eigenes)
- [x] Einzelinstanz (Mutex + Nachricht an das laufende Fenster)
- [x] Tray-Symbol mit Menü: Öffnen, Zwischenablage übersetzen, Einstellungen, Beenden (Ausschnitt kommt in Stufe 3)
- [x] Einstellungen laden/speichern (JSON), Key verschlüsselt
- [x] Verbindung: Adresse (Standard `http://127.0.0.1:9292`), API-Key, Knopf „Verbindung testen“
- [x] **Modellwahl**: Liste von `/v1/models`, Standard `translategemma`
- [x] **Prompt-Format** je Modell: *TranslateGemma* (eigene Vorlage mit Quell-/Zielsprache) oder *Chat-Modell* („Übersetze nach …, gib nur die Übersetzung aus“); automatisch an der ID erkennen, in den Einstellungen überschreibbar
  - [x] Prüfen: genaues Prompt-Format von TranslateGemma mit `--chat-template gemma` (siehe `Config\llama-swap\config.vorlage.yaml`)
- [x] Hinweis „Modell wird geladen …“, wenn llama-swap das Modell erst starten muss (`/running` abfragen)
- [x] **Spracherkennung** offline ohne Zusatzpaket (`Sprachen.cs`: Schrift + häufige Wörter), erkannte Sprache anzeigen, von Hand änderbar
- [x] **Zielsprache merken** (letzte Wahl bleibt)
- [x] Sonderregel: Text ist schon in der Zielsprache → in die Zweitsprache übersetzen (Standard: Deutsch ↔ Englisch, einstellbar)
- [x] Reiter **Text**: links Eingabe, rechts Übersetzung (gestreamt), Knöpfe Kopieren / Tauschen / Neu übersetzen, Abbrechen
- [x] Lange Texte in Absätze aufteilen (Kontext des Modells beachten)
- [x] Dunkles Design passend zu Manager und Chat
- [x] **Manager**: Knopf „Translate“ neben „Chat“ im Statusfenster (`Manager\StatusFenster.cs`) + Eintrag im Tray-Menü; startet `Local_KI_Translate.exe` bzw. holt sie nach vorn
- [x] Autostart (optional, in den Einstellungen, startet mit `--tray`)
- [ ] **Rōmaji offline mit TranslateGemma**: Wörterbuch-Umschrift einbauen, z. B. NuGet **Kawazu** (MIT, NMeCab + IPADIC, macht die exe ≈ 50 MB größer) – Freigabe offen
- [ ] Im echten Betrieb testen: PC und Notebook (Adresse/Key), Wechsel auf ein Chat-Modell, Rōmaji mit Chat-Modell

## Stufe 2 – Markierten Text übersetzen (Popup + Auslöser)

- [ ] Markierten Text holen: zuerst UI Automation (TextPattern), sonst Strg+C senden und alte Zwischenablage danach wiederherstellen
- [ ] **Popup** neben dem Mauszeiger: erkannte Sprache, Zielsprache (Auswahl, wird gespeichert), Übersetzung live, Knöpfe **Kopieren**, **Ersetzen**, **Im Fenster öffnen**; schließt mit Esc / Klick daneben
- [ ] „Ersetzen“: Übersetzung in die Zwischenablage, Strg+V ins Ursprungsfenster, alte Zwischenablage wiederherstellen
- [ ] Auslöser **Strg+C+C**: an/aus, Zeitfenster (Standard 400 ms)
- [ ] Auslöser **eigenes Tastenkürzel**: an/aus, Kürzel per Tastendruck aufnehmen, Warnung wenn `RegisterHotKey` fehlschlägt (schon belegt)
- [ ] Auslöser **Taste + Rechtsklick**: an/aus, Taste wählbar (Alt / Strg / Umschalt), wahlweise Mittelklick; normales Kontextmenü unterdrücken (Low-Level-Maus-Hook) und eigenes kleines Menü „Übersetzen“ zeigen
- [ ] **Ausnahmeliste**: Programme (exe-Namen), in denen kein Auslöser greift
- [ ] Harte Zeilenumbrüche aus PDF-Viewern zu Absätzen zusammenfügen (Option)
- [ ] Hinweis, wenn das Zielprogramm als Administrator läuft (kein Auslesen möglich)
- [ ] Reiter **Einstellungen → Auslöser** mit allen Optionen oben

## Stufe 3 – Bildschirmausschnitt und Bilder (OCR)

- [ ] Auslöser **Ausschnitt übersetzen**: an/aus, eigenes Kürzel; ganzer Bildschirm wird abgedunkelt, Rechteck aufziehen (mehrere Monitore, DPI beachten)
- [ ] **Bild per Strg+V** im Reiter Text einfügen (z. B. aus dem Snipping Tool) → OCR → übersetzen
- [ ] Bilddatei per Ziehen & Ablegen in den Reiter Text
- [ ] Optional: Zwischenablage beobachten – neues Bild vom Snipping Tool → kleines Angebot „Übersetzen?“ (an/aus, Standard aus)
- [ ] **Windows-OCR** (`Windows.Media.Ocr`) als Standard; OCR-Sprache = installierte Windows-Sprachpakete, Hinweis wenn die nötige fehlt
- [ ] Optional: **bildfähiges KI-Modell** über llama-swap als OCR (Modelle mit `bilder: true`), in den Einstellungen wählbar
- [ ] Erkannten Text im Eingabefeld anzeigen (korrigierbar), dann übersetzen
- [ ] Zeilenumbrüche aus der OCR zu Absätzen zusammenfügen (getrennte Wörter mit Bindestrich am Zeilenende)

## Stufe 4 – Dokumente

- [ ] Reiter **Dokument**: Datei wählen oder ablegen, Zielsprache, Start, Fortschritt (Absatz x/y), Abbrechen
- [ ] **TXT / MD** → gleiches Format
- [ ] **DOCX** (DocumentFormat.OpenXml): absatzweise übersetzen, Formatierung möglichst erhalten → übersetzte DOCX
- [ ] **PDF mit Text** (PdfPig): Text absatzweise auslesen → DOCX oder TXT
- [ ] **PDF als Scan**: Seiten rendern (`Windows.Data.Pdf`) → OCR (Stufe 3) → DOCX oder TXT; gemischte PDFs seitenweise erkennen
- [ ] Vorschau Original | Übersetzung nebeneinander
- [ ] Teilergebnis bleibt beim Abbrechen erhalten
- [ ] Speichern neben dem Original (`name.de.docx`) oder frei wählbar
- Bekannte Grenze: PDF im originalen Layout wird **nicht** nachgebaut (Ausgabe als DOCX/TXT).

## Stufe 5 – Schwebender Knopf

- [ ] Nach dem Markieren (Ziehen mit der Maus / Doppelklick) kleinen Knopf „Übersetzen“ am Mauszeiger zeigen
- [ ] Erst per UI Automation prüfen, ob wirklich etwas markiert ist; kopiert wird erst beim Klick
- [ ] Einstellungen: an/aus, Verzögerung, Mindestlänge, Anzeigedauer; Ausnahmeliste aus Stufe 2 gilt auch hier
- [ ] Fehlauslöser vermeiden (Fenster verschieben, Dateien ziehen, Spiele)

## Stufe 6 – Firefox-Erweiterung (optional)

- [ ] WebExtension mit Kontextmenü „Übersetzen“ für markierten Text
- [ ] Übersetzung im Popup auf der Seite, Einstellungen (Adresse, Key, Modell, Zielsprache)
- [ ] Bei addons.mozilla.org als „unlisted“ signieren lassen (kostenlos), sonst nur bis zum Neustart

---

## Grenzen (bekannt)

- Ein Rechtsklick-Eintrag im **eigenen** Kontextmenü jedes Programms ist unter Windows nicht machbar → Ersatz: Taste + Rechtsklick mit eigenem Menü.
- Programme, die als Administrator laufen, lassen sich nicht auslesen.
- TranslateGemma 4B auf der CPU: einige Sekunden je Absatz, lange Dokumente mehrere Minuten.
- GPU-Modelle als Übersetzer verdrängen Strata/ComfyUI von der Grafikkarte.

## Offen

- Rōmaji ohne Chat-Modell: Kawazu (oder andere Wörterbuch-Lösung) einbinden?
- Weitere Tastenkürzel (eigenes Kürzel, Ausschnitt) festlegen, wenn Stufe 2/3 drankommt – Vorschlag: Strg+Alt+Ü, Strg+Alt+O.
