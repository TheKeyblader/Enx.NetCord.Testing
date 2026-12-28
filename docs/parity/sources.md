# Sources de parité épinglées

Mis à jour par `parity-auditor` via `/parity/sync`. Les matrices reflètent **ces** versions.

| Référence (alias opencode) | Dépôt | Branche | SHA | Date du commit | Fichiers suivis |
| --- | --- | --- | --- | --- | --- |
| `discord-api-spec` | discord/discord-api-spec | main | `1d9e9cc2ed937baa4d584a1d0fdc885979ea78cf` | 2026-12-17 | `specs/openapi.json` |
| `discord-api-docs` | discord/discord-api-docs | main | `f97af6638fef6c6a9bf372c22ac8a1bde754b37b` | 2026-12-18 | `developers/events/**`, `developers/interactions/**`, `developers/components/**`, `developers/resources/**`, `developers/topics/permissions.mdx`, `developers/topics/opcodes-and-status-codes.mdx`, `developers/topics/rate-limits.mdx` |
| `netcord` | NetCordDev/NetCord | main | `92e737cb450a819f222d7c43978a7769d084d248` | 2026-12-05 | `NetCord/Rest/RestClient.*.cs`, `NetCord/Gateway/**`, `NetCord/JsonModels/**`, `NetCord/*Interaction.cs`, `NetCord/Components/**`, `NetCord.Services/**`, `Hosting/**` |

Version NuGet ciblée : **1.0.0-beta.30** pour `NetCord`, `NetCord.Services`, `NetCord.Hosting`,
`NetCord.Hosting.Services` et `NetCord.Hosting.AspNetCore` (dernière version des cinq paquets,
vérifiée sur NuGet le 2026-11-26).
La branche `main` de NetCord peut être en avance sur NuGet : en cas d'écart de seam entre
`main` et le package référencé, **le package fait foi** pour le code, `main` sert d'alerte
précoce (tâche `PAR-SEAM-*`).

## Seams NetCord surveillés

À revérifier à chaque synchro qui avance le SHA `netcord` ; un écart donne une tâche `PAR-SEAM-*` de haute priorité.

| Seam ou hypothèse | Ce qui doit rester vrai | Garde |
| --- | --- | --- |
| `IRestRequestHandler`, `IWebSocketConnectionProvider` / `IWebSocketConnection`, `Interaction.CreateFromJson`, `NetCord.JsonModels` | signatures publiques et usage par `RestClient` et `WebSocketClient` | build et tests |
| Échec d'un handler d'événement Gateway (`PAR-SEAM-04`, [ADR 0009](../adr/0009-gateway-fake.md), amendement 09D) | NetCord le journalise au niveau `Error` par l'`IGatewayLogger` **dans le flot d'exécution de la frame** traitée, après une suspension comprise : `DispatchAsync` et `WaitForAsync` ne l'attribuent à une interaction qu'à cette condition | `InteractionHandlerFaultTests.HandlerThrows_AfterARealSuspension_NetCordLogsItInTheFlowOfItsFrame` |
| Handlers et lecture ([ADR 0009](../adr/0009-gateway-fake.md), « Conséquences » ; `PAR-SEAM-*`) | NetCord appelle ses handlers de façon synchrone avant de lire la frame suivante : `FlushAsync` et `WaitForCommandAsync` en dépendent | `TextCommandHarnessTests.FlushAsync_GatewayIdle_NetCordHasCalledItsHandlersSynchronously` |
| Client disposé sans `CloseAsync` ([ADR 0009](../adr/0009-gateway-fake.md) § 9 ; `PAR-SEAM-*`) | disposé hors d'un handler, il ne se reconnecte pas, et la barrière n'attend rien (disposé dans un handler de coupure, NetCord se reconnecte encore : `GatewayReconnectBarrierTests.FlushAsync_ClientDisposedInAHandler_CompletesAfterTheReconnectionNetCordStillMakes`) | `GatewayHandshakeTests.Dispose_ConnectedClientWithoutCloseAsync_NeitherReconnectsNorBlocksTheBarrier` |
| Propriétés publiques de `GatewayClientConfiguration`, `ShardedGatewayClientConfiguration` et `RestClientConfiguration` | la liste est figée : une propriété ajoutée par NetCord serait perdue par la copie que fait la fabrique | `GatewayConfigurationTests.ConfigurationTypes_PublicProperties_AreAllKnownToTheFactory` |

`PAR-SEAM-04` vérifié au SHA épinglé `92e737c` : `NetCord/Gateway/WebSocketClient.cs`, `InvokeEventAsync` appelle les handlers dans la
lecture de la frame, et `HandleTasksAsync` attend leurs tâches puis appelle `LogEventHandlerException` sans changer de flot.

## Inventaire REST embarqué

