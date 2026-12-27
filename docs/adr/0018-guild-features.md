# 0018 — Fonctionnalités de guilde (`features`) : état, seed, règle par appelant

- **Statut** : Proposée
- **Date** : 2026-12-27
- **Auteur** : agent `architect`
- **Tâches liées** : M4-ADR-10, M4-REST-10 ; M1-ADR-05G, PAR-ERR-03G, PAR-REST-02C, M4-REST-04, M4-REST-05
- **Points utilisateur** (`docs/user-review.md`) : UR-010 (observé), UR-004, UR-065, UR-067 ; révisés : UR-006
  (seed des salons), UR-007 (décision 3), UR-066

> Cette ADR porte la décision. Modèle interne, ordre des refus, messages exacts et statut de chaque hypothèse :
> [`docs/technical/state.md`](../technical/state.md), « Fonctionnalités de la guilde », et
> [`docs/technical/rest-validation.md`](../technical/rest-validation.md), « Types selon les fonctionnalités de la
> guilde » ([ADR 0016](0016-documentation-governance.md)).

## Contexte

Aucune guilde du fake n'a de fonctionnalité : `features` est rendu vide partout, et le fake se comporte comme une
guilde sans `NEWS` pour la conversion texte → annonces (UR-065), tout en créant par REST un salon d'annonces, un
stage ou un salon media dans n'importe quelle guilde (UR-066, UR-007). La sonde du 2026-12-10 (UR-010, deux
guildes) contredit cette création permise :

- sans `COMMUNITY` ni `NEWS` : créer un type 5 ⇒ 400 `50035` sur `type`, créer un type 13 ⇒ 400 `50024` ;
- avec les deux : types 5 et 13 créés, conversion 0 ↔ 5 acceptée dans les deux sens ;
- dans les deux guildes : forum (15) créé, **media (16) refusé** en 400 `50024`.

Les deux fonctionnalités ont été ajoutées ensemble : l'observation ne dit pas laquelle ouvre quoi. Elle montre
aussi que Discord applique `rate_limit_per_user` à un salon d'annonces, que le seed refuse (ADR 0013, § 6).

Sources : `discord-api-docs` @ `f97af663` (`resources/guild.mdx`, « Guild Features » et « Mutable Guild
Features » ; `resources/channel.mdx`, « Modify Channel »), `discord-api-spec` @ `65423001`, `netcord` @ `92e737cb`.

- **Discord** documente une liste de fonctionnalités en chaînes majuscules (`NEWS` : « access to create
  announcement channels » ; `COMMUNITY` : « … stage channels … »), dont quatre modifiables par `PATCH
  /guilds/{guild_id}`. La liste grandit, et de vraies guildes en portent que les docs ne citent pas. Rien ne
  dit ce qui ouvre un salon media, ni la réponse d'un refus.
- **NetCord** n'a pas d'énumération : `RestGuild.Features` (donc `Guild`, dans le cache Gateway),
  `GuildPreview.Features` et `InteractionGuildReference.Features` sont des `IReadOnlyList<string>` ;
  `GuildOptions.Features` (`PATCH`) est un `IEnumerable<string>?`. Un bot écrit `guild.Features.Contains("COMMUNITY")`.

## Options

### Option A — Des chaînes, données à la guilde par le seed

`discord.Seed.Guild("Test", features: ["COMMUNITY", "NEWS"])`, puis `guild.SetFeatures(...)`. Même vocabulaire
que Discord et NetCord, ensemble ouvert. Une faute de frappe (`"COMUNITY"`) passe inaperçue, et rien ne dit au
lecteur quelles fonctionnalités changent le comportement du fake ; des constantes y remédient.

### Option B — Une énumération publique fermée

`GuildFeature.Community`. Typée et découvrable, mais la bibliothèque devrait suivre une liste que Discord étend
sans prévenir, traduire dans les deux sens, et ne saurait pas décrire une guilde qui porte une fonctionnalité
absente des docs. NetCord a choisi de ne pas la typer.

### Option C — Des gestes nommés, des fonctionnalités implicites

