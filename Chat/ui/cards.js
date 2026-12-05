// ------------------------------------------------------------------ Prompt-Karten im Bilder-Reiter
// Links Kategorien, Suche und Kartenraster, rechts die Szene: Karten antippen → Tags landen (mit Gewicht) im Prompt.
// Katalog mit deutschen Namen: cards/catalog.json (eigene Liste). Bilder: Paket von „danbooru_tag_mochi“ (bosen12,
// CC BY 4.0), lädt der Chat auf Wunsch nach <Datenordner>\cards\ (CardArt.cs). Alle übrigen Tags des Pakets stehen je
// Kategorie unter „Weitere“, englisch, bis sie übersetzt sind. Figuren kommen vom Bild-MCP (GET /characters).

const cards = {
  catalog: null,              // { categories: [{ id, name, icon, groups: [{ name, nsfw?, cards: [[tag, deutsch], …] }] }] }
  known: new Map(),           // Tag → { de, cat, nsfw } aus dem Katalog
  order: new Map(),           // Kategorie-Id → Position (Reihenfolge im Prompt)
  art: { state: "unknown", base: "", files: null, credit: "" },
  extra: null,                // Kategorie-Id → [Tags] aus dem Bildpaket, die nicht im Katalog stehen
  exclusive: new Map(),       // Tag → [Set] Ausschluss-Gruppen: je Bereich höchstens eine Karte einer Gruppe
  // Szene: Figuren mit eigenen Karten, Allgemein, Ausschließen (Negativ), Rezept-Stile, Extras
  scene: { figures: [], general: [], negative: [], styles: [], extras: [] },   // Karten: { tag, weight, cat }
  target: null,               // Figur, zu der Karten-Klicks gehen (null = Allgemein)
  figures: null,              // Figuren vom Bild-MCP; null = noch nicht geladen, undefined = lädt
  figuresError: "",
  extrasList: null,           // Extras vom Bild-MCP (wie figures)
  extrasError: "",
  images: { characters: new Map(), extras: new Map() },   // Name → { src, nsfwLevel }
  recipeFamilies: null,       // Rezept → Modellfamilie (vom Bild-MCP)
  tab: "all",                 // Kategorie-Id, "all", "figures", "extras" oder "gallery"
};

/** Begriffe, die auf Minderjährige hindeuten: solche Karten gibt es nie. */
const MINOR_TERMS = /\b(loli|lolis|lolicon|shota|shotas|shotacon|child|children|kid|kids|toddler|toddlers|infant|preteen|teen|teens|teenage|teenager|underage|aged down|young girl|young boy|little girl|little boy|elementary school|kindergarten|kinder|minderjährig)\b/i;
/** Zusätzlich gesperrt, sobald die Szene NSFW ist (NSFW nur mit Erwachsenen). */
const NSFW_MINOR_TERMS = /\b(school uniform|schoolgirl|schoolboy|serafuku|randoseru|school swimsuit|gym uniform|kindergarten uniform|flat chest|petite)\b/i;

// Einordnung der übrigen Tags des Bildpakets („Weitere“): erste passende Regel gewinnt, sonst „Dinge“.
const EXTRA_RULES = [
  ["people", /^\d+(girls?|boys?|others?)$|^multiple (girls|boys|others)$|\b(couple|harem|family|siblings|sisters|brothers|twins|mother|father|daughter|son|wife|husband|people|crowd|woman|man|girl|boy|female|male)\b/],
  ["face", /^[^a-z]*$/],   // nur Zeichen wie "!?", ":3", "^^^" – Ausdrucks-Symbole
  ["accessories", /hair ornament|hairclip|hair ?band|hair ribbon|hair bow|hair flower|hairpin|hair tie|scrunchie|earring|necklace|choker|bracelet|\bring\b|jewelry|glasses|eyewear|goggles|headband|\bribbon|bowtie|\bbow\b|scarf|gloves|mask\b|\bhat\b|\bcap\b|helmet|crown|tiara|headwear|headphones|headset|\bbag\b|backpack|\bbelt\b|wristwatch|piercing|brooch|veil|wristband|armband|eyepatch|bandana|umbrella|parasol|fan\b|pendant|anklet|hair stick|kanzashi/],
  ["legs", /thighhighs|socks|kneehighs|pantyhose|legwear|stockings|boots|shoes|sneakers|heels|sandals|loafers|slippers|footwear|leggings|garter|barefoot|leg warmers|\bgeta\b|zouri|tabi/],
  ["clothes", /uniform|dress|shirt|skirt|jacket|coat|sweater|hoodie|kimono|yukata|hakama|apron|\bvest\b|blouse|pants|shorts|jeans|swimsuit|bikini|leotard|bodysuit|armor|cape|cloak|robe|\bsuit\b|tuxedo|overalls|camisole|tank top|crop top|sleeve|collar|necktie|\btie\b|cardigan|outfit|costume|clothes|clothing|sailor|\bmaid\b|\bnun\b|nurse|lingerie|\bbra\b|panties|underwear|pajamas|gown|qipao|china dress|poncho|corset|frill|\blace\b|\bhood\b|\bsash\b|\bobi\b|buttons|zipper|pocket|cosplay|\bwear\b|attire|capelet|jersey|tracksuit|bodystocking|harness|epaulettes|cuffs|raincoat|parka|trench/],
  ["hair", /\bhair|bangs|ponytail|twintails|braid|\bbun\b|ahoge|sidelocks|drill|bob cut|hime cut|pixie cut|undercut|mohawk|afro|dreadlocks|forelock|cowlick/],
  ["face", /\beyes?\b|eyebrow|eyelash|mouth|smile|grin|frown|blush|tears|crying|teeth|\bfangs?\b|tongue|\blips\b|lipstick|makeup|expression|\bface\b|pout|smirk|wink|angry|\bsad\b|happy|surprised|scared|embarrassed|\bnose\b|freckles|\bmole\b|pupils|sclera|heterochromia|eyeshadow|eyeliner|^[:;>^]/],
  ["body", /breast|\bchest\b|\bbody\b|\bskin\b|muscular|\babs\b|navel|stomach|waist|\bhips\b|thigh|\btail\b|\bears\b|wings|horns|\bhalo\b|claws?\b|scales|\bfur\b|\btan\b|tanlines|\bscar\b|tattoo|\btall\b|curvy|plump|skinny|\belf\b|demon|angel|android|robot|cyborg|monster|kemonomimi|furry|pointy ears|\bfins?\b|tentacle|collarbone|shoulders|armpits|\bback\b|\bneck\b|fingernails|nail polish/],
  ["pose", /holding|sitting|standing|lying|kneeling|squatting|running|walking|jumping|leaning|crossed|\barms?\b|\bhands?\b|finger|\blegs?\b|\bpose\b|reaching|pointing|waving|hugging|carrying|eating|drinking|sleeping|reading|singing|dancing|playing|fighting|kicking|punching|stretching|\bbent\b|on back|on stomach|on side|looking|grabbing|touching|crouching|\bhug\b|kiss|salute|peace sign|thumbs up|\bfist\b|riding|swimming|flying|falling|floating|cooking|bathing|writing|drawing|shopping|\bv\b|hand on|hands on|head tilt|wariza|seiza|indian style|knees/],
  ["view", /\bfrom (above|below|behind|side|outside)|\bview\b|\bshot\b|\bfocus\b|close-up|portrait|upper body|lower body|full body|\bprofile\b|\bangle\b|perspective|fisheye|\bpov\b|dutch|cropped|split screen|multiple views|zoom|out of frame|head out of frame/],
  ["light", /\blight|lighting|shadow|sunset|sunrise|sunlight|moonlight|\bglow|backlighting|lens flare|bokeh|\bblur|\bdark\b|\bnight\b|evening|twilight|\brain\b|\bsnow|\bfog\b|\bmist\b|\bsmoke\b|sparkle|\bfire\b|\bflames?\b|aurora|rainbow|depth of field|light particles|god rays|\bdusk\b|\bdawn\b/],
  ["place", /background|outdoors|indoors|\broom\b|\bcity|\btown\b|forest|\bbeach\b|ocean|\bsea\b|\blake\b|river|mountain|\bsky\b|\bclouds?\b|\bfield\b|garden|\bpark\b|street|\broad\b|building|\bhouse\b|castle|church|temple|shrine|school|classroom|library|\bcafe\b|restaurant|kitchen|bedroom|bathroom|\boffice\b|station|\btrain\b|bridge|desert|\bcave\b|\bspace\b|planet|ruins|village|scenery|landscape|nature|\bgrass\b|\btrees?\b|\bpool\b|onsen|\bstage\b|alley|rooftop|\bwindow\b|interior|cityscape|\bwater\b|underwater|waterfall|\bbed\b|\bcouch\b|\bstairs\b|\bhallway\b/],
  ["style", /\bstyle\b|\bart\b|parody|monochrome|greyscale|sepia|sketch|lineart|watercolor|painting|\bpixel|chibi|realistic|traditional media|\bretro\b|anime coloring|limited palette|pastel|flat color|\bcomic\b|\bmanga\b|\bborder\b|\bink\b|screentone|8-bit|vaporwave|cyberpunk|steampunk|abstract|\bposter\b|\bcover\b|silhouette|halftone|gradient|colorful|spot color|graphite|\bmarker\b|crayon|pencil|\bmedium\b|cover page|4koma|chromatic aberration|film grain|jpeg artifacts|scan|official art|\bmeme\b|koma\b/],
];

