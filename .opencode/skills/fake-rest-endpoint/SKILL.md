---
name: Fake REST endpoint
description: Recette pas à pas pour ajouter ou compléter un endpoint REST du faux Discord (état, handler, validation, erreurs Discord, rate-limit headers, dispatch Gateway, tests via RestClient NetCord, mise à jour de parité).
---

# Ajouter un endpoint REST fake

Prérequis : avoir lu `docs/architecture.md` §REST et l'ADR sur la table de routes.

## 1. Comprendre la cible

- Spec : opération dans `discord-api-spec/specs/openapi.json` (`paths["/channels/{channel_id}/messages"].post`) :
  paramètres, `requestBody` (JSON et/ou multipart), réponses `200/201/204`, erreurs.
- Docs : page `discord-api-docs/developers/resources/<resource>.mdx` (limites, permissions, events émis).
- NetCord : méthode dans `NetCord/Rest/RestClient.<Domaine>.cs` (route, query, type de corps,
  type de retour attendu → quel `JsonModel` il désérialise).
- fauxcord : `src/routes/<x>.ts`, `src/services/<x>.ts`, `src/validators/<x>.ts` pour les
  cas limites (ex. `embeds: null`, `?wait=1`, pins nouvelle/ancienne API, bulk-delete 2–100).

## 2. État (`src/Enx.NetCord.Testing/State/`)

- Ajouter/compléter l'entité (classe interne mutable dans `State/`, ADR 0003 ; seules des valeurs détachées en sortent) et ses index.
- Toute mutation passe par une méthode de `FakeDiscordState` qui :
  1. valide les invariants (existence, appartenance guilde/canal) ;
  2. applique la mutation sous verrou ;
  3. publie un **événement de domaine** (`StateChange`) que la Gateway traduit en dispatch.
- IDs : `ISnowflakeGenerator` injecté ; dates : `TimeProvider`.
- **Salons** (ADR 0013, M1-REST-02B1) : une seule entité/`ChannelSnapshot` pour tous les types ; ce qui s'applique à un type
  se lit dans `ChannelTraits.Of(kind)` (famille, groupe de tri, parent permis, bornes, `HasNsfw`/`HasSlowmode`), jamais
  par un `switch` de plus dans un handler. Un salon de guilde se crée **uniquement** par `CreateGuildChannel` (seed et
  futur `POST /guilds/{id}/channels` : les invariants de parent, les 50/500 salons et la position par défaut y sont) ;
  un échec d'invariant sort **avant** d'allouer un ID (un refus ne consomme pas le générateur). Supprimer une catégorie
  détache ses enfants dans le même commit (`ChannelUpdated` par enfant, puis `ChannelDeleted`). Un champ que le type n'a
  pas est ignoré par l'état (et validé en amont), jamais stocké. Les listes de salons sont rendues par ID croissant.
- **Retirer un salon de l'état = `RemoveChannelUnderLock(channel)`, et rien d'autre** (M2-16, amendement 07B § 3) : la fonction retire le salon de `_channels` et de `guild.ChannelIds`, ses messages de **`_messages` et de
  `_ephemeralMessages`** (les éphémères d'interaction ne sont pas dans `channel.MessageIds` : ils se retrouvent par `ChannelId`), dans le même commit, et **ne publie rien** : l'appelant publie son `ChannelDeleted` (suppression
  d'un salon de guilde, départ d'un group DM par `DELETE /channels/{id}` **ou** `DELETE …/recipients/{bot}`) ; aucun fait par message (`MessageDeleted` n'est jamais émis pour la purge). Tout futur chemin (thread M4-REST-01,
  suppression de guilde, salon par salon) y passe : jamais de `_channels.Remove` ni de boucle sur `_messages` ailleurs, sinon un message survit à son salon. Ne purgent rien : fermer un DM 1:1, supprimer une catégorie
  (ses enfants restent), ban/départ de l'utilisateur. Tests : `State/ChannelRemovalStateTests.cs` (créer l'éphémère par `discord.Interactions…ExecuteAsync(i => i.SendResponseAsync(… Flags = MessageFlags.Ephemeral …))`,
  relire par `discord.State.GetInteractionOutcome(id).Response`).
