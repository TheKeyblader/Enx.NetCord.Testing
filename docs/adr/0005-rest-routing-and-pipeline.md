# 0005 — Table de routes, pipeline REST et interception

- **Statut** : Acceptée
- **Date** : 2026-11-26
- **Auteur** : agent `architect`
- **Tâches liées** : M1-ADR-03, M1-ADR-04, M1-ADR-05, M1-ADR-06, M1-03, M1-04, M1-REST-01 à M1-REST-09, M6-02 ;
  amendement 05C : M1-ADR-05C, M1-03C, PAR-ERR-03B à PAR-ERR-03E

## Contexte

`GET /channels/123` peut échouer parce que le salon n'existe pas, parce que le bot n'y a pas
accès, ou parce que le fake ne sait pas traiter la route. Le test doit pouvoir distinguer ces
cas sans remplacer le `RestClient` du bot. Un défaut injecté ne doit pas créer de message
« fantôme » dans [l'état partagé](0003-state-model-and-concurrency.md).

Références vérifiées :

- NetCord `1.0.0-beta.30` @ `bb5f4e13`, `NetCord/Rest/{RestClientConfiguration,IRestRequestHandler}.cs` :
  `public IRestRequestHandler? RequestHandler { get; init; }` dans `NetCord.Rest.RestClientConfiguration`.
  `NetCord.Rest.IRestRequestHandler : IDisposable` expose `void AddDefaultHeader(string name, IEnumerable<string> values)`
  et `Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken = default)`.
  `RestClient.cs:33–64,106–153` construit l'URI **absolue** `https://{Hostname}/api/v{N}{route}{query}` ;
  `User-Agent` et `Authorization` passent par `AddDefaultHeader`, pas nécessairement par `request.Headers`.
- `RestClient.cs:185–292,360–424` : NetCord lit les en-têtes de bucket, détecte un 429 via
  **la présence de `X-RateLimit-Scope`**, et lit les autres erreurs JSON si le type de média
  est `application/json`. `RestException.Error` expose alors `RestError` (`code` entier,
  `message`, `errors` facultatif ; `NetCord/Rest/{RestException,RestError}.cs`).
- Discord v10 : `discord-api-spec` @ `65423001`, `specs/openapi.json` (`paths`, `security`
  par opération, `ErrorResponse`, `RatelimitedResponse`, `components.headers`) ; `discord-api-docs`
  @ `62ab2d50`, `developers/reference.mdx` (authentification, exemples d'erreurs),
  `developers/topics/{opcodes-and-status-codes,rate-limits}.mdx`. La spec nomme les opérations ;
  les exemples Discord précisent le format sur le fil, même si NetCord tolère une autre forme.

## Options

### A — Table limitée aux handlers écrits

Une ligne `Map("GET", "/users/{user_id}", …)` par handler, sans autre inventaire.
Peu de code, mais si `/users/@me` n'est pas encore implémentée, `@me` peut tomber dans le
handler d'ID. Une méthode manquante dans le fake est indiscernable d'une méthode interdite.

### B — Routeur OpenAPI dynamique et middleware HTTP public

Charger la spec au démarrage ; permettre au test de remplacer librement la réponse ou
d'appeler le handler suivant. Flexible, mais la spec ne sait ni créer un message ni produire
son `StateChange`. Le bot pourrait recevoir un succès sans commit, ou deux commits pour
un seul POST. Le coût du parseur et l'API de middleware seraient à maintenir même en AOT.

### C — Inventaire statique, handlers explicites, effets de test bornés

Séparer « Discord connaît cette opération » de « le fake l'implémente ». Utiliser la même
clé pour le routage, la matrice et l'interception ; n'exposer ni le routeur ni le transport.
C'est l'option retenue.

## Décision

### Table et résolution

`RouteTable` est interne et immuable. M1-03 embarque un petit inventaire C# **dérivé hors ligne**
des opérations de la spec épinglée : méthode, template exact, `operationId`, alternatives
d'authentification. Les handlers, enregistrés explicitement par clé, reçoivent les paramètres
nommés (ex. `channel_id`) ; l'absence de handler est un état normal. Ni téléchargement,
ni lecture de Markdown/OpenAPI au runtime, ni découverte de handlers par réflexion.
Les routes NetCord hors spec ont une liste supplémentaire explicite : template nommé, source
NetCord et justification dans [la matrice REST](../parity/rest.md). Pas de joker `{}` au runtime.
Lors du `/parity/sync`, régénérer et comparer le jeu `(méthode, template, operationId, sécurité)` ;
contrôler séparément les exceptions hors spec et leurs clés de matrice. Un binding sans entrée,
un doublon ou une ambiguïté fait échouer le contrôle de la table, pas le premier appel du bot.

1. Sur l'URI de l'hôte sentinelle, isoler le chemin échappé, vérifier puis retirer **un seul**
   préfixe `/api/v{N}` (v10 pour M1). Séparer la query avant tout décodage ; conserver
   les valeurs répétées. Découper sur les `/` réels **puis** décoder chaque segment une fois :
   `%40me` = `@me`, `%2F` reste une donnée d'un seul paramètre et `%2540me` ne devient pas
   `@me`. Pas de normalisation de casse ni de suppression de segments vides. Un autre hôte
   est une erreur de configuration locale ; jamais de repli sur un `HttpClient` réseau.
2. Chercher les templates qui correspondent **au chemin entier** : littéral ordinal exact ou
   `{paramètre}` pour un segment non vide. À la première position qui les distingue, le littéral
   l'emporte. À spécificité égale, deux formes qui se recouvrent mais ne diffèrent que par
   le nom des paramètres sont interdites. Aucun départage par ordre d'inscription.
3. Sur le template gagnant seulement, chercher la méthode. Pas de repli sur `{user_id}` si
   `/users/@me` gagne ; pas de GET implicite pour HEAD. Chemin connu mais méthode absente de
   l'inventaire : **405**, `code: 0`, dans les deux modes (`Allow` liste les méthodes
   inventoriées du chemin). Aucun chemin correspondant ou
   opération inventoriée sans handler : **non implémentée**. Une valeur d'ID invalide est
   une question de validation de l'opération, pas une raison d'essayer une autre route.

### Pipeline d'une tentative de transport

1. **Authentification.** Fusionner les valeurs par défaut propres au handler de **ce client**
   avec celles de la requête (ces dernières priment, noms insensibles à la casse). Copier
   les valeurs de `AddDefaultHeader` ; libérer un client ne détruit ni les autres ni l'état.
   Identifier l'appelant (`Bot`, `Bearer`, absent ou invalide). Ne pas exiger globalement un
   header : c'est la politique de l'opération résolue qui décide si l'anonyme est autorisé.
2. **Résolution**, puis application des alternatives d'auth de l'entrée, avant validation ou
   interception. Route protégée, token absent/inconnu : `401`, code `0`. N'accepter qu'une
   identité connue du fake, et seulement pour le schéma permis ; le préfixe `Bearer` ne
   transforme pas le token du bot en jeton OAuth2. M1 fournit l'identité Bot ; une identité
   Bearer et ses scopes doivent être explicitement modélisés avant d'accorder l'accès.
   Le callback d'interaction accepte l'absence de header (`{}` dans `security`) : le token
   **de chemin** relève des règles du handler. Une permission métier manquante n'est pas un 401.
   L'absence de chemin ou de méthode se traite à la résolution, sans inventer de politique
   pour l'opération manquante. Pour une opération inventoriée, appliquer sa politique d'auth
   même si le handler manque ; une fois l'appel autorisé, traiter l'absence de handler.
3. **Validation structurelle** de la requête résolue et implémentée : paramètres, query,
   type de contenu attendu par l'opération, JSON ou multipart (`payload_json`, `files[n]`).
   Lire les flux une seule fois, hors verrou. Appliquer les contraintes de l'opération ;
   produire les détails de champ quand Discord le fait, pas une exception STJ exposée au bot.
4. **Interception**, puis **handler** si l'effet ne termine pas la tentative. Le handler demande
   à `FakeDiscordState` une seule opération cohérente. Sous son verrou : résolution des
   références et contrôles dépendant de l'état (existence, accès, permissions, limites),
   lecture détachée ou commit et mise en file des faits métier, selon l'ADR 0003. Une
   validation préliminaire hors verrou ne dispense jamais de ces contrôles. L'état renvoie
   une valeur ou un échec métier ; il ne construit ni réponse HTTP ni dispatch Gateway.
5. **Sérialisation**, hors verrou : statut de succès de l'opération (pas de `201` universel
   pour POST), JSON Discord ou aucun corps pour `204`. Pour un échec, appliquer le catalogue
   ci-dessous. L'[ADR 0006](0006-wire-serialization.md) fixe les DTO, lecteurs et contextes source-generated.
6. **En-têtes de rate limit**, puis **enregistrement** avant retour ou propagation. Une issue
   HTTP anticipée saute au point 5, sans exécuter les étapes suivantes du métier. Une faute
   locale (dont le mode Strict) ou une annulation saute au journal, **sans réponse HTTP fictive**.
   Pas d'attente, de sérialisation ni de journalisation sous le verrou de l'état. Vérifier
   l'annulation avant commit ; une annulation après commit ne l'annule pas.

