# 0023 — Journal d'audit : entrées, raison, lecture, event Gateway

- **Statut** : Acceptée
- **Date** : 2026-12-30
- **Auteur** : agent `architect`
- **Tâches liées** : M4-ADR-23 ; M4-REST-08 (découpée en M4-REST-08A à 08F) ; M4-REST-07A à 07C, M4-REST-05E
- **Points utilisateur** (`docs/user-review.md`) : UR-027, UR-120, UR-210 (hypothèses reprises) ; UR-242 (auteur d'un
  geste du seed, geste sans auteur muet, fusion des entrées, étendue de `changes`), UR-243 à UR-245 (hypothèses à sonder)

> Cette ADR porte la décision. Modèle interne, table des actions par opération, clés de `changes`, ordre des refus, forme
> du rendu et statut de chaque hypothèse (AL1 à AL20) : [`state.md`](../technical/state.md),
> [`rest-validation.md`](../technical/rest-validation.md) et [`gateway.md`](../technical/gateway.md), « Journal d'audit »
> ([ADR 0016](0016-documentation-governance.md)).

## Contexte

Le fake n'a pas de journal d'audit. `GET /guilds/{guild_id}/audit-logs` n'est pas liée, `GUILD_AUDIT_LOG_ENTRY_CREATE`
n'est jamais produit, et `X-Audit-Log-Reason` est lu, décodé, puis jeté, sauf par les bans qui en font leur raison. Un
développeur ne peut donc ni vérifier la raison que son bot donne à un ban ou à une expulsion, ni tester un bot de
modération qui lit le journal pour savoir **qui** a supprimé un message ou banni un membre, ni un bot qui réagit à
l'event du journal.

Sources : `discord-api-docs` @ `391bea74` (`audit-log.mdx`, `gateway-events.mdx`, `permissions.mdx`, `change-log.mdx`,
et la mention « supports the `X-Audit-Log-Reason` header » de chaque ressource), `discord-api-spec` @ `1d9e9cc2`,
`netcord` @ `92e737cb`.

- **Discord** : une entrée par action d'administration (`action_type`, `user_id`, `target_id`, `changes`, `options`,
  `reason`), gardée 45 jours ; six actions **fusionnent** (« requests by the same user in quick succession update the
  data of the original entry », sans event ni nouvelle raison) ; la lecture et l'event exigent `VIEW_AUDIT_LOG`. Les
  docs ne disent ni la durée de la fusion, ni les clés de `changes` (« none are guaranteed to be present »), ni la cible
  de chaque action, ni ce qui n'écrit rien, ni l'ordre de l'event par rapport à celui du geste.
- **Spec ↔ docs** : la spec ajoute un filtre `target_id` et rend les huit listes de la réponse obligatoires ; les docs ne
  citent pas `DELETE` d'un message ni d'un événement parmi les routes qui prennent la raison.
- **NetCord** : `RestClient.GetGuildAuditLogAsync` pagine par `before`, par lots de 100 ; `RestAuditLogEntry.User` lit
  `Data.Users[UserId]` et **lève** si l'auteur manque à `users` ; chaque liste devient un dictionnaire par ID (ni `null`,
  ni doublon). `GatewayClient.GuildAuditLogEntryCreate` rend un `AuditLogEntry`. `RestRequestProperties.AuditLogReason`
  est encodé par `Uri.EscapeDataString`. `AuditLogEvent` ignore les types 16, 33, 130 à 132, 146, 192 et 193.
- **Le dépôt** : un fait (`StateChange`, ADR 0003) porte l'état **après** la mutation, jamais l'auteur ni l'état d'avant ;
  le même fait sert à plusieurs causes (`MemberRemoved` : départ, expulsion, ban ; `MessageDeleted` : auteur, modérateur,
  purge) et une cause en publie plusieurs (un rôle supprimé : un `MemberUpdated` par membre). Les gestes du seed
  (`Fixture`) n'ont pas d'auteur, sauf ceux qui le nomment déjà (`Pin`, `Invite`).

