# The map under a chart

A long chart has a small map of itself underneath. A window over the map says which part is drawn large. Move the window to go back and
forwards; widen or narrow it to see more or less.

## Which charts have it

A chart over time with 18 dates or more: the forecast and its what-ifs, debts, safe to spend, net worth on the overview, goals, shares, and
recorded values. Small multiples, and money in beside money out, don't.

A page opens on the period chosen on it, as before. The window reaches further:

| Chart | Opens on | The window reaches |
|---|---|---|
| Net worth, on the overview | The 1 year, 5 years or all that is chosen | All that is recorded |
| A goal | Twelve month ends and what is ahead | From the account's first recorded day, or the week an envelope's plan starts |
| An account's recorded values | All of them | All of them |
| Shares, and a holding's price | The period chosen | That period: choose "All" for more |
| Forecast, debts, what-ifs, safe to spend | All of it | All of it: these charts have no past |

Net worth sends 240 month ends before the period shown. With more than that, it sends every third one, and is drawn as lines.

A long forecast is thinned by `ForecastShown`, to every third month or to years. The window can't show a month that the page doesn't have.

## Using it

- **Drag** the window to move it, or an edge to widen or narrow it. **Tap** the map to go there. When everything is shown, a tap shows a third
  of it from then on.
- **Earlier and Later** move by half of what is shown. **Reset** goes back to how the page opened.
- **Keyboard:** each edge is a slider. Arrows move it by a date, Page Up and Page Down by twelve, Home and End to the ends. On the chart
  itself, the arrow keys take the window along when they go past what is drawn.
- **Touch:** a finger has to go along the map, by more than it goes up or down, before anything moves. Up and down scrolls the page, even when
  it starts on the map.
- At least six dates are always shown, and at most 97 columns.
- The window's place isn't in the address. It is kept when the same chart arrives again by htmx, and forgotten when a page is opened.
- Without a script there is no map, and the chart is drawn as it always was.

## How it is drawn

- The server draws the period chosen, as before, so the page is complete before any script.
- `ChartWindow` sends what came earlier as compact lists: dates, amounts already written out, and the days between them.
- `js/charts.js` draws the map, and draws the chart again for another part, with a scale and dates that fit it. It follows the rules of
  `ChartScale`, `LineChart` and `ColumnChart`. **Change them together.** `ChartWindowTests` moves each chart away and back, and fails unless the
  result is the same as the server's drawing.
- The tooltip shows the amounts as the server wrote them. The script reads cents from them only to know how high to draw.
- A chart that htmx brings in later is prepared on `htmx:load`, as those that come after their page are (`Later`).
- `ListGoalProgress` always works out the whole history and remembers that. Without `whole_history` the answer is cut to twelve month ends.

## A line with two parts

A goal's line is what was saved until today, and the forecast after. It is one line in one colour, so its legend says "Saved, then
forecast" ("Owed" for a debt), and its tooltip says which part a date is in (`ChartSeries.Past`).
