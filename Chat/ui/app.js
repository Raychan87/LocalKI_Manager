"use strict";
// Local KI Chat – Oberfläche. Netzwerk/Dateien macht C# (chrome.webview), hier nur Anzeige und Bedienung.

const $ = (s, w = document) => w.querySelector(s);
const el = (tag, klasse, text) => { const e = document.createElement(tag); if (klasse) e.className = klasse; if (text != null) e.textContent = text; return e; };
const senden = (o) => window.chrome.webview.postMessage(o);

const zustand = {
  modelle: [], werkzeuge: [], chatId: null, laeuft: false, anhaenge: [], einstellungen: {},
  laufend: [], galerie: [], bildEingaben: {}, bildLaeuft: false,
};

// ------------------------------------------------------------------ Markdown

marked.setOptions({ gfm: true, breaks: true });
mermaid.initialize({ startOnLoad: false, theme: "default", securityLevel: "strict" });
DOMPurify.addHook("afterSanitizeAttributes", (n) => { if (n.tagName === "A") { n.setAttribute("target", "_blank"); n.setAttribute("rel", "noopener"); } });

function markdown(ziel, text, fertig) {
  ziel.innerHTML = DOMPurify.sanitize(marked.parse(text || ""));
  for (const code of ziel.querySelectorAll("pre > code")) {
    const sprache = (code.className.match(/language-([\w-]+)/) || [])[1] || "";
    if (sprache === "mermaid" && fertig) {
      const d = el("div", "mermaid"); d.textContent = code.textContent;
      code.parentElement.replaceWith(d);
      continue;
    }
    try { hljs.highlightElement(code); } catch { }
    const kopf = el("div", "codeKopf");
    if (sprache) kopf.append(el("span", null, sprache));
    const k = el("button", null, "Kopieren");
    k.onclick = () => { senden({ typ: "textKopieren", text: code.textContent }); k.textContent = "Kopiert"; setTimeout(() => k.textContent = "Kopieren", 1200); };
    kopf.append(k);
    code.parentElement.append(kopf);
  }
  if (fertig) {
    const d = ziel.querySelectorAll(".mermaid");
    if (d.length) mermaid.run({ nodes: d }).catch((e) => { for (const x of d) if (!x.querySelector("svg")) { x.className = ""; x.innerHTML = "<pre></pre>"; x.firstChild.textContent = "Diagramm-Fehler: " + e.message; } });
  }
  for (const img of ziel.querySelectorAll("img")) bildBedienen(img, null);
}

// ------------------------------------------------------------------ Hilfen

function toast(text, ms = 2600) {
  const t = $("#toast"); t.textContent = text; t.hidden = false;
  clearTimeout(toast.zeit); toast.zeit = setTimeout(() => t.hidden = true, ms);
}
const unten = () => { const v = $("#verlauf"); return v.scrollHeight - v.scrollTop - v.clientHeight < 80; };
const nachUnten = (immer) => { const v = $("#verlauf"); if (immer || unten()) v.scrollTop = v.scrollHeight; };
const zahl = (x, n = 1) => x == null ? null : x.toLocaleString("de-DE", { maximumFractionDigits: n, minimumFractionDigits: n });

function statistikText(s) {
  if (!s) return "";
  const t = [];
  if (s.modell) t.push(s.modell);
  if (s.tokS != null) t.push(zahl(s.tokS) + " Token/s");
  if (s.promptTokS != null) t.push("Prompt " + zahl(s.promptTokS, 0) + " Token/s");
  if (s.tokenAus != null) t.push(s.tokenAus + " Token");
  if (s.sekunden != null) t.push(zahl(s.sekunden) + " s");
  return t.join(" · ");
}

function argKurz(json) {
  try { const a = JSON.parse(json || "{}"); const w = a.anfrage || a.url || a.prompt || Object.values(a)[0]; return w == null ? "" : String(w); }
  catch { return json; }
}

// ------------------------------------------------------------------ Verlauf anzeigen

let aktuell = null;   // laufende KI-Antwort {wurzel, inhalt, denken, text, denkText, zeit}

function nutzerAnzeigen(n) {
  $("#willkommen")?.remove();
  const w = el("div", "nachricht nutzer");
  const bilder = (n.anhaenge || []).filter((a) => a.art === "bild");
  const dateien = (n.anhaenge || []).filter((a) => a.art !== "bild");
  if (bilder.length || dateien.length) {
    const l = el("div", "anhangListe");
    for (const a of bilder) { const i = el("img"); i.src = a.url; i.alt = a.name; bildBedienen(i, null); l.append(i); }
    for (const a of dateien) l.append(el("span", "dateiChip", "📄 " + a.name));
    w.append(l);
  }
  w.dataset.text = n.text || "";
  w.dataset.anhaenge = String((n.anhaenge || []).length);
  if (n.index != null) w.dataset.index = n.index;
  if (n.text) w.append(el("div", "blase", n.text));
  const aktionen = el("div", "nutzerAktionen");
  if (n.index != null) aktionen.append(loeschKnopf(n.index));
  w.append(aktionen);
  $("#verlauf").append(w);
  return w;
}

/** "🗑 Löschen" mit Sicherheitsabfrage: erster Klick fragt, zweiter (innerhalb 3 s) löscht. */
function loeschKnopf(index) {
  const b = el("button", "loeschKnopf", "🗑 Löschen");
  b.title = "Diese Nachricht aus dem Verlauf löschen";
  b.onclick = () => {
    if (zustand.laeuft) return;
    if (b.classList.contains("sicher")) { senden({ typ: "nachrichtLoeschen", index }); return; }
    b.classList.add("sicher"); b.textContent = "Wirklich löschen?";
    clearTimeout(b.zeit); b.zeit = setTimeout(() => { b.classList.remove("sicher"); b.textContent = "🗑 Löschen"; }, 3000);
  };
  return b;
}

/** "✎ Bearbeiten" an der letzten eigenen Nachricht (nur wenn gerade nichts läuft). */
function bearbeitenKnopf() {
  document.querySelectorAll(".bearbeitenKnopf").forEach((b) => b.remove());
  if (zustand.laeuft) return;
  const alle = document.querySelectorAll(".nachricht.nutzer");
  const letzte = alle[alle.length - 1];
  if (!letzte || letzte.querySelector(".bearbeiten")) return;
  const b = el("button", "bearbeitenKnopf", "✎ Bearbeiten");
  b.title = "Nachricht ändern und neu senden – alles danach wird ersetzt";
  b.onclick = () => bearbeitenStarten(letzte);
  (letzte.querySelector(".nutzerAktionen") || letzte).prepend(b);
}

