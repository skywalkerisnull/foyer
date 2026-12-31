# Bank feeds

30 December 2026. Prospera can read payments through a company that has them from the banks. The provider is behind an interface, so it can be changed for another, and
it is set up on Prospera's own pages.

**State:** read and agreed for Foyer on 30 December 2026, with the changes that are in it now. How often a fetch waits is to be measured and seen before this is merged. Why it's Prospera's own is in [ADR-0005](../../adr/0005-bank-feeds-are-prosperas.md).

## In short

Somebody adds a connection to a company that reads banks for people, types its key, and says which account at the bank is which here. The first fetch of each account is shown before it's saved. After that Prospera fetches once a day by
itself, and stops to ask only when it isn't sure. It never moves money. It's off until somebody adds a connection.

**What a fetch brings becomes an import**, like a file. The planner, the possible repeats, the balance check, linking transfers, rules, the list of imports and taking one out again are those that files have. There's no second way in.

## 1. The interface

`Feeds/IBankFeedProvider`. Only `Feeds/Providers/BankSync` knows anything of BankSync. A new provider is a folder and a line in the module: no page, table or proto.

| Member | What it is |
| --- | --- |
| `Info` | Id, name, the fields a person types (label, help, secret or not), what's said before connecting with links, where its own site is, how far apart its calls must be |
| `Wrong(values)` | What's wrong with what was typed, by field, before anything is sent |
| `TestAsync` | Whether the key works, whether it can do more than read, and what its limit is counted by |
| `ListBanksAsync` | The banks somebody approved, each with its accounts, or with what's wrong with that one bank |
| `ReadAsync(account, from, to)` | The settled payments of those days, all of them or marked as not all |
| `BalancesAsync(accounts)` | What the bank says each comes to, and when; an account is left out when nobody says |

Results are Prospera's own types: whole cents with money in positive, `DateOnly`, last four digits, a kind. What's wrong is a `FeedException` with a `FeedTrouble`, perhaps when to try again, perhaps an address to put it right at. It has no
words of the provider's, because those could quote an account.

| `FeedTrouble` | Then |
| --- | --- |
| `TryLater` | Tried again quietly, not before the time it gave; the page says so |
| `KeyRefused`, `KeyTooWeak`, `ApprovalNeeded` | Needs a person: "Needs a look", and nothing is tried until one has been |
| `AccountGone` | That account needs matching again; the others go on |
| `NotSupported` | The page says that this provider doesn't give it |
| `NotUnderstood` | An answer that isn't as documented. Nothing of it is used. Tried again the next day, and said on the page |

**Does it fit another one?** BankSync was built first, with a stand-in of other habits in the unit tests. Then Redbark was, as a second real one, and neither the interface, the tables nor what fetches had to change for it. How it fits:

| Redbark | Here |
| --- | --- |
| Bearer key and a version header it requires | Inside the provider. The version isn't typed by anyone |
| Whole cents and `direction` | The provider gives signed cents |
| The account is a parameter; newest first; `next_page_url` | `ReadAsync` gives all the pages, in any order. A next page is followed only on the provider's own https host |
| 5,000 rows at most, said in a header | The provider asks for each half of the days instead. Never cut off without a word |
| Pending is asked for apart, and ids change on posting | It isn't asked for |
| Consents are objects of their own with `expires_at` | `FeedBank.ApprovedUntil`, so that "approve again" can be said two weeks ahead. BankSync doesn't say, so there it's null |
| Balances of up to 100 accounts at once, `freshness` | `BalancesAsync` takes them all; `FeedBalance.AsOf` |

One set of tests holds all three, the stand-in too, to the same promises. What two providers' clients have in common is beside their folders: `ProviderClient` (only `GET`, no redirect, the pace, what each failure means), `ProviderJson` and `ProviderRows`.

**And Fiskil itself?** It's the company that BankSync and Redbark read banks through. Not built, and the interface isn't widened for it now. From its public pages on 30 December 2026, this is what would have to be added:

