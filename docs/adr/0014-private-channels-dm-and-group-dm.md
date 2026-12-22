# 0014 — Salons privés : DM et group DM dans l'état et le seed

- **Statut** : Acceptée
- **Date** : 2026-11-28
- **Auteur** : agent `architect`
- **Tâches liées** : M1-ADR-04C, M1-REST-01, M1-REST-02, M1-REST-02C, M1-REST-04B, M1-REST-05, M2-01, M2-13,
  M3-ADR-09, M3-03 ; PAR-REST-05
- **Points utilisateur** (`docs/user-review.md`) : UR-020 (seed des salons privés), UR-021 (périmètre sans OAuth2,
  départ du bot), UR-022 (test manuel du lot D) ; UR-003 pour `50007`

## Contexte

Le fake ne connaît qu'un salon privé, le DM 1:1 (`ChannelKind.Dm`), et seulement par REST : `POST /users/@me/channels`
le crée ou le retrouve, `recipients` y contient **l'autre partie** (le bot est implicite). Le même `POST` avec
`access_tokens` rend 403 `50025` : le fake n'a aucun grant OAuth2, donc un group DM (type 3) ne peut pas exister
([ADR 0013](0013-channel-hierarchy-and-types.md), § 1). Le seed ne crée aucun salon privé : pour obtenir l'ID d'un DM, un
test appelle `GetDMChannelAsync`, qui entre dans `Recorded.Requests` ; il ne peut y semer ni le message de
l'utilisateur ni la réaction d'autrui, alors que l'[ADR 0007](0007-interaction-model.md) demande un ID de salon pour une
interaction en DM. Rien n'y refuse le bot comme destinataire de son propre DM.

Sources épinglées : `discord-api-docs` @ `62ab2d50`, `discord-api-spec` @ `65423001`, `netcord` @ `bb5f4e13`
(`1.0.0-beta.30`), `fauxcord` @ `70563d51`.

**Ce que Discord documente.** L'objet group DM (`recipients`, `name`, `icon`, `owner_id` « id of the creator »,
`application_id`, `managed` par le scope `gdm.join`, `last_message_id`) ; sa création par `POST /users/@me/channels`
avec `access_tokens` (« limited to 10 active group DMs », endpoint du GameBridge SDK déprécié) ; sa modification
(`name`, `icon` : « Fires a Channel Update ») ; `DELETE /channels/{channel_id}` (« Delete a channel, or close a private
message », sans mot sur le group DM) ; les routes de destinataires ; les codes `30004`, `30011` et `50033`, sans dire
quelle route rend lequel. `CHANNEL_CREATE` est « sent when a new **guild** channel is created » ; les trois events
`CHANNEL_*` ne figurent que sous l'intent `GUILDS` ; aucun `CHANNEL_RECIPIENT_*` ; `READY` ne liste aucun salon privé.

**Contradictions et silences.** `name` : 1-100 dans les docs, 0-100 nullable dans la spec ; `application_id` nullable
dans les docs, non nullable dans la spec ; `CHANNEL_CREATE` annoncé par « Create Group DM » mais réservé aux guildes par
sa propre page ; le schéma du group DM est `UpdateGroupDMRequestPartial`, non celui du DM 1:1. Non documentés : l'effet
du `DELETE`, l'`owner_id` d'un groupe créé par une application, ce que compte la limite de 10, les erreurs des routes de
destinataires.

**Ce que NetCord expose.** `GroupDMChannel : DMChannel` et quatre méthodes dédiées (modifier, supprimer, ajouter ou
retirer un destinataire) : les deux routes de destinataires sont dans le périmètre de parité. `GroupDMChannelOptions.Name`
et `.Icon` sont `WhenWritingNull` : NetCord ne peut pas retirer une icône. Côté Gateway, `CHANNEL_CREATE/UPDATE/DELETE`
passent par `IGuildChannel.CreateFromJson` : un group DM devient un `UnknownGuildChannel` de guilde `0`, remis aux events
`GuildChannel…` sans toucher au cache. **fauxcord** crée un group DM dès que `access_tokens` est présent.

## Options

### Option A — Hors périmètre

