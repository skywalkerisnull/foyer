# Foyer: design

**Approved 27 December 2026.** "Measured" means counted in the code or tried that day; everything else is judgement unless it links to a source.

## What is wanted

One application for running the home. Mise, Prospera and Feeding become parts of it, then home manuals and documents, the garden, and whatever comes next.

1. **It feels like one application.** One menu, one look, one sign-in, one icon on the phone, and nothing to notice when moving from dinner to the budget.
2. **It runs as a single container with everything in it, or as a container for each part**, from the same build.
3. **Any part can be updated or run by itself** in the second arrangement.
4. **The data is mixed on purpose.** One database.
5. **A missing part takes only its own links with it.** Turn Prospera off and Mise loses the cost of dinner, and nothing else.

Rewriting parts of the existing apps to get there is fine.

**Not goals:** a plugin marketplace, loading code while running, other households, starting any app again from nothing.

**It has failed if** you can tell where one part ends and the next begins, if the two arrangements behave differently, if one part being off breaks a page in another, or if looking after the platform takes more time than what it's for.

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

- **One shell.** The menu, header, panels, notices and page swapping belong to the host's shared library, not to a module. Moving between parts swaps the page in place, as Mise's tabs do now, because every page has the same frame. See "Getting around".
- **One design.** Mise and Prospera look different today: different typefaces (Rubik, Atkinson Hyperlegible) and separate colours and components. They get one set, designed before any page moves. Each part keeps an accent colour and icon so you know where you are.
- **One of everything a person would only expect one of:** home page, people, settings, search, notifications, light and dark, "needs attention", and one place for timers.
- **One installed app.** One icon, one service worker, one notification permission. This also removes the research's biggest worry, several workers and addresses inside one iPhone app.
- **One sign-in.** One Entra ID registration, one session. Which parts a person may open, and as what, is set in Foyer.
- **Things link up in place.** Dinner shows what it cost; the dishwasher shows its manual, its warranty and what was paid; ripe tomatoes show up in "what can we make". A link to a part that isn't running isn't shown.

## Getting around

A **switcher** at the left of the top bar names the area you're in and changes it, the way some applications switch between tenants. The tabs are that area's own.

```text
 Desktop
 ┌───────────────────────────────────────────────────────────────┐
 │ [Mise ▾]   Plan  Recipes  Shopping  Cook      Search   ●  (A) │
 └───────────────────────────────────────────────────────────────┘
     │ Home       everything today │
     │ Mise     ✓ food             │
     │ Prospera   money            │
     │ Feeding    baby             │

 Phone: [Mise ▾] with search and notifications at the top, the area's tabs at the bottom
```

- **The switcher is for settling into one area.** What spans areas doesn't sit behind it: Home, search, notifications and your profile are in the same place everywhere and always cover everything.
- **Links go straight there.** Pressing what dinner cost opens it in Prospera, and the switcher and tabs change to match. Back returns to dinner. Nobody has to switch first to follow a link.
- **Each area remembers its last page** on that device, so switching away and back loses nothing.
- **It lists only what this person can open.** A part that's off isn't there; one that isn't answering is there, greyed. With a single area, as when Mise runs alone, it's only a name and doesn't open.

## When a part is off or missing

**No module needs another.** Only the host is required. Anything that joins two modules is a **link**: a small, separate piece that says which module it needs, and which of that module's published features. The page it appears on is complete without it.

| The other part is | What you see | What happens underneath |
|---|---|---|
| **Turned off**, or never installed | Nothing: no gap, no message, no dead button | The link isn't drawn and its query never runs |
| **Not open to this person** | The same as turned off, so it gives nothing away | The same |
| **Not answering** (stopped, updating) | The page as normal, with a quiet "Prospera isn't available just now" in that one place | A short time limit, then the link gives up alone. It comes back by itself |
| **Too old** for this link | The same as turned off. Settings says which part needs updating | The feature isn't in the version it published |

For example:

| Turn off | What goes | What carries on |
|---|---|---|
| Prospera | What dinner cost, what the dishwasher cost, bills on the home page | Recipes, the plan, shopping, the dishwasher's manual and warranty |
| Mise | "Add to the pantry" in the garden, tonight's dinner on the home page | The garden itself, and all the money |
| Tablinum | The manual beside an appliance's repair bill | The bill |

**Turning a part off** is a switch in Settings for an adult, with no restart. Its menu entry, pages, cards, search results, notifications and background work stop. **Its data stays**, and so do links to its records: turn it back on and
everything is as it was. An old bookmark to it gets a plain page saying it's off, not an error.

**Rules that make this hold**

- A module's own query never joins another module's views. If those views aren't there, PostgreSQL refuses the whole query and the page would fail with it. A link runs its own query, separately.
- Database references between sections go only to `home`, never from one module to another. A record in another module is held as a link in `home`.
- When one action touches two parts, the person's own action is saved first. If the other part can't take its share, it says so and offers to try again: the harvest is recorded even if Mise didn't get the tomatoes.
- A link is never the only way to do something.

