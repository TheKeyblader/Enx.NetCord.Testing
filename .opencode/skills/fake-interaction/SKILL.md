---
name: Fake interaction
description: Recette pour ajouter un type d'interaction (slash/user/message command, autocomplete, bouton, menus, modal, entry point) ou un type de callback au faux Discord, avec builder, capture des réponses, règles Discord, harnais NetCord.Services et tests.
---

# Ajouter une interaction

## 1. Sources

- `discord-api-docs/developers/interactions/receiving-and-responding.mdx` (objet interaction,
  types, callbacks, followups, 3 s / 15 min), `application-commands.mdx` (options, sous-commandes,
  autocomplete, `resolved`), `developers/components/reference.mdx` (types, `custom_id`, modals,
  Components V2 avec flag `IS_COMPONENTS_V2`).
- NetCord : `NetCord/Interaction.cs` (`CreateFromJson` → classe concrète selon `type` /
  `data.type` / `data.component_type`), `NetCord/JsonModels/JsonInteraction*.cs`,
  `NetCord/Rest/InteractionCallback*.cs`, `NetCord.Services/**/…Contexts.cs`.
- shardix : `packages/testing/src/index.ts` (`mockInteraction`, `executeInteraction`).

## 2. Requête (`src/Enx.NetCord.Testing/Interactions/`, ADR 0007 § 1-2)

- Une requête par famille, sous-classe d'`InteractionRequest` (namespace public
  `Enx.NetCord.Testing`) : contexte positionnel (action, utilisateur, lieu/cible), facultatif
  fluent, **une méthode par type d'option** (`WithString`, `WithInteger`, `WithUser`…), jamais
  de `WithOption(name, object)`. Ex. : `discord.Interactions.SlashCommand("config roles add",
  alice, general.Id).WithRole("role", mods)`.
- **Deux niveaux de validation** (M2-01) : l'appel fluent ne vérifie que ses arguments
  (`ArgumentException` : noms via `InteractionArguments.ValidateName`, locales Discord, bornes
  ±2^53, ID ≠ 0) ; tout ce qui lit l'état est vérifié à l'exécution, **sous le verrou, avant
  toute allocation**, et lève `InvalidOperationException` (jamais une erreur Discord) : salon,
  utilisateur, membre, bot membre de la guilde (04B § 4), entités des options, doublons, > 25
  options. Un refus ne publie aucun fait et n'écrit rien dans le journal.
- **Création = une mutation d'état** (`FakeDiscordState.Create…Interaction`, fichier
  `State/FakeDiscordState.Interactions.cs`) : sans `StateCaller` (seul appelant : le test),
  alloue tous les IDs (commande *ad hoc*, pièces jointes, interaction) **avant** d'écrire,
  indexe par ID et par jeton, publie `InteractionCreated(Creation)`. Le fait porte
  l'`InteractionCreation` complète (photographies + permissions + `resolved`) : M3-08 et M5-02
  projettent les **mêmes octets** avec `InteractionWire.Serialize(creation, applicationId)`.
- Payload : DTO internes de `Serialization/InteractionPayloads.cs`, champs facultatifs du
  contexte **omis** (pas `null`) ; `value` d'option par `InteractionOptionValue` + convertisseur
  fermé (string, entier, double, booléen ; snowflake en chaîne). Les projections partagées
  (`UserWire.ToUser`, `RoleWire.ToRole`, `MessageWire.CdnHost`) sont **lues** depuis
  `Rest/Routes/**`, jamais modifiées par cette famille.
