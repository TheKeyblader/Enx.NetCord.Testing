# Validation REST — conception interne

> Domaine : validateurs de `src/Enx.NetCord.Testing/Rest/**` (`FormValidation`, `FormErrors`,
> `Routes/<Domaine>/<Domaine>Validators.cs`) et refus des opérations d'état, vus par REST.
> Tenu par le `rest-implementer` ([règles](README.md)). Le « pourquoi » est dans
> l'[ADR 0005](../adr/0005-rest-routing-and-pipeline.md) et ses amendements 05C (portée, deux
> phases, `type` d'un salon) et 05I (ordre de la portée et du corps), et dans l'[ADR 0013](../adr/0013-channel-hierarchy-and-types.md)
> (hiérarchie et types de salons). Les étapes du pipeline : [`rest-pipeline.md`](rest-pipeline.md).
> Le modèle et les opérations d'état : [`state.md`](state.md). Les observations du vrai Discord
> sont dans les « Réponse » des points cités de [`user-review.md`](../user-review.md).
>
> **Périmètre actuel** : les règles communes, les salons (ADR 0005 et 0013), les commandes d'application,
> les membres, les rôles, les bans, la recherche de membres, la structure des composants d'un message
> (toutes les routes qui en envoient) et d'un modal, des messages, le sondage, le forward et les limites d'envoi, et les
> réactions, et les webhooks. Les autres familles (guildes…) rejoignent ce fichier au fil de leurs tâches. Les refus des routes à jeton (callback
> d'interaction et `/webhooks/{webhook_id}/{webhook_token}…` d'une interaction) sont décrits dans
> [`interactions.md`](interactions.md) (« Réponse initiale », « Routes à jeton ») ; ce fichier n'en garde
> que la place dans l'ordre d'une tentative.

## Ordre des refus d'une tentative

| Rang | Étape | Refus |
| --- | --- | --- |
| 1 | résolution | 404 code `0` (ou `NotSupportedException` en mode `Strict`), 405 code `0` |
| 2 | authentification | 401 code `0` |
| 3 | forme du chemin puis de la query (pas 2 bis a), routes qui déclarent une portée | **un** 400 `50035` qui réunit les ID du chemin mal formés ; chemin valide seulement, **un** 400 `50035` des erreurs de query |
| 4 | portée jugée avant le corps (pas 2 bis c) : salons et guilde elle-même | 404 `10003` ; 404 `10004` ; 403 `50001` |
| 5 | validateur (phase 1) | 400 `50109` ; **un** 400 `50035` qui réunit les erreurs de champ (les conversions seules s'il y en a : « Coupure par une erreur de conversion ») ; 400 `50006` |
| 5 bis | portée jugée après le corps (étape 3 bis) : sous-ressources d'une guilde | 404 `10004` ; 403 `50001` |
| 6 | interception | erreur ou 429 injectés |
| 7 | opération d'état (phase 2) | **un** refus, le premier dans l'ordre de l'opération |

- Routes à portée : toutes celles sous `/channels/{channel_id}` et `/guilds/{guild_id}`. Chacune passe par le
  rang 4 **ou** 5 bis, selon sa liaison (« Ordre de la portée sous `/guilds/{guild_id}` »).
- Sous `/channels/{channel_id}`, les sondes n'ont **observé** que ceci de l'ordre ; le reste est **extrapolé**
  (E1, E4, E7) :
  - `POST …/messages`, corps `{}` seulement : `10003` et `50001` avant `50006` (UR-011, 5 et 10.a) ;
  - `GET …/messages` : la query avant le salon (UR-011, 10.b) ;
  - `PUT …/reactions/{emoji_name}/@me` : l'ID de message mal formé avant le salon, `10003` et `10008` avant
    l'emoji (UR-014, 7 et 8) ;
  - `PATCH /channels/{channel_id}` : `10003` avant `50109` ; `10003` et `50001` avant le `50035` du corps
    (UR-004).
- Commandes de guilde (`/applications/{application_id}/guilds/{guild_id}/commands…`) et routes à
  jeton (callback, `/webhooks/{webhook_id}/{webhook_token}…`) : pas de portée ; la validation passe
  avant l'accès (E5, E6).
- Une ressource secondaire du chemin (message, rôle, membre, utilisateur banni) est cherchée par
  l'opération d'état, donc au rang 7 : un `PATCH` mal formé d'un message inconnu, dans un salon
  visible, répond `50035` (E3). La forme du segment `emoji_name` est jugée là aussi, **après** le message.
- Sur une route sans portée, le validateur juge aussi la forme des ID du chemin et de la query
  avant tout accès à l'état (E4, E7) ; sur une route à portée, c'est le pas 2 bis a du pipeline
  ([`rest-pipeline.md`](rest-pipeline.md), « Portée »).
- **Chemin avant query** (UR-160) : un ID du chemin mal formé est rendu sans les erreurs de query, qui n'est lue
  que pour un chemin valide, avec ou sans portée (chaque validateur sans portée rend son `50035` après les ID,
  avant de lire la query). Observé sur `GET …/reactions/{emoji_name}` ; extrapolé aux autres routes.

## Les deux phases

| | Phase 1 | Phase 2 |
| --- | --- | --- |
| Où | validateur de la route, hors verrou, avant l'interception | opération d'état, sous le verrou |
| Lit | la requête et les faits immuables de la portée (`request.Scope`) | l'état |
| Rend | un `50035` qui réunit toutes ses erreurs de champ ; ou `50109`, `50006` | un seul refus (`StateFailure`), traduit par `DiscordError.FromStateFailure` |
| Exemples | types, longueurs, bornes et énumérations du schéma ; champ requis ; nom vide d'un salon de guilde ; `icon` d'un group DM | ressource secondaire (`10008`, `10007`, `10011`) ; forme du segment `emoji_name` (`10014`, après le message) ; `type` contre ce que le salon peut devenir ; `parent_id` ; bornes par type ; limites ; permissions |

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
| `TryReadJsonObject` | un objet JSON | corps absent, illisible, ou dont une chaîne n'est pas du texte Unicode (`RestJson`, [`rest-pipeline.md`](rest-pipeline.md), « Lire ») : 400 `50109` ; racine qui n'est pas un objet : `MODEL_TYPE_CONVERT` « Only dictionaries may be used in a ModelType » à la racine |
| `ReadRouteSnowflake`, `ValidateRouteSnowflake`, `ReadQuerySnowflake`, `TryReadSnowflake` | chiffres décimaux seuls, sur 64 bits ; dans un corps, chaîne ou nombre JSON | `NUMBER_TYPE_COERCE` « Value "abc" is not snowflake. » |
| `ReadOptionalInteger`, `ReadQueryInteger` | entier JSON ou chaîne numérique, signe permis ; absent et `null` = inchangé | `NUMBER_TYPE_COERCE` « Value "x" is not int. » ; `NUMBER_TYPE_MIN` « int value should be greater than or equal to 0. » ; `NUMBER_TYPE_MAX` « int value should be less than or equal to 21600. » |
| `ReadOptionalBoolean` (corps) | `true`, `false`, les nombres `1` et `0`, les chaînes `"true"` et `"false"` sans casse, `"1"` et `"0"` (même lecture que `ReadQueryBoolean`) ; absent et `null` = inchangé | `BOOLEAN_TYPE_CONVERT` « Must be either true or false. » |
| `ReadEnumeration` | champ d'énumération (`type`, `video_quality_mode`, `default_auto_archive_duration`, `default_sort_order`, `default_forum_layout`, `verification_level`, `default_message_notifications`, `explicit_content_filter`, `afk_timeout`) : une valeur de l'énumération, lue comme le dit « Lecture d'une énumération » ; absent et `null` = inchangé | chaîne qui n'est pas un entier : `NUMBER_TYPE_COERCE` « Value "x" is not int32. » ; tout le reste hors énumération : `ENUM_TYPE_COERCE` « Value "99" is not a valid enum value. » |
| `ReadQueryBoolean` | `true`, `false` sans casse, `1`, `0` | `BOOLEAN_TYPE_CONVERT` « Must be either true or false. » |
| `ReadOptionalString`, `ReadNullableString` | une chaîne (et `null` pour la seconde, qui distingue absent de `null`) | `BASE_TYPE_BAD_TYPE` « Value must be of type string. » |
| `MessageFormReaders.ReadContent` | le `content` d'un message : comme `ReadNullableString`, plus un nombre, converti en texte | `STRING_TYPE_CONVERT` pour un tableau (« Messages : règles observées sur Discord », « `content` ») |
| `CheckLength` | longueur en points de code dans les bornes | `BASE_TYPE_BAD_LENGTH` « Must be between 1 and 100 in length. » |
| `CheckMaxLength`, `CheckMaxCount` | longueur ou nombre d'éléments sous la borne | `BASE_TYPE_MAX_LENGTH` « Must be 2000 or fewer in length. » |
| `TryReadArray` | un tableau ; absent et `null` = rien | `BASE_TYPE_BAD_TYPE` « Value must be of type array. » |
| `TryReadObject` | un objet ; absent et `null` = rien | `MODEL_TYPE_CONVERT` au champ |
| `ReadSnowflakeArray` | tableau de Snowflakes, taille et unicité | `BASE_TYPE_BAD_LENGTH`, `BASE_TYPE_MAX_LENGTH`, `BASE_TYPE_ARRAY_UNIQUE` « Array values must be unique. » |
| `ReadFileTypes` | le `file_types` d'un téléversement (19) et d'une option `ATTACHMENT` (11) : absent et `null` = vide ; 10 au plus (au-delà, les éléments ne sont pas lus), chacun 1 à 16, `image`, `video`, `audio` (en minuscules) ou `.extension` (`FileTypeFilter.IsDeclarable`, la table des groupes de la soumission) ; chaque valeur valide est passée en minuscules (`FileTypeFilter.Normalize`, normalisation documentée), l'unicité est jugée après, quand chaque élément est valide ; ce sont les valeurs normalisées qui sont rendues (un modal accepté est recopié par `ComponentValidation.NormalizeModalComponents`) | à `file_types` : `BASE_TYPE_BAD_TYPE`, `BASE_TYPE_MAX_LENGTH`, `BASE_TYPE_ARRAY_UNIQUE` ; à `file_types.I` : `BASE_TYPE_BAD_TYPE`, `BASE_TYPE_BAD_LENGTH`, `FILE_TYPE_INVALID` « Value must be one of ('image', 'video', 'audio') or a dot-prefixed extension. » |
| `AddRequired` | — | `BASE_TYPE_REQUIRED` « This field is required » |
| `TryReadDateTime` | date-heure ISO 8601 | `DATE_TIME_TYPE_PARSE` « Could not parse {valeur}. Should be ISO8601. » (observé : UR-017, `before` des pins ; UR-019, `communication_disabled_until`) |
| `AddChoices` | — | `BASE_TYPE_CHOICES` « Value must be one of (…). » |
| `ReadEnumerationValue` | un **élément** d'une énumération (`channel_types.I`) : même lecture et mêmes erreurs que `ReadEnumeration`, mais sur un `JsonElement` et un chemin ; `null` n'est pas un `int32` (`NUMBER_TYPE_COERCE`) | idem `ReadEnumeration` |
| `AddEnumCoerce` | — | `ENUM_TYPE_COERCE` « Value "99" is not a valid enum value. » |
| `GuildValidators.ReadImage` | absent = inchangé, `null` = retiré, image en *data URI* | chaîne qui n'est pas une image : `IMAGE_INVALID` « Invalid image data » ; valeur qui n'est pas une chaîne : `BASE_TYPE_BAD_TYPE` |

Statut de ces messages :

| Message | Statut | Point |
| --- | --- | --- |
| `NUMBER_TYPE_MIN`, `NUMBER_TYPE_MAX`, `NUMBER_TYPE_COERCE` « … is not int. » | observé (`rate_limit_per_user`) | UR-004 |
| `BOOLEAN_TYPE_CONVERT` dans un corps ; `1` accepté comme `true`, `0` comme `false` ; `2`, `-1`, `1.0`, `1.5` refusés | observé (le 2026-12-03 pour `1` et `"x"`, le 2026-12-06 pour le reste, 3ᵉ exécution, 6.a à 6.h) | UR-004 |
| chaîne `"true"` acceptée comme `true` dans un corps | observé le 2026-12-06 (3ᵉ exécution, 6.i) | UR-004 |
| chaînes `"false"`, `"True"`, `"1"` acceptées, `"yes"` refusée dans un corps | observé le 2026-12-27 (4ᵉ exécution) | UR-004 |
| `"0"` et les autres casses acceptées ; objets et tableaux refusés dans un corps | extrapolation | UR-004 |
| `ENUM_TYPE_COERCE` d'une énumération | observé pour `type`, `video_quality_mode`, `default_auto_archive_duration`, `default_sort_order`, `default_forum_layout`, `default_tag_setting` (UR-010) et `verification_level` ; `default_message_notifications`, `explicit_content_filter`, `afk_timeout` : extrapolation (`afk_timeout` n'est pas un `$ref` de la spec) | UR-004 |
| `NUMBER_TYPE_COERCE` « … is not int32. » d'une énumération | observé pour `type` et `video_quality_mode` ; les autres champs : extrapolation | UR-004 |
| `BOOLEAN_TYPE_CONVERT` en query | observé sur trois routes ; extrapolé aux autres paramètres | UR-004 |
| `BASE_TYPE_BAD_LENGTH` « between 1 and 100 » | observé (nom d'un salon de guilde) | UR-004 |
| `IMAGE_INVALID`, `BASE_TYPE_BAD_TYPE` pour `icon` ; `BASE_TYPE_ARRAY_UNIQUE` | hypothèses | UR-022 ; [`errors.md`](../parity/errors.md) |
| `DATE_TIME_TYPE_PARSE` et son message | observé le 2026-12-06 (`before=yesterday`) et le 2026-12-10 (`communication_disabled_until`) ; la liste des écritures refusées, et la coupure comme conversion, restent des hypothèses | UR-017, UR-019, UR-074 |

## Coupure par une erreur de conversion

Règle générale de toutes les routes (UR-074, validée le 2026-12-06), portée par `FormErrors` et non par
les validateurs : un validateur ajoute **toutes** les erreurs qu'il trouve, `FormErrors.Root` (l'arbre
`errors` du `50035`) en omet certaines.

- `FormErrors.IsConversion(code)` classe chaque erreur par son code. Conversions : les codes en
  `*_TYPE_COERCE` (`NUMBER`, `BIGINT`, `ENUM`) et `*_TYPE_CONVERT` (`BOOLEAN`, `MODEL`, `STRING`), `BASE_TYPE_BAD_TYPE`
  et `DATE_TIME_TYPE_PARSE`. Tout le reste est une contrainte : `NUMBER_TYPE_MIN`/`MAX`, `BASE_TYPE_BAD_LENGTH`,
  `BASE_TYPE_MAX_LENGTH`, `BASE_TYPE_REQUIRED`, `BASE_TYPE_CHOICES`, `BASE_TYPE_ARRAY_UNIQUE`,
  `IMAGE_INVALID`, `CHANNEL_NAME_INVALID`, les codes de commandes…
- Dès que le collecteur (vues `Scope` comprises : un seul arbre) contient une conversion, **toutes** les
  contraintes en sont absentes, celles ajoutées avant comme après, à tout chemin. Toutes les conversions
  restent, dans l'ordre où elles ont été ajoutées. `IsEmpty` ne dépend pas de la coupure.
- `FormErrors.Flatten()` lit les mêmes erreurs à plat (chemin, code, message ; ordre d'ajout), avec **la même
  coupure** que `Root` : c'est ce que le seed cite quand il refuse des composants (`SeedComponents`, `state.md`,
  « Composants d'un message seedé »).
- Les refus qui ne passent pas par `FormErrors` (`50109`, `MODEL_TYPE_CONVERT` à la racine, un
  refus de phase 2) ne sont pas touchés.

| Cas | Réponse | Statut |
| --- | --- | --- |
| `{"name":"","rate_limit_per_user":"x"}` au `PATCH` d'un salon | `rate_limit_per_user` `NUMBER_TYPE_COERCE`, seul | observé le 2026-12-06 (UR-004, 3ᵉ exécution, 6.j) |
| `{"name":"","type":99}` | `type` `ENUM_TYPE_COERCE`, seul | observé le 2026-12-03 (UR-004, 2ᵉ exécution, 7.b) |
| deux conversions (`{"nsfw":"x","rate_limit_per_user":"x"}`) | les deux sont rendues | observé le 2026-12-27 (UR-004, 4ᵉ exécution) |
| `BOOLEAN_TYPE_CONVERT` coupe-t-il (`{"name":"","nsfw":"x"}`) | oui, comme les autres conversions | observé le 2026-12-27 |
| `POST /guilds/{guild_id}/channels` et `PATCH /guilds/{guild_id}` | même règle | observé le 2026-12-27 |
| toute autre route (`/users/@me`, `PATCH …/roles`, `PUT …/recipients/…`, `GET /users/@me/guilds`…) | même règle | extrapolation (UR-074) |
| `BASE_TYPE_CHOICES` du `type` d'un salon avec une contrainte (`{"name":"","type":1}`) | les deux, réunis | observé le 2026-12-27, au `PATCH` et à la création |

Conséquence pour les tests et les futurs validateurs : une requête qui veut **plusieurs** contraintes
n'envoie aucune conversion ; une requête qui mêle les deux attend la conversion seule. Un code d'erreur
nouveau qui est une conversion se termine par `_TYPE_COERCE` ou `_TYPE_CONVERT`, sinon il s'ajoute à
`IsConversion`.

## `BASE_TYPE_CHOICES` et `FormatChoices`

- **Format** : celui d'un tuple Python. Valeurs séparées par `, ` ; une seule valeur est suivie
  d'une virgule : `(0,)`, `(0, 5)`. Le message se termine par un point après la parenthèse.
  Observé pour une liste d'entiers à une valeur (UR-004) ; les listes à plusieurs valeurs en sont
  extrapolées.
- **Une seule aide écrit ces listes** : `FormValidation.FormatChoices`, en deux surcharges.
  Entiers : `(1, 2)`, `(0,)`. Chaînes : entre guillemets simples, `('a', 'b')`, `('a',)` (forme
  supposée, non observée). `AddChoices` ajoute l'erreur ; aucun validateur ne compose le message.
- **Appelants** : `ChannelValidators.ValidateTagSetting`, `GuildValidators`
  (`preferred_locale`), `CommandValidators`, `ReactionValidators`, `MessageValidators`,
  `MessageFormReaders`, `InteractionCallbackValidators`, `DiscordError.InvalidChannelType` et
  `DiscordError.InvalidInteractionCallbackType`.
- **Exceptions** : la liste des locales d'une commande (`CommandValidators`, dictionnaires de
  localisation) s'écrit sans guillemets. C'est une autre hypothèse de forme, laissée telle quelle. La
  création d'un salon d'annonces sans `NEWS` rend une liste **entre accolades**, observée
  (`FormValidation.AddChoiceSet` ; « Types selon les fonctionnalités de la guilde »).
- Les listes à une valeur des types de callback (`(1,)` pour un ping, `(8,)` pour une
  autocomplétion) et du type d'une option dans un groupe de sous-commandes (`(1,)`) sont des
  hypothèses : aucune de ces routes n'est observée.

## Composants des messages

**Un seul lecteur** pour toute route qui envoie ou édite un message : `ComponentValidation.ReadMessageComponents`
(`Rest/ComponentValidation.cs`), appelé par `MessageValidators.ValidateCreate`/`ValidateEdit` (`POST`/`PATCH
…/messages`), `InteractionCallbackValidators.ReadMessage` (callbacks 4, 5 et 7, erreurs sous `data.components`) et
`WebhookValidators.ReadMessage` (followup `POST /webhooks/{webhook_id}/{webhook_token}`, `PATCH …/messages/@original`
et `…/{message_id}`), et, hors REST, par `SeedComponents.Read` (composants d'un message seedé, mode de
création : `ModeOf(flags, creating: true)`, jamais `null`). C'est de la phase 1 : aucune lecture d'état, un refus est un `50035` qui s'ajoute aux autres
erreurs de champ du corps ; rien n'est créé ni édité. Le lecteur rend les composants **normalisés**
(`MessageComponents.Normalize`, `state.md`) ou `null` quand `components` est absent, `null` ou refusé.
Ce que le drapeau **stocké** du message décide est jugé par l'état (phase 2, « Mode »).

À la création, les composants comptent pour le contrôle `50006` (un message qui n'a que des composants n'est pas
vide) et sont toujours transmis (`[]` quand absents) ; à l'édition, absent = inchangés, `[]` ou `null` = vidés
(hypothèse, comme `embeds`), et l'emptiness se juge dans l'état avec les composants du message (`EditMessage`).

### Mode : quel premier niveau

`ComponentValidation.ModeOf(flags, creating)` rend un `ComponentMode?` d'après le `flags` **du corps** (callback :
`data.flags`) :

| Mode | Quand | Premier niveau |
| --- | --- | --- |
| `V2` | `flags` porte `IS_COMPONENTS_V2` (`1 << 15`) | types 1, 9, 10, 12, 13, 14, 17 (la liste de la spec) ; 40 composants **au total**, enfants compris |
| `Legacy` | création (`POST …/messages`, callbacks 4 et 5, followup) sans le drapeau | rangées (type 1) seulement, **5 au plus** |
| `null` | édition (`PATCH …/messages`, callback 7, `PATCH` d'un message de webhook) sans le drapeau | le drapeau **stocké** décide : la phase 1 lit la structure de chaque composant de premier niveau dont le type est dans la liste V2, **ne juge ni la taille ni le type** du premier niveau (un type que la liste V2 ne nomme pas n'est pas lu) ; l'état juge le premier niveau |

