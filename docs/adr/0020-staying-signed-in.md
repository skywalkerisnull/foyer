# ADR-0020: Staying signed in

Accepted, 31 December 2026.

## Context

A session ended with the provider's ID token, about an hour with Entra ID, and its cookie was one a browser forgets when it's closed. On a phone's home screen that meant signing in again
many times a day, whenever the provider had forgotten the person too.

## Decision

- **Someone stays signed in on a browser for 30 days after they last used Foyer there, and never more than 180 days after they signed in.** Both are settings for whoever runs Foyer
  (`home.signed_in_idle`, `home.signed_in_most`). At 0 the first turns it off, and a session ends as it did before.
- **The provider is asked again about every hour** (`Auth:AskedAgainAfter`, or sooner when its tokens end), with a refresh token. Its answer has their role as it is now, and is taken as a new sign-in's is.
  If it refuses, they're signed out. If it can't be asked, what it last said holds until its time is over, and no longer.
- **The refresh token stays on the server**, encrypted, in `home.kept_sign_ins`. The cookie has the row's id and the hour's tokens. So signing out ends it for a copy of the cookie too, once its hour is over.
- **A row is locked while its question is asked.** A page's many requests, and the containers of a split Foyer, ask once between them and share the answer.
- `offline_access` is asked for only of a provider that says it knows it, at the sign-in and at each renewal: Entra ID gives a new refresh token only then, and one alone lasts 90 days.
- **Signing out never waits for the provider**, and leaves a short-lived note of which session it was, so that a late answer to another request can't bring its cookie back.
- **The cookie has a new name**, `foyer.session`. An older version would take one that lasts a month at its word; going back to one, everybody signs in again.
  **Since January 2027 it's `__Host-foyer.session`**, and the forms' is `__Host-foyer.af`: a browser takes such a name only from this address itself, over https, so no other site beside it can write one. The old names are still taken where there's no new one, and the next answer gives the new one and deletes the old (`Auth/OldCookies.cs`).
  Nobody is signed out. From 1 August 2027 the old ones are ignored: a session ends after 90 days without use at most, so by then none is left. Then `OldCookies.cs` and what calls it can go. Going back to a version before this, everybody signs in again.

## Consequences

- Whoever holds an unlocked phone can use Foyer as its owner for as long. For a lost one, revoke the person's sessions at the provider: Foyer follows within about an hour. With Entra ID, a new password alone doesn't do it.
- API clients and assistants bring tokens of their own, and nothing changes for them.
