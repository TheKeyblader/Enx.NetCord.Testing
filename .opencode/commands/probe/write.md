---
description: Écrit (ou corrige) les scénarios de l'outil de sonde pour un ou plusieurs points test-manuel (UR-NNN), avec relecture, fusion et instructions de lancement pour l'utilisateur
agent: orchestrator
---

Points : $ARGUMENTS

1. Vérifie que chaque point existe dans `docs/user-review.md`, est `test-manuel` et
   « Ouvert », et que le socle de l'outil existe (MP-01A fait) ; sinon, dis-le et arrête-toi.
   Repère la tâche MP correspondante dans `docs/roadmap.md` (ou crée-la) et passe-la à
   `[~] (discord-prober)`.
2. Crée le worktree de la tâche (section « Worktrees » de l'orchestrateur) et délègue à
   `discord-prober` : points visés, renvoi à la skill `discord-probe` (recette « écrire un
   scénario ») et à l'ADR 0015, sortie de `plan` exigée dans le rapport, définition de « Fini »
   d'`AGENTS.md`.
3. Fais relire par `reviewer` (même worktree), avec la checklist « Outil de sonde » de son
   fichier ; boucle jusqu'à `APPROVE`.
4. Fusionne, relance build/tests/format sur `main`, coche la tâche et déplace-la dans `docs/roadmap-done.md`, reporte les points
   utilisateur (prérequis nouveaux compris).
5. Donne à l'utilisateur les commandes à lancer **dans un terminal hors d'OpenCode**, depuis
   le checkout principal : au tout premier lancement, `-- configure` (les IDs) puis
   `-- doctor` (jeton saisi) ; ensuite
   `dotnet run --project tools/Enx.NetCord.Testing.Probe -- plan <UR>` (facultatif), puis
   `-- run <UR>…` (jeton saisi). Signale les prérequis nouveaux du scénario (comptes,
   guildes, intents à activer). Rappelle de revenir avec
   `/probe/analyze <UR> <chemin absolu du journal>`.
