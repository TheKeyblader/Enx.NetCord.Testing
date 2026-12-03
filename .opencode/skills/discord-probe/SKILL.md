---
name: Discord probe
description: Outil de sonde contre le vrai Discord (ADR 0015, tools/Enx.NetCord.Testing.Probe) — recette d'un scénario qui transcrit un point test-manuel de docs/user-review.md, règles de sûreté (jeton jamais stocké, fabrique unique des transports, masquage, cibles), recette d'analyse d'un journal et format du rapport. À charger pour /probe/write, /probe/analyze et tout changement de l'outil.
---

# Sonde contre le vrai Discord

Référence normative : [ADR 0015](../../../docs/adr/0015-real-discord-probe-tool.md). Les noms
de types ci-dessous suivent son « Modèle interne proposé » ; **MP-01A les remplace par les noms
réels** du socle dès qu'il existe (section « Socle » à compléter).

## Ce que fait l'outil, et qui le lance

| Commande | Réseau | Qui |
| --- | --- | --- |
| `list`, `plan <UR-NNN> [--steps …]`, `report <journal.jsonl>` | non, ni configuration ni jeton | agent, utilisateur |
| `configure`, `doctor`, `run <UR-NNN>…`, `sweep` | oui (sauf `configure`) | **utilisateur seul**, hors d'OpenCode |

Forme canonique (seule permise aux agents) :
`dotnet run --project tools/Enx.NetCord.Testing.Probe -- plan UR-004`.

## Règles de sûreté (à vérifier à chaque diff)

1. **Jeton** : saisi sans écho par `run`/`sweep`/`doctor`, jamais stocké ; une clé `Token` dans
   la configuration fait refuser le démarrage. Aucun argument, variable ou fichier pour lui.
2. **Fabrique unique** (`LiveSession`, nom indicatif, un fichier) : seul endroit qui construit
   `HttpClient` vers Discord, `ClientWebSocket`, `WebSocketConnectionProvider` et les clients
   NetCord. Elle refuse si l'entrée standard est redirigée ou si `OPENCODE_SESSION_ID` est
   défini. Le test d'architecture (lecture des sources) le garantit ; ne l'affaiblis jamais.
3. **Tests hors ligne** : transport injecté ; aucune source de configuration, aucun transport
   réel dans `tests/Enx.NetCord.Testing.Probe.Tests/`.
4. **Cibles** : routes et corps n'ont que des `Ref` (aucun ID littéral) ; hôte figé
   (`https://discord.com/api/v10/`, `gateway.discord.gg` ou `resume_gateway_url` reçu) ; guildes
   de la liste blanche ; bans et expulsions seulement sur `Users:*`, jamais l'opérateur.
5. **Masquage** : registre (inscription **avant** l'écriture de l'entrée), balayage littéral,
   fusible sur la forme des jetons de bot (longueurs précises, pas « trois segments » :
   `1.0.0` et `errors.x._errors` ne doivent pas le déclencher), d'interaction
   (`aW50ZXJhY3Rpb246…`) et de webhook. Un jeton altéré ne s'obtient que par
   `SecretRef.Altered()`.
6. **Nettoyage** inscrit à la création de chaque ressource `probe-…`, déroulé dans un `finally`.
7. **Dépendances** : `NetCord` et `Microsoft.Extensions.Configuration{,.UserSecrets,.EnvironmentVariables}`,
   rien d'autre.

## Recette : écrire un scénario (`/probe/write UR-NNN`)

1. Lis le point dans `docs/user-review.md` : **Hypothèse**, **Procédure**, **Résultat attendu**,
   **Si différent**. Le texte du point est la spécification.
2. Crée `Scenarios/UrNNN<Sujet>.cs` et inscris-le au catalogue (à la main, pas de réflexion).
3. Une étape par numéro de la procédure (`"1"`, `"1.a"`, `"1.b"`) ; `Connect`/`Disconnect`
   suffixés (`"2.connect"`, `"A.connect"`).
4. `$CH1`/`$M` → salon et message temporaires de `$G1` (substitution générale, pas un écart).
   `$G2`/`$CH2` ne se substituent pas. Tout autre écart à la procédure : `Deviation("…")`.
5. Attendu **en données** : statut, `code`, chemins `errors.…`, valeurs par chemin ; dispatchs
   attendus et interdits dans une fenêtre ; alternatives nommées (`.Or("…", …)`) pour chaque
   « alternative » ou « fauxcord : … » du point ; `Observe(...)` pour les « noter / copier ».
6. Étape infaisable (jeton utilisateur, OAuth2, action hors Discord) : `NotAutomated("raison")`,
   jamais omise.
7. Coûts : déclare quotas (`Cost.Quota`) et actions destructrices (`Cost.Destructive`) ; le
   reste est déduit (gestes, attentes, `IDENTIFY`).
8. Gestes humains : consigne en anglais, fait observable sur un handle désigné (`.On(handle)`)
   ou le seul connecté.
9. `dotnet run --project tools/Enx.NetCord.Testing.Probe -- plan UR-NNN` : relis la sortie
   (pas d'erreur de plan, coûts justes, nettoyage complet), joins-la au rapport.
10. Liste dans « Points utilisateur » les prérequis nouveaux (compte, guilde, intent à activer).

## Recette : analyser un journal (`/probe/analyze UR-NNN <chemin>`)

1. Lis le résumé `.md`, puis le `.jsonl` avec `jq`/`rg` (chemin absolu fourni ; les journaux
   sont dans `probe-logs/` du checkout principal, ignorés par git).
2. Vérifie que `plan_hash` de `run.start` égale celui de `plan UR-NNN` au commit courant ;
   sinon, signale que le scénario a changé depuis l'exécution.
3. Pour chaque étape : attendu, observé, verdict ; pour un `mismatch`, cite l'alternative
   reconnue et la preuve (`seq`) ; pour un `inconclusive`, la raison et s'il faut relancer
   (`--steps`).
4. Rapproche chaque écart du « Si différent » du point et des lignes de parité notées
   « à confirmer (UR-NNN) ».
5. **Jamais d'ID brut** dans le rapport : alias seulement. Si le journal contient un jeton en
   clair (le fusible aurait dû l'arrêter), signale-le en tête : défaut de masquage à corriger
   et jeton à régénérer.

### Format du rapport d'analyse

```markdown
## UR-NNN — <titre>

- **Exécution** : <date UTC>, outil <version> (<commit>), plan_hash <ok | différent>
- **Réponse proposée** (à coller dans le point) :
  > <date> — sonde (<commit>) : 1 ⇒ <observé> (conforme) ; 2 ⇒ <observé> (différent : …) ; …
- **Écarts** : <étape> — attendu <…>, observé <…> → à changer : <fichier/règle du fake>, <test>
- **Parité** : <ligne> : note « à confirmer (UR-NNN) » à retirer | à remplacer par « … »
- **À relancer** : `run UR-NNN --steps 3,5` — <raison>
- **Tâches à créer** : <ID proposé> — <contenu> — <agent> — <dépendances>
- **Statut proposé du point** : Traité | reste Ouvert (<pourquoi>)
```

## Socle (à compléter par MP-01A)

Noms réels des types, structure des dossiers, API de déclaration d'un scénario avec un exemple
complet (REST pur, UR-004), commandes de test, pièges rencontrés.
