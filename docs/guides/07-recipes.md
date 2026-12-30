# Recettes

Des réponses courtes à des besoins précis. Les bases (installation, seed, interactions) sont dans le
[guide de démarrage](01-getting-started.md), la connexion dans le [guide Gateway](03-gateway.md).

Les extraits sont repris et exécutés dans
[`samples/SampleBot.Tests/Guides/`](../../samples/SampleBot.Tests/Guides/) (à modifier en même temps
que le guide). Chacun se place dans un test xUnit v3, avec ces espaces de noms ; `Ct` est
`TestContext.Current.CancellationToken`.

```csharp
using Enx.NetCord.Testing;
using Microsoft.Extensions.Time.Testing; // FakeTimeProvider, package Microsoft.Extensions.TimeProvider.Testing
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
```

- [Tester une guilde Community](#tester-une-guilde-community) : salons d'annonces, de stage, média,
  [salons obligatoires (`50074`)](#salons-des-règles-et-des-mises-à-jour)
- [Tester les permissions](#tester-les-permissions) : [`50013`](#provoquer-un-50013-missing-permissions),
  [réglages de salon](#permissions-par-salon), [messages](#messages)
- [Réagir avec un emoji personnalisé](#réagir-avec-un-emoji-personnalisé)
- [Tester les fils et les forums](#tester-les-fils-et-les-forums) : [création](#créer-un-fil-ou-un-post),
  [qui voit quoi](#qui-voit-quoi), [archivage](#archivage-et-verrou), [commandes](#commande-lancée-dans-un-fil),
  [webhooks](#webhooks), [pièges](#pièges)
- [Tester les sondages](#tester-les-sondages) : [votes](#envoyer-un-sondage-et-recevoir-les-votes),
  [fin](#terminer-le-sondage-et-lire-le-résultat), [échéance](#échéance),
  [refus](#ce-qui-est-refusé)
- [Savoir qui a invité qui](#savoir-qui-a-invité-qui) : invitations, `uses`, épuisement, rôles donnés
- [Réagir au début d'un événement](#réagir-au-début-dun-événement) : inscrits,
  [événement externe et horloge](#événement-externe-et-horloge)
- [Ouvrir et fermer une scène](#ouvrir-et-fermer-une-scène) : lien avec l'événement, permissions
- [Tester un bot de modération automatique](#tester-un-bot-de-modération-automatique) : déclenchement,
  [piège de la modification](#le-piège-de-la-modification-dune-règle)
- [Tester un bot de modération avec le journal d'audit](#tester-un-bot-de-modération-avec-le-journal-daudit) :
  [raison d'un ban](#la-raison-que-le-bot-donne-à-un-ban),
  [qui a supprimé](#qui-a-supprimé-ce-message-),
  [gestes sans modérateur](#un-geste-du-seed-sans-modérateur-nécrit-rien)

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

### Salons des règles et des mises à jour

Dans une guilde `COMMUNITY`, le bot ne peut pas supprimer le salon des règles ni celui des mises à jour : il
reçoit `50074` et le salon reste. Sans `COMMUNITY`, le salon part et le réglage se vide. Le seed n'a pas de
méthode pour désigner ces salons : passez par `ModifyGuildAsync` (`RulesChannelId`,
`PublicUpdatesChannelId`), comme le ferait le bot (il lui faut `MANAGE_GUILD`).

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild("Community", features: [GuildFeatures.Community]);
var rules = guild.TextChannel("rules");
using var rest = discord.CreateRestClient();
await rest.ModifyGuildAsync(guild.Id, options => options.RulesChannelId = rules.Id, cancellationToken: Ct);

var error = await Assert.ThrowsAsync<RestException>(() => rest.DeleteChannelAsync(rules.Id, cancellationToken: Ct));
Assert.Equal(50074, error.Error!.Code);

guild.SetFeatures([]);
await rest.DeleteChannelAsync(rules.Id, cancellationToken: Ct);

Assert.Null((await rest.GetGuildAsync(guild.Id, cancellationToken: Ct)).RulesChannelId);
```

Le statut HTTP (400) et l'ordre des refus (après `50001` et `50013`) restent à confirmer sur Discord
(UR-237).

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

## Tester les fils et les forums

Plusieurs comportements des fils reposent sur des hypothèses qui restent à vérifier contre Discord
([`user-review.md`](../user-review.md), UR-204 à UR-208, UR-223, UR-228, UR-231).

### Créer un fil ou un post

Le seed crée un fil au nom d'un membre : `Thread` (public), `PrivateThread` (privé, salon texte seulement)
ou `ThreadFromMessage` (depuis un message). Dans un forum, `forum.Tag` ajoute un tag et `forum.Post` crée le
post avec son premier message, qui a le même ID que lui. La poignée `SeededThread` porte les gestes d'un
tiers : `Message`, `AddMember`, `Archive`…

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild("Test");
var alice = guild.Member("alice");
var general = guild.TextChannel("general");
var forum = guild.ForumChannel("support");
var bug = forum.Tag("bug");

var topic = general.Thread("topic", alice); // public
var staff = general.PrivateThread("staff", alice);
var post = forum.Post("Crash on startup", "It fails.", alice, options: new() { AppliedTagIds = [bug] });
topic.Message("First!", alice);
using var rest = discord.CreateRestClient();

Assert.IsType<PublicGuildThread>(await rest.GetChannelAsync(topic.Id, cancellationToken: Ct));
Assert.IsType<PrivateGuildThread>(await rest.GetChannelAsync(staff.Id, cancellationToken: Ct));
var read = Assert.IsType<PublicGuildThread>(await rest.GetChannelAsync(post.Id, cancellationToken: Ct));
Assert.Equal([bug], read.AppliedTags!);
Assert.Equal("It fails.", (await rest.GetMessageAsync(post.Id, post.Id, cancellationToken: Ct)).Content);
```

Le code testé, lui, passe par NetCord comme en production :

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild("Test");
var general = guild.TextChannel("general");
var forum = guild.ForumChannel("support");
var bug = forum.Tag("bug");
using var rest = discord.CreateRestClient();

var thread = await rest.CreateGuildThreadAsync(
    general.Id,
    new GuildThreadProperties("release notes") { ChannelType = ChannelType.PublicGuildThread },
    cancellationToken: Ct
);
var post = await rest.CreateForumGuildThreadAsync(
    forum.Id,
    new ForumGuildThreadProperties("Known issue", new ForumGuildThreadMessageProperties { Content = "Details" })
    {
        AppliedTags = [bug],
    },
    cancellationToken: Ct
);

Assert.Equal((general.Id, discord.ApplicationId), (thread.ParentId, thread.OwnerId));
Assert.Equal((forum.Id, "Details"), (post.ParentId, post.Message.Content));
Assert.Equal([bug], post.AppliedTags!);
```

### Qui voit quoi

Un fil n'a pas de réglages propres : ceux du salon parent s'appliquent, avec `SEND_MESSAGES_IN_THREADS` à la
place de `SEND_MESSAGES`.

| Le bot | Fil public | Fil privé |
| --- | --- | --- |
| administrateur (défaut) | vu | vu |
| sans `MANAGE_THREADS`, voit le parent | vu | vu s'il en est membre |
| ne voit pas le parent | non vu | non vu, même membre |

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild("Test", botPermissions: 0);
var alice = guild.Member("alice");
var general = guild.TextChannel("general");
var topic = general.Thread("topic", alice);
var staff = general.PrivateThread("staff", alice);
using var rest = discord.CreateRestClient();

var unseen = await Assert.ThrowsAsync<RestException>(() => rest.GetChannelAsync(staff.Id, cancellationToken: Ct));
Assert.Equal(50001, unseen.Error!.Code);

staff.AddMember(discord.ApplicationId);
Assert.IsType<PrivateGuildThread>(await rest.GetChannelAsync(staff.Id, cancellationToken: Ct));

general.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel); // the parent is hidden
var hidden = await Assert.ThrowsAsync<RestException>(() => rest.GetChannelAsync(topic.Id, cancellationToken: Ct));
Assert.Equal(50001, hidden.Error!.Code);
Assert.Empty(await rest.GetActiveGuildThreadsAsync(guild.Id, cancellationToken: Ct));
```

Par la Gateway, le bot n'apprend rien d'un fil qu'il ne voit pas, sauf son retrait du fil et les interactions. Quand l'accès lui revient, le fake envoie
`THREAD_LIST_SYNC` avec les fils actifs qu'il voit désormais (intent `Guilds`) :

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild("Test", botPermissions: 0);
var general = guild.TextChannel("general");
general.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);
var topic = general.Thread("topic", guild.Member("alice"));
using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
await client.StartAsync(cancellationToken: Ct);
await discord.Gateway.WaitForReadyAsync(client, Ct);
Assert.Empty(client.Cache.Guilds[guild.Id].ActiveThreads);

general.RemovePermissionOverwrite(guild.Id);
await discord.Gateway.FlushAsync(Ct);

Assert.Equal([topic.Id], client.Cache.Guilds[guild.Id].ActiveThreads.Keys);
Assert.Single(discord.Recorded.GatewayFrames, frame => frame.EventName == "THREAD_LIST_SYNC");
```

### Archivage et verrou

Le fake n'a aucun minuteur : un fil inactif est archivé **à l'opération suivante** sur un salon ou un fil de
la guilde (une lecture suffit). Un post épinglé dans son forum n'est jamais archivé pour inactivité. Son horloge par défaut est figée : fournissez un `FakeTimeProvider` et avancez-le.
Donnez-lui une date de départ récente, les IDs de Discord n'existant que depuis 2015.

| Geste dans un fil archivé | Résultat |
| --- | --- |
| envoyer un message | le fil est rouvert, son verrou est gardé |
| modifier, épingler, ajouter une réaction | `50083` |
| supprimer un message | accepté (sauf fil verrouillé, sans `MANAGE_THREADS`) |

Un fil **verrouillé**, même actif, refuse en outre à un bot sans `MANAGE_THREADS` d'envoyer, de modifier ou
d'épingler un message, et d'ajouter un membre (`160005`). Tant qu'il est actif, réactions et suppressions restent
permises.

```csharp
var clock = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
var guild = discord.Seed.Guild("Test", botPermissions: 0);
var alice = guild.Member("alice");
var thread = guild.TextChannel("general").Thread("topic", alice, options: new() { AutoArchiveDuration = 60 });
using var rest = discord.CreateRestClient();
var sent = await rest.SendMessageAsync(thread.Id, new() { Content = "v1" }, cancellationToken: Ct);

clock.Advance(TimeSpan.FromMinutes(61));
var read = Assert.IsType<PublicGuildThread>(await rest.GetChannelAsync(thread.Id, cancellationToken: Ct));
Assert.True(read.Metadata.Archived);

var edit = await Assert.ThrowsAsync<RestException>(() =>
    rest.ModifyMessageAsync(thread.Id, sent.Id, message => message.Content = "v2", cancellationToken: Ct)
);
Assert.Equal(50083, edit.Error!.Code);

await rest.SendMessageAsync(thread.Id, new() { Content = "back" }, cancellationToken: Ct); // reopens it
read = Assert.IsType<PublicGuildThread>(await rest.GetChannelAsync(thread.Id, cancellationToken: Ct));
Assert.False(read.Metadata.Archived);

thread.Archive(locked: true);
var locked = await Assert.ThrowsAsync<RestException>(() =>
    rest.SendMessageAsync(thread.Id, new() { Content = "again" }, cancellationToken: Ct)
);
Assert.Equal(160005, locked.Error!.Code);
```

### Commande lancée dans un fil

Passez l'ID du fil comme salon de l'interaction. Comme Discord ne montre pas un fil privé à qui n'en est pas
membre et n'a pas `MANAGE_THREADS`, le fake refuse alors la commande (`InvalidOperationException`) avant
d'appeler votre handler. Il refuse aussi toute interaction dans un fil archivé.

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild("Test");
var alice = guild.Member("alice");
var thread = guild.TextChannel("general").PrivateThread("staff", guild.Member("bob"));
Func<Interaction, Task> handler = async interaction =>
    await interaction.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);

var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
    discord.Interactions.SlashCommand("ping", alice, thread.Id).ExecuteAsync(handler, cancellationToken: Ct)
);
Assert.Contains($"thread.AddMember({alice})", refused.Message);

thread.AddMember(alice);
var result = await discord.Interactions.SlashCommand("ping", alice, thread.Id).ExecuteAsync(handler, cancellationToken: Ct);
Assert.Equal("pong", result.Response!.Content);
```

### Webhooks

Le webhook d'un salon écrit dans l'un de ses fils avec `threadId`. Sur un forum, `ThreadName` crée un post,
dont l'ID est celui du message envoyé. Le webhook ne devient pas membre du fil.

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild("Test");
var general = guild.TextChannel("general");
var thread = general.Thread("topic", guild.Member("alice"));
var forum = guild.ForumChannel("support");
using var rest = discord.CreateRestClient();
var hook = await rest.CreateWebhookAsync(general.Id, new("ci"), cancellationToken: Ct);
var forumHook = await rest.CreateWebhookAsync(forum.Id, new("alerts"), cancellationToken: Ct);

var inThread = await rest.ExecuteWebhookAsync(
    hook.Id,
    hook.Token,
    new WebhookMessageProperties { Content = "Build passed" },
    wait: true,
    threadId: thread.Id,
    cancellationToken: Ct
);
var post = await rest.ExecuteWebhookAsync(
    forumHook.Id,
    forumHook.Token,
    new WebhookMessageProperties { ThreadName = "Build failed", Content = "See the logs" },
    wait: true,
    cancellationToken: Ct
);

Assert.Equal(thread.Id, inThread!.ChannelId);
var created = Assert.IsType<PublicGuildThread>(await rest.GetChannelAsync(post!.ChannelId, cancellationToken: Ct));
Assert.Equal((forum.Id, "Build failed", forumHook.Id), (created.ParentId, created.Name, created.OwnerId));
```

### Pièges

- **Un dispatch de plus.** Un changement de rôle ou de réglage qui fait **gagner** au bot un salon texte,
  d'annonces, forum ou média, ou `MANAGE_THREADS`, ajoute un `THREAD_LIST_SYNC` après les events habituels, même
  si le salon n'a aucun fil. Un test qui compare la liste exacte des events reçus doit le compter.
- **`Archive()` sur un fil échu lève.** Si vous avez avancé l'horloge au-delà de sa durée, le fil s'est déjà
  archivé : `thread.Archive()` n'a plus rien à faire et lève `InvalidOperationException` (`Archive(locked: true)`
  passe, puisqu'il change le verrou). Ce choix est à confirmer (UR-224).

```csharp
var clock = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
var guild = discord.Seed.Guild("Test");
var thread = guild.TextChannel("general").Thread("topic", guild.Member("alice"), options: new() { AutoArchiveDuration = 60 });

clock.Advance(TimeSpan.FromMinutes(61));

Assert.Throws<InvalidOperationException>(() => thread.Archive());
```

Détail : [ADR 0020](../adr/0020-threads.md), [`state.md`](../technical/state.md) (« Fils »),
[ce que le bot voit](03-gateway.md#ce-que-le-bot-voit).

## Tester les sondages

Un bot ne vote pas : les votes viennent du seed. Les poignées `SeededTextChannel`, `SeededVoiceChannel`,
`SeededDMChannel` et `SeededThread` ont `Vote(messageId, answerId, userId)`, `RemoveVote` et `EndPoll`.
`answerId` vaut 1 pour la première réponse. Plusieurs détails (statuts d'erreur, ordre des events de fin)
restent à confirmer sur Discord (UR-233).

### Envoyer un sondage et recevoir les votes

Le bot demande l'intent `GuildMessagePolls` (`DirectMessagePolls` en DM) pour recevoir les votes.

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild("Test");
var (alice, bob) = (guild.Member("alice"), guild.Member("bob"));
var general = guild.TextChannel("general");
using var client = discord.CreateGatewayClient(
    new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.GuildMessagePolls }
);
var added = new List<(ulong User, int Answer)>();
var removed = new List<(ulong User, int Answer)>();
client.MessagePollVoteAdd += vote =>
{
    added.Add((vote.UserId, vote.AnswerId));
    return default;
};
client.MessagePollVoteRemove += vote =>
{
    removed.Add((vote.UserId, vote.AnswerId));
    return default;
};
await client.StartAsync(cancellationToken: Ct);
await discord.Gateway.WaitForReadyAsync(client, Ct);

var poll = await client.Rest.SendMessageAsync(
    general.Id,
    new MessageProperties { Poll = new(new() { Text = "Lunch?" }, [new(new() { Text = "Pizza" }), new(new() { Text = "Sushi" })]) },
    cancellationToken: Ct
);

general.Vote(poll.Id, 1, alice);
general.Vote(poll.Id, 2, bob);
general.RemoveVote(poll.Id, 2, bob); // single choice: remove before voting again
general.Vote(poll.Id, 1, bob);
await discord.Gateway.FlushAsync(Ct);

Assert.Equal([(alice, 1), (bob, 2), (bob, 1)], added);
Assert.Equal([(bob, 2)], removed);
var voters = await client.Rest.GetMessagePollAnswerVotersAsync(general.Id, poll.Id, 1).ToListAsync(Ct);
Assert.Equal([alice, bob], voters.Select(user => user.Id));
```

Un vote ne produit pas de `MESSAGE_UPDATE` : les comptes se relisent par REST.

### Terminer le sondage et lire le résultat

Le bot clôt **son** sondage avec `EndMessagePollAsync`. Le fake envoie alors `MESSAGE_UPDATE`, puis le
message de résultat (type `PollResult`), un `MESSAGE_CREATE`. La suite du même test :

```csharp
Message? result = null;
client.MessageCreate += message =>
{
    if (message.Type == MessageType.PollResult)
    {
        result = message;
    }

    return default;
};

var ended = await client.Rest.EndMessagePollAsync(general.Id, poll.Id, cancellationToken: Ct);
await discord.Gateway.FlushAsync(Ct);

Assert.True(ended.Poll!.Results!.IsFinalized);
Assert.Equal(2, Assert.Single(ended.Poll.Results.Answers).Count); // only the answers that have votes
Assert.NotNull(result);
Assert.Equal(poll.Id, result.MessageReference!.MessageId);
var fields = Assert.Single(result.Embeds).Fields.ToDictionary(field => field.Name, field => field.Value);
Assert.Equal("Pizza", fields["victor_answer_text"]);
Assert.Equal("2", fields["total_votes"]);

// The result message is in All, never in Sent: the bot did not write it as a message of its own.
var messages = discord.Messages.In(general.Id);
Assert.Contains(messages.All, message => message.Type == MessageType.PollResult);
messages.ShouldHaveSentOnce();
```

Le sondage d'un membre ne se clôt pas par le bot (`50005`). `EndPoll` le termine, comme le ferait son
auteur :

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild("Test");
var alice = guild.Member("alice");
var general = guild.TextChannel("general");
var theirs = general.Message("", alice, options: new() { Poll = new(new() { Text = "Ship it?" }, [new(new() { Text = "Yes" })]) });
using var rest = discord.CreateRestClient();

var refused = await Assert.ThrowsAsync<RestException>(() => rest.EndMessagePollAsync(general.Id, theirs, cancellationToken: Ct));
Assert.Equal(50005, refused.Error!.Code);

general.EndPoll(theirs);

var ended = await rest.GetMessageAsync(general.Id, theirs, cancellationToken: Ct);
Assert.True(ended.Poll!.Results!.IsFinalized);
Assert.Throws<InvalidOperationException>(() => general.Vote(theirs, 1, alice)); // the poll has ended
```

### Échéance

Le fake n'a aucun minuteur. Avancer l'horloge puis appeler `FlushAsync` **ne termine pas** un sondage échu :
il se termine au début de **l'opération suivante** sur le fake qui touche une guilde, un salon, un message ou
une interaction (une requête REST, même une lecture, un geste du seed, `discord.Messages.In`…). Avec
l'horloge par défaut, figée, aucun sondage n'échoit. Ici, le bot répond à une commande par un sondage d'une
heure :

```csharp
var clock = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
var guild = discord.Seed.Guild("Test");
var alice = guild.Member("alice");
var general = guild.TextChannel("general");
using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages });
await client.StartAsync(cancellationToken: Ct);
await discord.Gateway.WaitForReadyAsync(client, Ct);

Func<Interaction, Task> handler = interaction =>
    interaction.SendResponseAsync(
        InteractionCallback.Message(
            new() { Poll = new(new() { Text = "Lunch?" }, [new(new() { Text = "Pizza" })]) { DurationInHours = 1 } }
        ),
        cancellationToken: Ct
    );
var result = await discord.Interactions.SlashCommand("poll", alice, general.Id).ExecuteAsync(handler, cancellationToken: Ct);
var poll = result.ShouldHaveRespondedWithMessage(m => m.Poll is not null);
general.Vote(poll.Id, 1, alice);

clock.Advance(TimeSpan.FromHours(2));
await discord.Gateway.FlushAsync(Ct);
discord.Recorded.GatewayFrames.ShouldNotHaveDispatched("MESSAGE_UPDATE"); // still open

var ended = await client.Rest.GetMessageAsync(general.Id, poll.Id, cancellationToken: Ct); // ends it first
await discord.Gateway.FlushAsync(Ct);

Assert.True(ended.Poll!.Results!.IsFinalized);
discord.Recorded.GatewayFrames.ShouldHaveDispatchedOnce("MESSAGE_UPDATE");
```

### Ce qui est refusé

- **Modifier un message à sondage** : `520003`, quel que soit l'auteur, même pour un corps valide. Un bouton de ce
  message ne peut donc pas répondre par `InteractionCallback.ModifyMessage`. Le geste `EditMessage` du seed
  lève.
- **Un sondage éphémère** : `50035`, l'interaction n'a pas de réponse.
- **Voter** deux fois, pour une seconde réponse d'un choix unique, après la fin, ou avec un bot :
  `InvalidOperationException`.

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild("Test");
var alice = guild.Member("alice");
var general = guild.TextChannel("general");
using var rest = discord.CreateRestClient();
MessagePollProperties lunch = new(new() { Text = "Lunch?" }, [new(new() { Text = "Pizza" }), new(new() { Text = "Sushi" })]);
var poll = await rest.SendMessageAsync(general.Id, new() { Poll = lunch }, cancellationToken: Ct);

var edit = await Assert.ThrowsAsync<RestException>(() =>
    rest.ModifyMessageAsync(general.Id, poll.Id, message => message.Content = "edited", cancellationToken: Ct)
);
Assert.Equal(520003, edit.Error!.Code);

var ephemeral = await Assert.ThrowsAsync<RestException>(() =>
    discord
        .Interactions.SlashCommand("poll", alice, general.Id)
        .ExecuteAsync(
            interaction =>
                interaction.SendResponseAsync(
                    InteractionCallback.Message(new() { Poll = lunch, Flags = MessageFlags.Ephemeral }),
                    cancellationToken: Ct
                ),
            cancellationToken: Ct
        )
);
Assert.Equal(50035, ephemeral.Error!.Code);

general.Vote(poll.Id, 1, alice);
Assert.Throws<InvalidOperationException>(() => general.Vote(poll.Id, 2, alice)); // single choice
```

Détail : [ADR 0021](../adr/0021-polls.md), [`state.md`](../technical/state.md) (« Sondages »),
[`gateway.md`](../technical/gateway.md) (« Sondages »).

## Savoir qui a invité qui

`GUILD_MEMBER_ADD` ne dit pas par quelle invitation un membre est arrivé : le bot garde les `uses` de chaque
invitation, et cherche à l'arrivée celle qui a augmenté. NetCord expose aussi `SearchGuildUsersAsync`, dont
`GuildUserInfo.SourceInviteCode` donne ce code, mais le fake y rend `null` pour l'instant.
`channel.Invite(inviterId)` crée une invitation et rend son code,
`SeededMemberOptions.InviteCode` fait entrer un membre par elle.

Il faut au bot :

| Pour | Intent | Permission |
| --- | --- | --- |
| `GUILD_MEMBER_ADD` | `GuildUsers` (privilégié) | — |
| lire les `uses` (`GetGuildInvitesAsync`) | — | `MANAGE_GUILD` |
| `INVITE_CREATE`, `INVITE_DELETE` | `GuildInvites` | `MANAGE_CHANNELS` dans le salon |

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild("Test", botPermissions: Permissions.ManageGuild);
var (alice, bob) = (guild.Member("alice"), guild.Member("bob"));
var general = guild.TextChannel("general");
var fromAlice = general.Invite(alice);
general.Invite(bob);
using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildUsers });

// The bot under test: it remembers the uses, then looks for the invite whose uses went up.
var uses = new Dictionary<string, int>();
var invitedBy = new Dictionary<ulong, ulong>();
client.GuildUserAdd += async member =>
{
    foreach (var invite in await client.Rest.GetGuildInvitesAsync(member.GuildId, cancellationToken: Ct))
    {
        if (invite.Uses > uses.GetValueOrDefault(invite.Code))
        {
            invitedBy[member.Id] = invite.Inviter!.Id;
        }

        uses[invite.Code] = invite.Uses!.Value;
    }
};
await client.StartAsync(cancellationToken: Ct);
await discord.Gateway.WaitForReadyAsync(client, Ct);
foreach (var invite in await client.Rest.GetGuildInvitesAsync(guild.Id, cancellationToken: Ct))
{
    uses[invite.Code] = invite.Uses!.Value;
}

var carol = guild.Member("carol", options: new() { InviteCode = fromAlice });
await discord.Gateway.FlushAsync(Ct);

Assert.Equal(alice, invitedBy[carol]);
```

Dans un test à plusieurs arrivées, appelez `FlushAsync` entre deux : sinon le premier handler voit déjà les
deux hausses.

`INVITE_CREATE` annonce toujours `uses: 0`, même pour une invitation seedée déjà utilisée
(`SeededInviteOptions.Uses`) : lisez les `uses` par REST.

### Invitation épuisée ou révoquée

Le membre qui prend la dernière utilisation (`MaxUses`) supprime l'invitation : le bot reçoit
`INVITE_DELETE` **puis** `GUILD_MEMBER_ADD` (à confirmer, UR-230). L'invitation n'est alors plus dans la liste,
et comparer les `uses` ne suffit plus : gardez celle que `INVITE_DELETE` vient d'annoncer. Cet event ne porte
que le code, le salon et la guilde : le bot doit aussi garder l'inviteur de chaque code. `guild.DeleteInvite`
révoque une invitation comme le ferait un modérateur, et envoie le même event : `INVITE_DELETE` ne prouve donc
pas une arrivée.

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild("Test", botPermissions: Permissions.ManageGuild | Permissions.ManageChannels);
var alice = guild.Member("alice");
var general = guild.TextChannel("general");
var single = general.Invite(alice, new SeededInviteOptions { MaxUses = 1 });
var other = general.Invite(alice);
using var client = discord.CreateGatewayClient(
    new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildUsers | GatewayIntents.GuildInvites }
);
var events = new List<string>();
client.InviteDelete += invite =>
{
    events.Add($"delete {invite.InviteCode}");
    return default;
};
client.GuildUserAdd += member =>
{
    events.Add("join");
    return default;
};
await client.StartAsync(cancellationToken: Ct);
await discord.Gateway.WaitForReadyAsync(client, Ct);

guild.Member("bob", options: new() { InviteCode = single });
await discord.Gateway.FlushAsync(Ct);

Assert.Equal([$"delete {single}", "join"], events);
var left = await client.Rest.GetGuildInvitesAsync(guild.Id, cancellationToken: Ct);
Assert.Equal([other], left.Select(invite => invite.Code));

guild.DeleteInvite(other);
await discord.Gateway.FlushAsync(Ct);

Assert.Equal($"delete {other}", events[^1]);
```

### Invitation qui donne des rôles

Une invitation peut donner des rôles à qui entre par elle. Le bot la crée avec
`InviteProperties.RoleIds` (`role_ids`) ; `SeededInviteOptions` n'en a pas. En plus de
`CREATE_INSTANT_INVITE` dans le salon, il lui faut `MANAGE_ROLES` dans la guilde, et chaque rôle doit être
sous son rôle le plus haut : sinon `50013`.

Le membre seedé avec `InviteCode` a ces rôles dès `GUILD_MEMBER_ADD`, sans `GUILD_MEMBER_UPDATE`.
`INVITE_CREATE` les annonce dans `role_ids` (`Invite.RoleIds` chez NetCord), absent si l'invitation n'en donne
aucun.

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild(
    "Test",
    botPermissions: Permissions.CreateInstantInvite | Permissions.ManageRoles | Permissions.ManageChannels
);
var player = guild.Role("player");
var general = guild.TextChannel("general");
using var client = discord.CreateGatewayClient(
    new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildUsers | GatewayIntents.GuildInvites }
);
IReadOnlyList<ulong>? announced = null;
client.InviteCreate += invite =>
{
    announced = invite.RoleIds;
    return default;
};
IReadOnlyList<ulong>? joined = null;
client.GuildUserAdd += member =>
{
    joined = member.RoleIds;
    return default;
};
await client.StartAsync(cancellationToken: Ct);
await discord.Gateway.WaitForReadyAsync(client, Ct);

var invite = await client.Rest.CreateGuildChannelInviteAsync(
    general.Id,
    new InviteProperties { RoleIds = [player] },
    cancellationToken: Ct
);
guild.Member("bob", options: new() { InviteCode = invite.Code });
await discord.Gateway.FlushAsync(Ct);

Assert.Equal([player], announced!);
Assert.Equal([player], joined!);
```

La hiérarchie des rôles et `MANAGE_ROLES` jugé dans la guilde (UR-216), les rôles dès l'arrivée et l'absence
de `role_ids` sans rôle (UR-230) restent à confirmer sur Discord.

Détail : [`state.md`](../technical/state.md) (« Invitations par le seed »),
[`gateway.md`](../technical/gateway.md) (« Invitations »).

## Réagir au début d'un événement

Le seed joue les membres : `voice.ScheduledEvent` (salon vocal ou de stage) ou `guild.ScheduledEvent` (lieu
externe) crée l'événement, `guild.SubscribeToScheduledEvent` inscrit un membre, `guild.StartScheduledEvent`
le démarre. Le bot demande l'intent `GuildScheduledEvents` (non privilégié).

Le début arrive par `GUILD_SCHEDULED_EVENT_UPDATE` au statut `Active`. Toute autre modification d'un
événement en cours envoie le même event : retenez les événements déjà annoncés.

```csharp
var clock = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
var guild = discord.Seed.Guild("Test");
var (alice, bob) = (guild.Member("alice"), guild.Member("bob"));
var lounge = guild.VoiceChannel("lounge");
var general = guild.TextChannel("general");
using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildScheduledEvents });

// The bot under test: it mentions the subscribers when an event starts.
var announced = new HashSet<ulong>();
client.GuildScheduledEventUpdate += async item =>
{
    if (item.Status != GuildScheduledEventStatus.Active || !announced.Add(item.Id))
    {
        return;
    }

    var mentions = new List<string>();
    await foreach (var subscriber in client.Rest.GetGuildScheduledEventUsersAsync(item.GuildId, item.Id).WithCancellation(Ct))
    {
        mentions.Add($"<@{subscriber.User.Id}>");
    }

    await client.Rest.SendMessageAsync(
        general.Id,
        new() { Content = $"{item.Name} starts: {string.Join(' ', mentions)}" },
        cancellationToken: Ct
    );
};
await client.StartAsync(cancellationToken: Ct);
await discord.Gateway.WaitForReadyAsync(client, Ct);

var night = lounge.ScheduledEvent("Game night", alice, clock.GetUtcNow().AddHours(1));
guild.SubscribeToScheduledEvent(night, alice);
guild.SubscribeToScheduledEvent(night, bob);
guild.StartScheduledEvent(night);
await discord.Gateway.FlushAsync(Ct);

Assert.Equal($"Game night starts: <@{alice}> <@{bob}>", Assert.Single(discord.Messages.In(general.Id).Sent).Content);
```

Le fake rend toujours `Creator`, mais il peut être absent sur Discord : ne le déréférencez pas sans test.
Discord ne le donne pas pour un événement créé avant le 25 octobre 2021 ; son absence quand le créateur est
parti reste à confirmer (UR-239).

### Événement externe et horloge

Un événement externe démarre seul à son heure, puis se termine à sa fin. Un événement vocal ou de stage ne
démarre jamais seul. Comme pour les sondages, avancer l'horloge ne suffit pas : la requête ou le geste du
seed **suivant** fait passer le statut, et envoie alors l'event aux clients connectés.

Discord termine aussi, de lui-même, un événement vocal ou de stage en cours dont le salon reste vide quelques
minutes, et annule un événement non commencé quelques heures après son heure. Le fake ne fait ni l'un ni
l'autre : jouez ces cas avec `guild.EndScheduledEvent` et `guild.CancelScheduledEvent`.

```csharp
var clock = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
var guild = discord.Seed.Guild("Test");
var picnic = guild.ScheduledEvent(
    "Picnic",
    guild.Member("alice"),
    "The park",
    clock.GetUtcNow().AddHours(1),
    clock.GetUtcNow().AddHours(3)
);
using var rest = discord.CreateRestClient();

clock.Advance(TimeSpan.FromHours(1));
var started = await rest.GetGuildScheduledEventAsync(guild.Id, picnic, cancellationToken: Ct);

Assert.Equal(GuildScheduledEventStatus.Active, started.Status);
```

`ModifyGuildScheduledEventAsync` ne peut pas faire passer un événement vocal ou de stage en externe :
Discord demande `channel_id: null`, que NetCord n'envoie jamais. Le fake répond `50035` ; créez plutôt un
nouvel événement (à confirmer, UR-239).

Détail : [`state.md`](../technical/state.md) et [`rest-validation.md`](../technical/rest-validation.md)
(« Événements planifiés, stages et auto-modération »).

## Ouvrir et fermer une scène

Une scène et son événement de stage vont ensemble :

| Geste (bot ou seed) | Effet |
| --- | --- |
| démarrer l'événement | la scène s'ouvre, avec le nom de l'événement pour sujet |
| terminer ou supprimer l'événement | la scène se ferme |
| fermer la scène | l'événement est terminé |

Sans événement, le bot ouvre une scène avec `CreateStageInstanceAsync`, un membre avec `stage.OpenStage(topic)`.
Discord ferme une scène restée quelques minutes sans orateur. Le fake ne le fait pas : jouez ce cas avec
`stage.CloseStage()`.

Ouvrir, modifier ou fermer une scène demande au bot d'en être **modérateur** dans le salon : `MANAGE_CHANNELS`,
`MUTE_MEMBERS` et `MOVE_MEMBERS` (sinon `50013`). Démarrer l'événement d'un autre par
`ModifyGuildScheduledEventAsync` demande en plus `MANAGE_EVENTS`.

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild(
    "Test",
    botPermissions: Permissions.ViewChannel
        | Permissions.Connect
        | Permissions.ManageChannels
        | Permissions.MuteUsers
        | Permissions.MoveUsers
        | Permissions.ManageEvents
);
var stage = guild.StageChannel("stage");
var talk = stage.ScheduledEvent("Town hall", guild.Member("alice"), new DateTimeOffset(2030, 1, 1, 20, 0, 0, TimeSpan.Zero));
using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildScheduledEvents });
await client.StartAsync(cancellationToken: Ct);
await discord.Gateway.WaitForReadyAsync(client, Ct);

await client.Rest.ModifyGuildScheduledEventAsync(
    guild.Id,
    talk,
    options => options.Status = GuildScheduledEventStatus.Active,
    cancellationToken: Ct
);
await discord.Gateway.FlushAsync(Ct);
Assert.Equal("Town hall", Assert.Single(client.Cache.Guilds[guild.Id].StageInstances.Values).Topic);

await client.Rest.DeleteStageInstanceAsync(stage.Id, cancellationToken: Ct);
await discord.Gateway.FlushAsync(Ct);

Assert.Empty(client.Cache.Guilds[guild.Id].StageInstances);
var ended = await client.Rest.GetGuildScheduledEventAsync(guild.Id, talk, cancellationToken: Ct);
Assert.Equal(GuildScheduledEventStatus.Completed, ended.Status);
```

Les events `STAGE_INSTANCE_*` arrivent avec l'intent `Guilds`. Les effets du tableau ci-dessus et l'ordre des
events (la scène d'abord) restent à confirmer sur Discord (UR-240).

Détail : [`state.md`](../technical/state.md) et [`gateway.md`](../technical/gateway.md)
(« Événements planifiés, stages et auto-modération »).

## Tester un bot de modération automatique

**Le fake ne juge aucun contenu.** Le test dit quand une règle se déclenche, avec `TriggerAutoModeration` sur
un salon texte, vocal ou un fil. Il ne vérifie pas que le texte correspond à la règle :

- une règle mal écrite (mot, joker, regex invalide) n'est pas détectée ;
- un message envoyé par le bot n'est jamais bloqué ;
- pour tester la réaction du bot à un refus, injectez l'erreur `200000` avec `discord.Rest.Intercept`.

Le geste rend l'ID du message, ou `null` si la règle le bloque. Les règles et leurs events demandent au bot
`MANAGE_GUILD` (« Gérer le serveur »). Intents : `AutoModerationConfiguration` pour les règles,
`AutoModerationExecution` pour les déclenchements ; sans `MessageContent`, leur `content` est vide, sauf si le
message mentionne le bot (à confirmer, UR-241).

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild("Test"); // the bot is an administrator
var alice = guild.Member("alice");
var general = guild.TextChannel("general");
var log = guild.TextChannel("mod-log");
using var client = discord.CreateGatewayClient(
    new()
    {
        Intents =
            GatewayIntents.Guilds
            | GatewayIntents.GuildMessages
            | GatewayIntents.MessageContent
            | GatewayIntents.AutoModerationExecution,
    }
);
var executed = new List<AutoModerationActionType>();
client.AutoModerationActionExecution += execution =>
{
    executed.Add(execution.Action.Type);
    return default;
};
await client.StartAsync(cancellationToken: Ct);
await discord.Gateway.WaitForReadyAsync(client, Ct);

var rule = await client.Rest.CreateAutoModerationRuleAsync(
    guild.Id,
    new(
        "No spoilers",
        AutoModerationRuleEventType.MessageSend,
        AutoModerationRuleTriggerType.Keyword,
        [
            new(AutoModerationActionType.BlockMessage),
            new(AutoModerationActionType.SendAlertMessage) { Metadata = new() { ChannelId = log.Id } },
        ]
    )
    {
        Enabled = true,
        TriggerMetadata = new() { KeywordFilter = ["*spoiler*"] },
    },
    cancellationToken: Ct
);

var message = general.TriggerAutoModeration(rule.Id, "a big spoiler", alice, matchedKeyword: "*spoiler*");
await discord.Gateway.FlushAsync(Ct);

Assert.Null(message); // blocked
Assert.Equal([AutoModerationActionType.BlockMessage, AutoModerationActionType.SendAlertMessage], executed);
Assert.Equal(MessageType.AutoModerationAction, Assert.Single(discord.Messages.In(log.Id).All).Type);

using var blocked = discord.Rest.Intercept(
    "POST /channels/{channel_id}/messages",
    RestEffect.Error(HttpStatusCode.BadRequest, 200000)
);
var error = await Assert.ThrowsAsync<RestException>(() =>
    client.Rest.SendMessageAsync(general.Id, new() { Content = "a spoiler" }, cancellationToken: Ct)
);
Assert.Equal(200000, error.Error!.Code);
```

Cet extrait demande en plus `using System.Net;` (`HttpStatusCode`) et `using Enx.NetCord.Testing.Rest;`
(`RestEffect`). L'ordre des events d'un déclenchement et le statut 400 du refus restent à confirmer sur
Discord (UR-241).

### Le piège de la modification d'une règle

NetCord envoie toujours **tous** les paramètres de déclenchement, et `trigger_metadata` remplace l'ensemble.
Changer la seule limite de mentions envoie donc `mention_raid_protection_enabled: false` : la protection
anti-raid est désactivée, sans doute sur Discord aussi (à confirmer, UR-241). Renvoyez tous les paramètres à
conserver.

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild("Test");
using var rest = discord.CreateRestClient();
var rule = await rest.CreateAutoModerationRuleAsync(
    guild.Id,
    new(
        "Mentions",
        AutoModerationRuleEventType.MessageSend,
        AutoModerationRuleTriggerType.MentionSpam,
        [new(AutoModerationActionType.BlockMessage)]
    )
    {
        TriggerMetadata = new() { MentionTotalLimit = 5, MentionRaidProtectionEnabled = true },
    },
    cancellationToken: Ct
);
Assert.True(rule.TriggerMetadata.MentionRaidProtectionEnabled);

var modified = await rest.ModifyAutoModerationRuleAsync(
    guild.Id,
    rule.Id,
    options => options.TriggerMetadata = new() { MentionTotalLimit = 10 },
    cancellationToken: Ct
);

Assert.False(modified.TriggerMetadata.MentionRaidProtectionEnabled);
```

Détail : [ADR 0022](../adr/0022-scheduled-events-stages-auto-moderation.md),
[`rest-validation.md`](../technical/rest-validation.md) (« Événements planifiés, stages et auto-modération »).

## Tester un bot de modération avec le journal d'audit

Le journal d'audit enregistre qui a fait quoi. Le bot le lit avec `GetGuildAuditLogAsync`, ou reçoit chaque
nouvelle entrée par `GuildAuditLogEntryCreate` (intent `GuildModeration`, non privilégié). Dans les deux cas
il lui faut la permission `VIEW_AUDIT_LOG` : sans elle, la lecture répond `50013` et aucun event n'arrive.

**Ce qui est journalisé** pour l'instant : expulsion, ban et levée de ban ; pseudo, rôles, timeout, sourdine
(micro et casque), déplacement et déconnexion vocale d'un membre ; suppression (simple ou en masse), épinglage et désépinglage de messages.
La guilde, les salons, les rôles eux-mêmes, les invitations, webhooks, emojis, stickers, fils, événements,
scènes et règles d'auto-modération ne le sont pas encore.

### La raison que le bot donne à un ban

La raison passe par `AuditLogReason`, dans les propriétés de la requête :

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild("Test", botPermissions: Permissions.BanUsers | Permissions.ViewAuditLog);
var alice = guild.Member("alice");
using var rest = discord.CreateRestClient();

await rest.BanGuildUserAsync(guild.Id, alice, properties: new() { AuditLogReason = "raid" }, cancellationToken: Ct);

var entry = await rest.GetGuildAuditLogAsync(guild.Id).SingleAsync(Ct);
Assert.Equal(AuditLogEvent.GuildUserBanAdd, entry.ActionType);
Assert.Equal(discord.ApplicationId, entry.UserId); // who did it
Assert.Equal(alice, entry.TargetId); // to whom
Assert.Equal("raid", entry.Reason);
```

Une raison de plus de 512 caractères est refusée (`50035`) sur les écritures du bot, hors routes à jeton
(webhooks et interactions).

### Qui a supprimé ce message ?

`MESSAGE_DELETE` ne dit pas qui a supprimé : l'entrée du journal le dit. Côté test, le seed joue le
modérateur avec `moderatorId` (un membre de la guilde) et, au besoin, `reason`.

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild(
    "Test",
    botPermissions: Permissions.ViewChannel | Permissions.SendMessages | Permissions.ViewAuditLog
);
var (moderator, alice) = (guild.Member("moderator"), guild.Member("alice"));
var general = guild.TextChannel("general");
var log = guild.TextChannel("mod-log");
using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildModeration });

// The bot under test: it reports who deleted a message.
client.GuildAuditLogEntryCreate += async entry =>
{
    if (entry.ActionType != AuditLogEvent.MessageDelete)
    {
        return;
    }

    await client.Rest.SendMessageAsync(
        log.Id,
        new() { Content = $"<@{entry.UserId}> deleted a message of <@{entry.TargetId}>: {entry.Reason}" },
        cancellationToken: Ct
    );
};
await client.StartAsync(cancellationToken: Ct);
await discord.Gateway.WaitForReadyAsync(client, Ct);

// Deleted by its author: no entry.
general.DeleteMessage(general.Message("typo", alice), alice);

// Two deletions by a moderator, close together: a single entry, and a single event.
general.DeleteMessage(general.Message("buy now", alice), moderator, "spam");
general.DeleteMessage(general.Message("buy now!", alice), moderator, "spam");
await discord.Gateway.FlushAsync(Ct);

var report = Assert.Single(discord.Messages.In(log.Id).Sent);
Assert.Equal($"<@{moderator}> deleted a message of <@{alice}>: spam", report.Content);

var entry = await client.Rest.GetGuildAuditLogAsync(guild.Id).SingleAsync(Ct);
Assert.Equal(2, entry.Options!.Count);
```

Les suppressions du même auteur par le même modérateur, dans le même salon et à moins de cinq minutes de la
création de l'entrée, sont réunies : aucun nouvel event, seul `count` augmente, à relire par REST, et l'entrée
garde la raison de la première suppression. Un bot qui compte les suppressions ne doit donc pas compter les
events.

Un geste sans effet (ban répété, pseudo identique) n'écrit rien non plus.

Un message supprimé par son auteur n'écrit rien : l'absence d'entrée ne désigne donc pas l'auteur à coup sûr
sur Discord, où l'entrée peut aussi arriver en retard. Dans le fake, elle est lisible dès le premier event
du geste.

### Un geste du seed sans modérateur n'écrit rien

**Différence avec Discord** : Discord écrit une entrée pour tout ban ou toute expulsion. Le fake n'en écrit
une que si le geste nomme son auteur, **ban compris**. Pour tester la réaction du bot, passez `moderatorId`.

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild("Test");
var (moderator, alice, bob) = (guild.Member("moderator"), guild.Member("alice"), guild.Member("bob"));
using var rest = discord.CreateRestClient();

guild.Ban(alice, "spam"); // banned, but nothing in the audit log
guild.Ban(bob, "raid", moderator);

Assert.Equal("spam", (await rest.GetGuildBanAsync(guild.Id, alice, cancellationToken: Ct)).Reason);
var entry = await rest.GetGuildAuditLogAsync(guild.Id).SingleAsync(Ct);
Assert.Equal(moderator, entry.UserId);
Assert.Equal(bob, entry.TargetId);
Assert.Equal("raid", entry.Reason);
```

La règle vaut pour `RemoveMember` (qui, sans modérateur, est un départ), `SetMemberRoles`,
`SetMemberNickname`, `SetMemberTimeout`, `SetMemberMute`, `SetMemberDeaf` et `DeleteMessage`, ainsi que pour
les builders du seed. `Pin` écrit son entrée, car il nomme déjà son auteur. Un DM n'a pas de journal.

Les gestes qui prennent `moderatorId` lèvent une exception pour un modérateur qui n'est pas membre de la guilde, pour une `reason` de
plus de 512 caractères et pour une `reason` sans `moderatorId` (sauf `Ban`, qui la garde sur le ban).

La lecture et la raison (UR-243), les cibles, les silences et la fusion (UR-244) et l'ordre des events
(UR-245) restent à confirmer sur Discord.

Détail : [ADR 0023](../adr/0023-audit-log.md), [`state.md`](../technical/state.md),
[`rest-validation.md`](../technical/rest-validation.md) et [`gateway.md`](../technical/gateway.md)
(« Journal d'audit »).
