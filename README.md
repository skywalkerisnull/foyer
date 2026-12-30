# Foyer

One application for running the family's home.

In French, *foyer* is the hearth, the home and the household. In English it's the room every other room opens off. Foyer is both: one
application, made of parts, that runs as a single container or as a container for each part.

| Part | What it looks after |
|---|---|
| Mise | Recipes, the week's meals, shopping, cooking |
| Prospera | Household money |
| Feeding | A baby's feeds, sleep, medicines, solids |
| Potager (working name) | The garden |
| Tablinum (working name) | Things in the house, their manuals, receipts, warranties and upkeep |

Each part can be left out. All five are in this repository, under `src/Modules`.

## Hosting it at home

You need Docker, PostgreSQL 17, a reverse proxy with a certificate, and an OpenID Connect provider for signing in (Entra ID is what it has been used with).

1. Build the image: `docker build -t foyer:<tag> .`
2. Make a database `foyer`, owned by a user `foyer`, in a PostgreSQL container called `postgres` on a Docker network called `shared`. Prospera needs the extension `btree_gist`: it creates it by itself where that user may, and otherwise an administrator does so once.
3. Copy `deploy/` to the server, `example.env` to `.env` beside it, and change every value.
4. `docker compose up -d`, then point the proxy at port 5620.

The first sign-ins, the camera, the assistant and the room sensors are in [`deploy/`](deploy/feeding/README.md) and [`deploy/lumen.md`](deploy/lumen.md). Back up the database and the volume `foyer-keys` together, keep them away from the server, and guard them: they open everything Foyer holds.
Put it on the internet only with a real sign-in provider, never with the mock one that the tests use.

## Working on it

`CLAUDE.md` has the commands and how it's built. `dotnet build Foyer.slnx`, then `scripts/test.sh`, which needs Docker.

- [The design](docs/design/README.md) and a [clickable mock-up](docs/design/mockup/index.html): what it is, and in what order it is built
- [ADR-0001](docs/adr/0001-modules-run-whole-or-split.md): how one build runs whole or split
- [Research](docs/research/README.md): what was found, with sources

Town list: [GeoNames](https://www.geonames.org/) (CC BY 4.0). Weather data by [Open-Meteo.com](https://open-meteo.com/) (CC BY 4.0).

## Licence

[PolyForm Noncommercial 1.0.0](LICENSE). In short: run Foyer for your own home, read it, change it and share it, for free. You may not make money from it, such as by hosting it for others. The licence itself is what counts, not this summary.

The parts Foyer is built on, and the public figures it quotes, keep their own licences.
