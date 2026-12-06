# Validation REST — conception interne

> Domaine : validateurs de `src/Enx.NetCord.Testing/Rest/**` (`FormValidation`, `FormErrors`,
> `Routes/<Domaine>/<Domaine>Validators.cs`) et refus des opérations d'état, vus par REST.
> Tenu par le `rest-implementer` ([règles](README.md)). Le « pourquoi » est dans
> l'[ADR 0005](../adr/0005-rest-routing-and-pipeline.md) et son amendement 05C (portée, deux
> phases, `type` d'un salon) et dans l'[ADR 0013](../adr/0013-channel-hierarchy-and-types.md)
> (hiérarchie et types de salons). Les étapes du pipeline : [`rest-pipeline.md`](rest-pipeline.md).
> Le modèle et les opérations d'état : [`state.md`](state.md). Les observations du vrai Discord
> sont dans les « Réponse » des points cités de [`user-review.md`](../user-review.md).
>
> **Périmètre actuel** : les règles communes et les salons (ADR 0005 et 0013). Les autres familles
> (messages, réactions, membres, rôles, bans, commandes) rejoignent ce fichier au fil de leurs
> tâches. Les refus des routes à jeton (callback d'interaction et `/webhooks/{webhook_id}/{webhook_token}…`
> d'une interaction) sont décrits dans [`interactions.md`](interactions.md) (« Réponse initiale »,
> « Routes à jeton ») ; ce fichier n'en garde que la place dans l'ordre d'une tentative.

## Ordre des refus d'une tentative

| Rang | Étape | Refus |
| --- | --- | --- |
| 1 | résolution | 404 code `0` (ou `NotSupportedException` en mode `Strict`), 405 code `0` |
| 2 | authentification | 401 code `0` |
| 3 | portée (étape 2 bis), routes qui en déclarent une | `50035` sur l'ID de portée mal formé ; 404 `10003` ; 404 `10004` ; 403 `50001` |
| 4 | validateur (phase 1) | 400 `50109` ; **un** 400 `50035` qui réunit les erreurs de champ ; 400 `50006` ; `10014` |
| 5 | interception | erreur ou 429 injectés |
| 6 | opération d'état (phase 2) | **un** refus, le premier dans l'ordre de l'opération |

- Routes à portée livrées : `GET`, `PATCH`, `DELETE /channels/{channel_id}`. Pour les 46 autres
  routes des préfixes `/channels/{channel_id}` et `/guilds/{guild_id}`, le rang 3 n'existe pas
  encore : le validateur lit l'ID, et `10003`, `10004` ou `50001` viennent de l'opération d'état,
  **après** un `50035`. À implémenter : PAR-ERR-03C (salons), PAR-ERR-03D (guildes).
- Commandes de guilde (`/applications/{application_id}/guilds/{guild_id}/commands…`) et routes à
  jeton (callback, `/webhooks/{webhook_id}/{webhook_token}…`) : pas de portée ; la validation passe
  avant l'accès (E5, E6).
- Une ressource secondaire du chemin (message, rôle, membre, utilisateur banni) est cherchée par
  l'opération d'état, donc au rang 6 : un `PATCH` mal formé d'un message inconnu, dans un salon
  visible, répond `50035` (E3, démentie pour les réactions).
- Sur une route sans portée, le validateur juge aussi la forme des ID du chemin et de la query
  avant tout accès à l'état ; Discord fait de même (E4, E7), et PAR-ERR-03C doit le garder en
  déclarant la portée.

## Les deux phases

| | Phase 1 | Phase 2 |
| --- | --- | --- |
| Où | validateur de la route, hors verrou, avant l'interception | opération d'état, sous le verrou |
| Lit | la requête et les faits immuables de la portée (`request.Scope`) | l'état |
| Rend | un `50035` qui réunit toutes ses erreurs de champ ; ou `50109`, `50006`, `10014` | un seul refus (`StateFailure`), traduit par `DiscordError.FromStateFailure` |
| Exemples | types, longueurs, bornes et énumérations du schéma ; champ requis ; nom vide d'un salon de guilde ; `icon` d'un group DM | ressource secondaire (`10008`, `10007`, `10011`) ; `type` contre ce que le salon peut devenir ; `parent_id` ; bornes par type ; limites ; permissions |

**Critère de classement.** Une règle va en phase 1 si elle se décide avec la requête et le schéma
de la portée, **et** si le schéma de la spec l'exprime ou qu'une observation l'y place. Tout ce qui
lit une donnée modifiable va en phase 2. Dans le doute : phase 2, avec un point utilisateur.

L'arbre `errors` à plusieurs branches est celui de la phase 1 (`FormErrors`) ; celui d'un refus de
phase 2 n'a qu'une feuille.

## Lecteurs communs et messages exacts

`FormValidation` (`Rest/FormValidation.cs`) ne lit aucun état. Chemin de l'erreur : le nom du champ
(ou `parent.0.champ` par `FormErrors.Scope`).

