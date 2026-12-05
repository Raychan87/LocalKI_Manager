"""
paint_by_numbers.py - macht aus einem Bild eine Malen-nach-Zahlen-Vorlage.

Braucht numpy, scipy und Pillow (sind im ComfyUI-Portable-Python enthalten).

Aufruf:
  python_embeded\\python.exe paint_by_numbers.py BILD [--colors 20] [--detail very_fine|fine|medium|coarse]
                                                  [--paper A5|A4|A3] [--orientation auto|portrait|landscape]
                                                  [--lines on|off]
                                                  [--palette meine-farben.json] [--target ORDNER]
  (Detailstufen auch deutsch: sehr-fein, fein, mittel, grob)

Ergebnis (Ordner BILDNAME_pbn neben dem Bild oder in --target):
  vorlage.png       Konturen + Zahlen + Farbleiste (A5, A4 oder A3, 300 dpi) zum Ausdrucken
  palette.png       Farbpalette mit Nummer, HEX, RGB und Flaechenanteil (gleiches Papier, hoch)
  vorschau.png      fertig ausgemaltes Ergebnis zum Vergleichen
  malen-nach-zahlen.pdf   alle drei Seiten zum Drucken
  palette.csv / palette.json

Eigene Farbpalette (z. B. vorhandene Acrylfarben): JSON-Datei
  {"name": "Meine Farben", "colors": [{"name": "Titanweiss", "hex": "#FFFFFF"}, ...]}
  (aeltere Paletten mit "farben" statt "colors" gehen weiter)
Dann werden nur diese Farben benutzt (hoechstens --colors Stueck).
"""
import argparse
import csv
import json
import os
import sys

import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont
from scipy import ndimage

# Voreinstellungen je Detailstufe:
#   work  = lange Bildseite fuer die Berechnung
#   font  = Schriftgroesse der Zahlen im Druck (Pixel bei 300 dpi; 25 px = 6 pt)
DETAIL = {
    "very_fine": {"work": 1800, "font": 17, "smooth": 3},
    "fine":      {"work": 1500, "font": 21, "smooth": 3},
    "medium":    {"work": 1200, "font": 25, "smooth": 5},
    "coarse":    {"work": 900,  "font": 32, "smooth": 7},
}
# deutsche Namen bleiben gueltig
DETAIL_ALIAS = {"sehr-fein": "very_fine", "fein": "fine", "mittel": "medium", "grob": "coarse"}

DPI = 300
A4 = (2480, 3508)          # Hochformat bei 300 dpi
MARGIN = 110
LEGEND_H = 330
# Papierformate hochkant bei 300 dpi. Zahlen behalten auf jedem Papier ihre Groesse, die Bildberechnung waechst mit.
PAPERS = {"A5": (1748, 2480), "A4": A4, "A3": (3508, 4961)}
ORIENTATIONS = ("auto", "portrait", "landscape")
INK_RGB = (25, 22, 28)     # mitgedruckte Linien des Originals
LINE_RGB = (90, 90, 90)
NUM_RGB = (70, 70, 70)


def log(*a):
    print("[pbn]", *a, file=sys.stderr, flush=True)


# ------------------------------------------------------------------ Farben

def srgb_to_lab(rgb):
    """rgb: (...,3) uint8 -> Lab float32"""
    c = rgb.astype(np.float32) / 255.0
    c = np.where(c <= 0.04045, c / 12.92, ((c + 0.055) / 1.055) ** 2.4)
    m = np.array([[0.4124564, 0.3575761, 0.1804375],
                  [0.2126729, 0.7151522, 0.0721750],
                  [0.0193339, 0.1191920, 0.9503041]], np.float32)
    xyz = c @ m.T
    xyz /= np.array([0.95047, 1.0, 1.08883], np.float32)
    f = np.where(xyz > 0.008856, np.cbrt(xyz), 7.787 * xyz + 16.0 / 116.0)
    L = 116.0 * f[..., 1] - 16.0
    a = 500.0 * (f[..., 0] - f[..., 1])
    b = 200.0 * (f[..., 1] - f[..., 2])
    return np.stack([L, a, b], -1).astype(np.float32)