| Fiskil | What it would need here |
| --- | --- |
| The yes at the bank starts from our own page: the server makes an auth session, which expires, and the person goes on to Fiskil and the bank, and comes back | A new step in the interface, "begin an approval", with the address to go to and an address of ours to come back to. The redirect way fits; their Link script, from another origin, is refused by our Content-Security-Policy. Coming back proves nothing: the consents are asked for afterwards |
| An "end user" for each person, whose id goes with every request, and who can have an e-mail address, a name and a phone number | A place to keep that id for each person who approves a bank, on the bank and not on the connection. No name or address needs to be sent as far as the pages show; to be checked |
| New data is announced by webhooks, signed with HMAC, and they ask not to poll | An address that Fiskil can reach from outside, open without a sign-in and checked by its signature, and a round that is made due by it. That is Foyer's to agree to. Where nothing may come in from outside: one look a day at `data-freshness`, which has to be asked about |
| `client_id` and `client_secret`, changed for a token that is good for 15 minutes, with a `POST` | Fits: two fields, and the token stays inside the provider. The client's rule of only `GET` would have this one exception, and those for end users and sessions |
| Consents last 12 months at most, and can be listed and ended | `ApprovedUntil` fits. Ending one when a connection is removed would be a new member |
| Posted and execution times, not days | The provider would have to turn a time into the bank's day, which nothing here does and which can be a day out. The biggest risk to matching |
| 100 requests a minute; one new refresh a day for each end user | `BetweenCalls` and `Retry-After` fit |
| Loan rates | It may have what BankSync hasn't: it has data on banking products. The pages read here don't show an account's own rate, so that has to be asked. It would be a new kind of answer, beside payments and balances |
| A$0 a month and A$3 for each active consent, one for each bank and login | For three, say, A$9 against BankSync's A$10. The agreement is one for businesses that build an app, so whether a household can have one has to be asked |

## 2. BankSync, and calls outside

Built from its public documentation of December 2026, without an account. What that doesn't say is in "What only a real key will show".

- `https://api.banksync.io/v1` with `X-API-Key`. Only `GET`: there's no code for anything else. `whoami` tests a key: without `banks:read` it's refused, and with any scope that isn't for reading the page says to make a lesser one.
- **The client** is a named `HttpClient` on `Foyer.SafeHttp.CreateHandler()`. Redirects are off, because .NET keeps a header of our own on one, and the key would go along. No cookies. One minute for a call, 16 MB for an answer once it's unpacked.
- **Nothing in logs or traces.** The client's loggers are removed, and with `ActivityHeadersPropagator` null no trace has its address, which holds the provider's ids. A `FeedException` has no inner exception and no text from outside.
- **Pace.** Ten calls a minute for a BankSync workspace, counted over any 60 seconds, refused ones too. A turn is reserved in the database before each call, seven seconds apart, so a restart or a second server can't go faster. Two
  connections with keys of one workspace share a turn. `Retry-After` moves the next turn. Three banks with ten accounts, say, take about three minutes a day.
- **A turn that is more than 90 seconds away isn't waited for.** The round goes on to the next connection and this one is due again when its provider said: one that says "tomorrow" holds up no other.
- **Nothing goes on for ever.** At most 20,000 payments and 64 halvings of the days in one read, 100 banks and 1,000 accounts in a list. More isn't understood, and nothing of it is used.
- **Pages** go on until there's no more. A page asked for twice, or "more" without saying where, is `NotUnderstood`; a pagination that has to start again starts again once. A range that's too large is halved, down to a day.
- **`reconnectUrl`** becomes a link only with https, on banksync.io or under it, with no user name or other port. Otherwise the link is BankSync's own front page.
- **Amounts** are read as decimals. One that isn't whole cents, or isn't Australian dollars, can't be read; it's counted, and a fetch with one waits for a person.
- **Dates** are the ten characters of the bank's own day. They're never made from an instant, so nothing shifts them. Anything else in `date` can't be read. `authorizedDate` isn't used.
- **Words** are `originalDescription`, else `description`: nearer what a file has. Account numbers are taken out as they are from files. BankSync's own categories aren't used: they're a company's guess, and your rules sort.

### Redbark

Built from its public documentation of December 2026 too, without an account. In `Feeds/Providers/Redbark`; all that's said above of calls outside holds for it as well.

- `https://api.redbark.com/v2` with a bearer key and `Redbark-Version: 2026-10-01.wattle`, a constant in `RedbarkClient`. **The key needs `connections:read` and `data:read`.** `me` tests it, and says on what plan it is; that has the person's name and e-mail only with `account:read`,
  which isn't asked for, and nothing but the scopes and the plan's API is read. A key with any other scope is taken, and the page says to make a lesser one.
