// Vérifie que le service des retours (Serveur/filtres.js) applique les mêmes règles que l'application :
// cas communs de Tests/filtres-communs.json, aussi vérifiés côté application par FiltresCommunsTests.cs.
// Lancé par l'Atelier après les tests (« Compiler et tester ») : node Outils/verifier-filtres.mjs
import { readFileSync } from "node:fs";
import { protegerNoms } from "../Serveur/filtres.js";

const cas = JSON.parse(readFileSync(new URL("../Tests/filtres-communs.json", import.meta.url), "utf8"));
const L = { prenoms: new Set(cas.listes.prenoms), noms: new Set(cas.listes.noms), editeurs: new Set(cas.listes.editeurs) };
const P = new Set(cas.listes.lieux);
const echecs = [];
let n = 0;
for (const [nom, bloque] of cas.application) {
  n++;
  const obtenu = protegerNoms(L, "presente", { application: nom, categorie: "Jeux" }, P) === null;
  if (obtenu !== bloque) echecs.push(`application « ${nom} » : attendu ${bloque ? "retirée" : "gardée"}, obtenu ${obtenu ? "retirée" : "gardée"}`);
}
for (const [editeur, vide] of cas.editeur) {
  n++;
  const res = protegerNoms(L, "presente", { application: "Outil", categorie: "Jeux", editeur }, P);
  const obtenu = !res || res.editeur === "";
  if (obtenu !== vide) echecs.push(`éditeur « ${editeur} » : attendu ${vide ? "vidé" : "gardé"}, obtenu ${obtenu ? "vidé" : "gardé"}`);
}
for (const [message, attendu] of cas.erreur) {
  n++;
  const obtenu = protegerNoms(L, "erreur", { etape: "", message }, P).message;
  if (obtenu !== attendu) echecs.push(`erreur « ${message} » : attendu « ${attendu} », obtenu « ${obtenu} »`);
}
if (echecs.length) {
  console.log(`Filtres du service des retours : ${echecs.length} écart(s) sur ${n} cas communs avec l'application :`);
  for (const e of echecs) console.log("  - " + e);
  process.exit(1);
}
console.log(`Filtres du service des retours : ${n} cas communs vérifiés, identiques à l'application.`);