// ---------------- Laden

// Katalog = eingebettete Liste (jugendfrei) + private Zusatzkarten vom Bild-MCP (cards.local.json, z. B. NSFW).
// NSFW-Karten stehen bewusst nicht im Repo und nicht in der exe.
let baseCategories = null, baseExclusive = [], localCategories = [], localState = null;   // localState: null | "loading" | "done"

fetch("cards/catalog.json").then((r) => r.json()).then((c) => {
  baseCategories = c.categories;
  baseExclusive = c.exclusive || [];
  buildCatalog();
}).catch((e) => console.warn("Kartenkatalog nicht geladen", e));
post({ type: "cardArt" });

/** Liste und Zusatzkarten zusammenführen (gleiche Kategorie-Id = Gruppen anhängen), Sperrliste anwenden. */
function buildCatalog() {
  if (!baseCategories) return;
  const clean = (g, nsfw) => ({ ...g, nsfw: !!g.nsfw || nsfw, cards: (g.cards || []).filter(([t, de]) => t && !MINOR_TERMS.test(t) && !MINOR_TERMS.test(de || "")) });
  const categories = baseCategories.map((k) => ({ ...k, groups: k.groups.map((g) => clean(g, false)) }));
  for (const k of localCategories) {
    if (!k?.id || !Array.isArray(k.groups)) continue;
    const groups = k.groups.map((g) => clean(g, k.id === "nsfw"));
    const same = categories.find((x) => x.id === k.id);
    if (same) same.groups.push(...groups); else categories.push({ id: k.id, name: k.name || k.id, icon: k.icon || "🃏", groups });
  }
  cards.catalog = { categories };
  cards.known.clear(); cards.order.clear();
  categories.forEach((k, i) => {
    cards.order.set(k.id, i);
    for (const g of k.groups) for (const [t, de] of g.cards) if (!cards.known.has(t)) cards.known.set(t, { de: de || t, cat: k.id, group: g.name, nsfw: g.nsfw });
  });
  cards.exclusive.clear();
  for (const list of [...baseExclusive, ...localCategories.flatMap((k) => k?.exclusive || [])]) {
    const set = new Set(list);
    for (const t of list) { if (!cards.exclusive.has(t)) cards.exclusive.set(t, []); cards.exclusive.get(t).push(set); }
  }
  cards.extra = null;
  showImageLeft();
}

/** Antwort des Chats mit den Zusatzkarten des Bild-MCP. */
function cardLocal(m) {
  localCategories = m.categories || [];
  localState = m.error ? null : "done";   // bei Fehler beim nächsten Werkzeugwechsel noch einmal
  buildCatalog();
}

/** Kategorie zeigen? Reine NSFW-Kategorien nur mit Haken „NSFW zeigen“; Reiter ohne Kategorie (Figuren, Galerie) immer. */
const categoryShown = (k) => !k || nsfwShown() || k.groups.some((g) => !g.nsfw);
const hasNsfwCards = () => [...cards.known.values()].some((c) => c.nsfw);

/** Antwort des Chats zum Bildpaket: missing | loading (progress, text) | ready (base, files, credit). */
function cardArt(m) {
  if (m.state === "loading") { cards.art.state = "loading"; cards.art.progress = m.progress || 0; cards.art.text = m.text || "Kartenbilder werden geladen …"; showCardNote(); return; }
  cards.art = { state: m.state, base: m.base || cards.art.base, files: m.files || null, credit: m.credit || cards.art.credit, error: m.error || "" };
  cards.extra = null;
  showImageLeft();
}

/** Figuren vom Bild-MCP (ohne Bilder; die kommen einzeln als cardImage) und Rezept → Modellfamilie. */
function cardCharacters(m) {
  cards.figures = m.characters || [];
  cards.figuresError = m.error || "";
  if (m.recipeFamilies) cards.recipeFamilies = m.recipeFamilies;
  if (["figures", "extras"].includes(cards.tab)) showCardGrid();
  showScene();
}

