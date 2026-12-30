# Prospera: overall design

**Date:** 2026-12-25, release list revised 2026-12-26. **Status:** direction and approach approved on 2026-12-25.
Release 1 is being finished. **The budget and the forecast are being built now, side by side. Bank feeds are parked.**

**Designs:** [release 1](2026-12-25-release-1-design.md), [budget](2026-12-26-budget-design.md),
[forecast and what-ifs](2026-12-26-forecast-design.md), [demo data](2026-12-26-demo-data-design.md).

Lines marked **(call)** are the author's decisions, not discussed individually. Lines marked **(decided)** in
the later designs were decided at design time.

## Why

Two people want to understand and plan their finances, separately and together, not only record them. Prospera answers:

1. **Where are we now?** Individual and combined positions.
2. **Where are we heading?** The projected position from today's income, spending, assets and debts.
3. **What happens if?** The effect of a decision or a change in circumstances.

It also runs the week-to-week budget.

## Goals

- One set of records, seen per person or for the household, with nothing counted twice.
- Bank data arrives by file import, with manual entry alongside it.
- A weekly envelope budget: one joint budget and one personal budget each.
- A forecast of cash flow, balances, debts, super, tax and net worth over a chosen period.
- What-ifs that can be combined: mortgage, property purchase, job change or leave, car loans, savings, interest rates.
- Financial goals tracked against the forecast.

## Non-goals

- Prospera never moves money and holds no banking credentials.
- No settling up between the two people.
- No GST, company or trust accounting, and no HELP/HECS modelling.
- No tax lodgement or financial advice. Results are estimates, and the app says so beside them.
- No other households in the same deployment.

It has failed, even if it works, when the numbers cannot be explained, the two views disagree, or weekly upkeep is a chore.

## Decisions

| Topic | Decision |
|---|---|
| Visibility | Both people see everything, labelled by owner |
| Hosting | Self-hosted, reachable from the web |
| Bank data | File import first. Automatic feeds later; parked on 2026-12-26 |
| Budget | Pay-cycle safe-to-spend combined with envelopes, run weekly and viewable monthly; unspent money rolls over |
| Shared costs | Paid from a joint account, where there is one |
| Pay | A person may put a set amount into the joint account and keep the rest |
| Tax | Full modelling, a kind at a time |
| First what-ifs | Mortgage, buying property, job change or leave, car loans, savings, interest rates |
| Platform | .NET, configured like Mise, following the Forge standards |

## Approaches considered

| Approach | Trade-off |
|---|---|
| **A. One simulation engine; a scenario is a set of changes to the baseline** (chosen) | More work before the first what-if. Scenarios combine and stay current as real data changes |
| B. A calculator for each decision | First result soonest. Calculators cannot be combined and may disagree |
| C. A full copy of the plan per scenario | Easy to understand. Copies go stale at the next import |

A was chosen because combined what-ifs matter, and because C breaks the single source of truth.

## Architecture

One ASP.NET Core host and PostgreSQL, laid out as Mise is:

```
proto/prospera/**           the API contract
src/Prospera.Contracts      types generated from the proto
src/Prospera.Server         API, data access, sign-in, web pages
src/Prospera.Forecasting    simulation and tax rules; no database or web code
tools/Prospera.DemoData     loads an invented household through the public API; local use only
src/Prospera.AppHost        Aspire: PostgreSQL, mock sign-in and the server
tests/                      unit, integration, end-to-end
```

- **API first.** Pages reach data only through the `/v1` REST routes transcoded from the proto.
- **Pages** are Blazor static SSR with htmx; every action also works as a plain form post ([ADR-0001](../../adr/0001-static-ssr-with-htmx.md)).
- **One household per deployment** ([ADR-0002](../../adr/0002-single-household.md)).
- **No messaging yet (call).** Nothing publishes messages. Bank feeds, when they are taken up, may; if so they use Wolverine (ARCH-030 to 035).
- **No offline cache (call).** Mise has one. Here it would put financial data on more devices, so it needs its own decision.
- **Tools for AI assistants that read, and change only categories and rules** ([ADR-0004](../../adr/0004-assistants-read-only.md), [ADR-0006](../../adr/0006-assistants-change-categories-and-rules.md)), off until each person allows theirs. See [its design](2026-12-26-assistant-access-design.md).