> **[Amendement 05C](#amendement-05c--résolution-avant-validation-validation-en-deux-phases)
> (proposé, 2026-12-03, d'après UR-004).** Une étape **2 bis** s'insère : une route sous
> `/channels/{channel_id}` ou `/guilds/{guild_id}` résout ce salon ou cette guilde, accès compris
> (`10003`, `10004`, `50001`), **avant** l'étape 3. L'étape 3 devient la phase 1 de la validation
> et connaît la nature du salon résolu ; les refus qui lisent l'état forment la phase 2, dans
> l'opération d'état de l'étape 4, qui résout de nouveau sous son verrou.

**Contrat producteur de `Recorded` (M1-04).** Une entrée terminale détachée **par `SendAsync`**,
retries compris : méthode, chemin expurgé, template résolu et paramètres si connus, query, corps de requête
lu, issue (réponse / non implémentée / faute / annulation), indication d'effet appliqué,
statut, en-têtes et corps de réponse s'il y en a. Distinguer « non lu » de « vide » ; ne
pas consommer un flux uniquement pour journaliser un rejet d'auth. Le 404 Lenient garde le
marqueur non implémenté. Ni `HttpContent`, ni `JsonElement` lié à un document libéré, ni
référence à l'état. Masquer `Authorization` et les tokens de chemin/query dans le journal
et les exceptions ; si le chemin est inconnu, ne pas supposer ses segments publiables.
L'[ADR 0004](0004-fake-discord-public-api.md) fixe la projection publique et son ordre,
pas l'ordre de commit. Le marqueur d'issue, la présence d'une interception et les en-têtes
de réponse restent des informations internes ; le contrat producteur n'ajoute pas de membres
à `RecordedRestRequest`.

### `DiscordError` et mode des routes non implémentées

`DiscordError` est un catalogue **interne** de fabriques, pas une hiérarchie d'exceptions.
Chaque résultat fixe le statut HTTP et le corps à sérialiser en `application/json`. Exemples :

| Cause | HTTP | Corps JSON |
| --- | --- | --- |
| Route non implémentée, mode Lenient | 404 | `{"message":"404: Not Found","code":0}` |
| Méthode absente sur un chemin connu (`Allow` provient des méthodes inventoriées pour ce chemin) | 405 | `{"message":"405: Method Not Allowed","code":0}` |
| Auth requise non satisfaite | 401 | `{"message":"401: Unauthorized","code":0}` |
| `UnknownChannel()` / `UnknownMessage()` | 404 | `{"message":"Unknown Channel","code":10003}` / `{"message":"Unknown Message","code":10008}` |
| Permission manquante | 403 | `{"message":"Missing Permissions","code":50013}` |
| JSON syntaxiquement invalide | 400 | `{"message":"The request body contains invalid JSON.","code":50109}` |
| Champ invalide dans un JSON lisible | 400 | `{"message":"Invalid Form Body","code":50035,"errors":{"content":{"_errors":[{"code":"BASE_TYPE_MAX_LENGTH","message":"Must be 2000 or fewer in length."}]}}}` |

Construire `errors` à partir des chemins de validation : objets par nom de propriété ou indice
décimal (`"0"`), liste `_errors` de couples code **texte** / message à la feuille, éventuellement
à la racine. Pas d'`errors: null` pour une erreur simple. Les exemples Discord priment sur la
référence à `Error` (code entier) de `InnerErrors.items` dans la spec épinglée. Un handler ne
compose pas du JSON à la main. Ajouter la fabrique, sa ligne dans [errors.md](../parity/errors.md)
si absente et le test correspondant ensemble. Le 429 a son propre format, ci-dessous.

La politique de routes non implémentées est une option **par `FakeDiscord`**, lue à sa création
depuis `FakeDiscordOptions.UnimplementedRoutes`. **Strict** :
journaliser puis lever `NotSupportedException` avec la méthode et le template s'il est connu.
**Lenient** (défaut) : rendre le 404 code `0`, observable par le code du bot sans activer
de diagnostic propre au fake. Ce choix n'affecte **jamais** le résultat d'un handler :
un salon absent reste un 404 `10003` même en Strict. Ni une exception interne ni une erreur du
générateur d'IDs ne doivent être déguisées en réponse Discord.

### Interception et en-têtes

Une règle vise **la prochaine tentative éligible** d'une opération implémentée, pour ce fake
et tous ses clients. Clé exacte `METHOD /template` de la table, pas d'URL, d'ID concret, de
query, de prédicat ni de joker. Une clé invalide/non liée est rejetée à l'inscription
(`ArgumentException`), une deuxième règle en attente sur la même clé aussi
(`InvalidOperationException`). Après `DisposeAsync` du fake, `Intercept` lève
`ObjectDisposedException`, même via une référence à `discord.Rest` conservée avant la fermeture.
Prendre et retirer la règle atomiquement après validation
structurelle, **avant** toute mutation. `Dispose()` désarme une règle non consommée, de façon
idempotente et sans affecter une règle ultérieure. Une fois prise, elle reste consommée,
même si la tentative est annulée ; entre appels concurrents, le test doit séquencer si le
gagnant importe. Erreur ou 429 : court-circuit sans fait métier. Délai : attendre via le
`TimeProvider` du fake et le `CancellationToken`, puis exécuter le handler normal **une fois**.

> **[Amendement 05C](#amendement-05c--résolution-avant-validation-validation-en-deux-phases),
> § 4 (proposé).** L'interception garde sa place, juste avant le handler. Une requête vers un
> salon ou une guilde inconnus ou hors du bot est refusée à l'étape 2 bis et ne consomme donc
> plus de règle.

**Barrière d'armement du délai.** Pour un délai positif, l'effet consommé crée un timer à
échéance finie via `TimeProvider.CreateTimer`, déjà armé au retour de cet appel. Il n'arme
rien à l'inscription de la règle. Une lecture multipart peut céder la main avant l'interception :
recevoir la tâche NetCord, même incomplète, ne prouve donc pas que le délai a commencé.
Un test peut observer l'armement sur son horloge injectée (exemple ci-dessous), puis avancer
le temps. Cette barrière ne requiert ni polling ni nouvelle API publique du fake.

En M1, **aucun quota**. Sur les réponses des opérations résolues (y compris les erreurs),
émettre les cinq en-têtes de `components.headers` avec des nombres en culture invariante :

| En-tête | Réponse ordinaire | 429 injecté (par utilisateur) |
| --- | --- | --- |
| `X-RateLimit-Bucket` | SHA-256 en hexadécimal minuscule des octets UTF-8 de `METHOD /template`, sans ID ni token | identique |
| `X-RateLimit-Limit` / `X-RateLimit-Remaining` | `5` / `4`, sans décrément | `5` / `0` |
| `X-RateLimit-Reset-After` | `0` | `s` secondes |
| `X-RateLimit-Reset` | `t` | `t + s` |
| `Retry-After` / `X-RateLimit-Scope` | absents | `s` / `user` |

`t` = heure virtuelle de réponse en secondes Unix à la milliseconde ; `s` = entier fourni
au contrôle de test. Ne pas inventer de bucket si aucune opération n'a été résolue. Jamais de
`X-RateLimit-Global` en M1. Corps du 429 : `{"message":"You are being rate limited.","retry_after":2,"global":false}`
pour `s = 2`. `RatelimitedResponse` hérite de `Error` dans la spec épinglée et y rend donc
`code` obligatoire. Sur le fil, c'est l'exemple Discord du quota par utilisateur qui fait foi :
`developers/topics/rate-limits.mdx:59,76–80` réserve `code?` à certaines limites et l'omet
dans cet exemple. Le fake n'en invente pas pour ce 429. Ces valeurs ne sont pas des quotas de production.

**Pas de sommeil caché côté client.** `RestClient.cs:400` convertit `Reset-After` de secondes
en millisecondes ; son limiteur global par défaut compte 50 appels par seconde **avant** le
transport, avec `Environment.TickCount64` et des `Task.Delay` non pilotables par l'horloge du
fake. Les clients créés pour le fake reçoivent donc, via
`public IRateLimitManager? RateLimitManager { get; init; }`, un gestionnaire interne qui
accorde toute acquisition et n'arme aucun timer (interfaces publiques
`NetCord.Rest.RateLimits` dans `NetCord/Rest/RateLimits/`). NetCord **continue de lire**
les en-têtes. Avec `RestRateLimitHandling.NoRetry`, le 429 injecté lève
`RestRateLimitedException` ; avec son réglage `Retry` par défaut, le scope `user` permet
une nouvelle tentative immédiate, sans règle restante. Pas de scope `shared` en M1 :
NetCord attendrait lui-même le `Retry-After`. Les quotas stateful, buckets partagés, délais
de retry réalistes et limites globales opt-in relèvent de M6-02.

## API publique proposée

Seuls ces deux membres complètent la façade et les options de l'ADR 0004 (extraits de
signature, pas de nouvelle classe d'options). Pas de delegate utilisateur, de type de
route public ni d'accès au verrou. `FakeDiscordRest` conserve le préfixe de `FakeDiscord`
car il contrôle le comportement du faux transport ; `DiscordSeed` et `DiscordRecording`
servent à préparer et à observer le scénario.

```csharp
// FakeDiscord
/// <summary>Gets the REST controls bound to this fake.</summary>
public FakeDiscordRest Rest { get; }

// FakeDiscordOptions
/// <summary>Gets the policy for unimplemented REST routes. Defaults to Lenient.</summary>
public UnimplementedRouteMode UnimplementedRoutes { get; init; }
```

```csharp
namespace Enx.NetCord.Testing;

/// <summary>Specifies how the fake reports a missing REST operation.</summary>
public enum UnimplementedRouteMode
{
    /// <summary>Returns a Discord 404 with error code zero.</summary>
    Lenient = 0,
    /// <summary>Records the attempt and throws a local NotSupportedException.</summary>
    Strict = 1
}

/// <summary>Controls REST fault injection for one fake Discord instance.</summary>
public sealed class FakeDiscordRest
{
    internal FakeDiscordRest(/* fake-owned registration store */);

    /// <summary>Arms one effect for the next eligible request to an implemented route.
    /// Dispose the returned registration to disarm it before use.</summary>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public IDisposable Intercept(string route, RestEffect effect);
}

/// <summary>Describes a one-shot REST test effect.</summary>
public sealed class RestEffect
{
    private RestEffect();

    /// <summary>Returns a terminal error from the fake's Discord error catalog.</summary>
    /// <exception cref="ArgumentException">The status and code do not identify a supported simple error.</exception>
    public static RestEffect Error(System.Net.HttpStatusCode status, int code = 0);

    /// <summary>Returns a per-user HTTP 429 with the specified Retry-After in seconds.</summary>
    public static RestEffect RateLimited(int retryAfterSeconds);

    /// <summary>Delays normal handling using the fake's clock.</summary>
    public static RestEffect Delay(TimeSpan duration);
}
```

`Error` accepte les couples statut/code simples du catalogue, dont 500/0 et 502/0 pour
tester une panne serveur. Lever `ArgumentException` dès la construction pour les combinaisons inconnues, `50035`
(détails nécessaires) et tout 429 ; ne pas demander au test d'écrire du JSON. `RateLimited`
accepte de 0 à 2 147 483 secondes incluses (`ResetAfter` de NetCord est un `int` de
millisecondes). `Delay` accepte un délai fini non négatif supporté par le timer du fake.

Exemple de test (pseudo-code). `TimerProbe` est un décorateur **de test** : il délègue
les lectures de temps à l'horloge virtuelle. Ce scénario isolé n'arme qu'un seul timer.

```csharp
sealed class TimerProbe(TimeProvider clock) : TimeProvider
{
    private readonly TaskCompletionSource _armed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task Armed => _armed.Task;
    public override DateTimeOffset GetUtcNow() => clock.GetUtcNow();
    public override long GetTimestamp() => clock.GetTimestamp();
    public override long TimestampFrequency => clock.TimestampFrequency;
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = clock.CreateTimer(callback, state, dueTime, period);
        if (dueTime != Timeout.InfiniteTimeSpan) _armed.TrySetResult();
        return timer;
    }
}
```

```csharp
var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
var probe = new TimerProbe(clock);
await using var discord = FakeDiscord.Create(new FakeDiscordOptions
{
    TimeProvider = probe, UnimplementedRoutes = UnimplementedRouteMode.Strict
});
using var rest = discord.CreateRestClient();
await Assert.ThrowsAsync<NotSupportedException>(
    () => rest.SendRequestAsync(HttpMethod.Get, $"/this-route-does-not-exist"));
Assert.Null(discord.Recorded.Requests.Last().StatusCode);

const string route = "GET /users/@me";

using (discord.Rest.Intercept(route, RestEffect.Error(HttpStatusCode.Forbidden, 50013)))
{
    var denied = await Assert.ThrowsAsync<RestException>(() => rest.GetCurrentUserAsync());
    Assert.Equal(50013, denied.Error!.Code);
}

using (discord.Rest.Intercept(route, RestEffect.RateLimited(2)))
{
    var once = new RestRequestProperties { RateLimitHandling = RestRateLimitHandling.NoRetry };
    var limited = await Assert.ThrowsAsync<RestRateLimitedException>(() => rest.GetCurrentUserAsync(once));
    Assert.Equal(2000, limited.ResetAfter);
}

using (discord.Rest.Intercept(route, RestEffect.Delay(TimeSpan.FromSeconds(3))))
{
    Assert.False(probe.Armed.IsCompleted);
    var pending = rest.GetCurrentUserAsync();
    Assert.Same(probe.Armed, await Task.WhenAny(probe.Armed, pending));
    Assert.False(pending.IsCompleted);
    clock.Advance(TimeSpan.FromSeconds(3));
    Assert.NotNull(await pending);
}
```

Le même GET sur un fake créé avec `UnimplementedRoutes = UnimplementedRouteMode.Lenient`
lève, côté client NetCord, `RestException` avec `StatusCode == HttpStatusCode.NotFound`
et `Error.Code == 0` ; le statut enregistré est alors `404`, pas `null`.

## Conséquences

- La même clé explique un échec, nomme le test de conformité et cible une panne. Le prix
  est un inventaire à synchroniser et une interception volontairement incapable d'inventer
  un succès, de masquer une route absente ou de cibler un seul salon.
- M1-03 vérifie notamment `%40me`, la non-redécoupe de `%2F`, les conflits, 405 vs route
  non implémentée, auth Bot vs anonyme, l'indépendance des clients et l'absence de délai
  global en rafale. Pour le délai, M1-03 suspend la lecture d'un corps valide avant interception,
  vérifie qu'aucun timer n'est armé, libère la lecture puis attend la barrière d'armement.
  Une avance inférieure à l'échéance ne doit pas lancer le handler ; atteindre l'échéance
  doit permettre son unique exécution, sans attente murale.
  M1-04 vérifie la publication (y compris Strict, rejet et annulation)
  et la distinction entre tentative interceptée et retry normal. Chaque famille M1-REST
  valide ses succès, refus et erreurs de champ via le vrai client NetCord.
- **Parité :** prépare les clés `METHOD /template` de `rest.md` et `0`, `10003`, `10008`,
  `50035`, `http:401`, `http:403`, `http:404`, `http:405`, `http:429` et `http:5xx` de
  `errors.md` ; y ajouter `50109` quand le décodage de JSON mal formé sera testé. Aucune ligne promue
  ni exclue. Un `Intercept` qui force `50013` ne prouve pas que le fake calcule une permission ;
  un 429 injecté ne prouve pas un quota M6-02.
- Pas de nouvelle tâche : inventaire et branchement du gestionnaire font partie du noyau
  M1-03 et de la création des clients ; les implémentations M1-04, M1-REST et M6-02 restent
  distinctes. Aucune dépendance réseau, runtime ou à un framework de test ajoutée.

---

## Amendement 05C — Résolution avant validation, validation en deux phases

- **Statut** : Proposé
- **Date** : 2026-12-03
- **Auteur** : agent `architect`
- **Tâche** : M1-ADR-05C (suite d'UR-004, observé le 2026-12-03 par l'outil de sonde)

> Homonyme : l'ADR 0004 a aussi un « amendement 05C » (seed d'un message épinglé, tâche
> M1-REST-05C). Celui-ci se cite « amendement 05C de l'ADR 0005 ».

> **Révisions.** M1-ADR-05D (2026-12-03) : errata des § 3, § 5 et § 6 après M1-03C et
> PAR-ERR-03B. M1-ADR-05F (2026-12-03) : seconde exécution d'UR-004 par la sonde, errata des
> § 3, § 5 et § 6, et [révision M1-ADR-05F](#révision-m1-adr-05f-2026-12-03--type-après-la-seconde-exécution-dur-004)
> à la fin de l'amendement. Le texte d'origine est conservé ; ce que l'observation dément est
> barré.

### Contexte

UR-004 est le premier point tranché contre le vrai Discord. Sur `PATCH /channels/{channel_id}` :

| Requête | Observé | Ce que faisait le fake |
| --- | --- | --- |
| `{"rate_limit_per_user":-1}` sur `/channels/1` | 404 `10003` | 400 `50035` |
| le même corps sur un salon d'une guilde sans le bot | 403 `50001` | 400 `50035` |
| `{"name":"","rate_limit_per_user":-1,"type":2}` sur un salon texte | un seul 400 `50035` : `name` (`BASE_TYPE_BAD_LENGTH` **et** `CHANNEL_NAME_INVALID` « Channel name cannot be "" ») et `rate_limit_per_user` (`NUMBER_TYPE_MIN`), **sans** `type` | `rate_limit_per_user` seul |
| `{"type":2}` seul, guilde sans `NEWS` | `type` : `BASE_TYPE_CHOICES` « Value must be one of (0,). » | `CHANNEL_TYPE_INVALID` |
| `{"parent_id":"1"}` seul | `parent_id` : `CHANNEL_PARENT_INVALID` « Category does not exist » | conforme |

Trois faits en découlent : Discord **résout le salon et vérifie l'accès avant de lire la forme du
corps** ; il réunit dans un seul arbre la forme du corps et une règle qui dépend de la nature du
salon (le nom vide n'est refusé qu'à un salon de guilde) ; les refus qui lisent l'état (`type`,
`parent_id`) viennent ensuite, seuls.

État du code à `4b47745` :

- `Rest/RestPipeline.cs:142-178` suit le texte initial : validateur (étape 3), interception, puis
  handler. C'est l'opération d'état du handler qui résout le salon (`GuildAccess`, sous le verrou).
- Le validateur ne connaît pas le salon. `ChannelValidators.ValidateChannelPatch` valide donc un
  DM avec le schéma de guilde (« a known gap »), laisse passer le nom vide et lit `icon` « sans
  refuser » (`IconInvalid`), à charge pour l'état de trancher
  ([ADR 0013](0013-channel-hierarchy-and-types.md), § 1 ;
  [ADR 0014](0014-private-channels-dm-and-group-dm.md), § 4).
- L'état rend un seul `StateFailure`, le premier dans l'ordre `type`, `parent_id`, `name`…
- `ChannelValidators.AddChoices` écrit `(1, 2)` ; pour une seule valeur il écrirait `(0)`.

Sources : `discord-api-spec` @ `65423001`. Le corps de `PATCH /channels/{channel_id}` est une union
de quatre schémas (`anyOf`, `x-discord-union: oneOf`) : `UpdateDMRequestPartial` (`name` 0-100,
nullable), `UpdateGroupDMRequestPartial` (`name`, `icon`), `UpdateGuildChannelRequestPartial`
(`name` 1-100, `topic` ≤ 4096, `type` dans `[0, 2, 4, 5, 13, 14, 15]`…) et
`UpdateThreadRequestPartial`. Le membre de l'union ne se choisit qu'une fois le salon connu, ce
que l'observation confirme : `BASE_TYPE_BAD_LENGTH` « between 1 and 100 » est la borne du schéma de
guilde. La borne de `topic` y est 4096 pour tout salon : la limite de 1024 d'un salon texte n'est
pas dans le schéma.

**Ce que rien ne dit** : si la règle vaut hors de cette route ; où tombent un JSON illisible
(`50109`) et une query mal formée ; si une ressource secondaire du chemin (message, rôle, membre)
est cherchée avant ou après la forme du corps.

### Options

**Portée de « résolution avant validation ».**

- *A — Cette route seule.* Rien d'extrapolé. Mais l'ordre observé a toutes les chances de venir
  de la couche d'accès de Discord, pas de ce handler : les 48 autres routes de salon et de guilde
  garderaient un ordre désormais **improbable**. Il n'y a qu'une observation : le point 6
  d'UR-001 est répondu par UR-004 § 3, ce n'est pas une seconde preuve.
- *B — La famille `/channels/{channel_id}`* (trois routes). Même défaut, à peine réduit.
- *C — Le conteneur d'accès* : la guilde ou le salon qui ouvre le chemin, celui que `GuildAccess`
  résout déjà pour chaque famille. Les ressources secondaires restent au handler.
- *D — Toute ressource nommée par le chemin* (message, rôle, membre, emoji…) avant la validation.
  Rien ne l'appuie, et un `PATCH` de message mal formé sur un message inconnu changerait de
  réponse sans observation.
- *E — Tout le pipeline*, routes à jeton comprises. L'[ADR 0007](0007-interaction-model.md) fixe
  l'ordre de ces routes par d'autres hypothèses (UR-005, UR-041), et elles n'ont pas de conteneur
  d'accès (amendement 04B de l'ADR 0004, § 2).

