# One product, one domain: paths versus sibling subdomains (state at 27 December 2026)

Source labels: **[probe]** = I ran a 30-line ASP.NET Core 11.0.100 app on loopback and looked at the headers. It is a local observation, not documentation. No test suites were run: tiers not run, no Meridian verdict.
Browser data is from MDN browser-compat-data 8.1.14 (17 Dec 2026). Current then: Safari/iOS 27.3 (14 Dec 2026), Firefox 162 (8 Dec 2026).

## Overall: which addressing scheme?

### Takeaway
Use a hybrid (my judgement, built on the findings below). Put the ordinary household apps on **one host with paths**, because that is the only way one installed iPhone or Android app can move between them without browser chrome. Keep **finance on its own sibling subdomain** with its own cookie, because paths are not a security boundary. Make every app path-base-capable, so the same image runs at `/` on its own host or at `/kitchen` on the shared one. If a single icon covering everything is not important, all-subdomains is simpler, safer and needs no URL rewrite.

### Cited Findings
| Concern | One host, paths | Sibling subdomains |
|---|---|---|
| One installed app, iOS and Android | Yes, with one root manifest, `scope: "/"` | No. `scope_extensions` is desktop Chromium only |
| Isolation of sensitive app | None in the browser | Separate origin; still same-site |
| Cross-document View Transitions | Work | Do not work (same-origin only) |
| Prerender | Default | Needs `Supports-Loading-Mode: credentialed-prerender` from the target |
| hx-boost between apps | Possible (not advised) | Not applied by htmx |
| URL rewrite in existing apps | Large (root-relative links) | None |
| Push permission, storage, workers | Permission and storage shared; one worker per path | Separate |

- web.dev's general advice favours separate origins: "each conceptually distinct app live on its own origin"; if that is impossible, non-overlapping paths; nested paths are "discouraged" — [web.dev, multiple PWAs on one domain](https://web.dev/articles/building-multiple-pwas-on-the-same-domain)
- The other rows are sourced in the sections below.

### Inferences
- web.dev's advice assumes *independent* apps. The owner wants the opposite, one product, so it argues against several nested installable apps, not against one root app.
- The deciding question for the owner: "Must one phone icon cover everything except finance?" Yes means hybrid. No means subdomains.
- Suggested order: (1) shared package plus subdomains as they are now; (2) make each app path-base-capable; (3) add the shared host and move the ordinary apps under it. Step 2 also delivers "deploy it independently where needed".
- The older baby-tracking app (interactive Server + WebAssembly) also holds health data. Keep it on its own subdomain until it is reworked. CSP is sent per response, so an app needing a looser script policy lowers the bar for the whole shared origin.
- Changing an app's origin loses its installed icon, push subscriptions, granted permissions, cached pages and unsent offline changes, because all are origin-bound. Do it once, flush queues first, and leave a redirect.

### Gaps
- No source compares the two layouts for a small self-hosted .NET suite. The recommendation is synthesis.

## 1. ASP.NET Core and Blazor static SSR under a path base

### Takeaway
The server side is well supported and .NET 11 improves it (`<BasePath />`). The real work is the hundreds of root-relative addresses in markup, scripts, CSS, manifests and redirects: nothing rewrites those for you.

