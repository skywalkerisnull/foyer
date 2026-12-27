# ADR-0001: Modules in one build, run whole or split

**Status:** Accepted, 27 December 2026. Replaces the first draft, which kept the apps separate behind a front door.
**Follows:** ARCH-080, ARCH-081, ARCH-082

## Context

Foyer has to feel like one application, run either as a single container or as a container for each part, and let a part be updated alone when split. The owner is happy to rewrite what's needed and wants the data mixed.

## Decision

Each part is a module: a library compiled into one host. Configuration says which modules run in a container, and YARP in the host passes on requests for modules that run elsewhere. One image, one repository, one database with a schema for each module.

## Why not load modules at run time

- Services can't be added to an ASP.NET Core host after it's built, so a new version means a restart anyway.
- Loading ASP.NET Core into separate load contexts is [an open request since 2020](https://github.com/dotnet/aspnetcore/issues/21159), and unloading controllers is [reported broken on .NET 11](https://github.com/dotnet/aspnetcore/issues/70612) (not confirmed by a maintainer).
- Umbraco [dropped installing packages at run time](https://umbraco.com/blog/packages-in-umbraco-9-via-nuget/).

## Why not separate apps

It splits well, but a single container would be several programs side by side, and one look and one menu would have to be kept matching across separate codebases.

## Consequences

- Modules can be off, missing or stopped, so whatever joins two of them must be able to vanish by itself.
- The same code serves both arrangements, so both have to be tested, always.
- Modules follow rules a separate app wouldn't need: full page addresses, nothing that acts on every request, no use of another module's classes.
- In one container there is no isolation between modules. Microsoft's advice for a security or reliability boundary is [the operating system](https://learn.microsoft.com/en-us/dotnet/core/tutorials/creating-app-with-plugin-support); running split gives some of that back for crashes, though the database is still shared.
- When split, Foyer's own container is in front of the rest: while it restarts, nothing is reachable. Traefik can send `/mise/` straight to Mise's container if that matters.

## What would make us revisit it

A part that can't be a .NET module, or one that needs real protection from the others.
