# ADR-0014: People, guests and households

28 December 2026. Accepted, and built as far as step 4 of stage 1's order, and step 6. The four questions at the end are settled. Replaces Mise's ADR-0003 (one household) for Foyer, and changes ADR-0007 on where adult and child come from.
*(Inferred)* marks what I concluded rather than read or measured.

## Context

One person is up to four records: in `home`, Mise, Prospera and Feeding. A sign-in finds its person by first name in `home` and in Mise, which know it by `sub`, and by a choice in Prospera, which knows it by `oid`.

Decided: one Foyer and one database, kept apart by row-level security; one record per person first, then guests, then a second household. Mise's switch waits for none of it.

## Stage 1: one record per person

### The person

- **`home.people` is who exists**, children and babies included. A child too young to sign in is a person without a sign-in. Each has a name, a colour, a time zone and, new,
  an optional **birth year** and whether they'll ever sign in.
- **No birthday in the base.** Mise's year moves there. Feeding keeps the baby's date, and gives the year when a child is linked.
- **Names are unique in a household**, ignoring case, as now. In stage 3 name and colour move to the membership: someone may be "Nan" in one house and not in another.
- **Adults** add, rename, recolour, merge and remove people. Anyone sets their own time zone.
- **New tables:**
  - `home.households`: `id`, `name`. There's one.
  - `home.memberships`: household, person, `kind` (adult, child, guest), `ends_on`. Guest isn't offered until stage 2.
  - `home.sign_ins`: person, issuer, `sub`, `oid`, when linked and by whom, and whether an adult has yet to confirm it.
  - The migration only makes them. Each start fills in what's missing, as the version before may have added people since.
- **Someone who moves out has their membership ended**: they can't get in or be chosen, and records keep their name. Removing is for mistakes.

### Adult or child

- **The lower of the two holds**: the membership's kind and the sign-in's role. A mistake in either can only take away. The person's page says when they differ.
- Until step 7 the sign-in decides, as today, and the membership is written beside it. The last adult can't be made a child or ended.
- Today the role is worked out at sign-in and seems to stay in the session's cookie *(inferred from `ClaimOnSignInAsync`)*. It must be worked out
  on each request, or a change waits for the next sign-in.

### One rule for matching a sign-in

1. **Known**, by issuer and `oid`, or issuer and `sub` when there's no `oid`: that person. Today's rows have only `sub`; the next sign-in fills in the rest.
2. **Not known, and nobody it could be:** a new person.
3. **Not known, and there are people of the same kind without a sign-in:** "Who are you?" lists them and "someone new". Those who'll never sign in, like a baby, aren't listed. Adults see who was chosen in
   "Needs a look" and can undo it. They're shown "someone new" too: it would otherwise be the way round what an adult closed to Sam. Until one says so, they're unconfirmed like anyone who chose.

- **Never by name.** Once babies are people without a sign-in, today's rule would give a baby's record to the next person to sign in with the same first name. **So this ships before Feeding adds its first child.**
- **Choosing "I'm Sam" gives what anyone new has, and no more**, until an adult confirms: it never opens a part that opens only to those let in, nor carries over a permission an adult gave Sam. Nobody without a sign-in
  can be given either, and any found is dropped as Sam is chosen; confirmed, an adult gives them. What an adult has closed to Sam stays closed.
- **Their own word is enough** to be Sam, with the adults told (settled below).
- An app or assistant with an unknown sign-in is refused until its person has chosen in the browser.
- **A subject that's somebody's, from another provider or with another `oid`, is refused** and never asked: the rest of Foyer finds people by subject.
- **Moving a sign-in** is an adult's act, in the base only. Taking one away, or saying "no, that isn't Sam", moves it to a new person of its own, so the question can't go round again. What's private goes with it (connections,
  calendars, devices, assistants, Lumen), so it's never left for whoever is next to be Sam. It closes to that person every part that opens only to those let in, so nobody reaches Prospera by moving their sign-in onto somebody else.
- **Nobody confirms themselves.** An adult who moves their own sign-in to somebody already here is asked about like anyone else, and merging waits for another adult when one of the two is whoever asks. Being the only adult isn't
  enough, as the others could be removed first: they carry on with what anyone new has, may confirm others, and are confirmed by one of those, or by being named in the server's settings.