/** Extras (Zusatz-LoRAs) vom Bild-MCP. */
function cardExtras(m) {
  cards.extrasList = m.extras || [];
  cards.extrasError = m.error || "";
  if (cards.tab === "extras") showCardGrid();
}

/** Bild einer Figur oder eines Extras (reference.png bzw. Vorschau von Civitai) ist da. */
function cardImage(m) {
  cards.images[m.kind]?.set(m.name, { src: m.src, nsfwLevel: m.nsfwLevel || 1 });
  for (const img of document.querySelectorAll(`#cardGrid .card[data-kind="${m.kind}"][data-name="${CSS.escape(m.name)}"] .cardPic`)) fillPic(img, m.kind, m.name);
}

/** Übrige Tags des Bildpakets je Kategorie (englisch). */
function extraCards() {
  if (cards.extra || !cards.art.files || !cards.catalog) return cards.extra || new Map();
  const map = new Map();
  for (const tag of Object.keys(cards.art.files)) {
    if (cards.known.has(tag) || MINOR_TERMS.test(tag)) continue;
    const cat = (EXTRA_RULES.find(([, re]) => re.test(tag)) || ["things"])[0];
    if (!map.has(cat)) map.set(cat, []);
    map.get(cat).push(tag);
  }
  for (const list of map.values()) list.sort();
  return cards.extra = map;
}

// ---------------- Werkzeug, Rezept, Figuren und Extras des Werkzeugs

const currentImageTool = () => state.tools.find((x) => x.name === $("#imageTool").value);
const toolHasPrompt = () => !!currentImageTool()?.schema?.properties?.prompt;
const toolHas = (p) => !!currentImageTool()?.schema?.properties?.[p];
const promptField = () => $('#imageFields [data-field="prompt"]');
const negativeField = () => $('#imageFields [data-field="negative"]');
const nsfwShown = () => $("#cardNsfw").checked;

/** Figuren, die das gewählte Werkzeug kennt (aus der Beschreibung des Parameters character); null = keine Figuren. */
function toolFigures() {
  const d = currentImageTool()?.schema?.properties?.character?.description;
  if (!d) return null;
  return new Map([...(d.split("): ").pop() || "").matchAll(/([\w.-]+) = ([^,]*)/g)].map(([, n, a]) => [n, a.trim()]));
}

