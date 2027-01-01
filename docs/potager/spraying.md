# How spraying weather is judged

Foyer says whether the weather looks suitable, never what to spray, how much, or that it's safe. Anything about a product is typed by the family from its own label. The rules are in `src/Modules/Potager/Rules/SprayRules.cs`, and the
page says the same under "How this is worked out".

| Rule | Figure | From |
|---|---|---|
| Wind | 3 to 15 km/h | WA DPIRD; Business Queensland |
| Delta T | 2 to 8 | WA DPIRD |
| Temperature | Up to 30° | Business Queensland |
| Wind near the ground | × 0.75 from 10 m to 2 m | FAO-56, equation 47 |
| Wet bulb, for Delta T | Stull's sum | good for 5 to 99% and −20 to 50° |

**An answer stands until the hour turns.** Then the page asks again, or says "Can't say: this was worked out earlier." The style sheet does that much by itself (`.holds` and `.lapsed` in `assets/potager.css`), as a script may
never have started. A browser may stop its clock while a phone sleeps, so the heading gives the day as well: "until about 3 pm on Tuesday".

**Our own numbers**, said to be ours on the page:

- **Gusts** to 20 km/h. A setting, 15 to 30.
- **Which height the wind is judged at.** Each end is taken the stricter way: the 3 against the wind at 2 m, the 15 against the forecast as it is, at 10 m.
- **Hours without rain** when the label doesn't say: 24. A setting, 6 to 48. The label's own figure comes first.
- **What counts as rain**: 0.2 mm over the hours that must stay dry, added up, or a chance of 40% in any of them.
- **From two hours after sunrise to two hours before sunset.** Calm air near either end of the day often means an inversion.
- **A wind sensor at home** may be at any height, so it's held to both limits beside the forecast, and whichever is stricter goes.
- **Both ends of the hour** are held to the wind, the temperature and Delta T.
- **Weather under six hours old, with nothing missing.** The hours and the days are each judged by their own age. A figure that's missing is named, and the answer is "can't say".

**Days before picking** are the label's, typed by the family. The day of spraying isn't counted, so one day on the label is a whole day between: sprayed on Sunday, it's picked from Tuesday. That's our own way of counting, chosen as it's never shorter
than the label. The rule is in `src/Modules/Potager/Rules/Withholding.cs`, and `assets/waits.js` has it again for a phone without a connection. Days before spraying again are counted the same way.

**Keeping children and pets off** a lawn or hedge is the label's too: hours, and until it's dry, typed by the family and kept with each spray. Hours run from the time of spraying. Nobody can tell from here when it's dry, so that's said for the
rest of that day, and six hours at least. When nothing was typed it says to check the label, and never that there's nothing to wait for. Everyone is told, whoever may spray, and turning spraying off doesn't stop it. The rule is in
`src/Modules/Potager/Rules/KeepOff.cs`. A chore on a lawn, hedge or bed that was sprayed says to keep off as well, wherever it's shown. It never stops anybody: one worked out from how often waits for the first whole day after,
and one that's booked or on a day somebody chose stays there. A chore for the whole garden or an area doesn't look at what was sprayed in it. Nothing is picked from a lawn or hedge, so the days before picking aren't asked for one.

**When something has changed since the spray**, the longer or stricter goes until somebody says:

- **The days were typed wrong.** The product's page lists what was sprayed with others that either figure would still hold back, and asks "Was this wrong before too?". Until that's answered the longer goes. Emptied, because the label
  doesn't say after all, it's asked as well, and until then the label is to be checked. It's asked once each time the days change.
- **It was moved, or the spray was recorded late.** A spray covers what was in its bed on its day (`planting_moves`). When its bed is changed the page asks "When did it move?", with today filled in, or "It was always there", which is since
  it last moved. That day it counts as in both. When nobody said (the API, an assistant) it counts as in both all the while since it last moved, and the answer says so. The day of the last move stays on its page, and can be made earlier. None of these takes a warning off.
- **A tree** is held by its own sprays whatever is recorded as planted at it, from whenever, and whatever it's called since. A harvest that names only a plant, which isn't recorded as growing anywhere, is held by every sprayed tree inside its
  days, and says which.
- **On a phone without a connection** it says "at least until", as the home may have other days by now. A spray that's refused when it's sent stays on the phone to be put right.

**Going back** from this version is starting the older one, which runs with these tables. The migration's `Down` isn't the way: it fails once a "spray again" job has been ticked, or a removed product's name used again.

**Cold isn't judged**, and the page says so, so the label decides.

**Bees.** Every hour that's offered is by day, when bees are out. So a product whose label warns about them is never plainly suitable.
