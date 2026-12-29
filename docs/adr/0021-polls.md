# 0021 — Sondages : état, votes, fin sans minuteur, seed, events

- **Statut** : Proposée
- **Date** : 2026-12-29
- **Auteur** : agent `architect`
- **Tâches liées** : M4-ADR-21 ; M4-REST-06 (découpée en M4-REST-06A à 06C), PAR-REST-12 ; M1-REST-03D, M1-REST-03C,
  M4-REST-02, M4-REST-01C, M4-REST-05E
- **Points utilisateur** (`docs/user-review.md`) : UR-104 (ouvert : son hypothèse sur l'édition est révisée ici), UR-213 ;
  à attribuer : API de seed, fin paresseuse, message de résultat, hypothèses à sonder

> Cette ADR porte la décision. Modèle interne, opérations, ordre des refus, messages et statut de chaque hypothèse :
> [`state.md`](../technical/state.md), « Sondages », [`rest-validation.md`](../technical/rest-validation.md),
> « Sondages », [`gateway.md`](../technical/gateway.md), « Sondages », et
> [`interactions.md`](../technical/interactions.md), « À implémenter » ([ADR 0016](0016-documentation-governance.md)).

## Contexte

Le fake stocke le sondage d'un message et le rend partout (M1-REST-03D, M4-REST-02), mais il n'en fait rien : aucun
vote, `results` toujours vide, les deux routes `…/polls/…` que NetCord appelle ne sont pas liées, un sondage ne se
termine jamais, aucun `MESSAGE_POLL_VOTE_*` ne part, et le `poll` d'une réponse d'interaction est lu puis jeté. Un bot
qui compte des voix, clôt son sondage ou réagit au message de résultat ne se teste pas.

Sources : `discord-api-docs` @ `391bea74` (`resources/poll.mdx`, `resources/message.mdx`, `resources/webhook.mdx`,
`events/gateway-events.mdx`, `events/gateway.mdx`, `topics/permissions.mdx`, `topics/opcodes-and-status-codes.mdx`),
`discord-api-spec` @ `1d9e9cc2`, `netcord` @ `92e737cb`.

- **Discord** documente l'objet, les bornes, les deux routes, les deux events et leurs intents, le message de résultat
  (type 46) et six codes `520000` à `520006`, sans dire quand ils sortent, ni les statuts, ni l'ordre des events de la
  fin, ni la permission des deux routes. Il dit : « After creation, the poll message cannot be edited », « Apps are
  not allowed to vote on polls », « You cannot end polls from other users ». Le décompte final est un travail de
  fond : `is_finalized` arrive après la fin.
- **NetCord** crée un sondage par `MessagePollProperties` (messages, webhooks, réponses d'interaction), appelle
  `GetMessagePollAnswerVotersAsync` (pagination `after`) et `EndMessagePollAsync`, lit `MessagePoll.Results` et le
  type `PollResult`, et expose `MessagePollVoteAdd` et `MessagePollVoteRemove`.
- **Un bot ne vote pas** : les votes ne peuvent venir que du seed. **Aucun minuteur** n'existe dans le fake (ADR 0009,
  § 4), et l'[ADR 0020](0020-threads.md), § 5, a déjà tranché le même problème pour l'archivage des fils.

## Options

Comment un sondage arrive à son terme quand son échéance passe :

### Option A — Fin paresseuse, à l'échéance, jugée par l'opération suivante

La règle de l'ADR 0020 : l'opération d'état suivante termine d'abord les sondages échus, avec leurs faits. Rien ne se
passe tant que le test n'appelle rien, et une lecture écrit dans l'état. Mais l'horloge du test suffit, sans attente.

### Option B — Un minuteur sur `TimeProvider.CreateTimer`

Fidèle à l'instant près avec une horloge qui avance. Inerte avec l'horloge par défaut ; un rappel sur le thread du test,
qui prend le verrou de l'état pendant que le test avance l'horloge ; un fake qui n'est plus passif.

### Option C — Fin explicite seulement

Seuls la route `expire` et un geste du seed terminent un sondage. Simple, mais un `expiry` passé resterait ouvert aux
votes, et un sondage de 24 heures serait toujours en cours deux jours d'horloge plus tard.

### Option D — Fin calculée à la lecture, sans fait

`is_finalized` vaut « l'échéance est passée ». Ni `MESSAGE_UPDATE` ni message de résultat : le bot connecté n'apprend
jamais la fin.

## Décision

**Option A, avec un geste du seed pour terminer tout de suite.** Même famille de problème que les fils, même réponse :
une seule règle de temps dans le fake.

### 1. Modèle

- **Le sondage appartient à son message** : ni ID ni table propres, il naît et disparaît avec lui (suppression seule ou
  en lot, purge d'un ban, salon supprimé), sans event de vote ni message de résultat.
- **Définition, immuable** : question, réponses (`answer_id` 1, 2, … dans l'ordre), `allow_multiselect`, `layout_type`
  (1). **État** : `expiry`, ouvert ou terminé, et les votes, un ensemble d'utilisateurs par réponse.
- **`results`** est toujours rendu : une entrée par réponse **qui a des voix**, dans l'ordre des réponses ; `me_voted`
  toujours faux (le bot ne vote pas) ; `is_finalized` vrai dès que le sondage est terminé. Les comptes sont exacts à
  tout instant : le fake n'imite ni le décompte approximatif ni le délai du décompte final.
- Les votes restent après la fin, et quand leur auteur quitte la guilde, comme ses réactions.

### 2. Création

Un seul validateur, celui qui est livré (question 1 à 300 caractères, 1 à 10 réponses de 1 à 55 caractères, durée 1 à
768 heures, 24 par défaut), pour toutes les voies :

| Voie | Auteur du sondage | `SEND_POLLS` |
| --- | --- | --- |
| `POST /channels/{channel_id}/messages` (livré) | le bot | exigée en guilde, 403 `50013` (ADR 0019, § 2) |
| `POST /channels/{channel_id}/threads` d'un forum : premier message du post (livré) | le bot | exigée, lue dans le forum |
| exécution d'un webhook entrant (livré) | le webhook | aucune : le jeton fait foi |
| callback 4, followup, `PATCH …/@original` après un callback 5 | le bot | aucune |
| seed : `SeededMessageOptions.Poll` | l'auteur du message seedé | aucune (`Fixture`) |

- **`PATCH …/@original` d'une réponse différée** est la seule modification qui crée un sondage (`webhook.mdx` : « Polls
  can only be added when editing a deferred interaction response »).
- **Combinaisons** : un sondage s'ajoute à tout autre contenu (texte, embeds, fichiers, rangées de composants,
  stickers, réponse à un message). Refusés : `IS_COMPONENTS_V2` (documenté, livré) et un message **éphémère** (400
  `50035` à `poll` ; hypothèse, rapportée par des tiers : personne d'autre ne pourrait voter).
- **Salon** : tout salon à messages, fil et salon privé compris. `520002` n'est pas produit : les docs ne disent pas
  quel type de salon refuse un sondage.
- **Seed** : le sondage d'un tiers s'écrit avec le type de NetCord, contrôlé comme celui d'une requête, sur le modèle
  des composants (amendement 04I de l'ADR 0004). *Rejetés* : un geste `channel.Poll(question, answers, author)` et sa
  classe d'options (un second vocabulaire pour ce que `MessagePollProperties` dit déjà) ; un sondage né terminé ou avec
  des voix (trois gestes y pourvoient).

### 3. Un message à sondage ne se modifie pas

- Toute modification d'un message qui porte un sondage répond **400 `520003`**, quels que soient le corps et
  l'auteur : `PATCH` du message, `PATCH` par jeton d'interaction ou de webhook, callback 7. Le geste `EditMessage` du
  seed lève. Le refus tient au message : il passe avant l'état de son fil (`50083`, `160005`) et avant `50005`.
- **Sources, qui se contredisent** : `poll.mdx` (« the poll message cannot be edited ») et le code documenté ; contre
  elles, la note de `flags` de `message.mdx`, « Edit Message », et de `webhook.mdx`, « Edit Webhook Message », fait
  remettre `poll` à `null` pour poser `IS_COMPONENTS_V2`, ce qui suppose qu'un message à sondage se modifie. Le fake
  suit `poll.mdx`, sans exception : la conversion en V2 est à sonder. Statut, portée et ordre sont des hypothèses.
- **Ceci révise** ce que M1-REST-03D a livré (UR-104) : l'édition d'un autre champ passait, le `poll` étant ignoré. Un
  `poll` envoyé à l'édition d'un message **sans** sondage reste ignoré, sauf le cas du § 2.
- Rien d'autre ne change : il s'épingle, reçoit des réactions et des réponses, se supprime, et ne se transfère pas
  (livré, `50021`).

### 4. Votes

- **Par le seed seulement**, sur les quatre poignées qui portent des messages, dans la forme de `Reaction` et
  `RemoveReaction` (amendement 04G de l'ADR 0004) : `Vote(messageId, answerId, userId)` et
  `RemoveVote(messageId, answerId, userId)`. Un appel, une voix, un fait, un event.
- **Qui vote** : un utilisateur du fake qui n'est ni le bot ni un autre compte bot ; dans un salon privé, un de ses
  destinataires. Comme pour une réaction, l'adhésion à la guilde n'est pas exigée.
- **Choix unique** (`allow_multiselect` faux) : un utilisateur a une voix au plus. Voter pour une autre réponse sans
  retirer la première **lève** : le test écrit `RemoveVote` puis `Vote`, et lit les deux events qu'il a provoqués.
- **Dans un fil**, un vote suit la règle d'une réaction (ADR 0020, § 5) : `Vote` lève dans un fil archivé, sans le
  désarchiver ; `RemoveVote` y passe ; un fil verrouillé ne ferme rien au seed (hypothèse).
- **Refus** (`InvalidOperationException`, rien d'écrit) : message absent ou sans sondage, réponse inconnue, sondage
  terminé, votant inconnu ou bot, voix déjà donnée, voix absente au retrait. Un geste sans effet lève (04G).
- *Rejetés* : `Vote(messageId, userId, params int[] answerIds)`, calqué sur la requête du client, qui remplace la
  sélection (des retraits implicites, une liste vide pour dire « retirer ») ; un client REST au nom d'un utilisateur
  (écarté par 04G, option C).

### 5. Fin

Un sondage se termine **une fois**, de trois façons aux mêmes effets :

| Voie | Qui | `expiry` rendu ensuite |
| --- | --- | --- |
| `POST /channels/{channel_id}/polls/{message_id}/expire` | le bot, pour **son** sondage | l'instant de la requête |
| échéance : l'horloge atteint `expiry` (§ 6) | personne | inchangé |
| seed : `EndPoll(messageId)` | l'auteur du sondage, ou Discord à l'échéance | l'instant du geste |

- **Effets, dans un commit** : le sondage est terminé (`is_finalized: true`, plus aucun vote) ; fait `MessageEdited`
  du message, sans `edited_timestamp` (ce n'est pas une édition, comme un pin) ; puis le **message de résultat** est
  créé dans le même salon, avec son `MessageCreated`. Décompte et fin ne font qu'un temps, là où Discord en a deux.
- **Message de résultat** (type 46) : auteur du sondage, mentionné ; `message_reference` vers le sondage, avec
  `guild_id` en guilde (PAR-REST-12), sans `referenced_message` ; contenu vide ; un embed `poll_result` dont les champs
  sont ceux de `message.mdx` (question, voix de la réponse gagnante, total, et la réponse gagnante s'il y en a une
  seule). Il suit les règles des messages système : on ne lui répond pas, on ne l'épingle pas ; il se supprime. Dans un
  fil, il n'ajoute personne, ne désarchive pas et ne compte pas comme activité.
- **Sondage d'un webhook** : le message de résultat a le même auteur webhook et ne mentionne personne (hypothèse).
- **Route `expire`** : portée de salon, aucune permission déclarée, aucun refus dans un fil archivé ou verrouillé. Le
  bot ne clôt que **son** sondage (403 `50005` sinon, webhook compris) ; 400 `520006` sans sondage, 400 `520001` s'il
  est déjà terminé. Succès : 200 et le message. Codes documentés ; statuts et ordre : hypothèses (`rest-validation.md`).

### 6. L'échéance, sans minuteur

- **Règle.** Toute opération d'état sur une guilde, un salon, un message ou une interaction, et toute projection
  (session Gateway, guilde d'une interaction), termine d'abord **tous** les sondages échus du fake (`expiry` ≤ horloge de
  l'état), par échéance puis par ID de message croissants, avant les archivages de fils échus. C'est un commit à part,
  qui précède l'opération : une lecture, ou une opération ensuite refusée, laisse ces fins écrites et leurs faits
  publiés (même écart avec l'ADR 0003 que l'ADR 0020).
- **Pourquoi aussi les opérations de guilde.** La fin se voit et se joue hors des routes de messages : le
  `last_message_id` d'un salon ou d'un fil sort par la liste des salons et par les listes de fils ; un ban purge les
  messages récents du banni, son message de résultat compris ; et les faits de la fin partent selon ce que le bot voit
  **au moment de la passe**, qui doit donc précéder son départ, son exclusion et tout changement de rôle ou de permission.
- **Exceptions**, qui n'écrivent jamais : les lectures d'inspection du fake (`Find…`, pour le seed et ses messages
  d'erreur) et la résolution de la portée d'une route. Les opérations qui ne résolvent ni guilde ni salon
  (utilisateurs, commandes globales, emojis d'application, présence, webhook par son jeton, invitation par son code)
  ne montrent aucun message et ne changent rien à ce que le bot reçoit.
- **Le résultat ne dépend pas du moment où on le lit.** Aucune voix n'entre après l'échéance, `expiry` ne change pas, et
  le message de résultat précède dans le salon tout message envoyé après elle. **Limite** : l'ID et le `timestamp` du
  message de résultat, donc son âge (purge d'un ban, 14 jours d'une suppression en lot), sont ceux de l'opération qui a
  constaté l'échéance : un ID alloué est croissant et date son message (ADR 0003).
- **Ce que le test fait pour voir la fin** : pour le sondage du bot, `EndMessagePollAsync` ; pour tout sondage,
  `EndPoll` ; pour l'échéance elle-même, avancer l'horloge injectée (`FakeDiscordOptions.TimeProvider`) puis faire
  n'importe quelle requête ou n'importe quel geste du seed sur une guilde ou un salon. Avec l'horloge par défaut,
  figée, aucun sondage n'arrive à échéance.
- *Rejetés* : les options B, C et D ; un déclenchement par `Gateway.FlushAsync` (une barrière attend les faits, elle
  n'en produit pas : ADR 0020, § 5) ; une règle par salon ou par guilde (un salon privé n'a pas de guilde, la fin d'un
  sondage se voit hors de son salon, et une règle globale se dit en une phrase).

### 7. Route des votants

`GET /channels/{channel_id}/polls/{message_id}/answers/{answer_id}` : portée de salon, aucune permission déclarée
(comme la liste des réactions ; hypothèse). `answer_id` de 1 à 10, `limit` de 1 à 100 (25 par défaut), `after` exclusif
(spec) ; `10008` pour un message absent ou sans sondage. Les votants sortent par ID croissant, l'ordre que la pagination
de NetCord suppose ; la route vaut aussi après la fin. Ordre des refus et hypothèses : `rest-validation.md`.

### 8. Gateway

- Deux faits nouveaux, `PollVoteAdded` et `PollVoteRemoved`, deux traductions : `MESSAGE_POLL_VOTE_ADD` et
  `MESSAGE_POLL_VOTE_REMOVE` (`user_id`, `channel_id`, `message_id`, `answer_id`, `guild_id` en guilde). Intents
  `GUILD_MESSAGE_POLLS` en guilde, `DIRECT_MESSAGE_POLLS` sinon, déjà dans la table. Un vote ne produit **pas** de
  `MESSAGE_UPDATE` : les comptes se relisent par REST.
- La fin part par les traductions existantes : `MESSAGE_UPDATE` du sondage puis `MESSAGE_CREATE` du résultat
  (`GUILD_MESSAGES` ou `DIRECT_MESSAGES`).
- **`MESSAGE_CONTENT`** : aucune règle nouvelle. Sans l'intent, `poll` est omis du sondage d'un tiers et l'embed de son
  message de résultat est vidé (règle livrée, M3-04) ; les deux events de vote, qui ne portent que des ID, partent
  quand même.
- **Salon non vu** : les votes sont du contenu du salon, tus comme ses réactions (ADR 0019, § 7). **Fil** : l'ID du fil
  est le `channel_id` ; les votes suivent la vue du fil. **Salon privé sans le bot** : rien (amendement 14B).

### 9. Hors périmètre

- La route de vote du client et `520000` : les docs ne la décrivent pas, NetCord ne l'appelle pas, un bot ne vote pas.
- `520002` et `520004` : le type de salon refusé n'est pas documenté ; l'emoji d'une réponse n'est pas résolu
  (ADR 0017, § 7).
- Le décompte approximatif, `results` absent, le délai avant `is_finalized` : « implementation detail » de Discord.
- `layout_type` autre que 1 (absent de la spec) ; la recherche `has: poll` (route non implémentée).

### 10. Lots

| ID | Agent | Contenu | Dépend de |
| --- | --- | --- | --- |
| M4-REST-06A | rest-implementer | § 1, § 3 à § 7 et le seed du § 2 : votes, fin, message de résultat, passe des échéances, deux faits et leur silence dans un salon non vu ; `Rest/Routes/Polls/` (les deux routes) ; `520003` par la route de salon et par le jeton d'un webhook entrant ; `SeededMessageOptions.Poll`, `Vote`, `RemoveVote`, `EndPoll`. Absorbe le reste de PAR-REST-12 | M4-ADR-21, M4-REST-01F, M4-REST-01G (`State/`, `Seed/` : tâches sérialisées) |
| M4-REST-06B | gateway-implementer | § 8 : traduction des deux faits, payload, tests avec un vrai `GatewayClient` ; rien dans `State/` | 06A |
| M4-REST-06C | interactions-implementer | § 2 et § 3 pour une interaction : `poll` du callback 4, d'un followup et du `PATCH …/@original` d'une réponse différée, refus d'un éphémère, `520003` du callback 7 et des modifications par jeton ; dernier à poser le refus, il retire le code partagé que `520003` rend inatteignable | 06A |

06B et 06C peuvent courir ensemble : `Gateway/` d'un côté, `Interactions/` et `Rest/Routes/{Interactions,Webhooks}/`
de l'autre.

**Hypothèses à confirmer** : P1 à P23 dans [`rest-validation.md`](../technical/rest-validation.md), « Sondages »
(statuts et ordre des refus, portée de `520003`, events et message de la fin, éphémère, votants, fil archivé). En
corriger une change une ligne de table, pas le modèle.

## API publique proposée

```csharp
// SeededMessageOptions — one more setting
/// <summary>Gets the poll of the message, written with NetCord's own type and checked like the poll of a request.</summary>
/// <remarks>Any author may send one. The message may then have an empty content. It cannot be edited afterwards.</remarks>
public MessagePollProperties? Poll { get; init; }

// SeededTextChannel, SeededVoiceChannel, SeededDMChannel, SeededThread. All three:
/// <exception cref="InvalidOperationException">The message has no poll, the poll has ended, or the state refuses the gesture.</exception>
/// <summary>Makes a user vote for one answer of a poll, as a user other than the bot would (apps cannot vote).</summary>
/// <param name="answerId">The answer: 1 for the first one, 2 for the second, and so on.</param>
/// <remarks>The Gateway sends MESSAGE_POLL_VOTE_ADD. In a single-choice poll, remove the previous vote first.</remarks>
public void Vote(ulong messageId, int answerId, ulong userId);
/// <summary>Removes the vote a user gave to one answer: the counterpart of <c>Vote</c>.</summary>
public void RemoveVote(ulong messageId, int answerId, ulong userId);
/// <summary>Ends a poll now, as its author would or as Discord does when it expires.</summary>
/// <remarks>
/// The Gateway sends MESSAGE_UPDATE, then the MESSAGE_CREATE of the poll result message. A poll also ends by itself: once the clock
/// passes its expiry, the next request or seed gesture on any guild or channel ends it first. The default clock is frozen.
/// </remarks>
public void EndPoll(ulong messageId);
```

Exceptions : `ArgumentException` pour un `Poll` que la route refuserait (nommée `options`) ; `ObjectDisposedException` ;
`InvalidOperationException` pour un refus de l'état, rien d'écrit par le geste (liste dans `state.md`, « Sondages »).

Exemple d'usage dans un test (pseudo-code) :

```csharp
async Task Poll_VotesAndExpiry_ReachTheBot()                             // needs M4-REST-06A and 06B
{
    var clock = new FakeTimeProvider(DateTimeOffset.Parse("2026-01-01T00:00:00Z"));
    await using var discord = FakeDiscord.Create(new() { TimeProvider = clock });
    var guild = discord.Seed.Guild("Test");
    var (alice, bob) = (guild.Member("alice"), guild.Member("bob"));
    var general = guild.TextChannel("general");
    using var client = await ConnectAsync(discord);                      // test helper: StartAsync, then Gateway.WaitForReadyAsync
    var votes = new List<(ulong User, int Answer)>();
    var results = new List<Message>();
    client.MessagePollVoteAdd += e => { votes.Add((e.UserId, e.AnswerId)); return default; };
    client.MessageCreate += m => { if (m.Type is MessageType.PollResult) results.Add(m); return default; };

    var poll = await client.Rest.SendMessageAsync(general.Id, new MessageProperties
    {
        Poll = new(new() { Text = "Lunch?" }, [new(new() { Text = "Pizza" }), new(new() { Text = "Sushi" })]) { DurationInHours = 1 },
    });
    general.Vote(poll.Id, 1, alice);
    general.Vote(poll.Id, 2, bob);
    general.RemoveVote(poll.Id, 2, bob);                                 // MESSAGE_POLL_VOTE_REMOVE
    var voters = await client.Rest.GetMessagePollAnswerVotersAsync(general.Id, poll.Id, 1).ToListAsync();

    clock.Advance(TimeSpan.FromHours(2));                                // past the expiry: nothing happens yet
    var ended = await client.Rest.GetMessageAsync(general.Id, poll.Id);  // the next operation ends the poll first
    await discord.Gateway.FlushAsync();

    Assert.Equal([alice], voters.Select(user => user.Id));
    Assert.Equal([(alice, 1), (bob, 2)], votes);
    Assert.True(ended.Poll!.Results!.IsFinalized);
    Assert.Equal(1, Assert.Single(ended.Poll.Results.Answers).Count);    // only the answers that have votes
    Assert.Equal(poll.Id, Assert.Single(results).MessageReference!.MessageId);
    Assert.Throws<InvalidOperationException>(() => general.Vote(poll.Id, 2, bob));     // the poll has ended

    // The poll of another user: the bot cannot end it, the seed can.
    var theirs = general.Message("", alice, options: new() { Poll = new(new() { Text = "Ship it?" }, [new(new() { Text = "Yes" })]) });
    var refused = await Assert.ThrowsAsync<RestException>(() => client.Rest.EndMessagePollAsync(general.Id, theirs));
    general.EndPoll(theirs);                                             // alice ends her own poll
    await discord.Gateway.FlushAsync();
    Assert.Equal(50005, refused.Error!.Code);                            // "You cannot end polls from other users"
    Assert.Equal(theirs, results[^1].MessageReference!.MessageId);
}
```

## Conséquences

- **Positif.** Un bot à sondages se teste de bout en bout : il crée, des membres votent en une ligne, il lit les votants,
  clôt, et reçoit le message de résultat. L'échéance suit l'horloge du test, sans minuteur ni attente, et le décompte
  est exact. Une propriété et trois gestes publics, aucun type nouveau, aucun type NetCord hérité, aucune dépendance.
- **Négatif.** La fin à l'échéance part à l'opération suivante, pas à l'instant dit : un test qui attend le message de
  résultat sans rien appeler ne le verra pas, et l'ID du résultat, donc son âge, date de cette opération. Des lectures
  et des projections écrivent dans l'état, comme pour les fils, et presque toute opération lance la passe. `520003`
  change un comportement livré : un test qui modifiait un message à sondage échoue désormais. La plupart des statuts
  et des ordres sont des hypothèses.
- **ADR antérieures.** Complète les amendements 04G (le vote, qu'il reportait ici) et 04I (un second champ écrit avec
  un type de NetCord) de l'ADR 0004. **S'écarte de l'ADR 0003** sur les deux phrases que l'ADR 0020 a déjà nommées (une
  lecture ne produit pas de fait ; un refus n'écrit rien) : la passe est un commit à part. Aucun texte ne change.
- **AOT, déterminisme.** Un DTO de plus par contexte source-generated ; le sondage du seed se lit par ses propriétés
  publiques, sans réflexion ; l'échéance se lit sur l'horloge de l'état, sous son verrou.
- **Parité.** Prépare, sans les promouvoir : `rest.md`, les deux routes `…/polls/…` (⬜) et la note `poll` des routes de
  messages, de webhooks et d'interactions ; `gateway.md`, `MESSAGE_POLL_VOTE_ADD` et `_REMOVE` (⬜) ; `errors.md`,
  lignes à créer pour `520001`, `520003`, `520006`, ➖ justifiés pour `520000`, `520002`, `520004` ; `interactions.md`,
  `callback:4`, `callback:5`, `callback:7`.
- **Tâches.** M4-REST-06 est remplacée par M4-REST-06A à 06C (§ 10). À créer aussi : scénarios de sonde
  (`discord-prober`), lignes `520xxx` (`parity-auditor`), conformité de l'objet sondage et du message de type 46
  (`test-engineer`), recette des guides (`docs-writer`).
