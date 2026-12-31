# Prospera design reference

Prospera's pages are inside Foyer's frame now, and still have this look of their own. How a part fits in Foyer is in
the repository's `CLAUDE.md`. The next step gives them Foyer's look, and then this guide goes.

The look is drawn in `redesign.html` (open it in a browser; no scripts, what is open is drawn open) and decided in
`../superpowers/specs/2026-12-27-redesign-design.md`. Every page is built to it. `tokens.css` and `app.css`
are in `src/Modules/Prospera/assets/css`, there kept to Prospera's own pages; `redesign.css` is only for the drawing. After changing a colour
change both and run `node contrast.mjs`.

The drawings from before the redesign (`reference.html`, `screens/`) are deleted; All people,
banks and figures are invented. Icons are in `Web/Components/Shared/IconSprite.razor`; add a new one there.

## Principles

- **Two people, one household.** The household total sits over a bar split into each person's share. Each person keeps one
  colour and shape everywhere (first: blue circle, second: orange square, third: teal diamond, joint: half of each of the first two),
  always beside their name.
- **The budget comes before net worth.** What can be spent, envelopes and cash lead a page; net worth follows, smaller. A what-if
  leads with the money to spend or save each week, then accounts below zero and goals, and net worth is a line near the end.
- **Numbers first.** Tabular figures, right-aligned, always to the cent in lists and tables. Charts may round to `$684k`.
- **Look, then open.** A row has a name, a state and a figure. Its detail and its forms open over the page.
- **Calm.** White sheets, thin rules, ink. Gum green (`--c-accent`) is only for the chosen area, the bell's count, the one main
  button, what fills a bar, today, and the present place in a control. Never for text or a link. Colour otherwise means a person or a state.
- **Nothing by colour alone.** Debts have a minus sign, the word "Debts" or "owed", and hatching in bars. Rises and falls have
  an arrow and "Up" or "Down". Import states have an icon and a word.
- **Works without scripts.** Plain links and forms; htmx only makes them quicker.

## Type and assets

Atkinson Hyperlegible Next (SIL Open Font Licence, `fonts/OFL.txt`), one variable file, self-hosted. It is
here in `fonts/`, with the licence; the pages use Foyer's copy. Icons are one inline SVG sprite
(`<symbol id="i-…">`), which each page renders from `IconSprite`: use
`<svg class="icon" aria-hidden="true"><use href="#i-check"/></svg>`. The logo is `svg.brand-mark` with `.leaf-1` and `.leaf-2`.

## Layout

Phone first; `48rem` and wider gets the row layouts.

```
Foyer's header     switcher, the five areas (at the bottom on phones), search, the bell, you
main#main.prospera Foyer's; it scrolls. Direct children are spaced automatically
  nav.subtabs      the area's pages, from PageTop, then the page itself
dialog#over        what is open over the page; js/panel.js fills it
```

"Which of these is you?" has no tabs. The denied, not found and error pages are Foyer's.

The areas are a list in `ProsperaModule` and their tabs in `AppPages`; `PageTop` draws the tabs, so no page writes its own. An area and a tab are
lit for every address under theirs. Places only, never actions.

## Opening over a page

| | For | Write |
|---|---|---|
| Panel | detail, charts, a form of more than two fields | a page with `@attribute [Panel]` |
| Modal | a yes or no, a form of one or two fields | the same with `[Panel(Modal = true)]` |
| Popover | a few words about a figure; what can be done with a row | `Explain`, `RowMenu` |

**A panel or modal is a page at its own address**, whose content is one `PanelPage`. A form in it is at the form's own address, so
that a refusal comes back as the panel with what was typed. Without scripts, and after a reload, it shows as a page.

```razor
@page "/goals/add"
@attribute [Panel]
<PanelPage Title="Add goal" Back="/goals">
    <PostForm Action="/goals/add" Submit="Add goal" Cancel="true" Said="Goal added">
        <Field Name="name" Label="Name" />
    </PostForm>
</PanelPage>
```
```csharp
app.MapForm("/goals/add", "/goals", …);   // as ever: the second is the page behind, where success goes
```
```razor
<PanelLink Href="/goals/add" Class="btn btn--primary"><Icon Name="plus" />Add goal</PanelLink>
```