def nearest(lab_px, centers, chunk=200000):
    out = np.empty(len(lab_px), np.int32)
    for i in range(0, len(lab_px), chunk):
        p = lab_px[i:i + chunk]
        d = ((p[:, None, :] - centers[None, :, :]) ** 2).sum(-1)
        out[i:i + chunk] = d.argmin(1)
    return out


def kmeans(lab_px, k, iters=30, seed=0):
    rng = np.random.default_rng(seed)
    sample = lab_px[rng.choice(len(lab_px), min(len(lab_px), 80000), replace=False)]
    # k-means++ Start
    centers = [sample[rng.integers(len(sample))]]
    d2 = ((sample - centers[0]) ** 2).sum(1)
    for _ in range(1, k):
        probs = d2 / d2.sum() if d2.sum() > 0 else None
        centers.append(sample[rng.choice(len(sample), p=probs)])
        d2 = np.minimum(d2, ((sample - centers[-1]) ** 2).sum(1))
    centers = np.array(centers, np.float32)
    for _ in range(iters):
        lbl = nearest(sample, centers)
        new = centers.copy()
        for j in range(k):
            m = lbl == j
            if m.any():
                new[j] = sample[m].mean(0)
        if np.abs(new - centers).max() < 0.05:
            centers = new
            break
        centers = new
    return centers


# Ungefaehre deutsche Farbnamen fuer die erzeugte Palette (Orientierung beim Farbenkauf/Mischen)
COLOR_NAMES = {
    "Weiss": "FFFFFF", "Elfenbein": "F3EAD8", "Hellbeige": "E6D5BC", "Beige": "D2B48C", "Sand": "C8AD7F",
    "Hellgrau": "C8C8C8", "Grau": "8C8C8C", "Dunkelgrau": "505050", "Anthrazit": "33363A", "Schwarz": "141414",
    "Zitronengelb": "F5E52A", "Gelb": "F7C625", "Ocker": "C8962E", "Senfgelb": "B8962E", "Goldbraun": "A8732E",
    "Orange": "F0821E", "Apricot": "F5B88A", "Lachs": "EE9A80", "Terrakotta": "C1663E", "Rostrot": "A94A2A",
    "Rot": "D42A2A", "Karminrot": "A01E32", "Weinrot": "6E1E2E", "Rosa": "F2A7BD", "Altrosa": "C98C93",
    "Pink": "E0458C", "Magenta": "B0307A", "Flieder": "C2A6D8", "Lavendel": "A99BC9", "Violett": "7A3FA0",
    "Dunkelviolett": "45285E", "Mauve": "8A6E80", "Hellblau": "A9CDEB", "Himmelblau": "5DA8DC", "Blau": "2F5FB0",
    "Ultramarin": "28388F", "Marineblau": "1F2A4E", "Petrol": "1F6670", "Tuerkis": "2FB0A8", "Mint": "A6DCC0",
    "Hellgruen": "9CCB5A", "Gruen": "3E9446", "Saftgruen": "5A8A2E", "Olivgruen": "6E7432", "Tannengruen": "254A33",
    "Salbei": "9AAA88", "Hautton hell": "F0CDB4", "Hautton": "D9A383", "Karamell": "B5784A", "Hellbraun": "9A6B48",
    "Braun": "6E4A32", "Rotbraun": "7A3A26", "Dunkelbraun": "40291E", "Taupe": "8A7A6E", "Graubraun": "6E625A",
}
_COLOR_NAMES_LAB = None


