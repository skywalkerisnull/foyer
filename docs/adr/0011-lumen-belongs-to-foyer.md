# ADR-0011: Lumen belongs to Foyer

28 December 2026. Being built.

## Context

Lumen was Feeding's: its own conversations, tools, settings and model connection. The household wants one assistant for the whole home, which the parts plug into as they do search.
Every part already has tools for outside assistants (ADR-0005, 0006), each a client of the API that runs as the person asking.

## Decision

- **One Lumen, in the front.** Foyer holds the conversations, the page, the model connection, the switches and the limits. It's called Lumen everywhere.
- **Only through LiteLLM.** Foyer knows one gateway address, one key and a model's name (`Lumen:LiteLlm`). Which company or machine answers is LiteLLM's configuration. Foyer has no
  provider's library or key.
- **It uses the parts' own tools**, the ones outside assistants have. A part adds, if it likes, what `ILumen` has: a guide with its rules (Feeding's limits on medical advice), suggested questions, and what
  to take out before anything is sent (the baby's name). A part that's off, missing or closed to someone takes only its own away.
- **As the person asking, and never more.** A tool calls the API with their own token, so a child's Lumen knows nothing of a part they can't open. Conversations are their owner's alone.
- **It looks; people change.** Only read-only tools run by themselves. Any other becomes a draft in the conversation, in the part's words, and is done when the person presses the button, once,
  as them. A model that's been misled by something it read can't do more than suggest.
- **Each part is its own switch, off to begin with.** An adult turns it on in Settings, where it says who receives what's looked up (`Lumen:SentTo`, set beside the gateway). Off, neither
  its tools nor its guide are given to the model. Prospera's "everyone has agreed" holds here as well.
- **Nothing it reads can carry anything out.** Tools that fetch an address someone gives are never offered to it. Its answers are shown as text and simple formatting: no pictures, and links only to Foyer's own pages.
- **Limits**, each a setting: rounds of tools and length for an answer, and answers a day for each person. The page shows what's been used, as LiteLLM counts it.
- **An answer goes on when its page is left**, and is in memory until it's finished. One cut short by a restart is a question without an answer, which can be asked again. The person's token is
  held in memory only while it's being written.
- **Logs and traces never hold what was asked, looked up or answered.** The record of what assistants did (ADR-0006) has Lumen's too: which tool, when and how it went.

## Moving Feeding's in

Feeding's tools that others don't have (trends, forecasts, room readings) become ordinary tools of its API. Its conversations come across to their owner where that can be told, and are otherwise kept
and shown to nobody until an adult says whose they are. Its own chat then goes, and its links open the shared one. Until that's done Feeding's stays as it is.

## What follows

- What Lumen should be able to do in a part is a tool of that part first, so outside assistants gain it too.
- With 200 tools a model chooses badly and each question costs more. It's given the part it was asked from, and finds the rest by asking for them.
- LiteLLM needs over 1 GB of memory. Without a gateway there's no Lumen, no links to it, and everything else is as it was.
