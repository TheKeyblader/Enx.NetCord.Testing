---
name: Fake REST endpoint
description: Recette pas à pas pour ajouter ou compléter un endpoint REST du faux Discord (état, handler, validation, erreurs Discord, rate-limit headers, dispatch Gateway, tests via RestClient NetCord, mise à jour de parité).
---

# Ajouter un endpoint REST fake

La skill donne la **recette** ; la description de ce qui existe est dans `docs/technical/`
([règles](../../../docs/technical/README.md)). Lire avant d'écrire : l'[ADR 0005](../../../docs/adr/0005-rest-routing-and-pipeline.md)
(et son amendement 05C), puis, selon le besoin :

| Besoin | Lire |
| --- | --- |
| étapes d'une tentative, table de routes, portée, interception, en-têtes de quota, `DiscordError`, journal, sérialisation (DTO d'option de commande, rendu d'un rôle), multipart, pagination à curseur | [`rest-pipeline.md`](../../../docs/technical/rest-pipeline.md) |
| ordre des refus, deux phases, lecteurs de `FormValidation` et messages exacts, `BASE_TYPE_CHOICES`, `type`, `parent_id`, commandes d'application, membres, rôles, bans, recherche de membres, hypothèses | [`rest-validation.md`](../../../docs/technical/rest-validation.md) |
| modèle d'état, `StateCaller`/`GuildAccess`, opérations et faits par famille (salons, salons privés, guildes et réglages, membres, rôles, bans, messages, pins, réactions, commandes d'application), seed | [`state.md`](../../../docs/technical/state.md) |
| assertions sur le journal | [`assertions.md`](../../../docs/technical/assertions.md) |
| routes à jeton (callback, followups), `InteractionResult` | [`interactions.md`](../../../docs/technical/interactions.md) |

## 1. Comprendre la cible

- Spec : opération dans `discord-api-spec/specs/openapi.json` (`paths["/channels/{channel_id}/messages"].post`) :
  paramètres, `requestBody` (JSON et/ou multipart), réponses `200/201/204`, erreurs.
- Docs : page `discord-api-docs/developers/resources/<resource>.mdx` (limites, permissions, events émis).
- NetCord : méthode dans `NetCord/Rest/RestClient.<Domaine>.cs` (route, query, type de corps, type de
  retour attendu → quel `JsonModel` il désérialise). Lire aussi **ce que NetCord n'envoie jamais** (`null`,
  `limit` omis…) : un test brut (`SendRequestAsync`) couvre ces cas. La référence est `main` alors que le dépôt
  compile contre le paquet épinglé (`NetCordVersion` de `Directory.Packages.props`) : une valeur d'énumération ou un
  membre de `main` peut y manquer (`Platform.VR`), le compilateur tranche.
- fauxcord : `src/routes/<x>.ts`, `src/services/<x>.ts`, `src/validators/<x>.ts` pour les cas limites
  (ex. `embeds: null`, `?wait=1`, pins nouvelle/ancienne API, bulk-delete 2–100).
- Route NetCord **hors spec** : déjà dans `Rest/NetCordOnlyRoutes.cs` (`InSpecification: false`), il suffit
  d'ajouter le `RouteBinding.Of` (le littéral de la clé = le template). Forme de la requête et de la réponse :
  lire NetCord (ce que son convertisseur **écrit**, ce que ses `JsonModels` **lisent**), ne répondre que ce
  que NetCord lit plus au plus ce que l'on sait de Discord ; ligne de parité 🟡 « hypothèse, à confirmer ».
  Le scénario de conformité reste obligatoire (§ 4).
- Route de la spec listée `OAuth2` seule (aucun handler possible, 401 du pipeline pour le bot) : le dire dans
  la ligne de parité (citation `security` + non-objectif OAuth2 de `vision.md`), la marquer ➖, la prouver
  par un test `[Parity]` via NetCord (`RestException` 401, code `0`, tentative journalisée) ; pas de scénario
  de conformité (la garde ne vise que les handlers).

## 2. État (`src/Enx.NetCord.Testing/State/`)

- Entité interne mutable dans `State/` (ADR 0003), seules des valeurs détachées en sortent. IDs par
  `ISnowflakeGenerator`, dates par `TimeProvider` (**une seule lecture d'horloge par mutation** : `ReadClock()`
  dans l'opération publique, passée aux aides privées).
- Toute opération est un **membre de `FakeDiscordState`** (fichier partiel `FakeDiscordState.<Domaine>.cs`,
  champ de famille déclaré dans le même fichier) qui prend un `StateCaller` : elle résout par `GuildAccess`,
  **vérifie tout avant la première écriture** (un refus ne consomme pas le générateur d'IDs), applique la
  mutation sous le verrou, publie un fait (`StateChange`) que la Gateway traduit. Une mutation effective
  publie au moins un fait ; une mutation sans effet (valeur égale à l'état courant) n'en publie aucun, **sauf
  quand Discord annonce la requête elle-même** : tout `PATCH` accepté d'un salon de guilde publie son
  `ChannelUpdated` (observé, UR-010), ce qui ne s'étend pas aux autres ressources sans observation. Un fait
  qui n'a de sens que pour une famille vit avec elle (`State/<Famille>.cs`), pas dans `StateChange.cs`.
- **Salon privé sans le bot** (`ChannelEntity.BotAbsent`) : un **nouveau fait lié à un salon** s'ajoute à
  `IsBotAbsentChannelFactUnderLock` (`FakeDiscordState.GatewayContext.cs`), sinon la Gateway l'envoie au bot ; une
  route n'a rien à faire, `GuildAccess.ResolveChannel` répond `50001` ; un « DM du bot » se teste par `IsBotDm`, jamais
  par `Kind == Dm` seul ([`state.md`](../../../docs/technical/state.md), « Salon privé sans le bot »).
- Refus : un `StateFailureKind` décidé sous le verrou, avec `StateFailure.Limit`/`Field`/`Index`/`Choices` quand
  le message en dépend ([`state.md`](../../../docs/technical/state.md), « `StateFailure` »). Chaque kind a sa
  fabrique `DiscordError`, son entrée de `DiscordError.FromStateFailure` et, si le couple `(status, code)` est
  simple, son entrée de `TryCreateSimple` **et** de `DiscordErrorTests`. Un kind sans entrée lève
  `NotSupportedException` : le test d'état qui attend cette exception (`DiscordErrorTests`) doit prendre un
  kind qui n'a toujours pas d'entrée (aujourd'hui `MemberAlreadyExists`) ; le changer quand on le catalogue.
- Une règle qui vaut pour tout appelant est un **invariant** de l'état (seed compris) ; une règle qui ne vaut
  que pour la route se garde sur l'appelant (`StateCaller.Bot`).
- **Une règle jugée par deux étages** (validateur et état) = **une seule fonction partagée**, jamais deux
  comptes (ex. `CommandRules.SizeOf`).
- **Idempotence** : un `PUT` d'un fait déjà vrai et un `DELETE` d'un fait déjà faux rendent le succès documenté
  **sans fait** (`StateResult<bool>`, `true` = changé) ; une limite (`30003`…) se contrôle **après**
  l'idempotence. Un `DELETE` d'un fait absent n'est silencieux que si Discord l'est (réactions : 204 sans dispatch,
  observé, UR-014 ; **dépin** d'un message non épinglé : 204 **avec** ses deux dispatchs, observé, UR-017 : le
  statut HTTP ne dit rien des events, les observer ou les noter comme hypothèse). Une route dont le seul succès possible est « déjà fait » répond le 204 documenté pour l'état
  atteint, puis l'erreur du catalogue ; le dire dans la ligne de parité.
- Une opération qui supprime ou ferme suit Discord, pas le nom de la route : fermer un DM ne détruit rien et ne
  committe aucun fait.
- **Salons** ([ADR 0013](../../../docs/adr/0013-channel-hierarchy-and-types.md), [ADR 0014](../../../docs/adr/0014-private-channels-dm-and-group-dm.md)) :
  - une entité, une table de traits (`ChannelTraits.Of(kind)`) : ce qui dépend du type se lit là, **jamais par un
    `switch` de plus dans un handler** ; tester « salon privé » par `Traits.Family == ChannelFamily.Private`,
    pas par `GuildId is null` ni `Kind == Dm` quand la règle vaut pour DM et group DM ;
  - un salon de guilde se crée **uniquement** par `CreateGuildChannel`, un salon se retire **uniquement** par
    `RemoveChannelUnderLock` (messages des deux dictionnaires compris ; jamais de `_channels.Remove` ni de
    boucle sur `_messages` ailleurs : le futur thread, la suppression de guilde y passent) ;
  - un champ que le type n'a pas est ignoré par l'état (et validé en amont), jamais stocké ; la borne propre au
    type est un refus d'état, la borne la plus large de la spec est dans le validateur ;
  - `RecipientIds` n'est jamais le bot ; « seuls les participants agissent » : `MayActIn` est appelé par toute
    opération qui écrit au nom d'un utilisateur dans un salon (un test d'état qui écrit dans un DM au nom d'un
    tiers prend un participant) ;
  - rendu `/channels/{id}` : `ChannelRoutes.Render` choisit le DTO par le **type** ; un nouveau type privé = une
    branche de plus ;
  - conversion de type : une ligne de `ChannelTraits.ConvertibleTo`, plus son cas dans `CanBecome` si une
    fonctionnalité de guilde la conditionne (deux lectures : `state.md`, « Conversion de type ») ; pour tester
    la conversion 0 → 5 par REST, semer la guilde avec `features: [GuildFeatures.News]` ;
  - **fonctionnalités de guilde** (ADR 0018) : ce qu'une fonctionnalité ouvre au bot est un contrôle de
    l'appelant dans l'état (`HasFeature`, lu par `CanCreate`/`CanBecome`), jamais un `switch` dans un handler,
    et le seed n'y est pas soumis ; une règle nouvelle ajoute sa constante à `GuildFeatures` (ou complète sa doc
    XML). Un test dont le
    **bot** crée un salon d'annonces ou un stage sème `features: [GuildFeatures.News]` ou
    `[GuildFeatures.Community]` ;
  - tests : `ChannelsTestSupport.HasFieldError(exception, "type")` affirme qu'une branche de l'arbre `errors`
    n'existe **pas** ; un salon media se sème (`guild.MediaChannel("gallery")`), le bot ne peut pas en créer ;
    compter les salons par `FakeDiscordState.MaxChannelsPerGuild`/`MaxChannelsPerCategory`.
- **Champ à trois états** (absent / `null` / valeur) : le validateur lit la clé avec `root.TryGetProperty` et
  rend un drapeau `ChangeX` à côté de la valeur ; l'état n'applique la valeur nulle que si le drapeau est levé.
  Dans une entrée d'état : `Change<T>` (`default` = non envoyé, `Change<T>.To(null)` = effacer ; pour un
  `ulong?` écrire `Change<ulong?>`). Un champ où `null` veut dire « inchangé » (NetCord n'envoie jamais `null`)
  reste un `int?` lu par `ReadOptionalInteger`. Un test de route qui envoie `null` construit la requête à la main
  (`SendRequestAsync` + `StringContent`) et note l'écart avec NetCord dans la ligne de parité ; l'opération
  d'état se teste aussi directement.
- Champ « validé puis ignoré » (`default_tag_setting`) : le validateur lit et borne la valeur,
  le payload ne la porte pas.
- Liste relue puis renvoyée par le client : une référence qu'elle porte déjà, supprimée depuis (emoji d'un tag de
  forum), ne doit pas faire refuser la requête (`CheckForumTagsUnderLock`).

### Familles : conventions qui se réutilisent

**Guildes et réglages**

- Les champs qu'un `PATCH` change et que l'objet porte vivent dans un `record` immuable comparé par `!=`
  (`GuildSettings`, `Change<T>` pour les trois états) : ne publier que si quelque chose a changé. Un réglage qui
  désigne un autre objet se vérifie **avant toute écriture** et s'efface dans le même commit que l'objet visé.
  Description : [`state.md`](../../../docs/technical/state.md), « Réglages de la guilde ».
- Une valeur que tout lecteur doit rendre pareil se résout **dans l'état**, jamais par un repli (`?? _botId`)
  dans un `*Wire` ; toute projection d'une guilde passe par `SnapshotOf(guild)` sous le verrou.
- **Lot validé en entier puis appliqué** (`PATCH …/channels`, `PATCH …/roles`) : contrôler tous les éléments
  (existence, quand la route la refuse : `PATCH …/channels` **ignore** un ID inconnu), puis la règle de lot
  (`40009`, comptée sur les entrées reçues et non sur les changements), puis les invariants par élément,
  **puis** écrire dans l'ordre du tableau ; publier un fait par objet **réellement** différent après le lot
  (comparer avant/après), pas un par entrée. Un refus d'état qui vise l'entrée N porte `StateFailure.Index` (`failure with { Index = i }`) et la
  fabrique prend `int? index` pour écrire `N.parent_id`.
- Corps racine tableau : `request.Body.TryParseJson` (`50109`), racine non tableau ⇒ `AddBadType(errors, "",
  "array")`, puis une `errors.Scope("<indice>")` par élément (chemins `0.id`, `1.position`).
- Liste de DTO de familles différentes : classe-union (`GuildChannelUnion`) avec `[JsonConverter]` fermé, pas
  de repli sur `object` ([`rest-pipeline.md`](../../../docs/technical/rest-pipeline.md), « Écrire »).
- Réponse 201 : `RestResult.Json(HttpStatusCode.Created, dto, typeInfo)` (`RestResult.Ok` est 200).
- Conformité stricte : une propriété **requise** nullable de la spec (`icon`, `description`…) s'écrit `null`
  (pas `WhenWritingNull`) ; seules les propriétés facultatives s'omettent. Le type 16 (media), documenté mais absent de
  `ChannelTypes` et de l'`enum` inline de `GuildChannelResponse.type` dans la spec, est couvert en conformité (`GET`,
  `PATCH`, `DELETE /channels/{channel_id}`, `GET /guilds/{guild_id}/channels`) grâce à deux entrées `EnumValue` de
  `ContractExceptions` (skill `dotnet-test-conventions`, « Conformité »).
