# Mise: the family's recipes, meals and shopping

A part of Foyer. The shell, sign-in, theme, offline support and error pages are Foyer's (`/CLAUDE.md`); this is what's Mise's own.
"ADR-nnnn" here and in its code means `docs/mise/adr`. Its pages still bring their own components and stylesheet (`OwnStyles`).

- **API** — `proto/mise/**` is the IDL. `src/Modules/Mise.Contracts` generates types and service bases (Grpc.Tools);
  `google/api/{annotations,http}.proto` are vendored under `proto/google` for import only. Handlers live in
  `Recipes/*GrpcService.cs`. Responses wrap their resource (`GetRecipeResponse{recipe}`) to satisfy buf STANDARD,
  and `response_body` unwraps it on the REST side. Validation failures are INVALID_ARGUMENT carrying
  `google.rpc.BadRequest` field violations (registered in the transcoding TypeRegistry so they render as JSON).
- **Web** — `Web/Components` are static-SSR Razor components. They get data **only** through `MiseApiClient`, which calls the
  transcoded `/mise/v1/...` routes over HTTP with the session's access token as a bearer. htmx fragments are minimal-API endpoints
  returning `RazorComponentResult` (`Web/WebEndpoints.cs`; routes there start after `/mise`, links and constants include it). An
  `async OnInitializedAsync` renders once *before* it completes: guard markup that needs loaded state.
- **Offline** — `assets/worker.js` names the pages and data to keep, `assets/js/waits.js` the forms that can wait. `/mise/cook`, the
  start sheet, cook mode and `/mise/plan/{week}/add` are `offline-cook.html` + `js/offline-cook.js` offline, whose sums are
  `js/cook-calc.js`: a copy of `CookPlanner`, `RoastCalculator`, `StepIngredients`, `QuantityFormatter`, `AmountText`, `StepText`
  and `CookPlanText`. **Change both together** (`CookCalculatorTests` compares them). `/offline/recipes/{id}` isn't quite the API's recipe: a step that names an
  ingredient has plain words as `text` and what's written as `written` (`OfflineEndpoints.ToKeep`), so scripts from before a deploy never show a bracket.
- **Data** — `MiseDbContext` with snake_case tables; migrations apply at boot. Tag search uses a mapped
  `array_to_string` because EF can't translate predicates over the `text[]` column.
