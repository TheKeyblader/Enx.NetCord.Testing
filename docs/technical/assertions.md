# Assertions — conception interne

> Domaine : `src/Enx.NetCord.Testing/Assertions/**` et l'accès de `Recording/DiscordRecording.cs`
> à la table de routes. Tenu par le `rest-implementer` ([règles](README.md)). Le « pourquoi » est
> dans l'[ADR 0012](../adr/0012-agnostic-assertions.md). Le journal que les assertions lisent :
> [`rest-pipeline.md`](rest-pipeline.md#journal-rest) ; la table de routes et la liste des
> paramètres Snowflake : [`rest-pipeline.md`](rest-pipeline.md#table-de-routes).
>
> Livré : `FakeDiscordAssertionException` et les six méthodes de `RecordedRequestAssertions` (trois
> par récepteur, M1-04B) ; les dix méthodes de `InteractionResultAssertions` (M2-14B, amendement 12B
> de l'ADR 0012 : [section](#assertions-sur-interactionresult)) ; les assertions sur
> `ServiceExecutionResult` (M2-14E, package Services : [section](#assertions-sur-serviceexecutionresult)) ;
> les six méthodes de `RecordedGatewayFrameAssertions` (M3-10B, amendement 12D :
> [section](#assertions-sur-les-frames-gateway)).
>
> À implémenter : lecture, attente et assertions sur les messages d'un salon (M5-ERGO-01P, 01A, 01B, amendement 12E :
> [section](#messages-dun-salon--à-implémenter-m5-ergo-01p-01a-01b)).

## Types et fichiers

| Type | Fichier (`Assertions/`) | Visibilité | Rôle |
| --- | --- | --- | --- |
| `FakeDiscordAssertionException` | `FakeDiscordAssertionException.cs` | public, `sealed` | échec d'assertion ; deux constructeurs publics |
| `IAssertionException` | `IAssertionException.cs` | `internal`, vide | indice reconnu par son **nom** par xUnit v3 ; le nom ne doit pas changer |
| `RecordedRequestAssertions` | `RecordedRequestAssertions.cs` | public, statique | les six méthodes `Should…` |
| `RoutePattern` | `RoutePattern.cs` | `internal` | motif analysé, résolu par la table, ses valeurs concrètes |
| `AssertionMessage`, `RequestExpectation` | `AssertionMessage.cs` | `internal` | message d'échec des assertions sur le journal ; `AppendRequest`, `Shorten` et les plafonds sont `internal` et réutilisés par les autres messages, `RequestExpectation` aussi par celui des frames |
| `InteractionResultAssertions` | `InteractionResultAssertions.cs` | public, statique | les dix méthodes `Should…` sur `InteractionResult` (voir plus bas) |
| `InteractionAssertionMessage`, `InteractionNotes`, `FollowupMarks` | `InteractionAssertionMessage.cs` | `internal` | message d'échec des assertions sur `InteractionResult` |
| `RecordedGatewayFrameAssertions` | `RecordedGatewayFrameAssertions.cs` | public, statique | les six méthodes sur une suite de frames (voir plus bas) |
| `GatewayFrameAssertionMessage`, `GatewayFrameTarget` | `GatewayFrameAssertionMessage.cs` | `internal` | message d'échec des assertions sur les frames ; ce qui est cherché (dispatchs d'un event, ou frames d'un opcode venues d'un client) et le test « candidate » |

`DiscordRecording` expose en interne `Routes` (la `RouteTable` du fake, celle du pipeline et de
`Rest.Intercept`) et `ThrowIfDisposed()` ; les assertions sur le journal REST ne lui ajoutent aucun
membre public et `RecordedRestRequest` ne change pas. Son membre public `GatewayFrames` est la
projection du journal des frames ([`gateway.md`](gateway.md), « Journal des frames »). Les
enregistrements rendus sont les instances du journal (`Requests` et `GatewayFrames` projettent chaque
entrée une fois) : l'égalité de référence situe une requête ou une frame.

## Les six méthodes

`ShouldHaveRequested` (rend la liste non vide des correspondances, dans l'ordre),
`ShouldHaveRequestedOnce` (rend la correspondance) et `ShouldNotHaveRequested`, sur
`DiscordRecording` et sur `IEnumerable<RecordedRestRequest>`. Chacune prend `route`, un `predicate` facultatif et
`predicateExpression` (`[CallerArgumentExpression(nameof(predicate))]`).

Ordre des contrôles (le même que `Rest.Intercept`) :

1. récepteur et `route` non nuls (`ArgumentNullException`) ;
2. fake fermé, récepteur `DiscordRecording` seul (`ObjectDisposedException`, par
   `recording.ThrowIfDisposed()`) ;
3. motif : `RoutePattern.Parse(route, table)` (`ArgumentException`, paramètre `route`). La table
   est `recording.Routes` pour `DiscordRecording`, `RouteTable.Default` pour une suite : elles
   ont le même inventaire, donc le même résultat pour tout fake de l'API publique ;
4. examen. Pour une suite, le motif est validé **avant** toute énumération ; l'élément `null`
   (`ArgumentException`, paramètre `requests`) n'est détecté que quand l'énumération l'atteint.

`Prepare` prend une photographie du journal par appel, une fois le motif valide. `Examine`
énumère la suite **une fois**, dans l'ordre : une tentative est retenue si
`pattern.Matches(request) && (predicate is null || predicate(request))`. Le prédicat n'est appelé
que sur les tentatives du motif, une fois chacune ; son exception est propagée telle quelle (erreur
du test, pas un échec d'assertion), donc il doit tolérer un `RequestBody` `null`.
`DisposeAsync` du fake n'invalide pas une liste déjà prise.

## Motif de route (`RoutePattern.Parse`)

Contrôles de forme, dans cet ordre (le message est
`The route pattern '<route>' is not valid: <raison>.`, `ArgumentException`, paramètre `route`) :

| Cas | Raison |
| --- | --- |
| pas de `METHOD /path` : méthode non en majuscules, espace absente, deux espaces, chemin qui ne commence pas par `/` | « expected the form 'METHOD /path' with an upper-case method and a single space » |
| `/api/v<chiffre>` en tête | « the path must not start with the API prefix (/api/v{N})… » |
| `?` ou `#` | « the pattern must not contain a query string or a fragment » |
| segment vide | « the path must not contain an empty segment » |
| segment contenant `%` suivi de deux chiffres hexadécimaux | « segment '…' is percent-encoded, but a pattern is not decoded… » |
| segment `[redacted]` (`RestRedaction.Mask`) | « '[redacted]' is the mask of the journal, not a value… » |
| `RouteTable.Resolve(method, segments)` : `NotFound` | « no known operation matches this path » |
| `MethodNotAllowed` | « no <méthode> operation exists for <template>; the inventory has: … » |

Puis, pour chaque segment que le template résolu déclare `{nom}` :

- le segment vaut `{nom}` tel quel : joker, aucune contrainte ;
- sinon `CheckValue` : un `{` ou `}` restant (`{id}`, `{channel.Id}` : l'`$` oublié) est refusé ;
  un paramètre de jeton (`RestRedaction.IsTokenName`, nom terminé par `token`, sans casse) n'accepte
  aucune valeur (« is masked in the journal, so no value can match it ») ; un paramètre de
  `RouteInventory.IsSnowflakeParameter` doit être l'écriture décimale canonique d'un `ulong`
  (`ulong.TryParse` avec `NumberStyles.None`, puis comparaison avec `ToString`) ; la valeur devient une
  contrainte `(nom, valeur)`.

Le motif n'est jamais décodé ; l'égalité est ordinale sur `RecordedRestRequest.RouteParameters`
(valeur décodée). Une tentative correspond si sa `Method` et son `RouteTemplate` sont ceux de
l'opération résolue et si chaque contrainte égale le paramètre (`Matches`) ; `IsSameOperation`
ignore les contraintes. L'opération doit être **inventoriée**, pas implémentée. Restent hors des
assertions, et se lisent par LINQ sur `Recorded.Requests` : une tentative sans template (chemin
inconnu), un 405 (méthode absente de l'inventaire), une valeur que les gardes refusent mais que
le bot a pu envoyer (ID mal formé, valeur contenant `/` ou la suite `%41`) : par prédicat sur
`RouteParameters`.

La liste `SnowflakeParameters` est **générée** avec l'inventaire par
`tools/generate-route-inventory.py` (`RouteInventory.g.cs`), d'après les paramètres de chemin de
type `SnowflakeType` de la spec épinglée ; le générateur échoue si un même nom est Snowflake sur
un chemin et ne l'est pas sur un autre. Les routes de `NetCordOnlyRoutes` reprennent les noms de la
spec. Le suffixe `_id` n'est pas un critère (`instance_id` est une chaîne libre, `answer_id` un
`int32`). Aucun garde ne détecte un ID bien formé mais faux : `ShouldNotHaveRequested` sur une
valeur concrète réussit alors ; sur le template seul, le risque disparaît.

## Message d'échec (`AssertionMessage.Build`)

En anglais, lignes séparées par `\n`, nombres en culture invariante.

- **Phrase** : « Expected at least one request matching `<motif tel qu'écrit>`[ where `<texte du
  prédicat>`], but found none. » ; « Expected exactly one request matching …, but found none. » ou
  « …, but found `<n>`. » ; « Expected no request matching …, but found `<n>`. ». Le texte du
  prédicat est `predicateExpression`, ou `<predicate>` si le compilateur ne l'a pas fourni.
- **Journal vide** : phrase, ligne vide, « No request was recorded. ».
- **Section de la même opération** : « Requests to `<METHOD> <template>` (`<k>` of `<n>` examined;
  * = match): », une ligne par tentative.
- **Section des autres** : « Other requests (`<k>`): », sans corps ; absente pour `ShouldNotHaveRequested`.
- **Une ligne** : `*` (correspondance) ou deux espaces, `#rang` (à partir de 1 dans la suite
  examinée) `METHOD chemin-du-journal[?query] -> statut` ; `statut` est le numérique, suivi de
  « (`<code>`) » si une réponse d'erreur porte un `code` JSON, ou `no response` ; seules les
  tentatives de la même opération montrent le corps de requête (`GetRawText()`, retours à la ligne
  remplacés par des espaces, coupé à 200 caractères suivis de `…`). `GetRawText()` ne lève pas ici :
  un corps dont une chaîne n'est pas du texte Unicode est `null` dans le journal
  ([`rest-pipeline.md`](rest-pipeline.md), « Journal REST »), et la ligne n'a alors pas de corps.
- **Plafonds** : 10 lignes par section, puis « … and `<n>` more ».
- Le texte exact n'est pas un contrat : les tests vérifient la présence des éléments, pas le
  message entier.

## Exception et xUnit v3

`FakeDiscordAssertionException : Exception, IAssertionException` ; immuable, sans propriété
structurée ; constructeurs `(string)` et `(string, Exception?)`. xUnit v3 reconnaît une exception qui
implémente une interface **nommée** `IAssertionException` (comparaison du nom simple, visibilité
ignorée). C'est un indice : sans lui, le test échoue quand même, avec la cause « exception ».
Un test de la bibliothèque vérifie qu'une interface de ce nom est implémentée (réflexion admise
côté test).

## Écarts entre le code et l'ADR 0012

Aucun écart de décision.

## Assertions sur `InteractionResult`

Décision et signatures publiques : [amendement 12B](../adr/0012-agnostic-assertions.md#amendement-12b--assertions-sur-interactionresult)
de l'ADR 0012 (validé : UR-097). Le modèle lu est celui d'[`interactions.md`](interactions.md),
« `InteractionResult` ». Types et fichiers : tableau « Types et fichiers » plus haut.

- Rien n'a changé dans `Interactions/`, `State/` ni `Recording/` : aucun membre ne s'ajoute à
  `InteractionResult`, et les assertions ne lisent que ses membres publics. Aucun accès au fake :
  ni `ThrowIfDisposed`, ni `GetResult`, ni horloge ; elles valent donc après `DisposeAsync`.
- `AssertionMessage.AppendRequest`, `AssertionMessage.Shorten` et les deux plafonds
  (`MaxLinesPerSection`, `MaxBodyLength`) sont `internal` et **réutilisés**, pas recopiés : une ligne
  de requête a le même format dans les deux messages.
- Chaque méthode publique porte sa XML doc complète ; la remarque de la classe dit que l'assertion
  lit la photographie reçue, sans attendre, et renvoie à `WaitForAsync`.

### Déroulement d'un appel

1. `ArgumentNullException.ThrowIfNull(result)`. C'est le seul contrôle d'argument : un `type` hors de
   l'énumération, un `errorCode` négatif ou un `customId` vide ne peuvent correspondre à rien et font
   échouer l'assertion avec le bloc d'état, pas une `ArgumentException`.
2. Examen de la photographie (tableau ci-dessous), chaque membre lu une fois.
3. Échec : `throw new FakeDiscordAssertionException(InteractionAssertionMessage.Build(…))`. Succès : la
   valeur rendue est **l'instance** de la photographie (`result.Callback`, `result.Response`, un
   élément de `result.Followups`, `result.Modal`, `result.AutocompleteChoices`, un élément de
   `result.RejectedCallbacks`) ; une liste rendue est neuve, ses éléments sont ceux de la photographie.

Prédicat (`Func<RestMessage, bool>`) : jamais appelé sans message lisible ; pour
`ShouldHaveRespondedWithMessage`, au plus une fois, après les contrôles de présence et de `LOADING` ;
pour les followups, une fois par élément, dans l'ordre de `Followups`. Son exception est propagée
telle quelle. Son texte est `predicateExpression`, ou `<predicate>` si le compilateur ne l'a pas
fourni (même règle que `RecordedRequestAssertions.Fail`) ; sans prédicat, pas de « where ».

### Réussite et phrases d'échec

`<id>` est `result.InteractionId` en culture invariante. `<T>` est un type de callback écrit
`Nom (n)` (`Message (4)`), ou le nombre seul pour une valeur hors de l'énumération. `<absent>` dépend
de la photographie : « it has no initial response » si `Callback` est `null` et `RejectedCallbacks`
vide ; « every attempt was refused (`<n>`) » si `Callback` est `null` et qu'il y a `<n>` refus ;
« it responded with `<T>` » sinon. `[…]` : présent si l'argument est donné.

| Méthode | Réussit si | Rend | Phrase (« Expected interaction `<id>` to … ») |
| --- | --- | --- | --- |
| `ShouldHaveResponded(type)` | `Callback` non `null` et, si `type` est donné, `Callback.Type == type` | `Callback` | « have responded[ with `<T>`], but `<absent>`. » |
| `ShouldNotHaveResponded()` | `Callback` `null` **et** `RejectedCallbacks` vide | — | « have no initial response, but it responded with `<T>`. » ; sinon « …, but 1 attempt was refused. » ou « …, but `<n>` attempts were refused. » |
| `ShouldHaveRespondedWithMessage(predicate)` | `Callback` non `null`, `Response` non `null`, `Response.Flags` sans `MessageFlags.Loading`, prédicat vrai | `Response` | « have responded with a message[ where `<prédicat>`], but … » : `<absent>` (`Callback` `null`) ; « it responded with `<T>`, which creates no message. » (`Response` `null`, type hors 4, 5, 6, 7) ; « the response message no longer exists (deleted, alone or with its channel). » (`Response` `null`, type 4, 5, 6 ou 7) ; « the deferred response is still loading. » ; « the response message does not satisfy the predicate. » |
| `ShouldHaveFollowedUp(predicate)` | au moins un followup retenu | les retenus, ordre de création, liste non vide | « have at least one followup[ where …], but found none. » |
| `ShouldHaveFollowedUpOnce(predicate)` | exactement un | ce followup | « have exactly one followup[ where …], but found none. » ou « …, but found `<n>`. » |
| `ShouldNotHaveFollowedUp(predicate)` | aucun | — | « have no followup[ where …], but found `<n>`. » |
| `ShouldHaveShownModal(customId)` | `Modal` non `null` et, si `customId` est donné, `string.Equals(Modal.CustomId, customId, StringComparison.Ordinal)` | `Modal` | « have shown a modal[ with custom ID '`<customId>`'], but `<absent>`. » ; « …, but the modal shown has custom ID '`<réel>`'. » |
| `ShouldHaveSuggestedChoices()` | `AutocompleteChoices` non `null` et non vide | `AutocompleteChoices` | « have suggested autocomplete choices, but `<absent>`. » ; « …, but it responded with an empty list of choices. » |
| `ShouldHaveRejectedCallback(errorCode)` | au moins un refus et, si `errorCode` est donné, `ErrorCode == errorCode` (`0` : refus sans `code` JSON, un 429 par exemple) | les refus retenus, ordre des refus, liste non vide | « have a rejected callback[ with error code `<code>`], but found none. » |
| `ShouldNotHaveRejectedCallback()` | `RejectedCallbacks` vide | — | « have no rejected callback, but found `<n>`. » |

`ShouldHaveResponded()` ne regarde pas les refus : une réponse acceptée après un premier refus
réussit. `ShouldHaveRespondedWithMessage` ne regarde pas le type du callback : après un 6 ou un 7,
le message rendu est celui du composant (la réponse originale selon Discord) ; un test qui tient au
type enchaîne `ShouldHaveResponded(type)`.

### Message d'échec (`InteractionAssertionMessage.Build`)

En anglais, lignes séparées par `\n`, nombres en culture invariante. La phrase, une ligne vide, le
**bloc d'état** (le même pour les dix méthodes, sept rubriques toujours présentes, dans cet ordre),
puis la note éventuelle. Le texte exact n'est pas un contrat : les tests vérifient la présence des
éléments.

```
Expected interaction 1300 to have responded with a message where m.Content == "Pong!", but every attempt was refused (1).

Initial response: none
Rejected callbacks (1):
  #1 Message (4) via Rest -> 404 (10062) after 3.2 s
Response message: none
Followups: none
Modal: none
Autocomplete choices: none
Requests attached to the interaction (1):
  #1 POST /interactions/1300/[redacted]/callback -> 404 (10062)  {"type":4,"data":{"content":"Pong!"}}

The assertion reads this snapshot only: for work the handler does not await, take a later one with Interactions.WaitForAsync.
```

| Rubrique | Contenu |
| --- | --- |
| `Initial response:` | `none`, ou `<T>`, puis `, deferred` (`IsDeferred`), `, ephemeral` (`IsEphemeral`), `, via Rest` ou `, via Inline` (`Entry`) |
| `Rejected callbacks (<n>):` | vide : `Rejected callbacks: none` (sans compte) ; sinon une ligne par refus : `#rang <T>` (ou `unknown type` si `Type` est `null`) ` via <Entry> -> <statut>`, ` (<code>)` si `ErrorCode != 0`, ` after <secondes> s` (`Elapsed.TotalSeconds`, format `0.###`) ; jamais de `*` : un refus retenu rendrait l'assertion vraie, donc sans message |
| `Response message:` | `none`, ou une ligne de message |
| `Followups (<n>):` | vide : `Followups: none` ; sinon une ligne de message par followup, `#rang` en tête, `*` devant un followup retenu par le prédicat (« ; * = match » dans le titre quand un prédicat est donné) |
| `Modal:` | `none`, ou `'<custom_id>' "<title>"` |
| `Autocomplete choices:` | `none` ; `(0)` pour une liste vide ; sinon `(<n>): ` et les `Name` entre guillemets, séparés par `, ` (dix au plus, puis `, … and <n> more`) |
| `Requests attached to the interaction (<n>):` | vide : `Requests attached to the interaction: none` ; sinon une ligne par requête de `result.Requests` par `AssertionMessage.AppendRequest`, `#rang` dans cette liste, avec le corps de requête pour les seules réponses d'erreur (statut ≥ 400) |

- **Ligne de message** : `<Id>`, puis ` [ephemeral]` et ` [loading]` selon `Flags`, deux espaces, le
  `Content` passé par `Shorten` (ou `(no content)` s'il est vide), puis `; embeds: <n>`,
  `; components: <n>`, `; attachments: <n>` pour les seuls compteurs non nuls. Aucun JSON n'est
  sérialisé.
- **Plafonds** : 10 lignes par rubrique à lignes (refus, followups, requêtes) et 10 choix, puis
  « … and `<n>` more ».
- **Jeton** : le message ne contient jamais le jeton de l'interaction. Il n'est pas dans
  `InteractionResult`, et les chemins de `Requests` sont ceux du journal, déjà masqués.
- **Note sur la photographie** (ligne citée dans l'exemple) : ajoutée quand ce qui est attendu
  manque — `ShouldHaveResponded` (sans réponse acceptée seulement : un type différent n'est pas
  une affaire de photographie ancienne, donc pas de note), `ShouldHaveRespondedWithMessage` (sans réponse acceptée, ou encore
  `LOADING`), `ShouldHaveFollowedUp` et `ShouldHaveFollowedUpOnce` (aucun trouvé),
  `ShouldHaveShownModal` et `ShouldHaveSuggestedChoices` (sans réponse acceptée),
  `ShouldHaveRejectedCallback` — jamais pour une assertion `ShouldNot…`.
- **Note sur le `defer`** : pour `ShouldHaveFollowedUp` et `ShouldHaveFollowedUpOnce` sans aucun
  followup retenu, quand `Callback.Type` est `DeferredMessage` et que `Response` existe sans
  `LOADING` : « The first followup after a deferred response completes the original response instead
  of creating a message: read it with ShouldHaveRespondedWithMessage. » (placée avant la note sur la
  photographie).

### Tests

`tests/Enx.NetCord.Testing.Tests/Assertions/InteractionResultAssertionsTests.cs` (vraies
interactions par `discord.Interactions…ExecuteAsync`, réponses par le vrai client NetCord),
`InteractionAssertionMessageTests.cs` et le support `InteractionAssertionTestSupport.cs`
(`InteractionAssertionFixture` : fake, `FakeTimeProvider`, guilde, salon, membre, `RunAsync`,
`RunWithMessageAsync`). Chaque test porte `[Parity("harness:interaction-assertions")]`. Couverture :

- **Réponse** : acceptée (rend l'instance de `result.Callback`) ; type égal, type différent ; aucune
  réponse ; réponse après l'échéance (`FakeTimeProvider.Advance` de 3,2 s, puis réponse ⇒ le message
  cite `10062`, `after 3.2 s` et la requête rattachée) ; acceptée après un premier refus ; entrée inline
  (transport `Http`).
- **`ShouldNotHaveResponded`** : bot silencieux ; réponse acceptée ⇒ échec ; seulement refusée ⇒
  échec qui cite le refus.
- **Message** : callback 4 (instance de `result.Response`) ; prédicat d'éphémère ; 5 non complété ⇒
  « still loading » ; 5 complété par un followup ⇒ réussite, et `ShouldHaveFollowedUp` échoue avec la
  note sur le `defer` ; 7 ⇒ message du composant ; 9 ⇒ « creates no message » ; réponse supprimée par
  `DELETE …/messages/@original` ⇒ « no longer exists » ; prédicat faux ⇒ texte du prédicat et contenu
  dans le message ; prédicat qui lève ⇒ exception propagée ; prédicat non appelé sans message.
- **Followups** : les trois méthodes, avec et sans prédicat ; ordre de création ; marque `*` ; un
  followup refusé (`10015` avant la réponse) n'est pas un followup mais figure dans les requêtes
  rattachées du message.
- **Modal** : tout modal, bon `custom_id`, mauvais `custom_id` (le message cite le réel), aucun modal.
- **Choix** : liste non vide ; liste vide ⇒ échec ; pas de callback 8.
- **Refus** : tout refus ; par code ; mauvais code (le message liste les refus réels) ; code `0` par
  `discord.Rest.Intercept(…, RestEffect.RateLimited(…))` sur la route de callback ; refus inline en
  transport `Http` ; `ShouldNotHaveRejectedCallback` dans les deux sens.
- **Communs** : récepteur `null` ⇒ `ArgumentNullException` pour les dix méthodes ; l'échec est une
  `FakeDiscordAssertionException` ; une photographie ancienne échoue encore après une réponse
  ultérieure du bot, la suivante (`GetResult`) réussit ; l'assertion vaut après `DisposeAsync` du fake.
- **Message** : présence de la phrase, des sept rubriques dans l'ordre, des notes ; plafond (11
  followups ⇒ « … and 1 more » ; 12 requêtes ⇒ « … and 2 more ») ; le jeton lu sur
  `interaction.Token` n'apparaît pas, le chemin de callback est masqué (`[redacted]`).

### Écarts avec l'amendement 12B

Aucun écart avec l'amendement.

## Assertions sur `ServiceExecutionResult`

Assertions sur `ServiceExecutionResult` ([amendement 12C](../adr/0012-agnostic-assertions.md#amendement-12c--assertions-sur-serviceexecutionresult)) :
livrées dans le package Services (M2-14E), détail dans
[`services.md`](services.md#assertions-sur-serviceexecutionresult) ; elles n'utilisent que l'API
publique du cœur, `AssertionMessage` et `InteractionAssertionMessage` restent internes.

## Assertions sur les frames Gateway

Décision et signatures publiques :
[amendement 12D](../adr/0012-agnostic-assertions.md#amendement-12d--journal-des-frames-gateway-et-ses-assertions) de
l'ADR 0012 (forme de l'API et masquage : UR-157 ; nom d'event contrôlé sur sa forme : UR-158). Ce que les assertions
lisent, `discord.Recorded.GatewayFrames` (`RecordedGatewayFrame` : projection, masquage des jetons, photographie) :
[`gateway.md`](gateway.md), « Journal des frames ». Types et fichiers : tableau « Types et fichiers » plus haut.

Six méthodes d'extension, namespace racine :

```csharp
public static IReadOnlyList<RecordedGatewayFrame> ShouldHaveDispatched(this IEnumerable<RecordedGatewayFrame> frames, string eventName,
    Func<RecordedGatewayFrame, bool>? predicate = null, [CallerArgumentExpression(nameof(predicate))] string? predicateExpression = null);
public static RecordedGatewayFrame ShouldHaveDispatchedOnce(/* same parameters */);
public static void ShouldNotHaveDispatched(/* same parameters */);

public static IReadOnlyList<RecordedGatewayFrame> ShouldHaveSent(this IEnumerable<RecordedGatewayFrame> frames, GatewayOpcode opcode,
    Func<RecordedGatewayFrame, bool>? predicate = null, [CallerArgumentExpression(nameof(predicate))] string? predicateExpression = null);
public static RecordedGatewayFrame ShouldHaveSentOnce(/* same parameters */);
public static void ShouldNotHaveSent(/* same parameters */);
```

Un seul récepteur, `IEnumerable<RecordedGatewayFrame>` : `discord.Recorded.GatewayFrames`, ou une tranche
(`frames.Skip(before)`, `frames.Where(f => f.SessionId == client.SessionId)`). Aucun accès au fake : pas de
`ThrowIfDisposed` (la lecture de `GatewayFrames` le fait), et une assertion vaut sur une liste prise avant
`DisposeAsync`. La remarque XML de la classe dit qu'une frame est une écriture, pas une lecture, que rien n'attend, et
renvoie à `Gateway.FlushAsync`.

### Frames retenues

| Méthodes | Candidate (« même nature ») | Retenue |
| --- | --- | --- |
| `ShouldHaveDispatched…` | `Direction == ToClient`, `Opcode == GatewayOpcode.Dispatch`, `EventName` égal à `eventName` en comparaison ordinale | candidate, et prédicat vrai ou absent |
| `ShouldHaveSent…` | `Direction == FromClient`, `Opcode == opcode` | candidate, et prédicat vrai ou absent |

Le test « candidate » est `GatewayFrameTarget.IsCandidate`. `READY` et `RESUMED` sont des dispatchs comme les autres.
Un rejeu, ou la frame d'une autre session, est une candidate de plus : `…Once` échoue alors, et le message le dit
(notes). Une frame du client sans opcode lisible et un close ne sont candidates à rien : ils se lisent par LINQ
(`f.CloseCode`).

Ordre des contrôles :

1. `frames`, puis `eventName`, non nuls (`ArgumentNullException`) ;
2. forme de `eventName` ou de `opcode` (tableau suivant), **avant** toute énumération : une suite paresseuse n'est pas
   consommée si l'appel est incorrect ;
3. énumération, **une fois**, dans l'ordre ; un élément `null` lève quand l'énumération l'atteint ;
4. prédicat : appelé sur les seules candidates, une fois chacune, dans l'ordre ; son exception est propagée telle
   quelle.

Un prédicat doit tolérer un `Data` nul : pour une frame d'un client, message sans `d` **ou** avec un nom de propriété
qui n'est pas un texte Unicode valide (surrogate isolé, `{"op":1,"\ud800":1}` : elle garde son opcode et reste
candidate) ; et pour un **dispatch** dont le payload porte un tel nom, que seul `Gateway.Dispatch` peut introduire
(la projection ne peut alors pas masquer le `d`). Il tient compte aussi du type JSON écrit par l'expéditeur : NetCord
écrit les IDs de ses commandes (`guild_id` des op 4 et 8) en **nombres** (`GetUInt64()`), le fake en chaînes. Un
`Data` non nul peut encore porter une chaîne dont les octets ne sont pas de l'UTF-8 (message brut d'un client) :
`GetString()` et `GetRawText()` lèvent alors `InvalidOperationException`.

| Cas | Exception (paramètre) | Message |
| --- | --- | --- |
| `eventName` qui n'est pas `[A-Z][A-Z0-9_]*` (vide, `MessageCreate`, `message_create`, espace) | `ArgumentException` (`eventName`) | « The event name '`<eventName>`' is not valid: write the name Discord sends in the `t` field, in upper snake case, such as MESSAGE_CREATE. » |
| `opcode` `Dispatch` (0) | `ArgumentException` (`opcode`) | « The opcode Dispatch (0) is sent by Discord, never by a client, so no frame from a client can match it. To assert on an event the bot was sent, use ShouldHaveDispatched. » |
| `opcode` `Reconnect` (7) | `ArgumentException` (`opcode`) | « The opcode Reconnect (7) is sent by Discord, never by a client, so no frame from a client can match it. To assert that the bot did not reconnect, use ShouldHaveSentOnce(GatewayOpcode.Identify) and ShouldNotHaveSent(GatewayOpcode.Resume). » |
| `opcode` `InvalidSession` (9), `Hello` (10), `HeartbeatACK` (11) | `ArgumentException` (`opcode`) | « The opcode `<Nom>` (`<n>`) is sent by Discord, never by a client, so no frame from a client can match it. » |
| élément `null` | `ArgumentException` (`frames`) | « The sequence contains a null element. » |

Tout autre `opcode` est accepté, valeur hors de l'énumération comprise (31, 43, 200) : un client peut l'avoir envoyé.
Le nom d'event n'est comparé à **aucune liste** : `Gateway.Dispatch` accepte tout nom, et aucune spec ne les énumère
(un nom bien formé mais faux fait réussir `ShouldNotHaveDispatched`, limite assumée par l'amendement, UR-158). Un nom
que `Gateway.Dispatch` a accepté sans cette forme se lit par LINQ sur `EventName`.

### Message d'échec des frames (`GatewayFrameAssertionMessage.Build`)

En anglais, lignes séparées par `\n`, nombres en culture invariante ; le texte exact n'est pas un contrat. `<Op>` est
un opcode écrit `Nom (n)` (`RequestGuildUsers (8)`), ou `opcode n` hors de l'énumération
(`GatewayFrameAssertionMessage.Name`). `[ where …]` : le texte du prédicat (`predicateExpression`, ou `<predicate>` si
le compilateur ne l'a pas fourni), absent sans prédicat.

| Assertion | Phrase |
| --- | --- |
| `ShouldHaveDispatched` | « Expected at least one dispatch of `<EVENT>`[ where …], but found none. » |
| `ShouldHaveDispatchedOnce` | « Expected exactly one dispatch of `<EVENT>`[ where …], but found none. » ou « …, but found `<n>`. » |
| `ShouldNotHaveDispatched` | « Expected no dispatch of `<EVENT>`[ where …], but found `<n>`. » |
| `ShouldHaveSent` | « Expected at least one `<Op>` frame from a client[ where …], but found none. » |
| `ShouldHaveSentOnce` | « Expected exactly one `<Op>` frame from a client[ where …], but found none. » ou « …, but found `<n>`. » |
| `ShouldNotHaveSent` | « Expected no `<Op>` frame from a client[ where …], but found `<n>`. » |

Puis, après une ligne vide :

- **Suite vide** : « No Gateway frame was recorded. », puis les notes.
- **Section des candidates** : « Dispatches of `<EVENT>` (`<k>` of `<n>` frames examined; * = match): » ou
  « `<Op>` frames from a client (`<k>` of `<n>` frames examined; * = match): », une ligne par candidate, avec son `d` ;
  absente sans candidate.
- **Section des autres** : « Other frames (`<k>`): », sans `d` ; absente pour les assertions `ShouldNot…`.
- **Une ligne** : `*` (retenue) ou deux espaces ; `#rang` (à partir de 1 dans la suite examinée) ; `c<ConnectionNumber>` ;
  `->` vers le client, `<-` venant du client ; puis le libellé :
  - dispatch : `<EVENT>` (passé par `AssertionMessage.Shorten` : `Gateway.Dispatch` accepte tout nom, sauts de ligne
    compris), ` s=<Sequence>` s'il est connu, ` (replay)` si `IsReplay` ;
  - autre opcode : `<Op>` ;
  - close : `close <code>`, suivi du libellé entre guillemets s'il n'est pas vide, passé par
    `AssertionMessage.Shorten(CloseDescription)` : celui d'un close du client est un texte libre ;
  - ni opcode ni close : `unreadable message` ;
  - pour une candidate dont `Data` n'est pas nul : deux espaces, puis `AssertionMessage.Shorten(Data.GetRawText())`,
    ou `(unreadable data)` si `GetRawText()` lève `InvalidOperationException` (octets qui ne sont pas de l'UTF-8 dans
    une chaîne : le lecteur JSON les accepte, seul le transcodage échoue).
- **Plafonds** : 10 lignes par section, puis « … and `<n>` more ».
- **Jeton** : le `d` écrit est celui de la projection publique, donc la valeur d'aucune propriété `token`. La garantie
  s'arrête là : `Sequence` et le libellé d'un close viennent de l'entrée interne, et un jeton qu'un client écrirait
  dans le libellé de son close, ou dans une autre propriété du `d`, figurerait dans le message.

```
Expected exactly one dispatch of MESSAGE_CREATE, but found 2.

Dispatches of MESSAGE_CREATE (2 of 10 frames examined; * = match):
* #5 c1 -> MESSAGE_CREATE s=3  {"id":"1300","channel_id":"1100","content":"!ping",…
* #9 c2 -> MESSAGE_CREATE s=3 (replay)  {"id":"1300","channel_id":"1100","content":"!ping",…

Other frames (8):
  #1 c1 -> Hello (10)
  #2 c1 <- Identify (2)
  #3 c1 -> READY s=1
  …

A frame marked (replay) was sent again by a RESUME: filter with f => !f.IsReplay to count each event once.
```

Notes, chacune précédée d'une ligne vide, dans cet ordre :

| Note | Quand | Texte |
| --- | --- | --- |
| rejeu | `ShouldHaveDispatchedOnce` avec plus d'une retenue, dont une au moins a `IsReplay` | « A frame marked (replay) was sent again by a RESUME: filter with f => !f.IsReplay to count each event once. » |
| sessions | `ShouldHaveDispatchedOnce` avec plus d'une retenue, aucune en rejeu, sur plusieurs `SessionId` distincts (les nuls ne comptent pas) | « The matches were written to `<k>` sessions: every session that receives an event gets its own frame; filter with f => f.SessionId == client.SessionId. » |
| aucune frame vers un client | `ShouldHaveDispatched` ou `…Once` sans retenue, quand la suite n'a aucune frame `ToClient` | « No frame was written to a client: a dispatch exists only for a connected session, and only for an event its intents allow. » |
| salon non vu | `ShouldHaveDispatched` ou `…Once` sans retenue, pour `MESSAGE_CREATE`, `MESSAGE_UPDATE`, `MESSAGE_DELETE`, `MESSAGE_DELETE_BULK`, les quatre `MESSAGE_REACTION_…`, `CHANNEL_PINS_UPDATE` et `TYPING_START`, que d'autres frames aient été écrites ou non | « The bot may not see the channel: the content of a guild channel it cannot view is not sent to it. » |
| bans | de même, pour `GUILD_BAN_ADD` et `GUILD_BAN_REMOVE` | « The bot may lack a permission: this event needs BAN_MEMBERS or VIEW_AUDIT_LOG in the guild. » |
| invitations | de même, pour `INVITE_CREATE` et `INVITE_DELETE` | « The bot may lack a permission: this event needs MANAGE_CHANNELS in the channel of the invite. » |
| fil non vu | de même, pour `THREAD_CREATE`, `THREAD_UPDATE`, `THREAD_DELETE`, `THREAD_MEMBER_UPDATE` et `THREAD_MEMBERS_UPDATE` ; pas pour `THREAD_LIST_SYNC`, qui annonce un gain d'accès et n'est jamais retenu | « The bot may not see the thread: it needs to see its parent channel and, for a private thread, to be in it or have MANAGE_THREADS. » ; suivi, pour `THREAD_MEMBER_UPDATE` (qui ne part qu'au désarchivage d'un fil dont le bot est membre), de « It is sent only when a thread the bot is in is unarchived. » et, pour `THREAD_MEMBERS_UPDATE` (qui demande `GUILD_MEMBERS` quand il concerne un tiers), de « About members other than the bot, it also needs the GUILD_MEMBERS intent (GatewayIntents.GuildUsers). » |
| photographie | toute assertion positive sans retenue | « The assertion reads this snapshot only: await discord.Gateway.FlushAsync() before taking it, so that what the test caused has been dispatched and handled; a handler that really suspends needs the test's own signal. » |

Jamais de note « photographie » pour une assertion `ShouldNot…`, ni de note de permission.

Les notes « salon non vu », « bans », « invitations » et « fil non vu » (`GatewayFrameAssertionMessage.PermissionNote`) reprennent ce que
l'état ne met pas en file ([`state.md`](state.md), « Ce que la Gateway dit au bot »). L'assertion ne lit que la
photographie : elle ne sait pas ce que le bot voit, d'où « may ». Un event nouveau que l'état réserve s'ajoute à
`PermissionNote`.

La note « sessions » compte les `SessionId`, pas les connexions : une session reprise change de connexion, et deux
sessions peuvent se suivre sur une même connexion (après un op 9). Compter les connexions proposerait un filtre inutile
dans le premier cas et n'en proposerait aucun dans le second.

### Tests des assertions sur les frames

`tests/Enx.NetCord.Testing.Tests/Assertions/RecordedGatewayFrameAssertionsTests.cs` et
`GatewayFrameAssertionMessageTests.cs` (support `GatewayFrameAssertionTestSupport`), avec un vrai `GatewayClient`
connecté au fake (connexion brute pour ce que NetCord n'envoie pas : opcode hors de l'énumération, message illisible).
Sans `[Parity]`, comme `RecordedRequestAssertionsTests` : la ligne `harness:gateway-frames` est prouvée par les tests
du journal (`Gateway/RecordedGatewayFrameTests`).

- **Dispatchs** : les trois méthodes, avec et sans prédicat ; la valeur rendue est l'instance de `GatewayFrames`, les
  listes dans l'ordre du journal ; `READY` ; un event filtré par les intents ; un event émis par `Gateway.Dispatch` ;
  une tranche `Skip(before)`.
- **Envois** : op 3, 4 et 8 ; `Identify` et `Resume` avant et après `Disconnect(UnknownError)` ; deux `Identify` après
  `InvalidateSession()` ; opcodes 31, 43 et 200.
- **Barrière** : un handler retenu par un signal du test : l'op 8 est absent, puis présent après le signal et
  `FlushAsync`.
- **Rejeu et sessions** : `…Once` échoue sur un dispatch rejoué ou écrit à deux sessions, réussit avec le filtre.
- **Mauvais usage** : chaque cas du tableau, suite paresseuse non énumérée, `null`, prédicat qui lève, prédicat limité
  aux candidates ; liste prise avant `DisposeAsync`.
- **Message** : phrase, prédicat, sections, marques, `(replay)`, closes, `unreadable message`, `(unreadable data)`,
  dispatch sans `Data`, nom d'event avec saut de ligne, plafond, chaque note et son absence pour `ShouldNot…`,
  aucun jeton. La note « sessions » est jugée sur deux sessions (deux connexions, puis une seule après
  `InvalidateSession`) et absente pour une session reprise sur deux connexions.

## À implémenter

- **Règles communes aux lots futurs** : nom en `Should…` ; une classe statique par type observé dans
  `Assertions/`, namespace racine ; vérification immédiate sur une photographie, sans attente ;
  valeur observée rendue, non nulle, pour enchaîner ; `FakeDiscordAssertionException` pour l'échec,
  `Argument*Exception` pour le mauvais usage ; message qui cite les observations utiles ;
  délégués, jamais d'arbres d'expression.
- **M6-01** : guide des recettes (composition avec xUnit, NUnit, MSTest, Shouldly,
  FluentAssertions).
- **M5-ERGO-01P, 01A, 01B** : messages d'un salon, section suivante.

## Messages d'un salon — à implémenter (M5-ERGO-01P, 01A, 01B)

Décision et signatures publiques :
[amendement 12E](../adr/0012-agnostic-assertions.md#amendement-12e--messages-dun-salon--lecture-attente-et-assertions) de
l'ADR 0012. Rien n'est livré. Cette section couvre aussi ce qui sort d'`Assertions/` (lecture d'état, façade, attente) :
l'implementer de 01A en reporte l'état dans [`state.md`](state.md) (« Messages, pins et réactions », « Signal de réveil ») et
ne garde ici que les assertions.

### Lots

| Tâche | Agent | Contenu | Dépend de |
| --- | --- | --- | --- |
| M5-ERGO-01P | `interactions-implementer` | Sans changement de comportement : sortir de `FakeDiscordInteractions` la projection `MessageSnapshot` → `RestMessage` (`ToRestMessage`, `JsonMessageInfo`) et le relais d'attente (`WaitForSignalAsync`) vers deux types internes de `Recording/`, dossier ouvert aux deux agents. Le `TaskCompletionSource` du relais part avec lui : dans `AsynchronousContinuationsTests.Sources_EveryTaskCompletionSource_RunsItsContinuationsAsynchronously`, l'entrée attendue `Interactions/FakeDiscordInteractions.cs` devient `Recording/SignalWait.cs` | — |
| M5-ERGO-01A | `rest-implementer` | Lecture d'état et signal, `FakeDiscordMessages`, `ChannelMessages`, `WaitForAsync`, fermeture, tests, ligne de parité, `state.md` | 01P ; M4-REST-06A (passe des sondages, mêmes fichiers de `State/` et `state.md` : tâches sérialisées) |
| M5-ERGO-01B | `rest-implementer` | `ChannelMessagesAssertions`, message d'échec, tests, cette section réécrite telle que livrée ; même branche que 01A | 01A |
| M5-ERGO-01C | `test-engineer` | `samples/SampleBot.Tests` : `HostTests` (les trois tests de commande texte), `TextCommandTests.AssertReplied` | 01B |
| M5-ERGO-01D | `docs-writer` | Guides : lire ce que le bot a envoyé, attendre un handler qui se suspend ; copies exécutées par le `test-engineer` | 01C |

01P peut être fondue dans 01A si l'orchestrateur ouvre `Interactions/FakeDiscordInteractions.cs` au `rest-implementer` pour ce
lot. Sans elle, ne **pas** recopier la projection ni le relais : s'arrêter et le signaler.

### Types et fichiers

| Type | Fichier | Visibilité | Rôle |
| --- | --- | --- | --- |
| `RestMessageProjection` | `Recording/RestMessageProjection.cs` | `internal`, statique | `MessageWire.ToResponse(message, state.FindUser)`, `FakeDiscordJsonContext`, relu par NetCord (`JsonMessage`), `new RestMessage(json, client)` ; seul chemin vers un `RestMessage` de photographie (01P) |
| `SignalWait` | `Recording/SignalWait.cs` | `internal`, statique | le relais de `WaitForSignalAsync`, pour un ou deux signaux ; reprise sur le pool, continuations détachées à la reprise et à l'abandon (01P) |
| `FakeDiscordMessages` | `FakeDiscordMessages.cs` (racine) | public, `sealed`, constructeur `internal` | `discord.Messages` : `In`, `WaitForAsync` ; son client NetCord, créé à la demande, et son jeton de fermeture |
| `ChannelMessages` | `Recording/ChannelMessages.cs` | public, `sealed`, constructeur `internal` | la photographie ; membre `internal` `RefusedRequests` |
| `ChannelMessagesAssertions` | `Assertions/ChannelMessagesAssertions.cs` | public, statique | les trois méthodes |
| `ChannelMessagesAssertionMessage` | `Assertions/ChannelMessagesAssertionMessage.cs` | `internal` | message d'échec, et bloc d'état de l'annulation de `WaitForAsync` |

### Lecture d'état

Une opération de `FakeDiscordState` sans `StateCaller`, comme `GetInteractionOutcome` : une lecture pour le test, qui écrit
aussi (étape 4). `RestIsolationTests` l'interdit à `Rest/` par défaut, puisqu'elle ne prend pas de `StateCaller`. Ne **pas**
l'inscrire dans `AllowedUnguardedMembers`, qui liste ce que `Rest/` a le droit d'appeler : l'ajouter à `mustBeForbidden`
(`ForbiddenMembers_ComputedFromTheStateApi_CoverTheReadsThatSkipTheAccessCheck`), à côté de `GetInteractionOutcome`. Elle rend
les messages détachés, pour chacun s'il est « écrit par le bot », et le signal `changed`. Sous **une** prise de verrou, dans
cet ordre :

1. Armer le signal (voir plus bas), avant tout le reste : une photographie qui archive un fil réveille son propre waiter une
   fois, sans boucler (règle d'[`interactions.md`](interactions.md), « Attentes »).
2. Résoudre le salon **sans** `GuildAccess` : une guilde sans le bot, un salon que le bot ne voit pas et un salon privé sans le
   bot se lisent. Inconnu ⇒ refus.
3. Salon sans messages (catégorie, forum, media : le trait qui vaut `CannotSendInNonTextChannel` à `CreateMessage`) ⇒ refus.
4. Passes d'échéance du salon, comme `GetInteractionOutcome` (`ArchiveDueThreadsOfChannelUnderLock`) ; la passe des sondages
   au même endroit (M4-REST-06A). La lecture n'est donc pas passive : elle peut publier `ThreadUpdated`, donc un dispatch, et
   la XML doc le dit comme celle de `GetResult`.
5. Messages : l'index que lit `ListMessages` (message de départ d'un fil ouvert depuis un message compris), entier, par ID
   croissant ; `Snapshot(message, channel.GuildId)` tel quel, jamais `AsReadByApplication`. Les éphémères n'y sont pas.
6. « Écrit par le bot » : `IsUserMessageType(type)` (0, 19, 20, 23), **et** l'auteur est le bot (`AuthorId`) ou un webhook de
   son application (`Webhook?.ApplicationId`), **et** le message n'a pas le drapeau `LOADING` (`LoadingFlag`). La moitié
   « auteur » est celle de `MessageContentAccess.CanRead` : un seul prédicat, partagé. Le drapeau écarte la réponse différée
   publique : un callback 5 range dans le salon un message du bot au contenu vide, qui reste dans `All` et n'entre dans
   `Sent` qu'une fois complété, avec le même ID. Sans cela `ShouldHaveSentOnce()` réussirait dès le `defer`
   (`ShouldHaveRespondedWithMessage` l'écarte de même, amendement 12B).

**Signal.** Un `TaskCompletionSource` par fake, créé par une fabrique unique avec `RunContinuationsAsynchronously`
(`Architecture/AsynchronousContinuationsTests` le contrôle ; 01A ajoute son fichier à la liste attendue s'il est nouveau),
remplacé puis complété sous le verrou. Il est levé **en tête** de `Publish`, avant le retour anticipé (aucun abonné, fait tu
au bot), pour **tout** fait, sans liste de types : un fait nouveau est couvert par construction, au prix de réveils pour
rien. Ne le remplacer que s'il a été armé depuis sa création (pas d'allocation par fait sans waiter). Une mutation qui
changerait un message d'un salon sans publier de fait le lève aussi, et s'ajoute ici ; aucune n'est connue. Avancer l'horloge
ne publie rien : voir les limites de `WaitForAsync`.

### `FakeDiscordMessages`

**`In(channelId)`** : `ThrowIfDisposed` ; le journal **d'abord** (les tentatives sans réponse ou de statut ≥ 400, mêmes
instances que `Recorded.Requests`, par un membre `internal` de `DiscordRecording`), puis l'état ; chaque message projeté une
fois par `RestMessageProjection` ; `Sent` porte les instances d'`All` ; listes en lecture seule, neuves à chaque appel. Peut
être appelé d'un handler Gateway.

| Cas | Exception | Message |
| --- | --- | --- |
| fake fermé | `ObjectDisposedException` | celui du fake |
| salon inconnu | `InvalidOperationException` | « No channel of this fake has the ID `<id>`. » |
| salon sans messages | `InvalidOperationException` | « Channel `<id>` is a `<category \| forum channel \| media channel>` and holds no message. For a forum or media channel, pass the ID of a post, which is a thread. » |

**`WaitForAsync(channelId, condition, ct)`** :

1. `ArgumentNullException.ThrowIfNull(condition)`, `ThrowIfDisposed`, puis une première photographie **avant** de rendre la
   tâche : un salon inconnu lève à l'appel, comme l'ID inconnu de `Interactions.WaitForAsync`.
2. Boucle : jeton, fermeture, photographie avec son signal, condition **hors de tout verrou**, puis `SignalWait` sur le signal
   et le jeton du test lié à la fermeture. L'exception de la condition sort telle quelle.
3. Salon supprimé pendant l'attente : l'`InvalidOperationException` du tableau, suivie de «  It was deleted while the wait was
   pending. ».
4. Annulation : `OperationCanceledException` du jeton du test, message « The wait on channel `<id>` was canceled before its
   condition held. », une ligne vide, puis le bloc d'état (`ChannelMessagesAssertionMessage`) d'une photographie **reprise à
   l'annulation** : une requête refusée (403, 429) ne change rien dans l'état, donc ne réveille pas l'attente, et la dernière
   photographie de la boucle peut l'ignorer. Si cette reprise lève (salon supprimé, fake fermé), repli sur la dernière
   photographie de la boucle. Fermeture du fake : `ObjectDisposedException`. Ni l'une ni l'autre ne reprend sur le fil qui
   annule ou ferme.
5. `FakeDiscord.DisposeAsync` appelle `Close()` : attentes abandonnées, client libéré, comme `FakeDiscordInteractions.Close`.

Limites à écrire dans la XML doc :

- aucun minuteur : passer le jeton du test (`[Fact(Timeout = …)]` avec xUnit) ;
- avancer l'horloge du fake ne publie aucun fait : une attente sur une échéance (fil archivé, sondage terminé) ne se réveille
  qu'à l'opération suivante sur l'état. Avancer l'horloge **avant** d'attendre (la première photographie lance les passes),
  ou relire par `In` ;
- l'exception d'un handler n'est pas relancée (UR-156) ;
- la photographie rendue peut précéder le dispatch de ses propres messages (`FlushAsync` avant de lire des frames ou le cache
  du client) ;
- appelée d'un handler Gateway, elle le suspend et la barrière ne l'attend plus.

### Assertions (`ChannelMessagesAssertions`)

`ArgumentNullException.ThrowIfNull(messages)`, seul contrôle d'argument ; `Sent` énuméré une fois, dans l'ordre ; prédicat
appelé une fois par message de `Sent`, son exception propagée ; son texte est `predicateExpression`, ou `<predicate>`. Aucun
accès au fake : une assertion vaut après `DisposeAsync`. Les valeurs rendues sont les instances de la photographie.

| Méthode | Réussit si | Rend | Phrase (« Expected the bot to have sent … ») |
| --- | --- | --- | --- |
| `ShouldHaveSent` | au moins un message de `Sent` retenu | les retenus, du plus ancien au plus récent | « at least one message in channel `<id>`[ where …], but found none. » |
| `ShouldHaveSentOnce` | exactement un | ce message | « exactly one message in channel `<id>`[ where …], but found none. » ou « …, but found `<n>`. » |
| `ShouldNotHaveSent` | aucun | — | « no message in channel `<id>`[ where …], but found `<n>`. » |

### Message d'échec (`ChannelMessagesAssertionMessage.Build`)

En anglais, lignes séparées par `\n`, nombres en culture invariante ; le texte exact n'est pas un contrat. La phrase, une ligne
vide, le bloc d'état (trois rubriques toujours présentes), puis les notes.

```
Expected the bot to have sent exactly one message in channel 1100 where m.Content == "You rolled 4 (d6).", but found none.

Messages of the bot (1; * = match):
  #2 1302 reply to 1301  You rolled 3 (d6).
Other messages (1):
  #1 1301 by alice (1201)  !roll
Refused requests (1):
  #1 POST /channels/1100/messages -> 403 (50013)  {"content":"You rolled 4 (d6)."}

The assertion reads this snapshot only: await discord.Gateway.FlushAsync() before taking it; for a handler that really suspends, wait with discord.Messages.WaitForAsync.
```

| Rubrique | Contenu |
| --- | --- |
| `Messages of the bot (<n>; * = match):` | vide : `Messages of the bot: none` ; une ligne par message de `Sent` : `*` ou deux espaces, `#rang` (rang dans `All`, à partir de 1), `<Id>`, ` by webhook <Username> (<WebhookId>)` pour un message de webhook entrant, c'est-à-dire si `WebhookId == Author.Id` seulement (un message d'interaction porte en `WebhookId` l'ID de l'application, et le bot pour auteur), ` reply to <id>` s'il cite un message (`MessageReference.MessageId`, type 19), ` [edited]` si `EditedAt`, deux espaces, puis la fin d'une ligne de message d'`InteractionAssertionMessage` (contenu par `Shorten` ou `(no content)`, compteurs non nuls d'embeds, de composants et de pièces), rendue `internal` et **partagée** |
| `Other messages (<n>):` | vide : `Other messages: none` ; `#rang <Id> by <Username> (<AuthorId>)`, ` type <n>` hors 0 et 19, ` [loading]` si `Flags` a `MessageFlags.Loading` (la réponse différée du bot, qui n'est pas dans `Sent`), deux espaces, contenu par `Shorten` ou `(no content)` ; sans compteurs ni `*` |
| `Refused requests (<n>):` | vide : `Refused requests: none` ; `RefusedRequests` par `AssertionMessage.AppendRequest`, corps de requête compris, `#rang` dans cette liste |

- **Plafonds** : les dix **dernières** lignes de chaque rubrique, précédées de « … and `<n>` earlier » : dans un salon, la fin
  compte.
- **Note « rien du bot »**, assertion positive et `Sent` vide : « Nothing the bot wrote is in this channel. An ephemeral
  response is in no channel (read the InteractionResult), a deleted message is gone (Recorded keeps its requests), and a reply
  sent elsewhere (a DM, a thread) is in that channel. »
- **Note sur le `defer`**, assertion positive sans message retenu, quand `All` porte un message `[loading]` : « A deferred
  response is still loading: it is not a message the bot sent until a followup or an edit completes it. Wait for it with
  discord.Messages.WaitForAsync. » (placée avant la note sur la photographie, à la place de la note « rien du bot »).
- **Note sur la photographie**, assertion positive sans message retenu : la ligne de l'exemple. Aucune note pour
  `ShouldNotHaveSent`.
- **Jeton** : les chemins sont ceux du journal, masqués ; les corps y figurent tels qu'envoyés, comme dans le lot 1.

### Tests

- **01A**, `tests/Enx.NetCord.Testing.Tests/Facade/` (`ChannelMessagesTests.cs`, `ChannelMessagesWaitTests.cs`),
  `[Parity("harness:channel-messages")]`, messages envoyés par le vrai
  `RestClient` : contenu, embed, fichier (multipart), message cité, édition (contenu courant, `EditedAt`), suppression et
  suppression en lot (absents) ; message d'un tiers et avis d'épinglage dans `All` seul ; webhook du bot, avec et sans `wait`,
  dans `Sent` ; réponse publique et followup d'une interaction dans `Sent`, éphémère absent ; **`defer`, puis réponse
  complétée** : après un callback 5 public, le message est dans `All` avec `LOADING` et `Sent` est vide
  (`ShouldNotHaveSent` réussit, `ShouldHaveSentOnce` échoue), puis le premier followup le fait entrer dans `Sent`, sous le
  même ID, et réveille une attente posée sur `Sent.Count == 1` ; fil, post de forum, DM
  (`Seed.DMChannel`), group DM, salon privé sans le bot, salon que le bot ne voit pas, contenu d'un tiers entier sans
  `MessageContent` ; ordre ; `Sent` ⊂ `All` par référence ; photographie antérieure inchangée ; ni entrée au journal ni frame
  Gateway, sauf le `THREAD_UPDATE` d'un fil échu que la lecture archive ; chaque ligne du tableau des refus. Attente :
  condition déjà vraie ; réveil par création, édition, suppression, réaction ; handler retenu par un signal du test, qui
  répond après `FlushAsync` ; annulation : le message porte l'état et une requête refusée **arrivée après** la dernière
  photographie de la boucle (403 qui ne réveille rien) ; fermeture et salon supprimé pendant l'attente ; condition qui lève ;
  échéance : horloge avancée avant l'attente ⇒ vue à la première photographie, avancée pendant ⇒ vue au réveil suivant
  seulement ; fil de reprise et réveil jamais perdu, sur le modèle de `WaitForAsyncWakeTests`. `Architecture/` : le nom de la
  lecture dans `mustBeForbidden` de `RestIsolationTests`.
- **01B**, `tests/Enx.NetCord.Testing.Tests/Assertions/ChannelMessagesAssertionsTests.cs` et
  `ChannelMessagesAssertionMessageTests.cs`, sans `[Parity]` : le trio avec et sans prédicat, instances rendues, récepteur
  `null`, prédicat qui lève, validité après `DisposeAsync` ; éléments du message, marques (`*`, `[edited]`, `[loading]`),
  ` by webhook` pour un webhook entrant et absent pour une réponse d'interaction, plafonds, les trois notes et leur absence
  pour `ShouldNotHaveSent`, requête refusée (403 `50013` par un overwrite, 429 par `Rest.Intercept`).
- **Parité** : ligne `harness:channel-messages`, section « Harnais » d'[`interactions.md`](../parity/interactions.md), à côté
  de `harness:interaction-result` (01A).

## Tests

`tests/Enx.NetCord.Testing.Tests/Assertions/` : `RecordedRequestAssertionsTests` (les trois
méthodes sur les deux récepteurs, route inventoriée sans handler, prédicat qui lève, fake fermé et
liste détachée, suite paresseuse non énumérée quand le motif est refusé, élément `null`, retry après
429), `RoutePatternTests` (une ligne par cas du tableau des motifs, `instance_id` libre),
`AssertionMessageTests` (éléments et plafonds), `FakeDiscordAssertionExceptionTests` (interface
nommée `IAssertionException`), support dans `AssertionTestSupport`. Ces tests ne portent pas
`[Parity]` : ils ne prouvent aucun comportement de Discord. Les tests de `InteractionResult` sont
décrits dans la sous-section « Tests » des assertions sur `InteractionResult` et portent `[Parity("harness:interaction-assertions")]` ;
ceux des frames Gateway, dans « Tests des assertions sur les frames ».
