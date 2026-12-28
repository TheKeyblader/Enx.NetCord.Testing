# 0020 — Fils : modèle, membres, archivage, seed, dispatchs `THREAD_*`

- **Statut** : Proposée
- **Date** : 2026-12-28
- **Auteur** : agent `architect`
- **Tâches liées** : M4-ADR-20 ; M4-REST-01 (découpée en M4-REST-01A à 01G), PAR-REST-10, PAR-REST-12 ; M4-REST-05A à
  05E, M1-REST-03C, M4-REST-02
- **Points utilisateur** (`docs/user-review.md`) : UR-017, UR-023 (observés), UR-186, UR-187 ; à attribuer : API de seed,
  archivage sans déclencheur public, message de départ projeté, hypothèses à sonder

> Cette ADR porte la décision. Modèle interne, opérations, ordre des refus, messages, table des permissions par route et
> statut de chaque hypothèse : [`state.md`](../technical/state.md), « Fils », [`rest-validation.md`](../technical/rest-validation.md),
> « Fils », et [`gateway.md`](../technical/gateway.md), « Fils » ([ADR 0016](0016-documentation-governance.md)).

## Contexte

Le fake n'a aucun fil. Les types 10, 11 et 12 ne sont pas dans l'état, les onze routes de fils que NetCord appelle ne
sont pas liées, `GUILD_CREATE.threads` est vide, un forum n'a ni tags ni posts (`available_tags`, `flags` et
`default_reaction_emoji` sont validés puis ignorés), et un webhook exécuté avec `thread_id` répond `10003`, avec
`thread_name` lève `NotSupportedException`. L'ADR 0013 a prévu la place : « une ligne de traits et un bloc `Thread` ».

Sources : `discord-api-docs` @ `f97af663` (`topics/threads.mdx`, `resources/channel.mdx`, `events/gateway-events.mdx`,
`resources/message.mdx`, `resources/webhook.mdx`), `discord-api-spec` @ `1d9e9cc2`, `netcord` @ `92e737cb`.

- **Discord** décrit un fil comme un salon : mêmes routes de messages, de pins, de réactions, mêmes `PATCH` et `DELETE`.
  Il lui ajoute un propriétaire, des métadonnées, des membres explicites, des compteurs et des events propres. Il ne dit
  ni l'ordre de ces events, ni la plupart des codes de refus, et se contredit sur les membres d'un fil archivé
  (`channel.mdx` les refuse, `threads.mdx` les accepte : PAR-REST-12).
- **NetCord** lit un fil comme un `JsonChannel`, tient les fils **actifs** d'une guilde dans son cache (d'après
  `threads` de `GUILD_CREATE` et les `THREAD_*`) et en retire un fil dès qu'un `THREAD_UPDATE` le dit archivé.
- **Une observation** : le message de départ d'un fil créé d'un message (type 21) se lit dans le fil et ne se supprime
  pas, ni seul (403 `50021`) ni dans un lot (UR-023).

## Options

Où vit un fil dans l'état :

### Option A — Un fil est un salon de l'état, rangé à part dans sa guilde

