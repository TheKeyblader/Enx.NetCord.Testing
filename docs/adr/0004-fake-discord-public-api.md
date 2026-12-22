# 0004 — Façade FakeDiscord, seed, journal et création des clients

- **Statut** : Acceptée
- **Date** : 2026-11-26
- **Auteur** : agent `architect`
- **Tâches liées** : M1-ADR-04, M1-02, M1-04, M2-ADR-07, M3-ADR-09, M5-ADR-10 ; amendements : M1-ADR-04B,
  M1-ADR-04D, M1-ADR-04E, M1-REST-05C, M1-ADR-04F, M2-05C, M2-07C, M1-ADR-04G, M1-ADR-04K, M2-13C, M1-ADR-04M,
  M3-ADR-VOICE, M3-ADR-PRESENCE
- **Amendements** :
  - [04B — Adhésion du bot aux guildes seedées](#amendement-04b--adhésion-du-bot-aux-guildes-seedées)
    (**Accepté**, 2026-11-28)
  - [04D — Propriétaire des guildes seedées](#amendement-04d--propriétaire-des-guildes-seedées)
    (**Accepté**, 2026-12-02)
  - [04E — Seed d'un ban](#amendement-04e--seed-dun-ban) (**Accepté**, 2026-12-02)
  - [05C — Seed d'un message épinglé](#amendement-05c--seed-dun-message-épinglé) (**Accepté**, 2026-12-02)
  - [04F — Retrait d'un membre et pin par un tiers](#amendement-04f--retrait-dun-membre-et-pin-par-un-tiers)
    (**Accepté**, 2026-12-02)
  - [04I — Composants d'un message seedé](#amendement-04i--composants-dun-message-seedé)
    (**Accepté**, 2026-12-20)
  - [04J — Permissions de commande posées par le seed](#amendement-04j--permissions-de-commande-posées-par-le-seed)
    (**Proposé**, 2026-12-20)
  - [04G — Gestes d'un tiers dans un salon](#amendement-04g--gestes-dun-tiers-dans-un-salon)
    (**Proposé**, 2026-12-21)
  - [04K — Rôles, pseudo et timeout d'un membre par le seed](#amendement-04k--rôles-pseudo-et-timeout-dun-membre-par-le-seed)
    (**Proposé**, 2026-12-22)
  - [04L — Application installée dans une guilde sans utilisateur bot](#amendement-04l--application-installée-dans-une-guilde-sans-utilisateur-bot)
    (**Proposé**, 2026-12-22)
  - [04M — Réponse d'un tiers à un message par le seed](#amendement-04m--réponse-dun-tiers-à-un-message-par-le-seed)
    (**Proposé**, 2026-12-22)
  - [04N — Un tiers en vocal par le seed](#amendement-04n--un-tiers-en-vocal-par-le-seed) (**Proposé**, 2026-12-22)
  - [04O — Présence d'un tiers par le seed](#amendement-04o--présence-dun-tiers-par-le-seed) (**Proposé**, 2026-12-22)

## Contexte

Un test doit pouvoir créer un salon, donner son ID au bot et relire ce que le bot a envoyé, sans connaître le
routeur ni construire un `JsonModel`. Deux exemples du dépôt divergent : dans `vision.md`,
`TextChannel("welcome", out var welcome)` renvoie la guilde ; dans l'[ADR 0003](0003-state-model-and-concurrency.md),
`TextChannel("general")` renvoie le salon. Il faut aussi distinguer « Ce message existe-t-il ? » (état,
lisible par REST) de « Le bot a-t-il tenté ce POST ? » (journal, même en cas d'échec).

Seams **publics** : `RestClient(IToken, RestClientConfiguration?)` (`RequestHandler`, `Hostname`, **pas de `Token`**),
`BotToken(string)`, `GatewayClient(IEntityToken, GatewayClientConfiguration?)` (`netcord` @ `bb5f4e13`). Le temps d'un
Snowflake se déduit de ses 42 bits hauts : c'est observable par `before` et par le refus de suppression multiple
au-delà de deux semaines (`50034`).

## Options

### Option A — Fabrique et seed qui renvoie la ressource créée

`var channel = discord.Seed.Guild("Test").TextChannel("general");` La lecture va du parent vers l'enfant ; pour
deux salons frères, on nomme la guilde une fois. Le test garde des IDs ou des poignées, jamais les entités du
fake. Le client est un vrai `RestClient`.

### Option B — Builder de scénario qui conserve le parent

`var guild = discord.Seed.Guild("Test").TextChannel("general", out var general);` Les fratries se déclarent en
une chaîne, mais pour envoyer un message il faut changer de variable ; offrir les deux formes pérenniserait
deux conventions par relation. Un builder différé avec `Build()` ajouterait un instant où l'ID existe sans que
le salon soit lisible par le bot.

## Décision

**Option A.** `Create` crée immédiatement l'état de l'ADR 0003, l'identité du bot et son application. Chaque fake
possède ses réservations d'IDs, ses transports et son journal ; deux fakes peuvent produire les mêmes IDs sans
jamais partager d'objet. Les dépendances injectées restent la propriété du test. Pas de singleton, de conteneur
DI ni de dépendance à un framework d'assertion.

**Identité et clients.** L'application et l'utilisateur bot partagent **un** ID. Avec un token brut, l'ID non nul
qu'encode `new BotToken(raw)` fait foi ; `ApplicationId`, s'il est renseigné, doit lui être égal ; un ID nul ou
un désaccord est une erreur d'argument de `Create`. Sans token, on prend `ApplicationId` ou on alloue un ID,
puis on construit un token synthétique, sans secret ni hasard. Chaque `CreateRestClient()` équivaut à
`new RestClient(botToken, new RestClientConfiguration { Hostname = …, RequestHandler = handler, RateLimitManager = noWait })` :
le gestionnaire de quotas sans attente de l'[ADR 0005](0005-rest-routing-and-pipeline.md) évite que le limiteur
par défaut de NetCord dorme en temps réel **avant** le handler, hors de l'horloge virtuelle. Le hostname ne coupe
pas le réseau : c'est le handler en mémoire, sans repli HTTP. Handler **et** gestionnaire sont neufs par client ;
routeur, état et journal sont partagés. L'appelant dispose son client sans fermer le fake. `DisposeAsync` du fake
est idempotent et interdit ensuite seed, journal, création de client et requête par un ancien client
(`ObjectDisposedException`) ; une valeur détachée reste lisible. `CreateGatewayClient` et
`CreateShardedGatewayClient` branchent *aussi* le REST du client sur ce fake et remplacent WebSocket et
compression ([ADR 0009](0009-gateway-fake.md)) ; Hosting réutilise ce branchement (M5-ADR-10).

**Seed immédiat.** Un appel réussi vaut un commit dans l'état (ADR 0003), avec les notifications d'une mutation,
sans requête REST fictive. `Guild` crée aussi `@everyone`. Les poignées gardent le fake et un ID, pas une ligne
d'état ; les feuilles renvoient un `ulong` utilisable par NetCord. `Member("alice")` crée l'utilisatrice et son
adhésion atomiquement, `Member(userId)` inscrit une utilisatrice existante. Les références numériques sont
résolues dans **ce** fake. Parent supprimé, référence absente, double adhésion : échec avant commit
(`InvalidOperationException`). Le seed s'étend : salons de tout type ([ADR 0013](0013-channel-hierarchy-and-types.md), § 6),
salons privés ([ADR 0014](0014-private-channels-dm-and-group-dm.md), § 3) et les amendements ci-dessous.

**Fixtures historiques : un ID facultatif, pas deux sources de temps.** `id: null` suit l'allocation normale. Un
`id` explicite est non nul (`ArgumentOutOfRangeException` sinon) ; sa milliseconde encodée donne la date de
création de l'entité, sans comparaison au dernier ID généré ni changement de l'horloge. `joined_at` vient de
l'horloge. Pas d'argument `createdAt` : pour une date historique le test compose le Snowflake, si bien que l'ID
et le `timestamp` du message ne se contredisent pas. Tout nouvel ID, **explicite ou généré**, ne doit jamais
avoir été attribué dans ce fake (suppression comprise) : `InvalidOperationException` avant commit, sans
écrasement ni nouvelle tentative.

**Journal.** `Recorded.Requests` est une photographie détachée des tentatives arrivées au handler et terminées,
dans l'ordre d'ajout, une par tentative (erreurs HTTP comprises), ajoutée avant de rendre la réponse ou de
propager un échec ; sans réponse HTTP, le statut est `null`. Elle est copiée en profondeur (aucun flux, aucun
`JsonDocument` à disposer, aucun objet de l'état). Pas de remise à zéro : le test garde une photographie avant
l'action. Le journal n'est ni source d'état ni barrière Gateway. Le template est le chemin de la spec sans
méthode, query ni `/api/v10` (`null` si non résolu) ; aucun en-tête n'est enregistré et les tokens de route sont
masqués ; les corps sont des JSON détachés (multipart : `payload_json`) ; un corps absent ou illisible donne `null`.

## API publique proposée

```csharp
namespace Enx.NetCord.Testing;

/// <summary>Hosts one isolated in-memory Discord for a test.</summary>
public sealed class FakeDiscord : IAsyncDisposable
{
    public static FakeDiscord Create(FakeDiscordOptions? options = null);
    public DiscordSeed Seed { get; }
    public DiscordRecording Recorded { get; }
    /// <summary>Creates a caller-owned NetCord client authenticated against this fake.</summary>
    public RestClient CreateRestClient();
    /// <summary>Closes the fake and invalidates its transports and builders.</summary>
    public ValueTask DisposeAsync();
}

/// <summary>Configures an isolated in-memory Discord (ADR 0003 adds the clock and the ID source).</summary>
public sealed class FakeDiscordOptions
{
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
    public ulong User(string username, ulong? id = null);
}

/// <summary>Identifies a seeded guild and creates its child fixtures.</summary>
public sealed class SeededGuild
{
    public ulong Id { get; }
    public SeededTextChannel TextChannel(string name, ulong? id = null);
    public ulong Role(string name, ulong? id = null);
    public ulong Member(string username, ulong? id = null);   // creates the user and the membership together
    public ulong Member(ulong userId);                         // adds an existing user
}

/// <summary>Identifies a seeded guild text channel and creates message fixtures.</summary>
public sealed class SeededTextChannel
{
    public ulong Id { get; }
    public ulong Message(string content, ulong authorId, ulong? id = null);
}

/// <summary>Read-only observations from one fake: detached snapshots of completed REST attempts, in recording order.</summary>
public sealed class DiscordRecording { public IReadOnlyList<RecordedRestRequest> Requests { get; } }

/// <summary>One completed attempt at the in-memory REST transport.</summary>
public sealed class RecordedRestRequest
{
    public string Method { get; }  public string Path { get; }  public string? RouteTemplate { get; }
    public IReadOnlyDictionary<string, string> RouteParameters { get; }
    public IReadOnlyList<KeyValuePair<string, string>> Query { get; }
    public JsonElement? RequestBody { get; }  public HttpStatusCode? StatusCode { get; }  public JsonElement? ResponseBody { get; }
}
```

Constructeurs non publics, sauf celui, sans argument, de `FakeDiscordOptions`. Le choix Strict/Lenient des routes
non implémentées est une option de `FakeDiscordOptions` (ADR 0005). Exemple d'usage :

```csharp
async Task SeedMessage_ExplicitSnowflake_PreservesHistory()
{
    await using var discord = FakeDiscord.Create(new FakeDiscordOptions { ApplicationId = 42 });
    var guild = discord.Seed.Guild("Test");
    var channel = guild.TextChannel("general");
    // The fake's clock is frozen at 2020-01-01: compose a snowflake 15 days older (test helper: (ms since 2015 << 22) | 1).
    var oldId = SnowflakeAt(DateTimeOffset.Parse("2020-01-01T00:00:00Z").AddDays(-15));
    channel.Message("archive", guild.Member("alice"), id: oldId);   // the message is 15 days old

    using var reader = discord.CreateRestClient();
    Assert.Equal(42UL, (await reader.GetCurrentUserAsync()).Id);
    await reader.GetMessageAsync(channel.Id, oldId);
    Assert.Equal("/channels/{channel_id}/messages/{message_id}", discord.Recorded.Requests.Last().RouteTemplate);
}
```

## Conséquences

- Le scénario se livre sans exposer l'état. Coût : une variable pour garder le parent, un petit registre des IDs
  attribués par fake, des copies à la lecture du journal.
- Les assertions s'appuient sur le journal, pas sur des mocks de `RestClient` (ADR 0012). Routes, erreurs,
  interception : ADR 0005 ; sérialisation compatible AOT : ADR 0006. Ni réflexion ni nouveau package.
- Parité : prépare les tests via NetCord de `GET /users/@me`, `POST /channels/{channel_id}/messages`,
  `GET …/messages/{message_id}` et du refus `50034`. Un seed réussi n'est pas une preuve de parité d'un
  endpoint. Aucune ligne promue ni exclue.
- Détail interne : [`docs/technical/state.md`](../technical/state.md) (identité, IDs, seed, gardes) et
  [`docs/technical/rest-pipeline.md`](../technical/rest-pipeline.md) (journal).

---

## Amendement 04B — Adhésion du bot aux guildes seedées

- **Statut** : Accepté
- **Date** : 2026-11-28
- **Auteur** : agent `architect`
- **Tâche** : M1-ADR-04B

### Contexte

`Seed.Guild("Test")` crée une guilde sans y inscrire le bot. Avec les routes de guilde, la question devient
visible : le bot peut-il lire une guilde dont il n'est pas membre ? La même réponse décide de `READY.guilds` et du
`PUT` de commandes de guilde de l'[ADR 0008](0008-services-harness.md), § 3. Les sources épinglées disent que
`READY.guilds` liste les guildes dont le bot est membre et que `10004` et `50001` existent ; **aucune** ne dit
quelle route rend lequel pour un bot non membre. Le tableau repose sur l'observation de tiers
(discord-api-docs#5840, bibliothèques) et sur `fauxcord` : UR-001, UR-002.

### Options

**A — Adhésion explicite** : `guild.Member(botId)` à chaque guilde, et l'oubli produit des `50001` sans rapport
avec le test. **B — Adhésion implicite, retrait à la demande** : `Seed.Guild("Test")` inscrit le bot,
`Seed.Guild("Elsewhere", withBot: false)` non. **C — Le bot voit tout** : `50001` et `10004` ne se testent plus.

### Décision

**Option B.**

#### 1. Seed

- `Seed.Guild(name, id, withBot: true)` crée la guilde, `@everyone` **et l'adhésion du bot** en **un** commit
  (ADR 0003). C'est une adhésion ordinaire (`joined_at` de l'horloge, aucun rôle) qui **n'alloue aucun ID** ; le
  bot n'est pas propriétaire (04D).
- `withBot: false` donne une guilde que le bot ne voit pas ; le seed y reste libre (aucun contrôle d'accès).
- Le bot rejoint plus tard par `guild.Member(discord.ApplicationId)` ; sur une guilde créée avec lui, cet appel
  lève (double adhésion). `FakeDiscord.ApplicationId` expose l'ID partagé par le bot et son application.
- *Rejeté* : `Seed.GuildWithoutBot(…)`, `guild.AddBot()`, créer la guilde avec le bot puis l'en retirer (un
  `GUILD_CREATE` suivi d'un `GUILD_DELETE`), un état « application installée sans utilisateur bot » (`M2-13`).

#### 2. Visibilité REST

Une guilde sans le bot existe dans l'état : le seed y écrit, le bot ne la voit pas. Deux profils, choisis par la
forme de la route et non par le handler :

| Famille de routes | Guilde absente | Guilde existante, bot non membre |
| --- | --- | --- |
| La guilde elle-même : `/guilds/{guild_id}`, `…/preview` | 404 `10004` | **404 `10004`** (« masquée ») |
| Sous-ressources : `/guilds/{guild_id}/…` | 404 `10004` | **403 `50001`** (« refusée ») |
| Salon de guilde et dépendances (messages, réactions, pins, typing) | 404 `10003` | **403 `50001`** |
| Commandes de guilde : `/applications/{application_id}/guilds/{guild_id}/commands…` | 404 `10004` | **403 `50001`** |
| `GET /users/@me/guilds` ; `DELETE /users/@me/guilds/{guild_id}` | — ; 404 `10004` | non listée ; 404 `10004` |
| Routes à jeton, `GET /users/{user_id}`, salons de DM | — | aucun contrôle d'adhésion |

- **Un helper d'état unique** résout sous le verrou la guilde ou le salon puis sa guilde, applique le profil et
  rend l'entité ou `UnknownGuild`, `UnknownChannel` ou `MissingAccess`, traduits une fois en 404 `10004` ou
  403 `50001`. Toute opération qui reçoit de son appelant un ID de guilde ou de salon commence par lui ; un
  handler ne teste jamais l'adhésion du bot.
- **L'appelant est un argument obligatoire, sans valeur par défaut** : `Fixture` (ce que le test met en scène :
  le seed, sans contrôle) ou `Bot` (applique le tableau : la seule valeur que passe un handler de `Rest/`).
  *Rejeté* : des opérations d'état propres au REST (deux chemins pour un même fait) et un appelant facultatif.
- **Routes à jeton** (callback, réponse originale, followups, webhook par son jeton) : hors du helper, sans
  appelant ; le jeton fait foi. Une réponse reste acceptée après le départ du bot tant que le jeton vit :
  **hypothèse** (UR-001). Une route de webhook **sans** jeton (`/webhooks/{webhook_id}`,
  `/channels/{channel_id}/webhooks`) est une route de bot : appelant `Bot`, helper appliqué. *Rejeté* : une valeur `StateCaller.Token`, qui rendrait légal de contourner le tableau.
- **Création d'une interaction** : hors du helper aussi ; elle vérifie elle-même, sous le verrou, que le bot est
  membre de la guilde du salon, et l'échec est une `InvalidOperationException` (§ 4), jamais un `50001`.
- **Ordre** : validation de forme, accès, existence de la ressource (`10007`, `10011`, `10008`), permissions
  (`50013`), règles métier. L'[amendement 05C de l'ADR 0005](0005-rest-routing-and-pipeline.md#amendement-05c--résolution-avant-validation-validation-en-deux-phases)
  (proposé) fait précéder la forme par l'accès sur les routes sous `/channels/{channel_id}` et
  `/guilds/{guild_id}` ; pour les commandes de guilde et les routes à jeton, la forme passe avant l'accès.
  `50001` : « le bot ne voit pas la ressource » ; `50013` : « il la voit sans la permission ».

#### 3. Gateway

- `READY.guilds` contient `{ "id": …, "unavailable": true }` pour chaque guilde **dont le bot est membre** à
  l'instant de la projection de session, quels que soient les intents, filtrée par shard ; avec `GUILDS`, un
  `GUILD_CREATE` complet suit, le bot figurant dans ses `members`.
- Une guilde sans le bot n'apparaît ni dans `READY` ni dans un `GUILD_CREATE`, et **aucun** de ses faits n'est
  dispatché : le filtre d'adhésion précède le filtre d'intents.
- **Le bot rejoint** : `GUILD_CREATE` complet, sans `GUILD_MEMBER_ADD` pour lui-même (**hypothèse**, UR-002).
  **Le bot part ou est retiré** : `GUILD_DELETE` avec le seul `id` (**hypothèse**, UR-002) ; les faits suivants
  de la guilde ne sont plus dispatchés, et le REST suit aussitôt le § 2.

#### 4. Interactions

- Une requête d'interaction dont le salon appartient à une guilde **sans le bot** est refusée à l'exécution par
  `InvalidOperationException` : le seul payload que l'ADR 0007 produit en guilde annonce une installation de
  guilde, et serait faux ici. L'application installée par l'utilisateur et celle installée sans utilisateur bot,
  que Discord livre pourtant, demandent un modèle d'installation (`M2-13`).
- `RegisterCommandsInGuild` sur une guilde sans le bot fait échouer `BuildAsync` par la 403 `50001` du § 2. Les
  routes à jeton ne changent pas, y compris si le bot quitte la guilde entre la création et la réponse.

### API publique proposée

```csharp
// DiscordSeed — replaces Guild(string name, ulong? id = null); compatible source
/// <param name="withBot">False to create a guild the bot cannot see until it is added with <see cref="SeededGuild.Member(ulong)"/>.</param>
public SeededGuild Guild(string name, ulong? id = null, bool withBot = true);

// FakeDiscord
/// <summary>Gets the ID shared by the bot user and its application; readable after disposal.</summary>
public ulong ApplicationId { get; }
```

```csharp
async Task GuildRoutes_GuildWithoutBot_AreHiddenOrForbidden()
{
    await using var discord = FakeDiscord.Create();
    var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
    using var rest = discord.CreateRestClient();

    Assert.Equal(10004, (await Assert.ThrowsAsync<RestException>(() => rest.GetGuildAsync(elsewhere.Id))).Error!.Code);
    Assert.Equal(50001, (await Assert.ThrowsAsync<RestException>(() => rest.GetGuildRolesAsync(elsewhere.Id))).Error!.Code);

    elsewhere.Member(discord.ApplicationId);                       // the bot joins later
    Assert.Equal("Elsewhere", (await rest.GetGuildAsync(elsewhere.Id)).Name);
}
```

### Conséquences

- Les exemples de `vision.md` et des ADR 0003, 0004, 0007 et 0008 restent valables. **La liste des membres compte
  le bot** (`GET …/members`, `member_count`, `GUILD_CREATE`), comme Discord.
- Limite assumée : deux états seulement (bot membre ou non). `withBot` décrit l'adhésion de l'utilisateur bot, pas
  l'installation ; un bot HTTP sans utilisateur bot se teste avec la guilde par défaut ou par
  `RestEffect.Error(HttpStatusCode.Forbidden, 50001)`.
- Parité : lignes de visibilité et de Gateway 🟡 tant qu'UR-001 et UR-002 sont ouverts. Détail :
  [`docs/technical/state.md`](../technical/state.md), « Appelant et visibilité ».

---

## Amendement 04D — Propriétaire des guildes seedées

- **Statut** : Accepté
- **Date** : 2026-12-02
- **Auteur** : agent `architect`
- **Tâche** : M1-ADR-04D (UR-026)

### Contexte

Une guilde seedée n'a pas de propriétaire stocké et chaque lecteur comble ce vide à sa façon : `owner_id` rend le
bot, `owner` de `GET /users/@me/guilds` rend `false`, l'expulsion et le ban du propriétaire sont refusés pour le
bot, le départ est permis. Un bot qui compare `RestGuild.OwnerId` à son ID obtient l'inverse de `IsOwner`
(UR-026). Une application ne peut plus créer de guilde depuis juillet 2025 : un bot n'est propriétaire que par
héritage. Le calcul des permissions commence par le propriétaire, et `50055` est listé sans route associée.

### Options

**A — Statu quo** : `owner_id` et `owner` se contredisent. **B — Le bot propriétaire partout** : cohérent, mais
c'est le cas que Discord a fermé, aucune guilde du seed ne se quitte, et un `50013` ne se testera plus.
**C — Un propriétaire synthétique, qui n'est pas le bot** : fidèle au cas courant, au prix d'un ID et d'un membre
de plus par guilde. **D — Un paramètre `ownerId`** : seul, il laisse entière la question du défaut.

### Décision

**C et D ensemble** : un propriétaire synthétique par défaut, `ownerId` pour en désigner un autre, bot compris.

#### 1. Invariant d'état

Toute guilde a **un** propriétaire, stocké, qui est **l'un de ses membres**, pour tout appelant, seed compris.
Aucun repli sur le bot : tous les lecteurs lisent la même valeur. Aucune opération ne retire le propriétaire
(l'expulsion et le ban le refusent ; le seul départ volontaire est celui du bot, refusé s'il est propriétaire) et
il n'y a pas de transfert (pas d'`owner_id` dans le `PATCH`).

#### 2. Seed

`Seed.Guild(name, id, withBot, ownerId)` crée en **un** commit la guilde, `@everyone`, son propriétaire et
l'adhésion de celui-ci, plus celle du bot si `withBot` (04B).

- **Par défaut**, le propriétaire est un utilisateur ordinaire `owner`, créé pour cette guilde : ni bot, ni
  `global_name`, ni avatar. Un propriétaire **par guilde**, pas un par fake.
- **Avec `ownerId`**, c'est un utilisateur existant du fake, inscrit comme membre ; `guild.Member(ownerId)` lève
  ensuite (double adhésion). Un utilisateur inconnu lève `InvalidOperationException` sans rien créer.
- **Le bot propriétaire** : `Seed.Guild("Mine", ownerId: discord.ApplicationId)`, le seul moyen de tester `50055` ;
  il exige `withBot: true` (`ArgumentException` sinon).
- `SeededGuild.OwnerId` rend l'ID du propriétaire, fixé à la création, lisible après la fermeture du fake.
- **Allocation.** Le propriétaire synthétique alloue un Snowflake **après** celui de la guilde ; avec `ownerId`, la
  guilde consomme les allocations d'avant l'amendement. Un `id` explicite ne vaut que pour la guilde.

#### 3. Cohérence des lecteurs

| Lecture ou règle | Après l'amendement |
| --- | --- |
| `owner_id` (`GET`/`PATCH /guilds/{guild_id}`, `GUILD_CREATE`) | le propriétaire stocké |
| `owner` (`GET /users/@me/guilds`) | `true` si le propriétaire est le bot, donc `false` par défaut |
| `DELETE /users/@me/guilds/{guild_id}` | 400 `50055` si le bot est propriétaire, sinon le départ |
| expulsion, ban, `bulk-ban`, timeout | 403 `50013` (`failed_users` pour le lot) pour le propriétaire et pour le bot |
| liste des membres, `member_count` | comptent le propriétaire |

Une seule règle provisoire de protection, « le bot lui-même ou le propriétaire », tient lieu de hiérarchie des
rôles jusqu'à M4-REST-05, qui la remplace. Le timeout du bot par lui-même reste refusé : **hypothèse** (UR-019,
UR-030).

#### 4. Gateway, interactions, permissions

`GUILD_CREATE` rend `owner_id` et compte le propriétaire dans `member_count` et `members`. Les interactions ne
changent pas. Le propriétaire stocké est celui du `is_owner` de Discord : par défaut le bot ne l'est pas, ses
permissions viendront de ses rôles ; la permissivité d'un bot sans rôle reste à M4-REST-05.

*Rejeté* : un propriétaire qui n'est pas membre (`10007` pour un utilisateur que Discord compte parmi les
membres) ; un seul propriétaire par fake ; un propriétaire qui porte l'ID de la guilde ; `ownerId` obligatoire ;
des options pour l'utilisateur synthétique (`Seed.User(…)` puis `ownerId` suffisent) ; `guild.Owner(userId)`.

### API publique proposée

```csharp
// DiscordSeed — replaces Guild(string name, ulong? id = null, bool withBot = true); compatible source
/// <param name="ownerId">A user of this fake who owns the guild and joins it in the same commit, or null to create the owner.</param>
/// <exception cref="ArgumentException"><paramref name="ownerId"/> is the bot and <paramref name="withBot"/> is false.</exception>
/// <exception cref="InvalidOperationException">The owner does not exist, or the ID was already assigned. Nothing is created.</exception>
public SeededGuild Guild(string name, ulong? id = null, bool withBot = true, ulong? ownerId = null);

// SeededGuild
/// <summary>Gets the ID of the user who owns the guild; a member, fixed at creation, readable after disposal.</summary>
public ulong OwnerId { get; }
```

```csharp
async Task SeedGuild_Default_IsOwnedByAMemberWhoIsNotTheBot()
{
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test");
    using var rest = discord.CreateRestClient();

    Assert.Equal(guild.OwnerId, (await rest.GetGuildAsync(guild.Id)).OwnerId);
    var alice = discord.Seed.User("alice");
    var hers = discord.Seed.Guild("Alice's", ownerId: alice);      // alice owns it and is a member
    Assert.Equal(alice, hers.OwnerId);
    Assert.Equal(50013, (await Assert.ThrowsAsync<RestException>(() => rest.KickGuildUserAsync(guild.Id, guild.OwnerId))).Error!.Code);
    var mine = discord.Seed.Guild("Mine", ownerId: discord.ApplicationId);
    Assert.Equal(50055, (await Assert.ThrowsAsync<RestException>(() => rest.LeaveGuildAsync(mine.Id))).Error!.Code);
}
```

### Conséquences

- `owner_id`, `owner`, le départ et les protections disent la même chose, sans repli à réécrire. **Un membre et un
  ID de plus par guilde par défaut** : listes, compteurs et IDs par rang d'allocation changent, comme 04B l'avait
  accepté pour le bot.
- Parité : aucune ligne promue ; départ, ban et timeout restent 🟡 (UR-019, UR-025, UR-027). Détail :
  [`docs/technical/state.md`](../technical/state.md), « Guildes, propriétaire et adhésions ».

---

## Amendement 04E — Seed d'un ban

- **Statut** : Accepté
- **Date** : 2026-12-02
- **Auteur** : agent `architect`
- **Tâche** : M1-ADR-04E

### Contexte

L'état sait bannir (route livrée), mais le seed ne l'expose pas : lire, lister ou lever un ban, ou vérifier
qu'un banni ne revient pas (`40007`), demande un `BanGuildUserAsync` de mise en place, qui entre dans
`Recorded.Requests` et dans les dispatchs ; et dans une guilde sans le bot, le REST répond `50001`. Que le banni
n'ait pas à être membre est un comportement connu de Discord, que l'état tient déjà. L'ordre des events et la
forme de la purge sont les hypothèses d'UR-027.

### Options

**A — Rien dans le seed** : impossible sans le bot, et la mise en place se mêle à ce que le test observe.
**B — `guild.Ban(userId, reason)`**, par l'opération d'état de la route avec l'appelant `Fixture`. **C — Un ban à
la création du membre** : un banni n'est pas membre, l'option décrirait un état interdit.

### Décision

**Option B.** `guild.Ban` fait ce que fait la route, sans purge et sans REST : le seed joue le geste d'un
modérateur, comme `Reaction` (UR-015).

- **Qui** : tout utilisateur du fake, membre ou non ; inconnu : `InvalidOperationException`. **Refusés** : le bot
  (`ArgumentException` : le seed ne lève pas de ban, le bot banni ne reviendrait plus) et le propriétaire
  (`InvalidOperationException`, invariant de 04D).
- **Un membre banni cesse d'être membre** dans le même commit (un banni n'est jamais membre). **Déjà banni** :
  accepté, la raison est remplacée, rien n'est publié si elle est identique. Raison stockée telle quelle, `null`
  pour aucune, sans borne de longueur. **Pas de purge** : les messages du banni restent.
- **Retour** : l'ID de l'utilisateur. **Guilde sans le bot** : le ban s'y pose. **Faits** : ceux de la route, dans
  son ordre, qu'une Gateway connectée traduira ; rien dans `Recorded.Requests`.
- Après le ban, `guild.Member(userId)` lève : l'état refuse l'adhésion d'un banni à tout appelant (`40007` par REST).
- **Hors du seed** : lever un ban, bannir en lot, purger, bannir le bot.
- *Rejeté* : `Ban(string username)` ; lever sur un second ban ; refuser de bannir un membre (un bot connecté ne
  verrait jamais l'expulsion qui accompagne un ban) ; une poignée `SeededBan`.

### API publique proposée

```csharp
// SeededGuild
/// <summary>Bans a user, as a moderator other than the bot would, and returns the same user ID.</summary>
/// <remarks>The user need not be a member; a member is removed in the same commit. No message is deleted.</remarks>
/// <exception cref="ArgumentException"><paramref name="userId"/> is the bot.</exception>
/// <exception cref="InvalidOperationException">The guild or the user does not exist, or the user owns the guild.</exception>
public ulong Ban(ulong userId, string? reason = null);
```

```csharp
async Task SeedBan_Member_IsBannedAndNoLongerAMember()
{
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test");
    var alice = guild.Member("alice");
    using var rest = discord.CreateRestClient();

    guild.Ban(alice, "raid");
    Assert.Empty(discord.Recorded.Requests);                       // the seed is not a REST request
    Assert.Equal("raid", (await rest.GetGuildBanAsync(guild.Id, alice)).Reason);
    Assert.Throws<InvalidOperationException>(() => guild.Member(alice));
}
```

### Conséquences

- Aucun changement d'état : l'opération existe ; les lignes de ban restent 🟡 (UR-027). Détail :
  [`docs/technical/state.md`](../technical/state.md), « Bans » et « Seed ».

---

## Amendement 05C — Seed d'un message épinglé

- **Statut** : Accepté
- **Date** : 2026-12-02
- **Auteur** : agent `architect`
- **Tâche** : M1-REST-05C (conception ; complète UR-015 et UR-018)

### Contexte

Par REST, le bot est toujours celui qui épingle, et chaque pin crée un message système type 6. Un test qui a besoin
de pins déjà là (lister, paginer, dépingler, atteindre 250) passait par l'état. `pinned_at` est une propriété du pin,
pas du message, et ne se déduit d'aucun Snowflake. NetCord pagine les pins par `before` écrit à la seconde, que
Discord compare de façon exclusive : d'où la règle d'UR-018, `pinned_at` tronqué à la seconde et strictement
croissant dans un salon. Le message système type 6 raconte un geste, avec son auteur.

### Options

**A — Un paramètre `pinned`** : chaque réglage de message à venir changerait la signature (écarté pour les salons,
ADR 0013, § 6). **B — Des options de message** : `Message("rules", alice, options: new() { Pinned = true })`,
extensible sans casser d'appel. **C — Un geste séparé** `Pin(messageId, userId)` : dix pins sèment dix messages
système non demandés. **D — Une poignée de message** : déjà écartée (UR-015).

### Décision

**Option B.** Le message naît épinglé : la mise en place décrit un état, pas un geste.

- **`SeededMessageOptions`**, dernier paramètre facultatif de `Message` sur les trois poignées qui portent des
  messages (texte, vocal, DM), avec une propriété, `Pinned`. `options: null` et `Pinned = false` donnent le
  message d'avant l'amendement.
- **`pinned_at`** suit la règle d'UR-018, sans exception pour le seed : l'horloge tronquée à la seconde, et au
  moins une seconde après le pin le plus récent du salon, que le pin vienne du seed ou du REST. Il ne dépend pas de
  l'ID du message : un `id` explicite fixe la date du message, pas celle du pin.
- **Pas de message système type 6** (il aurait un auteur, un ID, une place dans `last_message_id`) ; le geste entier
  se joue par `PinMessageAsync`. **Limite de 250 pins** : un 251ᵉ message seedé épinglé lève
  `InvalidOperationException` sans rien créer ni allouer. `last_pin_timestamp` du salon prend l'instant du pin.
- Ensuite, un pin seedé est un pin.
- **Hors du seed** : une date de pin explicite (elle devrait rester à la seconde et unique dans le salon) et le pin
  d'un message existant par un tiers (04F).
- *Rejeté* : l'option A ; l'option C comme seule voie ; l'option D ; un message système facultatif (`PinnedBy`) ;
  un `pinned_at` égal à la date du message.

### API publique proposée

```csharp
/// <summary>Optional settings of a seeded message.</summary>
public sealed class SeededMessageOptions
{
    /// <summary>Gets whether the message is created already pinned (no "pinned a message" system message).</summary>
    public bool Pinned { get; init; }
}

// SeededTextChannel, SeededVoiceChannel, SeededDMChannel — replaces Message(string content, ulong authorId, ulong? id = null)
/// <exception cref="InvalidOperationException">…, or the channel already has 250 pinned messages.</exception>
public ulong Message(string content, ulong authorId, ulong? id = null, SeededMessageOptions? options = null);
```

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
    Assert.Equal(2, (await rest.GetMessagesAsync(general.Id).ToListAsync()).Count);   // no type 6 message
}
```

### Conséquences

- Un type public de plus (`SeededMessageOptions`), point d'entrée des prochains réglages de message ; l'état
  publie un fait de plus pour un message créé épinglé. UR-018 est levé pour son point 2 ; son point 1 reste la
  règle, étendue au seed. Parité : aucune ligne modifiée. Détail : [`docs/technical/state.md`](../technical/state.md),
  « Messages, pins et réactions ».

---

## Amendement 04F — Retrait d'un membre et pin par un tiers

- **Statut** : Accepté
- **Date** : 2026-12-02
- **Auteur** : agent `architect`
- **Tâche** : M1-ADR-04F

### Contexte

Les amendements 04B, 04D, 04E et 05C renvoyaient à une « commande de test de la Gateway » le retrait du bot et le
pin par un tiers. L'[ADR 0009](0009-gateway-fake.md), § 5, n'en a pas créé : `discord.Gateway` ne modifie pas
l'état, elle en est le témoin. Un test ne retire un membre sans le bannir que par `KickGuildUserAsync`, et le bot
que par `LeaveGuildAsync` : deux requêtes du bot, journalisées. Le membre qui part, le modérateur qui expulse, le bot
expulsé par un tiers n'ont aucune voie, pas plus qu'un retrait dans une guilde sans le bot (`50001`).
`GUILD_MEMBER_REMOVE` (leave/kick/ban) et `GUILD_DELETE` ne disent pas qui a agi ; seul le message système type 6
dit qui a épinglé : son auteur. L'état sait déjà retirer une adhésion et épingler au nom d'un utilisateur.

### Options

Retrait : **A** rien dans le seed ; **B** `guild.RemoveMember(userId)`, bot compris, par l'opération d'expulsion ;
**C** `Kick` et `Leave`, qui produiraient le même fait (le nom choisirait une cause que Discord ne transmet pas).
Pin : **P1** rien ; **P2** `channel.Pin(messageId, userId)`, par l'opération d'état de la route ; **P3** une option
`PinnedBy` (écartée par 05C).

### Décision

**B et P2.** Le seed joue les gestes des autres que le bot par la mutation de la route (`Reaction`, `Ban`).

#### 1. `guild.RemoveMember(userId)`

Retire un membre, qu'il parte ou qu'un modérateur l'expulse : un seul nom, celui de Discord.

- **Qui** : tout membre sauf le propriétaire, bot compris. L'opération est celle de l'expulsion avec `Fixture`, qui
  sépare deux refus : *le propriétaire* (invariant de 04D, tout appelant) et *le bot lui-même* (règle de la route,
  un bot ne s'expulse pas : `50013`, appelant `Bot` seulement). Le REST ne change pas.
- **Refus** (`InvalidOperationException`, rien d'écrit) : guilde ou utilisateur inconnu, non-membre (jamais entré,
  déjà retiré, banni), propriétaire.
- **Ce qui part, ce qui reste** : l'adhésion part avec ses rôles, son pseudo et son timeout ; l'utilisateur, ses
  messages, ses réactions et ses DM restent, aucun ban n'est posé ; `guild.Member(userId)` le fait revenir avec une
  adhésion neuve. Retour : l'ID de l'utilisateur. Un seul fait de retrait, celui de la route ; rien dans
  `Recorded.Requests`. Une guilde sans le bot : le retrait s'y fait librement.

#### 2. Retirer le bot

`guild.RemoveMember(discord.ApplicationId)` retire le bot comme le ferait un modérateur. Le tableau de 04B
s'applique dès le commit (REST, routes à jeton, interactions). Côté Gateway, le fait est celui du départ par REST ;
la traduction est la même, sans cas propre au seed ; l'écart entre l'ADR 0009 (§ 5 : `GUILD_DELETE` seul) et UR-025
(`GUILD_DELETE` puis `GUILD_MEMBER_REMOVE`) est tranché à la traduction des faits, pour le REST comme pour le seed. Un
bot expulsé reçoit les mêmes events qu'un bot qui part : **hypothèse** (UR-025). Le retour du bot :
`guild.Member(discord.ApplicationId)`.

#### 3. Le propriétaire reste

Retirer le propriétaire, bot ou non, lève `InvalidOperationException` : invariant de 04D, et pendant du `50055` de
`LeaveGuildAsync`. Un test de `GUILD_DELETE` prend une guilde dont le bot n'est pas propriétaire (le défaut).

#### 4. `channel.Pin(messageId, userId)`

Fait épingler un message existant par un utilisateur, sur les trois poignées qui portent des messages. Par REST le
bot épingle toujours : un handler qui réagit au pin d'un modérateur ne se teste pas autrement.

- Opération de la route avec `Fixture` : le message devient épinglé (`pinned_at` selon UR-018), `last_pin_timestamp`
  suit, un message système type 6 d'auteur `userId` est créé (ID alloué, nouveau `last_message_id`). **Idempotent** :
  épingler un message déjà épinglé ne change rien et n'alloue rien.
- **Qui épingle** : tout utilisateur du fake en salon de guilde ; le bot ou un destinataire en salon privé (la règle
  des participants de l'ADR 0014 s'applique désormais à celui qui épingle, sans effet par REST).
- Refus : `InvalidOperationException`. Aucune valeur de retour. **Faits** : ceux de la route, dans son ordre
  (hypothèse d'UR-017).
- **Deux voies, deux sens** : `Message(…, options: new() { Pinned = true })` décrit un état (05C) ; `Pin` joue un geste.
- **Hors du seed** : dépingler au nom d'un tiers (rien dans le résultat ne porte l'acteur), une raison d'audit, le
  retrait en lot, le transfert de propriété, d'autres gestes de tiers (tâche `M1-ADR-04G`).
- *Rejeté* : `Kick`/`Leave` et `RemoveBot()` ; passer par `LeaveGuild` pour le bot ; un retrait silencieux d'un
  non-membre ; retirer le propriétaire ; une commande Gateway ; un `Pin` qui rend l'ID du message système ; une
  poignée de message.

### API publique proposée

```csharp
// SeededGuild
/// <summary>Removes a member, as a departure or a kick by a moderator other than the bot, and returns the same user ID.</summary>
/// <remarks>The membership goes with its roles, nickname and timeout; the user and their messages stay, no ban is created.
/// The fake's bot can be removed too. The guild owner cannot.</remarks>
/// <exception cref="InvalidOperationException">The guild or user does not exist, the user is not a member, or the user owns the guild.</exception>
public ulong RemoveMember(ulong userId);

// SeededTextChannel, SeededVoiceChannel, SeededDMChannel (a DM accepts only the bot or a recipient)
/// <summary>Makes a user pin a message of this channel, as a user other than the bot would (the bot pins through REST).</summary>
/// <remarks>Authors a "pinned a message" system message; idempotent. For a message that is already pinned, use <see cref="SeededMessageOptions.Pinned"/>.</remarks>
/// <exception cref="InvalidOperationException">The message or user does not exist, the message cannot be pinned, or the channel has 250 pins.</exception>
public void Pin(ulong messageId, ulong userId);
```

```csharp
async Task SeedPin_ByAnotherUser_CreatesTheSystemMessageAuthoredByThatUser()
{
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test");
    var general = guild.TextChannel("general");
    var rules = general.Message("rules", guild.Member("alice"));
    using var rest = discord.CreateRestClient();

    general.Pin(rules, guild.OwnerId);
    general.Pin(rules, guild.OwnerId);                             // idempotent: nothing more

    Assert.Empty(discord.Recorded.Requests);
    Assert.True((await rest.GetMessageAsync(general.Id, rules)).IsPinned);
    var messages = await rest.GetMessagesAsync(general.Id).ToListAsync();
    var system = Assert.Single(messages, m => m.Type == MessageType.MessagePinned);
    Assert.Equal(guild.OwnerId, system.Author.Id);
}

async Task SeedRemoveMember_Bot_HidesTheGuildUntilItIsAddedBack()
{
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test");
    using var rest = discord.CreateRestClient();

    guild.RemoveMember(discord.ApplicationId);                     // kicked by a moderator
    Assert.Equal(10004, (await Assert.ThrowsAsync<RestException>(() => rest.GetGuildAsync(guild.Id))).Error!.Code);

    guild.Member(discord.ApplicationId);                           // invited again
    Assert.Equal("Test", (await rest.GetGuildAsync(guild.Id)).Name);
    Assert.Throws<InvalidOperationException>(() => guild.RemoveMember(guild.OwnerId));
}
```

### Conséquences

- Retrait du bot et pin par un tiers deviennent testables sans API Gateway de plus : avec un client connecté, ce
  sont des gestes que le bot observe. Deux méthodes publiques de plus, aucun type.
- Deux changements d'état, sans effet par REST : l'expulsion ne refuse le bot lui-même que pour l'appelant `Bot`, et
  l'épinglage refuse un non-participant d'un salon privé. `Pin` alloue l'ID du message système.
- Parité : aucune ligne promue ni exclue. Détail : [`docs/technical/state.md`](../technical/state.md).

---

## Amendement 04I — Composants d'un message seedé

- **Statut** : Accepté
- **Date** : 2026-12-20
- **Auteur** : agent `architect`
- **Tâche** : M2-05C (lettres 04G et 04H réservées par les tâches M1-ADR-04G et M4-ADR-04H)

### Contexte

Depuis M2-05, l'état garde les composants de tout message créé par une route ou une interaction ; seul un message
seedé reste à « composants inconnus » : un clic sur lui n'est contrôlé par rien, et un bouton à cliquer ne se pose que
par le REST du bot, journalisé. NetCord sait écrire ses composants sans réflexion : `IMessageComponentProperties`
hérite du `IJsonSerializable<IMessageComponentProperties>` **public**, dont `WriteTo(Utf8JsonWriter)` passe par son
contexte source-generated (`NetCord/Rest/ComponentProperties/IComponentProperties.cs` @ `92e737cb`, paquet 1.0.0-beta.30).

### Options

Forme : **A** les types de NetCord (`IEnumerable<IMessageComponentProperties>`, ceux de `MessageProperties.Components`) ;
**B** un modèle propre, une vingtaine de types à tenir face à NetCord ; **C** du JSON brut, sans garde ; **D** un seed
par `MessageProperties`, qui ouvrirait d'un coup embeds, pièces jointes et mentions. Drapeau `IS_COMPONENTS_V2` :
**F1** déduit du premier niveau ; **F2** une option booléenne ; **F3** une option `MessageFlags`.

### Décision

**A et F2.** Deux propriétés de plus sur `SeededMessageOptions` ; la signature de `Message` ne change pas, sur les
trois poignées qui portent des messages (texte, vocal, DM).

- **Sérialisation** : à l'appel, chaque composant s'écrit par son `WriteTo` public et l'état garde ce JSON, détaché,
  comme pour un message envoyé : ni réflexion, ni contexte, ni DTO de plus (ADR 0006). Un menu posé au premier niveau
  est enveloppé dans sa rangée par NetCord, comme à l'envoi.
- **Même contrôle que le REST** : le lecteur unique des routes juge la structure, en création ; ce que M2-06 lui
  ajoute vaut pour le seed. Plus permissif, le seed garderait des composants que le bot n'a pas pu envoyer. Le refus
  est une `ArgumentException` qui cite chaque erreur de champ, avant toute écriture : les arguments seuls le décident.
- **`ComponentsV2`** pose `IS_COMPONENTS_V2` : un état du message (jamais retirable, il règle les éditions suivantes),
  qui ne se déduit pas, un message V2 pouvant n'avoir que des rangées. Sans lui, un texte au premier niveau est
  refusé. Avec lui : au moins un composant et un `content` vide (`resources/message.mdx`, Create Message :
  « Providing `content` … will fail with a 400 BAD REQUEST »), sinon `ArgumentException`.
- **Auteur : le bot seulement**, sinon `ArgumentException`. Chez Discord des composants viennent d'une application
  ou d'un webhook (`resources/webhook.mdx` : « Application-owned webhooks can always send components… ») ; le seed ne
  crée pas d'autre bot, et le fake n'accepte un clic que sur un message de l'application
  (`CreateComponentInteraction`, [`interactions.md`](../technical/interactions.md)). Webhooks : M4-REST-02.
- **`id`** : ceux de M2-05, dans l'ordre du document, parent avant enfants, sans reprendre un `id` choisi par le test.
- **Plus de « composants inconnus »** : tout message de l'état a une liste de composants, vide sans l'option comme
  pour un message système, et rendue `components: []`. Cliquer un composant qu'un message n'a pas est donc **refusé**
  pour tout message, seedé compris (`InvalidOperationException`).
- **Faits** : `MessageCreated`, rendu par la Gateway avec la projection commune ; rien dans `Recorded.Requests`.
- **Hors du seed et rejeté** : composants d'un tiers ou d'un webhook, embeds, pièces jointes, autres drapeaux, édition
  des composants d'un message seedé (le bot l'édite par REST) ; B, C, D ; F1 (un texte oublié hors V2 passerait en
  silence) ; F3 (les autres bits ont des invariants que le seed ne tient pas : éphémère, `HAS_SNAPSHOT`, `LOADING`).

### API publique proposée

```csharp
// SeededMessageOptions
/// <summary>Gets the components of the message, as the bot would send them; <see langword="null"/> or empty for none.</summary>
/// <remarks>Only the fake's bot authors components; they are checked like a REST request's and stored as Discord returns them.</remarks>
public IEnumerable<IMessageComponentProperties>? Components { get; init; }
/// <summary>Gets whether the message has the <c>IS_COMPONENTS_V2</c> flag: it then needs components and an empty content.</summary>
public bool ComponentsV2 { get; init; }

// Message(content, authorId, id, options): unchanged signature, on the three handles
/// <exception cref="ArgumentException">The components are not a structure Discord accepts, contain <see langword="null"/>
/// or cannot be written by NetCord, the author is not the bot, or <see cref="SeededMessageOptions.ComponentsV2"/> is set
/// with a content or without components.</exception>
```

```csharp
async Task SeedMessage_WithAButton_OnlyThatButtonIsClickable()
{
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test");
    var alice = guild.Member("alice");
    var panel = guild.TextChannel("general").Message("Ready?", discord.ApplicationId, options: new()
    {
        Components = [new ActionRowProperties([new ButtonProperties("confirm", "Confirm", ButtonStyle.Success)])],
    });
    await Assert.ThrowsAsync<InvalidOperationException>(           // "confirm" is clickable, "cancel" is not on this message
        () => discord.Interactions.Button("cancel", alice, panel).ExecuteAsync(_ => Task.CompletedTask));
}
```

### Conséquences

- Changement de comportement : un clic sur un message seedé sans composant, toléré jusqu'ici, est refusé.
- Parité : aucune ligne promue ni exclue ; les notes sur l'exception du message seedé sont à réécrire. Consignes :
  [`docs/technical/state.md`](../technical/state.md), « À implémenter (M2-05C) ». Tâches : implémentation
  (rest-implementer, après M2-06), puis `discord.Interactions` et `interactions.md` (interactions-implementer, M2-05E).

---

## Amendement 04J — Permissions de commande posées par le seed

- **Statut** : Proposé
- **Date** : 2026-12-20
- **Auteur** : agent `architect`
- **Tâche** : M2-07C (lettres 04G et 04H réservées par les tâches M1-ADR-04G et M4-ADR-04H)

### Contexte

Chez Discord, les permissions d'une commande dans une guilde se règlent par un administrateur, dans le client ou avec un
jeton Bearer : « Authenticating with a bot token will result in an error » (`interactions/application-commands.mdx`,
« Permissions »). Le fake répond donc 403 `20001` au `PUT` du bot, et seule une opération interne de l'état les pose :
un test ne peut ni les faire relire par le `GET`, ni faire recevoir `APPLICATION_COMMAND_PERMISSIONS_UPDATE`, ni préparer
la visibilité des commandes (M2-11B, UR-102). NetCord a, public, le type du corps de ce `PUT` :
`ApplicationCommandGuildPermissionProperties(id, type, permission)` (`NetCord/Rest/` @ `92e737cb`, paquet 1.0.0-beta.30).

### Options

**A — Rien de public.** **B — `guild.SetCommandPermissions(commandId, permissions)`**, avec le type de NetCord, par
l'opération d'état et l'appelant `Fixture`. **C — Un modèle propre** (`Everyone`, `AllChannels`, `Role(id)`…) : plus
lisible, mais des types à tenir pour un objet à trois champs. **D — Un `PUT` qui réussit sur option** : le bot verrait
un succès que Discord lui refuse. **E — Une entrée de façade** (`discord.Commands`) : une surface pour une méthode.

### Décision

**Option B.** Le seed joue le geste d'un administrateur de la guilde, comme `Ban`, `RemoveMember` et `Pin` jouent ceux
d'autres que le bot (04E, 04F) ; sur `SeededGuild`, ces permissions n'existant que par guilde.

- **Remplacement** : la liste remplace celle de la commande dans cette guilde, comme le `PUT` (« will overwrite existing
  permissions ») ; vide, elle les retire. Son ordre est celui des lectures. Elle est copiée à l'appel.
- **Commande visée** : une commande de cette guilde, une commande **globale**, ou l'ID de l'application
  (`discord.ApplicationId`), dont les overwrites valent pour toute commande qui n'en a pas. Le fake n'a qu'une
  application : pas de paramètre d'application. Commande inconnue ou d'une autre guilde : `InvalidOperationException`.
- **Cible d'un overwrite** : `Role`, un rôle de la guilde, `guild.Id` étant `@everyone` ; `User`, un utilisateur du fake,
  membre ou non ; `Channel`, un salon de la guilde, ou `guild.Id - 1` pour « tous les salons ». Une cible absente lève
  `InvalidOperationException` : presque toujours un ID sous le mauvais type, que la visibilité rendrait silencieux.
- **Arguments** (`ArgumentException`, avant toute lecture de l'état) : plus de 100 overwrites (borne documentée), un
  élément `null`, un type hors des trois valeurs, deux overwrites de mêmes type et ID.
- **Guilde sans le bot** : acceptée, le seed y reste libre (04B) ; rien n'y est dispatché et le `GET` y répond `50001`.
- **Effets** : ceux de l'opération d'état, sans requête REST, entrée de `Recorded.Requests` ni ID alloué. Un changement
  effectif publie le fait que la Gateway rend en `APPLICATION_COMMAND_PERMISSIONS_UPDATE` (sans intent) ; une liste
  identique ne publie rien. Les `GET` relisent la liste, le `PUT` du bot reste 403 `20001` ; masquer une commande : M2-11B.
- **Hors du seed et rejeté** : C (les constantes tiennent dans la XML doc, le test écrit ce que le bot relira) ; la commande
  désignée par son nom ; une lecture publique (`GET`) ; un geste par overwrite ; retirer l'overwrite d'une cible disparue.

### API publique proposée

```csharp
// SeededGuild
/// <summary>Sets the permission overwrites of a command in this guild, as an administrator would, replacing the previous ones.</summary>
/// <remarks>An empty list removes them. A role overwrite whose ID is <see cref="Id"/> targets <c>@everyone</c>; a channel
/// overwrite whose ID is <c>Id - 1</c> targets all channels. The bot cannot do this through REST (403 <c>20001</c>).</remarks>
/// <param name="commandId">A command of this guild, a global command, or the application ID (default of every command).</param>
/// <exception cref="ArgumentException">More than 100 overwrites, a null or duplicate one, or an undefined type.</exception>
/// <exception cref="InvalidOperationException">The guild, the command, or the role, user or channel of an overwrite does not exist.</exception>
public void SetCommandPermissions(ulong commandId, IEnumerable<ApplicationCommandGuildPermissionProperties> permissions);
```

```csharp
async Task SeedCommandPermissions_ModeratorsOnly_AreReadBackByTheBot()
{
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test");
    var mods = guild.Role("mods");
    using var rest = discord.CreateRestClient();
    var ban = await rest.CreateGuildApplicationCommandAsync(discord.ApplicationId, guild.Id, new SlashCommandProperties("ban", "Bans"));
    guild.SetCommandPermissions(ban.Id,
    [
        new(guild.Id, ApplicationCommandGuildPermissionType.Role, false),          // @everyone
        new(mods, ApplicationCommandGuildPermissionType.Role, true),
        new(guild.Id - 1, ApplicationCommandGuildPermissionType.Channel, true),    // all channels
    ]);
    Assert.True((await rest.GetApplicationCommandGuildPermissionsAsync(discord.ApplicationId, guild.Id, ban.Id)).Permissions[mods].Permission);
}
```

### Conséquences

- Une méthode publique, aucun type. État : l'opération existante contrôle les cibles ; aucun fait ni dispatch nouveau.
- Parité : aucune ligne promue ni exclue ; les notes qui disent ces permissions posées par un test seulement sont à
  réécrire. Consignes : [`docs/technical/state.md`](../technical/state.md), « À implémenter (M2-07D) ». Tâche : M2-07D
  (rest-implementer) ; M2-11B s'appuie sur elle.

---

## Amendement 04G — Gestes d'un tiers dans un salon

- **Statut** : Proposé
- **Date** : 2026-12-21
- **Tâche** : M1-ADR-04G, agent `architect` (lettre réservée par 04F ; 04H reste réservée à M4-ADR-04H)

### Contexte

04F a ouvert le seed aux gestes d'autres que le bot (`RemoveMember`, `Pin`) et renvoyé ici les suivants. Quatre gestes
qu'un bot écoute couramment restent sans voie : le `PATCH` du message d'un autre répond `50005` ; la route de saisie ne
fait saisir que le bot ; en DM, le bot ne supprime pas le message de l'autre partie (hypothèse du fake, `50003`) ; il ne
retire la réaction d'un autre qu'avec `MANAGE_MESSAGES`, par une requête à lui, journalisée. L'état a déjà les quatre
opérations, et la Gateway traduit leurs faits (`TYPING_START`, `MESSAGE_UPDATE`, `MESSAGE_DELETE`, `MESSAGE_REACTION_REMOVE`).

### Options

**A — Rien** : ces handlers ne se testent pas. **B — Quatre gestes sur les poignées qui portent des messages**, par
l'opération de la route et l'appelant `Fixture` (04F). **C — Un acteur** (`discord.As(alice)`, un client REST au nom d'un
utilisateur) : un second modèle d'appelant, des permissions à calculer pour un tiers. **D — Tout geste que l'état sait
jouer** (dépingler, modifier un salon, un rôle, un emoji) : le bot a ces routes.

### Décision

**Option B.** Critère d'entrée, pour ce lot et les suivants : le bot ne peut pas produire le fait par sa propre requête
(ou seulement avec une permission de modération), **et** le dispatch est de ceux qu'un bot traite couramment.

- **`Typing(userId)`** : l'utilisateur commence à saisir. Rien n'est gardé ni ne s'éteint : chaque appel publie le fait
  de la route. Qui : tout utilisateur du fake en salon de guilde ; le bot ou un destinataire en salon privé (ADR 0014).
- **`EditMessage(messageId, content)`** : l'auteur du message en remplace le contenu. Pas de paramètre d'acteur : seul
  l'auteur édite un contenu. Opération de la route : `edited_timestamp` à l'horloge, mentions reconstruites, toute
  édition compte, même identique. Refusés : un message qui resterait vide, le contenu d'un message Components V2.
- **`DeleteMessage(messageId)`** : le message disparaît, que son auteur ou un modérateur le supprime (`MESSAGE_DELETE`
  ne dit pas qui : un seul nom, comme `RemoveMember`). Mêmes types non supprimables que la route ; pas d'éphémère.
- **`RemoveReaction(messageId, emoji, userId, burst)`** : le pendant de `Reaction`, mêmes arguments, même
  `ArgumentException` pour un emoji mal écrit. La réaction doit exister : un second retrait lève, quoi que réponde la route.
- **Règles communes**, celles de 04F : `SeededTextChannel`, `SeededVoiceChannel` et `SeededDMChannel` ; refus en
  `InvalidOperationException`, rien d'écrit ; ni retour, ni ID alloué, ni entrée de `Recorded.Requests` ; guilde sans le
  bot acceptée ; faits de la route. Le bot peut être l'acteur ou l'auteur visé, comme pour `Pin`.
- **Reportés**, faute d'état : voix et présence d'un utilisateur (M3-07), vote à un sondage (M4-REST-06), fils
  (M4-REST-01), invitations (M4-ADR-04H), webhooks (M4-REST-02) ; rôles, pseudo et timeout d'un membre (M1-ADR-04K).
- **Écartés** : renommer ou supprimer un emoji ou un sticker (ADR 0017, § 5 : le bot a les routes, l'event porte la liste
  sans acteur), dépingler (04F), lever un ban (04E), tout geste sur un salon, un rôle, la guilde ou l'ensemble des
  réactions ou des messages, le profil d'un tiers, et pour `EditMessage` un acteur ou d'autres champs que le contenu.

### API publique proposée

```csharp
// SeededTextChannel, SeededVoiceChannel, SeededDMChannel (in a DM, the acting user is the bot or a recipient). All four:
/// <exception cref="InvalidOperationException">The channel, the message, the user or the reaction does not exist, or the state refuses the gesture.</exception>
/// <summary>Makes a user start typing in this channel, as a user other than the bot would (the bot types through REST).</summary>
public void Typing(ulong userId);
/// <summary>Makes the author of a message replace its content, as a user other than the bot would (the bot edits its own messages through REST).</summary>
public void EditMessage(ulong messageId, string content);
/// <summary>Deletes a message of this channel, as its author or a moderator other than the bot would.</summary>
public void DeleteMessage(ulong messageId);
/// <summary>Removes the reaction a user added to a message: the counterpart of <c>Reaction</c>, with the same emoji syntax.</summary>
public void RemoveReaction(ulong messageId, string emoji, ulong userId, bool burst = false);
```

```csharp
async Task SeedGestures_OfAnotherUser_ReachTheConnectedBot()
{
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test");
    var general = guild.TextChannel("general");
    var alice = guild.Member("alice");
    var draft = general.Message("helo", alice);
    general.Reaction(draft, "👍", alice);
    using var client = await ConnectAsync(discord);                // test helper: StartAsync, then Gateway.WaitForReadyAsync
    var deleted = new List<ulong>();
    client.MessageDelete += e => { deleted.Add(e.MessageId); return default; };
    general.EditMessage(draft, "hello");                           // MESSAGE_UPDATE
    general.RemoveReaction(draft, "👍", alice);                    // MESSAGE_REACTION_REMOVE
    general.DeleteMessage(draft);                                  // MESSAGE_DELETE
    await discord.Gateway.FlushAsync();
    Assert.Equal([draft], deleted);
    Assert.Empty(discord.Recorded.Requests);                       // none of it is a request of the bot
}
```

### Conséquences

- Quatre méthodes publiques sur trois poignées, aucun type, aucun fait nouveau. Deux changements d'état sans effet par
  REST : la saisie refuse un non-participant d'un salon privé, le retrait d'une réaction sait viser une super-réaction.
- Parité : aucune ligne promue ni exclue. Consignes : [`state.md`](../technical/state.md), « À implémenter (M1-06C) ».
  Tâches : M1-06C (rest-implementer), M1-ADR-04K (architect, basse priorité).

---

## Amendement 04K — Rôles, pseudo et timeout d'un membre par le seed

- **Statut** : Proposé
- **Date** : 2026-12-22
- **Tâche** : M1-ADR-04K, agent `architect` (lettre annoncée par 04G ; 04H reste réservée à M4-ADR-04H)

### Contexte

`guild.Member(…)` crée une adhésion nue : rôle, pseudo et timeout ne se posent que par une requête du bot, journalisée, et
refusée dans une guilde sans lui. Le bot et le propriétaire naissent avec la guilde, hors d'atteinte d'une option de création,
alors que les permissions du bot viennent de ses rôles (04D, § 4). Un modérateur qui donne un rôle, renomme ou met en timeout
produit `GUILD_MEMBER_UPDATE`, que les bots traitent couramment (critère de 04G) ; l'état a l'opération, la Gateway traduit son
fait. NetCord (`NetCord/Rest/` @ `92e737cb`, 1.0.0-beta.30) n'a pas de type qui convienne : `GuildUserOptions` a un constructeur
`internal` ; `GuildUserProperties`, public (`Nickname`, `RolesIds`), exige un jeton OAuth2 et n'a ni timeout ni date d'adhésion.

### Options

**A — Des options à la création seulement** : ni le bot ni le propriétaire, aucun `GUILD_MEMBER_UPDATE`. **B — Des gestes
seulement** : deux appels et deux events pour décrire un état. **C — Les deux** : un état à la création (05C), des gestes
ensuite (04F). **D — Une poignée `SeededMember`** : `Member` rend un `ulong` que tout le seed consomme. **E — Un geste
`UpdateMember(userId, options)`** : trois états par champ (absent, effacé, valeur) à exprimer dans un type. Rôles : **R1**
`AddMemberRole` et `RemoveMemberRole`, deux noms pour un sens que l'event ne porte pas ; **R2** `SetMemberRoles`. Timeout :
**T1** un instant, que le test écrirait sans connaître l'horloge du fake, injectée et figée par défaut ; **T2** une durée.

### Décision

**C, R2 et T2** : un type d'options et trois gestes sur `SeededGuild`, qui nomment les mêmes réglages.

- **`SeededMemberOptions`**, dernier paramètre facultatif des deux `Member` : `RoleIds`, `Nickname`, `TimedOutFor`, `JoinedAt`.
  Le membre **naît** ainsi : le fait d'adhésion porte ces valeurs (`GUILD_MEMBER_ADD`), sans `GUILD_MEMBER_UPDATE`.
  `JoinedAt` n'est pas comparé à l'horloge, comme un ID explicite ; sans lui, l'horloge.
- **Trois gestes**, pour tout membre, bot et propriétaire compris : `SetMemberRoles` (la liste complète, vide pour aucun :
  `GUILD_MEMBER_UPDATE` porte la liste, pas ce qui a changé), `SetMemberNickname` (`null` ou vide l'efface),
  `SetMemberTimeout` (`null` le lève). Opération de la route, appelant `Fixture` : un fait si une valeur change, rien sinon.
- **Rôles** : ceux de cette guilde, copiés à l'appel, doublons confondus. Un rôle inconnu ou d'une autre guilde lève
  `InvalidOperationException`, quoi que la route fasse d'un ID inconnu ; `guild.Id` (`@everyone`, implicite),
  `ArgumentException`. Les rôles du bot comptent aussitôt dans ses permissions calculées.
- **Pseudo** : au plus 32 caractères. **Timeout** : une durée positive d'au plus 28 jours (borne documentée), comptée sur
  l'horloge du fake à l'appel ; hors borne, `ArgumentOutOfRangeException`. Rien n'expire, faute de minuteur : une date
  dépassée vaut « plus en timeout », comme chez Discord. **Sans timeout possible** : le propriétaire et un membre
  `ADMINISTRATOR` (403 documenté, `resources/guild.mdx`), pour tout appelant, à la création comme au geste
  (`InvalidOperationException`). Le bot, lui, s'y met par le seed : « le bot ne se met pas lui-même en timeout » est une règle
  de la route, gardée sur l'appelant `Bot` comme l'expulsion (04F).
- **Règles communes**, celles de 04F : refus en `InvalidOperationException`, rien d'écrit ; ni retour, ni ID alloué, ni entrée
  de `Recorded.Requests` ; guilde sans le bot acceptée ; ni permission ni hiérarchie des rôles, avant comme après M4-REST-05.
- **Hors du seed** : `mute` et `deaf` (M3-07), avatar et bannière de guilde, `flags`, `pending`, `premium_since`, raison
  d'audit (M4-REST-08), rôles `managed`, timeout déjà passé (avancer l'horloge), options du propriétaire synthétique.

### API publique proposée

```csharp
/// <summary>Optional settings of a seeded guild member; <see langword="null"/> (or empty) means none.</summary>
public sealed class SeededMemberOptions
{
    public IEnumerable<ulong>? RoleIds { get; init; }       // the roles of the member, other than @everyone
    public string? Nickname { get; init; }                  // the guild nickname, at most 32 characters
    public TimeSpan? TimedOutFor { get; init; }             // timed out for this long from the fake's clock at creation, at most 28 days
    public DateTimeOffset? JoinedAt { get; init; }          // when the member joined; null for the fake's clock
}
// SeededGuild — replaces Member(string username, ulong? id = null) and Member(ulong userId); existing calls compile
public ulong Member(string username, ulong? id = null, SeededMemberOptions? options = null);
public ulong Member(ulong userId, SeededMemberOptions? options = null);
// SeededGuild — what a moderator other than the bot does to any member, the bot and the owner included. All three:
/// <exception cref="InvalidOperationException">The guild, the user or a role does not exist, the user is not a member, or the member cannot be timed out.</exception>
/// <summary>Replaces the roles of a member; an empty list removes them all.</summary>
public void SetMemberRoles(ulong userId, IEnumerable<ulong> roleIds);
/// <summary>Sets the guild nickname of a member; <see langword="null"/> or empty removes it.</summary>
public void SetMemberNickname(ulong userId, string? nickname);
/// <summary>Times a member out for a duration counted from the fake's clock; <see langword="null"/> lifts the timeout.</summary>
public void SetMemberTimeout(ulong userId, TimeSpan? duration);
```

```csharp
async Task SeedMember_BornWithARoleThenModerated_ReachesTheConnectedBot()
{
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test");
    var mods = guild.Role("mods");
    var alice = guild.Member("alice", options: new() { RoleIds = [mods], Nickname = "Al", TimedOutFor = TimeSpan.FromHours(1) });
    using var client = await ConnectAsync(discord);                // test helper: GuildUsers intent, StartAsync, WaitForReadyAsync
    var updated = new List<ulong>();
    client.GuildUserUpdate += user => { updated.Add(user.Id); return default; };
    guild.SetMemberRoles(discord.ApplicationId, [mods]);           // the bot gets a role: GUILD_MEMBER_UPDATE of itself
    guild.SetMemberTimeout(alice, null);                           // a moderator lifts alice's timeout; a second call publishes nothing
    await discord.Gateway.FlushAsync();
    Assert.Equal([discord.ApplicationId, alice], updated);         // timing out guild.OwnerId would throw
}
```

### Conséquences

- Un type public et trois méthodes ; `Member` gagne un paramètre facultatif. Aucun fait nouveau ; parité : aucune ligne promue
  ni exclue. Consignes : [`state.md`](../technical/state.md), « À implémenter (M1-06D) ». Tâche : M1-06D (rest-implementer).

---

## Amendement 04L — Application installée dans une guilde sans utilisateur bot

- **Statut** : Proposé
- **Date** : 2026-12-22
- **Tâche** : M2-13C, agent `architect` (implémentation : M2-13F ; 04H reste réservée à M4-ADR-04H)

### Contexte

Une guilde n'a que deux états, bot membre ou non (04B), et l'amendement 07D de l'[ADR 0007](0007-interaction-model.md) lit
l'installation de guilde dans l'adhésion du bot. Discord en connaît un troisième : « Application commands do not depend on a bot
user in the guild », le scope `applications.commands` « can be used independently » (`interactions/application-commands.mdx`,
« Authorizing Your Application », `discord-api-docs` @ `f97af663`). Une application sans utilisateur bot y enregistre ses commandes
de guilde et y reçoit ses interactions ; le fake, lui, répond `50001` à ses routes de commandes et refuse la requête d'interaction.

### Options

**A — Rien** : la guilde par défaut ou `RestEffect.Error` (04B), qui prêtent au bot une adhésion qu'il n'a pas. **B — Un paramètre
`withApplication` de `Seed.Guild`** : une combinaison à refuser (`withBot: true` sans application), un état figé à la création.
**C — Une énumération** à la place de `withBot` : une rupture. **D — Un geste `guild.InstallApplication()`**, celui de
l'administrateur qui autorise l'application sans le scope `bot`. **E — Une option du fake** : toutes les guildes, sans cas mixte.

### Décision

**Option D.** Le seed joue le geste d'un administrateur, comme `SetCommandPermissions` (04J) ; `withBot` garde son sens, l'adhésion.

#### 1. L'installation, un fait de la guilde

- Une guilde sait si l'application y est **installée** (`GUILD_INSTALL`), et **l'adhésion du bot l'implique** : le scope `bot` inclut
  `applications.commands` (`topics/oauth2.mdx`). Trois états : non installée, installée sans le bot, installée avec le bot.
- `guild.InstallApplication()` installe l'application sans y faire entrer le bot. Dans une guilde déjà installée, bot membre
  compris, rien ne change. Ni ID alloué, ni entrée de `Recorded.Requests`, ni dispatch.
- **Le bot rejoint** (`guild.Member(discord.ApplicationId)`) : rien de plus que 04B. **Le bot part ou est retiré** : l'installation
  **finit avec son adhésion**, qu'elle l'ait précédée ou non (hypothèse, UR-135 : l'intégration part avec le bot ; tout ce qui
  est livré reste vrai). Un nouvel `InstallApplication()` la rétablit : un test peut jouer l'hypothèse inverse.
- *Rejeté* : désinstaller par le seed (une guilde `withBot: false` le dit déjà) ; retirer avec l'installation les commandes de la
  guilde et leurs permissions ; mettre dans l'état l'installation par l'utilisateur, qui reste une donnée de la requête (07D).

#### 2. REST

Seule la famille des **commandes de guilde** (`/applications/{application_id}/guilds/{guild_id}/commands…`) juge l'installation au
lieu de l'adhésion : installée, la guilde répond comme une guilde du bot ; non installée, 403 `50001` (observé, UR-001). La réponse
pour une guilde inexistante n'est pas décidée ici (PAR-ERR-02A). Le reste du tableau de 04B, § 2, juge toujours l'**adhésion** :
la guilde, ses sous-ressources, ses salons et leurs messages, `GET /users/@me/guilds`. Le `PUT` des permissions reste 403 `20001`.

#### 3. Interactions et Gateway

La clé `"0"` d'une guilde suit l'**installation**, non plus l'adhésion. Le tableau de 07D, § 1, gagne une ligne, et sa « guilde
sans le bot » se lit « guilde où l'application n'est pas installée » :

| Lieu | Sans `WithUserInstall()` | Avec |
| --- | --- | --- |
| Guilde où l'application est installée sans le bot | `{"0": guilde}`, `context` 0 | `{"0": guilde, "1": invocateur}`, `context` 0 |

- Les commandes de la guilde y sont visibles ; `integration_types` et les clés écrites suivent 07D, § 2, sans changement.
- **`app_permissions`** (champ racine) : avec la clé `"0"` et sans le bot, les permissions de **`@everyone`** réduites à ce qu'une
  réponse utilise (`change-log.mdx`, 2022-06-29, « apps without a bot user »), que la clé `"1"` soit écrite ou non. Avec le bot,
  les siennes. Un salon partiel, lui, ne porte `app_permissions` que si le bot est membre (`change-log.mdx`, 2026-07-16).
- **Composants et modals** (07D, § 3) : la clé `"0"` héritée vaut tant que l'application est **installée** ; elle tombe donc
  toujours au départ du bot (§ 1), et tient dans une guilde installée sans lui.
- **Followups** : aucune limite avec la clé `"0"` (07D, § 4). Payload : `guild_id`, `guild` et `member` comme dans toute guilde.
- **Gateway et messages** : une installation n'est pas une adhésion. La guilde n'est ni dans `READY.guilds` (« Guilds the user is
  in ») ni l'objet d'un `GUILD_CREATE`, aucun de ses faits n'est dispatché (04B, § 3) et `Interaction.Guild` y vaut `null`.
  `INTERACTION_CREATE` y arrive, puisqu'il s'adresse à l'application (07D, § 4). La réponse et les followups publics ne se lisent
  que par le jeton (routes de salon : `50001`) et ne sont pas dispatchés ; un éphémère l'est, sans guilde (07B, § 2).

### API publique proposée

```csharp
// SeededGuild
/// <summary>Installs the application in this guild without its bot user, as an administrator who authorizes it with the
/// <c>applications.commands</c> scope alone: guild commands can be registered and interactions are received there.</summary>
/// <remarks>The bot stays out of the guild and sees it neither through REST nor through the Gateway. Does nothing when the
/// application is already installed, as it always is where the bot is a member. The installation ends when the bot leaves.</remarks>
/// <exception cref="InvalidOperationException">The guild no longer exists.</exception>
public void InstallApplication();
```

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild("Elsewhere", withBot: false);
guild.InstallApplication();                                    // applications.commands only: no bot user joins
var lobby = guild.TextChannel("lobby");
using var rest = discord.CreateRestClient();
await rest.CreateGuildApplicationCommandAsync(discord.ApplicationId, guild.Id, new SlashCommandProperties("ping", "Pings"));
var result = await discord.Interactions.SlashCommand("ping", guild.Member("alice"), lobby.Id)
    .ExecuteAsync(i => PingHandler.RunAsync((SlashCommandInteraction)i));   // owners: {"0": guild.Id}; i.Guild is null
Assert.Equal(50001, (await Assert.ThrowsAsync<RestException>(() => rest.GetChannelAsync(lobby.Id))).Error!.Code);
```

### Conséquences

- Une méthode publique, aucun type. État : un booléen par guilde et un fait interne sans dispatch ; rien ne change dans `Gateway/`.
  Sans appel à `InstallApplication()`, aucun comportement livré ne change, hors le texte de quatre refus locaux.
- Parité : `field:authorizing_integration_owners`, `field:app_permissions`, `field:resolved`, `field:channel`, notes des routes de
  commandes de guilde et de `50001`. Consignes : [`state.md`](../technical/state.md) et
  [`interactions.md`](../technical/interactions.md), « À implémenter (M2-13F) ». Tâche : M2-13F, un lot en deux parties
  (rest-implementer, puis interactions-implementer). Points utilisateur : UR-134 (forme de l'API), UR-135 (test manuel).

---

## Amendement 04M — Réponse d'un tiers à un message par le seed

- **Statut** : Proposé
- **Date** : 2026-12-22
- **Tâche** : M1-ADR-04M, agent `architect` (implémentation : M1-06E ; 04H reste réservée à M4-ADR-04H)

### Contexte

L'état sait créer une réponse (type 19, `message_reference`, `referenced_message`, ping de l'auteur cité) et retient, depuis
M3-04C, qu'un message répond à une réponse d'interaction : de là dépend ce qu'une application sans `MESSAGE_CONTENT` en lit.
Seul le `POST` du bot y mène. La réponse d'un tiers, celle qu'un bot reçoit, ne se met en scène que par une opération interne de
l'état. Le ping est réglé par `allowed_mentions.replied_user` (`resources/message.mdx`, `discord-api-docs` @ `f97af663`).

### Options

**A — Rien** : le scénario de M3-04C reste hors de l'API publique. **B — Deux propriétés de `SeededMessageOptions`**, `ReplyTo`
et `MentionRepliedUser`. **C — Un geste `channel.Reply(messageId, content, authorId)`** : une seconde voie de création, qui
redoublerait `id` et les options. **D — Le `MessageReferenceProperties` de NetCord** en option : il porte `FailIfNotExists`, un
salon, une guilde et le forward, autant de réglages à refuser. Ping : **P1** un booléen ; **P2** un `AllowedMentionsProperties`,
qui ouvrirait le filtrage de toutes les mentions.

### Décision

**B et P1.** Une réponse est un message qui naît avec une cible : un état décrit à la création (05C), pas un geste de plus.

- **`ReplyTo`** : l'ID d'un message **du même salon**. Le message créé est de type 19 (`REPLY`), porte `message_reference`
  (message, salon, guilde) et `referenced_message`. Création par l'opération de la route, appelant `Fixture`.
- **Cible refusée** (`InvalidOperationException`, rien d'écrit, aucun ID alloué) : inconnue, d'un autre salon, déjà supprimée, ou
  éphémère (un éphémère n'est pas dans le salon, et nul autre que son destinataire ne le voit). Le seed répond toujours comme
  `fail_if_not_exists: true` : une réponse créée sans sa référence cacherait une faute du test. `ReplyTo = 0` :
  `ArgumentOutOfRangeException`, comme un `id` nul.
- **Cible supprimée ensuite** : la réponse reste de type 19 et garde `message_reference` ; `referenced_message` devient `null`
  (`message.mdx`, note 4), comme pour une réponse du bot.
- **Type de la cible** : aucun contrôle, comme la route (un message système, un forward, une réponse se citent).
- **`MentionRepliedUser`**, vrai par défaut comme dans le client : l'auteur cité entre dans `mentions`, après les mentionnés du
  contenu. Faux, il n'y entre que si le contenu le nomme ; les autres mentions ne changent pas. Sans `ReplyTo`, sans effet.
- **Réponse à une réponse d'interaction** (initiale ou followup) : l'état le retient d'après la cible (M3-04C). Sans
  `MESSAGE_CONTENT`, le contenu reste caché même quand le ping mentionne le bot, et se lit s'il nomme le bot (hypothèse, UR-128).
- **Auteur** : tout utilisateur du fake, bot compris (un historique à poser ; le bot sous test répond par REST) ; en salon privé,
  un participant (ADR 0014).
- **Autres options** : `Pinned`, `Components` et `ComponentsV2` se combinent sans règle de plus. Un `id` explicite date la réponse,
  sans comparaison à la date de la cible.
- **Effets** : un `MessageCreated`, que la Gateway rend en `MESSAGE_CREATE` avec `referenced_message` ; rien dans
  `Recorded.Requests` ; guilde et salon privé sans le bot acceptés.
- **Hors du seed et rejeté** : le forward (`message_snapshots`), une cible absente tolérée, une cible d'un autre salon, le
  filtrage des autres mentions, une cible ajoutée par `EditMessage` ; C, D, P2.

### API publique proposée

```csharp
// SeededMessageOptions
/// <summary>Gets the ID of the message of the same channel this message replies to; <see langword="null"/> when it is not a reply.</summary>
/// <remarks>The message gets the type <c>REPLY</c> (19) and references its target, which must exist in the channel and not be ephemeral.</remarks>
public ulong? ReplyTo { get; init; }
/// <summary>Gets whether a reply notifies the author of the replied-to message, who is then among its mentions; <see langword="true"/> by default.</summary>
/// <remarks>Without <see cref="ReplyTo"/> it has no effect. When <see langword="false"/>, that author is mentioned only if the content names them.</remarks>
public bool MentionRepliedUser { get; init; } = true;

// Message(content, authorId, id, options): unchanged signature, on the three handles
/// <exception cref="ArgumentOutOfRangeException">…, or <see cref="SeededMessageOptions.ReplyTo"/> is zero.</exception>
/// <exception cref="InvalidOperationException">…, or the replied-to message is not a message of this channel (unknown, deleted, ephemeral, or of another channel).</exception>
```

```csharp
async Task SeedReply_ToAnInteractionResponse_PingsTheBotButStaysHiddenWithoutMessageContent()
{
    await using var discord = FakeDiscord.Create(new() { PrivilegedIntents = GatewayIntents.GuildUsers });   // no MESSAGE_CONTENT
    var guild = discord.Seed.Guild("Test");
    var general = guild.TextChannel("general");
    var alice = guild.Member("alice");
    var pong = (await discord.Interactions.SlashCommand("ping", alice, general.Id)
        .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("pong")))).Response!.Id;
    var thanks = general.Message("thanks", alice, options: new() { ReplyTo = pong });
    var quiet = general.Message("ok", alice, options: new() { ReplyTo = thanks, MentionRepliedUser = false });
    using var rest = discord.CreateRestClient();
    var read = await rest.GetMessageAsync(general.Id, thanks);
    Assert.Equal((MessageType.Reply, pong, ""), (read.Type, read.ReferencedMessage!.Id, read.Content));   // pinged, yet hidden
    Assert.Contains(read.MentionedUsers, user => user.Id == discord.ApplicationId);
    Assert.Empty((await rest.GetMessageAsync(general.Id, quiet)).MentionedUsers);
}
```

### Conséquences

- Deux propriétés publiques, aucun type, aucun fait ; l'état ne change pas (l'opération de la route sait déjà tout cela). Parité :
  aucune ligne promue ni exclue. Consignes : [`state.md`](../technical/state.md), « À implémenter (M1-06E) ». Tâche : M1-06E
  (rest-implementer), qui remplace aussi par l'API publique les appels internes des tests de M3-04C.

---

## Amendement 04N — Un tiers en vocal par le seed

- **Statut** : Proposé
- **Date** : 2026-12-22
- **Tâche** : M3-ADR-VOICE, agent `architect` (implémentation : M3-07B, après M1-REST-07C)

### Contexte

M3-07 a mis les états vocaux dans l'état : le bot y entre par l'op 4, et l'opération sert déjà un tiers, qu'aucune API publique
n'y place. `VOICE_STATE_UPDATE` est de ceux qu'un bot traite couramment (critère de 04G), et M1-REST-07C fait appliquer `mute`,
`deaf` et `channel_id` par le `PATCH` d'un membre, refusés hors vocal (400 `40032`) : sans tiers en vocal, cette route ne se teste
pas. `mute` et `deaf` appartiennent à l'adhésion ; 04K les avait renvoyés ici. NetCord (`NetCord/Gateway/` @ `92e737cb`) n'a que
`VoiceStateProperties`, le `d` de l'op 4 du bot, qui redit la guilde.

### Options

Lieu : **A** rien ; **B** `guild.SetVoiceState(userId, channelId, …)`, miroir de l'op 4 : `null` pour partir, et un salon non
vocal à refuser à l'exécution ; **C** `Join` et `Leave` sur `SeededVoiceChannel`, dont le type exclut le salon non vocal ; **D** une
option de `SeededMemberOptions` : ni changement de salon, ni départ. `mute` et `deaf` du serveur : **S1** hors du seed ; **S2** dans
les options de `Join` : un réglage d'adhésion, qu'un second `Join` effacerait sans le dire ; **S3** deux gestes de modérateur sur
`SeededGuild`, à côté de ceux de 04K.

### Décision

**C et S3.**

- **`voice.Join(userId, options)`** : le membre entre dans ce salon, y arrive d'un autre salon vocal de la guilde, ou y change
  `self_mute` et `self_deaf`. L'état vocal demandé remplace le précédent, comme l'op 4 ; sans changement, rien n'est publié.
- **`voice.Leave(userId)`** : le membre quitte ce salon, de lui-même ou déconnecté par un modérateur (l'event ne dit pas qui : un
  seul nom, comme `RemoveMember`). Il doit s'y trouver, sinon `InvalidOperationException` : un geste fait quelque chose.
- **Qui** : un membre de la guilde. Refus (`InvalidOperationException`, rien d'écrit) : salon ou guilde disparus, utilisateur
  inconnu, non-membre. Un salon non vocal est exclu par la poignée (`VoiceChannel`, `StageChannel`). L'état vocal d'un tiers
  finit avec son adhésion ou son salon (M3-07) ; aucune session ne le termine.
- **Le bot** n'entre en vocal que par son op 4, qui lie l'état vocal à sa session Gateway : `Join` le refuse s'il n'y est pas.
  Déjà en vocal, il se déplace (`Join`, sans options : `ArgumentException` sinon) et se déconnecte (`Leave`) par le seed, comme
  par un modérateur ; son état garde sa session et ses réglages.
- **Stage** : le membre y arrive en auditeur, `suppress` vrai (hypothèse, UR-144). Parler, demander la parole : hors du seed.
- **`guild.SetMemberMute(userId, mute)` et `SetMemberDeaf(userId, deaf)`** : un modérateur coupe ou rend le micro ou le son d'un
  membre **en vocal**, bot compris. Hors vocal : `InvalidOperationException`, le pendant du `40032`, règle de la cible et non de
  l'appelant. La valeur reste sur l'adhésion après le départ et revient au prochain `Join`. Sans changement, rien.
- **Ce que le bot voit** : `VOICE_STATE_UPDATE` avec `member` sous `GUILD_VOICE_STATES` ; `voice_states` et `members` de
  `GUILD_CREATE`, donc `Guild.VoiceStates` du cache de NetCord. `mute` et `deaf` publient ce que publie le `PATCH` du bot, qui
  agit sur ce même état.
- **Règles communes**, celles de 04F : ni retour, ni ID alloué, ni entrée de `Recorded.Requests` ; guilde sans le bot acceptée,
  rien n'y est dispatché ; ni `CONNECT`, ni limite d'utilisateurs, ni hiérarchie (M4-REST-05).
- **Hors du seed et rejeté** : caméra et partage d'écran, `VOICE_SERVER_UPDATE` (aucun serveur vocal, `vision.md`), un
  `session_id` choisi, `mute` et `deaf` à la création du membre, le statut d'un salon vocal ; B, D, S2.

### API publique proposée

```csharp
/// <summary>Optional settings of a seeded voice state; <see langword="null"/> means neither.</summary>
public sealed class SeededVoiceStateOptions
{
    public bool SelfMute { get; init; }   // the user muted themselves
    public bool SelfDeaf { get; init; }   // the user deafened themselves
}
// SeededVoiceChannel (voice and stage channels)
/// <summary>Makes a member join this channel, move to it from another voice channel of the guild, or change their self mute and deafen flags in it.</summary>
/// <remarks>Replaces the member's voice state, as Gateway opcode 4 does for the bot. The bot enters voice through its own client only;
/// once it is there the seed moves it, with no options.</remarks>
/// <exception cref="ArgumentException"><paramref name="userId"/> is the bot and <paramref name="options"/> is not <see langword="null"/>.</exception>
/// <exception cref="InvalidOperationException">The channel or the user does not exist, the user is not a member of the guild, or is the bot outside of voice.</exception>
public void Join(ulong userId, SeededVoiceStateOptions? options = null);
/// <summary>Makes a member leave this channel, on their own or disconnected by a moderator other than the bot.</summary>
/// <exception cref="InvalidOperationException">The channel or the user does not exist, or the user is not in this channel.</exception>
public void Leave(ulong userId);
// SeededGuild — what a moderator other than the bot does to a member who is in a voice channel. Both:
/// <exception cref="InvalidOperationException">The guild or the user does not exist, the user is not a member, or is not in a voice channel.</exception>
/// <summary>Mutes or unmutes a member for the whole guild (server mute); the value stays on the membership once they leave.</summary>
public void SetMemberMute(ulong userId, bool mute);
/// <summary>Deafens or undeafens a member for the whole guild (server deafen); the value stays on the membership once they leave.</summary>
public void SetMemberDeaf(ulong userId, bool deaf);
```

```csharp
async Task SeedVoice_MemberJoins_IsMovedAndMutedByTheBot()
{
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test");
    var (lounge, afk) = (guild.VoiceChannel("lounge"), guild.VoiceChannel("afk"));
    var alice = guild.Member("alice");
    using var client = await ConnectAsync(discord);                // test helper: GuildVoiceStates intent, StartAsync, WaitForReadyAsync
    var seen = new List<ulong?>();
    client.VoiceStateUpdate += state => { seen.Add(state.ChannelId); return default; };
    await Assert.ThrowsAsync<RestException>(() => client.Rest.ModifyGuildUserAsync(guild.Id, alice, o => o.Muted = true));   // 40032
    lounge.Join(alice, new() { SelfDeaf = true });
    await client.Rest.ModifyGuildUserAsync(guild.Id, alice, o => { o.Muted = true; o.ChannelId = afk.Id; });   // the bot moves and mutes her
    afk.Leave(alice);                                              // lounge.Leave(alice) would throw: she is in afk
    await discord.Gateway.FlushAsync();
    Assert.Equal(lounge.Id, seen[0]);
    Assert.Null(seen[^1]);
}
```

### Conséquences

- Un type public et quatre méthodes ; aucun fait nouveau. État : un identifiant de session synthétique pour un tiers, et le
  déplacement du bot qui garde sa session. Parité : notes de `VOICE_STATE_UPDATE` et de `PATCH /guilds/{guild_id}/members/{user_id}`,
  aucune ligne promue ni exclue. Consignes : [`state.md`](../technical/state.md), « À implémenter (M3-07B) ». Tâche : M3-07B
  (rest-implementer, puis gateway-implementer pour les tests et notes Gateway), après M1-REST-07C.

---

## Amendement 04O — Présence d'un tiers par le seed

- **Statut** : Proposé
- **Date** : 2026-12-22
- **Tâche** : M3-ADR-PRESENCE, agent `architect` (implémentation : M3-07C)

### Contexte

Le fake ne modélise aucune présence : `presences` de `GUILD_CREATE` et de `GUILD_MEMBERS_CHUNK` sont vides, `PRESENCE_UPDATE`
n'est jamais produit, et l'op 3 du bot est sans effet (M3-07). L'event, sous l'intent privilégié `GUILD_PRESENCES`, porte `user`,
`guild_id`, `status`, `activities` et `client_status` (`events/gateway-events.mdx`, « Presence Update »). Pour l'écrire, NetCord
(`NetCord/Gateway/` @ `92e737cb`) n'a que `PresenceProperties` et `UserActivityProperties`, ce que le **bot** envoie : sans
sérialiseur public, au contraire des composants de 04I, et faits pour moitié de champs de Rich Presence. Ses énumérations
`UserStatusType`, `UserActivityType` et `Platform` sont publiques.

### Options

Portée : **A** par guilde (`guild.SetPresence`) : un utilisateur en ligne ici et hors ligne là, ce que Discord ne produit pas ;
**B** par utilisateur (`Seed.SetPresence`), diffusée à chacune de ses guildes. Types : **T1** ceux de NetCord, recopiés propriété
par propriété (une quinzaine de champs à tenir, ou des champs ignorés en silence) ; **T2** un petit type propre et les énumérations
de NetCord ; **T3** du JSON brut. `client_status` : **C1** jamais écrit (`Presence.Platform` de NetCord vaudrait `null`) ; **C2**
toujours écrit, déduit du statut, plateformes au choix.

### Décision

**B, T2 et C2.**

- **`Seed.SetPresence(userId, status, options)`** pose la présence **entière** d'un utilisateur (statut, activités, plateformes),
  comme l'event la porte ; chaque appel remplace la précédente. Identique : rien n'est publié.
- **Défaut** : hors ligne, sans activité, tant que le seed n'a rien dit ; `UserStatusType.Offline` y ramène.
- **Statut** : `Online`, `Idle`, `DoNotDisturb` ou `Offline`. `Invisible` lève `ArgumentException` : les autres voient un
  invisible hors ligne, l'event ne porte jamais cette valeur. Hors ligne avec des activités ou des plateformes : `ArgumentException`.
- **`SeededActivity(name, type)`**, avec `State`, `Details` et `Url` : « joue à X », un statut personnalisé (`Custom`, texte
  dans `State`), un stream. `created_at` vient de l'horloge du fake.
- **`client_status`** : toujours écrit. Sans `Platforms`, `desktop` porte le statut ; sinon chaque plateforme citée le porte ;
  hors ligne, l'objet est vide.
- **Qui** : tout utilisateur du fake, membre d'une guilde ou non (la présence l'y attend). Le bot : `ArgumentException`, il règle
  la sienne par `IDENTIFY` et l'op 3. Utilisateur inconnu : `InvalidOperationException`.
- **Dispatch** : un `PRESENCE_UPDATE` par guilde dont l'utilisateur est membre, par ID de guilde croissant, pour les sessions
  qui ont `GUILD_PRESENCES` et dont le bot est membre de la guilde ; `user` réduit à son `id` (« the only field which must be
  sent »). Rien à l'arrivée ni au départ d'un membre (hypothèse).
- **Projections** : `presences` de `GUILD_CREATE` porte la présence, si elle n'est pas hors ligne, de chaque membre que `members`
  liste : tous jusqu'à `large_threshold` avec `GUILD_PRESENCES`, les seuls membres en vocal sans lui (avertissement de « Guild
  Create »). `members` d'une grande guilde gagne les membres en ligne (« online, have a role, have a nickname, or are in a voice
  channel »). `GUILD_MEMBERS_CHUNK` porte celles de ses membres, demandées et sous `GUILD_PRESENCES`.
  `approximate_presence_count` compte les membres non hors ligne, sans le bot.
- **Règles communes** : ni ID alloué, ni entrée de `Recorded.Requests` ; rien n'expire.
- **Hors du seed et rejeté** : la présence du bot, le Rich Presence (`assets`, `party`, `timestamps`, `buttons`, `emoji`),
  `since` et `afk`, un statut différent par plateforme, la confidentialité du statut personnalisé ; A, T1, T3, C1.

### API publique proposée

```csharp
// DiscordSeed
/// <summary>Sets the presence of a user other than the bot, replacing the previous one: status, activities and platforms.</summary>
/// <remarks>A user is offline until this is called. The bot receives one <c>PRESENCE_UPDATE</c> per guild it shares with the user,
/// under the <c>GUILD_PRESENCES</c> intent.</remarks>
/// <exception cref="ArgumentException">The user is the bot, the status is <see cref="UserStatusType.Invisible"/> or undefined, an
/// activity or a platform is invalid, or an offline presence has activities or platforms.</exception>
/// <exception cref="InvalidOperationException">The user does not exist in this fake.</exception>
public void SetPresence(ulong userId, UserStatusType status, SeededPresenceOptions? options = null);

/// <summary>Optional settings of a seeded presence; <see langword="null"/> means no activity, on the desktop client.</summary>
public sealed class SeededPresenceOptions
{
    public IEnumerable<SeededActivity>? Activities { get; init; }   // what the user is doing, in display order
    public IEnumerable<Platform>? Platforms { get; init; }          // the clients the user is active on; null for desktop
}
/// <summary>An activity of a seeded presence: a game, a stream, a custom status.</summary>
public sealed class SeededActivity
{
    public SeededActivity(string name, UserActivityType type = UserActivityType.Playing);
    public string Name { get; }
    public UserActivityType Type { get; }
    public string? State { get; init; }     // the party status, or the text of a custom status
    public string? Details { get; init; }   // what the player is currently doing
    public string? Url { get; init; }       // the stream URL of a streaming activity
}
```

```csharp
async Task SeedPresence_AliceStartsPlaying_ReachesTheBotUnderGuildPresences()
{
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test");
    var alice = guild.Member("alice");
    discord.Seed.SetPresence(alice, UserStatusType.Idle);          // before the bot connects: in the presences of GUILD_CREATE
    using var client = await ConnectAsync(discord);                // test helper: Guilds | GuildPresences, StartAsync, WaitForReadyAsync
    Assert.Equal(UserStatusType.Idle, client.Cache.Guilds[guild.Id].Presences[alice].Status);
    var seen = new List<Presence>();
    client.PresenceUpdate += presence => { seen.Add(presence); return default; };
    discord.Seed.SetPresence(alice, UserStatusType.Online, new() { Activities = [new("Rocket League")], Platforms = [Platform.Mobile] });
    discord.Seed.SetPresence(alice, UserStatusType.Offline);
    await discord.Gateway.FlushAsync();
    Assert.Equal(("Rocket League", UserStatusType.Online), (seen[0].Activities[0].Name, seen[0].Platform[Platform.Mobile]));
    Assert.Equal(UserStatusType.Offline, seen[1].Status);
}
```

### Conséquences

- Deux types publics et une méthode. État : une présence par utilisateur et un fait nouveau ; `GuildProjection` la porte. Parité :
  `PRESENCE_UPDATE`, notes de `GUILD_CREATE` et `GUILD_MEMBERS_CHUNK`. Consignes : [`state.md`](../technical/state.md) et
  [`gateway.md`](../technical/gateway.md), « À implémenter (M3-07C) ». Tâche : M3-07C, un lot en deux parties (rest-implementer
  pour l'état et le seed, puis gateway-implementer).