- **Settings** — `MiseSettings` (`/docs/adr/0019`): what a home, a person or a screen may choose, each usually what Mise always did; figures below are the usual ones. Read
  through `ISettings` each time (`PlanWays.For(http)` for the plan's, once a page) and hand the value to the pure rules (`CookWays` for cooking). The scripts have no figures of their own: a page says them in `<CookSounds />`, the offline cook gets them in
  `/offline/data`'s `ways`, and they're part of every stamp. How roasts are liked is only ever one of what the guide offers; a done timer always rings once. How long leftovers keep in the fridge (3 days), meat's bench
  time and probe temperatures are food safety, so never settings.
- **Setting up** — `/mise/setup` (`Web/KitchenSetup.cs`, Foyer's ADR-0026) asks who eats, allergies, dinner time, the shop and starter recipes. `people.allergies_said` tells "none" from "nobody has asked": whatever writes allergies says it, and left out of an update it stays.
- **Permissions** — `MisePolicies`: `mise.plan` (also marking others out), `mise.recipes`, `mise.shopping`, `mise.freezer` (also marking cooked), `mise.kitchen` (people, takeaway, roast guides); "parent" below means someone who has the one that fits. Pages take what they need (`PlanMay`, `CanEdit`, `CanShop`), offline data carries `canPlan` and `canMarkCooked`.
- **Plans** — `MealPlanGrpcService` (`proto/mise/plans/v1`). Weeks start on the home's day, usually **Saturday**
  (`mise.week_starts`, kept in `week_changes` and read from `WeekRule`; never from the settings). Whatever writes a week's column calls `WeekRule.HoldAsync` first in its transaction and works the week out after it.
  `/mise/week` changes the day (`WeekChange`, pure; `WeekStartGrpcService`): begun lists keep their meals and are renamed, the rest go by date. The shopping list's forms name the week's middle day. Any
  date in a week addresses it. Entries are PLANNED or CANDIDATE: parents add candidates, anyone votes (one vote per
  person per day+slot, re-voting withdraws), `:choose` (`mise.plan`) plans one and drops the rest. The shopping list is
  built on read by the pure `ShoppingListBuilder` from PLANNED entries only.
  What's got is kept **for each meal and ingredient** (`shopping_got`; `ShoppingCover`, pure; ADR-0018), so a list for any days knows what's still to buy. "Shop today"
  (`/mise/shopping/today`, `{from}_{until}`; `ShoppingService`) buys for the uncooked meals from today, as far as `mise.shop_ahead` says; `ShopList` reads any list's address. What's off it
  because it's been got is said. A tick sends what its row showed (`seen`), so a late one is for no more than that. "Start again" (`shopping_starts`) unticks or begins a fresh shop, which still counts
  what was bought; neither changes the plan or what was sent, and each can be undone for a day. `shopping_checks`, `shopped_weeks` and `coles_sends` are old records: read, never written.
  A line whose product is Coles' shows its photo (`image_url`, only with Coles on), under the tick at a set size, lazy and not kept for offline.
  The shopping page shows each dish once (`Web/ShoppingDish`: day badges, total serves, leftovers folded in), with each day's eaters and serves and
  one freezer extra for the dish (`FreezeTarget` picks the meal a step is stored on) in its expander; the API still lists every meal.
  `:planAcross` (`PlanMealAcrossDays`) plans one recipe or freezer batch on several days in one transaction: cooked once
  (first day RECIPE, the rest LEFTOVERS of it, bought once) or each time, defaulting to the recipe's `batchable`; the
  pure rules are in `MealBatches`. Leftovers may be 1–6 days after their meal; past 3 they're flagged to freeze some.
  **Cook once** (ADR-0013, `cook_once.proto`, `/mise/v1/cook-once`): the same recipe planned again within `mise.leftovers_latest` is offered as one cook, by the pure `CookOnce`; accepting makes
  the later entry LEFTOVERS of the first, `:undo` puts it back, and only what was said is stored (`cook_once`). Never on the offline pages (`html[data-saved]` hides it).
  Leftovers past `mise.fridge_days` are frozen at plating up: marking their meal cooked makes them FREEZER meals of its new batch (`MealCooking`). No reminder to freeze: `CookSession.freeze_now` says it on the last step and the finish page.
  A meal (or dish) that leftovers still to be eaten come from isn't removed or skipped by itself: the refusal names their days, and `with_leftovers` takes them too, with what's served with them and any made
  from those (`LeftoversOfAsync`, one transaction; `ListMealEntries` takes it as well, to say what would go). Eaten or skipped leftovers stay, still called "Leftovers: …", no longer saying which day they're from.
  On the page Remove then asks (`RemoveModel`, `RemovePanel`, `/mise/plan/entries/{id}/remove`), and its form names the leftovers shown (`also`), so none planned since goes unsaid.
  A refused htmx change answers with the list or panel and why in an error `Alert`; `panel.js` brings the person to it. A queued change's refusal needs `error=` in the address it goes back to, and may give `to=`, the page where something can be done.
  Slots are breakfast, lunch, snacks, dinner, supper (`MealSlots`; snacks and supper show only when used). A pick-and-mix meal is a
  main entry plus **dishes**: entries with `with_entry_id` and a `course`. A dish takes its meal's day, slot, eaters and servings, is on the
  shopping list, and is moved, skipped, cooked and removed with it; it never takes anyone from the meal. Kind NOTE is something simple with
  no recipe. Several ticks in the add sheet make one meal (main first) unless "These are separate meals" is ticked.
  The plan page shows a rolling week (2 days back, 4 ahead; the default), today's week or two weeks (`PlanRange`, a cookie per device; e2e sign-ins start on today's week), never more than 2 past days
  (`?earlier=1` shows the rest of this week). A rolling range crosses weeks, so a day's links carry its own week (`PlanModel.WeekOf`) and htmx answers go through `PlanBehindAsync`.
  A meal's `serve_time` (HH:mm, `:serveTime`, anyone may set it; a dish reports and sets its meal's) is what the start sheet eats at by default and what the Cook tab works back from ("Start by 2:01 pm · Out of the fridge").
  **Pizza nights** (ADR-0016): a dough is a recipe with `bases` and `base_mm`, and a pizza meal is its RECIPE entry with `MealEntry.pizza`. Dough and toppings go by area for the number made (`PizzaAmounts`, mirrored in
  `cook-calc.js`), never by who's eating; how many are that night and what's left over is `PizzaRules`. The page is `/mise/plan/{week}/pizza` (`PizzaForm`), saved pizzas on their meal's page (`MealKinds`, `/mise/meals/{id}/kinds/…`; `/mise/pizzas` goes there); a meal that's the same for everyone has favourites the same way (`MealForm.KeepAll`, `KindText.AsKinds`), with what's picked from its dishes and how well done the roast is (`SavedPizza.made`, `FavouriteMade`: what has gone from the recipe since is as usual). A step's `{size}` and `{count}` read as the night's (a dough by itself: its bases at the servings shown, `PizzaAmounts.Bases`). It's never a dish or a cook-once offer.
  **Meals made of parts** (ADR-0017, `SavedMealService`, `/mise/v1/saved-meals`, page `/mise/meals`): a saved meal is parts, each with choices; one where every part has one fixed thing is the old saved meal and is planned
  with a press (`:planSaved`, the `s:` pick). Anything else has `has_choices` and opens `/mise/plan/{week}/meal/{id}` (`PlanMeal`, `MealForm`: ticked lines travel packed in the form, `MealPick`); `/mise/plan/{date}/chosen/{entry}` changes what was chosen (`:chosen`).
  A choice is an `Ingredient` whose `meal` (`MealLine`) says its part, its recipe, and whether it's made or bought. `ChosenMeals` (pure) turns what's chosen into entries: what's made is the meal's own recipe or a dish (`for_choice`), the rest are `MealEntry.lines`, bought for
  one × who's eating and the leftovers (`MealServings.LinesFor`, `CookedFor.Lines`: never the extra to freeze or a batch's rest) or the number made. What several are made on never comes from the freezer. With nothing of its own to cook it's a NOTE with the meal's name, cooked from its `cook_recipe_id` if a dish is made. `PartKinds` is the one table of how each kind of part goes. What's planned keeps its own copy: never read the saved meal for it.
  What's made for everyone can say what's picked from its own "pick from" groups and how well done it is (`MealChosen.made`, `MealMade`): each goes on its own meal or dish. `back=` brings the page back to the start sheet (`StartSheetLink`).
  `several` makes several, each its own: `sized` is pizza (a base by area), otherwise burgers. `PizzaCook` puts in the steps (toppings ready, garnish after the last bake, set out), mirrored in `cook-calc.js`. The page is made in `/mise/meals/{id}/parts` (`MealPartsForm`).
  The old pizza page is only for a home with a dough and no Pizza meal, and for pizzas planned before. Searches put meals first (`MealSearch`, `mise.meals_first`): the add sheet, Recipes, Foyer's search and what-can-we-make (`MealMatches`). `PartOfMeals` says what a recipe is part of and offers what it might be.
  `SetMealEntryPizza` goes through `ChangeChosenAsync` too. `:planSaved` takes the page's `entry_id` (pressed twice, planned once); `SavedMeal.revision` stops one change undoing another.
  Fifteen come with Mise (`Recipes/starter-meals.json`, `StarterMeals`, `/mise/meals/starters`); `JoinMeals` offers to make alike ones into one, previewed. Never add, join or change one by itself.
