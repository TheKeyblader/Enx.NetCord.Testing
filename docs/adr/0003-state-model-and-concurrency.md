# 0003 — Modèle d'état et concurrence

- **Statut** : Acceptée
- **Date** : 2026-11-26
- **Auteur** : agent `architect`
- **Tâches liées** : M1-ADR-03, M1-01, M1-ADR-04, M1-ADR-05, M1-ADR-06, M3-ADR-09, M3-03, M3-05

## Contexte

Un `POST` de message doit produire un seul message : le `GET` suivant le retrouve, et le dispatch
`MESSAGE_CREATE` décrit **la création**, même si le bot a déjà édité ou supprimé le message quand la
Gateway traite le dispatch. Seed, REST et interactions doivent donc écrire dans le même état. Le cache
NetCord et le journal des requêtes ne sont pas cet état.

Points de jonction publics vérifiés dans `netcord`, tag `1.0.0-beta.30` = `main` @ `bb5f4e13` :

- REST : `RestClientConfiguration.RequestHandler` (`IRestRequestHandler?`, `init`). Le handler reçoit une
  requête HTTP, pas des entités NetCord à stocker.
- Gateway : `GatewayClientConfiguration.WebSocketConnectionProvider` (`IWebSocketConnectionProvider?`,
  `init`) ; `CreateConnection()` rend un `IWebSocketConnection`.
- Interactions : `Interaction.CreateFromJson(JsonInteraction, Guild?, InteractionResponseDelegate, RestClient)`.
  Les `NetCord.JsonModels` sont des objets de transport mutables, pas des instantanés ; `JsonMessage` ne
  porte pas `timestamp` comme propriété active, que le fake doit pourtant produire
  (`MessageResponse`, `discord-api-spec` @ `65423001`).

## Options

### Option A — Dictionnaires mutables et verrou unique par fake

Un verrou protège l'opération métier entière (ex. guilde **et** rôle `@everyone`). Une lecture copie
seulement les valeurs demandées. Ni boucle de retry, ni tâche de fond obligatoire, ni version complète à
conserver. Deux lecteurs ne travaillent pas en même temps : une grande liste peut retarder un écrivain.

### Option B — Racine immuable et remplacement atomique

`ImmutableInterlocked.Update` rend les lectures et la capture d'une version peu coûteuses. Mais une écriture
modifie plusieurs index persistants, la transformation peut être répétée sur contention, la génération d'IDs
et la publication doivent en sortir et garder leur ordre, et garder les racines pour RESUME retiendrait des
entités sans rapport avec les dispatchs de la session.

### Option C — Acteur propriétaire de l'état

Un `Channel<Command>` à lecteur unique sérialise les opérations sans verrou métier. Mais même un `GET` ou
un seed attend son tour par message/réponse ; annulation, arrêt et fautes du lecteur deviennent des cas de
test du noyau ; et la file ne dit pas plus qu'un verrou lequel de deux producteurs concurrents passe d'abord.

## Décision

**Option A**, avec un canal de **notification** interne, pas un acteur. À la taille d'un scénario de bot,
copier le message concerné vaut mieux que versionner tout le serveur. Aucune option n'exige de réflexion ;
la première a le moins de mécanismes à maintenir.

**Unité atomique.** Une instance d'état par `FakeDiscord`, un verrou synchrone privé pour toutes ses
lectures et écritures. Sous verrou : vérifier les références, préparer les effets, appliquer la mutation
entière, attribuer un numéro de changement croissant et mettre ses notifications en file dans cet ordre. Un
lot est validé avant toute écriture. Échec de validation ou annulation avant commit : ni écriture visible ni
notification ; après commit, l'annulation ne retire pas l'effet. Un ID réservé peut rester inutilisé. Pas
d'`await`, de sérialisation, d'I/O, de handler utilisateur ni de dispatch dans la section critique. Les
seules dépendances injectées consultées sous verrou sont l'horloge et le générateur, synchrones, non
bloquants et sans réentrée dans le fake.

