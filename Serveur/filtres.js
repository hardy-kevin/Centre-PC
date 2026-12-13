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
  "international", "network", "networks", "incorporated", "pbc", "pty", "private", "fz", "app", "apps", "mobile", "browser", "audio",
  "video", "music", "laboratories", "laboratory", "informatique", "web", "cloud", "security", "soft", "consulting", "design", "works",
  "productions", "publishing", "editions", "edition", "ventures", "partners", "agency", "developer", "developers", "dev"]);
// Types dont un champ cite une application, un éditeur ou un mot : rien n'est stocké sans les listes
const AVEC_NOMS = new Set(["classement", "non-reconnue", "presente", "groupe", "mot-cle"]);

const fold = (s) => (s || "").replace(/Œ/g, "OE").replace(/œ/g, "oe").replace(/Æ/g, "AE").replace(/æ/g, "ae").replace(/ß/g, "ss")
  .normalize("NFD").replace(/\p{Mn}/gu, "").toLowerCase().normalize("NFC").replace(/ς/g, "σ");

// ------------------------------------------------------------------ autres écritures (même règles que PersonNames.cs)
/** Lettre d'une écriture non latine (cyrillique, grec, arabe, hébreu, indiennes, chinois, japonais, coréen…). */
const nonLatin = (c) => {
  const n = c.codePointAt(0);
  return n >= 0x370 && /\p{L}/u.test(c) && !(n >= 0x1e00 && n <= 0x1eff) && !(n >= 0x2c60 && n <= 0x2c7f)
    && !(n >= 0xa720 && n <= 0xa7ff) && !(n >= 0xab30 && n <= 0xab6f) && !(n >= 0xff21 && n <= 0xff5a);
};
export const autreEcriture = (t) => !!t && [...fold(t)].some(nonLatin);
/** Idéogrammes chinois, kana japonais, syllabes coréennes : noms écrits sans espace (« 김민준 », « 山田太郎 »). */
const estCjk = (c) => { const n = c.codePointAt(0); return (n >= 0x4e00 && n <= 0x9fff) || (n >= 0x3400 && n <= 0x4dbf) || (n >= 0x3040 && n <= 0x30ff) || (n >= 0xac00 && n <= 0xd7af); };
const motCjk = (m) => m.length > 0 && [...m].every(estCjk);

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

/** Mot replié : lettres a-z s'il est en écriture latine, sinon ses lettres (et signes) dans son écriture. */
export function plierMot(brut) {
  const f = fold(brut);
  if (/[a-z]/.test(f)) return f.replace(/[^a-z]/g, "");
  return f.replace(/[^\p{L}\p{M}]/gu, "");
}
function mots(texte) {
  const res = [];
  for (const m of (texte || "").matchAll(/[\p{L}\p{M}]+/gu)) {
    const f = plierMot(m[0]);
    if ((f.length >= 3 || (motCjk(f) && f.length >= 1)) && !PARTICULES.has(f)) res.push({ index: m.index, length: m[0].length, mot: f });
  }
  return res;
}
const paire = (L, a, b) => (L.prenoms.has(a) && L.noms.has(b)) || (L.noms.has(a) && L.prenoms.has(b));
/**
 * Nom complet écrit d'un seul tenant en chinois, japonais ou coréen, au début du mot : nom de famille (1 ou 2 signes)
 * puis prénom (« 김민준 », « 山田太郎 », aussi suivi d'une particule : « 김민준의 »). Renvoie sa longueur, 0 sinon.
 */