`src/Enx.NetCord.Testing/Rest/RouteInventory.g.cs` est dérivé hors ligne de `specs/openapi.json` au SHA `discord-api-spec` ci-dessus
(méthode, template, `operationId`, alternatives d'auth). Lors de `/parity/sync`, après avoir avancé ce SHA, le régénérer puis relire le diff :

```bash
python3 tools/generate-route-inventory.py <chemin>/discord-api-spec/specs/openapi.json <SHA-complet-du-commit>
```

Le même fichier embarque aussi `RouteInventory.SnowflakeParameters` : les noms de paramètres de chemin que la spec type `SnowflakeType`
(26 noms @ SHA épinglé), utilisés par les assertions `ShouldHaveRequested…` ([ADR 0012](../adr/0012-agnostic-assertions.md)) pour valider les
valeurs d'un motif de route. Cette liste est régénérée par le même script, donc à chaque `/parity/sync` ; le script échoue si un même nom
est Snowflake sur un chemin et autre chose sur un autre, car il ne pourrait plus le classer.

Le test `SourcesPinTests` échoue si `RouteInventory.SpecificationCommit` ne correspond plus au SHA épinglé ici. Les routes NetCord hors spec
(`Rest/NetCordOnlyRoutes.cs`) se contrôlent à part, contre `NetCord/Rest/RestClient.*.cs` et la section « Routes NetCord hors spec publique » de `rest.md`.

Inspirations (non suivies pour la parité) : `fauxcord` (tomacheese/fauxcord, master),
`shardix` (euandrelucas/shardix, main).

## Journal

| Date | Auteur | Changement |
| --- | --- | --- |
| 2026-11-25 | initialisation | Baselines générées : REST 250 ops (189 exposées par NetCord + 8 routes hors spec), Gateway 13 opcodes / 14 close codes / 8 send events / 82 receive events (71 gérés par NetCord), interactions & composants, erreurs. |
| 2026-11-26 | orchestrator | Version NuGet 1.0.0-beta.30 confirmée pour les cinq paquets ; SHA et matrices inchangés. |
| 2026-11-28 | test-engineer (M1-T-01) | Extrait de contrat OpenAPI commité (`tests/Enx.NetCord.Testing.Conformance/Contract/openapi-contract.json`, 250 opérations @ SHA `discord-api-spec` ci-dessus) : à **régénérer à chaque `/parity/sync`** avec `extract-openapi-contract.py` (procédure : `tests/Enx.NetCord.Testing.Conformance/README.md`), diff = dérive de contrat. Erratum **E-001** appliqué par le script (code des erreurs de champ `50035` : chaîne, pas entier, cf. `errors.md`) : vérifier à chaque sync s'il est encore nécessaire. |
| 2026-12-01 | parity-auditor (/parity/sync) | Sync sans dérive de parité. `discord-api-spec` inchangé (`6542300`) : inventaire REST et contrat OpenAPI non régénérés. `discord-api-docs` `62ab2d5` → `639452b` (#8754) : ancres et liens corrigés dans `gateway-events.mdx`, `application-commands.mdx`, `receiving-and-responding.mdx`, sans changement de comportement. `netcord` `bb5f4e1` → `670c3a8` : 3 commits CI/outillage (global.json, flake.lock, workflows), aucun fichier suivi ni seam modifié. Aucune ligne rétrogradée, aucune tâche créée. |
| 2026-12-11 | parity-auditor (/parity/sync) | Sync sans rétrogradation. `discord-api-spec` inchangé (`6542300`) : inventaire REST et contrat OpenAPI non régénérés. `discord-api-docs` `639452b` → `6f72f03` : (1) objet message : nouveau champ `actor?` (user ayant ajouté le bot, message système `USER_JOIN`) ; (2) `topics/threads.mdx` : l'édition d'un thread exige désormais `SEND_MESSAGES_IN_THREADS` (réouverture et changement de `name`/`archived`/`auto_archive_duration`), `MANAGE_THREADS` requis si `locked` ; (3) CDN : format `.avif` ajouté (`reference.mdx`, hors périmètre du fake) ; (4) lien Social SDK dans `webhook-events.mdx`. Aucun event Gateway, opcode, close code, interaction ni composant modifié. `netcord` `670c3a8` → `92e737c` : `Platform.VR` et `ConnectionPropertiesProperties.VR` (propriétés IDENTIFY, `NetCord/Gateway/`), support Dave 1.3.0 (voix, hors périmètre), renovate/NuGet ; aucun seam (`IRestRequestHandler`, `IWebSocketConnection*`, `Interaction.CreateFromJson`, JsonModels) ni `RestClient.*` modifié. Tâche : PAR-REST-10 (`actor` et permissions d'édition de thread, à intégrer aux tâches M4 concernées). |
| 2026-12-20 | parity-auditor (/parity/sync) | **Spec** : dérive observée à `1d9e9cc` (2026-12-17, 3 commits « Automated spec update » ; pin laissé à `6542300`) : aucun chemin ni opération ajouté/retiré (diff des 250 opérations vide) ; schémas : nouveaux composants `CollapsibleComponentForMessageRequest`/`CollapsibleComponentResponse`, `CollapsibleItemRequest`, `OverflowMenuComponentForMessageRequest`/`OverflowMenuComponentResponse`, `OverflowMenuGroupRequest`, `MenuActionItemComponentForMessageRequest`, `MenuActionItemStyleTypes`, `ColorPickerComponentForModalRequest`, `ThumbnailComponentSizes` (+ champ `size` de `ThumbnailComponentForMessageRequest`), types de composant 24, 25, 26, 28 ; unions de messages (`ActionRow`, `Section`, `Container`, `Label` de modal) élargies. **Le pin de la spec n'est pas avancé** (reste `6542300`) : `SourcesPinTests` exige que `RouteInventory.SpecificationCommit` et le contrat OpenAPI soient régénérés avec le nouveau SHA (tâche PAR-REST-13) ; le contrat commité garde donc la spec ancienne. **Docs** `6f72f03` → `f97af66` : composants Overflow Menu (25), Menu Action Item (26), Collapsible (24), Color Picker (28, modal), `size` de Thumbnail ; `POLL_RESULT` : `guild_id` dans `message_reference` du message de résultat de sondage (type 46) ; `threads.mdx` : Join/Add/Leave/Remove Thread Member utilisables sur un thread archivé (qui reste archivé), l'envoi d'un message désarchive (le verrou modérateur n'est plus mentionné) ; `channel.mdx` : édition de thread (`archived` faux) exige `SEND_MESSAGES_IN_THREADS` (confirme PAR-REST-10). Aucun event Gateway, opcode, close code ni type d'interaction modifié. **NetCord** inchangé (`92e737c`) : aucun des nouveaux composants n'est exposé ; aucun seam modifié. Rétrogradés : `component:9` Section et `component:17` Container ✅ → 🟡 (schema drift). Nouvelles lignes ➖ : `component:24`, `25`, `26`, `28`. Les lignes `component:*` citent cette spec non épinglée jusqu'à PAR-REST-13 ; les docs épinglées (`f97af66`) suffisent à justifier les ➖ et les rétrogradations. **Correction de base** : les compteurs de `interactions.md` avaient été comptés sur la colonne `Tests` pour les tables sans colonne `NetCord` (`field:*`, `rule:*`, harnais) ; la base correcte avant ce lot était ✅ 29 · 🟡 61 · ⬜ 8 · ➖ 2, après lot ✅ 27 · 🟡 63 · ⬜ 8 · ➖ 6 (104 lignes). `rest.md` et `gateway.md` pourraient avoir le même biais (tables à 5 colonnes) : recomptage rattaché à PAR-REST-11. `rest.md` : les notes de dérive sur l'union `components` des routes de messages, callbacks et followups sont **reportées à PAR-REST-13** (pas de note ajoutée ici). Tâches : PAR-REST-13 (avancer le pin de la spec à `1d9e9cc`, régénérer `RouteInventory.g.cs` et le contrat OpenAPI) ; PAR-INT-03 (composants 24, 25, 26, 28 : refus `50035` cohérent dans les unions de message, Color Picker dans un `Label` de modal ; décider si `component:9` et `component:17` repassent ✅) ; PAR-REST-12 (`message_reference.guild_id` du message de résultat de sondage type 46 ; Join/Add/Leave/Remove Thread Member sur un thread archivé sans le désarchiver ; l'envoi d'un message désarchive). |
| 2026-12-28 | parity-auditor (lot PAR-INT-01 : PAR-INT-02, PAR-GW-02/03/04/07, PAR-SEAM-04) | Audit documentaire, **aucun SHA avancé**. Events gérés par NetCord @`92e737c` : **74** lignes `✔` sur 82 dans `gateway.md`, soit 71 `case` de dispatch dans `GatewayClient.cs` plus `HELLO`, `RECONNECT` et `INVALID_SESSION` (opcodes) ; le « 71 » de l'entrée du 2026-11-25 ne comptait que les `case`. Seams surveillés inscrits ci-dessus. Têtes observées : `netcord` au pin ; `discord-api-docs` en avance (`391bea7`, 2026-12-23 : `components/reference.mdx`, `webhook-events.mdx`, `topics/permissions.mdx`, `oauth2.mdx`, `rpc.mdx`, `voice-connections.mdx` changés ; `gateway-events.mdx` et `interactions/` retouchés sans changement de comportement), à traiter par `/parity/sync`. |
| 2026-12-28 | PAR-REST-13 | **Pin de la spec avancé** : `discord-api-spec` `6542300` → `1d9e9cc` (3 commits) ; inventaire REST et contrat OpenAPI régénérés. Aucune opération ajoutée ou retirée (250 de part et d'autre). Schémas : composants 24 (Collapsible), 25 (Overflow Menu), 26 (Menu Action Item, requête) et 28 (Color Picker, `Label` de modal) ; `size` de miniature en requête seulement. Erratum **E-002** du contrat (`CollapsibleComponentResponse` et `OverflowMenuComponentResponse` ne déclarent pas `type`), ajouté (`d502f110`) ; **E-001** et les exceptions de `ContractExceptions` restent nécessaires. Notes « Schema drift @1d9e9cc » sur 12 lignes de `rest.md`. Aucune rétrogradation. Têtes de `discord-api-docs` et `netcord` non traitées par ce lot. |
