# Redesign: five areas, panels, and a new look

27 December 2026. A full redesign: the pages are long, and little opens in place. 20 of 29 pages run
over four phone screens, and there isn't one dialog. This says what replaces them. The look is drawn in
`docs/prospera/design/redesign.html` with `tokens.css` and `redesign.css` beside it.

## The direction: white, ink and gum green

White sheets on a pale ground, or near black. Text, underlined links and outlined buttons are ink. Gum green (`--c-accent`) is the
accent, and has a short list: the chosen area in the menu, the bell's count, the one main button, what fills a bar, today in the
week, and the present place in a control where it reads better than ink. Any other hue is a person (wren blue circle, banksia
orange square, teal diamond) or a state (in, debt, worth a look), and never without a shape, sign, icon or word. Money in and
the accent are both green, so money in keeps its plus sign and "On track" its tick. One heavy figure leads a page, said as a sentence, on the ground
itself; under it is one sheet whose parts are divided by rules, not seven boxes. The week is drawn Monday to Sunday wherever the
budget is, because the budget is by the week. The logo is two leaves, ink and gum green, and has nothing to do with
people's colours or shapes; the sign for what is joint is still half a circle and half a square.

It suits them because two people share it, so colour is kept for telling them apart; because the budget's figure is the page
and net worth a line near the end; and because it is often read on a phone in the dark, where 17px sums, nothing under 14px and
ink at 12:1 or better matter most. Atkinson Hyperlegible Next stays, heavier where a figure leads.

## Principles

1. **A page answers one question in two phone screens.** Anything more is a list that filters or loads more, or opens over the page.
2. **Look, then open.** Rows show a name, a state and a figure. Detail, forms and charts open in a panel. No row has its own row of buttons.
3. **One main action in a view.** The rest are outlined, quiet, or in a row's menu.
4. **Say a thing once.** A warning lives in "Needs a look", not in every panel it touches.
5. **Budget before net worth**, on Home and in the order of the areas.
6. **Every address is a page.** A panel is a page shown over another when scripts run. Without scripts nothing is lost.
7. **Colour is a person, a state or the accent**, and never says anything alone.
8. **Only what you opened moves:** 180ms, none with reduced motion. No loading bar; grey shapes where figures come later.

## The shell

`AppPages` becomes five areas, each with its tabs. `MainLayout` draws the area's tabs from it, so no page lists its own.

| Area | Opens | Tabs (address) |
|---|---|---|
| Home | `/` | none |
| Budget | `/week` | This week `/week`, Bills and income `/recurring`, Settling up `/settle` |
| Accounts | `/accounts` | All `/accounts`, Loans `/loans`, Shares `/shares`, Reconcile `/reconcile` |
| Plan | `/goals` | Goals `/goals`, Forecast `/forecast`, What if `/whatif` |
| Activity | `/transactions` | Transactions `/transactions`, Transfers `/transfers`, Money flow `/flow`, Import `/import` |

- **Phone:** the five areas are the tab bar (`.nav`), 56px high, the current one a green tile. Above the page: brand, search,
  "Needs a look" with its count, and your avatar; then the area's tabs. No "More".
- **Wide (48rem):** the areas are a 88px rail; the top bar has the tabs, the search field (`/` focuses it) and the same two buttons.
- **Avatar:** a popover menu: Profile and theme, Categories and rules, People, Export, Changes, Sign out. `/profile` lists the same
  links, and is where the avatar leads when popovers aren't supported.
- An area is current for every address under its tabs (`/week/…`, `/recurring/…`).
- **No address changes.** Every `@page` keeps its address; the only new ones are panels. No redirects are needed.

## What opens over a page

| | For | Shape |
|---|---|---|
| **Panel** | detail, charts, any form over two fields | 28rem from the right when wide; up from the bottom on a phone, 92% high at most |
| **Modal** | a yes or no, a form of one or two fields | 24rem in the middle when wide; a short sheet on a phone |
| **Popover** | a few words about a figure; a row's menu | beside its button; `popover` attribute, no script needed |

### How a panel works

A panel is an ordinary page with `@attribute [Panel]` (or `[Panel(Modal = true)]`) whose content is one `<PanelPage Title Back>`
with optional `Foot`. `PanelPage` renders `section#panel[data-kind]`: a head (`h1`, and a Close link to `Back`), the refusal
notice, a body, and a foot for the form's buttons. Opened by its address it is a narrow page in `MainLayout`.