def color_name(rgb):
    global _COLOR_NAMES_LAB
    if _COLOR_NAMES_LAB is None:
        arr = np.array([[int(h[i:i + 2], 16) for i in (0, 2, 4)] for h in COLOR_NAMES.values()], np.uint8)
        _COLOR_NAMES_LAB = srgb_to_lab(arr.reshape(-1, 1, 3)).reshape(-1, 3)
    lab = srgb_to_lab(np.array(rgb, np.uint8).reshape(1, 1, 3)).reshape(3)
    return list(COLOR_NAMES)[int(((_COLOR_NAMES_LAB - lab) ** 2).sum(1).argmin())]


def load_palette(path):
    with open(path, encoding="utf-8") as f:
        data = json.load(f)
    items = (data.get("colors") or data.get("farben") or []) if isinstance(data, dict) else data
    names, rgbs = [], []
    for it in items:
        h = it["hex"].lstrip("#")
        rgbs.append([int(h[i:i + 2], 16) for i in (0, 2, 4)])
        names.append(it.get("name", "#" + h.upper()))
    return names, np.array(rgbs, np.uint8)


# ------------------------------------------------------------------ Flaechen

def regions_of(lab):
    reg = np.zeros(lab.shape, np.int32)
    n = 0
    for c in np.unique(lab):
        r, k = ndimage.label(lab == c)
        m = r > 0
        reg[m] = r[m] + n
        n += k
    return reg, n


def boundary(reg):
    b = np.zeros(reg.shape, bool)
    dh = reg[:, :-1] != reg[:, 1:]
    dv = reg[:-1, :] != reg[1:, :]
    b[:, :-1] |= dh
    b[:, 1:] |= dh
    b[:-1, :] |= dv
    b[1:, :] |= dv
    b[0, :] = b[-1, :] = b[:, 0] = b[:, -1] = True
    return b


def region_stats(reg, n, return_dist=False):
    dist = ndimage.distance_transform_edt(~boundary(reg))
    idx = np.arange(1, n + 1)
    radius = np.asarray(ndimage.maximum(dist, reg, idx), np.float32)
    pos = ndimage.maximum_position(dist, reg, idx)
    if return_dist:
        return radius, pos, dist
    return radius, pos


def label_points(reg, n, radius, pos, dist, min_radius, max_extra=4):
    """Eine Zahl pro Flaeche; grosse, langgezogene Flaechen bekommen weitere Zahlen."""
    H, W = reg.shape
    spacing = max(H, W) / 5.0
    pts = []
    slices = ndimage.find_objects(reg)
    area = np.bincount(reg.ravel(), minlength=n + 1)
    for r in range(1, n + 1):
        cy, cx = pos[r - 1]
        pts.append((r, cy, cx, float(radius[r - 1])))
        sl = slices[r - 1]
        if sl is None or area[r] < (spacing * spacing) / 2:
            continue
        d = np.where(reg[sl] == r, dist[sl], 0.0)
        yy, xx = np.ogrid[sl[0].start:sl[0].stop, sl[1].start:sl[1].stop]
        chosen = [(cy, cx)]
        for _ in range(max_extra):
            for (py, px) in chosen[-1:]:
                d[(yy - py) ** 2 + (xx - px) ** 2 < spacing ** 2] = 0
            j = int(d.argmax())
            if d.flat[j] < min_radius * 1.5:
                break
            py, px = np.unravel_index(j, d.shape)
            py += sl[0].start
            px += sl[1].start
            chosen.append((py, px))
            pts.append((r, py, px, float(dist[py, px])))
    return pts