- **Until then they aren't an adult for anything that's for adults**: people, what's open to whom, parts, settings, the house's connections, agreeing to Lumen. That's part of `Policies.Adult`, so a new act can't forget
  it. Where there's no confirmed adult to ask, they may, or nobody could. Giving their own place up is always theirs, a child's too, until it's confirmed.
- **Who the server's files name** (`Home:FirstIn`, `Foyer:RunBy`) may be written as their `oid`, which is theirs for good: a username can be changed, or given to somebody else. The username still works, so a deploy shuts nobody out.
- **Mise stops claiming by name.** A sign-in it hasn't met is a new person there, and an adult moves it to the one they are (Mise's People page). Until its people are Foyer's (below), it asks nobody whose a sign-in is now: one moved
  in Foyer has to be moved in Mise too.
- **The adults see the username** beside the name the sign-in gives itself, as anyone can call themselves Sam. It's shown to whoever may confirm it, kept only until they do, and never logged.
- **Only signing in writes a new subject down**, for someone known by `oid`. A session from before is asked to sign in again, and an app's token from before is refused, so two never change it back and forth.
- **What a phone kept while offline stays there** until its person has answered: it's refused with a 503, which every version of `offline.js` keeps. When the database doesn't answer, nobody is let through on a guess.
- **After Foyer is registered afresh in Entra**, changes a phone kept under the old sign-in can't be told from another person's, so they aren't sent. The bar says so, and offers to remove them.
- **Prospera keeps its own question**, as a confirmation: "You're Sam in Foyer. Is this your money?" A different sign-in is asked again. Only they can answer or take it back.

### What a part gets

- **`IPeople`, in `Foyer.Shared`**: everyone in this household (id, name, colour, kind, birth year, whether they sign in), who's asking, and a version that moves when any of it does. It's the only way a part reads people.
  Each container answers from `home`, as `IZones` does, so both arrangements work alike. Changes go to the people API, in the front, as the adult asking.
- **`IAboutPeople`, which every part answers** at an address only the front can call, with a proof as in ADR-0013: a part closed to the adult asking must still answer. A part in the front's own container is asked directly. It says who isn't linked, links one, says whether it
  holds records about someone, and moves one person's records to another.
- **Removing** asks every installed part, one turned off in Settings too: its records are there whether or not it's shown. A yes, or a part that can't be reached, is a refusal, which names the part only. Taking them out of that part first, on its own page, clears
  the way. A part that points at people and doesn't answer about them fails a test.
  A job given to someone in Tablinum isn't a record about them: it becomes anyone's, as now.
- **Merging** asks every part first. Feeding refuses if both are its children, Prospera if both have money there, and the base if both sign in. Each part then moves its own, which can be repeated safely, and
  the base removes the second person last. Mise keeps both people's allergies.
  - **One that includes whoever asks moves nothing until another adult agrees.** The request names both, and so does the question: "Are Pat and Sam the same person?" "No" drops it, with nothing to put back. Marking their
    sign-in unconfirmed instead would have asked only "Is this Pat?", after Sam's records had gone. With no other confirmed adult it says so and waits; someone the server's settings name needs nobody.
  - **Someone whose sign-in isn't confirmed** is confirmed first, whoever asks.
  - **An adult nobody has confirmed can't merge, agree, drop, remove or link** (whoever asked may still take it back). It's asked as the request arrives, and again once they have the turn, of who their sign-in is by then: it may
    have been moved while they waited. Moving, confirming, what someone may do and who can open a part ask twice as well.
  - **Each merge is noted**: who went into whom, when, and who did it, by the name and the sign-in they had then. Wherever an adult is asked who someone is, they're told: "Sam was made the same person as Pat by Alex on 28 December.
    Saying yes gives them both histories." If the sign-in asking is the one that did it, that's said first, even if it was somebody else's in between. The note goes along if Pat is merged in turn.
    **Why not a second adult for every merge:** tidying two entries that are neither one's own is ordinary, and gives whoever does it nothing. What matters is who then takes the place, and that's always asked of another adult. Someone
    could step aside to a new person, merge Sam into their old entry and come back; the adult who's asked then knows it.
  - **If a part fails half way** both are still there, and the adults see it in "Needs a look" and on the page, with "Finish it". It was agreed to when it began, so any of them may, one of the two as well.
    Pressed twice, it's done. It isn't shown while somebody has the turn, as it may still be running. Until it's finished neither of the two is listed in "Who are you?".
  - **Someone new who turns out to be somebody here** goes when their sign-in is given to that person, if no part has anything of theirs. Otherwise there'd be an empty second one of them to choose.
  - **Once something has moved it's seen through**, though whoever asked has gone: a phone that lost its connection mustn't leave two half one. It's noted as the first thing moves, so one that's refused leaves no note.
  - **The page says which parts it moves** (`ModuleInfo.AboutPeople`) and which stay as they are. Today those are Mise and Feeding: their people are their own until they're linked (below), and someone who's in one
    twice is made one there. Removing someone names them too, as they can't say whether they have anything of theirs.
  - **What the second had been let do** beyond what anyone new can goes with them, and the page says so. What was closed to either stays closed.
  - **What's moved is found by the model**, so a column added later goes too: every foreign key to people in Foyer's own tables, the garden's and Mise's. The house's are listed, as its model doesn't know people. Where only one row may say
    something of a person, such as a turn with the bins or being out on a day, the kept one's holds. A test goes through every part's columns, and fails for one that could name somebody and is neither moved nor said to be something else.
  - **A closed part that has something of the second** stops an adult who isn't in it: it would show those records to someone, on the word of one who can't see them.
