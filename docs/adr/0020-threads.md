# 0020 — Fils : modèle, membres, archivage, seed, dispatchs `THREAD_*`

- **Statut** : Proposée
- **Date** : 2026-12-28
- **Auteur** : agent `architect`
- **Tâches liées** : M4-ADR-20 ; M4-REST-01 (découpée en M4-REST-01A à 01G), PAR-REST-10, PAR-REST-12 ; M4-REST-05A, 05C,
  05E, M1-REST-03C, M4-REST-02
- **Points utilisateur** (`docs/user-review.md`) : UR-023 (observé), UR-186, UR-187 ; à attribuer : API de seed, archivage
  sans déclencheur public, message de départ projeté, hypothèses à sonder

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
  Il lui ajoute un propriétaire, des métadonnées (`archived`, `locked`, `auto_archive_duration`), des membres explicites,
  des compteurs et des events propres. Il ne dit ni l'ordre de ces events, ni la plupart des codes de refus, et se
  contredit sur les membres d'un fil archivé (`channel.mdx` les refuse, `threads.mdx` les accepte : PAR-REST-12).
- **NetCord** lit un fil comme un `JsonChannel`, tient les fils **actifs** d'une guilde dans son cache
  (`Guild.ActiveThreads`, d'après `threads` de `GUILD_CREATE` et les `THREAD_*`) et en retire un fil dès qu'un
  `THREAD_UPDATE` le dit archivé. `GetJoinedPrivateArchivedGuildThreadsAsync` appelle `…/threads/archived/private`, pas
  la route `…/users/@me/…` : celle-ci reste ➖.
- **Une observation** : le message de départ d'un fil créé d'un message (type 21) se lit dans le fil et ne se supprime
  pas, ni seul (403 `50021`) ni dans un lot (UR-023).

## Options

Où vit un fil dans l'état :

### Option A — Un fil est un salon de l'état, rangé à part dans sa guilde

Même entité, même dictionnaire, un bloc `Thread` en plus. Tout ce qui prend un salon à messages (messages, pins,
réactions, saisie, réponses d'interaction, retrait par la fonction unique) vaut pour un fil sans une ligne de plus. Le
prix : chaque endroit qui énumère « les salons d'une guilde » doit dire s'il compte les fils.

### Option B — Une entité et un dictionnaire de fils

Les fils ne se mêlent à aucune liste de salons. Mais chaque opération de message, de pin et de réaction doit résoudre
« salon ou fil », l'instantané, le DTO et la portée de route se dédoublent, et la suppression d'un fil devient une
seconde fonction de retrait, ce que l'amendement 07B de l'ADR 0007 interdit.

### Option C — Un fil est une liste de messages de son parent

Pas d'entité : les messages du fil dans l'index du parent. Un fil a pourtant son `last_message_id`, ses pins, son
slowmode, ses membres ; chaque lecture du parent devrait trier ce qui est du fil.

## Décision

**Option A.** Un fil est un salon : l'ADR 0013 l'annonçait, et c'est la lecture de Discord et de NetCord.

### 1. Modèle

- **Types.** 10 (fil d'annonces), 11 (fil public) et 12 (fil privé) entrent dans l'énumération des salons, avec une
  famille `Thread` et sa ligne de traits : salon à messages, slowmode, ni `topic`, ni `nsfw` propre, ni position, ni
  overwrite, ni invitation, ni webhook.
- **Bloc `Thread`**, présent si et seulement si le type est un fil : propriétaire, métadonnées (`archived`,
  `archive_timestamp`, `auto_archive_duration`, `locked`, `create_timestamp`, `invitable` pour un fil privé), membres,
  compteurs, tags appliqués, instant de la dernière activité. `parent_id` est le salon où le fil est né : texte,
  annonces, forum ou media.
- **Rangé à part.** La guilde tient ses fils hors de la liste de ses salons : un fil ne compte pas dans les 500 salons,
  ne figure ni dans `GET /guilds/{guild_id}/channels`, ni dans `channels` de `GUILD_CREATE`, ni dans le lot de positions,
  et n'est ni parent ni cible d'un réglage de guilde. Les fils actifs ne sont pas plafonnés (`160006`, `160007`).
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

- Le créateur devient membre du fil (§ 3). La durée d'archivage non envoyée vient de `default_auto_archive_duration` du
  parent, sinon 1440 ; le slowmode, de `default_thread_rate_limit_per_user`, sinon 0.
- **Message de départ (type 21).** Il n'est pas stocké : l'état le **projette** en tête des messages d'un fil créé d'un
  message, avec l'ID du fil, une référence au message d'origine et ce message en `referenced_message` (`null` s'il a été
  supprimé). Il se lit, ne se modifie pas, ne se supprime pas (403 `50021`, observé) et ne compte dans aucun compteur.
  Raison : il porte l'ID du message d'origine, et les messages de l'état ont un ID unique dans tout le fake.
- **Message système 18** (`THREAD_CREATED`), stocké dans le parent, de contenu le nom du fil : pour un fil public créé
  sans message, où il porte l'ID du fil et `HAS_THREAD` ; pour un fil créé d'un message qui n'est plus le dernier de son
  salon (« an older message », seuil non documenté), avec un ID neuf. Jamais pour un fil privé ni pour un post.
- Faits : `ThreadCreated`, `ThreadMembersUpdated` du créateur, puis `MessageEdited` du message d'origine ou
  `MessageCreated` du message 18 ou du premier message d'un post.

### 3. Membres

- Un membre de fil est `(utilisateur, instant d'arrivée, flags)`, 1 000 au plus (`30033`). Y entrent : le créateur,
  l'auteur d'un message envoyé dans le fil (hors webhook et réponse d'interaction), et qui les routes ajoutent.
  Mentionner quelqu'un ne l'ajoute pas : écart connu, noté dans la parité.
- Routes : `PUT` et `DELETE …/thread-members/@me`, `PUT`, `DELETE` et `GET …/thread-members/{user_id}`, `GET
  …/thread-members` (`with_member`, `after`, `limit`). Un ajout ou un retrait sans effet répond 204 sans fait. Les
  quatre écritures valent sur un fil archivé, **qui le reste** (`threads.mdx`, contre `channel.mdx` : hypothèse).
- Toute arrivée et tout départ publie `ThreadMembersUpdated` (ajoutés avec leur adhésion de guilde, retirés,
  `member_count`), celle du créateur comprise (`gateway-events.mdx` : « anyone is added to or removed from a thread »).

### 4. Accès et permissions

Rien de l'[ADR 0019](0019-permissions.md) n'est redécidé : un fil lit les overwrites de son parent, et l'appelant
`Fixture` n'est jamais jugé.

- **Fil vu** : son parent est vu (ADR 0019, § 2) et, pour un fil privé, le bot en est membre ou a `MANAGE_THREADS`. Un
  fil non vu répond 403 `50001` sur toutes ses routes et sort des listes.
- **`SEND_MESSAGES_IN_THREADS`** : la substitution est dans la fonction de calcul. Une route qui demande
  `SEND_MESSAGES` dans un fil lit `SEND_MESSAGES_IN_THREADS` ; aucune liaison de message ne change (M1-REST-03C).
- **Permissions des routes de fils** : `CREATE_PUBLIC_THREADS` (fil d'un message, fil public), `CREATE_PRIVATE_THREADS`
  (fil privé), `SEND_MESSAGES` (post), `MANAGE_THREADS` (`DELETE` d'un fil, retrait d'un membre, sauf le créateur d'un fil
  privé), `READ_MESSAGE_HISTORY` (listes archivées, avec `MANAGE_THREADS` pour les fils privés). Déclarées par la liaison
  quand la route les exige toujours, jugées dans l'opération quand elles dépendent du corps (`type`) ou du fil.
- **Deux liaisons à deux lectures** : `PATCH` et `DELETE /channels/{channel_id}` déclarent leur permission **par
  schéma** de salon (`MANAGE_CHANNELS` pour un salon, `MANAGE_THREADS` pour le `DELETE` d'un fil, rien pour son `PATCH`,
  jugé champ par champ au § 5).

### 5. Archivage et verrou

- **`archive_timestamp`** change à la création, à l'archivage, au désarchivage et quand la durée change.
- **Fil archivé.** Lire reste permis, comme supprimer un message et gérer les membres. Modifier un message, réagir et
  épingler répondent 400 `50083`. **Envoyer un message désarchive** d'abord le fil (PAR-REST-12).
- **Fil verrouillé.** Sans `MANAGE_THREADS`, le bot n'y envoie ni ne modifie de message, ne change ni son nom ni ses
  tags, et ne le désarchive pas : 403 `160005`. Avec, rien ne lui est refusé.
- **`PATCH` d'un fil** (PAR-REST-10) : désarchiver demande `SEND_MESSAGES_IN_THREADS` ; `name`, `archived` et
  `auto_archive_duration`, la même et (`MANAGE_THREADS` ou être le créateur) ; `locked`, `rate_limit_per_user`,
  `invitable` et `flags`, `MANAGE_THREADS`. Tout `PATCH` accepté publie `ThreadUpdated`.
- **Désarchivage** : `ThreadUpdated`, d'où la Gateway tire `THREAD_UPDATE` puis, si le bot est membre, son
  `THREAD_MEMBER_UPDATE` (ordre documenté).
- **Archivage automatique, sans minuteur.** L'échéance d'un fil actif est sa dernière activité (création, message,
  désarchivage, changement de durée) plus `auto_archive_duration`, sur l'horloge de l'état. Elle est jugée
  **paresseusement** : toute opération d'état qui rend un fil ou en dépend archive d'abord les fils échus, avec pour
  `archive_timestamp` l'échéance elle-même et un `ThreadUpdated` chacun, avant ses propres faits. Avec l'horloge par
  défaut, figée, rien ne s'archive seul. Un fil épinglé d'un forum ne s'archive pas seul.
- *Rejetés* : un minuteur sur `TimeProvider.CreateTimer` (inerte avec l'horloge par défaut, et un rappel sur le thread
  du test qui prendrait le verrou de l'état ; ADR 0009, § 4) ; une expiration sans fait, comme les invitations (NetCord
  ne retire un fil de son cache que sur `THREAD_UPDATE`) ; un déclenchement par `Gateway.FlushAsync` (la Gateway
  écrirait dans l'état) ; une échéance au moment de la passe (l'ordre des listes archivées en dépendrait).

### 6. Suppression

- `DELETE /channels/{thread_id}` : le fil part par la fonction unique de retrait de salon, avec ses messages ; fait
  `ThreadDeleted`. Le message d'origine garde `HAS_THREAD` et cesse de rendre `thread`, sans fait.
- **Parent supprimé** : tous ses fils, actifs et archivés, partent dans le même commit, avant lui, **sans fait par
  fil**, comme les messages d'un salon supprimé (observé pour eux, UR-008 ; hypothèse pour les fils).
- **Message d'origine supprimé** : le fil reste (« orphaned »). **Premier message d'un post supprimé** : le post reste.
- Une interaction dont le fil a disparu suit les règles d'un salon disparu (amendement 07B de l'ADR 0007, § 3).

### 7. Forums et media

- **Tags.** Un forum ou un media porte `available_tags`, 20 au plus : ID alloué par le fake, nom, `moderated`, emoji.
  Le `PATCH` du salon remplace la liste (une entrée avec ID est gardée, sans ID elle est créée) ; un tag retiré sort des
  fils qui le portaient. `default_reaction_emoji` et le drapeau `REQUIRE_TAG` sont stockés et rendus ;
  `default_tag_setting`, que NetCord ne lit pas, reste ignoré.
- **Post.** Un fil de type 11 et son premier message, de même ID, dans le fil. `applied_tags` : 5 au plus, tous du
  forum (`10087`), un au moins sous `REQUIRE_TAG` (`40067`), un tag `moderated` seulement avec `MANAGE_THREADS`.
  `last_message_id` du forum devient l'ID du post, sans fait.
- **`PINNED`** : posé par le `PATCH` du fil (`flags`), un seul post épinglé par forum (`30047`) ; archiver le retire.

### 8. Gateway

| Fait | Dispatch | Intent |
| --- | --- | --- |
| `ThreadCreated` | `THREAD_CREATE`, `newly_created: true`, `member` si le bot est membre | `GUILDS` |
| `ThreadUpdated` | `THREAD_UPDATE` ; puis `THREAD_MEMBER_UPDATE` du bot à un désarchivage | `GUILDS` |
| `ThreadDeleted` | `THREAD_DELETE` (`id`, `guild_id`, `parent_id`, `type`) | `GUILDS` |
| `ThreadMembersUpdated` | `THREAD_MEMBERS_UPDATE` ; précédé d'un `THREAD_CREATE` sans `newly_created` quand le bot est ajouté à un fil qui existait | ci-dessous |

- **`THREAD_MEMBERS_UPDATE`** dépend des intents de la session : avec `GUILD_MEMBERS`, tous les ajoutés (avec `member`)
  et tous les retirés ; sans, seulement si le bot est concerné (`GUILDS`), et le `d` ne nomme que lui.
- **`GUILD_CREATE.threads`** : les fils actifs de la guilde, avec `member` quand le bot en est membre.
- Les events de messages, de réactions, de pins et de saisie d'un fil sont ceux d'un salon : rien de propre.
- **Reporté à M4-REST-01G**, après M4-REST-05E : le silence des fils non vus (parent non vu, fil privé sans le bot ni
  `MANAGE_THREADS`) et `THREAD_LIST_SYNC` quand le bot gagne la vue d'un salon. D'ici là, la Gateway envoie tous les
  fils : écart connu, le même que celui des salons non vus (ADR 0019, § 7).

### 9. Webhooks et interactions

- **`thread_id`** d'une exécution de webhook : un fil dont le parent est le salon du webhook (sinon `10003`) ; le
  message y est créé, et un fil archivé est désarchivé d'abord. Le même paramètre sur la lecture, la modification et
  la suppression d'un message de webhook désigne le fil où le chercher.
- **`thread_name`** en forum ou media : crée un post (§ 7) dont le propriétaire est le webhook, avec `applied_tags` du
  corps ; `NotSupportedException` disparaît. Routes à jeton : aucune permission (ADR 0019, § 2).
- **Interaction dans un fil** : un fil est un lieu valide pour toute requête de `discord.Interactions`. Le salon du
  payload est le fil (avec `thread_metadata` et `parent_id`, comme dans `resolved`), les permissions rendues sont
  celles du § 4, les réponses et followups sont des messages du fil. Dans un fil **archivé**, la requête lève
  `InvalidOperationException` : Discord n'y laisse pas utiliser une commande (`threads.mdx`).

### 10. Seed

Une poignée `SeededThread`, rendue par quatre gestes de création ; elle porte les gestes de messages d'un salon texte et
ceux d'un fil : membres, archivage. Appelant `Fixture` : ni permission ni journal REST ; les faits des § 2 à § 6. Un
salon vocal n'a pas ces gestes : Discord n'y crée pas de fil. *Rejetés* : `SeededTextChannel` comme poignée d'un fil
(elle créerait des fils de fils) ; un geste unique à `type` (un fil privé dans un salon d'annonces, un post sans
message : des refus que des noms distincts évitent) ; `RequireTag` et l'emoji d'un tag (le `PATCH` du forum y pourvoit).

### 11. Lots

| ID | Agent | Contenu | Dépend de |
| --- | --- | --- | --- |
| M4-REST-01A | rest-implementer | § 1 et § 2 sans les forums : types, traits, bloc, rangement, schéma de route ; les deux créations en texte et annonces, `HAS_THREAD` et `thread` du message, message 18, message de départ projeté ; `GET` d'un fil, messages dans un fil et compteurs ; § 6 ; fil vu (§ 4) ; seed `Thread`, `PrivateThread`, `ThreadFromMessage`, gestes de messages ; faits `ThreadCreated`, `ThreadMembersUpdated` (créateur), `ThreadDeleted` | M4-ADR-20, M4-REST-05A |
| M4-REST-01B | rest-implementer | § 3 : six routes de membres, auteur qui rejoint, `30033`, seed `AddMember` et `RemoveMember` | 01A |
| M4-REST-01C | rest-implementer | § 5 : `PATCH` et permission par schéma du `DELETE` d'un fil, `50083`, `160005`, désarchivage à l'envoi, passe paresseuse ; `GET /guilds/{guild_id}/threads/active` et les deux listes archivées ; seed `Archive`, `Unarchive`, options ; fait `ThreadUpdated`. Absorbe la part « fils » de PAR-REST-10 et de PAR-REST-12 | 01B ; après M4-REST-05C (mêmes fichiers `Routes/Channels/`) |
| M4-REST-01D | rest-implementer | § 7 : tags et drapeaux du forum, post (multipart), `applied_tags`, `PINNED` ; seed `Tag` et `Post` | 01C |
| M4-REST-01E | gateway-implementer | § 8, sauf le reporté : traduction des quatre faits, `threads` de `GUILD_CREATE`, forme de `THREAD_MEMBERS_UPDATE` par intents | 01C |
| M4-REST-01F | interactions-implementer | § 9 : `thread_id` et `thread_name` des webhooks, interactions dans un fil | 01D |
| M4-REST-01G | gateway-implementer | § 8, reporté : fils non vus, `THREAD_LIST_SYNC` | 01E, M4-REST-05E |

01A à 01D se suivent (même agent, `State/` et `Routes/` partagés). 01E peut courir avec 01D, 01F avec 01E ou 01G : leurs
fichiers ne se recouvrent pas (`Gateway/**` ; `Rest/Routes/Webhooks/**`, `Interactions/**` et les opérations de webhook
de l'état). Chaque lot récrit la part de `docs/technical/` qu'il livre.

### Hypothèses à confirmer

ID et lecture du message de départ, seuil du message 18, ordre des events de création et de désarchivage, auteur qui
rejoint, membres d'un fil archivé, codes et statuts de `50083` et `160005`, permissions du `PATCH`, suppression du parent,
codes des tags, propriétaire d'un post de webhook, archivage automatique réel : liste et statut dans
[`rest-validation.md`](../technical/rest-validation.md), « Fils ». En corriger une change une ligne de table, pas le modèle.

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

    /// <summary>Adds a member of the guild to the thread, as another member would.</summary>
    public void AddMember(ulong userId);
    /// <summary>Removes a member from the thread, as a moderator would.</summary>
    public void RemoveMember(ulong userId);
    /// <summary>Archives the thread now, as a moderator would or as Discord does after inactivity.</summary>
    /// <param name="locked">Whether the thread is also locked: only a member with MANAGE_THREADS reopens it.</param>
    public void Archive(bool locked = false);
    /// <summary>Reopens an archived thread and unlocks it.</summary>
    public void Unarchive();
}

/// <summary>Optional settings of a seeded thread.</summary>
public sealed class SeededThreadOptions
{
    /// <summary>Gets the minutes of inactivity before archiving: 60, 1440, 4320 or 10080. Defaults to the parent's.</summary>
    public int? AutoArchiveDuration { get; init; }
    /// <summary>Gets the slowmode of the thread, in seconds (0 to 21600).</summary>
    public int Slowmode { get; init; }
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

Exceptions : `ObjectDisposedException` ; `ArgumentNullException`, `ArgumentOutOfRangeException` (nom, durée, slowmode, ID
nul) et `ArgumentException` (option sans objet pour ce fil) avant toute écriture ; `InvalidOperationException`, rien
d'écrit (salon ou fil disparu, fil privé hors d'un salon texte, message absent, système ou déjà suivi d'un fil,
utilisateur qui n'est pas membre de la guilde, tag inconnu, 1 001ᵉ membre, 21ᵉ tag, et tout geste sans effet : membre
déjà dans le fil ou absent du fil, fil déjà archivé ou déjà actif, comme `RemoveReaction` de l'amendement 04G).

Exemples d'usage dans un test (pseudo-code) :

```csharp
async Task Threads_OpenedByOthers_AreReadAndReopenedByTheBot()            // needs M4-REST-01A to 01C
{
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test");
    var (alice, bob) = (guild.Member("alice"), guild.Member("bob"));
    var general = guild.TextChannel("general");
    var question = general.Message("How do I…?", alice);
    var staff = general.PrivateThread("staff", alice, options: new() { Invitable = false });
    staff.AddMember(bob);
    var old = general.Thread("old news", alice);
    old.Archive();                                                        // or options: new() { Archived = true }
    using var rest = discord.CreateRestClient();

    var help = await rest.CreateGuildThreadAsync(general.Id, question, new("help"));
    await rest.SendMessageAsync(old.Id, "Still relevant?");               // sending reopens an archived thread

    Assert.Equal(question, help.Id);                                      // one ID for the message and its thread
    Assert.False(((GuildThread)await rest.GetChannelAsync(old.Id)).Metadata.Archived);
    Assert.Equal(2, ((GuildThread)await rest.GetChannelAsync(staff.Id)).UserCount);   // the bot is an administrator
    Assert.Equal(3, (await rest.GetActiveGuildThreadsAsync(guild.Id)).Count);
}

async Task Post_WithATag_IsReadWithItsFirstMessage()                      // needs M4-REST-01D
{
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test");
    var forum = guild.ForumChannel("support");
    var bug = forum.Tag("bug");
    var post = forum.Post("It crashes", "Steps: …", guild.Member("alice"), options: new() { AppliedTagIds = [bug] });
    using var rest = discord.CreateRestClient();

    Assert.Equal("Steps: …", (await rest.GetMessageAsync(post.Id, post.Id)).Content);   // one ID for both
    Assert.Equal([bug], ((ForumGuildThread)await rest.GetChannelAsync(post.Id)).AppliedTags);
}
```

## Conséquences

- **Positif.** Un fil se teste comme un salon : les routes de messages, de pins et de réactions, les réponses
  d'interaction et le retrait unique valent sans code propre. Le seed met en scène le cas courant (un tiers ouvre un
  fil, un post de forum, un fil archivé) en une ligne. L'archivage suit l'horloge du test sans minuteur ni attente, et
  un test qui ne touche pas l'horloge n'en voit jamais. Une poignée, une classe d'options, cinq gestes de création et
  quatre gestes de fil ; aucun type NetCord hérité, aucune dépendance.
- **Négatif.** Chaque énumération des salons d'une guilde doit choisir si elle compte les fils : une garde
  d'architecture le vérifie (lot 01A). L'archivage paresseux part à l'opération suivante, pas à l'échéance : un test qui
  veut le `THREAD_UPDATE` d'un fil délaissé appelle `thread.Archive()`. Le message de départ projeté est le seul message
  du fake qui n'est pas une entité. Les mentions n'ajoutent pas de membres, les fils actifs ne sont pas plafonnés, et
  jusqu'à 01G la Gateway montre au bot des fils qu'il ne voit pas. Beaucoup de codes et d'ordres sont des hypothèses.
- **ADR antérieures.** Complète l'ADR 0013 (§ 1, fils reportés) et l'amendement 05C de l'ADR 0005 (un quatrième schéma
  de salon) ; précise l'ADR 0019, § 2, pour les deux liaisons à permission par schéma. Aucun texte ne change.
- **AOT, déterminisme.** Des DTO de plus dans les contextes source-generated ; l'échéance se lit sur l'horloge de
  l'état, sous son verrou ; les ID de fils, de tags et de messages 18 viennent du générateur.
- **Parité.** Prépare, sans les promouvoir : `rest.md`, les onze routes de fils (⬜), `PATCH` et `DELETE
  /channels/{channel_id}`, l'exécution et les messages de webhook, les salons de forum ; `gateway.md`, `THREAD_CREATE`,
  `_UPDATE`, `_DELETE`, `THREAD_MEMBER_UPDATE`, `THREAD_MEMBERS_UPDATE`, `THREAD_LIST_SYNC`, `GUILD_CREATE` ;
  `errors.md`, `10087`, `30033`, `30047`, `40067`, `50083`, `160004`, `160005` ; `interactions.md`, le salon d'une
  interaction. `…/users/@me/threads/archived/private` et `…/threads/search` restent ➖ (NetCord ne les appelle pas).
- **Tâches.** M4-REST-01 est remplacée par M4-REST-01A à 01G (§ 11) ; 01C absorbe ce que PAR-REST-10 et PAR-REST-12
  disent des fils (leurs autres points, `actor?` et le message de type 46, restent à ces tâches). À créer
  aussi : les scénarios de sonde des hypothèses (`discord-prober`), la recette « fils et forums » des guides
  (`docs-writer`), les tests de conformité de l'objet fil et de ses events (`test-engineer`).
