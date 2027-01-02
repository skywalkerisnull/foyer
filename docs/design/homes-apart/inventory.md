# Inventory for keeping homes apart

Written from the code as built and a database just made. Don't edit it, run this again:

```bash
dotnet test tests/Foyer.IntegrationTests --filter "FullyQualifiedName~InventoryTests" -- xUnit.Explicit=only
```

What becomes of each thing is said in `tests/Foyer.IntegrationTests/HomesApart/Whose.cs`. The tests there fail for anything new that has no answer, so that list is always whole; this page is as it was when it was last written. The steps are those of [the plan](../homes-apart.md).

## Tables

| Schema | Tables | Installation's | Both, to be split | A household's | Not yet kept apart | Foreign keys that take the household | Unique indexes that need it and haven't |
|---|---|---|---|---|---|---|---|
| feeding | 32 | 4 | 0 | 28 | 0 | 62 | 15 |
| home | 59 | 15 | 5 | 39 | 0 | 79 | 17 |
| mise | 62 | 1 | 0 | 61 | 0 | 180 | 19 |
| potager | 31 | 3 | 0 | 28 | 0 | 104 | 10 |
| prospera | 76 | 1 | 0 | 75 | 0 | 192 | 14 |
| tablinum | 24 | 1 | 0 | 23 | 0 | 74 | 5 |
| **All** | **284** | **25** | **5** | **254** | **0** | **691** | **80** |

With the home in them and an old key still beside the new: `feeding.AppSettings`, `feeding.Babies`, `feeding.ChartInsights`, `feeding.ChatConversations`, `feeding.ChatMessages`, `feeding.Events`, `feeding.FeedingEntries`, `feeding.FoodPlans`, `feeding.FoodReactionFoods`, `feeding.FoodReactions`, `feeding.MealComponents`, `feeding.MealLogs`, `feeding.Meals`, `feeding.Measurements`, `feeding.MedicationDoses`, `feeding.Medicines`, `feeding.MedicinesForBabies`, `feeding.PumpSessionSegments`, `feeding.SleepSessions`, `feeding.SolidFoodClassifications`, `feeding.SolidFoodHierarchy`, `feeding.SolidFoodLogs`, `feeding.SolidFoods`, `home.assistant_acts`, `home.assistant_asks`, `home.assistant_grants`, `home.calendar_events`, `home.calendars`, `home.cleared_attention`, `home.climate_months`, `home.connections`, `home.feature_choices`, `home.heard_back`, `home.home_months`, `home.lumen_conversations`, `home.lumen_drafts`, `home.lumen_messages`, `home.lumen_use`, `home.memberships`, `home.merge_requests`, `home.merges`, `home.model_use`, `home.moves`, `home.moving_jobs`, `home.notices`, `home.notification_choices`, `home.notifications_sent`, `home.people`, `home.person_access`, `home.push_devices`, `home.setup_own_steps`, `home.setup_steps`, `home.sign_ins`, `home.weather_days`, `home.weather_hours`, `home.weather_place`, `tablinum.battery_changes`, `tablinum.bin_changes`, `tablinum.bin_holidays`, `tablinum.bin_turns`, `tablinum.bins_out`, `tablinum.bookings`, `tablinum.consumables`, `tablinum.job_things`, `tablinum.job_uses`, `tablinum.jobs`, `tablinum.moving_answers`, `tablinum.paper_files`, `tablinum.papers`, `tablinum.purchases`, `tablinum.room_checks`, `tablinum.rooms`, `tablinum.rounds_before_move`, `tablinum.work`, `tablinum.work_uses`, `potager.areas`, `potager.beds`, `potager.beds_before_move`, `potager.chore_records`, `potager.chores`, `potager.fill_notices`, `potager.fills`, `potager.frost_nights`, `potager.grounds`, `potager.harvests`, `potager.job_ticks`, `potager.map_moves`, `potager.months_before_move`, `potager.moving_answers`, `potager.planting_moves`, `potager.plantings`, `potager.plantings_before_move`, `potager.plants`, `potager.seed_packets`, `potager.sow_notices`, `potager.spray_beds`, `potager.spray_grounds`, `potager.spray_plantings`, `potager.spray_products`, `potager.spray_waits`, `potager.sprays`, `potager.supports`, `mise.absences`, `mise.coles_sends`, `mise.cook_help_drafts`, `mise.cook_help_messages`, `mise.cook_help_photos`, `mise.cook_help_uses`, `mise.cook_once`, `mise.cook_session_cooks`, `mise.cook_session_dishes`, `mise.cook_session_steps`, `mise.cook_session_ticks`, `mise.cook_session_timers`, `mise.cook_sessions`, `mise.files_to_remove`, `mise.freezer_batches`, `mise.kitchen_timers`, `mise.meal_entries`, `mise.meal_entry_cooks`, `mise.meal_entry_eaters`, `mise.meal_entry_parts`, `mise.meal_lines`, `mise.meal_votes`, `mise.moving_answers`, `mise.pantry_items`, `mise.people`, `mise.pizza_made`, `mise.pizza_toppings`, `mise.pizzas`, `mise.plan_news`, `mise.product_links`, `mise.product_search_results`, `mise.product_searches`, `mise.products_not_same`, `mise.recipe_change_lines`, `mise.recipe_changes`, `mise.recipe_ingredients`, `mise.recipe_notes`, `mise.recipe_photos`, `mise.recipe_steps`, `mise.recipes`, `mise.reminder_trial`, `mise.roast_timings`, `mise.saved_meal_choices`, `mise.saved_meal_dishes`, `mise.saved_meal_parts`, `mise.saved_meals`, `mise.shop_products`, `mise.shopped_weeks`, `mise.shopping_began`, `mise.shopping_checks`, `mise.shopping_got`, `mise.shopping_home`, `mise.shopping_send_shares`, `mise.shopping_sends`, `mise.shopping_starts`, `mise.takeaway_places`, `mise.week_change_meals`, `mise.week_changes`, `prospera.account_csv_mappings`, `prospera.account_number_keys`, `prospera.account_numbers`, `prospera.account_offsets`, `prospera.account_rate_steps`, `prospera.account_shares`, `prospera.account_terms`, `prospera.assistant_agreements`, `prospera.assumptions`, `prospera.bank_categories`, `prospera.bill_reminders`, `prospera.budget_accounts`, `prospera.budgets`, `prospera.calendar_hidden_categories`, `prospera.category_rules`, `prospera.changed_fields`, `prospera.envelope_accounts`, `prospera.envelope_amounts`, `prospera.envelope_categories`, `prospera.envelope_moves`, `prospera.envelopes`, `prospera.feed_accounts`, `prospera.feed_banks`, `prospera.feed_connections`, `prospera.feed_ids`, `prospera.feed_left_out`, `prospera.feed_paces`, `prospera.feed_pending`, `prospera.feed_turns`, `prospera.goals`, `prospera.holding_entries`, `prospera.household_version`, `prospera.import_answers`, `prospera.import_given_ids`, `prospera.import_recognised`, `prospera.imports`, `prospera.movement_words`, `prospera.owed_openings`, `prospera.pay_details`, `prospera.payment_answers`, `prospera.people`, `prospera.person_tax`, `prospera.reconciliation_ticks`, `prospera.reconciliations`, `prospera.recorded_values`, `prospera.recurring_amounts`, `prospera.recurring_dismissals`, `prospera.recurring_exceptions`, `prospera.recurring_items`, `prospera.rental_details`, `prospera.rental_flows`, `prospera.rule_counts`, `prospera.scenario_change_owners`, `prospera.scenario_changes`, `prospera.scenarios`, `prospera.securities`, `prospera.security_past_codes`, `prospera.security_prices`, `prospera.security_splits`, `prospera.sent_forms`, `prospera.share_report_numbers`, `prospera.share_report_recognised`, `prospera.share_reports`, `prospera.transaction_splits`, `prospera.transactions`, `prospera.week_changes`.

### The installation's

| Table | Why |
|---|---|
| feeding.DataProtectionKeys | keys of the app Feeding was. Nothing writes it now |
| feeding.DistributedCache | a cache of the app Feeding was. Nothing writes it now |
| feeding.SeedHistory | which seeds ran, in the app Feeding was |
| feeding.__EFMigrationsHistory | which migrations have run |
| home.__migrations | which migrations have run |
| home.due | when each piece of work is next due, the homes' and the installation's own: whose, which and when, and nothing of what. The loop asks for every home at once, and opens one at a time |
| home.files | the file store, when it's the database: as in any other store, a file's name says whose it is, and only the store reads it |
| home.files_looked_at | when each part's folder was last tidied: one round over the store |
| home.files_mark | whose the file store is: this installation's |
| home.households | the list of homes. Reached through functions alone |
| home.kept_sign_ins | a browser's session, found by its random id. An account's sessions are ended across its homes (ADR-0029). Gains which home it's for |
| home.running_parts | which parts are set up here, and which container runs each |
| home.server_marks | what Foyer notes for itself: which gateway the yeses were for, and whose the files from before homes are |
| home.server_setting_changes | the history of those |
| home.server_setting_values | what the server's files and whoever runs Foyer say of a setting, for every home |
| home.server_settings_version | moves with each of those |
| home.setting_trials | trials of the installation's own settings |
| home.used_proofs | proofs that are good once, and used: random, and gone in minutes |
| home.vapid_keys | one push key for the installation, or phones would need signing up again |
| mise.__EFMigrationsHistory | which migrations have run |
| potager.__migrations | which migrations have run |
| potager.plant_figures | the figures as each release shipped them, to tell what a home has changed. Nothing in it is a home's |
| potager.plant_months | when each plant is sown in each climate, as each release shipped it. Only a migration writes it: a home that takes them, or has its own, has them on its `plants` |
| prospera.__EFMigrationsHistory | which migrations have run |
| tablinum.__migrations | which migrations have run |

### Both today, to be split

| Table | Why |
|---|---|
| home.parts | what's running is the installation's; on or off, and who may open it, is a household's |
| home.setting_values | the server's files' and Running Foyer's rows are the installation's; a home's, a child's or a person's are a household's |
| home.setting_changes | the history of those, split the same way |
| home.settings_version | one row for the installation and one for each home |
| home.settings | from before setting_values: models chosen and agreed to are a household's, the gateway's recipient is the installation's |

### A household's

Everything a home wrote, chose or was told, and what was worked out or fetched for it.

- **feeding** (28): `AppSettings`, `Babies`, `ChartInsights`, `ChatConversations`, `ChatMessages`, `EnvironmentReadings`, `Events`, `FeedingEntries`, `FoodClassifications`, `FoodPlans`, `FoodReactionFoods`, `FoodReactions`, `HeldFiles`, `MealComponents`, `MealLogs`, `Meals`, `Measurements`, `MedicationDoses`, `Medicines`, `MedicinesForBabies`, `PumpSessionSegments`, `PumpSessions`, `RecordsVersions`, `SleepSessions`, `SolidFoodClassifications`, `SolidFoodHierarchy`, `SolidFoodLogs`, `SolidFoods`
- **home** (39): `access_changes`, `assistant_acts`, `assistant_asks`, `assistant_grants`, `calendar_events`, `calendars`, `changing_people`, `cleared_attention`, `climate_months`, `connections`, `feature_choices`, `heard_back`, `home_months`, `homes`, `lumen_answering`, `lumen_conversations`, `lumen_drafts`, `lumen_messages`, `lumen_use`, `memberships`, `merge_requests`, `merges`, `model_use`, `moves`, `moving_jobs`, `notices`, `notification_choices`, `notifications_sent`, `people`, `person_access`, `push_devices`, `sent_changes`, `setup_own_steps`, `setup_steps`, `sign_ins`, `taken_back`, `weather_days`, `weather_hours`, `weather_place`
- **mise** (61): `absences`, `coles_sends`, `cook_help_drafts`, `cook_help_messages`, `cook_help_photos`, `cook_help_uses`, `cook_once`, `cook_session_cooks`, `cook_session_dishes`, `cook_session_steps`, `cook_session_ticks`, `cook_session_timers`, `cook_sessions`, `files_to_remove`, `freezer_batches`, `kitchen_timers`, `meal_entries`, `meal_entry_cooks`, `meal_entry_eaters`, `meal_entry_parts`, `meal_lines`, `meal_votes`, `moved`, `moving_answers`, `pantry_items`, `people`, `pizza_made`, `pizza_toppings`, `pizzas`, `plan_news`, `product_links`, `product_search_results`, `product_searches`, `products_not_same`, `recipe_change_lines`, `recipe_changes`, `recipe_ingredients`, `recipe_notes`, `recipe_photos`, `recipe_steps`, `recipes`, `reminder_trial`, `roast_profiles`, `roast_timings`, `saved_meal_choices`, `saved_meal_dishes`, `saved_meal_parts`, `saved_meals`, `sent_changes`, `shop_products`, `shopped_weeks`, `shopping_began`, `shopping_checks`, `shopping_got`, `shopping_home`, `shopping_send_shares`, `shopping_sends`, `shopping_starts`, `takeaway_places`, `week_change_meals`, `week_changes`
- **potager** (28): `areas`, `beds`, `beds_before_move`, `chore_records`, `chores`, `fill_notices`, `fills`, `frost_nights`, `grounds`, `harvests`, `job_ticks`, `map_moves`, `months_before_move`, `moved`, `moving_answers`, `planting_moves`, `plantings`, `plantings_before_move`, `plants`, `seed_packets`, `sow_notices`, `spray_beds`, `spray_grounds`, `spray_plantings`, `spray_products`, `spray_waits`, `sprays`, `supports`
- **prospera** (75): `account_csv_mappings`, `account_number_keys`, `account_numbers`, `account_offsets`, `account_rate_steps`, `account_shares`, `account_terms`, `accounts`, `assistant_agreements`, `assistant_calls`, `assumptions`, `bank_categories`, `bill_reminders`, `budget_accounts`, `budgets`, `calendar_hidden_categories`, `categories`, `category_rules`, `changed_fields`, `changes`, `envelope_accounts`, `envelope_amounts`, `envelope_categories`, `envelope_moves`, `envelopes`, `feed_accounts`, `feed_banks`, `feed_connections`, `feed_ids`, `feed_left_out`, `feed_paces`, `feed_pending`, `feed_turns`, `goals`, `holding_entries`, `household_version`, `import_answers`, `import_files`, `import_given_ids`, `import_recognised`, `imports`, `kept_rows`, `kept_tables`, `link_lots`, `movement_words`, `owed_openings`, `pay_details`, `payment_answers`, `people`, `person_tax`, `reconciliation_ticks`, `reconciliations`, `recorded_values`, `recurring_amounts`, `recurring_dismissals`, `recurring_exceptions`, `recurring_items`, `rental_details`, `rental_flows`, `rule_counts`, `scenario_change_owners`, `scenario_changes`, `scenarios`, `securities`, `security_past_codes`, `security_prices`, `security_splits`, `sent_forms`, `share_report_numbers`, `share_report_recognised`, `share_reports`, `start_agains`, `transaction_splits`, `transactions`, `week_changes`
- **tablinum** (23): `battery_changes`, `bin_changes`, `bin_holidays`, `bin_turns`, `bins`, `bins_out`, `bookings`, `consumables`, `job_things`, `job_uses`, `jobs`, `moved`, `moving_answers`, `paper_files`, `papers`, `purchases`, `room_checks`, `rooms`, `rounds_before_move`, `things`, `trades`, `work`, `work_uses`