- **What they'd each chosen** (`home.setting_values`, `docs/adr/0019`) becomes the kept person's, in the transaction that removes the second. Where both chose, the kept one's holds; what they never chose is the second's.
  - **What was chosen for the second as a child** follows as well, since those rows go by the person's id. A part that still has an id of its own for a child keeps it through a merge, so its rows stay right as they are.
  - **The history goes along**, and where both chose it ends with a line that says which holds. What the second had changed for the house was changed by the first.
  - **The settings' version is raised**, so every container hears of it. Its turn is taken before anyone's row is locked, as whoever changes a setting does it in that order. Settings can't be changed for the few seconds the
    last question to the parts takes.
  - **Moving a sign-in** takes the choices and their history with it by the same rule, as they're private to whoever signs in. Notification choices already at the place it goes to are cleared first.
- **One change at a time to who's who.** Removing and merging hold a lock from the first question to the last, shared with moving, choosing, confirming, linking and what someone may do. Others wait five seconds, then are told to try
  again. Signing in has its own lock, never held while a part is asked. Just before someone goes their row is locked, so nothing new can point at them, and every part is asked again: after a merge, whether *anything* points at them,
  as the garden's and the house's rows would quietly be left with nobody. An answer in a shape that isn't known is no answer.
- **The page that links** shows only the people of parts the adult can open, as their names are the part's. Prospera's link themselves, on its own page.

### What each part keeps

Mise, Prospera and Feeding each keep their own row and **their own id**, and gain `person_id`: unique, empty until linked. Changing ids would touch 11 foreign keys in Mise alone, and phones hold them in saved pages.
Features for one child go by the person's id.

| Part | Keeps | Goes, after a release |
|---|---|---|
| Mise | portion, allergies, dislikes, absences, meals | name, role, colour, birth year, sign-in, linking, its people page except food |
| Prospera | budgets, shares, tax, agreements, the confirmation | name, sign-in, adding people by name |
| Feeding | babies, their dates, measures and notes | the name, once linked |

- **A person isn't automatically one of a part's people.** Mise serves a meal to everyone home, so a newborn would add to the shopping; Prospera makes a budget for each person. Mise asks "Do they eat with you?" of
  anyone without a sign-in, and Prospera's are chosen there.
- Prospera remembers forecasts by its own tables' version, which a new name in the base wouldn't move. `IPeople`'s version joins the key.

### Moving the data

One page, **"Are these the same people?"**, for every part. Until someone is linked, the part works as today.

**Mise**
1. A migration adds `person_id`, with a foreign key to `home.people` that refuses deletion.
2. As it starts, rows whose `sub` is a known sign-in are linked. Today's Mise and Foyer share a registration, so they match *(inferred)*.
3. An adult is asked about the rest, with the same name suggested and never assumed.
4. **A fresh copy of today's data** may come before or after. It replaces the schema `mise`, and goes through 1 to 3 as Foyer starts. A test does this with an old copy of invented data.

**Prospera**
1. The same column. Its "start again" refuses to run if a foreign key crosses its schema, so that check must first allow this one.
2. Rows match by issuer and `oid`, once the base has seen the `oid`. Everyone else confirms for themselves.
3. While "start again" keeps a copy, for seven days, Prospera answers that it holds records of the people in it.

