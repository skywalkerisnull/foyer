# Research, 27 December 2026

Five questions were researched separately. The notes have the sources, versions, dates and gaps.

| Notes | What it says |
|---|---|
| [.NET plugins](notes/dotnet_plugins.md) | Run-time plugins need restarts and give no isolation. Separate processes fit best. |
| [One domain](notes/one_domain.md) | On phones, only one address gives free movement in an installed app. Paths aren't a security boundary. |
| [Prior art](notes/prior_art.md) | Home Assistant's add-ons are the closest model. Things linked to documents is the most wanted connection. |
| [Sharing and releases](notes/sharing_and_releases.md) | A repository per app, small technical packages, a database per app, no events yet. (The design departs from this: the owner wants the data mixed, so there is one database.) |
| [Names](notes/names.md) | Why Foyer, and what else uses the name. |

## How far to trust it

- **Checked again at the source while writing the design:** the ASP.NET Core issues in ADR-0001, Oqtane's restart comment, Microsoft's plugin security note, Nextcloud's reasons, the service worker
  wording, GitHub Packages needing a token, and Safari and Firefox lacking `scope_extensions`.
- **Corrections:** `aspnetcore#60573`, cited in the plugin notes, is closed. The quote "not something we document and test", given there for `#21159`, couldn't be found in that issue's comments, so the design doesn't use it.
- **Least certain:** how an installed iPhone app behaves when moving between addresses, and several notification sign-ups inside one installed app. The first step of the design is to test both.
- **Not measured:** memory for several containers against one; how a silent Entra sign-in looks in an installed iPhone app.
- **Names:** trademark registers, domains and Docker Hub weren't checked.