### Rows that are there before anyone signs in

Each home needs its own, given as it begins and not by a migration.

| Table | Rows | What |
|---|---|---|
| feeding.Babies | 1 | a first child without a name, from when Feeding was one family's |
| mise.roast_profiles | 14 | the guides for roasting |
| mise.roast_timings | 32 | their times |
| mise.shopping_began | 1 | when the list for the shop began: one row |
| potager.plants | 22 | the plants to begin with. Each home's own, as it renames them, notes on them and chooses among them. Another home's get ids of their own, as the first's are written in the migrations; `key` says which plant each is, and is how a later migration finds it |
| prospera.budgets | 1 | the house's own budget |
| prospera.categories | 33 | the categories to begin with |
| prospera.household_version | 32 | the counts that its version is the sum of. Another home's are made with its first write, by the trigger |

### Keys that are the same in every home

A second home couldn't have its row until the key has the household.

| Table | Key | Held by | Then |
|---|---|---|---|
| home.weather_place | id | `CHECK ((id = 1))` | one row. Step 6, with home's tables, puts one with the home beside it, and step 14 drops this one |
| prospera.assumptions | id | `CHECK ((id = '7b0d5c0e-3f0a-4c53-9d0b-5f2f6c1f9a01'::uuid))` | one row, held to one id by `ck_assumptions_one_row`, which may stay. A key with the home is beside it, and step 14 drops this one |
| prospera.budgets | id | `CHECK ((id = COALESCE(person_id, 'b0d6e7a0-5a0e-4c3e-9f5b-6a6f696e7400'::uuid)))` | the house's own budget has one id, by `ck_budgets_id_says_whose`, which may stay. A key with the home is beside it and in what points at it, and step 14 drops this one |

## Foreign keys

695 in all. 691 join two tables of a household's and take the household. They point at 144 different keys, each of which needs a unique index with the household first. 185 set their column to nothing when the other row goes, and must name that one column. 64 cross from a part into `home`.

<details><summary>feeding: 62</summary>

| Table | Columns | Points at | When that goes |
|---|---|---|---|
| ChartInsights | BabyId | Babies (Id) | restrict |
| ChartInsights | household_id, BabyId | Babies (household_id, Id) | restrict |
| ChatConversations | BabyId | Babies (Id) | restrict |
| ChatConversations | household_id, BabyId | Babies (household_id, Id) | restrict |
| ChatMessages | ConversationId | ChatConversations (Id) | cascade |
| ChatMessages | household_id, ConversationId | ChatConversations (household_id, Id) | cascade |
| Events | BabyId | Babies (Id) | restrict |
| Events | household_id, BabyId | Babies (household_id, Id) | restrict |
| FeedingEntries | BabyId | Babies (Id) | restrict |
| FeedingEntries | household_id, BabyId | Babies (household_id, Id) | restrict |
| FoodPlans | BabyId | Babies (Id) | restrict |
| FoodPlans | household_id, BabyId | Babies (household_id, Id) | restrict |
| FoodPlans | MealId | Meals (Id) | restrict |
| FoodPlans | household_id, MealId | Meals (household_id, Id) | restrict |
| FoodPlans | FoodId | SolidFoods (Id) | restrict |
| FoodPlans | household_id, FoodId | SolidFoods (household_id, Id) | restrict |
| FoodReactionFoods | FoodReactionId | FoodReactions (Id) | cascade |
| FoodReactionFoods | household_id, FoodReactionId | FoodReactions (household_id, Id) | cascade |
| FoodReactionFoods | SuspectedFoodsId | SolidFoods (Id) | cascade |
| FoodReactionFoods | household_id, SuspectedFoodsId | SolidFoods (household_id, Id) | cascade |
| FoodReactions | BabyId | Babies (Id) | restrict |
| FoodReactions | household_id, BabyId | Babies (household_id, Id) | restrict |
| MealComponents | MealId | Meals (Id) | cascade |
| MealComponents | household_id, MealId | Meals (household_id, Id) | cascade |
| MealComponents | FoodId | SolidFoods (Id) | restrict |
| MealComponents | household_id, FoodId | SolidFoods (household_id, Id) | restrict |
| MealLogs | BabyId | Babies (Id) | restrict |
| MealLogs | household_id, BabyId | Babies (household_id, Id) | restrict |
| MealLogs | MealId | Meals (Id) | restrict |
| MealLogs | household_id, MealId | Meals (household_id, Id) | restrict |
| Measurements | BabyId | Babies (Id) | restrict |
| Measurements | household_id, BabyId | Babies (household_id, Id) | restrict |
| Measurements | FeedingEntryId | FeedingEntries (Id) | **set null** |
| Measurements | household_id, FeedingEntryId | FeedingEntries (household_id, Id) | **set null** |
| MedicationDoses | BabyId | Babies (Id) | restrict |
| MedicationDoses | household_id, BabyId | Babies (household_id, Id) | restrict |
| MedicationDoses | MedicineId | Medicines (Id) | cascade |
| MedicationDoses | household_id, MedicineId | Medicines (household_id, Id) | cascade |
| MedicinesForBabies | BabyId | Babies (Id) | restrict |
| MedicinesForBabies | household_id, BabyId | Babies (household_id, Id) | restrict |
| MedicinesForBabies | MedicineId | Medicines (Id) | cascade |
| MedicinesForBabies | household_id, MedicineId | Medicines (household_id, Id) | cascade |
| PumpSessionSegments | PumpSessionId | PumpSessions (Id) | cascade |
| PumpSessionSegments | household_id, PumpSessionId | PumpSessions (household_id, Id) | cascade |
| SleepSessions | BabyId | Babies (Id) | restrict |
| SleepSessions | household_id, BabyId | Babies (household_id, Id) | restrict |
| SolidFoodClassifications | household_id, ClassificationsId | FoodClassifications (household_id, Id) | cascade |
| SolidFoodClassifications | ClassificationsId | FoodClassifications (Id) | cascade |
| SolidFoodClassifications | FoodsId | SolidFoods (Id) | cascade |
| SolidFoodClassifications | household_id, FoodsId | SolidFoods (household_id, Id) | cascade |
| SolidFoodHierarchy | ChildId | SolidFoods (Id) | cascade |
| SolidFoodHierarchy | household_id, ChildId | SolidFoods (household_id, Id) | cascade |
| SolidFoodHierarchy | ParentId | SolidFoods (Id) | cascade |
| SolidFoodHierarchy | household_id, ParentId | SolidFoods (household_id, Id) | cascade |
| SolidFoodLogs | BabyId | Babies (Id) | restrict |
| SolidFoodLogs | household_id, BabyId | Babies (household_id, Id) | restrict |
| SolidFoodLogs | OfFeedId | FeedingEntries (Id) | cascade |
| SolidFoodLogs | household_id, OfFeedId | FeedingEntries (household_id, Id) | cascade |
| SolidFoodLogs | MealLogId | MealLogs (Id) | **set null** |
| SolidFoodLogs | household_id, MealLogId | MealLogs (household_id, Id) | **set null** |
| SolidFoodLogs | FoodId | SolidFoods (Id) | restrict |
| SolidFoodLogs | household_id, FoodId | SolidFoods (household_id, Id) | restrict |

</details>

<details><summary>home: 79</summary>

| Table | Columns | Points at | When that goes |
|---|---|---|---|
| assistant_acts | person_id | people (id) | cascade |
| assistant_acts | household_id, person_id | people (household_id, id) | cascade |
| assistant_asks | person_id | people (id) | cascade |
| assistant_asks | household_id, person_id | people (household_id, id) | cascade |
| assistant_grants | person_id | people (id) | cascade |
| assistant_grants | household_id, person_id | people (household_id, id) | cascade |
| calendar_events | calendar_id | calendars (id) | cascade |
| calendar_events | household_id, calendar_id | calendars (household_id, id) | cascade |
| calendars | person_id | people (id) | cascade |
| calendars | household_id, person_id | people (household_id, id) | cascade |
| cleared_attention | person_id | people (id) | cascade |
| cleared_attention | household_id, person_id | people (household_id, id) | cascade |
| connections | person_id | people (id) | cascade |
| connections | household_id, person_id | people (household_id, id) | cascade |
| feature_choices | changed_by | people (id) | **set null** |
| feature_choices | household_id, changed_by | people (household_id, id) | **set null** |
| heard_back | person_id | people (id) | cascade |
| heard_back | household_id, person_id | people (household_id, id) | cascade |
| home_months | home_id | homes (id) | cascade |
| home_months | household_id, home_id | homes (household_id, id) | cascade |
| lumen_conversations | person_id | people (id) | cascade |
| lumen_conversations | household_id, person_id | people (household_id, id) | cascade |
| lumen_drafts | message_id | lumen_messages (id) | cascade |
| lumen_drafts | household_id, message_id | lumen_messages (household_id, id) | cascade |
| lumen_messages | conversation_id | lumen_conversations (id) | cascade |
| lumen_messages | household_id, conversation_id | lumen_conversations (household_id, id) | cascade |
| lumen_use | person_id | people (id) | cascade |
| lumen_use | household_id, person_id | people (household_id, id) | cascade |
| memberships | person_id | people (id) | cascade |
| memberships | household_id, person_id | people (household_id, id) | cascade |
| merge_requests | asked_by | people (id) | cascade |
| merge_requests | household_id, asked_by | people (household_id, id) | cascade |
| merge_requests | keep_id | people (id) | cascade |
| merge_requests | household_id, keep_id | people (household_id, id) | cascade |
| merge_requests | other_id | people (id) | cascade |
| merge_requests | household_id, other_id | people (household_id, id) | cascade |
| merges | person_id | people (id) | cascade |
| merges | household_id, person_id | people (household_id, id) | cascade |
| moves | from_home | homes (id) | restrict |
| moves | household_id, from_home | homes (household_id, id) | restrict |
| moves | to_home | homes (id) | restrict |
| moves | household_id, to_home | homes (household_id, id) | restrict |
| moves | planned_by | people (id) | **set null** |
| moves | household_id, planned_by | people (household_id, id) | **set null** |
| moves | switched_by | people (id) | **set null** |
| moves | household_id, switched_by | people (household_id, id) | **set null** |
| moves | taken_back_by | people (id) | **set null** |
| moves | household_id, taken_back_by | people (household_id, id) | **set null** |
| moving_jobs | move_id | moves (id) | cascade |
| moving_jobs | household_id, move_id | moves (household_id, id) | cascade |
| moving_jobs | added_by | people (id) | **set null** |
| moving_jobs | household_id, added_by | people (household_id, id) | **set null** |
| moving_jobs | done_by | people (id) | **set null** |
| moving_jobs | household_id, done_by | people (household_id, id) | **set null** |
| moving_jobs | person_id | people (id) | **set null** |
| moving_jobs | household_id, person_id | people (household_id, id) | **set null** |
| notices | person_id | people (id) | cascade |
| notices | household_id, person_id | people (household_id, id) | cascade |
| notification_choices | person_id | people (id) | cascade |
| notification_choices | household_id, person_id | people (household_id, id) | cascade |
| notifications_sent | person_id | people (id) | cascade |
| notifications_sent | household_id, person_id | people (household_id, id) | cascade |
| person_access | person_id | people (id) | cascade |
| person_access | household_id, person_id | people (household_id, id) | cascade |
| push_devices | person_id | people (id) | cascade |
| push_devices | household_id, person_id | people (household_id, id) | cascade |
| setting_changes | changed_by | people (id) | **set null** |
| setting_changes | person_id | people (id) | cascade |
| setting_values | changed_by | people (id) | **set null** |
| setting_values | person_id | people (id) | cascade |
| settings | changed_by | people (id) | **set null** |
| setup_own_steps | person_id | people (id) | cascade |
| setup_own_steps | household_id, person_id | people (household_id, id) | cascade |
| setup_steps | person_id | people (id) | **set null** |
| setup_steps | household_id, person_id | people (household_id, id) | **set null** |
| sign_ins | person_id | people (id) | cascade |
| sign_ins | household_id, person_id | people (household_id, id) | cascade |
| weather_place | set_by | people (id) | **set null** |
| weather_place | household_id, set_by | people (household_id, id) | **set null** |

