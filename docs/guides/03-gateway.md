# Gateway : tester un bot connecté

Un vrai `GatewayClient` de NetCord se connecte au faux Discord, **en mémoire** : il s'identifie,
reçoit `READY` et les `GUILD_CREATE`, remplit son cache et appelle vos handlers. Rien ne passe par le
réseau.

Voir aussi : [démarrage](01-getting-started.md) (installation, seed, interactions),
[harnais Services](05-services.md) (modules `NetCord.Services`).

Les extraits sont repris et exécutés dans
[`samples/SampleBot.Tests/Guides/`](../../samples/SampleBot.Tests/Guides/) (à modifier en même temps
que le guide). Ils se placent dans un test xUnit v3 et utilisent ces espaces de noms :

```csharp
using Enx.NetCord.Testing;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
```

`Ct` est `TestContext.Current.CancellationToken`. Passez-le partout : le fake n'a aucun délai
d'expiration propre. Ce jeton n'est pas annulé par un simple blocage : donnez un délai de garde aux
tests asynchrones (`[Fact(Timeout = …)]`, en millisecondes). xUnit exige alors que la méthode cite
`TestContext.Current.CancellationToken` elle-même : passer par `Ct` déclenche xUnit1069, une erreur si les
avertissements sont traités comme des erreurs.

```csharp
[Fact(Timeout = 30_000)]
public async Task WaitForReadyAsync_StartedClient_Completes()
{
    var ct = TestContext.Current.CancellationToken; // not Ct: xUnit1069

    await using var discord = FakeDiscord.Create();
    using var client = discord.CreateGatewayClient();
    await client.StartAsync(cancellationToken: ct);
    await discord.Gateway.WaitForReadyAsync(client, ct);
}
```

Quand un extrait ne les crée pas lui-même, `discord`, `guild`, `alice` et `general` viennent de la
première section.

## Connecter un client et attendre qu'il soit prêt

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild("Test");
var alice = guild.Member("alice");
var general = guild.TextChannel("general");

using var client = discord.CreateGatewayClient(
    new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.MessageContent }
);
var received = new List<string>();
client.MessageCreate += message =>
{
    received.Add(message.Content);
    return default;
};

await client.StartAsync(cancellationToken: Ct);
await discord.Gateway.WaitForReadyAsync(client, Ct);
```

`CreateGatewayClient` garde la configuration de votre bot (intents, shard, cache, logger…) et remplace
le transport. Le client vous appartient : libérez-le **avant** le fake (un `using` déclaré après
`await using var discord` le fait). `client.Rest` vise le même fake.

`WaitForReadyAsync` lève `InvalidOperationException` si la session est refusée ; le message donne le
close code.

## Provoquer un event, puis `FlushAsync`

Le test agit sur le monde, par le seed ou par REST, puis attend que la Gateway soit au repos :

```csharp
general.Message("seeded", alice);
await discord.Gateway.FlushAsync(Ct);

using var rest = discord.CreateRestClient();
await rest.SendMessageAsync(general.Id, new MessageProperties { Content = "sent by REST" }, cancellationToken: Ct);
await discord.Gateway.FlushAsync(Ct);

