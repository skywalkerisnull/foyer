# ADR-0001: Separate apps behind one front door

**Status:** Proposed, 27 December 2026
**Departs from:** ARCH-080 (one runtime image per release)

## Context

The household has three .NET apps and will have more. They should feel like one product, be updated independently, and be deployable alone. The first
idea was a .NET plugin architecture. The owner means to mix the apps' data freely, so they share a database. One app, Feeding, is built on a different Blazor model until it's reworked.

## Decision

A "plugin" is a separate app: its own process, repository and release. The apps share one database, each with its own section and a common `home` section. It joins Foyer by keeping a small contract (a configurable path, a manifest, its own checking of sign-ins).
Foyer never loads another app's code.

## Why not plugins inside one program

- Services can't be added to an ASP.NET Core host after it's built, so a new version of a module means a restart of everything.
- Loading ASP.NET Core into separate load contexts is [an open request since 2020](https://github.com/dotnet/aspnetcore/issues/21159), and unloading controllers is [reported broken on .NET 11](https://github.com/dotnet/aspnetcore/issues/70612) (not confirmed by a maintainer).
- One module crashing can take the rest down. Microsoft: ["Untrusted code cannot be safely loaded into a trusted .NET process"](https://learn.microsoft.com/en-us/dotnet/core/tutorials/creating-app-with-plugin-support), and for a security *or reliability* boundary use the operating system.
- Umbraco [dropped installing packages at run time](https://umbraco.com/blog/packages-in-umbraco-9-via-nuget/); Oqtane's lead developer says it ["relies on app restarts"](https://github.com/oqtane/oqtane.framework/issues/6491#issuecomment-6473227371) for modules.

## Consequences

- An update or a crash is contained to one app, and Feeding can join before its rework is done.
- There are more containers to run. Their memory use wasn't measured.
- Shared behaviour has to be kept in step through packages, and the look of the apps can drift apart if upgrades are put off.
- An app that wants to sit under Foyer's address must stop assuming it owns the whole site.

## What would make us revisit it

Updating apps independently stops mattering, or several small modules change together and cost more to run apart than they gain. They could share one program and still keep the contract.
