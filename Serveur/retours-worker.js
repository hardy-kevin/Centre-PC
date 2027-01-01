// Point d'entrée des retours d'expérience de Centre PC (Cloudflare Workers + base D1, offre gratuite).
//
// Principes :
//  - aucune adresse IP n'est lue ni conservée ;
//  - tout ce qui arrive est considéré comme non fiable : taille plafonnée, format strict, champs tronqués ;
//  - plafond par installation et par jour ;
//  - données brutes supprimées après 90 jours (tâche planifiée quotidienne) ;
//  - effacement à la demande : POST /v1/effacement avec les identifiants d'installation (envoyé par Centre PC quand
//    l'utilisateur retire son accord) ;
//  - logiciels sensibles (santé, religion, vie sexuelle, syndicat) jamais stockés, identifiants techniques retirés
//    des erreurs : mêmes règles que l'application (Core/Feedback*.cs), refaites ici.
//
//  - double vérification des noms de personnes (mêmes règles et mêmes listes que l'application, voir
//    Core/PersonNames.cs) : rien n'est stocké qui citerait un prénom + nom, même envoyé par une ancienne version.
//
// Liaisons attendues (voir LISEZMOI.md) : DB = base D1.

import NOMS from "./noms-donnees.js";   // produit par Outils/listes-noms.ps1 (prénoms et noms de l'Insee, éditeurs connus)
import LIEUX from "./lieux-donnees.js";   // produit par Outils/listes-lieux.ps1 (communes de France, grandes villes du monde)
import { getListes, getLieux, protegerNoms } from "./filtres.js";

const MAX_BODY = 64 * 1024;        // octets
const MAX_EVENTS = 200;            // par envoi
const MAX_PER_DAY = 400;           // par installation et par jour
const MAX_GLOBAL_PER_DAY = 50000;  // tous envois confondus : protège la base contre un envoi massif forgé
const KEYS = {
  erreur: ["etape", "type", "message", "pile"],
  classement: ["application", "editeur", "categorie", "avant"],
  "non-reconnue": ["application", "editeur"],
  presente: ["application", "editeur", "categorie"],
  groupe: ["action", "nom", "applications"],
  "mot-cle": ["categorie", "mot", "applications"],
  raccourci: ["touches", "conflit", "defaut"],
  renommage: ["element", "extension", "propose", "type_propose", "type_final", "organisme", "date", "range"],
  dossier: ["action", "racine", "chemin", "profondeur", "vu_comme_appli", "types"],
  avis: ["prefere"],                  // « Votre avis » : fonction préférée (identifiant fixe)
  vote: ["evolution", "interet"],     // « Votre avis » : amélioration prévue qui intéresse (identifiant de la liste)
};
const TYPES = new Set(Object.keys(KEYS));
// Champs à valeurs fixes : toute autre valeur est remplacée par une chaîne vide (rien d'inattendu n'est gardé)
const ENUMS = {
  "groupe.action": ["creation", "ajout", "retrait", "sortie-groupe-auto", "dissociation"],
  "raccourci.conflit": ["aucun", "libere", "accepte"],
  "raccourci.defaut": ["oui", "non"],
  "renommage.element": ["fichier", "dossier"],
  "renommage.propose": ["utilise", "modifie", "ignore", "aucun"],
  "renommage.organisme": ["", "garde", "retire", "sans"],
  "renommage.date": ["", "garde", "retire", "sans"],
  "renommage.range": ["oui", "non"],
  "dossier.action": ["creation", "ajout"],
  "dossier.racine": ["documents", "images", "musique", "videos", "telechargements", "bureau", "autre"],
  "dossier.vu_comme_appli": ["", "oui", "non"],
  "avis.prefere": ["applications", "lanceur", "bureau", "documents", "mises-a-jour", "bilan", "espace", "comportement", "peripheriques"],
  "vote.interet": ["oui", "non"],
};
// Identifiant d'une amélioration de la liste du catalogue (jamais de texte)
const EVOLUTION = /^[a-z0-9][a-z0-9-]{0,39}$/;

/**
 * Effacement demandé par Centre PC quand l'utilisateur retire son accord : tous les retours des identifiants donnés
 * (12 au plus, identifiants aléatoires de 128 bits, connus seulement du PC qui les a créés).
 */