- **A link opens it.** `<PanelLink Href>` writes `a[data-panel]` and adds the page's query, so filters come back. The new
  `js/panel.js`, loaded before `pages.js`, takes the click; `pages.js`'s `linkOf` skips `[data-panel]`. It fetches the address
  with `X-Prospera-Page: whole` from pointer-down and puts `#panel` into the one `<dialog id="over">` that `MainLayout` renders
  after `#app`, with `htmx.swap` so its `hx-` attributes work, then `showModal()`. If the answer isn't a good page of ours, the
  browser loads the address the ordinary way, as `pages.js` does.
- **`IsFetchedPage`** is true for that fetch, so nothing said once is said in it, and an ended session answers 401, not a
  redirect to the provider. Opening a panel changes nothing.
- **`LaterPart`.** "whole" means no grey shapes in a panel: the dialog shows its own (`.shape`) from 150ms until the answer.
  As a page, a panel's `LaterPart`s work as anywhere. `pages.js` must fill and go back by its own `shown`, never `location`,
  because the address may now be a panel's; and it keeps what else is in `history.state` when it records scrolling.
- **History.** Opening pushes the panel's address with `{ panel, under }`. Close, Escape, the scrim and Back are one thing:
  `history.back()`, and `popstate` closes the dialog and returns focus to the link (found again by `href` if `#app` was
  swapped). Forward opens it again if the page under it is still shown; otherwise `pages.js` shows it as a page.
  Reloading shows the panel as a page, whose Close leads to `Back`.
- **A form's panel is at the form's own address.** `MapForm("/goals/add", "/goals", …)` stays as written: the second argument is
  still the page behind, where success goes. When a page exists at the pattern, `MapForm` no longer maps the GET that
  redirects, and `PageAgain` renders that page for a refusal. So a refused form (422, 409) comes back as its panel, open, with
  what was typed and each message beside its field. Almost every `MapForm` line is untouched.
- **Saving in the dialog.** `panel.js` takes the submit of a form in the dialog and sends it with `htmx.ajax` (source the form,
  target and select `#panel`, header `X-Prospera-Panel`), so `pages.js` counts it as a write and throws away the pages it kept.
  As a page of its own, the form posts plainly. For that header `FormEndpoints` answers a success with 204 and
  `X-Prospera-Then: <where it would have redirected>`, and skips the `HX-Retarget` to `#main` on a refusal. On 204: if
  `Then` is the page under, close, call `pages.js`'s new `refresh()` (fetch the page with shapes allowed, swap `#app`, keep the
  scroll and the focus), and say what was done in `#said` (`role="status"`, the toast). If `Then` is the panel itself, fetch the
  panel again and refresh the page under it too. A handler that goes elsewhere uses `GoTo`, as now.
- **`RevealForm`** stays for a form of one or two fields inside a panel or on a detail page (rename, a note). On a list page
  its place is taken by a `PanelLink`. Its markup and rules don't change.
- **Never a panel on a panel.** There is one dialog. A `data-panel` link inside it replaces its content and pushes history, and the
  head gains "Back to Groceries". A delete inside a panel is that kind of link: its confirmation takes the panel's place.
  A popover may open over a panel. A plain link inside a panel closes it and goes there.
- **Leaving a changed form** by Escape, Close or the scrim asks in the foot: "Discard what you typed?" with "Discard" and
  "Keep editing". Back just closes.
- **Focus and keys.** `showModal()` traps focus and makes the page inert. Focus starts on the panel's `h1` (`tabindex="-1"`), or
  the first field when it is only a form; after a refusal, on the error notice. Tab stays inside. Escape closes a popover first.
  The dialog is named by `aria-labelledby`. The scrim is `::backdrop`; the page doesn't scroll under it.
- **Popovers.** `<Explain Label>` is `button.explain[popovertarget]` and `div.pop[popover]`; `<RowMenu Label>` the same with
  `.menu`. Items are links, `PanelLink`s or one-tap `PostButton`s: never a field. Placed by CSS anchor positioning; where that is
  missing `panel.js` sets `top` and `left`; with neither it sits at the bottom of a phone and the middle of a desktop. Where
  `popover` itself is missing, `.pop` shows in place and `.menu`'s items are also in the row's panel.