A modal that asks: `PersonDelete.razor`. `Danger="true"`, and `Keep="Keep Groceries"` in place of Cancel.

```razor
<Explain Label="How safe to spend is worked out">What the accounts hold, less what is due before the next pay.</Explain>
<RowMenu Label="@($"More for {envelope.Name}")">
    <PanelLink Href="@($"/week/envelopes/{envelope.Id}/edit")">Change</PanelLink>
    <PanelLink Href="@($"/week/envelopes/{envelope.Id}/delete")" Class="is-danger"><Icon Name="bin" />Delete</PanelLink>
</RowMenu>
```

- The title has the same words as the link and the button. `Back` is the page it belongs to; the query, with its filters, goes along by itself.
- Something that isn't there: throw `ApiNotFoundException` while the panel loads, as `PersonDelete` does.
- What was done is said by `Said`. When the words need what was typed, the handler calls `context.Say($"Moved {amount} to {name}")`.
- One panel at a time. A `PanelLink` inside one takes its place, with "Back to …" at the top. A plain link closes it and goes there.
- After a save the page under it is fetched again. To stay in the panel, return a redirect to the panel's own address.
- `Swap` does nothing in a panel, and a panel has no shapes of its own: `js/panel.js` shows some after 150ms.
- A `RevealForm` stays for a small form in a panel or on a detail page. A menu's items are links and `PostButton`s, never fields.
- `Explain` holds words only: no `p`, no list, nothing to press.
- A new `[Panel]` page with an id in its address needs its line in `AllPages`. `PageCheckTests` then looks at it as a page, and opened
  from the first page that links to it. A journey opens one with `page.OpenPanelAsync("Add goal")`.

**An area's own things** go in its own files, so that two areas never edit the same one: `assets/css/{home,budget,accounts,plan,activity,setup}.css`,
its folder in `Web/Components`, and its `*Forms.cs`. `app.css` is for what every area uses.

**Needs a look** (`Attention`) is the one list of what wants doing. A page has at most one line about its own subject; a new kind of
thing to look at goes in `Attention.ListAsync`, and needs no forecast: the count is asked for by every page.

## Components