### Money and dates

- Money is a signed 64-bit count of Australian cents. Floating point is never used for money.
- Amounts are signed from the household's side: assets and money in are positive, debts and money out are negative.
- Bank dates are calendar dates without a time. "Today" uses the household's time zone, from configuration, default `Australia/Sydney` **(call)**.

### Forecast engine

Designed in full in the [forecast design](2026-12-26-forecast-design.md). In short:

- Input: a plan (accounts, income, bills, loans, contributions, budgets, assumptions), a start date and an end date. Output: dated events and balances. The same input always gives the same output.
- It steps by date, so daily loan and offset interest, paydays and the 30 June year end all fall correctly.
- A scenario is an ordered list of typed changes to the plan. Applying none gives the baseline.
- Tax rates and thresholds are data per financial year, each with its ATO source. Years without published rates use the latest known ones and are labelled as assumptions.
- Every projected figure can be traced to the events that made it.

## Security and privacy

- **Sign-in:** Entra ID by OIDC with PKCE, following `platform-identity-oidc`. No local passwords.
- **Who gets in:** one role, `member`. The Entra enterprise app requires assignment, and only the people who may see the money are assigned. Everything except health checks, static files and the sign-in callback needs the role.
- **MFA** is enforced in Entra. Enabling it is a deployment step, and the app must not go live before it.
- **Sessions** last as long as the Entra token, usually about an hour, and never more than 12 hours. No refresh token is stored **(call)**.
- **Data kept to a minimum (call):** at most the last four digits of an account number, never the BSB or full number, including inside imported descriptions. Uploaded files are deleted once the import is confirmed, discarded or 24 hours old.
- **Encryption:** TLS in transit. At rest, an encrypted disk or volume for PostgreSQL and encrypted backups are advised; whoever runs it decides.
- **Logs and telemetry** never contain amounts, descriptions, names or file contents.
- **Changes are recorded:** who changed accounts, ownership, balances, imports and rules, and when.

## Releases

Each release gets its own design and plan. Revised on 2026-12-26 for a working interface with graphs, every
kind of account, the budget and the forecast, so releases 2 and 3 are built together straight after release 1, and bank feeds
wait.

| # | Release | Holds | Status |
|---|---|---|---|
| 1 | **Where we are** | Sign-in, accounts, file import, categories, transfers, net worth | Being finished |
| 2 | **This week** | Joint and personal weekly envelopes, month view, recurring income and bills, planned contributions, rollover, safe to spend, split transactions. [Design](2026-12-26-budget-design.md) | **Being built now** |
| 3 | **Where we are heading** | The forecast engine; loans with offset, cards, savings, super; a first tax model (resident tax, Medicare levy, super guarantee, rental property with negative gearing); scenarios for mortgage, interest rates, savings, car loans, job change and leave, and buying property. [Design](2026-12-26-forecast-design.md) | **Being built now** |
| | Demo data | An invented household loaded through the public API, for local use. [Design](2026-12-26-demo-data-design.md) | Being built with 2 and 3 |
| 4 | **Fuller tax** | PAYG withholding formulas, salary packaging, shares with franking and capital gains, selling property, sole trader income, the Medicare family rules | Next |
| 5 | **Long range** | Goals ([design](2026-12-26-goals-design.md)) | Built |
| | Shares | What is held, and how it is doing, from entries and prices by hand ([design](2026-12-26-stocks-design.md)) | Built; a broker's file and fetched prices are later |
| | Interest check | Whether the interest charged on each loan is right ([design](2026-12-26-interest-check-design.md)) | Built |
| | | Retirement | Later |
| | **Automatic bank feeds** | Read-only. The source sits behind an interface so it can be replaced, and feeds share the duplicate checks used by file import. An Open Banking provider brings them ([design](2026-12-30-bank-feeds-design.md)) | **Parked.** Not scheduled; file import carries on meanwhile |

Job change, leave and buying property moved from the old release 5 into release 3, because they are among the
first what-ifs and the engine's change types cover them. What they still lack until release 4 is exact withholding and
capital gains.

## Left to the builder

Internal class structure, database index choices, exact wording, and page layout within the design reference.