- **Icons** — a recipe or saved meal in a list shows what it's made with: `EquipmentText.RecipeIcon(shown_equipment)`, the plain recipe icon when that isn't known (the flame is only for Start cooking). A planned
  meal's is `MealText.Icon`, where freezer, leftovers, takeaway, quick and pizza keep their own. A saved meal's `shown_equipment` is worked out once, by `SavedMealRules.ShownEquipment`. Offline gets the names and shapes in `/offline/data`.
- **Freezer** — `FreezerGrpcService` (`freezer.proto`): batches of pre-made meals, optionally linked to a recipe.
  An entry is a recipe *or* a freezer batch. Planning a freezer meal **deducts** portions at once (a candidate only
  when chosen) and removing it puts them back; a freezer meal reaches the shopping list only through its batch's
  `finish_recipe_id` (the recipe that finishes it, "Cook spaghetti"; cleared if that recipe is deleted), bought for its
  `servings_needed`; cooking the meal cooks that recipe (`MealCooking.RecipeToCook`, `StartCookingModel.CookRecipeId`, mirrored in
  `offline-cook.js`), and "Still needs: …" (`Plan/StillNeeds`) shows wherever the batch or meal does. A recipe meal's
  `extra_to_freeze` is bought for, and `:cook` turns it into a new batch. Over 3 months old is flagged stale.
  `portions` is always the total left; `portions_per_container` (0 = not recorded) only says how they're packed
  (`PlanView.Containers`). `part` says what was frozen when it isn't the whole meal ("Just the ragu, no pasta") and shows
  wherever the batch or its planned meal (`MealEntry.frozen_part`) does. The recipe picker is `Ui/SearchSelect`: a
  `<details>` of radios that `assets/js/search-select.js` adds a search box to.
