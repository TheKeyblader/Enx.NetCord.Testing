# Harnais NetCord.Services — conception interne

> Domaine : `src/Enx.NetCord.Testing.Services/**`. Tenu par l'`interactions-implementer`
> ([règles](README.md)). Le « pourquoi » est dans l'[ADR 0008](../adr/0008-services-harness.md) ; le
> cœur qu'il compose (requêtes, `InteractionResult`, règles) dans
> [`interactions.md`](interactions.md) et l'[ADR 0007](../adr/0007-interaction-model.md).
>
> **Livré : M2-08** (commandes d'application, autocomplétion, DI, enregistrement), **M2-09**
> (composants et modals), **M2-14E** (assertions sur `ServiceExecutionResult`,
> [amendement 12C de l'ADR 0012](../adr/0012-agnostic-assertions.md#amendement-12c--assertions-sur-serviceexecutionresult))
> **et M3-09** (client connecté, commandes texte, interaction par dispatch,
> [amendement 08B de l'ADR 0008](../adr/0008-services-harness.md#amendement-08b--client-connecté-commandes-texte-interaction-par-dispatch)).
> L'API publique livrée est celle de l'ADR 0008 et de ces deux amendements, au complet.

## Dépendances et préalables

- Package : `Enx.NetCord.Testing`, `NetCord.Services`, `Microsoft.Extensions.DependencyInjection.Abstractions`
  (seule ; ni le conteneur, ni un framework de test), version centrale dans `Directory.Packages.props`.
- Pas d'`InternalsVisibleTo` depuis le cœur : le harnais n'utilise que l'API publique (`FakeDiscord.CreateGatewayClient`,
  `CreateRestClient`, `ApplicationId`, `InteractionRequest.ExecuteAsync`, `InteractionExecutionOptions` ; client
  connecté : `Gateway.WaitForReadyAsync`, `Gateway.FlushAsync`, `InteractionRequest.DispatchAsync`,
  `Interactions.GetResult`).
- **M2-07** (livré) : les `PUT` de commandes rendent les commandes dans l'ordre reçu (NetCord associe
  la réponse par position). **M2-10** (livré) : `context.Guild` en transport `Gateway` ; **M2-11**
  (livré) : les requêtes sont validées contre les commandes enregistrées (« Enregistrement des commandes »).

## Seams de NetCord vérifiés

`NetCord.Services` du paquet `1.0.0-beta.30` = `bb5f4e13` (aucun écart avec `main` @ `92e737c` sous
`NetCord.Services/`) :

| Seam | Détail utile |
| --- | --- |
| `ApplicationCommandService<TContext>`, variante `<TContext, TAutocompleteContext>` | constructeur public à configuration facultative ; `ExecuteAsync(context, serviceProvider?)` rend un `ValueTask<IExecutionResult>` et **attrape toute exception** en `ExecutionExceptionResult` ; `ExecuteAutocompleteAsync` n'existe que sur la variante à deux paramètres |
| `ComponentInteractionService<TContext>` | constructeur public à configuration facultative ; `ExecuteAsync(context, serviceProvider?)` attrape toute exception ; trouve le handler par `Interaction.Data.CustomId` jusqu'au `ParameterSeparator` (`:` par défaut), lit le reste en paramètres ; `custom_id` inconnu ⇒ `NotFoundResult.ComponentInteraction` ; rien à enregistrer auprès de Discord |
| `CommandService<TContext>` | `ExecuteAsync(ReadOnlyMemory<char> command, context, serviceProvider?)` : texte **sans** préfixe, attrape toute exception ; nom inconnu ⇒ `NotFoundResult` ; le préfixe n'existe que dans `NetCord.Hosting.Services` |
| `CommandContext(Message, GatewayClient)` | `Guild` et `Channel` viennent du cache du client : vides sans client connecté |
| `GatewayClient.MessageCreate`, `InteractionCreate` | events `Func<T, ValueTask>` ; NetCord appelle les handlers de façon synchrone **avant** de relire le WebSocket ; une exception est journalisée, jamais propagée |
| `CommandHandler` et `CommandServiceOptions<TContext>` de `NetCord.Hosting.Services` (non référencés, modèle du préfixe) | un scope, puis `Prefix` (`!message.Author.IsBot && message.Content.StartsWith(prefix)`), `Prefixes`, `GetPrefixLengthAsync(message, client, services)` (négatif ⇒ ignoré) ou `GetCommandTextAsync` ; `PreExecutionHandler` avant, `ResultHandler` après |
| `CommandTypeReaderExceptionResult` | un `IFailResult` qui porte une `Exception` sans être un `IExceptionResult` : il atteint `Execution` ; celle d'un `CommandTypeParser` est réduite à son message par NetCord (`ToTypeReaderResult`, interne) |
| `GatewayClientConfiguration.Intents` | nullable, défaut `AllNonPrivileged` (sans `MessageContent`) |
| `AddModule<T>()` | porte `DynamicallyAccessedMembers` ; `AddModules(Assembly)` porte `RequiresUnreferencedCode` ; **le harnais n'en appelle aucun** |
| `ApplicationCommandServiceManager` | `AddService(IApplicationCommandService)` puis `RegisterCommandsAsync(client, applicationId, guildId?, properties?, ct)` : écarte les commandes `Register = false`, un seul `BulkOverwriteGlobalApplicationCommandsAsync` ou `BulkOverwriteGuildApplicationCommandsAsync`. `CreateCommandsAsync` n'existe pas à ce SHA |
| `IExecutionResult`, `IFailResult`, `IExceptionResult` | publics ; `SuccessResult` interne : un succès est `is not IFailResult`. `PreconditionExceptionResult` et `ExecutionExceptionResult` sont des `IExceptionResult` ; `SlashCommandTypeReaderExceptionResult` porte une `Exception` **sans** l'être |
| contextes | constructeur `(interaction, client)` : `GatewayClient` pour `ApplicationCommandContext`, `SlashCommandContext`, `ButtonInteractionContext`…, `RestClient` pour leurs jumeaux `Http…` ; `AutocompleteInteraction` n'hérite pas d'`ApplicationCommandInteraction` ; les `Base…Context` de composants n'ont pas de client |
| interactions de composants | `ComponentInteraction` ⊃ `MessageComponentInteraction` (⊃ `ButtonInteraction`, `StringMenuInteraction`, `EntityMenuInteraction` ⊃ `UserMenu…`, `RoleMenu…`, `MentionableMenu…`, `ChannelMenu…`) et `ModalInteraction` ; disjointes des `ApplicationCommandInteraction` et de l'`AutocompleteInteraction` |
| DI | `NetCord.Services` ne connaît que `IServiceProvider` ; le module est instancié à chaque exécution et résout ses paramètres de constructeur dans le provider reçu |

## Fichiers et types

| Fichier | Rôle |
| --- | --- |
| `FakeDiscordServicesExtensions.cs` | `discord.Services()` (namespace `Enx.NetCord.Testing`) : un builder neuf, sans toucher au fake |
| `FakeDiscordServicesBuilder.cs` | collecte les services (`ServiceRegistration`) : `AddApplicationCommands`, `AddHttpApplicationCommands`, `AddComponentInteractions`, `AddHttpComponentInteractions` ; `AddCommands` (quatre surcharges), `ConnectGateway` ; `UseServices`, `RegisterCommandsInGuild`, `BuildAsync` |
| `FakeDiscordServices.cs` | `ExecuteAsync` (exécution directe ou dispatch ; routage, scope, relance), `WaitForCommandAsync`, les deux handlers Gateway, `DisposeAsync` |
| `ServiceExecutionResult.cs` | `Execution` + `Interaction` ; constructeur interne ; la remarque XML d'`Execution` renvoie aux assertions |
| `TextCommandResult.cs` | `MessageId` + `Execution` ; constructeur interne |
| `Assertions/TextCommandResultAssertions.cs` | public, statique, namespace `Enx.NetCord.Testing` : les trois mêmes méthodes sur `TextCommandResult` |
| `Assertions/ServiceExecutionResultAssertions.cs` | public, statique, namespace `Enx.NetCord.Testing` (comme `FakeDiscordServicesExtensions`) : `ShouldHaveSucceeded`, `ShouldHaveFailed`, `ShouldHaveFailed<TFailResult>` (voir « Assertions sur `ServiceExecutionResult` ») |
| `Internal/ExecutionVerdict.cs` | les règles communes aux deux classes d'assertions : `EnsureSucceeded`, `EnsureFailed<TFailResult>` |
| `Internal/ServiceExecutionAssertionMessage.cs` | `internal`, statique : `Build` (message d'échec), `CarriedException` (exception d'un type reader), `TypeName`, `Shorten` |
| `Internal/TextCommandRegistration.cs` | le service de commandes texte : `Description`, préfixe (`PrefixOf`, chaîne ou fonction, délégué `TextCommandPrefix`), `KnownContext`, `RunAsync` |
| `Internal/ExecutionJournal.cs` | exécutions lancées par un event, par ID (`TryBegin`, `Find`, `Remove`), et leur issue `ExecutionOutcome` (`Completed`, `Threw`, `Ignored`) |
| `Internal/ServiceRegistration.cs` | un service inscrit : `Family` (`ServiceFamily`), `Transport`, `InteractionType`, `Description`, `Execute` et `ExecuteAutocomplete` (délégués `ServiceExecutor`), `CommandService` (à enregistrer, `null` pour les composants) ; `Accepts`, `Overlaps`, fabriques `ForApplicationCommands<TInteraction, TContext>` et `ForComponentInteractions<TInteraction, TContext>` |
| `Internal/KnownContexts.cs` | tables des contextes NetCord, `ApplicationCommands(service)` et `ComponentInteractions(service)` : `typeof(TContext)` → registration, ou `null` |
| `Internal/HarnessClients.cs` | le client possédé : `Gateway` et/ou `Rest` ; `Create`, `ConnectAsync`, `CloseAsync`, `IsConnected`, `Intents` (intents effectifs, pour les messages) |

## Cycle de vie

- Le builder ne sert qu'une fois : après `BuildAsync`, tout appel (`Add…`, `ConnectGateway`, `UseServices`,
  `RegisterCommandsInGuild`, `BuildAsync`) lève `InvalidOperationException` ; sans service, `BuildAsync`
  lève `InvalidOperationException` (« No service was added to the harness; add one with
  AddApplicationCommands, AddComponentInteractions or AddCommands. ») sans rien envoyer (et le builder reste utilisable).
- `BuildAsync` : crée le client (`HarnessClients.Create`), le connecte si le builder le demande (« Client
  connecté »), enregistre les commandes, rend `FakeDiscordServices`. Un échec de la connexion ou de
  l'enregistrement libère le client puis propage l'exception. Fake fermé : `ObjectDisposedException` (levée par `CreateGatewayClient`/`CreateRestClient`).
- `FakeDiscordServices.DisposeAsync` : idempotent (`Interlocked`), libère **son** client seulement
  (un `GatewayClient` libère son `Rest`) ; ensuite `ExecuteAsync` et `WaitForCommandAsync` lèvent
  `ObjectDisposedException`. Client connecté : désabonnement, puis `CloseAsync` (close 1000, session
  terminée), dont une exception est avalée (fake déjà fermé, session refusée) ; les exécutions en cours ne
  sont pas attendues. Jamais le provider, les services NetCord ni le fake. Il se déclare après le fake et se ferme avant.

## Transport et clients

Le type de contexte du **premier** service fixe le transport du harnais (`FakeDiscordServicesBuilder.UseTransport`) :
contexte à `GatewayClient` ⇒ `InteractionTransport.Gateway`, contexte `Http…` (ou surcharge
`AddHttpApplicationCommands`/`AddHttpComponentInteractions`) ⇒ `InteractionTransport.Http`.
`ConnectGateway` et `AddCommands` le fixent aussi, à `Gateway`. Ajouter un service de l'autre transport lève
`InvalidOperationException` (« Create one harness per transport »), dans les deux ordres ; pour
`ConnectGateway`, le message nomme « the gateway connection ».

`HarnessClients.Create` : `discord.CreateGatewayClient(configuration)` en Gateway (démarré seulement par
« Client connecté »), `Rest` étant `gateway.Rest` ; `discord.CreateRestClient()` en Http. `ExecuteAsync`
passe `InteractionExecutionOptions { Transport, Client = clients.Rest }` à `request.ExecuteAsync`. Aucun client
venu du test ou du provider n'est accepté. **Vérifié (M2-08)** : un `GatewayClient` non démarré suffit aux
contextes Gateway — `Context.Client.Rest` atteint le fake (test
`ExecuteAsync_ModuleUsesContextClientRest_ReachesTheFakeWithoutStartingTheGateway`) ; son cache est vide,
mais les contextes Gateway de NetCord lisent `Guild` dans l'interaction (`Context.Guild` =
`Interaction.Guild`), que le cœur remplit en transport `Gateway` avec la guilde d'un cache après son
`GUILD_CREATE` (M2-10, [`interactions.md`](interactions.md), « `Interaction.Guild` ») : le harnais n'a rien
à faire. Les contextes `Http…` n'ont pas de `Guild` ; leur `Interaction.Guild` vaut `null`, comme pour un bot
HTTP réel. Tests : `HarnessGuildTests` (commandes slash, `USER`, `MESSAGE`, bouton, modal, DM, Http). Sur un harnais
**connecté**, `Context.Guild` est l'instance du cache du client (« Interaction par dispatch »).

## DI

`UseServices(IServiceProvider)` : le test en reste propriétaire ; le dernier appel l'emporte. Sans appel,
les services NetCord reçoivent `null`. `FakeDiscordServices.InScopeAsync` (interactions et commandes texte) lit
`GetService(typeof(IServiceScopeFactory))` : s'il en obtient une, `CreateAsyncScope()`, exécution avec
`scope.ServiceProvider` (passé au service, à la fabrique de contexte **et** à la fonction de préfixe), `await using` libère le scope
avant la relance éventuelle ; sinon le provider passe tel quel (écart voulu avec `NetCord.Hosting`). Le
harnais n'enregistre rien dans le provider.

## Enregistrement des commandes

`BuildAsync` donne à **un** `ApplicationCommandServiceManager` les `CommandService` des registrations,
dans l'ordre d'ajout, puis un seul `RegisterCommandsAsync(clients.Rest, discord.ApplicationId, guildId,
cancellationToken)` ; aucun service de commandes d'application (composants ou commandes texte seuls) ⇒ aucun `PUT`, le registre
que le test a rempli est conservé (test `BuildAsync_ComponentServicesOnly_SendsNoRequestAndKeepsTheRegistry`). Global par
défaut ; `RegisterCommandsInGuild(guildId)` (zéro ⇒ `ArgumentOutOfRangeException`) envoie tout dans une
guilde ; l'application doit y être installée, avec ou sans le bot, sinon la `RestException` `50001` du fake est propagée. Le `PUT`
figure dans `Recorded.Requests` avant les requêtes du test. Une fois enregistrée, une commande donne son
ID au `data.id` des interactions (règle du cœur, M2-07, à confirmer UR-049) : le stockage par ID de NetCord
devient utilisable. Pas de mode dégradé. Limites assumées : `Register = false` hors registre, `PUT []`
d'un service sans commande enregistrable, un second harnais global remplace le registre du premier, un
service à stockage par ID ne sert qu'à un harnais.

**Validation (M2-11, règle du cœur).** Les commandes enregistrées par `BuildAsync` sont les commandes
**visibles** pour le cœur : une requête (`SlashCommand`, `UserCommand`, `MessageCommand`, `Autocomplete`)
est jugée contre leur définition avant qu'aucun service ne tourne (nom, chemin de sous-commande, options,
types, requises, choix, bornes, `channel_types`, `autocomplete` de l'option tapée ;
[`interactions.md`](interactions.md), « Validation contre le registre ») ; un écart lève
l'`InvalidOperationException` du cœur (ligne « requête incohérente avec l'état » ci-dessous). Conséquences
pour un test du harnais : un nom que le service n'a pas enregistré est refusé, sauf s'il est enregistré
autrement (route REST : le service rend alors `NotFoundResult`) ; une commande enregistrée dans une guilde
(`RegisterCommandsInGuild`) est *ad hoc* dans une autre guilde sans commande, où le stockage par défaut de
NetCord (nom et type) la trouve encore ; une autocomplétion exige une option `autocomplete: true` (NetCord
la pose pour un paramètre à `AutocompleteProviderType`) ; `DefaultGuildPermissions` et `Nsfw` d'un attribut de commande
sont enregistrés avec elle et la cachent à un invocateur sans les permissions, ou dans un salon qui n'est pas `nsfw`
(M2-11B, « Visibilité pour l'invocateur » : même exception, le service ne tourne pas), comme à un membre sans
`USE_APPLICATION_COMMANDS` ou `SEND_MESSAGES` (M2-11C, « Permissions qu'exige toute commande » ; à confirmer, UR-211).

## Routage et contextes

`ExecuteAsync(request, ct)` : `ArgumentNullException`, `ObjectDisposedException`, puis, harnais non connecté
(connecté : « Interaction par dispatch »), `request.ExecuteAsync(Handle, options, ct)` ; `Handle` appelle `RunAsync(interaction)` et garde
l'`IExecutionResult` ; le résultat est `new ServiceExecutionResult(execution, interactionResult)`.

1. `Route(interaction)` : une `AutocompleteInteraction` va à la registration `ApplicationCommands` dont
   `InteractionType.IsAssignableFrom(typeof(SlashCommandInteraction))`, par son `ExecuteAutocomplete`
   (absente ⇒ `InvalidOperationException` qui nomme le contexte attendu ; aucune telle registration ⇒
   `InvalidOperationException`) ; toute autre interaction (commande, composant, modal) à la première
   registration qui l'`Accepts` (`InteractionType.IsInstanceOfType`), sinon `InvalidOperationException`
   (« No service of the harness receives a {type} »). Le harnais ne lit jamais le `custom_id` : le
   `ComponentInteractionService` choisit lui-même son handler, et un `custom_id` qu'il ne connaît pas est son
   `NotFoundResult`, rendu dans `Execution`.
2. scope (voir DI) ;
3. le `ServiceExecutor` construit le contexte puis appelle `service.ExecuteAsync(context, services)` (ou
   `ExecuteAutocompleteAsync`) ;
4. `IExceptionResult` ⇒ `ExceptionDispatchInfo.Throw(failure.Exception)` ; sinon le résultat est rendu.

- **Recouvrement** (`Overlaps`) : même `Family` et un `InteractionType` assignable à l'autre ⇒
  `InvalidOperationException` à l'ajout (« would receive the same interactions as … »). Le même service
  ajouté deux fois est un recouvrement. Les deux familles ne se recouvrent jamais : un
  `ApplicationCommandContext` et un `ComponentInteractionContext` coexistent ; dans la famille des
  composants, `ComponentInteractionContext` recouvre tout (`ModalInteractionContext` compris),
  `MessageComponentInteractionContext` tous les composants de message, `EntityMenuInteractionContext` les
  quatre menus d'entités. Un service par type (bouton, chaque menu, modal) dans un même harnais est le cas
  courant d'un bot.
- **Tables des contextes** (égalité exacte de `typeof`, sans réflexion) :
  - `KnownContexts.ApplicationCommands` : `ApplicationCommandContext` (`ApplicationCommandInteraction`),
    `SlashCommandContext`, `UserCommandContext`, `MessageCommandContext`, `EntryPointCommandContext` et leurs
    jumeaux `Http…`. Les contextes `EntryPoint…` servent à l'enregistrement : aucune requête ne les atteint.
  - `KnownContexts.ComponentInteractions` : `ComponentInteractionContext` (`ComponentInteraction`),
    `MessageComponentInteractionContext` (`MessageComponentInteraction`), `ButtonInteractionContext`,
    `StringMenuInteractionContext`, `EntityMenuInteractionContext` (`EntityMenuInteraction`),
    `UserMenuInteractionContext`, `RoleMenuInteractionContext`, `MentionableMenuInteractionContext`,
    `ChannelMenuInteractionContext`, `ModalInteractionContext` et leurs jumeaux `Http…` (vingt entrées).
  - Tout autre type, même dérivé d'un contexte NetCord (les `Base…Context`, sans client, compris), ⇒
    `NotSupportedException` qui nomme les deux surcharges à fabrique de la famille :
    `AddApplicationCommands(service, createContext)` / `AddHttpApplicationCommands(service, createContext)`,
    ou `AddComponentInteractions(service, createContext)` / `AddHttpComponentInteractions(service, createContext)`.
  - Le contexte est construit par un délégué qui rend `object`, puis converti en `TContext` (toujours exact,
    le type ayant été comparé).
- **Fabriques** : `AddApplicationCommands<TInteraction, TContext>(service, Func<TInteraction, GatewayClient,
  IServiceProvider?, TContext>)` et `AddHttpApplicationCommands<…>(…, Func<TInteraction, RestClient, …>)` ;
  de même `AddComponentInteractions<TInteraction, TContext>` et `AddHttpComponentInteractions<…>`, avec
  `TInteraction : ComponentInteraction` ; paramètres du lambda typés pour inférer `TInteraction` ; la
  fabrique reçoit le provider du scope. Les deux familles passent par la même `ServiceRegistration` (délégué
  `ServiceExecutor`) : routage, recouvrement, transport, scope et relance sont communs.
- **Autocomplétion** : `ServiceRegistration.AutocompleteOf` teste l'**instance** contre
  `ApplicationCommandService<TContext, AutocompleteInteractionContext>` en Gateway et
  `…<TContext, HttpAutocompleteInteractionContext>` en Http ; tout autre cas (contexte de l'autre
  transport, contexte propre) n'a pas d'autocomplétion. Vaut aussi pour un service à fabrique.
- **Requête d'un autre fake** : non détectée. `InteractionRequest.Owner` est interne et aucune API publique
  ne relie une requête à son fake ; la requête s'exécuterait contre son propre fake avec le client du
  harnais (réponses refusées par l'autre fake). Tâche proposée par M2-08 (architect).

## Ce que le test observe

| Situation | `Execution` | `Interaction` | Exception |
| --- | --- | --- | --- |
| le module se termine | succès (`is not IFailResult`) | ce que le bot a envoyé | — |
| précondition refusée, paramètres (dont un paramètre de `custom_id` illisible), « not found » (`NotFoundResult` : commande ou `custom_id` inconnus) | `IFailResult` | rien d'ajouté par le harnais | — |
| un type reader **lève** | `SlashCommandTypeReaderExceptionResult` (`IFailResult`) | rien d'ajouté | — |
| le module lève, y compris une `RestException` de réponse (`40060`…) | — | — | l'exception d'origine, pile conservée |
| une précondition **lève** (`PreconditionExceptionResult`) | — | — | l'exception d'origine |
| le module ne répond pas | succès | `Callback` vaut `null` | — |
| transport `Http`, réponse inline refusée | succès | `RejectedCallbacks` | — |
| aucun service pour ce type d'interaction | — | — | `InvalidOperationException` |
| requête incohérente avec l'état | — | — | `InvalidOperationException` du cœur, aucun service appelé |

- Exécution directe : la relance a lieu **dans** le handler du cœur, qui la propage (harnais connecté :
  « Interaction par dispatch ») ; l'`InteractionResult` d'une exécution qui lève n'est donc pas rendu (le test qui
  veut les deux compose avec `request.ExecuteAsync`).
- **Un `IFailResult` est rendu, pas traité** : aucun message d'échec n'est envoyé (rôle du *result
  handler* de `NetCord.Hosting.Services`, M5). Le test le vérifie avec `ShouldHaveSucceeded` /
  `ShouldHaveFailed` (« Assertions sur `ServiceExecutionResult` »).
- **Pas de réponse, pas d'attente** : pour un travail non attendu, `Interactions.WaitForAsync`. Le
  `cancellationToken` n'abandonne que l'attente (sémantique de `request.ExecuteAsync`).

## Composants et modals

Même builder, même `ExecuteAsync` que les commandes (ADR 0008 § 5) : `AddComponentInteractions(service)`
inscrit un `ComponentInteractionService<TContext>` par `KnownContexts.ComponentInteractions`, les surcharges à
fabrique par `ServiceRegistration.ForComponentInteractions` (famille `ComponentInteractions`, `CommandService`
`null`, donc rien pour `BuildAsync`). Les requêtes sont celles du cœur (`discord.Interactions.Button`,
`StringMenu`, `UserMenu`, `RoleMenu`, `MentionableMenu`, `ChannelMenu`, `ModalSubmit`) : le harnais n'ajoute
aucun modèle d'interaction ni aucun contrôle, ceux du cœur (composant présent et actif sur le message, valeurs
offertes, champs du modal) s'appliquent avant tout service.

- **Flux d'un modal** : le clic exécuté par le harnais rend un `ServiceExecutionResult` dont
  `Interaction` est l'`InteractionResult` du clic ; `discord.Interactions.ModalSubmit(result.Interaction)`
  soumet le modal ouvert, puis `bot.ExecuteAsync` le route au service de `ModalInteractionContext`. Un modal
  nommé par la requête seule (`ModalSubmit(customId, user, channel)`) teste un handler sans le clic.
- **Message des composants** : l'état garde les composants de tout message, quelle que soit la voie qui l'a
  écrit : un panneau créé par une commande du harnais (réponse d'un module), par une réponse d'interaction
  directe, par une route de salon ou par le seed (`SeededMessageOptions.Components`, avec `ComponentsV2` pour un
  message V2 ; sans option, aucun composant). Tous sont contrôlés de la même façon par le cœur, à toute
  profondeur (rangées, conteneurs, sections), et `data.id` est l'`id` du composant dans le message
  ([`interactions.md`](interactions.md), « Composants d'un message »). Seule différence pour un test du
  harnais : un panneau seedé n'ajoute aucune requête à `Recorded.Requests`, une réponse d'interaction en
  transport Gateway y ajoute un `POST …/callback`.
- **Transport** : un contexte `Http…` (ou `AddHttpComponentInteractions`) fixe le transport Http, réponse
  inline ; le mélange avec un service Gateway, de n'importe quelle famille, est refusé à l'ajout.

## Assertions sur `ServiceExecutionResult`

Livré (M2-14E). Décision et signatures publiques :
[amendement 12C](../adr/0012-agnostic-assertions.md#amendement-12c--assertions-sur-serviceexecutionresult)
de l'ADR 0012 (UR-100 ; choix d'ergonomie révisables : UR-109). Les règles communes des assertions (nom
`Should…`, vérification immédiate, valeur rendue, `FakeDiscordAssertionException`) sont celles
d'[`assertions.md`](assertions.md). Aucun écart avec l'amendement.

### Fichiers et types

| Type | Fichier | Visibilité | Rôle |
| --- | --- | --- | --- |
| `ServiceExecutionResultAssertions` | `Assertions/ServiceExecutionResultAssertions.cs` | public, statique, namespace `Enx.NetCord.Testing` (comme `FakeDiscordServicesExtensions`) | les trois méthodes `Should…` |
| `ExecutionVerdict` | `Internal/ExecutionVerdict.cs` | `internal`, `readonly record struct` | le jugement et la phrase, communs à `ServiceExecutionResultAssertions` et `TextCommandResultAssertions` : `Subject` (« the execution of interaction `<id>` »), `RethrownBy` (méthode que la note cite), `Execution`, `Interaction` (`null` pour une commande texte) |
| `ServiceExecutionAssertionMessage` | `Internal/ServiceExecutionAssertionMessage.cs` | `internal`, statique | `Build` (message d'échec d'un `ExecutionVerdict`), `CarriedException` (exception portée par un échec), `TypeName`, `Shorten`, constante `MaxTextLength` (200) |

Les assertions n'ajoutent rien ailleurs : ni à `ServiceExecutionResult` (aucun membre ; seule la remarque XML
d'`Execution` y renvoie, vers `ShouldHaveSucceeded` et `ShouldHaveFailed<TFailResult>`), ni à
`FakeDiscordServices`, ni au cœur (pas d'`InternalsVisibleTo` : l'échec passe par le constructeur public
`FakeDiscordAssertionException(string, Exception?)` ; `InteractionAssertionMessage` et `AssertionMessage`
restent internes), ni au `.csproj` (aucune dépendance). Les assertions ne lisent que `result.Execution` et
les membres publics de `result.Interaction` (`InteractionId`, `Callback`, `RejectedCallbacks`).

### Signatures et déroulement

```csharp
public static InteractionResult ShouldHaveSucceeded(this ServiceExecutionResult result);
public static IFailResult ShouldHaveFailed(this ServiceExecutionResult result);
public static TFailResult ShouldHaveFailed<TFailResult>(this ServiceExecutionResult result) where TFailResult : IFailResult;
```

1. `ArgumentNullException.ThrowIfNull(result)` : seul contrôle d'argument.
2. `result.Execution` est lu une fois et jugé selon le tableau. Aucun accès au fake ni au harnais : ni
   `ThrowIfDisposed`, ni `GetResult`, ni horloge ; l'assertion vaut donc après leur `DisposeAsync`.
3. Succès : la valeur rendue est **l'instance** tenue par le résultat (`result.Interaction`, ou
   `result.Execution` converti). Échec : `throw new FakeDiscordAssertionException(message, carried)`, où
   `carried` est l'exception portée par `Execution` (`null` sinon, voir plus bas).

`<id>` est `result.Interaction.InteractionId` en culture invariante ; `<T>` est `typeof(TFailResult).ToString()`,
`<F>` est `result.Execution.GetType().ToString()` (nom complet, sans réflexion sur les membres).

| Méthode | Réussit si | Rend | Phrase (« Expected the execution of interaction `<id>` to … ») |
| --- | --- | --- | --- |
| `ShouldHaveSucceeded()` | `Execution is not IFailResult` | `result.Interaction` | « have succeeded, but it failed with `<F>`. » |
| `ShouldHaveFailed()` | `Execution is IFailResult` | `Execution`, en `IFailResult` | « have failed, but it succeeded. » |
| `ShouldHaveFailed<TFailResult>()` | `Execution is TFailResult` (assignable : un type de base ou une interface conviennent) | `Execution`, en `TFailResult` | « have failed with `<T>`, but it succeeded. » ; « have failed with `<T>`, but it failed with `<F>`. » |

- `ShouldHaveFailed()` délègue à `ShouldHaveFailed<IFailResult>()` ; la phrase omet « with `<T>` » quand
  `TFailResult` est exactement `IFailResult` (`typeof(TFailResult) == typeof(IFailResult)`).
- `ShouldHaveSucceeded` ne regarde ni `Callback` ni `RejectedCallbacks` : module sans réponse et réponses
  refusées (inline en transport `Http`, ou `40060` avalé par le module) réussissent, comme dans « Ce que le
  test observe ».
- Un `TFailResult` qui est un `IExceptionResult` (`typeof(IExceptionResult).IsAssignableFrom(typeof(TFailResult))`,
  par exemple `ExecutionExceptionResult`) ne lève pas d'`ArgumentException` : l'assertion échoue comme les
  autres (elle ne peut pas réussir, donc jamais en silence), avec la note ci-dessous. `Type.IsAssignableFrom`
  et `GetType().ToString()` ne demandent aucune annotation de trimming : la classe reste compatible AOT.

### Exception portée par un échec

NetCord range l'exception d'un type reader dans un `IFailResult` qui n'est pas un `IExceptionResult` : elle
n'est pas relancée par le harnais et sa pile se perdrait. `ServiceExecutionAssertionMessage.CarriedException`
la retrouve par filtrage de type (`switch` sur l'instance), sans réflexion :

| Type de NetCord | Namespace | Membre lu |
| --- | --- | --- |
| `SlashCommandTypeReaderExceptionResult` | `NetCord.Services.ApplicationCommands` | `Exception` |
| `ComponentInteractionTypeReaderExceptionResult` | `NetCord.Services.ComponentInteractions` | `Exception` |
| `CommandTypeReaderExceptionResult` | `NetCord.Services.Commands` | `Exception` |

Tout autre résultat : `null`. Elle devient l'`InnerException` de toute assertion qui échoue sur ce résultat
(`ShouldHaveSucceeded`, `ShouldHaveFailed<TFailResult>` d'un autre type).

### Message d'échec (`ServiceExecutionAssertionMessage.Build`)

En anglais, lignes séparées par `\n`, nombres en culture invariante. La phrase, une ligne vide, le bloc, puis
la note éventuelle. Le texte exact n'est pas un contrat : les tests vérifient la présence des éléments.

```
Expected the execution of interaction 1300 to have succeeded, but it failed with NetCord.Services.ApplicationCommands.SlashCommandTypeReaderExceptionResult.

Execution: NetCord.Services.ApplicationCommands.SlashCommandTypeReaderExceptionResult
  Message: The value is not a number.
  Exception: System.FormatException: The value is not a number.
Interaction: no initial response
```

| Rubrique | Contenu |
| --- | --- |
| `Execution:` | `success` si `Execution` n'est pas un `IFailResult` ; sinon `<F>` |
| `  Message:` | pour un échec seulement : `IFailResult.Message` abrégé, ou `(empty)` s'il est vide |
| `  Exception:` | seulement si une exception est portée : son `GetType().ToString()`, `: `, son `Message` abrégé |
| `Interaction:` | `no initial response`, ou `initial response <Nom> (<n>)` (`Callback.Type` : nom de l'énumération et valeur, le nombre seul hors de l'énumération) ; puis `, 1 rejected callback` ou `, <n> rejected callbacks` si `RejectedCallbacks` n'est pas vide |

- **Abrégé** (`ServiceExecutionAssertionMessage.Shorten`) : chaque `\r` et chaque `\n` remplacé par une
  espace, coupé à `MaxTextLength` (200) caractères suivis de `…` (la règle d'`AssertionMessage.Shorten` du
  cœur, récrite ici puisqu'il est interne).
- **Note** (après une ligne vide), pour `ShouldHaveFailed<TFailResult>` quand `TFailResult` est un
  `IExceptionResult` : « The harness rethrows the exception of an IExceptionResult from ExecuteAsync, so
  Execution never holds one: assert that exception with the test library. »
- Pas de bloc d'état de l'interaction (réponse, followups, requêtes) : le test qui le veut enchaîne une
  assertion de `InteractionResultAssertions` sur `result.Interaction`.

### XML docs

Complètes sur la classe et les trois méthodes (`<param>`, `<returns>`, `<typeparam>`, `<exception>` pour
`ArgumentNullException` et `FakeDiscordAssertionException`). La remarque de la classe dit : un succès est le
verdict de NetCord (`is not IFailResult`), pas une réponse du bot ; l'exception d'un module ou d'une
précondition sort d'`ExecuteAsync` et n'arrive jamais ici ; celle d'un type reader est un échec, porté en
`InnerException` ; l'assertion vaut après `DisposeAsync` ; la suite se lit avec `InteractionResultAssertions`.
La remarque de `ServiceExecutionResult.Execution` renvoie à `ShouldHaveSucceeded` et à
`ShouldHaveFailed<TFailResult>`.

### Parité, sample

- [`docs/parity/interactions.md`](../parity/interactions.md), ligne `services:execution-result` : statut
  inchangé (✅ / ✅), note complétée (M2-14E) ; aucune ligne nouvelle.
- **Sample** (M2-T-01C, M3-T-02) : chaque test de `samples/SampleBot.Tests` qui inspecte le résultat du harnais se
  juge d'abord par `ShouldHaveSucceeded()` ou `ShouldHaveFailed()` ; pour une interaction, les assertions de
  l'amendement 12B s'enchaînent sur l'`InteractionResult` rendu. Aucun ne lit `result.Execution` ni `IFailResult`.
  Hors `Guides/`, `SampleBotHarness` importe les espaces de noms `NetCord.Services.*` pour construire les services, et
  `TextCommandTests` importe `NetCord.Services` pour nommer les échecs attendus (`NotFoundResult`,
  `MissingPermissionsResult`). Détail dans « Tests », paragraphe « Sample ».

## Client connecté

`ConnectGateway(configuration = null)` demande la connexion et pose la configuration, deux champs distincts du
builder (`_connect`, `_gatewayConfiguration`) ; le dernier appel l'emporte, `ConnectGateway()` revient aux
défauts. `AddCommands` demande la connexion **sans toucher à la configuration** : l'ordre des deux appels est
indifférent. `BuildAsync`, dans l'ordre :

1. « builder déjà utilisé », « aucun service ».
2. Configuration effective. Aucune configuration donnée et un service de commandes texte ⇒
   `AllNonPrivileged | MessageContent` ; sans commandes texte, les défauts de NetCord. Une configuration donnée
   passe **telle quelle**, même si `Intents` y est nul (défaut de NetCord, sans `MessageContent`).
3. Commandes texte et intents effectifs sans `GuildMessages` ni `DirectMessages` ⇒
   `InvalidOperationException` avant toute création de client : « Text commands are run from MESSAGE_CREATE, but
   the gateway configuration requests neither GuildMessages nor DirectMessages (intents: {intents}). ». Le
   builder reste utilisable, comme pour « aucun service ».
4. `HarnessClients.Create`, puis `FakeDiscordServices.ConnectAsync` : abonnement de `OnMessageCreateAsync` (s'il
   y a un service texte) et d'`OnInteractionCreateAsync` **avant** `StartAsync`, puis
   `discord.Gateway.WaitForReadyAsync`. Un intent privilégié absent de `FakeDiscordOptions.PrivilegedIntents`
   sort ici (« 4014 Disallowed intent(s) »).
5. Enregistrement des commandes d'application, après la connexion : un refus de connexion n'a rien écrit dans le
   registre. Tout échec des étapes 4 et 5 passe par `FakeDiscordServices.DisposeAsync`, puis se propage.

## Commandes texte

`AddCommands` inscrit **un** `CommandService<TContext>` (`TextCommandRegistration`), service du transport
`Gateway` ; un second ⇒ `InvalidOperationException` « The harness already has a text command service
({description}); a harness runs one. Create another harness for another service. ». Quatre surcharges : préfixe
chaîne (vide ⇒ `ArgumentException`) ou fonction, contexte reconnu (`typeof(TContext) == typeof(CommandContext)`
exactement, sinon `NotSupportedException` qui nomme les surcharges à fabrique) ou fabrique en dernier paramètre.
La fonction de préfixe et la fabrique reçoivent le provider du scope, `null` sans `UseServices` : NetCord.Hosting
le type non nul, la XML doc prévient de l'avertissement de nullabilité.

### Handler `MessageCreate` (`FakeDiscordServices.OnMessageCreateAsync`)

Aucune exception n'en sort : NetCord ne ferait que la journaliser.

1. **Première instruction, avant tout `await`** : `ExecutionJournal.TryBegin(message.Id)` inscrit l'exécution, une
   `TaskCompletionSource<ExecutionOutcome>` à continuations asynchrones. Une entrée déjà présente (même
   `MESSAGE_CREATE` rejoué après un `RESUME`) : rien n'est exécuté.
2. Scope (« DI »), créé avant le préfixe et libéré avant que l'issue soit posée ; puis
   `TextCommandRegistration.RunAsync`.
3. Préfixe. Chaîne : auteur bot ⇒ `Ignored` ; `StartsWith(prefix, StringComparison.Ordinal)` faux ⇒ `Ignored`
   (écart voulu : NetCord.Hosting compare selon la culture courante). Fonction : négatif ⇒ `Ignored` ; plus long
   que le contenu ⇒ `InvalidOperationException` « The prefix function returned {n} for a content of {length}
   characters. ». `Ignored.ContentMissing` note un préfixe cherché dans un contenu vide.
4. Contexte, puis `service.ExecuteAsync(message.Content.AsMemory(length), context, services)`.
5. Issue : `IExceptionResult`, ou exception du préfixe, de la fabrique ou du scope ⇒ `Threw`
   (`ExceptionDispatchInfo`) ; sinon `Completed`. Elle complète la tâche, qui n'est jamais en échec.

`MESSAGE_UPDATE` n'est pas écouté. Les messages du bot passent par le handler et sont `Ignored` par un préfixe
chaîne : pas de boucle. Avec un provider à scopes, chaque message reçu, réponses du bot comprises, ouvre un scope.

### `WaitForCommandAsync(messageId, ct)`

1. `ObjectDisposedException` ; sans service texte, « The harness has no text command service; add one with
   AddCommands. ».
2. `discord.Gateway.FlushAsync(ct)`, puis `ExecutionJournal.Find`.
3. `WaitForOutcomeAsync` : la tâche de l'exécution (`WaitAsync(ct)`), puis un second `FlushAsync`, pour les
   dispatchs nés des requêtes tardives d'un module qui s'est suspendu.
4. `Completed` ⇒ `TextCommandResult` ; `Threw` ⇒ relance, pile conservée ; `Ignored` ou entrée absente ⇒
   `InvalidOperationException`. L'entrée est gardée : un second appel rend la même issue.

| Cas | Message |
| --- | --- |
| entrée absente | « No MESSAGE_CREATE for message {id} reached the harness's gateway client (intents: {intents}). The message must be created after BuildAsync, in a channel the bot can see (ViewChannel) of a guild it is a member of (GuildMessages), or in a DM with the bot (DirectMessages). » |
| auteur bot, préfixe chaîne | « Message {id} was not run as a command: its author is a bot, and a string prefix ignores bots as NetCord.Hosting.Services does. Use a prefix function to decide otherwise. » |
| préfixe chaîne absent | « Message {id} was not run as a command: its content does not start with the prefix '{prefix}'. » |
| fonction de préfixe négative | « Message {id} was not run as a command: the prefix function returned {n}. » |
| suffixe des deux derniers cas, si le contenu reçu était vide **et** que les intents effectifs n'ont pas `MessageContent` | «  The content reached the harness empty: its gateway client did not request GatewayIntents.MessageContent (intents: {intents}). Pass a configuration that requests it to ConnectGateway. » |

Sans `MessageContent`, un DM, un message qui mentionne le bot et les messages du bot gardent leur contenu
([`gateway.md`](gateway.md), « `MESSAGE_CONTENT` ») : le harnais ne refuse donc pas l'absence de l'intent à la
construction, il l'explique à la lecture.

### Courses

- **Module qui n'attend que le fake** : un appel REST au fake se termine sans suspension (invariant de l'ADR
  0009, § 7) ; l'issue est posée avant que NetCord relise le WebSocket, donc avant que `FlushAsync` se termine.
- **Module qui se suspend** : la barrière ne le voit pas, mais son entrée existe déjà quand `FlushAsync` rend la
  main ; sa tâche est attendue. Ni minuteur, ni sondage : les seules attentes sont la barrière et cette tâche,
  toutes deux sous le jeton du test.
- **Verrou** : celui d'`ExecutionJournal` est une feuille, rien n'est appelé dessous.
- **Garde** : `FlushAsync_GatewayIdle_NetCordHasCalledItsHandlersSynchronously` échoue si NetCord cesse
  d'appeler ses handlers avant de relire ; il renvoie à `PAR-SEAM-*`.

### Assertions sur `TextCommandResult`

Règles et déroulement d'« Assertions sur `ServiceExecutionResult` » (`ExecutionVerdict` commun), à quatre
différences près : la phrase commence par « Expected the command of message `<id>` to … » ; le bloc n'a pas de
ligne `Interaction:` ; la note cite `WaitForCommandAsync` ; `ShouldHaveSucceeded` ne rend rien.

## Interaction par dispatch

Harnais connecté : `ExecuteAsync` (`FakeDiscordServices.DispatchAsync`) compose `request.DispatchAsync(ct)`
([`interactions.md`](interactions.md), « Voie Gateway »).

- `OnInteractionCreateAsync` inscrit l'exécution par `interaction.Id` (première instruction), puis appelle `Route` et
  `RunAsync(execute, interaction)`, les mêmes que l'exécution directe (routage ; scope, service). Deux échecs, distingués par
  le lieu où ils naissent, jamais par leur message ([amendement 09D de l'ADR 0009](../adr/0009-gateway-fake.md), point 5) :
  - ce que `Route` lève (« No service of the harness receives… », pas de contexte d'autocomplétion) devient `Threw` et **ne
    sort pas** du handler : une interaction destinée à un autre client du test n'échoue pas parce que le harnais ne la sert
    pas. Seul `bot.ExecuteAsync` le relance ;
  - ce que l'exécution lève (`IExceptionResult` : module, précondition ; fabrique de contexte, scope) devient `Threw`, **puis
    sort** du handler : NetCord le journalise au niveau `Error` dans le journal de la configuration de `ConnectGateway`, et le
    cœur le garde avec l'interaction comme celui de tout handler ([`interactions.md`](interactions.md), « Exceptions des
    handlers »).
- **Une seule relance par appel** : `bot.ExecuteAsync` ne lit son journal que si `DispatchAsync` n'a pas levé.

  | Appel du test | Exécution qui lève avant toute suspension | Exécution qui lève après s'être suspendue |
  | --- | --- | --- |
  | `bot.ExecuteAsync(request)` | relancée par le `request.DispatchAsync` qu'il compose ; l'entrée du journal reste, non lue | relancée par la lecture du journal (`WaitForOutcomeAsync`) ; elle reste gardée avec l'interaction, un `WaitForAsync` sur son ID la relancerait |
  | `request.DispatchAsync(ct)` | relancée par `DispatchAsync` | photographie rendue ; relancée par `WaitForAsync(id, …)` |

- Au retour de `DispatchAsync` : entrée absente (interaction partie au shard d'un autre client) ⇒
  `InvalidOperationException` « INTERACTION_CREATE for interaction {id} did not reach the harness's gateway
  client. » ; sinon `WaitForOutcomeAsync`, entrée retirée, relance ou `ServiceExecutionResult`. La photographie
  est toujours reprise par `discord.Interactions.GetResult(id)` : un module qui s'est suspendu a pu répondre
  depuis celle de `DispatchAsync`.
- Les refus du cœur avant le commit (aucune session prête sur le shard, requête incohérente, registre) sortent
  tels quels : aucun service n'est appelé, rien n'est créé.
- Pour le module, `Interaction.Guild` est l'instance du **cache du client** (forme de ses intents), non la
  projection de l'exécution directe ; la réponse passe toujours par la route de callback.
- **Annulation.** Après le commit, l'interaction existe et le module peut continuer ; l'exception nomme toujours
  son ID : celle de `DispatchAsync` le fait déjà ; pendant l'attente du module, le harnais lève une
  `OperationCanceledException` du même jeton, l'originale en `InnerException` : « The wait for interaction {id} was
  canceled; the interaction exists and its module may still be running. ». L'entrée reste, l'issue n'est pas
  lue ; la suite se lit par `GetResult(id)` ou `WaitForAsync`.
- **Autre client prêt sur le même shard** : il reçoit aussi l'interaction. S'il répond le premier, le module du
  harnais reçoit `40060`, relancé comme toute exception du module et gardé dans `RejectedCallbacks`. Si un de ses
  handlers lève, `bot.ExecuteAsync` ne relance que ce qui est gardé **avant le repos** de la Gateway :
  - il lève tout de suite : son exception sort de `bot.ExecuteAsync`, en `AggregateException` (ordre des sessions) si le
    module a aussi levé avant le repos. Un module encore suspendu n'est **pas attendu** ; ce qu'il lève ensuite n'est pas
    relancé par cet appel, mais gardé avec l'interaction, à côté de l'exception de l'autre client ;
  - il lève après s'être suspendu : `bot.ExecuteAsync` n'en dit rien, seul `WaitForAsync` sur l'ID de l'interaction le signale.
- **Appel depuis un handler Gateway** : non pris en charge, pour `ExecuteAsync` comme pour
  `WaitForCommandAsync` (XML docs), comme `DispatchAsync` et `FlushAsync`.
- Une interaction que le test dispatche lui-même atteint aussi le handler du harnais ; son issue reste dans le
  journal, son exception suit la seconde ligne du tableau.

## Limites assumées

- `GetCommandTextAsync`, `PreExecutionHandler` et `ResultHandler` de NetCord.Hosting : non modélisés, le harnais
  exécute le service et pas le `CommandHandler` (M5).
- Un service de commandes texte par harnais ; pas de `ShardedGatewayClient` ; une exception de commande texte que
  le test ne lit pas (message jamais passé à `WaitForCommandAsync`) reste muette.

## AOT et trimming

Aucune réflexion ajoutée : pas de `MakeGenericType`, pas de recherche de constructeur, pas de parcours
d'assembly ; les tables (et `TextCommandRegistration.KnownContext`) comparent des `typeof`, le routage utilise `Type.IsInstanceOfType` et
`Type.IsAssignableFrom` (sans annotation de trimming). Le harnais n'appelle jamais `AddModule` ni
`AddModules`. Le package compile sous `IsAotCompatible` et `TreatWarningsAsErrors`.

## Tests

`tests/Enx.NetCord.Testing.Tests/Services/` : `ApplicationCommandHarnessTests` (exécution Gateway et Http,
contextes, routage, résultats et relances, autocomplétion, contextes propres, validation M2-11 contre les
commandes enregistrées : option inconnue, requise, de mauvais type, nom non enregistré, guilde sans commande), `ComponentHarnessTests`
(bouton, chaque menu, modal ouvert par un bouton ou nommé par la requête, paramètre de `custom_id`,
`custom_id` inconnu, relance, Http inline, contextes propres Gateway et Http, scope, recouvrements, harnais de
composants sans `PUT` ; panneaux créés par `ComponentInteractionTests.PanelAsync` ou par une commande du
harnais), `ServicesRegistrationTests`
(un `PUT` global ou de guilde, `50001`, ordre du journal, cycle de vie), `ServicesScopeTests` (scope par
exécution, provider sans fabrique, provider jamais libéré), `ServiceExecutionResultAssertionsTests` (M2-14E,
`[Parity("services:execution-result")]`, par le vrai harnais : succès d'un module qui répond — instance
rendue, enchaînement `ShouldHaveRespondedWithMessage` —, sans réponse, transport `Http`, bouton puis modal,
réponses refusées avalées par le module (`retry` ⇒ `2 rejected callbacks`) ; `ShouldHaveFailed` sur un
succès ; précondition refusée, `NotFoundResult` de commande et de `custom_id`, type de base et interface,
mauvais type ; exception de type reader slash et de composant en `InnerException` ; `IExceptionResult` et sa
note ; récepteur `null` ; après `DisposeAsync` ; `Message` abrégé ou vide).

Les tests de M3-09 : `TextCommandHarnessTests` (`[Parity("services:text-commands")]` : guilde, DM, cache,
paramètres, échecs et relances, messages ignorés, message non reçu (dont salon que le bot ne voit pas), `MESSAGE_CONTENT`, module suspendu par un signal,
annulation, message rejoué par un `RESUME` exécuté une seule fois, garde de l'appel synchrone, scope,
fabrique, builder, libération), `ConnectedHarnessTests` (connexion et configuration, ordre
connexion/enregistrement, close 1000 lu dans le journal des frames, familles d'interactions par dispatch,
cache, relances, module suspendu, annulation, second client qui répond le premier, interaction partie au
shard d'un autre client ; les quatre cas du tableau des relances, par origine de l'exception, refus de routage muet,
second client qui lève) et `TextCommandResultAssertionsTests` ; leurs modules, `TestGate` et
`GateServiceProvider` sont dans `TextCommandTestModules.cs`.

Les autres tests de `Services/` gardent leurs `Assert.Is…` : ils prouvent le contrat du harnais lui-même.
Modules et providers de test dans `ServicesTestModules.cs` (un provider écrit à la main suffit : aucun conteneur dans les tests ; pour les
assertions : `AssertionModule` — `verbose`, `mute`, `retry` —, `ReasonPreconditionAttribute`,
`ThrowingComponentTypeReader` et `TallyButtonModule`).

Sample : `samples/SampleBot.Tests`. `HostTests` et `RunningSampleBot` testent le host réel du bot par `AddFakeDiscord`
([`hosting.md`](hosting.md), « Samples ») ; les autres classes testent les modules par `discord.Services()`.
`SampleBotHarness` compose `discord.Services()`,
`AddApplicationCommands`, `AddComponentInteractions` (bouton, modal) et `BuildAsync`, qui fait le `PUT` des
commandes. Deux entrées : `CreateAsync()`, sans connexion Gateway, pour les interactions ;
`CreateWithTextCommandsAsync(IDice dice)`, qui y ajoute `UseServices` (un `ServiceProvider` avec le dé du test,
libéré par le harnais du sample), `ConnectGateway(new() { Intents = BotSettings.Intents })` et
`AddCommands(textCommands, BotSettings.Prefix)`. `BotSettings` porte le préfixe et les intents
(`AllNonPrivileged | MessageContent`) que `SampleBotHost.cs`, où sont les enregistrements, et les tests partagent.

Un test d'interaction qui inspecte la réponse se juge d'abord par `result.ShouldHaveSucceeded()` (amendement 12C),
qui rend l'`InteractionResult` sur lequel s'enchaînent les assertions de l'amendement 12B
(`ShouldHaveRespondedWithMessage`, `ShouldHaveResponded`, `ShouldHaveShownModal`) ; le journal se vérifie
par `Recorded.ShouldHaveRequestedOnce` / `ShouldNotHaveRequested`. Tests : `CommandTests` (`/ping`,
`/greet user:`, le `PUT` des commandes au démarrage, la réponse par la route de callback),
`ResetButtonTests` (chaîne `/reset` → bouton → `ModifyMessage`, même message, composants retirés),
`FeedbackModalTests` (chaîne `/feedback` → `ModalSubmit(opened.ShouldHaveSucceeded())` → réponse) et
`MistakenCommandTests`, qui vérifie les **exceptions** d'une invocation que Discord n'enverrait jamais
(validation contre le registre, M2-11) : `Assert.ThrowsAsync<InvalidOperationException>` sur
`bot.ExecuteAsync` pour un nom mal tapé (le message liste les commandes enregistrées), une option requise
absente et une option du mauvais type (le message nomme la méthode `With…` à utiliser), et
`ShouldNotHaveRequested` de la route de callback : la requête n'a jamais atteint le bot.

`TextCommandTests` couvre `TextCommandModule` (`!roll [sides]`, avec `IDice` injecté ; `!say`, réservé à
`ManageMessages`, sans mention notifiée) : `harness.SendMessage(auteur, texte)` puis
`Bot.WaitForCommandAsync(message, Ct)`. Un succès se juge par `ShouldHaveSucceeded()`, et la réponse, qui est un message
ordinaire, se lit dans le journal (`ShouldHaveRequestedOnce` sur `POST /channels/{id}/messages`, contenu et
`message_reference`). Échecs : `ShouldHaveFailed()` (nombre illisible), `ShouldHaveFailed<NotFoundResult>()`,
`ShouldHaveFailed<MissingPermissionsResult>()`, chacun sans message envoyé ; un message sans le préfixe ⇒
`InvalidOperationException` de `WaitForCommandAsync`.

`!say` se teste avec trois auteurs : `harness.Owner`, propriétaire de la guilde ; `harness.Moderator`, qui ne l'est pas
et tient `ManageMessages` de son rôle `harness.ModeratorRole` (`SeededRoleOptions`) ; `harness.Alice`, sans rôle,
refusée (`MissingPermissions` = `ManageMessages`). Dans `Say_RolePermissionsChangeWhileTheBotRuns_FollowsThem`,
`harness.Guild.SetRolePermissions(harness.ModeratorRole, …)` retire puis rend la permission pendant que le bot est
connecté : le modérateur est refusé, puis accepté. NetCord lit les permissions du rôle dans la guilde de son cache, que
`GUILD_ROLE_UPDATE` met à jour avant le message suivant ; `WaitForCommandAsync` est la seule attente de ce test.

## Hypothèses

| Point | Statut | Renvoi |
| --- | --- | --- |
| `CreateGatewayClient()` non démarré suffit aux contextes Gateway (cache vide, REST branché) | vérifié (M2-08) | ADR 0008 § 2 |
| exception d'un module relancée, `IFailResult` rendu | décision de l'utilisateur (2026-11-28) ; testé | ADR 0008 § 4 |
| `data.id` = ID de la commande enregistrée | règle du cœur, à confirmer | UR-049 |
| NetCord appelle ses handlers avant de relire le WebSocket : l'issue d'une commande texte ou d'une interaction dispatchée est inscrite avant le repos de la Gateway | vérifié (M3-09), test de garde (« Courses ») | ADR 0009 § 7 ; amendement 08B de l'ADR 0008 |
