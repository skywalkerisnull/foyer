# Prospera

A self-hosted app for two people to see where their money is, what it is doing this week and where it is heading, separately
and together.

- **Where we are:** accounts of every kind, bank file import, categories, transfers, and net worth over time.
- **This week:** joint and personal budgets in weekly envelopes, bills and income found in your transactions, and what is safe
  to spend until the next pay.
- **Where we are heading:** a forecast of net worth, debts, cash and tax, with the events behind each figure. **What if** compares
  changes such as other interest rates, a new job or buying a home with today's plan. These are estimates, not advice.
- **Shares:** what each account holds, what it cost and how it is doing, from what you enter. It never buys or sells, and asks nobody for prices.
- **Finding things:** one search over accounts, shares, transactions, bills, envelopes, goals, what-ifs, people and pages.
- **Your figures elsewhere:** each page of figures, or everything at once, as an Excel file.

It runs today as a test deployment with invented data. [Before real data goes in](docs/going-live.md) says what must happen first.

## Run it locally

You need the .NET 11 SDK and Docker.

```bash
dotnet run --project src/Prospera.AppHost
```

This starts PostgreSQL, a mock sign-in provider and Prospera; open <http://localhost:8093>. Any user name
signs in, except names starting `norole-`, which show what someone without access sees.

## Fill it with an invented household

The demo tool works only with the mock sign-in. While Prospera is running, sign in once as, say, `alex` and choose "I'm new".
Then, in another terminal:

```bash
dotnet run --project tools/Prospera.DemoData -- plan               # prints what it would create, and changes nothing
dotnet run --project tools/Prospera.DemoData -- load --as alex     # about 18 months of history, budgets, a forecast and what-ifs
dotnet run --project tools/Prospera.DemoData -- extend --as alex   # adds what a household loaded earlier doesn't have yet
dotnet run --project tools/Prospera.DemoData -- catch-up --as alex # what the household would have done since, up to today
```

`load` needs an empty Prospera, and leaves a bank file in `demo-import/` for you to import yourself. `extend` can be run again:
it leaves alone what is there. Run the tool without a command to see its options.

## Test it

```bash
scripts/test.sh all     # or one tier: unit, integration, e2e
```

The integration and end-to-end tiers need Docker. Results go to Meridian, and only the verdict it gives back counts. **There is no
Meridian verdict for Prospera yet:** [CLAUDE.md](CLAUDE.md#test-verdicts) says what is needed to get one.

## Learn more

- [Overall design](docs/superpowers/specs/2026-12-25-prospera-design.md), and the designs of [release 1](docs/superpowers/specs/2026-12-25-release-1-design.md),
  the [budget](docs/superpowers/specs/2026-12-26-budget-design.md), the [forecast](docs/superpowers/specs/2026-12-26-forecast-design.md)
  the [demo data](docs/superpowers/specs/2026-12-26-demo-data-design.md) and [search](docs/superpowers/specs/2026-12-26-search-design.md)
- [Decisions](docs/adr/)
- [Before real data goes in](docs/going-live.md), with back-up and restore
- [How pages look and are built](docs/design/README.md)
- [Working on the code](CLAUDE.md)
