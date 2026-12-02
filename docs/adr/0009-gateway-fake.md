# 0009 — Gateway fake : connexion en mémoire, sessions, barrières et commandes de test

- **Statut** : Acceptée
- **Date** : 2026-12-02
- **Auteur** : agent `architect`
- **Tâches liées** : M3-ADR-09, M3-01 à M3-10, M2-12, M2-10, M5-01, M6-02, PAR-SEAM-02, PAR-GW-01 ;
  à créer : M3-01B, M3-11, M3-04B, M3-ADR-08B, M1-ADR-04F, PAR-GW-02

## Contexte

Le bot reçoit ses events par un `GatewayClient` : il faut que ce vrai client se connecte au
fake, reçoive `READY` puis les dispatchs que l'état produit, survive à une coupure, et que le
test sache **quand** le bot a fini de réagir, sans délai réel. L'[ADR 0003](0003-state-model-and-concurrency.md)
a posé la file ordonnée de `StateChange` et renvoyé ici la barrière d'initialisation, la
rétention par session et les barrières de livraison. L'[ADR 0008](0008-services-harness.md) a
livré `CreateGatewayClient()` sans paramètre, dont le WebSocket refuse de se connecter (M2-12).

Seams **publics** vérifiés dans `netcord`, `main` @ `670c3a8` (paquet `1.0.0-beta.30`, aucun
seam modifié depuis `bb5f4e1`, cf. `docs/parity/sources.md`). Chemins sous `NetCord/Gateway/` :

- **Transport.** `IWebSocketConnectionProvider.CreateConnection()` rend une
  `IWebSocketConnection : IDisposable` : `OpenAsync(Uri, CancellationToken)`,
  `SendAsync(ReadOnlyMemory<byte>, WebSocketMessageType, WebSocketMessageFlags, CancellationToken)`,
  `ReceiveAsync(Memory<byte>, CancellationToken)` → `WebSocketConnectionReceiveResult(count, messageType, endOfMessage)`,
  `CloseAsync(int, string?, CancellationToken)`, `Abort()`, `CloseStatus`, `CloseStatusDescription`
  (`WebSockets/IWebSocketConnection*.cs`). NetCord crée **une connexion par tentative** : au
  démarrage et à chaque reconnexion (`WebSocketClient.cs:427`).
- **URI.** `wss://{Hostname}/?v={N}&encoding=json&compress={compression.Name}`, fixée à la
  construction (`GatewayClient.cs:874`) ; `Name` vaut `uncompressed`, `zlib-stream` ou
  `zstd-stream` (`Compression/*.cs`). NetCord lit `resume_gateway_url` mais ne s'en sert pas : il
  se reconnecte toujours à cette URI.
- **Lecture.** Une boucle par connexion : `ReceiveAsync(writer.GetMemory())` dans un tampon
  initial de 8 192 octets, message complet à `EndOfMessage`, fin sur un message `Close`
  (`WebSocketClient.cs:186,519-550`). Chaque message part dans `HandleMessageReceived`, qui est
  `async void` (l. 375) : NetCord **n'attend pas** la fin du traitement avant de relire.
- **Handlers.** `InvokeEventAsync` appelle les handlers l'un après l'autre, de façon synchrone,
  met le cache à jour, puis attend leurs tâches (`WebSocketClient.cs:966-1032`). La boucle ne
  rappelle donc `ReceiveAsync` qu'après le retour synchrone de tous les handlers du message.
- **Démarrage.** `StartAsync` ouvre la connexion puis envoie `IDENTIFY` aussitôt, sans attendre
  `HELLO` (`GatewayClient.cs:928-932`). `READY` fixe `SessionId` et passe `Status` à `Ready`
  (l. 1115-1138). `SessionId`, `SequenceNumber`, `Shard` et `Status` sont publics.
- **Heartbeat.** `new PeriodicTimer(TimeSpan.FromMilliseconds(interval))`, sans `TimeProvider`
  ni jitter : premier battement après un intervalle **réel** entier (`WebSocketClient.cs:833-868`).
  Un op 1 reçu du serveur est ignoré (`GatewayClient.cs:1017-1019`) et l'op 11 ne sert qu'à
  mesurer la latence (l. 1051-1062) : NetCord ne détecte pas une connexion zombie.
- **Reconnexion.** `Reconnect(status)` est vrai sauf pour 4004 et 4010 à 4014 (l. 947-948).
  NetCord attend alors `Task.Delay(delay)` pour chaque délai de `IReconnectStrategy.GetDelays()`
  (`WebSocketClient.cs:783-827`) ; la stratégie par défaut est infinie (0 s, 10 s… 60 s). Il
  envoie **toujours** `RESUME` (l. 955-967) ; sur op 9 il renvoie `IDENTIFY` sur la même
  connexion, sans lire `d` (l. 1027-1043) ; sur op 7 il abandonne la connexion et reprend
  (l. 1020-1026). `ResumeAsync(sessionId, sequenceNumber)` est public (l. 941-945).
- **Débit.** Limiteur par défaut `GatewayRateLimiterProvider(120, 60_000)`, mesuré en temps réel,
  avec `Task.Delay(resetAfter)` (`GatewayClientConfiguration.cs:88`, `WebSocketClient.cs:723`).
  `NullRateLimiterProvider.Instance` et `ILatencyTimer` sont publics.
- **Sharding.** `ShardedGatewayClient(IEntityToken, ShardedGatewayClientConfiguration?)` crée ses
  shards à `StartAsync`, avec un `RestClient` partagé (`ShardedGatewayClient.cs:293-299`). Il
  appelle `GetGatewayBotAsync` si `MaxConcurrency` ou `TotalShardCount` manque (l. 271-277) et
  attend `Task.Delay(5000)` **réel** entre deux lots de `MaxConcurrency` shards (l. 341). Le
  provider WebSocket vient d'une fabrique `Func<Shard, IWebSocketConnectionProvider?>`.
- **Hosting.** `GatewayClientHostedService.StartAsync` rend la tâche de `client.StartAsync`
  (`Hosting/NetCord.Hosting/Gateway/GatewayClientHostedService.cs:25-27`).

Discord, `discord-api-docs` @ `639452b` : cycle de connexion, heartbeat et reprise
(`developers/events/gateway.mdx:75-287`) ; un close 1000 ou 1001 du client invalide la session,
tout autre la laisse reprenable (l. 242-244) ; intents privilégiés et 4014 (l. 445-473) ;
120 envois par 60 s (l. 509) ; payload envoyé de 4 096 octets au plus, sinon 4002 (l. 52) ;
`shard_id = (guild_id >> 22) % num_shards`, events sans `guild_id` sur le shard 0, 2 500 guildes
par shard (l. 609-638) ; close codes (`developers/topics/opcodes-and-status-codes.mdx:36-51`).

Dans ce dépôt : `FakeDiscordState.SubscribeGateway()` et `TakeProjection()` existent
(`State/FakeDiscordState.cs:67,97`). Le pipeline REST du fake n'a qu'un point de suspension
réel, le délai d'une interception (`Rest/RestPipeline.cs:189-205`) ; le reste se termine de
façon synchrone, comme les appels de `RestClient` autour de lui (limiteur sans attente, contenu
en mémoire).

## Options

### Option A — Serveur à boucle propre, barrière « écrit »

Chaque connexion est une paire de `Channel<byte[]>` ; une tâche serveur par connexion lit les
frames du client. `FlushAsync` rend la main quand les files sortantes sont vides. Le modèle est
celui d'un vrai serveur, mais `IDENTIFY` est traité plus tard, sur une autre tâche : au retour
de `StartAsync` rien n'est garanti, et « écrit » ne dit pas que NetCord a lu la frame, encore
moins qu'un handler a tourné. Chaque test finirait par attendre une condition.

### Option B — Serveur passif, barrière de repos observée au seam

Le fake traite chaque message du client **dans** `SendAsync`, avant de rendre la main. Une
seule pompe traduit les faits de l'état. `FlushAsync` observe le seul signal que le seam donne
sur le traitement : NetCord revient chercher la frame suivante. Aucun minuteur dans le fake.

### Option C — Attendre des conditions, délai de garde réel

Pas de barrière : `WaitForAsync(() => received.Count == 1, timeout)`, comme un test
d'intégration classique. Rien à concevoir, mais un test qui vérifie qu'un event **n'arrive
pas** doit attendre le délai entier, et la suite devient lente ou instable : c'est l'inverse de
`vision.md` (« zéro attente réelle », 0 test flaky sur 50 exécutions).

## Décision

**Option B.** Ce qui suit fixe le comportement ; les noms de types internes sont indicatifs.

### 1. Connexion en mémoire

`FakeWebSocketConnectionProvider` (interne, dans `Gateway/`) remplace
`UnavailableWebSocketConnectionProvider`. Une instance par client créé (une par shard pour un
client shardé). `CreateConnection()` lève `ObjectDisposedException` si le fake est fermé, sinon
rend une `FakeWebSocketConnection` neuve, à usage unique, numérotée dans l'ordre de création.

