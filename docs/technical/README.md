# Documentation technique — conception interne

> Règles fixées par l'[ADR 0016](../adr/0016-documentation-governance.md) (décision de
> l'utilisateur UR-075).

Ce dossier décrit **comment le fake est fait**, tel qu'il est livré, et ce qui est prévu pour les
tâches en cours. C'est une documentation **vivante** : elle suit le code, commit après commit.
Les ADR disent **pourquoi** une décision a été prise, et ne bougent plus une fois acceptées.

## Ce qui va ici

- Le modèle interne : types, entités, index, verrous, faits publiés (`StateChange`…).
- Les signatures internes utiles au lecteur (méthodes d'état, validateurs, helpers), citées par
  type, méthode et fichier.
- L'ordre de validation d'une route ou d'une famille de routes, et les messages d'erreur exacts
  (code JSON, code de l'arbre `errors`, texte).
- Les tableaux d'hypothèses et d'observations : une ligne par point, son statut (hypothèse,
  observé, démenti) et le renvoi au point `UR-NNN` de [`user-review.md`](../user-review.md), sans
  recopier sa « Réponse ».
- Ce qui est prévu mais pas encore livré, marqué « à implémenter (ID de tâche) », avec les
  consignes pour la tâche en cours.

## Ce qui ne va pas ici

| Contenu | Où |
| --- | --- |
| Une décision, ses options et sa justification | une ADR de [`docs/adr/`](../adr/) (figée une fois acceptée) |
| L'API publique proposée | l'ADR qui la décide ; l'API livrée se lit dans le code et ses XML docs |
| La recette pour ajouter un endpoint, un event, une interaction | la skill de la famille (`.opencode/skills/**`), qui renvoie ici au lieu de recopier |
| La vue d'ensemble des couches | [`docs/architecture.md`](../architecture.md), qui renvoie aux ADR et ici |
| Le statut de parité d'une route, d'un event, d'une erreur | [`docs/parity/`](../parity/README.md) |
| Une observation du vrai Discord, une décision à revoir | [`docs/user-review.md`](../user-review.md) |
| L'avancement des tâches | [`docs/roadmap.md`](../roadmap.md) |

## Règles d'écriture

1. **Un fichier par domaine** (liste ci-dessous). Un sujet transverse se range dans le fichier du
   domaine qui le possède ; les autres y renvoient.
2. **Mis à jour dans la même tâche que le code**, par l'implementer du domaine, comme les
   matrices de parité. Le rapport de la tâche cite le fichier ; le `reviewer` vérifie qu'il est à
   jour. **Transition** : tant que le fichier du domaine n'existe pas (migrations DOC-02 à
   DOC-04), l'implementer ne le crée pas ; son rapport porte « fichier technique pas encore créé
   (DOC-0N) » et met ce qu'il faudrait y reporter dans « Tâches à créer ». Le `reviewer` ne
   compte alors pas de `[MAJOR]`.
3. **On cite des types, des méthodes et des fichiers, jamais des numéros de ligne** : ils
   périment au commit suivant.
4. **On renvoie à l'ADR pour le « pourquoi »**, sans la recopier ni la résumer longuement.
5. **Pas d'historique** : on réécrit en place. Ni « révision », ni « avant / après », ni
   « telle que livrée par … » : git garde l'histoire.
6. Un écart entre le code et une ADR qui **ne change pas la décision** se décrit ici. S'il change
   la décision, l'implementer le signale dans « Tâches à créer » pour l'`architect`, qui écrit une
   nouvelle ADR ou un amendement court.
7. Pas de sortie d'outil recopiée en bloc (journal de sonde, sortie de `plan`) : on en retient le
   résultat et on renvoie au point UR.

## Fichiers et responsables

Les fichiers sont créés par les migrations DOC-02 à DOC-04 (roadmap, section « DOC »), puis
tenus par les agents ci-dessous. Un fichier partagé (`state.md`) suit la règle de coordination
n° 2 d'`AGENTS.md`, comme `State/` : deux tâches parallèles qui le touchent sont sérialisées.

| Fichier | Contenu | Écrit par |
| --- | --- | --- |
| `state.md` | `FakeDiscordState`, entités, verrou, `StateChange`, `GuildAccess`, `StateCaller`, Snowflakes, horloge, seed | `rest-implementer`, `gateway-implementer`, `interactions-implementer` (chacun pour ce que sa tâche change ; tâches parallèles qui le touchent sérialisées, comme `State/`) |
| `rest-pipeline.md` | `FakeRestRequestHandler`, table de routes, étapes du pipeline, portée (`RouteScope`), interception, quotas ; sérialisation (`Serialization/`, [ADR 0006](../adr/0006-wire-serialization.md)) ; journal REST (`Recording/`, côté REST) | `rest-implementer` |
| `rest-validation.md` | validateurs, ordre de validation par route, arbre `errors`, messages exacts, tableaux d'hypothèses et d'observations | `rest-implementer` |
| `assertions.md` | assertions `Should…` (`Assertions/`, [ADR 0012](../adr/0012-agnostic-assertions.md)) : motif de route, message d'échec | `rest-implementer` |
| `gateway.md` | connexion en mémoire, sessions, pompe des faits, filtrage, barrières, commandes de test ; journal des frames (`Recording/`, côté Gateway) | `gateway-implementer` |
| `interactions.md` | requêtes, payload, voies de livraison, callbacks, règles d'état, `InteractionResult` | `interactions-implementer` |
| `services.md` | harnais `Enx.NetCord.Testing.Services` | `interactions-implementer` |
| `hosting.md` | `Enx.NetCord.Testing.Hosting`, signature des interactions HTTP | `interactions-implementer` |
| `probe.md` | modèle interne de l'outil de sonde, capture Gateway, gardes | `discord-prober` |

L'`architect` peut écrire dans tout `docs/technical/**` : migrations DOC-02 à DOC-04, et
consignes « à implémenter » quand une ADR nouvelle les rend nécessaires.

## Qui écrit quoi, en résumé

| Document | Nature | Change quand | Écrit par |
| --- | --- | --- | --- |
| ADR (`docs/adr/`) | décision, figée une fois acceptée | jamais, sauf « Statut » et « Remplacée par » ; nouvelle décision = nouvelle ADR ou amendement | `architect` |
| `docs/technical/` | comment c'est fait et ce qui est prévu | à chaque tâche qui change le domaine | implementer du domaine, `architect` |
| Skills (`.opencode/skills/`) | recette pour ajouter quelque chose | quand une convention nouvelle apparaît | implementer de la famille |
| `docs/architecture.md` | vue d'ensemble, renvois | quand une couche apparaît ou change de rôle | `architect` |
| `docs/parity/` | statuts de parité | à chaque comportement ajouté ou modifié | implementers, `parity-auditor` |
| `docs/user-review.md` | points à trancher, observations du vrai Discord | à chaque point ou réponse | orchestrateur |