</details>

<details><summary>mise: 180</summary>

| Table | Columns | Points at | When that goes |
|---|---|---|---|
| absences | created_by_person_id | **home.people** (id) | **set null** |
| absences | household_id, created_by_person_id | **home.people** (household_id, id) | **set null** |
| absences | person_id | people (id) | cascade |
| absences | household_id, person_id | people (household_id, id) | cascade |
| coles_sends | sent_by_person_id | **home.people** (id) | **set null** |
| coles_sends | household_id, sent_by_person_id | **home.people** (household_id, id) | **set null** |
| cook_help_drafts | message_id | cook_help_messages (id) | cascade |
| cook_help_drafts | household_id, message_id | cook_help_messages (household_id, id) | cascade |
| cook_help_messages | session_id | cook_sessions (id) | cascade |
| cook_help_messages | household_id, session_id | cook_sessions (household_id, id) | cascade |
| cook_help_messages | person_id | people (id) | cascade |
| cook_help_messages | household_id, person_id | people (household_id, id) | cascade |
| cook_help_photos | message_id | cook_help_messages (id) | cascade |
| cook_help_photos | household_id, message_id | cook_help_messages (household_id, id) | cascade |
| cook_help_photos | session_id | cook_sessions (id) | cascade |
| cook_help_photos | household_id, session_id | cook_sessions (household_id, id) | cascade |
| cook_help_photos | person_id | people (id) | cascade |
| cook_help_photos | household_id, person_id | people (household_id, id) | cascade |
| cook_help_uses | person_id | people (id) | cascade |
| cook_help_uses | household_id, person_id | people (household_id, id) | cascade |
| cook_once | first_entry_id | meal_entries (id) | cascade |
| cook_once | household_id, first_entry_id | meal_entries (household_id, id) | cascade |
| cook_once | later_entry_id | meal_entries (id) | cascade |
| cook_once | household_id, later_entry_id | meal_entries (household_id, id) | cascade |
| cook_once | said_by_person_id | **home.people** (id) | **set null** |
| cook_once | household_id, said_by_person_id | **home.people** (household_id, id) | **set null** |
| cook_session_cooks | session_id | cook_sessions (id) | cascade |
| cook_session_cooks | household_id, session_id | cook_sessions (household_id, id) | cascade |
| cook_session_cooks | person_id | people (id) | cascade |
| cook_session_cooks | household_id, person_id | people (household_id, id) | cascade |
| cook_session_dishes | session_id | cook_sessions (id) | cascade |
| cook_session_dishes | household_id, session_id | cook_sessions (household_id, id) | cascade |
| cook_session_dishes | recipe_id | recipes (id) | cascade |
| cook_session_dishes | household_id, recipe_id | recipes (household_id, id) | cascade |
| cook_session_steps | session_id | cook_sessions (id) | cascade |
| cook_session_steps | household_id, session_id | cook_sessions (household_id, id) | cascade |
| cook_session_steps | claimed_by | people (id) | **set null** |
| cook_session_steps | household_id, claimed_by | people (household_id, id) | **set null** |
| cook_session_steps | done_by | people (id) | **set null** |
| cook_session_steps | household_id, done_by | people (household_id, id) | **set null** |
| cook_session_ticks | session_id | cook_sessions (id) | cascade |
| cook_session_ticks | household_id, session_id | cook_sessions (household_id, id) | cascade |
| cook_session_ticks | person_id | people (id) | **set null** |
| cook_session_ticks | household_id, person_id | people (household_id, id) | **set null** |
| cook_session_timers | session_id | cook_sessions (id) | cascade |
| cook_session_timers | household_id, session_id | cook_sessions (household_id, id) | cascade |
| cook_session_timers | started_by | people (id) | **set null** |
| cook_session_timers | household_id, started_by | people (household_id, id) | **set null** |
| cook_sessions | frozen_batch_id | freezer_batches (id) | **set null** |
| cook_sessions | household_id, frozen_batch_id | freezer_batches (household_id, id) | **set null** |
| cook_sessions | meal_entry_id | meal_entries (id) | **set null** |
| cook_sessions | household_id, meal_entry_id | meal_entries (household_id, id) | **set null** |
| cook_sessions | started_by | people (id) | **set null** |
| cook_sessions | household_id, started_by | people (household_id, id) | **set null** |
| cook_sessions | recipe_id | recipes (id) | cascade |
| cook_sessions | household_id, recipe_id | recipes (household_id, id) | cascade |
| freezer_batches | finish_recipe_id | recipes (id) | **set null** |
| freezer_batches | household_id, finish_recipe_id | recipes (household_id, id) | **set null** |
| freezer_batches | recipe_id | recipes (id) | **set null** |
| freezer_batches | household_id, recipe_id | recipes (household_id, id) | **set null** |
| kitchen_timers | cook_session_id | cook_sessions (id) | **set null** |
| kitchen_timers | household_id, cook_session_id | cook_sessions (household_id, id) | **set null** |
| kitchen_timers | created_by | people (id) | **set null** |
| kitchen_timers | household_id, created_by | people (household_id, id) | **set null** |
| meal_entries | freezer_batch_id | freezer_batches (id) | **set null** |
| meal_entries | household_id, freezer_batch_id | freezer_batches (household_id, id) | **set null** |
| meal_entries | leftovers_of_entry_id | meal_entries (id) | **set null** |
| meal_entries | household_id, leftovers_of_entry_id | meal_entries (household_id, id) | **set null** |
| meal_entries | with_entry_id | meal_entries (id) | **set null** |
| meal_entries | household_id, with_entry_id | meal_entries (household_id, id) | **set null** |
| meal_entries | created_by_person_id | **home.people** (id) | **set null** |
| meal_entries | household_id, created_by_person_id | **home.people** (household_id, id) | **set null** |
| meal_entries | recipe_id | recipes (id) | cascade |
| meal_entries | household_id, recipe_id | recipes (household_id, id) | cascade |
| meal_entries | saved_meal_id | saved_meals (id) | **set null** |
| meal_entries | household_id, saved_meal_id | saved_meals (household_id, id) | **set null** |
| meal_entries | takeaway_place_id | takeaway_places (id) | **set null** |
| meal_entries | household_id, takeaway_place_id | takeaway_places (household_id, id) | **set null** |
| meal_entry_cooks | entry_id | meal_entries (id) | cascade |
| meal_entry_cooks | household_id, entry_id | meal_entries (household_id, id) | cascade |
| meal_entry_cooks | person_id | people (id) | cascade |
| meal_entry_cooks | household_id, person_id | people (household_id, id) | cascade |
| meal_entry_eaters | entry_id | meal_entries (id) | cascade |
| meal_entry_eaters | household_id, entry_id | meal_entries (household_id, id) | cascade |
| meal_entry_eaters | person_id | people (id) | cascade |
| meal_entry_eaters | household_id, person_id | people (household_id, id) | cascade |
| meal_entry_parts | entry_id | meal_entries (id) | cascade |
| meal_entry_parts | household_id, entry_id | meal_entries (household_id, id) | cascade |
| meal_entry_parts | done_by | people (id) | **set null** |
| meal_entry_parts | household_id, done_by | people (household_id, id) | **set null** |
| meal_lines | session_id | cook_sessions (id) | cascade |
| meal_lines | household_id, session_id | cook_sessions (household_id, id) | cascade |
| meal_lines | freezer_batch_id | freezer_batches (id) | cascade |
| meal_lines | household_id, freezer_batch_id | freezer_batches (household_id, id) | cascade |
| meal_lines | entry_id | meal_entries (id) | cascade |
| meal_lines | household_id, entry_id | meal_entries (household_id, id) | cascade |
| meal_lines | recipe_id | recipes (id) | **set null** |
| meal_lines | household_id, recipe_id | recipes (household_id, id) | **set null** |
| meal_votes | entry_id | meal_entries (id) | cascade |
| meal_votes | household_id, entry_id | meal_entries (household_id, id) | cascade |
| meal_votes | person_id | people (id) | **set null** |
| meal_votes | household_id, person_id | people (household_id, id) | **set null** |
| people | person_id | **home.people** (id) | **set null** |
| people | household_id, person_id | **home.people** (household_id, id) | **set null** |
| pizza_made | pizza_id | pizzas (id) | cascade |
| pizza_made | household_id, pizza_id | pizzas (household_id, id) | cascade |
| pizza_made | recipe_id | recipes (id) | cascade |
| pizza_made | household_id, recipe_id | recipes (household_id, id) | cascade |
| pizza_toppings | pizza_id | pizzas (id) | cascade |
| pizza_toppings | household_id, pizza_id | pizzas (household_id, id) | cascade |
| pizza_toppings | recipe_id | recipes (id) | **set null** |
| pizza_toppings | household_id, recipe_id | recipes (household_id, id) | **set null** |
| pizzas | session_id | cook_sessions (id) | cascade |
| pizzas | household_id, session_id | cook_sessions (household_id, id) | cascade |
| pizzas | entry_id | meal_entries (id) | cascade |
| pizzas | household_id, entry_id | meal_entries (household_id, id) | cascade |
| pizzas | saved_meal_id | saved_meals (id) | cascade |
| pizzas | household_id, saved_meal_id | saved_meals (household_id, id) | cascade |
| plan_news | entry_id | meal_entries (id) | cascade |
| plan_news | household_id, entry_id | meal_entries (household_id, id) | cascade |
| product_links | recipe_id | recipes (id) | cascade |
| product_links | household_id, recipe_id | recipes (household_id, id) | cascade |
| product_search_results | words | product_searches (words) | cascade |
| product_search_results | household_id, words | product_searches (household_id, words) | cascade |
| product_search_results | store, stockcode | shop_products (store, stockcode) | cascade |
| product_search_results | household_id, store, stockcode | shop_products (household_id, store, stockcode) | cascade |
| recipe_change_lines | changes_id | recipe_changes (id) | cascade |
| recipe_change_lines | household_id, changes_id | recipe_changes (household_id, id) | cascade |
| recipe_changes | made_by | people (id) | **set null** |
| recipe_changes | household_id, made_by | people (household_id, id) | **set null** |
| recipe_changes | recipe_id | recipes (id) | cascade |
| recipe_changes | household_id, recipe_id | recipes (household_id, id) | cascade |
| recipe_ingredients | recipe_id | recipes (id) | cascade |
| recipe_ingredients | household_id, recipe_id | recipes (household_id, id) | cascade |
| recipe_notes | session_id | cook_sessions (id) | **set null** |
| recipe_notes | household_id, session_id | cook_sessions (household_id, id) | **set null** |
| recipe_notes | person_id | people (id) | **set null** |
| recipe_notes | household_id, person_id | people (household_id, id) | **set null** |
| recipe_notes | changes_id | recipe_changes (id) | **set null** |
| recipe_notes | household_id, changes_id | recipe_changes (household_id, id) | **set null** |
| recipe_notes | recipe_id | recipes (id) | cascade |
| recipe_notes | household_id, recipe_id | recipes (household_id, id) | cascade |
| recipe_photos | recipe_id | recipes (id) | cascade |
| recipe_photos | household_id, recipe_id | recipes (household_id, id) | cascade |
| recipe_steps | recipe_id | recipes (id) | cascade |
| recipe_steps | household_id, recipe_id | recipes (household_id, id) | cascade |
| recipes | roast_profile_id | roast_profiles (id) | **set null** |
| recipes | household_id, roast_profile_id | roast_profiles (household_id, id) | **set null** |
| roast_timings | profile_id | roast_profiles (id) | cascade |
| roast_timings | household_id, profile_id | roast_profiles (household_id, id) | cascade |
| saved_meal_choices | recipe_id | recipes (id) | **set null** |
| saved_meal_choices | household_id, recipe_id | recipes (household_id, id) | **set null** |
| saved_meal_choices | part_id | saved_meal_parts (id) | cascade |
| saved_meal_choices | household_id, part_id | saved_meal_parts (household_id, id) | cascade |
| saved_meal_dishes | recipe_id | recipes (id) | **set null** |
| saved_meal_dishes | household_id, recipe_id | recipes (household_id, id) | **set null** |
| saved_meal_dishes | saved_meal_id | saved_meals (id) | cascade |
| saved_meal_dishes | household_id, saved_meal_id | saved_meals (household_id, id) | cascade |
| saved_meal_parts | saved_meal_id | saved_meals (id) | cascade |
| saved_meal_parts | household_id, saved_meal_id | saved_meals (household_id, id) | cascade |
| shopped_weeks | shopped_by_person_id | **home.people** (id) | **set null** |
| shopped_weeks | household_id, shopped_by_person_id | **home.people** (household_id, id) | **set null** |
| shopping_got | entry_id | meal_entries (id) | cascade |
| shopping_got | household_id, entry_id | meal_entries (household_id, id) | cascade |
| shopping_got | by_person_id | **home.people** (id) | **set null** |
| shopping_got | household_id, by_person_id | **home.people** (household_id, id) | **set null** |
| shopping_home | by_person_id | **home.people** (id) | **set null** |
| shopping_home | household_id, by_person_id | **home.people** (household_id, id) | **set null** |
| shopping_send_shares | send_id | shopping_sends (id) | cascade |
| shopping_send_shares | household_id, send_id | shopping_sends (household_id, id) | cascade |
| shopping_sends | by_person_id | **home.people** (id) | **set null** |
| shopping_sends | household_id, by_person_id | **home.people** (household_id, id) | **set null** |
| shopping_starts | by_person_id | **home.people** (id) | **set null** |
| shopping_starts | household_id, by_person_id | **home.people** (household_id, id) | **set null** |
| shopping_starts | undone_by_person_id | **home.people** (id) | **set null** |
| shopping_starts | household_id, undone_by_person_id | **home.people** (household_id, id) | **set null** |
| week_change_meals | entry_id | meal_entries (id) | cascade |
| week_change_meals | household_id, entry_id | meal_entries (household_id, id) | cascade |
| week_changes | changed_by_person_id | **home.people** (id) | **set null** |
| week_changes | household_id, changed_by_person_id | **home.people** (household_id, id) | **set null** |