- Pièges NetCord : `GetGuildAsync` écrit `?with_counts=True`/`False` (lire sans tenir compte de la casse) ; un
  JPEG part en `data:image/jpg;base64,` (`ImageData.TryGetHash` accepte les deux, ne rien normaliser dans un
  validateur) ; `GuildOptions`/`GuildChannelProperties` n'envoient jamais `null` ; `ForumLayoutType` :
  `NotSet`=0, `ListView`=1, `GalleryView`=2.
- Un test qui veut une route **non implémentée** choisit une route lointaine (`/guilds/{guild_id}/vanity-url`…)
  pour un test sur `RestRoutes.Bindings` ; `RestTestHarness` a son propre jeu de liaisons.

**Sous-ressources d'une guilde : membres, rôles, bans**

- **Une seule résolution par famille**, appelée sous le verrou par toutes ses opérations, **jamais** `_members` ou
  `_roles` directement : `ResolveMember` et `ResolveRole` ([`state.md`](../../../docs/technical/state.md),
  « Adhésion et retrait d'un membre », « Rôles »). Un handler de membre reçoit des `MemberDetails` (membre **et**
  utilisateur détachés).
- Une mise à jour multi-champs vérifie tout (ressource, références, règles) **avant** la première écriture : un
  refus ne laisse rien ; un `PATCH` ne publie que si une valeur **change** (liste de rôles comparée comme
  ensemble).
- **Une même entrée d'état pour deux routes** (`UpdateMemberInput` : `PATCH …/{user_id}` et `PATCH …/@me`, dont
  le validateur met `request.Caller.UserId`). Les routes littérales (`@me`, `search`) sont inventoriées à côté de
  `{user_id}` : le littéral prime, rien à faire. Une réponse commune à deux schémas de la spec = un DTO sans les
  propriétés facultatives en trop.
- **Défaut dépendant de l'état** (permissions d'`@everyone` à la création d'un rôle) : le validateur ne lit pas
  l'état, il pose un drapeau (`CreateRoleInput.InheritEveryonePermissions`) que l'état résout ; le seed ne le lève
  pas (un rôle seedé n'a que les permissions données). Une limite se contrôle après l'accès et **avant**
  `ResolveNewId` (test avec `ScriptedGenerator.Calls`).
- **Un seul rendu de rôle** : `RoleWire.ToRole` ([`rest-pipeline.md`](../../../docs/technical/rest-pipeline.md),
  « Écrire »), jamais une reconstruction dans une autre famille. `PATCH …/roles` suit le patron du lot de
  positions des salons ; positions stockées, **jamais** de renumérotation. Un rôle créé par le bot prend la
  position **1** (plusieurs rôles la partagent) ; le seed empile sous le rang du bot (249), ou au-dessus avec
  `SeededRoleOptions.AboveBot` : un test qui veut une hiérarchie la sème avec `guild.Role`, dans l'ordre.
- **Suppression d'un rôle** : retirer le rôle des membres de la guilde dans le même commit, un
  `MemberUpdated` par porteur **puis** `RoleDeleted` (observé). Champs, ordre des refus et messages des rôles et des membres :
  [`rest-validation.md`](../../../docs/technical/rest-validation.md), « Membres de guilde », « Rôles de guilde ».
- **Borne observée avant la portée mais aussi due au seed** (timeout de 28 jours) : un prédicat statique dans
  l'état (`FakeDiscordState.IsTimeoutTooFar`) et une aide d'erreur dans `DiscordError`
  (`AddInvalidMemberTimeout`), appelés par le validateur (`request.TimeProvider`) **et** par l'opération : une
  seule borne, un seul message.
- **Règle de route que le seed ne subit pas** (rôle inconnu ignoré, rôle géré du bot) : la tester
  sur `caller == StateCaller.Bot` dans l'opération, et couvrir les deux appelants par un test d'état. Une règle de la
  **cible** (`40032` pour `mute` hors vocal) vaut pour tout appelant.
- **Entité qui survit à l'adhésion** (ban) : `State/Bans.cs` (entité, faits, entrées) et
  `FakeDiscordState.Bans.cs`. Une règle qui vaut ailleurs vit en un seul endroit : `AddMember` **et**
  `CheckGuildMemberAdd` refusent un banni (`40007`) ; toute future entrée dans une guilde
  (invitation, OAuth2) passe par la même vérification. Une opération qui retire une autre ressource publie ses
  faits dans un ordre fixe, en **un** commit, et **cherche** la purge avant d'écrire ([`state.md`](../../../docs/technical/state.md), « Bans »).
- **Mutation effective sans event Discord** (re-ban) : un fait interne (`BanUpdated`, ignoré par la Gateway) si
  une valeur change ou qu'une purge a lieu, **rien** sinon.
- **Lot où un échec n'en est pas un** (`bulk-ban`) : un élément refusé va dans la liste d'échecs **sans erreur
  HTTP** ; seul « aucun élément n'a réussi » est une erreur, sans écriture ; les listes suivent l'ordre de la
  requête ([`rest-validation.md`](../../../docs/technical/rest-validation.md), « Bans de guilde »).
- **Corps absent** : `PUT …/bans/{user_id}` et `POST …/bulk-ban` ont un corps requis ⇒ `TryReadJsonObject`
  rend `50109` ; `DELETE …/bans/{user_id}` en déclare un mais NetCord n'en envoie pas : son validateur ne le lit
  pas. NetCord n'écrit `delete_message_seconds` que s'il est non nul : `{}` est le corps courant.
- **En-tête `X-Audit-Log-Reason`** : `FakeRestRequest.AuditLogReason` (vide = `null`). Le journal d'audit le
  reçoit sans rien faire (voir ci-dessous) ; un validateur ne le recopie dans son payload que si la ressource le
  stocke (ban). NetCord : `new RestRequestProperties { AuditLogReason = "…" }` passé en `properties:`.
- **Écrire au journal d'audit** (ADR 0023 ; [`state.md`](../../../docs/technical/state.md), « Journal d'audit ») :
  c'est l'**opération d'état** qui écrit, jamais un handler, et aucune ne reçoit l'auteur ni la raison en paramètre.
  Après tous ses refus et **avant sa première écriture**, `var entry = PrepareAuditUnderLock(guild,
  AuditLogAction.X, targetId, instant, options, changes)` (un brouillon par entrée ; `null` sans auteur ; peut lever en
  allouant l'ID ; `instant` est celui que l'opération a lu, sinon `null` : l'horloge n'est alors lue que si quelqu'un
  signe), puis, après ses `Publish`, `RecordAuditUnderLock(entry)`. Seulement là où l'opération **change** quelque
  chose : un geste sans effet (même s'il publie, comme le dépin d'un message non épinglé), un `changes` connu vide avant
  l'écriture ou un départ sur soi-même (`IsAuditAuthor`) ne préparent rien. Des `options` avec `Count` **fusionnent** d'elles-mêmes
  (même action, auteur, cible et salon, moins de cinq minutes). `changes` porte des valeurs typées (`AuditValue` :
  ajouter le type manquant et son écriture dans `AuditLogWire`), jamais du JSON. Une action qui compare un objet avant et
  après ajoute sa fonction à `State/AuditChanges.cs` (clés nommées comme le DTO de réponse ; jamais un secret comme le
  jeton d'un webhook) et enregistre par `RecordAuditUnderLock(entry, AuditChanges.X(before, after))` : sans changement,
  rien. L'entrée se prépare dans la méthode que la route partage avec ses voisines (`ApplyWebhookChangeUnderLock`), pas
  dans chaque route ; les routes à jeton et le seed n'ont pas d'origine et n'écrivent donc rien. Un test qui archive par
  l'horloge pendant une requête s'abonne aux faits **avant** d'avancer l'horloge : `SubscribeGateway` fait aussi courir
  la passe des échéances. Un test qui compte les faits
  d'une requête du bot écarte l'entrée par `WithoutAuditEntry(action)` (`State/StateTestSupport`), qui l'affirme. Un
  geste du seed qu'un modérateur peut signer lit `SeedGuard.ReadModeratorReason` avant tout autre contrôle, puis entoure
  l'opération de `using var origin = ActAsModerator(…)`, **y compris sans modérateur** (il efface l'origine ambiante).
  Une entrée consomme un Snowflake et ajoute un fait `AuditLogEntryCreated` : les tests qui comptent les faits d'un
  geste le voient. Tests : `Rest/AuditLog/AuditLogTestSupport` (`ReadLogAsync`, `ChangesOf`).
- **Pagination à curseur que NetCord inverse** (bans, membres, guildes de l'utilisateur, `members-search`) : lire
  d'abord `PaginationProperties<T>.Prepare`, les énumérateurs de pagination et le commentaire « Reversed for a
  reason » du convertisseur, **avant** de choisir l'ordre rendu ; ce que fait le fake et les défauts de `limit` :
  [`rest-pipeline.md`](../../../docs/technical/rest-pipeline.md), « Lire ». Tester les défauts par
  `SendRequestAsync` brut, et un curseur composite en `(long ms, ulong id)`, **jamais** en `DateTimeOffset`.
- **Termes de recherche** (`members-search`) et plages : un entier 64 bits (millisecondes) se lit en `long` avec
  `BIGINT_TYPE_COERCE`, **pas** par `ReadOptionalInteger` ; règles des termes :
  [`rest-validation.md`](../../../docs/technical/rest-validation.md), « Recherche de membres ».
- **Horodatage que NetCord repagine** (pins) : lire `RestClient.*.cs` (format de `AppendQueryParameter`) avant de
  choisir la précision ; `pinned_at` est coupé à la seconde et strictement croissant (`NextPinTime`).
- **Protéger le bot et le propriétaire** : deux étages distincts. La **hiérarchie** (appelant `Bot`,
  `CheckMemberBelowBotUnderLock`) refuse le bot lui-même, le propriétaire et tout rang égal ou supérieur. Les règles
  de **tout appelant**, seed compris, sont peu nombreuses : le propriétaire ne sort pas (kick, ban), le bot n'est pas
  banni (`CannotBeBanned`), ni le propriétaire ni un administrateur ne sont mis en timeout.
- Pièges NetCord : `Role.RawPosition` (pas `Position`) ; `Role.Colors.PrimaryColor.RawValue` ; `RoleOptions.Colors`
  prend un `RoleColorsProperties(Color)` ; `ImageProperties(ImageFormat, ReadOnlyMemory<byte>)` n'accepte pas un
  littéral de collection (`new byte[] { … }`) ; `ImageProperties.Empty` écrit `null` (efface l'image) ;
  `TimeOutUntil = default(DateTimeOffset)` écrit `null` ; `Nickname = ""` efface le pseudo (`null` n'est jamais
  envoyé) ; `GetGuildUsersAsync` et `GetGuildBansAsync` n'ont pas de `cancellationToken` (`.WithCancellation(Ct)`,
  `.ToListAsync(Ct)`) et la première pagine jusqu'à une page plus courte que `BatchSize` (une dernière requête
  vide quand le total est un multiple) ; `GuildUser.GetInfoAsync()` envoie une recherche `user_id` avec `limit`
  1 ; `GuildUser.JoinedAt` est `DateTimeOffset?` ; `GuildBulkBan.BannedUsers`/`FailedUsers` sont des listes
  d'`ulong`.
