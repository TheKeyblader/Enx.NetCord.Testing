# 0007 — Modèle d'interaction : requêtes, exécution, capture et cycle de vie

- **Statut** : Acceptée
- **Date** : 2026-11-27
- **Auteur** : agent `architect`
- **Tâches liées** : M2-ADR-07, M2-01 à M2-07, M2-ADR-08, M3-ADR-09, M3-08, M5-ADR-10, M5-02 ;
  amendement 07B : M2-ADR-07B, M2-02, M2-03, M2-05, M3-03, M4-REST-01, M5-02 (à ajouter à la
  roadmap : M2-16, M2-17, PAR-ERR-06, PAR-GW-04) ; amendement 07C : M2-ADR-07C, M2-17, M2-03 (à
  ajouter : M2-18) ; amendement 07D : M2-13 (à ajouter : M2-13B à M2-13E)
- **Amendements** :
  - [07B — Éphémères et refus de réponse dans l'état](#amendement-07b--éphémères-et-refus-de-réponse-dans-létat)
    (**Accepté**, 2026-12-02)
  - [07C — Moment du réveil des attentes](#amendement-07c--moment-du-réveil-des-attentes)
    (**Accepté**, 2026-12-03)
  - [07D — Installation par l'utilisateur et contexte `PRIVATE_CHANNEL`](#amendement-07d--installation-par-lutilisateur-et-contexte-private_channel)
    (**Proposé**, 2026-12-22)

## Contexte

Un test doit pouvoir dire « Alice lance `/greet user:bob` dans #general », exécuter le code du bot
et lire ce que Discord aurait affiché : la réponse, son édition après un `defer`, un followup, un
modal. Trois chemins mènent une interaction au bot (appel direct, Gateway, HTTP signé) et deux
ramènent sa réponse (REST, ou corps de la réponse HTTP). Sans modèle commun, chaque chemin aurait
sa propre capture et ses propres règles (`40060`, 15 minutes).

Seams **publics** vérifiés dans `netcord`, tag `1.0.0-beta.30` = `main` @ `bb5f4e13` (fichiers et
types : [`docs/technical/interactions.md`](../technical/interactions.md)) :

- `Interaction.CreateFromJson(JsonInteraction, Guild?, InteractionResponseDelegate, RestClient)` : le
  delegate n'est **pas** un type public (alias d'un `Func<…>`) et le constructeur déréférence sans
  garde `Channel!`, `User!`, `Message!`… : un payload minimal à la shardix fait lever NetCord.
- HTTP (`NetCord.Hosting.AspNetCore`) : le delegate **écrit le callback dans le corps de la réponse
  HTTP** et renvoie `null` ; un second appel lève `InvalidOperationException`.
- Modèles de lecture constructibles : `RestMessage`, `ApplicationCommandOptionChoice`, `Guild`.

Discord, `discord-api-docs` @ `62ab2d50`, `discord-api-spec` @ `65423001` : réponse et followups
**partagent les templates des webhooks** ; `10008`, `10015`, `10062`, `40060` et `50027` sont
listés, mais **aucune page épinglée ne les relie à un endpoint ni à un statut HTTP** : le tableau du
§ 5 dit d'où vient chaque association (`fauxcord` en corrobore trois). `shardix` :
`mockInteraction` puis `executeInteraction(payload)`, lisible, mais le payload est inventé.

## Options

### Option A — Enregistreur dans le delegate (façon shardix)

Construire le `JsonInteraction` à la main et ranger l'`InteractionCallbackProperties` reçu. Seule la
réponse initiale passe par le delegate : édition et followups partent en REST et exigeraient un
second mécanisme ; les règles seraient écrites deux fois, sans preuve que le payload est celui de
Discord.

### Option B — L'interaction est une ressource de l'état ; la capture est côté serveur

Matérialiser l'interaction dans `FakeDiscordState`, produire **un** payload en octets pour les trois
voies et capturer les réponses là où Discord les reçoit (route de callback, routes à jeton, corps
inline en HTTP). Coût : la voie directe dépend des handlers REST d'interaction, et chaque
interaction paie une sérialisation suivie d'une lecture par NetCord.

### Option C — Tout faire passer par la Gateway ou HTTP

Fidèle au transport, sans voie directe : M2 dépendrait de M3 et de M5, et l'objectif n° 1 de
`vision.md` arriverait en dernier.

## Décision

**Option B.** Les sept décisions ci-dessous en découlent.

### 1. Requêtes : décrire le geste de l'utilisateur

`discord.Interactions` crée des **requêtes**. Le contexte obligatoire est positionnel, toujours dans
le même ordre : l'**action** (nom de commande ou `custom_id`), l'**utilisateur**, le **lieu ou la
cible** (salon, message, utilisateur visé), puis les valeurs choisies. Seul le facultatif est
fluent. Utilisateur, salon et message sont des IDs du seed ou de réponses REST.

- Le salon donne le contexte : guilde ⇒ `guild_id`, `guild`, `member` ; DM ⇒ `user`. Pour un
  composant ou une commande de message, le salon vient du message visé.
- `SlashCommand("config roles add", …)` : un à trois segments séparés par une espace (commande,
  groupe, sous-commande). Une méthode par type d'option (`WithString`, `WithUser`…), car `ulong`
  désigne aussi bien un utilisateur, un rôle ou un salon, et le littéral `3` serait ambigu.
- L'autocomplétion est une commande en cours de saisie : `SlashCommand(…).Autocomplete("query", "har")`.
  `ModalSubmit(opened)` reprend le modal affiché ; `ModalSubmit(customId, user, channel)` teste un
  handler isolé.

**Validation.** Un appel fluent ne vérifie que ses arguments (`ArgumentException`). Tout ce qui
dépend de l'état est vérifié à l'exécution, sous le verrou, avant tout commit (références absentes,
utilisateur non membre, composant désactivé ou d'un autre type, éphémère visé par un autre que son
destinataire, salon d'une guilde dont le bot n'est pas membre : amendement 04B de l'[ADR 0004](0004-fake-discord-public-api.md)…).
Ces fautes sont celles du test : `InvalidOperationException` locale, jamais une erreur Discord.

Pour une commande, la validation suit le registre (M2-07, appliqué par M2-11) : les commandes
**visibles** sont celles de la guilde du salon et les globales (à nom et type égaux, la guilde
prime). Un nom connu donne `data.id` et `data.type` et valide options, types, requises, choix et
bornes ; un nom inconnu lève une `InvalidOperationException` qui liste les noms visibles. Sans
commande visible, la commande est *ad hoc* : validation structurelle seule, `data.id` alloué au
premier usage puis **stable par (nom, type)**, pour qu'un service NetCord indexé par `data.id` la
retrouve.

**Rejeté :** un builder par objet JSON (le test réécrirait le protocole) ; un mode strict/lenient
dans `FakeDiscordOptions` ; des composants *ad hoc* sans message (NetCord exige `message`).

### 2. Un seul payload, lu par NetCord

Une mutation d'état crée l'interaction, puis le fake projette hors verrou un DTO interne et le
sérialise avec `FakeDiscordJsonContext` ([ADR 0006](0006-wire-serialization.md)). **Ces octets sont
les mêmes pour les trois voies.** La voie directe les relit avec le `JsonTypeInfo<JsonInteraction>`
de `Discord.SerializerOptions` puis appelle `Interaction.CreateFromJson` : construire le
`JsonInteraction` par ses setters est rejeté (deux projections à aligner, et la voie directe ne
prouverait plus la forme JSON).

Tous les champs viennent de l'état, aucun n'est inventé par la requête : ID et jeton
(déterministes, retrouvés par un index sans jamais être décodés), guilde, salon, membre ou
utilisateur, permissions calculées par la fonction **unique** de l'état, `data.resolved` et le
`message` de l'état pour un composant, éphémère compris.

**Journal.** `interaction_token` et `webhook_token` sont masqués ([ADR 0004](0004-fake-discord-public-api.md),
[0005](0005-rest-routing-and-pipeline.md)) et absents d'`InteractionResult`. Le pipeline rattache une
requête REST à son interaction à l'enregistrement, sans dépendre du handler (route de callback :
`interaction_id` ; routes `/webhooks/…` : le jeton ; un jeton inconnu ne rattache rien).

### 3. Trois voies, une capture

| Voie | Livraison | Réponse initiale | Jalon |
| --- | --- | --- | --- |
| Directe, transport `Gateway` | `CreateFromJson` puis le handler du test | delegate ⇒ `client.SendInteractionResponseAsync` ⇒ REST | M2 |
| Directe, transport `Http` | idem, `guild: null` | delegate ⇒ `callback.Serialize()` ⇒ entrée inline ; renvoie `null` | M2 |
| Gateway | dispatch `INTERACTION_CREATE` à un `GatewayClient` connecté | REST, par NetCord | M3-08 |
| HTTP signée | POST des octets signés vers l'endpoint du bot | corps de la réponse HTTP ⇒ entrée inline | M5-02 |

Les deux transports de la voie directe reproduisent ce que NetCord construit pour un bot Gateway
(guilde du cache, réponse REST) et pour un bot HTTP (pas de guilde, réponse inline). Le transport
`Http` suit `HttpInteractionParser` : `SendResponseAsync` renvoie `null` et **ne lève jamais de
`RestException`** (un refus n'apparaît que dans `RejectedCallbacks`) ; un second appel lève
`InvalidOperationException` (pas une tentative refusée) ; répondre par
`client.SendInteractionResponseAsync` reste possible, c'est l'entrée REST. Seule différence voulue :
la voie directe **propage** l'exception du handler.

La capture ne connaît pas la voie : le handler de `POST /interactions/{interaction_id}/{interaction_token}/callback`
(anonyme admis) et l'entrée inline `(interactionId, contentType, octets)` mènent à **la même mutation
d'état**, avec le même validateur ; l'entrée inline, sans authentification ni interception,
n'écrit pas dans `Recorded.Requests`. Suites et
réponse originale passent toujours par REST, un handler par clé `…/webhooks/{webhook_id}/{webhook_token}…`
(`webhook_id` = application ⇒ jeton d'interaction, sinon webhook, M4-REST-02). Pas de requête
publique pour `PING` ni `PRIMARY_ENTRY_POINT` (non-objectif de `vision.md`).

### 4. `InteractionResult` et barrières

`InteractionResult` est une **photographie détachée**, ce que voit l'utilisateur qui a déclenché
l'interaction, éphémères compris : `Callback` (type, `data`, `Entry`), `Response` (la réponse
originale **dans son état courant**, `null` si absente ; pour 6 et 7, le message du composant),
`Followups`, `Modal`, `AutocompleteChoices`, `RejectedCallbacks` (tentatives de réponse initiale
**refusées**, dans l'ordre : type, statut, code, entrée, `Elapsed`) et `Requests` (entrées de
`Recorded.Requests` rattachées à l'interaction). Les cinq premiers membres sont lus dans l'état.
`Requests` et `RejectedCallbacks` sont des **observations**, tenues avec le journal : un refus
n'écrit rien dans l'état (ADR 0003). Les messages sont des `RestMessage` NetCord construits à partir
du JSON que le fake renverrait : pas de miroir du modèle de message. *Rejeté :* un type
`InteractionMessage` propre, et le `JsonElement` seul.

> **[Amendement 07B](#amendement-07b--éphémères-et-refus-de-réponse-dans-létat), § 5 et § 6
> (accepté).** `RejectedCallbacks` est lu dans l'état ; `Callback` gagne `Entry`.

**Attendre sans horloge**, par trois barrières, jamais par polling ni délai réel : (1) voie
directe : `ExecuteAsync` attend la tâche du handler, tout ce que le bot a attendu est committé et
journalisé, une exception du handler est propagée ; (2) `WaitForAsync(interactionId, condition)` :
la condition est évaluée sur une photographie, puis réévaluée après chaque **changement
observable** (commit qui touche l'interaction ou un de ses messages, requête rattachée ajoutée au
journal, refus enregistré), seul garde-fou le `CancellationToken` du test ; (3) voies Gateway et
HTTP : barrière propre à la voie (M3-ADR-09, M5-ADR-10), sinon la **première tentative** de réponse
initiale, acceptée ou refusée pour de bon (un 429 est exclu : NetCord réessaie). `GetResult` et
`WaitForAsync` lèvent `InvalidOperationException` pour un ID inconnu et `ObjectDisposedException`
après la fermeture ; `DisposeAsync` fait échouer les attentes en cours.

### 5. Règles de cycle de vie

Chaque règle est un contrôle de la mutation, sous le verrou, à l'instant lu une fois sur le
`TimeProvider` ; `Δ` = instant courant − création. Les refus passent par `DiscordError`.

| Règle | Comportement du fake | Source |
| --- | --- | --- |
| Interaction inconnue, jeton qui n'est pas le sien | callback ⇒ 404 `10062` | non documenté ; corroboré par fauxcord |
| Réponse initiale unique | second callback ⇒ 400 `40060` (inline : même refus, tracé sans exception) | code documenté ; statut corroboré |
| Délai de 3 s | callback avec `Δ ≥ 3 s` ⇒ 404 `10062` | délai documenté ; code observé |
| Type de callback interdit | 6 et 7 hors composant et modal ; 9 sur modal ; 1 hors `PING` ⇒ 400 `50035` | matrice documentée ; code : hypothèse |
| Autocomplétion | n'accepte que 8, et 8 n'est accepté que par elle ⇒ 400 `50035` | hypothèse |
| `LAUNCH_ACTIVITY` (12) | accepté hors autocomplétion, acquitte sans message ; `activity_instance.id` déterministe | portée : hypothèse |
| Jeton jamais émis | routes à jeton ⇒ 401 `50027` | hypothèse ; fauxcord : `10015` |
| Jeton de 15 min | routes à jeton avec `Δ ≥ 15 min` ⇒ 401 `50027` | durée documentée ; code observé |
| Pas encore de réponse initiale | routes à jeton ⇒ 404 `10015` | observé ; fauxcord accepte |
| Réponse originale absente | supprimée, ou callback 8, 9, 12 ⇒ 404 `10008` | non documenté ; corroboré |
| `defer` (type 5) | crée le message `LOADING` (+ `EPHEMERAL` si demandé, seul drapeau admis) ; `PATCH @original` le remplit | documenté |
| Premier followup après un type 5 | édite le message en attente, ne crée rien, ignore le drapeau éphémère | documenté |
| Followup | crée un message, `wait` toujours vrai ; `thread_id`, `username`, `avatar_url` **ignorés** | hypothèse (ignorer plutôt que refuser) |
| Éphémère (64) | message lisible et modifiable par les routes à jeton ; inconnu (`10008`) des routes de salon ; pas de dispatch Gateway au bot | drapeau documenté ; reste observé |
| `with_response` | `True`, `true` ou `1` ⇒ 200 et `InteractionCallbackResponse` ; sinon 204 | documenté |

> **[Amendement 07B](#amendement-07b--éphémères-et-refus-de-réponse-dans-létat), § 2 à § 4
> (accepté).** Ligne « Éphémère (64) » : le message part avec son salon, et le bot **reçoit** ses
> éphémères par la Gateway (règle corrigée d'après `gateway-events.mdx`). S'ajoutent les réponses
> des routes à jeton quand le salon a disparu.

**Deux hypothèses arbitrées** (`PAR-ERR-01` doit les confirmer). Jeton jamais émis : `50027`
plutôt que le `10015` de fauxcord (seul le jeton est en cause ; `10015` reste réservé au jeton
valide dont l'interaction n'a pas de réponse). Paramètres non supportés d'un followup : ignorés,
car un refus à tort ferait échouer en test un bot qui fonctionne en production.

**Ordre des contrôles.** La validation structurelle reste à l'étape 3 de l'ADR 0005 (`50109`,
`50035`) et ne lit pas l'état : un callback mal formé vers une interaction inconnue reçoit `50035`,
pas `10062`. Dans la mutation : existence, expiration, acquittement, type de callback permis, puis
contenu dépendant de l'état ; les bornes sont exclusives. **Le délai de 3 s n'est pas simulé, il est
comparé** : avec l'horloge fixe par défaut `Δ` vaut zéro, et la règle ne joue que si l'horloge avance
(par exemple `RestEffect.Delay`) ; le diagnostic est dans `RejectedCallbacks` (`10062`, `Elapsed ≥ 3 s`).

### 6. État et faits

Extension de l'ADR 0003, même verrou, même atomicité, pas de second modèle.

- **Interaction** : entité interne, indexée par ID et par jeton, jamais purgée (un jeton expiré
  doit rester reconnu).
- **Messages** : réponse et followups sont de **vrais messages** du dictionnaire de l'ADR 0003
  (auteur : l'application), liés à leur interaction et, s'ils sont éphémères, à l'utilisateur qui
  les voit. La visibilité appartient à la **lecture d'état** : les lectures « par salon » ignorent
  les éphémères, les lectures « par jeton » les incluent.
- **Atomicité** : un callback valide commit en une mutation l'acquittement, le message et leurs
  faits. Un refus ne laisse ni acquittement, ni message, ni fait ; sa trace est une observation de
  `Recording/`, ajoutée hors verrou : par le pipeline à l'enregistrement pour REST, par l'entrée
  inline sinon, **avant** que la main revienne au bot.
- **Faits** : `InteractionCreated` porte la photographie et la voie ; M3 n'en tire
  `INTERACTION_CREATE` que pour la voie Gateway (le bot reçoit d'abord les dispatchs des faits
  antérieurs). Les messages réutilisent `MessageCreated`, `MessageUpdated`, `MessageDeleted` ;
  l'acquittement seul ne produit aucun fait.
- **Barrières** : un waiter arme son signal **avant** de prendre sa photographie. Un commit qui
  touche l'interaction ou un de ses messages, l'ajout au journal d'une requête rattachée et
  l'enregistrement d'un refus réveillent les signaux armés, toujours **après** avoir relâché le
  verrou et sans continuation synchrone. Aucun réveil perdu, et la condition du test ne s'exécute
  jamais sous le verrou.

> **[Amendement 07B](#amendement-07b--éphémères-et-refus-de-réponse-dans-létat) (accepté).**
> **Messages** : les éphémères ont leur propre dictionnaire (§ 1) ; **atomicité** : la trace d'un
> refus est gardée avec l'interaction (§ 5) ; **faits** : la Gateway met en forme les faits d'un
> éphémère (§ 2) ; un éphémère part avec son salon (§ 3).
> **[Amendement 07C](#amendement-07c--moment-du-réveil-des-attentes) (accepté).** **Barrières** :
> le signal est levé **sous** le verrou, avec des continuations asynchrones ; un seul signal sert
> toutes les attentes du fake.

### 7. Frontière avec M2-ADR-08

Cette ADR livre le cœur : requêtes, exécution d'un handler d'interaction, résultat, règles.
M2-ADR-08 compose par-dessus, sans accès interne : services NetCord et `IServiceProvider`,
enregistrement des commandes, choix du contexte (donc du transport), `service.ExecuteAsync` dans le
handler. Les commandes texte (`MESSAGE_CONTENT`) ne sont pas des interactions.

> **Amendée par l'[ADR 0008](0008-services-harness.md), § 4 et 5 (2026-11-28).** Le raccourci
> `bot.ExecuteSlashCommandAsync(…)` n'est pas retenu : le harnais offre `bot.ExecuteAsync(request)`.
> Signature et barrière des commandes texte : M3-ADR-09.

## API publique proposée

Namespace `Enx.NetCord.Testing` ; constructeurs non publics, sauf celui d'`InteractionExecutionOptions`.
`FakeDiscord` gagne `public FakeDiscordInteractions Interactions { get; }`.

```csharp
public sealed class FakeDiscordInteractions
{
    public SlashCommandRequest SlashCommand(string name, ulong user, ulong channel);   // "command", "command sub", "command group sub"
    public InteractionRequest UserCommand(string name, ulong user, ulong channel, ulong targetUser);
    public InteractionRequest MessageCommand(string name, ulong user, ulong targetMessage);
    public InteractionRequest Button(string customId, ulong user, ulong message);
    public InteractionRequest StringMenu(string customId, ulong user, ulong message, params string[] values);
    public InteractionRequest UserMenu(string customId, ulong user, ulong message, params ulong[] users);
    public InteractionRequest RoleMenu(string customId, ulong user, ulong message, params ulong[] roles);
    public InteractionRequest MentionableMenu(string customId, ulong user, ulong message, params ulong[] mentionables);
    public InteractionRequest ChannelMenu(string customId, ulong user, ulong message, params ulong[] channels);
    public ModalSubmitRequest ModalSubmit(string customId, ulong user, ulong channel);  // a modal not tied to a displayed one
    public ModalSubmitRequest ModalSubmit(InteractionResult opened);                    // the modal shown by a previous interaction

    public InteractionResult GetResult(ulong interactionId);   // a fresh detached snapshot
    public Task<InteractionResult> WaitForAsync(ulong interactionId, Func<InteractionResult, bool> condition, CancellationToken cancellationToken = default);
}

public abstract class InteractionRequest
{
    public InteractionRequest WithLocale(string locale);                                // defaults to en-US
    public Task<InteractionResult> ExecuteAsync(Func<Interaction, ValueTask> handler, InteractionExecutionOptions? options = null, CancellationToken cancellationToken = default);
    [OverloadResolutionPriority(1)]
    public Task<InteractionResult> ExecuteAsync(Func<Interaction, Task> handler, InteractionExecutionOptions? options = null, CancellationToken cancellationToken = default);
}

public sealed class SlashCommandRequest : InteractionRequest
{
    public new SlashCommandRequest WithLocale(string locale);
    public SlashCommandRequest WithString(string name, string value);
    public SlashCommandRequest WithInteger(string name, long value);
    public SlashCommandRequest WithNumber(string name, double value);
    public SlashCommandRequest WithBoolean(string name, bool value);
    public SlashCommandRequest WithUser(string name, ulong userId);
    public SlashCommandRequest WithChannel(string name, ulong channelId);
    public SlashCommandRequest WithRole(string name, ulong roleId);
    public SlashCommandRequest WithMentionable(string name, ulong id);
    public SlashCommandRequest WithAttachment(string name, string fileName, ReadOnlyMemory<byte> content, string? contentType = null);
    public InteractionRequest Autocomplete(string focusedOption, string input, ApplicationCommandOptionType type = ApplicationCommandOptionType.String);
}

public sealed class ModalSubmitRequest : InteractionRequest   // the other field kinds follow the same scheme (M2-05)
{
    public new ModalSubmitRequest WithLocale(string locale);
    public ModalSubmitRequest WithText(string customId, string value);
    public ModalSubmitRequest WithValues(string customId, params string[] values);
}

public enum InteractionTransport { Gateway = 0, Http = 1 }   // as a Gateway bot, or as an HTTP bot (inline response, no REST error)
public sealed class InteractionExecutionOptions
{
    public InteractionTransport Transport { get; init; }
    public RestClient? Client { get; init; }                  // null: a client owned by the fake; otherwise it must target this fake
}

public sealed class InteractionResult
{
    public ulong InteractionId { get; }
    public InteractionCallbackSnapshot? Callback { get; }        // accepted initial response, or null
    public RestMessage? Response { get; }                        // original response, current state, or null
    public IReadOnlyList<RestMessage> Followups { get; }         // creation order
    public InteractionModal? Modal { get; }
    public IReadOnlyList<ApplicationCommandOptionChoice>? AutocompleteChoices { get; }
    public IReadOnlyList<RecordedRestRequest> Requests { get; }  // attached to this interaction, recording order
    public IReadOnlyList<RejectedInteractionCallback> RejectedCallbacks { get; }
}

public sealed class InteractionCallbackSnapshot
{
    public InteractionCallbackType Type { get; }
    public JsonElement? Data { get; }
    public bool IsDeferred { get; }
    public bool IsEphemeral { get; }
    public InteractionCallbackEntry Entry { get; }               // amendment 07B, § 6
}
public sealed class RejectedInteractionCallback
{
    public InteractionCallbackType? Type { get; }
    public HttpStatusCode StatusCode { get; }
    public int ErrorCode { get; }
    public InteractionCallbackEntry Entry { get; }
    public TimeSpan Elapsed { get; }
}
public enum InteractionCallbackEntry { Rest = 0, Inline = 1 }
public sealed class InteractionModal { public string CustomId { get; } public string Title { get; } public JsonElement Components { get; } }
```

**Deux surcharges de handler.** `Func<Interaction, ValueTask>` est la forme des handlers NetCord ;
`Func<Interaction, Task>` accepte `i => i.SendResponseAsync(…)`. Telles quelles, elles rendent
ambigu tout lambda `async` (CS0121) ; `OverloadResolutionPriority(1)` sur la surcharge `Task` lève
l'ambiguïté (C# 13 côté appelant). **`cancellationToken`** : vérifié avant la création ; ensuite il
n'abandonne que l'**attente**, le handler n'est ni interrompu ni informé.

Exemple (pseudo-code ; `GreetHandler` est le code du bot) :

```csharp
var result = await discord.Interactions.SlashCommand("greet", alice, general.Id)
    .WithUser("user", bob)
    .ExecuteAsync(i => GreetHandler.HandleAsync((SlashCommandInteraction)i));

Assert.Equal(InteractionCallbackType.Message, result.Callback!.Type);
Assert.Equal($"Hello <@{bob}>!", result.Response!.Content);
```

## Conséquences

- Une règle écrite une fois vaut pour les trois voies, et la voie directe prouve le JSON que la
  Gateway et HTTP enverront. Le prix : l'interaction reste en mémoire jusqu'à la fin du fake, et
  chaque interaction coûte une sérialisation et deux lectures par NetCord.
- Le fake ne voit pas le travail que le bot lance sans l'attendre : `WaitForAsync` le rend
  observable, mais un bot qui ne répond jamais bloque le test jusqu'à son annulation. Le transport
  `Http` exige de lire `RejectedCallbacks`.
- Un `RestMessage` du résultat garde le client du fake. Pas de nouvelle dépendance ni de réflexion ; si `Discord.SerializerOptions` ne fournit pas les
  métadonnées de `JsonApplicationCommandOptionChoice`, `AutocompleteChoices` devient un petit type propre.
- **Tâches et parité** : voir l'en-tête, la roadmap et `docs/parity/` ; à créer : `M2-10`
  (`Interaction.Guild`), `M2-11`, `PAR-INT-01`, `PAR-ERR-01` (confirmer les statuts et libellés du
  § 5). Détail : [`docs/technical/interactions.md`](../technical/interactions.md).

---

## Amendement 07B — Éphémères et refus de réponse dans l'état

- **Statut** : Accepté
- **Date** : 2026-12-02
- **Auteur** : agent `architect`
- **Tâche** : M2-ADR-07B (revue de M2-02 ; UR-040, validé le 2026-12-02)

### Contexte

M2-02 a livré la réponse initiale en s'écartant de cette ADR : éphémères dans un second dictionnaire,
refus gardés dans l'état, `InteractionCallbackSnapshot.Entry` public. L'utilisateur les a validés
(UR-040) et a ajouté : **un message éphémère part avec son salon**. Les docs épinglées disent aussi
que le bot reçoit ses éphémères par la Gateway, ce que le § 5 niait ; aucune page ne dit ce que
deviennent les messages d'une interaction quand son salon est supprimé.

### Options

**Éphémère** : *A — un seul dictionnaire, filtré à la lecture* ; *B — deux dictionnaires*.
**Refus** : *A — dans `Recording/`* ; *B — trois sources fusionnées à la lecture* ; *C — une liste
par interaction, dans l'état* (un seul ordre).

### Décision

**B pour les éphémères, C pour les refus.** « § N » désigne une section de cet amendement, « § N de
l'ADR » une section du texte initial.

#### 1. Deux dictionnaires de messages

Les messages de salon et les messages d'interaction qui portent le drapeau 64 vivent dans deux
dictionnaires : même entité, même verrou, même espace d'IDs. **La place d'un message est fixée à sa
création.** **Un éphémère n'entre pas dans le salon** (ni index, ni `last_message_id`, ni pins) :
pour les opérations par salon, cet ID n'existe pas. **Invariant** : tout message a son salon dans
l'état.

#### 2. Visibilité

Routes de salon : un éphémère est inconnu (404 `10008`) et absent des listes. Routes à jeton : lu,
modifié, supprimé, si c'est un message de l'interaction du jeton ; tout autre `message_id` lui est
inconnu (404 `10008`, hypothèse). `InteractionResult` : visible. Composant : par son destinataire seul.

**Gateway : la règle du § 5 de l'ADR est corrigée.** Le bot reçoit ses propres messages éphémères,
sous l'intent `DIRECT_MESSAGES`, sans `guild_id` ni `member` (`MESSAGE_DELETE` : extension, même
règle, hypothèse ; shard 0). L'état ne change pas ; M3-03 les met en forme au lieu de les écarter.

#### 3. Purge avec le salon

**Retirer un salon de l'état retire ses messages des deux dictionnaires, dans le même commit**, par
une seule fonction interne que tous les chemins empruntent : suppression d'un salon de guilde
([ADR 0013](0013-channel-hierarchy-and-types.md), § 3), départ du bot d'un group DM
([ADR 0014](0014-private-channels-dm-and-group-dm.md), § 4), plus tard un thread et toute
suppression de guilde. Elle ne publie aucun fait par message. **L'interaction reste** : `Response`
vaut `null`, `Followups` ne liste que les messages existants, les attentes `WaitForAsync` sont
réveillées ; un composant d'un message purgé lève `InvalidOperationException`. *Rejeté :* garder les
éphémères orphelins ; un `MessageDeleted` par éphémère purgé.

#### 4. Routes à jeton quand le salon a disparu

Les contrôles du § 5 de l'ADR passent d'abord (`50027`, puis `10015`). Ensuite : `@original` et
`…/messages/{message_id}` ⇒ 404 `10008` ; un followup, premier après un `defer` compris ⇒ 404
`10003` (une seule règle : « créer un message dans un salon disparu ⇒ `10003` », déjà celle des
callbacks 4 et 5). **Hypothèses** : aucune source ne tranche ; Discord pourrait garder l'éphémère et
répondre 200 (UR-040). *Rejeté :* `10003` partout ; `10015`.

#### 5. Refus de réponse initiale : une liste dans l'état

Chaque interaction garde, dans l'ordre, **toutes** ses tentatives de réponse initiale refusées :
type, raison ou couple statut/code, entrée (REST ou inline), `Elapsed`. Pour un refus d'état, statut
et code sont tirés de la **raison** à la lecture, par la table qui construit la réponse REST : le
résultat ne peut pas dire autre chose que la réponse faite au bot.

**Qui écrit** : celui qui décide du refus, sous le verrou et **avant** que la main revienne au bot :
la mutation (règles du § 5 de l'ADR) ; le pipeline REST, à l'étape 6 et **avant** le journal, pour
ce que le handler n'a pas vu (validation, interception) ; l'entrée inline. Une tentative n'est
jamais comptée deux fois ; rien n'est écrit pour une interaction inconnue, une faute locale ou une
annulation.

**Une observation, pas une ressource** : aucun handler de `Rest/` ni la Gateway ne la lit, elle ne
décide d'aucune règle, son ajout ne publie aucun `StateChange`, et elle n'a pas de borne. Une
photographie lit d'abord le journal puis l'état en une fois : tout ce que `Requests` montre a déjà
son effet dans le reste. *Rejeté :* faire écrire tous les refus par les entrées.

**`WaitForAsync`.** Trois sources de réveil : un commit qui touche l'interaction ou un de ses
messages (dont le retrait de son salon, § 3), un refus ajouté, une requête rattachée ajoutée au
journal. Le signal est toujours armé avant la photographie et levé après le relâchement du verrou.

> **[Amendement 07C](#amendement-07c--moment-du-réveil-des-attentes) (accepté, 2026-12-03).** Le
> signal est levé **sous** le verrou, avec des continuations asynchrones.

#### 6. `InteractionCallbackSnapshot.Entry`

Le membre est **public**, de type `InteractionCallbackEntry` : il dit par où la réponse acceptée est
arrivée, indépendamment du transport. *Rejeté :* `IsInline` ; le nommer `Transport`.

### API publique proposée

Aucune signature ne change ; un membre est consigné :
`public InteractionCallbackEntry Entry { get; }` sur `InteractionCallbackSnapshot`.

### Conséquences

- Une route de salon ne peut plus montrer un éphémère par oubli ; le prix : une seule fonction de
  retrait de salon, imposée à tout chemin futur. `RejectedCallbacks` a une source et un ordre
  exacts ; le prix : l'état porte une liste que Discord n'a pas.
- Tâches : voir la roadmap (`M2-16`, `M2-17`, `PAR-ERR-06`, `PAR-GW-04`) ; détail dans
  [`state.md`](../technical/state.md) et [`interactions.md`](../technical/interactions.md).

---

## Amendement 07C — Moment du réveil des attentes

- **Statut** : Accepté
- **Date** : 2026-12-03
- **Auteur** : agent `architect`
- **Tâche** : M2-ADR-07C (suite de la revue de M2-17)

### Contexte

Le § 6 de l'ADR et le § 5 de l'amendement 07B disent que le signal de réveil d'une attente est levé
**après** le relâchement du verrou de l'état. M2-17 l'a livré **sous** le verrou, et sa revue
l'a accepté ; l'ADR 0003 écrit déjà le flux de la Gateway sous le même verrou, sans continuation
synchrone.

### Options

*A — lever après le relâchement* : chaque mutation porte une note de réveil jusqu'à la sortie de son
verrou, et un chemin oublié est un réveil perdu, donc un test bloqué sans diagnostic. *B — lever
sous le verrou, avec des continuations asynchrones* : une fonction privée, là où le changement se
décide ; la sûreté tient à une option de création du signal.

### Décision

**B.** Les deux garanties du texte initial (aucun réveil perdu, aucun code du test sous le verrou)
sont tenues :

1. **Levé sous le verrou**, à n'importe quel moment de la mutation, y compris avant d'écrire ;
   remplacement et levée vont ensemble (la photographie suivante arme le neuf).
2. **Aucun code d'un waiter sous le verrou** : le signal est créé avec
   `RunContinuationsAsynchronously`.
3. **Jamais d'état intermédiaire** : un waiter réveillé reprend le verrou pour sa photographie et
   voit le commit entier. **Aucun réveil perdu** : le signal est armé avant la lecture.
4. **L'option est l'invariant** : tout signal passe par une fabrique unique ; sans l'option, le
   verrou étant réentrant, la continuation lirait l'état au milieu de la mutation.

**Un signal pour tout le fake** : le contrat est « condition réévaluée **au moins** après chaque
changement observable de son interaction ». *Rejeté :* un signal par interaction. Deux règles valent
pour les sources de réveil à venir (M2-03) : le signal est armé avant la lecture de **chaque** source
qu'il garde ; le compléter n'exécute jamais le code d'un waiter, y compris au `DisposeAsync`.

### API publique proposée

Aucune signature ni aucun contrat ne change.

### Conséquences

- Le prix : la sûreté dépend d'une option que le système de types n'impose pas, tenue par la
  fabrique unique et par `M2-18` (test de condition qui ne rend la main qu'une fois revenu l'appel
  REST du bot ; garde d'`Architecture/` sur `RunContinuationsAsynchronously`).
- Une attente n'est pas terminée au retour de l'appel qui l'a réveillée : le test attend la tâche
  de `WaitForAsync`. Aucune ligne de parité concernée.

---

## Amendement 07D — Installation par l'utilisateur et contexte `PRIVATE_CHANNEL`

- **Statut** : Proposé
- **Date** : 2026-12-22
- **Auteur** : agent `architect`
- **Tâche** : M2-13 (implémentation : M2-13B)

### Contexte

Le fake ne produit que le payload d'une installation de guilde : une requête dans une guilde sans le
bot ou dans un group DM est refusée (amendement 04B de l'[ADR 0004](0004-fake-discord-public-api.md),
§ 4 ; [ADR 0014](0014-private-channels-dm-and-group-dm.md), § 4) et `integration_types` n'est pas lu.
Discord livre pourtant ces interactions à une application **installée par l'utilisateur**
(`receiving-and-responding.mdx`, `application-commands.mdx`, `discord-api-docs` @ `f97af663`), et
NetCord en expose les champs (`Interaction.AuthorizingIntegrationOwners`, `Context`, `netcord` @ `92e737c`).

### Décision

#### 1. `WithUserInstall()` : une option de la requête

La requête dit que **l'invocateur a installé l'application sur son compte**. L'installation de guilde
reste lue dans l'état : le bot est membre de la guilde, ou le salon est son DM. Sans cet appel, rien
ne change.

| Lieu | Sans `WithUserInstall()` | Avec |
| --- | --- | --- |
| Guilde dont le bot est membre | `{"0": guilde}`, `context` 0 | `{"0": guilde, "1": invocateur}`, `context` 0 |
| Guilde sans le bot | refus local | `{"1": invocateur}`, `context` 0 |
| DM avec le bot | `{"0": "0"}`, `context` 1 | `{"0": "0", "1": invocateur}`, `context` 1 |
| Group DM | refus local | `{"1": invocateur}`, `context` 2 |

Les autres contrôles du § 1 de l'ADR demeurent (invocateur membre de la guilde ou participant du
salon, salon à messages). *Rejeté :* l'installation dans l'état (une entité et un seed pour un fait
que le bot n'observe que dans un payload) ; un paramètre des fabriques (§ 1 de l'ADR : seul le
facultatif est fluent) ; `AuthorizedBy(userId)` (pour une commande, celui qui autorise est l'invocateur).

#### 2. Payload

**Guilde sans le bot** : `guild_id`, `guild` et `member` comme dans toute guilde, `Interaction.Guild`
`null` dans les deux transports (le cache du bot l'ignore), `app_permissions` = les permissions de
**l'invocateur** réduites à celles qu'une réponse utilise (`ATTACH_FILES`, `EMBED_LINKS`,
`MENTION_EVERYONE`, `USE_EXTERNAL_EMOJIS` : hypothèse). **Group DM** : `user`, salon partiel de type 3,
`app_permissions` = les trois premières (documenté). Avec la clé `"0"`, `app_permissions` reste celui
du bot.

#### 3. Commandes visibles

`integration_types` est désormais appliqué. Une commande globale est utilisable si une installation du
lieu (tableau du § 1) figure dans ses `integration_types` **et** le contexte dans ses `contexts`
(`dm_permission` compris pour le contexte 1) ; sinon, refus local qui nomme le champ en cause. Les
clés du payload sont les installations du lieu que la commande admet ; une commande *ad hoc* les admet
toutes ; une commande de guilde, visible si le bot est membre, ne porte que la clé `"0"`. Conséquence :
une globale `integration_types: [1]` invoquée sans `WithUserInstall()` est refusée, là où elle passait.

#### 4. Composants et modals

L'installation d'un composant est **celle de son message** : les `authorizing_integration_owners` que
le message tient de l'interaction qui l'a créé, sinon l'installation de guilde du lieu. Hors d'une
guilde du bot et de son DM, le clic est admis si le message porte la clé `"1"`, quel que soit celui
qui clique. `ModalSubmit(opened)` reprend l'installation de l'interaction qui a ouvert le modal. Ces
deux requêtes refusent `WithUserInstall()` (`InvalidOperationException` à l'appel).

#### 5. Réponses et voies

- **Cinq followups** : quand l'interaction ne porte que la clé `"1"`, le sixième followup **créé** est
  refusé 400 `40094` (code documenté ; statut : hypothèse). Le premier followup après un `defer`, qui
  édite, ne compte pas ; un followup supprimé compte toujours.
- Rien d'autre ne change. Dans une guilde sans le bot, les messages de l'interaction ne s'atteignent
  que par le jeton : routes de salon 403 `50001`, aucun dispatch (amendement 04B, § 2 et § 3).
- **Gateway (M3-08)** : `INTERACTION_CREATE` s'adresse à l'application ; le filtre d'adhésion de
  l'amendement 04B, § 3, ne s'y applique pas (shard de la guilde, sinon 0 : hypothèse).

#### 6. Hors de cet amendement

- **Application installée dans une guilde sans utilisateur bot** : un état de la guilde (ses routes de
  commandes y répondraient), donc un amendement de l'ADR 0004 (M2-13C).
- **Salon privé sans le bot** (DM entre deux utilisateurs, group DM sans le bot) : il lève l'invariant
  2 de l'ADR 0014 (M2-13D). D'ici là, le contexte 2 se teste dans un group DM seedé.
- **Éphémère forcé** quand l'invocateur n'a pas `USE_EXTERNAL_APPS` (`permissions.mdx`) : M2-13E.

### API publique proposée

```csharp
public abstract class InteractionRequest
{
    /// <summary>States that the invoking user installed the application to their account: the interaction is authorized by
    /// that user installation, in addition to the guild installation where the bot is present. Required in a guild the bot
    /// is not a member of and in a group DM.</summary>
    /// <exception cref="InvalidOperationException">The request is a component or the submission of a displayed modal.</exception>
    public InteractionRequest WithUserInstall();
}
// SlashCommandRequest (kept by Autocomplete(…)) and ModalSubmitRequest redeclare it with their own return type, as WithLocale.
```

```csharp
var lobby = discord.Seed.Guild("Elsewhere", withBot: false).TextChannel("lobby");   // alice and bob are members
var game = await discord.Interactions.SlashCommand("game", alice, lobby.Id)
    .WithUserInstall()
    .ExecuteAsync(i => GameHandler.StartAsync((SlashCommandInteraction)i));   // i.Guild is null, i.Context is Guild

await discord.Interactions.Button("join", bob, game.Response!.Id)             // authorized like its message
    .ExecuteAsync(i => GameHandler.JoinAsync((ButtonInteraction)i));          // owners[UserInstall] == alice, i.User.Id == bob
```

### Conséquences

- Aucune entité ni seed nouveaux ; le harnais Services ([ADR 0008](0008-services-harness.md)) reçoit la
  requête telle quelle. Le prix : `WithUserInstall()` se répète, et une commande enregistrée sans
  `integration_types` (défaut `[0]`) n'est pas utilisable par une installation utilisateur.
- Parité : `field:authorizing_integration_owners`, `field:dm-context`, `field:app_permissions`,
  `rule:followups`, `interaction:2/*`, `40094`. Tâches : M2-13B (implémentation), M2-13C à M2-13E.
  Détail : [`interactions.md`](../technical/interactions.md) et [`state.md`](../technical/state.md),
  « À implémenter (M2-13B) ».
