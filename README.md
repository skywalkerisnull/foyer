# Foyer

One application for running a home: what's for dinner, where the money goes, how the baby slept, what to plant, and when the smoke alarms were last tested. It runs on a computer you own, and your records stay there.

![Home on a computer: a card for each part, and what needs a look](docs/screenshots/home-desktop.webp)

In French, *foyer* is the hearth, the home and the household. In English it's the room every other room opens off.

**[Getting started](docs/getting-started.md)** has two ways in: look round on your own computer with a made-up family, or set it up properly for your home.

## Who it's for

One household, of adults and children, with somebody in it who doesn't mind a terminal. You need a computer that stays on, Docker, and a sign-in provider such as Entra ID or Keycloak. There's no hosted version, and nothing to buy.

It was made for a family in Australia, and shows it: tax in the forecast is Australia's, seasons are the southern ones, and shopping links go to Coles. The rest works elsewhere, but nobody has tried it there.

## The parts

Any of them can be turned off, for the whole home or left out of the server altogether.

### Mise: the kitchen

Recipes, the week's meals, the shopping list, and cooking.

| ![The week's meals, with votes on Saturday's dinner](docs/screenshots/mise-plan-desktop.webp) | ![Cooking a meal of three dishes with two people, and timers running](docs/screenshots/mise-cook-phone.webp) |
|---|---|

- Say when you want to eat, and it works back to when each step starts, across every dish. Two people can cook from their own phones, with the same timers.
- A meal is made of parts you choose from: pizza, tacos, burgers, a roast and its sides. Fifteen come with it, to make your own.
- Anyone can suggest a dinner and vote. An adult has the last word.
- The shopping list is made from the plan, less what's in the pantry. It knows who is home, how much they eat, and what they can't.
- Freezer meals, leftovers and takeaway nights are part of the plan.
- It reads a recipe from a web page that marks its recipe up in the usual way.
- A recipe can have photos of the dish and of its steps, shown beside the step as you cook. They stay in Foyer, wherever you choose to keep them.

| ![The shopping list, made from the plan](docs/screenshots/mise-shopping-phone.webp) | ![A recipe, with its timed steps](docs/screenshots/mise-recipe-desktop.webp) |
|---|---|

**Pizza night, start to finish.** Search for "pizza" and the meal comes before its dough. Say what goes on each of the six, and it tells you when to start a three-day dough and reminds you. What you need is on the shopping list, once. On the night, one step says what goes on each before the oven, and another what goes on after. The spares are leftovers for the week.

| ![Searching for pizza: the meal first, then the recipes that are only part of it](docs/screenshots/mise-pizza-search-phone.webp) | ![Six small pizzas, each with its own sauce and toppings, and the day to start the dough](docs/screenshots/mise-pizza-choose-phone.webp) | ![Topping them: what goes on each pizza before the oven](docs/screenshots/mise-pizza-top-phone.webp) | ![Out of the oven: the basil and pesto that go on last](docs/screenshots/mise-pizza-garnish-phone.webp) |
|---|---|---|---|

### Prospera: money

Accounts, budgets, bills, goals, shares and a forecast. Only adults can be let in, one by one.

