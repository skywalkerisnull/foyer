# 26. Setting Foyer up

1 January 2027. Status: accepted

## Context

A new home met five apps with names that say nothing, and the questions that matter were spread over Settings, People, the weather and each app. Nothing said what was left to do.

## Decision

**One place, in any order.** `/setup` is for adults. It starts with which apps to use, in plain words beside each one's name ("Meals · Mise"), then who else uses Foyer, then where home is. After those comes what each app that's on has to ask. Home says what's next until an adult puts that away (`home.setup_shown`), and setup stays in their menu.

**An answer is kept where it's used, and nowhere else.** Which apps are on is in the parts, people are in People, the zone and the emergency number are settings, and an allergy is the kitchen's. Setup's forms go through the same API as the pages those are otherwise changed on, and it keeps no copy. What's done is worked out from what's there each time.

**What can't be worked out is said.** `home.setup_steps` keeps one row for a step an adult has said something of: it's right as it is, or it isn't for us, with who and when. Foyer's own three are done by being said, as nothing that's there shows that somebody has looked. "Not for us" isn't offered where leaving it can do harm.

**A part speaks for itself.** It registers `ISetup`, which answers with its steps, whether each is settled, and its own page for it. It's asked as the gateway asks for attention: over HTTP, as the person, with a time limit. One that's off, closed to them or silent takes only its own steps away. Setup names no part.

A part's page sends what Foyer keeps to `/setup/step`, with the setting the answer is about (`set:mise.eat_at`) and the page to go back to, which can only be that part's own `/{part}/setup` or Foyer's list of its steps. The setting is saved first, by the same API as the settings pages.

**A part may ask on one page or on several.** When all its steps are on one page, as Mise's are, setup opens that. Otherwise `/setup/part/{part}` lists them, each with its link to the page the thing is always kept on. What a part's own pages ask already is linked to and never copied.

**A part that's on and closed to someone is still shown to them,** with why. It's asked nothing, as it can't be opened. It counts as something to do only for one who may let themselves in (`Home:FirstIn`) while nobody is in.

**First foods are offered, and medicines never are.** Feeding has a list of 67 plain foods and common allergens (`FirstFoods`). Nothing is added until somebody ticks and presses. A food that's there is known by its other names ("Eggs", "Courgette") and left just as it is. One that was deleted stays deleted, and one with something reacted to in its name is left for somebody to add, as that's where they're asked. It says nothing of when to give any. It takes the place of a seeder that nothing ran, which would have cleared how often foods already there are given, failed on two of a name, and added "Egg" beside "Eggs".

**"None" isn't "nobody has said".** Mise keeps whether a person's allergies were ever asked about (`allergies_said`). Those who had none written down when this came are asked about, as nobody can tell which it was.

**Nothing is switched by looking.** In a new home no app is ticked. All of them stay on until someone saves, and then what's left out is turned off. Only what was moved on the form is changed, so another adult's change meanwhile stands. Turning one off deletes nothing. Choosing Prospera doesn't open it to anyone, and nothing here allows any AI.

**People come in by the home's own sign-in provider.** Foyer can't send an invitation, so the page says what to do there, in the words the provider has to send.

**Your own part of it is yours.** Your phone and how Foyer looks are each person's. A phone counts once one of your devices is told things. "I don't want any" is kept for you alone (`home.setup_own_steps`) and changes nothing for anyone else. A child has both pages, from their own menu, and the rest of setup isn't theirs.

**Backups are somebody's word.** Foyer can't see one, so only whoever runs Foyer is asked, and the answer says who gave it and when. It wears out: after a year, or as `home.backups_asked` has it, the question comes back. It can't be waved away as not for them.

**The services are for whoever runs Foyer.** Google Calendar, Lumen's gateway, the nursery camera, the weather station and the Coles search belong to the Foyer that's running and not to anyone's setup (ADR-0019). "Extras" leads to them on Running Foyer, for who runs it, and asks nothing itself. Each starts empty. The name Mise's search asks Coles under is an agreement between one household and a partner, so it's never given along: not in the compose files, the example settings or a starter. A new household asks for its own, or does without.

**A home already in use** is taken to have chosen its apps and to have its people, and its place if it has one. The migration says so, for no one in particular. An app with something in it already has been used as it is, so what would only take somebody's word there (when dinner is, where they shop) isn't asked. What has to be answered still is: one that looked up products at Coles without ever choosing a store is asked for its store, in setup and where it looks for a product. Its adults never get the card on Home: one line says how many things are still to do, and "Don't show this" puts it away for both, for good.

## Consequences

- A step's id is kept for good: a changed one is asked again.
- Home asks each app once more as it's drawn, for adults, while setup is shown there.
- Assistants can't read or answer setup. It would tell one who lives here and which town it is, which each has to be let see by itself.
- Later steps (each app's own, moving home) need no change here but their own pages.
