# État — conception interne

> Domaine : `src/Enx.NetCord.Testing/State/**` et `Seed/**`. Fichier partagé par les trois
> implementers ([règles](README.md) : deux tâches parallèles qui le touchent sont sérialisées).
>
> **Périmètre actuel : les salons de guilde** ([ADR 0013](../adr/0013-channel-hierarchy-and-types.md)).
> Le reste de l'état (verrou, `StateChange`, `GuildAccess`, `StateCaller`, Snowflakes, horloge,
> messages, interactions, salons privés) rejoint ce fichier avec DOC-04, depuis les ADR 0003, 0004,
> 0007 et 0014. Les réponses REST des refus décrits ici (statut, code, message) sont dans
> [`rest-validation.md`](rest-validation.md).

## Salons : types, familles, traits

Une seule entité (`ChannelEntity`, `State/Entities.cs`) et un seul instantané (`ChannelSnapshot`,
`State/Snapshots.cs`) pour tous les salons. `ChannelKind` prend les valeurs du type Discord.

| `ChannelKind` | Type | Dans l'état |
| --- | --- | --- |
| `GuildText` | 0 | oui |
| `Dm` | 1 | oui (ADR 0014) |
| `GuildVoice` | 2 | oui |
| `GroupDm` | 3 | oui (ADR 0014) |
| `GuildCategory` | 4 | oui |
| `GuildAnnouncement` | 5 | oui |
| `GuildStageVoice` | 13 | oui |
| `GuildForum` | 15 | oui, sans tags |
| `GuildMedia` | 16 | oui, sans tags ; créé par REST seulement, pas par le seed |
| — | 10, 11, 12 (threads) | à implémenter (M4-REST-01) : une ligne de traits et un bloc `Thread` |
| — | 14 (annuaire), 6, 21 | non modélisés |

`ChannelTraits.Of(kind)` est la source unique de « ce qui s'applique à un type », pour l'état, le
fil et le seed. Un type non modélisé lève `ArgumentOutOfRangeException`.

| Type | `Family` | `SortGroup` | `CanHaveParent` | `IsMessageable` | `TopicMaxLength` | `HasNsfw` | `HasSlowmode` | `BitrateMax` | `UserLimitMax` |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| texte (0) | `Text` | `Textual` | oui | oui | 1024 | oui | oui | — | — |
| annonces (5) | `Text` | `Textual` | oui | oui | 1024 | oui | non | — | — |
| voix (2) | `Voice` | `Voice` | oui | oui | — | oui | oui | 96000 | 99 |
| stage (13) | `Voice` | `Voice` | oui | oui | — | oui | oui | 64000 | 10000 |
| catégorie (4) | `Category` | `Category` | non | non | — | non | non | — | — |
| forum (15), media (16) | `Forum` | `Textual` | oui | non | 4096 | oui | oui | — | — |
| DM (1), group DM (3) | `Private` | `None` | non | oui | — | non | non | — | — |

- `HasThreadDefaults` (`default_auto_archive_duration`, `default_thread_rate_limit_per_user`) :
  familles `Text` et `Forum`, annonces comprises.
- `ChannelTraits.DefaultBitrate` vaut 64000. Les paliers de boost ne sont pas modélisés : le
  plafond vocal est celui d'une guilde sans boost.
- Les groupes de tri viennent du comportement des clients, pas des docs (hypothèse, lot B).

## Champs et blocs

Les champs communs sont à plat ; les champs d'une famille vivent dans un bloc présent si et
seulement si le type en relève : `Voice` (`VoiceSettings`) pour la famille voix, `Forum`
(`ForumSettings`) pour la famille forum, `Group` (`GroupDmSettings`) pour un group DM.

| Champ d'état | Familles | Défaut à la création | Bornes |
| --- | --- | --- | --- |
| `Name` | toutes | — | 1 à 100 points de code pour un salon de guilde |
| `Position` | guilde | suivant du groupe de tri (plus bas) | ≥ 0 |
| `ParentId` | guilde ; toujours `null` pour une catégorie | `null` | — |
| `Flags` | toutes | `0` ; jamais écrit pour l'instant | — |
| `Topic` | texte, forum | `null` | 1024 ; 4096 en forum |
| `Nsfw` | texte, voix, forum | `false` | — |
| `RateLimitPerUser` | texte (type 0 seulement), voix, forum | `0` | 0 à 21600 |
| `LastMessageId`, `LastPinTimestamp` | salons à messages | `null` | — |
| `DefaultAutoArchiveDuration` | texte, forum | non défini | 60, 1440, 4320, 10080 |
| `DefaultThreadRateLimitPerUser` | texte, forum | `0` | 0 à 21600 |
| `Voice.Bitrate` | voix | 64000 | 8000 à 96000 ; 64000 au plus en stage |
| `Voice.UserLimit` | voix | `0` | 0 à 99 ; 0 à 10000 en stage |
| `Voice.RtcRegion`, `Voice.VideoQualityMode` | voix | `null`, non défini | — ; 1 ou 2 |
| `Forum.DefaultSortOrder`, `Forum.DefaultForumLayout` | forum (layout : type 15) | `null`, `0` | 0 à 1 ; 0 à 2 |

