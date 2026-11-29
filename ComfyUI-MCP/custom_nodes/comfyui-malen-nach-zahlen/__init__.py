"""
ComfyUI-Knoten "Malen nach Zahlen".

Nimmt ein Bild und erzeugt daraus Vorlage (Konturen + Zahlen), Farbpalette und Vorschau.
Alles landet in ComfyUI/output/malen-nach-zahlen/ (PNG, PDF, CSV, JSON).
Braucht nur numpy, scipy und Pillow (im ComfyUI Portable enthalten).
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
import malen_nach_zahlen as mnz  # noqa: E402

PALETTE_DIR = os.path.join(HERE, "paletten")
SUBFOLDER = "malen-nach-zahlen"


def _paletten():
    if not os.path.isdir(PALETTE_DIR):
        return ["keine"]
    return ["keine"] + sorted(f[:-5] for f in os.listdir(PALETTE_DIR) if f.lower().endswith(".json"))


def _to_tensor(img):
    arr = np.asarray(img.convert("RGB")).astype(np.float32) / 255.0
    return torch.from_numpy(arr)[None, ...]


class MalenNachZahlen:
    @classmethod
    def INPUT_TYPES(cls):
        return {
            "required": {
                "image": ("IMAGE",),
                "farben": ("INT", {"default": 20, "min": 4, "max": 60,
                                   "tooltip": "Anzahl Farben: 12 einfach, 20 Standard, 30 sehr detailreich"}),
                "detail": (list(mnz.DETAIL), {"default": "fein",
                                              "tooltip": "Kleinste Zahlengroesse im A4-Druck: grob ~8 pt, mittel ~6 pt, fein ~5 pt, sehr-fein ~4 pt"}),
                "palette": (_paletten(), {"default": "keine",
                                          "tooltip": "Eigene Farbpalette aus dem Ordner paletten (nur diese Farben verwenden)"}),
                "filename_prefix": ("STRING", {"default": "mnz"}),
            },
            "optional": {
                "titel": ("STRING", {"default": ""}),
            },
        }

    RETURN_TYPES = ("IMAGE", "IMAGE", "IMAGE")
    RETURN_NAMES = ("vorlage", "vorschau", "palette")
    FUNCTION = "run"
    OUTPUT_NODE = True
    CATEGORY = "image/malen-nach-zahlen"

    def run(self, image, farben, detail, palette, filename_prefix, titel=""):
        arr = (image[0].cpu().numpy() * 255.0).clip(0, 255).astype(np.uint8)
        pal = None if palette == "keine" else os.path.join(PALETTE_DIR, palette + ".json")
        res = mnz.process(Image.fromarray(arr), farben, detail, pal, titel)

        out_root = folder_paths.get_output_directory()
        out_dir = os.path.join(out_root, SUBFOLDER)
        os.makedirs(out_dir, exist_ok=True)
        prefix = (filename_prefix or "mnz").replace("/", "_").replace("\\", "_")
        nr = 1
        existing = [f for f in os.listdir(out_dir) if f.startswith(prefix + "_")]
        for f in existing:
            part = f[len(prefix) + 1:].split("_", 1)[0]
            if part.isdigit():
                nr = max(nr, int(part) + 1)
        stem = f"{prefix}_{nr:05d}_"
        saved = mnz.save_result(res, out_dir, stem)

        f = saved["dateien"]
        ui_images = [{"filename": os.path.basename(f[k]), "subfolder": SUBFOLDER, "type": "output"}
                     for k in ("vorlage", "vorschau", "palette")]
        ui_files = [{"filename": os.path.basename(f[k]), "subfolder": SUBFOLDER, "type": "output"}
                    for k in ("pdf", "csv")]
        info = (f"{saved['flaechen']} Flaechen, {saved['farben']} Farben. Palette: "
                + ", ".join(f"{r['nr']}={r['name']} {r['hex']}" for r in saved["palette"]))
        pg = res["seiten"]
        return {"ui": {"images": ui_images, "mnz_files": ui_files, "mnz_info": [info]},
                "result": (_to_tensor(pg["vorlage"]), _to_tensor(pg["vorschau"]), _to_tensor(pg["palette"]))}


NODE_CLASS_MAPPINGS = {"MalenNachZahlen": MalenNachZahlen}
NODE_DISPLAY_NAME_MAPPINGS = {"MalenNachZahlen": "Malen nach Zahlen"}
