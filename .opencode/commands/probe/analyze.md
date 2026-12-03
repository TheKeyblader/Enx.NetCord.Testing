---
description: Analyse le journal d'une exécution de l'outil de sonde (UR-NNN + chemin absolu du .jsonl) et propose la Réponse du point, les écarts du fake et les tâches à créer, sans rien modifier
agent: discord-prober
subagent: true
model: claude-agent/opus#high
---

Arguments : $ARGUMENTS (un ID `UR-NNN`, puis le chemin absolu du journal `.jsonl` ; plusieurs
paires possibles).

Mode **analyse**, en lecture seule : ne modifie aucun fichier, ne crée pas de worktree, ne
lance que `plan` (pour comparer `plan_hash`), `report`, `jq`, `rg`, `head`, `tail`.

Charge la skill `discord-probe` et suis sa recette « analyser un journal ». Lis le point dans
`docs/user-review.md` (Hypothèse, Procédure, Résultat attendu, Si différent) et les lignes de
`docs/parity/*.md` qui citent ce point.

Rends le rapport au format de la skill, un bloc par point, en français, **sans aucun ID brut ni
jeton**. L'orchestrateur reportera la « Réponse » dans `docs/user-review.md`, créera les tâches
et fera aligner le fake, ses tests et les matrices.
