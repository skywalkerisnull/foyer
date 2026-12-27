# Foyer: proposed design

27 December 2026. **Proposed, not approved.** "Measured" means counted in the code that day; everything else is judgement unless it links to a source.

## What is wanted

An "ERP for the home": Mise, Prospera and Feeding now, then gardening, manuals and documents, and whatever comes next. Each part can be
updated by itself, all are reached from the same domain with free movement between them, and any can be deployed alone.

**Not goals:** a plugin marketplace, other households, starting any app again from nothing.

**It has failed if** updating the garden app can take the shopping list down, if the apps feel like strangers to each other,
or if looking after the platform takes more time than the apps.

## Where things stand

- **Mise and Prospera share a skeleton, by copying.** Measured: `ClientAssertion.cs` and `RoleClaimsTransformation.cs` are identical apart from
  names, as are 39 of 40 lines of `AssetVersions.cs` and about four in five of Mise's `AuthSetup.cs` and `Hosting.cs`. Both carry the same 986-line test script.
- **Each believes it owns the whole site.** Both have `/`, `/people`, `/v1` and `/mcp`. Measured with simple searches, so roughly: 270 root addresses in Mise and 310 in Prospera.
- **Feeding is a different kind of app:** interactive Blazor, MudBlazor and its own PostgreSQL 15. The owner is happy for its interface to be fully reworked to match the others.
- **Mise is a public repository.** The others are private.

## The ways it could be built

| | A. Plugins loaded into one program | B. One program, modules built in | C. Separate apps, one front door |
|---|---|---|---|
| Update one alone | Yes, but everything restarts | No, the whole program ships | Yes |
| Deploy one alone | Needs a second host for each | Needs a second host for each | Yes, already true |
| Sharing data between apps | Easy | Easiest | Easy, with one shared database |
| One app crashing the rest | It can | It can | It can't |
| Feeding can join before it's reworked | No | Hard | Yes |
| Main cost | Edges ASP.NET Core doesn't support | Everything upgrades together | Shared packages, addresses, routing |

**Recommended: C.** A "plugin" is an app that keeps a small contract. It's what Home Assistant does with its add-ons, and Nextcloud built
AppAPI to move apps out of its own process. None of the six .NET module platforms checked can swap a module without a restart, and Microsoft's own
plugin guide says to use the operating system for a security boundary.

The owner means to mix everything together, so keeping data apart isn't a reason for C. Updating and deploying each app alone still is: B gives that up.
If that ever stops mattering, B becomes the simpler choice.

B also stays open in part: several *small* modules could share one program without changing the contract.

## How it fits together

```text
                       Traefik (already there)
     foyer.<domain>/            foyer.<domain>/mise/       foyer.<domain>/prospera/
            │                           │                            │
        ┌───┴────┐   manifest,      ┌───┴────┐                 ┌─────┴────┐
        │ Foyer  │◄── cards ────────│  Mise  │                 │ Prospera │
        └───┬────┘                  └───┬────┘                 └─────┬────┘
            │                           │                            │
        ┌───┴───────────────────────────┴────────────────────────────┴───┐
        │   one database:  home  │  foyer  │  mise  │  prospera  │  …    │
        └────────────────────────────────────────────────────────────────┘
```

Traefik does the routing, so an app is still reachable when Foyer itself is down.

### What an app promises

1. **It runs at `/` or under a path**, set by one setting (`PathBase`). At `/` it's standalone.
2. **It serves a manifest**: id, name, icon, version, contract version, tabs, health address, and which of the optional parts it offers.
3. **It checks every sign-in itself.** Foyer is never trusted to have done it.
4. **It works without Foyer.** The switcher disappears and nothing else changes.
5. **It changes only its own part of the database**, and has its own release.

Optional, asked for live as the signed-in person with a short time limit: **cards** for the home page, **coming up** (dated things), and **search**.
An app that doesn't answer is left out and said to be unavailable.

### One database

One PostgreSQL database, with a named section (a schema) for each app and one, `home`, for what everybody uses.

- **`home`** holds people, places, things and links between records. Any app can point straight at these rows, so "who" and "where" mean the same everywhere. Its tables come in a
  small package: whichever app starts first creates or updates them, so an app deployed alone has them too. Changes to it only ever add.
- **Reading across apps** is an ordinary join: what dinner cost, what the garden will have ready for the meal plan, which bill goes with which appliance. Each app says which of its data is for
  others by publishing it as views, and others read those, not its tables. This is the rule that keeps updates independent: the app can rearrange its tables without breaking the rest.
- **Changing another app's data** goes through that app's API, so its rules and permissions still apply.
- **Who may see what is still decided for each person.** Children sign in to Mise, and Prospera keeps some things to one adult. An app showing another's data follows the owner's rules for it.
- **Backups:** one backup covers everything, at one moment. Each app's section can also be restored alone. This makes a nightly backup, kept on a second machine, a requirement before anything moves.

**Moving in, measured:** Mise has 37 tables and Prospera 53, all in the default section of separate databases. Only two names clash: `people` and the migration history. Neither app names a section today, so each
needs its hand-written SQL checked (11 files outside migrations in Mise, 17 in Prospera). Feeding moves from PostgreSQL 15 to 17 with its rework. The two `people` tables become one, checked by hand; there are only a few rows.

### What Foyer itself does

- **Home:** today, from every app: tonight's dinner, bills due, medicine due, what to plant.
- **The switcher:** the same small menu in every app. It comes from a shared component, with the app list cached, so it still draws when Foyer is down.
- **People:** looks after the one list of who lives here, in `home`. Each app adds what only it needs: allergies in Mise, pay in Prospera.
- **Later:** places (rooms, garden beds) and one place for notification settings.

