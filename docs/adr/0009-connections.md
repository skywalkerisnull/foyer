# ADR-0009: Connections to outside services

27 December 2026. Built: Home Assistant and Microsoft 365.

## Context

The shared calendar needs each person's Microsoft 365. The garden, upkeep and the kitchen are better for knowing the house through Home Assistant. If each part kept its own
tokens there'd be several places to look when something stops, and several to leak from.

## Decision

- **One page, Connections.** The household's Home Assistant, for adults; and each person's own Microsoft 365, a child's too. It says what each is connected to, whether it's
  working and when it last did, and tests or disconnects it. `ConnectionsService` is the same for an app. No assistant's tool calls it.
- **A token goes in and never comes out.** Encrypted with Foyer's keys in `home.connections`, never shown, logged or given to a page. The keys are in a volume and not in the
  database's backup, so neither alone is enough; without them, everything needs connecting again.
- **Nothing may depend on one.** `IHomeAssistant` gives null or false when it isn't connected or isn't answering, and a part shows and does the rest.
- **Not answering and needing a person are different.** The first is tried again at each use. After a token's been refused or taken back, it's left alone until someone connects it.
- **Home Assistant is the one door from Foyer to the home network**, at the address an adult gave: never Foyer's own container, the machine it's on as seen from there, link-local
  addresses or a redirect, and plain http only to a private address, because the token goes with it. Another container on its network can be given: Home Assistant may be one. Everything else outside still goes through `SafeHttp`, which reaches only public ones.
- **Foyer tells it what happens** as events, `foyer_timer_done`, for the household's own automations. Foyer never switches anything on or off. It may call exactly one of Home Assistant's services, by name:
  `weather.get_forecasts`, which answers with a forecast and changes nothing ([ADR-0015](0015-weather-is-foyers.md)). `HomeAssistantLink.MaySend` refuses every other service, and anything else that isn't a read or a `foyer_` event, before it's sent.
- **Microsoft 365 is agreed to apart from signing in**, by whoever wants it, through the same registration and certificate, for reading calendars and nothing else. What's kept is the
  refresh token; access tokens stay in memory. The answer from Microsoft is good only in the browser that asked, for the person who asked, for
  15 minutes, and only for the account they sign in to Foyer with: on a shared tablet Microsoft offers whoever has signed in there.

- **Google Calendar is the second service with calendars** (1 January 2027), agreed to and kept the same way: a code with PKCE, a refresh token encrypted, two read-only
  permissions. It has a client of its own at Google, set by whoever runs Foyer on
  Running Foyer or in the server's files (which win), and without one nobody is offered it. Given on the page, the secret is kept as the tokens are, is never shown or noted, and a
  different client asks everyone to connect again. The post that begins agreeing is answered with a page that moves on, not a redirect, so the content policy needn't name Google. Google can't say whether an account is the one
  someone signs in to Foyer with, so it asks which account each time, and one account is only ever one person's here.

## Consequences

- Foyer's registration at Entra needs one more address to come back to (`/connections/microsoft-365/callback`) and the delegated Graph permission `Calendars.Read`.
- Home Assistant takes events only from an administrator's token. With another's, Foyer can still read what that person can see.
- Only the account someone signs in to Foyer with can be connected. Calendars from elsewhere come by their address on the web ([ADR-0010](0010-the-shared-calendar.md)).
- One of each: a second Home Assistant, Microsoft account or Google account for one person isn't possible yet.