Assert.Equal(["seeded", "sent by REST"], received);
```

`FlushAsync` est la seule barrière (`WaitForReadyAsync` fait un `FlushAsync`, puis vérifie la
session). Au retour, les changements sont dispatchés, le cache de NetCord
est à jour et les handlers qui n'attendent que le fake sont terminés. Un handler qui se suspend
vraiment (`Task.Delay`, `Task.Run`, I/O) continue après : attendez son propre signal. N'appelez pas
`FlushAsync`, `WaitForReadyAsync` ni `DispatchAsync` depuis un handler Gateway. Ce que le bot a écrit dans
un salon se lit avec [`discord.Messages`](01-getting-started.md#lire-ce-que-le-bot-a-écrit-dans-un-salon).

Le seed couvre aussi les gestes d'un tiers dans un salon (`Typing`, `EditMessage`, `DeleteMessage`,
`Reaction`, `RemoveReaction`, `Pin`), les membres (`Member`, `SetMemberRoles`, `RemoveMember`), les
rôles (`Role`), les bans (`Ban`), les [sondages](07-recipes.md#tester-les-sondages) (`Vote`, `RemoveVote`,
`EndPoll`), les réponses à un message, le vocal et la présence (ci-dessous).

### Répondre à un message

`SeededMessageOptions.ReplyTo` fait du message seedé la réponse d'un tiers à un message du même salon.
L'auteur du message visé est mentionné, sauf avec `MentionRepliedUser = false` (sauf si le contenu le
mentionne).

```csharp
var bob = guild.Member("bob");
var question = general.Message("Anyone there?", alice);

using var client = discord.CreateGatewayClient(
    new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.MessageContent }
);
Message? reply = null;
client.MessageCreate += message =>
{
    reply = message;
    return default;
};
await client.StartAsync(cancellationToken: Ct);
await discord.Gateway.WaitForReadyAsync(client, Ct);

general.Message("Yes!", bob, options: new SeededMessageOptions { ReplyTo = question });
await discord.Gateway.FlushAsync(Ct);

Assert.NotNull(reply);
Assert.Equal(MessageType.Reply, reply.Type);
Assert.Equal("Anyone there?", reply.ReferencedMessage!.Content);
Assert.Contains(reply.MentionedUsers, user => user.Id == alice);
```

### Mettre un tiers en vocal

Sur la poignée d'un salon vocal ou de stage, `Join(userId)` fait entrer un membre (ou le déplace) et
`Leave(userId)` le fait sortir. `Join` prend les réglages du membre lui-même
(`SeededVoiceStateOptions` : `SelfMute`, `SelfDeaf`) ; `guild.SetMemberMute` et `guild.SetMemberDeaf`
jouent ceux d'un modérateur, sur un membre déjà en vocal. Le bot, lui, rejoint le vocal par son propre
client.

```csharp
var lounge = guild.VoiceChannel("lounge");

using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildVoiceStates });
await client.StartAsync(cancellationToken: Ct);
await discord.Gateway.WaitForReadyAsync(client, Ct);

lounge.Join(alice, new SeededVoiceStateOptions { SelfMute = true });
guild.SetMemberDeaf(alice, true);
await discord.Gateway.FlushAsync(Ct);

var voice = client.Cache.Guilds[guild.Id].VoiceStates[alice];
Assert.Equal(lounge.Id, voice.ChannelId);
Assert.True(voice.IsSelfMuted);
Assert.True(voice.IsDeafened);

lounge.Leave(alice);
await discord.Gateway.FlushAsync(Ct);

Assert.False(client.Cache.Guilds[guild.Id].VoiceStates.ContainsKey(alice));
```

### Donner une présence à un tiers

`discord.Seed.SetPresence(userId, status, options)` remplace la présence d'un utilisateur, hors ligne
tant qu'elle n'est pas posée. `SeededPresenceOptions` donne ses activités (`SeededActivity` : nom, type,
`State`, `Details`, `Url`) et ses plateformes (`Platforms`, bureau par défaut).

Le bot doit demander l'intent privilégié `GuildPresences`, que `AllNonPrivileged` (le défaut de NetCord)
n'inclut pas. Le fake l'autorise par défaut : ne renseignez `FakeDiscordOptions.PrivilegedIntents` que
pour reproduire un [portail restreint](#intents), en y gardant alors `GuildPresences`.

```csharp
discord.Seed.SetPresence(alice, UserStatusType.Idle); // before the client starts: part of GUILD_CREATE

using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildPresences });
await client.StartAsync(cancellationToken: Ct);
await discord.Gateway.WaitForReadyAsync(client, Ct);

Assert.Equal(UserStatusType.Idle, client.Cache.Guilds[guild.Id].Presences[alice].Status);