- Un réglage sans objet pour le type n'est **pas stocké** : `CreateGuildChannel` l'écarte,
  `UpdateChannel` l'ignore (le validateur REST l'a validé avec le schéma commun).
- Reportés à M4-REST-01 : `available_tags`, `default_reaction_emoji`, `default_tag_setting` et
  `flags` sont validés par REST puis ignorés. `permission_overwrites` et `lock_permissions`
  attendent M4-REST-05.
- `ChannelEntity.Kind` ne change que par la conversion texte ↔ annonces, qui reste dans la famille
  texte : aucun bloc n'apparaît ni ne disparaît.

Entrées (`State/Inputs.cs`) : `CreateGuildChannelInput` (`Position` nul = position par défaut) et
`UpdateChannelInput`, où `null` veut dire « inchangé », sauf pour les champs à trois états, qui ne
s'appliquent que si leur indicateur est levé : `ChangeTopic`, `ChangeParent` (`ParentId` nul =
sortir de la catégorie), `ChangeRtcRegion`, `ChangeDefaultSortOrder`, `ChangeIcon` (group DM).

## Opérations

Toutes prennent un `StateCaller`, résolvent la guilde ou le salon par `GuildAccess` sous le verrou,
vérifient **tout avant la première écriture** et rendent un `StateResult` : une valeur détachée ou
un seul `StateFailure`, le premier dans l'ordre indiqué.

### `CreateGuildChannel(caller, input)` — `FakeDiscordState.Channels.cs`

Seule opération qui crée un salon de guilde ; le seed (`SeedChannels.Create`) et
`POST /guilds/{guild_id}/channels` l'appellent. Ordre des refus :

1. guilde : `UnknownGuild`, `MissingAccess` (profil `Denied`) ;
2. 500 salons (`MaxChannelsPerGuild`) : `MaxGuildChannels` ;
3. type qui n'est pas un salon de guilde modélisé (valeur hors de `ChannelKind`, ou famille
   `Private`) : `CannotExecuteOnChannelType` ;
4. parent, par `CheckParent` (invariants plus bas) ;
5. nom hors de 1 à 100 points de code : `InvalidChannelName` ;
6. `topic` plus long que `TopicMaxLength` du type : `InvalidChannelTopic` ;
7. famille voix : `ChannelBitrateTooHigh`, puis `InvalidChannelUserLimit` (avec `Limit`).

Puis l'ID est alloué (ou l'ID explicite retenu), le salon ajouté, et un `ChannelCreated` publié.
Un refus n'alloue aucun ID.

### `UpdateChannel(caller, input)`

Salon de guilde, ordre des refus :

1. salon : `UnknownChannel`, `MissingAccess` ;
2. `type` présent et différent du type courant :
   - `ChannelTraits.ConvertibleTo(kind)` vide : `ChannelTypeNotChangeable` ;
   - sinon, cible hors des conversions permises à l'appelant (`AllowedConversions`) :
     `InvalidChannelType`, avec `Choices` = `ChannelTraits.TypeChoicesOf(kind, allowed)` ;
3. parent, si `ChangeParent` et que la valeur diffère du parent courant : `CheckParent` avec le
   type **après** conversion ;
4. nom : `InvalidChannelName` ;
5. `topic` : `InvalidChannelTopic` ;
6. famille voix : `ChannelBitrateTooHigh`, puis `InvalidChannelUserLimit`.

La conversion s'applique d'abord : les autres champs sont jugés et écrits contre le nouveau type.
Passer à un type sans slowmode remet `RateLimitPerUser` à `0`. Un seul `ChannelUpdated` est publié,
et seulement si une valeur a changé. Envoyer le type courant, le parent courant ou `null` à un
salon sans parent ne change rien et ne publie rien.

Un DM est rendu tel quel. Un group DM ne prend que `name` (vide = effacé) et `icon` (ADR 0014).

### Conversion de type : deux lectures