- Permissions : **un seul fichier**, `State/FakeDiscordState.Permissions.cs`.
  `BasePermissionsUnderLock(guild, member)` = OR de `@everyone` et des rôles, sans permission
  implicite (c'est ce que rend `/users/@me/guilds`) ; `PermissionsUnderLock(guild, member)`
  ajoute le propriétaire stocké et `ADMINISTRATOR` ⇒ `AllPermissions` (interactions :
  `member.permissions`, `app_permissions`, `permissions`/`app_permissions` des salons partiels).
  DM avec le bot : `BotDmPermissions`. Ne jamais recalculer un OR de rôles ailleurs ; les
  overwrites (M4-REST-05) s'ajoutent dans ce fichier.
- `CreatedAt` d'une interaction = l'instant lu par la mutation (`now`), pas
  `Snowflake.CreatedAt(id)` (tronqué à la ms) : les bornes 3 s / 15 min s'y comparent.
- Piège : le salon d'une interaction doit être « messageable » (`ChannelTraits.Of(kind)`) ; un
  group DM exige une installation utilisateur (M2-13) et est refusé localement.

## 3. Exécution & capture (`Interactions/`)

- Voie directe (M2-01) : `request.ExecuteAsync(handler, options, ct)` →
  `FakeDiscordInteractions.Materialize` (création + octets) → relecture par
  `Discord.SerializerOptions` (`JsonTypeInfo<JsonInteraction>`) → `Interaction.CreateFromJson(json,
  guild: null, delegate, client)`. Le delegate dépend du transport : `Gateway` ⇒
  `client.SendInteractionResponseAsync` (pipeline REST) ; `Http` ⇒ `callback.Serialize()`,
  `null` rendu, seconde réponse ⇒ `InvalidOperationException`. Le delegate `Http` lit les octets
  de `callback.Serialize()` et appelle `FakeDiscordInteractions.RespondInline(id, mediaType, bytes)`.
- **Réponse initiale (M2-02), une capture pour deux entrées** :
  - Lecteur unique `Rest/Routes/Interactions/InteractionCallbackValidators.TryRead(body, id, token,
    entry, …)` (JSON ou multipart, sans état) ; la route REST et l'entrée inline
    l'appellent, puis `FakeDiscordState.RespondToInteraction(InteractionCallbackInput)` (sans
    `StateCaller`, portée du jeton ; `Token` `null` = entrée inline). Ordre : existence/jeton →
    3 s (`InitialResponseDeadline`, borne exclusive, comparé jamais attendu) → acquittement →
    `AllowedCallbackTypes(interactionType)` → état (salon, message du composant).
  - Corps de message (callback 4/5/7, followups, `@original`, `…/messages/{message_id}`) : lire par
    les lecteurs partagés de `Rest/MessageFormReaders.cs` (`TryReadBody`, `ReadAllowedMentions`,
    `ReadNewAttachments` ou `ReadAttachmentMetadata` + `ReadFiles`), jamais par une copie. Les deux
    paramètres `rejectParseWithList` (exclusivité `parse`/listes d'`allowed_mentions`, `50035`
    `MESSAGE_ALLOWED_MENTIONS_PARSE_EXCLUSIVE`) et `checkTitleLength` (`title` ≤ 1024) valent
    **`true` partout depuis M2-03** : callback, followups et `@original` suivent les routes de
    messages (hypothèse **UR-042**). Une future route de message (webhooks M4-REST-02) choisit sa
    valeur par la règle de Discord, pas par copie. (`Rest/MessageFormReaders.cs` est hors du
    périmètre de cet agent : son commentaire XML sur le callback « historique » reste à corriger
    par le rest-implementer.)
  - **Refus gardés dans l'état (amendement 07B § 5, M2-16/M2-17)** : une seule liste par
    interaction, `InteractionEntity.RefusedAttempts` d'`InteractionCallbackRefusalRecord`
    (`Type` lu ou `null`, `Entry`, `Elapsed`, `Reason` pour une règle d'état **ou**
    `Status`/`Code` pour un refus avant l'état). Écrite par celui qui refuse, sous le verrou, avant
    que la main revienne au bot : la mutation (`Refuse`, avec le `Δ` comparé) ; le pipeline REST à
    l'étape 6 par le crochet `RestRefusalRecorder` de `RouteBinding` (validation, interception,
    seulement si le handler n'a pas été appelé ; instant = celui de l'entrée du journal) ;
    l'entrée inline pour sa validation (`RecordInteractionCallbackRefusal`, horloge lue au refus).
    Le type d'une tentative refusée se lit **toujours** par `InteractionCallbackPeek.PeekType`
    (indulgent, `payload_json` d'un multipart compris), jamais par un second lecteur.
    Rien pour une interaction inconnue ; aucun `StateChange` ; ni `Rest/` ni `Gateway/` ne lisent
    la liste (garde `Architecture/RefusalObservationTests`).
  - `RejectedCallbacks` = **copie de cette liste seule**, prise dans le même `GetInteractionOutcome`
    que `Callback`, `Response`, `Modal`, `AutocompleteChoices` ; ni journal, ni horloge. Statut et
    code d'un refus d'état : `InteractionCallbackRefusals.StatusOf(Reason)` (la table de la
    réponse REST), donc le résultat dit ce que le bot a reçu. Ne jamais reconstruire les refus
    depuis le journal (l'ancien appariement `AttemptKey`/`CollectRejections` a disparu en M2-17).
  - Réveil : `FakeDiscordState.GetInteractionOutcome(id, out Task changed)` arme le signal **sous
    le même verrou** que la photographie ; `SignalInteractionsObservedUnderLock()` le lève **sous le
    verrou du commit** (`RunContinuationsAsynchronously` : aucun waiter n'est exécuté par le
    changement, ni sous le verrou ; amendement 07C). Sources : `RespondToInteraction` (acceptée ou
    refusée), `RecordInteractionCallbackRefusal`, `RemoveChannelUnderLock`, et **`Publish`** pour
    tout fait sur un message d'interaction (`ConcernsInteractionMessageUnderLock` :
    `MessageCreated`/`Edited`/`Deleted`, `MessagesBulkDeleted`, faits de réactions). Tout message
    qu'une interaction crée ou désigne (réponse 4/5, message du composant 6/7, followup) est
    inscrit dans `_interactionMessageIds` **avant** son `Publish` : une route de salon qui l'édite
    ou le supprime réveille alors les attentes sans code de plus. Un nouveau fait sur un message
    s'ajoute au `switch` de `ConcernsInteractionMessageUnderLock`. Toute nouvelle **source hors
    état** (journal, M2-03B) doit armer son signal **avant** de lire ce qu'il garde (amendement
    07C). Public depuis M2-03 : `discord.Interactions.GetResult(id)` et
    `WaitForAsync(id, condition, ct)` (vérifient l'ID par `State.HasInteraction` avant la boucle ;
    `DisposeAsync` annule `_disposal` ⇒ `ObjectDisposedException` pour les attentes en cours).
    **Piège (revue M2-03)** : `CancellationTokenSource.Cancel()` exécute ses callbacks en synchrone et
    la tâche de `Task.WaitAsync(token)` n'a pas de continuations asynchrones : avec
    `ConfigureAwait(false)`, la suite de l'attente (et le code du test qui l'attend) tournerait
    **dans** `DisposeAsync` ou dans le `Cancel()` du test, ce qu'interdit l'amendement 07C.
    `ConfigureAwaitOptions.ForceYielding` **ne suffit pas** : il ne cède que si la tâche est déjà
    terminée ; sur une tâche en attente, la continuation reste inline (prouvé par le test). Toute
    attente du fake sur un signal ou un jeton passe donc par un relais
    `TaskCompletionSource(RunContinuationsAsynchronously)` que complètent le signal (`ContinueWith`)
    et le jeton (`UnsafeRegister`) : `FakeDiscordInteractions.WaitForSignalAsync`. Test de
    non-régression : continuation `ExecuteSynchronously` qui note
    `insideDispose && thread == thread du dispose` (`InteractionResultApiTests.…NeverResumesTheWaitInside…`,
    qui échouent avec `ConfigureAwait(false)` comme avec `ForceYielding`).
    Tests : garde de 5 s par `WaitAsync(TimeSpan, ct)`, vérifier `IsCompleted == false` avant le
    geste qui réveille (`Interactions/InteractionResultApiTests.cs`).
  - **Une photographie ne lit jamais l'horloge** : deux `TakeResult` donnent les mêmes valeurs.
  - Réponse `with_response` : `response_message_loading` se lit dans les drapeaux du message
    stocké (`LOADING` 128), jamais dans le type de callback ; un 6/7 rend toujours le message du
    composant dans `InteractionCallbackOutcome.Message` (`resource.message` est requis pour un 7).
  - Messages : 4/5 créent un message du bot (type 20, 23 pour un menu contextuel) ; **éphémère =
    hors de `_messages`** (`_ephemeralMessages`, inconnu des routes de salon, sans
    `last_message_id`), mais `MessageCreated` publié avec le drapeau 64 : la Gateway (M3-03) le
    **met en forme** (intent `DIRECT_MESSAGES`, sans `guild_id` ni `member`, amendement 07B § 2),
    sans l'écarter. Il part avec son salon (`RemoveChannelUnderLock`, seule fonction de retrait). 5 = `LOADING` (+ `EPHEMERAL` seul admis). 6/7 agissent sur
    `InteractionSnapshot.SourceMessageId` (à renseigner par les requêtes de composant, M2-05).
    1, 6, 8, 9, 12 acquittent sans fait.
  - `InteractionResult.Response` se construit par `MessageWire.ToResponse` → `FakeDiscordJsonContext`
    → `JsonMessage` (`Discord.SerializerOptions`) → `new RestMessage(json, client)` ; les choix
    d'autocomplétion par `new ApplicationCommandOptionChoice(new JsonApplicationCommandOptionChoice { … })`
    (setters publics, pas de sérialiseur).
  - Piège NetCord : `InteractionCallbackResponseResource` déréférence `resource` sans garde ;
    `with_response` sur 1/5/6/8/9 (sans `resource` selon la spec) ferait lever NetCord.
  - Piège de test : `MessageType.ApplicationCommand` (20) et `ContextMenuCommand` (23) dans NetCord.