function bearbeitenStarten(w) {
  if (zustand.laeuft) return;
  const blase = w.querySelector(".blase");
  const box = el("div", "bearbeiten");
  const ta = el("textarea"); ta.value = w.dataset.text || ""; ta.rows = 2;
  const hoehe = () => { ta.style.height = "auto"; ta.style.height = Math.min(ta.scrollHeight, 320) + "px"; };
  const knoepfe = el("div", "leiste");
  const ab = el("button", "knopf flach", "Abbrechen"), los = el("button", "knopf akzent", "Neu senden");
  knoepfe.append(el("span", "platz"), ab, los);
  box.append(ta, el("div", "gedimmt klein", "Antworten nach dieser Nachricht werden ersetzt. Enter = senden, Umschalt+Enter = neue Zeile, Esc = abbrechen."), knoepfe);
  const aktionen = w.querySelector(".nutzerAktionen");
  if (blase) blase.hidden = true;
  if (aktionen) aktionen.hidden = true;
  w.querySelector(".bearbeitenKnopf")?.remove();
  w.append(box);
  const schliessen = () => { box.remove(); if (blase) blase.hidden = false; if (aktionen) aktionen.hidden = false; bearbeitenKnopf(); };
  const absenden = () => {
    const t = ta.value.trim();
    if (!t && w.dataset.anhaenge === "0") { toast("Die Nachricht ist leer."); return; }
    if (!zustand.modelle.some((m) => m.id === $("#modell").value)) { toast("Kein Modell verfügbar – Verbindung prüfen."); return; }
    laufendSetzen(true);
    senden({ typ: "bearbeiten", text: t, ...optionen() });   // C# zeigt den Chat danach neu an
  };
  ab.onclick = schliessen;
  los.onclick = absenden;
  ta.addEventListener("input", hoehe);
  ta.addEventListener("keydown", (e) => {
    if (e.key === "Enter" && !e.shiftKey && !e.isComposing) { e.preventDefault(); absenden(); }
    if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); schliessen(); }
  });
  hoehe(); ta.focus(); ta.setSelectionRange(ta.value.length, ta.value.length);
  w.scrollIntoView({ block: "nearest" });
}

function kiWurzel() {
  $("#willkommen")?.remove();
  const w = el("div", "nachricht ki");
  $("#verlauf").append(w);
  return w;
}

function gedankenBlock(text, sekunden, laeuft) {
  const d = el("details", "gedanken" + (laeuft ? " denktGerade" : ""));
  const s = el("summary", null, laeuft ? "denkt …" : `Gedanken${sekunden ? ` (${zahl(sekunden, 0)} s)` : ""}`);
  const t = el("div", "text", text || "");
  d.append(s, t);
  return d;
}

function kiAnzeigen(n, wurzel) {
  const w = wurzel || kiWurzel();
  w.innerHTML = "";
  if (n.fehler) w.classList.add("fehler");
  if (n.denken) w.append(gedankenBlock(n.denken, n.denkSekunden, false));
  const inhalt = el("div", "inhalt");
  markdown(inhalt, n.text, true);
  if (n.text) w.append(inhalt);
  for (const a of n.aufrufe || []) w.append(werkzeugKarte(a));
  const fuss = el("div", "fuss");
  const st = statistikText(n.statistik);
  if (st) fuss.append(el("span", null, st));
  if (n.text) {
    const k = el("button", null, "Kopieren"); k.onclick = () => { senden({ typ: "textKopieren", text: n.text }); toast("Kopiert."); };
    fuss.append(k);
  }
  if (n.index != null) { w.dataset.index = n.index; fuss.append(loeschKnopf(n.index)); }
  if (fuss.children.length) w.append(fuss);
  return w;
}

function werkzeugKarte(a) {
  const d = el("details", "werkzeug"); d.dataset.id = a.id;
  const s = el("summary");
  s.append(el("span", "drehen"), el("span", "name", werkzeugName(a.name)), el("span", "arg", argKurz(a.argumente)));
  const k = el("div", "koerper");
  k.append(el("div", "gedimmt klein", "Argumente"), el("pre", null, formatJson(a.argumente)));
  d.append(s, k);
  return d;
}

function werkzeugName(n) { return { websuche: "🔎 Websuche", webseite_lesen: "🌐 Seite lesen" }[n] || "🖼 " + n.replace(/^bild_/, "Bild: ").replace(/_/g, " "); }
function formatJson(j) { try { return JSON.stringify(JSON.parse(j), null, 2); } catch { return j; } }

/** Kurzinfo unter einem erzeugten Bild aus der Antwort des Bild-MCP: Rezept · Modell · LoRA · Stil · Figur · Seed. */
function bildInfo(text) {
  if (!text) return null;
  const feld = (name) => (text.match(new RegExp("^" + name + ": (.*)$", "m")) || [])[1]?.trim();
  const ohneEndung = (s) => s.split(/[\\/]/).pop().replace(/\.(safetensors|ckpt|pth|pt|gguf|bin)\b/gi, "");
  const teile = [];
  const rezept = feld("Rezept"); if (rezept) teile.push("Rezept: " + rezept);
  const modell = feld("Modell"); if (modell) teile.push("Modell: " + modell.split(",").map((m) => ohneEndung(m.trim())).join(", "));
  const loras = feld("LoRAs"); if (loras && loras !== "keine") teile.push("LoRA: " + loras.split(/,\s*(?![^()]*\))/).map((l) => ohneEndung(l.trim())).join(", "));
  const stil = feld("Stil"); if (stil && stil !== "ohne") teile.push("Stil: " + stil);
  const figur = feld("Figur"); if (figur && figur !== "keine") teile.push("Figur: " + figur.split(/ per LoRA| OHNE LoRA|;/)[0]);
  const seed = feld("Seed"); if (seed) teile.push("Seed: " + seed);
  return teile.length ? teile.join("  ·  ") : null;
}