| Membre | Comportement du fake |
| --- | --- |
| `OpenAsync(uri)` | Se termine de façon synchrone. Lit la query (ci-dessous), puis met `HELLO` en file. Hôte et chemin sont ignorés : c'est le provider qui relie au fake, pas l'URI. |
| `SendAsync` | Rassemble les fragments jusqu'à `EndOfMessage`, puis **traite le message avant de rendre la main** : analyse, transition de session, réponses mises en file. Sur une connexion fermée : `WebSocketException`. |
| `ReceiveAsync(buffer)` | Rend la frame suivante, **fragmentée** à la taille du tampon reçu (`EndOfMessage` faux tant qu'il reste des octets) : un `GUILD_CREATE` dépasse 8 192 octets. File vide : tâche en attente, complétée sans continuation synchrone, pour qu'aucun handler NetCord ne tourne sur un thread du fake. Un seul lecteur à la fois. |
| Close du serveur | Frame `Close` mise en file **après** les frames déjà en attente ; la session est détachée ou terminée dès cet instant (§ 3). `CloseStatus` et `CloseStatusDescription` (le libellé Discord du code) sont lisibles quand la frame est rendue. Plus rien n'est écrit ensuite sur cette connexion. |
| `CloseAsync(status)` | Close à l'initiative du client. 1000 ou 1001 : la session est terminée ; autre code : elle reste reprenable (`gateway.mdx:242-244`). |
| `Abort()`, `Dispose()` | Coupure sans close : la session reste reprenable. Idempotents. |

- **Fermeture en cours.** Entre la mise en file du close et sa remise par `ReceiveAsync`, la
  connexion n'est pas encore fermée pour le client : un message qu'il envoie est journalisé
  (§ 10) puis **ignoré, sans exception**. Deux cas y mènent : l'`IDENTIFY` que NetCord envoie
  aussitôt après une ouverture que le fake a déjà fermée en 4012, et un envoi du bot qui croise
  un `Disconnect`. La connexion est « fermée » (`SendAsync` lève) une fois le close remis, ou
  après `CloseAsync`, `Abort` ou `Dispose` du client.
- **Lecture en attente.** Un `ReceiveAsync` en attente se termine par une exception, comme sur
  une socket coupée, dès que le client appelle `CloseAsync`, `Abort` ou `Dispose`, ou que le fake
  est fermé. Disposer un client sans `CloseAsync` ne laisse donc aucune lecture pendante.
- **Pas de reconnexion après `Dispose`, par accident de NetCord.** À `670c3a8`, NetCord ne se
  reconnecte pas dans ce cas, mais ce n'est pas un comportement voulu :
  `ConnectionState.Dispose` libère `DisconnectedTokenProvider` **avant** la connexion
  (`WebSocketClient.cs:55-60`). Quand la lecture se termine, `ReadAsync` appelle
  `TryIndicateDisconnecting` (l. 548), dont le `Cancel()` sur une source déjà libérée lève
  `ObjectDisposedException` (l. 45-53). La tâche de lecture, que personne n'observe, s'arrête
  là : `HandleDisconnected` n'est jamais appelé, donc aucune reconnexion. Un NetCord qui
  corrigerait cet ordre pourrait se reconnecter après `Dispose` : le test de garde de M3-01
  (§ 9) le signalerait.

- **Frames** : texte, JSON UTF-8 non compressé, sérialisé par `FakeDiscordJsonContext`
  ([ADR 0006](0006-wire-serialization.md)). Un message binaire, un JSON illisible ou un message
  de plus de 4 096 octets venant du client ferme en 4002.
- **Query de l'URI** :
  - `encoding` : absent ou `json`. `etf` lève `NotSupportedException` dans `OpenAsync`.
  - `compress` : absent, vide ou `uncompressed` (ce qu'écrit `UncompressedGatewayCompression`,
    valeur propre à NetCord). `zlib-stream` et `zstd-stream` lèvent `NotSupportedException` dans
    `OpenAsync`, avec un message qui nomme `UncompressedGatewayCompression` : le fake n'émet que
    du texte clair, et un client qui attend du zlib échouerait sur chaque frame puis se
    reconnecterait en boucle. L'erreur sort de `StartAsync`, là où elle se corrige. Toute autre
    valeur est ignorée.
  - `v` : absent ou `10`. Autre valeur : la connexion s'ouvre puis est fermée en 4012. Le fake ne
    parle que la v10, alors que Discord accepte encore la v9 : écart assumé.
- **Plusieurs connexions.** Elles sont indépendantes. Une session est attachée à une connexion
  au plus, une connexion porte une session au plus. Plusieurs sessions vivent en même temps :
  deux clients, plusieurs shards, ou deux sessions du même shard, comme Discord le permet
  (`gateway.mdx:638`). Chacune reçoit ses dispatchs, filtrés par ses propres intents et son shard.

**Rejeté :** compresser côté fake (zstd demande une bibliothèque native ; zlib seul laisserait
le défaut de NetCord, zstd, en échec) ; ignorer `compress=zlib-stream` (boucle de reconnexion
muette).

### 2. Sessions : états, séquence, reprise

```
connexion :  Ouverte ──IDENTIFY ou RESUME acceptés──► Liée ──► Fermée
             (HELLO en file)        ▲                  │ op 9 : retour à « Ouverte »
session   :  Prête ◄──RESUME── Détachée ──► Terminée
             (dispatchs livrés) (dispatchs mis en réserve)
```

`Hello`, `Ready`, `Resuming` et `Closed` de `architecture.md` sont « Ouverte », « Prête »,
« Détachée » et « Terminée ». `Identified` n'a pas d'existence propre : `IDENTIFY` accepté crée
la session **et** met `READY` en file dans la même étape.

**IDENTIFY**, sur une connexion ouverte. Contrôles dans cet ordre, le premier qui échoue ferme
la connexion :

1. `token` différent du jeton du bot (préfixe `Bot ` toléré) : 4004.
2. `shard` présent mais `num_shards < 1` ou `shard_id` hors de `[0, num_shards[` : 4010. Absent,
   il vaut `[0, 1]`.
3. `intents` absent, ou bits inconnus des docs épinglées : 4013.
4. Intent privilégié absent de `FakeDiscordOptions.PrivilegedIntents` : 4014.
5. Plus de 2 500 guildes du bot sur ce shard : 4011.
6. Sinon la session est créée (§ 5, barrière d'initialisation), `READY` part avec `s = 1`,
   suivi des `GUILD_CREATE` (M3-02).

`READY` porte `v: 10`, l'utilisateur bot, `guilds` (amendement 04B de l'ADR 0004, filtré par
shard), `session_id`, `resume_gateway_url`, `shard` s'il a été envoyé, `application` (`id`,
`flags`). `properties`, `compress`, `large_threshold` et `presence` sont lus sans effet en M3-01.
`READY.guilds` ne dépend d'**aucun** intent ; les `GUILD_CREATE` qui suivent, eux, exigent
`GUILDS`, comme tout `GUILD_CREATE` (`gateway.mdx:313-314`).

- **`session_id`** : 32 caractères hexadécimaux, le numéro d'ordre de la session **dans ce
  fake**. Sans hasard, sans horloge et sans état partagé entre fakes : même test, mêmes
  identifiants, quel que soit l'ordre d'exécution des tests. Deux fakes produisent donc les
  mêmes `session_id` ; un client se rattache à son fake par un autre moyen (§ 7).
- **`resume_gateway_url`** : `wss://{Hostname}`, l'hôte sentinelle. NetCord l'ignore ; un client
  qui le suivrait arriverait au même provider.
- **Séquence** : `s` appartient à la session, part de 1 et croît de 1 par dispatch, `RESUMED`
  compris. Les autres opcodes ont `s` et `t` nuls.
- **Rétention** : la session garde **tous** ses dispatchs sérialisés depuis `READY`, y compris
  ceux produits pendant qu'elle est détachée, jusqu'à sa fin. Rien n'est oublié sur
  acquittement, et **aucune expiration par le temps** (§ 4) : un `RESUME` valide trouve toujours
  son historique, quel que soit son `seq`.

**RESUME**, sur une connexion ouverte :

| Cas | Réponse |
| --- | --- |
| Session inconnue ou terminée, ou jeton différent | op 9, `d: false` ; la connexion reste ouverte et attend un `IDENTIFY` |
| Session encore liée à une connexion ouverte | op 9, `d: false` ; la session reste où elle est |
| `seq` supérieur au dernier `s` de la session | close 4007, session terminée |
| Sinon | dispatchs de `s > seq` rejoués dans l'ordre, avec leur `s` d'origine, puis `RESUMED` (`s` suivant) ; session prête |

Le deuxième cas ne se produit que si un test reprend, depuis un second client, la session d'un
client encore connecté : NetCord quitte toujours sa connexion avant de reprendre. Transférer la
session couperait le premier client, qui la reprendrait à son tour, et les deux se la
disputeraient sans fin, la reconnexion étant immédiate (§ 4). Ce que fait Discord n'est pas
documenté (hypothèse, en fin de document).

**Autres messages du client :**

- `HEARTBEAT` (op 1), à tout moment : op 11 aussitôt. Son `d` n'a pas d'effet.
- Avant `IDENTIFY`, tout opcode d'envoi documenté autre que 1, 2 et 6 ferme en 4003 : 3, 4 et
  8, mais aussi 31 et 43. Après `IDENTIFY` : 3, 4 et 8 sont acceptés, avec l'effet de M3-07 ;
  31 et 43, que NetCord n'envoie pas et que le fake n'implémente pas, sont ignorés sans fermeture.
- Second `IDENTIFY` sur une connexion liée : 4005. Après un op 9, la connexion est de nouveau
  « ouverte » : l'`IDENTIFY` que NetCord y renvoie est accepté.
- Opcode absent des docs, ou réservé au serveur (0, 7, 9, 10, 11) : 4001, avant comme après
  `IDENTIFY`.
- **Une session vivante par client et par shard** : un `IDENTIFY` accepté termine la session
  détachée que le même provider avait laissée pour le même shard. Sans cela, chaque
  ré-identification laisserait une session qui met en réserve tous les faits jusqu'à la fin du test.

### 3. Close codes

