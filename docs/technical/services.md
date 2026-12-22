# Harnais NetCord.Services — conception interne

> Domaine : `src/Enx.NetCord.Testing.Services/**`. Tenu par l'`interactions-implementer`
> ([règles](README.md)). Le « pourquoi » est dans l'[ADR 0008](../adr/0008-services-harness.md) ; le
> cœur qu'il compose (requêtes, `InteractionResult`, règles) dans
> [`interactions.md`](interactions.md) et l'[ADR 0007](../adr/0007-interaction-model.md).
>
> **Livré : M2-08** (commandes d'application, autocomplétion, DI, enregistrement), **M2-09**
> (composants et modals) **et M2-14E** (assertions sur `ServiceExecutionResult`,
> [amendement 12C de l'ADR 0012](../adr/0012-agnostic-assertions.md#amendement-12c--assertions-sur-serviceexecutionresult)).
> **À implémenter** : M3-09 (client connecté, commandes texte, interaction par dispatch : amendement 08B de
> l'ADR 0008, consignes dans « À implémenter (M3-09) »). L'API publique livrée est celle de l'ADR 0008 (section
> « API publique proposée »), au complet, plus `ServiceExecutionResultAssertions` (amendement 12C).

## Dépendances et préalables

- Package : `Enx.NetCord.Testing`, `NetCord.Services`, `Microsoft.Extensions.DependencyInjection.Abstractions`
  (seule ; ni le conteneur, ni un framework de test), version centrale dans `Directory.Packages.props`.
- Pas d'`InternalsVisibleTo` depuis le cœur : le harnais n'utilise que l'API publique (`FakeDiscord.CreateGatewayClient`,
  `CreateRestClient`, `ApplicationId`, `InteractionRequest.ExecuteAsync`, `InteractionExecutionOptions`).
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
| `CommandService<TContext>` | idem (`ExecuteAsync` attrape) |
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
| `FakeDiscordServicesBuilder.cs` | collecte les services (`ServiceRegistration`) : `AddApplicationCommands`, `AddHttpApplicationCommands`, `AddComponentInteractions`, `AddHttpComponentInteractions` ; `UseServices`, `RegisterCommandsInGuild`, `BuildAsync` |
| `FakeDiscordServices.cs` | `ExecuteAsync` (routage, scope, relance), `DisposeAsync` |
| `ServiceExecutionResult.cs` | `Execution` + `Interaction` ; constructeur interne ; la remarque XML d'`Execution` renvoie aux assertions |
| `Assertions/ServiceExecutionResultAssertions.cs` | public, statique, namespace `Enx.NetCord.Testing` (comme `FakeDiscordServicesExtensions`) : `ShouldHaveSucceeded`, `ShouldHaveFailed`, `ShouldHaveFailed<TFailResult>` (voir « Assertions sur `ServiceExecutionResult` ») |
| `Internal/ServiceExecutionAssertionMessage.cs` | `internal`, statique : `Build` (message d'échec), `CarriedException` (exception d'un type reader), `TypeName`, `Shorten` |
| `Internal/ServiceRegistration.cs` | un service inscrit : `Family` (`ServiceFamily`), `Transport`, `InteractionType`, `Description`, `Execute` et `ExecuteAutocomplete` (délégués `ServiceExecutor`), `CommandService` (à enregistrer, `null` pour les composants) ; `Accepts`, `Overlaps`, fabriques `ForApplicationCommands<TInteraction, TContext>` et `ForComponentInteractions<TInteraction, TContext>` |
| `Internal/KnownContexts.cs` | tables des contextes NetCord, `ApplicationCommands(service)` et `ComponentInteractions(service)` : `typeof(TContext)` → registration, ou `null` |
| `Internal/HarnessClients.cs` | le client possédé : `Gateway` (non démarré) et/ou `Rest` |

## Cycle de vie

- Le builder ne sert qu'une fois : après `BuildAsync`, tout appel (`Add…`, `UseServices`,
  `RegisterCommandsInGuild`, `BuildAsync`) lève `InvalidOperationException` ; sans service, `BuildAsync`
  lève `InvalidOperationException` (« No service was added to the harness; add one with
  AddApplicationCommands or AddComponentInteractions. ») sans rien envoyer (et le builder reste utilisable).
- `BuildAsync` : crée le client (`HarnessClients.Create`), enregistre les commandes, rend
  `FakeDiscordServices`. Un échec de l'enregistrement libère le client puis propage l'exception de
  NetCord. Fake fermé : `ObjectDisposedException` (levée par `CreateGatewayClient`/`CreateRestClient`).
- `FakeDiscordServices.DisposeAsync` : idempotent (`Interlocked`), libère **son** client seulement
  (un `GatewayClient` libère son `Rest`) ; ensuite `ExecuteAsync` lève `ObjectDisposedException`. Jamais
  le provider, les services NetCord ni le fake. Il se déclare après le fake et se ferme avant.

## Transport et clients

Le type de contexte du **premier** service fixe le transport du harnais (`ServiceRegistration.Transport`) :
contexte à `GatewayClient` ⇒ `InteractionTransport.Gateway`, contexte `Http…` (ou surcharge
`AddHttpApplicationCommands`/`AddHttpComponentInteractions`) ⇒ `InteractionTransport.Http`. Ajouter un service de l'autre transport lève
`InvalidOperationException` (« Create one harness per transport »).

`HarnessClients.Create` : `discord.CreateGatewayClient()` (jamais démarré) en Gateway, `Rest` étant
`gateway.Rest` ; `discord.CreateRestClient()` en Http. `ExecuteAsync` passe
`InteractionExecutionOptions { Transport, Client = clients.Rest }` à `request.ExecuteAsync`. Aucun client
venu du test ou du provider n'est accepté. **Vérifié (M2-08)** : un `GatewayClient` non démarré suffit aux
contextes Gateway — `Context.Client.Rest` atteint le fake (test
`ExecuteAsync_ModuleUsesContextClientRest_ReachesTheFakeWithoutStartingTheGateway`) ; son cache est vide,
mais les contextes Gateway de NetCord lisent `Guild` dans l'interaction (`Context.Guild` =
`Interaction.Guild`), que le cœur remplit en transport `Gateway` avec la guilde d'un cache après son
`GUILD_CREATE` (M2-10, [`interactions.md`](interactions.md), « `Interaction.Guild` ») : le harnais n'a rien
à faire. Les contextes `Http…` n'ont pas de `Guild` ; leur `Interaction.Guild` vaut `null`, comme pour un bot
HTTP réel. Tests : `HarnessGuildTests` (commandes slash, `USER`, `MESSAGE`, bouton, modal, DM, Http). Un client
**connecté** dans le harnais : amendement 08B de l'ADR 0008, à implémenter (M3-09, plus bas).