- **Page checks.** Every `[Panel]` page is in `AllPages` already, so it is checked as a page. `PageCheckTests` gains: on each
  page, press the first `a[data-panel]` of each address shape, expect `dialog#over[open]`, run the width, target and axe checks on
  it, press Escape, expect it closed, the address back and focus on the link. `Checks.OpenEverything` also shows every popover.
  A journey that pressed a `summary` presses the link (`OpenPanelAsync`). `SendFormAsync` looks for a form at its own
  address when the page doesn't have it.

### As built (piece 0)

Where building it showed a better way, the smallest change that keeps the intent:

- **History.** `history.state` is `{ panel, under, trail, top }`: `trail` has the panels this one took the place of, so Close leaves
  them all at once and "Back to …" goes back one. A save made from a panel opened over a page it doesn't belong to goes back to that page.
- **What was done** is said by the form's `Said`, or by `HttpContext.Say(…)` (`X-Prospera-Said`) when the words need what was typed.
- **Stale or gone.** Stale, the panel comes back with the message and the version there is now. When what it was about has gone,
  the answer is the page behind, and `panel.js` shows its message in the open panel over what was typed.
- **A form's buttons are its foot.** The last `PostForm` in a panel has its buttons stuck to the bottom by itself; `Foot` is only
  for links and buttons that go with the whole panel.
- **A `PanelLink` to a page that isn't a `[Panel]` yet is an ordinary link**, so an area can write its links before its panels.
- **The bell** is loaded after the page. What it counts is remembered until a record changes (`Attention`), so it costs one light call.
  The forecast's cautions are only in the open list, after the rest, and aren't in the count.
- **On `/people`** Rename is on the row, and Unlink and Delete are in the row's menu: there were only three things to do.
- **The search field** is beside the bell on wide screens, so that it doesn't move between pages with tabs and without.

## Needs a look

One list, built by a new `Attention` in `Web/` from calls the pages already make: bills late or short, envelopes over,
movements that look like transfers, transactions with no category, card payments waiting, files half imported, old values,
statements that no longer agree, forecast cautions. Each is an icon, a sentence, a figure and one action.

- **Home** shows the first three and "All 5", which opens the panel `/attention`.
- **The top bar's button** opens the same panel from anywhere. Its count comes from `/attention/count` after the page (`hx-get`,
  `data-changes-nothing`); without scripts it is a plain link.
- **Elsewhere** a page shows at most one `.nudge` line, for its own subject ("5 movements look like transfers. Check them"), and
  never inside a part or a panel. The warning `Notice`s in Safe to spend, Week, Forecast's "Worth a look" and Transactions go.
- A state on the thing itself stays, as a `.badge` with icon and word: "Over by $15.13", "Late, 2 days", "Behind".

## Every page

"Limit" is phone screens before any list. P is a panel, M a modal. Forms keep their addresses.

### Home

| Page | Seen first | Limit | How it gets there |
|---|---|---|---|
| `/` Home (8 screens) | "$2,237.95 safe to spend in the joint budget until Thu 31 Dec", each budget's figure as the switch, the week | 2 | Needs a look (3); the four envelopes nearest empty; next three due; goals as rows; net worth as one figure and a split; the month as two sums. Money in and out by category moves to Money flow. Shares leave Home. |
| `/net-worth` (new, P) | household net worth, its chart | 2.5 | From the net worth figure. The chart's period, the table and the Excel file; assets and debts, with what needs a new value; each person; shares held. |
| `/in-and-out` (new, P) | money in and out by category | list | From either of the month's sums. This month against the last, then each person's totals. |
| `/search` | the field | results | unchanged; Home is current |
| `/attention` (new, P) | the whole list | list | |

As built (piece 2):

- **Home is 2.3 phone screens, not 2,** with all the rows above in it: 3 to look at, 4 envelopes, 3 due and 3 goals are rows of 56px
  or more. It was 8.3. Fewer rows would make it 2.
- **The big figure is a link** to the week, and to `/week/safe` once that is there; a goal's row to `/goals/{id}` likewise. An
  Explain holds words only, so the link in the drawing's popover is on the figure.
