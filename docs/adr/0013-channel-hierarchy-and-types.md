# 0013 — Hiérarchie et types de salons dans l'état

- **Statut** : Acceptée
- **Date** : 2026-11-28
- **Auteur** : agent `architect`
- **Tâches liées** : M1-ADR-13, M1-REST-02, M1-REST-02B, M1-REST-02D, M1-REST-03, M1-REST-06,
  M3-02, M3-03, M4-REST-01, M4-REST-05 ; proposées : M1-REST-02B1, M1-REST-02B2, M1-REST-03B,
  M4-REST-10, PAR-REST-02

> Cette ADR porte la décision. Modèle interne, opérations d'état et invariants tels que livrés :
> [`docs/technical/state.md`](../technical/state.md) ; codes, messages et statut de chaque
> hypothèse : [`docs/technical/rest-validation.md`](../technical/rest-validation.md) ; DTO par
> famille : [`docs/technical/rest-pipeline.md`](../technical/rest-pipeline.md)
> ([ADR 0016](0016-documentation-governance.md)).

## Contexte

M1-REST-02 a livré `GET`/`PATCH`/`DELETE /channels/{channel_id}` pour deux sortes de salons :
texte de guilde et DM, avec une entité à plat, une position égale au nombre de salons de la guilde
et un `PATCH` qui refuse tout parent et tout changement de type. Catégories, salons vocaux,
annonces, forums, positions (M1-REST-06) et threads (M4-REST-01) ont besoin d'un modèle commun
avant d'être codés.

Sources épinglées : `discord-api-docs` @ `62ab2d50`, `discord-api-spec` @ `65423001`,
`netcord` @ `bb5f4e13`, `fauxcord` @ `70563d51`.

**Ce que Discord documente** (`resources/channel.mdx`, `resources/guild.mdx`).

- Types 0 à 5, 10 à 16, et **un seul schéma** pour tous les salons de guilde ; les champs propres
  à un type sont donnés par les tableaux de `Modify Channel` et de `Create Guild Channel`.
- `topic` : 1024, ou 4096 pour forum et media. `parent_id` : une catégorie, de 50 salons au plus.
- Supprimer une catégorie ne supprime pas ses enfants : leur `parent_id` est retiré, avec un
  `CHANNEL_UPDATE` chacun.
- `position` : les ex æquo se départagent par ID. Dans `PATCH /guilds/{guild_id}/channels`, au plus
  une entrée peut changer `parent_id`, sinon 400 `40009`.
- Changement de type : seulement texte ↔ annonces, dans une guilde qui a `NEWS`.
- Le listing d'une guilde exclut les threads ; aucun ordre n'est documenté.
- **Aucun** code JSON documenté ne décrit un parent invalide ni une catégorie pleine : ce sont des
  `50035`, aux codes de champ non documentés.

**Contradiction spec ↔ docs.** Le type 16 figure dans les docs et dans NetCord, pas dans la spec.

**Ce que NetCord expose.** Un `JsonChannel` unique, tout en nullable ; les salons vocaux et stage
y sont des salons à messages. **NetCord n'envoie jamais `null`** dans ses options de salon : un bot
NetCord ne peut ni sortir un salon de sa catégorie, ni envoyer `topic: null`. Le fake accepte
quand même ces requêtes : la référence est Discord.

**fauxcord n'est pas une référence ici** : `parent_id` y est une colonne sans règle. Les groupes
de tri et l'absence de renumérotation viennent des bibliothèques clientes (discord.js).

## Options

### Option A — Entité à plat, tous les champs facultatifs

Prolonger l'entité : `ParentId`, `Bitrate`, `UserLimit`, tags… en nullable, comme `JsonChannel`.
Rien à restructurer. Mais rien ne dit quels champs valent pour quel type : chaque handler, chaque
projection JSON et le seed refont le tri à la main.

### Option B — Une classe d'entité par type

Comme la hiérarchie publique de NetCord. Le compilateur garantit les champs. En contrepartie, une
conversion texte ↔ annonces remplace l'objet sous le même ID, et la résolution, les projections et
les faits deviennent polymorphes, ce que l'[ADR 0003](0003-state-model-and-concurrency.md) écarte.

### Option C — Entité unique, blocs par famille, table de traits

