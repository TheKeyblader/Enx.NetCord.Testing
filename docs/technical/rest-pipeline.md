# Pipeline REST — conception interne

> Domaine : `src/Enx.NetCord.Testing/Rest/**`, `Recording/**` (côté REST) et `Serialization/**`.
> Tenu par le `rest-implementer` ([règles](README.md)). Lecture et écriture JSON : « Sérialisation ». Le « pourquoi » est dans
> l'[ADR 0005](../adr/0005-rest-routing-and-pipeline.md) (table de routes, pipeline, interception)
> et ses amendements 05C (portée) et 05I (ordre de la portée et de la validation), l'[ADR 0004](../adr/0004-fake-discord-public-api.md)
> (journal public) et l'[ADR 0006](../adr/0006-wire-serialization.md) (sérialisation).
> Ce que chaque route valide, dans quel ordre et avec quels messages :
> [`rest-validation.md`](rest-validation.md). Le modèle d'état : [`state.md`](state.md).

## Types et fichiers

| Type | Fichier (`Rest/`) | Rôle |
| --- | --- | --- |
| `FakeRestRequestHandler` | `FakeRestRequestHandler.cs` | l'`IRestRequestHandler` d'**un** client NetCord : garde ses en-têtes par défaut, délègue au pipeline |
| `RestClientFactory` | `RestClientFactory.cs` | `CreateConfiguration` : la `RestClientConfiguration` de tout client du fake, REST ou Gateway (hôte sentinelle, handler neuf, `NoWaitRateLimitManager` neuf) ; de celle de l'appelant, non modifiée, seuls `Version`, `DefaultRequestProperties` et `Logger` sont repris, ce dernier remplacé par le journal de repli quand il manque ([`gateway.md`](gateway.md), « Journal du client ») ; le client est construit par son appelant |
| `RestPipelineContext` | `RestPipelineContext.cs` | ce que partagent tous les clients d'un fake : table de routes, état, identités, mode des routes non implémentées, journal, hôte, registre d'interception |
| `RestPipeline` | `RestPipeline.cs` | une tentative de transport, de l'URI à l'entrée de journal |
| `RestRequestParser`, `ParsedRequestTarget` | `RestRequestParser.cs` | découpe l'URI absolue de NetCord |
| `RouteTable`, `RouteEntry`, `RouteResolution` | `RouteTable.cs`, `RouteEntry.cs`, `RouteResolution.cs` | inventaire, liaisons, résolution |
| `RouteOperation`, `RouteSecurity` | `RouteOperation.cs`, `RouteSecurity.cs` | une opération inventoriée et ses alternatives d'authentification |
| `RouteInventory` | `RouteInventory.g.cs`, `RouteInventoryAll.cs` | opérations de la spec épinglée (généré) et leur réunion avec `NetCordOnlyRoutes` |
| `RouteBinding`, `RestRouteHandler`, `RestQueryReader`, `RestRefusalRecorder`, `RestInteractionAttacher` | `RouteBinding.cs` | liaison d'un handler à une clé `METHOD /template`, avec ses crochets facultatifs |
| `RouteScope`, `ResolvedRouteScope` | `RouteScope.cs` | portée déclarée par une liaison, portée résolue |
| `RestRoutes` | `RestRoutes.cs` | la liste des liaisons de toutes les familles (`Routes/<Domaine>/<Domaine>Routes.Bindings`) |
| `RestCaller`, `IRestIdentityResolver`, `BotIdentityResolver` | `RestCaller.cs` | identité de l'appelant |
| `FakeRestRequest`, `RestRequestBody`, `RestMultipart` | fichiers du même nom | requête détachée remise au validateur et au handler |
| `RestJson` | `Rest/RestJson.cs` | seul analyseur du JSON qui traverse le transport : corps de requête (routes, mémoire des refus), corps de requête et de réponse (journal) |
| `RestRequestValidator`, `RestValidation` | `RestValidation.cs` | validateur d'une opération et son résultat |
| `RestResult`, `FakeRestResponse` | fichiers du même nom | résultat d'un handler, réponse avant matérialisation |
| `DiscordError` | `DiscordError.cs` | catalogue des erreurs Discord |
| `FakeDiscordRest`, `RestEffect`, `RestInterceptionRegistry` | fichiers du même nom | interception (API publique et registre) |
| `RateLimitHeaders`, `NoWaitRateLimitManager` | fichiers du même nom | en-têtes de quota, gestionnaire NetCord sans attente |
| `RestAttempt`, `RestJournal`, `RestRedaction` | fichiers du même nom | entrée de journal interne, journal, masquage |

## Table de routes

- **Inventaire.** `RouteInventory.Specification` est généré par `tools/generate-route-inventory.py`
  depuis la spec épinglée (`RouteInventory.SpecificationCommit`) : méthode, template,
  `operationId`, `RouteSecurity`. `NetCordOnlyRoutes.All` ajoute à la main les routes que NetCord
  appelle hors spec (source NetCord en commentaire, justification dans
  [`docs/parity/rest.md`](../parity/rest.md)). `RouteInventory.All` réunit les deux ;
  `RouteInventory.IsSnowflakeParameter` dit si la spec type un paramètre de chemin en Snowflake.
- **Liaisons.** Chaque famille expose `Bindings` ; `RestRoutes.Bindings` les concatène, sans
  découverte par réflexion. `RouteBinding.Of(key, handler, validator, refusalRecorder, scope,
  interactionAttacher, queryReader)` crée une liaison à handler synchrone ; tout ce qui suit le handler est facultatif.
- **Construction.** `RouteTable.Default` (paresseux) appelle `RouteTable.Create(RouteInventory.All,
  RestRoutes.Bindings)`, qui lève `RouteTableException` si `RouteTable.Validate` rend un problème :
  méthode qui n'est pas en majuscules, template invalide (segment vide, littéral et paramètre mêlés,
  paramètre répété), opération en double, deux templates qui ne diffèrent que par le nom de leurs
  paramètres, liaison sans entrée d'inventaire, liaison en double, portée dont le paramètre
  n'est pas dans le template ou n'est pas un Snowflake (le pas 2 bis a ne le lirait pas), lecteur de query sur
  une liaison sans portée (il ne s'exécuterait pas).
- **Entrée.** `RouteEntry` porte l'opération, le handler (`null` si le fake n'implémente pas
  l'opération), le validateur, le `RefusalRecorder`, la portée, le lecteur de query, l'`InteractionAttacher` et `Bucket` :
  SHA-256 en hexadécimal minuscule des octets UTF-8 de la clé `METHOD /template`.
- **Clé.** `RouteOperation.Key` (`METHOD /template`) sert au routage, aux matrices de parité, à
  `Intercept` et aux motifs de route des assertions.

## Lecture de l'URI

`RestRequestParser.Parse(uri, hostname)` :

1. URI absente ou relative, hôte différent de l'hôte sentinelle (`RestPipelineContext.DefaultHostname`,
   `fake.discord.test`, comparé sans casse) ou préfixe autre que `/api/v10` :
   `InvalidOperationException`. C'est une faute locale, jamais une réponse HTTP ni un appel réseau.
2. Travaille sur `Uri.OriginalString` : retire le fragment, isole le chemin après l'autorité,
   sépare la query au premier `?`, retire **un** préfixe `/api/v10`.
3. Découpe le chemin sur les `/` réels, **puis** décode chaque segment une fois
   (`Uri.UnescapeDataString`) : `%40me` devient `@me`, `%2F` reste dans son segment, `%2540me`
   devient `%40me`. Ni normalisation de casse, ni suppression de segment vide.
4. Query : découpe sur `&` (parties vides ignorées), puis sur le premier `=` ; nom et valeur sont
   décodés après remplacement de `+` par une espace. L'ordre du fil et les noms répétés sont gardés.

## Résolution

`RouteTable.Resolve(method, segments)` ne compare que les templates qui ont le même nombre de
segments que le chemin.

- Un template correspond si chaque littéral est égal (comparaison ordinale) et si chaque
  paramètre reçoit un segment non vide.
- Entre deux templates qui correspondent, celui qui a un littéral à la première position qui les
  distingue l'emporte (`TemplateNode.IsMoreSpecificThan`). L'ordre d'inscription ne joue pas.
- La méthode n'est cherchée que sur le template gagnant, sans GET implicite pour HEAD. Le 405 est
  rendu dans les deux modes, `Lenient` comme `Strict`.

| Issue (`RouteResolutionKind`) | Suite |
| --- | --- |
| `NotFound` : aucun template | route non implémentée, sans entrée |
| `MethodNotAllowed` : template connu, méthode absente de l'inventaire | 405, code `0`, en-tête `Allow` = méthodes inventoriées du chemin, triées |
| trouvée | `RouteEntry`, paramètres décodés par nom |

## Étapes d'une tentative

`RestPipeline.SendAsync` crée un `RestAttempt`, appelle `ProcessAsync`, puis écrit **une** entrée
de journal avant de rendre la réponse ou de propager l'exception. Rien ne se fait sous le verrou de
l'état, sauf la lecture de portée et l'opération du handler.