**Phase 2 (M2-05D).** Discord ne permet pas de retirer `IS_COMPONENTS_V2` (`components/reference.mdx`, « Once a message
has been sent with this flag, it can't be removed ») : un message en V2 le reste, et une édition peut le **poser**
(`message.mdx`, Edit Message). Le drapeau est stocké (`state.md`, « Drapeaux d'une édition ») ; l'opération d'état
d'une édition juge les composants envoyés avec les drapeaux **après** l'édition par
`MessageComponents.CheckTopLevel`, avant l'emptiness (`50006`) et avant toute écriture :

| Drapeau du message après l'édition | Refus |
| --- | --- |
| absent (classique) | plus de 5 composants au premier niveau ; un composant qui n'est pas une rangée (type ≠ 1) : `UNION_TYPE_CHOICES` avec la liste `(1,)` |
| `IS_COMPONENTS_V2` | plus de 40 composants en tout, nichés compris ; plus de 4000 caractères de texte en tout (`BASE_TYPE_MAX_LENGTH` à `components`, `ComponentsRefusal.TextLength`, « Total des textes d'un message V2 ») ; un composant de premier niveau dont le type n'est pas dans la liste V2 (un bouton, un type inconnu) : `UNION_TYPE_CHOICES` avec `(1, 9, 10, 12, 13, 14, 17)` ; un `content` non vide, des `embeds`, des stickers que le message garde après l'édition, ou le `poll` qu'elle ajoute à une réponse différée : `MESSAGE_CANNOT_USE_LEGACY_FIELDS_WITH_COMPONENTS_V2` au champ (« Champs hérités », plus bas) |

La liste que nomme le message d'erreur est donc celle du mode **réel** du message (`ComponentsRefusal.IsV2`), que la phase 1 ne
connaît pas ; les listes de types (`MessageComponents.LegacyTopLevel`, `V2TopLevel`) vivent dans `State/` et sont lues par
`ComponentValidation`. Le contrôle des champs hérités s'ajoute au même appel (`MessageComponents.CheckEdited`) : ce que le message
**a après** l'édition (contenu, nombre d'embeds) est lu dans l'état, jamais dans la requête seule.

Les routes concernées : `PATCH …/messages/{message_id}` (`EditMessage`, `StateFailureKind.InvalidMessageComponents`,
`DiscordError.FromStateFailure`), le callback 7 (`InteractionCallbackRefusal.InvalidComponents`, `UpdateSourceMessage`),
`PATCH …/messages/@original` ou `{message_id}` d'un jeton et le premier followup qui complète un callback 5
(`InteractionWebhookRefusal.InvalidComponents`). Les erreurs sont
**les mêmes** que celles de la phase 1 pour le mode que le message a en fait, par une seule fonction
(`ComponentValidation.AddTopLevelRefusal`, `DiscordError.InvalidMessageComponents`) : `components` `BASE_TYPE_MAX_LENGTH`
« Must be 5 or fewer in length. » (ou 40), `components.N.type` `UNION_TYPE_CHOICES` « Value of field "type" must be one of
(1,). » pour **chaque** composant de premier niveau qui n'est pas une rangée ; sous `data` pour le callback. Le refus d'un
callback 7 ne commit rien, est gardé avec l'interaction (`RejectedCallbacks`) et laisse l'interaction répondable. Quand la
requête envoie `IS_COMPONENTS_V2` elle-même (mode `V2` en phase 1) ou crée le message, le premier niveau est déjà jugé en phase 1 ; la
phase 2 ne rejuge que ce que la phase 1 ne pouvait pas savoir. Les bornes (`MaxActionRows`, `MaxComponents`) vivent dans
`MessageComponents` (`State/`) pour ne pas être comptées deux fois.

### Règles

Chemin d'une erreur : `components.N` pour le premier niveau, puis `.components.M` (rangée, conteneur, section),
`.accessory`, `.options.K`, `.emoji`, suivi du champ. Un composant qui n'est pas un objet : `MODEL_TYPE_CONVERT` au
chemin.

| Où | Règle | Refus |
| --- | --- | --- |
| `components` | tableau (`TryReadArray`) ; plus de 40 éléments | `BASE_TYPE_BAD_TYPE` ; `BASE_TYPE_MAX_LENGTH` « Must be 40 or fewer in length. », **seul** (la structure n'est alors pas lue) |
| `components`, `Legacy` | plus de 5 éléments | `BASE_TYPE_MAX_LENGTH` « Must be 5 or fewer in length. » (la structure est lue quand même) |
| `components`, `V2` | plus de 40 composants au total | `BASE_TYPE_MAX_LENGTH` « Must be 40 or fewer in length. » à `components` |
| chaque composant | `type` absent ou `null` ; pas un entier ; hors des types permis à cette position | `BASE_TYPE_REQUIRED` ; `NUMBER_TYPE_COERCE` ; `UNION_TYPE_CHOICES` « Value of field "type" must be one of (1,). » à `….type` (la liste est celle de la position) |
| tout composant lu | `id` : entier ≥ 0 | `NUMBER_TYPE_COERCE`, `NUMBER_TYPE_MIN` |
| rangée (1) | `components` requis, 1 à 5 éléments ; enfants permis : 2, 3, 5, 6, 7, 8 ; largeur : un bouton vaut 1, un menu 5, total 5 au plus | `BASE_TYPE_REQUIRED` ; `BASE_TYPE_BAD_LENGTH` « Must be between 1 and 5 in length. » ; `UNION_TYPE_CHOICES` (rangée, texte et champ de modal dans une rangée) ; `COMPONENT_LAYOUT_WIDTH_EXCEEDED` « The specified component exceeds the maximum width » à `components.N.components.M` sur le premier enfant qui dépasse |
| bouton (2) | `style` requis, 1 à 6 (`ReadEnumeration`) ; `custom_id` 1-100 ; `label` ≤ 80 ; `url` ≤ 512 ; `sku_id` snowflake ; `disabled` booléen ; `emoji` objet (« Emoji d'un composant », plus bas : `name` ≤ 32, requis seulement sans `id` ; `id` snowflake) | `BASE_TYPE_REQUIRED` ; `NUMBER_TYPE_COERCE`/`ENUM_TYPE_COERCE` ; `BASE_TYPE_BAD_LENGTH` (`custom_id`) ; `BASE_TYPE_MAX_LENGTH` (`label`, `url`, `emoji.name`) ; `BOOLEAN_TYPE_CONVERT` |
| bouton, par style | 1 à 4 : `custom_id` requis, `url` et `sku_id` interdits ; 5 (lien) : `url` requis, `custom_id` et `sku_id` interdits ; 6 (premium) : `sku_id` requis, `custom_id`, `label`, `url` et `emoji` interdits | `BASE_TYPE_REQUIRED` au champ ; `BUTTON_COMPONENT_FIELD_NOT_ALLOWED` « This field is not allowed for this style of button » au champ |
| `url` | absolue **avec schéma écrit** (`/path` n'est pas une URL, quelle que soit la plateforme), schéma `http`, `https` ou `discord` | `URL_TYPE_INVALID_URL` « Not a well formed URL. » ; `BUTTON_COMPONENT_INVALID_URL` « Scheme "ftp" is not supported. Scheme must be one of ('http', 'https', 'discord'). » |
| menus (3, 5, 6, 7, 8) | `custom_id` requis 1-100 ; `placeholder` ≤ 150 ; `min_values` 0-25 ; `max_values` 1-25 ; `min_values` ≤ `max_values`, chaque borne valant 1 quand elle est absente ou `null` (une borne refusée n'est pas rejugée ; `{"min_values":3}` seul est donc refusé) ; `disabled`, `required` booléens | `BASE_TYPE_REQUIRED` ; `BASE_TYPE_BAD_LENGTH` ; `BASE_TYPE_MAX_LENGTH` ; `NUMBER_TYPE_MIN`/`NUMBER_TYPE_MAX` ; `SELECT_COMPONENT_MIN_VALUES_EXCEEDS_MAX_VALUES` « min_values cannot be greater than max_values » à `min_values` |
| menu de chaînes (3) | `options` requis, 1 à 25 ; option : objet, `label` et `value` requis 1-100, `description` ≤ 100, `default` booléen, `emoji` ; `max_values` ≤ nombre d'options ; `value` unique ; nombre d'options `default: true` ≤ `max_values` (1 si absent ou `null` ; non jugé si `max_values` est refusé) | `BASE_TYPE_REQUIRED` ; `BASE_TYPE_BAD_LENGTH` ; `MODEL_TYPE_CONVERT` à `options.K` ; `BASE_TYPE_MAX_LENGTH` ; `SELECT_COMPONENT_MAX_VALUES_EXCEEDS_OPTIONS` « max_values cannot be greater than the number of options » à `max_values` ; `SELECT_COMPONENT_OPTION_VALUE_DUPLICATED` « Select option values must be unique » à `options.K.value` du **second** ; `SELECT_COMPONENT_DEFAULT_VALUES_OUT_OF_RANGE` « Number of default options cannot be greater than max_values » à `options` |
| menus d'entités (5 à 8) | `default_values` tableau d'au plus 25 ; leur nombre dans `[min_values, max_values]` (1 et 1 par défaut ; non jugé s'il est vide ou si une borne est refusée) | `BASE_TYPE_BAD_TYPE` ; `BASE_TYPE_MAX_LENGTH` ; `SELECT_COMPONENT_DEFAULT_VALUES_OUT_OF_RANGE` « Number of default values must be in the range defined by min_values and max_values » à `default_values` |
| `default_values.K` (5 à 8), dans un message comme dans un modal | objet ; `id` requis, Snowflake (chaîne ou nombre) ; `type` requis : 5 `user`, 6 `role`, 7 `user` ou `role`, 8 `channel` ; non lus quand le tableau dépasse 25 ; l'existence de l'entité n'est pas contrôlée | `MODEL_TYPE_CONVERT` ; `BASE_TYPE_REQUIRED` ; `NUMBER_TYPE_COERCE` ; `BASE_TYPE_BAD_TYPE` ; `BASE_TYPE_CHOICES` « Value must be one of ('user',). » |
| menu de salons (8) | `channel_types` : tableau (`TryReadArray`) de types de l'énumération `ChannelTypes` (`FormValidation.ChannelTypeEnumeration` : 0-6, 10-17, 20 et 21, **l'énumération observée pour le `type` d'un salon**, 6, 17, 20 et 21 compris, UR-004 3ᵉ et 4ᵉ exécutions ; le même `$ref`, donc la même liste, extrapolation), lus comme un `int32` d'un `$ref` d'énumération (`ReadEnumerationValue` : `"2"` accepté, rendu `2`), sans doublon (`uniqueItems`, jugé quand chaque valeur est valide) | `BASE_TYPE_BAD_TYPE` à `channel_types` ; `NUMBER_TYPE_COERCE` « Value "x" is not int32. » puis `ENUM_TYPE_COERCE` « Value "99" is not a valid enum value. » à `channel_types.I` ; `BASE_TYPE_ARRAY_UNIQUE` « Array values must be unique. » à `channel_types` |
| message | `custom_id` unique dans tout le message (tous niveaux, un `custom_id` par composant interactif) ; `id` non nul unique dans tout le message (`0` = « aucun », Discord le génère) | `COMPONENT_CUSTOM_ID_DUPLICATED` « Component custom id cannot be duplicated » au **second** composant ; `COMPONENT_ID_DUPLICATED` « Component id cannot be duplicated » à `id` du **second** |
| section (9) | `components` 1 à 3 textes (type 10) ; `accessory` requis : bouton (2) ou miniature (11) | `BASE_TYPE_BAD_LENGTH` ; `UNION_TYPE_CHOICES` ; `BASE_TYPE_REQUIRED` |
| texte (10) | `content` requis, 1 à 4000 ; le total des `content` de **tous** les textes du message, imbriqués compris, en points de code, ≤ 4000 (message V2 seulement, voir « Total des textes ») | `BASE_TYPE_REQUIRED`, `BASE_TYPE_BAD_LENGTH` ; `BASE_TYPE_MAX_LENGTH` « Must be 4000 or fewer in length. » à `components` |
| miniature (11) | `media` requis (« média », plus bas) ; `description` 1 à 1024 ou `null` ; `spoiler` booléen ; `size` 0 à 4 (lu, jugé, non rendu) | `BASE_TYPE_REQUIRED` ; `BASE_TYPE_BAD_LENGTH` ; `BOOLEAN_TYPE_CONVERT` ; `ENUM_TYPE_COERCE` |
| galerie (12) | `items` requis, 1 à 10 ; élément : objet (`MODEL_TYPE_CONVERT` à `items.K`), `media` requis, `description` 1 à 1024 ou `null`, `spoiler` booléen | `BASE_TYPE_REQUIRED` ; `BASE_TYPE_BAD_LENGTH` ; comme la miniature |
| fichier (13) | `file` requis, URL `attachment://nom` seulement ; `spoiler` booléen ; `name` et `size` ignorés | `BASE_TYPE_REQUIRED` ; `FILE_COMPONENT_ATTACHMENT_REFERENCE_REQUIRED` « The file component only supports attachment://<filename> references » à `file.url` |
| séparateur (14) | `divider` booléen ; `spacing` 1 ou 2 | `BOOLEAN_TYPE_CONVERT` ; `ENUM_TYPE_COERCE` |
| conteneur (17) | `components` 1 à 40 ; enfants permis : 1, 9, 10, 12, 13, 14 (pas de conteneur dans un conteneur) ; `accent_color` 0 à 16777215 ; `spoiler` booléen | `BASE_TYPE_BAD_LENGTH` ; `UNION_TYPE_CHOICES` ; `NUMBER_TYPE_MIN`/`MAX` ; `BOOLEAN_TYPE_CONVERT` |
| média (`media`, `file`) | objet ; `url` requis, ≤ 2048, URL absolue **avec schéma écrit** (celle du bouton lien) | `MODEL_TYPE_CONVERT` ; `BASE_TYPE_REQUIRED` ; `BASE_TYPE_MAX_LENGTH` ; `URL_TYPE_INVALID_URL` « Not a well formed URL. » à `….media.url` |

### Emoji d'un composant

L'`emoji` d'un bouton ou d'une option de menu de chaînes (`ReadEmoji`, messages et modals) doit avoir un `id` ou un `name`.
`{"id":…}` seul est ce qu'écrit `EmojiProperties.Custom(id)` de NetCord : il est accepté, bien que la spec
(`ComponentEmojiForRequest`) exige `name` (UR-196). Sans `id` ni `name` (`{}`, `{"id":null}`) : `BASE_TYPE_REQUIRED` à
`….emoji.name`.

La réponse (`ComponentEmojiResponse`) exige un `name` et veut l'`id` en chaîne : `MessageComponents.Normalize` écrit les
Snowflakes en chaîne, puis l'état complète les messages **à l'écriture** (`MessageComponents.CompleteEmojis`, voir
[`state.md`](state.md), « Emojis et Snowflakes des composants ») avec le nom (s'il n'a pas été envoyé) et
`animated` de l'emoji qu'il connaît, et avec un nom vide pour un `id` inconnu (hypothèse, UR-196). L'`animated` de la
requête n'est ni jugé ni repris. Un `id` inconnu n'est pas refusé, qu'un `name` l'accompagne ou non. Les composants d'un
modal ne sont pas complétés : `InteractionModal.Components` les rend tels que le bot les a envoyés, extensions de
`file_types` en minuscules exceptées.

### Total des textes d'un message V2

« The character count of all text display components in a message […] may total up to 4000 characters »
(`components/reference.mdx`, « Text Display » ; la spec ne borne que chaque texte). **Un seul décompte**,
`MessageComponents.TextLengthOf` (`State/MessageComponents.cs`) : somme des `content` de tous les textes (type 10) du tableau, dans un
conteneur ou une section compris, en points de code (`EnumerateRunes`, comme `CheckLength`) ; les textes d'un message qui n'est pas V2
ne comptent pas (un texte y est déjà refusé au premier niveau). Deux étages, comme pour les 40 composants :

| Requête | Qui juge | Erreur |
| --- | --- | --- |
| pose `IS_COMPONENTS_V2` (création, édition avec `flags`) | phase 1, après la lecture des composants (`ReadMessageComponents`, mode `V2`) ; **sautée** si un texte est déjà refusé pour sa propre longueur (`Walk.TextRefused` : on ne compte pas deux fois un texte de plus de 4000) | `BASE_TYPE_MAX_LENGTH` « Must be 4000 or fewer in length. » à `components` (`data.components` pour un callback) |
| édition **sans** `flags` (`PATCH …/messages/{id}`, callback 7, `@original`, `{message_id}`) | l'état, avec le drapeau stocké : `MessageComponents.CheckTopLevel` met le total dans `ComponentsRefusal.TextLength` quand le message est V2 après l'édition et que le total dépasse 4000 ; `ComponentValidation.AddTopLevelRefusal` écrit la même erreur | idem |

**Hypothèses** (aucune source ne donne le code ni le chemin ; UR-098) : `BASE_TYPE_MAX_LENGTH` à `components`, calqué sur la borne des 40
composants (la même racine, la même phrase) ; que l'erreur d'un total de `components` soit rendue en plus d'une autre erreur de champ du même
corps. Le total d'un modal (« in a message or modal ») suit le même décompte et la même erreur (« Composants d'un modal »).

### Champs hérités d'un message V2

« When the flag `IS_COMPONENTS_V2` is set, the message can only contain `components`. Providing `content`, `embeds`,
`sticker_ids`, `poll` […] will fail with a 400 » (`message.mdx`, Create Message ; `webhook.mdx`, `receiving-and-responding.mdx`
pour les followups et les réponses). Create Message ajoute `shared_client_theme` à la liste (`message.mdx`, `** When the flag … or
shared_client_theme will fail with a 400`) ; la spec ne porte ce champ que dans `MessageCreateRequest` (`POST …/messages`) : il n'existe
ni dans `MessageEditRequestPartial` ni dans les corps de callback et de webhook, qui n'ont donc pas ce contrôle.

Une erreur `MESSAGE_CANNOT_USE_LEGACY_FIELDS_WITH_COMPONENTS_V2` « The field "content" cannot be used in a message with the
IS_COMPONENTS_V2 flag. » (le nom du champ change) s'ajoute à **chaque** champ fautif, dans le `50035` des autres erreurs de champ :

| Route | Où | Champs jugés |
| --- | --- | --- |
| `POST …/messages`, callbacks 4 et 5 (sous `data`), followup | phase 1 (`ComponentValidation.CheckLegacyFields`, mode `V2` du `flags` du corps) | `content` non vide, `embeds` non vide, `sticker_ids` non vide (route de salon), `poll` objet, `shared_client_theme` objet (route de salon seulement) |
| `PATCH …/messages/{id}`, callback 7, `PATCH …/@original` et `…/{message_id}` d'un jeton, premier followup qui complète un callback 5 | phase 2 (`MessageComponents.CheckEdited`) avec le message **après** l'édition | `content` non vide, `embeds` non vide, stickers du message (erreur à `sticker_ids`, `data.sticker_ids` pour le callback), `poll` ajouté à une réponse différée |
| `PATCH …/messages/{id}` | phase 1 | `sticker_ids` non vide (une édition n'en ajoute aucun) quand le corps pose le drapeau |
| `PATCH …/@original` et `…/{message_id}` d'un jeton | phase 1 | `poll` objet, quand le corps pose le drapeau |

Rang à l'édition d'un message de salon : le `50035` de phase 1 passe avant tout refus d'état. Un corps qui pose le drapeau avec un
`sticker_ids` non vide est donc refusé à `sticker_ids`, que la liste soit celle du message ou non, avant `50005` et `50080`. Puis l'état
juge `50005`, `50080` (« Messages : stickers »), les pièces à conserver et enfin ces champs hérités sur le message après l'édition. Un
`sticker_ids` non vide sans drapeau sur un message déjà V2 (qui n'a jamais de sticker) rend donc `50080`.

Un `content` `null` ou `""`, des `embeds` `[]`, un `poll` `null`, un `shared_client_theme` `null` et des `sticker_ids` `[]` (ou `null`, à
l'édition) sont vides : l'édition qui pose le drapeau et les remet à zéro est acceptée. Le callback 7 et les éditions par jeton n'ont pas de
`sticker_ids` : un message à stickers n'y devient jamais V2. Un message à sondage ne peut jamais devenir V2 : toute modification rend
`520003` (« Sondages »). Les pièces jointes ne sont **pas** refusées (un composant fichier les expose ; `webhook.mdx` dit « `files[n]` ») :
divergence de la doc, à confirmer.
Le callback 5 « ne garde que `EPHEMERAL` » : ses champs hérités sont tout de même jugés (hypothèse, comme ses composants).

Les erreurs de conversion coupent les contraintes comme partout (UR-074, `FormErrors`) : un `custom_id` qui n'est
pas une chaîne, avec un `label` trop long ailleurs dans le même corps, ne rend que le `BASE_TYPE_BAD_TYPE`.

Hors du contrôle : les composants du type 24 (Collapsible) et le menu de débordement (accessoire de section), que la spec épinglée
nomme, mais que les listes du fake n'admettent pas (absents de NetCord, PAR-INT-03) ; la
**structure** de `shared_client_theme` (couleurs, angle, mélange, thème de base : le champ n'est lu que pour sa présence avec V2, ailleurs il
est accepté et ignoré, et il ne compte pas pour la règle « message vide » `50006`, bien que `message.mdx` le compte parmi les parties
suffisantes).

### Hypothèses de la structure des composants

Les sources officielles donnent les bornes (spec : `maxLength`, `minItems`, `maxItems`, `oneOf`) et les règles par style
de bouton (`components/reference.mdx`) ; elles ne donnent ni le code de champ des refus de structure, ni leur
chemin, ni leur ordre. Le fake implémente ce qui suit, à confirmer par le test manuel du point utilisateur M2-05B
(UR à attribuer par l'orchestrateur ; tout est `à confirmer`, rien n'est observé).

| Sujet | Réponse du fake |
| --- | --- |
| type hors de la liste d'une position | `UNION_TYPE_CHOICES` à `….type` ; message « Value of field "type" must be one of (…). » |
| largeur d'une rangée | `COMPONENT_LAYOUT_WIDTH_EXCEEDED` sur l'enfant qui fait dépasser, non sur la rangée |
| `custom_id` dupliqué | `COMPONENT_CUSTOM_ID_DUPLICATED` sur le second `custom_id` |
| champ interdit selon le style | `BUTTON_COMPONENT_FIELD_NOT_ALLOWED` au champ ; champ requis absent : `BASE_TYPE_REQUIRED` |
| schéma d'un lien | `http`, `https`, `discord` ; `BUTTON_COMPONENT_INVALID_URL` |
| `min_values` > `max_values` | `SELECT_COMPONENT_MIN_VALUES_EXCEEDS_MAX_VALUES` à `min_values` ; de même quand `max_values` est absent ou `null` et que `min_values` dépasse 1, son défaut documenté (`components/reference.mdx` ; que Discord refuse la paire est supposé, UR-098). NetCord n'écrit aucune des deux bornes si le bot ne la pose pas |
| éléments de `default_values` | règles de la référence (« default value objects ») ; codes supposés (UR-098) |
| plus de 5 rangées héritées | `BASE_TYPE_MAX_LENGTH` « Must be 5 or fewer in length. » à `components` |
| plus de 40 composants V2 en tout | `BASE_TYPE_MAX_LENGTH` « Must be 40 or fewer in length. » à `components` |
| édition sans `flags` | phase 1 : le premier niveau n'est pas jugé (mode `null`) ; phase 2 : jugé par l'état avec le drapeau stocké, mêmes codes que la phase 1 (hypothèse : Discord rend les mêmes erreurs de champ quelle que soit l'étape qui les décide) |
| `IS_COMPONENTS_V2` posé par une édition | accepté (documenté), non retirable |
| `content`, `embeds`, `sticker_ids` ou `poll` à côté de `IS_COMPONENTS_V2` | `400` `50035` (documenté), au **champ** : `MESSAGE_CANNOT_USE_LEGACY_FIELDS_WITH_COMPONENTS_V2`, « The field "content" cannot be used in a message with the IS_COMPONENTS_V2 flag. ». **Le code, le chemin et le message sont des hypothèses** (le code a été vu cité par des tiers, jamais observé ; UR-098 pour les codes des refus de structure, point utilisateur de M2-06) |
| `PATCH {"flags":32768}` seul sur un message qui a encore `content`, `embeds` ou des stickers | refusé par l'état (un message à sondage rend `520003`), mêmes erreurs, un champ par erreur ; le message n'est pas modifié (`edited_timestamp` inchangé) ; le même contrôle vaut pour une édition qui ne pose pas le drapeau d'un message déjà V2 qui envoie un `content` |
| `PATCH {"flags":32768}` seul par le bot sur le message **d'un autre auteur** | **refusé `50005`** (`CannotEditOtherAuthor`) : poser le drapeau est une édition de l'auteur (la règle de contenu non vidé s'y applique de toute façon) ; `SUPPRESS_EMBEDS` reste le seul drapeau qu'un autre change ; hypothèse (`MANAGE_MESSAGES` n'est pas calculé), point utilisateur de M2-06 |
| composant fichier : `attachment://nom` qui ne désigne aucune pièce du message | accepté ; l'URL reste telle qu'envoyée, `name` et `size` du composant restent `null` (hypothèse, comme les embeds, UR-107) ; une URL qui n'est pas `attachment://` : `FILE_COMPONENT_ATTACHMENT_REFERENCE_REQUIRED` (hypothèse, UR-098) |
| `id` de composant dupliqué | `COMPONENT_ID_DUPLICATED` à `id` du second (hypothèse, UR-098) |
| `max_values` > nombre d'options ; `value` d'option dupliquée ; `default_values` hors de `[min_values, max_values]` | `SELECT_COMPONENT_MAX_VALUES_EXCEEDS_OPTIONS` ; `SELECT_COMPONENT_OPTION_VALUE_DUPLICATED` ; `SELECT_COMPONENT_DEFAULT_VALUES_OUT_OF_RANGE` (règles documentées, codes hypothétiques, UR-098) |
| options `default: true` d'un menu de chaînes plus nombreuses que `max_values` (1 par défaut) | `SELECT_COMPONENT_DEFAULT_VALUES_OUT_OF_RANGE` (réutilisé pour les options, comme pour les `default_values` des menus d'entités) à `options` (chemin de l'ensemble des options, non d'une option) ; message « Number of default options cannot be greater than max_values ». La règle n'est que déduite de `max_values` (les docs ne disent pas que le client refuse des options par défaut en trop) : code, chemin et message sont des hypothèses (UR-098) ; seul le plafond est jugé (pas de plancher par `min_values`) |
| `channel_types` d'un menu de salons | tableau de l'énumération `ChannelTypes` (6, 17, 20 et 21 acceptés comme pour le `type` d'un salon, observé ; la liste est extrapolée au menu, même `$ref`), sans doublon ; valeur hors énumération (`7`, `99`) : `ENUM_TYPE_COERCE` (extrapolé de l'observé pour `type` d'un salon, UR-004), doublon : `BASE_TYPE_ARRAY_UNIQUE` (déduit de `uniqueItems`, comme les options de commande, hypothèse) ; **diffère** des options de commande, qui gardent la liste de 13 valeurs (sans 6, 17, 20 ni 21) et rendent `BASE_TYPE_CHOICES` pour un type inconnu (`FormValidation.CommandChannelTypes`, hypothèse plus ancienne, `Commands`, non alignée tant qu'aucune observation ne la tranche) |
| total des textes d'un message V2 | voir « Total des textes d'un message V2 » (code et chemin : hypothèses, UR-098) |
| `shared_client_theme` avec `IS_COMPONENTS_V2` (`POST …/messages`) | `MESSAGE_CANNOT_USE_LEGACY_FIELDS_WITH_COMPONENTS_V2` au champ, comme `content` (règle documentée par `message.mdx`, code hypothétique) |
| composants d'un callback 5 | jugés (`50035` sous `data.components…`) bien que `DEFERRED_CHANNEL_MESSAGE_WITH_SOURCE` les ignore ensuite ; Discord les ignore peut-être sans les juger |
| composants refusés dans un callback | `50035` sous `data.components…` ; l'interaction reste sans réponse et accepte la suivante (le refus d'une interaction connue est gardé comme les autres, voir `interactions.md`) |
| emoji d'un composant désigné par son seul `id`, messages et modals | accepté malgré le `required: ["name"]` de la spec (NetCord l'écrit ainsi) ; rendu avec le nom et `animated` (écrit seulement s'il est vrai) de l'emoji connu, lus à l'écriture et non réécrits par un renommage ; `id` inconnu : accepté, `name` `""`. Un `name` envoyé avec l'`id` est gardé même s'il diffère du vrai nom (UR-196, étape 7). **Hypothèses** (UR-196) : Discord refuse peut-être un `id` inconnu, ou rend le vrai nom |

## Composants d'un modal

`ComponentValidation.ReadModalComponents(root, name, errors)` (`Rest/ComponentValidation.Modals.cs`) juge la structure des
composants d'un modal avec le même parcours que les messages (`Walk` en mode modal). Le callback 9 l'appelle, par la
route comme par l'entrée inline (`InteractionCallbackValidators.ReadModal` ; [`interactions.md`](interactions.md),
« Composants d'un modal »).

Contrat : `root` est l'objet `data`, `errors` est déjà `errors.Scope("data")`. Le lecteur rend le tableau **tel qu'envoyé**
(ni normalisé ni cloné), et `null` (erreur ajoutée) s'il est absent, `null`, d'un autre type ou de taille hors bornes. Un
tableau rendu n'est pas forcément valide : l'appelant teste `IsEmpty` de sa vue. `custom_id` et `title` du modal ne sont pas
lus ici.

Un champ inconnu est ignoré (dont le `ComponentType` des menus d'entités de NetCord), un champ facultatif peut être omis ou
`null`, un entier et un `type` peuvent être écrits en chaîne (UR-098). Chemins sous `data` : `components`,
`components.N.label`, `components.N.component.…`, `components.N.components.M.…` (rangée).

| Où | Règle | Refus |
| --- | --- | --- |
| `components` | requis, 1 à 40 (la spec ; les docs disent 1 à 5, UR-041) | `BASE_TYPE_REQUIRED` ; `BASE_TYPE_BAD_TYPE` ; `BASE_TYPE_BAD_LENGTH` « Must be between 1 and 40 in length. » |
| premier niveau | types 1, 10, 18 | `UNION_TYPE_CHOICES` avec `(1, 10, 18)` |
| `component` d'un label | types 3, 4, 5, 6, 7, 8, 19, 21, 22, 23 (pas 28, absent de NetCord) | `UNION_TYPE_CHOICES` avec cette liste |
| enfant d'une rangée | type 4 | `UNION_TYPE_CHOICES` avec `(4,)` |
| tout composant lu | `id` entier ≥ 0, unique sauf `0` | `NUMBER_TYPE_MIN` ; `COMPONENT_ID_DUPLICATED` |
| types 3 à 8, 19, 21 à 23 | `custom_id` requis, 1 à 100, unique dans le modal | `BASE_TYPE_REQUIRED` ; `BASE_TYPE_BAD_LENGTH` ; `COMPONENT_CUSTOM_ID_DUPLICATED` |
| texte (10) | `content` requis, 1 à 4000 ; total des `content` ≤ 4000, un texte mal placé compris, comme dans un message V2 (non compté quand un texte est déjà refusé pour sa longueur, `content` vide compris) | `BASE_TYPE_REQUIRED` ; `BASE_TYPE_BAD_LENGTH` ; `BASE_TYPE_MAX_LENGTH` à `components` |
| label (18) | `label` requis, 1 à 45 ; `description` `null` ou 1 à 100 ; `component` requis | `BASE_TYPE_REQUIRED` ; `BASE_TYPE_BAD_LENGTH` ; `MODEL_TYPE_CONVERT` à `component` |
| rangée (1) | `components` requis, 1 à 5 champs de texte, sans règle de largeur | `BASE_TYPE_REQUIRED` ; `BASE_TYPE_BAD_LENGTH` « Must be between 1 and 5 in length. » |
| champ de texte (4) | `style` requis, 1 ou 2 ; `value` ≤ 4000 ; `placeholder` ≤ 100 ; `min_length` 0 à 4000 ; `max_length` 1 à 4000 ; `required` booléen | `BASE_TYPE_REQUIRED` ; `ENUM_TYPE_COERCE` ; `BASE_TYPE_MAX_LENGTH` ; `NUMBER_TYPE_MIN`/`MAX` ; `BOOLEAN_TYPE_CONVERT` |
| champ de texte, `label` | dans une rangée : `null` ou 1 à 45 ; dans un label : `null` seulement | `BASE_TYPE_BAD_LENGTH` ; `TEXT_INPUT_COMPONENT_LABEL_NOT_ALLOWED` « This field is not allowed for a text input inside a label » |
| menus (3, 5 à 8) | les règles d'un message (`placeholder`, `min_values` 0 à 25, `max_values` 1 à 25 et leurs défauts, options du type 3, `channel_types`, `default_values` et leurs éléments) ; `disabled` vrai interdit | `SELECT_COMPONENT_DISABLED_NOT_ALLOWED` « A component in a modal cannot be disabled » ; sinon les codes des messages |
| menus, 19, 22 | `min_values` ≥ 1 si `required` est absent, `null` ou vrai (un `required` illisible n'a que son erreur) | `NUMBER_TYPE_MIN` « int value should be greater than or equal to 1. » à `min_values` |
| téléversement (19) | `min_values` 0 à 10, `max_values` 1 à 10, `required` booléen | `NUMBER_TYPE_MIN`/`MAX` ; `BOOLEAN_TYPE_CONVERT` |
| `file_types` (19) | `FormValidation.ReadFileTypes`, partagé avec l'option `ATTACHMENT` d'une commande (« Lecteurs communs ») | celles du lecteur |
| groupe de boutons radio (21) | `options` requis, 2 à 10 ; `required` booléen | `BASE_TYPE_REQUIRED` ; `BASE_TYPE_BAD_LENGTH` |
| groupe de cases (22) | `options` requis, 1 à 10 ; `min_values` 0 à 10, `max_values` 1 à 10 ; `required` booléen | idem |
| option (21, 22) | `label` et `value` requis, 1 à 100 ; `description` ≤ 100 ; `default` booléen ; `value` unique ; pas d'`emoji` | les codes des options d'un menu de chaînes |
| case (23) | `default` booléen | `BOOLEAN_TYPE_CONVERT` |

Acceptés faute de source qui les refuse : `min_length` > `max_length` ; plusieurs `default` d'un groupe de boutons radio ;
`min_values` > `max_values` d'un téléversement ou d'un groupe de cases ; `max_values` ou nombre de `default` d'un groupe de
cases supérieur au nombre d'options.

### Hypothèses des composants d'un modal

Rien n'est observé ; tout est à confirmer contre Discord.

| Sujet | Réponse du fake | Statut |
| --- | --- | --- |
| bornes, champs requis, types par position | ceux du tableau | documentés (spec, `components/reference.mdx`) ; codes génériques du fake |
| type hors de sa position ; 28 refusé | `UNION_TYPE_CHOICES` | code hypothétique (UR-098) ; refus du 28 : choix du fake |
| `id` ou `custom_id` dupliqué | `COMPONENT_ID_DUPLICATED`, `COMPONENT_CUSTOM_ID_DUPLICATED` | unicité documentée, code hypothétique |
| total des textes > 4000 | `BASE_TYPE_MAX_LENGTH` à `components` | règle documentée, code et chemin hypothétiques (UR-098) |
| `label` d'un champ de texte dans un label | refusé, `TEXT_INPUT_COMPONENT_LABEL_NOT_ALLOWED` | hypothèse : le `change-log.mdx` (25/08/2025) dit « not allowed », la référence « deprecated » et la spec l'admet |
| `disabled` vrai d'un menu | `SELECT_COMPONENT_DISABLED_NOT_ALLOWED` | règle documentée, code et message hypothétiques |
| `min_values` 0 avec `required` | `NUMBER_TYPE_MIN` | règle documentée, code hypothétique |
| nombre de `default_values` hors bornes ; `type` d'une valeur | code des messages ; `BASE_TYPE_CHOICES` | règles documentées, codes hypothétiques |
| `file_types` : doublon à la casse près, valeur ni groupe ni extension | `BASE_TYPE_ARRAY_UNIQUE`, `FILE_TYPE_INVALID` ; les noms de groupe sont sensibles à la casse | règles documentées (`reference.mdx`, « File Type Filtering »), codes hypothétiques ; la casse des groupes est supposée |
| menus : `min_values` > `max_values`, `max_values` > options, `default` en excès | codes des messages | supposés |
| menus et groupes : `value` dupliquée | code des messages | supposé |
| les contradictions acceptées ci-dessus | acceptées | supposé |

## `PATCH /channels/{channel_id}`

Portée : `RouteScope.Channel(RoutePermissions.ManageChannels)`. Validateur : `ChannelValidators.ValidateChannelPatch`, qui choisit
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
2. **`type`**, par `ChannelValidators.ReadChannelType` (plus bas), premier champ lu ; ses erreurs
   rejoignent le collecteur comme celles des autres champs ;
3. tout le reste. Toutes les erreurs de champ sont réunies dans **un seul** `50035` par `FormErrors` ;
   s'il y a une erreur de conversion, seules les conversions sont rendues (« Coupure par une erreur de
   conversion »). Champs :

| Champ | Règle de phase 1 |
| --- | --- |
| `name` | chaîne nullable ; `CheckGuildChannelName` (plus bas) |
| `topic` | chaîne nullable ; au plus 1024 (`TopicMaxLength`), 4096 pour un forum ou un media (`ForumTopicMaxLength`) : `CheckMaxLength`, `BASE_TYPE_MAX_LENGTH` « Must be 1024 or fewer in length. » (observé sur un salon texte, UR-010 ; voix, annonces et 4096 : extrapolation) |
| `nsfw` | booléen |
| `rate_limit_per_user`, `default_thread_rate_limit_per_user` | entier de 0 à 21600 |
| `position` | entier ≥ 0 |
| `parent_id` | absent = inchangé, `null` = sortir de la catégorie, Snowflake = déplacer |
| `bitrate` | entier ≥ 8000 |
| `user_limit` | entier ≥ 0 |
| `rtc_region` | chaîne nullable |
| `video_quality_mode` | `ReadEnumeration` parmi `(1, 2)` : hors énumération, `ENUM_TYPE_COERCE` |
| `default_auto_archive_duration` | `ReadEnumeration` parmi `(60, 1440, 4320, 10080)` |
| `default_sort_order` | `ReadEnumeration` parmi `(0, 1)` ; `null` l'efface |
| `default_forum_layout` | `ReadEnumeration` parmi `(0, 1, 2)` |
| `default_tag_setting` | chaîne nullable parmi `match_some`, `match_all` ; autre valeur : `ENUM_TYPE_COERCE` (observé, UR-010) ; puis ignoré (le réglage n'est ni stocké ni rendu) |
| `flags` | entier ; l'état n'écrit que les bits d'un forum ou d'un media (« Forums et posts ») |
| `default_reaction_emoji` | objet avec **exactement un** de `emoji_id` et `emoji_name` (`ReadDefaultReactionEmoji`), `null` l'efface |
| `available_tags` | tableau de 20 au plus (`ReadAvailableTags`), absent ou `null` = inchangé (« Forums et posts ») |
| `permission_overwrites` | au plus 100 objets, erreurs à `permission_overwrites.N.champ` ; remplace la liste (« Overwrites de salon ») |

- Règle de lecture des énumérations : un champ d'énumération se lit par
  `FormValidation.ReadEnumeration` (`ENUM_TYPE_COERCE`, qui coupe aussi un nom trop court), une
  énumération restreinte (liste plus courte que l'énumération) par `BASE_TYPE_CHOICES`. Observé avec
  `99` pour `video_quality_mode` (2026-12-06), puis `default_auto_archive_duration`,
  `default_sort_order`, `default_forum_layout` et `verification_level` (2026-12-27) ; les autres
  entiers de `PATCH /guilds/{guild_id}` sont alignés par extrapolation (tableau de « Lecteurs
  communs »).
- Un champ hors de la famille du salon (`bitrate` sur un salon texte) est validé comme les autres,
  puis ignoré par l'état.
- La borne de `topic` dépend de la famille et reste une erreur de forme (réunie avec les autres, observé,
  UR-010) : le validateur la choisit d'après `ResolvedRouteScope.IsForumLike` au `PATCH` (un forum ou un
  media ne se convertit jamais) et d'après le `type` lu à la création. Les plafonds de `bitrate` et de
  `user_limit` et le refus d'un `topic` sur un salon vocal sont jugés en phase 2.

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
| `InvalidChannelTopic`, avec `Limit` : invariant de l'état, que le validateur devance par REST | 400 `50035`, `topic` : `BASE_TYPE_MAX_LENGTH` « Must be 1024 or fewer in length. » | observé sur un salon texte (UR-010) |
| `ChannelTopicNotAllowed` : `topic` non vide sur un salon vocal (type 2), après une conversion éventuelle | 400 `50035`, `topic` : `CHANNEL_TOPIC_INVALID` « Field contains at least one word that is not allowed. » | observé avec une seule valeur (UR-010) ; que tout texte soit refusé est une hypothèse ; stage et création : non alignés (le champ y est ignoré) |
| `ChannelBitrateTooHigh`, avec `Limit` | 400 `50035`, `bitrate` : `NUMBER_TYPE_MAX` « int32 value should be less than or equal to 96000. » (64000 en stage) | observé sur un salon vocal (UR-010) ; stage et création : extrapolation. `30052` n'est produit par aucune route |
| `InvalidChannelUserLimit`, avec `Limit` | 400 `50035`, `user_limit` : `NUMBER_TYPE_MAX` « int value should be less than or equal to 99. » (10000 en stage) | observé sur un salon vocal (UR-010) ; stage : extrapolation |

Tout `PATCH` accepté d'un salon de guilde publie un `ChannelUpdated`, avec ou sans changement (observé,
UR-010), suivi de celui de la catégorie quand le salon y est déplacé (observé, UR-009) ; un DM n'en publie pas,
un group DM seulement quand `name` ou `icon` change (non observé).

## `type` d'un salon de guilde

Deux listes, qu'il ne faut pas confondre :

- `FormValidation.ChannelTypeEnumeration` est **l'énumération** du schéma `ChannelTypes` que Discord contrôle
  (partagée avec les `channel_types` d'un menu de salons, voir « Composants des messages ») :
  `0, 1, 2, 3, 4, 5, 6, 10, 11, 12, 13, 14, 15, 16, 17, 20, 21` (les treize types des docs, plus 6 et 21
  que la 3ᵉ exécution d'UR-004 a placés dedans, 17 et 20 la 4ᵉ). Une valeur hors de cette liste est
  `ENUM_TYPE_COERCE` ;
- `ChannelValidators.GuildChannelTypes` est **la liste restreinte** que Discord imprime pour un type de
  l'énumération qui n'est pas permis à un salon de guilde : `(0, 2, 4, 5, 6, 13, 14, 15, 16, 21)`, dix
  valeurs, la même au `PATCH` et à la création (7.d, 7.e, 12.g).

Aucune des deux n'est ce que le fake sait créer (0, 2, 4, 5, 13, 15, 16) ni convertir.

`ChannelValidators.ReadChannelType(root, errors)`, appelé par `ValidateChannelPatch` (schéma `Guild`) et
par `GuildValidators.ValidateCreateGuildChannel` comme **premier** champ lu, ajoute ses erreurs au
collecteur et rend le type, ou `null` s'il est absent, `null` ou refusé (`0` à la création quand il est
absent). `FormValidation.ReadEnumeration` lit le champ :

### Lecture d'une énumération

- absent ou `null` : pas de changement (`type` : `0` à la création) ;
- une chaîne est lue comme un entier avec espaces avant et après, signe et `_` entre deux chiffres
  (`"00"`, `"+0"`, `"-0"`, `" 0 "`, `"0_0"` valent `0`, tous observés) ; une autre chaîne (`"x"`, `""`,
  `"0.0"`, observés) est `NUMBER_TYPE_COERCE` « Value "x" is not int32. » ; une chaîne d'entier hors
  `int32` est `ENUM_TYPE_COERCE` (extrapolation) ;
- `true` est lu comme `1` (observé), `false` comme `0` (extrapolation) ;
- un tableau, un objet, un nombre à fraction ou à exposant, un nombre hors `int32` sont
  `ENUM_TYPE_COERCE`, la valeur citée étant le JSON brut, ou l'entier pour un nombre entier écrit avec
  fraction ou exposant : `[]`, `{}`, `99.0` cité « 99 », `1e3` cité « 1000 », `4294967296` (observés).
  Un nombre à fraction ou à exposant est refusé même si sa valeur est dans l'énumération
  (extrapolation) ;
- un entier hors de l'énumération (`99`, `-1`, `7`, observés) est `ENUM_TYPE_COERCE`.

Pour `type` :

- une valeur de `ChannelTypes` hors de `GuildChannelTypes` (1, 3, 10, 11, 12, 17, 20) :
  `BASE_TYPE_CHOICES` avec les dix valeurs, **pour tout salon** (le contrôle ne lit pas l'état ; observé
  pour 1, 3, 10, 11, 12 sur un salon texte et pour 1 sur un salon vocal ; 17 et 20 : extrapolation) ;
- les schémas `Dm` et `GroupDm` ne lisent pas `type`.

`NUMBER_TYPE_COERCE` et `ENUM_TYPE_COERCE` sont des **conversions** : elles coupent les contraintes du
reste du corps (« Coupure par une erreur de conversion »), ce qui rend `{"name":"","type":99}` avec
`type` seul. `BASE_TYPE_CHOICES` est une contrainte : `{"name":"","type":1}` rend `name` **et** `type`
(observé). Une requête refusée ici ne consomme pas de règle `Intercept`.

| Cas | Réponse | Phase | Statut |
| --- | --- | --- | --- |
| `type` hors énumération, au `PATCH` et à la création | 400 `50035`, `type` : `ENUM_TYPE_COERCE` « Value "99" is not a valid enum value. », seul s'il n'y a pas d'autre conversion | 1 | observé au `PATCH` (UR-004, 2ᵉ et 4ᵉ exécutions) ; création : E14 |
| `type` chaîne qui n'est pas un entier | 400 `50035`, `type` : `NUMBER_TYPE_COERCE` « Value "x" is not int32. » | 1 | observé au `PATCH` (UR-004, 3ᵉ et 4ᵉ exécutions) ; création : E14 |
| `type` de l'énumération hors des dix valeurs (1, 3, 10, 11, 12, 17, 20), au `PATCH` et à la création | 400 `50035`, `type` : `BASE_TYPE_CHOICES` « Value must be one of (0, 2, 4, 5, 6, 13, 14, 15, 16, 21). » | 1, réuni avec les autres contraintes | observé pour 1, 3, 10, 11, 12 au `PATCH` d'un salon texte, pour 1, 3 et 11 à la création ; 10 et 12 à la création, 17 et 20 : extrapolation (E14) |
| `PATCH`, `type` absent, `null` ou égal au type courant | 200, inchangé | — | observé pour un salon texte (UR-004) ; autres salons : E15 |
| `PATCH`, salon **texte** d'une guilde sans `NEWS`, tout autre type des dix valeurs (5, 6, 21 compris) | 400 `50035`, `type` : `BASE_TYPE_CHOICES` « Value must be one of (0,). » | 2 | observé pour 2, 5, 6 et 21 (UR-004, UR-065, 3ᵉ exécution 7.f et 7.g) ; autres valeurs : E14 |
| `PATCH`, salon d'**annonces**, `type` 0 | 200, converti en texte ; à sens unique dans une guilde sans `NEWS` | 2 | conversion observée dans une guilde avec `NEWS` (UR-010, 9.d) ; sens unique sans `NEWS` : choix du fake (E18, UR-067) |
| `PATCH`, salon d'**annonces**, tout autre type des dix valeurs | 400 `50035`, `type` : `BASE_TYPE_CHOICES` « Value must be one of (0, 5). » | 2 | observé pour 2 dans une guilde avec `NEWS` (UR-010, 9.c) ; autres valeurs : extrapolation |
| `PATCH`, salon qui ne se convertit jamais (voix, stage, catégorie, forum, media), tout autre type des dix valeurs | 400 `50035`, `type` : `CHANNEL_TYPE_CHANGE_INVALID` « This channel's type cannot be changed » (sans point final) | 2 | observé pour un salon vocal, un stage, une catégorie et un forum (UR-004, 2ᵉ et 4ᵉ exécutions) ; media : E15 |
| création, type 14 | 400 `50024` « Cannot execute action on this channel type », sans arbre `errors` | 2, après la forme | observé (UR-004, 2ᵉ exécution) |
| création, type 6 | 400 `50035`, `sku_id` : `CHANNEL_STORE_SKU_INVALID` « Store (and only) channels need an associated SKU » | 2, après la forme | observé (UR-004, 4ᵉ exécution) ; ordre : E16 |
| création, type 21 | 400 `50035`, `application_id` : `APP_CHANNEL_REQUIRES_APPLICATION` « App channels need an associated application » | 2, après la forme | observé (UR-004, 4ᵉ exécution) ; ordre : E16 |
| création, types 5, 13 et 16 | selon les fonctionnalités de la guilde : section suivante | 2, après la forme | observé (UR-010) |

- La liste de `BASE_TYPE_CHOICES` est « ce que ce salon peut être » : son type courant et les
  conversions que la guilde permet à l'appelant, en ordre croissant
  (`ChannelTraits.TypeChoicesOf`, portée par `StateFailure.Choices`, écrite par
  `DiscordError.InvalidChannelType`). Les deux lectures des conversions (`ConvertibleTo`,
  `CanBecome`) : [`state.md`](state.md).
- Un salon se convertit ou non selon **son** type, pas selon la valeur demandée : un salon vocal
  reçoit `CHANNEL_TYPE_CHANGE_INVALID` pour 0 comme pour 13.
- La conversion 5 → 0 garde ID, nom, parent, position, `topic`, `nsfw`, slowmode (observé, UR-010) et
  messages ; les champs du même `PATCH` sont jugés contre le type texte, et l'ensemble publie un seul
  `ChannelUpdated`.
- À la création, les refus des types 6, 14 et 21 viennent de `CreateGuildChannel`
  (`StateFailureKind.StoreChannelRequiresSku`, `CannotExecuteOnChannelType`,
  `AppChannelRequiresApplication`), après l'accès à la guilde et la limite de 500 salons, avant le
  parent. Le fake ne modélise ni `sku_id` ni `application_id` : les fournir ne change pas le refus
  (extrapolation).

### Types selon les fonctionnalités de la guilde

Décision : [ADR 0018](../adr/0018-guild-features.md), § 3. Contrôles de l'appelant `Bot`, dans l'opération
d'état (phase 2, un refus à la fois) ; le seed n'y est pas soumis. Modèle : [`state.md`](state.md),
« Fonctionnalités de la guilde ».

| Cas | Réponse | Statut |
| --- | --- | --- |
| création, type 5, guilde sans `NEWS` | 400 `50035`, `type` : `BASE_TYPE_CHOICES` « Value must be one of {0, 2, 4, 6, 13, 14, 15, 16, 21}. » : **accolades**, les dix valeurs sans 5 | message observé (UR-010) ; rang : F3 |
| création, type 13, guilde sans `COMMUNITY` | 400 `50024` « Cannot execute action on this channel type », sans arbre `errors` | observé (UR-010) ; F1 |
| création, type 16, toute guilde | 400 `50024`, sans arbre `errors` | observé sans fonctionnalité, puis avec `COMMUNITY` et `NEWS` (UR-010) ; F2 |
| création, type 5 avec `NEWS`, type 13 avec `COMMUNITY` | 201 | observé avec les deux fonctionnalités ensemble ; F1 |
| création, type 15, toute guilde | 201 | observé dans les deux guildes (UR-010) |
| `PATCH`, salon texte, `type` 5, guilde avec `NEWS` | 200, converti, slowmode gardé ; le retour en 0 puis en 5 aussi | observé (UR-010, 1, 9.d, 9.e) |
| `PATCH`, salon texte, tout autre type des dix valeurs, guilde avec `NEWS` | 400 `50035`, `type` : `BASE_TYPE_CHOICES` « Value must be one of (0, 5). » | observé pour 14 (UR-010, 7.k) ; autres valeurs : extrapolation |

La liste entre accolades est une forme de plus que le tuple de `FormatChoices` : `FormValidation.AddChoiceSet`
l'écrit (valeurs dans l'ordre reçu, séparées par `, `), aucun handler ne compose le message. Le refus d'état
(`AnnouncementChannelRequiresNews`) ne porte pas de `Choices` : `DiscordError.AnnouncementChannelRequiresNews`
compose la liste depuis `ChannelValidators.GuildChannelTypes` moins 5.

| | Hypothèse | Statut | Point |
| --- | --- | --- | --- |
| F1 | `NEWS` seule ouvre le type 5 (création et conversion) ; `COMMUNITY` seule ouvre le type 13 | lecture de `guild.mdx` et `channel.mdx` ; observées seulement ensemble | UR-010, UR-176 |
| F2 | aucune fonctionnalité que le fake connaît n'ouvre le type 16 au bot | refus observé dans deux guildes ; ce qui l'ouvre : ni documenté ni observé | UR-010, UR-176 |
| F3 | le refus du type 5 est de phase 2, seul, au rang des types 6, 14 et 21 : après la forme, l'accès et les 500 salons, avant le parent. `{"name":"","type":5}` rend donc `name` seul | extrapolation : une liste qui dépend de la guilde lit l'état | UR-176 |
| F4 | les refus des types 13 et 16 ont le rang de celui du type 14 | extrapolation (`50024` observé après la forme pour 14) | UR-176 |
| F5 | la liste de dix valeurs d'un type hors liste (phase 1, tuple) ne dépend pas de la guilde : elle cite 5 sans `NEWS` comme avec | observé sans `NEWS` (3ᵉ exécution, 12.g) et avec (4ᵉ exécution ; 17.e a rendu « (0, 5) », `$G1` avait `NEWS`) | UR-004 |

### Suppression d'un salon d'une communauté

`DELETE /channels/{channel_id}`, appelant `Bot`, dans `FakeDiscordState.DeleteChannel` : après la portée (`10003`,
`50001`) et `MANAGE_CHANNELS` (`50013`), le salon des règles ou des mises à jour d'une guilde `COMMUNITY` répond
400 `50074` « Cannot delete a channel required for Community guilds » (`DiscordError.ChannelRequiredForCommunity`) ;
rien n'est écrit ni dispatché. `50086` « Community server channels must be text channels » n'est pas produit : la
table des codes le cite sans dire quelle requête le rend. Un réglage qui vise un salon vocal reste `INVALID_CHANNEL`
(« Réglages d'une guilde »), et la conversion texte → annonces d'un salon requis reste acceptée.

| Règle | Statut | Point |
| --- | --- | --- |
| les deux salons protégés, code et message | documenté (`channel.mdx` « Delete/Close Channel », `opcodes-and-status-codes.mdx`) | — |
| statut 400 ; rang après l'accès et `50013` | hypothèse | UR-237 |

## `parent_id`

Trois états sur le fil : clé absente = inchangé ; `null` = sortir de la catégorie ; ID = déplacer.
NetCord n'envoie jamais `null` (ses options sont `WhenWritingNull`) : le test de route construit la
requête à la main. Les invariants, vérifiés dans cet ordre par `CheckParent` :

| Refus (`StateFailureKind`) | Réponse (400 `50035`, champ `parent_id`) | Statut |
| --- | --- | --- |
| `InvalidChannelParent` : parent inconnu ou d'une autre guilde | `CHANNEL_PARENT_INVALID` « Category does not exist » | observé (UR-004, UR-008) |
| `ChannelParentNotCategory` | `CHANNEL_PARENT_INVALID_TYPE` « Not a category » | observé (UR-008) |
| `ChannelCannotHaveParent` : le salon est une catégorie | `CHANNEL_PARENT_INVALID_PARENT` « Categories cannot have subcategories » | observé (UR-008) |
| `ChannelParentFull` : 50 enfants | `CHANNEL_PARENT_MAX_CHANNELS` « Maximum number of channels in category reached (50) » | observé (UR-008) |

Dans le lot de positions, le chemin de l'erreur est `N.parent_id`, `N` étant l'indice de l'entrée
(`StateFailure.Index`). `parent_id` est jugé en phase 2 : `{"name":"","parent_id":"1"}` ne rend que
`name` (observé, UR-004). Ces refus à la création sous un parent et dans le lot de positions :
extrapolation (UR-009, UR-010).

## `POST /guilds/{guild_id}/channels`

Validateur : `GuildValidators.ValidateCreateGuildChannel` (schéma `CreateGuildChannelRequest`).
Opération : `FakeDiscordState.CreateGuildChannel`.

- Phase 1 : ID de guilde ; corps ; `type` d'abord (`ReadChannelType`) ; puis, réunis : `name`
  requis (`BASE_TYPE_REQUIRED`) et jugé par `CheckGuildChannelName`, et les mêmes champs et bornes
  que le `PATCH` (la borne de `topic` suit le `type` lu), `permission_overwrites` compris.
- Phase 2, dans l'ordre : accès à la guilde ; 500 salons ⇒ 400 `30013` « Maximum number of guild
  channels reached (500) » (code documenté, statut supposé) ; type non créable ⇒ 400 `50024` ;
  parent ; nom ; `topic` (invariant, déjà refusé en phase 1) ; `bitrate` ; `user_limit` ; overwrites.
  `MANAGE_CHANNELS` se juge avec l'accès. Un `topic`
  donné à un salon vocal ou stage est ignoré à la création (seul le `PATCH` d'un salon vocal le refuse).
  `rate_limit_per_user` s'applique aussi à un salon d'annonces (extrapolé du `PATCH`, UR-010).
- Portée de la route : résolue **après** le corps (section suivante). `{"name":""}` sur une guilde hors du
  bot répond `50035` : c'est l'ordre observé (UR-001, étape 9).

## Ordre de la portée sous `/guilds/{guild_id}`

Décision : [amendement 05I de l'ADR 0005](../adr/0005-rest-routing-and-pipeline.md#amendement-05i--ordre-de-la-portée-déclaré-par-la-route)
(proposé). Sur toute route à portée, la forme des ID du chemin et de la query passe d'abord ; la liaison
déclare ensuite si le **corps** est jugé avant ou après l'accès ; mécanisme : [`rest-pipeline.md`](rest-pipeline.md),
« Ordre de la portée ». Cette section détaille E2 (« Observé, extrapolé, à confirmer »). Tests :
`Rest/GuildRouteRefusalOrderTests.cs`.

Ordre commun : (1) forme du chemin et de la query ; (2) préalable, s'il y en a un (`GET` et `PATCH
…/members/{user_id}` seulement) ; puis, selon la ligne, accès et corps ; enfin interception et opération d'état.

| Routes | Après (1) et (2) | Observation | Point |
| --- | --- | --- | --- |
| `GET`, `PATCH /guilds/{guild_id}` | accès, puis corps | `PATCH` observé le 2026-12-10 : `{"name":""}` ⇒ 404 `10004`, guilde inconnue ou sans le bot ; `with_counts` du `GET` jugé en (1) : extrapolé d'UR-011 | UR-001 (9) |
| `POST /guilds/{guild_id}/channels` | corps, puis accès | observé le 2026-12-10 : `{"name":""}` sur une guilde sans le bot ⇒ 400 `50035` (`BASE_TYPE_BAD_LENGTH` et `CHANNEL_NAME_INVALID` réunis) | UR-001 (9) |
| `PATCH …/members/{user_id}` | préalable : utilisateur (`10013`) ; corps, puis accès | observé le 2026-12-10 (2ᵉ lancement), guilde sans le bot : utilisateur inexistant ⇒ 404 `10013` avant `10004` et avant la forme du corps ; `communication_disabled_until` invalide (date illisible, ou plus de 28 jours) ⇒ 400 `50035` avant `10004` (les deux refus sont dans le validateur) | UR-019 |
| `GET …/members/{user_id}` | préalable : utilisateur (`10013`) ; accès | observé le 2026-12-10 (2ᵉ lancement) : `10013` avant `10004` | UR-019 |
| autres routes à corps d'une sous-ressource : `POST …/roles`, `…/bulk-ban`, `…/members-search`, `…/emojis`, `…/stickers` ; `PATCH …/channels`, `…/roles`, `…/roles/{role_id}`, `…/members/@me`, `…/emojis/{emoji_id}`, `…/stickers/{sticker_id}` ; `PUT …/members/{user_id}`, `…/bans/{user_id}` | corps, puis accès | extrapolé des deux routes observées (amendement 05I, point 4) | à confirmer (UR-001, UR-132) |
| routes sans corps d'une sous-ressource : les `GET`, les `DELETE`, `PUT` et `DELETE …/members/{user_id}/roles/{role_id}` | accès | l'ordre déclaré n'y change rien ; (1) avant l'accès : extrapolé des salons (E4, E7) | UR-011, UR-014, UR-132 |

- (1) réunit dans **un** `50035` tous les ID mal formés du chemin (`guild_id`, `user_id`, `role_id`) ; pour un
  chemin valide seulement, **un** autre `50035` réunit les erreurs de query (`limit`, `after`, `before`,
  `with_counts`, `query` requis de `…/members/search`). L'un comme l'autre est rendu seul, avant le corps.
  Observé sous `/channels/{channel_id}` : l'antériorité sur la portée, pour un ID ou une query à la fois, et le
  chemin sans la query (UR-160, une route). Hypothèses : les mêmes sous `/guilds/{guild_id}` ; « seul, avant le
  corps » et la réunion de plusieurs ID, pour les deux préfixes.
- Timeout de `PATCH …/members/{user_id}` : les deux refus observés avant `10004` sont la date illisible
  (6.b, 6.c) et la borne de 28 jours (6.a), tous deux jugés par le validateur, donc avant tout accès à l'état
  (`ReadTimeout` lit l'instant par `request.TimeProvider`).
- Préalable : seules les deux routes observées en ont un (`MemberRoutes.RequireUser`). Pour elles, une guilde
  inconnue répond aussi `10013` à un utilisateur inexistant (extrapolé de la guilde sans le bot). `DELETE
  …/members/{user_id}` et `PUT …/bans/{user_id}` cherchent l'utilisateur dans leur opération d'état, après
  l'accès, tant qu'une sonde ne dit pas autre chose (MP-UR019B) ; `PUT …/members/{user_id}` ne le cherche pas
  (`CheckGuildMemberAdd` ne contrôle que la guilde et le ban). Le membre (`10007`) vient après l'accès, donc
  après la forme du corps : hypothèse, seul `10013` est observé avant elle.
- Corps illisible : UR-019 n'a envoyé que du JSON valide au mauvais type. `10013` avant un corps qui n'est pas du
  JSON (`{`, sinon `50109`) est extrapolé, à confirmer (UR-237).
- Sur une route « corps, puis accès », l'accès précède l'interception et les refus de phase 2 :
  `{"name":"x","type":14}` sur une guilde sans le bot répond l'accès (`50001`), non `50024` ; de même `10004`
  précède `50025`, `10011` et `40032` (observé, UR-019).
- Le profil (`Hidden`, `Denied`) ne dépend pas de l'ordre : il reste celui du tableau de visibilité
  ([`state.md`](state.md), `GuildAccess`), propre à chaque opération : les sous-ressources observées (UR-001, UR-019)
  répondent `10004` comme la guilde, les autres `50001`.

## `PATCH /guilds/{guild_id}/channels`

Validateur : `GuildValidators.ValidateChannelPositions`. Opération :
`FakeDiscordState.UpdateChannelPositions`.

- Phase 1 : le corps est un tableau (`BASE_TYPE_BAD_TYPE` à la racine sinon) d'objets
  (`MODEL_TYPE_CONVERT` à l'indice sinon) ; `id` requis ; `position` ≥ 0, `null` = inchangé ;
  `parent_id` à trois états ; `lock_permissions` booléen. Erreurs à `N.champ`.
- Phase 2, dans l'ordre : accès à la guilde ; plus d'une entrée qui porte `parent_id` (parent courant
  ou salon répété compris : observé, UR-009 ; `null` et ID inconnu comptés : extrapolation) ⇒ 400
  `40009` « Only one channel can have a parent_id modified at a time » ; puis, entrée par entrée, droits
  sur le salon, invariants de parent, droits d'arrivée (« Permission par route »).
- Une entrée dont l'ID n'est pas un salon de la guilde est ignorée (observé pour un ID inconnu,
  UR-009 ; autre guilde : extrapolation) ; il n'y a pas de `10003` sur cette route.
- Réponse 204 ; un `ChannelUpdated` par salon réellement changé.
- **Divergence volontaire** : une entrée sans `id` répond 400 `50035` (`N.id`, `BASE_TYPE_REQUIRED`) ;
  Discord répond 500 `code` 0 (observé et reproduit le 2026-12-10, UR-009), que le fake ne copie pas.

## Salons privés

`icon` n'appartient qu'au schéma `GroupDm` : sur un salon de guilde ou un DM 1:1, la clé est
ignorée sans être lue. Les opérations d'état, les invariants et les faits : [`state.md`](state.md),
« Salons privés » ; décision : [ADR 0014](../adr/0014-private-channels-dm-and-group-dm.md). Un group
DM répond comme un DM 1:1 partout où l'état teste « salon sans guilde » ; le tableau ne liste que ce
qui diffère, pour un salon privé **dont le bot fait partie** (la première ligne traite les autres).

| Route | Sur un salon privé |
| --- | --- |
| toute route `/channels/{channel_id}…` d'un salon privé **sans le bot** (DM entre deux utilisateurs, group DM sans lui) | 403 `50001`, par la portée ou par l'accès au salon de l'opération : avant tout refus métier et avant `10008` ([`state.md`](state.md), « Salon privé sans le bot ») ; là où la route déclare sa portée, avant la forme du corps |
| `POST /users/@me/channels` avec `recipient_id` | `GetOrCreateDmChannel` : utilisateur inconnu ⇒ 400 `50033` « Invalid Recipient(s) » (le handler traduit `UnknownUser` : cette route ne rend pas `10013`), puis bot destinataire, le bot lui-même compris ⇒ 400 `50007` sans créer de salon, sinon le DM est créé ou retrouvé. Le corps d'abord : `50109` s'il est absent ou non JSON, `50035` pour `nicks` qui n'est pas un objet, pour `access_tokens` qui n'est pas un tableau de chaînes ou si `recipient_id` manque (sans `access_tokens`) |
| `POST /users/@me/channels` avec un `access_tokens` non vide | 400 `50033`, quels que soient les jetons (aucun n'est valide) ; un tableau vide vaut « absent » |
| `GET /channels/{channel_id}` | 200 ; `PrivateGroupChannelResponse` pour le type 3 |
| `PATCH /channels/{channel_id}` | `name` et `icon` seulement (phase 1 : voir ci-dessus) ; `ChannelUpdated` si une valeur change ; `name: ""` efface le nom, `name: null` ne change rien, `icon: null` retire l'icône ; NetCord n'envoie jamais ces `null` : le test de route construit la requête à la main. Le `PATCH` d'un DM 1:1 ne change rien |
| `DELETE /channels/{channel_id}` | DM 1:1 : 200, le salon tel quel, rien d'écrit. Group DM : 200 avec le salon tel qu'il était, le bot le quitte (salon retiré avec ses messages, `ChannelDeleted`), ensuite 404 `10003` |
| `PUT /channels/{channel_id}/recipients/{user_id}` | toujours refusé, voir l'ordre ci-dessous |
| `DELETE /channels/{channel_id}/recipients/{user_id}` | 204 ; hors d'un group DM : 400 `50024` ; `user_id` qui n'est pas destinataire (inconnu compris) : 204 sans rien écrire ; `user_id` = le bot : 204, et le bot quitte le groupe comme par `DELETE` du salon ; les messages d'un destinataire retiré restent |
| `GET /guilds/{guild_id}/channels` | n'en liste aucun |
| suppression d'un message d'autrui, `bulk-delete`, `crosspost` | `50003`, comme dans un DM |

Ordre de `PUT /channels/{channel_id}/recipients/{user_id}` (`RecipientValidators`,
`FakeDiscordState.CheckGroupDmRecipientAdd`, `RecipientRoutes`). La route déclare sa portée, comme les autres
routes de salon.

1. `channel_id` et `user_id` mal formés (`NUMBER_TYPE_COERCE`), réunis dans **un** `50035` rendu seul, sans les
   erreurs du corps (pas 2 bis a) ;
2. accès au salon (portée) : 404 `10003`, ou 403 `50001` pour un salon d'une guilde sans le bot ou un salon privé
   sans le bot (un group DM sans le bot ne dépasse donc jamais ce pas : ni corps jugé, ni `50024`, ni `10013`, ni
   `50025`) ;
3. forme du corps (`ValidateAddRecipient`) : absent ou non JSON ⇒ `50109` ; pas un objet ⇒ `50035`
   `MODEL_TYPE_CONVERT` à la racine ; `access_token` ou `nick` qui n'est pas une chaîne ⇒ `BASE_TYPE_BAD_TYPE`, de
   plus de 152 133 caractères ⇒ `BASE_TYPE_MAX_LENGTH` (`{}` est bien formé), réunis dans **un** `50035` ;
4. salon qui n'est pas un group DM ⇒ 400 `50024` ;
5. utilisateur inconnu ⇒ 404 `10013` ;
6. 403 `50025`, quel que soit `access_token` (`null` ou absent compris) : le fake n'a aucun grant OAuth2.

`DELETE …/recipients/{user_id}` (`ValidateRoute`, `RemoveGroupDmRecipient`, aucun corps) : les deux ID réunis dans un
`50035`, puis `10003`/`50001`, puis `50024` ; pas de `10013`.

La place du corps après l'accès est **extrapolée** de `POST …/messages` (E1). La ligne de parité du `PUT` reste 🟡 :
le succès n'est pas simulable (UR-021).

### Hypothèses des salons privés

Le fake implémente la réponse indiquée ; les lignes de parité restent 🟡 « à confirmer (UR-022) » tant que
le test manuel n'est pas fait (il demande un parcours OAuth2 `gdm.join`, coûteux) ; `50007` et `50033`
relèvent d'UR-003.

| Sujet | Réponse du fake | Statut | Point |
| --- | --- | --- | --- |
| objet du group DM | `owner_id` = le bot, `managed: true`, `application_id` = l'application, `recipients` sans le bot, `name: null` pour un groupe sans nom | hypothèse | UR-022 |
| limites | dix participants **bot compris**, dix group DM « actifs » = dix dont le bot fait partie | hypothèse | UR-022 |
| `icon`, `name` du `PATCH` | codes d'`icon` (`IMAGE_INVALID`, `BASE_TYPE_BAD_TYPE`) et message de la borne du nom, déduit de la spec (0 à 100) | hypothèse | UR-022 |
| `DELETE` du salon | le bot quitte ; 200 avec le salon ; accès ensuite : 404 `10003`, non 403 `50001` | hypothèse | UR-021, UR-022 |
| routes de destinataires | corps absent du `PUT` ⇒ `50109` ; `50024` hors d'un group DM ; `10013` ; `50025` ; ordre ci-dessus ; `DELETE` d'un non-destinataire ⇒ 204 ; `DELETE` du bot = départ | hypothèse | UR-022 |
| `POST /users/@me/channels` : jetons invalides, `recipient_id` inconnu | 400 `50033` | observé le 2026-12-10 | UR-003 |
| `POST /users/@me/channels` avec un autre bot | 400 `50007`, aucun salon | observé le 2026-12-10 | UR-003 |
| `POST /users/@me/channels` avec le bot lui-même | 400 `50007`, par analogie avec un autre bot (2.b jamais observée) | hypothèse | UR-003 |
| `50003` à la suppression d'un message d'autrui dans un group DM | comme un DM | hypothèse | UR-011, UR-022 |
| Gateway du group DM : events et intent | voir [`state.md`](state.md), « Salons privés » | hypothèse | UR-022 |
| salon privé sans le bot, toute route de salon | 403 `50001`, et non 404 `10003`, extrapolé du salon d'une guilde sans le bot | hypothèse | UR-139 |

## Réglages d'une guilde

`PATCH /guilds/{guild_id}` : la forme est jugée par `GuildValidators` (`Rest/Routes/Guilds/GuildValidators.cs`),
les réglages qui désignent un salon par `FakeDiscordState.UpdateGuild`, après l'accès.

- Un réglage vise un salon **de la guilde** du bon type (`afk_channel_id` : voix ; `system_channel_id`,
  `rules_channel_id`, `public_updates_channel_id`, `safety_alerts_channel_id` : texte ou annonces), sinon 400
  `50035` sur ce champ, code `INVALID_CHANNEL` « Channel is invalid. » (`DiscordError.InvalidGuildChannelReference`),
  et rien n'est écrit.
- **Un seul** refus, dans l'ordre `afk`, `system`, `rules`, `public_updates`, `safety_alerts`.
- `region` est validé puis ignoré ; la réponse rend la constante `"us-east"` (`GuildWire`).

| Règle | Statut | Point |
| --- | --- | --- |
| code et message `INVALID_CHANNEL` | observé le 2026-12-10 pour `afk_channel_id` (salon texte) et `system_channel_id` (salon vocal) ; les trois autres réglages et un salon d'une autre guilde : extrapolés | UR-016 |
| un seul refus quand deux réglages sont fautifs, sur `afk_channel_id` | observé ; que ce soit le premier refus ou l'ordre `afk` avant `system` n'est pas tranché, l'ordre des trois autres est celui du schéma | UR-016 |
| `region` = `"us-east"` | observé sur une guilde ; valeur fixe ou propre à la guilde : non tranché | UR-016 |

## Membres de guilde

Validateurs : `MemberValidators` (`Rest/Routes/Members/MemberValidators.cs`). Opérations d'état :
`FakeDiscordState.Members.cs` (`ResolveMember`, `UpdateGuildMember`…), décrites dans [`state.md`](state.md),
« Adhésion et retrait d'un membre ». Pour toute route, les ID du chemin (`guild_id`, `user_id`, `role_id`) sont
lus d'abord et réunis dans **un** `50035` (`NUMBER_TYPE_COERCE`), puis la query (listes), puis le corps (`50109`
s'il est absent ou illisible, `MODEL_TYPE_CONVERT` à la racine s'il n'est pas un objet) et ses champs, **avant**
l'accès à la guilde (portée `AfterValidation` ; la query est lue par les `ReadListMembersQuery` et
`ReadSearchMembersQuery` de `MemberValidators`, les routes sans corps n'ont pas de validateur). `GET` et `PATCH
…/members/{user_id}` cherchent d'abord l'utilisateur (préalable, `10013`), avant le corps et avant l'accès. Les
routes littérales `…/members/@me` et `…/members/search` sont inventoriées à côté de `…/members/{user_id}` : le
littéral l'emporte.

| Route | Phase 1 (un seul `50035`) | Phase 2, dans l'ordre |
| --- | --- | --- |
| `GET …/members` | `limit` : entier de 1 à 1000, 1 par défaut (`NUMBER_TYPE_MIN`/`NUMBER_TYPE_MAX`) ; `after` : Snowflake | accès à la guilde |
| `GET …/members/search` | `query` requis (`BASE_TYPE_REQUIRED`), 1 à 100 (`BASE_TYPE_BAD_LENGTH` « Must be between 1 and 100 in length. ») ; `limit` 1 à 1000, 1 par défaut | accès à la guilde |
| `GET …/members/{user_id}` | les deux ID ; préalable `10013` | `ResolveMember` |
| `DELETE …/members/{user_id}` | les deux ID | accès, `KICK_MEMBERS`, `ResolveMember`, hiérarchie, propriétaire |
| `PATCH …/members/{user_id}` | préalable `10013`, puis le tableau ci-dessous | `ResolveMember`, rôle géré, permissions et hiérarchie des champs envoyés (« Permission par route »), timeout (`InvalidMemberTimeout`, puis `MissingPermissions`), `UserNotConnectedToVoice`, `UnknownChannel`, `CannotExecuteOnChannelType` |
| `PATCH …/members/@me` | `nick` ; `avatar`, `banner` (`GuildValidators.ReadImage`, `null` retire) ; `bio` 300 au plus, validé puis ignoré (un membre n'a pas de `bio`) | `ResolveMember` ; `CHANGE_NICKNAME` si `nick` est envoyé ; le membre est l'appelant (`request.Caller.UserId`) |
| `PUT …/members/{user_id}` | `access_token` requis (`BASE_TYPE_REQUIRED`), 10240 au plus ; `nick`, `roles` (250 au plus), `mute`, `deaf`, `flags` vérifiés pour leur type | `CheckGuildMemberAdd` : accès, `CREATE_INSTANT_INVITE`, `UserBanned` ; puis le handler répond 403 `50025` (aucun jeton n'est valide), membre existant compris |
| `PUT`, `DELETE …/members/{user_id}/roles/{role_id}` | les trois ID | accès, `MANAGE_ROLES`, `UnknownRole` (rôle inconnu, d'une autre guilde ou `@everyone`), `UnknownUser` / `UnknownMember`, rôle géré, hiérarchie du rôle |

Champs du `PATCH …/members/{user_id}` (tous facultatifs et nullables) :

| Champ | Règle |
| --- | --- |
| `nick` | chaîne (`BASE_TYPE_BAD_TYPE`), 32 au plus (`BASE_TYPE_MAX_LENGTH` « Must be 32 or fewer in length. ») ; `null` et `""` effacent le pseudo, absent ne change rien (NetCord écrit `""`, jamais `null`) |
| `roles` | tableau d'au plus 350 Snowflakes uniques (`BASE_TYPE_MAX_LENGTH`, `BASE_TYPE_ARRAY_UNIQUE`) ; absent ou `null` = inchangé |
| `mute`, `deaf` | booléens du corps ; `null` = inchangé |
| `channel_id` | Snowflake (`NUMBER_TYPE_COERCE`) ; `null` déconnecte, absent ne change rien (NetCord n'écrit jamais `null`) |
| `communication_disabled_until` | date-heure ISO 8601 (`DATE_TIME_TYPE_PARSE`), ou `null` pour lever le timeout ; autre type : `BASE_TYPE_BAD_TYPE` ; à plus de 28 jours de `request.TimeProvider` : `INVALID_COMMUNICATION_DISABLED_TIMESTAMP` « Invalid communication disabled timestamp » (observé, UR-019, 6.a ; 28 jours juste sont acceptés, hypothèse) |
| `flags` | entier ≥ 0 |

Refus d'état des membres :

| Refus (`StateFailureKind`) | Réponse |
| --- | --- |
| `UnknownUser` | 404 `10013` : l'utilisateur n'existe pas dans le fake |
| `UnknownMember` | 404 `10007` « Unknown Member » : l'utilisateur existe sans être membre |
| `UnknownRole` | 404 `10011` « Unknown Role », routes `…/roles/{role_id}` : rôle inconnu, d'une autre guilde ou `@everyone`. Le `roles` d'un `PATCH` ne la rend pas : l'ID inconnu est ignoré comme `@everyone` (observé, UR-019, 2.a, 3.b) |
| `InvalidMemberTimeout` | la même réponse que le validateur (`DiscordError.InvalidMemberTimeout`) ; le validateur la précède, l'état la garde pour ses autres appelants |
| `UserNotConnectedToVoice` | 400 `40032` « Target user is not connected to voice. » : `mute`, `deaf` ou `channel_id` (`null` compris) pour un membre qui n'est pas en vocal (observé pour `mute`, UR-019, 7). Règle de l'état pour tout appelant, seed compris (`guild.SetMemberMute`, `SetMemberDeaf`) |
| `UnknownChannel` | 404 `10003` : `channel_id` inconnu ou d'une autre guilde (hypothèse) |
| `CannotExecuteOnChannelType` | 400 `50024` : `channel_id` d'un salon qui n'est ni vocal ni stage (hypothèse) |
| `MissingPermissions` | 403 `50013` « Missing Permissions » : pour l'appelant `Bot`, permission absente ou cible hors d'atteinte (« Permissions ») ; pour tout appelant, expulser le propriétaire, et mettre en timeout (timeout futur seulement) le propriétaire ou un membre `ADMINISTRATOR` |
| `UserBanned` | 403 `40007` « The user is banned from this guild » : `PUT …/members/{user_id}` d'un banni, contrôlé avant le jeton (hypothèse) |

Observé (UR-019) : `10013` pour un utilisateur inexistant et `10007` pour un non-membre ; le rôle avant le membre sur
`PUT …/roles/{role_id}` ; `@everyone` en `10011` sur cette route ; le jeton avant « déjà membre » ; les rôles
inconnus et `@everyone` ignorés dans `roles` ; `40032` pour `mute`. Hypothèses d'UR-146 : le `DELETE` d'un rôle
suit le `PUT` ; un rôle d'une autre guilde vaut « inconnu » ; `10011` avant `10013` ; `40007` avant `50025` ; 28 jours
juste acceptés. Hypothèses d'UR-145 : hors vocal, `mute: false`, `deaf` (quelle que soit sa valeur) et `channel_id`
suivent `mute: true` ; `40032` vient après le membre, le timeout et `50013` ; les codes d'un salon refusé. Le timeout
du bot par lui-même refusé relève d'UR-030 : c'est la hiérarchie qui le refuse (le bot n'est pas sous lui-même).

## Rôles de guilde

Validateurs : `RoleValidators` (`Rest/Routes/Roles/RoleValidators.cs`) ; opérations :
`FakeDiscordState.Roles.cs` et `CreateRole` (`FakeDiscordState.cs`) (voir [`state.md`](state.md), « Rôles »).
Les ID du chemin d'abord, réunis dans **un** `50035` rendu seul, puis le corps et ses champs dans un autre, puis
l'accès à la guilde (portée `AfterValidation`). Les `GET` et `DELETE` n'ont pas de validateur.

Champs de `POST …/roles` et de `PATCH …/roles/{role_id}` (mêmes lecteurs, partagés dans `RoleValidators.ReadFields`) :

| Champ | Règle |
| --- | --- |
| `name` | chaîne de 1 à 100 (`BASE_TYPE_BAD_LENGTH` « Must be between 1 and 100 in length. ») ; `new role` par défaut à la création ; `null` = inchangé au `PATCH` |
| `permissions` | chaîne **ou** entier, 64 bits non signé ; sinon `NUMBER_TYPE_COERCE` « Value "x" is not int. » (observé pour `"abc"`, avant la recherche du rôle, UR-024 ; valeur négative, trop grande ou non textuelle : extrapolation) ; absent à la création = les permissions d'`@everyone` |
| `color` | entier de 0 à 16777215 (`NUMBER_TYPE_MIN`/`NUMBER_TYPE_MAX`) |
| `colors` | objet (`MODEL_TYPE_CONVERT` sinon) dont `primary_color`, `secondary_color`, `tertiary_color` valent 0 à 16777215, erreurs à `colors.primary_color`… ; une `tertiary_color` **force le style holographique** documenté (11127295, 16759788, 16761760) ; il remplace `color` |
| `hoist`, `mentionable` | booléens du corps |
| `icon` | `GuildValidators.ReadImage` : absent = inchangé, `null` = retiré (`IMAGE_INVALID` « Invalid image data ») |
| `unicode_emoji` | chaîne de 100 au plus (`BASE_TYPE_MAX_LENGTH`) ; `null` = retiré |

Au `PATCH`, `null` vaut « inchangé » partout **sauf** `icon` et `unicode_emoji`, où il efface (c'est ce
qu'écrit `ImageProperties.Empty` de NetCord) : ces deux champs sont des `Change<string>`.

`PATCH …/roles` (lot de positions, `ValidateRolePositions`) : racine tableau (`BASE_TYPE_BAD_TYPE` « Value must
be of type array. » sinon), puis une `errors.Scope("<indice>")` par élément (chemins `0.id`, `1.position`) :
élément qui n'est pas un objet `MODEL_TYPE_CONVERT` ; `id` requis (`BASE_TYPE_REQUIRED`) et Snowflake ;
`position` entier ≥ 0, `null` ou absent = inchangé (hypothèse sur la borne : UR-024).

| Route | Phase 2, dans l'ordre |
| --- | --- |
| `GET …/roles` | accès à la guilde |
| `POST …/roles` | accès ; `MANAGE_ROLES` ; bits de `permissions` que le bot n'a pas ; `MaxGuildRoles` (400 `30005` « Maximum number of server roles reached (250) », observé), contrôlé **avant** l'allocation d'un ID |
| `GET …/roles/{role_id}` | accès ; `UnknownRole` (404 `10011`) |
| `PATCH …/roles/{role_id}` | accès ; `MANAGE_ROLES` ; `UnknownRole` ; rôle sous le bot ; bits **ajoutés** que le bot n'a pas |
| `DELETE …/roles/{role_id}` | accès ; `MANAGE_ROLES` ; `UnknownRole` ; rôle géré ; rôle sous le bot ; `InvalidRole` (400 `50028`) pour `@everyone` |
| `PATCH …/roles` | accès ; `MANAGE_ROLES` ; **par entrée** : `UnknownRole`, puis hiérarchie ; rien n'est écrit en cas de refus. `@everyone` déplacé n'est pas un refus : l'entrée est ignorée (observé) |

La réponse de `POST` est 200 (la spec ne liste pas de 201) ; celle de `DELETE`, 204 ; celle du `PATCH …/roles`, la
liste de tous les rôles. Statut 400 de `30005` et de `50028` : observé (UR-024). Un lot de positions qui touche un
rôle non inférieur à celui du bot répond **400** `50013` (observé), la suppression du rôle géré du bot 403 `50013`
(« Permissions »).

## Bans de guilde

Validateurs et lecteur de query (`ReadListBansQuery`) : `BanValidators` (`Rest/Routes/Bans/BanValidators.cs`) ;
opérations : `FakeDiscordState.Bans.cs` (voir [`state.md`](state.md), « Bans »). La forme du chemin et de la query
est jugée par le pipeline, puis le corps, puis l'accès (portée `AfterValidation`) ; seuls `PUT` et `bulk-ban` ont
un validateur.

| Route | Phase 1 | Phase 2, dans l'ordre |
| --- | --- | --- |
| `GET …/bans` | `limit` 1 à 1000, **1000 par défaut** ; `before`, `after` : Snowflakes | accès à la guilde ; `BAN_MEMBERS` ou `VIEW_AUDIT_LOG` |
| `GET …/bans/{user_id}` | les deux ID | accès ; `BAN_MEMBERS` ou `VIEW_AUDIT_LOG` ; `UnknownBan` (404 `10026` « Unknown Ban ») |
| `PUT …/bans/{user_id}` | corps requis (`50109` s'il est absent) ; `delete_message_seconds` 0 à 604800 ; `delete_message_days` 0 à 7 (déprécié) | accès ; `BAN_MEMBERS` ; `UnknownUser` ; hiérarchie d'un membre ; `MissingPermissions` (le bot, le propriétaire) |
| `DELETE …/bans/{user_id}` | les deux ID ; le corps (un objet vide dans la spec) **n'est pas lu** : NetCord n'en envoie pas | accès ; `BAN_MEMBERS` ; `UnknownBan` |
| `POST …/bulk-ban` | `user_ids` requis (`BASE_TYPE_REQUIRED` si absent ou `null`), 200 au plus et uniques (`BASE_TYPE_MAX_LENGTH`, `BASE_TYPE_ARRAY_UNIQUE`) ; `delete_message_seconds` 0 à 604800 | accès ; `BAN_MEMBERS` et `MANAGE_GUILD` ; `BanFailed` si personne n'a pu être banni |

- Un entier hors bornes donne `NUMBER_TYPE_MIN`/`NUMBER_TYPE_MAX` ; si `delete_message_seconds` et
  `delete_message_days` sont tous deux envoyés, les **secondes l'emportent** (hypothèse : la doc ne dit rien) et
  les deux sont validés. NetCord n'écrit `delete_message_seconds` que s'il est non nul : `{}` est le corps courant.
- La raison est l'en-tête `X-Audit-Log-Reason` (`FakeRestRequest.AuditLogReason`), que le validateur recopie dans
  son payload (`BanUserInput.Reason`, `BulkBanInput.Reason`) ; l'état la stocke sur le ban, et l'entrée du journal
  d'audit porte la même (« Journal d'audit »).
- **Un lot où un échec n'en est pas un** : dans `bulk-ban`, un utilisateur inconnu, protégé (le bot, le
  propriétaire, un membre hors d'atteinte du bot), déjà banni ou cité deux fois va dans `failed_users` **sans erreur HTTP** ; seul « aucun
  utilisateur banni » (liste vide comprise) est une erreur : 500 `500000` « Failed to ban users » (statut
  supposé), rien n'est écrit. `banned_users` et `failed_users` suivent l'ordre de la requête.
- `PUT` d'un utilisateur inconnu : 404 `10013` ; `GET` et `DELETE` d'un utilisateur inconnu : 404 `10026`. Ban du
  propriétaire ou du bot : 403 `50013` pour **tout** appelant (UR-027) ; le ban du bot n'est pas modélisé, il
  laisserait derrière lui son rôle géré et l'installation.

## Invitations

Validateurs : `InviteValidators` (`Rest/Routes/Invites/InviteValidators.cs`) ; opérations :
`FakeDiscordState.Invites.cs` (voir [`state.md`](state.md), « Invitations »). Les trois routes de salon et de
guilde déclarent une portée. Pour les deux routes de salon, le rang 4 la résout, accès compris, **avant** la
forme du corps (`10003`, `50001`, `50013` précèdent tout `50035` du corps) et leur validateur lit `request.Scope.Id` ;
`GET /guilds/{guild_id}/invites` est une sous-ressource de guilde (rang 5 bis), sans validateur. Les deux routes
`/invites/{code}` n'ont pas de portée (la guilde se déduit du code). Les refus du seed d'invitation
(`channel.Invite`, `InviteCode`, `guild.DeleteInvite`) sont des exceptions .NET, sans code Discord : voir
[`state.md`](state.md), « Invitations par le seed ».

| Route | Phase 1 | Phase 2, dans l'ordre |
| --- | --- | --- |
| `GET …/channels/{channel_id}/invites` | rien (ID jugé au pas 2 bis a) | accès et `50013` (portée) ; DM et group DM ⇒ `CannotExecuteInDm` (403 `50003`) ; catégorie ⇒ `CannotExecuteOnChannelType` (400 `50024`) |
| `POST …/channels/{channel_id}/invites` | corps : voir ci-dessous ; **absent ou vide ⇒ les défauts** | accès ; `50013` ; `50003` ; `50024` (catégorie) ; `target_type` sur un salon non vocal ⇒ `50024` ; `target_user_id` inconnu ⇒ `UnknownUser` (404 `10013`) ; `role_ids` ⇒ 403 `50013` |
| `GET /guilds/{guild_id}/invites` | rien (ID jugé au pas 2 bis a) | accès (profil `Denied`) ; `50013` |
| `GET /invites/{code}` | query : `with_counts` (`BOOLEAN_TYPE_CONVERT`), `guild_scheduled_event_id`, `target_channel_id`, `target_message_id` (snowflakes, `NUMBER_TYPE_COERCE`) ; `with_expiration` (NetCord) **ignoré** | `UnknownInvite` (404 `10006`) |
| `DELETE /invites/{code}` | rien (le code est une chaîne quelconque) | `UnknownInvite` ; accès à la guilde de l'invitation (`MissingAccess`, 403 `50001`) ; `50013` |

Corps du `POST` (`CreateGuildInviteRequest`), chaque champ facultatif et nullable (`null` = défaut) :

| Champ | Lecteur | Règle |
| --- | --- | --- |
| `max_age` | `ReadOptionalInteger` | 0 à **5184000** (la spec ; les docs disent 604800 : conflit non tranché, UR-088), défaut 86400 |
| `max_uses` | `ReadOptionalInteger` | 0 à 100, défaut 0 |
| `temporary`, `unique` | `ReadOptionalBoolean` | `BOOLEAN_TYPE_CONVERT` sinon ; défaut faux |
| `target_type` | `ReadEnumeration` (1, 2) | hors énumération ⇒ `ENUM_TYPE_COERCE` ; 1 sans `target_user_id` ⇒ `BASE_TYPE_REQUIRED` sur `target_user_id` ; 2 sans `target_application_id` ⇒ `BASE_TYPE_REQUIRED` sur `target_application_id` (hypothèse : la forme de l'erreur, UR-088) |
| `target_user_id`, `target_application_id` | `TryReadSnowflake` | `NUMBER_TYPE_COERCE` ; l'application n'est ni vérifiée ni rendue |
| `role_ids` (≤ 250), `target_user_ids` (≤ 1000) | `ReadSnowflakeArray` (uniques) ; une chaîne ou `null` passent (la spec les type `string \| array \| null`) ; autre ⇒ `BASE_TYPE_BAD_TYPE` | les `role_ids` d'un tableau sont jugés contre les permissions du bot (« Permissions »), puis gardés avec l'invitation et donnés à qui entre par elle ([`state.md`](state.md), « Invitations par le seed ») ; `target_user_ids` est **validé, puis non stocké** |

- Un corps qui n'est pas un objet : `50035` `MODEL_TYPE_CONVERT` à la racine ; un JSON mal formé : `50109`. Un
  corps **absent** n'est pas une erreur : NetCord n'en envoie pas quand `InviteProperties` est `null`, alors que
  les docs exigent `{}` (hypothèse, à confirmer (UR-088)). Un corps `multipart/form-data` (`target_users_file`) n'est pas
  servi : `50109`.
- Le `X-Audit-Log-Reason` d'une création ou d'une suppression va à l'entrée 40 ou 42 (« Journal d'audit »,
  « Raison »).
- Le code de l'invitation est **dérivé du générateur de Snowflakes** (voir `state.md`), pas d'un `Random`.

## Webhooks

Validateurs : `WebhookResourceValidators` (ressource, suivi d'annonces et champs propres à un webhook entrant) et
`WebhookValidators` (routes à jeton qui portent un message), dans `Rest/Routes/Webhooks/` ; opérations :
`FakeDiscordState.Webhooks.cs` ([`state.md`](state.md), « Webhooks »). Les deux routes `…/channels/{channel_id}/webhooks`
déclarent une portée de salon (accès avant le corps), `GET /guilds/{guild_id}/webhooks` une portée `Denied` comme les
invitations, les trois avec `MANAGE_WEBHOOKS` (« Permissions ») ; `POST /channels/{channel_id}/followers` une portée de
salon sans permission, la sienne étant celle du salon visé ; les routes `/webhooks/…` n'ont pas de portée. Les refus du
tableau sont à confirmer (UR-186 ; suivi et type 2 : UR-246, UR-247) là où aucune source ne les établit ; ceux des fils
relèvent de T27 (« Fils » ; UR-208, et UR-231 pour le `50083`).

| Route | Phase 1 | Phase 2, dans l'ordre |
| --- | --- | --- |
| `GET …/channels/{channel_id}/webhooks` | rien (ID jugé au pas 2 bis a) | accès et `50013` (portée) ; salon privé ⇒ 403 `50003` ; catégorie ⇒ 400 `50024` |
| `POST …/channels/{channel_id}/webhooks` | `name` requis (`BASE_TYPE_REQUIRED`), règles du nom ; `avatar` (`IMAGE_INVALID`) ; `50109` | accès ; `50013` ; `50003` ; `50024` ; 15 webhooks ⇒ 400 `30007` |
| `POST …/channels/{channel_id}/followers` | `webhook_channel_id` requis (`BASE_TYPE_REQUIRED`, `NUMBER_TYPE_COERCE`) ; `50109` | salon suivi : accès (portée) ; privé ⇒ 403 `50003` ; pas d'annonces ⇒ 400 `50024` ; salon visé : `10003`, `50001`, `50013` (`MANAGE_WEBHOOKS`), privé ⇒ `50003`, pas un salon texte ⇒ `50024`, 15 webhooks ⇒ `30007` |
| `GET …/guilds/{guild_id}/webhooks` | rien | accès (`10004`, `50001`) ; `50013` |
| `GET /webhooks/{webhook_id}` | ID (`NUMBER_TYPE_COERCE`) | `10015` ; accès à la guilde du webhook (`50001`) ; type 2 : `50013` |
| `DELETE /webhooks/{webhook_id}` | ID | `10015` ; `50001` ; `50013` |
| `PATCH /webhooks/{webhook_id}` | ID, seul ; puis `name`, `avatar`, `channel_id` | `10015` ; `50001` ; `50013` ; salon visé : `10003` (inconnu), `50001`, `50013`, `50003`, `50024` (catégorie ; type 2 : tout sauf un salon texte), `10003` (d'une autre guilde), `30007` |
| `GET`/`DELETE …/{webhook_token}` | ID | `10015` ; jeton ⇒ 401 `50027` |
| `PATCH …/{webhook_token}` | ID, seul ; puis `name`, `avatar` (`channel_id` ignoré) | `10015` ; `50027` |
| `POST …/{webhook_token}` | ID, `wait`, `thread_id`, `with_components` ; 413 `40005` ; message ; champs du webhook ; vide ⇒ `50006` | `10015` ; `50027` ; `thread_id` avec `thread_name` ⇒ `220002` ; `thread_id` qui n'est pas un fil du salon ⇒ `10003` ; sans `thread_id`, forum ou media sans `thread_name` ⇒ `220001`, autre salon avec `thread_name` ⇒ `220003` ; tags d'un post : `10087`, `40067`. Un fil archivé n'est pas un refus : l'envoi le désarchive |
| `…/{webhook_token}/messages/{message_id}` | ID, `thread_id` ; corps d'un `PATCH` | `10015` ; `50027` ; `thread_id` qui n'est pas un fil du salon ⇒ `10003` ; message absent, ou `thread_id` qui n'est pas son salon (absent pour un message d'un fil) ⇒ `10008` ; puis, à l'édition, message à sondage ⇒ `520003`, fil archivé ⇒ `50083`, pièce inconnue, composants, `50006`. La suppression passe dans un fil archivé |

- **Nom** (`name` d'un webhook, `username` d'un message ; `CheckName`) : 1 à 80 (`BASE_TYPE_BAD_LENGTH`), puis ni
  « clyde » ni « discord », casse ignorée : `USERNAME_INVALID_CONTAINS` « Username cannot contain "x" ». La règle est
  documentée (`webhook.mdx`), la longueur aussi ; le code et le message sont des hypothèses. Les autres règles d'un
  pseudo ne sont pas contrôlées.
- **Champs d'une exécution** (`ReadExecution`) : `avatar_url` ≤ 2048, URL absolue `http` ou `https`
  (`URL_TYPE_INVALID_URL` « Not a well formed URL. »), vide ignorée ; `thread_name` 1-100 ; `applied_tags` ≤ 5 ; `poll`
  lu par `ReadMessage` (`PollValidation.ReadPoll`), comme pour un followup. `attachments`, `embeds`, `allowed_mentions`,
  `components`, `flags` suivent les lecteurs des messages.
- **Type 2** : sans jeton, les routes à jeton répondent `10015`. Son nom (celui de la guilde suivie) n'est pas soumis
  aux règles de nom à la création ; un `PATCH` qui envoie `name` l'est (hypothèses, UR-247).
- **`channel_id: null`** au `PATCH` (nullable dans la spec) : comme absent, rien ne bouge.
- **Une seule clé, deux lecteurs.** `WebhookValidators.ValidateExecute` demande à l'état
  `IsApplicationWebhook(webhook_id)`, seul fait qu'il lit, immuable : pour l'application (followup), `username`,
  `avatar_url`, `thread_name` et `applied_tags` sont lus par leur type seulement, puis ignorés ; pour un webhook entrant
  ils sont bornés. Les handlers de `WebhookRoutes` choisissent l'opération d'état sur le même fait.
- Un `PATCH /webhooks/…` d'un webhook inconnu dont le corps est invalide répond `50035` : la phase 1 passe avant.
- `@original` sur un webhook entrant ⇒ `10008` (hypothèse). Les routes de la ressource appelées avec l'ID de
  l'application ⇒ `10015` (hypothèse).

## Recherche de membres

`GET /guilds/{guild_id}/members/search` et `POST /guilds/{guild_id}/members-search`. La première est la
route de la spec (préfixe du pseudo ou du nom, par ID croissant :
`MemberValidators.ReadSearchMembersQuery`, `FakeDiscordState.SearchGuildMembers`, voir le tableau des membres
plus haut). La
seconde est **hors spec** : NetCord l'appelle (`GuildUsersSearchPaginationProperties`), et les règles ci-dessous
sont des hypothèses (UR-028). `MemberSearchValidators.ValidateSearch` rend un `SearchMembersInput` :

- ID de la guilde (pipeline), puis le corps (`50109`/`MODEL_TYPE_CONVERT`), puis `and_query` et `or_query` (objets,
  `MODEL_TYPE_CONVERT` sinon), `limit` (1 à 1000, **25 par défaut**), `before` et `after`.
- Chaque côté (`and_query`, `or_query`) est un objet de termes, chacun un objet à clé : `user_id.or_query`
  (tableau de Snowflakes), `usernames.or_query` (tableau de chaînes), `role_ids.or_query` et `role_ids.and_query`
  (tableaux de Snowflakes), `guild_joined_at.range`, et `safety_signals` (plages `communication_disabled_until`
  et `unusual_dm_activity_until`, booléens `unusual_account_activity` et `automod_quarantined_username`). Une clé
  inconnue est **ignorée**. Une plage `{ "range": { "gte", "lte" } }` est **une** condition dont les bornes se combinent en
  ET ; ses bornes sont des entiers 64 bits (millisecondes Unix), lus avec `BIGINT_TYPE_COERCE` « Value "x" is
  not int64. », jamais par `ReadOptionalInteger`.
- Un membre correspond s'il remplit **toutes** les conditions de `and_query` et **au moins une** de `or_query` ;
  un côté vide ne contraint pas.
- Un curseur est `{ "guild_joined_at": ms, "user_id": id }`, les deux requis (`BASE_TYPE_REQUIRED`). Si `before` et
  `after` sont envoyés, `before` l'emporte. Refus d'état : accès à la guilde seulement (`10004`, `50001`).

## Commandes d'application

Validateurs : `CommandValidators` (`Rest/Routes/Commands/CommandValidators.cs`) ; opérations :
`FakeDiscordState.Commands.cs` et `CommandRules` (voir [`state.md`](state.md), « Commandes d'application »). Les
routes globales (`/applications/{application_id}/commands…`) et de guilde (`…/guilds/{guild_id}/commands…`)
partagent leurs validateurs : `guild_id` et `command_id` ne sont lus que si le chemin les contient. Ces routes
**n'ont pas de portée** : la forme est jugée avant l'accès (E5), donc un `50035` précède `50001`.

**Ordre de phase 1** de `POST` et de chaque entrée de `PUT` : ID du chemin (`NUMBER_TYPE_COERCE`, réunis) ; corps
(`50109`, `MODEL_TYPE_CONVERT` à la racine) ; puis les champs, dans l'ordre :

1. `id` d'une entrée de `PUT` (Snowflake facultatif) ;
2. **`type`** : `1`, `2` ou `3` en guilde, `1` à `4` en global ; sinon `BASE_TYPE_CHOICES` sur `type`
   (« Value must be one of (1, 2, 3). ») et **la lecture s'arrête là** (aucun autre champ n'est lu) ;
3. `name` : requis (`BASE_TYPE_REQUIRED`), chaîne (`BASE_TYPE_BAD_TYPE`), 1 à 32 (`BASE_TYPE_BAD_LENGTH`), puis le
   motif du type (`STRING_TYPE_REGEX` « String value did not match validation regex. ») ;
4. `name_localizations`, puis `description` (requise pour un slash et un point d'entrée, 1 à 100 ; ignorée pour
   un menu contextuel), puis `description_localizations` ;
5. `options` (slash seulement), `default_member_permissions` (chaîne ou entier : `BIGINT_TYPE_COERCE`, puis
   `NUMBER_TYPE_MAX` « int value should be less than or equal to 18014398509481983. »), `dm_permission`,
   `contexts` (`(0, 1, 2)`), `integration_types` (`(0, 1)`), `nsfw`, `handler` (`(1, 2)`) ;
6. **la taille**, en dernier, une fois toutes les parties lues, et seulement si le type, le nom et la description
   sont utilisables : `CommandRules.SizeOf` au-delà de 8000 ⇒ `APPLICATION_COMMAND_TOO_LARGE` « Command exceeds
   maximum size (8000) » à la racine de la commande (`DiscordError.AddCommandTooLarge`, jamais réécrit à la main).

`contexts` et `integration_types` : tableaux non vides (`BASE_TYPE_BAD_LENGTH` « Must be between 1 and 3 in
length. » / « … 1 and 2 … »), d'entiers de la liste, sans doublon (`BASE_TYPE_ARRAY_UNIQUE`).

**`PUT`** : racine tableau (`null` = liste vide ; autre chose : `BASE_TYPE_BAD_TYPE`), 130 entrées au plus
(`BASE_TYPE_MAX_LENGTH` « Must be 130 or fewer in length. » à la racine) ; **chaque entrée se lit sous
`errors.Scope("<indice>")`** : `N.name`, `N.options.0.name`, et la taille en `N._errors` ; une entrée qui n'est
pas un objet : `MODEL_TYPE_CONVERT` ; deux entrées de même (type, nom) : `N.name`
`APPLICATION_COMMAND_NAME_ALREADY_EXISTS` « A command with that name already exists. » ; deux `id` identiques :
`N.id` `BASE_TYPE_ARRAY_UNIQUE`.

**`PATCH`** : tous les champs facultatifs ; le type de la commande n'est pas connu à ce stade, donc seules les
bornes de la spec sont jugées (`name` 1 à 32, `description` 100 au plus). `null` efface ce qui peut l'être
(localisations, `options`, `default_member_permissions`).

**Options** (`ReadOptions`, `ReadOption`), erreurs à `options.N.…` (récursivement dans les sous-commandes) :

| Cas | Erreur |
| --- | --- |
| type d'option hors liste (1 à 11 ; dans un groupe `(1,)` ; dans une sous-commande, les types de valeur) | `BASE_TYPE_CHOICES` sur `type` |
| nom : requis, 1 à 32, motif sans majuscule | `BASE_TYPE_REQUIRED`, `BASE_TYPE_BAD_LENGTH`, `STRING_TYPE_REGEX` |
| description requise, 1 à 100 | `BASE_TYPE_REQUIRED`, `BASE_TYPE_BAD_LENGTH` |
| plus de 25 options ou 25 choix | `BASE_TYPE_MAX_LENGTH` |
| nom d'option répété | `name` : `APPLICATION_COMMAND_OPTIONS_NAME_ALREADY_EXISTS` « Option names must be unique within a command. » |
| option requise après une facultative | `required` : `APPLICATION_COMMAND_OPTIONS_REQUIRED_INVALID_ORDER` « Required options must be listed before optional options. » |
| sous-commandes mêlées à des options de valeur | `options` : `APPLICATION_COMMAND_OPTIONS_TYPE_INVALID` « Subcommands and subcommand groups cannot be mixed with other options. » |
| `autocomplete` avec des `choices` | `autocomplete` : `APPLICATION_COMMAND_OPTIONS_AUTOCOMPLETE_CHOICES` « Autocomplete may not be enabled on an option that has choices. » |
| `min_value`, `max_value`, `value` d'un choix numérique | entier 53 bits pour INTEGER (`NUMBER_TYPE_COERCE` « … is not int. », `NUMBER_TYPE_MAX` « int value should be between -9007199254740991 and 9007199254740991. »), nombre fini pour NUMBER (« … is not float. ») ; `min_value` > `max_value` : `max_value` `NUMBER_TYPE_MIN` |
| `min_length` 0 à 6000, `max_length` 1 à 6000 | `NUMBER_TYPE_MIN`/`NUMBER_TYPE_MAX` ; `min_length` > `max_length` : `max_length` `NUMBER_TYPE_MIN` |
| `channel_types` | `BASE_TYPE_CHOICES` (types de la spec et 16 : `FormValidation.CommandChannelTypes`, **sans** 6 ni 21 de l'énumération observée du `type` d'un salon, hypothèse non alignée), `BASE_TYPE_ARRAY_UNIQUE` |
| `file_types` (option `ATTACHMENT`) | `FormValidation.ReadFileTypes`, la règle d'un téléversement d'un modal (« Lecteurs communs »), à `options.N.file_types[.I]`, sous-commande et groupe compris (`options.N.options.M.…`) |

Une option ne garde que les champs de son type ; les champs propres à un autre type ne sont pas lus. Les codes du
`file_types` d'une commande et la casse des noms de groupe sont des hypothèses (UR-234). La commande garde et rend les
extensions en minuscules (documenté, `reference.mdx`, « File Type Filtering »).

**Localisations** (`ReadLocalizations`) : un objet (`MODEL_TYPE_CONVERT` sinon) dont chaque clé est l'une des
locales de `reference.mdx` (`BASE_TYPE_CHOICES` à `name_localizations.<clé>` sinon, la liste **sans guillemets**,
exception à `FormatChoices`), chaque valeur une chaîne (`BASE_TYPE_BAD_TYPE`) de 1 à 32 (noms) ou 1 à 100
(descriptions, noms de choix). Un objet vide vaut « aucune » ; les entrées sont triées par locale, ce qui rend deux
dictionnaires identiques égaux quel que soit leur ordre d'écriture. `description_localizations` est validé puis
ignoré pour un menu contextuel.

**Lecture des localisations** : `CommandValidators.ValidateList` lit `with_localizations` (`ReadQueryBoolean`) et la
locale de la requête (`FakeRestRequest.Locale` : `X-Discord-Locale`, sinon `Accept-Language`) dans un
`CommandListRequest` ; sans `with_localizations`, la liste écrit `name_localized` et `description_localized` dans
la locale demandée (comparaison sans casse) quand le champ en a une, et **aucun** dictionnaire ; toute autre
route, et la liste avec `with_localizations=true`, écrit les dictionnaires et aucun `*_localized`
(`CommandLocalization`).

**Phase 2** : accès (`CheckCommandScope` : `MissingAccess` si l'application n'est pas celle du bot ; pour une
guilde inconnue ou où l'application n'est pas installée, `50001`), puis, par opération :

| Opération | Refus, dans l'ordre |
| --- | --- |
| lecture, suppression | `UnknownApplicationCommand` (404 `10063` « Unknown application command ») |
| `POST` | une commande de même (type, nom) existe : 200, remplacée si la définition diffère (sinon aucun fait), **sans** contrôle de limite ; sinon `MaxApplicationCommands` (400 `30032` « Maximum number of application commands reached »), puis `MaxDailyApplicationCommandCreates` (400 `30034` « Maximum number of daily application command creates has been reached (200) ») |
| `PATCH` | `10063` ; `InvalidCommandName` (`name` `STRING_TYPE_REGEX`) ; `DuplicateCommandName` (`name` `APPLICATION_COMMAND_NAME_ALREADY_EXISTS`) ; `InvalidCommandDescription` (`description` `BASE_TYPE_BAD_LENGTH` « Must be between 1 and 100 in length. ») ; `CommandTooLarge` (`APPLICATION_COMMAND_TOO_LARGE`, racine) |
| `PUT` | `MaxApplicationCommands` pour un type dont la liste dépasse sa limite ; `MaxDailyApplicationCommandCreates` si les **créations** dépasseraient la limite ; rien n'est écrit en cas de refus |
| `PUT …/permissions` | 403 `20001` « Bots cannot use this endpoint » (jeton Bearer exigé) après la forme des ID |

Les codes de champ non documentés par Discord (`STRING_TYPE_REGEX`, `APPLICATION_COMMAND_*`), les statuts de
`30032` et de `30034` et la fenêtre de 24 h sont des hypothèses (UR-048, UR-051).

## Messages : sondage, forward, limites d'envoi

`POST /channels/{channel_id}/messages` (`MessageValidators.ValidateCreate`) lit, dans cet ordre, `content`, `tts`,
`flags`, `nonce`/`enforce_nonce`, `embeds`, `allowed_mentions`, `message_reference`, `attachments`, `sticker_ids`,
`components`, puis `poll` ; toutes les erreurs de champ vont dans **un** `50035` (coupure par une conversion
comprise), puis `50006` si rien n'est à envoyer. Le corps passe d'abord par `MessageFormReaders.TryReadBody`
(limites de taille, ci-dessous). `PATCH …/messages/{message_id}` ne lit pas `poll` ni `message_reference` : un champ
que le schéma `MessageEditRequestPartial` n'a pas est ignoré, comme toute clé inconnue.

La **réponse** (`message_reference` de type 0) est jugée ensuite par l'état (phase 2), sur la cible dans le salon :

| Cible | Refus |
| --- | --- |
| absente du salon | 400 `50035` `message_reference` `MESSAGE_REFERENCE_UNKNOWN_MESSAGE` « Unknown message » ; avec `fail_if_not_exists: false`, message ordinaire sans référence |
| message système (type hors 0, 19, 20, 23) | 400 `50035` `message_reference` `REPLIES_CANNOT_REPLY_TO_SYSTEM_MESSAGE` « Cannot reply to a system message », quel que soit `fail_if_not_exists` (type 6 observé, UR-153 ; les autres types et `fail_if_not_exists` extrapolés) |

Les réponses d'interaction, les followups et les webhooks ne lisent pas `message_reference` : ce refus n'existe que
sur cette route et dans le seed (`ReplyTo`).

### `poll` (`PollValidation.ReadPoll`)

Le schéma est `PollCreateRequest`. Chemins d'erreur sous `poll` ; les valeurs par défaut sont celles de la spec.

| Champ | Règle | Erreur |
| --- | --- | --- |
| `poll` | objet ; `null` = absent | `MODEL_TYPE_CONVERT` à `poll` |
| `question` | requis, objet | `BASE_TYPE_REQUIRED` (absent, `null`) ; `MODEL_TYPE_CONVERT` |
| `question.text` | requis, 1 à 300 caractères ; `emoji` lu et ignoré (« only `text` is supported ») | `BASE_TYPE_REQUIRED`, `BASE_TYPE_BAD_TYPE`, `BASE_TYPE_BAD_LENGTH` « Must be between 1 and 300 in length. » |
| `answers` | requis, tableau de 1 à 10 | `BASE_TYPE_REQUIRED` ; `BASE_TYPE_BAD_TYPE` ; `BASE_TYPE_BAD_LENGTH` « Must be between 1 and 10 in length. » |
| `answers.N` | objet | `MODEL_TYPE_CONVERT` |
| `answers.N.poll_media` | requis, objet | `BASE_TYPE_REQUIRED` ; `MODEL_TYPE_CONVERT` |
| `answers.N.poll_media.text` | 1 à **55** caractères ; au moins un de `text` et `emoji` | `BASE_TYPE_BAD_LENGTH` « Must be between 1 and 55 in length. » ; `BASE_TYPE_REQUIRED` sur `text` quand ni l'un ni l'autre |
| `answers.N.poll_media.emoji` | objet `{id, name, animated}` : `id` snowflake ou `null`, `name` au plus 32, `animated` booléen ; **non cherché** dans une table d'emojis | `NUMBER_TYPE_COERCE`, `BASE_TYPE_MAX_LENGTH`, `BOOLEAN_TYPE_CONVERT` |
| `duration` | entier 1 à 768 (heures), 24 par défaut | `NUMBER_TYPE_COERCE`, `NUMBER_TYPE_MIN`, `NUMBER_TYPE_MAX` (`ReadOptionalInteger`) |
| `allow_multiselect` | booléen, `false` par défaut | `BOOLEAN_TYPE_CONVERT` |
| `layout_type` | énumération `PollLayoutTypes` : `1` seulement, `1` par défaut (`ReadEnumeration`) | `NUMBER_TYPE_COERCE`, `ENUM_TYPE_COERCE` |

Un message qui n'a qu'un `poll` n'est pas vide (`50006`) ; un `poll` invalide n'est pas compté. Le validateur rend un
`PollInput` détaché ; l'état lui donne les `answer_id` (1, 2, … dans l'ordre) et l'`expiry` (instant de la création
+ `duration` heures, sur l'horloge du fake) : [`state.md`](state.md), « Messages, pins et réactions ».

### Forward (`message_reference.type` 1, `ReadReference`)

`type` vaut `0` (réponse, défaut) ou `1` (forward) ; toute autre valeur est `BASE_TYPE_CHOICES` « Value must be
one of (0, 1). » (forme **hypothèse** ; `allowed_mentions.parse`, observé, rend `ENUM_TYPE_COERCE`, ce qui
n'est pas reporté ici). La spec n'énumère que `DEFAULT`
(`MessageReferenceType`) : `message.mdx` fait foi pour `FORWARD`. Un forward exige `channel_id`
(`message.mdx` : « Required fields: `type`, `message_id`, `channel_id` ») : absent ou `null` ⇒ `BASE_TYPE_REQUIRED` à
`message_reference.channel_id`. `fail_if_not_exists` et `guild_id` sont lus et ignorés. Un forward n'est jamais
vide (`50006`) : « when forwarding a message, only `message_reference` is required ».

Refus de l'**état** (`FakeDiscordState.ResolveForward`, dans cet ordre, rien n'est écrit) :

| Cas | Refus |
| --- | --- |
| salon source inconnu, ou d'une guilde dont le bot n'est pas membre | 404 `10003`, 403 `50001` (accès au salon, comme partout) |
| message absent du salon nommé | 400 `50035` `message_reference` `MESSAGE_REFERENCE_UNKNOWN_MESSAGE`, **même avec `fail_if_not_exists: false`** (un forward sans message serait vide) |
| type du message hors 0, 19, 20, 23, ou message à `poll` (`message.mdx`, « Message Reference Types ») | 400 `50021` (**hypothèse**) |
| application sans l'intent `MESSAGE_CONTENT` et message que le bot ne peut pas lire (`MessageContentAccess.CanRead`) | 403 `160014` « You cannot forward a message whose content you cannot read » (`message.mdx` ; statut et ordre : **hypothèses**) |

Le dernier contrôle ne vise que l'appelant `StateCaller.Bot` : un forward fait par le seed au nom d'un tiers passe.

### Limites d'envoi (`MessageFormReaders.TryReadBody`)

Avant toute lecture du JSON, donc avant tout `50035`, `50109` et `50006` de la requête : un corps de plus de
`MaxRequestSize` (25 Mio, `message.mdx`, « Limitations ») ou un fichier `files[n]` de plus de `MaxFileSize` (20 Mio,
`reference.mdx`, « Uploading Files » : limite par fichier du défaut de **tous** les utilisateurs ; Nitro et paliers de
boost ne sont pas modélisés) ⇒ 413 `40005` « Request entity too large. Try sending something smaller in size » (`DiscordError.RequestEntityTooLarge`).
Le code et son texte sont ceux de la table `opcodes-and-status-codes.mdx` ; le statut 413 et un message réel plus
court sont des **hypothèses** (UR-106). Le lecteur est
partagé : le callback d'interaction et les routes à jeton appliquent les mêmes bornes. Sur `POST …/messages`, la
portée est résolue avant le validateur : un salon inconnu avec un corps trop gros rend `10003`, pas `413`
(**observé** le 2026-12-27, UR-159, en JSON et en multipart au-delà de 25 Mio ; la borne de 20 Mio par fichier :
extrapolation).

`Content-Type: application/x-www-form-urlencoded` (accepté par la spec pour ces routes) n'est **pas** lu : NetCord
n'envoie jamais ce type (`IMessageProperties.Serialize` écrit du JSON ou du `multipart/form-data`) ; un tel corps est
refusé `50109` comme tout corps qui n'est pas du JSON (Discord : `50035` « invalid Content-Type »).

### Hypothèses de ce lot

| Règle | Source | Point |
| --- | --- | --- |
| 55 caractères au plus par réponse de sondage (la spec dit 300 pour `PollMedia`) | `poll.mdx` contre `openapi.json` | UR-104 |
| `BASE_TYPE_REQUIRED` pour `question.text` et pour une réponse sans texte ni emoji ; un emoji `{}` (ni `id` ni `name`) n'est pas un emoji | spec muette (`text` nullable) | UR-104 |
| un `poll` envoyé à l'édition d'un message sans sondage est ignoré, sauf quand l'édition par jeton complète une réponse différée ; un message à sondage ne se modifie pas (`520003`, « Sondages ») | `poll.mdx` | UR-104, UR-233 |
| forward : `50021` pour un message non transférable ; `10003`/`50001` pour le salon source ; `50035` pour un message absent même si `fail_if_not_exists` est faux ; contenu propre conservé à côté du snapshot | docs muettes | UR-105 |
| forward illisible : statut 403 de `160014`, jugé après l'accès au salon source, l'existence du message et son type | statut et ordre non documentés | UR-128 |
| forward d'un forward : le snapshot copie les champs propres du forward (contenu, pièces…), sans snapshot imbriqué (profondeur 1) | `message.mdx` (« limit the depth of nesting to 1 ») | UR-105 |
| `attachment://x` sans pièce `x` laissé tel quel | docs muettes | UR-107 |
| `413` pour `40005`, 20 Mio par fichier, 25 Mio par requête ; contrôle avant tout `50035` ; message du fake = texte de la table des codes | statut et message réel non documentés | UR-106 |

## Messages : stickers (`sticker_ids`)

**À l'envoi** (`POST …/messages` seul : les callbacks, followups et webhooks n'ont pas ce champ, qui y est ignoré). La
phase 1 lit un tableau de 0 à 3 snowflakes (`BASE_TYPE_MAX_LENGTH` au-delà, pas d'unicité exigée) ; une liste non
vide suffit à éviter `50006`. L'état juge ensuite chaque ID (`FakeDiscordState.ResolveMessageStickers`) et refuse la
requête entière par **400 `50081`** « Invalid sticker sent » (`DiscordError.InvalidStickerSent`), sans rien écrire.

Rang du refus : `10003`/`50001` (portée), `50035`/`50006` du corps, `50008` (salon sans chat), nonce imposé
(`enforce_nonce` : le message existant est rendu sans rien juger), référence (réponse ou forward), puis `50081`.

La règle vaut pour un message **du bot**, le seul auteur d'une requête. Le seed admet pour un autre auteur tout
sticker `available` du fake ([`state.md`](state.md), « Stickers d'un message seedé »).

**À l'édition** (`PATCH …/messages/{id}`). Le schéma `MessageEditRequestPartial` porte `sticker_ids` (1521 au plus),
mais les paramètres d'Edit Message (`message.mdx`) n'en ont pas ; la seule mention est la remise à `[]` avant
`IS_COMPONENTS_V2`. Donc une édition n'ajoute ni ne remplace aucun sticker :

| `sticker_ids` envoyé | Réponse |
| --- | --- |
| absent | les stickers restent |
| `[]` ou `null` | ils sont retirés (`50006` si le message n'a plus rien) |
| la liste du message (mêmes IDs, même ordre ; comparée à la copie du message, un sticker supprimé depuis compte) | acceptée, sans effet sur les stickers |
| toute autre liste non vide (autres IDs, autre ordre, ID en plus ou en moins, message sans sticker) | **400 `50080`** « Cannot edit stickers within a message » (`DiscordError.CannotEditStickers`), rien n'est écrit |

Envoyer le champ est une édition de l'auteur, même avec sa propre liste : un autre reçoit `50005`, jugé avant `50080`. Rang avec les champs
hérités d'un message V2 : « Champs hérités d'un message V2 », plus haut.

| Règle | Source | Statut |
| --- | --- | --- |
| utilisable par le bot = sticker de la guilde du salon | « stickers in the server » (`message.mdx`, Create Message) | documenté |
| code et texte de `50081` | `opcodes-and-status-codes.mdx` | documenté ; son emploi et le statut 400 : hypothèses |
| ID inconnu, autre guilde, non `available`, DM et group DM ⇒ `50081` | docs muettes (`10060`, `50600` non retenus) | hypothèse (UR-179) |
| un ID répété reste répété | spec sans `uniqueItems` | hypothèse (UR-179) |
| rang après la référence | docs muettes | hypothèse (UR-179) |
| code et texte de `50080` | `opcodes-and-status-codes.mdx` | documenté ; son emploi et le statut 400 : hypothèses (UR-180) |
| édition : `[]`/`null` retire | `message.mdx`, Edit Message et Components V2 | hypothèse (UR-180) |
| même liste acceptée ; `50080` après `50005` | docs muettes | hypothèse (UR-180) |

## Messages : règles observées sur Discord (UR-011)

Observations des 2026-12-06 et 2026-12-19 ; elles l'emportent sur les docs (UR-061). Les messages sont ceux du
fake, mot pour mot.

### `allowed_mentions` (`MessageFormReaders.ReadAllowedMentions`)

Lecteur unique des routes de messages, du callback d'interaction et des routes à jeton. Absent ou `null` ⇒ défaut du
message écrit ([`state.md`](state.md), « Mentions par défaut ») ; `{}` ⇒ aucune mention.

| Cas | Refus `50035` |
| --- | --- |
| `parse` contient `users` **et** `users` n'est pas vide | à `allowed_mentions` : `MESSAGE_ALLOWED_MENTIONS_PARSE_EXCLUSIVE` « parse:["users"] and users: [ids...] are mutually exclusive. » |
| `parse` contient `roles` **et** `roles` n'est pas vide | à `allowed_mentions` : même code, « parse:["roles"] and roles: [ids...] are mutually exclusive. » ; les deux cas réunis donnent deux erreurs |
| valeur inconnue dans `parse` | à `allowed_mentions.parse.N` : `ENUM_TYPE_COERCE` « Value "x" is not a valid enum value. » (une valeur qui n'est pas une chaîne est citée en JSON brut) ; conversion, elle coupe les contraintes |

### URL d'un embed (`EmbedValidation.CheckUrl`)

Champs : `url`, `footer.icon_url`, `author.url`, `author.icon_url`, `image.url`, `thumbnail.url`. Schémas admis :
`http` et `https`, plus `attachment` pour les quatre images (`footer.icon_url`, `author.icon_url`, `image.url`,
`thumbnail.url`). Le schéma cité est ce qui précède le premier `:`, toute la chaîne s'il n'y en a pas.

| Cas | Erreurs au champ, dans l'ordre |
| --- | --- |
| lien (`url`, `author.url`), schéma non admis, URL bien formée ou non (`x`, `ftp://…`, `attachment://…`) | `URL_TYPE_INVALID_SCHEME` « Scheme "x" is not supported. Scheme must be one of ('http', 'https'). », puis `URL_TYPE_INVALID_URL` « Not a well formed URL. » |
| image (les quatre autres champs), pas de `scheme://` bien formé (`x`, `/a/b`, `data:x`) | `URL_TYPE_INVALID_URL` seul |
| image, URL `scheme://…` bien formée d'un autre schéma (`ftp://…`) | `URL_TYPE_INVALID_SCHEME` seul (**hypothèse**) |
| schéma admis, URL mal formée (`https://`), lien ou image | `URL_TYPE_INVALID_URL` seul |

La liste citée reste `('http', 'https')` sur les champs d'image. Les URL des composants gardent leurs propres règles
(« Composants des messages »).

### `content` (`MessageFormReaders.ReadContent`)

Lecteur unique du `content` : envoi, édition, callback d'interaction, routes à jeton. La longueur (2000) est
contrôlée ensuite, sur le texte.

| Valeur | Résultat |
| --- | --- |
| chaîne, `null`, absent | comme `ReadNullableString` |
| nombre | converti : le texte tel qu'envoyé (`123` ⇒ `"123"`, `1.50` ⇒ `"1.50"`) |
| tableau | `50035` `content` : `STRING_TYPE_CONVERT` « Could not interpret "[]" as string. » (le JSON tel qu'envoyé) ; conversion, elle coupe les contraintes |
| booléen, objet | `BASE_TYPE_BAD_TYPE` « Value must be of type string. » (non observé) |

### Autres règles

| Règle | Où | Réponse |
| --- | --- | --- |
| `messages` de `bulk-delete` qui répète un ID | `MessageValidators.ValidateBulkDelete` (`ReadSnowflakeArray` avec `unique: false`) | à `messages.N` (`N` = indice de chaque répétition) : `SET_TYPE_ALREADY_CONTAINS_VALUE` « The set already contains this value » ; les autres tableaux uniques gardent `BASE_TYPE_ARRAY_UNIQUE` |
| édition qui conserve un `attachments[].id` que le message n'a pas | état (phase 2), `DiscordError.AttachmentNotFound` | à `attachments.N` (`data.attachments.N` au callback 7) : `ATTACHMENT_NOT_FOUND` « Attachment data not found » ([`state.md`](state.md), « Pièces conservées par une édition ») |
| `GET …/messages` avec plusieurs curseurs | `MessageValidators.ReadWindow` | pas d'erreur : `around`, sinon `after`, sinon `before` |
| `nonce` | `MessageValidators.ReadNonce` | rendu dans le type JSON reçu (nombre ou chaîne), en REST et dans `MESSAGE_CREATE` ; NetCord lit les deux comme une chaîne |
| doublon `enforce_nonce` | état (`CreateMessage`) | le premier message, avec le `nonce` **tel qu'envoyé la seconde fois** (`456` puis `"456"` ⇒ `"456"`) ; rien n'est écrit ni dispatché, le message stocké garde le sien |
| `crosspost` hors d'un salon d'annonces (salon de guilde) | état (`CrosspostMessage`, après `10003`/`50001`/`10008`) | 403 `50001` « Missing Access » (`MissingAccess`) ; la cause est le type de salon |
| `crosspost` dans un DM | état | 403 `50003` |
| `bulk-delete` dans un DM | état (le type du salon avant les messages) | 403 `50003` « Cannot execute action on a DM channel » |
| `DELETE` dans un DM du message de l'autre partie | état | 403 `50003` |
| `DELETE` d'un message système non supprimable (types 1 à 5 et 21) | état puis route (`MessageRoutes.DeleteMessage`), après le `50003` | 403 `50021` « Cannot execute action on a system message » (le pin et le forward gardent 400) |
| `bulk-delete` qui cite un message système non supprimable | état | 204 ; il est conservé, les autres sont supprimés |
| `PATCH` du contenu du message d'un autre auteur | état | 403 `50005` « Cannot edit a message authored by another user » |
| envoi dans une catégorie, un forum ou un media | état | 400 `50008` « Cannot send messages in a non-text channel » (`40058` n'est plus produit) |
| `GET …/messages` d'une catégorie, d'un forum ou d'un media | état | 200 `[]` |
| `bulk-delete` dans une catégorie, un forum ou un media | état | 204 ; aucun ID n'y désigne un message, rien n'est publié |
| second `crosspost` | état | 400 `40033` « This message has already been crossposted. » |

### Limite : envoi préalable (`uploaded_filename`)

`MessageFormReaders.ReadAttachmentMetadata` ne reconnaît un nouveau fichier que par la part `files[n]` dont `n` est
son `id`. Une entrée qui décrit un fichier déjà envoyé à un stockage (`uploaded_filename`, sans `files[n]` ;
`GoogleCloudPlatformAttachmentProperties` de NetCord, `id` = sa position) est donc lue comme une pièce à
**conserver** : une édition la refuse (`ATTACHMENT_NOT_FOUND`) si le message n'a pas cet `id`, alors qu'elle
demande un nouvel envoi ; une création l'ignore. La route qui délivre ces noms
(`POST /channels/{channel_id}/attachments`) n'est pas simulée.

### Observé, extrapolé, à confirmer

| Règle | Observé | Extrapolé ou hypothèse |
| --- | --- | --- |
| mentions exclusives | `users`, à la création (1.c) | `roles` ; callback, routes à jeton, édition |
| `parse.N` | valeur inconnue (1.d) | valeur non chaîne |
| URL d'embed | `embeds.0.url` = `"x"` (1.e) et en `ftp://` (UR-129) : deux erreurs ; `embeds.0.image.url` = `"x"` : `URL_TYPE_INVALID_URL` seul (UR-129) | `author.url` comme `url` ; miniature et icônes comme `image.url` ; image en `ftp://` ; les autres schémas |
| `content` | à l'édition d'un message de salon : `123` converti, `[]` ⇒ `STRING_TYPE_CONVERT` (10) | envoi, callback, routes à jeton ; autres nombres, tableaux non vides ; booléen et objet (10.c ouvert, MP-UR011D) |
| doublon de `bulk-delete` | un doublon (2.a) | plusieurs répétitions |
| `ATTACHMENT_NOT_FOUND` | édition d'un message de salon (4.d) | callback 7, routes à jeton ; place après `50005` et avant composants et `50006` ; premier ID fautif seul |
| `before` + `after` | 200, `after` l'emporte (**observé** le 2026-12-27, UR-011, étape 7 : `after` seul, messages les plus proches du curseur) | `around` avant les deux |
| `nonce` | nombre rendu en nombre (8) ; chaîne rendue en chaîne, et `enforce_nonce` comparant le texte, `456` puis `"456"` rendant le premier message avec `"456"` (UR-129) | l'ordre inverse (`"456"` puis `456`) ; aucun dispatch au doublon |
| salons sans discussion | envoi en forum (9.f), liste d'une catégorie et d'un forum (9.h, 9.i), `bulk-delete` en catégorie (9.j) | media (UR-108) ; `bulk-delete` en forum et media |
| `40033` | statut et texte (9.m) | — |
| `50021` à la suppression | `DELETE` du message de départ d'un fil (type 21) : 403 ; `bulk-delete` : 204, il est conservé (UR-023, 1 et 3) | types 1 à 5 ; `bulk-delete` fait de seuls messages système ; `50003` avant `50021` (UR-023, 2) |
| `crosspost` hors d'annonces | 403 `50001` sur un salon texte (3), le même bot crossposte dans un salon d'annonces (9.l) | les autres types à messages (voix, stage) ; ordre `10008` puis type ; `50003` en DM, non observé |
| `50003`, `50005` | `bulk-delete` en DM, type jugé avant les messages (2.c) ; `DELETE` en DM du message de l'autre partie (6) ; édition en DM du message d'un autre (4.a) | group DM ; `50005` dans un salon de guilde |

## Réactions : `10014` (emoji), `30010`, `type`

Validateurs : `ReactionValidators` (`Routes/Reactions/`). Opérations : `FakeDiscordState.Reactions.cs`
([`state.md`](state.md), « Messages, pins et réactions »). Les routes de réactions déclarent la portée du
salon. Leurs permissions sont dans « Permissions » ; leur rang est dit ci-dessous.

### Ordre

1. Les ID du chemin (**un** `50035`), puis, pour un chemin valide, la query (`type`, `after`, `limit` :
   `ReactionValidators.ReadWindow`, **un** `50035`) (pas 2 bis a).
2. Le salon, l'accès et la permission de la route : `10003`, `50001`, `50013` (portée, puis l'opération d'état).
3. Le message : `10008`, par l'opération d'état.
4. La forme du segment `emoji_name`, par la même opération. Les validateurs la passent telle quelle à l'état
   (`ReactionEmoji?`, `null` quand le segment n'est pas un emoji), qui rend `StateFailureKind.UnknownEmoji`
   avant tout contrôle de l'utilisateur ou de la limite des 20.
5. Au `PUT` seulement, et seulement si le message n'a pas encore de réaction avec cet emoji, dans l'ordre : un
   `name:id` qui n'existe pas, ou que le bot ne peut pas utiliser, rend le même `StateFailureKind.UnknownEmoji` ;
   puis `ADD_REACTIONS` et, pour l'emoji d'une autre guilde que celle du salon, `USE_EXTERNAL_EMOJIS`
   (`50013`) ; puis la limite des 20 ([`state.md`](state.md), « Réactions avec un emoji personnalisé »). Le `GET`
   et les `DELETE` ne cherchent pas l'emoji : un `name:id` inconnu y est une réaction absente (`[]`, 204).

L'ordre message puis emoji est observé sur les cinq routes qui nomment un emoji (UR-014). La phase 1 ne jugeant
plus l'emoji, une règle `Intercept` armée sur une route de réactions est consommée par une requête dont l'emoji n'en
est pas un.

Sur ces cinq routes (`PUT …/@me`, les trois `DELETE` et le `GET`), `StateFailureKind.UnknownEmoji` rend **400**
`10014` « Unknown Emoji » (`DiscordError.UnknownReactionEmoji()`, choisi par `ReactionRoutes.ToError` ; observé,
UR-014). `FromStateFailure` rend le 404 `DiscordError.UnknownEmoji()`, réservé aux ressources d'emojis.

**Ce qui est un emoji** (`ReactionEmoji.TryParse`, `State/Reactions.cs`, partagé avec le seed) :

- avec `:`, un emoji personnalisé `name:id` : nom de 1 à 32 caractères parmi `A-Z a-z 0-9 _`, ID décimal non nul ;
  `TryParse` ne juge que la forme (l'existence est le pas 5 de l'« Ordre ») ;
- sinon un emoji Unicode : au moins un point de code non ASCII, et aucun qui soit une lettre (catégories
  Unicode `L*`, tous plans), un symbole monétaire (catégorie `Sc`), un blanc, un contrôle ou `U+FFFD`
  (pourcentage mal formé, surrogate isolé). La lecture est faite par `Rune`, non par `char`. Le sélecteur de
  variante n'est pas normalisé.
  Exception : `ℹ` (U+2139, catégorie `Ll`), seul point de code à être à la fois une lettre et un emoji
  (`emoji-data.txt` d'Unicode, propriété `Emoji`), est accepté, avec ou sans `U+FE0F`.

**`type` du `GET`**, hors de l'énumération `ReactionTypes` (0, 1), écrit par
`ReactionValidators.AddReactionTypeErrors` (observé, UR-014).

| Valeur | Erreurs sur `type` |
| --- | --- |
| 2 ou plus | `BASE_TYPE_CHOICES` « Value must be one of (0, 1). » puis `NUMBER_TYPE_MAX` « int32 value should be less than or equal to 1. » |
| négative | `ENUM_TYPE_COERCE` « Value "-1" is not a valid enum value. » seule ; c'est une conversion, qui coupe aussi les bornes du reste de la query (UR-074) |

Une valeur non numérique reste `NUMBER_TYPE_COERCE` « Value "abc" is not int. » (`ReadQueryInteger`).

### Phase 2

| Cas | Réponse |
| --- | --- |
| 21ᵉ emoji distinct au `PUT` (`StateFailureKind.MaxReactions`) | 403 `30010` « Maximum number of reactions reached (20) » (`DiscordError.MaxReactionsReached()`) |
| `PUT` d'un emoji déjà présent sur un message qui en a 20, ou déjà posé par le bot | 204 |
| `DELETE …/@me`, `…/{user_id}` ou `…/{emoji_name}` d'une réaction absente | 204, aucun fait |

`StateFailureKind.UnknownEmoji` : voir « Ordre ».

### Observé, extrapolé, à confirmer

| Règle | Statut | Point |
| --- | --- | --- |
| `10014` en 400 au `PUT` | observé pour `é` et un `name:id` inexistant | UR-014, UR-072 |
| `10014` au `PUT` pour l'emoji d'une guilde sans le bot ou `available: false` ; réaction existante rejointe sans chercher l'emoji ; `10014` avant `30010` ; `GET`/`DELETE` d'un `name:id` inconnu ⇒ `[]`/204 | hypothèse | UR-077 |
| `10014` en 400 sur `GET` et les trois `DELETE` | observé le 2026-12-27 | UR-014 |
| refus de toute lettre `L*` | `é`, `日本`, `a` observés ; heuristique pour les autres | UR-071, UR-014 |
| `ℹ` (U+2139) accepté | observé le 2026-12-27 | UR-140 |
| `€` refusé, et toute la catégorie `Sc` | `€` observé ; les autres symboles monétaires extrapolés | UR-140 |
| un autre symbole qui n'est pas un emoji accepté | limite connue (pas de table d'emojis) | UR-071 |
| `❤` et `❤️` : deux emojis | observé | UR-014 |
| 403 `30010` et son message ; emoji déjà présent accepté | observé | UR-014 |
| les super réactions comptent dans les 20 | hypothèse (seul le seed en pose, donc lui seul permet de l'atteindre) | UR-140 |
| `DELETE` d'une réaction absente ⇒ 204 | observé | UR-014 |
| `user_id` inconnu au `DELETE …/{user_id}` ⇒ 204 | observé le 2026-12-27 | UR-140 |
| deux erreurs pour `type=2`, une seule (`ENUM_TYPE_COERCE`) pour une valeur négative | observé | UR-014 |
| salon et message avant la forme de l'emoji | `10003` observé au `PUT`, `10008` sur les cinq routes ; `50001` extrapolé | UR-014 |

## Fils (M4-REST-01)

Décision : [ADR 0020](../adr/0020-threads.md) (proposée). **Livré (01A à 01H)** : la création en texte, en annonces et en
forum ou media (post), depuis un message ou non, `GET`, `PATCH` et `DELETE` d'un fil, les six routes de membres, les trois
listes, les refus des messages d'un fil, archivé et verrouillé compris, les tags et drapeaux d'un forum, les webhooks
(refus : « Webhooks ») et les interactions dans un fil ([`interactions.md`](interactions.md), « Dans un fil »). Modèle,
opérations et faits : [`state.md`](state.md), « Fils ». Code : `Rest/Routes/Threads/` (`ThreadRoutes`,
`ThreadValidators`, `ThreadWire`) ; le `PATCH` (`ChannelValidators.ValidateChannelPatch`,
`ThreadValidators.ValidatePatch`) et le `DELETE` d'un fil restent dans `Routes/Channels/`.

### Routes, corps et permissions

Toutes ont une portée de salon (`RouteScope.Channel`, avant le corps : E1), sauf la liste active, portée de guilde avec
le profil de `GET /guilds/{guild_id}/channels`. « Déclarée » et « Dans l'opération » ont le sens de la section
« Permissions » ; une liaison nouvelle déclare sa permission, paramètre obligatoire de sa portée (ADR 0019, § 2).
« — » en « Déclarée » s'écrit `RoutePermissions.None`.

**Une valeur par liaison.** `RouteScope.Permissions` est une valeur unique, et `POST /channels/{channel_id}/threads` est
une seule liaison pour trois fils (public, privé, post) dans des salons de même schéma `Guild` : elle déclare
`RoutePermissions.None`, et `CreateThread` juge la permission. Son `50013` **suit donc le corps**, quand celui d'une
permission déclarée le précède (H1) : T34.

**Permission par schéma.** `RouteScope.Channel` a `threadPermissions` (`RequiredPermissions?`, par défaut la valeur de
`permissions`), ce que la route exige quand le salon résolu est de schéma `Thread` ; `ResolveChannelScope` choisit selon
le salon, après l'accès. Deux liaisons s'en servent : `DELETE /channels/{channel_id}` (fil : `MANAGE_THREADS`) et `PATCH
/channels/{channel_id}` (fil : `None`, jugé champ par champ par `UpdateThread`).

**`null` vaut absent** pour tout champ du `PATCH` d'un fil et tout champ facultatif des trois corps de création (la spec
les dit tous nullables) : un `null` ne change rien, ne demande aucune permission et prend la valeur par défaut.

**Corps d'une création (phase 1).** `name` absent : `BASE_TYPE_REQUIRED` ; hors de 1 à 100 : `BASE_TYPE_BAD_LENGTH`.
`auto_archive_duration` hors des quatre valeurs et `type` hors de l'énumération des salons : `ENUM_TYPE_COERCE`, comme
toute énumération (« Lecture d'une énumération »). `rate_limit_per_user` hors de 0 à 21600 : `NUMBER_TYPE_MIN`/`MAX`. Un
`type` de l'énumération que le parent ne prend pas est jugé par l'état : `BASE_TYPE_CHOICES` sur `type`.

| Lot | Route | Corps et query (phase 1) | Déclarée | Dans l'opération |
| --- | --- | --- | --- | --- |
| 01A | `POST /channels/{channel_id}/messages/{message_id}/threads` | `name` requis, 1-100 ; `auto_archive_duration` ∈ {60, 1440, 4320, 10080} ; `rate_limit_per_user` 0-21600 | `CREATE_PUBLIC_THREADS` | `10008`, `50068` (T8), `160004` (T4) ; 201 : le fil, avec `member` |
| 01A | `POST /channels/{channel_id}/threads`, parent texte ou annonces | les mêmes, `type` (énumération des salons), `invitable` booléen | — | `type` 12 : `CREATE_PRIVATE_THREADS`, sinon `CREATE_PUBLIC_THREADS` ; `type` hors du parent : 400 `50035` `type` `BASE_TYPE_CHOICES`, « (11, 12) » ou « (10,) » (T6) |
| 01D | la même, parent forum ou media (`ChannelScope.IsForumLike`) | JSON ou multipart (`MessageFormReaders.TryReadBody`) ; `name`, `message` requis ; `applied_tags` 5 IDs au plus ; « Forums et posts » | — (même liaison) | `SEND_MESSAGES` dans le forum, sinon 403 `50013`, après le corps (T34) ; tags : `10087`, `40067`, `50013` (T25) ; 201 : le fil, `member` et `message` |
| 01A | `GET /channels/{channel_id}` d'un fil | — | — | le fil, avec `member` si le bot en est membre |
| 01A | `DELETE /channels/{channel_id}` d'un fil | — | `MANAGE_THREADS` (`threadPermissions`) | 200 : le fil tel qu'il était |
| 01B | `PUT …/thread-members/@me` | — | — | fil privé non vu : déjà 403 `50001` à la portée ; hors d'un fil, 400 `50024` (les six routes) ; `30033` ; 204 |
| 01B | `PUT …/thread-members/{user_id}` | — | `SEND_MESSAGES` (lue `SEND_MESSAGES_IN_THREADS`) | `10013`, `10007` (T12) ; fil verrouillé sans `MANAGE_THREADS` : `160005` ; fil privé non `invitable`, bot ni créateur ni `MANAGE_THREADS` : 403 `50013`, même pour un membre du fil (T13) ; `30033` ; 204 ; l'ajout réel d'un autre que le bot crée un message de type 1 dans le fil (T31) |
| 01B | `DELETE …/thread-members/@me` | — | — | 204, membre ou non (T12) |
| 01B | `DELETE …/thread-members/{user_id}` | — | — | `MANAGE_THREADS`, ou créateur d'un fil privé, sinon 403 `50013`, même pour l'ID du bot ; 204, membre ou non, ID inconnu compris (T12) ; le retrait réel d'un autre que le bot crée un message de type 2 dans le fil (T31) |
| 01B | `GET …/thread-members/{user_id}` | `with_member` booléen | — | non membre du fil, ID inconnu compris : 404 `10007` (T12) |
| 01B | `GET …/thread-members` | `with_member` ; `after` Snowflake ; `limit` 1-100 | — | par ID d'utilisateur croissant ; paginée sous `with_member=true` seulement, `limit` par défaut 100 ; sinon liste entière, `after` et `limit` validés puis ignorés (T14) |
| 01C | `PATCH /channels/{channel_id}` d'un fil | schéma `Thread`, ci-dessous | `None` (`threadPermissions`, déjà déclaré) | ci-dessous |
| 01C | `GET /guilds/{guild_id}/threads/active` | — | — | `{threads, members, has_more: false}` ; fils actifs vus, ID décroissant |
| 01C | `GET …/threads/archived/public` | `before` date ISO 8601 (`TryReadDateTime` ; sans fuseau : UTC, c'est ce qu'écrit NetCord) ; `limit` 2-100 (spec), 50 par défaut | `READ_MESSAGE_HISTORY` | `50024` hors texte, annonces, forum, media ; `{threads, members, has_more}` ; `archive_timestamp` décroissant, unique par parent et à la seconde (T23, T35) |
| 01C | `GET …/threads/archived/private` | les mêmes | `READ_MESSAGE_HISTORY` et `MANAGE_THREADS` | les mêmes |
| — | `GET …/users/@me/threads/archived/private`, `GET …/threads/search` | — | — | ➖ : NetCord ne les appelle pas. `GetJoinedPrivateArchivedGuildThreadsAsync` vise `…/threads/archived/private` avec un `before` Snowflake : première page servie comme la liste privée (tous les fils, `MANAGE_THREADS` exigé), deuxième page `50035` |

Un parent qui n'est ni texte, ni annonces, ni forum, ni media répond 400 `50024` aux deux `POST` ; un fil comme parent
aussi. Le corps d'un fil sans message envoyé à un forum échoue en phase 1 sur `message` (`BASE_TYPE_REQUIRED`).

**Objet fil** (`ThreadResponse`, `ThreadWire`) : `id`, `type`, `guild_id`, `parent_id`, `owner_id`, `name`,
`last_message_id`, `last_pin_timestamp` (règle des salons), `rate_limit_per_user`, `flags`, `message_count`,
`member_count` (50 au plus), `total_message_sent`, `thread_metadata` (`archived`, `archive_timestamp`,
`auto_archive_duration`, `locked`, `create_timestamp`, et `invitable` pour le type 12), `applied_tags` (fil d'un forum
ou d'un media seulement), `member` quand la route le dit. Un membre de fil : `id` (le fil), `user_id`,
`join_timestamp`, `flags` (0), et `member` (objet membre de guilde) sous `with_member=true`.

### `PATCH` d'un fil

Phase 1, schéma `Thread` (`UpdateThreadRequestPartial`) : `name` 1-100, `archived`, `locked`, `invitable` booléens,
`auto_archive_duration` (énumération), `rate_limit_per_user` 0-21600, `flags` entier, `applied_tags` 5 IDs au plus. Les
autres clés, `type` compris, sont ignorées. Phase 2, dans l'opération (`UpdateThread`), pour l'appelant `Bot` :

1. `10003`, `50001` (fil non vu) ;
2. fil verrouillé, bot sans `MANAGE_THREADS` : 403 `160005`, quel que soit le corps (T17) ;
3. permission par champ envoyé (non `null`), 403 `50013` (T18) :
   - `locked`, `rate_limit_per_user` : `MANAGE_THREADS` (**documenté**, `threads.mdx`, « Editing & Deleting Threads ») ;
   - `archived: false` sur un fil archivé : `SEND_MESSAGES_IN_THREADS` (**documenté**, même section) ;
   - `name`, `archived: true`, `auto_archive_duration` : `SEND_MESSAGES_IN_THREADS`, et `MANAGE_THREADS` ou être le
     créateur (**documenté**, même section) ;
   - `invitable`, `flags` : `MANAGE_THREADS` (supposé : les docs ne nomment aucune permission) ;
   - `applied_tags` : comme `name` (supposé : les docs ne disent que « tags » des fils verrouillés) ;
4. fil archivé que le corps ne désarchive pas, et autre chose à changer : 400 `50083` (T18). « Autre chose » : la
   présence de `name`, `locked`, `auto_archive_duration`, `rate_limit_per_user`, ou `invitable` pour un fil privé, même à
   la valeur courante ;
5. nom refusé, puis, dans un **post** seulement : `applied_tags` (dédoublonnés) : `10087`, `40067` ou `40066` (liste
   vide sous `REQUIRE_TAG`, « Forums et posts »), 403 `50013` pour un tag `moderated` ajouté ou retiré sans
   `MANAGE_THREADS` (les deux gestes sont **documentés**, `channel.mdx`, « Forum Tag Object » ; le code `50013` est à
   confirmer, T25, UR-225) ;
6. `flags` d'un post, dont seul `PINNED` est lu : un autre post épinglé dans le forum : 400 `30047` (T26), sauf si la
   requête archive aussi le fil, qui n'est alors pas épinglé.

Hors d'un post, `applied_tags` et `flags` sont validés, demandent leur permission, puis sont ignorés ; ils ne comptent pas
pour `50083`. Un corps sans rien à changer, et `archived: false` sur un fil actif, ne demandent aucune permission.

### Forums et posts

**Salon** (`PATCH /channels/{channel_id}` et `POST /guilds/{guild_id}/channels`, mêmes lecteurs). `available_tags.N` :
`name` requis, 0 à 20 points de code (`BASE_TYPE_BAD_LENGTH`), `moderated` booléen, `emoji_id` Snowflake, `emoji_name`
chaîne, au plus un des deux ; `id` Snowflake, ignoré à la création. Plus de 20 tags : `BASE_TYPE_MAX_LENGTH`. Les deux
exclusivités d'emoji (tag et `default_reaction_emoji`) rendent un `50035` au code `FORUM_EMOJI_EXCLUSIVE`, **inventé**
faute de source (UR-225). Dans l'état, avant toute allocation d'ID et toute écriture, tag par tag : nom en double `40061`, `id`
inconnu ou répété `10087`, emoji personnalisé hors de la guilde 400 `10014` ; puis l'emoji de la réaction. Un tag conservé
peut renvoyer l'emoji qu'il porte déjà, même supprimé de la guilde depuis : la liste relue puis renvoyée est acceptée
(hypothèse, UR-225). Ces refus viennent **avant** les overwrites, à la création comme au `PATCH`. `flags` n'est
écrit que par le `PATCH` (la création ne le lit pas : absent des docs, de la spec et de `GuildChannelProperties`), masque
`REQUIRE_TAG`, et pour un media `HIDE_MEDIA_DOWNLOAD_OPTIONS`. Hors forum et media, ces champs sont ignorés. Refus
d'emojis et `flags` non lu à la création : hypothèses (UR-225).

**Post.** Phase 1, un seul `50035` : `name`, `auto_archive_duration`, `rate_limit_per_user` comme tout fil ;
`applied_tags` ; `message`, objet requis, lu par `MessageValidators.ReadNewMessage` (le lecteur de l'envoi), erreurs sous
`message.`. Ni `tts`, ni `nonce`, ni `message_reference` ; `flags` réduit à `SUPPRESS_EMBEDS`, `SUPPRESS_NOTIFICATIONS`,
`IS_COMPONENTS_V2` ; `poll` accepté (spec) ; les pièces `files[n]` sont à la racine, leurs `attachments` dans `message`.
Un message valide mais vide : 400 `50006`. Puis `FakeDiscordState.CreatePost`, dans cet ordre : `SEND_MESSAGES` dans le
forum, nom, auteur, tags (`10087`, `40067` ou `40066`, `50013`), permissions du contenu (`EMBED_LINKS`, `ATTACH_FILES`,
`SEND_POLLS`), stickers. Le seed n'est pas tenu à `REQUIRE_TAG`. Réponse 201 : le fil, `member`, `applied_tags` et
`message`.

Sous `REQUIRE_TAG`, une liste vide rend `40066` (« There are no tags available that can be set by non-moderators ») quand
le salon a des tags, tous `moderated`, et que l'appelant n'a pas `MANAGE_THREADS` ; sinon `40067`, salon sans aucun tag
compris. Le code et le message sont documentés ; le cas exact est une hypothèse (UR-225).

### Refus des messages d'un fil

| Refus | Statut, code | Lot |
| --- | --- | --- |
| modifier un message, épingler, retirer un pin, ajouter une réaction dans un fil archivé | 400 `50083` « Thread is archived » (T15 ; le retrait de pin est une extrapolation) | 01C |
| envoyer, modifier, épingler ou retirer un pin dans un fil verrouillé, désarchiver par l'envoi un fil verrouillé, ajouter un membre, sans `MANAGE_THREADS` | 403 `160005` « Thread is locked » (T16, T17) | 01C |
| supprimer un message, supprimer un lot, retirer une réaction dans un fil **archivé et verrouillé**, sans `MANAGE_THREADS` | refus documenté (`threads.mdx`, « Locked Threads ») ; 403 `160005` supposé, `50083` étant l'autre lecture (T30). Permis dans un fil verrouillé actif, et dans un fil archivé non verrouillé | 01C |
| supprimer le message de départ (type 21) | 403 `50021` (observé, UR-023) ; un lot l'ignore (observé) | 01A |
| épingler le message de départ, le modifier, y réagir | 400 `50021` : le statut du pin d'un message système est observé (UR-017), appliqué ici au type 21 et étendu à la modification et à la réaction (T2) | 01A |
| second fil sur un message | 400 `160004` (T4) | 01A |
| 1 001ᵉ membre | 400 `30033` (T12) | 01B |

Les messages des codes sont ceux d'`opcodes-and-status-codes.mdx`, sauf `50083`, dont le libellé long des docs est
remplacé par « Thread is archived » (T15).

### Hypothèses

Statut « hypothèse » sauf mention ; les points UR sont attribués par l'orchestrateur à partir du rapport de M4-ADR-20.
Corriger une ligne change un ordre, une constante ou la traduction d'un refus, pas le modèle.

| | Règle retenue |
| --- | --- |
| T1 | le message de départ (type 21) a l'ID du fil, l'auteur et l'instant du message d'origine, une référence vers lui et `referenced_message` ; il est le plus ancien message du fil. Son existence et le refus de sa suppression sont observés (UR-023) |
| T2 | épingler le message de départ, le modifier ou y réagir ⇒ **400** `50021`, comme le pin d'un message système (400 observé, UR-017) ; seule la suppression répond 403 (observé, UR-023) |
| T3 | message 18 dans le parent : pour un fil public créé sans message, avec l'ID du fil et `HAS_THREAD` ; pour un fil d'un message, seulement si ce message n'est plus le dernier du salon, avec un ID neuf (« an older message », seuil non documenté) |
| T4 | `HAS_THREAD` reste après la suppression du fil, et un second fil sur le même message répond 400 `160004` même alors |
| T5 | création : `THREAD_CREATE`, `THREAD_MEMBERS_UPDATE` du créateur, `MESSAGE_UPDATE` du message d'origine, `MESSAGE_CREATE` du message 18 ou du premier message |
| T6 | `type` absent : 12 en texte (documenté), 10 en annonces ; `type` hors du parent ⇒ 400 `50035` `BASE_TYPE_CHOICES` |
| T7 | durée par défaut : `default_auto_archive_duration` du parent, sinon 1440 ; slowmode : `default_thread_rate_limit_per_user` du parent, sinon 0 |
| T8 | seuls les messages de type 0, 19, 20 et 23 ouvrent un fil ; les autres ⇒ 400 `50068` |
| T9 | l'auteur d'un message devient membre du fil (bot par REST, tiers par le seed), avec un `THREAD_MEMBERS_UPDATE` ; ni un webhook ni une réponse d'interaction n'ajoutent de membre (UR-221) ; qui épingle entre, comme auteur du message système (UR-221) ; une mention n'ajoute personne (écart connu : Discord ajoute les mentionnés) |
| T10 | `message_count` et `total_message_sent` ne comptent ni le message de départ ni le premier message d'un post ; ils comptent les messages système du fil |
| T11 | les quatre écritures de membres sur un fil archivé ⇒ 204, le fil reste archivé (`threads.mdx` ; `channel.mdx` dit encore « requires the thread is not archived », et `50083` cite « adding a user to the thread ») |
| T12 | ajout : utilisateur inconnu ⇒ 404 `10013`, hors de la guilde ⇒ 404 `10007` ; `GET` d'un non-membre ⇒ 404 `10007` (les docs disent « 404 ») ; départ ou retrait d'un non-membre ⇒ 204 ; `30033` ⇒ 400 (UR-205) ; salon qui n'est pas un fil ⇒ 400 `50024` ; ajouter quelqu'un qui ne voit pas le parent réussit (UR-221) |
| T13 | ajout sans pouvoir écrire dans le fil, ou dans un fil privé non `invitable` par un bot ni créateur ni `MANAGE_THREADS` ⇒ 403 `50013` |
| T14 | liste des membres : ID d'utilisateur croissant ; sous `with_member=true`, paginée, 100 par défaut (documentés, `channel.mdx` et changelog « Thread Member Details and Pagination ») ; sans lui, avant l'API v11, liste entière et `after` et `limit` sans effet (documenté), mais toujours validés (hypothèse, UR-221) ; le fake sert la v10 et ne lit pas la version de l'URL ; la restriction à l'intent privilégié `GUILD_MEMBERS` de l'application n'est **pas** appliquée (code inconnu). NetCord redemande sans fin une liste non paginée longue d'exactement sa taille de page (100 par défaut) |
| T15 | fil archivé : modifier un message, épingler, ajouter une réaction ⇒ 400 `50083`, message « Thread is archived » ; retirer une réaction, saisir et supprimer sont acceptés sans désarchiver, **sauf** dans un fil aussi verrouillé (T30) ; retirer un pin est refusé comme épingler (UR-206, UR-223) |
| T16 | envoyer dans un fil archivé le désarchive : `THREAD_UPDATE`, `THREAD_MEMBER_UPDATE` (documentés, dans cet ordre), puis `THREAD_MEMBERS_UPDATE` de l'auteur, puis `MESSAGE_CREATE` ; fil archivé et verrouillé, bot sans `MANAGE_THREADS` ⇒ 403 `160005` (les docs ont retiré la clause, PAR-REST-12) (UR-206) |
| T17 | fil actif verrouillé, bot sans `MANAGE_THREADS` : envoi, modification d'un message, nom, tags, épinglage et désépinglage, ajout d'un membre ⇒ 403 `160005` (refus documenté pour les premiers, extrapolé pour les pins et le membre ; code supposé) ; supprimer un message, ajouter et retirer une réaction y restent permis (documenté) ; rejoindre, quitter et retirer un membre aussi (supposé) (UR-206, UR-223) |
| T18 | `PATCH` d'un fil : refus de permission ⇒ 403 `50013` (statut et code supposés). Permissions **documentées** (`threads.mdx`, « Editing & Deleting Threads »), hors hypothèse : `locked` et `rate_limit_per_user` (`MANAGE_THREADS`), `archived: false` (`SEND_MESSAGES_IN_THREADS`), `name`, `archived: true` et `auto_archive_duration` (la même, et `MANAGE_THREADS` ou être le créateur). Permissions **supposées** : `MANAGE_THREADS` pour `invitable` et `flags` ; celles de `name` pour `applied_tags`. Changement sur un fil archivé sans `archived: false` ⇒ 400 `50083` ; tout `PATCH` accepté ⇒ `THREAD_UPDATE`, changement ou non (extrapolé d'UR-010) (UR-206) |
| T19 | renommer un fil crée un message de type 4 dans le fil, après le `THREAD_UPDATE` ; son auteur, le bot, n'entre pas dans le fil (UR-206, UR-223) |
| T20 | archivage automatique : exactement `auto_archive_duration` après la dernière activité, `archive_timestamp` à l'échéance, mise à la seconde et croissante par parent comme tout archivage (T35) (Discord dit « after a period of inactivity », délai variable) (UR-206) |
| T21 | suppression d'un fil : `THREAD_DELETE` seul, pas de `MESSAGE_UPDATE` du message d'origine ; suppression du parent : aucun `THREAD_DELETE` par fil |
| T22 | un membre qui quitte la guilde sort de ses fils sans `THREAD_MEMBERS_UPDATE` |
| T23 | liste active par ID décroissant (documenté), sans les fils non vus ; listes archivées par `archive_timestamp` décroissant (documenté) ; `limit` par défaut 50 ; `before` strict ; parent d'un autre type ⇒ 400 `50024` (UR-223) |
| T24 | tags : nom de 0 à 20 par REST (docs ; la spec dit 50), de 1 à 20 au seed ; ID de tag inconnu ou répété au `PATCH` du salon ⇒ 400 `10087` ; emoji hors de la guilde ⇒ 400 `10014` (UR-225) ; nom en double (ordinal) ⇒ 400 `40061`, 21ᵉ tag ⇒ 400 `50035` `available_tags` `BASE_TYPE_MAX_LENGTH`, la phase 1 le refusant avant l'opération (la spec dit `maxItems: 20`) ; `30048` « Maximum number of tags in a forum channel has been reached » existe et **n'est pas produit** : à sonder, c'est peut-être lui que Discord répond ; un tag retiré sort des fils sans `THREAD_UPDATE` ; un tag conservé garde l'emoji supprimé qu'il porte (UR-225) |
| T25 | post : tag inconnu ⇒ 400 `10087`, `REQUIRE_TAG` sans tag ⇒ 400 `40067` (400 `40066` si tous les tags sont `moderated` et sans `MANAGE_THREADS` : cas exact à sonder, UR-225), tag `moderated` ajouté ou retiré sans `MANAGE_THREADS` ⇒ 403 `50013` (la règle est documentée, le code est à confirmer) ; events `THREAD_CREATE`, `THREAD_MEMBERS_UPDATE`, `MESSAGE_CREATE` ; supprimer le premier message garde le post |
| T26 | second fil épinglé d'un forum ⇒ 400 `30047` ; archiver retire `PINNED` (documenté) ; désépingler compte comme une activité : un post inactif depuis longtemps repart pour une durée entière, au lieu d'être échu avant le désépinglage (UR-225) |
| T27 | webhook : `thread_id` désarchive même un fil verrouillé ; un message de webhook d'un fil lu, modifié ou supprimé sans `thread_id` ⇒ 404 `10008` ; `thread_name` crée un post dont `owner_id` est l'ID du webhook, sans membre, avec `applied_tags` du corps (documenté, `webhook.mdx`). Règles de tags d'un post de webhook : tag inconnu ⇒ 400 `10087` et `REQUIRE_TAG` sans tag ⇒ 400 `40067`, comme pour le bot ; un tag `moderated` est accepté et aucune permission n'est jugée (route à jeton) ; `applied_tags` sans `thread_name` est ignoré (UR-208, pour l'exécution et la recherche par `thread_id`). Dans un fil archivé, l'édition d'un message de webhook ⇒ 400 `50083` et sa suppression passe (documenté pour les utilisateurs, `threads.mdx`, « Active & Archived Threads » ; étendu à la route à jeton) ; le verrou n'arrête ni l'une ni l'autre (UR-231) |
| T28 | aucune interaction ne naît dans un fil archivé (documenté pour les commandes, étendu aux composants et aux modals ; le fake lève `InvalidOperationException`). Depuis une interaction antérieure à l'archivage, une réponse ou un followup non éphémère désarchive le fil, même verrouillé ; l'édition d'un message non éphémère par son jeton ou par le callback 7 ⇒ 400 `50083`, et sa suppression passe ; un callback 6, ou 7 sans données, n'écrit rien et passe ; un éphémère ne désarchive pas le fil et reste modifiable (UR-231) |
| T29 | fil privé non vu (bot ni membre ni `MANAGE_THREADS`) ⇒ 403 `50001` sur toutes ses routes, `PUT …/thread-members/@me` compris |
| T30 | fil archivé **et** verrouillé, bot sans `MANAGE_THREADS` : supprimer un message, supprimer un lot, retirer une réaction ⇒ refusés (documenté, « Locked Threads »), par 403 `160005` (supposé ; `50083` est l'autre lecture) ; le lot est refusé en entier ; ajouter une réaction y répond déjà `50083` (T15), qui passe avant (UR-206) |
| T31 | messages système 1 et 2 d'un ajout ou d'un retrait par un autre (documentés, « New Message Types ») : dans le fil, auteur l'appelant, `mentions` l'utilisateur visé, contenu vide ; `MESSAGE_CREATE` après `THREAD_MEMBERS_UPDATE` ; comptés dans `message_count` et `total_message_sent`, `last_message_id` du fil ; activité qui repousse l'archivage d'un fil actif ; créés dans un fil archivé sans le désarchiver ; aucun pour qui entre ou sort de lui-même, ni pour un ajout ou un retrait sans effet |
| T32 | bot ajouté à un fil qui existait : `THREAD_CREATE` (sans `newly_created`, avec `member`) **puis** `THREAD_MEMBERS_UPDATE` ; les deux events sont documentés, leur ordre non |
| T33 | dans un fil, les permissions implicites d'un envoi (`MENTION_EVERYONE`, `SEND_TTS_MESSAGES`, `ATTACH_FILES`, `EMBED_LINKS`) dépendent de `SEND_MESSAGES_IN_THREADS`, pas de `SEND_MESSAGES` (`permissions.mdx` ne parle que des salons texte) ; les valeurs **rendues** (`app_permissions`, `member.permissions`) sont celles du parent, inchangées |
| T34 | `POST /channels/{channel_id}/threads` sans la permission du fil demandé (`CREATE_PUBLIC_THREADS`, `CREATE_PRIVATE_THREADS`, `SEND_MESSAGES` pour un post) ⇒ 403 `50013` **après** la validation du corps : la liaison est unique et ne déclare rien. Le rang réel, corps ou permission d'abord, n'est pas documenté |
| T35 | `archive_timestamp` d'un archivage : tronqué à la seconde et strictement croissant par parent (au moins une seconde après le précédent ; il peut donc dépasser l'horloge, comme `pinned_at`, UR-018). Décision du fake, pour que la pagination de NetCord (`before` écrit à la seconde, sans fuseau) ne perde aucun fil ; Discord garde les millisecondes (UR-206, UR-223) |
| T36 | un fil est refusé partout où un salon de guilde est exigé (overwrites, invitations, webhooks, création de fil, état vocal) ⇒ 400 `50024` ; le lot de positions ignore son ID (UR-215) |
| T37 | une réponse au message de départ ⇒ 400 `50035`, comme à un message système ; son transfert ⇒ 400 `50021` (UR-215) |
| T38 | l'instantané d'un transfert ne garde pas `HAS_THREAD` du message d'origine (UR-215, étape 5) |
| T39 | une permission de commande de type salon qui nomme un fil est refusée par le seed : un fil suit celles de son parent (documenté), et les docs ne disent rien d'une entrée qui le nomme (UR-215, étape 4) |

## Emojis et stickers

Fichiers : `Routes/Emojis/` (`EmojiRoutes`, `EmojiValidators`, `EmojiWire`), `Routes/Stickers/`
(`StickerRoutes`, `StickerValidators`, `StickerWire`), `Rest/ImageData.cs`. Les permissions
`CREATE_GUILD_EXPRESSIONS` et `MANAGE_GUILD_EXPRESSIONS` des routes de guilde sont dans « Permissions » ; les routes
d'application et `GET /stickers/{sticker_id}` n'en ont pas.

**Ordre.** Les routes de guilde déclarent `RouteScope.Guild(GuildAccessProfile.Denied,
RouteScopeOrder.AfterValidation, permissions)` : ID mal formé ⇒ `50035`, puis le corps, puis guilde inconnue ⇒ `10004`, guilde
sans le bot ⇒ `50001`, puis `CREATE_GUILD_EXPRESSIONS` à la création (`50013`), puis l'état (`10014` ou `10060`,
puis la permission qui dépend du créateur, puis les limites) ; extrapolé (« Ordre de la portée sous
`/guilds/{guild_id}` »). Les routes d'application, `GET /stickers/{sticker_id}` et
`GET /sticker-packs/{pack_id}` n'ont pas de portée : ID de la route (tous ensemble), puis le corps (`50035`,
`50109`), puis l'état ; un corps invalide y passe donc avant `10002`, comme pour les commandes.

**Emoji** (`name`, `image`, `roles`).

| Champ | Refus |
| --- | --- |
| `name` (requis à la création) | `BASE_TYPE_REQUIRED` ; non-chaîne (dont `null`) `BASE_TYPE_BAD_TYPE` ; hors 2-32 `BASE_TYPE_BAD_LENGTH` ; hors `A-Z a-z 0-9 _` `STRING_TYPE_REGEX` « String value did not match validation regex. » (les deux se cumulent) |
| `image` (requis) | `BASE_TYPE_REQUIRED`, `BASE_TYPE_BAD_TYPE` ; `IMAGE_INVALID` « Invalid image data » hors data URI base64 png, jpeg, jpg, gif, webp, avif non vide ; plus de 256 Kio décodés : `BINARY_TYPE_MAX_SIZE` « File cannot be larger than 256.0 kb. » |
| `roles` | tableau de 1521 IDs sans doublon (`FormValidation.ReadSnowflakeArray`) ; au `PATCH`, `null` ou `[]` retire la restriction. Un ID qui n'est pas un rôle de la guilde est **ignoré** pour le bot |
| emoji d'application, nom déjà pris | `50035` `name` `APPLICATION_EMOJI_NAME_ALREADY_TAKEN` « An emoji named {nom} already exists for this application. Applications can not have duplicate emoji names. » (état, à la création et au `PATCH`) |

`animated` : type déclaré `gif`, ou WebP dont l'en-tête étendu porte le drapeau d'animation
(`DecodedImage.IsAnimated`). `user` est écrit au `GET` unitaire et aux listes, si les permissions du bot le montrent
(« Permissions »), pas aux `POST` ni aux `PATCH`.

**Sticker.** `POST` lit un `multipart/form-data` (`RestMultipart`) : `name` et `tags` requis, `description`
facultative, `file` requis. Un corps qui n'est pas multipart n'a aucun champ (`BASE_TYPE_REQUIRED` sur les
trois) ; un multipart illisible ⇒ `50109`. `PATCH` lit du JSON.

| Champ | Refus |
| --- | --- |
| `name` | 2-30, `BASE_TYPE_BAD_LENGTH` |
| `description` | `""` admise, sinon 2-100 ; `null` admis au `PATCH` |
| `tags` | 1-200 |
| `file` | plus de 512 Kio : `BINARY_TYPE_MAX_SIZE` « File cannot be larger than 512.0 kb. » ; puis, sans autre erreur, un type de partie qui n'est ni `image/png`, ni `image/gif`, ni `application/json` ⇒ `50046` (`DiscordError.InvalidFileUploaded`) |

L'état refuse ensuite au bot le Lottie (`50046`) puis le 6ᵉ sticker (`30039`). Les routes de stickers
écrivent `user`, les deux lectures d'une guilde seulement si les permissions du bot le montrent
(« Permissions »). `GET /sticker-packs` rend une liste vide (public dans la spec), tout pack ⇒ 404
`10061`.

| Règle | Statut | Point |
| --- | --- | --- |
| `STRING_TYPE_REGEX` pour `-` et `é` ; rôle inconnu ignoré au `POST` ; WebP animé ⇒ `animated` ; `user` absent des `POST`/`PATCH` d'emoji de guilde ; `10014` d'un emoji absent ou supprimé | observé le 2026-12-27 | UR-078 |
| message d'`APPLICATION_EMOJI_NAME_ALREADY_TAKEN`, casse distinguée ; `user` absent du `POST` ; `10002` d'une application inconnue (`GET` de la liste), `20012` de celle d'un autre bot | observé le 2026-12-27 (`20012` : injectable seulement) | UR-079 |
| `10060` « Unknown sticker » aux deux `GET` ; liste vide `[]` | observé le 2026-12-27 | UR-080 |
| jeu de caractères exact d'un nom ; rôle inconnu ignoré au `PATCH` ; 256 Kio et son code ; `30008`/`30018` | hypothèse | UR-078 |
| `10002` sur les autres routes d'application ; `user` absent du `PATCH` d'application ; `30008` au 2001ᵉ | extrapolé ou hypothèse | UR-079 |
| routes d'application : `50035` du corps avant `10002` (« Ordre ») | hypothèse | UR-079 |
| format lu dans le fichier, `description` vide, 512 Kio, `50046`, `30039`, `user` rendu au `POST` et au `PATCH`, `GET /stickers/{id}` sans adhésion | hypothèse | UR-080 |

## Sondages (M4-REST-06)

Décision : [ADR 0021](../adr/0021-polls.md) (proposée). Livrés : la lecture du `poll` d'une création (« Messages :
sondage, forward, limites d'envoi », `PollValidation.ReadPoll`), `SEND_POLLS` (« Permissions des messages »), les deux
routes, les trois erreurs et le refus de modification par la route de salon et le jeton d'un webhook entrant
(M4-REST-06A). Côté interactions : [`interactions.md`](interactions.md), « Sondages ». Modèle, opérations et faits :
[`state.md`](state.md), « Sondages ».

### Routes

Code : `Rest/Routes/Polls/` (`PollRoutes`, `PollValidators`, `PollWire`). Les deux routes ont une portée de salon
(`RouteScope.Channel`, avant la query : E1), le profil d'accès de `GET …/reactions/{emoji_name}` et
`RoutePermissions.None` (P10, P19). `answer_id` est lu avec la query (`PollValidators.ReadVotersWindow`,
`FormValidation.ReadRouteInteger`), donc rapporté avec `after` et `limit` ; un `message_id` mal formé, Snowflake du
chemin, est jugé avant et rapporté seul. Le message de départ d'un fil, adressé dans le fil, n'a pas de sondage
(`520006` à `expire`, `10008` aux votants).

| Route | Forme (amendement 05I) | État, dans l'ordre | Succès |
| --- | --- | --- | --- |
| `GET /channels/{channel_id}/polls/{message_id}/answers/{answer_id}` | `message_id` Snowflake ; `answer_id` entier de 1 à 10 (`NUMBER_TYPE_COERCE`, `NUMBER_TYPE_MIN`, `NUMBER_TYPE_MAX`) ; `after` Snowflake ; `limit` entier de 1 à 100, 25 par défaut ; un seul `50035` | `ListPollVoters` : `10008` (absent, ou sans sondage) | 200 `{"users": […]}`, objets utilisateur de `UserWire`, ID croissant |
| `POST /channels/{channel_id}/polls/{message_id}/expire` | `message_id` Snowflake ; aucun corps lu | `EndPoll` : `10008` ; `520006` ; `50005` ; `520001` ; ni `50083` ni `160005` dans un fil archivé ou verrouillé (P10) | 200, le message (`MessageWire`), `MESSAGE_CONTENT` appliqué comme pour toute route qui rend un message |

NetCord envoie toujours `limit=100` et, à partir de la deuxième page, `after` : l'ID du dernier utilisateur reçu. Une
page de moins de `limit` utilisateurs arrête sa pagination.

### Erreurs nouvelles

| `StateFailureKind` | `DiscordError` | Réponse |
| --- | --- | --- |
| `PollExpired` | `PollExpired()` | 400 `520001` « Poll expired » |
| `CannotEditPollMessage` | `CannotEditPollMessage()` | 400 `520003` « Cannot edit a poll message » |
| `NotAPollMessage` | `CannotExpireNonPollMessage()` (route `expire` seulement ; la route des votants le rend en `10008`) | 400 `520006` « Cannot expire a non-poll message » |

Les textes sont ceux de la table `opcodes-and-status-codes.mdx` ; les statuts sont des hypothèses (P1, P9). `50005` est
le `CannotEditOtherAuthor` existant (403).

### Modification d'un message à sondage

`PATCH /channels/{channel_id}/messages/{message_id}` : le corps est lu comme aujourd'hui (phase 1, `50035`), puis
l'état rend `520003` dès que le message existe et porte un sondage, quel que soit le corps, `flags` seul compris (P1).
Ordre des refus de l'état (P2) :

1. `10008` : message absent du salon ;
2. **400 `520003`** : le message a un sondage ;
3. 400 `50083`, puis 403 `160005` : fil archivé, fil verrouillé sans `MANAGE_THREADS` (« Fils », T15 et T17) ;
4. 403 `50005`, puis les permissions, puis le reste, inchangés.

Un message à sondage dans un fil archivé et verrouillé répond donc `520003`. Même refus, à la même place, par
`PATCH /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}` d'un webhook entrant. Le même (P3) par le callback 7 et
par les deux `PATCH` à jeton d'une interaction. Un `poll` envoyé à l'édition d'un message **sans** sondage reste ignoré (P4), sauf
quand l'édition par jeton complète une réponse différée (`@original` ou son `{message_id}`), ce qui le crée.

**Les docs se contredisent** (P1). `poll.mdx` : « After creation, the poll message cannot be edited », avec le code
`520003`. Mais la note de `flags` de `message.mdx`, « Edit Message », dit que pour poser `IS_COMPONENTS_V2` les champs
utilisés doivent être vidés, « For `content` and `poll` this is `null` », et `webhook.mdx`, « Edit Webhook Message »,
dit la même chose : un message à sondage deviendrait un message V2. Le fake suit `poll.mdx`, sans exception. La sonde
doit donc envoyer, sur un message à sondage du bot, `{"flags":32768,"content":null,"poll":null,"components":[…]}` en
plus des corps de P1 : si Discord l'accepte, `520003` ne vaut que hors de cette conversion, et la décision du § 3 de
l'ADR 0021 est à amender.

### Création : ce qui s'ajoute

- **Éphémère** : un `poll` dans un message éphémère ⇒ 400 `50035` au champ (`data.poll` pour le callback 4, `poll`
  pour un followup et pour `PATCH …/@original`), code de champ `POLL_EPHEMERAL_NOT_ALLOWED`, « Polls cannot be sent in
  ephemeral messages. ». En phase 1 quand le corps d'un callback 4 ou d'un followup porte le drapeau `EPHEMERAL` ; dans
  l'opération d'état quand l'éphémère vient du callback 5 (premier followup, `@original`) ou de `ForcesEphemeral`.
  **Code de champ et texte inventés** : seul le refus est rapporté, par des tiers (P5).
- **Combinaisons** : rien d'autre n'est refusé à côté d'un `poll` (P6) ; `IS_COMPONENTS_V2` l'est déjà (« Champs hérités
  d'un message V2 »).
- **Post de forum** (`POST /channels/{channel_id}/threads`, livré par M4-REST-01D) : le `poll` de `message` est lu par
  le même `PollValidation.ReadPoll` et `SEND_POLLS` jugée dans le forum (« Forums et posts ») ; il échoit comme un autre
  ([`state.md`](state.md), « Création »).
- **Salon** : aucun refus par type de salon, `520002` n'est pas produit (P7). L'emoji d'une réponse n'est pas cherché,
  `520004` non plus ([ADR 0017](../adr/0017-custom-emojis-and-stickers.md), § 7).

### Hypothèses

Toutes sont à confirmer (UR-233). « tiers » : comportement rapporté par des sites tiers, jamais observé par ce dépôt.

| | Règle retenue | Source |
| --- | --- | --- |
| P1 | toute modification d'un message à sondage ⇒ **400** `520003`, `flags` seul, corps vide et conversion en `IS_COMPONENTS_V2` (`poll: null`) compris | `poll.mdx` (« the poll message cannot be edited ») et le code documenté, **contre** la note de `flags` de `message.mdx` (« Edit Message ») et de `webhook.mdx` (« Edit Webhook Message ») ; statut et portée : tiers |
| P2 | `520003` après le `50035` du corps et le `10008`, avant `50083` et `160005` (fil archivé, verrouillé), `50005` (message d'autrui) et `MANAGE_MESSAGES` | hypothèse |
| P3 | même refus par le jeton d'un webhook entrant, par le callback 7 et par les `PATCH` à jeton d'une interaction | tiers pour `@original` ; le reste : extrapolé |
| P4 | `poll` à l'édition d'un message sans sondage : ignoré, hors réponse différée | route de salon : absent de `MessageEditRequestPartial` ; routes à jeton : `webhook.mdx` (« can only be added when editing a deferred interaction response »), le refus éventuel n'est pas décrit |
| P5 | éphémère avec `poll` ⇒ 400 `50035` au champ ; code et texte du champ inventés | tiers |
| P6 | contenu, embeds, fichiers, composants (hors V2), stickers et réponse acceptés à côté d'un sondage | docs muettes ; contenu : tiers |
| P7 | tout salon à messages accepte un sondage (annonces, stage, fil, DM, group DM) | docs muettes (`520002` existe, sans cas) ; `permissions.mdx` range `SEND_POLLS` sous T, V, S |
| P8 | `expire` sur le sondage d'un autre, webhook compris ⇒ **403** `50005` | `poll.mdx` (« You cannot end polls from other users ») ; code et statut : tiers |
| P9 | `expire` : sans sondage ⇒ **400** `520006` ; déjà terminé ⇒ **400** `520001` ; ordre `10008`, `520006`, `50005`, `520001` | codes documentés ; statuts : tiers ; ordre : hypothèse |
| P10 | `expire` ne demande aucune permission au-delà de la vue du salon, et n'est pas refusé dans un fil archivé ou verrouillé | docs muettes |
| P11 | après `expire`, la réponse rend `expiry` = instant de la requête et `is_finalized: true` tout de suite | tiers pour `expiry` ; `poll.mdx` dit que le décompte final vient **après** : écart assumé (ADR 0021, § 1) |
| P12 | fin : un seul `MESSAGE_UPDATE` du sondage, puis le `MESSAGE_CREATE` du résultat ; `edited_timestamp` inchangé | `poll.mdx` (« Fires a Message Update ») ; ordre et unicité : hypothèse |
| P13 | message de résultat : `content` vide, `flags` 0, `mentions` = l'auteur, `message_reference.type` 0, pas de `referenced_message` | `message.mdx`, « Poll result messages » ; le détail : hypothèse |
| P14 | embed `poll_result` : champs dans l'ordre de la table, valeurs en chaîne, `total_votes` = somme des comptes, champs `victor_answer_*` facultatifs absents sans voix ou à égalité | `message.mdx`, « Poll Result Embed Fields » ; le détail : hypothèse |
| P15 | résultat du sondage d'un webhook : même auteur webhook, aucune mention ; résultat du sondage d'une interaction : message ordinaire du bot | hypothèse |
| P16 | dans un fil, le message de résultat n'ajoute personne, ne désarchive pas, n'est pas une activité | hypothèse |
| P17 | `results.answer_counts` : seulement les réponses qui ont des voix, dans l'ordre des réponses | `poll.mdx` (« If `answer_counts` does not contain an entry […] there are no votes ») ; UR-104 pour la liste vide |
| P18 | un votant qui quitte la guilde garde ses voix ; supprimer le message ne produit aucun event de vote | hypothèse |
| P19 | votants : aucune permission ; `10008` sans sondage ; réponse de 1 à 10 inconnue du sondage ⇒ 200, liste vide ; hors de 1 à 10 ⇒ `50035` ; ID croissant, `after` exclusif | spec pour les bornes ; le reste : hypothèse (fauxcord rend `10008` pour une réponse inconnue) |
| P20 | `MESSAGE_POLL_VOTE_*` partent sans `MESSAGE_CONTENT` ; un vote ne produit pas de `MESSAGE_UPDATE` | `gateway.mdx` (intents des deux events) ; hypothèse |
| P21 | `MESSAGE_POLL_VOTE_*` tus dans un salon non vu | hypothèse, celle des réactions (UR-214) |
| P22 | à l'échéance : mêmes events que par `expire`, `expiry` inchangé | hypothèse |
| P23 | dans un fil archivé, un vote est refusé sans désarchiver et un retrait de voix passe, comme une réaction (T15) ; un fil verrouillé ne ferme rien aux votes ; un vote n'est pas une activité du fil | hypothèse (docs muettes) ; ne se voit que par le seed |

Déjà suivies ailleurs : les bornes du `poll` (UR-104), le 403 `50013` de `SEND_POLLS` (HM5, UR-213).

## Événements planifiés, stages et auto-modération

Décision : [ADR 0022](../adr/0022-scheduled-events-stages-auto-moderation.md) (proposée). Modèle, opérations, passe des
échéances et seed : [`state.md`](state.md), section de même nom. Les **six routes d'événements** sont livrées
(M4-REST-07A) : `Rest/Routes/ScheduledEvents/` (`ScheduledEventRoutes`, `ScheduledEventValidators`,
`ScheduledEventWire`) et `Serialization/ScheduledEventResponses.cs`. Les **quatre routes de scène** le sont aussi
(M4-REST-07B) : `Rest/Routes/StageInstances/` (`StageInstanceRoutes`, `StageInstanceValidators`, `StageInstanceWire`) et
`Serialization/StageInstanceResponses.cs`. Les **cinq routes de règles** le sont aussi (M4-REST-07C) :
`Rest/Routes/AutoModeration/` (`AutoModerationRoutes`, `AutoModerationValidators`, `AutoModerationWire`) et
`Serialization/AutoModerationResponses.cs`.

### Portée et ordre

- **Événements et règles** : sous-ressources de guilde (`RouteScope.Guild`, rang 5 bis : le corps est jugé avant
  l'accès). `guild_scheduled_event_id` et `rule_id`, Snowflakes du chemin, sont jugés au rang 3 avec `guild_id`. Profil
  d'accès : celui des sous-ressources non observées (403 `50001` sans le bot ; « Hypothèses et observations » de
  `state.md`).
- **Stage** : aucune portée, les routes ne sont ni sous `/channels` ni sous `/guilds`. `channel_id` du chemin est lu
  par le validateur (`NUMBER_TYPE_COERCE`), l'accès au salon par l'opération (rang 7).
- Les routes d'événements ne déclarent **aucune permission** (`RoutePermissions.None`) : ce qu'elles demandent dépend
  du type, du salon et du créateur, et l'opération le juge. La query suit la règle commune : une erreur de conversion
  (`before`, `after`, `with_member`, `with_user_count`) écarte les bornes de `limit` du même `50035` (UR-074), comme
  dans un corps.
- **Rang 7**, pour les événements : accès à la guilde ; existence de la cible (`10070`) ; événement non vu (`50001`) ;
  permissions (`50013`) ; règles métier (SE3). Le salon d'arrivée est résolu avant les permissions qui s'y lisent
  (ci-dessous). **Les règles** déclarent `MANAGE_GUILD`, jugée avec la portée : `50013` précède donc la règle inconnue ;
  `MODERATE_MEMBERS` la suit. **Les stages ont leur ordre** (SI3) : accès au salon, modérateur (`50013`), puis
  seulement `150006` ou `10067`.

### Routes

| Route | Forme | État, dans l'ordre | Succès |
| --- | --- | --- | --- |
| `GET /guilds/{guild_id}/scheduled-events` | `with_user_count` (`ReadQueryBoolean`) | `ListScheduledEvents` | 200, tableau par ID ; `SCHEDULED` et `ACTIVE` vus |
| `POST /guilds/{guild_id}/scheduled-events` | corps ci-dessous | `CreateScheduledEvent` : salon (`50035` s'il manque, `10003`, `50024`) ; `50013` ; `50035` de l'état ; `30038` | **200** (spec), l'événement |
| `GET …/scheduled-events/{guild_scheduled_event_id}` | `with_user_count` | `GetScheduledEvent` : `10070` ; `50001` | 200 ; rend aussi un événement terminé |
| `PATCH …/scheduled-events/{guild_scheduled_event_id}` | corps ci-dessous, tout facultatif | `UpdateScheduledEvent` : `10070` ; `50001` ; `50013` (événement tel qu'il est) ; `180000` ; si le type ou le salon change : salon d'arrivée (`50035` s'il manque, `10003`, `50024`), puis `50013` (à l'arrivée) ; `50035` de l'état ; `180002` | 200 |
| `DELETE …/scheduled-events/{guild_scheduled_event_id}` | — | `DeleteScheduledEvent` : `10070` ; `50001` ; `50013` | 204 |
| `GET …/scheduled-events/{guild_scheduled_event_id}/users` | `limit` 1 à 100, 100 par défaut ; `with_member` ; `before`, `after` (`ReadQuerySnowflake`) ; un seul `50035` | `ListScheduledEventUsers` : `10070` ; `50001` | 200, tableau, ID d'utilisateur croissant |
| `POST /stage-instances` | `channel_id` requis ; `topic` requis, 1 à 120 ; `privacy_level` 1 ou 2 ; `guild_scheduled_event_id` Snowflake ; `send_start_notification` booléen, lu et sans effet | `CreateStageInstance` : `10003` ; `50001` ; `50024` ; `50013` ; `150006` ; `10070` ; `50035` de l'état | 200 |
| `GET /stage-instances/{channel_id}` | — | `GetStageInstance` : `10003` ; `50001` ; `10067` | 200 |
| `PATCH /stage-instances/{channel_id}` | `topic` 1 à 120 ; `privacy_level` 1 ou 2 | `UpdateStageInstance` : `10003` ; `50001` ; `50013` ; `10067` | 200 |
| `DELETE /stage-instances/{channel_id}` | — | `DeleteStageInstance` : les mêmes | 204 |
| `GET /guilds/{guild_id}/auto-moderation/rules` | — | `ListAutoModerationRules` : `50013` | 200, tableau par ID |
| `POST /guilds/{guild_id}/auto-moderation/rules` | corps ci-dessous | `CreateAutoModerationRule` : `50013` (`MANAGE_GUILD`, puis `TIMEOUT`) ; `50035` de l'état | 200 |
| `GET …/auto-moderation/rules/{rule_id}` | — | `GetAutoModerationRule` : `50013` ; règle inconnue (AM1) | 200 |
| `PATCH …/auto-moderation/rules/{rule_id}` | corps ci-dessous, tout facultatif ; `trigger_type` ignoré | `UpdateAutoModerationRule` : `50013` ; règle inconnue ; `50013` (`TIMEOUT`) ; `50035` de l'état | 200 |
| `DELETE …/auto-moderation/rules/{rule_id}` | — | `DeleteAutoModerationRule` : `50013` ; règle inconnue | 204 |

NetCord : `GetGuildScheduledEventsAsync` envoie toujours `with_user_count=` ; `GetGuildScheduledEventUsersAsync` pagine
par `after`, par lots de 100, avec `with_member=`, et s'arrête à une page incomplète. `X-Audit-Log-Reason` est accepté
sur les routes d'écriture, rien n'est stocké (journal d'audit de ces objets : M4-REST-08F).

### Corps

**Événement** (`ScheduledEventValidators`, phase 1). À la création, `name`, `scheduled_start_time`, `privacy_level` et
`entity_type` sont requis (`BASE_TYPE_REQUIRED`).

| Champ | Lecteur | Règle |
| --- | --- | --- |
| `name` | chaîne | 1 à 100 (`BASE_TYPE_BAD_LENGTH`) |
| `description` | chaîne, nullable | 1 à 1000 ; `null` l'efface |
| `image` | `GuildValidators.ReadImage` | data URI ; seul le hash est gardé |
| `scheduled_start_time`, `scheduled_end_time` | lecteur ISO 8601 de `FormValidation` (`DATE_TIME_TYPE_PARSE`) | `scheduled_end_time` nullable |
| `privacy_level` | `ReadEnumeration` (2) | hors énumération ⇒ `ENUM_TYPE_COERCE`, comme toute énumération (UR-004) ; rien n'est stocké |
| `entity_type` | `ReadEnumeration` (1, 2, 3) | — |
| `status` (`PATCH`) | `ReadEnumeration` (1 à 4), `null` ignoré | la transition est jugée par l'état |
| `channel_id` | Snowflake, nullable ; **trois états** au `PATCH` (absent, `null`, valeur), que le validateur garde distincts | — |
| `entity_metadata` | objet, nullable | `location` : chaîne de 1 à 100 |
| `recurrence_rule` | **non lu** | ignoré, même mal formé (ADR 0022, § 1) |

`50035` de l'état : un `StateFailureKind` par cas, comme `InvalidChannelTopic`, que `DiscordError` rend en erreur de
champ (`StateFailure.Field` nomme le champ quand plusieurs partagent le refus). Le `channel_id` qui manque à un
événement de stage ou vocal est jugé **avant** les permissions de l'arrivée, avec le salon (`state.md`, rang 4) ; tous
les autres cas les suivent :

| `StateFailureKind` | Cas | Champ | Code, message |
| --- | --- | --- | --- |
| `ScheduledEventFieldRequired` | stage ou vocal sans `channel_id`, `"channel_id": null` explicite compris (rang 4) ; externe sans `entity_metadata.location` ou sans `scheduled_end_time` ; `PATCH` qui passe à l'externe **sans la clé** `channel_id` (SE17) | le champ absent | `BASE_TYPE_REQUIRED`, « This field is required » |
| `ScheduledEventChannelNotAllowed` | externe avec un `channel_id` non nul, à la création comme au `PATCH` | `channel_id` | inventé (SE8) |
| `ScheduledEventStartInPast` | début dans le passé (`Bot`, création, ou `PATCH` qui change le début) | `scheduled_start_time` | `GUILD_SCHEDULED_EVENT_SCHEDULE_PAST`, « Cannot schedule event in the past. » (SE6) |
| `ScheduledEventEndBeforeStart` | fin qui ne suit pas le début | `scheduled_end_time` | `GUILD_SCHEDULED_EVENT_SCHEDULE_INVALID`, « Cannot schedule event to end before it starts. » (SE6) |
| `InvalidScheduledEventTransition` | transition de statut hors des trois permises | `status` | inventé (SE7) |
| `ScheduledEventFieldFrozen` | `entity_type`, `channel_id` ou `scheduled_start_time` changé sur un événement `ACTIVE` | le champ | inventé (SE9) |
| `InvalidStageScheduledEvent` | `guild_scheduled_event_id` d'une scène qui ne nomme pas l'événement de stage `SCHEDULED` du salon | `guild_scheduled_event_id` | inventé (SI4) |

Un code « inventé » s'écrit `GUILD_SCHEDULED_EVENT_INVALID` (ou `AUTO_MODERATION_INVALID` pour les règles), avec
un message qui dit le cas : la sonde donnera le vrai. L'état ne rend qu'**un** refus à la fois, dans l'ordre du rang 6
de `state.md` : un seul champ figure donc dans ces `50035`.

**Passage à l'externe** (docs, « Modify Guild Scheduled Event » : « `channel_id` is required and must be set to
null », « `entity_metadata` with a `location` field must be provided », « `scheduled_end_time` must be provided »). Un
`PATCH` dont `entity_type` devient 3 doit donc porter `"channel_id": null` : sans la clé, `BASE_TYPE_REQUIRED` sur
`channel_id` ; avec un ID, `ScheduledEventChannelNotAllowed`. Le fake ne remet **pas** le salon à `null` de lui-même
(SE17). Le lieu et la fin sont exigés du corps ou, à défaut, de l'événement, qui n'en a pas tant qu'il n'est pas
externe. `entity_metadata` est ignoré tant que le type d'arrivée n'est pas externe (documenté) ; sa forme reste jugée.

**NetCord ne sait pas faire cette conversion** : `GuildScheduledEventOptions.ChannelId` est écrit en
`WhenWritingNull`, donc jamais `null`. `ModifyGuildScheduledEventAsync` vers `External` échoue contre le fake comme,
d'après les docs, contre Discord : c'est voulu, le test du bot doit le montrer. Un événement externe passe par une
création. Si la sonde montre que Discord accepte la clé absente (SE17), la règle se retourne ici, sans autre effet.

**Scène** (`StageInstanceValidators`, phase 1). Les routes n'ayant pas de portée, le validateur lit `channel_id` du
chemin et répond son `50035` **seul**, avant de lire le corps. `POST` : `channel_id` et `topic` requis (`null` compris,
`BASE_TYPE_REQUIRED`) ; `topic` de 1 à 120 points de code (`MaxTopicLength`) ; `privacy_level` 1 ou 2
(`ENUM_TYPE_COERCE` sinon), 2 par défaut ; `guild_scheduled_event_id` Snowflake ; `send_start_notification` booléen ;
`null` vaut l'absence pour ces trois derniers. `PATCH` : `topic` et `privacy_level` facultatifs, `"topic": null` étant
un `BASE_TYPE_BAD_TYPE` et `"privacy_level": null` étant ignoré. NetCord omet les champs nuls des deux corps.

**Règle** (`AutoModerationValidators.ReadRule`, phase 1, partagé avec le seed). À la création, `name`, `event_type`,
`trigger_type` et `actions` sont requis.

| Champ | Règle |
| --- | --- |
| `name` | 1 à 100 |
| `event_type` | 1, 2 ; `trigger_type` 6 ⇔ `event_type` 2 (AM4) |
| `trigger_type` | 1, 3, 4, 5, 6 ; absent du `PATCH` |
| `trigger_metadata` | objet, nullable ; **requis et non `null` à la création pour 4 et 6** (`BASE_TYPE_REQUIRED`, spec) ; par type : 1 et 6 : `keyword_filter` ≤ 1000 chaînes de 1 à 60, `regex_patterns` ≤ 10 de 1 à 260, `allow_list` ≤ 100 de 1 à 60 ; 4 : `presets` (1, 2, 3, uniques), `allow_list` ≤ 1000 chaînes de 1 à 60 ; 5 : `mention_total_limit` 0 à 50, `mention_raid_protection_enabled` ; 3 : rien. **Chaque clé est nullable** (`null` = absente) et une clé d'un autre type est ignorée, quelle que soit sa valeur. **Aucun contrôle de syntaxe** des jokers ni des regex |
| `actions` | 1 à 5 objets ; `type` 1 à 4 ; `metadata` objet, nullable, absent admis pour 1 et 4, **chaque clé nullable** et une clé étrangère au type de l'action ignorée ; 1 : `custom_message` ≤ 300 (AM3) ; 2 : `channel_id` requis, non `null` ; 3 : `duration_seconds` requis, non `null`, 0 à 2419200, et `trigger_type` 1 ou 5 seulement (AM4) ; 4 : rien |
| `enabled` | booléen ; faux par défaut |
| `exempt_roles`, `exempt_channels` | Snowflakes uniques, 20 et 50 au plus |

NetCord sérialise **toutes** les clés de `trigger_metadata` (`AutoModerationRuleTriggerMetadataProperties`) et de
`metadata` (`AutoModerationActionMetadataProperties`), `null` compris : une action `BLOCK_MESSAGE` arrive avec
`channel_id` et `duration_seconds` à `null`. D'où la règle « nullable, étrangère ignorée » ci-dessus ; la refuser
casserait tout appel de NetCord. Conflits spec ↔ docs (AM3) : la spec rend `actions` facultatif et nullable à la
création et `duration_seconds` nullable, les docs exigent `actions` et donnent une durée à `TIMEOUT` ; le fake suit
les docs sur ces deux points.

**Ce qui dépend du type de déclencheur** (type d'event, `allow_list`, action `TIMEOUT`) est jugé par le validateur à la
création, où le corps porte `trigger_type`. Un `PATCH` ne le porte pas : le validateur juge alors chaque clé de
`trigger_metadata` avec la borne la plus large (`allow_list` ≤ 1000), et l'état juge contre le type de la règle puis
écarte les clés d'un autre type. Écart à la règle « clé étrangère ignorée » : dans un `PATCH` écrit à la main, une clé
étrangère de valeur **invalide** est refusée ; NetCord les envoie à `null`, donc n'y est pas exposé. Un
`trigger_metadata` envoyé remplace toutes les métadonnées : une clé absente redevient vide ou nulle (AM7).

`50035` de l'état : `InvalidAutoModerationAlertChannel`, salon d'alerte qui n'est pas un salon à messages de la guilde
(`actions.N.metadata.channel_id`, inventé, AM6) ; `TooManyAutoModerationRules`, limite de règles du type
(`trigger_type`, inventé, AM2) ; au `PATCH`, `InvalidAutoModerationEventType` (`event_type`, inventé, AM4),
`InvalidAutoModerationTimeout` (`actions.N.type`, inventé, AM4) et `TooManyAutoModerationAllowListEntries`
(`trigger_metadata.allow_list`, `BASE_TYPE_MAX_LENGTH`). L'état n'en rend qu'un à la fois.

### Rendu

- **Événement** : `id`, `guild_id`, `channel_id`, `creator_id`, `creator` (`UserWire`), `name`, `description`,
  `scheduled_start_time`, `scheduled_end_time`, `privacy_level` (2), `status`, `entity_type`, `entity_id` (l'ID de la
  scène d'un événement de stage `ACTIVE`, `null` sinon),
  `entity_metadata` (`{"location": …}` pour un externe, `null` sinon), `image`, `recurrence_rule` (`null`),
  `guild_scheduled_event_exceptions` (`[]`, exigé par la spec), et `user_count` quand la route le demande.
- **Inscrit** : `guild_scheduled_event_id`, `user_id`, `user`, `response` (1 : la spec exige ces deux champs que les
  docs ne citent pas), et `member` avec `with_member=true` s'il est encore membre.
- **Scène** : `id`, `guild_id`, `channel_id`, `topic`, `privacy_level`, `discoverable_disabled` (`false`),
  `guild_scheduled_event_id` (nullable).
- **Règle** : `id`, `guild_id`, `creator_id`, `name`, `event_type`, `trigger_type`, `trigger_metadata` (les clés du
  type, toujours présentes : tableaux vides, `mention_total_limit` 0 ; `{}` pour le type 3), `actions` (`type`,
  `metadata`, `{}` sans valeur), `enabled`, `exempt_roles`, `exempt_channels`.

### Erreurs nouvelles

| `StateFailureKind` | `DiscordError` | Réponse |
| --- | --- | --- |
| `UnknownStageInstance` | `UnknownStageInstance()` | 404 `10067` « Unknown Stage Instance » |
| `UnknownScheduledEvent` | `UnknownGuildScheduledEvent()` | 404 `10070` « Unknown Guild Scheduled Event » |
| `TooManyScheduledEvents` | `MaximumGuildScheduledEvents()` | 400 `30038` « Maximum number of uncompleted guild scheduled events reached (100) » |
| `StageAlreadyOpen` | `StageAlreadyOpen()` | 400 `150006` « The Stage is already open » |
| `ScheduledEventFinished` | `CannotUpdateFinishedEvent()` | 400 `180000` « Cannot update a finished event » |
| `StageCreationFailed` | `FailedToCreateStageForEvent()` | 400 `180002` « Failed to create stage needed for stage event » |
| `UnknownAutoModerationRule` | `UnknownAutoModerationRule()` | 404, code `0`, « 404: Not Found » (AM1 : aucun code documenté) |

Textes : table de `opcodes-and-status-codes.mdx` ; statuts : hypothèses (SE1, SI1). **Non produits**, notés ➖ dans
`errors.md` : `10071` (aucune route n'adresse un inscrit), `20031` et `240000` (le fake ne juge aucun contenu).

**Injectables seulement** : `200000` (`MessageBlockedByAutoModeration()`) et `200001`
(`TitleBlockedByAutoModeration()`), 400 (statut supposé). Le fake ne juge aucun contenu : un test obtient ces refus par
`discord.Rest.Intercept` (ADR 0022, § 6).

### Permissions

Les lignes des événements, des scènes et des règles sont dans « Permission par route ». Appelant `Bot` ; tout refus est
un 403 `50013`.

Permissions du type (docs, « Permissions Requirements ») : stage, celles du modérateur de scène dans le salon ; vocal,
`VIEW_CHANNEL` et `CONNECT` dans le salon ; externe, aucune de plus. Pour un événement de stage ou vocal,
`CREATE_EVENTS` et `MANAGE_EVENTS` sont lues **dans le salon** (overwrites compris) ; pour un externe, dans la guilde.

### Hypothèses

Toutes sont à confirmer (points à attribuer). « tiers » : rapporté par des tiers ou de mémoire, jamais observé par ce
dépôt. Les lignes de parité restent 🟡 « à confirmer » tant que le point n'est pas tranché.

| | Règle retenue | Source |
| --- | --- | --- |
| SE1 | statuts : 404 `10070` (événement inconnu ou d'une autre guilde), 400 `30038`, 400 `180000` | codes documentés ; statuts : hypothèse |
| SE2 | un événement `COMPLETED` ou `CANCELED` est gardé : lisible par son ID avec ses inscrits, absent de la liste et de `GUILD_CREATE`, supprimable (204) ; tout `PATCH`, même vide, répond `180000` | docs : « Once status is set to COMPLETED or CANCELED, the status can no longer be updated » ; le reste : hypothèse |
| SE3 | ordre : `10070`, `50001` (non vu), `50013` (événement tel qu'il est), `180000`, salon d'arrivée (`50035` s'il manque, `10003`, `50024`), `50013` (à l'arrivée), `50035` de l'état, `30038`, `180002` ; à la création, le salon précède donc toute permission. Un salon d'arrivée que le bot ne voit pas, ou vocal sans `CONNECT`, ne répond pas `50001` : il est résolu, puis refusé en `50013` | hypothèse |
| SE4 | un événement dont le bot ne voit pas le salon : omis de la liste, 403 `50001` par son ID (non `10070`), aucun event | docs : lire demande `VIEW_CHANNEL` ; code et silence : hypothèse |
| SE5 | permissions : une seule manquante ⇒ 403 `50013`, `VIEW_CHANNEL` et `CONNECT` d'un événement vocal compris ; `CREATE_EVENTS` et `MANAGE_EVENTS` lues dans le salon ; type ou salon changé : jugées avant et après | permissions et lieu du calcul documentés (« The computed permissions for the user in the `channel_id` associated with the event ») ; statut et double jugement : hypothèse |
| SE6 | début dans le passé et fin avant le début ⇒ 400 `50035`, codes de champ `GUILD_SCHEDULED_EVENT_SCHEDULE_PAST` et `GUILD_SCHEDULED_EVENT_SCHEDULE_INVALID` | tiers |
| SE7 | transition hors de 1 → 2, 2 → 3, 1 → 4 ⇒ 400 `50035` sur `status`, code et texte inventés ; le statut courant redemandé par le bot est accepté (les gestes du seed, eux, le refusent) | transitions documentées ; forme du refus : hypothèse |
| SE8 | `channel_id` inconnu ou d'une autre guilde ⇒ 404 `10003` ; d'un type qui n'est pas celui de l'événement ⇒ 400 `50024` ; champ requis par le type absent ⇒ `50035` `BASE_TYPE_REQUIRED` ; externe avec `channel_id` ⇒ `50035` inventé | exigences documentées ; codes : hypothèse |
| SE9 | sur un événement `ACTIVE`, `entity_type`, `channel_id` et `scheduled_start_time` ne changent plus (400 `50035`) ; le reste se modifie | hypothèse (docs muettes) |
| SE10 | tout `PATCH` accepté donne un `GUILD_SCHEDULED_EVENT_UPDATE`, même sans changement | hypothèse, celle observée pour les salons (UR-010) |
| SE11 | supprimer un salon supprime ses événements, terminés compris : un `GUILD_SCHEDULED_EVENT_DELETE` chacun, avant `CHANNEL_DELETE` | hypothèse |
| SE12 | un événement externe passe `ACTIVE` puis `COMPLETED` à ses heures, par un `GUILD_SCHEDULED_EVENT_UPDATE` chaque fois ; un événement de stage ou vocal ne démarre jamais seul | automatismes de l'externe documentés (« Guild Scheduled Event Status Update Automation ») ; pour un stage ou un vocal, **déduction** : la section ne leur donne aucun début automatique ; les events : hypothèse |
| SE13 | inscrits : survivent au départ du membre ; liste par ID d'utilisateur croissant, `before` l'emporte ; `member` seulement avec `with_member` et pour qui est encore membre ; liste d'un événement terminé servie | docs pour l'ordre et `before` ; le reste : hypothèse |
| SE14 | `user_count` rendu par les deux seules routes qui le demandent, jamais par la Gateway ; `creator` toujours rendu ; `entity_id` : l'ID de la scène tant que l'événement de stage est `ACTIVE`, `null` sinon ; `image` : un hash | docs (`user_count` « if with_user_count » ; `entity_id` « the id of an entity associated with a guild scheduled event », sans dire laquelle ni quand) ; le reste : hypothèse |
| SE15 | `GUILD_SCHEDULED_EVENT_USER_ADD` et `_REMOVE` suivent la visibilité de l'événement ; une inscription ne donne pas de `GUILD_SCHEDULED_EVENT_UPDATE` | hypothèse |
| SE16 | `GET …/scheduled-events` et `guild_scheduled_events` de `GUILD_CREATE` ne rendent que `SCHEDULED` et `ACTIVE` | hypothèse |
| SE17 | `PATCH` qui passe à l'externe : sans la clé `channel_id` ⇒ 400 `50035` `BASE_TYPE_REQUIRED` ; avec `"channel_id": null`, accepté ; le salon n'est jamais remis à `null` d'office | docs (« `channel_id` is required and must be set to null ») ; forme du refus : hypothèse. NetCord n'envoie jamais ce `null` |
| SI1 | statuts : 404 `10067`, 400 `150006`, 400 `180002` | codes documentés ; statuts : hypothèse |
| SI2 | salon inconnu ⇒ 404 `10003` ; salon sans scène, ou d'un autre type, ⇒ 404 `10067` (`GET`, `PATCH`, `DELETE`) ; `POST` sur un salon qui n'est pas un stage ⇒ 400 `50024` | hypothèse |
| SI3 | ordre : accès au salon (`50001`, `CONNECT` compris comme pour toute route de salon vocal), modérateur (`50013`), puis `150006` ou `10067` ; lire ne demande que l'accès | modérateur documenté ; ordre et accès : hypothèse |
| SI4 | `guild_scheduled_event_id` à la création : inconnu ⇒ 404 `10070` ; autre que l'événement de stage `SCHEDULED` du salon ⇒ 400 `50035` inventé ; valide, il **démarre** l'événement, sans demander de permission sur lui : un modérateur de scène sans `CREATE_EVENTS` ni `MANAGE_EVENTS` démarre ainsi l'événement d'un autre | docs : « The guild scheduled event associated with this Stage instance » ; le reste : hypothèse |
| SI5 | démarrer un événement de stage crée la scène : sujet = nom de l'événement, `privacy_level` 2 ; scène déjà ouverte ⇒ `180002`, avant toute écriture des champs du même `PATCH` ; renommer l'événement `ACTIVE` ne change pas le sujet | `180002` documenté, sans cas ; le reste : hypothèse |
| SI6 | fermer la scène termine l'événement lié, même d'un autre, par un modérateur de scène sans `CREATE_EVENTS` ni `MANAGE_EVENTS` ; terminer ou supprimer l'événement ferme la scène ; l'event de la scène précède celui de l'événement. **Exception** : à la suppression du salon, les `GUILD_SCHEDULED_EVENT_DELETE` précèdent `STAGE_INSTANCE_DELETE` (SE11, SI9) | hypothèse |
| SI7 | `privacy_level` 1 (déprécié) accepté et rendu ; `send_start_notification` sans effet, `MENTION_EVERYONE` non jugée | spec pour l'énumération ; écart assumé pour la notification |
| SI8 | `STAGE_INSTANCE_*` et `stage_instances` de `GUILD_CREATE` ne dépendent pas de la vue du salon | hypothèse, celle des états vocaux (UR-214) |
| SI9 | ouvrir ou fermer une scène ne change aucun état vocal ; à la suppression du salon, `STAGE_INSTANCE_DELETE` suit les `GUILD_SCHEDULED_EVENT_DELETE` et précède `CHANNEL_DELETE` ; tout `PATCH` accepté est annoncé | hypothèse (UR-144 pour `suppress`) |
| SI10 | aucun message système de stage n'est écrit : ni `STAGE_START` (27) à l'ouverture, ni `STAGE_END` (28) à la fermeture, ni `STAGE_SPEAKER` (29), ni `STAGE_TOPIC` (31) au changement de sujet | types documentés (`message.mdx`), sans dire quand ni où ils sont postés : hors périmètre (ADR 0022, § 10), écart à mesurer |
| AM1 | règle inconnue, ou d'une autre guilde ⇒ 404, code `0` | aucun code documenté ; à lire sur le vrai Discord |
| AM2 | septième règle `KEYWORD`, ou deuxième d'un autre type ⇒ 400 `50035` sur `trigger_type`, code et texte inventés | limites documentées (« Trigger Types ») ; forme : hypothèse |
| AM3 | `custom_message` jusqu'à 300 caractères (spec) et non 150 (docs) ; `duration_seconds` de 0 à 2419200 ; `mention_total_limit` de 0 à 50 ; `actions` requis à la création et `duration_seconds` requis pour `TIMEOUT` (docs), bien que la spec les rende facultatifs ou nullables ; `trigger_metadata` requis et non `null` à la création d'une règle de type 4 ou 6 (spec, `DefaultKeywordListUpsertRequest`, `UserProfileUpsertRequest`) ; toute autre clé de `metadata` et de `trigger_metadata` nullable | conflits spec ↔ docs : la borne large est retenue comme pour `max_age` (UR-088), l'exigence des docs pour `actions` et `duration_seconds` ; celle de `trigger_metadata` vient de la spec, pas des docs |
| AM4 | `TIMEOUT` hors des déclencheurs 1 et 5, `trigger_type` 6 sans `event_type` 2 (et l'inverse) ⇒ 400 `50035`, codes inventés ; aucune autre combinaison n'est refusée | compatibilités documentées ; forme : hypothèse |
| AM5 | action `TIMEOUT` sans `MODERATE_MEMBERS` ⇒ 403 `50013`, à la création et à tout `PATCH` qui envoie `actions` | permission documentée ; statut et portée : hypothèse |
| AM6 | salon d'alerte hors de la guilde ou sans messages ⇒ 400 `50035` inventé ; rôles et salons exemptés non cherchés ; rien n'est nettoyé à la suppression d'un rôle ou d'un salon | hypothèse |
| AM7 | `trigger_type` d'un `PATCH` ignoré : la spec l'accepte dans ses schémas `…Partial`, les docs ne le listent pas (conflit) ; clé de `trigger_metadata` d'un autre type ignorée ; `trigger_metadata` d'un `PATCH` remplace l'ensemble. Avec NetCord aucune clé n'est absente : il envoie `null` pour les clés non remplies et `mention_raid_protection_enabled: false`, donc un bot qui ne change que `MentionTotalLimit` désactive sans doute la protection anti-raid, sur le vrai Discord aussi ; l'alternative est « `null` = inchangé » (qui ne change rien pour ce booléen, toujours envoyé) ; une regex invalide est **acceptée** (Discord la refuse sans doute : écart assumé, ADR 0022, § 5) | conflit spec ↔ docs sur `trigger_type` ; le reste : hypothèse |
| AM8 | rendu : les clés de `trigger_metadata` du type toujours présentes ; `metadata` d'une action sans valeur = `{}` | spec (champs requis des réponses) ; détail : hypothèse |
| AM9 | les quatre events exigent `MANAGE_GUILD`, jugée au moment du fait | documenté (`auto-moderation.mdx`, `gateway-events.mdx`) |
| AM10 | un `AUTO_MODERATION_ACTION_EXECUTION` par action exécutée, par type d'action croissant ; `message_id` absent d'un message bloqué ; `alert_system_message_id` pour l'action 2 seule ; sans `MESSAGE_CONTENT`, `content` et `matched_content` sont des chaînes vides, `matched_content` à `""` même là où il serait `null`, sauf si le contenu nomme le bot | champs documentés, et chaîne vide sans l'intent (`change-log.mdx`, « Message Content in Auto Moderation events ») ; hypothèse : l'ordre, le `""` là où `matched_content` serait `null` et l'exception de mention (UR-241) |
| AM11 | alerte : message de type 24, d'auteur le membre, un embed `auto_moderation_message` (`description` = le contenu ; champs `rule_name`, `channel_id`, `keyword`, `keyword_matched_content`, `flagged_message_id`) | type 24 documenté ; forme : tiers |
| AM12 | effets d'un déclenchement : `MESSAGE_CREATE` du message non bloqué avant les exécutions ; timeout par `GUILD_MEMBER_UPDATE`, sauté pour le propriétaire et un administrateur ; la durée de la règle remplace un timeout en cours, même plus long ; les membres qui ont `MANAGE_GUILD` ne sont pas exemptés ; un bot ne déclenche rien | hypothèse |

## Permissions

Décision : [ADR 0019](../adr/0019-permissions.md) (proposée). Livrées : les lignes « 05A » (accès au salon, liste des
salons, rôle géré du bot, pins, saisie), « 05B » (rôles, membres, bans, hiérarchie), « 05C » (salons et overwrites),
« 05D » (réactions, réglages de guilde, emojis, stickers, webhooks), « M4-REST-03C » (invitations) de la table
ci-dessous et les messages (M1-REST-03C, « Permissions des messages »). Calcul et refus d'état :
[`state.md`](state.md), « Permissions » ; mécanisme : [`rest-pipeline.md`](rest-pipeline.md), « Permission d'une
route ».

Les deux refus ont le corps ordinaire de Discord : `50001` « Missing Access » (`DiscordError.MissingAccess()`) et
`50013` « Missing Permissions » (`StateFailureKind.MissingPermissions` et `ManagedRole`, en 403 ;
`RolePositionForbidden`, en 400). `Fixture` n'est jamais jugé.

### Place dans l'ordre d'une tentative

Rangs du tableau « Ordre des refus d'une tentative », pour l'appelant `Bot` :

| Rang | Ajout | Refus |
| --- | --- | --- |
| 4 ou 5 bis (portée) | après l'accès à la guilde : accès au salon (05A, toutes les routes de salon), puis permission déclarée par la liaison (au lot de sa famille) | 403 `50001` ; 403 `50013` |
| 7 (opération d'état) | accès à la guilde, accès au salon et permission rejugés ; existence de la cible (`10007`, `10011`, `10008`…) ; permission conditionnelle et hiérarchie ; règles métier | 403 `50013` ; **400** `50013` pour la hiérarchie du lot de positions de rôles |

Sous `/channels/{channel_id}` et sur `/guilds/{guild_id}`, la permission déclarée précède donc le corps ; pour une
sous-ressource de guilde, elle le suit (H1). Une cible inconnue répond son `Unknown *` avant un refus de hiérarchie, et
après un refus de permission déclarée (H2).

**Exception : les deux lots de positions** (`PATCH …/roles`, `PATCH /guilds/{guild_id}/channels`). Au rang 7, après
l'accès et la permission déclarée, le lot est jugé **entrée par entrée, dans l'ordre du tableau** : existence de
l'entrée, puis ses droits ; le premier refus est rendu, rien n'est écrit. Un rôle hors d'atteinte cité **avant** un ID
inconnu répond donc `50013` et non `10011` : c'est l'observé (UR-024, 4 : `[{connu, position 2}, {inconnu, position
1}]`, rôle du bot trop bas ⇒ 400 `50013`). L'entrée d'`@everyone` est ignorée avant tout contrôle, hiérarchie comprise
(observé, UR-024, 1 : 200). À confirmer (UR-024, reste 4) : l'existence avant la hiérarchie **dans** une entrée, et la
réponse à un ID inconnu cité avant un rôle hors d'atteinte (le fake : `10011`).

**Statuts de `50013`.** 400 : la hiérarchie du lot de positions de rôles, seul refus de permission observé (UR-024, 4 ;
`StateFailureKind.RolePositionForbidden`, fabrique `DiscordError.RolePositionForbidden()`). 403 :
tout le reste, permission déclarée de ce même lot (`MANAGE_ROLES` absent) comprise ; documenté pour le seul timeout du
propriétaire ou d'un administrateur (`guild.mdx`, « Modify Guild Member »), supposé ailleurs (H4).

### Permission par route

« Déclarée » : jugée à la portée. « Dans l'opération » : dépend du corps ou de la cible. Source : la page de chaque
ressource des docs, sauf mention. Routes non citées (`GET` d'une guilde, d'un salon, des membres, des rôles, `preview`,
`members/search`, `members-search`) : `RoutePermissions.None`, rien dans l'opération.

| Lot | Route | Déclarée | Dans l'opération |
| --- | --- | --- | --- |
| 05A | toute route sous `/channels/{channel_id}` d'un salon de guilde | — | salon **accessible** (vu, et `CONNECT` ou bot connecté s'il est vocal ou stage), avec l'accès ⇒ 403 `50001` ([`state.md`](state.md), « Vu et accessible ») |
| 05A | `GET /guilds/{guild_id}/channels` | — | salons **non vus** omis ; un salon vocal vu sans `CONNECT` est listé, comme la catégorie d'un enfant vu |
| 05A | `DELETE …/roles/{role_id}` ; `PUT`, `DELETE …/members/{user_id}/roles/{role_id}` ; `roles` de `PATCH …/members/{user_id}` | — | rôle géré du bot : ni supprimé, ni donné, ni retiré ⇒ 403 `50013` (H5). Jugé après `MANAGE_ROLES`, sauf pour `roles` du `PATCH` de membre, où il précède les permissions des champs |
| 05A | `PUT`, `DELETE …/messages/pins/{message_id}` | `PIN_MESSAGES` | — |
| 05A | `GET …/messages/pins` | — | sans `READ_MESSAGE_HISTORY` : page vide, 200 |
| 05A | `POST …/typing` | `SEND_MESSAGES` (H3) | — |
| 05B | `POST …/roles` | `MANAGE_ROLES` | bits accordés ⊆ ceux du bot |
| 05B | `PATCH …/roles/{role_id}` | `MANAGE_ROLES` | rôle sous le bot ; bits ajoutés ⊆ ceux du bot |
| 05B | `DELETE …/roles/{role_id}` | `MANAGE_ROLES` | rôle sous le bot ; rôle géré refusé (H5, dès 05A) |
| 05B | `PATCH …/roles` | `MANAGE_ROLES` (403) | par entrée, dans l'ordre : `@everyone` ignoré ; rôle inconnu ⇒ 404 `10011` ; rôle déplacé, puis position d'arrivée, sous le bot, sinon **400** `50013` (observé, UR-024, 4 ; « Exception » plus haut) |
| 05B | `PUT`, `DELETE …/members/{user_id}/roles/{role_id}` | `MANAGE_ROLES` | rôle sous le bot ; rôle géré refusé (H5, dès 05A) |
| 05B | `PATCH …/members/{user_id}` | — | par champ **envoyé**, qu'il change quelque chose ou non, dans cet ordre : `nick` `MANAGE_NICKNAMES` ; `roles` `MANAGE_ROLES`, chaque rôle ajouté ou retiré sous le bot, rôle géré refusé (H5, jugé avant) ; `mute` `MUTE_MEMBERS` ; `deaf` `DEAFEN_MEMBERS`, tous deux dans le salon vocal actuel du membre (dans la guilde s'il n'est pas en vocal) ; `channel_id` `MOVE_MEMBERS` et `CONNECT` jugés dans le salon d'arrivée, `MOVE_MEMBERS` dans le salon actuel pour une déconnexion, ou dans la guilde pour un salon qui n'est pas un salon vocal de la guilde (refusé ensuite) ; `communication_disabled_until` `MODERATE_MEMBERS` ; `flags` `MANAGE_GUILD` ou `MANAGE_ROLES` ou les trois de modération. Membre sous le bot pour `nick` (documenté) et le timeout, levée comprise (H4) ; **pas** pour `roles` : seuls les rôles donnés ou retirés sont limités (`permissions.mdx`, « Permission Hierarchy »). `roles` du bot lui-même : l'omission de son rôle géré est un retrait, refusé (H5). Le bot renommé par `…/members/{son ID}` est refusé par la hiérarchie : c'est `…/members/@me` qui le permet |
| 05B | `PUT …/members/{user_id}` | `CREATE_INSTANT_INVITE` (H19) | permissions par champ (`nick`, `roles`, `mute`, `deaf`) **non jugées** : le fake n'accepte aucun jeton et la route s'arrête à 403 `50025` ; leur rang par rapport à ce refus n'est pas documenté |
| 05B | `PATCH …/members/@me` | — | `nick` : `CHANGE_NICKNAME` |
| 05B | `DELETE …/members/{user_id}` | `KICK_MEMBERS` | membre sous le bot |
| 05B | `GET …/bans`, `GET …/bans/{user_id}` | `BAN_MEMBERS` ou `VIEW_AUDIT_LOG` | — |
| 05B | `PUT …/bans/{user_id}` | `BAN_MEMBERS` | membre sous le bot ; un non-membre n'a pas de rang ; propriétaire et bot refusés pour tout appelant |
| 05B | `DELETE …/bans/{user_id}` | `BAN_MEMBERS` | — |
| 08A | `GET …/audit-logs` | `VIEW_AUDIT_LOG` | — |
| 05B | `POST …/bulk-ban` | `BAN_MEMBERS` et `MANAGE_GUILD` | membre hors d'atteinte ⇒ `failed_users` |
| 05C | `PATCH`, `DELETE /channels/{channel_id}` | `MANAGE_CHANNELS` | `permission_overwrites` envoyé : `MANAGE_ROLES`, puis les bits (« Overwrites de salon », plus bas) |
| 05C | `PUT`, `DELETE /channels/{channel_id}/permissions/{overwrite_id}` | `MANAGE_ROLES` | `PUT` : les bits (plus bas) ; `DELETE` : aucun |
| 05C | `POST /guilds/{guild_id}/channels` | `MANAGE_CHANNELS` | `permission_overwrites` envoyé : les bits (plus bas) |
| 05C | `PATCH /guilds/{guild_id}/channels` | `RoutePermissions.None` | **par entrée** (`guild.mdx`, « Modify Guild Channel Positions ») : `position` seule ⇒ `MANAGE_CHANNELS` dans la guilde **ou** sur la catégorie parente actuelle, **sans** exiger de voir le salon (H18 pour le code) ; `parent_id` ⇒ salon vu et `MANAGE_CHANNELS` sur le salon et sur la destination, sinon 403 `50001` (documenté) ; `lock_permissions` ⇒ `MANAGE_ROLES` en plus (H18) |
| M4-REST-03C | `GET /channels/{channel_id}/invites` | `MANAGE_CHANNELS` | — |
| M4-REST-03C | `POST /channels/{channel_id}/invites` | `CREATE_INSTANT_INVITE` | `role_ids` non vide : `MANAGE_ROLES` dans la guilde, puis chaque rôle sous le bot (HI1, HI2), après la cible |
| M4-REST-03C | `GET /guilds/{guild_id}/invites` | `MANAGE_GUILD` ou `VIEW_AUDIT_LOG` | jamais de refus de plus : sans `MANAGE_GUILD`, les métadonnées sont omises (documenté, `guild.mdx`) |
| M4-REST-03C | `DELETE /invites/{code}` | sans portée | après `10006` et l'accès à la guilde : `MANAGE_CHANNELS` dans le salon de l'invitation ou `MANAGE_GUILD` ⇒ 403 `50013` (HI3) |
| M4-REST-03C | `GET /invites/{code}` | sans portée | rien : les docs ne citent aucune permission |
| 05D | `PATCH /guilds/{guild_id}` | `MANAGE_GUILD` | — |
| 05D | `POST …/emojis`, `POST …/stickers` | `CREATE_GUILD_EXPRESSIONS` | — |
| 05D | `PATCH`, `DELETE …/emojis/{emoji_id}`, `…/stickers/{sticker_id}` | — | créé par le bot : `CREATE_GUILD_EXPRESSIONS` ou `MANAGE_GUILD_EXPRESSIONS` ; sinon `MANAGE_GUILD_EXPRESSIONS` |
| 05D | `GET …/emojis`, `GET …/stickers`, `GET …/stickers/{sticker_id}` | — | jamais de refus : sans `CREATE_GUILD_EXPRESSIONS` ni `MANAGE_GUILD_EXPRESSIONS`, `user` est omis, créateur compris (`emoji.mdx`, `sticker.mdx`) |
| 05D | `GET …/emojis/{emoji_id}` | — | jamais de refus : `user` rendu avec `MANAGE_GUILD_EXPRESSIONS`, ou avec `CREATE_GUILD_EXPRESSIONS` pour un emoji créé par le bot (`emoji.mdx`, « Get Guild Emoji ») |
| 05D | `PUT …/reactions/{emoji_name}/@me` | `READ_MESSAGE_HISTORY` | si personne n'a encore réagi avec cet emoji, après sa recherche (`10014`) : `ADD_REACTIONS`, puis `USE_EXTERNAL_EMOJIS` pour l'emoji d'une autre guilde que celle du salon (jamais pour un emoji d'application) ; rejoindre une réaction n'exige ni l'un ni l'autre |
| 05D | `DELETE …/reactions/{emoji_name}/{user_id}`, `DELETE …/reactions`, `DELETE …/reactions/{emoji_name}` | `MANAGE_MESSAGES` | — ; `{user_id}` égal à l'ID du bot l'exige aussi à la portée, `…/@me` non |
| 05D | `GET …/reactions/{emoji_name}` | `RoutePermissions.None` | — |
| 05D | `GET`, `POST /channels/{channel_id}/webhooks` ; `GET /guilds/{guild_id}/webhooks` | `MANAGE_WEBHOOKS` (dans le salon ; dans la guilde pour la liste de guilde) | — |
| M4-REST-02C | `POST /channels/{channel_id}/followers` | `RoutePermissions.None` | `MANAGE_WEBHOOKS` dans le salon **visé** (documenté, `channel.mdx`), après son accès ; rien sur le salon suivi au-delà de l'accès (hypothèse, UR-246) |
| 05D | `PATCH`, `DELETE /webhooks/{webhook_id}` | sans portée | après `10015` et l'accès à la guilde du webhook : `MANAGE_WEBHOOKS` dans son salon ⇒ 403 `50013` (H20) ; `PATCH` avec `channel_id` : aussi dans le salon d'arrivée, après ses refus d'accès (H20) |
| M4-REST-07A | `GET /guilds/{guild_id}/scheduled-events` | — | événements non vus omis ; un externe est vu de tous |
| M4-REST-07A | `GET …/scheduled-events/{guild_scheduled_event_id}`, `…/users` | — | événement non vu ⇒ 403 `50001` |
| M4-REST-07A | `POST …/scheduled-events` | — | `CREATE_EVENTS`, plus les permissions du type, lues dans le salon (dans la guilde pour un externe), après la résolution du salon |
| M4-REST-07A | `PATCH`, `DELETE …/scheduled-events/{guild_scheduled_event_id}` | — | événement non vu ⇒ 403 `50001`, puis `MANAGE_EVENTS`, ou `CREATE_EVENTS` si le bot est le créateur, plus les permissions du type ; avant et après quand le type ou le salon change |
| M4-REST-07B | `GET /stage-instances/{channel_id}` | sans portée | salon accessible ⇒ sinon 403 `50001` ; aucune permission de plus |
| M4-REST-07B | `POST`, `PATCH`, `DELETE /stage-instances…` | sans portée | salon accessible, puis `MANAGE_CHANNELS`, `MUTE_MEMBERS` et `MOVE_MEMBERS` dans le salon ⇒ 403 `50013` ; aucune permission sur l'événement lié, qu'il démarre ou se termine |
| M4-REST-07C | les cinq routes `…/auto-moderation/rules…` | `MANAGE_GUILD` | action `TIMEOUT` envoyée : `MODERATE_MEMBERS` dans la guilde |
| 05D | `GET /webhooks/{webhook_id}` | sans portée | rien quand l'application possède le webhook (`webhook.mdx`, « Get Webhook »), donc pour tout webhook entrant du fake ; un webhook de type 2 n'a pas de propriétaire : `MANAGE_WEBHOOKS` dans son salon ⇒ 403 `50013`. `change-log.mdx` (2022-07-13) exige `VIEW_CHANNEL` sur `GET`, `PATCH`, `DELETE /webhooks/{webhook_id}`, au titre des routes « qui exigent `MANAGE_WEBHOOKS` » : le 200 du propriétaire dans un salon qu'il ne voit pas est une hypothèse (UR-200) |
| — | `/webhooks/{webhook_id}/{webhook_token}…` | sans portée | rien : le jeton fait foi |

Les routes de messages ont leur table ci-dessous ; la visibilité des commandes relève de M2-11B, `USE_EXTERNAL_APPS`
de M2-13E : ces tâches ajoutent leurs lignes ici.

Invitations (`Rest/Invites/InvitePermissionTests`), hors des H1 à H20 de l'ADR, à confirmer (UR-216) :

| | Règle retenue |
| --- | --- |
| HI1 | `role_ids` : `MANAGE_ROLES` (documenté, `channel.mdx`) jugé **dans la guilde**, un overwrite de salon ne le donne pas ; une liste vide, `null` ou une chaîne (que la spec admet, sans dire ce qu'elle contient) n'exigent rien |
| HI2 | « cannot assign roles with higher permissions than the sender » lu comme la hiérarchie : chaque rôle strictement sous le plus haut du bot, `ADMINISTRATOR` compris (403 `50013`) ; les bits du rôle ne sont pas comparés à ceux du bot ; `@everyone` et un ID qui n'est pas un rôle de la guilde sont ignorés, comme la liste l'est une fois acceptée |
| HI3 | `DELETE /invites/{code}` avec le seul `MANAGE_CHANNELS` d'un salon que le bot ne voit pas, ou vocal sans `CONNECT` ⇒ 403 `50013` (aucune permission n'y vaut), non `50001` ; `MANAGE_GUILD` supprime sans voir le salon |
| HI4 | `GET /guilds/{guild_id}/invites` liste aussi les invitations des salons que le bot ne voit pas, et `VIEW_AUDIT_LOG` seul omet `uses`, `max_uses`, `max_age`, `temporary`, `created_at` (`expires_at` reste) |

### Permissions des messages

Appelant `Bot`, salon de guilde ; un salon privé et `Fixture` ne sont pas jugés. Tout refus est un 403 qui n'écrit
rien, de code `50013` sauf mention (`160002`, `50173`). « Déclarée » : jugée à la portée, avant le corps, sans consommer de règle `Intercept`, puis rejugée par
l'opération. Opérations : [`state.md`](state.md), « Permissions des routes de messages ». Tests :
`Rest/Messages/MessagePermissionTests`, `MessageMentionPermissionTests`.

| Route | Déclarée | Dans l'opération |
| --- | --- | --- |
| `GET …/messages` | `None` | sans `READ_MESSAGE_HISTORY` : 200, liste vide (documenté) |
| `GET …/messages/{message_id}` | `READ_MESSAGE_HISTORY` (documenté), donc avant `10008` | — |
| `POST …/messages` | `SEND_MESSAGES` (documenté), donc avant le `50008` | `embeds` : `EMBED_LINKS` ; fichiers : `ATTACH_FILES` ; `poll` : `SEND_POLLS` ; puis `IS_VOICE_MESSAGE` : `SEND_VOICE_MESSAGES`, `50173` (HM5) ; réponse : `READ_MESSAGE_HISTORY`, `160002` (documenté), une fois la cible trouvée (HM6) ; forward : accès au salon source (documenté ; doute `160009`, ci-dessous) ; `tts` et mentions : filtrés (HM1, HM7) |
| `PATCH …/messages/{message_id}` | `None` | message d'autrui : `MANAGE_MESSAGES` (documenté pour `flags` ; HM8), après le `50005` d'une édition de contenu ; son message : `EMBED_LINKS` pour des `embeds` envoyés, `ATTACH_FILES` pour des fichiers envoyés, pas `SEND_MESSAGES` (HM9) ; mentions filtrées (HM2) |
| `DELETE …/messages/{message_id}` | `None` | message d'autrui : `MANAGE_MESSAGES` (documenté), après `10008`, avant `50021` |
| `POST …/messages/bulk-delete` | `MANAGE_MESSAGES` (documenté) | — |
| `POST …/messages/{message_id}/crosspost` | `SEND_MESSAGES` (documenté) | message d'autrui : `MANAGE_MESSAGES` (documenté), après `10008`, avant le refus du type de salon |

| | Règle retenue |
| --- | --- |
| HM5 | (UR-213) `permissions.mdx` nomme ces permissions (« Allows for uploading images and files », « Allows sending polls », « Allows sending voice messages ») sans dire le refus. Embeds, fichiers, sondage : 403 `50013` supposé, la table des codes n'ayant rien de plus précis pour eux (ni pour `tts`). Message vocal : 403 `50173` « You cannot send voice messages in this channel. », code documenté que rien ne contredit, mais qu'aucune source ne rattache à la permission ; il est jugé après les autres contenus, donc sans `ATTACH_FILES` c'est `50013`. `EMBED_LINKS` n'est décrit que pour les liens dépliés (« will be auto-embedded ») : son refus d'un embed de la requête est rapporté par des tiers seulement. L'`@everyone` par défaut du fake n'a ni `SEND_POLLS` ni `SEND_VOICE_MESSAGES` (H14) : un bot `botPermissions: 0` doit les recevoir |
| HM6 | (UR-213) la permission d'une réponse suit la recherche de sa cible (« permission conditionnelle » après l'existence, ADR 0019, § 2) et précède le refus d'un message système ; une référence abandonnée (`fail_if_not_exists` faux) n'en demande aucune. Code `160002` « Cannot reply without permission to read message history » : documenté ; statut 403 supposé. Forward : `message.mdx` ne demande que de voir le salon source, mais `160009` « Cannot reference a message without permission to read message history » laisse un doute |
| HM7 | (UR-213) `tts` sans `SEND_TTS_MESSAGES` : message créé, `tts: false`, sans erreur ; `message.mdx` dit la permission requise sans donner le refus |
| HM8 | (UR-213) toute requête sur le message d'autrui qui n'édite pas son contenu demande `MANAGE_MESSAGES`, corps sans `flags` compris |
| HM9 | (UR-213) modifier son propre message ne demande pas `SEND_MESSAGES` ; les permissions d'un contenu ajouté sont celles d'un envoi (les règles implicites de `permissions.mdx` les retirent quand `SEND_MESSAGES` manque). Ces règles retirent aussi `MENTION_EVERYONE` (« Denying `SEND_MESSAGES` implicitly denies `MENTION_EVERYONE`… »), mais le filtre des mentions lit la valeur **calculée** (ADR 0019, § 2) : sans `SEND_MESSAGES`, une édition garde `@everyone` |

`POST …/messages` du bot dans le DM d'un utilisateur qui refuse ses messages (`Seed.SetAcceptsDirectMessages`,
amendement 04S de l'ADR 0004) ⇒ 403 `50007`, réponse et forward compris : après la forme du corps (`50035`, `50006`), avant le
nonce imposé et la référence. L'ouverture du DM et les autres routes ne sont pas refusées. Lieu, statut et rang du refus :
hypothèses (UR-230) ; opération et tableau : [`state.md`](state.md), « DM refusés par un utilisateur ». `50278` n'est pas
produit.

`USE_EXTERNAL_EMOJIS` (amendement 19B de l'ADR 0019) : sans cette permission, l'emoji d'une autre guilde écrit dans
`content` ou un Text Display est réduit à `:nom:`, sans erreur, à la création comme à l'édition par les routes de salon
(premier message d'un post de forum compris), par le jeton d'un webhook entrant et par une interaction (callbacks 4 et 7,
followups, éditions par jeton). Porteur, textes lus et hypothèses HE1 à HE6 : [`state.md`](state.md), « Emojis externes
dans le texte d'un message ». Pour une réaction, c'est un refus (tableau des routes ci-dessus).

### Overwrites de salon

Décision : [ADR 0019](../adr/0019-permissions.md), § 5 ; opérations et ordre des écritures : [`state.md`](state.md),
« Overwrites ». Routes `PUT` et `DELETE /channels/{channel_id}/permissions/{overwrite_id}`
(`Routes/Channels/ChannelRoutes.cs`), validateurs `ChannelValidators.ValidateSetOverwrite` et `ValidateOverwriteId`, liste
d'un corps `ChannelValidators.ReadPermissionOverwrites`. Tests : `Rest/Channels/ChannelOverwrite*Tests.cs`.

- Forme : `id` requis dans une liste (Snowflake) ; `type` `ReadEnumeration` parmi `(0, 1)` (`ENUM_TYPE_COERCE`) ;
  `allow`, `deny` par `FormValidation.ReadPermissionBits` (chaîne ou entier non négatif, sinon `NUMBER_TYPE_COERCE`),
  absents ou `null` = aucun bit ; `permission_overwrites: null` = non envoyé, `[]` = aucun overwrite (à la création
  aussi, donc sans copie de la catégorie).
- Réponse 204 pour `PUT` et `DELETE`.

| Route ou geste | Règle | Réponse |
| --- | --- | --- |
| `PUT …/permissions/{overwrite_id}` ; `permission_overwrites` de `PATCH /channels/{channel_id}` | entrée par entrée, cible puis bits. Bits accordés ou refusés **de plus** que l'entrée en place : tous admis, `MANAGE_ROLES` compris, si un overwrite du salon accorde `MANAGE_ROLES` au bot ; sinon ⊆ ceux du bot dans la guilde ou la catégorie parente (celle d'arrivée si `parent_id` est envoyé), et le bit `MANAGE_ROLES` réservé à `ADMINISTRATOR` ou au propriétaire | 403 `50013` (H16, H17) |
| `permission_overwrites` de `POST /guilds/{guild_id}/channels` | tous les bits ⊆ ceux du bot dans la guilde ; `MANAGE_ROLES` : `ADMINISTRATOR` ou propriétaire ; aucune exception | 403 `50013` (H16, H17) |
| cible inconnue | rôle d'une autre guilde ou inexistant ; utilisateur inconnu | 404 `10011` ; 404 `10013` (H6) |
| `DELETE` d'une cible sans overwrite ; 1 001ᵉ overwrite | — | 404 `10009` ; 400 `30060` (H7) |
| salon privé | les deux routes | 403 `50003` |

Statut « hypothèse » : HO1 à HO5 relèvent d'**UR-209**, HO6 à HO10 d'**UR-212**.

| | Règle retenue |
| --- | --- |
| HO1 | bits jugés d'un overwrite : ceux que l'écriture accorde ou refuse **de plus** que l'entrée stockée de la même cible ; un bit rendu au neutre, une entrée retirée et le `DELETE` ne sont pas jugés, une liste copiée (naissance dans une catégorie, synchronisation, `lock_permissions`) non plus. Les docs disent « can be allowed/denied » sans parler de l'existant ; retenu parce qu'un `PUT` porte l'overwrite entier : jugé en entier, il interdirait de modifier une entrée qui contient déjà un bit que le bot n'a pas |
| HO2 | base : l'**union** de la valeur du bot dans la guilde et de sa valeur calculée dans la catégorie parente (« in the guild or parent channel (if applicable) ») ; l'autre lecture, la catégorie seule quand il y en a une, refuserait un bit que la catégorie retire au bot. La liste du salon visé n'est pas lue |
| HO3 | exception documentée, bit `MANAGE_ROLES` compris (`channel.mdx` : « unless your bot has a `MANAGE_ROLES` overwrite in the channel » ; `change-log.mdx`, 2021-01-22 : « only possible for guild administrators or users with `MANAGE_ROLES` as a permission overwrite in the channel ») ; hypothèses : un overwrite d'un rôle du bot ou d'`@everyone` compte comme le sien ; l'overwrite lu est celui d'avant l'écriture ; elle ne vaut pas à la création d'un salon (`guild.mdx` : « only possible for guild administrators », et aucun salon n'existe) |
| HO4 | `PATCH /channels/{channel_id}` avec `parent_id` et `permission_overwrites` ensemble : la catégorie de la base (HO2) est celle **d'arrivée**, aucune si le salon sort de sa catégorie ; non documenté, retenu parce que les autres champs du même `PATCH` sont jugés contre le salon tel qu'il sera (type converti, `UpdateChannel`). L'autre lecture, la catégorie de départ, ne change qu'un test |
| HO5 | liste d'un corps : une seule passe, entrée par entrée, cible puis bits (une cible inconnue citée après un bit interdit ⇒ `50013`) ; une cible répétée est acceptée, toutes ses occurrences jugées, la dernière écrite. Non documenté ; l'autre lecture, un 400 `50035` pour le doublon, attend une observation |
| HO6 | `type` absent d'un overwrite : déduit de la cible (rôle de la guilde, sinon utilisateur). La spec le dit facultatif, la table des paramètres de `channel.mdx` requis |
| HO7 | `permission_overwrites: []` à la création dans une catégorie : aucun overwrite, pas de copie ; `null` : comme absent |
| HO8 | routes d'overwrites d'un salon privé : 403 `50003`, avant toute permission |
| HO9 | application installée sans utilisateur bot : `app_permissions` = `@everyone` puis son overwrite dans le salon, réduit aux permissions d'une réponse |
| HO10 | `mute`, `deaf` et déconnexion d'un membre : jugés dans son salon vocal actuel ; un déplacement, dans le salon d'arrivée seul. La valeur est l'effective, comme partout (documenté, `permissions.mdx`, « Implicit Permissions » ; ADR 0019, § 1) : sans `VIEW_CHANNEL` ou sans `CONNECT` dans ce salon, le bot n'y a aucune de ces permissions |

### Mentions, voix et events réservés

Décisions de l'[ADR 0019](../adr/0019-permissions.md), § 2 et § 7 ; conception dans [`state.md`](state.md) :
« Ce que la Gateway dit au bot » et, sous « Messages, pins et réactions », « Permissions de mention ». Le lot
de chaque ligne récrit ici ce qu'il livre ; les mentions sont livrées par les trois voies d'écriture (M1-REST-03C,
PAR-PERM-02, PAR-PERM-04).

| Lot | Route ou geste | Règle | Réponse |
| --- | --- | --- | --- |
| livré (M1-REST-03C) | `POST`, `PATCH …/messages` par le bot, en guilde, message d'interaction compris | sans `MENTION_EVERYONE` : ni `mention_everyone`, ni rôle non `mentionable` dans `mention_roles` | 200, message écrit ; jamais d'erreur (HM1) |
| livré (PAR-PERM-02) | `POST /webhooks/{webhook_id}/{webhook_token}`, `PATCH …/messages/{message_id}` par le jeton d'un webhook entrant | la même, sur les permissions du **bot créateur** du webhook dans le salon du message ; à l'exécution, `tts: false` sans son `SEND_TTS_MESSAGES` (HM3) | 200 ou 204 ; jamais d'erreur |
| livré (PAR-PERM-04) | callbacks 4 et 7, followup, éditions par le jeton d'une interaction, quel que soit le message écrit | la même, sur l'`app_permissions` gardée de l'interaction qui écrit ; `tts` à part (ci-dessous) | jamais d'erreur |
| livré (M4-REST-05E) | op 4 du bot qui entre dans un salon sans `CONNECT`, ou plein sans `MOVE_MEMBERS` | demande ignorée | aucun dispatch (HG1, HG2) |
| livré (M4-REST-05E) | `GUILD_BAN_ADD`, `GUILD_BAN_REMOVE` ; `INVITE_CREATE`, `INVITE_DELETE` | envoyés au seul bot qui a `BAN_MEMBERS` ou `VIEW_AUDIT_LOG` ; `MANAGE_CHANNELS` dans le salon | aucun dispatch sinon (HG3) |
| — | `channel_id` de `PATCH …/members/{user_id}` vers un salon plein | accepté : `MOVE_MEMBERS`, exigé par 05B, lève la limite | — (HG4) |

**`tts` d'une interaction** (callback 4, followup ; une édition ne le change pas). Il suit `SEND_TTS_MESSAGES` de celui
dont vient l'`app_permissions`, dans le salon, lu avant la réduction aux permissions d'une réponse, qui n'ont pas ce
bit : le bot s'il est membre de la guilde ; `@everyone` pour une application installée sans utilisateur bot ;
l'invocateur quand la seule installation utilisateur autorise l'interaction, bot membre ou non. En salon privé, `tts`
est gardé. Valeur fixée à la création de l'interaction ; détail et statuts : [`interactions.md`](interactions.md),
« Permissions d'écriture ».

Statut « hypothèse » sauf mention ; points UR attribués par l'orchestrateur à partir du rapport de PAR-PERM-03.

| | Règle retenue |
| --- | --- |
| HM1 | règle documentée (`message.mdx` @ `391bea7` : « role mentions require the role's `mentionable` field to be `true` or the bot to have the `MENTION_EVERYONE` permission ») ; hypothèse : le message est accepté et la mention seulement ignorée, `mention_everyone` faux, rôle absent de `mention_roles` |
| HM2 | la même règle à l'édition, sur les permissions du moment (les docs ne parlent que de la création : « In those creation requests ») ; le porteur est celui de la voie qui édite, non celui qui a créé le message (un message d'interaction édité par une route de salon : le bot) |
| HM3 | webhook entrant créé par un bot : permissions de ce bot dans le salon, overwrites compris (documenté : `message.mdx` ; `change-log.mdx`, 2022-06-29, « including any overwrites ») ; hypothèses : aucune permission s'il a quitté la guilde, valeur calculée, timeout compris, sans règle implicite (le webhook écrit même si son créateur n'a plus `SEND_MESSAGES`) ; `SEND_TTS_MESSAGES` suit la même valeur (documenté : `change-log.mdx`, 2022-06-29 ; hypothèse : `tts: false` sans erreur) |
| HM4 | écriture par une interaction (callbacks 4 et 7, followup, édition par son jeton) : `MENTION_EVERYONE` de l'`app_permissions` (`change-log.mdx`, 2022-06-29 : « When responding to an interaction » ; `receiving-and-responding.mdx` le compte parmi les bits d'une réponse) ; `message.mdx` @ `391bea7` ne cite pas les interactions dans sa liste. Hypothèses : la valeur est celle **envoyée** avec l'interaction, non recalculée pendant la vie du jeton ; elle vaut aussi quand l'interaction écrit un message qu'elle n'a pas créé (callback 7 sur un message ordinaire du bot) |
| HG1 | op 4 vers un salon plein : ignorée sans `MOVE_MEMBERS` (documenté, `voice-connections.mdx`) ; hypothèses : les bots comptent dans la limite, un bot déjà en vocal ailleurs reste où il était, un stage suit la même règle |
| HG2 | op 4 sans `CONNECT` : ignorée de la même façon, sans dispatch ni fermeture (non documenté) |
| HG3 | conditions documentées (`gateway-events.mdx`, « Guild Ban Add », « Guild Ban Remove », « Invites ») ; hypothèses : jugées au moment du fait, `MANAGE_CHANNELS` lu sur la valeur appliquée du salon (overwrites et règles implicites : un salon non vu n'en donne pas) ; un bot qui n'est pas membre de la guilde n'est pas jugé ici, le filtre d'adhésion de la Gateway s'applique |
| HG4 | un membre déplacé par `PATCH` entre dans un salon plein (`MOVE_MEMBERS` lève la limite pour qui déplace, comme pour qui entre) |

### Hypothèses

Statut « hypothèse » sauf mention ; le point UR est attribué par l'orchestrateur à partir du rapport de M4-ADR-19.
Corriger une ligne change l'ordre d'une liaison, une constante de `RoutePermissions` ou la traduction d'un refus.

| | Règle retenue |
| --- | --- |
| H1 | la permission déclarée suit l'accès et précède ou suit le corps comme lui (avant sous `/channels` et sur `/guilds/{guild_id}`, après pour une sous-ressource de guilde) |
| H2 | permission déclarée avant l'existence de la cible ; hiérarchie après elle. Exception : les lots de positions jugent entrée par entrée, existence puis droits (observé pour un rôle hors d'atteinte cité avant un ID inconnu ; le reste à confirmer, UR-024, reste 4) |
| H3 | `POST …/typing` sans `SEND_MESSAGES` ⇒ 403 `50013` (les docs ne citent aucune permission) |
| H4 | refus de hiérarchie : 403 `50013` (kick, ban, timeout, pseudo, don, modification et suppression d'un rôle), le bot lui-même et le propriétaire compris ; seul le lot de positions de rôles répond 400 (observé, UR-024, 4), et rien ne dit que les autres ne font pas de même. Le 403 d'une permission **déclarée** manquante est supposé lui aussi : aucune n'a été observée. La hiérarchie du timeout n'est pas dans la liste des docs (kick, ban, pseudo). Reprend UR-019, UR-027, UR-030 |
| H5 | rôle géré : suppression, don et retrait ⇒ 403 `50013`, même quand rien ne changerait |
| H6 | overwrite dont la cible n'existe pas : rôle ⇒ 404 `10011`, utilisateur ⇒ 404 `10013` ; un utilisateur qui n'est pas membre est accepté |
| H7 | `DELETE` d'un overwrite absent ⇒ 404 `10009` ; 1 001ᵉ overwrite ⇒ 400 `30060` (code documenté, statut supposé) |
| H8 | timeout rendu dans `member.permissions` et `app_permissions` ; un bot en timeout reçoit 403 `50013` sur une route qui exige autre chose que `VIEW_CHANNEL` et `READ_MESSAGE_HISTORY` |
| H9 | salon vocal ou stage **vu** sans `CONNECT` (et sans que le bot y soit connecté) ⇒ 403 `50001` sur toute route du salon, `GET /channels/{channel_id}` compris : les docs n'exigent `CONNECT` que pour lire les messages et disent son refus « implicite » pour le reste. Le salon reste listé par `GET /guilds/{guild_id}/channels` (vu : `permissions.mdx`, « Channel Visibility ») |
| H10 | un salon créé dans une catégorie sans `permission_overwrites` en copie la liste ; modifier la catégorie modifie les enfants de même liste, avec un `CHANNEL_UPDATE` chacun |
| H11 | `permissions` de `GET /users/@me/guilds` : toutes pour le propriétaire et un administrateur |
| H12 | suppression d'un rôle : `CHANNEL_UPDATE` des salons qui perdent son overwrite, après les `GUILD_MEMBER_UPDATE` et avant `GUILD_ROLE_DELETE` |
| H13 | à position égale, le rôle au plus petit ID est le plus haut (`permissions.mdx` : « sorted by id ») |
| H14 | `@everyone` d'une guilde neuve : `DefaultEveryonePermissions`, `USE_EXTERNAL_APPS` compris (documenté : « enabled for servers by default », `change-log.mdx` ; M2-13E en dépend) ; `SEND_POLLS`, `PIN_MESSAGES` et `CREATE_GUILD_EXPRESSIONS` restent absents tant que la valeur n'est pas relevée sur une guilde créée aujourd'hui. Indice : dans `components/reference.mdx`, l'exemple d'un menu d'utilisateurs donne à un membre `"2248473465835073"`, soit la valeur du fake plus les bits 42 à 49 (dont `SEND_VOICE_MESSAGES` et `SEND_POLLS`) ; un exemple ne prouve pas la valeur d'`@everyone` (UR-213) |
| H15 | le rôle géré d'un bot invité porte le nom du bot et `tags.bot_id` ; un bot invité sans permission n'en a pas |
| H16 | « n'accorder que ce qu'on a » (bits ajoutés à un rôle, bits d'un overwrite) ⇒ 403 `50013` ; les docs énoncent la règle sans code |
| H17 | le bit `MANAGE_ROLES` d'un overwrite, accordé ou refusé, est réservé à `ADMINISTRATOR` et au propriétaire (documenté : `guild.mdx`, « Create Guild Channel » ; `change-log.mdx`, 2021-01-22, pour toute écriture d'overwrite), sauf au bot qui a déjà un overwrite `MANAGE_ROLES` dans le salon (HO3) ; hypothèses : le refus est un 403 `50013`, et un `MANAGE_ROLES` **refusé** est jugé comme un accordé |
| H18 | lot de positions de salons : `position` seule sans le droit ⇒ 403 `50013` ; `lock_permissions: true` envoyé avec `parent_id` exige `MANAGE_ROLES` sur le salon, même sans changement de parent (403 `50013`) ; sans `parent_id`, il est ignoré et n'exige rien (les docs ne donnent que le `50001` de `parent_id`) |
| H19 | `PUT …/members/{user_id}` sans `CREATE_INSTANT_INVITE` ⇒ 403 `50013`, après le corps et l'accès, avant `40007` et `50025` |
| H20 | `PATCH`, `DELETE /webhooks/{webhook_id}` sans `MANAGE_WEBHOOKS` ⇒ 403 `50013`, après `10015` et l'accès à la guilde ; au déplacement, la permission est exigée aussi dans le salon d'arrivée (les docs disent « Requires the `MANAGE_WEBHOOKS` permission », sans salon ni rang). `VIEW_CHANNEL` est exigé aussi (`change-log.mdx`, 2022-07-13, qui ne donne pas de code) : sans lui, aucune permission ne s'applique dans le salon et la réponse est le même `50013`, non `50001` (UR-200) |

Choix de M4-REST-05D, hors des H1 à H20 de l'ADR, à confirmer eux aussi (UR-200, avec les deux points de
`VIEW_CHANNEL` des webhooks ci-dessus) :

- une première réaction avec l'emoji d'une autre guilde sans `USE_EXTERNAL_EMOJIS` ⇒ 403 `50013` ; rejoindre une
  réaction externe n'exige rien ;
- un emoji réservé à des rôles que le bot n'a pas est inutilisable (400 `10014`, comme un emoji inaccessible),
  `ADMINISTRATOR` ne les remplace pas et `@everyone` dans la liste l'ouvre à tous les membres ;
- un salon de guilde qui refuse `MANAGE_WEBHOOKS` répond `50013` avant le `50024` d'une catégorie.

Hypothèses propres au lot 05B, qu'UR-192 ne teste pas (**UR-201**) :

- chaque champ **envoyé** d'un `PATCH` de membre exige sa permission, même sans changement ;
- une déconnexion vocale (`channel_id: null`) exige `MOVE_MEMBERS` dans le salon vocal du membre, donc aussi
  `VIEW_CHANNEL` et `CONNECT` (HO10) ; un déplacement exige `CONNECT` dans le salon d'arrivée ;
- lever un timeout demande la même hiérarchie que le poser ; le pseudo d'un membre supérieur ou égal est refusé, le bot
  visé par son ID compris ;
- un rôle trop haut donné ou retiré est refusé même quand rien ne changerait ;
- le ban d'un membre supérieur ou égal est refusé, et le met dans `failed_users` d'un `bulk-ban` ;
- dans le lot de positions de rôles, la position d'arrivée est jugée comme le rôle, et une entrée sans `position` l'est
  aussi.

## Journal d'audit (M4-REST-08A, 08B, 08D, 08E)

Décision : [ADR 0023](../adr/0023-audit-log.md) (proposée). Modèle, origine d'une entrée, enregistreur, lecture et table
des actions par opération : [`state.md`](state.md), section de même nom. Dans `Rest/` : `Routes/AuditLog/`
(`AuditLogRoutes`, `AuditLogValidators`, `AuditLogWire`) et `RestPipeline` (`ReceivesAuditOrigin`,
`CheckAuditLogReason`) ; les lots 08B à 08F n'écrivent que dans l'état et le seed, et le rendu de ce qu'ils ajoutent.

### Route

`GET /guilds/{guild_id}/audit-logs` : sous-ressource de guilde (`RouteScope.Guild`, profil `Denied`,
`AfterValidation`), permission **déclarée** `RoutePermissions.ViewAuditLog`, lecteur de query déclaré par la liaison
(`AuditLogValidators.ReadListQuery`), aucun corps. Ordre : forme du chemin et de la query (un seul `50035`), puis
`10004` ou `50001` (AL1), puis `50013`, puis `ListAuditLog`.

| Paramètre | Lecteur | Règle |
| --- | --- | --- |
| `user_id`, `target_id`, `before`, `after` | `ReadQuerySnowflake` | `target_id` : dans la spec, pas dans les docs (AL3) |
| `action_type` | `ReadQueryInteger` | une valeur de `AuditLogActionTypes` de la spec, recopiée dans `AuditLogValidators`, sinon `BASE_TYPE_CHOICES` (`AddChoices`) ; une action que le fake ne produit pas rend une liste vide (AL2) |
| `limit` | `ReadQueryInteger`, 1 à 100 | 50 par défaut |

Succès : 200. NetCord (`GetGuildAuditLogAsync`) envoie `user_id` et `action_type` s'ils sont donnés, puis `limit=100`,
puis `before=` l'ID de la dernière entrée reçue ; il s'arrête à une page incomplète. Avec `Direction = After` il part
de `after=0`.

### Rendu

`Serialization/AuditLogResponses.cs` (`GuildAuditLogResponse`, `AuditLogEntryResponse`), contexte
`FakeDiscordJsonContext`. `AuditLogEntryResponse` est `sealed` : le dispatch (`AuditLogDispatches`) n'en hérite pas, il
recopie les propriétés de l'entrée sérialisée et ajoute `guild_id` ([`gateway.md`](gateway.md)).

- **Réponse** : huit tableaux **toujours présents** (requis par la spec ; NetCord en fait huit dictionnaires et lève sur
  un `null` ou un ID en double) : `audit_log_entries`, `users`, `webhooks`, `threads`, `guild_scheduled_events`,
  `auto_moderation_rules`, `integrations` et `application_commands`. Les deux derniers sont toujours vides (AL4) ;
  `webhooks` (`WebhookResponse`, **sans `token`**, avec `user`, source d'un type 2 comprise) et `threads` (le DTO d'un fil) portent les
  cibles des entrées rendues qui existent encore ([`state.md`](state.md), « Lecture ») ; `guild_scheduled_events` et
  `auto_moderation_rules` restent vides tant qu'aucune action ne les vise (08F).
- **Entrée** : `id`, `action_type`, `user_id`, `target_id` (chaîne ou `null`, toujours présent) ; `reason` omis quand
  il est nul, `changes` quand il est vide, `options` quand il est nul (`AuditLogWire.ToEntry`).
- `users` contient toujours l'auteur de chaque entrée rendue : `RestAuditLogEntry.User` lève sinon.
- **`options`** (`AuditLogOptionsResponse` : `channel_id`, `count`, `message_id`, `id`, `type`, `role_name`) : toutes
  les valeurs sont des **chaînes** (spec : `additionalProperties: string`), nombres compris : `"count": "3"`,
  `"type": "0"` (rôle) ou `"1"` (membre). NetCord les relit en nombres. `role_name` est omis pour un membre.
- **Changement** (`AuditLogChangeResponse`) : `key` ; `old_value` et `new_value` omis quand le côté est absent
  (documenté). `AuditLogWire.ToJson` écrit la valeur en `JsonElement` par un `Utf8JsonWriter`, d'après le type de
  l'`AuditValue`, dans la forme du champ de l'objet : chaîne, booléen, nombre, instant au format `"O"`, Snowflake et
  permissions en chaîne, tableau de chaînes (`features`), tableau de `{id, name}` avec l'ID en chaîne. Un objet ou une
  liste d'objets (`colors`, `permission_overwrites`, `available_tags`, `default_reaction_emoji`) passe par les DTO des
  routes de cet objet (`RoleWire.ToColors`, `ChannelWire.ToOverwrites`, `ToTags`, `ToReactionEmoji`). Aucune réflexion,
  et `Serialization/` ne connaît pas `State/`. La clé `type` d'un overwrite est un nombre dans `changes` et une chaîne
  dans `options`.

**Objets liés** (`AuditLogWire`) : le DTO que la route de l'objet rend déjà (`WebhookWire`, `ChannelWire`). Le `token`
d'un webhook est omis (`WebhookResponse.Token` nullable, nul ici et pour un type 2) (AL4). À implémenter (08F) : les
événements planifiés et les règles d'auto-modération.

### Raison

| Règle | Où | Statut |
| --- | --- | --- |
| en-tête décodé de son encodage URL ; un échappement mal formé est gardé tel quel | `RestPipeline.ReadAuditLogReason` | documenté (« URL-encoded UTF-8 characters ») |
| vide ou fait d'espaces ⇒ pas de raison, pour l'entrée comme pour le ban | `FakeDiscordState.NormalizeAuditLogReason` | hypothèse (AL12) |
| plus de 512 points de code ⇒ 400 `50035`, `reason` : `BASE_TYPE_MAX_LENGTH`, « Must be 512 or fewer in length. » | `RestPipeline.CheckAuditLogReason`, après le validateur de la route et avant la portée tardive et l'interception ; réponse à part, jamais réunie aux erreurs du corps. Jugée sur les **seules requêtes qui reçoivent une origine** (`state.md`, « Origine ») : appelant bot, méthode autre que `GET`, route sans jeton ; ailleurs l'en-tête est ignoré, quelle que soit sa longueur | borne documentée ; forme, rang et étendue (toute écriture, journalisée ou non ; jamais un `GET`) : hypothèse (AL12) |
| `reason` dans un corps ou une query : ignoré, comme toute clé inconnue | validateurs, rien à faire | documenté (`change-log.mdx`, v10) |
| la raison va à l'entrée de toute opération qui en écrit une | origine | documenté pour les routes que les docs citent ; `DELETE` d'un message, d'un événement planifié et les routes de pins dépréciées : hypothèse (AL12) |

Le pipeline pose l'origine autour de l'appel du handler pour une écriture du bot hors route à jeton (`state.md`,
« Origine » ; [`rest-pipeline.md`](rest-pipeline.md), « Étapes d'une tentative »). La raison d'un ban reste lue par
`BanValidators` : le ban et son entrée la partagent. La note « `X-Audit-Log-Reason` […] rien n'est stocké » de
« Événements planifiés, stages et auto-modération » tombe avec 08F.

### Hypothèses

Chacune garde sa ligne de parité 🟡 « à confirmer » ; « sonde » : jouable par le bot seul (MP-AUDIT-01).

| # | Règle du fake | Statut | Test manuel |
| --- | --- | --- | --- |
| AL1 | guilde inconnue 404 `10004`, sans le bot 403 `50001`, sans `VIEW_AUDIT_LOG` 403 `50013` | permission documentée ; statuts : hypothèse | sonde : lire sans la permission |
| AL2 | `action_type` hors de la liste ⇒ 400 `50035` ; `limit` 0 ou 101 ⇒ `50035` | hypothèse | sonde : `action_type=9999`, `limit=0` |
| AL3 | `before` et `after` ensemble : `before` seul ; `target_id` filtre | ordre de chaque curseur documenté ; le reste : hypothèse (spec seule pour `target_id`) | sonde : les deux curseurs, puis `target_id` |
| AL4 | `users` = auteurs et utilisateurs visés ; `webhooks` et `threads` = cibles des entrées rendues, par ID croissant, même dans un salon que le bot ne voit pas ; webhooks sans `token` ; objets supprimés absents ; `integrations` et `application_commands` vides | fils : documenté (note de « Audit Log Structure ») ; le reste : hypothèse | sonde : relever les huit listes après un ban, un webhook créé puis supprimé |
| AL5 | pas d'entrée sans effet ; pas d'entrée de modification sans clé changée. La `position` n'est pas comparée : un `PATCH /channels` qui ne change qu'elle n'écrit ni 11 ni 16 | hypothèse | sonde : `PATCH` d'un rôle avec son nom actuel ; `PATCH` d'un salon avec sa seule `position` |
| AL6 | n'écrivent rien : message supprimé par son auteur, départ, purge et expulsion d'un ban, contenu d'un salon supprimé, membres d'un rôle supprimé, ban répété, archivage et expirations, invitation réutilisée ou épuisée, désarchivage d'un fil par un message, membres d'un fil | hypothèse | sonde : chaque geste, puis lecture |
| AL7 | fusion : même action, auteur, cible et salon, moins de 5 minutes après la **création** de l'entrée ; `count` additionné ; ID et raison gardés | fusion et absence d'event documentées ; clé, durée et fenêtre fixe : hypothèse (durée rapportée par des tiers) | sonde : deux suppressions à 10 s, puis une troisième après 6 min ; deux salons |
| AL8 | cible de 72, 74, 75 : l'auteur du message (pour le message d'un webhook, l'ID du webhook, qui n'est pas dans `users`) ; de 73 : le salon ; de 26, 27, 40 et 42 : `null` ; de 83 à 85 : la scène, par son ID, le salon étant dans `options.channel_id` | `options` documentées ; cibles : hypothèse | sonde : relever `target_id` (83 à 85 : dans une guilde de test qui a un salon stage) |
| AL9 | un `PATCH` de membre donne 24, puis 25, puis 26 ou 27, une entrée chacune au plus | hypothèse | sonde : pseudo et rôle dans un même `PATCH` |
| AL10 | le pseudo du bot par `…/members/@me` écrit 24, auteur = cible | hypothèse | sonde |
| AL11 | `bulk-ban` : une entrée 22 par banni, même raison | hypothèse | sonde : deux utilisateurs |
| AL12 | raison : vide = absente ; 513 caractères ⇒ `50035` sur une écriture du bot, ignorée sur un `GET` et sur une route à jeton ; prise par `DELETE` d'un message | hypothèse | sonde : 513 caractères sur une expulsion (attendu 400), sur un `GET` (attendu 200) et sur une écriture non journalisée (attendu 400) ; raison sur `DELETE` d'un message d'autrui |
| AL13 | clés de `changes` : pour les actions de comparaison, les champs stockés, non nuls à la création et à la suppression, nommés comme dans la réponse de l'objet (liste exacte : [`state.md`](state.md), « Comparaison ») ; pour 24, `nick`, `communication_disabled_until`, `mute`, `deaf` ; pour 13 à 15, `id`, `type`, `allow`, `deny` | hypothèse (« none are guaranteed ») ; seules `$add` et `$remove` de 25 sont documentées | sonde : créer, modifier, supprimer un salon et un rôle ; pseudo et timeout d'un membre ; overwrite posé, modifié, retiré ; relever les clés |
| AL14 | l'event suit ceux du geste ; `VIEW_AUDIT_LOG` jugée au moment du fait | réserve documentée ; ordre et instant : hypothèse (UR-210 pour l'instant) | sonde : capture Gateway d'un ban et d'une expulsion |
| AL15 | une entrée de plus de 45 jours n'est plus rendue | durée documentée ; borne stricte : hypothèse | non jouable |
| AL16 | positions : actions 16 et 33 avec `count`, sans `changes`, ni 11 ni 31 | types documentés ; qui les écrit : hypothèse | sonde : lot de positions de salons et de rôles |
| AL17 | `permission_overwrites` d'un `PATCH` de salon : une entrée 13, 14 ou 15 par overwrite, en plus de 11 pour le reste ; la 11 d'abord, puis les overwrites ajoutés ou modifiés dans l'ordre de la liste envoyée, puis les retirés dans l'ordre de l'ancienne ; les enfants synchronisés d'une catégorie n'écrivent rien | hypothèse | sonde : un `PATCH` qui change le nom, ajoute, modifie et retire un overwrite ; puis un overwrite posé sur une catégorie qui a un enfant synchronisé |
| AL18 | exécutions d'auto-modération (143 à 145) : `user_id` et `target_id` sont le membre | hypothèse | manuel : faire bloquer le message d'un compte de test |
| AL19 | un webhook modifié ou supprimé par son jeton n'écrit pas d'entrée, même si la requête porte aussi le jeton du bot | hypothèse | sonde : `PATCH` puis `DELETE` par le jeton, avec et sans `Authorization` |
| AL20 | 25 : **une entrée par requête**, avec au plus un `$add` et un `$remove`, chacun portant le tableau de ses rôles ; un `PATCH` qui donne un rôle et en retire un autre écrit une entrée à deux changements, `$add` d'abord | clés et forme documentées (« `$add` and `$remove` as keys », « `new_value` is an array of objects », une entrée = « a single administrative action ») ; NetCord range `Changes` par clé. **Tension déclarée** avec la phrase « in `MEMBER_ROLE_UPDATE` events there is only one change: a member is either added or removed from a specific role », qui décrit le cas d'un seul rôle : le nombre d'entrées pour plusieurs rôles et l'ordre des deux clés sont une hypothèse | sonde : un `PATCH` de `roles` qui donne un rôle et en retire un autre (attendu une entrée 25, `$add` et `$remove` à un rôle chacun), puis un qui en donne deux (attendu une entrée, `$add` à deux rôles) ; si la sonde rend une entrée par rôle, la phrase « only one change » l'emporte |

## Observé, extrapolé, à confirmer

Les identifiants O et E sont ceux que citent le code, les tests et les matrices de parité
(« E12 de l'amendement 05C »). Chaque ligne renvoie au point qui la tranche.

| | Règle | Statut | Point |
| --- | --- | --- | --- |
| O1 | `PATCH /channels/{channel_id}` : `10003`, `50001` avant `50035` | observé | UR-004 |
| O2 | forme et nom vide réunis ; `type` et `parent_id` ensuite, seuls | observé | UR-004 |
| O3 | `type` refusé : `BASE_TYPE_CHOICES`, liste en tuple | observé | UR-004 |
| O4 | salon texte d'une guilde sans `NEWS` : « (0,) » pour 2 et 5 ; type courant ⇒ 200 | observé, reproduit par le fake | UR-004, UR-065 |
| E1 | portée avant la validation sur les autres routes sous `/channels/{channel_id}` | observé le 2026-12-06 pour `POST …/messages` (`10003` et `50001` avant `50006`, corps `{}`) et `PUT …/reactions/{emoji_name}/@me` (`10003` avant l'emoji) ; autres routes et autres refus : extrapolation | UR-011, UR-014 ; UR-062 |
| E2 | portée avant la validation sur les routes sous `/guilds/{guild_id}` | observé le 2026-12-10 pour `PATCH /guilds/{guild_id}` ; démentie pour `POST …/channels` (UR-001) et `PATCH …/members/{user_id}` (UR-019) : le corps y passe avant l'accès ; règle retenue (amendement 05I), livrée, et statut par route : « Ordre de la portée sous `/guilds/{guild_id}` » ; autres sous-ressources : à confirmer | UR-001, UR-019 ; UR-062, UR-132 |
| E3 | ressource secondaire du chemin cherchée après la phase 1 | démentie le 2026-12-06 (UR-014) pour les réactions : le message passe avant la forme de l'emoji (jugée en phase 2). Démentie le 2026-12-10 (UR-019) pour l'utilisateur de `PATCH …/members/{user_id}` : `10013` avant la forme du corps, suivie par un préalable (« Ordre de la portée sous `/guilds/{guild_id}` »). Messages : non probant ; membre (`10007`) et rôles : extrapolation | UR-014, UR-019 ; UR-011, UR-024 |
| E4 | `50109` et query en phase 1, donc après la portée | observé pour le corps ; infirmée le 2026-12-06 (UR-011) pour la query, jugée avant la portée ; le fake la juge avant (pas 2 bis a sur les routes à portée) | UR-004 ; UR-011 |
| E5 | commandes de guilde : validation avant l'accès | hypothèse | UR-048 |
| E6 | routes à jeton : validation avant les règles du jeton | hypothèse | UR-005, UR-041 |
| E7 | ID secondaire mal formé sous un conteneur inconnu ⇒ `10003` | démentie le 2026-12-06 (UR-014) : la forme des ID du chemin passe avant la portée ; le fake rend ce `50035` avant la portée (pas 2 bis a sur les routes à portée) | UR-014 |
| E8 | DM et group DM : clés hors schéma ignorées sans validation | observé pour le DM 1:1 ; group DM : extrapolation | UR-004, UR-064 ; UR-022 |
| E9 | `parent_id` et bornes par type en phase 2 | observé pour `parent_id` ; démentie le 2026-12-10 (UR-010) pour la borne de `topic`, jugée en phase 1 ; plafonds de `bitrate` et `user_limit` en phase 2 : extrapolation | UR-004 ; UR-010 |
| E10 | liste à deux valeurs croissante ; `(2,)` pour un salon non convertible ; liste des types créables à la création | démentie le 2026-12-03 (UR-004, 2ᵉ exécution) pour le salon non convertible et pour la création : tableau de `type`, E15, E16 ; liste à deux valeurs « (0, 5) » d'un salon d'annonces : observée dans une guilde avec `NEWS` (UR-010, 9.c) | UR-004 ; UR-010 |
| E11 | `type` hors énumération : phase 1, `BASE_TYPE_CHOICES` avec la liste de la spec | démentie le 2026-12-03 (UR-004, 2ᵉ exécution) : phase 1 confirmée, mais `ENUM_TYPE_COERCE`, seul et sans liste : tableau de `type`, E14 | UR-004 |
| E12 | `CHANNEL_NAME_INVALID` à la création d'un salon | observé | UR-004 |
| E13 | une requête refusée compte dans son bucket | observé ; non modélisé (M6-02) | UR-004 |
| E14 | `type` : « Lecture d'une énumération » (dix-sept types : les treize des docs, 6, 17, 20 et 21) ; `BASE_TYPE_CHOICES` avec dix valeurs pour 1, 3, 10, 11, 12, 17, 20 | observé au `PATCH` (2026-12-03, 2026-12-06, 2026-12-27) et pour la liste de dix valeurs à la création. Extrapolé : `false`, nombre à fraction dont la valeur est dans l'énumération, chaîne hors `int32` ; liste de dix valeurs pour 17 et 20, et pour 10 et 12 à la création ; lecture de `type` à la création identique au `PATCH` | UR-004 |
| E15 | `CHANNEL_TYPE_CHANGE_INVALID` pour stage, catégorie, forum, media ; en phase 2, seul ; type courant d'un salon non convertible accepté | observé : le refus pour un salon vocal (2026-12-03) et pour un stage, une catégorie et un forum (2026-12-27), la phase 2 et le type courant accepté pour un salon vocal ; extrapolé : media | UR-004, UR-010 |
| E16 | création : `50024` pour 14, `50035` sur `sku_id` pour 6 et sur `application_id` pour 21 ; ces trois refus après un `50035` de forme | observé : les trois réponses (6 et 21 le 2026-12-27) et l'ordre pour 14 ; extrapolé : l'ordre pour 6 et 21, et le refus quand `sku_id` ou `application_id` est fourni | UR-004 |
| E17 | conversion coupe les contraintes de toute la phase 1 (« Coupure par une erreur de conversion ») | observé pour `PATCH /channels/{channel_id}` le 2026-12-06 (E17 « seul `type` coupe » démentie), puis à la création d'un salon et au `PATCH` d'une guilde le 2026-12-27 ; extrapolée aux autres routes (UR-074) | UR-004, UR-074 |
| E18 | salon d'annonces : liste `(0, 5)`, 5 → 0 accepté ; le salon devenu texte annonce `(0,)` | liste et 5 → 0 observés dans une guilde avec `NEWS` (UR-010) ; `(0,)` après la conversion, dans une guilde sans `NEWS` : choix du fake (un salon d'annonces n'y vient que du seed) | UR-067 ; UR-010 |
| E19 | création d'un type 5 (ou 13) dans une guilde sans la fonctionnalité : le fake crée le salon | démentie le 2026-12-10 (UR-010) : le fake refuse (`50035` pour 5, `50024` pour 13), « Types selon les fonctionnalités de la guilde » | UR-010 ; UR-176 |
| E20 | corps qui porte des octets non UTF-8 ou un substitut échappé isolé, dans n'importe quelle chaîne : `50109`, rien écrit. `message.mdx` (« Discord may strip … invalid unicode characters » du contenu) laisse ouvert que Discord retire un substitut isolé au lieu de refuser | hypothèse, sans source pour le refus | UR-162 |

E3 étant démentie pour les réactions, la correction est locale : la forme de l'emoji
est jugée dans l'opération d'état, après le message. E2 l'est pour les sous-ressources de guilde :
leurs liaisons **gardent** leur portée et la déclarent `AfterValidation` (amendement 05I ; retirer la
portée changerait l'éligibilité d'`Intercept`). Une autre route démentie se corrige de même, par sa
liaison ; une portée de salon ne se diffère pas (E1 est observée).

## Hypothèses de l'ADR 0013

Corriger l'un de ces points ne change pas le modèle. Les lignes de parité des lots B et C restent
🟡 « à confirmer » tant que le point n'est pas tranché (PAR-REST-02).

| Lot | Hypothèses | Point |
| --- | --- | --- |
| A — hiérarchie | **observé le 2026-12-06**, plus d'hypothèse : codes de champ et messages des refus de parent (tableau de `parent_id`) ; à la suppression d'une catégorie, `CHANNEL_UPDATE` des enfants avant le `CHANNEL_DELETE` ; les enfants gardent leur position ; aucun `MESSAGE_DELETE` pour les messages d'un salon supprimé | UR-008 |
| B — positions | **observé le 2026-12-10** : position « 1 + max du groupe » ; pas de renumérotation des voisins ; position inchangée par un déplacement ; listing par ID ; `40009` dès que deux entrées portent `parent_id` ; ID inconnu ignoré (204). Restent : position du premier salon d'une guilde neuve ; ordre des `CHANNEL_UPDATE` du lot de positions. Le second `CHANNEL_UPDATE` (catégorie parente) d'un déplacement par `PATCH /channels` est observé et reproduit ; restent l'ancienne catégorie, la sortie d'une catégorie, le `parent_id` inchangé, le lot et la création sous une catégorie (aucun fait de catégorie, à confirmer, UR-178 ; [`state.md`](state.md)) | UR-009, UR-178 |
| C — types | **observé le 2026-12-10**, plus d'hypothèse : la conversion vers les annonces garde le slowmode ; un salon d'annonces prend `rate_limit_per_user` et n'a `default_thread_rate_limit_per_user` qu'une fois posé ; refus de `topic`, `bitrate`, `user_limit` et `default_tag_setting` ; bitrate par défaut 64000 ; tout `PATCH` accepté est annoncé. Restent : conversion appliquée avant les autres champs ; `topic` sur un salon vocal avec une autre valeur, sur un stage et à la création ; statut HTTP de `30013` ; `50008` à l'envoi dans un salon media (traité comme un forum, UR-108) ; les autres champs hors de leur famille validés puis ignorés. La création des types 5, 13 et 16 suit les fonctionnalités de la guilde | UR-010 |

Par REST, « slowmode gardé » et « conversion avant les autres champs » se voient pour 5 → 0 dans toute guilde,
et pour 0 → 5 dans une guilde avec `NEWS`.

## À implémenter

| Tâche | Ce qu'elle change ici |
| --- | --- |
| M4-REST-08F | ADR 0023 : valeurs de `changes` et clés d'`options` des événements planifiés, des scènes et de l'auto-modération, objets liés, statut des hypothèses (« Journal d'audit ») |
| M4-REST-03B | `guild_scheduled_event` de `GET /invites/{code}` : rendu quand `guild_scheduled_event_id` nomme un événement `SCHEDULED` ou `ACTIVE` de la guilde de l'invitation, omis sans erreur sinon (ADR 0022, § 7) |
| M6-02 | quotas : contrôle des buckets avant la portée (E13) |
