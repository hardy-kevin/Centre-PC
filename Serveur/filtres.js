// Filtres de confidentialité du service des retours : mêmes règles que l'application (Core/Feedback*.cs, PersonNames.cs).
// Utilisés par le service (retours-worker.js) et par le nettoyage des retours déjà stockés (Outils/nettoyer-retours.mjs).

// ------------------------------------------------------------------ données sensibles et identifiants techniques
// Même liste que Feedback.SensitiveStems / SensitiveWords (Core/Feedback.Usage.cs) : à garder identiques.
const SENSIBLES_RACINES = ["diabet", "glycem", "insulin", "cancer", "oncolog", "chimiother", "psychiat", "psycholog", "therap", "depress", "anxiet",
  "bipolai", "bipolar", "autis", "epilep", "alzheimer", "parkinson", "dialys", "pregnan", "grossesse", "enceinte", "fertil",
  "ovulat", "contracept", "menstru", "avortement", "abortion", "addict", "sobriet", "alcoolique", "alcoholic", "seropositi",
  "bible", "coran", "quran", "koran", "islam", "muslim", "musulman", "chretien", "christian", "catholi", "protestan", "evangel",
  "eglise", "church", "mosque", "synagog", "torah", "talmud", "jewish", "hindou", "hindu", "bouddh", "buddhis", "priere",
  "prayer", "ramadan", "jehovah", "mormon",
  "grindr", "tinder", "bumble", "meetic", "happn", "badoo", "okcupid", "dating", "lgbt", "lesbi", "porn", "onlyfans", "fetish",
  "syndicat",
  "schwanger", "verhutung", "abtreibung", "suchtberat", "alkoholiker", "bibel", "kirche", "moschee", "gebetszeit", "katholi", "judisch", "partnersuche", "parship", "elitepartner", "lovoo", "schwul", "gewerkschaft", "embaraz", "anticoncep", "aborto", "adicci", "biblia", "iglesia", "mezquita", "catolic", "cristian", "homosex", "transgen", "gravidanz", "incinta", "contracce", "bibbia", "chiesa", "preghier", "moschea", "cattolic", "omosessual", "gravidez", "gestante", "igreja", "oracao", "mesquita", "cristao", "namoro", "zwanger", "kerk", "bijbel", "moskee", "vakbond", "ciaza", "koscio", "modlitw", "meczet", "katolick"];
const SENSIBLES_MOTS = ["vih", "hiv", "sida", "ivg", "tdah", "adhd", "psy", "gay", "queer", "sex", "sexe", "xxx", "cgt", "cfdt", "krebs", "gebet", "oracion", "sexo", "seks", "sucht"];
const SENSIBLE = new RegExp("(?<![a-z0-9])(?:(?:" + SENSIBLES_RACINES.join("|") + ")|(?:" + SENSIBLES_MOTS.join("|") + ")(?![a-z0-9]))");
export const sensible = (t) => !!t && SENSIBLE.test(fold(t.replace(/(?<=\p{Ll})(?=\p{Lu})/gu, " ")));

