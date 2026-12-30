# ADR-0006: AI assistants may add and rename categories, and add rules

**Status:** Accepted, 2026-12-30. Amends [ADR-0004](0004-assistants-read-only.md), and follows Foyer's [ADR-0006](../../adr/0006-what-an-assistant-may-do.md) and [ADR-0007](../../adr/0007-who-may-do-what.md).

## Context

ADR-0004 let assistants read and nothing else. The owner has since decided: "The MCP should be mostly read only, but creating categories etc. should not be read only." Sorting payments is
the dull part of keeping records, and a wrong category can be put right. Everything else ADR-0004 worried about still stands: text an assistant reads can steer it.

## Decision

- **Three changes, and no others:** add a category; rename one or move it to another group; add a rule from a text to a category. No deleting, archiving, or changing payments, amounts, accounts, budgets or settings.
- **A marker of its own**, `[AssistantMayChange]`, on `CreateCategory`, `UpdateCategory` and `CreateRule`. `[AssistantMayRead]` still means that no row changes. Tests pin both lists.
- **The same door as reading**, and the person's own permission. `prospera.change` can now be given to assistants, so that one has it only while its person does (Foyer's "smaller of two").
  It opens only the marked methods: `MemberHandler` refuses every other.
- **A rule asks first**, in Foyer's way (`[AsksFirst]`): the person is told, each time, the text, the category and how many payments already here have the text. The assistant isn't told the count. One that could ask
  for it could guess at descriptions a letter at a time. A new category or name doesn't ask: it is put back in one step, and people would stop reading.
- **A rule works on new payments only.** `CreateRule` never ran over what is here, and `ApplyRules` isn't marked. If a person runs the rules later, this one is among them; no rule replaces a category somebody chose.
- **In the change record** as the person's, with the assistant's name in a field of its own, so no table changed. For categories only what assistants do is there: what people do to them never has been.
- **Everyone agrees again.** People agreed to a page that said "it can only read". An agreement from before 30 December 2026 counts for nothing, for reading too (`AssistantAgreements.SaidSince`): one yes, to what the page says now.

## Consequences

- Nothing in Foyer calls the tools yet. Whoever gives them to Foyer's server (`IModule.Tools`) names each one's methods in `[Rpc]`: for `add_rule` `ListCategories` and `CreateRule`, and for what it says first
  `ListCategories` and `CountRuleMatches`. Only Foyer's server asks the person, so `add_rule` must never be offered by another.
- To let assistants change more: mark the method, change the page and `SaidSince` with it, and the pinned lists. Then everyone is asked again.
- The assistant's own words become names that people and other assistants read. They are held to the pages' limits, and are data like any other name.
- An assistant that is steered can still make a mess of the categories' names. The change record has what each was called.
