# Harnais NetCord.Services — conception interne

> Domaine : `src/Enx.NetCord.Testing.Services/**`. Tenu par l'`interactions-implementer`
> ([règles](README.md)). Le « pourquoi » est dans l'[ADR 0008](../adr/0008-services-harness.md) ; le
> cœur qu'il compose (requêtes, `InteractionResult`, règles) dans
> [`interactions.md`](interactions.md) et l'[ADR 0007](../adr/0007-interaction-model.md).
>
> **Livré : M2-08** (commandes d'application, autocomplétion, DI, enregistrement) **et M2-09**
> (composants et modals). **À implémenter** : M3-09 (commandes texte). L'API publique est celle de
> l'ADR 0008 (section « API publique proposée »), au complet.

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
| `ServiceExecutionResult.cs` | `Execution` + `Interaction` ; constructeur interne |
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
**connecté** dans le harnais relève de M3-ADR-08B.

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
  handler* de `NetCord.Hosting.Services`, M5).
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
- **Message des composants** : un panneau créé par une commande du harnais (réponse d'un module) ou par une
  réponse d'interaction directe a ses composants enregistrés, donc contrôlés ; le seed n'en enregistre pas.
- **Transport** : un contexte `Http…` (ou `AddHttpComponentInteractions`) fixe le transport Http, réponse
  inline ; le mélange avec un service Gateway, de n'importe quelle famille, est refusé à l'ajout.

## Commandes texte (à implémenter)

- **Commandes texte (M3-09)** : un `MESSAGE_CREATE` de la Gateway, pas une interaction ; pas de voie
  directe avant M3 (pas de `guild_id`/`member` dans le JSON REST d'un message, cache vide, intent
  `MESSAGE_CONTENT`). Direction : le test seede un message ; la Gateway le dispatche au client connecté du
  harnais ; le harnais, abonné à `MessageCreate`, applique le préfixe, crée le `CommandContext`, exécute et
  range l'`IExecutionResult` par ID de message. Signatures **indicatives**, à fixer par M3-ADR-08B :
  `AddCommands(CommandService<CommandContext> service, string prefix)`,
  `WaitForCommandAsync(ulong messageId, CancellationToken)` rendant `IExecutionResult?`.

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
exécution, provider sans fabrique, provider jamais libéré). Modules et providers de test dans
`ServicesTestModules.cs` (un provider écrit à la main suffit : aucun conteneur dans les tests).

Sample (M2-T-01, livré sur `main`) : `samples/SampleBot.Tests`. `SampleBotHarness` compose `discord.Services()`,
`AddApplicationCommands`, `AddComponentInteractions` (bouton, modal) et `BuildAsync`, qui fait le `PUT` des
commandes. Tests : `CommandTests` (`/ping`, `/greet user:`), `ResetButtonTests` (chaîne `/reset` → bouton →
`ModifyMessage`), `FeedbackModalTests` (chaîne `/feedback` → `ModalSubmit(opened)` → réponse).

## Hypothèses

| Point | Statut | Renvoi |
| --- | --- | --- |
| `CreateGatewayClient()` non démarré suffit aux contextes Gateway (cache vide, REST branché) | vérifié (M2-08) | ADR 0008 § 2 |
| exception d'un module relancée, `IFailResult` rendu | décision de l'utilisateur (2026-11-28) ; testé | ADR 0008 § 4 |
| `data.id` = ID de la commande enregistrée | règle du cœur, à confirmer | UR-049 |
