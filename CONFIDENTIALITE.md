# Confidentialité

*Version du 15 décembre 2026 (tranche d'âge indiquée par Windows, gardée en mémoire seulement ; liste des pays des retours corrigée). Version précédente, 13 décembre 2026 : noms de lieux et noms de personnes dans toutes les écritures jamais envoyés, durées de conservation des copies précisées.*

**Centre PC ne collecte aucune donnée personnelle.** Vos réglages, l'historique, les journaux et les rapports restent sur votre PC. Deux choses sont proposées **uniquement si vous l'acceptez** : la recherche en ligne des applications inconnues et les retours anonymes (voir plus bas). Les deux questions sont posées à la première ouverture, rien n'est coché d'avance, et refuser ne retire aucune fonction.

## Ce qui sort de votre PC, et pourquoi

| Quand | Vers qui | Quoi | Comment le désactiver |
|---|---|---|---|
| Classement des applications non reconnues, **si vous l'avez accepté** (ou si vous cliquez sur « Identifier en ligne ») | Catalogues publics : winget, Flathub, Steam, Google Play, Wikidata, GitHub ; site de l'application quand le programme en indique un | **Uniquement le nom de l'application** recherchée (recherche refaite au plus tous les 30 jours si rien n'a été trouvé, tous les 180 jours sinon, 25 applications au plus à la fois). Jamais cherchés : un nom contenant un nom de personne (voir plus bas), une adresse e-mail ou de page, un document, un script personnel, une application dont le nom révèle la santé, la religion, la vie sexuelle ou un engagement syndical | Répondre « Non » à l'accueil, ou Réglages › Tri automatique › décocher « Identifier en ligne les applications inconnues » |
| Corrections de classement (catalogue signé : catégories, mots-clés, organismes reconnus dans les documents, éditeurs connus) | GitHub | Aucune donnée (simple lecture d'un fichier public, une fois par jour au plus) | Réglages › Tri automatique › décocher « Recevoir les corrections de classement » |
| Listes de prénoms et de noms (Insee, Wikidata, recensement américain), qui empêchent l'envoi d'un nom de personne dans les retours | GitHub | Aucune donnée (simple lecture d'un fichier public signé, une fois par mois au plus) | Inutile : la liste intégrée à Centre PC suffit ; sans liste valide, aucun nom d'application, d'éditeur ni de mot-clé n'est envoyé |
| Recherche d'une nouvelle version de Centre PC | GitHub (version Microsoft Store : le Microsoft Store) | Aucune donnée (simple lecture de la page des versions) | Réglages › Version › décocher « Vérifier et installer automatiquement les nouvelles versions » (version Microsoft Store : désactiver « Mises à jour des applications » dans les paramètres du Store) |
| Mises à jour | Windows Update, winget, éditeurs des logiciels | Ce que ces services demandent pour fournir une mise à jour | Ne pas lancer de recherche de mises à jour ; désactiver la vérification quotidienne dans Réglages |
| Vérification de la connexion | Microsoft (adresse de test de Windows) | Aucune donnée | — |
| Test « Vitesse d'Internet » | Cloudflare | Données de test sans contenu | Ne pas lancer ce test |
| Liens vers le support d'un fabricant | Site du fabricant, dans votre navigateur | Le modèle de la carte mère ; pour Dell et Lenovo, le numéro de série du PC | Ne pas cliquer sur le lien |
| Installation d'un outil à votre demande (HWiNFO, LibreHardwareMonitor et son pilote PawnIO, CPU-Z…) | winget, GitHub et l'éditeur de l'outil | Téléchargement du logiciel | Ne pas cocher la mesure de la température du processeur ; ne pas utiliser les outils d'expert |

Comme pour tout accès à Internet, ces services voient votre adresse IP.

## Ce qui reste sur votre PC

- Réglages, journal et icônes rangées : `Documents\Centre PC\<nom du PC>` (un dossier par PC). Cache jetable : `%LOCALAPPDATA%\CentrePC\Cache`. Le journal ne garde rien plus de 90 jours. Si votre dossier Documents est synchronisé (OneDrive…), ces fichiers le sont aussi, par votre service de synchronisation.
- Acceptation des conditions d'utilisation (version et date) et vos choix de la première ouverture : dans `config.json`, sur votre PC seulement.
- Démarrage avec Windows, si vous l'avez choisi : une entrée « Centre PC » dans les applications de démarrage de Windows (clé « Run » de votre session, ou tâche de démarrage pour la version Microsoft Store), retirée si vous décochez l'option.
- Tranche d'âge indiquée par Windows (« moins de 10 ans », « 10-12 ans »… ; comptes Microsoft seulement) : Centre PC la demande à Windows à chaque lancement, comme le prévoit la loi californienne sur les signaux d'âge. Elle reste en mémoire pendant que Centre PC est ouvert : elle n'est ni enregistrée ni envoyée, et ne figure dans aucun réglage, journal, rapport ou retour. Seul usage : si Windows indique moins de 13 ans, aucune recherche en ligne n'est faite pendant la session. Si Windows ne donne pas de tranche (compte local, réglage de confidentialité, Windows plus ancien), rien ne change.
- Lecture des documents pour proposer un nom (plan de rangement) : le texte est lu sur votre PC par la reconnaissance de texte de Windows ; il n'est ni enregistré ni envoyé.
- Rapports de bilan et instantanés : `Documents\Centre PC\Bilans`. Ils contiennent le nom du PC, le matériel, la liste des logiciels et des mises à jour installés : **relisez-les avant de les transmettre**.
- Captures d'écran : `Images\Captures d'écran` et presse-papiers.

La désinstallation de Centre PC ne supprime ni vos documents, ni vos rapports, ni vos captures.

## Retours d'expérience (facultatifs)

À la première ouverture (ou quand les conditions d'utilisation changent), Centre PC vous demande si vous acceptez de partager des retours anonymes : vous répondez « Oui » ou « Non merci », **rien n'est choisi d'avance, et refuser ne retire aucune fonction.** Le choix se change à tout moment dans Réglages › « Aider à améliorer Centre PC ».

Ce qui est enregistré, seulement après votre accord :

| Retour | Contenu |
|---|---|
| Erreur rencontrée par Centre PC | Type de l'erreur, étape en cours, message, noms des fonctions de Centre PC concernées |
| Catégorie corrigée à la main | Nom du logiciel et de son éditeur, catégorie choisie et catégorie proposée avant |
| Logiciel installé resté sans catégorie | Nom du logiciel et de son éditeur, une seule fois par logiciel |
| Logiciels présents | Nom du logiciel, éditeur et catégorie donnée par Centre PC, une seule fois par logiciel (pas un inventaire quotidien) |
| Groupe d'applications fait ou défait à la main | L'action, les logiciels concernés, le nom du dossier seulement s'il est courant (« Jeux », « Bureautique »), sinon « personnalisé » |
| Mot-clé ajouté à une catégorie | Le mot, seulement s'il figure dans le nom ou l'éditeur d'un logiciel installé ; la catégorie si c'est une catégorie d'origine, sinon « personnalisé » |
| Document renommé dans le plan de rangement | Fichier ou dossier, extension, type de document avant et après (liste connue : facture, billet…), nom proposé utilisé, corrigé ou ignoré, organisme et date gardés ou non, rangé ou non. **Jamais le nom** |
| Dossier créé ou ajouté à l'arborescence | Grand dossier (Documents, Images…), profondeur, noms courants seulement (les autres deviennent « autre »), pour un dossier ajouté : types de fichiers qu'il contient (extensions et nombres) |
| Raccourci clavier de l'accès rapide | Les touches choisies et s'il a fallu libérer un raccourci |

« Logiciel » veut dire ici : un programme installé dans les dossiers de programmes de Windows ou une application du Microsoft Store, sous le nom donné par son éditeur. Jamais un script, un document, un raccourci vers un site, une application web ou Android, un programme rangé dans vos dossiers personnels ni un raccourci que vous avez renommé.

Chaque retour porte aussi le jour (sans l'heure), la version de Centre PC et celle de Windows.

Un logiciel dont le nom ou l'éditeur révèle une donnée sensible (santé, religion, vie ou orientation sexuelles, engagement syndical) n'est jamais cité, ni dans un retour ni dans une recherche en ligne ; le service de réception refait cette vérification. Il en va de même pour un nom de lieu (une application « Nantes » ou « Mairie de Brest » dirait où vous vivez), vérifié avec la liste des communes de France et des villes du monde de plus de 50 000 habitants.

Ce qui n'est jamais enregistré : un prénom suivi ou précédé d'un nom de famille (vérifié avec les listes de l'Insee, complétées par des prénoms et noms du monde entier issus de Wikidata et du recensement américain, en alphabet latin et dans les autres écritures : cyrillique, grec, arabe, hébreu, écritures indiennes, chinois, japonais, coréen… ; un nom d'application, d'éditeur ou un mot-clé qui en contient un n'est pas envoyé, et dans un message d'erreur le nom devient « %NOM% » ; le service de réception refait la même vérification). Sont traités de même, même absents des listes : une initiale suivie d'un nom (« J. Dupont »), un prénom en fin de nom (« Photos de Léa ») ou au possessif (« Emma's Photos »), un nom de famille après « famille » (« Compta famille Martin »), un nom chinois de deux ou trois signes commençant par un nom de famille courant, un éditeur de deux ou trois mots qui a la forme d'un nom de personne, et un éditeur écrit dans une autre écriture que l'alphabet latin, sauf éditeur connu : son nom n'est pas envoyé, quitte à écarter par prudence le nom d'une entreprise, nom ou contenu de vos fichiers, nom d'un dossier, d'une catégorie ou d'un groupe que vous avez inventé, dossiers personnels, nom d'utilisateur, nom du PC, adresses e-mail. Dans le doute, rien n'est enregistré. Les chemins de fichiers sont retirés avant tout enregistrement ; seuls ceux de Windows et des programmes installés sont gardés. Les identifiants techniques sont retirés des messages d'erreur, sur le PC puis par le service : adresses IP et MAC, identifiant de votre compte Windows, identifiants d'appareils ou de disques ; d'une adresse de page, seul le site est gardé. Sont retirés de même les numéros et coordonnées qui désignent une personne : téléphone, adresse postale, IBAN, numéro de carte bancaire, numéro de sécurité sociale et tout autre long numéro (client, contrat…). Un nom de logiciel, d'éditeur ou un mot-clé qui en contient n'est pas envoyé.

- **Vous voyez tout** : « Voir ce qui serait envoyé » ouvre la file d'attente (`retours.json` dans `Documents\Centre PC\<nom du PC>`), telle qu'elle partirait.
- **Vous effacez tout** : « Tout effacer » vide la file. Décocher la case dans Réglages retire votre accord : la file et les identifiants sont supprimés du PC, et Centre PC demande aussitôt au service d'effacer tout ce qui avait déjà été envoyé (sans connexion, la demande est refaite au démarrage suivant, jusqu'à confirmation). Un retour jamais envoyé est oublié après 90 jours.
- **Ce qui est fait des retours** : seuls des totaux sur au moins 3 installations différentes servent à améliorer le classement et les noms proposés ; ces totaux (noms de logiciels, catégories, mots-clés) peuvent être publiés dans le catalogue public du dépôt GitHub. Les messages d'erreur ne sont jamais publiés. Aucun retour n'est vendu ni transmis à un autre tiers que l'hébergeur.
- **Pays** : les retours ne sont proposés que dans les pays dont les règles de protection des données ont été vérifiées : Union européenne et Espace économique européen (départements, régions et collectivités d'outre-mer compris), Suisse, Canada, Bermudes et îles Caïmans. Le pays est celui réglé dans Windows, lu sur le PC seulement et jamais envoyé. Ailleurs, Centre PC fonctionne normalement, sans retours ; si le pays de Windows change pour un pays non couvert, l'accord est retiré et l'effacement de ce qui avait été envoyé est demandé.
- **Envoi** : une fois par jour au plus, si vous avez accepté, par une connexion chiffrée (HTTPS) vers un service de l'auteur hébergé chez Cloudflare (`centre-pc-retours.centre-pc.workers.dev`). Ce service ne conserve pas l'adresse IP, n'accepte que les champs décrits ci-dessus et supprime les données après 90 jours. L'hébergeur garde en plus un historique technique de la base pendant 7 jours, pour la réparer en cas d'incident : un retour effacé, à votre demande ou après 90 jours, en disparaît au plus 7 jours plus tard. Les copies de la base faites par l'auteur pour la maintenance restent sur son PC, ne sont jamais publiées et sont supprimées après 7 jours au plus. Son code est public (dossier `Serveur` du dépôt). Une fois envoyés, les retours sont retirés de la file.
- **Identifiant** : un identifiant aléatoire, sans lien avec vous ni avec votre PC, renouvelé chaque mois, sert seulement à éviter les doublons et à effacer vos retours si vous le demandez. Les identifiants des trois mois précédents restent sur votre PC seulement, pour que l'effacement couvre toute la durée de conservation.

## Responsable, base légale et vos droits

- **Responsable du traitement** : Kevin Hardy, auteur de Centre PC, à titre personnel. Contact : centrepc.confidentialite@gmail.com.
- **Base légale** : votre consentement, pour la recherche en ligne comme pour les retours (règlement général sur la protection des données, article 6, et loi Informatique et Libertés, article 82, pour les informations lues sur votre PC). Vous le retirez à tout moment dans Réglages, aussi simplement que vous l'avez donné.
- **Hébergeur (sous-traitant)** : Cloudflare, Inc., pour le service des retours. Les retours sont stockés dans une base limitée à l'Union européenne. Cloudflare étant une société américaine, un éventuel accès depuis les États-Unis est encadré par le cadre de protection des données UE–États-Unis (Data Privacy Framework), auquel Cloudflare est certifiée.
- **Durée** : 90 jours pour les retours, sur le service comme dans la file du PC. Les totaux publiés dans le catalogue (noms de logiciels, catégories, mots-clés, vus sur au moins 3 installations) ne se rapportent à personne et sont gardés.
- **Pas de profilage** : aucune décision automatique vous concernant, aucune publicité, aucune vente ni cession de données.
- **Vos droits** : accès, rectification, effacement, limitation, opposition et retrait du consentement. L'auteur ne peut relier aucun retour à une personne : l'identifiant `FeedbackInstallId` du fichier `config.json` (dans `Documents\Centre PC\<nom du PC>`) est le seul moyen de retrouver les vôtres. Le plus simple est de décocher « Aider à améliorer Centre PC » : l'effacement est demandé automatiquement. Sinon, écrivez à centrepc.confidentialite@gmail.com.
- **Réclamation** : vous pouvez saisir la CNIL (cnil.fr) ou l'autorité de protection des données de votre pays.

## Contact

Si vous n'avez pas accepté les retours anonymes, aucune donnée vous concernant n'est détenue par l'auteur.

- **Données personnelles** (question, accès, effacement, opposition) : **centrepc.confidentialite@gmail.com**. Vous pouvez y indiquer votre identifiant `FeedbackInstallId` : il ne sert qu'à traiter votre demande.
- **Autres questions** : page « Issues » du dépôt GitHub du projet. Cette page est publique : n'y indiquez jamais votre identifiant.