> **Exception** à « ni écriture visible ni notification » : les refus de réponse initiale gardés comme
> observation de test, sans fait ni numéro de changement
> ([ADR 0007, amendement 07B](0007-interaction-model.md#amendement-07b--éphémères-et-refus-de-réponse-dans-létat), § 5).

**Entités.** Classes internes mutables ; dictionnaires typés par `ulong` pour utilisateurs, applications,
guildes, salons, rôles et messages ; membres par `(guildId, userId)` (pas d'ID de membre inventé). Les
relations sont des IDs, pas des copies. Les parents sont créés avant leurs dépendants : identité du bot et
application, guilde avec son rôle `@everyone` (même ID, même commit), puis salons, rôles et membres, enfin
messages ; un DM n'exige pas de guilde. Un ordinal interne de création départage les créations du même
instant ; l'ordre demandé par chaque route s'applique, jamais l'ordre d'énumération d'un dictionnaire.
Aucune référence mutable, même imbriquée, ne sort du verrou : résultat de lecture, de mutation ou de seed =
valeur détachée ou ID.

**Flux des changements.** Un `StateChange` est un fait métier interne, typé par un record dérivé `sealed`,
avec un numéro global et des données immuables prises au commit (y compris les données liées nécessaires au
dispatch). Pas de couple `enum`/`object`, de cast dynamique ni de sérialisation polymorphe de cette
hiérarchie. Une mutation effective produit un ou plusieurs faits ordonnés ; un `GET` ou une opération sans
changement n'en produit pas. Un fait peut ne correspondre à **aucun** event Discord. La Gateway traduit
explicitement les faits, par intents et shard, sans relire un message devenu différent.

Le serveur Gateway est l'unique abonné interne : sans lui, ni file ni historique accumulé. À
l'abonnement, un canal FIFO non borné est installé sous verrou et alimenté sous le même verrou, sans
continuation synchrone. Un lecteur logique unique redistribue les changements aux sessions **hors** verrou
(plusieurs lecteurs se les partageraient au lieu de les diffuser). Désabonnement et fermeture de l'écrivain
sont sérialisés avec les commits. Pour une nouvelle session, la projection initiale et son dernier numéro
sont pris sous le même verrou ; la Gateway garde les faits postérieurs à cette borne pendant
l'initialisation, sans rediffuser ceux que la projection représente.

Le numéro global n'est **pas** le `s` de la Gateway. Chaque session conserve pour RESUME ses propres
dispatchs déjà filtrés et numérotés, y compris durant une déconnexion résumable, et les rejoue dans
l'ordre après le dernier `s` reçu : jamais des vues de l'état courant. Aucun instantané complet du
serveur par event. Une réponse REST réussie garantit le commit, pas l'exécution du handler Gateway du
bot ; les barrières de livraison relèvent de l'[ADR 0009](0009-gateway-fake.md).

**Temps.** Un `TimeProvider` par fake ; par défaut, un temps virtuel fixé au `2020-01-01T00:00:00Z`, sans
avance murale. Le test injecte une horloge contrôlable pour avancer temps et timers. Jamais de
`DateTime.Now`, de `UtcNow` statique ni de délai réel ; tout timer passe par ce fournisseur. Sans instant
explicite, l'horloge est lue **une fois par mutation** et cet instant UTC sert aux créations, à
l'adhésion (`joined_at`), aux éditions (`edited_timestamp`) et à l'allocation des IDs. Le fake n'émet que
les champs Discord prévus (`timestamp`, `edited_timestamp` initialement `null`), pas de champ JSON
universel `created_timestamp`.

**Snowflakes.** Le générateur par défaut est privé, neuf par fake : `id = (msDepuis2015 << 22) | compteur`
en `ulong`, les 42 bits de poids fort codant les millisecondes depuis `2015-01-01T00:00:00Z`. Les 22 bits
du compteur occupent les champs Discord worker (5), process (5) et increment (12), du poids fort au poids
faible ; ils ne désignent pas des processus réels. Le compteur repart à chaque nouvelle milliseconde
(de 1 à l'epoch, pour exclure l'ID zéro) : 4 194 304 allocations à l'instant fixe par défaut, de quoi semer
5 000 membres sans changer leur date. Ce sont des `ulong` en mémoire et des chaînes décimales invariantes
en JSON. Le verrou donne un ordre total, pas un vainqueur reproductible entre appels réellement
concurrents : un test qui en dépend les séquence.

**Contrat d'allocation.** Les IDs alloués sont non nuls, strictement croissants par fake et encodent la
milliseconde UTC demandée. La réutilisation structurelle d'un ID (`@everyone`) n'est pas une allocation.
Si la milliseconde sort de la plage de 42 bits ou recule, si le compteur est épuisé ou si un générateur
injecté viole le contrat, l'allocation lève `InvalidOperationException` avant commit : pas d'attente, pas
de passage artificiel à la milliseconde suivante, pas de réponse Discord `50035`. Ces vérifications
portent sur les **allocations**, pas sur toute insertion : un ID ou un instant fourni explicitement au
seed n'est comparé ni au dernier ID alloué ni à l'horloge. Cela permet un message vieux de 15 jours pour
tester le bulk-delete (`50034`) ou la pagination `before`, sans créer les fixtures par ordre d'âge. Le seed
décide, dans l'[ADR 0004](0004-fake-discord-public-api.md), s'il accepte ces valeurs et comment il détecte
les collisions.

## API publique proposée

Seuls les deux points d'injection sont publics ; aucun accesseur à l'état mutable ni bus d'events public.
La façade et le reste des options relèvent de l'ADR 0004.

```csharp
namespace Enx.NetCord.Testing;

/// <summary>Allocates Discord snowflakes for one fake, in strictly increasing order.</summary>
/// <remarks>
/// Each fake calls Next synchronously under its own lock, one call at a time. Do not block or reenter the fake.
/// An instance shared by multiple fakes must be thread-safe.
/// </remarks>
public interface ISnowflakeGenerator
{
    /// <summary>Returns a unique, nonzero snowflake encoding the supplied UTC millisecond.</summary>
    ulong Next(DateTimeOffset timestamp);
}

/// <summary>Configures an isolated in-memory Discord instance.</summary>
public sealed class FakeDiscordOptions
{
    /// <summary>Gets the clock to use, or null to use the fake's fixed virtual clock.</summary>
    public TimeProvider? TimeProvider { get; init; }

    /// <summary>Gets the ID source, or null to create a deterministic generator for this fake.</summary>
    public ISnowflakeGenerator? SnowflakeGenerator { get; init; }
}
```

Exemple d'usage dans un test (pseudo-code ; `WorkerOneIds` est propre au test : il n'est pas thread-safe et
suppose un seul instant et moins de 4 096 allocations) :

```csharp
sealed class WorkerOneIds : ISnowflakeGenerator
{
    private uint _increment;
    public ulong Next(DateTimeOffset timestamp) =>
        ((ulong)(timestamp.ToUnixTimeMilliseconds() - 1420070400000L) << 22)
        | (1UL << 17) | _increment++;
}

async Task CreateMessage_UsesInjectedClockAndWorker()
{
    var clock = new FakeTimeProvider(DateTimeOffset.Parse("2026-01-01T00:00:00Z"));
    await using var discord = FakeDiscord.Create(new FakeDiscordOptions
    {
        TimeProvider = clock, SnowflakeGenerator = new WorkerOneIds()
    });
    var channel = discord.Seed.Guild("Test").TextChannel("general");
    using var rest = discord.CreateRestClient();
    var sent = await rest.SendMessageAsync(channel.Id, new MessageProperties { Content = "hello" });
    var read = await rest.GetMessageAsync(channel.Id, sent.Id);
    Assert.Equal(sent.Id, read.Id);
    Assert.Equal(1UL, (read.Id >> 17) & 31UL);                   // the injected worker
    Assert.Equal(clock.GetUtcNow().ToUnixTimeMilliseconds(), (long)(read.Id >> 22) + 1420070400000L);
}
```

## Conséquences

- Un test vérifie l'état par le vrai `RestClient`. Les assertions futures consomment des projections en
  lecture seule, sans figer les classes d'entités en API.
- Le contrat du générateur est vérifié au point d'allocation, pas dans une garde commune à toutes les
  insertions.
- Coût assumé : contention sur les grandes lectures, et mémoire proportionnelle aux changements en attente si
  la Gateway est lente. Le modèle de concurrence ne change pas ; les index secondaires et les copies
  nécessaires relèvent de l'implémentation.
- La traduction erreurs/JSON relève des ADR 0005 et 0006 ; la barrière d'initialisation, la rétention par
  session et l'échec de RESUME quand l'historique manque, de l'ADR 0009. Une création suivie d'une édition ne
  modifie pas le premier dispatch.
- Détail interne (verrou, dictionnaires, faits, allocation, horloge) : [`docs/technical/state.md`](../technical/state.md).
- Parité : prépare `POST /channels/{channel_id}/messages`, `GET …/messages/{message_id}` et `MESSAGE_CREATE`.
  Aucune ligne promue ni exclue ; les preuves passent par NetCord.
