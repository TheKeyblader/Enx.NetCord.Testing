---
description: Fait rédiger une ADR (décision d'architecture) par l'architecte sur un sujet donné
agent: architect
subagent: true
---

Sujet de l'ADR : $ARGUMENTS

Lis les ADR existantes dans `docs/adr/` pour choisir le prochain numéro et éviter les
contradictions (si tu en remplaces une, passe l'ancienne à « Remplacée par NNNN » : c'est la
seule modification permise sur une ADR acceptée). Utilise `docs/adr/0000-template.md`.
Vérifie chaque seam NetCord cité dans la référence `netcord`. Compare au moins deux options et
tranche.

Format court ([ADR 0016](../../docs/adr/0016-documentation-governance.md)) :

- ~300 lignes au plus ; la décision, l'API **publique** proposée et les conséquences, rien
  d'autre. Signatures internes, ordre de validation, messages exacts, consignes
  d'implémentation et tableaux d'hypothèses vont dans `docs/technical/<domaine>.md`, marqués
  « à implémenter (ID) ». Jamais de numéro de ligne ni de sortie d'outil.
- Si le sujet complète une ADR existante, préfère un **amendement** en fin de cette ADR
  (format en bas du modèle : `## Amendement NNX — …`, Statut, Date, Tâche, contexte en 3-5
  lignes, décision, conséquences ; ~80 lignes). Ne réécris jamais le corps d'une ADR acceptée.
- `docs/architecture.md` : une ou deux lignes et un renvoi, pas un résumé.
