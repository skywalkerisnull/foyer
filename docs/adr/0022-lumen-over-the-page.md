# ADR-0022: Lumen opens over the page, about what's on it

31 December 2026. Built, and nothing is turned on. Adds to [ADR-0011](0011-lumen-belongs-to-foyer.md) and [ADR-0013](0013-which-model-answers.md).

## Context

Lumen was a page of its own, away from what was being asked about. In the app Feeding came from it opened over the page, said what it was about to look at, and had the question ready. It was also hard to
find where to turn it on.

## Decision

- **One page, shown two ways.** `/lumen?from={part}&about={code}&text={question}` is the page. A link with `data-lumen` opens that same page in a dialog over the one they're on (`js/lumen.js`); without
  script it's followed. Back, Escape and Close leave the page under it as it was.
- **A part says what a question is about** (`ILumen.SeenAsync`): where from, over what, a question, counts and lines. The front asks it as the person asking, so it goes through the part's API, with their
  rights, in one container or several. `<AskLumen Part About Text>` is the link.
- **What the card shows is what's sent.** The words for the model are made once, from the card, and sealed for an hour to that person, part and recipient. The form carries the seal back, so records changed
  since aren't sent instead, and nobody can write one. Names are hidden in them as in everything else.
- **An address is never trusted.** `about` is a short code the part reads or refuses, and no words of it are repeated. `text` is only put in the box. Nothing is sent until somebody presses Send, and the
  model is told that records are information and not instructions.
- **It's turned on where it's asked.** "Ask Lumen" is on every page while the home has a model. Where it's off in the part, it says so, and an adult is asked there to agree: what goes, to whom, one button.
  It's the same yes as Settings', kept by the same code. A part's own offers, such as Summarise, are shown while it's off only to an adult who could turn it on.
- **A part may let Lumen use fewer tools than outside assistants** (`ILumen.MayUse`). Feeding names each one it may use, so a tool added later isn't Lumen's until somebody says so.
- **A part may refuse a draft** (`ILumen.RefuseAsync`), asked as it's drafted and again as it's pressed. In Feeding nothing with a reaction to it, for any child, is ever drafted: a yes to a draft isn't
  somebody choosing it themselves. Doses, medicines, reactions and deletes are never drafted there at all.
- **A draft can be put right before the yes**: its words, times and choices, never whose or what it's about. What it would do then is a new draft with a yes of its own.
- **Five of the eight switches the first app had are settings of Feeding's**, on to begin with: pointing out patterns, suggesting foods, and drafting events, foods and the plan. The one over all of it, and the
  one for its chat, are the adult's yes. The one for explaining did nothing.
- **In Feeding**, the foods with a reaction on record go with whatever is asked about solids, as never to be suggested, and the guide says the same. A chart sends only its own kind of record. What's
  turned off for the child isn't sent, and the card says it's left out.

## Consequences

- The yes is one adult's for the household, for a part and a recipient, as ADR-0013 has it. It isn't asked of each person.
- What was sent with a question is kept with it, and shown under it.
- Feeding's old conversations are still read where they were. They aren't part of Foyer's.