- **Why a figure may be wrong** (an old balance, a missed bill, money not here yet) is one line under it. It isn't in Needs a look.
- **"Envelopes running low"** says "Envelopes this week" when none of them is ahead of the week. What budgets owe each other is the last row of Coming up.
- **The week marks only what is still to come:** "+ Pay", "+ In" for a transfer, "− Bill" and "− Out".
- **`/?range=5-years`,** where net worth over time was, leads to `/net-worth?period=5-years`.
- `BudgetGlance`, `EnvelopeGlance` and `SharesGlance` are deleted. `GoalGlance` is still on the envelope's page.

### Budget

| Page | Seen first | Limit | How it gets there |
|---|---|---|---|
| `/week`, and `?view=month` (8) | safe to spend, the week, then envelopes | 1 + envelopes | An envelope is one row that opens its panel. One "Move money" in the head (`/week/move`, P, from and to). Safe to spend's working and stepped chart: P `/week/safe`, opened by the "i" beside the figure, which is a link and not an Explain, because the working is more than words. "Planned against actual" and "Does the plan add up?": three sums, then P `/week/plan`. Coming up: three. Add envelope: P at `/week/add`, with "Start from what you spend" at `/week/setup`. One nudge: an account short for its bills, else what isn't sorted, else an account money passes through. |
| `/week/envelopes/{id}` (4) | P: what is left, bar, the sums | 1.5 | Spent this week (5, then `/week/transactions`); Move money in, Change and Stop replace the panel; history of moves behind "Show moves". |
| `/week/settings`, `/week/settings/accounts/{id}` | P from the gear; the account replaces it | 2 | |
| `/week/transactions` | P from any figure | 25, "Show 25 more" | |
| `/recurring` (14) | due in the next 7 days, by person | 2 | A switch: 7 days, 5 weeks, Everything set up. "Everything" is rows by kind (name, amount, how often, next) opening P `/recurring/{id}` with Change, End and Delete (M). "Found in your transactions" is a Needs a look item, and the page's own nudge, opening P `/recurring/found`. Fix, Skip and Paid are in a due row's menu. Add: P at `/recurring/add`. |
| `/settle` | who owes whom, one figure | 2 | The explanation is an Explain; "Choose how it starts" and its preview a P at `/settle/start`, "Month by month" at `/settle/months`, "What is usually for whom" at `/settle/usual`, "Turn it off" an M. Payments: 10 waiting and 5 settled, then more. |
| `/settle/payments/{id}` | P | 2 | |

### Accounts

| Page | Seen first | Limit | How it gets there |
|---|---|---|---|
| `/accounts` | net worth, smaller than a budget's figure, and its split | 2.5 | Rows 56px. "Group by" is a popover menu. Add account: P. Closed accounts: a link, as now. |
| `/accounts/{id}` | balance, chart, last 10 transactions | 2 | Stays a page, with local tabs: Details, Interest, Reconcile. Its eight forms are P or M from one "Change" menu. |
| `/accounts/{id}/interest` (6) | charges that are out, then "Show all 18" | 2 | A charge's working stays a `details`. |
| `/accounts/{id}/reconcile`, `/reconcile` | the statement being ticked | task | Pages: a job you stay in. |
| `/loans`, `/loans/new` | each loan a row; new is a P | 2 | |
| `/shares`, `/shares/add`, `/shares/prices` | value and gain, holdings as rows; add and prices are P | 2 | |
| `/shares/{account}/{security}` (6) | units, value, chart | 2 | Entries 10 then more; Buy, Sell, Split and Price are P; the rest in a menu. |

As built (piece 5):

- **Lengths** with the demo household, in phone screens: Accounts 2.5 (15 accounts, one row each), an account 2.3, a loan 2.2, the interest
  check 1 to 1.5, Loans 1.8, Shares 2.2, a holding 2.4. The last ones over 2 are a chart with its map and what the page is for beside it.
- **A loan's page** begins with the loan's facts. Its line for three months is nearly flat, so it is folded. Loans and offsets show the
  last 5 transactions, and a holding its last 5 entries, not 10; the rest are one tap away.
- **On `/loans` each loan keeps its five facts** (rate, repayment, offset, paid off, interest check) under its row: comparing them is what the page is for.
- **Offset, forecast and rental details** are parts of the account's page with a line or two, and each form is a P from there or from Change.
  An older address that opened a form in the page leads to its panel.