Presence? updated = null;
client.PresenceUpdate += presence =>
{
    updated = presence;
    return default;
};

discord.Seed.SetPresence(
    alice,
    UserStatusType.Online,
    new SeededPresenceOptions { Activities = [new SeededActivity("Rocket League")], Platforms = [Platform.Mobile] }
);
await discord.Gateway.FlushAsync(Ct);

Assert.NotNull(updated);
Assert.Equal("Rocket League", updated.Activities[0].Name);
Assert.Equal(UserStatusType.Online, updated.Platform[Platform.Mobile]);
```

- La présence appartient à l'utilisateur : un `PRESENCE_UPDATE` par guilde partagée avec le bot, aux
  seules sessions qui ont l'intent. Poser la même présence ne produit rien, et rien n'expire.
- `GUILD_CREATE` porte les présences non hors ligne des membres qu'il liste : sans l'intent, ceux qui sont
  en vocal. Un `GUILD_MEMBERS_CHUNK` les porte si la demande a `Presences = true` et la session l'intent.
- L'arrivée ou le départ d'un membre en ligne ne produit pas de `PRESENCE_UPDATE` (à confirmer).
- Sont refusés (`ArgumentException`) : le bot lui-même, le statut `Invisible` (utilisez `Offline`), et
  des activités ou des plateformes pour un utilisateur hors ligne. Un utilisateur inconnu du fake lève
  `InvalidOperationException`.
- Limites : `presence.User` ne porte que l'`Id` (`Username` est donc nul). Ne sont pas modélisés : le Rich
  Presence (images, durée, groupe), l'emoji d'une activité et un statut différent par plateforme.

## Intents

Une session ne reçoit que les events de ses intents, comme sur Discord. Sans configuration, NetCord
demande `AllNonPrivileged`, donc **sans** `MessageContent` :

```csharp
using var client = discord.CreateGatewayClient(); // NetCord default: AllNonPrivileged
var received = new List<string>();
client.MessageCreate += message =>
{
    received.Add(message.Content);
    return default;
};
await client.StartAsync(cancellationToken: Ct);
await discord.Gateway.WaitForReadyAsync(client, Ct);

general.Message("hidden", alice);
general.Message($"<@{discord.ApplicationId}> visible", alice);
await discord.Gateway.FlushAsync(Ct);

Assert.Equal(["", $"<@{discord.ApplicationId}> visible"], received);
```

Sans `MessageContent`, `Content` est vide, `Embeds`, `Attachments` et `Components` sont des listes
vides et `Poll` est nul, sauf pour les messages du bot, les DM et les messages qui mentionnent le bot.

Les trois intents privilégiés (`GuildUsers`, `GuildPresences`, `MessageContent`) sont activés par
défaut. `FakeDiscordOptions.PrivilegedIntents` reproduit le réglage du Developer Portal : en demander
un non activé ferme la connexion (4014).

```csharp
await using var discord = FakeDiscord.Create(new() { PrivilegedIntents = GatewayIntents.GuildUsers });
using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.MessageContent });

await client.StartAsync(cancellationToken: Ct);
var error = await Assert.ThrowsAsync<InvalidOperationException>(() => discord.Gateway.WaitForReadyAsync(client, Ct));

Assert.Contains("4014", error.Message, StringComparison.Ordinal);
```

Sans `MessageContent` dans cette option, les réponses REST rendues au bot cachent aussi ces champs.

## Client shardé

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild("Test");

using var sharded = discord.CreateShardedGatewayClient(new() { TotalShardCount = 2, IntentsFactory = _ => GatewayIntents.Guilds });
await sharded.StartAsync(cancellationToken: Ct);
await discord.Gateway.WaitForReadyAsync(sharded, Ct);

guild.TextChannel("new");
await discord.Gateway.FlushAsync(Ct);

Assert.Equal(2, sharded.Count);
Assert.True(sharded.GetShardForGuild(guild.Id).Cache.Guilds.ContainsKey(guild.Id));
```

