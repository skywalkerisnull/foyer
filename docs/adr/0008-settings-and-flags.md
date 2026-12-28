# ADR-0008: Settings and flags

27 December 2026. Built.

Amended by [ADR-0019](0019-settings-cascade.md), accepted 28 December 2026 and not yet built: a setting gains levels above and below the household, and is read "for whom" rather than as configuration. Until that's built, this holds.

## Context

Whether Mise uses Coles, or which time zone the house is in, could only be changed by editing the containers' configuration and restarting. With a container per part that's several
files that must agree. New features also need a way to be turned off without a deploy.

## Decision

- **A part lists its settings** in `ModuleInfo`, as it does its notifications and permissions: an id (`mise.coles`), the configuration key it's read by, a title, a kind (on or off, a
  choice, a number, words, a time zone) and what's usual. A flag is a setting that's on or off. A feature the household can turn off is more than
  one: it takes its tab, pages and reminders with it, and may be chosen for each child (ADR-0012).
- **It's read as configuration.** What's chosen is laid over the container's own configuration (`LiveSettings`), so code asks `configuration["Coles:Enabled"]` or
  `IOptionsSnapshot<T>` and needs nothing of Foyer's. `IOptions<T>` reads once and doesn't see a change.
- **What the container was started with is what's usual.** Each container writes that down for its own parts, so the settings page and a front without the part know it too. Choosing
  the usual again keeps nothing.
- **Kept in `home.setting_values`** since ADR-0019, and in `home.settings` too until going back a version no longer matters; looked at every two seconds by every container and at once by the one that changed it. Without the database, the last known hold.
- **Adults only, on the settings page or `SettingsService`.** No assistant's tool can call it.
- **Never a secret, and never what only the container's owner may say**: sign-in, addresses, database, keys. `ModuleSet` lets a part declare only keys under its own name, and refuses to start with any other (ADR-0019). Secrets belong to integrations.

## Consequences

- A setting is the household's. What's one person's stays with them: notifications, light or dark, what they may do.
- A value this version can't have, chosen or given to the container, is passed over for what's usual, so what the page shows is what's in use.
- A setting whose part hasn't started with this version isn't shown yet: what's usual there isn't known.
- Changing the time zone moves when reminders come. One already sent isn't sent again: they're remembered by the clock on the wall.
- Turning assistants off (`home.assistants`) refuses every assistant's token at the door, in every container.
- Few settings. One that nobody would change is a constant.

## A person's own time zone

28 December 2026. Built. Moments are kept in UTC. The household's time zone (`Home:TimeZone`) is what the house goes by: dinner, watering, reminders of them. A person also has their own,
for what happens or falls due for them: the one they chose, else where their browser last was, else the household's. A part asks `IZones` for either, by the person or by their
subject. Things with a time are shown at the reader's own; a date without a time stays that date and is never moved. When theirs differs, the page says by how much.
