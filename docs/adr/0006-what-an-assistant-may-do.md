# ADR-0006: What an assistant may do

27 December 2026. Accepted, being built. Until it is, no assistant is connected to a Foyer that holds Prospera's real data. Changes ADR-0005's "called with the caller's own token".

## Context

An assistant connected for recipes holds its person's whole token, which the API takes at every part: hiding tools wouldn't stop it reading the
household's money. We want assistants to start with little, ask for more, and be answered by a person in Foyer itself.

Forge has no standard for MCP servers as such. These apply: ADR-1002 (IDN-011 consent always shown, IDN-032 deny by default, IDN-034 enforced at the service,
IDN-041 narrow scopes, IDN-050 the actor recorded), "Agent parity" (an assistant can do what the app can; approving an assistant's reach is only ever a person's
act, in the browser), "Activity and audit" (an assistant's act names both it and its person), and Meridian's tool-authoring skill (a reduced tool list, held calls).

## Decision

- **A token of its own kind.** An assistant's client asks for its own scope, named in `/mcp`'s metadata. `/mcp` takes only that. The API takes ordinary tokens only from
  Foyer's own clients, listed in settings, so an assistant can't ask for the ordinary scope instead.
- **Only through the tools.** A part takes an assistant's token only with a short-lived proof, made by the front for that token and method from the keys the containers share.
  The front removes any that arrives from outside.
- **Refused unless marked.** A method says whether assistants may look or change with it. A part that marks nothing gives nothing.
- **Allowed by a person, in the browser.** Access is per assistant, person and part: look, or look and change. It's asked for from the assistant, which is given a link to
  Foyer. The page always shows which assistant, what, and for how long. It can be taken back at any time, and that counts from the next call. No tool can approve anything.
- **Tools follow.** The list has what's allowed, plus tools to find what else there is and to ask for it.
- **Some calls are held.** What a part marks as needing a yes each time (deleting, sending to Coles) waits for a person. The answer says it's held and gives an id. The assistant asks after
  that id and doesn't repeat the call. Waiting ones show in "Needs a look" and as a notification. They run once, or run out.
- **A part can still say no** for a reason of its own, checked on every call: Prospera's "everyone has agreed".
- **What assistants did is shown**: which one, for whom, which tool, when, and how it went, refusals too. Never the contents.

## Consequences

- Entra ID needs a second scope on Foyer's registration, and each assistant its own registration that may ask only for that one.
- Revisit if Forge publishes an MCP server standard.
