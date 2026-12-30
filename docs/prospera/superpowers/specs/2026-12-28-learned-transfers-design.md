# Transfers learnt from those people confirmed

## Why

Prospera linked nothing by itself when there were two ways to pair a transaction, and the same amount often moves through three accounts or
twice in a day. So every transfer had been confirmed by a person. But the words on a transaction nearly always go to the same account, and people
had already said so.

## How sure is sure enough

One confirmation is enough for a pair, because both sides are here: the amounts are opposite, the days near, and nothing else fits. Asking for more would
leave many to a person and prevent hardly any mistakes. Where only one side is here nothing else bears it out, so the words must have gone to one account
three times or more and never elsewhere.

## What a review found

The first version was judged on invented households whose truth was known, and hid real spending in most of them. It dropped every number from a description, so a landlord's account and one's own
looked the same; it linked a friend's payment to money that a transfer brought; and it learnt from sides it had completed itself. `TransferHouseholdsTests` now holds friends, rent, refunds
and pay of the same sums on the same days as the transfers, written the four ways banks write them. It allows no spending or income hidden, and wants six of ten transfers found.

## The rules

`TransferRoutes` and `RouteMatcher` hold them, without a database.

- **What is learnt.** For an account, a direction and what the description says (`TransferWords`): the other accounts it went to, how
  often, and when last. Only from sides that a person linked or marked. Prospera's own teach nothing, so a mistake can't confirm itself, and neither does what it
  completed for a person's mark. Against words speaks each one with them that was undone, is sorted as something else, is split, or pays a bill. With as much against as for them, nothing with them is linked.
- **Numbers.** A number stays, as it may say where the money went, unless it is plainly a reference: at least five descriptions alike but for it, nine of ten with one of their own, and this one there once.
  A masked number (`XX3333`) always stays, and a date or time never does, if there is such a day: "12 JANE" is no date. Where that is wrong it asks once too often.
- **Words that name no place.** A bank that writes only "Internet transfer" and a reference says nothing of where the money went. So words that went to two accounts, from one account or from several,
  are no reason to link, and neither are two sides that both say the same with a new reference on each. With such a bank, everything is asked.
- **Pairs.** Opposite amounts in two accounts, at most three days apart. A pair is dropped when either side's words are known and never went to the
  other's account. Of the rest, nearest dates first, two are linked when both sides' words went to the other's account, or one's did and the other's aren't strange there, and everything else either could belong to is in that same account. Each pair may settle another, so it goes on until nothing changes.
  Words are strange when a person showed how that account writes what comes from there and they are others. Until then, what Prospera linked there shows it: no reason to link, only one not to.
- **Rivals.** Everything else that either could belong to must also have the same words, or words known to go there where this one's are too. Otherwise a shop's payment of the
  same amount could take the transfer's place.
- **Refused as before:** undone, split, sorted by a rule or person, a closed account, what may be a refund, and what a waiting side has first call on.
- **From elsewhere:** what a person marked isn't given money whose words always came from another account, by any way of linking. The two are still a possible pair, so neither is
  linked to anything else while that is open, and a person can join them.
  Each still stands in the way of what it could belong to.
- **One side.** Words that went to one account at least three times and never elsewhere, with nothing against them, are marked as going there, only where that account's records
  don't reach the days the other side would have. Where they do and nothing fits, a person says.

## When

After an import or a hand-added transaction, only for what just came, as the household chose in the settings: pairs are on, one side by its words is off. What was there before waits for someone to
ask on the Transfers page, which has a button for the pairs and another for one side, with each of the latter listed first. After a person links one there, what it made certain is linked and said.
With pairs off, nothing is linked by itself, recurring transfers included. Only the other side of one already marked is still found.

## The others that say the same

In the Transfer panel, linking or marking has a tick, "And the N others that say the same": the same account, direction and words, refused by nothing above. It starts off, and shows each of them. Prospera
chose which they are, so they are Prospera's, with the reason, and teach nothing. One whose other side should be here and isn't is left.

## A person's account that isn't here

"Sam's account, not in Prospera yet" makes an everyday account of that person's alone, with that name, no opening balance and no transactions,
opening on the day of the oldest transaction. Money from it into a joint account is then what they put in, and not income. Nothing marks such an account
(`NamedAccounts`): its first transaction makes it like any other. When its file is imported, the sides that waited link to it.

Until then its zero says nothing, so no page says that transfers to it are missing, that it is short, or that nothing moved through it. The accounts page
says "No transactions yet" instead of a balance. It adds nothing to net worth.

The forecast leaves it out, as a zero that money only leaves would fall below it for ever. What comes from it is money from outside, and what goes to it leaves,
from recurring transfers on their dates and otherwise at the average of recent weeks. The page says so, and what to import. One that a bill, an income or a
loan's terms use is taken as it is.

## Undoing a lot

Whatever Prospera links in one go is a lot (`link_lots`), and each transaction has its lot's id until a person says otherwise. They are listed with "Linked by Prospera", ten at a time, so a lot can be undone at any
time. What it linked is then never linked again by Prospera. What it linked because a person said it was like another is left as if nothing had been said, so that it can be said of the right account. A side
that was marked before goes back to waiting, by whoever marked it.

Known limits: undoing an import and importing the file again forgets which of its links were undone. The panel works the others out again for each account it lists.

## Assistants

None of these methods is marked `[AssistantMayRead]`, and no answer of theirs has changed.