**Mécanisme.**

- *M1 — Une étape de portée dans le pipeline.* La liaison de route déclare son conteneur ; le
  pipeline le résout par une lecture d'état, puis valide hors verrou. L'opération d'état du
  handler résout de nouveau sous son verrou.
- *M2 — Valider sous le verrou*, le validateur passé en rappel à l'opération d'état. Une seule
  résolution, mais l'état appellerait du code de `Rest/` (JSON, `FormErrors`) sous son verrou, et
  l'interception, qui peut attendre (`Delay`), ne peut pas se placer entre validation et écriture.
- *M3 — Tout dans le handler* : résoudre, valider, écrire. L'interception passerait alors avant
  la validation (un `50035` consommerait une règle), et le pipeline ne saurait plus quels refus
  il a rendus lui-même (ADR 0007, amendement 07B, § 5).

### Décision

**Portée C, mécanisme M1.** Dans la suite, « § N » désigne une section de cet amendement.

#### 1. Portée

**Une route dont le template commence par `/channels/{channel_id}` ou `/guilds/{guild_id}`
résout ce salon ou cette guilde, accès compris, avant de valider quoi que ce soit d'autre.**
C'est sa *portée*. La réponse d'un salon ou d'une guilde inconnus ou hors du bot ne dépend donc
plus du corps ni de la query : 404 `10003`, 404 `10004` ou 403 `50001`, selon le tableau de
l'amendement 04B de l'ADR 0004 (§ 2), qui ne change pas.

| Routes | Portée | Statut |
| --- | --- | --- |
| `PATCH /channels/{channel_id}` | le salon | **observé** (UR-004) |
| `GET`, `DELETE /channels/{channel_id}` et tout `/channels/{channel_id}/…` (messages, pins, réactions, typing, destinataires) | le salon | extrapolation (§ 6, E1) |
| `/guilds/{guild_id}` et tout `/guilds/{guild_id}/…` (salons, membres, rôles, bans) | la guilde, avec le profil de sa famille | extrapolation (E2) |
| `/applications/{application_id}/guilds/{guild_id}/commands…` | aucune : inchangé | hypothèse existante (E5) |
| Routes à jeton : callback, `/webhooks/{webhook_id}/{webhook_token}…` | aucune : inchangé | hypothèse existante (E6) |
| `/users/…`, `/applications/{application_id}/commands…` | aucune : pas de conteneur d'accès | — |

- **Pourquoi étendre aux deux préfixes.** `10003` et `50001` sont les réponses de la couche qui
  charge le salon et contrôle l'accès : c'est elle qui est passée avant le corps, et rien ne la
  lie au `PATCH`. La guilde est le même contrôle un cran plus haut. Garder « validation d'abord »
  sur ces routes, ce serait maintenir une hypothèse que la seule observation disponible dément.
- **Une source tierce, indépendante, va dans le même sens sur une autre route.** fauxcord
  @ `39a4b3f1` (`src/routes/channel-messages.ts:118-143`) résout le salon de
  `POST /channels/:channelId/messages` et rend `Unknown Channel` avant de lire le corps. Un tiers
  ne tranche rien (`docs/parity/README.md`) : E1 et E2 restent des extrapolations.
- **Pourquoi s'arrêter au conteneur.** Une ressource secondaire (message, rôle, membre,
  utilisateur banni) n'est pas un contrôle d'accès : le handler la cherche, donc après la
  phase 1. Un `PATCH` mal formé d'un message inconnu, dans un salon visible, reste un `50035`.
- **Pourquoi pas les commandes de guilde.** Leur conteneur est l'application, et leur `50001`
  est une assimilation du scope `applications.commands` (amendement 04B). Trop peu analogue pour
  extrapoler : elles gardent l'ordre actuel jusqu'à UR-048.
- **Routes futures** (threads, webhooks de salon, invitations, emojis de guilde…) : même règle
  dès que le template commence par l'un des deux préfixes. Une route dont le salon ou la guilde
  est ailleurs dans le chemin (`/stage-instances/{channel_id}`) décide en l'implémentant ; le
  mécanisme accepte n'importe quel paramètre.

#### 2. Étape 2 bis : la portée

Les numéros du texte initial restent valables : la nouvelle étape s'insère sans en déplacer.

| Étape | Contenu | Refus |
| --- | --- | --- |
| 1, 2 | inchangées ; le corps est **lu** (octets) à la fin de l'étape 2, comme aujourd'hui | 404 et 405 code `0`, 401, route non implémentée |
| **2 bis** | portée : lecture de l'ID, puis résolution et accès, par une lecture d'état | `50035` (ID de portée mal formé), `10003`, `10004`, `50001` |
| 3 | validation, **phase 1** (§ 3), hors verrou | `50109`, un `50035` qui réunit tout, `50006`, `10014` |
| 4 | interception, puis handler : **une** opération d'état, qui résout de nouveau puis applique la **phase 2** | effet ; refus d'état |
| 5, 6 | inchangées | — |

- **Déclarée par la liaison.** `RouteBinding` porte un `RouteScope` facultatif : le nom du
  paramètre et, pour une guilde, le profil de sa famille (`Hidden` pour `/guilds/{guild_id}` et
  `…/preview`, `Denied` pour le reste). Une route sans portée saute l'étape.
- **Le pipeline lit l'ID de portée**, une fois. Mal formé, il rend le `50035` de champ que rend
  aujourd'hui le validateur (`FormValidation`), avant toute lecture d'état. Les validateurs ne
  relisent plus ce paramètre : ils lisent `request.Scope.Id`.
- **Une lecture d'état, pas une seconde règle.** `ResolveChannelScope` et `ResolveGuildScope`
  prennent le verrou de l'[ADR 0003](0003-state-model-and-concurrency.md), appellent le **même**
  `GuildAccess` que les opérations, et rendent une valeur détachée ou un `StateFailure`, traduit
  par `DiscordError.FromStateFailure`. L'appelant est `StateCaller.Bot`, comme partout dans
  `Rest/`. Le verrou est relâché avant la validation.
- **Seuls des faits qui ne changent pas sortent.** Pour un salon : son ID et son `ChannelSchema`,
  le membre de l'union de la spec qu'il prend (`Guild`, `Dm`, `GroupDm`, plus tard `Thread`).
  Un ID n'est jamais réattribué et aucune conversion ne fait changer un salon de schéma
  (ADR 0013, § 5 : texte ↔ annonces). Ni type, ni nom, ni parent : ce qui peut changer entre
  l'étape 2 bis et le commit appartient à la phase 2. Pour une guilde : son ID.
- **L'opération d'état résout de nouveau**, sous son verrou, avec le même helper. C'est la règle
  du texte initial (« une validation préliminaire hors verrou ne dispense jamais de ces
  contrôles ») : entre les deux, le salon peut être supprimé ou le bot quitter la guilde, par un
  autre client ou pendant un effet `Delay`. Aucun code n'est dupliqué ; une recherche de
  dictionnaire est faite deux fois.
- **Journal et refus.** Un refus de portée est une réponse du pipeline : en-têtes de quota
  ordinaires, entrée de journal avec le corps lu, et le crochet de refus de l'amendement 07B
  (ADR 0007) comme pour un refus de validation. La seule route qui a ce crochet n'a pas de portée.

*Le profil d'une guilde est écrit deux fois*, dans la liaison et dans l'opération d'état. Après
cet amendement, celui de l'opération ne se voit par REST que dans une course. Deux gardes : un
test d'architecture compare le profil de chaque liaison au tableau de l'amendement 04B, par
template ; un test par famille joue la course avec un effet `Delay` (exemple plus bas) et exige
la réponse que l'étape 2 bis aurait rendue.

*Rejeté : passer à l'opération un jeton prouvant la résolution,* pour ne chercher qu'une fois. Il
faudrait un numéro de version par salon et par adhésion pour l'invalider ; le gain est une
recherche de dictionnaire.

#### 3. Validation en deux phases

| | Phase 1 | Phase 2 |
| --- | --- | --- |
| Où | étape 3, validateur de la route, hors verrou, avant l'interception | étape 4, dans l'opération d'état, sous le verrou |
| Lit | la requête, et les faits immuables de la portée | l'état |
| Rend | **un** `50035` qui réunit toutes ses erreurs de champ ; ou `50109`, `50006`, `10014` | **un** refus, le premier dans l'ordre documenté de l'opération |
| Exemples | types, longueurs, bornes et énumérations du schéma ; champ requis ; nom vide d'un salon de guilde ; `icon` d'un group DM | ressource secondaire (`10008`, `10007`, `10011`) ; `type` ; `parent_id` ; bornes par type (`topic` > 1024, `user_limit`, `30052`) ; limites ; permissions |