- Tests : le bot est le membre d'ID le plus petit (il ouvre tout listing trié par ID) ; chaque guilde par défaut
  compte **un membre et un utilisateur de plus** (le propriétaire) et un ID alloué juste après la sienne
  (premier fait d'une guilde = `UserCreated`) ; semer un membre avec pseudo/rôles/timeout/date d'adhésion par
  `guild.Member("alice", options: new() { RoleIds = [role], Nickname = "Nick" })` ; un rôle par `guild.Role("Nom")`, sans
  permission, ou avec ses réglages par `guild.Role("Admins", options: new() { Permissions = Permissions.Administrator })`,
  les permissions d'un rôle existant (`@everyone` : `guild.Id`) se remplaçant par `guild.SetRolePermissions`, jamais par
  `State.CreateRole` hors des tests d'état (250 rôles : une guilde `botPermissions: 0` puis
  `for (i = 1; i < FakeDiscordState.MaxRolesPerGuild; i++)`, le rôle géré du bot comptant sinon) ; des membres qui rejoignent à des instants
  différents = `FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock })` avec un
  `FakeTimeProvider(VirtualTimeProvider.DefaultNow)` avancé entre deux `guild.Member(...)` ; un corps JSON
  interpolé avec beaucoup d'accolades ne passe pas même en `$$$"""` : `"""…ROLE…""".Replace("ROLE", …)` ;
  semer un banni par `guild.Ban(userId, "reason")` (même opération d'état que la route, sans purge, sans entrée
  dans `Recorded.Requests`, y compris dans une guilde `withBot: false` ; le bot lève `ArgumentException`, le
  propriétaire `InvalidOperationException`) et **ne pas** passer par `State.BanGuildUser(StateCaller.Fixture, …)` ; un message
  ancien par `channel.Message("x", author, IdAt(Now - …, compteur))` avec un compteur **jamais égal** à celui
  d'une ressource déjà créée à la même milliseconde (`IdAt(Now, 1)` entre en collision avec l'ID de la guilde
  seedée : décaler d'une minute).

**Permissions** (ADR 0019 ; `State/RoutePermissions.cs`, `FakeDiscordState.Permissions.cs`)

Calcul, rôle du bot et notions « vu » et « accessible » : [`state.md`](../../../docs/technical/state.md),
« Permissions » ; déclaration : [`rest-pipeline.md`](../../../docs/technical/rest-pipeline.md), « Permission d'une
route » ; table par route : [`rest-validation.md`](../../../docs/technical/rest-validation.md), « Permissions ».

- **Toute liaison à portée déclare** `RouteScope.Channel(permissions: …)` ou `RouteScope.Guild(profile, order,
  permissions: …)`, paramètre obligatoire : une constante de `RoutePermissions` (`None` quand elle n'exige rien à la
  portée), ajoutée aussi à `DeclaredRoutePermissions` de `RouteScopeArchitectureTests`.
- **Un fil est un salon** (ADR 0020 ; [`state.md`](../../../docs/technical/state.md), « Fils ») : toute opération
  qui résout un salon en reçoit un. Une nouvelle route de salon décide ce qu'elle en fait (le refuser :
  `channel.Thread is not null` ⇒ `CannotExecuteOnChannelType`), passe `threadPermissions:` à
  `RouteScope.Channel` quand un fil demande un autre droit (l'opération relit la même constante), lit les
  overwrites par le parent (`OverwrittenChannelUnderLock`), et parcourt `guild.ThreadIds` en plus de
  `ChannelIds` si elle doit atteindre les fils. Un instantané qui doit montrer `member` vient de
  `SnapshotOfChannelUnderLock`, pas de `ToSnapshot()`.
- **Archivage paresseux** ([`state.md`](../../../docs/technical/state.md), « Archivage et verrou ») : une opération
  résout son salon par `ResolveOperationChannelUnderLock`, jamais par `_access.ResolveChannel` (réservé à
  `ResolveChannelScope`, qui ne doit rien écrire) ; elle écrit avec l'instant qu'il rend. Un fil se montre aussi hors de
  ses routes (`message.thread`, salons `resolved`) : un chemin qui atteint un salon ou un message **sans** résoudre son
  salon (route à jeton, réponse à une interaction, photographie pour un test) appelle
  `RunDeadlinesOfChannelUnderLock` avant de rien lire ni écrire ; test : le fil échu vu par ce chemin, **sans**
  lecture préalable du fil (`ThreadLazyArchivalTests`). Une écriture dans un salon
  décide ce qu'elle fait d'un fil archivé ou verrouillé (`CheckThreadMessagesWritableUnderLock`,
  `…RemovableUnderLock`, `CheckThreadNotArchived`), avant toute écriture. Une lecture qui énumère des fils ou une
  projection lance `RunDeadlinesUnderLock(guild, …)` avant de lire. Tests : horloge `FakeTimeProvider` avancée au-delà de
  l'échéance.
- **Échéances** ([`state.md`](../../../docs/technical/state.md), « Sondages », « Où la passe est lancée ») : toute
  opération d'état résout une guilde par `ResolveOperationGuildUnderLock` et un salon par
  `ResolveOperationChannelUnderLock`, jamais par `_access.ResolveGuild`/`ResolveChannel`
  (`Architecture/OperationResolverTests` l'impose) ; un chemin qui ne résout rien mais montre ou crée un message appelle
  `RunDeadlinesUnderLock`, avec l'instant déjà lu s'il en a un. **Un seul instant par opération** : après la première
  lecture de l'horloge, toute résolution suivante reçoit cet instant (`ref now`), sinon la passe peut allouer un ID plus
  récent et le générateur refuse le suivant ; test : `FakeTimeProvider.AutoAdvanceAmount` au niveau de l'état. Une
  nouvelle échéance s'ajoute à cette fonction, pas aux
  opérations ; son test : horloge avancée, **cette seule opération**, puis l'assertion (`Rest/Polls/PollExpiryTests`).
- **Retrait d'un message** : toujours par `ForgetMessageUnderLock`, seul retrait de `_messages` (il tient les index
  dérivés, dont `_openPolls`). Un message qui peut porter un sondage est écrit par `StoreMessageUnderLock`.
- **Pagination par date que NetCord écrit à la seconde** (listes de fils archivés) : `archive_timestamp` passe par
  `NextArchiveTime` (à la seconde, strictement croissant par parent) ; tester une itération NetCord avec un petit
  `BatchSize` et une page pleine de la taille par défaut.
- **Membres d'un fil** ([`state.md`](../../../docs/technical/state.md), « Membres ») : une opération nouvelle qui fait
  écrire un utilisateur dans un salon appelle `JoinAsAuthorUnderLock` avant de publier le message (sauf webhook et
  interaction, qui n'ajoutent personne) ; tout retrait d'un membre de guilde appelle `RemoveFromThreadsUnderLock`.
- **L'opération d'état rejuge** avec la même constante, sous son verrou, après l'accès et avant sa cible
  (`CheckChannelPermissionsUnderLock`, `CheckPermissionsUnderLock`, ou l'argument `required` de `TryGetMessage`,
  `ResolveRole` et `ResolveMember`). Une permission qui dépend du corps ou de la cible n'est jugée que là (modèle :
  `CheckMemberUpdateUnderLock`, un champ envoyé = sa permission). `Fixture` n'est jamais jugé.
- **Hiérarchie** : `CheckRoleBelowBotUnderLock(caller, guild, role, position?)` et
  `CheckMemberBelowBotUnderLock(caller, guild, member)`, après l'existence de la cible ; ne jamais comparer des
  positions à la main (`RankOf`). **« N'accorder que ce qu'on a »** : `CheckGrantedBits(caller, granted, held,
  resourceId)`, `held` étant la base que l'opération choisit ; comme ses arguments sont évalués avant l'appel, garder
  `caller == StateCaller.Bot &&` devant quand `held` se calcule à partir du membre bot.
- **Un refus de permission à un autre statut** (400 du lot de positions de rôles) a son `StateFailureKind` et sa
  fabrique (`RolePositionForbidden`).
- **Droit qui dépend de la cible** (créateur d'un emoji, première réaction) : la liaison déclare `None` (ou le seul
  droit commun), l'opération cherche la cible (`Unknown *`) puis juge, avec une `RequiredPermissions` privée à son
  fichier ; `Any` pour « l'une ou l'autre ». Une route **sans portée** (`/webhooks/{webhook_id}`) juge de même, par une
  résolution commune à ses écritures (`ResolveManagedWebhookUnderLock`).
- **Écrire un message** (routes, callbacks, webhooks) : `ApplyMentions` et ses deux appelants d'édition exigent un
  `MessageWritePermissions`, choisi par **l'opération qui écrit** (`ChannelWritePermissionsUnderLock(caller, channel)`
  pour une route de salon, `MessageWritePermissions.From(WebhookPermissionsUnderLock(webhook, channel))` pour le jeton
  d'un webhook entrant, `InteractionWritePermissions(interaction)` pour celui d'une interaction), jamais déduit du
  message ; un filtre, pas un refus. Tout ce que la permission de l'écrivain retire d'un texte s'applique au début
  d'`ApplyMentions` (mentions, emojis d'une autre guilde) : un nouveau chemin d'écriture doit y passer. `tts` se filtre
  de même, à la création. Un droit qui dépend de ce que porte le corps se
  calcule en une seule `RequiredPermissions` (`ContentPermissions`), jugée avant la première allocation d'ID. Avant de
  refuser en `50013`, cherche dans la table des codes (`opcodes-and-status-codes.mdx`) un code qui décrit exactement le
  refus (`160002`, `50173`) : il a alors sa `StateFailureKind`.
- **Lecture qui masque un champ sans refuser** (`user` d'un emoji ou d'un sticker) : drapeau `…Hidden` sur le
  snapshot, posé par l'opération, omis par le `*Wire` ; les faits et les objets imbriqués gardent leur rendu.
- **Aucun handler de `Rest/` ne lit de bit** (garde : `NetCord.Permissions.X`, `AllPermissions`,
  `PermissionsUnderLock`).
- L'accès au salon (`50001`) vient de `GuildAccess` : rien à écrire dans une nouvelle route de salon. Une liste qui
  énumère des salons filtre par `IsViewedUnderLock`.
- **Tests** : une guilde seedée donne `Administrator` au bot. Pour prouver un refus : `Seed.Guild("Test",
  botPermissions: 0)` puis `guild.SetRolePermissions(guild.Id, …)` avec les seuls bits voulus
  (`Rest/RoutePermissionPipelineTests.cs`) ; `botPermissions: 0` aussi pour compter les rôles d'une guilde ou mettre
  le bot en timeout par le seed. Un fichier `<Famille>PermissionTests.cs` part de `PermissionTestSupport.Plain(…)`
  (`Grant`, `Missing`, `NoAccess`). Un test d'**état** qui crée sa guilde par `CreateGuild(WithBot: true)` donne un
  bot **sans** rôle géré : pour une opération jugée, lui accorder ses droits par `@everyone`
  (`UpdateGuildRole(StateCaller.Fixture, …)`). NetCord : `Role.Tags.BotId`, `TriggerTypingAsync`,
  `GetChannelPinsAsync(…, cancellationToken:)`.
- **Tests de hiérarchie** : `Rest/HierarchyTestSupport.cs` (`Ranks` : bot sans `ADMINISTRATOR`, rôles `Low`, `Own` et
  `High`, `Target("lower"|"equal"|"higher"|"owner"|"bot")`). Un test qui fait agir le bot sur des rôles ou des membres
  sans rien prouver des permissions seed la guilde avec `ownerId: discord.ApplicationId, botPermissions: 0` (le
  propriétaire peut tout) : avec la guilde par défaut, un rôle `AboveBot` et le rôle du bot restent hors d'atteinte.
  NetCord : `Permissions.KickUsers`, `BanUsers`, `MuteUsers`, `DeafenUsers`, `MoveUsers`, `ModerateUsers` (pas
  `*Members`).

**Overwrites de salon** (`FakeDiscordState.Overwrites.cs` ; [`state.md`](../../../docs/technical/state.md),
« Overwrites »)

- Une liste d'overwrites ne se modifie que par l'état : `PublishOverwritesUnderLock` (un salon) ou
  `SyncedChildrenUnderLock` **avant** l'écriture puis `PublishSyncedChildrenUnderLock`. Une nouvelle opération qui
  écrit la liste d'une catégorie et oublie ce couple casse la synchronisation.
- Toute nouvelle écriture d'une entrée par le bot passe par `CheckOverwriteGrantUnderLock` ; une copie (naissance,
  synchronisation, `lock_permissions`) n'est pas jugée.
- Une ressource qui peut être la cible d'un overwrite (rôle) les retire dans le commit de sa suppression.
- Tests : `channel.SetPermissionOverwrite(cible, allow, deny)` sur les poignées de salons (jamais jugé). Pour un
  refus par salon, partir de `PermissionTestSupport.Plain(…)` et poser l'overwrite sur `@everyone` (`guild.Id`) ou sur
  `discord.ApplicationId`. NetCord : `PermissionOverwriteProperties(id, type) { Allowed, Denied }`,
  `PermissionOverwriteType.User` pour un membre, `channel.PermissionOverwrites[id]` en lecture.

**Emojis et stickers** (`Rest/Routes/{Emojis,Stickers}/`, `State/{Expressions,Stickers}.cs`,
`FakeDiscordState.{Emojis,Stickers}.cs`)

Modèle, opérations et règle des réactions : [`state.md`](../../../docs/technical/state.md), « Emojis et stickers » ;
champs et refus : [`rest-validation.md`](../../../docs/technical/rest-validation.md), « Emojis et stickers ».

- **Ce que porte l'objet guilde** (emojis, stickers) va dans `GuildSnapshot`, rempli par `SnapshotOf` :
  le REST, `GUILD_CREATE` et `GUILD_UPDATE` le rendent sans toucher à `Gateway/`.
- **Image en data URI** : `ImageData.TryDecode(value, allowAvif, out DecodedImage)` (format déclaré, octets,
  `IsAnimated`) ; `ImageData.TryGetHash` pour une image dont l'API rend un hash.
