"""
sticker_animation.py - macht aus einem freigestellten Sticker (PNG mit Transparenz) einen animierten Sticker.
Rezept: werkzeug-sticker_animiert (ohne KI, dauert Sekunden).

Bewegungen: huepfen, wackeln, pulsieren, schweben (alle als nahtlose Schleife)
Ausgaben:   webm (Telegram: VP9 mit Alpha, 512 px, max. 3 s, 30 FPS, max. 256 KB; braucht ffmpeg)
            gif  (ueberall, harte Kanten, 25 FPS)
            webp (animiert mit weicher Transparenz, z. B. WhatsApp)

Aufruf: python sticker_animation.py sticker.png [--art huepfen] [--dauer 2] [--formate webm,gif,webp]
"""
import argparse
import math
import os
import shutil
import subprocess
import sys
import tempfile

from PIL import Image

ARTEN = ("huepfen", "wackeln", "pulsieren", "schweben")
TELEGRAM_MAX = 256 * 1024
WEBP_MAX = 500 * 1024


def _frame(src, art, t, groesse):
    """Ein Bild der Schleife zum Zeitpunkt t (0..1)."""
    w, h = src.size
    s = 2 * math.pi * t
    sx = sy = 1.0
    dx = dy = 0.0
    winkel = 0.0
    if art == "huepfen":
        hoch = math.sin(math.pi * t)            # ein Sprung pro Schleife
        dy = -hoch * 0.10 * groesse
        quetsch = (1 - hoch) ** 6               # kurz am Boden etwas breit und flach
        sx, sy = 1 + 0.06 * quetsch, 1 - 0.06 * quetsch
    elif art == "wackeln":
        winkel = 8 * math.sin(s)
    elif art == "pulsieren":
        sx = sy = 1 + 0.07 * math.sin(s)
    elif art == "schweben":
        dy = 0.04 * groesse * math.sin(s)
        winkel = 2 * math.sin(s + math.pi / 2)
    img = src.resize((max(1, int(w * sx)), max(1, int(h * sy))), Image.LANCZOS)
    if winkel:
        img = img.rotate(winkel, resample=Image.BICUBIC, expand=True)
    canvas = Image.new("RGBA", (groesse, groesse), (0, 0, 0, 0))
    x = (groesse - img.width) // 2 + int(dx)
    # Unterkante bleibt (ausser beim Huepfen/Schweben) auf gleicher Hoehe
    y = groesse - int(groesse * 0.08) - img.height + int(dy)
    canvas.alpha_composite(img, (x, max(0, y)))
    return canvas


def _gif_frame(fr):
    alpha = fr.getchannel("A")
    p = fr.convert("RGB").convert("P", palette=Image.ADAPTIVE, colors=255)
    p.paste(255, Image.eval(alpha, lambda a: 255 if a <= 128 else 0))
    p.info["transparency"] = 255
    return p


def find_ffmpeg(hinweis=None):
    kandidaten = [hinweis] if hinweis else []
    here = os.path.dirname(os.path.abspath(__file__))
    kandidaten += [os.path.join(here, "..", "Tools", "ffmpeg", "bin", "ffmpeg.exe"),
                   os.path.join(here, "..", "Tools", "ffmpeg", "ffmpeg.exe"), shutil.which("ffmpeg")]
    for k in kandidaten:
        if k and os.path.isfile(k):
            return os.path.normpath(k)
    return None


def _webm(frames, fps, ziel, ffmpeg):
    with tempfile.TemporaryDirectory() as tmp:
        for i, fr in enumerate(frames):
            fr.save(os.path.join(tmp, f"{i:04d}.png"))
        for crf in (30, 38, 45, 52, 58, 63):
            cmd = [ffmpeg, "-y", "-loglevel", "error", "-framerate", str(fps), "-i", os.path.join(tmp, "%04d.png"),
                   "-c:v", "libvpx-vp9", "-pix_fmt", "yuva420p", "-b:v", "0", "-crf", str(crf),
                   "-auto-alt-ref", "0", "-an", ziel]
            subprocess.run(cmd, check=True)
            if os.path.getsize(ziel) <= TELEGRAM_MAX:
                return crf
    return None


