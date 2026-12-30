# Chart tooltips

One tooltip for every chart: point at, tap or arrow to a date, and see what each line or column holds there.

## What it shows

- The date, and "forecast" beside it for a date still to come on a chart that has both past and future (goals).
- A row for each series, in the legend's order with the legend's own key, and its amount in full. A stack's total comes first. Where stacks
  sit side by side, as each person's part of money in and of money out, each total is followed by its parts, set in.
- A series with nothing of its own at a date is left out. A goal's recent pace follows the forecast's past until today, so it is
  first named the month after (`ChartSeries.FollowsUntil`).
- A goal's line is called "Saved" ("Owed" for a debt) until today and "Forecast" after. The legend says "Saved, then forecast".
- On lines, a thin vertical line and a dot on each series. On columns, the date's column is shaded.
- Two dates in one month, as today and that month's end are, are given with their days.

## Using it

- **Mouse:** anywhere over the chart; the nearest date is shown at once.
- **Touch:** a tap, or a finger along the chart. Up and down still scrolls the page. A tap elsewhere puts it away. It sits above the
  chart, where the finger doesn't hide it, if there is room.
- **Keyboard:** each chart is one tab stop. Left and right, Home and End move; Escape puts it away. The figures are read out once
  the keys rest.
- It stays on the screen, never covers the point it describes, takes no pointer events, and goes when the page is swapped.

## Where the figures come from

The server writes them, and the script never adds, rounds or formats money.

- Each date's `.hit` column already had a `<title>` such as `Jan 2027: Forecast $15,820; Goal $18,000`. That is the native tooltip
  without a script. The script reads it, then removes it so that only one tooltip shows.
- `data-series` on the chart has the names and looks, once. With the names known, a title is taken apart safely whatever they contain.
  `ChartTip` writes both.
- Where a line is at a date is read back from its path.
- A small chart has no `.hit` columns. Its amounts and dates are in `data-values` and `data-dates`, a fraction of the size of a title
  for each month. It therefore has no tooltip without the script.

Names are set as text, or copied from the legend. A chart is read only when it is first pointed at or reached.