/** Identifiants techniques et chemins retirés d'un message d'erreur (même règles que Feedback.Clean). */
export function nettoyer(t) {
  if (!t) return t;
  t = t.replace(/[\w.+-]+@[\w-]+(\.[\w-]+)+/g, "%EMAIL%");
  t = t.replace(/\b(https?|ftp):\/\/([^\/\s"'«»?#]+)[^\s"'«»]*/gi, (m, p, h) => (m.length > p.length + 3 + h.length ? `${p}://${h}/…` : m));
  t = t.replace(/(?<![\w\/])(?:file:\/{2,3})?([a-z]):\/([^\s"'«»]*)/gi, (m, d, r) => d + ":\\" + r.replace(/\//g, "\\"));
  t = t.replace(/\bS-1-\d{1,3}(-\d+){1,14}\b/gi, "%SID%");
  t = t.replace(/\{?\b[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\b\}?/gi, "%GUID%");
  t = t.replace(/\b[0-9a-f]{2}([-:])[0-9a-f]{2}(\1[0-9a-f]{2}){4}\b/gi, "%MAC%");
  t = t.replace(/(?<![\w:%])(?:[0-9a-f]{0,4}:){2,7}[0-9a-f]{0,4}(?![\w:])/gi, (m) => ((m.includes("::") && m.length >= 3) || m.split(":").length >= 5 ? "%IP%" : m));
  t = t.replace(/(?<![\d.])(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})(?![\d.])/g, (m, a, b, c, d) =>
    [a, b, c, d].every((x) => Number(x) <= 255) && a !== "127" ? "%IP%" : m);
  t = numerosPersonnels(t);
  // Chemins : seuls ceux de Windows et des programmes sont gardés
  t = t.replace(/(?:[a-z]:\\|\\\\)[^"'«»\r\n]*/gi, (p) => {
    if (p.startsWith("\\\\")) return "\\\\…";
    const reste = p.slice(3);
    if (/^(Users|Utilisateurs|Documents and Settings)\\/i.test(reste)) return p.slice(0, 3) + "Users\\%UTILISATEUR%\\…";
    if (/^(Windows|Program Files|Program Files \(x86\)|ProgramData)(\\|$)/i.test(reste)) return p;
    return p.slice(0, 3) + "…";
  });
  return t;
}

/** Contrôle de Luhn (numéros de carte bancaire). */
function luhn(n) {
  const d = [...n].filter((c) => c >= "0" && c <= "9").map(Number);
  if (d.length < 13 || d.length > 19) return false;
  let s = 0;
  for (let i = 0; i < d.length; i++) { let x = d[d.length - 1 - i]; if (i % 2 === 1) { x *= 2; if (x > 9) x -= 9; } s += x; }
  return s % 10 === 0;
}

/** Numéros et coordonnées d'une personne (même règles que Feedback.MaskPersonalNumbers). */
export function numerosPersonnels(t) {
  if (!t) return t;
  t = t.replace(/\b[A-Z]{2}\d{2}(?: ?[A-Z0-9]{4}){3,7}(?: ?[A-Z0-9]{1,3})?\b/g, "%IBAN%");
  t = t.replace(/(?<![\w.-])\d(?:[ -]?\d){12,18}(?![\w.])/g, (m) => (luhn(m) ? "%CARTE%" : m));
  t = t.replace(/(?<![\w.-])[12] ?\d{2} ?(?:0[1-9]|1[0-2]|[2-9]\d) ?(?:\d{2}|2A|2B) ?\d{3} ?\d{3}(?: ?\d{2})?(?![\w.])/g, "%NIR%");
  t = t.replace(/(?<![\w+])\+\d{1,3}(?:[ .-]?\(?\d{1,4}\)?){2,6}(?!\w)/g, (m) => {
    const n = (m.match(/\d/g) || []).length;
    return n >= 8 && n <= 15 ? "%TELEPHONE%" : m;
  });
  t = t.replace(/(?<![\w.+-])0[1-9](?:[ .-]?\d{2}){4}(?![\w.])/g, "%TELEPHONE%");
  t = t.replace(new RegExp("(?<![\\p{L}\\p{N}_])\\d{1,4}(?: ?(?:bis|ter|[a-d]))?,? +(?:rue|avenue|av\\.|boulevard|bd|chemin|all[ée]e|impasse|place|quai|route|cours|square|lotissement|r[ée]sidence|lieu-dit)(?![\\p{L}\\p{N}_])[^\\r\\n,;]{0,60}", "giu"), "%ADRESSE%");
  // Adresse à l'anglaise (« 10 Downing Street »), à l'allemande (« Hauptstraße 3 »), à l'italienne ou à l'espagnole (« Via Roma 10 »)
  t = t.replace(/(?<![\p{L}\p{N}_])\d{1,5}[A-Za-z]? +(?:\p{Lu}[\p{L}'-]+ +){1,3}(?:Street|St\.|Road|Rd\.?|Avenue|Ave\.?|Lane|Ln\.?|Drive|Dr\.|Way|Boulevard|Blvd\.?|Court|Ct\.|Place|Square|Terrace|Close|Crescent)(?![\p{L}\p{N}_])/gu, "%ADRESSE%");
  t = t.replace(/(?<![\p{L}\p{N}_])\p{Lu}[\p{L}-]*(?:straße|strasse|str\.|weg|platz|gasse|allee|ring|damm) +\d{1,4}[a-z]?(?![\p{L}\p{N}_])/gu, "%ADRESSE%");
  t = t.replace(/(?<![\p{L}\p{N}_])(?:Via|Viale|Piazza|Corso|Calle|Avenida|Plaza|Carrer|Rua) +[\p{L}' .-]{2,40}?,? +\d{1,4}(?![\p{L}\p{N}_])/gu, "%ADRESSE%");
  t = t.replace(/(?<![\w.-])\d(?: ?\d){10,}(?![\w.])/g, "%NUMERO%");
  return t;
}

/** Vrai si le texte contient un identifiant ou un numéro personnel (le nettoyage le modifierait). */
const contientIdentifiant = (t) => !!t && nettoyer(t) !== t;

// ------------------------------------------------------------------ noms de personnes
const PARTICULES = new Set(["de", "du", "des", "la", "le", "les", "van", "von", "der", "den", "del", "della", "dos", "das", "da", "di", "el", "al",
  "ben", "bin", "mac", "mc", "saint", "sainte", "st", "ste"]);
const ENTREPRISE = new Set(["inc", "ltd", "llc", "llp", "plc", "sa", "sas", "sasu", "sarl", "eurl", "sci", "gmbh", "ag", "kg", "bv", "nv", "srl", "spa",
  "oy", "ab", "as", "kk", "corp", "corporation", "co", "company", "limited", "group", "groupe", "holding", "software", "logiciels", "games", "game",
  "studio", "studios", "technologies", "technology", "tech", "labs", "lab", "interactive", "entertainment", "digital", "media", "systems",
  "solutions", "services", "foundation", "fondation", "association", "project", "team", "community", "electronics", "industries",
  "international", "network", "networks"]);
// Types dont un champ cite une application, un éditeur ou un mot : rien n'est stocké sans les listes
const AVEC_NOMS = new Set(["classement", "non-reconnue", "presente", "groupe", "mot-cle"]);

const fold = (s) => (s || "").replace(/Œ/g, "OE").replace(/œ/g, "oe").replace(/Æ/g, "AE").replace(/æ/g, "ae").replace(/ß/g, "ss")
  .normalize("NFD").replace(/\p{Mn}/gu, "").toLowerCase();

let listes; // { prenoms, noms, editeurs } ou null si le fichier est absent ou illisible
/** Listes de noms (contenu de noms-donnees.js, gzip en base64) ; chargées une fois. */
export async function getListes(NOMS) {
  if (listes !== undefined) return listes;
  try {
    if (!NOMS) return (listes = null);
    const bin = Uint8Array.from(atob(NOMS), (c) => c.charCodeAt(0));
    const txt = await new Response(new Blob([bin]).stream().pipeThrough(new DecompressionStream("gzip"))).text();
    if (!txt.startsWith("CentrePC-noms 1\n")) return (listes = null);
    const l = { prenoms: new Set(), noms: new Set(), editeurs: new Set() };
    let cur = null;
    for (const raw of txt.split("\n")) {
      const t = raw.trim();
      if (!t) continue;
      if (t === "[prenoms]") cur = l.prenoms; else if (t === "[noms]") cur = l.noms; else if (t === "[editeurs]") cur = l.editeurs;
      else if (cur && t[0] !== "[") cur.add(t);
    }
    listes = l.prenoms.size > 1000 && l.noms.size > 1000 ? l : null;
  } catch { listes = null; }
  return listes;
}

function mots(texte) {
  const res = [];
  for (const m of (texte || "").matchAll(/\p{L}+/gu)) {
    const f = fold(m[0]).replace(/[^a-z]/g, "");
    if (f.length >= 3 && !PARTICULES.has(f)) res.push({ index: m.index, length: m[0].length, mot: f });
  }
  return res;
}
const paire = (L, a, b) => (L.prenoms.has(a) && L.noms.has(b)) || (L.noms.has(a) && L.prenoms.has(b));
function contientNom(L, texte) {
  const w = mots(texte);
  for (let i = 0; i + 1 < w.length; i++) if (paire(L, w[i].mot, w[i + 1].mot)) return true;
  return false;
}
function masquerNoms(L, texte) {
  const w = mots(texte), zones = [];
  for (let i = 0; i + 1 < w.length; i++)
    if (paire(L, w[i].mot, w[i + 1].mot)) { zones.push([w[i].index, w[i + 1].index + w[i + 1].length]); i++; }
  let t = texte;
  for (const [a, b] of zones.reverse()) t = t.slice(0, a) + "%NOM%" + t.slice(b);
  return t;
}
function editeurPersonne(L, editeur) {
  if (!editeur) return false;
  if (contientNom(L, editeur)) return true;
  const tokens = fold(editeur).match(/[a-z0-9]+/g) || [];
  const plat = tokens.join(" ");
  if (tokens.some((t) => ENTREPRISE.has(t)) || L.editeurs.has(plat) || L.editeurs.has(tokens.join(""))) return false;
  const w = tokens.filter((t) => t.length >= 3 && !PARTICULES.has(t) && !/^\d+$/.test(t));
  return w.length === 1 && (L.noms.has(w[0]) || L.prenoms.has(w[0]));
}

/** Applique les règles de noms à un événement ; renvoie null s'il ne doit pas être stocké. */
export function protegerNoms(L, type, d) {
  if (type === "erreur") { d.etape = nettoyer(d.etape); d.message = nettoyer(d.message); }
  // Logiciel ou mot qui révèle une donnée sensible : rien n'est stocké
  if (sensible(d.application) || sensible(d.mot) || (type === "groupe" && sensible(d.applications))) return null;
  // Nom de logiciel, mot-clé, groupe ou dossier qui contient un numéro, une adresse, un e-mail… : rien n'est stocké
  if (type !== "erreur" && ["application", "mot", "applications", "nom", "chemin"].some((k) => contientIdentifiant(d[k]))) return null;
  if (d.editeur !== undefined && (sensible(d.editeur) || contientIdentifiant(d.editeur))) d.editeur = "";
  if (AVEC_NOMS.has(type) && !L) return null;
  if (!L) {
    // Erreur reçue alors que les listes manquent : seuls le type et la pile (noms de fonctions) sont gardés
    if (type === "erreur") { d.etape = ""; d.message = ""; }
    return d;
  }
  if (d.application !== undefined && contientNom(L, d.application)) return null;
  if (type === "groupe" && d.applications.split(" | ").some((a) => contientNom(L, a))) return null;
  if (type === "mot-cle" && contientNom(L, d.mot)) return null;
  if (d.editeur !== undefined && editeurPersonne(L, d.editeur)) d.editeur = "";
  if (type === "erreur") { d.etape = masquerNoms(L, d.etape); d.message = masquerNoms(L, d.message); }
  return d;
}
