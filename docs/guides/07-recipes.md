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
- [Tester les permissions](#tester-les-permissions) : [`50013`](#provoquer-un-50013-missing-permissions),
  [réglages de salon](#permissions-par-salon), [messages](#messages)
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

## Tester les permissions

Le fake calcule les permissions du bot comme Discord : rôles de la guilde, puis réglages du salon. **Par
défaut, le bot est administrateur** : un administrateur, comme le propriétaire de la guilde, ignore les
réglages de salon. Pour tester un refus, partez d'une guilde seedée avec `botPermissions` réduit (ou `0` :
le bot n'a alors que ce que donne `@everyone`).

### Provoquer un `50013 Missing Permissions`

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

### Permissions par salon

Les poignées de salon et de catégorie posent les réglages (*overwrites*) comme le ferait un administrateur :
`SetPermissionOverwrite(cible, allow, deny)` et `RemovePermissionOverwrite(cible)`. La cible est
`guild.Id` pour `@everyone`, l'ID d'un rôle ou celui d'un utilisateur (`discord.ApplicationId` pour le bot).
Un appel **remplace** tout le réglage de cette cible.

Ordre d'application, le dernier l'emportant :

1. les permissions de la guilde (`@everyone` et les rôles) ;
2. le réglage de `@everyone` dans le salon ;
3. ceux des rôles du membre, réunis : une autorisation d'un rôle l'emporte sur le refus d'un autre ;
4. celui du membre.

Dans un même réglage, `allow` l'emporte sur `deny`. Un salon créé dans une catégorie sans réglages
propres en copie ceux de la catégorie ; modifier la catégorie met à jour les salons restés **synchronisés**
(mêmes réglages qu'elle). Un salon que le bot ne voit pas (`VIEW_CHANNEL` refusé) répond `50001` et non
`50013`, de même qu'un salon vocal ou de stage sans `CONNECT`, sauf si le bot y est connecté.

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild("Test", botPermissions: 0); // the bot has what @everyone grants
var category = guild.Category("staff");
var desk = category.TextChannel("desk");
var speakers = guild.Role("speakers");
guild.SetMemberRoles(discord.ApplicationId, [speakers]);
using var rest = discord.CreateRestClient();

category.SetPermissionOverwrite(guild.Id, deny: Permissions.SendMessages); // desk is synced: it follows
var muted = await Assert.ThrowsAsync<RestException>(() =>
    rest.SendMessageAsync(desk.Id, new() { Content = "hello" }, cancellationToken: Ct)
);
Assert.Equal(50013, muted.Error!.Code);

desk.SetPermissionOverwrite(speakers, allow: Permissions.SendMessages); // a role wins over @everyone
await rest.SendMessageAsync(desk.Id, new() { Content = "hello" }, cancellationToken: Ct);

desk.SetPermissionOverwrite(discord.ApplicationId, deny: Permissions.ViewChannel); // the member comes last
var unseen = await Assert.ThrowsAsync<RestException>(() => rest.GetChannelAsync(desk.Id, cancellationToken: Ct));
Assert.Equal(50001, unseen.Error!.Code);
```

### Messages

| Il manque au bot | Ce qui se passe |
| --- | --- |
| `SEND_MESSAGES` | envoi refusé (`50013`) |
| `READ_MESSAGE_HISTORY` | réponse à un message refusée (`160002`) ; la liste des messages est **vide**, sans erreur ; lire un message précis donne `50013` |
| `MENTION_EVERYONE` | **pas d'erreur** : le message est créé, mais `@everyone`, `@here` et les rôles non mentionnables ne mentionnent personne |

Plusieurs de ces règles restent en partie à confirmer sur Discord (UR-210, UR-213).

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild("Test", botPermissions: 0);
var general = guild.TextChannel("general");
var question = general.Message("question", guild.Member("alice"));
var moderators = guild.Role("moderators"); // not mentionable
using var rest = discord.CreateRestClient();

// @everyone grants both by default.
general.SetPermissionOverwrite(guild.Id, deny: Permissions.ReadMessageHistory | Permissions.MentionEveryone);
Assert.Empty(await rest.GetMessagesAsync(general.Id).ToListAsync(Ct));

var reply = new MessageProperties { Content = "answer", MessageReference = MessageReferenceProperties.Reply(question) };
var refused = await Assert.ThrowsAsync<RestException>(() => rest.SendMessageAsync(general.Id, reply, cancellationToken: Ct));
Assert.Equal(160002, refused.Error!.Code);

var sent = await rest.SendMessageAsync(general.Id, new() { Content = $"@everyone <@&{moderators}>" }, cancellationToken: Ct);
Assert.False(sent.MentionEveryone);
Assert.Empty(sent.MentionedRoleIds);
```

Les réponses d'interaction, les followups et les messages des webhooks créés par le bot sont filtrés de la
même façon, sans erreur : mentions sans `MENTION_EVERYONE`, `tts` sans `SEND_TTS_MESSAGES` (rendu `false`).
Une interaction est jugée sur les permissions relevées au moment où elle est créée, celles de l'application
(`app_permissions`) pour les mentions ; le `tts` suit une règle un peu différente quand le bot n'est pas
membre ([`interactions.md`](../technical/interactions.md), « Permissions d'écriture »).

La Gateway tient aussi compte des permissions : les messages, réactions, épingles et saisies d'un salon que le
bot ne voit pas ne lui sont pas envoyés
([ce que le bot voit](03-gateway.md#ce-que-le-bot-voit)).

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