- **Multipart à champs de formulaire** (sticker, sans `payload_json`) : chercher les parties de `RestMultipart`
  par leur `Name` (`Text` pour un champ, `Content` et `ContentType` pour un fichier). NetCord envoie le nom de la
  pièce jointe comme champ `name` d'un sticker : un test nomme l'attachement comme le sticker attendu.
- **Route d'application** : un `application_id` inconnu est un refus de l'état (`UnknownApplication`, `10002`),
  après la validation.
- **DTO partagé entre une route et une liste imbriquée** : la propriété que la liste imbriquée omet (`user`) est
  nullable `WhenWritingNull`, et l'appelant du `*Wire` la demande (`EmojiWire.ToEmoji(emoji, withUser:)`).
- Tests : un `name:id` avec lequel réagir se sème d'abord (`guild.Emoji("wave", id: …)` ou
  `discord.Seed.ApplicationEmoji("wave")`), sinon 400 `10014` par REST et `InvalidOperationException` par le seed.

**Invitations** (`Rest/Routes/Invites/`, `State/Invites.cs`, `FakeDiscordState.Invites.cs`)

Modèle, ordre des refus et messages : [`state.md`](../../../docs/technical/state.md), « Invitations » ;
champs et ordre : [`rest-validation.md`](../../../docs/technical/rest-validation.md), « Invitations ».

- **Ressource adressée par une clé qui n'est pas un ID** (`/invites/{code}`) : le validateur ne lit pas de
  snowflake, le code est une chaîne opaque que l'état cherche (`UnknownInvite`). Un code n'est jamais un `50035`.
