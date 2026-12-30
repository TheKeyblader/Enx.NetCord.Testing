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

- **Traduction** : `Dispatch/GatewayDispatches.Translate(StateChange, botId)`, fonction **pure** du fait
  et de l'ID du bot (fait → zéro, un ou plusieurs `GatewayDispatch(EventName, GuildId, Data)`) ; un fichier
  `Dispatch/<Domaine>Dispatches.cs` par domaine, appelé depuis `Translate`. Un fait sur l'adhésion du bot
  lui-même se reconnaît par `botId` dans un garde de `switch` (`MemberRemoved removed when … == botId`),
  placé **avant** le cas général du même type. Ne relis **jamais**
  l'état pour traduire : le fait porte ce qu'il faut. S'il manque une donnée que le payload nomme
  (utilisateur d'un `member`, mentionnés, destinataires…), ajoute au fait une propriété `init` et
  remplis-la dans `FakeDiscordState.WithGatewayContextUnderLock` (`State/FakeDiscordState.GatewayContext.cs`),
  le seul point qui complète un fait mis en file pour la Gateway : ne touche pas aux opérations qui
  le publient (`state.md`, « Contexte Gateway d'un fait »).
- **Guilde du dispatch** : `GatewayDispatch.GuildId` décide l'adhésion, le shard **et** l'intent
  (guilde ou DM). Un dispatch qui part sans guilde (DM, group DM, message éphémère, `USER_UPDATE`) a
  `GuildId` nul, même si le fait a une guilde (éphémère : `guild_id` absent du `d` aussi).
- **Event adressé à l'application**, pas aux membres de la guilde (`INTERACTION_CREATE`) : garde `GuildId` pour le
  shard et pose `IgnoresMembership = true` ; sans cela, le filtre d'adhésion l'écarte dans une guilde sans le bot.
  À réserver à un event dont une source (docs, ADR) dit qu'il arrive hors des guildes du bot.
- **Exception d'un handler** (`gateway.md`, « Marque de flot » et « Journal du client ») : seule la traduction d'une
  interaction pose `GatewayDispatch.InteractionId`, que la frame porte jusqu'au handler ; n'attribue jamais rien d'après le
  JSON, le nom de l'event ou `connection.Session` (nulle dès qu'un close est en file). `FakeWebSocketConnection.ReceiveAsync`
  reste **non `async`** et pose la marque en premier : une méthode `async` la perdrait en sortant.
- **Ressource qui disparaît avec son parent** (invitations d'un salon) : elle publie son propre fait de suppression avant celui
  du parent, dans le même commit, depuis l'opération qui supprime (`DeleteInvitesOfChannelUnderLock` dans `DeleteChannel`),
  jamais depuis `RemoveChannelUnderLock`, qui ne publie rien. Exceptions fixées : pas de fait par message, départ d'un salon
  vocal après `ChannelDeleted`. Une **expiration** ne publie rien : un fait publié par une purge paresseuse partirait à un
  instant arbitraire.
- **Nouveau fait lié à un salon** (`State/FakeDiscordState.GatewayContext.cs`) : s'il dit ce qui se passe **dans** le salon
  (message, réaction, pin, saisie, vote…), ajoute-le à `ContentChannelOf` ; s'il porte le salon lui-même, à
  `IsBotAbsentChannelFactUnderLock`. Sinon il est dispatché au bot pour un salon privé sans lui (`ChannelEntity.BotAbsent` :
  sans guilde, il échappe au filtre d'adhésion) ou pour un salon de guilde qu'il ne voit pas. Exceptions : l'interaction et
  un message éphémère (`state.md`, « Salon privé sans le bot », dont le tableau des faits est à compléter aussi).
- **Opération qui publie un fait de salon de guilde, ou qui change ce que le bot voit** (rôle, rôles d'un membre, overwrite,
  parent, état vocal) : `using var view = TrackBotViewUnderLock(guildId);` (ou `TrackBotViewOfChannelUnderLock(channelId)`)
  **juste après** `lock (_gate)`. Sans lui, le fait part en clair même pour un salon non vu, et la perte ou le retour de la
  vue n'est pas annoncé (`state.md`, « Ce que la Gateway dit au bot »). Le suivi lance d'abord la passe d'archivage des fils ;
  une opération sur un fil seul n'en ouvre pas.
- **Nouveau fait lié à un fil** (`THREAD_*`) : une ligne dans `IsUnseenThreadFactUnderLock`, sinon il part pour un fil non vu.
  Publie-le tant que le fil est dans l'état (`ThreadDeleted` précède `RemoveChannelUnderLock`), et écris l'adhésion avant le
  fait qui l'annonce. La vue d'un fil n'a qu'une source, `ThreadAccessUnderLock` : ne la recalcule nulle part.
- **Event que les docs réservent à une permission** (`GUILD_AUDIT_LOG_ENTRY_CREATE`, `AUTO_MODERATION_*`…) : une ligne dans
  `IsWithheldFromBotUnderLock` (`State/FakeDiscordState.BotView.cs`), jamais un test dans la traduction, qui ne connaît pas les
  permissions. Un fait de ressource qui disparaît avec son salon se publie **avant** le retrait du salon, pour être jugé.
- **Event nouveau que l'état tait ou réserve** (`ContentChannelOf` ou `IsWithheldFromBotUnderLock`, ci-dessus) : ajoute aussi
  son nom à `PermissionNote` (`Assertions/GatewayFrameAssertionMessage.cs`), sinon l'échec d'un `ShouldHaveDispatched…` ne dit
  pas que le bot peut ne pas voir le salon ou manquer de la permission (`docs/technical/assertions.md`).
- **Tester ce que le bot ne voit pas** : `Seed.Guild("Test", botPermissions: 0)` ; sans cette option, le bot est
  administrateur et voit tout. Modèle : `ChannelVisibilityTests` (`DispatchesOfAsync` : les dispatchs d'un geste, dans l'ordre).
- **Filtres** : n'en réimplémente aucun dans une traduction ; ils s'appliquent en un seul endroit
  de la pompe (`ProcessFactUnderLock`). Pour l'intent, ajoute l'event à la table `EventIntents`
  (`RequiredFor(nom, inGuild, concernsCurrentUser)` : intent de guilde ou de DM selon `GuildId`), jamais un
  test d'intent dans la traduction. La table contient déjà toute la « List of Intents » des docs
  (`EventIntentsTests` la compare à la liste transcrite : la mettre à jour avec elle après un `/parity/sync`). Un
  event dont l'intent dépend de **qui** il concerne (`GUILD_MEMBER_UPDATE` du bot, sans `GUILD_MEMBERS`) : la
  traduction pose `ConcernsCurrentUser = true` sur le dispatch, `EventIntents` en tire la règle.
- **Lis le `case "EVENT"` de NetCord avant de figer un `d`** : NetCord peut exiger un champ que les docs
  ne listent pas (`GetGuildId(data)` lit `guild_id`, dans `GUILD_UPDATE` par exemple). Un champ manquant
  lève dans le traitement de NetCord, qui l'avale : le handler n'est pas appelé et le cache ne bouge pas,
  sans autre symptôme côté test. Ajoute le champ, note l'hypothèse dans `gateway.md` et propose un point
  utilisateur.
- **La référence `netcord` suit `main`**, en avance sur le paquet de `Directory.Packages.props` (`Platform.VR` n'existe que
  là) : un membre de NetCord qu'un payload ou un test doit atteindre se vérifie en compilant contre le paquet.
- **`d` qui dépend de la session** (intents, `large_threshold`…) : `GatewayDispatch.Shaped(nom,
  guilde, shape => …)` ; la pompe appelle la fonction une fois par `GatewaySessionShape` distincte.
  Ajoute à `GatewaySessionShape` tout paramètre d'`IDENTIFY` nouveau qui change un payload, et à
  `GatewaySessionShape.ShapingIntents` tout intent qui le change (la clé ne garde que ceux-là). Un event qu'une session reçoit
  sans l'intent parce qu'il concerne le bot, mais qui nomme d'autres membres, demande les deux : `ConcernsCurrentUser` **et**
  `Shaped`, qui ne laisse que le bot sans l'intent (modèle : `ThreadDispatches.MembersUpdateOf`).
- **Contenu de message** (`MESSAGE_CONTENT`) : un `d` qui porte un message passe par
  `MessageContentAccess.WithoutIntent(message, botId)` ; s'il rend la même instance, le `d` est commun, sinon
  `Shaped` choisit d'après `shape.Intents` (modèle : `MessageDispatches.Of`). Ne recopie pas les exceptions
  (`gateway.md`, « `MESSAGE_CONTENT` »).
- **Forme partagée avec l'initial** : un payload que la session reçoit aussi à `IDENTIFY` (comme
  `GUILD_CREATE`) s'écrit par **une** fonction (`GuildDispatches.WriteGuildCreate`) appelée par la
  traduction et par `Identify`, depuis une projection de l'état (`GuildProjection`), jamais deux
  sérialisations.
- **Payloads `d`** : DTO internes + `GatewayJsonContext` (source-generated,
  `Dispatch/DispatchPayloads.cs`) ; l'enveloppe `{t, s, op, d}` vient de `GatewayFrames`, ne l'écris
  pas à la main. Aucune racine de ce contexte n'est un DTO de `Serialization/` (garde `JsonContextTests`).
  Un `d` qui est une ressource REST (salon, message, utilisateur) réutilise le DTO et le
  `*Wire` de la route REST ; s'il faut des champs en plus (`guild_id`, `member` partiel…), sérialise le
  DTO puis `DispatchJson.CopyProperties(writer, json, exclus…)` et ajoute les champs (exemple :
  `MessageDispatches.WriteMessage`), jamais une seconde projection. Un champ facultatif (`guild_id?`)
  est omis (`JsonIgnore WhenWritingNull`) ; un champ nullable documenté (`last_pin_timestamp`
  de `CHANNEL_PINS_UPDATE`) est écrit `null`. Le même champ d'un objet salon est omis, sauf dans
  `GUILD_CREATE`, où il est `null` pour un salon entièrement dépinglé (UR-142) : une ressource peut donc
  différer d'un event à l'autre. Un tel écart s'écrit dans la traduction de l'event
  (`GuildDispatches.WriteChannel`), pas dans le DTO REST partagé.
- **Verrous** : verrou Gateway (`FakeGatewayServer.Gate`) **puis** verrou de l'état, jamais
  l'inverse. Sous `Gate` : ni `await`, ni appel à NetCord ou au test ; toute tâche complétée pour
  un tiers l'est avec `RunContinuationsAsynchronously`.
- **Commande du client** (op 3, 4, 8…) : un `record` avec `Read(JsonElement)` dans `GatewayClientMessages.cs`, `null`
  si le `d` est mal formé (le serveur ferme alors en 4001), puis un cas de `ProcessSessionCommand`. Lis les champs avec
  `TryGetValue` (un `null` vaut une absence : NetCord écrit tous les champs), `TryGetSnowflake`, `TryGetFlag`, jamais un
  `Get…` de `JsonElement`, qui lève dans l'envoi de NetCord. Teste `session.OwnsGuild(guildId)`, appelle l'état en
  `StateCaller.Bot`, et ignore son refus. La session peut être nulle (connexion dépossédée) : contrôle la forme du `d`, puis
  ne fais rien. `IDENTIFY` et `RESUME` font exception au 4001 : un champ illisible y donne op 9, 4010 ou 4013
  (`gateway.md`, « `IDENTIFY` » et « `RESUME` »).
- **Réponse à une seule session** (`GUILD_MEMBERS_CHUNK`) : pas un fait. `PumpUnderLock()`, puis
  `DispatchUnderLock(session, nom, d)`, qui numérote, conserve et met en file.
- **Fin de session** : `EndSessionUnderLock(session)`, jamais `session.End()` seul, qui laisserait l'état vocal.
- **Close codes** : `CloseUnderLock(connection, code)` seulement ; libellés, destin de la session
  et règle de reconnexion de NetCord sont dans `GatewayCloseCodes`.

## 3. Clients et barrières côté test

Configuration des clients (ce que le fake remplace, ce qu'il garde) : `gateway.md` (« Fabriques »).
Barrières et leurs garanties : `gateway.md` (« Barrières »).

- `discord.CreateGatewayClient(new() { Intents = … })` / `CreateShardedGatewayClient(new() { TotalShardCount = 2 })` ;
  un client shardé prend ses intents par `IntentsFactory = _ => …` (pas de propriété `Intents`).
- Toute propriété ajoutée par NetCord à `GatewayClientConfiguration`,
  `ShardedGatewayClientConfiguration` ou `RestClientConfiguration` fait échouer
  `GatewayConfigurationTests` : l'ajouter à `Rest/RestClientFactory` pour `RestClientConfiguration`, à
  `GatewayClientFactory` pour les deux autres, puis à la liste du test.
- Gabarit : `await client.StartAsync(cancellationToken: ct)` → `await discord.Gateway.WaitForReadyAsync(client, ct)`
  → action (seed, REST) → `await discord.Gateway.FlushAsync(ct)` → assertions.
- **Toujours** passer `TestContext.Current.CancellationToken` : le fake n'a pas de délai de garde,
  et l'annulation décrit ce qui n'est pas au repos.
- Un handler qui se suspend vraiment continue après `FlushAsync` : attendre son propre
  `TaskCompletionSource`. Jamais `FlushAsync` depuis un handler : bloquer dessus
  interbloque, l'attendre sort le handler de la barrière en cours (`gateway.md`, « Barrières »).
- `GatewayClient` est `IDisposable` seulement : `using var client = …`, déclaré **après**
  `await using var discord`.
- Un event que l'état modélise se provoque par le seed ou le REST. `discord.Gateway.Dispatch(nom, json, guildId)` ne sert
  qu'aux autres (`gateway.md`, « `Dispatch` ») : passe `guildId` **et** écris `guild_id` dans le JSON (l'un ne déduit pas
  l'autre), et demande l'intent de l'event, sinon il est filtré sans erreur. Il ne prouve **aucune** ligne d'event de la
  matrice, le `d` venant du test : jamais de `[Parity("<EVENT>")]` ni de promotion sur un test qui l'emploie. Quand tu
  livres la traduction d'un event, remplace les `Dispatch` des tests qui le simulaient par le vrai geste ; ceux de
  `GatewayDispatchCommandTests`, qui testent la commande elle-même (filtre d'intents par nom), restent.
- **Commandes de test** (`gateway.md`, « Commandes de test ») : `discord.Gateway.Disconnect(code, client)`,
  `RequestReconnect(client)`, `InvalidateSession(resumable, client)` ; sans `client`, toutes les sessions prêtes ; un
  shard se vise par `sharded[1]`. Synchrones, sans barrière : `await FlushAsync(ct)` (ou `WaitForReadyAsync`) après
  **chacune**, avant une assertion ou une autre commande, et avant un `Dispose` ou un `Abort` sans `CloseAsync`. `CloseAsync`
  est permis à tout moment, handlers `Disconnect` et `Close` compris, sauf avec une `ReconnectStrategy` de l'appelant : le
  `FlushAsync` suivant bloque alors (`gateway.md`, « Limites de la barrière »). Un test de reconnexion porte
  `[Fact(Timeout = 30_000)]`, pour qu'une régression échoue au lieu de pendre ; xUnit n'affiche alors que « Test execution
  timed out ». Pour obtenir le motif de la barrière, passe-lui un jeton annulé avant ce délai, ou déjà annulé
  (`GatewayReconnectBarrierTests.BusyAsync`).
- **Ajouter une commande** : une méthode de `FakeGatewayServer` qui passe par `ForEachTargetedSession` (pompe, panne,
  cible, refus déjà faits), ou au moins par `PrepareCommandUnderLock` (fake fermé, pompe, panne) si elle ne vise pas un
  client ; ne lis `client.SessionId` ou tout autre membre de NetCord qu'**avant** `Gate`
  (`GatewayCommandTarget`). Si NetCord doit rouvrir une connexion, appelle `Provider.ExpectReconnect` **avant** de
  mettre la frame en file, sinon la barrière croit la Gateway au repos entre les deux connexions.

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

Couvrir aussi : event **non** reçu sans l'intent (de guilde **et** de DM quand l'event a les deux) ;
mauvais shard ⇒ non reçu (IDs de guilde explicites :
`(ms << 22)`, la milliseconde fixe le shard, cf. `ShardedGatewayClientTests`) ; DM ⇒ shard 0.

Pièges et conventions de test :

- **Shards** : la formule vit dans `FakeGatewaySession.IsOnShard`, ne la réécris pas. `ShardRange` exige `TotalShardCount`
  (NetCord lève sinon). « Sur ce shard **et aucun autre** » se lit dans le journal des frames : filtrer
  `discord.GatewayServer.Frames.Snapshot()` par `SessionId` de chaque shard et par `d.guild_id`
  (`ShardedGatewayClientTests.Dispatches_ThreeShards_…` ; ajouter un event de guilde nouveau à sa liste).
- **Lire le `content` d'un tiers en guilde exige `GatewayIntents.MessageContent`**, que les intents par défaut de
  NetCord n'ont pas : sans lui, le message arrive avec un contenu vide (sauf message du bot, DM, mention du
  bot…). Un test qui lit ce contenu demande l'intent ; n'affaiblis pas l'assertion.
- **`Disconnect` de NetCord n'est pas couvert par la barrière** pour un close sans reconnexion
  (4004, 4010–4014) : il est levé de façon asynchrone. Observer `client.Disconnect` avec un
  `TaskCompletionSource` (helper `GatewayTestSupport.ObserveDisconnect`) et
  `await tcs.Task.WaitAsync(Ct)`. Pour un close suivi d'une reconnexion, `WaitForReadyAsync` suffit. Un op 7 lève
  `Close` puis `Resume`, jamais `Disconnect`.
- **Event manqué, à coup sûr** : tenir `discord.GatewayServer.Gate` (`lock`) autour de la commande et du geste du seed
  qui la suit ; sans cela, la reprise peut précéder le geste, et l'event arriver en direct. **Envoi qui croise un
  close** : appeler `Disconnect` puis envoyer depuis un handler, où NetCord ne lit pas. Modèles : `GatewayCommandTests`.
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
- **`RESUME` d'une session vivante** : il la **transfère** (`gateway.md`, « `RESUME` »). `second.ResumeAsync(first.SessionId!,
  seq)` fait perdre les events au premier client, que `WaitForReadyAsync(first)` dit pourtant prêt (la vérification suit la
  session) : asserter ce que chacun reçoit, ou le `ConnectionNumber` des frames du journal. Un `RESUME` écrit à la main :
  `GatewayTestSupport.ResumeAsync` / `ResumeJson`. Envoyé par `SendMessageAsync` d'un client déjà connecté, il transfère
  aussi, mais le `SessionId` de ce client reste l'ancien : attendre par `FlushAsync`, pas par `WaitForReadyAsync`.
- **`s` après la poignée de main** : avec `GUILDS` (inclus dans les intents par défaut de NetCord),
  chaque guilde du bot sur le shard ajoute un `GUILD_CREATE` après `READY` (`s` 2, 3…). Un test qui
  compte les dispatchs lit `client.SequenceNumber` après `WaitForReadyAsync` comme point de départ,
  ou se passe de guilde, plutôt que de supposer `s = 1`.
- **Arrivée du bot** : `guild.Member(discord.ApplicationId)` publie `MemberAdded` **puis**
  `BotJoinedGuild` ; un test d'état qui draine les faits en voit deux.
- **Forme brute d'un `d`** (noms de champs, `null` écrit ou omis, format d'horodatage) : session brute
  `DispatchTestSupport.IdentifyRawAsync(discord, intents)` puis `ReceiveDispatchAsync(connection, "EVENT")`
  (saute les autres frames), le geste passant par `discord.CreateRestClient()` ou le seed. **Pas de
  `FlushAsync`** tant qu'une connexion brute a des frames non lues : la barrière la compte comme occupée et
  attendrait jusqu'à l'annulation. Le comportement côté NetCord (handler, cache) se teste, lui, avec le vrai
  client.
- **Ce qui a transité** (ordre, opcodes, events, `d`, closes, rejeu, session) : `discord.Recorded.GatewayFrames`, la
  projection publique du journal (`gateway.md`, « Projection publique »), utilisable avec le vrai client et sans connexion
  brute, après `FlushAsync`. Tout `token` y est masqué, et NetCord écrit les IDs de ses commandes en nombres
  (`Data.guild_id` d'un op 8 : `GetUInt64`, pas `GetString`). Pour affirmer qu'un event est parti ou que le bot a envoyé
  une commande, préférer au LINQ `frames.ShouldHaveDispatched…("MESSAGE_CREATE")` et
  `frames.ShouldHaveSent…(GatewayOpcode.RequestGuildUsers)`, après `FlushAsync` elles aussi
  ([`assertions.md`](../../../docs/technical/assertions.md), « Assertions sur les frames Gateway »). Pour `s`, les octets bruts (`Json`, `ReadPayload()` :
  l'enveloppe entière) ou le libellé d'un close, lire le journal interne, `discord.GatewayServer.Frames.Snapshot()`. Toute
  frame du fake y entre par `EnqueueUnderLock` : n'écris jamais dans la file autrement. Un rejeu passe `replay: true`.
- **Seed et compteurs** : depuis M3-03A, les gestes du seed sur les messages (message, pin, réaction)
  produisent des dispatchs ; depuis M3-03B, ceux sur les membres, rôles et bans aussi (`guild.Member`,
  `guild.Role`, `guild.Ban`, `guild.RemoveMember`) ; un test qui compte `SequenceNumber` en tient compte (cf.
  `GatewayPumpTests`). Les intents par défaut de NetCord (`AllNonPrivileged`) excluent `GuildUsers` : sans
  intent explicite, aucun `GUILD_MEMBER_*` d'un tiers n'arrive.
- **Suppression d'un rôle porté** : un `GUILD_MEMBER_UPDATE` par porteur part avant le `GUILD_ROLE_DELETE` (celui du bot
  même sans `GuildUsers`) ; un test qui compte les dispatchs en tient compte, sans figer l'ordre entre porteurs.
- **Intents vides** : `GatewayIntents` n'a pas de `None` et `Intents = default` vaut `null`, donc les intents
  par défaut de NetCord ; une session sans aucun intent s'écrit `Intents = (GatewayIntents)0`.
- **Vocal** : `client.UpdateVoiceStateAsync(new(guildId, channelId))`, jamais `JoinVoiceChannelAsync` sans `timeProvider`
  virtuel : il attend un `VOICE_SERVER_UPDATE` que le fake n'envoie pas de lui-même, 5 s réelles (l'envoyer par
  `Dispatch` après l'appel : `GatewayDispatchCommandTests`). Un tiers en vocal :
  `voice.Join(userId, options)`, `voice.Leave(userId)`, `guild.SetMemberMute`/`SetMemberDeaf` (en vocal seulement ; modèle :
  `SeedVoiceGatewayTests`), qui déplacent ou déconnectent aussi le bot une fois entré par son op 4.
  `discord.State.SetVoiceState(StateCaller.Fixture, …)` est réservé aux tests de cette opération.
- **Réaction avec un emoji personnalisé** : semer l'emoji d'abord (`guild.Emoji("wave", id: …, options: new() { Animated = true })`
  ou `discord.Seed.ApplicationEmoji`), et avant l'`IDENTIFY` pour qu'il soit dans le cache de NetCord si la session n'a pas
  l'intent `GuildEmojisAndStickers` (avec lui, `GUILD_EMOJIS_UPDATE` l'y met) ; sans emoji semé, le `PUT` rend 400
  `10014` et le seed lève. Le nom écrit dans `name:id` ne compte pas : le `d` porte celui de l'emoji semé, ou `null` dans
  `_ADD` et `_REMOVE` s'il a été supprimé depuis.
- **Emoji ou sticker après `READY`** : chaque `guild.Emoji` ou `guild.Sticker` dispatche la liste complète sous
  `GatewayIntents.GuildEmojisAndStickers`, inclus dans les intents par défaut de NetCord ; un test qui compte
  `SequenceNumber` en tient compte. `ApplicationEmoji` ne dispatche rien.
- **Webhook créé, modifié ou supprimé** : un `WEBHOOKS_UPDATE` sous `GatewayIntents.GuildWebhooks`, inclus dans les intents par
  défaut de NetCord (deux pour un déplacement) ; un test qui compte `SequenceNumber` en tient compte. Pour un event que le fake
  ne produit pas, `GUILD_INTEGRATIONS_UPDATE` sert d'exemple aux tests de `Dispatch`.
- **Invitation** : `channel.Invite(inviterId, options)` dispatche `INVITE_CREATE` (`uses` toujours 0, quel que soit
  `SeededInviteOptions.Uses`), `guild.DeleteInvite(code)` un `INVITE_DELETE`, sous `GatewayIntents.GuildInvites`, inclus dans les
  intents par défaut de NetCord. L'adhésion qui prend la dernière utilisation (`SeededMemberOptions.InviteCode`) dispatche
  `INVITE_DELETE` puis `GUILD_MEMBER_ADD`, ce dernier sous `GuildUsers` seulement ; un test qui compte `SequenceNumber` en tient
  compte. Modèle : `SeedInviteGatewayTests`.
- **Fil** : `channel.Thread(…)` dispatche `THREAD_CREATE` sous `GUILDS`, le `THREAD_MEMBERS_UPDATE` de son créateur sous
  `GuildUsers` seulement, puis le `MESSAGE_CREATE` du message système ; l'entrée du bot, un `THREAD_CREATE` de plus. Un test
  qui compte `SequenceNumber` en tient compte. Un fil que le bot ne voit pas ne dispatche rien (parent non vu, ou fil privé
  sans être membre ni avoir `MANAGE_THREADS`) ; l'administrateur que le seed crée par défaut voit tout. Rendre un salon au
  bot, ou lui donner `MANAGE_THREADS`, ajoute un `THREAD_LIST_SYNC` en dernier, même sans aucun fil (`gateway.md`,
  « Fils »). L'archivage est paresseux : après `clock.Advance(…)`, lire le fil (`GetChannelAsync`) **avant** `FlushAsync`,
  sinon aucun `THREAD_UPDATE` ne part. Modèle : `ThreadDispatchTests` (`FramesOfAsync`).
- **Sondage** : `channel.Vote(messageId, answerId, userId)` et `RemoveVote` dispatchent `MESSAGE_POLL_VOTE_ADD`/`_REMOVE`
  sous `GuildMessagePolls` ou `DirectMessagePolls`, inclus dans les intents par défaut de NetCord, sans `MESSAGE_UPDATE` ;
  sondage à choix unique : `RemoveVote` avant de voter autrement. La fin (`EndPoll`, route `expire`, échéance) dispatche un
  `MESSAGE_UPDATE` puis un `MESSAGE_CREATE` de type 46. L'échéance est paresseuse, comme l'archivage d'un fil : après
  `clock.Advance(…)`, une opération REST ou du seed **avant** `FlushAsync`. Modèle : `PollDispatchTests`.
- **Événement planifié et scène** : les gestes `ScheduledEvent`, `StartScheduledEvent`, `SubscribeToScheduledEvent`… dispatchent
  `GUILD_SCHEDULED_EVENT_*` sous `GuildScheduledEvents`, `OpenStage` et `CloseStage` `STAGE_INSTANCE_*` sous `Guilds`, inclus
  dans les intents par défaut de NetCord. Démarrer ou terminer un événement de stage donne deux dispatchs, la scène d'abord ;
  dans un salon non vu, celui de la scène seul : ne les suppose jamais par paires. Échéance d'un événement externe
  paresseuse, comme celle d'un sondage. Modèles : `ScheduledEventDispatchTests`, `StageInstanceDispatchTests`.
- **Auto-modération** : `AUTO_MODERATION_RULE_*` sous `AutoModerationConfiguration`, l'exécution sous
  `AutoModerationExecution`, inclus dans les intents par défaut de NetCord, réservés à `MANAGE_GUILD` par l'état. Seul
  `TriggerAutoModeration` déclenche une règle. Pour voir tout ce qu'elle fait, ajoute `GuildMessages` (message, alerte),
  `GuildUsers` (timeout) et `MessageContent` (`content`, `matched_content`, `embeds` de l'alerte). Un `d` qui n'est pas un
  message mais dont des champs exigent `MESSAGE_CONTENT` choisit entre deux formes dans `Shaped`, sauf si le
  contenu nomme le bot (`MessageContentAccess.NamesInContent(texte, botId)`) : `d` commun, entier. Modèles :
  `AutoModerationDispatches.ExecutionOf`, `AutoModerationDispatchTests`.
- **Journal d'audit** : `GUILD_AUDIT_LOG_ENTRY_CREATE` suit les dispatchs du geste, sous `GuildModeration`, inclus dans les
  intents par défaut de NetCord, réservé à `VIEW_AUDIT_LOG` par l'état. En donnent un, par le bot : expulsion, ban et
  levée de ban, modification d'un membre (une entrée par action : 24, 25, puis 26 ou 27), suppression du message d'un
  autre, `bulk-delete`, pin et retrait d'un pin, et toute écriture effective sur la guilde, un salon (sauf la
  `position` seule d'un `PATCH` de salon ; rien pour un group DM), un overwrite, un rôle ou des positions, une invitation,
  un webhook (sauf par son jeton), un emoji ou un sticker de guilde, un fil (sauf ses membres et son archivage par
  l'horloge). L'entrée précède les `CHANNEL_UPDATE` et le `THREAD_LIST_SYNC` que la vue ajoute ; le geste qui retire
  `VIEW_AUDIT_LOG` au bot ne lui est pas annoncé. Un geste du seed, seulement s'il nomme son modérateur
  (`guild.Ban(alice, "spam", moderator)`) ; `Pin` et `Invite` nomment toujours leur auteur. Un test qui compte les frames d'un geste
  journalisé en voit donc une de plus, sauf fusion : une action à `count` répétée (même auteur, cible et salon, moins de
  5 minutes) n'envoie rien de nouveau.
  L'entrée est l'objet de la route recopié : un champ ajouté à `AuditLogWire.ToEntry` arrive dans l'event sans rien
  changer ici. Modèles : `AuditLogDispatches`, `AuditLogDispatchTests`.
- **Présence d'un tiers** : `discord.Seed.SetPresence(userId, UserStatusType.Online, new() { Activities = …, Platforms = … })`,
  avec `GatewayIntents.GuildPresences` (absent des intents par défaut de NetCord) ; une présence identique ne dispatche rien,
  et l'arrivée d'un membre en ligne non plus. `presence.User` n'a que son `Id`.
- **Départ du bot** : `LeaveGuildAsync` ou `guild.RemoveMember(discord.ApplicationId)` ⇒ `GUILD_DELETE` puis le
  `GUILD_MEMBER_REMOVE` du bot, puis plus rien de la guilde ; une guilde dont le bot est propriétaire est refusée
  (prendre le défaut du seed).
- **Message éphémère** : le provoquer par `discord.Interactions.SlashCommand(...).ExecuteAsync(i =>
  i.SendResponseAsync(InteractionCallback.Message(new() { Flags = MessageFlags.Ephemeral, … })))` ; il
  n'arrive qu'avec `DIRECT_MESSAGES`, sans `guild_id`, sur le shard 0.
- **Interaction par la Gateway** : dans un test de `Gateway/`,
  `discord.Interactions.Materialize(request, InteractionDelivery.Gateway)` committe et rend la création et le payload
  attendu, à comparer au `d` de la frame ; `ExecuteAsync` (voie directe) ne dispatche rien.
- **Handler qui lève** : l'exception d'un handler d'interaction se lit dans
  `discord.State.GetInteractionOutcome(id, out var changed)!.HandlerFaults` ; si le handler s'est suspendu, attendre `changed` et
  relire (`InteractionHandlerFaultTests.WaitForFaultsAsync`). Celle d'un autre event ne va qu'au journal de l'appelant
  (`Logger`), qui reçoit aussi les erreurs de NetCord lui-même (reconnexion impossible après `DisposeAsync`) : filtrer par type
  avant de compter.

## 5. Parité

`docs/parity/gateway.md` : ligne de l'event → `Fake`, `Tests`, `Notes` (champs non modélisés),
puis recalculer la ligne « Progression ». Le protocole de session suit l'observé d'UR-039 ; ce qui
l'étend sans avoir été vu reste « à confirmer » (tableau « Hypothèses et observations » de
`gateway.md`), porté par **une** ligne de la matrice, que les autres citent.
