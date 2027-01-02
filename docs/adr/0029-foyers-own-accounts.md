# ADR-0029: Foyer's own accounts

2 January 2027. Proposed: nothing here is built. How it works in full, and the order it's built in, are in [`docs/design/accounts.md`](../design/accounts.md).
Changes [ADR-0014](0014-people-guests-and-households.md) on where adult and child come from, [ADR-0020](0020-staying-signed-in.md) on who is asked again, and [ADR-0006](0006-what-an-assistant-may-do.md) on who gives an assistant its token.
It departs from the Forge standard `platform-identity-oidc` (ADR-1002): the rules are named below.
*(Inferred)* marks what I concluded rather than read or tried.

## Context

Nobody can sign in to Foyer without an OpenID Connect provider from outside it. For one home that means registering an application with Microsoft, or running Keycloak as well. For a Foyer that anyone can sign up to, it means
having no way in of its own.

Decided by the owner:

- Foyer has accounts of its own, with strong methods, and can also let people in through Google, Apple, Microsoft and a provider of one's own choosing.
- Passkeys are offered first. A password is allowed only together with an authenticator app. There are no codes by text message. Recovery codes cover a lost phone.
- It works for a Foyer that anyone can sign up to, and for one home running it alone. There the first person in becomes the owner, with a code shown on the server, no account at any outside company and, if possible, no mail server.

What's there today shapes the answer:

- **Every page calls the API as its person, with an access token** (`AccessTokenHandler`). A cookie by itself isn't enough: something has to give out tokens that the API can check.
- **People are known by their subject** in `home.people`, `home.sign_ins`, and tables of Mise, Prospera and Potager. Someone with a passkey and a Google account must arrive with one subject, whichever they used.
- **`KeptSignIns`, the API's token check and the sign-in itself speak only OpenID Connect.** They're tested and in use.

## Decision

### 1. Foyer becomes a provider, and stays a client

**ASP.NET Core Identity keeps the accounts, OpenIddict makes Foyer an OpenID Connect provider, and the rest of Foyer signs in to it as it signs in to Entra ID today.**

```text
 passkey ─────────────┐
 password + app ──────┤   ┌── Foyer's accounts ──┐   code + PKCE   ┌── Foyer ─────────────┐
 recovery code ───────┼──►│ Identity · OpenIddict│◄───────────────►│ pages, API, parts    │
 Google, Apple,       │   │ schema `accounts`    │   own tokens    │ (as with Entra today)│
 Microsoft, your own ─┘   └──────────────────────┘                 └──────────────────────┘
                                     ▲ the same way: assistants, a phone app, API clients
```

- One way in for the pages, whoever the provider is. A home that uses Entra ID or Keycloak directly keeps doing so, by the same settings as now.
- Foyer's provider runs in the front container, from the same image. Nothing more has to be installed.
- What's security-critical comes from the two libraries: passkey checks, password hashing, codes, tokens, signatures. What's ours is pages, rules and waiting times, and three repairs to Identity, below.

| | Identity + OpenIddict | Identity alone | Keycloak, bundled | Microsoft External ID |
|---|---|---|---|---|
| Passkeys | Yes, in the framework | Yes | Yes | Only for accounts with an email or username and a password, after another second step, with a domain of one's own |
| Tokens for the pages' calls, assistants, a phone app | Yes | **No.** Its tokens are its own kind, and Microsoft says it isn't meant as a token server. We'd write one | Yes | Yes |
| One home, with no outside company | Yes | Yes | Yes | **No** |
| What a home has to run | Nothing more | Nothing more | A second service: 1250 MB of memory by its own guide, where Foyer is limited to 1536 MB; its own database, updates and address | Nothing, but an account with Microsoft |
| One look, in Foyer's words, with its rules (waits, "Is this Sam?", children made by adults) | Yes | Yes | Themes and extensions in Java | Partly |
| We have to look after | Pages, recovery, limits, keys | All that and tokens | Extensions, upgrades, keeping the two in step | The link to it |
| Licence | MIT and Apache 2.0 | MIT | Apache 2.0 *(from memory)* | A service |

**Against it:** we take on the most attacked part of any service. Keycloak has had far more people look at it. If the outside test (section 10) finds the accounts unsound, Keycloak can take OpenIddict's place without the
rest of Foyer changing, as Foyer is only a client. That's the reason for keeping the standard protocol between the two, even inside one process.

