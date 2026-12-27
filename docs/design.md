# Foyer: proposed design

27 December 2026. **Proposed, not approved.** "Measured" means counted in the code or tried that day; everything else is judgement unless it links to a source.

## What is wanted

One application for running the home. Mise, Prospera and Feeding become parts of it, then home manuals and documents, the garden, and whatever comes next.

1. **It feels like one application.** One menu, one look, one sign-in, one icon on the phone, and nothing to notice when moving from dinner to the budget.
2. **It runs as a single container with everything in it, or as a container for each part**, from the same build.
3. **Any part can be updated or run by itself** in the second arrangement.
4. **The data is mixed on purpose.** One database.

Rewriting parts of the existing apps to get there is fine.

**Not goals:** a plugin marketplace, loading code while running, other households, starting any app again from nothing.

**It has failed if** you can tell where one part ends and the next begins, if the two arrangements behave differently, or if looking after the platform takes more time than what it's for.

## The shape

Each part is a **module**: a .NET library with its own pages, API, tables and background work. One small program, the **host**, provides everything they share and runs whichever modules it's told to.

```text
 One container                             A container for each part (same image)

 ┌───────────── foyer ─────────────┐       ┌──────── foyer ────────┐
 │ shell · sign-in · home · people │       │ shell · sign-in       │     ┌─ foyer ─┐
 │ ┌──────┐ ┌──────────┐ ┌───────┐ │       │ home · people         │──►──│  mise   │
 │ │ mise │ │ prospera │ │  ...  │ │       │ YARP ─────────────────│     └─────────┘
 │ └──────┘ └──────────┘ └───────┘ │       │                       │     ┌─ foyer ─┐
 └────────────────┬────────────────┘       │                       │──►──│ prospera│
                  │                        └───────────┬───────────┘     └────┬────┘
           ┌──────┴──────┐                      ┌──────┴──────────────────────┴──┐
           │ one database│                      │          one database          │
           └─────────────┘                      └────────────────────────────────┘
```

Settings decide, not the build: `Modules=foyer,mise,prospera,...` runs those here, and `Remote:mise=http://mise:8080` sends `/mise/` to another container through **YARP**. It's the platform's own rule (ARCH-080, ARCH-081): one image, with
its role set by configuration.

**Tried:** a throwaway build with two modules that both had a home page, a `people` page and a `v1/people` API. Run as one program, and again as two joined by YARP, all nine addresses tested gave identical answers. With one part stopped, the other carried on.
Two lessons: a module's pages must write their full address (`/mise/plan`), because adding the prefix from outside breaks Blazor's routing, and its API can take the prefix automatically. Sign-in, the database, service workers and live updates were **not** tried.

### Updating

- **One container:** a new image, and everything restarts together for a few seconds.
- **Separate containers:** move only Mise's container to the newer image. The others stay on theirs, so neighbouring versions have to get along: shared tables and the shell only gain things between one version and the next, and a test runs the newest of each part with the previous version of the rest.

## Feeling like one application

- **One shell.** The menu, header, panels, notices and page swapping belong to the host's shared library, not to a module. Moving between parts swaps the page in place, as Mise's tabs do now, because every page has the same frame. The menu shows the parts at the top level and that part's own tabs beneath.
- **One design.** Mise and Prospera look different today: different typefaces (Rubik, Atkinson Hyperlegible) and separate colours and components. They get one set, designed before any page moves. Each part keeps an accent colour and icon so you know where you are.
- **One of everything a person would only expect one of:** home page, people, settings, search, notifications, light and dark, "needs attention", and one place for timers.
- **One installed app.** One icon, one service worker, one notification permission. This also removes the research's biggest worry, several workers and addresses inside one iPhone app.
- **One sign-in.** One Entra ID registration, one session. Which parts a person may open, and as what, is set in Foyer.
- **Things link up in place.** Dinner shows what it cost; the dishwasher shows its manual, its warranty and what was paid; ripe tomatoes show up in "what can we make". A link to a part that isn't running isn't shown.

## What belongs where

| The host and its shared library | A module |
|---|---|
| Shell, design, page swapping, offline and install | Its pages, under `/{module}/` |
| Sign-in, roles, people, places | Its API, under `/{module}/v1/` |
| Notifications, search page, home page | What it adds to them: cards, results, alerts, tabs |
| Errors, logging, health, the module list | Its tables, migrations and background work |

**A module never** adds its own sign-in, error handling or anything that runs on every request, and never uses another module's classes. It may use the other's published views and API. A test enforces it, because this is what keeps the split arrangement working.

## One database

One PostgreSQL database with a section (a schema) for each module, and one, `home`, for what everybody uses.