Marquer ➖ les lignes de group DM et laisser `RestEffect` simuler les refus. Mais NetCord expose quatre méthodes
dédiées : le ➖ n'aurait pas la justification exigée par `docs/parity/README.md`, et le DM 1:1 resterait sans poignée.

### Option B — Création par REST, jetons OAuth2 seedés

`Seed.AccessToken(alice)` associe un jeton à un utilisateur, puis `CreateGroupDMChannelAsync` réussit : parcours testable
de bout en bout, mais il faut modéliser des grants OAuth2, que `docs/vision.md` écarte de la v1, et la mise en place entre
dans `Recorded.Requests`. Le DM 1:1 n'y gagne rien.

### Option C — Seed public, entité de salon unique

`discord.Seed.GroupDMChannel([alice, bob])` crée le groupe dans l'état, comme tout salon seedé ; `discord.Seed.DMChannel(alice)`
fait de même pour le DM 1:1. Le type 3 est une ligne de la table de traits de l'ADR 0013 et un bloc. La création par
REST reste refusée.

## Décision

**Option C.** Elle suit la règle de l'ADR 0004 (le seed met en scène, sans faux POST), donne au DM 1:1 et au group DM
**une** API, et ne modélise que ce qu'un bot peut observer.

### 1. Modèle d'état

Le group DM entre dans l'entité de salon unique de l'ADR 0013 : `ChannelKind.GroupDm = 3`, même famille `Private`
que le DM (pas de groupe de tri, pas de parent, salon à messages), plus un bloc `Group` présent si et seulement si le
type est 3.

| Champ d'état | DM (1) | Group DM (3) | Créé par le seed |
| --- | --- | --- | --- |
| `RecipientIds` | l'autre partie | les participants **autres que le bot**, dans l'ordre d'arrivée | ceux fournis |
| `Name` | toujours `null` | `null` ou 1-100 | `null` |
| `Group.OwnerId` | — | le créateur | le bot |
| `Group.IconHash` | — | `null` ou hash | `null` |
| `Group.ApplicationId` | — | l'application qui a créé le groupe | celle du fake |
| `Group.Managed` | — | créé par `gdm.join` | `true` |

- `RecipientIds` garde son sens : ce que `recipients` montre au bot, qui n'y figure jamais (sa présence est
  l'invariant 2, pas une donnée).
- **Propriétaire, application, `managed` sont stockés, pas déduits.** Le seul group DM qu'un bot voit est celui que son
  application a créé par `gdm.join` : stocker garde la projection sans lien avec l'identité du bot, et corriger
  l'hypothèse sur `owner_id` (lot D) revient à changer une ligne de la création.
- Non modélisés : `nicks`, `flags` (toujours `0`).

### 2. Invariants

Tenus par l'état pour tout appelant, seed compris : l'état ne prend pas une forme que Discord ne peut pas avoir.

1. **Pas de guilde.** Un salon privé n'a ni guilde, ni parent, ni position, ni topic ; la création d'un salon de
   guilde refuse toute la famille `Private`.
2. **Le bot en fait partie.** Aucun salon privé de l'état n'existe sans lui. Créer un group DM, dont le bot est
   propriétaire, exige une identité de bot. Quand le bot quitte un group DM, le salon **sort de l'état** (§ 4).
3. **Destinataires** : des utilisateurs existants, distincts, dont **aucun n'est le bot**.
   - *DM.* L'état refuse le bot comme destinataire de son propre DM, pour tout appelant : 403 `50007` par REST
     (hypothèse d'UR-003), après le refus d'utilisateur inconnu, dont il est exclusif. Un **autre** bot n'est pas
     concerné : UR-003 dira si Discord le refuse aussi.
   - *Group DM.* Au moins un destinataire à la création, au plus **neuf** (dix participants avec le bot, `30004`). Des
     retraits peuvent ensuite laisser le bot seul.
4. **Dix group DM au plus** à la fois (`30011`). Un groupe quitté ne compte plus.
5. **Nom** : `null`, ou 1 à 100 points de code Unicode (unité de toute longueur de nom ici).
6. **Seuls les participants agissent.** L'auteur d'un message, l'utilisateur d'une réaction ou d'un pin, dans un salon
   privé, sont le bot ou un destinataire actuel. Un salon de guilde ne l'exige pas (un membre parti y garde ses
   messages) ; un DM est défini par ses parties.

