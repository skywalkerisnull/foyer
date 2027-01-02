# ADR-0032: Codes that open one thing for a while, without signing in

2 January 2027. Proposed: nothing here is built. [Issue 63](https://github.com/skywalkerisnull/foyer/issues/63). Changes [ADR-0007](0007-who-may-do-what.md): somebody who isn't signed in may open one thing, and sometimes write to it.

## Context

Three wishes, one engine:

- **Tonight's recipe** from a QR code on a [wall display](0031-pictures-for-wall-displays.md), on whatever phone is at hand. A code that changed would cost the display a redraw of some 20 seconds.
- **A recipe sent to somebody** ([62](https://github.com/skywalkerisnull/foyer/issues/62)). Both open the recipe's basic view ([61](https://github.com/skywalkerisnull/foyer/issues/61)).
- **Somebody looking after the baby for a night,** who sees what they need and writes down what they do. That page has an issue of its own; here is only what it stands on.

## Decision

### 1. Two strengths, and the kind of thing decides which

| | An open code | A handed-over code |
|---|---|---|
| Works for | Whoever has it | The first phone that keeps it, and no other |
| May | Read | Read, and a few named actions |
| For | A recipe | A carer's page, the only thing Feeding offers |
| On a display | If an adult turns it on | For one visit, when a parent asks, until a phone has kept it |
| Who makes one | An adult; an assistant only with a yes each time | A signed-in adult, never an assistant |
| At most | 30 days, or until it's stopped | 7 days |

A code is `https://home.example/c/` and 22 characters: 128 bits, so nobody guesses one. Behind it is a row in `home.codes`: the home, the part, the kind and id of the thing, when it ends, who or which display asked, a name to show, and when and how often it was opened. It's never a sign-in: whoever opens one is nobody to
the rest of Foyer, and it can't list, search or lead on to anything else.

### 2. A part offers what may be opened. The shell knows no recipes and no babies

- A part lists its kinds in `ModuleInfo.Opens`: an id (`mise.recipe`, `feeding.carer`), a name, its strength, the component that shows it, **the API methods that reads with, and the methods each action needs.** An open kind with an action is refused as Foyer starts.
- The shell finds the code, then asks the part with a **pass**: a proof made with the containers' shared keys, as an assistant's is. It holds the home, the kind, the id, the methods, the name to show and the code's row id, and lasts a minute. It never leaves Foyer.
- **The part checks it all again.** Only a method that says it takes passes accepts one, and it goes by the id in the pass, never by one in the request. For a carer that id is a record of Feeding's own: which child, from when, which medicines were ticked, whether the camera is on. So a request can't name another child or medicine,
  and the shell learns nothing of either.
- **Never offered:** money, people, settings, connections. A test holds the whole list of kinds, with strengths and actions, so a new one is added there on purpose. Another checks that a part can't put a handed-over code on a display: only a parent, for one visit.
- **A test goes through every address in Foyer,** pages, API, `/mcp`, hubs and files, with a good code of each strength, its cookie and its pass, put wherever a caller could put one. All but the one thing answer as they do to a stranger.

### 3. The code can be drawn again, and isn't kept

- **Made from the row's id:** the first 128 bits of HMAC-SHA256 over a fixed label, the home and the id, with a key of the server's kept for this alone (32 random bytes, encrypted with the data protection keys). So the next drawing comes to the same code, and the picture's mark doesn't change.
- **Found by its hash:** the row holds SHA-256 of the code, in a unique index with the home. What's looked up is the hash of what came, so how long the database takes says nothing of how near a guess was. No part of the code is readable in the row, as that would make the rest cheaper to guess.
- A copy of the database gives no code without the key. If the key is lost, codes that are out still work, and the next picture carries a new one.
- **The home comes first,** from the address (ADR-0028). It isn't in the code: one more thing to read there would be one more thing to get wrong.

### 4. How the first phone keeps a handed-over code

1. **Opening the link changes nothing.** It shows "Somebody has given you a page in Foyer" and one button, "Keep it on this phone". It names no child. So the fetch a message app makes for its preview, or a virus scanner's, can't use it up. That page also gives the phone a secret: 256 random bits in a cookie.
2. **Pressing the button is a post.** In one statement the row takes the hash of that secret, if it has none yet or has this one. The same phone may press twice, when an answer was lost. Of two phones, one gets it.
3. **From then on the cookie opens the page,** at `/c/at/{row id}`, and the code opens nothing. The row's id isn't a secret: without the cookie it gives the page in section 6.

- **The cookie** is `__Secure-`, `HttpOnly`, `SameSite=Lax`, with `Path=/c`, one for each code, and ends 12 hours after the code does. So no script reads it, and it's sent to no other address of Foyer's. (`__Host-` would need the path `/`. Each home has an address of its own anyway.)
- **The adult is told when it's kept,** and sees since when. Kept by the wrong phone, they stop it and give another. That's the answer to a link somebody else opened first, a private tab that was closed and a browser inside a message app. The button's page says: "Open it in the browser you usually use."
- Another phone with the same link hears: "This was kept by another phone. Ask for a new one." Only somebody who has the real code sees that, so it tells a guesser nothing.

### 5. What a handed-over code may do

- **The actions are named on the kind, and the adult ticks which:** log a feed, a nappy, a sleep, a temperature, a note, a dose; put right what was logged by this same code. The row keeps those ticked, the pass holds only their methods, and the part refuses the rest.
- **The part's own rules hold.** A dose goes through the checks a parent's does, in the same words.
- **"By" is a name and no person.** What's logged has no `person_id`. It keeps the name that was shown and the code's row id, and reads "Nanny, looking after them", so it can't pass for somebody of the home with the same name. That stays when the code is gone. Correcting is allowed where the row id is the same.
- **Antiforgery:** every form carries Foyer's token, as all do. It's also made for that one code (`IAntiforgeryAdditionalDataProvider`), since to it everyone without a sign-in is the same nobody. `SameSite=Lax` keeps the cookie off other sites' posts as well. All forms post to `/c/at/{row id}/…`, where the cookie is.
- **Sent once:** a change from a phone that was offline carries its id, as now, counted by the code in place of the person.
- **Sent late:** for 12 hours after a code ended by time, it still takes a log whose time is before the end, and shows nothing of the child. One that was *stopped* takes nothing more, as the phone may be in the wrong hands; the page lists what wasn't sent, so it can be told.
- **Longer:** an adult can move the end. The phone notices at its next request.

### 6. When it ends

At its time; or at once when it's stopped, the thing is deleted, or its display is removed (a handed-over one that a phone has kept goes on). A recipe's also ends when it's turned off there.

**Ended, stopped, never there and mistyped are one answer,** by one path: 404 and this page:

> **This code doesn't open anything now.**
> Codes end, often at midnight. If it's on a display, press the display's button for a new picture. If somebody gave it to you, ask them for another. If you live here, sign in.

That's true of all of them, so it gives nothing away, and it helps with the one that will really happen: a display that couldn't reach Foyer and still shows yesterday's. From midnight until the quiet hours end, every display does. (A phone that kept a code may be told more, by its cookie: that the time is up, or that it was stopped.)

### 7. On a display

- **Off until an adult turns it on,** for each display: "Code for tonight's recipe. Opens without signing in, until midnight". It's an option of the dinner widget, with when it ends (midnight, or noon the next day), and counts only once an adult has said yes to it for that display (ADR-0031).
- **Turned off, the QR code is the recipe's plain address,** which asks for a sign-in. The words beside it say which: "No sign-in needed, until midnight", or "Sign in to open it".
- One row for each display, thing and day, made when the picture is first drawn. Two displays have two codes, so removing one leaves the other's.
- Said where it's turned on: **anyone who can see the display, or a photo of it, can open that recipe until then.**

**A carer's code, for one visit:**

- **Nanny night shows by itself** on a display that was ticked, from then until a phone has kept the code.
- **The parent ticks the displays** as they make the code, and from when: now, or a time, such as when the carer is due. It's the same code as on the parent's own phone, drawn again from the row (section 3). No setting turns this on for good.
- **The panel says nothing of the child:** the name the parent typed, and until when. Beside that box it says: "Anyone in the room can read this." It does tell a visitor that somebody is coming.
- **Once a phone has kept it, it's no use to anyone,** whether or not the display has been drawn since. The old panel may stay up for an hour, or longer out of touch. Scanned, it says to ask for another.
- **The parents are told at once** when a phone keeps it: "Babysitter's page is open on a phone. Not them?" One press ends it. The notice doesn't name the child (ADR-0025).
- **The display's button shows it now.** The next fetch may be an hour off, and the page that makes the code says so.
- **What's left is who scans first.** Somebody in the room before the carer, or with a photo of the wall, can keep the code and see and write what the carer would, until a parent acts on the notice. The button, the notice and a start time make that short, and don't rule it out. Where strangers are about, use the parent's phone.
  Foyer says this where the display is ticked.

### 8. Opening either

- **Signed in to this home and allowed to open the thing:** straight to it, whole. A handed-over code isn't used up by that.
- Marked as needing no sign-in on purpose. At most 30 in a minute from one address and 600 for all of Foyer; both are settings of whoever runs it. A kept code is counted by itself and not by address, or one guest could lock out the carer on the same Wi-Fi.
- `Cache-Control: no-store`, `Referrer-Policy: no-referrer`, `X-Robots-Tag: noindex`. Foyer's own logs and traces say `/c/…` and no more. **The proxy's log does have the code,** as with any address. An open one can be used by whoever reads that log, until it ends; a kept one is no use to them. Keeping it out would mean a
  code after `#` and a page that needs script.
- Adults see which are out, for what, until when, and how often each was opened or since when it's kept, and can stop one or all. Ended rows go in the nightly tidying.

### 9. Adding a display isn't this

ADR-0031's short code looks alike and is the opposite: it opens nothing, isn't secret, is worked out from the display's public key, and is compared by somebody who is signed in. Foyer keeps nothing of it until they press Add. One engine for both would have a switch for every rule. **They share no table and no service,** only the
ordinary limits on requests. Not even the drawing: the display draws the one QR code, and Foyer the other.

## The API

A draft, in the shell's package:

```proto
// Codes that open one thing for a while, without signing in.
service CodeService {
  // Those that are out. Never the codes themselves. Adults.
  rpc ListCodes(ListCodesRequest) returns (ListCodesResponse) { option (google.api.http) = {get: "/v1/codes"}; }
  // Makes one for a thing a part offers, with the actions allowed, and gives its address. For a handed-over one: which displays show it, and from when. Adults.
  rpc CreateCode(CreateCodeRequest) returns (CreateCodeResponse) { option (google.api.http) = {post: "/v1/codes" body: "*"}; }
  // Moves its end. Adults.
  rpc UpdateCode(UpdateCodeRequest) returns (UpdateCodeResponse) { option (google.api.http) = {patch: "/v1/codes/{id}" body: "*"}; }
  // Stops one. Adults.
  rpc StopCode(StopCodeRequest) returns (StopCodeResponse) { option (google.api.http) = {post: "/v1/codes/{id}:stop" body: "*"}; }
  // Stops all of them. Adults.
  rpc StopAllCodes(StopAllCodesRequest) returns (StopAllCodesResponse) { option (google.api.http) = {post: "/v1/codes:stopAll" body: "*"}; }
  // What a code opens, or that it's waiting to be kept. It changes nothing. No sign-in. A post, so the code is in no address. NOT_FOUND for every code that opens nothing.
  rpc OpenCode(OpenCodeRequest) returns (OpenCodeResponse) { option (google.api.http) = {post: "/v1/codes:open" body: "*"}; }
  // Keeps a handed-over code for whoever holds this secret, which the caller made. No sign-in. Again with the same secret is no error.
  rpc KeepCode(KeepCodeRequest) returns (KeepCodeResponse) { option (google.api.http) = {post: "/v1/codes:keep" body: "*"}; }
}
```

Assistants: list, stop one and stop all have tools. Making an open one asks its person each time; a handed-over one is refused, and so is moving an end. `OpenCode` and `KeepCode` have none: they're for somebody who isn't signed in.

## The size on the wall

- At the display's 150 pixels to the inch, a module is 7 pixels, 1.2 mm. **Tried with a library:** this address is 45 characters, and up to 62 fit version 4 at the middle level of repair (M), 33 modules. That's 231 pixels, **39 mm**. A hosted home's address (`maple.homes.example`) fits too. The plain address of a recipe is 70, so
  version 5: 37 modules, 44 mm. The space beside dinner is for that. A carer's code has 9 pixels to a module: 297, or 50 mm.
- **Four modules of white all round,** 28 pixels, the page's edge and the lines included. Black on white, whole pixels, no picture in the middle.
- **Two codes on one picture** are at least as far apart as the bigger one is wide, and one is in a box, so a phone sees one at a time. Never more than two.
- **Read from about 40 cm,** the carer's from 50. The common rule is ten times its width; the rest is the phone. So one walks up to it, which suits a recipe. From 1 m it would have to be 10 cm wide.
- Drawn with a small library ([Net.Codecrete.QrCodeGenerator](https://github.com/manuelbl/QrCodeGenerator) or [QRCoder](https://github.com/Shane32/QRCoder), both MIT), as black squares by Skia.

## What was considered

| | Why not |
|---|---|
| Everything in the code itself, signed, with no row | It can't be stopped, counted or kept by one phone, and is longer |
| A random code kept readable, or encrypted, for redrawing | One more secret in each row, where one key does |
| A new code for each picture | A redraw each time, and the last one still has to work |
| Opening only on the home's Wi-Fi | Foyer may not be at home, and a visitor's phone may not be on it |
| The first *opening* keeps it, with no button | A message's preview would keep it |
| A guest (ADR-0014) for the carer | That's a sign-in, which is what they shouldn't need. It stays right for somebody who comes every week and should see more |
| A short-lived account made behind the scenes | It would be somebody to every other part of Foyer, and each would have to refuse it |

## Consequences

- The basic view (61) comes before the display's code. The handed-over half isn't needed for it, and comes with the carer's page.
- Every method that takes a pass is one that somebody without a sign-in can reach. The pinned list is where that's looked at.
- A picture kept on a stolen display opens one recipe until midnight, or until the display is removed, and a carer's page if nobody has kept it yet.
- Whoever holds the carer's unlocked phone is the carer, until the end or a stop.

**We'd think again** if a third strength is wanted, or an action that takes something away. Then it's a guest, not a code.
