# NNNN — Titre court de la décision

> **Format** ([ADR 0016](0016-documentation-governance.md)) : une ADR porte une **décision**, pas
> son implémentation. ~300 lignes au plus. Pas de signatures internes, de numéros de ligne, de
> sorties d'outils, de consignes d'implémentation ni de statuts d'hypothèses : ils vont dans
> [`docs/technical/`](../technical/README.md), les matrices de parité et `docs/user-review.md`.
>
> **Une ADR acceptée est figée** : seuls « Statut » et « Remplacée par » changent. Une nouvelle
> décision donne une nouvelle ADR (qui remplace l'ancienne) ou un amendement (format en bas de ce
> modèle). Jamais de mise à jour pour décrire le code livré : un écart code ↔ ADR qui ne change
> pas la décision se note dans `docs/technical/`.

- **Statut** : Proposée | Acceptée | Remplacée par NNNN | Abandonnée
- **Date** : AAAA-MM-JJ
- **Auteur** : agent `architect` (ou humain)
- **Tâches liées** : M?-…, PAR-…

## Contexte

Le problème, les contraintes (AGENTS.md, vision, seams NetCord vérifiés avec chemin + SHA de la
référence `netcord`), ce qui rend la décision nécessaire.

## Options

### Option A — …

Description, exemple de code, avantages, inconvénients.

### Option B — …

…

## Décision

L'option retenue et pourquoi (critères : fidélité Discord, ergonomie, AOT, déterminisme,
coût de maintenance face à l'évolution de NetCord/Discord).

## API publique proposée

Signatures **publiques** seulement (types et membres visibles du test ou du bot), avec XML doc
résumée. Les types internes et leurs signatures vont dans `docs/technical/<domaine>.md`.

```csharp
// Signatures publiques + XML doc résumée
```

Exemple d'usage dans un test :

```csharp
// pseudo-test
```

## Conséquences

- Positives / négatives.
- Impacts sur `docs/parity/*` (lignes débloquées, ➖ ajoutés).
- Tâches à créer dans `docs/roadmap.md`.

<!--
Format d'un amendement (à ajouter en fin d'ADR ; ~80 lignes au plus ; décision seulement).
NN = deux derniers chiffres de l'ADR, X = lettre suivante (ex. « Amendement 05D »).
Un amendement accepté est figé comme l'ADR.

## Amendement NNX — Titre court

- **Statut** : Proposé | Accepté | Remplacé par …
- **Date** : AAAA-MM-JJ
- **Tâche** : M?-…

### Contexte

Trois à cinq lignes : ce qui rend la décision nécessaire (renvoi au point UR-NNN s'il y en a un,
sans recopier sa réponse).

### Décision

Ce qui change dans la décision de l'ADR, et pourquoi. API publique nouvelle : signatures
publiques seulement.

### Conséquences

Impacts (parité, tâches à créer, fichier de `docs/technical/` à mettre à jour).
-->