async function effacer(request, env) {
  if (request.method !== "POST") return reply(405, { erreur: "méthode non acceptée" });
  let body;
  try {
    const raw = await request.text();
    if (raw.length > 4096) return reply(413, { erreur: "trop volumineux" });
    body = JSON.parse(raw);
  } catch { return reply(400, { erreur: "format" }); }
  const ids = Array.isArray(body?.installations) ? body.installations.slice(0, 12).filter((i) => typeof i === "string" && /^[0-9a-f]{32}$/.test(i)) : [];
  if (ids.length === 0) return reply(400, { erreur: "format" });
  const res = await env.DB.batch(ids.map((i) => env.DB.prepare("DELETE FROM retours WHERE installation = ?").bind(i)));
  const effaces = res.reduce((n, r) => n + (r?.meta?.changes ?? 0), 0);
  return reply(200, { effaces });
}

const text = (v, max) => (typeof v === "string" ? v.slice(0, max) : "");
const reply = (status, body) => new Response(JSON.stringify(body), { status, headers: { "content-type": "application/json; charset=utf-8" } });

export default {
  async fetch(request, env) {
    const url = new URL(request.url);
    if (url.pathname === "/v1/effacement") return effacer(request, env);
    if (url.pathname !== "/v1/retours") return reply(404, { erreur: "introuvable" });
    if (request.method !== "POST") return reply(405, { erreur: "méthode non acceptée" });
    if (Number(request.headers.get("content-length") || 0) > MAX_BODY) return reply(413, { erreur: "trop volumineux" });

    let raw;
    try { raw = await request.text(); } catch { return reply(400, { erreur: "illisible" }); }
    if (raw.length > MAX_BODY) return reply(413, { erreur: "trop volumineux" });
    let body;
    try { body = JSON.parse(raw); } catch { return reply(400, { erreur: "format" }); }

    const installation = text(body?.installation, 32);
    if (!/^[0-9a-f]{32}$/.test(installation) || !Array.isArray(body?.evenements)) return reply(400, { erreur: "format" });

    const jourServeur = new Date().toISOString().slice(0, 10);
    const deja = await env.DB.prepare("SELECT COUNT(*) AS n FROM retours WHERE installation = ? AND recu = ?").bind(installation, jourServeur).first();
    let reste = MAX_PER_DAY - (deja?.n ?? 0);
    if (reste <= 0) return reply(429, { erreur: "plafond du jour atteint" });
    const total = await env.DB.prepare("SELECT COUNT(*) AS n FROM retours WHERE recu = ?").bind(jourServeur).first();
    if ((total?.n ?? 0) >= MAX_GLOBAL_PER_DAY) return reply(429, { erreur: "service saturé pour aujourd'hui" });

    const insert = env.DB.prepare(
      "INSERT OR IGNORE INTO retours (installation, empreinte, jour, recu, type, version, windows, donnees) VALUES (?, ?, ?, ?, ?, ?, ?, ?)");
    const L = await getListes(NOMS);
    const P = await getLieux(LIEUX);
    const batch = [];
    for (const e of body.evenements.slice(0, MAX_EVENTS)) {
      if (reste <= 0) break;
      const type = text(e?.Type, 20);
      const jour = text(e?.Jour, 10);
      const empreinte = text(e?.Empreinte, 16);
      if (!TYPES.has(type) || !/^\d{4}-\d{2}-\d{2}$/.test(jour) || !/^[0-9A-F]{16}$/.test(empreinte)) continue;
      const donnees = {};
      for (const k of KEYS[type]) {
        const v = text(e?.Donnees?.[k], 700);
        const allowed = ENUMS[type + "." + k];
        donnees[k] = allowed && !allowed.includes(v) ? "" : v;
      }
      if (type === "avis" && donnees.prefere === "") continue;
      if (type === "vote" && (!EVOLUTION.test(donnees.evolution) || donnees.interet === "")) continue;
      if (!protegerNoms(L, type, donnees, P)) continue;   // cite une personne : rien n'est stocké
      batch.push(insert.bind(installation, empreinte, jour, jourServeur, type, text(e?.Version, 20), text(e?.Windows, 30), JSON.stringify(donnees)));
      reste--;
    }
    if (batch.length > 0) await env.DB.batch(batch);
    return reply(200, { recus: batch.length });
  },

  // Tâche planifiée (une fois par jour) : les données brutes ne sont pas gardées plus de 90 jours.
  async scheduled(event, env) {
    const limite = new Date(Date.now() - 90 * 24 * 3600 * 1000).toISOString().slice(0, 10);
    await env.DB.prepare("DELETE FROM retours WHERE recu < ?").bind(limite).run();
  },
};
