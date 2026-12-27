# Prior art: platforms that host many household apps, modular ERPs, and household systems

Researched 27 December 2026. Versions and star counts were read from the GitHub API or vendor docs on that day. No code was built or run: tiers not run, no Meridian verdict.

Reading note: upvote counts come from self-hosting enthusiasts on GitHub. They show what is wanted inside each project, not what households in general want. No surveys of household needs were found.

## 1. Household app platforms: what do they do about manifest, front door, sign-in, updates, backups and shared data?

### Takeaway
Home Assistant is the closest model: one front door, separately versioned containers behind it, a declarative manifest, identity passed in by the proxy, and a small core API that apps call. Nextcloud moved the same way, adding out-of-process apps for isolation, language choice and heavy workloads. Almost none of these platforms solve shared data between apps; Sandstorm designed the most careful answer, and its business failed.

### Cited Findings

**Home Assistant (Core 2026.12.3, 19 Dec 2026; Supervisor 2026.12.4, 15 Dec 2026)** — [core releases](https://github.com/home-assistant/core/releases), [supervisor releases](https://github.com/home-assistant/supervisor/releases)
- Two different extension kinds. Apps are standalone applications running alongside; integrations connect Home Assistant to devices and services. "Add-ons" were renamed "apps" in 2026.2 (4 Feb 2026) because newcomers confused the two words — [2026.2 release](https://www.home-assistant.io/blog/2026/02/04/release-20262/)
- In the same release the Apps panel, previously "served by a separate process (the Supervisor)", was "fully integrated into the Home Assistant frontend" — [2026.2 release](https://www.home-assistant.io/blog/2026/02/04/release-20262/)
- Ingress (introduced April 2019) shows an app's own web UI through the Home Assistant UI, with Home Assistant handling authentication and the secure connection — [2019 announcement](https://www.home-assistant.io/blog/2019/04/15/hassio-ingress/)
- Ingress rules: `ingress: true`; default port 8099; the app must accept connections only from the gateway address `172.30.32.2`; supports HTTP/1.x, streaming and WebSockets; the base path arrives in the `X-Ingress-Path` request header — [presentation docs](https://developers.home-assistant.io/docs/apps/presentation#ingress)
- Identity arrives as headers added by the Supervisor: `X-Remote-User-Id`, `X-Remote-User-Name`, `X-Remote-User-Display-Name` — [security docs](https://developers.home-assistant.io/docs/apps/security)
- The manifest (`config.yaml`) covers image and version, `ingress`, `panel_icon`, `panel_title`, `panel_admin` (menu entry admin-only by default), `services` marked `provide` / `want` / `need`, `homeassistant_api`, `watchdog` health URL, `backup: hot|cold`, `backup_pre`, `backup_post`, `backup_exclude` — [configuration docs](https://developers.home-assistant.io/docs/apps/configuration)
- `breaking_versions` lists versions that always need a manual update, even when auto-update is on — [configuration docs](https://developers.home-assistant.io/docs/apps/configuration)
- Apps call the core through an internal proxy (`http://supervisor/core/api/`) with an injected `SUPERVISOR_TOKEN`; provider/consumer discovery exists for only two shared services, `mqtt` and `mysql` — [communication docs](https://developers.home-assistant.io/docs/apps/communication)
- Each app gets a visible 1-6 security rating; using ingress adds 2 points, `full_access` or `docker_api` forces it to 1 — [presentation docs](https://developers.home-assistant.io/docs/apps/presentation#security)
- Backup lesson: 2025.1 removed the "back up before updating" toggle as redundant with scheduled backups. 2025.2 restored it after "a lot of feedback" from people who relied on it to roll back. For an app, it backs up only that app and its data, keeps one copy, and is off by default — [2025.2 release](https://www.home-assistant.io/blog/2025/02/05/release-20252/)
- Sub-path pain: apps that emit absolute URLs break under Ingress (404 on assets), and developers resort to proxy rewriting — [absolute paths thread](https://community.home-assistant.io/t/how-to-handle-absolute-paths-with-ha-ingress/370572), [static assets thread](https://community.home-assistant.io/t/trouble-with-static-assets-in-custom-addon-with-ingress/712298), [X-Ingress-Path thread](https://community.home-assistant.io/t/how-to-use-x-ingress-path-in-an-add-on/276905)

**Nextcloud (server 35.0.4, 10 Dec 2026)** — [releases](https://github.com/nextcloud/server/releases)
- Why out of process, in the project's own words: (1) stable for admins, integrating "through defined interfaces instead of tightly coupling to server internals"; (2) more isolated; (3) suitable for heavy workloads, including separate GPU hosts; (4) language-friendly — [AppAPI README](https://github.com/nextcloud/app_api#readme)
- Previously Nextcloud "only supported applications written in the PHP programming language"; most of its AI apps are ExApps; AppAPI is installed by default since 30.0.1 — [admin manual](https://docs.nextcloud.com/server/latest/admin_manual/exapps_management/AppAPIAndExternalApps.html)
- ExApps still register with the host: for example, a top-menu entry whose requests AppAPI proxies to the ExApp — [top menu API](https://docs.nextcloud.com/server/latest/developer_manual/exapp_development/tech_details/api/topmenu.html)
- Calls from an ExApp carry `EX-APP-ID`, `EX-APP-VERSION`, `AA-VERSION` and `AUTHORIZATION-APP-API` (base64 `userid:secret`). Once validated, the server lets those requests bypass CORS protection, two-factor and rate limits — [authentication docs](https://docs.nextcloud.com/server/latest/developer_manual/exapp_development/tech_details/Authentication.html)
- The first plumbing did not last. Proxying through PHP gave way to HaRP, which routes directly to ExApps, improves performance and enables WebSockets — [AppAPI README](https://github.com/nextcloud/app_api#readme)
- Docker Socket Proxy was deprecated in 34 and is no longer supported; ExApps on old daemons stay reachable but can no longer be installed or updated, and must be moved by hand — [changelog](https://github.com/nextcloud/app_api/blob/main/CHANGELOG.md), [admin manual](https://docs.nextcloud.com/server/latest/admin_manual/exapps_management/AppAPIAndExternalApps.html)
- The unreleased changelog is full of proxy hardening: per-route HTTP method checks, refusal of control characters in paths, blocking internal `/heartbeat`, `/init` and `/enabled`, rate limits on failed keys, audit entries — [changelog](https://github.com/nextcloud/app_api/blob/main/CHANGELOG.md)

**Cloudron (commercial; docs current Dec 2026)**
- An app has its own domain; the manifest declares needs as "addons" (`postgresql`, `oidc`, `ldap`, `proxyauth`, `scheduler`, `scim`, `localstorage` and others), injected as environment variables — [manifest](https://docs.cloudron.io/packaging/manifest), [addons](https://docs.cloudron.io/packaging/addons)
- The `oidc` addon hands the app issuer and endpoints; the `proxyAuth` addon puts a login wall in front, with path exclusions, and can let bearer-token requests through to the app — [addons](https://docs.cloudron.io/packaging/addons)
- The manifest has `minBoxVersion` (install fails on an older platform), and paired `backupCommand` / `restoreCommand` for logical dumps — [manifest](https://docs.cloudron.io/packaging/manifest)

**YunoHost (12.1.46, 17 Dec 2026)** — [releases](https://github.com/YunoHost/yunohost/releases)
- An app is installed at a domain plus a path, but some apps need a whole domain and do not support the sub-path scheme — [manifest docs](https://doc.yunohost.org/en/dev/packaging/manifest)
- The manifest separates `ldap` (uses the shared account database) from `sso` (automatically signed in); permissions map URL paths to groups, and each can be shown or hidden as a portal tile — [manifest docs](https://doc.yunohost.org/en/dev/packaging/manifest), [SSO docs](https://doc.yunohost.org/en/dev/packaging/advanced/sso_ldap_integration)
- The proxy injects an `Ynh-User` header and protects it against client spoofing. API and DAV clients need an exception. Signing out of the portal does not sign people out of every app, "not trivial to fix", because apps keep their own cookies — [SSO docs](https://doc.yunohost.org/en/dev/packaging/advanced/sso_ldap_integration)

**Umbrel (2.1.1, 18 Dec 2026)** — [releases](https://github.com/getumbrel/umbrel/releases)
- An app is a folder: `umbrel-app.yml` (id, version, release notes, `dependencies`, port), an ordinary `docker-compose.yml` with images pinned by digest, optional hooks, and a data directory that is backed up. An `app_proxy` service puts it behind the owner's login — [packaging README](https://github.com/getumbrel/umbrel-apps#readme), [example manifest](https://github.com/getumbrel/umbrel-apps/blob/master/nextcloud/umbrel-app.yml)
- Umbrel is weak on multiple users: a community thread says one dashboard account only (undated here, may be outdated) — [forum](https://community.umbrel.com/t/does-umbrelos-support-multiple-users/16606)

**CasaOS**: last release v0.4.15 on 19 Dec 2024, two years ago; last push 17 Nov 2026 — [repo](https://github.com/IceWhaleTech/CasaOS). No single sign-on or data-sharing documentation was found.

**Sandstorm (first business 2014-2017; now community-run)**
- Apps start isolated and reach others only through the "powerbox". An app asks for a *type* of thing ("a calendar"), and the user picks which one. Choosing is the permission — [powerbox docs](https://docs.sandstorm.io/en/latest/developing/powerbox/)
- It required apps to be adapted to its platform, and refused to run ordinary Docker apps. Reasons given include unified login, one sharing model, one-click updates with image separate from data — [Aug 2014 post](https://sandstorm.io/news/2014-08-19-why-not-run-docker-apps)
- February 2017: out of money; "almost no one" had bought the business version. Two stated causes: alpha-quality product from an ambitious new container model, and underestimated enterprise sales — [Feb 2017 post](https://sandstorm.io/news/2017-02-06-sandstorm-returning-to-community-roots)
- January 2024: the founder handed over. Maintenance had become "increasingly a chore"; MongoDB stuck at 2.6 blocked Meteor and Node updates — [Jan 2024 post](https://sandstorm.io/news/2024-01-14-move-to-sandstorm-org)

### Inferences
- **Copy**: a small manifest per app (id, version, image digest, navigation entries, required roles, health URL, public paths, minimum platform version, backup hooks, breaking versions, links offered and consumed).
- **Copy**: Home Assistant's `want` / `need` distinction. An app that merely *wants* another must work without it.
- **Copy**: per-app backup just before that app's update. With one database per app this is a `pg_dump` of one database, and rolls back one app only.
- **Avoid**: making a container-managing control plane (Supervisor, HaRP). Nextcloud shows how much hardening and migration that costs. With one developer and Docker Compose, a manifest file read by the shell is enough.
- **Avoid**: trusting identity headers from the proxy as the only check. They are safe only if the app refuses every other caller. Apps that already validate OIDC tokens should keep doing so, which also preserves standalone deployment.
- **Avoid**: bypassing two-factor or rate limits for app-to-app calls, as Nextcloud does.
- **Base path is the main cost of one domain.** Every sub-path platform shows this. Ingress-style random prefixes are worse than fixed ones. For first-party apps, a fixed prefix per app, set by configuration and generated through one URL helper, avoids proxy rewriting. Empty prefix means standalone.
- Sign-out needs designing at the start: one session across apps, or explicit sign-out of each.

### Gaps
- No Nextcloud design document giving the original (2023) decision was found; the four reasons are from the current README.
- Whether Home Assistant's front end embeds Ingress in an iframe was not confirmed from a source read here.
- CasaOS single sign-on and Umbrel's cross-app permission details are thinly documented.
- No evidence was found of any of these platforms offering common household records (people, rooms, things) to hosted apps. This is absence of evidence from the packaging docs read, not proof.

## 2. Odoo and ERPNext/Frappe: how do modules share master data, depend on each other and upgrade, and what does this offer a household?

### Takeaway
ERP modules share by living in one database and extending the same records. That gives excellent links and painful upgrades. The best ideas to take are Odoo's "link modules" and Frappe's decision to leave shared records in the core when splitting. The thing to avoid is several modules adding fields to one shared table.

### Cited Findings

**Odoo**
- Modules declare `depends`, installed and loaded first. The `base` module is always present — [manifest docs, 19.0](https://www.odoo.com/documentation/19.0/developer/reference/backend/module.html)
- `auto_install` is "generally used for 'link modules' implementing synergetic integration between two otherwise independent modules". Example: `sale_crm` appears only when both `sale` and `crm` are installed, "without either ... being aware of one another" — [manifest docs, 19.0](https://www.odoo.com/documentation/19.0/developer/reference/backend/module.html)
- The shared contact record `res.partner` is defined in `base`, and other modules extend it (community answer) — [forum](https://www.odoo.com/forum/help-1/inherit-and-add-fields-odoo16-221961)
- Extension order matters: a v17 user's upgrade failed when one module used a field another had added to `res.partner`; the advice was to upgrade in order and declare the dependency (single forum case) — [forum](https://www.odoo.com/forum/help-1/v17-module-upgrade-fails-due-to-many2one-related-field-289123)
- Each major version is supported for three years. A database with custom modules cannot be upgraded until those modules exist for the target version — [upgrade docs, 19.0](https://www.odoo.com/documentation/19.0/administration/upgrade.html)
- The advice is a complete code freeze during upgrade, upgrade scripts for renamed models and fields to avoid data loss, and removing overlap between custom and standard code — [custom upgrade guide](https://www.odoo.com/documentation/19.0/developer/howtos/upgrade_custom_db.html)

**ERPNext / Frappe (ERPNext v16.64.1 and v15.129.5, both 24 Dec 2026: two major lines maintained side by side)** — [releases](https://github.com/frappe/erpnext/releases)
- HR and Payroll left ERPNext for a separate app in v14 (pull request June 2022, announced 20 July 2022). Reasons: not every ERP user wants them, less "junk", the modules were "perpetually overshadowed" with no "independent identity", easier maintenance — [announcement](https://discuss.frappe.io/t/separation-of-hr-payroll-modules-into-an-app/92270)
- Shared records (Employee, Department, Branch, Designation, Holiday List) moved to the core's Setup module. HR-only fields were removed from core and re-added by the HR app as custom fields. The new app still needs ERPNext — [announcement](https://discuss.frappe.io/t/separation-of-hr-payroll-modules-into-an-app/92270)
- Side effects reported: Education fees broke in the v14 beta when references were removed; one developer argued many uses of Employee should have been User — [same thread](https://discuss.frappe.io/t/separation-of-hr-payroll-modules-into-an-app/92270)
- The founder, June 2025: "Managing ERPNext as a monolith was becoming a managerial problem"; one shared issue and PR list slowed development. He also cited Conway's law and security isolation for the helpdesk — [forum](https://discuss.frappe.io/t/concerns-questions-about-the-future-direction-of-erpnext-and-the-frappe-ecosystem/148057)
- Users' regret about the split: "Why do I need to install multiple apps and manage multiple interfaces or routes like /hrms separately?", and duplicated features with a call to tie apps to the core "from day 1, so to avoid duplication of data" — [same thread](https://discuss.frappe.io/t/concerns-questions-about-the-future-direction-of-erpnext-and-the-frappe-ecosystem/148057)
- Another user: apps are "just a bundling tool for distribution"; the data layer is still a monolith — [same thread](https://discuss.frappe.io/t/concerns-questions-about-the-future-direction-of-erpnext-and-the-frappe-ecosystem/148057)
- The official split guide: give at least a month's notice, extract with git history, clean up code spread through other modules, write a data-migration patch, warn in the current version, and test with and without the module — [split guide](https://github.com/frappe/erpnext/wiki/Guide-to-splitting-modules-from-ERPNext)

**A household attempt at the same idea**
- Metricove (repo created 19 Oct 2026, 2 stars) is a single-household modular monolith on PostgreSQL. Its always-on core holds members, permissions, reminders, audit, dashboard and assistant. Modules declare key, version, dependencies, migrations, routes, navigation and "opt-in cross-module contracts" — [README](https://github.com/marcel-breuer/metricove), [architecture](https://github.com/marcel-breuer/metricove/blob/main/docs/architecture/overview.md)
- Rules worth reading: no unnecessary hard dependencies ("Shopping must work without Recipes"); disabling a module keeps its data; cross-module reads check both modules' state and the caller's rights; private records stay private even from administrators; modules ship as reviewed code, not runtime-installed plug-ins — [README](https://github.com/marcel-breuer/metricove), [architecture](https://github.com/marcel-breuer/metricove/blob/main/docs/architecture/overview.md), [module contract](https://github.com/marcel-breuer/metricove/blob/main/docs/modules/README.md)
- It is two months old and labels its architecture "proposed". Treat it as a parallel design, not proof.

### Inferences
What ERP thinking offers a household is *one identity for each shared thing, and visible links between records*. It does not require one process, one database or one release. Suggested ownership (my judgement, not sourced):

| Record | Truly shared? | Suggested owner |
|---|---|---|
| People (name, portrait, relation, sign-in link, role) | Yes, every app needs it | Core |
| Places (home, room, garden bed, shelf) | Yes, once there are two of home, garden, maintenance | Core, thin tree |
| Things (appliance, vehicle, tool, pet collar) | Mostly; documents, maintenance and money all point at them | Home module, referenced by id |
| Documents (files, manuals, receipts) | Yes, as a service: store once, link anywhere | Documents module |
| Calendar and tasks | Share the *view*, not the record; each app owns its due dates | Core feed built from apps |
| Links between records | Yes | Core |
| Notifications, audit, search | Yes, as services | Core |
| Money (accounts, transactions) | No; sensitive | Finance only; others may hold a link or publish a cost |
| Suppliers and trades | Weakly; one contact list is useful | Start in Home, promote later |
| Allergies, health, medication | Sensitive; share only the specific fact needed | Owning module |

- Keep each shared record **thin** (id, name, a few fields). Apps keep their own extension tables keyed by the core id, never add columns to the core table. This avoids Odoo's upgrade-order trap.
- Use **link features** in Odoo's sense: the finance app plus the home app gives "cost of this appliance", and neither fails without the other.
- Extract shared code early for people, sign-in, navigation and notifications. Frappe shows late extraction means hunting references across modules.
- Splitting solves the maintainer's problem and can create a user problem. Frappe's users wanted one interface. Keep navigation, search and look shared even when deployments are not.

### Gaps
- No strong primary retrospectives (OCA or integrator write-ups) on Odoo upgrade pain were found; the evidence is official guidance plus forum posts.
- No study was found of ERP concepts applied to households. The table above is reasoning.

## 3. Household systems: what do they cover, how do they link, what do users ask for, and what module map follows?

### Takeaway
Good single-purpose apps exist for nearly every area, but links between them are mostly webhooks, API scripts and pasted URLs. The best-evidenced cross-app wish is **thing to its documents** (receipts, manuals, warranties), followed by **recurring maintenance on things** and **food plan to pantry to shopping**.

### Cited Findings

**Coverage and status**

| App | Covers | Latest release / activity | Stars |
|---|---|---|---|
| [Grocy](https://github.com/grocy/grocy) | Stock, shopping, recipes, meal plan, equipment; "ERP Beyond Your Fridge" | 4.8.1, 20 Dec 2026 | 9.8k |
| [Homebox](https://github.com/sysadminsmedia/homebox) | Things, places, warranties, maintenance log | 0.27.1, 23 Oct 2026 | 8.2k |
| [Paperless-ngx](https://github.com/paperless-ngx/paperless-ngx) | Scanned documents, search | 3.6.3, 21 Dec 2026 | 49.8k |
| [Mealie](https://github.com/mealie-recipes/mealie) | Recipes, meal plan, shopping | 3.33.0, 12 Dec 2026 | 14.3k |
| [Tandoor](https://github.com/TandoorRecipes/recipes) | Recipes, meal plan, shopping | 2.7.12, 23 Dec 2026 | 8.8k |
| [Firefly III](https://github.com/firefly-iii/firefly-iii) | Double-entry money | 6.7.24, 25 Dec 2026 | 25.6k |
| [Actual](https://github.com/actualbudget/actual) | Envelope budget | 26.12.0, 1 Dec 2026 | 31.1k |
| [Monica](https://github.com/monicahq/monica) | People, relationships, life events | 4.1.2, 4 May 2024; rewrite under way | 26.2k |
| [LubeLogger](https://github.com/hargata/lubelog) | Vehicles: service, fuel | active Nov 2026 | 3.0k |
| [HortusFox](https://github.com/danielbrendel/hortusfox-web) | Plants, collaborative | active Dec 2026 | 1.7k |
| [Wallos](https://github.com/ellite/Wallos) | Subscriptions | active Dec 2026 | 9.1k |
| [AdventureLog](https://github.com/seanmorley15/AdventureLog) | Travel | active Dec 2026 | 4.0k |
| [Donetick](https://github.com/donetick/donetick) | Chores | active Dec 2026 | 2.8k |
| [Baby Buddy](https://github.com/babybuddy/babybuddy) | Baby care | active Dec 2026 | 3.0k |
| [wger](https://github.com/wger-project/wger) | Fitness, nutrition | active Dec 2026 | 7.5k |
| [Fasten OnPrem](https://github.com/fastenhealth/fasten-onprem) | Family health records | repo archived; last push 13 Feb 2026 | 2.8k |
| [Home Information](https://github.com/cassandra/home-information) | Manuals and records placed on a floor plan | active Dec 2026 | 1.0k |

- Garden *planners* are thin: the self-hosted ones a GitHub search returned have 0-6 stars, e.g. [krisvanlog/garden-planner](https://github.com/krisvanlog/garden-planner), [Hedgerow](https://github.com/hedgerow-garden/hedgerow). Self-hosted pet trackers returned were equally tiny, e.g. [MeowMetrics](https://github.com/GrosserLacher/MeowMetrics).

**How they link today**
- Mealie: notifiers, scheduled webhooks carrying the meal plan, and user-defined "recipe actions" — [features](https://docs.mealie.io/documentation/getting-started/features/)
- Firefly III's maintainer refused a built-in Paperless link: it would put "the maintenance burden" of the other project "on me", and any such integration is "a tightly coupled affair". He pointed to the API and webhooks; the requester built it in n8n the same day — [issue 6135](https://github.com/firefly-iii/firefly-iii/issues/6135)
- Home Assistant acts as the meeting place for several: official integrations exist for [Mealie](https://www.home-assistant.io/integrations/mealie/), [Paperless-ngx](https://www.home-assistant.io/integrations/paperless_ngx/) and [Firefly III](https://www.home-assistant.io/integrations/firefly_iii/)
- Newer products sell the links themselves. Home Information links to Paperless-ngx, Homebox and Immich — [README](https://github.com/cassandra/home-information). Kept combines things, rooms, QR labels, receipts, manuals, warranties, Paperless links, vehicles, lending, due dates, offline use and an MCP server (1.14.3, Oct 2026) — [announcement](https://community.home-assistant.io/t/kept-a-self-hosted-home-inventory-now-a-home-assistant-app/1030996)

**What users ask for**
- Homebox to Paperless: 31 upvotes on the fork, second among the fork's discussions — [discussion 544](https://github.com/sysadminsmedia/homebox/discussions/544); earlier, 19 on the original — [discussion 58](https://github.com/hay-kot/homebox/discussions/58). Users describe entering the same receipt twice and wanting Paperless as "single source of truth"
- What landed was the generic form: attachments as external URLs (merged 10 May 2026) — [PR 1481](https://github.com/sysadminsmedia/homebox/pull/1481). The Paperless-specific version was closed unmerged — [PR 1492](https://github.com/sysadminsmedia/homebox/pull/1492)
- Homebox's top open request is recurring maintenance (37) — [issue 172](https://github.com/sysadminsmedia/homebox/issues/172). Its most wanted overall was single sign-on (86) — [issue 6](https://github.com/sysadminsmedia/homebox/issues/6), delivered in 0.22, Dec 2025 — [releases](https://github.com/sysadminsmedia/homebox/releases)
- Lent-item reminders (10) — [issue 74](https://github.com/sysadminsmedia/homebox/issues/74); attachments on a maintenance record (15) — [discussion 722](https://github.com/sysadminsmedia/homebox/discussions/722)
- Homebox had to merge "locations" and "items" into one entity type (requested 2024, shipped 0.26, 13 June 2026) after features built for one were repeatedly wanted for the other; the notes warn of significant database rework — [issue 251](https://github.com/sysadminsmedia/homebox/issues/251), [releases](https://github.com/sysadminsmedia/homebox/releases)
- Paperless: references between documents (204) and custom metadata (168) — [422](https://github.com/paperless-ngx/paperless-ngx/discussions/422), [141](https://github.com/paperless-ngx/paperless-ngx/discussions/141)
- Tandoor: Bring! shopping (19) and Grocy (14). One user wanted a built-in pantry precisely to *avoid* installing both — [911](https://github.com/TandoorRecipes/recipes/issues/911), [86](https://github.com/TandoorRecipes/recipes/issues/86)
- Mealie: meal plan as a calendar feed (50) and a pantry list (37) — [850](https://github.com/mealie-recipes/mealie/discussions/850), [2448](https://github.com/mealie-recipes/mealie/discussions/2448)
- Monica: contacts and calendar sync (CardDAV/CalDAV, 41 and 37) — [1444](https://github.com/monicahq/monica/issues/1444), [42](https://github.com/monicahq/monica/issues/42)
- Grocy: receipt scanning (30), several homes (24), multiple products for a chore (19) — [404](https://github.com/grocy/grocy/issues/404), [644](https://github.com/grocy/grocy/issues/644), [1886](https://github.com/grocy/grocy/issues/1886)
- Firefly III: optional OIDC (44) — [10662](https://github.com/firefly-iii/firefly-iii/issues/10662)

### Inferences
**Proposed module map** (mine, from the coverage above)

| Module | Holds | Build? |
|---|---|---|
| Core | People, places, links, notifications, "coming up", search, audit | Yes, thin |
| Kitchen, Money, Baby | Existing apps | Keep |
| Home (things and documents) | Appliances, manuals, receipts, warranties, trades | Next; best-evidenced need |
| Maintenance | Recurring jobs and service history on things and places | Feature of Home, not a separate app |
| Garden | Beds (places), plantings, seasons, jobs, harvest | Yes; little good prior art |
| Vehicles | A kind of thing plus odometer and fuel | Feature of Home at first |
| Pets | A dependant with care records | Later; overlaps baby care and health |
| Health | Medication, appointments, allergies | Only with strict privacy; evidence is a warning |
| Travel | Trips, bookings, packing | Low priority; link documents |

**Cross-app links, ranked**
1. Thing to document (receipt, manual, warranty). *Strong evidence.*
2. Thing or place to recurring maintenance, into one "coming up" list. *Strong.*
3. Meal plan to pantry to shopping. *Strong, already served by the kitchen app.*
4. Everything dated to one calendar feed. *Moderate (Mealie, Monica).*
5. Transaction to receipt, and to the thing bought. *Moderate (Firefly/Paperless).*
6. Garden harvest to pantry. *Inferred; no direct requests found.*
7. Person to allergies to meals. *Inferred.*

- Build links as one generic mechanism: a typed reference (`app`, `type`, `id`) plus title and URL supplied by the owning app. Homebox's outcome suggests a generic link ships where a specific integration stalls.
- Make "things" and "places" share attachments, notes, maintenance and labels from the start, perhaps as one entity with a type.
- Consider using Paperless-ngx for document storage and search rather than rebuilding it. The cost is a second stack and its own sign-in and permissions.

### Gaps
- No Reddit threads or surveys could be retrieved. The ranking rests on GitHub votes, which are small numbers and differ in audience size between projects.
- Actual's own cross-app requests were not visible in its top items; they were about budgeting and reports.
- HortusFox, AdventureLog and Wallos users' requests were not examined.

## 4. Lessons about failure

### Takeaway
All-in-one household systems tend to be one-person projects that stop, or restart from scratch. The recurring causes stated by maintainers are limited time, pressure from expectations, big rewrites and compounding dependency debt, not lack of features.

### Cited Findings
- **HomeHub** covered invoices, shopping, meals, maintenance, calendar, plants, documents, contacts and inventory. Created May 2026; by December 2026 marked "no longer being developed" in favour of a new native-app product, with users told to move or fork — [README](https://github.com/ThomasRooyakkers/HomeHub)
- **Monica**: in March 2023 the team put "all our energy" into a rewrite (Chandler) with an entirely different data structure and no importer yet — [issue 6626](https://github.com/monicahq/monica/issues/6626). In August 2026 they called the result "a mess" with "1000000 unfinished features", blamed "the pressure of this tool and the expectation from the community" for their silence, and announced *another* rewrite with AI help, refusing pull requests meanwhile — [issue 7962](https://github.com/monicahq/monica/issues/7962)
- **Homebox**: the original single-maintainer repo is archived (last release Jan 2024, last push June 2024); a group fork carries on — [original](https://github.com/hay-kot/homebox), [fork](https://github.com/sysadminsmedia/homebox). By May 2025 the fork's tracker was "90% feature requests" and moved them out to discussions — [discussion 712](https://github.com/sysadminsmedia/homebox/discussions/712)
- **Tandoor**'s maintainer, 23 Dec 2026: "I simply do not have the capacity to handle all the input". Priority order: security, bugs, things that are fun, pull requests, feature requests. He is slow to accept contributions because he must maintain what others leave — [issue 5033](https://github.com/TandoorRecipes/recipes/issues/5033)
- **Grocy** has lasted since at least 2018 as a self-described "hobby project" with firm limits on support and few moving parts (PHP and SQLite); a Postgres/MySQL request is closed — [README](https://github.com/grocy/grocy), [issue 89](https://github.com/grocy/grocy/issues/89)
- **Sandstorm**: a novel platform left at "alpha-quality", then blocked by an outdated database — [2017](https://sandstorm.io/news/2017-02-06-sandstorm-returning-to-community-roots), [2024](https://sandstorm.io/news/2024-01-14-move-to-sandstorm-org)
- **Fasten OnPrem**, the best-known self-hosted family health record found, is archived — [repo](https://github.com/fastenhealth/fasten-onprem). No reason was found

### Inferences
- Do not rewrite the working apps to fit a platform. Monica did it twice. Move one app at a time, with the old address still working.
- Let the second and third app shape the core. Extract only what two apps already duplicate; do not build a plug-in marketplace for one developer.
- Keep a new module cheap: a template with shared sign-in, look, navigation, tests and deployment. The per-app fixed cost (repo, registration, container, copied code) is the real maintenance burden.
- Few runtime versions, upgraded together. One old app pinned to old dependencies is how Sandstorm got stuck, so the odd one out should be brought up to the shared baseline or left deliberately separate.
- Shared code updated as versioned packages keeps independent release possible; the price is version skew, so each app should state the minimum core version it needs.
- Every module needs an export and must be removable without breaking others.
- Being a private household system removes the community-pressure cause, but not bus factor, upgrades or scope creep. AI coding lowers the cost of writing, and there is no evidence yet that it lowers the cost of owning; HomeHub's seven-month life and Monica's third rewrite are cautions, not proof.

### Gaps
- The original Homebox maintainer's reason for stopping was not found.
- There is survivorship bias: abandoned private systems leave little trace, and no systematic study was found.

## Design summary for the report writer (inference from all sections)

**Copy**
1. One shell and domain, separately deployed apps, fixed configurable path prefix, manifest per app (Home Assistant, YunoHost).
2. Thin core owning people, places, links, notifications and a "coming up" feed (Metricove; Frappe's Setup module).
3. Apps talk through versioned APIs and events, never each other's tables (Nextcloud ExApps' stated reason).
4. Optional link features present only when both apps are (Odoo).
5. Per-app pre-update backup, health check, breaking-version flag, minimum core version (Home Assistant, Cloudron).

**Avoid**
1. Loading plug-in assemblies from separate releases into one process: Nextcloud added out-of-process apps to escape tight coupling to server internals, and Odoo upgrades wait on every custom module. (Inference: neither is a .NET case.)
2. Several apps extending one shared table.
3. Proxy HTML rewriting to fake a base path.
4. A home-made container orchestrator or app store.
5. A big-bang rewrite, or a wide first release.
