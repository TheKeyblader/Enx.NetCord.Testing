# 0022 — Événements planifiés, stage instances, auto-modération : état, seed, REST, Gateway

- **Statut** : Acceptée
- **Date** : 2026-12-30
- **Auteur** : agent `architect`
- **Tâches liées** : M4-ADR-22 ; M4-REST-07 (découpée en M4-REST-07A à 07E) ; M4-REST-03B, M4-REST-05E, M4-REST-06A, M3-11
- **Points utilisateur** (`docs/user-review.md`) : UR-144, UR-173, UR-214 (hypothèses reprises) ; UR-238 (API de seed,
  auto-modération non évaluée, fins automatiques non simulées, événement terminé gardé), UR-239 à UR-241 (hypothèses à sonder)

> Cette ADR porte la décision. Modèle interne, opérations, ordre des refus, messages, permissions par route et statut de
> chaque hypothèse : [`state.md`](../technical/state.md), [`rest-validation.md`](../technical/rest-validation.md) et
> [`gateway.md`](../technical/gateway.md), « Événements planifiés, stages et auto-modération »
> ([ADR 0016](0016-documentation-governance.md)).

## Contexte

Le fake n'a ni événement planifié, ni stage instance, ni règle d'auto-modération : les quinze routes que NetCord appelle
ne sont pas liées, `GUILD_CREATE` rend `guild_scheduled_events` et `stage_instances` vides, douze events ne sont jamais
produits, et le `guild_scheduled_event_id` d'une invitation est validé puis ignoré. Un bot qui annonce le début d'un
événement, salue un inscrit, ouvre une scène ou journalise un message bloqué ne se teste pas.

Sources : `discord-api-docs` @ `391bea74` (`guild-scheduled-event.mdx`, `stage-instance.mdx`, `auto-moderation.mdx`,
`message.mdx`, `gateway-events.mdx`, `gateway.mdx`, `permissions.mdx`, `opcodes-and-status-codes.mdx`),
`discord-api-spec` @ `1d9e9cc2` (relue à `860a2708`), `netcord` @ `92e737cb`.

- **Le temps, selon Discord** : un événement **externe** commence à `scheduled_start_time` et finit à
  `scheduled_end_time` ; pour un stage ou un salon vocal, les docs ne donnent aucun début automatique et renvoient au
  `PATCH` de `status` (« To start or end an event, use this endpoint »), puis une fin « a few minutes » après le départ
  du dernier présent ; tout événement non commencé est annulé « a few hours » après son heure ; une scène sans orateur
  se ferme « on the order of minutes ». Aucune durée n'est chiffrée. Ni les statuts des refus, ni l'ordre des events, ni
  le sort d'un événement terminé ne sont dits.
- **Auto-modération** : `keyword_filter` a sa syntaxe de jokers, `regex_patterns` est du « Rust flavored regex », les
  listes de `presets` sont internes à Discord, `SPAM` est un classifieur. Un message bloqué n'existe pas ; l'alerte est
  un message système de type 24 dont la forme n'est pas documentée.
- **NetCord** appelle six routes d'événements, quatre de stage, cinq de règles, expose les douze events, et garde dans
  son cache `Guild.ScheduledEvents` et `Guild.StageInstances`. Il **lit** `recurrence_rule` sans pouvoir l'écrire.
