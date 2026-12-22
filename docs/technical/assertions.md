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
> `ServiceExecutionResult` (M2-14E, package Services : [section](#assertions-sur-serviceexecutionresult)).
> À implémenter : le journal public des frames Gateway (M3-10A) et ses assertions (M3-10B), amendement 12D :
> [section](#à-implémenter-m3-10a-m3-10b--journal-public-des-frames-gateway-et-ses-assertions).

## Types et fichiers

| Type | Fichier (`Assertions/`) | Visibilité | Rôle |
| --- | --- | --- | --- |
| `FakeDiscordAssertionException` | `FakeDiscordAssertionException.cs` | public, `sealed` | échec d'assertion ; deux constructeurs publics |
| `IAssertionException` | `IAssertionException.cs` | `internal`, vide | indice reconnu par son **nom** par xUnit v3 ; le nom ne doit pas changer |
| `RecordedRequestAssertions` | `RecordedRequestAssertions.cs` | public, statique | les six méthodes `Should…` |
| `RoutePattern` | `RoutePattern.cs` | `internal` | motif analysé, résolu par la table, ses valeurs concrètes |
| `AssertionMessage`, `RequestExpectation` | `AssertionMessage.cs` | `internal` | message d'échec des assertions sur le journal ; `AppendRequest`, `Shorten` et les plafonds sont `internal` et réutilisés par `InteractionAssertionMessage` |
| `InteractionResultAssertions` | `InteractionResultAssertions.cs` | public, statique | les dix méthodes `Should…` sur `InteractionResult` (voir plus bas) |
| `InteractionAssertionMessage`, `InteractionNotes`, `FollowupMarks` | `InteractionAssertionMessage.cs` | `internal` | message d'échec des assertions sur `InteractionResult` |

`DiscordRecording` expose en interne `Routes` (la `RouteTable` du fake, celle du pipeline et de
`Rest.Intercept`) et `ThrowIfDisposed()` ; aucun membre public ne s'ajoute et
`RecordedRestRequest` ne change pas. Les enregistrements rendus sont les instances du journal
(`Requests` projette chaque tentative une fois) : l'égalité de référence situe une requête.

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
  remplacés par des espaces, coupé à 200 caractères suivis de `…`).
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

## À implémenter (M3-10A, M3-10B) : journal public des frames Gateway et ses assertions

Décision et signatures publiques :
[amendement 12D](../adr/0012-agnostic-assertions.md#amendement-12d--journal-des-frames-gateway-et-ses-assertions) de
l'ADR 0012 (« Proposé » ; forme de l'API et masquage : UR-157 ; nom d'event contrôlé sur sa forme : UR-158). Le
journal interne est livré et **ne change pas** : [`gateway.md`](gateway.md), « Journal des frames ».

Deux parties, sur une même branche, dans cet ordre, parce que les périmètres d'écriture diffèrent :

| Partie | Agent | Écrit dans |
| --- | --- | --- |
| **M3-10A**, projection publique | `gateway-implementer` | `Recording/`, `FakeDiscord.cs`, XML doc de `Gateway/FakeDiscordGateway.cs`, `tests/…/Gateway/`, `docs/parity/gateway.md`, [`gateway.md`](gateway.md), skill `fake-gateway-event` |
| **M3-10B**, assertions | `rest-implementer` | `Assertions/`, `tests/…/Assertions/`, ce fichier |

### M3-10A — types et fichiers

| Type ou membre | Fichier (`Recording/`) | Visibilité | Consigne |
| --- | --- | --- | --- |
| `GatewayFrameDirection` | `GatewayFrameDirection.cs` (sorti de `GatewayFrameEntry.cs`) | **public**, namespace racine `Enx.NetCord.Testing` | la même énumération, `FromClient` puis `ToClient`, devient publique et change de namespace ; `GatewayFrameEntry` continue de l'utiliser. XML doc : `ToClient` est une frame **écrite** par le fake, lue ou non |
| `RecordedGatewayFrame` | `RecordedGatewayFrame.cs` | **public**, `sealed`, namespace racine | constructeur privé ; `internal static RecordedGatewayFrame From(GatewayFrameEntry entry)` ; huit propriétés publiques en lecture seule, deux internes (`Sequence`, `CloseDescription`) pour le message d'échec |
| `DiscordRecording.GatewayFrames` | `DiscordRecording.cs` | **public** | voir « Photographie » |
| `GatewayFrameJournal.SnapshotFrom(int start)` | `GatewayFrameJournal.cs` | `internal` | les entrées à partir de l'index `start`, copiées sous le verrou feuille ; `Snapshot()` reste |
| `GatewayFrameRedaction` | `GatewayFrameRedaction.cs` | `internal` | comportement inchangé ; le résumé XML ne dit plus « client message » ni « bot token » seulement |

`FakeDiscord` passe `gateway.Frames` au constructeur de `DiscordRecording`. Aucun autre type public ne change ; aucun
membre ne s'ajoute à `FakeDiscordGateway`. **Aucun fichier de test existant n'est à modifier** : ceux qui lisent
`discord.GatewayServer.Frames.Snapshot()` (octets bruts, `s`, libellé d'un close) sont dans des sous-namespaces de
`Enx.NetCord.Testing` et voient l'énumération déplacée sans `using`. Un `using` devenu superflu dans
`tests/…/Services/`, hors du périmètre du `gateway-implementer`, se signale dans le rapport au lieu d'être édité.

### M3-10A — projection (`RecordedGatewayFrame.From`)

| Propriété | Valeur |
| --- | --- |
| `Direction` | celle de l'entrée |
| `Opcode` (`GatewayOpcode?`, énumération de NetCord) | `entry.Opcode` s'il est dans `[0, 255]`, converti sans contrôle d'appartenance (31 et 43, absents de l'énumération, restent lisibles par conversion) ; `null` sinon : close, message que le fake ne décode pas, `op` hors de l'octet |
| `EventName` | `entry.EventName` (`t` d'un dispatch du fake ; toujours `null` pour une frame du client) |
| `Data` (`JsonElement?`) | le `d` masqué et détaché, voir ci-dessous |
| `IsReplay`, `CloseCode`, `ConnectionNumber`, `SessionId` | ceux de l'entrée |
| `Sequence`, `CloseDescription` (internes) | ceux de l'entrée |

`Data`, dans cet ordre, **sans jamais lever** :

1. `entry.Json` nul (close, message non décodé, nom de propriété illisible) ⇒ `null`.
2. `GatewayFrameRedaction.MaskTokens(entry.Json)`, **dans les deux sens** : une frame du client est déjà masquée à
   l'enregistrement, et la repasser ne coûte qu'une lecture, mais la garantie publique ne dépend alors d'aucun autre
   chemin. Résultat nul (nom illisible) ⇒ `null`.
3. Analyse du résultat ; racine qui n'est pas un objet, ou sans membre `d` ⇒ `null`. Le membre se lit par le lecteur
   tolérant du serveur (`TryGetMember`, qui saute un nom illisible), pas par `JsonElement.TryGetProperty`.
4. `d` présent ⇒ `Clone()` : `d: null` donne un `JsonElement` de genre `Null`, comme `RecordedRestRequest.RequestBody`.

Règle de masquage, la seule : la valeur de **toute** propriété nommée exactement `token`, à toute profondeur, quels que
soient son type, l'opcode et le sens, devient la chaîne `[redacted]` (`RestRedaction.Mask`) ; un `token` `null` est
gardé. Les quatre `token` du protocole sont couverts (`gateway-events.mdx` @ `f97af663` : Identify, Resume, Voice
Server Update, seuls champs de ce nom dans le fichier ; `receiving-and-responding.mdx` : l'objet interaction). Le reste
du `d` est gardé tel qu'envoyé, comme un corps du journal REST. Le client reçoit la frame intacte : rien ne change dans
l'écriture des frames (classe interne `Gateway/GatewayFrames.cs`, homonyme de la propriété publique sans conflit de
compilation), la file d'une connexion ni les dispatchs conservés d'une session.

### M3-10A — photographie (`DiscordRecording.GatewayFrames`)

- `_discord.ThrowIfDisposed()` (`ObjectDisposedException`), puis, sous le `_gate` de `DiscordRecording` : rattrapage par
  `SnapshotFrom(_projectedFrames.Count)`, une projection par entrée, puis une liste neuve `[.. _projectedFrames]`. Même
  mécanisme que `Requests`.
- **Identité** : une entrée est projetée une fois ; toutes les photographies rendent la même instance.
- **Verrous** : `_gate`, puis le verrou feuille du journal. Jamais `Gate` du serveur Gateway : la lecture est permise
  depuis un handler et pendant qu'une barrière attend. L'analyse JSON se fait sous `_gate`, comme pour `Requests`.
- **Ordre** : celui du journal, donc celui des transitions du serveur, les deux sens mêlés.
- Une liste déjà prise reste lisible après `DisposeAsync`.

XML docs à écrire (anglais) : sur `GatewayFrames`, ce qu'est une frame écrite (lue ou non), le rejeu, une frame par
session, l'absence de frame sans client connecté, `Abort` et `Dispose` sans entrée, « await `Gateway.FlushAsync` before
reading » ; sur `RecordedGatewayFrame`, « The value of every `token` property is masked; the rest of the payload is kept
as sent. » (pas « never holds a token » : un jeton écrit dans un contenu de message ou une URL n'est pas masqué) ; sur
`SessionId`, le lien avec `GatewayClient.SessionId` et les cas où il est nul (`HELLO`, l'`IDENTIFY` ou le `RESUME` qui
lie la session, une connexion dépossédée, dont la session a été reprise ailleurs, ce que le client envoie après un
close du fake) ; sur `FakeDiscordGateway.Dispatch`, qu'un `token` du payload est masqué dans le journal public et remis
intact au client.

### M3-10A — tests et parité

`tests/Enx.NetCord.Testing.Tests/Gateway/RecordedGatewayFrameTests.cs`, vrai `GatewayClient` sauf pour les messages
mal formés (connexion brute de `GatewayTestSupport`) ; chaque test porte `[Parity("harness:gateway-frames")]`.

- **Poignée de main** : `HELLO`, `IDENTIFY`, `READY`, `GUILD_CREATE` dans l'ordre, avec `Direction`, `Opcode`,
  `EventName`, `ConnectionNumber` ; `SessionId` nul pour les deux premiers, égal à `client.SessionId` ensuite.
- **Photographie** : liste neuve à chaque lecture ; une liste prise avant une action ne change pas ; la suivante rend
  les mêmes instances (`Assert.Same`) puis les nouvelles ; fake fermé ⇒ `ObjectDisposedException`, la liste déjà prise
  reste lisible.
- **`Data`** : `d` d'un `MESSAGE_CREATE` né d'un envoi REST ; `d: null` d'un op 7 (`RequestReconnect`) ⇒ genre `Null` ;
  `d` numérique d'un heartbeat ; message sans `d` ⇒ `null` ; modifier l'état après coup ne change pas un `Data` déjà lu.
- **Jetons** : `IDENTIFY` et `RESUME` ⇒ `[redacted]` ; `INTERACTION_CREATE` d'un `DispatchAsync` ⇒ `Data.token` vaut
  `[redacted]`, le jeton lu sur `interaction.Token` dans le handler n'apparaît dans le `GetRawText()` d'aucune frame, et
  le bot répond quand même ; même chose pour son rejeu ; `Dispatch("VOICE_SERVER_UPDATE", …)` ⇒ masqué dans le journal,
  reçu intact par le handler `VoiceServerUpdate` ; `token` imbriqué, objet, tableau, nombre ⇒ masqués ; `token: null`
  gardé ; le journal interne garde les octets d'origine (les tests existants de comparaison d'octets passent sans
  changement).
- **Rejeu** : `client.CloseAsync` en 4000, message seedé, `ResumeAsync` ⇒ frame `IsReplay`, `ConnectionNumber` 2, même
  `SessionId` ; `RESUMED` n'est pas un rejeu.
- **Closes** : `Disconnect(UnknownError)` ⇒ `ToClient`, `CloseCode` 4000, `Opcode` et `Data` nuls ; `CloseAsync` du
  client ⇒ `FromClient`, 1000 ; `Abort` et `Dispose` ⇒ aucune frame.
- **Opcodes** : binaire, JSON illisible, plus de 4 096 octets ⇒ `Opcode` et `Data` nuls ; `op` 70000 ⇒ `Opcode` nul ;
  op 31 ⇒ `(GatewayOpcode)31`.
- **Robustesse** : nom de propriété à surrogate isolé, dans les deux formes de `GatewayFrameJournalTests` ⇒ la lecture
  ne lève pas.
- **Attribution** : client shardé, chaque frame d'un shard porte `sharded[i].SessionId` ; deux clients ⇒ un
  `MESSAGE_CREATE` par session.
- **Verrous** : lecture depuis un handler ; lecture pendant que `Gate` est tenu et pendant des écritures (motifs de
  `GatewayFrameJournalTests`).
- **Sans client** : un fait committé sans session ne produit aucune frame.

Parité : une ligne dans le tableau « Sémantique transverse » de `docs/parity/gateway.md`, compteurs de l'en-tête
recalculés.

| Clé | Description | Fake | Tests | Note |
| --- | --- | --- | --- | --- |
| `harness:gateway-frames` | Journal public des frames (`discord.Recorded.GatewayFrames`) : deux sens, closes, rejeu marqué, attribution, jetons masqués | ✅ | ✅ | observation du fake sans équivalent Discord (amendement 12D de l'ADR 0012) ; assertions `ShouldHaveDispatched…` et `ShouldHaveSent…` : M3-10B, dont les tests ne portent pas `[Parity]` |

À reporter dans [`gateway.md`](gateway.md) par le `gateway-implementer`, dans cette même partie (ce fichier-ci est hors
de son périmètre : il n'y touche pas) :

- en-tête « Livré » et tableau « Types et fichiers » : `RecordedGatewayFrame`, `GatewayFrameDirection` publique,
  `SnapshotFrom` ;
- « Journal des frames » : le journal reste interne, sa **projection** est publique ; une sous-section « Projection
  publique » reprend les trois sous-sections M3-10A ci-dessus (projection, photographie, tests) ; la puce « Masquage »
  ne dit plus « à trancher avec l'exposition (M3-10) » mais donne la règle des deux niveaux (client masqué à
  l'enregistrement, tout masqué à la projection) ;
- « `Dispatch` : un event qui ne vient pas de l'état », ligne « Journal » : le `token` du payload est en clair dans le
  journal interne, masqué dans la projection publique ;
- « À implémenter » : la puce M3-10 et la mention du découpage ; « Tests » : le nouveau fichier ;
- skill `fake-gateway-event` : un test d'event peut lire `discord.Recorded.GatewayFrames` ; le journal interne reste le
  moyen de lire `s`, les octets bruts et le libellé d'un close.

### M3-10B — types et fichiers

| Type | Fichier (`Assertions/`) | Visibilité | Rôle |
| --- | --- | --- | --- |
| `RecordedGatewayFrameAssertions` | `RecordedGatewayFrameAssertions.cs` | public, statique, namespace racine | les six méthodes |
| `GatewayFrameAssertionMessage` | `GatewayFrameAssertionMessage.cs` | `internal` | message d'échec ; réutilise `AssertionMessage.Shorten`, `MaxLinesPerSection`, `MaxBodyLength` et `RequestExpectation`, sans les recopier |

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
`DisposeAsync`. Chaque méthode porte sa XML doc complète (paramètres, valeur rendue, quatre exceptions) ; la remarque
de la classe dit qu'une frame est une écriture, pas une lecture, que rien n'attend, et renvoie à `Gateway.FlushAsync`.

### M3-10B — frames retenues

| Méthodes | Candidate (« même nature ») | Retenue |
| --- | --- | --- |
| `ShouldHaveDispatched…` | `Direction == ToClient`, `Opcode == GatewayOpcode.Dispatch`, `EventName` égal à `eventName` en comparaison ordinale | candidate, et prédicat vrai ou absent |
| `ShouldHaveSent…` | `Direction == FromClient`, `Opcode == opcode` | candidate, et prédicat vrai ou absent |

`READY` et `RESUMED` sont des dispatchs comme les autres. Un rejeu, ou la frame d'une autre session, est une candidate
de plus : `…Once` échoue alors, et le message le dit (notes). Une frame du client sans opcode lisible et un close ne
sont candidates à rien : ils se lisent par LINQ (`f.CloseCode`).

Ordre des contrôles :

1. `frames`, puis `eventName`, non nuls (`ArgumentNullException`) ;
2. forme de `eventName` ou de `opcode` (tableau suivant), **avant** toute énumération : une suite paresseuse n'est pas
   consommée si l'appel est incorrect ;
3. énumération, **une fois**, dans l'ordre ; un élément `null` lève quand l'énumération l'atteint ;
4. prédicat : appelé sur les seules candidates, une fois chacune, dans l'ordre ; son exception est propagée telle
   quelle. Il doit tolérer un `Data` nul pour une frame du client (message sans `d`).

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

### M3-10B — message d'échec (`GatewayFrameAssertionMessage.Build`)

En anglais, lignes séparées par `\n`, nombres en culture invariante ; le texte exact n'est pas un contrat. `<Op>` est
un opcode écrit `Nom (n)` (`RequestGuildUsers (8)`), ou `opcode n` hors de l'énumération. `[ where …]` : le texte du
prédicat (`predicateExpression`, ou `<predicate>` si le compilateur ne l'a pas fourni), absent sans prédicat.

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
  - dispatch : `<EVENT>`, ` s=<Sequence>` s'il est connu, ` (replay)` si `IsReplay` ;
  - autre opcode : `<Op>` ;
  - close : `close <code>`, suivi du libellé s'il n'est pas vide, passé par `AssertionMessage.Shorten(CloseDescription)` :
    celui d'un close du client est un texte libre ;
  - ni opcode ni close : `unreadable message` ;
  - pour une candidate dont `Data` n'est pas nul : deux espaces, puis `AssertionMessage.Shorten(Data.GetRawText())`.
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

Notes, chacune sur sa ligne après une ligne vide, dans cet ordre :

| Note | Quand | Texte |
| --- | --- | --- |
| rejeu | `ShouldHaveDispatchedOnce` avec plus d'une retenue, dont une au moins a `IsReplay` | « A frame marked (replay) was sent again by a RESUME: filter with f => !f.IsReplay to count each event once. » |
| sessions | `ShouldHaveDispatchedOnce` avec plus d'une retenue, aucune en rejeu, sur plusieurs `ConnectionNumber` | « The matches were written to `<k>` connections: every session that receives an event gets its own frame; filter with f => f.SessionId == client.SessionId. » |
| aucune frame vers un client | `ShouldHaveDispatched` ou `…Once` sans retenue, quand la suite n'a aucune frame `ToClient` | « No frame was written to a client: a dispatch exists only for a connected session, and only for an event its intents allow. » |
| photographie | toute assertion positive sans retenue | « The assertion reads this snapshot only: await discord.Gateway.FlushAsync() before taking it, so that what the test caused has been dispatched and handled; a handler that really suspends needs the test's own signal. » |

Jamais de note « photographie » pour une assertion `ShouldNot…`.

### M3-10B — tests

`tests/Enx.NetCord.Testing.Tests/Assertions/RecordedGatewayFrameAssertionsTests.cs` et
`GatewayFrameAssertionMessageTests.cs`, avec un vrai `GatewayClient` connecté au fake. Sans `[Parity]`, comme
`RecordedRequestAssertionsTests` : la ligne `harness:gateway-frames` est prouvée par M3-10A.

- **Dispatchs** : les trois méthodes, avec et sans prédicat ; la valeur rendue est l'instance de `GatewayFrames`
  (`Assert.Same`), les listes dans l'ordre du journal ; `READY` ; un event filtré par les intents ⇒ `ShouldNot…`
  réussit ; un event émis par `Gateway.Dispatch` ; une tranche `Skip(before)` qui écarte les `GUILD_CREATE` initiaux.
- **Envois** : op 8 (`RequestGuildUsersAsync`, `Data.guild_id`), op 3 (`UpdatePresenceAsync`, `Data.status`), op 4 ;
  `ShouldHaveSentOnce(Identify)` et `ShouldNotHaveSent(Resume)` sur un client qui ne s'est pas reconnecté ; après
  `Disconnect(UnknownError)` (4000, session reprenable : NetCord n'envoie que `RESUME`) et `FlushAsync`,
  `ShouldHaveSentOnce(Resume)` réussit, `ShouldNotHaveSent(Resume)` échoue et `ShouldHaveSentOnce(Identify)` réussit
  encore ; deux `Identify` (`ShouldHaveSentOnce(Identify)` échoue) après `InvalidateSession()`, sans aucun `RESUME`, ou
  après un close qui termine la session (4009), où NetCord tente d'abord un `RESUME` que le fake refuse par un op 9
  ([`gateway.md`](gateway.md), « Commandes de test ») ; opcode hors de l'énumération accepté.
- **Barrière** : sans `FlushAsync`, l'assertion lit ce qui est écrit à cet instant et n'attend pas (un handler retenu
  par un signal du test : l'op 8 est absent, puis présent après le signal et la barrière).
- **Rejeu et sessions** : `…Once` échoue sur un dispatch rejoué, réussit avec `f => !f.IsReplay` ; deux clients ⇒
  `…Once` échoue, réussit avec le filtre par `SessionId`.
- **Mauvais usage** : une ligne par cas du tableau, pour les trois méthodes concernées ; suite paresseuse non énumérée
  quand le nom ou l'opcode est refusé ; récepteur ou `eventName` `null` ; élément `null` ; prédicat qui lève ⇒
  exception propagée ; prédicat jamais appelé sur une non-candidate.
- **Communs** : l'échec est une `FakeDiscordAssertionException` ; l'assertion vaut sur une liste prise avant
  `DisposeAsync`.
- **Message** : présence de la phrase, du texte du prédicat, des deux sections, des marques, de `(replay)`, d'un close
  et de son libellé, de `unreadable message` ; plafond (11 candidates ⇒ « … and 1 more ») ; les quatre notes et
  l'absence de la note « photographie » pour `ShouldNot…` ; le jeton du bot et celui d'une interaction n'y figurent pas.

Une fois livrées, cette section devient « Assertions sur les frames Gateway » (types, frames retenues, refus, message,
tests), le tableau « Types et fichiers » du haut reçoit les deux types, la phrase qui le suit ne dit plus qu'« aucun
membre public ne s'ajoute » à `DiscordRecording` (`GatewayFrames` s'y ajoute), l'en-tête du fichier passe de « À
implémenter » à « Livré », et ce qui concerne M3-10A n'y est plus qu'un renvoi à [`gateway.md`](gateway.md), « Journal
des frames ».

## À implémenter

- **Règles communes aux lots futurs** : nom en `Should…` ; une classe statique par type observé dans
  `Assertions/`, namespace racine ; vérification immédiate sur une photographie, sans attente ;
  valeur observée rendue, non nulle, pour enchaîner ; `FakeDiscordAssertionException` pour l'échec,
  `Argument*Exception` pour le mauvais usage ; message qui cite les observations utiles ;
  délégués, jamais d'arbres d'expression.
- **M6-01** : guide des recettes (composition avec xUnit, NUnit, MSTest, Shouldly,
  FluentAssertions).

## Tests

`tests/Enx.NetCord.Testing.Tests/Assertions/` : `RecordedRequestAssertionsTests` (les trois
méthodes sur les deux récepteurs, route inventoriée sans handler, prédicat qui lève, fake fermé et
liste détachée, suite paresseuse non énumérée quand le motif est refusé, élément `null`, retry après
429), `RoutePatternTests` (une ligne par cas du tableau des motifs, `instance_id` libre),
`AssertionMessageTests` (éléments et plafonds), `FakeDiscordAssertionExceptionTests` (interface
nommée `IAssertionException`), support dans `AssertionTestSupport`. Ces tests ne portent pas
`[Parity]` : ils ne prouvent aucun comportement de Discord. Les tests de `InteractionResult` sont
décrits dans la sous-section « Tests » des assertions sur `InteractionResult` et portent `[Parity("harness:interaction-assertions")]`.