</details>

<details><summary>potager: 104</summary>

| Table | Columns | Points at | When that goes |
|---|---|---|---|
| beds | area_id | areas (id) | restrict |
| beds | household_id, area_id | areas (household_id, id) | restrict |
| beds_before_move | bed_id | beds (id) | cascade |
| beds_before_move | household_id, bed_id | beds (household_id, id) | cascade |
| chore_records | area_id | areas (id) | cascade |
| chore_records | household_id, area_id | areas (household_id, id) | cascade |
| chore_records | bed_id | beds (id) | cascade |
| chore_records | household_id, bed_id | beds (household_id, id) | cascade |
| chore_records | chore_id | chores (id) | **set null** |
| chore_records | household_id, chore_id | chores (household_id, id) | **set null** |
| chore_records | ground_id | grounds (id) | cascade |
| chore_records | household_id, ground_id | grounds (household_id, id) | cascade |
| chore_records | person_id | **home.people** (id) | **set null** |
| chore_records | household_id, person_id | **home.people** (household_id, id) | **set null** |
| chore_records | recorded_by | **home.people** (id) | **set null** |
| chore_records | household_id, recorded_by | **home.people** (household_id, id) | **set null** |
| chore_records | spray_id | sprays (id) | cascade |
| chore_records | household_id, spray_id | sprays (household_id, id) | cascade |
| chores | area_id | areas (id) | cascade |
| chores | household_id, area_id | areas (household_id, id) | cascade |
| chores | bed_id | beds (id) | cascade |
| chores | household_id, bed_id | beds (household_id, id) | cascade |
| chores | ground_id | grounds (id) | cascade |
| chores | household_id, ground_id | grounds (household_id, id) | cascade |
| chores | person_id | **home.people** (id) | **set null** |
| chores | household_id, person_id | **home.people** (household_id, id) | **set null** |
| chores | spray_product_id | spray_products (id) | **set null** |
| chores | household_id, spray_product_id | spray_products (household_id, id) | **set null** |
| fill_notices | fill_id | fills (id) | cascade |
| fill_notices | household_id, fill_id | fills (household_id, id) | cascade |
| fill_notices | person_id | **home.people** (id) | cascade |
| fill_notices | household_id, person_id | **home.people** (household_id, id) | cascade |
| fills | bed_id | beds (id) | cascade |
| fills | household_id, bed_id | beds (household_id, id) | cascade |
| fills | filled_by | **home.people** (id) | **set null** |
| fills | household_id, filled_by | **home.people** (household_id, id) | **set null** |
| frost_nights | person_id | **home.people** (id) | cascade |
| frost_nights | household_id, person_id | **home.people** (household_id, id) | cascade |
| grounds | area_id | areas (id) | restrict |
| grounds | household_id, area_id | areas (household_id, id) | restrict |
| harvests | tree_id | beds (id) | **set null** |
| harvests | household_id, tree_id | beds (household_id, id) | **set null** |
| harvests | picked_by | **home.people** (id) | **set null** |
| harvests | household_id, picked_by | **home.people** (household_id, id) | **set null** |
| harvests | planting_id | plantings (id) | **set null** |
| harvests | household_id, planting_id | plantings (household_id, id) | **set null** |
| harvests | plant_id | plants (id) | restrict |
| harvests | household_id, plant_id | plants (household_id, id) | restrict |
| job_ticks | done_by | **home.people** (id) | **set null** |
| job_ticks | household_id, done_by | **home.people** (household_id, id) | **set null** |
| map_moves | area_id | areas (id) | cascade |
| map_moves | household_id, area_id | areas (household_id, id) | cascade |
| map_moves | bed_id | beds (id) | cascade |
| map_moves | household_id, bed_id | beds (household_id, id) | cascade |
| map_moves | moved_by | **home.people** (id) | cascade |
| map_moves | household_id, moved_by | **home.people** (household_id, id) | cascade |
| months_before_move | plant_id | plants (id) | cascade |
| months_before_move | household_id, plant_id | plants (household_id, id) | cascade |
| planting_moves | planting_id | plantings (id) | cascade |
| planting_moves | household_id, planting_id | plantings (household_id, id) | cascade |
| plantings | bed_id | beds (id) | **set null** |
| plantings | household_id, bed_id | beds (household_id, id) | **set null** |
| plantings | plant_id | plants (id) | restrict |
| plantings | household_id, plant_id | plants (household_id, id) | restrict |
| plantings | packet_id | seed_packets (id) | **set null** |
| plantings | household_id, packet_id | seed_packets (household_id, id) | **set null** |
| plantings | support_id | supports (id) | **set null** |
| plantings | household_id, support_id | supports (household_id, id) | **set null** |
| plantings_before_move | planting_id | plantings (id) | cascade |
| plantings_before_move | household_id, planting_id | plantings (household_id, id) | cascade |
| seed_packets | added_by | **home.people** (id) | **set null** |
| seed_packets | household_id, added_by | **home.people** (household_id, id) | **set null** |
| seed_packets | saved_from | plantings (id) | **set null** |
| seed_packets | household_id, saved_from | plantings (household_id, id) | **set null** |
| seed_packets | plant_id | plants (id) | restrict |
| seed_packets | household_id, plant_id | plants (household_id, id) | restrict |
| sow_notices | person_id | **home.people** (id) | cascade |
| sow_notices | household_id, person_id | **home.people** (household_id, id) | cascade |
| sow_notices | plant_id | plants (id) | cascade |
| sow_notices | household_id, plant_id | plants (household_id, id) | cascade |
| spray_beds | bed_id | beds (id) | cascade |
| spray_beds | household_id, bed_id | beds (household_id, id) | cascade |
| spray_beds | spray_id | sprays (id) | cascade |
| spray_beds | household_id, spray_id | sprays (household_id, id) | cascade |
| spray_grounds | ground_id | grounds (id) | cascade |
| spray_grounds | household_id, ground_id | grounds (household_id, id) | cascade |
| spray_grounds | spray_id | sprays (id) | cascade |
| spray_grounds | household_id, spray_id | sprays (household_id, id) | cascade |
| spray_plantings | planting_id | plantings (id) | cascade |
| spray_plantings | household_id, planting_id | plantings (household_id, id) | cascade |
| spray_plantings | spray_id | sprays (id) | cascade |
| spray_plantings | household_id, spray_id | sprays (household_id, id) | cascade |
| spray_waits | person_id | **home.people** (id) | cascade |
| spray_waits | household_id, person_id | **home.people** (household_id, id) | cascade |
| spray_waits | product_id | spray_products (id) | cascade |
| spray_waits | household_id, product_id | spray_products (household_id, id) | cascade |
| sprays | sprayed_by | **home.people** (id) | **set null** |
| sprays | household_id, sprayed_by | **home.people** (household_id, id) | **set null** |
| sprays | product_id | spray_products (id) | restrict |
| sprays | household_id, product_id | spray_products (household_id, id) | restrict |
| supports | area_id | areas (id) | restrict |
| supports | household_id, area_id | areas (household_id, id) | restrict |
| supports | bed_id | beds (id) | cascade |
| supports | household_id, bed_id | beds (household_id, id) | cascade |

</details>

<details><summary>prospera: 192</summary>