Sans configuration, le client a un seul shard. Laissez `MaxConcurrency` non renseigné : une valeur
inférieure au nombre de shards fait attendre NetCord cinq secondes **réelles** par lot.

## Coupures, reconnexion, session invalidée

Trois commandes simulent ce que seul le serveur peut faire. Sans argument `client`, elles visent
toutes les sessions prêtes ; un shard se vise avec `sharded[1]`.

| Commande | Ce que voit le bot |
| --- | --- |
| `Disconnect(code)`, code récupérable | `Disconnect`, reconnexion, **reprise** : même `SessionId`, events manqués rejoués, `Resume` |
| `Disconnect` avec 4005, 4007 ou 4009 | reconnexion, reprise refusée, **nouvelle session** |
| `Disconnect` avec 4004 ou 4010 à 4014 | `Disconnect` avec `Reconnect` faux ; NetCord s'arrête |
| `RequestReconnect()` (op 7) | `Close` puis `Resume` (pas `Disconnect`) : **reprise** |
| `InvalidateSession()` (op 9) | nouvel `IDENTIFY` : **nouvelle session**, rien n'est rejoué |

```csharp
var resumed = 0;
client.Resume += () =>
{
    resumed++;
    return default;
};
var session = client.SessionId;

// Lost connection: NetCord reconnects and resumes the same session.
discord.Gateway.Disconnect(DiscordGatewayCloseCode.UnknownError);
general.Message("while reconnecting", alice);
await discord.Gateway.WaitForReadyAsync(client, Ct);

Assert.Equal(session, client.SessionId);
Assert.Equal(1, resumed);
Assert.Equal(["while reconnecting"], received);

// Reconnect (opcode 7): same outcome.
discord.Gateway.RequestReconnect(client);
await discord.Gateway.FlushAsync(Ct);

Assert.Equal(session, client.SessionId);
Assert.Equal(2, resumed);

// Invalid Session (opcode 9): NetCord identifies again and gets a new session.
discord.Gateway.InvalidateSession(client: client);
await discord.Gateway.FlushAsync(Ct);

Assert.NotEqual(session, client.SessionId);
Assert.Equal(2, resumed);
```

(`client` et `received` viennent aussi de la première section, avant tout message : `received` est
vide.)

### La règle : un `FlushAsync` entre deux commandes

