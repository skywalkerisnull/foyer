# Foyer: proposed design

27 December 2026. **Proposed, not approved.** "Measured" means counted in the code that day; everything else is judgement unless it links to a source.

## What is wanted

An "ERP for the home": Mise, Prospera and Feeding now, then gardening, manuals and documents, and whatever comes next. Each part can be
updated by itself, all are reached from the same domain with free movement between them, and any can be deployed alone.

**Not goals:** a plugin marketplace, other households, one shared database, rewriting the apps that work today.

**It has failed if** updating the garden app can take the shopping list down, if a bug in one app can expose the family's money,
or if looking after the platform takes more time than the apps.

## Where things stand

- **Mise and Prospera share a skeleton, by copying.** Measured: `ClientAssertion.cs` and `RoleClaimsTransformation.cs` are identical apart from
  names, as are 39 of 40 lines of `AssetVersions.cs` and about four in five of Mise's `AuthSetup.cs` and `Hosting.cs`. Both carry the same 986-line test script.
- **Each believes it owns the whole site.** Both have `/`, `/people`, `/v1` and `/mcp`. Measured with simple searches, so roughly: 270 root addresses in Mise and 310 in Prospera.
- **Feeding is a different kind of app:** interactive Blazor (Server and WebAssembly), MudBlazor, controllers, and its own PostgreSQL 15.
- **Mise is a public repository.** The others are private.

## The ways it could be built

| | A. Plugins loaded into one program | B. One program, modules built in | C. Separate apps, one front door |
|---|---|---|---|
| Update one alone | Yes, but everything restarts | No, the whole program ships | Yes |
| Deploy one alone | Needs a second host for each | Needs a second host for each | Yes, already true |
| One app's bug reaching another's data | Nothing stops it | Nothing stops it | Separate process, database and login |
| Feeding joins as it is | No | Hard | Yes |
| Main cost | Edges ASP.NET Core doesn't support | Everything upgrades together | Shared packages, addresses, routing |

**Recommended: C.** A "plugin" is an app that keeps a small contract. It's what Home Assistant does with its add-ons, and Nextcloud built
AppAPI to move apps out of its own process. None of the six .NET module platforms checked can swap a module without a restart, and Microsoft's own
plugin guide says to use the operating system for a security boundary.

B stays open for later: several *small* modules could share one program without changing the contract.

## How it fits together

```text
                       Traefik (already there)
     foyer.<domain>/            foyer.<domain>/mise/         prospera.<domain>/
            │                           │                            │
        ┌───┴────┐   manifest,      ┌───┴────┐                 ┌─────┴────┐
        │ Foyer  │◄── cards ────────│  Mise  │                 │ Prospera │
        └───┬────┘                  └───┬────┘                 └─────┬────┘
        foyer db                     mise db                    prospera db
```

Traefik does the routing, so an app is still reachable when Foyer itself is down.

### What an app promises

1. **It runs at `/` or under a path**, set by one setting (`PathBase`). At `/` it's standalone.
2. **It serves a manifest**: id, name, icon, version, contract version, tabs, health address, and which of the optional parts it offers.
3. **It checks every sign-in itself.** Foyer is never trusted to have done it.
4. **It works without Foyer.** The switcher disappears and nothing else changes.
5. **It keeps its own database, migrations, backups and release.**

Optional, asked for live as the signed-in person with a short time limit: **cards** for the home page, **coming up** (dated things), and **search**.
An app that doesn't answer is left out and said to be unavailable.

### What Foyer itself does

- **Home:** today, from every app: tonight's dinner, bills due, medicine due, what to plant.
- **The switcher:** the same small menu in every app. It comes from a shared component, with the app list cached, so it still draws when Foyer is down.
- **People:** the one list of who lives here (id, name, colour, sign-in). Each app keeps what only it needs: allergies in Mise, pay in Prospera. An app alone uses its own list.
- **Later:** places (rooms, garden beds), links between records in different apps, and one place for notification settings.

### Shared code

A few small packages: sign-in, hosting, the page shell and design tokens, the contract, and the test harness. They hold **no** household types or
database entities: sharing those would force every app to upgrade together. A `dotnet new` template starts the next app with all of it.

### Sign-in

Each app signs in with Entra ID by itself, normally without asking again while the Entra session lasts. The apps don't share a cookie: any app holding the
shared keys could make a session for any other.

### Between apps

Plain HTTP between versioned `/v1` APIs. No message bus yet: there's nothing for it to carry. A feature that joins two apps appears only when both are there, and neither breaks without the other.

### AI assistants

Each app keeps its own `/mcp`. Assistants can already connect to several, and one combined endpoint would need care not to pass a person's token along.

## The address question

| | Everything on one address | Everything on its own address | **Mixed (recommended)** |
|---|---|---|---|
| Example | `foyer.<domain>/mise/`, `/prospera/` | `mise.<domain>`, `prospera.<domain>` | Prospera on its own, the rest on Foyer's |
| Installed on an iPhone | One icon, free movement everywhere | Moving between apps opens a browser sheet | One icon; only Prospera opens separately |
| If one app has a script-injection bug | It can act in Prospera as you | It stays in that app | It can't reach Prospera |
| Work | Rewrite addresses in all | Almost none | Rewrite Mise's; new apps start right |

Browsers separate sites by address, not by path: the service worker specification says plainly that a path is
["not considered a hard security boundary"](https://w3c.github.io/ServiceWorker/). Mise brings in recipes from other websites, which is where such a bug would most likely come from.

Because each app can run either way, this can be changed later. The cost of changing is that phones lose the installed icon, notification sign-up and any unsent offline changes.

## Order of work

1. **Try it on real phones.** Two throwaway apps under one address: installed movement, one service worker each, notifications from both, silent sign-in. The iPhone
   behaviour is the least certain thing in the research, and everything after leans on it.
2. **Foyer, linking out.** Sign-in, home page, people, and a switcher to the three apps **where they are now**. No app changes needed, and useful at once.
3. **Shared packages and the template**, drawn out of Prospera and Mise with no change in behaviour.
4. **Tablinum, the first new app**, made from the template: things, manuals, receipts, warranties and upkeep. It proves the contract on an app with nothing to lose. In the self-hosted
   projects looked at, linking things to their documents was the most wanted connection.
5. **Mise under Foyer's address**, with the old address still redirecting.
6. **Cards, coming up and search**, app by app.
7. **Potager**, the garden: what's planted, when to sow and pick, and what's ready going to Mise's pantry.

Feeding is linked from step 2 and otherwise left alone.

## Departures from the platform standard

- **ARCH-080, one image per release:** each app is its own product with one image of its own. See ADR-0001.
- **ARCH-030 to 034, messaging:** not used until something needs it.
- **ARCH-070, Blazor Server and MudBlazor:** static pages with htmx, as Mise and Prospera already do.

## To decide

1. **Prospera's address:** its own (recommended), or under Foyer's with the rest?
2. **Must Mise stay public?** If so, the shared packages Mise uses have to be public too, because GitHub Packages asks for a token even to read public ones. Publishing to nuget.org is permanent in practice.
   This isn't needed until step 3.
3. **The names** Tablinum and Potager.
