# Harnais NetCord.Services — conception interne

> Domaine : `src/Enx.NetCord.Testing.Services/**`. Tenu par l'`interactions-implementer`
> ([règles](README.md)). Le « pourquoi » est dans l'[ADR 0008](../adr/0008-services-harness.md) ; le
> cœur qu'il compose (requêtes, `InteractionResult`, règles) dans
> [`interactions.md`](interactions.md) et l'[ADR 0007](../adr/0007-interaction-model.md).
>
> **Rien n'est livré.** Le projet `Enx.NetCord.Testing.Services` ne contient que son `.csproj`.
> Tout ce qui suit est **à implémenter** : M2-08 (commandes d'application), M2-09 (composants et
> modals), M3-09 (commandes texte). Ce fichier fixe le modèle interne et les consignes ; l'API
> publique est celle de l'ADR 0008 (section « API publique proposée »).

## Dépendances et préalables

- Package : `Enx.NetCord.Testing`, `NetCord.Services`, `Microsoft.Extensions.DependencyInjection.Abstractions`
  (seule, à ajouter à `Directory.Packages.props`). Ni le conteneur, ni un framework de test. Pas
  d'`InternalsVisibleTo` depuis le cœur : tout passe par l'API publique de l'ADR 0007.
- **M2-07** (livré) : le `PUT` global et le `PUT` de guilde des commandes rendent les commandes
  dans l'ordre reçu (NetCord associe la réponse aux commandes par position).
- **M2-02** (livré), **M2-04** (commandes user et message, autocomplétion), **M2-05** (composants,
  modals), **M2-12** (livré : `CreateGatewayClient`).
- **M2-10** conditionne `context.Guild` en transport `Gateway` ; **M2-11** rend utilisable le
  stockage par `data.id` de NetCord et valide les requêtes contre le registre.
- `ServiceExecutionResult`, `FakeDiscordServicesBuilder`, `FakeDiscordServices` : constructeurs non
  publics.

## Seams de NetCord vérifiés

`NetCord.Services` @ `main` `bb5f4e13` (paquet `1.0.0-beta.30`) :

| Seam | Détail utile |
| --- | --- |
| `ApplicationCommandService<TContext>`, variante `<TContext, TAutocompleteContext>` | constructeur public à configuration facultative ; `ExecuteAsync(context, serviceProvider?)` rend un `ValueTask<IExecutionResult>` et **attrape toute exception** en `ExecutionExceptionResult` ; `ExecuteAutocompleteAsync` n'existe que sur la variante à deux paramètres |
| `ComponentInteractionService<TContext>`, `CommandService<TContext>` | idem (`ExecuteAsync` attrape) |
| `AddModule<T>()` | porte `DynamicallyAccessedMembers` ; `AddModules(Assembly)` porte `RequiresUnreferencedCode` ; **le harnais n'en appelle aucun** |
| builders de délégués | `AddSlashCommand(SlashCommandBuilder)`, `AddUserCommand`, `AddMessageCommand`, `AddComponentInteraction(ComponentInteractionBuilder)` ; `host.AddSlashCommand` est de `NetCord.Hosting.Services` |
| `RegisterCommandsAsync` | `(RestClient client, ulong applicationId, ulong? guildId = null, …)` ; `CreateCommandsAsync` n'existe pas à ce SHA |
| `ApplicationCommandServiceManager` | regroupe plusieurs services en **un** appel : écarte les commandes `Register = false`, puis un seul `BulkOverwriteGlobalApplicationCommandsAsync` ou `BulkOverwriteGuildApplicationCommandsAsync`, soit `PUT /applications/{application_id}/commands` ou `PUT /applications/{application_id}/guilds/{guild_id}/commands` |
| stockage des commandes | par nom et type (défaut) ; `IdApplicationCommandServiceStorage` par `data.id`, avec **un seul** enregistrement |
| `IExecutionResult`, `IFailResult`, `IExceptionResult` | publics ; `SuccessResult` interne : un succès est `is not IFailResult` ; un module qui rend `string` répond par `SendResponseAsync(Message(…))` |
| contextes | chacun a un constructeur `(interaction, client)` : `GatewayClient` pour `ApplicationCommandContext`, `SlashCommandContext`, `ButtonInteractionContext`, `ModalInteractionContext`…, `RestClient` pour leurs jumeaux `Http…` ; `CommandContext(Message, GatewayClient)` n'a pas de jumeau |
| DI | `NetCord.Services` ne connaît que `IServiceProvider` ; le module est instancié à chaque exécution et résout ses paramètres de constructeur dans le provider reçu |

