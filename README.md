# Enx.NetCord.Testing

> Kit de tests pour bots [NetCord](https://github.com/NetCordDev/NetCord) : un faux Discord en
> mémoire, stateful et déterministe, branché sur les seams publics de NetCord.

**Statut : en construction.** Livrés : une partie du REST (voir [`docs/parity/rest.md`](docs/parity/rest.md)),
les interactions (dont `INTERACTION_CREATE`), le harnais `NetCord.Services` (commandes texte comprises),
une Gateway partielle (voir [`docs/parity/gateway.md`](docs/parity/gateway.md)) et l'intégration Hosting
(host Gateway, bot HTTP). Aucun paquet NuGet publié.

- Démarrage (tester un bot avec `samples/SampleBot`) : [`docs/guides/01-getting-started.md`](docs/guides/01-getting-started.md)
- Gateway : [`docs/guides/03-gateway.md`](docs/guides/03-gateway.md)
- Harnais `NetCord.Services` : [`docs/guides/05-services.md`](docs/guides/05-services.md)
- Hosting (bot Gateway ou HTTP testé avec son host) : [`docs/guides/06-hosting.md`](docs/guides/06-hosting.md)
- Recettes (guilde Community, permissions, emojis personnalisés, fils, sondages, invitations, événements planifiés, scènes, auto-modération, journal d'audit) : [`docs/guides/07-recipes.md`](docs/guides/07-recipes.md)
- Vision : [`docs/vision.md`](docs/vision.md)
- Architecture : [`docs/architecture.md`](docs/architecture.md) · ADR : [`docs/adr/`](docs/adr/)
- Roadmap : [ce qui reste à faire](docs/roadmap.md) et [ce qui est fait](docs/roadmap-done.md)
- Parité Discord : [`docs/parity/`](docs/parity/README.md)

## Parité

Ce que le fake reproduit de Discord est suivi ligne par ligne, avec statut et tests
([méthode et légende](docs/parity/README.md)) : [REST](docs/parity/rest.md),
[Gateway](docs/parity/gateway.md), [interactions](docs/parity/interactions.md),
[erreurs](docs/parity/errors.md).

## Travailler avec opencode

L'agent par défaut est `orchestrator` : il planifie et délègue aux sous-agents
(`architect`, `rest-implementer`, `gateway-implementer`, `interactions-implementer`,
`test-engineer`, `parity-auditor`, `reviewer`, `docs-writer`).

| Commande | Effet |
| --- | --- |
| `/bootstrap` | crée le squelette .NET (jalon M0) |
| `/next [contrainte]` | exécute la ou les prochaines tâches de la roadmap |
| `/implement <ID \| "GET /channels/{channel_id}" \| MESSAGE_CREATE>` | implémente une cible précise |
| `/adr <sujet>` | fait rédiger une ADR |
| `/review [fichiers]` | relecture read-only |
| `/parity/status` | tableau de bord de parité |
| `/parity/audit [rest\|gateway\|interactions\|errors]` | réaudit et met à jour les matrices |
| `/parity/sync` | synchronise sur les dernières versions Discord/NetCord, détecte la dérive |

Dépôts de référence (clonés par opencode, lecture seule) : `netcord`, `discord-api-spec`,
`discord-api-docs`, `fauxcord`, `shardix` — voir `opencode.jsonc`.
