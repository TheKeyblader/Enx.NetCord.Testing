# 0012 — Assertions agnostiques sur le journal REST

- **Statut** : Acceptée
- **Date** : 2026-11-28
- **Auteur** : agent `architect`
- **Tâches liées** : M1-ADR-12, M1-04, M1-04B, M2-03, M2-T-01, M3-ADR-09, M6-01 ; à créer :
  M2-14, M3-10
- **Revue** : `reviewer`, APPROVE (2026-11-28) ; trois choix d'ergonomie confirmés par
  l'utilisateur le même jour ([Décisions de l'utilisateur](#décisions-de-lutilisateur))

> Les numéros 0009 à 0011 sont réservés par `M3-ADR-09`, `M5-ADR-10` et `M7-ADR-11`
> ([ADR 0004](0004-fake-discord-public-api.md), amendement 04B) : le saut de 0008 à 0012 est voulu.

## Contexte

L'[ADR 0002](0002-test-framework-agnostic.md) promet que les assertions de `src/` lèvent
`FakeDiscordAssertionException`, sans dire ce qu'est ce type ni quelles assertions existent.
L'[ADR 0004](0004-fake-discord-public-api.md) livre le journal (`discord.Recorded.Requests`) et
écarte les assertions. Vérifier « le bot a envoyé un message dans ce salon » demande aujourd'hui
un filtre LINQ sur la méthode, le template et un paramètre de route converti en chaîne. Trois
défauts : une faute de frappe dans le template ne lève rien, et un `Assert.DoesNotContain` passe
à tort ; en cas d'échec, le runner dit « la collection ne contient pas d'élément », pas ce que le
bot a appelé ; et le test dépend d'un framework pour une question propre à Discord.

Ce que fournit le code (`main` @ `59a1246`) : `DiscordRecording.Requests` rend une nouvelle liste
à chaque lecture, sur des enregistrements immuables partagés ; une tentative est journalisée
quelle que soit son issue ; les valeurs de jeton et les segments de jeton sont masqués ; la clé
`METHOD /template` est celle de la `RouteTable` de l'[ADR 0005](0005-rest-routing-and-pipeline.md).
Aucun seam NetCord n'est en jeu : les assertions lisent le journal du fake et ne prennent ni ne
rendent de type NetCord.

Côté runners, toute exception non gérée fait échouer le test. xUnit v3 distingue en plus la
cause : une exception qui implémente une interface nommée `IAssertionException`, dans
n'importe quel namespace, est rapportée comme un échec d'assertion, sans dépendance vers xUnit
([What's New in v3](https://xunit.net/docs/getting-started/v3/whats-new), consulté le
2026-11-28, non épinglé). NUnit classe une autre exception en « Error » : le test échoue dans les
deux cas. `shardix/packages/testing` n'a aucune assertion propre : il rend une réponse
inspectable et laisse le framework affirmer. Leçon retenue : rendre des valeurs, et ne
fournir une assertion que là où le fake explique mieux l'échec.

## Options

### Option A — Pas d'assertion : des filtres, et la bibliothèque du test

`discord.Recorded.RequestsTo(route)` rend une liste ; le test écrit `Assert.Single(…)`. Surface
minimale, mais le message d'échec reste celui d'une collection quelconque, et les ADR 0002 et
`architecture.md` annoncent des assertions.

### Option B — Chaîne fluide ou vérification à la Moq

`Should().HaveRequested(route).WithBody(…).Once()`, ou `Verify(r => …, Times.Once())`. Une chaîne
a besoin d'un terminal (un terminal oublié ne vérifie rien) ; chaque filtre devient un type ou
une méthode publics ; un arbre d'expression est compilé ou interprété à l'exécution, ce que
Native AOT ne garantit pas ; `Should()` existe déjà dans FluentAssertions, avec un autre sens.

### Option C — Méthodes d'extension `Should…` terminales, qui rendent ce qu'elles ont trouvé

`var post = discord.Recorded.ShouldHaveRequestedOnce($"POST /channels/{welcome.Id}/messages");`
Chaque appel vérifie tout de suite, lève en cas d'échec et rend les enregistrements trouvés. La
suite (corps, statut) s'affirme avec la bibliothèque du test.

## Décision

**Option C.** Le fake répond à la question qu'il est seul à bien poser (« cette opération a-t-elle
été tentée, combien de fois ? ») et explique l'échec avec le journal. Le reste revient au test,
sur les valeurs rendues.

### 1. `FakeDiscordAssertionException`

- Namespace racine `Enx.NetCord.Testing`. `sealed`, dérive de `Exception` : ni type d'un framework
  de test, ni `InvalidOperationException` (un `catch` du bot pourrait l'avaler). Immuable, sans
  propriété structurée.
- Deux constructeurs **publics**, `(string message)` et `(string message, Exception? innerException)` :
  un test ou une bibliothèque bâtie sur NetCord écrit ses propres assertions et échoue de la même
  façon. Pas de constructeur sans message ni de constructeur de sérialisation (obsolète depuis .NET 8).
- **Frontière.** Seules les méthodes `Should…` la lèvent, et seulement quand ce qui est observé
  diffère de ce qui est attendu. Un mauvais usage lève autre chose (§ 4). Le fake ne la rattrape
  jamais.
- **Indice pour xUnit v3.** Elle implémente une interface **interne**, vide, nommée
  `IAssertionException` : xUnit la reconnaît par son nom (la visibilité n'est pas filtrée), les
  autres runners l'ignorent. C'est un indice, pas un contrat : si un trimmer la retire ou si xUnit
  change sa détection, le test échoue quand même, avec la cause « exception ».

### 2. Forme des assertions

Une classe statique `RecordedRequestAssertions`, namespace racine. Trois méthodes, deux récepteurs.

| Méthode | Réussit si | Rend |
| --- | --- | --- |
| `ShouldHaveRequested` | au moins une tentative correspond | toutes les correspondances, dans l'ordre du journal (liste non vide) |
| `ShouldHaveRequestedOnce` | exactement une tentative correspond | cette tentative |
| `ShouldNotHaveRequested` | aucune tentative ne correspond | rien |

- **Récepteurs.** `DiscordRecording` (photographie du journal entier, prise une fois par appel) et
  `IEnumerable<RecordedRestRequest>` (une suite déjà prise, énumérée une fois : une tranche
  `Requests.Skip(before)`, ou en M2 `result.Requests`, sans nouvelle API).
- **Tentatives, pas succès.** Le journal compte les tentatives, erreurs comprises : un POST refusé
  par un 403 correspond, et un retry après un 429 fait **deux** tentatives, donc
  `ShouldHaveRequestedOnce` échoue. « Ce message existe-t-il ? » est une question d'état, posée par
  le vrai client.
- **Instantané, sans attente.** Aucune assertion n'attend ni ne réessaie ; si le bot travaille
  encore, le test franchit d'abord une barrière (`await` de l'appel, `WaitForAsync`, barrières
  Gateway).
- **Identité.** Les enregistrements rendus sont les instances du journal : l'égalité de référence
  situe une requête dans `Recorded.Requests`.
- **Comptage.** « Exactement une » a sa méthode, car c'est le cas courant et elle rend un
  enregistrement ; « exactement N » s'écrit sur la liste rendue. *Rejeté :* un paramètre `times`
  (exactement ou au moins ? il faudrait un type `Times` public). **Ordre :** pas d'assertion
  dédiée ; l'identité de référence suffit pour des appels séquentiels.
- **Prédicat.** Un `Func<RecordedRestRequest, bool>` facultatif couvre statut, query et corps sans
  paramètre par critère. Il n'est appelé que sur les tentatives du motif, une fois chacune, dans
  l'ordre ; son exception est propagée telle quelle (erreur du test). Son texte source est capté
  par `[CallerArgumentExpression]` et repris dans le message : ni réflexion ni arbre d'expression.

### 3. Motif de route

L'argument `route` est un **motif** : `METHOD`, une espace, un chemin dont chaque segment
paramétré est soit son nom entre accolades, soit une valeur concrète.

| Motif | Correspond à |
| --- | --- |
| `"POST /channels/{channel_id}/messages"` | tout POST de message, quel que soit le salon |
| `$"POST /channels/{welcome.Id}/messages"` | les POST de message dans ce salon |
| `$"DELETE /channels/{channel.Id}/messages/{{message_id}}"` | toute suppression de message dans ce salon |
| `"GET /users/@me"` | l'opération littérale, jamais `user_id = "@me"` |

- Un motif sans valeur concrète est exactement la clé `METHOD /template` de l'ADR 0005 : la même
  chaîne sert à `Rest.Intercept`, à la matrice de parité et à l'assertion.
- Le motif est résolu par la table de routes, avec la règle du routeur (le littéral prime sur le
  paramètre). Une tentative correspond si sa méthode et son template sont ceux de l'opération
  résolue et si chaque valeur concrète égale, en comparaison ordinale, la valeur **décodée** du
  paramètre. Le motif n'est pas décodé : on y écrit `👍`, pas `%F0%9F%91%8D`. Un `ulong`
  interpolé donne ses chiffres ASCII, quelle que soit la culture.
- L'opération doit être **inventoriée**, pas implémentée : affirmer qu'un bot a tenté, ou n'a pas
  tenté, une route sans handler est légitime. Une tentative sans template (chemin inconnu) et un
  405 restent hors des assertions et se lisent par LINQ.

Un motif que la table ne sait pas résoudre est une **erreur de programmation** :
`ArgumentException` (paramètre `route`), jamais un échec d'assertion ni un succès silencieux.
C'est ce qui empêche `ShouldNotHaveRequested` de réussir sur une faute de frappe **dans le
template**.

**Valeurs concrètes : ce qui est vérifié.** Quatre gardes de forme rejettent les erreurs
reconnaissables : un segment encodé (`%` suivi de deux chiffres hexadécimaux) ; pour un
paramètre que la spec épinglée type `SnowflakeType`, une valeur qui n'est pas l'écriture décimale
canonique d'un `ulong` (l'erreur la plus probable avec le seed : interpoler la poignée au lieu de
son `.Id`) ; pour un paramètre de jeton, toute valeur concrète (le journal le masque : on écrit le
nom entre accolades) ; la valeur littérale `[redacted]`. La liste des paramètres Snowflake est
**générée** avec l'inventaire, depuis la même spec ; *rejeté :* se fier au suffixe `_id`
(`instance_id` est une chaîne libre, `answer_id` un `int32`). Aucun garde ne peut savoir quel ID le
test **voulait** écrire : un ID bien formé mais faux ne correspond à aucune tentative, et
`ShouldNotHaveRequested` réussit. L'affirmer sur le template seul écarte ce risque.

*Rejeté :* la seule clé de template, avec les valeurs en prédicat (le cas courant « dans **ce**
salon » s'écrirait `r => r.RouteParameters["channel_id"] == id.ToString(CultureInfo.InvariantCulture)`) ;
des paramètres nommés (`channelId:`, `status:`, `body:`), un par critère et par famille de routes.

### 4. Erreurs et ordre des contrôles

| Situation | Exception |
| --- | --- |
| Ce qui est observé diffère de ce qui est attendu | `FakeDiscordAssertionException` |
| Récepteur ou `route` `null` | `ArgumentNullException` |
| Fake fermé (récepteur `DiscordRecording`) | `ObjectDisposedException` |
| Motif refusé, élément `null` dans la suite | `ArgumentException` |
| Le prédicat lève | son exception, non enveloppée |

Ordre, celui de `Rest.Intercept` : arguments nuls, fake fermé, motif, puis examen. Pour une suite,
le motif est validé **avant** toute énumération : une suite paresseuse n'est pas consommée si
l'appel est incorrect.

### 5. Message d'échec

En anglais. Première ligne : la phrase d'attente, avec le motif **tel qu'écrit** et le texte du
prédicat. Viennent ensuite les tentatives sur la **même opération** (avec leur corps de requête,
coupé), puis les autres ; chaque ligne porte rang, méthode, chemin du journal, statut et `code`
JSON de Discord s'il y en a un, et marque les correspondances. Plafonds fixes par section. Le
message reprend des corps tels qu'envoyés : comme le journal, ce n'est pas un export expurgé.
**Le texte exact n'est pas un contrat de compatibilité** : les tests vérifient la présence des
éléments, pas le message entier.

### 6. Périmètre

**Lot 1 (M1-04B)** : `FakeDiscordAssertionException` et les six méthodes. Rien d'autre. Chaque lot
suivant passe par un amendement avant d'être implémenté : **M2** (`InteractionResult` : surtout
les assertions dont l'échec demande le contexte de l'interaction, tâche `M2-14`), **M3** (journal
des frames et des dispatchs, tâche `M3-10`).

**Règles communes aux lots futurs.** Nom en `Should…` ; une classe statique par type observé dans
`Assertions/`, namespace racine ; vérification immédiate sur une photographie, sans attente ;
valeur observée rendue, non nulle ; `FakeDiscordAssertionException` pour l'échec et
`Argument*Exception` pour le mauvais usage ; message qui cite les observations utiles ; délégués,
jamais d'arbres d'expression.

*Rejeté pour le lot 1 :* des assertions de domaine sur le journal (`ShouldHaveSentMessage(channel,
"hello")` : une par ressource) ; des aides de lecture JSON sur `RequestBody` ; `ShouldEventuallyHaveRequested`
(du polling) ; une remise à zéro du journal (l'ADR 0004 l'exclut : une tranche de `Requests` la
remplace).

### 7. Composition, AOT et surface publique

Le fake ne dépend d'aucune bibliothèque d'assertions et n'en imite aucune : les noms sont propres
à Discord (`…Requested`), sans collision avec `ShouldBe` (Shouldly) ni `Should()` (FluentAssertions).
Tout est statique et pur : ni réflexion, ni `System.Linq.Expressions`, ni sérialiseur (le corps
s'affiche par `GetRawText()`). Surface publique ajoutée : deux types, six méthodes ; le motif, le
formateur et l'interface marqueur sont internes.

## API publique proposée

```csharp
namespace Enx.NetCord.Testing;

/// <summary>The exception thrown when an assertion of the fake fails.</summary>
public sealed class FakeDiscordAssertionException : Exception /* , internal IAssertionException */
{
    public FakeDiscordAssertionException(string message);
    public FakeDiscordAssertionException(string message, Exception? innerException);
}

/// <summary>Asserts on the REST attempts recorded by a fake.</summary>
public static class RecordedRequestAssertions
{
    /// <summary>Asserts that at least one recorded attempt matches the route pattern and the predicate.</summary>
    /// <returns>The matching attempts in recording order; never empty.</returns>
    public static IReadOnlyList<RecordedRestRequest> ShouldHaveRequested(this DiscordRecording recording,
        string route, Func<RecordedRestRequest, bool>? predicate = null,
        [CallerArgumentExpression(nameof(predicate))] string? predicateExpression = null);

    /// <summary>Asserts that exactly one recorded attempt matches the route pattern and the predicate.</summary>
    public static RecordedRestRequest ShouldHaveRequestedOnce(this DiscordRecording recording,
        string route, Func<RecordedRestRequest, bool>? predicate = null,
        [CallerArgumentExpression(nameof(predicate))] string? predicateExpression = null);

    /// <summary>Asserts that no recorded attempt matches the route pattern and the predicate.</summary>
    public static void ShouldNotHaveRequested(this DiscordRecording recording,
        string route, Func<RecordedRestRequest, bool>? predicate = null,
        [CallerArgumentExpression(nameof(predicate))] string? predicateExpression = null);

    // The same three methods on IEnumerable<RecordedRestRequest> (a slice of Recorded.Requests, enumerated once).
}
```

Exemple d'usage (pseudo-test) :

```csharp
await using var discord = FakeDiscord.Create();
var guild = discord.Seed.Guild("Test");
var welcome = guild.TextChannel("welcome");
using var rest = discord.CreateRestClient();

await new WelcomeService(rest).GreetAsync(welcome.Id, "bob");

var post = discord.Recorded.ShouldHaveRequestedOnce($"POST /channels/{welcome.Id}/messages");
Assert.Equal("Welcome bob!", post.RequestBody!.Value.GetProperty("content").GetString());
discord.Recorded.ShouldNotHaveRequested("DELETE /channels/{channel_id}/messages/{message_id}");

// A slice scopes the assertion; the predicate keeps accepted attempts only.
var sent = discord.Recorded.Requests.Skip(before).ShouldHaveRequested(
    "POST /channels/{channel_id}/messages", r => r.StatusCode == HttpStatusCode.OK);
```

## Conséquences

- Un test affirme une tentative REST en une ligne, avec l'ID du seed interpolé, et un échec
  montre ce que le bot a réellement appelé. Une route mal écrite est signalée au lieu de réussir
  en silence.
- Le coût : un motif à expliquer (accolades simples ou doublées selon que la chaîne est
  interpolée) et un message d'échec à maintenir. Un critère que le motif ne couvre pas reste du
  LINQ sur `Recorded.Requests`.
- Les assertions comptent des tentatives : « un message accepté » se dit par le prédicat ou par
  l'état. La protection contre les fautes de frappe est complète pour le template et **de forme
  seulement** pour les valeurs.
- Ni dépendance, ni réflexion, ni type NetCord dans les signatures. Une évolution de l'inventaire
  (`/parity/sync`) peut rendre un motif invalide : le test échoue par `ArgumentException`, le signal
  voulu.
- **Parité** : aucune ligne n'est promue, exclue ni modifiée ; les tests des assertions ne portent
  pas `[Parity]`.
- **Tâches** : M1-04B, M2-03 (`InteractionResult.Requests` rend les instances du
  journal), M2-T-01, M6-01 (recettes avec xUnit, NUnit, MSTest, Shouldly, FluentAssertions) ; à
  créer : `M2-14` (assertions sur `InteractionResult`, architect puis interactions-implementer),
  `M3-10` (assertions Gateway, architect puis gateway-implementer). Le détail de l'implémentation
  est dans [`docs/technical/assertions.md`](../technical/assertions.md).

## Décisions de l'utilisateur

Trois choix d'ergonomie, tranchés par l'utilisateur le 2026-11-28 :

1. **Le motif de route accepte des valeurs concrètes** (§ 3). Écartée : la clé de template seule.
2. **`ShouldHaveRequestedOnce`, sans paramètre de comptage** (§ 2).
3. **`FakeDiscordAssertionException` implémente l'interface interne `IAssertionException`** (§ 1).

Décidé par l'architecte à la revue : les paramètres Snowflake exigent un `ulong` canonique,
d'après une liste générée depuis la spec plutôt que d'après le suffixe `_id` (§ 3).

---

## Amendement 12B — Assertions sur `InteractionResult`

- **Statut** : Accepté ; point 6 (`ServiceExecutionResult`) remplacé par l'amendement 12C
- **Date** : 2026-12-11
- **Tâche** : M2-14 (lot M2 du § 6)

### Contexte

Le § 6 réserve au lot M2 les assertions sur `InteractionResult` ([ADR 0007](0007-interaction-model.md),
amendements 07B et 07C), livré depuis. Les tests écrivent `result.Response!.Content` : sans réponse,
ils échouent par une `NullReferenceException` qui ne dit ni qu'une tentative a été refusée (`10062`
après 3,2 s), ni que la réponse est encore différée, ni que le premier followup l'a complétée.

### Décision

Une classe statique `InteractionResultAssertions` (`Assertions/`, namespace racine), aux règles du § 6.

1. **Photographie seule.** L'assertion lit l'`InteractionResult` reçu, sans rien relire dans le fake ni
   attendre ; pour un travail que le handler n'attend pas, le test prend d'abord une photographie plus
   tardive (`WaitForAsync`, `GetResult`). *Rejeté :* un récepteur `discord.Interactions` ; une attente.
2. **Rendre, pas comparer.** Une assertion positive rend la valeur observée, non nulle : l'instance
   de la photographie. Le contenu s'affirme dessus avec la bibliothèque du test, qui montre mieux un
   écart de texte ; un prédicat facultatif sur `RestMessage` couvre le reste, éphémère compris.
   *Rejeté :* une surcharge `string content` (égalité ou inclusion ? puis une par critère, § 3) ; une
   méthode par type de callback (`ShouldHaveDeferred`…) : `Callback.Type` porte déjà l'énumération.
3. **Ce que chaque assertion affirme.**
   - `ShouldHaveResponded` : une réponse initiale **acceptée** (`Callback`), du type donné s'il y en a un.
     `ShouldNotHaveResponded` : **aucune tentative**, ni acceptée ni refusée (un bot qui répond trop
     tard n'est pas un bot silencieux).
   - `ShouldHaveRespondedWithMessage` : la réponse originale (`Response`) existe et n'est plus en
     attente (`LOADING`) : message d'un callback 4, d'un 5 complété, ou message du composant (6, 7).
   - Followups : le trio du § 2 (au moins un, exactement un, aucun) sur `Followups`. Le premier
     followup après un `defer` complète la réponse et n'en fait pas partie : l'échec le rappelle.
   - `ShouldHaveShownModal` : `Modal` présent, de ce `custom_id` s'il est donné (égalité ordinale).
     `ShouldHaveSuggestedChoices` : callback 8 accepté, avec **au moins un** choix.
   - `ShouldHaveRejectedCallback` : au moins un refus, de ce `code` JSON s'il est donné (`0` : sans
     code). `ShouldNotHaveRejectedCallback` : aucun ; en transport `Http`, le bot n'en est jamais informé.
4. **Erreurs.** `FakeDiscordAssertionException` pour l'écart, `ArgumentNullException` pour un récepteur
   nul ; le prédicat, appelé une fois par message lisible, propage son exception.
5. **Message d'échec** (§ 5). La phrase d'attente (ID de l'interaction, texte du prédicat), puis l'état
   de la photographie : réponse acceptée, refus, messages, modal, choix, requêtes rattachées.
6. **`ServiceExecutionResult`** ([ADR 0008](0008-services-harness.md)) : aucune assertion propre ; le
   test écrit `result.Interaction.Should…`, et affirme `Execution`, type de NetCord, avec sa bibliothèque.
   **Hors périmètre** : contenu d'un message ou d'un modal, ordre des messages, messages supprimés.

```csharp
namespace Enx.NetCord.Testing;
/// <summary>Asserts on the snapshot of an interaction; nothing is read again from the fake.</summary>
public static class InteractionResultAssertions
{
    /// <summary>Asserts that an initial response was accepted, of the given callback type if any.</summary>
    public static InteractionCallbackSnapshot ShouldHaveResponded(this InteractionResult result, InteractionCallbackType? type = null);
    /// <summary>Asserts that no initial response was attempted: none accepted, none refused.</summary>
    public static void ShouldNotHaveResponded(this InteractionResult result);
    /// <summary>Asserts that the original response exists, is no longer loading and satisfies the predicate.</summary>
    public static RestMessage ShouldHaveRespondedWithMessage(this InteractionResult result, Func<RestMessage, bool>? predicate = null,
        [CallerArgumentExpression(nameof(predicate))] string? predicateExpression = null);
    /// <summary>Asserts that at least one followup satisfies the predicate; returns the matches in creation order.</summary>
    public static IReadOnlyList<RestMessage> ShouldHaveFollowedUp(this InteractionResult result, Func<RestMessage, bool>? predicate = null,
        [CallerArgumentExpression(nameof(predicate))] string? predicateExpression = null);
    // With the same parameters: RestMessage ShouldHaveFollowedUpOnce(…) (exactly one) and void ShouldNotHaveFollowedUp(…) (none).
    /// <summary>Asserts that the initial response showed a modal, with the given custom ID if any.</summary>
    public static InteractionModal ShouldHaveShownModal(this InteractionResult result, string? customId = null);
    /// <summary>Asserts that the initial response suggested at least one autocomplete choice.</summary>
    public static IReadOnlyList<ApplicationCommandOptionChoice> ShouldHaveSuggestedChoices(this InteractionResult result);
    /// <summary>Asserts that at least one initial response attempt was refused, with the given Discord JSON error code if any.</summary>
    public static IReadOnlyList<RejectedInteractionCallback> ShouldHaveRejectedCallback(this InteractionResult result, int? errorCode = null);
    /// <summary>Asserts that no initial response attempt was refused.</summary>
    public static void ShouldNotHaveRejectedCallback(this InteractionResult result);
}

var result = await bot.ExecuteAsync(discord.Interactions.SlashCommand("ping", alice.Id, general.Id)); // pseudo-test
Assert.Equal("Pong!", result.Interaction.ShouldHaveRespondedWithMessage(m => m.Flags.HasFlag(MessageFlags.Ephemeral)).Content);
```

### Conséquences

- Un test lit une réponse sans `!`, et un échec dit ce que le bot a fait à la place. Le coût : dix méthodes
  publiques, aux types de NetCord que la photographie expose déjà, et un second message d'échec.
- **Parité** : une ligne `harness:interaction-assertions` (section « Harnais » d'`interactions.md`), dont
  les tests portent `[Parity]`, à la différence du lot 1. **Tâches** : `M2-14B` (`rest-implementer`), dont
  dépend M2-T-01 ; consignes dans [`docs/technical/assertions.md`](../technical/assertions.md).

---

## Amendement 12C — Assertions sur `ServiceExecutionResult`

- **Statut** : Accepté
- **Date** : 2026-12-20
- **Tâche** : M2-14D (UR-100, « ajouter », validé le 2026-12-19)

### Contexte

L'amendement 12B (point 6) laissait `ServiceExecutionResult.Execution` à la bibliothèque du test. Le sample
répète donc `Assert.IsNotAssignableFrom<IFailResult>(result.Execution)` : une ligne liée à xUnit, qui
suppose de savoir que le succès de NetCord est un type interne, et dont l'échec ne dit pas pourquoi NetCord
a refusé. UR-100 demande les assertions. Vérifié dans le harnais livré ([ADR 0008](0008-services-harness.md),
§ 4) : `Execution` n'est jamais un `IExceptionResult`, `ExecuteAsync` relance son exception.

### Décision

Cet amendement **remplace la première phrase du point 6 de l'amendement 12B** (`ServiceExecutionResult`) ;
sa phrase « Hors périmètre » et le reste de 12B sont inchangés. Une classe statique
`ServiceExecutionResultAssertions`, dans le package `Enx.NetCord.Testing.Services` (dossier `Assertions/`),
au namespace racine comme `discord.Services()` : le `using` du fake suffit. Règles du § 6.

1. **Succès : le verdict de NetCord.** `ShouldHaveSucceeded` réussit si `Execution` n'est pas un
   `IFailResult`, seul critère public. Elle ne dit rien de la réponse : un module qui se termine sans
   répondre a réussi, une réponse inline refusée en transport `Http` aussi. Elle **rend
   `result.Interaction`**, pour enchaîner sur les assertions de 12B. *Rejeté :* exiger aussi une réponse
   acceptée (deux questions en une : `ShouldHaveResponded` existe) ; rendre `Execution` (un succès opaque) ou
   le récepteur (`.Interaction` à récrire à chaque ligne).
2. **Échec : l'`IFailResult` rendu.** `ShouldHaveFailed()` réussit sur tout `IFailResult` ;
   `ShouldHaveFailed<TFailResult>()` si `Execution` est assignable à `TFailResult` (`NotFoundResult`,
   `PreconditionFailResult`, l'échec d'un type reader…). Les deux rendent l'instance d'`Execution`, typée :
   `Message` et les membres propres s'affirment dessus. *Rejeté :* un prédicat (une seule valeur, déjà
   rendue : rien à filtrer, à la différence des followups de 12B) ; une surcharge `string message` (12B,
   point 2).
3. **Pas d'assertion d'exception.** L'exception d'un module ou d'une précondition sort d'`ExecuteAsync` et
   s'affirme avec la bibliothèque du test (`Assert.ThrowsAsync`) ; `ShouldHaveFailed<TFailResult>` sur un
   `IExceptionResult` ne peut donc pas réussir, et son échec le rappelle. L'exception d'un type reader, que
   NetCord range dans un `IFailResult`, est un échec rendu ; quand une assertion échoue sur un tel résultat,
   elle en devient l'`InnerException`.
4. **Erreurs.** `FakeDiscordAssertionException` (constructeurs publics du § 1) pour l'écart,
   `ArgumentNullException` pour un récepteur nul. Rien n'est relu dans le fake ni dans le harnais, rien
   n'attend.
5. **Message d'échec** (§ 5). La phrase d'attente avec l'ID de l'interaction, puis le résultat de NetCord
   (type, `Message`, exception portée) et une ligne sur l'interaction (réponse initiale, refus). L'état
   complet reste celui des assertions de 12B : son formateur est interne au cœur, et le harnais n'en utilise
   que l'API publique (ADR 0008, § 1). *Rejeté :* un `InternalsVisibleTo` ; recopier le bloc d'état.

```csharp
namespace Enx.NetCord.Testing;
/// <summary>Asserts on NetCord's verdict for an interaction run by the services harness.</summary>
public static class ServiceExecutionResultAssertions
{
    /// <summary>Asserts that NetCord reported no failure; says nothing about what the bot sent.</summary>
    /// <returns>The snapshot of the interaction, to go on with its assertions.</returns>
    public static InteractionResult ShouldHaveSucceeded(this ServiceExecutionResult result);
    /// <summary>Asserts that NetCord reported a failure, of any type.</summary>
    /// <returns>The failure held by the result.</returns>
    public static IFailResult ShouldHaveFailed(this ServiceExecutionResult result);
    /// <summary>Asserts that NetCord reported a failure assignable to <typeparamref name="TFailResult"/>.</summary>
    /// <returns>The failure held by the result, typed.</returns>
    public static TFailResult ShouldHaveFailed<TFailResult>(this ServiceExecutionResult result) where TFailResult : IFailResult;
}

var result = await bot.ExecuteAsync(discord.Interactions.SlashCommand("ping", alice.Id, general.Id)); // pseudo-test
Assert.Equal("Pong!", result.ShouldHaveSucceeded().ShouldHaveRespondedWithMessage().Content);

var refused = await bot.ExecuteAsync(discord.Interactions.SlashCommand("purge", alice.Id, general.Id));
Assert.Equal("Admins only.", refused.ShouldHaveFailed<PreconditionFailResult>().Message);
refused.Interaction.ShouldNotHaveResponded();
```

### Conséquences

- Un test du harnais affirme le succès sans bibliothèque de test ni connaissance du type interne de NetCord,
  et un échec cite la raison de NetCord. Le coût : trois méthodes publiques, aux types de NetCord que
  `Execution` expose déjà, et un troisième message d'échec. Aucune dépendance ajoutée au package Services.
- **Parité** : aucune ligne nouvelle ; une note sur `services:execution-result` (`interactions.md`), dont
  les tests portent `[Parity]`.
- **Tâches** : `M2-14E` (`interactions-implementer`, qui détient le package Services), puis `M2-T-01C`
  (sample) ; consignes dans [`docs/technical/services.md`](../technical/services.md).

---

## Amendement 12D — Journal des frames Gateway et ses assertions

- **Statut** : Proposé
- **Date** : 2026-12-23
- **Tâche** : M3-10 (lot M3 du § 6 ; implémentation : M3-10A, M3-10B)

### Contexte

Le § 6 réserve au lot M3 le journal des frames, que l'[ADR 0009](0009-gateway-fake.md) (§ 10) a livré en interne en
renvoyant ici son exposition. Un test ne peut affirmer ni « le bot a demandé les membres de cette guilde » ni « aucun
`GUILD_MEMBER_ADD` n'est parti » sans handler de son cru. Le journal garde en clair le jeton d'une interaction et ceux
qu'un test écrit dans `Gateway.Dispatch`. Seam : `NetCord.Gateway.GatewayOpcode`, public (`1.0.0-beta.30`, `bb5f4e1`).

### Décision

1. **`discord.Recorded.GatewayFrames`**, au contrat de `Requests` (ADR 0004) : liste neuve à chaque lecture,
   enregistrements immuables et partagés (l'égalité de référence situe une frame), jamais remise à zéro. Les deux sens
   y sont mêlés, closes compris, dans l'ordre où le fake les a traités. *Rejeté :* les dispatchs seuls (rien de ce que
   le bot envoie) ; deux listes typées (l'ordre entre les deux sens et les closes seraient perdus).
2. **`RecordedGatewayFrame`**, huit membres. **Attribution** : `SessionId` est celui de `GatewayClient.SessionId` (un
   shard : `sharded[1].SessionId`), nul tant qu'aucune session n'est liée ; `ConnectionNumber` situe le reste, et une
   reconnexion en prend un nouveau. *Rejeté :* `Shard` (se déduit de la session), `s`, le libellé d'un close,
   l'enveloppe entière, une référence au client.
3. **Des frames écrites, pas des events reçus.** Une frame vers le client entre au journal quand le fake l'écrit, lue ou
   non. Un dispatch rejoué par `RESUME` est une seconde frame, marquée `IsReplay` ; un event remis à deux sessions fait
   deux frames. Le journal REST compte de même des tentatives (§ 2).
4. **Jetons.** Dans cette projection, la valeur de toute propriété `token`, à toute profondeur et dans les deux sens,
   vaut `"[redacted]"` : jeton du bot, d'une interaction, jeton vocal d'un `Dispatch`. Même intention que le journal
   REST, qui masque les jetons de chemin et de query mais garde ses corps (ADR 0004, ADR 0007 § 2), étendue ici au
   corps, parce que le jeton d'une frame est dans `d`. Le reste est gardé tel qu'envoyé ; le client reçoit la frame
   intacte. *Rejeté :* en clair (`InteractionResult` retire ce jeton) ; le seul `d.token` d'`INTERACTION_CREATE`.
5. **Assertions** : `RecordedGatewayFrameAssertions`, aux règles du § 6, deux fois le trio du § 2 sur une suite de
   frames. `ShouldHaveDispatched…(eventName)` retient les dispatchs (op 0 vers le client) de ce `t`, comparé en ordinal ;
   `ShouldHaveSent…(opcode)` les frames du client de cet opcode ; prédicat facultatif du § 2. *Rejeté :* un récepteur
   `DiscordRecording` (douze méthodes, noms à préfixer) ; `ShouldHaveReceived` (affirmerait une lecture que le journal ne
   voit pas) ; une assertion par event ; « ne s'est pas reconnecté », qui s'écrit avec `Identify` et `Resume`.
6. **Mauvais usage** (§ 4) : `ArgumentException` pour un nom d'event mal formé (`MessageCreate`) et pour un opcode que
   seul Discord envoie (`Reconnect`…), sans quoi `ShouldNot…` réussirait à tort ; un nom bien formé mais faux passe (§ 3).
7. **Barrière.** Aucune assertion n'attend (§ 2) : le test franchit d'abord `await discord.Gateway.FlushAsync(ct)` (ou
   `WaitForReadyAsync`, `DispatchAsync`). Sans client connecté, aucune frame ; le message d'échec (§ 5) le rappelle.

```csharp
public IReadOnlyList<RecordedGatewayFrame> GatewayFrames { get; }   // on DiscordRecording: detached snapshot, both directions, in order
public enum GatewayFrameDirection { FromClient, ToClient }
/// <summary>One Gateway frame, a message or a close. The value of every token property is masked; the rest of the payload is kept as sent.</summary>
public sealed class RecordedGatewayFrame
{
    public GatewayFrameDirection Direction { get; }
    public GatewayOpcode? Opcode { get; }      // null for a close, or a client message the fake cannot read
    public string? EventName { get; }          // t, for a dispatch
    public JsonElement? Data { get; }          // d, detached; every "token" property masked
    public bool IsReplay { get; }              // a retained dispatch sent again by a RESUME
    public int? CloseCode { get; }
    public int ConnectionNumber { get; }       // creation order in the fake, from 1
    public string? SessionId { get; }          // the session bound when the frame was written
}
/// <summary>Asserts on recorded Gateway frames; await Gateway.FlushAsync first, nothing waits here.</summary>
public static class RecordedGatewayFrameAssertions
{
    /// <summary>Asserts that at least one dispatch of this event, satisfying the predicate, was written to a client.</summary>
    public static IReadOnlyList<RecordedGatewayFrame> ShouldHaveDispatched(this IEnumerable<RecordedGatewayFrame> frames, string eventName,
        Func<RecordedGatewayFrame, bool>? predicate = null, [CallerArgumentExpression(nameof(predicate))] string? predicateExpression = null);
    // Same parameters: RecordedGatewayFrame ShouldHaveDispatchedOnce(…) (exactly one) and void ShouldNotHaveDispatched(…) (none).
    // The same trio for what a client sent, with GatewayOpcode opcode instead of eventName: ShouldHaveSent, ShouldHaveSentOnce, ShouldNotHaveSent.
}

guild.Member("bob");                                  // pseudo-test: the bot requests the members when someone joins
await discord.Gateway.FlushAsync(ct);
var frames = discord.Recorded.GatewayFrames;
frames.ShouldHaveDispatchedOnce("GUILD_MEMBER_ADD");
var request = frames.ShouldHaveSentOnce(GatewayOpcode.RequestGuildUsers);
Assert.Equal(guild.Id.ToString(), request.Data!.Value.GetProperty("guild_id").GetString());
frames.ShouldNotHaveSent(GatewayOpcode.Resume);       // it never resumed a session
```

### Conséquences

- Coût : trois types et six méthodes publics, un type NetCord dans les signatures, un `d` à lire en JSON, des assertions
  qui comptent des frames (rejeu, deux clients : `IsReplay`, `SessionId`). Le journal interne (ADR 0009, § 10) ne change pas.
- **Parité** : une ligne `harness:gateway-frames` (`gateway.md`). **Tâches** : `M3-10A` (`gateway-implementer`), puis
  `M3-10B` (`rest-implementer`, qui détient `Assertions/`) ; consignes : [`assertions.md`](../technical/assertions.md).
  Points : UR-157, UR-158. `ShouldHaveSentMessage` (M3-ADR-12D de la roadmap) reste une tâche séparée.

---

## Amendement 12E — Messages d'un salon : lecture, attente et assertions

- **Statut** : Proposé
- **Date** : 2026-12-30
- **Tâche** : M5-ERGO-01 et M3-ADR-12D de la roadmap (implémentation : M5-ERGO-01P, 01A, 01B)

### Contexte

Une commande texte n'a pas d'`InteractionResult` : `samples/SampleBot.Tests` (`HostTests`, `TextCommandTests`, M3-T-02) lit la
réponse du bot dans le JSON brut de `Recorded`, jusqu'au message cité. Sur un host réel, rien ne dit non plus quand un handler
qui se suspend a répondu : `FlushAsync` ne l'attend pas, et `WaitForCommandAsync` n'existe que dans le harnais
`discord.Services()`, qui tient la tâche du module. Seam : `NetCord.Rest.RestMessage`, constructeur public (`1.0.0-beta.30`, `92e737c`).

### Décision

1. **L'état, pas le journal.** `discord.Messages.In(channelId)` rend une photographie détachée, `ChannelMessages` : ce qu'un
   utilisateur verrait dans le salon. Un message modifié y a son contenu courant, un message supprimé n'y est plus ; la
   tentative reste au journal (§ 2). *Rejeté :* typer le journal (le corps de NetCord ne se relit pas en un type, la réponse d'un
   webhook sans `wait` n'a pas de message) ; lire par `CreateRestClient()` (journal chargé, permissions et intents du bot).
2. **`RestMessage`**, construit comme ceux d'`InteractionResult` (ADR 0007, § 4) : message cité (`ReferencedMessage`), embeds,
   pièces jointes, composants et `WebhookId` s'y lisent. Lecture d'observateur : contenu entier quels que soient les intents,
   aucune permission, ni requête au journal ni dispatch. *Rejeté :* un type de message propre au cœur (miroir de NetCord).
3. **`All` et `Sent`.** `All` : tous les messages du salon, de tous, messages système compris, du plus ancien au plus récent.
   `Sent` : ceux que le bot a **écrits**, mêmes instances : l'auteur est le bot ou un webhook de son application, le type 0,
   19, 20 ou 23 (ni avis d'épinglage ni autre message système). Tout salon qui porte des messages convient : texte, annonces,
   vocal, fil (un post de forum est son fil), DM, group DM. Un éphémère n'est dans aucun salon : il reste à `InteractionResult`.
4. **Assertions** : `ChannelMessagesAssertions`, aux règles du § 6 : le trio du § 2 sur `Sent`, prédicat facultatif sur
   `RestMessage` (12B, point 2). *Rejeté :* un récepteur `discord.Messages` (12B, point 1) ; des paramètres `content`, `replyTo`
   (§ 3) ; `ShouldHaveEdited`, `ShouldHaveDeleted` (des tentatives : `ShouldHaveRequested`) ; des assertions sur `All` (LINQ).
5. **Attente** : `discord.Messages.WaitForAsync(channelId, condition, ct)`, calquée sur celle des interactions (ADR 0007,
   amendement 07C) : condition réévaluée sur une photographie neuve après chaque changement commis dans l'état, signal armé
   avant la lecture, ni minuteur ni sondage, bornée par le jeton du test et la fermeture du fake. Ce n'est pas le chemin
   courant : pour un handler qui n'attend que le fake, `FlushAsync` puis l'assertion échouent tout de suite, une attente au
   délai du test. *Rejeté :* une attente dans les assertions (§ 2) ; `WaitForSentAsync(predicate)` (ni absence, ni nombre).
6. **Mauvais usage** : `InvalidOperationException` pour un salon inconnu ou supprimé, pendant une attente aussi, et pour un
   salon qui ne porte pas de messages (catégorie, forum, media), sans quoi `ShouldNotHaveSent` réussirait sur l'ID d'un forum.
7. **Message d'échec** (§ 5) : la phrase, les messages du bot, les autres messages du salon, puis les requêtes REST refusées du
   journal. L'annulation de `WaitForAsync` porte le même état. L'exception d'un handler de message n'est pas relancée (UR-156).

```csharp
public FakeDiscordMessages Messages { get; }           // on FakeDiscord
public sealed class FakeDiscordMessages                // reads the messages of a channel, as a user would see them
{
    public ChannelMessages In(ulong channelId);        // a detached snapshot
    /// <summary>Completes when the condition holds; it is reevaluated after each committed change. Pass the test's token.</summary>
    public Task<ChannelMessages> WaitForAsync(ulong channelId, Func<ChannelMessages, bool> condition, CancellationToken cancellationToken = default);
}
public sealed class ChannelMessages                    // the messages a channel held at one instant
{
    public ulong ChannelId { get; }
    public IReadOnlyList<RestMessage> All { get; }     // everyone's, system messages included, oldest first
    public IReadOnlyList<RestMessage> Sent { get; }    // those the bot wrote, itself or through a webhook of its application
}
public static class ChannelMessagesAssertions          // asserts on what the bot wrote in a channel; nothing waits here
{
    /// <summary>Asserts that at least one message the bot wrote satisfies the predicate; returns the matches, oldest first.</summary>
    public static IReadOnlyList<RestMessage> ShouldHaveSent(this ChannelMessages messages, Func<RestMessage, bool>? predicate = null,
        [CallerArgumentExpression(nameof(predicate))] string? predicateExpression = null);
    // Same parameters: RestMessage ShouldHaveSentOnce(…) (exactly one) and void ShouldNotHaveSent(…) (none).
}

var command = bot.General.Message("!roll", bot.Alice);   // pseudo-test: HostTests
await bot.Discord.Gateway.FlushAsync(ct);
bot.Discord.Recorded.ShouldHaveRequestedOnce($"POST /channels/{bot.General.Id}/messages", request =>   // before: raw JSON
    request.RequestBody?.GetProperty("content").GetString() == "You rolled 4 (d6).");
var reply = bot.Discord.Messages.In(bot.General.Id).ShouldHaveSentOnce();                              // after: what Alice sees
Assert.Equal("You rolled 4 (d6).", reply.Content);
Assert.Equal(command, reply.ReferencedMessage?.Id);
// A handler that really suspends (a database, an HTTP call): wait on the state, then assert on the snapshot returned.
var messages = await discord.Messages.WaitForAsync(general.Id, c => c.Sent.Count == 2, ct);
messages.ShouldHaveSentOnce(m => m.Embeds.Count == 1 && m.Attachments.Any(a => a.FileName == "report.csv"));
```

### Conséquences

- Coût : trois types, une propriété et cinq méthodes publics, un message d'échec et un signal d'état de plus. `Sent` suit
  l'auteur : un message du bot posé par le seed en fait partie, un message envoyé puis supprimé n'y est plus.
- **Parité** : une ligne `harness:channel-messages` (`interactions.md`, « Harnais »), dont les tests portent `[Parity]`.
- **Tâches** : `M5-ERGO-01P` (`interactions-implementer`), puis `M5-ERGO-01A` et `01B` (`rest-implementer`), `M5-ERGO-01C`
  (`test-engineer`, samples), `M5-ERGO-01D` (`docs-writer`) ; consignes : [`assertions.md`](../technical/assertions.md).
