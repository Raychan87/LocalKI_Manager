"""
sticker_animation.py - macht aus einem freigestellten Sticker (PNG mit Transparenz) einen animierten Sticker.
Rezept: tool-sticker_animated (ohne KI, dauert Sekunden).

Bewegungen: bounce (huepfen), wiggle (wackeln), pulse (pulsieren), float (schweben), alle als nahtlose Schleife;
            die deutschen Namen gelten weiter.
Ausgaben:   webm (Telegram: VP9 mit Alpha, 512 px, max. 3 s, 30 FPS, max. 256 KB; braucht ffmpeg)
            gif  (ueberall, harte Kanten, 25 FPS)
            webp (animiert mit weicher Transparenz, z. B. WhatsApp)

Aufruf: python sticker_animation.py sticker.png [--motion bounce] [--duration 2] [--formats webm,gif,webp]
"""
import argparse
import math
import os
import shutil
import subprocess
import sys
import tempfile

from PIL import Image

MOTIONS = ("bounce", "wiggle", "pulse", "float")
MOTION_ALIAS = {"huepfen": "bounce", "hüpfen": "bounce", "wackeln": "wiggle", "pulsieren": "pulse",
                "schweben": "float"}
TELEGRAM_MAX = 256 * 1024
WEBP_MAX = 500 * 1024


def _frame(src, motion, t, size):
    """Ein Bild der Schleife zum Zeitpunkt t (0..1)."""
    w, h = src.size
    s = 2 * math.pi * t
    sx = sy = 1.0
    dx = dy = 0.0
    angle = 0.0
    if motion == "bounce":
        lift = math.sin(math.pi * t)            # ein Sprung pro Schleife
        dy = -lift * 0.10 * size
        squash = (1 - lift) ** 6               # kurz am Boden etwas breit und flach
        sx, sy = 1 + 0.06 * squash, 1 - 0.06 * squash
    elif motion == "wiggle":
        angle = 8 * math.sin(s)
    elif motion == "pulse":
        sx = sy = 1 + 0.07 * math.sin(s)
    elif motion == "float":
        dy = 0.04 * size * math.sin(s)
        angle = 2 * math.sin(s + math.pi / 2)
    img = src.resize((max(1, int(w * sx)), max(1, int(h * sy))), Image.LANCZOS)
    if angle:
        img = img.rotate(angle, resample=Image.BICUBIC, expand=True)
    canvas = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    x = (size - img.width) // 2 + int(dx)
    # Unterkante bleibt (ausser beim Huepfen/Schweben) auf gleicher Hoehe
    y = size - int(size * 0.08) - img.height + int(dy)
    canvas.alpha_composite(img, (x, max(0, y)))
    return canvas


def _gif_frame(fr):
    alpha = fr.getchannel("A")
    p = fr.convert("RGB").convert("P", palette=Image.ADAPTIVE, colors=255)
    p.paste(255, Image.eval(alpha, lambda a: 255 if a <= 128 else 0))
    p.info["transparency"] = 255
    return p


def find_ffmpeg(hint=None):
    candidates = [hint] if hint else []
    here = os.path.dirname(os.path.abspath(__file__))
    candidates += [os.path.join(here, "..", "Tools", "ffmpeg", "bin", "ffmpeg.exe"),
                   os.path.join(here, "..", "Tools", "ffmpeg", "ffmpeg.exe"), shutil.which("ffmpeg")]
    for k in candidates:
        if k and os.path.isfile(k):
            return os.path.normpath(k)
    return None


def _webm(frames, fps, target, ffmpeg):
    with tempfile.TemporaryDirectory() as tmp:
        for i, fr in enumerate(frames):
            fr.save(os.path.join(tmp, f"{i:04d}.png"))
        for crf in (30, 38, 45, 52, 58, 63):
            cmd = [ffmpeg, "-y", "-loglevel", "error", "-framerate", str(fps), "-i", os.path.join(tmp, "%04d.png"),
                   "-c:v", "libvpx-vp9", "-pix_fmt", "yuva420p", "-b:v", "0", "-crf", str(crf),
                   "-auto-alt-ref", "0", "-an", target]
            subprocess.run(cmd, check=True)
            if os.path.getsize(target) <= TELEGRAM_MAX:
                return crf
    return None


