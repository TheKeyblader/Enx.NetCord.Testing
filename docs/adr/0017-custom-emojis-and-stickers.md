# 0017 — Emojis personnalisés et stickers : état, seed, réactions

- **Statut** : Proposée
- **Date** : 2026-12-10
- **Auteur** : agent `architect`
- **Tâches liées** : M4-ADR-04A, M4-REST-04A, M4-REST-04 ; M1-REST-04, PAR-ERR-05A, MP-UR014B, M3-02, M3-03,
  M4-REST-05, M4-ADR-10, M1-REST-03D
- **Points utilisateur** (`docs/user-review.md`) : UR-014 (§ 3, observé), UR-070 (seed imposé), UR-071, UR-072

## Contexte

Le fake accepte toute réaction `name:id` bien formée : aucun emoji personnalisé n'existe dans l'état. Le vrai
Discord refuse un emoji inconnu (400 `10014`, UR-014 § 3), et l'utilisateur a validé que le fake l'imite, ce qui
impose de semer l'emoji (UR-070). M4-REST-04 doit ensuite livrer quinze routes (emojis de guilde et d'application,
stickers de guilde) qui n'ont ni entité, ni fait, ni seed. `GET /guilds/{guild_id}` rend `emojis` et `stickers`
vides ; `GUILD_EMOJIS_UPDATE` et `GUILD_STICKERS_UPDATE` n'ont aucun fait à traduire.

Sources épinglées : `discord-api-docs` @ `639452bd` (`resources/emoji.mdx`, `sticker.mdx`,
`opcodes-and-status-codes.mdx`), `discord-api-spec` @ `65423001`, `netcord` @ `670c3a8b` (`1.0.0-beta.30`),
`fauxcord` @ `15fdd61`.

**Ce que Discord documente.** L'objet emoji (`id`, `name`, `roles`, `user`, `require_colons`, `managed`,
`animated`, `available`) n'a **aucun champ d'image** : l'ID est la clé du CDN. Un emoji d'application n'est
utilisable que par son application, 2000 au plus, `user` = le bot s'il est créé par l'API. L'objet sticker de
guilde (`name` 2-30, `description` vide ou 2-100, `tags` 1-200, `format_type` 1 à 4, `available`, `guild_id`,
`user`) ; cinq emplacements sans boost ; Lottie réservé aux guildes `VERIFIED` ou `PARTNERED`. Les codes `30008`,
`30018`, `30039`, `10060`, `10061`. Les deux events portent la **liste complète**, sous l'intent
`GUILD_EXPRESSIONS`. `user` n'est rendu que si le bot a `CREATE_GUILD_EXPRESSIONS` ou `MANAGE_GUILD_EXPRESSIONS`.

**Silences.** Les plafonds d'emojis par palier (50 statiques et 50 animés sans boost), le statut HTTP des trois
codes de limite, l'ordre des listes, l'unicité des noms, le sort d'un rôle inconnu dans `roles`, et tout ce qui
relie une réaction à l'emoji : qui peut l'utiliser, ce que devient une réaction quand l'emoji est renommé ou
supprimé.

**Ce que NetCord expose.** Les quinze routes (`RestClient.Emoji.cs`, `RestClient.Sticker.cs`), plus
`GetStickerAsync` et les packs ; `GuildEmoji`, `ApplicationEmoji`, `GuildSticker` ; `JsonEmoji.Animated` non
nullable. `GuildStickerProperties` n'envoie pas de format : il ne fixe que le type MIME du fichier (`image/png`
pour PNG **et** APNG). `GUILD_EMOJIS_UPDATE` et `GUILD_STICKERS_UPDATE` remplacent la liste du cache. **fauxcord**
garde les emojis par guilde, sans event ni contrôle des réactions.

## Options

### Option A — Amendement de l'ADR 0004 : un registre d'emojis pour les réactions