- **A page's other actions** are behind three dots beside its title (`PageMenu`), with a list that opens where popovers aren't known.
- **Reconciling:** a line's name opens the transaction in a panel; the statement's own changes, adding a missing transaction and undoing are panels too.
- **`/shares/prices/paste`** is where many prices are pasted. It was half of `/shares/prices`.

### Plan

| Page | Seen first | Limit | How it gets there |
|---|---|---|---|
| `/goals` (6) | "2 of 4 are on track", then each goal a row with its bar | 1.5 | The five charts go into each goal's P `/goals/{id}` (new), with its sentences, Change, order and Delete. Add: P at `/goals/add`. |
| `/forecast` (11) | the horizon, one sentence, the cash chart | 2 a view | One chart at a time by a switch (`?show=cash|balances|worth|debts`). Balances are small multiples two across. Worth a look joins Needs a look (three here). Assumptions: one line and P `/forecast/assumptions`. "Make this more accurate": one line and a P. |
| `/forecast/events` (38) | a row a month: events and net | 2 | A month opens in place (`?month=`, htmx), 50 events then more; an event is two lines, not five. Filters are a P. |
| `/whatif`, `/whatif/new` | the difference chart, then the picks | 2 | Graphs first; the table behind "Show the figures". New: P, kind then fields. |
| `/whatif/{id}` (6) | chart, headline, its changes | 2 | Add or change a change: P. Concerns: three then more. Comparison table behind "Show the figures". |

As built (piece 4):

- **On a phone:** Goals is 1.3 screens, Forecast events 1.5 until a month is opened, What if 1.9, one what-if 2.0. Forecast is 2.0
  for cash and 2.1 to 2.3 for the others: a debt's or net worth's graph has more to say above it, and the rows under it stay.
- **A month of events says its net and the net worth after,** not how many events: counting them would work out every one.
- **"Behind it"** on the forecast is three rows, each a panel: `/forecast/details` (Make this more accurate), `/forecast/assumptions` and `/forecast/tax`.
- **A what-if's change** has a panel at the address it is saved to, `/whatif/{id}/changes/{change}/save`, with Move and Delete in it. A new
  one is `/whatif/{id}/changes/add`: the kind, then its fields.
- **Older addresses lead on:** `/goals?envelope=`, `/whatif/{id}?add=` and `?edit=` go to their panels.
- One graph shows at a time on What if (cash, net worth) and one what-if (cash, net worth, loans) too, by `?show=`.

### Activity

| Page | Seen first | Limit | How it gets there |
|---|---|---|---|
| `/transactions` (8) | filter line, then days | 50, "Show 50 more" | A row opens P `/transactions/{id}` (new) for edit, split, link and rule. Choosing a category is a popover menu on the row. Filter is a P; chosen filters show as one line. The bar for ticked rows sticks to the bottom. |
| `/transfers` (10) | clear matches and "Confirm all", then the unsure ones | 2 | Five of each, then more. "Confirmed, 216 in all" becomes a link to `?show=confirmed`: 25 a time, by month. Unlink is in the row's menu, with an M. |
| `/flow` (6) | the period, then the picture or the route | 3 | A second view, "By category", takes Home's money in and out. Account cards fold to a line each. Planned leads with what wasn't seen or is still to come; what was seen folds under it. |
| `/import`, `/import/{id}` (5.5) | the drop zone, last five files | 2 | How importing works: an Explain. The file being checked stays a page. |

### Under the avatar

| Page | How it gets shorter |
|---|---|
| `/categories` (10, 431 buttons) | Two views by a switch: Categories, Rules. A row is a name, a count and one menu (Change, Archive or Delete; for a rule also Move up, Move down, Move to top). Change is a P. Rules: a filter field, 25 then more. |
| `/changes` (8) | 25 then more; a filter by who and what. |
| `/people`, `/export`, `/profile` | forms become P or M; otherwise restyled. |
| `/choose`, `/denied`, `/error…`, `/not-found` | `BareLayout`, restyled. |

As built (piece 6):

- **Categories have no row menu.** Under each group their names stand in columns, and a name opens its panel, which has the form and
  Archive or Delete. A menu on each of 33 rows said nothing the panel doesn't. It was 9.6 phone screens and is 2.1.