- **Pantry** — `PantryGrpcService` (`mise.pantry.v1`): a have-it list (pantry/fridge/freezer/garden, no counts); garden
  items count only while `in_season`. The freezer location is single frozen ingredients (peas, puff pastry), not Freezer batches; sections show pantry, fridge, freezer, garden. Any member may edit it. `IngredientMatch` (whole words, plurals folded) drives
  `RecipeService.MatchRecipes` ("what can we make") and pre-ticks the shopping list; a stored tick or untick for
  those days overrides it (`shopping_home`).
- **Product links** — `ProductLinkService` (`mise.products.v1`, `/mise/v1/product-links`): the shop product an ingredient is bought
  as, the household's default or one recipe's own, one per store with one marked usual. The first linked is everyone's; a recipe's
  own is ticked by default only when there's already one. `IngredientNames` (amounts, preparation and spellings dropped) lets butter's link do for "melted butter"; brown, unsalted or dried stay different.
  `GetProductCoverage` (`ProductCoverage`, pure) lists the recipes' ingredients without a product for `/mise/products`, with links they may be another name for ("Buy it for sugar too"): suggested, never assumed, and "Not the same" (`products_not_same`, plain names) stops it. `ProductAddress` reads store, stockcode,
  name and pack size from the pasted address alone (nothing is fetched). `ShoppingListBuilder` groups by product, so a recipe's
  own product is a separate line (key `ingredient#product`), and `ProductPacks` rounds up to packs. Pages: `/mise/products`,
  `/mise/recipes/{id}/products`.