## Options

### Option A — entrées dérivées des faits publiés

Une traduction centrale, dans `Publish`, comme celle de la Gateway, sans toucher aux opérations. Rejetée : un fait dit
un **effet**, une entrée dit une **cause**. Il faudrait ajouter à chaque fait l'auteur, la raison, l'état d'avant et la
cause (pour qu'un ban ne donne pas aussi une expulsion et une suppression par message purgé) : toutes les opérations
seraient touchées quand même, et la règle serait dispersée dans les faits.

### Option B — l'opération écrit son entrée ; auteur et raison hors des signatures (retenue)

Chaque opération journalisée appelle l'enregistreur de l'état dans son commit, avec l'action, la cible et l'avant/après
qu'elle a déjà en main. L'auteur et la raison ne sont pas des paramètres : ils suivent le flot d'exécution, posés par le
pipeline REST autour du handler et par le geste du seed qui nomme son auteur. `changes` se calcule par comparaison de
deux snapshots.

### Options C et D — auteur et raison en paramètres ; entrées écrites par le test

C : explicite, mais environ cinquante signatures et leurs deux cents appels changent pour deux valeurs que seule la fin
de l'opération lit ; rejetée pour son coût, sans gain de fidélité. D : `guild.AuditLogEntry(action, userId, …)`, sans
lien avec les mutations ; rejetée, car la raison d'un ban du bot ne s'y retrouverait pas, et un geste et son entrée
pourraient se contredire.

## Décision

**Option B.** Dix points.

### 1. Origine d'une entrée

- **Une entrée s'écrit quand une opération a un auteur et a changé quelque chose.** Sans auteur, ou sans effet, rien.
- **L'auteur et la raison** forment une origine attachée au flot d'exécution (comme la marque de flot de l'amendement
  09D) : le pipeline REST la pose autour du handler pour une requête d'écriture du bot (son ID, la raison de
  l'en-tête) ; un geste du seed la pose quand il nomme son auteur (§ 8).
- **Deux exclusions** : une route dont le chemin porte un jeton (webhook, interaction) n'en reçoit pas, même quand le
  client y joint le jeton du bot, ce que fait toujours NetCord ; la passe des échéances la suspend, car ce que l'horloge
  fait n'a pas d'auteur, même pendant la requête qui le constate.
- **L'opération** prépare ses entrées après ses refus et avant sa première écriture (fusion, ID du générateur de
  Snowflakes : tout ce qui peut lever), puis les enregistre après ses faits. L'entrée fait partie du commit, l'ordre
  des ID est celui des entrées, et un ID réservé peut rester inutilisé (ADR 0003).
- **Ce qui manque au code** : toutes les opérations journalisées prennent ces deux appels, famille par famille (§ 9) ;
  celles qui modifient prennent en plus le snapshot d'avant. Aucune signature d'opération ne change, aucun handler
  non plus. Une opération pas encore équipée n'écrit rien : la limite est déclarée dans sa ligne de parité.
- *Rejetés* : l'option A ; une entrée écrite hors du commit (un lecteur verrait le ban sans son entrée).

### 2. Étendue de `changes`

