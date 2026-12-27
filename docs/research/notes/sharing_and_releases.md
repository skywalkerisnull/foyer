# Sharing code, data and events between independently released .NET apps

Researched 27 December 2026. "Inference" marks my own reasoning. App names A, B, C are those in the background file. No code was run or changed; tiers not run, no Meridian verdict.

**Recommendation in brief (inference from everything below)**

1. **Repositories:** keep one repo per app and add one *public* platform repo. The mix of a public A and a private, sensitive B decides this, not a general preference. If A could go private, one private monorepo for A, B and the new apps would be less work.
2. **Packages:** a few small packages, published to nuget.org from the platform repo. Avoid GitHub Packages for anything A needs.
3. **Data:** one database per app. One small home app owns people. Other apps keep the person id and a small local copy, refreshed by plain HTTP.
4. **Events:** none at first. When needed, Wolverine's *HTTP* transport with its durable outbox. Its PostgreSQL transport does not join apps in different databases.
5. **Cross-app features:** each app serves a manifest and small `cards`, `search` and health endpoints. The home app calls them with short timeouts.
6. **MCP:** leave each app its own endpoint. Aggregate only if having several connectors proves annoying.

Versions seen (from GitHub releases on 27 Dec 2026)

| Project | Latest seen | Date |
|---|---|---|
| [Wolverine](https://github.com/JasperFx/wolverine/releases) | 7.4.3 | 24 Dec 2026 |
| [Aspire](https://github.com/microsoft/aspire/releases) | 17.0.2 | 16 Dec 2026 |
| [MCP specification](https://github.com/modelcontextprotocol/modelcontextprotocol/releases) | 2026-07-28 | 28 Jul 2026 |
| [MCP C# SDK](https://github.com/modelcontextprotocol/csharp-sdk/releases) | 2.5.0 | 18 Dec 2026 |
| [microsoft/mcp-gateway](https://github.com/microsoft/mcp-gateway/releases) | 1.0.1 | 16 Nov 2026 |
| [BaGetter](https://github.com/bagetter/BaGetter/releases) | 1.6.6 | 26 Nov 2026 |
| [Nerdbank.GitVersioning](https://github.com/dotnet/Nerdbank.GitVersioning/releases) | 3.10.94 stable, 3.11 beta | Aug / Dec 2026 |
| [MinVer](https://github.com/adamralph/minver/tags) | 8.0.0 (8.1.0 alpha) | date not checked |
| [dotnet-affected](https://github.com/leonardochaia/dotnet-affected/releases) | 7.0.1 | 7 Oct 2026 |
| [PactNet](https://github.com/pact-foundation/pact-net/releases) | 5.1.0 | 2 Dec 2026 |

## Repositories: monorepo, one repo per app, or submodules?

### Takeaway
Coding agents do find changes across repos hard, which favours a monorepo for one developer. No source shows by how much a monorepo helps. Mixed public and private code is the stronger constraint here, and points to one repo per app plus a public platform repo.

### Cited Findings

**AI agents and very small teams**
- WideSWE (arXiv, Sept 2026): full success on tasks spanning repos ranged from 10.83% to 42.50% across seven agent setups. Failures were missing a needed change, leaving it unfinished, or not fully satisfying the request. Working on repos jointly let agents use related repos to guide the work; working separately recovered skipped work. — [arXiv 2609.33382 abstract](https://arxiv.org/abs/2609.33382)
- CrossSWE (arXiv, Nov 2026): the best of five models passed 58.48% first time, and inconsistency between repos was the most common failure (44.2%). — [arXiv 2611.01484 abstract](https://arxiv.org/abs/2611.01484)
- Nx argues that an agent in one repo "can't see the consumers of the code it's changing". It also says separate repos are right when strict repository-level access control is a hard requirement, or little code is shared. Nx sells monorepo tooling. — [Nx](https://nx.dev/docs/kb/monorepo-vs-polyrepo)
- Claude Code can read and edit another repository in the same session with `--add-dir` or `additionalDirectories`. The added repo's CLAUDE.md loads only for `--add-dir`, with `CLAUDE_CODE_ADDITIONAL_DIRECTORIES_CLAUDE_MD=1`. — [Claude Code docs](https://code.claude.com/docs/en/large-codebases)
- In a monorepo, the same docs support a CLAUDE.md per directory and sparse worktrees (`worktree.sparsePaths`). — [Claude Code docs](https://code.claude.com/docs/en/large-codebases)
- A Microsoft team runs 50+ service repos with shared analyzer packages, central package management and one pinned SDK per repo, and built its own agent system to roll changes across them. This shows both that it works and that rollout becomes a job of its own. — [Aspire blog, 4 June 2026](https://devblogs.microsoft.com/aspire/aspire-windows-365-part2)

**Independent releases from a monorepo**
- GitHub Actions path filters start a workflow only when matching files change. They do not apply to tag pushes. A workflow skipped by a path filter leaves its checks "Pending", which blocks a pull request that requires them. — [GitHub workflow syntax](https://docs.github.com/en/actions/reference/workflows-and-actions/workflow-syntax)
- `dotnet-affected` compares with a baseline commit and walks the MSBuild graph to find affected projects. — [dotnet-affected](https://github.com/leonardochaia/dotnet-affected)
- MinVer supports per-project versions with tag prefixes, such as `main-1.0.0` and `ext-1.0.0`. CI needs `fetch-depth: 0`. — [MinVer README](https://github.com/adamralph/minver)
- Nerdbank.GitVersioning uses a `version.json` per folder; `pathFilters` stops a commit in one project raising another's version. — [NB.GV path filters](https://github.com/dotnet/Nerdbank.GitVersioning)

**Keeping history on a merge**
- `git filter-repo --to-subdirectory-filter <dir>` rewrites a repo as though it had always lived in that folder, and `--tag-rename` adds a prefix so tags don't collide. — [git-filter-repo manual](https://github.com/newren/git-filter-repo/blob/main/Documentation/git-filter-repo.txt)

**Public and private together**
- A public repo can call reusable workflows only from public repos. A private repo can use both. — [GitHub reusable workflow access](https://docs.github.com/en/actions/reference/workflows-and-actions/reusing-workflow-configurations)
- A workflow's own token is scoped to its own repo; checking out another private repo needs a personal access token. — [actions/checkout](https://github.com/actions/checkout)

### Inferences

| Option | For | Against | Fit |
|---|---|---|---|
| Private monorepo | One change covers platform and apps; no feed; agent sees everything | A stops being public, or needs a one-way public mirror; CI must work out what to build; private B sits in every agent session | Best only if A can go private |
| Repo per app + **public** platform repo | Keeps today's repos, pipelines and visibility; real independence | A platform change needs a release, then a bump in each app | **Recommended** |
| Submodule or subtree for the platform | No feed | Pins a commit, not a version; a *private* submodule breaks A for outside builds; subtree copies drift | Not recommended |

- GitHub visibility is per repository, so A and B cannot share one repo and keep today's visibility. The platform repo must be public too, otherwise nobody outside can build A.
- Reduce the cost of several repos by checking them out side by side, starting agents with `--add-dir ../platform`, and adding an MSBuild switch that swaps package references for project references locally. CI should always use packages.
- Run each platform pull request against A and B as consumers. This replaces most of what a monorepo would catch. The public platform repo's CI must not expose private B, so trigger B's build from B's side.
- C is different (interactive Blazor, MudBlazor). Leave its repo alone. It can join through the manifest and HTTP endpoints without taking UI packages.
- Rewriting history changes commit ids, so any earlier references to them (deploy records, test launches) would no longer match.

### Gaps
- No study found that compares the same work in a monorepo and in several repos. The two papers show that cross-repo work is hard, not that merging repos fixes it. I read abstracts only.
- No independent evidence found for one-person teams.

## Shared .NET packages: where to publish, how to version, how to avoid coupling

### Takeaway
Publish the platform packages publicly on nuget.org. GitHub Packages needs a token even for public NuGet packages, which breaks casual builds of a public repo. Keep packages small, technical and optional to upgrade.

### Cited Findings

**GitHub Packages**
- "You need an access token to publish, install, and delete private, internal, and public packages." Outside Actions only a classic personal access token works. — [GitHub NuGet registry](https://docs.github.com/en/packages/working-with-a-github-packages-registry/working-with-the-nuget-registry)
- In Actions, `GITHUB_TOKEN` can install from another repo once that repo has been granted read access to the package. New packages are private by default. — [GitHub NuGet registry](https://docs.github.com/en/packages/working-with-a-github-packages-registry/working-with-the-nuget-registry)
- Public packages are free. The Free plan includes 500 MB of storage (shared with Actions artifacts) and 1 GB of transfer a month for private ones. Container registry storage and bandwidth are currently free. — [GitHub Packages billing](https://docs.github.com/en/billing/concepts/product-billing/github-packages)

**nuget.org**
- Trusted publishing swaps long-lived API keys for short-lived credentials issued to a GitHub Actions run. — [Microsoft Learn](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing)
- Packages can be unlisted but not permanently deleted, and an unlisted one can still be installed by exact version. — [NuGet deletion policy](https://learn.microsoft.com/en-us/nuget/nuget-org/policies/deleting-packages)

**Self-hosted feed**
- BaGetter supports API keys and read-through caching of nuget.org or another feed. — [BaGetter configuration](https://github.com/bagetter/BaGetter/blob/main/docs/docs/configuration.md)

**Docker builds with a private feed (only if one is used)**
- NuGet reads `NuGetPackageSourceCredentials_{name}` with the value `Username=…;Password=…`. It ignores a malformed value silently. — [Authenticated feeds](https://learn.microsoft.com/en-us/nuget/consume-packages/consuming-packages-authenticated-feeds)
- A community guide passes credentials with BuildKit `--mount=type=secret`, which keeps them out of image layers. — [DEV Community (secondary source)](https://dev.to/fivenineslab_30/adding-private-nuget-feeds-in-multi-stage-dockerfiles-without-breaking-your-build-3pc4)

**Razor class libraries**
- A library's `wwwroot` is packed automatically and served by the consuming app at `_content/{PACKAGE ID}/`. — [Microsoft Learn, updated Dec 2026](https://learn.microsoft.com/en-us/aspnet/core/razor-pages/ui-class?view=aspnetcore-11.0)
- When both have the same Razor view, partial or page, the app's version wins. The page says this for `.cshtml`; it does not say it for Razor components. — [Microsoft Learn](https://learn.microsoft.com/en-us/aspnet/core/razor-pages/ui-class?view=aspnetcore-11.0)

**Versions and updates**
- Central package management keeps versions in one `Directory.Packages.props`. Only the file nearest a project applies unless it imports the parent. — [NuGet CPM](https://learn.microsoft.com/en-us/nuget/consume-packages/central-package-management)
- Dependabot reads GitHub-hosted private packages with its own `GITHUB_TOKEN` once each package grants the repo read access; no PAT is needed. — [GitHub Dependabot registries](https://docs.github.com/en/code-security/how-tos/secure-your-supply-chain/manage-your-dependency-security/configure-access-to-private-registries)
- Renovate reads `.props` files too, but with bare versions such as `1.2.3` it finds no updates unless `rangeStrategy` is `bump`. — [Renovate NuGet manager](https://github.com/renovatebot/renovate/blob/main/lib/modules/manager/nuget/readme.md)

**Templates**
- `dotnet new` templates are distributed as NuGet packages and can come from a chosen feed. — [Microsoft Learn](https://learn.microsoft.com/en-us/dotnet/core/tools/custom-templates)

**Coupling**
- If a library update means all services must deploy together, "you have actually built a distributed monolith". The advice is small libraries with few dependencies, optional upgrades, and extracting code only after it has proved itself in several services. Copying from a template is also acceptable. — [INNOQ (2016)](https://www.innoq.com/en/blog/2016/11/the-perils-of-shared-code)

### Inferences
- nuget.org removes all feed credentials from Docker, Dependabot, outside contributors and the server. The price is that the packages are public and permanent, so they must hold nothing about the household or B's domain. Check the package id prefix does not reveal anything unwanted.
- BaGetter adds a service to run, back up and expose to CI, so it solves nothing here.
- Suggested packages, taken from what A and B already duplicate:
  1. `ServiceDefaults`: OpenTelemetry, health, version header.
  2. `Auth`: sign-in setup, role mapping, access token forwarding.
  3. `Web`: design tokens, shell and htmx navigation, as a Razor class library.
  4. `Notifications`: Web Push.
  5. `Testing`: test harness.
  6. `Contracts`: protos for manifest, cards, search and people.
  7. A `dotnet new` template for new apps.
- Do not share: domain types, EF entities or a shared DbContext, migrations, or any "Common" package.
- Rules to avoid the trap:
  - A package enters only when two apps already have the code.
  - Every app must work on the current and previous platform minor version.
  - Shared contracts only gain fields.
  - An app never has to upgrade in order to release.
- Release all platform packages under one version at first (MinVer, one `v` tag). Separate versions are overhead at this size. MinVer is simpler than Nerdbank.GitVersioning because the tag is the version.
- `_content/{PackageId}/…` is root-relative, so whether each app has its own subdomain or a path on one domain affects these addresses and the service worker. The routing research should settle that. A's asset version links and offline file list would also need to cover `_content` files.
- With static SSR, two apps on different platform versions can show slightly different menus. That is acceptable; build the menu entries from data (the registry), not from the package.

### Gaps
- Not verified: nuget.org account pricing, or Dependabot with central package management for this exact setup.

## Data: databases, shared people, events

### Takeaway
Keep one database per app and give people one owner. Plain HTTP reads with a small local copy are enough for 2 to 6 users. Wolverine's PostgreSQL transport needs both apps in the *same* database, so use its HTTP transport when events are justified.

### Cited Findings

**Ownership**
- Each service must own its data; others reach it only through its API or messages. If several services used the same data, schema updates would need coordinated updates to all of them. — [Microsoft Learn](https://learn.microsoft.com/en-us/dotnet/architecture/microservices/architect-microservice-container-applications/data-sovereignty-per-microservice)
- The same person can share an id while each context keeps its own model of them. — [Microsoft Learn](https://learn.microsoft.com/en-us/dotnet/architecture/microservices/architect-microservice-container-applications/data-sovereignty-per-microservice)
- For screens across services: an aggregator for simple cases, a copied read table for complex ones. Constantly aggregating may mean the services should be merged. Long chains of synchronous HTTP calls are discouraged. — [Microsoft Learn (2023)](https://learn.microsoft.com/en-us/dotnet/architecture/microservices/architect-microservice-container-applications/distributed-data-management)

**Wolverine over PostgreSQL**
- For messaging between two applications: "make sure to use the same transportSchema!" Applications sharing one physical database should each have their own envelope schema. — [Wolverine PostgreSQL docs](https://wolverinefx.net/guide/durability/postgresql.html)
- The transport is tied to the database of the application's PostgreSQL message store: the source takes the data source from that store. — [PostgresqlTransport.cs, main branch, Dec 2026](https://github.com/JasperFx/wolverine/blob/main/src/Persistence/Wolverine.Postgresql/Transport/PostgresqlTransport.cs)
- The Marten guide says the PostgreSQL transport "will not span the ancillary databases". — [Wolverine ancillary stores](https://wolverinefx.net/guide/durability/marten/ancillary-stores)
- PostgreSQL `NOTIFY` reaches listeners in the current database only. — [PostgreSQL 17](https://www.postgresql.org/docs/17/sql-notify.html)
- The option to read messages from an external table requires the table to be in the message store's own database. — [Wolverine external tables](https://wolverinefx.net/guide/messaging/transports/external-tables)

**Wolverine over HTTP**
- `WolverineFx.Http` includes a full transport between applications. The receiver calls `MapWolverineHttpTransportEndpoints().RequireAuthorization()`. The sender uses `ToHttpEndpoint(url).UseDurableOutbox()`, which stores messages first and delivers them later if the receiver is down. — [Wolverine HTTP transport](https://wolverinefx.net/guide/http/transport.html)
- It has a CloudEvents mode (`useCloudEvents: true`) for receivers that are not Wolverine, plus circuit breaking and OpenTelemetry. — [Wolverine HTTP transport](https://wolverinefx.net/guide/http/transport.html)

**Idempotency**
- A durable inbox discards messages it has already handled, but remembers them for only 5 minutes by default (`KeepAfterMessageHandling`). — [Wolverine idempotency](https://wolverinefx.net/guide/durability/idempotency.html)
- `[Deduplicated]` endpoints use the `Idempotency-Key` header: a repeat gets 409, a missing key gets 400. — [Wolverine HTTP deduplication](https://wolverinefx.net/guide/http/deduplication.html)

### Inferences

**Can Wolverine join separate apps in separate databases over PostgreSQL?** Not directly. The choices are:

| Choice | Result |
|---|---|
| All apps in one database, a schema each, shared `queues` schema | Supported, but gives up separate databases, backups and restores, and B's isolation |
| A separate shared "bus" database as the message store | The message is no longer saved in the same transaction as the app's data, so the outbox guarantee is lost |
| **HTTP transport with a durable outbox** | Works across databases and hosts, no broker. **Use this** |
| RabbitMQ | Works, but is another service to run for a few messages a day |

**Database or schema per app:** keep a database each. It gives B its own role and restore point. One server is fine. Add a role per app that cannot connect to the others' databases.

**Who owns people**
- The home app owns only: id, display name, colour or picture, adult or child, active, and the linked sign-in (Entra tenant and object id).
- Domain facts stay where they are used: allergies and portions in A, financial access in B, care records in C.
- Apps store the person id and a local copy of the name, so pages work when the home app is down.
- Never delete a person; mark them inactive. If two are merged, publish old id → new id and keep it.
- Roles should come from sign-in claims, so an app deployed alone still authorises people. The home app must not become a runtime dependency for signing in.
- Existing apps need a one-off mapping from their present ids. Add a nullable `household_person_id` rather than changing keys.

**Least machinery, in steps**
1. **Now:** `GET /v1/people` with an ETag. Apps fetch at start, every 15 minutes, and when they see an unknown id. No events.
2. **First real cross-app action** (such as "add a reminder" or "send a notification"): an authenticated POST with an idempotency key. The receiver has a unique index on (source, key). If losing it matters, send it from an outbox.
3. **When two or more apps must react to the same fact:** Wolverine HTTP transport with the durable outbox. Name events as facts, carry an id and version, and let the receiver fetch details. Keep amounts and health details out of events.
4. **Only if subscribers multiply:** a broker.

- Raise `KeepAfterMessageHandling` to at least a day, and keep the unique business key. A home server can be offline far longer than 5 minutes.
- CloudEvents is worthwhile as naming (`id`, `source`, `type`, `time`) from step 2. The full machinery is only needed when a non-Wolverine app, possibly C, must receive events.
- Calls made for a user should carry that user's identity. Background calls need an app-only token.

### Gaps
- Not run: the HTTP transport was read in docs only. Confirm that receiving is durable, and what happens to duplicates, in a spike.
- The Wolverine docs have no example of two separate databases over the PostgreSQL transport. "Not supported" rests on the docs, the source and PostgreSQL's own behaviour, not on a maintainer's statement.

## Cross-app features: registry, home page, search, notifications, MCP, local running, contract tests

### Takeaway
Give every app the same few small endpoints and let one home app call them live. No central index, no gateway for MCP, and no Pact. `buf breaking` plus one smoke test per consumer is enough.

### Cited Findings

**MCP**
- An MCP host such as Claude Code or Claude Desktop already connects to several servers, one client per server. — [MCP architecture](https://modelcontextprotocol.io/docs/learn/architecture)
- Servers must validate that a token was issued for them, and "MUST NOT accept or transit any other tokens". — [MCP authorization, 2026-07-28](https://modelcontextprotocol.io/specification/2026-07-28/basic/authorization)
- Passing the client's token through to a downstream API is "explicitly forbidden". Proxies that run OAuth flows must also get consent per client. — [MCP security best practices](https://modelcontextprotocol.io/docs/2026-07-28/tutorials/security/security_best_practices)
- Dynamic Client Registration is deprecated in this revision in favour of Client ID Metadata Documents. — [MCP authorization, 2026-07-28](https://modelcontextprotocol.io/specification/2026-07-28/basic/authorization)
- The allowed way to call a second API for a user in Entra is the on-behalf-of flow, which swaps the token for one meant for that API. — [Microsoft Learn](https://learn.microsoft.com/en-us/entra/identity-platform/v2-oauth2-on-behalf-of-flow)

Gateway options:

| Option | What the source says | Fit |
|---|---|---|
| [microsoft/mcp-gateway](https://github.com/microsoft/mcp-gateway) | Routes to and manages MCP servers "in Kubernetes environments"; needs 2026-07-28 clients | Too heavy |
| [Traefik MCP](https://doc.traefik.io/traefik-hub/mcp-gateway/mcp) | Documented as part of Traefik Hub, installed with Helm | Not in the plain Traefik v3 already in use, as far as I could see |
| [LiteLLM](https://docs.litellm.ai/docs/mcp_oauth_passthrough) | One `/mcp` fans out to many; can swap tokens with Entra on-behalf-of; a server's 401 shows up as an empty tool list | Best ready-made option |
| Own aggregator with the [MCP C# SDK](https://github.com/modelcontextprotocol/csharp-sdk) | The SDK has custom list-tools handlers | Small, but ours to maintain |

**Aspire**
- "Aspire itself does not ship multi-repo as a built-in concept." The Microsoft team that wrote this keeps an AppHost in each repo and built its own extension. — [Aspire blog, June 2026](https://devblogs.microsoft.com/aspire/aspire-windows-365-part2)
- Aspire 17 (17 Nov 2026) adds `AddDotnetProject`, which adds a project by path with no project reference. `AddProject` is obsolete but still works. The new method does not support `aspire run --watch` yet. — [What's new in Aspire 17](https://devblogs.microsoft.com/aspire/whats-new-aspire-17/)
- Community packages exist: one clones Git repos into the AppHost, another runs a service as a project at home and a container elsewhere. — [Aspire.PolyRepo](https://github.com/Dutchskull/Aspire.PolyRepo), [Spire.Hosting](https://www.nuget.org/packages/Shirubasoft.Spire.Hosting)

**Contract tests**
- `buf breaking --against` accepts a Git repo, image or archive as the older version. Rule sets include FILE, PACKAGE, WIRE_JSON and WIRE. — [buf CLI](https://buf.build/docs/reference/cli/buf/breaking/), [buf rules](https://buf.build/docs/breaking/rules/)
- Pact suits cases where you control both sides, both are actively developed, and consumers' needs drive the provider. It is not for functional testing or pass-through APIs. — [Pact docs](https://docs.pact.io/getting_started/what_is_pact_good_for)

### Inferences

**Small contract every app serves** (one proto in the platform repo; paths are suggestions)

| Endpoint | Contents | Access |
|---|---|---|
| `/v1/app` | Name, icon, menu entries, home address, app and platform version, features offered | Signed in |
| `/v1/app/cards` | Up to about 3 cards: title, text, link, urgency, expiry | Signed in, as the user |
| `/v1/app/search?q=` | Up to about 10 results: title, kind, link | Signed in, as the user |
| existing health endpoint | Ready or not, no internal details | Public or network-only |

- **Registry:** a configuration list of base addresses in the home app. Runtime discovery is unnecessary for 3 to 8 apps. Cache each manifest so the menu survives an app being down, and let every app keep its own copy of the menu so it can be deployed alone.
- **Home page:** call each app in parallel with about a 1 second limit, and show "not available" for one that fails. Return data, not HTML, so styles, scripts and B's strict CSP stay separate. Each app checks its own permissions, so the home page needs no permission logic.
- **B on the home page:** default to no amounts ("2 bills due"), with detail behind the link. Do not cache B's cards on disk or offline.
- **Search:** ask each app live. A central index would copy B's sensitive data for no gain at this size.
- **Notifications:** share the *code* first and centralise later. One centre is worth it when people want one list and one set of preferences. Then the home app owns devices, preferences and delivery, and apps POST a notification with an idempotency key. Until then each app must be able to send by itself, or deploying alone breaks. Web Push subscriptions belong to a site and its service worker, so moving domains means people subscribe again.
- **Deep links:** treat an app's main addresses as a published contract and keep old ones redirecting. Refer to records across apps as app + kind + id, and let the owning app resolve the address through a `/go/{kind}/{id}` route.
- **MCP:** separate endpoints also keep B's tools out of a chat that only needs recipes. This limits the harm if hostile text in an imported recipe or document tries to steer the assistant. If one endpoint is wanted later, prefix tool names by app, leave B out by default, and exchange tokens rather than forward them.
- **Token forwarding:** the MCP rule has a wider lesson. The home app must not reuse a token meant for itself to call A or B. Use on-behalf-of with separate Entra registrations, or accept one shared API audience for all apps. The shared audience is simpler, but a leak in one app then reaches B, so at least B should keep its own.
- **Local running:** each repo keeps its own AppHost. The platform repo has one "whole house" AppHost that runs published images (`AddContainer`) and swaps in a local checkout with `AddDotnetProject` for the app being changed. Avoid the community packages; they are small and one person's work could stop.
- **Contract tests:** `buf breaking` against the last *released* tag with WIRE_JSON as the minimum, since clients use JSON. In each consumer, one test runs against the provider's published image. Pact adds a broker and process meant for separate teams; skip it.
- Deploy the provider before the consumer, and treat a missing endpoint as "feature absent". That makes release order harmless.

### Gaps
- The gateway market is described mostly by vendors, and changes monthly. Token exchange through LiteLLM was not tested.
- I did not confirm whether Traefik offers MCP features outside Hub.
- No good evidence found on home pages or search across apps at household scale; those parts are design judgement.

## What would change this advice

### Takeaway
Three facts would alter the plan.

### Cited Findings
- See the sections above; nothing new is cited here.

### Inferences
- **A can go private:** choose one private monorepo for A, B and new apps. Use tag prefixes per app and project references, and drop the package feed. Merge with `git filter-repo`.
- **Cross-app screens become the main use:** the split may be wrong. Consider merging the closely related apps into one deployable with modules, and keep B apart.
- **The platform changes weekly and every app must follow:** that is the distributed monolith. Shrink the shared packages, or move to the monorepo.

**Suggested order**
1. Platform repo with `ServiceDefaults`, `Auth` and `Web`, used by A, then B.
2. Manifest and cards in A and B, and the home app.
3. People ownership moved to the home app.
4. Template, then the gardening app built from it as the real test.
5. Notification centre and events only when a feature needs them.

### Gaps
- Whether A must remain public is the owner's decision and was not in the background file.