As built: the column is filled as Foyer starts for a sign-in it knows by the same subject, and for the others, known here by their `oid`, as they next open Prospera. It follows their sign-in: unlinking empties it. Two who both have money
here are never made one. Names stay Prospera's own for now. `person_id` has the home in its key beside it, as everything that points into `home` does.

**Checked**, before and after: rows in every table; every id unchanged; nobody linked twice; a week's servings, warnings and shopping in Mise, and each person's totals in Prospera, the same.
**Undone** by starting the version before: the old columns stay for one release, and new rows fill them too. Clearing `person_id` undoes only the links. Back up first.

### Before and after it's deployed

- **Rehearsed first.** `scripts/rehearse-deploy.sh [version before]` runs both versions as they're published, one after the other on a made-up household: forward, back a version, forward again. Every row there before must still be there
  and the same.
- **`deploy/check-people.sh`, before and after.** It counts, and only reads: whether anybody is here twice by subject, lasting id or first name, and whether a part knows a subject Foyer doesn't.
- **Before: nobody is in `home.people` twice.** `SELECT id, name, subject IS NOT NULL AS signs_in, created_at FROM home.people ORDER BY name` is read by someone who knows them, as two entries for one person needn't have the same
  name. Afterwards someone new could be asked if they're the spare one, and only another adult can make one's own two entries one.
- **Before step 3 goes live: `check-people.sh` says 0 sign-ins not seen since the deploy.** Everyone who signs in has opened Foyer once on step 2 by then, so their lasting id is written down and Prospera's line can be read.
- **After: try one assistant that's connected already.** If its token has another subject than the browser's session for the same `oid`, it's now refused as one from before Foyer was registered afresh, and signing in again won't help. It
  should be the same, as both are for the one registration *(inferred)*.

### Going back a version

Once step 3 is running, **don't start the version before it**:

- **while a claim is waiting for an adult.** That version knows nothing of claims, so whoever said "I'm Sam" simply is Sam: an adult could give them anything, and they could manage the house.
- **once anyone who won't sign in, such as a baby, is in `home.people`.** It matches by first name, so the next person to sign in with that name would become them.

`SELECT (SELECT count(*) FROM home.sign_ins WHERE unconfirmed), (SELECT count(*) FROM home.people WHERE subject IS NULL)` must say 0 and 0. The first is settled by answering "Is this Sam?" in "Needs a look". The second counts
everyone without a sign-in, as that version would match any of them. Otherwise put things right with a newer version, not an older one. Going back when both are 0 loses nothing: people it adds are filled in at the next start.

### The order

Each is one pull request and deploys alone.

1. The new tables and the birth year, filled in and not yet read.
2. `IPeople`; Potager and Tablinum use it.
3. The matching rule, "Who are you?", and moving a sign-in.
4. `IAboutPeople`, removing, merging, and the page that links.
5. Mise.
6. Prospera.
7. The lower of the two decides; the role leaves the cookie.
8. A release later, the unused columns go.

- **All of it can run beside Feeding's work.** Feeding's `person_id` (the `feeding-whose` branch) merges empty, with today's child unlinked, so it waits for none of this. A child added only in Feeding isn't in `home.people`,
  so that doesn't wait either. Linking one, or adding one through the base, comes after step 3, and the page that links is step 4's.
- **Migrations of `home` land one at a time:** `features-base`, then `models`, then step 1's. That one is a commit of its own, so it can be made again on top of theirs, and it uses nothing of theirs.
- **Step 5 isn't deployed in the week Mise switches.** Either may go first.

**Size:** medium; Mise's is the largest. **Risks:** linking the wrong two people, a changed shopping list, being locked out at step 7.
**We'd think again** if Entra's tokens turn out to have no `oid`, or linking takes more than one short sitting.

## Stage 2: guests

- **A guest starts with nothing**, and is never "a member", so every page and method there is today refuses them unchanged.
- **A part lists what it can share**, in `ModuleInfo.Shares`: an id, a title, whether it's about one child, and whether it can also be logged. A page or method opens to guests only by naming one.
- **A share is a method and a page of its own, which never load the rest.** Never an existing page or answer with parts hidden: Feeding's `GetToday` and `ListTimeline` carry medicines, reactions and notes. This holds for every part.
- **One test covers every method and page in every part**, those that name no child included: a guest is refused unless it names a share.
- **Any adult may invite, and give a share** to one person: about whom, and an end date if they like. Guests only look at first; logging is a tick for each guest. It's kept in `home.shares`, and taking it back counts within about a second.
- **First shares:** a child's day in Feeding (below), the week's dinners in Mise, the garden in Potager, and chosen calendars. Prospera can't:
  a test fails if a part that opens only to those let in lists one.