| Niveau | Actions | `changes` et `options` |
| --- | --- | --- |
| documenté | `options` de 13 à 15, 26, 27, 72 à 75 et 143 à 145 ; `changes` de 25 ; absence de `changes` de 20, 22, 23, 26, 27, 72 à 75 | les tables « Optional Audit Entry Info » et « Audit Log Change Exceptions » : `count`, `channel_id`, `message_id`, `id`, `type`, `role_name`, `$add`, `$remove` ; aucun `changes` là où la table des actions ne nomme pas d'objet |
| champs de l'objet, clés **supposées** | `changes` de 24 (`nick`, `communication_disabled_until`, `mute`, `deaf`) et de 13 à 15 (`id`, `type`, `allow`, `deny`) ; guilde (1), salons (10 à 12), rôles (30 à 32), invitations (40, 42), webhooks (50 à 52), emojis (60 à 62), stickers (90 à 92), fils (110 à 112), scènes (83 à 85), événements (100 à 102), règles (140 à 142) | une clé par champ de l'objet documenté que le fake stocke : à la création, chaque champ non nul en `new_value` ; à la suppression, en `old_value` ; à la modification, les seuls champs qui diffèrent |
| compteur seul | positions (16, 33) | `count`, sans `changes` |
| jamais produit | 21, 28, 41, 80 à 82, 121, 130 à 132, 146, 150 et suivants | le fake n'a pas le geste, ou personne ne peut le faire par REST |

- Une modification dont `changes` serait vide n'écrit pas d'entrée.
- Les valeurs ont la forme JSON du champ de l'objet (Snowflake et permissions en chaîne). Les clés du deuxième niveau
  ne sont pas documentées : c'est une hypothèse, **notée dans chaque ligne de parité**.
- *Rejeté* : un `changes` vide partout (le bot qui journalise « ancien nom, nouveau nom » ne se testerait pas).

### 3. Auteur, silences et fusion

- **Auteur** : le bot pour une requête REST du bot ; le membre nommé pour un geste du seed (§ 8).
- **N'écrit rien** (hypothèses, sauf mention) : un message supprimé par son auteur ; un départ volontaire, celui du bot
  compris ; ce qu'une autre action emporte (messages purgés par un ban, expulsion implicite d'un ban, salons, fils,
  invitations et webhooks d'un salon supprimé, membres d'un rôle supprimé) ; ce que l'horloge fait seule (archivage,
  expiration, échéance d'un événement) ; un ban répété ; tout ce qui se passe hors d'une guilde.
- **Un `PATCH` de membre** donne une entrée par nature de changement : `MEMBER_UPDATE` (pseudo, timeout, `mute`,
  `deaf`), `MEMBER_MOVE` ou `MEMBER_DISCONNECT`, et **une** `MEMBER_ROLE_UPDATE` par requête, avec au plus un `$add`
  et un `$remove` qui portent chacun le tableau de leurs rôles (« a single administrative action », « `new_value` is
  an array » ; hypothèse). Un ban en masse, une entrée par banni. *Rejeté* : une entrée par rôle, lecture stricte de
  « only one change: a member is either added or removed from a specific role », en tension avec ce qui précède.
- **Fusion** (documentée pour `MESSAGE_DELETE`, `MESSAGE_BULK_DELETE`, `MEMBER_MOVE`, `MEMBER_DISCONNECT` et les deux
  actions de positions) : une action du même auteur, sur la même cible et dans le même salon, moins de **cinq minutes**
  d'horloge après la création de l'entrée, ajoute à son `count` au lieu d'en créer une. L'entrée garde son ID et sa
  raison, aucun event ne part. La durée est une hypothèse (les docs disent « in quick succession ») ; avec l'horloge
  par défaut, figée, deux suppressions du même genre fusionnent toujours.
- *Rejetés* : ne jamais fusionner (le piège connu des bots « qui a supprimé ce message » ne se verrait pas en test) ;
  fusionner sans limite de temps (un test ne pourrait pas obtenir deux entrées).

### 4. Raison

- L'en-tête `X-Audit-Log-Reason`, décodé de son encodage URL (déjà fait par le pipeline), devient `reason` de l'entrée.
  Vide ou fait d'espaces : pas de raison.
- **Plus de 512 caractères** après décodage : 400 `50035` sur `reason`, au rang de la validation du corps, avant toute
  écriture (forme du refus : hypothèse). Jugé sur les seules requêtes qui reçoivent une origine (§ 1) : ni un `GET`,
  ni une route à jeton.