function werkzeugErgebnis(n) {
  const karte = document.querySelector(`details.werkzeug[data-id="${CSS.escape(n.aufrufId || "")}"]`);
  if (!karte) return;
  karte.querySelector(".drehen")?.remove();
  if (n.fehler) karte.classList.add("fehler");
  const k = karte.querySelector(".koerper");
  k.querySelector(".fortschritt")?.remove();
  k.append(el("div", "gedimmt klein", "Ergebnis"), el("pre", null, n.text));
  if (n.bilder?.length) {
    const b = el("div", "ergebnisBilder");
    for (const x of n.bilder) { const i = el("img"); i.src = x.url; bildBedienen(i, x.original); b.append(i); }
    karte.after(b);   // Bilder groß unter der (zugeklappten) Karte
    const info = bildInfo(n.text);
    if (info) b.after(el("div", "bildInfo", info));
  }
}

function chatAnzeigen(c) {
  zustand.chatId = c.id;
  const v = $("#verlauf"); v.innerHTML = "";
  if (!c.nachrichten.length) {
    v.innerHTML = `<div id="willkommen"><h1>Local KI Chat</h1><p class="gedimmt">Frag etwas, häng Dateien oder Bilder an (📎, Ziehen oder Strg+V) – das Modell kann im Web suchen und Bilder erzeugen.</p></div>`;
  }
  let letzteKi = null;
  for (const n of c.nachrichten) {
    if (n.rolle === "user") nutzerAnzeigen(n);
    else if (n.rolle === "assistant") letzteKi = kiAnzeigen(n);
    else if (n.rolle === "tool") werkzeugErgebnis(n);
  }
  neuGenerierenKnopf();
  if (c.modell && zustand.modelle.some((m) => m.id === c.modell)) $("#modell").value = c.modell;
  chatListeMarkieren();
  nachUnten(true);
}

function neuGenerierenKnopf() {
  bearbeitenKnopf();
  document.querySelectorAll(".neuKnopf").forEach((b) => b.remove());
  const alle = document.querySelectorAll(".nachricht.ki");
  const letzte = alle[alle.length - 1];
  if (!letzte || zustand.laeuft) return;
  let fuss = letzte.querySelector(".fuss");
  if (!fuss) { fuss = el("div", "fuss"); letzte.append(fuss); }
  const b = el("button", "neuKnopf", "↻ Neu generieren");
  b.onclick = () => { if (!zustand.laeuft) { laufendSetzen(true); senden({ typ: "neuGenerieren", ...optionen() }); } };
  fuss.append(b);
}

// ------------------------------------------------------------------ Streaming

function antwortStart() {
  const w = kiWurzel();
  const inhalt = el("div", "inhalt cursor");
  w.append(inhalt);
  aktuell = { wurzel: w, inhalt, denken: null, text: "", denkText: "", start: Date.now(), offen: false };
  nachUnten(true);
}

function strom(art, t) {
  if (!aktuell) antwortStart();
  const a = aktuell;
  if (art === "denken") {
    a.denkText += t;
    if (!a.denken) { a.denken = gedankenBlock("", 0, true); a.wurzel.insertBefore(a.denken, a.inhalt); }
    a.denken.querySelector(".text").textContent = a.denkText;
    a.denken.querySelector("summary").textContent = `denkt … (${Math.round((Date.now() - a.start) / 1000)} s)`;
  } else {
    if (a.denken && a.denken.classList.contains("denktGerade")) {
      a.denken.classList.remove("denktGerade");
      a.denken.querySelector("summary").textContent = `Gedanken (${Math.round((Date.now() - a.start) / 1000)} s)`;
    }
    a.text += t;
    if (!a.geplant) {
      a.geplant = true;
      requestAnimationFrame(() => { a.geplant = false; const u = unten(); markdown(a.inhalt, a.text, false); if (u) nachUnten(true); });
    }
  }
  if (art === "denken") nachUnten();
}

function antwortEnde(n) {
  const w = aktuell?.wurzel;
  aktuell = null;
  kiAnzeigen(n, w);
  nachUnten();
}

// ------------------------------------------------------------------ Eingabe

const text = $("#text");
function textHoehe() { text.style.height = "auto"; text.style.height = Math.min(text.scrollHeight, 260) + "px"; }
text.addEventListener("input", textHoehe);
text.addEventListener("keydown", (e) => {
  if (e.key === "Enter" && !e.shiftKey && !e.isComposing) { e.preventDefault(); absenden(); }
});

function optionen() {
  return { modell: $("#modell").value, web: $("#schalterWeb").classList.contains("an"), bilder: $("#schalterBilder").classList.contains("an") };
}

function absenden() {
  if (zustand.laeuft) return;
  const t = text.value.trim();
  if (!t && !zustand.anhaenge.length) return;
  const modell = zustand.modelle.find((m) => m.id === $("#modell").value);
  if (!modell) { toast("Kein Modell verfügbar – Verbindung prüfen (Einstellungen)."); return; }
  const hatBild = zustand.anhaenge.some((a) => a.mime.startsWith("image/"));
  if (hatBild && !modell.bilder) {
    const andere = zustand.modelle.filter((m) => m.bilder);
    if (andere.length) {
      bildModellFragen(modell, andere).then((wahl) => { if (wahl === "abbrechen") return; if (wahl) $("#modell").value = wahl; wirklichSenden(t); });
      return;
    }
  }
  wirklichSenden(t);
}

function wirklichSenden(t) {
  laufendSetzen(true);
  senden({ typ: "senden", text: t, anhaenge: zustand.anhaenge.map(({ name, mime, daten }) => ({ name, mime, daten })), ...optionen() });
  text.value = ""; textHoehe();
  zustand.anhaenge = []; anhaengeZeigen();
}

/** Dialog: Modell sieht keine Bilder → zu einem Bild-Modell wechseln? Ergebnis: Modell-ID, "" (trotzdem) oder "abbrechen". */
function bildModellFragen(modell, andere) {
  return new Promise((fertig) => {
    const m = el("div", "modal"); const box = el("div", "modalInhalt");
    box.append(el("h2", null, "Bild angehängt"), el("p", null, `„${modell.name}“ kann keine Bilder sehen. Für diese Nachricht zu einem Modell mit Bildverständnis wechseln?`));
    const wahl = el("select"); for (const a of andere) { const o = el("option", null, a.name); o.value = a.id; wahl.append(o); }
    box.append(wahl);
    const k = el("div", "dialogKnoepfe");
    const ab = el("button", "knopf flach", "Abbrechen"), trotz = el("button", "knopf", "Trotzdem senden"), ja = el("button", "knopf akzent", "Wechseln");
    k.append(ab, trotz, ja); box.append(el("p", "gedimmt klein", "„Trotzdem senden“: das Bild geht an die Bild-Werkzeuge (z. B. bearbeiten), das Modell selbst sieht es nicht."), k);
    m.append(box); document.body.append(m);
    const zu = (w) => { m.remove(); fertig(w); };
    ab.onclick = () => zu("abbrechen"); trotz.onclick = () => zu(""); ja.onclick = () => zu(wahl.value);
    ja.focus();
  });
}