| What | Classes |
|---|---|
| Sheets and rows | `section.sheet`, `ul.rows > li` with `.row-main` (`.row-name`, `.row-meta`), `.row-end--acts`, `.row-act`; `.badge` for a state |
| Page heading | `.back`, `.page-head > .page-title (h1, p)` then an optional action |
| Create or edit in place | `details.reveal > summary.btn` + `.reveal-body > form.form` |
| Buttons | `.btn`, `.btn--primary` (one per form), `.btn--danger`, `.btn--quiet`, `.btn--icon`, `.actions` |
| Forms | `.form`, `.form-grid`, `.field` (`label`, control, `.hint`, `.field-error`), `.field--error`, `.input`, `.input--money`, `.select`, `.textarea`, `.check`, `.share-row`, `dl.form-grid.fixed` for what can no longer be changed |
| Messages | `.notice`, `.notice--warn`, `.notice--error` |
| Containers | `.panel`, `.stack`, `.stack--tight`, `.row` |
| Text | `.soft`, `.small`, `.visually-hidden` |
| Money | `.money`, `.money--in`, `.money--debt`, `.delta.delta--up` / `.delta--down`, `.num` |
| People | `.owner.owner--p1` / `--p2` / `--p3` / `--joint`, `.avatar.avatar--p1` |
| Net worth | `.networth-label`, `.networth-total`, `.split > .fill-p1`, `dl.sums` (`.sums-total`), `.meter.owned-bar`, `.meter.hatch` |
| Charts | `figure.chart > .chart--narrow, .chart--wide`, `.legend`, `.legend-marker`, `.chart-notes`, `details.data-table`; `.chart-window` with `.window-map`, `.window-part` and two `.window-edge`; `.chart-at`, `.is-at` and `.chart-tip` come from `js/charts.js` |
| Money flow | `.flow-picture` (where its container has room for all of it: `.flow-from-44` to `-71`, in rem, from `FlowPicture.ShownFrom`, and never narrower than `.flow-least-58` to `-144`) or `.flow-narrow` (from top to bottom, on a phone and where there is less room), each with `.flow-under` for its legend and notes under it, and in both `.flow-box`, `.flow-end` and `.flow-band` in `.flow-in`, `.flow-between`, `.flow-out`, `.flow-balance`, or `.flow-back` with `.flow-arrow` for what came back; under it the route, a line an account: `li.flow-line` (`.flow-depth-1` to `-4` indent it) `> details` with `.flow-inside > table.flow-sums` (`.flow-sum`, `.flow-ended`, `.flow-bar`); `.flow-now` under the dates when they end today; `.flow-picks > details.flow-by` for what it is of (account, period: links, and buttons for what is remembered), in the page on a phone and over it from 48rem; `.flow-note` under a line; By category: `.cat-part > .cat-head` and `li.cat-row`; `.flow-wide` for the table that a phone leaves out |
| Tables | `table.table`, `td.r` / `th.r`, `.table--stack` (rows become blocks on phones; every `td` needs `data-label`, and wrap multi-part content in one `div`), `table.flow .bar.bar--now` / `.bar--then`; `tr.working` under a row holds its working, with one `td` over every column |
| Account list | `.group-head`, `ul.account-list > li > a.account` with `.account-name`, `.account-balance`, `.account-meta`; `.stale` |
| Shares | `.for-new-security` shows for a security not here yet |
| Transactions elsewhere | `h3.tx-day` + `ul > li.tx` with `.tx-desc`, `.tx-amount`, `.tx-meta`; `.pager` |
| Transactions page | `section.sheet.tx-list` with `li.tx.tx--ticks`: `.tx-pick`, `a.tx-desc` (the whole row, opens the panel), `.tx-line` with `button.tx-cat` and its `.tx-pop` (`form.tx-choose > .tx-choices`: one tap saves, fetched when first opened; money in has Refund and Rebate as links under it, which put the second step there, headed by `.tx-step` with its way back) or `.tx-is`; `.tx-rule`; `.tx-bulk` (sticks to the bottom once a row is ticked); the panel's `.tx-figure`, `.tx-facts`, `.tx-history`. Its rules are in `activity.css` |
| Transfers | `.rows` in a `.sheet`, a `.part` for each kind, with Confirm in the row and Unlink in its menu |
| Import | `.drop` in a `.sheet`, the files as `.rows`; `form.account-picks > button.account-pick`; `.state.state--new` / `--seen` / `--maybe` / `--problem`, `li.imp.imp--*` with `.imp-pick`, `.imp-desc`, `.imp-amount`, `.imp-state`, `.imp-why`; `.balance-check--matches` / `--differs` |
| Categories and rules (`setup.css`) | `.part.cat-group` with `ul.cat-names`, each name a link to its panel; `ol.rows.rule-rows` with `.rule-place`; `.rule-tools` |
| Changes (`setup.css`) | `.change-list` with a day's `h2`, then `.change` (`.change-what`, `time`), in a `details` with `.change-peek` when there is more than one `.from-to` |
| Search | `form.search-form > .search-input`, `.search-group`, `a.search-hit` with `.search-main` (`.search-name`, `.search-meta`) and `.search-amount` |
| Figures still to come | `LaterPart` with `ShapePanel` and `ShapeLines`: `.later`, `.shape`. The size of what replaces them, so nothing moves |
| Empty, first sign-in | `.empty`, `.choices > label.choice` |
| Estimates | `p.estimate` with the info icon: on every panel that shows a projected figure, and on safe to spend |
| Budget and period switches | `.switches` holding `nav.switch`; `.segmented` for buttons that choose, such as the theme |
| Home (`home.css`) | `header.lead` with `h1.lead-figure`, `.lead-says`, `.lead-doubts`, `.switch--figures` and `ol.week`; `ul.gauges > li.gauge` for an envelope or, with `.gauge--goal`, a goal: a name, `.gauge-end` and a `.bar`; `.home-worth`, `.home-month` |
| Accounts (`accounts.css`) | `.sheet > .part` with `.part-head` and `ul.rows`; `.acc-meta` for what is known about a row; `dl.acc-facts` and `dl.acc-about > div > dt + dd` for a loan and an account; `details.acc-group` for a part that opens, `details.acc-rest` for "Show 4 more"; `.acc-charge > details` for one interest charge; `ul.acc-lines > li.rec-line` to tick; `AccountTabs`; `AccountMenu` and `PageMenu` for what else can be done on a page |
| Safe to spend | `.safe-figure` (`--short` when negative, with "Short by"), a stepped line of what the accounts would hold, `dl.sums` for the working |
| Envelopes | `.group-head` per kind, then `ul.rows > li` with `.bar.env-bar > .bar-fill + .bar-today`. A goal on an envelope's page: `li.env` with `a.env-name`, `.env-left`, `.env-bar > .env-spent`, `.env-meta` |
| What is due | `ul.rows > li` with a `DateMark`, `.row-main`, the amount and a `.badge` for its state, then a `RowMenu` |
| Chart series | `.line` and `.dot` with `.s-base`, `.s-p1`, `.s-p2`, `.s-1` to `.s-3`; `.key` (a drawn sample of the line) and `.key-box` in a `.legend`; `.mark-line`; `.col-in`, `.col-out` |
| Small multiples | `.multiples > figure.multiple` with `h3`, `.now`, `.then` and one small chart |
| What-ifs | `ul.compare > li` (a `.check`, then a link with its line, then what it comes to), `p.headline`, `ul.badges` of `.state`, `details.fold`, `ol.rows.change-rows` (numbered), `nav.kinds` to choose between ways |
| Forecast (`plan.css`) | `.cols--graph` (a graph and its rows beside it), `nav.switch.ahead-views` to choose the graph, `p.ahead-says`, `h2.ahead-what`; `ul.months` of `.month-row`, each opening `.month-events` |