`guild.Emoji(name)` range un ID et un nom dans un registre que `AddReaction` consulte. Tient en un amendement
(format de l'[ADR 0016](0016-documentation-governance.md)), mais M4-REST-04 devrait aussitôt remplacer le registre
par une entité (créateur, rôles, faits, limites), et les tests de M4-REST-04A seraient migrés deux fois.

### Option B — Une entité d'emoji à propriétaire, une entité de sticker, des faits « liste »

Un emoji personnalisé est une entité dont le propriétaire est une guilde **ou** l'application ; un sticker, une
entité de guilde. Les mutations sont des opérations d'état que le seed et le REST partagent, et chacune publie un
fait qui porte la liste complète. Une réaction résout l'emoji par son ID, quel que soit le propriétaire.

### Option C — Deux entités d'emoji et des faits par geste

`GuildEmojiEntity` et `ApplicationEmojiEntity` séparées, faits `EmojiCreated`/`Updated`/`Deleted`. Plus proche
des routes, mais une réaction devrait chercher dans deux tables, et la Gateway relire l'état pour composer une
liste que Discord envoie entière, ce que l'[ADR 0003](0003-state-model-and-concurrency.md) interdit.

## Décision

**Option B**, dans une **nouvelle ADR** : la décision touche l'état, les faits, les réactions et le seed, comme
les ADR 0013 et 0014, et dépasse le format d'un amendement. Elle complète l'[ADR 0004](0004-fake-discord-public-api.md)
pour le seed sans la remplacer.

### 1. Modèle

- **Emoji personnalisé** : ID, nom (2 à 32 caractères, parmi `A-Z a-z 0-9 _` : motif en hypothèse, la spec ne
  donne que la longueur), propriétaire (**une** guilde ou l'application du fake), rôles autorisés (emoji de guilde
  seulement, IDs de rôles de cette guilde), créateur (un utilisateur du fake), `animated`, `available`. Les IDs
  sont uniques dans le fake, tous propriétaires confondus.
- **Sticker de guilde** : ID, guilde, nom, description, `tags`, format (1 PNG, 2 APNG, 3 Lottie, 4 GIF),
  `available`, créateur. `type` vaut toujours 2.
- **Constantes de projection**, non stockées : `require_colons: true`, `managed: false`. Aucune route ni le seed
  ne les change (emojis d'intégration : hors périmètre).
- **Image : rien n'est gardé**, ni octets ni hash. Un avatar a un hash parce que l'API le rend ; un emoji ou un
  sticker n'en a pas. Le fake ne décode aucune image : `animated` vient du type déclaré par l'image envoyée (GIF),
  le format d'un sticker du type du fichier et, pour un PNG, de la présence du bloc d'animation APNG. Les tailles
  maximales (256 Kio, 512 Kio) se jugent à la validation.
- **Listes** : par ordre de création (hypothèse).

### 2. Opérations, appelant, limites

- **Une opération d'état par mutation**, partagée par le seed (`Fixture`) et le REST (`Bot`), comme pour les bans
  et les pins. Les routes de guilde suivent le profil « refusée » de l'amendement 04B (404 `10004`, 403 `50001`) ;
  celles d'application exigent l'application du bot, comme les commandes. Emoji absent de **cette** guilde ou de
  l'application : 404 `10014` ; sticker : 404 `10060`.
- **Limites d'une guilde sans boost** (`premium_tier` 0, la seule que le fake modélise) : 50 emojis statiques
  (`30008`), 50 animés (`30018`), comptés à part, et 5 stickers (`30039`). Elles ne valent que pour l'appelant
  **`Bot`** et se contrôlent avant toute allocation d'ID. Le **seed n'y est pas soumis** : il peut décrire le
  contenu d'une guilde boostée, comme `AnnouncementChannel` ne dépend pas de `NEWS`. Le plafond de 2000 emojis
  d'application est absolu et vaut pour tout appelant.
- **Noms** : libres de doublon dans une guilde ; uniques par application (hypothèse).
- **Rôles d'un emoji** : chaque ID doit être un rôle de la guilde. Un rôle supprimé sort des emojis dans le
  commit de sa suppression, sans fait de plus.
- **Lottie** : refusé par REST (aucune guilde du fake n'est `VERIFIED` ni `PARTNERED`), accepté par le seed.
- **Permissions** (`CREATE_GUILD_EXPRESSIONS`, `MANAGE_GUILD_EXPRESSIONS`, `user` conditionnel) : M4-REST-05.
  D'ici là le bot peut tout, et les routes d'emojis et de stickers rendent toujours `user` ; les listes
  imbriquées dans une guilde ne le portent pas (hypothèse).
- **Une mutation sans changement ne publie rien** (un `PATCH` aux valeurs identiques), comme partout.

### 3. Faits et Gateway

| Mutation | Fait | Dispatch |
| --- | --- | --- |
| Emoji de guilde créé, modifié, supprimé | `GuildEmojisUpdated` : la guilde et **tous** ses emojis après le commit | `GUILD_EMOJIS_UPDATE` |
| Sticker créé, modifié, supprimé | `GuildStickersUpdated` : la guilde et tous ses stickers | `GUILD_STICKERS_UPDATE` |
| Emoji d'application créé, modifié, supprimé | `ApplicationEmojisUpdated` | aucun (Discord n'en a pas) |

- Un fait par mutation, aux données prises au commit (ADR 0003) : la Gateway ne relit pas l'état. Intent
  `GUILD_EXPRESSIONS`, après le filtre d'adhésion du bot.
- `GET /guilds/{guild_id}`, sa preview et le `GUILD_CREATE` rendent les emojis et stickers réels.
- *Rejeté* : trois faits par geste (option C) ; un fait de plus quand un rôle supprimé sort d'un emoji.

### 4. Réactions : un emoji personnalisé doit exister

- Un emoji personnalisé est identifié par son **ID seul**. Le nom écrit dans `name:id` n'est pas comparé au nom
  réel (hypothèse) ; la réaction porte le **nom réel** et `animated`.
- **Nouvelle réaction** (personne n'a encore réagi au message avec cet emoji) :
  - l'emoji doit **exister dans le fake**, pour tout appelant : c'est un invariant, le seed lève
    `InvalidOperationException` ;
  - pour l'appelant `Bot`, il doit en plus être **utilisable** : emoji de son application, ou emoji `available`
    d'une guilde dont le bot est membre. Sinon `10014`, en **400** sur le `PUT` (UR-014 § 3, UR-072) ;
  - le seed (`Fixture`) ne juge pas l'utilisabilité : tout utilisateur y réagit avec tout emoji du fake, y
    compris un emoji d'application, que Discord réserve à l'application. C'est un choix permissif de fixture.
- **Rejoindre une réaction existante** est accepté sans résoudre l'emoji, même supprimé ou devenu inutilisable
  (hypothèse : Discord laisse rejoindre une réaction dont on ne possède pas l'emoji). Ce contrôle passe donc
  **avant** la résolution de l'emoji.
- La réaction garde le nom et `animated` **lus à sa création** : renommer ou supprimer l'emoji ne réécrit pas les
  réactions posées (hypothèse).
- `GET` et `DELETE` de réactions ne contrôlent pas l'existence : un `name:id` inconnu est une réaction absente
  (`[]`, 204 ; hypothèse).
- Non contrôlés avant M4-REST-05 : la restriction par `roles` et `USE_EXTERNAL_EMOJIS`. La règle des emojis
  Unicode ne change pas (UR-071).

### 5. Seed

- `guild.Emoji(name)`, `guild.Sticker(name)` et `discord.Seed.ApplicationEmoji(name)` créent la ressource par
  l'opération de la route et rendent son **ID** : ce sont des feuilles, comme un rôle (ADR 0004).
- Règles de l'ADR 0004 : commit immédiat, `id` explicite facultatif, rien dans `Recorded.Requests`, les faits de
  la mutation, échec avant commit. Une guilde sans le bot se sème librement.
- **Créateur par défaut** : le propriétaire de la guilde (un humain a téléversé l'emoji) ; le bot pour un emoji
  d'application. `CreatorId` en désigne un autre, qui n'a pas à être membre.
- **Options** : une classe par ressource, dernier paramètre facultatif (ADR 0013, § 6). Une option sans objet
  pour un emoji d'application (`Roles`, `Available = false`) lève `ArgumentException`.
- **Hors du seed** : renommer ou supprimer un emoji ou un sticker (gestes de tiers : M1-ADR-04G), `managed`,
  `require_colons`, packs standards.
- *Rejeté* : une poignée `SeededEmoji` (le test connaît déjà le nom, et l'ID suffit à NetCord) ; une surcharge
  `Reaction(messageId, emojiId, userId)` (trois `ulong` de suite, inversion silencieuse) ; créer l'emoji à la
  volée dans `Reaction("wave:123", …)` (dans quelle guilde ?) ; un paramètre par réglage.

### 6. Migration

`channel.Reaction(message, "wave:123…", alice)` sans emoji semé lève désormais `InvalidOperationException`, et
`AddMessageReactionAsync` avec un emoji inconnu échoue en 400 `10014` : c'est le changement voulu par UR-070.
Un test existant sème l'emoji d'abord, au besoin avec l'ID qu'il utilisait
(`guild.Emoji("wave", id: 123456789012345678)`). Le changement arrive en une tâche (M4-REST-04A), avec le seed.

### 7. Hors périmètre

- **Paliers de boost et `features`** (plus d'emplacements, `MORE_EMOJI`, `MORE_STICKERS`) : M4-ADR-10.
- **Emojis premium** (rôles d'abonnement : `30056`, `50144`, `50145`) : aucun rôle d'abonnement n'est modélisé.
- **Stickers standards et packs** : aucun catalogue. `GET /sticker-packs` rend une liste vide, un pack inconnu
  `10061`, un sticker inconnu `10060` ; `GET /stickers/{sticker_id}` rend un sticker de guilde du fake.
- **CDN** (M4-CDN-01), `sticker_ids` d'un message (M1-REST-03D, qui lira les stickers de l'état), emoji
  personnalisé d'un composant, d'un sondage ou d'un tag de forum (non contrôlé), journal d'audit (M4-REST-08).

### Hypothèses à confirmer

Liste, statut et point UR dans [`state.md`](../technical/state.md), « Emojis et stickers ». En corriger une ne
change pas le modèle du § 1.

## API publique proposée

```csharp
namespace Enx.NetCord.Testing;

/// <summary>Optional settings of a seeded custom emoji.</summary>
public sealed class SeededEmojiOptions
{
    /// <summary>Gets whether the emoji is animated.</summary>
    public bool Animated { get; init; }
    /// <summary>Gets the roles allowed to use the emoji, or null for none. Guild emojis only.</summary>
    public IReadOnlyList<ulong>? Roles { get; init; }
    /// <summary>Gets the user who uploaded the emoji, or null for the guild owner (the bot for an application emoji).</summary>
    public ulong? CreatorId { get; init; }
    /// <summary>Gets whether the emoji can be used; false mimics a guild that lost Server Boosts. Guild emojis only.</summary>
    public bool Available { get; init; } = true;
}

/// <summary>Optional settings of a seeded guild sticker.</summary>
public sealed class SeededStickerOptions
{
    /// <summary>Gets the description: empty, or 2 to 100 characters.</summary>
    public string Description { get; init; } = "";
    /// <summary>Gets the suggestion tags (1 to 200 characters), or null to use the sticker name.</summary>
    public string? Tags { get; init; }
    /// <summary>Gets the image format; Lottie is accepted by the seed.</summary>
    public StickerFormat Format { get; init; } = StickerFormat.Png;
    /// <summary>Gets the user who uploaded the sticker, or null for the guild owner.</summary>
    public ulong? CreatorId { get; init; }
    /// <summary>Gets whether the sticker can be used; false mimics a guild that lost Server Boosts.</summary>
    public bool Available { get; init; } = true;
}

// SeededGuild
/// <summary>Creates a custom emoji of this guild, as a member other than the bot would, and returns its ID.</summary>
/// <remarks>Not limited by the emoji slots of an unboosted guild. Publishes what a REST creation publishes.</remarks>
public ulong Emoji(string name, ulong? id = null, SeededEmojiOptions? options = null);
/// <summary>Creates a sticker of this guild and returns its ID.</summary>
public ulong Sticker(string name, ulong? id = null, SeededStickerOptions? options = null);

// DiscordSeed
/// <summary>Creates an emoji owned by the bot's application (2000 at most) and returns its ID.</summary>
public ulong ApplicationEmoji(string name, ulong? id = null, SeededEmojiOptions? options = null);

// SeededTextChannel, SeededVoiceChannel, SeededDMChannel — signature unchanged, one more refusal
/// <exception cref="InvalidOperationException">…, or the custom emoji does not exist in this fake.</exception>
public void Reaction(ulong messageId, string emoji, ulong userId, bool burst = false);
```

`StickerFormat` est l'énumération publique de NetCord (`NetCord/StickerFormat.cs`). Constructeurs des options
publics. Exceptions : `ArgumentNullException` (`name`), `ArgumentOutOfRangeException` (`id` nul, longueur hors
bornes), `ArgumentException` (caractère interdit dans un nom d'emoji, option sans objet),
`ObjectDisposedException`, `InvalidOperationException` (guilde, rôle ou créateur inconnu, ID déjà attribué, nom
d'emoji d'application déjà pris, 2001ᵉ emoji d'application).

Exemple d'usage dans un test (pseudo-code) :

```csharp
async Task AddReaction_CustomEmoji_MustExistInTheFake()
{
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test");
    var general = guild.TextChannel("general");
    var alice = guild.Member("alice");
    var message = general.Message("hello", alice);
    var wave = guild.Emoji("wave");
    var party = guild.Emoji("party", options: new() { Animated = true });
    using var rest = discord.CreateRestClient();

    await rest.AddMessageReactionAsync(general.Id, message, new("wave", wave));
    general.Reaction(message, $"party:{party}", alice);                 // another user reacts

    var unknown = await Assert.ThrowsAsync<RestException>(
        () => rest.AddMessageReactionAsync(general.Id, message, new("ghost", 123456789012345678)));
    Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
    Assert.Equal(10014, unknown.Error!.Code);
    Assert.Throws<InvalidOperationException>(() => general.Reaction(message, "ghost:123456789012345678", alice));

    var emojis = await rest.GetGuildEmojisAsync(guild.Id);
    Assert.Equal(["wave", "party"], emojis.Select(emoji => emoji.Name));
    Assert.Equal(guild.OwnerId, emojis[0].Creator!.Id);                 // uploaded by the owner by default
    Assert.Empty(discord.Recorded.Requests.Where(request => request.Method == "POST"));
}
```

## Conséquences

- **Positif.** Une réaction, une liste d'emojis, `GUILD_CREATE` et les deux events lisent la même entité ; le
  seed et le REST passent par la même opération ; M4-REST-04A et M4-REST-04 partagent un modèle, sans migration
  double. Deux types publics et trois méthodes de seed de plus, aucune poignée.
- **Négatif.** Changement de comportement pour tout test qui réagit avec un `name:id` non semé (§ 6). Les
  règles qui relient une réaction à son emoji, les statuts des limites et l'ordre des listes sont des
  hypothèses. Un WebP, un AVIF ou un APNG animé envoyé comme emoji est tenu pour statique. Le seed peut dépasser
  les limites qu'applique le REST : un `POST` y échoue alors, comme dans une guilde qui a perdu ses boosts.
- **Dépendances** : aucune ; ni réflexion ni type NetCord hérité ; DTO de plus par `FakeDiscordJsonContext`
  ([ADR 0006](0006-wire-serialization.md)).
- **Parité.** Prépare, sans les promouvoir : `rest.md`, les cinq routes `/guilds/{guild_id}/emojis…`, les cinq
  `/applications/{application_id}/emojis…`, les cinq `/guilds/{guild_id}/stickers…`, `/stickers/{sticker_id}`,
  les deux `/sticker-packs…`, `PUT …/reactions/{emoji_name}/@me`, `GET /guilds/{guild_id}` et sa preview ;
  `gateway.md`, `GUILD_EMOJIS_UPDATE`, `GUILD_STICKERS_UPDATE`, `GUILD_CREATE` ; `errors.md`, `10014`, `10060`,
  `10061`, `30008`, `30018`, `30039`. Aucun ➖ ajouté.
- **Tâches.** M4-REST-04A : entité d'emoji, seed `Emoji` et `ApplicationEmoji`, lecture des emojis de guilde,
  règle des réactions, migration. M4-REST-04 : écriture des emojis de guilde, emojis d'application, stickers et
  leur seed. À créer : traduction des deux faits en dispatchs (suite de M3-03), scénarios de sonde des hypothèses.
  Impactées : M3-02 (`emojis` et `stickers` du `GUILD_CREATE`), M4-REST-05, M4-ADR-10, M1-REST-03D, M1-ADR-04G.
- Détail interne et consignes : [`docs/technical/state.md`](../technical/state.md), « Emojis et stickers ».