## Cycle de vie

- `discord.Services()` (méthode d'extension du package, namespace `Enx.NetCord.Testing`) rend un
  `FakeDiscordServicesBuilder` neuf, sans toucher au fake.
- Le builder collecte des **instances** de services NetCord et des réglages (`UseServices`,
  `RegisterCommandsInGuild`) ; il ne sert qu'une fois ; sans service, `BuildAsync` lève
  `InvalidOperationException`.
- `BuildAsync` : crée le client, enregistre les commandes (voir ci-dessous), rend
  `FakeDiscordServices`.
- `FakeDiscordServices : IAsyncDisposable` libère **son** client, jamais le provider, les services
  NetCord ni le fake ; `DisposeAsync` idempotent ; ensuite `ExecuteAsync` lève
  `ObjectDisposedException`. Il se déclare après le fake et se ferme avant.

## Transport et clients

Le type de contexte fixe le transport du harnais, un seul par harnais : contexte à `GatewayClient`
⇒ `InteractionTransport.Gateway`, contexte `Http…` ⇒ `InteractionTransport.Http`. Le premier
service ajouté le fixe ; ajouter un service de l'autre transport lève `InvalidOperationException`
(`request.ExecuteAsync` reçoit le transport **avant** de créer l'interaction, alors que le type de
celle-ci n'est connu qu'après).

Le harnais crée et possède un seul client : `discord.CreateGatewayClient()` en transport `Gateway`
(non démarré), `discord.CreateRestClient()` en transport `Http`. L'interaction reçoit
`InteractionExecutionOptions.Client` = `gateway.Rest` ou ce `RestClient`. Le harnais n'accepte
**aucun** client venu du test ou du provider : il ne pourrait pas vérifier qu'il vise ce fake, et un
`RestClient` réel puisé dans la racine de composition du bot enverrait les réponses sur le réseau.
Un `GatewayClient` ou un `RestClient` enregistré dans le provider n'est pas `context.Client` ; le
test qui réutilise la composition du bot y remplace les clients par ceux du fake. Le cache du client
est vide : `context.Guild` vient de `Interaction.Guild` (M2-10). Un client **connecté** dans le
harnais est l'objet de M3-ADR-08B.

## DI

`UseServices(IServiceProvider)` : le test en reste propriétaire. Sans appel, les services NetCord
reçoivent `null` (seuls les modules à constructeur sans service fonctionnent). **Un scope par
exécution** : si le provider résout `IServiceScopeFactory`, le harnais crée un scope asynchrone,
passe **son** provider au service NetCord et à la fabrique de contexte, puis le libère avant de
rendre la main ; sinon il passe le provider tel quel, sans erreur (un provider écrit à la main est
légitime ; écart voulu avec `NetCord.Hosting`, qui lève si `IServiceScopeFactory` manque). Le
harnais n'enregistre rien dans le provider et n'y lit que la fabrique de scopes.

## Enregistrement des commandes

`BuildAsync` : un `ApplicationCommandServiceManager` reçoit tous les services de commandes
d'application, dans l'ordre d'ajout, puis **un seul** `RegisterCommandsAsync(client, applicationId,
guildId)` (un appel par service effacerait les autres : chaque `PUT` remplace la liste entière).
`applicationId` est l'ID du jeton du client. Global par défaut ; `RegisterCommandsInGuild(guildId)`
envoie tout dans une guilde (le bot doit en être membre, sinon `50001`). Aucun service de
commandes : aucun `PUT`. Le `PUT` figure dans `Recorded.Requests` avant les requêtes du test ;
`InteractionResult.Requests` ne le contient pas. Pas de mode dégradé : une route sans handler
propage l'erreur de NetCord (`RestException` 404 en `Lenient`, `NotSupportedException` en `Strict`).
Limites assumées : une commande `Register = false` n'entre pas dans le registre (M2-11 refuse la
requête qui la nomme) ; un service sans commande enregistrable envoie quand même un `PUT []` qui
vide le registre visé ; un second harnais global sur le même fake remplace les commandes du
premier ; un service à stockage par ID ne sert qu'à un harnais. Entre M2-08 et M2-11, les requêtes
de commande restent *ad hoc* (seul le stockage par nom et type, celui par défaut, les retrouve).

## Routage et contextes

`bot.ExecuteAsync(request, ct)` compose `request.ExecuteAsync(handler, options, ct)` :

1. le handler reçoit l'`Interaction` et cherche **le** service inscrit dont le type d'interaction
   l'accepte (une `AutocompleteInteraction` va au service de commandes qui accepte les
   `SlashCommandInteraction`) ;
2. crée le scope puis le contexte ;
3. appelle `service.ExecuteAsync(context, services)` ou `ExecuteAutocompleteAsync` ;
4. rend un `ServiceExecutionResult` (`Execution`, `Interaction`).

- **Inscription** (indicatif) : chaque service est rangé avec un type d'interaction (celui du
  constructeur du contexte pour un contexte NetCord, `TInteraction` pour un contexte propre) et un
  délégué `Execute(interaction, scopedProvider)`. Deux services de la même famille dont les types
  se recouvrent (`ApplicationCommandContext` et `SlashCommandContext`) sont refusés à l'ajout
  (`InvalidOperationException`) : NetCord.Hosting exécuterait les deux et le perdant répondrait
  « not found ». Aucun service pour l'interaction reçue : `InvalidOperationException`.
- **Table des contextes** (statique, sans réflexion) : `typeof(TContext)` → (transport, type
  d'interaction, constructeur). Contextes reconnus sans fabrique, chacun avec son jumeau `Http…` :
  `ApplicationCommandContext`, `SlashCommandContext`, `UserCommandContext`,
  `MessageCommandContext`, `EntryPointCommandContext` ; `ComponentInteractionContext`,
  `MessageComponentInteractionContext`, `ButtonInteractionContext`, `StringMenuInteractionContext`,
  `EntityMenuInteractionContext`, `UserMenuInteractionContext`, `RoleMenuInteractionContext`,
  `MentionableMenuInteractionContext`, `ChannelMenuInteractionContext`, `ModalInteractionContext`.
  Les contextes `EntryPoint…` servent à l'enregistrement : aucune requête ne les atteint. Les
  `Base…Context`, sans client, passent par une fabrique. Un autre type passé à la surcharge sans
  fabrique : `NotSupportedException`, qui nomme la surcharge à utiliser
  (`AddApplicationCommands(service, createContext)` ou `AddHttp…`). Les paramètres du lambda de
  fabrique sont typés pour que `TInteraction` soit inféré ; elle reçoit le provider du scope.
- **Autocomplétion** : détectée sur l'**instance** (`ApplicationCommandService<TContext,
  AutocompleteInteractionContext>` ou `…<TContext, HttpAutocompleteInteractionContext>`, du même
  transport que `TContext`). Une requête d'autocomplétion vers un service qui n'est ni l'un ni
  l'autre : `InvalidOperationException`. Un contexte d'autocomplétion **propre** n'est pas pris en
  charge (NetCord ne permet pas de le détecter sans réflexion) : le test compose alors à la main
  avec l'ADR 0007.

## Ce que le test observe

| Situation | `Execution` | `Interaction` | Exception |
| --- | --- | --- | --- |
| le module se termine | succès (`is not IFailResult`) | ce que le bot a envoyé | — |
| précondition refusée, type reader en échec, paramètres, « not found » | `IFailResult` | rien d'ajouté par le harnais | — |
| un type reader **lève** | `IFailResult` (`…TypeReaderExceptionResult`) | rien d'ajouté | — |
| le module lève, y compris une `RestException` de réponse (`40060`…) | — | — | l'exception d'origine, pile conservée |
| une précondition **lève** (`PreconditionExceptionResult`) | — | — | l'exception d'origine |
| le module ne répond pas | succès | `Callback` vaut `null` | — |
| transport `Http`, réponse inline refusée | succès | `RejectedCallbacks` | — |
| aucun service pour ce type d'interaction | — | — | `InvalidOperationException` |

- **L'exception est relancée si et seulement si le résultat de NetCord est un `IExceptionResult`**
  (relancée telle quelle depuis le handler ; la voie directe la propage). `Execution` n'est donc
  jamais un `IExceptionResult`. Contrepartie : l'`InteractionResult` d'une exécution qui lève n'est
  pas rendu ; le test qui veut les deux compose avec `request.ExecuteAsync`.
- **Le critère est le type, pas l'origine.** NetCord range l'exception d'un module dans
  `ExecutionExceptionResult` et celle d'une précondition dans `PreconditionExceptionResult` (deux
  `IExceptionResult`, relancés) ; celle d'un type reader dans
  `SlashCommandTypeReaderExceptionResult` ou `ComponentInteractionTypeReaderExceptionResult`, qui
  portent une `Exception` **sans** implémenter `IExceptionResult` : elle reste un `IFailResult`
  rendu. Le harnais ne corrige pas cette asymétrie ; M2-08 teste les deux cas.
- **Un `IFailResult` est rendu, pas traité** : le harnais n'envoie aucun message d'échec à
  l'utilisateur (rôle du *result handler* de `NetCord.Hosting.Services`, testé avec le vrai host en
  M5).
- **Pas de réponse, pas d'attente** : pour un travail non attendu, `Interactions.WaitForAsync`.
  Le `cancellationToken` n'abandonne que l'attente.

## Composants, modals, commandes texte

- **Composants et modals (M2-09)** : même builder, même `ExecuteAsync`. `AddComponentInteractions`
  inscrit un `ComponentInteractionService<TContext>` ; un bot en a souvent un par type de contexte
  (`ButtonInteractionContext`, `StringMenuInteractionContext`, `ModalInteractionContext`), le
  routage les départage. Le découpage du `custom_id` reste celui de NetCord.
  `Interactions.ModalSubmit(opened)` prend le résultat du clic qui a ouvert le modal.
- **Commandes texte (M3-09)** : un `MESSAGE_CREATE` de la Gateway, pas une interaction. Une voie
  directe avant M3 est rejetée : le JSON d'un message lu par REST n'a ni `guild_id` ni `member`,
  `Message.Guild` et `Message.Channel` viennent du cache du client (vide tant qu'il n'est pas
  connecté), et l'intent `MESSAGE_CONTENT` ne serait pas appliqué. Direction : le test seede un
  message ; la Gateway le dispatche au client connecté du harnais ; le harnais, abonné à
  `MessageCreate`, applique le préfixe, crée le `CommandContext`, exécute et range l'`IExecutionResult`
  par ID de message. Signatures **indicatives**, à fixer par M3-ADR-08B :
  `AddCommands(CommandService<CommandContext> service, string prefix)` sur le builder,
  `WaitForCommandAsync(ulong messageId, CancellationToken)` rendant `IExecutionResult?`. Le
  démarrage du client du harnais, ses intents et l'exécution d'une interaction par dispatch
  (M3-08) relèvent de la même ADR, sur `CreateGatewayClient(configuration)`, `WaitForReadyAsync` et
  `FlushAsync`.

## AOT et trimming

Aucune réflexion ajoutée : pas de `MakeGenericType`, pas de recherche de constructeur, pas de
parcours d'assembly ; la table des contextes compare des `typeof`. Le harnais n'appelle jamais
`AddModule` ni `AddModules` : les exigences de trimming de NetCord s'appliquent là où le test écrit
ces appels. Le package reste `IsAotCompatible` sous `TreatWarningsAsErrors`.

## Tests à écrire

Précondition qui lève (relancée) ; type reader qui lève (`IFailResult` rendu) ;
`RegisterCommandsInGuild` sur une guilde seedée, avec et sans le bot (le `50001` de `BuildAsync`) ;
chevauchement de services refusé ; mélange de transports refusé ; scope libéré à chaque exécution ;
provider sans fabrique de scopes ; échec rendu sans message à l'utilisateur ; sample de M2-T-01
(`/ping`, bouton, modal ; il ne lit pas `Context.Guild` avant M2-10).

## Hypothèses

| Point | Statut | Renvoi |
| --- | --- | --- |
| `CreateGatewayClient()` non démarré suffit aux contextes Gateway (cache vide, REST branché) | prévu ; à vérifier par M2-08 | ADR 0008 § 2 |
| exception d'un module relancée, `IFailResult` rendu | décision de l'utilisateur (2026-11-28) | ADR 0008 § 4 |