`guild.EnableCommunity()`, et `guild.AnnouncementChannel(...)` qui donne `NEWS` à la guilde. Lisible, mais
`Features` change sans que le test l'écrive, un seed de salon publie aussi un `GUILD_UPDATE`, et chaque
fonctionnalité demande sa méthode.

## Décision

**Option A, avec des constantes pour les fonctionnalités que le fake interprète.** Elle garde le vocabulaire que le
bot lit déjà, ne ferme pas la liste, et rien n'arrive que le test n'ait écrit.

### 1. Modèle

- Une guilde porte un **ensemble de fonctionnalités** : des chaînes de `A-Z`, `0-9` et `_`, sans doublon, gardées
  dans l'ordre où elles sont données. **Aucune par défaut** : une guilde neuve, comme celle d'UR-065.
- **Ensemble ouvert.** Tout nom bien formé est gardé et rendu. Une fonctionnalité ne change le comportement du
  fake que si une règle la lit (§ 3 aujourd'hui) ; sinon c'est une étiquette, que le bot peut lire
  (`DISCOVERABLE`, `VERIFIED`, `PARTNERED`… : § 6).
- **Une seule source pour toutes les projections** : `GET` et `PATCH /guilds/{guild_id}`, sa preview, `GET
  /users/@me/guilds`, la guilde d'une invitation, `GUILD_CREATE`, `GUILD_UPDATE` et la guilde d'une interaction
  rendent les fonctionnalités de l'état, plus jamais une liste vide en dur.
- **Pas de couplage ni de cascade.** `COMMUNITY` n'ajoute pas `NEWS` et n'exige ni salon des règles ni salon des
  mises à jour ; retirer une fonctionnalité laisse les salons qui en dépendaient. Le seed décrit un état, il ne
  rejoue pas l'écran « Activer la communauté ».

### 2. Seed : donner et changer les fonctionnalités

- **À la création** : `discord.Seed.Guild(name, …, features: […])`, dans le commit de la guilde (le
  `GUILD_CREATE` les porte).
- **Ensuite** : `guild.SetFeatures([…])` **remplace** l'ensemble, comme `SetMemberRoles` ; une liste vide les
  retire toutes. C'est le geste d'un administrateur ou de Discord (activer la communauté, un partenariat) : il
  publie un `GuildUpdated`, donc un `GUILD_UPDATE`, seulement si l'ensemble change, et n'entre pas dans le journal
  REST. Il vaut aussi pour une guilde sans le bot, où rien n'est dispatché, comme pour tout fait d'une telle guilde.
- **`GuildFeatures`** : une classe statique de constantes `string`, **une par fonctionnalité que le fake
  interprète** (`Community`, `News` aujourd'hui). L'auto-complétion montre ainsi ce qui a un effet ; chaque tâche
  qui donne un effet à une fonctionnalité ajoute sa constante.
- *Rejeté* : un préréglage « guilde Community » (il cacherait quelle fonctionnalité ouvre quoi, ce qui est
  justement l'hypothèse à confirmer) ; `AddFeature` / `RemoveFeature` (deux méthodes pour ce qu'une liste
  dit) ; une classe `SeededGuildOptions` (les réglages d'une guilde seedée sont des paramètres nommés) ;
  normaliser la casse (une faute doit se voir) ; un accesseur sur la poignée (elle ne garde aucun état, ADR 0004).

### 3. Règle par appelant

Ces contrôles valent pour l'appelant **`Bot`** (le REST), au moment de la requête, dans l'opération d'état. Ce ne
sont pas des invariants : l'appelant `Fixture` (seed, commandes de test) n'y est pas soumis, comme pour la
visibilité des guildes (amendement 04B de l'ADR 0004) et les limites d'emojis (ADR 0017, § 2).

| Geste du bot | Guilde sans la fonctionnalité | Guilde qui l'a |
| --- | --- | --- |
| Créer un salon d'annonces (5) | 400 `50035` sur `type`, `BASE_TYPE_CHOICES` (observé) | 201, avec `NEWS` |
| Créer un stage (13) | 400 `50024` (observé) | 201, avec `COMMUNITY` |
| Créer un salon media (16) | 400 `50024` | 400 `50024` : observé avec `COMMUNITY` et `NEWS` |
| Créer un forum (15), tout autre type | inchangé | inchangé |
| Convertir un salon texte en annonces | 400 `50035`, liste « (0,) » (observé) | 200, liste « (0, 5) », avec `NEWS` |
| Convertir un salon d'annonces en texte | 200 | 200 |

- **Hypothèse de séparation** : `NEWS` **seule** ouvre le type 5 (création et conversion), `COMMUNITY` **seule**
  ouvre le type 13. C'est la lecture des docs ; la sonde ne les a vues qu'ensemble.
- **Salon media** : aucune fonctionnalité que le fake connaît ne l'ouvre au bot. Ce qui l'ouvre chez Discord
  n'est ni documenté ni observé ; le fake ne l'invente pas.
- **Salon d'annonces dans une guilde sans `NEWS`** (une forme que seul le seed produit) : la règle d'UR-067 reste,
  liste « (0, 5) », retour en texte accepté et à sens unique. Avec `NEWS`, elle n'a plus cours : les deux sens.
- Cette règle **révise** le dernier point du § 5 de l'ADR 0013, la décision 3 d'UR-007 (« aucune guilde n'exige
  `NEWS` ou Community pour un salon d'annonces ou stage ») et celle d'UR-066 (création permise sans la
  fonctionnalité), toutes deux validées avant l'observation. Elle précise le § 5 de l'amendement 05C de l'ADR
  0005 : « aucune guilde du fake n'a `NEWS` » devient « une guilde a `NEWS` si le test la lui donne ».

### 4. Seed des salons

- **`AnnouncementChannel` et `StageChannel` restent permissifs** : ils ne demandent aucune fonctionnalité et
  n'en ajoutent aucune. Le seed est un geste de fixture (ADR 0013, § 6), et aucun test existant ne change.
  *Rejeté* : refuser (casserait tout test qui sème un de ces salons, pour une forme que le fake sait porter) ;
  ajouter la fonctionnalité en silence (option C). Un test dont le **bot** crée ensuite un tel salon donne la
  fonctionnalité à la guilde.
- **`Slowmode` vaut pour un salon d'annonces**, puisque Discord l'applique (UR-010). Seule une catégorie n'a pas
  de slowmode.
- **`MediaChannel`** entre dans le seed, sur la guilde et sur une catégorie, avec la poignée et les options d'un
  forum. L'annuaire (14) reste hors du seed.
- **Ces deux points révisent le § 6 de l'ADR 0013 et UR-006**, validé le 2026-11-28 : la ligne `Slowmode` de la
  table des options (« Annonces » passe à « oui ») et « Hors du seed : media et annuaire », qui devient
  « annuaire ». Le reste d'UR-006 tient (poignées, parent lu dans l'appel, une classe d'options). La raison du
  second : l'ADR 0013 écartait le salon media du seed parce qu'il se créait par `CreateGuildChannelAsync` ; le
  REST refusant désormais le type 16 dans toute guilde (§ 3), le seed est la seule porte d'un type que le bot
  rencontre dans de vraies guildes, comme un sticker Lottie (ADR 0017, § 2). *Rejeté* : garder la création
  permise par REST, contre l'observation ; laisser le type inatteignable hors des tests d'état.
- **Nom** : `MediaChannel`, d'après le terme de Discord (`GUILD_MEDIA`, « media channel »), comme
  `AnnouncementChannel` et `StageChannel` ; `MediaForumGuildChannel` est le nom de la classe de NetCord, que la
  doc XML cite.

### 5. Migration

Rien ne change pour une guilde sans fonctionnalité, sauf la création par REST : un test dont le bot crée un salon
d'annonces ou un stage donne `NEWS` ou `COMMUNITY` à sa guilde ; un test qui créait un salon media par REST le
sème. Les seeds, les conversions et les lectures gardent leur comportement. `DiscordSeed.Guild` gagne un
paramètre facultatif en dernière position : compatible à la source, à recompiler.

### 6. Hors périmètre

Aucun de ces points ne demande de nouvelle ADR : chacun est une règle de l'appelant `Bot` qui lit les
fonctionnalités, plus une constante.

- **`50074`** (supprimer le salon des règles ou des mises à jour d'une guilde `COMMUNITY`) et `50086` : M4-REST-10B.
- **`ROLE_ICONS`, `ENHANCED_ROLE_COLORS`** : M4-REST-10C, après une sonde, la réponse de Discord n'étant pas
  documentée. D'ici là le fake reste **permissif** (UR-007) : icône et couleurs de rôle acceptées partout.
- **Sticker Lottie** d'une guilde `VERIFIED` ou `PARTNERED` : à l'inverse, **refusé** par REST dans toute guilde
  (ADR 0017, § 2) ; ces deux noms restent des étiquettes jusqu'à M4-REST-10C, qui les fera lire.
- **`features` dans `PATCH /guilds/{guild_id}`** (les quatre modifiables) : toujours validé puis ignoré ;
  M4-REST-10D, après une sonde (liste complète ou différence, sort d'une fonctionnalité non modifiable).
- **`DISCOVERABLE`** : une étiquette sans effet. La preview d'une guilde dont le bot n'est pas membre reste
  refusée (404 `10004`), qu'elle la porte ou non : **écart connu avec Discord**, dont `guild.mdx` rend la preview
  d'une guilde *discoverable* à un non-membre ; M4-REST-10D, avec les autres fonctionnalités modifiables.
- **Paliers de boost** et ce qu'ils ouvrent (plafond de bitrate, emplacements, `MORE_STICKERS`, bannière
  animée) : aucun `premium_tier` n'est modélisé ; pas de tâche.
- Écran d'accueil, onboarding, découverte, vérification des membres : avec leurs routes.

### Hypothèses à confirmer

Séparation de `NEWS` et `COMMUNITY`, rang du refus du type 5 parmi les autres refus, ce qui ouvre un salon
media : liste, statut et point UR dans [`rest-validation.md`](../technical/rest-validation.md). En corriger une
revient à changer quelle fonctionnalité une règle lit, sans toucher au modèle du § 1.

## API publique proposée

```csharp
namespace Enx.NetCord.Testing;

/// <summary>Names of the guild features that change what the fake accepts from the bot.</summary>
/// <remarks>A guild can be given any other feature name: it is stored and returned, and changes nothing.</remarks>
public static class GuildFeatures
{
    /// <summary>COMMUNITY: the bot can create stage channels. Give both it and NEWS to describe a typical Community guild.</summary>
    public const string Community = "COMMUNITY";

    /// <summary>NEWS: the bot can create announcement channels and convert a text channel into one.</summary>
    public const string News = "NEWS";
}

// DiscordSeed — one more optional parameter
/// <param name="features">The features of the guild, as Discord writes them (<see cref="GuildFeatures"/>), or null for none.</param>
public SeededGuild Guild(
    string name, ulong? id = null, bool withBot = true, ulong? ownerId = null, IEnumerable<string>? features = null);

// SeededGuild
/// <summary>Replaces the features of the guild, as an administrator or Discord would; an empty list removes them all.</summary>
/// <remarks>Existing channels stay. The Gateway sends GUILD_UPDATE only if the set changes; no REST request is recorded.</remarks>
public void SetFeatures(IEnumerable<string> features);

/// <summary>Creates a media channel (NetCord's MediaForumGuildChannel) outside any category and returns its handle.</summary>
/// <remarks>The seed is the only way to get one: the bot cannot create a media channel through REST, in any guild.</remarks>
public SeededForumChannel MediaChannel(string name, ulong? id = null, SeededChannelOptions? options = null);

// SeededCategory: MediaChannel, same signature.
// AnnouncementChannel (SeededGuild, SeededCategory): signature unchanged, SeededChannelOptions.Slowmode now applies;
// neither it nor StageChannel needs or adds a feature.
```

Exceptions : `ArgumentNullException` (`features` nul pour `SetFeatures`), `ArgumentException` (un nom nul, vide
ou qui n'est pas fait de `A-Z`, `0-9` et `_`), `ObjectDisposedException`, `InvalidOperationException` (guilde
disparue) ; celles de `Guild` et des salons ne changent pas. Un doublon compte une fois.

Exemple d'usage dans un test (pseudo-code) :

```csharp
async Task CreateGuildChannel_Announcement_NeedsTheNewsFeature()
{
    await using var discord = FakeDiscord.Create();
    var plain = discord.Seed.Guild("Plain");
    var community = discord.Seed.Guild("Community", features: [GuildFeatures.Community, GuildFeatures.News]);
    using var rest = discord.CreateRestClient();

    var refused = await Assert.ThrowsAsync<RestException>(
        () => rest.CreateGuildChannelAsync(plain.Id, new("news", ChannelType.AnnouncementGuildChannel)));
    Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
    Assert.Equal(50035, refused.Error!.Code);

    Assert.IsType<AnnouncementGuildChannel>(
        await rest.CreateGuildChannelAsync(community.Id, new("news", ChannelType.AnnouncementGuildChannel)));
    Assert.Equal(["COMMUNITY", "NEWS"], (await rest.GetGuildAsync(community.Id)).Features);

    plain.AnnouncementChannel("legacy", options: new() { Slowmode = 30 });   // the seed asks for no feature
    var gallery = plain.MediaChannel("gallery");                             // nor does a media channel
    var general = plain.TextChannel("general");

    plain.SetFeatures([GuildFeatures.News]);                                 // an administrator's gesture: GUILD_UPDATE
    await rest.ModifyGuildChannelAsync(general.Id, o => o.ChannelType = ChannelType.AnnouncementGuildChannel);
}
```

## Conséquences

- **Positif.** Le bot lit enfin des `Features` réelles, par les mêmes types NetCord. La création des types 5, 13
  et 16 suit l'observation ; la conversion 0 ↔ 5 devient testable par REST dans les deux sens. Un seul endroit de
  l'état dit ce qu'une fonctionnalité ouvre, et les contrôles suivants (§ 6) s'y ajoutent sans décision de plus.
  Un type public, deux méthodes de seed et un paramètre de plus ; aucun type NetCord hérité, aucune dépendance.
- **Négatif.** Changement de comportement pour un test dont le bot crée par REST un salon d'annonces, un stage ou
  un salon media dans une guilde sans fonctionnalité (§ 5). Les chaînes ne protègent d'une faute de frappe que
  par leur forme et par les constantes. Le seed peut décrire une guilde que Discord n'a pas (un salon d'annonces
  sans `NEWS`, `COMMUNITY` sans salon des règles), où la règle d'UR-067 reste un choix du fake. La séparation
  de `NEWS` et `COMMUNITY` est une hypothèse. Un cinquième paramètre facultatif sur `Guild` : un sixième réglage
  demanderait une classe d'options.
- **AOT, déterminisme.** Rien de nouveau : des chaînes dans des DTO déjà source-generated ; ni horloge ni ID.
- **Parité.** Prépare, sans les promouvoir : `rest.md`, `POST /guilds/{guild_id}/channels`, `PATCH
  /channels/{channel_id}`, `GET` et `PATCH /guilds/{guild_id}`, sa preview, `GET /users/@me/guilds`, les routes
  d'invitation ; `gateway.md`, `GUILD_CREATE`, `GUILD_UPDATE` ; `interactions.md`, le champ `guild` ;
  `errors.md`, `50024`, `50035`. Aucun ➖ ajouté.
- **Tâches.** M4-REST-10, resserrée : fonctionnalités dans l'état, seed, projections, règle du § 3, `Slowmode`
  et `MediaChannel` du § 4, migration des tests. À créer : M4-REST-10B, M4-REST-10C, M4-REST-10D (§ 6), les
  scénarios de sonde des hypothèses, et le guide des recettes (`docs-writer`).
