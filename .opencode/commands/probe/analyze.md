---
description: Analyse le journal d'une exécution de l'outil de sonde (UR-NNN + chemin absolu du .jsonl) et propose la Réponse du point, les écarts du fake et les tâches à créer, sans rien modifier
agent: discord-prober
subagent: true
model: claude-agent/opus#high
---

Arguments : $ARGUMENTS (un ID `UR-NNN`, puis le chemin absolu du journal `.jsonl` ; plusieurs
paires possibles).

Mode **analyse**, en lecture seule : ne modifie aucun fichier, ne crée pas de worktree, ne
lance que `plan` (pour comparer `plan_hash`), `report`, `jq`, `rg`, `head`, `tail`. Lis
d'abord le résumé `.md`. Interroge le `.jsonl` seulement par chemins précis
(`jq '… | .response_body.type'`), jamais un corps ou un objet entier : il contient les profils
complets des comptes. `head`, `tail` et `rg` ne s'emploient que sur le `.md` ou avec une
extraction `jq` par chemin.

Charge la skill `discord-probe` et suis sa recette « analyser un journal ». Lis le point dans
`docs/user-review.md` (Hypothèse, Procédure, Résultat attendu, Si différent) et les lignes de
`docs/parity/*.md` qui citent ce point.

Rends le rapport au format de la skill, un bloc par point, en français, **sans aucun ID brut, jeton,
ni champ de profil de compte** (`username`, `global_name`, `avatar`, `banner`, `nick`, statut,
activité) : alias seulement. L'orchestrateur reportera la « Réponse » dans `docs/user-review.md`, créera les tâches
et fera aligner le fake, ses tests et les matrices.