Une entité, un instantané. Les champs communs restent à plat ; les champs d'une **famille** vivent
dans un bloc présent si et seulement si le type en relève (`Voice`, `Forum`, plus tard `Thread`).
Une table statique dit, par type, ce qui s'applique.

## Décision

**Option C.** Elle garde un seul type à résoudre, à projeter et à transporter dans les faits,
suit la forme du schéma Discord, et concentre le savoir « quel champ pour quel type » en un
endroit que l'état, le fil et le seed consultent.

### 1. Types et modèle d'état

| Type | Nom Discord | Modélisé | Famille | Groupe de tri | Parent | Messages |
| --- | --- | --- | --- | --- | --- | --- |
| 0 | `GUILD_TEXT` | oui | texte | textuel | oui | oui |
| 5 | `GUILD_ANNOUNCEMENT` | oui | texte | textuel | oui | oui |
| 2 | `GUILD_VOICE` | oui | voix | vocal | oui | oui |
| 13 | `GUILD_STAGE_VOICE` | oui | voix | vocal | oui | oui |
| 4 | `GUILD_CATEGORY` | oui | catégorie | catégorie | non | non (`50008`) |
| 15 | `GUILD_FORUM` | oui, sans tags | forum | textuel | oui | non (`40058`) |
| 16 | `GUILD_MEDIA` | oui, sans tags | forum | textuel | oui | non (`40058`) |
| 10, 11, 12 | threads | M4-REST-01 | — | — | salon d'origine | oui |
| 3 | `GROUP_DM` | [ADR 0014](0014-private-channels-dm-and-group-dm.md) | privée, comme le DM | — | non | oui |
| 14 | `GUILD_DIRECTORY` | non | — | — | — | — |

- **Type 16 retenu** malgré son absence de la spec : les docs le décrivent, NetCord le type, et il
  a la forme d'un forum.
- **Type 14 écarté** : il n'existe que dans un hub étudiant, qu'un bot ne crée pas. Le demander
  est refusé (§ 5).
- **Un champ hors de sa famille** (un `bitrate` sur un salon texte) est validé avec le schéma
  commun, puis ignoré par l'état.
- **Reportés** : tags de forum, `default_reaction_emoji` et `REQUIRE_TAG` (M4-REST-01) ;
  `permission_overwrites` et `lock_permissions` (M4-REST-05). D'ici là ils sont validés, puis
  ignorés. Les paliers de boost ne sont pas modélisés.
- **Bornes qui dépendent du type** (`topic` à 1024, plafonds vocaux) : jugées par l'opération
  d'état, sous le verrou, avant toute écriture ; un seul refus est rendu.
- **Une seule opération crée un salon de guilde**, appelée par le seed et par `POST` : les
  invariants des § 2 et § 4 tiennent en un endroit. Les faits ne changent pas de type.
- **Fil** ([ADR 0006](0006-wire-serialization.md)) : une variante de DTO par famille, car la
  présence d'un champ dépend de la famille et non de sa valeur.