- **Amounts** are whole cents with a sign, and `direction` says it again. When they differ it's asked about, as with BankSync. Not Australian dollars, or a status that isn't `posted`: can't be read. Pending ones are asked for apart (section 6a).
- **Days** are `date`, the day of the purchase by the time zone set at Redbark, so what's said before connecting asks to set that. `from` and `to` are always both given.
- **Approval** is known: `ApprovedUntil`, and "approve again" is said two weeks ahead. When it ends, Redbark deletes the connection and its accounts, and approving again makes new ones with new ids. Matching those to the same accounts here carries on from `covered_to`.
- An account whose first payments are still arriving isn't listed until they're there, since it would look whole. One that the bank stopped giving is gone.
- **Balances** of all accounts at once, with the time of each. One from a copy of unknown age has none.
- No webhooks: Foyer would need an address that's open to them, and corrections aren't sent there.
- **Two people on one plan:** its terms are for "your personal accounts", each "your own or one you are authorised to share", and forbid sharing a key with "any other person". Its dearer plan has a household where each signs in. So whether both adults' logins may be on one plan has to be asked.

### The bank's notes

A home loan's rate comes from rows of no money: "PLEASE NOTE FROM 01 DEC 2026 YOUR DEBIT INTEREST RATE IS 5.25%" (`BankNotes`). For every provider:

- They're payments like any other: never dropped or unreadable for being $0. One without an id is known by its day and words, and so are several under one id.
- Where a provider has more than one field of words, the one that `BankNotes` can read is kept, or two together; otherwise all of them. BankSync: `originalDescription`, `description`. Redbark: `description`, `extended_description`, `reference`.
- $0 looks like every other $0, so a note is here already only when it says the same within six days, and is otherwise new. Nobody is asked, it never makes a fetch wait, and it says nothing of signs or of which account it is.
- Once saved they're read as those of a file are: the loan's page offers the rate and the offsets.

## 3. What is kept

| Table | What |
| --- | --- |
| `feed_connections` | Provider, name, `added_by`, what was typed (one encrypted lot), on, paused or needing a person, what's wrong, when it last answered |
| `feed_banks` | A bank somebody approved there: the provider's id for it, kept the same way, its name, what's wrong, until when it's approved |
| `feed_accounts` | An account at a bank: the provider's id for it, protected as the key is, with a keyed print to know it by; names, last four, kind; the Prospera account it was matched to, or left out; which way round its amounts and balance are, once known; `covered_to`, and when that was last settled; prints of the unreadable ones somebody went on without; when it first answered with nothing; whether the next fetch is to be shown; the bank's balance, and since when it differs |
| `feed_ids` | The ids a feed has for a payment that's here, and the import that gave each; the bank's day and amount and a keyed print of its words; and how the bank wrote it, when a person said that it was the payment here |
| `feed_left_out` | A payment a person took out or left out, by Prospera account, so that no fetch brings it back: every id it had, as one payment, with the bank's day, amount and a keyed print of its words. It outlives the connection |
| `feed_pending` | What the bank has and hasn't settled for an account, as it said last: the day, the amount as it signs it, the words, and the id where there is one. `feed_accounts.pending_read_at` is when that was read. See section 6a |
| `feed_turns` | When a connection is next due and who has claimed it |
| `feed_paces` | When the next call may be made, by the provider's limit |
| `imports.feed_account_id` | On an import that a feed made; null when its connection has gone |

- **`feed_turns` and `feed_paces` don't move the household's version** (`HouseholdVersion.LeftOut`), or nothing would stay remembered on a day of fetching. No answer that's remembered reads them.
- **One feed for each Prospera account**: a unique index, not only a check.
- **Who:** the only new column that names a person is `prospera.feed_connections.added_by`. It holds Prospera's own person (`prospera.people`), like `imports.created_by`, and is emptied when they go. Making two of Foyer's people one doesn't touch those.
- **The key.** Protected with Data Protection under a purpose of its own ("Prospera.FeedKey"), bound to its connection, so a row copied onto another opens nothing. No method gives it back. If Foyer's keys are gone, it reads as "needs a person":
  "Type the key again". Never an error page.
- **Start again** takes everything. The copy it keeps has the connections without their keys: putting it back asks for them again, as with agreements to assistants.
- **Removing a connection** deletes its row, and with it the key, the matches and the turns. The payments, their imports and what was left out stay. The page also says how to end the yes at the bank, which Prospera can't do.

## 4. The same payment twice

The biggest risk. A payment that's in a file and in the feed has another id, other words and perhaps another day in each, and nobody is there at six in the morning to tick a box. So:

> **A fetch saves by itself only when every row in it is certain. Otherwise all of that account's fetch waits, and nothing of it is saved.** A payment missing for a day is seen and mended. A payment that's there twice is not.

**What the planner does already.** An id decides first. Then the same day, amount and words. Then the same amount within some days is a possible repeat, each payment here answering for one row at most: two coffees at one price are two. The
file's balance settles possible repeats when it fits only one way.

**What's new, for an account that a feed goes to:**