- **Le fake** n'a aucun minuteur (ADR 0009, § 4) : ce qui échoit est jugé par une passe paresseuse (ADR 0020, § 5 ;
  ADR 0021, § 6). Ce que fait un tiers vient du seed (amendement 04G de l'ADR 0004).

## Options

Jusqu'où simuler l'auto-modération, la seule des trois familles où Discord **juge** du contenu :

### Option A — Règles stockées, rien d'autre

Les cinq routes et les trois events de règle. Simple, mais le bot ne reçoit jamais `AUTO_MODERATION_ACTION_EXECUTION`,
sauf si le test écrit le payload à la main par `discord.Gateway.Dispatch` (M3-11), sans alerte ni timeout dans l'état.

### Option B — Juger chaque message d'un tiers contre les règles actives

Fidèle en apparence. Mais il faut réécrire les jokers, traduire des regex Rust vers .NET (deux moteurs qui divergent, et
des motifs compilés à l'exécution), inventer les listes de `presets` et le classifieur de spam : un test passerait ou
échouerait selon un moteur qui n'est pas celui de Discord.

### Option C — Règles stockées, déclenchement dit par le test

Le fake ne juge aucun contenu. Un geste du seed dit « ce membre écrit ceci et cette règle se déclenche » : le fake
applique alors les **actions** de la règle (message absent, alerte, timeout) et publie les events. Déterministe, sans
moteur ; le test dit ce qu'il suppose de Discord au lieu de le lire.

## Décision

**Option C.** Pour le temps, la règle des ADR 0020 et 0021 : ce que Discord date à l'instant près suit l'horloge par la
passe paresseuse ; ce qu'il date « à quelques minutes » ou « à quelques heures » n'est pas simulé, un geste du seed le dit.

### 1. Événement planifié : modèle

- **Entité de guilde**, avec son ID : nom, description, type (1 stage, 2 vocal, 3 externe), salon ou lieu, début, fin,
  statut, créateur, image, et l'ensemble de ses **inscrits**. `privacy_level` vaut toujours 2.
- **Par type** (docs) : stage et vocal ont un salon de la guilde, du type correspondant, et pas de lieu ; externe a un
  lieu et une fin, et pas de salon. Passer à l'externe exige `"channel_id": null` dans le corps (docs) : le fake le
  refuse sans cette clé, bien que NetCord ne sache pas l'envoyer. Un bot dont la conversion échouerait en vrai doit le
  voir dans son test. *Rejeté* : remettre le salon à `null` d'office.
- **100 événements `SCHEDULED` ou `ACTIVE` par guilde** au plus (`30038`), pour le bot comme pour le seed.
- **Événement vu** par le bot : externe, ou dont le salon est vu (ADR 0019, § 2 ; les docs demandent `VIEW_CHANNEL`
  pour le lire). Un événement non vu sort des listes et de `GUILD_CREATE`, répond 403 `50001`, et ses faits sont tus.
- **Événement terminé** (`COMPLETED`, `CANCELED`) : gardé, lisible par son ID avec ses inscrits, supprimable ; il sort
  de la liste et de `GUILD_CREATE`, ne compte plus dans les 100, et toute modification répond `180000` (hypothèse : les
  docs disent seulement que le statut ne change plus).
- **Salon supprimé** : ses événements partent avec lui, un fait chacun, avant celui du salon, comme ses invitations.
- **Récurrence : hors périmètre.** `recurrence_rule` est rendu `null` et celui d'un corps est ignoré. *Rejetés* : la
  stocker et la rendre (NetCord ne peut pas l'écrire, et un événement qui s'afficherait récurrent sans jamais revenir
  tromperait) ; la simuler (un sous-ensemble de la RFC 5545, et les docs ne disent pas ce que devient le statut entre
  deux occurrences).

### 2. Statuts, début et fin

Trois transitions (docs) : `SCHEDULED` → `ACTIVE`, `ACTIVE` → `COMPLETED`, `SCHEDULED` → `CANCELED`. Toute autre est refusée.

| Ce qui fait changer le statut | Stage, vocal | Externe |
| --- | --- | --- |
| `PATCH` du bot (`status`), gestes `StartScheduledEvent`, `EndScheduledEvent`, `CancelScheduledEvent` du seed | oui | oui |
| l'horloge atteint `scheduled_start_time` | **rien** : aucun début automatique documenté | → `ACTIVE`, par la passe |
| l'horloge atteint `scheduled_end_time` | rien | → `COMPLETED`, par la passe |
| le salon se vide ; l'heure est passée depuis « quelques heures » | rien : durée non documentée, le seed le dit | — |

- **La passe** est celle de l'ADR 0021, § 6, étendue : après les sondages échus et avant les archivages de fils, elle
  démarre puis termine les événements **externes** échus, par échéance puis par ID, un fait par changement de statut
  (deux pour un événement dont le début et la fin sont passés). Mêmes déclencheurs, mêmes exceptions, même écart avec
  l'ADR 0003. Avec l'horloge par défaut, figée, rien ne commence seul, **sauf** un événement externe seedé avec un
  début déjà passé : la première opération qui suit le démarre, et `StartScheduledEvent` lève ensuite.
- **Démarrer un événement de stage ouvre la scène** (§ 4). Un événement vocal ne crée rien.
- *Rejetés* : démarrer à l'heure un événement de stage ou vocal (déduction : les docs ne l'annoncent que pour
  l'externe) ; des durées inventées pour l'annulation et la fin automatiques ; finir l'événement dès que le salon se
  vide (Discord attend, et un bot qui sort et revient perdrait son événement) ; un minuteur (ADR 0020, § 5).

### 3. Inscrits

- **Par le seed seulement** : un bot ne s'inscrit pas (aucune route). `SubscribeToScheduledEvent(eventId, userId)` et
  `UnsubscribeFromScheduledEvent`, un appel, un fait, un event ; un geste sans effet lève (04G).
- **Qui** : un membre de la guilde qui n'est pas un bot ; tant que l'événement n'est pas terminé. Une inscription
  survit au départ du membre (`member` est documenté « if any »).
- `user_count` n'est rendu que par les deux routes qui le demandent (`with_user_count`), jamais par la Gateway (hypothèse).

### 4. Stage instance

- **Une par salon stage** au plus (ADR 0013, type 13) : sujet, `privacy_level` (2 par défaut), événement lié. La guilde
  n'a pas besoin de `COMMUNITY` au-delà de ce qu'exige déjà la création du salon par le bot (ADR 0018 ; UR-173).
- **Modérateur de scène** (docs) : `MANAGE_CHANNELS`, `MUTE_MEMBERS` et `MOVE_MEMBERS` dans le salon, les trois, pour
  créer, modifier et supprimer. Lire ne demande que l'accès au salon.
- **Scène et événement vont ensemble.** Démarrer un événement de stage crée la scène de son salon (sujet : le nom de
  l'événement) ; une scène déjà ouverte le refuse (`180002`). Créer une scène avec `guild_scheduled_event_id` démarre
  cet événement, qui doit être celui du salon, de type stage et `SCHEDULED`. Ensuite l'un ne finit pas sans l'autre :
  terminer ou supprimer l'événement ferme la scène, fermer la scène termine l'événement. Un seul commit, deux faits.
- **Fin** : route `DELETE`, geste `CloseStage`, fin de l'événement lié, suppression du salon. **Pas** quand le salon se
  vide ni faute d'orateur : durée non documentée (§ 2).
- Ouvrir ou fermer une scène ne touche à aucun état vocal : `suppress` reste ce que l'entrée dans un stage a posé
  (UR-144). `send_start_notification` est lu et sans effet. Aucun message système de stage (types 27, 28, 29, 31) n'est
  écrit : les docs ne disent ni quand ni où Discord les poste (§ 10).

### 5. Auto-modération : règles

- **Entité de guilde** : nom, créateur, `event_type`, `trigger_type` (immuable), `trigger_metadata`, actions, `enabled`
  (faux par défaut), rôles et salons exemptés. Bornes de la spec ; au plus 6 règles `KEYWORD` et 1 de chaque autre type.
- **Rien n'est compilé ni évalué** : jokers et regex sont stockés et rendus tels quels, sans contrôle de syntaxe.
- **Seed** : une règle s'écrit avec le type de NetCord, `AutoModerationRuleProperties`, contrôlée comme le corps de la
  route, sur le modèle des composants et du sondage (amendement 04I ; ADR 0021, § 2). *Rejeté* : une classe d'options
  propre, second vocabulaire pour ce que NetCord dit déjà.
- `AUTO_MODERATION` n'est pas ajoutée aux `features` de la guilde (ADR 0018 : pas de cascade) : écart noté.

### 6. Auto-modération : déclenchement

`TriggerAutoModeration(ruleId, content, authorId, matchedKeyword, matchedContent)`, sur les poignées de salon de guilde
qui portent des messages : « ce membre écrit ceci ici, et cette règle se déclenche ».

- **Refus** (`InvalidOperationException`, rien d'écrit) : règle absente, d'une autre guilde, désactivée ou qui ne porte
  pas sur les messages (`event_type` 2) ; auteur non membre, ou bot ; auteur ou salon exempté par la règle. Le geste ne
  vérifie **pas** que le contenu correspond au filtre : c'est ce que le test affirme.
- **Effets, dans un commit** : le message est créé comme par `Message`, sauf si la règle le bloque (le geste rend alors
  `null`) ; puis, par type d'action croissant, l'alerte (un message de type 24 dans son salon) et le timeout du membre,
  propriétaire et administrateur exceptés (ADR 0019, § 4). Le message est contrôlé comme celui de `Message` même bloqué.
- **Un fait par action exécutée**, avec la règle, le membre, le salon, le contenu, le mot et l'extrait tels que le test
  les donne, l'ID du message (absent s'il est bloqué) et celui de l'alerte (action 2 seulement).
- **Hors du geste** : les règles de profil (`event_type` 2), la modification d'un message, le message **du bot**. Le
  fake ne répond donc jamais `200000` : un test qui veut ce refus l'injecte par `discord.Rest.Intercept` (ADR 0005).
- *Rejetés* : les options A et B ; C plus l'évaluation de `keyword_filter` seul, dont les jokers sont documentés (des
  règles se déclencheraient seules et d'autres jamais, et un message seedé pour autre chose pourrait disparaître) ; une
  option de `SeededMessageOptions` (un message bloqué n'a pas d'ID à rendre) ; vérifier que `matchedKeyword` est dans
  la règle (les `presets` n'ont pas de liste).

### 7. REST

- **Événements** (six routes, sous-ressources de guilde) : aucune permission déclarée, toutes dépendent du type et du
  salon. L'opération juge, après l'existence de l'événement (`10070`) : pour créer, `CREATE_EVENTS` ; pour modifier ou
  supprimer, `MANAGE_EVENTS`, ou `CREATE_EVENTS` si le bot l'a créé ; lues dans le salon pour un événement de stage (avec
  les trois permissions du modérateur) ou vocal, dans la guilde pour un externe : 403 `50013`. Lire : événement vu (§ 1).
  **Le salon est résolu avant qu'on y lise une permission** : absent, inconnu, d'une autre guilde ou du mauvais type, il
  répond son refus (`50035`, `10003`, `50024`) avant tout `50013`. Un `PATCH` est jugé sur l'événement tel qu'il est,
  puis, si le type ou le salon change, dans le salon d'arrivée une fois résolu. *Rejeté* : lire les permissions dans la
  guilde quand le salon ne se résout pas (un `50013` masquerait la faute du corps).
- **Stage** (quatre routes, hors de toute portée : le salon est dans le corps ou n'est pas sous `/channels`) :
  l'opération juge l'accès au salon (`50001`) puis le modérateur (`50013`) ; `150006` pour une scène déjà ouverte,
  `10067` sans scène.
- **Règles** (cinq routes) : `MANAGE_GUILD` déclarée ; une action `TIMEOUT` demande en plus `MODERATE_MEMBERS`, jugée
  par l'opération.
- **Ordre** : celui de l'ADR 0019, § 2. Statuts : 404 pour `10067` et `10070`, 400 pour `30038`, `150006`, `180000`,
  `180002`, tous supposés.
- **Invitations.** `guild_scheduled_event` d'une invitation reste à **M4-REST-03B**, qui dépend désormais du lot 07A.
  Règle fixée ici : rendu quand `guild_scheduled_event_id` nomme un événement `SCHEDULED` ou `ACTIVE` de la guilde de
  l'invitation, omis sans erreur sinon (`invite.mdx` : « only included if […] contains a valid […] id »).

### 8. Gateway

| Faits | Dispatchs | Intent | Condition sur le bot |
| --- | --- | --- | --- |
| événement créé, modifié, supprimé | `GUILD_SCHEDULED_EVENT_CREATE`, `_UPDATE`, `_DELETE` (l'objet) | `GUILD_SCHEDULED_EVENTS` | événement vu, au commit du fait |
| inscription, désinscription | `GUILD_SCHEDULED_EVENT_USER_ADD`, `_USER_REMOVE` | `GUILD_SCHEDULED_EVENTS` | la même |
| scène ouverte, modifiée, fermée | `STAGE_INSTANCE_CREATE`, `_UPDATE`, `_DELETE` | `GUILDS` | aucune (hypothèse, celle des états vocaux : UR-214) |
| règle créée, modifiée, supprimée | `AUTO_MODERATION_RULE_CREATE`, `_UPDATE`, `_DELETE` | `AUTO_MODERATION_CONFIGURATION` | `MANAGE_GUILD` (documenté) |
| action exécutée | `AUTO_MODERATION_ACTION_EXECUTION` | `AUTO_MODERATION_EXECUTION` | `MANAGE_GUILD` (documenté) |

- **Visibilité** : complète l'ADR 0019, § 7, sans la modifier. La condition se juge au commit du fait ; rien n'est
  rattrapé quand la vue d'un salon ou une permission change ensuite.
- **`MESSAGE_CONTENT`** : sans l'intent, `content` et `matched_content` d'une exécution sont vides (documenté).
  L'alerte de type 24 et le message non bloqué suivent les règles des messages.
- **`GUILD_CREATE`** : `guild_scheduled_events`, les événements `SCHEDULED` et `ACTIVE` que le bot voit ;
  `stage_instances`, les scènes ouvertes. Aucune règle d'auto-modération n'y figure (docs).

### 9. Seed

Appelant `Fixture` : ni permission ni journal REST, les faits des § 1 à § 6. Les gestes d'événement sont sur la **guilde**
et prennent un ID, pour valoir aussi sur l'événement que le bot a créé par REST, comme `Vote` prend un ID de message.
*Rejetés* : une poignée `SeededScheduledEvent` (inutilisable sur l'événement du bot, le cas courant) ; un geste unique à
`entityType` (des combinaisons que deux gestes évitent : le salon dit stage ou vocal) ; `SetScheduledEventStatus(status)`
(trois verbes se lisent mieux, et `EndPoll` existe) ; un événement né actif, une scène née avec un événement (les gestes
y pourvoient) ; une classe d'options pour une seule description.

### 10. Hors périmètre

Les routes d'exceptions de récurrence et de compteurs (➖ : NetCord ne les appelle pas) et `10071` ; les routes
`/guilds/{guild_id}/voice-states/…` (orateurs, demande de parole), lignes de parité à part ; `20031`, `200000`, `200001`
et `240000`, aucun contenu n'étant jugé ; la notification de début d'une scène et ses messages système (`STAGE_START`
27, `STAGE_END` 28, `STAGE_SPEAKER` 29, `STAGE_TOPIC` 31), à sonder avant de les modéliser ; le journal d'audit
(M4-REST-08).

### 11. Lots

| ID | Agent | Contenu | Dépend de | Parité |
| --- | --- | --- | --- | --- |
| M4-REST-07A | rest-implementer | § 1 à § 3, § 7 (événements), § 9 : entité, statuts, inscrits, 100, passe des externes, faits et leur silence, salon supprimé, projection ; `Rest/Routes/ScheduledEvents/` ; seed des événements | M4-ADR-22, M4-REST-06A | `rest.md` : six routes ; `errors.md` : `10070`, `30038`, `180000` |
| M4-REST-07B | rest-implementer | § 4, § 7 (stage) : entité, modérateur, lien avec l'événement, salon supprimé, faits, projection ; `Rest/Routes/StageInstances/` ; `OpenStage`, `CloseStage` | 07A | `rest.md` : quatre routes ; `errors.md` : `10067`, `150006`, `180002` |
| M4-REST-07C | rest-implementer | § 5, § 6, § 7 (règles) : entité, bornes, déclenchement et ses effets, faits réservés à `MANAGE_GUILD` ; `Rest/Routes/AutoModeration/` ; `AutoModerationRule`, `TriggerAutoModeration` | 07B (`State/` : tâches sérialisées) | `rest.md` : cinq routes ; `errors.md` : ➖ `200000`, `200001` |
| M4-REST-07D | gateway-implementer | § 8 pour les événements et les scènes : huit traductions, deux tableaux de `GUILD_CREATE` ; rien dans `State/` | 07B | `gateway.md` : huit events, `GUILD_CREATE` |
| M4-REST-07E | gateway-implementer | § 8 pour l'auto-modération : quatre traductions, forme par session sans `MESSAGE_CONTENT` | 07C, 07D | `gateway.md` : quatre events, `message-content` |

07A, 07B et 07C se suivent : ils écrivent dans `State/`, `Seed/` et `state.md` (07C ne dépend de 07B que par là : leur
ordre peut s'inverser). 07D peut courir avec 07C. **Hypothèses à confirmer** : SE1 à SE17, SI1 à SI10 et AM1 à AM12 dans
[`rest-validation.md`](../technical/rest-validation.md) ; en corriger une change une ligne de table, pas le modèle.

## API publique proposée

```csharp
// SeededGuild
/// <summary>Creates an external scheduled event: it happens at a place that is not a channel, and has an end.</summary>
/// <remarks>Once the clock passes its start, then its end, the next request or seed gesture starts it, then completes it. A start
/// already in the past counts, even with the default frozen clock: <c>StartScheduledEvent</c> then throws, the event being active.</remarks>
public ulong ScheduledEvent(
    string name, ulong creatorId, string location, DateTimeOffset start, DateTimeOffset end, ulong? id = null, string? description = null);
/// <summary>Makes a member of the guild mark their interest in a scheduled event, whoever created it. A bot cannot subscribe.</summary>
public void SubscribeToScheduledEvent(ulong eventId, ulong userId);
/// <summary>Removes the interest of a member: the counterpart of <c>SubscribeToScheduledEvent</c>.</summary>
public void UnsubscribeFromScheduledEvent(ulong eventId, ulong userId);
/// <summary>Starts a scheduled event now, as its host would. Starting a stage event opens the stage of its channel.</summary>
/// <remarks>The fake never starts a stage or voice event by itself; an external event also starts when the clock passes its start.</remarks>
public void StartScheduledEvent(ulong eventId);
/// <summary>Completes an active scheduled event, as its host would or as Discord does once its channel has emptied.</summary>
public void EndScheduledEvent(ulong eventId);
/// <summary>Cancels an event that has not started, as a moderator would or as Discord does hours after a missed start.</summary>
public void CancelScheduledEvent(ulong eventId);
/// <summary>Deletes a scheduled event, whatever its status, as a moderator would.</summary>
public void DeleteScheduledEvent(ulong eventId);
// All six take the ID of any event of the guild: one the seed created, or one the bot created through REST.
/// <summary>Creates an auto moderation rule, written with NetCord's own type and checked like the body of the route.</summary>
/// <param name="creatorId">The member who created the rule, or <see langword="null"/> for the guild owner.</param>
/// <remarks>No content is ever matched against a rule: see <c>TriggerAutoModeration</c>. A rule is disabled unless it says otherwise.</remarks>
public ulong AutoModerationRule(AutoModerationRuleProperties rule, ulong? creatorId = null, ulong? id = null);

// SeededVoiceChannel (voice and stage channels)
/// <summary>Creates a scheduled event hosted in this channel: a stage event in a stage channel, a voice event otherwise.</summary>
public ulong ScheduledEvent(
    string name, ulong creatorId, DateTimeOffset start, DateTimeOffset? end = null, ulong? id = null, string? description = null);
/// <summary>Opens the stage of this stage channel, as a stage moderator would, and returns the ID of the stage instance.</summary>
public ulong OpenStage(string topic, ulong? id = null);
/// <summary>Closes the stage, as a moderator would or as Discord does once no speaker is left. Completes its scheduled event.</summary>
public void CloseStage();

// SeededTextChannel, SeededVoiceChannel, SeededThread
/// <summary>Makes a member write a message that triggers an auto moderation rule of the guild, and runs the actions of the rule.</summary>
/// <param name="matchedKeyword">The word or phrase of the rule that matched, reported as it is; never checked against the rule.</param>
/// <returns>The ID of the message, or <see langword="null"/> when the rule blocks it: a blocked message does not exist.</returns>
/// <remarks>The fake matches nothing by itself: this gesture is the only way a rule triggers. One AUTO_MODERATION_ACTION_EXECUTION per action that runs.</remarks>
public ulong? TriggerAutoModeration(
    ulong ruleId, string content, ulong authorId, string? matchedKeyword = null, string? matchedContent = null);
```

Exceptions : `ArgumentException` et ses dérivées avant toute écriture (nom, dates, règle que la route refuserait) ;
`ObjectDisposedException` ; `InvalidOperationException` pour un refus de l'état ou un geste sans effet, rien d'écrit par
le geste (listes dans `state.md`).

Exemple d'usage dans un test (pseudo-code) :

```csharp
async Task EventsStagesAndAutoModeration_ReachTheBot()                    // needs M4-REST-07A to 07E
{
    var clock = new FakeTimeProvider(DateTimeOffset.Parse("2026-01-01T00:00:00Z"));
    await using var discord = FakeDiscord.Create(new() { TimeProvider = clock });
    var guild = discord.Seed.Guild("Test", features: [GuildFeatures.Community]);
    var alice = guild.Member("alice");
    var (general, modLog, stage) = (guild.TextChannel("general"), guild.TextChannel("mod-log"), guild.StageChannel("town-hall"));
    using var client = await ConnectAsync(discord);                       // test helper: StartAsync, then Gateway.WaitForReadyAsync
    var statuses = new List<GuildScheduledEventStatus>();
    var executions = new List<AutoModerationActionExecutionEventArgs>();
    client.GuildScheduledEventUpdate += e => { statuses.Add(e.Status); return default; };
    client.AutoModerationActionExecution += e => { executions.Add(e); return default; };

    // An external event of the bot starts when the clock reaches it; a member subscribes meanwhile.
    var meetup = await client.Rest.CreateGuildScheduledEventAsync(guild.Id,
        new("Meetup", GuildScheduledEventPrivacyLevel.GuildOnly, clock.GetUtcNow().AddHours(1), GuildScheduledEventEntityType.External)
        { Metadata = new("Paris"), ScheduledEndTime = clock.GetUtcNow().AddHours(3) });
    guild.SubscribeToScheduledEvent(meetup.Id, alice);                    // GUILD_SCHEDULED_EVENT_USER_ADD
    clock.Advance(TimeSpan.FromHours(2));
    var started = await client.Rest.GetGuildScheduledEventAsync(guild.Id, meetup.Id, withUserCount: true);
    // A stage event of a member never starts by itself: its host starts it, which opens the stage.
    var townHall = stage.ScheduledEvent("Town hall", alice, clock.GetUtcNow().AddMinutes(-5));
    guild.StartScheduledEvent(townHall);                                  // STAGE_INSTANCE_CREATE, GUILD_SCHEDULED_EVENT_UPDATE
    var topic = (await client.Rest.GetStageInstanceAsync(stage.Id)).Topic;
    stage.CloseStage();                                                   // completes the event
    // A rule set up by the owner blocks a message of alice, alerts #mod-log and times her out.
    var rule = guild.AutoModerationRule(new("No spoilers", AutoModerationRuleEventType.MessageSend, AutoModerationRuleTriggerType.Keyword,
        [new(AutoModerationActionType.BlockMessage), new(AutoModerationActionType.SendAlertMessage) { Metadata = new() { ChannelId = modLog.Id } },
         new(AutoModerationActionType.Timeout) { Metadata = new() { DurationSeconds = 60 } }])
        { Enabled = true, TriggerMetadata = new() { KeywordFilter = ["*spoiler*"] } });
    var blocked = general.TriggerAutoModeration(rule, "a big spoiler", alice, matchedKeyword: "*spoiler*", matchedContent: "spoiler");
    await discord.Gateway.FlushAsync();

    Assert.Equal((GuildScheduledEventStatus.Active, 1, "Town hall"), (started.Status, started.UserCount, topic));
    Assert.Equal([GuildScheduledEventStatus.Active, GuildScheduledEventStatus.Active, GuildScheduledEventStatus.Completed], statuses);
    Assert.Null(blocked);                                                 // nothing was posted in #general
    Assert.Equal(3, executions.Count);                                    // one per action; the alert one names its message
    Assert.NotNull((await client.Rest.GetGuildUserAsync(guild.Id, alice)).TimeOutUntil);
}
```

## Conséquences

- **Positif.** Un bot à événements, à scène ou de modération se teste de bout en bout : il crée, un membre s'inscrit en
  une ligne, l'heure d'un événement externe suit l'horloge du test, une scène s'ouvre avec son événement, et une règle
  « se déclenche » avec ses vrais effets dans l'état. Aucun moteur de filtrage à tenir, aucun type public nouveau,
  aucun type NetCord hérité, aucune dépendance. Douze gestes, tous d'une ligne.
- **Négatif.** Le fake ne dit jamais si un contenu aurait été bloqué : le test l'affirme, et une règle mal écrite n'est
  pas détectée. Un message du bot n'est jamais bloqué. Les fins que Discord décide seul (salon vide, heure manquée,
  scène sans orateur) n'arrivent que par un geste. Le début d'un événement externe part à l'opération suivante, pas à
  l'heure dite. La récurrence est absente, et NetCord ne peut pas convertir un événement en externe (§ 1). Huit gestes
  de plus sur `SeededGuild`. La plupart des statuts, des ordres d'events, le sort d'un événement terminé et la forme
  de l'alerte de type 24 sont des hypothèses.
- **ADR antérieures.** Complète l'ADR 0013 (stage), l'ADR 0019, § 7 et l'amendement 04G de l'ADR 0004 ; étend la passe
  de l'ADR 0021, § 6, donc **s'écarte de l'ADR 0003** sur les deux mêmes phrases (une lecture ne produit pas de fait ;
  un refus n'écrit rien). Fixe pour M4-REST-03B la règle de `guild_scheduled_event`. Aucun texte ne change.
- **AOT, déterminisme.** Des DTO de plus dans les contextes source-generated ; la règle du seed se lit par ses
  propriétés publiques, sans réflexion ; aucune `Regex` à l'exécution ; échéances lues sur l'horloge de l'état, ID du
  générateur.
- **Parité.** Prépare, sans les promouvoir : `rest.md`, quinze routes (⬜) et la note de `GET /invites/{code}` ;
  `gateway.md`, douze events (⬜), `GUILD_CREATE` et la ligne `MESSAGE_CONTENT` ; `errors.md`, lignes à créer pour
  `10067`, `10070`, `30038`, `150006`, `180000`, `180002`, ➖ justifiés pour `10071`, `20031`, `200000`, `200001`.
- **Tâches.** M4-REST-07 est remplacée par M4-REST-07A à 07E (§ 11) ; M4-REST-03B dépend de 07A. À créer aussi : scénarios
  de sonde (`discord-prober` ; déclencher une règle demande un message d'utilisateur, donc une procédure manuelle),
  lignes d'erreurs (`parity-auditor`), conformité des trois objets (`test-engineer`), recettes (`docs-writer`).
