# ADR-0031: Pictures for displays on the wall

2 January 2027. Proposed: nothing here is built, and building waits for the owner's word. How it works in full is in [the design](../design/wall-displays.md).
Follows [ADR-0002](0002-every-part-has-a-whole-api.md) and [ADR-0019](0019-settings-cascade.md). Changes one line of [ADR-0010](0010-the-shared-calendar.md), named below. Fits homes kept apart (ADR-0028), accounts (ADR-0029) and what's due (ADR-0030), which are still on a branch of their own.

## Context

The owner has two colour e-ink displays (Seeed reTerminal E1004, 13.3 inches, 1200 by 1600, six inks, on a battery) and wants Foyer's calendar and today's list on them. A display wakes, fetches a picture, shows it and sleeps. It has to be
safe over the open internet, through a proxy that ends TLS, and better than a plain key. Anyone who visits can read a wall.

## Decision

### 1. A display signs each request with a key of its own

- **The display makes a key pair (P-256) when it's set up.** The private half never leaves it. Foyer keeps the public half.
- **Each fetch is one signed GET**, by RFC 9421 (HTTP message signatures): the method, address, path and query, the time, and which key. One round trip.
- **Foyer takes a signature once:** its time has to be within five minutes, and later than the last one taken from that display.
- **Every refusal is the same 401,** whether the display is unknown, late or wrong.
- **A display that was removed can still prove which it is,** so it alone is sent a picture that says it's no longer connected. That wipes the wall.

| | A plain key | Client certificate | **Signed request** | Signed proof, swapped for a token |
|---|---|---|---|---|
| Seen by the proxy or in a log, can it be used again? | Yes, until it's changed | No | **No** | The token, until it ends |
| Works behind Traefik and Cloudflare | Yes | Only if each proxy is set up to check it and pass it on, and Foyer believes what it's told | **Yes** | Yes |
| Trips for each fetch | 1 | 1, with a longer greeting | **1** | 2, or a token kept on the display |
| What the server keeps | A hash of a secret | A certificate authority to run | **A public key** | A public key and tokens |

DPoP (RFC 9449) proves who holds a token, so it needs a token as well. Without one it would be this, in a shape of our own.

### 2. Adding one is done by an adult, from the display's own screen

The display shows a QR code holding Foyer's address and its public key, and a short code. An adult who is signed in scans it, sees the same short code, and adds it. So **nothing is open to strangers**: Foyer has no address where an unknown display can
announce itself, and there's no code to guess. This is RFC 8628 turned round: the display has something public to show, so Foyer needn't hand out a code.

### 3. The fetch is an RPC

`GetDisplayPicture`, transcoded to `GET /v1/display/picture`, answers with `google.api.HttpBody`. **When to come back is `Cache-Control: max-age`**, and 304 means leave the screen alone. It was tried, and works without a route written by hand.

### 4. Foyer draws it, ready for the panel

SkiaSharp, at the display's size, in its six inks, packed as the panel wants it. The firmware copies bytes. No grey and no soft edges; a pattern of dots where a tint is wanted; colour is never the only sign.

### 5. A wall is for visitors too

- **A part says what may go on a display**, through a contract of its own (`IForDisplays`). It's asked for the home, not as a person: a display is nobody, and acting as the adult who added it would show what only they may see.
- **Money, feeding, health and medicines are off until an adult turns each on, for each display.** A bill is its name and day, never the amount. ADR-0010 left out of any feed whatever a part keeps off devices. That becomes: off unless an adult turns it on here.
- **A calendar is "Busy" on displays until its owner says otherwise,** and never more than it shares with the home. What's marked private is never shown in full.
- **Beside dinner is a QR code for the recipe.** It asks for a sign-in, unless an adult turns on a code that opens that one recipe without one, until midnight: [ADR-0032](0032-short-lived-codes.md).

### 6. The firmware is a repository of its own

`foyer-display`: ESP-IDF, one build for any Foyer, nothing about a home in it, updates signed by us. Secure boot and flash encryption stay off, as they can't be undone and would end going back to Seeed's own firmware.

## What was considered

| | Why not |
|---|---|
| The chip's Digital Signature unit | RSA only on this chip. It hides the key from the display's own program, but whoever holds the display can have it sign anyway. Removing the display is the answer to both |
| ESPHome | It can't sign requests, and its C++ is GPLv3, which our licence can't be joined with |
| A web page turned into a picture by a browser on the server | A browser in the image, soft edges to clean up, and hundreds of megabytes for two pictures |
| Foyer pushing to the display | It's asleep, and behind the home's router |
| Encrypting the picture for the display as well | The proxy that could read it reads every page of Foyer already |

## Consequences

- An edit shows at the next fetch, not at once: three hours later at most by day, unless set otherwise. The display's button fetches now.
- The picture stays when the power goes. Taking a display away from a wall takes what it last showed. Removing it in Foyer stops the next picture, not the last one.
- Whoever opens a stolen display can, with effort, read the Wi-Fi password from it. A guest network is the better place for it, as it only needs the internet.
- Two new libraries: NSign (MIT) in Foyer, and a panel driver (Apache-2.0) in the firmware, each by one small group of people. Either can be replaced without changing what's sent.
- Foyer needs its font as a TTF as well: Skia's build here doesn't read the WOFF2 it has.

**We'd think again** if a display that can't sign is wanted, if the picture has to follow an edit within minutes, or if displays go where strangers are left alone with them. That last one is when secure boot is worth its price.