function nomCjk(L, m) {
  const c = [...m];
  if (!motCjk(m)) return 0;
  // Nom chinois de 2 ou 3 idéogrammes commençant par un nom de famille très courant (« 王伟 », « 李娜 ») : les prénoms
  // chinois, trop variés, manquent aux listes. Un mot ordinaire qui commence ainsi est écarté aussi, par prudence.
  if ((c.length === 2 || c.length === 3) && c.every(estHan) && NOMS_CHINOIS.includes(c[0])) return m.length;
  const coreen = c[0].codePointAt(0) >= 0xac00;
  for (let n = Math.min(c.length, 5); n >= 2; n--)
    for (let k = 1; k <= 2 && k < n; k++) {
      const p = n - k;
      if (p < (coreen ? 2 : 1) || p > 3) continue;
      if (L.noms.has(c.slice(0, k).join("")) && L.prenoms.has(c.slice(k, n).join(""))) return c.slice(0, n).join("").length;
    }
  return 0;
}
// Noms de famille chinois les plus portés (même liste que PersonNames.ChineseSurnames)
const NOMS_CHINOIS = "王李张刘陈杨黄赵吴周徐孙马朱胡郭何高林罗郑梁谢宋唐许韩冯邓曹彭曾肖田董袁潘于蒋蔡余杜叶程苏魏吕丁任沈姚卢姜崔钟谭陆汪范金石廖贾夏韦付方白邹孟熊秦邱江尹薛闫段雷侯龙史陶黎贺顾毛郝龚邵万钱严覃武戴莫孔向汤";
const estHan = (ch) => { const n = ch.codePointAt(0); return (n >= 0x4e00 && n <= 0x9fff) || (n >= 0x3400 && n <= 0x4dbf); };
// Initiale(s) suivie(s) d'un nom (« J. Dupont », « J.-P. Martin ») : une personne, même au nom rare
const INITIALE = /(?<!\p{L})\p{Lu}\.(?:\s?-?\p{Lu}\.)*\s?\p{Lu}\p{Ll}{2,}/gu;
// Prénom en fin de nom, après « de », « chez », « pour », « by »… (« Photos de Léa », « Jeu de Kevin ») : nom de famille inutile
const APRES = /(?:^|[\s(])(?:de|d['’]|chez|pour|by|von|di|da)\s*(\p{Lu}\p{Ll}+)\s*$/u;
// Prénom au possessif (« Emma's Photos ») ; famille + nom (« Compta famille Martin »)
const POSSESSIF = /(?<!\p{L})(\p{Lu}\p{Ll}+)['’]s(?!\p{L})/gu;
const FAMILLE = /(?<!\p{L})(?:[Ff]amille|[Ff]amily|[Ff]amilie|[Ff]amilia|[Ff]amiglia)\s+(\p{Lu}\p{Ll}+)/gu;
function prenomFinal(L, texte) {
  const m = (texte || "").match(APRES);
  if (m && L.prenoms.has(plierMot(m[1]))) return true;
  for (const p of (texte || "").matchAll(POSSESSIF)) if (L.prenoms.has(plierMot(p[1]))) return true;
  for (const p of (texte || "").matchAll(FAMILLE)) if (L.noms.has(plierMot(p[1]))) return true;
  return false;
}
function contientNom(L, texte) {
  if (!texte) return false;
  const w = mots(texte);
  for (let i = 0; i + 1 < w.length; i++) if (paire(L, w[i].mot, w[i + 1].mot)) return true;
  if (w.some((x) => nomCjk(L, x.mot))) return true;
  INITIALE.lastIndex = 0;
  return INITIALE.test(texte) || prenomFinal(L, texte);
}
function masquerNoms(L, texte) {
  if (!texte) return texte;
  const w = mots(texte), zones = [];
  for (let i = 0; i < w.length; i++) {
    if (i + 1 < w.length && paire(L, w[i].mot, w[i + 1].mot)) { zones.push([w[i].index, w[i + 1].index + w[i + 1].length]); i++; }
    else if (nomCjk(L, w[i].mot)) zones.push([w[i].index, w[i].index + nomCjk(L, w[i].mot)]);
  }
  let t = texte;
  for (const [a, b] of zones.reverse()) t = t.slice(0, a) + "%NOM%" + t.slice(b);
  return t.replace(INITIALE, "%NOM%");
}
function editeurPersonne(L, editeur) {
  if (!editeur) return false;
  if (contientNom(L, editeur)) return true;
  const tokens = fold(editeur).match(/[a-z0-9]+/g) || [];
  const plat = tokens.join(" ");
  const connu = L.editeurs.has(plat) || L.editeurs.has(tokens.join(""));
  // Autre écriture : impossible de distinguer une entreprise d'une personne sans liste : vide, sauf éditeur connu
  if (autreEcriture(editeur)) return !connu;
  if (tokens.some((t) => ENTREPRISE.has(t)) || connu) return false;
  const w = tokens.filter((t) => t.length >= 3 && !PARTICULES.has(t) && !/^\d+$/.test(t));
  if (w.length === 1 && (L.noms.has(w[0]) || L.prenoms.has(w[0]))) return true;
  return ressemblePersonne(L, editeur);
}
/**
 * Éditeur de 2 ou 3 mots qui a la forme d'un nom de personne (« Greson Parichha », « HIMANSHU MALVIYA », « DavidXanatos »),
 * même absent des listes : aucun mot d'entreprise, aucun mot d'un éditeur connu, que des lettres.
 * Un éditeur réel peut être pris pour une personne : son nom n'est alors pas gardé (moins de données plutôt qu'un risque).
 */
function ressemblePersonne(L, editeur) {
  const separe = editeur.replace(/(?<=\p{Ll})(?=\p{Lu})/gu, " ");
  const w = separe.split(/\s+/).filter(Boolean);
  if (w.length < 2 || w.length > 3) return false;
  if (!w.every((x) => /^\p{Lu}(?:\p{Ll}+|\p{Lu}+)(?:[-'’]\p{Lu}?\p{Ll}+)*$/u.test(x))) return false;
  const f = w.map(plierMot);
  if (f.some((x) => ENTREPRISE.has(x) || L.editeurs.has(x))) return false;
  // Nom collé (« DavidXanatos ») : seulement s'il commence par un prénom
  if (separe !== editeur && !L.prenoms.has(f[0])) return false;
  return true;
}

// ------------------------------------------------------------------ noms de lieux (même règle que Core/PlaceNames.cs)
const LIEU_PREFIXES = ["mairie de", "mairie d", "ville de", "ville d", "commune de", "commune d", "office de tourisme de", "office de tourisme d",
  "agglo de", "agglomeration de", "metropole de", "communaute de communes de", "communaute d agglomeration de",
  "city of", "town of", "stadt", "gemeinde", "comune di", "ayuntamiento de", "cidade de", "prefeitura de"];
const LIEU_SUFFIXES = ["metropole", "agglo", "agglomeration", "mairie", "ville", "city", "app", "appli", "officiel", "officielle", "mobile",
  "info", "infos", "tourisme", "tourism", "transports", "bus"];
const cleLieu = (s) => fold(s).replace(/[^a-z0-9]+/g, " ").trim();

let lieux; // Set des lieux (vide si le fichier manque : la règle ne bloque alors rien)
/** Liste des lieux (contenu de lieux-donnees.js, gzip en base64) ; chargée une fois. */
export async function getLieux(LIEUX) {
  if (lieux !== undefined) return lieux;
  lieux = new Set();
  try {
    if (!LIEUX) return lieux;
    const bin = Uint8Array.from(atob(LIEUX), (c) => c.charCodeAt(0));
    const txt = await new Response(new Blob([bin]).stream().pipeThrough(new DecompressionStream("gzip"))).text();
    if (!txt.startsWith("CentrePC-lieux 1\n")) return lieux;
    let dans = false;
    for (const raw of txt.split("\n")) {
      const t = raw.trim();
      if (!t) continue;
      if (t[0] === "[") { dans = t === "[lieux]"; continue; }
      if (dans && t.length >= 3 && t.length <= 80) lieux.add(t);
    }
    if (lieux.size < 1000) lieux = new Set();
  } catch { lieux = new Set(); }
  return lieux;
}

/** Vrai si le texte entier désigne un lieu (« Nantes », « Mairie de Brest », « Lyon Métropole »). */
export function estLieu(P, t) {
  if (!P || !P.size || !t) return false;
  const k = cleLieu(t);
  if (k.length < 3) return false;
  if (P.has(k)) return true;
  for (const p of LIEU_PREFIXES) if (k.startsWith(p + " ") && P.has(k.slice(p.length + 1))) return true;
  for (const s of LIEU_SUFFIXES) if (k.endsWith(" " + s) && P.has(k.slice(0, -(s.length + 1)))) return true;
  return false;
}

/** Applique les règles de noms à un événement ; renvoie null s'il ne doit pas être stocké. */
export function protegerNoms(L, type, d, P) {
  if (type === "erreur") { d.etape = nettoyer(d.etape); d.message = nettoyer(d.message); }
  // Logiciel ou mot qui révèle une donnée sensible : rien n'est stocké
  if (sensible(d.application) || sensible(d.mot) || (type === "groupe" && sensible(d.applications))) return null;
  // Nom de logiciel, mot-clé, groupe ou dossier qui contient un numéro, une adresse, un e-mail… : rien n'est stocké
  if (type !== "erreur" && ["application", "mot", "applications", "nom", "chemin"].some((k) => contientIdentifiant(d[k]))) return null;
  // Nom de lieu (une application « Nantes » dit où vit la personne)
  if (type !== "erreur" && (estLieu(P, d.application) || estLieu(P, d.mot))) return null;
  if (d.editeur !== undefined && (sensible(d.editeur) || contientIdentifiant(d.editeur) || estLieu(P, d.editeur))) d.editeur = "";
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
