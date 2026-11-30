"""
comfy_mcp.py 2.1 - MCP-Server fuer ComfyUI mit Rezept-Katalog.

Nur Python-Standardbibliothek (+ Pillow fuer Eingabebilder). Laeuft mit dem Python aus ComfyUI Portable.

Zwei Betriebsarten:
  python -I comfy_mcp.py                       stdio (ein Prozess je Programm, nur auf diesem PC)
  python -I comfy_mcp.py --http [--port 9294]  Dauerdienst ueber HTTP (startet der Local KI Manager mit llama-swap):
      POST /mcp        MCP "Streamable HTTP" (lange Bildauftraege mit Lebenszeichen als Event-Stream)
      POST /hochladen  Eingabebild hochladen (roh oder multipart) -> {"bild": "upload:<name>"}
      GET  /bilder/..  fertige Dateien aus dem Bilder-Ordner herunterladen
      GET  /gesund     Lebenszeichen ohne Key (fuer den Local KI Manager)
    Schutz: API-Key aus LLAMA_SWAP_KEY als "Authorization: Bearer <Key>" oder Browser-Anmeldung (Passwort = Key).
    Ohne Key nur auf 127.0.0.1.

Aufbau neben diesem Skript:
  einstellungen.json   Weg zu ComfyUI (llama-swap oder direkt), Ordner, Zeitlimits
                       (rechner-eigene Werte/Key optional in einstellungen.lokal.json, nicht im Repo)
  bereiche.json        Bereiche = ein MCP-Werkzeug je Bereich (bild_anime, bild_foto, ...)
  rezepte/<name>/      ein Ordner je Rezept: steckbrief.json + workflow.json (ComfyUI-API-Format)
  ../Data/Images/      fertige Bilder (Ordner in einstellungen.json, relativ zu diesem Skript)

Rezeptnamen: modell-zweck-stufe (z. B. illustrious-anime-high). Bindestrich trennt die Teile,
Unterstrich verbindet Woerter im Zweck. Der Parameter "rezept" nimmt den vollen Namen ODER
Namensteile ("illustrious", "illustrious high", "anima 4k").

Platzhalter in workflow.json (Werte als String):
  %PROMPT% %NEGATIVE% %BESCHREIBUNG%   Texte
  %BILD%                               Dateiname des Eingabebildes (wird nach ComfyUI\\input kopiert)
  %ZIEL_W% %ZIEL_H%                    Endgroesse aus zielgroesse (lange Seite) und Seitenverhaeltnis
  %EDIT_W% %EDIT_H%                    Bearbeitungsgroesse fuer Edit-Modelle (ca. 2 MP)
  %STAERKE:0.3%                        Denoise des Nachschliffs, Zahl = Standard
  seed / noise_seed                    bekommen alle denselben (zufaelligen oder angegebenen) Seed
"""
import base64
import json
import math
import os
import random
import re
import sys
import threading
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid

HERE = os.path.dirname(os.path.abspath(__file__))
SERVER_INFO = {"name": "comfyui-rezepte", "version": "2.1.0"}


def log(*args):
    print("[comfy-mcp]", *args, file=sys.stderr, flush=True)


STATUS_DATEI = os.path.join(HERE, "status.json")  # liest das Tray-Programm (Rezept, Zustand, Dauer)


def status_schreiben(**werte):
    werte["aktualisiert"] = time.time()
    # im HTTP-Dienst schreiben mehrere Auftraege gleichzeitig: eigene Zwischendatei je Thread
    tmp =f"{STATUS_DATEI}.{os.getpid()}-{threading.get_ident()}.tmp"
    for versuch in range(3):
        try:
            with open(tmp, "w", encoding="utf-8") as f:
                json.dump(werte, f, ensure_ascii=False)
            os.replace(tmp, STATUS_DATEI)
            return
        except OSError as e:  # Datei kurz vom Tray gesperrt
            if versuch == 2:
                log("status.json nicht geschrieben:", e)
            time.sleep(0.1)


def _load_json(path, default=None):
    try:
        with open(path, encoding="utf-8-sig") as f:
            return json.load(f)
    except FileNotFoundError:
        return default
    except ValueError as e:
        raise RuntimeError(f"{os.path.basename(path)} ist kein gueltiges JSON: {e}")


def _pfad(p, default):
    p = (p or default).replace("\\", os.sep).replace("/", os.sep)
    return p if os.path.isabs(p) else os.path.normpath(os.path.join(HERE, p))


# ---------------------------------------------------------------- Einstellungen

S = _load_json(os.environ.get("COMFY_MCP_SETTINGS") or os.path.join(HERE, "einstellungen.json"), {}) or {}


def _mischen(basis, neu):
    for k, v in (neu or {}).items():
        if isinstance(v, dict) and isinstance(basis.get(k), dict):
            _mischen(basis[k], v)
        else:
            basis[k] = v


# Rechner-eigene Werte (z. B. anderer Pfad auf dem Notebook) in einstellungen.lokal.json - kommt nicht ins Git-Repo
_mischen(S, _load_json(os.path.join(HERE, "einstellungen.lokal.json"), {}) or {})
_C, _O = S.get("comfyui", {}), S.get("ordner", {})

COMFY_DIR = os.environ.get("COMFY_DIR") or _pfad(_O.get("comfyui"), r"..\Tools\ComfyUI\ComfyUI")
COMFY_INPUT_DIR = os.path.join(COMFY_DIR, "input")
REZEPT_DIR = _pfad(_O.get("rezepte"), "rezepte")
FIGUR_DIR = _pfad(_O.get("figuren"), "figuren")
EXTRA_DIR = _pfad(_O.get("extras"), "extras")
OUTPUT_DIR = os.environ.get("OUTPUT_DIR") or _pfad(_O.get("bilder"), r"..\Data\Images")
# Malen nach Zahlen direkt aus dem eigenen Knoten-Ordner (in ComfyUI steht nur eine Verknuepfung darauf)
MNZ_DIR = os.path.join(HERE, "custom_nodes", "comfyui-malen-nach-zahlen")
if not os.path.isdir(MNZ_DIR):
    MNZ_DIR = os.path.join(COMFY_DIR, "custom_nodes", "comfyui-malen-nach-zahlen")

WEG = (os.environ.get("COMFY_WEG") or _C.get("weg") or "llama-swap").lower()
if WEG == "direkt":
    COMFY = (os.environ.get("COMFY_URL") or _C.get("direkt_url") or "http://127.0.0.1:8188").rstrip("/")
    KEY = ""
else:
    SWAP_URL = (os.environ.get("SWAP_URL") or _C.get("llama_swap_url") or "http://127.0.0.1:9292").rstrip("/")
    COMFY = SWAP_URL + "/comfyui"
    # Key nur aus der Umgebung (setx LLAMA_SWAP_KEY ...) oder aus einstellungen.lokal.json, nie aus einstellungen.json
    KEY = (os.environ.get("SWAP_KEY") or os.environ.get(_C.get("api_key_env") or "LLAMA_SWAP_KEY")
           or _C.get("api_key") or "").strip()

# Key, mit dem sich Programme beim HTTP-Dienst anmelden (derselbe wie bei llama-swap)
MCP_KEY = (os.environ.get("SWAP_KEY") or os.environ.get(_C.get("api_key_env") or "LLAMA_SWAP_KEY")
           or _C.get("api_key") or "").strip()
HTTP_PORT = 9294

TIMEOUT_SEC = int(os.environ.get("TIMEOUT_SEC") or S.get("zeitlimit_sek") or 900)
HIRES_TIMEOUT = max(TIMEOUT_SEC, int(S.get("zeitlimit_high_sek") or 2400))
MAX_SEITE = int(S.get("max_seite") or 8192)
EDIT_MP = float(S.get("edit_megapixel") or 2.0)

# Modellfamilie eines Rezepts (bestimmt, welche Figuren-LoRA passt)
FAMILIEN = {"anima": "anima", "illustrious": "illustrious", "noobai": "illustrious", "nova": "illustrious",
            "wai": "illustrious", "pony": "pony", "lustify": "krea2"}   # Lustify ist ein Krea-2-Ableger

FORMATE = {"quadrat": (1024, 1024), "hoch": (832, 1216), "quer": (1216, 832),
           "16:9": (1344, 768), "9:16": (768, 1344), "21:9": (1536, 640)}
FORMAT_ALIAS = {"quadratisch": "quadrat", "square": "quadrat", "1:1": "quadrat", "hochformat": "hoch",
                "portrait": "hoch", "2:3": "hoch", "querformat": "quer", "landscape": "quer", "3:2": "quer",
                "breit": "16:9", "wallpaper": "16:9", "handy": "9:16", "ultrawide": "21:9", "panorama": "21:9"}


# ---------------------------------------------------------------- HTTP

def http(method, path, body=None, timeout=60, raw=False, data=None, ctype=None):
    url = COMFY + path
    headers = {}
    if body is not None:
        data = json.dumps(body).encode("utf-8")
        headers["Content-Type"] = "application/json"
    elif data is not None and ctype:
        headers["Content-Type"] = ctype
    if KEY:
        headers["Authorization"] = "Bearer " + KEY
    req = urllib.request.Request(url, data=data, headers=headers, method=method)
    try:
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            content = resp.read()
    except urllib.error.HTTPError as e:
        detail = e.read().decode("utf-8", "replace")[:500]
        raise RuntimeError(f"HTTP {e.code} bei {path}: {detail}")
    except urllib.error.URLError as e:
        raise RuntimeError(f"ComfyUI nicht erreichbar ({COMFY}, Weg '{WEG}'): {e.reason}")
    if raw:
        return content
    return json.loads(content.decode("utf-8")) if content else {}


# ---------------------------------------------------------------- Katalog

def load_bereiche():
    b = _load_json(os.path.join(HERE, "bereiche.json"), {}) or {}
    # private Bereiche (z. B. fuer gitignorierte Rezepte) - kommt nicht ins Git-Repo
    b.update(_load_json(os.path.join(HERE, "bereiche.lokal.json"), {}) or {})
    return b


REZEPT_LOKAL = os.path.join(HERE, "rezepte.lokal.json")


def load_rezept_lokal():
    """Eigene Anpassungen aus dem Local KI Manager (nicht im Repo):
    {"<rezept>": {"aus": true, "standard": false, "knoten": {"workflow.json": {"19": {"steps": 30, "cfg": 4.0}}}}}"""
    return _load_json(REZEPT_LOKAL, {}) or {}


def load_rezepte():
    rez = {}
    if not os.path.isdir(REZEPT_DIR):
        return rez
    lokal = load_rezept_lokal()
    for d in sorted(os.listdir(REZEPT_DIR)):
        sb_path = os.path.join(REZEPT_DIR, d, "steckbrief.json")
        if not os.path.isfile(sb_path):
            continue
        try:
            sb = _load_json(sb_path)
        except RuntimeError as e:
            log(e)
            continue
        sb.setdefault("name", d)
        sb["_ordner"] = os.path.join(REZEPT_DIR, d)
        anpassung = lokal.get(sb["name"]) or {}
        sb["_knoten"] = anpassung.get("knoten") or {}
        if anpassung.get("stile"):   # eigene Stile (meist mit Extra-LoRA) zusaetzlich zu denen des Rezepts
            sb["stile"] = dict(sb.get("stile") or {}, **anpassung["stile"])
            sb["_eigene_stile"] = sorted(anpassung["stile"])
        if "standard_stil" in anpassung:
            if anpassung["standard_stil"]:
                sb["standard_stil"] = anpassung["standard_stil"]
            else:
                sb.pop("standard_stil", None)
        if "standard" in anpassung:
            sb["standard"] = bool(anpassung["standard"])
        if anpassung.get("aus"):   # ausgeschaltet = wie "geplant": nicht anbieten, nicht auswaehlen
            sb["_aus"] = True
            sb["status"] = "geplant"
        rez[sb["name"]] = sb
    return rez


def _words(r):
    w = set(r["name"].replace("_", "-").split("-"))
    w |= {str(r.get("modell", "")), str(r.get("stufe", ""))}
    w |= set(str(r.get("zweck", "")).split("_"))
    w |= {a.lower() for a in r.get("aliase", [])}
    return {x.lower() for x in w if x}


_STUFE_ORDER = {"normal": 0, "high": 1, "schnell": 2}


def resolve(rez, bereich, text, ziel_hint):
    """Rezept aus vollem Namen, altem Namen oder Namensteilen bestimmen."""
    pool = [r for r in rez.values() if r.get("bereich") == bereich and r.get("status") != "geplant"]
    if not text:
        if not pool:
            raise RuntimeError(f"Im Bereich '{bereich}' gibt es noch kein Rezept.")
        return sorted(pool, key=lambda r: (not r.get("standard"), _STUFE_ORDER.get(r.get("stufe"), 3)))[0]
    t = text.strip().lower()
    for r in rez.values():
        if t == r["name"].lower() or t in [a.lower() for a in r.get("alte_namen", [])]:
            return _guard(r, bereich)
    tokens = [x for x in re.split(r"[\s,\-_/+]+", t) if x]
    for i, tok in enumerate(tokens):
        m = re.fullmatch(r"(\d+(?:\.\d+)?)k", tok)
        if m:  # "4k" -> Stufe high + Zielgroesse
            ziel_hint["zielgroesse"] = int(float(m.group(1)) * 1024)
            tokens[i] = "high"
    cands = [r for r in pool if all(tok in _words(r) for tok in tokens)]
    if not cands:  # auch in anderen Bereichen suchen (ausser NSFW)
        cands = [r for r in rez.values() if r.get("status") != "geplant" and not r.get("nsfw")
                 and all(tok in _words(r) for tok in tokens)]
    if not cands:
        raise RuntimeError(f"Kein Rezept passt zu '{text}'. Vorhanden in '{bereich}': "
                           + ", ".join(sorted(r["name"] for r in pool)))
    cands.sort(key=lambda r: (not r.get("standard"), _STUFE_ORDER.get(r.get("stufe"), 3), r["name"]))
    return _guard(cands[0], bereich)


