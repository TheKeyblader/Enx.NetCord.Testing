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

Résumé des § 2, 3 et 5 à 7 de l'ADR 0015, qui **prime** en cas de doute.

1. **Jeton** : saisi sans écho par `run`/`sweep`/`doctor`, jamais stocké ; une clé `Token` dans
   la configuration fait refuser le démarrage. Aucun argument, variable, entrée redirigée ni
   fichier pour lui.
2. **Fabrique unique** (`LiveSession`, nom indicatif, un fichier) : seul endroit qui construit
   `HttpClient` vers Discord, `ClientWebSocket`, `WebSocketConnectionProvider` et les clients
   NetCord. Elle refuse (code de sortie 2) si l'entrée standard est redirigée ou si
   `OPENCODE_SESSION_ID` est défini. Le test d'architecture (lecture des sources) le garantit ;
   ne l'affaiblis jamais.
3. **Ligne de commande stricte** : `list`, `plan` et `report` refusent tout argument inconnu ou
   en trop (une permission `-- plan *` laisse passer n'importe quelle suite).
4. **Tests hors ligne** : transport injecté ; aucune source de configuration, aucun transport
   réel dans `tests/Enx.NetCord.Testing.Probe.Tests/`.
5. **Cibles** : routes et corps n'ont que des `Ref` (aucun ID littéral) ; hôte figé
   (`https://discord.com/api/v10/`, `gateway.discord.gg` ou `resume_gateway_url` reçu) ; guildes
   de la liste blanche ; refus si le bot est membre d'une guilde hors liste (et arrêt sur un
   `GUILD_CREATE` hors liste) ; bans et expulsions seulement sur `Users:*`, jamais l'opérateur ;
   messages privés seulement aux comptes `Users:*`.
6. **Journal** : en-têtes par liste d'inclusion (§ 5), `Authorization` jamais écrit (`auth` dit
   `bot`/`second-bot`/`none`) ; frame d'une guilde tierce journalisée sans `d`
   (`"dropped": "foreign-guild"`) ; fichiers et images base64 remplacés par type et taille.
7. **Masquage** : registre (inscription **avant** l'écriture de l'entrée), balayage littéral,
   puis fusible sur la forme des jetons :
   - bot : `[A-Za-z0-9_-]{23,}\.[A-Za-z0-9_-]{6,}\.[A-Za-z0-9_-]{27,}` (bornes **basses** : un
     segment plus long reste attrapé ; 1ᵉʳ segment = base64 de l'ID, 2ᵉ = horodatage, 3ᵉ =
     signature) ;
   - interaction : préfixe `aW50ZXJhY3Rpb246` (base64 de `interaction:`) ;
   - webhook : `webhooks/<id>/<jeton>` dans une URL ou un chemin, sauf jeton déjà remplacé par
     `<redacted:…>`.
   Faux positifs à couvrir par des tests : `1.0.0` (`tool_version`), chemins pointés
   (`errors.rate_limit_per_user._errors`), placeholders `<redacted:…>`, noms .NET pointés des traces de pile
   (`IWebSocketConnectionProvider.ConnectAsync.…`, dans `netcord.log` ou une exception). Précision de la forme
   « trois segments » de l'ADR § 5, issue de la relecture de MP-ADR-15. Un jeton altéré ne
   s'obtient que par `SecretRef.Altered()`.
8. **Nettoyage** inscrit à la création de chaque ressource `probe-…`, déroulé dans un `finally`.
9. **Confirmation** : `run` affiche bot, guildes et coûts ; pour un scénario destructeur, à
   quota, à effet d'application ou à attente de plus de 2 min, l'accord consiste à taper l'ID
   du scénario. Aucune option ne la saute.
10. **Débit** : séquentiel, 429 respectés (trois reprises), budget de 100 réponses
    401/403/429, arrêt sur un 401 inattendu, budget d'`IDENTIFY` (plan + 50 restants requis,
    arrêt à plan + 10).
11. **Dépendances** : `NetCord` et `Microsoft.Extensions.Configuration{,.UserSecrets,.EnvironmentVariables}`,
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
   clair (le fusible aurait dû l'arrêter), signale-le en tête **sans le recopier** (fichier,
   `seq`) : défaut de masquage à corriger et jeton à régénérer.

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