1. **Six days, not three.** Between a file and a feed, either way round, a possible repeat is looked for six days apart (the household's setting, when that's more). Banks give the day of the purchase in one and of its posting in the
   other. One further off than the usual days is never settled by a balance: a person says. It was seven at first, and then each weekly
   payment was taken for the week before's.
2. **Ids of a feed are kept apart** from a file's, in `feed_ids`: `banksync.1:` and an HMAC with the key that account numbers are kept by, since some providers make their ids of an account number. The 1 is that key's number. A fetch goes by those only, and a file by its own only (`transactions.bank_id`). So to a fetch, what came from a file has no id yet, whatever the file gave it, and the
   other way round: the same day, amount and words are then the same payment, and only other words or another day leave a doubt.
3. **A match gives the id.** When a fetched row is found to be a payment that's here, by the planner, by the balance or by a person, that payment takes the feed's id, beside its own if a file gave one. From then on it's certain, whatever the words and the day.
   Undoing the import that matched it takes that id off again, and only that one: `feed_ids` says which import gave it. A later file gives its own id to a fetched payment in the same way (`import_given_ids`).
4. **Ids that changed.** After approving again, a provider may give new ids to everything. A payment whose id came from this provider, on a day that was fetched in full, and which the answer no longer has, counts as if it had none: with the same day,
   amount and words it's the same, and takes the new id as well. Where the words changed too, it's a possible repeat.
5. **As many of one amount are counted, not only the nearest day.** A coffee a day, which the file has by the day it was posted and the feed by the day it was bought, looks the same on every day but the last two, and those two seem new. So
   where a row seems new, others of its amount are moved along to transactions within the six days: if that leaves one for it, it's a possible repeat. This holds for a file on an account that a feed goes to as well.
6. **What a fetch once passed over stays passed over.** When a whole fetch had a day in it and nothing that was a payment there from a file, a payment that turns up later with the same day, amount and words is probably another one. It's asked about.
7. **What a person says is remembered**: that two are the same by the id, as above, and that they aren't by the new payment's own id. So it's asked once.

**The feed after a file.** The first fetch begins 14 days before the account's last payment, not at the beginning: enough to see how the two write the same thing, and few enough to look through. For an account that's new here, or has no payments, matching says how far back it goes before anything is
fetched: "From 1 October 2026", which can be changed, to two years at most. It's always shown, with both wordings side by side.

**A file after the feed**, imported over days that were fetched. The same rules the other way round: words that are the same are passed over, others within six days are possible repeats, which the file's balance settles or a person does. The page says
first: "These days are here from BankSync already." A file still brings what's older.

**Two equal purchases on one day.** The file has one, since it was made at noon; the feed has both. The one is matched, and the second is new. Where the words differ, one is a possible repeat and the other new, so the fetch waits, unless the balance settles it.

**When a fetch waits:** a possible repeat that no balance settles; a row that can't be read; the same id with another amount; an answer that isn't all; a new payment dated more than a week before what was already fetched in full; most of the rows
being in another account; signs that aren't known or turn round; a payment that says both that money came in and that it went out; one that looks like what somebody left out or deleted, under
another id; something that somebody brought back. A waiting fetch is an import draft, on the page that files have. The next day's takes its place, so there's never more than one, and "Needs a look" has one line for it.

**The next day's fetch comes while somebody is answering.** What they had ticked is kept by the payment's id and is ticked in the new one too. Confirming the one that was replaced saves nothing: "There's a newer one now", with a link to it. A draft that a feed
made isn't dropped after the hours that an uploaded file is; it goes when it's replaced, answered, or its connection is removed.

**What the bank stops showing.** Nothing is deleted. But when a whole answer has a day in it, and lacks a payment of that day which this feed gave, and no row counts as it by rule 4, the feed's page says "The bank no longer shows this one" beside the balance: that may be
why the two differ. A person decides.

**A short answer isn't believed at once.** A provider that has lost its way answers with less, or nothing, and says that all is well. An answer with nothing at all, for an account that had payments lately, changes nothing the first day. One that lacks what the bank had before, under any id,
doesn't move `covered_to` that day, and doesn't drop a fetch that waits with what it lacks. If it's the same the next day, it's so.

**Nor is a long leap.** A provider can be some days behind and still give a fresh balance. After a long stop its answer would move `covered_to` over days that it hasn't yet, and the next fetch would begin after them. So when `covered_to` would move on by more than the 21 days that a fetch looks back,
it doesn't that day (`leap_on`), and the next fetch begins where this one did. Another day's answer that says so too is believed. For the 30 days after such a leap (`stop_from`, `stop_until`) every fetch begins there too, since a company can be weeks behind on the second day as well. A payment that turns up that late is always looked at first.