> **[Amendement 05C de l'ADR 0005](0005-rest-routing-and-pipeline.md#amendement-05c--résolution-avant-validation-validation-en-deux-phases)
> (proposé).** Le salon est résolu avant la validation, qui connaît sa nature : le nom vide d'un
> salon de guilde est refusé avec les erreurs de forme ; les autres refus restent dans l'opération
> d'état, un à la fois.

### 2. `parent_id`

Quatre invariants, tenus par l'état **pour tout appelant**, seed compris : l'état ne doit pas
prendre une forme que Discord ne peut pas avoir. Ils sont vérifiés dans cet ordre, et le premier
qui échoue donne le refus (un `50035` sur `parent_id`).

1. Le parent existe et appartient à la même guilde.
2. Le parent est une catégorie (type 4).
3. Une catégorie n'a pas de parent.
4. Une catégorie a au plus 50 enfants.

- **Trois états sur le fil** : clé absente = inchangé ; `null` = sortir de la catégorie ; ID =
  déplacer. Envoyer le parent courant ne change rien et ne publie rien.
- **Un déplacement ne change que le parent** : ni la position, ni les permissions avant M4-REST-05.
- `parent_id: null` n'est pas atteignable par NetCord : l'opération d'état est testée directement,
  et le test de route construit la requête à la main.

### 3. Suppression d'une catégorie

`DELETE /channels/{channel_id}` sur une catégorie fait **un** commit :

1. chaque enfant, par ID croissant, perd son parent et produit un `ChannelUpdated` qui porte
   l'enfant après la mutation ;
2. la catégorie est retirée et produit un `ChannelDeleted` qui la porte telle qu'elle était.

Aucun lecteur ne voit un enfant pointer vers une catégorie absente. Les enfants gardent position,
messages et permissions. Les enfants d'abord : c'est le seul ordre où le cache d'un client ne
contient jamais un salon dont le `parent_id` désigne une catégorie disparue.

Pour les autres types, le salon part avec ses messages, sans fait par message. Les threads d'un
salon supprimé relèvent de M4-REST-01 ; les salons qu'une guilde Community interdit de supprimer
(`50074`) ne sont pas modélisés.

### 4. `position`

- **Une valeur stockée, pas un rang.** Entier ≥ 0, propre au salon, non unique ; les ex æquo se
  départagent par ID. Le fake **ne renumérote jamais un autre salon**.
- **Défaut à la création** : `1 + max(position)` parmi les salons de la guilde du **même groupe de
  tri**, toutes catégories confondues ; `0` s'il n'y en a pas. *Rejeté :* le nombre de salons de
  la guilde, qui numérote ensemble des groupes que Discord numérote à part et crée des ex æquo
  après une suppression.
- **`PATCH /guilds/{guild_id}/channels`** : le tableau est validé en entier, puis appliqué en un
  commit. Plus d'une entrée dont le `parent_id` diffère du parent courant : 400 `40009`. ID
  inconnu ou d'une autre guilde : 404 `10003`, rien n'est écrit. Un `ChannelUpdated` par salon
  réellement changé, dans l'ordre du tableau. Réponse 204.
- **Ordre de `GET /guilds/{guild_id}/channels`** : ID croissant, sans les threads. Le fake ne trie
  pas par position : aucun ordre n'est documenté, l'ID est le seul départage que la doc nomme, et
  les bibliothèques clientes re-trient. `GUILD_CREATE.channels` suit le même ordre.

### 5. Changement de type

| `type` demandé | Résultat |
| --- | --- |
| absent, `null`, ou le type courant | inchangé |
| 0 → 5, 5 → 0 | accepté |
| tout autre couple, et tout type 14 | refusé |

- La conversion garde ID, nom, parent, position, `topic`, `nsfw` et messages. 0 → 5 remet le
  slowmode à `0`, les annonces n'en ayant pas.
- Elle s'applique **avant** les autres champs du même `PATCH`, validés contre le nouveau type ;
  l'ensemble produit un seul `ChannelUpdated`.
- **`NEWS` et Community ne sont pas exigés à la création** : l'état ne modélise pas `features`. Le
  contrôle viendra avec elles (M4-REST-10).

> **[Amendement 05C de l'ADR 0005](0005-rest-routing-and-pipeline.md#amendement-05c--résolution-avant-validation-validation-en-deux-phases),
> § 5 (proposé).** Il fixe les réponses d'un `type` refusé, et fait du fake une guilde sans
> `NEWS` : le bot n'y convertit plus un salon texte en salon d'annonces ; 5 → 0 reste accepté, à
> sens unique. Création et seed d'un salon d'annonces ne changent pas.

### 6. Seed

Extension de l'[ADR 0004](0004-fake-discord-public-api.md), avec ses règles : commit immédiat,
pas de faux POST, `id` explicite facultatif, échec avant commit par `InvalidOperationException`.

- **Un salon est toujours une poignée**, jamais un ID nu : il porte des messages, demain des posts
  et des permissions.
- **Trois poignées de plus**, par ce qu'on peut y créer : `SeededCategory` (des salons),
  `SeededVoiceChannel` (des messages), `SeededForumChannel` (des posts en M4). `SeededTextChannel`
  sert aussi aux annonces. **Le parent se lit dans l'appel** : `category.TextChannel("general")`.
- **Options** : une classe, `SeededChannelOptions`, en dernier paramètre facultatif. Une option
  qui ne vaut pas pour le type demandé lève `ArgumentException` au lieu d'être ignorée, **si sa
  valeur diffère du défaut** ; une valeur hors bornes lève `ArgumentOutOfRangeException`. Les
  réglages vocaux ne sont pas dans le seed : valeurs par défaut, modifiables par REST.

| Option | Texte | Annonces | Voix, stage | Forum | Catégorie |
| --- | --- | --- | --- | --- | --- |
| `Topic` | oui (1024) | oui (1024) | non | oui (4096) | non |
| `Nsfw` | oui | oui | oui | oui | non |
| `Slowmode` | oui | non | oui | oui | non |
| `Position` | oui | oui | oui | oui | oui |

- **Hors du seed** : media et annuaire. Un salon media se crée par `CreateGuildChannelAsync`.
- **`AnnouncementChannel` ne dépend pas de `NEWS`** : le seed est un geste de fixture.
- **Les invariants valent pour le seed** : un 51ᵉ salon dans une catégorie, un 501ᵉ dans une
  guilde, ou un salon demandé à une catégorie supprimée, lèvent `InvalidOperationException`.

**Rejeté :** une poignée unique `SeededChannel` dont `Message` lèverait sur un forum ; une classe
d'options par famille ; des paramètres nommés par réglage ; un paramètre `category:` ; aucun
réglage dans le seed (la mise en place du test entrerait dans le journal et dans les dispatchs).

### 7. Dispatchs Gateway attendus (M3-03)

Intent `GUILDS` ; aucun dispatch pour une guilde dont le bot n'est pas membre. Chaque payload est
l'objet salon, **avec** `guild_id`.

| Mutation | Faits, dans l'ordre | Dispatchs |
| --- | --- | --- |
| Création (seed ou `POST`), catégorie comprise | `ChannelCreated` | `CHANNEL_CREATE` |
| `PATCH` d'un salon : champs, parent, position, type | `ChannelUpdated` si une valeur change | `CHANNEL_UPDATE` |
| `PATCH` de positions | un `ChannelUpdated` par salon changé | autant de `CHANNEL_UPDATE` |
| Suppression d'un salon | `ChannelDeleted` | `CHANNEL_DELETE`, sans `MESSAGE_DELETE` pour ses messages |
| Suppression d'une catégorie | `ChannelUpdated` par enfant, puis `ChannelDeleted` | `CHANNEL_UPDATE` × n, puis `CHANNEL_DELETE` |
| Message créé dans le salon | `MessageCreated` seul | pas de `CHANNEL_UPDATE` pour `last_message_id` |

La synchronisation des permissions d'une catégorie vers ses enfants et les salons masqués par
`VIEW_CHANNEL` relèvent de M4-REST-05.

### Hypothèses à confirmer

Les sources officielles ne tranchent pas tout : lot A (hiérarchie, § 2 et § 3), lot B (positions,
§ 4), lot C (types, § 1 et § 5). Leur liste, leur statut et le point UR qui les tranche sont dans
[`rest-validation.md`](../technical/rest-validation.md). Corriger l'un de ces points ne change pas
le modèle du § 1.

## API publique proposée

```csharp
namespace Enx.NetCord.Testing;

/// <summary>Optional settings of a seeded guild channel (which type takes which: § 6).</summary>
public sealed class SeededChannelOptions
{
    /// <summary>Gets the topic (text, announcement and forum channels), or null for none.</summary>
    public string? Topic { get; init; }
    /// <summary>Gets whether the channel is age-restricted (every type but categories).</summary>
    public bool Nsfw { get; init; }
    /// <summary>Gets the slowmode in seconds (text, voice, stage and forum channels).</summary>
    public int Slowmode { get; init; }
    /// <summary>Gets the sorting position, or null to place the channel after the others of its sorting group.</summary>
    public int? Position { get; init; }
}

public sealed class SeededGuild
{
    /// <summary>Creates a category and returns its handle.</summary>
    public SeededCategory Category(string name, ulong? id = null, SeededChannelOptions? options = null);
    /// <summary>Creates a channel of the type outside any category and returns its handle.</summary>
    public SeededTextChannel TextChannel(string name, ulong? id = null, SeededChannelOptions? options = null);
    public SeededTextChannel AnnouncementChannel(string name, ulong? id = null, SeededChannelOptions? options = null);
    public SeededVoiceChannel VoiceChannel(string name, ulong? id = null, SeededChannelOptions? options = null);
    public SeededVoiceChannel StageChannel(string name, ulong? id = null, SeededChannelOptions? options = null);
    public SeededForumChannel ForumChannel(string name, ulong? id = null, SeededChannelOptions? options = null);
    // Id, Role, Member: unchanged (ADR 0004).
}

/// <summary>Identifies a seeded category and creates channels in it.</summary>
/// <remarks>A category holds at most 50 channels and cannot hold another category.</remarks>
public sealed class SeededCategory
{
    /// <summary>Gets the category ID.</summary>
    public ulong Id { get; }
    // TextChannel, AnnouncementChannel, VoiceChannel, StageChannel, ForumChannel: same signatures as SeededGuild.
}

/// <summary>Identifies a seeded guild text or announcement channel and creates message fixtures.</summary>
public sealed class SeededTextChannel { /* Id, Message: unchanged (ADR 0004). */ }

/// <summary>Identifies a seeded voice or stage channel and creates message fixtures in its chat.</summary>
public sealed class SeededVoiceChannel
{
    public ulong Id { get; }
    /// <summary>Creates a message by the specified user and returns the message ID.</summary>
    public ulong Message(string content, ulong authorId, ulong? id = null);
}

/// <summary>Identifies a seeded forum channel.</summary>
public sealed class SeededForumChannel { public ulong Id { get; } }
```

Constructeurs non publics, sauf celui de `SeededChannelOptions`. Exceptions : `ArgumentNullException`
(`name`), `ArgumentOutOfRangeException` (`id` nul, option hors bornes), `ArgumentException` (option
sans objet pour ce type), `ObjectDisposedException`, `InvalidOperationException` (guilde ou
catégorie disparue ou pleine, ID déjà attribué).

Exemple d'usage dans un test (pseudo-code) :

```csharp
async Task DeleteChannel_Category_DetachesItsChildren()
{
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test");
    var lobby = guild.Category("Lobby");
    var general = lobby.TextChannel("general", options: new() { Topic = "welcome" });
    var message = general.Message("hello", discord.Seed.User("alice"));
    using var rest = discord.CreateRestClient();

    Assert.Equal(lobby.Id, (await rest.DeleteChannelAsync(lobby.Id)).Id);

    Assert.Null(((TextGuildChannel)await rest.GetChannelAsync(general.Id)).ParentId);
    Assert.Equal("hello", (await rest.GetMessageAsync(general.Id, message)).Content);
    Assert.Throws<InvalidOperationException>(() => lobby.TextChannel("late"));
    Assert.Throws<ArgumentException>(() => guild.VoiceChannel("Voice", options: new() { Topic = "no topic here" }));
    // With a connected client (M3): CHANNEL_UPDATE for general, then CHANNEL_DELETE for the category.
}
```

## Conséquences

- **Positif.** Une seule table dit ce qui vaut pour chaque type : ajouter les threads ou le group
  DM, c'est une ligne et, au besoin, un bloc. Les faits et le contrôle d'accès ne bougent pas.
  `TextChannel(name, id)` compile toujours.
- **Négatif.** Quatre types publics de plus et onze méthodes de seed. Hors d'une guilde qui n'a que
  des salons texte créés sans ID explicite et jamais supprimés, positions par défaut et ordre du
  listing changent (§ 4). Une bonne part des codes de champ et des ordres repose sur des
  hypothèses : lots A, B et C.
- **Interactions.** Une requête de l'[ADR 0007](0007-interaction-model.md) peut viser un salon
  vocal ; son sort dans une catégorie ou un forum est à trancher par M2-01.
- Ni dépendance, ni réflexion ; les DTO de plus passent par `FakeDiscordJsonContext`.
- **Tâches** : M1-REST-02B1 (état, seed, lecture ; absorbe M1-REST-02D), M1-REST-02B2 (`PATCH`
  complet), M1-REST-03B (messages selon le type de salon), M4-REST-10 (contrôles par `features`),
  PAR-REST-02 (lots A, B, C). Impactées : M1-REST-06, M3-02, M3-03, M4-REST-01, M4-REST-05.
- **Parité.** Prépare, sans les promouvoir, les lignes de salon de `rest.md`, d'`errors.md`
  (`50035` de champ, `30013`, `30052`, `40009`, `40033`, `40058`, `50008`) et de `gateway.md`
  (`CHANNEL_CREATE`, `CHANNEL_UPDATE`, `CHANNEL_DELETE`). Aucune matrice modifiée par cette ADR.