def clean_regions(lab, min_radius):
    """Entfernt Flaechen, in die keine lesbare Zahl passt, und fuellt sie mit den Nachbarfarben.
    Schrittweise von klein nach gross, damit Details erhalten bleiben statt mit wegzufallen."""
    steps = [1.0, 0.25 * min_radius, 0.5 * min_radius, 0.75 * min_radius] + [min_radius] * 4
    for r, thr in enumerate(steps):
        reg, n = regions_of(lab)
        radius, _ = region_stats(reg, n)
        small = np.concatenate([[False], radius < thr])
        bad = small[reg]
        log(f"Schritt {r + 1}: {n} Flaechen, {int(small.sum())} kleiner als Radius {thr:.1f}")
        if not bad.any():
            if thr >= min_radius:
                break
            continue
        if bad.all():
            break
        _, (iy, ix) = ndimage.distance_transform_edt(bad, return_indices=True)
        lab = lab[iy, ix]
    reg, n = regions_of(lab)
    radius, pos, dist = region_stats(reg, n, return_dist=True)
    return lab, reg, n, radius, pos, dist


# ------------------------------------------------------------------ Linien des Originals

def ink_lines(img):
    """Duenne dunkle Linien (Konturen, Strichzeichnung) als Maske. Grosse dunkle Flaechen gehoeren nicht dazu."""
    lum = np.asarray(img.convert("L")).astype(np.float32)
    size = max(5, int(round(max(lum.shape) / 140)) | 1)           # etwas breiter als die dickste Linie
    contrast = ndimage.grey_closing(lum, size=(size, size)) - lum  # dunkler als die helle Umgebung
    soft = (contrast > 28) & (lum < 130)
    parts, n = ndimage.label(soft, structure=np.ones((3, 3)))
    if not n:
        return soft
    idx = np.arange(1, n + 1)
    strong = np.asarray(ndimage.maximum(contrast, parts, idx)) > 55
    long_enough = np.array([max(s[0].stop - s[0].start, s[1].stop - s[1].start) >= max(lum.shape) / 110
                            for s in ndimage.find_objects(parts)])
    keep = np.concatenate([[False], strong & long_enough])        # Sprenkel und schwache Schatten fallen weg
    return keep[parts]


# ------------------------------------------------------------------ Schrift

def get_font(size, bold=False):
    names = (["arialbd.ttf", "DejaVuSans-Bold.ttf"] if bold else ["arial.ttf", "DejaVuSans.ttf"])
    for nm in names + ["segoeui.ttf", "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf"]:
        try:
            return ImageFont.truetype(nm, size)
        except OSError:
            continue
    return ImageFont.load_default(size)


def text_half_diag(font, text):
    l, t, r, b = font.getbbox(text)
    return 0.5 * float(np.hypot(r - l, b - t))


# ------------------------------------------------------------------ Hauptablauf