| Code | Le fake le produit seul quand… | Session ensuite |
| --- | --- | --- |
| 4000 Unknown error | jamais (commande) | reprenable |
| 4001 Unknown opcode | opcode inconnu ou réservé au serveur ; `d` d'une forme invalide pour l'opcode | reprenable |
| 4002 Decode error | message binaire, JSON illisible, plus de 4 096 octets | reprenable |
| 4003 Not authenticated | op 3, 4, 8, 31 ou 43 avant `IDENTIFY` | aucune |
| 4004 Authentication failed | jeton d'`IDENTIFY` incorrect | aucune |
| 4005 Already authenticated | second `IDENTIFY` | reprenable |
| 4007 Invalid `seq` | `RESUME` avec un `seq` jamais émis | terminée |
| 4008 Rate limited | jamais en M3 (commande ; automatique en M6-02, opt-in) | reprenable |
| 4009 Session timed out | jamais (commande) | terminée |
| 4010 Invalid shard | `shard` invalide | aucune |
| 4011 Sharding required | plus de 2 500 guildes sur le shard | aucune |
| 4012 Invalid API version | `v` différent de 10 | aucune |
| 4013 Invalid intent(s) | `intents` absent ou bits inconnus | aucune |
| 4014 Disallowed intent(s) | intent privilégié non activé | aucune |

Une commande `Disconnect(code)` suit la colonne « Session ensuite » ; pour 4004 et 4010 à 4014
la session est terminée. Tout autre code (1001, 1006…) la laisse reprenable.