def animate(image, motion="bounce", duration=2.0, formats=("webm", "gif", "webp"), folder=None, size=512,
            ffmpeg=None):
    motion = MOTION_ALIAS.get(motion, motion)
    if motion not in MOTIONS:
        raise ValueError(f"Bewegung '{motion}' unbekannt. Moeglich: {', '.join(MOTIONS)}")
    duration = min(3.0, max(0.5, float(duration)))
    im = Image.open(image).convert("RGBA")
    if im.getchannel("A").getextrema()[0] == 255:
        raise ValueError("Das Bild hat keinen transparenten Hintergrund. Bitte einen freigestellten Sticker "
                         "(PNG mit Transparenz) nehmen.")
    im = im.crop(im.getchannel("A").getbbox())
    room = int(size * 0.80)                  # Rand, damit die Bewegung nicht aus dem Bild laeuft
    f = room / max(im.size)
    im = im.resize((max(1, int(im.width * f)), max(1, int(im.height * f))), Image.LANCZOS)

    base = os.path.splitext(os.path.basename(image))[0] + f"_{motion}"
    folder = folder or os.path.dirname(os.path.abspath(image))
    os.makedirs(folder, exist_ok=True)
    result, notes = {}, []

    fps30 = 30
    frames30 = [_frame(im, motion, i / int(fps30 * duration), size) for i in range(int(fps30 * duration))]
    if "webm" in formats:
        ff = find_ffmpeg(ffmpeg)
        if not ff:
            notes.append("WEBM uebersprungen: ffmpeg fehlt (LokalKI\\Tools\\ffmpeg\\bin\\ffmpeg.exe).")
        else:
            target = os.path.join(folder, base + ".webm")
            crf = _webm(frames30, fps30, target, ff)
            result["webm"] = target
            size_kb = os.path.getsize(target) // 1024
            notes.append(f"WEBM {size_kb} KB" + ("" if crf else " - UEBER 256 KB, fuer Telegram zu gross"))
    if "webp" in formats:                        # WhatsApp: animierte Sticker max. 500 KB
        target = os.path.join(folder, base + ".webp")
        fps = 20
        n = int(fps * duration)
        webp = [_frame(im, motion, i / n, size) for i in range(n)]
        for q in (75, 60, 45, 30, 15):
            webp[0].save(target, save_all=True, append_images=webp[1:], duration=int(1000 / fps), loop=0,
                         quality=q, method=4)
            if os.path.getsize(target) <= WEBP_MAX:
                break
        else:
            notes.append(f"WebP {os.path.getsize(target) // 1024} KB - ueber 500 KB, fuer WhatsApp zu gross")
        result["webp"] = target
    if "gif" in formats:
        fps = 25
        n = int(fps * duration)
        gif = [_gif_frame(_frame(im, motion, i / n, size)) for i in range(n)]
        target = os.path.join(folder, base + ".gif")
        gif[0].save(target, save_all=True, append_images=gif[1:], duration=int(1000 / fps), loop=0,
                    transparency=255, disposal=2, optimize=False)
        result["gif"] = target
    return result, notes