| Table | Columns | Points at | When that goes |
|---|---|---|---|
| account_csv_mappings | account_id | accounts (id) | cascade |
| account_csv_mappings | household_id, account_id | accounts (household_id, id) | cascade |
| account_numbers | account_id | accounts (id) | cascade |
| account_numbers | household_id, account_id | accounts (household_id, id) | cascade |
| account_offsets | loan_id | account_terms (account_id) | cascade |
| account_offsets | household_id, loan_id | account_terms (household_id, account_id) | cascade |
| account_offsets | offset_id | accounts (id) | restrict |
| account_offsets | household_id, offset_id | accounts (household_id, id) | restrict |
| account_rate_steps | account_id | account_terms (account_id) | cascade |
| account_rate_steps | household_id, account_id | account_terms (household_id, account_id) | cascade |
| account_shares | account_id | accounts (id) | cascade |
| account_shares | household_id, account_id | accounts (household_id, id) | cascade |
| account_shares | person_id | people (id) | restrict |
| account_shares | household_id, person_id | people (household_id, id) | restrict |
| account_terms | account_id | accounts (id) | cascade |
| account_terms | household_id, account_id | accounts (household_id, id) | cascade |
| account_terms | income_paid_to_account_id | accounts (id) | restrict |
| account_terms | household_id, income_paid_to_account_id | accounts (household_id, id) | restrict |
| account_terms | paid_from_account_id | accounts (id) | restrict |
| account_terms | household_id, paid_from_account_id | accounts (household_id, id) | restrict |
| assistant_agreements | person_id | people (id) | cascade |
| assistant_agreements | household_id, person_id | people (household_id, id) | cascade |
| bank_categories | category_id | categories (id) | cascade |
| bank_categories | household_id, category_id | categories (household_id, id) | cascade |
| bill_reminders | person_id | people (id) | cascade |
| bill_reminders | household_id, person_id | people (household_id, id) | cascade |
| budget_accounts | account_id | accounts (id) | cascade |
| budget_accounts | household_id, account_id | accounts (household_id, id) | cascade |
| budgets | person_id | people (id) | cascade |
| budgets | household_id, person_id | people (household_id, id) | cascade |
| calendar_hidden_categories | category_id | categories (id) | cascade |
| calendar_hidden_categories | household_id, category_id | categories (household_id, id) | cascade |
| calendar_hidden_categories | person_id | people (id) | cascade |
| calendar_hidden_categories | household_id, person_id | people (household_id, id) | cascade |
| category_rules | account_id | accounts (id) | restrict |
| category_rules | household_id, account_id | accounts (household_id, id) | restrict |
| category_rules | category_id | categories (id) | restrict |
| category_rules | household_id, category_id | categories (household_id, id) | restrict |
| changed_fields | change_id | changes (id) | cascade |
| changed_fields | household_id, change_id | changes (household_id, id) | cascade |
| envelope_accounts | account_id | accounts (id) | restrict |
| envelope_accounts | household_id, account_id | accounts (household_id, id) | restrict |
| envelope_accounts | envelope_id | envelopes (id) | cascade |
| envelope_accounts | household_id, envelope_id | envelopes (household_id, id) | cascade |
| envelope_amounts | envelope_id | envelopes (id) | cascade |
| envelope_amounts | household_id, envelope_id | envelopes (household_id, id) | cascade |
| envelope_categories | category_id | categories (id) | restrict |
| envelope_categories | household_id, category_id | categories (household_id, id) | restrict |
| envelope_categories | envelope_id | envelopes (id) | cascade |
| envelope_categories | household_id, envelope_id | envelopes (household_id, id) | cascade |
| envelope_moves | budget_id | budgets (id) | cascade |
| envelope_moves | household_id, budget_id | budgets (household_id, id) | cascade |
| envelope_moves | from_envelope_id | envelopes (id) | cascade |
| envelope_moves | household_id, from_envelope_id | envelopes (household_id, id) | cascade |
| envelope_moves | to_envelope_id | envelopes (id) | cascade |
| envelope_moves | household_id, to_envelope_id | envelopes (household_id, id) | cascade |
| envelopes | budget_id | budgets (id) | cascade |
| envelopes | household_id, budget_id | budgets (household_id, id) | cascade |
| feed_accounts | account_id | accounts (id) | **set null** |
| feed_accounts | household_id, account_id | accounts (household_id, id) | **set null** |
| feed_accounts | bank_id | feed_banks (id) | cascade |
| feed_accounts | household_id, bank_id | feed_banks (household_id, id) | cascade |
| feed_banks | connection_id | feed_connections (id) | cascade |
| feed_banks | household_id, connection_id | feed_connections (household_id, id) | cascade |
| feed_connections | added_by | people (id) | **set null** |
| feed_connections | household_id, added_by | people (household_id, id) | **set null** |
| feed_ids | account_id | accounts (id) | cascade |
| feed_ids | household_id, account_id | accounts (household_id, id) | cascade |
| feed_ids | import_id | imports (id) | cascade |
| feed_ids | household_id, import_id | imports (household_id, id) | cascade |
| feed_ids | transaction_id | transactions (id) | cascade |
| feed_ids | household_id, transaction_id | transactions (household_id, id) | cascade |
| feed_left_out | account_id | accounts (id) | cascade |
| feed_left_out | household_id, account_id | accounts (household_id, id) | cascade |
| feed_pending | feed_account_id | feed_accounts (id) | cascade |
| feed_pending | household_id, feed_account_id | feed_accounts (household_id, id) | cascade |
| feed_turns | connection_id | feed_connections (id) | cascade |
| feed_turns | household_id, connection_id | feed_connections (household_id, id) | cascade |
| goals | account_id | accounts (id) | restrict |
| goals | household_id, account_id | accounts (household_id, id) | restrict |
| goals | envelope_id | envelopes (id) | restrict |
| goals | household_id, envelope_id | envelopes (household_id, id) | restrict |
| holding_entries | account_id | accounts (id) | restrict |
| holding_entries | household_id, account_id | accounts (household_id, id) | restrict |
| holding_entries | other_account_id | accounts (id) | restrict |
| holding_entries | household_id, other_account_id | accounts (household_id, id) | restrict |
| holding_entries | security_id | securities (id) | restrict |
| holding_entries | household_id, security_id | securities (household_id, id) | restrict |
| holding_entries | share_report_id | share_reports (id) | **set null** |
| holding_entries | household_id, share_report_id | share_reports (household_id, id) | **set null** |
| import_answers | import_id | imports (id) | cascade |
| import_answers | household_id, import_id | imports (household_id, id) | cascade |
| import_answers | transaction_id | transactions (id) | cascade |
| import_answers | household_id, transaction_id | transactions (household_id, id) | cascade |
| import_given_ids | import_id | imports (id) | cascade |
| import_given_ids | household_id, import_id | imports (household_id, id) | cascade |
| import_given_ids | transaction_id | transactions (id) | cascade |
| import_given_ids | household_id, transaction_id | transactions (household_id, id) | cascade |
| import_recognised | import_id | imports (id) | cascade |
| import_recognised | household_id, import_id | imports (household_id, id) | cascade |
| import_recognised | transaction_id | transactions (id) | cascade |
| import_recognised | household_id, transaction_id | transactions (household_id, id) | cascade |
| imports | account_id | accounts (id) | cascade |
| imports | household_id, account_id | accounts (household_id, id) | cascade |
| imports | feed_account_id | feed_accounts (id) | **set null** |
| imports | household_id, feed_account_id | feed_accounts (household_id, id) | **set null** |
| owed_openings | creditor_budget_id | budgets (id) | cascade |
| owed_openings | household_id, creditor_budget_id | budgets (household_id, id) | cascade |
| owed_openings | debtor_budget_id | budgets (id) | cascade |
| owed_openings | household_id, debtor_budget_id | budgets (household_id, id) | cascade |
| pay_details | super_account_id | accounts (id) | restrict |
| pay_details | household_id, super_account_id | accounts (household_id, id) | restrict |
| pay_details | recurring_item_id | recurring_items (id) | cascade |
| pay_details | household_id, recurring_item_id | recurring_items (household_id, id) | cascade |
| payment_answers | transaction_id | transactions (id) | cascade |
| payment_answers | household_id, transaction_id | transactions (household_id, id) | cascade |
| people | person_id | **home.people** (id) | restrict |
| people | household_id, person_id | **home.people** (household_id, id) | restrict |
| person_tax | person_id | people (id) | cascade |
| person_tax | household_id, person_id | people (household_id, id) | cascade |
| reconciliation_ticks | reconciliation_id | reconciliations (id) | cascade |
| reconciliation_ticks | household_id, reconciliation_id | reconciliations (household_id, id) | cascade |
| reconciliation_ticks | transaction_id | transactions (id) | cascade |
| reconciliation_ticks | household_id, transaction_id | transactions (household_id, id) | cascade |
| reconciliations | account_id | accounts (id) | cascade |
| reconciliations | household_id, account_id | accounts (household_id, id) | cascade |
| recorded_values | account_id | accounts (id) | restrict |
| recorded_values | household_id, account_id | accounts (household_id, id) | restrict |
| recurring_amounts | item_id | recurring_items (id) | cascade |
| recurring_amounts | household_id, item_id | recurring_items (household_id, id) | cascade |
| recurring_dismissals | account_id | accounts (id) | cascade |
| recurring_dismissals | household_id, account_id | accounts (household_id, id) | cascade |
| recurring_exceptions | item_id | recurring_items (id) | cascade |
| recurring_exceptions | household_id, item_id | recurring_items (household_id, id) | cascade |
| recurring_exceptions | transaction_id | transactions (id) | cascade |
| recurring_exceptions | household_id, transaction_id | transactions (household_id, id) | cascade |
| recurring_items | account_id | accounts (id) | restrict |
| recurring_items | household_id, account_id | accounts (household_id, id) | restrict |
| recurring_items | other_account_id | accounts (id) | restrict |
| recurring_items | household_id, other_account_id | accounts (household_id, id) | restrict |
| recurring_items | category_id | categories (id) | restrict |
| recurring_items | household_id, category_id | categories (household_id, id) | restrict |
| recurring_items | person_id | people (id) | **set null** |
| recurring_items | household_id, person_id | people (household_id, id) | **set null** |
| rental_details | loan_account_id | accounts (id) | restrict |
| rental_details | household_id, loan_account_id | accounts (household_id, id) | restrict |
| rental_details | property_account_id | accounts (id) | cascade |
| rental_details | household_id, property_account_id | accounts (household_id, id) | cascade |
| rental_flows | recurring_item_id | recurring_items (id) | cascade |
| rental_flows | household_id, recurring_item_id | recurring_items (household_id, id) | cascade |
| rental_flows | property_account_id | rental_details (property_account_id) | cascade |
| rental_flows | household_id, property_account_id | rental_details (household_id, property_account_id) | cascade |
| scenario_change_owners | change_id | scenario_changes (id) | cascade |
| scenario_change_owners | household_id, change_id | scenario_changes (household_id, id) | cascade |
| scenario_changes | scenario_id | scenarios (id) | cascade |
| scenario_changes | household_id, scenario_id | scenarios (household_id, id) | cascade |
| scenarios | created_by | people (id) | **set null** |
| scenarios | household_id, created_by | people (household_id, id) | **set null** |
| securities | share_report_id | share_reports (id) | **set null** |
| securities | household_id, share_report_id | share_reports (household_id, id) | **set null** |
| security_past_codes | security_id | securities (id) | cascade |
| security_past_codes | household_id, security_id | securities (household_id, id) | cascade |
| security_prices | security_id | securities (id) | cascade |
| security_prices | household_id, security_id | securities (household_id, id) | cascade |
| security_prices | share_report_id | share_reports (id) | **set null** |
| security_prices | household_id, share_report_id | share_reports (household_id, id) | **set null** |
| security_splits | security_id | securities (id) | cascade |
| security_splits | household_id, security_id | securities (household_id, id) | cascade |
| share_report_numbers | share_report_id | share_reports (id) | cascade |
| share_report_numbers | household_id, share_report_id | share_reports (household_id, id) | cascade |
| share_report_recognised | entry_id | holding_entries (id) | cascade |
| share_report_recognised | household_id, entry_id | holding_entries (household_id, id) | cascade |
| share_report_recognised | security_id | securities (id) | cascade |
| share_report_recognised | household_id, security_id | securities (household_id, id) | cascade |
| share_report_recognised | share_report_id | share_reports (id) | cascade |
| share_report_recognised | household_id, share_report_id | share_reports (household_id, id) | cascade |
| share_reports | account_id | accounts (id) | cascade |
| share_reports | household_id, account_id | accounts (household_id, id) | cascade |
| transaction_splits | category_id | categories (id) | restrict |
| transaction_splits | household_id, category_id | categories (household_id, id) | restrict |
| transaction_splits | transaction_id | transactions (id) | cascade |
| transaction_splits | household_id, transaction_id | transactions (household_id, id) | cascade |
| transactions | account_id | accounts (id) | restrict |
| transactions | household_id, account_id | accounts (household_id, id) | restrict |
| transactions | transfer_account_id | accounts (id) | restrict |
| transactions | household_id, transfer_account_id | accounts (household_id, id) | restrict |
| transactions | category_id | categories (id) | restrict |
| transactions | household_id, category_id | categories (household_id, id) | restrict |
| transactions | import_id | imports (id) | restrict |
| transactions | household_id, import_id | imports (household_id, id) | restrict |
| transactions | link_lot_id | link_lots (id) | **set null** |
| transactions | household_id, link_lot_id | link_lots (household_id, id) | **set null** |

</details>

<details><summary>tablinum: 74</summary>