function laufendSetzen(an) {
  zustand.laeuft = an;
  document.body.classList.toggle("laeuft", an);   // Löschen-Knöpfe ausblenden, solange eine Antwort läuft
  const b = $("#senden");
  b.textContent = an ? "■ Stopp" : "Senden";
  b.classList.toggle("akzent", !an);
  if (!an) neuGenerierenKnopf(); else document.querySelectorAll(".neuKnopf, .bearbeitenKnopf").forEach((x) => x.remove());
}
$("#senden").onclick = () => zustand.laeuft ? senden({ typ: "stopp" }) : absenden();
for (const s of ["#schalterWeb", "#schalterBilder"])
  $(s).onclick = (e) => { e.currentTarget.classList.toggle("an"); const o = optionen(); senden({ typ: "werkzeugSchalter", web: o.web, bilder: o.bilder }); };
$("#modell").onchange = () => statusZeigen();

// ------------------------------------------------------------------ Anhänge (Datei-Auswahl, Ziehen, Strg+V)

const MAX = 25 * 1024 * 1024;
// llama.cpp liest nur PNG, JPEG, GIF und BMP – andere Bildformate (WebP, AVIF, …) vorher in PNG umwandeln
const BILD_OK = ["image/png", "image/jpeg", "image/gif", "image/bmp"];
async function alsPng(datei) {
  const bmp = await createImageBitmap(datei);
  const c = document.createElement("canvas");
  c.width = bmp.width; c.height = bmp.height;
  c.getContext("2d").drawImage(bmp, 0, 0);
  bmp.close();
  const blob = await new Promise((ok) => c.toBlob(ok, "image/png"));
  const name = (datei.name || "bild").replace(/\.[^.]+$/, "") + ".png";
  return new File([blob], name, { type: "image/png" });
}
async function dateiLesen(datei) {
  if (datei.type.startsWith("image/") && !BILD_OK.includes(datei.type)) {
    try { datei = await alsPng(datei); } catch { /* nicht lesbar: wie es ist anhängen */ }
  }
  return dateiLesenRoh(datei);
}
function dateiLesenRoh(datei) {
  return new Promise((ok, fehler) => {
    if (datei.size > MAX) { fehler(new Error(`${datei.name} ist zu groß (max. 25 MB).`)); return; }
    const r = new FileReader();
    r.onload = () => ok({ name: datei.name || "bild.png", mime: datei.type || "application/octet-stream", daten: String(r.result).split(",")[1] || "", vorschau: datei.type.startsWith("image/") ? r.result : null });
    r.onerror = () => fehler(r.error);
    r.readAsDataURL(datei);
  });
}
async function dateienAnhaengen(liste) {
  for (const d of liste) { try { zustand.anhaenge.push(await dateiLesen(d)); } catch (e) { toast(e.message); } }
  anhaengeZeigen(); text.focus();
}
function anhaengeZeigen() {
  const z = $("#anhaenge"); z.innerHTML = "";
  zustand.anhaenge.forEach((a, i) => {
    const v = el("div", "anhangVorschau");
    if (a.vorschau) { const img = el("img"); img.src = a.vorschau; v.append(img); } else v.append(el("span", null, "📄"));
    v.append(el("span", null, a.name));
    const x = el("button", null, "✕"); x.title = "Entfernen"; x.onclick = () => { zustand.anhaenge.splice(i, 1); anhaengeZeigen(); };
    v.append(x); z.append(v);
  });
}
$("#dateiWahl").onchange = (e) => { dateienAnhaengen([...e.target.files]); e.target.value = ""; };

document.addEventListener("paste", (e) => {
  const dateien = [...(e.clipboardData?.items || [])].filter((i) => i.kind === "file").map((i) => i.getAsFile()).filter(Boolean);
  const ziel = e.target;
  if (!dateien.length) {
    // Text: wenn nicht schon in einem Eingabefeld, in die Chat-Eingabe
    if (!(ziel instanceof HTMLTextAreaElement || ziel instanceof HTMLInputElement) && !$("#chatAnsicht").hidden) { text.focus(); }
    return;
  }
  e.preventDefault();
  if (!$("#bildAnsicht").hidden) { bildEingabeSetzen(aktivesAblageFeld(), dateien[0]); return; }
  dateienAnhaengen(dateien);
});

for (const typ of ["dragenter", "dragover"]) document.addEventListener(typ, (e) => { e.preventDefault(); if (!$("#chatAnsicht").hidden) $("#eingabe").classList.add("ziehen"); });
document.addEventListener("dragleave", (e) => { if (!e.relatedTarget) $("#eingabe").classList.remove("ziehen"); });
document.addEventListener("drop", (e) => {
  e.preventDefault(); $("#eingabe").classList.remove("ziehen");
  const dateien = [...(e.dataTransfer?.files || [])];
  if (!dateien.length) return;
  if (!$("#bildAnsicht").hidden) { const ablage = e.target.closest?.(".ablage"); bildEingabeSetzen(ablage?.dataset.feld || aktivesAblageFeld(), dateien[0]); return; }
  dateienAnhaengen(dateien);
});

// ------------------------------------------------------------------ Bilder: Rechtsklick, Großansicht

