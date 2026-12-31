---
name: Dotnet test conventions
description: Conventions de tests du dépôt Enx.NetCord.Testing (xUnit v3, nommage, attribut Parity, déterminisme TimeProvider, isolation, tests via les vrais clients NetCord, commandes dotnet test).
---

# Conventions de tests

- Framework des tests **du dépôt** : xUnit v3 (`xunit.v3`), `Microsoft.NET.Test.Sdk`,
  `Microsoft.Extensions.TimeProvider.Testing` (`FakeTimeProvider`). La lib `src/` ne dépend
  d'aucun framework de test (ses assertions lèvent `FakeDiscordAssertionException`).
- Requêtes REST du bot : préférer `discord.Recorded.ShouldHaveRequested…` / `ShouldNotHaveRequested`
  (ADR 0012) au LINQ sur `Recorded.Requests` ; elles valident le motif de route et listent le
  journal en cas d'échec.
- Ce que le bot a écrit dans un salon : après la barrière (`FlushAsync`, ou `WaitForCommandAsync`), lire
  `discord.Messages.In(channelId)` avec `ShouldHaveSent…` ; `Recorded` sert à vérifier la requête elle-même, une
  tentative refusée ou « rien nulle part » (`ShouldNotHaveSent` ne juge qu'un salon).
- Frames Gateway : `await discord.Gateway.FlushAsync(ct)`, puis lire `discord.Recorded.GatewayFrames` avec
  `ShouldHaveDispatched…` / `ShouldHaveSent…` (`ShouldNotHave…`) ; voir `docs/technical/assertions.md`,
  « Assertions sur les frames Gateway ».
- Nommage : classe `<Sujet>Tests`, méthode `Method_Scenario_Expected`.
- Un dossier par domaine (`Rest/Channels`, `Rest/Guilds`, `Gateway`, `Interactions`, `Services`, `Hosting`).
- Attribut `[Parity("<clé de ligne>")]` (défini dans le projet de tests) sur chaque test qui
  couvre une ligne de `docs/parity/*.md` — l'auditeur s'en sert.
- **Toujours passer par l'API NetCord réelle** (`RestClient`, `GatewayClient`,
  `ApplicationCommandService`…) configurée par le fake ; tester un handler interne
  directement n'est autorisé qu'en complément.
- Déterminisme : `FakeTimeProvider` pour heartbeats, expirations de token, rate limits ;
  aucune attente réelle (`Task.Delay`, `Thread.Sleep`, `SpinWait` interdits) ; barrières
  explicites du fake (`FlushAsync`, `WaitForReadyAsync`) avec timeout de garde (5 s) qui échoue
  le test au lieu de bloquer.
- Isolation : une instance `FakeDiscord` par test (`await using`), aucun état statique,
  tests parallélisables.
- Données : préférer les builders `discord.Seed.*` ; IDs déterministes via le générateur de
  Snowflakes du fake.
- **Aides de conformité** des événements planifiés, scènes et règles d'auto-modération (`GuildFeatureShapes`, `using static`) :
  valeurs NetCord comparables, `Same` (JSON), `RefusedAsync`, `FramesOfAsync`, `Enqueue`, `SchemaOf` ; les réutiliser plutôt
  que les recopier.
- **Extraits des guides** : tout extrait C# exécutable de `docs/guides/` a sa copie littérale exécutée dans
  `samples/SampleBot.Tests/Guides/` (namespace `DocGuides`, `using` du guide, API publique seule), sauf s'il est
  déjà exécuté tel quel par un autre test du sample. Copie et guide se modifient dans le même lot : la CI détecte
  une dérive de l'API ou du comportement, pas une modification du texte du guide. CSharpier met en page la copie,
  pas le guide : reporte sa sortie dans l'extrait.
