# 0016 — Gouvernance de la documentation : ADR figées, dossier technique

- **Statut** : Acceptée
- **Date** : 2026-12-06
- **Auteur** : orchestrateur, via DOC-01 ; décision de l'utilisateur (UR-075)
- **Tâches liées** : DOC-01 ; à suivre : DOC-02, DOC-03, DOC-04, M1-ADR-05H (redéfinie)

## Contexte

En dix jours, `docs/adr/` a reçu 54 commits pour 11 800 lignes : l'ADR 0015 fait 2 210 lignes,
l'amendement 05C de l'ADR 0005 environ 1 300. Les ADR servaient à la fois de :

- spécification d'implémentation (signatures internes, numéros de ligne, messages exacts,
  consignes numérotées pour l'implementer) ;
- journal des sondes (tableaux d'hypothèses dont le statut change à chaque exécution :
  révisions M1-ADR-05F et 05G) ;
- description du code livré (amendement 15C « telle que MP-03 l'a livrée », puis MP-ADR-15D ;
  errata M1-ADR-05D).

Les amendements s'empilaient sans format défini, chacun était résumé aussi dans
`architecture.md` et les skills, et une revue demandait deux ou trois passages pour des NIT de
documentation.

## Options

### Option A — Statu quo

Aucun coût immédiat. Les ADR continuent de grossir et de changer à chaque tâche : la décision
s'y perd, et chaque changement de code demande une révision d'ADR et sa revue.

### Option B — ADR figées et dossier technique vivant

L'ADR ne porte que la décision ; le « comment » va dans `docs/technical/<domaine>.md`, tenu par
l'implementer dans la même tâche que le code. Coût : une migration du détail déjà écrit.

### Option C — Tout le détail dans les skills

Pas de nouveau dossier, mais les skills sont des recettes chargées dans le contexte des agents :
y verser la conception interne les alourdit, et mélange « comment ajouter » et « comment c'est ».

## Décision

**Option B.**

1. Une ADR acceptée est **figée** : seuls « Statut » et « Remplacée par » changent. Une décision
   nouvelle passe par une nouvelle ADR (qui remplace) ou par un amendement court, qui ne porte que
   la décision. Jamais de mise à jour pour décrire le code livré.
2. Une ADR tient en ~300 lignes, un amendement en ~80 ; ni signatures internes, ni numéros de
   ligne, ni sorties d'outils, ni consignes d'implémentation, ni statuts d'hypothèses
   ([modèle](0000-template.md)).
3. Ce détail va dans [`docs/technical/`](../technical/README.md), un fichier par domaine, réécrit
   en place, sans historique. Un écart code ↔ ADR qui ne change pas la décision s'y note.
4. Hypothèses et observations vont dans `user-review.md`, les matrices de parité et
   `docs/technical/`.
5. `architecture.md` donne la vue d'ensemble et renvoie aux ADR ; un amendement s'y résume en une
   ou deux lignes au plus. Les skills renvoient à `docs/technical/` au lieu de recopier.
6. Un lot de documentation seule est relu en un passage ; ses MINOR et NIT sont corrigés par
   l'auteur sans nouvelle revue. Ce régime ne vaut pas pour un lot qui touche aux permissions
   des agents, à la liste blanche shell ou aux règles de sûreté de la sonde.

## API publique proposée

Aucune.

## Conséquences

- Positives : décisions lisibles et stables ; le détail vit à côté du code et change avec lui ;
  moins de passages de revue.
- Négatives : une migration à faire ; jusqu'à elle, les ADR existantes gardent leur détail.
- `AGENTS.md`, le modèle d'ADR, les prompts et permissions des agents et `/adr` sont mis à jour
  par DOC-01.
- DOC-02 (ADR 0005 et 0013), DOC-03 (ADR 0015) et DOC-04 (autres ADR, `architecture.md`)
  migrent le détail existant vers `docs/technical/`, seule exception à la règle 1 : retirer d'une
  ADR acceptée ce qui n'est pas une décision.
- M1-ADR-05H est redéfinie : les sondes du 2026-12-06 vont dans `docs/technical/` ; seule la règle
  générale d'UR-074 donne un amendement court de l'ADR 0005.
- Suite à créer : DOC-05, alléger les skills en remplaçant le détail recopié par des renvois à
  `docs/technical/`.
- Aucun impact sur les matrices de parité.
