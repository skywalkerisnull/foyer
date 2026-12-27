# Feeding

The baby's part of Foyer: feeds, nappies, sleep, medicines, measurements, solids, charts, the nursery's camera and temperature, and Lumen, an assistant that answers from the records.

- `Feeding.Core` is data, models, migrations and services. `Feeding.Module` is pages, API and tools. Pages use only the API client (`FeedingClient`), never a service or a context: a test reads for it.
- **It was an application of its own**, so its tables keep their plain names in the schema `feeding`, by a connection that looks there first. `dotnet ef migrations add <Name> --project src/Modules/Feeding.Core`; the module applies them as it starts.
- Every route is a method in `proto/feeding/v1` first. Every changing method names a permission in `Auth/FeedingPolicies.cs`, and every method has a tool in `Mcp/`. What could hurt the baby if it were wrong has `[AsksFirst]`.
- **Every record is one child's** (`IOfABaby`), and which one is never guessed. The context asks `WhoseRecords`, and throws when it isn't set; `WhoseInterceptor` sets it from a request's `baby_id`, which every request has or is on its short list. Left out, it's the only child, or refused when there are several. Work out of a request goes child by child, each in a `using (WhoseRecords.Of(id))`; only what's truly about them all (the export) is in `WhoseRecords.Everyone()`. Bring back deleted ones with `IgnoreQueryFilters([FeedingContext.Deleted])`, never a bare one, and raw SQL or `ExecuteUpdate` on a child's table names the child itself. Anything kept in memory is kept by child.
- Pages: `CurrentBaby` says whose a page is (`?baby=`, then its cookie) and `FeedingClient` sends it. Every form that's sent has a `<Whose />`, and is for the child in it whatever was looked at since. What's asked of no page (needs a look, search) goes through `EachChild`. Every child's name comes from `Children.NamesAsync`, as Lumen must be told none.
- **Nothing here may suggest a food after a reaction to it**, or anything it's part of: `FoodRules` in Core decides, and Lumen's drafts ask it again as they're saved.
- Every page works without JavaScript. A part of a page with `data-fresh` and an id keeps itself up to date; never put a form in one.
- `assets/worker.js` says which pages are kept for being offline, and `assets/waits.js` which forms wait.
- Times are kept in UTC and shown in the household's zone. Metric, DD/MM/YYYY, 24 hours. Never red and green, or colour alone, to tell things apart.
- `Api/Answers.cs` writes Lumen's answers out of any request, `Api/RoomReadings.cs` reads the sensors: with several servers one does each round.
- The camera has a permission of its own, `feeding.camera`. Without it every address of it answers 404, and no page may mention it: ask `Rights.Camera`.
- Settings from the deployment (`deploy/feeding.env`), each part of it whole without its own: `Camera__Gateway`, `Camera__User`, `Camera__Password` (MediaMTX's WHEP address); `Lumen__LiteLlm__BaseUrl`, `__ApiKey`, `__DefaultModel`; `Ecowitt__Enabled`, `__BaseUrl`, `__NurseryChannel`, `__PollMinutes`. Lumen is also off until an adult turns it on in Settings.
- `move/to-its-own-schema.sql` is for bringing the old application's records. `scripts/bring-to-foyer.sh` in the feeding repository uses it.