**While the bank's balance differs** a fetch begins 21 days before the last day they agreed on (`agreed_to`), 90 days back at most, since what makes them differ is from after that. Where the bank counts pending payments the two may never agree, which is why there's an end to it. Both cost a page or two more for each
account a day (Redbark gives 100 payments a page), within the same pace. The account's page says from when it looks, and that nothing can check the payments where there's no balance.

**When the keys are lost** (the Data Protection keys, without which the HMAC key can't be opened) a new HMAC key is made, and every print is another one. The provider's accounts are then listed as new ones, each offered as carrying on from the account whose last four digits or name it has. Nothing is fetched into an account until a
person matches it, and that first fetch is looked at. What the old key made reads as another provider's, so payments that are here are found by day, amount and words, and what was left out comes without a tick. Nothing is saved twice without a person having ticked it.

**Taking out.** Removing an import that a feed made pauses that account: "You took out what was fetched on 3 January." That's so for whichever feed goes to the account now, also when an older connection's import is removed. Starting it again shows the first fetch again, from where it
first began or earlier. When nothing is left that was read by it, which way round the figures are is worked out or asked again. Before anything is saved it can be turned round on the fetch's page; after that the API refuses it, and the account's page says to take out every fetch first.

**One payment at a time.** One that a feed brought can be deleted by itself, unlike one from a file, which would come again with the file. It goes to `feed_left_out`, as does one that was left out when a fetch was looked at, and isn't fetched again; the account's page lists them with "Bring back", and
the fetch it comes back with is always shown first. The page also lists what a person took for a payment that was here, with "It's another payment", which puts it in, into the import that found it. So a wrong tick either way is mended without taking the whole fetch out.

**Dying half way.** An account's fetch is read whole, then planned and saved in one transaction with `covered_to` and the balance. Until that's done nothing is there, and it's read again.

**From one provider to another, or to new accounts at the same.** An account here has one feed. Matching another to it lets the old one go, and the new one carries on from `covered_to`: its first fetch begins 21 days before that and is looked at, with the payments that are here found by day, amount and words. What was left out by
hand comes without a tick, by its amount within six days, and stays left out under its new id unless somebody ticks it. From the same provider it's known by the bank's own day, amount and words, whatever the payment was called here.

**A wrong match** is put right by removing what it brought and matching again. Matching is refused where it would leave payments behind in the wrong account without saying so.

**Only settled payments** are saved. A row must say that it isn't pending; one that says nothing can't be read. When it's posted it comes with its own id, and there's nothing here to join it to. Those on their way are kept apart (section 6a).

**How often it waits is measured, not assumed** (`FeedMeasureTests`; `FEED_HOUSEHOLDS=300` takes about half a minute). Invented households with ordinary habits: daily coffees at one price, fares, equal weekly transfers, a file up to the day the feed starts, another brought in later by half of them,
payments posted one to five days late, some typed in by hand, some approved again with new ids; banks that give the day of the purchase or of posting, with a balance, without one, or with one that has pending payments in it. Rules 5 and 6 are from it: without them it found payments saved twice, and
some passed over. On 30 December 2026, for 400 households that no rule was made with (274,193 payments, four months):

| | Fetches that waited |
| --- | --- |
| Week 1, after the first | 10.9% |
| Weeks 2 to 4 | 1.8% |
| After that | 0.7%: 205 of 5,200 weeks of an account had one, 40 more than one |
| Saved twice, or passed over, without a word | None |

After the first month nearly all of them are payments that somebody typed in before the bank had them, on an account whose bank gives no balance or one with pending payments in it. That's a real question, asked once.

The same households, with a person who answers one row in ten the wrong way round (31,951 answers; 2,971 let in one that was here, 161 kept out one that wasn't). Counted by the payment itself, which the invented households know, and not by its amount, so that one there twice and another missing don't cancel out:

| | There twice | Missing |
| --- | --- | --- |
| Before anything is put right | 2,856 | 45 |
| After deleting single payments and "It's another payment", and three more fetches | 0 | 0 |

## 5. Balances and signs

The bank's balance is held against Prospera's, never written into it, and no payment is ever made up to close a gap. For an account that's new here the opening is worked back from the latest balance, as with a file; nobody is asked for one.

- **They differ:** the account and the feed's page say "The bank says $1,204.10. Prospera has $1,189.10." One day apart is usual, since pending payments and late posting do it. "Needs a look" has it only after three fetches running over three days.
- **Which way round.** What's documented is a signed amount, so on an everyday or savings account money in is above nothing, and nobody is asked unless a payment that's here says the opposite. What it means on a card or a loan isn't documented, and it's one when either the account here or the bank's own kind says so. There Prospera finds out on the first fetch: three or more payments that are here already, all the same way round, settle the amounts. The balance is settled when it fits one way and not the other. For anything else it asks, in the
  bank's figures: "The bank says 412,000.00. Is that what you owe?" and "Is this one money you spent?" Until both are settled nothing is saved. Where the credit and debit amounts say the opposite of the signed one, it's asked whatever the account.

**One tap puts a wrong opening right.** The first balance can have payments in it that aren't listed yet, or lack some that are, and then the opening worked back from it is out by them. Nobody works that out by hand: the feed's page has "Use the bank's $1,204.10", which corrects the
opening by what the two differ by, as "Correct the balance" does, with both openings in the account's changes. It's there only once they have differed by the same amount for three fetches over three days (`same_cents`, `same_since`, `same_count`): an opening that is out differs steadily, and payments on their way change from day to day. It isn't while a fetch waits, after one that wasn't whole, where somebody went on
without payments that couldn't be read, or where a finished reconciliation agrees, since then the opening is right: the page says which. The form holds to the same rule. A correction starts the count of days anew. Beside the button the page names a payment that the
bank no longer shows or that was left out when it is just the difference. It never happens by itself: a payment the bank never listed leaves the same steady difference as a wrong opening, on every later day too, so nothing
here can tell them apart. BankSync's `amount` is documented as the ledger balance, beside `availableBalance`; Redbark's `current` stands beside `available`, but whether it can have pending payments in it isn't said. Those two, `amount` and `current`, are the ones used.

**A closing balance for savings rates.** `imports.bank_balance_cents` and `bank_balance_on` hold what a bank says an account held when a day was over, from a file or a feed, and `BankBalances` alone reads them. A feed's balance is as of a moment. It counts as the closing one
of the day before only when the bank says when it is from, the fetch was all there was and has no payment dated that day or later, and which way round it is written is known; it is kept that way round. Otherwise the import has none. The next fetch without news gives it to the
latest import that lacks one, since a day without news makes no import. `feed_accounts.balance_cents` stays: it is the latest figure at any time of the day, for saying whether the two differ.

## 6. How far the records go

`AccountRecords`, which "records end on", the forecast and `MissingDays` go by, counts from the latest payment. With a feed a quiet week is known to be quiet, so it counts from the later of that and `covered_to`.

- `covered_to` moves only when a fetch that is all there was saved, or had nothing new. Never when one waits, fails, is paused, or needs a person. A feed that stopped ages as before, from the day it stopped.
- It moves only when the fetch began on the day after it or before. One that left days out between them can't say anything of those.
- It's never today: the last day fetched, less one, since a day isn't over and banks here are read once a day.
- **A provider can go on answering with old figures.** With a time on its balance, `covered_to` goes no further than that. Without one, it goes no further than seven days after something last moved in any account of that bank.
- Taking out an import empties it. Removing the connection takes it away.

## 6a. Payments on their way

They are shown, with two balances, settled and with what is pending, so a decision can go by either.

**What the documents say.** BankSync marks a row `pending: true` in the same answer, and says that not every connection has them. Redbark gives them only with `include_pending=true`, reads the two apart, and refuses with `transaction_search_incomplete` when it can't put them together; it says too that an id, an amount
and the words can change when a payment settles, and that nothing links the two. **Whether the bank's balance has them in it isn't said by either.** BankSync calls `amount` the "Ledger balance", and `availableBalance` "Available to spend"; a ledger balance is commonly the settled one, but the page doesn't define it.
Redbark has `current` and `available` without a word of what either counts. So nothing here takes one or the other for granted.

- **They are no transactions.** A table of their own, which only `PendingPayments` reads. Never an import, a possible repeat, a category, a transfer, a bill's payment or a search result, and not in balances, budgets, forecasts, money flow, reconciling, exports, assistants or notices.
- **The settled payments are read as before.** BankSync's pending ones come from the rows that were passed over. Redbark is asked for them once every settled payment of the connection is saved, for the last 30 days, as a hotel can hold money for weeks. When that fails the connection has no trouble for it, and its next turn is when it was.
- **A whole answer replaces the list.** One that failed, was partial or had a pending row that can't be read leaves the list there was, with its own time. The list goes at once when the connection is paused or removed, the account is matched to another or left out, a fetch is taken out, or Prospera starts again; a kept copy has none.
- **The same payment in both** is left out only where a settled one plainly is it: the same id, or the same amount and words, from its day to six days after. Each settled one answers for one. A payment with the same amount within six days either way, in other words or typed in by hand, may be the same: the pending one is
  shown, counts, and the page says "May count $45.00 twice". A settled one is never hidden.
- **The second balance** is ours, settled, with the ones shown, and never the bank's figure. `PendingPayments` alone works it out. There is one only when the pending and the settled payments are of one moment and both whole, since the wrong one is worse than none for somebody who decides by it:

| | The list | The second balance |
| --- | --- | --- |
| Read today or yesterday, with the settled ones | shown with its time | shown |
| Read before yesterday: at least one day's turn was missed, and most of it has settled | not shown; the page says when it was read | none |
| The settled ones were read since, and the pending ones couldn't be | shown with its time | none: it would count some twice and lack others |
| A fetch waits to be looked through | shown | none: its settled payments aren't in our balance |
| It isn't known which way round the bank writes amounts | shown, without a sign, and says so | none |
| The settled ones aren't known to be whole up to lately: neither they nor a pending one are from the last four days | shown | none |
| Somebody went on without settled payments that couldn't be read, so our balance lacks them | shown | none |

- **Where.** Activity's transactions, above the settled ones, on the first page of everything, of an account's or of a person's. With words, a category, days or a search the list is of transactions, and these are none, so they aren't there. Counts, pages and totals of the list leave them out. The account's page has
  the list and both balances; the Accounts list has both balances. **Totals over several accounts are the settled ones**, and say so where an account under them has a second: some accounts have a list and some don't, so a total after pending would claim too much.
- **None from a bank**, or an empty list: the page says nothing at all.
- **When our balance with them is exactly the bank's** and the settled one isn't, that bank most likely counts them. The feed's page says "$20.00 is pending, which is just what they differ by", Needs a look and the account's page say nothing of a difference, and the opening can't be corrected. That is worked out each time it is
  read. What is compared and stored after a fetch is as before, and it isn't a closing balance.
- **Who:** the same as the transactions. `ListPendingPayments` isn't marked for assistants.
- **`feed_pending` moves the household's version**, since Needs a look goes by it through that difference and its count is remembered. Leaving it out would save nothing: every fetch writes the account at the bank, and has moved the version a moment before.
- **A setting**: `prospera.show_pending`, "Show pending payments", on as usual. Off, there is no list and no second balance, Redbark isn't asked, and the next fetch deletes what there was.

**What it can't tell:**

- A second identical purchase on the same day as a settled one is taken for that one, and isn't shown until it settles.
- A hold whose amount changes when it settles, or a payment typed in with another amount, counts twice without a word: nothing says that the two are one.
- At Redbark the settled and the pending payments are two questions. One that settles between them is in neither until the next fetch.
- Pending amounts are taken to be signed as the settled ones are, which no document says. The first list has to be compared with the bank's own app, a card's above all.

## 7. Once a day

`FeedWorker`, every five minutes, sees whose turn it is. A connection is due at the time the home chose (6:00 usually, by the home's zone), plus up to 20 minutes of its own so that several don't go at once.

- **Away from the small hours**, when backups are usually made: the setting goes from 4:00 to 22:00, and what is late, after a restart, waits while it's between 2:00 and 4:00.
- **Claimed.** One statement takes a connection that's due for ten minutes, with a mark of the round's own, and renews it before each account. Two servers can't both have it, and one that died gives it up. Saving checks the mark inside its transaction, so a round that
  lost its claim saves nothing.
- **Fetch now** makes it due and goes the same way. Not more often than every six hours for one account: the provider has nothing newer.
- **Later fetches look back 21 days from `covered_to`**, for what was posted late or put right. Not from today: after a stop of 40 days, for whatever reason, the next fetch begins before the stop and nothing in between is passed over.
- **Trying again** after 15 minutes, an hour, then three, then the next day, and never before what the provider said.
- Pausing, removing or typing the key again takes the connection from a round that is running: it makes no further call and writes nothing more.
- Paused with Prospera turned off, as its other rounds are.

**A setting**: `prospera.feeds_at`, "Fetch from banks at". A change moves each connection's next ordinary turn (`FeedTimes.Due`): the page works it out at once, and the next round, within five minutes, books it. A module isn't told of a setting's change, so the round holds what is booked against the time there is now. A turn that is
due, being asked, paused, or waiting after a round without an answer stays. None moves to a later day than it was booked for, which would pass over a day: that one stays, and the one after follows the new time. The look-back, the seven days, the pace and when a fetch waits are protections, not settings (Foyer's ADR-0019).

## 8. Pages

`/prospera/bank-feeds`, "Bank feeds", in Activity beside Import, and in search. Looking needs `prospera`, and everything that changes something `prospera.change`, which no assistant can be given. Panels for the forms.

- **The page.** Nothing yet: what it is for, and "Add a connection". Otherwise each connection: its name, "Last fetched today at 6:04 am. Next tomorrow at 6:04 am.", or what's wrong with one button for it, and its accounts by bank, each with the account here, how far it goes and any difference.
  A connection's menu has Fetch now, Pause, Type the key again and Remove. Only a page that is opened again shows a fetch that has ended since: it says so while one goes on.
- **Add a connection** (`/add`). Choose a provider, when there's more than one. Then what's said before connecting, which is the provider's own (`Info.Before`), then its fields. Saving tests the key first; one that's refused isn't kept, and is never put back in its box.
- **Before connecting**, for BankSync: your yes at the bank goes to BankSync and not to Foyer; it sees the names, numbers, balances and payments of the accounts you choose, and can't move money or see your password; it says that it doesn't keep
  all of it but may keep some for support, security, backups and the law; it costs A$10 a month for up to five bank logins, and the cheaper plan can't be read by Prospera. Then: "Read on 30 December 2026. BankSync may have changed them since", with links to its prices, privacy, security and the page on consent.
- **Matching** is on the page itself. An account that's recognised has one button, "Yes, it's Everyday", and says why, and how far back its first fetch goes. When another feed goes into that account now, the button is "Carry on here", and it says that the other stops. "Choose" opens the rest
  (`/accounts/{id}/match`): another account, another first day, a new account (`/accounts/{id}/new`) or leave it out.
- **An account at a bank** (`/accounts/{id}`): its last fetches, a difference in the balance, what the bank no longer shows, and what somebody left out, each with "Bring back".
- **The first fetch** is the import page that there is, with the question about signs above it when there's one. The rows aren't shown until that's answered. A fetch that waits is on Bank feeds and in Needs a look, not among the files on Import.
- **The record of changes** has what was done to a connection: added, key typed again, paused, matched, left out, started again, brought back and removed. A payment that's deleted, or put in as another one, is there as any payment is. Never a key.

**Needs a look** has: "A bank feed needs its key again", "A bank needs your yes again", "Your yes to a bank ends on 3 Jan 2027" from two weeks before, "Payments fetched for Everyday wait for you", and "Everyday differs from its bank's balance" once three fetches and three days running have said so.
It names Prospera's account at most: never a key, a number, what the connection was called or anything the provider said, since an assistant may be shown the list.

**Children and signed out:** Prospera is closed to both, and every new page, form and method is in the tests for it (`PermissionTests`, `AccessTests`). No method is marked `[AssistantMayRead]`.

**For Foyer to link to:** `/prospera/bank-feeds`, permission `prospera` to see it (adults only; `NoChildren`), `prospera.change` to add. Nothing in `Foyer.Host` or `Foyer.Shared` changes for this.

## Tested hardest

The same payment from file then feed, and feed then file, with other words, ids and days, with and without a balance; two equal purchases; new ids for everything; a coffee a day with other days in each; a posted row with a new date; taking a fetch out and fetching again; dying between reading
and saving; losing a claim; a wrong match; a card and a loan with either sign; a feed that stops, and one that goes on answering with old figures. Tests never contact BankSync or a bank.

## What only a real key will show

- Which way round amounts and balances are on cards and loans. Asked for on the first fetch.
- Whether a home loan's payments come at all. Loan details don't, in Australia.
- Whether the banks send rows of $0 at all. A loan's rate comes from those. If they don't, the interest check still works out the rate from the charge.
- What Redbark calls money in: only `debit` is in its documentation, and `credit` is taken for the other. Anything else can't be read.
- Whether each bank gives payments on their way, and whether its balance has them in it.
- Whether ids stay the same, above all after approving again.
- How each bank's words differ from its files, and whether `date` is the day of the purchase or of posting.
- Whether each date is always just a day. If not, nothing is saved and the page says so.
- What a key on a plan without the API gets: a 403 is taken as "this key can't read banks".

## The kind a feed says a payment is

A provider may give its own word for the kind of payment. It is kept as it last gave it, beside the feed's id for the payment (`feed_ids.bank_category`), so it goes when the import is undone and when Prospera is started again.
`ProviderCategories` has the words that mean one of the starting categories, and finds the household's by its name. A payment with no category that no rule sorts then shows it, with one tap to accept.

- It is only a suggestion. Nothing counts it, and accepting it is a person's choice of category like any other.
- A word that fits two categories, that isn't known, or whose category was renamed or archived suggests nothing. Money in is only ever suggested as income: a refund could be of anything.
- The setting `prospera.suggest_categories` turns it off for the home.
- An assistant isn't told of it.
