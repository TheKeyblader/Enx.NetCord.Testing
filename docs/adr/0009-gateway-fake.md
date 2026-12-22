# 0009 — Gateway fake : connexion en mémoire, sessions, barrières et commandes de test

- **Statut** : Acceptée
- **Date** : 2026-12-02
- **Auteur** : agent `architect`
- **Tâches liées** : M3-ADR-09, M3-01 à M3-10, M2-12, M2-10, M5-01, M6-02, PAR-SEAM-02, PAR-GW-01 ;
  à créer : M3-01B, M3-11, M3-04B, M3-ADR-08B, M1-ADR-04F, PAR-GW-02
- **Amendements** :
  - [09C — Protocole de session observé, écarts de M3-01, départ du bot](#amendement-09c--protocole-de-session-observé-écarts-de-m3-01-départ-du-bot)
    (**Accepté**, 2026-12-11) : remplace des passages des § 1, 2, 3, 5, 7 et 9
  - [09D — L'exception d'un handler d'interaction signalée au test](#amendement-09d--lexception-dun-handler-dinteraction-signalée-au-test)
    (**Proposé**, 2026-12-22) : complète les § 9 et § 11

## Contexte

Le bot reçoit ses events par un `GatewayClient` : il faut que ce vrai client se connecte au fake,
reçoive `READY` puis les dispatchs que l'état produit, survive à une coupure, et que le test sache
**quand** le bot a fini de réagir, sans délai réel. L'[ADR 0003](0003-state-model-and-concurrency.md)
a posé la file ordonnée de `StateChange` et renvoyé ici la barrière d'initialisation, la rétention
par session et les barrières de livraison. L'[ADR 0008](0008-services-harness.md) a livré
`CreateGatewayClient()` sans paramètre, dont le WebSocket refuse de se connecter (M2-12).

Seams **publics** vérifiés dans `netcord`, `main` @ `670c3a8` (paquet `1.0.0-beta.30`, cf.
`docs/parity/sources.md`), sous `NetCord/Gateway/` :

- NetCord crée **une connexion par tentative** (`IWebSocketConnectionProvider`), n'attend pas la fin
  d'un `HandleMessageReceived` `async void` avant de relire, mais appelle les handlers de façon
  synchrone avant de rappeler `ReceiveAsync` ; `StartAsync` envoie `IDENTIFY` sans attendre `HELLO`.
- Ses attentes sont réelles : heartbeat (`PeriodicTimer`), `Task.Delay` de reconnexion
  (`IReconnectStrategy`), limiteur 120 / 60 s, 5 s entre deux lots de shards. Il se reconnecte sauf
  pour 4004 et 4010 à 4014, envoie **toujours** `RESUME`, ignore l'op 1 du serveur et ne détecte pas
  l'absence d'op 11. Détail : [`docs/technical/gateway.md`](../technical/gateway.md).

Discord (`discord-api-docs` @ `639452b`) : un close 1000 ou 1001 du client invalide la session, tout
autre la laisse reprenable ; intents privilégiés et 4014 ; payload envoyé de 4 096 octets au plus ;
`shard_id = (guild_id >> 22) % num_shards`, events sans `guild_id` sur le shard 0 ; close codes.

## Options

### Option A — Serveur à boucle propre, barrière « écrit »

Une paire de `Channel<byte[]>` et une tâche serveur par connexion ; `FlushAsync` rend la main quand
les files sortantes sont vides. Mais `IDENTIFY` est traité plus tard, sur une autre tâche, et
« écrit » ne dit pas que NetCord a lu la frame, encore moins qu'un handler a tourné.

### Option B — Serveur passif, barrière de repos observée au seam

Le fake traite chaque message du client **dans** `SendAsync`, avant de rendre la main. Une seule
pompe traduit les faits de l'état. `FlushAsync` observe le seul signal que le seam donne : NetCord
revient chercher la frame suivante. Aucun minuteur dans le fake.

### Option C — Attendre des conditions, délai de garde réel

`WaitForAsync(() => received.Count == 1, timeout)` : un test qui vérifie qu'un event **n'arrive
pas** attend le délai entier, la suite devient lente ou instable (l'inverse de `vision.md`).

## Décision

**Option B.** Ce qui suit fixe le comportement ; le détail interne est dans
[`docs/technical/gateway.md`](../technical/gateway.md).

### 1. Connexion en mémoire

Un provider par client créé (un par shard pour un client shardé) rend à chaque tentative de NetCord
une connexion neuve, à usage unique.

- `OpenAsync` se termine de façon synchrone, lit la query, puis met `HELLO` en file. `SendAsync`
  **traite le message avant de rendre la main**. `ReceiveAsync` rend la frame suivante,
  **fragmentée** à la taille du tampon reçu ; file vide : tâche en attente, complétée sans
  continuation synchrone, pour qu'aucun handler NetCord ne tourne sur un thread du fake.
- **Close du serveur** : mis en file **après** les frames déjà en attente ; la session est détachée
  ou terminée dès cet instant (§ 3). **Close du client** : 1000 ou 1001 terminent la session, un
  autre code la laisse reprenable ; `Abort` et `Dispose` coupent sans close, session reprenable.
- Entre la mise en file d'un close et sa remise, un message du client est journalisé puis
  **ignoré, sans exception** (l'`IDENTIFY` que NetCord envoie aussitôt après une ouverture fermée en
  4012, ou un envoi qui croise un `Disconnect`). La connexion est « fermée » (`SendAsync` lève) une
  fois le close remis, ou après `CloseAsync`, `Abort` ou `Dispose` du client. Une lecture en attente
  se termine par une exception, comme sur une socket coupée, dès que le client quitte la connexion
  ou que le fake est fermé.
- **Frames** : texte, JSON UTF-8 non compressé ([ADR 0006](0006-wire-serialization.md)). Un message
  binaire, un JSON illisible ou de plus de 4 096 octets venant du client ferme en 4002.
- **Query de l'URI** : `encoding=etf`, `compress=zlib-stream` et `zstd-stream` lèvent
  `NotSupportedException` à l'ouverture (sinon le client échouerait sur chaque frame et se
  reconnecterait en boucle ; l'erreur sort de `StartAsync`, là où elle se corrige) ; `uncompressed`,
  absent ou vide est accepté ; `v` absent ou `10` est accepté, toute autre valeur : la connexion
  s'ouvre puis est fermée en 4012 (le fake ne parle que la v10, alors que Discord accepte encore la
  v9 : écart assumé).
- **Plusieurs connexions** indépendantes ; une session est attachée à une connexion au plus.

**Rejeté :** compresser côté fake (zstd demande une bibliothèque native) ; ignorer
`compress=zlib-stream` (boucle de reconnexion muette).

### 2. Sessions : états, séquence, reprise

Une connexion est « ouverte », puis « liée » à une session, puis fermée ; une session est « prête »
(liée), « détachée » (reprenable) ou « terminée ». `IDENTIFY` accepté crée la session **et** met
`READY` en file dans la même étape.

**IDENTIFY**, sur une connexion ouverte. Contrôles dans cet ordre, le premier qui échoue ferme la
connexion : jeton (4004), `shard` invalide (4010), `intents` absent ou bits inconnus (4013), intent
privilégié absent de `FakeDiscordOptions.PrivilegedIntents` (4014), plus de 2 500 guildes du bot
sur ce shard (4011). Sinon la session est créée, `READY` part avec `s = 1`, suivi des `GUILD_CREATE`.
`READY.guilds` ne dépend d'**aucun** intent ; les `GUILD_CREATE` exigent `GUILDS`.

- **`session_id`** : le numéro d'ordre de la session **dans ce fake** (32 caractères hexadécimaux),
  sans hasard ni horloge : même test, mêmes identifiants. Un client se rattache à son fake par un
  autre moyen (§ 7).
- **Séquence** : `s` appartient à la session, part de 1 et croît de 1 par dispatch, `RESUMED`
  compris. **Rétention** : la session garde **tous** ses dispatchs, y compris ceux produits pendant
  qu'elle est détachée, jusqu'à sa fin ; **aucune expiration par le temps** (§ 4).

**RESUME**, sur une connexion ouverte : session inconnue ou terminée, ou jeton différent ⇒ op 9
`d: false`, la connexion reste ouverte ; session encore liée à une connexion ouverte ⇒ op 9
`d: false` (transférer la session couperait le premier client, qui la reprendrait à son tour : les
deux se la disputeraient sans fin) ; `seq` supérieur au dernier `s` ⇒ close 4007 ; sinon les
dispatchs de `s > seq` sont rejoués dans l'ordre, avec leur `s` d'origine, puis `RESUMED`.

**Autres messages du client.** `HEARTBEAT` (op 1) à tout moment : op 11. Avant `IDENTIFY`, tout
opcode d'envoi documenté autre que 1, 2 et 6 ferme en 4003. Un second `IDENTIFY` sur une connexion
liée ferme en 4005 ; après un op 9, la connexion est de nouveau « ouverte ». Un opcode absent des
docs ou réservé au serveur ferme en 4001. **Une session vivante par client et par shard** : un
`IDENTIFY` accepté termine la session détachée que le même provider avait laissée pour le même
shard.

### 3. Close codes

Le fake produit seul 4001 à 4005, 4007 et 4010 à 4014, quand le protocole le veut ; 4000, 4008 et
4009 seulement par commande (4008 automatique : M6-02). Une commande `Disconnect(code)` suit le
destin de session du code : terminée pour 4004, 4007, 4009 et 4010 à 4014 ; reprenable pour tout
autre code (1001, 1006…). NetCord se reconnecte sauf pour 4004 et 4010 à 4014, puis envoie `RESUME` ;
si la session est terminée, le fake répond op 9 et NetCord s'identifie de nouveau.

### 4. Le temps

NetCord programme plusieurs attentes en **temps réel**, que l'horloge du fake ne voit pas. Le fake
ne crée **aucun minuteur** dans la Gateway et neutralise celles de NetCord par ses seams publics :
`HELLO.heartbeat_interval` à 45 000 ms par défaut (donc aucun heartbeat dans un test, réglable par
`FakeDiscordOptions.GatewayHeartbeatInterval`), une `ReconnectStrategy` à une tentative sans
délai, `NullRateLimiterProvider`, un `ILatencyTimer` sur le `TimeProvider` du fake, un seul lot de
shards.

- Avancer l'horloge virtuelle n'a **aucun effet sur la Gateway**. **Pas de chien de garde
  serveur** : un test qui avance de 15 minutes pour faire expirer un jeton d'interaction couperait
  toutes ses connexions ; une session qui expire se simule par
  `Disconnect(DiscordGatewayCloseCode.SessionTimedOut)`.
- **Heartbeat réel, sur demande** : le test règle `GatewayHeartbeatInterval` à quelques
  millisecondes et attend un signal, sans dormir ; c'est la seule entrée du temps réel. Connexion
  zombie non simulée ; débit serveur (4008, concurrence d'`IDENTIFY`) : M6-02.

**Rejeté :** un intervalle de heartbeat court par défaut ; un chien de garde sur l'horloge
virtuelle ; la stratégie de reconnexion par défaut de NetCord.

### 5. Des faits aux dispatchs

**Abonnement.** À la première session, la Gateway s'abonne (`SubscribeGateway`) ; elle le reste
jusqu'à la fermeture du fake. Sans session, les faits lus sont jetés.

**Un verrou Gateway, et une pompe.** Sessions, connexions, curseur et adhésions sont protégés par
un verrou propre au serveur Gateway, pris **avant** celui de l'état, jamais l'inverse (l'état
n'appelle pas la Gateway sous son verrou, il écrit dans le canal). Sous ce verrou : ni `await`, ni
I/O, ni handler ; les files des connexions et le journal des frames (§ 10) ont chacun un verrou
feuille, pris en dernier et sous lequel rien d'autre n'est pris. « Pomper » veut dire : lire les faits disponibles dans l'ordre et les traiter un
par un, par la tâche de fond, par un `IDENTIFY` ou un `RESUME` **avant** d'agir sur la session, ou
par une commande de test **avant** d'agir : ce que le test a committé avant une commande est
traduit avant elle.

**Barrière d'initialisation.** `IDENTIFY` pompe, prend la projection et le numéro `B` du dernier
changement (ensemble, sous le verrou de l'état), enregistre la session avec la borne `B`, puis met
en file `READY` et les `GUILD_CREATE`. La pompe ignore pour cette session tout fait de numéro
`≤ B`, déjà dans la projection : aucun fait n'est perdu ni rendu deux fois.

**Traitement d'un fait**, dans cet ordre : (1) **adhésion** : la pompe tient elle-même l'ensemble
des guildes du bot, note si le bot était membre **avant**, applique le fait, note s'il l'est
**après**, sans jamais relire l'état ; (2) **traduction** : fonction pure du fait vers zéro, un ou
plusieurs dispatchs ; (3) **par session**, prête ou détachée : adhésion, shard (§ 6), intents,
mise en forme propre à la session (`MESSAGE_CONTENT`), numérotation, mise en réserve, écriture si
la session est prête.

- **Règle d'adhésion.** Un dispatch de guilde passe si le bot en est membre avant **ou** après le
  fait : le `GUILD_CREATE` d'une arrivée et le `GUILD_DELETE` d'un départ passent tous deux (soumis
  au shard et à l'intent `GUILDS`) ; le fait suivant de la guilde quittée ne passe plus. Pour une
  session, l'ordre des `s` est l'ordre des commits.
- **Le bot rejoint une guilde** : un fait `BotJoinedGuild` porte la guilde complète et devient
  `GUILD_CREATE` ; `GuildCreated` aussi. La forme d'une guilde complète (`GuildProjection`) est
  unique (initiaux, arrivée du bot, `Interaction.Guild`) ; `members` suit les docs (sans l'intent
  `GUILD_PRESENCES`, le bot seul), comme pour un bot réel.
- **Le bot quitte une guilde ou en est retiré** : `GUILD_DELETE` avec le seul `id`, puis plus aucun
  dispatch de cette guilde. **Retirer le bot : pas de commande Gateway.** C'est un changement
  d'état (départ REST, ou `guild.RemoveMember(discord.ApplicationId)` : amendement 04F de
  l'[ADR 0004](0004-fake-discord-public-api.md)) dont la Gateway n'est que le témoin : une commande
  qui n'enverrait que `GUILD_DELETE` laisserait le REST répondre comme si le bot était encore
  membre. Le bot propriétaire ne quitte jamais sa guilde.

### 6. Sharding

Une session sans `shard` vaut `[0, 1]`. Un dispatch de guilde va aux sessions pour lesquelles
`(guild_id >> 22) % num_shards == shard_id`, avec le `num_shards` **de chaque session** ; un
dispatch sans guilde ne va qu'aux sessions de `shard_id` 0 (DM, group DM
([ADR 0014](0014-private-channels-dm-and-group-dm.md), § 5), `USER_UPDATE`, interaction en DM).
`READY.guilds` et les `GUILD_CREATE` initiaux sont filtrés par shard. Un `ShardedGatewayClient`
ouvre une connexion et une session par shard, chacune avec son provider. `GET /gateway/bot` rend
`shards: 1` et un `session_start_limit` de 1 000 sessions sans attente ; `GET /gateway` rend l'URL
sentinelle (M3-06).

### 7. Barrières

**`FlushAsync` attend le repos de la Gateway.** Elle rend la main quand, ensemble : (1) tous les
faits committés sont traduits ; (2) chaque connexion ouverte a une file sortante vide ; (3) le
client de chaque connexion ouverte est **revenu attendre** dans `ReceiveAsync` ; (4) aucune poignée
de main n'est en cours ; (5) aucune reconnexion n'est due. Les conditions sont réévaluées à chaque
signal et lues ensemble. Aucun sondage, aucun délai.

**Ce que le test tient pour acquis après `await discord.Gateway.FlushAsync()`** : tout ce qu'il a
provoqué avant l'appel a été dispatché et NetCord a mis son **cache à jour** ; chaque handler
concerné a été **appelé** ; un handler qui n'attend que le fake est **terminé**, et les dispatchs
nés de ses propres appels ont été traités (point fixe). Cela tient à deux faits : NetCord appelle
les handlers de façon synchrone avant de relire, et un appel REST au fake se termine sans
suspension, ce qui devient un **invariant du pipeline REST** (hors délai d'interception).
**La barrière ne voit pas** un handler qui se suspend pour de bon (`Task.Delay`, `Task.Run`, I/O,
délai virtuel d'une interception, 429 intercepté) : le test attend son propre signal, ou
`discord.Interactions.WaitForAsync` ([ADR 0007](0007-interaction-model.md)).

- **Garde-fous, sans horloge** : le `CancellationToken` du test (à l'annulation, le message décrit
  ce qui n'est pas au repos), et une borne : plus de 10 000 faits committés **pendant** un même
  appel lèvent `InvalidOperationException`. **Toujours passer le jeton du test.** **À ne pas
  faire :** appeler `FlushAsync` depuis un handler.
- **`WaitForReadyAsync(client)`** est `FlushAsync` suivie d'une vérification : le client est prêt et
  sa session est vivante dans ce fake, sinon `InvalidOperationException` avec les closes envoyés
  depuis le dernier repos (« 4014 Disallowed intent(s) »). Pour un `ShardedGatewayClient`, tous les
  shards.
- **Reconnaître un client sans registre** : un client appartient à ce fake si `client.Token` est
  **l'instance** de jeton du fake (`ReferenceEquals`), puis son `SessionId` désigne la session. Un
  client d'un autre fake lève `ArgumentException`. Le jeton d'un client du host est construit par
  NetCord.Hosting : M5-ADR-10 décidera du rattachement.

**Rejeté :** un délai de garde réel dans `FlushAsync` (le jeton du test donne le même diagnostic) ;
compter les requêtes REST en cours dans la barrière ; une barrière par commande.

### 8. Commandes de test

Le test agit sur le monde par l'état (`guild.Member("bob")` produit `GUILD_MEMBER_ADD`, un message
seedé produit `MESSAGE_CREATE`). `discord.Gateway` ne porte que ce que l'état ne sait pas dire :

| Commande | Effet | NetCord réagit par |
| --- | --- | --- |
| `Disconnect(closeCode, client)` | close du serveur avec ce code (§ 3) | reconnexion et `RESUME`, sauf 4004 et 4010 à 4014 |
| `RequestReconnect(client)` | op 7 ; la session reste reprenable | abandon, reconnexion, `RESUME` |
| `InvalidateSession(resumable, client)` | op 9 ; session terminée si `resumable` est faux | `IDENTIFY` sur la même connexion |
| `Dispatch(eventName, dataJson, guildId)` | un dispatch qui ne vient pas de l'état | l'event correspondant, ou `UnknownEvent` |

- **Synchrones, sans barrière** : la commande pompe, agit, rend la main ; le test appelle ensuite
  `FlushAsync`, **seule** barrière.
- **Cible** : `client` nul vise toutes les sessions prêtes ; sinon la session de ce client ; un
  client d'un autre fake lève `ArgumentException` ; sans session visée, `InvalidOperationException`.
- **`Dispatch`** sert aux events que l'état ne modélise pas (`PRESENCE_UPDATE`,
  `VOICE_SERVER_UPDATE`…) : routage par shard et intents d'après le nom, numéroté, mis en réserve,
  rejoué ; il ne modifie pas l'état et n'est filtré ni par l'adhésion ni par `MESSAGE_CONTENT`.
- **Rejouer des events manqués** passe par l'API publique de NetCord (`client.CloseAsync` avec un
  code 4000, un message seedé, puis `client.ResumeAsync(sessionId, sequence)`).

**Rejeté :** `discord.Gateway.GuildMemberAddAsync(…)` de `vision.md` et un `DispatchAsync` typé par
event (une seconde source d'events à côté de l'état) ; une commande qui retient les reconnexions.

### 9. Clients : fabriques et propriété

Le test passe la **configuration NetCord de son bot** ; le fake y remplace le transport. Aucun type
d'options propre au fake.

| Propriété de la configuration | Règle |
| --- | --- |
| `WebSocketConnectionProvider`, `Compression`, `Hostname` | toujours ceux du fake |
| `RestClientConfiguration` | `Hostname`, `RequestHandler` et `RateLimitManager` du fake (neufs par client) ; le reste de l'appelant |
| `ReconnectStrategy`, `RateLimiterProvider`, `LatencyTimer` | ceux de l'appelant, sinon ceux du § 4 |
| tout le reste (`Intents`, `Shard`, `Presence`, cache, `Logger`…) | ceux de l'appelant |

- La configuration reçue n'est pas modifiée ; ses propriétés de transport sont remplacées **sans
  erreur** : l'appelant peut passer la configuration de production telle quelle.
- **Shardé** : même règle par fabrique ; `MaxConcurrency` de l'appelant, sinon `TotalShardCount`
  s'il est fixé (un seul lot), sinon NetCord interroge `GET /gateway/bot` et obtient un shard. Un `MaxConcurrency` explicite plus petit que le nombre de shards coûte 5
  secondes **réelles** par lot (écrit dans la doc XML).
- **Propriété.** L'appelant possède le client et le dispose avant le fake. Disposer un client
  connecté **sans** `CloseAsync` est permis : le fake n'attend aucune reconnexion ; que NetCord ne
  se reconnecte pas tient à un accident de son code, le test de M3-01 est une **garde**
  (`PAR-SEAM-*`).
- **Fermeture du fake.** `DisposeAsync` arrête la pompe, se désabonne et coupe chaque connexion
  sans close, comme une panne réseau ; un `FlushAsync` en attente lève `ObjectDisposedException`.
- Une **garde de dérive** compare les propriétés publiques des configurations NetCord à la liste
  connue : une propriété ajoutée par NetCord échoue là.

**Rejeté :** `CreateGatewayClient(GatewayIntents intents, Shard? shard = null)` (une surcharge par
besoin) ; lever une erreur si l'appelant a renseigné un seam de transport ; un registre des clients.

### 10. Journal des frames

Point d'accroche pour M3-10, sans API publique ici ; livré par M3-01B. Un journal interne, dans
`Recording/`, reçoit **une entrée par frame dans les deux sens**, close compris : numéro de
connexion, `session_id`, sens, opcode, `t`, `s`, payload détaché, code et libellé d'un close. Le
`token` d'`IDENTIFY` et de `RESUME` est masqué, comme les jetons de route du journal REST. Un
dispatch mis en réserve pour une session détachée n'y entre qu'au rejeu. Les messages reçus
pendant une fermeture en cours y figurent, bien qu'ignorés. M3-10 décidera de l'exposition et des
assertions, par amendement de l'[ADR 0012](0012-agnostic-assertions.md).

### 11. Interactions et harnais Services

- **Voie Gateway (M3-08).** `InteractionCreated` de voie Gateway devient `INTERACTION_CREATE`, sans
  intent requis, routé par guilde ou sur le shard 0. La barrière de cette voie est `FlushAsync` :
  le terminal `DispatchAsync` de l'`InteractionRequest` committe, attend le repos, puis rend la
  photographie. Sans session prête, `DispatchAsync` lève `InvalidOperationException` avant tout
  commit.
- **Commandes texte (M3-09).** Aucune API de plus dans le cœur : le harnais s'abonne à
  `MessageCreate` sur un client connecté ; le test seede un message, appelle `FlushAsync`, puis lit
  le résultat par ID de message. Le démarrage du client du harnais et l'exécution d'une interaction
  par dispatch sont un amendement de l'ADR 0008 (`M3-ADR-08B`).
- **Hosting (M5-01).** `UseFakeDiscord` applique le tableau du § 9 aux options NetCord, seams de
  temps compris. Après `await host.StartAsync()`, `IDENTIFY` est déjà traité : `FlushAsync` suffit à
  attendre `READY`.

## API publique proposée

Namespace `Enx.NetCord.Testing` (corps omis, constructeurs non publics).

```csharp
public sealed class FakeDiscord : IAsyncDisposable
{
    public FakeDiscordGateway Gateway { get; }

    /// <summary>Creates a caller-owned NetCord gateway client connected to this fake.</summary>
    /// <param name="configuration">The bot's configuration, or null for NetCord's defaults. Transport replaced by the fake's;
    /// reconnect strategy, rate limiter and latency timer kept when set, otherwise deterministic ones that never wait.</param>
    public GatewayClient CreateGatewayClient(GatewayClientConfiguration? configuration = null);
    /// <remarks>An explicit MaxConcurrency below the shard count makes NetCord wait five real seconds per bucket.</remarks>
    public ShardedGatewayClient CreateShardedGatewayClient(ShardedGatewayClientConfiguration? configuration = null);
}

public sealed class FakeDiscordOptions
{
    /// <summary>The privileged intents enabled for the application, as in the Developer Portal. Defaults to all three.</summary>
    public GatewayIntents PrivilegedIntents { get; init; } = GatewayIntents.GuildUsers | GatewayIntents.GuildPresences | GatewayIntents.MessageContent;
    /// <summary>The heartbeat interval announced in HELLO (45 s); NetCord heartbeats on a real timer: the one setting that involves real time.</summary>
    public TimeSpan GatewayHeartbeatInterval { get; init; } = TimeSpan.FromSeconds(45);
}

/// <summary>Synchronizes a test with the in-memory Gateway and simulates what only the Gateway can do.</summary>
public sealed class FakeDiscordGateway
{
    /// <summary>Completes when the Gateway is idle: every committed change dispatched and read by its clients.</summary>
    /// <remarks>Do not call from a gateway handler. Always pass the test's cancellation token.</remarks>
    public Task FlushAsync(CancellationToken cancellationToken = default);
    /// <summary>Waits for the Gateway to be idle, then verifies that the client (or every shard) has a ready session on this fake.</summary>
    public Task WaitForReadyAsync(GatewayClient client, CancellationToken cancellationToken = default);
    public Task WaitForReadyAsync(ShardedGatewayClient client, CancellationToken cancellationToken = default);

    public void Disconnect(DiscordGatewayCloseCode closeCode, GatewayClient? client = null);   // close from the server side
    public void RequestReconnect(GatewayClient? client = null);                                 // opcode 7
    public void InvalidateSession(bool resumable = false, GatewayClient? client = null);        // opcode 9
    /// <summary>Dispatches an event that does not come from the fake's state; the state is not changed.</summary>
    public void Dispatch(string eventName, [StringSyntax(StringSyntaxAttribute.Json)] string dataJson, ulong? guildId = null);
}

/// <summary>Gateway close codes documented by Discord: UnknownError = 4000 … DisallowedIntents = 4014 (4006 is not documented).</summary>
public enum DiscordGatewayCloseCode { UnknownError = 4000, UnknownOpcode = 4001, DecodeError = 4002, NotAuthenticated = 4003,
    AuthenticationFailed = 4004, AlreadyAuthenticated = 4005, InvalidSequence = 4007, RateLimited = 4008, SessionTimedOut = 4009,
    InvalidShard = 4010, ShardingRequired = 4011, InvalidApiVersion = 4012, InvalidIntents = 4013, DisallowedIntents = 4014 }
```

Les exceptions de chaque méthode (`ArgumentException` pour un client d'un autre fake,
`InvalidOperationException` sans session visée, `OperationCanceledException`,
`ObjectDisposedException`) sont écrites dans les XML docs. `CreateGatewayClient(GatewayClientConfiguration? configuration = null)`
**remplace** `CreateGatewayClient()` : compatible à la source, la rupture binaire est sans effet
avant la première publication (M6-05). **Nom de l'énumération** : `DiscordGatewayCloseCode`, et non
`GatewayCloseCode`, pour éviter l'ambiguïté (CS0104) avec un futur type NetCord.

Exemple d'usage (pseudo-test) :

```csharp
using var client = discord.CreateGatewayClient(
    new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.MessageContent });
client.MessageCreate += async message =>
{
    if (message.Content == "!ping")
        await client.Rest.SendMessageAsync(message.ChannelId, new MessageProperties { Content = "pong" });
};
await client.StartAsync();
await discord.Gateway.WaitForReadyAsync(client);

general.Message("!ping", alice);                 // seed: a committed fact, no REST request
await discord.Gateway.FlushAsync();              // dispatched, handler run, its reply dispatched too
discord.Recorded.ShouldHaveRequestedOnce($"POST /channels/{general.Id}/messages");

discord.Gateway.Disconnect(DiscordGatewayCloseCode.UnknownError);   // NetCord reconnects and resumes
await discord.Gateway.FlushAsync();
```

## Conséquences

- Un test Gateway s'écrit sans délai ni sondage ; vérifier qu'un event **n'arrive pas** coûte le même
  prix. Le prix : la Gateway ne suit pas l'horloge virtuelle (pas d'expiration de session, pas de
  4009 automatique), et le heartbeat réel de NetCord ne se prouve qu'avec un intervalle court.
- La garantie « handler terminé » repose sur le comportement synchrone de NetCord @ `670c3a8` et sur
  l'invariant du pipeline REST ; si NetCord sérialise un jour ses handlers autrement, les tests de
  M3-01 échouent et la barrière est à revoir (`PAR-SEAM-*`).
- Une session détachée garde ses dispatchs jusqu'à la fin du fake (mémoire proportionnelle au test).
  Le cache de membres d'un client reste presque vide sans `GUILD_PRESENCES`, comme en production. Le
  cœur ne gagne aucune dépendance ; rien n'utilise la réflexion.
- **Écarts de NetCord relevés** : NetCord ignore l'op 1 du serveur, ne détecte pas l'absence d'op
  11, n'applique pas de jitter au premier heartbeat, n'utilise pas `resume_gateway_url` et ne lit
  pas le `d` de l'op 9.
- **Passages rendus caducs.** Cette ADR fait foi sur `architecture.md`, les ADR 0003, 0004 (dont
  les amendements 04B à 05C : retrait du bot et pin par le seed, `M1-ADR-04F`), 0007 § 4 et 0008
  (`CreateGatewayClient()` sans paramètre), `vision.md`, les skills et `AGENTS.md`
  (`PAR-SEAM-02`) ; M3-07 retire `REQUEST_SOUNDBOARD_SOUNDS`, absent de NetCord.
- **Tâches à créer** : `M3-01B`, `M3-11`, `M3-04B`, `M3-ADR-08B` (amendement de l'ADR 0008), `M1-ADR-04F`,
  `PAR-GW-02` ; M6-02 y ajoute le débit Gateway opt-in. Détail et découpage :
  [`docs/technical/gateway.md`](../technical/gateway.md).
- **Parité.** Aucune ligne promue ni exclue. Prépare dans `docs/parity/gateway.md` les lignes de
  sémantique (`intents-filter`, `message-content`, `privileged-4014`, `shard-routing`,
  `resume-replay`, `ready-guild-create`), opcodes, close codes (« le fake ne parle que la v10 » sur
  `4012`, « par commande seulement » sur `4000`, `4008`, `4009`), `heartbeat-timeout` à reformuler
  (versant client ➖) et `send-rate-limit` (M6-02) ; dans `rest.md`, `GET /gateway` et
  `GET /gateway/bot`. `4001` à `4007`, `RESUME`, `RESUMED` et `INVALID_SESSION` restent 🟡 « à
  confirmer » (point à consigner dans `docs/user-review.md`).

---

## Amendement 09C — Protocole de session observé, écarts de M3-01, départ du bot

- **Statut** : Accepté
- **Date** : 2026-12-11
- **Auteur** : agent `architect`
- **Tâche** : M3-01C, M3-ADR-09C (suites : PAR-GW-06, MP-UR039B)

> « § N » désigne une section de l'ADR. La lettre suit la tâche : il n'y a pas d'amendement 09B.

### Contexte

M3-01 s'est écarté du texte sur six points, validés par l'utilisateur le 2026-12-06 : quatre par
UR-050 (barrière, envoi après close, panne de pompe, verrou unique), deux en session avec eux (4012
retenu, `TotalShardCount` à 1 ; roadmap, M3-01C). La sonde du même jour a démenti plusieurs
hypothèses des § 1 à § 3 (UR-039), et l'utilisateur a décidé d'accepter la v9 (UR-073). M3-03B a
suivi les docs et NetCord là où le § 5 disait autre chose ou se taisait (UR-025, UR-092). L'observé
tranche ce que les docs laissent ouvert (UR-061). Constats, statuts et consignes :
[`docs/technical/gateway.md`](../technical/gateway.md).

### Décision

Ce qui suit **remplace** les passages correspondants de la section citée ; le reste de l'ADR est
inchangé, et aucune signature publique ne change.

1. **§ 1, version.** `v` absent, `9` ou `10` est accepté ; `READY.v` rend la version demandée (10
   par défaut), les payloads restant ceux de la v10. Toute autre valeur : **pas de `HELLO`**, et le
   close 4012 est **retenu jusqu'au premier message du client**, que le fake ignore (NetCord envoie
   `IDENTIFY` dès l'ouverture : un close remis plus tôt ferait échouer `StartAsync`). L'« écart
   assumé » sur la v9 disparaît.
2. **§ 1, envoi après un close.** Un message du client est ignoré sans exception tant que le client
   n'a pas libéré la connexion (`CloseAsync`, `Abort`, `Dispose`), **même une fois le close remis**,
   comme un `ClientWebSocket` qui a reçu un close. `SendAsync` ne lève qu'ensuite.
3. **§ 2, ordre des refus d'`IDENTIFY`** : `shard` (4010), jeton (4004), `intents` (4013), intent
   privilégié (4014), 2 500 guildes (4011). Le shard passe **avant** le jeton ; un `shard` présent
   et mal formé ferme en **4010**, non en 4001.
4. **§ 2, `token` qui n'est pas une chaîne** : op 9 `d: false`, la connexion reste ouverte.
5. **§ 2, `RESUME` d'une session liée à une autre connexion** : la session est **transférée** à la
   connexion qui la demande, qui reçoit le rejeu puis `RESUMED`. L'ancienne reste ouverte, sans
   session ni dispatch, et ne retient pas la barrière. Le motif du refus initial tombe : Discord ne
   ferme pas l'ancienne connexion, personne ne se dispute donc la session.
6. **§ 2, `seq` n'est pas contrôlé** : un `seq` supérieur au dernier `s` ne rejoue rien, puis
   `RESUMED`.
7. **§ 2, `RESUME` de sa propre session sur la connexion liée** : rejeu puis `RESUMED`. 4005 reste
   la réponse à un second `IDENTIFY`.
8. **§ 3. 4005 termine la session**, par le protocole comme par `Disconnect`.
9. **§ 3. 4007 n'est plus produit par le protocole** : par commande seulement, comme 4000, 4008 et
   4009.
10. **§ 5, un seul verrou Gateway**, files sortantes des connexions comprises ; seul le journal des
    frames (§ 10) garde un verrou feuille. Écarté : un verrou par file, qui ne protégeait rien que
    le verrou Gateway ne tienne déjà.
11. **§ 7, barrière.** Une condition de plus : une connexion dont le close est remis, mais que le
    client n'a pas libérée, est occupée. Sans elle, `FlushAsync` rendrait la main entre le close et
    la reconnexion de NetCord.
12. **§ 5, panne de pompe.** Une exception pendant le traitement d'un fait arrête la pompe pour de
    bon : les barrières en attente échouent et chaque barrière suivante relance
    `InvalidOperationException` avec la cause. Écarté : sauter le fait (les suivants seraient
    traduits sur une adhésion fausse, et le test passerait à tort).
13. **§ 5, départ du bot** (départ REST ou retrait par le seed) : `GUILD_DELETE` avec le seul `id`,
    **puis le `GUILD_MEMBER_REMOVE` du bot**, comme l'écrivent les docs de « Leave Guild », chacun
    sous son intent. « Plus aucun dispatch de cette guilde » vaut après ces deux-là.
14. **§ 5, `GUILD_UPDATE`** : l'objet guilde de la route REST, **plus `guild_id`**. Les docs ne
    listent pas ce champ, mais NetCord le lit pour retrouver la guilde et perd l'event sans lui :
    l'omettre rendrait `GuildUpdate` intestable. Écarté : s'en tenir aux docs, tant qu'aucune
    observation ne dit que Discord omet le champ.
15. **§ 9, client shardé.** Sans `TotalShardCount` ni `ShardRange`, le fake fixe
    **`TotalShardCount` à 1** : NetCord n'appelle pas `GET /gateway/bot`. Même résultat que par la
    route (un shard), sans requête que le test n'a pas faite dans `discord.Recorded` ; vaut aussi
    une fois la route livrée (M3-06).

### Conséquences

- **Limite du transfert (5).** Après lui, les deux clients nomment la même session :
  `WaitForReadyAsync` et une commande ciblée suivent la session, donc la connexion qui l'a reprise.
- **Hypothèses restantes** (ordre jeton / intents, étendue du 4010 et de l'op 9 du point 4,
  points 13 et 14) : suivies dans `gateway.md` et les points UR-039, UR-025 et UR-092. Une
  observation qui en dément une donne un nouvel amendement.
- **Passage caduc** : l'amendement 04D § 4 de l'[ADR 0004](0004-fake-discord-public-api.md) sur
  `members` ; le § 5 fait foi (le bot seul sans `GUILD_PRESENCES`). Les autres écarts de M3-02
  (projection portée par `GuildCreated`, mise en forme par session) ne changent aucune décision.
- **Parité** : aucun statut ne change ici. PAR-GW-06 aligne le code et les lignes `op 2`, `op 6`,
  `op 9`, `RESUMED`, `4001`, `4004`, `4005`, `4007` (« par commande seulement »), `4010`, `4012`
  (plus d'écart assumé) et `4013`, selon les consignes de `gateway.md` ; les points 13 et 14 sont
  livrés (M3-03B). `RESUME` livré dès M3-01 est un choix de découpage, sans décision.

---

## Amendement 09D — L'exception d'un handler d'interaction signalée au test

- **Statut** : Proposé
- **Date** : 2026-12-22
- **Tâche** : M3-ADR-08C (l'ID suit M3-08, non l'ADR 0008 ; implémentation : M3-08C)

### Contexte

Le § 11 fait rendre à `DispatchAsync` la photographie une fois la Gateway au repos. Or NetCord attrape
toute exception d'un handler et l'écrit dans le journal du client : le test reçoit un résultat sans
réponse, sans raison, alors qu'`ExecuteAsync` et le harnais Services relancent. L'utilisateur demande
que le fake la signale (UR-130). Seam vérifié (`netcord` @ `92e737c`, `NetCord/Gateway/WebSocketClient.cs`,
`NetCord/Logging/`) : la seule sortie publique est `GatewayClientConfiguration.Logger` (`IGatewayLogger`),
qui reçoit le niveau `Error` et l'exception, mais pas l'interaction ; ce que ce journal lève est avalé.

### Options

*Forme* : **F1** `DispatchAsync` relance ; **F2** `InteractionResult` porte les exceptions (un résultat
sans réponse et une liste que le test ne lit pas : l'échec muet d'aujourd'hui) ; **F3** les deux.
*Attribution* : **A1** toute erreur journalisée pendant l'attente (accuse l'interaction de la faute d'un
autre handler, et deux dispatchs concurrents l'un de l'autre) ; **A2** la frame que le client traite
(exact avant la première suspension du handler seulement) ; **A3** le flot d'exécution : le fake marque
le flot dans lequel NetCord lit chaque frame, dont héritent le handler et la journalisation de son
échec, même tardive.

### Décision

**F1 et A3.** « § N » : section de l'ADR.

1. **Journal du client (§ 9).** La ligne « `Logger` » du tableau change : le client reçoit un journal du
   fake, qui transmet **chaque** appel tel quel à celui de l'appelant (s'il y en a un), puis observe. Ni
   la configuration ni le journal de l'appelant ne sont modifiés ; le journal REST du client reste
   celui que NetCord aurait choisi. Un journal par shard pour un client shardé. *Rejeté* : exiger un
   journal du test ; lire le texte ou l'état du message de NetCord.
2. **Ce qui est signalé.** Toute exception que le client journalise au niveau `Error` dans le flot de
   traitement de l'`INTERACTION_CREATE` d'une interaction de voie Gateway : celle d'un handler
   `InteractionCreate`, ou celle de NetCord s'il ne peut pas lire l'event. Elle est gardée **avec
   l'interaction**, comme ses refus (amendement 07B de l'[ADR 0007](0007-interaction-model.md), § 5) :
   une observation, sans fait ni dispatch. Rien d'autre n'est retenu : handler d'un autre event, autre
   interaction, dispatch brut de `Gateway.Dispatch` (§ 8), exception que NetCord ne journalise pas
   (travail lancé sans être attendu).
3. **`DispatchAsync` (§ 11).** Au repos, si l'interaction a une exception, elle est **relancée telle
   quelle**, pile conservée, comme par `ExecuteAsync` et par le harnais (ADR 0008, § 4) ; s'il y en a
   plusieurs (plusieurs handlers, clients ou shards), une `AggregateException`, dans l'ordre des
   sessions puis d'arrivée. Sinon, la photographie. Ce que le bot a envoyé avant de lever **reste** dans
   l'état et le journal REST, et `GetResult(id)` le lit ; le résultat, lui, n'est pas rendu. Un échec de
   la barrière (annulation, Gateway qui ne se stabilise pas) garde son exception du § 11.
4. **Exception tardive.** Un handler suspendu lève après le retour de `DispatchAsync` : l'exception
   réveille les attentes de **cette** interaction, et `discord.Interactions.WaitForAsync(id, …)` la
   relance (règles du point 3) **avant** d'évaluer sa condition, même appelée après coup. `GetResult`
   reste une lecture pure. Sans attente, rien n'interrompt le test : ni `FlushAsync`, ni l'appel d'une
   autre interaction, ni `DisposeAsync` ne la relancent. *Rejeté* : ces trois-là (accuser un autre
   appel ; masquer l'exception du test à la fermeture).
5. **Harnais Services (amendement 08B de l'ADR 0008).** Inchangé : son handler ne laisse sortir aucune
   exception, et `bot.ExecuteAsync` relance déjà celle du module, une seule fois. L'exception du handler
   d'un **autre** client du test sort désormais de `bot.ExecuteAsync`, par le `DispatchAsync` qu'il compose.
6. **Autres events : non.** `FlushAsync` ne signale pas l'exception d'un handler de `MESSAGE_CREATE` ni
   d'aucun autre event : une barrière sans sujet n'a pas d'appel à qui l'attribuer. À décider à part.

Aucune signature ne change ; le contrat de deux méthodes, si :

```csharp
// InteractionRequest
/// <exception cref="Exception">A handler of a connected client threw while handling this interaction: its exception is
/// rethrown unchanged (an <see cref="AggregateException"/> when several did). The interaction and what the bot sent remain.</exception>
public Task<InteractionResult> DispatchAsync(CancellationToken cancellationToken = default);
// FakeDiscordInteractions.WaitForAsync: the same exception, as soon as a handler of that interaction has thrown.

client.InteractionCreate += async interaction =>                // pseudo-test
{
    await interaction.SendResponseAsync(InteractionCallback.DeferredMessage());
    throw new InvalidOperationException("boom");
};
var request = discord.Interactions.SlashCommand("ping", alice, general.Id);
var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => request.DispatchAsync(ct));
Assert.Equal("boom", thrown.Message);                           // the deferred response stays in the state and in discord.Recorded
```

### Conséquences

- Un test dont le handler levait en silence échoue désormais à `DispatchAsync` : voulu. Limites : le
  résultat d'un dispatch qui lève n'est pas rendu, et seul le handler en connaît l'ID ; une exception
  tardive que personne n'attend ne va qu'au journal de l'appelant.
- L'attribution tient à ce que NetCord (@ `92e737c`) appelle ses handlers et journalise leur échec dans
  le flot qui a lu la frame : un test de garde le prouve, comme pour la barrière (`PAR-SEAM-*`). Un
  client du host suivra le § 9 ainsi amendé (M5-ADR-10).
- Parité : note de `harness:gateway-dispatch`, aucune ligne promue. Tâches : M3-08C (gateway-implementer,
  puis interactions-implementer), guides 01 et 03 (docs-writer). Consignes :
  [`interactions.md`](../technical/interactions.md), « À implémenter (M3-08C) ». Point utilisateur : la forme.