### Notes for page builders

- A validation failure renders the `.reveal` with `open`, an error summary (`.notice--error` with links to the fields), and on
  each bad field `aria-invalid="true"`, `aria-describedby` and `.field-error`. Keep what was typed.
- `details.reveal` works without scripts.
- Categorising: `hx-post` the row's form and swap the `li.tx`. The same response may add `.tx-rule` ("Make a rule").
- Give each id a per-row suffix.
- A link that stands alone is 44px high on phones. Lists, tables and panel heads see to it; elsewhere give it `.tap`, with
  `.tap--after` when it follows a sentence. A link within a sentence stays as it is. The page checks look for this.
- Confirmations for undo, unlink and similar live in the `.reveal` body, with a `.btn--danger` that names the act.
- On an account's first import, offer the file's implied opening balance in a `.notice` above the rows.
- `app.css` holds no colour values. The only inline styles are data: bar widths and `.split` flex shares.
- People take `p1`, `p2`, `p3` in order of creation. A fourth and later use the neutral default.
- **Envelope bars.** `.bar-fill` is spent as a share of what the envelope held (carried in, budget and moves), by its width;
  `.bar-today` is how far through the period today is, by its `left`. An overspent envelope gets `.bar--over`, which is hatched, and
  a `.badge--debt` reading "Over by $x" in place of the amount left. Set aside envelopes have no bar; they show the next bill
  and, when short, `.env-short`.
- **Late, missed, short and over** always carry a word and an icon.
- A scenario's changes are numbered because their order changes the result. Nothing else is numbered.

## Chart rules

- Server-drawn SVG, with `role="img"`, a `<title>`, a `<title>` in each date's full-height `.hit` column, and an equivalent table.
- Draw two sizes (about 340 wide and 900 wide) and let CSS pick, so text stays legible. Use unique ids for each.
- History is stacked columns from zero, one per month end plus today: first person below, second above, 2px gap, at most 24px
  wide. If anyone's net worth is negative, draw lines instead of a stack. For 5 years and all time, thin the labels.