- Le client par défaut est **possédé par le fake** (un seul, créé paresseusement, disposé par
  `FakeDiscord.DisposeAsync`) : l'objet `Interaction` reste utilisable après `ExecuteAsync`.
- Tests : la relecture par NetCord prouve l'objet reçu ; la **forme JSON** se teste sur les
  octets de `discord.Interactions.Materialize(request, InteractionDelivery.Direct)` (interne).
- Route de callback (M2-02) : `Rest/Routes/Interactions/InteractionRoutes.cs`, enregistrée dans
  `RestRoutes.Bindings`. Elle appelle `FakeDiscordState.RespondToInteraction` (portée du jeton,
  sans `StateCaller`), membre autorisé dans `AllowedUnguardedMembers` de
  `tests/…/Architecture/RestIsolationTests.cs` ; toute autre opération d'état à jeton appelée
  depuis `Rest/` doit y être ajoutée de la même façon (fait en M2-03 pour les routes `/webhooks/…`). Les refus
  passent par `InteractionCallbackRefusals.ToError` (fabriques `DiscordError.UnknownInteraction()`
  404 `10062`, `InteractionAlreadyAcknowledged()` 400 `40060`,
  `InvalidInteractionCallbackType(allowed)` 400 `50035` sur `type`) ; `StatusOf` donne le même
  couple à l'entrée inline. Tests de route : `tests/Enx.NetCord.Testing.Tests/Rest/Interactions/` ;
  scénarios de conformité : `tests/Enx.NetCord.Testing.Conformance/Rest/` (transport `Gateway`).
