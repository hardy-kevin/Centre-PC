// Applique les filtres de confidentialité actuels (Serveur/filtres.js) aux retours déjà stockés.
//   node Outils/nettoyer-retours.mjs <lignes.json> <sortie.sql> <rapport.md>
// lignes.json : sortie de « wrangler d1 execute … --json --command "SELECT rowid AS id, type, donnees FROM retours" ».
// sortie.sql  : UPDATE (champ nettoyé) et DELETE (retour qui ne doit pas être gardé), à exécuter sur la base.
// rapport.md  : nombres et natures des corrections, sans jamais recopier le contenu retiré.
import { readFileSync, writeFileSync } from "node:fs";
import NOMS from "../Serveur/noms-donnees.js";
import LIEUX from "../Serveur/lieux-donnees.js";
import { getListes, getLieux, protegerNoms } from "../Serveur/filtres.js";

const [entree, sortie, rapport] = process.argv.slice(2);
if (!entree || !sortie || !rapport) { console.error("Usage : node nettoyer-retours.mjs <lignes.json> <sortie.sql> <rapport.md>"); process.exit(2); }

const brut = readFileSync(entree, "utf8").replace(/^﻿/, "");
const debut = brut.indexOf("[");
const json = JSON.parse(brut.slice(debut));
const lignes = (Array.isArray(json) ? json : [json]).flatMap((r) => r.results || []);
const L = await getListes(NOMS);
if (!L) { console.error("Listes de noms illisibles : nettoyage annulé (rien n'est modifié)."); process.exit(1); }
const P = await getLieux(LIEUX);

const sql = [], compte = {}, marqueurs = {};
const ajoute = (cle) => (compte[cle] = (compte[cle] || 0) + 1);
const q = (s) => "'" + String(s).replace(/'/g, "''") + "'";
for (const l of lignes) {
  let d;
  try { d = JSON.parse(l.donnees); } catch { sql.push(`DELETE FROM retours WHERE rowid = ${Number(l.id)};`); ajoute(`${l.type} : illisible, supprimé`); continue; }
  const avant = JSON.stringify(d);
  const apres = protegerNoms(L, l.type, structuredClone(d), P);
  if (apres === null) { sql.push(`DELETE FROM retours WHERE rowid = ${Number(l.id)};`); ajoute(`${l.type} : supprimé (nom de personne ou de lieu, donnée sensible ou numéro)`); continue; }
  const nouveau = JSON.stringify(apres);
  if (nouveau === avant) continue;
  sql.push(`UPDATE retours SET donnees = ${q(nouveau)} WHERE rowid = ${Number(l.id)};`);
  for (const k of Object.keys(apres)) {
    if (apres[k] === d[k]) continue;
    ajoute(`${l.type} : champ « ${k} » nettoyé`);
    for (const m of String(apres[k]).match(/%[A-Z]+%/g) || []) if (!String(d[k]).includes(m)) marqueurs[m] = (marqueurs[m] || 0) + 1;
    if (apres[k] === "" && d[k]) marqueurs["(vidé)"] = (marqueurs["(vidé)"] || 0) + 1;
  }
}
writeFileSync(sortie, sql.join("\n") + (sql.length ? "\n" : ""), "utf8");
const r = [`# Nettoyage des retours (${new Date().toISOString().slice(0, 16).replace("T", " ")})`, "",
  `${lignes.length} retour(s) examiné(s), ${sql.length} correction(s).`, ""];
for (const [k, n] of Object.entries(compte).sort()) r.push(`- ${k} : ${n}`);
if (Object.keys(marqueurs).length) { r.push("", "Ce qui a été retiré (nature seulement) :"); for (const [k, n] of Object.entries(marqueurs).sort()) r.push(`- ${k} : ${n}`); }
writeFileSync(rapport, r.join("\n") + "\n", "utf8");
console.log(r.join("\n"));