- A diamond above a column marks an account being added; `.chart-notes` names it.
- A recorded value is a step line: each value holds until the next.
- One axis, faint gridlines, text in ink colours. A legend whenever there are two or more series.
- Bars for debts are hatched and drawn to the same scale as assets.
- The wide drawing is chosen by the chart's own width (a container query at `36rem`), so a chart in a half-width column
  gets the narrow drawing with legible text.

### The money flow picture

- **As thick as its money, and always readable.** A band is never thinner than 2px, and each one leaving an account has a line
  of its own for its amount, so a thin one is named too. Each has a `<title>`: "A to B: $1.00, 1 transfer, 28 Nov".
- **Four kinds of band**, each by pattern as well as colour: came in (dots), between accounts (plain), went out (diagonal
  lines), and a balance added to or drawn on (tight lines the other way). The legend shows all four.
- **A planned band is filled once it is seen.** Until then it is an outline: short dashes while it is still to come, long ones
  when it was due and wasn't seen (`.flow-band--open`, `.flow-band--missing`), with "not seen" beside its amount.
- **On a phone it runs from top to bottom** (`FlowPicture.Narrow`, 340 wide), wrapped to as many rows as it takes, and is never the wide
  one made small. An account has its name and what came in; a touch gives the rest, and a band's amount, in the charts' tooltip.
- **It is a view of the figures below it.** The accounts' own cards have everything in it and are what a keyboard and a
  screen reader use, so the picture is `aria-hidden` and its links are out of the tab order.
- **What there is too much of is made one, and named**: "5 other accounts". A note says what isn't drawn.

### Forecast and what-if charts

- **Lines for projections**, columns for history: a reader can tell at a glance which is which.
- **Colour by job.** People keep their colours. The baseline is ink and slightly heavier. Scenarios, and debts, take
  `--c-s1` to `--c-s3` in a fixed order that never changes with what is ticked. Each series also has its own dash pattern
  and a label with its value at the line's end; the legend shows the same dash. The three series colours pass the dataviz
  validator on the panel surface in both themes, for every pair.
- **At most four lines**: the baseline and three what-ifs. More than that is not offered.
- **One axis, one scale.** When series differ too much to share a scale, split them: account balances are small multiples,
  each on its own scale and said to be; a loan too small to read beside the mortgage is left to the table, and the caption
  says so.
- **Comparisons are drawn as the difference from the baseline**, with the baseline on zero, because on the full net worth
  scale the lines sit on top of each other. The comparison under the charts gives the figures. Cash comes first, then net worth.
- A dated event that explains a kink (interest only ending, a purchase) gets a dashed `.mark-line` with a short label.
- **Cash flow** is paired columns per month: money in solid, money out hatched and outlined. By person, each is a stack in people's
  colours and money out keeps its hatching.
- **By person** ("Show each person"), balances and debts are bands (`.band`, with `.band-gap` between them) that add up to the top line,
  the first person nearest zero. Net worth stays as lines, because people can be on both sides of zero. `.of-p1` to `.of-p3` around
  anything give it that person's colour.
- What a chart holds at a date shows in one tooltip, `.chart-tip`; see the [tooltip's design](../superpowers/specs/2026-12-26-chart-tooltips-design.md).
- With 18 dates or more, a map under the chart moves over all of it, `.chart-window`; see the [map's design](../superpowers/specs/2026-12-26-chart-window-design.md).
- Rising interest is not "up" in green: say "$21,540 more" in soft ink. Green and red are for net worth and balances only.

## Wording rules

- Australian English, sentence case, plain words. Say "money in" and "money out", "debts", "value", "transfer".
- Buttons name the act and keep the name through: "Add account", "Record value", "Import ticked rows", "Remove this import".
- Errors say what happened and what to do; no apologies, no codes, no internal names.
- Dates: `25 Dec 2026`; day headings `Friday 25 December`. Money: `$1,234.50`, negative with a true minus `−$45.00`, money in
  `+$120.00` in transaction lists.
- "Net worth", not "position" or "wealth score". Name accounts and people as the household named them.
