# Assertions — conception interne

> Domaine : `src/Enx.NetCord.Testing/Assertions/**` et l'accès de `Recording/DiscordRecording.cs`
> à la table de routes. Tenu par le `rest-implementer` ([règles](README.md)). Le « pourquoi » est
> dans l'[ADR 0012](../adr/0012-agnostic-assertions.md). Le journal que les assertions lisent :
> [`rest-pipeline.md`](rest-pipeline.md#journal-rest) ; la table de routes et la liste des
> paramètres Snowflake : [`rest-pipeline.md`](rest-pipeline.md#table-de-routes).
>
> Livré (M1-04B) : `FakeDiscordAssertionException` et les six méthodes de
> `RecordedRequestAssertions` (trois par récepteur). Les assertions sur `InteractionResult` et sur
> la Gateway sont à implémenter (M2-14, M3-10).

## Types et fichiers

| Type | Fichier (`Assertions/`) | Visibilité | Rôle |
| --- | --- | --- | --- |
| `FakeDiscordAssertionException` | `FakeDiscordAssertionException.cs` | public, `sealed` | échec d'assertion ; deux constructeurs publics |
| `IAssertionException` | `IAssertionException.cs` | `internal`, vide | indice reconnu par son **nom** par xUnit v3 ; le nom ne doit pas changer |
| `RecordedRequestAssertions` | `RecordedRequestAssertions.cs` | public, statique | les six méthodes `Should…` |
| `RoutePattern` | `RoutePattern.cs` | `internal` | motif analysé, résolu par la table, ses valeurs concrètes |
| `AssertionMessage`, `RequestExpectation` | `AssertionMessage.cs` | `internal` | message d'échec |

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

## À implémenter

- **M2-14** — assertions sur `InteractionResult` (« a répondu », modal, réponse refusée) ; un
  amendement de l'ADR 0012 d'abord. Celles dont l'échec demande le contexte de l'interaction ;
  l'échec « pas de réponse » cite `RejectedCallbacks` (par exemple `10062` après 3,2 s).
- **M3-10** — assertions Gateway sur le journal des frames et des dispatchs (dépend de M3-01B, voir
  [`gateway.md`](gateway.md)) ; un amendement d'abord.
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
`[Parity]` : ils ne prouvent aucun comportement de Discord.