### Shared code

A few small packages: sign-in, hosting, the page shell and design tokens, the contract, and the test harness. Apart from the `home` tables, they hold **no** household types or
database entities: sharing those would force every app to upgrade together. A `dotnet new` template starts the next app with all of it.

### Sign-in

Each app signs in with Entra ID by itself, normally without asking again while the Entra session lasts. The apps don't share a cookie: any app holding the
shared keys could make a session for any other.

### Between apps

Read through published views, change through `/v1` APIs. No message bus yet: there's nothing for it to carry, though one database would make it simple to add. A feature that joins two apps appears only when both are there, and neither breaks without the other.

### AI assistants

Each app keeps its own `/mcp`. Assistants can already connect to several, and one combined endpoint would need care not to pass a person's token along.

## The address question

| | **Everything on one address (recommended)** | Everything on its own address | Mixed |
|---|---|---|---|
| Example | `foyer.<domain>/mise/`, `/prospera/` | `mise.<domain>`, `prospera.<domain>` | Prospera on its own, the rest on Foyer's |
| Installed on an iPhone | One icon, free movement everywhere | Moving between apps opens a browser sheet | One icon; only Prospera opens separately |
| If one app has a script-injection bug | It can act in Prospera as you | It stays in that app | It can't reach Prospera |
| Work | Rewrite addresses in all | Almost none | Rewrite Mise's; new apps start right |

Browsers separate sites by address, not by path: the service worker specification says plainly that a path is
["not considered a hard security boundary"](https://w3c.github.io/ServiceWorker/). Mise brings in recipes from other websites, which is where such a bug would most likely come from.

An earlier draft kept Prospera on its own address for that reason. With everything mixed together, other apps will show money anyway, so the separate address would protect much less and
still spoil free movement. The better defence is in every app: Prospera's strict content security policy, which refuses injected scripts, becomes part of the shared packages, and Mise takes it on before it moves.

Because each app can run either way, this can be changed later. The cost of changing is that phones lose the installed icon, notification sign-up and any unsent offline changes.

## Reworking Feeding

Same data and same screens, rebuilt the way Mise and Prospera are: static pages with htmx over a proto-first `/v1`, using the shared shell and design tokens.

**Why it's worth doing beyond the look.** Feeding's own ADR-0010 traces its trouble reopening on phones largely to the live connection each page needs, and says true offline use would mean rebuilding
how it reaches its data. The rework removes that connection, and Mise already has a queue for changes made offline. Logging a feed at 3 am with no signal is the case that matters.

**Size, measured:** about 25,000 lines of Razor in 125 files, 11,000 of CSS and some 30 real pages. MudBlazor is a thin layer (mostly icons), so removing it is the easy part. The hard part is that
33 pages keep their state on the server and call the services directly.

**What stays:** the database and its history, and most of the 14,500 lines of services. Only 5 service files refer to Blazor or MudBlazor.

**How, without a gap in the records:**

1. Put a `/v1` API over the existing services. The current pages carry on unchanged.
2. Build the new pages beside the old ones, on the same database, starting with what's used most: home, logging a feed, nappy or sleep, and the timeline.
3. Switch each page over once it has been used for real. Then charts, solids, medicines and settings.
4. Remove the old pages, the live connection, MudBlazor and the unfinished WebAssembly projects.

**Needs its own answer:** Lumen's streamed replies, the camera, running sleep timers and live updates between two phones. Mise's notify-only hub and timers cover the last two; the others need a small design.
Medicine doses get tests against the present behaviour before anything moves.

## Order of work

1. **Try it on real phones.** Two throwaway apps under one address: installed movement, one service worker each, notifications from both, silent sign-in. The iPhone
   behaviour is the least certain thing in the research, and everything after leans on it.
2. **Foyer, linking out.** Sign-in, home page, people, and a switcher to the three apps **where they are now**. No app changes needed, and useful at once.
3. **Nightly backups, then one database**: the `home` section first, then Mise and Prospera moved in, one at a time, each with a rehearsal on a copy.
4. **Shared packages and the template**, drawn out of Prospera and Mise with no change in behaviour.
5. **Tablinum, the first new app**, made from the template: things, manuals, receipts, warranties and upkeep. It proves the contract on an app with nothing to lose. In the self-hosted
   projects looked at, linking things to their documents was the most wanted connection.
6. **Feeding, reworked** on the same packages, and moved under Foyer's address when it's done. Until then it's linked where it is.
7. **Mise and Prospera under Foyer's address**, with the old addresses still redirecting.
8. **Cards, coming up and search**, app by app.
9. **Potager**, the garden: what's planted, when to sow and pick, and what's ready going to Mise's pantry.


## Departures from the platform standard

- **ARCH-001 and ARCH-004, contracts in proto:** reading another app's published views is a contract in SQL. Changes to data still go through proto APIs.
- **ARCH-080, one image per release:** each app is its own product with one image of its own. See ADR-0001.
- **ARCH-030 to 034, messaging:** not used until something needs it.
- **ARCH-070, Blazor Server and MudBlazor:** static pages with htmx, as Mise and Prospera already do.

## To decide

1. **Prospera under the same address as the rest?** Recommended, now that everything is to be mixed.
2. **Must Mise stay public?** If so, the shared packages Mise uses have to be public too, because GitHub Packages asks for a token even to read public ones. Publishing to nuget.org is permanent in practice.
   This isn't needed until step 4.
3. **Which comes first, Tablinum or Feeding?** Tablinum first proves the shared parts on an app with no records to lose. Feeding first helps sooner.
4. **The names** Tablinum and Potager.