| Faute | Invariant | Dans l'état | Par REST | Au seed |
| --- | --- | --- | --- | --- |
| Le bot comme destinataire d'un DM | 3 | refus d'état | 403 `50007` | `ArgumentException` |
| Liste de group DM mal formée (vide, plus de neuf, doublon, le bot) | 3 | `ArgumentException` avant toute écriture | inatteignable | `ArgumentException` |
| Destinataire inconnu | 3 | refus d'état | 404 `10013` (DM) | `InvalidOperationException` |
| Onzième group DM | 4 | refus d'état | inatteignable | `InvalidOperationException` |
| Auteur ou utilisateur hors du salon | 6 | refus d'état | inatteignable | `InvalidOperationException` |

Un refus d'état pour le DM (requête qu'un bot peut envoyer), une exception pour le groupe (liste qui ne vient que du
test). Les deux derniers refus n'ont pas de fabrique `DiscordError` ; `30004` et `30011`, que le fake ne produit pas,
n'ont pas de ligne dans `errors.md`.

### 3. Seed

Extension de l'ADR 0004, avec ses règles : commit immédiat, pas de faux POST, `id` explicite facultatif, échec avant
commit.

- **`Seed.DMChannel(userId)`** ouvre le DM du bot avec cet utilisateur, par la même opération d'état que la route :
  un utilisateur n'a jamais deux DM. Un second appel rend une poignée sur le même salon ; un `id` explicite qui diffère
  de celui d'un DM déjà ouvert lève `InvalidOperationException` au lieu d'être ignoré. Le bot lui-même n'est pas un
  destinataire (`ArgumentException`).
- **`Seed.GroupDMChannel(recipients, name)`** crée un group DM dont le bot est propriétaire. Les destinataires
  viennent en premier : ils définissent le groupe, alors que le nom est souvent absent.
- **Une poignée pour les deux** : `SeededDMChannel` (`Id`, `Message`, `Reaction`, aux signatures de
  `SeededTextChannel`). Les noms `DMChannel` et `GroupDMChannel` sont ceux de NetCord, avec le sigle en capitales.
  Après le départ du bot, la poignée d'un group DM désigne un salon disparu : `Message` et `Reaction` lèvent
  `InvalidOperationException`.
- **Hors du seed en v1** : icône, `nicks`, ajout ou retrait d'un destinataire après coup, group DM sans le bot,
  option « DM refusé » d'un utilisateur ordinaire (l'autre cas de `50007`, UR-003).
