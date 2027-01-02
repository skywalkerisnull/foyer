# ADR-0004: Notifications are Foyer's

27 December 2026. Accepted.

## Context

Mise sent its own notifications: devices, choices, a signing key and a page. Every part has something to say (a bill, a medicine, a job due),
and a browser gives one address one subscription, so several senders would fight over it. The page also belongs in one place.

## Decision

- Foyer keeps people's devices and choices, the signing key and what's been sent, in `home`. One page and one API (`/v1/push-devices`, `/v1/notification-preferences`).
- A part lists its kinds in `ModuleInfo` and calls `INotifier`: who'd get this, and send it to them. Working out what's due stays the part's.
- Every container can send, straight to the push service, so a part in its own container needs nothing from the front. A row in `notifications_sent` is claimed first, so
  one thing is said once across restarts and containers.
- The claim says when a push is still to go (`push_since`, added 2 January 2027). A container that stops between the claim and the push leaves it so, and when the part next works the same thing out, it's
  sent: 20 seconds after it was claimed, or 5 more than `home.push_wait`. One that stops in the moment between a push service taking it and that being written down sends it twice, and the
  second takes the first's place on the phone. That's better than none. What isn't worked out again can't be sent again: Mise's news of the plan, and a page somebody sends.
- People are named by their sign-in, the one thing all parts share. Only devices of those who can open the part get anything. With no one signed in when it's sent, an
  adult's device is known by its owner's latest sign-in.

## Consequences

- Phones turn notifications on again at Foyer's address: a subscription belongs to the address it was made at. Mise's own tables go.
- A part that's off says nothing, and its switches leave the page. Its choices are kept.