- **`home`** holds people, places, things and the links between records. Any module can point straight at these rows.
- **Reading across modules** is an ordinary join, against views the other module publishes rather than its tables, so it can still rearrange its own.
- **Changing another module's data** goes through its API, so its rules still apply.
- **Who may see what is decided for each person.** Children sign in, and Prospera keeps some things to one adult. A module showing another's data follows the owner's rules for it.
- **Backups** cover everything at one moment, nightly, kept on a second machine. This comes before anything moves.

**Measured:** Mise has 37 tables and Prospera 53. Only two names clash: `people` and the migration history. Hand-written SQL needs checking in 11 files in Mise and 17 in Prospera.

## One repository

Mise, Prospera and Feeding move into this repository with their history: `src/Foyer.Host`, `src/Foyer.Shared`, `src/Modules/Mise` and so on. A change to the shell and the pages that use it is then one change, tested together, with no packages to publish.

The catch: **Mise is public and this is private.** Its public repository would stay as it is today, marked as moved.

## The ways it could be built

| | Separate apps behind a front door | One program, everything always in it | **Modules, run whole or split** |
|---|---|---|---|
| Single container | Several programs squeezed into one | Yes | Yes |
| A container for each part | Yes | No | Yes |
| Feels like one application | Has to be kept matching across repositories | Yes | Yes |
| Update one part alone | Yes | No | Yes, when split |
| Main cost | Shared parts drift | No split | Rules between modules, and testing both arrangements |

Loading plugins into a running program was ruled out: see [ADR-0001](adr/0001-modules-run-whole-or-split.md).

**What's given up:** in the single container, one part crashing or leaking memory can affect the rest, and a security bug in any part can reach all of the data, money included. The defence is Prospera's strict content security policy, which refuses injected scripts, applied everywhere.

## Reworking Feeding

Same data and same screens, rebuilt the way Mise and Prospera are: static pages with htmx over a proto-first API, in Foyer's shell and design.

**Why it's worth doing beyond the look.** Feeding's own ADR-0010 traces its trouble reopening on phones largely to the live connection each page needs, and says true offline use would mean rebuilding
how it reaches its data. The rework removes that connection, and Mise already has a queue for changes made offline. Logging a feed at 3 am with no signal is the case that matters.

**Size, measured:** about 25,000 lines of Razor in 125 files, 11,000 of CSS and some 30 real pages. MudBlazor is a thin layer (mostly icons), so removing it is the easy part. The hard part is that
33 pages keep their state on the server and call the services directly.

**What stays:** the database and its history, and most of the 14,500 lines of services. Only 5 service files refer to Blazor or MudBlazor.

**How, without a gap in the records:**

1. Put a proto-first API over the existing services. The current pages carry on unchanged.
2. Build the new pages beside the old ones, on the same database, starting with what's used most: home, logging a feed, nappy or sleep, and the timeline.
3. Switch each page over once it has been used for real. Then charts, solids, medicines and settings.
4. Remove the old pages, the live connection, MudBlazor and the unfinished WebAssembly projects.

**Needs its own answer:** Lumen's streamed replies, the camera, running sleep timers and live updates between two phones. Mise's notify-only hub and timers cover the last two; the others need a small design.
Medicine doses get tests against the present behaviour before anything moves.

## Order of work

1. **One design** for the whole application: shell, menu, home page, and one screen from each part, in light and dark, on phone and desktop. Agreed before building.
2. **The host:** shell, sign-in, people, home page, module list, and both arrangements running the same tests from the first day. Nightly backups. Try the installed app on a real iPhone.
3. **Mise moves in.** Its offline pages, notifications and page swapping become the shared ones. Its old address redirects. Phones need installing and notifications turning on once more.
4. **Prospera moves in**, at a pause in its current work, which is busy today.
5. **Feeding, reworked** as a module.
6. **Tablinum:** things in the house, manuals, receipts, warranties and upkeep.
7. **Potager:** the garden, feeding Mise's pantry.

Today's apps keep running at their own addresses until each is replaced. Each move is rehearsed on a copy of its data. Tablinum could come earlier, any time after step 2.

## Departures from the platform standard

- **ARCH-001 and ARCH-004, contracts in proto:** reading another module's published views is a contract in SQL. Changes still go through proto APIs.
- **ARCH-030 to 034, messaging:** not used until something needs it.
- **ARCH-070, Blazor Server and MudBlazor:** static pages with htmx, as Mise and Prospera already do.

## To decide

1. **May Mise's code move into this private repository?** Its public one would stop at today's version.
2. **Whose look is the starting point,** Mise's, Prospera's, or something new?
3. **The names** Tablinum and Potager.
