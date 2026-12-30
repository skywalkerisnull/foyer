# ADR-0005: Bank feeds are Prospera's own, behind an interface

**Status:** Accepted, 2026-12-30

## Context

A household may want payments to come from its banks without files. In Australia that takes a company that may ask banks under the Consumer Data Right, and a key to that company's API. BankSync and Redbark are the first two, and a household may change from one to the other.

Foyer's [ADR-0009](../../adr/0009-connections.md) says that outside services are connected once, on its Connections page, and that no part keeps tokens of its own. Its reasons are that there would be several places to look when something stops, and several to leak from.

| Choice | For | Against |
|---|---|---|
| Go on with files | Nothing leaves the house | The work every week of fetching files |
| A connection of Foyer's, on the Connections page | One place, as ADR-0009 has it | Everyone who opens that page, a child too, would learn that there's a bank feed and whether it works. The host would hold a key only one part may use, and learn what a bank account is |
| Prospera's own, written for BankSync | Less code | Another provider would mean changing the pages, tables and import |
| Prospera's own, behind an interface | A provider is one folder | An interface made from one provider can fit only that one |

## Decision

**Feeds and their keys are Prospera's.** This differs from ADR-0009, because only adults let into Prospera may know that a feed is there. That is Prospera's rule for everything it has, and Connections is for the whole home. No other part would use one. What
ADR-0009 protects is kept: a key goes in and never comes out, is encrypted with Foyer's keys, which aren't in the database, and stops by itself when it's refused. Foyer links to the page and knows nothing more.

**One interface, `IBankFeedProvider`,** in Prospera's own types. Nothing outside a provider's folder knows its addresses, words or JSON. It was held against a second provider's documentation, and the tests' stand-in behaves like that one.

**What a feed brings is an import,** by the same code as a file. A second way in would have its own mistakes about repeats, and couldn't be taken out like the rest.

**It saves by itself only what is certain.** Any doubt, and the whole fetch waits for a person.

**What a bank hasn't settled is shown and never saved.** It is a list apart, replaced whole each day, with a second balance beside the settled one. Everything that is worked out goes by the settled balance alone, because a pending payment can change, vanish, or come back under another id.

## What each protection is against

| Threat | Protection |
|---|---|
| Someone reads the database, or a dump of it alone | The key is encrypted with keys that aren't there, and bound to its connection |
| The key gets out through a page, an export, a log, a trace or an assistant | No method returns it. The client has no loggers and no traces. Errors carry a kind and no text. No method is open to assistants |
| The key goes to another address | A fixed https host, no redirects, `SafeHttp`'s check that the address is public |
| A stolen key does harm | Only reading scopes are asked for, and the page says when a key can do more. Neither the bank's approval nor the API can move money |
| A provider's answer sends somebody to a false bank page | A link only to the provider's own https host |
| A provider's answer is huge, slow, endless or odd | Limits on size, time and pages; anything not as documented isn't used |
| Its words try to steer an assistant or a page | They're a stranger's: cleaned as a file's are, always escaped, and in "Needs a look" never |
| A payment is counted twice, or silently lost | Certain or it waits; what a person took out isn't brought back; no fetch deletes anything |
| A payment on its way is taken for one that is here | A table that nothing else reads; no second balance where the two lists aren't whole and of one moment; "may count twice" where one may be here already |
| A stopped feed looks like a quiet month | How far records go moves only with an answer that is whole, and new |
| Two servers fetch at once, or a restart hammers the provider | A claim and the pace, both in the database |
| Someone who isn't let in changes a connection | `prospera` to look, `prospera.change` to change, which no assistant can have |

What it doesn't protect against:

- **Whoever can read a backup that holds both the database and Foyer's keys.** They can read the bank key, and with it what BankSync shows. The answer is to revoke the key at BankSync and make another.
- **The company itself** (BankSync or Redbark), and those it uses, see the payments. The page says so before anyone connects.

- **A payment typed in by hand with another amount, or more than 6 days from the bank's date.** It isn't matched, so both stay. The page where accounts are matched and the first fetch's page say so; a person looks for those.
- **A deleted payment whose id and words, or id and day, both change at the bank.** It's known again by its id, or by the bank's own day, amount and words. With both different it comes back as a new one, and is saved like any other.
- **A payment that comes later than Prospera looks back.** A fetch begins 21 days before what is here whole. For 30 days after a long stop it begins where the first one after the stop did, and while the bank's balance differs it goes back to before they last agreed, 90 days at most. Where the provider gives
  no balance, nothing can check it, and the account's page says so.

## Consequences

- If Foyer's keys are lost, each key has to be typed again. So back the keys up too, and guard that copy as you would the keys.
- To add a provider: a folder in `Feeds/Providers`, a registration, and its tests on the shared promises. If the interface has to change for it, change this too.
- A connection is a cost and a company more to trust. Files go on working beside it, and removing it loses no payment.
- Two places have outside keys now. If Connections ever has something that only some people may know of, look at this again.