**Critère de classement.** Une règle va en phase 1 si elle se décide avec la requête et le
schéma de la portée, **et** si le schéma de la spec l'exprime ou qu'une observation l'y place.
Tout ce qui lit une donnée modifiable va en phase 2. Dans le doute, phase 2, avec un point
utilisateur : un refus d'état seul est le comportement actuel.

> **Erratum (M1-ADR-05F, 2026-12-03), après la seconde exécution d'UR-004.** La phase 1 d'un
> salon de guilde n'est pas d'un seul bloc : **`type` y est jugé le premier, et son échec arrête
> la validation.** Observé sur `PATCH /channels/{channel_id}`, salon texte :
>
> | Corps | Observé | Ce que disait l'amendement |
> | --- | --- | --- |
> | `{"type":99}` | 400 `50035`, `type` : `ENUM_TYPE_COERCE` « Value "99" is not a valid enum value. » | `BASE_TYPE_CHOICES` avec la liste de la spec |
> | `{"name":"","type":99}` | le même arbre : `type` **seul**, sans `name` | `name` et `type` réunis |
>
> Ordre de la phase 1, pour le schéma `Guild` du `PATCH` et pour
> `POST /guilds/{guild_id}/channels` :
>
> 1. Corps illisible ou qui n'est pas un objet : `50109`, `50035` (inchangé).
> 2. **`type`** : présent, non nul, et qui n'est pas une valeur de l'énumération des types de
>    salon (§ 5) ⇒ un `50035` dont l'arbre ne porte que `type`. Aucun autre champ n'est lu.
> 3. Sinon, tout le reste, réuni dans un seul `50035` comme avant.
>
> La portée (étape 2 bis) reste avant (création : à partir de PAR-ERR-03D), l'interception
> après : un `type` hors énumération ne consomme pas de règle `Intercept`. Les schémas `Dm` et
> `GroupDm` ne lisent pas `type` : la clé y est ignorée comme les autres (E8).
>
> **Pourquoi `type` seul.** Deux lectures expliquent l'observation, et rien ne les départage :
>
> - *Discriminant* : Discord choisit le schéma du corps d'après `type`, et ne valide rien tant
>   qu'il n'en a pas un. La coupure ne vaut alors que pour `type`.
> - *Deux passes* : Discord convertit d'abord tous les champs, et ne contrôle longueurs, bornes
>   et listes que si tout s'est converti. Toute erreur de conversion (`NUMBER_TYPE_COERCE`,
>   `BOOLEAN_TYPE_CONVERT`…) couperait alors les erreurs de contrainte, sur toutes les routes.
>
> Le fake n'implémente que ce qui est observé : la coupure par `type`. La seconde lecture
> changerait les réponses de tous les validateurs sur la foi d'un seul champ. MP-UR004C la
> tranche (`{"name":"","rate_limit_per_user":"x"}`). Si elle est confirmée, la correction sera
> centrale : `FormErrors` classe chaque erreur (conversion ou contrainte) et ne rend que les
> conversions quand il y en a ; aucun validateur ne change. Ce n'est pas décidé ici.
>
> Le critère de classement tient toujours : `type` contre l'énumération se décide avec la
> requête seule, donc en phase 1. `type` contre ce que **ce salon** peut devenir lit l'état :
> phase 2, où il reste (§ 5).

- **Le validateur choisit son schéma par `request.Scope.ChannelSchema`.** Pour
  `PATCH /channels/{channel_id}` :

  | Schéma | Champs lus | Le reste |
  | --- | --- | --- |
  | `Guild` | ceux de `UpdateGuildChannelRequestPartial`, comme aujourd'hui ; `name` : 1 à 100 | — |
  | `Dm` | `name` (0 à 100, nullable) | clés ignorées sans être validées (E8) |
  | `GroupDm` | `name` (0 à 100, nullable), `icon` (`null` ou image, sinon `IMAGE_INVALID`) | clés ignorées sans être validées (E8) |

  La lacune « un DM validé avec le schéma de guilde » disparaît, ainsi que l'indicateur
  `IconInvalid` et le refus d'état `InvalidChannelIcon` : une icône invalide est une erreur de
  phase 1 du schéma `GroupDm`, réunie aux autres.

  > **Erratum (M1-ADR-05D, 2026-12-03), après PAR-ERR-03B (`a78975f`).** Le tableau est imprécis
  > sur deux points des schémas `Dm` et `GroupDm`. Ce que le fake fait :
  >
  > - `icon` d'un group DM est lue comme les autres images du fake (`GuildValidators.ReadImage`).
  >   Une **chaîne** qui n'est pas une image en *data URI* (`""` comprise) reçoit `IMAGE_INVALID`
  >   « Invalid image data ». Une valeur **qui n'est pas une chaîne** (`5`) reçoit
  >   `BASE_TYPE_BAD_TYPE` « Value must be of type string. », et non `IMAGE_INVALID` comme
  >   l'écrit la ligne `GroupDm`.
  > - `name` d'un DM ou d'un group DM de plus de 100 points de code reçoit `BASE_TYPE_BAD_LENGTH`
  >   « Must be between 0 and 100 in length. ». La borne est celle de la spec ; le message en est
  >   déduit, sur le modèle de l'observé « between 1 and 100 » d'un salon de guilde.
  >
  > Les deux codes d'`icon` et le message du nom sont des hypothèses, à confirmer par UR-022 ;
  > `{"icon":5}` est aussi une étape de MP-UR004B, si un group DM existe.
- **Nom d'un salon de guilde.** Un nom vide reçoit, dans cet ordre, `BASE_TYPE_BAD_LENGTH` « Must
  be between 1 and 100 in length. » puis `CHANNEL_NAME_INVALID` « Channel name cannot be "" » dans
  le même `_errors` (observé). Un nom de plus de 100 caractères reçoit le premier seul. Le fake ne
  normalise pas les noms : seule la chaîne vide produit `CHANNEL_NAME_INVALID`. Une aide unique
  porte la règle ; `POST /guilds/{guild_id}/channels` s'en sert aussi (E12).
- **L'état garde ses invariants.** `InvalidChannelName` reste vérifié par l'état pour tout
  appelant, seed compris (ADR 0013, § 2) ; par REST, la phase 1 l'a déjà refusé.
- **`StateFailure` ne devient pas une liste.** La phase 2 rend un refus, comme observé : `type`
  est arrivé seul, `parent_id` aussi. Ordre de `UpdateChannel`, tel que REST le voit : `type`,
  `parent_id`, `topic`, `bitrate`, `user_limit` (le nom garde sa place dans l'opération, pour le
  seed). `StateFailure` gagne un champ facultatif, `Choices` (§ 5), sur le modèle
  de `Limit`. L'arbre `errors` à plusieurs branches est celui de la phase 1, construit par
  `FormErrors` ; celui de la phase 2 n'a qu'une feuille.
- **Les refus qui ne sont pas des `50035`** restent où ils sont : `50006` (message vide) et
  `10014` (emoji mal formé) sont rendus par des validateurs, donc en phase 1, après la portée.

#### 4. Interception et quotas

**`Intercept` ne bouge pas : après la phase 1, juste avant le handler.** Une règle vise toujours
« la prochaine tentative éligible » ; est éligible une tentative que le handler aurait reçue.
S'ajoute donc un cas à ceux du texte initial : **une requête vers un salon ou une guilde inconnus
ou hors du bot ne consomme pas de règle**, comme un corps invalide n'en consomme pas.

- Avant cet amendement, cette requête consommait la règle (le `10003` venait du handler). Un test
  qui arme `RestEffect.Error` puis vise par erreur un salon absent recevait l'erreur injectée et
  passait ; il reçoit maintenant `10003`, et la règle reste armée.
- Un effet `Delay` attend entre la phase 1 et le handler. Ce que le test change pendant le délai
  est vu par l'opération d'état, qui résout de nouveau.

*Rejeté : intercepter avant la portée,* « comme un vrai 429 ». `Intercept` n'est pas le limiteur
de Discord : il sert à faire échouer un appel par ailleurs bon, et masquerait une faute de seed.

**Quotas (M6-02).** Le contrôle des buckets ira, lui, **avant** l'étape 2 bis, après
l'authentification : hypothèse, Discord compte une requête dans son bucket quelle que soit sa
réponse. Elle se vérifie sans nouvelle requête (§ 6, E13). Cet amendement n'ajoute aucun quota.

#### 5. `BASE_TYPE_CHOICES` pour `type`

`InvalidChannelType` devient : 400 `50035`, `type` : `BASE_TYPE_CHOICES` « Value must be one of
(0, 5). ». `CHANNEL_TYPE_INVALID`, code inventé, disparaît du catalogue.

- **La liste est ce que ce salon peut être** : son type courant et les types vers lesquels il se
  convertit. L'état la calcule sous le verrou et la porte dans `StateFailure.Choices`, en ordre
  croissant.
  - Source des conversions : `ChannelTraits` (ADR 0013, § 5), qui remplace le `switch` de
    `TryConvertKind` : texte ↔ annonces, rien d'autre.
  - Filtre de guilde : aucun en M1, l'état ne modélisant pas `features`. Un salon texte ou
    d'annonces annonce donc `(0, 5)`~~, un salon vocal `(2,)`, une catégorie `(4,)`~~ (démenti
    pour un salon qui ne se convertit pas : erratum M1-ADR-05F à la fin du § 5).
  - M4-REST-10 ajoutera le filtre `NEWS` : sans elle, 0 → 5 sera refusé et la liste d'un salon
    texte sera `(0,)`, la valeur observée.
- **La liste dit toujours ce que le fake accepte.** Elle diffère de l'observé (`(0,)`) parce que
  le fake accepte la conversion dans toute guilde ; l'écart est celui, déjà noté, de `NEWS`.
- **Format** : celui d'un tuple Python. Valeurs séparées par `, ` ; une seule valeur est suivie
  d'une virgule : `(0,)`. Le message se termine par un point après la parenthèse.
- **Une seule aide écrit ces messages** : `FormValidation.FormatChoices`, en deux surcharges.
  M1-03C y ramène les neuf constructions d'aujourd'hui, ~~sans changer un seul message produit~~
  (faux pour les listes à une valeur : erratum sous le tableau).

  | Liste | Rendu | Sites fusionnés |
  | --- | --- | --- |
  | entiers | `(1, 2)`, `(0,)` | `ChannelValidators.AddChoices` (`:242`), son doublon `CommandValidators.AddChoices` (`:926`), `ReactionValidators.cs:109`, le littéral « (0,) » de `MessageValidators.cs:304`, `InteractionCallbackValidators.cs:133`, `DiscordError.InvalidInteractionCallbackType` (`:115`) |
  | chaînes | `('a', 'b')`, `('a',)` : guillemets simples | `ChannelValidators.ValidateTagSetting` (`:253`), `GuildValidators.cs:349` (`preferred_locale`), `MessageFormReaders.cs:121` |

  **Reste à part** : `CommandValidators.cs:443`, qui liste les locales **sans guillemets**. C'est
  une autre hypothèse de forme (M2-07) ; l'aligner changerait un message, ce que M1-03C s'interdit.
  La seule forme observée est le tuple d'entiers ; celle des chaînes reste une hypothèse.

  > **Erratum (M1-ADR-05D, 2026-12-03), après M1-03C (`94b8cd6`).** « Sans changer un seul
  > message produit » était faux pour les listes à **une** valeur. Les sites fusionnés
  > écrivaient `(1)` ; `FormatChoices` écrit le tuple, `(1,)`. Trois messages ont donc changé :
  >
  > - type de callback refusé à un **ping** : `(1)` → `(1,)`
  >   (`DiscordError.InvalidInteractionCallbackType`) ;
  > - type de callback refusé à une **autocomplétion** : `(8)` → `(8,)` (la même fabrique) ;
  > - type d'une option dans un **groupe de sous-commandes** : `(1)` → `(1,)`
  >   (`CommandValidators`, types permis par niveau).
  >
  > Les listes de plusieurs valeurs n'ont pas changé, ni le littéral `(0,)` de
  > `MessageValidators`, déjà un tuple. Les trois messages restent des **hypothèses** : aucune
  > de ces routes n'a été observée, et leur forme est extrapolée du seul tuple observé, le
  > `(0,)` du `type` d'un salon (UR-004 § 2). `errors.md` (`50035`) le note ; UR-065 le consigne.
- **Quand.** Phase 2 : `type` présent, non nul, différent du type courant et hors de la liste. Le
  type courant est accepté sans changement.
