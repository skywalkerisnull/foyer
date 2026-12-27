# ADR-0005: One address for assistants

27 December 2026. Accepted. What an assistant may do, and with what token, is ADR-0006.

## Context

Mise had an MCP server of its own. With one for each part an assistant would be connected several times over, each would need its own way past the front
when split, and nothing could be asked across parts.

## Decision

- `/mcp`, in the front, has every part's tools. A part gives its tool classes and its API client (`IModule.Tools`, `AddClient`).
- The tools run in the front, wherever the part does: each is a client of the part's API, called with the caller's own token. So the part's rules apply, and a tool can't reach the part's database.
- What's offered is worked out on every request: the tools, and the guide that comes with them, of the parts that person can open.

## Consequences

- A tool can use nothing but the API. What an assistant should do must be in the API first, as for a phone app (ADR-0002).
- Tool names are shared by all parts; two the same stop Foyer starting.
- Assistants connected to Mise's old address are connected again at Foyer's.