def animieren(bild, art="huepfen", dauer=2.0, formate=("webm", "gif", "webp"), ordner=None, groesse=512,
              ffmpeg=None):
    if art not in ARTEN:
        raise ValueError(f"Bewegung '{art}' unbekannt. Moeglich: {', '.join(ARTEN)}")
    dauer = min(3.0, max(0.5, float(dauer)))
    im = Image.open(bild).convert("RGBA")
    if im.getchannel("A").getextrema()[0] == 255:
        raise ValueError("Das Bild hat keinen transparenten Hintergrund. Bitte einen freigestellten Sticker "
                         "(PNG mit Transparenz) nehmen.")
    im = im.crop(im.getchannel("A").getbbox())
    platz = int(groesse * 0.80)                  # Rand, damit die Bewegung nicht aus dem Bild laeuft
    f = platz / max(im.size)
    im = im.resize((max(1, int(im.width * f)), max(1, int(im.height * f))), Image.LANCZOS)

    base = os.path.splitext(os.path.basename(bild))[0] + f"_{art}"
    ordner = ordner or os.path.dirname(os.path.abspath(bild))
    os.makedirs(ordner, exist_ok=True)
    ergebnis, hinweise = {}, []

    fps30 = 30
    frames30 = [_frame(im, art, i / int(fps30 * dauer), groesse) for i in range(int(fps30 * dauer))]
    if "webm" in formate:
        ff = find_ffmpeg(ffmpeg)
        if not ff:
            hinweise.append("WEBM uebersprungen: ffmpeg fehlt (LokalKI\\Tools\\ffmpeg\\bin\\ffmpeg.exe).")
        else:
            ziel = os.path.join(ordner, base + ".webm")
            crf = _webm(frames30, fps30, ziel, ff)
            ergebnis["webm"] = ziel
            groesse_kb = os.path.getsize(ziel) // 1024
            hinweise.append(f"WEBM {groesse_kb} KB" + ("" if crf else " - UEBER 256 KB, fuer Telegram zu gross"))
    if "webp" in formate:                        # WhatsApp: animierte Sticker max. 500 KB
        ziel = os.path.join(ordner, base + ".webp")
        fps = 20
        n = int(fps * dauer)
        webp = [_frame(im, art, i / n, groesse) for i in range(n)]
        for q in (75, 60, 45, 30, 15):
            webp[0].save(ziel, save_all=True, append_images=webp[1:], duration=int(1000 / fps), loop=0,
                         quality=q, method=4)
            if os.path.getsize(ziel) <= WEBP_MAX:
                break
        else:
            hinweise.append(f"WebP {os.path.getsize(ziel) // 1024} KB - ueber 500 KB, fuer WhatsApp zu gross")
        ergebnis["webp"] = ziel
    if "gif" in formate:
        fps = 25
        n = int(fps * dauer)
        gif = [_gif_frame(_frame(im, art, i / n, groesse)) for i in range(n)]
        ziel = os.path.join(ordner, base + ".gif")
        gif[0].save(ziel, save_all=True, append_images=gif[1:], duration=int(1000 / fps), loop=0,
                    transparency=255, disposal=2, optimize=False)
        ergebnis["gif"] = ziel
    return ergebnis, hinweise


