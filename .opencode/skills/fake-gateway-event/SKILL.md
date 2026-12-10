---
name: Fake Gateway event
description: Recette pour ajouter un opcode ou un event dispatch Gateway au faux Discord (payload fidèle, intents, shard, séquence, traduction depuis les changements d'état, API de test, tests avec le vrai GatewayClient NetCord, parité).
---

# Ajouter un event Gateway

La conception de la Gateway (types, sessions, pompe, filtrage, barrières, fabriques, close codes,
hypothèses, ce qui reste à implémenter) est dans
[`docs/technical/gateway.md`](../../../docs/technical/gateway.md) ; l'abonnement et les faits de
l'état, dans [`docs/technical/state.md`](../../../docs/technical/state.md) (« Faits et file vers la
Gateway », « Abonnement Gateway »). Le « pourquoi » : [ADR 0009](../../../docs/adr/0009-gateway-fake.md).
Cette skill ne donne que la recette ; **lis d'abord `gateway.md`** et ne recopie pas son contenu ici.

Le fake est un serveur **passif** : il traite chaque message du client avant de rendre la main et
n'a aucun minuteur.

## 1. Sources

- Payload : `discord-api-docs/developers/events/gateway-events.mdx` (section de l'event).
- Intent requis : `discord-api-docs/developers/events/gateway.mdx` § « List of Intents ».
- NetCord : `NetCord/Gateway/GatewayClient.cs` (`case "EVENT_NAME":` → quel `JsonModel`, quel
  event C# — ex. `MessageCreate`), `NetCord/Gateway/JsonModels/**`, `NetCord/Gateway/EventArgs/**`.
- fauxcord : `src/gateway/dispatch.ts`, `src/gateway/intents.ts`.

## 2. Où brancher un event (`src/Enx.NetCord.Testing/Gateway/`)

Pompe, filtrage (adhésion, borne d'`IDENTIFY`, shard, intents) et numérotation : `gateway.md`
(« Pompe et filtrage »). Ce qui te concerne :

- **Traduction** : `Dispatch/GatewayDispatches.Translate(StateChange)`, fonction **pure** (fait →
  zéro, un ou plusieurs `GatewayDispatch(EventName, GuildId, Data)`) ; un fichier
  `Dispatch/<Domaine>Dispatches.cs` par domaine, appelé depuis `Translate`. Ne relis **jamais**
  l'état pour traduire : le fait porte ce qu'il faut (s'il manque une donnée, enrichis le fait,
  côté `State/`).
- **Filtres** : n'en réimplémente aucun dans une traduction ; ils s'appliquent en un seul endroit
  de la pompe (`ProcessFactUnderLock`). Pour l'intent, ajoute l'event à la table `EventIntents`
  (`RequiredFor`), jamais un test d'intent dans la traduction ; `MESSAGE_CONTENT` s'y ajoutera
  (`gateway.md`, « À implémenter »).
- **`d` qui dépend de la session** (intents, `large_threshold`…) : `GatewayDispatch.Shaped(nom,
  guilde, shape => …)` ; la pompe appelle la fonction une fois par `GatewaySessionShape` distincte.
  Ajoute à `GatewaySessionShape` tout paramètre d'`IDENTIFY` nouveau qui change un payload, et à
  `GatewaySessionShape.ShapingIntents` tout intent qui le change (la clé ne garde que ceux-là).
- **Forme partagée avec l'initial** : un payload que la session reçoit aussi à `IDENTIFY` (comme
  `GUILD_CREATE`) s'écrit par **une** fonction (`GuildDispatches.WriteGuildCreate`) appelée par la
  traduction et par `Identify`, depuis une projection de l'état (`GuildProjection`), jamais deux
  sérialisations.
- **Payloads `d`** : DTO internes + `GatewayJsonContext` (source-generated) ; l'enveloppe
  `{t, s, op, d}` vient de `GatewayFrames`, ne l'écris pas à la main.
- **Verrous** : verrou Gateway (`FakeGatewayServer.Gate`) **puis** verrou de l'état, jamais
  l'inverse. Sous `Gate` : ni `await`, ni appel à NetCord ou au test ; toute tâche complétée pour
  un tiers l'est avec `RunContinuationsAsynchronously`.
- **Close codes** : `CloseUnderLock(connection, code)` seulement ; libellés, destin de la session
  et règle de reconnexion de NetCord sont dans `GatewayCloseCodes`.

## 3. Clients et barrières côté test

Configuration des clients (ce que le fake remplace, ce qu'il garde) : `gateway.md` (« Fabriques »).
Barrières et leurs garanties : `gateway.md` (« Barrières »).

- `discord.CreateGatewayClient(new() { Intents = … })` / `CreateShardedGatewayClient(new() { TotalShardCount = 2 })`.
- Toute propriété ajoutée par NetCord à `GatewayClientConfiguration`,
  `ShardedGatewayClientConfiguration` ou `RestClientConfiguration` fait échouer
  `GatewayConfigurationTests` : l'ajouter à `GatewayClientFactory` puis à la liste du test.
- Gabarit : `await client.StartAsync(cancellationToken: ct)` → `await discord.Gateway.WaitForReadyAsync(client, ct)`
  → action (seed, REST) → `await discord.Gateway.FlushAsync(ct)` → assertions.
- **Toujours** passer `TestContext.Current.CancellationToken` : le fake n'a pas de délai de garde,
  et l'annulation décrit ce qui n'est pas au repos.
- Un handler qui se suspend vraiment continue après `FlushAsync` : attendre son propre
  `TaskCompletionSource`. Jamais `FlushAsync` depuis un handler (interblocage).
- `GatewayClient` est `IDisposable` seulement : `using var client = …`, déclaré **après**
  `await using var discord`.
- Pas d'event à part de l'état : un event se provoque par le seed ou le REST. Les commandes de
  test (`Disconnect`, `RequestReconnect`, `InvalidateSession`, `Dispatch`) et ce qui n'est pas
  livré : `gateway.md` (« À implémenter »).

## 4. Tests (`tests/Enx.NetCord.Testing.Tests/Gateway/`)

Liste des fichiers de tests : `gateway.md` (« Tests »). Vrai `GatewayClient` NetCord, pas de mock.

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

Pièges et conventions de test :

- **`Disconnect` de NetCord n'est pas couvert par la barrière** pour un close sans reconnexion
  (4004, 4010–4014) : il est levé de façon asynchrone. Observer `client.Disconnect` avec un
  `TaskCompletionSource` (helper `ObserveDisconnect` de `GatewayCloseCodeTests`) et
  `await tcs.Task.WaitAsync(Ct)`. Pour un close suivi d'une reconnexion, `WaitForReadyAsync` suffit.
- `LatencyUpdate` est levé à `READY` et `RESUMED` : s'y abonner **après** `WaitForReadyAsync` pour ne
  compter qu'un op 11. Un heartbeat se provoque sans minuteur par
  `client.SendMessageAsync("""{"op":1,"d":1}"""u8.ToArray())`.
- Un payload que NetCord n'envoie pas (opcode inconnu, JSON illisible, second `IDENTIFY`) passe par
  `client.SendMessageAsync(bytes)` **après** `READY` (NetCord attend `READY` avant tout envoi).
  Avant `IDENTIFY` (4003), ou pour une URI refusée : connexion brute via
  `GatewayTestSupport.OpenAsync(discord)`, en complément seulement.
- Comportement après un close (envoi permis, 4012 retenu) : `gateway.md` (« Connexion en
  mémoire ») ; `MaxConcurrency` explicite < nombre de shards = 5 s réelles par lot (« Fabriques »).
- Un client d'un autre fake ⇒ `ArgumentException` (reconnu par l'**instance** de son jeton).
- `session_id` est déterministe (numéro d'ordre de la session) : on peut l'asserter.
- **`s` après la poignée de main** : avec `GUILDS` (inclus dans les intents par défaut de NetCord),
  chaque guilde du bot sur le shard ajoute un `GUILD_CREATE` après `READY` (`s` 2, 3…). Un test qui
  compte les dispatchs lit `client.SequenceNumber` après `WaitForReadyAsync` comme point de départ,
  ou se passe de guilde, plutôt que de supposer `s = 1`.
- **Arrivée du bot** : `guild.Member(discord.ApplicationId)` publie `MemberAdded` **puis**
  `BotJoinedGuild` ; un test d'état qui draine les faits en voit deux.

## 5. Parité

`docs/parity/gateway.md` : ligne de l'event → `Fake`, `Tests`, `Notes` (champs non modélisés),
puis recalculer la ligne « Progression ». Les hypothèses de protocole d'UR-039 restent 🟡
« à confirmer (UR-039) » tant qu'elles ne sont pas alignées (tableau « Hypothèses et
observations » de `gateway.md`).