- **Conformité (contrat OpenAPI)** — règle obligatoire pour tout handler REST :
  - Tout handler enregistré dans `RestRoutes.Bindings` exige un scénario dans
    `tests/Enx.NetCord.Testing.Conformance/Rest/` (ou `Interactions/` pour les routes d'interactions et de
    webhooks) : test `[Parity("METHOD /path")]` (clé exacte) qui appelle l'opération **par le vrai `RestClient`**,
    vérifie la forme de l'objet NetCord et **se termine par `ContractAssert.Conforms(discord, "METHOD /path")`**
    (valide toutes les tentatives du journal contre le schéma de la spec épinglée et exige que la route ait été
    atteinte). Ajouter le cas d'erreur principal (`Unknown *`, `[Parity("<code>")]`).
  - **Gateway** : les scénarios vont dans `Conformance/Gateway/` (`[Parity("<EVENT>")]`, vrai `GatewayClient`,
    barrières sous garde de 5 s). La spec ne décrit aucun payload Gateway : les champs sont vérifiés contre
    `events/gateway-events.mdx`, et un objet REST contenu dans un `d` (salon, membre) est validé en mode strict contre
    son schéma par `ThreadShape.Conforms(valeur, "ThreadResponse")`, après retrait des champs propres à la Gateway.
  - La garde `ConformanceTests_EveryImplementedOperation_HasAScenarioTaggedWithItsKey` **échoue** sans ce scénario ;
    un test `Skip`/`SkipUnless`/`SkipWhen` ne compte pas, et un scénario de conformité ne doit **pas** appeler
    `Assert.Skip()` à l'exécution (non détectable par la garde : le test passerait pour une couverture sans en être une). L'extrait couvre toutes les opérations de la spec : aucun fichier de `Contract/` à toucher.
  - Un écart de schéma est un bug du fake (corriger `src/`, ou `Skip` avec raison + ID de tâche et ligne de parité en 🟡).
    Une route hors spec (`InSpecification: false`) n'a pas de contrat.
  - **Mode strict** : `Conforms` rejette toute propriété d'une réponse que le schéma de la spec ne déclare pas
    (à travers `$ref`, `allOf` = union, `oneOf`/`anyOf` = branches qui valident, objets imbriqués, tableaux ; `additionalProperties`
    respecté). Propriété non déclarée = bug du fake **sauf** si `discord-api-docs` la déclare (lacune de la spec) : dans ce
    cas **une seule** entrée dans `Contract/ContractExceptions.cs` (`Schema`, `Property`, `Justification`, `Reference`
    = `developers/….mdx:ligne`, `Operation`, `Task`). Jamais d'exception pour masquer un bug. `ContractExceptionsTests`
    échoue pour une entrée mal formée, déclarée (ou acceptée par `additionalProperties`) désormais par la spec, ou **inutilisée**.
    Règle « morte » : jugée seulement si une réponse **2xx** validée de l'`Operation` contenait une valeur (objet, nombre
    ou chaîne) évaluée contre le `Schema` (comptage par couple opération/schéma) sans qu'aucune réponse n'ait eu besoin de
    l'exception ; un run filtré qui n'atteint pas le couple ne juge rien. **Mais un run filtré qui atteint le couple sans
    jouer le scénario qui a besoin de l'exception échoue à tort** (ex. `InteractionWebhookConformanceTests` +
    `ContractExceptionsTests` : une référence de type 0 est relue sans le forward, `MessageReferenceType=1` est dite
    morte) : relancer tout le projet avant de retirer une entrée. `{}` (annotations seules) = schéma `true`,
    `{"type":"object","properties":{}}` reste fermé.
  - **Valeur d'énumération absente de la spec** mais documentée (ex. `MessageReferenceType` 1) : même liste, mêmes
    champs et mêmes règles, avec `Property: null` et `EnumValue: <entier>` ; `Schema` est **l'énumération elle-même**
    (composant à `enum`, ou à `oneOf`/`anyOf` de `const`), pas l'objet qui la porte. Seule cette valeur de ce composant
    est acceptée : seul le mot-clé qui liste les valeurs est sauté, les autres contraintes restent jugées. L'audit échoue aussi si le schéma n'est pas une énumération ou si la
    spec liste désormais la valeur.
  - **`enum` inline d'une propriété** (le `type` de `GuildChannelResponse` restreint `ChannelTypes`) : entrée avec
    `Property` **et** `EnumValue`, `Schema` = le composant dont les `properties` portent l'`enum`. Elle ne lève que cet
    `enum` pour cette valeur ; l'énumération référencée est jugée à part : une valeur absente des deux listes demande
    deux entrées (salon media, type 16 : `ChannelTypes` et `GuildChannelResponse.type`). Les énumérations imbriquées plus
    profond et les valeurs chaîne ne sont pas couvertes (à étendre au besoin).
  - Régénération après `/parity/sync` (tâche `parity-auditor`/`test-engineer`) :
    `python3 -I tests/Enx.NetCord.Testing.Conformance/Contract/extract-openapi-contract.py <chemin>/discord-api-spec/specs/openapi.json <sha-complet>`,
    relire le diff (= dérive de contrat), puis `dotnet test` ; voir `tests/Enx.NetCord.Testing.Conformance/README.md`.
  - **Errata de la spec** : `apply_errata` du script corrige les inexactitudes connues et échoue dès que la spec change
    (retirer alors l'erratum) : **E-001** (`code` chaîne des erreurs de champ `50035`), **E-002** (`type` 24 et 25 de
    `CollapsibleComponentResponse` et `OverflowMenuComponentResponse`, qui ne déclarent que `id`).
- Commandes :
  - `dotnet test` (tout), `dotnet test --filter "FullyQualifiedName~Gateway"`,
  - `dotnet test --filter "Category=Conformance"`,
  - `dotnet test --collect:"XPlat Code Coverage"`.
