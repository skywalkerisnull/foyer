# Feeding

Feeds, sleep, nappies, medicines, measurements, charts and solids, for the adults of the house.

- **Written in the `feeding` repository** (its `foyer/` folder) until the move, and copied here by its `scripts/to-foyer.sh`. Change it there: the next copy replaces these files. The plans and the decisions behind them are in its `docs/superpowers/plans`.
- **Not in `src/Foyer.Host/Program.cs` yet.** Today's Feeding still owns the tables and applies their migrations. The module joins the catalogue when the data moves into a `feeding` schema.
- `Feeding.Core`: data, models, migrations and services, with no UI types. `Feeding.Module`: the part itself. Its pages use only `FeedingClient`, never a service or a context (`BoundaryTests` checks).
- Every route is a method in `proto/feeding/v1` first, with its REST address transcoded. The hub (`/feeding/hub`) only says "changed".
- Times are UTC. A day is the family's (`Home:TimeZone`, or the `time_zone` sent).
- Mark a part of a page `data-fresh` (with an id) to keep it up to date; never put a form in one.
- Metric only, DD/MM/YYYY, 24-hour. Nothing is told by colour alone.

```bash
dotnet test tests/Feeding.Module.Tests            # needs Docker
dotnet test tests/Feeding.Module.EndToEndTests    # a real browser, in Playwright's image
```
