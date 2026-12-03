# 0007 — Modèle d'interaction : requêtes, exécution, capture et cycle de vie

- **Statut** : Acceptée
- **Date** : 2026-11-27
- **Auteur** : agent `architect`
- **Tâches liées** : M2-ADR-07, M2-01 à M2-07, M2-ADR-08, M3-ADR-09, M3-08, M5-ADR-10, M5-02 ;
  amendement 07B : M2-ADR-07B, M2-02, M2-03, M2-05, M3-03, M4-REST-01, M5-02 ; à ajouter à la
  roadmap : M2-16, M2-17, PAR-ERR-06, PAR-GW-04 ; amendement 07C : M2-ADR-07C, M2-17, M2-03 ; à
  ajouter à la roadmap : M2-18
- **Amendements** :
  - [07B — Éphémères et refus de réponse dans l'état](#amendement-07b--éphémères-et-refus-de-réponse-dans-létat)
    (**Accepté**, 2026-12-02)
  - [07C — Moment du réveil des attentes](#amendement-07c--moment-du-réveil-des-attentes)
    (**Accepté**, 2026-12-03)

## Contexte

Un test doit pouvoir dire « Alice lance `/greet user:bob` dans #general », exécuter le code du
bot et lire ce que Discord aurait affiché : la réponse, son édition après un `defer`, un
followup, un modal. Trois chemins mènent une interaction au bot (appel direct, Gateway, HTTP
signé) et deux ramènent sa réponse (REST, ou corps de la réponse HTTP). Sans modèle commun,
chaque chemin aurait sa propre capture et ses propres règles (`40060`, 15 minutes).

Seams **publics** vérifiés dans `netcord`, tag `1.0.0-beta.30` = `main` @ `bb5f4e13` :

- `public static Interaction CreateFromJson(JsonModels.JsonInteraction jsonModel, Guild? guild, InteractionResponseDelegate sendResponseAsync, RestClient client)`
  (`NetCord/Interaction.cs`). `InteractionResponseDelegate` n'est **pas** un type public : c'est
  un alias `global using` de
  `Func<IInteraction, InteractionCallbackProperties, bool, RestRequestProperties?, CancellationToken, Task<InteractionCallbackResponse?>>`
  (`NetCord/IInteraction.cs:1`). Le fake fournit donc un `Func<…>`.
- Le constructeur déréférence sans garde `Channel!`, `Entitlements`, `GuildUser!` si `guild_id`
  est présent et `User!` sinon ; `AuthorizingIntegrationOwners!` et `UserLocale!` à la lecture ;
  `Message!` pour un composant (`NetCord/{Interaction,MessageComponentInteraction}.cs`).
  Un payload minimal à la shardix fait donc lever NetCord avant le code du bot.
- La surcharge Gateway `CreateFromJson(JsonInteraction, IGatewayClientCache, RestClient)` prend la
  guilde dans le cache et répond par `client.SendInteractionResponseAsync(interaction.Id, interaction.Token, …)`.
  `GatewayClient.cs:1404` l'appelle pour `INTERACTION_CREATE`. `HandleMessageReceived` est
  `async void` (`NetCord/Gateway/WebSocketClient.cs:375`) : la lecture d'une frame ne prouve pas
  que le handler du bot a fini.
- REST (`NetCord/Rest/RestClient.Interactions.ReceivingAndResponding.cs`) :
  `POST /interactions/{id}/{token}/callback` avec la query `?with_response=True` si demandée ;
  réponse originale et followups sur `/webhooks/{applicationId}/{interactionToken}…`.
  `InteractionCallbackProperties.Serialize()` est public et produit du JSON ou du multipart
  (`NetCord/Rest/InteractionCallback.cs`).
- HTTP (`Hosting/NetCord.Hosting.AspNetCore/{IHttpInteractionParser,IHttpInteractionProcessor}.cs`) :
  le delegate de `HttpInteractionParser` (l. 22-29) **écrit le callback dans le corps de la
  réponse HTTP**, la termine et renvoie `null` même si `withResponse` est vrai ; aucun
  `POST …/callback` ne part. Un second appel fixe `Response.ContentType` sur une réponse déjà
  commencée : ASP.NET Core lève `InvalidOperationException`. `HttpInteractionProcessor` répond
  lui-même `Pong` à un `PingInteraction`, passe `guild: null` et attend les handlers, dont
  `HttpEventHandlerInvoker` journalise les exceptions sans les propager.
- Modèles de lecture constructibles : `RestMessage(JsonMessage, RestClient)`
  (`NetCord/Rest/RestMessage.cs`), `ApplicationCommandOptionChoice(JsonApplicationCommandOptionChoice)`
  (`NetCord/Rest/ApplicationCommandOptionChoice.cs`),
  `Guild(JsonGuild, ulong clientId, RestClient, IDictionaryProvider)` (`NetCord/Gateway/Guild.cs`).
- Services : `SlashCommandContext(SlashCommandInteraction, GatewayClient)` et
  `HttpSlashCommandContext(SlashCommandInteraction, RestClient)`
  (`NetCord.Services/ApplicationCommands/ApplicationCommandContexts.cs`).
  `IdApplicationCommandServiceStorage` retrouve une commande par `data.id`
  (`NetCord.Services/ApplicationCommands/IApplicationCommandServiceStorage.cs:44`).

Discord, `discord-api-docs` @ `62ab2d50` et `discord-api-spec` @ `65423001` :

- `developers/interactions/receiving-and-responding.mdx` : structure de l'interaction (l. 20-51),
  matrice des types de callback (l. 266-282), réponse par REST d'un bot HTTP (l. 334), jeton
  valable 15 minutes et réponse initiale sous 3 secondes, sinon « the token will be
  invalidated » (l. 351, 432), réponse inline en HTTP (l. 354-376), `with_response`
  (l. 443-452), premier followup après un `defer` (l. 479).
- `specs/openapi.json` : `create_interaction_response` et les opérations
  `/webhooks/{webhook_id}/{webhook_token}…` ont `security: [{}, {BotToken}]`. Réponse originale
  et followups **partagent les templates des webhooks** : il n'existe pas de route
  `/webhooks/{application_id}/{interaction_token}`.
- `developers/topics/opcodes-and-status-codes.mdx` liste `10008`, `10015`, `10062`, `40060` et
  `50027`, mais **aucune page épinglée ne relie ces codes à un endpoint ni à un statut HTTP**.
  La table des règles dit, ligne par ligne, d'où vient chaque association.
- `fauxcord` @ `70563d51` en corrobore trois : interaction ou jeton inconnu ⇒ 404 `10062` et
  second callback ⇒ 400 `40060` (`src/routes/interactions.ts:40-53`,
  `src/services/interactions.ts:233-237`) ; `@original` absent ⇒ 404 `10008`
  (`src/routes/webhooks.ts:445-461`). Il ne modélise ni les 3 secondes, ni les 15 minutes, ni
  `50027` ; il accepte un followup avant la réponse initiale et répond 404 `10015` à tout
  jeton inconnu (`webhooks.ts:353-361`, `webhooks.test.ts:87,114`).

Ergonomie de référence, `shardix` @ `e6851f10`, `packages/testing/src/index.ts` :
`mockInteraction({ command: 'ping' })` puis `executeInteraction(payload)` renvoie la réponse.
Deux appels lisibles, mais un payload inventé (`mock_guild_123`) et aucune suite possible.

## Options

### Option A — Enregistreur dans le delegate (façon shardix)

Construire le `JsonInteraction` à la main et passer un delegate qui range
l'`InteractionCallbackProperties` reçu dans le résultat. Rien à stocker. Mais seule la réponse
initiale passe par le delegate : `ModifyResponseAsync` et `SendFollowupMessageAsync` partent en
REST et exigeraient un second mécanisme. Les règles seraient écrites deux fois, et rien ne
prouverait que le payload est celui que Discord envoie.

### Option B — L'interaction est une ressource de l'état ; la capture est côté serveur

Matérialiser l'interaction dans `FakeDiscordState`, produire **un** payload en octets pour les
trois voies et capturer les réponses là où Discord les reçoit : la route de callback, les
routes à jeton, et le corps inline en HTTP. Le résultat est une lecture de l'état. Coût : la
voie directe dépend des handlers REST d'interaction, et chaque interaction paie une
sérialisation suivie d'une lecture par NetCord.

### Option C — Tout faire passer par la Gateway ou HTTP

Fidèle au transport, sans voie directe. M2 dépendrait de M3 et de M5, un test de module
exigerait un client connecté, et l'objectif n° 1 de `vision.md` arriverait en dernier.

## Décision

**Option B.** Les sept décisions ci-dessous en découlent.

### 1. Requêtes : décrire le geste de l'utilisateur

`discord.Interactions` crée des **requêtes** liées à ce fake. Le contexte obligatoire est
positionnel, toujours dans le même ordre : l'**action** (nom de commande ou `custom_id`),
l'**utilisateur**, le **lieu ou la cible** (salon, message, utilisateur visé), puis les valeurs
choisies. Seul le facultatif est fluent. Utilisateur, salon et message sont des IDs du seed ou
de réponses REST : pas d'objet NetCord à fournir.

- Le salon donne le contexte : salon de guilde ⇒ `guild_id`, `guild`, `member` ; DM ⇒ `user`.
  Pour un composant ou une commande de message, le salon vient du message visé.
- `SlashCommand("config roles add", …)` : un à trois segments séparés par une espace désignent
  commande, groupe et sous-commande. Un nom de commande Discord ne contient pas d'espace.
- Une méthode par type d'option (`WithString`, `WithInteger`, `WithUser`…) plutôt qu'un
  `WithOption(name, value)` surchargé : `ulong` désigne aussi bien un utilisateur, un rôle ou
  un salon, et le littéral `3` serait ambigu entre `long`, `double` et `ulong`.
- L'autocomplétion est une commande en cours de saisie : `SlashCommand(…).WithString(…).Autocomplete("query", "har")`.
- `ModalSubmit(opened)` reprend utilisateur, salon, `custom_id`, message source et disposition
  des champs du modal affiché ; `ModalSubmit(customId, user, channel)` sert à tester un
  handler isolé et enveloppe chaque champ dans un `Label` (l'`ActionRow` de modal est
  déprécié, `developers/components/reference.mdx:98`).

**Validation.** Un appel fluent ne vérifie que ses arguments (`ArgumentException`). Tout ce
qui dépend de l'état est vérifié à l'exécution, sous le verrou, avant tout commit : références
absentes, utilisateur non membre de la guilde, message sans ce `custom_id`, message éphémère
visé par un autre utilisateur que son destinataire, composant désactivé ou d'un autre type,
valeur hors des options du menu, option en double, sous-commande incohérente. Ces fautes sont celles du test : `InvalidOperationException` locale, jamais une
erreur Discord, comme pour le seed de l'[ADR 0004](0004-fake-discord-public-api.md).

> **Amendement 04B de l'[ADR 0004](0004-fake-discord-public-api.md#amendement-04b--adhésion-du-bot-aux-guildes-seedées), § 4
> (accepté, 2026-11-28).** Un contrôle d'état s'ajoute : un salon d'une guilde dont le bot n'est
> pas membre lève `InvalidOperationException`. Les interactions d'une application installée par
> l'utilisateur, ou sans utilisateur bot, relèvent d'une tâche dédiée (`M2-13`, proposée).

Pour une commande, la validation suit le registre de l'application, livré par M2-07 et appliqué
par M2-11. Les commandes **visibles** sont celles de la guilde du salon et les commandes
globales ; en DM, les globales seules. À nom et type égaux, la commande de guilde prime.

| Commandes visibles | Nom demandé | Effet |
| --- | --- | --- |
| au moins une | connu | `data.id` et `data.type` de la commande ; options inconnues, types incohérents, options requises manquantes, choix et bornes ⇒ `InvalidOperationException` |
| au moins une | inconnu | `InvalidOperationException` listant les noms visibles : Discord n'enverrait pas cette interaction |
| aucune | — | commande *ad hoc* : validation structurelle seule ; `data.id` alloué au premier usage, puis **stable par (nom, type)** dans ce fake |

L'ID stable permet à un service NetCord qui indexe par `data.id` de retrouver une commande
*ad hoc* d'une exécution à l'autre. Le harnais de M2-ADR-08 enregistre les commandes : il
obtient la validation complète sans option. Une autocomplétion n'exige pas les options
requises (`application-commands.mdx:1085`).

**Rejeté :** un builder par objet JSON (le test réécrirait le protocole) ; un mode
strict/lenient dans `FakeDiscordOptions` (une option de plus pour un cas que l'état distingue
déjà) ; des composants *ad hoc* sans message (NetCord exige `message`, et envoyer le message
par REST tient en une ligne).

### 2. Un seul payload, lu par NetCord

À l'exécution, une mutation d'état crée l'interaction, puis le fake projette hors verrou un DTO
interne `InteractionCreate` et le sérialise avec `FakeDiscordJsonContext`
([ADR 0006](0006-wire-serialization.md)). **Ces octets sont les mêmes pour les trois voies.**
La voie directe les relit avec le `JsonTypeInfo<JsonInteraction>` de `Discord.SerializerOptions`,
comme le prévoit l'ADR 0006, puis appelle `Interaction.CreateFromJson`. Construire le
`JsonInteraction` par ses setters est rejeté : deux projections à garder alignées, et la voie
directe ne prouverait plus la forme JSON.

Tous les champs viennent de l'état, aucun n'est inventé par la requête :

| Champ | Valeur |
| --- | --- |
| `id`, `token` | ID alloué selon l'[ADR 0003](0003-state-model-and-concurrency.md) ; jeton déterministe, unique dans ce fake, limité à `[A-Za-z0-9._-]`. Le fake le retrouve par un index, sans jamais le décoder. |
| `application_id`, `version` | identité du fake ; `1` |
| `guild_id`, `guild`, `guild_locale` | guilde du salon : `id`, `features`, `locale` |
| `channel`, `channel_id` | salon partiel, toujours présent |
| `member` ou `user` | membre avec `user` et `permissions` en guilde ; `user` en DM |
| `app_permissions`, `member.permissions` | la fonction de calcul des permissions de l'état, unique : rôles en M2, overwrites avec M4-REST-05 ; valeurs de DM selon `receiving-and-responding.mdx:49` |
| `locale` | `WithLocale`, sinon `en-US` |
| `entitlements` | `[]` jusqu'à M4-REST-09, toujours présent |
| `authorizing_integration_owners`, `context` | `{"0": guild_id}` et `0` en guilde ; `{"0": "0"}` et `1` en DM avec le bot (`receiving-and-responding.mdx:85-90`) |
| `attachment_size_limit` | constante interne du fake |
| `data.resolved` | utilisateurs, membres, rôles, salons, messages et pièces jointes cités par les options, la cible ou les valeurs d'un menu |
| `message` | message de l'état portant le composant, éphémère compris |

**Journal.** `interaction_token` et `webhook_token` sont des paramètres de route masqués
(ADR 0004 et [0005](0005-rest-routing-and-pipeline.md)). Le jeton n'apparaît pas dans
`InteractionResult` : le bot le lit sur `interaction.Token`. Le pipeline rattache une requête
REST à son interaction au moment de l'enregistrer (étape 6 de l'ADR 0005) : sur la route de
callback, par le paramètre `interaction_id`, même si le jeton n'est pas le bon ; sur les routes
`/webhooks/{webhook_id}/{webhook_token}…`, par le jeton, cherché dans l'index. Un jeton
inconnu ne rattache rien. Ce rattachement ne dépend pas du handler : une tentative refusée à
la validation, ou interceptée, est rattachée elle aussi.

### 3. Trois voies, une capture

| Voie | Livraison | Réponse initiale | Jalon |
| --- | --- | --- | --- |
| Directe, transport `Gateway` | `CreateFromJson` puis le handler du test | delegate ⇒ `client.SendInteractionResponseAsync` ⇒ pipeline REST | M2 |
| Directe, transport `Http` | idem, `guild: null` | delegate ⇒ `callback.Serialize()` ⇒ entrée inline ; renvoie `null` | M2 |
| Gateway | dispatch `INTERACTION_CREATE` à un `GatewayClient` connecté | REST, par NetCord | M3-08 |
| HTTP signée | POST des octets, signé, vers l'endpoint du bot | corps de la réponse HTTP ⇒ entrée inline | M5-02 |

Les deux transports de la voie directe reproduisent ce que NetCord construit pour un bot
Gateway (guilde du cache, réponse REST) et pour un bot HTTP (pas de guilde, réponse inline).
Un module écrit pour HTTP qui lirait `interaction.Guild` passerait sinon ses tests et
échouerait en production. Le transport `Http` suit `HttpInteractionParser` sur trois points :

- `SendResponseAsync` renvoie `null`, même avec `withResponse`, et **ne lève jamais de
  `RestException`** : Discord n'informe pas un bot HTTP du sort de sa réponse inline. Une
  réponse refusée (délai, type, contenu) n'apparaît que dans `RejectedCallbacks`.
- Un second `SendResponseAsync` sur la même interaction lève `InvalidOperationException`,
  comme ASP.NET Core quand la réponse HTTP a commencé. Rien n'atteint Discord : ce n'est pas
  une tentative refusée, et l'exception locale est le signal.
- Répondre par `client.SendInteractionResponseAsync` reste possible : c'est l'entrée REST,
  avec ses `RestException`. En HTTP réel, Discord demande alors un 202 sans corps
  (`receiving-and-responding.mdx:334`) et NetCord.Hosting laisse un 200 sans corps : M5-02
  lit tout corps vide comme une absence de réponse inline, quel que soit le statut.

Seule différence voulue : la voie directe **propage** l'exception du handler dans les deux
transports, alors que NetCord.Hosting la journalise.

La capture ne connaît pas la voie. Un composant interne unique traite la réponse initiale, avec
deux entrées qui convergent vers **la même mutation d'état** :

- le handler de `POST /interactions/{interaction_id}/{interaction_token}/callback`, à l'étape 4
  du pipeline de l'ADR 0005 (anonyme admis) ;
- l'entrée inline `(interactionId, contentType, octets)`, qui applique le même validateur et le
  même lecteur JSON ou multipart. Elle ne connaît ni authentification ni interception et
  n'écrit pas dans `Recorded.Requests` : aucune requête REST n'a eu lieu.

Suites et réponse originale passent toujours par REST, quelle que soit la voie. Les sept
clés `…/webhooks/{webhook_id}/{webhook_token}…` gardent **un handler par clé** : si `webhook_id`
est l'ID de l'application, le jeton est un jeton d'interaction ; sinon c'est un webhook
(M4-REST-02). Les IDs étant uniques dans un fake, les deux cas ne se recouvrent pas.

Pas de requête publique pour `PING`, qui n'existe qu'en HTTP et auquel NetCord répond seul
(M5-02), ni pour `PRIMARY_ENTRY_POINT` : les Activities sont un non-objectif de `vision.md`.

### 4. `InteractionResult` et barrières

`InteractionResult` est une **photographie détachée**, comme les valeurs des ADR 0003 et 0004.
Elle montre ce que voit l'utilisateur qui a déclenché l'interaction, messages éphémères compris.

- `Callback` : type et `data` JSON de la réponse initiale ; `null` si le bot n'a pas répondu.
- `Response` : la réponse originale **dans son état courant** (après éditions), `null` si elle
  n'existe pas ou a été supprimée. Pour les callbacks 6 et 7, c'est le message du composant.
- `Followups` : les followups existants, par ordre de création.
- `Modal`, `AutocompleteChoices` : contenu des callbacks 9 et 8.
- `Requests` : les entrées de `Recorded.Requests` rattachées à cette interaction, dans l'ordre
  du journal. L'historique (éditions successives, suppression) se lit là, avec les corps JSON.
- `RejectedCallbacks` : les tentatives de réponse initiale **refusées**, dans l'ordre : type
  demandé, statut et code de l'erreur, entrée (REST ou inline), `Elapsed` depuis la création.
  Pour un refus qui dépend de l'état, `Elapsed` est le `Δ` lu par la mutation, celui qui a
  décidé du refus ; pour les autres (validation, interception), il est pris à l'instant de
  l'enregistrement. Les deux entrées l'alimentent. Côté REST, y figure toute tentative rattachée sur la route de
  callback qui reçoit une réponse d'erreur, refus de validation et effet `Intercept` compris ;
  elle figure aussi dans `Requests`. Une faute locale ou une annulation n'y figure pas.

Les cinq premiers membres sont lus dans l'état. `Requests` et `RejectedCallbacks` sont des
**observations**, tenues avec le journal : un refus n'écrit rien dans l'état (ADR 0003).

> **[Amendement 07B](#amendement-07b--éphémères-et-refus-de-réponse-dans-létat), § 5 et § 6
> (accepté, 2026-12-02).** `RejectedCallbacks` est lu dans l'état, comme les cinq premiers
> membres : chaque refus est gardé avec son interaction. Seul `Requests` vient du journal.
> `Callback` gagne un membre `Entry`.

Les messages sont des `RestMessage` NetCord, construits à partir du JSON que le fake renverrait.
Le test affirme avec les types qu'il connaît (`Content`, `Embeds`, `Components`, `Flags`), et
aucun miroir du modèle de message n'est à maintenir. C'est un point d'entrée NetCord au sens
de l'ADR 0006. Rejeté : un type `InteractionMessage` propre, et le `JsonElement` seul.

**Attendre sans horloge.** Trois barrières, aucune par polling ni délai réel :

1. Voie directe : `ExecuteAsync` attend la tâche du handler. Tout ce que le bot a attendu est
   committé et journalisé (l'ADR 0004 ajoute l'entrée avant de rendre la réponse). Une
   exception du handler est propagée telle quelle.
2. `WaitForAsync(interactionId, condition)` : la condition est évaluée sur une photographie,
   puis réévaluée après chaque **changement observable** : commit qui touche l'interaction ou
   un de ses messages, ajout au journal d'une requête rattachée, refus enregistré. Le journal
   étant alimenté après le commit (ADR 0005, étape 6), une même requête peut réveiller la
   condition deux fois ; une condition sur `Requests` ou `RejectedCallbacks` est ainsi
   réévaluée quand ces listes changent. Seul garde-fou : le `CancellationToken` du test.
3. Voies Gateway et HTTP : barrière propre à la voie, fixée par M3-ADR-09 et M5-ADR-10. À
   défaut, elles rendent la main à la **première tentative** de réponse initiale, acceptée ou
   refusée pour de bon :
   `WaitForAsync(id, r => r.Callback is not null || r.RejectedCallbacks.Any(c => c.StatusCode != HttpStatusCode.TooManyRequests))`.
   Un 429 est exclu : NetCord réessaie par défaut (`NetCord/Rest/RestRequestProperties.cs:10`),
   et la tentative suivante décide. Avec `RestRateLimitHandling.NoRetry`, le test attend
   lui-même sur `RejectedCallbacks`.

`GetResult(interactionId)` reprend une photographie à tout moment. Pour `GetResult` comme pour
`WaitForAsync`, un ID que ce fake n'a pas attribué à une interaction lève
`InvalidOperationException`, et un fake fermé `ObjectDisposedException`. `DisposeAsync` fait
échouer les attentes en cours avec `ObjectDisposedException`.

### 5. Règles de cycle de vie

Chaque règle ci-dessous dépend de l'état : c'est un contrôle de la mutation, sous le verrou, à
l'instant lu une fois sur le `TimeProvider`. Les refus passent par `DiscordError`.
`Δ` = instant courant − création de l'interaction.

| Règle | Comportement du fake | Source |
| --- | --- | --- |
| Interaction inconnue, ou jeton qui n'est pas le sien | callback ⇒ 404 `10062` | non documenté ; corroboré par fauxcord |
| Réponse initiale unique | second callback par REST ⇒ 400 `40060` ; reçu par l'entrée inline après une première réponse REST, même refus, tracé sans exception | code documenté ; statut corroboré par fauxcord |
| Délai de 3 s | callback avec `Δ ≥ 3 s` ⇒ 404 `10062` | délai : `receiving-and-responding.mdx:351` ; code observé |
| Type de callback interdit | 6 et 7 hors composant et modal ; 9 sur modal ; 1 hors `PING` ⇒ 400 `50035` | matrice : l. 266-282 ; code : hypothèse |
| Autocomplétion | n'accepte que 8, et 8 n'est accepté que par elle (donc 9 y est refusé) ⇒ 400 `50035` | hypothèse : la matrice ne le dit pas |
| `LAUNCH_ACTIVITY` (12) | accepté hors autocomplétion ; acquitte sans créer de message ; `activity_instance.id` déterministe avec `with_response` | type : l. 266-282 ; portée : hypothèse |
| Jeton jamais émis | routes à jeton ⇒ 401 `50027` | hypothèse ; fauxcord répond 404 `10015` |
| Jeton de 15 min | routes à jeton avec `Δ ≥ 15 min` ⇒ 401 `50027` | durée : l. 351, 432 ; code observé |
| Pas encore de réponse initiale | routes à jeton ⇒ 404 `10015` | observé ; fauxcord accepte la requête |
| Réponse originale absente | supprimée, ou callback 8, 9, 12 ⇒ 404 `10008` | non documenté ; corroboré par fauxcord |
| `defer` (type 5) | crée le message avec `LOADING` (128), plus `EPHEMERAL` si demandé, seul drapeau admis ; `PATCH @original` le remplit et retire `LOADING` | l. 304 ; `resources/message.mdx:155` |
| Premier followup après un type 5 | édite le message en attente, ne crée rien, ignore le drapeau éphémère | l. 479 |
| Followup | crée un message, `wait` toujours vrai ; `thread_id`, `username`, `avatar_url` **ignorés** | « not supported », l. 477 ; ignorer plutôt que refuser : hypothèse |
| Éphémère (64) | message stocké, lisible et modifiable par les routes à jeton ; inconnu (`10008`) des routes de salon ; pas de dispatch Gateway au bot | drapeau : `message.mdx:154` ; reste observé |
| `with_response` | `True`, `true` ou `1` ⇒ 200 et `InteractionCallbackResponse` ; sinon 204 | l. 443-452 ; `reference.mdx:264` |

> **[Amendement 07B](#amendement-07b--éphémères-et-refus-de-réponse-dans-létat), § 2 à § 4
> (accepté, 2026-12-02).** Ligne « Éphémère (64) » : le message part avec son salon, et la règle
> « pas de dispatch Gateway au bot » est **corrigée** d'après `gateway-events.mdx:1127`. S'ajoutent
> les réponses des routes à jeton quand le salon de l'interaction a disparu (`10008`, `10003`).

**Deux hypothèses arbitrées.** Pour un jeton jamais émis, le fake garde `50027` contre le
`10015` de fauxcord. fauxcord cherche le couple `(id, jeton)` d'un seul tenant et ne peut pas
distinguer un jeton faux d'un webhook inconnu ; le catalogue Discord, lui, a deux codes,
« Unknown webhook » et « Invalid webhook token provided ». Ici `webhook_id` désigne une
application connue et seul le jeton est en cause ; `10015` reste réservé au jeton valide dont
l'interaction n'a pas encore de réponse. Pour les paramètres non supportés d'un followup, le
fake les ignore : un refus à tort ferait échouer en test un bot qui fonctionne en production,
alors qu'une ignorance à tort ne masque qu'un paramètre sans effet. `PAR-ERR-01` doit confirmer
les deux.

**Ordre des contrôles.** La validation structurelle garde sa place, à l'étape 3 de l'ADR 0005,
avant l'interception et le handler : JSON illisible ⇒ `50109` ; schéma, longueurs et nombres
d'éléments ⇒ `50035`. Elle ne lit pas l'état : un callback mal formé vers une interaction
inconnue ou expirée reçoit `50035`, pas `10062`. L'entrée inline applique ce même validateur
en premier. Viennent ensuite, dans la mutation, les seuls contrôles qui dépendent de l'état,
dans cet ordre : existence, expiration, acquittement, type de callback permis, puis contenu
dépendant de l'état (message devenu vide après une édition, pièce jointe à conserver
inconnue). Les bornes sont exclusives : avancer l'horloge de 15 minutes exactement expire le jeton.

**Le délai de 3 s n'est pas simulé, il est comparé.** Aucune attente, aucune option : avec
l'horloge fixe par défaut, `Δ` vaut toujours zéro. La règle ne joue que si l'horloge avance
entre la livraison et la réponse, par exemple avec `RestEffect.Delay(TimeSpan.FromSeconds(4))`
sur la route de callback. Le piège est l'avance **incidente** :
`FakeTimeProvider.AutoAdvanceAmount` consomme du délai à chaque lecture de l'horloge, et un
test qui avance l'horloge pendant le handler, pour un cooldown par exemple, fait refuser la
réponse qui suit. Le diagnostic est dans le résultat : `RejectedCallbacks` porte `10062` et un
`Elapsed` d'au moins 3 s, qui est exactement le `Δ` comparé par la mutation. Le remède est de répondre, ou de différer, avant d'avancer l'horloge.
Cette décision remplace la note « opt-in, désactivé par défaut » de `rule:3s-deadline`. La
limite de cinq followups des installations utilisateur seules (l. 474) n'est pas modélisée.

### 6. État et faits

Extension de l'ADR 0003, même verrou, même règle d'atomicité, pas de second modèle.

- **Interaction** : nouvelle entité interne de `State/`, indexée par ID et par jeton. Elle
  porte l'instant de création, l'utilisateur, le salon, la guilde, les données de la requête,
  la réponse initiale (type, instant, `data` détachée), l'ID de la réponse originale, les IDs
  des followups, le modal affiché et les choix d'autocomplétion. Elle n'est jamais purgée
  pendant la vie du fake : un jeton expiré doit rester reconnu.
- **Messages** : réponse et followups sont de **vrais messages** du dictionnaire de l'ADR 0003,
  avec l'application pour auteur, `webhook_id` et `application_id` égaux à son ID,
  `interaction_metadata` et leurs drapeaux. Le message porte en plus l'ID de son interaction et,
  s'il est éphémère, l'utilisateur qui le voit. La visibilité appartient à la **lecture
  d'état** : les lectures « par salon » ignorent les éphémères, les lectures « par jeton » les
  incluent. Les handlers de M1-REST-03 n'ont donc pas de cas particulier à écrire.
- **Atomicité** : un callback valide commit en une mutation l'acquittement, le message créé ou
  modifié et leurs faits. Un refus ne laisse ni acquittement, ni message, ni fait ; sa trace
  est une observation de `Recording/`, ajoutée hors verrou : par le pipeline à l'enregistrement
  pour REST, par l'entrée inline sinon. Dans les deux cas elle est enregistrée **avant** que
  la main revienne au bot.
- **Faits** : `InteractionCreated` porte la photographie de l'interaction et sa voie
  (directe, Gateway, HTTP). M3 n'en tire `INTERACTION_CREATE` que pour la voie Gateway : passer
  par le flux ordonné garantit que le bot reçoit d'abord les dispatchs des faits antérieurs.
  Les messages réutilisent `MessageCreated`, `MessageUpdated` et `MessageDeleted` ; la
  photographie porte le drapeau éphémère, que M3-03 filtre. L'acquittement seul ne produit
  aucun fait : aucun event Discord n'y correspond.
- **Barrières** : un waiter arme son signal **avant** de prendre sa photographie. Un commit
  qui touche l'interaction ou un de ses messages, l'ajout au journal d'une requête rattachée
  et l'enregistrement d'un refus réveillent les signaux armés, toujours **après** avoir relâché
  le verrou et sans continuation synchrone. Aucun réveil n'est perdu, et la condition du test
  ne s'exécute jamais sous le verrou.

> **[Amendement 07B](#amendement-07b--éphémères-et-refus-de-réponse-dans-létat) (accepté,
> 2026-12-02).** Trois points de cette section changent. **Messages** : les éphémères ont leur
> propre dictionnaire ; les lectures par salon n'ont rien à filtrer (§ 1). **Atomicité** : la trace
> d'un refus est gardée avec l'interaction, dans l'état, et non dans `Recording/` (§ 5).
> **Faits** : la Gateway met en forme les faits d'un éphémère au lieu de les écarter (§ 2). S'y
> ajoute la purge d'un éphémère avec son salon (§ 3).

> **[Amendement 07C](#amendement-07c--moment-du-réveil-des-attentes) (accepté, 2026-12-03).**
> **Barrières** : le signal est levé **sous** le verrou de l'état, et non après son relâchement.
> Le reste du point tient : signal armé avant la photographie, aucune continuation synchrone,
> aucun réveil perdu, condition du test jamais exécutée sous le verrou. Un seul signal sert
> toutes les attentes du fake.

### 7. Frontière avec M2-ADR-08

Cette ADR livre le cœur : requêtes, exécution d'un handler d'interaction, résultat, règles.
M2-ADR-08 compose par-dessus, sans accès interne : construire les services NetCord et leur
`IServiceProvider`, enregistrer les commandes contre le fake, choisir le contexte
(`SlashCommandContext` ou `HttpSlashCommandContext`, donc le transport), appeler
`service.ExecuteAsync` dans le handler, et offrir le raccourci
`bot.ExecuteSlashCommandAsync("ping", from: alice, @in: general)` de `vision.md` avec
l'`IExecutionResult`. Les commandes texte (`MESSAGE_CREATE`) ne sont pas des interactions et
relèvent de M2-ADR-08.

> **Amendée par l'[ADR 0008](0008-services-harness.md), § 4 et 5 (2026-11-28).** Le raccourci
> `bot.ExecuteSlashCommandAsync(…)` n'est pas retenu : le harnais offre
> `bot.ExecuteAsync(request)`, qui prend les requêtes de cette ADR. Pour les commandes texte,
> l'ADR 0008 ne fixe que la direction (un `MESSAGE_CREATE` par la Gateway) ; signature et
> barrière relèvent de M3-ADR-09.

## API publique proposée

Tout est dans le namespace `Enx.NetCord.Testing` ; les constructeurs sont non publics, sauf
celui d'`InteractionExecutionOptions`. `FakeDiscord` gagne un membre :

```csharp
/// <summary>Gets the interaction controls bound to this fake.</summary>
public FakeDiscordInteractions Interactions { get; }
```

```csharp
/// <summary>Creates user interactions against one fake and reads their outcome.</summary>
public sealed class FakeDiscordInteractions
{
    /// <summary>Describes a slash command; separate command, group and subcommand names with one space.</summary>
    public SlashCommandRequest SlashCommand(string name, ulong user, ulong channel);
    /// <summary>Describes a user context menu command aimed at the specified user.</summary>
    public InteractionRequest UserCommand(string name, ulong user, ulong channel, ulong targetUser);
    /// <summary>Describes a message context menu command aimed at an existing message.</summary>
    public InteractionRequest MessageCommand(string name, ulong user, ulong targetMessage);
    /// <summary>Describes a click on a button of an existing message.</summary>
    public InteractionRequest Button(string customId, ulong user, ulong message);
    /// <summary>Describes a selection in a string select menu of an existing message.</summary>
    public InteractionRequest StringMenu(string customId, ulong user, ulong message, params string[] values);
    /// <summary>Describes a selection of users in a user select menu.</summary>
    public InteractionRequest UserMenu(string customId, ulong user, ulong message, params ulong[] users);
    /// <summary>Describes a selection of roles in a role select menu.</summary>
    public InteractionRequest RoleMenu(string customId, ulong user, ulong message, params ulong[] roles);
    /// <summary>Describes a selection of users and roles in a mentionable select menu.</summary>
    public InteractionRequest MentionableMenu(string customId, ulong user, ulong message, params ulong[] mentionables);
    /// <summary>Describes a selection of channels in a channel select menu.</summary>
    public InteractionRequest ChannelMenu(string customId, ulong user, ulong message, params ulong[] channels);
    /// <summary>Describes a modal submission that is not tied to a displayed modal.</summary>
    public ModalSubmitRequest ModalSubmit(string customId, ulong user, ulong channel);
    /// <summary>Describes the submission of the modal shown by a previous interaction.</summary>
    public ModalSubmitRequest ModalSubmit(InteractionResult opened);

    /// <summary>Returns a fresh detached snapshot of an interaction created by this fake.</summary>
    /// <exception cref="InvalidOperationException">No interaction of this fake has this ID.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public InteractionResult GetResult(ulong interactionId);
    /// <summary>Completes when the condition holds; it is reevaluated after each observable change of the interaction.</summary>
    /// <exception cref="InvalidOperationException">No interaction of this fake has this ID.</exception>
    /// <exception cref="ObjectDisposedException">The fake is disposed, or was disposed while waiting.</exception>
    public Task<InteractionResult> WaitForAsync(ulong interactionId, Func<InteractionResult, bool> condition,
        CancellationToken cancellationToken = default);
}

/// <summary>Describes one user interaction; each execution creates a new interaction.</summary>
public abstract class InteractionRequest
{
    /// <summary>Sets the invoking user's locale; defaults to en-US.</summary>
    public InteractionRequest WithLocale(string locale);
    /// <summary>Creates the interaction, runs the handler with the NetCord object and returns the outcome.</summary>
    /// <exception cref="InvalidOperationException">The request does not match the fake's state.</exception>
    public Task<InteractionResult> ExecuteAsync(Func<Interaction, ValueTask> handler,
        InteractionExecutionOptions? options = null, CancellationToken cancellationToken = default);
    /// <summary>Creates the interaction, runs the handler with the NetCord object and returns the outcome.</summary>
    /// <exception cref="InvalidOperationException">The request does not match the fake's state.</exception>
    [OverloadResolutionPriority(1)]
    public Task<InteractionResult> ExecuteAsync(Func<Interaction, Task> handler,
        InteractionExecutionOptions? options = null, CancellationToken cancellationToken = default);
}

/// <summary>Describes a slash command invocation and its options.</summary>
public sealed class SlashCommandRequest : InteractionRequest
{
    /// <summary>Sets the invoking user's locale; defaults to en-US.</summary>
    public new SlashCommandRequest WithLocale(string locale);
    /// <summary>Adds a string option.</summary>
    public SlashCommandRequest WithString(string name, string value);
    /// <summary>Adds an integer option.</summary>
    public SlashCommandRequest WithInteger(string name, long value);
    /// <summary>Adds a number option.</summary>
    public SlashCommandRequest WithNumber(string name, double value);
    /// <summary>Adds a boolean option.</summary>
    public SlashCommandRequest WithBoolean(string name, bool value);
    /// <summary>Adds a user option and resolves the user, and the member in a guild.</summary>
    public SlashCommandRequest WithUser(string name, ulong userId);
    /// <summary>Adds a channel option and resolves the channel.</summary>
    public SlashCommandRequest WithChannel(string name, ulong channelId);
    /// <summary>Adds a role option and resolves the role.</summary>
    public SlashCommandRequest WithRole(string name, ulong roleId);
    /// <summary>Adds a mentionable option and resolves it as a user or a role.</summary>
    public SlashCommandRequest WithMentionable(string name, ulong id);
    /// <summary>Adds an attachment option and resolves an attachment holding the content.</summary>
    public SlashCommandRequest WithAttachment(string name, string fileName, ReadOnlyMemory<byte> content,
        string? contentType = null);
    /// <summary>Turns the command into an autocomplete interaction focused on one option.</summary>
    public InteractionRequest Autocomplete(string focusedOption, string input,
        ApplicationCommandOptionType type = ApplicationCommandOptionType.String);
}

/// <summary>Describes a modal submission and its field values.</summary>
public sealed class ModalSubmitRequest : InteractionRequest
{
    /// <summary>Sets the invoking user's locale; defaults to en-US.</summary>
    public new ModalSubmitRequest WithLocale(string locale);
    /// <summary>Sets the value of a text input.</summary>
    public ModalSubmitRequest WithText(string customId, string value);
    /// <summary>Sets the selected values of a string select.</summary>
    public ModalSubmitRequest WithValues(string customId, params string[] values);
}

/// <summary>Selects how the directly executed interaction reaches the bot and how its reply returns.</summary>
public enum InteractionTransport
{
    /// <summary>As a Gateway bot: cached guild, initial response sent through REST.</summary>
    Gateway = 0,
    /// <summary>As an HTTP bot: no guild, initial response returned inline without a REST error.</summary>
    Http = 1
}

/// <summary>Configures one direct execution.</summary>
public sealed class InteractionExecutionOptions
{
    /// <summary>Gets the emulated transport. Defaults to Gateway.</summary>
    public InteractionTransport Transport { get; init; }
    /// <summary>Gets the client given to the interaction, or null to use one owned by the fake.</summary>
    public RestClient? Client { get; init; }
}

/// <summary>Provides a detached snapshot of what an interaction produced.</summary>
public sealed class InteractionResult
{
    /// <summary>Gets the interaction ID.</summary>
    public ulong InteractionId { get; }
    /// <summary>Gets the accepted initial response, or null if there is none.</summary>
    public InteractionCallbackSnapshot? Callback { get; }
    /// <summary>Gets the original response in its current state, or null if none exists.</summary>
    public RestMessage? Response { get; }
    /// <summary>Gets the existing followup messages in creation order.</summary>
    public IReadOnlyList<RestMessage> Followups { get; }
    /// <summary>Gets the modal shown by the initial response, if any.</summary>
    public InteractionModal? Modal { get; }
    /// <summary>Gets the autocomplete choices of the initial response, if any.</summary>
    public IReadOnlyList<ApplicationCommandOptionChoice>? AutocompleteChoices { get; }
    /// <summary>Gets the recorded REST attempts attached to this interaction, in recording order.</summary>
    public IReadOnlyList<RecordedRestRequest> Requests { get; }
    /// <summary>Gets the refused initial response attempts, in order.</summary>
    public IReadOnlyList<RejectedInteractionCallback> RejectedCallbacks { get; }
}

/// <summary>Describes the accepted initial response to an interaction.</summary>
public sealed class InteractionCallbackSnapshot
{
    /// <summary>Gets the callback type.</summary>
    public InteractionCallbackType Type { get; }
    /// <summary>Gets the detached callback data, or null if none was sent.</summary>
    public JsonElement? Data { get; }
    /// <summary>Gets whether the response acknowledges now and completes later.</summary>
    public bool IsDeferred { get; }
    /// <summary>Gets whether the response is visible only to the invoking user.</summary>
    public bool IsEphemeral { get; }
}

/// <summary>Describes an initial response attempt that was refused.</summary>
public sealed class RejectedInteractionCallback
{
    /// <summary>Gets the attempted callback type, or null if it could not be read.</summary>
    public InteractionCallbackType? Type { get; }
    /// <summary>Gets the HTTP status of the Discord error.</summary>
    public HttpStatusCode StatusCode { get; }
    /// <summary>Gets the Discord JSON error code, such as 40060, or zero if the error carries none.</summary>
    public int ErrorCode { get; }
    /// <summary>Gets the entry that received the attempt.</summary>
    public InteractionCallbackEntry Entry { get; }
    /// <summary>Gets the time elapsed since the interaction was created, as compared by the refusing rule
    /// when the refusal depends on state, otherwise as read when the attempt was recorded.</summary>
    public TimeSpan Elapsed { get; }
}

/// <summary>Identifies how an initial response reached the fake.</summary>
public enum InteractionCallbackEntry
{
    /// <summary>Through the REST callback route.</summary>
    Rest = 0,
    /// <summary>Inline, as the body of the HTTP response.</summary>
    Inline = 1
}

/// <summary>Describes a modal shown to the user.</summary>
public sealed class InteractionModal
{
    /// <summary>Gets the modal custom ID.</summary>
    public string CustomId { get; }
    /// <summary>Gets the modal title.</summary>
    public string Title { get; }
    /// <summary>Gets the detached JSON array of the modal components.</summary>
    public JsonElement Components { get; }
}
```

**Deux surcharges de handler.** `Func<Interaction, ValueTask>` est la forme des handlers
NetCord ; `Func<Interaction, Task>` accepte `i => i.SendResponseAsync(…)` sans enveloppe.
Compilées telles quelles, elles rendent ambigu tout lambda `async` (CS0121, vérifié avec le
SDK 10). `OverloadResolutionPriority(1)` sur la surcharge `Task` lève l'ambiguïté : lambdas
`async` et lambdas rendant un `Task<T>` la choisissent, groupes de méthodes et lambdas rendant
un `ValueTask` gardent l'autre. Un lambda rendant un `ValueTask<T>`, comme
`service.ExecuteAsync(…)`, s'écrit `async i => await …`. Rejeté : un
`Func<Interaction, CancellationToken, ValueTask>`, qu'aucun handler NetCord n'a pour forme.

**`cancellationToken` d'`ExecuteAsync`.** Vérifié avant la création : annulé, rien n'est créé.
Ensuite il n'abandonne que l'**attente** : le handler n'est ni interrompu ni informé, et
l'interaction reste lisible par `GetResult`. Le bot prend ses jetons là où il les prend en
production.

Les autres champs de modal (sélecteurs d'entités, `FileUpload`, `RadioGroup`, `CheckboxGroup`,
`Checkbox`) suivront le même schéma, une méthode `With…(customId, …)` par forme de réponse ;
M2-05 propose leurs signatures après vérification de `developers/components/reference.mdx`,
et le reviewer les valide. `Client`, s'il est fourni, doit être branché sur ce fake : le fake
ne peut pas le vérifier.

Exemple de test d'une slash command (pseudo-code ; `GreetHandler` est le code du bot) :

```csharp
async Task Greet_UserOption_RepliesWithMention()
{
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test");
    var general = guild.TextChannel("general");
    var alice = guild.Member("alice");
    var bob = guild.Member("bob");

    var result = await discord.Interactions.SlashCommand("greet", alice, general.Id)
        .WithUser("user", bob)
        .ExecuteAsync(i => GreetHandler.HandleAsync((SlashCommandInteraction)i));

    Assert.Equal(InteractionCallbackType.Message, result.Callback!.Type);
    Assert.Equal($"Hello <@{bob}>!", result.Response!.Content);
}
```

Cycle de vie (même seed, `clock` est un `FakeTimeProvider` injecté) ; les recettes complètes
iront dans le guide des interactions (M6-01) :

```csharp
Interaction kept = null!;
var deferred = await discord.Interactions.SlashCommand("report", alice, general.Id).ExecuteAsync(i =>
{
    kept = i;
    return i.SendResponseAsync(InteractionCallback.DeferredMessage(MessageFlags.Ephemeral));
});
Assert.True(deferred.Callback!.IsDeferred);

var twice = await Assert.ThrowsAsync<RestException>(() => kept.SendResponseAsync(InteractionCallback.Message("again")));
Assert.Equal(40060, twice.Error!.Code);
var refused = Assert.Single(discord.Interactions.GetResult(deferred.InteractionId).RejectedCallbacks);
Assert.Equal(InteractionCallbackEntry.Rest, refused.Entry);

await kept.ModifyResponseAsync(m => m.Components =
    [new ActionRowProperties([new ButtonProperties("confirm", "OK", ButtonStyle.Primary)])]);
var shown = await discord.Interactions.WaitForAsync(deferred.InteractionId,
    r => r.Response is { } m && !m.Flags.HasFlag(MessageFlags.Loading), TestContext.Current.CancellationToken);

var click = await discord.Interactions.Button("confirm", alice, shown.Response!.Id)
    .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.DeferredModifyMessage));
Assert.Equal(shown.Response.Id, click.Response!.Id);

clock.Advance(TimeSpan.FromMinutes(15));
var expired = await Assert.ThrowsAsync<RestException>(() => kept.SendFollowupMessageAsync("late"));
Assert.Equal(50027, expired.Error!.Code);
```

Transport `Http` et avance incidente de l'horloge : aucune exception, le refus se lit :

```csharp
var http = new InteractionExecutionOptions { Transport = InteractionTransport.Http };
var late = await discord.Interactions.SlashCommand("slow", alice, general.Id).ExecuteAsync(async i =>
{
    clock.Advance(TimeSpan.FromSeconds(3));
    Assert.Null(await i.SendResponseAsync(InteractionCallback.Message("too late")));
}, http);
Assert.Null(late.Callback);
var missed = Assert.Single(late.RejectedCallbacks);
Assert.Equal((10062, InteractionCallbackEntry.Inline), (missed.ErrorCode, missed.Entry));
Assert.True(missed.Elapsed >= TimeSpan.FromSeconds(3));
```

## Conséquences

- Une règle écrite une fois vaut pour les trois voies, et la voie directe prouve le JSON que
  la Gateway et HTTP enverront. Le prix : l'exécution directe ne répond qu'une fois la route de
  callback livrée, l'interaction reste en mémoire jusqu'à la fin du fake, et chaque interaction
  coûte une sérialisation et deux lectures par NetCord (payload, messages du résultat).
- Le fake ne voit pas le travail que le bot lance sans l'attendre. `WaitForAsync` le rend
  observable, mais un bot qui ne tente jamais de répondre bloque le test jusqu'à son annulation.
- Un refus est toujours lisible après coup, y compris quand Discord ne l'aurait pas signalé au
  bot. En contrepartie, le journal porte une observation de plus et le transport `Http` exige
  de lire `RejectedCallbacks` : aucune exception ne signale une réponse inline refusée.
- `OverloadResolutionPriority` demande C# 13 côté appelant. La bibliothèque cible `net10.0`,
  dont le langage par défaut est plus récent.
- Un `RestMessage` du résultat garde le client du fake : ses méthodes d'instance agissent sur
  le fake tant qu'il vit. `CreatedAt` (dérivé de l'ID) et `EditedAt` y sont lisibles ; le champ
  `timestamp` brut se lit dans `Requests`.
- Pas de nouvelle dépendance, pas de réflexion : `JsonInteraction`, `JsonMessage` et `JsonGuild`
  sont des racines du contexte généré de NetCord (`NetCord/Serialization.cs:16,46,61`).
  `JsonApplicationCommandOptionChoice` n'en est pas une : il n'est atteint que par
  `JsonApplicationCommand`. M2-04 vérifie que `Discord.SerializerOptions` en fournit les
  métadonnées ; sinon `AutocompleteChoices` devient un petit type propre (nom, valeur).

**Tâches impactées.**

- **M2-01** : `discord.Interactions`, `SlashCommandRequest` *ad hoc* avec son ID stable, entité
  et jeton, DTO du payload, relecture par NetCord, `ExecuteAsync` (deux surcharges, deux
  transports), `resolved`. Sans la route de callback, son test ne prouve que l'objet reçu par
  le handler ; `Callback` vaut `null`.
- **M2-02** : la mutation de réponse initiale avec ses deux entrées (route REST de callback,
  entrée inline), tous les types, `with_response`, `InteractionResult`, `RejectedCallbacks`.
  La route de callback **passe de M2-03 à M2-02**, qui **dépend désormais de M1-03** (pipeline
  et validateur) **et de M1-04** (journal, pour `Requests` et le rattachement).
- **M2-03** : les sept routes à jeton, premier followup après `defer`, visibilité des
  éphémères dans les lectures d'état, `WaitForAsync` et ses trois sources de réveil, `GetResult`.
- **M2-04** : `UserCommand`, `MessageCommand`, `Autocomplete`. **M2-05** : requêtes de
  composants et de modal, modal affiché dans l'état, signatures des champs restants.
  **M2-06** : la recherche d'un `custom_id` traverse les conteneurs V2.
- **M2-07** : livre le registre de commandes, sans plus. La validation des requêtes contre ce
  registre est **M2-11**.
- **M3-08** : terminal `DispatchAsync` sur `InteractionRequest`, traduction du fait
  `InteractionCreated` de voie Gateway ; M3-ADR-09 fixe la barrière. **M3-03** filtre les
  messages éphémères.
- **M5-02** : POST signé des mêmes octets, entrée inline, corps vide lu comme une absence de
  réponse inline (200 de NetCord.Hosting comme 202), `PING`. M5-ADR-10
  choisit comment le package Hosting atteint les trois opérations internes (matérialiser,
  entrée inline, photographie) : `InternalsVisibleTo` ou petite API publique.

**Tâches à créer** (l'orchestrateur les ajoute à `docs/roadmap.md`) :

- `M2-10` — `Interaction.Guild` en voie directe, transport `Gateway` : projection
  `GUILD_CREATE` minimale partagée avec M3-02, lue en `JsonGuild`, avec un
  `IDictionaryProvider` du fake (celui de NetCord est interne) — interactions-implementer —
  M2-01, M1-REST-06. D'ici là, `guild` vaut `null` dans les deux transports.
- `M2-11` — validation des requêtes de commande contre les commandes visibles (schéma, guilde
  du salon puis globales, `data.id`) — interactions-implementer — M2-04, M2-07.
- `PAR-INT-01` — dans `interactions.md` : ajouter les lignes `rule:callback-type`,
  `rule:followup-after-defer`, `rule:unacked-token`, `rule:rejected-callbacks` et
  `harness:direct-http-transport` ; corriger la note de `rule:3s-deadline` (toujours actif,
  piloté par l'horloge) ; corriger `rule:original-response` et `rule:followups`, qui citent des
  routes `/webhooks/{application_id}/…` absentes de la spec, par les templates
  `/webhooks/{webhook_id}/{webhook_token}…` ; aligner la note de
  `interaction:2/primary_entry_point` (pas de requête publique) ; lier `rule:token-15min` et
  `rule:ephemeral` à cette ADR — parity-auditor — M2-ADR-07.
- `PAR-ERR-01` — confirmer contre Discord, faute de source épinglée : statuts HTTP et libellés
  exacts de `40060`, `10062`, `10015`, `50027` et `10008` sur les routes d'interaction
  (fauxcord écrit « Unknown Interaction ») ; jeton jamais émis (`50027` ici, `10015` chez
  fauxcord) ; followup avant la réponse initiale (`10015` ici, accepté chez fauxcord) ; code
  d'un type de callback interdit et règles de l'autocomplétion ; portée du type 12 ;
  paramètres de followup ignorés ou refusés ; absence de dispatch des éphémères —
  parity-auditor — M2-02.

**Parité.** Prépare toutes les lignes de `docs/parity/interactions.md` hors Hosting, les routes
de callback et `/webhooks/{webhook_id}/{webhook_token}…` de `rest.md`, et `10008`, `10015`,
`10062`, `40060`, `50027` de `errors.md`. Aucune ligne promue ni exclue, aucune matrice
modifiée par cette ADR : les notes et lignes à ajuster sont dans `PAR-INT-01` et `PAR-ERR-01`.

---

## Amendement 07B — Éphémères et refus de réponse dans l'état

- **Statut** : Accepté
- **Date** : 2026-12-02
- **Auteur** : agent `architect`
- **Tâche** : M2-ADR-07B (revue de M2-02 ; UR-040, validé le 2026-12-02)

### Contexte

M2-02 a livré la réponse initiale en s'écartant de cette ADR sur trois points. L'utilisateur les a
validés (UR-040) et a ajouté une règle : **un message éphémère part avec son salon**. Cet
amendement consigne ces écarts et fixe ce qui restait ouvert.

État du code à `35e6f17` :

- **Éphémères.** Le § 6 de l'ADR les rangeait dans le dictionnaire des messages, à charge pour
  chaque lecture « par salon » de les ignorer. M2-02 les range dans un second dictionnaire,
  `_ephemeralMessages` (`State/FakeDiscordState.Interactions.cs:34`). `DeleteChannel` et
  `LeaveGroupDmUnderLock` ne vident que le premier : un éphémère survit à son salon.
- **Refus.** Le même § 6 en faisait une observation de `Recording/`. M2-02 a trois sources :
  `InteractionEntity.Refusals` pour les refus décidés par l'état, le journal REST pour les autres,
  une liste de `FakeDiscordInteractions` pour les corps inline mal formés. `RejectedCallbacks`
  les fusionne : un refus d'état est apparié à son entrée de journal par l'identité du tableau
  d'octets du corps (`AttemptKey`), un refus inline est placé d'après la longueur du journal.
- **`Entry`.** `InteractionCallbackSnapshot.Entry` est public depuis M2-02 sans figurer dans
  l'API de cette ADR.

Sources : `discord-api-docs` @ `639452bd`, `netcord` @ `670c3a8b`, `fauxcord` @ `dff22285`.

- `developers/events/gateway-events.mdx:1127` : « ephemeral messages are sent directly to the
  user and the bot who sent the message rather than through the guild channel. Because of this,
  ephemeral messages are tied to the `DIRECT_MESSAGES` intent, and the message object won't
  include `guild_id` or `member`. » Les lignes 1139-1140 le répètent champ par champ. **Le § 5
  de l'ADR disait l'inverse** (« pas de dispatch Gateway au bot », simple observation).
- `developers/interactions/receiving-and-responding.mdx` : les routes à jeton « function the same
  as » Get, Edit et Delete Webhook Message et Execute Webhook (l. 458-489) ; elles visent « a
  message sent with that `token` » (l. 426) ; « an existing message's ephemeral state cannot be
  changed » (l. 479).
- `developers/resources/webhook.mdx:49` : le webhook d'une interaction est de type 3,
  *Application*. Ce n'est pas un webhook du salon.
- **Aucune page ne dit** ce que deviennent les messages d'une interaction quand son salon est
  supprimé, ni ce que répondent alors les routes à jeton.
- NetCord : sept appels, tous sur `/webhooks/{applicationId}/{interactionToken}…`
  (`NetCord/Rest/RestClient.Interactions.ReceivingAndResponding.cs:21-59`), aliasés sur
  `Interaction`.
- fauxcord : message absent ⇒ 404 `10008` sur les routes de message à jeton
  (`src/routes/webhooks.ts:445-600`), sans regarder le salon.

### Options

**Où ranger un éphémère.**

- *A — Un seul dictionnaire, filtré à la lecture* (texte initial). Chaque opération par salon
  doit penser à l'éphémère : liste et pagination, `last_message_id`, pins, suppression en lot,
  purge d'un ban, réactions, réponse à un message. Un filtre oublié montre au bot, par une route
  de salon, un message que Discord lui cache, et aucun test ne le voit tant qu'il n'a pas mis un
  éphémère dans le salon.
- *B — Deux dictionnaires* (M2-02). L'invisibilité est le cas par défaut ; seules les lectures
  par jeton cherchent dans les deux.

**Où garder un refus.**

- *A — Dans `Recording/`* (texte initial). L'entrée inline n'a pas d'entrée de journal : il faut
  une seconde liste, et un ordre entre les deux.
- *B — Trois sources fusionnées à la lecture* (M2-02). Fonctionne, au prix d'un appariement par
  identité de tableau et d'un ordre reconstruit.
- *C — Une liste par interaction, dans l'état.* Un seul ordre, celui des ajouts, lu avec le reste
  de la photographie.

### Décision

**B pour les éphémères, C pour les refus.** Six points en découlent. Dans la suite, « § N »
désigne une section de cet amendement, « § N de l'ADR » une section du texte initial.

#### 1. Deux dictionnaires de messages

`_messages` garde les messages de salon ; `_ephemeralMessages` les messages d'interaction qui
portent le drapeau 64 : réponse d'un callback 4 ou 5, et followup éphémère (M2-03). Même entité,
même verrou, même espace d'IDs : un ID n'est jamais dans les deux.

- **La place d'un message est fixée à sa création.** Le drapeau 64 ne change pas ensuite
  (l. 479) : ni `PATCH`, ni le premier followup après un `defer`, qui édite le message en attente
  là où il est, ne déplacent un message d'un dictionnaire à l'autre.
- **Un éphémère n'entre pas dans le salon.** Il n'est ni dans l'index des messages du salon, ni
  dans `last_message_id`, ni dans les pins. Les opérations par salon n'ont donc aucun cas
  particulier : pour elles, cet ID n'existe pas.
- **Invariant** : tout message, dans l'un ou l'autre dictionnaire, a son salon dans l'état.

#### 2. Visibilité

| Lecteur | Message éphémère |
| --- | --- |
| Routes de salon (`/channels/{channel_id}/messages…`, pins, réactions, lot) | inconnu : 404 `10008` ; absent des listes |
| Routes à jeton | lu, modifié, supprimé, si c'est un message de l'interaction du jeton |
| `InteractionResult` | visible : `Response`, `Followups` |
| Requête de composant (M2-05) | par son destinataire seul (§ 1 de l'ADR) |
| Gateway | **dispatché au bot**, voir ci-dessous |

Un jeton ne lit que les messages de son interaction : tout autre `message_id` lui est inconnu
(404 `10008`), qu'il soit éphémère ou non (l. 426 ; code : hypothèse).

**Gateway : la règle du § 5 de l'ADR est corrigée.** Elle disait « pas de dispatch au bot »,
d'après une observation que rien ne sourçait. Les docs épinglées disent le contraire, et la
référence est Discord : le bot reçoit ses propres messages éphémères, sous l'intent
`DIRECT_MESSAGES`, sans `guild_id` ni `member`.

- **L'état ne change pas.** Les faits `MessageCreated`, `MessageEdited` (le `MessageUpdated` du
  § 6 de l'ADR) et `MessageDeleted` d'un éphémère sont publiés comme avant. La photographie porte
  déjà le drapeau 64 ; M2-03 ajoute à `MessageDeleted`, qui ne porte que des IDs, de quoi
  reconnaître un éphémère.
- **M3-03 met en forme au lieu d'écarter** : intent `DIRECT_MESSAGES` même dans une guilde,
  `guild_id` et `member` omis.
- **Documenté pour `MESSAGE_CREATE` et `MESSAGE_UPDATE`.** L'avertissement de la l. 1127 ouvre
  toute la section « Messages », et `MESSAGE_UPDATE` porte « the same extra fields as
  MESSAGE_CREATE » (l. 1146).
- **Hypothèses.** Seul `MESSAGE_DELETE` est une extension : la doc ne dit ni qu'il est envoyé pour
  un éphémère, ni que son `guild_id` est omis ; le fake lui applique la même règle. Sans
  `guild_id`, le dispatch va au shard 0, comme tout dispatch sans guilde
  ([ADR 0009](0009-gateway-fake.md)).

#### 3. Purge avec le salon

**Retirer un salon de l'état retire ses messages des deux dictionnaires, dans le même commit.**

- **Une seule fonction interne retire un salon** (`RemoveChannelUnderLock`, nom indicatif), et
  tous les chemins y passent : suppression d'un salon de guilde ([ADR 0013](0013-channel-hierarchy-and-types.md),
  § 3) ; départ du bot d'un group DM, par `DELETE /channels/{channel_id}` ou par
  `DELETE …/recipients/{user_id}` ([ADR 0014](0014-private-channels-dm-and-group-dm.md), § 4) ;
  plus tard un thread (M4-REST-01) et toute suppression de guilde, salon par salon.
- **La fonction de retrait ne publie aucun fait** : elle retire, l'appelant choisit ce qu'il
  publie. Pour un salon supprimé ou un group DM quitté, c'est le `ChannelDeleted` déjà publié.
  Pour une guilde supprimée, rien de plus par salon : Discord n'envoie que `GUILD_DELETE`.
- **Aucun fait par message**, public ou éphémère : c'est la règle de l'ADR 0013. Aucun dispatch
  n'en découle.
- **Ce qui ne purge rien** : fermer un DM 1:1 (le salon reste), le départ ou l'expulsion du bot
  d'une guilde (la guilde et ses salons restent, amendement 04B), le départ ou le ban de
  l'utilisateur, l'expiration du jeton, la suppression en lot et la purge d'un ban (elles ne
  voient pas les éphémères).
- **L'interaction reste**, comme le veut le § 6 de l'ADR, avec les IDs de ses messages. Ces IDs
  ne désignent plus rien : `Response` vaut `null` et `Followups` ne liste que les messages
  existants. `Callback`, `Modal`, `AutocompleteChoices`, `RejectedCallbacks` et `Requests` ne
  changent pas. Une réponse **publique** partie avec son salon se lit déjà ainsi : après la purge,
  les deux cas ne se distinguent plus.
- **Réveil.** Ce commit est un changement observable pour toute interaction dont c'est le salon :
  leurs attentes `WaitForAsync` sont réveillées.
- **Requêtes.** Un composant d'un message purgé, ou `ModalSubmit(opened)` quand le salon a
  disparu, lève `InvalidOperationException` : référence absente (§ 1 de l'ADR).

*Rejeté : garder les éphémères orphelins* (M2-02). Un message dont le salon n'existe plus n'a de
sens pour aucun lecteur, et l'invariant du § 1 devrait souffrir une exception. *Rejeté : un
`MessageDeleted` par éphémère purgé.* Les messages publics du salon n'en ont pas.

#### 4. Routes à jeton quand le salon a disparu

Les contrôles du § 5 de l'ADR passent d'abord, dans leur ordre : jeton jamais émis ou expiré
(`50027`), puis réponse initiale absente (`10015`). Viennent ensuite :

| Route | Salon de l'interaction disparu |
| --- | --- |
| `GET`, `PATCH`, `DELETE /webhooks/{webhook_id}/{webhook_token}/messages/@original` | 404 `10008` |
| `GET`, `PATCH`, `DELETE /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}` | 404 `10008` |
| `POST /webhooks/{webhook_id}/{webhook_token}` (followup) | 404 `10003`, premier followup après un `defer` compris |

- **`10008` pour une route qui nomme un message.** Le message n'existe plus : c'est la ligne
  « réponse originale absente » du § 5 de l'ADR, sans cas nouveau. Les handlers de M2-03
  cherchent le message, ne le trouvent pas, et n'ont pas à savoir pourquoi. Une réponse publique
  partie avec son salon reçoit la même réponse. C'est aussi ce que fait fauxcord.
- **`10003` pour un followup.** Ce qui manque est le salon où créer le message. Les callbacks 4
  et 5 répondent déjà ainsi (M2-02, UR-041 point 5) : une seule règle, « créer un message dans un
  salon disparu ⇒ `10003` ». Le salon est contrôlé avant le message en attente d'un `defer`.

**Ce sont des hypothèses** : aucune source ne tranche (point utilisateur `test-manuel`). Discord
pourrait aussi garder l'éphémère après la suppression du salon et répondre 200 ; la purge est
alors un choix du fake (UR-040), pas un comportement observé.

*Rejeté : `10003` partout,* si Discord résout le salon avant le message. Plausible, mais six
routes y gagneraient un contrôle pour un code que rien ne documente. *Rejeté : `10015`,* par
analogie avec un webhook de salon, qui disparaît avec lui : le webhook d'une interaction est
l'application (`webhook.mdx:49`), et `10015` reste réservé à l'interaction sans réponse initiale.

#### 5. Refus de réponse initiale : une liste dans l'état

Chaque interaction garde, dans l'ordre, **toutes** ses tentatives de réponse initiale refusées.

**Ce qui est gardé.**

| Donnée | Refus décidé par une règle d'état | Refus avant l'état |
| --- | --- | --- |
| Type de callback | le type validé | le type lu avec indulgence, `null` s'il est illisible |
| Erreur | la **raison** (`InteractionCallbackRefusal`) | le statut HTTP et le code de la réponse |
| Entrée | REST ou inline | REST ou inline |
| `Elapsed` | le `Δ` que la règle a comparé | instant de l'enregistrement − création |

Pour un refus d'état, statut et code sont tirés de la raison à la lecture, par la table qui
construit déjà la réponse REST (`InteractionCallbackRefusals`) : le résultat ne peut pas dire
autre chose que la réponse faite au bot, et l'état continue d'ignorer le catalogue d'erreurs.
`AttemptKey` disparaît.

**Qui écrit.** Celui qui décide du refus, quand il le décide, toujours sous le verrou de l'état
et **avant** que la main revienne au bot :

| Refus | Écrit par |
| --- | --- |
| Règle du § 5 de l'ADR : `10062`, `40060`, type interdit, `10003`, `10008` | la mutation `RespondToInteraction`, dans la prise de verrou qui a comparé |
| Entrée REST, avant le handler : validation structurelle, effet `Intercept` (erreur, 429) | le pipeline, à l'étape 6 de l'ADR 0005, **avant** d'ajouter la tentative au journal |
| Entrée inline, validation structurelle | l'entrée inline |

- Le pipeline n'écrit que si le handler n'a pas été appelé : une tentative n'est jamais comptée
  deux fois. Son instant est celui qu'il lit une fois pour l'entrée du journal.
- La route accepte l'anonyme (ADR 0005, étape 2) : aucun refus d'authentification.
- Rien n'est écrit pour une interaction que ce fake n'a pas créée, ni pour une faute locale ou
  une annulation : comme avant.
- Les voies Gateway (M3-08) et HTTP (M5-02) n'ajoutent aucun écrivain : l'une répond par la route
  REST, l'autre par l'entrée inline.

**Une observation, pas une ressource.** L'ADR 0003 veut qu'un refus ne laisse ni écriture visible
ni notification. Cela reste vrai de tout ce que Discord détiendrait : ni acquittement, ni
message, ni fait, ni numéro de changement. La liste est d'une autre nature, une **observation de
test** rangée à côté de l'interaction :

- aucun handler de `Rest/` ni la Gateway ne la lit ; seule la photographie la rend ;
- elle ne décide d'aucune règle : un second callback est refusé parce que l'interaction est
  acquittée, jamais parce qu'un refus est noté ;
- son ajout ne publie aucun `StateChange`.

**Pas de borne.** Une entrée par tentative refusée, pour la vie du fake, comme l'interaction et
comme le journal, qui garde déjà le corps de chaque tentative REST. Tronquer ferait mentir un
test qui compte les refus.

**Lecture.** `RejectedCallbacks` est la copie de cette liste, prise dans la même prise de verrou
que `Callback`, `Response`, `Followups`, `Modal` et `AutocompleteChoices`. Ni le journal ni
l'horloge ne sont lus pour elle. L'ordre est celui des ajouts, entrées REST et inline confondues.

**Cohérence d'une photographie.** Elle lit d'abord le journal (`Requests`), puis l'état en une
fois. Un commit et un refus précèdent toujours l'entrée de journal de leur requête : tout ce que
`Requests` montre a donc déjà son effet dans le reste. Une requête de callback refusée visible
dans `Requests` a son refus dans `RejectedCallbacks`. L'inverse n'est pas garanti : un refus peut
précéder d'un instant sa requête.

**`WaitForAsync`.** Trois sources de réveil, inchangées en nombre : un commit qui touche
l'interaction ou un de ses messages (dont le retrait de son salon, § 3), un refus ajouté, une
requête rattachée ajoutée au journal. Les deux premières viennent maintenant de l'état, sous le
même verrou que la photographie. Le signal est toujours armé avant la photographie et levé après
le relâchement du verrou.

> **[Amendement 07C](#amendement-07c--moment-du-réveil-des-attentes) (accepté, 2026-12-03).** Le
> signal est levé **sous** le verrou de l'état, avec des continuations asynchrones, et non après
> son relâchement. Il reste armé avant la photographie.

*Rejeté : faire écrire tous les refus par les entrées,* la mutation n'écrivant plus rien. Chaque
refus aurait alors statut et code, sans raison à traduire, mais l'entrée REST aurait deux
écrivains (le handler et le pipeline), et le `Δ` comparé devrait sortir de la mutation pour y
revenir.

#### 6. `InteractionCallbackSnapshot.Entry`

Le membre est **public**, de type `InteractionCallbackEntry` : l'énumération que
`RejectedInteractionCallback.Entry` expose déjà. Il dit par où la réponse acceptée est arrivée.

- **Utile au transport `Http`.** Un bot HTTP peut répondre inline ou par la route REST (§ 3 de
  l'ADR) ; en production, la seconde demande un 202 sans corps. `Callback.Entry` permet d'affirmer
  laquelle le bot a prise.
- **Distinct du transport.** `InteractionTransport` dit comment l'interaction a été livrée,
  `Entry` par où la réponse est revenue : `Http` et `Rest` peuvent aller ensemble.

*Rejeté : `IsInline`,* asymétrique avec `RejectedInteractionCallback`. *Rejeté : le nommer
`Transport`,* qui confondrait les deux notions.

### API publique proposée

Aucune signature ne change. Un membre est consigné, et deux remarques XML sont réécrites.

```csharp
// InteractionCallbackSnapshot
/// <summary>Gets the entry that received the response: the REST callback route, or the inline body of an HTTP interaction.</summary>
/// <remarks>
/// Independent of <see cref="InteractionExecutionOptions.Transport"/>: an interaction delivered as to an HTTP bot may
/// still be answered through the REST callback route, and is then reported as <see cref="InteractionCallbackEntry.Rest"/>.
/// </remarks>
public InteractionCallbackEntry Entry { get; }

// InteractionResult
/// <summary>Provides a detached snapshot of what an interaction produced, as the invoking user sees it (ephemeral messages included).</summary>
/// <remarks>
/// <see cref="Requests"/> is read in the REST journal first; every other member is then read in the fake's state in one step.
/// A request listed in <see cref="Requests"/> therefore already shows its effect in the other members.
/// A message deleted with its channel is no longer listed. Nothing changes once the snapshot is taken.
/// </remarks>
public sealed class InteractionResult

/// <summary>Gets the refused initial response attempts, in the order the fake refused them.</summary>
/// <remarks>
/// Kept with the interaction for the life of the fake, whichever entry received the attempt. Through REST: every attempt on the
/// callback route for this interaction ID that received an error, refusals of validation and <see cref="RestEffect"/> interceptions
/// included; such an attempt is also in <see cref="Requests"/>. Inline: every refused inline body (an HTTP bot is never told).
/// A second inline response, which throws <see cref="InvalidOperationException"/> locally, is not an attempt.
/// </remarks>
public IReadOnlyList<RejectedInteractionCallback> RejectedCallbacks { get; }
```

Squelette **interne** indicatif :

```csharp
/// <summary>A refused initial response, kept with its interaction as a test observation.</summary>
/// <param name="Type">The attempted callback type, or null when none could be read.</param>
/// <param name="Reason">The rule of the state that refused, or null when the attempt never reached the state.</param>
/// <param name="Status">The HTTP status answered before the state was reached; unused when Reason is set.</param>
/// <param name="Code">The Discord JSON code answered before the state was reached, or zero; unused when Reason is set.</param>
internal sealed record InteractionCallbackRefusalRecord(
    int? Type, InteractionCallbackEntry Entry, TimeSpan Elapsed,
    InteractionCallbackRefusal? Reason, HttpStatusCode Status, int Code);

// FakeDiscordState
/// <summary>Keeps, with its interaction, an initial response refused before the state was reached. Publishes no change.</summary>
/// <returns>false when this fake never created the interaction: nothing is kept.</returns>
internal bool RecordInteractionCallbackRefusal(ulong interactionId, int? type, HttpStatusCode status, int code,
    InteractionCallbackEntry entry, DateTimeOffset at);

/// <summary>Removes a channel with its messages, ephemeral ones included. Call only under the lock.</summary>
private void RemoveChannelUnderLock(ChannelEntity channel);
```

Exemple d'usage dans un test (pseudo-code) :

```csharp
async Task DeleteChannel_EphemeralResponse_LeavesWithTheChannel()
{
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test");
    var ticket = guild.TextChannel("ticket-42");
    var alice = guild.Member("alice");
    using var rest = discord.CreateRestClient();

    Interaction kept = null!;
    var closing = await discord.Interactions.SlashCommand("close", alice, ticket.Id).ExecuteAsync(i =>
    {
        kept = i;
        return i.SendResponseAsync(InteractionCallback.Message(new() { Content = "Closing…", Flags = MessageFlags.Ephemeral }));
    });
    Assert.True(closing.Callback!.IsEphemeral);
    Assert.Equal(InteractionCallbackEntry.Rest, closing.Callback.Entry);
    Assert.NotNull(closing.Response);

    await rest.DeleteChannelAsync(ticket.Id);

    var after = discord.Interactions.GetResult(closing.InteractionId);
    Assert.NotNull(after.Callback);                 // the interaction and its acknowledgement stay
    Assert.Null(after.Response);                    // the ephemeral message left with its channel

    var read = await Assert.ThrowsAsync<RestException>(() => kept.GetResponseAsync());
    Assert.Equal((HttpStatusCode.NotFound, 10008), (read.StatusCode, read.Error!.Code));
    var followup = await Assert.ThrowsAsync<RestException>(() => kept.SendFollowupMessageAsync("done"));
    Assert.Equal((HttpStatusCode.NotFound, 10003), (followup.StatusCode, followup.Error!.Code));
}
```

Refus des deux entrées, dans l'ordre où ils ont eu lieu (même seed, `general` est un salon) :

```csharp
discord.Rest.Intercept("POST /interactions/{interaction_id}/{interaction_token}/callback",
    RestEffect.Error(HttpStatusCode.Forbidden, 50001));

var http = new InteractionExecutionOptions { Transport = InteractionTransport.Http };
var result = await discord.Interactions.SlashCommand("ping", alice, general.Id).ExecuteAsync(async i =>
{
    await Assert.ThrowsAsync<RestException>(() => rest.SendInteractionResponseAsync(i.Id, i.Token, InteractionCallback.Message("a")));
    await i.SendResponseAsync(InteractionCallback.ModifyMessage(m => m.Content = "b"));   // inline, not allowed for a command
    await rest.SendInteractionResponseAsync(i.Id, i.Token, InteractionCallback.Message("c"));
}, http);

Assert.Equal([InteractionCallbackEntry.Rest, InteractionCallbackEntry.Inline], result.RejectedCallbacks.Select(r => r.Entry));
Assert.Equal(InteractionCallbackEntry.Rest, result.Callback!.Entry);  // an HTTP bot that answered through REST
Assert.Equal(2, result.Requests.Count);                               // the inline attempt is not a REST request
```

### Conséquences

- Une route de salon ne peut plus montrer un éphémère par oubli, et aucun message ne survit à son
  salon. Le prix : deux dictionnaires à garder cohérents, donc une seule fonction de retrait de
  salon, imposée à tout chemin futur.
- `RejectedCallbacks` a une source et un ordre exacts. Le prix : l'état porte une liste que
  Discord n'a pas, tenue à l'écart par les trois règles du § 5, et le pipeline REST connaît la
  route de callback à l'étape 6, où il devait déjà rattacher la requête à son interaction (§ 2 de
  l'ADR).
- Pour un test, deux effets visibles : l'ordre entre refus REST et inline devient exact, et un
  message parti avec son salon disparaît du résultat. Aucune signature ne bouge.
- La correction du § 2 ne coûte rien aujourd'hui : M3-03 n'est pas commencée. Elle évite d'y
  écrire un filtre que les docs contredisent.

**Tests attendus.**

- Purge : les trois chemins actuels du § 3 (salon de guilde, group DM quitté par l'une ou l'autre
  route) ; un `ChannelDeleted` et aucun fait de message ; `Response` nulle ensuite, pour une
  réponse éphémère comme publique ; un DM fermé ne purge rien.
- Routes à jeton après la purge : le tableau du § 4, pour `@original` et pour un followup (M2-03).
- Refus : un par étape (validation, interception, chaque règle d'état) et par entrée ;
  jamais deux pour une tentative ; ordre REST et inline mêlés ; `Elapsed` selon le tableau du
  § 5 ; rien pour une interaction inconnue.
- Garde d'architecture : aucun handler de `Rest/` ne lit la liste des refus.

**Tâches à créer.**

- `M2-16` — état et pipeline — rest-implementer — M2-ADR-07B.
  `State/FakeDiscordState.{Channels,PrivateChannels}.cs` : fonction unique de retrait d'un salon,
  qui purge aussi `_ephemeralMessages`. `State/{Interactions,FakeDiscordState.Interactions}.cs` :
  forme du refus gardé, opération `RecordInteractionCallbackRefusal`. `Rest/{RestPipeline,RestAttempt}.cs` :
  écriture du refus à l'étape 6, avant le journal, quand le handler n'a pas été appelé. Tests
  `State/`, `Rest/Channels/`, `Rest/Interactions/`. Le changement est **additif** : `AttemptKey`
  reste jusqu'à M2-17, `RejectedCallbacks` lit encore ses trois sources, et le build reste vert
  sans toucher à `Interactions/`.
  - *Suggestion d'implémentation, pas une règle :* porter l'écriture par un crochet de la liaison
    de route (`RouteBinding`), que le pipeline appelle à l'étape 6, plutôt que par un template de
    callback codé en dur dans `RestPipeline`. La lecture indulgente du type reste dans
    `Rest/Routes/Interactions/`.
  - Parité : notes de `DELETE /channels/{channel_id}` et de
    `DELETE /channels/{channel_id}/recipients/{user_id}` dans `rest.md` ; `rule:ephemeral` dans
    `interactions.md` si besoin.
- `M2-17` — lecture et nettoyage — interactions-implementer — M2-16.
  `Interactions/FakeDiscordInteractions.cs` :
  `RejectedCallbacks` lu dans l'état seul, refus inline de validation écrit par l'opération d'état,
  suppression de `_inlineRejections`, de `CollectRejections` et d'`AttemptKey`
  (`State/Interactions.cs`, `Rest/Routes/Interactions/`). `Interactions/InteractionExecution.cs` :
  remarques XML ci-dessus. Skill `fake-interaction`, note de `rule:rejected-callbacks`.
- `PAR-ERR-06` — confirmer contre Discord les réponses du § 4 et le sort d'un éphémère quand son
  salon est supprimé ; d'ici là, notes « à confirmer » sur `rule:original-response`,
  `rule:followups`, `rule:ephemeral`, `10003` et `10008` — parity-auditor — M2-03.
- `PAR-GW-04` — `gateway.md` : `MESSAGE_CREATE`, `MESSAGE_UPDATE` et `MESSAGE_DELETE` d'un
  éphémère (intent `DIRECT_MESSAGES`, ni `guild_id` ni `member`) ; corriger la note de
  `rule:ephemeral` et celle de la route de callback dans `rest.md`, qui annoncent un filtre —
  parity-auditor — M2-ADR-07B.

**Tâches impactées.**

- **M2-03** dépend de **M2-17**. Elle livre les routes à jeton sur les deux dictionnaires, avec le
  contrôle « message de cette interaction » ; le followup éphémère dans `_ephemeralMessages` ; les
  réponses du § 4 ; l'indicateur d'éphémère sur `MessageDeleted` ; la photographie qui lit le
  journal avant l'état ; les réveils de `WaitForAsync`, dont celui du retrait d'un salon.
- **M2-05** : un composant se cherche dans les deux dictionnaires.
- **M3-03** : mettre en forme les faits d'un éphémère au lieu de les écarter (§ 2). Sa ligne de
  roadmap dit encore « ne pas dispatcher ».
- **M4-REST-01** et toute suppression de guilde : passer par la fonction de retrait du § 3.
- **M5-02** : l'entrée inline écrit ses refus par la même opération.
- **M2-14** : `Callback.Entry` est disponible pour les assertions.
- **PAR-ERR-01** et UR-005 : le dernier point, « absent des dispatchs », est contredit par les
  docs ; il devient « reçu sous `DIRECT_MESSAGES`, sans `guild_id` ».

**Parité.** Aucune matrice modifiée par cet amendement. Lignes à ajuster par les tâches
ci-dessus : `rule:ephemeral`, `rule:original-response`, `rule:followups`, `rule:rejected-callbacks`
dans `interactions.md` ; `DELETE /channels/{channel_id}`, la route de callback et les routes
`/webhooks/{webhook_id}/{webhook_token}…` dans `rest.md` ; `MESSAGE_CREATE`, `MESSAGE_UPDATE` et
`MESSAGE_DELETE` dans `gateway.md` ; `10003` et `10008` dans `errors.md`. Elles restent 🟡 tant
que les hypothèses des § 2 et § 4 ne sont pas confirmées.

---

## Amendement 07C — Moment du réveil des attentes

- **Statut** : Accepté
- **Date** : 2026-12-03
- **Auteur** : agent `architect`
- **Tâche** : M2-ADR-07C (suite de la revue de M2-17)

### Contexte

Deux passages disent que le signal de réveil d'une attente est levé **après** le relâchement du
verrou de l'état : le § 6 de l'ADR (« Barrières ») et le § 5 de l'amendement 07B
(« `WaitForAsync` »). M2-17 l'a livré autrement, et sa revue l'a accepté : le signal est levé
**sous** le verrou. Cet amendement consigne l'écart et dit pourquoi les garanties sont les mêmes.

État du code à `052d42c` :

- **Un signal par fake.** `FakeDiscordState._interactionsObserved` est un `TaskCompletionSource`
  créé avec `TaskCreationOptions.RunContinuationsAsynchronously`, par une seule fabrique
  (`NewInteractionObservation`, `State/FakeDiscordState.Interactions.cs`).
- **Armement.** `GetInteractionOutcome(id, out Task changed)` rend la tâche du signal courant et
  la photographie dans la même prise de verrou, la tâche d'abord.
- **Levée.** `SignalInteractionsObservedUnderLock()` remplace le signal par un neuf, puis complète
  l'ancien, sous le verrou. Trois mutations l'appellent : `RespondToInteraction`, dès que
  l'interaction est trouvée, donc avant d'appliquer les règles et d'écrire, que la réponse soit
  acceptée ou refusée ; `RecordInteractionCallbackRefusal` ; `RemoveChannelUnderLock`
  (`State/FakeDiscordState.Channels.cs`).
- **Attente.** `FakeDiscordInteractions.WaitForAsync` boucle : photographie, condition, `await` du
  signal. La condition est appelée hors de tout verrou du fake.
- **Verrou.** C'est un `System.Threading.Lock` (`State/FakeDiscordState.cs:17`), réentrant.

Précédent : l'ADR 0003 écrit déjà le flux de la Gateway « par `TryWrite` sous le même verrou, sans
continuation synchrone ».

### Options

- *A — Lever après le relâchement* (texte initial). Chaque mutation note qu'elle doit réveiller,
  sort du verrou, puis lève. `RespondToInteraction` a une dizaine de sorties, et
  `RemoveChannelUnderLock` est appelée au milieu d'autres mutations (suppression d'un salon, départ
  d'un group DM) : chaque chemin devrait porter cette note jusqu'à la sortie de son verrou. Un
  chemin oublié est un réveil perdu, donc un test bloqué jusqu'à son annulation, sans diagnostic.
- *B — Lever sous le verrou, avec des continuations asynchrones* (M2-17). Une fonction privée,
  appelée là où le changement se décide. La sûreté tient à une option de création du signal.

### Décision

**B.** Le texte initial visait deux garanties : aucun réveil perdu, et aucun code du test sous le
verrou. Les deux sont tenues.

1. **Levé sous le verrou.** La mutation qui change ce qu'une photographie montre lève le signal
   dans sa prise de verrou, à n'importe quel moment de celle-ci, y compris avant d'écrire.
   Remplacement et levée vont ensemble : la photographie suivante arme le signal neuf.
2. **Aucun code d'un waiter sous le verrou.** Le signal est créé avec
   `RunContinuationsAsynchronously` : le compléter met les continuations en file et rend la main.
   Ni la condition du test ni la suite de `WaitForAsync` ne s'exécutent sur le thread qui lève.
   Sous le verrou, lever coûte une allocation et une mise en file.
3. **Jamais d'état intermédiaire.** Un waiter réveillé reprend le verrou pour sa photographie : il
   attend donc la fin de la mutation qui l'a réveillé, et voit son commit entier. C'est ce qui
   permet de lever avant d'écrire.
4. **Aucun réveil perdu.** Le signal est armé avant la lecture, et le verrou sépare la
   photographie des mutations. Un changement est donc soit dans la photographie, soit postérieur à
   elle ; le premier changement postérieur complète le signal que le waiter tient.
5. **L'option est l'invariant.** Tout signal de réveil passe par la fabrique unique. Sans
   l'option, le verrou étant réentrant, la continuation ne se bloquerait pas : elle lirait l'état
   au milieu de la mutation et exécuterait la condition du test dans l'appel REST du bot.

**Un signal pour tout le fake.** Le § 6 de l'ADR parlait « des signaux armés », un par attente.
M2-17 n'en tient qu'un, partagé : un waiter est aussi réveillé par le changement d'une autre
interaction. Il reprend alors une photographie et réévalue sa condition. Le contrat ne change
pas : la condition est réévaluée **au moins** après chaque changement observable de son
interaction, et peut l'être plus souvent, ce que le § 4 de l'ADR prévoit déjà pour une requête qui
réveille deux fois.

*Rejeté : un signal par interaction.* Il faudrait une table de signaux, et le retrait d'un salon
devrait retrouver les interactions de ce salon. Le gain est une photographie évitée.

**Sources de réveil à venir (M2-03).** Les routes à jeton et les commits des routes de salon sur
un message d'interaction sont des mutations d'état : elles appellent la même fonction, sous le
verrou. Le journal n'est pas sous ce verrou, et la photographie le lira **avant** l'état (§ 5 de
l'amendement 07B). Deux règles valent pour lui, quel que soit le mécanisme retenu :

- le signal est armé avant la lecture de **chaque** source qu'il garde. Armé dans la prise de
  verrou de l'état, il ne couvre pas un ajout au journal fait entre la lecture du journal et
  cette prise de verrou ;
- le compléter n'exécute jamais le code d'un waiter : continuations asynchrones, qu'il soit levé
  sous un verrou ou hors de tout verrou.

La seconde règle vaut aussi pour l'échec des attentes au `DisposeAsync`. Le moment où le journal
lève son signal, sous son verrou ou après, n'est pas fixé ici.

### API publique proposée

Aucune signature ne change, ni aucun contrat : `WaitForAsync` et `GetResult` gardent ceux du § 4
de l'ADR. Rien de public ne dit quand le signal est levé.

Ce que le test voit (pseudo-code) :

```csharp
async Task WaitForAsync_ResponseSentInBackground_SeesTheWholeCommit()
{
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test");
    var general = guild.TextChannel("general");
    var alice = guild.Member("alice");

    var report = await discord.Interactions.SlashCommand("report", alice, general.Id).ExecuteAsync(i =>
    {
        _ = Task.Run(() => i.SendResponseAsync(InteractionCallback.Message("done")));   // not awaited by the bot
        return Task.CompletedTask;
    });

    // The signal is raised under the lock, before the mutation writes. The condition still runs outside the lock, on a
    // snapshot taken once the commit is complete: the acknowledgement never shows without its message.
    var shown = await discord.Interactions.WaitForAsync(report.InteractionId,
        r => r.Callback is not null, TestContext.Current.CancellationToken);
    Assert.Equal("done", shown.Response!.Content);
}
```

### Conséquences

- Une seule ligne à écrire, là où le changement se décide. Une mutation future peut encore
  l'oublier, mais l'oubli se voit à la lecture de la mutation, et un test de réveil par source le
  détecte.
- Le prix : la sûreté dépend d'une option de création que le système de types n'impose pas. Elle
  est tenue par la fabrique unique et par le test demandé ci-dessous.
- Comme dans le texte initial, une attente n'est pas terminée au retour de l'appel qui l'a
  réveillée : sa suite passe par la file. Le test attend la tâche de `WaitForAsync`, il ne lit
  pas `IsCompleted` juste après le geste.

**Tests.** Les réveils sont prouvés par `RejectedCallbacksTests.WaitForAsync_*` (refus des trois
sources, retrait d'un salon, condition déjà vraie, annulation). Aucun test ne prouve que la
condition s'exécute hors de l'appel qui réveille : c'est `M2-18`.

**Tâches à créer.**

- `M2-18` — interactions-implementer — M2-03 (mêmes fichiers). Test de `Interactions/` : une
  condition qui, à sa réévaluation, ne rend la main qu'une fois revenu l'appel REST du bot ; avec
  une continuation synchrone, cet appel ne reviendrait pas. Garde d'`Architecture/` : dans `src/`,
  tout `TaskCompletionSource` est créé avec `RunContinuationsAsynchronously`.

**Tâches impactées.**

- **M2-03** : ses nouvelles sources de réveil suivent les deux règles ci-dessus. La skill
  `fake-interaction` décrit déjà la levée sous le verrou : rien à y changer.

**Parité.** Aucune ligne concernée, aucune matrice modifiée : le moment du réveil n'est pas un
comportement de Discord.