| Table | Columns | Points at | When that goes |
|---|---|---|---|
| battery_changes | consumable_id | consumables (id) | **set null** |
| battery_changes | household_id, consumable_id | consumables (household_id, id) | **set null** |
| battery_changes | check_id | room_checks (id) | **set null** |
| battery_changes | household_id, check_id | room_checks (household_id, id) | **set null** |
| battery_changes | room_id | rooms (id) | cascade |
| battery_changes | household_id, room_id | rooms (household_id, id) | cascade |
| battery_changes | work_id | work (id) | cascade |
| battery_changes | household_id, work_id | work (household_id, id) | cascade |
| bin_changes | bin_id | bins (id) | cascade |
| bin_changes | household_id, bin_id | bins (household_id, id) | cascade |
| bin_turns | person_id | **home.people** (id) | cascade |
| bin_turns | household_id, person_id | **home.people** (household_id, id) | cascade |
| bins_out | in_by | **home.people** (id) | **set null** |
| bins_out | household_id, in_by | **home.people** (household_id, id) | **set null** |
| bins_out | out_by | **home.people** (id) | **set null** |
| bins_out | household_id, out_by | **home.people** (household_id, id) | **set null** |
| bookings | job_id | jobs (id) | cascade |
| bookings | household_id, job_id | jobs (household_id, id) | cascade |
| bookings | trade_id | trades (id) | **set null** |
| bookings | household_id, trade_id | trades (household_id, id) | **set null** |
| bookings | work_id | work (id) | **set null** |
| bookings | household_id, work_id | work (household_id, id) | **set null** |
| job_things | job_id | jobs (id) | cascade |
| job_things | household_id, job_id | jobs (household_id, id) | cascade |
| job_things | thing_id | things (id) | cascade |
| job_things | household_id, thing_id | things (household_id, id) | cascade |
| job_uses | consumable_id | consumables (id) | cascade |
| job_uses | household_id, consumable_id | consumables (household_id, id) | cascade |
| job_uses | job_id | jobs (id) | cascade |
| job_uses | household_id, job_id | jobs (household_id, id) | cascade |
| jobs | room_id | rooms (id) | **set null** |
| jobs | household_id, room_id | rooms (household_id, id) | **set null** |
| jobs | thing_id | things (id) | cascade |
| jobs | household_id, thing_id | things (household_id, id) | cascade |
| jobs | person_id | **home.people** (id) | **set null** |
| jobs | household_id, person_id | **home.people** (household_id, id) | **set null** |
| paper_files | paper_id | papers (id) | cascade |
| paper_files | household_id, paper_id | papers (household_id, id) | cascade |
| papers | thing_id | things (id) | cascade |
| papers | household_id, thing_id | things (household_id, id) | cascade |
| papers | work_id | work (id) | **set null** |
| papers | household_id, work_id | work (household_id, id) | **set null** |
| purchases | consumable_id | consumables (id) | cascade |
| purchases | household_id, consumable_id | consumables (household_id, id) | cascade |
| room_checks | job_id | jobs (id) | cascade |
| room_checks | household_id, job_id | jobs (household_id, id) | cascade |
| room_checks | made_job_id | jobs (id) | **set null** |
| room_checks | household_id, made_job_id | jobs (household_id, id) | **set null** |
| room_checks | room_id | rooms (id) | cascade |
| room_checks | household_id, room_id | rooms (household_id, id) | cascade |
| room_checks | work_id | work (id) | **set null** |
| room_checks | household_id, work_id | work (household_id, id) | **set null** |
| rooms | battery_id | consumables (id) | **set null** |
| rooms | household_id, battery_id | consumables (household_id, id) | **set null** |
| rooms | thing_id | things (id) | cascade |
| rooms | household_id, thing_id | things (household_id, id) | cascade |
| rounds_before_move | job_id | jobs (id) | cascade |
| rounds_before_move | household_id, job_id | jobs (household_id, id) | cascade |
| rounds_before_move | thing_id | things (id) | cascade |
| rounds_before_move | household_id, thing_id | things (household_id, id) | cascade |
| work | job_id | jobs (id) | **set null** |
| work | household_id, job_id | jobs (household_id, id) | **set null** |
| work | thing_id | things (id) | cascade |
| work | household_id, thing_id | things (household_id, id) | cascade |
| work | trade_id | trades (id) | **set null** |
| work | household_id, trade_id | trades (household_id, id) | **set null** |
| work | person_id | **home.people** (id) | **set null** |
| work | household_id, person_id | **home.people** (household_id, id) | **set null** |
| work | recorded_by | **home.people** (id) | **set null** |
| work | household_id, recorded_by | **home.people** (household_id, id) | **set null** |
| work_uses | consumable_id | consumables (id) | cascade |
| work_uses | household_id, consumable_id | consumables (household_id, id) | cascade |
| work_uses | work_id | work (id) | cascade |
| work_uses | household_id, work_id | work (household_id, id) | cascade |

</details>

## Unique indexes

503 in all, 284 of them primary keys. 314 of a household's have somebody's id in them (a counted number, a uuid that's its table's whole key, or a column that points at either), so two homes can't meet there once every foreign key has the household.
These 80 are only of what people say, a date or a fixed value, or have an id that may be missing where two missing ones count as the same. Two homes would meet there, so they take the household, and `ON CONFLICT` names it. 40 are primary keys.

<details><summary>feeding: 15</summary>

| Table | Index | On |  |
|---|---|---|---|
| AppSettings | IX_AppSettings_Key | ("Key") |  |
| Babies | IX_Babies_ClientId | ("ClientId") |  |
| ChatMessages | IX_ChatMessages_ClientId | ("ClientId") |  |
| Events | IX_Events_ClientId | ("ClientId") |  |
| FeedingEntries | IX_FeedingEntries_ClientId | ("ClientId") |  |
| FoodPlans | IX_FoodPlans_ClientId | ("ClientId") |  |
| FoodReactions | IX_FoodReactions_ClientId | ("ClientId") |  |
| MealLogs | IX_MealLogs_ClientId | ("ClientId") |  |
| Meals | IX_Meals_ClientId | ("ClientId") |  |
| Measurements | IX_Measurements_ClientId | ("ClientId") |  |
| MedicationDoses | IX_MedicationDoses_ClientId | ("ClientId") |  |
| Medicines | IX_Medicines_ClientId | ("ClientId") |  |
| SleepSessions | IX_SleepSessions_ClientId | ("ClientId") |  |
| SolidFoodLogs | IX_SolidFoodLogs_ClientId | ("ClientId") |  |
| SolidFoods | IX_SolidFoods_ClientId | ("ClientId") |  |

</details>

<details><summary>home: 17</summary>

| Table | Index | On |  |
|---|---|---|---|
| climate_months | PK_climate_months | (month) | primary key |
| connections | IX_connections_service_person_id | (service, person_id) |  |
| feature_choices | PK_feature_choices | (feature, subject) | primary key |
| model_use | PK_model_use | (use, day) | primary key |
| parts | PK_parts | (id) | primary key |
| people | IX_people_name_key | (name_key) |  |
| people | IX_people_subject | (subject) |  |
| push_devices | IX_push_devices_endpoint | (endpoint) |  |
| setting_values | IX_setting_values_setting_level_person_id_subject | (setting, level, person_id, subject) |  |
| settings | PK_settings | (id) | primary key |
| settings_version | PK_settings_version | (id) | primary key |
| setup_steps | PK_setup_steps | (id) | primary key |
| sign_ins | IX_sign_ins_issuer_object_id | (issuer, object_id) where (object_id IS NOT NULL) |  |
| sign_ins | IX_sign_ins_issuer_subject | (issuer, subject) |  |
| weather_days | PK_weather_days | (day) | primary key |
| weather_hours | PK_weather_hours | (at) | primary key |
| weather_place | PK_weather_place | (id) | primary key |

</details>

<details><summary>mise: 19</summary>

| Table | Index | On |  |
|---|---|---|---|
| coles_sends | PK_coles_sends | (week_start, stockcode) | primary key |
| files_to_remove | PK_files_to_remove | (name) | primary key |
| moving_answers | PK_moving_answers | (move_id, thing_id) | primary key |
| pantry_items | IX_pantry_items_key_location | (key, location) |  |
| people | IX_people_name_key | (name_key) |  |
| people | IX_people_subject | (subject) where (subject IS NOT NULL) |  |
| pizzas | ux_pizzas_kept_name | (name_key) where ((entry_id IS NULL) AND (session_id IS NULL) AND (saved_meal_id IS NULL)) |  |
| product_links | IX_product_links_recipe_id_ingredient_key_store | (recipe_id, ingredient_key, store) where (store < 5) |  |
| product_search_results | PK_product_search_results | (words, "position") | primary key |
| product_searches | PK_product_searches | (words) | primary key |
| products_not_same | PK_products_not_same | (ingredient, other) | primary key |
| reminder_trial | PK_reminder_trial | (subject, kind, about, due_at) | primary key |
| saved_meals | IX_saved_meals_name_key | (name_key) |  |
| shop_products | PK_shop_products | (store, stockcode) | primary key |
| shopped_weeks | PK_shopped_weeks | (week_start) | primary key |
| shopping_began | PK_shopping_began | (id) | primary key |
| shopping_checks | PK_shopping_checks | (week_start, item_key) | primary key |
| takeaway_places | IX_takeaway_places_name_key | (name_key) where (left_with IS NULL) |  |
| week_changes | PK_week_changes | (number) | primary key |

</details>

<details><summary>potager: 10</summary>

| Table | Index | On |  |
|---|---|---|---|
| areas | IX_areas_name_key | (name_key) where (left_with IS NULL) |  |
| beds | IX_beds_name_key | (name_key) where (left_with IS NULL) |  |
| frost_nights | PK_frost_nights | (night, subject) | primary key |
| grounds | IX_grounds_name_key | (name_key) where (left_with IS NULL) |  |
| job_ticks | PK_job_ticks | (kind, about, done_on) | primary key |
| moving_answers | PK_moving_answers | (move_id, thing_id) | primary key |
| plants | IX_plants_key | (key) |  |
| plants | IX_plants_name_key | (name_key) |  |
| spray_products | IX_spray_products_name_key | (name_key) where (NOT put_away) |  |
| spray_waits | IX_spray_waits_subject_product_id | (subject, product_id) |  |

</details>

<details><summary>prospera: 14</summary>

| Table | Index | On |  |
|---|---|---|---|
| account_number_keys | PK_account_number_keys | (id) | primary key |
| assumptions | PK_assumptions | (id) | primary key |
| bank_categories | PK_bank_categories | (name) | primary key |
| budgets | IX_budgets_person_id | (person_id) |  |
| budgets | PK_budgets | (id) | primary key |
| feed_paces | PK_feed_paces | (limited_by) | primary key |
| household_version | household_version_pkey | (slot) | primary key |
| movement_words | PK_movement_words | (word) | primary key |
| owed_openings | PK_owed_openings | (from_date, debtor_budget_id, creditor_budget_id) | primary key |
| people | IX_people_issuer_subject | (issuer, subject) |  |
| rule_counts | PK_rule_counts | (id) | primary key |
| securities | IX_securities_exchange_code | (exchange, code) |  |
| sent_forms | PK_sent_forms | (person_id, id) | primary key |
| week_changes | PK_week_changes | (number) | primary key |

</details>

<details><summary>tablinum: 5</summary>

| Table | Index | On |  |
|---|---|---|---|
| bin_holidays | PK_bin_holidays | (day) | primary key |
| bin_turns | PK_bin_turns | (place) | primary key |
| bins_out | PK_bins_out | (day) | primary key |
| consumables | IX_consumables_name_key | (name_key) |  |
| moving_answers | PK_moving_answers | (move_id, thing_id) | primary key |

</details>

## Other things in the database