- **`PATCH` d'un salon** (M1-REST-02B2) : `UpdateChannel` vérifie **tout avant la première écriture**, dans l'ordre `type`, `parent_id`,
  `name`, `topic`, `bitrate`, `user_limit` (un seul refus rendu), puis écrit ; la conversion texte ↔ annonces (`TryConvertKind`, qui reçoit les conversions **permises à l'appelant** : voir « Deux lectures des conversions » plus bas) s'applique
  d'abord et les autres champs sont jugés contre le **nouveau** type (`ChannelTraits.Of(kind)`). Le validateur structurel, qui ignore le type,
  prend la borne la plus large de la spec (topic 4096, bitrate ≥ 8000, user_limit ≥ 0) ; la borne propre au type (topic 1024, plafonds
  vocaux) est un `StateFailureKind` décidé sous le verrou, avec sa fabrique `DiscordError`. Un refus qui a besoin d'un nombre dans son message
  le porte dans `StateFailure.Limit` (amendement ADR 0013 ; `InvalidChannelUserLimit` : 99 voix, 10000 stage), sans multiplier les `StateFailureKind`.
- **Champ à trois états** (absent / `null` / valeur) : le validateur lit la clé avec `root.TryGetProperty` et rend un drapeau `ChangeX`
  à côté de la valeur (`ChangeTopic`, `ChangeParent`, `ChangeRtcRegion`, `ChangeDefaultSortOrder`) ; l'état n'applique la valeur nulle
  que si le drapeau est levé. Un champ où `null` veut dire « inchangé » (NetCord n'envoie jamais `null`) reste un `int?` lu par
  `ReadOptionalInteger`. Une valeur égale à l'état courant (le parent courant, `null` sans parent) ne se contrôle pas et ne publie rien.
  Un test de route qui envoie `null` construit la requête à la main (`SendRequestAsync` + `StringContent`) et note l'écart avec NetCord
  dans la ligne de parité ; l'opération d'état se teste aussi directement.
- Champ « validé puis ignoré » (tags, `default_reaction_emoji`, `flags`) : le validateur lit et borne la valeur (`Scope`), le payload ne la
  porte pas. Entier d'une énumération de la spec : `BASE_TYPE_CHOICES` « Value must be one of (a, b). » (`ChannelValidators.ReadChoice`).
- Tests d'état qui comptent les salons d'une guilde : `FakeDiscordState.MaxChannelsPerGuild` / `MaxChannelsPerCategory`.
- **Salons : portée, schémas et refus de `type`** (PAR-ERR-03B, amendement 05C de l'ADR 0005 ; `Rest/Routes/Channels/`) : recette à suivre pour une route dont le corps dépend de la nature du salon.
  - **Un validateur, un schéma par `request.Scope.ChannelSchema`** : `Guild` lit tous les champs ; `Dm` et `GroupDm` passent par `ReadPrivatePatch` (`name` 0-100 nullable, plus `icon` pour `GroupDm`) et **ignorent sans valider** le reste (UR-064). `ChannelPatch` a des valeurs par défaut pour
    tout sauf l'ID : un schéma réduit construit `new ChannelPatch(id, name)`. `ValidateChannelId` (`GET`/`DELETE`) rend simplement `request.Scope.Id`.
  - **Nom d'un salon de guilde** : une seule règle, `ChannelValidators.CheckGuildChannelName(name, path, errors)` (phase 1, partagée par `PATCH /channels/{id}` **et** `POST /guilds/{id}/channels`) ; un nom vide a **deux** codes dans le même `_errors`
    (`BASE_TYPE_BAD_LENGTH` puis `CHANNEL_NAME_INVALID`, seul écrivain : `DiscordError.AddEmptyChannelName`) ; l'état garde `InvalidChannelName` pour le seed, sa fabrique rend les mêmes deux codes. Ne pas ré-appeler `CheckLength` à côté.
  - **`type`, deux phases** (PAR-ERR-03G, révisions M1-ADR-05F/05G ; remplace la liste de la spec) : **phase 1**, lu **avant tout autre champ** par `ChannelValidators.TryReadChannelType` (appelé par `ValidateChannelPatch`, branche `Guild`, et `ValidateCreateGuildChannel`) : tout ce qui n'est pas l'un des treize
    types des docs (`ChannelValidators.ChannelTypes` = `0-5, 10-16` ; la chaîne décimale d'un des treize passe) ⇒ `ENUM_TYPE_COERCE` « Value "99" is not a valid enum value. » (`FormValidation.AddEnumCoerce`), **seul dans l'arbre**, le reste du corps n'est pas validé : le validateur **retourne tout de suite** ce `50035`, il ne l'ajoute pas
    au `FormErrors` commun (seul `type` coupe ainsi la phase 1) ; ne pas passer par `ReadOptionalInteger` (`NUMBER_TYPE_*`). **Phase 2** : à la mise à jour, `UpdateChannel` ⇒ `ChannelTraits.ConvertibleTo(kind)` vide (voix, stage, catégorie, forum, media) ⇒ `StateFailureKind.ChannelTypeNotChangeable` (`CHANNEL_TYPE_CHANGE_INVALID`,
    `DiscordError.ChannelTypeChangeInvalid`), sinon cible hors des conversions permises ⇒ `InvalidChannelType` avec `StateFailure.Choices` = `TypeChoicesOf(kind, allowed)` (type courant + conversions permises, croissant : `(0,)` pour un texte, `(0, 5)` pour des annonces ; `DiscordError.InvalidChannelType(choices)`, ne pas composer le message ailleurs) ;
    à la création, un type des docs que le fake ne crée pas (1, 3, 10-12, 14) ⇒ `CannotExecuteOnChannelType` (`50024`, sans arbre `errors`), plus de liste de types créables.
  - **Deux lectures des conversions** (UR-065, M4-REST-10) : `ChannelTraits.ConvertibleTo(kind)` = la lecture **par type** (texte ↔ annonces ; elle choisit entre `BASE_TYPE_CHOICES` et `CHANNEL_TYPE_CHANGE_INVALID`) ; ce que la **guilde** permet à l'appelant se lit en **un seul endroit**, `FakeDiscordState.CanBecome(caller, guild, target)` (+ `HasNewsFeature`, constante `false`
    tant que les `features` ne sont pas modélisées) via `AllowedConversions` : le bot ne **devient** salon d'annonces que dans une guilde avec `NEWS` (aucune), `StateCaller.Fixture` (seed, commandes de test) n'est pas contrôlé. Un contrôle de l'**appelant**, pas un invariant : ne pas tester `NEWS` ailleurs, ne pas refuser la création d'un type 5 ni le seed
    `AnnouncementChannel`. Par REST seule 5 → 0 aboutit (à sens unique) ; pour tester une conversion 0 → 5 d'état, passer `StateCaller.Fixture`. Une nouvelle conversion de type = une ligne de `ConvertibleTo` + son cas dans `CanBecome` si une fonctionnalité de guilde la conditionne.
  - **Tests** : `ChannelsTestSupport.HasFieldError(exception, "type")` pour affirmer qu'une branche de l'arbre `errors` **n'existe pas** (`FieldErrors` lève sur un chemin absent) ; un `[Theory]` public ne prend pas `ChannelKind` (interne) : passer des `int`. Un test de phases envoie, par `rest.ModifyGuildChannelAsync`
    (ou `SendRequestAsync`), un corps qui mêle erreurs de forme et `type` refusé, puis le même corps sans la forme invalide pour voir `type` seul. Un salon inconnu ou hors du bot (`/channels/1`, salon de `Seed.Guild(…, withBot: false)`) se teste avec un corps **invalide** pour prouver que la portée passe avant la forme.
  Un `[Theory]` public ne peut pas prendre un type `internal` (`ChannelKind`…) en paramètre : passer des `int`/`string`.
- **Famille Guilds** (M1-REST-06) : conventions qui se réutilisent pour les autres routes de guilde (rôles, membres…).
  - **Réglages d'une ressource en un bloc immuable** : les champs qu'un `PATCH` change et que l'objet porte vivent dans un `record` (`GuildSettings`)
    tenu par l'entité et rendu par le snapshot (propriété `init`, valeur par défaut : aucun constructeur existant ne change) ; la mise à jour
    construit le nouveau bloc par `with`, compare à l'ancien (`!=`) et ne publie (`GuildUpdated`) que si quelque chose a changé.
  - **Champ à trois états dans une entrée d'état** : `Change<T>` (`IsSet`, `Value`) : `default` = non envoyé, `Change<T>.To(null)` = effacer. Pour un `ulong?`
    écrire `Change<ulong?>` (un `T?` non contraint ne devient pas `Nullable<T>`).
  - **Réglage qui désigne un autre objet** (un salon d'une guilde) : l'état vérifie l'appartenance et le type **avant toute écriture**
    (`InvalidGuildChannelReference`, le champ fautif voyage dans `StateFailure.Field`), et la suppression de l'objet visé efface le réglage dans le même commit.
  - **Lot validé en entier puis appliqué** (`PATCH /guilds/{id}/channels`) : contrôler tous les éléments (existence), puis la règle de lot (`40009`),
    puis les invariants par élément, **puis** écrire dans l'ordre du tableau ; publier un fait par objet **réellement** différent après le lot
    (comparer l'état avant/après, premier passage dans l'ordre du tableau), pas un fait par entrée.
  - **Refus d'un lot indexé** : un refus d'état qui vise l'entrée N d'un corps tableau porte l'indice (`StateFailure.Index`, posé par l'état : `failure with { Index = i }`) et la
    fabrique `DiscordError` correspondante prend `int? index` pour écrire `N.parent_id` (même chemin que les erreurs structurelles `N.id`).
  - **Valeur que tout lecteur doit rendre pareil** (REST, futur `GUILD_CREATE`) : la résoudre **dans l'état**, pas dans le `*Wire` (ex. `GuildSnapshot.OwnerId` =
    propriétaire stocké, jamais de repli `?? _botId`) ; toute projection d'une guilde passe par `SnapshotOf(guild)` sous le verrou.
  - **Corps racine tableau** : `request.Body.TryParseJson` (`50109`), racine non tableau ⇒ `BASE_TYPE_BAD_TYPE` à la racine (`AddBadType(errors, "", "array")`),
    puis une `errors.Scope("<indice>")` par élément pour que les chemins soient `0.id`, `1.position`.
  - **Liste de DTO de familles différentes** : une classe-union (`GuildChannelUnion`, une propriété par variante, exactement une renseignée) avec
    `[JsonConverter]` fermé qui écrit la variante avec `FakeDiscordJsonContext.Default.<Variante>` ; ne pas passer par `object`.
  - **Réponse 201** : `RestResult.Json(HttpStatusCode.Created, dto, typeInfo)` (`RestResult.Ok` est 200) ; `ChannelWire.ToText/ToVoice/ToCategory/ToForum` sont publics, réutilisables.
  - **Pièges NetCord** : `GetGuildAsync` écrit la query `?with_counts=True`/`False` (texte de `bool`), pas `true` : lire sans tenir compte de la casse ; un JPEG part en
    `data:image/jpg;base64,` (pas `jpeg`) : `ImageData.TryGetHash` accepte les deux, ne rien normaliser dans un validateur ; `GuildOptions`/`GuildChannelProperties` n'envoient jamais `null` (tester les
    `null` par `SendRequestAsync` + corps à la main) ; `ForumLayoutType` NetCord : `NotSet`=0, `ListView`=1, `GalleryView`=2.
  - **Conformité stricte** : une propriété requise nullable de la spec (`icon`, `description`, `incidents_data`…) s'écrit `null` (pas `WhenWritingNull`) ; seules les propriétés
    facultatives (`approximate_member_count`) s'omettent. Le type de salon 16 (media) n'est pas dans l'énumération de la spec : un scénario de conformité ne peut pas le
    créer, le couvrir dans les tests de route.
  - **Un test qui veut une route non implémentée** ne doit plus prendre une route de la famille Guilds (`GET /guilds/{guild_id}` est implémentée) :
    `RestTestHarness` a son propre jeu de bindings, mais choisir une route lointaine (`/guilds/{guild_id}/vanity-url`…) pour un test sur `RestRoutes.Bindings`.
- **Famille Members** (M1-REST-07) : conventions pour une sous-ressource de guilde indexée par utilisateur (rôles, bans, futurs `members/@me`).
  - **Une seule résolution** : `ResolveMember(caller, guildId, userId)` (`FakeDiscordState.Members.cs`) enchaîne `GuildAccess` (profil `Denied`) puis le membre
    (`UnknownUser` `10013` si le fake ne connaît pas l'utilisateur, puis `UnknownMember` `10007` s'il existe sans être membre ; ordre à confirmer UR-019) ; toutes les opérations de la famille l'appellent sous le verrou, jamais `_members` directement.
    Un handler reçoit des `MemberDetails` (membre **et** utilisateur, détachés) car le JSON d'un membre porte `user`.
  - **Faits** : `MemberUpdated` (nick, rôles, timeout, profil) et `MemberRemoved` (le membre tel qu'il était + l'utilisateur) à côté de `MemberAdded` ; comme pour une guilde,
    un `PATCH` ne publie que si une valeur **change** (comparer avant d'écrire ; liste de rôles comparée comme **ensemble**) ; un `PUT`/`DELETE` de rôle déjà dans l'état voulu
    renvoie 204 sans fait (`StateResult<bool>` : `true` = changé).
  - **Validation avant écriture** d'une mise à jour multi-champs : membre → rôles (le premier inconnu, `@everyone` ignoré comme à `AddMember`) → règles de timeout → puis écrire ; un refus ne laisse rien.
  - **Une même entrée d'état pour deux routes** : `UpdateMemberInput` sert `PATCH …/{user_id}` et `PATCH …/@me` (le validateur de `@me` y met `request.Caller.UserId`). Les routes littérales
    (`@me`, `search`) sont inventoriées à côté de `{user_id}` : le littéral prime, rien à faire. Une réponse commune à deux schémas de la spec (`GuildMemberResponse`,
    `PrivateGuildMemberResponse`) = un DTO sans les propriétés facultatives en trop (le mode strict ne les exige pas).
  - **Défaut de pagination documenté mais que NetCord n'utilise pas** : la doc donne `limit` = 1 par défaut (`list`, `search`) alors que NetCord envoie toujours `limit` ; implémenter le défaut de la doc et le tester par `SendRequestAsync` brut.
  - **Date-time ISO 8601** (corps ou query) : `FormValidation.TryReadDateTime(raw, path, errors, out value)` (formats ISO stricts, sans offset = UTC, `DATE_TYPE_PARSE` sinon ; refuse `12/25/2026`), jamais `DateTimeOffset.Parse`.
  - **Route dont le seul succès possible est « déjà fait »** (`PUT …/members/{user_id}` sans OAuth2) : répondre le 204 documenté pour l'état déjà atteint, puis l'erreur du catalogue ; le dire dans la ligne de parité.
  - **Image de guilde** (`avatar`/`banner` d'un membre) : réutiliser `GuildValidators.ReadImage` (interne, `Change<string>` avec hash dérivé) plutôt que d'en écrire un second.
  - **Protéger le bot et le propriétaire** (`DELETE …/members/{user_id}`, timeout) : `StateFailureKind.MissingPermissions` (`50013`) **sans calcul de permissions** ; le test d'état attendu « un kind sans entrée du catalogue
    lève `NotSupportedException` » (`DiscordErrorTests`) prend un kind qui n'a toujours pas d'entrée (`MemberAlreadyExists`) : le changer quand on le catalogue.
  - **Tests** : semer un membre avec pseudo/rôles par `discord.State.AddMember(StateCaller.Fixture, new AddMemberInput(guild.Id, user, "Nick", [role]))` après `discord.Seed.User(...)`
    (le seed n'expose pas le pseudo) ; un rôle administrateur par `discord.State.CreateRole(StateCaller.Fixture, new CreateRoleInput(guild.Id, "Admins", Permissions: 1UL << 3))`.
    NetCord : `GetGuildUsersAsync` n'a pas de `cancellationToken` (`.WithCancellation(Ct)`), pagine par `after` jusqu'à une page **plus courte** que `BatchSize` (une dernière requête vide quand
    le total est un multiple) ; `TimeOutUntil = default(DateTimeOffset)` écrit `null` (efface le timeout) et `ImageProperties.Empty` écrit `null` (efface l'image) ; `Nickname = ""` efface le pseudo, `null` n'est jamais envoyé
    (tester `{"nick":null}` par `SendRequestAsync`). Le bot est le membre d'ID le plus petit : il ouvre tout listing trié par ID.
  - **Route NetCord hors spec** (M1-REST-07B, `POST /guilds/{guild_id}/members-search`) : elle est déjà dans `Rest/NetCordOnlyRoutes.cs` (`InSpecification: false`), il suffit d'ajouter le `RouteBinding.Of` de sa famille (le littéral de la clé = le template de l'inventaire).
    La forme de la requête et de la réponse se lit dans NetCord, pas dans la spec : le convertisseur JSON de ses `…PaginationProperties`/`…Query` (ce qu'il **écrit**) et les `JsonModels` (ce qu'il **lit**) ; ne répondre que ce que NetCord lit, plus au plus ce que l'on sait de Discord (à noter comme hypothèse).
    Le scénario de conformité reste **obligatoire** (la garde le demande) : il appelle la route par le vrai `RestClient` et finit par `ContractAssert.Conforms(...)`, qui n'a aucun schéma à valider mais échoue si la route n'a pas été atteinte ; l'assertion de forme porte sur les objets NetCord. Ligne de parité 🟡 « hypothèse, à confirmer » tant qu'aucune source officielle ne tranche.
  - **Pagination à curseur composite que NetCord inverse** (`{guild_joined_at, user_id}`) : lire d'abord `PaginationProperties<T>.Prepare` et `ContentPaginationAsyncEnumerable` (le **dernier** élément d'une page est le curseur suivant, arrêt dès qu'une page est plus courte que `limit`) et le commentaire « Reversed for a reason » du convertisseur : la direction `Before` de NetCord (par défaut, sans curseur) envoie `after`, `After` envoie `before` avec un curseur minimal ; l'ordre de l'API est donc **décroissant**, `after` = clés sous le curseur, `before` = les `limit` clés les plus proches au-dessus rendues en décroissant (NetCord inverse la page). Comparer les clés en `(long ms, ulong id)` (jamais en `DateTimeOffset` : le curseur est tronqué à la milliseconde) et départager les égalités par l'ID.
  - **Termes de recherche** : une plage `{range:{gte,lte}}` est **une** condition (les deux bornes en ET) ; sinon un `or_query` à deux bornes serait toujours vrai. `and_query` = tous les termes, `or_query` = au moins un, un côté vide ne contraint pas. Un entier 64 bits (millisecondes) ne passe pas par `ReadOptionalInteger` (`int`) : lire en `long` avec `BIGINT_TYPE_COERCE`.
  - **Tests** : des membres qui rejoignent à des instants différents = `FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock })` avec un `FakeTimeProvider(VirtualTimeProvider.DefaultNow)` que l'on avance entre deux `guild.Member(...)` ; avec l'horloge figée, tous rejoignent à la même milliseconde (tri par ID). `GuildUser.JoinedAt` est `DateTimeOffset?`. Un corps JSON interpolé avec beaucoup d'accolades fermantes ne passe pas même en `$$$"""` : `"""…ROLE…""".Replace("ROLE", …)`. `GuildUser.GetInfoAsync()` envoie une recherche `user_id` avec `limit` 1.
- **Salons privés** (ADR 0014, M1-REST-02C1) : DM (type 1) et group DM (type 3) sont la famille `ChannelFamily.Private` de la table de traits ; tester « salon privé » par
  `ChannelTraits.Of(kind).Family == ChannelFamily.Private` (ou `channel.Traits.Family`), jamais par `GuildId is null` ni `Kind == Dm` quand la règle vaut pour les deux.
  - **Rendu `/channels/{id}`** : `ChannelRoutes.Render` choisit le DTO par le **type** (guilde ⇒ `ChannelWire.RenderGuildChannel`, 1 ⇒ `PrivateChannelResponse`, 3 ⇒
    `PrivateGroupChannelResponse`) ; un nouveau type privé = une branche de plus, sans toucher aux autres.
  - **`RecipientIds` n'est jamais le bot** : le bot est participant implicite de tout salon privé (le DM avec soi-même est refusé : `CannotMessageUser` ⇒ 403 `50007`,
    qui vient **après** `UnknownUser`) ; une liste de destinataires qui ne décrit pas un groupe est une `ArgumentException` levée par l'état avant toute écriture,
    pas un `StateFailure`.
  - **« Seuls les participants agissent »** : `MayActIn(channel, userId)` (`FakeDiscordState.PrivateChannels.cs`) est appelé par `CreateMessage` et `AddReaction`, **après**
    `UnknownUser` et avant tout commit, pour tout appelant ; un test d'état qui écrit dans un DM au nom d'un tiers prend un utilisateur qui en est participant.
    `NotChannelRecipient` et `MaxGroupDms` n'atteignent pas REST (pas de fabrique `DiscordError`, `FromStateFailure` lève `NotSupportedException` ; le seed les rend en
    `InvalidOperationException` par `SeedGuard.Describe`).
  - **Seed** : `Seed.DMChannel(userId, id?)` passe par `GetOrCreateDmChannel` (un utilisateur n'a jamais deux DM ; un `id` qui diffère de celui du DM déjà ouvert est une
    `InvalidOperationException`) ; `Seed.GroupDMChannel(recipients, name?, id?)` par `CreateGroupDmChannel` (sans `StateCaller`, le seed est son seul appelant) ; la poignée
    est `SeededDMChannel`. Pour un état sans seed, le test d'état crée d'abord le bot : `state.CreateBotIdentity(new CreateBotIdentityInput("bot"))`.
  - **NetCord** : `GroupDMChannel` (`Users` = les destinataires, `OwnerId`, `ApplicationId`, `Managed`, `IconHash`, `Name` qui vaut `null` sans nom) ; un group DM n'a **pas** de
    `guild_id`, `position` ni `topic` dans le JSON.
  - **Routes du group DM** (M1-REST-02C2) : `PATCH`, `DELETE /channels/{id}` et `…/recipients/{user_id}` (dossier `Rest/Routes/Recipients/`, validateur `RecipientValidators`).
    - **Champ qui n'existe que dans le schéma d'un type de salon** (`icon`, `UpdateGroupDMRequestPartial`) : depuis PAR-ERR-03B le validateur connaît le schéma (`request.Scope.ChannelSchema`) et juge `icon` **en phase 1** du seul schéma `GroupDm`
      (`GuildValidators.ReadImage` : `IMAGE_INVALID`, `BASE_TYPE_BAD_TYPE` pour un non-texte), réuni avec les autres erreurs ; la clé est **ignorée sans validation** pour les autres schémas. Il n'y a plus d'`IconInvalid` ni de `InvalidChannelIcon` : l'état ne juge jamais l'icône.
    - **`name`** d'un group DM : `""` efface (état : `null`), `null` ou absent = inchangé ; NetCord n'écrit jamais `null` (`WhenWritingNull`) mais écrit `""` et `ImageProperties.Empty` (⇒ `icon: null`).
    - **Quitter le groupe** = `LeaveGroupDmUnderLock` (messages retirés, salon retiré de `_channels`, ID gardé dans `_assigned`, un `ChannelDeleted`) : appelé par `DeleteChannel` **et** par
      `RemoveGroupDmRecipient` pour `user_id` = le bot. Un group DM quitté n'existe plus : `10003` partout, poignée de seed périmée (`InvalidOperationException`), un emplacement des dix est libéré.
    - **Route dont le succès est impossible sans OAuth2** (`PUT …/recipients`) : l'opération d'état (`CheckGroupDmRecipientAdd`) ne fait que les contrôles dans l'ordre (accès, group DM `50024`, utilisateur
      `10013`) et rend le salon ; le **handler** répond alors `DiscordError.InvalidOAuth2AccessToken()` (`50025`). Une borne seulement maximale (`maxLength`) s'écrit `CheckMaxLength` (`BASE_TYPE_MAX_LENGTH`).
    - **`DELETE` idempotent** : un utilisateur non destinataire (inconnu compris) rend 204 sans fait ; un retrait réel publie `ChannelRecipientRemoved` (aucun dispatch Gateway). `NotChannelRecipient` : le retiré n'écrit plus.
    - **Tests** : corps absent d'un `PUT` par `rest.SendRequestAsync(HttpMethod.Put, $"/channels/{id}/recipients/{uid}")` (sans contenu) ; un `Assert.Throws<InvalidOperationException>(() => discord.Seed.GroupDMChannel([a], id: group.Id))`
      prouve que l'ID n'est pas réutilisé ; `FieldErrors(exception)` sans chemin ne lit pas l'erreur racine (lire `Recorded.Requests[^1].ResponseBody` : `errors._errors[0].code`).

- **Famille Roles** (M1-REST-08) : conventions pour une sous-ressource de guilde indexée par son propre ID, avec une position.
  - **Une seule résolution** : `ResolveRole(caller, guildId, roleId)` (`FakeDiscordState.Roles.cs`) = `GuildAccess` (profil `Denied`) puis le rôle (`10011` s'il n'existe pas **ou** appartient à une autre guilde) ; `CreateRole`
    et `ListGuildRoles` restent dans `FakeDiscordState.cs` (le seed les utilise). La projection `RoleWire.ToRole` (`Rest/Routes/Roles/`) est partagée avec `GuildWire` (`GuildResponse.roles`) : un seul rendu de rôle.
  - **Défaut qui dépend de l'état** (création : permissions d'`@everyone`) : le validateur ne lit pas l'état, il pose un drapeau (`CreateRoleInput.InheritEveryonePermissions`) que l'état résout sous le verrou ; le seed garde « aucune permission ».
  - **Limite avant allocation** : `MaxGuildRoles` (250, `@everyone` compris) est contrôlé après l'accès et **avant** `ResolveNewId` (un refus ne consomme pas le générateur ; test avec `ScriptedGenerator.Calls`).
  - **Champs nullables d'un `PATCH`** : `null` = inchangé (nom, permissions, couleurs, booléens), sauf `icon`/`unicode_emoji` où `null` efface (`Change<string>` ; `GuildValidators.ReadImage` pour l'image). `colors` (objet) remplace le jeu des trois
    couleurs et prime sur `color` (déprécié, ne touche que la primaire) ; un `tertiary_color` force le style holographique documenté.
  - **Entier 64 bits en chaîne** (`permissions`) : chaîne **ou** nombre (la spec dit entier, la doc chaîne, NetCord envoie une chaîne), erreur `BIGINT_TYPE_COERCE` « Value "x" is not int64. » (hypothèse).
  - **Lot de positions** (`PATCH …/roles`) : même patron que `PATCH …/channels` (valider tout, puis contrôler tout, puis écrire dans l'ordre ; un fait par rôle réellement déplacé) ; la réponse est la liste **de tous** les rôles ; valeurs
    stockées, jamais de renumérotation. `@everyone` ne se déplace pas (`InvalidRole`), mais garder la position 0 est accepté.
  - **Suppression** : retirer le rôle de `guild.RoleIds`, de `_roles` **et** de chaque `MemberEntity.RoleIds` de la guilde dans le même commit ; un seul fait `RoleDeleted`, **pas** de `MemberUpdated` (Discord n'envoie que `GUILD_ROLE_DELETE`).
  - **Pièges NetCord** : `Role.RawPosition` (pas `Position`, qui est un `RolePosition` comparable) ; `Role.Colors.PrimaryColor.RawValue` ; `RoleOptions.Colors`/`RoleProperties.Colors` prennent un `RoleColorsProperties(Color)` (NetCord n'envoie
    plus `color`) ; `ImageProperties(ImageFormat, ReadOnlyMemory<byte>)` n'accepte pas un littéral de collection : `new byte[] { … }` (dans les tests de conformité) ; `ImageProperties.Empty` écrit `null` (efface l'icône) ; un littéral de chaîne brute
    interpolé `$$"""…"""` refuse trois accolades fermantes de suite : construire le JSON avec `Replace`.
  - **Tests** : semer un rôle par `guild.Role("Nom")` (position = suivante, `@everyone` = 0) ; pour 250 rôles, `for (i = 1; i < FakeDiscordState.MaxRolesPerGuild; i++) guild.Role(...)` (`@everyone` est le premier).

- **Famille Bans** (M1-REST-09) : conventions pour une sous-ressource de guilde indexée par utilisateur qui **survit** à l'appartenance, et pour un lot partiel.
  - **Entité dans ses propres fichiers** : `State/Bans.cs` (entité, snapshots, faits `BanAdded`/`BanUpdated`/`BanRemoved`, entrées) et `FakeDiscordState.Bans.cs` (opérations **et** le champ `_bans`, déclaré dans le fichier partiel : un champ de classe partielle n'oblige pas à toucher `FakeDiscordState.cs`) ; un fait qui n'a de sens que pour la famille vit avec elle, pas dans `StateChange.cs`.
  - **Une règle qui vaut ailleurs** : `AddMember` (seed) **et** `IsGuildMember` (`PUT …/members/{user_id}`) refusent un banni (`UserBanned`, `40007`) **avant** « déjà membre » ; toute future entrée dans une guilde (invitation, OAuth2) doit passer par la même vérification de `_bans`.
  - **En-tête `X-Audit-Log-Reason`** : `FakeRestRequest.AuditLogReason` (lu et décodé de l'URL par le pipeline ; NetCord l'échappe avec `Uri.EscapeDataString` ; longueur non bornée, Discord : 512) ; un validateur le recopie dans son payload (`BanUserInput.Reason`), l'état le stocke : ce n'est pas un journal d'audit. Côté NetCord : `new RestRequestProperties { AuditLogReason = "…" }` passé en `properties:`.
  - **Pagination `before`/`after` de l'API** : toujours rendue croissante ; `before` = les `limit` plus **proches** sous le curseur puis re-triés croissants (NetCord inverse chaque page et pagine en arrière avec le dernier élément rendu : prendre les plus petits casserait sa pagination), `before` l'emporte sur `after` (documenté). NetCord envoie toujours `limit` (`BatchSize`) : le défaut documenté (1000) se teste par `SendRequestAsync` brut.
  - **Opération qui retire une autre ressource et en publie plusieurs faits** : ordre fixe dans **un** commit, `MemberRemoved`, `BanAdded`, puis la purge, salon par salon (ID croissants) : un `MessageDeleted` si le salon n'a qu'un message purgé, un `MessagesBulkDeleted` s'il en a plusieurs (hypothèse UR-027) ; la fenêtre de suppression se lit dans l'ID du message (`Snowflake.CreatedAt(id) >= now - secondes`, borne incluse) sur l'horloge du fake, jamais sur une horloge réelle ; les salons d'une **autre** guilde ne sont pas touchés. **Une seule lecture d'horloge par mutation** (ADR 0003) : `ReadClock()` une fois dans l'opération publique, passée aux aides privées (un lot la partage entre ses éléments). La purge est **cherchée avant** d'écrire (`FindRecentMessagesOf`), pour savoir si un re-ban change quelque chose.
  - **Mutation effective sans event Discord** (re-ban) : un fait interne dédié (`BanUpdated`, ignoré par la Gateway) quand une valeur change ou qu'une purge a lieu, **rien** sinon (ADR 0003 : une mutation effective produit au moins un fait, une mutation sans effet aucun).
  - **Lot où un échec n'en est pas un** (`bulk-ban`) : un élément refusé (inconnu, déjà banni, bot, propriétaire) va dans la liste d'échecs **sans erreur HTTP** ; seul « aucun élément n'a réussi » est une erreur (`BanFailed`, `500000`, **500**) et rien n'est alors écrit ; les listes rendues suivent l'ordre de la requête. Un doublon est refusé par le validateur (`uniqueItems`), mais l'état le traiterait comme « déjà banni ».
  - **Corps absent** : `PUT …/bans/{user_id}` et `POST …/bulk-ban` ont un corps requis (spec) ⇒ `TryReadJsonObject` rend `50109` ; le `DELETE …/bans/{user_id}` déclare aussi un corps requis dans la spec mais NetCord n'en envoie pas : son validateur ne le lit pas. NetCord n'écrit `delete_message_seconds` que s'il est non nul (`WhenWritingDefault`) : `{}` est le corps du cas courant.
  - **Tests** : semer un banni par `guild.Ban(userId, "reason")` (amendement 04E : même opération d'état que la route, sans purge, sans entrée dans `Recorded.Requests`, y compris dans une guilde `withBot: false` ; le bot lève `ArgumentException`, le propriétaire `InvalidOperationException`) et **ne pas** passer par `State.BanGuildUser(StateCaller.Fixture, …)` ; poser le ban par REST seulement quand c'est l'acte testé ; un message ancien par `channel.Message("x", author, IdAt(Now - …, compteur))` avec un compteur **jamais égal** à celui d'une ressource déjà créée à la même milliseconde (`IdAt(Now, 1)` entre en collision avec l'ID de la guilde seedée : décaler d'une minute). `GuildBan.GuildId`, `GuildBulkBan.BannedUsers`/`FailedUsers` (listes d'`ulong`) ; `GetGuildBansAsync` sans `cancellationToken` : `.ToListAsync(Ct)`.

- **Gestes de tiers par le seed** (M1-06B, amendement 04F de l'ADR 0004) : un geste que le bot ne peut pas faire lui-même (retirer un membre, épingler au nom d'un autre) est une méthode de poignée qui appelle **l'opération d'état de la route** avec `StateCaller.Fixture`, via un helper de `SeedGuard` (`RemoveMember`, `PinMessage`) : pas de requête REST, rien dans `Recorded.Requests`, les mêmes faits que la route.
  - **Une règle qui ne vaut que pour la route se garde sur l'appelant** : « un bot ne s'expulse pas » (`50013`) n'est refusé que pour `StateCaller.Bot` (`RemoveGuildMember`), alors que l'invariant du propriétaire (04D) l'est pour tout appelant ; ne pas réutiliser `IsProtectedMember` (bot **ou** propriétaire) pour une opération que le seed rejoue. Ban, `bulk-ban` et timeout gardent `IsProtectedMember` : le seed ne lève pas de ban et ne met pas le bot en timeout. Tester les deux appelants dans `State/MemberRemovalStateTests.cs`.
  - **Refus d'état → `InvalidOperationException`** par `SeedGuard.Describe` ; un `MissingPermissions` n'est traduit en « propriétaire » que si `userId == ownerId` (sinon la description générique), comme `BanUser`. Un `StateFailureKind` que le seed rencontre pour la première fois (`CannotExecuteOnSystemMessage`) reçoit son message dans `Describe`.
  - **Retirer le bot** (`guild.RemoveMember(discord.ApplicationId)`) donne le même `MemberRemoved` que `LeaveGuildAsync` : la guilde devient invisible par REST (04B), `guild.Member(discord.ApplicationId)` le fait revenir ; le propriétaire (bot compris) ne se retire pas. Une route à jeton (callback) reste acceptée : pour le prouver sans route de followup, retirer le bot **dans** le handler d'`ExecuteAsync` avant `SendResponseAsync`.
  - **`PinMessage` applique `MayActIn`** à celui qui épingle (salon privé : le bot ou un destinataire), après `UnknownUser` et avant l'idempotence ; ordre complet : message et son type, `UnknownUser`, `NotChannelRecipient`, déjà épinglé (`false`, rien), `MaxPins`. Seul le seed peut y rencontrer `NotChannelRecipient` (le bot l'est toujours par REST).
  - **Tests** : `Facade/SeedRemoveMemberTests.cs`, `Facade/SeedPinTests.cs` ; compter les messages d'un salon par `discord.State.ListMessages(StateCaller.Fixture, id, limit: 100).Value.Length` (le snapshot d'un salon n'a pas la liste) ; prouver « aucun ID consommé » par un `ScriptedGenerator` (`Calls`) passé en `FakeDiscordOptions.SnowflakeGenerator` ; la route de followup (`/webhooks/{id}/{token}`) n'existe pas avant M2-03 (404 code 0).

- **Guildes de l'utilisateur courant** (M1-REST-10, `/users/@me/guilds`) : conventions pour les routes « du bot » qui regardent l'adhésion elle-même.
  - **Départ du bot = `MemberRemoved` de l'utilisateur du bot**, pas un fait dédié : symétrique de `MemberAdded` pour l'arrivée (`GUILD_CREATE`) ; M3-03 reconnaît le bot à `User.Id` et en tire `GUILD_DELETE`
    (+ `GUILD_MEMBER_REMOVE`, que les docs de `Leave Guild` citent aussi). `LeaveGuild` (`FakeDiscordState.Users.cs`) résout en profil `Hidden` (guilde inconnue **ou** sans le bot ⇒ `10004`), ne retire que
    l'adhésion (la guilde, ses salons et ses autres membres restent) et un second départ rend `10004`. Toute opération qui retire aussi le bot (ban, kick du bot) doit rester sur ce même fait.
  - **Propriétaire** (M1-06, amendement 04D de l'ADR 0004, UR-029) : toute guilde a un `OwnerId` **non nullable**, stocké, qui est l'un de ses **membres** ; aucune opération ne le retire (ni transfert).
    `CreateGuild` sans `OwnerId` crée l'utilisateur `owner` (non bot, ID alloué **après** celui de la guilde) et son adhésion dans le même commit (`UserCreated` puis `GuildCreated`, qui porte `OwnerMember` ; pas de `MemberAdded`) ;
    avec `OwnerId`, l'utilisateur existant est inscrit et rien n'est alloué ; le bot propriétaire exige `WithBot` (`ArgumentException` sinon). Tout lecteur lit `guild.OwnerId` (`owner_id`, `owner` de `/users/@me/guilds`, `50055` au départ
    du bot propriétaire) ; la règle provisoire de protection est **unique** : `IsProtectedMember(guild, userId)` (= le bot ou le propriétaire) pour expulsion, ban, `bulk-ban` **et** timeout (`IsProtectedOrAdministrator`), jusqu'à M4-REST-05.
    Tests : `discord.Seed.Guild("Owned", ownerId: alice)` (jamais `State.CreateGuild` + `AddMember` du propriétaire : déjà membre), `guild.OwnerId`, `discord.Seed.Guild("Mine", ownerId: discord.ApplicationId)` pour le bot propriétaire.
    **Piège** : chaque guilde par défaut compte **un membre et un utilisateur de plus** (le propriétaire) et un ID de plus alloué juste après la sienne : listes et compteurs de membres = bot + propriétaire + les ajoutés, premier fait d'une guilde = `UserCreated`.
    À égalité de `joined_at` (même instant virtuel), le propriétaire (ID plus grand) précède le bot dans les tris décroissants (`members-search`).
  - **Route listée `OAuth2` seule dans la spec** (`get_my_guild_member`) : **aucun handler** ; le pipeline (`RestCaller.Satisfies`) répond 401 au bot avant tout. Le dire dans la ligne de parité (citation `security` de la spec + non-objectif
    OAuth2 de `vision.md`), la marquer ➖ et la prouver par un test `[Parity]` via NetCord (`GetCurrentUserGuildUserAsync` ⇒ `RestException` 401, code `0`, tentative journalisée) ; pas de scénario de conformité (la garde ne vise que les handlers).
  - **Liste paginée par curseur d'ID** : défaut de `limit` de la doc (200 ici) ; `after` ⇒ croissant ; **`before` seul ⇒ les `limit` plus proches sous le curseur, rendus en ordre décroissant**, car le paginateur de NetCord (`QueryPaginationAsyncEnumerable`) prend
    le **dernier** élément d'une page comme curseur suivant et s'arrête dès qu'une page est plus courte que `BatchSize` (un ordre croissant avec `before` donnerait des doublons ou des guildes manquantes ; l'ordre décroissant est choisi pour que NetCord fonctionne, Discord ne le documente pas, à confirmer UR-025). `PaginationDirection.Before` sans `From` envoie `before=9223372036854775807`
    (`long.MaxValue`). `GetCurrentUserGuildsAsync(GuildsPaginationProperties)` écrit `?with_counts=True&limit=N[&after=ID]` (+ `shard=` si fixé) ; `WithCounts` ⇒ `RestGuild.ApproximateUserCount`/`ApproximatePresenceCount`, sinon `null`.
    L'énumération se lit par `.ToListAsync(Ct)` (pas de `CancellationToken` dans la méthode).
  - **`permissions` avant M4-REST-05** : OU des bits **stockés** d'`@everyone` et des rôles du bot (`CurrentUserGuildOf`), sans expansion `ADMINISTRATOR`/propriétaire ni overwrite ; la valeur par défaut d'une guilde du seed est
    `FakeDiscordState.DefaultEveryonePermissions`. M4-REST-05 remplace ce calcul par le vrai (à ne pas dupliquer).
  - **Query booléenne** : `FormValidation.ReadQueryBoolean(request, "with_counts", errors)` (M1-DEBT-09) lit `True`/`False` (le texte .NET que NetCord écrit, casse ignorée) et `1`/`0` ; absent ⇒ `null` (le validateur applique son défaut,
    `?? false`), autre valeur ⇒ `BOOLEAN_TYPE_CONVERT` « Must be either true or false. » au chemin du paramètre (observé pour `GET /guilds/{id}?with_counts=maybe`, UR-004 2ᵉ exécution, PAR-ERR-03F ; extrapolé aux autres routes : **le même code que le booléen du corps**, `BOOLEAN_TYPE_COERCE` n'existe plus dans le fake). Utilisé par `GuildValidators.ValidateGetGuild` et `UserValidators.ValidateListMyGuilds` : ne plus recopier cette lecture.

- **Commandes d'application** (M2-07, `/applications/{application_id}/commands…` et `…/guilds/{guild_id}/commands…`, dossier `Rest/Routes/Commands/`, état `State/ApplicationCommands.cs` + `FakeDiscordState.Commands.cs`) :
  conventions pour un registre à **portée** (globale ou une guilde) dont les écritures prennent une définition entière.
  - **Une opération d'état par portée optionnelle** : `ulong? guildId` (`null` = globale) et un seul contrôle `CheckCommandScope(caller, applicationId, guildId)` : l'application de la route doit être celle du bot (`50001` sinon,
    comme fauxcord), puis, pour une guilde, `GuildAccess` en profil `Denied` (`10004` guilde inconnue, `50001` sans le bot). Les deux familles de routes (global/guilde) partagent les mêmes handlers et validateurs : le
    validateur lit `guild_id` seulement si `request.RouteParameters` le contient, le handler passe `route.GuildId`. Une commande d'une autre portée est `10063` (la portée de la route compte).
  - **Valeurs détachées à égalité structurelle** : le validateur lit tout le JSON une fois dans des `record` immuables (`CommandDefinition`, `CommandOptionValue`, `CommandChoiceValue`) ; les collections sont des
    `EquatableArray<T>` (égalité élément par élément, `default` = vide), jamais des `ImmutableArray` nus, pour que `existing.Definition != incoming` dise « rien n'a changé » : un `POST`/`PUT`/`PATCH` identique ne change
    ni `version` ni état et ne publie rien (une mutation sans effet ne committe aucun fait). Aucun `JsonElement` ne sort du validateur. Ce « rien » vaut **à ordre égal** : un `PUT` qui ne fait que réordonner
    change ce qu'un `GET` rend, donc publie un `ApplicationCommandUpdated` par commande dont le rang (parmi les commandes conservées) change, sans nouvelle `version`. L'égalité ne dépend pas de l'ordre des clés d'un dictionnaire de
    localisations (le validateur les trie par locale) mais dépend de l'ordre des `options` et des `choices` (tableaux qui comptent).
  - **Une option n'a que les champs de son type** : une option n'a que les champs de son type (`min_length` d'un string, `min_value` d'un integer…) ; le DTO unique `ApplicationCommandOptionResponse` laisse tout
    le reste `null`/omis (`WhenWritingNull`) parce que le contrat strict rejette une propriété que le schéma de l'option ne déclare pas ; `min_value`/`max_value`/`value` sont des `JsonNode` (`JsonValue.Create(long)` pour
    INTEGER, `double` pour NUMBER : le contrat distingue entier et nombre). `required` n'est écrit que s'il est vrai.
  - **Upsert et remplacement en bloc** : `POST` = 201 si créé, 200 si une commande de même (type, nom) existait (même `id`) ; `PUT` planifie d'abord (qui remplace qui, IDs à allouer, limites par type), puis écrit : un refus,
    ou une faute du générateur, ne laisse rien. Une entrée désigne sa cible par `id` puis par (type, nom), **en deux passes** (toutes les entrées par `id`, puis les restantes par type et nom) pour que l'association ne dépende pas de l'ordre des entrées ; un `id` qui désigne une commande
    d'un autre type n'associe rien (une commande ne change pas de type, hypothèse) ; les ordinaux sont réaffectés dans l'ordre reçu, et c'est l'ordre des lectures suivantes. Une commande supprimée
    (ou **renommée**) perd ses overwrites de permissions (doc).
  - **Ce qui dépend du type est jugé par l'état** : `PATCH` ne connaît pas le type de la commande à l'étape structurelle (motif du nom, description 1-100) : le validateur ne vérifie que les bornes de la spec, l'état rend
    `InvalidCommandName`/`InvalidCommandDescription`/`DuplicateCommandName` (un seul refus, après `Intercept`). Les champs sans objet pour le type (`options` hors slash, `description` d'un user/message) sont validés puis
    **ignorés** à la création et au `PATCH`.
  - **Route sans chemin de succès** (`PUT …/permissions`, Bearer exigé, pas d'OAuth2) : le validateur ne lit que les IDs (`50035`), le handler répond l'erreur du catalogue (`BotsCannotUseThisEndpoint`, 403 `20001`) ; un test arrange l'état
    par l'opération d'état avec `StateCaller.Fixture` (`SetCommandPermissions`, qui publie `CommandPermissionsUpdated`). À retenir pour toute route « OAuth2 only » que la spec liste aussi pour `BotToken`.
  - **Lien avec les interactions** : `CreateSlashCommandInteraction` donne le `data.id` de la commande enregistrée (celle de la guilde d'abord, puis la globale) via `FindRegisteredCommandUnderLock`, sinon l'ID ad hoc de M2-01 ;
    le reste de la définition n'est pas encore lu (M2-11).
  - **NetCord** : `ApplicationCommandProperties` (`SlashCommandProperties`, `UserCommandProperties`, `MessageCommandProperties`, `EntryPointCommandProperties` avec `EntryPointCommandHandler.ApplicationHandler`/`DiscordLaunchActivity`) ;
    `ApplicationCommandOptionProperties` n'a qu'un constructeur `(type, name, description)` (`ApplicationCommandOptionType.Double` pour NUMBER) ; `MinValue`/`MaxValue` sont des `double?` ; `default_member_permissions` part en **chaîne** et
    `new SlashCommandProperties(...) { DefaultGuildPermissions = 0 }` écrit `"0"` ; NetCord n'envoie jamais `null` (tester `name_localizations: null`, `options: null` par `SendRequestAsync` + `StringContent`) ; `ApplicationCommandGuildPermissions.Permissions`
    est un dictionnaire par ID ; `ApplicationCommandServiceManager.RegisterCommandsAsync(rest, applicationId, guildId?)` fait un seul `PUT` (global ou guilde) et exige des modules `ApplicationCommandModule<ApplicationCommandContext>` à méthodes d'instance.
  - **Tests** : `discord.ApplicationId` est l'ID de l'application **et** du bot ; `Seed.Guild("Elsewhere", withBot: false)` pour `50001` ; le statut du dernier appel se lit par `discord.Recorded.Requests[^1].StatusCode` (201 contre 200 d'un upsert, NetCord ne le rend pas) ; un `params T[]` de `record struct` ne se remplit pas
    avec des `new(…)` cible-typés (CS8752) : passer par une fabrique de test ; un message d'erreur d'un champ imbriqué se lit par `FieldErrors(exception, "options", "0", "name")` (chemin = clés de l'arbre `errors`, indices décimaux).
  - **Compléments M2-07B** (taille, localisation, limite quotidienne) :
    - **Règle qui porte sur la définition entière** (8000 caractères, `CommandRules.SizeOf`) : fonction pure dans `State/CommandRules.cs`, appelée **par le validateur** pour `POST`/`PUT` (erreur à la racine : `DiscordError.AddCommandTooLarge(errors, "")`, dans un `PUT` le `scope` de l'entrée donne `N._errors`) **et par l'état** pour `PATCH` sur la définition **résultante** (`StateFailureKind.CommandTooLarge`, avant d'allouer la `version`). Une règle jugée par deux étages = une seule fonction partagée, jamais deux comptes.
    - **Erreur à la racine** : `errors.Add(string.Empty, code, message)` ⇒ `errors._errors` ; `FieldErrors(exception)` sans chemin ne le lit pas, **lire `discord.Recorded.Requests[^1].ResponseBody!.Value.GetProperty("errors").GetProperty("_errors")[0]`** ; pour une entrée de `PUT`, `FieldErrors(exception, "1")` marche.
    - **En-tête de la requête lu par un validateur** : le pipeline le range dans `FakeRestRequest` (comme `AuditLogReason`) ; `FakeRestRequest.Locale` = `X-Discord-Locale`, sinon le tag de plus forte qualité d'`Accept-Language` (NetCord **échappe toute la valeur**, virgules comprises : déséchapper avant de découper). Un nouvel en-tête = un paramètre facultatif de plus de `FakeRestRequest` + `WithPayload`.
    - **Projection selon la lecture** : `CommandLocalization` (`WithDictionaries`, `Locale`) choisit entre dictionnaires et `*_localized` ; seules les deux routes de liste (`ValidateList` ⇒ `CommandListRequest`) le fixent, `CommandWire.ToResponse(command)` reste « dictionnaires seuls ». Un champ de spec facultatif que seule une lecture écrit = propriété `WhenWritingNull` du DTO.
    - **NetCord** : `Get*ApplicationCommandsAsync` n'a **pas** de `withLocalizations` et ses modèles ne lisent pas `name_localized` (à ce SHA) ; la query se teste par `rest.SendRequestAsync(HttpMethod.Get, $"/applications/{id}/commands", "?with_localizations=true", properties: …)`, la locale par `new RestRequestProperties { Localization = "fr" }` (⇒ `Accept-Language`), le résultat par le JSON (`ReadJsonAsync`, ou `Recorded.Requests[^1].ResponseBody`). `X-Discord-Locale` et les listes à qualités ne s'envoient pas par NetCord : `CreateRealRoutesHarness()` + `new FakeRestRequestHandler(harness.Context)` et un `HttpRequestMessage` à la main (`handler.AddDefaultHeader("Authorization", …)`).
    - **Limite par jour, par portée** : `RecentCommandCreates(guildId, now)` / `RecordCommandCreate` (`_commandCreates`, clé `0` = globale) sur une fenêtre glissante de `CommandCreateWindow` (24 h, borne incluse ⇒ ne compte plus) ; ne compter que les **créations** (cas « nouvelle commande » de `Upsert`, entrées non associées d'un `PUT`), contrôlé **avant** d'allouer un ID, `PUT` refusé en entier. Tests : `FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock })` + `FakeTimeProvider(VirtualTimeProvider.DefaultNow)`, et un « churn » (créer puis supprimer) × 200 pour épuiser la portée sans dépasser 100 commandes.
    - **Test de taille exacte** : 6 caractères de noms/descriptions + 25 choix de 100 + 100, 14 de 100 + 100 et un dernier de `97 + 97` = **8000** pile (`CommandSizeLimitTests.SizedCommand`) ; une localisation ne compte que si elle dépasse la valeur par défaut.

## 3. Handler (`src/Enx.NetCord.Testing/Rest/Routes/<Domaine>/`)

- Un handler par opération, enregistré dans la table de routes avec le template de la spec
  (`POST /channels/{channel_id}/messages`). Routes littérales avant paramétrées.
- Entrée : `FakeRestRequest` (méthode, template, paramètres, query, corps JSON ou multipart,
  `Authorization`, `X-Audit-Log-Reason`). Sortie : `FakeRestResponse` (statut, JSON, en-têtes).
- Validation structurelle (étape 3 du pipeline, sans lire l'état) : un validateur par opération,
  lié par `RouteBinding.Of(clé, handler, validateur)`. **Réutiliser** `Rest/FormValidation.cs`
  (ne pas recopier dans la famille) : `ValidateRouteSnowflake(request, "channel_id")`,
  `ReadRouteSnowflake(request, "message_id", errors)` (une route à plusieurs IDs : tous les `50035` d'ID dans un seul `FormErrors`),
  `TryReadJsonObject(request, out doc, out error)` (`50109` / `50035` `MODEL_TYPE_CONVERT`),
  `ReadOptionalString`, `ReadNullableString` (distingue « absent » de `null` = effacer, via `out present`),
  `ReadOptionalInteger(root, name, min, max, errors)` (entier ou chaîne numérique ; `NUMBER_TYPE_COERCE`/`MIN`/`MAX` ;
  absent ou `null` ⇒ `null` = inchangé), `ReadOptionalBoolean` (booléen du **corps** : `true`/`false` et le nombre `1` ⇒ `true` (observé, UR-004 2ᵉ exécution § 6.a) ; `0` ⇒ `false` (hypothèse, MP-UR004C) ; tout le reste, chaîne `"true"` comprise, ⇒ `BOOLEAN_TYPE_CONVERT` « Must be either true or false. », observé pour une chaîne, UR-004 ; ne pas confondre avec `ReadQueryBoolean`, dont l'erreur est la même), `CheckLength`,
  `TryReadSnowflake` (chaîne ou nombre), `AddBadType`, `AddRequired`, `TryParseSnowflake` / `NotSnowflakeMessage`.
  Un validateur de `PATCH` valide aussi le `channel_id`/`…_id` de la route en premier (`ValidateRouteSnowflake`) et
  met l'ID dans son payload ; l'état détermine ensuite ce qui s'applique au type de ressource (ex. DM : renvoyé inchangé). Accumuler les erreurs dans un
  `FormErrors` puis `DiscordError.InvalidFormBody(errors)`, ou rendre
  `RestValidation.Valid(recordDétaché)`, lu par `request.GetPayload<T>()`. Ne garder dans
  `Routes/<Domaine>/` que les règles propres au domaine ; une règle qui sert à deux familles
  remonte dans `FormValidation` (ou, si elle produit un type d'état, dans `Rest/MessageFormReaders.cs` pour les messages).
- **Portée d'une route** (amendement 05C de l'ADR 0005, M1-03C ; liaisons migrées par PAR-ERR-03B à 03D) : une route sous `/channels/{channel_id}` ou `/guilds/{guild_id}` résout son salon ou sa guilde,
  **accès compris, avant la validation** (`10003`/`10004`/`50001` passent avant `50035`/`50109`/`50006`/`10014`).
  - **Déclarer** : `RouteBinding.Of(key, handler, validator, scope: RouteScope.Channel())` ou `scope: RouteScope.Guild(GuildAccessProfile.Hidden | Denied)` (`Hidden` pour `/guilds/{guild_id}` et `…/preview`, `Denied` pour tout le reste, tableau de l'amendement 04B de
    l'ADR 0004). Le nom du paramètre (`channel_id`/`guild_id` par défaut) doit être dans le template (`RouteTable.Create` refuse sinon). Une route à jeton, une commande d'application ou `/users/…` **n'a pas** de portée. Le test d'architecture
    `Architecture/RouteScopeArchitectureTests` liste les routes des deux préfixes encore sans portée (`NotYetScoped`) : **retirer la clé de la liste** dans le commit qui déclare la portée, et il vérifie le type, le paramètre et le profil.
  - **Lire** : le pipeline lit et parse l'ID (un ID mal formé est le `50035` `NUMBER_TYPE_COERCE` de `ReadRouteSnowflake`, avant toute lecture d'état), puis le validateur lit **`request.Scope.Id`** (`ResolvedRouteScope(Id, ChannelSchema?)`) au lieu de relire
    le paramètre ; pour un salon, `request.Scope.ChannelSchema` (`Guild`, `Dm`, `GroupDm`) choisit le schéma de la requête (un `PATCH` de DM ne valide pas les champs de guilde). `request.Scope` lève `InvalidOperationException` si la liaison n'a pas de portée
    (bug de liaison). Un validateur de route à portée **ne rappelle plus** `ValidateRouteSnowflake` sur l'ID de portée, mais lit encore ceux des autres paramètres (`message_id`, `user_id`…).
  - **Le handler résout de nouveau** : l'opération d'état appelle son `GuildAccess` sous son verrou (le salon peut disparaître, le bot partir, entre l'étape 2 bis et le commit, par exemple pendant un `RestEffect.Delay`) ; ne jamais supposer que la portée lue par le
    pipeline est encore vraie. Seuls des faits immuables sortent de la lecture (`ChannelScope` : ID et schéma, jamais type, nom ni parent). Le profil d'une guilde est donc écrit deux fois (liaison, opération d'état) : les garder alignés.
  - **Phase 1 / phase 2** : le **validateur** (étape 3, hors verrou) juge ce que la requête et le schéma de la portée décident, **et** que la spec exprime ou qu'une observation place là (types, longueurs, bornes, énumérations de la spec, champ requis, nom vide
    d'un salon de guilde, `icon` d'un group DM) : **un seul `50035`** qui réunit toutes les erreurs de champ. L'**opération d'état** (étape 4, sous le verrou) juge tout ce qui lit une donnée modifiable (ressource secondaire `10008`/`10007`/`10011`, `type`, `parent_id`,
    bornes par type, limites, permissions) : **un seul refus** à la fois, dans l'ordre documenté de l'opération. Dans le doute, phase 2 et un point utilisateur. Une ressource secondaire du chemin (message, rôle, membre) n'est **jamais** une portée.
  - **`Intercept`** : une requête refusée à l'étape 2 bis (ou à la validation) ne consomme pas la règle ; elle l'est dès que le handler l'aurait reçue. Un test qui arme un effet puis vise par erreur un salon absent reçoit `10003`, pas l'effet.
  - **Tests** : `FakeDiscord.Create(options, RouteTable.Create(RouteInventory.All, bindings))` avec des liaisons de substitution (voir `Rest/RouteScopePipelineTests`) pour tout ce qui n'est pas une route réelle ; la course se joue avec `TimerProbe` + `RestEffect.Delay` et
    `guild.RemoveMember(discord.ApplicationId)` ou `discord.State.DeleteChannel(StateCaller.Fixture, id)` entre `await probe.Armed` et `clock.Advance`. NetCord prend une route en `FormattableString` : un chemin déjà construit passe par `FormattableStringFactory.Create(path)`.
- **Messages `BASE_TYPE_CHOICES`** : un seul écrivain, `FormValidation.AddChoices(errors, path, choices)` (entiers : `(0,)`, `(0, 5)` ; chaînes entre guillemets simples : `('a', 'b')`), via `FormValidation.FormatChoices` ; ne jamais composer le message à la main. Reste à part :
  les locales de `CommandValidators` (sans guillemets, autre hypothèse, M2-07). `StateFailure.Choices` (`EquatableArray<int>`) porte la liste d'un refus d'état : seul `InvalidChannelType` la lit (PAR-ERR-03B), via `DiscordError.InvalidChannelType(choices)`.
- **Tableaux typés, objets imbriqués, query** (`FormValidation`, M1-REST-03) : `TryReadArray` / `TryReadObject`
  (absent ou `null` ⇒ `false` sans erreur ; autre type ⇒ `BASE_TYPE_BAD_TYPE` / `MODEL_TYPE_CONVERT`),
  `ReadSnowflakeArray(root, name, minItems, maxItems, unique, errors)` (erreurs par indice `name.N`, `BASE_TYPE_BAD_LENGTH`
  si `minItems > 0`, sinon `BASE_TYPE_MAX_LENGTH`, `BASE_TYPE_ARRAY_UNIQUE`), `CheckMaxLength` / `CheckMaxCount`
  (`BASE_TYPE_MAX_LENGTH` « Must be N or fewer in length. »), `ReadQueryInteger` / `ReadQuerySnowflake` / `ReadQueryBoolean` (la query a les mêmes
  erreurs que le corps). Pour lire un objet imbriqué avec ses propres noms de propriété, **`errors.Scope("embeds.0")`**
  rend un `FormErrors` qui préfixe ses chemins : y passer les mêmes helpers `Read*` (`Scope` se chaîne ; son `IsEmpty` ne
  reflète que ce qui a été ajouté par la vue). Le validateur d'une route peut rendre en payload **un record d'entrée de
  l'état** (`CreateMessageInput`, `EditMessageInput`) ; le handler complète ce que seul l'appelant connaît
  (`payload with { AuthorId = request.Caller.UserId }`).
- **Multipart** (`payload_json` + `files[n]`, ex. NetCord `IMessageProperties.Serialize`) : `RestMultipart.IsMultipart(body)` /
  `TryParse(body, out parts)` (`MultipartPart` : `Name`, `FileName`, `ContentType`, `Length`, `Content` en `ReadOnlyMemory<byte>` ;
  noms non ASCII décodés). **C'est le seul parseur multipart** : le journal (`RecordedRestRequest`) l'utilise aussi, via
  `TryParse(bytes, lenient: true, out parts)` (une partie sans `name` est alors ignorée au lieu d'invalider le corps). Il travaille
  sur les octets et ne copie rien : `Content` est une tranche du corps, donc ne lire que `Length` pour un fichier et `Text`
  seulement pour `payload_json`. Une frontière n'est reconnue qu'en début de ligne et suivie de CRLF ou `--` : des octets de
  fichier qui lui ressemblent restent dans leur partie. Ne pas écrire un second lecteur ni décoder le corps en `string`.
  Lire `payload_json` avec `FormValidation.TryReadJsonObject(new RestRequestBody(part.Content, "application/json"), …)` (un
  `payload_json` absent = objet vide ; `RestMultipart.PayloadJsonName`). Le fake ne conserve que le nom, la taille et le type des fichiers ; l'`url` d'une pièce
  jointe est déterministe (`MessageWire.CdnHost`). NetCord numérote ses fichiers à partir de 0 et ne peut donc que **remplacer**
  les pièces jointes d'un message à l'édition ; tester la conservation par un `SendRequestAsync` JSON brut.
- **Lecteurs de message partagés** (`Rest/MessageFormReaders.cs`, M1-DEBT-10) : tout validateur qui lit un message (création, édition, réponse
  d'interaction, **et les futures routes de webhooks / followups M2-03, M4-REST-02**) appelle ces lecteurs, jamais une copie locale :
  `TryReadBody(request.Body, out document, out files, out error)` (JSON ou multipart : `payload_json` + `files[n]`, `payload_json` absent = `{}`),
  `ReadAllowedMentions(root, errors, rejectParseWithList)`, `ReadNewAttachments(root, files, errors, out retained)` (flux des routes de messages)
  ou, pour composer soi-même, `ReadAttachmentMetadata(root, files, errors, checkTitleLength, out exceeded)` puis `ReadFiles(files, metadata, errors)`.
  Les contenus, `flags`, embeds (`EmbedValidation.ReadEmbeds`), nonce et `message_reference` restent propres à l'appelant. Ils vivent à côté de
  `FormValidation` et non dedans parce qu'ils produisent des types d'état (`AllowedMentionsValue`, `NewAttachment`). Deux écarts historiques entre
  routes de messages et callback d'interaction sont des **paramètres explicites** : `rejectParseWithList` (`parse` exclusif de la liste de même
  type, `MESSAGE_ALLOWED_MENTIONS_PARSE_EXCLUSIVE`, hypothèse : vrai pour les messages, faux pour le callback) et `checkTitleLength` (`title` ≤ 1024 :
  vrai pour les messages, faux pour le callback). Une route de webhook choisit sa valeur par la règle de Discord, pas par copie ; un test direct de
  chaque lecteur est dans `Rest/Validation/MessageFormReadersTests.cs`. Un test qui construit un corps multipart à la main doit déclarer le content type
  exactement `multipart/form-data` (`IsMultipart` ne lit pas le paramètre `boundary`).
- **Messages selon le type de salon** (M1-REST-03B) : l'état lit `ChannelTraits.Of(channel.Kind).IsMessageable` (jamais un `switch` sur le
  type dans un handler) après `ResolveChannel` et avant tout commit, pour **tous** les appelants (le seed obtient une `InvalidOperationException`).
  Création : catégorie ⇒ `CannotSendInNonTextChannel` (`50008`), forum/media ⇒ `CannotSendInForumChannel` (`40058`) ; liste et bulk-delete ⇒
  `CannotExecuteOnChannelType` (`50024`, hypothèse UR-011) ; `GET`/`PATCH`/`DELETE` d'un message ⇒ `10008` (rien n'y existe, pas de contrôle de plus) ;
  `crosspost` : `10008` → DM `50003` → type ≠ 5 `50024` → déjà `CROSSPOSTED` `40033` (sans `StateChange`). Un salon media n'est pas seedable :
  `discord.State.CreateGuildChannel(StateCaller.Fixture, new CreateGuildChannelInput(guild.Id, ChannelKind.GuildMedia, "gallery"))` dans les tests.
  Une fabrique `DiscordError` ajoute aussi sa paire `(status, code)` à `TryCreateSimple` et à `DiscordErrorTests`.
- **Route à jeton** (M2-02, `POST /interactions/{interaction_id}/{interaction_token}/callback`, dossier `Rest/Routes/Interactions/`) : le validateur rend un record
  détaché (`InteractionCallbackRequest(Input, WithResponse)`) : ID de route par `ReadRouteSnowflake` + query par `ReadQueryBoolean` dans **un** `FormErrors`, puis le lecteur
  partagé avec l'entrée inline (`InteractionCallbackValidators.TryRead`, JSON ou multipart). Le jeton reste une chaîne opaque que **l'état** compare (un jeton étranger = `10062`, jamais un `50035`).
  - **Aucun `StateCaller`, aucun `GuildAccess`** : l'opération d'état de portée jeton (`RespondToInteraction`) n'a pas de `StateCaller` et doit figurer dans `AllowedUnguardedMembers`
    de `RestIsolationTests` (liste blanche **à relire**, justification : le jeton donne la portée). Une route à jeton ne doit jamais appeler `FindInteraction*` depuis `Rest/` : tout passe par l'opération d'état.
  - **Clé de tentative** : passer le `byte[]` du corps (`MemoryMarshal.TryGetArray(request.Body.Content, …)` ⇒ `segment.Array`), c'est le tableau de `RestAttempt.RequestBody` ; l'état le range avec un refus, ce qui
    relie l'entrée du journal à la durée de la règle (`InteractionResult.RejectedCallbacks`).
  - **Refus d'état ⇒ erreur du catalogue** : `InteractionCallbackRefusals.ToError(refusal, outcome.AllowedTypes)` (une seule table, partagée avec l'entrée inline via `StatusOf`) ; `UnknownInteraction()` (404 `10062`),
    `InteractionAlreadyAcknowledged()` (400 `40060`), `InvalidInteractionCallbackType(allowed)` (400 `50035` sur `type`).
  - **Succès à deux formes** : `204` sans `with_response`, `200` + DTO (`InteractionCallbackResponseBody`) avec `with_response=true` ; NetCord écrit `?with_response=True` (casse ignorée par `ReadQueryBoolean`). La spec ne donne un
    `resource` qu'à 4, 7 et 12 : NetCord déréférence `resource` sans garde, donc un test de `with_response` sur 5/6/8/9 envoie la requête à la main (`SendRequestAsync` + `Json(...)`).
  - **Refus écrit par le pipeline, à l'étape 6** (M2-16, amendement 07B § 5) : une tentative que le pipeline refuse **lui-même** (validation structurelle, `RestEffect.Error` ou `RateLimited`) n'atteint pas le handler ; la
    route la fait garder avec son interaction par un **crochet de liaison** : `RouteBinding.Of(key, handler, validator, refusalRecorder)` (`RestRefusalRecorder(request, status, code, at)`, ici `RecordRefusal` d'`InteractionRoutes`,
    qui lit le type avec indulgence par `InteractionCallbackPeek.PeekType(request.Body)` (lecture **indulgente**, multipart compris : `RestMultipart.TryParse(…, lenient: true)` puis la partie `payload_json`, un voisin mal formé est ignoré ; M2-17 y rebranche l'entrée inline) et appelle `State.RecordInteractionCallbackRefusal`). Le pipeline marque l'attente (`RestAttempt.PendingRefusal`) aux trois points de refus
    et l'écrit dans `Record(attempt)`, **après** la lecture unique de l'horloge (`RecordedAt` = l'instant du refus) et **avant** l'ajout au journal, et seulement pour une tentative `Responded` : jamais pour une annulation ni une
    faute, jamais quand le handler a été appelé (l'état écrit alors lui-même ses refus dans `Refuse`) ⇒ jamais deux fois. Un `Delay` n'est pas un refus. Aucun refus pour une interaction inconnue (l'opération rend `false`), aucun
    `StateChange`, aucune lecture par un handler de `Rest/` (l'opération d'écriture est dans la liste blanche de `RestIsolationTests`, la lecture `GetInteractionOutcome` reste interdite). Toute nouvelle route qui veut garder ses
    refus d'avant l'état passe par ce crochet, pas par un template codé en dur dans `RestPipeline`. Jusqu'à M2-17 la liste (`RefusedCallbackAttempt`, `InteractionOutcomeSnapshot.RefusedAttempts`) coexiste avec l'ancienne
    (`Refusals` + `AttemptKey`) que lit encore `InteractionResult.RejectedCallbacks`. Tests : `Rest/Interactions/InteractionCallbackRefusalStateTests.cs`.
  - **Client sans jeton** : `discord.CreateAnonymousRestClient()` (interne, tests seulement ; même handler, même journal et même `RateLimitManager` sans attente que `CreateRestClient`, sans en-tête `Authorization`) pour
    prouver qu'une route à jeton accepte un appelant anonyme (inventaire `Bot | Anonymous`) : à réutiliser pour les routes `/webhooks/{webhook_id}/{webhook_token}…` de M2-03. Ne jamais lire `FakeDiscord._context` par réflexion.
  - **Tests** : par un vrai `Interaction` NetCord en transport `Gateway` (`discord.Interactions.SlashCommand(...).ExecuteAsync(i => i.SendResponseAsync(...))`) ; une erreur REST lève `RestException` chez le handler
    (`Assert.ThrowsAsync` **dans** le handler, puis lire `result.RejectedCallbacks`) ; le délai de 3 s avance un `FakeTimeProvider` (`new FakeDiscordOptions { TimeProvider = clock }`).
- **Type de message** (M1-REST-05B) : la règle « ce type est-il supprimable » vit dans `FakeDiscordState.IsDeletableMessageType` (colonne *Deletable* de `message.mdx:82-120` : seuls 1-5 et 21 sont refusés ; le type 6 d'un pin
  **est supprimable**, le type 24 `true*` est accepté faute de permissions) ; `DeleteMessage` rend `50021` après `10003`/`50001`/`10008` et après `50003`, rien committé. Pour tester, semer un message système par
  `discord.State.CreateMessage(StateCaller.Fixture, new CreateMessageInput(channel, authorId, "", Type: 1))` (le seed public n'a pas de type). La suppression en masse ne l'applique pas (docs muettes).
- Ordre des contrôles d'un message : champs invalides (`50035`) puis message vide (`50006`) à l'étape structurelle ; salon
  (`10003`/`50001`) puis message (`10008`) puis règles d'auteur (`50005`) dans l'état. Un `50006` précède donc `10003` : les
  tests de `404`/`403` envoient un corps valide.
- Une projection qui nomme d'autres entités (auteur, mentions, message cité) reçoit `request.State.FindUser` (membre autorisé
  de la liste blanche de `RestIsolationTests`) ; ce que l'état renvoie est déjà détaché (`MessageSnapshot.ReferencedMessage`).
- Pour une réponse JSON, projeter le résultat dans un DTO interne conforme à la spec Discord et le sérialiser avec `FakeDiscordJsonContext` (source-gen STJ). Le vrai client désérialise la réponse ; réserver les `NetCord.JsonModels` aux API NetCord qui les exigent, comme `Interaction.CreateFromJson`.
- **Réponse qui dépend d'une famille** (salons : texte/annonces, voix/stage, catégorie, forum/media) : un DTO par famille dans
  `Serialization/`, tous inscrits dans `FakeDiscordJsonContext`, et une méthode de rendu unique (`ChannelWire.RenderGuildChannel`)
  qui choisit le DTO d'après les traits du type ; un champ « présent si défini » est un nullable
  `[JsonIgnore(Condition = WhenWritingNull)]` **sur ce champ seulement** (ADR 0006, règle 4). Les rendus de liste d'une route
  (M1-REST-06) passent par un `JsonConverter` fermé (règle 5, `GuildChannelUnion`), pas par un repli sur `object` : voir « Famille Guilds » plus bas.
- Erreurs : `DiscordError.*` (404 `10003 Unknown Channel`, 400 `50035 Invalid Form Body`
  avec arbre `errors`, 403 `50013 Missing Permissions`, 401 `0 401: Unauthorized`…). Ajouter
  le code à `docs/parity/errors.md` s'il est nouveau.
- Visibilité (amendement 04B de l'ADR 0004) : toute opération d'état qui reçoit un ID de guilde
  ou de salon prend `StateCaller.Bot` depuis `Rest/` (jamais `StateCaller.Fixture`, réservé au
  seed et aux commandes de test). Résoudre la guilde ou le salon par `GetGuild(caller, id)` /
  `GetChannel(caller, id)` (contrôle `GuildAccess` : `10004` masquée pour `/guilds/{id}` et
  `preview`, `50001` refusée ailleurs) et traduire tout échec par
  `DiscordError.FromStateFailure(failure)`. Ne jamais appeler `FindGuild`, `FindChannel`,
  `FindMember` ni `FindMessage` depuis `Rest/` (lectures non contrôlées). Tester « guilde
  inconnue » **et** « bot non membre ». Les routes à jeton (interaction, webhook) ne passent pas
  par ce contrôle. Toute nouvelle opération (get/update/delete…) est un **membre de
  `FakeDiscordState`** (fichier partiel `FakeDiscordState.<Domaine>.cs`) qui prend un `StateCaller`
  et résout par `GuildAccess` : aucun helper d'état hors de `FakeDiscordState` n'est appelé depuis
  `Rest/`. Cette règle est vérifiée par `tests/Enx.NetCord.Testing.Tests/Architecture/RestIsolationTests.cs`
  (M1-T-02) : sous `Rest/**`, seul `StateCaller.Bot` est référencé et seuls les membres d'instance de
  `FakeDiscordState` qui prennent un `StateCaller` sont appelés. Toute opération d'état **sans**
  `StateCaller` appelée depuis `Rest/` (ex. futures opérations à jeton de M2) doit être ajoutée
  explicitement à la liste blanche `AllowedUnguardedMembers` de ce test (par le test-engineer), avec
  justification ADR.
- Une opération qui supprime ou ferme une ressource suit Discord, pas le nom de la route : fermer un
  DM (`DELETE /channels/{dm}`) ne détruit rien et ne committe aucun `StateChange` ; une mise à jour
  (`PATCH`) ne committe un `StateChange` que si une valeur change (comme `UpdateUser`).
- **Sous-ressource d'un message** (réactions, M1-REST-04) : l'état de la sous-ressource vit **sur `MessageEntity`** (liste d'entités
  `ReactionEntity`, dans l'ordre de première apparition) et ses opérations sont des membres de `FakeDiscordState.<Domaine>.cs` qui
  résolvent par `TryGetMessage(caller, …)` (salon `10003`/`50001` puis message `10008`). Ce que la réponse d'un message en lit est un
  champ d'init de `MessageSnapshot` ; un champ relatif à l'appelant (`me`) est calculé par `MessageEntity.ToSnapshot(…, viewerId)`
  avec le bot (`_botId`), seule identité REST, jamais dans la couche `Rest/`. Une propriété que Discord omet sans valeur (`reactions`)
  est un DTO nullable `WhenWritingNull` rendu `null` quand la liste est vide (`ReactionWire.ToResponses`).
- **Opération idempotente ou non** : un `PUT` qui crée un fait déjà vrai renvoie succès **sans** `StateChange` (`StateResult<bool>` :
  `true` = nouveau) ; un `DELETE` d'un fait absent n'est pas silencieux quand Discord répond une erreur (réactions : `10014`, hypothèse
  consignée), alors que vider « tout » (aucun emoji nommé) réussit toujours. Un `StateFailureKind` sans corps `50035` propre
  (`UnknownEmoji`, `MaxReactions`) a sa fabrique `DiscordError`, son entrée `FromStateFailure` et son entrée `TryCreateSimple`.
- **Segment de route qui désigne une ressource sans ID** (`emoji_name` : unicode encodé dans l'URL ou `name:id`) : le validateur
  l'analyse avec une aide de domaine (`ReactionEmoji.TryParse`, dans `State/`) **après** les `50035` d'ID et rend l'erreur du catalogue
  (`10014`) à l'étape structurelle ; une table d'emojis unicode n'existe pas, la règle est « un caractère non ASCII, pas de lettre ASCII ni
  de blanc ». Un test qui envoie un segment brut par `SendRequestAsync` passe un littéral interpolé (NetCord l'encode ; `%` et `:` sont
  encodés, donc on ne peut pas simuler un pourcentage mal formé par ce chemin).
- **Pins et typing** (M1-REST-05) : conventions qui se réutilisent pour une sous-ressource à horodatage ou un fait sans état.
  - **Horodatage que NetCord repagine** : `GET …/messages/pins` est paginé par NetCord avec `before` écrit à la **seconde** (`ToString("s")`, sans offset ⇒
    lu en UTC par `DateTimeStyles.AssumeUniversal`). `pinned_at` est donc coupé à la seconde et strictement croissant par salon (`NextPinTime` : une seconde de plus
    que `ChannelEntity.LastPinTimestamp` si l'horloge n'a pas avancé) ; sinon deux pins de la même seconde (toujours le cas avec l'horloge virtuelle figée) seraient perdus à la
    page suivante. Tout autre curseur horodaté NetCord doit être vérifié dans `RestClient.*.cs` (format de `AppendQueryParameter`) avant de choisir la précision.
  - **Message système créé par une opération** (pin ⇒ type 6, `message_reference` vers le message épinglé, contenu vide, auteur = l'appelant) : construit **dans** l'opération d'état, sous le
    même verrou, sans passer par `CreateMessage` (qui ajouterait mentions et type 19 de réponse) ; il compte dans `last_message_id`. Faits dans l'ordre : `MessageEdited`, `ChannelPinsUpdated`, `MessageCreated`.
  - **Opération sans mutation qui publie un fait** (`TriggerTyping` ⇒ `TypingStarted`) : permise sans changement structurel de l'état (`NextChangeNumber()` + `Publish`) ; ne rien stocker si Discord n'expose rien à relire.
  - **Idempotence** : `PUT` d'un fait déjà vrai et `DELETE` d'un fait déjà faux rendent `204` sans fait publié (`StateResult<bool>` `false`) ; la limite (`30003`) se contrôle **après** l'idempotence.
  - Un salon sans chat (catégorie, forum, media) : les routes qui **listent** ou **déclenchent** (`GET …/pins`, `POST …/typing`) rendent `50024` ; celles qui visent **un message** (`PUT`/`DELETE …/pins/{message_id}`) rendent `10008`.
  - **Nom NetCord** : `RestMessage.IsPinned` (pas `Pinned`) ; `GetChannelPinsAsync` prend `paginationProperties` (`BatchSize`) et, comme les autres lecteurs paginés, `cancellationToken: Ct` doit être nommé (xUnit1051). Pour semer un message déjà épinglé (M1-REST-05C, amendement 05C de l'ADR 0004) :
    `channel.Message("x", author, options: new() { Pinned = true })` sur `SeededTextChannel`/`SeededVoiceChannel`/`SeededDMChannel` (helper de tests `PinsTestSupport.Pinned`) ; un DM : `discord.Seed.DMChannel(userId)`.
    Le message naît épinglé : pas de message système type 6, `pinned_at` suit `NextPinTime`, la limite de 250 lève `InvalidOperationException` (`SeedGuard.Describe` pour `MaxPins`), et l'état publie `MessageCreated` **puis** `ChannelPinsUpdated`
    (tout message créé avec `Pinned: true` change `last_pin_timestamp`, donc publie le fait). Un test d'état qui compte les faits d'un message créé épinglé en attend deux.
    Un nouveau réglage de message seedé va dans `SeededMessageOptions`, pas dans un paramètre de plus de `Message(...)`.
  - **Un champ de salon alimenté par une autre famille** (`last_pin_timestamp`) : `ChannelEntity` → `ChannelSnapshot` (propriété `init`) → `ChannelWire.ToText/ToVoice` et `UserWire.ToDmChannel` ; NetCord ne l'expose pas sur ses types de salon REST, le lire par `GetRawAsync`.
- En-têtes rate limit (`X-RateLimit-Limit/Remaining/Reset/Reset-After/Bucket`) via le
  middleware commun ; ne pas les écrire dans le handler.
- `204 No Content` quand Discord le fait (DELETE, PUT réaction…).

## 4. Tests (`tests/Enx.NetCord.Testing.Tests/Rest/<Domaine>/`)

```csharp
[Fact, Parity("POST /channels/{channel_id}/messages")]
public async Task SendMessageAsync_ValidContent_CreatesMessageAndDispatchesMessageCreate()
{
    await using var discord = FakeDiscord.Create();
    var channel = discord.Seed.Guild("Test").TextChannel("general");
    var rest = discord.CreateRestClient();          // vrai NetCord.Rest.RestClient

    var message = await rest.SendMessageAsync(channel.Id, new() { Content = "hi" });

    Assert.Equal("hi", message.Content);
    Assert.Equal("hi", (await rest.GetMessageAsync(channel.Id, message.Id)).Content);
    discord.Gateway.Dispatched.Should().Contain("MESSAGE_CREATE"); // API d'assertion du fake
}
```

Pour affirmer qu'une requête a (ou n'a pas) été tentée, utiliser les assertions de l'ADR 0012 sur
le journal plutôt que du LINQ sur `Recorded.Requests` : `discord.Recorded.ShouldHaveRequestedOnce($"POST /channels/{channel.Id}/messages")`
(aussi `ShouldHaveRequested`, `ShouldNotHaveRequested`, et sur une suite : `Requests.Skip(n).Should…`).
Le motif est la clé `METHOD /template` où un paramètre peut être une valeur **décodée** ; interpoler
l'`Id` (jamais la poignée du seed). Un motif inconnu lève `ArgumentException`. Elles comptent des
tentatives, erreurs comprises. Pour émettre une requête de test avec une route qu'aucun
endpoint n'implémente encore, `RestClient.SendRequestAsync(method, content, $"/channels/{id}/…")` prend un
`FormattableString` (les arguments sont encodés par NetCord) : écrire un littéral interpolé, pas une variable `string`.
Si la spec change (`/parity/sync`), régénérer l'inventaire : la liste `RouteInventory.SnowflakeParameters`
(paramètres typés `SnowflakeType`) en fait partie.

Pièges de test : (1) `array.Reverse()` se lie à `MemoryExtensions.Reverse` (C# 14) et ne renvoie rien : utiliser
`OrderDescending()` / `AsEnumerable().Reverse()` ; (2) `ImmutableArray` dans `Assert.Equal` : `.AsEnumerable()` ; (3) l'horloge par
défaut est figée (`VirtualTimeProvider.DefaultNow`) : pour un message « ancien » (bulk-delete), semer avec un ID explicite
`IdAt(instant)` ; un ID **inventé** comme `424242` est déjà vieux de plus de 14 jours (snowflake de 2015), prendre `IdAt(now, n)` ;
(4) `NetCord.DeleteMessagesAsync` n'appelle `bulk-delete` que pour 2 IDs ou plus, un seul passe par `DELETE …/{message_id}` ;
(5) ne pas écrire de route avec `string` pour `SendRequestAsync` : un littéral interpolé, ou un paramètre `FormattableString` ;
(6) le bot est créé avec le fake : son ID est le plus petit, donc il passe **en premier** dans un listing trié par ID (réactions) ;
(7) une réaction posée par un autre utilisateur se sème avec `channel.Reaction(messageId, "👍", userId, burst: false)`
(`SeededTextChannel`), pas par un faux `PUT`.

Minimum : nominal, relecture d'état, `Unknown *` 404, validation 50035, (401 si token
invalide modélisé), event Gateway émis (ou non). Les API exactes (`Seed`, `CreateRestClient`,
assertions) sont celles fixées par les ADR — adapter l'exemple.

### Scénario de conformité (obligatoire, en plus des tests ci-dessus)

Tout handler enregistré exige **au moins un** test non ignoré `[Parity("METHOD /path")]`
(clé exacte) dans `tests/Enx.NetCord.Testing.Conformance/Rest/` (`Conformance/Interactions/`
pour les routes d'interactions et de webhooks) : il appelle la route par le vrai `RestClient`
et **se termine par `ContractAssert.Conforms(discord, "METHOD /path")`**. Sans lui, la garde
`ConformanceTests_EveryImplementedOperation_HasAScenarioTaggedWithItsKey` fait échouer
`dotnet test` ; pas de liste d'exemptions. L'extrait OpenAPI couvre toutes les opérations :
ajouter un handler ne demande jamais de régénérer le contrat. Style de
`Rest/ChannelsConformanceTests.cs` (classe `[Trait("Category", "Conformance")]`,
`Ct => TestContext.Current.CancellationToken`) :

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

`Conforms` valide **toutes** les tentatives du journal (erreurs comprises) et exige que la
route ait été atteinte : un cas d'erreur principal (`Unknown *`, `[Parity("10003")]`) se
termine aussi par `Conforms`. Un test de conformité n'appelle jamais `Assert.Skip()`. Un écart
de schéma est un bug du fake (corriger `src/` ; un test `Skip` ne compte pas pour la garde).
Détail et régénération du contrat : `dotnet-test-conventions` § Conformité.

## 5. Parité

Dans `docs/parity/rest.md`, ligne `POST` `/channels/{channel_id}/messages` : `Fake` ✅ ou 🟡
(+ Note : ce qui manque, ex. « attachments multipart non gérés »), `Tests` ✅. Recalculer
les compteurs d'en-tête.

Check-list de fin : build sans warning, tests verts, **scénario de conformité `[Parity]` +
`ContractAssert.Conforms` ajouté** (§4), parité à jour, skill mise à jour si convention nouvelle.