- **Lecture publique** (inventaire `Bot | Anonymous`) : l'opération d'état prend quand même un `StateCaller`
  (règle d'isolation de `RestIsolationTests`) mais ne s'en sert pas pour restreindre ; test avec
  `discord.CreateAnonymousRestClient()`.
- **Valeur dérivée du générateur de Snowflakes, jamais `Random`** : un identifiant qui n'est pas un snowflake
  (code d'invitation) se tire de `ResolveNewId(null, now)` (+ `_assigned.Add`) puis se mélange ; deux fakes
  identiques donnent la même suite, et un refus n'a rien alloué (les contrôles précèdent l'allocation).
- **Expiration sans minuteur** : une entité qui expire est oubliée paresseusement par une purge appelée au début de
  chaque opération de la famille, avec **la même** lecture d'horloge (`PurgeExpiredInvitesUnderLock(now)`), sans fait
  (hypothèse : Discord n'annonce pas l'expiration). Tests : `FakeTimeProvider` + `clock.Advance` à la seconde
  près (`InvitesTestSupport.CreateWithClock`).
- **Entité rattachée à un salon** : sa purge à la suppression du salon dépend de son event, pour toute nouvelle
  entité aussi. Sans event de suppression à elle (messages) : purge silencieuse dans `RemoveChannelUnderLock`, qui ne
  publie rien. Avec un event de suppression (invitations) : `DeleteChannel` la retire et publie son fait avant de
  retirer le salon, dans le même commit (`DeleteInvitesOfChannelUnderLock`). Ordre et exceptions : skill
  `fake-gateway-event`, « Ressource qui disparaît avec son parent » ;
  [`state.md`](../../../docs/technical/state.md), « Invitations ».
- **Corps absent = défauts** quand NetCord n'envoie pas de corps sans propriétés (`CreateGuildChannelInviteAsync(id)`),
  bien que la doc exige `{}` : tester par le vrai appel **et** par un `SendRequestAsync` brut. Un corps multipart
  non servi répond `50109`.
- **Réutilisation d'une ressource « similaire »** : décidée sous le verrou **avant** d'allouer, rend la ressource
  existante sans fait ; `unique: true` la désactive.
- NetCord : `GetInviteAsync` écrit toujours `?with_counts=…&with_expiration=…` (`with_expiration` n'est pas dans
  la spec : ignoré) ; `RestInvite.Uses/MaxUses/Temporary/CreatedAt` sont `null` quand la réponse omet les
  métadonnées ; `GetGuildChannelInvitesAsync` rend une `IReadOnlyList`, `GetGuildInvitesAsync` un `IEnumerable` ;
  une guilde seedée compte le bot **et** le propriétaire comme membres.

**Valeurs posées par le seed seul** (amendement 04H de l'ADR 0004, invitations)

- Un refus qu'aucune requête ne peut provoquer (invitation née échue) est un `StateFailureKind` **sans** fabrique
  `DiscordError` : n'invente pas de code Discord. Le message est écrit dans `SeedGuard`, et `DiscordErrorTests` fige
  l'absence de code.
- Une date donnée par le seed peut valoir n'importe quoi, `DateTimeOffset.MaxValue` compris : toute addition de durée
  plafonne (`InviteEntity.ExpiryOf`) au lieu de lever `ArgumentOutOfRangeException` à la lecture.

**Gestes de tiers par le seed** (amendements 04F, 04G et 04N de l'ADR 0004)

- Un geste que le bot ne peut pas faire (retirer un membre, épingler au nom d'un autre) est une méthode de
  poignée qui appelle **l'opération d'état de la route** avec `StateCaller.Fixture`, via un helper de
  `SeedGuard` (`RemoveMember`, `PinMessage`) : pas de requête REST, rien dans `Recorded.Requests`, les mêmes
  faits que la route. Un refus d'état devient une `InvalidOperationException` décrite par `SeedGuard.Describe` ;
  un `StateFailureKind` que le seed rencontre pour la première fois reçoit son message dans `Describe`.
- **Un tiers en vocal** : `voice.Join(userId, new() { SelfMute = true })`, `voice.Leave(userId)`,
  `guild.SetMemberMute` et `SetMemberDeaf` (membre **en vocal**), jamais `State.SetVoiceState(StateCaller.Fixture, …)` ;
  celui-ci ne reste que pour les tests de l'opération elle-même (guilde inconnue, autre session). Le bot entre en vocal
  par `client.UpdateVoiceStateAsync`, puis le seed le déplace ou le déconnecte. Un test qui a un `GatewayClient` ne peut
  pas aussi appeler `State.SubscribeGateway()` (un seul abonné) : observer les events du client.
- Une poignée de salon n'a pas l'ID de sa guilde : l'opération d'état la résout **sous le verrou** à partir de l'ID du
  salon (`JoinVoiceChannel`), le seed ne la lit pas avant.
- **La présence d'un tiers** : `discord.Seed.SetPresence(userId, UserStatusType.Online, new() { … })` (par
  utilisateur, remplacement entier), jamais `State.SetPresence(StateCaller.Fixture, …)` hors des tests de l'opération.
  Une lecture qui joint des présences à des membres les prend **sous le même verrou** qu'eux (`MembersById`,
  `GuildProjection`), jamais par une seconde opération d'état ([`state.md`](../../../docs/technical/state.md),
  « Présences »).
- Un refus dont le message dépend du geste (`UserNotConnectedToVoice` : bot hors vocal, départ d'un autre salon, mute hors
  vocal) se traduit dans chaque méthode de `SeedGuard`, sur `Failure.Kind`, avant `Unwrap`.
- Dans un salon (poignées de messages : texte, voix, DM), les gestes d'un autre utilisateur sont `Reaction`, `Pin`,
  `Typing`, `EditMessage`, `DeleteMessage` et `RemoveReaction` ; un nouveau geste s'ajoute aux **trois** poignées.
  Un geste qui écrit au nom d'un utilisateur passe par `UnwrapInChannel` (message propre au salon privé sans le bot).
- La réponse d'un tiers est une option de création, pas un geste : `channel.Message("x", author, options: new() {
  ReplyTo = id, MentionRepliedUser = false })`. Un test qui met en scène une réponse passe par elle ;
  `State.CreateMessage(StateCaller.Fixture, …)` ne reste que pour ce que le seed n'expose pas (`fail_if_not_exists:
  false`, forward). Un refus d'état dont le message cite le salon se traduit dans `SeedGuard`, avant `Unwrap`.
- **Une règle de la route qui ne borne que le bot** (les stickers « in the server ») : l'opération d'état la juge selon
  l'auteur (`caller == StateCaller.Bot || author.Id == _botId`), le seed admet le reste pour un tiers et un message
  seedé du bot reste un message qu'il a pu envoyer. Une borne commune à la route et au seed est une constante de l'état
  (`FakeDiscordState.MaxMessageStickers`) : `Seed/` ne lit pas une borne dans `Rest/`. Un message à stickers se sème par
  `channel.Message("", author, options: new() { StickerIds = [sticker] })`, jamais par `State.CreateMessage` hors des
  tests d'état.
- Une route idempotente qui ne fait rien ne suffit pas à un geste : le geste lève quand l'opération rend `false`
  (`RemoveReaction`), un test qui le demande a une erreur.
- Une règle qui ne vaut que pour la route se garde sur l'appelant (permissions et hiérarchie, qui interdisent au bot
  de s'expulser ou de se mettre en timeout : `StateCaller.Bot` seulement) ; tester les deux appelants dans `State/`
  (`MemberRemovalStateTests.cs`, `MemberUpdateStateTests.cs`).
- Deux voies pour un réglage : des **options** pour l'état à la création (`SeededMemberOptions`, `SeededRoleOptions`,
  `SeededMessageOptions` : un seul fait de création, porteur des valeurs) et des **gestes** pour le changer ensuite
  (`SetMemberRoles`, `SetMemberNickname`, `SetMemberTimeout`, `SetRolePermissions` : fait seulement si une valeur
  change). Une valeur que les deux voies contrôlent se lit par une même fonction de `SeedGuard`, avant l'état.
- Quand la valeur dépend de l'horloge, le seed passe **une durée, jamais un instant** (`TimedOutFor`) : l'état la
  compte sur sa lecture d'horloge (`UpdateMemberInput.TimeoutDuration`), aucun `TimeProvider` dans `Seed/`.
- Un instant donné par le test (`JoinedAt`) est ramené en UTC dans l'état : les `*Wire` écrivent `ToString("O")`
  sans conversion.
- Tests : `Facade/SeedRemoveMemberTests.cs`, `Facade/SeedPinTests.cs`, `Facade/SeedGesturesTests.cs` (les trois
  poignées par un seul jeu de délégués) ; compter les messages d'un salon par
  `discord.State.ListMessages(StateCaller.Fixture, id, limit: 100).Value.Length` ; prouver « aucun ID consommé »
  par un `ScriptedGenerator` en `FakeDiscordOptions.SnowflakeGenerator`. Retirer le bot dans le handler
  d'`ExecuteAsync`, avant `SendResponseAsync`, prouve qu'une route à jeton reste acceptée.

**Routes « du bot »** (`/users/@me/guilds`)

- Le départ du bot est `MemberRemoved` de l'utilisateur du bot, pas un fait dédié ; toute opération qui retire
  aussi le bot (ban, expulsion du bot) reste sur ce fait.
- `permissions` d'une guilde du bot : la valeur calculée (`GuildPermissionsUnderLock`, « Permissions » plus
  bas).
- `GetCurrentUserGuildsAsync(GuildsPaginationProperties)` écrit `?with_counts=True&limit=N[&after=ID]` ;
  `WithCounts` ⇒ `RestGuild.ApproximateUserCount`/`ApproximatePresenceCount`, sinon `null`.
- Tests : `discord.Seed.Guild("Owned", ownerId: alice)` (jamais `State.CreateGuild` + `AddMember` du
  propriétaire : déjà membre) ; à égalité de `joined_at` le propriétaire (ID plus grand) précède le bot dans
  les tris décroissants.

**Commandes d'application** (`/applications/{application_id}/commands…`, `…/guilds/{guild_id}/commands…` ;
`Rest/Routes/Commands/`, `State/ApplicationCommands.cs`, `FakeDiscordState.Commands.cs`)

Modèle, règles de l'état et refus : [`state.md`](../../../docs/technical/state.md), « Commandes d'application » ;
champs, ordre et messages : [`rest-validation.md`](../../../docs/technical/rest-validation.md), « Commandes
d'application » ; `data.id` d'une interaction : [`interactions.md`](../../../docs/technical/interactions.md).

- Une opération d'état par portée optionnelle (`ulong? guildId`, `null` = globale) et **un seul** contrôle
  `CheckCommandScope` ; les deux familles de routes partagent handlers et validateurs (le validateur lit
  `guild_id` seulement si `request.RouteParameters` le contient). Ces routes n'ont **pas** de portée de pipeline.
- **Valeurs détachées à égalité structurelle** : collections en `EquatableArray<T>`, **jamais** un
  `ImmutableArray` nu (égalité par référence), pour que `existing.Definition != incoming` dise « rien n'a
  changé » : un `POST`/`PUT`/`PATCH` identique ne change ni `version` ni état et ne publie rien. L'égalité vaut
  **à ordre égal** : les localisations sont triées par locale ; l'ordre des `options` et des `choices` compte.
- Une option n'a que les champs de son type : le DTO unique laisse le reste `null`/omis (`WhenWritingNull`) et
  `min_value`/`max_value`/`value` sont des `JsonNode` ([`rest-pipeline.md`](../../../docs/technical/rest-pipeline.md),
  « Écrire »).
- **Remplacement en bloc** (`PUT`) : planifier d'abord, écrire ensuite ; un refus ou une faute du générateur ne
  laisse rien ; une entrée désigne sa cible par `id` puis par (type, nom), **en deux passes**.
- **Ce qui dépend du type est jugé par l'état** (`PATCH` ne connaît pas le type à l'étape structurelle) ; les
  champs sans objet pour le type sont validés puis **ignorés**.
- **Une règle jugée par deux étages = une seule fonction** : les 8000 caractères sont `CommandRules.SizeOf`,
  appelée par le validateur (`POST`/`PUT`, `DiscordError.AddCommandTooLarge`) **et** par l'état (`PATCH`, sur la
  définition résultante).
- **Limite par jour** : ne compter que les **créations**, contrôler **avant** d'allouer un ID, refuser un `PUT`
  en entier.
- **Projection selon la lecture** : `CommandLocalization` choisit entre dictionnaires et `*_localized` ; seules
  les deux routes de liste le fixent. Un champ de spec facultatif que seule une lecture écrit = propriété
  `WhenWritingNull` du DTO.
- **Route sans chemin de succès** (`PUT …/permissions`, Bearer exigé) : le validateur ne lit que les IDs, le
  handler répond l'erreur du catalogue (`BotsCannotUseThisEndpoint`, 403 `20001`) ; un test arrange l'état par
  le **seed** (`guild.SetCommandPermissions(commandId, [new ApplicationCommandGuildPermissionProperties(...)])`,
  amendement 04J de l'ADR 0004 : types de NetCord, cibles contrôlées dans l'état, appelant `Fixture`), pas par
  l'opération d'état, que seuls les tests de l'opération elle-même appellent. À retenir pour toute route
  « OAuth2 only » que la spec liste aussi pour `BotToken` : le geste que Discord réserve à un administrateur ou à
  un jeton Bearer devient une méthode du seed (comme `Ban`, `RemoveMember`) ; de même `PUT …/recipients` d'un group DM : l'opération d'état ne fait
  que les contrôles, le handler répond `InvalidOAuth2AccessToken()`.
- NetCord : `ApplicationCommandOptionProperties` n'a qu'un constructeur `(type, name, description)`
  (`ApplicationCommandOptionType.Double` pour NUMBER) ; `MinValue`/`MaxValue` sont des `double?` ;
  `default_member_permissions` part en **chaîne** (`DefaultGuildPermissions = 0` écrit `"0"`) ; NetCord
  n'envoie jamais `null` (tester `name_localizations: null`, `options: null` à la main) ;
  `ApplicationCommandServiceManager.RegisterCommandsAsync(rest, applicationId, guildId?)` fait un seul `PUT` et
  exige des modules `ApplicationCommandModule<ApplicationCommandContext>` à méthodes d'instance ;
  `Get*ApplicationCommandsAsync` n'a **pas** de `withLocalizations` : tester la query par
  `rest.SendRequestAsync(HttpMethod.Get, $"/applications/{id}/commands", "?with_localizations=true", …)`, la
  locale par `new RestRequestProperties { Localization = "fr" }` (⇒ `Accept-Language`) ; `X-Discord-Locale` et
  les listes à qualités ne s'envoient pas par NetCord : `CreateRealRoutesHarness()` +
  `new FakeRestRequestHandler(harness.Context)` et un `HttpRequestMessage` à la main.
- Tests : `discord.ApplicationId` est l'ID de l'application **et** du bot ; `Seed.Guild("Elsewhere", withBot: false)`
  pour `50001` (`guild.InstallApplication()` sur une telle guilde ouvre les seules routes de commandes de guilde :
  la guilde, ses sous-ressources, ses salons et la Gateway restent ceux d'une guilde sans le bot) ; le statut du dernier appel se lit par
  `discord.Recorded.Requests[^1].StatusCode` (201 contre 200) ; un `params T[]` de `record struct` ne se remplit
  pas avec des `new(…)` cible-typés (CS8752) : fabrique de test ; un message d'un champ imbriqué se lit par
  `FieldErrors(exception, "options", "0", "name")`, et l'erreur d'une entrée de `PUT` par
  `FieldErrors(exception, "1")` ; limite par jour : horloge `FakeTimeProvider` et un « churn » (créer puis
  supprimer) × 200 ; taille exacte : `CommandSizeLimitTests.SizedCommand` (8000 pile ; une localisation ne compte
  que si elle dépasse la valeur par défaut).

**Messages, pins, réactions**

- Une sous-ressource d'un message (réactions) vit **sur `MessageEntity`**, ses opérations résolvent par
  `TryGetMessage(caller, …)` (salon `10003`/`50001`, puis message `10008`). Un champ relatif à l'appelant (`me`)
  se calcule par `MessageEntity.ToSnapshot(…, viewerId)` avec le bot, jamais dans `Rest/`. Une propriété que
  Discord omet sans valeur (`reactions`) est un DTO nullable `WhenWritingNull` rendu `null` quand la liste est
  vide.
- Un `StateFailureKind` sans corps `50035` propre (`UnknownEmoji`, `MaxReactions`) a sa fabrique, son entrée
  `FromStateFailure` et son entrée `TryCreateSimple`.
- **Segment de route qui désigne une ressource sans ID** (`emoji_name`) : le validateur l'analyse avec une aide
  de domaine (`ReactionEmoji.TryParse`, dans `State/`) sans rien refuser et passe `null` à l'état quand le
  segment n'en est pas un : c'est l'opération qui répond (`10014`), **après** le salon et le message ; un test qui
  envoie un segment brut passe un littéral interpolé (NetCord encode `%` et `:` : on ne peut pas simuler un
  pourcentage mal formé).
- Un même code dont le **statut dépend de la route** (`10014` : 400 sur les routes de réactions, 404 pour une
  ressource d'emoji) a **une fabrique par statut**, chacune avec son entrée `TryCreateSimple` ; `FromStateFailure`
  n'en rend qu'une, les handlers de l'autre famille traduisent le kind eux-mêmes (`ReactionRoutes.ToError`).
- **Message système créé par une opération** (pin ⇒ type 6) : construit **dans** l'opération d'état, sous le
  même verrou, sans passer par `CreateMessage`. **Opération sans mutation qui publie un fait** (`TriggerTyping` ⇒
  `TypingStarted`) : `NextChangeNumber()` + `Publish`, rien de stocké.
- Un salon sans chat (catégorie, forum, media) : l'envoi rend `50008`, la liste `[]` et la suppression en masse
  `204` (observé, UR-011), la liste des pins une page vide et la saisie `204` (observé, UR-017) ; les routes qui
  visent **un message** rendent `10008`. Ne pas déduire le comportement d'une route de celui d'une voisine. Un refus de `crosspost` ne committe **aucun** fait (ordre des
  refus : [`state.md`](../../../docs/technical/state.md), « Messages, pins et réactions »). La règle de type de
  message supprimable est `FakeDiscordState.IsDeletableMessageType` ; semer un message système par `discord.State.CreateMessage(
  StateCaller.Fixture, new CreateMessageInput(channel, authorId, "", Type: 1))` (le seed public n'a pas de type).
- **Texte d'un message** (mentions) : un message Components V2 n'a pas de `content`. Une création appelle
  `ApplyMentions`, qui choisit seule le texte (`MentionTextsOf`) ; **toute opération qui édite un message** appelle
  `RebuildEditedMentions(…, sendsContent, sendsComponents)` **après** avoir écrit contenu, composants et drapeaux,
  sans condition à elle. Ne jamais lire `Content` seul pour ce qu'un message dit
  ([`state.md`](../../../docs/technical/state.md), « Texte lu pour les mentions »).
- **Un message, une projection** : tout chemin qui montre un message (routes de salon, dispatchs Gateway, payloads
  d'interaction, routes à jeton) passe par `MessageWire.ToResponse`, qui écrit les `components` gardés par l'état
  (`MessageSnapshot.Components`, `[]` si `null`). Un nouveau champ de message que l'état garde s'ajoute **là**, jamais
  dans une seconde projection. Les composants se lisent **toujours** par `ComponentValidation.ReadMessageComponents(root, "components",
  ComponentValidation.ModeOf(flags, creating), errors, out array)` (`Rest/ComponentValidation.cs` : tableau, 40 au plus,
  structure, puis `MessageComponents.Normalize`), jamais par un lecteur local : `flags` est lu **avant**, `creating` est
  vrai pour un message qui naît (création, callbacks 4 et 5, followup) et faux pour une édition (callback 7, `PATCH`), dont le mode est alors `null` (`ComponentMode?` : le drapeau **stocké** décide, la phase 1 ne juge pas le premier niveau) ; **toute opération d'état qui édite un message** appelle `MessageComponents.CheckTopLevel(EditedFlags(message, input.Flags), composants)` avant l'emptiness et avant toute écriture, et lui donne un refus portant le `ComponentsRefusal` (`StateFailureKind.InvalidMessageComponents`, `InteractionCallbackRefusal.InvalidComponents`, `InteractionWebhookRefusal.InvalidComponents`), traduit par `DiscordError.InvalidMessageComponents` ; les drapeaux d'une édition passent **toujours** par `EditedFlags` (`SUPPRESS_EMBEDS` posé ou retiré, `IS_COMPONENTS_V2` posé jamais retiré), jamais par un masque local ;
  une nouvelle route de message appelle ce lecteur et teste ses refus par un `50035` à `components.N…` (`data.components`
  pour un callback). Règles et hypothèses de codes : `rest-validation.md`, « Composants des messages ». Un type de
  composant de plus (V2, M2-06) = une branche de `ComponentValidation.Read`, pas un contrôle dans la route. Un test de
  théorie sur `ComponentMode` (type `internal`) prend un `int`. Une route qui crée passe toujours un tableau (`MessageComponents.Empty` sans
  composant) ; la liste d'un message **stocké** n'est jamais `null` (`MessageEntity.Components` est un `JsonElement`,
  `[]` au minimum, y compris pour le seed et le message système d'un pin), une entrée d'**édition** passe `null` pour
  « inchangés ». Tout contrôle d'emptiness (`50006`) compte les composants (`MessageComponents.HasAny`, paramètre
  `JsonElement?` à cause des entrées d'édition). Une nouvelle écriture de composants dans l'état passe par
  `CompleteComponents` (surcharge `JsonElement` quand la liste est connue). Le **seed** de composants
  (`SeededMessageOptions.Components`, `Seed/SeedComponents.cs`) écrit les types de NetCord par `WriteTo`, puis juge par
  **le même lecteur** en mode création ; un test de refus du seed compare `Calls` d'un `ScriptedGenerator` et le
  nombre de messages avant/après ([`state.md`](../../../docs/technical/state.md), « Composants d'un message seedé »).
- **Toute route qui rend un message** appelle `MessageWire.ToRestResponse(snapshot, request.State)`, **jamais**
  `ToResponse` ni `new MessageResponse` (`Architecture/RestMessageProjectionTests` échoue sinon) : c'est là que
  `MESSAGE_CONTENT` s'applique aux réponses REST (critère : l'application, `PrivilegedIntents`). Un nouveau champ de
  message qui porte du contenu saisi (texte, média, sondage) se vide aussi dans `MessageContentAccess.Hide`, qui sert
  la Gateway et le REST. Une nouvelle opération du bot qui **recopie** le contenu d'un autre message (forward…) juge
  `MessageContentAccess.CanRead` dans l'état. Tests sans l'intent : `FakeDiscord.Create(new() { PrivilegedIntents =
  GatewayIntents.GuildUsers })` avec un message d'un tiers en guilde (un message du bot ou de DM reste lisible).
- **Message créé par une interaction** (M2-15) : `webhook_id`, `application_id`, `interaction_metadata` et l'`interaction`
  dépréciée viennent de `MessageEntity.Interaction` (`MessageInteractionValue`, `State/MessageInteractions.cs`), posé **à la
  création** par `MessageInteractionUnderLock` et jamais écrit après (omis, jamais `null`, pour un autre message). Une nouvelle
  opération d'état qui crée un message au nom d'une interaction l'écrit ; une entité que la projection nomme (utilisateur de
  l'interaction, cible) s'ajoute à `NamedUserIds()`, sinon `MessageWire` lève `InvalidOperationException` sur les chemins qui
  ne lisent pas l'état (Gateway, `resolved.messages`). Détail : [`state.md`](../../../docs/technical/state.md), « Messages d'une interaction ».
- Ordre des contrôles d'un message : ID du chemin et query, salon (`10003`, `50001`), puis champs invalides
  (`50035`) et message vide (`50006`) à l'étape structurelle, puis message, règles d'auteur (`50005`) dans
  l'état : un test de `10008` sur un `PATCH` envoie un corps valide.
- **Sondage, forward, `attachment://`, taille d'envoi** (détail : `rest-validation.md`, « Messages : sondage, forward, limites
  d'envoi » ; `state.md`, « Messages, pins et réactions »). Un champ de création (`poll`, dont seule la fin récrit quelque chose ;
  snapshot de forward, immuable) est une
  valeur détachée de `State/MessageValues.cs` posée sur `MessageEntity` et copiée dans `MessageSnapshot` ; la route n'écrit rien
  d'autre qu'un `*Input` validé, l'état attribue les IDs et l'`expiry` (jamais le validateur). Une URL qui dépend des pièces du
  message se réécrit **dans l'état** à l'écriture (`AttachmentLinks`), pas dans `MessageWire`. Une limite de taille se juge dans
  `MessageFormReaders.TryReadBody` (une seule fois pour toutes les routes qui lisent un message), avant le JSON ; un test de seuil
  envoie un fichier d'un octet de plus que `MessageFormReaders.MaxFileSize` par NetCord (multipart en mémoire). Une valeur
  d'énumération documentée par Discord mais absente de la spec (`MessageReferenceType` 1, forward) a **son scénario
  `ContractAssert.Conforms`**, avec une entrée `EnumValue` justifiée dans `ContractExceptions`
  (`tests/Enx.NetCord.Testing.Conformance/Contract/`, modèle : le forward de `MessagesConformanceTests` ; règles :
  `dotnet-test-conventions`, « Conformité »). Un corps JSON de test qui mêle accolades et interpolation s'écrit en
  `$$$"""…{{{x}}}…"""` (un `}}` littéral est une erreur en `$$"""`) ou par concaténation.
