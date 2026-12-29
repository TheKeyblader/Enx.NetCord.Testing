# 0019 — Permissions : calcul, application aux routes du bot, rôle du bot, overwrites

- **Statut** : Proposée
- **Date** : 2026-12-28
- **Auteur** : agent `architect`
- **Tâches liées** : M4-ADR-19, PAR-PERM-03 ; M4-REST-05 (découpée en M4-REST-05A à 05E), M1-REST-03C, PAR-PERM-02,
  PAR-PERM-04, M2-11B, M2-13E, M4-REST-03C
- **Points utilisateur** (`docs/user-review.md`) : UR-024 (observé), UR-001, UR-004, UR-019, UR-027, UR-030, UR-123 ; à
  attribuer : défaut du bot, API de seed, ordre des refus, hypothèses à sonder
- **Amendements** :
  - [19B — `USE_EXTERNAL_EMOJIS` dans le texte d'un message](#amendement-19b--use_external_emojis-dans-le-texte-dun-message)
    (**Proposé**, 2026-12-29)

> Cette ADR porte la décision. Modèle interne, table des permissions par route, ordre des refus, messages et statut de
> chaque hypothèse : [`state.md`](../technical/state.md), « Permissions », [`rest-pipeline.md`](../technical/rest-pipeline.md),
> « Permission d'une route », et [`rest-validation.md`](../technical/rest-validation.md), « Permissions »
> ([ADR 0016](0016-documentation-governance.md)).

## Contexte

Le fake calcule des permissions pour les **rendre** (`app_permissions` et `member.permissions` d'une interaction,
`permissions` de `GET /users/@me/guilds`), sans overwrite de salon, et n'en **applique** aucune : un bot sans rôle crée des
salons, expulse et bannit. Une seule règle provisoire tient lieu de hiérarchie, « le bot lui-même ou le propriétaire » ⇒
`50013` (amendement 04D de l'ADR 0004, § 3). Aucun salon n'a de `permission_overwrites`, et les deux routes qui les posent
ne sont pas implémentées. Les amendements 04B et 04D ont renvoyé ici « la permissivité d'un bot sans rôle ».

Sources : `discord-api-docs` @ `f97af663` (`topics/permissions.mdx` ; `resources/channel.mdx`, « Obfuscated Channels » et
« Edit Channel Permissions » ; `resources/guild.mdx`), `discord-api-spec` @ `1d9e9cc2`, `netcord` @ `92e737cb`. Relues
à `391bea74` (PAR-PERM-03), avec `message.mdx`, `gateway-events.mdx`, `voice-connections.mdx` et `change-log.mdx`.

- **Discord** documente l'algorithme (base, `ADMINISTRATOR`, propriétaire, overwrites, timeout), les permissions implicites,
  la hiérarchie des rôles et la permission de chaque route ; il ne dit ni l'ordre de ces refus par rapport au corps, ni
  leur code dans chaque cas. Une seule observation : le lot de positions de rôles d'un bot placé trop bas répond **400**
  `50013` (UR-024).
- **NetCord** calcule lui-même : `RequireBotPermissions` lit `Interaction.AppPermissions` pour une interaction, et, pour
  une commande texte, les rôles et les overwrites du **cache** (`GetPermissions`, `GetChannelPermissions`). Ce que le
  fake applique doit donc se déduire de ce qu'il rend : de vrais rôles, de vrais overwrites.
- **Mesure** : 87 fichiers de tests du dépôt font 1 037 appels à des routes qu'`@everyone` n'autorise pas (salons, rôles,
  bans, membres, pins, emojis, réglages) ; une quinzaine lisent des permissions telles qu'elles sont rendues.

## Options

Pour le bot d'une guilde seedée, qui n'a aujourd'hui qu'`@everyone` :

### Option A — Application stricte, le bot garde `@everyone` seul

C'est un bot invité sans permission. Rien ne change dans ce qui est rendu, et un `50013` se teste sans rien écrire. Mais
tout test dont le bot modère, crée un salon ou donne un rôle doit d'abord lui donner un rôle : l'oubli produit un `50013`
sans rapport avec le test, le défaut que l'amendement 04B a écarté pour l'adhésion. 87 fichiers du dépôt à reprendre.

### Option B — Le bot reçoit son rôle géré, administrateur par défaut

`Seed.Guild` crée le rôle d'intégration que Discord crée à l'invitation d'un bot, avec `ADMINISTRATOR`. Les tests
existants passent ; NetCord et le fake calculent la même chose. Un rôle et un ID de plus par guilde, des permissions
rendues qui changent, et un `50013` demande de dire ce que le bot a.

### Option C — Un interrupteur : permissions non appliquées par défaut

`FakeDiscordOptions` désactive l'application, le test l'active. Aucune valeur rendue ne change, mais le fake a deux
comportements à tenir, ce qu'il rend contredit ce qu'il accepte, et une précondition de NetCord refuse ce que la route
aurait permis.

## Décision

**Option B, avec un paramètre de `Seed.Guild` pour choisir ce que le bot a.** Un seul comportement : les permissions sont
toujours appliquées à l'appelant `Bot`, et le défaut décrit le bot le plus courant des tests, celui à qui rien n'est refusé.

### 1. Calcul

Une seule fonction de l'état, sous son verrou, pour tout ce qui rend ou applique une permission.

- **Guilde** : le propriétaire a tout ; sinon l'union d'`@everyone` et des rôles du membre ; `ADMINISTRATOR` donne tout.
- **Salon** : tout pour le propriétaire et un administrateur ; sinon, sur la valeur de guilde, l'overwrite d'`@everyone`
  (refus puis accord), l'union des overwrites des rôles du membre (refus puis accord), puis celui du membre. Un fil lit
  les overwrites de son parent, où `SEND_MESSAGES_IN_THREADS` tient lieu de `SEND_MESSAGES` (M4-ADR-20).
- **Timeout** en cours (échéance après l'instant de l'horloge) : il ne reste que `VIEW_CHANNEL` et `READ_MESSAGE_HISTORY`,
  parmi ce que le calcul donnait ; propriétaire et administrateurs exemptés.
- **Deux lectures**. La valeur **calculée** est celle qui est rendue (interactions, salons et membres résolus ; `GET
  /users/@me/guilds` rend celle de la guilde, propriétaire et `ADMINISTRATOR` compris) : sans permission implicite,
  comme le documente Discord. La valeur **effective** est celle qui est appliquée : sans `VIEW_CHANNEL`, rien dans le
  salon ; sans `CONNECT`, rien d'autre dans un salon vocal ou un stage ; sans `SEND_MESSAGES`, ni `MENTION_EVERYONE`,
  ni `SEND_TTS_MESSAGES`, ni `ATTACH_FILES`, ni `EMBED_LINKS`.
- Hors guilde, rien ne change : les valeurs fixes d'un salon privé restent celles de l'amendement 07D de l'ADR 0007 (§ 2).

### 2. Application aux routes

- **Qui** : l'appelant `Bot`, jamais `Fixture`. Le seed met en scène un tiers « qui a le droit », avant comme après. Les
  routes à jeton ne demandent aucune permission au bot : le jeton fait foi.
- **Trois contrôles**, du plus général au plus particulier :

  | Contrôle | Ce qu'il juge | Où | Réponse |
  | --- | --- | --- | --- |
  | Accès au salon | le salon de la portée est **vu** (`VIEW_CHANNEL`, ou bot connecté à ce salon, ou catégorie dont un enfant est vu : `permissions.mdx`, « Channel Visibility ») et, s'il est vocal ou stage, **accessible** (`CONNECT`, ou bot connecté) | avec l'accès à la guilde, par le même helper | 403 `50001` |
  | Permission de la route | ce que la route exige toujours (`MANAGE_CHANNELS` pour supprimer un salon) | déclarée par la liaison, jugée au pas de la portée, juste après l'accès | 403 `50013` |
  | Permission conditionnelle, hiérarchie | ce qui dépend du corps ou de la cible (`MANAGE_ROLES` si `roles` est envoyé, rôle le plus haut) | dans l'opération d'état, après l'existence de la cible | 403 `50013` ; **400** pour le lot de positions de rôles |

- **Déclaratif.** Une liaison à portée déclare sa permission à côté de son profil d'accès, « aucune » comprise, et une
  garde d'architecture le vérifie. Le pas de la portée (amendements 05C et 05I de l'ADR 0005) juge l'accès puis cette
  permission : avant le corps sous `/channels/{channel_id}` et sur `/guilds/{guild_id}`, après lui pour les
  sous-ressources d'une guilde. Un refus ne consomme pas de règle `Intercept`. L'opération d'état rejuge le tout sous
  son verrou. Transition lot par lot : [`rest-pipeline.md`](../technical/rest-pipeline.md), « Permission d'une route ».
- **Helper unique** pour le reste : les contrôles conditionnels et la hiérarchie passent par les fonctions du § 1 et du
  § 4, comme la permission d'une route de bot sans portée (`/webhooks/{webhook_id}`). Un handler n'en calcule jamais.
- **Statuts** : le 403 d'un `50013` est **supposé** (les docs ne l'écrivent que pour le timeout du propriétaire ou d'un
  administrateur) ; le **400** `50013` du lot de positions de rôles est le seul refus de permission **observé**
  (UR-024) ; le 403 `50001` du déplacement d'un salon sans les droits est documenté.