- **Routes à jeton `/webhooks/{webhook_id}/{webhook_token}…` (M2-03)** : `Rest/Routes/Webhooks/WebhookRoutes.cs`
  (un handler par clé, sept clés, partagé plus tard avec les webhooks ordinaires de M4-REST-02) et
  `WebhookValidators.cs` (route `webhook_id` + `message_id` éventuel dans **un** `FormErrors`, query
  `thread_id`/`wait`/`with_components` lues par leur type puis ignorées ; `username`, `avatar_url`,
  `thread_name`, `applied_tags` du `POST` lus par leur type **sans leurs bornes** : un champ que Discord
  ignore pour un followup ne doit pas faire refuser la requête (ADR 0007 § 5) ; corps par
  `MessageFormReaders`). L'état :
  `State/FakeDiscordState.InteractionWebhooks.cs` (`CreateInteractionFollowup`, `Get`/`Edit`/
  `DeleteInteractionWebhookMessage`, `messageId` `null` = `@original`), sans `StateCaller`, dans
  `AllowedUnguardedMembers` de `RestIsolationTests`. Ordre unique (`ResolveInteractionTokenUnderLock`) :
  `webhook_id` ≠ application ⇒ `10015` (aucun webhook ordinaire avant M4-REST-02) → jeton inconnu
  ou `Δ ≥ InteractionTokenLifetime` (15 min, borne exclusive) ⇒ `50027` (401) → pas de `Callback` ⇒
  `10015` → followup : salon disparu ⇒ `10003` ; messages : `FindMessageOfInteractionUnderLock`
  (réponse originale ou un `FollowupIds` **de cette interaction**, présent dans l'un des deux
  dictionnaires, salon existant) sinon `10008`. Refus ⇒ `WebhookRoutes.ToError`
  (`InteractionWebhookRefusal`), pas de `StateFailureKind`.
  - Followup : message du bot, type de la réponse originale, drapeaux `CallbackMessageFlags`,
    éphémère ⇒ `_ephemeralMessages` (jamais dans l'index du salon) ; `FollowupIds` +
    `_interactionMessageIds` ; `MessageCreated`. **Premier followup après un 5 encore `LOADING`** :
    `ApplyInteractionEditUnderLock` sur le message en attente (drapeau éphémère ignoré, rien de créé).
  - Édition : sur place (l'éphémère ne change jamais de dictionnaire), `SUPPRESS_EMBEDS` seul
    modifiable, `LOADING` retiré, `edited_timestamp`, `MessageEdited` ; vide ⇒ `50006` sauf si
    `components`/`poll` envoyés (`HasOtherParts`, non modélisés). Pièces jointes allouées **avant**
    toute écriture. Suppression : `MessageDeleted(…, IsEphemeral)` (amendement 07B § 2).
  - Tests de route : `tests/…/Rest/Interactions/InteractionWebhookRouteTests.cs` (le dossier
    `Rest/Webhooks/` des tests n'est pas dans les permissions de cet agent) avec les alias NetCord
    de `Interaction` (`SendFollowupMessageAsync`, `GetResponseAsync`, `ModifyResponseAsync`,
    `DeleteResponseAsync`, `Get`/`Modify`/`DeleteFollowupMessageAsync`) ; un jeton brut par
    `rest.SendInteractionFollowupMessageAsync(discord.ApplicationId, "no-such-token", …)` ;
    l'expiration par `FakeTimeProvider.Advance(15 min − 1 ms)` puis `+1 ms`. Conformité :
    `tests/…/Conformance/Rest/InteractionWebhookConformanceTests.cs` (citer aussi la route de
    callback dans `Conforms`). Piège : `MessageFlags` n'a pas de `None` (`default`) ; le pin d'un
    message de type 20 est refusé `50021` (UR-017), réveil prouvé par une réaction.
- Puis via un `GatewayClient` (dispatch `INTERACTION_CREATE`, M3-08) ou via HTTP (Hosting, M5-02).
- Résultat `InteractionResult` (ADR 0007 § 4), photographie détachée (`FakeDiscordInteractions.TakeResult`) :
  `InteractionId`, `Callback` (`InteractionCallbackSnapshot` : `Type`, `Data`, `IsDeferred`,
  `IsEphemeral`, `Entry` — `Rest` ou `Inline`, par où la réponse est arrivée, indépendant du
  transport : un bot `Http` qui répond par REST donne `Rest`), `Response` (`null` une fois partie
  avec son salon), `Modal`, `AutocompleteChoices`, `RejectedCallbacks` ;
  `Followups` (M2-03 : followups existants, ordre de création, lus dans la même prise de verrou).
  `Requests` (lues dans le journal **avant** l'état) viendra avec M2-03B : les jetons étant masqués
  dans le journal, le rattachement d'une requête `/webhooks/…` à son interaction exige un crochet
  du pipeline REST à l'étape 6 (`RestPipeline`/`RestAttempt`/`RestJournal`, hors périmètre).
- Règles : un seul callback initial → sinon `40060`; followup/edit avant callback → `10015 Unknown Webhook`;
  token expiré (15 min via `TimeProvider`) → `50027 Invalid Webhook Token`; modal en réponse
  à un modal/autocomplete → `50035`.

## 4. Harnais Services (`src/Enx.NetCord.Testing.Services/`)

- Construire `ApplicationCommandService<TContext>` / `ComponentInteractionService<TContext>` /
  `CommandService<TContext>`, ajouter modules, `CreateCommandsAsync` contre le fake (enregistre
  les commandes dans l'état ⇒ `/applications/{id}/commands` cohérent), puis `ExecuteAsync`
  avec un contexte NetCord réel (`SlashCommandContext`, `HttpSlashCommandContext`…).
- Retourner à la fois `IExecutionResult` et `InteractionResult`.

## 5. Tests & parité

Tests dans `tests/Enx.NetCord.Testing.Tests/Interactions/` et `/Services/`, attribut
`[Parity("interaction:2/chat_input")]`, `[Parity("callback:4")]`, `[Parity("component:2")]`.
Mettre à jour `docs/parity/interactions.md`.

### Scénario de conformité (obligatoire, en plus des tests ci-dessus)

Tout handler REST enregistré, y compris les routes à jeton
(`POST /interactions/{interaction_id}/{interaction_token}/callback`,
`/webhooks/{webhook_id}/{webhook_token}…`), exige **au moins un** test non ignoré
`[Parity("METHOD /path")]` (clé exacte de la route) dans
`tests/Enx.NetCord.Testing.Conformance/Rest/`, à côté des autres familles (la route de callback :
`InteractionCallbackConformanceTests.cs`, M2-02).

Le test exécute une interaction **en transport `Gateway`** : la réponse initiale part en REST.
L'entrée inline du transport `Http` ne passe pas par le journal REST, donc `Conforms(…,
"POST /interactions/…/callback")` y échouerait avec « never reached ». Le handler répond par le
vrai client NetCord, et le test **se termine par**
**`ContractAssert.Conforms(discord, "POST /interactions/{interaction_id}/{interaction_token}/callback")`**
(signature `Conforms(FakeDiscord discord, params string[] expectedOperations)` : ajouter les
routes de webhook atteintes).

Sans lui, la garde `ConformanceTests_EveryImplementedOperation_HasAScenarioTaggedWithItsKey`
fait échouer `dotnet test`. Il n'y a pas de liste d'exemptions (UR-013). `Conforms` valide
**toutes** les tentatives du journal, erreurs comprises (`40060`, `10015`, `50027`…), et exige
que chaque route citée ait été atteinte. Un test de conformité n'appelle jamais `Assert.Skip()`.
Un écart de schéma est un bug du fake (corriger `src/` ; un test `Skip` ne compte pas pour la
garde). Détail et régénération du contrat : `dotnet-test-conventions` § Conformité ; exemple de
style : `fake-rest-endpoint` § 4.

Check-list de fin : build sans warning, tests verts, **scénario de conformité `[Parity]` +
`ContractAssert.Conforms` ajouté pour chaque handler REST enregistré**,
`docs/parity/interactions.md` à jour, skill mise à jour si convention nouvelle.