/** Extras, die das gewählte Werkzeug kennt (Namen aus der Beschreibung des Parameters extras). */
function toolExtras() {
  const d = currentImageTool()?.schema?.properties?.extras?.description;
  if (!d) return null;
  return new Set([...(d.split("Familie X: ").pop() || "").matchAll(/(?:^|; )([\w.-]+) \(/g)].map((m) => m[1]));
}

/** Rezept-Stile (mit LoRA) des Werkzeugs, aus der Werkzeugbeschreibung. */
const toolStyles = () => (toolHas("style") ? choicesFrom(currentImageTool().description).styles : []);

/** Modellfamilie des gewählten Rezepts (bei „automatisch“ des Standard-Rezepts); null = unbekannt (alles zeigen). */
function currentFamily() {
  const w = currentImageTool(); if (!w || !cards.recipeFamilies) return null;
  let recipe = $('#imageFields [data-field="recipe"]')?.value;
  if (!recipe) recipe = choicesFrom(w.description).recipes.find((r) => r.isDefault)?.name;
  return (recipe && cards.recipeFamilies[recipe]) || null;
}
const fitsModel = (x) => { const f = currentFamily(); return !f || x.tags_only || !x.families || x.families.includes(f); };

// ---------------- Linke Seite: Reiter, Hinweis, Raster

/** Ansicht links: der gewählte Reiter; ohne Karten (Werkzeug ohne Prompt, Katalog fehlt) die Galerie. */
const cardsAvailable = () => toolHasPrompt() && !!cards.catalog;
const leftView = () => (cardsAvailable() ? cards.tab : "gallery");

function showImageLeft() {
  // NSFW-Schalter nur, wenn es NSFW-Karten gibt (private Zusatzkarten des Bild-MCP)
  $("#cardNsfw").parentElement.hidden = !hasNsfwCards();
  if (!categoryShown(cards.catalog?.categories.find((k) => k.id === cards.tab))) cards.tab = "all";
  if (cards.tab === "figures" && !toolFigures()) cards.tab = "all";
  if (cards.tab === "extras" && !toolExtras()) cards.tab = "all";
  const view = leftView();
  $("#cardTabs").hidden = !cardsAvailable();
  $("#cardTools").hidden = view === "gallery";
  $("#gallery").hidden = view !== "gallery";
  $("#cardGrid").hidden = view === "gallery";
  sceneBox.hidden = !toolHasPrompt();
  showCardTabs();
  showCardNote();
  if (view !== "gallery") showCardGrid();
  showScene();
}

function showCardTabs() {
  const bar = $("#cardTabs"); bar.innerHTML = "";
  if (!cards.catalog) return;
  const tab = (id, icon, name, title) => {
    const b = el("button", "cardTab" + (cards.tab === id && !$("#cardSearch").value.trim() ? " on" : ""));
    b.append(el("span", "icon", icon), el("span", null, name)); b.title = title || name;
    b.onclick = () => { $("#cardSearch").value = ""; cards.tab = id; showImageLeft(); if (id !== "gallery") $("#cardGrid").scrollTop = 0; };
    bar.append(b);
  };
  tab("all", "🗂", "Alle", "Alle Karten auf einen Blick");
  for (const k of cards.catalog.categories) if (categoryShown(k)) tab(k.id, k.icon, k.name);
  if (toolFigures()) tab("figures", "👤", "Figuren", "Figuren aus dem Figuren-Ordner des Bild-MCP");
  if (toolExtras()) tab("extras", "🧩", "Extras", "Zusatz-LoRAs (Kleidung, Pose, Stil …) aus dem Extras-Ordner des Bild-MCP");
  bar.append(el("span", "spacer"));
  tab("gallery", "🖼", "Galerie", "Bisher erzeugte Bilder");
}

/** Hinweis über dem Raster: Bildpaket fehlt (mit Knopf), lädt (mit Balken) oder Fehler. */
function showCardNote() {
  const n = $("#cardArtNote"); n.innerHTML = "";
  const a = cards.art;
  n.hidden = leftView() === "gallery" || ["figures", "extras"].includes(cards.tab) || (a.state !== "missing" && a.state !== "loading");
  if (n.hidden) return;
  if (a.state === "loading") {
    n.append(el("div", null, a.text));
    const bar = el("div", "cardProgress"); const fill = el("div"); fill.style.width = Math.round((a.progress || 0) * 100) + "%"; bar.append(fill); n.append(bar);
    return;
  }
  n.append(el("div", null, "Die Karten haben noch keine Bilder. Das Bildpaket (96 MB) kommt von GitHub aus dem Projekt „danbooru_tag_mochi“; die Bilder stehen unter CC BY 4.0."));
  if (a.error) n.append(el("div", "error", a.error));
  const b = el("button", "btn accent small", "Kartenbilder laden");
  b.onclick = () => { cards.art.state = "loading"; cards.art.progress = 0; cards.art.text = "Kartenbilder werden geladen …"; showCardNote(); post({ type: "cardArtDownload" }); };
  n.append(b);
}

function showCardGrid() {
  const g = $("#cardGrid"); g.innerHTML = "";
  if (!cards.catalog) return;
  const q = $("#cardSearch").value.trim().toLowerCase();
  if (q) { showSearch(g, q); return; }
  if (cards.tab === "figures") { showFigures(g); return; }
  if (cards.tab === "extras") { showExtras(g); return; }
  if (cards.tab === "all") {
    for (const k of cards.catalog.categories) {
      if (!categoryShown(k)) continue;
      g.append(el("h3", "cardCatHead", k.icon + " " + k.name));
      showGroups(g, k);
    }
    showCredit(g);
    return;
  }
  const k = cards.catalog.categories.find((c) => c.id === cards.tab);
  if (!k) return;
  showGroups(g, k);
  const more = extraCards().get(k.id) || [];
  if (more.length) {
    // erst beim Aufklappen bauen – es können tausende sein
    const d = el("details", "cardMore");
    d.append(el("summary", "cardGroupHead", `Weitere (${more.length}, noch englisch)`));
    d.ontoggle = () => {
      if (!d.open || d.querySelector(".cardList")) return;
      const list = el("div", "cardList");
      for (const t of more) list.append(cardEl(t, "", false));
      d.append(list);
    };
    g.append(d);
  }
  showCredit(g);
}

function showGroups(g, k) {
  // Rezept-Stile (mit LoRA) im Reiter Stil vorn
  if (k.id === "style" && toolStyles().length) {
    g.append(el("h4", "cardGroupHead", "Stile mit LoRA (je nach Rezept)"));
    const list = el("div", "cardList");
    for (const s of toolStyles()) {
      const b = el("button", "card styleLora" + (cards.scene.styles.includes(s) ? " on" : ""));
      b.title = `Rezept-Stil „${s}“: lädt zusätzlich eine Stil-LoRA`;
      const pic = el("div", "cardPic"); pic.append(el("span", "cardNoPic big", "🎨"));
      b.append(pic, el("span", "cardName", s), el("span", "cardTag", "Stil mit LoRA"));
      b.onclick = () => { toggleIn(cards.scene.styles, s); sceneChanged(); };
      list.append(b);
    }
    g.append(list);
  }
  for (const grp of k.groups) {
    if (grp.nsfw && !nsfwShown()) continue;
    if (!grp.cards.length) continue;
    g.append(el("h4", "cardGroupHead", grp.name));
    const list = el("div", "cardList");
    for (const [t, de] of grp.cards) list.append(cardEl(t, de, grp.nsfw));
    g.append(list);
  }
}

function showSearch(g, q) {
  const hits = [];
  for (const [t, c] of cards.known) {
    if (c.nsfw && !nsfwShown()) continue;
    if (t.includes(q) || c.de.toLowerCase().includes(q)) hits.push([t, c.de, c.nsfw]);
  }
  for (const list of extraCards().values()) for (const t of list) if (t.includes(q)) hits.push([t, "", false]);
  const shown = hits.slice(0, 400);
  g.append(el("h4", "cardGroupHead", hits.length ? `${hits.length} Treffer` + (hits.length > shown.length ? ` – die ersten ${shown.length}` : "") : "Keine Karte gefunden. Der Begriff lässt sich trotzdem rechts als eigener Text schreiben."));
  const list = el("div", "cardList");
  for (const [t, de, nsfw] of shown) list.append(cardEl(t, de, nsfw));
  g.append(list);
  showCredit(g);
}

function showCredit(g) {
  if (cards.art.state === "ready" && cards.art.credit) g.append(el("p", "cardCredit muted small", "Kartenbilder: " + cards.art.credit + " (CC BY 4.0)"));
  g.append(el("p", "muted small", "Klick: in die Szene (zur markierten Figur bzw. „Allgemein“) · Rechtsklick: ausschließen ⛔ · Ziehen: auf eine Figur, „Allgemein“ oder „Ausschließen“"));
}

/** Zustand einer Tag-Karte: on (im Ziel), elsewhere (anderswo in der Szene), neg (ausgeschlossen). */
function cardState(b) {
  const tag = b.dataset.tag;
  const where = sceneWhere(tag);
  b.classList.toggle("on", where.includes(targetFor(tag)));
  b.classList.toggle("elsewhere", where.length > 0 && !where.includes(targetFor(tag)) && !where.includes("negative"));
  b.classList.toggle("neg", where.includes("negative"));
}

function cardEl(tag, de, nsfw) {
  const b = el("button", "card"); b.dataset.tag = tag;
  b.title = (de ? `${de}\n${tag}` : tag) + "\nKlick: in die Szene · Rechtsklick: ausschließen";
  const pic = el("div", "cardPic");
  const file = cards.art.state === "ready" && cards.art.files?.[tag];
  if (file) {
    const img = el("img"); img.loading = "lazy"; img.alt = ""; img.src = cards.art.base + encodeURIComponent(file);
    img.onerror = () => img.replaceWith(el("span", "cardNoPic", tag));
    pic.append(img);
  } else pic.append(nsfw ? el("span", "cardNoPic big", "🔞") : el("span", "cardNoPic", tag));
  b.append(pic, el("span", "cardName", de || tag));
  if (de) b.append(el("span", "cardTag", tag));
  b.onclick = () => clickCard(tag);
  b.oncontextmenu = (e) => { e.preventDefault(); e.stopPropagation(); toggleNegative(tag); };
  b.draggable = true;
  b.ondragstart = (e) => { e.dataTransfer.setData("text/x-card", JSON.stringify({ tag })); e.dataTransfer.effectAllowed = "copyMove"; };
  cardState(b);
  return b;
}

/** Bild einer Figur/eines Extras einsetzen; freizügige Civitai-Vorschauen nur mit „NSFW zeigen“, sonst verschwommen. */
function fillPic(pic, kind, name) {
  pic.innerHTML = "";
  const im = cards.images[kind].get(name);
  if (!im) { pic.append(el("span", "cardNoPic big", kind === "characters" ? "👤" : "🧩")); return; }
  const img = el("img"); img.alt = ""; img.src = im.src;
  if (im.nsfwLevel >= 4 && !nsfwShown()) { img.classList.add("veiled"); pic.title = "Freizügige Vorschau – mit „NSFW zeigen“ sichtbar"; }
  pic.append(img);
}

function loadingNote(g, what, kind) {
  const head = el("div", "bar"); head.append(el("h4", "cardGroupHead", what), el("span", "spacer"));
  const reload = el("button", "btn flat small", "⟳ neu laden"); reload.title = "Liste und Bilder neu vom Bild-MCP holen";
  reload.onclick = () => { if (kind === "characters") cards.figures = null; else cards.extrasList = null; cards.images[kind].clear(); showCardGrid(); };
  head.append(reload); g.append(head);
  const fam = currentFamily();
  if (fam) g.append(el("p", "muted small", `Nur mit LoRA für das Modell „${fam}“ (Rezept rechts). Bilder: reference.png im Ordner oder Vorschau von Civitai (Link in der Figur/im Extra).`));
}

/** Figuren-Reiter: nur Figuren, die Werkzeug und Modell kennen (beim NSFW-Werkzeug nur volljährige). */
function showFigures(g) {
  if (cards.figures === null) { cards.figures = undefined; post({ type: "cardCharacters" }); }
  if (cards.figures === undefined) { g.append(el("p", "muted", "Figuren werden geladen …")); return; }
  loadingNote(g, "Figuren", "characters");
  if (cards.figuresError) g.append(el("p", "error small", "Figuren nicht geladen: " + cards.figuresError));
  const allowed = toolFigures() || new Map();
  const byName = new Map(cards.figures.map((f) => [f.name, f]));
  const list = el("div", "cardList");
  let hidden = 0;
  for (const [name, display] of allowed) {
    const f = byName.get(name) || { name, display_name: display };
    if (!fitsModel(f)) { hidden++; continue; }
    const b = el("button", "card figure" + (figureIndex(name) >= 0 ? " on" : "")); b.dataset.kind = "characters"; b.dataset.name = name;
    b.title = name;
    const pic = el("div", "cardPic"); fillPic(pic, "characters", name);
    b.append(pic, el("span", "cardName", f.display_name || display || name));
    if (f.outfits?.length) b.append(el("span", "cardTag", "Outfits: " + f.outfits.join(", ")));
    b.onclick = () => toggleFigure(name);
    list.append(b);
  }
  g.append(list);
  if (!list.children.length) g.append(el("p", "muted", "Keine Figuren für dieses Werkzeug und Modell."));
  if (hidden) g.append(el("p", "muted small", `${hidden} weitere Figur(en) ohne LoRA für dieses Modell ausgeblendet.`));
  g.append(el("p", "muted small", "Neue Figuren legt „setup-character.bat“ im Ordner ComfyUI-MCP an."));
}

/** Extras-Reiter: Zusatz-LoRAs, die Werkzeug und Modell kennen. */
function showExtras(g) {
  if (cards.extrasList === null) { cards.extrasList = undefined; post({ type: "cardExtras" }); if (cards.figures === null) { cards.figures = undefined; post({ type: "cardCharacters" }); } }
  if (cards.extrasList === undefined) { g.append(el("p", "muted", "Extras werden geladen …")); return; }
  loadingNote(g, "Extras", "extras");
  if (cards.extrasError) g.append(el("p", "error small", "Extras nicht geladen: " + cards.extrasError));
  const allowed = toolExtras() || new Set();
  const list = el("div", "cardList");
  let hidden = 0;
  for (const x of cards.extrasList) {
    if (!allowed.has(x.name)) continue;
    if (!fitsModel(x)) { hidden++; continue; }
    const b = el("button", "card extra" + (cards.scene.extras.includes(x.name) ? " on" : "")); b.dataset.kind = "extras"; b.dataset.name = x.name;
    b.title = [x.display_name, x.kind, x.description].filter(Boolean).join("\n");
    const pic = el("div", "cardPic"); fillPic(pic, "extras", x.name);
    b.append(pic, el("span", "cardName", x.display_name || x.name), el("span", "cardTag", x.kind || ""));
    b.onclick = () => { toggleIn(cards.scene.extras, x.name); sceneChanged(); };
    list.append(b);
  }
  g.append(list);
  if (!list.children.length) g.append(el("p", "muted", "Keine Extras für dieses Werkzeug und Modell."));
  if (hidden) g.append(el("p", "muted small", `${hidden} weitere(s) Extra(s) ohne LoRA für dieses Modell ausgeblendet.`));
}

// ---------------- Szene (rechts): Figuren-Blöcke, Allgemein, Ausschließen

/** Kategorien, deren Karten zu einer Figur gehören (Haare, Gesicht, Körper, Kleidung, Schuhe, Accessoires, Pose, NSFW). */
const FIGURE_CATS = new Set(["hair", "face", "body", "clothes", "legs", "accessories", "pose", "nsfw"]);
const CLOTHING_CATS = new Set(["clothes", "legs"]);
const catOf = (tag) => cards.known.get(tag)?.cat || (EXTRA_RULES.find(([, re]) => re.test(tag)) || ["things"])[0];
const labelOf = (tag) => cards.known.get(tag)?.de || tag;
const figureIndex = (name) => cards.scene.figures.findIndex((f) => f.name === name);
const toggleIn = (list, v) => { const i = list.indexOf(v); if (i >= 0) list.splice(i, 1); else list.push(v); };

/** Liste eines Bereichs: "general", "negative" oder "fig:<name>". */
function listOf(key) {
  if (key === "general") return cards.scene.general;
  if (key === "negative") return cards.scene.negative;
  return cards.scene.figures.find((f) => "fig:" + f.name === key)?.items || null;
}
const allKeys = () => ["general", "negative", ...cards.scene.figures.map((f) => "fig:" + f.name)];
const sceneWhere = (tag) => allKeys().filter((k) => listOf(k).some((s) => s.tag === tag));

/** Wohin ein Klick eine Karte legt: Figuren-Merkmale zur markierten Figur, alles andere nach „Allgemein“. */
function targetFor(tag) {
  const t = cards.target && figureIndex(cards.target) >= 0 ? "fig:" + cards.target : null;
  return t && FIGURE_CATS.has(catOf(tag)) ? t : "general";
}

/** Karte in einen Bereich legen; Karten derselben Ausschluss-Gruppe (z. B. zweite Haarfarbe) fliegen dort raus. */
function addTo(key, tag, weight = 1) {
  const list = listOf(key); if (!list) return;
  if (key !== "negative") {
    for (const set of cards.exclusive.get(tag) || [])
      for (let i = list.length - 1; i >= 0; i--) if (list[i].tag !== tag && set.has(list[i].tag)) list.splice(i, 1);
    removeFrom("negative", tag);
    // Kleidung an einer Figur: deren Standard-Outfit weglassen
    const fig = cards.scene.figures.find((f) => "fig:" + f.name === key);
    if (fig && CLOTHING_CATS.has(catOf(tag))) fig.outfit = "none";
  } else for (const k of allKeys()) if (k !== "negative") removeFrom(k, tag);
  if (!list.some((s) => s.tag === tag)) list.push({ tag, weight, cat: catOf(tag) });
}
function removeFrom(key, tag) {
  const list = listOf(key); if (!list) return;
  const i = list.findIndex((s) => s.tag === tag); if (i >= 0) list.splice(i, 1);
}

function clickCard(tag) {
  const key = targetFor(tag);
  if (listOf(key).some((s) => s.tag === tag)) removeFrom(key, tag); else addTo(key, tag);
  sceneChanged();
}

function toggleNegative(tag) {
  if (cards.scene.negative.some((s) => s.tag === tag)) removeFrom("negative", tag); else addTo("negative", tag);
  sceneChanged();
}

function toggleFigure(name) {
  const i = figureIndex(name);
  if (i >= 0) { cards.scene.figures.splice(i, 1); if (cards.target === name) cards.target = null; }
  else { cards.scene.figures.push({ name, outfit: "default", items: [] }); cards.target = name; }
  sceneChanged();
}

function sceneChanged() {
  showScene();
  for (const b of document.querySelectorAll("#cardGrid .card[data-tag]")) cardState(b);
  for (const b of document.querySelectorAll("#cardGrid .card.figure")) b.classList.toggle("on", figureIndex(b.dataset.name) >= 0);
  for (const b of document.querySelectorAll("#cardGrid .card.extra")) b.classList.toggle("on", cards.scene.extras.includes(b.dataset.name));
  for (const b of document.querySelectorAll("#cardGrid .card.styleLora")) b.classList.toggle("on", cards.scene.styles.includes(b.querySelector(".cardName").textContent));
}

/** Tag für den Prompt: Klammern maskieren, Gewicht ≠ 1 als (tag:1.2). */
function sceneToken(s) {
  const t = s.tag.replace(/([()])/g, "\\$1");
  return s.weight === 1 ? t : `(${t}:${s.weight.toFixed(1)})`;
}
const sorted = (list) => [...list].sort((a, b) => (cards.order.get(a.cat) ?? 99) - (cards.order.get(b.cat) ?? 99));

/** Prompt an Kommas teilen, aber nicht innerhalb von Klammern. */
function splitPrompt(v) {
  const out = []; let depth = 0, cur = "";
  for (let i = 0; i < v.length; i++) {
    const c = v[i];
    if (c === "\\") { cur += c + (v[i + 1] || ""); i++; continue; }
    if (c === "(" || c === "[") depth++;
    if ((c === ")" || c === "]") && depth > 0) depth--;
    if (c === "," && depth === 0) { out.push(cur.trim()); cur = ""; continue; }
    cur += c;
  }
  out.push(cur.trim());
  return out.filter(Boolean);
}

/** Was an den Bild-MCP geht: Prompt (Allgemein + eigener Text), Figuren mit Merkmalen und Outfit, Negativ, Stile, Extras. */
function composeArgs() {
  const own = (promptField()?.value || "").trim();
  const figs = toolHas("character") ? cards.scene.figures : [];
  const out = { prompt: [...sorted(cards.scene.general).map(sceneToken), own].filter(Boolean).join(", ") };
  if (figs.length) {
    out.character = figs.map((f) => f.name).join(", ");
    const details = figs.filter((f) => f.items.length).map((f) => f.name + ": " + sorted(f.items).map(sceneToken).join(", "));
    if (details.length) out.character_details = details.join("; ");
    const outfits = figs.filter((f) => f.outfit !== "default");
    if (outfits.length) out.outfit = figs.length === 1 ? figs[0].outfit : outfits.map((f) => f.name + "=" + f.outfit).join(", ");
  }
  const neg = [...sorted(cards.scene.negative).map(sceneToken), (negativeField()?.value || "").trim()].filter(Boolean);
  if (neg.length) out.negative = neg.join(", ");
  if (cards.scene.styles.length && toolHas("style")) out.style = cards.scene.styles.join("+");
  if (cards.scene.extras.length && toolHas("extras")) out.extras = cards.scene.extras.join(", ");
  return out;
}

/** Begriff aus einem Prompt: „(tag:1.2)“ → Gewicht, maskierte Klammern zurück. */
function parseToken(t) {
  const m = t.match(/^\((.+):([0-9.]+)\)$/);
  const tag = (m ? m[1] : t).replace(/\\([()])/g, "$1").trim();
  const weight = m ? Math.min(1.5, Math.max(0.5, Math.round(parseFloat(m[2]) * 10) / 10)) : 1;
  return { tag, weight };
}

/** Szene aus den Angaben eines fertigen Bildes („Prompt anzeigen“ → „In Bilder übernehmen“). Bekannte Begriffe werden
 *  wieder Karten, der Rest eigener Text bzw. freier Negativ-Prompt. Gibt {own, ownNegative} für die Textfelder zurück. */
function cardsLoad(meta) {
  cards.scene = { figures: [], general: [], negative: [], styles: [], extras: [] };
  cards.target = null;
  const own = [], ownNegative = [];
  const known = (t) => cards.known.has(t);
  for (const t of splitPrompt(meta.prompt || "")) {
    const p = parseToken(t);
    if (known(p.tag)) addTo("general", p.tag, p.weight); else own.push(t);
  }
  const names = String(meta.character || "").split(",").map((s) => s.trim()).filter(Boolean);
  for (const n of names) cards.scene.figures.push({ name: n, outfit: "default", items: [] });
  // Merkmale je Figur: „figur_a: red hair, skirt; figur_b: black hair“ – auch unbekannte Begriffe bleiben am Chip
  for (const part of String(meta.character_details || "").split(";")) {
    const i = part.indexOf(":"); if (i < 0) continue;
    const key = "fig:" + part.slice(0, i).trim();
    if (!listOf(key)) continue;
    for (const t of splitPrompt(part.slice(i + 1))) { const p = parseToken(t); if (p.tag) addTo(key, p.tag, p.weight); }
  }
  // Outfit nach den Merkmalen setzen (Kleidungskarten stellen es sonst auf „Keins“): ein Wert oder „figur=wert, …“
  const outfit = String(meta.outfit || "").trim();
  if (outfit.includes("=")) {
    for (const part of outfit.split(",")) {
      const [n, v] = part.split("=").map((s) => s.trim());
      const f = cards.scene.figures.find((x) => x.name === n); if (f && v) f.outfit = v;
    }
  } else if (outfit) for (const f of cards.scene.figures) f.outfit = outfit;
  if (cards.scene.figures.length) cards.target = cards.scene.figures[0].name;
  for (const t of splitPrompt(meta.negative || "")) {
    const p = parseToken(t);
    if (known(p.tag)) addTo("negative", p.tag, p.weight); else ownNegative.push(t);
  }
  cards.scene.styles = String(meta.style || "").split("+").map((s) => s.trim()).filter(Boolean);
  cards.scene.extras = String(meta.extras || "").split(",").map((s) => s.trim()).filter(Boolean);
  return { own: own.join(", "), ownNegative: ownNegative.join(", ") };
}

// Szene-Bereich (aus index.html) und „Fertiger Prompt“ – werden beim Werkzeugwechsel neu in die Felder gesetzt
const sceneBox = $("#scene");
const finalBox = el("details", "finalPrompt");
finalBox.append(el("summary", "muted small", "Fertiger Prompt (zum Nachsehen und Bearbeiten)"));
const finalText = el("textarea"); finalText.rows = 4;
finalText.title = "Was als Prompt gesendet wird. Änderungen hier: gelöschte Karten-Begriffe verlassen die Szene, neue Begriffe werden eigener Text.";
const finalInfo = el("div", "muted small finalInfo");
finalBox.append(finalText, finalInfo);

/** Bearbeiteter fertiger Prompt → Szene und eigener Text. */
finalText.onchange = () => {
  const tokens = splitPrompt(finalText.value);
  const now = new Set(tokens);
  const general = new Set(cards.scene.general.map(sceneToken));
  for (const s of [...cards.scene.general]) if (!now.has(sceneToken(s))) removeFrom("general", s.tag);
  const own = tokens.filter((t) => !general.has(t));
  if (promptField()) promptField().value = own.join(", ");
  sceneChanged();
};

function showFinal() {
  const a = composeArgs();
  if (document.activeElement !== finalText) finalText.value = a.prompt;
  const lines = [];
  if (a.character) lines.push("Figuren: " + (a.character_details || a.character) + (a.outfit ? "  ·  Outfit: " + a.outfit : ""));
  if (a.negative) lines.push("Negativ: " + a.negative);
  if (a.style) lines.push("Stile: " + a.style);
  if (a.extras) lines.push("Extras: " + a.extras);
  finalInfo.textContent = lines.join("\n");
}

/** Chip einer Karte mit Gewicht; ziehbar zwischen den Bereichen. */
function chipEl(s, key) {
  const c = el("span", "chip" + (cards.known.get(s.tag)?.nsfw ? " nsfw" : "") + (key === "negative" ? " neg" : "")); c.title = s.tag;
  const k = cards.catalog?.categories.find((x) => x.id === s.cat), group = cards.known.get(s.tag)?.group;
  const name = el("span", "chipName", key === "negative" ? "⛔ " : (k ? k.icon + " " : ""));
  if (group) name.append(el("span", "chipGroup", group + ": "));
  name.append(labelOf(s.tag));
  c.append(name);
  if (key !== "negative") {
    const step = (d) => { s.weight = Math.round(Math.min(1.5, Math.max(0.5, s.weight + d)) * 10) / 10; sceneChanged(); };
    const minus = el("button", "chipStep", "−"); minus.title = "Weniger Gewicht"; minus.onclick = () => step(-0.1);
    const w = el("span", "chipWeight" + (s.weight !== 1 ? " set" : ""), s.weight.toFixed(1)); w.title = "Gewicht – Klick setzt auf 1.0 zurück";
    w.onclick = () => { s.weight = 1; sceneChanged(); };
    const plus = el("button", "chipStep", "+"); plus.title = "Mehr Gewicht"; plus.onclick = () => step(0.1);
    c.append(minus, w, plus);
  }
  const x = el("button", "chipX", "×"); x.title = "Aus der Szene nehmen"; x.onclick = () => { removeFrom(key, s.tag); sceneChanged(); };
  c.append(x);
  c.draggable = true;
  c.ondragstart = (e) => { e.dataTransfer.setData("text/x-card", JSON.stringify({ tag: s.tag, from: key, weight: s.weight })); e.dataTransfer.effectAllowed = "move"; };
  c.oncontextmenu = (e) => { e.preventDefault(); toggleNegative(s.tag); };
  return c;
}

/** Bereich als Ablageziel für gezogene Karten und Chips. */
function dropZone(box, key) {
  box.addEventListener("dragover", (e) => {
    if (!e.dataTransfer.types.includes("text/x-card")) return;
    e.preventDefault(); e.stopPropagation(); box.classList.add("dropTarget");
  });
  box.addEventListener("dragleave", (e) => { if (!box.contains(e.relatedTarget)) box.classList.remove("dropTarget"); });
  box.addEventListener("drop", (e) => {
    const raw = e.dataTransfer.getData("text/x-card"); if (!raw) return;
    e.preventDefault(); e.stopPropagation(); box.classList.remove("dropTarget");
    const d = JSON.parse(raw);
    if (d.from && d.from !== key) removeFrom(d.from, d.tag);
    addTo(key, d.tag, d.weight || 1);
    sceneChanged();
  });
}

function sceneBlock(title, key, cls) {
  const box = el("div", "sceneBlock " + cls); box.dataset.key = key;
  const head = el("div", "sceneBlockHead"); head.append(...[title].flat());
  box.append(head);
  const chips = el("div", "sceneChips");
  for (const s of sorted(listOf(key))) chips.append(chipEl(s, key));
  box.append(chips);
  dropZone(box, key);
  return { box, head, chips };
}

function showScene() {
  const z = $("#sceneChips"); z.innerHTML = "";
  const figs = toolHas("character") ? cards.scene.figures : [];
  const names = toolFigures() || new Map();
  for (const f of figs) {
    const info = (cards.figures || []).find((x) => x.name === f.name);
    const title = el("span", "sceneFigName", "👤 " + (info?.display_name || names.get(f.name) || f.name));
    const { box, head, chips } = sceneBlock(title, "fig:" + f.name, "figureBlock" + (cards.target === f.name ? " target" : ""));
    if (info && !fitsModel(info)) { const w = el("span", "warn small", "⚠ keine LoRA für dieses Modell"); head.append(w); }
    head.append(el("span", "spacer"));
    // Outfit: Standard, weitere Outfits der Figur, Keins (= Kleidung aus den Karten)
    const sel = el("select", "outfitSelect"); sel.title = "Outfit der Figur – Kleidungskarten an der Figur stellen auf „Keins“";
    for (const [v, t] of [["default", "Standard-Outfit"], ...(info?.outfits || []).map((o) => [o, "Outfit: " + o]), ["none", "Keins"]])
      sel.append(Object.assign(el("option", null, t), { value: v }));
    sel.value = f.outfit; if (sel.value !== f.outfit) sel.value = "default";
    sel.onchange = () => { f.outfit = sel.value; showFinal(); };
    sel.onclick = (e) => e.stopPropagation();
    const x = el("button", "chipX", "×"); x.title = "Figur aus der Szene nehmen"; x.onclick = (e) => { e.stopPropagation(); toggleFigure(f.name); };
    head.append(sel, x);
    head.title = "Klick: Karten-Klicks landen bei dieser Figur";
    head.onclick = () => { cards.target = cards.target === f.name ? null : f.name; sceneChanged(); };
    if (!chips.children.length) chips.append(el("span", "muted small", cards.target === f.name ? "Haare, Kleidung, Pose … antippen oder hierher ziehen" : "Kopf anklicken oder Karten hierher ziehen"));
    z.append(box);
  }
  // Allgemein: Personenzahl, Ort, Licht, Bildausschnitt, Stil, Dinge – plus Rezept-Stile und Extras
  const general = sceneBlock(el("span", null, "Allgemein"), "general", "generalBlock" + (!cards.target ? " target" : ""));
  general.head.title = "Klick: Karten-Klicks landen hier";
  general.head.onclick = () => { cards.target = null; sceneChanged(); };
  for (const s of cards.scene.styles) {
    const c = el("span", "chip lora"); c.append(el("span", "chipName", "🎨 Stil mit LoRA: " + s));
    const x = el("button", "chipX", "×"); x.onclick = () => { toggleIn(cards.scene.styles, s); sceneChanged(); }; c.append(x); general.chips.append(c);
  }
  for (const n of cards.scene.extras) {
    const x0 = (cards.extrasList || []).find((x) => x.name === n);
    const c = el("span", "chip lora"); c.append(el("span", "chipName", "🧩 " + (x0?.display_name || n)));
    const x = el("button", "chipX", "×"); x.onclick = () => { toggleIn(cards.scene.extras, n); sceneChanged(); }; c.append(x); general.chips.append(c);
  }
  if (!general.chips.children.length) general.chips.append(el("span", "muted small", figs.length ? "Ort, Licht, Bildausschnitt, Stil …" : "Links Karten antippen – Figuren im Reiter 👤 Figuren."));
  z.append(general.box);
  // Ausschließen: Rechtsklick auf eine Karte
  if (cards.scene.negative.length) {
    const neg = sceneBlock(el("span", null, "Ausschließen"), "negative", "negativeBlock");
    z.append(neg.box);
  } else {
    const neg = sceneBlock(el("span", "muted", "Ausschließen – Rechtsklick auf eine Karte oder hierher ziehen"), "negative", "negativeBlock empty");
    z.append(neg.box);
  }
  const any = figs.length || cards.scene.general.length || cards.scene.negative.length || cards.scene.styles.length || cards.scene.extras.length;
  $("#sceneClear").hidden = !any;
  showFinal();
}

$("#sceneClear").onclick = () => {
  cards.scene = { figures: [], general: [], negative: [], styles: [], extras: [] };
  cards.target = null;
  sceneChanged();
  if (["figures", "extras"].includes(cards.tab)) showCardGrid();
};

$("#cardSearch").oninput = () => { showCardTabs(); showCardGrid(); $("#cardGrid").scrollTop = 0; };
$("#cardNsfw").checked = stored("cardNsfw") === "1";
$("#cardNsfw").onchange = () => { store("cardNsfw", $("#cardNsfw").checked ? "1" : "0"); showImageLeft(); };

/** Nach dem Neuaufbau der Felder (anderes Werkzeug): Szene und fertigen Prompt einsetzen, Rezept beobachten. */
function cardsToolChanged() {
  if (localState === null && state.tools.length) { localState = "loading"; post({ type: "cardLocal" }); }
  // Familien der Rezepte kommen mit der Figurenliste – früh holen, damit Figuren/Extras passend gefiltert sind
  if (cards.figures === null && toolHas("character")) { cards.figures = undefined; post({ type: "cardCharacters" }); }
  const p = promptField(), label = p?.closest("label");
  if (label) {
    label.before(sceneBox);
    label.after(finalBox);
    label.firstChild.textContent = "Eigener Text";
    p.placeholder = "Was die Karten nicht abdecken – englisch, z. B. holding an umbrella";
    p.rows = 2;
    p.addEventListener("input", showFinal);
  }
  negativeField()?.addEventListener("input", showFinal);
  const negLabel = negativeField()?.closest("label");
  if (negLabel) negLabel.firstChild.textContent = "Negativ-Prompt (frei, zusätzlich zu „Ausschließen“)";
  $('#imageFields [data-field="recipe"]')?.addEventListener("change", () => { showImageLeft(); });
  // Figuren, die das neue Werkzeug nicht kennt (z. B. NSFW-Werkzeug), fallen weg
  const allowed = toolFigures();
  cards.scene.figures = allowed ? cards.scene.figures.filter((f) => allowed.has(f.name)) : cards.scene.figures;
  if (cards.target && figureIndex(cards.target) < 0) cards.target = null;
  const ex = toolExtras();
  cards.scene.extras = ex ? cards.scene.extras.filter((n) => ex.has(n)) : [];
  const st = toolStyles();
  cards.scene.styles = cards.scene.styles.filter((s) => st.includes(s));
  showImageLeft();
}

/** Beim Erzeugen: Werte aus der Szene einsetzen, NSFW nur mit Erwachsenen. false = nicht senden. */
function cardsArgs(args, tool) {
  if (!toolHasPrompt()) return true;
  Object.assign(args, composeArgs());
  for (const k of ["prompt", "negative"]) if (!args[k]) delete args[k];
  const text = [args.prompt, args.style, args.character_details].join(" ");
  const nsfw = /nsfw/i.test(tool) || [...cards.scene.general, ...cards.scene.figures.flatMap((f) => f.items)].some((s) => cards.known.get(s.tag)?.nsfw);
  const bad = nsfw && (MINOR_TERMS.exec(text) || NSFW_MINOR_TERMS.exec(text));
  if (bad) { toast(`NSFW nur mit Erwachsenen: „${bad[0]}“ passt nicht dazu.`, 4000); return false; }
  return true;
}

/** Nach dem Start die Galerie zeigen. */
function cardsStarted() {
  if (toolHasPrompt()) { cards.tab = "gallery"; showImageLeft(); }
}