Les commandes rendent la main **sans attendre le client**. Appelez `FlushAsync` (ou
`WaitForReadyAsync`) après chacune, avant d'asserter et avant la suivante (exception :
[`Dispatch`](#envoyer-un-event-à-la-main-avec-dispatch)). Sinon la seconde peut ne
trouver aucune session prête (`InvalidOperationException`). Après une commande, appelez `FlushAsync`
avant de libérer le client, ou fermez-le (`CloseAsync`).

Après 4004 ou 4010 à 4014, le client est arrêté : utilisez `FlushAsync`, pas `WaitForReadyAsync` (qui
lève `InvalidOperationException`), et attendez l'event `Disconnect` par un signal du test
(`TaskCompletionSource`).

## Recevoir une interaction : `DispatchAsync`

`DispatchAsync` envoie `INTERACTION_CREATE` aux clients prêts, attend le repos de la Gateway et rend
l'`InteractionResult` :

```csharp
using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
client.InteractionCreate += async interaction =>
    await interaction.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
await client.StartAsync(cancellationToken: Ct);
await discord.Gateway.WaitForReadyAsync(client, Ct);

var result = await discord.Interactions.SlashCommand("ping", alice, general.Id).DispatchAsync(Ct);

result.ShouldHaveRespondedWithMessage(m => m.Content == "pong");
```

- Un client doit être prêt sur le shard de la guilde (shard 0 en DM) ; aucun intent n'est requis pour
  l'interaction.
- Un handler qui se suspend continue après le retour : attendez la suite avec
  `discord.Interactions.WaitForAsync`.

### Exception d'un handler

Une exception d'un handler d'interaction est relancée **telle quelle** par `DispatchAsync`, qui ne rend
alors pas de résultat. Ce que le bot a envoyé avant reste lisible par `discord.Interactions.GetResult`,
avec l'ID que le handler a reçu :

```csharp
using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
ulong interactionId = 0;
client.InteractionCreate += async interaction =>
{
    interactionId = interaction.Id;
    await interaction.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
    throw new InvalidOperationException("broken handler");
};
await client.StartAsync(cancellationToken: Ct);
await discord.Gateway.WaitForReadyAsync(client, Ct);

var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
    discord.Interactions.SlashCommand("ping", alice, general.Id).DispatchAsync(Ct)
);

Assert.Equal("broken handler", error.Message);
discord.Interactions.GetResult(interactionId).ShouldHaveRespondedWithMessage(m => m.Content == "pong");
```

- Si le handler lève après s'être vraiment suspendu, c'est `WaitForAsync`, appelé sur l'ID de
  l'interaction, qui relance l'exception. Il la vérifie avant la condition ; une condition déjà vraie
  avant que le handler lève rend le résultat sans elle. Il en va de même pour un handler **`async`** qui
  lève alors qu'un handler inscrit avant lui sur le même client est encore suspendu.
- Si plusieurs handlers ont déjà levé, l'exception est une `AggregateException`. Avec plusieurs clients prêts, la
  première réponse gagne et les handlers perdants lèvent s'ils n'attrapent pas le refus : un seul perdant
  donne sa `RestException` telle quelle, plusieurs donnent l'`AggregateException`.
- Le logger du client reçoit toujours l'exception.
- L'exception d'un handler d'un **autre** event (le `MessageCreate` de la réponse du bot, par exemple)
  n'est pas signalée, pas plus que celle d'un travail lancé sans être attendu. Exception à cette règle :
  un handler que le handler d'interaction déclenche sur son propre client, comme `Close` par
  `client.CloseAsync`. Attendez son exception avec `WaitForAsync` : la fermeture termine la session, que
  `DispatchAsync` n'attend plus.

Pour exécuter un handler sans connexion, utilisez `ExecuteAsync` ; pour des modules
`NetCord.Services`, le [harnais](05-services.md).

## Envoyer un event à la main avec `Dispatch`

`discord.Gateway.Dispatch(eventName, dataJson, guildId)` envoie aux clients un event que le test écrit
lui-même. Il sert pour ce que l'état du fake ne modélise pas (`GUILD_INTEGRATIONS_UPDATE`,
`VOICE_SERVER_UPDATE`…) : NetCord lève l'event correspondant, ou `UnknownEvent` pour un nom qu'il ne
connaît pas. (À ne pas confondre avec `DispatchAsync`, qui envoie une interaction.)

```csharp
using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildIntegrations });
var updated = new List<ulong>();
client.GuildIntegrationsUpdate += args =>
{
    updated.Add(args.GuildId);
    return default;
};
await client.StartAsync(cancellationToken: Ct);
await discord.Gateway.WaitForReadyAsync(client, Ct);

discord.Gateway.Dispatch("GUILD_INTEGRATIONS_UPDATE", $$"""{"guild_id":"{{guild.Id}}"}""", guild.Id);
await discord.Gateway.FlushAsync(Ct);

Assert.Equal([guild.Id], updated);
```

`Dispatch` rend la main sans attendre le client : appelez `FlushAsync` avant d'asserter. Plusieurs
`Dispatch` peuvent se suivre sans barrière.

Ce que `Dispatch` **ne fait pas** :

- Il ne change ni l'état ni le REST. NetCord met son cache à jour d'après l'event : pour un event que
  l'état modélise, le cache et le REST peuvent alors diverger. Préférez le seed ou le REST quand ils
  peuvent provoquer l'event.