def _guard(r, bereich):
    if r.get("nsfw") and bereich != "nsfw":
        raise RuntimeError("NSFW-Rezepte gibt es nur ueber das Werkzeug bild_nsfw, und nur auf ausdrueckliche Anfrage.")
    return r


# ---------------------------------------------------------------- Figuren (Charakter-LoRAs)

def load_figuren():
    fig = {}
    if not os.path.isdir(FIGUR_DIR):
        return fig
    for d in sorted(os.listdir(FIGUR_DIR)):
        if d.startswith("_"):   # _beispiel = Vorlage
            continue
        p = os.path.join(FIGUR_DIR, d, "figur.json")
        if os.path.isfile(p):
            try:
                f = _load_json(p)
            except RuntimeError as e:
                log(e)
                continue
            f.setdefault("name", d)
            f["_ordner"] = os.path.join(FIGUR_DIR, d)
            fig[f["name"].lower()] = f
    return fig


def find_figur(name):
    fig = load_figuren()
    n = str(name).strip().lower()
    for f in fig.values():
        if n == f["name"].lower() or n in [a.lower() for a in f.get("aliase", [])]:
            return f
    raise RuntimeError(f"Figur '{name}' nicht gefunden. Vorhanden: {', '.join(fig) or 'keine'}")


# ---------------------------------------------------------------- Extras (Stil-, Kleidungs-, Pose-, Gebaeude-LoRAs ...)

EXTRA_ARTEN = {"stil": "Stil", "kleidung": "Kleidung", "pose": "Pose", "aktion": "Aktion", "hintergrund": "Hintergrund",
               "gebaeude": "Gebaeude", "fahrzeug": "Fahrzeug", "objekt": "Objekt", "konzept": "Konzept",
               "asset": "Asset", "sonstiges": "Sonstiges"}


def load_extras():
    """extras/<name>/extra.json: name, anzeige, art, beschreibung, tags (ohne LoRA), loras.<familie> = datei/staerke/trigger."""
    ex = {}
    if not os.path.isdir(EXTRA_DIR):
        return ex
    for d in sorted(os.listdir(EXTRA_DIR)):
        if d.startswith("_"):
            continue
        p = os.path.join(EXTRA_DIR, d, "extra.json")
        if os.path.isfile(p):
            try:
                x = _load_json(p)
            except RuntimeError as e:
                log(e)
                continue
            x.setdefault("name", d)
            x["_ordner"] = os.path.join(EXTRA_DIR, d)
            ex[x["name"].lower()] = x
    return ex


def find_extra(name):
    ex = load_extras()
    n = str(name).strip().lower()
    for x in ex.values():
        if n == x["name"].lower() or n in [a.lower() for a in x.get("aliase", [])]:
            return x
    raise RuntimeError(f"Extra '{name}' nicht gefunden. Vorhanden: {', '.join(ex) or 'keine'}")


def extra_anwenden(wf, r, x, staerke=None):
    """LoRA des Extras fuer die Familie des Rezepts einsetzen. Gibt die Ausloesewoerter (oder Ersatz-Tags) zurueck."""
    fam = familie(r)
    lo = (x.get("loras") or {}).get(fam)
    if lo and lora_vorhanden(lo["datei"]):
        inject_lora(wf, lo["datei"], staerke if staerke is not None else lo.get("staerke", 0.8))
        return lo.get("trigger", "")
    if x.get("tags"):
        return x["tags"]
    passend = sorted(f for f, l in (x.get("loras") or {}).items() if lora_vorhanden(l.get("datei", "")))
    raise RuntimeError(f"Extra '{x['name']}' gibt es nicht fuer die Modellfamilie '{fam}' (Rezept {r['name']}). "
                       + (f"Passende Familien: {', '.join(passend)} - ein Rezept dieser Familie nehmen."
                          if passend else "Die LoRA-Datei fehlt noch."))


def extras_namen(wert):
    if isinstance(wert, list):
        return [str(x).strip() for x in wert if str(x).strip()]
    return [t.strip() for t in re.split(r"[,+;]", str(wert or "")) if t.strip()]


def apply_extras(wf, r, args):
    tags, namen = [], []
    for n in extras_namen(args.get("extras")):
        x = find_extra(n)
        t = extra_anwenden(wf, r, x)
        if t:
            tags.append(t)
        namen.append(x["name"])
    return ", ".join(tags), namen


def familie(r):
    return r.get("familie") or FAMILIEN.get(r.get("modell"), r.get("modell"))


def lora_vorhanden(datei):
    p = os.path.join(COMFY_DIR, "models", "loras", datei.replace("\\", os.sep).replace("/", os.sep))
    return os.path.isfile(p) or not os.path.isdir(os.path.join(COMFY_DIR, "models"))


MEHRERE_NEGATIV = "multiple girls, multiple boys, 2girls, 2boys, multiple views, reference sheet, split screen, clone"
TAG_FAMILIEN = ("illustrious", "pony", "anima")   # Danbooru-Tags mit Personenzahl (1girl, 2girls, solo …)


def _personenzahl(r, wf, prompt, negative, args):
    """Danbooru-Modelle (Anima, Illustrious/NoobAI/WAI, Pony) brauchen die Personenzahl als Tag, sonst malen sie
    gern mehrere Figuren nebeneinander bzw. verschmelzen mehrere zu einer.
      keine Angabe oder genau eine Person -> 'solo' ergaenzen, mehrere Figuren im Negativ ausschliessen
      mehrere (2girls, 1girl+1boy, group …) -> 'multiple girls/boys' ergaenzen, 'solo' im Negativ ausschliessen
    Nicht bei Rezepten ohne Personen (ihr Negativ-Prompt schliesst Menschen aus) und bei 'no humans'.
    Gibt (prompt, negative, hinweis|None) zurueck."""
    if familie(r) not in TAG_FAMILIEN or r.get("prompt_art") == "text":
        return prompt, negative, None
    p = prompt.lower()
    neg_vorlage = " ".join(n.get("inputs", {}).get("text", "") for n in wf.values()
                           if isinstance(n.get("inputs", {}).get("text"), str) and "%NEGATIVE%" in n["inputs"]["text"])
    if re.search(r"\b(1girl|1boy|people|humans?)\b", neg_vorlage, re.I) or re.search(r"\bno[ _]humans\b", p):
        return prompt, negative, None

    def anzahl(wort):
        return sum(int(z) for z in re.findall(rf"\b(\d+)\+?{wort}s?\b", p))
    maedchen, jungen, andere = anzahl("girl"), anzahl("boy"), anzahl("other")
    gruppe = re.search(r"\b(multiple[ _](?:girls|boys|people)|group|couple|crowd|duo|trio|everyone)\b", p)
    if gruppe or maedchen + jungen + andere >= 2:
        zusatz = [t for t, bed in (("multiple girls", maedchen >= 2), ("multiple boys", jungen >= 2)) if bed and t not in p]
        if zusatz:
            prompt = prompt + ", " + ", ".join(zusatz)
        negative = ", ".join(x for x in (negative, "solo") if x)
        return prompt, negative, "mehrere Personen: " + (", ".join(zusatz) + " ergaenzt, " if zusatz else "") + "'solo' ausgeschlossen"
    if re.search(r"\bsolo\b", p):
        return prompt, ", ".join(x for x in (negative, MEHRERE_NEGATIV) if x), None
    # ohne Personenzahl nur eingreifen, wenn ueberhaupt eine Person vorkommt (sonst kaeme bei Landschaft/Tier eine dazu)
    person = re.search(r"\b(girls?|boys?|wom[ae]n|m[ae]n|persons?|lady|ladies|guys?|female|male|character|maid|knight|"
                       r"witch|princess|prince|warrior|idol|teen|adult|mature)\b", p)
    if maedchen + jungen + andere == 0 and not person and not args.get("figur"):
        return prompt, negative, None
    hinweis = ("eine Person: 'solo' ergaenzt" if maedchen + jungen + andere == 1
               else "keine Personenzahl angegeben: 'solo' ergaenzt (fuer mehrere Personen z. B. 2girls angeben)")
    return ("solo, " + prompt if prompt else "solo"), ", ".join(x for x in (negative, MEHRERE_NEGATIV) if x), hinweis


def figur_namen(wert):
    """'figur_a' oder mehrere: 'figur_a, figur_b' / 'figur_a + figur_b' / 'figur_a und figur_b'."""
    teile = wert if isinstance(wert, list) else re.split(r"\s*(?:,|\+|&|\bund\b|\band\b)\s*", str(wert))
    return [t.strip() for t in teile if str(t).strip()]


def apply_figur(wf, r, args):
    """Figur(en) einsetzen: passende LoRA + Ausloesewoerter, sonst Beschreibung. Gibt (tags, info) zurueck.
    Mehrere Figuren in einem Bild: jede LoRA wird nur einmal geladen (z. B. eine LoRA fuer zwei Figuren)."""
    figs = [find_figur(n) for n in figur_namen(args["figur"])]
    for f in figs:
        if r.get("nsfw") and not f.get("erwachsen"):
            raise RuntimeError(f"Die Figur {f.get('anzeige', f['name'])} ist nicht als erwachsen freigegeben und "
                               "wird in NSFW-Rezepten nicht verwendet.")
    fam = familie(r)
    mehrere = len(figs) > 1
    outfit = str(args.get("outfit") or "standard").strip().lower()
    tags, infos, geladen = [], [], set()
    if mehrere:
        tags.append(f"{len(figs)}girls, multiple girls")
    for f in figs:
        lo = (f.get("loras") or {}).get(fam)
        teil = []
        if lo and lora_vorhanden(lo["datei"]):
            if lo["datei"] not in geladen:
                inject_lora(wf, lo["datei"], lo.get("staerke", 0.9))
                geladen.add(lo["datei"])
            teil.append(lo.get("trigger", ""))
            infos.append(f"{f.get('anzeige', f['name'])} per LoRA {lo['datei']} ({lo.get('staerke', 0.9)})")
        else:
            beschr = f.get("beschreibung", "")
            if mehrere:
                beschr = re.sub(r"\b1girl,?\s*", "", beschr)
            teil.append(beschr)
            grund = "LoRA-Datei fehlt noch" if lo else f"keine LoRA fuer Modellfamilie '{fam}'"
            infos.append(f"{f.get('anzeige', f['name'])} OHNE LoRA ({grund}), nur ueber Beschreibung - "
                         "Aehnlichkeit begrenzt. Dem Nutzer das sagen.")
        if outfit != "keins":
            outfits = f.get("outfits") or {}
            o = outfits.get(outfit)
            if o is None and outfit != "standard":
                if not mehrere:
                    raise RuntimeError(f"Outfit '{outfit}' gibt es bei {f['name']} nicht. Moeglich: "
                                       + ", ".join(outfits) + ", keins")
                o = outfits.get("standard")
            if o and args.get("_ausschnitt") in ("oberkoerper", "schulter", "kopf"):
                weg = UNTENRUM if args["_ausschnitt"] == "oberkoerper" else HUEFTE
                o = ", ".join(x for x in (t.strip() for t in o.split(",")) if x and not weg.search(x))
            if o:
                # "extra:french_maid_dress, white thighhighs" -> Kleidungs-LoRA einsetzen, Rest als Tags
                rest = []
                for t in (x.strip() for x in o.split(",")):
                    if t.lower().startswith("extra:"):
                        trig = extra_anwenden(wf, r, find_extra(t[6:]))
                        if trig:
                            rest.append(trig)
                    elif t:
                        rest.append(t)
                teil.append(", ".join(rest))
        tags.append(", ".join(t for t in teil if t))
    if mehrere:
        infos.append("Mehrere Figuren: Kleidung/Pose pro Figur am besten im Prompt beschreiben")
    return ", ".join(t for t in tags if t), "; ".join(infos)


def figuren_liste(args):
    fig = load_figuren()
    if not fig:
        return [{"type": "text", "text": f"Keine Figuren in {FIGUR_DIR}"}]
    zeilen = []
    for f in fig.values():
        teile = []
        for fam, lo in (f.get("loras") or {}).items():
            teile.append(f"{fam}: {'bereit' if lora_vorhanden(lo['datei']) else 'Datei fehlt (' + lo['datei'] + ')'}")
        zeilen.append(f"- {f['name']} ({f.get('anzeige', '')}), Aliase: {', '.join(f.get('aliase', [])) or '-'}; "
                      f"LoRAs: {'; '.join(teile) or 'keine'}; Outfits: {', '.join(f.get('outfits') or {}) or '-'}; "
                      f"NSFW: {'ja' if f.get('erwachsen') else 'nein'}")
    zeilen.append("Mit LoRA passt eine Figur zu allen Rezepten dieser Modellfamilie (anima-*, illustrious-*, ...). "
                  "Andere Rezepte bekommen nur die Beschreibung.")
    return [{"type": "text", "text": "\n".join(zeilen)}]


# ---------------------------------------------------------------- Workflow fuellen

# Bildausschnitt fuer Sticker-Rezepte: (Tags fuer anima/illustrious, Text fuer Flux)
AUSSCHNITTE = {
    "ganzkoerper": ("full body", "full body, the whole character visible from head to toe"),
    "oberkoerper": ("upper body", "upper body only, from the waist up"),
    "schulter": ("portrait, head and shoulders", "head and shoulders only, cropped at the shoulders"),
    "kopf": ("face, close-up", "close-up of the head and face only"),
}
AUSSCHNITT_ALIAS = {"ganz": "ganzkoerper", "full body": "ganzkoerper", "koerper": "ganzkoerper",
                    "oberkörper": "oberkoerper", "upper body": "oberkoerper", "taille": "oberkoerper",
                    "schultern": "schulter", "brust": "schulter", "portrait": "schulter", "portraet": "schulter",
                    "emoji": "schulter", "büste": "schulter", "buste": "schulter",
                    "gesicht": "kopf", "face": "kopf", "close-up": "kopf"}