def aus_frames(pfade, formate=("webm", "gif", "webp"), ordner=None, base=None, groesse=512, pingpong=True,
               ffmpeg=None):
    """Fertige Einzelbilder (PNG mit Transparenz, z. B. aus Wan 2.2) zu einem animierten Sticker machen.
    pingpong: vorwaerts und rueckwaerts -> nahtlose Schleife. Telegram: 30 FPS, max. 3 s."""
    bilder = [Image.open(p).convert("RGBA") for p in pfade]
    if not bilder:
        raise ValueError("keine Einzelbilder")
    # gemeinsamer Ausschnitt aller Bilder, damit die Figur nicht springt
    box = None
    for b in bilder:
        bb = b.getchannel("A").getbbox()
        if bb:
            box = bb if box is None else (min(box[0], bb[0]), min(box[1], bb[1]), max(box[2], bb[2]), max(box[3], bb[3]))
    if box:
        bilder = [b.crop(box) for b in bilder]
    w, h = bilder[0].size
    f = groesse / float(max(w, h))
    nw, nh = max(1, round(w * f)), max(1, round(h * f))
    frames = []
    for b in bilder:
        c = Image.new("RGBA", (groesse, groesse), (0, 0, 0, 0))
        c.alpha_composite(b.resize((nw, nh), Image.LANCZOS), ((groesse - nw) // 2, (groesse - nh) // 2))
        frames.append(c)
    if pingpong and len(frames) > 2:
        frames = frames + frames[-2:0:-1]
    fps30 = 30
    if len(frames) / fps30 > 3.0:                     # Telegram: hoechstens 3 s
        schritt = len(frames) / (3.0 * fps30)
        frames = [frames[int(i * schritt)] for i in range(int(len(frames) / schritt))]
    base = base or os.path.splitext(os.path.basename(pfade[0]))[0].rstrip("_0123456789") + "_animiert"
    ordner = ordner or os.path.dirname(os.path.abspath(pfade[0]))
    ergebnis, hinweise = {}, []
    if "webm" in formate:
        ff = find_ffmpeg(ffmpeg)
        if not ff:
            hinweise.append("WEBM uebersprungen: ffmpeg fehlt (LokalKI\\Tools\\ffmpeg\\bin\\ffmpeg.exe).")
        else:
            ziel = os.path.join(ordner, base + ".webm")
            crf = _webm(frames, fps30, ziel, ff)
            ergebnis["webm"] = ziel
            hinweise.append(f"WEBM {os.path.getsize(ziel) // 1024} KB, {len(frames) / fps30:.1f} s"
                            + ("" if crf else " - UEBER 256 KB, fuer Telegram zu gross"))
    if "webp" in formate:
        ziel = os.path.join(ordner, base + ".webp")
        wf = frames[::2] if len(frames) > 40 else frames      # ca. 15-20 FPS reichen, Datei bleibt klein
        dauer_ms = int(1000 * (len(frames) / fps30) / len(wf))
        for q in (75, 60, 45, 30, 15):
            wf[0].save(ziel, save_all=True, append_images=wf[1:], duration=dauer_ms, loop=0, quality=q, method=4)
            if os.path.getsize(ziel) <= WEBP_MAX:
                break
        else:
            hinweise.append(f"WebP {os.path.getsize(ziel) // 1024} KB - ueber 500 KB, fuer WhatsApp zu gross")
        ergebnis["webp"] = ziel
    if "gif" in formate:
        ziel = os.path.join(ordner, base + ".gif")
        gf = frames[::2] if len(frames) > 40 else frames
        dauer_ms = int(1000 * (len(frames) / fps30) / len(gf))
        gif = [_gif_frame(x) for x in gf]
        gif[0].save(ziel, save_all=True, append_images=gif[1:], duration=dauer_ms, loop=0,
                    transparency=255, disposal=2, optimize=False)
        ergebnis["gif"] = ziel
    return ergebnis, hinweise


def main():
    ap = argparse.ArgumentParser(description="Sticker animieren (huepfen, wackeln, pulsieren, schweben)")
    ap.add_argument("bilder", nargs="+")
    ap.add_argument("--art", default="huepfen", choices=ARTEN)
    ap.add_argument("--dauer", type=float, default=2.0)
    ap.add_argument("--formate", default="webm,gif,webp")
    a = ap.parse_args()
    for b in a.bilder:
        try:
            erg, hinw = animieren(b, a.art, a.dauer, a.formate.split(","))
            print(b, "->", ", ".join(erg.values()), *hinw)
        except Exception as e:
            print(b, "FEHLER:", e)


if __name__ == "__main__":
    sys.exit(main())