- Il envoie `dataJson` tel quel : rien n'est vérifié contre l'event, complété ni masqué sans
  `MessageContent`, et l'adhésion du bot à la guilde n'est pas contrôlée. Si NetCord ne sait pas lire
  le payload, aucun handler n'est appelé et, au plus, le logger du client reçoit une erreur.
- Il ne lit pas `guild_id` dans le payload : `guildId` choisit le shard (shard 0 sans lui) et, pour un
  event qui existe aussi en DM, entre l'intent de guilde et celui de DM. Donnez les deux.

**Intents** : seules les sessions qui ont l'intent exigé par le nom de l'event le reçoivent, sans erreur
pour les autres. Un event sans intent, ou inconnu, atteint toutes les sessions du shard.

Ce que `Dispatch` **refuse** :

| Cas | Exception |
| --- | --- |
| `eventName` ou `dataJson` nul | `ArgumentNullException` |
| `eventName` vide ou blanc, `READY` ou `RESUMED` | `ArgumentException` |
| `dataJson` qui n'est pas un objet JSON valide, ou de plus de 63 niveaux | `ArgumentException` |
| aucun client avec une session sur le shard visé | `InvalidOperationException` |
| fake libéré | `ObjectDisposedException` |

Après `InvalidateSession`, ou un `Disconnect` en 4005, 4007 ou 4009, appelez `FlushAsync` avant
`Dispatch` : sinon l'event est perdu ou l'appel lève.

## Lire et affirmer les frames Gateway

`discord.Recorded.GatewayFrames` liste les frames (`RecordedGatewayFrame`) dans les deux sens, closes
compris, dans l'ordre où le fake les a traitées. C'est une **photographie** qui n'attend rien : prenez-la
après `await discord.Gateway.FlushAsync()`.

| Propriété | Contenu |
| --- | --- |
| `Direction` | `GatewayFrameDirection.FromClient` ou `ToClient` |
| `Opcode`, `EventName` | `op` et, pour un dispatch, `t` |
| `Data` | le `d` en `JsonElement?` |
| `ConnectionNumber`, `SessionId` | la connexion et la session, pour distinguer clients et shards |
| `IsReplay` | dispatch renvoyé à la reprise d'une session |
| `CloseCode` | le code, pour un close |