| ![Where the money came from and went](docs/screenshots/prospera-flow-desktop.webp) | ![This week's budget, envelope by envelope](docs/screenshots/prospera-budget-phone.webp) |
|---|---|

- Bring payments in from your bank's files (CSV, OFX or QIF), and it sorts them by rules you can change. An import can be undone.
- Budget by the week in envelopes, and see what's safe to spend before the next pay.
- The forecast says what it assumed, and draws the likely range round the year ahead instead of one confident line. Try a "what if" beside it, such as part-time work or a bigger loan.
- It only keeps records. Nothing in Prospera can move money.

| ![What there is, and where the month is up to](docs/screenshots/prospera-overview-desktop.webp) | ![The year ahead: what there might be at hand, with the likely range round it](docs/screenshots/prospera-forecast-desktop.webp) |
|---|---|

It isn't financial advice, and its tax sums leave things out. It says which.

### Feeding: the baby

Feeds, sleep, nappies, medicines, first foods and growth.

| ![Pip's day so far](docs/screenshots/feeding-today-phone.webp) | ![Feeds, sleeps, nappies and first foods, as they happened](docs/screenshots/feeding-timeline-phone.webp) | ![Weight, length and head against the growth curves](docs/screenshots/feeding-growth-desktop.webp) |
|---|---|---|

- Made for one hand at three in the morning. What you log without a connection waits on the phone and goes later.
- It keeps count of allergens tried and when each is due again, and warns before a food there has been a reaction to.
- Growth is drawn beside the World Health Organization's standards.
- With the hardware for it, it can show a camera and the room's temperature.

It keeps records. It isn't medical advice.

### Potager: the garden

Beds drawn to scale, what grows in them, seeds, jobs and harvests.

| ![The garden, drawn to scale, with what's in each bed](docs/screenshots/potager-garden-desktop.webp) | ![What the garden wants doing today](docs/screenshots/potager-jobs-phone.webp) | ![What to sow this month, with a reason for each](docs/screenshots/potager-plants-phone.webp) |
|---|---|---|

- What to plant now, by your climate and the soil's likely warmth, and what's better not to follow what.
- Watering jobs take the rain into account. For wicking boxes it estimates how much water is left.
- Frost warnings, and when the weather suits spraying. It never names a product to spray.

It starts with 22 common vegetables, herbs and fruits. You can add your own.

### Tablinum: the house

Things you own, their manuals, receipts and warranties, and the jobs that keep them going.

| ![A dishwasher: its manual, receipt and warranty, and what it needs doing](docs/screenshots/tablinum-thing-desktop.webp) | ![Jobs round the house, by when they're due](docs/screenshots/tablinum-upkeep-phone.webp) |
|---|---|

- A job has its steps, who does it, and what to buy first.
- Who was called last time, what they did, and what it cost.
- Somebody booked to come, in the calendar with its times, and the certificate they leave.
- Smoke alarms and sensors room by room: a round ticked as you walk it, and a low battery said in one press.

"Potager" and "Tablinum" are working names.

## What they share

| ![Choosing what to be told about](docs/screenshots/notifications-phone.webp) | ![Asking Lumen what's for dinner, with a change it has drafted waiting for a yes](docs/screenshots/lumen-phone.webp) | ![The weather where home is, for the days ahead](docs/screenshots/weather-phone.webp) |
|---|---|---|

- **One sign-in and one list of people.** An adult decides who may open and change what. Children sign in too, and can do less.
- **A calendar** that puts dinners, bills and jobs beside each person's own, from Microsoft 365, Google Calendar or any calendar with an address on the web.
- **Notifications** on phones and computers. Each person chooses which, and when.
- **Lumen**, an assistant you can ask things. It's off until you connect a language model, which can be one of your own or a company's, and an adult agrees to it for each part. So far it knows the kitchen and the baby's records. It drafts a change, and you say yes or no.
- **Other assistants** can connect over MCP, if you allow them.
- **Home Assistant**, which Foyer can read from. It never switches anything on or off.
- **A phone app without an app shop:** add it to the home screen. Some pages work without a connection.

![The month: people's calendars beside dinners, bills and jobs](docs/screenshots/calendar-desktop.webp)

![Home on a phone, in the dark](docs/screenshots/home-phone.webp)

Everything in these pictures is made up.

## What's young or missing

- It was made in 2026 and is used by very few homes. Keep backups, and expect rough edges.
- One household for each installation.
- English only.
- Signing in is used every day with Entra ID, and has been tried with Keycloak. Other OpenID Connect providers should work, but nobody has tried them.
- Bank feeds, from two companies in Australia, are new. Files from the bank are the surer way.
- Nobody promises support.

## How it's hosted

One container and a PostgreSQL database, on any computer that runs Docker, behind a reverse proxy with a certificate. Photos go in a Docker volume, in S3-compatible storage, in Azure or in the database, as you choose. A part can also run in a container of its own.

Foyer sends no figures about you to its makers. It does ask outside for some things: the weather for where you say home is, notifications (through your phone's maker), product searches if you use them, and whatever you connect yourself.

[Getting started](docs/getting-started.md) goes through it all, with backups, updates and the internet.

## Working on it

[`CLAUDE.md`](CLAUDE.md) has the commands and how it's built: .NET 11, PostgreSQL, pages drawn on the server, and htmx. `dotnet build Foyer.slnx`, then `scripts/test.sh`, which needs Docker. `scripts/screenshots.sh` takes these pictures again.

- [The design](docs/design/README.md) and a [clickable mock-up](docs/design/mockup/index.html): what it is, and in what order it is built
- [ADR-0001](docs/adr/0001-modules-run-whole-or-split.md): how one build runs whole or split
- [Research](docs/research/README.md): what was found, with sources

## Licence

Foyer is source available, under [PolyForm Noncommercial 1.0.0](LICENSE). In plain words: run it for your own home, read it, change it and share it, for free. You may not make money from it, such as by hosting it for others. The licence itself is what counts, not this summary.

The parts Foyer is built on, and the public figures it quotes, keep [their own licences](THIRD-PARTY-NOTICES.md). Found a security problem? [Tell us privately](SECURITY.md).

Town list: [GeoNames](https://www.geonames.org/) (CC BY 4.0). Weather data by [Open-Meteo.com](https://open-meteo.com/) (CC BY 4.0).