function bildBedienen(img, original, extra) {
  img.addEventListener("click", () => { const l = $("#leuchtkasten"); l.querySelector("img").src = img.src; l.hidden = false; });
  img.addEventListener("contextmenu", (e) => {
    e.preventDefault();
    const eintraege = [
      ["💾 Speichern unter …", () => senden({ typ: "bildSpeichern", url: img.src, original })],
      ["📋 Bild kopieren", () => senden({ typ: "bildKopieren", url: img.src })],
      ["💬 Im Chat anhängen", () => { reiterZeigen("chatAnsicht"); senden({ typ: "bildAlsAnhang", url: img.src, ziel: "chat" }); }],
      ["🖼 Als Eingabebild (Bilder)", () => { reiterZeigen("bildAnsicht"); senden({ typ: "bildAlsAnhang", url: img.src, ziel: "bild" }); }],
      ["🔍 Groß anzeigen", () => img.click()],
      ...(extra || []),
    ];
    menueZeigen(e.clientX, e.clientY, eintraege);
  });
}
function menueZeigen(x, y, eintraege) {
  const m = $("#kontextmenue"); m.innerHTML = "";
  for (const [t, f] of eintraege) { const b = el("button", null, t); b.onclick = () => { m.hidden = true; f(); }; m.append(b); }
  m.hidden = false;
  m.style.left = Math.min(x, innerWidth - m.offsetWidth - 8) + "px";
  m.style.top = Math.min(y, innerHeight - m.offsetHeight - 8) + "px";
}
document.addEventListener("click", (e) => { if (!e.target.closest("#kontextmenue")) $("#kontextmenue").hidden = true; });
$("#leuchtkasten").onclick = () => $("#leuchtkasten").hidden = true;
document.addEventListener("keydown", (e) => {
  if (e.key === "Escape") { $("#leuchtkasten").hidden = true; $("#kontextmenue").hidden = true; if (zustand.laeuft) senden({ typ: "stopp" }); }
  if (e.ctrlKey && e.key.toLowerCase() === "n") { e.preventDefault(); neuerChat(); }
});

// ------------------------------------------------------------------ Seitenleiste

function neuerChat() { if (zustand.laeuft) return; reiterZeigen("chatAnsicht"); senden({ typ: "chatNeu" }); text.focus(); }
$("#neuerChat").onclick = neuerChat;

function chatListeZeigen(liste) {
  const z = $("#chatListe"); z.innerHTML = "";
  const heute = new Date().toDateString(), gestern = new Date(Date.now() - 864e5).toDateString();
  let gruppe = null;
  for (const c of liste) {
    const d = new Date(c.geaendert);
    const g = d.toDateString() === heute ? "Heute" : d.toDateString() === gestern ? "Gestern" : (Date.now() - d < 7 * 864e5 ? "Letzte 7 Tage" : "Älter");
    if (g !== gruppe) { z.append(el("div", "gruppe", g)); gruppe = g; }
    const e = el("div", "chatEintrag"); e.dataset.id = c.id;
    const t = el("span", "titel", c.titel); e.title = c.titel;
    const um = el("button", "aktion", "✎"); um.title = "Umbenennen";
    const lo = el("button", "aktion", "🗑"); lo.title = "Löschen";
    e.append(t, um, lo);
    e.onclick = (ev) => { if (ev.target === um || ev.target === lo || ev.target.tagName === "INPUT") return; if (!zustand.laeuft) { reiterZeigen("chatAnsicht"); senden({ typ: "chatOeffnen", id: c.id }); } };
    um.onclick = () => {
      const i = el("input"); i.value = c.titel; t.replaceWith(i); i.focus(); i.select();
      const fertig = (ok) => { if (ok && i.value.trim()) senden({ typ: "chatUmbenennen", id: c.id, titel: i.value.trim() }); else i.replaceWith(t); };
      i.onkeydown = (k) => { if (k.key === "Enter") fertig(true); if (k.key === "Escape") fertig(false); };
      i.onblur = () => fertig(true);
    };
    lo.onclick = () => { if (confirm(`„${c.titel}“ löschen?`)) senden({ typ: "chatLoeschen", id: c.id }); };
    z.append(e);
  }
  chatListeMarkieren();
}
function chatListeMarkieren() { for (const e of document.querySelectorAll(".chatEintrag")) e.classList.toggle("aktiv", e.dataset.id === zustand.chatId); }

// ------------------------------------------------------------------ Reiter, Status

function reiterZeigen(ziel) {
  for (const r of document.querySelectorAll(".reiter")) r.classList.toggle("aktiv", r.dataset.ziel === ziel);
  for (const a of document.querySelectorAll(".ansicht")) a.hidden = a.id !== ziel;
}
for (const r of document.querySelectorAll(".reiter")) r.onclick = () => reiterZeigen(r.dataset.ziel);

function modelleZeigen(liste, letztes) {
  const s = $("#modell"); const alt = s.value; s.innerHTML = "";
  for (const m of liste) { const o = el("option", null, (m.bilder ? "👁 " : "") + m.name); o.value = m.id; o.title = m.id + (m.bilder ? " – versteht Bilder" : ""); s.append(o); }
  if (!liste.length) { const o = el("option", null, "keine Modelle"); o.value = ""; s.append(o); }
  s.value = liste.some((m) => m.id === alt) ? alt : liste.some((m) => m.id === letztes) ? letztes : (liste[0]?.id || "");
}

// Oben rechts: was llama-swap gerade geladen hat – wie im Manager unter "Modelle (llama-swap)"
const ZUSTAENDE = { ready: "bereit", starting: "lädt …", stopping: "wird beendet …", stopped: "gestoppt", shutdown: "heruntergefahren" };
function statusZeigen() {
  const z = $("#modellStatus"); z.innerHTML = "";
  if (!zustand.verbunden) return;
  if (!zustand.laufend.length) { z.append(el("span", "gedimmt", "kein Modell geladen – Grafikkarte frei")); return; }
  for (const m of zustand.laufend) {
    const bereit = m.zustand === "ready";
    const e = el("span", "modell");
    e.append(el("span", "punkt " + (bereit ? "ok" : "lädt")), el("span", null, m.name || name(m.id)),
             el("span", "zustand" + (bereit ? "" : " lädt"), ZUSTAENDE[m.zustand] || m.zustand));
    z.append(e);
  }
}
const name = (id) => id === "comfyui_auto" ? "ComfyUI" : (zustand.modelle.find((m) => m.id === id)?.name || id);

// ------------------------------------------------------------------ Live-Anzeige (rechts neben den Reitern)