Côté NetCord : il se reconnecte sauf pour 4004 et 4010 à 4014, puis envoie `RESUME`. Si la
session est terminée, le fake répond op 9 et NetCord s'identifie de nouveau : le test observe
`Disconnect`, puis `Resume` ou un second `Ready`. Les lignes non documentées (ordre des
contrôles d'`IDENTIFY`, jeton faux dans `RESUME`, sort de la session après 4005) sont des
hypothèses, listées en fin de document.

### 4. Le temps

NetCord programme plusieurs attentes en **temps réel**, que l'horloge du fake ne voit pas. La
règle : le fake ne crée **aucun minuteur** dans la Gateway, et neutralise celles de NetCord par
ses seams publics.

| Attente de NetCord | Ce que fait le fake |
| --- | --- |
| Heartbeat : `PeriodicTimer` réel | `HELLO.heartbeat_interval` vaut 45 000 ms par défaut, la valeur de l'exemple des docs (`gateway-events.mdx:459`) : dans un test, NetCord n'envoie aucun heartbeat. Réglable par `FakeDiscordOptions.GatewayHeartbeatInterval`. |
| Reconnexion : `Task.Delay(delay)` | `ReconnectStrategy` du fake : **une** tentative, sans délai. `Task.Delay(TimeSpan.Zero)` est déjà terminé. Finie, pour ne pas boucler à vide si la connexion est refusée (fake fermé). |
| Débit : limiteur 120 / 60 s mesuré en temps réel | `NullRateLimiterProvider.Instance`. |
| Latence : `Stopwatch` | `ILatencyTimer` lu sur le `TimeProvider` du fake : `Latency` vaut zéro avec l'horloge figée. |
| Shards : `Task.Delay(5000)` entre deux lots | Un seul lot (§ 9). |

- **Qui fait avancer le temps ?** Le test, par le `TimeProvider` qu'il injecte (ADR 0003). Avancer
  l'horloge n'a **aucun effet sur la Gateway** : pas de heartbeat, pas de session expirée.
- **Pas de chien de garde serveur.** Le fake ne ferme jamais en 4009 de lui-même. Son horloge
  est virtuelle et le minuteur de NetCord est réel : un test qui avance de 15 minutes pour faire
  expirer un jeton d'interaction couperait toutes ses connexions. Une session qui expire se
  simule par `Disconnect(DiscordGatewayCloseCode.SessionTimedOut)`.
- **Heartbeat réel, sur demande.** Prouver l'échange op 1 / op 11 avec le vrai client demande que
  NetCord batte : le test règle `GatewayHeartbeatInterval` à quelques millisecondes et attend un
  signal, sans dormir. `LatencyUpdate` se déclenche déjà à `READY` et à `RESUMED`
  (`GatewayClient.cs:1121,1145`) : le test s'y abonne **après** `WaitForReadyAsync`, pour ne
  compter que l'acquittement d'un heartbeat. C'est la seule entrée du temps réel, et le minuteur
  est celui de NetCord. Le fake, lui, répond toujours aussitôt.
- **Connexion zombie : non simulée.** Ne plus acquitter les heartbeats ne changerait rien :
  NetCord @ `670c3a8` ne surveille pas les op 11 et ignore l'op 1 du serveur.
- **Débit serveur** (120 envois par 60 s ⇒ 4008, concurrence d'`IDENTIFY` ⇒ op 9) : non appliqué
  en M3. `vision.md` range le throttling dans l'optionnel ; il rejoint M6-02, sur le `TimeProvider`.

**Rejeté :** un intervalle de heartbeat court par défaut (trafic de fond non reproductible dans
le journal des frames) ; un chien de garde sur l'horloge virtuelle (ci-dessus) ; la stratégie de
reconnexion par défaut de NetCord (10 s réelles dès la deuxième tentative).

### 5. Des faits aux dispatchs

**Abonnement.** À la première session, la Gateway s'abonne (`SubscribeGateway`) ; elle le reste
jusqu'à la fermeture du fake. Sans session, les faits lus sont jetés : rien ne s'accumule.

**Un verrou Gateway, et une pompe.** Sessions, connexions, curseur et adhésions sont protégés
par un verrou propre au serveur Gateway. Ordre d'acquisition : verrou Gateway, **puis** verrou
de l'état (pour une projection) ; jamais l'inverse, et l'état n'appelle pas la Gateway sous son
verrou (il écrit dans le canal, ADR 0003). Sous le verrou Gateway : ni `await`, ni I/O, ni
handler ; mettre une frame en file ne bloque pas. Les files des connexions et le journal des
frames (§ 10) ont chacun un verrou feuille, pris en dernier et sous lequel rien d'autre n'est
pris. Toute tâche que le fake complète pour un autre (lecture en attente de NetCord, barrière
du test) l'est sans continuation synchrone : ni le code de NetCord ni celui du test ne tourne
sous le verrou Gateway.

« Pomper » veut dire : sous le verrou Gateway, lire les faits disponibles dans l'ordre et les
traiter un par un. Trois appelants, jamais deux à la fois :

- la tâche de fond du serveur, réveillée par le canal ;
- le traitement d'un `IDENTIFY` ou d'un `RESUME`, **avant** de créer ou de rattacher la session ;
- une commande de test (§ 8), **avant** d'agir.

Les deux derniers donnent l'ordre attendu sans file supplémentaire : ce que le test a committé
avant d'appeler une commande est traduit avant elle.

**Barrière d'initialisation.** Sous le verrou Gateway, `IDENTIFY` pompe, prend
`TakeProjection()` (projection et numéro `B` du dernier changement, sous le verrou de l'état),
enregistre la session avec la borne `B`, puis met en file `READY` et les `GUILD_CREATE`. La pompe
ignore pour cette session tout fait de numéro `≤ B`, déjà dans la projection, et lui traduit les
suivants. Aucun fait n'est perdu ni rendu deux fois.

**Traitement d'un fait**, dans cet ordre :

1. **Adhésion.** La pompe tient elle-même l'ensemble des guildes du bot. Pour chaque fait, elle
   note si le bot était membre de la guilde **avant**, applique le fait à l'ensemble
   (`GuildCreated` avec le bot, `BotJoinedGuild`, `MemberRemoved` du bot), puis note s'il l'est
   **après**. Elle ne relit jamais l'état : le filtre vaut à l'instant du fait, pas à celui de
   la traduction.
2. **Traduction.** Fonction pure du fait vers zéro, un ou plusieurs dispatchs (nom, guilde ou
   aucune, payload), dans `Gateway/Dispatch/<Domaine>Dispatches.cs`. Un fait sans event Discord
   ne produit rien.
3. **Par session**, prête ou détachée : adhésion, puis shard (§ 6), puis intents (table
   `EventIntents`, M3-04), puis mise en forme propre à la session (champs vidés sans
   `MESSAGE_CONTENT`), numérotation `s`, sérialisation, mise en réserve, et écriture sur la
   connexion si la session est prête.

- **Règle d'adhésion.** Un dispatch de guilde passe si le bot en est membre **avant ou après**
  le fait. Pour un fait ordinaire les deux instants se valent. Pour une arrivée, le bot n'est
  membre qu'après : le `GUILD_CREATE` passe. Pour un départ, il ne l'est qu'avant : le
  `GUILD_DELETE` passe, alors qu'un filtre lu après la mise à jour le jetterait. Ces deux
  dispatchs restent soumis au shard et à l'intent `GUILDS`. Le fait suivant de la guilde quittée
  ne passe plus.
- **L'ensemble des adhésions** est initialisé à l'abonnement, depuis la projection qui
  l'accompagne (`ChangeSubscription.Initial`), puis tenu à jour par **tous** les faits lus, même
  sans session et même pour les faits qu'une session ignore parce qu'ils précèdent sa borne. Y
  appliquer un fait est idempotent : ajouter une guilde déjà présente ou en retirer une absente
  ne change rien.
- **Ordre.** Pour une session, l'ordre des `s` est l'ordre des commits ; les dispatchs d'un même
  fait sortent dans l'ordre fixé par son traducteur. Aucun ordre n'est promis entre deux sessions.
- **Le bot rejoint une guilde.** Nouveau fait `BotJoinedGuild(Number, GuildProjection)`, émis dans
  le commit de l'adhésion, juste après `MemberAdded` : il porte la guilde complète telle qu'elle
  est à cet instant, et se traduit en `GUILD_CREATE`. Le `MemberAdded` du bot ne produit pas de
  `GUILD_MEMBER_ADD` (hypothèse, UR-002).
- **Une guilde naît avec le bot.** `GuildCreated` se traduit lui aussi en `GUILD_CREATE`, sans
  projection : le fait porte déjà tout ce que la guilde contient à sa naissance, son rôle
  `@everyone`, l'adhésion du bot et celle du propriétaire (amendement 04D de l'ADR 0004, § 2).
- **`GuildProjection`** est la forme unique d'une guilde complète : celle des `GUILD_CREATE`
  initiaux, de l'arrivée du bot et de M2-10. Elle porte le propriétaire stocké par l'amendement
  04D : `owner_id` est ce propriétaire, et `member_count` compte tous les membres, propriétaire
  et bot compris.
- **`members` de `GUILD_CREATE`** suit les docs (`gateway-events.mdx:188`) : sans l'intent
  `GUILD_PRESENCES`, la liste ne contient que le bot (et les membres en vocal, quand ils
  existeront) ; avec lui, tous les membres jusqu'à `large_threshold`. « Cache rempli » veut donc
  dire guilde, salons et rôles, pas tous les membres : c'est ce que voit un bot réel. M3-02 fixe
  le cas au-delà de `large_threshold`, que les présences non modélisées empêchent de reproduire.
- **Le bot quitte une guilde ou en est retiré** : `MemberRemoved` du bot ⇒ `GUILD_DELETE` avec le
  seul `id` (hypothèse, UR-002), puis plus aucun dispatch de cette guilde.

**Retirer le bot : pas de commande Gateway.** C'est un changement d'état, dont la Gateway n'est
que le témoin : une commande qui n'enverrait que `GUILD_DELETE` laisserait le REST répondre
comme si le bot était encore membre, et la pompe continuerait de dispatcher la guilde.

- En M3, le départ par REST suffit : `DELETE /users/@me/guilds/{guild_id}` (M1-REST-10) produit
  le `MemberRemoved` du bot, donc le même `GUILD_DELETE` qu'une expulsion.
- Un cas reste hors de portée : retirer le bot (ou un autre membre) **sans requête du bot**,
  comme le ferait un modérateur, donc sans entrée dans `Recorded.Requests`. C'est un retrait de
  membre **par le seed** : tâche `M1-ADR-04F`, amendement de l'ADR 0004. Les amendements 04D et
  04E renvoyaient ce retrait à une « commande de test de la Gateway » : il n'y en a pas, la
  réponse est le seed.
- Le bot **propriétaire** ne quitte jamais sa guilde : le REST rend `50055`, et le retrait par
  le seed devra refuser de même, pour tenir l'invariant « le propriétaire est membre » de 04D.
  Un test de `GUILD_DELETE` prend une guilde dont le bot n'est pas propriétaire, ce qui est le
  défaut du seed.
- `Dispatch("GUILD_DELETE", …)` n'est **pas** un substitut, pour la raison ci-dessus.

> **Suite : amendement 04F de l'ADR 0004 (accepté, 2026-12-02).** Le retrait par le seed est
> `guild.RemoveMember(userId)` : même fait `MemberRemoved` que la route, bot compris, propriétaire
> refusé. Le pin par un tiers que 05C renvoyait ici est `channel.Pin(messageId, userId)`. Voir
> [04F](0004-fake-discord-public-api.md#amendement-04f--retrait-dun-membre-et-pin-par-un-tiers).

### 6. Sharding

- Une session sans `shard` vaut `[0, 1]`. Un dispatch de guilde va aux sessions pour lesquelles
  `(guild_id >> 22) % num_shards == shard_id`, avec le `num_shards` **de chaque session**.
- Un dispatch sans guilde ne va qu'aux sessions de `shard_id` 0 : DM, group DM
  ([ADR 0014](0014-private-channels-dm-and-group-dm.md), § 5), `USER_UPDATE`, interaction en DM.
- `READY.guilds` et les `GUILD_CREATE` initiaux sont filtrés par shard ; `READY.shard` renvoie
  ce que l'`IDENTIFY` a envoyé.
- Un `ShardedGatewayClient` ouvre une connexion et une session par shard, chacune avec son
  provider. `GET /gateway/bot` rend `shards: 1` et
  `session_start_limit` = `{ total: 1000, remaining: 1000, reset_after: 0, max_concurrency: 1 }` ;
  `GET /gateway` rend l'URL sentinelle. Les deux routes sont livrées avec M3-06.

### 7. Barrières

**`FlushAsync` attend le repos de la Gateway.** Elle rend la main quand, ensemble :

1. tous les faits committés sont traduits ;
2. chaque connexion ouverte a une file sortante vide ;
3. le client de chaque connexion ouverte est **revenu attendre** dans `ReceiveAsync` ;
4. aucune poignée de main n'est en cours : toute connexion ouverte est liée à une session ;
5. aucune reconnexion n'est due : après un close que NetCord suit d'une reconnexion, ou un op 7,
   envoyés par le fake, la connexion suivante du même provider a terminé sa poignée de main.

Les conditions sont réévaluées à chaque signal (fait traduit, frame rendue, lecteur en attente,
session créée ou rattachée) et lues ensemble sous le verrou Gateway. Aucun sondage, aucun délai.

**Ce que le test peut tenir pour acquis après `await discord.Gateway.FlushAsync()` :**

- tout ce qu'il a provoqué avant l'appel (seed, appels REST attendus, commandes) a été dispatché
  aux sessions concernées, et NetCord a mis son **cache à jour** ;
- chaque handler concerné a été **appelé** ;
- un handler qui n'attend que le fake (ses appels REST) est **terminé**, et les dispatchs nés de
  ses propres appels ont été traités à leur tour : la barrière est un point fixe.

Le troisième point tient à deux faits vérifiés au contexte : NetCord appelle les handlers de
façon synchrone avant de relire, et un appel REST au fake se termine sans suspension. Ce second
fait devient un **invariant du pipeline REST** : ni `Task.Yield`, ni `Task.Run`, ni continuation
forcée sur le pool hors du délai d'interception. M3-01 le prouve par un test : un handler de
`Ready` (seul event disponible avant M3-03) enchaîne deux appels REST, et le test affirme leur
effet juste après la barrière.

**Ce que la barrière ne voit pas :** un handler qui se suspend pour de bon. Il continue après
elle. Sont dans ce cas :

- `Task.Delay`, `Task.Run`, une I/O, la file de travail du bot ;
- le délai virtuel d'une interception (`RestEffect`) ;
- un 429 intercepté de portée `shared`, après lequel NetCord attend `retry_after` par un
  `Task.Delay` **réel** avant de réessayer (`NetCord/Rest/RestClient.cs:224,258`).

Le test attend alors son propre signal (`TaskCompletionSource`), ou
`discord.Interactions.WaitForAsync` pour une interaction ([ADR 0007](0007-interaction-model.md)).

- **Sans connexion**, `FlushAsync` rend la main dès que les faits sont lus.
- **Garde-fous, sans horloge.** Le `CancellationToken` du test ; à l'annulation, le message de
  l'`OperationCanceledException` décrit ce qui n'est pas au repos (« connexion n° 2 : 3 frames
  non lues », « reconnexion attendue après le close 4000 de la connexion n° 1 »). Et une borne :
  plus de 10 000 faits committés **pendant** un même appel lèvent `InvalidOperationException`
  (un bot qui répond à ses propres messages ne converge pas).
- **Toujours passer le jeton du test.** Sans jeton, une barrière qui ne se referme pas bloque le
  test jusqu'au délai du lanceur, sans diagnostic. Recommandation forte, à répéter dans les
  exemples, les guides (M6-01) et la skill `fake-gateway-event` (PAR-SEAM-02) :
  `FlushAsync(TestContext.Current.CancellationToken)` avec xUnit v3,
  `TestContext.CancellationTokenSource.Token` ou `TestContext.CurrentContext.CancellationToken`
  ailleurs. Les exemples de cette ADR l'omettent pour rester courts.
- **À ne pas faire :** appeler `FlushAsync` depuis un handler. NetCord attend le handler et la
  barrière attend NetCord.
- **Limite connue :** si NetCord abandonne de lui-même une connexion (frame qu'il ne sait pas
  lire), le fake voit une coupure sans savoir qu'une reconnexion suit ; la barrière peut rendre la
  main avant. Cela signale un payload faux du fake, à corriger.

**`WaitForReadyAsync(client)`** est `FlushAsync` suivie d'une vérification : `client.Status` vaut
`Ready` et `client.SessionId` désigne une session vivante de ce fake. Sinon elle lève
`InvalidOperationException`, avec les closes que le fake a envoyés depuis le dernier repos
(« 4014 Disallowed intent(s) »). Un test qui démarre un client l'appelle une fois : un `IDENTIFY`
refusé échoue là, et non trois lignes plus bas sur un event jamais reçu. Pour un
`ShardedGatewayClient`, tous ses shards doivent être prêts.

**Reconnaître un client sans registre**, en deux temps, par des membres publics de NetCord :

1. **Le fake.** Un client appartient à ce fake si `client.Token` est **l'instance** de jeton du
   fake (`ReferenceEquals`). Le fake passe cette instance à chaque client qu'il crée, et un
   `ShardedGatewayClient` la transmet à ses shards (`ShardedGatewayClient.cs:291-298`). Un client
   d'un autre fake, ou construit à la main, lève `ArgumentException` : l'erreur du test est
   signalée, même si les deux fakes ont les mêmes `session_id`.
2. **La session.** Parmi les sessions de ce fake, celle dont l'identifiant est
   `client.SessionId`, que `READY` renseigne.

Cela vaut pour un client de `CreateGatewayClient` comme pour le shard `sharded[i]`, sans table
d'instances ni réflexion. Un client créé par le host reçoit un jeton que NetCord.Hosting
construit lui-même : M5-ADR-10 décidera comment il se rattache (même instance de jeton si le
host le permet, sinon un rattachement explicite).

**Rejeté :** un délai de garde réel dans `FlushAsync`, qui lèverait `TimeoutException` (plus
confortable quand le test n'a pas de jeton d'annulation, mais c'est un minuteur réel dans
`src/`, et le jeton du test donne le même diagnostic) ; compter les requêtes REST en cours dans
la barrière (elle se bloquerait sur un délai d'interception que seul le test peut faire
avancer) ; une barrière par commande (deux façons d'attendre, et le seed n'en aurait toujours
pas).

### 8. Commandes de test

Le test agit sur le monde par l'état : `guild.Member("bob")` produit `GUILD_MEMBER_ADD`, un
message seedé produit `MESSAGE_CREATE`. `discord.Gateway` ne porte que ce que l'état ne sait pas
dire : l'état de la liaison, et un event brut.

| Commande | Effet | NetCord réagit par |
| --- | --- | --- |
| `Disconnect(closeCode, client)` | Close du serveur avec ce code (§ 3) | `Disconnect`, puis reconnexion et `RESUME`, sauf 4004 et 4010 à 4014 |
| `RequestReconnect(client)` | op 7 ; la session reste reprenable | abandon de la connexion, reconnexion, `RESUME` |
| `InvalidateSession(resumable, client)` | op 9 avec `d` ; session terminée si `resumable` est faux | `IDENTIFY` sur la même connexion, dans les deux cas |
| `Dispatch(eventName, dataJson, guildId)` | un dispatch qui ne vient pas de l'état | l'event correspondant, ou `UnknownEvent` |

- **Synchrones, sans barrière.** Comme le seed : la commande pompe, agit, rend la main. Le test
  enchaîne puis appelle `FlushAsync`, **seule** barrière. Les noms `…Async` de `architecture.md`
  sont abandonnés : ces méthodes n'attendent rien.
- **Cible.** `client` nul : toutes les sessions prêtes. Sinon la session de ce client (§ 7) ; un
  client qui n'appartient pas à ce fake lève `ArgumentException`. Sans session visée, la commande
  lève `InvalidOperationException` : c'est une erreur du test.
- **`Dispatch`** sert aux events que l'état ne modélise pas (`PRESENCE_UPDATE`,
  `VOICE_SERVER_UPDATE`…) et aux payloads inattendus. `dataJson` est le champ `d`, validé comme
  JSON, émis tel quel. Le routage suit `guildId` (shard, intents de guilde ou de DM) et la table
  d'intents par nom d'event ; un nom inconnu va à toutes les sessions. Le dispatch est numéroté,
  mis en réserve et rejoué comme les autres. Il ne modifie pas l'état et n'est pas filtré par
  l'adhésion ni par `MESSAGE_CONTENT` : le test répond de sa cohérence.
- **Rejouer des events manqués.** La recette déterministe passe par l'API publique de NetCord,
  qui laisse le test choisir l'instant de la reprise (deuxième exemple).

**Rejeté :** `discord.Gateway.GuildMemberAddAsync(…)` de `vision.md` et un `DispatchAsync` typé
par event (une seconde source d'events à côté de l'état, et un modèle par event à maintenir) ;
une commande qui retient les reconnexions (`PauseConnections`), utile seulement pour ordonner
`RESUMED` et un event concurrent, ce que la recette ci-dessus fait déjà.

### 9. Clients : fabriques et propriété

Le test passe la **configuration NetCord de son bot** ; le fake y remplace le transport. Aucun
type d'options propre au fake, et `new() { Intents = … }` suffit au cas courant.

| Propriété de la configuration | Règle |
| --- | --- |
| `WebSocketConnectionProvider`, `Compression`, `Hostname` | toujours ceux du fake |
| `RestClientConfiguration` | `Hostname`, `RequestHandler` et `RateLimitManager` du fake (neufs par client, ADR 0004) ; `DefaultRequestProperties`, `Logger` et `Version` de l'appelant sont gardés |
| `ReconnectStrategy`, `RateLimiterProvider`, `LatencyTimer` | ceux de l'appelant s'il les fournit, sinon ceux du § 4 |
| `Intents`, `Shard`, `Presence`, `LargeThreshold`, `ConnectionProperties`, `CacheProvider`, `Logger`, `Version`, `DefaultMessageProperties` | ceux de l'appelant |

- La configuration reçue n'est pas modifiée : le fake en construit une neuve par client. Les
  propriétés de transport de l'appelant sont remplacées **sans erreur** : il peut passer la
  configuration de production telle quelle.
- **Shardé.** Même règle par fabrique. `MaxConcurrency` : celui de l'appelant ; sinon
  `TotalShardCount` s'il est fixé, pour démarrer tous les shards en un lot ; sinon NetCord
  interroge `GET /gateway/bot` et obtient un shard. Un `MaxConcurrency` explicite plus petit que
  le nombre de shards coûte 5 secondes **réelles** par lot : c'est écrit dans la doc XML.
- **Propriété.** L'appelant possède le client et le dispose (`using`, pas `await using` :
  NetCord n'offre que `IDisposable`). Le client dispose son `Rest`. Disposer un client ne ferme
  ni le fake ni les autres clients ; sa session reste reprenable jusqu'à la fin du fake.
  Disposer un client connecté **sans** `CloseAsync` est permis : sa lecture en attente se termine
  (§ 1), le fake n'attend aucune reconnexion, et `FlushAsync` ne s'y bloque pas. Que NetCord ne
  se reconnecte pas tient à un accident de son code (§ 1) : le test de M3-01 est une **garde**,
  qui échouera si NetCord change ce comportement (tâche `PAR-SEAM-*`).
- **Fermeture du fake.** `DisposeAsync` arrête la pompe, se désabonne et coupe chaque connexion
  sans close, comme une panne réseau. La tentative de reconnexion de NetCord échoue par
  `ObjectDisposedException` et s'arrête là. Un `FlushAsync` en attente lève
  `ObjectDisposedException`. Le test dispose ses clients avant le fake : `await using var discord`
  en premier, les clients ensuite.
- **Suite de M2-12.** `GatewayClientFactory.CreateConfiguration` reçoit la configuration de
  l'appelant ; l'appel sans argument reste valide et garde le même câblage REST.
  `UnavailableWebSocketConnectionProvider` disparaît en M3-01.
- **Garde de dérive.** Un test (projet de tests, par réflexion) compare les propriétés publiques
  de `GatewayClientConfiguration`, `ShardedGatewayClientConfiguration` et `RestClientConfiguration`
  à la liste connue : une propriété ajoutée par NetCord échoue là, au lieu d'être perdue en
  silence par la copie.

**Rejeté :** `CreateGatewayClient(GatewayIntents intents, Shard? shard = null)` (une surcharge
par besoin : présence, cache, logger…) ; lever une erreur si l'appelant a renseigné un seam de
transport (il devrait tenir deux configurations) ; un registre des clients créés (inutile, § 7).

### 10. Journal des frames

Point d'accroche pour M3-10, sans API publique ici ; livré par M3-01B. Un journal interne, dans
`Recording/`, reçoit une entrée par frame :

- **client → fake** : à la réception du message complet dans `SendAsync`, avant son traitement ;
- **fake → client** : à l'écriture dans la file d'une connexion, close compris. Un dispatch mis
  en réserve pour une session détachée n'y entre qu'au moment où il est rejoué, marqué comme tel.

Chaque entrée porte le numéro de la connexion, le `session_id` s'il existe, le sens, l'opcode,
`t`, `s`, le payload détaché et, pour un close, le code et son libellé. Le `token` d'`IDENTIFY` et
de `RESUME` est masqué, comme les jetons de route du journal REST (ADR 0004).

Le journal a son propre verrou, feuille (§ 5). Une entrée y est ajoutée par un appelant qui
tient le verrou Gateway : l'ordre des entrées est donc celui des transitions du serveur. Une
lecture du journal ne prend que le verrou feuille et n'attend jamais la Gateway. Les messages
reçus pendant une fermeture en cours (§ 1) y figurent, bien qu'ignorés.

M3-10 décidera de l'exposition (`discord.Recorded`) et des assertions, par amendement de
l'[ADR 0012](0012-agnostic-assertions.md).

### 11. Interactions et harnais Services

- **Voie Gateway (M3-08).** `InteractionCreated` de voie Gateway se traduit en `INTERACTION_CREATE`,
  sans intent requis, routé par guilde ou sur le shard 0. La barrière de cette voie, que l'ADR 0007
  renvoyait ici, est `FlushAsync` : le terminal `DispatchAsync` de l'`InteractionRequest` committe,
  attend le repos, puis rend la photographie. Un bot qui répond après une vraie suspension se lit
  ensuite par `Interactions.WaitForAsync`. Sans session prête pour la recevoir, `DispatchAsync` lève
  `InvalidOperationException` avant tout commit.
- **Commandes texte (M3-09).** Aucune API de plus dans le cœur. Le harnais s'abonne à
  `MessageCreate` sur un client connecté ; le test seede un message, appelle `FlushAsync`, puis lit
  le résultat par ID de message. Le démarrage du client du harnais, ses intents, et l'exécution
  d'une interaction par dispatch sont un amendement de l'ADR 0008 (`M3-ADR-08B`), qui s'appuie sur
  `CreateGatewayClient(configuration)`, `WaitForReadyAsync` et `FlushAsync`.
- **Hosting (M5-01).** `UseFakeDiscord` applique le tableau du § 9 aux options NetCord, seams de
  temps compris (`ReconnectStrategy`, `RateLimiterProvider`, `LatencyTimer`, `MaxConcurrency`).
  Après `await host.StartAsync()`, `IDENTIFY` est déjà traité : `FlushAsync` suffit à attendre
  `READY`. Rattacher le client du host à `WaitForReadyAsync(client)` et aux commandes ciblées
  relève de M5-ADR-10 (§ 7).

## API publique proposée

Tout est dans le namespace `Enx.NetCord.Testing` (corps omis, constructeurs non publics).

```csharp
using System.Diagnostics.CodeAnalysis;
using NetCord.Gateway;

namespace Enx.NetCord.Testing;

public sealed class FakeDiscord : IAsyncDisposable
{
    /// <summary>Gets the Gateway barriers and test commands bound to this fake.</summary>
    public FakeDiscordGateway Gateway { get; }

    /// <summary>Creates a caller-owned NetCord gateway client connected to this fake.</summary>
    /// <param name="configuration">
    /// The bot's configuration, or <see langword="null"/> for NetCord's defaults. Intents, shard, presence,
    /// cache and logger are kept; the WebSocket provider, compression, hostname and REST transport are
    /// replaced by the fake's; the reconnect strategy, rate limiter and latency timer are kept when set,
    /// otherwise replaced by deterministic ones that never wait.
    /// </param>
    /// <remarks>
    /// Start it with <c>StartAsync</c>, then await <see cref="FakeDiscordGateway.WaitForReadyAsync(GatewayClient, CancellationToken)"/>.
    /// Dispose the client before the fake.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public GatewayClient CreateGatewayClient(GatewayClientConfiguration? configuration = null);

    /// <summary>Creates a caller-owned NetCord sharded gateway client connected to this fake.</summary>
    /// <param name="configuration">
    /// The bot's configuration, or <see langword="null"/> for one shard. Rewired like
    /// <see cref="CreateGatewayClient"/>; when <c>MaxConcurrency</c> is not set, all shards start together.
    /// </param>
    /// <remarks>An explicit <c>MaxConcurrency</c> below the shard count makes NetCord wait five real seconds per bucket.</remarks>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public ShardedGatewayClient CreateShardedGatewayClient(ShardedGatewayClientConfiguration? configuration = null);
}

public sealed class FakeDiscordOptions
{
    /// <summary>Gets the privileged intents enabled for the application, as in the Developer Portal. Defaults to all three.</summary>
    /// <remarks>
    /// Identifying with a privileged intent that is not listed closes the connection with 4014.
    /// <see cref="FakeDiscord.Create"/> throws <see cref="ArgumentException"/> when the value contains a bit
    /// that is not a privileged intent.
    /// </remarks>
    public GatewayIntents PrivilegedIntents { get; init; }
        = GatewayIntents.GuildUsers | GatewayIntents.GuildPresences | GatewayIntents.MessageContent;

    /// <summary>Gets the heartbeat interval announced in HELLO. Defaults to 45 seconds.</summary>
    /// <remarks>
    /// NetCord heartbeats on a real timer: with the default, no heartbeat is sent during a test.
    /// Lower it only to exercise heartbeats; this is the one setting that involves real time.
    /// <see cref="FakeDiscord.Create"/> throws <see cref="ArgumentOutOfRangeException"/> outside
    /// 1 ms to 4 294 967 294 ms, the range a .NET periodic timer accepts.
    /// </remarks>
    public TimeSpan GatewayHeartbeatInterval { get; init; } = TimeSpan.FromSeconds(45);
}

/// <summary>Synchronizes a test with the in-memory Gateway and simulates what only the Gateway can do.</summary>
public sealed class FakeDiscordGateway
{
    /// <summary>Completes when the Gateway is idle: every committed change dispatched and read by its clients.</summary>
    /// <remarks>
    /// NetCord has then updated its cache and invoked the handlers; a handler that only awaits this fake has
    /// completed. A handler that really suspends continues afterwards. Do not call from a gateway handler.
    /// Always pass the test's cancellation token: without it, a Gateway that never settles blocks the test
    /// with no diagnostic.
    /// </remarks>
    /// <exception cref="OperationCanceledException">Canceled; the message lists what was not idle.</exception>
    /// <exception cref="InvalidOperationException">The Gateway does not settle: changes keep being committed.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public Task FlushAsync(CancellationToken cancellationToken = default);

    /// <summary>Waits for the Gateway to be idle, then verifies that the client has a ready session on this fake.</summary>
    /// <exception cref="ArgumentException">The client was not created by this fake.</exception>
    /// <exception cref="InvalidOperationException">
    /// The client is not ready; the message lists the close codes sent. Also thrown when the Gateway does not settle.
    /// </exception>
    /// <exception cref="OperationCanceledException">Canceled; the message lists what was not idle.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public Task WaitForReadyAsync(GatewayClient client, CancellationToken cancellationToken = default);

    /// <summary>Waits for the Gateway to be idle, then verifies that every shard has a ready session on this fake.</summary>
    /// <exception cref="ArgumentException">The client was not created by this fake.</exception>
    /// <exception cref="InvalidOperationException">
    /// A shard is not ready, or the client has no shard because it was not started. Also thrown when the Gateway does not settle.
    /// </exception>
    /// <exception cref="OperationCanceledException">Canceled; the message lists what was not idle.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public Task WaitForReadyAsync(ShardedGatewayClient client, CancellationToken cancellationToken = default);

    /// <summary>Closes connections from the server side with a close code.</summary>
    /// <param name="closeCode">The close code; any integer value is accepted.</param>
    /// <param name="client">The client to disconnect, or <see langword="null"/> for every ready session.</param>
    /// <exception cref="ArgumentException">The client was not created by this fake.</exception>
    /// <exception cref="InvalidOperationException">No session is targeted.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public void Disconnect(DiscordGatewayCloseCode closeCode, GatewayClient? client = null);

    /// <summary>Sends Reconnect (opcode 7): the client should reconnect and resume.</summary>
    /// <exception cref="ArgumentException">The client was not created by this fake.</exception>
    /// <exception cref="InvalidOperationException">No session is targeted.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public void RequestReconnect(GatewayClient? client = null);

    /// <summary>Sends Invalid Session (opcode 9).</summary>
    /// <param name="resumable">The value of <c>d</c>; <see langword="false"/> ends the session.</param>
    /// <param name="client">The client whose session is invalidated, or <see langword="null"/> for every ready session.</param>
    /// <exception cref="ArgumentException">The client was not created by this fake.</exception>
    /// <exception cref="InvalidOperationException">No session is targeted.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public void InvalidateSession(bool resumable = false, GatewayClient? client = null);

    /// <summary>Dispatches an event that does not come from the fake's state.</summary>
    /// <param name="eventName">The event name, such as <c>PRESENCE_UPDATE</c>.</param>
    /// <param name="dataJson">The <c>d</c> payload, sent as is.</param>
    /// <param name="guildId">The guild used for shard and intent routing, or <see langword="null"/> for an event without guild.</param>
    /// <remarks>The state is not changed; the caller answers for the payload's consistency with it.</remarks>
    /// <exception cref="ArgumentException">The name is empty or the payload is not valid JSON.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public void Dispatch(string eventName, [StringSyntax(StringSyntaxAttribute.Json)] string dataJson, ulong? guildId = null);
}

/// <summary>Gateway close codes documented by Discord.</summary>
public enum DiscordGatewayCloseCode
{
    /// <summary>4000: unknown error; the client may resume.</summary>
    UnknownError = 4000,
    /// <summary>4001: unknown opcode or invalid payload for an opcode.</summary>
    UnknownOpcode = 4001,
    /// <summary>4002: the payload could not be decoded.</summary>
    DecodeError = 4002,
    /// <summary>4003: a payload was sent before identifying.</summary>
    NotAuthenticated = 4003,
    /// <summary>4004: the token is incorrect; the client must not reconnect.</summary>
    AuthenticationFailed = 4004,
    /// <summary>4005: more than one identify payload was sent.</summary>
    AlreadyAuthenticated = 4005,
    /// <summary>4007: the resume sequence was invalid; the session is over.</summary>
    InvalidSequence = 4007,
    /// <summary>4008: payloads were sent too quickly.</summary>
    RateLimited = 4008,
    /// <summary>4009: the session timed out; the session is over.</summary>
    SessionTimedOut = 4009,
    /// <summary>4010: the shard is invalid; the client must not reconnect.</summary>
    InvalidShard = 4010,
    /// <summary>4011: sharding is required; the client must not reconnect.</summary>
    ShardingRequired = 4011,
    /// <summary>4012: the API version is invalid; the client must not reconnect.</summary>
    InvalidApiVersion = 4012,
    /// <summary>4013: an intent is invalid; the client must not reconnect.</summary>
    InvalidIntents = 4013,
    /// <summary>4014: an intent is not enabled for the application; the client must not reconnect.</summary>
    DisallowedIntents = 4014,
}
```

`CreateGatewayClient(GatewayClientConfiguration? configuration = null)` **remplace**
`CreateGatewayClient()` : compatible à la source, la rupture binaire est sans effet avant la
première publication (M6-05), comme pour `Seed.Guild` dans l'amendement 04B.

**Nom de l'énumération.** `DiscordGatewayCloseCode`, et non `GatewayCloseCode` : un test importe
à la fois `NetCord.Gateway` et `Enx.NetCord.Testing`, et NetCord nomme ses types `GatewayOpcode`,
`GatewayIntents`. S'il ajoute un jour `GatewayCloseCode`, chaque fichier de test deviendrait
ambigu (CS0104). Le préfixe suit `DiscordSeed` et `DiscordRecording`.

Squelette **interne** illustratif (noms indicatifs) :

```csharp
// State/ — emitted right after MemberAdded when the member is the bot
internal sealed record BotJoinedGuild(long Number, GuildProjection Guild) : StateChange(Number);

// Gateway/
internal sealed class FakeWebSocketConnectionProvider : IWebSocketConnectionProvider;
internal sealed class FakeWebSocketConnection : IWebSocketConnection;
internal sealed class FakeGatewayServer;      // lock, sessions, pump, settle signal
internal sealed class FakeGatewaySession;     // id, intents, shard, bound, sequence, retained dispatches
internal static class EventIntents;           // event name → guild intents, DM intents
internal readonly record struct GatewayDispatch(string EventName, ulong? GuildId, /* payload */ …);
```

Exemples d'usage dans des tests (pseudo-code).

Un message envoyé par REST revient par la Gateway, et le handler du bot y répond :

```csharp
async Task MessageCreate_AfterRestSend_ReachesTheBot()
{
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test");
    var general = guild.TextChannel("general");
    var alice = guild.Member("alice");

    using var client = discord.CreateGatewayClient(
        new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.MessageContent });
    client.MessageCreate += async message =>
    {
        if (message.Content == "!ping")
            await client.Rest.SendMessageAsync(message.ChannelId, new MessageProperties { Content = "pong" });
    };
    await client.StartAsync();
    await discord.Gateway.WaitForReadyAsync(client);
    Assert.True(client.Cache.Guilds.ContainsKey(guild.Id));   // READY, then GUILD_CREATE, both processed

    general.Message("!ping", alice);                          // seed: a committed fact, no REST request
    await discord.Gateway.FlushAsync();                       // dispatched, handler run, its reply dispatched too

    discord.Recorded.ShouldHaveRequestedOnce($"POST /channels/{general.Id}/messages");
}
```

Coupure, reprise automatique, puis rejeu déterministe d'un event manqué :

```csharp
async Task Resume_AfterDisconnect_ReplaysMissedEvents()
{
    // … same setup; `received` collects message contents, `resumed` counts client.Resume …
    discord.Gateway.Disconnect(DiscordGatewayCloseCode.UnknownError);        // 4000: NetCord reconnects and resumes
    await discord.Gateway.FlushAsync();
    Assert.Equal(1, resumed);

    var (sessionId, sequence) = (client.SessionId!, client.SequenceNumber);
    await client.CloseAsync((WebSocketCloseStatus)4000);              // not 1000/1001: the session stays resumable
    general.Message("missed", alice);                                 // retained by the detached session
    await client.ResumeAsync(sessionId, sequence);
    await discord.Gateway.FlushAsync();
    Assert.Equal(["missed"], received);

    discord.Gateway.Disconnect(DiscordGatewayCloseCode.SessionTimedOut);     // 4009: session over
    await discord.Gateway.WaitForReadyAsync(client);                  // RESUME refused, new IDENTIFY, new READY
    Assert.NotEqual(sessionId, client.SessionId);
}
```

Intent privilégié refusé, shards, event brut :

```csharp
async Task Identify_PrivilegedIntentDisabled_ClosesWith4014()
{
    await using var discord = FakeDiscord.Create(new() { PrivilegedIntents = GatewayIntents.MessageContent });
    using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.GuildUsers });
    await client.StartAsync();

    var error = await Assert.ThrowsAsync<InvalidOperationException>(() => discord.Gateway.WaitForReadyAsync(client));
    Assert.Contains("4014", error.Message);
}

async Task ShardedClient_GuildEvent_ReachesOnlyItsShard()
{
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test");
    var general = guild.TextChannel("general");
    var alice = guild.Member("alice");
    using var sharded = discord.CreateShardedGatewayClient(new() { TotalShardCount = 2 });
    var shards = new List<int>();
    sharded.MessageCreate += (shard, _) => { shards.Add(shard.Shard!.Value.Id); return default; };
    await sharded.StartAsync();
    await discord.Gateway.WaitForReadyAsync(sharded);

    general.Message("hello", alice);
    await discord.Gateway.FlushAsync();

    Assert.Equal([(int)((guild.Id >> 22) % 2)], shards);
}

// An event the state does not model, routed like a guild event:
discord.Gateway.Dispatch("VOICE_SERVER_UPDATE",
    $$"""{ "token": "t", "guild_id": "{{guild.Id}}", "endpoint": null }""", guild.Id);
await discord.Gateway.FlushAsync();
```

## Conséquences

- Un test Gateway s'écrit sans délai ni sondage : `StartAsync`, `WaitForReadyAsync`, des actions,
  `FlushAsync`, des affirmations. Vérifier qu'un event **n'arrive pas** coûte le même prix.
- Le fake n'a aucun minuteur. Le prix : la Gateway ne suit pas l'horloge virtuelle (pas
  d'expiration de session, pas de 4009 automatique), et le heartbeat réel de NetCord ne se prouve
  qu'avec un intervalle court et quelques millisecondes réelles.
- La garantie « handler terminé » repose sur le comportement synchrone de NetCord @ `670c3a8` et
  sur l'invariant du pipeline REST. Si NetCord sérialise un jour ses handlers autrement, les tests
  de M3-01 échouent et la barrière est à revoir (tâche `PAR-SEAM-*`).
- Une session détachée garde ses dispatchs jusqu'à la fin du fake : mémoire proportionnelle au
  test, coût assumé comme dans l'ADR 0003.
- Le cache de membres d'un client reste presque vide sans `GUILD_PRESENCES`, comme en
  production : un bot qui lit `guild.Users` sans `RequestGuildUsersAsync` le découvre en test.
- Le cœur ne gagne aucune dépendance ; rien n'utilise la réflexion ; AOT inchangé.

**Écarts de NetCord relevés** (information ; à signaler en amont si l'utilisateur le souhaite) :
NetCord ignore l'op 1 du serveur, ne détecte pas l'absence d'op 11, n'applique pas de jitter au
premier heartbeat, n'utilise pas `resume_gateway_url` et ne lit pas le `d` de l'op 9.

**Passages rendus caducs.** Cette ADR fait foi là où ils la contredisent :

| Passage | Ce qui change | Traité par |
| --- | --- | --- |
| `architecture.md`, § Gateway | commandes synchrones, pas de timeout piloté par `TimeProvider` | cette tâche |
| `architecture.md`, § Façade et § Services : `CreateGatewayClient()` « sans paramètre », « non démarrable avant M3 » | `CreateGatewayClient(configuration)`, `CreateShardedGatewayClient(configuration)`, clients démarrables | cette tâche |
| `architecture.md`, § Hosting : seams injectés par `UseFakeDiscord` | s'y ajoutent `ReconnectStrategy`, `RateLimiterProvider`, `LatencyTimer` et `MaxConcurrency` (§ 9) | cette tâche |
| `architecture.md`, § Transverse : « les frames Gateway relèvent de M3 », options | journal interne du § 10 ; `PrivilegedIntents`, `GatewayHeartbeatInterval` | cette tâche |
| ADR 0004, « Identité et clients » et sa note d'amendement, et ADR 0008, § 2 : `CreateGatewayClient()` sans paramètre | paramètre facultatif `configuration` ; l'appel sans argument reste valide | note d'amendement, orchestrateur |
| ADR 0004, amendement 04B § 3, 04D (« Tâches impactées ») et 04E (« Refusés ») : « commande de test de la Gateway qui retire le bot » | pas de commande Gateway : retrait par le seed, qui refuse le propriétaire (§ 5) | note d'amendement, orchestrateur ; `M1-ADR-04F` |
| ADR 0004, amendement 05C : pin en direct par un tiers « avec les commandes de test de M3-ADR-09 » | `discord.Gateway` ne modifie pas l'état : c'est une mutation de seed, à instruire avec `M1-ADR-04F` | `M1-ADR-04F` |
| ADR 0003, « Un lecteur unique redistribue » | le canal est lu sous le verrou Gateway, par la tâche de fond ou par l'appelant qui pompe ; toujours un lecteur à la fois | note d'amendement, orchestrateur |
| ADR 0007, § 4, point 3 : barrière des voies Gateway et HTTP « à défaut » | voie Gateway : `FlushAsync` dans `DispatchAsync` (§ 11) | note d'amendement, orchestrateur |
| `vision.md:56` : `discord.Gateway.GuildMemberAddAsync(guild, …)` | `guild.Member("bob")` puis `FlushAsync` | M6-01 |
| Skill `fake-gateway-event` : `CreateGatewayClient(GatewayIntents…)`, `DispatchAsync(new MessageCreateEvent(…))`, provider indisponible | `new() { Intents = … }`, `Dispatch(name, json)`, § 1 et § 7 ; jeton d'annulation du test passé à `FlushAsync` et `WaitForReadyAsync` | PAR-SEAM-02 |
| Skill `netcord-seams`, tableau Gateway | ajouter `RateLimiterProvider`, `LatencyTimer`, `MaxConcurrency`, le minuteur réel du heartbeat | PAR-SEAM-02 |
| `AGENTS.md`, « Gotchas » | heartbeat réel de NetCord, 5 s entre lots de shards, `compress=uncompressed`, handlers appelés avant la relecture | PAR-SEAM-02 |
| Roadmap, M3-07 : `REQUEST_SOUNDBOARD_SOUNDS` | opcode absent de NetCord, ➖ dans `gateway.md` : à retirer de la tâche | orchestrateur |

**Découpage de M3**, vérifié contre cette ADR :

| Tâche | Périmètre selon cette ADR | Ajustement |
| --- | --- | --- |
| M3-01 | § 1 (4012 et fermeture en cours compris ; le 4002 va avec M3-05) ; `IDENTIFY` (jeton, 4004), `READY`, `HEARTBEAT` et op 11 ; `discord.Gateway`, `FlushAsync` (conditions 1 à 4), `WaitForReadyAsync(GatewayClient)` ; `CreateGatewayClient(configuration)` et seams du § 4 ; `GatewayHeartbeatInterval` et sa validation ; abonnement et pompe (faits lus, ensemble des adhésions tenu, rien de traduit) ; fermeture du fake ; garde de dérive | absorbe la fabrique ; retire `UnavailableWebSocketConnectionProvider` ; **le journal du § 10 sort en M3-01B** |
| M3-01B | § 10 : journal interne des frames, ses deux points d'ajout, jetons masqués | nouvelle, après M3-01 ; M3-10 en dépend |
| M3-02 | `GuildProjection`, `GUILD_CREATE` initiaux (intent `GUILDS`), règle de `members`, `GuildCreated` et `BotJoinedGuild` → `GUILD_CREATE` | reprend « `MemberAdded` du bot → `GUILD_CREATE` » de M3-03 ; dépend de l'amendement 04D (propriétaire) |
| M3-03 | traduction du § 5, règle d'adhésion, `Gateway/Dispatch/*` | divisible par domaine (un fichier par domaine) si deux agents y travaillent |
| M3-04 | table `EventIntents`, filtre, 4013, 4014 et `PrivilegedIntents`, `MESSAGE_CONTENT` dans les dispatchs | la partie REST de `MESSAGE_CONTENT` touche `Rest/Routes/Messages` : la confier au rest-implementer (M3-04B) |
| M3-05 | § 2 (`RESUME`, rejeu, op 7, op 9), § 3 (codes automatiques 4001, 4002, 4003, 4005, 4007 et commande), `Disconnect`, `RequestReconnect`, `InvalidateSession`, condition 5 de la barrière | inchangé |
| M3-06 | § 6, 4010, 4011, `CreateShardedGatewayClient`, `WaitForReadyAsync(ShardedGatewayClient)`, `GET /gateway`, `GET /gateway/bot` | ajoute les deux routes REST (`Rest/Routes/Gateway/`) |
| M3-07 | op 3, op 4, op 8 → `GUILD_MEMBERS_CHUNK` | retirer `REQUEST_SOUNDBOARD_SOUNDS` |
| M3-08 | § 11 : `INTERACTION_CREATE`, `DispatchAsync` avec `FlushAsync` | inchangé |
| M3-09 | § 11 : commandes texte | dépend de `M3-ADR-08B` |
| M3-10 | § 10 : exposition du journal et assertions | inchangé |

**Tests attendus**, en plus du cas nominal de chaque ligne de parité :

- **M3-01.** Un handler de `Ready` enchaîne deux appels REST, et leur effet est affirmé juste
  après `WaitForReadyAsync` (invariant REST, § 7). Disposer un client connecté sans `CloseAsync` :
  ni reconnexion, ni `FlushAsync` bloquée (§ 9) ; c'est une garde contre une évolution de NetCord,
  pas la preuve d'un contrat (§ 1). `v=9` : close 4012, et l'`IDENTIFY` que NetCord
  envoie aussitôt ne lève pas (§ 1). Un client d'un autre fake passé à `WaitForReadyAsync` :
  `ArgumentException` (§ 7). Deux fakes créés dans un ordre quelconque : mêmes `session_id` (§ 2).
- **M3-02.** Le bot rejoint une guilde créée sans lui (`guild.Member(discord.ApplicationId)`) :
  aucun dispatch de cette guilde avant, un `GUILD_CREATE` complet à l'arrivée, puis ses faits
  suivants. Sans l'intent `GUILDS` : `READY.guilds` liste la guilde, aucun `GUILD_CREATE`.
- **M3-03.** Le bot quitte une guilde : le `GUILD_DELETE` **est reçu**, bien que le bot ne soit
  plus membre après le fait ; un message seedé ensuite dans cette guilde ne l'est pas (§ 5).
- **M3-05.** Un envoi du client entre un `Disconnect` et la remise du close est ignoré sans
  exception (§ 1). `RESUME` d'une session encore liée, depuis un second client : op 9, le premier
  client garde sa session (§ 2).

**Tâches à créer** (l'orchestrateur les ajoute à `docs/roadmap.md`) :

- `M3-01B` — journal interne des frames Gateway (§ 10) — gateway-implementer — M3-01 ; M3-10 en
  dépend.
- `M3-11` — `discord.Gateway.Dispatch(eventName, dataJson, guildId)` : routage par shard et
  intents, rétention, journal — gateway-implementer — M3-04, M3-01B.
- `M3-04B` — `MESSAGE_CONTENT` dans les réponses REST de messages, d'après
  `FakeDiscordOptions.PrivilegedIntents` — rest-implementer — M3-04.
- `M3-ADR-08B` — amendement de l'ADR 0008 : client connecté du harnais (démarrage, intents),
  `AddCommands` et résultat par message, exécution d'une interaction par dispatch — architect —
  M3-ADR-09 ; M3-09 en dépend.
- `M1-ADR-04F` — retrait d'un membre par le seed (`guild.RemoveMember(userId)` ou équivalent),
  bot compris, propriétaire refusé (invariant de 04D) ; y instruire aussi le pin en direct par un
  tiers que 05C renvoyait ici : amendement de l'ADR 0004, puis implémentation — architect, puis
  rest-implementer — M1-ADR-04D, M1-ADR-04E.
- `PAR-GW-02` — réaligner `docs/parity/gateway.md` sur cette ADR (lignes ci-dessous) —
  parity-auditor — M3-ADR-09.
- M6-02 (existante) : y ajouter le débit Gateway opt-in, 120 envois par 60 s ⇒ 4008 et
  concurrence d'`IDENTIFY` ⇒ op 9, sur le `TimeProvider`.

**Parité.** Aucune ligne promue ni exclue, aucune matrice modifiée par cette ADR. Elle prépare,
dans `docs/parity/gateway.md` :

- sémantique : `intents-filter`, `message-content`, `privileged-4014` (option
  `PrivilegedIntents`), `shard-routing`, `resume-replay`, `ready-guild-create` ;
- `heartbeat-timeout` : à **reformuler**. NetCord @ `670c3a8` ne reconnecte pas faute d'op 11 :
  le versant client est ➖ (justification : `GatewayClient.cs:1051-1062`) ; le versant serveur
  est le close 4009, par commande ;
- `send-rate-limit` : reste ⬜, rattachée à M6-02 ;
- opcodes `op 0` à `op 11` ; `op 1` en réception restera 🟡 (NetCord ignore la demande du serveur) ;
- close codes `4000` à `4014` ; note « le fake ne parle que la v10 » sur `4012`, « par commande
  seulement » sur `4000`, `4008` et `4009` ;
- send events `IDENTIFY`, `RESUME`, `HEARTBEAT` ; receive events `HELLO`, `READY`, `RESUMED`,
  `RECONNECT`, `INVALID_SESSION`, `GUILD_CREATE`, `GUILD_DELETE`, `INTERACTION_CREATE`, et tout
  event que l'état ne modélise pas, atteignable par `Dispatch` (🟡 au mieux : payload fourni par
  le test) ;
- lignes à ajouter par `PAR-GW-02` : close 1000 ou 1001 du client ⇒ session terminée ; `RESUME`
  d'une session inconnue ⇒ op 9 ; `READY.guilds` filtré par shard.

Dans `docs/parity/rest.md` : `GET /gateway` et `GET /gateway/bot` (M3-06).

**Hypothèses à confirmer contre Discord.** Les docs ne tranchent pas ; les lignes de parité
concernées (`4001` à `4007`, `RESUME`, `RESUMED`, `INVALID_SESSION`) resteront 🟡 « à confirmer »
tant que le test manuel n'est pas fait (point à consigner dans `docs/user-review.md`) :

1. l'ordre des refus d'`IDENTIFY` : jeton (4004), shard (4010), intents inconnus (4013), intent
   privilégié (4014), nombre de guildes (4011) ;
2. un `IDENTIFY` **sans** champ `intents` ferme en 4013 : les docs disent seulement que les
   intents sont exigés depuis la v8 (`gateway.mdx:296`), pas par quel code ;
3. un `RESUME` dont le jeton est faux reçoit op 9 `d: false`, comme dans fauxcord @ `dff2228`
   (`src/gateway/server.ts:370-377`), et non un close 4004 ;
4. un `RESUME` d'une session encore liée à une connexion ouverte reçoit op 9 `d: false` ;
   Discord la transfère peut-être à la nouvelle connexion en fermant l'ancienne (§ 2) ;
5. après un close 4005, la session reste reprenable ;
6. op 3, 4, 8, 31 ou 43 avant `IDENTIFY` ferment en 4003, alors qu'un heartbeat y est admis ;
7. un `RESUME` dont le `seq` dépasse le dernier `s` émis ferme en 4007 ;
8. `RESUMED` porte un `s` (fauxcord, `server.ts:386-388`) ;
9. un `IDENTIFY` est accepté sur la connexion qui vient de recevoir un op 9 : NetCord le fait en
   production, ce qui le rend très probable.