La valeur de toute propriété `token` est masquée, dans les deux sens ; un jeton écrit ailleurs (contenu
d'un message, URL) ne l'est pas.

Les assertions `ShouldHaveDispatched`, `ShouldHaveDispatchedOnce` et `ShouldNotHaveDispatched` visent ce
que le fake a envoyé, par nom d'event ; `ShouldHaveSent`, `ShouldHaveSentOnce` et `ShouldNotHaveSent` ce
que le client a envoyé, par opcode. Toutes prennent un filtre facultatif. Exemple avec un bot qui demande
les membres quand quelqu'un arrive :

```csharp
using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildUsers });
client.GuildUserAdd += user => client.RequestGuildUsersAsync(new(user.GuildId) { Query = "" }, cancellationToken: Ct);
await client.StartAsync(cancellationToken: Ct);
await discord.Gateway.WaitForReadyAsync(client, Ct);
var before = discord.Recorded.GatewayFrames.Count;

var bob = guild.Member("bob");
await discord.Gateway.FlushAsync(Ct);

var frames = discord.Recorded.GatewayFrames.Skip(before).ToList();
var added = frames.ShouldHaveDispatchedOnce("GUILD_MEMBER_ADD");
var request = frames.ShouldHaveSentOnce(GatewayOpcode.RequestGuildUsers);
frames.ShouldNotHaveDispatched("MESSAGE_CREATE");

// The fake writes IDs as strings, like Discord; NetCord writes the IDs of its commands as numbers.
Assert.Equal($"{bob}", added.Data!.Value.GetProperty("user").GetProperty("id").GetString());
Assert.Equal(guild.Id, request.Data!.Value.GetProperty("guild_id").GetUInt64());
```

- Ce sont des frames écrites ou reçues par le fake, pas des events lus par le client. Chaque session a la
  sienne ; un event exclu par les intents, ou sans client connecté, n'en produit aucune.
- Les journaux ne sont jamais remis à zéro : pour n'examiner qu'une action, notez `Count` avant, comme
  ci-dessus.
- Le nom d'event s'écrit comme dans `t` (`MESSAGE_CREATE`). Un nom mal orthographié mais bien formé ne
  correspond à rien : `ShouldNotHaveDispatched` réussit alors.
- Un opcode que seul Discord envoie (`Dispatch`, `Hello`…) est refusé par `ShouldHaveSent…`
  (`ArgumentException`).

## Ce que le bot voit

La Gateway suit les permissions du bot (rôles et [réglages de salon](07-recipes.md#permissions-par-salon)).
Le bot d'une guilde seedée est **administrateur par défaut** : il voit tout. Pour le restreindre, seedez la
guilde avec `botPermissions:` (`0` : il n'a que ce que donne `@everyone`), puis posez des
`SetPermissionOverwrite`.

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild("Test", botPermissions: 0);
var alice = guild.Member("alice");
var general = guild.TextChannel("general");
var staff = guild.TextChannel("staff");
staff.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);

using var client = discord.CreateGatewayClient(
    new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.MessageContent }
);
var received = new List<string>();
client.MessageCreate += message =>
{
    received.Add(message.Content);
    return default;
};
await client.StartAsync(cancellationToken: Ct);
await discord.Gateway.WaitForReadyAsync(client, Ct);

staff.Message("secret", alice);
general.Message("hello", alice);
await discord.Gateway.FlushAsync(Ct);

Assert.Equal(["hello"], received);
Assert.IsType<ObfuscatedGuildChannel>(client.Cache.Guilds[guild.Id].Channels[staff.Id]);

staff.RemovePermissionOverwrite(guild.Id); // CHANNEL_UPDATE: the bot sees the channel again
await discord.Gateway.FlushAsync(Ct);

Assert.IsType<TextGuildChannel>(client.Cache.Guilds[guild.Id].Channels[staff.Id]);
```

- Un salon que le bot ne voit pas arrive **masqué** (`ObfuscatedGuildChannel`, nommé `___hidden___`). REST
  l'omet de la liste des salons.
- Ses messages, réactions, épingles et saisies ne sont pas envoyés.
- Perdre ou retrouver la vue d'un salon donne un `CHANNEL_UPDATE`.
- Les bans demandent `BAN_MEMBERS` ou `VIEW_AUDIT_LOG` ; les invitations, `MANAGE_CHANNELS` dans le salon.
- Les interactions arrivent quand même, ainsi que les états vocaux et `WEBHOOKS_UPDATE`.
- `UpdateVoiceStateAsync` pour entrer dans un salon sans `CONNECT`, ou plein sans `MOVE_MEMBERS`, est
  ignoré : ni erreur ni event, l'état vocal ne change pas.

Plusieurs de ces règles restent à confirmer sur Discord (UR-210, UR-214). Détail :
[`state.md`](../technical/state.md) (« Ce que la Gateway dit au bot »).

## Limites connues

- **Pas de serveur vocal** : le fake n'envoie jamais `VOICE_SERVER_UPDATE` de lui-même.
  `GatewayClient.JoinVoiceChannelAsync` place le bot dans le salon puis lève `TimeoutException`
  (5 secondes réelles par défaut), sauf si le test envoie `VOICE_SERVER_UPDATE` par
  [`Dispatch`](#envoyer-un-event-à-la-main-avec-dispatch) après l'appel ; le `VoiceClient` rendu n'a
  alors aucun serveur où se connecter. Sans cela, utilisez `UpdateVoiceStateAsync` :

  ```csharp
  var lounge = guild.VoiceChannel("lounge"); // before the client starts

  // client: started with Guilds | GuildVoiceStates, and ready
  using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildVoiceStates });
  await client.StartAsync(cancellationToken: Ct);
  await discord.Gateway.WaitForReadyAsync(client, Ct);

  await client.UpdateVoiceStateAsync(new(guild.Id, lounge.Id), cancellationToken: Ct);
  await discord.Gateway.FlushAsync(Ct);

  Assert.Equal(lounge.Id, client.Cache.Guilds[guild.Id].VoiceStates[discord.ApplicationId].ChannelId);
  ```

- La mise à jour de présence du bot est acceptée mais ne produit aucun event.
- Des events ne sont pas encore envoyés : intégrations, droits et abonnements (`ENTITLEMENT_*`,
  `SUBSCRIPTION_*`), effets de salon vocal et `RATE_LIMITED`. Ceux du soundboard,
  `CHANNEL_INFO` et le statut ou l'heure de début d'un salon vocal sont hors périmètre. Voir la
  [matrice de parité](../parity/gateway.md). Un test peut écrire un event avec
  [`Dispatch`](#envoyer-un-event-à-la-main-avec-dispatch).
- Événements planifiés : `GUILD_SCHEDULED_EVENT_*` (intent `GuildScheduledEvents`), inscriptions comprises,
  par REST, seed et [horloge](07-recipes.md#événement-externe-et-horloge). Un événement dont le bot ne voit
  pas le salon n'envoie rien.
- Scènes : `STAGE_INSTANCE_*` (intent `Guilds`), [liées à leur événement](07-recipes.md#ouvrir-et-fermer-une-scène).
- Auto-modération : `AUTO_MODERATION_RULE_*` (intent `AutoModerationConfiguration`) et
  `AUTO_MODERATION_ACTION_EXECUTION` (intent `AutoModerationExecution`), pour un bot qui a `MANAGE_GUILD` ;
  les exécutions viennent du seul [`TriggerAutoModeration`](07-recipes.md#tester-un-bot-de-modération-automatique).
- Journal d'audit : `GUILD_AUDIT_LOG_ENTRY_CREATE` (intent `GuildModeration`), pour un bot qui a
  `VIEW_AUDIT_LOG` ; voir la [recette](07-recipes.md#tester-un-bot-de-modération-avec-le-journal-daudit).
- Emojis et stickers : `GUILD_EMOJIS_UPDATE` et `GUILD_STICKERS_UPDATE` (intent
  `GuildEmojisAndStickers`) suivent leur création, leur modification et leur suppression par REST, ainsi
  que `guild.Emoji` et `guild.Sticker`. Ils portent la liste complète de la guilde. Un emoji
  d'application n'envoie rien.
- Webhooks : `WEBHOOKS_UPDATE` (intent `GuildWebhooks`) suit leur création, leur modification et leur
  suppression par REST. La suppression d'un salon n'envoie que `CHANNEL_DELETE`, sans `WEBHOOKS_UPDATE`
  pour ses webhooks (à confirmer). Le suivi d'un salon d'annonces, qui l'envoie aussi sur Discord, n'est
  pas livré.
- Invitations : `INVITE_CREATE` et `INVITE_DELETE` (intent `GuildInvites`) suivent la création et la
  suppression par REST, suppression du salon comprise, et les [gestes du seed](07-recipes.md#savoir-qui-a-invité-qui)
  (`channel.Invite`, `guild.DeleteInvite`, épuisement par `InviteCode`). Une invitation réutilisée (même salon,
  mêmes réglages, sans `Unique = true`) ou expirée n'envoie rien. Le comportement de Discord à la réutilisation,
  à l'expiration et à la suppression du salon reste à confirmer ([parité](../parity/gateway.md)).
- Aucune limite de débit Gateway ni expiration de session dans le temps.

Un bot construit sur un host `NetCord.Hosting` se branche avec `AddFakeDiscord` : voir le
[guide Hosting](06-hosting.md).

Détail : [`docs/technical/gateway.md`](../technical/gateway.md) ; parité :
[`docs/parity/gateway.md`](../parity/gateway.md).
