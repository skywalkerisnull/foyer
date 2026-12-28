# Feeding

The baby's part of Foyer: feeds, nappies, sleep, medicines, measurements, solids, charts, the nursery's camera and temperature, and Lumen, an assistant that answers from the records.

- `Feeding.Core` is data, models, migrations and services. `Feeding.Module` is pages, API and tools. Pages use only the API client (`FeedingClient`), never a service or a context: a test reads for it.
- **It was an application of its own**, so its tables keep their plain names in the schema `feeding`, by a connection that looks there first. `dotnet ef migrations add <Name> --project src/Modules/Feeding.Core`; the module applies them as it starts.
- Every route is a method in `proto/feeding/v1` first. Every changing method names a permission in `Auth/FeedingPolicies.cs`, and every method has a tool in `Mcp/`. What could hurt the baby if it were wrong has `[AsksFirst]`.
- **Nothing here may suggest a food after a reaction to it**, or anything it's part of: `FoodRules` in Core decides, and Lumen's drafts ask it again as they're saved.
- Every page works without JavaScript. A part of a page with `data-fresh` and an id keeps itself up to date; never put a form in one. `data-ages` in it has it asked for again each minute, while a sleep is under way.
- An entry opened from a page other than the timeline says so (`?back=sleep`, `TimelineAt.FromPage`), and that page shows `<Said>` when it's come back to.
- A medicine's `<MedicineState>` is one piece, asked for again every half minute: any figure that ages (how many, how long yet) goes inside it.
- `assets/worker.js` says which pages are kept for being offline, and `assets/waits.js` which forms wait.
- Times are kept in UTC and shown in the household's zone. Metric, DD/MM/YYYY, 24 hours. Never red and green, or colour alone, to tell things apart.
- `Api/Answers.cs` writes Lumen's answers out of any request, `Api/RoomReadings.cs` reads the sensors: with several servers one does each round.
- The camera has a permission of its own, `feeding.camera`. Without it every address of it answers 404, and no page may mention it: ask `Rights.Camera`.
- Settings from the deployment (`deploy/feeding.env`), each part of it whole without its own: `Camera__Gateway`, `Camera__User`, `Camera__Password` (MediaMTX's WHEP address); `Lumen__LiteLlm__BaseUrl`, `__ApiKey`, `__DefaultModel`; `Ecowitt__Enabled`, `__BaseUrl`, `__NurseryChannel`, `__PollMinutes`. Lumen is also off until an adult turns it on in Settings.
- `move/to-its-own-schema.sql` is for bringing the old application's records. `scripts/bring-to-foyer.sh` in the feeding repository uses it.
