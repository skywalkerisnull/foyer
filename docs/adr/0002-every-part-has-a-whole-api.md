# ADR-0002: Everything a page can do, an app can do

**Status:** Accepted, 27 December 2026
**Follows:** ARCH-001 to 010, IDN-022

## Context

The owner wants to be able to make dedicated mobile apps later. That works only if nothing lives in the web pages alone.

## Decision

- **Pages are one client of the API.** A page or a form post gets and changes data only through its part's REST/JSON API. No component or web endpoint uses a database context, a connection or a domain service. A test in each part fails if one does.
- **Proto first.** Every `/v1` route is generated from a `.proto` by gRPC JSON transcoding. None is written by hand; a test checks. Apps speak JSON over HTTPS: the proxy and the containers' plain ports don't carry native gRPC, and nothing needs it yet.
- **The rules are in the API:** who may do it, what's valid, what it costs, when to start cooking. A page only lays out what it's told.
- **The shell has an API too:** `/v1/me`, `/v1/parts`, `/v1/people`, `/v1/attention` and `/v1/search`, each gathered from every part. What a Home card shows comes from that part's own API. An app never reads HTML.
- **One sign-in for apps:** authorization code with PKCE as a public client, with the same bearer tokens and roles. No API keys and no passwords kept by an app.
- **Old apps keep working.** An installed app can't be updated with the server, so a `v1` route or field is only ever added to. `buf breaking` checks it against the last release.
- **One address.** Every part's API is under the one host (`/mise/v1`, `/prospera/v1`) in either arrangement, so an app never knows how Foyer is deployed.

## Exceptions

- The frame around each page (`ShellData`) reads `home` directly, because a part running alone draws the same frame. Everything it shows is also in the API.
- A link between parts (`PartLink`) runs its own query over published views. The part showing it offers the same answer in its API.

## What would make us revisit it

An app that has to work for days offline and merge changes would need a sync contract, not only these routes.