def sort_order(rgb):
    """Graue Toene nach Helligkeit, dann bunte Toene nach Farbton -> aehnliche Farben stehen beieinander."""
    lab = srgb_to_lab(rgb.reshape(-1, 1, 3)).reshape(-1, 3)
    chroma = np.hypot(lab[:, 1], lab[:, 2])
    hue = (np.degrees(np.arctan2(lab[:, 2], lab[:, 1])) + 360 + 30) % 360  # Rot-Toene zusammen
    key = [(0, -lab[i, 0], 0) if chroma[i] < 12 else (1, hue[i] // 25, -lab[i, 0]) for i in range(len(rgb))]
    return sorted(range(len(rgb)), key=lambda i: key[i])


def convert(image_path, out_dir=None, colors=20, detail="fine", palette=None, title=None,
            paper="A4", orientation="auto", lines="on"):
    """Bilddatei umwandeln und alles in out_dir (Standard: BILDNAME_pbn neben dem Bild) speichern."""
    base = os.path.splitext(os.path.basename(image_path))[0]
    out_dir = out_dir or os.path.join(os.path.dirname(os.path.abspath(image_path)), base + "_pbn")
    res = process(Image.open(image_path), colors, detail, palette, title or base, paper, orientation, lines)
    return save_result(res, out_dir)


def process(src, colors=20, detail="fine", palette=None, title="", paper="A4", orientation="auto", lines="on"):
    """PIL-Bild -> dict mit den drei Seiten (template, palette, preview) und den Palettendaten."""
    detail = DETAIL_ALIAS.get(detail, detail)
    if detail not in DETAIL:
        raise ValueError(f"detail muss {', '.join(DETAIL)} sein, nicht '{detail}'")
    cfg = DETAIL[detail]
    paper = str(paper or "A4").upper()
    if paper not in PAPERS:
        raise ValueError(f"paper muss {', '.join(PAPERS)} sein, nicht '{paper}'")
    orientation = str(orientation or "auto").lower()
    if orientation not in ORIENTATIONS:
        raise ValueError(f"orientation muss {', '.join(ORIENTATIONS)} sein, nicht '{orientation}'")
    scale = PAPERS[paper][0] / A4[0]
    colors = max(2, min(int(colors), 60))
    src = src.convert("RGB")
    # 1) Arbeitsgroesse
    w0, h0 = src.size
    s = cfg["work"] * scale / max(w0, h0)
    W, H = max(1, round(w0 * s)), max(1, round(h0 * s))
    img = src.resize((W, H), Image.LANCZOS)
    if str(lines or "on").lower() != "off":
        # Linien vor der Farbwahl uebermalen, damit sie die Flaechenfarben nicht abdunkeln - gedruckt werden sie spaeter
        mask = ndimage.binary_dilation(ink_lines(img))
        if mask.any() and not mask.all():
            _, (iy, ix) = ndimage.distance_transform_edt(mask, return_indices=True)
            img = Image.fromarray(np.asarray(img)[iy, ix])
    img = img.filter(ImageFilter.MedianFilter(cfg["smooth"]))
    rgb = np.asarray(img)
    lab_px = srgb_to_lab(rgb).reshape(-1, 3)

    # Seitenlayout (Hoch- oder Querformat) und Massstab Arbeit -> Druck
    pw, ph = PAPERS[paper]
    upright = H >= W if orientation == "auto" else orientation == "portrait"
    page = (pw, ph) if upright else (ph, pw)
    box_w, box_h = page_box(page)
    S = min(box_w / W, box_h / H)
    font = get_font(cfg["font"])
    min_radius = (text_half_diag(font, "88") + 3) / S
    log(f"Arbeitsgroesse {W}x{H}, Druckfaktor {S:.2f}, min. Radius {min_radius:.1f} px")

    # 2) Farben reduzieren
    names = None
    if palette:
        pnames, prgb = load_palette(palette)
        plab = srgb_to_lab(prgb.reshape(-1, 1, 3)).reshape(-1, 3)
        idx = nearest(lab_px, plab)
        counts = np.bincount(idx, minlength=len(prgb))
        keep = np.argsort(-counts)[:colors]
        keep = keep[counts[keep] > 0]
        idx = keep[nearest(lab_px, plab[keep])]
        lab_map = idx.reshape(H, W)
        names_all, rgb_all = pnames, prgb
    else:
        centers = kmeans(lab_px, colors)
        lab_map = nearest(lab_px, centers).reshape(H, W)

    # leichte Glaettung der Farbzuordnung (entfernt Pixelrauschen an Kanten)
    lab_map = np.asarray(Image.fromarray(lab_map.astype(np.uint8)).filter(ImageFilter.ModeFilter(5)))

    # 3) zu kleine Flaechen entfernen
    lab_map, reg, n, radius, pos, dist = clean_regions(lab_map, min_radius)
    points = label_points(reg, n, radius, pos, dist, min_radius)

    # 4) Palette bestimmen und neu nummerieren
    used = np.unique(lab_map)
    if palette:
        pal_rgb = rgb_all[used]
        names = [names_all[i] for i in used]
    else:
        flat = lab_map.ravel()
        pal_rgb = np.array([rgb.reshape(-1, 3)[flat == u].mean(0) for u in used]).round().astype(np.uint8)
    order = sort_order(pal_rgb)
    ca_names = [color_name(c) for c in pal_rgb]
    pal_rgb = pal_rgb[order]
    if names:
        names = [names[i] for i in order]
    else:
        names = ["ca. " + ca_names[i] for i in order]
    remap = np.zeros(int(used.max()) + 1, np.int32)
    for new, old_i in enumerate(order):
        remap[used[old_i]] = new
    lab_map = remap[lab_map]
    k = len(pal_rgb)
    share = np.bincount(lab_map.ravel(), minlength=k) / lab_map.size
    reg_color = np.zeros(n + 1, np.int32)
    reg_color[reg.ravel()] = lab_map.ravel()

    # 5) auf Druckgroesse bringen, Kanten glaetten
    OW, OH = round(W * S), round(H * S)
    big = Image.fromarray(lab_map.astype(np.uint8)).resize((OW, OH), Image.NEAREST)
    mf = max(3, min(9, int(round(S)) | 1))
    big = np.asarray(big.filter(ImageFilter.ModeFilter(mf)))
    edge = np.zeros(big.shape, bool)
    dh = big[:, :-1] != big[:, 1:]
    dv = big[:-1, :] != big[1:, :]
    edge[:, :-1] |= dh
    edge[:, 1:] |= dh
    edge[:-1, :] |= dv
    edge[1:, :] |= dv
    edge[0, :] = edge[-1, :] = edge[:, 0] = edge[:, -1] = True

    # Linien des Originals in Druckaufloesung; Zahlen ruecken in die freie Mitte neben ihnen
    ink = np.zeros(big.shape, bool)
    if str(lines or "on").lower() != "off":
        ink = ink_lines(src.resize((OW, OH), Image.LANCZOS))
        small = np.asarray(Image.fromarray(ink.astype(np.uint8) * 255).resize((W, H), Image.BOX)) > 90
        free = np.where(small, 0, reg)
        dist2 = ndimage.distance_transform_edt(~boundary(reg) & ~small)
        spots = ndimage.maximum_position(dist2, free, np.arange(1, n + 1))
        room2 = np.asarray(ndimage.maximum(dist2, free, np.arange(1, n + 1)), np.float32)
        # Flaechen, die fast ganz unter Linien liegen, bekommen keine Zahl - dort gibt es nichts auszumalen
        points = [(r, spots[r - 1][0], spots[r - 1][1], float(room2[r - 1])) for r in range(1, n + 1)
                  if room2[r - 1] >= min_radius * 0.45]

    # Vorlage
    tpl = np.full((OH, OW, 3), 255, np.uint8)
    tpl[edge] = LINE_RGB
    tpl[ink] = INK_RGB
    tpl_img = Image.fromarray(tpl)
    d = ImageDraw.Draw(tpl_img)
    for r, cy, cx, rad in points:
        num = str(reg_color[r] + 1)
        x, y = (cx + 0.5) * S, (cy + 0.5) * S
        f = font
        room = rad * S
        if text_half_diag(f, num) > room:  # sollte selten sein
            f = get_font(max(12, int(cfg["font"] * room / (text_half_diag(f, num) + 1))))
        d.text((x, y), num, fill=NUM_RGB, font=f, anchor="mm")

    # Vorschau (ausgemalt)
    prev = pal_rgb[big].copy()
    prev[edge] = (prev[edge].astype(np.int32) * 6 // 10).astype(np.uint8)
    prev[ink] = INK_RGB
    prev_img = Image.fromarray(prev)

    # 6) Seiten zusammenbauen
    page_tpl = make_page(tpl_img, page, pal_rgb, title, legend=True)
    page_prev = make_page(prev_img, page, pal_rgb, (title + " - Vorschau").strip(" -"), legend=True)
    page_pal = make_palette_page(pal_rgb, names, share, title)
    if (pw, ph) != A4:                                  # alle Papiere haben dasselbe Seitenverhaeltnis
        page_pal = page_pal.resize((pw, ph), Image.LANCZOS)

    rows = []
    for i, c in enumerate(pal_rgb):
        hx = "#%02X%02X%02X" % tuple(int(v) for v in c)
        rows.append({"nr": i + 1, "name": names[i] if names else "", "hex": hx,
                     "rgb": [int(v) for v in c], "share_percent": round(float(share[i]) * 100, 2)})
    log(f"fertig: {n} Flaechen, {k} Farben")
    return {"title": title, "regions": n, "colors": k, "palette": rows,
            "pages": {"template": page_tpl, "palette": page_pal, "preview": page_prev}}


def save_result(res, out_dir, prefix=""):
    """Speichert PNGs, PDF, CSV und JSON. prefix wird vor die Dateinamen gesetzt."""
    os.makedirs(out_dir, exist_ok=True)
    pg = res["pages"]
    files = {
        "template": os.path.join(out_dir, prefix + "vorlage.png"),
        "palette": os.path.join(out_dir, prefix + "palette.png"),
        "preview": os.path.join(out_dir, prefix + "vorschau.png"),
        "pdf": os.path.join(out_dir, prefix + "malen-nach-zahlen.pdf"),
        "csv": os.path.join(out_dir, prefix + "palette.csv"),
        "json": os.path.join(out_dir, prefix + "palette.json"),
    }
    for key in ("template", "palette", "preview"):
        pg[key].save(files[key], dpi=(DPI, DPI))
    pg["template"].save(files["pdf"], save_all=True, append_images=[pg["palette"], pg["preview"]], resolution=DPI)
    with open(files["csv"], "w", newline="", encoding="utf-8-sig") as f:
        wr = csv.writer(f, delimiter=";")
        wr.writerow(["Nr", "Name", "HEX", "R", "G", "B", "Anteil %"])
        for r_ in res["palette"]:
            wr.writerow([r_["nr"], r_["name"], r_["hex"], *r_["rgb"], str(r_["share_percent"]).replace(".", ",")])
    with open(files["json"], "w", encoding="utf-8") as f:
        json.dump({"title": res["title"], "regions": res["regions"], "colors": res["palette"]},
                  f, ensure_ascii=False, indent=2)
    return {"folder": out_dir, "files": files, "regions": res["regions"], "colors": res["colors"],
            "palette": res["palette"]}


def page_metrics(page):
    """Rand und Hoehe der Farbleiste, passend zum Papier."""
    k = min(page) / A4[0]
    return round(MARGIN * k), round(LEGEND_H * k)


def page_box(page):
    margin, legend = page_metrics(page)
    return page[0] - 2 * margin, page[1] - 2 * margin - legend


def make_page(img, page, pal_rgb, title, legend=True):
    pg = Image.new("RGB", page, "white")
    margin, legend_h = page_metrics(page)
    box_w, box_h = page_box(page)
    x0 = margin + (box_w - img.width) // 2
    y0 = margin + (box_h - img.height) // 2
    pg.paste(img, (x0, y0))
    if legend:
        gap = legend_h // 8
        draw_legend(pg, pal_rgb, margin, page[1] - margin - legend_h + gap, box_w, legend_h - gap)
    return pg


def draw_legend(pg, pal_rgb, x, y, w, h):
    d = ImageDraw.Draw(pg)
    k = len(pal_rgb)
    rows = 1 if k <= 20 else 2 if k <= 40 else 3
    per_row = -(-k // rows)
    cell = min(w // per_row, 150)
    row_h = h // rows
    f = get_font(max(18, min(34, int(cell * 0.28))), bold=True)
    # Farbfeld nie hoeher als die Zeile samt Zahl darunter (kleines Papier, mehrere Zeilen)
    sw = min(int(cell * 0.62), row_h - int(getattr(f, "size", 24)) - 14)
    for i, c in enumerate(pal_rgb):
        r, col = divmod(i, per_row)
        n_in_row = min(per_row, k - r * per_row)
        cx = x + (w - n_in_row * cell) // 2 + col * cell + cell // 2
        cy = y + r * row_h
        d.rectangle([cx - sw // 2, cy, cx + sw // 2, cy + sw], fill=tuple(int(v) for v in c), outline=(60, 60, 60), width=2)
        d.text((cx, cy + sw + 6), str(i + 1), fill=(40, 40, 40), font=f, anchor="mt")


def make_palette_page(pal_rgb, names, share, title):
    pg = Image.new("RGB", A4, "white")
    d = ImageDraw.Draw(pg)
    d.text((MARGIN, MARGIN), "Farbpalette", fill=(30, 30, 30), font=get_font(80, bold=True))
    if title:
        d.text((MARGIN, MARGIN + 100), title, fill=(90, 90, 90), font=get_font(40))
    k = len(pal_rgb)
    cols = 2 if k > 15 else 1
    top = MARGIN + 200
    rows = -(-k // cols)
    row_h = min(200, (A4[1] - top - MARGIN) // rows)
    col_w = (A4[0] - 2 * MARGIN) // cols
    sw = int(row_h * 0.8)
    fn = get_font(max(26, int(row_h * 0.30)), bold=True)
    fl = get_font(max(24, int(row_h * 0.25)), bold=True)
    ft = get_font(max(20, int(row_h * 0.19)))
    for i, c in enumerate(pal_rgb):
        col, r = divmod(i, rows)
        x = MARGIN + col * col_w
        y = top + r * row_h
        rgb_t = tuple(int(v) for v in c)
        d.rectangle([x, y, x + sw, y + sw], fill=rgb_t, outline=(60, 60, 60), width=3)
        lum = 0.299 * rgb_t[0] + 0.587 * rgb_t[1] + 0.114 * rgb_t[2]
        d.text((x + sw / 2, y + sw / 2), str(i + 1), fill=(0, 0, 0) if lum > 140 else (255, 255, 255),
               font=fn, anchor="mm")
        tx = x + sw + 30
        hx = "#%02X%02X%02X" % rgb_t
        line1 = names[i] if names else hx
        line2 = (f"{hx}   " if names else "") + f"RGB {rgb_t[0]}, {rgb_t[1]}, {rgb_t[2]}"
        line3 = f"Anteil {share[i] * 100:.1f} %".replace(".", ",")
        d.text((tx, y), line1, fill=(30, 30, 30), font=fl)
        d.text((tx, y + sw * 0.42), line2, fill=(80, 80, 80), font=ft)
        d.text((tx, y + sw * 0.70), line3, fill=(120, 120, 120), font=ft)
    return pg


def main():
    ap = argparse.ArgumentParser(description="Bild -> Malen-nach-Zahlen-Vorlage mit Farbpalette")
    ap.add_argument("images", nargs="+")
    ap.add_argument("--colors", type=int, default=20, help="Anzahl Farben (Standard 20)")
    ap.add_argument("--detail", default="fine", choices=list(DETAIL) + list(DETAIL_ALIAS),
                    help="very_fine, fine, medium oder coarse (auch sehr-fein, fein, mittel, grob)")
    ap.add_argument("--paper", default="A4", type=str.upper, choices=list(PAPERS), help="Papierformat")
    ap.add_argument("--orientation", default="auto", choices=ORIENTATIONS, help="hoch (portrait), quer (landscape) oder wie das Bild")
    ap.add_argument("--lines", default="on", choices=("on", "off"), help="dunkle Linien des Originals mitdrucken")
    ap.add_argument("--palette", help="JSON-Datei mit eigenen Farben")
    ap.add_argument("--target", help="Zielordner (Standard: BILDNAME_pbn neben dem Bild)")
    a = ap.parse_args()
    for b in a.images:
        res = convert(b, a.target if len(a.images) == 1 else None, a.colors, a.detail, a.palette,
                      None, a.paper, a.orientation, a.lines)
        print(f"{b}: {res['regions']} Flaechen, {res['colors']} Farben -> {res['folder']}")


if __name__ == "__main__":
    main()