**Tested on every change:** everything on; each module off in turn; each module alone; and, when split, each one stopped while the others are used. Every page is opened each time and has to work.

## The shared calendar

Everything with a date, in one place: meals, bills, medicines and upkeep from the parts, and appointments, school and work from the calendars the family already keeps. It sits beside Home, outside the switcher, because it belongs to no one area.

**It gathers; it doesn't replace.** People go on adding appointments in their own calendar app. Foyer reads them, and each part still owns its own dates.

| Direction | How |
|---|---|
| Work and Microsoft calendars in | Microsoft Graph, signing in as that person, read only |
| Google, Apple and school calendars in | The calendar's private subscription address, which needs no password. Read every hour |
| Foyer's dates out | A private subscription address for each person, so meals and upkeep show in their phone's own calendar |

Subscribed calendars can be slow to update on the other side: people report 12 to 24 hours for Google. So the outward one suits the week's meals, not a change to tonight's. Foyer's own page and notifications are for that.

**What makes it more than a calendar:** the parts can see that something is on, and offer to act. They only ever suggest.

| In the calendar | What's offered |
|---|---|
| Doctor at 4:30 on Tuesday | Mise: something quicker, or a later dinner |
| Sam away Wednesday and Thursday | Mise: mark Sam out for those meals, which it can already do. Servings and shopping follow |
| Zoo trip on Friday | Mise: a packed lunch, on the plan and the shopping list |
| Plumber at 9 am | Tablinum: put the visit on the hot water system's record |

**Who sees what**

- Each person connects their own calendars and chooses, for each: shown in full, shown only as "busy", or not shared.
- Appointments can be medical. A calendar starts as "busy" until its owner shares more, and the choice is applied when it's read, so hidden details are never stored.
- Subscription addresses are as good as passwords: kept encrypted, never shown again, never logged. The outward address can be cancelled and replaced.
- An event is linked to people by whose calendar it is, or by a choice someone makes. Foyer doesn't guess that "Dr Lee" is about Pip.

**If a calendar can't be reached** the last copy stays, marked with when it was read. With no calendars connected, the page still shows what the parts know.

## Tablinum: looking after the house

Each thing in the house has its papers and its **upkeep**. Things that aren't objects count too: gutters, smoke alarms, pool, lawn.

- **Schedule.** Every so many weeks or months from when it was last done, at a fixed time of year, or by use. A season can apply: gutters before the storms. Finishing a job records who, when, any note, photo or cost, and sets the next.
- **Instructions.** The steps on the job itself, with photos, how long it takes, the tools, and the page of the manual they came from. Readable offline, since the job may be under the house.
- **Jobs for no thing.** Pest control is for the whole house, and a light globe for the hallway. A job can be done once, on a day, or only when it's needed.
- **Booked.** Somebody is coming on a day, between two times: it's in the calendar then, and not due as well. Afterwards it asks whether it happened, and keeps the certificate.
- **Room by room.** Smoke alarms and sensors are one thing in several rooms. Checking them is a round, ticked as it's walked, with or without a connection. A low battery is one press, and its history says how long each lasted, never when the next will go.
- **Consumables.** What the job uses, its exact size or part number, and how many are left. Finishing a job uses them up. When there won't be enough for the next one, it offers to put them on Mise's shopping list. Without Mise, Tablinum lists what to buy itself.
- **Whose job.** One person, anyone, or turns. Reminders go to them, ahead of time if something has to be bought first.
- **Trades.** Who did it last, their number and what they charged, with the payment linked from Prospera.

## Shared by every part

Asked for on 27 December. Each is one thing of the host's; a part only lists what it has, in its `ModuleInfo`, and asks.

