# 0005 — Table de routes, pipeline REST et interception

- **Statut** : Acceptée
- **Date** : 2026-11-26
- **Auteur** : agent `architect`
- **Tâches liées** : M1-ADR-03, M1-ADR-04, M1-ADR-05, M1-ADR-06, M1-03, M1-04, M1-REST-01 à M1-REST-09, M6-02 ;
  amendement 05C : M1-ADR-05C, M1-03C, PAR-ERR-03B à PAR-ERR-03E

> Cette ADR porte la décision. Types internes, étapes telles que livrées, messages exacts et
> tableaux d'hypothèses : [`docs/technical/rest-pipeline.md`](../technical/rest-pipeline.md) et
> [`docs/technical/rest-validation.md`](../technical/rest-validation.md)
> ([ADR 0016](0016-documentation-governance.md)).

## Contexte

`GET /channels/123` peut échouer parce que le salon n'existe pas, parce que le bot n'y a pas
accès, ou parce que le fake ne sait pas traiter la route. Le test doit pouvoir distinguer ces
cas sans remplacer le `RestClient` du bot. Un défaut injecté ne doit pas créer de message
« fantôme » dans [l'état partagé](0003-state-model-and-concurrency.md).

Références vérifiées :

- NetCord `1.0.0-beta.30` @ `bb5f4e13` : `RestClientConfiguration.RequestHandler`
  (`IRestRequestHandler` : `AddDefaultHeader`, `SendAsync`) et `RateLimitManager`
  (`IRateLimitManager`) sont publics. `RestClient` construit l'URI **absolue**
  `https://{Hostname}/api/v{N}{route}{query}` ; `User-Agent` et `Authorization` passent par
  `AddDefaultHeader`, pas nécessairement par `request.Headers`.
- NetCord lit les en-têtes de bucket, détecte un 429 par **la présence de `X-RateLimit-Scope`**,
  et lit les autres erreurs JSON si le type de média est `application/json`
  (`RestException.Error` : `code` entier, `message`, `errors` facultatif).
- Discord v10 : `discord-api-spec` @ `65423001` (`paths`, `security` par opération,
  `ErrorResponse`, `RatelimitedResponse`, `components.headers`) ; `discord-api-docs` @ `62ab2d50`
  (`reference.mdx`, `topics/opcodes-and-status-codes.mdx`, `topics/rate-limits.mdx`). La spec nomme
  les opérations ; les exemples Discord précisent le format sur le fil, même si NetCord tolère une
  autre forme.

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

La table de routes est interne et immuable. Elle embarque un inventaire C# **dérivé hors ligne**
des opérations de la spec épinglée : méthode, template exact, `operationId`, alternatives
d'authentification. Les handlers sont enregistrés explicitement par clé `METHOD /template` ;
l'absence de handler est un état normal. Ni téléchargement, ni lecture de Markdown ou d'OpenAPI au
runtime, ni découverte de handlers par réflexion. Les routes NetCord hors spec ont une liste
supplémentaire explicite, justifiée dans [la matrice REST](../parity/rest.md). Un binding sans
entrée, un doublon ou une ambiguïté fait échouer le contrôle de la table, pas le premier appel du
bot ; `/parity/sync` régénère et compare l'inventaire.

1. Sur l'URI de l'hôte sentinelle, retirer **un seul** préfixe `/api/v{N}`, séparer la query avant
   tout décodage, découper sur les `/` réels **puis** décoder chaque segment une fois : `%40me` =
   `@me`, `%2F` reste une donnée d'un seul paramètre. Pas de normalisation. Un autre hôte est une
   erreur de configuration locale ; jamais de repli sur un `HttpClient` réseau.
2. Chercher les templates qui correspondent **au chemin entier**. À la première position qui les
   distingue, le littéral l'emporte sur le paramètre. Deux templates qui ne diffèrent que par le
   nom de leurs paramètres sont interdits. Aucun départage par ordre d'inscription.
3. Sur le template gagnant seulement, chercher la méthode. Chemin connu mais méthode absente de
   l'inventaire : **405**, `code: 0`, `Allow` listant les méthodes inventoriées. Aucun chemin
   correspondant, ou opération inventoriée sans handler : **non implémentée**. Une valeur d'ID
   invalide relève de la validation de l'opération, pas d'un autre essai de route.

### Pipeline d'une tentative de transport

1. **Authentification.** Identifier l'appelant (`Bot`, `Bearer`, absent ou invalide) à partir des
   en-têtes par défaut de **ce client** et de ceux de la requête, qui priment. Libérer un client
   ne détruit ni les autres ni l'état.
2. **Résolution**, puis politique d'authentification de l'opération, avant validation ou
   interception. Route protégée, jeton absent ou inconnu : `401`, code `0`. N'accepter qu'une
   identité connue du fake, pour le schéma permis. Une opération qui accepte l'anonyme (le callback
   d'interaction) laisse son jeton **de chemin** aux règles du handler. Une permission métier
   manquante n'est pas un 401. La politique s'applique même si le handler manque.
3. **Validation structurelle** de la requête résolue et implémentée : paramètres, query, corps
   JSON ou multipart, lus une seule fois, hors verrou. Produire les détails de champ que Discord
   produit, jamais une exception de désérialisation.
4. **Interception**, puis **handler** si l'effet ne termine pas la tentative. Le handler demande à
   l'état une seule opération cohérente : contrôles dépendant de l'état et commit sous son verrou
   (ADR 0003). Une validation préliminaire hors verrou ne dispense jamais de ces contrôles. L'état
   rend une valeur ou un échec métier ; il ne construit ni réponse HTTP ni dispatch Gateway.
5. **Sérialisation**, hors verrou : statut de succès de l'opération, JSON Discord ou aucun corps ;
   pour un échec, le catalogue ci-dessous ([ADR 0006](0006-wire-serialization.md)).
6. **En-têtes de rate limit**, puis **enregistrement** avant retour ou propagation. Une faute
   locale (dont le mode Strict) ou une annulation est journalisée **sans réponse HTTP fictive**.
   Pas d'attente, de sérialisation ni de journalisation sous le verrou de l'état. Une annulation
   après commit ne l'annule pas.

> **[Amendement 05C](#amendement-05c--résolution-avant-validation-validation-en-deux-phases)
> (proposé, d'après UR-004).** Une étape **2 bis** s'insère : une route sous
> `/channels/{channel_id}` ou `/guilds/{guild_id}` résout ce salon ou cette guilde, accès compris,
> **avant** l'étape 3. L'étape 3 devient la phase 1 de la validation ; les refus qui lisent l'état
> forment la phase 2, dans l'opération d'état de l'étape 4.

**Journal.** Une entrée terminale détachée **par `SendAsync`**, retries compris : requête, issue
(réponse, non implémentée, faute, annulation), réponse s'il y en a une. Distinguer un corps « non
lu » d'un corps « vide ». Ni `HttpContent`, ni référence à l'état ; `Authorization` et les jetons
de chemin ou de query sont masqués. L'[ADR 0004](0004-fake-discord-public-api.md) fixe la
projection publique ; l'issue, l'effet appliqué et les en-têtes de réponse restent internes.

### `DiscordError` et mode des routes non implémentées

`DiscordError` est un catalogue **interne** de fabriques, pas une hiérarchie d'exceptions. Chaque
résultat fixe le statut HTTP et le corps JSON : `{"message":"Unknown Channel","code":10003}` pour
une erreur simple, et pour `50035` un arbre `errors` construit à partir des chemins de validation
(objets par nom de propriété ou indice, liste `_errors` de couples code **texte** / message à la
feuille). Les exemples Discord priment sur la spec épinglée, qui y type le code en entier. Un
handler ne compose jamais de JSON d'erreur. Une fabrique s'ajoute avec sa ligne
d'[errors.md](../parity/errors.md) et son test.

La politique de routes non implémentées est une option **par `FakeDiscord`**
(`FakeDiscordOptions.UnimplementedRoutes`). **Strict** : journaliser puis lever
`NotSupportedException`. **Lenient** (défaut) : rendre un 404 code `0`, observable par le code du
bot. Ce choix n'affecte **jamais** le résultat d'un handler : un salon absent reste un 404 `10003`
même en Strict. Ni une exception interne ni une erreur du générateur d'IDs ne sont déguisées en
réponse Discord.

### Interception et en-têtes

Une règle vise **la prochaine tentative éligible** d'une opération implémentée, pour ce fake et
tous ses clients. Clé exacte `METHOD /template` : pas d'URL, d'ID concret, de query, de prédicat ni
de joker. Une clé invalide ou non liée est rejetée à l'inscription, une deuxième règle en attente
sur la même clé aussi. La règle est prise de façon atomique après la validation structurelle,
**avant** toute mutation ; une fois prise, elle reste consommée. Erreur ou 429 : court-circuit sans
fait métier. Délai : attendre sur le `TimeProvider` du fake, puis exécuter le handler **une fois**.

> **[Amendement 05C](#amendement-05c--résolution-avant-validation-validation-en-deux-phases),
> § 4 (proposé).** Une requête vers un salon ou une guilde inconnus ou hors du bot est refusée à
> l'étape 2 bis et ne consomme donc plus de règle.

En M1, **aucun quota**. Toute réponse d'une opération résolue, erreurs comprises, porte les cinq
en-têtes `X-RateLimit-*` de la spec avec des valeurs fixes ; le bucket est dérivé de la clé de
l'opération, sans ID ni jeton. Un 429 injecté est par utilisateur (`X-RateLimit-Scope: user`,
`Retry-After`) et son corps suit l'exemple des docs, sans `code`. Pas de `X-RateLimit-Global`.

**Pas de sommeil caché côté client.** Le limiteur par défaut de NetCord attend en temps réel
**avant** le transport, hors de l'horloge du fake. Les clients créés pour le fake reçoivent donc
un `IRateLimitManager` interne qui accorde toute acquisition ; NetCord **continue de lire** les
en-têtes. Les quotas par bucket et les limites globales relèvent de M6-02.

## API publique proposée

Seuls ces deux membres complètent la façade et les options de l'ADR 0004. Pas de delegate
utilisateur, de type de route public ni d'accès au verrou.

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
    /// <summary>Arms one effect for the next eligible request to an implemented route.
    /// Dispose the returned registration to disarm it before use.</summary>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="ArgumentException">The key is not an implemented operation.</exception>
    /// <exception cref="InvalidOperationException">An effect is already pending for the key.</exception>
    public IDisposable Intercept(string route, RestEffect effect);
}

/// <summary>Describes a one-shot REST test effect.</summary>
public sealed class RestEffect
{
    /// <summary>Returns a terminal error from the fake's Discord error catalog.</summary>
    /// <exception cref="ArgumentException">The status and code do not identify a supported simple error.</exception>
    public static RestEffect Error(System.Net.HttpStatusCode status, int code = 0);

    /// <summary>Returns a per-user HTTP 429 with the specified Retry-After in seconds.</summary>
    public static RestEffect RateLimited(int retryAfterSeconds);

    /// <summary>Delays normal handling using the fake's clock.</summary>
    public static RestEffect Delay(TimeSpan duration);
}
```

`Error` accepte les couples statut/code simples du catalogue, dont 500/0 et 502/0 ; il refuse dès
la construction les combinaisons inconnues, `50035` (détails nécessaires) et tout 429. Le test
n'écrit jamais de JSON. `RateLimited` accepte de 0 à 2 147 483 secondes ; `Delay`, un délai fini
non négatif.

Exemple de test (pseudo-code) :

```csharp
var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
await using var discord = FakeDiscord.Create(new FakeDiscordOptions
{
    TimeProvider = clock, UnimplementedRoutes = UnimplementedRouteMode.Strict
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
    var pending = rest.GetCurrentUserAsync();
    // Wait until the delay timer is armed on the injected clock (docs/technical/rest-pipeline.md), then:
    clock.Advance(TimeSpan.FromSeconds(3));
    Assert.NotNull(await pending);
}
```

Le même GET sur un fake `Lenient` lève, côté client NetCord, `RestException` avec
`StatusCode == HttpStatusCode.NotFound` et `Error.Code == 0` ; le statut enregistré est alors
`404`, pas `null`.

## Conséquences

- La même clé explique un échec, nomme le test de conformité et cible une panne. Le prix
  est un inventaire à synchroniser et une interception volontairement incapable d'inventer
  un succès, de masquer une route absente ou de cibler un seul salon.
- Un délai injecté s'observe sur l'horloge du test, sans polling ni API de plus.
- **Parité :** prépare les clés `METHOD /template` de `rest.md` et `0`, `10003`, `10008`,
  `50035`, `50109`, `http:401`, `http:403`, `http:404`, `http:405`, `http:429` et `http:5xx` de
  `errors.md`. Aucune ligne promue ni exclue. Un `Intercept` qui force `50013` ne prouve pas que
  le fake calcule une permission ; un 429 injecté ne prouve pas un quota M6-02.
- Pas de nouvelle tâche : inventaire et gestionnaire sans attente font partie de M1-03 ; M1-04,
  les familles M1-REST et M6-02 restent distinctes. Aucune dépendance ajoutée.

---

## Amendement 05C — Résolution avant validation, validation en deux phases

- **Statut** : Proposé
- **Date** : 2026-12-03
- **Auteur** : agent `architect`
- **Tâche** : M1-ADR-05C

> Homonyme : l'ADR 0004 a aussi un « amendement 05C » (seed d'un message épinglé). Celui-ci se
> cite « amendement 05C de l'ADR 0005 ».

### Contexte

UR-004 montre sur `PATCH /channels/{channel_id}` que Discord résout le salon et vérifie l'accès
**avant** de lire la forme du corps ; qu'il réunit dans un seul arbre la forme du corps et une
règle qui dépend de la nature du salon ; que les refus qui lisent l'état (`type`, `parent_id`)
viennent ensuite, seuls. Le texte initial validait avant de résoudre, sans connaître le salon.
UR-065 fixe ce que le fake répond pour `type` faute de fonctionnalités de guilde.

### Options

*Portée* : la route observée seule ; la famille `/channels/{channel_id}` ; **le conteneur
d'accès**, salon ou guilde qui ouvre le chemin ; toute ressource du chemin ; tout le pipeline.
*Mécanisme* : **une étape de portée dans le pipeline** ; valider sous le verrou de l'état ; tout
faire dans le handler.

### Décision

Le conteneur d'accès, par une étape de portée dans le pipeline.

#### 1. Portée

Une route dont le template commence par `/channels/{channel_id}` ou `/guilds/{guild_id}` résout ce
salon ou cette guilde, accès compris, avant de valider le corps : 404 `10003`, 404 `10004` ou 403
`50001` (amendement 04B de l'ADR 0004) n'en dépendent plus. Observé sur une route, étendu aux deux
préfixes (UR-062) : ces réponses viennent de la couche qui charge le salon et contrôle l'accès.
Une ressource secondaire du chemin n'est pas une portée. Commandes de guilde et routes à jeton
gardent leur ordre.

#### 2. Étape 2 bis : la portée

La liaison de la route déclare sa portée. Le pipeline la résout par une lecture d'état qui passe
par le même contrôle d'accès que les opérations. Seuls des faits immuables en sortent : l'ID et,
pour un salon, son schéma de requête (guilde, DM, group DM). L'opération d'état du handler résout
de nouveau sous son verrou. *Rejeté* : un jeton prouvant la résolution.

#### 3. Validation en deux phases

Phase 1, dans le validateur, hors verrou : ce qui se décide avec la requête et le schéma de la
portée, **et** que la spec exprime ou qu'une observation y place ; un `50035` réunit ses erreurs,
sauf quand une erreur de conversion écarte les autres (UR-074). Phase 2, dans l'opération d'état :
tout ce qui lit une donnée modifiable ; un seul refus à la fois. Dans le doute, phase 2.

#### 4. Interception et quotas

`Intercept` garde sa place, juste avant le handler. Est éligible une tentative que le handler
aurait reçue : une portée refusée ne consomme pas la règle, comme un corps invalide (UR-063).
*Rejeté* : intercepter avant la portée, ce qui masquerait une faute de seed. Les quotas de M6-02
se contrôleront avant la portée : une requête refusée compte dans son bucket.

#### 5. `BASE_TYPE_CHOICES` pour `type`

- Les réponses d'un `type` refusé suivent l'observation ; `CHANNEL_TYPE_INVALID`, code inventé,
  disparaît. Pour un salon texte ou d'annonces, la liste de `BASE_TYPE_CHOICES` dit **ce que ce
  salon peut être** : son type et les conversions que la guilde permet au bot.
- **Guilde sans `NEWS` par défaut** (UR-065) : pour le bot, un salon ne **devient** salon
  d'annonces que dans une guilde qui a `NEWS`, et aucune guilde du fake ne l'a avant M4-REST-10.
  Un salon d'annonces redevient texte, à sens unique (UR-067). C'est un contrôle de l'appelant
  `Bot`, pas un invariant : seed et création d'un type 5 par REST restent permis (UR-066). Pas
  de réglage public avant l'ADR des `features` (`M4-ADR-10`).

#### 6. Observé, extrapolé, à confirmer

Observations et extrapolations, avec le point UR qui tranche chacune :
[`rest-validation.md`](../technical/rest-validation.md).

### Signatures internes proposées

Aucune signature publique ne change. Types internes :
[`rest-pipeline.md`](../technical/rest-pipeline.md) et [`state.md`](../technical/state.md).

### Conséquences

- L'ordre des erreurs suit l'observation ; le validateur connaît la nature du salon. Le verrou
  est pris deux fois par requête à portée.
- Changement visible d'un contrôle public : l'éligibilité d'`Intercept` (§ 4).
- Corrige l'ADR 0004 (amendement 04B, ordre), l'ADR 0013 (§ 1 et § 5) et l'ADR 0014 (§ 4).
- Tâches : M1-03C, PAR-ERR-03B, PAR-ERR-03G (livrées) ; PAR-ERR-03C, PAR-ERR-03D, PAR-ERR-03E ;
  `M4-ADR-10` avant M4-REST-10. Parité : aucune ligne promue.

---

## Amendement 05I — Ordre de la portée déclaré par la route

- **Statut** : Proposé
- **Date** : 2026-12-22
- **Tâche** : M1-ADR-05I (suites : PAR-ERR-03C, PAR-ERR-03D) ; la lettre suit la tâche

### Contexte

L'amendement 05C (§ 1) résout la portée avant la validation pour **toute** route sous
`/channels/{channel_id}` ou `/guilds/{guild_id}`, par extrapolation d'une route observée. Les
sondes la précisent. Sous `/channels/{channel_id}`, la forme des ID du chemin et de la query passe
**avant** la portée (UR-011, UR-014). Sous `/guilds/{guild_id}`, `PATCH /guilds/{guild_id}` juge
l'accès avant le corps, mais `POST …/channels` (UR-001, étape 9) et `PATCH …/members/{user_id}`
(UR-019) jugent le corps **avant** l'accès, et l'utilisateur du chemin de cette dernière route est
cherché avant les deux. Le préfixe ne suffit donc pas à fixer l'ordre.

### Options

*Règle* : une exception par route observée ; un critère par méthode (`POST`) ou par profil d'accès ;
**un ordre déclaré par chaque liaison, avec un critère pour les routes non observées**.
*Mécanisme* : retirer la portée de la liaison, comme les commandes de guilde ; **garder la portée
et la résoudre après le corps**.

### Décision

1. **La forme du chemin et de la query précède toujours la portée.** Sur toute route à portée, les
   ID du chemin (portée et ressources secondaires) et la query sont jugés pour leur forme avant
   toute lecture d'état. Observé sous `/channels/{channel_id}`, étendu à `/guilds/{guild_id}`.
   Leur `50035` est rendu seul, sans les erreurs du corps : hypothèse pour les deux préfixes.
   L'ordre déclaré ci-dessous ne porte donc que sur le **corps**.
2. **L'ordre entre le corps et la portée appartient à la liaison, pas au préfixe.** Une route à
   portée déclare si elle la résout avant de valider le corps (05C, § 1 : le défaut) ou après. Une
   observation de la route tranche ; la corriger ne touche que sa liaison.
3. **Corps d'abord, la portée reste.** Le pipeline valide alors le corps, **puis** résout la
   portée, toujours avant l'interception : le § 4 de 05C vaut tel quel, une portée refusée ne
   consomme pas de règle `Intercept`. *Rejeté* : retirer la portée (l'éligibilité d'`Intercept`,
   contrôle public, varierait selon un ordre que le test ne connaît pas, et une faute de seed
   serait masquée).
4. **Sous `/guilds/{guild_id}` : la guilde elle-même, accès d'abord ; ses sous-ressources, corps
   d'abord.** `/guilds/{guild_id}` garde l'ordre de 05C (observé pour `PATCH`). Toute route
   `/guilds/{guild_id}/…` valide le corps avant l'accès : observé pour une création et pour une
   modification, de profils d'accès différents ; extrapolé aux autres. *Rejetés* : le critère
   `POST` (démenti par `PATCH …/members/{user_id}`) et le critère par profil d'accès (cette route
   répond `10004` et juge pourtant le corps d'abord).
5. **Une ressource secondaire observée avant le corps est un préalable déclaré par la liaison.**
   Elle n'est pas une portée (05C, § 1) : c'est une lecture d'existence, sans accès, placée entre la
   forme du chemin et la suite. Seule une observation en crée un : l'utilisateur de `GET` et
   `PATCH …/members/{user_id}` (`10013` avant la guilde et avant le corps). Un préalable refusé ne
   consomme pas de règle `Intercept`.
6. **`/channels/{channel_id}` ne change pas d'ordre** : la portée y précède le corps, création
   comprise (observé sur `POST …/messages`, UR-011). Une portée de salon ne se diffère pas : son
   validateur a besoin du schéma du salon.

Ordre d'une tentative à portée : forme du chemin et de la query, préalable, portée (accès
d'abord), corps, portée (corps d'abord), interception, opération d'état. Aucune signature publique
ne change.

### Conséquences

- Le § 1 de 05C se lit avec ces réserves, son § 2 place la lecture d'état de la portée après le
  corps pour les routes du point 4, et la query quitte la phase 1 de son § 3 pour les routes à
  portée ; ses § 4 et § 5 sont inchangés.
- Les routes non observées du point 4 et l'extension du point 1 aux guildes restent des hypothèses,
  à confirmer par sonde (point à consigner dans `docs/user-review.md`, extension d'UR-001) ; une
  observation contraire inverse une liaison.
- Tâches : PAR-ERR-03C introduit la forme du chemin et de la query (point 1) et dépend donc de cet
  amendement ; PAR-ERR-03D, l'ordre déclaré des routes de guilde ; le préalable d'UR-019 suit
  PAR-ERR-03D (PAR-REST-07A ou une tâche qui en est détachée). Parité : aucune ligne promue.
  Consignes : [`rest-pipeline.md`](../technical/rest-pipeline.md) (« Portée ») et
  [`rest-validation.md`](../technical/rest-validation.md).