- **Rules are `/categories?view=rules`.** A rule's menu moves it to the top, up or down, and deletes it. Its panel has its place in
  the order as a number, so a rule goes anywhere in one step, by keyboard or touch.
- **Changes:** 25, then "Show 25 more" to 100, then "Older". A change with one detail shows it; one with more shows them in a line,
  and opens. The API can't filter, so the page reads on through the record, at most 1,000 changes, before it asks "Look further back".
- **The assistant's access is a panel of its own, `/profile/assistant`,** with the same words, rules and list. The profile says whether it is on.
- **The bare pages** needed nothing after the foundation.

## Empty, waiting and wrong

- **Empty:** `.empty`: a heading that says what is missing, one sentence on what the thing is, and the main action.
- **Waiting:** `LaterPart` as now, with `.shape`s the size of what comes. A panel shows its title and three lines. A button that
  was pressed is disabled and keeps its words. No bar at the top, no spinner.
- **Refused:** the form stays, with a `.notice` at its top that links to each field, and `.field-error` under the field with
  an icon. **Stale or gone (409):** the same notice with no fields. **Failed to send:** `app.js`'s notice goes in the dialog
  when one is open, else at the top of the page. **Figures that didn't come:** the part says so and offers "Try again".

## Words on buttons

- A verb and its thing, sentence case, the same words from link to title to button to toast: "Move money", "Move money",
  "Move money", "Moved $25.00 to Groceries".
- Add, Change, Delete, Move, Confirm, Link, Unlink, Record, Import, Close. Not Edit, Remove, Submit or OK; "Save" only with its noun.
- A choice between two names both: "Delete envelope" and "Keep it". "Cancel" only closes a form.
- A link to a list says how many: "All 14". "Show 25 more" loads; "See" goes somewhere.
- A menu button is named for its row: "More for Groceries". An Explain for its figure: "How safe to spend is worked out".
- Dates: "Thu 31 Dec" in a row, "Thursday 31 December" in a sentence. Money as now.

## Build plan

Each piece is one worker in one worktree, and ends with the pages checked at 390px dark and 1280px light.

### 0. Foundation (first, alone)

- **Files:** `docs/design/tokens.css`, `app.css` (from `redesign.css`, `@container app` turned to `@media`), `README.md`; their
  copies in `wwwroot/css`; six empty `wwwroot/css/{home,budget,accounts,plan,activity,setup}.css` linked from `App.razor`;
  `AppPages` (areas and tabs), `MainLayout` (tabs, `dialog#over`, `#said`), `NavMenu`, `TopBar`, `BrandMark`, `IconSprite`,
  favicon and icons; new `Shared/PanelPage`, `PanelLink`, `Explain`, `RowMenu`, `PanelAttribute`; `js/panel.js`; `pages.js`
  (skip `[data-panel]`, `refresh()`, `shown`, keep `history.state`); `app.js` (failure in the dialog); `FormEndpoints` (a page at
  the pattern, `X-Prospera-Panel`); `Attention`, `/attention`, `/attention/count`; `CLAUDE.md`'s "Pages and forms".
- **Keep:** every old class in `app.css` restyled with the new tokens (`.panel` as a sheet, `.reveal`, `.segmented`, `.notice`,
  `.table--stack`), so all 43 pages work and look of a piece before their area is rebuilt. Chart classes and `charts.js` untouched.
- **Proves it:** `/people`, whose add and rename become a panel and a modal.
- **Tests:** `ShellTests` and `PageTests` (five areas, no "More"), `PageSwapTests` and `FetchedPageTests` (a panel fetch),
  `PageCheckTests` and `Checks` (the panel check, popovers), `Pages.SendFormAsync`; new `PanelTests` (end to end: open, Back,
  Escape, refused, saved, replace, no scripts) and `PanelFormTests` (integration: 204 and `Then`, refusal as the panel).

### Then, side by side; released in this order

Each area owns its pages, its `*Forms.cs`, its component folder and its own CSS file, and touches `AppPages`, `MainLayout`,
`app.css` and `pages.js` not at all. `Scene` and `AllPages` take lines at the end.

