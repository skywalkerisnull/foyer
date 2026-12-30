# Passed straight through

## Why

Someone may pay into a joint account and the same amount go straight out again, perhaps the same day: money for a bill that is paid from there. Counted as they stand, the first is income and the second
spending, so both are too high, and each asks for a category. The two are one thing, "Passed straight through", and a person zeroes them out. ("Set aside" is for envelopes.) It is neither income nor spending anywhere, and has no category. Both transactions stay in the
account's list and no balance changes.

## How it is kept

As an ordinary link: one `transfer_id` on two transactions of **one** account. There is no migration. Whatever leaves transfers out leaves these out too, and `StraightThrough` is the one place that tells the two kinds apart,
for what reads the account at a transfer's other end. Money flow drops a pair whose two sides are both in the period. Where only one side is in it, the money is on its way and the account still balances.

Not to be confused with `PassThrough`, which is about accounts.

## What is found

`StraightThroughMatcher` holds the rules, without a database; `StraightThroughFinder` reads what they need.

A pair is one account, opposite amounts, and the days that the home chose (3 to begin with). Prospera makes it **by itself** only when all of this holds:

- it left on the day it came in or at most 3 days later, whatever the home chose;
- one transaction fits each way;
- the bank's words say it was sent, not bought;
- the amount is on no other day, as far back and ahead as the records go. A regular contribution equal to a regular payment into savings looks just the same, and some come every four months;
- what came in isn't pay, by its words or because income that comes regularly says the same and is at least half as much;
- nobody undid a transfer of one of them;
- and **both say the same**: six letters in a row, without the sender's name, the bank's own words, and words that say only when or which pot of money (months, "invoice", "savings", "contribution").

Who sent it never makes it certain, however often a person confirmed one of theirs: a sender also shares out money, which can be put by the same day. Such a pair is asked about.

**It starts switched off.** The home can turn on that Prospera does it by itself. Until then all of them are asked about, whatever they say.

**It is taken back** when both the money in and the money out come again on other days: the first of a new contribution looks like money that went through until the second. Prospera undoes its own pair, however old, after the import that
shows it, writes down why, and asks about each with "The same amount comes or goes on other days too". Only when both have come again, since one file can end between the two. Zeroing it out again undoes that, and what a
person zeroed out is never taken back. The import's page says from which date earlier figures changed.

`StraightThroughHouseholdsTests` measures it switched on: 400 invented households, imported weekly for a year, with contributions, savings, pay, purchases and payments by transfer in round and odd amounts, and 4,800 that really went
through. "Saved at once" is where every contribution is put by on the day it comes.

| | Wrong by itself | Right by itself | Ticks wrong in any week, off | Real ones left unticked, off |
|---|---|---|---|---|
| Usual words | 0 | 2,642 | 0 of about 2,980 | 40 in 100 |
| Usual words, saved at once | 0 | 2,624 | 0 of about 2,980 | 40 in 100 |
| Words that no list has | 17 | 2,642 | 5 of about 2,980 | 40 in 100 |
| Words that no list has, saved at once | 35 | 2,624 | 18 of about 3,000 | 40 in 100 |

The one kind left by itself is the first of a new contribution that both sides call the same, such as "Nest egg". Nothing tells it from money that went through until it comes again, and then all of them were taken back. That is why it starts switched off. The wrong ticks are contributions put by the same day as well, that come only every four months or so.

The others are **asked about** on Transfers, under who sent them, each with both days and a few words why. A tick must be one to trust, so a pair starts ticked only
when there are 35 days of records after it without another, by when a monthly payment has come again, and

- both say the same, as above; or
- nothing else explains the amount: it left the same day, isn't in whole dollars, and both say what for (a pot of money, "Thanks" and a blank don't).

What left the day before the money came in, comes again, or may be pay starts unticked. "Tick all" beside a sender ticks all of theirs, but for what somebody undid. It only ticks: without scripts it is a post that shows the page again. The button says how many
pairs and how much, and the sentence under it from which day income and spending change; without scripts that is said of those ticked at first. What was left unticked isn't remembered: it stays on the list. "Needs a look" has one line for them all.

**Never found:** what is split, sorted by a rule or person, a transfer already, answered on the forecast, said to be for one of the two, or paying something recurring.

**A refund** is told apart in three ways. The order: a purchase leaves before its refund comes, and one that left first is never zeroed out by itself. The words: what left must say that it was sent, which a purchase at a shop doesn't.
The sender: money in without a person's name goes through `RefundDoubt` first, and what may be a refund isn't asked about either.

By hand, on a transaction's Transfer panel, the two can be up to 45 days apart. It is refused where they count for different budgets, as zeroing them out would change what one owes the other.

## The real transfer wins

What fits a transaction in another account is never zeroed out. The other account's file can come later, though, and then a paired transaction is looked at as if it weren't paired:

- **Prospera's own pair gives way by itself** where the usual rules are certain of the transfer. The reason says so ("as on 3 May, so it didn't only pass through"), and it can be undone.
- **Otherwise it is asked about**, always so for a pair that a person made. One tap undoes the pair and links the transfer. Where both ends are here, one tap links both transfers.
- Until then the new transaction says "May be a transfer to Joint". It counts as what it looks like, with that beside it, and is among the matches that "Needs a look" counts. Giving it a category answers it: the pair was right.
- With only the sender's end here, the money in is linked to it, and what went out is an ordinary payment that asks for a category. That is the household's spending, once.

So whichever file comes first, it ends the same.

An earlier plan left the partner's payment as the spending and kept the pair. That is wrong once the account the money went on to is here as well: it leaves spending at one end and income at the other, for money that never left
the household.

## Undoing

One, from either transaction. Those that a person confirmed together, as that lot. Prospera's own, as its lot. What was undone is never zeroed out by itself again, only asked about, apart from the others and not counted. Removing an import
that holds one side frees the other, which waits for nothing. An answer given on the forecast before ("One-off", "Will happen again") keeps the two from being found. If a person pairs them all the same, the answer is unused, and is there again
after undoing.

## Where it is

API: `ListStraightThrough` (remembered until a record changes), `SetStraightThrough`, `Import.earlier_changed_count` and `earlier_changed_from`, `Transaction.straight_through` and `may_be_transfer_with_account_id`, `TransferSuggestion.onward`, `LinkTransferRequest.onward`. Settings: `prospera.through_apart`,
`prospera.pair_straight_through`.
