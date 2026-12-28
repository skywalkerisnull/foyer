# Feeding

The baby's part of Foyer: feeds, nappies, sleep, medicines, measurements, solids, charts, the nursery's camera and temperature, and Lumen, an assistant that answers from the records (kept off until it moves to Foyer's: `docs/adr/0013`, `LumenSettings`).

- `Feeding.Core` is data, models, migrations and services. `Feeding.Module` is pages, API and tools. Pages use only the API client (`FeedingClient`), never a service or a context: a test reads for it.
- **It was an application of its own**, so its tables keep their plain names in the schema `feeding`, by a connection that looks there first. `dotnet ef migrations add <Name> --project src/Modules/Feeding.Core`; the module applies them as it starts.
- Every route is a method in `proto/feeding/v1` first. Every changing method names a permission in `Auth/FeedingPolicies.cs`, and every method has a tool in `Mcp/`. What could hurt the baby if it were wrong has `[AsksFirst]`.
- **Nothing here may suggest a food after a reaction to it**, or anything it's part of: `FoodRules` in Core decides, and Lumen's drafts ask it again as they're saved. A person may still choose to
  give it: the API asks first (`FoodBook.Page.Ask`), and `even_if_reacted` carries the ids they were asked about. A tool sends those only from its own `[AsksFirst]` (`Telling.Yes`).
- Foods to look through or choose from are `FoodItem`s, on the foods page and in `FoodPicker` alike; what the foods page shows is in its address (`FoodsAt`). `LogFood` is the only way from a food to logging it. Whether it may be offered is decided in it (`May`), and in one press it's a button for the form `LogNow` puts on the page, outside what's `data-fresh`.
- What's made from what is drawn on the server: `FoodWeb` is the places, `FoodGraph` the SVG. What's pressed or filtered with the script changes the address and asks `live.js` for the parts again (`feeding:look`).
- What was eaten together (a sitting) is the foods and meals with the same time, day and meal, and nothing is stored for it (`Api/Sittings.cs`). Whatever is taken off or deleted at once is brought back at once, and a reaction is to a food, so it stays.
- Every page works without JavaScript. A part of a page with `data-fresh` and an id keeps itself up to date; never put a form in one. `data-ages` in it has it asked for again each minute, while a sleep is under way.
- Charts: `ChartAt` is the address, `ChartMaker` the figures (`ChartsOfEach.cs` for a mark per feed or hour), `PlotView` the drawing. What can be turned off is a `ChartPart`: it's drawn as nothing and stays in what's said and in the table. Colours are the `--k-` ones, checked for colour-blind readers, and a mark has its kind's own shape too.
- An entry opened from a page other than the timeline says so (`?back=sleep`, `TimelineAt.FromPage`), and that page shows `<Said>` when it's come back to. In a part that's `data-fresh` its link opens the same form in the sheet (`feeding.js`, `MapChanging`), and any one of several foods eaten together opens them all, unless its address says `alone=true`.
- A medicine's `<MedicineState>` is one piece, asked for again every half minute: any figure that ages (how many, how long yet) goes inside it. Its colour, and Give's, hang on `.dosed`, which goes when the answer is no longer known.
- `assets/worker.js` says which pages are kept for being offline, and `assets/waits.js` which forms wait.
- The timeline's form sends a `kind=0` always, so that every tick taken off is none and not everything. A button for a row that's redrawn belongs to a form outside it (`form="given"`, Medicines).
- What's tried on the formula guide is worked out in `FormulaTried`, as the API does it; nothing is kept until Save.
- Times are kept in UTC and shown in the household's zone. Metric, DD/MM/YYYY, 24 hours. Never red and green, or colour alone, to tell things apart.
- `Api/Answers.cs` writes Lumen's answers out of any request, `Api/RoomReadings.cs` reads the sensors: with several servers one does each round.
- The camera has a permission of its own, `feeding.camera`. Without it every address of it answers 404, and no page may mention it: ask `Rights.Camera`.
- Settings from the deployment (`deploy/feeding.env`), each part of it whole without its own: `Camera__Gateway`, `Camera__User`, `Camera__Password` (MediaMTX's WHEP address); `Lumen__LiteLlm__BaseUrl`, `__ApiKey`, `__DefaultModel`; `Ecowitt__Enabled`, `__BaseUrl`, `__NurseryChannel`, `__PollMinutes`. Lumen is also off until an adult turns it on in Settings.
- `move/to-its-own-schema.sql` is for bringing the old application's records. `scripts/bring-to-foyer.sh` in the feeding repository uses it.