- **Access and permissions.** Whether a part is on; who may open it, person by person; and the permissions it lists ("plan meals", "see
  accounts"), each with a default for adults and for children that an adult can change for one person. The sign-in still says who is an
  adult: a permission can't make a child one, and a part that is adults only stays so. Checked by the API on every call, whatever the page shows.
- **Settings and flags.** Built ([ADR-0008](../adr/0008-settings-and-flags.md)). A part lists its settings (a kind, a default, a description) and flags (a setting that turns something on). Changed
  on one page and taken up within seconds by every container, without a deploy. What's in the container's configuration is the default, and
  secrets are never settings.
- **Features.** Built ([ADR-0012](../adr/0012-features.md)). A part lists what the household can turn off, for everyone or for one child: its tab, pages, API and reminders go with it, and nothing is deleted.
- **Integrations.** Built, as Connections ([ADR-0009](../adr/0009-connections.md)). One place to connect, test and disconnect an outside service, saying when it last worked and which parts use it. Secrets
  are encrypted with Foyer's keys, never shown again, never logged. Microsoft 365 first (the calendar), then Home Assistant. A service that
  isn't connected or isn't answering takes only what needs it.
- **Home Assistant.** Read what a part needs (the season's temperatures for the garden, a machine's hours for upkeep, an oven's state), and
  tell it what's happening (a timer done, dinner started) for its own automations. Foyer reaches it on the home network at the one address an
  adult gave, which is the only time it calls a private address.
- **Tools for assistants (MCP).** One address, `/mcp`, with every part's tools. Someone sees only the tools of parts they can open and may
  use; a part's tools come and go with it; and a tool still calls the API as that person.
- **Notifications.** Built: a part lists its kinds, and each person chooses.
- **Telemetry.** Built: every request and round of background work is traced and timed under its part, with nothing anyone wrote in it.

## What belongs where

| The host and its shared library | A module |
|---|---|
| Shell, design, page swapping, offline and install | Its pages, under `/{module}/` |
| Sign-in, roles, people, places | Its API, under `/{module}/v1/` |
| Notifications, search, home page, calendar | What it adds to them: cards, results, alerts, tabs, dates |
| Errors, logging, health, the module list | Its tables, migrations and background work |

**A module never** adds its own sign-in, error handling or anything that runs on every request, and never uses another module's classes. It may use the other's published views and API, through a link. A test enforces it, because this is what keeps the split arrangement working.

## One database

One PostgreSQL database with a section (a schema) for each module, and one, `home`, for what everybody uses.

- **`home`** holds people, places, things and the links between records. Any module can point straight at these rows.
- **Reading across modules** is done by a link's own query, which may join the views the other module publishes but not its tables, so that module can still rearrange its own.
- **Changing another module's data** goes through its API, so its rules still apply.
- **Who may see what is decided for each person.** Children sign in, and Prospera is for the adults only. A module showing another's data follows the owner's rules for it.
- **Backups** cover everything at one moment, nightly, kept on a second machine. This comes before anything moves.

**Measured:** Mise has 37 tables and Prospera 53. Only two names clash: `people` and the migration history. Hand-written SQL needs checking in 11 files in Mise and 17 in Prospera.

## One repository

Mise, Prospera and Feeding move into this repository with their history: `src/Foyer.Host`, `src/Foyer.Shared`, `src/Modules/Mise` and so on. A change to the shell and the pages that use it is then one change, tested together, with no packages to publish.

Mise had a public repository of its own. It only says where the code went.

## The ways it could be built

| | Separate apps behind a front door | One program, everything always in it | **Modules, run whole or split** |
|---|---|---|---|
| Single container | Several programs squeezed into one | Yes | Yes |
| A container for each part | Yes | No | Yes |
| Feels like one application | Has to be kept matching across repositories | Yes | Yes |
| Update one part alone | Yes | No | Yes, when split |
| Main cost | Shared parts drift | No split | Rules between modules, and testing both arrangements |

Loading plugins into a running program was ruled out: see [ADR-0001](../adr/0001-modules-run-whole-or-split.md).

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

1. **One design** for the whole application. Agreed 27 December: the [mock-up](mockup/index.html).
2. **The host:** shell, sign-in, people, home page, module list, and links. Both arrangements, and parts being off or stopped, are tested from the first day with two small stand-in modules. Nightly backups. Try the installed app on a real iPhone.
3. **Mise moves in.** Its offline pages, notifications and page swapping become the shared ones. Its old address redirects. Phones need installing and notifications turning on once more.
4. **What every part shares** (above): tools for assistants, then access and permissions, settings and flags, and integrations with
   Microsoft 365 and Home Assistant.
5. **The shared calendar:** Mise's meals and the family's calendars first, and each part's dates as it arrives.
6. **Prospera moves in**, by its own session, on its own branch.
7. **Tablinum:** things in the house, their papers, upkeep, instructions and consumables.
8. **Potager:** the garden, feeding Mise's pantry.
9. **Feeding, reworked** as a module. Last, as decided 27 December.

Planned for after that, and not started: [a phone app](phone-app.md), and [Foyer's own accounts](accounts.md).

Before other features: [less work at rest](due-and-sync.md) (with two calls for phones, later), then [keeping homes apart](homes-apart.md).

Designed, and not started: [pictures for displays on the wall](wall-displays.md), and [codes that open one thing without signing in](../adr/0032-short-lived-codes.md).

Today's apps keep running at their own addresses until each is replaced. Each move is rehearsed on a copy of its data.

## Departures from the platform standard

- **ARCH-001 and ARCH-004, contracts in proto:** reading another module's published views is a contract in SQL. Changes still go through proto APIs.
- **ARCH-030 to 034, messaging:** not used until something needs it.
- **ARCH-070, Blazor Server and MudBlazor:** static pages with htmx, as Mise and Prospera already do.

## Decided so far

- One application, run whole or split from one image, with the data mixed (27 December).
- All the code moves into this repository.
- An area switcher in the top bar for settling into one area; anything that spans areas sits outside it.
- The look: Prospera's type and calm sheets with Mise's warm meal colours, and one coloured tile for each area, as in the mock-up.
- Microsoft 365 is the first calendar connection.
- Backups go to a second machine, which fetches them.

## To decide

1. **The names** Tablinum and Potager.
