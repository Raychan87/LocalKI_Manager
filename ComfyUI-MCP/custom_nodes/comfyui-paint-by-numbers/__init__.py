"""
ComfyUI-Knoten "Malen nach Zahlen".

Nimmt ein Bild und erzeugt daraus Vorlage (Konturen + Zahlen), Farbpalette und Vorschau.
Alles landet in ComfyUI/output/paint-by-numbers/ (PNG, PDF, CSV, JSON).
Braucht nur numpy, scipy und Pillow (im ComfyUI Portable enthalten).

Klassen:
  PaintByNumbers   aktueller Knoten (Eingaenge colors, detail, palette, filename_prefix, title)
  MalenNachZahlen  alter Name mit den alten Eingaengen (farben, titel, deutsche Detailstufen),
                   damit frueher gespeicherte Workflows weiter laden
"""
import os
import sys

import numpy as np
import torch
from PIL import Image

import folder_paths

HERE = os.path.dirname(os.path.abspath(__file__))
if HERE not in sys.path:
    sys.path.insert(0, HERE)
import paint_by_numbers as pbn  # noqa: E402

PALETTE_DIR = os.path.join(HERE, "palettes")
SUBFOLDER = "paint-by-numbers"
DETAIL_TOOLTIP = "Kleinste Zahlengroesse im A4-Druck: grob ~8 pt, mittel ~6 pt, fein ~5 pt, sehr-fein ~4 pt"
COLORS_TOOLTIP = "Anzahl Farben: 12 einfach, 20 Standard, 30 sehr detailreich"
PALETTE_TOOLTIP = "Eigene Farbpalette aus dem Ordner palettes (nur diese Farben verwenden)"


def _palettes(none="none"):
    if not os.path.isdir(PALETTE_DIR):
        return [none]
    return [none] + sorted(f[:-5] for f in os.listdir(PALETTE_DIR) if f.lower().endswith(".json"))


def _to_tensor(img):
    arr = np.asarray(img.convert("RGB")).astype(np.float32) / 255.0
    return torch.from_numpy(arr)[None, ...]


def _run(image, colors, detail, palette, filename_prefix, title, paper="A4", orientation="auto", lines="on"):
    arr = (image[0].cpu().numpy() * 255.0).clip(0, 255).astype(np.uint8)
    pal = None if palette in ("none", "keine") else os.path.join(PALETTE_DIR, palette + ".json")
    res = pbn.process(Image.fromarray(arr), colors, detail, pal, title, paper, orientation, lines)

    out_root = folder_paths.get_output_directory()
    out_dir = os.path.join(out_root, SUBFOLDER)
    os.makedirs(out_dir, exist_ok=True)
    prefix = (filename_prefix or "pbn").replace("/", "_").replace("\\", "_")
    nr = 1
    existing = [f for f in os.listdir(out_dir) if f.startswith(prefix + "_")]
    for f in existing:
        part = f[len(prefix) + 1:].split("_", 1)[0]
        if part.isdigit():
            nr = max(nr, int(part) + 1)
    stem = f"{prefix}_{nr:05d}_"
    saved = pbn.save_result(res, out_dir, stem)

    f = saved["files"]
    ui_images = [{"filename": os.path.basename(f[k]), "subfolder": SUBFOLDER, "type": "output"}
                 for k in ("template", "preview", "palette")]
    ui_files = [{"filename": os.path.basename(f[k]), "subfolder": SUBFOLDER, "type": "output"}
                for k in ("pdf", "csv")]
    info = (f"{saved['regions']} Flaechen, {saved['colors']} Farben. Palette: "
            + ", ".join(f"{r['nr']}={r['name']} {r['hex']}" for r in saved["palette"]))
    pg = res["pages"]
    return {"ui": {"images": ui_images, "pbn_files": ui_files, "pbn_info": [info]},
            "result": (_to_tensor(pg["template"]), _to_tensor(pg["preview"]), _to_tensor(pg["palette"]))}


class PaintByNumbers:
    @classmethod
    def INPUT_TYPES(cls):
        return {
            "required": {
                "image": ("IMAGE",),
                "colors": ("INT", {"default": 20, "min": 4, "max": 60, "tooltip": COLORS_TOOLTIP}),
                "detail": (list(pbn.DETAIL), {"default": "fine", "tooltip": DETAIL_TOOLTIP}),
                "palette": (_palettes(), {"default": "none", "tooltip": PALETTE_TOOLTIP}),
                "filename_prefix": ("STRING", {"default": "pbn"}),
            },
            "optional": {
                "title": ("STRING", {"default": ""}),
                "paper": (list(pbn.PAPERS), {"default": "A4"}),
                "orientation": (list(pbn.ORIENTATIONS), {"default": "auto"}),
                "lines": (["on", "off"], {"default": "on", "tooltip": "Dunkle Linien des Originals mitdrucken"}),
            },
        }

    RETURN_TYPES = ("IMAGE", "IMAGE", "IMAGE")
    RETURN_NAMES = ("vorlage", "vorschau", "palette")
    FUNCTION = "run"
    OUTPUT_NODE = True
    CATEGORY = "image/malen-nach-zahlen"

    def run(self, image, colors, detail, palette, filename_prefix, title="", paper="A4", orientation="auto", lines="on"):
        return _run(image, colors, detail, palette, filename_prefix, title, paper, orientation, lines)


class MalenNachZahlen:
    """Alter Knotenname mit den alten Eingaengen - nur fuer frueher gespeicherte Workflows."""
    @classmethod
    def INPUT_TYPES(cls):
        return {
            "required": {
                "image": ("IMAGE",),
                "farben": ("INT", {"default": 20, "min": 4, "max": 60, "tooltip": COLORS_TOOLTIP}),
                "detail": (list(pbn.DETAIL_ALIAS), {"default": "fein", "tooltip": DETAIL_TOOLTIP}),
                "palette": (_palettes("keine"), {"default": "keine", "tooltip": PALETTE_TOOLTIP}),
                "filename_prefix": ("STRING", {"default": "mnz"}),
            },
            "optional": {
                "titel": ("STRING", {"default": ""}),
            },
        }

    RETURN_TYPES = PaintByNumbers.RETURN_TYPES
    RETURN_NAMES = PaintByNumbers.RETURN_NAMES
    FUNCTION = "run"
    OUTPUT_NODE = True
    CATEGORY = PaintByNumbers.CATEGORY

    def run(self, image, farben, detail, palette, filename_prefix, titel=""):
        return _run(image, farben, detail, palette, filename_prefix, titel)


NODE_CLASS_MAPPINGS = {"PaintByNumbers": PaintByNumbers, "MalenNachZahlen": MalenNachZahlen}
NODE_DISPLAY_NAME_MAPPINGS = {"PaintByNumbers": "Malen nach Zahlen",
                              "MalenNachZahlen": "Malen nach Zahlen (alter Knoten)"}
