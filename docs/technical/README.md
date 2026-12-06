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
   jour. Un implementer dont le domaine a un fichier **créé** (colonne « État » ci-dessous) le
   met à jour, y compris pour une famille ou un sujet que le fichier ne couvre pas encore.
   **Transition**, pour les seuls fichiers **à créer** (DOC-04) : l'implementer ne le crée pas ;
   son rapport porte « fichier technique pas encore créé (DOC-04) » et met ce qu'il faudrait y
   reporter dans « Tâches à créer ». Le `reviewer` ne compte alors pas de `[MAJOR]`.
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
8. **Une observation du vrai Discord** (sonde, test manuel) est reportée ici par l'implementer de
   la tâche qui aligne le fake ou ses tests sur elle (y compris une confirmation sans changement
   de code : passage 🟡 → ✅, test qui cite UR-NNN), dans cette même tâche : ni l'`architect`, ni
   le `parity-auditor`.

## Fichiers et responsables

Les fichiers sont créés par les migrations DOC-02 à DOC-04 (roadmap, section « DOC »), puis
tenus par les agents ci-dessous. Un fichier partagé (`state.md`) suit la règle de coordination
n° 2 d'`AGENTS.md`, comme `State/` : deux tâches parallèles qui le touchent sont sérialisées.
Un fichier créé ne couvre pas encore tout son domaine : la colonne « Contenu » dit ce qu'il
couvre aujourd'hui et ce qui le rejoindra.

| Fichier | État | Contenu | Écrit par |
| --- | --- | --- | --- |
| [`rest-pipeline.md`](rest-pipeline.md) | créé (DOC-02) | table de routes, lecture de l'URI, résolution, étapes d'une tentative, portée (`RouteScope`), interception, en-têtes de quota, structure de `DiscordError` et de `FormErrors`, journal REST (`Recording/`, côté REST) et sa projection publique, sérialisation des salons (DTO par famille) ; à venir avec DOC-04 : règles générales de l'[ADR 0006](../adr/0006-wire-serialization.md) | `rest-implementer` |
| [`rest-validation.md`](rest-validation.md) | créé (DOC-02) | ordre des refus, deux phases, lecteurs de `FormValidation` et messages exacts (dont ceux de `DiscordError`), `BASE_TYPE_CHOICES`, `type`, `parent_id`, `10014`, tableaux d'hypothèses et d'observations (dont celles de l'[ADR 0013](../adr/0013-channel-hierarchy-and-types.md) sur l'état et la Gateway des salons, gardées dans un seul tableau). Couvre aujourd'hui les salons et les règles communes ; les autres familles s'y ajoutent au fil des tâches de code | `rest-implementer` |
| [`state.md`](state.md) | créé (DOC-02) | aujourd'hui les salons de guilde : types, traits, champs, opérations et ordre de refus, invariants, `position`, `StateFailure`, faits, lectures de portée, seed des salons ; verrou, `StateChange`, `GuildAccess`, `StateCaller`, Snowflakes, horloge, messages, interactions, salons privés : DOC-04 | `rest-implementer`, `gateway-implementer`, `interactions-implementer` (chacun pour ce que sa tâche change ; tâches parallèles qui le touchent sérialisées, comme `State/`) |
| [`probe.md`](probe.md) | créé (DOC-03) | outil de sonde : commandes, fabrique unique, configuration, contrôles avant exécution, transport REST, modèle de scénario et exécution, capture Gateway, gardes, payloads de tiers, journal et masquage, tests, écarts avec l'[ADR 0015](../adr/0015-real-discord-probe-tool.md), à implémenter | `discord-prober` |
| `assertions.md` | à créer (DOC-04) | assertions `Should…` (`Assertions/`, [ADR 0012](../adr/0012-agnostic-assertions.md)) : motif de route, message d'échec | `rest-implementer` |
| `gateway.md` | à créer (DOC-04) | connexion en mémoire, sessions, pompe des faits, filtrage, barrières, commandes de test ; journal des frames (`Recording/`, côté Gateway) | `gateway-implementer` |
| `interactions.md` | à créer (DOC-04) | requêtes, payload, voies de livraison, callbacks, règles d'état, `InteractionResult` | `interactions-implementer` |
| `services.md` | à créer (DOC-04) | harnais `Enx.NetCord.Testing.Services` | `interactions-implementer` |
| `hosting.md` | à créer (DOC-04) | `Enx.NetCord.Testing.Hosting`, signature des interactions HTTP | `interactions-implementer` |

`DiscordError` est partagé entre deux fichiers : sa structure (fabriques, `FromStateFailure`,
`FormErrors`) est dans [`rest-pipeline.md`](rest-pipeline.md#discorderror), ses messages exacts dans
[`rest-validation.md`](rest-validation.md).

L'`architect` n'est **jamais** appelé pour tenir ce dossier à jour après du code ou une sonde :
c'est l'implementer du domaine, dans sa tâche de code. Il n'y écrit que pour les migrations
DOC-0N et pour les consignes « à implémenter » qu'une **ADR nouvelle** (ou un amendement) rend
nécessaires.

## Qui écrit quoi, en résumé

| Document | Nature | Change quand | Écrit par |
| --- | --- | --- | --- |
| ADR (`docs/adr/`) | décision, figée une fois acceptée | jamais, sauf « Statut » et « Remplacée par » ; nouvelle décision = nouvelle ADR ou amendement | `architect` |
| `docs/technical/` | comment c'est fait et ce qui est prévu | à chaque tâche qui change le domaine, dont l'alignement sur une observation du vrai Discord | implementer du domaine (l'`architect` seulement avec une ADR nouvelle ou une migration) |
| Skills (`.opencode/skills/`) | recette pour ajouter quelque chose | quand une convention nouvelle apparaît | implementer de la famille |
| `docs/architecture.md` | vue d'ensemble, renvois | quand une couche apparaît ou change de rôle | `architect` |
| `docs/parity/` | statuts de parité | à chaque comportement ajouté ou modifié | implementers, `parity-auditor` |
| `docs/user-review.md` | points à trancher, observations du vrai Discord | à chaque point ou réponse | orchestrateur |