Même entité, même dictionnaire, un bloc `Thread` en plus. Tout ce qui prend un salon à messages (messages, pins,
réactions, saisie, réponses d'interaction, retrait par la fonction unique) vaut pour un fil. Le prix : chaque endroit
qui énumère « les salons d'une guilde » doit dire s'il compte les fils.

### Option B — Une entité et un dictionnaire de fils

Les fils ne se mêlent à aucune liste de salons. Mais chaque opération de message, de pin et de réaction doit résoudre
« salon ou fil », l'instantané, le DTO et la portée de route se dédoublent, et la suppression d'un fil devient une
seconde fonction de retrait, ce que l'amendement 07B de l'ADR 0007 interdit.

### Option C — Un fil est une liste de messages de son parent

Pas d'entité : les messages du fil dans l'index du parent. Un fil a pourtant son `last_message_id`, ses pins, son
slowmode, ses membres ; chaque lecture du parent devrait les trier.

## Décision

**Option A.** Un fil est un salon : l'ADR 0013 l'annonçait, et c'est la lecture de Discord et de NetCord.

### 1. Modèle

- **Types.** 10 (fil d'annonces), 11 (fil public) et 12 (fil privé) entrent dans l'énumération des salons, avec une
  famille `Thread` : salon à messages, slowmode, ni `topic`, ni position, ni overwrite, ni invitation, ni webhook.
- **Bloc `Thread`**, présent si et seulement si le type est un fil : propriétaire, métadonnées, membres, compteurs, tags
  appliqués, instant de la dernière activité. `parent_id` est le salon où le fil est né : texte, annonces, forum, media.
- **Rangé à part.** La guilde tient ses fils hors de la liste de ses salons : un fil ne compte pas dans les 500 salons,
  ne figure ni dans `GET /guilds/{guild_id}/channels`, ni dans `channels` de `GUILD_CREATE`, et n'est ni parent ni cible
  d'un réglage de guilde. La purge d'un ban, elle, parcourt les fils. Fils actifs non plafonnés (`160006`, `160007`).
- **Compteurs.** `message_count` suit les messages du fil, premier message exclu, et baisse à la suppression ;
  `total_message_sent` ne baisse jamais ; `member_count` s'arrête à 50. Aucun fait pour eux (`threads.mdx`).
- **Schéma de route.** Un fil est un quatrième schéma de salon (amendement 05C de l'ADR 0005) : `PATCH
  /channels/{channel_id}` y lit le corps d'un fil, et la portée dit qu'un salon est un fil, ce qui ne change jamais.

### 2. Création

| Route | Dans | Fil créé | En plus |
| --- | --- | --- | --- |
| `POST /channels/{channel_id}/messages/{message_id}/threads` | texte, annonces | 11, ou 10 en annonces ; **l'ID du message** | le message prend `HAS_THREAD` et rend `thread` ; un seul fil par message (`160004`) |
| `POST /channels/{channel_id}/threads` | texte, annonces | `type` du corps, 12 par défaut (docs) ; 12 en texte seulement | fil public : message système 18 dans le parent |
| la même, corps `name` + `message` | forum, media | 11 | premier message, dans le fil, **de même ID que lui** (§ 7) |

- Le créateur devient membre du fil (§ 3). La durée d'archivage et le slowmode non envoyés viennent des valeurs par
  défaut du parent, sinon 1440 et 0.
- **Message de départ (type 21) : projeté, pas stocké.** L'état le rend en tête des messages d'un fil créé d'un message ;
  il se lit et refuse toute écriture. Raison : il porte l'ID du message d'origine, et un ID de message est unique dans
  l'état.
- **Message système 18** (`THREAD_CREATED`) : stocké dans le parent, pour un fil public seulement (cas : `state.md`).
- Faits : `ThreadCreated`, `ThreadMembersUpdated` du créateur, puis ceux des messages touchés.

### 3. Membres

- Un membre de fil est `(utilisateur, instant d'arrivée, flags)`, 1 000 au plus (`30033`). Y entrent : le créateur,
  l'auteur d'un message envoyé dans le fil (hors webhook et réponse d'interaction), et qui les routes ajoutent.
  Mentionner quelqu'un ne l'ajoute pas : écart connu, noté dans la parité.
- Six routes `…/thread-members`. Un ajout ou un retrait sans effet répond 204 sans fait. Les quatre écritures valent
  sur un fil archivé, **qui le reste** (`threads.mdx`, contre `channel.mdx` : hypothèse).
- Toute arrivée et tout départ publie `ThreadMembersUpdated` (ajoutés avec leur adhésion de guilde, retirés,
  `member_count`), celle du créateur comprise (`gateway-events.mdx` : « anyone is added to or removed from a thread »).
- **Messages système 1 et 2** (`RECIPIENT_ADD`, `RECIPIENT_REMOVE`) : créés dans le fil quand quelqu'un y est ajouté ou
  en est retiré **par un autre** (`threads.mdx`, « New Message Types »), jamais quand il entre ou sort de lui-même.

### 4. Accès et permissions

Rien de l'[ADR 0019](0019-permissions.md) n'est redécidé : un fil lit les overwrites de son parent, et l'appelant
`Fixture` n'est jamais jugé.

- **Fil vu** : son parent est vu (ADR 0019, § 2) et, pour un fil privé, le bot en est membre ou a `MANAGE_THREADS`. Un
  fil non vu répond 403 `50001` sur toutes ses routes et sort des listes.
- **`SEND_MESSAGES_IN_THREADS`** : la substitution est dans la fonction de calcul, sur la valeur **appliquée**. Dans un
  fil, `SEND_MESSAGES` y prend la valeur de `SEND_MESSAGES_IN_THREADS` avant le retrait des permissions implicites, qui
  en dépendent donc (`MENTION_EVERYONE`, `ATTACH_FILES`…). Les valeurs **rendues** (`app_permissions`,
  `member.permissions`) restent celles du parent ; aucune liaison de message ne change (M1-REST-03C).
- **Permissions des routes de fils** : celles des docs, route par route dans `rest-validation.md`. Une liaison déclare
  une seule permission (ADR 0019, § 2). `POST /channels/{channel_id}/threads` crée trois sortes de fils (public :
  `CREATE_PUBLIC_THREADS` ; privé : `CREATE_PRIVATE_THREADS` ; post : `SEND_MESSAGES`) : elle ne déclare rien, l'opération
  d'état juge, et son `50013` **suit le corps**. `PATCH` et `DELETE /channels/{channel_id}` déclarent **par schéma** de
  salon : `MANAGE_CHANNELS` pour un salon, et pour un fil `MANAGE_THREADS` au `DELETE`, rien au `PATCH`, jugé champ par
  champ. Cette déclaration par schéma n'existe pas encore : le lot 01A l'ajoute à la portée de route.

### 5. Archivage et verrou

- **`archive_timestamp`** change à la création, à l'archivage, au désarchivage et quand la durée change. Celui d'un
  archivage est à la seconde et strictement croissant par parent, pour la pagination de NetCord, comme `pinned_at`.
- **Fil archivé.** Lire reste permis, comme supprimer un message, retirer une réaction et gérer les membres. Modifier un
  message, réagir et épingler répondent 400 `50083`. **Envoyer un message désarchive** d'abord le fil (PAR-REST-12).
- **Fil verrouillé.** Sans `MANAGE_THREADS`, le bot n'y envoie ni ne modifie de message, ne change ni son nom ni ses
  tags, et ne le désarchive pas : 403 `160005`. Avec, rien ne lui est refusé.
- **Fil archivé et verrouillé.** Sans `MANAGE_THREADS`, supprimer un message ou un lot et retirer une réaction sont
  refusés aussi (`threads.mdx`, « Locked Threads » : permis seulement dans un fil actif) ; le code est une hypothèse.
- **`PATCH` d'un fil** (PAR-REST-10) : permissions par champ, `SEND_MESSAGES_IN_THREADS` pour désarchiver ; table dans
  `rest-validation.md`. Tout `PATCH` accepté publie `ThreadUpdated`.
- **Archivage automatique, sans minuteur.** L'échéance d'un fil actif est sa dernière activité (création, message,
  désarchivage, changement de durée) plus `auto_archive_duration`, sur l'horloge de l'état. Elle est jugée
  **paresseusement** : toute opération d'état qui rend un fil ou en dépend, projection d'une session Gateway comprise,
  archive d'abord les fils échus, à leur échéance (mise à la seconde et croissante par parent, comme tout archivage :
  T35), avec un `ThreadUpdated` chacun, même si elle est ensuite refusée.
  Avec l'horloge par défaut, figée, rien ne s'archive seul ; un fil épinglé d'un forum non plus.
- *Rejetés* : un minuteur sur `TimeProvider.CreateTimer` (inerte avec l'horloge par défaut, et un rappel sur le thread
  du test qui prendrait le verrou de l'état ; ADR 0009, § 4) ; une expiration sans fait, comme les invitations (NetCord
  ne retire un fil de son cache que sur `THREAD_UPDATE`) ; un déclenchement par `Gateway.FlushAsync` (une barrière
  attend les faits, elle n'en produit pas ; et la passe paresseuse resterait nécessaire aux tests sans Gateway, soit deux
  règles) ; une échéance au moment de la passe (l'ordre des listes archivées en dépendrait).

### 6. Suppression

- `DELETE /channels/{thread_id}` : le fil part par la fonction unique de retrait de salon, avec ses messages ; fait
  `ThreadDeleted`. Le message d'origine garde `HAS_THREAD` et cesse de rendre `thread`, sans fait. Une interaction dont
  le fil a disparu suit les règles d'un salon disparu (amendement 07B de l'ADR 0007, § 3).
- **Parent supprimé** : tous ses fils, actifs et archivés, partent dans le même commit, avant lui, **sans fait par
  fil**, comme les messages d'un salon supprimé (observé pour eux, UR-008 ; hypothèse pour les fils).
- **Message d'origine supprimé** : le fil reste (« orphaned »). **Premier message d'un post supprimé** : le post reste.

### 7. Forums et media

- **Tags.** Un forum ou un media porte `available_tags`, 20 au plus, que le `PATCH` du salon remplace ; un tag retiré
  sort des fils qui le portaient. `default_reaction_emoji` et le drapeau `REQUIRE_TAG` sont stockés et rendus ;
  `default_tag_setting`, que NetCord ne lit pas, reste ignoré.
- **Post.** Un fil de type 11 et son premier message, de même ID, dans le fil. `applied_tags` : 5 au plus, tous du
  forum (`10087`), un au moins sous `REQUIRE_TAG` (`40067`), un tag `moderated` seulement avec `MANAGE_THREADS`.
- **`PINNED`** : posé par le `PATCH` du fil (`flags`), un seul post épinglé par forum (`30047`) ; archiver le retire.

### 8. Gateway

- Quatre faits, quatre traductions (`GUILDS`) : `ThreadCreated` ⇒ `THREAD_CREATE` ; `ThreadUpdated` ⇒ `THREAD_UPDATE`,
  suivi du `THREAD_MEMBER_UPDATE` du bot à un désarchivage (ordre documenté) ; `ThreadDeleted` ⇒ `THREAD_DELETE` ;
  `ThreadMembersUpdated` ⇒ `THREAD_MEMBERS_UPDATE`, précédé d'un `THREAD_CREATE` quand le bot est ajouté à un fil qui
  existait. Payloads : `gateway.md`.
- **`THREAD_MEMBERS_UPDATE`** dépend des intents de la session : avec `GUILD_MEMBERS`, tous les ajoutés et tous les
  retirés ; sans, seulement si le bot est concerné, et le `d` ne nomme que lui.
- **`GUILD_CREATE.threads`** : les fils actifs de la guilde, avec `member` quand le bot en est membre.
- Les events de messages, de réactions, de pins et de saisie d'un fil sont ceux d'un salon : rien de propre.
- **Reporté à M4-REST-01G**, après M4-REST-05E : le silence des fils non vus (parent non vu, fil privé sans le bot ni
  `MANAGE_THREADS`) et `THREAD_LIST_SYNC` quand le bot gagne la vue d'un salon. **Exception documentée**, que ce silence
  ne couvre pas : le `THREAD_MEMBERS_UPDATE` qui retire le bot d'un fil part toujours. D'ici 01G, la Gateway envoie tous
  les fils : écart connu, le même que celui des salons non vus (ADR 0019, § 7).

### 9. Webhooks et interactions

- **`thread_id`** d'une exécution de webhook : un fil dont le parent est le salon du webhook (sinon `10003`) ; le
  message y est créé, et un fil archivé est désarchivé d'abord. Sur la lecture, la modification et la suppression d'un
  message de webhook, il désigne le fil où le chercher. Routes à jeton : aucune permission (ADR 0019, § 2).
- **`thread_name`** en forum ou media : crée un post (§ 7) dont le propriétaire est le webhook, avec `applied_tags` du
  corps ; `REQUIRE_TAG` s'y applique, aucune permission n'y est jugée. `NotSupportedException` disparaît.
- **Interaction dans un fil** : un fil est un lieu valide pour toute requête de `discord.Interactions` ; les réponses
  et followups sont des messages du fil. Dans un fil **archivé**, la requête lève `InvalidOperationException` : Discord
  n'y laisse pas utiliser une commande.

### 10. Seed

Une poignée `SeededThread`, rendue par quatre gestes de création ; elle porte les gestes de messages d'un salon texte et
ceux d'un fil : membres, archivage. Appelant `Fixture` : ni permission ni journal REST ; les faits des § 2 à § 6. Un
membre du seed entre ou sort **de lui-même** : pas de message système 1 ou 2. Un geste sans effet lève (amendement 04G
de l'ADR 0004). *Rejetés* : `SeededTextChannel` comme poignée d'un fil (des fils de fils) ; un geste unique à `type`
(des refus que des noms distincts évitent) ; `RequireTag` et l'emoji d'un tag (le `PATCH` du forum y pourvoit).

### 11. Lots

| ID | Agent | Contenu | Dépend de |
| --- | --- | --- | --- |
| M4-REST-01A | rest-implementer | § 1 et § 2 sans les forums : types, traits, bloc, rangement, schéma de route ; les deux créations en texte et annonces, `HAS_THREAD` et `thread` du message, message 18, message de départ projeté ; `GET` d'un fil, messages dans un fil et compteurs, purge d'un ban ; § 6, avec la déclaration par schéma et `MANAGE_THREADS` du `DELETE` ; fil vu et substitution (§ 4) ; seed `Thread`, `PrivateThread`, `ThreadFromMessage`, gestes de messages ; faits `ThreadCreated`, `ThreadMembersUpdated` (créateur), `ThreadDeleted` | M4-ADR-20, M4-REST-05A, 05B, 05C, 05D, M1-REST-03C |
| M4-REST-01B | rest-implementer | § 3 : six routes de membres, auteur qui rejoint, messages système 1 et 2, `30033`, seed `AddMember` et `RemoveMember` | 01A |
| M4-REST-01C | rest-implementer | § 5 : `PATCH` d'un fil, `50083`, `160005`, fil archivé et verrouillé, désarchivage à l'envoi, passe paresseuse ; `GET /guilds/{guild_id}/threads/active`, les deux listes archivées, les fils actifs dans la projection d'une guilde ; seed `Archive`, `Unarchive`, options ; fait `ThreadUpdated`. Absorbe la part « fils » de PAR-REST-10 et de PAR-REST-12 | 01B |
| M4-REST-01D | rest-implementer | § 7 : tags et drapeaux du forum, post (multipart), `applied_tags`, `PINNED` ; seed `Tag` et `Post` | 01C |
| M4-REST-01E | gateway-implementer | § 8, sauf le reporté : traduction des quatre faits, `threads` de `GUILD_CREATE`, forme de `THREAD_MEMBERS_UPDATE` par intents ; rien dans `State/` | 01C |
| M4-REST-01F | interactions-implementer | § 9 : `thread_id` et `thread_name` des webhooks, interactions dans un fil | 01D |
| M4-REST-01G | gateway-implementer | § 8, reporté : fils non vus et leur exception, `THREAD_LIST_SYNC` | 01E, M4-REST-05E |

01A passe **après** M4-REST-05B, 05C, 05D et M1-REST-03C : ils écrivent dans les fichiers qu'il change (routes et
suppression de salon, portées de route, opérations de messages, de réactions, de webhooks, purge d'un ban). 01A à 01D
se suivent. 01E peut courir avec 01D, 01F avec 01E ou 01G : leurs fichiers ne se recouvrent pas.

**Hypothèses à confirmer** : T1 à T35 dans [`rest-validation.md`](../technical/rest-validation.md), « Fils » (ordres
d'events, codes et statuts des refus, permissions de `invitable`, `flags` et `applied_tags` au `PATCH` : celles des
autres champs sont documentées). En corriger une change une ligne de table, pas le modèle.

## API publique proposée

```csharp
// SeededTextChannel (text and announcement channels)
/// <summary>Creates a public thread that is not started from a message (type 11, or 10 in an announcement channel).</summary>
/// <remarks>The owner, a member of the guild, joins it. The Gateway sends THREAD_CREATE; no REST request is recorded.</remarks>
public SeededThread Thread(string name, ulong ownerId, ulong? id = null, SeededThreadOptions? options = null);
/// <summary>Creates a private thread (type 12). Text channels only.</summary>
public SeededThread PrivateThread(string name, ulong ownerId, ulong? id = null, SeededThreadOptions? options = null);
/// <summary>Starts a thread from a message of this channel; the thread takes the ID of the message.</summary>
public SeededThread ThreadFromMessage(ulong messageId, string name, ulong ownerId, SeededThreadOptions? options = null);

// SeededForumChannel (forum and media channels)
/// <summary>Adds a tag to the available tags of this channel and returns its ID.</summary>
public ulong Tag(string name, ulong? id = null, bool moderated = false);
/// <summary>Creates a post: a thread and its first message, which share one ID.</summary>
public SeededThread Post(string name, string content, ulong authorId, ulong? id = null, SeededThreadOptions? options = null);

/// <summary>A thread created through the seed. Carries the message gestures of a text channel.</summary>
public sealed class SeededThread
{
    /// <summary>Gets the thread ID; for a post, also the ID of its first message.</summary>
    public ulong Id { get; }
    // Message, Reaction, Pin, Typing, EditMessage, DeleteMessage, RemoveReaction: the signatures of SeededTextChannel.

    /// <summary>Makes a member of the guild join the thread on their own: no "added to the thread" system message.</summary>
    /// <remarks>A seed convenience in a private thread, which Discord only lets a member enter when invited, moderators aside.</remarks>
    public void AddMember(ulong userId);
    /// <summary>Makes a member leave the thread on their own: no "removed from the thread" system message.</summary>
    public void RemoveMember(ulong userId);
    /// <summary>Archives the thread now, as a moderator would or as Discord does after inactivity.</summary>
    /// <param name="locked">The lock of the thread afterwards: when locked, only a member with MANAGE_THREADS reopens it.</param>
    public void Archive(bool locked = false);
    /// <summary>Reopens an archived thread. Called without argument, it also unlocks a thread that is active and locked.</summary>
    /// <param name="locked">The lock of the thread afterwards; <see langword="true"/> also locks a thread that is active.</param>
    public void Unarchive(bool locked = false);
}

/// <summary>Optional settings of a seeded thread.</summary>
public sealed class SeededThreadOptions
{
    /// <summary>Gets the minutes of inactivity before archiving: 60, 1440, 4320 or 10080. Defaults to the parent's.</summary>
    /// <remarks>
    /// Archiving is lazy. Once the clock passes the deadline, the thread is archived by the next operation that involves a thread of
    /// its guild (a request on a thread, a list of threads, a new Gateway session); no THREAD_UPDATE is sent before. The default clock
    /// is frozen: nothing is archived unless the test advances it. To archive at once, call <see cref="SeededThread.Archive"/>.
    /// </remarks>
    public int? AutoArchiveDuration { get; init; }
    /// <summary>Gets the slowmode of the thread, in seconds (0 to 21600). <see langword="null"/> takes the parent's default.</summary>
    public int? Slowmode { get; init; }
    /// <summary>Gets whether the thread is created archived.</summary>
    public bool Archived { get; init; }
    /// <summary>Gets whether the thread is created locked.</summary>
    public bool Locked { get; init; }
    /// <summary>Gets whether members without MANAGE_THREADS may add others. Private threads only; true by default.</summary>
    public bool Invitable { get; init; } = true;
    /// <summary>Gets the tags applied to a post: at most five, all of the forum. Posts only.</summary>
    public IEnumerable<ulong>? AppliedTagIds { get; init; }
}
```

Exceptions : `ArgumentException` et ses dérivées avant toute écriture, `InvalidOperationException` pour un refus de
l'état ou un geste sans effet : le geste n'écrit rien, mais la passe d'archivage qui le précède a pu archiver des fils
échus (§ 5) ; liste dans `state.md`, « Fils », « Seed ».

Exemple d'usage dans un test (pseudo-code) :

```csharp
async Task ThreadsAndPosts_OpenedByOthers_AreReadAndReopenedByTheBot()    // needs M4-REST-01A to 01D
{
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test");
    var (alice, bob) = (guild.Member("alice"), guild.Member("bob"));
    var general = guild.TextChannel("general");
    var question = general.Message("How do I…?", alice);
    var staff = general.PrivateThread("staff", alice, options: new() { Invitable = false });
    staff.AddMember(bob);                                                 // seed convenience: on Discord, bob is invited
    var old = general.Thread("old news", alice);
    old.Archive();                                                        // or options: new() { Archived = true }
    var forum = guild.ForumChannel("support");                            // the forum part needs M4-REST-01D
    var bug = forum.Tag("bug");
    var post = forum.Post("It crashes", "Steps: …", alice, options: new() { AppliedTagIds = [bug] });
    using var rest = discord.CreateRestClient();

    var help = await rest.CreateGuildThreadAsync(general.Id, question, new("help"));
    await rest.SendMessageAsync(old.Id, "Still relevant?");               // sending reopens an archived thread

    Assert.Equal(question, help.Id);                                      // one ID for the message and its thread
    Assert.False(((GuildThread)await rest.GetChannelAsync(old.Id)).Metadata.Archived);
    Assert.Equal(2, ((GuildThread)await rest.GetChannelAsync(staff.Id)).UserCount);   // the bot is an administrator
    Assert.Equal(4, (await rest.GetActiveGuildThreadsAsync(guild.Id)).Count);         // staff, old, help and the post
    Assert.Equal("Steps: …", (await rest.GetMessageAsync(post.Id, post.Id)).Content); // one ID for the post and its message
    Assert.Equal([bug], ((PublicGuildThread)await rest.GetChannelAsync(post.Id)).AppliedTags);   // type 11: PublicGuildThread
}
```

## Conséquences

- **Positif.** Un fil se teste comme un salon : les routes de messages, de pins et de réactions, les réponses
  d'interaction et le retrait unique valent sans code propre. Le seed met en scène le cas courant (un tiers ouvre un
  fil, un post de forum, un fil archivé) en une ligne. L'archivage suit l'horloge du test sans minuteur ni attente.
  Une poignée, une classe d'options, neuf gestes ; aucun type NetCord hérité, aucune dépendance.
- **Négatif.** Chaque énumération des salons d'une guilde doit choisir si elle compte les fils : une garde
  d'architecture le vérifie (lot 01A). L'archivage paresseux part à l'opération suivante, pas à l'échéance, et fait
  écrire dans l'état des lectures et des projections : un test qui veut le `THREAD_UPDATE` d'un fil délaissé appelle
  `thread.Archive()`. Le message de départ projeté est le seul message du fake qui n'est pas une entité. Les mentions
  n'ajoutent pas de membres, les fils actifs ne sont pas plafonnés, le `50013` d'une création de fil suit le corps, et
  jusqu'à 01G la Gateway montre au bot des fils qu'il ne voit pas. Beaucoup de codes et d'ordres sont des hypothèses.
- **ADR antérieures.** Complète l'ADR 0013 (§ 1, fils reportés) et l'amendement 05C de l'ADR 0005 (un quatrième schéma
  de salon) ; étend l'ADR 0019, § 2, d'une déclaration par schéma pour deux liaisons. **S'écarte de l'ADR 0003** sur
  deux phrases (« un `GET` ou une opération sans changement n'en produit pas », « échec de validation : ni écriture
  visible ni notification ») : la passe d'archivage est un commit à part, qui précède l'opération, lecture ou refus
  compris. L'opération elle-même reste atomique, et un refus n'écrit toujours rien de son fait. Aucun texte ne change.
- **AOT, déterminisme.** Des DTO de plus dans les contextes source-generated ; l'échéance se lit sur l'horloge de
  l'état, sous son verrou ; les ID de fils, de tags et de messages système viennent du générateur.
- **Parité.** Prépare, sans les promouvoir : `rest.md`, les onze routes de fils (⬜), `PATCH` et `DELETE
  /channels/{channel_id}`, les webhooks, les salons de forum ; `gateway.md`, les `THREAD_*` et `GUILD_CREATE` ;
  `errors.md`, `10087`, `30033`, `30047`, `30048`, `40067`, `50083`, `160004`, `160005` ; `interactions.md`, le salon
  d'une interaction. `…/users/@me/threads/archived/private` et `…/threads/search` restent ➖ (NetCord ne les appelle pas).
- **Tâches.** M4-REST-01 est remplacée par M4-REST-01A à 01G (§ 11) ; 01C absorbe ce que PAR-REST-10 et PAR-REST-12
  disent des fils (`actor?` et le message de type 46 restent à ces tâches). À créer aussi : scénarios de sonde
  (`discord-prober`), recette « fils et forums » (`docs-writer`), conformité de l'objet fil (`test-engineer`).