- **Routes** : la raison est prise par toute route dont l'opération écrit une entrée, que les docs la citent ou non
  (`DELETE` d'un message : hypothèse) ; ailleurs elle est sans effet.
- Le champ `reason` d'un corps ou d'une query, retiré en v10 (`change-log.mdx`), est ignoré comme toute clé inconnue.
- La raison d'un ban reste celle de l'en-tête : le ban et son entrée la partagent.

### 5. Lecture REST

- `GET /guilds/{guild_id}/audit-logs` : sous-ressource de guilde, `VIEW_AUDIT_LOG` déclarée par la liaison (403 `50013`).
- **Filtres** : `user_id`, `action_type`, `target_id` (spec seule), `before`, `after`, `limit` de 1 à 100 (50). Ordre
  documenté : ID décroissant, croissant avec `after` ; les deux ensemble : `before` seul compte (hypothèse).
- **Objets liés** : les huit listes sont toujours présentes. `users` contient l'auteur et l'utilisateur visé de chaque
  entrée rendue, sans doublon (NetCord lève sinon) ; `webhooks`, `threads`, `guild_scheduled_events` et
  `auto_moderation_rules`, les objets visés qui existent encore ; `integrations` et `application_commands` restent
  vides, le fake n'ayant ni intégration ni entrée de permissions de commande.

### 6. Rétention

Simulée, à la lecture : une entrée créée depuis plus de 45 jours d'horloge n'est plus rendue. Aucun fait, aucun
minuteur ; avec l'horloge par défaut rien n'expire. *Rejeté* : tout rendre ; une passe d'échéances (rien à annoncer).

### 7. Gateway

- Un fait par entrée **créée**, jamais pour une fusion (documenté) ; `GUILD_AUDIT_LOG_ENTRY_CREATE` porte l'entrée et
  `guild_id`, sous l'intent `GUILD_MODERATION` déjà dans la table.
- **Réservé** au bot qui a `VIEW_AUDIT_LOG` au moment du fait (documenté ; jugé dans l'état, ADR 0019, § 7).
- **Ordre** : après les faits du geste, avant ceux que le suivi de la vue ajoute en fin de commit (hypothèse).
- L'entrée est déjà lisible par REST quand l'event principal part : Discord, lui, peut tarder. Un bot qui lit le
  journal dans son handler de `GUILD_MEMBER_REMOVE` réussit toujours contre le fake.

### 8. Gestes du seed

- **Un geste écrit une entrée quand il nomme son auteur.** Ceux qui le nomment déjà l'écrivent toujours : `Pin`
  (`MESSAGE_PIN`), `Invite` (`INVITE_CREATE`), le créateur d'un événement (ADR 0022).
- Les neuf gestes d'un modérateur prennent `moderatorId` et `reason`, facultatifs : `Ban`, `RemoveMember`,
  `SetMemberRoles`, `SetMemberNickname`, `SetMemberTimeout`, `SetMemberMute`, `SetMemberDeaf`, `DeleteInvite`,
  `DeleteMessage`. Sans `moderatorId`, ils restent ce qu'ils sont : un départ, une suppression par l'auteur, un état
  posé, **sans entrée**, ban compris. Les builders (`TextChannel`, `Role`, `Emoji`…) n'en écrivent jamais.
- Le modérateur est un membre de la guilde, le bot compris ; ni ses permissions ni la hiérarchie ne sont jugées, comme
  pour tout geste du seed. Modérateur égal à la cible : `RemoveMember` et `DeleteMessage` n'écrivent rien (un départ,
  une suppression par l'auteur) ; `Ban` et les `SetMember*` écrivent leur entrée, auteur et cible confondus.
- `RemoveMember` garde son nom unique (amendement 04F) : c'est le modérateur nommé qui en fait une expulsion.
- *Rejetés* : une portée ambiante publique (`using (discord.Seed.ActingAs(mod)) …`), où la raison d'un ban entrerait
  en conflit avec celle de la portée ; le propriétaire pour auteur par défaut (tout test existant recevrait un event de
  plus) ; un type `SeededModerator` qui doublerait les gestes.

### 9. Lots de M4-REST-08

Un seul lot écrit dans `State/` à la fois. **M4-REST-07A à 07C passent avant 08A** : ils occupent `State/`, `Seed/` et
les mêmes fichiers techniques. Ils n'ont rien à fournir d'avance et continuent d'accepter la raison sans rien stocker ;
08F ajoute une ligne à leurs opérations, qui ont déjà l'avant et l'après en main.

| Lot | Agent | Dépend de | Contenu | Parité |
| --- | --- | --- | --- | --- |
| M4-REST-08A | rest-implementer | M4-REST-07C | modèle, origine, enregistreur, rétention, fait et sa réserve, raison, route de lecture ; expulsion, ban, levée de ban (20, 22, 23) ; `Ban` et `RemoveMember` du seed | `GET …/audit-logs`, routes de ban et d'expulsion, `50035` |
| M4-REST-08B | rest-implementer | 08A | membres (24 à 27), messages (72 à 75), fusion ; `SetMember*`, `DeleteMessage`, `Pin` | routes de membre, de message et de pin |
| M4-REST-08C | gateway-implementer | 08A ; jamais en même temps que 07D ou 07E | traduction du fait en `GUILD_AUDIT_LOG_ENTRY_CREATE` | `gateway.md` |
| M4-REST-08D | rest-implementer | 08B | comparaison d'objets ; guilde, salons, overwrites, rôles, positions (1, 10 à 16, 30 à 33) | leurs routes |
| M4-REST-08E | rest-implementer | 08D | invitations, webhooks, emojis, stickers, fils (40, 42, 50 à 52, 60 à 62, 90 à 92, 110 à 112) ; `Invite`, `DeleteInvite` | leurs routes |
| M4-REST-08F | rest-implementer | 08E, M4-REST-07C | événements, scènes, règles et leurs exécutions (83 à 85, 100 à 102, 140 à 145) | leurs routes |
| M4-T-08 | test-engineer | 08B, 08C | conformité : lecture et event par les vrais clients NetCord | — |
| DOC-AUDIT-01 | docs-writer | 08C | recette « journal d'audit », qui dit d'emblée qu'un geste du seed sans modérateur n'écrit rien, ban compris | — |
| MP-AUDIT-01 | discord-prober | 08A | sonde des hypothèses AL jouables par le bot | — |

Fichiers de chaque lot : `state.md`, « Journal d'audit ». 08A livre seul le besoin de la raison d'un ban ou d'une
expulsion ; 08A à 08C, le bot de modération.

### 10. Hors périmètre

Les actions du niveau « jamais produit » (§ 2) ; `integration_type` ; les entrées d'une route à jeton ; un objet
intégration dans `integrations` ; le retard de Discord entre un geste et son entrée ; toute assertion dédiée au
journal (à décider avec l'usage, M5-ERGO).

## API publique proposée

Aucun type nouveau. Neuf gestes du seed prennent deux paramètres facultatifs (compatible à la source, pas en binaire).
La lecture se fait par NetCord : `RestClient.GetGuildAuditLogAsync` et `GatewayClient.GuildAuditLogEntryCreate`
suffisent, le bot ayant `ADMINISTRATOR` par défaut. *Rejetés* : un lecteur `discord.AuditLog` (un second modèle
d'entrée à côté de celui de NetCord) ; la raison exposée par `RecordedRestRequest` (l'entrée la porte déjà).

```csharp
namespace Enx.NetCord.Testing;

public sealed class SeededGuild
{
    /// <summary>Bans a user from the guild, as a moderator other than the bot would, and returns the same user ID.</summary>
    /// <param name="reason">The reason of the ban, at most 512 characters; also the reason of the audit log entry.</param>
    /// <param name="moderatorId">The member who bans. When given, a MEMBER_BAN_ADD audit log entry names them.</param>
    /// <remarks>Without a moderator no audit log entry is written, although Discord always writes one for a ban: name one to test code that reads the audit log.</remarks>
    public ulong Ban(ulong userId, string? reason = null, ulong? moderatorId = null);

    /// <summary>Removes a member from the guild and returns the same user ID: a kick when a moderator is named, a departure otherwise.</summary>
    /// <param name="moderatorId">The member who kicks. When given, a MEMBER_KICK audit log entry names them.</param>
    /// <param name="reason">The reason of the audit log entry, at most 512 characters; needs <paramref name="moderatorId"/>.</param>
    /// <remarks>Without a moderator the member leaves by themself and no audit log entry is written, as on Discord: a kick needs a moderator.</remarks>
    public ulong RemoveMember(ulong userId, ulong? moderatorId = null, string? reason = null);

    /// <summary>Replaces the roles of a member. With a moderator, one MEMBER_ROLE_UPDATE audit log entry lists the roles added and removed.</summary>
    public void SetMemberRoles(ulong userId, IEnumerable<ulong> roleIds, ulong? moderatorId = null, string? reason = null);

    // The next four: with a moderator, a MEMBER_UPDATE audit log entry carries the old and the new value (nick, communication_disabled_until, mute, deaf).
    /// <summary>Sets the guild nickname of a member; <see langword="null"/> or empty removes it.</summary>
    public void SetMemberNickname(ulong userId, string? nickname, ulong? moderatorId = null, string? reason = null);
    /// <summary>Times a member out for a duration counted from the fake's clock; <see langword="null"/> lifts the timeout.</summary>
    public void SetMemberTimeout(ulong userId, TimeSpan? duration, ulong? moderatorId = null, string? reason = null);
    /// <summary>Mutes or unmutes a member for the whole guild.</summary>
    public void SetMemberMute(ulong userId, bool mute, ulong? moderatorId = null, string? reason = null);
    /// <summary>Deafens or undeafens a member for the whole guild.</summary>
    public void SetMemberDeaf(ulong userId, bool deaf, ulong? moderatorId = null, string? reason = null);

    /// <summary>Deletes a live invite of this guild. With a moderator, an INVITE_DELETE audit log entry names them.</summary>
    public void DeleteInvite(string code, ulong? moderatorId = null, string? reason = null);
}

// SeededTextChannel, SeededVoiceChannel and SeededThread; SeededDMChannel keeps DeleteMessage(ulong messageId): a DM has no audit log.
/// <summary>Deletes a message: by its author, or by a moderator when one is named.</summary>
/// <param name="moderatorId">The member who deletes. When given and not the author, a MESSAGE_DELETE audit log entry names them and targets the author.</param>
/// <param name="reason">The reason of the audit log entry, at most 512 characters; needs <paramref name="moderatorId"/>.</param>
/// <remarks>A second message of the same author deleted by the same moderator in the same channel within five minutes adds to the count of the entry.</remarks>
public void DeleteMessage(ulong messageId, ulong? moderatorId = null, string? reason = null);
```

Erreurs communes, avant toute écriture : `reason` de plus de 512 caractères, ou donnée sans `moderatorId` (sauf `Ban`) :
`ArgumentException` ; modérateur inconnu ou non membre : `InvalidOperationException`. Une raison vide vaut `null`.

Exemple d'usage dans un test :

```csharp
[Fact]
async Task ModerationLog_SaysWhoDidWhat()                                  // needs M4-REST-08A to 08C
{
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test");
    var (mod, alice, bob, carol) = (guild.Member("mod"), guild.Member("alice"), guild.Member("bob"), guild.Member("carol"));
    var general = guild.TextChannel("general");
    var spam = general.Message("buy now", authorId: alice);
    using var client = await ConnectAsync(discord);                        // test helper; the default intents include GuildModeration
    var created = new List<AuditLogEntry>();
    client.GuildAuditLogEntryCreate += entry => { created.Add(entry); return default; };

    // The bot bans with a reason; a moderator deletes a message, then kicks its author; a member leaves.
    await client.Rest.BanGuildUserAsync(guild.Id, bob, properties: new() { AuditLogReason = "raid" });
    general.DeleteMessage(spam, moderatorId: mod);
    guild.RemoveMember(alice, moderatorId: mod, reason: "spam");
    guild.RemoveMember(carol);
    await discord.Gateway.FlushAsync(TestContext.Current.CancellationToken);

    var log = await client.Rest.GetGuildAuditLogAsync(guild.Id).ToListAsync();             // newest first
    Assert.Equal([AuditLogEvent.GuildUserKick, AuditLogEvent.MessageDelete, AuditLogEvent.GuildUserBanAdd], log.Select(e => e.ActionType));
    Assert.Equal((mod, alice, "spam"), (log[0].UserId!.Value, log[0].TargetId!.Value, log[0].Reason));
    Assert.Equal((mod, alice, general.Id, 1), (log[1].UserId!.Value, log[1].TargetId!.Value, log[1].Options!.ChannelId!.Value, log[1].Options!.Count!.Value));
    Assert.Equal((discord.ApplicationId, bob, "raid"), (log[2].UserId!.Value, log[2].TargetId!.Value, log[2].Reason));
    Assert.Equal("mod", log[0].User!.Username);                            // users of the response hold every author
    Assert.Equal(3, created.Count);                                        // carol left: no entry, no event
}
```

## Conséquences

- **Positif.** La raison d'un ban ou d'une expulsion se relit par l'API que le bot utiliserait ; un bot de modération
  retrouve l'auteur d'un geste, par la lecture ou par l'event ; la fusion, piège réel, se voit en test. Aucun type
  public, aucun type NetCord hérité, aucune dépendance ; aucune signature d'opération ni aucun handler ne change.
- **Négatif.** L'origine suit le flot d'exécution : elle ne se lit pas dans une signature, et une opération oubliée
  n'écrit rien sans que rien ne casse (un test par action la garde). Environ cinquante opérations prennent deux appels,
  sur cinq lots. Un geste du seed sans modérateur n'écrit rien, alors qu'un ban en écrit toujours un sur Discord. Chaque
  entrée consomme un Snowflake et, pour un bot connecté avec les intents par défaut, un event de plus : chaque lot
  ajuste les tests qui comptent les frames ou comparent des ID alloués. La durée de fusion, les clés de `changes`, les
  cibles et l'ordre de l'event sont des hypothèses ; le retard de Discord n'est pas reproduit.
- **ADR antérieures.** Applique l'ADR 0003 (l'entrée est dans le commit) et l'ADR 0019, § 2 et § 7 ; étend les
  amendements 04F, 04G, 04H, 04K et 04N de l'ADR 0004 (neuf signatures) et l'ADR 0022. Aucun texte ne change.
- **AOT, déterminisme.** Des DTO de plus dans les contextes source-generated ; les valeurs de `changes` sont typées dans
  l'état et sérialisées hors du verrou ; fusion et rétention lisent l'horloge de l'état ; les ID viennent du générateur.
- **Parité.** `rest.md` : `GET /guilds/{guild_id}/audit-logs` (🟡 dès 08A), et la note « Manque : journal d'audit » de
  chaque route journalisée, levée par son lot. `gateway.md` : `GUILD_AUDIT_LOG_ENTRY_CREATE` (08C). `errors.md` : `50035`
  (raison trop longue), `50013`. Restent déclarés en note : les actions jamais produites, les clés supposées de
  `changes`, la durée de fusion.

**Hypothèses à confirmer** : AL1 à AL20 dans [`rest-validation.md`](../technical/rest-validation.md), « Journal
d'audit », chacune avec son test manuel. **Tâches à créer** : celles du tableau du § 9 ; M4-REST-08 devient leur chapeau.