const live = { an: false };
function liveStart() {
  Object.assign(live, { an: true, start: Date.now(), erster: null, token: 0, werkzeug: null });
  clearInterval(live.uhr); live.uhr = setInterval(liveZeigen, 250); liveZeigen();
}
function liveToken() { if (!live.an) return; if (!live.erster) live.erster = Date.now(); live.token++; }
function liveWerkzeug(n) { live.an = true; live.werkzeug = werkzeugName(n); clearInterval(live.uhr); live.uhr = setInterval(liveZeigen, 500); liveZeigen(); }
function liveTeile(...teile) {
  const z = $("#live"); z.innerHTML = "";
  for (const t of teile) { if (!t) continue; const s = el("span"); for (const [txt, art] of t) s.append(art ? el(art === "a" ? "span" : "b", art === "a" ? "akzent" : null, txt) : document.createTextNode(txt)); z.append(s); }
}
function liveZeigen() {
  if (!live.an) return;
  const s = (Date.now() - live.start) / 1000;
  if (live.werkzeug) { liveTeile([[live.werkzeug + " läuft …", null]]); return; }
  if (!live.erster) { liveTeile([["liest Prompt … ", null], [zahl(s, 0) + " s", "b"]]); return; }
  const t = (Date.now() - live.erster) / 1000;
  liveTeile([["⚡ ", null], [t > 0.4 ? zahl(live.token / t) : "…", "a"], [" Token/s", null]], [[String(live.token), "b"], [" Token", null]]);
}
/** Nach der Antwort: Live-Anzeige leeren – die Werte stehen unter jeder Nachricht. */
function liveFertig() {
  clearInterval(live.uhr); live.an = false; live.werkzeug = null;
  $("#live").innerHTML = "";
}

// ------------------------------------------------------------------ Fortschrittsbalken (Bildaufträge)

function fortschrittFuellen(ziel, m) {
  ziel.innerHTML = "";
  if (m.schritt != null && m.max) {
    const zeile = el("div", "balkenZeile"); const b = el("div", "balken"); const f = el("div");
    f.style.width = Math.min(100, 100 * m.schritt / m.max) + "%"; b.append(f);
    zeile.append(el("span", "gedimmt", "Schritt"), b, el("span", "wert", `${m.schritt} / ${m.max}` + (m.teil > 1 ? `  (Teil ${m.teil})` : "")));
    ziel.append(zeile);
    const info = []; if (m.wartend) info.push(`Warteschlange: ${m.wartend} weitere`); if (m.sekunden != null) info.push(`${m.sekunden} s`);
    if (info.length) ziel.append(el("div", "gedimmt klein", info.join(" · ")));
  } else ziel.append(el("div", "gedimmt klein", m.text));
}

function verbindungZeigen(v) {
  zustand.verbunden = v.llm;
  const p = $("#verbindung .punkt"); p.className = "punkt " + (v.llm ? (v.mcp ? "ok" : "lädt") : "fehler");
  $("#verbindungText").textContent = v.llm
    ? `${v.server} · ${v.modelle.length} Modelle${v.mcp ? " · Bild-MCP" : " · ohne Bild-MCP"}`
    : `${v.server}: ${v.llmFehler || "nicht verbunden"}`;
  $("#schalterBilder").disabled = !v.mcp;
  if (!v.llm) { toast("Keine Verbindung zu " + v.server + " – " + (v.llmFehler || "") , 5000); if (!v.keyGesetzt) einstellungenOeffnen(); }
}

// ------------------------------------------------------------------ Einstellungen

function einstellungenOeffnen() {
  const e = zustand.einstellungen;
  $("#eServer").value = e.server || "127.0.0.1"; $("#eSwapPort").value = e.swapPort || 9292; $("#eMcpPort").value = e.mcpPort || 9294;
  $("#eKey").value = ""; $("#eKey").placeholder = e.keyGesetzt ? "gespeichert – leer lassen, um ihn zu behalten" : "Key aus der Datei config.yaml bzw. LLAMA_SWAP_KEY";
  $("#eKeyLoeschen").checked = false; $("#eSystem").value = e.systemprompt || "";
  $("#einstellungen").hidden = false; $("#eServer").focus();
}
$("#einstellungenKnopf").onclick = einstellungenOeffnen;
$("#eAbbrechen").onclick = () => $("#einstellungen").hidden = true;
$("#eStandard").onclick = () => $("#eSystem").value = zustand.einstellungen.standardSystemprompt || "";
$("#eSpeichern").onclick = () => {
  const e = { typ: "einstellungenSpeichern", server: $("#eServer").value.trim() || "127.0.0.1", swapPort: Number($("#eSwapPort").value) || 9292,
    mcpPort: Number($("#eMcpPort").value) || 9294, key: $("#eKey").value.trim(), keyLoeschen: $("#eKeyLoeschen").checked, systemprompt: $("#eSystem").value };
  Object.assign(zustand.einstellungen, { server: e.server, swapPort: e.swapPort, mcpPort: e.mcpPort, systemprompt: e.systemprompt, keyGesetzt: zustand.einstellungen.keyGesetzt || !!e.key });
  senden(e); $("#einstellungen").hidden = true; $("#verbindungText").textContent = "verbinde …";
};

// ------------------------------------------------------------------ Reiter "Bilder" (Bild-MCP direkt)

function bildWerkzeugeZeigen() {
  const s = $("#bildWerkzeug"); const alt = s.value; s.innerHTML = "";
  for (const w of zustand.werkzeuge.filter((w) => w.schema?.properties && !["rezepte_liste", "figuren_liste"].includes(w.name))) {
    const o = el("option", null, werkzeugName(w.name).replace(/^🖼 /, "")); o.value = w.name; s.append(o);
  }
  if (!s.options.length) { const o = el("option", null, "Bild-MCP nicht verbunden"); o.value = ""; s.append(o); }
  if ([...s.options].some((o) => o.value === alt)) s.value = alt;
  bildFelderZeigen();
}
$("#bildWerkzeug").onchange = bildFelderZeigen;

/** Aus der Werkzeugbeschreibung: Rezepte ("- name*: wofür"), Stile ("Stile (Parameter stil): a, b"). */
function auswahlAus(beschreibung) {
  const rezepte = [...beschreibung.matchAll(/^- ([\w.-]+)(\*?): (.*)$/gm)].map((m) => ({ name: m[1], standard: !!m[2], text: m[3] }));
  const stile = (beschreibung.match(/^Stile \(Parameter stil\): (.*)$/m)?.[1] || "").split(",").map((s) => s.trim()).filter(Boolean);
  return { rezepte, stile };
}