- **Par type** : `ChannelTraits.ConvertibleTo(kind)`, texte ↔ annonces et rien d'autre. Elle dit
  quel salon se convertit et lequel ne se convertit jamais.
- **Par guilde** : `FakeDiscordState.CanBecome(caller, guild, target)`, le seul endroit où la
  conversion dépend de la guilde. Vrai pour `StateCaller.Fixture` ; pour `StateCaller.Bot`, faux si
  la cible est `GuildAnnouncement` et que `HasNewsFeature(guild)` est faux. `HasNewsFeature` rend
  `false` pour toute guilde : les `features` ne sont pas modélisées (décision : amendement 05C de
  l'ADR 0005, § 5 ; UR-065).

Conséquence : par REST, seule la conversion annonces → texte aboutit ; la conversion texte →
annonces de l'état reste couverte par les tests d'état en `Fixture`. C'est un contrôle de
l'appelant, pas un invariant : le seed crée un salon d'annonces dans toute guilde, et la création
d'un type 5 par REST reste permise.

À implémenter (M4-REST-10, après l'ADR `M4-ADR-10`) : `HasNewsFeature` lit les `features` de la
guilde ; la création des types 5 et 13 par le bot est contrôlée de la même façon. Ne pas ajouter
de test de `NEWS` ailleurs, ni de champ `Features` à `GuildEntity`, avant cette tâche.

### `DeleteChannel(caller, channelId)`

- Salon de guilde : `RemoveChannelUnderLock` (seule fonction qui retire un salon de l'état, avec
  ses messages des deux dictionnaires, sans fait par message), puis `ChannelDeleted` portant le
  salon tel qu'il était.
- Catégorie : dans le même commit, chaque enfant, par ID croissant, perd son parent et publie un
  `ChannelUpdated` qui le porte après la mutation ; puis le `ChannelDeleted` de la catégorie. Les
  enfants gardent position et messages.
- Si un réglage de la guilde désignait le salon (`AfkChannelId`, `SystemChannelId`…), la référence
  est effacée dans le même commit et un `GuildUpdated` suit le `ChannelDeleted` (hypothèse).
- DM 1:1 : rien n'est écrit, le salon est rendu tel quel. Group DM : ADR 0014.

### `UpdateChannelPositions(caller, guildId, placements)` — `FakeDiscordState.Guilds.cs`

Le lot de `PATCH /guilds/{guild_id}/channels` : vérifié en entier, puis appliqué en un commit, dans
l'ordre du tableau. Ordre des refus :

1. guilde : `UnknownGuild`, `MissingAccess` ;
2. un ID qui n'est pas un salon de cette guilde : `UnknownChannel` ;
3. plus d'un salon dont le `parent_id` diffère du parent courant : `TooManyParentChanges` ;
4. invariants de parent du salon qui se déplace ; le refus porte `Index`, l'indice de l'entrée.

Un `ChannelUpdated` par salon dont la position ou le parent diffère réellement après le lot, dans
l'ordre de première apparition ; un salon cité deux fois reçoit ses entrées dans l'ordre et un
seul fait. La valeur rendue est le nombre de salons changés.

### `ListGuildChannels(caller, guildId)` — `FakeDiscordState.cs`

Par ID croissant, pas par position (hypothèse, lot B). `GUILD_CREATE.channels` suit le même ordre.

## Invariants

Tenus pour tout appelant, seed compris.

- **Parent** (`CheckParent`), vérifiés dans cet ordre :
  1. le parent existe et appartient à la même guilde : `InvalidChannelParent` ;
  2. le parent est une catégorie : `ChannelParentNotCategory` ;
  3. le salon n'est pas une catégorie (`CanHaveParent`) : `ChannelCannotHaveParent` ;
  4. la catégorie a moins de 50 enfants (`MaxChannelsPerCategory`) : `ChannelParentFull`.

  Un parent d'une guilde dont le bot n'est pas membre est déjà refusé par le premier : aucune
  règle de visibilité ne s'ajoute.
- **Nom** d'un salon de guilde : 1 à 100 points de code (`IsValidChannelName`). Par REST, le
  validateur l'a déjà refusé ; l'état le garde pour le seed.
- **500 salons** par guilde, threads exclus.
- **Blocs** : `Voice` non nul exactement pour la famille voix, `Forum` exactement pour la famille
  forum.

## `position`

- Une valeur stockée, propre au salon, non unique. Aucune opération ne renumérote un autre salon :
  ni la création, ni le déplacement, ni la suppression (hypothèse, lot B).
- Défaut à la création (`DefaultPosition`) : `1 + max(position)` parmi les salons de la guilde du
  **même groupe de tri**, toutes catégories confondues ; `0` s'il n'y en a pas.
- Un déplacement (`parent_id`) ne change que `ParentId`.

## `StateFailure`

`StateFailure(Kind, ResourceId, Limit, Field, Index, Choices)` (`State/StateResult.cs`). Le refus
reste unique ; les champs facultatifs ne servent qu'au message de la réponse :

| Champ | Renseigné par | Sert à |
| --- | --- | --- |
| `Limit` | `InvalidChannelUserLimit` (99 en voix, 10000 en stage) | la borne citée par le message |
| `Field` | `InvalidGuildChannelReference` | le champ de la réponse |
| `Index` | un refus de parent de `UpdateChannelPositions` | le chemin `N.parent_id` |
| `Choices` | `InvalidChannelType` | la liste de `BASE_TYPE_CHOICES`, croissante |

## Faits publiés

Aucun type de fait propre aux salons au-delà de `ChannelCreated`, `ChannelUpdated` et
`ChannelDeleted`, qui portent le `ChannelSnapshot`.

| Mutation | Faits, dans l'ordre |
| --- | --- |
| création (seed ou `POST`) | `ChannelCreated` |
| `UpdateChannel` | `ChannelUpdated` si une valeur change |
| `UpdateChannelPositions` | un `ChannelUpdated` par salon changé |
| suppression d'un salon | `ChannelDeleted` (puis `GuildUpdated` si un réglage le désignait) |
| suppression d'une catégorie | `ChannelUpdated` par enfant (ID croissant), puis `ChannelDeleted` |
| message créé dans le salon | `MessageCreated` seul : pas de `ChannelUpdated` pour `LastMessageId` |

- Après une conversion, le `ChannelUpdated` porte le nouveau type : c'est lui que rend le
  `CHANNEL_UPDATE`.
- Modifier une catégorie ne change rien chez ses enfants (`channel.mdx` n'annonce un
  `CHANNEL_UPDATE` que pour un enfant qui change) : aucun fait pour eux avant M4-REST-05.

Leur traduction en dispatchs : ADR 0013, § 7, et `gateway.md` (à créer, DOC-04).

## Lectures de portée

`ResolveChannelScope(caller, channelId)` et `ResolveGuildScope(caller, guildId, profile)`
(`State/RouteScopes.cs`) : lectures sous le verrou, par `GuildAccess`, qui n'écrivent ni ne
publient rien. Elles rendent `ChannelScope(ChannelId, Schema)` ou l'ID de la guilde. Usage :
[`rest-pipeline.md`](rest-pipeline.md), « Portée ».

## Seed des salons

API publique : ADR 0013, § 6. `SeedChannels.Create` (`Seed/SeedChannels.cs`) sert toutes les
poignées (`SeededGuild`, `SeededCategory`) :

1. `name` nul : `ArgumentNullException` ; hors de 1 à 100 points de code :
   `ArgumentOutOfRangeException` ;
2. ID explicite nul : `ArgumentOutOfRangeException` (`SeedGuard.ValidateId`) ;
3. options, d'après les traits du type : `Topic` sur un type sans topic, `Nsfw` vrai sur un type
   sans `nsfw`, `Slowmode` non nul sur un type sans slowmode : `ArgumentException` ; `Topic` trop
   long, `Slowmode` hors de 0 à 21600, `Position` négative : `ArgumentOutOfRangeException` ;
4. `CreateGuildChannel(StateCaller.Fixture, …)` ; un refus d'état devient
   `InvalidOperationException` (`SeedGuard.Unwrap`) : guilde ou catégorie disparue, catégorie ou
   guilde pleine, ID déjà attribué.

Les réglages vocaux ne sont pas dans le seed : valeurs par défaut, modifiables par REST.

## Écarts entre le code et l'ADR 0013

Aucun ne change une décision.

- `ChannelSnapshot` porte aussi `LastPinTimestamp` (pins) et `Group` (ADR 0014).
- La suppression d'un salon efface les réglages de guilde qui le désignaient et publie un
  `GuildUpdated` ; l'ADR ne le décrit pas.
- `default_auto_archive_duration` et `default_thread_rate_limit_per_user` sont acceptés à la
  création comme à la modification.

## Tests

`tests/Enx.NetCord.Testing.Tests/State/` : `ChannelStateTests`, `ChannelUpdateStateTests`
(conversion en `Fixture` et en `Bot`, parent, bornes), `GuildStateTests`,
`PrivateChannelStateTests` ; `Facade/SeedChannelTests` pour le seed.