## DI

`UseServices(IServiceProvider)` : le test en reste propriétaire ; le dernier appel l'emporte. Sans appel,
les services NetCord reçoivent `null`. `FakeDiscordServices.RunAsync` lit
`GetService(typeof(IServiceScopeFactory))` : s'il en obtient une, `CreateAsyncScope()`, exécution avec
`scope.ServiceProvider` (passé au service **et** à la fabrique de contexte), `await using` libère le scope
avant la relance éventuelle ; sinon le provider passe tel quel (écart voulu avec `NetCord.Hosting`). Le
harnais n'enregistre rien dans le provider.

## Enregistrement des commandes

`BuildAsync` donne à **un** `ApplicationCommandServiceManager` les `CommandService` des registrations,
dans l'ordre d'ajout, puis un seul `RegisterCommandsAsync(clients.Rest, discord.ApplicationId, guildId,
cancellationToken)` ; aucun service de commandes (harnais de composants seuls) ⇒ aucun `PUT`, le registre
que le test a rempli est conservé (test `BuildAsync_ComponentServicesOnly_SendsNoRequestAndKeepsTheRegistry`). Global par
défaut ; `RegisterCommandsInGuild(guildId)` (zéro ⇒ `ArgumentOutOfRangeException`) envoie tout dans une
guilde ; le bot doit en être membre, sinon la `RestException` `50001` du fake est propagée. Le `PUT`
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
la pose pour un paramètre à `AutocompleteProviderType`).

## Routage et contextes

`ExecuteAsync(request, ct)` : `ArgumentNullException`, `ObjectDisposedException`, puis
`request.ExecuteAsync(Handle, options, ct)` ; `Handle` appelle `RunAsync(interaction)` et garde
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