| Étape | Contenu | Issues anticipées |
| --- | --- | --- |
| 0 | `context.ThrowIfClosed()` ; lecture de l'URI ; résolution ; chemin, query et paramètres masqués copiés dans `RestAttempt` | `ObjectDisposedException`, `InvalidOperationException` (fautes locales) ; route non implémentée ; 405 |
| 1 | identité : `Authorization` de la requête, sinon celui des en-têtes par défaut **de ce client** ; `IRestIdentityResolver.Resolve` | — |
| 2 | politique de l'opération : `RestCaller.Satisfies(entry.Operation.Security)` ; puis absence de handler ; puis **lecture du corps** (`ReadBodyAsync`, une fois, en octets) ; `X-Audit-Log-Reason` et locale | 401 code `0` ; route non implémentée |
| 2 bis | liaisons à portée : forme du chemin et de la query (`ReadRouteForm`), puis portée si la liaison la juge avant le corps (`ApplyScope`, `BeforeValidation`) | `50035` (ID du chemin ou query mal formés), `10003`, `10004`, `50001` |
| 3 | validateur de l'opération (phase 1) ; la charge utile validée est attachée par `WithPayload` | `50109`, `50035`, `50006` |
| 3, fin | raison du journal d'audit (`CheckAuditLogReason`), sur les seules requêtes qui reçoivent une origine | `50035` sur `reason` (plus de 512 caractères) |
| 3 bis | portée si la liaison la juge après le corps (`AfterValidation`) | `10004`, `50001` |
| 4 | annulation vérifiée ; `Interceptions.TryTake(key)` ; effet ; annulation vérifiée ; handler | erreur injectée, 429 injecté ; refus d'état (phase 2) |
| 5 | `FakeRestResponse.From(result)` : statut de l'opération, JSON ou aucun corps | — |
| 6 | en-têtes de quota (`WithOrdinaryHeaders` ou `CreateRateLimited`), puis `Record` : instant, refus noté (`RefusalRecorder`), interaction nommée (`InteractionAttacher`), puis ajout au journal | — |

Précisions :

- **Identité.** `BotIdentityResolver` ne connaît qu'un jeton, celui du fake : `Bot <jeton>`
  (préfixe sans casse, jeton exact) donne `RestCallerKind.Bot` ; un en-tête absent ou blanc donne
  `Anonymous` ; tout le reste (`Bearer`, autre jeton) donne `Unrecognized`. `Satisfies` accepte une
  opération qui a `RouteSecurity.Anonymous`, ou l'appelant `Bot` sur une opération qui a
  `RouteSecurity.Bot`. `RouteSecurity.OAuth2` ne satisfait personne : aucune identité Bearer
  n'est modélisée.
- **Ordre à l'étape 2.** L'authentification passe avant l'absence de handler : une opération
  inventoriée sans handler répond 401 à un anonyme. Le corps n'est lu qu'ensuite :
  `RestAttempt.RequestBodyRead` reste faux pour une route inconnue, un 405, un 401 ou une route
  non implémentée.
- **Route non implémentée** (`HandleUnimplemented`) : `Lenient` rend `DiscordError.NotFound()`
  (404, code `0`), avec les en-têtes de quota si l'opération est inventoriée ; `Strict` lève
  `NotSupportedException` (« The fake does not implement REST operation '…'. »). L'issue du
  journal est `Unimplemented` dans les deux cas.
- **Handler.** Il lit sa charge utile par `FakeRestRequest.GetPayload<T>()`, demande **une**
  opération à `request.State` avec `StateCaller.Bot` et rend un `RestResult` ou un `DiscordError`
  (`DiscordError.FromStateFailure`). Il ne compose ni JSON d'erreur ni réponse HTTP.
- **Matérialisation.** `Materialize` pose `application/json` quand la réponse a un corps ;
  `Allow` va dans les en-têtes de contenu.
- **Origine du journal d'audit** (ADR 0023). Autour de l'appel du handler, le pipeline pose dans l'état qui signe les
  entrées écrites par son opération (`FakeDiscordState.ActAs`) : le bot et la raison de la requête quand
  `ReceivesAuditOrigin(caller, method, template)` est vraie (appelant `Bot`, méthode autre que `GET`, template sans
  segment `{…token}`), sinon personne. Il la pose dans les deux cas, pour que rien d'hérité du flot de l'appelant ne
  signe une requête. Aucun handler ni aucune liaison n'y touche ([`state.md`](state.md), « Origine »).
- **En-têtes lus pour les handlers.** `FakeRestRequest.AuditLogReason` : `X-Audit-Log-Reason`
  décodé d'URL, `null` s'il est absent, vide ou fait d'espaces ; les validateurs des bans la recopient sur le ban, et
  le pipeline la joint à l'origine du journal d'audit. `FakeRestRequest.Locale` :
  `X-Discord-Locale` tel quel, sinon la balise d'`Accept-Language` de plus grande qualité (valeur
  décodée d'URL avant découpe ; `*`, `q <= 0` et `q > 1` ignorés).

## Portée (étapes 2 bis et 3 bis)

Décision : amendement 05C de l'ADR 0005, § 1 et § 2 ; amendement 05I pour la forme du chemin et de la query
(§ 1) et pour l'ordre de la portée et du corps (§ 2 à § 4).