- **Nouveau champ de message** (modèle : `sticker_items`, M1-REST-03E). Il se pose à plusieurs endroits à la fois :
  `MessageEntity`, `MessageSnapshot`, `ForwardedMessageValue` si le snapshot d'un forward le montre, `MessageWire` (message
  **et** `message_snapshots`), les deux tests de message vide (`WouldUpdateBeEmpty`, `WouldBeEmpty`) et
  `MessageComponents.CheckEdited` si c'est un champ interdit en Components V2. Décider aussi si `MessageContentAccess.Hide`
  le vide sans `MESSAGE_CONTENT`, au premier niveau **et** dans `Forwarded`. Une référence à une autre ressource se **copie**
  dans le message à sa création : aucune projection détachée (Gateway, commande de message) n'a à la rechercher. Tester le
  forward et la réponse par le `MESSAGE_CREATE` et par `resolved.messages`, pas seulement par le REST.
- **Composants d'un message** (détail : `rest-validation.md`, « Composants des messages » ; `state.md`, « Médias des
  composants V2 »). Une règle de structure se code **une fois** dans `ComponentValidation` (lecteur partagé par toutes les
  routes de messages) ; un champ que la réponse exige et que la requête omet se pose par défaut dans
  `MessageComponents.Normalize` (table `Defaults`), jamais dans `MessageWire`. Ce qui exige un ID, une pièce du message
  ou une ressource de l'état (média `id`, `attachment://`, nom d'un emoji désigné par son seul `id`) se complète **dans
  l'état**, par `CompleteComponents`, **à chaque site qui écrit des composants** (un nouveau site l'appelle aussi) et après
  le règlement des pièces jointes. Avant d'exiger un champ parce que la spec le dit requis, vérifier ce que les
  constructeurs de NetCord écrivent (`EmojiProperties.Custom(id)` n'écrit que `id`, `WhenWritingNull`). NetCord envoie ses
  `ulong` en **nombre** JSON : un Snowflake gardé d'une requête se réécrit en chaîne (`MessageComponents.WriteSnowflake`),
  jamais recopié ; NetCord relit les deux, seuls un test sur le JSON brut et `ContractAssert.Conforms` le voient. Une règle qui
  dépend de ce que le message **a après** une édition (champs hérités d'un message V2) se juge dans
  `MessageComponents.CheckEdited`, jamais dans le validateur ; la création la juge en phase 1
  (`ComponentValidation.CheckLegacyFields`). Une borne **globale** du message (40 composants, 4000 caractères de texte) a **un seul
  décompte** dans `MessageComponents` (`TextLengthOf`) lu par la phase 1 (mode `V2`) et par `CheckTopLevel` (édition sans `flags`,
  `ComponentsRefusal.TextLength`) ; une valeur d'énumération `$ref` qui est un **élément de tableau** (`channel_types.I`) se lit par
  `FormValidation.ReadEnumerationValue`, l'énumération des types de salon (6, 17, 20 et 21 compris) est `FormValidation.ChannelTypeEnumeration` (le `type` d'un salon et `channel_types` d'un menu), les options de commande gardent `FormValidation.CommandChannelTypes`. Un test de route qui pose un
  champ à `null` pour NetCord passe par
  `SendRawAsync` (NetCord n'écrit jamais `null` : `Content = ""` réinitialise) ; `Channels.ChannelsTestSupport.HasFieldError`
  affirme qu'une branche de `errors` n'existe pas (`FieldErrors` lève sinon).
- Une projection qui nomme d'autres entités (auteur, mentions, message cité) reçoit `request.State.FindUser`
  (membre autorisé de la liste blanche de `RestIsolationTests`).
- **`message_reference` d'un message qui n'est pas une réponse** (réponse à une commande de message, à un composant) :
  c'est `MessageEntity.Reference`, jamais un second champ ; qu'un message montre aussi `referenced_message` se décide
  **en un seul endroit**, `MessageReferenceValue.IsResolvedFor(messageType)` (types 19, 21, 23 seulement, note 4 de `message.mdx` :
  le message système d'un pin a la référence sans le message), appelé par `Snapshot()` (état) et
  `MessageWire.ToResponse` (rendu). Une règle qui lit `Reference` pour un comportement de réponse teste aussi
  `Type == ReplyMessageType`. Ce qu'une édition doit savoir de la cible se garde à la création (`init`), la cible
  pouvant être supprimée : l'auteur cité et le ping demandé sont `MessageEntity.RepliedAuthorId` et
  `PingsRepliedAuthor`, et **tout chemin d'édition qui reconstruit les mentions** (route et seed, jeton, callback 7)
  passe par `RebuildEditedMentions`, seulement quand `content` est envoyé. Un champ que la spec ne déclare pas mais que les docs déclarent (`member` de
  l'objet `interaction`) exige d'abord une entrée de `ContractExceptions` (fichier du `test-engineer`) : sans elle,
  `Conforms` échoue.
- NetCord : `RestMessage.IsPinned` (pas `Pinned`) ; `GetChannelPinsAsync` prend `paginationProperties`
  (`BatchSize`) et, comme les autres lecteurs paginés, `cancellationToken: Ct` doit être nommé (xUnit1051).
  Semer un message déjà épinglé : `channel.Message("x", author, options: new() { Pinned = true })` (helper de
  tests `PinsTestSupport.Pinned`) ; un nouveau réglage de message seedé va dans `SeededMessageOptions`, pas
  dans un paramètre de plus de `Message(...)`. Un test d'état qui compte les faits d'un message créé épinglé en
  attend deux (`MessageCreated`, `ChannelPinsUpdated`). Un champ de salon alimenté par une autre famille
  (`last_pin_timestamp`) : `ChannelEntity` → `ChannelSnapshot` (`init`) → `ChannelWire.ToText/ToVoice` et
  `UserWire.ToDmChannel`, **omis** du DTO quand il est nul (les DTO de salon servent aussi la Gateway) ; le lire
  par `GetRawAsync`. Un test qui juge l'**ordre** des dispatchs d'une route lit une connexion brute depuis le
  dossier de la famille (`DispatchTestSupport`, `Rest/Pins/PinDispatchTests.cs`), sans `FlushAsync`.
- Réactions de tests : le bot est créé avec le fake, son ID est le plus petit (premier d'un listing trié par ID) ;
  une réaction d'un autre utilisateur se sème par `channel.Reaction(messageId, "👍", userId, burst: false)`.

**Objet à type dont NetCord envoie toutes les clés** (auto-modération : `trigger_metadata`, `metadata` d'une
action) : chaque clé se lit nullable et seules celles du **type** sont lues, sinon tout appel de NetCord échoue. Quand
le corps d'un `PATCH` ne porte pas le type, le validateur juge les bornes les plus larges et l'état juge celles du
type, puis écarte les autres clés (`AutoModerationValidators.ReadMetadata`, `AutoModerationRules.MetadataOf`).

**Salons privés (routes)** : le `PATCH` d'un group DM, `DELETE /channels/{id}` et `…/recipients/{user_id}` sont
décrits dans [`rest-validation.md`](../../../docs/technical/rest-validation.md), « Salons privés ». Recettes :
un champ qui n'existe que dans le schéma d'un type (`icon` du group DM) se juge en phase 1 du **seul** schéma
concerné (`request.Scope.ChannelSchema`) et se saute sans validation pour les autres ; `FieldErrors(exception)`
sans chemin ne lit pas l'erreur racine (lire `Recorded.Requests[^1].ResponseBody` : `errors._errors[0].code`) ;
corps absent d'un `PUT` : `rest.SendRequestAsync(HttpMethod.Put, $"/channels/{id}/recipients/{uid}")` ;
`Assert.Throws<InvalidOperationException>(() => discord.Seed.GroupDMChannel([a], id: group.Id))` prouve qu'un
ID n'est pas réutilisé. NetCord : `GroupDMChannel` (`Users` = les destinataires, `OwnerId`, `ApplicationId`,
`Managed`, `IconHash`, `Name` = `null` sans nom) ; NetCord n'écrit jamais `null` pour `name` mais écrit `""` et
`ImageProperties.Empty` (⇒ `icon: null`). Pour un état sans seed, créer d'abord le bot :
`state.CreateBotIdentity(new CreateBotIdentityInput("bot"))`.

## 3. Handler (`src/Enx.NetCord.Testing/Rest/Routes/<Domaine>/`)

- Un handler par opération, enregistré dans la table de routes avec le template de la spec
  (`POST /channels/{channel_id}/messages`) par `RouteBinding.Of(clé, handler, validateur, …)` ; la famille
  expose `Bindings`, `RestRoutes` les concatène. Routes littérales avant paramétrées (la résolution préfère de
  toute façon le littéral).
- Le handler lit sa charge utile par `request.GetPayload<T>()`, demande **une** opération à `request.State` avec
  `StateCaller.Bot` et rend un `RestResult` ou un `DiscordError` ; il ne compose ni JSON d'erreur ni réponse
  HTTP, et ne complète que ce que seul l'appelant connaît (`payload with { AuthorId = request.Caller.UserId }`).
- Réponse JSON : projeter le résultat dans un DTO interne conforme à la spec, sérialisé par
  `FakeDiscordJsonContext` (source-gen). Réserver les `NetCord.JsonModels` aux API NetCord qui les exigent.
  Une réponse qui dépend d'une famille : un DTO par famille, une méthode de rendu unique (`ChannelWire.
  RenderGuildChannel`), un champ « présent si défini » en nullable `WhenWritingNull` **sur ce champ seulement**.
  Une racine de liste de plus = un `[JsonSerializable]`.
- En-têtes de quota (`X-RateLimit-*`) : posés par le pipeline, jamais par le handler. `204 No Content` quand
  Discord le fait.
- En-tête de requête lu par un validateur : le pipeline le range dans `FakeRestRequest` (`AuditLogReason`,
  `Locale`) ; un nouvel en-tête = un paramètre facultatif de plus de `FakeRestRequest` + `WithPayload`.
- Erreurs : toujours `DiscordError.*`, jamais de JSON d'erreur à la main. Un code nouveau va dans
  `docs/parity/errors.md`.

### Validation structurelle (phase 1)

Un validateur par opération, sans lire l'état. **Réutiliser** `Rest/FormValidation.cs` (liste et messages exacts :
[`rest-validation.md`](../../../docs/technical/rest-validation.md), « Lecteurs communs ») ; ne rien recopier dans la
famille. Ne garder dans `Routes/<Domaine>/` que les règles propres au domaine ; une règle qui sert à deux familles
remonte dans `FormValidation` (ou `Rest/MessageFormReaders.cs` si elle produit un type d'état).

- Accumuler les erreurs dans un `FormErrors` puis `DiscordError.InvalidFormBody(errors)`, ou rendre
  `RestValidation.Valid(recordDétaché)`, lu par `request.GetPayload<T>()`. Un validateur rend un **input détaché**
  (records de `State/Inputs.cs`) : jamais un `JsonElement` qui survive à son `JsonDocument`.
- Une route **sans portée** à plusieurs IDs : tous les `50035` d'ID dans **un** `FormErrors`
  (`ReadRouteSnowflake`) ; son validateur lit l'ID de la route en premier et le met dans son payload. Une route à
  portée ne lit ni ID ni query dans son validateur (voir plus bas).
- **Chemin avant query** : un validateur sans portée rend le `50035` des ID **avant** de lire la query
  (`if (!errors.IsEmpty) return DiscordError.InvalidFormBody(errors);`), jamais les deux réunis (observé, UR-160).
- Un objet imbriqué se lit par **`errors.Scope("embeds.0")`**, en y repassant les mêmes helpers `Read*`
  (`Scope` se chaîne ; son `IsEmpty` ne reflète que ce que la vue a ajouté).
- Erreur à la racine : `errors.Add(string.Empty, code, message)` ⇒ `errors._errors`. Un nom de salon de guilde :
  une seule règle, `ChannelValidators.CheckGuildChannelName` ; ne pas ré-appeler `CheckLength` à côté.
- **`BASE_TYPE_CHOICES`** : un seul écrivain, `FormValidation.AddChoices(errors, path, choices)` ; ne jamais
  composer le message à la main. **Champ d'énumération entière** (`type`, `video_quality_mode`,
  `verification_level`, `default_sort_order`…) : `FormValidation.ReadEnumeration` (chaîne non entière :
  `NUMBER_TYPE_COERCE` ; tout le reste hors énumération : `ENUM_TYPE_COERCE` ; `true` lu `1`), jamais
  `ReadOptionalInteger` suivi d'une liste de choix. `BASE_TYPE_CHOICES` reste aux listes **plus courtes** que
  l'énumération (types de salon de guilde). **`type` d'un salon** : `ChannelValidators.ReadChannelType`, lu en premier ; un `[Theory]
  public` ne prend pas un type `internal` (`ChannelKind`) : passer des `int`/`string`. Détail : `rest-validation.md`,
  « `type` d'un salon de guilde ».
- **Une erreur de conversion coupe les contraintes** (UR-074) : le validateur ajoute **toutes** les erreurs qu'il
  trouve, c'est `FormErrors` qui écarte les erreurs qui ne sont pas des conversions (`FormErrors.IsConversion`,
  par le code) dès qu'une conversion est présente. Ne pas coder de « return » anticipé pour imiter la coupure ; un
  test qui réunit une conversion et une contrainte attend la conversion seule, un test qui veut voir plusieurs
  contraintes n'envoie aucune conversion. Un code d'erreur nouveau se classe dans `IsConversion` (suffixes
  `_TYPE_COERCE`/`_TYPE_CONVERT` y sont déjà). Détail : `rest-validation.md`, « Coupure par une erreur de
  conversion ».
- Booléen du **corps** : `ReadOptionalBoolean` (`true`, `false`, `0`, `1`, `"true"`, `"false"`) ; booléen de **query** : `ReadQueryBoolean` ; date ISO 8601 :
  `FormValidation.TryReadDateTime` (code `DATE_TIME_TYPE_PARSE`, classé conversion), jamais `DateTimeOffset.Parse` ;
  image de guilde, de rôle ou de membre :
  `GuildValidators.ReadImage` (interne, `Change<string>` avec hash dérivé), pas un second lecteur.
- **JSON d'une requête** : `RestJson.TryParse` est le **seul** analyseur (par `RestRequestBody.TryParseJson` dans un
  validateur). Jamais `JsonDocument.Parse` sur des octets reçus : il accepte des chaînes non UTF-8 ou à substitut
  isolé, dont la lecture lève ensuite `InvalidOperationException` chez l'appelant. Un corps brut de test s'écrit en
  Latin-1 (un caractère = un octet, `Rest/InvalidUnicodeBodyTests`).
- **Multipart** : `RestMultipart` est le **seul** parseur (le journal l'utilise aussi, en mode indulgent) ; ne
  **jamais** écrire un second lecteur ni décoder le corps en `string`. Hors des routes de messages, lire
  `payload_json` comme le fait `MessageFormReaders.TryReadBody` ([`rest-pipeline.md`](../../../docs/technical/rest-pipeline.md),
  « Lire » : `payload_json`, fichiers téléversés). NetCord numérote ses fichiers à partir de 0 et ne peut donc
  que **remplacer** les pièces jointes à l'édition : tester la conservation par un `SendRequestAsync` JSON brut.
  Un test qui construit un multipart à la main déclare le content type exactement `multipart/form-data`
  (`IsMultipart` ne lit pas `boundary`).
- **Composants** : un seul lecteur, la classe partielle `ComponentValidation` (`ReadMessageComponents`, et
  `ReadModalComponents` pour un modal). Une règle propre au modal se garde sur `Walk.IsModal` : elle ne doit pas
  changer le comportement des messages.
- **Lecteurs de message partagés** (`Rest/MessageFormReaders.cs`) : tout validateur qui lit un message (création,
  édition, réponse d'interaction, webhooks et followups : `WebhookValidators`) appelle `TryReadBody`, `ReadAllowedMentions`,
  `ReadNewAttachments` (ou `ReadAttachmentMetadata` puis `ReadFiles`), jamais une copie locale. Contenus,
  `flags`, embeds, nonce et `message_reference` restent propres à l'appelant. Deux écarts entre routes de
  messages et callback d'interaction sont des **paramètres explicites** (`rejectParseWithList`,
  `checkTitleLength`) : une route de webhook choisit sa valeur par la règle de Discord, pas par copie. Test :
  `Rest/Validation/MessageFormReadersTests.cs`.
- **Message imbriqué dans un corps** (post de forum) : un objet qui est « un message envoyé » se lit par
  `MessageValidators.ReadNewMessage(element, channelId, files, errors.Scope("message"), ofPost: true)`, qui rend aussi
  s'il est vide (`50006`, une fois la forme valide). Côté état, le message d'une autre ressource se construit et se range
  par `BuildMessageUnderLock` et `StoreMessageUnderLock`, jamais par un second `new MessageEntity`.
- **Refus d'état qui vise un élément d'un tableau du corps** (pièce à conserver inconnue) : le validateur garde la
  position envoyée avec la valeur (`RetainedAttachment(Id, Index)`), l'état rend `StateFailure(..., Index: i)` ou
  l'indice sur son issue (`AttachmentIndex`), et une fabrique de `DiscordError` compose le chemin
  (`attachments.N`, préfixé `data.` pour un callback). Une erreur d'édition se teste sur les quatre voies : salon,
  `@original`, followup, callback 7.

### Portée d'une route (amendements 05C et 05I de l'ADR 0005)

**Toute** route sous `/channels/{channel_id}` ou `/guilds/{guild_id}` déclare sa portée : le pipeline juge la forme
de son chemin et de sa query, puis résout son salon ou sa guilde, accès compris, **avant** le corps (salons,
guilde elle-même) ou **après** lui (sous-ressources d'une guilde). Description :
[`rest-pipeline.md`](../../../docs/technical/rest-pipeline.md), « Portée » ; ordre des refus :
[`rest-validation.md`](../../../docs/technical/rest-validation.md), « Ordre des refus ».

- **Déclarer** : `RouteBinding.Of(key, handler, validator, scope: RouteScope.Channel(permissions))` ou `scope:
  RouteScope.Guild(profile, RouteScopeOrder.AfterValidation, permissions)` pour toute sous-ressource d'une guilde
  (l'ordre `BeforeValidation` est celui de `/guilds/{guild_id}`). `profile` : `Hidden` pour `/guilds/{guild_id}`,
  `…/preview` et les sous-ressources **observées** comme elles, `Denied` pour le reste ; il est **propre à chaque
  opération**, pas à la famille de routes (tableau de [`state.md`](../../../docs/technical/state.md),
  `GuildAccess`). Le nom du paramètre doit être dans le template. Une route à jeton, une commande d'application
  ou `/users/…` **n'a pas** de portée. Une nouvelle route `Hidden` s'ajoute à
  `RouteScopeArchitectureTests.HiddenGuildOperations` avec le point UR qui la justifie.
- **Préalable** (`precondition:`) : réservé à un ordre **observé** qui place une ressource secondaire du chemin
  avant l'accès et le corps. Une seule lecture d'état sans écriture ni `GuildAccess`, IDs par `GetRouteId` ; la
  liaison s'ajoute à la liste de `RouteScopeArchitectureTests` avec son point UR.
- **Après le corps** : dans le validateur d'une portée `AfterValidation`, `request.Scope` **lève** (pas encore
  résolue) : lire `request.GetRouteId("guild_id")`. Le handler lit `Scope.Id` ou `GetRouteId`. Une route sans
  corps ni query n'a pas de validateur.
- **Tests d'une nouvelle route de guilde** : ajouter son cas aux théories de
  `Rest/GuildRouteRefusalOrderTests` (guilde inconnue et sans le bot, corps invalide puis valide).
- **Query** : `queryReader:` sur la liaison (`object ReadWindow(FakeRestRequest request, FormErrors errors)`)
  lit **toute** la query et rend un record (`MessageWindow`) ; il ne lit ni le corps ni l'état. Sur une liaison
  sans portée, la table le refuse.
- **Lire** : le validateur d'une portée résolue avant lui lit **`request.Scope.Id`** (`ResolvedRouteScope(Id,
  ChannelSchema?)`), les autres ID par **`request.GetRouteId("message_id")`** (déjà jugés, pas de `50035` à
  écrire) et la query par `request.GetQueryPayload<T>()` ; ni `ReadRouteSnowflake` ni `request.Query`. Un validateur qui n'a plus rien à
  juger assemble seulement sa charge utile (le handler reste inchangé) ; sans charge utile, pas de validateur.
  Pour un salon, `request.Scope.ChannelSchema` (`Guild`, `Dm`, `GroupDm`) choisit le schéma : un
  validateur par schéma, `ChannelPatch` a des valeurs par défaut pour tout sauf l'ID (un schéma réduit construit
  `new ChannelPatch(id, name)`). `request.Scope` lève `InvalidOperationException` sans portée déclarée.
- **Le handler résout de nouveau** : l'opération d'état rappelle son `GuildAccess` sous le verrou (le salon peut
  disparaître, le bot partir, entre l'étape de portée et le commit, par exemple pendant un `RestEffect.Delay`) ;
  ne jamais supposer la portée du pipeline encore vraie. Le profil d'une guilde est écrit deux fois (liaison,
  opération d'état) : les garder alignés.
- **Phase 1 / phase 2** : le **validateur** juge ce que la requête et le schéma de la portée décident **et**
  que la spec exprime (types, longueurs, bornes, énumérations, champ requis) : **un seul `50035`** qui réunit
  toutes les erreurs de champ. L'**opération d'état** juge tout ce qui lit une donnée modifiable (ressource
  secondaire `10008`/`10007`/`10011`, `type`, `parent_id`, bornes par type, limites, permissions) : **un seul
  refus** à la fois, dans l'ordre documenté. Dans le doute, phase 2 et un point utilisateur. Une ressource
  secondaire du chemin (message, rôle, membre) n'est **jamais** une portée.
- **`Intercept`** : une requête refusée pour un ID du chemin mal formé, à la portée ou à la validation (query,
  corps) ne consomme pas la règle ; un refus jugé par l'opération d'état (`10008`, `10014` d'un `emoji_name`
  mal formé) la consomme.
- **Tests** : `FakeDiscord.Create(options, RouteTable.Create(RouteInventory.All, bindings))` avec des liaisons de
  substitution (`Rest/RouteScopePipelineTests`) pour tout ce qui n'est pas une route réelle ; la course se joue
  avec `TimerProbe` + `RestEffect.Delay` (voir `rest-pipeline.md`, « Interception ») et `guild.RemoveMember(
  discord.ApplicationId)` ou `discord.State.DeleteChannel(StateCaller.Fixture, id)` entre `await probe.Armed` et
  `clock.Advance`. Un salon inconnu ou hors du bot (`/channels/1`, salon de `Seed.Guild(…, withBot: false)`) se
  teste avec un corps **invalide** pour prouver que la portée passe avant la forme, et avec un ID secondaire ou
  une query mal formés pour prouver qu'ils passent avant elle (`Rest/ChannelRouteRefusalOrderTests` : ajouter une
  ligne par nouvelle route de salon). Une query brute est le troisième argument de `SendRequestAsync`. NetCord prend une route en
  `FormattableString` : un chemin déjà construit passe par `FormattableStringFactory.Create(path)`.

### Visibilité et isolation (amendement 04B de l'ADR 0004)

- Une règle de visibilité observée sur **une** route ne s'étend pas à ses voisines (`PUT` d'un rôle de membre ⇒
  `10004`, son `DELETE`, non observé, ⇒ `50001`) : l'opération passe son profil à `ResolveMember`/`ResolveRole`
  (défaut `Denied`). Tester le `50001` sur une sous-ressource non observée (salons, liste des membres).
- Ce qui juge l'**installation** de l'application plutôt que l'adhésion du bot passe
  `GuildAccessProfile.Installation` (commandes de guilde : guilde inconnue ⇒ `50001`, pas `10004`) ; `ApplicationAuthorized` ne se lit que par
  `GuildAccess.IsApplicationInstalled`.
- Toute opération d'état qui reçoit un ID de guilde ou de salon prend `StateCaller.Bot` depuis `Rest/` (jamais
  `StateCaller.Fixture`, réservé au seed et aux commandes de test), résout par `GetGuild(caller, id)` /
  `GetChannel(caller, id)` et traduit tout échec par `DiscordError.FromStateFailure(failure)`.
- **Jamais** `FindGuild`, `FindChannel`, `FindMember`, `FindMessage` depuis `Rest/` (lectures non contrôlées) ;
  aucun helper d'état hors de `FakeDiscordState` appelé depuis `Rest/`. Vérifié par
  `Architecture/RestIsolationTests` : sous `Rest/**`, seul `StateCaller.Bot` est référencé et seuls les membres
  d'instance de `FakeDiscordState` qui prennent un `StateCaller` sont appelés. Une opération **sans**
  `StateCaller` appelée depuis `Rest/` (route à jeton) s'ajoute à `AllowedUnguardedMembers` (par le
  test-engineer), avec justification.
- Tester « guilde inconnue » **et** « bot non membre ».

### Route à jeton (callback d'interaction, webhooks)

Détail : [`interactions.md`](../../../docs/technical/interactions.md), « Routes à jeton », et pour les webhooks
entrants [`rest-validation.md`](../../../docs/technical/rest-validation.md), « Webhooks ».

- **Une clé `/webhooks/{webhook_id}/{webhook_token}…`, deux cibles** : `request.State.IsApplicationWebhook(id)`
  (identité immuable) départage le jeton d'interaction du webhook entrant, dans le validateur comme dans le handler.
  Ne jamais enregistrer un second handler pour la même clé.
- **Auteur d'un message** : un message de webhook entrant a pour `AuthorId` l'ID du webhook, qui n'est pas un
  utilisateur. Dans l'état, lire l'auteur par `AuthorOf(message)` ; dans `Rest/`, par `MessageSnapshot.Webhook`
  (`MessageWire`). Jamais `_users[message.AuthorId]`.
- **Secret dans une réponse** : le journal masque le `token` des corps de réponse des routes `/webhooks/…` et
  `…/webhooks` (`RestRedaction.RedactResponseBody`). Une route qui rend un secret hors de ces préfixes l'y ajoute, avec
  un test sur `discord.Recorded`.
- **Client de webhook en test** : `new WebhookClient(id, token, new WebhookClientConfiguration { Client = rest })` ;
  sans `Client`, NetCord crée un vrai client HTTP.

- Le validateur rend un record détaché (`InteractionCallbackRequest(Input, WithResponse)`) : ID de route par
  `ReadRouteSnowflake`, rendu seul, puis la query par `ReadQueryBoolean`, puis le lecteur partagé avec
  l'entrée inline. Le jeton reste une chaîne opaque que **l'état** compare (un jeton étranger = `10062`, jamais
  un `50035`).
- Aucun `StateCaller`, aucun `GuildAccess` : l'opération d'état de portée jeton (`RespondToInteraction`) figure
  dans `AllowedUnguardedMembers` de `RestIsolationTests` (liste blanche **à relire**). Une route à jeton ne
  doit jamais appeler `FindInteraction*` depuis `Rest/`.
- **Clé de tentative** : passer le `byte[]` du corps (`MemoryMarshal.TryGetArray(request.Body.Content, …)` ⇒
  `segment.Array`), c'est le tableau de `RestAttempt.RequestBody`.
- **Refus d'état ⇒ erreur du catalogue** : `InteractionCallbackRefusals.ToError(refusal, outcome.AllowedTypes)`
  (une seule table, partagée avec l'entrée inline).
- **Succès à deux formes** : `204` sans `with_response`, `200` + DTO avec `with_response=true` (NetCord écrit
  `?with_response=True`). La spec ne donne un `resource` qu'à 4, 7 et 12 : NetCord le déréférence sans garde, donc
  un test de `with_response` sur 5/6/8/9 envoie la requête à la main (`SendRequestAsync` + `Json(...)`).
- **Refus écrit par le pipeline** : une tentative que le pipeline refuse **lui-même** (validation,
  `RestEffect.Error` ou `RateLimited`) n'atteint pas le handler ; la route la fait garder avec son interaction
  par un **crochet de liaison** : `RouteBinding.Of(key, handler, validator, refusalRecorder)`
  (`RestRefusalRecorder`, ici `InteractionRoutes.RecordRefusal`, qui lit le type par
  `InteractionCallbackPeek.PeekType` de façon indulgente). Toute nouvelle route qui veut garder ses refus
  d'avant l'état passe par ce crochet, pas par un template codé en dur dans `RestPipeline`. Aucun refus pour une
  interaction inconnue, aucun `StateChange`, aucune lecture par un handler de `Rest/`. Test :
  `Rest/Interactions/InteractionCallbackRefusalStateTests.cs`.
- **Rattachement du journal à l'interaction** : une route à jeton nomme l'interaction de **chaque** tentative
  répondue (handler appelé ou non) par un second crochet de liaison, `RouteBinding.Of(…, interactionAttacher:
  request => ulong?)` (`RestInteractionAttacher`, `null` si le jeton ou l'ID ne désigne aucune interaction).
  Le pipeline l'appelle une fois à l'étape 6, sur `request.RouteParameters` **non masqués** (le journal masque
  les jetons), avec la requête telle qu'il l'a vue, puis range le résultat dans `RestAttempt.InteractionId`.
  Le crochet **ne lit que `RouteParameters`** (et `Payload`, qui peut être `null`) : `Scope` lève
  `InvalidOperationException` après un refus de portée (404 `10003`) et sans portée déclarée, ce qui perdrait
  l'entrée de journal ; au besoin `request.TryGetScope(out var scope)`. Le crochet ne lève pas, ne lit que l'état par une opération sans effet (une opération sans `StateCaller` va dans
  `AllowedUnguardedMembers`, avec justification) et n'est jamais appelé pour une tentative annulée, en faute, 401 ou
  sur une route inconnue. Un lecteur du journal arme `RestJournal.ArmAttachedSignal()` **avant** de lire
  `SnapshotAttachedTo(id)` (puis lit le journal avant l'état). Tests de mécanisme : `RestPipelineAttachmentTests`,
  `RestJournalSignalTests` ; description : [`rest-pipeline.md`](../../../docs/technical/rest-pipeline.md),
  « Interception » et « Journal REST ».
- **Client sans jeton** : `discord.CreateAnonymousRestClient()` (interne, tests seulement) pour prouver qu'une
  route à jeton accepte un appelant anonyme (inventaire `Bot | Anonymous`) ; utilisé aussi par les routes
  `/webhooks/{webhook_id}/{webhook_token}…`. Ne jamais lire `FakeDiscord._context` par réflexion.
- **Tests** : par un vrai `Interaction` NetCord en transport `Gateway`
  (`discord.Interactions.SlashCommand(...).ExecuteAsync(i => i.SendResponseAsync(...))`) ; une erreur REST lève
  `RestException` chez le handler (`Assert.ThrowsAsync` **dans** le handler, puis lire `result.RejectedCallbacks`) ;
  le délai de 3 s avance un `FakeTimeProvider`. Un éphémère se crée par `discord.Interactions…ExecuteAsync(i =>
  i.SendResponseAsync(… Flags = MessageFlags.Ephemeral …))` et se relit par
  `discord.State.GetInteractionOutcome(id).Response`.

## 4. Tests (`tests/Enx.NetCord.Testing.Tests/Rest/<Domaine>/`)

```csharp
[Fact, Parity("POST /channels/{channel_id}/messages")]
public async Task SendMessageAsync_ValidContent_CreatesMessageAndDispatchesMessageCreate()
{
    var ct = TestContext.Current.CancellationToken;
    await using var discord = FakeDiscord.Create();
    var channel = discord.Seed.Guild("Test").TextChannel("general");
    using var rest = discord.CreateRestClient();     // vrai NetCord.Rest.RestClient

    // Sans GatewayClient connecté, rien n'est dispatché, donc rien n'est enregistré.
    using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages });
    await client.StartAsync(cancellationToken: ct);
    await discord.Gateway.WaitForReadyAsync(client, ct);

    var message = await rest.SendMessageAsync(channel.Id, new() { Content = "hi" }, cancellationToken: ct);

    Assert.Equal("hi", message.Content);
    Assert.Equal("hi", (await rest.GetMessageAsync(channel.Id, message.Id, cancellationToken: ct)).Content);
    await discord.Gateway.FlushAsync(ct);
    discord.Recorded.GatewayFrames.ShouldHaveDispatchedOnce("MESSAGE_CREATE");
}
```

Pour affirmer qu'une requête a (ou n'a pas) été tentée, utiliser les assertions de l'ADR 0012 sur le journal
plutôt que du LINQ sur `Recorded.Requests` : `discord.Recorded.ShouldHaveRequestedOnce($"POST
/channels/{channel.Id}/messages")` (aussi `ShouldHaveRequested`, `ShouldNotHaveRequested`, et sur une suite :
`Requests.Skip(n).Should…`). Le motif est la clé `METHOD /template` où un paramètre peut être une valeur
**décodée** ; interpoler l'`Id` (jamais la poignée du seed). Détail : [`assertions.md`](../../../docs/technical/assertions.md).
Pour émettre une requête de test sur une route qu'aucun endpoint n'implémente encore ou que NetCord n'envoie pas
comme on veut, `RestClient.SendRequestAsync(method, content, $"/channels/{id}/…")` prend un `FormattableString` :
écrire un littéral interpolé, jamais une variable `string`. Si la spec change (`/parity/sync`), régénérer
l'inventaire (`RouteInventory.SnowflakeParameters` en fait partie).

Pièges de test : (1) `array.Reverse()` se lie à `MemoryExtensions.Reverse` (C# 14) et ne renvoie rien : utiliser
`OrderDescending()` / `AsEnumerable().Reverse()` ; (2) `ImmutableArray` dans `Assert.Equal` : `.AsEnumerable()` ;
(3) l'horloge par défaut est figée (`VirtualTimeProvider.DefaultNow`) : pour un message « ancien » (bulk-delete),
semer avec un ID explicite `IdAt(instant)` ; un ID **inventé** comme `424242` est déjà vieux de plus de 14 jours,
prendre `IdAt(now, n)` ; (4) `NetCord.DeleteMessagesAsync` n'appelle `bulk-delete` que pour 2 IDs ou plus, un
seul passe par `DELETE …/{message_id}` ; (5) NetCord n'envoie jamais `null` : tester `null`, une clé absente et un
corps mal formé par `SendRequestAsync` brut.

Minimum : nominal, relecture d'état, `Unknown *` 404, validation 50035, (401 si token invalide modélisé), event
Gateway émis (ou non). Les API exactes (`Seed`, `CreateRestClient`, assertions) sont celles fixées par les ADR :
adapter l'exemple.

### Scénario de conformité (obligatoire, en plus des tests ci-dessus)

Tout handler enregistré exige **au moins un** test non ignoré `[Parity("METHOD /path")]` (clé exacte) dans
`tests/Enx.NetCord.Testing.Conformance/Rest/` (`Conformance/Interactions/` pour les routes d'interactions et de
webhooks) : il appelle la route par le vrai `RestClient` et **se termine par `ContractAssert.Conforms(discord,
"METHOD /path")`**. Sans lui, la garde `ConformanceTests_EveryImplementedOperation_HasAScenarioTaggedWithItsKey`
fait échouer `dotnet test` ; pas de liste d'exemptions. L'extrait OpenAPI couvre toutes les opérations : ajouter
un handler ne demande jamais de régénérer le contrat. Style de `Rest/ChannelsConformanceTests.cs` (classe
`[Trait("Category", "Conformance")]`, `Ct => TestContext.Current.CancellationToken`) :

```csharp
[Fact]
[Parity("GET /channels/{channel_id}")]
public async Task GetChannelAsync_SeededTextChannel_ReturnsItAndConformsToGuildChannelResponse()
{
    await using var discord = FakeDiscord.Create();
    var general = discord.Seed.Guild("Test").TextChannel("general");
    using var rest = discord.CreateRestClient();

    var channel = await rest.GetChannelAsync(general.Id, cancellationToken: Ct);

    Assert.Equal("general", Assert.IsType<TextGuildChannel>(channel).Name);
    // add the set-up routes the scenario reached, if any
    ContractAssert.Conforms(discord, "GET /channels/{channel_id}");
}
```

`Conforms` valide **toutes** les tentatives du journal (erreurs comprises) et exige que la route ait été atteinte :
un cas d'erreur principal (`Unknown *`, `[Parity("10003")]`) se termine aussi par `Conforms`. Une route hors spec
(`NetCordOnlyRoutes`) n'a aucun schéma à valider mais `Conforms` échoue si elle n'a pas été atteinte ; l'assertion
de forme porte alors sur les objets NetCord. Un test de conformité n'appelle jamais `Assert.Skip()`. Un écart de
schéma est un bug du fake (corriger `src/` ; un test `Skip` ne compte pas pour la garde). Détail et régénération
du contrat : `dotnet-test-conventions` § Conformité.

## 5. Parité et documentation

- `docs/parity/rest.md`, ligne `METHOD /path` : `Fake` ✅ ou 🟡 (+ Note : ce qui manque, ex. « attachments
  multipart non gérés », « hypothèse, à confirmer (UR-NNN) »), `Tests` ✅ ; recalculer les compteurs d'en-tête.
  `docs/parity/errors.md` si un code d'erreur est nouveau.
- Mettre à jour le fichier technique du domaine (`rest-pipeline.md`, `rest-validation.md`, `state.md`,
  `assertions.md`), réécrit en place, sans historique ni numéro de ligne (règles de
  [`docs/technical/README.md`](../../../docs/technical/README.md)).
- Check-list de fin : build sans warning, tests verts, **scénario de conformité `[Parity]` +
  `ContractAssert.Conforms` ajouté** (§ 4), parité à jour, fichier technique à jour, skill mise à jour si une
  convention nouvelle et réutilisable est apparue (par thème, sans numéro de tâche ni historique).
