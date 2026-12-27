# Plugin and modular architecture in .NET (as of 27 December 2026; .NET 10/11)

Evidence labels: "docs" = Microsoft or project documentation; "source" = read in the project's main/dev branch on 27 Dec 2026 (may differ from the latest release); "maintainer" = GitHub comment by a repo member. No prototype was built and nothing was run: tiers not run, no Meridian verdict.

## 1. What does .NET / ASP.NET Core really support for loading modules at run time?

### Takeaway
Loading modules **at startup** is workable. Adding, replacing or unloading them **in a running ASP.NET Core process** is not a supported scenario: Microsoft's team says it was never designed for, documented or tested, and unload is still broken on .NET 11. So "in-process plugin" realistically means "drop in new files and restart the whole host".

### Cited Findings

**Overall support position**
- The umbrella issue "Support loading ASP.NET Core into non-default load contexts" (April 2020) is still open, in Backlog. A team member wrote that it is "not something we document and test" and that no full effort was made to ensure every part of ASP.NET Core works that way. Known gap: loading related application parts (views/pages). — [aspnetcore #21159](https://github.com/dotnet/aspnetcore/issues/21159)
- The runtime does not support loading frameworks into isolated load contexts, so ASP.NET Core itself lives in the default context, shared by all (runtime team, June 2020). — [#21159 comment](https://github.com/dotnet/aspnetcore/issues/21159#issuecomment-640480097)
- Asked for loading controllers on demand in a running app, a team member said this is "not a feature we have or plan to provide out of the box" and pointed to Orchard Core (May 2020). — [aspnetcore #21673](https://github.com/dotnet/aspnetcore/issues/21673#issuecomment-627280707)
- Plugins cannot introduce new frameworks into the process: the host must already reference every framework a plugin needs. — [Learn: Create an app with plugin support](https://learn.microsoft.com/dotnet/core/tutorials/creating-app-with-plugin-support)

**DI registration after start**
- The host makes the service collection read-only when it builds; later changes throw InvalidOperationException. — [HostApplicationBuilder source](https://github.com/dotnet/runtime/blob/main/src/libraries/Microsoft.Extensions.Hosting/src/HostApplicationBuilder.cs), [ServiceCollection source](https://github.com/dotnet/runtime/blob/main/src/libraries/Microsoft.Extensions.DependencyInjection.Abstractions/src/ServiceCollection.cs)
- Umbraco gave this as a reason for dropping run-time package install: DLLs added to bin are not picked up, don't trigger a restart, and their services can't be registered in the container after startup (June 2021). — [Umbraco blog](https://umbraco.com/blog/packages-in-umbraco-9-via-nuget/)
- `IHostingStartup` can add services from an external assembly, but at startup only. — [Learn: hosting startup assemblies](https://learn.microsoft.com/aspnet/core/fundamentals/host/platform-specific-configuration)

**Controllers, Razor Pages, views (ApplicationPartManager)**
- Application parts let an app discover controllers, view components, tag helpers and Razor Pages in other assemblies; the documented place to configure them is service configuration at startup. — [Learn: Application Parts](https://learn.microsoft.com/aspnet/core/mvc/advanced/app-parts)
- MVC has an `IActionDescriptorChangeProvider` hook that people use to add or remove controllers live, but unloading them afterwards fails (see Unloading). — [aspnetcore #21906](https://github.com/dotnet/aspnetcore/issues/21906)

**Blazor / Razor components**
- For static SSR, routable components in other assemblies must be declared with `AddAdditionalAssemblies` on `MapRazorComponents`. For interactive routing the `Router` also needs `AdditionalAssemblies`. — [Learn: Blazor routing](https://learn.microsoft.com/aspnet/core/blazor/fundamentals/routing)
- A request for an ApplicationPart-style way to add Blazor pages at run time (Aug 2024) was answered with "use `AddAdditionalAssemblies`"; the asker noted that needs a restart, and the issue was closed. — [aspnetcore #57530](https://github.com/dotnet/aspnetcore/issues/57530)
- The component endpoint source rebuilds its endpoints on a **Hot Reload** change token; I saw no public trigger for production use. — [RazorComponentEndpointDataSource source](https://github.com/dotnet/aspnetcore/blob/main/src/Components/Endpoints/src/Builder/RazorComponentEndpointDataSource.cs)
- Interactive Server: a root-component type cache kept serving the first loaded type after a new version was loaded, while static rendering refreshed correctly. The Sept 2025 fix clears the cache only through Hot Reload; the reporter says production plugin systems still have no supported way. — [aspnetcore #60573](https://github.com/dotnet/aspnetcore/issues/60573)
- In the same thread (Oct 2025, .NET 9) a user reports contexts holding interactive components never unload, even after clearing several caches by reflection. — [comment](https://github.com/dotnet/aspnetcore/issues/60573#issuecomment-3454993868)
- WebAssembly lazy loading is declared per assembly in the project file at build time and applies only to client-side apps. — [Learn: lazy load assemblies](https://learn.microsoft.com/aspnet/core/blazor/webassembly-lazy-load-assemblies)

**Static web assets and `_content` paths**
- Razor class library assets are served at `_content/{PACKAGE ID}/` and are copied into the host's published `wwwroot/_content/...` when the **host** is published. — [Learn: Razor class libraries](https://learn.microsoft.com/aspnet/core/razor-pages/ui-class)
- `MapStaticAssets` serves only files listed in a manifest generated at build/publish. Files from elsewhere (on disk, embedded, custom web root) need `UseStaticFiles`, and lose fingerprinting, precompression and caching metadata. A different manifest path can be supplied. — [Learn: static files](https://learn.microsoft.com/aspnet/core/fundamentals/static-files)

**EF Core migrations per module**
- Migrations can live in a separate assembly, but the app must reference that project if it applies them at run time. — [Learn: separate migrations project](https://learn.microsoft.com/ef/core/managing-schemas/migrations/projects)
- The migrations history table's schema and name can be set per context. — [Learn: history table](https://learn.microsoft.com/ef/core/managing-schemas/migrations/history-table)
- EF Core 9+ takes a database-wide lock when migrating, making startup migration acceptable for simple deployments; a separate step is still preferred where least-privilege credentials or coordinated rollout matter. — [Learn: applying migrations](https://learn.microsoft.com/ef/core/managing-schemas/migrations/applying)

**gRPC**
- A user who needed plugin-supplied gRPC services got it working by registering each type in DI and calling `MapGrpcService<T>` by reflection **during startup** (April 2022). The issue has no maintainer guidance. — [grpc-dotnet #1690](https://github.com/grpc/grpc-dotnet/issues/1690)

**Unloading**
- Unload is cooperative, not forced as with AppDomains: it completes only when no thread, stack slot, static or handle refers to the context. ReadyToRun code is ignored in collectible contexts. — [Learn: assembly unloadability](https://learn.microsoft.com/dotnet/standard/assembly/unloadability)
- ASP.NET Core architect on MVC caches not clearing: "This isn't something we've designed for so I would expect this to be the tip of the iceberg" (May 2020); still open. — [aspnetcore #21744](https://github.com/dotnet/aspnetcore/issues/21744#issuecomment-627702394)
- Reported on **.NET 11.0.0**, 15 Nov 2026: a controller assembly whose action takes its own DTO type can never be unloaded, even after disposing the whole WebApplication. No public API clears the cache. Open, untriaged by a human. — [aspnetcore #70612](https://github.com/dotnet/aspnetcore/issues/70612)

**Shared dependency versions**
- One load context holds exactly one version per assembly name; a request succeeds only if the loaded version is equal or higher. Separate contexts allow conflicting versions. — [Learn: Understanding AssemblyLoadContext](https://learn.microsoft.com/dotnet/core/dependency-loading/understanding-assemblyloadcontext)
- The same type loaded in two contexts is two different types ("Object of type 'IsolatedType' cannot be converted to type 'IsolatedType'"). Contract assemblies must therefore be shared from the host. — [same page](https://learn.microsoft.com/dotnet/core/dependency-loading/understanding-assemblyloadcontext)

### Inferences

| Concern | (a) Run-time plugins | (b) Build-time packages | (c) Separate processes |
|---|---|---|---|
| Services in DI | At startup only | Normal | Normal, own container |
| Endpoints | At startup; live MVC changes possible but leak | Normal | Normal |
| Static SSR pages | At startup via `AddAdditionalAssemblies` | Same, supported | Normal |
| Interactive Server | At startup; no supported live replacement | Works; one shared framework version | Own circuit and version |
| WebAssembly | Weakest fit: client files come from the build | Works; one client build | Own client build |
| Static assets | Outside the host's manifest: supply another or use `UseStaticFiles` | Fully supported | Normal |
| Migrations | Module's own context and history table; you write the runner | Same, simpler | One app, one database |
| gRPC services | Reflection at startup | Normal | Normal |
| Framework / EF / MudBlazor versions | Framework always shared; anything in a shared contract is shared | One version for all | Free per app |

- Generated gRPC code is ordinary compiled code, so it should load like any other; the pressure point is `Google.Protobuf`/`Grpc.*` types crossing the host-module boundary, which must come from one shared copy.
- `_content/{PACKAGE ID}/` and `/_framework` sit at the host root. Separate apps behind one domain need distinct path bases or the paths collide.
- A home server with 2-6 users tolerates a restart of a few seconds, so lack of hot swap is not by itself decisive. The unsupported edges and lost build tooling matter more.

### Gaps
- No Microsoft page lists "ASP.NET Core plugins" as supported or unsupported; the position comes from issue threads, several dating from 2020 but still open.
- I found no Microsoft guidance on static web assets from run-time-loaded assemblies, or on gRPC-JSON transcoding from plugins.

## 2. How do real .NET platforms do modules, and what went wrong or right?

### Takeaway
None of the six platforms with modules that I checked replaces a module in a running process. Orchard Core and Umbraco now compose at build time through NuGet; Oqtane, nopCommerce, Jellyfin and ABP plug-ins load files at startup and need a restart. Host-version compatibility is typically a declared version checked at load, and the recurring complaint is modules breaking on host upgrades.

### Cited Findings

| Platform (latest release seen) | How modules arrive | Update one alone? | Compatibility check |
|---|---|---|---|
| Orchard Core 3.0.1 (Jul 2026) | Project/NuGet reference | Rebuild and redeploy; *features* toggle live per tenant | NuGet at build |
| Umbraco (docs for 17) | NuGet | Rebuild and redeploy | NuGet at build |
| Oqtane 11.0.1 (Dec 2026) | NuGet package unpacked by host | Yes, but restarts the host | Minimum framework version |
| nopCommerce 5.00.2 (Dec 2026) | Plugin folder | Restart (inferred from startup loading) | Exact host version listed |
| Jellyfin 12.4 (Oct 2026) | Plugin folder, own load context | Yes, flagged "restart required" | Minimum `targetAbi` + type-load check |
| ABP 11.0.1 (Dec 2026) | NuGet, or plug-in folder | Plug-in folder: loaded at startup only | None found for plug-ins |

**Orchard Core**
- The official guide has the web app take a project reference to the module. — [Orchard Core guide](https://docs.orchardcore.net/en/latest/guides/create-modular-application-mvc/)
- Administrators can enable or disable features of already-installed modules; this reloads the tenant. — [Features module docs](https://github.com/OrchardCMS/OrchardCore/blob/main/src/docs/reference/modules/Features/README.md)
- When outsiders proposed run-time module loading (2018), a contributor objected that "we can't unload an assembly from runtime and update it", and recommended Docker for such scenarios. — [PR #2083 comment](https://github.com/OrchardCMS/OrchardCore/pull/2083#issuecomment-403885174)
- The founder listed open problems: precompiled views, deployment, multi-node installation. The hook was merged (Sept 2018), and `IModuleNamesProvider` is still in the source. — [PR #2083](https://github.com/OrchardCMS/OrchardCore/pull/2083#issuecomment-404638858)
- Orchard 1's dynamic *compilation* was proposed for removal in Dec 2016 by a member who had seen no benefit from it in years of use. — [Issue #451](https://github.com/OrchardCMS/OrchardCore/issues/451)

**Umbraco**
- Umbraco 9 (2021) dropped installing packages from the running admin UI and went NuGet-only. Reasons: the .NET Core limits above, brief 503s and file locks on restart, colliding dependencies, and packages missing from source control being lost at the next deployment. — [Umbraco blog, 7 June 2021](https://umbraco.com/blog/packages-in-umbraco-9-via-nuget/)

**Oqtane** (Blazor; the closest match to a run-time Blazor module host)
- Loads module assemblies into the **default** load context, so there is no version isolation between modules. — [source](https://github.com/oqtane/oqtane.framework/blob/dev/Oqtane.Server/Extensions/OqtaneServiceCollectionExtensions.cs)
- The installer accepts a package if the host version is at least the version the package declares, and overwrites a DLL only with an equal or higher file version. — [InstallationManager source](https://github.com/oqtane/oqtane.framework/blob/dev/Oqtane.Server/Infrastructure/InstallationManager.cs)
- Lead maintainer, Oct 2026: "the framework relies on app restarts to reload configuration dynamically (ie. modules/themes)". A shared distributed cache kept serving old module definitions after an update. — [#6491](https://github.com/oqtane/oqtane.framework/issues/6491#issuecomment-6473227371)
- Restart stops only the current instance, so scaled-out instances can run different module versions (Nov 2026). — [#6608](https://github.com/oqtane/oqtane.framework/issues/6608)
- A major third-party module, 2sxc, publishes a compatibility matrix with incompatible ranges across many Oqtane releases, e.g. "Breaking API changes" at 10.03.01, "Blazor interactive bugs" at 6.0, JSON changes with .NET 8. It warns that upgrading Oqtane first may stop 2sxc working until it too is upgraded. — [2sxc install docs](https://docs.2sxc.org/abyss/platforms/oqtane/install.html)

**nopCommerce**
- A plugin's `SupportedVersions` must contain the exact current host version, or it is listed as incompatible. — [PluginsInfo source](https://github.com/nopSolutions/nopCommerce/blob/develop/src/Libraries/Nop.Services/Plugins/PluginsInfo.cs)
- It loads plugins with `Assembly.LoadFrom` as application parts and marks a plugin incompatible if its dependency versions collide with ones already loaded. — [source](https://github.com/nopSolutions/nopCommerce/blob/develop/src/Presentation/Nop.Web.Framework/Infrastructure/Extensions/ApplicationPartManagerExtensions.cs)
- Shadow copying was abandoned in 4.60 because it caused other difficulties; a plugin depending on another plugin failed to load after restart in 4.5. — [#6560](https://github.com/nopSolutions/nopCommerce/issues/6560#issuecomment-1409896042)

**Jellyfin**
- Each plugin gets its own collectible load context. A type-load failure (its log text: "a plugin references an incompatible version of one of the shared libraries") disables the plugin as NotSupported, rather than stopping the server. — [PluginManager source](https://github.com/jellyfin/jellyfin/blob/master/Emby.Server.Implementations/Plugins/PluginManager.cs)
- `targetAbi` is a minimum, not a maximum, so a plugin built for 10.8 was offered to and installed on 10.9, then showed NotSupported after reboot. Called intentional but worth improving (April 2024). — [#11331](https://github.com/jellyfin/jellyfin/issues/11331)
- The plugin template tells authors to match the package version to the installed server version or the plugin shows as NotSupported. — [plugin template](https://github.com/jellyfin/jellyfin-plugin-template)

**ABP**
- Plug-in modules are loaded "during application startup". Plug-ins with views must add themselves to the PartManager, and those with tables must arrange their own migration. "What ABP does is just loading modules on the application startup." — [ABP plug-in docs](https://abp.io/docs/latest/framework/architecture/modularity/plugin-modules)
- Users hit missing plug-in dependencies from the start, and the lead developer agreed (July 2019). — [#1288](https://github.com/abpframework/abp/issues/1288)

**Bitwarden** (not a plugin host)
- A code search found no `AssemblyLoadContext` in the server repo; it ships separate services (Api, Identity, Admin, Icons, Events...). — [bitwarden/server](https://github.com/bitwarden/server/tree/main/src)
- Its ADR says that because every service depends on one shared `Core`, any change there "technically constitutes a change to every service", which undermines independent deployment. The decision: feature-scoped libraries holding settings, services and endpoints in one project, which can later graduate to their own service. — [Break up Core ADR](https://contributing.bitwarden.com/architecture/adr/break-up-core)

### Inferences
- Plugin systems earn their cost when **third parties** ship modules to hosts they don't control. One developer owning both sides gets the restart, version matrix and lost tooling without that benefit.
- Bitwarden's lesson applies directly to (c): shared code should be small, versioned packages, or independent updating is only nominal.
- Exact version (nopCommerce) is safe but forces every plugin to re-release; minimum version (Jellyfin, Oqtane) lets broken combinations through.

### Gaps
- Complaints come from issue trackers, which over-represent failures. I found no survey or systematic comparison.
- Orchard statements are from 2016-2018; I found no newer maintainer statement reversing them.
- Whether nopCommerce or ABP can pick up a plugin without restart was not explicitly stated; startup-only loading is what source and docs show.

## 3. Can the same module run inside a host and as its own app? Who does it and at what cost?

### Takeaway
Yes. ABP documents it fully and Bitwarden's ADR adopts the pattern: the module is a library, and thin hosts compose it. The cost is a strict contract between UI and logic, plus extra projects and configuration. It must be a build-time choice, not a plugin trick.

### Cited Findings
- ABP documents five ways to use one module: whole in a monolith; as an API-only microservice; UI only, calling the module remotely; client only; or as a forwarding proxy. The choice is which packages the host references. — [ABP module architecture](https://abp.io/docs/latest/framework/architecture/best-practices/module-architecture)
- The price is layering: Domain.Shared, Domain, Application.Contracts, Application, EF Core, HttpApi, HttpApi.Client and Web packages. — [same page](https://abp.io/docs/latest/framework/architecture/best-practices/module-architecture)
- ABP itself advises that unless you need tiered deployment, use the default structure, "simpler to develop, deploy and maintain". — [ABP solution structure](https://abp.io/docs/latest/solution-templates/layered-web-application/solution-structure)
- Its modular monolith template keeps "one module solution per business capability" with the main application as "the single deployable host". — [ABP modular monolith](https://abp.io/docs/latest/solution-templates/modular-monolith)
- A 2024 practitioner write-up runs one codebase and **one image** in several roles, chosen by an environment variable: everything in one process in development, separate containers in production. — [Chen, 14 Jan 2024](https://chrlschn.dev/blog/2024/01/a-practical-guide-to-modular-monoliths/)
- Running under a sub-path: call `UsePathBase` first, call `UseRouting` after it, set the base href, and do **not** start links with a slash. — [Learn: Blazor app base path](https://learn.microsoft.com/aspnet/core/blazor/host-and-deploy/app-base-path)
- Separate ASP.NET Core apps can share a sign-in cookie if they share Data Protection keys, application name, cookie name and scheme. The cookie path defaults to the app's path base and must be overridden to span apps. — [Learn: share cookies](https://learn.microsoft.com/aspnet/core/security/cookie-sharing)

### Inferences
- The kitchen and finance apps' pages already call their own API over HTTP. That is ABP's "UI separate from logic" seam, so either could move between hosts with little change to logic.
- The main cost for them is the hundreds of root-relative addresses, under any one-domain option: two apps cannot both own `/v1`, `/mcp`, `/sw.js` or `/plan`. A path base is needed for (c) by path; a route prefix per module for (b).
- Subdomains avoid the path work, but give separate origins, service workers and installs, not one domain.
- The role-by-environment-variable pattern gives "one runtime image" with separate containers, but then updating one module still means a new shared image.
- Aspire orchestrates projects locally; I found nothing in it that makes a module dual-hosted.

### Gaps
- No measured cost (time, defects) of keeping both hosting modes was found.
- No report found of someone running the same Blazor module both ways in production.

## 4. Does an in-process plugin protect one module's data or crashes from another?

### Takeaway
No. A load context separates assembly versions, not trust or failure. Only separate processes, with separate database logins, give a real boundary.

### Cited Findings
- Microsoft: "Untrusted code cannot be safely loaded into a trusted .NET process." For a security **or reliability** boundary, use what the OS or virtualisation provides. — [Learn: plugin tutorial](https://learn.microsoft.com/dotnet/core/tutorials/creating-app-with-plugin-support)
- Most unhandled exceptions on threads terminate the whole application. — [Learn: exceptions in managed threads](https://learn.microsoft.com/dotnet/standard/threading/exceptions-in-managed-threads)
- Since .NET 6 an unhandled exception in a `BackgroundService` stops the host by default (configurable to ignore). — [Learn: breaking change](https://learn.microsoft.com/dotnet/core/compatibility/core-libraries/6.0/hosting-exception-handling)
- Jellyfin catches plugin *load* failures and disables the plugin; that is error handling, not isolation. — [PluginManager source](https://github.com/jellyfin/jellyfin/blob/master/Emby.Server.Implementations/Plugins/PluginManager.cs)

### Inferences
- In one process, a flaw in any module can reach every connection string, token and Data Protection key in memory. For a highly sensitive finance app beside a public-repo kitchen app, this is the strongest argument against (a) and against (b) for that app.
- Exceptions inside a normal web request are usually contained by ASP.NET Core. Memory leaks, thread starvation, stack overflow and background failures are not; they take down every module.
- Even with (c), sharing one cookie and key ring lets any app that holds the keys forge a session for the others. Separate database roles are also needed for data isolation.

### Gaps
- No incident reports quantifying cross-plugin failures were collected.

## 5. Comparison and what it points to (inference from the above)

### Takeaway
For one developer who owns every module, (c) best meets "update independently, deploy separately where needed"; (b) is the simplest single app but updates everything together; (a) has the most risk and the least benefit.

### Cited Findings
- Sources for each row are in sections 1-4 above.

### Inferences

| Need | (a) Run-time plugins | (b) Build-time monolith | (c) Processes behind one front door |
|---|---|---|---|
| Update one alone | Yes, with whole-host restart | No: rebuild and redeploy all | **Yes** |
| Others stay up | No | No | **Yes** |
| Same domain, easy movement | Yes | **Yes, seamless** | Yes, with path bases and shared menu |
| Run standalone | Only if also built that way | Yes, with a thin second host | **Already so** |
| Version freedom | Partial, fragile | None | **Full** |
| Data and crash isolation | None | None | **Real** |
| Mixed UI (static SSR and interactive with MudBlazor) | Risky | Possible, one shell must suit both | **Natural** |
| Tooling support | Poor | **Best** | Good |
| Main cost | Unsupported edges, version matrix | Big merge; lockstep upgrades | Shared packages, single sign-in, routing, memory per process |

- A reasonable blend is (c) now, with shared concerns (sign-in, people, design tokens, navigation, notifications) in small versioned packages, and each module kept as a library plus thin host. Small future modules (gardening, manuals) could then share one host by (b) without closing off a later split.
- What would change this: third parties writing modules, or a memory limit that rules out several processes.

### Gaps
- Memory use of several .NET containers against one on the actual server was not measured.
- Front-door routing, service-worker scope and single sign-in details were only touched on here; they need their own evidence.