- **"May this person see this child?"** stays in one place, Feeding's `WhoseInterceptor.OneAsync`, which asks the base about the share. No is NOT_FOUND.
- **Live updates:** guests have a group of their own, for the shared kinds only, and are cut off when the share ends. Otherwise "changed" would tell them a dose had been logged.

**Feeding's first share** *(checked by Feeding's session against its code)*
- **In it:** feeds, sleeps and nappies, and the child's name and age. No notes.
- **Never in it:** medicines and doses, reactions, measurements, events, files and export, Lumen, the camera and room, and allergy notes. Nor solids for now: a list of foods can hint at an allergy.
  Any of these would be a separate share, for the owner to decide.
- **Logging has a permission of its own**, not `feeding.log`: add feeds, nappies and sleeps, and change only what you logged yourself. Never medicine.
- **"Logged by" says who, and isn't a record about them.** The server fills it from the sign-in. It never blocks removing someone: the id becomes nothing and the name stays as it was. Feeding builds it, after `feeding-whose`.

| For a guest | |
|---|---|
| Notifications | None, unless a share offers its own and the guest turns them on. |
| Search, "Needs a look", Lumen, `/mcp` | None. |
| The shared calendar | Calendars whose owner chose this guest, in full or as busy. No meals, bills or jobs. |
| Kept on their phone | Nothing, so taking a share back takes all of it. They can't log without a connection. |

**Signing in.** The owner invites the guest in Entra, once, as an outside user of the same directory, with the role `guest`. They use their own Microsoft account, or a code sent by email *(inferred)*. In Foyer an adult gives the name and email and gets
a link that works once, for seven days, and only for a sign-in with that email. From then on they're known by `oid`. An email without the link does nothing.

**What the owner would see**
- People: adults, children, then guests, each with what they can see and until when.
- "Invite a guest": name, email, what they may see, an end date, then a link to send.
- A guest's page: a line for each share (look or log, which child, which calendars) and "Stop sharing".
- "See what they see": Foyer as that guest finds it.

**Size:** medium, about six pull requests. **Risks:** a shared page that shows more than its title says; a child's name in a page's side column.
**We'd think again** if guests want most of a part: they may really be members. **Left out:** groups of guests, public links, guests changing what they didn't log.

## Stage 3: several households

**Brought up to date by [ADR-0028](0028-homes-kept-apart.md)** for homes that don't know each other. Where the two differ, that one holds.

### In the database

- **Two roles.** `foyer_owner` owns the tables, runs migrations and passes by the policies. `foyer_app` does everything else, owns nothing and can't. Every household's table has ARCH-023's column and forced policy.
- **The household is set each time a connection is opened**, in one place that every query goes through, raw SQL too; opening one any other way fails a test. It's cleared on return to the pool, and with none set no rows come back, as measured.
- **What this doesn't stop:** code that can run any SQL can set any household. It catches a forgotten filter, not a break-in.
- **The address says which household is wanted; membership says whether it's theirs.** If not, the page doesn't exist. It's never a field, header or query.
- **Before a household is known**, a function owned by `foyer_owner` answers "which households is this sign-in in?". `households` and `sign_ins` are reached only through a few such functions; memberships have a policy like the rest.
- **The household is in every key.** A foreign key's check passes by the policy, as measured, so each includes the household, as does every unique index. "Set to nothing" must name its one column, or it clears the household too.
  Parts' `person_id` then points at the membership.
- **Tables with one row for the house** (`home.settings`, Feeding's settings, Prospera's assumptions and version) get one for each. `home.parts` splits: what's running is the installation's; what's on is the household's.
- **`home.setting_values` holds both kinds of row**, so it becomes two tables, or it could be on neither list below: what the server's files and whoever runs Foyer say is the installation's, and what a home, a child or a person
  chose is a household's.
  - The household joins its unique index (setting, level, person, subject). A person's rows go by their membership, so someone in two homes may choose differently in each.
  - `home.setting_changes` splits the same way. `home.setting_trials` is the installation's alone.
  - `home.settings_version` gets a row for each household and one for the installation. It's also the lock that makes changes take turns, and one home's shouldn't wait for another's.
  - Rows there are now are the first household's. So is what the server's files say of a home's own settings, and a second begins with what's usual. What the files *fix* holds for every home.
