# Prospera

A self-hosted app for two people to see where their money is, separately and together. It is being built in releases; the
first covers accounts, bank file import, categories and net worth.

## Run it locally

You need the .NET 11 SDK and Docker.

```bash
dotnet run --project src/Prospera.AppHost
```

This starts PostgreSQL, a mock sign-in provider and Prospera; open <http://localhost:8093>. Any user name
signs in, except names starting `norole-`, which show what someone without access sees.

## Learn more

- [Overall design](docs/superpowers/specs/2026-12-25-prospera-design.md) and [release 1](docs/superpowers/specs/2026-12-25-release-1-design.md)
- [Decisions](docs/adr/)
- [Before real data goes in](docs/going-live.md)
- [Working on the code](CLAUDE.md)
