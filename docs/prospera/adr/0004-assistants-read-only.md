# ADR-0004: AI assistants may read, through a server of their own

**Status:** Accepted, 2026-12-26. Amended 2026-12-30 by [ADR-0006](0006-assistants-change-categories-and-rules.md): they may also add and rename categories, and add rules, and each person decides for themselves rather than all together.

## Context

The household wants to ask an AI assistant about its money. Assistants speak the Model Context Protocol (MCP). Whatever they read
goes to the company behind them, text in what they read can steer them, and some have other tools that could carry figures out. The
design is in [the assistant access spec](../superpowers/specs/2026-12-26-assistant-access-design.md).

ARCH-010 wants one gRPC contract, with REST transcoded from it, and no other way in. MCP is another protocol. Mise decided the same
question in its ADR-0008.

| Choice | For | Against |
|---|---|---|
| No MCP server | Nothing leaves the house | People paste figures into assistants by hand, with no limit and no record |
| As in Mise: the assistant acts as its person | One rule for both | One steered assistant could change or delete a household's records |
| A server that only reads, with its own tokens, types and record | What leaves is a list we can test | Every new field takes a decision |

## Decision

`/mcp` is a carve-out from ARCH-010. It is a client of the API, not a second one:

- It has no rule, query or figure of its own. Its tools call the marked methods through `ProsperaApiClient`, over loopback.
- It exists only where `Auth:AssistantAudience` is set, and answered only while every person agreed, which takes a sign-in. (ADR-0006: only its own person has to agree, and it is told less while others haven't.)
- An assistant's token gives the role `assistant`, never `member`. The one `Member` policy lets it through only on a method marked
  `[AssistantMayRead]`, and only with a secret that this process alone knows.
- Answers are types of their own, written field by field. Every call is recorded without its figures.

It uses the official `ModelContextProtocol.AspNetCore` package (Apache-2.0), as Mise does.

## Consequences

- To let assistants see more: mark the method, write the field in `src/Prospera.Server/Mcp`, and change the pinned lists in
  `AssistantAccessTests` and `AssistantToolTests`. The panel `/profile/assistant` and the spec say what is sent, so change them too.
- A method marked `[AssistantMayRead]` must change no row. A test compares the whole database before and after.
- An assistant's forecasts leave out pay before tax, super contributions and all tax, decided in `PlanBuilder` by who asks. They differ from the pages', and say so.
  Anything new that a forecast works out from gross pay or taxable income must be left out there too: a test varies both and compares every answer. `HouseholdMemory`
  keeps an assistant's answers apart from the pages', by who asks, and works out one of theirs at a time.
- Take-home pay still gives a rough idea of pay before tax, and a total can be a single purchase. The spec lists what still shows.
- It isn't given single transactions, but one that asks every day can work some out from how balances change.
- With the mock provider none of this protects anything, so Prospera starts with both only where `Auth:InventedData` says the data is invented.

## Revisit when

An assistant should see single transactions, suggest changes, or connect from outside the house.