- **Rows put in by migrations** (roast guides, starting plants) are given by each part when a household begins.
- **Prospera's "start again"** makes tables, which `foyer_app` can't. Its copies become rows with a household.

**Every table is on one of two lists:** a household's, or the installation's (push key, heartbeat, migration history) with a reason. A test reads PostgreSQL's catalogue and fails for a table on neither, or a
household's without the column, the forced policy, or the household in its keys.
**The two-household test:** every part fills A and B with the same names, then uses every method and page as B with A's ids. Nothing is found or changed, and no name is "taken".

### Outside the database

| Today | Then |
|---|---|
| Settings in memory, and `Whom` | `Whom` says which household; see below. |
| Settings in the process's configuration | Gone before this (step 10 of `docs/adr/0019`): one process has one configuration. |
| Figures and answers in memory (Prospera, Feeding, Lumen, Mise's queue) | The household is in the key. A test lists what's kept and fails for one without. |
| Live updates | A group for each household. |
| 15 background jobs | One shared loop, a household at a time; one failing doesn't stop the next. |
| Adult or child from the token | Already the membership's, from stage 1. The token then says only who may use Foyer at all. |
| Saved pages and queued changes | Kept apart by the address, below. |
| Push | One key for the installation. Devices belong to a membership, and a notice says which house. |
| Connections, camera, sensors, Coles, model gateway | Each household's own, or absent. What's in `.env` is the first household's. |

**`Whom` gains the household.** Today `default` is "the home", which stops meaning anything with two, and so do a sign-in alone (it may be in both) and a child's id alone.
- A request's household comes from its address, a job's from the shared loop, and a notice's from the membership it's for. `Whom.Asking(context)` can fill it in by itself. `Whom.Home`, `Whom.Person(...)` and `Whom.For(...)` must be given
  it, and the compiler then finds each place that asks. `Whom.Platform` has none.
- **With none said it's refused, never guessed.** Answering with the first household's would show one home another's choice.
- What's in memory is kept by household: the rows, the answers worked out from them, and who signs in by which subject. `SettingsWatch` asks for all the versions in one question, and reads only the homes that changed.
- The limits on requests and whatever else is the platform's are asked for without one, as now.
- Nothing of this is built, and one home needs none of it.

**An address for each household.** *(Given up in January 2027: there's one address, and the home is in the sign-in. [ADR-0028](0028-homes-kept-apart.md), section 1.)* The browser keeps saved pages, the queue, cookies and the installed app apart by address, with no code of ours. A piece in the path instead would touch hundreds of pages, which write
their full addresses. Each address needs DNS, a certificate and a line in Entra. Certificates are listed publicly, so it's a plain word, not a surname.

**Sharing across households** is being a guest there. Home shows "Also: the other house", which opens its address. Later a card or calendar may show in one's own Home, read as that guest and never copied.

**Leaving.** A person's membership ends; their other households aren't touched. A household takes a file of everything, is closed for 30 days, then deleted from every table. Backups hold it until they're replaced. Restoring one
household means copying its rows from a backup restored beside the live database: a script to write and rehearse.

**What the server's owner can see:** everything, in any design: the database, the keys, and any backup that isn't encrypted. A second family should be told before they begin.

**Size:** large: about 155 tables, 150 foreign keys and everything above, in one stretch with other work paused. **Risks:** what's kept in memory, more than the database; the migration; one household's bad day being both's.
**We'd think again** if the second family would rather not have their records on this server, or little would be shared: a second Foyer is then simpler. Lookups going from 0.16 to 0.28 ms isn't a reason.
**Left out:** signing up by oneself, billing, a screen to run all households.

## Settled

28 December 2026.

1. **May a guest log things for a child?** Guests only look at first. Adding feeds, nappies and sleeps is a tick for each guest; never medicine.
2. **Who may invite a guest?** Any adult. Adding them at the sign-in provider is for whoever runs it.
3. **Is someone's own word enough when they pick their name at first sign-in?** Yes, with the adults told.
4. **May another household's records be on this server?** Only if that household agrees. Stage 3 is planned after stage 2.