### Cited Findings
**Setting the path base**
- `UsePathBase` must come first, and `UseRouting` must be called after it with `WebApplication`, otherwise routes match before the path is rewritten — [Microsoft Learn, app base path (updated 2 Dec 2026)](https://learn.microsoft.com/en-us/aspnet/core/blazor/host-and-deploy/app-base-path?view=aspnetcore-11.0)
- .NET 11 adds `<BasePath />`, which renders `<base href>` from the current request's path base — [same page](https://learn.microsoft.com/en-us/aspnet/core/blazor/host-and-deploy/app-base-path?view=aspnetcore-11.0)
- Microsoft validated one deployment answering on several prefixes with `BasePath`, covering static SSR, Interactive Server and WebAssembly, containers, and a proxy in front (closed, 11.0-rc2) — [aspnetcore #68811](https://github.com/dotnet/aspnetcore/issues/68811)
- If the proxy passes the prefix through, use `UsePathBase("/foo")`. If it trims it, `Request.PathBase` must be set — [Microsoft Learn, proxies (updated 21 Dec 2026)](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/proxy-load-balancer?view=aspnetcore-11.0)
- The forwarded headers middleware sets `PathBase` from `X-Forwarded-Prefix`. Defaults: nothing processed (`ForwardedHeaders.None`), one proxy, only loopback trusted — [same page](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/proxy-load-balancer?view=aspnetcore-11.0)
- `ForwardedHeaders.All` includes `XForwardedPrefix` — [aspnetcore source](https://github.com/dotnet/aspnetcore/blob/main/src/Middleware/HttpOverrides/src/ForwardedHeaders.cs)

**Proxy**
- Traefik `StripPrefix` removes the prefix and stores it in `X-Forwarded-Prefix` — [Traefik v3.7 StripPrefix](https://doc.traefik.io/traefik/v3.7/reference/routing-configuration/http/middlewares/stripprefix/)
- From v3.7.3 it returns 400 when the stripped path is not in normalised form (contains `.` or `..`) — [Traefik v3 migration notes](https://doc.traefik.io/traefik/v3.7/migrate/v3/) (read as a search extract)
- YARP by default sends the request's original PathBase, if any, as `X-Forwarded-Prefix`, plus For, Proto and Host; it does **not** pass the original Host header by default — [YARP transforms (updated 3 Dec 2026)](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/servers/yarp/transforms?view=aspnetcore-11.0)

**Links**
- Microsoft: do not start links with `/`. `<a href="/account">` is wrong; `account` or `./account` is right. The same goes for `NavigateTo` and `HttpClient` — [app base path](https://learn.microsoft.com/en-us/aspnet/core/blazor/host-and-deploy/app-base-path?view=aspnetcore-11.0)
- `<base>` breaks fragment-only links: `href="#x"` resolves against the base, not the current page — [MDN base](https://developer.mozilla.org/en-US/docs/Web/HTML/Reference/Elements/base)
- [probe] Under `/kitchen`: `Results.LocalRedirect("~/plan")` and `Results.Redirect("~/plan")` give `/kitchen/plan`. `Results.LocalRedirect("/plan")` gives `/plan` (escapes the app). `HttpResponse.Redirect("~/plan")` sends a literal `~/plan` (broken). Same results with `UsePathBase` and with `X-Forwarded-Prefix`.
- [probe] `UsePathBase` still answers without the prefix, so one build works at both addresses.

**Sign-in, hubs, gRPC**
- The OIDC redirect URI is built as scheme + host + original PathBase + callback path, so it becomes `https://home.example/kitchen/signin-oidc` — [AuthenticationHandler source](https://github.com/dotnet/aspnetcore/blob/main/src/Security/Authentication/Core/src/AuthenticationHandler.cs)
- Auth cookies default to `Path` = PathBase — [cookie sharing](https://learn.microsoft.com/en-us/aspnet/core/security/cookie-sharing?view=aspnetcore-11.0). Antiforgery cookies do the same — [source](https://github.com/dotnet/aspnetcore/blob/main/src/Antiforgery/src/Internal/DefaultAntiforgeryTokenStore.cs)
- [probe] The cookie sign-in challenge went to `/kitchen/Account/Login?ReturnUrl=%2Fkitchen%2Fsec`, and a SignalR hub negotiated (200) under `/kitchen`.
- Native gRPC under a sub-path is awkward: many third-party tools do not support it, and .NET clients need a custom `SubdirectoryHandler` — [gRPC troubleshooting](https://learn.microsoft.com/en-us/aspnet/core/grpc/troubleshoot)

**Known bugs and traps**
- Several `X-Forwarded-Prefix` values are not combined: `/first, /second` yields only `/first`. Open, backlog — [aspnetcore #60587](https://github.com/dotnet/aspnetcore/issues/60587). So strip the prefix at one proxy only.
- `BasePath` casing and wrong-host absolute URLs behind a proxy were both closed as proxy configuration: send `X-Forwarded-Prefix` and `X-Forwarded-Host` — [#69140](https://github.com/dotnet/aspnetcore/issues/69140), [#69142](https://github.com/dotnet/aspnetcore/issues/69142)
- "Add support for specifying the PathBase for all requests" has been open since 2017 (title and status read only) — [#5898](https://github.com/dotnet/aspnetcore/issues/5898)

### Inferences
- gRPC-JSON transcoding uses ordinary endpoint routing, so `/kitchen/v1/...` should match once PathBase is removed. OpenAPI documents, `Location` headers and the server's own loopback base address need checking. Not probed.
- Keep native gRPC and `/mcp` on the app's own host or internal address, and expose the REST routes and pages under the path. `/.well-known/...` metadata lives at the host root, so an MCP endpoint under a path needs deliberate routing.
- For htmx attributes, relative URLs resolve against `<base>` as links do. The safest pattern is one helper (`Url("plan")`) used for every address, plus a test that fails on a literal `"/` in `href`, `src`, `action`, `hx-*`, redirects and scripts.
- Traefik on another machine is not loopback, so `KnownProxies`/`KnownIPNetworks` must be set or the prefix is ignored. A fixed `UsePathBase` from configuration avoids trusting a header at all: prefer it, with Traefik passing the prefix through unstripped.

### Gaps
- No documentation found on `~/` in plain `.razor` `href`. Do not rely on it.
- `MapStaticAssets`, `@Assets` and import maps under a path base in static SSR: Microsoft's sub-path validation task is closed ([#68810](https://github.com/dotnet/aspnetcore/issues/68810)); I did not read its full results or probe this myself.

## 2. Installed apps, service workers and push

### Takeaway
On phones, one installed app equals one origin. A sibling subdomain always leaves the app's scope on iOS and Android. Within one origin, use a single root manifest and one narrowly scoped worker per app.

### Cited Findings
**Scope**
- `scope_extensions` lets an app include other origins; each must serve `/.well-known/web-app-origin-association`. Experimental — [MDN](https://developer.mozilla.org/en-US/docs/Web/Progressive_web_apps/Manifest/Reference/scope_extensions)
- Shipped in Chrome 138 on Windows, macOS, Linux and ChromeOS; "not supported on mobile platforms". WebKit and Gecko: no signal (May 2025) — [Intent to Ship](https://groups.google.com/a/chromium.org/g/blink-dev/c/KJ3gMgcvFgs)
- No support in Safari or iOS through 27.x, or in Firefox — [caniuse](https://caniuse.com/mdn-manifests_webapp_scope_extensions). **Conflict:** compat data lists Chrome Android 138 as supporting it; Chrome's own [documentation](https://developer.chrome.com/docs/capabilities/scope-extensions) and Intent say mobile is not. I trust Chrome.
- Scope is a plain string prefix. End it with `/`, or `/prefix` also matches `/prefix-of/` — [MDN scope](https://developer.mozilla.org/en-US/docs/Web/Progressive_web_apps/Manifest/Reference/scope)
- `id` must be same-origin with `start_url`, and different ids mean different apps — [W3C manifest](https://www.w3.org/TR/appmanifest/). Supported on iOS from 16.4 — [firt.dev iOS notes (updated 13 Oct 2026)](https://firt.dev/notes/pwa-ios/)

**Leaving scope**
- iOS: out-of-scope links open in an in-app browser over the app — [firt.dev iOS notes](https://firt.dev/notes/pwa-ios/). It may show "Done", shares storage with the app that opened it, and closes itself when a redirect returns to scope, which is why sign-in round trips work — [firt.dev on iOS 12.2](https://firt.dev/ios-12.2/) (2019; old evidence)
- iOS has no link capturing: "Only a push message can open an installed PWA" — [firt.dev iOS notes](https://firt.dev/notes/pwa-ios/). So a link from one installed app will not open another installed app.
- Android: out-of-scope pages, *even on the same origin*, show a URL bar in a Custom Tab — [Chromium engineer, Sept 2024](https://lists.w3.org/Archives/Public/public-webapps-github/2024Sep/0127.html)
- The same rule applies to paths: with `scope: "/kitchen/"`, going to `/garden/` is out of scope — [W3C manifest](https://www.w3.org/TR/appmanifest/)

**Several apps on one origin**
- Nested scopes (`/` and `/app/`) are discouraged: the outer app may capture the inner app's URLs, and inner notifications may be credited to the outer app. Storage, quota and permissions are shared — [web.dev](https://web.dev/articles/building-multiple-pwas-on-the-same-domain)

**Service workers and push**
- A worker at `/~bob/sw.js` can control `/~bob/` but not `/` or `/~alice/`, unless the server sends `Service-Worker-Allowed` — [Service Workers spec](https://w3c.github.io/ServiceWorker/)
- When several match, the longest prefix wins — [Chromium service worker FAQ](https://chromium.googlesource.com/chromium/src/+/main/docs/security/service-worker-security-faq.md)
- A push subscription belongs to one service worker registration, and re-subscribing with a different server key is an `InvalidStateError` — [Push API](https://w3c.github.io/push-api/)
- Permissions are per origin: a grant on one subdomain does not carry to another — [web.dev, multi-origin PWAs](https://web.dev/articles/multi-origin-pwas) (2019)
- iOS push works only for Home Screen apps, from 16.4, and the user manages it per web app — [WebKit](https://webkit.org/blog/13878/web-push-for-web-apps-on-ios-and-ipados/)
- Declarative Web Push (no worker needed) from iOS 18.4 — [firt.dev iOS notes](https://firt.dev/notes/pwa-ios/)

### Inferences
**On the shared host**
- One manifest at the root: `id: "/"`, `scope: "/"`, with `shortcuts` for each app. Individual apps must not link their own manifest there; they do when run on their own host.
- `/kitchen/sw.js` with scope `/kitchen/`, `/garden/sw.js` with `/garden/`, and a small root worker for the launcher and offline page. No app should ever send `Service-Worker-Allowed: /`.
- Cache Storage, IndexedDB and localStorage are shared, so prefix every name. A worker that deletes "all caches except mine" on activation would wipe its siblings.
- Each app can keep its own subscription and server keys on its own registration under one shared permission. To the user they all come from one app. A central notification service is optional, not required.

**On subdomains**
- One icon, one permission prompt and one set of subscriptions per app. Opening a sibling from an installed app shows it with browser controls, although it still works.

### Gaps
- Not device-tested: iOS 27 out-of-scope behaviour between subdomains, and several push subscriptions from different workers inside one Home Screen app. Try both on a real phone before committing. This is the biggest untested assumption.
- What Android does when the target belongs to another installed web app: no source found.

## 3. Security: one origin versus siblings

### Takeaway
Browsers enforce origins, not paths. On one host, a script injection in any app can act as the signed-in user in every app. Subdomains stop that, but they remain same-site, so `__Host-` cookies and CSRF checks still matter.

### Cited Findings
**One origin**
- The path restriction on workers "is not considered a hard security boundary, as only origins are. Sites are encouraged to use different origins to securely isolate segments of the site" — [Service Workers spec](https://w3c.github.io/ServiceWorker/)
- "Cookies do not always provide isolation by path" — [RFC 6265 section 8.5](https://httpwg.org/specs/rfc6265.html#weak-confidentiality)
- A malicious worker needs a script hosted on the origin, and can outlive the XSS fix by up to 24 hours — [Chromium FAQ](https://chromium.googlesource.com/chromium/src/+/main/docs/security/service-worker-security-faq.md)
- htmx keeps page snapshots in localStorage unless `hx-history="false"` is set, which its docs recommend for sensitive data — [htmx docs](https://htmx.org/docs/#history)

**Sibling subdomains**
- Cookies have no integrity between siblings: `foo.example.com` can set a cookie for `example.com` that is sent to `bar.example.com` — [RFC 6265 section 8.6](https://httpwg.org/specs/rfc6265.html#weak-integrity)
- This is exploited in practice, for example hijacking OAuth flows in GitPod, fixed with `__Host-` (CVE-2024-21583) — [Snyk](https://labs.snyk.io/resources/hijacking-oauth-flows-via-cookie-tossing/)
- `__Host-` requires `Secure`, no `Domain` and `Path=/`. Server parsers have been tricked into accepting forged ones; ASP.NET is named without detail — [PortSwigger, Sept 2025](https://portswigger.net/research/cookie-chaos-how-to-bypass-host-and-secure-cookie-prefixes)
- [probe] ASP.NET Core 11 dropped cookies whose names began with U+2000 or U+00A0 rather than trimming them to `__Host-`. With two cookies of one name, the last won. This is a narrow check, not a clearance.
- .NET 11 has automatic CSRF protection using `Sec-Fetch-Site`. It rejects `same-site` as well as `cross-site` form posts unless trusted, so a sibling subdomain cannot post forms — [Microsoft Learn, CSRF](https://learn.microsoft.com/en-us/aspnet/core/security/anti-request-forgery?view=aspnetcore-11.0)

### Inferences
- On one origin an injected script in a recipe page could fetch `/finance/v1/...` with the user's cookie and read the answer. HttpOnly and `Path` do not prevent it, since the browser attaches the cookie. A strict CSP on finance pages does not help either: the script runs in the other app's page.
- That is the case for finance on its own origin, even though one developer writes everything: an app that imports recipes from arbitrary websites is a larger XSS surface than a ledger.
- `__Host-` needs `Path=/`, which conflicts with ASP.NET Core's default of `Path` = PathBase. On the shared host, either use `__Host-` with a distinct name per app (every app receives all of them) or path-scoped cookies with a `__Secure-` name. On subdomains `__Host-` fits naturally: use it for finance.
- Never set `Domain=home.example` on any authentication cookie.

### Gaps
- Fetch Metadata CSRF covers form handling as documented. I did not check every JSON or htmx endpoint type.

## 4. Single sign-on

### Takeaway
Let each app do its own OIDC sign-in against Entra. The Entra session makes the second sign-in a quick redirect. Avoid a shared decryption key across trust levels, and do not make a front door the only check.

### Cited Findings
**Shared cookie**
- Needs the same key ring, application name, cookie name and authentication scheme, plus `Path=/` across base paths or a parent `Domain` across subdomains. The documented recipe does not work with a server-side `ITicketStore` — [Microsoft Learn (updated 4 Dec 2026)](https://learn.microsoft.com/en-us/aspnet/core/security/cookie-sharing?view=aspnetcore-11.0)
- Data Protection isolates apps by default, but "assumes that the apps aren't malicious"; mutually untrusted apps should have separate key repositories — [Data Protection configuration](https://learn.microsoft.com/en-us/aspnet/core/security/data-protection/configuration/overview)

**Each app signs in**
- `prompt=none` guarantees no interactive prompt and returns `interaction_required` if single sign-on is not possible; `login_required` can mean several accounts are signed in. `login_hint` pre-fills the user — [Entra auth code flow (updated 5 Dec 2026)](https://learn.microsoft.com/en-us/entra/identity-platform/v2-oauth2-auth-code-flow)
- Redirect URI rules: https (except localhost), case-sensitive path, at most 256 characters each, up to 256 URIs for work accounts or 100 if personal accounts are allowed. Wildcards are possible only for work-only apps and strongly discouraged — [Entra redirect URIs (updated 18 Dec 2026)](https://learn.microsoft.com/en-us/entra/identity-platform/reply-url)

**Front door**
- Traefik `ForwardAuth` calls a service, and on 2xx copies chosen headers to the app, replacing conflicting ones — [Traefik v3.7 ForwardAuth](https://doc.traefik.io/traefik/v3.7/reference/routing-configuration/http/middlewares/forwardauth/)
- The OIDC middleware carries the Traefik Hub badge on the same docs page, which suggests it is not in the open-source edition — [same](https://doc.traefik.io/traefik/v3.7/reference/routing-configuration/http/middlewares/forwardauth/)
- 2026 brought several identity-spoofing advisories in this pattern. CVE-2026-88011 is fixed in Traefik 3.7.12, but `aliasHeadersStrategy` must also be set to `delete` or `reject` — [advisory](https://advisories.gitlab.com/golang/github.com/traefik/traefik/v3/CVE-2026-88011/). Also authentik's forward-auth bypass, CVE-2026-25748 — [authentik](https://docs.goauthentik.io/security/cves/CVE-2026-25748/)

**iOS and tracking prevention**
- Subdomains of one registrable domain are first-party to each other. The 7-day limit covers script-written storage, and the first-party domain of a Home Screen app is exempt — [WebKit tracking prevention](https://webkit.org/tracking-prevention/)
- A WebKit engineer said there is no expiry cap on server-set first-party cookies — [WebKit bug 237350](https://bugs.webkit.org/show_bug.cgi?id=237350) (2022)
- Home Screen apps keep data separate from Safari — [WebKit tracking prevention](https://webkit.org/tracking-prevention/). Random session-cookie loss was reported on iOS 17 — [bug 272325](https://bugs.webkit.org/show_bug.cgi?id=272325) (current status not checked)

### Inferences
- **Recommended:** a shared sign-in *package*, not a shared cookie. Each app has its own OIDC handler, cookie and key ring. Use ordinary top-level redirects without `prompt=none`: with a live Entra session they normally pass straight through, and otherwise the user simply gets the sign-in page. Never use hidden iframes, because Entra is third-party there and Safari blocks its cookies.
- With no wildcard, adding an app means adding one redirect URI. Ordinary apps on the shared host may share one registration (`/kitchen/signin-oidc`, `/garden/signin-oidc`). Finance keeps its own registration, so tokens for one are not valid for the other.
- A shared cookie on the shared host is defensible among equally trusted apps, since they already share an origin. The gain is one skipped redirect. The cost is lockstep key, scheme and claim changes, and any holder of the key ring can mint a session for all. Do not include finance.
- A front door that passes tokens adds a component that every app depends on and conflicts with independent deployment. If added later, use it as an extra gate, with apps still validating their own tokens.
- Sign-out is per app. A "sign out everywhere" needs a page that visits each app's sign-out or Entra's front-channel logout.
- Each iPhone Home Screen icon has its own cookies, so subdomain apps installed separately each need a first sign-in. One root app needs one, plus one for finance.

### Gaps
- No measured timing for the Entra round trip, and no confirmation of how it looks in an installed iOS 27 app. Conditional Access or "keep me signed in" settings could make it interactive.

## 5. Shared navigation across separately deployed apps

### Takeaway
Ship the shell (header, tab bar, tokens, app list) as a versioned component package that each app renders itself. The closest published precedent, GOV.UK, ran the runtime-injection alternative for years and retired it in favour of exactly this. Move between apps with ordinary page loads, polished with View Transitions.

### Cited Findings
**What teams report**
- GOV.UK ran "Static", an app that supplied the shared header and footer, joined onto pages from other apps by a tool called Slimmer (2011). It retired it: header and footer became components in a shared package that apps call directly. The last app moved in early December 2025. Reported costs were combining CSS that had been compiled separately and checking nearly 200 page types — [Inside GOV.UK, 6 March 2026](https://insidegovuk.blog.gov.uk/2026/03/06/how-we-retired-a-web-application-to-make-gov-uk-simpler-to-run)
- The case for fragments: one owner deploys the header once. Edge-side includes suit menus and footers with long cache times, but an include blocks the response until it returns or times out, fragment headers such as `Set-Cookie` may be dropped, and local development is harder — [Microservice Websites](https://gustafnk.github.io/microservice-websites)
- The same guide warns that running two frameworks on one page is costly, and that assets should be hashed and shared JavaScript kept small — [Microservice Websites](https://gustafnk.github.io/microservice-websites)
- Share UI primitives, not business logic; do not build the shared library too early; global CSS conflicts and environment differences are the usual pain — [Micro Frontends, martinfowler.com](https://martinfowler.com/articles/micro-frontends.html)

**htmx between apps**
- `hx-boost` only applies to links on the same domain, and replaces the `<body>` contents over AJAX — [htmx hx-boost](https://htmx.org/attributes/hx-boost/)

**Browser features**
- Cross-document View Transitions: same origin only (not merely same-site), no cross-origin redirect in between, both pages opt in with CSS, and Chrome skips after 4 seconds. Chrome/Edge 126, Safari 18.2, Firefox 162 — [Chrome for Developers](https://developer.chrome.com/docs/web-platform/view-transitions/cross-document). Older trackers still show Firefox as partial.
- Speculation Rules: Chromium 109+; compat data lists Safari and iOS 27.3 (14 Dec 2026) and only partial Firefox preview support — [MDN compat data](https://github.com/mdn/browser-compat-data)
- Prerender is same-origin by default; cross-origin same-site needs the target's opt-in header. Prefetching URLs with side effects, such as sign-out, is unsafe. Inline rules need a CSP allowance — [MDN Speculation Rules](https://developer.mozilla.org/en-US/docs/Web/API/Speculation_Rules_API)

### Inferences
- **Shell package:** a private NuGet package (Razor class library) with header, tab bar, app switcher, tokens, htmx navigation and sign-in. A release means rebuilding each app, which is cheap for one developer with a few repositories, and version skew is only cosmetic for a day.
- **Keep the app list as data:** a small JSON document (name, address, icon, role) served by the shell and cached by each app with a built-in fallback. A new app then appears everywhere without redeploying the others, and a shell outage breaks nothing.
- **Do not boost between apps.** A boosted swap keeps the old page's scripts, listeners, CSP and htmx version while showing another app's markup. Boost inside an app and mark cross-app links `hx-boost="false"`.
- Avoid ESI/SSI: I found no such feature in the Traefik docs consulted, so it would need another proxy. Avoid client-side micro-frontend frameworks too: they solve composing several apps on *one page*, which is not needed here. A dashboard that shows bits of each app should call their APIs server-side.
- For finance on a subdomain, the same package gives the same look. The only visible differences are no View Transition and, in the installed phone app, the in-app browser bar.
- A public repository cannot depend on a private package without breaking outside builds, so the shell package should be public or vendored.

### Gaps
- Evidence on teams' experience is thin: one strong first-hand report (GOV.UK, hundreds of times larger), otherwise guides and opinion. No first-hand report found for .NET with htmx.
- The Safari 27.3 Speculation Rules entry is two weeks old and I found no WebKit release note to confirm it. Treat it as progressive enhancement.
