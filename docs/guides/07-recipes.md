# Recettes

Des réponses courtes à des besoins précis. Les bases (installation, seed, interactions) sont dans le
[guide de démarrage](01-getting-started.md), la connexion dans le [guide Gateway](03-gateway.md).

Les extraits sont repris et exécutés dans
[`samples/SampleBot.Tests/Guides/`](../../samples/SampleBot.Tests/Guides/) (à modifier en même temps
que le guide). Chacun se place dans un test xUnit v3, avec ces espaces de noms ; `Ct` est
`TestContext.Current.CancellationToken`.

```csharp
using Enx.NetCord.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;
```

- [Tester une guilde Community](#tester-une-guilde-community) : salons d'annonces, de stage, média
- [Provoquer un `50013 Missing Permissions`](#provoquer-un-50013-missing-permissions)
- [Réagir avec un emoji personnalisé](#réagir-avec-un-emoji-personnalisé)

## Tester une guilde Community

Certains salons dépendent des **fonctionnalités** de la guilde. Donnez-les à la création avec
`features` ; `GuildFeatures` nomme celles que le fake consulte :

| Fonctionnalité | Ce qu'elle ouvre au bot par REST |
| --- | --- |
| `GuildFeatures.News` (`NEWS`) | créer un salon d'annonces, convertir un salon texte en salon d'annonces |
| `GuildFeatures.Community` (`COMMUNITY`) | créer un salon de stage |

La répartition entre `NEWS` et `COMMUNITY` reste à confirmer sur Discord (UR-176) : seules les deux
ensemble y ont été observées.

Une guilde « Community » ordinaire a les deux. Les autres noms (majuscules, chiffres et `_`) sont
gardés et rendus, sans effet sur le fake.

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild("Community", features: [GuildFeatures.Community, GuildFeatures.News]);
var general = guild.TextChannel("general");
using var rest = discord.CreateRestClient();

var news = await rest.CreateGuildChannelAsync(guild.Id, new("news", ChannelType.AnnouncementGuildChannel), cancellationToken: Ct);
var stage = await rest.CreateGuildChannelAsync(guild.Id, new("stage", ChannelType.StageGuildChannel), cancellationToken: Ct);
var converted = await rest.ModifyGuildChannelAsync(
    general.Id,
    options => options.ChannelType = ChannelType.AnnouncementGuildChannel,
    cancellationToken: Ct
);

Assert.IsType<AnnouncementGuildChannel>(news);
Assert.IsType<StageGuildChannel>(stage);
Assert.IsType<AnnouncementGuildChannel>(converted);
```

### Tester le refus, puis changer les fonctionnalités

Sans la fonctionnalité, le bot reçoit l'erreur de Discord : `50035` pour un salon d'annonces, `50024`
pour un salon de stage. `guild.SetFeatures` **remplace** la liste en cours de test (une liste vide les
retire toutes) ; les salons déjà créés restent. Un client connecté avec l'intent `Guilds` reçoit
`GUILD_UPDATE` si l'ensemble change.

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild("Test"); // no feature
using var rest = discord.CreateRestClient();

var error = await Assert.ThrowsAsync<RestException>(() =>
    rest.CreateGuildChannelAsync(guild.Id, new("news", ChannelType.AnnouncementGuildChannel), cancellationToken: Ct)
);
Assert.Equal(50035, error.Error!.Code);

guild.SetFeatures([GuildFeatures.News]);
var news = await rest.CreateGuildChannelAsync(guild.Id, new("news", ChannelType.AnnouncementGuildChannel), cancellationToken: Ct);

Assert.IsType<AnnouncementGuildChannel>(news);
```

### Le seed n'est pas soumis à ces règles

Le seed décrit un état existant : il crée ces salons dans toute guilde, sans demander ni ajouter de
fonctionnalité. Un salon média (`guild.MediaChannel`, `MediaForumGuildChannel` chez NetCord) ne peut
venir **que** du seed : le bot ne peut pas en créer par REST (`50024`), quelles que soient les
fonctionnalités.

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild("Test"); // no feature
var news = guild.AnnouncementChannel("news");
var stage = guild.StageChannel("stage");
var media = guild.MediaChannel("media");
using var rest = discord.CreateRestClient();

Assert.IsType<AnnouncementGuildChannel>(await rest.GetChannelAsync(news.Id, cancellationToken: Ct));
Assert.IsType<StageGuildChannel>(await rest.GetChannelAsync(stage.Id, cancellationToken: Ct));
Assert.IsType<MediaForumGuildChannel>(await rest.GetChannelAsync(media.Id, cancellationToken: Ct));
```

Détail : [ADR 0018](../adr/0018-guild-features.md),
[`state.md`](../technical/state.md) (« Fonctionnalités de la guilde »).

## Provoquer un `50013 Missing Permissions`

Le bot d'une guilde seedée est administrateur par son rôle géré (`guild.BotRoleId`). Réduisez ce rôle avec
`botPermissions`, ou placez un rôle au-dessus de lui avec `SeededRoleOptions.AboveBot` : la hiérarchie
s'applique même à un administrateur. Un bot propriétaire de la guilde (`ownerId: discord.ApplicationId`)
n'est limité ni par `botPermissions` ni par la hiérarchie. Les routes REST qui contrôlent les permissions sont indiquées dans la
[matrice de parité](../parity/rest.md).

```csharp
await using var discord = FakeDiscord.Create();
using var rest = discord.CreateRestClient();

var limited = discord.Seed.Guild("Limited", botPermissions: Permissions.ViewChannel | Permissions.SendMessages);
var noPermission = await Assert.ThrowsAsync<RestException>(() =>
    rest.CreateGuildRoleAsync(limited.Id, new() { Name = "helpers" }, cancellationToken: Ct)
);
Assert.Equal(50013, noPermission.Error!.Code);

var guild = discord.Seed.Guild("Test"); // the bot is an administrator
var alice = guild.Member("alice");
var boss = guild.Role("boss", options: new() { AboveBot = true });
var tooHigh = await Assert.ThrowsAsync<RestException>(() =>
    rest.AddGuildUserRoleAsync(guild.Id, alice, boss, cancellationToken: Ct)
);
Assert.Equal(50013, tooHigh.Error!.Code);
```

## Réagir avec un emoji personnalisé

Comme Discord, le fake refuse de commencer une réaction avec un emoji personnalisé qui n'existe pas.
**Créez-le d'abord** : `guild.Emoji(name)` (emoji de guilde) ou `discord.Seed.ApplicationEmoji(name)`
(emoji de l'application). Les deux rendent l'ID. Le bot réagit avec
`new ReactionEmojiProperties(name, id)` ; le seed écrit l'emoji `name:id`.

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild("Test");
var alice = guild.Member("alice");
var general = guild.TextChannel("general");
var message = general.Message("hello", alice);
var wave = guild.Emoji("wave");
using var rest = discord.CreateRestClient();

await rest.AddMessageReactionAsync(general.Id, message, new ReactionEmojiProperties("wave", wave), cancellationToken: Ct);
general.Reaction(message, $"wave:{wave}", alice);

var reaction = Assert.Single((await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct)).Reactions);
Assert.Equal((wave, "wave"), (reaction.Emoji.Id, reaction.Emoji.Name));
Assert.Equal(2, reaction.Count);

var party = discord.Seed.ApplicationEmoji("party");
await rest.AddMessageReactionAsync(general.Id, message, new ReactionEmojiProperties("party", party), cancellationToken: Ct);

Assert.Equal(2, (await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct)).Reactions.Count);

// Unknown emoji: refused for the bot (REST) as for the seed.
var error = await Assert.ThrowsAsync<RestException>(() =>
    rest.AddMessageReactionAsync(general.Id, message, new ReactionEmojiProperties("gone", 42), cancellationToken: Ct)
);
Assert.Equal(10014, error.Error!.Code);
Assert.Throws<InvalidOperationException>(() => general.Reaction(message, "gone:42", alice));
```

Pour **commencer** une réaction, le bot doit en outre pouvoir utiliser l'emoji : un emoji de son
application, ou un emoji disponible d'une guilde dont il est membre. Un emoji d'une guilde sans le bot,
ou seedé avec `new SeededEmojiOptions { Available = false }`, est refusé (`10014`). Le seed, lui,
demande seulement que l'emoji existe. Rejoindre une réaction déjà posée ne vérifie pas l'emoji.

Un emoji réservé à des rôles (`SeededEmojiOptions.Roles`) demande que le bot ait l'un d'eux : sinon il ne
peut pas commencer de réaction avec lui (`10014`), même administrateur. Donnez-lui le rôle avec
`guild.SetMemberRoles(discord.ApplicationId, [roleId])`. Les emojis Unicode (`"👍"`) n'ont pas ces
exigences. Quel que soit l'emoji, la réaction reste soumise aux permissions du bot
([`50013`](#provoquer-un-50013-missing-permissions)).

Ces règles d'utilisation des emojis restent à confirmer sur Discord (UR-077, UR-200) : seul le refus d'un emoji
inconnu y a été observé.

### Migrer un test existant

Un test écrit quand le fake acceptait tout `name:id` échoue désormais : `10014` pour le bot,
`InvalidOperationException` pour le seed. Si le bot a l'ID en dur, créez l'emoji avec ce même ID :

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild("Test");
var alice = guild.Member("alice");
var general = guild.TextChannel("general");
var message = general.Message("hello", alice);

guild.Emoji("wave", id: 123456789012345678); // the line to add
general.Reaction(message, "wave:123456789012345678", alice);
```

Détail : [ADR 0017](../adr/0017-custom-emojis-and-stickers.md), § 4 et 5.
