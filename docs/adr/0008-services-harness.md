# 0008 — Harnais NetCord.Services : composition, DI, enregistrement et exécution

- **Statut** : Acceptée
- **Date** : 2026-11-28
- **Auteur** : agent `architect`
- **Tâches liées** : M2-ADR-08, M1-ADR-04B, M2-02, M2-04, M2-05, M2-07, M2-08, M2-09, M2-10,
  M2-11, M2-12, M2-T-01, M3-ADR-09, M3-08, M3-09, M5-ADR-10, PAR-INT-02, PAR-SEAM-01
- **Amendements** :
  - [08B — Client connecté, commandes texte, interaction par dispatch](#amendement-08b--client-connecté-commandes-texte-interaction-par-dispatch)
    (**Proposé**, 2026-12-22) : complète les § 2, § 4 et § 5

## Contexte

L'[ADR 0007](0007-interaction-model.md) livre le cœur : une requête
(`discord.Interactions.SlashCommand(…)`), son exécution par un handler `Func<Interaction, Task>` et
un `InteractionResult`. Un bot écrit avec `NetCord.Services` n'a pas de handler de cette forme : il
a des **modules**, qu'un service NetCord instancie, alimente par un `IServiceProvider` et appelle
avec un **contexte**. Entre la requête et le module, chaque test devrait construire un client,
enregistrer les commandes, caster l'interaction, créer le contexte et un scope, puis lire un
`IExecutionResult` qui a pu avaler une exception. Le harnais écrit ce chemin une fois.

Seams **publics** vérifiés dans `netcord`, tag `1.0.0-beta.30` = `main` @ `bb5f4e13` (détail :
[`docs/technical/services.md`](../technical/services.md)) : les services (`ApplicationCommandService`,
`ComponentInteractionService`, `CommandService`) **attrapent toute exception** de leur
`ExecuteAsync(context, serviceProvider?)` ; l'enregistrement est `RegisterCommandsAsync`, regroupé en
**un** `PUT` par `ApplicationCommandServiceManager` ; chaque contexte se construit avec
`(interaction, client)` (`GatewayClient`, ou `RestClient` pour les jumeaux `Http…`) ; un
`GatewayClient` crée son propre client REST, donc **aucun code hors du package cœur ne peut en
créer un dont `Rest` vise le fake**.

Ergonomie de référence, `shardix` `packages/testing` : `createTestingApplication({ controllers })`
puis `app.executeInteraction(payload)`. Une fabrique, une méthode d'exécution.

## Options

### Option A — Harnais miroir de `NetCord.Hosting.Services`

Le builder possède tout : un `IServiceCollection` interne, `AddApplicationCommandModule<T>()`,
`AddSlashCommand(name, description, handler)`, un contexte créé par réflexion, un *result handler*.
C'est l'exemple de `vision.md` mot pour mot, mais il faut recopier les annotations de trimming de
NetCord, déduire `TContext` du type de base du module, dépendre du conteneur Microsoft, et simuler
à la main un pipeline que M5 testera avec le **vrai** host.

### Option B — Harnais de composition

Le test construit ses services NetCord comme son bot, avec leur configuration. Le harnais ajoute
ce qui manque entre ces services et les requêtes de l'ADR 0007 : clients, enregistrement, routage
par type d'interaction, contexte, scope, résultat.

### Option C — Pas de harnais, des recettes

`request.ExecuteAsync(async i => await service.ExecuteAsync(new SlashCommandContext((SlashCommandInteraction)i, client)))`.
Rien à maintenir, mais chaque test répète l'enregistrement, le cast, le scope et la lecture de
l'`IExecutionResult`, et doit obtenir un `GatewayClient` branché, ce qui est impossible.

## Décision

**Option B.** Le harnais ne possède ni les modules, ni le conteneur, ni un second modèle
d'interaction. Quatre arbitrages ont été tranchés par l'utilisateur le 2026-11-28 : fabrique
Gateway minimale dans le cœur (§ 2), provider fourni par le test (§ 2), exception du module
relancée (§ 4), une seule méthode d'exécution (§ 4). Il a confirmé en review que le harnais crée et
possède toujours ses clients (§ 2).

### 1. Point d'entrée et cycle de vie

```csharp
var commands = new ApplicationCommandService<ApplicationCommandContext>();
commands.AddModule<PingModule>();

await using var bot = await discord.Services().AddApplicationCommands(commands).BuildAsync();
var result = await bot.ExecuteAsync(discord.Interactions.SlashCommand("ping", alice, general.Id));
```

- `discord.Services()` est une méthode d'extension du package Services : elle rend un builder neuf
  sans toucher au fake.
- Le test passe **l'instance** du service. `AddModule<T>`, `AddModules`, les builders de délégués,
  les type readers, le stockage par ID et la localisation restent des appels NetCord, écrits dans
  le test.
- `BuildAsync()` crée le client, enregistre les commandes (§ 3) et rend le harnais ; le builder ne
  sert qu'une fois.
- `FakeDiscordServices` est `IAsyncDisposable` : il libère **son** client, jamais le provider, les
  services NetCord ni le fake. Il se déclare après le fake et se ferme avant lui.
- Tout passe par l'API publique du cœur (ADR 0007, § 7) : pas d'`InternalsVisibleTo`.

**Rejeté :** `AddApplicationCommandModule<T>()` sur le builder (annotations de NetCord à recopier,
`MakeGenericType` pour déduire `TContext`) ; un lambda `AddApplicationCommands<TContext>(s =>
s.AddModule<T>())` (double chaque surcharge pour gagner deux lignes et empêche de réutiliser la
fabrique de services du bot).

### 2. Clients, transport et DI

**Un transport par harnais.** Le type de contexte choisit le transport de l'ADR 0007 : un contexte
à `GatewayClient` s'exécute en `InteractionTransport.Gateway`, un contexte `Http…` en
`InteractionTransport.Http`. Le premier service ajouté fixe le transport ; en ajouter un de
l'autre lève `InvalidOperationException`, car `request.ExecuteAsync` reçoit le transport **avant**
de créer l'interaction. Un bot est Gateway ou HTTP ; un test qui veut les deux crée deux harnais.

**Clients.** Le harnais crée et possède un seul client : `discord.CreateGatewayClient()` en
transport `Gateway`, `discord.CreateRestClient()` en transport `Http`. Il n'accepte **pas** de
client venu du test ou du provider : il ne pourrait pas vérifier qu'il vise ce fake, et un
`RestClient` réel pris dans la racine de composition du bot enverrait les réponses sur le réseau
(`InteractionExecutionOptions.Client` de l'ADR 0007 est, lui, un geste explicite du test). Un client
enregistré dans le provider n'est **pas** `context.Client` : le test qui réutilise la composition
du bot y remplace les clients par ceux du fake. Un client **connecté** devra pouvoir rejoindre le
harnais (M3-ADR-09).

**Ajout au cœur : `FakeDiscord.CreateGatewayClient()`.** L'ADR 0004 reportait toute fabrique Gateway
à M3-ADR-09 ; le besoin arrive en M2 (un module lit couramment `Context.Client.Rest`, et seul le
cœur peut brancher ce client). Cette ADR amende donc l'ADR 0004 d'un membre **sans paramètre** :
REST branché comme `CreateRestClient()`, compression désactivée, un `IWebSocketConnectionProvider`
du fake (qui refuse de se connecter jusqu'à M3-01), appelant propriétaire. M3-ADR-09 garde la main
sur intents, shards et démarrage, par paramètre facultatif ; l'appel sans argument reste valide.
**Rejeté :** n'offrir que les contextes `Http…` jusqu'à M3 ; exposer un `RestClientConfiguration`
branché (un handler partagé par deux clients meurt avec le premier disposé) ; `InternalsVisibleTo`.

**DI.** `UseServices(IServiceProvider)` reçoit le provider du test, qui en reste propriétaire
(conteneur Microsoft, autre conteneur ou implémentation à la main). Sans appel, les services
NetCord reçoivent `null`.

- **Un scope par exécution**, comme `NetCord.Hosting.Services` : si le provider résout
  `IServiceScopeFactory`, le harnais crée un scope asynchrone et le libère avant de rendre la
  main ; sinon il passe le provider tel quel, sans erreur (écart voulu : NetCord.Hosting lève).
- Dépendance ajoutée : `Microsoft.Extensions.DependencyInjection.Abstractions`, seule. Le harnais
  n'enregistre rien dans le provider.

**Rejeté :** un `IServiceCollection` interne avec `ConfigureServices(…)` (dépendance au
conteneur, un seul conteneur possible, un second propriétaire pour les services du bot).

### 3. Enregistrement des commandes

`BuildAsync` appelle le vrai NetCord : un `ApplicationCommandServiceManager` reçoit tous les
services de commandes d'application, puis **un seul** `RegisterCommandsAsync` (un appel par
service effacerait les autres : chaque `PUT` remplace la liste entière).

- **Global par défaut**, comme NetCord.Hosting. `RegisterCommandsInGuild(guildId)` envoie tout dans
  une guilde, seul autre choix de NetCord ; le bot doit appartenir à cette guilde au sens que fixera
  M1-ADR-04B, sinon le `PUT` est refusé.
- Aucun service de commandes : aucun `PUT`, pour ne pas vider un registre que le test a rempli.
- Le `PUT` est une vraie requête : elle figure dans `Recorded.Requests`.
- **Pas de mode dégradé** : une route sans handler propage l'erreur de NetCord.
- Une fois le registre rempli, les requêtes de commande sont validées contre lui et portent le
  vrai `data.id` (M2-11) : le stockage par ID de NetCord fonctionne, et une option mal nommée
  échoue dans le test avant d'atteindre le module.

### 4. Exécution et résultat

`bot.ExecuteAsync(request)` est la seule méthode. Elle prend n'importe quelle requête de l'ADR 0007
et compose `request.ExecuteAsync(handler, options)` : le handler cherche **le** service inscrit
dont le type d'interaction l'accepte, crée le scope et le contexte, appelle
`service.ExecuteAsync(context, services)` (ou `ExecuteAutocompleteAsync`), puis rend un
`ServiceExecutionResult` : l'`IExecutionResult` de NetCord et l'`InteractionResult` de l'ADR 0007.

**Routage.** Deux services de la même famille dont les types d'interaction se recouvrent
(`ApplicationCommandContext` et `SlashCommandContext`) sont refusés à l'ajout : NetCord.Hosting
exécuterait les deux et le perdant répondrait « not found ». Aucun service pour l'interaction
reçue : `InvalidOperationException`, erreur du test. **Contextes** : les contextes de NetCord sont
reconnus par une table statique, sans réflexion ; un contexte propre passe par une fabrique
`(interaction, client, services)`, qui reçoit le provider du scope. L'autocomplétion est détectée
sur l'instance du service.

**Ce que le test observe.**

| Situation | `Execution` | `Interaction` | Exception |
| --- | --- | --- | --- |
| Le module se termine | succès (`is not IFailResult`) | ce que le bot a envoyé | — |
| Précondition refusée, type reader en échec, paramètres, « not found » | `IFailResult` | rien d'ajouté | — |
| Le module (ou une précondition) lève | — | — | l'exception d'origine, pile conservée |
| Le module ne répond pas | succès | `Callback` vaut `null` | — |

- **L'exception est relancée si et seulement si le résultat de NetCord est un `IExceptionResult`**,
  telle quelle ; `Execution` n'est donc jamais un `IExceptionResult`. Un bug de module fait échouer
  le test là où il se produit ; un test d'erreur s'écrit `Assert.ThrowsAsync`. Contrepartie :
  l'`InteractionResult` d'une exécution qui lève n'est pas rendu. Le critère est le type : l'exception
  d'un type reader reste un `IFailResult` rendu (NetCord ne la range pas dans un `IExceptionResult`).
- **Un `IFailResult` est rendu, pas traité** : le message d'échec envoyé à l'utilisateur est le
  rôle du *result handler* de `NetCord.Hosting.Services`, testé avec le vrai host en M5.
- **Pas de réponse, pas d'attente** : pour un travail non attendu, `Interactions.WaitForAsync`.

**Rejeté :** des raccourcis `ExecuteSlashCommandAsync("ping", from:, @in:)` comme dans `vision.md`
et l'ADR 0007, § 7 (il en faudrait un par fabrique de requête et une copie des `With…`) ; rendre
l'`IExceptionResult` (fidèle, mais chaque test devrait le vérifier avant de lire la réponse).

### 5. Composants, modals et commandes texte

**Composants et modals (M2-09).** Même builder, même `ExecuteAsync` : `AddComponentInteractions`
inscrit un `ComponentInteractionService<TContext>` (un bot en a souvent un par type) et le routage
du § 4 les départage. `discord.Interactions.ModalSubmit(opened)` prend le résultat du clic qui a
ouvert le modal.

**Commandes texte : par la Gateway, donc en M3.** Une commande texte est un `MESSAGE_CREATE`, pas
une interaction. Une voie directe avant M3 est rejetée : le JSON d'un message lu par REST n'a ni
`guild_id` ni `member`, `Message.Guild` et `Message.Channel` viennent du cache du client (vide tant
qu'il n'est pas connecté), et l'intent `MESSAGE_CONTENT` ne serait pas appliqué. Direction : le
test seede un message, la Gateway le dispatche au client connecté du harnais, qui applique le
préfixe, exécute et range l'`IExecutionResult` par ID de message. Signature et barrière : à fixer
par M3-ADR-09.

### 6. AOT, trimming, dépendances

- Le harnais n'ajoute **aucune** réflexion : pas de `MakeGenericType`, pas de recherche de
  constructeur, pas de parcours d'assembly. Il n'appelle jamais `AddModule` ni `AddModules` : les
  exigences de trimming de NetCord s'appliquent là où le test écrit ces appels.
- Dépendances : `Enx.NetCord.Testing`, `NetCord.Services`,
  `Microsoft.Extensions.DependencyInjection.Abstractions`. Aucun framework de test
  ([ADR 0002](0002-test-framework-agnostic.md)).

## API publique proposée

Ajout au cœur, sur `FakeDiscord` (amende l'[ADR 0004](0004-fake-discord-public-api.md)) :

```csharp
/// <summary>Creates a caller-owned NetCord gateway client whose REST client targets this fake.</summary>
public GatewayClient CreateGatewayClient();
```

Package `Enx.NetCord.Testing.Services` (corps omis ; constructeurs non publics) :

```csharp
namespace Enx.NetCord.Testing
{
    public static class FakeDiscordServicesExtensions
    {
        /// <summary>Starts describing a harness that runs NetCord services against this fake.</summary>
        public static FakeDiscordServicesBuilder Services(this FakeDiscord discord);
    }
}

namespace Enx.NetCord.Testing.Services
{
    public sealed class FakeDiscordServicesBuilder
    {
        /// <summary>Sets the provider handed to modules and contexts; the caller keeps ownership.</summary>
        public FakeDiscordServicesBuilder UseServices(IServiceProvider services);
        /// <summary>Registers application commands in one guild instead of globally.</summary>
        public FakeDiscordServicesBuilder RegisterCommandsInGuild(ulong guildId);

        /// <summary>Adds an application command service whose context is a NetCord context.</summary>
        /// <exception cref="NotSupportedException">The context is not provided by NetCord; pass a context factory.</exception>
        public FakeDiscordServicesBuilder AddApplicationCommands<TContext>(ApplicationCommandService<TContext> service)
            where TContext : IApplicationCommandContext;
        /// <summary>Adds an application command service with a custom context, run as a Gateway bot.</summary>
        public FakeDiscordServicesBuilder AddApplicationCommands<TInteraction, TContext>(ApplicationCommandService<TContext> service,
            Func<TInteraction, GatewayClient, IServiceProvider?, TContext> createContext)
            where TInteraction : ApplicationCommandInteraction where TContext : IApplicationCommandContext;
        /// <summary>Adds an application command service with a custom context, run as an HTTP bot.</summary>
        public FakeDiscordServicesBuilder AddHttpApplicationCommands<TInteraction, TContext>(ApplicationCommandService<TContext> service,
            Func<TInteraction, RestClient, IServiceProvider?, TContext> createContext)
            where TInteraction : ApplicationCommandInteraction where TContext : IApplicationCommandContext;

        public FakeDiscordServicesBuilder AddComponentInteractions<TContext>(ComponentInteractionService<TContext> service)
            where TContext : IComponentInteractionContext;
        public FakeDiscordServicesBuilder AddComponentInteractions<TInteraction, TContext>(ComponentInteractionService<TContext> service,
            Func<TInteraction, GatewayClient, IServiceProvider?, TContext> createContext)
            where TInteraction : ComponentInteraction where TContext : IComponentInteractionContext;
        public FakeDiscordServicesBuilder AddHttpComponentInteractions<TInteraction, TContext>(ComponentInteractionService<TContext> service,
            Func<TInteraction, RestClient, IServiceProvider?, TContext> createContext)
            where TInteraction : ComponentInteraction where TContext : IComponentInteractionContext;

        /// <summary>Creates the client, registers the application commands against the fake and returns the harness.</summary>
        /// <exception cref="InvalidOperationException">No service was added, or the builder was already used.</exception>
        public Task<FakeDiscordServices> BuildAsync(CancellationToken cancellationToken = default);
    }

    public sealed class FakeDiscordServices : IAsyncDisposable
    {
        /// <summary>Creates the interaction, runs the matching service in a new scope and returns both outcomes.</summary>
        /// <exception cref="InvalidOperationException">The request does not match the state, or no service accepts this interaction.</exception>
        /// <remarks>An exception thrown by the module is rethrown unchanged.</remarks>
        public Task<ServiceExecutionResult> ExecuteAsync(InteractionRequest request, CancellationToken cancellationToken = default);
        public ValueTask DisposeAsync();
    }

    public sealed class ServiceExecutionResult
    {
        /// <summary>Gets the NetCord execution result; a failure implements IFailResult, never IExceptionResult.</summary>
        public IExecutionResult Execution { get; }
        /// <summary>Gets the snapshot of the interaction taken when the service returned.</summary>
        public InteractionResult Interaction { get; }
    }
}
```

Les contextes de commande et de composant fournis par NetCord, avec leurs jumeaux `Http…`, sont
reconnus sans fabrique (liste dans `services.md`) ; les `Base…Context`, sans client, passent par une fabrique.

Exemple (pseudo-code ; `PingModule` est le code du bot) :

```csharp
async Task Ping_GuildChannel_RepliesPong()
{
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test");
    var general = guild.TextChannel("general");
    var alice = guild.Member("alice");

    var commands = new ApplicationCommandService<ApplicationCommandContext>();
    commands.AddModule<PingModule>();
    await using var bot = await discord.Services().AddApplicationCommands(commands).BuildAsync();

    var result = await bot.ExecuteAsync(discord.Interactions.SlashCommand("ping", alice, general.Id));

    Assert.IsNotAssignableFrom<IFailResult>(result.Execution);
    Assert.Equal("Pong!", result.Interaction.Response!.Content);
}
```

Un test avec un service injecté enchaîne de même `UseServices(provider)`, `AddApplicationCommands`,
`AddComponentInteractions(buttons)` et `AddComponentInteractions(modals)`, puis `bot.ExecuteAsync(…)`.

## Conséquences

- Le test écrit deux lignes de plus que l'exemple de `vision.md`, et ce sont celles de son bot :
  aucune API NetCord n'est recopiée, une évolution de `AddModule` ne touche pas le harnais.
- Le harnais teste `NetCord.Services` **nu** : le *result handler*, la pré-exécution et
  `host.AddSlashCommand` relèvent de `NetCord.Hosting.Services` et se testent avec le vrai host (M5).
- La table des contextes suit la liste de NetCord ; un contexte ajouté en amont n'est pas reconnu
  tant qu'elle n'est pas complétée, mais la fabrique sert d'issue.
- **Limites assumées.** Le harnais crée et possède toujours son client ; `RegisterCommandsInGuild`
  est conservé (global ou une guilde, comme NetCord) ; un contexte d'autocomplétion **propre** n'est
  pas pris en charge ; une exécution qui lève ne rend pas son `InteractionResult` ; l'exception d'un
  type reader n'est pas relancée ; les limites de l'enregistrement NetCord (`Register = false`,
  `PUT []`, harnais global multiple, stockage par ID) subsistent.
- **Passages rendus caducs.** Cette ADR fait foi là où ils la contredisent : la fabrique Gateway
  reportée à M3-ADR-09 (ADR 0004, `architecture.md`), le raccourci `bot.ExecuteSlashCommandAsync(…)`
  et les commandes texte « relèvent de M2-ADR-08 » (ADR 0007, § 7), `vision.md`, `AGENTS.md` et la
  skill `fake-interaction` (`CreateCommandsAsync` devient `RegisterCommandsAsync`).
- **Tâches.** M2-07 (le registre rend les commandes dans l'ordre reçu), M2-08, M2-09, M2-10, M2-11 ;
  M3-ADR-09 (surcharge de `CreateGatewayClient`) ; M5 n'utilise pas ce harnais ; à créer :
  `M2-12`, `M3-09`, `PAR-INT-02`, `PAR-SEAM-01`. Détail :
  [`docs/technical/services.md`](../technical/services.md).
- **Parité.** Prépare `services:application-commands`, `services:register-commands`,
  `services:autocomplete`, `services:component-interactions` ; reporte `services:text-commands` à M3 et
  `services:minimal-api` (host) à M5. Aucune ligne promue ni exclue.

---

## Amendement 08B — Client connecté, commandes texte, interaction par dispatch

- **Statut** : Proposé
- **Date** : 2026-12-22
- **Tâche** : M3-ADR-08B (suite : M3-09) ; « § N » désigne une section de l'ADR ; la lettre suit la
  tâche, il n'y a pas d'amendement 08A

### Contexte

Le § 2 laisse le client du harnais non démarré, le § 5 renvoie les commandes texte à la Gateway.
L'[ADR 0009](0009-gateway-fake.md) (§ 7, § 9, § 11) fournit la fabrique à configuration, les barrières
et le terminal `DispatchAsync` ; M3-04 applique `MESSAGE_CONTENT`. Seams vérifiés (`netcord` @
`92e737c`) : `CommandService<TContext>.ExecuteAsync` attrape toute exception ; le préfixe n'existe que
dans `NetCord.Hosting.Services` ; NetCord attrape et journalise l'exception d'un handler Gateway.

### Options

*Démarrage* : **une option du builder**, harnais prêt au retour de `BuildAsync` ; `bot.StartAsync()`
(un état à contrôler à chaque appel) ; un client du test (rejeté au § 2). *Lecture d'une commande* :
`FlushAsync` puis une lecture rendant `null` pour un message ignoré (un `null` passe `is not
IFailResult`, un module suspendu échappe à la barrière) ; **un terminal qui porte la barrière et lève
quand rien n'a été exécuté**.

### Décision

1. **Client connecté (§ 2).** Avec `ConnectGateway(configuration)`, `BuildAsync` crée le client par
   `discord.CreateGatewayClient(configuration)` (ADR 0009, § 9), le démarre et attend
   `WaitForReadyAsync` **avant** d'enregistrer les commandes : au retour, session prête et cache
   rempli. Les intents de la configuration du bot ne sont jamais modifiés ; sans configuration, les
   défauts de NetCord, plus `MessageContent` si le harnais a des commandes texte. `DisposeAsync` ferme
   la session puis libère le client. Refusé sur un harnais `Http` ; sans cet appel ni commandes
   texte, rien ne change. *Rejeté* : connecter toujours ; exposer le client.
2. **Commandes texte (§ 5).** `AddCommands` inscrit **un** `CommandService<TContext>` par harnais et
   implique `ConnectGateway()`. C'est un service du transport `Gateway` : il le fixe, ou est refusé
   sur un harnais `Http` (§ 2 inchangé). À chaque `MESSAGE_CREATE` reçu : préfixe, scope (§ 2),
   contexte (`CommandContext`, ou une fabrique), exécution. Des intents sans `GuildMessages` ni
   `DirectMessages` font échouer `BuildAsync`.
3. **Préfixe** : une chaîne, ou la fonction que le bot donne à `GetPrefixLengthAsync` de
   NetCord.Hosting (longueur, négative si le message n'est pas une commande) : mention du bot,
   plusieurs préfixes et préfixe par guilde passent par elle. Avec une chaîne, le message d'un bot est
   ignoré, comme dans NetCord.Hosting. *Rejeté* : `params string[]`, un préfixe « mention » intégré
   (le harnais testerait sa règle, pas celle du bot).
4. **Lecture : `WaitForCommandAsync(messageId)`.** Elle attend le repos de la Gateway, puis la fin de
   l'exécution de ce message si le module s'est suspendu, sans délai ni sondage. Règles du § 4 :
   `IFailResult` rendu ; exception du module, du préfixe ou de la fabrique **relancée ici**. Aucune
   commande exécutée (message jamais reçu, auteur bot, préfixe absent) : `InvalidOperationException`
   qui dit pourquoi, dont « contenu reçu vide : le client n'a pas demandé `MessageContent` ». La
   réponse du bot, message ordinaire, se lit dans `discord.Recorded`. *Rejeté* : des `Replies` dans le
   résultat (rien ne rattache sûrement une requête à une exécution).
5. **Interaction par dispatch : aucune API de plus.** Sur un harnais connecté, `bot.ExecuteAsync(request)`
   compose `request.DispatchAsync` au lieu de l'exécution directe : NetCord construit l'interaction
   sur le cache réel du client, le harnais la route (§ 4) et rend le même `ServiceExecutionResult`,
   exception relancée. La connexion choisit la voie.
6. **Assertions.** Les trois méthodes de l'amendement 12C de l'[ADR 0012](0012-agnostic-assertions.md)
   gagnent une surcharge sur `TextCommandResult`, mêmes règles ; `ShouldHaveSucceeded` n'y rend rien.

```csharp
// FakeDiscordServicesBuilder
/// <summary>Connects the harness's gateway client during BuildAsync, with the bot's configuration (transport replaced by the fake's).</summary>
public FakeDiscordServicesBuilder ConnectGateway(GatewayClientConfiguration? configuration = null);
/// <summary>Adds the text command service, run for each received message that starts with the prefix; connects the gateway client.</summary>
public FakeDiscordServicesBuilder AddCommands<TContext>(CommandService<TContext> service, string prefix) where TContext : ICommandContext;
/// <summary>Same, with the bot's prefix function: the prefix length, or a negative value when the message is not a command.</summary>
public FakeDiscordServicesBuilder AddCommands<TContext>(CommandService<TContext> service,
    Func<Message, GatewayClient, IServiceProvider?, ValueTask<int>> getPrefixLength) where TContext : ICommandContext;
// Custom context: both overloads also take a last Func<Message, GatewayClient, IServiceProvider?, TContext> createContext.

// FakeDiscordServices
/// <summary>Waits for the Gateway to be idle and for the command of this message to end, then returns NetCord's result.</summary>
/// <exception cref="InvalidOperationException">No command was run for the message; the exception says why.</exception>
/// <remarks>An exception thrown by the module is rethrown unchanged. Do not call from a gateway handler.</remarks>
public Task<TextCommandResult> WaitForCommandAsync(ulong messageId, CancellationToken cancellationToken = default);

/// <summary>NetCord's verdict for one message: Execution is a success or an IFailResult, never an IExceptionResult.</summary>
public sealed class TextCommandResult { public ulong MessageId { get; } public IExecutionResult Execution { get; } }

await using var bot = await discord.Services().AddCommands(commands, "!").BuildAsync(ct);   // pseudo-test
var message = general.Message("!ping", alice.Id);            // seed: a MESSAGE_CREATE for the harness
(await bot.WaitForCommandAsync(message, ct)).ShouldHaveSucceeded();
discord.Recorded.ShouldHaveRequestedOnce($"POST /channels/{general.Id}/messages");
```

### Conséquences

- La séquence de l'ADR 0009, § 11 (seed, `FlushAsync`, lecture) reste valide ; la lecture porte la
  barrière. Un intent privilégié non activé (`FakeDiscordOptions.PrivilegedIntents`) fait échouer
  `BuildAsync` par l'erreur de `WaitForReadyAsync` (4014).
- **Limites assumées** : un service de commandes texte par harnais ; pas de `ShardedGatewayClient` ;
  une exception que le test ne lit pas reste muette ; `MESSAGE_UPDATE` n'exécute rien ; le *result
  handler* de NetCord.Hosting reste à M5.
- **Tâches** : M3-09, qui dépend aussi de M3-08 (point 5). **Parité** : prépare
  `services:text-commands` ; aucune ligne promue. Consignes :
  [`docs/technical/services.md`](../technical/services.md).
