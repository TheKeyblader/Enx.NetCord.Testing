# 0004 — Façade FakeDiscord, seed, journal et création des clients

- **Statut** : Acceptée
- **Date** : 2026-11-26
- **Auteur** : agent `architect`
- **Tâches liées** : M1-ADR-04, M1-ADR-03, M1-02, M1-04, M2-ADR-07, M3-ADR-09, M5-ADR-10 ;
  amendement 04B : M1-ADR-04B, M1-REST-02 à M1-REST-09, M2-01, M2-07, M2-08, M2-10, M2-11,
  M3-ADR-09, M3-02, M3-03, M3-06 ; ajoutées à la roadmap : M1-05, M1-REST-10, M2-13, PAR-ERR-02, PAR-GW-01 ;
  amendements 04D, 04E et 05C : M1-ADR-04D, M1-ADR-04E, M1-REST-05C, M1-REST-05, M1-REST-07, M1-REST-09,
  M1-REST-10, M2-10, M3-ADR-09, M3-02, M3-03, M4-REST-05 ; à ajouter à la roadmap : M1-06
- **Amendements** :
  - [04B — Adhésion du bot aux guildes seedées](#amendement-04b--adhésion-du-bot-aux-guildes-seedées)
    (**Accepté**, 2026-11-28)
  - [04D — Propriétaire des guildes seedées](#amendement-04d--propriétaire-des-guildes-seedées)
    (**Accepté**, 2026-12-02)
  - [04E — Seed d'un ban](#amendement-04e--seed-dun-ban) (**Accepté**, 2026-12-02)
  - [05C — Seed d'un message épinglé](#amendement-05c--seed-dun-message-épinglé) (**Accepté**, 2026-12-02)

## Contexte

Un test doit pouvoir créer un salon, donner son ID au bot et relire ce que le bot a envoyé,
sans connaître le routeur ni construire un `JsonModel`. Deux exemples du dépôt divergent :
dans `vision.md`, `TextChannel("welcome", out var welcome)` renvoie la guilde ; dans
l'[ADR 0003](0003-state-model-and-concurrency.md), `TextChannel("general")` renvoie le salon.
Il faut aussi distinguer deux questions : « Ce message existe-t-il ? » (état, lisible par
REST) et « Le bot a-t-il tenté ce POST ? » (journal, même en cas d'échec).

Seams **publics** vérifiés dans `netcord`, tag `1.0.0-beta.30` @ `bb5f4e13` :

- `NetCord.Rest.RestClient(IToken token, RestClientConfiguration? configuration = null)`,
  dans `NetCord/Rest/RestClient.cs`. `RestClientConfiguration` a
  `IRestRequestHandler? RequestHandler { get; init; }` et `string? Hostname { get; init; }`,
  **pas de propriété `Token`** (`NetCord/Rest/RestClientConfiguration.cs`).
- `NetCord.BotToken(string token)` parse l'ID du premier segment et fournit `Id` et
  `HttpHeaderValue` (`NetCord/IToken.cs`). Le client appelle `AddDefaultHeader` pour
  `User-Agent` et `Authorization`. `NetCord.Rest.IRestRequestHandler : IDisposable` expose
  `void AddDefaultHeader(string name, IEnumerable<string> values)` et
  `Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken = default)`
  (`NetCord/Rest/IRestRequestHandler.cs`). `RestClient.Dispose()` dispose son handler.
- `NetCord.Gateway.GatewayClient(IEntityToken token, GatewayClientConfiguration? configuration = null)`
  crée son propre client REST. `GatewayClientConfiguration` expose en `init`
  `RestClientConfiguration? RestClientConfiguration`, `IWebSocketConnectionProvider? WebSocketConnectionProvider`,
  `IGatewayCompression? Compression` et `string? Hostname`
  (`NetCord/Gateway/{GatewayClient,GatewayClientConfiguration}.cs`).

Le temps d'un Snowflake se déduit de ses 42 bits hauts (`discord-api-docs` @ `62ab2d50`,
`developers/reference.mdx`). C'est observable : la liste accepte `before`
(`discord-api-spec` @ `65423001`, `specs/openapi.json`) et la suppression multiple refuse
un message de plus de deux semaines (`developers/resources/message.mdx`, erreur `50034`).

## Options

### Option A — Fabrique et seed qui renvoie la ressource créée

`var channel = discord.Seed.Guild("Test").TextChannel("general");` La lecture va du parent
vers l'enfant ; pour créer deux salons frères, on nomme la guilde une fois. Le test conserve
des IDs ou des poignées vers le fake, jamais ses entités. Le client est un vrai `RestClient`.

### Option B — Builder de scénario qui conserve le parent

`var guild = discord.Seed.Guild("Test").TextChannel("general", out var general);`
Les fratries se déclarent en une chaîne. Mais pour envoyer un message, il faut changer de
variable ; ajouter les deux formes pérenniserait deux conventions pour chaque relation.
Un builder différé avec `Build()` ajouterait de plus un instant où l'ID existe sans que le
salon soit lisible par le bot.

## Décision

**Option A.** `Create` crée immédiatement l'état de l'ADR 0003, l'identité du bot et son
application. Chaque fake possède ses réservations d'IDs, ses transports et son journal ;
deux fakes peuvent produire les mêmes IDs sans jamais partager les objets correspondants.
Les dépendances injectées restent la propriété du test. Pas de singleton, de conteneur DI
ni de dépendance à un framework d'assertion.

**Identité et clients.** L'application et l'utilisateur bot partagent **un** ID.
Si le test fournit un token brut de test, `new BotToken(raw)` doit l'accepter et son ID non
nul fait foi ; `ApplicationId`, si renseigné, doit lui être égal. Un ID nul ou un désaccord
est une erreur d'argument de `Create`. Sans token, prendre `ApplicationId` ou allouer un ID
selon l'ADR 0003, puis construire un token synthétique : base64 sans padding des chiffres
ASCII invariants de l'ID, suivi de `.fake.test`. Pas de secret nécessaire, pas de hasard.
L'ID fourni est réservé comme un ID explicite, une seule fois pour le couple bot/application.

Chaque `CreateRestClient()` équivaut, pour le branchement, à
`new RestClient(botToken, new RestClientConfiguration { Hostname = "fake.discord.test", RequestHandler = handler, RateLimitManager = noWaitRateLimitManager })`
— le gestionnaire interne sans attente exigé par l'[ADR 0005](0005-rest-routing-and-pipeline.md),
sans lequel le limiteur global par défaut de NetCord peut dormir en temps réel **avant** l'appel
au handler, hors de l'horloge virtuelle. Le hostname ne coupe **pas** le réseau : c'est le
handler en mémoire, sans repli HTTP, qui le garantit. Le handler **et** le gestionnaire sont
**neufs par client** (`RestClient.Dispose()` libère les deux) ; seuls le routeur, l'état et le
journal sont partagés. `Logger` et `DefaultRequestProperties` sur `CreateRestClient()` restent
des extensions futures possibles, non exposées en M1 pour garder une fabrique sans paramètre.
L'appelant dispose le client, sans fermer le fake ni invalider un autre client. `DisposeAsync`
du fake est idempotent, ferme
son transport et interdit toute nouvelle opération de seed, lecture du journal, création
de client ou requête via un ancien client (`ObjectDisposedException`). Une valeur déjà
détachée reste lisible. Les tests terminent leurs requêtes avant de disposer le fake.

Pas de fabrique Gateway incomplète en M1 : **M3-ADR-09** fixera la signature avec intents,
shards et cycle de vie. Elle devra brancher *aussi* le REST du client Gateway sur ce fake —
donc le handler **et** le gestionnaire sans attente via `RestClientConfiguration` — et
remplacer le WebSocket et la compression ; changer le hostname seul est insuffisant.
M5-ADR-10 réutilisera le même branchement, gestionnaire compris, et la même identité pour
Hosting.

> **Amendée par l'[ADR 0008](0008-services-harness.md), § 2 (2026-11-28).** Le harnais Services
> a besoin d'un `GatewayClient` dès M2 : `FakeDiscord.CreateGatewayClient()` existe sans
> paramètre, avec le branchement REST décrit ci-dessus et un WebSocket qui refuse de se
> connecter jusqu'à M3-01. Intents, shards et démarrage restent à M3-ADR-09.

**Seed immédiat.** Un appel réussi vaut un commit dans `FakeDiscordState` (ADR 0003), avec
les mêmes règles de notification qu'une mutation d'état, sans requête REST fictive. `Guild`
crée aussi `@everyone`. Seules la guilde et le salon ont besoin de méthodes enfants : leurs
poignées gardent le fake et un ID, pas une ligne d'état mutable. Les feuilles renvoient un
`ulong` directement utilisable par NetCord. Le membre n'a pas d'ID propre : `Member("alice")`
crée l'utilisatrice et son adhésion atomiquement, `Member(userId)` inscrit une utilisatrice
existante. Les références numériques sont résolues dans **ce** fake ; un nombre seul ne
prouve pas sa provenance. Parent supprimé, référence absente, double adhésion : échec avant
commit (`InvalidOperationException`), sans modification ni notification.

> **Amendement 04B (accepté, 2026-11-28).** `Guild` inscrit aussi le bot du fake, dans le même
> commit, sauf `withBot: false`. Voir [la section en fin de document](#amendement-04b--adhésion-du-bot-aux-guildes-seedées).

> **Étendue par l'[ADR 0013](0013-channel-hierarchy-and-types.md), § 6 (2026-11-28).** Le seed
> crée aussi des catégories (`guild.Category("Lobby")`, puis `lobby.TextChannel("general")`) et
> des salons d'annonces, vocaux, stage et forum. Tout salon rend une poignée, y compris ceux qui
> n'ont pas encore de méthode enfant, et les méthodes de salon acceptent un
> `SeededChannelOptions` facultatif. `TextChannel(name, id)` reste valable tel quel.

> **Étendue par l'[ADR 0014](0014-private-channels-dm-and-group-dm.md), § 3 (acceptée, 2026-11-28).**
> Le seed crée aussi les salons privés : `Seed.DMChannel(userId)` ouvre le DM du bot avec un
> utilisateur, `Seed.GroupDMChannel(recipients, name)` crée un group DM dont le bot est
> propriétaire. Les deux rendent une poignée `SeededDMChannel` (messages et réactions).

> **Amendements 04D, 04E et 05C (acceptés, 2026-12-02).** Toute guilde seedée a un propriétaire,
> membre de la guilde : par défaut un utilisateur créé avec elle, qui n'est pas le bot, sinon
> celui que désigne `ownerId` ([04D](#amendement-04d--propriétaire-des-guildes-seedées)).
> `guild.Ban(userId, reason)` bannit un utilisateur ([04E](#amendement-04e--seed-dun-ban)).
> `Message(…, options: new() { Pinned = true })` crée un message déjà épinglé
> ([05C](#amendement-05c--seed-dun-message-épinglé)).

**Fixtures historiques : un ID facultatif, pas deux sources de temps.** Pour toute création
d'entité, `id: null` suit l'allocation normale. Un `id` explicite doit être non nul
(`ArgumentOutOfRangeException` sinon) ; sa milliseconde UTC encodée donne la date de création
de l'entité, sans appel à `Next`, comparaison au dernier ID généré, ni changement de l'horloge
ou du compteur. `joined_at` est l'instant d'adhésion donné par l'horloge, pas la date de
naissance du compte. Pas d'argument `createdAt` indépendant : pour une date historique, le
test compose le Snowflake (exemple ci-dessous). L'ID et le `timestamp` du message ne peuvent
ainsi se contredire. Le seed ne demande pas de créer les fixtures par ordre chronologique.

Vérifier sous le verrou de l'état que chaque nouvel ID, **explicite ou généré**, n'a jamais
été attribué dans ce fake (y compris après suppression). Sur collision, lever
`InvalidOperationException` avant commit ; ne pas écraser, réessayer en boucle ou renvoyer
une erreur REST. Une allocation consommée peut être perdue. Le bot a l'ID de l'application,
le rôle `@everyone` a l'ID de la guilde et la clé d'une adhésion est `(guildId, userId)`.
Aucun de ces cas n'est une seconde attribution libre.

**Journal.** `Recorded.Requests` est une photographie des tentatives arrivées au handler et
terminées, dans l'ordre d'ajout au journal, une entrée par tentative (y compris erreurs HTTP).
Ajouter l'entrée avant de rendre la réponse ou de propager un échec ; si aucune réponse
HTTP n'a été produite, le statut est `null`. Deux appels concurrents n'ont pas d'ordre
prédictible. Copier la projection, y compris les collections imbriquées : aucun flux HTTP,
`JsonDocument` à disposer, objet mutable de l'état, ni liste vivante. Pas de remise à zéro :
le test peut garder une photographie avant l'action. Le journal n'est ni une source d'état
ni une barrière Gateway.

Le template est le chemin de la spec, sans méthode, query ni `/api/v10` ; s'il n'a pas été
résolu, il est `null` et les paramètres de route sont vides. Garder méthode, chemin, paramètres
de route décodés et paires de query (y compris noms répétés). N'enregistrer aucun en-tête
de requête ; masquer les segments et paramètres identifiés comme tokens de route. Les corps
sont les valeurs JSON détachées ; pour un multipart, garder `payload_json`, pas les octets
des fichiers. Un corps absent, non JSON ou illisible donne `null`, sans changer la réponse.
Le littéral JSON `null` reste un `JsonElement` de type `Null`. Le journal local d'un test
n'est pas un export expurgé du contenu applicatif.

## API publique proposée

Signatures du package cœur (corps omis ; constructeurs non publics sauf celui, sans argument,
de `FakeDiscordOptions`). Le point d'extension Strict/Lenient sera une option de
`FakeDiscordOptions` définie par **M1-ADR-05**, pas un paramètre de `CreateRestClient`.

```csharp
using System.Net;
using System.Text.Json;
using NetCord.Rest;

namespace Enx.NetCord.Testing;

/// <summary>Hosts one isolated in-memory Discord for a test.</summary>
public sealed class FakeDiscord : IAsyncDisposable
{
    /// <summary>Creates a fake with the supplied options or deterministic defaults.</summary>
    public static FakeDiscord Create(FakeDiscordOptions? options = null);
    /// <summary>Gets the fixture builder bound to this fake.</summary>
    public DiscordSeed Seed { get; }
    /// <summary>Gets the observations collected by this fake.</summary>
    public DiscordRecording Recorded { get; }
    /// <summary>Creates a caller-owned NetCord client authenticated against this fake.</summary>
    public RestClient CreateRestClient();
    /// <summary>Closes the fake and invalidates its transports and builders.</summary>
    public ValueTask DisposeAsync();
}

/// <summary>Configures an isolated in-memory Discord instance.</summary>
public sealed class FakeDiscordOptions
{
    /// <summary>Gets the clock to use, or null to use the fake's fixed virtual clock.</summary>
    public TimeProvider? TimeProvider { get; init; }
    /// <summary>Gets the ID source, or null to create a deterministic generator for this fake.</summary>
    public ISnowflakeGenerator? SnowflakeGenerator { get; init; }
    /// <summary>Gets the raw test bot token, or null to synthesize one.</summary>
    public string? BotToken { get; init; }
    /// <summary>Gets the bot and application ID, or null to derive it from the token or allocate it.</summary>
    public ulong? ApplicationId { get; init; }
}

/// <summary>Creates top-level fixtures in one fake.</summary>
public sealed class DiscordSeed
{
    /// <summary>Creates a guild and its everyone role; returns the guild handle.</summary>
    public SeededGuild Guild(string name, ulong? id = null);
    /// <summary>Creates a user and returns the user ID.</summary>
    public ulong User(string username, ulong? id = null);
}

/// <summary>Identifies a seeded guild and creates its child fixtures.</summary>
public sealed class SeededGuild
{
    /// <summary>Gets the guild ID.</summary>
    public ulong Id { get; }
    /// <summary>Creates a guild text channel and returns its handle.</summary>
    public SeededTextChannel TextChannel(string name, ulong? id = null);
    /// <summary>Creates a guild role and returns the role ID.</summary>
    public ulong Role(string name, ulong? id = null);
    /// <summary>Creates a user and guild membership together and returns the user ID.</summary>
    public ulong Member(string username, ulong? id = null);
    /// <summary>Adds an existing user to the guild and returns the same user ID.</summary>
    public ulong Member(ulong userId);
}

/// <summary>Identifies a seeded guild text channel and creates message fixtures.</summary>
public sealed class SeededTextChannel
{
    /// <summary>Gets the text channel ID.</summary>
    public ulong Id { get; }
    /// <summary>Creates a message by the specified user and returns the message ID.</summary>
    public ulong Message(string content, ulong authorId, ulong? id = null);
}

/// <summary>Provides read-only observations from one fake.</summary>
public sealed class DiscordRecording
{
    /// <summary>Gets a detached snapshot of completed REST attempts in recording order.</summary>
    public IReadOnlyList<RecordedRestRequest> Requests { get; }
}

/// <summary>Describes one completed attempt at the in-memory REST transport.</summary>
public sealed class RecordedRestRequest
{
    /// <summary>Gets the HTTP method, such as POST.</summary>
    public string Method { get; }
    /// <summary>Gets the request path without the API prefix or query.</summary>
    public string Path { get; }
    /// <summary>Gets the matched Discord path template, or null if none was resolved.</summary>
    public string? RouteTemplate { get; }
    /// <summary>Gets decoded route parameter values by template parameter name.</summary>
    public IReadOnlyDictionary<string, string> RouteParameters { get; }
    /// <summary>Gets decoded query pairs in wire order, preserving repeated names.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Query { get; }
    /// <summary>Gets the detached JSON request or multipart payload, if available.</summary>
    public JsonElement? RequestBody { get; }
    /// <summary>Gets the HTTP response status, or null if no response was produced.</summary>
    public HttpStatusCode? StatusCode { get; }
    /// <summary>Gets the detached JSON response, if available.</summary>
    public JsonElement? ResponseBody { get; }
}
```

Exemples d'usage dans des tests (pseudo-code ; `WorkerOneIds` est le générateur de l'ADR 0003) :

```csharp
async Task SeedMessage_ExplicitSnowflake_PreservesHistory()
{
    var clock = new FakeTimeProvider(DateTimeOffset.Parse("2026-01-01T00:00:00Z"));
    await using var discord = FakeDiscord.Create(new FakeDiscordOptions
    {
        ApplicationId = 42, BotToken = "NDI.fake.test", TimeProvider = clock,
        SnowflakeGenerator = new WorkerOneIds()
    });
    var guild = discord.Seed.Guild("Test");
    var channel = guild.TextChannel("general");
    var role = guild.Role("reader");
    var alice = guild.Member("alice");
    var bob = discord.Seed.User("bob");
    Assert.Equal(bob, guild.Member(bob));

    var oldMs = clock.GetUtcNow().AddDays(-15).ToUnixTimeMilliseconds() - 1420070400000L;
    var oldId = ((ulong)oldMs << 22) | 1UL;
    Assert.Equal(oldId, channel.Message("archive", alice, id: oldId));
    using var reader = discord.CreateRestClient();
    Assert.Equal(42UL, (await reader.GetCurrentUserAsync()).Id);
    Assert.Contains(await reader.GetGuildRolesAsync(guild.Id), r => r.Id == role);
    var message = await reader.GetMessageAsync(channel.Id, oldId);
    Assert.Equal(alice, message.Author.Id);
    var body = discord.Recorded.Requests.Last().ResponseBody!.Value;
    Assert.Equal(clock.GetUtcNow().AddDays(-15), body.GetProperty("timestamp").GetDateTimeOffset());
}

async Task SendMessage_TwoClients_ShareStateAndRecording()
{
    await using var discord = FakeDiscord.Create();
    var channel = discord.Seed.Guild("Test").TextChannel("general");
    var before = discord.Recorded.Requests;

    using (var sender = discord.CreateRestClient())
        await sender.SendMessageAsync(channel.Id, new MessageProperties { Content = "hello" });
    var post = discord.Recorded.Requests.Last();
    Assert.Empty(before);
    var channelId = channel.Id.ToString(CultureInfo.InvariantCulture);
    Assert.Equal("POST", post.Method);
    Assert.Equal($"/channels/{channelId}/messages", post.Path);
    Assert.Equal("/channels/{channel_id}/messages", post.RouteTemplate);
    Assert.Equal(channelId, post.RouteParameters["channel_id"]);
    Assert.Empty(post.Query);
    Assert.Equal("hello", post.RequestBody!.Value.GetProperty("content").GetString());
    Assert.Equal(HttpStatusCode.OK, post.StatusCode);
    var sentId = ulong.Parse(post.ResponseBody!.Value.GetProperty("id").GetString()!,
                             CultureInfo.InvariantCulture);
    using var reader = discord.CreateRestClient();
    Assert.Equal("hello", (await reader.GetMessageAsync(channel.Id, sentId)).Content);
}
```

## Conséquences

- M1-02 peut livrer le scénario sans exposer l'état. Le coût du choix est une variable pour
  garder le parent, un petit registre des IDs attribués par fake et des copies à la lecture du
  journal. M1-02 testera la collision dans les deux sens (seed puis allocation, et inversement),
  l'absence de réutilisation après suppression, l'isolation et la disposition indépendante.
- M1-04 s'appuie sur le journal, pas sur des mocks de `RestClient` ; les assertions restent
  hors de cette ADR. M1-ADR-05 fixe routes, erreurs, interception et strictness, M1-ADR-06
  le traitement JSON compatible AOT. Ni code généré par réflexion ni nouveau package requis.
- M2-ADR-07 pourra utiliser les mêmes IDs pour les interactions ; enregistrements de callbacks
  et de frames Gateway seront des observations distinctes, pas des requêtes REST inventées.
- **Parité :** prépare les tests via NetCord de `GET /users/@me`, `POST /channels/{channel_id}/messages`,
  `GET /channels/{channel_id}/messages/{message_id}` et du refus `50034`. Cette dernière clé
  n'existe pas encore dans `docs/parity/errors.md` : **M1-REST-03** l'ajoutera avec sa fabrique
  `DiscordError` et son test de suppression multiple (règle de l'ADR 0005), pas avant.
  Un seed réussi n'est pas une preuve de parité d'un endpoint. Aucune ligne promue ni exclue dans `docs/parity/*` ;
  aucune nouvelle tâche de roadmap.

---

## Amendement 04B — Adhésion du bot aux guildes seedées

- **Statut** : Accepté
- **Date** : 2026-11-28
- **Auteur** : agent `architect`
- **Tâche** : M1-ADR-04B

**Pourquoi une section et pas une ADR.** La décision change une signature de cette ADR
(`DiscordSeed.Guild`) et le lecteur du seed doit la trouver ici. Les numéros 0009 à 0012 sont
par ailleurs réservés par les tâches `M3-ADR-09`, `M5-ADR-10`, `M7-ADR-11` et `M1-ADR-12`. La
section porte son propre statut : le reste de l'ADR 0004 demeure « Acceptée ».

### Contexte

`Seed.Guild("Test")` crée aujourd'hui une guilde et son rôle `@everyone`, sans y inscrire le bot
(`State/FakeDiscordState.cs`, `CreateGuild`). Aucune route de guilde n'existe encore, donc rien
ne l'a montré. Avec M1-REST-06 la question devient visible : le bot peut-il lire une guilde dont
il n'est pas membre ? La même réponse décide de `READY.guilds` (M3-02) et du `PUT` de commandes
de guilde que l'[ADR 0008](0008-services-harness.md), § 3, fait déjà dépendre de cet amendement.

Ce que disent les sources épinglées (`discord-api-docs` @ `62ab2d50`, `discord-api-spec`
@ `65423001`) :

- **Gateway.** « `guilds` are the guilds of which your bot is a member. They start out as
  unavailable » ; puis un `GUILD_CREATE` par guilde (`developers/events/gateway-events.mdx:468,477,736`).
  Un `GUILD_CREATE` est aussi envoyé « when the current user joins a new Guild » (l. 738), et un
  `GUILD_DELETE` « when the user leaves or is removed from a guild » ; `unavailable: true` y
  signale une panne, pas un départ (l. 777-779). `Leave Guild` déclenche ce `GUILD_DELETE`
  (`developers/resources/user.mdx:322-325`).
- **REST.** `GET /users/@me/guilds` rend les guildes « the current user is a member of »
  (`user.mdx:275-278`). `GET /guilds/{guild.id}/preview` exige une guilde *discoverable* si
  l'appelant n'en est pas membre (`developers/resources/guild.mdx:839`).
- **Commandes.** « To create commands in a guild, your app must be authorized with the
  `applications.commands` scope », inclus dans le scope `bot`
  (`developers/interactions/application-commands.mdx:171-175`).
- **Codes.** `10004 Unknown guild` et `50001 Missing access` sont listés
  (`developers/topics/opcodes-and-status-codes.mdx:145,263`), mais **aucune page ne dit quelle
  route rend lequel** pour un bot non membre. La spec ne déclare que `4XX` pour ces opérations
  (`get_guild`, `list_guild_channels`, `get_guild_member`, `list_guild_roles`, `get_channel`,
  `bulk_set_guild_application_commands`). Seule occurrence documentée : un 403 `50001` sur le
  déplacement d'un salon que le bot ne voit pas (`guild.mdx:967`).

Sources non épinglées, consultées le 2026-11-28 :

- [discord-api-docs#5840](https://github.com/discord/discord-api-docs/issues/5840) (janvier
  2023) : `GET /guilds/{id}` d'une guilde dont le bot n'est pas membre rend désormais
  **`10004`**, et plus `50001`. Réponse de l'équipe Discord : « We have always inconsistently
  returned either of those two errors to represent unauthorized access to guild resources. »
- Le 403 `50001` du `PUT /applications/{id}/guilds/{guild_id}/commands` hors d'une guilde où
  l'application est installée est largement rapporté par les utilisateurs de bibliothèques
  (questions publiques de 2021 à 2023, API v9 et v10). Le même 403 `50001` est rapporté pour
  `GET /channels/{id}` et ses messages quand le bot ne voit pas le salon. Ce sont des
  observations de tiers, pas des engagements de Discord.

`fauxcord` @ `70563d51` rattache chaque guilde à **un** bot (`src/db.ts:104`). Ses routes
récentes distinguent guilde inexistante ⇒ 404 `10004` et guilde d'un autre bot ⇒ 403 `50001`
(`src/routes/guild-advanced.ts:202-218`, `stage-instances.ts:22-34`, `soundboard.ts:52-68`) ;
ses routes de base ne vérifient rien (`guilds.ts:36`). Le `PUT` de commandes de guilde n'y
exige que l'existence de la guilde (`application-commands.ts:213-222`). `READY.guilds` y liste
les guildes du bot en `{id, unavailable: true}`, quel que soit l'intent, puis un `GUILD_CREATE`
par guilde si `GUILDS` est demandé (`src/gateway/server.ts:271-301,340-354`).

NetCord, tag `1.0.0-beta.30` @ `bb5f4e13` : `READY` synchronise le cache avec les IDs reçus
(`NetCord/Gateway/GatewayClient.cs:1123-1130`, `SyncGuilds`), `GUILD_CREATE` y ajoute la guilde
(l. 1251-1262), `GUILD_DELETE` l'en retire (l. 1271-1275). Routes concernées :
`GetCurrentUserGuildsAsync` et `LeaveGuildAsync` (`NetCord/Rest/RestClient.User.cs:25,53`).

### Options

**A — Adhésion explicite (état actuel).** Le test écrit `guild.Member(botId)` pour chaque
guilde. Fidèle à la lettre, mais tous les exemples de `vision.md` et des ADR 0007 et 0008
gagnent une ligne, et l'oublier produit des `50001` sans rapport avec ce que le test vérifie.

**B — Adhésion implicite, retrait à la demande.** `Seed.Guild("Test")` inscrit le bot ;
`Seed.Guild("Elsewhere", withBot: false)` ne l'inscrit pas. Le cas courant ne coûte rien, le
cas rare se lit à l'appel.

**C — Pas d'adhésion du bot : il voit tout.** C'est le comportement des routes de base de
fauxcord. Rien à modéliser, mais `50001` et `10004` ne se testent plus, `READY.guilds` liste des
guildes où le bot n'est pas, et la liste des membres ne contient jamais le bot.

### Décision

**Option B.**

#### 1. Seed

- `Seed.Guild(name, id, withBot: true)` crée la guilde, son rôle `@everyone` **et l'adhésion du
  bot** en **un** commit de l'[ADR 0003](0003-state-model-and-concurrency.md) : aucun lecteur ni
  abonné ne voit la guilde sans son bot. Le fait `GuildCreated` porte cette adhésion.
- L'adhésion est celle d'un membre ordinaire : clé `(guildId, botId)`, `joined_at` lu sur
  l'horloge (jamais déduit de l'ID de la guilde), `roles` vide, `@everyone` implicite. Elle
  **n'alloue aucun ID** : `Seed.Guild` consomme les mêmes allocations qu'avant, et les IDs des
  fixtures existantes ne bougent pas. Le bot n'est pas propriétaire de la guilde, et aucun rôle
  géré d'intégration n'est créé (M4-REST-05 le décidera avec le calcul des permissions).
- `withBot: false` donne la guilde d'aujourd'hui. Le seed y reste libre : salons, rôles,
  membres et messages s'y créent sans contrôle d'accès, car le seed n'est pas un appelant REST.
- **Rejoindre plus tard.** Le bot est un utilisateur du fake : `guild.Member(discord.ApplicationId)`
  l'inscrit, avec les règles existantes de `Member(ulong)`. Sur une guilde créée avec le bot,
  ce même appel lève `InvalidOperationException` (double adhésion), comme pour tout membre.
- `FakeDiscord.ApplicationId` expose l'ID que se partagent le bot et son application. Jusqu'ici
  un test ne l'obtenait qu'en le fixant dans les options ou par `GetCurrentUserAsync`.

**Rejeté :** `Seed.GuildWithoutBot(…)` (une méthode de plus pour un booléen) ; `guild.AddBot()`
(double emploi avec `Member(ulong)`) ; créer la guilde avec le bot puis l'en retirer (deux faits,
donc un `GUILD_CREATE` suivi d'un `GUILD_DELETE` sur un client connecté) ; un troisième état
« application installée sans utilisateur bot » (scope `applications.commands` seul). Ce dernier
est réel, surtout pour un bot HTTP, mais il demande de modéliser les installations ; il est
renvoyé au § 4.

#### 2. Visibilité REST

Une guilde dont le bot n'est pas membre n'est pas une guilde absente de l'état : elle existe,
le seed y écrit, et le bot ne la voit pas. La règle tient en deux profils, choisis par la forme
de la route et non par le handler :

| Famille de routes | La guilde n'existe pas | Elle existe, le bot n'en est pas membre | Source |
| --- | --- | --- | --- |
| La guilde elle-même : `/guilds/{guild_id}`, `/guilds/{guild_id}/preview` | 404 `10004` | **404 `10004`** | `GET` : discord-api-docs#5840 ; autres méthodes et `preview` (pas de guilde *discoverable* dans le fake) : hypothèse |
| Sous-ressources : `/guilds/{guild_id}/…` (salons, membres, rôles, bans…) | 404 `10004` | **403 `50001`** | observé, non documenté ; même partage que fauxcord (`guild-advanced.ts:202-218`) |
| Salon de guilde : `/channels/{channel_id}` et tout ce qui en dépend (messages, réactions, pins, typing) | salon inexistant : 404 `10003` | **403 `50001`** | observé ; fauxcord `soundboard.ts:52-68` |
| Commandes de guilde : `/applications/{application_id}/guilds/{guild_id}/commands…` | 404 `10004` | **403 `50001`** | précondition documentée : scope `applications.commands` (`application-commands.mdx:171`), assimilé en v1 à l'adhésion du bot (§ 4, Conséquences) ; code observé ; guilde inexistante : fauxcord, hypothèse |
| `GET /users/@me/guilds` | — | la guilde n'est pas listée | `user.mdx:275-278` |
| `DELETE /users/@me/guilds/{guild_id}` | 404 `10004` | 404 `10004` | hypothèse |
| Routes à jeton : callback d'interaction, `/webhooks/{webhook_id}/{webhook_token}…` | — | **aucun contrôle d'adhésion** | le jeton fait foi ([ADR 0007](0007-interaction-model.md)) |
| `GET /users/{user_id}`, salons de DM | — | aucun contrôle d'adhésion | un utilisateur n'appartient pas à une guilde |

- **Profil « masquée »** (la guilde elle-même) : le bot ne peut pas distinguer une guilde où il
  n'est pas d'une guilde qui n'existe pas. **Profil « refusée »** (tout le reste) : la ressource
  existe, l'accès manque.
- **Helper central** (nom indicatif `GuildAccess`, dans `State/`). Toute opération d'état **qui
  reçoit de son appelant un ID de guilde ou de salon**, sauf la création d'interaction
  (ci-dessous), commence par lui **sous le verrou** : il résout la guilde, ou le salon puis sa
  guilde, applique le profil et rend l'entité ou un échec `UnknownGuild`, `UnknownChannel` ou
  `MissingAccess` (nouveau `StateFailureKind`). La traduction en `DiscordError` est faite une
  fois pour toutes les routes : fabriques `DiscordError.UnknownGuild()` (404, `10004`) et
  `DiscordError.MissingAccess()` (403, `50001`), à ajouter au catalogue avec leurs lignes de
  `errors.md`. Un handler ne teste jamais l'adhésion du bot lui-même.
- **Test ou bot : un argument d'appelant, obligatoire.** Ces opérations restent **communes** au
  seed et au REST ; chacune reçoit un appelant interne (nom indicatif `StateCaller`) qu'elle
  transmet au helper. Deux valeurs :
  - `Fixture` : ce que le test met en scène, sans contrôle d'accès. C'est le seed aujourd'hui,
    et demain les commandes de test de la Gateway (M3-ADR-09). Le nom reprend le vocabulaire du
    seed (« fixtures ») ; `Seed` désignerait une seule de ces entrées.
  - `Bot` : applique le tableau. C'est la seule valeur que passe un handler de `Rest/` ; aucun
    fichier de `Rest/` ne passe `Fixture`, sans exception.

  Le paramètre n'a **pas de valeur par défaut** : un handler qui l'oublie ne compile pas, au
  lieu de contourner le contrôle en silence. Une identité `Bearer` (ADR 0005) ajoutera une
  valeur sans changer les signatures.
  *Rejeté :* des opérations d'état propres au REST. Elles doubleraient chaque mutation, avec
  deux chemins à garder alignés pour un même fait (ADR 0003) ; et un appelant facultatif, que
  le seed ne passerait pas, car l'oubli et l'intention s'y écrivent de la même façon.
- **Routes à jeton : hors du helper, sans appelant.** Les opérations des routes à jeton sont à
  portée d'**interaction** (ou de webhook, M4-REST-02), pas de salon : elles reçoivent l'ID et
  le jeton, retrouvent l'interaction par son index (ADR 0007, § 2), puis agissent sur **son**
  salon et **ses** messages, lus dans l'entité et non fournis par l'appelant. Elles ne passent
  donc pas par `GuildAccess` et n'ont pas de paramètre `StateCaller` : le jeton est l'autorité,
  que la requête porte ou non le jeton du bot (`security: [{}, {BotToken}]`). L'entrée inline de
  l'ADR 0007 arrive à la même mutation sans aucun appelant.
  - Sont concernées : le callback, la réponse originale, les followups, et l'exécution d'un
    webhook par son jeton. Une route de webhook **sans** jeton (`/webhooks/{webhook_id}`,
    `/channels/{channel_id}/webhooks`) est une route de bot : appelant `Bot`, helper appliqué.
  - Conséquence : une réponse ou un followup reste accepté **après le départ du bot** de la
    guilde, tant que le jeton vit (15 minutes, ADR 0007). Le message est créé dans l'état ; la
    Gateway ne le dispatche pas (§ 3). C'est une **hypothèse** (`PAR-ERR-02`), appuyée sur un
    seul indice documenté : Discord accepte des followups quand l'application « isn't
    installed in the server » (`receiving-and-responding.mdx:474`).

  *Rejeté :* une valeur `StateCaller.Token` sans contrôle, admise dans `Rest/`. Elle rendrait
  légal, pour n'importe quel handler, de contourner le tableau sur une opération de salon ; la
  règle « `Rest/` ne passe que `Bot` » aurait une exception à relire à chaque route, et l'entrée
  inline, qui n'est pas du REST, devrait quand même en choisir une.
- **Création d'une interaction : hors du helper aussi.** L'opération qui crée l'interaction
  (voie directe, Gateway ou HTTP) n'a qu'un appelant, le test, et ne reçoit pas de `StateCaller`.
  L'adhésion du bot à la guilde du salon y est vérifiée par cette opération elle-même, sous le
  même verrou, avec les autres contrôles de l'ADR 0007 (§ 1, Validation) ; l'échec est traduit
  en `InvalidOperationException` (§ 4), jamais en `50001`.
- **Ordre**, dans l'étape 4 de l'[ADR 0005](0005-rest-routing-and-pipeline.md) : accès à la
  guilde ou au salon (cette règle), puis existence de la ressource visée (`10007`, `10011`,
  `10008`), puis permissions (`50013`, M4-REST-05), puis règles métier. Un message inexistant
  dans un salon que le bot ne voit pas rend donc `50001`, pas `10008`. La validation
  structurelle reste avant, à l'étape 3 : un corps mal formé rend `50035` même hors de la guilde.
  Cet ordre est celui du pipeline de l'ADR 0005, pas un comportement confirmé de Discord
  (hypothèse, `PAR-ERR-02`).
- **`50001` et `50013`.** `50001` dit « le bot ne voit pas cette ressource » ; `50013` dit « il la
  voit, mais n'a pas la permission ». M4-REST-05 réutilisera `MissingAccess` pour un salon dont
  `VIEW_CHANNEL` est refusé au bot, par le même helper.
- **Interception.** Une fois dans le catalogue, les couples 403/`50001` et 404/`10004` sont
  acceptés par `RestEffect.Error` (ADR 0005), pour simuler ces refus sans seed particulier.

Chaque ligne « hypothèse » ou « observé » est à confirmer contre Discord (`PAR-ERR-02`,
ci-dessous). Corriger une ligne revient à changer le profil d'une famille dans le helper, sans
toucher aux handlers.

#### 3. Gateway

- `READY.guilds` contient un objet `{ "id": …, "unavailable": true }` par guilde **dont le bot
  est membre** à l'instant de la projection de session, quels que soient les intents, filtré par
  shard (M3-06). Avec l'intent `GUILDS`, un `GUILD_CREATE` complet suit pour chacune (M3-02) ;
  le bot figure dans ses `members` : même réduite, cette liste « will only contain your bot and
  users in voice channels » (`gateway-events.mdx:768`).
- Une guilde sans le bot n'apparaît ni dans `READY` ni dans un `GUILD_CREATE`, et **aucun** de
  ses faits (messages, membres, rôles, salons) n'est dispatché : M3-03 filtre par adhésion
  avant de filtrer par intents.
- **Le bot rejoint** (`guild.Member(discord.ApplicationId)`) : le fait d'adhésion du bot se
  traduit en `GUILD_CREATE` disponible et complet (`gateway-events.mdx:738`). Le fake n'y
  ajoute pas de `GUILD_MEMBER_ADD` pour le bot lui-même : **hypothèse**, aucune source ne dit si
  Discord en envoie un (`PAR-GW-01`).
- **Le bot part ou est retiré** (`LeaveGuildAsync`, expulsion, bannissement) : `GUILD_DELETE`
  avec le seul `id`, sans `unavailable` : **hypothèse**, lue dans `gateway-events.mdx:777-779`
  (`PAR-GW-01`).
  Les faits suivants de cette guilde ne sont plus dispatchés ; le REST suit aussitôt le § 2.
- **Renvoyé à M3-ADR-09 :** la forme des faits d'arrivée et de départ du bot (un `GUILD_CREATE`
  tardif a besoin de la projection complète de la guilde, prise au commit), la barrière de
  livraison, les events annexes, et la commande de test qui retire le bot d'une guilde : le seed
  ne supprime rien aujourd'hui.

#### 4. Interactions

- Une requête de l'ADR 0007 dont le salon appartient à une guilde **sans le bot** est refusée à
  l'exécution par `InvalidOperationException`, avec les autres contrôles d'état de son § 1. Le
  seul payload que l'ADR 0007 sait produire en guilde annonce une installation de guilde
  (`authorizing_integration_owners` = `{"0": guild_id}`, `guild`, `app_permissions` du bot) :
  il serait faux ici.
- Discord livre pourtant des interactions dans ces guildes, dans deux cas que le fake ne
  modélise pas encore : l'application installée **par l'utilisateur** (clé `"1"`, limite de cinq
  followups, `receiving-and-responding.mdx:78-90,474`) et l'application installée dans la guilde
  **sans utilisateur bot** (`application-commands.mdx:171-175`). Les deux demandent un modèle
  d'installation (`integration_types` et `contexts` des commandes, donc le registre de M2-07).
  Ils sont renvoyés à une tâche dédiée, `M2-13`, proposée ci-dessous.
- Le harnais de l'ADR 0008 n'a rien à ajouter : `RegisterCommandsInGuild(guildId)` sur une guilde
  sans le bot fait échouer `BuildAsync` par la `RestException` 403 `50001` du § 2.
- Les routes à jeton ne contrôlent pas l'adhésion (§ 2) : rien ne change pour les réponses et
  les followups, y compris si le bot quitte la guilde entre la création de l'interaction et sa
  réponse.

### API publique proposée

Deux ajouts. `Guild` garde ses deux premiers paramètres : le changement est compatible source ;
la rupture binaire (la surcharge à deux paramètres disparaît) est sans effet avant la première
publication (M6-05).

```csharp
// DiscordSeed — replaces Guild(string name, ulong? id = null)
/// <summary>Creates a guild, its everyone role and, by default, the bot's membership; returns the guild handle.</summary>
/// <param name="name">The guild name.</param>
/// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
/// <param name="withBot">
/// <see langword="true"/> to make the fake's bot a member of the guild in the same commit;
/// <see langword="false"/> to create a guild the bot cannot see until it is added with
/// <see cref="SeededGuild.Member(ulong)"/>.
/// </param>
public SeededGuild Guild(string name, ulong? id = null, bool withBot = true);

// FakeDiscord
/// <summary>Gets the ID shared by the bot user and its application.</summary>
/// <remarks>Remains readable after the fake has been disposed.</remarks>
public ulong ApplicationId { get; }
```

Exemples d'usage dans des tests (pseudo-code) :

```csharp
async Task SeedGuild_Default_BotIsMember()
{
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test");
    using var rest = discord.CreateRestClient();

    var bot = await rest.GetGuildUserAsync(guild.Id, discord.ApplicationId);
    Assert.Equal(discord.ApplicationId, bot.Id);
    Assert.Contains(await rest.GetCurrentUserGuildsAsync().ToListAsync(), g => g.Id == guild.Id);
    Assert.Throws<InvalidOperationException>(() => guild.Member(discord.ApplicationId));
}

async Task GuildRoutes_GuildWithoutBot_AreHiddenOrForbidden()
{
    await using var discord = FakeDiscord.Create();
    var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
    var channel = elsewhere.TextChannel("general");   // the seed is not subject to access checks
    using var rest = discord.CreateRestClient();

    var hidden = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildAsync(elsewhere.Id));
    Assert.Equal((HttpStatusCode.NotFound, 10004), (hidden.StatusCode, hidden.Error!.Code));

    var roles = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildRolesAsync(elsewhere.Id));
    Assert.Equal((HttpStatusCode.Forbidden, 50001), (roles.StatusCode, roles.Error!.Code));

    var send = await Assert.ThrowsAsync<RestException>(
        () => rest.SendMessageAsync(channel.Id, new MessageProperties { Content = "hello" }));
    Assert.Equal(50001, send.Error!.Code);

    var commands = await Assert.ThrowsAsync<RestException>(
        () => rest.BulkOverwriteGuildApplicationCommandsAsync(discord.ApplicationId, elsewhere.Id, []));
    Assert.Equal(50001, commands.Error!.Code);

    Assert.DoesNotContain(await rest.GetCurrentUserGuildsAsync().ToListAsync(), g => g.Id == elsewhere.Id);
}

async Task SeedMember_BotJoinsLater_GuildBecomesVisible()
{
    await using var discord = FakeDiscord.Create();
    var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
    using var rest = discord.CreateRestClient();

    Assert.Equal(discord.ApplicationId, elsewhere.Member(discord.ApplicationId));

    Assert.Equal("Elsewhere", (await rest.GetGuildAsync(elsewhere.Id)).Name);
    // With a connected client (M3), the same call dispatches a full GUILD_CREATE.
}

async Task SlashCommand_GuildWithoutBot_IsRejectedLocally()
{
    await using var discord = FakeDiscord.Create();
    var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
    var channel = elsewhere.TextChannel("general");
    var carol = elsewhere.Member("carol");

    await Assert.ThrowsAsync<InvalidOperationException>(() =>
        discord.Interactions.SlashCommand("ping", carol, channel.Id).ExecuteAsync(_ => Task.CompletedTask));
}
```

### Conséquences

- Les exemples de `vision.md` et des ADR 0003, 0004, 0007 et 0008 restent valables tels quels :
  la guilde seedée contient le bot, et `RegisterCommandsInGuild` y réussit.
- **La liste des membres compte le bot.** `GET /guilds/{guild_id}/members`, `member_count` et le
  `GUILD_CREATE` rendent un membre de plus que ceux que le test a seedés. C'est ce que fait
  Discord (`gateway-events.mdx:768`) ; un test qui compte les membres doit en tenir compte.
  Trois tests existants passent par `discord.Seed.Guild` et sont à ajuster avec M1-05 :
  `tests/Enx.NetCord.Testing.Tests/Facade/DiscordSeedTests.cs:202, 214, 364` attendent 1, 0 et
  500 membres et en verront 2, 1 et 501.
- **Au niveau de l'état, l'adhésion est une donnée de l'input, fausse par défaut.**
  `CreateGuildInput` gagne `WithBot = false` ; `DiscordSeed.Guild` y passe son `withBot`, seul
  endroit où le défaut vaut `true`. `WithBot: true` sans identité de bot lève
  `InvalidOperationException` avant tout commit, comme un second `CreateBotIdentity` : par l'API
  publique le cas n'arrive pas, `FakeDiscord.Create` créant l'identité avant tout seed. Les
  tests qui créent un état nu (`StateChangeFlowTests.cs:141`, `FakeDiscordStateTests.cs`,
  `StateTestSupport.cs:30`) restent donc valables sans modification.
  *Rejeté :* ignorer l'adhésion quand l'identité manque (l'état tairait une demande non
  satisfaite) ; la refuser toujours sans identité, ou la rendre vraie par défaut dans l'input
  (tous les tests d'état nu devraient créer un bot qui n'est pas leur sujet).
- Le paramètre d'appelant obligatoire du § 2 touche la signature des opérations d'état qui
  reçoivent de leur appelant un ID de guilde ou de salon, donc leurs appels dans les tests de
  `State/` : coût mécanique de M1-05.
- Un contrôle de plus par opération de guilde ou de salon, sous le verrou, et un seul endroit où
  le corriger. Coût : la plupart des lignes du tableau reposent sur l'observation ou sur une
  hypothèse, faute de documentation.
- Limite assumée en v1 : deux états seulement (bot membre ou non). « Application installée sans
  bot » et « installée par l'utilisateur » ne sont pas représentables ; un bot HTTP sans
  utilisateur bot se teste avec la guilde par défaut, ou en injectant le refus par
  `RestEffect.Error(HttpStatusCode.Forbidden, 50001)`.
- `withBot` reste juste si un modèle d'installation arrive : il décrit l'adhésion de
  l'utilisateur bot, pas l'installation de l'application.
- Ni dépendance, ni réflexion, ni changement de l'allocation des IDs.

**Tâches impactées.**

- **M1-REST-02** (et, par le salon, **M1-REST-03 à 05**) : résolution du salon par le helper ;
  M1-REST-02 devrait dépendre de cet amendement, comme M1-REST-06.
- **M1-REST-06, 07, 08, 09** : résolution de la guilde par le helper, profil « masquée » pour
  `/guilds/{guild_id}` et `preview`, « refusée » ailleurs. Chaque famille teste le cas « bot non
  membre » en plus du cas « guilde inconnue ».
- **M2-07** : le registre de guilde suit la ligne « commandes de guilde » ; `GET`, `POST`,
  `PUT`, `PATCH`, `DELETE` et permissions rendent 403 `50001` hors d'une guilde du bot.
- **M2-01 / M2-11** : contrôle d'état supplémentaire du § 4. **M2-08** : test
  `RegisterCommandsInGuild` avec et sans le bot, déjà prévu par l'ADR 0008.
- **M2-10** : la projection `GUILD_CREATE` partagée contient le membre bot.
- **M3-ADR-09, M3-02, M3-03, M3-06** : § 3.

**Tâches à créer** (l'orchestrateur les ajoute à `docs/roadmap.md`) :

- `M1-05` — Adhésion du bot : `Seed.Guild(…, withBot)`, adhésion dans le commit de création et
  dans `GuildCreated`, `FakeDiscord.ApplicationId`, helper `GuildAccess`,
  `StateFailureKind.MissingAccess`, `DiscordError.UnknownGuild()` et `MissingAccess()` avec
  leurs lignes de `errors.md`, couples acceptés par `RestEffect.Error` — rest-implementer —
  M1-ADR-04B, M1-02, M1-04 (`FakeDiscord.cs`, fusionné). Porte aussi `CreateGuildInput.WithBot`,
  l'appelant `StateCaller` (`Fixture`, `Bot`) et l'ajustement des trois tests cités. À placer
  avant M1-REST-02, M1-REST-06 et M2-07, et avant **M2-01** et **M2-11**, qui en ont besoin pour
  le contrôle du § 4.
- `M1-REST-10` — `GET /users/@me/guilds` et `DELETE /users/@me/guilds/{guild_id}`, absentes de
  M1-REST-01 ; le départ produit le fait que M3-03 traduira en `GUILD_DELETE` —
  rest-implementer — M1-05, M1-REST-06.
- `M2-13` — Interactions hors installation de guilde : installation par l'utilisateur
  (`authorizing_integration_owners` `{"1": user_id}`, `context`, `app_permissions`, limite de
  cinq followups) et application installée sans utilisateur bot ; amendement de l'ADR 0007 puis
  implémentation — architect, puis interactions-implementer — M2-07, M2-11.
- `PAR-ERR-02` — Confirmer contre Discord les lignes du tableau du § 2 marquées « hypothèse » ou
  « observé » : sous-ressources de guilde et salons (`50001` ou `10004`), `PATCH` et `preview`
  de la guilde, commandes d'une guilde inexistante (`10004` ici, peut-être `50001`), départ
  d'une guilde dont le bot n'est pas membre ; l'ordre des refus, `50035` avant `50001` ou
  `10004` pour un corps mal formé hors de la guilde ; et la question « le jeton d'interaction
  ou de webhook reste-t-il valable après le départ du bot de la guilde ? » (oui ici, § 2) —
  parity-auditor — M1-REST-06.
- `PAR-GW-01` — Confirmer contre Discord les deux hypothèses du § 3 : pas de `GUILD_MEMBER_ADD`
  pour le bot quand il rejoint une guilde, et absence du champ `unavailable` dans le
  `GUILD_DELETE` d'un départ — parity-auditor — M3-02.

**Parité.** Prépare, sans les promouvoir :

- `errors.md` : `10004`, `50001` (contexte à élargir : guilde ou salon que le bot ne voit pas,
  commandes de guilde), `http:403` (note « `50001` pas encore dans le catalogue »), `http:404`.
- `rest.md` : `GET`/`PATCH /guilds/{guild_id}`, `GET /guilds/{guild_id}/preview`, les lignes
  `/guilds/{guild_id}/channels`, `/members…`, `/roles…`, `/bans…`, `POST /guilds/{guild_id}/members-search`
  (hors spec), `/channels/{channel_id}` et ses messages, les neuf lignes
  `/applications/{application_id}/guilds/{guild_id}/commands…`, `GET /users/@me/guilds`,
  `DELETE /users/@me/guilds/{guild_id}`.
- `gateway.md` : `ready-guild-create`, `READY`, `GUILD_CREATE`, `GUILD_DELETE`.
- `interactions.md` : `field:guild-context`, `field:authorizing_integration_owners` (reste 🟡
  tant que `M2-13` n'est pas livrée).

Aucune ligne promue ni exclue, aucune matrice modifiée par cet amendement.

---

## Amendement 04D — Propriétaire des guildes seedées

- **Statut** : Accepté
- **Date** : 2026-12-02
- **Auteur** : agent `architect`
- **Tâche** : M1-ADR-04D (UR-026)

### Contexte

Une guilde seedée n'a pas de propriétaire stocké (`GuildEntity.OwnerId` nul), et chaque lecteur a
comblé ce vide à sa façon :

| Lecture ou règle | Ce que le fake fait aujourd'hui |
| --- | --- |
| `owner_id` de `GET /guilds/{guild_id}` | le bot (`GuildSnapshot.EffectiveOwnerId` : le stocké, sinon le bot) |
| Expulsion, ban, `bulk-ban` et timeout du propriétaire | refusés pour le bot (403 `50013`), par le même repli |
| `owner` de `GET /users/@me/guilds` | `false` : ne regarde que le stocké |
| `DELETE /users/@me/guilds/{guild_id}` | permis, pour la même raison ; sinon aucune guilde du seed ne serait quittable |

Un bot qui compare `RestGuild.OwnerId` à son ID obtient donc l'inverse de `IsOwner` (UR-026).
Pour tester un vrai propriétaire, sept tests REST contournent le seed par
`State.CreateGuild(new CreateGuildInput("Owned", OwnerId: alice, WithBot: true))`, qui désigne
une propriétaire sans en faire un membre.

Ce que disent les sources épinglées (`discord-api-docs` @ `639452bd`, `discord-api-spec`
@ `65423001`, `netcord` @ `670c3a8b`) :

- `owner_id` est un Snowflake toujours présent dans l'objet guilde ; `owner` n'existe que dans
  `GET /users/@me/guilds` (`developers/resources/guild.mdx:28-29`). `member_count` est le
  « total number of members in this guild » (`developers/events/gateway-events.mdx:757`).
- **Une application ne peut plus créer de guilde** depuis juillet 2025
  (`developers/change-log.mdx:2101-2107`) : la spec n'a plus de `POST /guilds`, et le schéma de
  `PATCH /guilds/{guild_id}` n'a pas d'`owner_id`. Un bot n'est donc propriétaire d'une guilde
  que par héritage d'avant cette date.
- Le calcul des permissions commence par le propriétaire : `if guild.is_owner(member): return ALL`
  (`developers/topics/permissions.mdx:138`).
- `50055 Invalid Guild` est listé (`developers/topics/opcodes-and-status-codes.mdx:297`) sans
  route associée ; son emploi au départ d'une guilde possédée est l'hypothèse d'UR-025. Le
  `50013` de l'expulsion et du ban du propriétaire est celle d'UR-019 et d'UR-027.
- NetCord lit `owner_id` et `owner` tels quels (`NetCord/JsonModels/JsonGuild.cs:26-30`,
  `NetCord/Rest/RestGuild.cs:157`). Aucun seam nouveau.
- `fauxcord` @ `dff22285` fait du bot le propriétaire de la guilde de ses tests
  (`src/test-helpers.ts:834-838`).

### Options

**A — Statu quo documenté.** Rien à faire, mais `owner_id` et `owner` se contredisent, et le
repli est à réécrire dans chaque nouveau lecteur (`GUILD_CREATE` en M3-02, permissions en
M4-REST-05).

**B — Le bot propriétaire, partout.** `owner_id` = le bot, `owner: true`, départ refusé
(`50055`). Cohérent et sans allocation. Mais c'est le cas que Discord a fermé en 2025, aucune
guilde du seed ne se quitte sans option, et le jour où les permissions seront calculées
(M4-REST-05) le bot aura tous les droits par défaut : un `50013` ne se testerait plus sans
changer de propriétaire.

**C — Un propriétaire synthétique, qui n'est pas le bot.** Chaque guilde seedée reçoit un
utilisateur propriétaire créé avec elle. Fidèle au cas courant (un humain possède le serveur où
le bot est invité), au prix d'une allocation d'ID et d'un membre de plus par guilde.

**D — Un paramètre `ownerId` sur `Seed.Guild`.** Le test désigne le propriétaire. Seul, il laisse
entière la question du défaut.

### Décision

**C et D ensemble** : un propriétaire synthétique par défaut, `ownerId` pour en désigner un
autre, bot compris.

#### 1. Invariant d'état

Toute guilde a **un** propriétaire, stocké, qui est **l'un de ses membres**. L'invariant vaut
pour tout appelant, seed compris, comme ceux de l'[ADR 0013](0013-channel-hierarchy-and-types.md) :

- `GuildEntity.OwnerId` et `GuildSnapshot.OwnerId` ne sont plus nullables ;
  `GuildSnapshot.EffectiveOwnerId` disparaît, ainsi que tout repli `?? _botId`. Tous les lecteurs
  lisent la même valeur.
- Aucune opération ne retire le propriétaire : l'expulsion et le ban le refusent déjà, et le seul
  départ volontaire est celui du bot, refusé s'il est propriétaire. Le transfert de propriété
  n'existe pas (pas d'`owner_id` dans le `PATCH`).
- `CreateGuildInput.OwnerId` nul ne veut plus dire « sans propriétaire » mais « crée le
  propriétaire synthétique ». L'état nu des tests y gagne un utilisateur et un membre ; c'est le
  coût principal de l'amendement (Conséquences).

#### 2. Seed

`Seed.Guild(name, id, withBot, ownerId)` crée, en **un** commit de
l'[ADR 0003](0003-state-model-and-concurrency.md), la guilde, `@everyone`, son propriétaire et
l'adhésion de celui-ci, plus celle du bot si `withBot` (04B). Aucun lecteur ni abonné ne voit la
guilde sans son propriétaire.

- **Par défaut (`ownerId: null`)**, le propriétaire est un utilisateur ordinaire nommé `owner`,
  créé pour cette guilde : ni bot, ni `global_name`, ni avatar. Un propriétaire **par guilde**,
  pas un par fake : hors le bot, deux guildes n'ont aucun membre en commun que le test n'ait
  pas voulu.
- **Avec `ownerId`**, le propriétaire est un utilisateur existant du fake, que le commit inscrit
  comme membre. `guild.Member(ownerId)` lève ensuite `InvalidOperationException` (double
  adhésion), comme pour le bot depuis 04B. Un utilisateur inconnu lève
  `InvalidOperationException` avant tout commit, sans rien créer ni allouer.
- **Le bot propriétaire** : `Seed.Guild("Mine", ownerId: discord.ApplicationId)`. Le cas est
  hérité (Contexte) mais reste le seul moyen de tester `50055` ; il exige `withBot: true`, et
  `withBot: false` avec le bot pour propriétaire lève `ArgumentException`. Une seule adhésion
  est créée.
- **Adhésion du propriétaire** : celle d'un membre ordinaire, comme celle du bot en 04B (clé
  `(guildId, ownerId)`, `joined_at` lu sur l'horloge, aucun rôle).
- **`SeededGuild.OwnerId`** rend l'ID du propriétaire, synthétique ou désigné. C'est par lui
  qu'un test écrit un message du propriétaire ou compare `RestGuild.OwnerId`. Valeur fixée à la
  création, lisible après la fermeture du fake comme `Id`.

**Allocation et déterminisme.** Oui, le propriétaire synthétique alloue un Snowflake : c'est un
utilisateur, lisible par `GET /users/{user_id}`, et tout ID du fake passe par le registre des
IDs attribués.

- Le commit alloue l'ID de la guilde **puis** celui du propriétaire, au même instant d'horloge.
  La première guilde d'un fake garde donc l'ID qu'elle avait avant cet amendement ; les
  fixtures créées **après** une guilde se décalent d'un cran de compteur.
- Un `id` explicite ne vaut que pour la guilde : l'ID du propriétaire synthétique est toujours
  alloué, et sa date de création est celle de l'horloge.
- Avec `ownerId`, la guilde consomme les mêmes allocations qu'avant l'amendement. Un test qui
  veut des IDs indépendants du propriétaire le désigne.
- La suite d'IDs reste une fonction de la suite d'appels : même test, mêmes IDs. `withBot` ne
  change toujours rien aux allocations.

**Faits.** Dans l'ordre : `UserCreated` (propriétaire synthétique seulement), puis `GuildCreated`,
qui porte l'adhésion du propriétaire comme il porte celle du bot. Aucun `MemberAdded` : le
propriétaire n'a pas rejoint une guilde déjà visible. La forme exacte du fait est indicative ;
M3-ADR-09 fixe la projection `GUILD_CREATE`.

#### 3. Cohérence des lecteurs

| Lecture ou règle | Après l'amendement |
| --- | --- |
| `owner_id` (`GET` et `PATCH /guilds/{guild_id}`, `GUILD_CREATE`) | le propriétaire stocké |
| `owner` (`GET /users/@me/guilds`) | `true` si le propriétaire est le bot, donc `false` par défaut |
| `DELETE /users/@me/guilds/{guild_id}` | 400 `50055` si le bot est propriétaire, sinon le départ : une guilde par défaut se quitte |
| `DELETE /guilds/{guild_id}/members/{user_id}` | 403 `50013` pour le propriétaire et pour le bot lui-même |
| `PUT /guilds/{guild_id}/bans/{user_id}` | 403 `50013` pour les deux mêmes |
| `POST /guilds/{guild_id}/bulk-ban` | les deux mêmes vont dans `failed_users` |
| Timeout par `PATCH /guilds/{guild_id}/members/{user_id}` | 403 `50013` pour le propriétaire, pour le bot lui-même et pour un administrateur |
| Liste des membres, `member_count`, `approximate_member_count` | comptent le propriétaire |

- **Une seule règle provisoire de protection** : « le bot lui-même ou le propriétaire », pour
  l'expulsion, le ban, le `bulk-ban` et le timeout. Elle tient lieu de hiérarchie des rôles
  jusqu'à M4-REST-05, qui la remplace.
- **Le timeout du bot par lui-même reste refusé.** Il l'était par accident, le bot étant le
  propriétaire effectif ; il le devient par la règle ci-dessus. C'est une **hypothèse** (un
  membre ne modère pas un membre de même rang), à confirmer avec UR-019.
- Les `permissions` de `GET /users/@me/guilds` ne changent pas avant M4-REST-05.

#### 4. Gateway, interactions, permissions

- **M2-10, M3-02** : `GUILD_CREATE` rend `owner_id` = le propriétaire stocké et le compte dans
  `member_count`. Il figure dans `members` aux mêmes conditions que tout autre membre.
- **Interactions** : rien ne change. L'objet `guild` partiel du payload n'a pas d'`owner_id`.
- **M4-REST-05** : le propriétaire stocké est celui du `is_owner` de Discord. Par défaut le bot
  ne l'est pas, donc ses permissions viendront de ses rôles. Ce que vaut par défaut un bot sans
  rôle (tout permis, ou les seules permissions d'`@everyone`) reste à M4-REST-05 : cet
  amendement ne fait pas du propriétaire un réglage de permissivité.

**Rejeté :**

- *Un propriétaire qui n'est pas membre.* Pas d'adhésion à créer, mais
  `GET /guilds/{guild_id}/members/{owner_id}` rendrait `10007` pour un utilisateur que Discord
  compte toujours parmi les membres.
- *Un seul propriétaire par fake,* créé avec le fake ou à la première guilde. Une allocation au
  lieu d'une par guilde, mais un utilisateur caché commun à toutes les guildes, et soit un ID
  consommé par des tests sans guilde, soit une allocation qui dépend de l'ordre des appels.
- *Un propriétaire qui porte l'ID de la guilde,* comme `@everyone`. Aucune allocation, mais un
  utilisateur que Discord ne produit jamais, et une troisième exception à la règle « un ID, une
  attribution ».
- *`ownerId` obligatoire.* Une ligne de plus dans chaque test pour un utilisateur que presque
  aucun ne regarde.
- *Un paramètre `ownerName`, ou des options pour l'utilisateur synthétique.* `Seed.User(…)` puis
  `ownerId` donnent déjà un propriétaire sur mesure.
- *Une méthode `guild.Owner(userId)` après coup.* Elle créerait une guilde sans propriétaire
  entre deux appels, ou un transfert de propriété que Discord n'offre pas aux bots.

### API publique proposée

`Guild` garde ses trois premiers paramètres : le changement est compatible source, et sans effet
binaire avant la première publication (M6-05).

```csharp
// DiscordSeed — replaces Guild(string name, ulong? id = null, bool withBot = true)
/// <summary>Creates a guild, its everyone role, its owner and, by default, the bot's membership; returns the guild handle.</summary>
/// <remarks>
/// Every guild has an owner who is one of its members. Without <paramref name="ownerId"/> the owner is a new
/// ordinary user named <c>owner</c>, created for this guild in the same commit: it allocates one ID, after the
/// guild's. The owner and the bot join as ordinary members (no roles, joined at the fake's clock).
/// </remarks>
/// <param name="name">The guild name.</param>
/// <param name="id">An explicit nonzero ID for the guild, or <see langword="null"/> to allocate one.</param>
/// <param name="withBot">
/// <see langword="true"/> to make the fake's bot a member of the guild in the same commit;
/// <see langword="false"/> to create a guild the bot cannot see until it is added with
/// <see cref="SeededGuild.Member(ulong)"/>.
/// </param>
/// <param name="ownerId">
/// The ID of a user of this fake who owns the guild and joins it in the same commit, or
/// <see langword="null"/> to create the owner. <see cref="FakeDiscord.ApplicationId"/> makes the bot the owner.
/// </param>
/// <returns>A handle on the guild.</returns>
/// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
/// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero.</exception>
/// <exception cref="ArgumentException"><paramref name="ownerId"/> is the bot and <paramref name="withBot"/> is <see langword="false"/>.</exception>
/// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
/// <exception cref="InvalidOperationException">
/// The owner does not exist in this fake, the ID was already assigned in this fake, or the generator violates its contract. Nothing is created.
/// </exception>
public SeededGuild Guild(string name, ulong? id = null, bool withBot = true, ulong? ownerId = null);

// SeededGuild
/// <summary>Gets the ID of the user who owns the guild: the one given to the seed, or the one it created.</summary>
/// <remarks>The owner is a member of the guild. Remains readable after the fake has been disposed.</remarks>
public ulong OwnerId { get; }
```

La remarque de la classe `SeededGuild` dit aujourd'hui que la poignée garde « the fake and an
ID, never mutable state ». Elle reste vraie avec `OwnerId`, à condition de le dire : une phrase
s'y ajoute, du type « The owner ID is kept too: it never changes, since the fake has no
ownership transfer. ». Si un transfert de propriété est un jour modélisé, `OwnerId` devra lire
l'état ou être renommé.

Exemples d'usage dans des tests (pseudo-code) :

```csharp
async Task SeedGuild_Default_IsOwnedByAMemberWhoIsNotTheBot()
{
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test");
    using var rest = discord.CreateRestClient();

    Assert.NotEqual(discord.ApplicationId, guild.OwnerId);
    Assert.Equal(guild.OwnerId, (await rest.GetGuildAsync(guild.Id)).OwnerId);
    Assert.Equal("owner", (await rest.GetGuildUserAsync(guild.Id, guild.OwnerId)).Username);
    Assert.False((await rest.GetCurrentUserGuildsAsync().ToListAsync()).Single().IsOwner);

    var kick = await Assert.ThrowsAsync<RestException>(() => rest.KickGuildUserAsync(guild.Id, guild.OwnerId));
    Assert.Equal((HttpStatusCode.Forbidden, 50013), (kick.StatusCode, kick.Error!.Code));

    await rest.LeaveGuildAsync(guild.Id);   // a default guild can be left
}

async Task SeedGuild_OwnerId_MakesThatUserTheOwnerAndAMember()
{
    await using var discord = FakeDiscord.Create();
    var alice = discord.Seed.User("alice");
    var guild = discord.Seed.Guild("Alice's", ownerId: alice);
    using var rest = discord.CreateRestClient();

    Assert.Equal(alice, guild.OwnerId);
    Assert.Equal(alice, (await rest.GetGuildUserAsync(guild.Id, alice)).Id);
    Assert.Throws<InvalidOperationException>(() => guild.Member(alice));
}

async Task LeaveGuild_BotIsTheOwner_Returns50055()
{
    await using var discord = FakeDiscord.Create();
    var mine = discord.Seed.Guild("Mine", ownerId: discord.ApplicationId);
    using var rest = discord.CreateRestClient();

    Assert.True((await rest.GetCurrentUserGuildsAsync().ToListAsync()).Single().IsOwner);
    var leave = await Assert.ThrowsAsync<RestException>(() => rest.LeaveGuildAsync(mine.Id));
    Assert.Equal((HttpStatusCode.BadRequest, 50055), (leave.StatusCode, leave.Error!.Code));

    Assert.Throws<ArgumentException>(
        () => discord.Seed.Guild("Nowhere", withBot: false, ownerId: discord.ApplicationId));
}
```

### Conséquences

- `owner_id`, `owner`, le départ et les protections disent la même chose, sans repli à réécrire
  dans les lecteurs à venir. Les exemples de `vision.md` et des ADR restent valables tels quels.
- **Un membre de plus par guilde par défaut.** Les listes de membres et les compteurs rendent le
  propriétaire en plus du bot. C'est ce que fait Discord, et le coût que 04B avait accepté pour
  le bot.
- **Un ID de plus par guilde par défaut**, alloué après celui de la guilde. Les tests qui
  calculent un ID attendu par son rang d'allocation sont à recalculer.
- Ni dépendance, ni réflexion, ni seam NetCord nouveau.

**Tests attendus** (en plus des trois exemples) :

- Le propriétaire par défaut est membre dès le commit : faits `UserCreated` puis `GuildCreated`,
  sans `MemberAdded` ; `joined_at` lu sur l'horloge ; rien dans `Recorded.Requests`.
- Allocations : la guilde par défaut alloue son ID puis celui du propriétaire ; avec `ownerId`
  elle n'alloue que le sien ; avec ou sans le bot, mêmes IDs
  (`Guild_WithOrWithoutBot_AllocatesTheSameIds` reste vrai) ; un `id` explicite ne fixe pas
  l'ID du propriétaire.
- `ownerId` inconnu : `InvalidOperationException`, aucune guilde, aucun ID consommé.
- Guilde `withBot: false` : elle a son propriétaire, et le bot ne la voit toujours pas.
- Ban, `bulk-ban` et timeout de `guild.OwnerId` : 403 `50013`, `failed_users` ; timeout du bot
  par lui-même : 403 `50013`.
- État : `CreateGuild` sans `OwnerId` crée le propriétaire ; aucune projection de guilde ne rend
  un propriétaire nul ou égal à `0`.

**Migration des tests existants** (relevé du 2026-12-01, à refaire au moment de la tâche) :

- **Sept contournements à remplacer par `discord.Seed.Guild(…, ownerId: …)`** :
  `Rest/Guilds/GetGuildTests.cs:46`, `Rest/Members/RemoveAndAddMemberTests.cs:89`,
  `Rest/Bans/BanUserTests.cs:251`, `Rest/Bans/UnbanAndBulkBanTests.cs:174`,
  `Rest/Users/CurrentUserGuildsRoutesTests.cs:141, 442, 460`. `State/GuildStateTests.cs:132` et
  `State/FakeDiscordStateTests.cs:501, 794` passent aussi un `OwnerId`, mais restent des tests
  d'état.
- **Attentes sur `owner_id` = le bot** : `Rest/Guilds/GetGuildTests.cs:31, 209`,
  `Rest/Guilds/ModifyGuildTests.cs:160` attendent désormais `guild.OwnerId`.
  `State/GuildStateTests.cs:128-144` (`EffectiveOwnerId_…`) est à réécrire sur l'invariant.
- **Timeout du propriétaire** : `Rest/Members/ModifyMemberTests.cs:190-208` vise le bot comme
  propriétaire effectif ; il vise désormais `guild.OwnerId`, et un cas « le bot lui-même »
  s'ajoute.
- **Compteurs et listes de membres** (un de plus) : `Facade/DiscordSeedTests.cs:85, 104, 295,
  310, 460`, `State/GuildAccessTests.cs:37, 79, 189`, `State/GuildStateTests.cs:121`,
  `State/FakeDiscordStateTests.cs:572`, `Rest/Guilds/GetGuildTests.cs:67, 161`,
  `Rest/Users/CurrentUserGuildsRoutesTests.cs:79, 293`, `Rest/Members/ReadMembersTests.cs`
  (listes et pagination), `Conformance/Rest/GuildsConformanceTests.cs:45, 121`,
  `Conformance/Rest/UsersConformanceTests.cs:88`, `Conformance/Rest/MembersConformanceTests.cs:69-78`.
- **Premier fait d'une guilde** : `Facade/DiscordSeedTests.cs:65, 78, 100` attendent un
  `GuildCreated` seul ou en tête ; un `UserCreated` le précède.
- **État nu** : 47 appels à `CreateGuild(new CreateGuildInput(…))` dans 16 fichiers de tests.
  Ceux qui comparent un ID à `IdAt(instant, compteur)` ou qui comptent les faits et les
  utilisateurs après une guilde sont à ajuster ; `StateTestSupport.Seed` (`:28-30`) en sert la
  plupart.
- **Skill `fake-rest-endpoint`** : la puce « Propriétaire » (l. 160-161) et les mentions
  « propriétaire stocké, sinon le bot » (l. 65, 94) décrivent le repli supprimé.

**Tâches impactées.**

- **M1-DEBT-09** (fusionnée) a fait citer UR-026 et M1-ADR-04D par la puce « Propriétaire » de
  la skill `fake-rest-endpoint` : `M1-06` réécrit cette puce sur l'invariant.
- **M2-10, M3-ADR-09, M3-02** : § 4.
- **M3-ADR-09, commande de test qui retire le bot d'une guilde** (renvoyée par 04B, § 3) : elle
  doit tenir l'invariant « le propriétaire est membre ». Quand le bot est propriétaire, elle
  refuse le retrait, comme `DELETE /users/@me/guilds/{guild_id}` rend `50055` ; elle ne laisse
  jamais une guilde dont le propriétaire n'est plus membre.
- **M4-REST-05** : remplace la règle provisoire du § 3 et lit le propriétaire stocké.

**Tâche à créer** (l'orchestrateur l'ajoute à `docs/roadmap.md`) :

- `M1-06` — Propriétaire des guildes (amendement 04D) : `Seed.Guild(…, ownerId)`,
  `SeededGuild.OwnerId`, propriétaire synthétique et adhésion du propriétaire dans le commit de
  création et dans `GuildCreated`, `OwnerId` non nullable, retrait d'`EffectiveOwnerId` et des
  replis, règle provisoire unique « bot ou propriétaire » (timeout compris), migration des tests
  ci-dessus, notes de parité (ci-dessous), skill `fake-rest-endpoint` — rest-implementer —
  M1-ADR-04D, M1-REST-10. À placer avant la suite de M1-ADR-04E, qui touche aussi
  `SeededGuild.cs`.

**Parité.** Aucune ligne promue ni exclue par cet amendement. `M1-06` mettra à jour les notes de
`rest.md` pour `GET /guilds/{guild_id}`, `GET /users/@me/guilds`,
`DELETE /users/@me/guilds/{guild_id}`, `DELETE /guilds/{guild_id}/members/{user_id}`,
`PATCH /guilds/{guild_id}/members/{user_id}` et les lignes de ban, et celles de `errors.md` pour
`50013` et `50055`. Ces lignes restent 🟡 : UR-019, UR-025 et UR-027 sont ouverts.

L'hypothèse 3 d'**UR-016** est caduque pour sa partie « `owner_id` d'une guilde sans
propriétaire dans l'état = ID du bot » : il n'y a plus de guilde sans propriétaire. `M1-06`
retire donc de la note `rest.md` de `GET /guilds/{guild_id}` le passage sur `owner_id` et son
« à confirmer (UR-016) », ainsi que le renvoi à UR-026 des notes de `GET /users/@me/guilds` et
de `DELETE /users/@me/guilds/{guild_id}`. Les autres points d'UR-016 (`region`,
`approximate_presence_count`, limites) restent ouverts.

---

## Amendement 04E — Seed d'un ban

- **Statut** : Accepté
- **Date** : 2026-12-02
- **Auteur** : agent `architect`
- **Tâche** : M1-ADR-04E

### Contexte

M1-REST-09 a livré les bans par REST : l'état sait bannir (`BanGuildUser`), mais le seed ne
l'expose pas. Deux besoins restent sans réponse publique :

- **Un ban que le bot n'a pas posé.** Lire, lister ou lever un ban, ou vérifier qu'un banni ne
  peut pas revenir (`40007`), demande aujourd'hui un `BanGuildUserAsync` de mise en place, qui
  entre dans `Recorded.Requests` et, en M3, dans les dispatchs.
- **Un ban dans une guilde sans le bot.** Le REST y répond `50001` : un test passe par l'état
  (`State.BanGuildUser(StateCaller.Fixture, …)`, `Rest/Bans/UnbanAndBulkBanTests.cs:82`).

Sources (`discord-api-docs` @ `639452bd`) : `PUT /guilds/{guild_id}/bans/{user_id}` déclenche
`GUILD_BAN_ADD` (`developers/resources/guild.mdx:1185-1200`), et le retrait d'un membre
`GUILD_MEMBER_REMOVE` (`developers/events/gateway-events.mdx:866`). Un ban porte `user` et
`reason`, nulle si absente (`GuildBanResponse` de la spec @ `65423001`). Que l'utilisateur banni
n'ait pas à être membre n'est écrit dans aucune de ces pages : c'est un comportement connu de
Discord, déjà celui de l'état depuis M1-REST-09 (`BanUserInput`, test
`Rest/Bans/BanUserTests.cs:56`). L'ordre des deux events et la forme de la purge sont les
hypothèses d'UR-027.

### Options

**A — Rien dans le seed.** Les tests bannissent par REST. Impossible dans une guilde sans le bot,
et la mise en place se mêle à ce que le test observe.

**B — `guild.Ban(userId, reason)`.** Une méthode de la poignée de guilde, à côté de `Member` et
`Role`, qui passe par l'opération d'état de la route avec l'appelant `Fixture`.

**C — Un ban à la création du membre** (`guild.Member("alice", banned: true)`). Un banni n'est
pas membre : l'option décrirait un état que l'état interdit.

### Décision

**Option B.** `guild.Ban(userId, reason)` fait ce que fait la route, sans purge et sans passer
par le REST. C'est la règle de `Reaction` (UR-015) : le seed joue le geste d'un autre que le bot,
ici un modérateur, par la même mutation que la route.

- **Qui peut être banni.** Tout utilisateur du fake, membre ou non. Un utilisateur inconnu lève
  `InvalidOperationException`, comme toute référence absente.
- **Un membre banni cesse d'être membre**, dans le même commit. C'est l'invariant de l'état
  (un banni n'est jamais membre), tenu pour tout appelant. `guild.Ban` est donc la première
  méthode du seed qui retire quelque chose ; elle ne retire que ce que le ban retire chez
  Discord.
- **Déjà banni** : comme la route, l'appel est accepté et la raison est remplacée. Rien n'est
  publié si elle est identique.
- **Refusés** :
  - le bot (`ArgumentException`). Retirer le bot d'une guilde est une commande de test de la
    Gateway, renvoyée à M3-ADR-09 par 04B ; un ban du bot en serait un second chemin, et sans
    issue, puisque le seed ne lève pas de ban ;
  - le propriétaire de la guilde (`InvalidOperationException`) : invariant de 04D, il reste
    membre.
- **Raison** : stockée telle quelle, `null` pour aucune. Pas de borne de longueur, comme
  l'en-tête `X-Audit-Log-Reason` aujourd'hui.
- **Pas de purge.** Le seed n'a pas de `delete_message_seconds` : les messages du banni restent.
  Une mise en place qui veut un salon purgé n'y sème pas ces messages. Le paramètre pourra
  s'ajouter en dernier sans casser d'appel.
- **Valeur de retour** : l'ID de l'utilisateur, comme `Member(ulong)`. Un ban n'a pas d'ID
  propre (clé `(guildId, userId)`), et le retour permet
  `var spammer = guild.Ban(discord.Seed.User("spammer"))`.
- **Guilde sans le bot** : le ban s'y pose librement, le seed n'étant pas soumis au contrôle
  d'accès (04B).
- **Faits** : ceux de la route, dans son ordre. `MemberRemoved` si l'utilisateur était membre,
  puis `BanAdded` ; `BanUpdated` pour une raison remplacée. Une Gateway connectée en fera
  `GUILD_MEMBER_REMOVE` et `GUILD_BAN_ADD` (M3-03), ce qui sert aussi à tester un bot qui réagit
  à un ban posé par un modérateur. Rien n'entre dans `Recorded.Requests`.
- **Après le ban**, `guild.Member(userId)` lève `InvalidOperationException` : l'état refuse
  l'adhésion d'un banni à tout appelant, comme `PUT /guilds/{guild_id}/members/{user_id}` rend
  `40007`. Le seed ne lève pas de ban ; `UnbanGuildUserAsync` le fait.

**Hors du seed en v1** : lever un ban, bannir en lot, purger des messages, bannir le bot.

**Rejeté :**

- *`Ban(string username)`,* qui créerait l'utilisateur comme `Member(string)`. Un banni existe
  d'abord ailleurs : `guild.Ban(discord.Seed.User("spammer"))` le dit en une ligne.
- *Lever `InvalidOperationException` sur un second ban,* comme sur une double adhésion. La route
  l'accepte ; deux comportements pour une même mutation demanderaient un drapeau dans l'état.
- *Refuser de bannir un membre,* pour que le seed ne retire jamais rien. Le test devrait alors
  choisir entre « alice a été membre » et « alice est bannie », et un bot connecté ne verrait
  jamais l'expulsion qui accompagne un ban.
- *Une poignée `SeededBan`.* Rien ne se crée sous un ban.

### API publique proposée

```csharp
// SeededGuild
/// <summary>Bans a user from the guild, as a moderator other than the bot would, and returns the same user ID.</summary>
/// <remarks>
/// The user need not be a member; a member is removed from the guild in the same commit. No message is deleted.
/// Banning a banned user replaces the reason, as the route does. The state publishes the same changes as
/// <c>PUT /guilds/{guild_id}/bans/{user_id}</c>, with no REST request. A banned user cannot be added with
/// <see cref="Member(ulong)"/> until the ban is lifted through REST.
/// </remarks>
/// <param name="userId">The ID of a user of this fake, other than the bot and the guild owner.</param>
/// <param name="reason">The reason of the ban, or <see langword="null"/> for none.</param>
/// <returns><paramref name="userId"/>.</returns>
/// <exception cref="ArgumentException"><paramref name="userId"/> is the bot.</exception>
/// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
/// <exception cref="InvalidOperationException">The guild or the user does not exist in this fake, or the user owns the guild.</exception>
public ulong Ban(ulong userId, string? reason = null);
```

Exemple d'usage dans un test (pseudo-code) :

```csharp
async Task SeedBan_Member_IsBannedAndNoLongerAMember()
{
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test");
    var alice = guild.Member("alice");
    var spammer = guild.Ban(discord.Seed.User("spammer"));   // never a member
    using var rest = discord.CreateRestClient();

    Assert.Equal(alice, guild.Ban(alice, "raid"));

    Assert.Empty(discord.Recorded.Requests);                 // the seed is not a REST request
    Assert.Equal("raid", (await rest.GetGuildBanAsync(guild.Id, alice)).Reason);
    Assert.Null((await rest.GetGuildBanAsync(guild.Id, spammer)).Reason);
    var gone = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildUserAsync(guild.Id, alice));
    Assert.Equal(10007, gone.Error!.Code);
    Assert.Throws<InvalidOperationException>(() => guild.Member(alice));

    Assert.Throws<ArgumentException>(() => guild.Ban(discord.ApplicationId));
    Assert.Throws<InvalidOperationException>(() => guild.Ban(guild.OwnerId));
}
```

### Conséquences

- Les tests de lecture, de levée et de `40007` n'ont plus de ban de mise en place dans le
  journal ; le ban dans une guilde sans le bot ne passe plus par l'état.
- Aucun changement d'état : l'opération existe, avec son ordre de faits. Le seed gagne une
  méthode, et `SeedGuard` les messages des refus qu'il ne décrivait pas encore (utilisateur
  banni, propriétaire).
- Avec une Gateway connectée, `guild.Ban` est un geste de modérateur que le bot observe, sans
  API de plus.

**Tests attendus** (en plus de l'exemple) :

- Faits et ordre : `MemberRemoved` puis `BanAdded` pour un membre ; `BanAdded` seul pour un
  non-membre ; raison remplacée ⇒ `BanUpdated` ; même raison ⇒ aucun fait.
- Les messages du banni restent lisibles.
- Utilisateur inconnu : `InvalidOperationException`, rien d'écrit.
- Guilde `withBot: false` : le ban s'y pose ; `UnbanGuildUserAsync` y rend `50001` et le ban
  reste en place.
- Un ban seedé se liste (`GetGuildBansAsync`), se lève (`UnbanGuildUserAsync`, puis
  `guild.Member` réussit) et bloque `PUT …/members/{user_id}` (`40007`).

**Migration des tests existants.**

- `Rest/Bans/UnbanAndBulkBanTests.cs:82` : `elsewhere.Ban(carol)` remplace l'appel à l'état.
- Les bans de **mise en place** posés par REST peuvent passer au seed quand le ban n'est pas
  l'acte testé, au choix de l'implementer : `Rest/Bans/ReadBansTests.cs:22, 92-95, 113, 132,
  153`, `Rest/Bans/UnbanAndBulkBanTests.cs:26, 48, 107, 142`,
  `Conformance/Rest/BansConformanceTests.cs:40, 73-74, 90`. Les tests du `PUT` lui-même
  (`Rest/Bans/BanUserTests.cs`) ne bougent pas.

**Tâche impactée.** M1-ADR-04E a une seconde étape d'implémentation dans la roadmap
(rest-implementer). Elle dépend de `M1-06` : même fichier `Seed/SeededGuild.cs`, et le refus du
propriétaire s'appuie sur l'invariant de 04D.

**Parité.** Aucune ligne modifiée : un seed réussi n'est pas une preuve de parité. Les lignes de
ban restent 🟡 (UR-027).

---

## Amendement 05C — Seed d'un message épinglé

- **Statut** : Accepté
- **Date** : 2026-12-02
- **Auteur** : agent `architect`
- **Tâche** : M1-REST-05C (conception ; complète UR-015 et UR-018)

### Contexte

M1-REST-05 a livré les pins par REST. Par cette voie le bot est toujours celui qui épingle, et
chaque pin crée un message système type 6. Un test qui a besoin de pins déjà là (lister, paginer,
dépingler, atteindre la limite de 250) passe aujourd'hui par l'état :
`State.CreateMessage(StateCaller.Fixture, new CreateMessageInput(…, Pinned: true))`, derrière
`PinsTestSupport.SeedPinned`, appelé treize fois dans `Rest/Pins/`.

Ce qui contraint la décision :

- `pinned_at` n'est pas une propriété du message mais du pin (`MessagePin` de NetCord, objet
  *message pin* des docs : `developers/resources/message.mdx:889-890`). Il ne se déduit d'aucun
  Snowflake.
- NetCord pagine `GET /channels/{channel_id}/messages/pins` par `before`, écrit à la seconde
  (`timestamp.ToString("s")`, `NetCord/Rest/RestClient.Channel.cs:705` @ `670c3a8b`), et
  Discord compare ce curseur de façon exclusive. D'où la règle d'UR-018 : dans un salon,
  `pinned_at` est tronqué à la seconde et strictement croissant
  (`max(horloge, dernier pin + 1 s)`). Sans elle, deux pins de la même seconde, ce qui est le
  cas de toute paire avec l'horloge virtuelle figée, se perdent à la page suivante.
- Un message système type 6 est un « automatic message sent when a message is pinned »
  (`message.mdx:377-378`) : il raconte un geste, avec son auteur.
- `CHANNEL_PINS_UPDATE` porte `last_pin_timestamp` et tient à jour le salon en cache
  (`developers/events/gateway-events.mdx:685-696`).

### Options

**A — Un paramètre `pinned`** : `general.Message("rules", alice, pinned: true)`. Le plus court à
lire. Chaque réglage de message à venir (date de pin, type, réponse) changerait la signature,
ce que l'[ADR 0013](0013-channel-hierarchy-and-types.md), § 6, a écarté pour les salons.

**B — Des options de message** : `general.Message("rules", alice, options: new() { Pinned = true })`.
Plus long de quelques caractères, extensible sans casser d'appel, et de la même forme que
`SeededChannelOptions`.

**C — Un geste séparé** : `general.Pin(messageId, userId)`, à la manière de `Reaction`. Il
rejouerait la route (faits, message système type 6 au nom de `userId`). Fidèle au geste, mais
une mise en place de dix pins sèmerait dix messages système que le test n'a pas demandés, dans
la liste des messages comme dans `last_message_id`.

**D — Une poignée de message** (`channel.Message(…)` rendrait un `SeededMessage` avec `Pin` et
`Reaction`). Déjà écartée par UR-015 : `Message` rend un ID.

### Décision

**Option B.** Le message naît épinglé : la mise en place décrit un état, pas un geste.

- **`SeededMessageOptions`**, dernier paramètre facultatif de `Message` sur les trois poignées
  qui en ont un (`SeededTextChannel`, `SeededVoiceChannel`, `SeededDMChannel`), après `id`,
  comme `options` suit `id` pour les salons. Une seule propriété aujourd'hui : `Pinned`.
  `options: null` et `Pinned = false` donnent le message d'avant l'amendement.
- **`pinned_at` : la règle d'UR-018, sans exception pour le seed.** L'instant d'un pin seedé est
  celui de l'horloge, tronqué à la seconde, et au moins une seconde après le pin le plus récent
  du salon. Dans un salon, les `pinned_at` sont donc strictement croissants dans l'ordre où les
  pins sont posés, que le pin vienne du seed ou du REST ; la liste, rendue du plus récent au
  plus ancien, est l'ordre inverse. Avec l'horloge figée, N pins seedés s'espacent d'une
  seconde.
- **`pinned_at` ne dépend pas de l'ID du message.** Un `id` explicite fixe la date du message,
  pas celle du pin : un message vieux de quinze jours peut être épinglé maintenant. Le fake ne
  compare pas les deux.
- **Pas de message système type 6.** Il aurait un auteur, que le seed devrait demander, un ID,
  et une place dans la liste des messages et dans `last_message_id`. Un test qui veut le geste
  entier l'obtient par `PinMessageAsync`.
- **Limite de 250 pins par salon** : un 251ᵉ message seedé épinglé lève
  `InvalidOperationException` sans rien créer ni allouer. L'invariant vaut pour le seed, comme
  les limites de l'ADR 0013.
- **`last_pin_timestamp`** du salon prend l'instant du pin, dans le même commit.
- **Faits** : `MessageCreated`, dont le message porte déjà `pinned: true`, puis
  `ChannelPinsUpdated` avec le nouveau `last_pin_timestamp`. Le second fait est **nouveau** :
  aujourd'hui l'état change `last_pin_timestamp` sans rien publier, et un client connecté
  garderait un salon périmé en cache. Pas de `MessageEdited` : le message n'a jamais existé non
  épinglé. Rien n'entre dans `Recorded.Requests`.
- **Ensuite, un pin seedé est un pin** : `UnpinMessageAsync` le retire, un second
  `PinMessageAsync` ne fait rien, la suppression du message le retire des pins.

**Hors du seed en v1** : une date de pin explicite, et le pin d'un message existant par un autre
utilisateur que le bot.

- *Date explicite* (`PinnedAt`). Elle devrait rester à la seconde et unique dans le salon, sans
  quoi la pagination de NetCord perd des pins. Aucun test du dépôt n'en a besoin : l'ordre de
  seed donne l'ordre des pins, et `MessagePin.PinnedAt` se lit par REST. La classe d'options
  l'accueillera sans casser d'appel.
- *Pin en direct par un tiers* (option C). Utile avec une Gateway connectée ; à reprendre avec
  les commandes de test de M3-ADR-09 plutôt que d'ajouter au seed un second chemin vers un pin.

**Rejeté :** l'option A (signature à rouvrir à chaque réglage) ; l'option C comme seule voie
(bruit des messages système) ; l'option D (UR-015) ; un message système facultatif
(`PinnedBy = alice`), qui ferait d'une option d'état un geste à moitié joué ; un `pinned_at` égal
à la date du message (deux pins de la même milliseconde, et un ordre de pins qui suivrait les
IDs plutôt que les gestes).

### API publique proposée

`Message` garde ses trois premiers paramètres sur les trois poignées.

**Chaque poignée garde sa documentation actuelle** : son `<summary>`, sa `<remarks>` sur la date
tirée d'un `id` explicite, ses `<param>` et ses exceptions, dont celle de `SeededDMChannel`
(« the author is unknown or is not a participant of the channel »). L'amendement n'y ajoute
que deux choses : `<param name="options">` et, dans l'`InvalidOperationException`, la clause
« or the channel already has 250 pinned messages ». Le bloc ci-dessous montre ces ajouts sur la
doc de `SeededTextChannel` ; il ne remplace pas celle des deux autres poignées.

```csharp
namespace Enx.NetCord.Testing;

/// <summary>Optional settings of a seeded message.</summary>
public sealed class SeededMessageOptions
{
    /// <summary>Gets whether the message is created already pinned.</summary>
    /// <remarks>
    /// The pin time is the fake's clock cut to the second, and at least one second after the most recent pin of
    /// the channel: in one channel, pins are strictly ordered in the order they are made, by the seed or through
    /// REST. It does not depend on the message ID. No "pinned a message" system message is created.
    /// </remarks>
    public bool Pinned { get; init; }
}

// SeededTextChannel (same two additions on SeededVoiceChannel and SeededDMChannel, whose own docs are kept)
// — replaces Message(string content, ulong authorId, ulong? id = null)
/// <summary>Creates a message by the specified user and returns the message ID.</summary>
/// <remarks>
/// With an explicit <paramref name="id"/> the message timestamp is the millisecond encoded in that ID, so a test can
/// compose a snowflake to seed an old message; fixtures need not be created in chronological order.
/// </remarks>
/// <param name="content">The message content.</param>
/// <param name="authorId">The ID of a user of this fake.</param>
/// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
/// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
/// <returns>The message ID.</returns>
/// <exception cref="ArgumentNullException"><paramref name="content"/> is <see langword="null"/>.</exception>
/// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero.</exception>
/// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
/// <exception cref="InvalidOperationException">
/// The channel or the author does not exist in this fake, the ID was already assigned, or the channel already has 250 pinned messages.
/// </exception>
public ulong Message(string content, ulong authorId, ulong? id = null, SeededMessageOptions? options = null);
```

Exemple d'usage dans un test (pseudo-code) :

```csharp
async Task SeedMessage_Pinned_IsListedNewestPinFirstWithoutSystemMessage()
{
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test");
    var general = guild.TextChannel("general");
    var alice = guild.Member("alice");
    var rules = general.Message("rules", alice, options: new() { Pinned = true });
    var faq = general.Message("faq", alice, options: new() { Pinned = true });
    using var rest = discord.CreateRestClient();

    var pins = await rest.GetChannelPinsAsync(general.Id).ToListAsync();

    Assert.Equal([faq, rules], pins.Select(pin => pin.Message.Id));
    Assert.Equal(TimeSpan.FromSeconds(1), pins[0].PinnedAt - pins[1].PinnedAt);   // frozen clock
    Assert.True((await rest.GetMessageAsync(general.Id, rules)).IsPinned);
    Assert.Equal(2, (await rest.GetMessagesAsync(general.Id).ToListAsync()).Count); // no type 6 message

    await rest.UnpinMessageAsync(general.Id, rules);                                // a seeded pin is a pin
    Assert.Equal([faq], (await rest.GetChannelPinsAsync(general.Id).ToListAsync()).Select(pin => pin.Message.Id));
}
```

### Conséquences

- Les tests de pins n'ont plus besoin de l'état interne, et un utilisateur de la bibliothèque
  peut mettre en place des pins qu'il n'aurait pu créer qu'au nom du bot.
- Un type public de plus (`SeededMessageOptions`), d'une propriété. Il est le point d'entrée des
  prochains réglages de message ; plusieurs tests créent aujourd'hui par l'état des messages
  système (`CreateMessageInput(…, Type: 1)`), sans que cet amendement en décide.
- L'état publie un fait de plus pour un message créé épinglé (`ChannelPinsUpdated`) : seul
  changement de comportement interne.
- `SeedGuard.Describe` gagne un message pour `StateFailureKind.MaxPins`, que le seed ne
  rencontrait pas : « Channel {id} already has 250 pinned messages. ». Sans lui, l'exception du
  251ᵉ pin porterait le texte par défaut du refus d'état.
- UR-018 est levé pour son point 2 (pas de seed public de pin) ; son point 1 (`pinned_at` à la
  seconde) reste la règle, étendue au seed.

**Tests attendus** (en plus de l'exemple) :

- `last_pin_timestamp` du salon (`GetChannelAsync`) vaut le `pinned_at` du dernier pin seedé.
- Faits : `MessageCreated` (message `pinned: true`) puis `ChannelPinsUpdated` ; aucun
  `MessageEdited` ; `Recorded.Requests` vide.
- Ordre mixte : pin seedé, pin par REST, pin seedé ⇒ trois `pinned_at` strictement croissants,
  à la seconde ; pagination de `GetChannelPinsAsync` avec `BatchSize` inférieur au nombre de
  pins, sans perte ni doublon.
- Horloge avancée entre deux pins seedés : le second prend l'instant de l'horloge.
- `id` explicite ancien et `Pinned` : `timestamp` du message tiré de l'ID, `pinned_at` de
  l'horloge.
- 251ᵉ pin seedé : `InvalidOperationException`, aucun message créé, aucun ID consommé.
- DM, group DM et salon vocal : même comportement ; dans un salon privé, l'auteur reste soumis
  à la règle des participants (ADR 0014).
- `options: null`, `new()` et `Pinned = false` : message non épinglé, un seul fait.

**Migration des tests existants.**

- `Rest/Pins/PinsTestSupport.SeedPinned` disparaît ou devient un appel au seed public. Ses
  treize appelants : `Rest/Pins/PinMessageTests.cs:150, 172, 175, 300, 301, 318`,
  `Rest/Pins/GetChannelPinsTests.cs:62, 79, 80, 97, 185, 186`,
  `Rest/Pins/UnpinMessageTests.cs:88`. Ils reçoivent un ID de salon : ceux d'un DM
  (`GetChannelPinsTests.cs:97`) passent par `discord.Seed.DMChannel(alice)`, qui remplace
  aussi `PinsTestSupport.OpenDm`.
- `State/PinStateTests.cs:16, 19` restent des tests d'état. Un test d'état qui compte les faits
  d'un message créé épinglé en attend deux.

**Tâche impactée.** M1-REST-05C a une seconde étape d'implémentation dans la roadmap
(rest-implementer). Elle ne dépend pas de `M1-06` et ne touche pas les mêmes fichiers de `src/`
(`Seed/Seeded{Text,Voice,DM}Channel.cs`, `Seed/SeededMessageOptions.cs`,
`State/FakeDiscordState.Messages.cs`).

**Parité.** Aucune ligne modifiée. `gateway.md` `CHANNEL_PINS_UPDATE` gagne une source de plus
quand M3-03 traduira `ChannelPinsUpdated`.