function bildFelderZeigen() {
  const w = zustand.werkzeuge.find((x) => x.name === $("#bildWerkzeug").value);
  const z = $("#bildFelder"); z.innerHTML = ""; zustand.bildEingaben = {};
  $("#bildBeschreibung").textContent = w ? (w.beschreibung.split("\n")[0] || "") : "";
  if (!w) return;
  const { rezepte, stile } = auswahlAus(w.beschreibung);
  const pflicht = new Set(w.schema.required || []);
  const reihenfolge = ["prompt", "bild", "bild2", "rezept", "format", "figur", "outfit", "stil", "ausschnitt", "varianten", "ausgabe", "art", "dauer", "formate"];
  const props = Object.entries(w.schema.properties).filter(([k]) => k !== "save_to")
    .sort(([a], [b]) => ((reihenfolge.indexOf(a) + 1 || 99) - (reihenfolge.indexOf(b) + 1 || 99)));
  // selten gebrauchte Felder zugeklappt
  const weitere = el("details"); weitere.append(el("summary", "gedimmt klein", "Weitere Einstellungen"));
  const weitereFelder = el("div"); weitereFelder.style.cssText = "display:flex;flex-direction:column;gap:10px;margin-top:8px";
  weitere.append(weitereFelder);
  for (const [k, p] of props) {
    const ziel = reihenfolge.includes(k) || pflicht.has(k) ? z : weitereFelder;
    const l = el("label"); l.title = p.description || "";
    l.append(el("span", null, k + (pflicht.has(k) ? " *" : "")));
    let f;
    if (k === "bild" || k === "bild2") {
      f = el("div", "ablage", "Bild hierher ziehen, Strg+V oder klicken"); f.dataset.feld = k; f.tabIndex = 0;
      f.onclick = () => { const i = el("input"); i.type = "file"; i.accept = "image/*"; i.onchange = () => i.files[0] && bildEingabeSetzen(k, i.files[0]); i.click(); };
      f.onfocus = () => zustand.ablageFeld = k;
      l.append(f); ziel.append(l); continue;
    }
    if (k === "prompt") { f = el("textarea"); f.rows = 4; f.placeholder = p.description || ""; }
    else if (k === "rezept" && rezepte.length) {
      f = el("select"); f.append(Object.assign(el("option", null, "(automatisch wählen)"), { value: "" }));
      for (const r of rezepte) { const o = el("option", null, r.name + (r.standard ? " ★" : "")); o.value = r.name; o.title = r.text; f.append(o); }
    } else if (k === "figur" && /: .+ = /.test(p.description || "")) {
      // "… (z. B. 'figur_a, figur_b'): holo = Holo, bocchi = Bocchi" → Auswahl, mehrere per Komma möglich
      const namen = [...(p.description.split("): ").pop() || "").matchAll(/([\w.-]+) = ([^,]*)/g)];
      f = el("input"); f.setAttribute("list", "figurListe"); f.placeholder = "Figur (mehrere mit Komma)";
      const dl = el("datalist"); dl.id = "figurListe"; for (const [, n, a] of namen) dl.append(Object.assign(el("option", null, a.trim()), { value: n })); l.append(dl);
    } else if (k === "stil" && stile.length) {
      f = el("input"); f.setAttribute("list", "stilListe"); f.placeholder = "z. B. " + stile.slice(0, 3).join(", ");
      const dl = el("datalist"); dl.id = "stilListe"; for (const s of stile) dl.append(Object.assign(el("option"), { value: s })); l.append(dl);
    } else if (p.enum) {
      f = el("select"); f.append(Object.assign(el("option", null, "(Standard)"), { value: "" }));
      for (const v of p.enum) f.append(Object.assign(el("option", null, v), { value: v }));
    } else if (k === "format") {
      f = el("select"); f.append(Object.assign(el("option", null, "(Standard)"), { value: "" }));
      for (const v of ["quadrat", "hoch", "quer", "16:9", "9:16", "21:9"]) f.append(Object.assign(el("option", null, v), { value: v }));
    } else if (p.type === "integer" || p.type === "number") { f = el("input"); f.type = "number"; f.step = p.type === "integer" ? "1" : "any"; f.placeholder = p.description || ""; }
    else { f = el("input"); f.placeholder = p.description || ""; }
    f.dataset.feld = k; f.dataset.typ = p.type || "string";
    l.append(f); ziel.append(l);
  }
  if (weitereFelder.children.length) z.append(weitere);
}

function aktivesAblageFeld() { return zustand.ablageFeld || "bild"; }
async function bildEingabeSetzen(feld, datei) {
  const ablage = document.querySelector(`.ablage[data-feld="${feld}"]`);
  if (!ablage) { toast("Dieses Werkzeug nimmt kein Eingabebild."); return; }
  try {
    const a = await dateiLesen(datei);
    zustand.bildEingaben[feld] = a;
    ablage.innerHTML = ""; const img = el("img"); img.src = a.vorschau; ablage.append(img, el("span", null, a.name + " – klicken zum Ändern"));
  } catch (e) { toast(e.message); }
}

$("#bildLos").onclick = () => {
  if (zustand.bildLaeuft) { senden({ typ: "bildStopp" }); return; }
  const werkzeug = $("#bildWerkzeug").value; if (!werkzeug) return;
  const argumente = {};
  for (const f of $("#bildFelder").querySelectorAll("[data-feld]")) {
    if (f.classList.contains("ablage")) continue;
    const v = f.value.trim(); if (!v) continue;
    argumente[f.dataset.feld] = f.dataset.typ === "integer" ? parseInt(v, 10) : f.dataset.typ === "number" ? parseFloat(v) : v;
  }
  const w = zustand.werkzeuge.find((x) => x.name === werkzeug);
  for (const p of w?.schema?.required || []) if (!(p in argumente) && !zustand.bildEingaben[p]) { toast(`Bitte „${p}“ ausfüllen.`); return; }
  const bilder = {}; for (const [k, a] of Object.entries(zustand.bildEingaben)) bilder[k] = { name: a.name, daten: a.daten };
  zustand.bildLaeuft = true; $("#bildLos").textContent = "■ Abbrechen"; $("#bildStatus").textContent = "läuft … (lädt ggf. erst ComfyUI)";
  senden({ typ: "bildWerkzeug", werkzeug, argumente, bilder });
};