- *Rejeté* : deux types de poignée (mêmes membres aujourd'hui) ; `Dm`/`GroupDm` (sans équivalent NetCord) ;
  `params ulong[]` (un `params` est le dernier paramètre) ; un propriétaire au choix ; `withBot: false` (un group DM que
  le bot ne peut ni voir ni rejoindre ne sert à rien). Choix d'ergonomie soumis à l'utilisateur : **UR-020**.

### 4. Visibilité et routes

**Aucune règle d'accès nouvelle.** Par l'invariant 2, tout salon privé de l'état est visible du bot : la résolution
d'accès ne change pas. **Le group DM suit le DM 1:1** partout où l'état teste « salon sans guilde » (messages, réactions,
pins, typing ; `bulk-delete`, `crosspost` et la suppression du message d'autrui y rendent `50003` ; les routes propres
aux guildes lui répondent comme à un DM). Ce qui diffère :

| Route | Sur un group DM |
| --- | --- |
| `GET /channels/{channel_id}` | 200, `PrivateGroupChannelResponse` (§ 6) |
| `PATCH /channels/{channel_id}` | `name` et `icon` seulement ; `ChannelUpdated` si une valeur change |
| `DELETE /channels/{channel_id}` | le bot quitte : 200 avec le salon tel qu'il était, salon retiré de l'état avec ses messages, `ChannelDeleted` ; ensuite 404 `10003` (hypothèse) |
| `PUT …/recipients/{user_id}` | toujours refusé : 403 `50025` (hypothèse ; statut : UR-003) |
| `DELETE …/recipients/{user_id}` | 204 ; destinataire retiré, `ChannelRecipientRemoved` ; le bot lui-même : il quitte le groupe |
| `POST /users/@me/channels` | avec `access_tokens` : 403 `50025` ; avec `recipient_id` = le bot : 403 `50007`, aucun DM créé |

- **`PATCH` : `name`** — `""` efface le nom, `null` ou absent ne change rien, plus de 100 points de code ⇒ `50035` ;
  **`icon`** — absent ne change rien, `null` retire l'icône, une image en *data URI* donne un hash dérivé comme pour un
  avatar, toute autre valeur ⇒ `50035`. `icon` n'appartient qu'au schéma du group DM : sur un salon de guilde ou un DM
  1:1 la clé est ignorée sans être lue, comme les champs de guilde sur un group DM. **L'icône est jugée par le
  validateur, en phase 1, avec le reste de la forme** (amendement 05C de l'ADR 0005) ; l'état ne fait que ranger le
  hash. NetCord ne peut envoyer ni `name: null` ni `icon: null` : le test de route construit ces requêtes à la main.
  Le `PATCH` d'un DM 1:1 reste sans effet (UR-004).
- **`DELETE` du salon.** Le DM 1:1 se « ferme » sans rien changer ; le group DM est quitté pour de bon, le fake n'offrant
  aucun moyen d'y revenir. Il part comme un salon de guilde supprimé : ses messages avec lui, ses réponses éphémères
  aussi ([ADR 0007, amendement 07B](0007-interaction-model.md#amendement-07b--éphémères-et-refus-de-réponse-dans-létat),
  § 3), son ID jamais réutilisé.
- **`PUT` d'un destinataire.** Ordre : portée (le salon est résolu avant la forme, amendement 05C de l'ADR 0005), forme
  du corps (requis par la spec), puis `50024` hors d'un group DM, `10013` pour un utilisateur inconnu, et `50025` quel que
  soit `access_token` : aucun jeton ne peut être valide sans grant OAuth2. La ligne de parité reste 🟡 : le succès n'est pas
  simulable (UR-021). **`DELETE`** : pas de corps ; un `user_id` qui n'est pas destinataire, inconnu compris, rend 204
  sans rien écrire ; les messages d'un destinataire retiré restent.
- **Interactions.** `Seed.DMChannel(alice).Id` est le salon qu'attend l'ADR 0007 pour une interaction en DM. Une requête
  qui vise un group DM lève `InvalidOperationException` : son `context` dépend du modèle d'installation de `M2-13`.
- *Rejeté : garder le salon dans l'état après le départ du bot*, avec un drapeau et un refus 403 `50001` sur le modèle
  des guildes (04B). Une guilde sans le bot se seede, se rejoint et se teste ; un group DM quitté n'a plus aucun usage, et
  le drapeau demanderait une règle d'accès, un filtre de dispatch et un fait de plus pour ne changer qu'un code d'erreur
  que les sources ne donnent pas. Si Discord rend `50001` (lot D), une liste des groupes quittés suffira.

Le périmètre sans OAuth2 et le départ définitif du bot sont soumis à l'utilisateur par **UR-021**.

### 5. Faits et dispatchs attendus

Les faits sont décidés ici ; leur traduction est celle que la Gateway doit implémenter (barrière : ADR 0009). Shard `0`,
comme tout salon sans guilde.

| Mutation | Fait | Dispatch attendu | Intent |
| --- | --- | --- | --- |
| `Seed.GroupDMChannel` | création de salon | `CHANNEL_CREATE` | `GUILDS` |
| `PATCH` : `name`, `icon` | modification, si une valeur change | `CHANNEL_UPDATE` | `GUILDS` |
| Le bot quitte le groupe | suppression, salon tel qu'il était | `CHANNEL_DELETE` (hypothèse) | `GUILDS` |
| Retrait d'un autre destinataire | `ChannelRecipientRemoved` | **aucun** | — |
| `Seed.DMChannel`, premier appel | création de salon | aucun : Discord n'envoie `CHANNEL_CREATE` que pour un salon de guilde | — |
| Message, réaction | faits existants, sans guilde | ceux d'un DM | `DIRECT_MESSAGES`, `DIRECT_MESSAGE_REACTIONS` |

- **Un fait propre au retrait**, plutôt qu'une modification : `CHANNEL_UPDATE` n'est pas annoncé pour un changement de
  destinataires. Il n'y a pas de fait d'ajout : aucune opération n'ajoute un destinataire après la création.
- **Intent `GUILDS`, comme le disent les docs** : les trois events ne figurent que sous cet intent, sans exception pour
  un salon sans guilde. *Alternative non retenue* : `DIRECT_MESSAGES`, par analogie avec `CHANNEL_PINS_UPDATE` ; aucune
  source ne l'étend à ces trois events. La question est au lot D ; la changer revient à changer une ligne de la table d'intents.
- Côté NetCord, ces dispatchs arrivent par `GuildChannelCreate`, `GuildChannelUpdate` et `GuildChannelDelete` avec un
  `UnknownGuildChannel` de guilde `0` : le fake n'y adapte rien.

### 6. Forme JSON

Un DTO interne de plus, `PrivateGroupChannelResponse`, enregistré dans `FakeDiscordJsonContext`
([ADR 0006](0006-wire-serialization.md)) : `id`, `type` `3`, `flags` `0`, `recipients` (sans le bot, `[]` s'il est seul),
`name` et `icon` nullables, `owner_id`, `managed`, `application_id` s'il est défini, `last_message_id` et
`last_pin_timestamp` comme le DM. `GET`, `PATCH` et `DELETE /channels/{channel_id}` rendent l'union fermée
`GuildChannelResponse | PrivateChannelResponse | PrivateGroupChannelResponse | ThreadResponse`, dont la variante est
choisie par le type du salon (discriminant `type`, règle 5 de l'ADR 0006) ; le dispatch `CHANNEL_*` d'un group DM
porte le même DTO, sans `guild_id`.

### Hypothèses à confirmer (lot D)

Les sources ne tranchent pas : l'objet (`owner_id` = le bot, `managed`, `application_id`), les limites (dix
participants bot compris), le `PATCH`, le `DELETE` du salon, les routes de destinataires, les `CHANNEL_*` et leur intent,
le `50003` d'un message d'autrui. Le fake implémente la réponse indiquée ci-dessus ; les lignes de parité restent 🟡 « à
confirmer (UR-022) » (tâche `PAR-REST-05`) tant que le test manuel n'a pas été fait. Il demande un parcours OAuth2
`gdm.join` avec un compte utilisateur : coûteux, et l'utilisateur peut choisir de laisser ces lignes à 🟡. Le `50007` du
DM avec soi-même relève d'**UR-003**, qui ne demande pas OAuth2. Liste des hypothèses : `docs/technical/rest-validation.md`.

## API publique proposée

```csharp
namespace Enx.NetCord.Testing;

public sealed class DiscordSeed
{
    // Guild, User: unchanged (ADR 0004).

    /// <summary>Opens the DM channel between the bot and a user, or finds the one already open; returns its handle.</summary>
    /// <param name="userId">The ID of a user of this fake, other than the bot.</param>
    /// <param name="id">An explicit nonzero ID for a new channel, or null to allocate one.</param>
    public SeededDMChannel DMChannel(ulong userId, ulong? id = null);

    /// <summary>Creates a group DM owned by the bot and returns its handle.</summary>
    /// <param name="recipients">One to nine distinct users of this fake, other than the bot.</param>
    /// <param name="name">The group name (1 to 100 Unicode code points), or null for an unnamed group.</param>
    public SeededDMChannel GroupDMChannel(IEnumerable<ulong> recipients, string? name = null, ulong? id = null);
}

/// <summary>Identifies a seeded DM or group DM channel and creates message fixtures in it.</summary>
/// <remarks>Only the bot and the current recipients of the channel can author a message or react.</remarks>
public sealed class SeededDMChannel
{
    public ulong Id { get; }
    /// <summary>Creates a message by the bot or a recipient and returns the message ID.</summary>
    public ulong Message(string content, ulong authorId, ulong? id = null);
    /// <summary>Makes the bot or a recipient react to a message of this channel.</summary>
    public void Reaction(ulong messageId, string emoji, ulong userId, bool burst = false);
}
```

Constructeurs non publics. Exceptions : `ArgumentNullException` (`recipients`, `content`, `emoji`) ; `ArgumentException`
(`userId` est le bot ; liste vide, de plus de neuf, avec doublon ou avec le bot ; `emoji` mal formé) ;
`ArgumentOutOfRangeException` (`id` nul ; `name` vide ou de plus de 100 points de code) ; `InvalidOperationException`
(utilisateur inconnu, ID déjà attribué, `id` différent de celui du DM déjà ouvert, dix group DM existent, salon disparu,
auteur hors du salon, message inconnu) ; `ObjectDisposedException`.

```csharp
async Task SeedDMChannel_UserMessageAndReaction_AreReadByTheBot()
{
    await using var discord = FakeDiscord.Create();
    var alice = discord.Seed.User("alice");
    var dm = discord.Seed.DMChannel(alice);
    var hello = dm.Message("hello", alice);
    dm.Reaction(hello, "👍", alice);                              // the reaction of someone else
    using var rest = discord.CreateRestClient();

    Assert.Empty(discord.Recorded.Requests);                     // the fixture left no request behind
    Assert.Equal(dm.Id, (await rest.GetDMChannelAsync(alice)).Id);
    Assert.Equal("hello", (await rest.GetMessageAsync(dm.Id, hello)).Content);
    Assert.Throws<InvalidOperationException>(() => dm.Message("intruder", discord.Seed.User("carol")));
}

async Task SeedGroupDMChannel_IsReadRenamedAndLeft()
{
    await using var discord = FakeDiscord.Create();
    var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice"), discord.Seed.User("bob")]);
    using var rest = discord.CreateRestClient();

    var read = Assert.IsType<GroupDMChannel>(await rest.GetChannelAsync(group.Id));
    Assert.Equal((discord.ApplicationId, true, 2), (read.OwnerId, read.Managed, read.Users.Count));   // the bot is not a recipient
    await rest.ModifyGroupDMChannelAsync(group.Id, o => o.Name = "Raid night");
    await rest.DeleteChannelAsync(group.Id);                     // the bot leaves for good
    Assert.Equal(10003, (await Assert.ThrowsAsync<RestException>(() => rest.GetChannelAsync(group.Id))).Error!.Code);
}
```

## Conséquences

- **Positif.** Le DM 1:1 et le group DM ont une même API de seed ; un test d'interaction en DM obtient son salon sans
  requête REST. Le group DM coûte une ligne de traits, un bloc et un DTO : ni règle d'accès, ni changement du sens de
  `RecipientIds`.
- **Négatif.** Le fake ne représente que le group DM vu par son bot propriétaire : pas de groupe sans le bot, pas de
  retour après un départ, pas de création ni d'ajout par REST. Presque tout repose sur des hypothèses (lot D), dont la
  vérification demande OAuth2.
- **Surface publique** : un type (`SeededDMChannel`) et deux méthodes de plus, compatibles source et binaire.
  **Changement de comportement** : `POST /users/@me/channels` avec l'ID du bot rendait un DM, il rend 403 `50007`.
  Aucun effet sur les salons de guilde (`icon` y reste ignorée). Ni dépendance ni réflexion.
- **Parité** : prépare, sans les promouvoir, `GET`/`PATCH`/`DELETE /channels/{channel_id}`, les deux routes de
  destinataires (le `PUT` restera 🟡), `POST /users/@me/channels`, les codes `50007`, `50024`, `50025`, `10003`, `10013`,
  `50035`, `50109`, et `CHANNEL_CREATE`/`UPDATE`/`DELETE` (cas du group DM, intent à confirmer). Aucune ligne promue ni
  exclue.
- Détail interne (modèle, opérations, invariants, refus REST, DTO) : [`docs/technical/state.md`](../technical/state.md),
  « Salons privés » ; [`docs/technical/rest-validation.md`](../technical/rest-validation.md), « Salons privés » ;
  [`docs/technical/rest-pipeline.md`](../technical/rest-pipeline.md), « Sérialisation des salons ».

---

## Amendement 14B — Salon privé sans le bot

- **Statut** : Proposé
- **Date** : 2026-12-22
- **Tâche** : M2-13D, agent `architect` (implémentation : M2-13G)

### Contexte

L'invariant 2 veut le bot dans tout salon privé, et le § 3 écartait `withBot: false`. L'amendement 07D de
l'[ADR 0007](0007-interaction-model.md) change ce jugement : `PRIVATE_CHANNEL` désigne les « Group DMs and DMs other than the app's
bot user » (`receiving-and-responding.mdx`, `discord-api-docs` @ `f97af663`), et « Bots cannot have friends or be added to or join
Group DMs » (`topics/oauth2.mdx`) : son lieu réel est un salon privé **sans** le bot. Le fake ne le joue que dans un group DM
`gdm.join`, où les routes de salon répondent au bot : un handler qui y écrit par le salon passe au test et échoue en production.
Le DM entre deux utilisateurs (type 1) n'y existe pas.

### Options

**A — Rien** : le group DM seedé, avec le défaut ci-dessus. **B — Une option de la requête** (salon synthétique) : ni message d'un
participant, ni composant cliqué par l'autre partie, ni refus REST à observer. **C — Une surcharge `Seed.DMChannel(alice, bob)`** :
`DMChannel(alice, 5001)`, aujourd'hui un `id`, changerait de sens sans erreur de compilation. **D — Le seed, sous des noms sans
équivoque** : `Seed.DMChannelBetween(alice, bob)` et `Seed.GroupDMChannel(…, withBot: false)`, le mot de `Seed.Guild`.

### Décision

**Option D.** Deux lieux de plus dans le seed ; la même poignée `SeededDMChannel`, la même entité de salon.

#### 1. Invariant 2 et seed

- **Invariant 2, nouvel énoncé : la présence du bot est fixée à la création.** Un salon privé naît avec le bot (`POST
  /users/@me/channels`, `Seed.DMChannel`, `Seed.GroupDMChannel`) ou sans lui (seed seulement) et n'en change jamais : le bot ne
  rejoint pas un salon privé, et celui qu'il quitte sort toujours de l'état (§ 4, inchangé). Un salon sans le bot n'en sort pas.
- **`Seed.DMChannelBetween(userId, otherUserId)`** ouvre le DM de deux utilisateurs, ou retrouve celui déjà ouvert, dans un ordre
  comme dans l'autre : deux utilisateurs n'ont jamais deux DM. Il est **distinct du DM du bot** avec chacun d'eux, que
  `Seed.DMChannel` et `POST /users/@me/channels` continuent seuls de rendre.
- **`Seed.GroupDMChannel(recipients, withBot: false)`** crée un groupe de un à dix utilisateurs (dix participants, `30004`), dont
  le **premier est propriétaire**, sans `application_id` ni `managed`. Il ne compte pas parmi les dix group DM du bot (invariant 4).
- **Invariants 3 et 6.** Aucun destinataire n'est le bot ; `RecipientIds` garde son sens (les participants autres que le bot : ici,
  tous). Seuls les participants écrivent, réagissent et épinglent : le seed y refuse le bot, qui **n'y est l'auteur que des
  messages de ses interactions** (réponse, followups), comme sur Discord.
- *Rejeté* : un propriétaire au choix, la fermeture du salon et le changement de ses destinataires par le seed (§ 3, inchangé) ;
  faire entrer le bot après coup ; une poignée propre (mêmes membres) ; `WithUserInstall()` déduit du lieu (07D, § 1).

#### 2. REST

Toute route `/channels/{channel_id}…` (salon, messages, réactions, pins, saisie, destinataires) répond **403 `50001`** au bot pour un
salon privé sans lui, sans rien écrire : la ligne « salon de guilde » du tableau de l'amendement 04B de
l'[ADR 0004](0004-fake-discord-public-api.md), § 2 (observée, UR-001), étendue par hypothèse (UR-139). *Rejeté* : 404 `10003`, gardé
pour un salon qui n'existe pas ; les docs ne tranchent pas, et corriger revient à changer une ligne. Les **routes à jeton** d'une
interaction née dans ce salon répondent comme ailleurs (04B, § 2).

#### 3. Interactions et Gateway

Le tableau de 07D, § 1, gagne une ligne ; celle du group DM du bot ne change pas :

| Lieu | Sans `WithUserInstall()` | Avec |
| --- | --- | --- |
| DM entre deux utilisateurs, group DM sans le bot | refus local | `{"1": invocateur}`, `context` 2 |

- `WithUserInstall()` y est **obligatoire** : la clé `"0"` n'existe qu'en guilde et dans le DM du bot. L'invocateur est un
  participant. Commandes et modal du test suivent 07D, § 2 (`integration_types` avec `1`, `contexts` avec `2`), sans commande de guilde.
- Payload : `user`, sans `guild_id` ; `app_permissions` vaut ce que les docs donnent aux « (G)DMs with other users » (180224), DM
  entre utilisateurs compris ; le salon partiel, de type 1 ou 3, liste dans `recipients` **tous** les participants (hypothèse, UR-139).
- Composants et modals : 07D, § 3, tel quel ; tout participant clique, les clés sont celles du message. Cinq followups (07D, § 4).
- **Gateway** : rien de ce salon n'atteint le bot (ni `CHANNEL_CREATE`, ni message, réaction, pin ou saisie ; la réponse publique
  du bot non plus), sauf `INTERACTION_CREATE` (07D, § 4 ; shard 0) et un message éphémère (07B, § 2). `Interaction.Guild` vaut `null`.

### API publique proposée

```csharp
// DiscordSeed; exceptions as DMChannel and GroupDMChannel, plus ArgumentException when both IDs name the same user.
/// <summary>Opens the DM channel between two users, which the bot is not part of, or finds the one already open.</summary>
/// <remarks>The bot neither reads this channel through REST nor receives its events: it only receives the interactions a user
/// who installed the application invokes there (<c>WithUserInstall()</c>), and answers them through their token.</remarks>
public SeededDMChannel DMChannelBetween(ulong userId, ulong otherUserId, ulong? id = null);

/// <summary>Creates a group DM and returns its handle. With the bot, the bot owns it; without it, its first recipient does.</summary>
/// <param name="recipients">Distinct users of this fake, other than the bot: one to nine with the bot, one to ten without it.</param>
/// <param name="withBot">False for a group of users the bot is not part of, seen by the bot as <see cref="DMChannelBetween"/> is.</param>
public SeededDMChannel GroupDMChannel(IEnumerable<ulong> recipients, string? name = null, ulong? id = null, bool withBot = true);
```

```csharp
await using var discord = FakeDiscord.Create();
var (alice, bob) = (discord.Seed.User("alice"), discord.Seed.User("bob"));
var dm = discord.Seed.DMChannelBetween(alice, bob);
dm.Message("rock, paper?", bob);                                              // a participant writes; the bot would be refused
using var rest = discord.CreateRestClient();
var game = await discord.Interactions.SlashCommand("game", alice, dm.Id).WithUserInstall()
    .ExecuteAsync(i => GameHandler.StartAsync((SlashCommandInteraction)i));   // i.Context is DMChannel; owners: {"1": alice}
await discord.Interactions.Button("join", bob, game.Response!.Id)             // bob did not install the application
    .ExecuteAsync(i => GameHandler.JoinAsync((ButtonInteraction)i));
Assert.Equal(50001, (await Assert.ThrowsAsync<RestException>(() => rest.GetChannelAsync(dm.Id))).Error!.Code);
```

### Conséquences

- Une méthode et un paramètre facultatif (compatible source), aucun type. État : un booléen par salon privé, une règle d'accès, et
  les faits de ces salons tenus hors de la file de la Gateway ; rien ne change dans `Gateway/`. Sans ces deux appels, aucun
  comportement livré ne change. Le group DM du bot reste : c'est lui que servent les routes de group DM.
- Se lisent avec cet amendement : le § 3 (`withBot: false` rejeté), le § 4 (« Aucune règle d'accès nouvelle ») et « Conséquences ».
- Parité : `field:dm-context`, `field:authorizing_integration_owners`, `field:app_permissions`, `field:channel`, notes de `50001`,
  des routes de salon et de `membership-filter` ; aucune ligne promue. Consignes : [`state.md`](../technical/state.md) et
  [`interactions.md`](../technical/interactions.md), « À implémenter (M2-13G) ». Tâche : M2-13G, un lot en deux parties
  (rest-implementer, puis interactions-implementer). Points utilisateur : UR-138 (forme de l'API), UR-139 (test manuel).