- **`type` hors de l'énumération de la spec** (`99`) : inchangé, phase 1, avec la liste de la
  spec (E11). Cette liste, `(0, 2, 4, 5, 13, 14, 15)`, contient 14, que le fake refuse, et pas
  16, qu'il accepte : elle ne dit pas ce que le fake accepte, contrairement à celle de la
  phase 2. PAR-ERR-03B tranche (garder la liste de la spec, ou annoncer les types acceptés).

  > **Tranché par PAR-ERR-03B (`a78975f`) ; consigné par M1-ADR-05D, 2026-12-03.** Le fake
  > **garde la liste de la spec**. Un `type` hors de l'énumération reçoit en phase 1
  > `BASE_TYPE_CHOICES` « Value must be one of (0, 2, 4, 5, 13, 14, 15). », à la modification
  > comme à la création : un seul tableau, `ChannelValidators.GuildChannelTypes`. C'est la liste
  > que le contrôle d'énumération de Discord imprimerait d'après son schéma ; la liste de ce que
  > le fake accepte reste celle de la phase 2. Deux écarts assumés :
  >
  > - **14 y figure.** Il passe la phase 1, puis l'état le refuse en phase 2 avec sa propre
  >   liste : `(0, 5)` pour un salon texte, `(0, 2, 4, 5, 13, 15, 16)` à la création.
  > - **16 n'y figure pas, mais la phase 1 l'accepte** (`channel.mdx`, ADR 0013 § 1). À la
  >   création, il donne un salon media ; à la modification, il est jugé en phase 2 comme tout
  >   autre type.
  >
  > Statut : **décision** du fake sur une **hypothèse** non observée (E11). MP-UR004B la sonde
  > (`{"type":99}`, puis `{"name":"","type":99}`) ; UR-065 la soumet à l'utilisateur.
  >
  > **Démenti le 2026-12-03** (seconde exécution d'UR-004) : `ENUM_TYPE_COERCE`, seul, sans
  > liste. Le point et la décision de PAR-ERR-03B ne valent plus : erratum M1-ADR-05F ci-dessous.
- ~~**À la création** (`POST /guilds/{guild_id}/channels`, type 14) : même code, la liste étant les
  types que le fake sait créer, `(0, 2, 4, 5, 13, 15, 16)` (E10). Un code inventé de moins.~~
  (démenti : 400 `50024`, erratum ci-dessous).

> **Erratum (M1-ADR-05F, 2026-12-03), après la seconde exécution d'UR-004.** Trois réponses de
> ce paragraphe sont démenties. Observé (sonde, guilde sans `NEWS`) :
>
> | Requête | Observé | Ce que rendait le fake (PAR-ERR-03B) |
> | --- | --- | --- |
> | `PATCH` d'un salon texte, `{"type":99}` | 400 `50035`, `type` : `ENUM_TYPE_COERCE` « Value "99" is not a valid enum value. », seul même avec un nom vide | `BASE_TYPE_CHOICES` « (0, 2, 4, 5, 13, 14, 15) », réuni au reste |
> | `PATCH` d'un salon **vocal**, `{"type":0}` | `type` : `CHANNEL_TYPE_CHANGE_INVALID` « This channel's type cannot be changed » | `BASE_TYPE_CHOICES` « (2,) » |
> | `POST /guilds/{guild_id}/channels`, `{"name":"…","type":14}` | 400 `50024` « Cannot execute action on this channel type », sans arbre `errors` | `50035`, `BASE_TYPE_CHOICES` « (0, 2, 4, 5, 13, 15, 16) » |
> | `PATCH` d'un salon texte, `{"type":2}` puis `{"type":5}` | `BASE_TYPE_CHOICES` « Value must be one of (0,). » | « (0, 5) » ; `{"type":5}` : 200 (écart `NEWS`, inchangé) |
> | `PATCH` d'un salon texte, `{"type":0}` | 200 | conforme |
>
> **Ce que `type` reçoit désormais.** `InvalidChannelType` ne couvre plus que le salon
> convertible ; les deux autres refus ont leur propre réponse.
>
> | Cas | Réponse | Phase | Statut |
> | --- | --- | --- | --- |
> | `type` hors de l'énumération, au `PATCH` d'un salon de guilde et à la création | 400 `50035`, `type` : `ENUM_TYPE_COERCE` « Value "{valeur}" is not a valid enum value. », seul | 1, avant tout autre champ (§ 3) | **observé** au `PATCH` pour 99 ; création et valeur non entière : extrapolation |
> | `PATCH`, salon **convertible** (texte, annonces) : `type` de l'énumération, hors de sa liste | 400 `50035`, `type` : `BASE_TYPE_CHOICES` « Value must be one of (0, 5). » | 2 | **observé** avec `(0,)` ; liste à deux valeurs : extrapolation (guilde avec `NEWS`) |
> | `PATCH`, salon **non convertible** (voix, stage, catégorie, forum, media) : `type` de l'énumération, autre que le sien | 400 `50035`, `type` : `CHANNEL_TYPE_CHANGE_INVALID` « This channel's type cannot be changed » | 2, à la place de `type` dans l'ordre de `UpdateChannel` | **observé** pour un salon vocal ; les quatre autres types : extrapolation |
> | `PATCH`, `type` égal au type courant, ou `null` | accepté, sans changement | — | **observé** pour un salon texte ; salon non convertible : hypothèse |
> | Création, `type` de l'énumération que le fake ne crée pas : 1, 3, 10, 11, 12, 14 | 400 `50024`, sans `errors` | 2 (état), après la forme | **observé** pour 14 ; les autres : extrapolation ; ordre face aux erreurs de forme : inconnu |
>
> - **L'énumération** est celle des types de salon des docs (`channel.mdx:66-80`) : 0, 1, 2, 3,
>   4, 5, 10, 11, 12, 13, 14, 15, 16. Ce n'est plus celle du schéma de la spec, `[0, 2, 4, 5,
>   13, 14, 15]`. Le message parle d'une valeur d'énumération, pas d'un choix permis. C'est 16
>   qui écarte la liste de la spec : les docs le décrivent, le fake le crée, et elle ne le
>   contient pas ; 14, lui, y figure, et passe la phase 1 dans les deux lectures (son refus
>   vient après, par `50024`). La liste de la spec n'est plus imprimée nulle part, et le cas
>   particulier de 16 disparaît. Deux hypothèses restent (E14) :
>   - 1, 3, 10, 11 et 12 passent la phase 1 et sont refusés en phase 2 par les lignes du
>     tableau ; Discord peut aussi leur rendre `ENUM_TYPE_COERCE`.
>   - 6 et 21 sont hors de l'énumération, faute d'être dans les docs : `ENUM_TYPE_COERCE`. 21
>     est pourtant exposé par NetCord (`ChannelType.ApplicationGuildChannel`), et l'énumération
>     de Discord peut contenir l'un ou l'autre.
> - **Tout ce qui n'est pas l'un de ces treize entiers** reçoit `ENUM_TYPE_COERCE`, et `type` ne
>   produit plus aucun `NUMBER_TYPE_*` : entier hors énumération ou hors bornes (`99`,
>   `4294967296`), nombre qui n'est pas écrit comme un entier (`1e3`, `99.0`), chaîne (`"x"`),
>   booléen, tableau, objet. Seule tolérance, celle des entiers du fake : la chaîne qui est
>   l'écriture décimale de l'un des treize (`"0"`). **La valeur citée** est le texte de la
>   chaîne, ou le JSON brut. Hypothèses, hors l'observé (99).
> - **`CHANNEL_TYPE_CHANGE_INVALID` est un refus d'état**, seul dans sa réponse, comme
>   `BASE_TYPE_CHOICES` : il lit le type courant du salon. Sa phase n'est pas observée (le corps
>   sondé ne portait que `type`) ; le fake le range avec l'autre refus de `type`, en phase 2.
>   Le message n'a pas de point final.
> - **`50024` à la création** est rendu par l'opération d'état, là où elle refusait déjà le
>   type : après l'accès à la guilde et la limite de 500 salons (`30013`), avant le parent. Il
>   vient donc après un `50035` de forme. C'est le critère du § 3 (« dans le doute, phase 2 »),
>   pas une observation : MP-UR004C sonde `{"name":"","type":14}`.
> - **`BASE_TYPE_CHOICES` garde sa liste** pour un salon convertible : type courant et
>   conversions, croissante, `(0, 5)` tant que `NEWS` n'est pas modélisé (UR-065, M4-REST-10).
>   Plus aucune liste à une valeur n'est produite pour `type` en M1 ; `(0,)` reviendra avec le
>   filtre `NEWS`. `StateFailure.Choices` et `FormatChoices` ne changent pas.
> - **Les autres énumérations du fake** (`video_quality_mode`, `default_auto_archive_duration`,
>   `default_sort_order`, `default_forum_layout`) gardent `BASE_TYPE_CHOICES`, réuni au reste :
>   aucune n'est observée. Si Discord les convertit comme `type`, elles rendraient aussi
>   `ENUM_TYPE_COERCE` ; MP-UR004C peut le sonder (`{"video_quality_mode":99}`).

#### 6. Observé, extrapolé, à confirmer

| | Règle | Statut | Confirmé par |
| --- | --- | --- | --- |
| O1 | `PATCH /channels/{channel_id}` : `10003`, `50001` avant `50035` | observé | UR-004 § 3 |
| O2 | forme et nom vide réunis ; `type` et `parent_id` ensuite, seuls | observé | UR-004 § 2, § 5 |
| O3 | `type` refusé : `BASE_TYPE_CHOICES`, liste en tuple | observé | UR-004 § 2 |
| E1 | autres routes sous `/channels/{channel_id}` | extrapolation | UR-011 étape 5, UR-014 étape 7 (attendus à inverser) |
| E2 | routes sous `/guilds/{guild_id}` | extrapolation | UR-001 |
| E3 | ressource secondaire du chemin cherchée **après** la phase 1 | extrapolation | UR-011, UR-019, UR-024 |
| E4 | `50109` et query en phase 1, donc après la portée | ~~extrapolation~~ **observée le 2026-12-03** pour le corps (`PATCH /channels/1`, corps `{` ⇒ 404 `10003`) ; query : extrapolation | UR-004 (2ᵉ exécution, étape 8) ; query : UR-011 |
| E5 | commandes de guilde : validation avant l'accès | hypothèse existante | UR-048 |
| E6 | routes à jeton : inchangées | hypothèse existante | UR-005, UR-041 |
| E7 | ID secondaire mal formé sous un conteneur inconnu ⇒ `10003` (Discord convertit peut-être tout le chemin d'abord : `50035`) | limite assumée | UR-014 |
| E8 | DM et group DM : clés hors schéma ignorées sans validation | ~~extrapolation (spec)~~ **observée le 2026-12-03** pour le DM 1:1 (`{"rate_limit_per_user":-1}` ⇒ 200, salon inchangé) ; group DM : extrapolation | UR-004 (2ᵉ exécution, étape 9) ; group DM : UR-022 |
| E9 | `parent_id` et bornes par type (`topic` > 1024) en phase 2 | ~~extrapolation~~ **observée le 2026-12-03** pour `parent_id` (`{"name":"","parent_id":"1"}` ⇒ `name` seul) ; bornes par type : extrapolation | UR-004 (2ᵉ exécution, étape 6.c) ; bornes : UR-010 |
| E10 | liste à deux valeurs croissante ; `(2,)` pour un salon non convertible ; liste à la création | ~~extrapolation~~ **démentie le 2026-12-03** sur deux points : salon vocal `{"type":0}` ⇒ `CHANNEL_TYPE_CHANGE_INVALID` « This channel's type cannot be changed » ; création de type 14 ⇒ 400 `50024`, sans `errors`. `(0,)` sans `NEWS` : confirmé. Liste à deux valeurs : extrapolation (erratum du § 5) | UR-004 (2ᵉ exécution, étapes 11.b, 12.b, 13.a) ; deux valeurs : guilde avec `NEWS` |
| E11 | `type` hors énumération : phase 1, liste de la spec | ~~hypothèse existante ; **décision** de PAR-ERR-03B : liste de la spec gardée, avec 14 et sans 16 (§ 5)~~ **démentie le 2026-12-03** : `{"type":99}` ⇒ `ENUM_TYPE_COERCE` « Value "99" is not a valid enum value. » ; `{"name":"","type":99}` ⇒ `type` seul. Phase 1 confirmée, mais avant le reste et sans liste (errata des § 3 et § 5) | UR-004 (2ᵉ exécution, étapes 7.a, 7.b) |
| E12 | `CHANNEL_NAME_INVALID` à la création d'un salon | ~~extrapolation~~ **observée le 2026-12-03** (création `{"name":""}` ⇒ les deux codes) | UR-004 (2ᵉ exécution, étape 12.a) |
| E13 | une requête refusée compte dans son bucket | ~~hypothèse (M6-02)~~ **observée le 2026-12-03** : les 404 et 403 de `PATCH /channels/{channel_id}` portent `X-RateLimit-*` et décrémentent le compteur du salon | journal d'UR-004 (2ᵉ exécution) |
| E14 | `ENUM_TYPE_COERCE` à la création ; pour un `type` non entier ; énumération = types des docs (1, 3, 10, 11, 12 la passent ; 6 et 21, ce dernier exposé par NetCord, n'en sont pas) | extrapolation (M1-ADR-05F) | UR-004 (MP-UR004C) |
| E15 | `CHANNEL_TYPE_CHANGE_INVALID` pour stage, catégorie, forum, media ; en phase 2, seul ; type courant d'un salon non convertible accepté | extrapolation (M1-ADR-05F) | UR-004 (MP-UR004C), UR-010 |
| E16 | création : `50024` pour 1, 3, 10, 11, 12 ; `50024` après un `50035` de forme | extrapolation (M1-ADR-05F) ; ordre inconnu | UR-004 (MP-UR004C) |
| E17 | seul `type` coupe la phase 1 ; les autres erreurs de conversion restent réunies aux contraintes | limite assumée (M1-ADR-05F, erratum du § 3) | UR-004 (MP-UR004C) |

> **État au 2026-12-03 (M1-ADR-05F).** E1 à E3 et E5 à E7 sont inchangées : la seconde
> exécution d'UR-004 n'a sondé que `/channels/{channel_id}` et la création de salon. E1 et E2,
> l'essentiel de la portée, restent sans preuve jusqu'à MP-01B (UR-011, UR-014) et MP-02
> (UR-001). E14 à E17 sont les extrapolations que les errata des § 3 et § 5 ajoutent.

**Confirmer à peu de frais.** Toutes les étapes ci-dessous sont du REST pur, sur les alias
existants (`$G1`, `$G2`, `$CH1`, `$CH2`), sans dispatch ni geste humain. Seule la dernière de
MP-UR004B crée une ressource temporaire. « Fake » donne la réponse du fake après cet amendement.

| Scénario | Étape à ajouter | Fake | Tranche |
| --- | --- | --- | --- |
| UR-004 (MP-UR004B, déjà prévue) | `PATCH /channels/1` avec le corps `{` | 404 `10003` | E4 |
| | `PATCH /channels/$CH1` `{"type":99}`, puis `{"name":"","type":99}` | `type` avec la liste de la spec ; puis `name` et `type` réunis | E11 |
| | `PATCH` du DM de l'étape 4 `{"rate_limit_per_user":-1}` | 200, salon inchangé | E8 |
| | salon vocal temporaire : `PATCH` `{"type":0}` | `BASE_TYPE_CHOICES` « (2,) » | E10 |
| | (déjà listées) `{"name":""}` seul ; `{"type":5}` ; `{"name":"","parent_id":"1"}` | `name` à deux codes ; 200 (le fake convertit dans toute guilde ; Discord, sans `NEWS` : « (0,) » attendu) ; `name` seul | O2, E9, E10 |
| UR-011 (MP-01B) | étape 5 existante, `POST {}` sur `/channels/1/messages` | 404 `10003` (attendu à inverser) | E1 |
| | `POST /channels/$CH2/messages` `{}` | 403 `50001` | E1 |
| | `GET /channels/1/messages?limit=abc` | 404 `10003` | E4 |
| | `PATCH /channels/$CH1/messages/1` `{"content":123}` | 400 `50035` | E3 |
| UR-014 (MP-01B) | étape 7 existante (salon inexistant, emoji mal formé) | 404 `10003` (attendu à inverser) | E1 |
| | `PUT /channels/$CH1/messages/1/reactions/x/@me` | 400 `10014` | E3 |
| | `PUT /channels/1/messages/abc/reactions/%F0%9F%91%8D/@me` | 404 `10003` | E7 |
| UR-001 (MP-02) | `PATCH /guilds/1` `{"name":""}`, puis sur `$G2` | 404 `10004` ×2 | E2 |
| | `POST /guilds/$G2/channels` `{"name":""}` | 403 `50001` | E2 |
| UR-019, UR-024 (MP-02) | `PATCH /guilds/$G1/members/1` `{"nick":123}` ; `PATCH /guilds/$G1/roles/1` `{"permissions":"abc"}` | 400 `50035` ×2 | E3 |
| UR-010 (MP-02) | `PATCH /channels/$CH1` `{"topic":"<1025 caractères>","rate_limit_per_user":-1}` | `rate_limit_per_user` seul | E9 |
| | `POST /guilds/$G1/channels` `{"name":""}`, puis `{"name":"x","type":14}` | `name` à deux codes ; `type` `BASE_TYPE_CHOICES` | E12, E10 |
| UR-048 (MP-02) | `PUT /applications/$APP/guilds/$G2/commands` avec le corps `{}` | 400 `50035` | E5 |
| — | relire le journal d'UR-004 déjà produit (`/probe/analyze`) : `X-RateLimit-Remaining` baisse-t-il aux étapes en 404 et 403 ? | — | E13 |

> **Erratum (M1-ADR-05F, 2026-12-03).** Les étapes d'UR-004 ont tourné (seconde exécution) ;
> la dernière ligne est répondue (E13 : oui). Quatre cellules « Fake » du tableau donnent une
> réponse que l'observation dément, et que PAR-ERR-03G corrige :
>
> | Étape | « Fake » du tableau | Fake après PAR-ERR-03G (observé) |
> | --- | --- | --- |
> | `{"type":99}`, puis `{"name":"","type":99}` | liste de la spec ; `name` et `type` réunis | `type` : `ENUM_TYPE_COERCE` ; puis `type` seul |
> | salon vocal : `{"type":0}` | `BASE_TYPE_CHOICES` « (2,) » | `type` : `CHANNEL_TYPE_CHANGE_INVALID` |
> | UR-010 : création `{"name":"x","type":14}` | `type` `BASE_TYPE_CHOICES` | 400 `50024` (déjà observé par UR-004, étape 12.b) |
> | `{"type":5}` sur un salon texte | 200 | inchangé : 200, écart `NEWS` (Discord : « (0,) », confirmé) |
>
> Étapes à ajouter à MP-UR004C, toutes en REST pur sur `$CH1`, `$G1` et le salon vocal
> temporaire de l'étape 11 :
>
> | Étape | Fake après PAR-ERR-03G | Tranche |
> | --- | --- | --- |
> | (déjà prévue) `{"name":"","rate_limit_per_user":"x"}` | `name` (deux codes) et `rate_limit_per_user` (`NUMBER_TYPE_COERCE`) réunis | E17 |
> | (déjà prévue) création `{"name":"x","type":99}` | `type` : `ENUM_TYPE_COERCE` | E14 |
> | (déjà prévue) création `{"name":"","type":14}` | 400 `50035`, `name` à deux codes | E16 |
> | `{"type":"x"}`, puis `{"type":1}` et `{"type":11}` sur `$CH1` | `ENUM_TYPE_COERCE` « Value "x" … » ; puis `BASE_TYPE_CHOICES` « (0, 5) » ×2 (Discord, sans `NEWS` : « (0,) » attendu) | E14 |
> | `{"type":21}` sur `$CH1` | `ENUM_TYPE_COERCE` « Value "21" … » | E14 |
> | création `{"name":"x","type":1}` | 400 `50024` | E14, E16 |
> | salon vocal : `{"name":"","type":0}`, puis `{"type":2}`, puis `{"type":13}` | `name` seul ; 200 inchangé ; `CHANNEL_TYPE_CHANGE_INVALID` | E15 |
> | `{"video_quality_mode":99}` sur le salon vocal | `BASE_TYPE_CHOICES` « (1, 2) » | autres énumérations (§ 5) |

Si E3 est démenti (`10008` avant `50035`), la correction est locale : la liaison de la famille
déclare une portée plus profonde, ou son handler cherche avant de valider. Si E1 ou E2 l'est, on
retire la portée des liaisons de la famille, sans toucher au pipeline.

### Signatures internes proposées

Aucune signature publique ne change : ni `FakeDiscordRest`, ni `RestEffect`, ni
`RecordedRestRequest`. Seule la XML doc de `FakeDiscordRest.Intercept` gagne un `<remarks>`, qui
définit « eligible » (§ 4) ; M1-03C l'écrit, puisque c'est elle qui livre l'étape 2 bis :

```csharp
// FakeDiscordRest
/// <summary>
/// Arms one effect for the next eligible request to an implemented route.
/// Dispose the returned registration to disarm it before use.
/// </summary>
/// <remarks>
/// A request is eligible when the fake would otherwise have handled it. A request the fake refuses before that leaves the
/// effect armed: an unauthenticated request, a request whose path, query or body is invalid, and a request to a guild or a
/// channel that does not exist or that the bot cannot access.
/// </remarks>
public IDisposable Intercept(string route, RestEffect effect);
```

Squelette **interne** indicatif :

```csharp
namespace Enx.NetCord.Testing.State;

/// <summary>Which request schema a channel takes: the member of the spec's union, fixed for the life of the channel.</summary>
internal enum ChannelSchema { Guild, Dm, GroupDm /* Thread: M4-REST-01 */ }

/// <summary>The facts of a resolved channel that never change while it exists. Nothing mutable: no type, no name, no parent.</summary>
internal readonly record struct ChannelScope(ulong ChannelId, ChannelSchema Schema);

internal sealed partial class FakeDiscordState
{
    /// <summary>Resolves a channel for a caller, as every channel operation does, and returns its immutable facts. Writes nothing.</summary>
    /// <returns>The scope, <see cref="StateFailureKind.UnknownChannel"/> or <see cref="StateFailureKind.MissingAccess"/>.</returns>
    internal StateResult<ChannelScope> ResolveChannelScope(StateCaller caller, ulong channelId);

    /// <summary>Resolves a guild for a caller with the visibility profile of the route family. Writes nothing.</summary>
    /// <returns>The guild ID, <see cref="StateFailureKind.UnknownGuild"/> or <see cref="StateFailureKind.MissingAccess"/>.</returns>
    internal StateResult<ulong> ResolveGuildScope(StateCaller caller, ulong guildId, GuildAccessProfile profile);
}

// StateFailure gains: EquatableArray<int> Choices = default
//   the values the field may take, ascending, when the message lists them (InvalidChannelType); empty otherwise.

// ChannelTraits gains, replacing FakeDiscordState.TryConvertKind:
/// <summary>The kinds a channel of this kind converts to (ADR 0013, § 5), the kind itself excluded.</summary>
internal static ReadOnlySpan<ChannelKind> ConvertibleTo(ChannelKind kind);
```

```csharp
namespace Enx.NetCord.Testing.Rest;

/// <summary>The guild or channel a route addresses by a path parameter and resolves, access included, before it validates the request.</summary>
internal sealed record RouteScope
{
    /// <summary>A channel scope: unknown is 10003, a channel of a guild without the bot is 50001.</summary>
    public static RouteScope Channel(string parameter = "channel_id");

    /// <summary>A guild scope with the profile of the route family (ADR 0004, amendment 04B, § 2).</summary>
    public static RouteScope Guild(GuildAccessProfile profile, string parameter = "guild_id");
}

/// <summary>What step 2 bis resolved: the parsed ID and, for a channel, the request schema it takes.</summary>
internal readonly record struct ResolvedRouteScope(ulong Id, ChannelSchema? ChannelSchema);

// RouteBinding gains: RouteScope? Scope = null (and the matching optional parameter of RouteBinding.Of).

// FakeRestRequest gains:
/// <summary>Gets the scope the pipeline resolved before validation.</summary>
/// <exception cref="InvalidOperationException">The binding of the operation declares no scope (a binding bug).</exception>
public ResolvedRouteScope Scope { get; }

// FormValidation gains, the single writer of BASE_TYPE_CHOICES messages (§ 5):
/// <summary>Formats integer choices as Discord prints a tuple: "(0,)" for one value, "(0, 5)" for several.</summary>
internal static string FormatChoices(ReadOnlySpan<int> choices);

/// <summary>Formats string choices the same way, each in single quotes: "('a',)" for one value, "('a', 'b')" for several.</summary>
internal static string FormatChoices(ReadOnlySpan<string> choices);

/// <summary>Adds a BASE_TYPE_CHOICES error, "Value must be one of (…).", at a path.</summary>
internal static void AddChoices(FormErrors errors, string path, ReadOnlySpan<int> choices);
```

Liaison d'une route, après migration :

```csharp
RouteBinding.Of("PATCH /channels/{channel_id}", ModifyChannel, ChannelValidators.ValidateChannelPatch, scope: RouteScope.Channel()),
RouteBinding.Of("GET /guilds/{guild_id}", GetGuild, GuildValidators.ValidateGetGuild, scope: RouteScope.Guild(GuildAccessProfile.Hidden)),
RouteBinding.Of("POST /guilds/{guild_id}/roles", CreateRole, RoleValidators.ValidateCreateRole, scope: RouteScope.Guild(GuildAccessProfile.Denied)),
```

Ce que le test voit (pseudo-code). `Errors` lit `errors` dans le corps de la dernière réponse
journalisée ; `Codes` lit les `code` d'une liste `_errors`.

```csharp
[Parity("PATCH /channels/{channel_id}")]
async Task ModifyGuildChannelAsync_MalformedBody_ResolvesTheChannelFirst()          // UR-004 § 3
{
    await using var discord = FakeDiscord.Create();
    var general = discord.Seed.Guild("Test").TextChannel("general");
    var hidden = discord.Seed.Guild("Elsewhere", withBot: false).TextChannel("hidden");
    using var rest = discord.CreateRestClient();

    var unknown = await Assert.ThrowsAsync<RestException>(() => rest.ModifyGuildChannelAsync(1, o => o.Slowmode = -1));
    Assert.Equal((HttpStatusCode.NotFound, 10003), (unknown.StatusCode, unknown.Error!.Code));

    var denied = await Assert.ThrowsAsync<RestException>(() => rest.ModifyGuildChannelAsync(hidden.Id, o => o.Slowmode = -1));
    Assert.Equal((HttpStatusCode.Forbidden, 50001), (denied.StatusCode, denied.Error!.Code));

    var invalid = await Assert.ThrowsAsync<RestException>(() => rest.ModifyGuildChannelAsync(general.Id, o => o.Slowmode = -1));
    Assert.Equal((HttpStatusCode.BadRequest, 50035), (invalid.StatusCode, invalid.Error!.Code));
}

[Parity("PATCH /channels/{channel_id}")]
async Task ModifyGuildChannelAsync_FormThenType_AreTwoPhases()                       // UR-004 § 2, § 5
{
    await using var discord = FakeDiscord.Create();
    var general = discord.Seed.Guild("Test").TextChannel("general");
    using var rest = discord.CreateRestClient();

    // Phase 1: one tree for the form and the empty name; the type is not judged yet.
    await Assert.ThrowsAsync<RestException>(() => rest.ModifyGuildChannelAsync(general.Id, o =>
    {
        o.Name = ""; o.Slowmode = -1; o.ChannelType = ChannelType.VoiceGuildChannel;
    }));
    var form = Errors(discord);
    Assert.Equal(["BASE_TYPE_BAD_LENGTH", "CHANNEL_NAME_INVALID"], Codes(form.GetProperty("name")));
    Assert.Equal(["NUMBER_TYPE_MIN"], Codes(form.GetProperty("rate_limit_per_user")));
    Assert.False(form.TryGetProperty("type", out _));

    // Phase 2: the type alone, with what this channel may be.
    await Assert.ThrowsAsync<RestException>(
        () => rest.ModifyGuildChannelAsync(general.Id, o => o.ChannelType = ChannelType.VoiceGuildChannel));
    var type = Errors(discord).GetProperty("type").GetProperty("_errors")[0];
    Assert.Equal("BASE_TYPE_CHOICES", type.GetProperty("code").GetString());
    Assert.Equal("Value must be one of (0, 5).", type.GetProperty("message").GetString());
}
```

Interception et course, avec le `TimerProbe` de l'ADR (`clock`, `probe`) :

```csharp
async Task Intercept_ChannelScope_IsEligibleOnlyOnceResolvedAndIsResolvedAgainByTheHandler()
{
    await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = probe });
    var guild = discord.Seed.Guild("Test");
    var general = guild.TextChannel("general");
    using var rest = discord.CreateRestClient();
    const string route = "PATCH /channels/{channel_id}";

    using (discord.Rest.Intercept(route, RestEffect.Error(HttpStatusCode.InternalServerError)))
    {
        // An unknown channel is answered at the scope step: the rule stays armed.
        var unknown = await Assert.ThrowsAsync<RestException>(() => rest.ModifyGuildChannelAsync(1, o => o.Name = "x"));
        Assert.Equal(10003, unknown.Error!.Code);
        var failed = await Assert.ThrowsAsync<RestException>(() => rest.ModifyGuildChannelAsync(general.Id, o => o.Name = "x"));
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
    }

    using (discord.Rest.Intercept(route, RestEffect.Delay(TimeSpan.FromSeconds(1))))
    {
        var pending = rest.ModifyGuildChannelAsync(general.Id, o => o.Name = "renamed");
        await probe.Armed;                                  // scope resolved, phase 1 passed, the delay is running
        guild.RemoveMember(discord.ApplicationId);          // the bot leaves the guild meanwhile
        clock.Advance(TimeSpan.FromSeconds(1));

        var gone = await Assert.ThrowsAsync<RestException>(() => pending);
        Assert.Equal((HttpStatusCode.Forbidden, 50001), (gone.StatusCode, gone.Error!.Code));   // resolved again under the lock
    }
}
```

### Conséquences

- **Positif.** L'ordre des erreurs suit la seule observation disponible, pour les 49 routes de
  salon et de guilde liées aujourd'hui (22 et 27). Le validateur connaît enfin la nature du salon : trois
  contournements disparaissent (schéma de guilde appliqué aux DM, nom vide et `icon` jugés par
  l'état). Changer la portée d'une famille, c'est changer ses liaisons.
- **Négatif.** Le verrou est pris deux fois par requête à portée, et le profil d'une guilde est
  écrit à deux endroits, tenus alignés par deux tests (§ 2). L'essentiel de la portée (E1, E2)
  reste une extrapolation tant que les scénarios du § 6 n'ont pas tourné.
- **Changement visible d'un contrôle public.** `Intercept` : une requête vers un salon ou une
  guilde inconnus ou hors du bot ne consomme plus la règle (§ 4). Aucune signature ne change.
- **Ce qui ne change pas.** Routes à jeton, commandes d'application, `/users/…` ; l'ordre interne
  de chaque opération d'état ; le tableau de visibilité de l'amendement 04B ; le contrat du journal.

**Textes corrigés par cet amendement** (notes de renvoi ajoutées sur place) :

- ADR 0004, amendement 04B, § 2, « Ordre » : « un corps mal formé rend `50035` même hors de la
  guilde » ne vaut plus pour les routes à portée.
- ADR 0013, § 1 (« Bornes qui dépendent du type ») et § 5 (ligne `InvalidChannelType`).
- ADR 0014, § 4 : `icon` jugée en phase 1 ; ordre des routes de destinataires (accès, puis forme).

**Tests à reprendre.** Par famille, tout test qui attend `50035`, `50109`, `50006` ou `10014`
d'une requête mal formée visant un salon ou une guilde inconnus ou hors du bot : il attend
maintenant `10003`, `10004` ou `50001`. S'y ajoutent, pour `PATCH /channels/{channel_id}` : le nom
vide (deux codes, phase 1), `type` (`BASE_TYPE_CHOICES`), le DM et le group DM (clés de guilde
ignorées, `icon` en phase 1 : `ModifyGroupDmChannelTests`, dont le test d'état de
`InvalidChannelIcon`, qui disparaît) ; et `RestInterceptionTests` (une portée refusée ne consomme
pas de règle). Les tests d'état ne changent pas, hors `InvalidChannelType` (`Choices`).

**Tâches à créer.**

Les trois tâches de routes sont **sérialisées** : PAR-ERR-03B, puis PAR-ERR-03C, puis
PAR-ERR-03D. Elles éditent les mêmes cellules de `errors.md` (`50035`, `10003`, `50001`) et des
lignes voisines de `rest.md` ; chacune met à jour **ses** lignes dans sa propre tâche, comme
l'exige AGENTS.md, ce que des tâches parallèles ne permettraient pas sans conflit.

- `M1-03C` — socle, **sans changement de comportement** — rest-implementer — M1-ADR-05C,
  PAR-ERR-03A (même fichier `FormValidation.cs`).
  - `RouteScope`, `RouteBinding.Scope`, étape 2 bis de `RestPipeline`, `FakeRestRequest.Scope`,
    `ResolveChannelScope`, `ResolveGuildScope`, `ChannelSchema`, `StateFailure.Choices`. Aucune
    liaison ne déclare encore de portée.
  - `FormValidation.FormatChoices` (entiers et chaînes) et `AddChoices` : fusion des neuf sites
    du § 5, `CommandValidators.cs:443` excepté ; un test par site fige le message, inchangé
    (erratum du § 5 : trois listes à une valeur sont passées de `(n)` à `(n,)`).
  - `<remarks>` de `FakeDiscordRest.Intercept` qui définit « eligible » (texte ci-dessus).
  - Tests du pipeline avec une route factice : ordre des étapes, ID de portée mal formé, refus de
    portée journalisé avec son corps, règle `Intercept` non consommée, course par `Delay`.
  - Test d'architecture, d'abord avec la liste des familles à migrer en exemption : toute liaison
    sous les deux préfixes déclare la portée et le profil du tableau 04B.
  - Skill `fake-rest-endpoint` (étape de portée, deux phases, critère de classement).
- `PAR-ERR-03B` (existe) — `/channels/{channel_id}` **et toute la création de salon** —
  rest-implementer — **ajouter la dépendance M1-03C**. Compléter sa description :
  - `PATCH`, `GET`, `DELETE /channels/{channel_id}` : portée `Channel` ; validateur par
    `ChannelSchema` ; retrait de `IconInvalid` et de `InvalidChannelIcon` ; aide du nom de salon
    de guilde ; `ChannelTraits.ConvertibleTo`, `Choices`.
  - Fabrique `InvalidChannelType` en `BASE_TYPE_CHOICES` et retrait de `CHANNEL_TYPE_INVALID` du
    catalogue. La fabrique est partagée avec la création : les deux appelants changent ensemble.
  - `POST /guilds/{guild_id}/channels` : tout ce qui change dans la création est ici, et nulle
    part ailleurs. Type 14 ⇒ `BASE_TYPE_CHOICES` avec les types créables (`CreateGuildChannel`),
    et nom vide ⇒ `CHANNEL_NAME_INVALID` par l'aide du nom (`GuildValidators`). La **portée** de
    cette route, elle, vient avec sa famille (PAR-ERR-03D).
  - À trancher dans la tâche : la liste annoncée en phase 1 pour un `type` hors énumération (§ 5 :
    celle de la spec contient 14 et pas 16). **Tranché** : la liste de la spec (note du § 5).
  - Ses lignes de `rest.md` et `errors.md`.
- `PAR-ERR-03C` — routes sous `/channels/{channel_id}/…` : messages, pins, réactions, typing,
  destinataires (19 routes) — rest-implementer — M1-03C, **PAR-ERR-03B** (matrices). Portée
  `Channel`, validateurs qui lisent `request.Scope.Id`, tests repris ; ses lignes de `rest.md` et
  `errors.md` : ordre « à confirmer (UR-011, UR-014, UR-022) ».
- `PAR-ERR-03D` — routes sous `/guilds/{guild_id}` : guildes, membres, rôles, bans (27 routes) —
  rest-implementer — M1-03C, **PAR-ERR-03C** (matrices ; PAR-ERR-03B par transitivité). Portée
  `Guild` et profil seulement, `POST /guilds/{guild_id}/channels` comprise ; tests repris ; ses
  lignes de `rest.md` et `errors.md` : ordre « à confirmer (UR-001, UR-019, UR-024) » ; retrait
  de la liste d'exemptions du test d'architecture.
- `PAR-ERR-03E` — relecture des matrices — parity-auditor — PAR-ERR-03D. `errors.md` (`10003`,
  `10004`, `50001`, `50035`, `50109`, `50006`, `10014` : une seule formulation de l'ordre, statut
  de chaque extrapolation du § 6, UR qui la tranche), `rest.md` (les 49 lignes), compteurs. Rien
  hors de `docs/parity/**`.
- Sonde — discord-prober : ajouter à `MP-UR004B`, `MP-01B` et `MP-02` les étapes du § 6.

**À l'orchestrateur** (il est seul à écrire `docs/roadmap.md` et `docs/user-review.md`) :

- Roadmap : les libellés de `PAR-ERR-02` (« ordre `50035` avant `50001`/`10004` »), `PAR-ERR-04`
  (« ordre `50006` avant `10003` ») et `PAR-ERR-05` (« ordre `10014` avant `10003` ») décrivent
  l'ancienne hypothèse : l'inverser. Dépendances ci-dessus.
- `docs/user-review.md` : « Résultat attendu » d'UR-011 étape 5 (404 `10003`) et d'UR-014
  étape 7 (404 `10003`), avec leurs hypothèses d'ordre ; hypothèse d'UR-001 (« validation `50035`
  avant `50001`/`10004` ») et attendu de son étape 6 (403 `50001`) ; UR-010 étape 7 (`type` 14 et
  16 : `BASE_TYPE_CHOICES`) ; UR-022 (ordre des destinataires) ; étapes à ajouter du § 6.

**Tâches impactées.**

- **M6-02** : contrôle des buckets avant l'étape 2 bis (§ 4, E13).
- **M4-REST-10** : filtre `NEWS` sur `Choices` et sur la conversion (§ 5).
- **M4-REST-01** : `ChannelSchema.Thread` (`UpdateThreadRequestPartial`) ; la portée d'une route de
  thread est le thread.
- **M4-REST-05** : à trancher alors, si la permission de la route (`50013`) se contrôle à l'étape
  2 bis, avant la forme du corps. C'est le plus probable ; `RouteScope` peut la porter.
- **M4-REST-02** (webhooks de salon), **M4-REST-04** (emojis) et les familles à venir : portée
  déclarée dès la première liaison.
- **MP-06** (différentiel contre le fake) : les scénarios rejoués attendront le nouvel ordre.

**Parité.** Aucune matrice modifiée par cet amendement, aucune ligne promue. Après PAR-ERR-03B,
`PATCH /channels/{channel_id}` ne cite plus UR-004 parmi ses « à confirmer » (elle reste 🟡 pour
UR-008 et UR-010). Les lignes des familles de PAR-ERR-03C et PAR-ERR-03D gardent 🟡 avec la note
d'ordre « à confirmer » et l'UR du § 6 qui la tranche.

### Révision M1-ADR-05F (2026-12-03) — `type` après la seconde exécution d'UR-004

Source : « Réponse, 2ᵉ exécution » d'UR-004 dans `docs/user-review.md` (sonde, outil `ba17e11`,
plan `dadee725`). Les errata des § 3, § 5 et § 6 portent le détail ; cette section dit ce qui en
découle. L'amendement reste **proposé**.

**Ce qui tient.** La portée avant la forme, corps illisible compris (E4) ; les deux phases ;
`parent_id` en phase 2 (E9) ; le nom vide à deux codes, création comprise (E12) ; les clés de
guilde ignorées sur un DM (E8) ; le compte d'une requête refusée dans son bucket (E13) ;
`BASE_TYPE_CHOICES` en tuple pour un salon convertible.

**Ce qui change.** Trois réponses de `type`, sur deux routes : hors énumération, salon non
convertible, création d'un type que le fake ne crée pas. Les deux tableaux de l'erratum du § 5
les donnent, avant et après.

**Signatures internes proposées** (indicatives ; aucune signature publique ne change) :

```csharp
namespace Enx.NetCord.Testing.Rest;

// FormValidation gains, the single writer of the message:
/// <summary>Adds an ENUM_TYPE_COERCE error, "Value \"{shown}\" is not a valid enum value.", at a path.</summary>
internal static void AddEnumCoerce(FormErrors errors, string path, string shown);

// ChannelValidators: GuildChannelTypes (the spec's list) and the MediaChannelType exception are replaced by
/// <summary>The channel types of the docs (channel.mdx, "Channel Types"): the values the <c>type</c> of a channel converts to.</summary>
internal static readonly int[] ChannelTypes = [0, 1, 2, 3, 4, 5, 10, 11, 12, 13, 14, 15, 16];

/// <summary>
/// Reads <c>type</c> before any other field of a guild channel request (phase 1). A value that is not one of
/// <see cref="ChannelTypes"/> refuses the request with a 50035 whose tree holds <c>type</c> alone: nothing else is validated.
/// </summary>
/// <returns><see langword="false"/> when the request is refused; <paramref name="error"/> is then the response.</returns>
internal static bool TryReadChannelType(JsonElement root, out int? type, [NotNullWhen(false)] out DiscordError? error);

// DiscordError gains:
/// <summary>400 with code 50035, <c>type</c>: CHANNEL_TYPE_CHANGE_INVALID, "This channel's type cannot be changed".</summary>
public static DiscordError ChannelTypeChangeInvalid();
```

```csharp
namespace Enx.NetCord.Testing.State;

// StateFailureKind gains:
/// <summary>The channel is of a type that never converts and the request asks for another type: 400 50035, CHANNEL_TYPE_CHANGE_INVALID.</summary>
ChannelTypeNotChangeable,

// ChannelTraits loses CreatableTypeChoices; TypeChoicesOf is only called for a kind that converts.
```

Ce que le test voit (pseudo-code, mêmes aides que plus haut) :

```csharp
[Parity("PATCH /channels/{channel_id}")]
async Task ModifyGuildChannelAsync_TypeOutsideTheEnumeration_IsRefusedAloneBeforeTheForm()   // UR-004, 2nd run, 7.a, 7.b
{
    await using var discord = FakeDiscord.Create();
    var general = discord.Seed.Guild("Test").TextChannel("general");
    using var rest = discord.CreateRestClient();

    await Assert.ThrowsAsync<RestException>(() => rest.ModifyGuildChannelAsync(general.Id, o =>
    {
        o.Name = ""; o.ChannelType = (ChannelType)99;
    }));
    var errors = Errors(discord);
    var type = errors.GetProperty("type").GetProperty("_errors")[0];
    Assert.Equal("ENUM_TYPE_COERCE", type.GetProperty("code").GetString());
    Assert.Equal("Value \"99\" is not a valid enum value.", type.GetProperty("message").GetString());
    Assert.False(errors.TryGetProperty("name", out _));                     // the empty name is not judged
}

[Parity("PATCH /channels/{channel_id}")]
async Task ModifyGuildChannelAsync_TypeOfAChannelThatNeverConverts_IsChannelTypeChangeInvalid()   // UR-004, 2nd run, 11.b
{
    await using var discord = FakeDiscord.Create();
    var voice = discord.Seed.Guild("Test").VoiceChannel("lounge");
    using var rest = discord.CreateRestClient();

    await Assert.ThrowsAsync<RestException>(() => rest.ModifyGuildChannelAsync(voice.Id, o => o.ChannelType = ChannelType.TextGuildChannel));
    var type = Errors(discord).GetProperty("type").GetProperty("_errors")[0];
    Assert.Equal("CHANNEL_TYPE_CHANGE_INVALID", type.GetProperty("code").GetString());
    Assert.Equal("This channel's type cannot be changed", type.GetProperty("message").GetString());
}

[Parity("POST /guilds/{guild_id}/channels")]
async Task CreateGuildChannelAsync_TypeTheFakeDoesNotCreate_IsCannotExecuteOnChannelType()        // UR-004, 2nd run, 12.b
{
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test");
    using var rest = discord.CreateRestClient();

    var refused = await Assert.ThrowsAsync<RestException>(
        () => rest.CreateGuildChannelAsync(guild.Id, new("directory", ChannelType.DirectoryGuildChannel)));
    Assert.Equal((HttpStatusCode.BadRequest, 50024), (refused.StatusCode, refused.Error!.Code));
}
```

**Consignes pour PAR-ERR-03G** (rest-implementer). Rien d'autre que `type` ne change.

1. **Phase 1, `type` d'abord.** Une aide unique (`TryReadChannelType`) sert les deux
   validateurs : `ChannelValidators.ValidateChannelPatch`, branche `Guild`, et
   `GuildValidators.ValidateCreateGuildChannel`. Elle est appelée juste après la lecture de
   l'objet JSON, avant `name`. Hors énumération : le validateur rend tout de suite le `50035`
   qui ne porte que `type` ; il n'ajoute **pas** l'erreur au collecteur commun.
   - Tout ce qui n'est pas l'un des treize entiers de `ChannelTypes` ⇒ `ENUM_TYPE_COERCE` :
     entier hors énumération ou hors bornes (`99`, `4294967296`), `1e3`, `99.0`, chaîne,
     booléen, tableau, objet. Seule tolérance : la chaîne qui est l'écriture décimale de l'un
     des treize. `type` ne produit plus aucun `NUMBER_TYPE_*` ni `BASE_TYPE_CHOICES` en phase 1.
   - Valeur citée : le texte de la chaîne, ou le JSON brut.
   - `TryReadChannelType` ne réutilise pas `ReadOptionalInteger`, qui rendrait
     `NUMBER_TYPE_COERCE`, `NUMBER_TYPE_MIN` ou `NUMBER_TYPE_MAX`.
   - `null` et absent : inchangés (pas de changement de type ; `0` par défaut à la création).
   - Branches `Dm` et `GroupDm` : `type` n'est toujours pas lu.
   - Ne pas généraliser la coupure aux autres champs, ni toucher à `FormErrors` (E17).
2. **L'énumération** : `ChannelTypes`, les treize types des docs. `GuildChannelTypes` et
   l'exception `MediaChannelType` disparaissent. Les énumérations de `ReadChoice` ne changent pas.
3. **`PATCH`, phase 2** (`FakeDiscordState.UpdateChannel`, à la place actuelle du refus de
   type, premier de l'ordre). `type` présent et différent du type courant :
   - `ChannelTraits.ConvertibleTo(kind)` vide ⇒ `ChannelTypeNotChangeable`, quelle que soit la
     valeur demandée ;
   - sinon, valeur hors des conversions ⇒ `InvalidChannelType` avec `TypeChoicesOf(kind)`,
     comme aujourd'hui (`(0, 5)`).
   `DiscordError.FromStateFailure` traduit le nouveau refus par `ChannelTypeChangeInvalid()`.
4. **Création, phase 2** (`FakeDiscordState.CreateGuildChannel`, même place : après l'accès et
   `MaxGuildChannels`). Un type qui n'est pas un salon de guilde modélisé (1, 3, 10, 11, 12,
   14) ⇒ `CannotExecuteOnChannelType`, la fabrique `50024` existante.
   `ChannelTraits.CreatableTypeChoices` est retiré.
5. **Messages** : mot pour mot ceux de la Réponse d'UR-004. `CHANNEL_TYPE_CHANGE_INVALID` :
   400 `50035`, clé `type`, message sans point final. Statut, clé et absence de point final :
   Réponse d'UR-004, 2ᵉ exécution, 11.b (analyse du journal).
6. **Tests à reprendre**, chacun citant UR-004 (2ᵉ exécution) :
   - `Rest/Channels/ModifyChannelTests` (`{"type":99}`), `ModifyChannelTypeTests` (liste de la
     spec, salons non convertibles), `Rest/Guilds/GuildChannelsTests` (hors énumération, type 14) ;
   - `Rest/DiscordErrorTests` (cas `(2,)` d'`InvalidChannelType`, nouvelle fabrique) ;
   - `State/ChannelStateTests`, `PrivateChannelStateTests`, `GuildStateTests`,
     `ChannelUpdateStateTests` (refus de création, `CreatableTypeChoices`, salon non convertible) ;
   - à ajouter : `{"name":"","type":99}` ⇒ `type` seul, au `PATCH` et à la création ; un
     `type` hors énumération ne consomme pas de règle `Intercept` ; `{"type":"x"}`, `21`, `6`,
     `4294967296`, `1e3`, `99.0` ⇒ `ENUM_TYPE_COERCE` avec la valeur citée ; `{"type":"0"}`
     accepté ; un salon de chaque type non convertible ; `{"type":1}` sur un salon texte ⇒ `(0, 5)` ; création
     de type 1 ⇒ `50024` ; `{"name":"","type":14}` à la création ⇒ `name` seul.
   - `FormatChoicesTests` ne change pas (l'aide rend toujours `(2,)`).
7. **Matrices** : `rest.md` (`PATCH /channels/{channel_id}`, `POST /guilds/{guild_id}/channels`),
   `errors.md` (`50035` : `ENUM_TYPE_COERCE` et `CHANNEL_TYPE_CHANGE_INVALID` observés, liste de
   la spec retirée ; `50024` : statut 400 **observé** à la création). Chaque extrapolation E14 à
   E17 y est notée « à confirmer (UR-004, MP-UR004C) ».
8. **Skill `fake-rest-endpoint`** : le paragraphe « `type`, deux phases » décrit la liste de la
   spec ; le réécrire.

**À l'orchestrateur.**

- Roadmap, `PAR-ERR-03G` : ajouter l'énumération (types des docs ; 1, 3, 10, 11, 12 la passent),
  `type` non entier ⇒ `ENUM_TYPE_COERCE`, et `50024` pour tout type non créable.
- Roadmap, `MP-UR004C` : étapes de l'erratum du § 6 ; dans `ScenarioRunnerTests`, les répliques
  des étapes 7.a, 11.b et 12.b suivent le fake corrigé.
- `docs/user-review.md` : UR-010 étape 7 (type 14 ⇒ 400 `50024`, observé par UR-004) ; UR-065
  (plus de liste de la spec ni de liste à la création ; reste la question `(0, 5)` ou `(0,)`).

**Tâches impactées.**

- **M6-02** : E13 est observée. Le contrôle des buckets se place avant l'étape 2 bis (§ 4) ;
  ce n'est plus une hypothèse pour les refus de portée de `/channels/{channel_id}`.
- **M4-REST-10** : avec le filtre `NEWS`, un salon texte d'une guilde sans `NEWS` n'a plus de
  conversion. Il doit **garder** `BASE_TYPE_CHOICES` « (0,) » (observé), pas passer à
  `CHANNEL_TYPE_CHANGE_INVALID` : la distinction se fait sur le type du salon, pas sur le nombre
  de conversions restantes. `ConvertibleTo` aura alors deux lectures (par type, par guilde).
- **M4-REST-01** : un thread qui reçoit `type` décidera dans sa tâche ; 10, 11 et 12 sont déjà
  dans l'énumération.

**Parité.** Aucune matrice modifiée par cette révision. `PATCH /channels/{channel_id}` et
`POST /guilds/{guild_id}/channels` restent 🟡 ; après PAR-ERR-03G, leurs notes citent UR-004
(2ᵉ exécution) pour les trois réponses observées et MP-UR004C pour E14 à E17.