- **For speed the household goes first in the other indexes too** ([measured](measured.md)), but for a key that is one id by itself: there are 1104 indexes, and 194 are one id by itself.
- **Trigger** `prospera.household_moved`: moves the counts of the home whose row it is, in `household_version`, and makes them the first time.
- **Trigger** `home.copy_part`: copies to `running_parts` what's the installation's. All five that copy go a release after step 5.
- **Trigger** `home.copy_setting_value`: copies to `server_setting_values`, and moves their version.
- **Trigger** `home.copy_setting_change`: copies to `server_setting_changes`.
- **Trigger** `home.empty_setting_copies`: empties the copies when a test empties the table.
- **Trigger** `home.copy_mark`: copies to `server_marks`.
- **Rule of overlap** `prospera.ex_account_offsets_days`: no two stretches for one account: its first column is an account's id, so homes can't meet there.
- **Views**: none that reads as its owner. One made later needs `security_invoker`.
- **Indexes a policy puts out of use**, as their operators aren't called leakproof: `IX_ChatMessages_Content` on `feeding.ChatMessages` (gin), `IX_ChatMessages_SearchVector` on `feeding.ChatMessages` (gin), `ex_account_offsets_days` on `prospera.account_offsets` (gist).
- **Extensions**: `btree_gist` in `public`, `pg_trgm` in `feeding`. Only the owner may add one.
- **Columns of bytes** (files, what's encrypted, prints): `feeding.DistributedCache.Value`, `feeding.HeldFiles.Content`, `home.files.bytes`, `mise.cook_help_drafts.text`, `mise.cook_help_messages.answer`, `mise.cook_help_messages.question`, `mise.cook_help_photos.content`, `prospera.account_number_keys.protected_key`, `prospera.feed_accounts.ref`, `prospera.feed_banks.ref`, `prospera.feed_connections.secret`, `prospera.import_files.content`, `prospera.imports.content`, `prospera.rule_counts.id`, `prospera.sent_forms.content`, `prospera.share_reports.content`, `tablinum.paper_files.content`, `tablinum.papers.sha256`.

### SQL by hand

| File (`RawSqlTests` says why) | Then |
|---|---|
| `Foyer.Host/Infrastructure/BeforeReplaced.cs` | by home: when a home's records were replaced becomes a row |
| `Foyer.Shared/Data/SaysTheHome.cs` | what says it |
| `Foyer.Shared/Data/TurnTaking.cs` | the household goes into each name |
| `Foyer.Shared/Data/Upserts.cs` | `ON CONFLICT` takes the household |
| `Foyer.Shared/ContainersSignal.cs` | the home's id and the kind of thing are what's said; listens on a connection with no home |
| `Foyer.Shared/ModuleDatabase.cs` | the owner's connection |
| `Modules/Feeding.Module/Api/Kept.cs` | the size of the home's own rows: it names the home in each table's part |
| `Modules/Prospera/Data/HouseholdVersion.cs` | the home's own version, by its id, and the owner's connection for its triggers |
| `Modules/Prospera/Data/ProsperaDatabase.cs` | the owner's connection |
| `Modules/Prospera/StartAgain/KeptCopies.cs` | a home's own rows, by its id. It still reads and drops the schemas that the version before made of a copy, which is the owner's to do: out once a release is a week old, and before the app has a role of its own (step 10) |
| `Modules/Prospera/Transactions/StraightThrough.cs` | names the home, and the policy holds |
| `Modules/Prospera/Transactions/TransferCandidates.cs` | names the home, and the policy holds |

### Connections opened by hand

| File | Then |
|---|---|
| `Foyer.Shared/ContainersSignal.cs` | listens for as long as Foyer runs, with no home |
| `Foyer.Shared/ModuleDatabase.cs` | the one pool, and what's outside it: the owner's, for migrations |
| `Modules/Prospera/Data/ProsperaDatabase.cs` | an extension, as the owner |

Besides these, 44 turns are taken, in 28 files, by a name that's the same for every home. `TurnTaking` puts the home in each. The migrations' own (`ModuleDatabase`) stays everyone's.

## Kept in memory

Every singleton and background service of ours with something in it that can change, and every static that can.

### Has to change

| What | Holds | Then |
|---|---|---|
| `Feeding.Module.Api.RoomReadings` | lost (Boolean), unaddressed (Boolean) | one sensor station for the whole installation: not offered where there are many homes (step 12) |
| `Feeding.Module.Web.CameraSource` | lost (Boolean) | one camera for the whole installation: not offered where there are many homes (step 12) |
| `Foyer.Host.Due.DueTimes` | turn (Lock), rung (TaskCompletionSource), used (Dictionary<Guid, DateTimeOffset>) | when each home was last noted as used, by home. The bell only wakes the loop |
| `Foyer.Host.Infrastructure.FetchedToday` | counts (ConcurrentDictionary<Guid, Count>) | by home: what it has fetched today |
| `Foyer.Host.Infrastructure.RequestLimits` | counts (PartitionedRateLimiter<Counted>), saying (Lock), said (DateTimeOffset), since (Int64), going (ConcurrentDictionary<Guid, Int32>) | a limit for a home beside each person's |
| `Mise.Server.Notifications.ReminderTrial` | noted (ConcurrentDictionary<ValueTuple<Guid, Boolean, String, String, String, DateTimeOffset>, DateTimeOffset>) | by home: what was noted already, by subject. It goes with the trial, in a week or so |
| `Prospera.Server.Feeds.FeedWorker` | asked (SemaphoreSlim) | the shared loop |

### Right as it is

| What | Holds | Then |
|---|---|---|
| `Feeding.Data.WhoseRecords.Current` | AsyncLocal<Nullable<Int32>> | the request's own |
| `Feeding.Module.Api.Answers` | underWay (ConcurrentDictionary<ValueTuple<Guid, Int32>, Answering>) | by home and conversation |
| `Feeding.Module.Api.Turn.Held` | AsyncLocal<Turn> | the request's own |
| `Feeding.Module.ModuleChanges` | OnDataChanged (Func<Nullable<Guid>, Task>) | says which home changed |
| `Feeding.Module.Web.CameraWatchers` | watching (ConcurrentDictionary<ValueTuple<Guid, String>, ValueTuple<String, String, Int64, Boolean>>) | by home and picture |
| `Feeding.Services.ChangeSignal` | Received (Func<Nullable<Guid>, Task>), listening (Boolean) | one connection that listens. Each notice names its home |
| `Foyer.AccessTokenHandler.Already` | Object | a mark on a request |
| `Foyer.CurrentHome.Now` | AsyncLocal<Nullable<Guid>> | the request's or the job's own |
| `Foyer.HomeMemory` | room (MemoryCacheOptions), here (MemoryCache), cache (HybridCache), shared (HybridCache), Changed (Action<Guid, String>) | the one cache: what's remembered of homes, each by itself and with one limit for all (ADR-0028, section 7) |
| `Foyer.Host.About.Libraries.<Unsaid>k__BackingField` | Library | a list Foyer comes with |
| `Foyer.Host.Assistants.ToolSet` | tools (Dictionary<String, ToolFacts>) | which tools there are |
| `Foyer.Host.Auth.KeptSignIns` | asking (ConcurrentDictionary<Guid, Lazy<Task<Answer>>>), pausedUntil (ConcurrentDictionary<Guid, DateTimeOffset>) | by the session's id, which is random |
| `Foyer.Host.Calendar.CalendarWatch` | tried (ConcurrentDictionary<Guid, DateTimeOffset>) | by calendar, a random id |
| `Foyer.Host.Calendar.WebCalendarWatch` | tried (ConcurrentDictionary<Guid, DateTimeOffset>) | by calendar, a random id |
| `Foyer.Host.Connections.AccessTokens` | certificate (Lazy<X509Certificate2>), kept (ConcurrentDictionary<ValueTuple<Guid, Guid>, ValueTuple<String, DateTimeOffset>>), waits (ConcurrentDictionary<ValueTuple<Guid, Guid>, ValueTuple<DateTimeOffset, Int32>>) | outside tokens by the home and its connection |
| `Foyer.Host.Due.DueLoop` | mine (String[]) | which work there is in this container |
| `Foyer.Host.Files.FilesWatch` | said (Dictionary<String, ValueTuple<String, String, Int32, Boolean>>), missing (Dictionary<String, Int32>), tidied (Nullable<DateTimeOffset>) | one round over the store, a home's folder at a time |
| `Foyer.Host.Files.FirstHome` | id (Nullable<Guid>) | the installation's: whose the files from before homes are, written down once |
| `Foyer.Host.Files.StoreMark` | ours (Boolean), searched (Nullable<DateTimeOffset>) | whose the file store is: this installation's |
| `Foyer.Host.Home.Homes` | more (ConcurrentDictionary<Guid, Boolean>), told (Func<HttpRequest, Nullable<Guid>>), one (Nullable<Guid>) | which homes are here |
| `Foyer.Host.Home.HouseholdFeatures` | all (FrozenDictionary<String, Setting<Boolean>>) | what the parts declare |
| `Foyer.Host.Home.HouseholdSettings` | first (Guid) | which home Foyer started in, whose values code that still reads configuration gets, and by home whether they're being read just now |
| `Foyer.Host.Home.HouseholdSettings.Reading` | AsyncLocal<Boolean> | whether this very work is reading settings just now |
| `Foyer.Host.Home.SettingsReader` | declared (FrozenDictionary<String, Setting>), files (FrozenDictionary<String, Said>), homesBegun (ConcurrentDictionary<Guid, KeptSettings>), taking (Lock), servers (KeptSettings), begun (KeptSettings), Missing (Func<HomesSettings>) | the installation's, the same for all, and by home what takes effect when Foyer starts. The rest is in HomeMemory |
| `Foyer.Host.Infrastructure.Assets` | hashes (ConcurrentDictionary<String, String>) | prints of Foyer's own files |
| `Foyer.Host.Infrastructure.LivePages` | open (ConcurrentDictionary<String, ValueTuple<LivePage, HubCallerContext>>) | open connections, each with the home of the sign-in it was opened with |
| `Foyer.Host.Infrastructure.QuietFailures` | loggers (ConcurrentDictionary<String, ILogger>) | loggers, by name |
| `Foyer.Host.Lumen.Answers` | underWay (ConcurrentDictionary<ValueTuple<Guid, Guid>, Answering>) | by home and conversation: what's being written in this container. Who writes, and how far it is, is in the database |
| `Foyer.Host.Lumen.Gateway` | held (Lock), known (Nullable<ValueTuple<Int64, IReadOnlySet<String>>>), last (IReadOnlySet<String>), asking (Task<IReadOnlySet<String>>), looks (ConcurrentDictionary<String, ValueTuple<Int64, Nullable<Boolean>>>), Checked (Func<Task>) | which models the gateway has |
| `Foyer.Host.Models.StrictJson.Faults` | ConcurrentDictionary<Type, String> | by type |
| `Foyer.Host.Notifications.PagesSent` | lately (Dictionary<ValueTuple<Guid, Guid>, Queue<DateTimeOffset>>), counting (Lock) | by home and person |
| `Foyer.Host.Notifications.VapidKeys` | gate (SemaphoreSlim), keys (VapidKeyPair) | the installation's |
| `Foyer.Host.Parts.ModuleSet` | Settings (IReadOnlyList<ValueTuple<String, Setting>>), Features (IReadOnlyDictionary<String, ValueTuple<String, Feature>>), Here (IReadOnlyList<IModule>), Remote (IReadOnlyDictionary<String, Uri>), Known (IReadOnlyList<ModuleInfo>), Order (Setting<IReadOnlyList<String>>), ModelUses (IReadOnlyList<ModelUse>), wide (HashSet<String>) | the parts there are |
| `Foyer.Host.Parts.PartsStore` | silence (Settles), asking (ConcurrentDictionary<Guid, KeptAnswer<Known>>), started (Nullable<DateTimeOffset>) | when this container began, how long a part may say nothing, and by home whether somebody is asking just now. What it knows of a home is in HomeMemory |
| `Foyer.Host.Parts.Presence` | turn (Lock), here (Int32), last (Int64), woken (Task) | whether anybody at all is using this container, and nothing of who |
| `Foyer.Host.Remembering.MemorySignal` | listening (Boolean) | one connection that listens. Each notice names its home |
| `Foyer.Host.Remembering.ValkeyLink` | connection (Lazy<Task<ConnectionMultiplexer>>), cache (RedisCache) | the one connection to Valkey |
| `Foyer.Host.Weather.Towns.All` | Lazy<IReadOnlyList<KnownTown>> | a list Foyer comes with |
| `Foyer.InstallationsOwn.Now` | AsyncLocal<String> | the call's own |
| `Foyer.OwnCall` | made (Made), known (Made) | the last word made and the last read, each with its home |
| `Foyer.Upserts.Known` | ConcurrentDictionary<ValueTuple<String, String, String, String>, Keys> | which keys each table has, with the home and without |
| `Foyer.Wording.Now` | AsyncLocal<Way> | the request's own |
| `Mise.Server.Coles.SearchToken` | kept (ConcurrentDictionary<ValueTuple<Nullable<Guid>, String, String>, String>) | a search's tokens, by the home, its store and the partner |
| `Mise.Server.Cooking.CookSignal` | listening (Boolean) | one connection that listens. Each notice names its home |
| `Mise.Server.Data.DoneOnceHandler.Calls` | Object | a mark on a request |
| `Mise.Server.Plans.WeekRule` | gate (Lock) | whether somebody is writing down a first day just now. The day is in HomeMemory |
| `Prospera.Server.Feeds.FeedProviders` | All (IReadOnlyList<IBankFeedProvider>) | the kinds of feed there are |
| `Prospera.Server.Feeds.FeedRounds` | looked (ConcurrentDictionary<Guid, DateTimeOffset>) | by home: when its time of day was last looked at, until the shared loop asks the database (step 4) |
| `Prospera.Server.Infrastructure.HouseholdMemory` | homes (ConcurrentDictionary<Guid, Going>), workedOut (Int32) | by home: what's being worked out in this container, and which answers it has kept. The answers are in HomeMemory |
| `Prospera.Server.Mcp.AssistantTurns` | busy (ConcurrentDictionary<ValueTuple<Guid, SignIn>, Boolean>) | who's asking just now, by home and person |
| `Prospera.Server.ProsperaSettings.all` | IReadOnlyList<Setting> | the settings there are |
| `Prospera.Server.Web.AppPages.matchers` | List<ValueTuple<TemplateMatcher, Type>> | the pages there are |
| `Prospera.Server.Web.AppPages.routes` | HashSet<String> | the pages there are |
| `Prospera.Server.Web.SentForms` | running (ConcurrentDictionary<ValueTuple<Guid, Guid, Guid>, Task>) | what's being done just now, by home, person and form. The answers are in HomeMemory |

Left out: 58 static lists of words and figures that are only read, and what has nothing that changes.

### Wrong, or only looser, once two containers run the same part

| What | Why |
|---|---|
| `Foyer.Host.Infrastructure.RequestLimits` | each container counts by itself, so a limit is as many times larger. It's against floods |
| `Foyer.Host.Infrastructure.FetchedToday` | the same: what a home may have fetched in a day |
| `Foyer.Host.Notifications.PagesSent` | the same: how many pages somebody sends themselves |
| `Foyer.Host.Connections.AccessTokens` | each fetches its own, and the ones before stay good |
| `Foyer.Host.Lumen.Gateway` | each asks which models there are |
| `Foyer.Host.Infrastructure.LivePages` | each has the connections that were opened at it, and `Close` ends only those. Nothing closes any yet: what first does must tell the others (`ContainersSignal`) |
| `Foyer.Host.Parts.Presence` | each container knows only of its own pages, so one that nobody uses hears later of what was changed in another: in 30 seconds and not 5 |
| `Feeding.Module.Web.CameraWatchers` | each container closes only what it opened |
| `Feeding.Module.Api.Answers` | the old Lumen's, which is only on where its own gateway is set: an answer is followed in the container that writes it |
| `Prospera.Server.Infrastructure.HouseholdMemory` | each works an answer out for itself. It goes by the home's version |
| `Prospera.Server.Mcp.AssistantTurns` | one long question at a time in each container |
| `Prospera.Server.Web.SentForms` | a second press that reaches another container is refused by the database, and is told to look whether it went through, where one container would wait and show the page |

### Caches everybody shares

| File | Then |
|---|---|
| `Foyer.Shared/HomeMemory.cs` | the one way to what's remembered: the home in every key and as every entry's tag, and it fails without one |
| `Foyer.Host/Remembering/SharedMemory.cs` | what's behind it in Valkey, locked and signed |
| `Foyer.Host/Remembering/ValkeyWatch.cs` | the one connection to Valkey |
| `Modules/Feeding.Core/Data/FeedingContext.cs` | names the table of a cache from before Foyer: nothing writes it |
| `Modules/Feeding.Core/Models/Persistence/PersistenceEntities.cs` | the same |
| `Modules/Feeding.Core/Services/Persistence/PostgresDistributedCache.cs` | the same, and never registered |

### Queues in memory

| File | Then |
|---|---|

### Live pages

| Hub | Then |
|---|---|
| `FeedingHub` | a group for each home, which `LivePages` puts each connection in as it opens |
| `CookHub` | the same, and its own groups have the home in their names |

### What tells them something

| File | Then |
|---|---|
| `Foyer.Host/Infrastructure/LivePages.cs` | puts each connection in its home's group, and ends them |
| `Modules/Feeding.Module/Live.cs` | tells the home that changed. What may be any home's is told to each. It hears of other containers' changes by `ChangeSignal` |
| `Modules/Feeding.Module/Api/FeedingHub.cs` | tells only who has just come |
| `Modules/Mise/Cooking/CookSessionNotifier.cs` | a cook's group and the kitchen's have the home in their names |
| `Modules/Mise/Cooking/CookHub.cs` | joins those groups |

## Background services

21 run. In the code and never started: `ContainersSignal`, `EcowittCaptureService`.

### Has to change

| Service | Then |
|---|---|
| `Feeding.Module.Web.CameraSource` | one home's: the camera in the server's files |
| `Feeding.Module.Api.RoomReadings` | one home's: the station in the server's files |
| `Foyer.Host.Due.DueLoop` | the shared loop: it opens the home that the row names, in the one place where it opens one |
| `Mise.Server.Cooking.Help.CookHelpTidy` | the shared loop, a home at a time |
| `Mise.Server.Notifications.NotificationWorker` | the shared loop, a home at a time |
| `Potager.Notifications.NoticeWorker` | the shared loop, a home at a time |
| `Prospera.Server.Assistant.AssistantCallCleaner` | the shared loop, a home at a time |
| `Prospera.Server.Feeds.FeedWorker` | the shared loop, a home at a time |
| `Prospera.Server.Imports.ImportDraftCleaner` | the shared loop, a home at a time |
| `Prospera.Server.Imports.ImportLinker` | the shared loop, a home at a time |
| `Prospera.Server.Recurring.BillReminderWorker` | the shared loop, a home at a time |
| `Prospera.Server.StartAgain.KeptCopyCleaner` | the shared loop, a home at a time |
| `Prospera.Server.Web.SentFormCleaner` | the shared loop, a home at a time |
| `Tablinum.Upkeep.ReminderWorker` | the shared loop, a home at a time |

### Right as it is

| Service | Then |
|---|---|
| `Foyer.Host.Remembering.MemorySignal` | the installation's: one connection that listens, and each notice names its home |
| `Foyer.Host.Remembering.ValkeyWatch` | the installation's: whether Valkey is there |
| `Foyer.Host.Parts.Heartbeat` | the installation's: what's running |
| `Foyer.Host.Home.SettingsWatch` | the installation's: one question for every home's version, then only those that changed |
| `Mise.Server.Cooking.CookSignal` | the installation's: one connection that listens, and each notice names its home |
| `Feeding.Services.ChangeSignal` | the installation's: one connection that listens, and each notice names its home |
| `Feeding.Module.Web.CameraWatchers` | the installation's: closes what nobody watches |

## Files in the store

A file is in its home's folder, `homes/{household}/{part}/{name}`, put there by `PartFiles` and not by the part. Those there before are under `{part}/{name}`, and are the first home's alone. The mark `foyer-mark.txt` is beside them all.

| Part | Names |
|---|---|
| mise | `recipe-photos/{photo}/large.jpg` and `small.jpg` |

## What Foyer connects to

| Client | Where | What, and whose |
|---|---|---|
| `PartsAboutPeople.Client` | `Foyer.Host/FoyerApp.cs` | our own parts, about people. Carries the home |
| `HomeAssistantLink.Client` | `Foyer.Host/FoyerApp.cs` | a home's own Home Assistant, at a private address: on a hosted Foyer that would be the host's network, so it's off there |
| `Calendar.WebCalendars.Client` | `Foyer.Host/FoyerApp.cs` | calendars by address. Public addresses only. A home's own |
| `OpenMeteo.Client` | `Foyer.Host/FoyerApp.cs` | the weather, for a rounded place. Shared pace, a home's own place |
| `Microsoft365Link.Client` | `Foyer.Host/FoyerApp.cs` | each person's calendars, by the installation's registration |
| `GoogleLink.Client` | `Foyer.Host/FoyerApp.cs` | each person's calendars, by the installation's registration |
| `IPushTransport, WebPushTransport` | `Foyer.Host/FoyerApp.cs` | push services, by the installation's key |
| `PartsGateway` | `Foyer.Host/FoyerApp.cs` | our own parts. Carries the home |
| `Gateway.Client` | `Foyer.Host/Lumen/LumenSetup.cs` | the model gateway: the installation's. Which company, and the agreement, are a home's |
| `ModelsAtFront.Client` | `Foyer.Host/Models/ModelsSetup.cs` | our own front. Carries the home |
| `ServiceTries.Client` | `Foyer.Host/Services/ServiceTries.cs` | whoever runs Foyer, trying a service |
| `TClient` | `Foyer.Shared/ApiClients.cs` | our own API, for pages and links. Carries the home |
| `TClient` | `Foyer.Shared/ApiClients.cs` | our own API, for pages and links. Carries the home |
| `ILiteLlmClient, LiteLlmClient` | `Modules/Feeding.Core/FeedingCore.cs` | Feeding's old chat, which is off for good |
| `IEcowittClient, EcowittClient` | `Modules/Feeding.Module/FeedingModule.cs` | the weather station in the server's files: one home's |
| `CameraEndpoints.Client` | `Modules/Feeding.Module/FeedingModule.cs` | the camera's server in the server's files: one home's |
| `CameraSource.Client` | `Modules/Feeding.Module/FeedingModule.cs` | the same |
| `MiseApiClient` | `Modules/Mise/MiseModule.cs` | our own API. Carries the home |
| `IProductSearch, ProductSearch` | `Modules/Mise/MiseModule.cs` | the Coles search partner: one agreement, the installation's; off for other homes until they have their own |
| `RecipeImporter` | `Modules/Mise/MiseModule.cs` | recipe pages by address. Public addresses only |
| `BankSyncClient.Name` | `Modules/Prospera/ProsperaModule.cs` | a bank feed's company. Each home's own key |
| `RedbarkClient.Name` | `Modules/Prospera/ProsperaModule.cs` | a bank feed's company. Each home's own key |
| `ProsperaApiClient` | `Modules/Prospera/ProsperaModule.cs` | our own API. Carries the home |

Without a client of its own:

| File | What |
|---|---|
| `Foyer.Host/Connections/HomeAssistantLink.cs` | a home's own Home Assistant, at an address inside its house: absent where there are many homes |
| `Foyer.Host/Files/ChosenStore.cs` | the file store, the installation's |
| `Foyer.Host/Parts/PartRoutes.cs` | our own parts: carries the home |
| `Foyer.Host/Services/ServiceTries.cs` | whoever runs Foyer, trying a service |
| `Foyer.Shared/HomeAddress.cs` | services at an address inside the host's network, which only whoever runs Foyer may name |
| `Foyer.Shared/SafeHttp.cs` | what refuses private addresses |

Besides: PostgreSQL, the sign-in provider (ASP.NET Core's own client), and traces (`OTEL_EXPORTER_OTLP_ENDPOINT`). All the installation's.

## Settings

466 are declared. Each says itself who may set it. 139 are the platform's alone. The other 327 are a home's, a child's, a person's or a screen's, though whoever runs Foyer may narrow them. The platform's:

- **feeding** (15): `ages_refresh`, `button_rest`, `camera_stuck`, `camera_unwatched`, `camera_wait`, `camera_watching`, `file_held`, `file_size`, `page_refresh`, `room_every`, `room_old`, `room_refresh`, `same_press`, `sensor_wait`, `timeline_longest`
- **home** (80): `ask_lasts`, `asks_waiting`, `assistant_acts_kept`, `between_asks`, `calendar_late`, `calendar_refresh`, `calendar_wait`, `devices_each`, `fetch_ahead`, `fetched_fresh`, `fetches_a_day`, `files_kept`, `files_wait`, `form_too_big`, `heard_back`, `house_list_size`, `house_size`, `house_wait`, `house_weather_refresh`, `log_level`, `lumen_answer`, `lumen_at_once`, `lumen_drafts`, `lumen_found`, `lumen_history`, `lumen_history_letters`, `lumen_names_wait`, `lumen_question`, `lumen_quiet`, `lumen_tools`, `memory_most`, `microsoft_size`, `microsoft_wait`, `model_answer`, `model_letters`, `model_tokens`, `models_a_day`, `models_listed`, `new_build_look`, `no_lasts`, `noes_until_pause`, `notices_sent_kept`, `offline_again`, `offline_form`, `offline_save`, `offline_send`, `pages_sent`, `part_answer`, `part_connect`, `parts_beat`, `parts_kept`, `parts_make_do`, `parts_silence`, `push_life`, `push_wait`, `question_longest`, `rate_assistants`, `rate_home`, `rate_requests`, `rate_sign_in`, `rate_signed_out`, `requests_at_once`, `saved_page_after`, `search_longest`, `sent_changes_kept`, `settings_look`, `signed_in_idle`, `signed_in_most`, `unused_look`, `weather_kept`, `weather_refresh`, `weather_size`, `weather_wait`, `web_calendar_events`, `web_calendar_late`, `web_calendar_refresh`, `web_calendar_size`, `web_calendar_wait`, `web_calendars_each`, `yes_lasts`
- **mise** (19): `coles_search_page`, `coles_search_pages`, `coles_search_tries`, `coles_search_wait`, `cook_photo_file`, `early_steps_worth`, `import_size`, `import_tags`, `import_wait`, `most_packs`, `nothing_kept`, `notices_look`, `plan_news_worth`, `products_kept`, `recipes_page`, `recipes_page_most`, `start_by_worth`, `thaw_worth`, `timers_worth`
- **potager** (3): `forecast_days`, `notices_look`, `pantry_wait`
- **prospera** (16): `calls_kept`, `changes_page`, `drafts_kept`, `drafts_look`, `exports_at_once`, `exports_wait`, `forecast_memory`, `forecasts_at_once`, `forecasts_remembered`, `import_accounts`, `import_rows`, `import_size`, `own_api_tries`, `page_most`, `sent_answers_for`, `sent_forms`
- **tablinum** (6): `paper_size`, `papers_each`, `reminders_look`, `still_worth`, `uploads_at_once`, `work_page`

What only the server's files say:

| Key | Whose |
|---|---|
| `Foyer` | the installation's |
| `Home:FirstIn` | one home's: who is its first adult |
| `Modules` | the installation's |
| `Remote` | the installation's |
| `Self` | the installation's |
| `ConnectionStrings` | the installation's |
| `Auth` | the installation's |
| `Authentication` | the installation's |
| `Authorization` | the installation's |
| `DataProtection` | the installation's |
| `ForwardedHeaders` | the installation's |
| `Kestrel` | the installation's |
| `AllowedHosts` | the installation's |
| `Urls` | the installation's |
| `Logging` | the installation's |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | the installation's |
| `Push` | the installation's: one key for every phone |
| `Microsoft365` | the installation's: its registration |
| `Google` | the installation's: its registration |
| `Weather` | the installation's: which service, and how fast it's asked |
| `Features` | the installation's |
| `Lumen:LiteLlm` | the installation's gateway |
| `Lumen:SentTo` | the installation's: who the gateway sends to. Agreeing is a home's |
| `Lumen:Models` | the installation's |
| `Files` | the installation's |
| `Camera` | one home's: absent where there are many |
| `Ecowitt` | one home's: absent where there are many |
| `Coles` | one home's: one agreement with a search |

## What the two-household test has to go through

| Part | Methods | of them take an id | Pages | of them have one in the address | Other addresses | Assistants' tools |
|---|---|---|---|---|---|---|
| home | 113 | 58 | 48 | 7 | 91 | 20 |
| mise | 143 | 111 | 61 | 35 | 151 | 119 |
| prospera | 223 | 169 | 160 | 93 | 315 | 15 |
| feeding | 112 | 105 | 35 | 10 | 52 | 81 |
| potager | 74 | 60 | 33 | 12 | 43 | 73 |
| tablinum | 53 | 40 | 23 | 9 | 41 | 50 |

The test lists these itself, from the running app, so none can be left out.