function galerieZeigen(liste) {
  const g = $("#galerie"); g.innerHTML = "";
  if (!liste.length) { g.append(el("p", "gedimmt", "Noch keine Bilder. Links Werkzeug wählen, Prompt eingeben, „Erzeugen“.")); return; }
  for (const b of liste) {
    const f = el("figure"); const img = el("img"); img.src = b.url; img.loading = "lazy";
    bildBedienen(img, b.original, [["🗑 Aus Galerie löschen", () => senden({ typ: "galerieLoeschen", url: b.url })]]);
    f.append(img, el("figcaption", null, (b.prompt || b.werkzeug || "") + (b.zeit ? " · " + new Date(b.zeit).toLocaleString("de-DE", { dateStyle: "short", timeStyle: "short" }) : "")));
    const info = bildInfo(b.info);
    if (info) f.append(el("div", "bildInfo", info));
    f.title = b.prompt || "";
    g.append(f);
  }
}

// ------------------------------------------------------------------ Nachrichten von C#

window.chrome.webview.addEventListener("message", (e) => {
  const m = e.data;
  switch (m.typ) {
    case "init": zustand.einstellungen = m.einstellungen;
      $("#schalterWeb").classList.toggle("an", m.einstellungen.werkzeugeWeb);
      $("#schalterBilder").classList.toggle("an", m.einstellungen.werkzeugeBilder); break;
    case "verbindung":
      zustand.modelle = m.modelle; zustand.werkzeuge = m.werkzeuge; zustand.letztesModell = m.letztesModell;
      zustand.einstellungen.keyGesetzt = m.keyGesetzt;
      modelleZeigen(m.modelle, m.letztesModell); bildWerkzeugeZeigen(); verbindungZeigen(m); statusZeigen(); break;
    case "status":
      zustand.laufend = m.ok ? m.laufend : [];
      if (!m.ok) {
        // nicht erreichbar: der Chat versucht es alle 3 s selbst erneut (C# verbindet neu, sobald der Server antwortet)
        $("#verbindung .punkt").className = "punkt fehler";
        $("#verbindungText").textContent = `${m.server || zustand.einstellungen.server}: nicht erreichbar – versuche erneut …`;
        zustand.verbunden = false;
      }
      // Ohne zuletzt benutztes Modell einmalig das gerade geladene wählen (spart einen Modellwechsel)
      if (!zustand.modellVorgewaehlt && zustand.modelle.length) {
        zustand.modellVorgewaehlt = true;
        const geladen = zustand.laufend.find((x) => x.zustand === "ready" && zustand.modelle.some((mm) => mm.id === x.id));
        if (!zustand.letztesModell && geladen) $("#modell").value = geladen.id;
      }
      statusZeigen(); break;
    case "chats": chatListeZeigen(m.liste); break;
    case "chat": chatAnzeigen(m); break;
    case "nutzer": zustand.chatId = m.id; nutzerAnzeigen(m.nachricht); nachUnten(true); break;
    case "antwortStart": antwortStart(); liveStart(); break;
    case "strom": strom(m.art, m.t); liveToken(); break;
    case "antwortEnde": antwortEnde(m.nachricht); liveFertig(); break;
    case "werkzeugStart": liveWerkzeug(m.name); break;   // Karte entsteht mit antwortEnde (enthält die Aufrufe)
    case "werkzeugFortschritt": {
      // Balken unter der (zugeklappten) Karte, wie im Manager
      const karte = document.querySelector(`details.werkzeug[data-id="${CSS.escape(m.id)}"]`);
      if (karte) {
        let f = document.querySelector(`.werkzeugFortschritt[data-id="${CSS.escape(m.id)}"]`);
        if (!f) { f = el("div", "werkzeugFortschritt"); f.dataset.id = m.id; karte.after(f); }
        const u = unten(); fortschrittFuellen(f, m); if (u) nachUnten(true);
      }
      break;
    }
    case "werkzeugEnde":
      document.querySelector(`.werkzeugFortschritt[data-id="${CSS.escape(m.nachricht.aufrufId || "")}"]`)?.remove();
      werkzeugErgebnis(m.nachricht); nachUnten(); break;
    case "fertig":
      // Gestoppt mitten in der Antwort: kein antwortEnde → Cursor weg; leere Antwort ganz entfernen, sonst als abgebrochen kennzeichnen
      if (aktuell) {
        const a = aktuell;
        if (!a.text.trim() && !a.denkText.trim()) a.wurzel.remove();
        else {
          a.inhalt.classList.remove("cursor");
          if (a.text) markdown(a.inhalt, a.text, true);
          if (a.denken) { a.denken.classList.remove("denktGerade"); a.denken.querySelector("summary").textContent = "Gedanken"; }
          a.wurzel.append(el("div", "gedimmt klein", "⏹ abgebrochen – nicht im Verlauf gespeichert"));
        }
      }
      aktuell = null; laufendSetzen(false);
      document.querySelectorAll(".werkzeugFortschritt").forEach((x) => x.remove());
      liveFertig();
      break;
    case "hinweis": toast(m.text); break;
    case "fehler": toast("Fehler: " + m.text, 5000); break;
    case "anhang":
      if (m.ziel === "bild" || !$("#bildAnsicht").hidden) {
        const blob = new Blob([Uint8Array.from(atob(m.daten), (c) => c.charCodeAt(0))], { type: m.mime });
        bildEingabeSetzen(aktivesAblageFeld(), new File([blob], m.name, { type: m.mime }));
      } else { zustand.anhaenge.push({ name: m.name, mime: m.mime, daten: m.daten, vorschau: `data:${m.mime};base64,${m.daten}` }); anhaengeZeigen(); }
      break;
    case "bildFortschritt": fortschrittFuellen($("#bildStatus"), m); break;
    case "bildErgebnis":
      zustand.bildLaeuft = false; $("#bildLos").textContent = "Erzeugen";
      $("#bildStatus").textContent = m.fehler ? "Fehler – Details unten" : `fertig: ${m.bilder.length} Bild(er)` + (bildInfo(m.text) ? "  ·  " + bildInfo(m.text) : "");
      $("#bildText").hidden = false; $("#bildText pre").textContent = m.text; if (m.fehler) $("#bildText").open = true;
      break;
    case "galerie": zustand.galerie = m.liste; galerieZeigen(m.liste); break;
  }
});

senden({ typ: "bereit" });
text.focus();
