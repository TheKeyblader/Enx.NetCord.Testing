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
| L'avancement des tâches | [`docs/roadmap.md`](../roadmap.md) (à faire), [`docs/roadmap-done.md`](../roadmap-done.md) (fait) |

## Règles d'écriture

1. **Un fichier par domaine** (liste ci-dessous). Un sujet transverse se range dans le fichier du
   domaine qui le possède ; les autres y renvoient.
2. **Mis à jour dans la même tâche que le code**, par l'implementer du domaine, comme les
   matrices de parité. Le rapport de la tâche cite le fichier ; le `reviewer` vérifie qu'il est à
   jour. Un implementer dont le domaine a un fichier **créé** (colonne « État » ci-dessous) le
   met à jour, y compris pour une famille ou un sujet que le fichier ne couvre pas encore.
   Un fichier que l'`architect` a créé ou complété avec une ADR (`hosting.md`, avec
   l'[ADR 0010](../adr/0010-hosting-integration.md)) porte d'abord des consignes « à implémenter » :
   l'implementer de chaque lot y récrit sa section telle que le code est livré.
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

Les fichiers ont été créés par les migrations DOC-02 à DOC-04 (terminées ; roadmap, section
« DOC »), sauf `hosting.md` (créé avec l'ADR 0010), et sont tenus par les agents ci-dessous. Un fichier partagé
(`state.md`) suit la règle de coordination n° 2 d'`AGENTS.md`, comme `State/` : deux tâches
parallèles qui le touchent sont sérialisées.
Un fichier créé ne couvre pas forcément tout son domaine : la colonne « Contenu » dit ce qu'il
couvre et ce qui est marqué « à implémenter ».

| Fichier | État | Contenu | Écrit par |
| --- | --- | --- | --- |
| [`rest-pipeline.md`](rest-pipeline.md) | créé | table de routes, lecture de l'URI, résolution, étapes d'une tentative, portée (`RouteScope`, son ordre, permission d'une route), interception, en-têtes de quota, structure de `DiscordError` et de `FormErrors`, journal REST (`Recording/`, côté REST) et sa projection publique, sérialisation (écrire, lire : [ADR 0006](../adr/0006-wire-serialization.md)) et DTO des salons par famille | `rest-implementer` |
| [`rest-validation.md`](rest-validation.md) | créé | ordre des refus, deux phases, lecteurs de `FormValidation` et messages exacts (dont ceux de `DiscordError`), `BASE_TYPE_CHOICES`, `type`, `parent_id`, `10014`, tableaux d'hypothèses et d'observations (dont celles de l'[ADR 0013](../adr/0013-channel-hierarchy-and-types.md) sur l'état et la Gateway des salons, gardées dans un seul tableau). Couvre les règles communes, les salons, les salons privés, les réglages d'une guilde, les commandes d'application, les membres, les rôles, les bans, la recherche de membres, les invitations, les webhooks, les messages, leurs composants, ceux d'un modal, les réactions, les fils, les emojis et stickers, les sondages (création, routes des votants et `expire`, `520003`, hypothèses P1 à P23) et les permissions ; les autres familles s'y ajoutent au fil des tâches de code ; les refus des routes à jeton d'une interaction sont dans `interactions.md` | `rest-implementer` |
| [`state.md`](state.md) | créé | modèle et concurrence (verrou, dictionnaires, détachement, atomicité), Snowflakes, horloge, identité du bot, faits (`StateChange`), abonnement Gateway, `StateCaller` et `GuildAccess`, salons (types, traits, champs, opérations, invariants, `position`, `StateFailure`), lectures de portée, fils, salons privés, guildes, propriétaire, réglages et fonctionnalités de guilde (`GuildSettings`, `Change<T>`), rôles, membres, bans, messages, pins, réactions, lecture d'un salon par le test (`discord.Messages`), sondages (modèle, votes, fin, message de résultat, passe des échéances, seed), interactions dans l'état (entité, éphémères, réponse initiale, livraison HTTP, signal de réveil), registre des commandes d'application, application installée sans utilisateur bot, états vocaux, présences, invitations, webhooks entrants et suivis de salons d'annonces, emojis et stickers, permissions (dont ce que la Gateway dit au bot), seed, hypothèses et écarts avec les ADR 0003, 0004, 0007, 0013 et 0014, à implémenter | `rest-implementer`, `gateway-implementer`, `interactions-implementer` (chacun pour ce que sa tâche change ; tâches parallèles qui le touchent sérialisées, comme `State/`) |
| [`interactions.md`](interactions.md) | créé | requêtes (contrôles d'état, validation contre le registre, visibilité et permissions, dans un fil compris), payload unique, voies de livraison (directe, Gateway par `DispatchAsync`, HTTP signée par `PostAsync` : détail dans `hosting.md`), réponse initiale, routes à jeton et leur retenue pendant une livraison HTTP, `InteractionResult`, attentes et signal, sondage d'une réponse, installation par l'utilisateur, application installée sans utilisateur bot, salon privé sans le bot, écarts avec l'[ADR 0007](../adr/0007-interaction-model.md) | `interactions-implementer` |
| [`gateway.md`](gateway.md) | créé | connexion en mémoire, sessions, pompe des faits, filtrage, barrières, close codes, commandes de test, commandes du client identifié (op 3, 4, 8), sharding, temps, clients, `GUILD_CREATE` initiaux, traduction des faits, intents et `MESSAGE_CONTENT`, fils (`THREAD_*`, fils non vus, `THREAD_LIST_SYNC`), sondages (`MESSAGE_POLL_VOTE_ADD` et `_REMOVE`, fin d'un sondage), journal des frames et sa projection publique, fabriques et API de branchement du cœur ([ADR 0010](../adr/0010-hosting-integration.md)), journal du client, hypothèses, écarts avec l'[ADR 0009](../adr/0009-gateway-fake.md), à implémenter | `gateway-implementer` |
| [`assertions.md`](assertions.md) | créé | assertions `Should…` (`Assertions/`, [ADR 0012](../adr/0012-agnostic-assertions.md)) : motif de route, message d'échec ; assertions sur `InteractionResult` et sur les frames Gateway ; celles sur `ServiceExecutionResult` sont dans `services.md` ; messages d'un salon (amendement 12E) : lecture, attente et assertions (`discord.Messages`, `ChannelMessages`, `ChannelMessagesAssertions`), à implémenter | `rest-implementer` |
| [`services.md`](services.md) | créé | harnais `Enx.NetCord.Testing.Services` : seams de NetCord, cycle de vie, enregistrement des commandes, routage, composants et modals, client connecté, commandes texte, interaction par dispatch, assertions sur `ServiceExecutionResult`, limites | `interactions-implementer` |
| [`probe.md`](probe.md) | créé | outil de sonde : commandes, fabrique unique, configuration, contrôles avant exécution, transport REST, modèle de scénario et exécution, capture Gateway, gardes, payloads de tiers, journal et masquage, tests, résultat attendu d'un run complet par scénario, exceptions nommées et garde des mentions (amendements 15F et 15G), écarts avec l'[ADR 0015](../adr/0015-real-discord-probe-tool.md), à implémenter | `discord-prober` |
| [`hosting.md`](hosting.md) | créé | ce que décide l'[ADR 0010](../adr/0010-hosting-integration.md), tel que livré : projets et paquets, seams de NetCord.Hosting vérifiés, hypothèses, signature Ed25519, package `Enx.NetCord.Testing.Hosting` (`AddFakeDiscord`, recopie dans les options, garde du transport, cycle de vie), voie HTTP des interactions (fin de la réponse, retenue des routes à jeton pendant la livraison), samples, parité, limites et pistes | `interactions-implementer` (l'API de branchement du cœur, du `gateway-implementer`, se décrit dans `gateway.md`) |

`DiscordError` est partagé entre deux fichiers : sa structure (fabriques, `FromStateFailure`,
`FormErrors`) est dans [`rest-pipeline.md`](rest-pipeline.md#discorderror), ses messages exacts dans
[`rest-validation.md`](rest-validation.md).

L'`architect` n'est **jamais** appelé pour tenir ce dossier à jour après du code ou une sonde :
c'est l'implementer du domaine, dans sa tâche de code. Il n'y écrit que pour les consignes
« à implémenter » qu'une **ADR nouvelle** (ou un amendement) rend nécessaires ; c'est ainsi qu'il
a créé `hosting.md`, avec l'ADR 0010.

## Qui écrit quoi, en résumé

| Document | Nature | Change quand | Écrit par |
| --- | --- | --- | --- |
| ADR (`docs/adr/`) | décision, figée une fois acceptée | jamais, sauf « Statut » et « Remplacée par » ; nouvelle décision = nouvelle ADR ou amendement | `architect` |
| `docs/technical/` | comment c'est fait et ce qui est prévu | à chaque tâche qui change le domaine, dont l'alignement sur une observation du vrai Discord | implementer du domaine (l'`architect` seulement avec une ADR nouvelle) |
| Skills (`.opencode/skills/`) | recette pour ajouter quelque chose | quand une convention nouvelle apparaît | implementer de la famille |
| `docs/architecture.md` | vue d'ensemble, renvois | quand une couche apparaît ou change de rôle | `architect` |
| `docs/parity/` | statuts de parité | à chaque comportement ajouté ou modifié | implementers, `parity-auditor` |
| `docs/user-review.md` | points à trancher, observations du vrai Discord | à chaque point ou réponse | orchestrateur |
