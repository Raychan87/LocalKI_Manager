"""figur_einrichten.py - neue Charakter-LoRA als Figur fuer comfy-mcp einrichten.

LoRA-Datei (.safetensors) auf Figur-einrichten.bat ziehen. Das Skript
  1. sucht die Datei per Pruefsumme auf Civitai (Name, Basismodell, Ausloesewoerter),
  2. liest sonst die Angaben aus der Datei selbst (Trainings-Tags),
  3. fragt kurz nach Kurzname, Anzeigename und Ausloesewoertern,
  4. verschiebt die Datei nach ComfyUI\\ComfyUI\\models\\loras\\figuren\\<name>-<Familie>.safetensors
  5. und legt comfy-mcp\\figuren\\<name>\\figur.json an (oder ergaenzt eine vorhandene Figur um diese Familie).
Danach den MCP in VS Code einmal neu starten.
"""
import hashlib
import json
import os
import re
import shutil
import struct
import sys
import urllib.error
import urllib.request

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)

FAMILIEN = {"anima": "Anima", "illustrious": "Illus", "pony": "Pony"}   # Familie -> Dateiendung


def einstellungen():
    def lade(p):
        try:
            with open(p, encoding="utf-8-sig") as f:
                return json.load(f)
        except (OSError, ValueError):
            return {}
    s = lade(os.path.join(HERE, "einstellungen.json"))
    lokal = lade(os.path.join(HERE, "einstellungen.lokal.json"))
    for k, v in lokal.items():
        if isinstance(v, dict) and isinstance(s.get(k), dict):
            s[k].update(v)
        else:
            s[k] = v
    o = s.get("ordner", {})
    pfad = lambda v, d: os.path.normpath(os.path.join(HERE, (v or d).replace("\\", os.sep)))
    return pfad(o.get("comfyui"), r"..\Tools\ComfyUI\ComfyUI"), pfad(o.get("figuren"), "figuren")


def frage(text, vorgabe=""):
    t = input(f"  {text}" + (f" [{vorgabe}]" if vorgabe else "") + ": ").strip()
    return t or vorgabe


def ja(text, vorgabe=False):
    t = input(f"  {text} ({'J/n' if vorgabe else 'j/N'}): ").strip().lower()
    return vorgabe if not t else t in ("j", "ja", "y", "yes")


def sha256(pfad):
    h = hashlib.sha256()
    with open(pfad, "rb") as f:
        for block in iter(lambda: f.read(1 << 22), b""):
            h.update(block)
    return h.hexdigest()


def civitai(hashwert):
    url = f"https://civitai.com/api/v1/model-versions/by-hash/{hashwert}"
    try:
        req = urllib.request.Request(url, headers={"User-Agent": "Local_KI_Manager"})
        with urllib.request.urlopen(req, timeout=20) as r:
            return json.loads(r.read().decode("utf-8"))
    except urllib.error.HTTPError as e:
        if e.code != 404:
            print(f"  Civitai antwortet mit Fehler {e.code}.")
    except (urllib.error.URLError, OSError, ValueError) as e:
        print(f"  Civitai nicht erreichbar ({e}).")
    return None


def datei_metadaten(pfad):
    """Metadaten aus dem safetensors-Kopf (Trainingsprogramme schreiben dort Basismodell und Tags hinein)."""
    try:
        with open(pfad, "rb") as f:
            n = struct.unpack("<Q", f.read(8))[0]
            if n > 50_000_000:
                return {}
            return json.loads(f.read(n)).get("__metadata__", {}) or {}
    except (OSError, ValueError, struct.error):
        return {}


def familie_raten(text):
    t = (text or "").lower()
    if "pony" in t:
        return "pony"
    if "illustrious" in t or "noob" in t:
        return "illustrious"
    if "anima" in t or "cosmos" in t:
        return "anima"
    return None


def top_tags(meta, anzahl=10):
    try:
        freq = json.loads(meta.get("ss_tag_frequency") or "{}")
    except ValueError:
        return []
    summe = {}
    for gruppe in freq.values():
        for tag, n in gruppe.items():
            summe[tag.strip()] = summe.get(tag.strip(), 0) + int(n)
    return [t for t, _ in sorted(summe.items(), key=lambda x: -x[1])[:anzahl]]


def kurzname(text):
    t = re.sub(r"\((.*?)\)|\[.*?\]", " ", text or "").lower()
    t = re.sub(r"lora|illustrious|illus|noobai|noob|pony|anima|xl|sdxl|v\d+(\.\d+)*|version", " ", t)
    woerter = [w for w in re.split(r"[^a-z0-9]+", t) if len(w) > 1]
    return (woerter[-1] if woerter else "figur")[:20]


