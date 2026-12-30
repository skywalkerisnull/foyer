# ADR-0006: What an assistant may do

27 December 2026. Accepted and built. Changes ADR-0005's "called with the caller's own token".

## Context

An assistant connected for recipes holds its person's whole token, which the API takes at every part: hiding tools wouldn't stop it reading the
household's money. We want assistants to start with little, ask for more, and be answered by a person in Foyer itself.

Forge has no standard for MCP servers as such. These apply: ADR-1002 (IDN-011 consent always shown, IDN-032 deny by default, IDN-034 enforced at the service,
IDN-041 narrow scopes, IDN-050 the actor recorded), "Agent parity" (an assistant can do what the app can; approving an assistant's reach is only ever a person's
act, in the browser), "Activity and audit" (an assistant's act names both it and its person), and Meridian's tool-authoring skill (a reduced tool list, held calls).

## Decision

- **A token of its own kind.** An assistant's client asks for its own scope, named in `/mcp`'s metadata. `/mcp` takes only that. The API takes ordinary tokens only from
  Foyer's own clients, listed in settings, so an assistant can't ask for the ordinary scope instead.
- **Only through the tools.** A part takes an assistant's token only with a short-lived proof, made by the front for that token and those methods from the keys the containers share.
  Nothing outside can make one, and one is no use without its token, so they needn't be stripped from what arrives.
- **Refused unless named.** A tool's `[Rpc]` names every method it calls, and the proof covers those and no others. A method no tool names (an answer to an assistant's question,
  say) can't be reached. Whether a tool looks or changes is its own `ReadOnly`.
- **Allowed by a person, in the browser.** Access is per assistant, person and part: look, or look and change. It's asked for from the assistant, which is given a link to
  Foyer. The page always shows which assistant, what, and for how long. It can be taken back at any time, and that counts from the next call. No tool can approve anything.
- **Tools follow.** The list has what's allowed, plus tools to find what else there is and to ask for it.
- **Some calls are held.** What a part marks as needing a yes each time (deleting, sending to Coles) waits for a person. The answer says it's held and gives an id. The assistant asks after
  that id and doesn't repeat the call. Waiting ones show in "Needs a look" and as a notification. They run once, or run out.
- **A part can still say no** for a reason of its own, checked on every call: in Prospera its person agrees as well, and what is only somebody else's is left out until they do.
- **What assistants did is shown**: which one, for whom, which tool, when, and how it went, refusals too. Never the contents.

## Consequences

- The words of a question are Foyer's, about what's really there: ids are read as the API reads them, names are quoted, on one line and cut short, and one that can't be found asks
  nothing. They're worked out again as the call runs; if they differ, it isn't done and the person is asked again.
- What asks first: deleting recipes, saved meals, freezer meals, guides, places and people; moving sign-ins; sending to Coles; replacing a recipe's whole ingredients or steps; changing allergies.
  What's put back in one step (a planned meal, a pantry item, a product link) doesn't, or people would stop reading. It's in the record.
- Nobody is worn down: ten questions at most waiting, one push in five minutes, no asking again within the hour after a no, and a pause after three.
- Entra ID needs a second scope on Foyer's registration, and each assistant its own registration that may ask only for that one.
- Assistants are listed in settings by client id, with the name people see (`Auth:Assistants`); one that isn't listed is refused. `Auth:AssistantScope` is what they ask for.
- An assistant's sign-in must carry the same subject as its person's. One Foyer doesn't know gets nothing. Not yet seen with a real Entra ID token.
- A held call runs when the assistant asks after it, not at the person's yes, so Foyer never keeps a token. The yes lasts 15 minutes.
- Revisit if Forge publishes an MCP server standard.