def from_frames(paths, formats=("webm", "gif", "webp"), folder=None, base=None, size=512, pingpong=True,
                ffmpeg=None):
    """Fertige Einzelbilder (PNG mit Transparenz, z. B. aus Wan 2.2) zu einem animierten Sticker machen.
    pingpong: vorwaerts und rueckwaerts -> nahtlose Schleife. Telegram: 30 FPS, max. 3 s."""
    images = [Image.open(p).convert("RGBA") for p in paths]
    if not images:
        raise ValueError("keine Einzelbilder")
    # gemeinsamer Ausschnitt aller Bilder, damit die Figur nicht springt
    box = None
    for b in images:
        bb = b.getchannel("A").getbbox()
        if bb:
            box = bb if box is None else (min(box[0], bb[0]), min(box[1], bb[1]), max(box[2], bb[2]), max(box[3], bb[3]))
    if box:
        images = [b.crop(box) for b in images]
    w, h = images[0].size
    f = size / float(max(w, h))
    nw, nh = max(1, round(w * f)), max(1, round(h * f))
    frames = []
    for b in images:
        c = Image.new("RGBA", (size, size), (0, 0, 0, 0))
        c.alpha_composite(b.resize((nw, nh), Image.LANCZOS), ((size - nw) // 2, (size - nh) // 2))
        frames.append(c)
    if pingpong and len(frames) > 2:
        frames = frames + frames[-2:0:-1]
    fps30 = 30
    if len(frames) / fps30 > 3.0:                     # Telegram: hoechstens 3 s
        step = len(frames) / (3.0 * fps30)
        frames = [frames[int(i * step)] for i in range(int(len(frames) / step))]
    base = base or os.path.splitext(os.path.basename(paths[0]))[0].rstrip("_0123456789") + "_animated"
    folder = folder or os.path.dirname(os.path.abspath(paths[0]))
    result, notes = {}, []
    if "webm" in formats:
        ff = find_ffmpeg(ffmpeg)
        if not ff:
            notes.append("WEBM uebersprungen: ffmpeg fehlt (LokalKI\\Tools\\ffmpeg\\bin\\ffmpeg.exe).")
        else:
            target = os.path.join(folder, base + ".webm")
            crf = _webm(frames, fps30, target, ff)
            result["webm"] = target
            notes.append(f"WEBM {os.path.getsize(target) // 1024} KB, {len(frames) / fps30:.1f} s"
                            + ("" if crf else " - UEBER 256 KB, fuer Telegram zu gross"))
    if "webp" in formats:
        target = os.path.join(folder, base + ".webp")
        wf = frames[::2] if len(frames) > 40 else frames      # ca. 15-20 FPS reichen, Datei bleibt klein
        duration_ms = int(1000 * (len(frames) / fps30) / len(wf))
        for q in (75, 60, 45, 30, 15):
            wf[0].save(target, save_all=True, append_images=wf[1:], duration=duration_ms, loop=0, quality=q, method=4)
            if os.path.getsize(target) <= WEBP_MAX:
                break
        else:
            notes.append(f"WebP {os.path.getsize(target) // 1024} KB - ueber 500 KB, fuer WhatsApp zu gross")
        result["webp"] = target
    if "gif" in formats:
        target = os.path.join(folder, base + ".gif")
        gf = frames[::2] if len(frames) > 40 else frames
        duration_ms = int(1000 * (len(frames) / fps30) / len(gf))
        gif = [_gif_frame(x) for x in gf]
        gif[0].save(target, save_all=True, append_images=gif[1:], duration=duration_ms, loop=0,
                    transparency=255, disposal=2, optimize=False)
        result["gif"] = target
    return result, notes


def main():
    ap = argparse.ArgumentParser(description="Sticker animieren (bounce, wiggle, pulse, float)")
    ap.add_argument("images", nargs="+")
    ap.add_argument("--motion", default="bounce", choices=list(MOTIONS) + list(MOTION_ALIAS))
    ap.add_argument("--duration", type=float, default=2.0)
    ap.add_argument("--formats", default="webm,gif,webp")
    a = ap.parse_args()
    for b in a.images:
        try:
            result, notes = animate(b, a.motion, a.duration, a.formats.split(","))
            print(b, "->", ", ".join(result.values()), *notes)
        except Exception as e:
            print(b, "FEHLER:", e)


if __name__ == "__main__":
    sys.exit(main())