- **Coles flag** — `Coles:Enabled` (`ColesOptions`, read with `IOptionsSnapshot`; the household's to change, `mise.coles` in Settings; off by default, ADR-0001 D6) gates the Coles integration:
  `SHOPPED_VIA_COLES` and the shopping list's `coles_trolley` (`mise.shopping` only): `ColesTrolleyLink` (pure) writes the `coles.com.au/ext-cart` address that fills the
  trolley in the family's own browser ("Send to Coles", `SendToColes.razor`), one line per product still to buy, never an unanswered "Check you have these" item. Coles **adds** to the trolley, so `:sendToColes` remembers the packs sent and the meals they were for (`shopping_sends`) and gives only the difference; never show the address without recording it. Plain product links to Coles are not behind it. New Coles code must check it.
  "Find on Coles" (`/mise/products/search`, D9): `SearchProducts` asks the partner search named by `Coles:SearchPartner` (empty = none; `Coles/ProductSearch`, token in memory only) and
  `ProductRanking` orders it; one tap links one. Everything found is kept and the same words answered from it for 30 days (`ProductCache`; `shop_products` by store and stockcode). Photos load in the browser from `productimages.coles.com.au` (tests route it). The page searches by htmx on load, never when only fetched ahead. Tests swap `IProductSearch`: never call the real one. For the rest (D8), `/mise/products/find`
  remembers the ingredient in an hour's cookie (`FindingProduct`) and opens Coles' own search (Mise never asks Coles itself); `/mise/products/shared` (the manifest's `share_target`, and the "Save to Mise"
  bookmark) fills in the link form from the address sent back. It's a GET: it must never save.
  `Coles:PartnerHost` (default `mise`) is the name that link gives as where the visit came from; any works. On in `deploy/docker-compose.yml`.
- **People** — `PeopleService` (`mise.household.v1`, `people.proto`): who eats here, with portion, age (stored as `birth_year`, so it keeps up; never ask for a birthday), allergies, dislikes and a
  descriptive role (permissions still come from the sign-in's claims). A sign-in Mise hasn't met is made a new person the first time it asks
  who eats, never somebody already here by name (ADR-0014); parents unlink, link and merge. Absences mark someone out for a
  date and slot (a child only themselves). An entry's empty `eater_ids` means everyone home who isn't named on another
  planned meal in that slot; servings are worked out on read from their portions unless `servings_override` is set, and
  freezer portions follow. `FoodWarnings` flags allergies (one-word foods also match word endings) and dislikes on the
  recipe page, the add sheet and the plan (`WarningText`, `FoodAlerts`); warnings never block anything.
- **Roasting** — `CookingGrpcService` (`mise.cooking.v1`): editable roast profiles (bench, optional first stage,
  minutes/kg and probe °C per doneness, rest) seeded from sourced MLA / Australian Pork / FSIC figures in the
  `PantryAndRoasting` migration. A recipe links one via `roast_profile_id`. `/mise/recipes/{id}/prep` is the start sheet
  (who's eating, servings, weight, doneness, serve time), opened by "Start cooking" on the recipe and the plan, lists everything needed at the amounts being cooked, by dish (`CookNeeds`, mirrored in `offline-cook.js`);
  `GetCookPlan` (`CookPlanner`) times each step from its rule and `RoastCalculator`, worked back from the serve time
  (or forward from now); `start=1` is "Ready to start", a POST that starts a cook session. Started now, nothing is timed before now: what needs the oven waits for it (`CookPlanner.HeatsFor`, mirrored in `cook-calc.js`).
  The sheet's bar (`.start-sheet__actions`) is always in sight. Times follow every change by htmx; "Update the times" shows only without JavaScript or after a failed update, and `panel.js` keeps an update from replacing what's being typed or pressed. A planned roast keeps its weight and doneness
  (`MealEntry.weight_grams`/`doneness`, `:roast`, the day sheet's "Meat weight"; off the pack on the shopping list, `PackWeight`, `weight_only`, on the line `RoastMeat` says is the meat, else by the dish; a dish's is its own): the start sheet defaults to them and
  starting saves the weight used back, and the Cook tab, start-by reminders and `CookPlanner.Together` (a weighed roast dish) plan from them. `assets/js/roast-timer.js`
  only adds countdowns and chimes (shared with cook mode through `cook-sound.js`); bench time is capped at 2 hours (FSANZ).
- **Cook sessions** — `CookSessionGrpcService` (`cook_sessions.proto`, `/mise/v1/cook-sessions`): several members cook one
  recipe together, claiming steps, ticking ingredients and running shared timers. A session stores its **inputs**, not a
  plan (recipe, optional meal entry, servings + extra to freeze + `later_servings` (its planned leftovers), weight, doneness, serve/start time) plus per-person state
  in native tables; every read re-plans through `CookPlanner`.
  Cooking a meal with dishes cooks its other recipes too (`cook_session_dishes`, fixed at the start): `CookPlanner.Together` merges their steps in
  clock order, all ready at the serve time, numbered as one; a dish needing its own weight is left out unless its planned dish keeps one, and `only_this_recipe` cooks one alone. Opened from a recipe (no meal), the start sheet's "Cook with…" adds a saved meal's other recipes or any side as `extra_dishes` (`AdHocDish`: picks, a roast's own weight), stored as session dishes like a meal's; nothing is planned or bought, and the offline sheet doesn't offer it. "Add a side" is only there when the recipe `offers_sides` (`Recipes/Sides`: its `sides_offer`, else its course, else a dessert, sauce or side tag). Yolks without their whites (or the other way) come back as `CookPlan.leftovers` with the recipes that use them (`EggParts`; only from `GetCookPlan`, not offline). Each mutation is one transaction that first bumps
  `cook_sessions.version` (the row lock that serialises concurrent cooks), then `CookSessionNotifier` sends
  `changed(id, version)` to the hub. `/mise/hubs/cook` (`CookHub`, ADR-0004) is **notify-only**: one client method, `Watch`,
  never a state change and never a circuit. Cook mode (`/mise/cook/sessions/{id}`, `/steps`, `/ingredients`, `/finish`,
  `/timeline`; `CookLayout`) is one `#cook-live` region; every action is a form post (`Web/CookEndpoints.cs`) that htmx
  swaps in, and `assets/js/cook-live.js` re-fetches it when a newer version arrives and counts timers down from
  server end times. The last step's "Finish" ends an ordinary cook in one press (`CookSessionModel.ReadyToFinish`, mirrored in `offline-cook.js`'s `canFinish`), or, `mise.finish_asks` minutes or more before the plan's time to eat, asks "Finish now?" on `/finish`; with extra to
  freeze, or a step or timer still going, it opens `/finish`. Either way the finisher lands on `/mise/cook?finished=`. Finish goes through `Plans/MealCooking`, the same code as `:cook`: marking cooked and freezing the
  extra need `mise.freezer`. The Cook tab is `/mise/cook` (tonight, cooking now, join); "What can we make?" is
  `/mise/what-can-we-make`.
- **The board** — ADR-0014, `CookBoard`: cook mode from 48rem wide and 30rem tall (`.cook-wide`; the phone's is `.cook-narrow`), two columns from 56.25rem. `CookUpNext` has what's next and what to get ready (`CookReady`, pure: only
  what the plan says), `CookRings` the session's and the kitchen's timers (`TimerRing`; the scripts empty it through `miseCook.empty`), `CookTimeStrip` the cook to scale (`CookStrip`, pure). What scrolls has
  `data-keep-scroll` with its step in it, so a swap leaves it where it was.
- **Photos** — ADR-0015, `RecipePhotoService` (`recipe_photos.proto`), `Recipes/RecipePhotos.cs` (the rules), `Web/RecipePhotoEndpoints.cs`, `assets/js/photos.js`. Of the dish (the first is the main one, `recipe.Main()`) or of a step, made again in
  two sizes by `PhotoMaker`. The pictures are files (`IFiles`, Foyer's ADR-0024), named by `RecipePhotoFiles`, never in the database: put before the row, and let go (`LetFilesGoAsync`) in the transaction that removes it. Whether adding is offered is `PhotosOffered`. A photo follows its step by `RecipeStep.photo_ids`, else by the step's words. Any `<img>` of one has `data-photo` in a
  `[data-photo-box]`, so it's hidden when it can't load. Never give one to a model or a company.
- **Notes for next time** — ADR-0020, `RecipeNoteService` (`recipe_notes.proto`), `Recipes/RecipeNoteGrpcService`, `Web/NextTime*`. Anyone leaves a note, on the finish form, the Cook tab after a cook, or the recipe; the latest is
  on the start sheet, offline too (`Recipe.latest_note`). One written at the finish with no room for it waits with its cook (`note_waits_for_recipe_id`), and the page after says so. Every change to a recipe that Mise suggests is a stored set (`recipe_changes`, waiting, made, put back), from a cook by rule (`CookOffers`, worked out only as it finishes: a step given longer, picks made twice
  running, a roast's weight) or from Lumen (`ImproveUse`, whose `Read` decides what's kept). `RecipeChanging` makes or puts back line by line, and leaves a line edited since. Nothing changes until somebody with `mise.recipes` says so, and every box starts
  unticked. Notes are family words: never in a log, a trace or an error. "5 more minutes" (`AddCookTimerTime`, `mise.timer_more`) keeps `added_seconds`, which is what the first rule reads; offline its timers stay on the phone, so they offer nothing.
- **Step timing rules** — `Recipe.method` (`RecipeStep` + `StepTiming`) stored as `recipe_steps.timing_*`: none /
  fixed / per kg / roast guide stage (bench, oven, rest). `steps` stays a read/write text mirror for old clients.
  "Start cooking" is `ButtonVariant.Start` (yellow) with the icon of what the recipe is mainly made with (`EquipmentText.Icon(shown_equipment)`): what someone said (`equipment`), else what
  `RecipeEquipment.Find` reads in its steps, kept in `equipment_found` as plans don't load steps (null = worked out at the next start: a new rule needs a migration that clears it).
  A step may name an `appliance` (oven, air fryer) and `celsius` (0 = as it is). `CookPlanner.Heat` follows each appliance through a
  meal's steps (one shared oven) into `CookPlan.heat` (on early enough to heat, up/down, off) and `clashes`; a roast's own steps already
  say on and down, so those aren't repeated, and a roast alone gets no "off". Mirrored in `cook-calc.js`.
- **Asking Lumen** — ADR-0012, `Cooking/Help`, `CookHelpService` (`cook_help.proto`), `Web/CookHelp*`. Lumen in cook mode's bar (no card on the step): words or a photo, asked through `IModels` (`mise.cook_help`).
  What's sent is only what `CookHelpContext` names; photos are made again by `PhotoMaker`; words and photos are kept encrypted, for the asker alone, and go with the cook. Never let a model say meat, poultry, seafood, eggs or reheated food is done or
  safe: `FoodSafety` answers or replaces it. The sheet is in `#panel-host` beside `#cook-live`, never in it. Tests use `MockGateway` and `TestPhotos`, never a real model or photo.
- **Over several days** — ADR-0011. A `LONG_WAIT` step (up to 28 days, with a range) splits a recipe into hands-on parts; `PartSchedule` (pure, clock time in the home's
  zone) places them back from the serve time and `CookPlannerOverDays` plans the steps, mirrored in `cook-calc.js`. Parts are worked out on read (`MealParts`): only "moved to" and
  "done at" are stored (`meal_entry_parts`). `Week.early_parts` are the ones done that week for any later meal; the plan shows them on their own day (`DayPlan.Parts`, `PartCard`, `AheadToday`), the list says
  `needed_by`, and the kind `early_steps` reminds. Too late says `ready_from` and never blocks. A cook session **rests** between parts (`CookSession.resting`, `CookResting`): it isn't "Cooking now",
  and claiming the next part's first step wakes it. One with no planned meal is timed by `CookPlanner.TogetherWhenReady` (its serve time gives way to its waits, counted from what's done so it stays put)
  and reminded of by `NotificationScheduler.RestingAsync`, once per part; one with a meal only by its meal. `reminds_me` says whether the page may promise it. `LongWaitPhrases` only offers "Make it a long wait" in the editor.
- **Cook ahead** — ADR-0019. A planned meal may be cooked on an earlier day (`cook_ahead_on`/`cook_ahead_at`, `:cookAhead`, `SetMealEntryCookAhead`; `cook_ahead` on `:planAcross`). Only the day and start time are
  stored; **ask `MealEntryEntity.CookedOn`, never `Date`, for the day something is cooked** (leftovers' age, shopping, reminders, calendar). `CookAheads` has the rules (which days, moving, why none sooner),
  `MealPreps` works out `Week.preps` (the prep day's cards) and `prep_clashes` (oven heats; warns, never blocks), `CookedAhead.Of` folds away waits after the cooking (mirrored in `cook-calc.js`), `PrepText` has the words.
- **Two measures** — ADR-0010. "500 g flour (4 cups)": a line's `second_quantity`/`second_unit` are the first amount measured another way. The line decides which is first: no setting.
  `SecondMeasure` reads one from brackets only when sure (not each, pack, per, range, drained or "made from"). Both scale (`AmountText.Scaled`); shopping, packs and the pantry use the first only.
  A recipe's `makes_quantity`/`makes_unit` ("2 large tubs") scale too: `MakesText`.
  `AmountText` is the only thing that says an amount ("4 cups", "1 cup", "1.13 kg", never "0"): use it, or `Partials/Amounts.razor`, on a screen.
- **Amounts in steps** — ADR-0010. `Dissolve the {yeast}.` reads "Dissolve the 3 g (1 tsp) yeast." (`StepText`). `RecipeStep.text` is as written, for the editor; **show people** `shown_text`, a plan's
  `CookStep.text` (scaled) or `StepText.Show`, never `text`. An unknown or unclear name is refused on save; one that goes missing later reads as the name.
- **Reading old lines again** — `dotnet run --project tools/Mise.ReadAgain` takes lines, or a COPY of what's stored, on stdin and lists what would read differently. It changes nothing; how to feed it is at the top of its `Program.cs`.
- **How much can be made** — `Recipe.amounts` (`Batches`, mirrored in `cook-calc.js`): for who's eating, or whole batches only; left alone, one that says what it makes is whole batches.
  The start sheet and recipe page then ask how many batches (`BatchPicker`: 1, 2, 3 or a size typed, "1½", read by `Batches.Asked`) and no people, and `MealServings` takes a planned meal up to whole batches unless its servings were typed.
  In the editor, what most recipes never need (makes, amounts, equipment, sides, roast timer) is under **Advanced**, closed, with `RecipeForm.AdvancedText` on its line.
- **Starter recipes** — `Recipes/starter-recipes.json` (`StarterRecipes`): a dozen that show what a recipe can do, with their Coles products and a saved meal. `/recipes/starters` copies the ticked ones into
  the household's own (`:add`), never by itself, never over a recipe of the same title or a product already chosen. In our own words: nothing copied from a site, no photos (they load from Coles by stockcode).
- **Reading a line** — `IngredientParser` keeps the line as written; `IngredientPreparation` puts what the cook does in the note ("chopped almonds" is almonds, chopped) and leaves forms it's bought in (ground, shredded, roasted, canned).
- **Pick from these** — an ingredient line may sit in a `pick_group` (`picked_by_default` or offered); in the ingredients box a
  `Pick from Vegetables:` line starts a group and `?` marks one offered. `Pick one from Chicken:` (`pick_one`) is one thing or another: exactly one is used, the usual unless another is picked (picks that don't mention the group still buy it; boxes marked `data-pick-one` untick each other). `IngredientChoices` spots "thighs or breast" lines and the editor offers "Make this a choice", never by itself. `IngredientPicking` is the one rule (mirrored in `cook-calc.js`):
  `MealEntry.picks` (`:picks`, the day sheet) drive the shopping list; the start sheet ticks them (`pick`/`picks_posted`); a cook session
  stores what was picked for it and each dish at the start (`picks text[]`, null = the recipe's defaults). Cooking the whole meal, the start sheet
  shows each dish's groups too (`dpick` = `{dish entry id}:{name}`, `dpicks_posted`), sent as `dish_picks` (GetCookPlan's POST form, StartCookSession);
  starting saves a changed dish's picks back to it (`SetMealEntryPicks`; offline, queued). `:planAcross` copies its `picks` to each recipe day.
- **Notifications** — sent by Foyer (`INotifier`; its guide says how): Mise has `NotificationKinds.All`, which Foyer's page lists with a switch each, and
  says when one is due. `NotificationWorker` runs `NotificationScheduler` every 30 s (start-by 15 min ahead and at the time, worked back like the Cook
  tab, a freezer meal from its finishing recipe; thaw by each person's lead; cook-session and kitchen timers done; `NotificationRules.CookAlerts` heat
  changes). Plan activity (suggest, vote, choose) is a `plan_news` row saved with the change itself (`NotifyAsync`, before the commit); `PlanNews` (`IDueWork`) tells the others, never whoever did it, and lets go of what's over an hour old. `Listeners` turns Foyer's
  sign-ins into Mise's people. On trial beside the worker, `Reminders` (an `IDueWork`) runs the same scheduler only when something's due and tells nobody: `ReminderTrial` notes when each
  found one (`reminder_trial`) and logs what differs. So each round asks `moments.IsDue`, which notes a time still to come, and its queries fetch what's coming, not only what's due. Start-by and thaw go to a meal's cooks (`cook_person_ids`, `:cooks`, the day sheet's `CooksForm`), else everyone with it on.
  Everyone who can open Mise is told, on their list under Foyer's bell, and Foyer sends it to the phones that have it on. A kitchen timer's notice cleared on its own dismisses the timer (`KitchenTimerNews`, only if it's still
  done at that same time); "Clear all" and opening don't. Anything that stops a timer, gives it more time or finishes a session withdraws what was told (`KitchenTimers.About`, `CookNotices`). So does taking a meal
  off the plan, skipping, moving, cooking or starting it, or changing its serve time or roast (`MealNotices`): a new way to do any of those must too.
- **MCP** — ADR-0008, at Foyer's one address `/mcp`. Mise's tools (`Mcp/*Tools.cs`, listed in `KitchenGuide`) run in the front and call `MiseApiClient` as
  the person asking, so roles and validation stay the API's: never give a tool the database or a service only Mise's own container has. Every RPC has a tool:
  name it in the tool's `[Rpc(...)]`, with every other method the tool calls (the API refuses an assistant any it doesn't name), and give its read-only or destructive hint (`McpTests` fails otherwise).
- **Import** — `RecipeImporter` reads schema.org Recipe JSON-LD. Outbound fetches go through `SafeHttp`, which
  refuses private/loopback addresses at connect time (including redirects): Mise is internet-facing.

## Coles trolley integration

Decided in `docs/mise/adr/0001-coles-trolley-integration.md`. Mise produces the shopping list as stockcodes and quantities, and a link (D7) that fills the trolley when a parent opens it. A browser extension is the fallback, not built: in the family's logged-in coles.com.au tab it would apply the list through the undocumented `PATCH /api/bff/trolley/store/{storeId}` endpoint. The quantity **sets** the line total, so read the trolley first and re-read it to confirm. Mise never stores Coles credentials. Product links are the fallback.
