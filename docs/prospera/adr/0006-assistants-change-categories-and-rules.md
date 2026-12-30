# ADR-0006: AI assistants may add and rename categories and add rules, and each person decides for themselves

**Status:** Accepted, 2026-12-30. Amends [ADR-0004](0004-assistants-read-only.md), and follows Foyer's [ADR-0006](../../adr/0006-what-an-assistant-may-do.md) and [ADR-0007](../../adr/0007-who-may-do-what.md).

## Context

ADR-0004 let assistants read and nothing else. Sorting payments is
the dull part of keeping records, and a wrong category can be put right. Everything else ADR-0004 worried about still stands: text an assistant reads can steer it.

It also answered only while every person agreed, because joint figures and forecasts couldn't be divided. So one person who didn't want an assistant, or never signed in, decided for the other about figures
that were the other's own.

## Decision

- **Three changes, and no others:** add a category; rename one or move it to another group; add a rule from a text to a category. No deleting, archiving, or changing payments, amounts, accounts, budgets or settings.
- **A marker of its own**, `[AssistantMayChange]`, on `CreateCategory`, `UpdateCategory` and `CreateRule`. `[AssistantMayRead]` still means that no row changes. Tests pin both lists.
- **The same door as reading**, and the person's own permission. `prospera.change` can now be given to assistants, so that one has it only while its person does (Foyer's "smaller of two").
  It opens only the marked methods: `MemberHandler` refuses every other.
- **A rule asks first**, in Foyer's way (`[AsksFirst]`): the person is told, each time, the text, the category and how many payments already here have the text. The assistant isn't told the count. One that could ask
  for it could guess at descriptions a letter at a time. A new category or name doesn't ask: it is put back in one step, and people would stop reading.
- **A rule works on new payments only.** `CreateRule` never ran over what is here, and `ApplyRules` isn't marked. If a person runs the rules later, this one is among them; no rule replaces a category somebody chose.
- **In the change record** as the person's, with the assistant's name in a field of its own, so no table changed. For categories only what assistants do is there: what people do to them never has been.
- **Each person decides for themselves.** A person's assistant works once that person agrees. It is told what is theirs and what is joint. What is only another person's (accounts, budget, income, bills, goals,
  what-ifs, and the names of these) is told once that person agrees too, and the other way round: agreeing lets others' assistants see what is yours. Payments on a joint account count whoever made them.
- **Narrowed in one place**, `ProsperaDbContext.Narrow` (`Data/Sight.cs`). Being let in *is* being narrowed: `MemberHandler` does both, and the request's context then has a filter on every table. A table nobody has said whose it is
  has no rows. So a service needs no thought of assistants, and the figures are worked out from what may be seen, never worked out whole and then cut.
- **What isn't seen can't be told from what isn't there.** By its id it reads as something that doesn't exist. A transfer with an account that isn't seen counts as money between budgets, whichever account it is and however it was put
  down. A bill or transfer planned with one end unseen is left out whole. A what-if is left out when anything in it isn't seen.
- **Every answer that isn't the whole household says so**, first (`covers`), by who hasn't agreed and never by what they have. The categories are the household's, so they say nothing.
- **Remembered answers are kept apart** by who asks and whose records they see (`Sight`, part of the key in `HouseholdMemory`).
- **Checked again at the end.** Each answer of the API says whose records it is from (`X-Prospera-Seen`), and recording the call compares that with who agrees now. If somebody stopped in between, nothing is given.
- **Everyone agrees again.** People agreed to a page that said "it can only read". An agreement from before 30 December 2026 counts for nothing, for reading too (`AssistantAgreements.SaidSince`): one yes, to what the page says now.

## Consequences

- The tools are at Foyer's `/mcp` (`IModule.Tools`), each with the methods it calls in `[Rpc]`. Only Foyer's server asks the person, so `add_rule` must never be offered by another.
- A new table needs a line in `Sight.cs`, or assistants never see it. SQL that is written out goes round the filters, and so does `IgnoreQueryFilters`: a unit test lists every file that has either.
- A partial forecast can be further off than a whole one: what someone else pays into a joint account is only there as far as it has come in, not as it is planned. `covers` says that.
- **Known and accepted.** Everyone's names show, because an answer says who hasn't agreed. How long an answer takes can show that something in the household changed, since remembered answers go when any record does.
  An account that stops being joint in the middle of a call can be in that one answer.
- The number of payments a person is told with a rule stays the same for three hours after the latest question about that text, longer than any question and its yes can wait. Otherwise "what it would do has changed" would
  tell the assistant that a payment had come in. It is in the database (`rule_counts`, with a hash of the text), so a restart gives no sign either. The person can be told a number that is some hours old.
- What still shows besides: that a joint account got money from somewhere else, and how much; that somebody hasn't agreed.
- A rule or a category that one person's assistant adds is the household's, so a rule works on new payments on everyone's accounts. It tells the assistant nothing about them.
- Unlinking a sign-in ends that person's agreement only. Before, it ended everyone's, since unlinking whoever said no would have been a way to a yes. Now it hides what is theirs.
- To let assistants change more: mark the method, change the page and `SaidSince` with it, and the pinned lists. Then everyone is asked again.
- The assistant's own words become names that people and other assistants read. They are held to the pages' limits, and are data like any other name.
- An assistant that is steered can still make a mess of the categories' names. The change record has what each was called.