# Kleidung unterhalb der Taille: faellt bei engem Ausschnitt aus dem Outfit (sonst malt das Modell
# Schuhe/Hose irgendwohin, z. B. als zweite kleine Figur vor dem Bild)
UNTENRUM = re.compile(r"\b(footwear|boots?|shoes?|sandals?|socks?|kneehighs?|thighhighs?|pantyhose|legwear|"
                      r"leggings|pants|trousers|shorts|skirt|jeans|loafers|sneakers)\b", re.I)
# bei Kopf/Schultern zusaetzlich alles an der Huefte
HUEFTE = re.compile(UNTENRUM.pattern[:-3] + r"|sash|belt|pouch|bag|holster)\b", re.I)
# Hintergrundfarbe zum Freistellen (Chroma-Key): eine Farbe, die in der Figur nicht vorkommt
HINTERGRUENDE = {"gruen": ("green background", "bright green"), "blau": ("blue background", "bright blue")}

NUM_PH = re.compile(r"^%(ZIEL_W|ZIEL_H|EDIT_W|EDIT_H|STAERKE)(?::([0-9.]+))?%$")
MNZ_KEYS = ("farben", "detail", "palette", "titel")
MODEL_LOADERS = ("UNETLoader", "CheckpointLoaderSimple")


def _is_empty_latent(node):
    ct = node.get("class_type", "") if isinstance(node, dict) else ""
    return ct.startswith("Empty") and "Latent" in ct


def apply_size_args(wf, width, height):
    """width/height nur auf leere Latents anwenden (nicht auf Skalier-Knoten)."""
    if not (width and height):
        return
    for node in wf.values():
        ok = _is_empty_latent(node) or node.get("class_type") == "Flux2Scheduler"
        inputs = node.get("inputs", {}) if ok else {}
        if isinstance(inputs.get("width"), int) and isinstance(inputs.get("height"), int):
            inputs["width"], inputs["height"] = int(width), int(height)


def fill_workflow(wf, prompt, negative, seed, extra, vals, prompt_pflicht=True):
    found_prompt = False
    for node in wf.values():
        inputs = node.get("inputs", {}) if isinstance(node, dict) else {}
        if node.get("class_type") == "MalenNachZahlen":
            for k in MNZ_KEYS:
                if extra.get(k) not in (None, ""):
                    inputs[k] = int(extra[k]) if k == "farben" else str(extra[k])
        for key, val in list(inputs.items()):
            if isinstance(val, str):
                m = NUM_PH.match(val)
                if m:
                    ph, default = m.group(1), m.group(2)
                    if ph == "STAERKE":
                        s = extra.get("staerke")
                        inputs[key] = min(0.9, max(0.05, float(s))) if s not in (None, "") else float(default or 0.3)
                    else:
                        inputs[key] = int(vals[ph])
                    continue
                if val in ("%BILD%", "%BILD2%"):
                    inputs[key] = vals[val.strip("%")]
                    continue
                if "%PROMPT%" in val:
                    val = val.replace("%PROMPT%", prompt)
                    found_prompt = True
                if "%NEGATIVE%" in val:
                    val = val.replace("%NEGATIVE%", negative or "")
                if "%BESCHREIBUNG%" in val:
                    val = val.replace("%BESCHREIBUNG%", (extra.get("beschreibung") or "").strip())
                for ph in ("AUSSCHNITT", "HINTERGRUND"):
                    val = val.replace(f"%{ph}%", extra.get("_" + ph.lower() + "_wert") or "")
                val = re.sub(r",(\s*,)+", ",", val)
                inputs[key] = re.sub(r"(,\s*)+$", "", val.strip())
            if key in ("seed", "noise_seed") and isinstance(val, int):
                inputs[key] = seed
    if prompt_pflicht and not found_prompt:
        raise RuntimeError("Im Workflow fehlt der Platzhalter %PROMPT%.")
    return wf


def inject_lora(wf, datei, staerke, ziel=None):
    """LoraLoaderModelOnly hinter den (ersten) Modell-Lader haengen."""
    if any(n.get("class_type") in ("LoraLoaderModelOnly", "LoraLoader") and n.get("inputs", {}).get("lora_name") == datei
           for n in wf.values()):
        return   # schon geladen (z. B. als Stil und als Extra)
    src = ziel or next((k for k, n in wf.items() if n.get("class_type") in MODEL_LOADERS), None)
    if not src:
        raise RuntimeError("Im Workflow gibt es keinen Modell-Lader fuer die LoRA.")
    new_id = f"lora{len([k for k in wf if k.startswith('lora')]) + 1}"
    for n in wf.values():
        for k, v in n.get("inputs", {}).items():
            if v == [src, 0]:
                n["inputs"][k] = [new_id, 0]
    wf[new_id] = {"class_type": "LoraLoaderModelOnly",
                  "inputs": {"model": [src, 0], "lora_name": datei, "strength_model": float(staerke)}}


# ---------------------------------------------------------------- Groessen / Eingabebild

def _r16(x):
    return max(64, int(round(x / 16.0)) * 16)


def _scale_long(w, h, long_side):
    f = long_side / float(max(w, h))
    return _r16(w * f), _r16(h * f)


def _scale_mp(w, h, mp):
    f = min(1.0, math.sqrt(mp * 1_000_000 / float(w * h)))
    return _r16(w * f), _r16(h * f)


def _parse_size(v):
    """4096, '4096', '4k', '3K' -> lange Seite in Pixeln."""
    if v in (None, ""):
        return None
    s = str(v).strip().lower().replace("px", "")
    try:
        return int(float(s[:-1]) * 1024) if s.endswith("k") else int(float(s))
    except ValueError:
        raise RuntimeError(f"zielgroesse '{v}' nicht verstanden (z. B. 4096 oder 4k).")


UPLOAD_DIR = os.path.join(OUTPUT_DIR, "_hochgeladen")
MAX_UPLOAD = 50 * 1024 * 1024


def upload_speichern(daten, name):
    """Hochgeladenes/geschicktes Bild in Data\\Images\\_hochgeladen ablegen; gibt den Dateinamen zurueck."""
    if not daten:
        raise RuntimeError("Leeres Bild.")
    if len(daten) > MAX_UPLOAD:
        raise RuntimeError(f"Bild zu gross (hoechstens {MAX_UPLOAD // 1024 // 1024} MB).")
    base = re.sub(r"[^A-Za-z0-9._-]+", "_", os.path.basename(name or ""))[-60:].lstrip("._") or "bild.png"
    if "." not in base:
        base += ".png"
    datei = f"{uuid.uuid4().hex[:8]}_{base}"
    os.makedirs(UPLOAD_DIR, exist_ok=True)
    with open(os.path.join(UPLOAD_DIR, datei), "wb") as f:
        f.write(daten)
    return datei


def bild_aufloesen(wert):
    """Eingabebild als Pfad auf diesem PC. Erlaubt: Pfad, 'upload:<name>' (POST /hochladen),
    http(s)-Link, Data-URL (data:image/png;base64,...) oder reines Base64."""
    v = str(wert or "").strip().strip('"')
    if not v:
        return v
    if v.lower().startswith("upload:"):
        p = os.path.join(UPLOAD_DIR, os.path.basename(v[7:].strip()))
        if not os.path.isfile(p):
            raise RuntimeError(f"Hochgeladenes Bild nicht gefunden: {v}")
        return p
    if re.match(r"(?i)https?://", v):
        req = urllib.request.Request(v, headers={"User-Agent": "comfy-mcp"})
        try:
            with urllib.request.urlopen(req, timeout=60) as resp:
                daten = resp.read(MAX_UPLOAD + 1)
        except (urllib.error.URLError, OSError) as e:
            raise RuntimeError(f"Bild-Link nicht geladen ({v}): {e}")
        name = os.path.basename(urllib.parse.urlparse(v).path) or "link.png"
        return os.path.join(UPLOAD_DIR, upload_speichern(daten, name))
    endung, b64 = None, None
    if v.lower().startswith("data:"):
        kopf, _, b64 = v.partition(",")
        m = re.search(r"image/(\w+)", kopf)
        endung = m.group(1) if m else "png"
    elif len(v) > 256 and re.fullmatch(r"[A-Za-z0-9+/=\s]+", v):
        b64, endung = v, "png"
    if b64 is not None:
        try:
            daten = base64.b64decode(re.sub(r"\s+", "", b64), validate=True)
        except ValueError:
            raise RuntimeError("Bild als Base64 nicht lesbar.")
        return os.path.join(UPLOAD_DIR, upload_speichern(daten, "bild." + endung.replace("jpeg", "jpg")))
    return v


