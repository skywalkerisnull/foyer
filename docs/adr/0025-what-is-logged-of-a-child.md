# 24. What is offered and logged of a child's feeds and nappies

Status: accepted

## Context

A child grows out of being logged in detail: breastfeeding stops, a cup of another milk comes with meals, and a nappy's size stops mattering. Feeding offered one way of logging each, so a home either kept filling in what it no longer cared about or turned a whole feature off and lost sight of the past.

## Decision

Three things are kept apart.

- **What is offered.** Which milks a feed offers are switches beside each other (ADR-0012): breast, expressed milk, formula, other milk. With all of them off, breast and expressed are offered: stopping feeds is what the Feeds switch is for. How nappies are logged (`feeding.nappy_logging`: full, basic, not any more) and how feeds are (`feeding.feeds_logged`: full, basic, with food) are settings (ADR-0019), the home's and one child's.
- **What is recorded.** A shorter form never makes anything up. A nappy with no size said is its own value, and an amount nobody gave stays empty; charts and sums say how many have none instead of counting nought. A record keeps what a shorter form doesn't show when it's changed there.
- **What is never hidden.** A choice here only changes what is asked and offered. Past records stay seen, counted, charted, corrected and taken out in files. Medicines, warnings and what is due don't go by any of it, but for one thing: with food, "last fed" and its mark go by the later of a meal and a milk.

**Other milk is the food it is.** A feed of it has a food's record of its own, at the same time, saved and deleted with it, so that allergens, "last had", first tries and reactions go by the rules there already are. It is listed once, as the feed. It is never added into formula or expressed milk.

**Cow's milk before 12 months.** Feeding says that health advice is not to give cow's milk as the main drink before 12 months (NHMRC, [Infant Feeding Guidelines](https://nhmrc.gov.au/health-advice/public-health/nutrition/infant-feeding-guidelines), 2012). It blocks nothing. The World Health Organization's 2023 guidance allows it from 6 months for a baby not breastfed, and the NHMRC has said it keeps to its own until it reviews it.

**One queued offline** before a choice changed is taken as it was, but for a nappy where they are no longer logged, which stays on the phone and says why.

## Consequences

Going back to the version before: a nappy with no size is read without failing and counted, with that side shown with no words. A feed of other milk isn't listed, but its food's record is, so what has been had of an allergen is not forgotten.