| Aide | Accepte | Refus (code de champ : message) |
| --- | --- | --- |
| `TryReadJsonObject` | un objet JSON | corps absent ou illisible : 400 `50109` ; racine qui n'est pas un objet : `MODEL_TYPE_CONVERT` « Only dictionaries may be used in a ModelType » à la racine |
| `ReadRouteSnowflake`, `ValidateRouteSnowflake`, `ReadQuerySnowflake`, `TryReadSnowflake` | chiffres décimaux seuls, sur 64 bits ; dans un corps, chaîne ou nombre JSON | `NUMBER_TYPE_COERCE` « Value "abc" is not snowflake. » |
| `ReadOptionalInteger`, `ReadQueryInteger` | entier JSON ou chaîne numérique, signe permis ; absent et `null` = inchangé | `NUMBER_TYPE_COERCE` « Value "x" is not int. » ; `NUMBER_TYPE_MIN` « int value should be greater than or equal to 0. » ; `NUMBER_TYPE_MAX` « int value should be less than or equal to 21600. » |
| `ReadOptionalBoolean` (corps) | `true`, `false`, les nombres `1` et `0` ; absent et `null` = inchangé | `BOOLEAN_TYPE_CONVERT` « Must be either true or false. » |
| `ReadQueryBoolean` | `true`, `false` sans casse, `1`, `0` | `BOOLEAN_TYPE_CONVERT` « Must be either true or false. » |
| `ReadOptionalString`, `ReadNullableString` | une chaîne (et `null` pour la seconde, qui distingue absent de `null`) | `BASE_TYPE_BAD_TYPE` « Value must be of type string. » |
| `CheckLength` | longueur en points de code dans les bornes | `BASE_TYPE_BAD_LENGTH` « Must be between 1 and 100 in length. » |
| `CheckMaxLength`, `CheckMaxCount` | longueur ou nombre d'éléments sous la borne | `BASE_TYPE_MAX_LENGTH` « Must be 2000 or fewer in length. » |
| `TryReadArray` | un tableau ; absent et `null` = rien | `BASE_TYPE_BAD_TYPE` « Value must be of type array. » |
| `TryReadObject` | un objet ; absent et `null` = rien | `MODEL_TYPE_CONVERT` au champ |
| `ReadSnowflakeArray` | tableau de Snowflakes, taille et unicité | `BASE_TYPE_BAD_LENGTH`, `BASE_TYPE_MAX_LENGTH`, `BASE_TYPE_ARRAY_UNIQUE` « Array values must be unique. » |
| `AddRequired` | — | `BASE_TYPE_REQUIRED` « This field is required » |
| `TryReadDateTime` | date-heure ISO 8601 | `DATE_TYPE_PARSE` « Could not parse "…" as a date-time. » |
| `AddChoices` | — | `BASE_TYPE_CHOICES` « Value must be one of (…). » |
| `AddEnumCoerce` | — | `ENUM_TYPE_COERCE` « Value "99" is not a valid enum value. » |
| `GuildValidators.ReadImage` | absent = inchangé, `null` = retiré, image en *data URI* | chaîne qui n'est pas une image : `IMAGE_INVALID` « Invalid image data » ; valeur qui n'est pas une chaîne : `BASE_TYPE_BAD_TYPE` |

Statut de ces messages :

| Message | Statut | Point |
| --- | --- | --- |
| `NUMBER_TYPE_MIN`, `NUMBER_TYPE_MAX`, `NUMBER_TYPE_COERCE` « … is not int. » | observé (`rate_limit_per_user`) | UR-004 |
| `BOOLEAN_TYPE_CONVERT` dans un corps ; `1` accepté comme `true`, `0` comme `false` ; autres nombres refusés | observé | UR-004 |
| chaîne `"true"` refusée dans un corps | démentie le 2026-12-06 (UR-004, 3ᵉ exécution) ; fake non aligné : PAR-ERR-03H | UR-004 |
| autres chaînes, objets et tableaux refusés dans un corps | hypothèse | UR-004 |
| `BOOLEAN_TYPE_CONVERT` en query | observé sur trois routes ; extrapolé aux autres paramètres | UR-004 |
| `BASE_TYPE_BAD_LENGTH` « between 1 and 100 » | observé (nom d'un salon de guilde) | UR-004 |
| `IMAGE_INVALID`, `BASE_TYPE_BAD_TYPE` pour `icon` ; `DATE_TYPE_PARSE` ; `BASE_TYPE_ARRAY_UNIQUE` | hypothèses | UR-022 ; [`errors.md`](../parity/errors.md) |

## `BASE_TYPE_CHOICES` et `FormatChoices`

- **Format** : celui d'un tuple Python. Valeurs séparées par `, ` ; une seule valeur est suivie
  d'une virgule : `(0,)`, `(0, 5)`. Le message se termine par un point après la parenthèse.
  Observé pour une liste d'entiers à une valeur (UR-004) ; les listes à plusieurs valeurs en sont
  extrapolées.
- **Une seule aide écrit ces listes** : `FormValidation.FormatChoices`, en deux surcharges.
  Entiers : `(1, 2)`, `(0,)`. Chaînes : entre guillemets simples, `('a', 'b')`, `('a',)` (forme
  supposée, non observée). `AddChoices` ajoute l'erreur ; aucun validateur ne compose le message.
- **Appelants** : `ChannelValidators.ReadChoice` et `ValidateTagSetting`, `GuildValidators`
  (`preferred_locale`), `CommandValidators`, `ReactionValidators`, `MessageValidators`,
  `MessageFormReaders`, `InteractionCallbackValidators`, `DiscordError.InvalidChannelType` et
  `DiscordError.InvalidInteractionCallbackType`.
- **Exception** : la liste des locales d'une commande (`CommandValidators`, dictionnaires de
  localisation) s'écrit sans guillemets. C'est une autre hypothèse de forme, laissée telle quelle.
