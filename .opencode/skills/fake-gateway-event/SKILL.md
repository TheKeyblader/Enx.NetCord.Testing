---
name: Fake Gateway event
description: Recette pour ajouter un opcode ou un event dispatch Gateway au faux Discord (payload fidèle, intents, shard, séquence, traduction depuis les changements d'état, API de test, tests avec le vrai GatewayClient NetCord, parité).
---

# Ajouter un event Gateway

Référence : [ADR 0009](../../../docs/adr/0009-gateway-fake.md) (acceptée). Le fake est un **serveur passif** :
il traite chaque message du client dans `SendAsync`, avant de rendre la main, et n'a aucun minuteur.

## 1. Sources

- Payload : `discord-api-docs/developers/events/gateway-events.mdx` (section de l'event).
- Intent requis : `discord-api-docs/developers/events/gateway.mdx` § « List of Intents ».
- NetCord : `NetCord/Gateway/GatewayClient.cs` (`case "EVENT_NAME":` → quel `JsonModel`, quel
  event C# — ex. `MessageCreate`), `NetCord/Gateway/JsonModels/**`, `NetCord/Gateway/EventArgs/**`.
- fauxcord : `src/gateway/dispatch.ts`, `src/gateway/intents.ts`.

## 2. Où brancher un event (`src/Enx.NetCord.Testing/Gateway/`)

- `FakeGatewayServer` : verrou Gateway unique (sessions, connexions **et** files des connexions),
  pompe des `StateChange`, barrière. Ordre des verrous : Gateway **puis** état, jamais l'inverse.
  Sous le verrou : ni `await`, ni appel à NetCord ou au test ; toute tâche complétée pour un autre
  l'est avec `RunContinuationsAsynchronously`.
- Traduction : `Dispatch/GatewayDispatches.Translate(StateChange)` (fonction pure, fait → zéro, un
  ou plusieurs `GatewayDispatch(EventName, GuildId, Data)`) ; un fichier
  `Dispatch/<Domaine>Dispatches.cs` par domaine, appelé depuis `Translate`. Ne relis **jamais**
  l'état pour traduire : le fait porte ce qu'il faut.
- La pompe (`ProcessFactUnderLock`) applique déjà : adhésion du bot avant **ou** après le fait,
  borne d'`IDENTIFY` (`change.Number > session.Bound`), shard (`session.OwnsGuild`), numérotation
  `s`, rétention pour `RESUME`, écriture si la session est liée. Les intents (`EventIntents`) et
  `MESSAGE_CONTENT` s'y ajoutent en M3-04, à cet endroit unique.
- Payloads `d` : DTO internes + `GatewayJsonContext` (source-generated, dans `Gateway/`) ;
  l'enveloppe `{t, s, op, d}` est écrite par `GatewayFrames` (ne l'écris pas à la main).
- Close codes : `CloseUnderLock(connection, code)` seulement ; libellés, sort de la session
  (`GatewayCloseCodes.FateOf`) et règle de reconnexion de NetCord (`NetCordReconnects`) sont dans
  `GatewayCloseCodes`. Un close d'un code que NetCord suit d'une reconnexion rend la barrière
  « reconnexion due » jusqu'au prochain `IDENTIFY`/`RESUME` accepté du même provider.

## 3. Clients et barrières côté test

- `discord.CreateGatewayClient(new() { Intents = … })` prend la **configuration NetCord du bot**
  (`GatewayClientConfiguration`) et y remplace le transport sans erreur (provider WebSocket,
  `UncompressedGatewayCompression`, hôte sentinelle, REST du fake) ; `ReconnectStrategy`,
  `RateLimiterProvider`, `LatencyTimer` sont gardés s'ils sont fournis, sinon une tentative sans
  délai, `NullRateLimiterProvider`, horloge du fake. `CreateShardedGatewayClient(new() { TotalShardCount = 2 })`
  idem par shard ; sans `TotalShardCount` : un shard, sans `GET /gateway/bot` ; `MaxConcurrency`
  par défaut = nombre de shards (sinon 5 s **réelles** par lot).
- Toute propriété ajoutée par NetCord à `GatewayClientConfiguration`,
  `ShardedGatewayClientConfiguration` ou `RestClientConfiguration` fait échouer
  `GatewayConfigurationTests` : l'ajouter à `GatewayClientFactory` puis à la liste du test.
- Démarrage : `await client.StartAsync(cancellationToken: ct)` puis
  `await discord.Gateway.WaitForReadyAsync(client, ct)` (lève `InvalidOperationException` avec le
  close code si l'`IDENTIFY` est refusé). Puis : action (seed, REST), `await discord.Gateway.FlushAsync(ct)`,
  assertions. **Toujours** passer `TestContext.Current.CancellationToken` : le fake n'a pas de
  délai de garde, et l'annulation décrit ce qui n'est pas au repos.
- Ce que garantit `FlushAsync` : faits traduits, files vides, chaque client revenu attendre dans
  `ReceiveAsync`, connexions liées, aucune reconnexion due, aucun close lu sans que NetCord ait
  libéré la connexion. Handlers appelés, et terminés s'ils n'attendent que le fake (le REST du fake
  se termine sans suspension : invariant testé par
  `ReadyHandler_ThatCallsTheFakeRest_HasCompletedWhenTheBarrierReturns`). Un handler qui se
  suspend vraiment continue après : attendre son propre `TaskCompletionSource`.
- Jamais `FlushAsync` depuis un handler (interblocage). `GatewayClient` est `IDisposable`
  seulement : `using var client = …`, déclaré **après** `await using var discord`.
- Pas d'event à part de l'état : un event se provoque par le seed ou le REST. Les commandes
  `Disconnect`, `RequestReconnect`, `InvalidateSession` arrivent en M3-05, `Dispatch(name, json, guildId)`
  (events non modélisés) en M3-11.

## 4. Tests (`tests/Enx.NetCord.Testing.Tests/Gateway/`)

```csharp
[Fact, Parity("MESSAGE_CREATE")]
public async Task MessageCreate_AfterRestSend_IsReceivedByGatewayClient()
{
    await using var discord = FakeDiscord.Create();
    var channel = discord.Seed.Guild("G").TextChannel("general");
    using var client = discord.CreateGatewayClient(
        new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.MessageContent });
    var received = new List<Message>();
    client.MessageCreate += m => { received.Add(m); return default; };
    await client.StartAsync(cancellationToken: Ct);
    await discord.Gateway.WaitForReadyAsync(client, Ct);

    await client.Rest.SendMessageAsync(channel.Id, "hello", cancellationToken: Ct);
    await discord.Gateway.FlushAsync(Ct);

    Assert.Single(received);
}
```

Couvrir aussi : event **non** reçu sans l'intent ; `content` vide sans `MessageContent` ;
mauvais shard ⇒ non reçu (IDs de guilde explicites : `(ms << 22)`, la milliseconde fixe le shard,
cf. `ShardedGatewayClientTests`).

Pièges et conventions vérifiés en M3-01 :

- **`Disconnect` de NetCord n'est pas couvert par la barrière** pour un close sans reconnexion
  (4004, 4010–4014) : il est levé de façon asynchrone. Observer `client.Disconnect` avec un
  `TaskCompletionSource` (helper `ObserveDisconnect` de `GatewayCloseCodeTests`) et
  `await tcs.Task.WaitAsync(Ct)`. Pour un close suivi d'une reconnexion, `WaitForReadyAsync` suffit.
- `LatencyUpdate` est levé à `READY` et `RESUMED` : s'y abonner **après** `WaitForReadyAsync` pour ne
  compter qu'un op 11. Un heartbeat se provoque sans minuteur par
  `client.SendMessageAsync("""{"op":1,"d":1}"""u8.ToArray())`.
- Un payload que NetCord n'envoie pas (opcode inconnu, JSON illisible, second `IDENTIFY`) passe par
  `client.SendMessageAsync(bytes)` **après** `READY` (NetCord attend `READY` avant tout envoi).
  Avant `IDENTIFY` (4003), ou une URI refusée : connexion brute via `GatewayTestSupport.OpenAsync(discord)`
  (`discord.GatewayServer.CreateProvider().CreateConnection()`), en complément seulement.
- `SendAsync` reste permis après la lecture d'un close (comme `ClientWebSocket` en
  `CloseReceived`) : le message est ignoré ; il ne lève qu'après libération de la connexion.
  Le close 4012 (version ≠ 10) est retenu jusqu'au premier message du client, sinon le lecteur de
  NetCord course l'`IDENTIFY` de `StartAsync`, qui lèverait.
- Un client d'un autre fake ⇒ `ArgumentException` (reconnu par l'**instance** de son jeton).
- `session_id` = numéro d'ordre de la session dans le fake (`"000…001"`) : déterministe.

## 5. Parité

`docs/parity/gateway.md` : ligne de l'event → `Fake`, `Tests`, `Notes` (champs non modélisés),
puis recalculer la ligne « Progression ». Les hypothèses de protocole d'UR-039 restent 🟡
« à confirmer (UR-039) ».