- La relance a lieu **dans** le handler du cœur, qui la propage ; l'`InteractionResult` d'une exécution qui
  lève n'est donc pas rendu (le test qui veut les deux compose avec `request.ExecuteAsync`).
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
| `ServiceExecutionAssertionMessage` | `Internal/ServiceExecutionAssertionMessage.cs` | `internal`, statique | `Build` (message d'échec), `CarriedException` (exception portée par un échec), `TypeName`, `Shorten`, constantes `MaxTextLength` (200) et `ExceptionResultNote` |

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

Tout autre résultat : `null`. Elle devient l'`InnerException` de toute assertion qui échoue sur ce résultat
(`ShouldHaveSucceeded`, `ShouldHaveFailed<TFailResult>` d'un autre type). M3-09 ajoutera
`CommandTypeReaderExceptionResult` (`NetCord.Services.Commands`) avec les commandes texte (« Assertions sur
`TextCommandResult` »).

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
- **Sample** (M2-T-01C, livré) : chaque test de `samples/SampleBot.Tests` qui inspecte la réponse se juge
  d'abord par `result.ShouldHaveSucceeded()` et enchaîne les assertions de l'amendement 12B sur
  l'`InteractionResult` rendu ; aucun ne lit `result.Execution` ni `IFailResult` (seul `SampleBotHarness`
  importe un espace de noms `NetCord.Services.*`, pour construire les services).
  Détail dans « Tests », paragraphe « Sample ».

## À implémenter (M3-09) : client connecté, commandes texte, interaction par dispatch

Décision et signatures publiques :
[amendement 08B de l'ADR 0008](../adr/0008-services-harness.md#amendement-08b--client-connecté-commandes-texte-interaction-par-dispatch)
(proposé ; choix révisables consignés par l'orchestrateur dans `user-review.md`). La voie par dispatch compose
`request.DispatchAsync(ct)`, livré par M3-08 : un terminal sans handler ni options, qui rend la photographie
`InteractionResult` ([`interactions.md`](interactions.md), « Voie Gateway »). Le cœur ne change pas : tout passe
par son API publique (`CreateGatewayClient(configuration)`, `Gateway.FlushAsync`, `Gateway.WaitForReadyAsync`,
`Interactions.GetResult`, `request.DispatchAsync`).

### Seams vérifiés (`netcord` @ `92e737c`)

| Seam | Détail utile |
| --- | --- |
| `CommandService<TContext>.ExecuteAsync(ReadOnlyMemory<char> command, TContext, IServiceProvider?)` | texte **sans** préfixe ; rend `ValueTask<IExecutionResult>` et attrape toute exception en `ExecutionExceptionResult` ; nom inconnu ⇒ `NotFoundResult.Command` ; la surcharge `(int prefixLength, …)` lit `context.Message.Content` |
| `ICommandContext.Message`, `CommandContext(Message, GatewayClient)`, `BaseCommandContext(Message)` | `Guild` et `Channel` du contexte viennent du cache du client (`Message.Guild`, `Message.Channel`) : vides sans client connecté |
| `GatewayClient.MessageCreate`, `InteractionCreate` | events `Func<T, ValueTask>` ; NetCord appelle les handlers de façon synchrone, dans l'ordre d'abonnement, **avant** de relire le WebSocket ; une exception levée ou portée par la tâche est journalisée, jamais propagée |
| `CommandHandler` et `CommandServiceOptions<TContext>` de `NetCord.Hosting.Services` (non référencés, modèle du préfixe) | un scope, puis le texte de la commande, par **une** des quatre options : `Prefix` ⇒ `!message.Author.IsBot && message.Content.StartsWith(prefix)` ; `Prefixes` ⇒ la même règle, premier préfixe qui correspond ; `GetPrefixLengthAsync(message, client, services)` (provider **non nul**) négatif ⇒ ignoré, texte = `message.Content.AsMemory(prefixLength)` ; `GetCommandTextAsync` ⇒ le texte lui-même, `null` ⇒ ignoré. Puis `PreExecutionHandler` avant l'exécution, `ResultHandler` après. Ne s'abonne qu'à `MESSAGE_CREATE` |
| `CommandTypeReaderExceptionResult` | un `IFailResult` qui porte une `Exception` sans être un `IExceptionResult` : il atteint `Execution` |
| `CommandTypeParserFailResult`, `CommandTypeParserExceptionResult` | n'atteignent **jamais** `Execution` : `ToTypeReaderResult`, `internal sealed`, les convertit en `CommandTypeReaderFailResult` qui ne garde que le message ; l'exception d'un `CommandTypeParser` est donc perdue par NetCord (rien à retrouver) |
| `GatewayClientConfiguration.Intents` | nullable, défaut `AllNonPrivileged` (sans `MessageContent`) ; `StartAsync(presence?, ct)`, `CloseAsync(status = NormalClosure, …)` |

### Fichiers et types

| Fichier | Rôle |
| --- | --- |
| `FakeDiscordServicesBuilder.cs` | `ConnectGateway`, quatre `AddCommands` ; le transport devient un champ (`Gateway` dès `ConnectGateway` ou `AddCommands`) au lieu de `_registrations[0].Transport` |
| `FakeDiscordServices.cs` | `WaitForCommandAsync` ; `ExecuteAsync` par dispatch quand le client est connecté ; `DisposeAsync` ferme la session ; garde le `FakeDiscord` |
| `TextCommandResult.cs` | public, `sealed`, namespace `Enx.NetCord.Testing.Services` (comme `ServiceExecutionResult`), constructeur interne : `MessageId`, `Execution` |
| `Assertions/TextCommandResultAssertions.cs` | public, statique, namespace `Enx.NetCord.Testing` : les trois surcharges |
| `Internal/TextCommandRegistration.cs` | le service de commandes texte : `Description`, préfixe (chaîne ou fonction), délégué d'exécution `(Message, GatewayClient, IServiceProvider?, ReadOnlyMemory<char>) → ValueTask<IExecutionResult>` qui ferme sur le service typé et la fabrique de contexte |
| `Internal/ExecutionJournal.cs` | issues par ID (message, ou interaction dispatchée) : `Running(Task)`, `Ignored(raison)`, `Completed(IExecutionResult)`, `Threw(ExceptionDispatchInfo)` ; **verrou feuille** (`Lock`) sous lequel rien n'est appelé |
| `Internal/HarnessClients.cs` | `Create(discord, transport, configuration)` ; `ConnectAsync(ct)`, `CloseAsync()`, `IsConnected`, `Intents` (intents effectifs, pour les messages) |

### Builder

- **`ConnectGateway(configuration = null)`** : `ThrowIfBuilt` ; fixe le transport `Gateway`, demande la
  connexion et pose la configuration ; le dernier appel l'emporte (un `ConnectGateway()` après un
  `ConnectGateway(config)` revient aux défauts). Deux champs distincts : « connexion demandée » et
  « configuration donnée ». Harnais `Http` (service déjà ajouté, ou ajouté ensuite) : l'`InvalidOperationException` de
  transport existante (« Create one harness per transport »), où « the gateway connection » nomme ce qui exige
  le transport `Gateway`.
- **`AddCommands`**, quatre surcharges (préfixe chaîne ou fonction, contexte reconnu ou fabrique en dernier
  paramètre). `ArgumentNullException` pour un argument nul, `ArgumentException` pour un préfixe vide (un bot
  qui prend tout message pour une commande passe une fonction). Contexte reconnu : `typeof(TContext) ==
  typeof(CommandContext)` exactement, construit par un délégué qui rend `object` (comme `KnownContexts`) ; tout
  autre type ⇒ `NotSupportedException` qui nomme les surcharges à fabrique. Second service ⇒
  `InvalidOperationException` « The harness already has a text command service ({description}); a harness
  runs one. Create another harness for another service. ». Fixe le transport `Gateway` et demande la
  connexion **sans toucher à la configuration** : `ConnectGateway(config).AddCommands(…)` et
  `AddCommands(…).ConnectGateway(config)` connectent tous deux avec `config`. Le service compte pour « au moins
  un service » de `BuildAsync`, dont le message cite aussi `AddCommands`.
- **Provider du préfixe et de la fabrique** : celui du scope de l'exécution, `null` sans `UseServices` (comme
  les fabriques de contexte livrées). NetCord.Hosting le type non nul : le bot qui passe sa fonction de
  production telle quelle (`IServiceProvider` non annoté nul) reçoit l'avertissement de nullabilité du
  compilateur et, sans `UseServices`, un `null` à l'exécution ; la XML doc de la surcharge le dit.
- **`BuildAsync`**, dans l'ordre :
  1. `ThrowIfBuilt`, « aucun service » (inchangé).
  2. Configuration effective. Aucune configuration donnée (pas d'appel, ou `null`) : `new
     GatewayClientConfiguration()`, avec `Intents = GatewayIntents.AllNonPrivileged |
     GatewayIntents.MessageContent` si le harnais a un service de commandes texte. Une configuration donnée
     passe **telle quelle**, même si `Intents` y est nul (défaut de NetCord, sans `MessageContent`).
  3. Commandes texte et intents effectifs sans `GuildMessages` ni `DirectMessages` ⇒
     `InvalidOperationException`, avant toute création de client : « Text commands are run from
     MESSAGE_CREATE, but the gateway configuration requests neither GuildMessages nor DirectMessages
     (intents: {intents}). ».
  4. `discord.CreateGatewayClient(configuration)` (transport `Gateway`) ou `CreateRestClient()`.
  5. Si connexion : abonnement des handlers (`MessageCreate` s'il y a un service texte, `InteractionCreate`)
     **avant** `StartAsync` ; `await client.StartAsync(cancellationToken: ct)` ; `await
     discord.Gateway.WaitForReadyAsync(client, ct)`. Un intent privilégié absent de
     `FakeDiscordOptions.PrivilegedIntents` sort ici, par le message de `WaitForReadyAsync` (« 4014 Disallowed
     intent(s) »).
  6. Enregistrement des commandes d'application (inchangé) : après la connexion, pour qu'un refus de
     connexion n'ait rien écrit dans le registre.
  7. Tout échec des étapes 5 et 6 libère le client, puis propage.

### Handler `MessageCreate`

Le handler ne laisse **jamais** sortir d'exception vers NetCord (elle n'atteindrait que son journal).

1. **Première instruction, avant tout `await`** : sous le verrou du journal, inscrire `Running` pour
   `message.Id` avec une `TaskCompletionSource` (`RunContinuationsAsynchronously`). Une entrée déjà présente
   (rejeu du même `MESSAGE_CREATE` après un `RESUME`) : ne rien faire.
2. Scope, comme pour une interaction (« DI ») : créé **avant** le préfixe, la fonction de préfixe et la
   fabrique reçoivent son provider ; libéré avant que l'issue soit posée.
3. Préfixe. Chaîne : `message.Author.IsBot` ⇒ `Ignored` ; `!message.Content.StartsWith(prefix,
   StringComparison.Ordinal)` ⇒ `Ignored` (écart voulu : NetCord.Hosting compare selon la culture courante).
   Fonction : résultat négatif ⇒ `Ignored` ; supérieur à `Content.Length` ⇒ `Threw` d'une
   `InvalidOperationException` « The prefix function returned {n} for a content of {length} characters. ».
   Chaque `Ignored` note si le contenu reçu était vide.
4. Contexte (`new CommandContext(message, client)` ou la fabrique), puis
   `service.ExecuteAsync(message.Content.AsMemory(prefixLength), context, services)`.
5. Issue : `IExceptionResult` ⇒ `Threw(ExceptionDispatchInfo.Capture(failure.Exception))` ; sinon
   `Completed(result)`. Une exception de la fonction de préfixe, de la fabrique ou du scope ⇒ `Threw`.
6. L'issue remplace `Running` sous le verrou, puis la `TaskCompletionSource` est complétée hors verrou.

`MESSAGE_UPDATE` n'est pas écouté. Les messages du bot lui-même (ses réponses) passent par le handler et sont
`Ignored` (auteur bot, ou sans préfixe) : aucune boucle avec un préfixe chaîne.

### Courses : le résultat est lisible au retour de la barrière

- **Module qui n'attend que le fake.** Un appel REST au fake se termine sans suspension (invariant de l'ADR
  0009, § 7) : le handler rend une `ValueTask` terminée, l'issue est donc posée **avant** que NetCord revienne
  dans `ReceiveAsync`, donc avant que `FlushAsync` se termine. Aucune attente du harnais.
- **Module qui se suspend** (`Task.Delay`, I/O, délai d'interception) : la barrière ne le voit pas, mais
  l'entrée `Running` existe déjà (étape 1, synchrone) quand `FlushAsync` rend la main. `WaitForCommandAsync`
  attend alors **la tâche de cette exécution**, puis appelle `FlushAsync` une seconde fois (les dispatchs nés
  de ses requêtes tardives). Ni minuteur, ni sondage, ni `Task.Delay` : les seules attentes sont la barrière
  du cœur et la tâche du handler, toutes deux sous le jeton du test.
- **Garde** : un test échoue si NetCord cesse d'appeler ses handlers avant de relire (l'entrée `Running`
  manquerait après `FlushAsync`) ; il renvoie à `PAR-SEAM-*`, comme la garde de M3-01.

### `WaitForCommandAsync(messageId, ct)`

1. `ObjectDisposedException` (harnais libéré) ; `InvalidOperationException` « The harness has no text command
   service; add one with AddCommands. ».
2. `await discord.Gateway.FlushAsync(ct)`.
3. Lecture de l'entrée sous le verrou ; `Running` ⇒ `await task.WaitAsync(ct)`, `FlushAsync(ct)`, relecture.
4. Selon l'issue : `Completed` ⇒ `new TextCommandResult(messageId, result)` ; `Threw` ⇒ `info.Throw()` (pile
   conservée) ; `Ignored` ou entrée absente ⇒ `InvalidOperationException`. L'entrée est gardée : un second
   appel rend la même issue.

| Cas | Message |
| --- | --- |
| entrée absente | « No MESSAGE_CREATE for message {id} reached the harness's gateway client (intents: {intents}). The message must be created after BuildAsync, in a guild the bot is a member of (GuildMessages) or in a DM with the bot (DirectMessages). » |
| auteur bot, préfixe chaîne | « Message {id} was not run as a command: its author is a bot, and a string prefix ignores bots as NetCord.Hosting.Services does. Use a prefix function to decide otherwise. » |
| préfixe chaîne absent | « Message {id} was not run as a command: its content does not start with the prefix '{prefix}'. » |
| fonction de préfixe négative | « Message {id} was not run as a command: the prefix function returned {n}. » |
| suffixe des deux derniers cas, si le contenu reçu était vide **et** que les intents effectifs n'ont pas `MessageContent` | «  The content reached the harness empty: its gateway client did not request GatewayIntents.MessageContent (intents: {intents}). Pass a configuration that requests it to ConnectGateway. » |

Sans `MessageContent`, un DM, un message qui mentionne le bot et les messages du bot gardent leur contenu
([`gateway.md`](gateway.md), « `MESSAGE_CONTENT` ») : le harnais ne refuse donc pas l'absence de l'intent à la
construction, il l'explique à la lecture.

### Interaction par dispatch

- Harnais non connecté : `ExecuteAsync` inchangé (exécution directe).
- Harnais connecté : `var photo = await request.DispatchAsync(ct)`. Le handler `InteractionCreate` du harnais
  inscrit `Running` par `interaction.Id` (première instruction), puis exécute `RunAsync(interaction)` tel
  quel (routage, scope, service) ; `Threw` pour un `IExceptionResult` **et** pour l'`InvalidOperationException`
  « No service of the harness receives… » du routage. Au retour de `DispatchAsync`, lecture de l'entrée
  `photo.InteractionId` : `Running` ⇒ attendre sa tâche, `FlushAsync`, puis reprendre la photographie par
  `discord.Interactions.GetResult(id)` ; `Threw` ⇒ relance ; `Completed` ⇒ `new ServiceExecutionResult(execution,
  photo)` ; absente ⇒ `InvalidOperationException` « INTERACTION_CREATE for interaction {id} did not reach the
  harness's gateway client. ». L'entrée est retirée après lecture.
- Les refus du cœur avant le commit (aucune session prête sur le shard de l'interaction, requête incohérente
  avec l'état, registre) sortent de `DispatchAsync` tels quels : aucun service n'est appelé.
- Ce qui change pour le module : `Interaction.Guild` est l'instance du **cache du client** (forme de ses
  intents), non la projection de l'exécution directe ; la réponse passe toujours par la route de callback.
- **Annulation.** Avant le commit, rien n'est créé. Ensuite l'interaction **existe déjà** et le module peut
  continuer ; l'`OperationCanceledException` qui sort d'`ExecuteAsync` nomme toujours son ID, de deux façons :
  - annulation **dans** `DispatchAsync` (M3-08) : son exception le nomme déjà, le harnais la laisse sortir ;
  - annulation pendant l'attente de la tâche du module (`task.WaitAsync(ct)`) ou le second `FlushAsync` : ces
    exceptions ne connaissent pas l'interaction. Le harnais les attrape et lève une
    `OperationCanceledException` du même jeton, celle d'origine en `InnerException` : « The wait for
    interaction {id} was canceled; the interaction exists and its module may still be running. ».

  Dans les deux cas l'entrée du journal n'est pas retirée et l'issue du module reste **non lue** (son
  exception n'est relancée nulle part). Le test qui veut la suite lit `discord.Interactions.GetResult(id)` ou
  `WaitForAsync`.
- **Autre client prêt sur le même shard** (un client du test, un second harnais connecté) : il reçoit aussi
  l'interaction. S'il répond le premier, le module du harnais reçoit `40060` à son callback : une
  `RestException` qu'`ExecuteAsync` relance comme toute exception du module, et le refus figure dans
  `RejectedCallbacks` de la photographie. Le harnais ne le détecte ni ne l'empêche ; sa XML doc le signale.
- **Appel depuis un handler Gateway : non pris en charge**, comme `DispatchAsync` et `FlushAsync`
  ([`interactions.md`](interactions.md), « Voie Gateway ») : bloquer sur `bot.ExecuteAsync` avant la première
  suspension du handler ne rend jamais la main, l'attendre suspend le handler que le dispatch englobant
  n'attend plus. À écrire dans les `<remarks>` d'`ExecuteAsync` (harnais connecté), comme pour
  `WaitForCommandAsync`.
- Limite : une interaction que le test dispatche lui-même (`request.DispatchAsync` sans le harnais) atteint
  aussi le handler du harnais ; son issue reste dans le journal, son exception n'est relancée nulle part.

### Limites assumées (hors M3-09)

- `GetCommandTextAsync` de NetCord.Hosting (le bot rend le texte de la commande, pas une longueur) : pas de
  surcharge ; un tel bot passe une fonction de préfixe équivalente, ou attend M5.
- `PreExecutionHandler` et `ResultHandler` de NetCord.Hosting ne sont pas appelés : le harnais exécute le
  service, pas le `CommandHandler` ; ils viennent avec le Hosting (M5).
- Un service de commandes texte par harnais ; pas de `ShardedGatewayClient` ; `MESSAGE_UPDATE` n'exécute rien ;
  une exception que le test ne lit pas (message jamais passé à `WaitForCommandAsync`) reste muette.

### Libération

`DisposeAsync` : idempotent ; client connecté ⇒ désabonnement, `await client.CloseAsync()` (close 1000 : la
session est terminée, ADR 0009 § 1), dont une exception est avalée (fake déjà fermé : ordre de libération
inversé par le test), puis `Dispose`. Les exécutions en cours ne sont pas attendues. Ensuite
`WaitForCommandAsync` et `ExecuteAsync` lèvent `ObjectDisposedException`.

### Assertions sur `TextCommandResult`

```csharp
public static void ShouldHaveSucceeded(this TextCommandResult result);
public static IFailResult ShouldHaveFailed(this TextCommandResult result);
public static TFailResult ShouldHaveFailed<TFailResult>(this TextCommandResult result) where TFailResult : IFailResult;
```

Règles, déroulement et note de « Assertions sur `ServiceExecutionResult` », à trois différences près : la
phrase commence par « Expected the command of message `<id>` to … » ; le bloc n'a pas de ligne `Interaction:` ;
`ShouldHaveSucceeded` ne rend rien. `ServiceExecutionAssertionMessage` sert les deux classes (sujet et ligne
d'interaction en paramètres) ; `CarriedException` gagne `CommandTypeReaderExceptionResult`
(`NetCord.Services.Commands`), seul résultat des commandes texte qui porte une exception jusqu'à `Execution`
(« Seams vérifiés » : celle d'un `CommandTypeParser` est réduite à son message par NetCord).

### Tests attendus

`tests/Enx.NetCord.Testing.Tests/Services/`, `[Parity("services:text-commands")]` pour les commandes texte :

- nominal en guilde et en DM ; `Context.Guild`, `Context.Channel` et `Context.Client.Cache` remplis ; réponse
  du module lue dans `discord.Recorded` ; paramètres typés ; `NotFoundResult`, précondition refusée,
  `CommandTypeReaderExceptionResult` rendus ; exception du module, de la fonction de préfixe et de la
  fabrique relancées par `WaitForCommandAsync`, pile conservée, deux fois de suite ;
- messages ignorés : sans préfixe, auteur bot (chaîne), fonction négative, message seedé avant `BuildAsync`,
  guilde sans le bot ; chaque message d'erreur ; réponse du bot qui commence par le préfixe (pas de boucle) ;
- `MessageContent` : configuration sans l'intent ⇒ suffixe « content reached the harness empty » pour un
  message de guilde, exécution normale en DM et pour une mention du bot (fonction de préfixe) ; sans
  configuration ⇒ l'intent est demandé ; `PrivilegedIntents` sans `MessageContent` ⇒ `BuildAsync` échoue
  (4014) ; intents sans `GuildMessages` ni `DirectMessages` ⇒ `BuildAsync` échoue sans créer de client ;
- module qui se suspend (signal tenu par le test, sans délai) : `WaitForCommandAsync` attend sa fin ; jeton
  annulé pendant l'attente ; garde de l'appel synchrone des handlers ;
- builder : second `AddCommands`, contexte non reconnu, préfixe vide, `AddCommands` puis service `Http` et
  l'inverse, `ConnectGateway` sur un harnais `Http`, harnais de commandes texte seul (aucun `PUT`) ;
- connexion : prêt au retour de `BuildAsync`, configuration du test non modifiée, session terminée par
  `DisposeAsync` (close 1000 dans le journal des frames), libération dans le mauvais ordre sans exception ;
- dispatch : les tests d'exécution du harnais rejoués sur un harnais connecté (commande, autocomplétion,
  composant, modal, exception relancée, aucun service, module suspendu), `Interaction.Guild` du cache ; jeton
  annulé pendant qu'un module est suspendu (l'exception nomme l'ID, l'interaction reste lisible) ; second
  client prêt qui répond le premier (`40060` relancé, `RejectedCallbacks`) ; `AddCommands` avant et après
  `ConnectGateway(config)` (la configuration du test est celle du client) ;
- assertions : les cas de `ServiceExecutionResultAssertionsTests` transposés.

### Suites de la tâche

`docs/parity/interactions.md` (`services:text-commands`, et les lignes que l'implementer juge utiles pour le
client connecté et la voie par dispatch), skill `fake-interaction` (§ harnais), XML docs (remarques de
`BuildAsync`, `ExecuteAsync`, `DisposeAsync` et de la classe du builder à réécrire), ce fichier réécrit en
place une fois livré. Sample et guide : tâches à part.

## AOT et trimming

Aucune réflexion ajoutée : pas de `MakeGenericType`, pas de recherche de constructeur, pas de parcours
d'assembly ; la table compare des `typeof`, le routage utilise `Type.IsInstanceOfType` et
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
note ; récepteur `null` ; après `DisposeAsync` ; `Message` abrégé ou vide). Les autres tests de `Services/`
gardent leurs `Assert.Is…` : ils prouvent le contrat du harnais lui-même. Modules et providers de test dans
`ServicesTestModules.cs` (un provider écrit à la main suffit : aucun conteneur dans les tests ; pour les
assertions : `AssertionModule` — `verbose`, `mute`, `retry` —, `ReasonPreconditionAttribute`,
`ThrowingComponentTypeReader` et `TallyButtonModule`).

Sample (M2-T-01, M2-T-01C) : `samples/SampleBot.Tests`. `SampleBotHarness` compose `discord.Services()`,
`AddApplicationCommands`, `AddComponentInteractions` (bouton, modal) et `BuildAsync`, qui fait le `PUT` des
commandes. Chaque test qui inspecte la réponse se juge d'abord par `result.ShouldHaveSucceeded()` (amendement 12C),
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

## Hypothèses

| Point | Statut | Renvoi |
| --- | --- | --- |
| `CreateGatewayClient()` non démarré suffit aux contextes Gateway (cache vide, REST branché) | vérifié (M2-08) | ADR 0008 § 2 |
| exception d'un module relancée, `IFailResult` rendu | décision de l'utilisateur (2026-11-28) ; testé | ADR 0008 § 4 |
| `data.id` = ID de la commande enregistrée | règle du cœur, à confirmer | UR-049 |
| NetCord appelle ses handlers avant de relire le WebSocket : l'issue d'une commande texte ou d'une interaction dispatchée est inscrite avant le repos de la Gateway | à implémenter (M3-09), avec un test de garde | ADR 0009 § 7 ; amendement 08B de l'ADR 0008 |