def einrichten(pfad, comfy_dir, figur_dir):
    print("\n" + "=" * 70)
    print(f"  Datei: {pfad}")
    print("  Pruefsumme wird berechnet ...")
    info = civitai(sha256(pfad))
    meta = datei_metadaten(pfad)

    modellname, basis, trigger, quelle = "", "", [], ""
    if info:
        m = info.get("model") or {}
        if m.get("poi"):
            print("  Diese LoRA zeigt laut Civitai eine reale Person. Sie wird nicht eingerichtet.")
            return
        if (m.get("type") or "").upper() not in ("", "LORA", "LOCON", "DORA"):
            print(f"  Hinweis: Civitai fuehrt die Datei als {m.get('type')}, nicht als LoRA.")
        modellname = m.get("name") or info.get("name") or ""
        basis = info.get("baseModel") or ""
        trigger = [t.strip() for t in info.get("trainedWords") or [] if t.strip()]
        quelle = f"https://civitai.com/models/{info.get('modelId')}?modelVersionId={info.get('id')}"
        print(f"  Civitai: {modellname}  |  Basis: {basis}  |  {quelle}")
    else:
        print("  Auf Civitai nicht gefunden, nehme die Angaben aus der Datei.")
        modellname = meta.get("ss_output_name") or os.path.splitext(os.path.basename(pfad))[0]
        basis = " ".join(str(meta.get(k, "")) for k in ("ss_sd_model_name", "ss_base_model_version",
                                                         "modelspec.architecture"))
        trigger = top_tags(meta)

    fam = familie_raten(basis) or familie_raten(modellname) or familie_raten(os.path.basename(pfad))
    if not fam:
        print(f"  Basismodell '{basis or 'unbekannt'}' passt zu keiner Rezept-Familie.")
        w = frage("Familie waehlen: 1 = anima, 2 = illustrious (auch NoobAI), 3 = pony, leer = abbrechen")
        fam = {"1": "anima", "2": "illustrious", "3": "pony"}.get(w)
        if not fam:
            print("  Abgebrochen.")
            return
    print(f"  Familie: {fam}  ->  passt zu den Rezepten {fam}-*")

    name = re.sub(r"[^a-z0-9_]+", "_", frage("Kurzname der Figur (fuer 'figur: ...')", kurzname(modellname)).lower())
    figur_json = os.path.join(figur_dir, name, "figur.json")
    alt = {}
    if os.path.isfile(figur_json):
        with open(figur_json, encoding="utf-8-sig") as f:
            alt = json.load(f)
        print(f"  Figur '{name}' gibt es schon - die LoRA wird fuer die Familie {fam} ergaenzt.")
    anzeige = alt.get("anzeige") or frage("Anzeigename", modellname)

    print("  Ausloesewoerter: " + (", ".join(trigger) if trigger else "(keine gefunden)"))
    if len(trigger) > 1:
        print("  Tipp: Enthaelt die LoRA mehrere Figuren, hier nur die Woerter dieser einen Figur eintragen.")
    eingabe = frage("Ausloesewoerter (Enter = uebernehmen)", ", ".join(trigger))
    staerke = float(frage("Staerke", "1.0").replace(",", "."))
    erwachsen = alt.get("erwachsen", False) if alt else ja("Ist die Figur eindeutig erwachsen (sonst nie in NSFW-Rezepten)?")

    ziel_name = f"{name.capitalize()}-{FAMILIEN[fam]}.safetensors"
    ziel = os.path.join(comfy_dir, "models", "loras", "figuren", ziel_name)
    os.makedirs(os.path.dirname(ziel), exist_ok=True)
    if os.path.abspath(ziel) != os.path.abspath(pfad):
        if os.path.exists(ziel) and not ja(f"{ziel_name} gibt es schon. Ersetzen?"):
            print("  Abgebrochen.")
            return
        shutil.move(pfad, ziel)
        print(f"  Verschoben nach {ziel}")

    fig = alt or {"name": name, "anzeige": anzeige, "aliase": [], "erwachsen": bool(erwachsen),
                  "beschreibung": eingabe, "outfits": {"standard": ""}}
    fig.setdefault("loras", {})[fam] = {"datei": "figuren\\" + ziel_name, "staerke": staerke, "trigger": eingabe,
                                        **({"_quelle": quelle} if quelle else {})}
    os.makedirs(os.path.dirname(figur_json), exist_ok=True)
    with open(figur_json, "w", encoding="utf-8", newline="\r\n") as f:
        json.dump(fig, f, indent=2, ensure_ascii=False)
        f.write("\n")
    print(f"  Fertig: {figur_json}")
    print(f"  Benutzen: \"... von {anzeige}\" bzw. figur: {name}. Outfits kannst du in der figur.json ergaenzen.")


def main():
    comfy_dir, figur_dir = einstellungen()
    dateien = [a.strip('"') for a in sys.argv[1:] if a.lower().strip('"').endswith(".safetensors")]
    if not dateien:
        print("LoRA-Datei(en) (.safetensors) auf Figur-einrichten.bat ziehen.")
        return
    for d in dateien:
        try:
            einrichten(d, comfy_dir, figur_dir)
        except (OSError, ValueError, KeyboardInterrupt) as e:
            print(f"  FEHLER bei {d}: {e}")
    print("\nDie Figur steht sofort bereit; ggf. im Chat-Programm die Werkzeugliste neu laden (VS Code: MCP: List Servers -> comfyui -> Restart).")


if __name__ == "__main__":
    main()