**Tried** on 2 January 2027, in a throwaway program on .NET 11.0.1 with OpenIddict 7.10.1 and a made-up authenticator, not in a browser: making a passkey, signing in with it, then the code flow with PKCE, a token that today's `AddJwtBearer` accepts, and
renewing it. Refused, as they should be: another origin, no fingerprint or PIN, a bad signature, the same answer twice, another return address, no PKCE. A code used twice also ended the sign-in it had given.

**Three things in Identity aren't good enough as they come.** All were seen in that program, and each needs a small change of ours and a test:

1. An authenticator app's code works again and again for as long as it's valid, which is about two and a half minutes. Each must work once.
2. Recovery codes are kept as they are, readable by whoever reads the database, and have fewer than 50 random bits. Ours are longer and kept hashed.
3. The authenticator app's secret is kept as it is. Ours is encrypted.

OpenIddict's packages also bring in a version of `Microsoft.Bcl.Cryptography` with a known fault. `Directory.Packages.props` pins it already.

### 2. An account is a person's; what they may do is a home's

- **An account** is a name, its sign-in methods and, where there's mail, a confirmed address. It says nothing of any home.
- **It's in a home through a membership** (ADR-0014): adult, child or guest. One account may be in several.
- **With Foyer's own accounts, the membership alone says adult or child.** No token does. So step 7 of ADR-0014 comes first. With another provider, the lower of the two holds, as ADR-0014 has it.
- **An account has one subject for good.** Every method leads to the same one. It's random for a new account, and today's for somebody who's here already.
- **Who runs Foyer is an account, never a name.** Today `Foyer:RunBy` and `Home:FirstIn` also match `preferred_username`. Where people choose their own username, a stranger could take the one in the settings. For Foyer's own accounts only the subject counts.

### 3. Which tables are above any home

These belong to the installation, in a schema of their own, `accounts`. No part reads them, and in a Foyer with many homes only the accounts' own database user can.

