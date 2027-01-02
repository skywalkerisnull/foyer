# The home in the sign-in, and switching

Step 15 of [the plan](../homes-apart.md#15-the-home-in-the-sign-in-and-switching): how each way in says its home, and what refuses it. What holds is in [ADR-0028, section 1](../../adr/0028-homes-kept-apart.md).

Two different things:

- **The sign-in's home** decides whose rows are read. `HomeGate` takes it from the closed cookie, the signed token, or the proof of a call of ours, and from nowhere else.
- **The page's home** decides nothing. It's only compared with the sign-in's, and refused if it's another. `SamePage` does that, right after `HomeGate`.

## Where the sign-in's home comes from

| Who asks | Its home |
|---|---|
| A browser | In the cookie's closed ticket. It's in no claim, so renewing with the provider can't lose it. A ticket from before this has none, and is for the first home, the only one there was |
| A browser, just signed in | The account's only home. With several, the one last open on that device, if they're still in it. Else none yet: "Which home?" |
| `/v1` and `/mcp`, with a token | The claim `home`. The membership in it is looked up all the same. A token without the claim (Entra ID's has none) is for the account's only home. With several it's refused and says why: it's never guessed |
| A call between our containers, or to ourselves | In `OwnCall`'s proof, as since 2a. The front puts in the sign-in's |
| Work that outlives its request | Told as it begins, as since 2a |
| While there's one home | That one, and nothing is looked up |

Then the membership, as since 2c. **Where there are several homes, somebody the home doesn't know is nobody there,** whatever their token says: being new is only for a Foyer with one home, until invitations are built.

Which homes an account is in is asked of `home.homes_of`, a function in the database. It's the one question asked across homes.

## How each thing a page sends says the page's home

`App.razor` writes the home once, in `<meta name="foyer-home">`, and it's in the answer's `X-Foyer-Home` header, for the worker.

| Way in | How it says it | If it's another home's |
|---|---|---|
| A first visit, a link, a bookmark | It doesn't. `Sec-Fetch-Mode: navigate` with a GET, or a browser that says nothing | Draws the home that's open |
| htmx, and a link swapped in | Header `X-Foyer-Home`, by `offline.js` | 409. The page says "You're in X now" and stays |
| `fetch` by any part's script | The same header. `offline.js` is loaded first and puts it on every `fetch` to ourselves | 409 |
| A form with no script | In the token against forged ones, which is closed and in every form already. So no form can forget it | 409, a page with what was typed and "Switch back to Y and save" |
| A live connection | The header as it's agreed, and `foyer-home` in the address, as a WebSocket has no headers. `foyer.at(url)` adds it | 409, and the page says so |
| A live connection that's open as somebody switches | It keeps the home it was opened with, and is closed by the switch | Connecting again is refused |
| A change kept on the phone | It's written down with the home it was made in, and sent with that as its header | Not sent: it waits, and is listed. Sent all the same: 409 |
| What the worker saves | The header, with the home whose pages it's saving | 409, and nothing is saved |
| A picture or file in a page | It can't say it. It's found by an id, which another home hasn't got | 404 |
| `/v1`, `/mcp` | They have no page. Their token says it | |
| A part in its own container | The front compares the header and passes it on. The form's token is opened where the form is read, by keys they share | As above |

**Missing is refused like wrong,** once there's more than one home. With one home, missing is fine: a page left open over the update works.

## Switching

`POST /homes/switch`, with the form token, `to` and the page to land on. In one transaction the old session's row is locked, a new one is written with the same provider's token and the same first day, and the old one is deleted. So switching doesn't make a session last longer, and a renewal at the same moment can't use the token twice. The browser gets a new cookie. An answer that was on its way with the old one renewed leaves it out if that session is over, so a late one can't bring it back. Live pages of the old session are closed by the container that did the switch; in another they're refused as they connect again.

- With several homes, each request looks whether its session's row is there. So a copy of the old cookie is refused at once, and not at the next renewal.
- Other browsers, assistants and the phone app keep theirs.

**"Switch back to Y and save"** posts the switch and then sends the same form once more, with the id it had and a new form token. Nothing was done the first time, and with the id it can't be done twice. Without a script the 409 page has the fields, and its button switches and then shows the form in Y to press again. A file that was chosen has to be chosen again, and it says so.

## What the phone keeps, by home

- **The first home's names stay as they are,** so nobody's phone loses anything, and the version before still finds them. Another home's have the home and the person behind the name: `foyer-pages-v1`, `foyer-pages-v1.<home>.<person>`.
- Scripts ask `foyer.store` and `foyer.session`, which put the name right. A test refuses `localStorage` and `sessionStorage` anywhere else.
- **Each home has its own list of changes waiting,** and sends only that one. `foyer.waiting` has how many wait in each, so the bar can say that some wait for another home, and "Switch home" asks first if some wait here.
- The worker remembers which home was open last, and offline shows that one's pages.

### What becomes of it

| What happens | The home's saved pages | Its changes not sent yet, and half-written words |
|---|---|---|
| They switch | Stay, and show again when it's open | Wait, and go once it's open again |
| They sign out | Every home's are deleted | "Something you did offline hasn't been sent yet. Signing out now loses it" counts every home's. If they go on, all are deleted and none is sent |
| They're put out of the home | Deleted at the phone's next page from Foyer | Never sent, there or anywhere. Each is named once, as "Couldn't save … You aren't in the home it was for any more.", and deleted |
| The same, with a phone that has no connection | Can be read until it has one. Foyer can't reach a phone that's off | Wait until then, and are deleted then |

**A notice** carries its home's id and name if its person is in several. The worker puts the name in front if another home is open, and opening it goes to "This is in X. Switch to X?", which says no more than that.

## What somebody in one home sees of it

Nothing. "Switch home", "Which home?" and the home's name are drawn only for an account in more than one.

## Not here

- The claim in Foyer's own tokens, and choosing the home as an assistant is let in: with the accounts' step 13. Here the claim is read and checked.
- Inviting somebody to a home.
- A real second home: step 17.