- Les listes à une valeur des types de callback (`(1,)` pour un ping, `(8,)` pour une
  autocomplétion) et du type d'une option dans un groupe de sous-commandes (`(1,)`) sont des
  hypothèses : aucune de ces routes n'est observée.

## `PATCH /channels/{channel_id}`

Portée : `RouteScope.Channel()`. Validateur : `ChannelValidators.ValidateChannelPatch`, qui choisit
son schéma par `request.Scope.ChannelSchema` et rend un `ChannelPatch`. Opération :
`FakeDiscordState.UpdateChannel`.

### Phase 1, par schéma

| Schéma | Champs lus | Le reste |
| --- | --- | --- |
| `Guild` (`UpdateGuildChannelRequestPartial`) | tableau ci-dessous | — |
| `Dm` (`UpdateDMRequestPartial`) | `name` : chaîne nullable de 0 à 100, que l'état ignore | clés ignorées sans être validées (UR-064) |
| `GroupDm` (`UpdateGroupDMRequestPartial`) | `name` : 0 à 100, `""` efface le nom ; `icon` : `GuildValidators.ReadImage` | clés ignorées sans être validées |

Un nom de DM ou de group DM trop long reçoit `BASE_TYPE_BAD_LENGTH` « Must be between 0 and 100 in
length. » (borne de la spec ; message déduit de l'observé « between 1 and 100 »).

Schéma `Guild`, dans l'ordre de lecture :

1. corps illisible ou qui n'est pas un objet : `50109`, `50035` ;
2. **`type`**, par `ChannelValidators.TryReadChannelType` (plus bas) : hors énumération, le
   validateur rend tout de suite un `50035` qui ne porte que `type` ; aucun autre champ n'est lu ;
3. tout le reste, réuni dans un seul `50035` :

| Champ | Règle de phase 1 |
| --- | --- |
| `name` | chaîne nullable ; `CheckGuildChannelName` (plus bas) |
| `topic` | chaîne nullable ; 0 à 4096 (`TopicMaxLength`, la borne la plus large) |
| `nsfw` | booléen |
| `rate_limit_per_user`, `default_thread_rate_limit_per_user` | entier de 0 à 21600 |
| `position` | entier ≥ 0 |
| `parent_id` | absent = inchangé, `null` = sortir de la catégorie, Snowflake = déplacer |
| `bitrate` | entier ≥ 8000 |
| `user_limit` | entier ≥ 0 |
| `rtc_region` | chaîne nullable |
| `video_quality_mode` | `ReadChoice` parmi `(1, 2)` |
| `default_auto_archive_duration` | `ReadChoice` parmi `(60, 1440, 4320, 10080)` |
| `default_sort_order` | `ReadChoice` parmi `(0, 1)` ; `null` l'efface |
| `default_forum_layout` | `ReadChoice` parmi `(0, 1, 2)` |
| `flags`, `default_tag_setting`, `default_reaction_emoji`, `available_tags` | validés, puis ignorés (M4-REST-01) |
| `permission_overwrites` | ni validé ni appliqué (M4-REST-05) |

- `ReadChoice` lit un entier puis ajoute `BASE_TYPE_CHOICES` avec la liste ; ces erreurs sont
  réunies au reste. Démenti le 2026-12-06 pour `video_quality_mode` (UR-004, 3ᵉ exécution) ; fake
  non aligné : PAR-ERR-03H. Les trois autres énumérations ne sont pas observées.
- Un champ hors de la famille du salon (`bitrate` sur un salon texte) est validé comme les autres,
  puis ignoré par l'état.
- La borne de `topic` à 1024, les plafonds de `bitrate` et de `user_limit` dépendent du type : ils
  ne sont pas dans le schéma de la spec et sont jugés en phase 2.

### Nom d'un salon de guilde

`ChannelValidators.CheckGuildChannelName(name, path, errors)`, règle unique de la modification et
de la création :

- nom vide : dans le même `_errors` et dans cet ordre, `BASE_TYPE_BAD_LENGTH` « Must be between 1
  and 100 in length. » puis `CHANNEL_NAME_INVALID` « Channel name cannot be "" »
  (`DiscordError.AddEmptyChannelName`, seul auteur du second code) ; observé au `PATCH` et à la
  création (UR-004) ;
- nom de plus de 100 points de code : le premier code seul ;
- le fake ne normalise pas les noms : seule la chaîne vide produit `CHANNEL_NAME_INVALID`.

L'état garde l'invariant `InvalidChannelName` pour tout appelant ; par REST, la phase 1 l'a déjà
refusé.

### Phase 2

Ordre de `UpdateChannel` pour un salon de guilde, un refus à la fois : `type`, `parent_id`, `name`,
`topic`, `bitrate`, `user_limit`. La conversion s'applique d'abord ; les autres champs sont jugés
contre le nouveau type.

| Refus (`StateFailureKind`) | Réponse | Statut |
| --- | --- | --- |
| `ChannelTypeNotChangeable`, `InvalidChannelType` | tableau de `type` ci-dessous | — |
| `InvalidChannelParent`, `ChannelParentNotCategory`, `ChannelCannotHaveParent`, `ChannelParentFull` | tableau de `parent_id` ci-dessous | — |
| `InvalidChannelTopic` : `topic` > 1024 hors forum et media | 400 `50035`, `topic` : `BASE_TYPE_BAD_LENGTH` « Must be between 0 and 1024 in length. » | borne documentée, forme supposée (lot C) |
| `ChannelBitrateTooHigh` | 400 `30052` « Bitrate is too high for channel of this type » | code documenté, statut supposé (lot C) |
| `InvalidChannelUserLimit`, avec `Limit` | 400 `50035`, `user_limit` : `NUMBER_TYPE_MAX` « int value should be less than or equal to 99. » (10000 en stage) | borne documentée, forme supposée (lot C) |

## `type` d'un salon de guilde

`ChannelValidators.ChannelTypes` est l'énumération de la phase 1 : les treize types de salon des
docs, `0, 1, 2, 3, 4, 5, 10, 11, 12, 13, 14, 15, 16`. Ce n'est ni la liste du schéma de la spec, ni
ce que le fake sait créer ou convertir.

`TryReadChannelType(root, out type, out error)`, appelé par `ValidateChannelPatch` (schéma `Guild`)
et par `GuildValidators.ValidateCreateGuildChannel`, juste après la lecture de l'objet JSON :

- absent ou `null` : pas de changement de type (`0` à la création) ;
- un nombre ou une chaîne écrits en chiffres décimaux seuls, dont la valeur est l'un des treize :
  accepté (`"0"` et `"00"` passent ; `"+0"` et `" 0"` sont refusés) ;
- tout le reste (`99`, `4294967296`, `1e3`, `99.0`, `"x"`, booléen, tableau, objet) :
  `ENUM_TYPE_COERCE`, **seul** dans l'arbre. La valeur citée est le texte de la chaîne, ou le JSON
  brut. `type` ne produit aucun `NUMBER_TYPE_*` ;
- les schémas `Dm` et `GroupDm` ne lisent pas `type`.

Seul `type` coupe ainsi la phase 1 : `FormErrors` ne classe pas les erreurs, et une autre erreur de
conversion (`NUMBER_TYPE_COERCE`, `BOOLEAN_TYPE_CONVERT`) reste réunie aux contraintes (E17,
démentie : PAR-ERR-03H).
Un `type` hors énumération ne consomme pas de règle `Intercept`.

| Cas | Réponse | Phase | Statut |
| --- | --- | --- | --- |
| `type` hors énumération, au `PATCH` et à la création | 400 `50035`, `type` : `ENUM_TYPE_COERCE` « Value "99" is not a valid enum value. », seul | 1, avant tout autre champ | observé au `PATCH` pour 99 (UR-004) ; création, valeur non entière, lecture des chaînes : E14 |
| `PATCH`, `type` absent, `null` ou égal au type courant | 200, inchangé | — | observé pour un salon texte (UR-004) ; autres salons : E15 |
| `PATCH`, salon **texte**, tout autre type de l'énumération (5 compris) | 400 `50035`, `type` : `BASE_TYPE_CHOICES` « Value must be one of (0,). » | 2 | observé pour 2 et 5 dans une guilde sans `NEWS` (UR-004, UR-065) ; autres valeurs : E14 |
| `PATCH`, salon d'**annonces**, `type` 0 | 200, converti en texte ; à sens unique | 2 | choix du fake (E18, UR-067) |
| `PATCH`, salon d'**annonces**, tout autre type de l'énumération | 400 `50035`, `type` : `BASE_TYPE_CHOICES` « Value must be one of (0, 5). » | 2 | choix du fake (E18, UR-067) |
| `PATCH`, salon qui ne se convertit jamais (voix, stage, catégorie, forum, media), tout autre type de l'énumération | 400 `50035`, `type` : `CHANNEL_TYPE_CHANGE_INVALID` « This channel's type cannot be changed » (sans point final) | 2 | observé pour un salon vocal (UR-004) ; les quatre autres : E15 |
| création, type de l'énumération que le fake ne crée pas : 1, 3, 10, 11, 12, 14 | 400 `50024` « Cannot execute action on this channel type », sans arbre `errors` | 2, après la forme | observé pour 14 (UR-004) ; autres valeurs et ordre : E16 |
| création, type 5 | 201 | — | écart assumé (E19, UR-066) |

- La liste de `BASE_TYPE_CHOICES` est « ce que ce salon peut être » : son type courant et les
  conversions que la guilde permet à l'appelant, en ordre croissant
  (`ChannelTraits.TypeChoicesOf`, portée par `StateFailure.Choices`, écrite par
  `DiscordError.InvalidChannelType`). Les deux lectures des conversions (`ConvertibleTo`,
  `CanBecome`) : [`state.md`](state.md).
- Un salon se convertit ou non selon **son** type, pas selon la valeur demandée : un salon vocal
  reçoit `CHANNEL_TYPE_CHANGE_INVALID` pour 0 comme pour 13.
- La conversion 5 → 0 garde ID, nom, parent, position, `topic`, `nsfw` et messages ; les champs du
  même `PATCH` sont jugés contre le type texte, et l'ensemble publie un seul `ChannelUpdated`.
- À la création, le refus `50024` vient de `CreateGuildChannel`, après l'accès à la guilde et la
  limite de 500 salons, avant le parent.
- Les fonctionnalités de guilde ne sont pas modélisées : le fake se comporte comme une guilde sans
  `NEWS` pour la conversion, mais crée un salon d'annonces ou un stage dans toute guilde. À
  implémenter (M4-REST-10, après `M4-ADR-10`) : contrôles par `features`.

## `parent_id`

Trois états sur le fil : clé absente = inchangé ; `null` = sortir de la catégorie ; ID = déplacer.
NetCord n'envoie jamais `null` (ses options sont `WhenWritingNull`) : le test de route construit la
requête à la main. Les invariants, vérifiés dans cet ordre par `CheckParent` :

| Refus (`StateFailureKind`) | Réponse (400 `50035`, champ `parent_id`) | Statut |
| --- | --- | --- |
| `InvalidChannelParent` : parent inconnu ou d'une autre guilde | `CHANNEL_PARENT_INVALID` « Category does not exist » | observé (UR-004, UR-008) |
| `ChannelParentNotCategory` | `CHANNEL_PARENT_INVALID_TYPE` « Not a category » | observé (UR-008) |
| `ChannelCannotHaveParent` : le salon est une catégorie | `CHANNEL_PARENT_INVALID` « Categories cannot have subcategories » | code de champ démenti le 2026-12-06 (UR-008), message confirmé ; fake non aligné : PAR-REST-02A |
| `ChannelParentFull` : 50 enfants | `CHANNEL_PARENT_MAX_CHANNELS` « Maximum number of channels in category reached (50) » | observé (UR-008) |

Dans le lot de positions, le chemin de l'erreur est `N.parent_id`, `N` étant l'indice de l'entrée
(`StateFailure.Index`). `parent_id` est jugé en phase 2 : `{"name":"","parent_id":"1"}` ne rend que
`name` (observé, UR-004). Ces refus à la création sous un parent et dans le lot de positions :
extrapolation (UR-009, UR-010).

## `POST /guilds/{guild_id}/channels`

Validateur : `GuildValidators.ValidateCreateGuildChannel` (schéma `CreateGuildChannelRequest`).
Opération : `FakeDiscordState.CreateGuildChannel`.

- Phase 1 : ID de guilde ; corps ; `type` d'abord (`TryReadChannelType`) ; puis, réunis : `name`
  requis (`BASE_TYPE_REQUIRED`) et jugé par `CheckGuildChannelName`, et les mêmes champs et bornes
  que le `PATCH` ; `permission_overwrites` n'est jugé que pour son type et sa taille.
- Phase 2, dans l'ordre : accès à la guilde ; 500 salons ⇒ 400 `30013` « Maximum number of guild
  channels reached (500) » (code documenté, statut supposé) ; type non créable ⇒ 400 `50024` ;
  parent ; nom ; `topic` ; `bitrate` ; `user_limit`.
- Portée de la route : à implémenter (PAR-ERR-03D). D'ici là, `{"name":""}` sur une guilde hors du
  bot répond `50035`.

## `PATCH /guilds/{guild_id}/channels`

Validateur : `GuildValidators.ValidateChannelPositions`. Opération :
`FakeDiscordState.UpdateChannelPositions`.

- Phase 1 : le corps est un tableau (`BASE_TYPE_BAD_TYPE` à la racine sinon) d'objets
  (`MODEL_TYPE_CONVERT` à l'indice sinon) ; `id` requis ; `position` ≥ 0, `null` = inchangé ;
  `parent_id` à trois états ; `lock_permissions` validé, sans effet avant M4-REST-05. Erreurs à
  `N.champ`.
- Phase 2, dans l'ordre : accès à la guilde ; ID qui n'est pas un salon de la guilde ⇒ 404
  `10003`, rien n'est écrit ; plus d'une entrée dont le `parent_id` diffère du parent courant ⇒ 400
  `40009` « Only one channel can have a parent_id modified at a time » ; invariants de parent.
- Réponse 204 ; un `ChannelUpdated` par salon réellement changé.

## Salons privés

`icon` n'appartient qu'au schéma `GroupDm` : sur un salon de guilde ou un DM 1:1, la clé est
ignorée sans être lue. Les opérations d'état, les invariants et les faits : [`state.md`](state.md),
« Salons privés » ; décision : [ADR 0014](../adr/0014-private-channels-dm-and-group-dm.md). Un group
DM répond comme un DM 1:1 partout où l'état teste « salon sans guilde » ; le tableau ne liste que ce
qui diffère.

| Route | Sur un salon privé |
| --- | --- |
| `POST /users/@me/channels` avec `recipient_id` | `GetOrCreateDmChannel` : `10013` (utilisateur inconnu), puis `50007` (le bot lui-même), sinon le DM est créé ou retrouvé. Le corps d'abord : `50109` s'il est absent ou non JSON, `50035` pour `nicks` qui n'est pas un objet, pour `access_tokens` qui n'est pas un tableau de chaînes ou si `recipient_id` manque (sans `access_tokens`) |
| `POST /users/@me/channels` avec un `access_tokens` non vide | 403 `50025`, quels que soient les jetons ; un tableau vide vaut « absent » |
| `GET /channels/{channel_id}` | 200 ; `PrivateGroupChannelResponse` pour le type 3 |
| `PATCH /channels/{channel_id}` | `name` et `icon` seulement (phase 1 : voir ci-dessus) ; `ChannelUpdated` si une valeur change ; `name: ""` efface le nom, `name: null` ne change rien, `icon: null` retire l'icône ; NetCord n'envoie jamais ces `null` : le test de route construit la requête à la main. Le `PATCH` d'un DM 1:1 ne change rien |
| `DELETE /channels/{channel_id}` | DM 1:1 : 200, le salon tel quel, rien d'écrit. Group DM : 200 avec le salon tel qu'il était, le bot le quitte (salon retiré avec ses messages, `ChannelDeleted`), ensuite 404 `10003` |
| `PUT /channels/{channel_id}/recipients/{user_id}` | toujours refusé, voir l'ordre ci-dessous |
| `DELETE /channels/{channel_id}/recipients/{user_id}` | 204 ; hors d'un group DM : 400 `50024` ; `user_id` qui n'est pas destinataire (inconnu compris) : 204 sans rien écrire ; `user_id` = le bot : 204, et le bot quitte le groupe comme par `DELETE` du salon ; les messages d'un destinataire retiré restent |
| `GET /guilds/{guild_id}/channels` | n'en liste aucun |
| suppression d'un message d'autrui, `bulk-delete`, `crosspost` | `50003`, comme dans un DM |

Ordre de `PUT /channels/{channel_id}/recipients/{user_id}` (`RecipientValidators`,
`FakeDiscordState.CheckGroupDmRecipientAdd`, `RecipientRoutes`) :

1. `channel_id` mal formé : `50035` `NUMBER_TYPE_COERCE`, lu par le pipeline ;
2. accès au salon, par la portée : 404 `10003`, ou 403 `50001` pour un salon d'une guilde sans le bot ;
3. forme : `user_id` mal formé ; corps absent ou non JSON ⇒ `50109` ; corps qui n'est pas un objet ⇒
   `MODEL_TYPE_CONVERT` ; `access_token` ou `nick` qui n'est pas une chaîne ⇒ `BASE_TYPE_BAD_TYPE`, de
   plus de 152 133 caractères ⇒ `BASE_TYPE_MAX_LENGTH` ; `{}` est bien formé ; tout est réuni dans un
   arbre `50035` ;
4. salon qui n'est pas un group DM ⇒ 400 `50024` ;
5. utilisateur inconnu ⇒ 404 `10013` ;
6. 403 `50025`, quel que soit `access_token` (`null` ou absent compris) : le fake n'a aucun grant OAuth2.

`DELETE …/recipients/{user_id}` suit le même début : `channel_id`, accès, puis `user_id` (aucun corps).
La ligne de parité du `PUT` reste 🟡 : le succès n'est pas simulable (UR-021).

### Hypothèses des salons privés

Le fake implémente la réponse indiquée ; les lignes de parité restent 🟡 « à confirmer (UR-022) » tant que
le test manuel n'est pas fait (il demande un parcours OAuth2 `gdm.join`, coûteux) ; `50007` relève d'UR-003.

| Sujet | Réponse du fake | Statut | Point |
| --- | --- | --- | --- |
| objet du group DM | `owner_id` = le bot, `managed: true`, `application_id` = l'application, `recipients` sans le bot, `name: null` pour un groupe sans nom | hypothèse | UR-022 |
| limites | dix participants **bot compris**, dix group DM « actifs » = dix dont le bot fait partie | hypothèse | UR-022 |
| `icon`, `name` du `PATCH` | codes d'`icon` (`IMAGE_INVALID`, `BASE_TYPE_BAD_TYPE`) et message de la borne du nom, déduit de la spec (0 à 100) | hypothèse | UR-022 |
| `DELETE` du salon | le bot quitte ; 200 avec le salon ; accès ensuite : 404 `10003`, non 403 `50001` | hypothèse | UR-021, UR-022 |
| routes de destinataires | corps absent du `PUT` ⇒ `50109` ; `50024` hors d'un group DM ; `10013` ; `50025` ; ordre ci-dessus ; `DELETE` d'un non-destinataire ⇒ 204 ; `DELETE` du bot = départ | hypothèse | UR-022 |
| `POST /users/@me/channels` avec le bot | 403 `50007` ; statut et code | hypothèse | UR-003 |
| `50003` à la suppression d'un message d'autrui dans un group DM | comme un DM | hypothèse | UR-011, UR-022 |
| Gateway du group DM : events et intent | voir [`state.md`](state.md), « Salons privés » | hypothèse | UR-022 |

## `10014` (emoji)

| Cas | Livré | À implémenter (PAR-ERR-05A) |
| --- | --- | --- |
| emoji mal formé dans le chemin (`ReactionValidators`, phase 1), `PUT …/reactions/{emoji_name}/@me` | 404 `10014` | **400** `10014` (décision UR-072) |
| emoji mal formé, `GET` et `DELETE …/reactions/{emoji_name}…` | 404 `10014` | inchangé : 404 jusqu'à leur observation (UR-072) |

`DiscordError.UnknownEmoji()` est aujourd'hui l'unique fabrique, en 404.

## Observé, extrapolé, à confirmer

Les identifiants O et E sont ceux que citent le code, les tests et les matrices de parité
(« E12 de l'amendement 05C »). Chaque ligne renvoie au point qui la tranche.

| | Règle | Statut | Point |
| --- | --- | --- | --- |
| O1 | `PATCH /channels/{channel_id}` : `10003`, `50001` avant `50035` | observé | UR-004 |
| O2 | forme et nom vide réunis ; `type` et `parent_id` ensuite, seuls | observé | UR-004 |
| O3 | `type` refusé : `BASE_TYPE_CHOICES`, liste en tuple | observé | UR-004 |
| O4 | salon texte d'une guilde sans `NEWS` : « (0,) » pour 2 et 5 ; type courant ⇒ 200 | observé, reproduit par le fake | UR-004, UR-065 |
| E1 | portée avant la validation sur les autres routes sous `/channels/{channel_id}` | observé le 2026-12-06 pour `POST …/messages` et `PUT …/reactions/{emoji_name}/@me` ; autres routes : extrapolation ; fake non aligné (il valide d'abord) : PAR-ERR-03C | UR-011, UR-014 ; UR-062 |
| E2 | portée avant la validation sur les routes sous `/guilds/{guild_id}` | extrapolation ; fake non aligné : PAR-ERR-03D | UR-001 ; UR-062 |
| E3 | ressource secondaire du chemin cherchée après la phase 1 | démentie le 2026-12-06 (UR-014) pour les réactions : le message passe avant la forme de l'emoji ; fake non aligné : PAR-ERR-03C. Messages : non probant ; membres et rôles : extrapolation | UR-014 ; UR-011, UR-019, UR-024 |
| E4 | `50109` et query en phase 1, donc après la portée | observé pour le corps ; infirmée le 2026-12-06 (UR-011) pour la query, jugée avant la portée ; le fake la juge avant sur les routes sans portée : à garder par PAR-ERR-03C | UR-004 ; UR-011 |
| E5 | commandes de guilde : validation avant l'accès | hypothèse | UR-048 |
| E6 | routes à jeton : validation avant les règles du jeton | hypothèse | UR-005, UR-041 |
| E7 | ID secondaire mal formé sous un conteneur inconnu ⇒ `10003` | démentie le 2026-12-06 (UR-014) : la forme des ID du chemin passe avant la portée ; le fake rend ce `50035` sur les routes sans portée : à garder par PAR-ERR-03C | UR-014 |
| E8 | DM et group DM : clés hors schéma ignorées sans validation | observé pour le DM 1:1 ; group DM : extrapolation | UR-004, UR-064 ; UR-022 |
| E9 | `parent_id` et bornes par type en phase 2 | observé pour `parent_id` ; bornes par type : extrapolation | UR-004 ; UR-010 |
| E10 | liste à deux valeurs croissante ; `(2,)` pour un salon non convertible ; liste des types créables à la création | démentie le 2026-12-03 (UR-004, 2ᵉ exécution) pour le salon non convertible et pour la création : tableau de `type`, E15, E16 ; liste à deux valeurs : extrapolation (guilde avec `NEWS`) | UR-004 ; UR-010 |
| E11 | `type` hors énumération : phase 1, `BASE_TYPE_CHOICES` avec la liste de la spec | démentie le 2026-12-03 (UR-004, 2ᵉ exécution) : phase 1 confirmée, mais `ENUM_TYPE_COERCE`, seul et sans liste : tableau de `type`, E14 | UR-004 |
| E12 | `CHANNEL_NAME_INVALID` à la création d'un salon | observé | UR-004 |
| E13 | une requête refusée compte dans son bucket | observé ; non modélisé (M6-02) | UR-004 |
| E14 | `ENUM_TYPE_COERCE` à la création et pour un `type` non entier ; énumération = types des docs (1, 3, 10, 11, 12 la passent ; 6 et 21 n'en sont pas) ; `"00"` accepté, `"+0"` et `" 0"` refusés | observé à la création ; démentie le 2026-12-06 (UR-004, 3ᵉ exécution) pour un `type` non numérique, pour 6 et 21, pour la lecture des chaînes et pour la réponse à 1 et 11 ; fake non aligné : PAR-ERR-03H | UR-004 |
| E15 | `CHANNEL_TYPE_CHANGE_INVALID` pour stage, catégorie, forum, media ; en phase 2, seul ; type courant d'un salon non convertible accepté | observé pour un salon vocal (phase 2, type courant accepté) ; les quatre autres types : extrapolation | UR-004, UR-010 |
| E16 | création : `50024` pour 1, 3, 10, 11, 12 ; `50024` après un `50035` de forme | ordre observé ; démentie le 2026-12-06 (UR-004, 3ᵉ exécution) pour le type 1 ; fake non aligné : PAR-ERR-03H | UR-004 |
| E17 | seul `type` coupe la phase 1 ; les autres erreurs de conversion restent réunies aux contraintes | démentie le 2026-12-06 (UR-004, 3ᵉ exécution) ; règle étendue à toutes les routes (UR-074) ; fake non aligné : PAR-ERR-03H | UR-004, UR-074 |
| E18 | salon d'annonces : liste `(0, 5)`, 5 → 0 accepté ; le salon devenu texte annonce `(0,)` | choix du fake | UR-067 ; UR-010 |
| E19 | création d'un type 5 dans une guilde sans `NEWS` : le fake crée le salon | écart assumé | UR-066 ; UR-010 |

E3 étant démentie pour les réactions, la correction est locale (PAR-ERR-03C) : la forme de l'emoji
est jugée dans l'opération d'état, après le message. Si E1 ou E2 l'était pour une famille, on
retirerait la portée de ses liaisons, sans toucher au pipeline.

## Hypothèses de l'ADR 0013

Corriger l'un de ces points ne change pas le modèle. Les lignes de parité des lots B et C restent
🟡 « à confirmer » tant que le point n'est pas tranché (PAR-REST-02).

| Lot | Hypothèses | Point |
| --- | --- | --- |
| A — hiérarchie | codes de champ et messages des refus de parent ; à la suppression d'une catégorie, `CHANNEL_UPDATE` des enfants avant le `CHANNEL_DELETE` ; les enfants gardent leur position ; aucun `MESSAGE_DELETE` pour les messages d'un salon supprimé. **Tranché le 2026-12-06** : tout est confirmé, sauf le code de champ d'un parent donné à une catégorie (tableau de `parent_id`) ; fake non aligné : PAR-REST-02A | UR-008 |
| B — positions | groupes de tri ; position par défaut d'un nouveau salon ; pas de renumérotation des voisins ; position inchangée par un déplacement ; ordre de `GET /guilds/{guild_id}/channels` par ID ; sens de « changes `parent_id` » pour `40009` ; `10003` pour un ID inconnu et ordre des `CHANNEL_UPDATE` du lot de positions | UR-009 |
| C — types | slowmode remis à `0` par la conversion vers les annonces ; `rate_limit_per_user` (émis à `0`) et `default_thread_rate_limit_per_user` d'un salon d'annonces (les docs se contredisent : `Modify Channel` l'exclut, `Create Guild Channel` l'inclut ; le fake suit la création) ; conversion appliquée avant les autres champs ; forme du refus d'un `topic` > 1024 et d'un `user_limit` trop grand ; statut HTTP de `30052` et de `30013` ; `40058` pour un salon media ; bitrate par défaut de 64000 ; champ hors de sa famille validé puis ignoré ; liste `(0, 5)` et conversion 5 → 0 d'un salon d'annonces ; réponse de Discord à la création d'un type 5 sans `NEWS` | UR-010 |

Dans une guilde du fake, « slowmode remis à `0` » et « conversion avant les autres champs » ne se
voient par REST que pour 5 → 0 ; la conversion 0 → 5 est couverte par les tests d'état en
`StateCaller.Fixture`.

## À implémenter

| Tâche | Ce qu'elle change ici |
| --- | --- |
| PAR-ERR-03C | portée des 19 routes sous `/channels/{channel_id}/…` ; ordre de leurs refus d'après UR-011 et UR-014 : forme des ID du chemin et de la query, puis salon, puis message, puis forme de l'emoji (E1, E3, E4, E7) |
| PAR-ERR-03D | portée des 27 routes sous `/guilds/{guild_id}`, dont `POST /guilds/{guild_id}/channels` |
| PAR-ERR-03H | `type`, booléens, énumérations et coupure par une erreur de conversion, d'après la troisième exécution d'UR-004 et UR-074 (E14, E16, E17) |
| PAR-REST-02A | code de champ d'un parent donné à une catégorie, d'après UR-008 (lot A) |
| PAR-ERR-05A | statut de `10014` au `PUT` (tableau plus haut) |
| M4-REST-10 | contrôles par `features` : `NEWS` (conversion et création du type 5), Community (type 13) |
| M4-REST-01 | schéma `Thread` du `PATCH` ; `type` reçu par un thread ; tags de forum |
| M4-REST-05 | `permission_overwrites`, `lock_permissions` ; place du contrôle `50013` |
| M6-02 | quotas : contrôle des buckets avant la portée (E13) |

## Sondes du 2026-12-06 : fake à aligner

Les statuts de ce fichier tiennent compte des sondes du 2026-12-06 ; les réponses décrites restent
celles que le fake rend aujourd'hui. Trois tâches de code l'alignent et réécrivent ici, dans la
même tâche, les règles, les messages et les statuts qu'elles changent : PAR-ERR-03H (UR-004,
troisième exécution ; UR-074), PAR-ERR-03C (UR-011, UR-014) et PAR-REST-02A (UR-008).
