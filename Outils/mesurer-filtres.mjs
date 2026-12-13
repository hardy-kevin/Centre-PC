// Mesure les filtres de confidentialité du service des retours (Serveur/filtres.js, mêmes règles que l'application)
// sur un jeu d'essai fictif (Tests/corpus-confidentialite.json), avec les vraies listes de noms et de lieux :
//   - taux de détection des textes qui désignent une personne, un lieu ou une donnée sensible ;
//   - taux de fausses alertes sur des noms d'applications ordinaires.
// Ce n'est pas un test qui échoue : une mesure à suivre (registre RGPD) après chaque amélioration des filtres.
//   node Outils/mesurer-filtres.mjs [Retours/mesure-filtres.md]
import { readFileSync, writeFileSync } from "node:fs";
import NOMS from "../Serveur/noms-donnees.js";
import LIEUX from "../Serveur/lieux-donnees.js";
import { getListes, getLieux, protegerNoms } from "../Serveur/filtres.js";

const L = await getListes(NOMS), P = await getLieux(LIEUX);
if (!L) { console.log("Listes de noms absentes ou illisibles : lancez d'abord Outils\\listes-noms.ps1."); process.exit(1); }
const corpus = JSON.parse(readFileSync(new URL("../Tests/corpus-confidentialite.json", import.meta.url), "utf8"));
const retire = (t) => protegerNoms(L, "presente", { application: t, categorie: "Jeux" }, P) === null;
const pct = (a, b) => (b ? Math.round((100 * a) / b) : 0) + " %";

const md = [`# Mesure des filtres de confidentialité (${new Date().toISOString().slice(0, 10)})`, "",
  `Listes : ${L.prenoms.size} prénoms, ${L.noms.size} noms, ${P.size} lieux.`, "",
  "| Catégorie | Détectés | Total | Taux |", "|---|---|---|---|"];
const manques = [];
let ok = 0, tot = 0;
for (const [cat, textes] of Object.entries(corpus.a_retirer)) {
  const pris = textes.filter(retire).length;
  ok += pris; tot += textes.length;
  md.push(`| ${cat} | ${pris} | ${textes.length} | ${pct(pris, textes.length)} |`);
  for (const t of textes) if (!retire(t)) manques.push(`${cat} : « ${t} »`);
}
md.push(`| **Ensemble** | **${ok}** | **${tot}** | **${pct(ok, tot)}** |`, "");
const fausses = corpus.a_garder.filter(retire);
md.push(`Fausses alertes sur des applications ordinaires : ${fausses.length} sur ${corpus.a_garder.length} (${pct(fausses.length, corpus.a_garder.length)}).`, "");
md.push("## Non détectés (données fictives)", "", ...manques.map((m) => "- " + m), "");
md.push("## Fausses alertes", "", ...(fausses.length ? fausses.map((f) => "- « " + f + " »") : ["- aucune"]), "");
const texte = md.join("\n");
console.log(texte);
if (process.argv[2]) writeFileSync(process.argv[2], texte, "utf8");