- **Déclaration.** `RouteScope.Channel(permissions, parameter = "channel_id")` ou
  `RouteScope.Guild(profile, order, permissions, parameter = "guild_id")` (`permissions` : « Permission d'une route »),
  passé à `RouteBinding.Of(…, scope: …)`. Une liaison sans portée saute les deux étapes.
  - `profile` est le `GuildAccessProfile` de l'opération d'état de la route : `Hidden` pour
    `/guilds/{guild_id}`, `…/preview` et les sous-ressources observées comme elles (guilde hors du bot : 404
    `10004`), `Denied` pour le reste (403 `50001`) ; liste : [`state.md`](state.md), `GuildAccess`.
  - `order` (`RouteScopeOrder`) dit quand la portée est résolue par rapport au validateur : `BeforeValidation`
    (l'accès d'abord : les salons et la guilde elle-même) ou `AfterValidation` (le corps d'abord : les
    sous-ressources d'une guilde). `RouteScope.Channel` n'a pas ce paramètre : un validateur de salon lit
    `request.Scope.ChannelSchema`, qui n'existe qu'une fois le salon résolu.
- **Forme du chemin et de la query** (pas 2 bis a, `RestPipeline.ReadRouteForm`) :
  1. chaque paramètre du template que `RouteInventory.IsSnowflakeParameter` dit Snowflake, dans l'ordre du
     chemin, est lu par `FormValidation.ReadRouteSnowflake` (portée et ID secondaires : `message_id`,
     `user_id`…), dans **un** `FormErrors` ; non vide ⇒ rendu, la query n'est pas lue (UR-160) ;
  2. puis le lecteur de query de la liaison, s'il y en a un : `RouteBinding.Of(…, queryReader: …)`,
     `delegate object? RestQueryReader(FakeRestRequest request, FormErrors errors)`. Il juge **toute** la query
     (types, bornes, paramètre requis) et rend sa charge utile, sans lire ni le corps ni l'état.

  `FormErrors` non vide ⇒ `DiscordError.InvalidFormBody`, rendu **seul** : ni le corps ni l'état ne sont lus ;
  la règle de coupure (UR-074) joue à l'intérieur de chacune des deux passes.
  Sinon la requête est reprise par `WithRouteForm(ids, queryPayload)` : `request.GetRouteId("user_id")` rend
  l'ID lu et `request.GetQueryPayload<T>()` la charge utile de la query
  (`InvalidOperationException` pour un paramètre qui n'est pas un Snowflake du template ou un type que le
  lecteur ne rend pas, fautes de liaison). Le validateur d'une route à portée ne relit ni `RouteParameters`
  (sauf un segment qui n'est pas un Snowflake, comme `emoji_name`) ni `Query`. Une liaison sans portée saute le
  pas : son validateur lit tout lui-même (routes à jeton, où `{message_id}` admet `@original` ; commandes de
  guilde), dans le même ordre : les ID du chemin, rendus seuls, puis la query.

  Observé pour un ID de message et pour la query (UR-014, UR-011), et sur une route pour le chemin sans la query
  (UR-160, extrapolé aux autres) ; l'union de plusieurs ID et la réponse seule, avant le corps, sont des
  hypothèses.
- **Résolution** (pas 2 bis c avant le validateur, ou étape 3 bis après lui ; `RestPipeline.ApplyScope` puis
  `ResolveScope`) : avec l'ID lu au pas 2 bis a, appelle
  `FakeDiscordState.ResolveChannelScope(StateCaller.Bot, id)` ou
  `ResolveGuildScope(StateCaller.Bot, id, profile)` (`State/RouteScopes.cs`), qui prennent le
  verrou, passent par `GuildAccess` comme toute opération et n'écrivent rien ; un refus est traduit par
  `DiscordError.FromStateFailure`.
- **Ce qui sort de la lecture.** `ChannelScope(ChannelId, Schema, IsForumLike)` pour un salon, l'ID pour
  une guilde : seulement des faits qui ne changent pas tant que la ressource existe. `ChannelSchema`
  (`Guild`, `Dm`, `GroupDm`, `Thread`) est le membre de l'union de la spec que le corps d'un `PATCH` prend ;
  sur un fil, `ValidateChannelPatch` délègue à `ThreadValidators.ValidatePatch` et le handler appelle `UpdateThread`.
  `IsForumLike` (forum ou media, qui ne se convertissent pas) choisit la borne de `topic` et, à la création d'un fil,
  le corps d'un post (`ThreadValidators.ValidateCreate`, `ThreadRoutes.CreatePost`).
- **Pour le validateur et le handler.** `FakeRestRequest.Scope` (`ResolvedRouteScope(Id, ChannelSchema?,
  IsForumLike)`). Le validateur d'une portée `BeforeValidation` lit `request.Scope` et ne relit pas le paramètre
  de chemin. Celui d'une portée `AfterValidation` s'exécute avant la résolution : il lit
  `request.GetRouteId("guild_id")` (une portée de guilde ne porte que l'ID). Le handler lit `Scope.Id` ou
  `GetRouteId`, indifféremment. Lire `Scope` sur une opération sans portée, ou avant sa résolution, lève
  `InvalidOperationException` avec la clé de l'opération (faute de liaison). `WithScope` n'est appelé qu'après
  une lecture d'état réussie : `TryGetScope` rend vrai si et seulement si la portée a été résolue.
- **Seconde résolution.** L'opération d'état du handler résout de nouveau le salon ou la guilde
  sous son verrou, avec le même `GuildAccess`. Entre les deux, le salon peut être supprimé ou le
  bot quitter la guilde (autre client, effet `Delay`) : c'est l'opération qui répond alors.
- **Journal et refus.** Un refus de forme (2 bis a) ou de portée est une réponse du pipeline : en-têtes de
  quota ordinaires, entrée de journal avec le corps lu, et `MarkRefused` comme pour un refus de
  validation.
- **Profil et ordre écrits à la liaison** (le profil l'est aussi dans l'opération d'état). Deux gardes :
  `RouteScopeArchitectureTests` compare le profil de chaque liaison de guilde à sa liste des opérations
  `Hidden` (UR-001, UR-019) et son ordre à la règle de l'amendement 05I (`AfterValidation` si et seulement si le
  template est plus long que `/guilds/{guild_id}`, toute méthode ; sans corps, l'ordre n'a pas d'effet) ; une
  liaison qu'une observation fait déroger y figure avec le point UR qui la justifie. Des tests jouent la course
  avec un effet `Delay`.

État des liaisons :

| Routes | Portée | État |
| --- | --- | --- |
| `GET`, `PATCH`, `DELETE /channels/{channel_id}` | `RouteScope.Channel` | livré |
| `GET`, `POST /channels/{channel_id}/invites` | `RouteScope.Channel` | livré (M4-REST-03) |
| 19 routes sous `/channels/{channel_id}/…` (messages, pins, réactions, typing, destinataires) | `RouteScope.Channel` ; `queryReader` pour les messages, les pins et les réacteurs | livré |
| `POST /channels/{channel_id}/threads`, `POST …/messages/{message_id}/threads` | `RouteScope.Channel` | livré (M4-REST-01A) |
| `GET`, `PATCH /guilds/{guild_id}` | `RouteScope.Guild`, profil `Hidden`, ordre `BeforeValidation` ; `queryReader` pour `with_counts` | livré |
| sous-ressources `/guilds/{guild_id}/…` (preview, salons, membres, rôles, bans, emojis, stickers, invitations) | `RouteScope.Guild`, ordre `AfterValidation` ; `queryReader` pour la liste et la recherche de membres et la liste des bans | livré |
| commandes de guilde, routes à jeton, `/users/…`, commandes globales | aucune | — |

Sur une route sans portée, le validateur lit lui-même les ID et c'est l'opération d'état du handler qui résout
la ressource : un corps invalide y répond `50035` avant son refus. Une ressource secondaire du chemin (message,
rôle, membre, utilisateur banni) n'est jamais une portée : le handler la cherche.

### Ordre de la portée

Décision : [amendement 05I de l'ADR 0005](../adr/0005-rest-routing-and-pipeline.md#amendement-05i--ordre-de-la-portée-déclaré-par-la-route)
(proposé). Observations et statuts par route : [`rest-validation.md`](rest-validation.md), « Ordre de la portée
sous `/guilds/{guild_id}` ». Une tentative sur une liaison **à portée** suit ces pas :

| Pas | Contenu | Refus | État |
| --- | --- | --- | --- |
| 2 bis a | forme du chemin, puis de la query si le chemin est valide (`ReadRouteForm`) | `50035` du chemin, sinon `50035` de la query | livré |
| 2 bis b | préalable, si la liaison en déclare un (`RestPrecondition`) | `10013` | livré (UR-019) |
| 2 bis c | lecture d'état de la portée, ordre `BeforeValidation` | `10003`, `10004`, `50001` | livré |
| 3 | validateur : le corps | `50109`, `50035`, `50006` | livré |
| 3 bis | lecture d'état de la portée, ordre `AfterValidation` | `10004`, `50001` | livré |
| 4 | interception, handler | — | livré |

- **Sous `/guilds`.** Le `50035` des ID du chemin sort seul, avant le corps, qui n'est pas lu. En
  `AfterValidation`, l'accès suit un `50109` ou un `50035` du corps et précède `Interceptions.TryTake` : une
  portée refusée ne consomme pas de règle. L'opération d'état résout de nouveau la guilde sous son verrou, en
  premier.
- **Préalable (2 bis b).** `RouteBinding.Of(…, precondition: …)`,
  `delegate DiscordError? RestPrecondition(FakeRestRequest request)` : **une** lecture d'état sans écriture ni
  `GuildAccess`, qui lit ses ID par `GetRouteId`. `RestPipeline.ProcessAsync` l'appelle après la forme et avant
  la portée `BeforeValidation`, donc avant le validateur. Refus traité comme un refus de portée (`MarkRefused`,
  en-têtes ordinaires, règle `Intercept` non consommée). `RouteTable.Validate` refuse un préalable, comme un
  `queryReader`, sur une liaison sans portée. Réservé à un ordre observé : l'existence de l'utilisateur de
  `GET` et `PATCH /guilds/{guild_id}/members/{user_id}` (`MemberRoutes.RequireUser`, `10013`, UR-019), par
  `FakeDiscordState.FindUser`, inscrit dans `AllowedUnguardedMembers` de `RestIsolationTests`. Le membre
  (`10007`) reste à l'opération d'état, après l'accès. Ces deux liaisons sont les seules que
  `RouteScopeArchitectureTests` admet à déclarer un préalable.
- **Tests.** `Rest/ChannelRouteRefusalOrderTests.cs` pour les salons, `Rest/GuildRouteRefusalOrderTests.cs` pour
  les guildes (préalable compris), `Rest/RouteScopePipelineTests.cs` pour le mécanisme.

Routes à venir (membres et listes de fils…) : portée déclarée dès
la première liaison si le template commence par l'un des deux préfixes ; une sous-ressource de guilde la
déclare `AfterValidation` (amendement 05I), et son validateur lit `GetRouteId`. Une route dont le salon ou
la guilde est ailleurs dans le chemin (`/stage-instances/{channel_id}`) passe le nom du paramètre.
La permission de la route (`50013`) se contrôle à cette étape : section suivante.

### Permission d'une route

Décision : [ADR 0019](../adr/0019-permissions.md), § 2 (proposée). Livré : le mécanisme et l'accès au salon
(M4-REST-05A), et la déclaration de toutes les liaisons à portée (05A, 05B, 05C, 05D, M1-REST-03C, M4-REST-03C).
Calcul et refus d'état :
[`state.md`](state.md), « Permissions » ; table par route et hypothèses : [`rest-validation.md`](rest-validation.md),
« Permissions ».

- **Déclaration.** `RouteScope.Permissions`, paramètre **obligatoire** de `RouteScope.Channel(permissions)` et de
  `RouteScope.Guild(profile, order, permissions)`, de type `RequiredPermissions` (`All` : tous les bits ; `Any` :
  l'un d'eux, pour « `BAN_MEMBERS` ou `VIEW_AUDIT_LOG` »), dont la valeur est une constante nommée de
  `State/RoutePermissions.cs`, que lit aussi l'opération d'état. Une liaison qui n'exige rien à la portée écrit
  `RoutePermissions.None` : celle qui n'exige rien du tout, et celle dont les droits se jugent dans l'opération
  (`PATCH …/members/{user_id}`, `PATCH /guilds/{guild_id}/channels`, où ils se jugent par entrée).
- **Permission d'un fil** (ADR 0020, § 4). `RouteScope.Channel(permissions, threadPermissions: …)`, facultatif :
  quand le salon résolu est un fil, `ResolveChannelScope` juge `ThreadPermissions` à la place de `Permissions`
  (`null` : la même). `DELETE /channels/{channel_id}` y déclare `ManageThreads`, `PATCH` y déclare `None`.
  `RouteScopeArchitectureTests` les compare à `DeclaredThreadPermissions`.
- **Accès au salon.** Il ne dépend pas de la déclaration : il est dans `GuildAccess`, donc actif sur toute route de
  salon.
- **Pas.** `ApplyScope` passe les bits à `ResolveChannelScope` et `ResolveGuildScope`, qui jugent sous le verrou, dans
  l'ordre : accès à la guilde (`10003`, `10004`, `50001`), accès au salon (`50001`), permission (`50013`). Aucun pas
  nouveau : le refus sort au pas 2 bis c ou à l'étape 3 bis, selon l'ordre de la liaison, avec le traitement d'un refus
  de portée (`MarkRefused`, en-têtes ordinaires, règle `Intercept` non consommée).
- **Ce qui n'est pas déclaré** : une permission qui dépend du corps, de la query ou de la cible (`MANAGE_ROLES` quand
  `roles` est envoyé, `MANAGE_MESSAGES` pour le message d'autrui, hiérarchie) est jugée par l'opération d'état, au
  rang 7. Une route **sans portée** n'a rien à déclarer : les commandes de guilde et les routes à jeton ne demandent
  aucune permission au bot ; `PATCH` et `DELETE /webhooks/{webhook_id}` jugent `MANAGE_WEBHOOKS` dans leur opération
  d'état (`ResolveManagedWebhookUnderLock`), et `DELETE /invites/{code}` `MANAGE_CHANNELS` ou `MANAGE_GUILD` dans la
  sienne (`DeleteInvite`). Une lecture peut aussi ne rien refuser et **masquer** un champ : l'opération marque le
  snapshot (`CreatorHidden` des emojis et stickers, `MetadataHidden` des invitations d'une guilde) et le `…Wire`
  l'omet ; `Rest/` ne lit toujours aucun bit.
- **Seconde résolution.** L'opération d'état rejuge l'accès à la guilde, l'accès au salon et la permission sous son
  verrou : entre les deux, un rôle ou un overwrite peut changer (autre client, effet `Delay`).
- **Gardes** (`RouteScopeArchitectureTests`) : `DeclaredRoutePermissions` associe chaque clé d'opération à portée à
  la permission documentée (source : `permissions.mdx` et la page de la ressource), et une ligne qui déroge le dit ;
  aucune source de `Rest/` ne lit de bit de permission (balayage de `NetCord.Permissions.*`, `AllPermissions` et
  `PermissionsUnderLock`).
- **Routes qui exigent une permission** : messages (envoi et crosspost : `SEND_MESSAGES` ; lecture d'un message :
  `READ_MESSAGE_HISTORY` ; `bulk-delete` : `MANAGE_MESSAGES` ; liste, édition et suppression déclarent `None`, leur
  règle est dans l'opération), pins (`PIN_MESSAGES` pour `PUT` et `DELETE` ; la liste déclare `None`, elle
  rend une page vide sans `READ_MESSAGE_HISTORY`, règle de l'opération), saisie (`SEND_MESSAGES`, hypothèse),
  réactions (`PUT` : `READ_MESSAGE_HISTORY` ; les trois retraits autres que `…/@me` : `MANAGE_MESSAGES`), réglages de
  guilde (`MANAGE_GUILD`), création d'emoji et de sticker (`CREATE_GUILD_EXPRESSIONS`) et routes de webhooks à portée
  (`MANAGE_WEBHOOKS`), rôles et rôles d'un membre (`MANAGE_ROLES`), ajout d'un membre (`CREATE_INSTANT_INVITE`,
  hypothèse), expulsion (`KICK_MEMBERS`), lecture des bans (`BAN_MEMBERS` ou `VIEW_AUDIT_LOG`), ban et déban
  (`BAN_MEMBERS`), `bulk-ban` (`BAN_MEMBERS` et `MANAGE_GUILD`), invitations (`CREATE_INSTANT_INVITE` à la création,
  `MANAGE_CHANNELS` pour la liste d'un salon, `MANAGE_GUILD` ou `VIEW_AUDIT_LOG` pour celle d'une guilde). Tests dans
  `Rest/RoutePermissionPipelineTests.cs` : `50013` avant la ressource, accès au salon (`50001`), filtre de
  `GET /guilds/{guild_id}/channels`, règle `Intercept` gardée, course avec `Delay` ; et un fichier
  `*PermissionTests.cs` par famille.

## Interception

API publique : `FakeDiscordRest.Intercept(route, effect)` et `RestEffect` (ADR 0005).

- **Registre.** `RestInterceptionRegistry`, un par fake, sous son propre verrou : une règle en
  attente au plus par clé. `Arm` lève `ObjectDisposedException` si le fake est fermé,
  `ArgumentException` si la clé n'est pas une opération **implémentée**, `InvalidOperationException`
  si une règle attend déjà sur la clé. Le `Dispose` de l'inscription ne retire que sa propre règle,
  et seulement si elle n'a pas été prise.
- **Prise.** `TryTake(key)` retire la règle de façon atomique, à l'étape 4 : après la portée et le
  validateur, avant le handler. Une règle prise reste consommée même si la tentative est annulée.
- **Éligibilité.** Une tentative que le handler aurait reçue. Ne consomment donc pas la règle :
  un 401, une portée refusée, un ID du chemin mal formé, un corps ou une query invalides. Exception dans le
  chemin : un segment `emoji_name` qui n'est pas un emoji est jugé par l'opération d'état (`10014`), donc la
  requête consomme la règle.
- **Effets** (`RestEffectKind`) :
  - `Error` : `DiscordError.TryCreateSimple(status, code)` au moment de `RestEffect.Error` ; un
    couple inconnu, `50035` ou un 429 lèvent `ArgumentException`. Réponse avec en-têtes ordinaires.
  - `RateLimited` : 0 à `RestEffect.MaxRetryAfterSeconds` (2 147 483) secondes ; réponse de
    `CreateRateLimited`.
  - `Delay` : durée finie, non négative, au plus `uint.MaxValue - 1` millisecondes ; puis le
    handler s'exécute une fois.
- **Barrière d'armement du délai** (`RestPipeline.DelayAsync`). Pour une durée positive, le
  pipeline crée un timer à échéance finie par `TimeProvider.CreateTimer` ; il est armé au retour
  de cet appel, et rien n'est armé à l'inscription de la règle. Recevoir la tâche NetCord ne prouve
  pas que le délai a commencé (une lecture de corps peut céder la main avant). Un test observe
  l'armement par un décorateur de son horloge, sans polling ni API du fake :

  ```csharp
  sealed class TimerProbe(TimeProvider clock) : TimeProvider
  {
      private readonly TaskCompletionSource _armed = new(TaskCreationOptions.RunContinuationsAsynchronously);
      public Task Armed => _armed.Task;
      public override DateTimeOffset GetUtcNow() => clock.GetUtcNow();
      public override long GetTimestamp() => clock.GetTimestamp();
      public override long TimestampFrequency => clock.TimestampFrequency;
      public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
      {
          var timer = clock.CreateTimer(callback, state, dueTime, period);
          if (dueTime != Timeout.InfiniteTimeSpan) _armed.TrySetResult();
          return timer;
      }
  }
  ```

  Le test attend `probe.Armed`, puis avance l'horloge. Ce que le test change pendant le délai est
  vu par l'opération d'état, qui résout de nouveau.
- **Refus notés.** `MarkRefused` prépare un `PendingRestRefusal` quand la liaison a un
  `RefusalRecorder` (seul le callback d'interaction en a un) ; `Record` l'écrit dans l'état avec
  l'instant de l'entrée de journal, avant celle-ci, et jamais pour une tentative annulée ou en
  faute. Détail : [`interactions.md`](interactions.md).
- **Rattachement à une interaction** (`RestInteractionAttacher`, décision : ADR 0007 § 4, amendement
  07C). Une liaison peut donner `ulong? (FakeRestRequest)` : l'ID de l'interaction à laquelle ses
  tentatives appartiennent. Le pipeline le prépare dès que la requête détachée existe (après
  l'authentification et la lecture du corps) : `RestAttempt.PendingAttachment` garde le crochet et la
  **dernière** requête vue (`Track` la remplace après la forme du chemin, la portée et la validation). **Le
  crochet ne lit que `RouteParameters`** (et `Payload`, `null` après un refus de validation ou d'une portée
  jugée avant le corps). `FakeRestRequest.Scope` **lève** `InvalidOperationException` après un refus de portée
  (404 `10003`, `10004`, 403 `50001`) et sur une liaison sans portée : une exception dans `Record`
  perdrait l'entrée de journal. S'il a besoin de la portée, il passe par `TryGetScope(out scope)`,
  qui ne lève jamais. `Record` l'appelle **une fois**, pour toute tentative d'issue `Responded`, handler
  appelé ou non (refus de portée, de validation, erreur ou 429 injectés, refus du handler compris),
  sur `FakeRestRequest.RouteParameters` qui porte les vrais jetons : le journal, lui, les masque.
  Le résultat va dans `RestAttempt.InteractionId` (interne, absent de `RecordedRestRequest`), avant
  l'ajout au journal et hors de tout verrou de l'état ; `PendingAttachment` est remis à `null` pour
  que le journal ne garde pas la requête. Jamais appelé pour une tentative annulée, en faute, 401,
  405 ou sur une route inconnue ou non implémentée (aucune requête détachée n'existe alors). Le
  crochet ne doit pas lever. Les liaisons qui en portent un sont la route de callback d'interaction
  (`InteractionRoutes`) et les sept routes `/webhooks/{application_id}/{token}…` (`WebhookRoutes`,
  M2-03B) ; leur crochet résout le jeton par une opération d'état, sans `StateCaller`
  (`AllowedUnguardedMembers` de `RestIsolationTests`). Tests : `Rest/RestPipelineAttachmentTests.cs`.

## En-têtes de quota

Aucun quota n'est simulé : les valeurs sont fixes (`RateLimitHeaders`). Elles sont posées sur toute
réponse d'une opération résolue, erreurs comprises ; jamais sur un 405 ni sur le 404 d'un chemin
inconnu (aucune opération, donc aucun bucket).

| En-tête | Réponse ordinaire | 429 injecté |
| --- | --- | --- |
| `X-RateLimit-Bucket` | `RouteEntry.Bucket` | identique |
| `X-RateLimit-Limit` / `X-RateLimit-Remaining` | `5` / `4`, sans décrément | `5` / `0` |
| `X-RateLimit-Reset-After` | `0` | `s` |
| `X-RateLimit-Reset` | `t` | `t + s` |
| `Retry-After` / `X-RateLimit-Scope` | absents | `s` / `user` |

`t` est l'heure virtuelle de la réponse en secondes Unix, à la milliseconde (`1767225600.000`,
culture invariante) ; `s` est l'entier de `RestEffect.RateLimited`. Corps du 429 :
`{"message":"You are being rate limited.","retry_after":2,"global":false}` (DTO
`RateLimitedResponse`), sans `code`. Jamais de `X-RateLimit-Global`.

`NoWaitRateLimitManager` (un par client) accorde toute acquisition et n'arme aucun timer : NetCord
lit les en-têtes mais n'attend jamais de lui-même. Avec `RestRateLimitHandling.NoRetry`, le 429
injecté lève `RestRateLimitedException` ; avec le réglage `Retry` par défaut, le scope `user`
donne une nouvelle tentative immédiate, sans règle restante. Le fake n'émet pas de scope `shared` :
NetCord attendrait lui-même le `Retry-After`, en temps réel.

À implémenter (M6-02) : quotas par bucket. Le contrôle ira après l'authentification et **avant**
l'étape 2 bis : une requête refusée compte dans son bucket (observé pour les 404 et 403 de
`PATCH /channels/{channel_id}`, UR-004).

## `DiscordError`

- Une instance porte le statut HTTP, le `code` JSON, le message et, pour `50035`, un `FormErrors`.
  `ToJson()` sérialise `ErrorResponse` avec `FakeDiscordJsonContext` ; `errors` est absent d'une
  erreur simple.
- Une fabrique par erreur (`UnknownChannel()`, `MissingAccess()`, `InvalidFormBody(errors)`…),
  ajoutée avec sa ligne de [`docs/parity/errors.md`](../parity/errors.md) et son test.
  `InvalidFormBody` lève `ArgumentException` si le collecteur est vide.
- `FromStateFailure(StateFailure)` traduit un refus d'état, une fois pour toutes les routes ; un
  `StateFailureKind` sans erreur de catalogue lève `NotSupportedException` (faute de programmation,
  pas un 500 silencieux). Il lit `StateFailure.Choices`, `Limit`, `Index` et `Field` quand le
  message en dépend.
- `TryCreateSimple(status, code)` est la liste des couples que `RestEffect.Error` accepte, dont
  500/0 et 502/0.
- `FormErrors` construit l'arbre `errors` : `Add(path, code, message)` avec un chemin à points
  (noms de propriété et indices décimaux, vide pour la racine) ; `Scope(prefix)` rend une vue qui
  préfixe ses chemins et dont `IsEmpty` ne reflète que ses propres ajouts. Les feuilles sont des
  listes `_errors` de couples code texte / message.

Codes de champ, messages exacts et ordre des refus : [`rest-validation.md`](rest-validation.md).

## Journal REST

- **Entrée interne.** `RestAttempt`, une par `SendAsync`, retries compris : méthode, chemin masqué,
  template et paramètres si résolus, query, `RequestBodyRead`, octets et type de média du corps,
  issue (`Faulted`, `Responded`, `Unimplemented`, `Canceled`), effet appliqué, statut, en-têtes et
  octets de la réponse, message d'une faute locale, `RecordedAt`, `InteractionId` (interaction
  nommée par la liaison, voir « Rattachement à une interaction »). Ni `HttpContent`, ni
  `JsonDocument` vivant, ni référence à l'état, ni identifiant secret.
- **Issue.** Une annulation par le jeton de l'appelant donne `Canceled` ; toute autre exception
  donne `Faulted` avec son message ; aucune des deux n'a de statut. Le 404 `Lenient` garde
  `Unimplemented`.
- **Instant.** `Record` lit l'horloge une fois (`RecordedAt`), hors verrou de l'état. Un lecteur du
  journal ne lit jamais l'horloge pour dater une tentative.
- **Masquage** (`RestRedaction`). Un paramètre de chemin ou de query dont le nom finit par `token`
  est remplacé par `[redacted]`, dans le chemin comme dans les paramètres. Sur un chemin non
  résolu, tout segment de plus de 32 caractères ou qui contient un point est masqué.
  `Authorization` n'est jamais enregistré. `FakeRestRequest.RouteParameters`, lui, n'est pas
  masqué : les handlers ont besoin des jetons de webhook.
  Seuls corps masqués : ceux des **réponses** des routes `/webhooks/…` et `…/webhooks`, dont le `token`
  d'un objet webhook est remplacé par `[redacted]` dans la copie journalisée
  (`RestRedaction.RedactResponseBody`, qui réutilise `GatewayFrameRedaction.MaskTokens`) ; le client le
  reçoit intact.
- **Stockage.** `RestJournal` (verrou feuille) : `Record`, `Snapshot`, `SnapshotFrom(start)`,
  `SnapshotAttachedTo(interactionId)` (les tentatives rattachées à une interaction, dans l'ordre
  d'enregistrement) et `ArmAttachedSignal()`.
- **Signal des tentatives rattachées** (amendement 07C). `Record` ajoute la tentative puis, **si**
  `InteractionId` n'est pas `null`, remplace le signal par un neuf et complète l'ancien, le tout sous
  le verrou du journal : un seul signal pour tout le fake (une tentative réveille aussi les attentes
  d'une autre interaction ; la condition d'une attente est réévaluée au moins à chaque changement de
  la sienne). **Lecture de l'amendement 07C** : un signal **par source** (l'état, le journal), chacun
  global au fake ; une attente arme les deux, celui du journal d'abord, puis lit le journal, puis
  l'état ; cela ne change pas la décision. Le signal naît d'une fabrique unique (`NewAttachedSignal`) avec
  `TaskCreationOptions.RunContinuationsAsynchronously` : le compléter n'exécute jamais le code d'un
  waiter. **Règle du lecteur** : appeler `ArmAttachedSignal()` **avant** de lire le journal
  (`SnapshotAttachedTo`) ; une tentative ajoutée entre les deux a complété le signal tenu et se
  trouve déjà dans la lecture, donc aucun réveil n'est perdu (et une tentative sans interaction ne
  réveille personne). Le signal du journal s'ajoute à celui de l'état dans une attente : il est armé
  avant la lecture du journal, et le journal est lu **avant** l'état (ADR 0007, § 4). Tests :
  `Rest/RestJournalSignalTests.cs`, `Rest/RestPipelineAttachmentTests.cs`.
- **Projection publique.** `DiscordRecording.Requests` (`Recording/DiscordRecording.cs`) projette
  chaque tentative une fois par `RecordedRestRequest.From` et rend une liste neuve à chaque
  lecture. `RequestBody` est le JSON du corps, ou la partie `payload_json` d'un multipart
  (`RestMultipart.TryParse`, mode indulgent) ; `null` si le corps est absent, non lu, non JSON ou
  illisible. La projection lit par `RestJson.TryParse` (« Lire », « Texte Unicode ») : un corps qui
  porte une chaîne indécodable est `null` lui aussi, donc tout `JsonElement` du journal, message
  d'échec des assertions compris (`GetRawText()`), se lit sans exception. Les octets restent dans
  `RestAttempt`. L'issue, l'effet, les en-têtes de réponse et `RecordedAt` restent internes.

## Sérialisation

Décision : [ADR 0006](../adr/0006-wire-serialization.md) (DTO propres sur le fil, `NetCord.JsonModels`
seulement aux points d'entrée que NetCord impose). Fichiers : `Serialization/**` (DTO et contexte),
`Rest/Routes/<Domaine>/<Domaine>Wire.cs` (projection d'un snapshot vers un DTO), `Rest/RestResult.cs`.

### Écrire

- **Contexte.** `FakeDiscordJsonContext` (`Serialization/FakeDiscordJsonContext.cs`) est `internal`,
  `GenerationMode = Metadata`, et déclare une racine par DTO écrit, plus `List<…>` pour une liste
  rendue comme racine (`List<MessageResponse>`, `List<GuildChannelUnion>`…). Une racine de plus = un
  `[JsonSerializable]`. Aucun `JsonSerializerOptions` n'est passé par la façade ni par le test.
- **Appels.** Toujours avec les métadonnées : `JsonSerializer.SerializeToUtf8Bytes(valeur,
  FakeDiscordJsonContext.Default.<Type>)`. `RestResult.Ok` et `RestResult.Json` prennent un
  `JsonTypeInfo<T>` ; `DiscordError.ToJson`, `RestPipeline` (429), `InteractionWire.Serialize` et
  `RestMessageProjection.ToRestMessage` font de même. Pas de `Serialize(value)` sans métadonnées,
  de resolver réflexif, ni de génériques construits à l'exécution.
- **DTO.** Classes `internal sealed` (un enregistrement pour `FieldError`), propriétés PascalCase
  `required … { get; init; }` quand le champ est requis, `[JsonPropertyName("snake_case")]` à
  l'orthographe de Discord. Une forme Discord = un DTO ; les enveloppes ne se partagent pas
  (`MessageResponse` est la forme REST : ni `guild_id`, ni `member`). Les noms de propriétés
  d'un dictionnaire ne sont pas transformés.
- **Snowflakes.** `ulong` dans l'état, `string` dans le DTO, par `ToString(CultureInfo.InvariantCulture)`
  (la méthode `Id` de chaque `…Wire`) ; y compris dans les listes. Pas de `WriteAsString` global ni de
  convertisseur : `type`, `flags` et les compteurs restent des nombres.
- **Dates.** Le DTO porte une **chaîne déjà formatée** : `DateTimeOffset.ToString("O",
  CultureInfo.InvariantCulture)` d'un instant UTC pris dans le snapshot. `timestamp` du message est
  `Snowflake.CreatedAt(Id)`, calculé par `MessageEntity.ToSnapshot` (l'entité n'a pas de date de
  création propre) ; `edited_timestamp` vient de la dernière édition. Pour un ID alloué, c'est la
  milliseconde de l'horloge lue par la mutation ; pour un ID explicite du seed, la date est fixée par
  l'ID. La sérialisation ne lit jamais l'horloge (voir [`state.md`](state.md), « Messages, pins et réactions › Dates »).
  Le `timestamp` d'un embed est la chaîne que le bot a envoyée ; les champs de Discord en temps Unix ne
  passent pas par là.
- **Requis, facultatif, nullable.** Deux axes indépendants. Requis et nullable : `required string?`,
  écrit `null` (`edited_timestamp` d'un message neuf). Facultatif : `[JsonIgnore(Condition =
  WhenWritingNull)]`, champ par champ, jamais globalement (`webhook_id`, `reactions`, `nonce`,
  `message_reference`). Un tableau requis est écrit vide (`attachments: []`, `components: []`). Les `components` d'un message
  sont le JSON détaché que l'état garde (`MessageComponents.Normalize`), enveloppé par
  `MessageComponentResponse` (un `JsonElement` écrit tel quel par son `JsonConverter`, sans réflexion) ;
  `MessageWire.ToResponse` est la **seule** projection d'un message (routes de salon, dispatchs Gateway,
  payloads d'interaction, routes à jeton ; une réponse REST y passe par `ToRestResponse`, ci-dessous) : la liste
  stockée, `[]` pour un message sans composant (le seed compris). Elle écrit aussi
  `poll` (`PollResponse` : `question`, `answers` à `answer_id`, `expiry`, `allow_multiselect`, `layout_type`,
  `results` vide et non finalisé) et `message_snapshots` (`MessageSnapshotResponse` →
  `MinimalContentMessageResponse`, sans `author`), tous deux **omis** quand le message n'en a pas ; le
  `message_reference` d'un forward porte `type: 1` et son message n'a **pas** de `referenced_message`.
  Pour le message qu'une interaction a créé (`MessageSnapshot.Interaction`), elle écrit `webhook_id` et
  `application_id` (l'application), `interaction_metadata` (`MessageInteractionMetadataResponse`, **un**
  DTO pour les trois formes de la spec : les champs propres à une forme sont omis quand elle ne les a pas ;
  `triggering_interaction_metadata` est récursif ; `authorizing_integration_owners` est écrit par
  `InteractionWire.ToOwners`, comme dans le payload d'interaction) et, pour une commande, l'`interaction` dépréciée
  (`MessageInteractionResponse`) ; rien de tout cela pour un autre message (champs omis, jamais `null`), sauf
  celui d'un webhook entrant (`MessageSnapshot.Webhook`), qui écrit `webhook_id`, `application_id` et un `author`
  synthétique (`UserWire.ToWebhookAuthor`). La
  réponse à une commande de message (type 23) et celle à un composant (type 0) ont de plus un `message_reference`
  vers la cible ou le message du composant ; seule la première écrit `referenced_message`
  (`MessageReferenceValue.IsResolvedFor`, partagée avec l'état), `null` si la cible a été supprimée.
- **Message d'une réponse REST** (`MESSAGE_CONTENT`). `MessageWire.ToRestResponse(message, state)` est le seul
  chemin d'une route vers un `MessageResponse` : il applique `FakeDiscordState.AsReadByApplication` (identité quand
  l'application a l'intent, `MessageContentAccess.WithoutIntent` sinon ; règle : [`state.md`](state.md),
  « Messages, pins et réactions ») puis `ToResponse`. La réponse, donc le journal (`Recorded.Requests`), montre ce
  que le bot a reçu. `Architecture/RestMessageProjectionTests` refuse sous `Rest/**`, hors `MessageWire.cs`, tout
  appel à `MessageWire.ToResponse`, tout `using static` ou alias de `MessageWire`, tout `new MessageResponse` et toute
  variable `MessageResponse` initialisée par un `new()` au type déduit. Les appelants
  directs de `ToResponse`, hors de `Rest/`, ne sont pas des réponses au bot ou ont leur propre règle :
  les dispatchs Gateway (`MessageDispatches`, filtrés par session), le payload d'interaction (`InteractionWire`,
  message et `referenced_message` écrits en entier : hypothèse, UR-128) et `RestMessageProjection.ToRestMessage`
  (les photographies `InteractionResult` et `ChannelMessages` que lit le test, non le bot).
- **Trois états** (absent, `null`, valeur). Une propriété nullable ne suffit pas : on enveloppe.
  `ReferencedMessageResponse(MessageResponse? Message)` : la propriété `referenced_message` est omise
  si l'enveloppe est `null`, écrite `null` si `Message` l'est (cible supprimée).
- **Unions fermées.** Quand une liste mélange des formes, un type porte exactement une variante et
  un `JsonConverter<T>` d'**écriture seule** (`Read` lève `NotSupportedException`) sérialise la
  variante avec son `JsonTypeInfo` généré : `GuildChannelUnion` (la liste des salons d'une guilde),
  `InteractionOptionValue` (une valeur d'option de commande : chaîne, entier, nombre ou booléen),
  `FormErrorNode` (l'arbre `errors`, objets enfants et `_errors`, dans l'ordre d'insertion). Jamais de
  repli sur `object`, jamais de `$type`. La variante se choisit par le discriminant Discord (`type` du
  salon), pas par le type CLR.
- **Un DTO pour plusieurs formes d'une même famille.** `ApplicationCommandOptionResponse`
  (`Serialization/CommandResponses.cs`) est l'union des schémas d'option de la spec : la projection
  (`CommandWire.ToOption`) ne renseigne que les propriétés du type de l'option, parce que le contrat strict
  refuse une propriété que le schéma ne déclare pas. Toutes ses propriétés facultatives sont donc
  `[JsonIgnore(Condition = WhenWritingNull)]`, champ par champ ; `required` et `autocomplete` sont des `bool?`
  écrits seulement quand ils sont vrais. `min_value`, `max_value` et le `value` d'un choix sont des `JsonNode`
  (`CommandWire.ToNode`) : un entier JSON pour INTEGER, un nombre pour NUMBER, une chaîne pour un choix de
  chaîne.
  Les localisations sont des `Dictionary<string, string>?` omis quand ils sont `null` (`CommandLocalization`
  choisit entre les dictionnaires et les champs `*_localized`).
- **Un seul rendu de rôle.** `RoleWire.ToRole(RoleSnapshot)` (`Rest/Routes/Roles/RoleWire.cs`) produit le
  `GuildRoleResponse` des routes de rôles, des `roles` de `GuildWire` (guilde) et des rôles résolus de
  `InteractionWire` : aucune famille ne le reconstruit. `tags` n'est pas modélisé (absent) et `flags` vaut `0` ;
  `color` et `colors.primary_color` portent la même valeur. De même, `PATCH …/members/{user_id}` et
  `PATCH …/members/@me` rendent le même `GuildMemberResponse` (`MemberWire.ToMember`). **Règle** : une réponse
  commune à deux schémas de la spec est un DTO sans les propriétés facultatives en trop.
- **Un seul rendu d'invitation.** `InviteWire.ToInvite(InviteDetails, withMetadata, withCounts)`
  (`Rest/Routes/Invites/InviteWire.cs`) produit le `GuildInviteResponse` des cinq routes d'invitations ; les
  métadonnées (`uses`, `max_uses`, `max_age`, `temporary`, `created_at`) sont écrites par les listes, la création
  et la suppression, et omises par `GET /invites/{code}` ; les comptes approximatifs seulement avec `with_counts`
  (`approximate_presence_count` : `PresenceCount`, [`state.md`](state.md), « Présences »). `expires_at`, requis par la spec, est écrit `null` pour une invitation éternelle. `guild`
  et `channel` sont les objets partiels `InviteGuildResponse` et `InviteChannelResponse` (propriétés requises de la
  spec écrites, `features` de la guilde).
- **Ce que NetCord relit.** Le fake écrit son JSON ; le vrai client le lit avec son propre contexte
  (`Discord.SerializerOptions`). `RestMessageProjection.ToRestMessage` sérialise un
  `MessageResponse` puis le relit en `JsonMessage` pour construire un `RestMessage` qui garde le client
  du fake ; l'exécution directe d'une interaction relit les octets du payload en `JsonInteraction`
  ([`interactions.md`](interactions.md)). Aucune sous-classe de `JsonMessage`, aucun accès à l'interne
  de NetCord.
- **Un contexte propre à la Gateway.** `GatewayJsonContext` (`Gateway/GatewayPayloads.cs`) existe à côté
  de `FakeDiscordJsonContext` pour les payloads des frames (`HELLO`, `READY`…, [`gateway.md`](gateway.md)).

### Lire

- **Corps.** `RestRequestBody` (octets et type de média, lus **une fois** par le pipeline avant
  l'interception). `TryParseJson` rend un `JsonDocument` (à libérer par l'appelant) ou `DiscordError.InvalidJson()`
  (`50109`) ; `FormValidation.TryReadJsonObject` y ajoute la racine qui n'est pas un objet
  (`50035` `MODEL_TYPE_CONVERT`).
- **Texte Unicode** (`RestJson.TryParse`). `JsonDocument.Parse` accepte des chaînes qu'il ne sait pas
  rendre : octets qui ne sont pas de l'UTF-8 et substitut échappé sans sa paire (`"\ud800"`). La lecture
  suivante (`GetString`, recherche d'une propriété, `GetRawText`) lèverait `InvalidOperationException`.
  `RestJson` refuse le contenu **entier**, comme un JSON mal formé (donc `50109`, au même pas du
  pipeline), que la chaîne fautive soit une valeur, un nom de propriété ou un champ qu'aucune route ne
  lit (hypothèse, UR-162) : `Utf8.IsValid` avant l'analyse, puis, après elle, un balayage des seuls
  échappements `\u` de la plage des substituts, sans décodage ni allocation. Aucun validateur n'a donc à
  s'en garder, et rien sous `src/` n'analyse le corps d'une requête autrement. Le multipart n'est concerné
  que par `payload_json` (les octets d'un fichier sont libres ; les en-têtes de partie sont décodés avec
  U+FFFD). NetCord ne produit jamais ces corps : son sérialiseur écrit U+FFFD à la place d'un substitut
  isolé d'une chaîne C#.
- **Messages.** `MessageFormReaders.TryReadBody` (`Rest/MessageFormReaders.cs`), partagé par les
  routes de messages, le callback d'interaction et les routes à jeton : un corps JSON, ou un
  `multipart/form-data` dont `payload_json` est le JSON (partie absente = objet vide) et dont les
  fichiers sont les parties `files[n]`, indexées par `n` d'après le `name` de `Content-Disposition`, pas
  par leur ordre. Un multipart que `RestMultipart` ne comprend pas ⇒ `50109`. **Avant** de lire le JSON,
  `TryReadBody` refuse un corps de plus de `MaxRequestSize` (25 Mio) ou un fichier de plus de `MaxFileSize`
  (20 Mio) par `DiscordError.RequestEntityTooLarge()` (413, `40005`) : le seuil se teste avec un fichier d'un
  octet de plus, sans réseau (NetCord construit le multipart en mémoire). Seul `application/json` et
  `multipart/form-data` sont lus ; `application/x-www-form-urlencoded` n'est jamais envoyé par NetCord et reste
  non pris en charge (voir [`rest-validation.md`](rest-validation.md), « Limites d'envoi »).
- **`RestMultipart`.** Lecteur unique, partagé avec le journal : les délimiteurs sont reconnus au début
  d'une ligne, après `--boundary` pris à la première ligne du corps (le paramètre `boundary` du type
  de média n'est pas lu) ; chaque `MultipartPart` est une **tranche** du corps, sans copie ; le mode
  indulgent (journal) saute une partie sans en-tête ou sans `name` au lieu de refuser le corps.
- **Placeholder d'upload.** Dans `attachments[]`, l'`id` d'une pièce à téléverser peut être l'indice `n`
  du fichier (NetCord numérote à partir de 0) ; ce n'est pas l'ID attribué en réponse. La tolérance
  numérique ne vaut que pour ce champ : ailleurs, un Snowflake est une chaîne (ou un nombre, `TryReadSnowflake`).
- **`payload_json`.** La partie JSON d'un multipart se nomme `RestMultipart.PayloadJsonName` ; son contenu se lit
  comme un corps JSON, par `FormValidation.TryReadJsonObject(new RestRequestBody(part.Content, "application/json"),
  …)` (c'est ce que fait `MessageFormReaders.TryReadBody`, et le journal la projette de la même façon). Un
  validateur qui reçoit un multipart hors des routes de messages passe par ce lecteur, jamais par le sien ni par
  un décodage du corps en `string` : `RestMultipart` travaille sur les octets (`MultipartPart.Length` et
  `Content` pour un fichier, `Text` pour `payload_json` ou un champ texte). `POST /guilds/{guild_id}/stickers`,
  sans `payload_json`, lit ses champs de formulaire par leur nom (`StickerValidators`).
- **Fichiers téléversés.** Le fake ne garde **ni octets ni contenu** : un fichier est réduit à un nom, une taille
  et un type de média (plus le titre et la description des métadonnées), `NewAttachment`, puis `AttachmentValue`
  avec un ID alloué. La représentation ne dépend d'aucun serveur : `MessageWire.ToAttachment` écrit une `url`
  déterministe, `AttachmentLinks.CdnHost` (= `MessageWire.CdnHost`) + `AttachmentLinks.PathOf` (`/attachments/{channel_id}/{attachment_id}/{nom encodé}`),
  et un `proxy_url` sous `https://media.discordapp.net`, que rien ne sert. La même fonction sert à réécrire les
  URL `attachment://nom` des embeds, dans l'état (`state.md`, « Messages, pins et réactions »).
- **Pagination à curseur.** NetCord pagine par des énumérateurs (`ContentPaginationAsyncEnumerable` pour un corps,
  `QueryPaginationAsyncEnumerable` pour une query) qui prennent le **dernier** élément d'une page pour curseur
  suivant et **s'arrêtent dès qu'une page compte moins d'éléments que `BatchSize`** ; ils envoient toujours
  `limit`. L'ordre rendu doit donc servir ce curseur, ce que fait le fake pour chaque liste :
  - `before` = les `limit` éléments les plus **proches** sous le curseur (pas les plus petits), puis re-triés
    dans l'ordre de la famille ;
  - ordre rendu : croissant pour `GET …/bans` et `GET …/members` ; **décroissant** pour `GET /users/@me/guilds`
    (avec `before` seul : hypothèse, UR-025) et pour `POST …/members-search` ;
  - `GET …/bans` : `before` l'emporte sur `after` (documenté) ; `GET …/members` ne lit que `after` ;
  - défauts, à **tester par une requête brute** (NetCord envoie toujours `limit`) : `GET …/members` 1,
    `GET …/members/search` 1, `GET …/bans` 1000, `GET /users/@me/guilds` 200 (documentés), `POST …/members-search`
    25 (hypothèse, UR-028) ;
  - un curseur composite (`members-search` : `{guild_joined_at, user_id}`) se compare en `(long ms, ulong id)`,
    jamais en `DateTimeOffset`. NetCord y **inverse** les noms : `PaginationDirection.Before` écrit `after` et
    inversement (« Reversed for a reason », `GuildUsersSearchPaginationProperties`). Le fake lit le champ
    envoyé : `after` = les clés **sous** le curseur, en ordre décroissant ; `before` = celles **au-dessus**,
    les plus proches d'abord, puis re-triées en ordre décroissant ;
  - quand la direction demandée n'est pas celle par défaut de la route et qu'aucun point de départ n'est donné,
    `PaginationProperties<T>.Prepare` envoie la valeur maximale de l'endpoint avec `before` (ou la minimale
    avec `after`) : un test d'une telle pagination ne part pas d'un curseur absent.
- **Présent, `null`, absent.** Les lecteurs de `FormValidation` regardent `TryGetProperty` puis
  `ValueKind` : une clé absente n'est pas une clé à `null` (au `PATCH`, « inchangé » contre « effacer »).
  Leurs messages et leur ordre : [`rest-validation.md`](rest-validation.md).
- **Détacher.** Un `JsonElement` ne survit pas à son `JsonDocument` : le validateur remet au handler un
  input détaché (valeurs C# des records de `State/Inputs.cs`, ou `JsonElement.Clone()` quand la donnée
  est gardée telle quelle, comme `data` d'un callback ou les composants d'un modal).
- **Échecs.** JSON mal formé, type incorrect, variante invalide, parties incohérentes : le validateur
  les range dans `FormErrors` (chemin de champ) et le pipeline en fait l'erreur Discord ; le texte de
  `JsonException` ne sort jamais. Une annulation se propage ; un défaut de métadonnées à l'écriture
  est un bug du fake (exception, issue `Faulted`), pas une faute du bot.

### Écarts entre le code et l'ADR 0006

Aucun ne change la décision.

- La règle 3 de l'ADR écrit une date comme `DateTimeOffset` UTC ; le DTO garde la chaîne `"O"` déjà
  formatée (même octets : ISO 8601 avec décalage explicite, `+00:00`).
- La règle 3 dit de ne pas recalculer la date depuis l'ID ; le `timestamp` d'un message est
  `Snowflake.CreatedAt(Id)` (`MessageEntity.ToSnapshot`). Même valeur que l'horloge au commit pour un
  ID alloué (il l'encode à la milliseconde), et l'ID explicite du seed est voulu par l'ADR 0004 : la
  décision tient.
- La règle 1 dit « un contexte interne » ; il y en a deux, `FakeDiscordJsonContext` (REST,
  interactions, erreurs) et `GatewayJsonContext` (frames Gateway, M3-01).
- `WhenWritingNull` vaut pour beaucoup de champs facultatifs, pas pour le seul `webhook_id` cité en
  exemple. `webhook_id` est écrit par `MessageWire.ToResponse` (avec `application_id`,
  `interaction_metadata` et l'`interaction` dépréciée) pour le message qu'une interaction a créé, et
  omis pour tout autre : voir « Messages d'une interaction » dans [`state.md`](state.md).

## Sérialisation des salons

Un salon de guilde a un DTO par **famille**, choisi par `ChannelWire.RenderGuildChannel` d'après
`ChannelTraits.Of(kind).Family` (`Routes/Channels/ChannelWire.cs`, `Serialization/ChannelResponses.cs`).
La présence d'un champ dépend de la famille, pas de sa valeur.

| Champ JSON | `TextChannelResponse` (0, 5) | `VoiceChannelResponse` (2, 13) | `CategoryChannelResponse` (4) | `ForumChannelResponse` (15, 16) |
| --- | --- | --- | --- | --- |
| `id`, `type`, `guild_id`, `name`, `position`, `flags`, `permission_overwrites` (`{id, type, allow, deny}`, bits en chaînes ; `[]` sans overwrite), `parent_id` | présents | présents | présents (`parent_id: null`) | présents |
| `nsfw` | présent | présent | absent | présent |
| `topic` | nullable | absent | absent | nullable |
| `last_message_id` | nullable | nullable | absent | nullable |
| `last_pin_timestamp` | écrit s'il est défini | écrit s'il est défini | absent | absent |
| `rate_limit_per_user` | présent | présent | absent | présent |
| `bitrate`, `user_limit`, `rtc_region` | absents | présents (`rtc_region` nullable) | absents | absents |
| `video_quality_mode` | absent | présent si défini | absent | absent |
| `default_auto_archive_duration` | présent si défini | absent | absent | présent si défini |
| `default_thread_rate_limit_per_user` | écrit s'il est défini | absent | absent | présent (`0` s'il n'est pas défini) |
| `available_tags` (liste, `[]` sans tag), `default_reaction_emoji` (nullable), `default_sort_order` (nullable) | absents | absents | absents | présents |
| `default_forum_layout` | absent | absent | absent | présent pour le type 15 |

L'absence de `nsfw` sur une catégorie est observée dans la seule réponse d'un `PATCH` (UR-010, 6) ; pour
`GET`, `POST`, `DELETE`, le listing et les dispatchs (`CHANNEL_*`, `GUILD_CREATE`), qui partagent
`CategoryChannelResponse`, et pour le payload d'interaction, elle est extrapolée (l'exemple de catégorie
de `channel.mdx` porte `nsfw: false`, la spec ne l'exige pas). NetCord n'expose pas `Nsfw` sur
`CategoryGuildChannel`.

`GET`, `PATCH` et `DELETE /channels/{channel_id}` rendent une union fermée
(`ChannelRoutes.Render`) : la famille de guilde, `PrivateChannelResponse` pour un DM,
`PrivateGroupChannelResponse` pour un group DM (ADR 0014). La forme du salon d'annonces
(`rate_limit_per_user` appliqué, `default_thread_rate_limit_per_user` absent tant qu'il n'est pas posé)
est observée (UR-010 ; lot C de [`rest-validation.md`](rest-validation.md)) ; l'absence sur un salon
texte aussi, la présence à `0` sur un forum est une hypothèse.

Le rendu choisit la variante par `ChannelKind` (le discriminant `type` de Discord), et sérialise avec
le `JsonTypeInfo` de cette variante : elle ne se choisit pas sur `GuildId is null`. Aucune route ne rend une
liste de salons privés : pas de convertisseur fermé de plus. Le dispatch `CHANNEL_*` d'un group DM porte
le même DTO, sans `guild_id`. `PrivateGroupChannelResponse` (`Serialization/UserResponses.cs`,
`UserWire.ToGroupDmChannel`, enregistré dans `FakeDiscordJsonContext`) :

| Champ JSON | Présence | Valeur |
| --- | --- | --- |
| `id`, `type`, `flags` | requis | `type` = `3` ; `flags` = `0` |
| `recipients` | requis | les utilisateurs de `RecipientIds`, dans l'ordre, sans le bot ; `[]` si le bot est seul |
| `name`, `icon` | requis, nullables | `null` écrit pour un groupe sans nom ou sans icône |
| `owner_id`, `managed` | requis | `Group.OwnerId`, `Group.Managed` |
| `last_message_id` | écrit, nullable | comme `PrivateChannelResponse` |
| `last_pin_timestamp` | écrit s'il est défini | comme `PrivateChannelResponse` |
| `application_id` | écrit s'il est défini | `Group.ApplicationId` ; la spec ne l'admet pas `null` |

`last_pin_timestamp` est **omis**, et non écrit `null`, tant qu'aucun message n'est épinglé, dans les quatre DTO qui
le portent (`TextChannelResponse`, `VoiceChannelResponse`, `PrivateChannelResponse`, `PrivateGroupChannelResponse`)
et donc dans tout ce qui les sérialise : réponses REST, `CHANNEL_CREATE`/`_UPDATE`/`_DELETE`, `GUILD_CREATE`.
Exception : `GUILD_CREATE` écrit `null` pour un salon entièrement dépinglé (`GuildDispatches.WriteChannel`,
[`gateway.md`](gateway.md), « `GUILD_CREATE` ») ; `channel.mdx` dit du champ qu'il « may be `null` in events such as
`GUILD_CREATE` ». L'absence est observée sur `GET /channels/{channel_id}` d'un salon texte (UR-017) et dans
`CHANNEL_UPDATE`, même pour un salon entièrement dépinglé (UR-142) ; les autres réponses sont une extrapolation,
que le schéma permet (clé facultative). Le canal partiel d'une interaction l'omettait déjà. Le `d` de
`CHANNEL_PINS_UPDATE` l'écrit toujours, `null` compris.

## Écarts entre le code et l'ADR 0005

Aucun ne change une décision.

- Seul `Authorization` est fusionné entre les en-têtes par défaut du client et ceux de la requête ;
  les autres en-têtes par défaut (`User-Agent`) sont mémorisés sans être lus.
- La version d'API est fixée à 10 dans `RestRequestParser` ; une autre version est une faute
  locale, pas un 404.
- Le journal interne garde les en-têtes de réponse et l'effet appliqué ; la projection publique ne
  les expose pas (voulu, ADR 0005).

## Tests

- `tests/Enx.NetCord.Testing.Tests/Rest/` : table de routes, lecture de l'URI, pipeline,
  interception (`RestInterceptionTests`), portée (`RouteScopePipelineTests` : ordre des étapes, ID
  de portée mal formé, règle `Intercept` non consommée, courses par `Delay`), ordre des refus par route
  (`ChannelRouteRefusalOrderTests`, `GuildRouteRefusalOrderTests`).
- `tests/Enx.NetCord.Testing.Tests/Architecture/RouteScopeArchitectureTests.cs` : toute liaison
  sous les deux préfixes déclare sa portée, son profil et, sous une guilde, son ordre.