def prepare_image(path, quadrat=False):
    """Bild einlesen (Drehung aus EXIF, Transparenz -> weiss), als PNG nach ComfyUI\\input legen.
    quadrat: mit weissem Rand quadratisch machen (z. B. fuer Wan-Animationen)."""
    path = (path or "").strip().strip('"')
    if not path or not os.path.isfile(path):
        raise RuntimeError(f"Bild nicht gefunden: {path or '(kein Pfad angegeben, Parameter bild)'}")
    from io import BytesIO
    from PIL import Image, ImageOps
    Image.MAX_IMAGE_PIXELS = 400_000_000
    im = ImageOps.exif_transpose(Image.open(path))
    if im.mode in ("RGBA", "LA") or (im.mode == "P" and "transparency" in im.info):
        im = im.convert("RGBA")
        bg = Image.new("RGB", im.size, (255, 255, 255))
        bg.paste(im, mask=im.split()[3])
        im = bg
    else:
        im = im.convert("RGB")
    if quadrat and im.width != im.height:
        q = Image.new("RGB", (max(im.size),) * 2, (255, 255, 255))
        q.paste(im, ((q.width - im.width) // 2, (q.height - im.height) // 2))
        im = q
    base = re.sub(r"[^A-Za-z0-9_-]+", "_", os.path.splitext(os.path.basename(path))[0])[:40]
    name = f"mcp_{uuid.uuid4().hex[:8]}_{base}.png"
    if os.path.isdir(COMFY_INPUT_DIR):
        im.save(os.path.join(COMFY_INPUT_DIR, name), "PNG", compress_level=1)
    else:  # MCP laeuft nicht neben ComfyUI: hochladen
        buf = BytesIO()
        im.save(buf, "PNG", compress_level=1)
        b = uuid.uuid4().hex
        data = (f'--{b}\r\nContent-Disposition: form-data; name="image"; filename="{name}"\r\n'
                f'Content-Type: image/png\r\n\r\n').encode() + buf.getvalue() + \
               (f'\r\n--{b}\r\nContent-Disposition: form-data; name="overwrite"\r\n\r\ntrue\r\n'
                f'--{b}--\r\n').encode()
        res = http("POST", "/upload/image", data=data, ctype="multipart/form-data; boundary=" + b,
                   timeout=TIMEOUT_SEC)
        name = res.get("name", name)
    return name, im.size


def _skip_upscalers(wf):
    """Hochskalierer entfernen und seinen Eingang direkt weiterreichen."""
    for nid in [k for k, n in wf.items() if n.get("class_type") == "ImageUpscaleWithModel"]:
        node = wf.pop(nid)
        src, loader = node["inputs"].get("image"), node["inputs"].get("upscale_model")
        for other in wf.values():
            for k, v in other.get("inputs", {}).items():
                if isinstance(v, list) and len(v) == 2 and v[0] == nid:
                    other["inputs"][k] = src
        if isinstance(loader, list):
            used = any(isinstance(v, list) and v and v[0] == loader[0]
                       for o in wf.values() for v in o.get("inputs", {}).values())
            if not used:
                wf.pop(loader[0], None)


def plan_sizes(wf, args, edit_mp=None, ziel_min=1024, basis="bild"):
    text = json.dumps(wf)
    edit_mp = edit_mp or EDIT_MP
    vals, info = {}, []
    if "%BILD%" in text:
        name, (bw, bh) = prepare_image(args.get("bild"), quadrat=bool(args.get("_quadrat")))
        vals["BILD"] = name
        info.append(f"Eingabe {bw}x{bh}")
        if "%BILD2%" in text:
            if not args.get("bild2"):
                raise RuntimeError("Dieses Rezept braucht ein zweites Bild (Parameter bild2 = absoluter Pfad).")
            vals["BILD2"], (b2w, b2h) = prepare_image(args.get("bild2"))
            info.append(f"Bild 2 {b2w}x{b2h}")
    else:
        lat = next((n["inputs"] for n in wf.values() if _is_empty_latent(n)
                    and isinstance(n.get("inputs", {}).get("width"), int)), None)
        bw, bh = (lat["width"], lat["height"]) if lat else (1024, 1024)
        if "%ZIEL_W%" not in text:
            info.append(f"Groesse {bw}x{bh}")
    src_w, src_h = bw, bh
    if "%EDIT_W%" in text:
        src_w, src_h = _scale_mp(bw, bh, edit_mp)
        vals["EDIT_W"], vals["EDIT_H"] = src_w, src_h
        info.append(f"Bearbeitung {src_w}x{src_h}")
    if basis == "latent":  # Ausgabegroesse kommt vom leeren Latent (z. B. Referenz-Rezepte)
        lat = next((n["inputs"] for n in wf.values() if _is_empty_latent(n)
                    and isinstance(n.get("inputs", {}).get("width"), int)), None)
        if lat:
            bw, bh = src_w, src_h = lat["width"], lat["height"]
            info.append(f"Groesse {bw}x{bh}")
    for n in wf.values():
        if n.get("class_type") == "ImageScaleBy":
            f = float(n["inputs"].get("scale_by", 1))
            src_w, src_h = int(src_w * f), int(src_h * f)
    if "%ZIEL_W%" in text:
        ziel = _parse_size(args.get("zielgroesse"))
        if not ziel:
            ziel = max(2048, max(bw, bh)) if "%BILD%" in text else 4096
        ziel = min(MAX_SEITE, max(ziel_min, ziel))
        vals["ZIEL_W"], vals["ZIEL_H"] = _scale_long(bw, bh, ziel)
        info.append(f"Ausgabe {vals['ZIEL_W']}x{vals['ZIEL_H']}")
        if ziel / float(max(src_w, src_h)) <= 1.05:
            _skip_upscalers(wf)
    return vals, info


MODEL_DIRS = {"UNETLoader": ("unet_name", ("diffusion_models", "unet")),
              "CheckpointLoaderSimple": ("ckpt_name", ("checkpoints",)),
              "CLIPLoader": ("clip_name", ("text_encoders", "clip")),
              "VAELoader": ("vae_name", ("vae",)),
              "UpscaleModelLoader": ("model_name", ("upscale_models",)),
              "ControlNetLoader": ("control_net_name", ("controlnet",)),
              "LoraLoaderModelOnly": ("lora_name", ("loras",)),
              "LoraLoader": ("lora_name", ("loras",)),
              "LoadBackgroundRemovalModel": ("bg_removal_name", ("background_removal",))}
CUSTOM_NODES = {"ApplyTiledDiffusion": "ComfyUI-MooshieTiledDiffusion",
                "MalenNachZahlen": "comfyui-malen-nach-zahlen"}


def load_modellliste():
    """Download-Quellen der Modelldateien: modelle.json (Repo) + modelle.lokal.json (privat, z. B. eigene Rezepte)."""
    liste = dict((_load_json(os.path.join(HERE, "modelle.json"), {}) or {}).get("dateien", {}))
    liste.update((_load_json(os.path.join(HERE, "modelle.lokal.json"), {}) or {}).get("dateien", {}))
    return liste


def benoetigte_dateien(wf):
    """(Dateiname, Ordner unter models, moegliche Ordner) aller Modelldateien eines Workflows."""
    erg = []
    for n in wf.values():
        ct = n.get("class_type")
        if ct in MODEL_DIRS:
            key, dirs = MODEL_DIRS[ct]
            fname = n.get("inputs", {}).get(key)
            if isinstance(fname, str) and not fname.startswith("%"):
                erg.append((fname, dirs[0], dirs))
    return erg


def _vorhanden(fname, dirs):
    models = os.path.join(COMFY_DIR, "models")
    return any(os.path.isfile(os.path.join(models, d, fname.replace("\\", os.sep))) for d in dirs)


def missing_files(wf):
    if not os.path.isdir(os.path.join(COMFY_DIR, "models")):
        return []
    quellen = load_modellliste()
    missing = []
    for fname, ordner, dirs in benoetigte_dateien(wf):
        if not _vorhanden(fname, dirs):
            hinweis = "; laden: Local KI Manager -> Bilder & Rezepte" if os.path.basename(fname) in quellen else ""
            missing.append(f"{fname} (gehoert nach models\\{ordner}{hinweis})")
    for n in wf.values():
        ct = n.get("class_type")
        if ct in CUSTOM_NODES and not os.path.isdir(os.path.join(COMFY_DIR, "custom_nodes", CUSTOM_NODES[ct])):
            missing.append(f"Zusatz-Node {CUSTOM_NODES[ct]} (gehoert nach custom_nodes)")
    return sorted(set(missing))


def fehlende_modelle():
    """Fuer den Local KI Manager (Aufruf --fehlende-modelle): je Rezept die fehlenden Dateien und deren Quellen."""
    quellen = load_modellliste()
    rezepte, dateien = [], {}
    for r in sorted(load_rezepte().values(), key=lambda x: (x.get("bereich", ""), x["name"])):
        if r.get("status") == "geplant":
            continue
        wfs = [r.get("workflow", "workflow.json")] + [w for w in (r.get("workflow_bei") or {}).values() if not w.startswith("!")]
        fehlt = set()
        for w in wfs:
            try:
                wf = load_wf(r, w)
            except RuntimeError:
                continue
            for fname, ordner, dirs in benoetigte_dateien(wf):
                name = os.path.basename(fname.replace("\\", "/"))
                eintrag = dateien.setdefault(name, dict(quellen.get(name, {}), datei=fname, ordner=ordner,
                                                         vorhanden=_vorhanden(fname, dirs), quelle_bekannt=name in quellen))
                if not eintrag["vorhanden"]:
                    fehlt.add(name)
        rezepte.append({"name": r["name"], "bereich": r.get("bereich"), "titel": r.get("titel", ""),
                        "nsfw": bool(r.get("nsfw")), "fehlt": sorted(fehlt)})
    return {"models_ordner": os.path.join(COMFY_DIR, "models"), "rezepte": rezepte, "dateien": dateien}


def _wf_file(r, args):
    """Workflow-Datei waehlen; workflow_bei = {"param=wert": "datei.json" | "!Fehlertext"}."""
    for cond, target in (r.get("workflow_bei") or {}).items():
        p, _, v = cond.partition("=")
        if str(args.get(p, "")).strip().lower() == v.strip().lower():
            if target.startswith("!"):
                raise RuntimeError(target[1:])
            return target
    return r.get("workflow", "workflow.json")


def load_wf(r, fname):
    path = os.path.join(r["_ordner"], fname)
    wf = _load_json(path)
    if wf is None:
        raise RuntimeError(f"Workflow {path} fehlt.")
    if "nodes" in wf and "links" in wf:
        raise RuntimeError(f"{path} ist im normalen Format. In ComfyUI mit 'Export (API)' speichern.")
    # eigene Sampler-Werte aus rezepte.lokal.json (nur vorhandene, feste Werte - keine Platzhalter)
    for kid, werte in ((r.get("_knoten") or {}).get(fname) or {}).items():
        knoten = wf.get(kid)
        if not isinstance(knoten, dict):
            continue
        for k, v in werte.items():
            alt = knoten.get("inputs", {}).get(k)
            if k in SAMPLER_FELDER and alt is not None and not (isinstance(alt, str) and alt.startswith("%")):
                knoten["inputs"][k] = v
    return wf


SAMPLER_FELDER = ("steps", "cfg", "sampler_name", "scheduler", "denoise")
MODELL_ENDUNGEN = (".safetensors", ".ckpt", ".pt", ".pth", ".bin", ".gguf", ".sft", ".onnx")


def verwaltung():
    """Fuer den Local KI Manager (Aufruf --verwaltung): Rezepte samt Modelldateien und Sampler-Werten,
    alle Modelldateien unter models (mit Nutzung und Quelle) und die Figuren."""
    models = os.path.join(COMFY_DIR, "models")
    quellen = load_modellliste()
    lokal = load_rezept_lokal()
    dateien = {}

    def eintrag(ordner, rel):
        rel = rel.replace("\\", "/")
        key = ordner + "/" + rel
        e = dateien.get(key)
        if e is None:
            pfad = os.path.join(models, ordner, rel.replace("/", os.sep))
            q = quellen.get(os.path.basename(rel), {})
            e = dateien[key] = {"ordner": ordner, "datei": rel, "pfad": pfad, "vorhanden": os.path.isfile(pfad),
                                "groesse": os.path.getsize(pfad) if os.path.isfile(pfad) else q.get("groesse", 0),
                                "url": q.get("url"), "seite": q.get("seite"), "lizenz": q.get("lizenz"),
                                "sha256": q.get("sha256"), "rezepte": [], "figuren": [], "extras": []}
        return e

    # alles, was auf der Platte liegt
    if os.path.isdir(models):
        for wurzel, _, namen in os.walk(models):
            rel_ordner = os.path.relpath(wurzel, models)
            if rel_ordner == ".":
                continue
            teile = rel_ordner.replace("\\", "/").split("/")
            for n in namen:
                if n.lower().endswith(MODELL_ENDUNGEN):
                    eintrag(teile[0], "/".join(teile[1:] + [n]))

    rezepte = []
    for r in sorted(load_rezepte().values(), key=lambda x: (x.get("bereich", ""), x["name"])):
        if r.get("status") == "geplant" and not r.get("_aus"):
            continue
        roh = _load_json(os.path.join(r["_ordner"], "steckbrief.json"), {}) or {}
        wfs = [r.get("workflow", "workflow.json")] + [w for w in (r.get("workflow_bei") or {}).values() if not w.startswith("!")]
        benoetigt, sampler, zusatz = [], [], []
        for w in dict.fromkeys(wfs):
            try:
                wf = _load_json(os.path.join(r["_ordner"], w))
            except RuntimeError:
                continue
            if not isinstance(wf, dict):
                continue
            for fname, ordner, dirs in benoetigte_dateien(wf):
                rel = fname.replace("\\", "/")
                da = next((d for d in dirs if os.path.isfile(os.path.join(models, d, rel.replace("/", os.sep)))), dirs[0])
                e = eintrag(da, rel)
                if r["name"] not in e["rezepte"]:
                    e["rezepte"].append(r["name"])
                k = da + "/" + rel
                if k not in benoetigt:
                    benoetigt.append(k)
            for ct, ordner in CUSTOM_NODES.items():
                if any(n.get("class_type") == ct for n in wf.values()) and not os.path.isdir(os.path.join(COMFY_DIR, "custom_nodes", ordner)):
                    zusatz.append(ordner)
            for kid, n in sorted(wf.items(), key=lambda x: str(x[0])):
                inp = n.get("inputs", {}) if isinstance(n, dict) else {}
                werte = {k: inp[k] for k in SAMPLER_FELDER
                         if k in inp and isinstance(inp[k], (int, float, str)) and not (isinstance(inp[k], str) and inp[k].startswith("%"))}
                if werte:
                    titel = (n.get("_meta") or {}).get("title") or n.get("class_type")
                    sampler.append({"workflow": w, "id": str(kid), "typ": n.get("class_type"), "titel": titel, "werte": werte,
                                    "lokal": ((lokal.get(r["name"]) or {}).get("knoten") or {}).get(w, {}).get(str(kid), {})})
        rezepte.append({
            "name": r["name"], "ordner": r["_ordner"], "bereich": r.get("bereich"), "titel": r.get("titel", ""),
            "wofuer": r.get("wofuer", ""), "prompt_hinweis": r.get("prompt_hinweis", ""), "modell": r.get("modell"),
            "familie": familie(r), "stufe": r.get("stufe"), "status": roh.get("status", ""), "nsfw": bool(r.get("nsfw")),
            "standard_rezept": bool(roh.get("standard")), "standard": bool(r.get("standard")), "aus": bool(r.get("_aus")),
            "eingabebild": bool(r.get("eingabebild")), "stile": sorted((r.get("stile") or {}).keys()),
            "eigene_stile": r.get("_eigene_stile") or [], "standard_stil": r.get("standard_stil") or "",
            "standard_stil_rezept": roh.get("standard_stil") or "",
            "eigen": bool(roh.get("_eigen")),
            "dateien": benoetigt, "zusatz_fehlt": sorted(set(zusatz)), "sampler": sampler})

    figuren = []
    for f in sorted(load_figuren().values(), key=lambda x: x["name"]):
        loras = {}
        for fam, l in (f.get("loras") or {}).items():
            if not isinstance(l, dict) or not l.get("datei"):
                continue
            e = eintrag("loras", l["datei"])
            if f["name"] not in e["figuren"]:
                e["figuren"].append(f["name"])
            loras[fam] = dict(l, vorhanden=e["vorhanden"], schluessel="loras/" + e["datei"])
            if l.get("_quelle") and not e.get("seite"):
                e["seite"] = l["_quelle"]
        ref = next((os.path.join(f["_ordner"], n) for n in ("referenz.png", "referenz.jpg", "referenz.webp")
                    if os.path.isfile(os.path.join(f["_ordner"], n))), None)
        figuren.append({"name": f["name"], "ordner": f["_ordner"], "anzeige": f.get("anzeige", f["name"]),
                        "loras": loras, "referenz": ref})

    extras = []
    for x in sorted(load_extras().values(), key=lambda x: x["name"]):
        loras = {}
        for fam, l in (x.get("loras") or {}).items():
            if not isinstance(l, dict) or not l.get("datei"):
                continue
            e = eintrag("loras", l["datei"])
            if x["name"] not in e["extras"]:
                e["extras"].append(x["name"])
            if l.get("_quelle") and not e.get("seite"):
                e["seite"] = l["_quelle"]
            loras[fam] = dict(l, vorhanden=e["vorhanden"], schluessel="loras/" + e["datei"])
        extras.append({"name": x["name"], "ordner": x["_ordner"], "anzeige": x.get("anzeige", x["name"]),
                       "art": x.get("art", "sonstiges"), "loras": loras})

    bereiche = {k: (v.get("beschreibung") or "") for k, v in load_bereiche().items()}
    return {"models_ordner": models, "comfy_da": os.path.isdir(models), "bereiche": bereiche,
            "rezepte": rezepte, "dateien": dateien, "figuren": figuren, "extras": extras,
            "extra_arten": EXTRA_ARTEN}


# ---------------------------------------------------------------- Erzeugen

def _chat_image(data, max_side=1200):
    """Grosse Bilder fuer den Chat verkleinern; das Original bleibt auf der Platte."""
    if len(data) < 1_500_000:
        return data
    try:
        from io import BytesIO
        from PIL import Image
        im = Image.open(BytesIO(data))
        im.thumbnail((max_side, max_side), Image.LANCZOS)
        buf = BytesIO()
        im.save(buf, "PNG")
        return buf.getvalue()
    except Exception:
        return data


def _stile(r, stil_text):
    """Stil-Tabelle anwenden. Gibt (tags, negativ, loras, namen) zurueck."""
    if not stil_text:
        return "", "", [], []
    table = r.get("stile") or {}
    verboten = {s.lower() for s in r.get("verbotene_stile", [])}
    tags, neg, loras, names = [], [], [], []
    for s in [x.strip().lower() for x in re.split(r"[+,/]", str(stil_text)) if x.strip()]:
        if s in verboten:
            raise RuntimeError(f"Stil '{s}' ist in Rezept {r['name']} nicht erlaubt.")
        e = table.get(s)
        if e is None:
            raise RuntimeError(f"Stil '{s}' gibt es in {r['name']} nicht. Moeglich: {', '.join(table) or 'keine'}")
        names.append(s)
        if e.get("tags"):
            tags.append(e["tags"])
        if e.get("negativ"):
            neg.append(e["negativ"])
        if e.get("lora"):
            loras.append(e["lora"])
        if e.get("extra"):   # Stil aus einer Extra-LoRA (Datei passend zur Familie des Rezepts)
            x = find_extra(e["extra"])
            lo = (x.get("loras") or {}).get(familie(r))
            if not (lo and lora_vorhanden(lo["datei"])):
                raise RuntimeError(f"Stil '{s}' braucht die LoRA {x['name']} fuer die Familie {familie(r)} - Datei fehlt.")
            loras.append({"datei": lo["datei"], "staerke": e.get("staerke", lo.get("staerke", 0.8))})
            if lo.get("trigger"):
                tags.append(lo["trigger"])
    return ", ".join(tags), ", ".join(neg), loras, names


NSFW_SPERRE = re.compile(
    r"\b(child|children|kid|kids|minor|minors|underage|under\s*age|teen|teens|teenage|teenager|loli|lolita|shota|"
    r"toddler|baby|infant|preteen|schoolgirl|schoolboy|elementary|middle\s*school|high\s*school|young\s*girl|"
    r"young\s*boy|little\s*girl|little\s*boy|kinder|kindlich|jugendlich|schuelerin|schülerin|schueler|schüler|"
    r"minderjaehrig|minderjährig|maedchen|mädchen)\b",
    re.I)


def nsfw_guard(text):
    """NSFW nur mit erwachsenen Figuren: Begriffe, die auf Minderjaehrige hindeuten, werden abgelehnt."""
    m = NSFW_SPERRE.search(text or "")
    if m:
        raise RuntimeError(f"NSFW-Anfrage abgelehnt: '{m.group(0)}' deutet auf eine minderjaehrige Person hin. "
                           "NSFW-Rezepte zeigen nur Erwachsene.")


def _chroma_freistellen(im):
    """Hintergrund (vom Rezept als kraeftiges Gruen/Blau angefordert) restlos entfernen - auch zwischen
    Haarstraehnen und dort, wo die Hintergrund-KI ihn stehen laesst. Die Farbe wird gemessen: Malt das Modell
    statt Gruen ein Grau-Oliv, wird nur entfernt, was zusammenhaengend an den Hintergrund grenzt
    (sonst wuerden graue Linien und Schatten der Figur mit verschwinden)."""
    import numpy as np
    from PIL import Image, ImageFilter
    a = np.asarray(im.convert("RGBA")).astype(np.float32)
    rgb, alpha = a[..., :3], a[..., 3]
    aussen = alpha < 25
    probe = rgb[aussen] if aussen.sum() > 500 else np.concatenate([rgb[0], rgb[-1], rgb[:, 0], rgb[:, -1]])
    bg = np.median(probe, axis=0)
    abstand = np.sqrt(((rgb - bg) ** 2).sum(-1))
    streu = float(np.percentile(np.sqrt(((probe - bg) ** 2).sum(-1)), 95))   # Verlauf/Rauschen im Hintergrund
    ch = int(np.argmax(bg))
    andere = [c for c in range(3) if c != ch]
    bunt = bg[ch] - bg[andere].max() > 40
    if bunt:
        # kraeftige Farbe kommt in der Figur nicht vor -> ueberall entfernen, weich am Rand
        vorrang = rgb[..., ch] - rgb[..., andere].max(-1)
        deckung = np.clip((abstand - max(30.0, streu + 6)) / 65, 0, 1)
        neu = np.where((vorrang > 25) & (abstand < 110), np.minimum(alpha, deckung * 255), alpha)
        rand = Image.fromarray(((neu < 250) * 255).astype(np.uint8)).filter(ImageFilter.MaxFilter(5))
        rand = np.asarray(rand) > 0
        grenze = rgb[..., andere].max(-1)
        rgb[..., ch] = np.where(rand & (rgb[..., ch] > grenze), grenze, rgb[..., ch])   # Farbsaum weg
    else:
        # gedeckte Farbe: nur zusammenhaengende Flaechen nahe der Hintergrundfarbe, die an "aussen" grenzen
        neu = alpha.copy()
        try:
            from scipy import ndimage
            nah = abstand < float(np.clip(streu + 10, 18, 40))
            nah = ndimage.binary_opening(nah, iterations=2)            # duenne Linien/Kanten der Figur bleiben
            teile, n = ndimage.label(nah | aussen)
            groesse = np.bincount(teile.ravel())
            # weg: alles, was mit "aussen" zusammenhaengt, und eingeschlossene Hintergrund-Inseln (z. B. zwischen
            # Haarstraehnen), sofern sie gross genug sind, um kein Detail der Figur zu sein
            behalten = np.unique(teile[aussen])
            insel = np.nonzero(groesse >= max(300, teile.size // 4000))[0]
            weg = np.isin(teile, np.union1d(behalten, insel)) & (teile > 0)
            weich = np.asarray(Image.fromarray((~weg * 255).astype(np.uint8)).filter(ImageFilter.GaussianBlur(0.8)),
                               dtype=np.float32)
            neu = np.minimum(alpha, np.where(weg, 0, weich))
        except ImportError:
            pass
    return Image.fromarray(np.dstack([rgb, neu]).clip(0, 255).astype(np.uint8), "RGBA")


def nachbearbeitung(r, args, pngs):
    """Sticker/Icons: zusaetzliche Formate (WebP 512, ICO). ausgabe = z. B. 'png,webp,ico'."""
    art = r.get("nachbearbeitung")
    if not art or not pngs:
        return []
    if art == "animation":
        return animation_bauen(r, args, pngs)
    from PIL import Image
    wunsch = [x.strip().lower() for x in str(args.get("ausgabe") or r.get("standard_ausgabe", "png,webp")).split(",")]
    neu = []
    for p in pngs:
        im = Image.open(p).convert("RGBA")
        if r.get("freistellen") == "chroma":
            im = _chroma_freistellen(im)
        bbox = im.getchannel("A").getbbox()
        if r.get("freistellen") == "chroma":
            (im.crop(bbox) if bbox else im).save(p)   # auch das PNG ohne Hintergrundreste
        if bbox:
            im = im.crop(bbox)
        base = os.path.splitext(p)[0]
        if "webp" in wunsch:
            w = im.copy()
            if art == "sticker" and r.get("stufe") != "high":
                w.thumbnail((512, 512), Image.LANCZOS)   # Messenger: eine Seite 512 px
                if max(w.size) < 512:
                    f = 512 / max(w.size)
                    w = w.resize((round(w.width * f), round(w.height * f)), Image.LANCZOS)
            w.save(base + ".webp", "WEBP", quality=90, method=4)
            neu.append(base + ".webp")
        if "emoji" in wunsch:   # Telegram-Emoji: 100 x 100 px, transparent
            q = Image.new("RGBA", (100, 100), (0, 0, 0, 0))
            e = im.copy()
            e.thumbnail((100, 100), Image.LANCZOS)
            q.alpha_composite(e, ((100 - e.width) // 2, (100 - e.height) // 2))
            q.save(base + "_emoji.webp", "WEBP", lossless=True)
            q.save(base + "_emoji.png")
            neu += [base + "_emoji.webp", base + "_emoji.png"]
        if "ico" in wunsch:
            q = Image.new("RGBA", (max(im.size),) * 2, (0, 0, 0, 0))
            q.alpha_composite(im, ((q.width - im.width) // 2, (q.height - im.height) // 2))
            q.resize((256, 256), Image.LANCZOS).save(base + ".ico", sizes=[(16, 16), (24, 24), (32, 32), (48, 48),
                                                                         (64, 64), (128, 128), (256, 256)])
            neu.append(base + ".ico")
    return neu


def _run_varianten(bereich, r, args):
    """Sticker-Set: dasselbe Rezept je Variante (Gefuehl/Pose) einmal ausfuehren."""
    liste = args["varianten"]
    if isinstance(liste, str):
        liste = [v.strip() for v in re.split(r"[,;\n]", liste) if v.strip()]
    if not liste:
        raise RuntimeError("varianten ist leer.")
    if len(liste) > 16:
        raise RuntimeError("Hoechstens 16 Varianten pro Aufruf.")
    texte, bilder, fehler = [], [], []
    for v in liste:
        a = dict(args, rezept=r["name"], varianten=None,
                 prompt=f"Expression/pose: {v}. " + (args.get("prompt") or "").strip())
        try:
            res = run_recipe(bereich, a)
            texte.append(f"== {v} ==\n" + res[0]["text"])
            bilder += res[1:2]
        except RuntimeError as e:
            fehler.append(f"{v}: {e}")
    kopf = f"Sticker-Set: {len(liste) - len(fehler)} von {len(liste)} fertig."
    if fehler:
        kopf += "\nFehler: " + " | ".join(fehler)
    return [{"type": "text", "text": kopf + "\n\n" + "\n\n".join(texte)}] + bilder[:6]


def animation_bauen(r, args, pngs):
    """Einzelbilder (z. B. Wan 2.2) -> WEBM/GIF/WebP; die Einzelbilder kommen in einen Unterordner."""
    if HERE not in sys.path:
        sys.path.insert(0, HERE)
    import sticker_animation as sa
    wunsch = [x.strip().lower() for x in str(args.get("ausgabe") or r.get("standard_ausgabe", "webm,gif,webp")).split(",")]
    pngs = sorted(pngs)
    base = os.path.splitext(os.path.basename(pngs[0]))[0].rstrip("_0123456789") + time.strftime("_%Y%m%d-%H%M%S")
    erg, hinw = sa.aus_frames(pngs, wunsch, base=base, ffmpeg=_pfad(S.get("ffmpeg"), r"..\Tools\ffmpeg\bin\ffmpeg.exe"))
    ordner =os.path.join(os.path.dirname(pngs[0]), base + "_einzelbilder")
    os.makedirs(ordner, exist_ok=True)
    for p in pngs:
        try:
            os.replace(p, os.path.join(ordner, os.path.basename(p)))
        except OSError:
            pass
    args["_animation_hinweise"] = hinw + [f"{len(pngs)} Einzelbilder in {ordner}"]
    return list(erg.values())


def run_recipe(bereich, args):
    rez = load_rezepte()
    hint = {}
    r = resolve(rez, bereich, args.get("rezept"), hint)
    if r.get("varianten") and args.get("varianten"):
        return _run_varianten(bereich, r, args)
    if r.get("eingabe_quadrat"):
        args["_quadrat"] = True
    if hint.get("zielgroesse") and not args.get("zielgroesse"):
        args["zielgroesse"] = hint["zielgroesse"]
    if r.get("nsfw") and (args.get("bild") or args.get("bild2")):
        raise RuntimeError("NSFW-Rezepte nehmen kein Eingabebild an.")
    prompt = (args.get("prompt") or "").strip()
    if r.get("nsfw"):
        nsfw_guard(prompt + " " + str(args.get("stil") or ""))
    if args.get("cm") and not args.get("zielgroesse"):  # Druckgroesse in cm bei 300 dpi
        args["zielgroesse"] = int(round(float(args["cm"]) / 2.54 * 300))
    if r.get("eingabebild") and not args.get("bild") and args.get("figur"):
        f0 = find_figur(figur_namen(args["figur"])[0])  # Referenzbild der (ersten) Figur
        ref = f0.get("referenzbild")
        ref = ref and os.path.join(f0["_ordner"], ref)
        if ref and os.path.isfile(ref):
            args["bild"] = ref
    pflicht = r.get("prompt_pflicht", True)
    if pflicht and not prompt:
        raise RuntimeError(f"Rezept {r['name']} braucht einen Prompt.")
    if r.get("eingabebild") and not args.get("bild"):
        raise RuntimeError(f"Rezept {r['name']} braucht ein Eingabebild (Parameter bild = Pfad oder upload:<name>).")

    fname = _wf_file(r, args)
    wf = load_wf(r, fname)
    ausschnitt = None
    if r.get("ausschnitt"):
        a = str(args.get("ausschnitt") or r.get("standard_ausschnitt") or "ganzkoerper").strip().lower()
        ausschnitt = AUSSCHNITT_ALIAS.get(a, a)
        if ausschnitt not in AUSSCHNITTE:
            raise RuntimeError(f"Ausschnitt '{a}' unbekannt. Moeglich: {', '.join(AUSSCHNITTE)}")
        args["_ausschnitt"] = ausschnitt
        args["_ausschnitt_wert"] = AUSSCHNITTE[ausschnitt][1 if r.get("prompt_art") == "text" else 0]
    tags, sneg, loras, stilnamen = _stile(r, args.get("stil") or r.get("standard_stil"))
    figur_info = ""
    if args.get("figur"):
        ftags, figur_info = apply_figur(wf, r, args)
        tags = ", ".join(x for x in (ftags, tags) if x)
    for lo in loras:
        inject_lora(wf, lo["datei"], lo.get("staerke", 0.8), lo.get("ziel"))
    for lo in (args.get("loras") or []):  # spaeter: Charakter-LoRAs
        inject_lora(wf, lo["datei"], lo.get("staerke", 0.8))
    if args.get("extras"):
        etags, enamen = apply_extras(wf, r, args)
        tags = ", ".join(x for x in (tags, etags) if x)
        stilnamen = stilnamen + [f"extra {n}" for n in enamen]
    missing = missing_files(wf)
    if missing:
        raise RuntimeError(f"Rezept {r['name']}: es fehlt noch: " + "; ".join(missing))

    fmt = str(args.get("format") or "").strip().lower()
    fmt = FORMAT_ALIAS.get(fmt, fmt)
    w, h = args.get("width"), args.get("height")
    if fmt and not (w and h):
        if fmt not in FORMATE:
            raise RuntimeError(f"Format '{args.get('format')}' unbekannt. Moeglich: {', '.join(FORMATE)}")
        w, h = FORMATE[fmt]
        if r.get("megapixel"):  # Modelle mit hoeherer Grundaufloesung (z. B. Krea 2: 2 MP)
            f = math.sqrt(float(r["megapixel"]) * 1_000_000 / (w * h))
            w, h = _r16(w * f), _r16(h * f)
    apply_size_args(wf, w, h)
    timeout = HIRES_TIMEOUT if "%ZIEL_W%" in json.dumps(wf) else TIMEOUT_SEC
    vals, size_info = plan_sizes(wf, args, r.get("edit_megapixel"), int(r.get("ziel_min", 1024)),
                                 r.get("groesse_von", "bild"))
    seed = int(args["seed"]) if args.get("seed") not in (None, "") else random.randint(0, 2**48)
    full_prompt = ", ".join(x for x in (tags, prompt) if x)
    negative = ", ".join(x for x in (args.get("negative") or "", sneg) if x)
    if ausschnitt and ausschnitt != "ganzkoerper" and r.get("prompt_art") != "text":
        negative = ", ".join(x for x in (negative, "full body, chibi inset, reference sheet") if x)
    full_prompt, negative, zahl_hinweis = _personenzahl(r, wf, full_prompt, negative, args)
    if zahl_hinweis:
        args["_hinweise"] = args.get("_hinweise", []) + ["Personenzahl – " + zahl_hinweis]
    if r.get("freistellen") == "chroma":   # Hintergrundfarbe, die in der Figur nicht vorkommt
        farbe = "blau" if re.search(r"\bgreen\b|gruen|grün", full_prompt, re.I) else "gruen"
        args["_hintergrund_wert"] = HINTERGRUENDE[farbe][1 if r.get("prompt_art") == "text" else 0]
    fill_workflow(wf, full_prompt, negative, seed, args, vals, pflicht)

    modelle = sorted({n["inputs"].get(MODEL_DIRS[n["class_type"]][0]) for n in wf.values()
                      if n.get("class_type") in ("UNETLoader", "CheckpointLoaderSimple", "ControlNetLoader", "UpscaleModelLoader")})
    lora_list = [f"{n['inputs']['lora_name']} ({n['inputs'].get('strength_model')})" for n in wf.values()
                 if n.get("class_type") in ("LoraLoaderModelOnly", "LoraLoader")]
    started = time.time()
    stat = {"rezept": r["name"], "bereich": r.get("bereich") or bereich, "variante": fname, "modell": modelle,
            "loras": lora_list, "stil": " + ".join(stilnamen) or "ohne", "figur": figur_info or "keine",
            "groesse": ", ".join(size_info), "seed": seed, "start": started}
    status_schreiben(zustand="laeuft", **stat)
    try:
        return _run_recipe_senden(r, args, wf, fname, timeout, started, stat, modelle, lora_list, stilnamen,
                                  figur_info, size_info, seed)
    except Exception as e:
        status_schreiben(zustand="fehler", ende=time.time(), fehler=str(e)[:300], **stat)
        raise


def _run_recipe_senden(r, args, wf, fname, timeout, started, stat, modelle, lora_list, stilnamen,
                       figur_info, size_info, seed):
    log(f"sende Auftrag (Rezept {r['name']}, {fname}) ... ComfyUI wird ggf. erst gestartet")
    # ohne client_id: ComfyUI meldet den Fortschritt dann an alle (z. B. an das Tray-Programm)
    res = http("POST", "/prompt", {"prompt": wf}, timeout=timeout)
    if res.get("node_errors"):
        raise RuntimeError("Workflow-Fehler: " + json.dumps(res["node_errors"])[:800])
    pid = res.get("prompt_id")
    if not pid:
        raise RuntimeError("ComfyUI hat keine prompt_id geliefert: " + json.dumps(res)[:500])

    entry = None
    while time.time() - started < timeout:
        time.sleep(2)
        hist = http("GET", "/history/" + urllib.parse.quote(pid), timeout=30)
        entry = hist.get(pid)
        if entry:
            status = entry.get("status", {})
            if status.get("status_str") == "error":
                msgs = [m for m in status.get("messages", []) if m and m[0] == "execution_error"]
                raise RuntimeError("ComfyUI-Fehler: " + json.dumps(msgs)[:800])
            if status.get("completed") or entry.get("outputs"):
                break
    else:
        raise RuntimeError(f"Zeitlimit {timeout}s erreicht, Bild nicht fertig.")

    out_dir = args.get("save_to") or OUTPUT_DIR
    os.makedirs(out_dir, exist_ok=True)
    saved, content, infos = [], [], []
    for out in entry.get("outputs", {}).values():
        infos += [t for t in out.get("mnz_info", []) if isinstance(t, str)]
        files = out.get("mnz_files", []) + [i for i in out.get("images", []) if i.get("type") in (None, "output")]
        for f in files:
            q = urllib.parse.urlencode({"filename": f["filename"], "subfolder": f.get("subfolder", ""),
                                        "type": f.get("type", "output")})
            try:
                data = http("GET", "/view?" + q, timeout=120, raw=True)
            except RuntimeError as e:
                log("Datei nicht geladen:", f["filename"], e)
                continue
            target = os.path.join(out_dir, f["filename"])
            with open(target, "wb") as fh:
                fh.write(data)
            saved.append(target)
            if f in out.get("images", []):
                content.append({"type": "image", "mimeType": "image/png",
                                "data": base64.b64encode(_chat_image(data)).decode("ascii")})
    if not saved:
        raise RuntimeError("Fertig, aber ComfyUI hat kein Bild ausgegeben (fehlt ein SaveImage-Knoten?).")

    extra = nachbearbeitung(r, args, [p for p in saved if p.lower().endswith(".png")])
    if r.get("nachbearbeitung") == "animation":
        saved = extra
        content = content[:1]
        gif = next((p for p in extra if p.lower().endswith(".gif")), None)
        if gif:
            with open(gif, "rb") as fh:
                content = [{"type": "image", "mimeType": "image/gif", "data": base64.b64encode(fh.read()).decode("ascii")}]
    else:
        saved += extra
    status_schreiben(zustand="fertig", ende=time.time(), dateien=saved, **stat)
    lines = [f"Fertig nach {int(time.time() - started)}s.",
             f"Rezept: {r['name']}" + (f" (Variante {fname})" if fname != r.get("workflow", "workflow.json") else ""),
             "Modell: " + ", ".join(modelle),
             "LoRAs: " + (", ".join(lora_list) or "keine"),
             "Stil: " + (" + ".join(stilnamen) or "ohne"),
             "Figur: " + (figur_info or "keine"),
             "Groesse: " + ", ".join(size_info),
             f"Seed: {seed}"]
    if infos:
        lines.append("Malen nach Zahlen: " + " | ".join(infos))
    if args.get("_animation_hinweise"):
        lines.append("Animation: " + " | ".join(args["_animation_hinweise"]))
    if args.get("_hinweise"):
        lines.append("Hinweis: " + " | ".join(args["_hinweise"]))
    lines.append("Gespeichert:\n" + "\n".join(saved))
    lines.append("Bitte dem Nutzer Rezept, Modell, LoRAs, Figur, Stil, Groesse und Seed nennen.")
    return [{"type": "text", "text": "\n".join(lines)}] + content


# ---------------------------------------------------------------- Malen nach Zahlen (vorhandenes Bild)

def image_to_mnz(args):
    path = (args.get("bild") or "").strip().strip('"')
    if not path or not os.path.isfile(path):
        raise RuntimeError(f"Bild nicht gefunden: {path}")
    if not os.path.isfile(os.path.join(MNZ_DIR, "malen_nach_zahlen.py")):
        raise RuntimeError(f"malen_nach_zahlen.py nicht gefunden in {MNZ_DIR}")
    if MNZ_DIR not in sys.path:  # Python laeuft mit -I, daher Pfad selbst eintragen
        sys.path.insert(0, MNZ_DIR)
    import malen_nach_zahlen as mnz
    pal = args.get("palette")
    if pal and pal != "keine" and not os.path.isfile(pal):
        pal = os.path.join(MNZ_DIR, "paletten", pal if pal.endswith(".json") else pal + ".json")
    res = mnz.convert(path, args.get("save_to"), int(args.get("farben") or 20), args.get("detail") or "fein",
                      None if pal in (None, "", "keine") else pal, args.get("titel"))
    f = res["dateien"]
    text = (f"Rezept: werkzeug-malen_nach_zahlen\nMalen nach Zahlen fertig: {res['flaechen']} Flaechen, "
            f"{res['farben']} Farben.\nOrdner: {res['ordner']}\nDrucken: {f['pdf']}\nPalette: "
            + ", ".join(f"{r['nr']}={r['name']} {r['hex']}" for r in res["palette"]))
    content = [{"type": "text", "text": text}]
    for k in ("vorlage", "vorschau", "palette"):
        with open(f[k], "rb") as fh:
            content.append({"type": "image", "mimeType": "image/png",
                            "data": base64.b64encode(_chat_image(fh.read())).decode("ascii")})
    return content


# ---------------------------------------------------------------- Sticker animieren (ohne KI)

def sticker_animieren(args):
    if HERE not in sys.path:  # Python laeuft mit -I, daher Pfad selbst eintragen
        sys.path.insert(0, HERE)
    import sticker_animation as sa
    bild = (args.get("bild") or "").strip().strip('"')
    if not os.path.isfile(bild):
        raise RuntimeError(f"Bild nicht gefunden: {bild}")
    formate = [x.strip().lower() for x in str(args.get("formate") or "webm,gif,webp").split(",") if x.strip()]
    erg, hinw = sa.animieren(bild, (args.get("art") or "huepfen").lower(), args.get("dauer") or 2.0, formate,
                             args.get("save_to"), ffmpeg=_pfad(S.get("ffmpeg"), r"..\Tools\ffmpeg\bin\ffmpeg.exe"))
    text = ("Rezept: werkzeug-sticker_animiert\nBewegung: " + (args.get("art") or "huepfen")
            + "\nGespeichert:\n" + "\n".join(erg.values()) + ("\n" + "\n".join(hinw) if hinw else ""))
    content = [{"type": "text", "text": text}]
    if erg.get("gif"):
        with open(erg["gif"], "rb") as fh:
            content.append({"type": "image", "mimeType": "image/gif", "data": base64.b64encode(fh.read()).decode("ascii")})
    return content


# ---------------------------------------------------------------- Rezeptliste

def rezepte_liste(args):
    rez = load_rezepte()
    bereich = (args.get("bereich") or "").strip().lower()
    zeilen = []
    for r in sorted(rez.values(), key=lambda x: (x.get("bereich", ""), x["name"])):
        if bereich and r.get("bereich") != bereich:
            continue
        try:
            fehlt = missing_files(load_wf(r, r.get("workflow", "workflow.json")))
        except RuntimeError as e:
            fehlt = [str(e)]
        status = "bereit" if not fehlt else "fehlt: " + "; ".join(fehlt)
        if r.get("_aus"):
            status = "ausgeschaltet (Local KI Manager)"
        elif r.get("status") == "geplant":
            status = "geplant"
        zeilen.append(f"- {r['name']} [{r.get('bereich')}] {r.get('titel', '')} -> {status}")
    return [{"type": "text", "text": "\n".join(zeilen) or "Keine Rezepte gefunden."}]


# ---------------------------------------------------------------- MCP-Werkzeuge

BASE_PROPS = {
    "prompt": {"type": "string", "description": "Bildbeschreibung bzw. Anweisung (Englisch)"},
    "rezept": {"type": "string", "description": "Voller Rezeptname oder Namensteile (z. B. 'illustrious', "
                                                "'anima high', '4k'). Leer = Standard des Bereichs"},
    "stil": {"type": "string", "description": "Stil(e) aus der Stil-Tabelle, mehrere mit + (z. B. 'chibi+kemonomimi')"},
    "format": {"type": "string", "description": "quadrat, hoch, quer, 16:9, 9:16 oder 21:9"},
    "negative": {"type": "string", "description": "Was nicht im Bild sein soll"},
    "width": {"type": "integer", "description": "Breite in Pixeln (statt format)"},
    "height": {"type": "integer", "description": "Hoehe in Pixeln (statt format)"},
    "seed": {"type": "integer", "description": "Fester Seed fuer reproduzierbare Bilder"},
    "save_to": {"type": "string", "description": "Optionaler Zielordner (absoluter Pfad)"},
}
OPT_PROPS = {
    "zielgroesse": {"type": "integer", "description": "Nur Stufe high: lange Bildseite in Pixeln (2048-8192, Standard 4096)"},
    "bild": {"type": "string", "description": "Eingabebild: absoluter Pfad auf dem PC mit ComfyUI, ODER 'upload:<name>' "
                                              "(vorher per POST /hochladen geschickt, z. B. vom Notebook), ODER "
                                              "http(s)-Link, ODER Data-URL/Base64. Liegt das Bild auf einem anderen "
                                              "Rechner, erst hochladen: curl -H \"Authorization: Bearer $env:LLAMA_SWAP_KEY\" "
                                              "--data-binary \"@datei.png\" \"<MCP-Adresse ohne /mcp>/hochladen?name=datei.png\" "
                                              "-> Antwort enthaelt den Wert fuer bild"},
    "staerke": {"type": "number", "description": "Wie stark veraendert/nachgeschliffen wird (0.15-0.6)"},
    "beschreibung": {"type": "string", "description": "Anima-Tags des Ergebnisses fuer den Nachschliff"},
    "farben": {"type": "integer", "description": "Malen nach Zahlen: Anzahl Farben (12 einfach, 20 Standard, 30 sehr detailreich)"},
    "detail": {"type": "string", "enum": ["grob", "mittel", "fein", "sehr-fein"], "description": "Malen nach Zahlen: Detailstufe"},
    "palette": {"type": "string", "description": "Malen nach Zahlen: eigene Farbpalette, z. B. acryl-24-beispiel"},
    "titel": {"type": "string", "description": "Malen nach Zahlen: Titel auf den Druckseiten"},
    "bild2": {"type": "string", "description": "Zweites Bild (Mehrfach-Referenz), Angabe wie bei bild"},
    "ausgabe": {"type": "string", "description": "Zusatzformate, kommagetrennt: png, webp, ico, emoji. Sticker "
                                                 "haben immer PNG + WebP 512 px (normaler Telegram-Sticker, auch wenn "
                                                 "der Nutzer 'Emoji' sagt). emoji (100x100 px) NUR, wenn ausdruecklich ein "
                                                 "Telegram-Emoji-Set bzw. Premium-Emoji verlangt wird."},
    "ausschnitt": {"type": "string", "enum": ["ganzkoerper", "oberkoerper", "schulter", "kopf"],
                   "description": "Bildausschnitt: ganzkoerper (Standard), oberkoerper (ab Taille), schulter "
                                  "(Kopf und Schultern, z. B. Emoji-Sticker/Profilbild), kopf (nur Gesicht). Den Ausschnitt "
                                  "hier setzen und im Prompt nicht widersprechen."},
    "cm": {"type": "number", "description": "Druckgroesse der langen Seite in cm (300 dpi), z. B. 8"},
    "varianten": {"type": "string", "description": "Sticker-Set: Gefuehle/Posen kommagetrennt, z. B. 'happy, sad, "
                                                   "angry, thumbs up' (je Variante ein Sticker, max. 16)"},
}


def build_tools():
    rez = load_rezepte()
    bereiche = load_bereiche()
    tools = []
    for key, b in bereiche.items():
        pool = [r for r in rez.values() if r.get("bereich") == key and r.get("status") != "geplant"]
        bereit = []
        for r in pool:
            try:
                if not missing_files(load_wf(r, r.get("workflow", "workflow.json"))):
                    bereit.append(r)
            except RuntimeError:
                pass
        if not bereit:
            continue
        bereit.sort(key=lambda r: (not r.get("standard"), r["name"]))
        lines = [b.get("beschreibung", ""), "",
                 "Rezepte (Parameter rezept = voller Name oder Namensteile; * = Standard, wenn nichts passt):"]
        hinweise, stile, props = {}, set(), dict(BASE_PROPS)
        for r in bereit:
            star = "*" if r.get("standard") else ""
            extra = f" Nicht fuer: {r['nicht_fuer']}" if r.get("nicht_fuer") else ""
            lines.append(f"- {r['name']}{star}: {r.get('wofuer', '')}{extra}")
            if r.get("prompt_hinweis"):
                hinweise.setdefault(r["prompt_hinweis"], []).append(r.get("modell", r["name"]))
            stile |= set((r.get("stile") or {}).keys())
            text = json.dumps(_load_json(os.path.join(r["_ordner"], r.get("workflow", "workflow.json"))) or {})
            for alt in (r.get("workflow_bei") or {}).values():
                if not alt.startswith("!"):
                    text += json.dumps(_load_json(os.path.join(r["_ordner"], alt)) or {})
            if r.get("stufe") == "high" or "%ZIEL_W%" in text:
                props["zielgroesse"] = OPT_PROPS["zielgroesse"]
            if "%BILD%" in text:
                props["bild"] = OPT_PROPS["bild"]
            if "%BILD2%" in text:
                props["bild2"] = OPT_PROPS["bild2"]
            if r.get("nachbearbeitung"):
                props["ausgabe"] = OPT_PROPS["ausgabe"]
            if r.get("druck"):
                props["cm"] = OPT_PROPS["cm"]
            if r.get("varianten"):
                props["varianten"] = OPT_PROPS["varianten"]
            if r.get("ausschnitt"):
                props["ausschnitt"] = OPT_PROPS["ausschnitt"]
            if "%STAERKE" in text:
                props["staerke"] = OPT_PROPS["staerke"]
            if "%BESCHREIBUNG%" in text:
                props["beschreibung"] = OPT_PROPS["beschreibung"]
            if "MalenNachZahlen" in text:
                for k in ("farben", "detail", "palette", "titel"):
                    props[k] = OPT_PROPS[k]
            for cond in (r.get("workflow_bei") or {}):
                p, _, v = cond.partition("=")
                props.setdefault(p, {"type": "string", "description": f"Variante ({p})"})
                props[p]["description"] = props[p]["description"].rstrip(")") + f", {v})"
        if hinweise:
            lines.append("Prompt-Regeln (Prompt immer Englisch):")
            for text, mods in hinweise.items():
                lines.append(f"- {'/'.join(sorted(set(mods)))}: {text}")
        figs = [f for f in load_figuren().values() if key != "nsfw" or f.get("erwachsen")]
        if figs:
            props["figur"] = {"type": "string", "description": "Figur (Charakter-LoRA) aus dem Figuren-Ordner, "
                              "mehrere in einem Bild mit Komma (z. B. 'figur_a, figur_b'): "
                              + ", ".join(f"{f['name']} = {f.get('anzeige', '')}" for f in figs)}
            props["outfit"] = {"type": "string", "description": "Outfit der Figur (Standard 'standard', 'keins' = "
                               "Kleidung frei im Prompt)"}
            lines.append("Figuren (Parameter figur, Ausloesewoerter werden automatisch gesetzt): "
                         + ", ".join(f["name"] for f in figs))
        fams = {familie(r) for r in bereit}
        extras = []
        for x in load_extras().values():
            hat = sorted(f for f, l in (x.get("loras") or {}).items() if f in fams and lora_vorhanden(l.get("datei", "")))
            if hat or x.get("tags"):
                art = EXTRA_ARTEN.get(x.get("art", ""), x.get("art", ""))
                extras.append(f"{x['name']} ({art}" + (f", nur {'/'.join(hat)}" if hat and len(hat) < len(fams) else "")
                              + (f": {x['beschreibung']}" if x.get("beschreibung") else "") + ")")
        if extras:
            props["extras"] = {"type": "string", "description": "Zusatz-LoRAs (Kleidung, Pose, Gebaeude, Stil ...), mehrere mit "
                               "Komma. Nur nehmen, wenn der Nutzer so etwas will; Ausloesewoerter kommen automatisch. "
                               "'nur X' = gibt es nur fuer Rezepte der Familie X: " + "; ".join(extras)}
            lines.append("Extras (Parameter extras): " + "; ".join(extras))
        if stile:
            lines.append("Stile (Parameter stil): " + ", ".join(sorted(stile)))
        else:
            props.pop("stil", None)
        lines.append(b.get("auswahl", "Nennt der Nutzer ein Modell, einen Zweck oder ein Rezept, genau das nehmen. "
                                       "Sonst selbst das passendste Rezept waehlen."))
        lines.append("Personenzahl: Bittet der Nutzer um EINE Person/Figur, genau eine erzeugen (Tags: 1girl bzw. 1boy + solo; "
                     "Saetze: 'a single woman, alone'). Nennt er mehrere oder zaehlt Personen auf, die Zahl angeben "
                     "(2girls / 1girl, 1boy / 3girls bzw. 'two women', 'three friends') und jede Person einzeln beschreiben.")
        lines.append("Nach dem Bild dem Nutzer Rezept, Modell, LoRAs, Stil, Groesse und Seed nennen. "
                     "Dauert inkl. Laden 1-5 Minuten (high laenger). Waehrend der Erzeugung keine weiteren Anfragen.")
        required = ["prompt"] if all(r.get("prompt_pflicht", True) for r in bereit) else []
        tools.append({"name": b.get("werkzeug", "bild_" + key), "_bereich": key,
                      "description": "\n".join(lines),
                      "inputSchema": {"type": "object", "properties": props, "required": required}})
    tools.append({"name": "malen_nach_zahlen_aus_bild", "_bereich": None,
                  "description": ("Rezept werkzeug-malen_nach_zahlen: macht aus einem vorhandenen Bild (Parameter bild) "
                                  "eine Malen-nach-Zahlen-Vorlage mit Farbpalette, Vorschau und PDF. Ohne ComfyUI, "
                                  "dauert Sekunden."),
                  "inputSchema": {"type": "object", "properties": {
                      "bild": OPT_PROPS["bild"], "farben": OPT_PROPS["farben"], "detail": OPT_PROPS["detail"],
                      "palette": OPT_PROPS["palette"], "titel": OPT_PROPS["titel"],
                      "save_to": {"type": "string", "description": "Zielordner (Standard: BILDNAME_mnz neben dem Bild)"}},
                      "required": ["bild"]}})
    tools.append({"name": "sticker_animieren", "_bereich": None,
                  "description": ("Rezept werkzeug-sticker_animiert: macht aus einem freigestellten Sticker (PNG mit "
                                  "Transparenz, Parameter bild) einen animierten Sticker als nahtlose Schleife. Ohne KI, "
                                  "dauert Sekunden. Ausgabe: webm (Telegram-Videosticker), gif, webp (animiert)."),
                  "inputSchema": {"type": "object", "properties": {
                      "bild": OPT_PROPS["bild"],
                      "art": {"type": "string", "enum": ["huepfen", "wackeln", "pulsieren", "schweben"],
                              "description": "Bewegung (Standard huepfen)"},
                      "dauer": {"type": "number", "description": "Sekunden, 0.5-3 (Standard 2)"},
                      "formate": {"type": "string", "description": "Kommagetrennt: webm, gif, webp (Standard alle)"},
                      "save_to": {"type": "string", "description": "Zielordner (Standard: neben dem Bild)"}},
                      "required": ["bild"]}})
    tools.append({"name": "figuren_liste", "_bereich": None,
                  "description": "Listet die Figuren (Charakter-LoRAs) mit passenden Modellfamilien, Outfits und Status.",
                  "inputSchema": {"type": "object", "properties": {}}})
    tools.append({"name": "rezepte_liste", "_bereich": None,
                  "description": "Listet alle Bild-Rezepte mit Bereich und Status (bereit / was noch fehlt).",
                  "inputSchema": {"type": "object", "properties": {
                      "bereich": {"type": "string", "description": "Optional nur dieser Bereich"}}}})
    return tools


def handle(msg):
    method = msg.get("method")
    if method == "initialize":
        version = msg.get("params", {}).get("protocolVersion") or "2025-06-18"
        return {"protocolVersion": version, "capabilities": {"tools": {}}, "serverInfo": SERVER_INFO}
    if method == "ping":
        return {}
    if method == "tools/list":
        return {"tools": [{k: v for k, v in t.items() if not k.startswith("_")} for t in build_tools()]}
    if method == "tools/call":
        params = msg.get("params", {})
        name, args = params.get("name"), dict(params.get("arguments") or {})
        try:
            for k in ("bild", "bild2"):   # Upload-Name, Link oder Base64 -> Pfad auf diesem PC
                if args.get(k):
                    args[k] = bild_aufloesen(args[k])
            if name == "malen_nach_zahlen_aus_bild":
                return {"content": image_to_mnz(args), "isError": False}
            if name == "rezepte_liste":
                return {"content": rezepte_liste(args), "isError": False}
            if name == "figuren_liste":
                return {"content": figuren_liste(args), "isError": False}
            if name == "sticker_animieren":
                return {"content": sticker_animieren(args), "isError": False}
            bereiche = load_bereiche()
            key = next((k for k, b in bereiche.items() if b.get("werkzeug", "bild_" + k) == name), None)
            if key is None:
                raise RuntimeError(f"Unbekanntes Werkzeug: {name}")
            return {"content": run_recipe(key, args), "isError": False}
        except Exception as e:
            log("Fehler:", e)
            return {"content": [{"type": "text", "text": f"Fehler: {e}"}], "isError": True}
    raise KeyError(method)


def antwort(msg):
    """Eine JSON-RPC-Nachricht beantworten; None bei Benachrichtigungen und Antworten des Clients."""
    if not isinstance(msg, dict) or "id" not in msg or "method" not in msg:
        return None
    try:
        return {"jsonrpc": "2.0", "id": msg["id"], "result": handle(msg)}
    except KeyError:
        return {"jsonrpc": "2.0", "id": msg["id"],
                "error": {"code": -32601, "message": f"Method not found: {msg.get('method')}"}}
    except Exception as e:
        log("Fehler:", e)
        return {"jsonrpc": "2.0", "id": msg["id"], "error": {"code": -32603, "message": str(e)[:500]}}


def send(obj):
    sys.stdout.buffer.write((json.dumps(obj, ensure_ascii=False) + "\n").encode("utf-8"))
    sys.stdout.buffer.flush()


def stdio_dienst():
    log(f"bereit. weg={WEG} comfy={COMFY} rezepte={REZEPT_DIR} key={'ja' if KEY else 'nein'}")
    for line in sys.stdin.buffer:
        line = line.strip()
        if not line:
            continue
        try:
            msg = json.loads(line.decode("utf-8"))
        except ValueError:
            send({"jsonrpc": "2.0", "id": None, "error": {"code": -32700, "message": "Parse error"}})
            continue
        a = antwort(msg)
        if a:
            send(a)


# ---------------------------------------------------------------- HTTP-Dienst

def download_links(result, basis):
    """Gespeicherte Dateien im Bilder-Ordner als Download-Adressen anhaengen (fuer das Notebook)."""
    content = result.get("content") if isinstance(result, dict) else None
    if not content:
        return
    root = os.path.abspath(OUTPUT_DIR)
    muster = re.compile(re.escape(root) + r"[\\/][^\r\n|]*", re.I)
    urls = []
    for c in list(content):
        if c.get("type") != "text":
            continue
        for treffer in muster.findall(c.get("text", "")):
            p = treffer.strip().rstrip(".,;)")
            if os.path.isfile(p):
                url = basis + "/bilder/" + urllib.parse.quote(os.path.relpath(p, root).replace(os.sep, "/"))
                if url not in urls:
                    urls.append(url)
    if urls:
        content.append({"type": "text", "text": "Download (auch vom Notebook; der Browser fragt nach einer Anmeldung: "
                                                "Benutzer beliebig, Passwort = API-Key):\n" + "\n".join(urls)})


def _comfy_fortschritt():
    """ComfyUI-Fortschritt, den der Local KI Manager schreibt (comfy_fortschritt.json); None wenn alt/fehlt."""
    try:
        f = _load_json(os.path.join(HERE, "comfy_fortschritt.json"), None)
    except Exception:   # wird gerade geschrieben
        return None
    if not isinstance(f, dict) or time.time() - float(f.get("zeit") or 0) > 10:
        return None
    return f


def _fortschritt_text(f, sek):
    if not f:
        return f"läuft seit {sek} s"
    if f.get("comfy") == "aus":
        return f"ComfyUI wird gestartet … ({sek} s)"
    if f.get("comfy") == "lädt":
        return f"ComfyUI lädt … ({sek} s)"
    if f.get("rechnet") and f.get("schritt") is not None and f.get("max"):
        teil = f" · Teil {f['durchgang']}" if (f.get("durchgang") or 0) > 1 else ""
        warte = f" · {f['wartend']} weitere in der Warteschlange" if f.get("wartend") else ""
        return f"Schritt {f['schritt']}/{f['max']}{teil}{warte} · {sek} s"
    if f.get("rechnet"):
        return f"rechnet … ({sek} s)"
    return f"bereitet vor … ({sek} s)"


def http_dienst(host, port):
    import hmac
    import mimetypes
    import shutil
    from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

    mimetypes.add_type("image/webp", ".webp")
    mimetypes.add_type("video/webm", ".webm")
    if not MCP_KEY and host not in ("127.0.0.1", "localhost"):
        log("Kein API-Key (LLAMA_SWAP_KEY) gefunden - ohne Key nur auf diesem PC erreichbar (127.0.0.1).")
        host = "127.0.0.1"

    def key_ok(headers):
        if not MCP_KEY:
            return True
        art, _, wert = (headers.get("Authorization") or "").strip().partition(" ")
        if art.lower() == "bearer":
            k = wert.strip()
        elif art.lower() == "basic":   # Browser-Anmeldung: Benutzer egal, Passwort = Key
            try:
                k = base64.b64decode(wert.strip()).decode("utf-8", "replace").partition(":")[2]
            except ValueError:
                return False
        else:
            return False
        return hmac.compare_digest(k.encode("utf-8"), MCP_KEY.encode("utf-8"))

    class Handler(BaseHTTPRequestHandler):
        server_version = "comfy-mcp/" + SERVER_INFO["version"]

        def log_message(self, fmt, *a):
            if not self.path.startswith("/gesund"):
                log(self.address_string(), fmt % a)

        def _senden(self, code, daten=b"", typ="application/json; charset=utf-8", extra=None):
            self.send_response(code)
            self.send_header("Content-Type", typ)
            self.send_header("Content-Length", str(len(daten)))
            for k, v in (extra or {}).items():
                self.send_header(k, v)
            self.end_headers()
            if daten:
                self.wfile.write(daten)

        def _json(self, code, obj, extra=None):
            self._senden(code, json.dumps(obj, ensure_ascii=False).encode("utf-8"), extra=extra)

        def _verweigert(self, browser=False):
            art = 'Basic realm="LokalKI Bild-MCP", charset="UTF-8"' if browser else "Bearer"
            self._json(401, {"fehler": "API-Key fehlt oder ist falsch"}, {"WWW-Authenticate": art})

        def _basis(self):
            return "http://" + (self.headers.get("Host") or f"127.0.0.1:{port}")

        def _origin_ok(self):
            # Schutz gegen fremde Webseiten (DNS-Rebinding): nur ohne Origin oder vom eigenen Rechner/Host
            o = self.headers.get("Origin")
            if not o:
                return True
            h = (urllib.parse.urlparse(o).hostname or "").lower()
            eigen = (urllib.parse.urlparse("http://" + (self.headers.get("Host") or "")).hostname or "").lower()
            return h in ("127.0.0.1", "localhost", "::1") or (h and h == eigen)

        def do_GET(self):
            pfad = urllib.parse.urlparse(self.path).path
            if pfad == "/gesund":
                return self._json(200, {"ok": True, "name": SERVER_INFO["name"], "version": SERVER_INFO["version"],
                                        "key": bool(MCP_KEY)})
            if pfad == "/mcp":   # keine vom Server angestossenen Nachrichten
                return self._senden(405, extra={"Allow": "POST"})
            if pfad.startswith("/bilder/"):
                if not key_ok(self.headers):
                    return self._verweigert(browser=True)
                return self._datei(urllib.parse.unquote(pfad[len("/bilder/"):]))
            self._json(404, {"fehler": "Unbekannte Adresse. Moeglich: POST /mcp, POST /hochladen, GET /bilder/..."})

        def do_DELETE(self):
            self._senden(405, extra={"Allow": "POST"})

        def _datei(self, rel):
            root = os.path.realpath(OUTPUT_DIR)
            p = os.path.realpath(os.path.join(root, rel.replace("/", os.sep)))
            try:
                drin = os.path.commonpath([root, p]) == root
            except ValueError:   # anderes Laufwerk
                drin = False
            if not drin or not os.path.isfile(p):
                return self._json(404, {"fehler": "Datei nicht gefunden"})
            typ = mimetypes.guess_type(p)[0] or "application/octet-stream"
            self.send_response(200)
            self.send_header("Content-Type", typ)
            self.send_header("Content-Length", str(os.path.getsize(p)))
            self.send_header("Content-Disposition",
                             "inline; filename*=UTF-8''" + urllib.parse.quote(os.path.basename(p)))
            self.end_headers()
            with open(p, "rb") as f:
                shutil.copyfileobj(f, self.wfile)

        def do_POST(self):
            teile = urllib.parse.urlparse(self.path)
            if teile.path not in ("/mcp", "/hochladen"):
                return self._json(404, {"fehler": "Unbekannte Adresse"})
            if not self._origin_ok():
                return self._json(403, {"fehler": "Fremde Herkunft (Origin) abgelehnt"})
            if not key_ok(self.headers):
                return self._verweigert()
            laenge = int(self.headers.get("Content-Length") or 0)
            if laenge > MAX_UPLOAD * 2:
                return self._json(413, {"fehler": "Anfrage zu gross"})
            body = self.rfile.read(laenge) if laenge else b""
            if teile.path == "/hochladen":
                return self._hochladen(body, teile.query)
            try:
                msg = json.loads(body.decode("utf-8"))
            except ValueError:
                return self._json(400, {"jsonrpc": "2.0", "id": None,
                                        "error": {"code": -32700, "message": "Parse error"}})
            if isinstance(msg, list):   # mehrere Nachrichten auf einmal
                liste = [a for a in (self._antwort(m) for m in msg) if a]
                return self._json(200, liste) if liste else self._senden(202)
            if not isinstance(msg, dict) or "id" not in msg or "method" not in msg:
                return self._senden(202)   # Benachrichtigung (z. B. notifications/initialized)
            if msg.get("method") == "tools/call" and "text/event-stream" in (self.headers.get("Accept") or ""):
                return self._stream(msg)
            self._json(200, self._antwort(msg))

        def _antwort(self, msg):
            a = antwort(msg)
            if a and "result" in a and msg.get("method") == "tools/call":
                try:
                    download_links(a["result"], self._basis())
                except Exception as e:
                    log("Download-Links:", e)
            return a

        def _sse(self, obj):
            self.wfile.write(("event: message\ndata: " + json.dumps(obj, ensure_ascii=False) + "\n\n").encode("utf-8"))
            self.wfile.flush()

        def _stream(self, msg):
            """Bildauftrag als Event-Stream: alle 15 s ein Lebenszeichen, damit die Verbindung nicht abreisst."""
            self.send_response(200)
            self.send_header("Content-Type", "text/event-stream")
            self.send_header("Cache-Control", "no-cache")
            self.end_headers()
            erg = {}
            t = threading.Thread(target=lambda: erg.setdefault("a", self._antwort(msg)), daemon=True)
            t.start()
            token = ((msg.get("params") or {}).get("_meta") or {}).get("progressToken")
            start, n, letzt, gesendet = time.time(), 0, None, 0.0
            while True:
                t.join(2)
                if not t.is_alive():
                    break
                try:
                    if token is not None:
                        # ComfyUI-Fortschritt vom Local KI Manager (Schritt x/y, Teil, Warteschlange) mitschicken
                        f = _comfy_fortschritt()
                        sek = int(time.time() - start)
                        stand = (f.get("comfy"), f.get("schritt"), f.get("max"), f.get("durchgang"), f.get("wartend")) if f else None
                        if stand != letzt or time.time() - gesendet >= 15:
                            n += 1
                            params = {"progressToken": token, "progress": n, "message": _fortschritt_text(f, sek), "sekunden": sek}
                            if f:
                                params.update({k: f.get(k) for k in ("comfy", "schritt", "max", "durchgang", "wartend")})
                            self._sse({"jsonrpc": "2.0", "method": "notifications/progress", "params": params})
                            letzt, gesendet = stand, time.time()
                    elif time.time() - gesendet >= 15:
                        self.wfile.write(b": laeuft\n\n")
                        self.wfile.flush()
                        gesendet = time.time()
                except OSError:
                    log("Verbindung abgebrochen - der Auftrag laeuft trotzdem zu Ende")
                    t.join()
                    return
            a = erg.get("a") or {"jsonrpc": "2.0", "id": msg["id"],
                                 "error": {"code": -32603, "message": "Keine Antwort erzeugt"}}
            try:
                self._sse(a)
            except OSError:
                log("Ergebnis nicht zugestellt (Verbindung weg)")

        def _hochladen(self, body, query):
            typ = self.headers.get("Content-Type") or ""
            name = (urllib.parse.parse_qs(query).get("name") or [self.headers.get("X-Dateiname") or "bild.png"])[0]
            daten = body
            if typ.lower().startswith("multipart/form-data"):
                from email import policy
                from email.parser import BytesParser
                teil_msg = BytesParser(policy=policy.HTTP).parsebytes(
                    b"Content-Type: " + typ.encode("latin-1") + b"\r\n\r\n" + body)
                daten = None
                for teil in (teil_msg.iter_parts() if teil_msg.is_multipart() else []):
                    if teil.get_filename() or teil.get_content_type().startswith("image/"):
                        daten = teil.get_payload(decode=True)
                        name = teil.get_filename() or name
                        break
                if daten is None:
                    return self._json(400, {"fehler": "Kein Bild im Formular (Feld mit Datei fehlt)"})
            try:
                datei = upload_speichern(daten, name)
            except RuntimeError as e:
                return self._json(400, {"fehler": str(e)})
            log("hochgeladen:", datei, f"{len(daten) // 1024} KB")
            self._json(200, {"bild": "upload:" + datei, "groesse": len(daten),
                             "hinweis": "Beim Bild-Werkzeug als Parameter bild angeben."})

    class Server(ThreadingHTTPServer):
        daemon_threads = True
        allow_reuse_address = False   # Windows: sonst koennten zwei Dienste denselben Port belegen

    try:
        srv = Server((host, port), Handler)
    except OSError as e:
        log(f"Port {port} nicht verfuegbar ({e}). Laeuft der Dienst schon?")
        sys.exit(2)
    log(f"HTTP bereit: http://{host}:{port}/mcp  key={'ja' if MCP_KEY else 'nein'} weg={WEG} comfy={COMFY} "
        f"rezepte={REZEPT_DIR}")
    try:
        srv.serve_forever()
    except KeyboardInterrupt:
        pass


def main():
    a = sys.argv[1:]
    if "--verwaltung" in a:   # fuer den Local KI Manager (Fenster "Bilder & Rezepte")
        sys.stdout.buffer.write(json.dumps(verwaltung(), ensure_ascii=False).encode("utf-8"))
        return
    if "--fehlende-modelle" in a:   # aeltere Manager-Versionen ("Bildmodelle laden …")
        sys.stdout.buffer.write(json.dumps(fehlende_modelle(), ensure_ascii=False).encode("utf-8"))
        return
    if "--http" in a:
        def wert(name, standard):
            return a[a.index(name) + 1] if name in a and a.index(name) + 1 < len(a) else standard
        return http_dienst(wert("--host", "0.0.0.0"), int(wert("--port", HTTP_PORT)))
    stdio_dienst()


if __name__ == "__main__":
    main()
