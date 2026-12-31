# ADR-0011: Lumen belongs to Foyer

28 December 2026. The shared side is built. Feeding's has still to move in. Amended by [ADR-0013](0013-which-model-answers.md): which model answers, and who an adult agrees may receive what.

## Context

Lumen was Feeding's: its own conversations, tools, settings and model connection. The household wants one assistant for the whole home, which the parts plug into as they do search.
Every part already has tools for outside assistants (ADR-0005, 0006), each a client of the API that runs as the person asking.

## Decision

- **One Lumen, in the front.** Foyer holds the conversations, the page, the model connection, the switches and the limits. It's called Lumen everywhere.
- **Only through LiteLLM.** Foyer knows one gateway address, one key and the models' names (`Lumen:LiteLlm`, and `Lumen:Models` for more than one). A conversation goes by the part it was begun in (ADR-0013). Which company or machine answers is LiteLLM's configuration. Foyer has no
  provider's library or key.
- **It uses the parts' own tools**, the ones outside assistants have. A part that's ready for Lumen says so with `ILumen`: a guide with its rules (Feeding's limits on medical advice), suggested questions, and what
  to take out before anything is sent (the baby's name). All three can be left as they are, but without `ILumen` a part has no switch: turning Feeding on before it can keep the baby's name back would send it. A part that's off, missing or closed to someone takes only its own away.
- **As the person asking, and never more.** A tool calls the API with their own token, so a child's Lumen knows nothing of a part they can't open. Conversations are their owner's alone.
- **It looks; people change.** Only read-only tools run by themselves. Any other becomes a draft in the conversation, in the part's words, and is done when the person presses the button, once,
  as them. A model that's been misled by something it read can't do more than suggest. Each call carries the same proof as an outside assistant's (ADR-0006), so a tool that says it only looks is
  stopped by the part if it tries to change something.
- **A draft says all it would do**, never in the model's words: a part's own words first, where it has some (`AsksFirst`), as they may be about one thing in the call, and always under them everything the tool
  would be given. Each thing has the name the tool gives it, at every depth, and a call with any other isn't suggested. Ids are shown as the names the parts' own answers gave them, so a change to something not looked
  up in the same answer isn't suggested. What's emptied, or left out where that clears something, is said in the tool's own words, and what's nought in a long list's items is
  said once under it. A removal that takes more with it says what: a meal's dishes, a recipe's days on the plan, the other suggestions. What outside assistants ask (ADR-0006) is shown the same way, with an id as it is.
- **A number is shown by name only as what it is.** An id that's a number is known by its part and its kind: `medicineId` 3 is Panadol because an answer had it under `medicines`, or beside `medicineName`. It's never
  taken for food 3 or for 3 mL. Where a name doesn't say the kind (`id`, `madeFrom`), the part does with `IdOf`. One nobody can name isn't suggested. An outside assistant's call shows the number and that it's an id.
- **What would be settled when it's pressed is settled when it's suggested.** A time that means now when it's left out (`NowIfLeftOut`) is written in and shown, as the yes may come a day later. Foyer makes the `clientId` a thing is done once
  by, and doesn't show it. An outside assistant's own is kept.
- **What a draft is about is looked up again when it's pressed**, by the same calls that named it. If it would say anything else now, nothing is done and there's a new draft to say yes or no to. If it can't be looked up, it
  waits. A draft lasts a day.
- **A tool called for its answer isn't Lumen's** (`ForItsAnswer`): a draft has nowhere to show it. "Send to Coles" gives a link and counts the packs as sent, so without the link they'd never be bought.
- **Each part is its own switch, off to begin with.** An adult says in Settings that the part may send to a recipient, by name, which covers everything the part uses models for (ADR-0013). If the model comes to belong to somebody else it's off for them until an adult agrees. Off, neither
  its tools nor its guide are given to the model. Prospera has no `ILumen`, so it can't be
  turned on, and what it has in search or "Needs a look" is left out of what Lumen finds. Its tools answer only an outside assistant, with a token that says so: that is how it knows to leave out what others haven't agreed to
  (Prospera's ADR-0006). If Lumen is to have them, it has to ask as one. One switch over all of them, "AI, for every app", turns Lumen and every other use of a model off at once. A part's own permission for its Lumen (`{part}.lumen`), where it has one, is asked as well.
- **Nothing it reads can carry anything out.** Tools that reach outside Foyer (`OpenWorld`, which is what a tool is unless it says otherwise) are never offered to it: a page someone gives the address of, or a
  shop's search, which sends the words on. Its answers are shown as text and simple formatting: no pictures, and links only to Foyer's own pages. One that can't be read as formatting is shown as it was typed.
- **Limits**, each a setting: rounds of tools and length for an answer, and questions sent a day for each person. The page shows what's been used, as LiteLLM counts it.
- **An answer goes on when its page is left**, and is in memory until it's finished. One cut short by a restart is a question without an answer, which can be asked again. The person's token is
  held in memory only while it's being written. Signing out stops every answer that person has under way, on any device. One that fails says why and can be asked again. It counts once it has been sent, whatever became of it, or when
  the person stops it by deleting the conversation or signing out.
- **Names go out as something else and come back.** A part says which names to hide (`Hidden`), and Foyer does the hiding, the same for every part. Mise hides children's names: the model reads "mise-child-1 can't have
  peanuts" and the person reads the name. The part's id is in it, so two parts can't mean different children by one. A name is found without regard to case, accents, apostrophes, hyphens, letters that can't be seen, wide
  letters, a plural s, digits beside it, or being written as JSON, HTML or an address would. A name saved with other marks in it (J.R., Anna (Annie) Lee) is found with or without them, and always as it was saved. "Anna, Lee" isn't
  taken for Anna Lee, as that would make one of two people. Nor is a nickname found, a misspelling, or a name run together with another word ("MiaTom").
- **Hiding fails closed.** If any part Lumen may look in can't say what to hide, nothing is sent and the answer says which part isn't answering, rather than going on without that part: the question itself, or something
  said earlier, may have a name in it that only that part knows to hide. All that goes to the gateway is an `Outgoing`, which can't be made without every part's hiding. Only parts in it are looked in, by tools,
  search and "Needs a look" alike, and each is checked again before every request, so one turned off or closed while an answer is written ends that answer.
- **What was said earlier goes only under the hiding it was said under.** Each message remembers who it went to, which parts Lumen could look in and a key for what each hid. What went to one recipient is never sent to another. If one has since been turned off, closed to them, or hides
  other names, that message stays in the conversation for its owner and isn't sent. A question with no answer that was asked then has to be asked as something new,
  and one that failed before anything was hidden is never sent as part of a later one, nor again as it is: it's put back in the box for the person to send. A draft that took another's place isn't sent
  with what was said, as it was written later than its answer.
- What Foyer can't do is hide a name no part that's on would: with Mise off for Lumen, a child's name typed in a question about something else is sent as it's typed.
- **Logs and traces never hold what was asked, looked up or answered.** The record of what assistants did (ADR-0006) has Lumen's too: which tool, when and how it went.

## Moving Feeding's in

Feeding's tools that others don't have (trends, forecasts, room readings) become ordinary tools of its API. Its conversations come across to their owner where that can be told, and are otherwise kept
and shown to nobody until an adult says whose they are. Its own chat then goes, and its links open the shared one. Until that's done Feeding's own is kept off, and what was said there can still be read ([ADR-0013](0013-which-model-answers.md)).

## What follows

- What Lumen should be able to do in a part is a tool of that part first, so outside assistants gain it too.
- With 200 tools a model chooses badly and each question costs more. It's given the part it was asked from, and finds the rest by asking for them.
- Conversations are kept as they are in the database, like the records they're about, until their owner deletes them. What's used each day is kept apart, so deleting one gives nothing back.
- Lumen is offered up to 100 tools at once. Mise has 80.
- LiteLLM needs over 1 GB of memory. Without a gateway there's no Lumen, no links to it, and everything else is as it was.