| Table in `accounts` | Holds |
|---|---|
| `accounts` | Subject, name, username, confirmed email, password hash, which home manages it (a child's), whether it's held or closing |
| `passkeys`, `outside_logins`, `authenticator_keys`, `recovery_codes` | The methods: public keys; issuer and lasting id; encrypted secrets; hashes |
| `sessions` | Each browser, app or assistant signed in, and when it last proved who it was |
| `one_time_codes` | Hashes of codes for the first person, invitations, children's devices, confirming mail |
| `recoveries` | Recoveries waiting, and how each ended |
| `events` | What happened to an account, for its owner to read |
| `clients`, `authorizations`, `tokens`, `scopes` | OpenIddict's |
| `signing_keys`, `outside_providers`, `attempts` | The keys, the providers offered, the limits' counts |

In `home`, these are the installation's too: `sign_ins` (it joins an account to a person, and is read before a home is known), `kept_sign_ins` and `households`. `memberships` are a home's, as ADR-0014 says. An invitation's words are the home's; only its code's hash is above it.
People are in each home and the account is above them, as [ADR-0028](0028-homes-kept-apart.md) has decided. Nothing in `accounts` changes for it: only the unique indexes of `sign_ins` gain the home.

### 4. Joining a Google, Apple or Microsoft sign-in to an account

- **By issuer and lasting id, never by email**, even one the provider calls confirmed.
- **One that isn't known always gets the same question:** "New here, or do you have an account?" It never says whether that address has one. Somebody who has signs in the way they usually do, and then the two are joined.
- **Joining, like any new method, asks who you are again** and is told to the account's other devices.
- The last way in can't be removed.

### 5. Recovery

- **No person can open another adult's account**: not another adult, not whoever runs Foyer from its pages, not support.
- **In a home, another adult can let a new account take somebody's place.** The old account isn't touched, and what's private to it doesn't follow (ADR-0014, "moving a sign-in").
- **On a server of one's own, a command on the server gives a code.** Whoever can run it can read the database already, so it gives nothing new.
- **By mail alone it takes seven days**, told everywhere, and any device still signed in can stop it.
- **After any recovery, money, bank connections, export and sign-in methods stay closed for three days.**
- **Support can lock, end sessions, send again and explain.** It can't add a method, change an address, give a code or shorten a wait, because no such act exists in the program.

### 6. The passkeys' address

A passkey belongs to one domain name for good.

- **Many homes:** one address for everything, decided by the owner on 2 January 2027: none for each home, and none for the accounts. Passkeys belong to it, so one opens every home a person is in, and Foyer is one client of its own provider. **That address can never change.** A browser then no longer keeps other pages away from signing in, as an address for the accounts alone would have.
  A strict content security policy on signing in and the account's pages, no uploaded file ever shown as a page, and asking again for what's sensitive make up for it ([the plan](../design/accounts.md#addresses)).
- **One home:** its own address. If that changes, its passkeys stop working. The guide and the moving steps say so, and a code for each person is made before the change.

### 7. Sessions

- **A session is for one home, and so is every token under it**: the home is a signed claim in both, and what somebody is there is in neither. Switching home makes a new session and ends the old one on the server, for that browser only. Access tokens from the old one stop then too, without waiting to run out.
- ADR-0020 stays: 30 days and 180 at most, asked again meanwhile. Foyer's own accounts are asked every ten minutes instead of every hour, as that costs nothing.
- **Everyone sees where they're signed in, and can end one or all.** An ended one is refused within a second or two.
- **Sensitive things ask again** who you are, when you last showed it more than ten minutes ago. The list is in the design.

### 8. A home on Entra ID stays as it is

`Auth:Authority` set means today's way, unchanged. Later, and only when whoever runs it says so, such a home may take on Foyer's accounts with Microsoft as one way in. Subjects stay the same, as many columns hold one as text, it's shown beforehand, and it can be put back.

**A passkey doesn't know that someone was shut out in Entra ID.** So passkeys there only confirm who somebody is until the home has changed over. From then on people are let in and put out in Foyer.

### 9. Assistants, the phone app, API clients

- All get their tokens from Foyer's provider, with the code flow and PKCE. What an assistant may do is still asked and answered as in ADR-0006.
- **Only assistants on a list**, which Foyer ships and whoever runs it may add to. Registering by itself isn't offered. OpenIddict has neither that nor client metadata documents yet, which MCP now prefers; its author wants the second once the specification has settled.
- This can go to a home on Entra ID as well. It then needs no second registration, and the assistant has the same subject as its person, which ADR-0006 couldn't promise.

### 10. Nobody can sign up by themselves until

it has been tested by people from outside who do that for a living, what they found is put right, and ADR-0028 is built. Until then a new account needs the server's code or an invitation.

## Where this departs from `platform-identity-oidc`

| Rule | What we do |
|---|---|
| IDN-001: no bespoke authentication, no local password database | **Departed.** Foyer has accounts, and passwords with an authenticator app. OpenID Connect stays the only protocol between the accounts and everything else |
| IDN-002: platform libraries only | **Widened** by OpenIddict. Identity is the platform's. Checking tokens is still never written by hand |
| IDN-003: the provider is configuration, Entra ID first | **Kept** as configuration. Entra ID isn't first any more |
| IDN-011: consent is always shown; prompts are `consent` and `none` | **Departed** for Foyer's own pages, where it would ask whether Foyer may use Foyer. Kept for every other client. `login` is added, to ask somebody again |
| IDN-012: exact return addresses | **Kept**, but for the port of an assistant on one's own computer, as RFC 8252 has it |
| IDN-030, IDN-031: roles mapped from claims, with a manual way | **Turned round** for Foyer's own accounts: the membership says, and no claim does. Kept for other providers |
| IDN-042: secrets in a secret store | **Departed** for one home: signing keys are in the database, encrypted with keys in the volume `foyer-keys`. Kept where there are many homes |
| IDN-010, 013, 020 to 022, 032 to 034, 040, 041, 050, 051 | **Kept** |

**Reason:** the standard is for applications in an organisation that has a directory. A family has none, and a stranger signing up has none we could ask.
**Owner:** whoever owns Foyer. **We'd think again** if the outside test finds the accounts unsound, if OpenIddict stops being looked after, or if the framework gets a provider of its own.

## Consequences

- A home can be running in one evening, without Microsoft or Keycloak.
- We have to watch for faults in Identity, OpenIddict and the framework's keys, and to have a new build out within a day or two of a bad one. OpenIddict had several in 2026, two of them in the races between tokens that are used twice.
- Losing the volume `foyer-keys` ends every session and loses the authenticator apps' secrets. Passkeys, passwords and recovery codes go on working.
- Someone who loses every method, every code and their mail has lost the account. It's said when they make it.
- Left out: codes by text message, questions such as a first pet, signing in by a link in a mail, SAML, and a directory of staff.