| # | Piece | Files | Keep | Tests to change |
|---|---|---|---|---|
| 1 | **Budget** | `Week`, `EnvelopeDetails`, `BudgetSettings`, `BudgetAccount`, `BudgetTransactions`, `Recurring`, `Settle`, `SettlePayment`; `Components/Budgets`; `BudgetForms`, `RecurringForms`, `SettlingForms`, `SharingForms`; new panels `/week/move`, `/week/safe`, `/week/plan`, `/recurring/{id}`, `/recurring/found` | `EnvelopeBar`'s arithmetic, `SafePanel`'s figures and chart, `DueItem`'s states, every form's fields and names | `BudgetPageTests`, `RecurringPageTests`, `SharedSpendingTests*`, `CoverTests` (pages), `BudgetJourneyTests`, `SettleJourneyTests` |
| 2 | **Home** | `Home`, new `Components/Home` (its own glances, not Budget's) | what `OverviewPageTests` pins about figures | `OverviewPageTests`, `LaterPageTests`, `JourneyTests` (first page) |
| 3 | **Activity** | `Transactions`, `Transfers`, `FlowPage`, `ImportFiles`, `ImportDraft`; `TransactionRow`, `TransactionEdit`, `TransactionSplit`, `TransferPair`, `Import*`; `TransactionForms`, `TransferForms`, `ImportForms`; new `/transactions/{id}` | the htmx category swap and `RuleOffer`, `FlowPicture`, `drop.js` | `TransactionPageTests`, `TransferPageTests`, `SplitTests`, `ImportPageTests`, `ImportReviewTests`, `FlowTests`, `FlowJourneyTests`, `DropTests`, the speed tests' selectors |
| 4 | **Plan** | `Goals`, `ForecastPage`, `ForecastEvents`, `ForecastAssumptions`, `WhatIf`, `WhatIfNew`, `ScenarioDetails`; `Components/Goals`, `Forecast`, `Scenarios`; `GoalForms`, `ForecastForms`, `ScenarioForms`; new `/goals/{id}` | every chart component and `EstimateNote`; `Later` and `OnlyRemembered` exactly as they are | `GoalTests` (pages), `ForecastPageTests`, `ForecastDetailPageTests`, `WhatIf*Tests`, `ForecastJourneyTests`, `WhatIfJourneyTests`, `LaterFiguresTests`, `ChartTipTests`, `ChartWindowTests` |
| 5 | **Accounts** | `Accounts`, `AccountDetails`, `AccountReconcile`, `LoanInterest`, `Loans`, `LoanNew`, `Shares`, `ShareAdd`, `SharePrices`, `HoldingDetails`, `Reconcile`; `Components/Accounts`, `Holdings`, `Loans`, `Reconcile`; `AccountForms`, `LoanForms`, `OffsetForms`, `ShareForms`, `ReconcileForms` | `AccountGroups`, the history chart, reconcile's ticking | `AccountPageTests`, `LoanTests`, `LoanInterestTests`, `ShareTests`, `HoldingAccountTests`, `OffsetDatesTests`, `ReconciliationTests`, `ReconcileJourneyTests`, `OffsetDatesJourneyTests` |
| 6 | **Under the avatar**, then tidy | `Categories`, `Changes`, `Export`, `Profile`, `AssistantPanel`; `CategoryForms`, `AssistantForms`; last, alone: delete the old classes from `app.css`, `reference.html`, `screens/`, and old screenshots | rule order's meaning; the assistant's profile fields | `CategoryPageTests`, `ChangePageTests`, `ExportTests`, `ExportJourneyTests`, `AssistantJourneyTests`, `SessionTests` |

Every piece: no change to the API, the proto or a migration; `PageCheckTests` once; the screenshots looked at. Test results
are Meridian's to give (`scripts/test.sh`); a worker who cannot run a tier says "builds clean, tiers not run, no Meridian verdict".

## Decided, so nobody need ask

- Ink for actions, not a brand colour: mulberry is gone. People are blue and orange now, not teal and ochre.
- Changes is under the avatar, not in Activity; Reconcile is in Accounts; Settling up is in Budget.
- A panel's address shows while it is open, and reloading shows it as a page.
- If the count on "Needs a look" takes over 50ms on the demo household, drop the count, not the button.
- Nothing is dragged or swiped. A detail page's local tabs (an account's) are a `.switch`, not a third level of navigation.
