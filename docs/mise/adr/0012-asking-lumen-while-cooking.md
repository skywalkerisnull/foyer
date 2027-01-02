# ADR-0012: Asking Lumen while cooking

## Status

Accepted
**Date:** 2026-12-30
**Applies:** ARCH-001 to 008 (contract), ARCH-020 to 022 (storage); Foyer's ADR-0007 (permissions), ADR-0011 (Lumen), ADR-0013 (models) and ADR-0019 (settings)

## Context

Someone at the 20 minute rest wants to know if the dough looks right. Lumen's own chat can't be asked: it doesn't know the step, takes no photo, and is on another page.
A photo of a kitchen says more than words do, it goes to a company, and a model that's asked if chicken is cooked will say yes.

## Decision

- **D1: it's a use of a model by Mise, not a conversation with Lumen.** `CookHelpService` asks through `IModels` (`mise.cook_help`), so the gateway, the choice of model, the
  consent per part and company, the names taken out, the home's daily limit and the record of what went are the ones there were. The answer is held to a schema, which a chat isn't.
  Agreeing that Mise may send to a company covers this as well (Foyer's ADR-0013 asks again only for what runs by itself), and the screen names the company before each photo.
- **D2: what goes is written out by name** (`CookHelpContext`): the question, up to six earlier questions of this cook with their answers, the photo, and the dish of the step: title, notes, scaled ingredients
  with their ticks, steps with this one marked, timers, how long ago steps were done, roast weight and doneness, heat. Lengths of time, never a time of day or date. Allergies of those
  eating as "someone eating has a peanut allergy", when the cook has a planned meal. A new field on a recipe isn't sent until somebody adds it there. "See exactly what's sent" shows
  the request itself, made by the same code (`IModels.PreviewAsync`), with the photo's place marked.
- **D3: names are taken out of everything**, grown-ups' too, since a recipe can be "Nan's". Without the list of names nothing is sent. Foyer can't take a face out of a picture, and says so.
- **D4: a photo is made again on the server** whatever the phone did: decoded (JPEG, PNG or WebP, by its bytes and never its name), its size in pixels checked before decoding, turned the right way up,
  made at most 1280 px on its longest side, and written as a new JPEG with no metadata. SkiaSharp (MIT) does it; ImageSharp's licence isn't permissive. HEIC is refused in plain
  words, as SkiaSharp's build can't read it: iPhones send a JPEG where a page asks for one.
- **D5: words and photos are encrypted** with Foyer's data protection keys and shown only to whoever asked. Lumen's other chats aren't encrypted; these are, because of the photos. Nothing is kept by a
  browser or the service worker, or logged.
- **D6: they go when the cook is finished**, both together, because the words say as much as the photo. The home may keep them 7 or 30 days or with the recipe. A photo never sent goes
  within 3 hours or so, and a cook nobody finishes loses its own after a week.
- **D7: food safety isn't a model's to say.** Asked whether meat, poultry, seafood, eggs or reheated food is cooked or safe, Foyer answers itself and sends nothing: use a thermometer. Of an answer that does come,
  one that says such food is done, cooked or safe, goes by its juices, or gives a temperature that wasn't in what was sent, is replaced by Foyer's own. Anything else about such food carries the line about a thermometer.
  Temperatures are the recipe's own, its roast guide's, or 75 °C for chicken and turkey, which Mise's
  roast guides already hold from the Food Safety Information Council. For anything else it says to use a thermometer and gives no number.
  This is done on words, so it errs towards the thermometer, and can't be proven to catch every phrasing.
- **D8: suggestions are Mise's own drafts.** Lumen's are calls of a part's tools within a conversation, which there isn't here. These are two things only, a timer in this cook and a note at the end of the recipe's
  notes. Each waits to be pressed, is done once however often it's pressed, and goes through the API as the person. Since ADR-0020 the note is one for next time, which anyone may leave, and the recipe stays as it is.
- **D9: adults may use it, children when they're let** (`mise.cook_help`, on each person's page). 30 questions a day each, one at a time.
- **D10: cooking never waits for it.** Cook mode asks whether to show the card and gives up after half a second. The sheet is beside the live region and not in it, so another cook's change can't close it.

## Consequences

- `FoodSafety` is where a food or a phrase is added. Its tests hold both what must be caught and what mustn't.
- An assistant can't use it (`McpTests` says why): it has a model of its own.
- Backups hold what was kept when they were made, encrypted, until they're replaced.

## Revisit when

- A maintained, permissively licensed HEIC decoder is there.
- Lumen's own chats take photos: then one store for both.
