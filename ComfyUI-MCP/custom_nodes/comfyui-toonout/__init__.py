"""
ComfyUI-Knoten "ToonOut laden".

ToonOut (https://huggingface.co/joelseytre/toonout, MIT) ist BiRefNet, nachtrainiert auf Anime-Figuren: Haare,
Linien und Kanten werden deutlich sauberer freigestellt als mit dem normalen BiRefNet. Die Datei
birefnet_finetuned_toonout.pth stammt aus einem Trainingslauf, ihre Schluessel beginnen mit "module._orig_mod."
- daran erkennt ComfyUIs eigener Lader (LoadBackgroundRemovalModel) das Modell nicht. Dieser Knoten entfernt die
Praefixe und gibt das Modell an ComfyUIs BiRefNet weiter; danach arbeitet der normale Knoten RemoveBackground damit.

Klasse:
  LoadToonOutModel   Eingang model_name (Ordner models/background_removal), Ausgang BACKGROUND_REMOVAL
"""
import folder_paths
import comfy.utils
from comfy.bg_removal_model import load_background_removal_model

PREFIXES = ("module.", "_orig_mod.")


def _strip(key):
    changed = True
    while changed:
        changed = False
        for p in PREFIXES:
            if key.startswith(p):
                key = key[len(p):]
                changed = True
    return key


class LoadToonOutModel:
    @classmethod
    def INPUT_TYPES(cls):
        return {"required": {"model_name": (sorted(folder_paths.get_filename_list("background_removal")),
                                            {"tooltip": "z. B. birefnet_finetuned_toonout.pth"})}}

    RETURN_TYPES = ("BACKGROUND_REMOVAL",)
    RETURN_NAMES = ("bg_model",)
    FUNCTION = "load"
    CATEGORY = "model/loaders"
    DESCRIPTION = "Laedt BiRefNet-Modelle aus Trainingslaeufen (z. B. ToonOut fuer Anime) fuer Remove Background."

    def load(self, model_name):
        path = folder_paths.get_full_path_or_raise("background_removal", model_name)
        sd = comfy.utils.load_torch_file(path, safe_load=True)
        sd = {_strip(k): v for k, v in sd.items()}
        model = load_background_removal_model(sd)
        if model is None:
            raise RuntimeError(f"{model_name} ist kein BiRefNet-Modell (Schluessel passen nicht).")
        return (model,)


NODE_CLASS_MAPPINGS = {"LoadToonOutModel": LoadToonOutModel}
NODE_DISPLAY_NAME_MAPPINGS = {"LoadToonOutModel": "ToonOut laden (BiRefNet aus Training)"}