- **Ordre** : forme du chemin et de la query, préalable, accès à la guilde puis au salon, permission de la route, corps
  (ou corps d'abord, selon la liaison), interception, existence de la cible, permission conditionnelle et hiérarchie,
  règles métier. Ceci **révise** l'ordre posé en hypothèse par l'amendement 04B (§ 2), qui plaçait toute permission
  après l'existence de la cible. **Exception** : les deux lots de positions (rôles, salons) jugent **entrée par
  entrée**, existence puis droits (observé, à confirmer : UR-024, reste 4). *Rejetés* : tout juger dans l'opération
  d'état (le `50013` suivrait le `50035` du corps là où le `50001` le précède) ; un contrôle par handler.
- **Mentions : un filtre, jamais un refus** (`message.mdx`, « Allowed Mentions Object »). `@everyone`, `@here` et un
  rôle non `mentionable` ne sont retenus dans un message de guilde que si son **porteur** a `MENTION_EVERYONE` dans le
  salon (valeur calculée, § 1) ; sinon le message part sans eux, sans erreur. Le porteur suit l'**opération qui
  écrit**, création ou modification : le bot par une route de salon (M1-REST-03C) ; le **bot qui a créé le webhook**
  par le jeton d'un webhook entrant (PAR-PERM-02) ; l'`app_permissions` de l'interaction, gardée à sa création, par
  ses callbacks et son jeton (PAR-PERM-04). Exemptés : un webhook créé par un utilisateur, le seed, un salon privé.

### 3. Le bot d'une guilde seedée

- `Seed.Guild(…, withBot: true)` crée, dans le commit de la guilde, le **rôle géré du bot**, que le bot porte : son nom,
  `managed: true` et `tags.bot_id`, comme le rôle que Discord crée quand un bot est invité avec des permissions.
- **`botPermissions`** dit ce que ce rôle donne : `Permissions.Administrator` par défaut. La valeur zéro décrit un bot
  invité sans permission : **aucun rôle n'est créé**, le bot n'a qu'`@everyone`, comme avant cette ADR. Le paramètre
  est sans effet avec `withBot: false`. Un bot ajouté ensuite par `guild.Member(discord.ApplicationId, options)` est un
  membre ordinaire, sans rôle géré : ses rôles sont ceux des options.
- **Au sommet.** Le rôle du bot naît au dernier rang d'une guilde pleine, que la pile des rôles seedés n'atteint pas
  (positions : [`state.md`](../technical/state.md), « Rôle du bot »). Un rôle seedé est donc sous le bot, qui peut le
  donner et modérer ses porteurs ; `SeededRoleOptions.AboveBot` en place un au-dessus. Aucun rôle n'est renuméroté,
  aucun fait de plus. *Rejetés* : la position 1 de Discord (tout rôle seedé coifferait le bot) ; hisser le rôle du bot
  à chaque rôle seedé (un `GUILD_ROLE_UPDATE` que le test n'a pas écrit et que Discord n'envoie pas).
- **`SeededGuild.BotRoleId`** rend l'ID de ce rôle (`null` sans lui), fixé à la création comme `OwnerId` et jamais relu
  dans l'état : `guild.SetRolePermissions(guild.BotRoleId.Value, …)` retire une permission au bot en cours de test.
- **Ce qui change dans ce qui est rendu** : les permissions du bot (toutes, au lieu de celles d'`@everyone`) ; un rôle de
  plus dans les listes de rôles, `GUILD_CREATE` et les `roles` du bot, qui prend **une des 250 places** de la guilde ;
  **un ID de plus par guilde**, alloué après celui du propriétaire ; le seed ne met plus le bot en timeout tant qu'il est
  administrateur. Ceci **révise** les amendements 04B (§ 1 : adhésion sans rôle ni ID), 04D (§ 2 : allocation) et 04K
  (timeout du bot par le seed). `botPermissions: 0` rend l'ancien état, sauf `USE_EXTERNAL_APPS`, que reçoit
  `@everyone` de toute guilde seedée (`change-log.mdx` ; valeurs dans `state.md`).
- *Rejetés* : un défaut dans `FakeDiscordOptions` en plus (deux réglages pour une chose) ; une classe d'options de
  guilde (un paramètre nommé se lit mieux dans le test) ; le bot propriétaire par défaut (écarté par 04D).

### 4. Hiérarchie des rôles

- **Rang** : le rôle le plus haut d'un membre est celui de plus grande position, le plus ancien à position égale ;
  `@everyone` (0) pour un membre sans rôle. Le propriétaire est au-dessus de tous. `ADMINISTRATOR` ne dispense pas de
  la hiérarchie.
- **Règles**, pour l'appelant `Bot` : il donne, retire, modifie, déplace et supprime les rôles **sous** son rôle le plus
  haut ; il expulse, bannit, met en timeout et renomme les membres dont le rôle le plus haut est **sous** le sien. Le
  bot lui-même et le propriétaire en sortent refusés : la règle provisoire de 04D (§ 3) **disparaît**. Bannir un
  utilisateur qui n'est pas membre ne demande que `BAN_MEMBERS` ; dans un lot, un membre hors d'atteinte va dans
  `failed_users`.
- **N'accorder que ce qu'on a** : les bits qu'un bot **ajoute** à un rôle sont des bits qu'il a dans la guilde. Pour
  un overwrite, la règle, sa base et son exception sont au § 5.
- **Rôle géré** : le bot ne le supprime pas, ne le donne ni ne le retire (un `roles` de `PATCH …/members/{bot}` qui
  l'omet est refusé, un `roles` qui le garde est accepté) ; il se modifie selon la hiérarchie. Le **seed** ne le retire
  pas davantage : `guild.SetMemberRoles` sur le bot le **conserve toujours**, cité ou non, et aucun geste du seed ne le
  donne à un autre membre ; on restreint le bot par `botPermissions` ou `SetRolePermissions(BotRoleId, …)`. Il
  disparaît avec l'adhésion du bot.
- **Ce qui reste un invariant, pour tout appelant** : le propriétaire ne sort pas de la guilde (04D, § 1) ; ni lui ni un
  administrateur ne sont mis en timeout (règle de la cible, documentée).

### 5. Overwrites de salon

- **Modèle** : chaque salon de guilde, catégorie comprise, porte sa propre liste d'entrées `(cible, rôle ou membre,
  accordé, refusé)`, 1 000 au plus (`30060`) ; un corps en porte 100 au plus (spec). Le calcul ne lit que la liste du
  salon : la catégorie n'est pas consultée.
- **Naissance** : un salon prend les overwrites du corps ; sinon, créé dans une catégorie, **une copie** de ceux de la
  catégorie ; sinon aucun. Vaut pour le seed.
- **Routes** : `PUT` et `DELETE /channels/{channel_id}/permissions/{overwrite_id}` (`MANAGE_ROLES` dans le salon),
  `permission_overwrites` de `POST /guilds/{guild_id}/channels` et de `PATCH /channels/{channel_id}` (liste
  **remplacée**). Tout objet salon rend les overwrites réels.
- **Ce que le bot peut y écrire** (`channel.mdx`, « Edit Channel Permissions », « Modify Channel » ; `guild.mdx`,
  « Create Guild Channel » ; `change-log.mdx`, 2021-01-22). Sont jugés les bits qu'une écriture **accorde ou refuse de
  plus** que l'overwrite en place de la même cible ; ni un bit rendu au neutre, ni une entrée retirée, ni le `DELETE`,
  ni une liste copiée. Le bot doit les avoir **dans la guilde ou dans la catégorie parente** (l'union de ces deux
  valeurs calculées, § 1 ; les overwrites du salon lui-même n'y entrent pas), et le bit `MANAGE_ROLES` demande en plus
  `ADMINISTRATOR` ou la propriété de la guilde. **Exception** : rien n'est limité, `MANAGE_ROLES` compris, quand un
  overwrite du salon qui s'applique au bot (le sien, celui d'un de ses rôles ou d'`@everyone`), tel qu'il est avant
  l'écriture, lui accorde `MANAGE_ROLES`. À la création d'un salon, la base est la guilde seule et il n'y a pas
  d'exception.
- **Synchronisation** : modifier les overwrites d'une catégorie modifie ceux de ses enfants qui avaient **la même
  liste** qu'elle juste avant ; aucun drapeau n'est stocké. `lock_permissions` du lot de positions copie la liste du
  nouveau parent sur le salon déplacé.
- **Cible disparue** : un rôle supprimé sort de toutes les listes, dans le commit de sa suppression ; l'overwrite d'un
  membre qui part reste.
- **Faits** : aucun type nouveau, le `ChannelUpdated` de chaque salon dont la liste change.
- **Liste** : `GET /guilds/{guild_id}/channels` omet les salons **non vus** (§ 2) et garde un salon vocal vu sans
  `CONNECT`. Les quatre routes `…/permissions/member|role/…` restent ➖ (NetCord ne les expose pas).

### 6. Seed des overwrites

Deux gestes sur chaque poignée de salon de guilde, dans la forme des gestes d'un administrateur (04K, 04P) :
`SetPermissionOverwrite(targetId, allow, deny)` **remplace** l'overwrite de la cible, comme le `PUT` ;
`RemovePermissionOverwrite(targetId)` le retire. La cible est un rôle de la guilde (`guild.Id` pour `@everyone`) ou un
utilisateur du fake : les ID étant uniques dans un fake, le type se déduit. Appelant `Fixture` : ni permission ni
hiérarchie, pas d'entrée dans le journal REST ; les faits du § 5. *Rejetés* : une option de création (la catégorie y
pourvoit) ; `PermissionOverwriteProperties` de NetCord (l'ID en double) ; `Allow` / `Deny` séparés (deux appels).

### 7. Gateway

- **Livré avec les lots REST** : les objets salon de la Gateway portent les overwrites réels ; les changements de rôles
  et d'overwrites donnent les dispatchs des faits existants.
- **Reporté à M4-REST-05E** : l'**obfuscation** d'un salon que le bot ne voit pas (`channel.mdx`, « Obfuscated
  Channels » ; `CHANNEL_UPDATE` complet quand la vue revient), le silence de ses events de contenu et `CONNECT` pour
  l'op 4. D'ici là, la Gateway envoie tout, en clair : écart connu, noté dans `gateway.md` par le lot 05C. Raison : la
  vue se réévalue à chaque changement de rôle, de membre et d'overwrite, dans la pompe de l'ADR 0009.
- **Même lot** : l'op 4 du bot vers un salon plein est ignorée, sauf s'il a `MOVE_MEMBERS` (`voice-connections.mdx`) ;
  ni le seed ni le `PATCH` d'un membre n'ont de limite à juger. `GUILD_BAN_ADD` et `GUILD_BAN_REMOVE` ne vont qu'au
  bot qui a `BAN_MEMBERS` ou `VIEW_AUDIT_LOG` ; `INVITE_CREATE` et `INVITE_DELETE`, qu'à celui qui a `MANAGE_CHANNELS`
  dans le salon (`gateway-events.mdx`) ; jugé au commit du fait.

### 8. Lots

| ID | Agent | Contenu | Dépend de |
| --- | --- | --- | --- |
| M4-REST-05A | rest-implementer | calcul (§ 1), rôle géré du bot **et sa protection** (ni supprimé, ni donné, ni retiré), `botPermissions`, `BotRoleId`, `AboveBot` (§ 3), `USE_EXTERNAL_APPS` d'`@everyone`, valeurs rendues ; mécanisme du § 2 (déclaration, pas de la portée, helpers, garde et sa liste transitoire), **accès au salon** (`50001`, toutes les routes de salon) et **filtre de la liste des salons**, sans overwrite, prouvés sur les pins et la saisie ; migration des tests | M4-ADR-19 |
| M4-REST-05B | rest-implementer | rôles, membres et bans : permissions, hiérarchie (§ 4) ; retire la règle provisoire ; vide sa part de la liste | 05A |
| M4-REST-05C | rest-implementer | overwrites : état, routes, création, synchronisation, seed (§ 5, § 6) ; `MANAGE_CHANNELS` des routes de salon, lot de positions de salons ; vide sa part de la liste | 05A |
| M4-REST-05D | rest-implementer | reste des routes livrées : réactions, réglages de guilde, emojis et stickers, webhooks (`MANAGE_WEBHOOKS`) ; vide sa part de la liste | 05A |
| M4-REST-05E | gateway-implementer | § 7 : obfuscation, events d'un salon non vu, `CONNECT` et `user_limit` de l'op 4, conditions des events de ban et d'invitation | 05C |

M1-REST-03C (messages), M2-11B, M2-13E et M4-REST-03C (invitations) ne dépendent plus que de 05A ; leurs cas par
overwrite attendent 05C. Le filtre des mentions (§ 2) naît avec M1-REST-03C ; PAR-PERM-02 (webhook entrant) et
PAR-PERM-04 (écritures d'une interaction) l'étendent ensuite.

### Hypothèses à confirmer

Place de la permission de route par rapport au corps et à la cible, ordre par entrée des lots de positions (UR-024,
reste 4), statut des refus de hiérarchie, codes des overwrites et de « n'accorder que ce qu'on a » ; pour un overwrite,
bits jugés, base (catégorie d'arrivée d'un salon déplacé), portée de l'exception `MANAGE_ROLES`, liste copiée non
jugée, cible répétée ; copie à la création, synchronisation,
timeout rendu, `@everyone` d'une guilde neuve, positions égales ; mention écartée sans erreur, à la modification et
pour une interaction comme à la création ; op 4 vers un salon plein ou sans `CONNECT`, instant où se juge la condition
d'un event : liste et statut dans [`rest-validation.md`](../technical/rest-validation.md). En corriger une change une
ligne de table, pas le modèle.

## API publique proposée

```csharp
// DiscordSeed — one more optional parameter
/// <param name="botPermissions">
/// What the bot's own managed role grants; Administrator by default. Zero describes a bot invited without permissions: no role is
/// created and the bot only has what @everyone grants. Ignored when <paramref name="withBot"/> is false.
/// </param>
public SeededGuild Guild(
    string name, ulong? id = null, bool withBot = true, ulong? ownerId = null, IEnumerable<string>? features = null,
    Permissions botPermissions = Permissions.Administrator);

// SeededGuild
/// <summary>Gets the ID of the managed role created for the bot with the guild, or null when none was created.</summary>
public ulong? BotRoleId { get; }

// SeededRoleOptions — one more setting
/// <summary>Places the role above the bot's own role: the bot can neither edit or give it, nor moderate the members who have it.</summary>
public bool AboveBot { get; init; }

// SeededCategory, SeededTextChannel, SeededVoiceChannel, SeededForumChannel
/// <summary>Replaces the permission overwrite of a role or a member in this channel, as an administrator would.</summary>
/// <param name="targetId">A role of the guild (the guild ID for @everyone) or a user of this fake.</param>
/// <remarks>The Gateway sends CHANNEL_UPDATE; no REST request is recorded. On a category, the channels synced with it follow.</remarks>
public void SetPermissionOverwrite(ulong targetId, Permissions allow = default, Permissions deny = default);

/// <summary>Removes the permission overwrite of a role or a member from this channel.</summary>
public void RemovePermissionOverwrite(ulong targetId);
```

Exceptions des deux gestes : `ObjectDisposedException` ; `InvalidOperationException`, rien d'écrit (salon disparu, cible
qui n'est ni un rôle de cette guilde ni un utilisateur du fake, 1 001ᵉ overwrite, overwrite absent pour le retrait).

Exemples d'usage dans un test (pseudo-code) :

```csharp
async Task Kick_FollowsThePermissionAndTheHierarchy()
{
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test");                         // by default the bot's role is an administrator's
    var bob = guild.Member("bob", options: new() { RoleIds = [guild.Role("regulars")] });
    var carol = guild.Member("carol", options: new() { RoleIds = [guild.Role("admins", options: new() { AboveBot = true })] });
    var plain = discord.Seed.Guild("Plain", botPermissions: Permissions.SendMessages);
    var dave = plain.Member("dave");
    using var rest = discord.CreateRestClient();

    await rest.KickGuildUserAsync(guild.Id, bob);                   // nothing to set up: "regulars" is below the bot
    var tooHigh = await Assert.ThrowsAsync<RestException>(() => rest.KickGuildUserAsync(guild.Id, carol));
    Assert.Equal(50013, tooHigh.Error!.Code);                       // an administrator still obeys the hierarchy
    var missing = await Assert.ThrowsAsync<RestException>(() => rest.KickGuildUserAsync(plain.Id, dave));
    Assert.Equal(50013, missing.Error!.Code);                       // no KICK_MEMBERS
}

async Task SendMessage_ChannelOverwrites_DecideWhatTheBotMayDo()     // needs M4-REST-05C; the 50013 of a message, M1-REST-03C
{
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test", botPermissions: 0);      // a bot with what @everyone grants, nothing more
    var general = guild.TextChannel("general");
    var staff = guild.Category("staff");
    staff.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);
    var mods = staff.TextChannel("mods");                           // born with a copy of the category's overwrites
    general.SetPermissionOverwrite(discord.ApplicationId, deny: Permissions.SendMessages);
    using var rest = discord.CreateRestClient();

    var muted = await Assert.ThrowsAsync<RestException>(() => rest.SendMessageAsync(general.Id, "hi"));
    Assert.Equal(50013, muted.Error!.Code);                         // seen, but not allowed
    var hidden = await Assert.ThrowsAsync<RestException>(() => rest.SendMessageAsync(mods.Id, "hi"));
    Assert.Equal(50001, hidden.Error!.Code);                        // not seen
    Assert.DoesNotContain(mods.Id, (await rest.GetGuildChannelsAsync(guild.Id)).Select(channel => channel.Id));
}
```

## Conséquences

- **Positif.** Un `50013` et un `50001` de permission se testent pour de vrai, en une ligne de seed, et un test qui ne
  s'en soucie pas n'écrit rien. Ce que le fake applique se déduit de ce qu'il rend : les préconditions de NetCord et
  les contrôles d'un bot sur son cache disent la même chose que les routes. Une fonction de calcul, une déclaration par
  liaison ; la règle provisoire disparaît. Un paramètre, deux propriétés et deux gestes publics, aucune dépendance.
- **Négatif.** Changements visibles par défaut (§ 3) : permissions rendues du bot, un rôle et un ID de plus par guilde,
  `USE_EXTERNAL_APPS` dans `@everyone` ; les tests qui les lisent passent `botPermissions: 0` ou s'adaptent. Le rang
  du rôle du bot est un choix du fake. Sixième paramètre de `Guild`, là où l'ADR 0018 annonçait une classe d'options.
  La place de la permission de route et plusieurs codes sont des hypothèses. Jusqu'à 05E, la Gateway montre au bot des
  salons qu'il ne voit pas.
- **ADR antérieures.** À l'acceptation, le « Statut » des amendements 04B, 04D et 04K de l'ADR 0004 reçoit « remplacé
  en partie par l'ADR 0019 » (§ 2 et § 3) ; leur texte ne change pas.
- **AOT, déterminisme.** Des entiers 64 bits dans des DTO déjà source-generated ; le timeout se lit sur l'horloge de
  l'état ; l'ID du rôle du bot vient du générateur.
- **Parité.** Prépare, sans les promouvoir : `rest.md`, les deux routes d'overwrites (⬜) et la soixantaine de lignes 🟡
  qui citent M4-REST-05 ; `errors.md`, `50013`, `50001`, `10009`, `30060` ; `interactions.md`, `field:app_permissions` ;
  `gateway.md`, `CHANNEL_*`, `GUILD_CREATE`, `GUILD_ROLE_*`, `GUILD_BAN_*`, `INVITE_*`, `op 4` ; `rest.md`, les routes
  de messages et `execute_webhook` (mentions). Aucun ➖ ajouté.
- **Tâches.** M4-REST-05 est remplacée par M4-REST-05A à 05E (§ 8). À créer aussi : les scénarios de sonde des
  hypothèses (`discord-prober`), la recette « permissions » des guides (`docs-writer`), les tests de conformité des
  objets salon et rôle (`test-engineer`), PAR-PERM-04 (mentions écrites par une interaction,
  `interactions-implementer`), PAR-PERM-06 (`USE_EXTERNAL_EMOJIS` dans le contenu d'un message).

---

## Amendement 19B — `USE_EXTERNAL_EMOJIS` dans le texte d'un message

- **Statut** : Proposé
- **Date** : 2026-12-29
- **Tâche** : PAR-PERM-06, agent `architect` (implémentation : PAR-PERM-06A, PAR-PERM-06B)

### Contexte

M4-REST-05D juge `USE_EXTERNAL_EMOJIS` pour une réaction (403 `50013`). Reste l'emoji d'une autre guilde **écrit** dans un
message (`<:name:id>`, `reference.mdx`, « Message Formatting »), que le fake garde sans regarder d'où il vient. Sources,
`discord-api-docs` @ `391bea74` : `permissions.mdx` (« Allows the usage of custom emojis from other servers ») ; `emoji.mdx`
(non requise pour un emoji d'application) ; `change-log.mdx`, 2022-06-29 (avec `MENTION_EVERYONE` et `SEND_TTS_MESSAGES`, l'une
des trois permissions qui comptent pour une réponse d'interaction et pour un webhook créé par le bot) ;
`receiving-and-responding.mdx` (`app_permissions` d'un salon privé). Aucune ne dit ce que devient le message.

### Décision

**Un filtre, jamais un refus** : la règle des mentions (§ 2), étendue à un troisième bit. Le change-log range cette permission
avec les deux que le fake filtre déjà, et les tiers rapportent un emoji affiché `:name:`, pas une erreur. *Rejetés* : le refus
403 `50013` d'une réaction (une réponse d'interaction échouerait pour un emoji) ; ne rien juger.

- **Réduction.** Sans la permission, `<:name:id>` et `<a:name:id>` d'un emoji externe deviennent `:name:`, avec le nom tel
  qu'il est écrit. Le message part, sans erreur ni changement de statut. L'état garde le texte **réduit** : la réponse, les
  relectures et la Gateway le rendent ainsi.
- **Emoji externe** : un emoji **connu du fake** qui appartient à une autre guilde que celle du salon ; dans un salon privé,
  tout emoji de guilde. Jamais un emoji de la guilde du salon, ni un emoji de l'application (documenté).
- **Porteur** : celui des mentions, selon l'opération qui écrit. Le bot, valeur calculée du salon, par une route de salon ; le
  bot qui a créé le webhook, par le jeton d'un webhook entrant ; l'`app_permissions` de l'interaction, gardée à sa création, par
  ses callbacks et son jeton, salon privé compris (le DM du bot a le bit, un autre salon privé ne l'a pas : documenté).
  Exemptés : un webhook créé par un utilisateur, le seed, une route de salon dans un salon privé.
- **Texte jugé** : celui que le fake lit pour les mentions, `content` et les Text Display d'un message Components V2, à chaque
  écriture de ce texte (création, modification qui l'envoie) et avec la permission du moment. Un texte déjà gardé n'est pas
  rejugé quand la permission change.
- **Laissé tel quel**, faute de source : l'emoji dont l'ID est inconnu du fake, ou que le bot ne peut pas utiliser (guilde sans
  lui, `available` faux, rôles réservés) ; les embeds ; l'`emoji` d'un bouton, d'une option de menu ou d'un sondage. Les
  réactions gardent leur refus.

```csharp
async Task SendMessage_EmojiOfAnotherGuildWithoutThePermission_IsReducedToItsName()
{
    await using var discord = FakeDiscord.Create();
    var guild = discord.Seed.Guild("Test", botPermissions: 0);     // the bot has what @everyone grants
    var (general, wave) = (guild.TextChannel("general"), guild.Emoji("wave"));
    var party = discord.Seed.Guild("Emojis").Emoji("party");
    general.SetPermissionOverwrite(guild.Id, deny: Permissions.UseExternalEmojis);
    using var rest = discord.CreateRestClient();
    var message = await rest.SendMessageAsync(general.Id, $"<:party:{party}> <:wave:{wave}>");
    Assert.Equal($":party: <:wave:{wave}>", message.Content);      // sent without error; the guild's own emoji is kept
}
```

### Conséquences

- Aucune API publique. Pour la première fois, l'état garde un texte qui diffère de celui de la requête. Le bot administrateur
  par défaut n'y voit rien ; changent : un bot restreint, et une réponse d'interaction dans un group DM ou un DM entre
  utilisateurs (application installée par l'utilisateur), où un emoji de guilde est réduit.
- Tout est hypothèse, sauf l'exemption des emojis d'application et la valeur d'`app_permissions` : en corriger une change une
  ligne de table, pas la règle du porteur. Parité : notes des routes de messages, d'`execute_webhook` et des callbacks, sans
  promotion. Consignes et hypothèses : [`state.md`](../technical/state.md), « Emojis externes dans le texte d'un message — à
  implémenter (PAR-PERM-06A, 06B) ».
- Tâches : PAR-PERM-06A (rest-implementer : la règle, les routes de salon, le premier message d'un post de forum, le webhook
  entrant ; les écritures d'une interaction y restent exemptées) ; PAR-PERM-06B (interactions-implementer, **après 06A** dont
  elle reprend l'édition partagée : les écritures d'une interaction) ; un scénario de sonde (discord-prober). Point utilisateur
  à attribuer : test manuel (réduction ou refus, embeds et composants, emoji inconnu).
