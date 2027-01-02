using Mise.Server.Auth;
using Mise.Server.Coles;

namespace Mise.Server;

/// <summary>
/// What a home, a person, a screen or whoever runs Foyer may set of Mise (ADR-0019). Read them each time, never into a constant.
/// Not here, as they're for safety: how long leftovers keep in the fridge, how long meat may sit out, and a roast's probe temperatures.
/// </summary>
public static class MiseSettings
{
    private const string Planning = "Planning meals", Leftovers = "Leftovers and the freezer", Recipes = "Recipes and serves", Shopping = "Shopping", Timers = "Timers and cooking", Running = "Limits";

    public static readonly Setting<bool> Coles = Setting.Flag("mise.coles", ColesOptions.Section + ":" + nameof(ColesOptions.Enabled), "Coles", "Sends the shopping list to your Coles trolley, and finds products there.", on: false);

    // Planning meals

    /// <summary>Kept beside the plans it's about, and changed only at <see cref="WeekStartPage"/>: read it from <see cref="Plans.WeekRule"/>, never from the settings.</summary>
    public static readonly Setting<DayOfWeek> WeekStarts = Homes(Setting.Weekday("mise.week_starts", null, "Meal plan weeks start on", "For the plan and its shopping lists. The lists you have change with it.", DayOfWeek.Saturday)) with { Takes = Takes.Converts, Group = Planning, Everyday = true };

    public const string WeekStartPage = "/mise/week";

    /// <summary>The device's cookie is the one it had before this was a setting.</summary>
    public static readonly Setting<string> PlanRange = Everyones(Setting.Choice("mise.plan_range", "Mise:PlanRange", "Days the plan opens on", "A rolling week moves along with today. Each screen remembers its own once somebody chooses there.",
        "rolling", [("rolling", "Rolling week"), ("week", "This week"), ("fortnight", "Two weeks")])) with { Lowest = SettingLevel.Device, Cookie = Web.PlanRanges.CookieName, Group = Planning, Everyday = true };

    public static readonly Setting<int> DaysBack = Own(Setting.Number("mise.plan_days_back", "Mise:PlanDaysBack", "Past days on the plan", "How many days before today are shown.", 2, 0, 6)) with { Measure = "days", Group = Planning };

    public static readonly Setting<int> DaysShown = Own(Setting.Number("mise.plan_days_shown", "Mise:PlanDaysShown", "Days in a rolling week", "Past days, today and the days after. Today is always there.", 7, 5, 14)) with { Measure = "days", Group = Planning };

    public static readonly Setting<int> WeeksToJump = Homes(Setting.Number("mise.weeks_to_jump", "Mise:WeeksToJump", "Weeks to jump to", "How many weeks ahead “Week of…” lists, on the plan and the shopping list.", 4, 1, 12)) with { Measure = "weeks", Group = Planning };

    public static readonly Setting<int> WeeksAhead = Homes(Setting.Number("mise.weeks_ahead", "Mise:WeeksAhead", "Weeks one meal can be planned ahead", "How far on “Which days?” goes when a meal is planned.", 3, 1, 12)) with { Measure = "weeks", Group = Planning };

    public static readonly Setting<bool> SnacksAlways = Homes(Setting.Flag("mise.snacks_always", "Mise:SnacksAlways", "Always show snacks", "Off, snacks are on the plan only once something is in them.", on: false)) with { Group = Planning };

    public static readonly Setting<bool> SupperAlways = Homes(Setting.Flag("mise.supper_always", "Mise:SupperAlways", "Always show supper", "Off, supper is on the plan only once something is in it.", on: false)) with { Group = Planning };

    public static readonly Setting<string> NewMealSlot = Own(Setting.Choice("mise.new_meal_slot", "Mise:NewMealSlot", "Meal chosen first when planning", "What a meal is planned for when you haven't said which.",
        "dinner", [("breakfast", "Breakfast"), ("lunch", "Lunch"), ("snacks", "Snacks"), ("dinner", "Dinner"), ("supper", "Supper")])) with { Group = Planning };

    public static readonly Setting<string> WhichDaysSlots = Homes(Setting.Choice("mise.which_days_slots", "Mise:WhichDaysSlots", "Meals under “Which days?”", "What one meal can be planned for on several days. The one you opened is always there.",
        "lunch,dinner", [("dinner", "Dinner"), ("lunch,dinner", "Lunch and dinner"), ("breakfast,lunch,dinner", "Breakfast, lunch and dinner"), ("breakfast,lunch,snacks,dinner,supper", "Every meal")])) with { Group = Planning };

    public static readonly Setting<int> MostDaysAtOnce = Homes(Setting.Number("mise.most_days_at_once", "Mise:MostDaysAtOnce", "Days one meal can be planned on at once", "The most that can be ticked under “Which days?”.", 14, 7, 28)) with { Measure = "days", Group = Planning };

    public static readonly Setting<int> FreeNightReach = Homes(Setting.Number("mise.free_night_reach", "Mise:FreeNightReach", "How far to look for a free night", "When a swap would send a meal to a night that's gone, it goes to the next free one.", 14, 7, 28)) with { Measure = "days", Group = Planning };

    // Leftovers and the freezer

    public static readonly Setting<int> FridgeDays = Homes(Setting.Number("mise.fridge_days", "Mise:FridgeDays", "Leftovers keep in the fridge", "Later ones are marked to freeze as you plate up. Food authorities say about 3 days, and 2 for cooked rice and pasta.", Plans.LeftoversRules.FridgeDays, 1, Plans.LeftoversRules.MostFridgeDays))
        with { Measure = "days", Group = Leftovers };

    /// <summary>It can only be made shorter.</summary>
    public static readonly Setting<int> LeftoversLatest = Homes(Setting.Number("mise.leftovers_latest", "Mise:LeftoversLatest", "Latest leftovers after a meal", "Any later than the fridge keeps them come from the freezer.", Plans.LeftoversRules.MaxDays, 1, Plans.LeftoversRules.MaxDays))
        with { Measure = "days", Group = Leftovers };

    public static readonly Setting<bool> OfferCookOnce = Homes(Setting.Flag("mise.offer_cook_once", "Mise:OfferCookOnce", "Offer to cook once for two nights", "When a recipe is on the plan twice within reach, the later meal can be the first one's leftovers.", on: true)) with { Group = Leftovers };

    public static readonly Setting<int> FreezerStale = Homes(Setting.Number("mise.freezer_stale", "Mise:FreezerStale", "Use frozen meals within", "Older than this, one is marked to eat soon.", 3, 1, 12)) with { Measure = "months", Group = Leftovers };

    public static readonly Setting<int> FreezerOnlyPortions = Homes(Setting.Number("mise.freezer_only_portions", "Mise:FreezerOnlyPortions", "Cooking just for the freezer makes", "What “Portions to freeze” starts at.", 8, 1, 24)) with { Measure = "portions", Group = Leftovers };

    // Recipes and serves

    public static readonly Setting<int> PizzaSize = Homes(Setting.Number("mise.pizza_size", "Mise:PizzaSize", "Usual pizza size", "How big a pizza is across, when planning one. 300 mm is 30 cm, or 12 inches. Toppings are written for this size.", 300, 100, 600)) with { Measure = "mm", Group = Recipes };

    public static readonly Setting<int> PizzaCount = Homes(Setting.Number("mise.pizza_count", "Mise:PizzaCount", "Pizzas made at a time", "What a pizza night starts at, whoever is home. You can change it for each one.", 4, 1, 20)) with { Measure = "pizzas", Group = Recipes };

    public static readonly Setting<string> PizzaSizesIn = Homes(Setting.Choice("mise.pizza_sizes_in", "Mise:PizzaSizesIn", "Pizza sizes in", "The other is beside it where there's room.", "cm", [("cm", "Centimetres"), ("inches", "Inches")])) with { Group = Recipes };

    /// <summary>What's ticked when a meal with choices is opened. Read by <c>ChosenMeals.Usual</c>.</summary>
    public static readonly Setting<string> MealTicks = Homes(Setting.Choice("mise.meal_ticks", "Mise:MealTicks", "A meal with choices starts with", "What's ticked when you open Pizza, Tacos or the like to plan it.", "usual", [("usual", "Its usual ones"), ("last", "What you had last time"), ("none", "Nothing ticked")])) with { Group = Planning };

    /// <summary>Where a search puts meals. Read by <c>MealSearch</c>.</summary>
    public static readonly Setting<string> MealsFirst = Homes(Setting.Choice("mise.meals_first", "Mise:MealsFirst", "Meals in a search", "“Pizza” finds the meal and its dough.", "first", [("first", "Above recipes"), ("mixed", "Among recipes, best match first")])) with { Group = Planning };

    /// <summary>The home's own words for a meal's parts. Read by <c>PartKinds.Words</c>.</summary>
    public static readonly Setting<string> PartWords = Homes(Setting.Words("mise.part_words", "Mise:PartWords", "Your words for a meal's parts", "As “Sauce = Gravy; Garnish = To finish”. The rest keep ours.", "", 400)) with { Group = Planning };

    public static readonly Setting<int> ServesWhenUnknown = Homes(Setting.Number("mise.serves_when_unknown", "Mise:ServesWhenUnknown", "Serves when nobody is named", "For leftovers, takeaway and freezer meals, while nobody is listed under Who eats here.", 4, 1, 12)) with { Measure = "serves", Group = Recipes };

    public static readonly Setting<int> NewRecipeServes = Homes(Setting.Number("mise.new_recipe_serves", "Mise:NewRecipeServes", "A new recipe serves", "And one brought in from a page that doesn't say.", 4, 1, 12)) with { Measure = "serves", Group = Recipes };

    /// <summary>For a child added from now on. Those here keep the portion they have.</summary>
    public static readonly Setting<string> ChildPortion = Homes(Setting.Choice("mise.child_portion", "Mise:ChildPortion", "A new child's portion", "Beside an adult's. Children already here keep theirs.", "0.75", [("0.5", "Half"), ("0.75", "Three quarters"), ("1", "The same")])) with { Group = Recipes };

    public static readonly Setting<int> NewGuideOven = Homes(Setting.Number("mise.new_guide_oven", "Mise:NewGuideOven", "Oven for a new roasting guide", "What the oven starts at when you add a guide.", 180, 100, 250)) with { Measure = "°C", Group = Recipes };

    /// <summary>For those added from now on. The small one, for lists, is always the same (<see cref="Recipes.RecipePhotos.SmallSide"/>).</summary>
    public static readonly Setting<int> RecipePhotoSide = Homes(Setting.Number("mise.recipe_photo_side", "Mise:RecipePhotoSide", "Longest side of a recipe's photos", "They're made this size as they're added. Larger shows more and takes more room. Photos already here stay as they are.", 1600, 800, 2400)) with { Measure = "pixels", Group = Recipes };

    public static readonly Setting<bool> AskNextTime = Homes(Setting.Flag("mise.ask_next_time", "Mise:AskNextTime", "“Anything to change next time?”", "A line to press after a cook and on its recipe, with what the cook says for certain: a step that took longer, what a roast weighed. Off, nothing is asked or offered, and notes already there can still be read.", on: true)) with { Group = Recipes };

    public static readonly Setting<bool> SuggestChanges = Homes(Setting.Flag("mise.suggest_changes", "Mise:SuggestChanges", "Lumen may turn notes into changes", "Somebody presses for it, and ticks what to change. Only where Lumen is on for Mise.", on: true)) with { Group = Recipes };

    public static readonly Setting<int> RecipeNotesEach = Homes(Setting.Number("mise.recipe_notes_each", "Mise:RecipeNotesEach", "Notes a recipe can have", "For next time. One that has more keeps them.", 30, 5, 100)) with { Measure = "notes", Group = Recipes };

    public static readonly Setting<int> RecipePhotosEach = Homes(Setting.Number("mise.recipe_photos_each", "Mise:RecipePhotosEach", "Photos a recipe can have", "Those of the dish and of its steps together. One that has more keeps them.", 20, 1, 50)) with { Measure = "photos", Group = Recipes };

    // Shopping

    /// <summary>The shopping list's sums alone: recipes stay as they're written.</summary>
    public static readonly Setting<string> Measures = Setting.Choice("mise.measures", "Mise:Measures", "Spoons and cups", "For working out how many packs to buy. Recipes stay as they're written.", "20", [("20", "Australian: a tablespoon is 20 mL"), ("15", "A tablespoon is 15 mL")]) with { Group = Shopping };

    /// <summary>The device's cookie is the one it had before this was a setting.</summary>
    public static readonly Setting<string> ShoppingView = Everyones(Setting.Choice("mise.shopping_view", "Mise:ShoppingView", "Shopping list shown as", "Each screen remembers its own once somebody chooses there.", "all", [("all", "All items"), ("meal", "By meal")]))
        with { Lowest = SettingLevel.Device, Cookie = Web.ShoppingByMeal.CookieName, Needs = null, Group = Shopping, Everyday = true };

    /// <summary>How far a list from today goes, today one of the days. Read by <see cref="Plans.ShoppingScope.Ahead"/>.</summary>
    public static readonly Setting<string> ShopAhead = Homes(Setting.Choice("mise.shop_ahead", "Mise:ShopAhead", "“Shop today” looks ahead", "How many days' meals it buys for. You can change it each time.",
        "7", [("week", "To the end of the week"), ("3", "3 days"), ("5", "5 days"), ("7", "7 days"), ("14", "14 days")])) with { Group = Shopping };

    public static readonly Setting<bool> FreshShopKeepsHome = Homes(Setting.Flag("mise.fresh_shop_keeps_home", "Mise:FreshShopKeepsHome", "A fresh shop remembers what's at home", "Off, it asks again about everything under “Check you have these”.", on: true)) with { Group = Shopping };

    public static readonly Setting<int> ProductsFirst = Homes(Setting.Number("mise.products_first", "Mise:ProductsFirst", "Ingredients without a product, shown first", "The most used of them. The rest are behind “Show all”.", 25, 4, 50)) with { Group = Shopping };

    /// <summary>Kept as a number, and four digits when it's sent. 0 until the home chooses: nobody is given another's.</summary>
    public static readonly Setting<int> ColesStore = Setting.Number("mise.coles_store", "Mise:ColesStore", "Coles store searched", "Its number, without any noughts in front. Prices and what's stocked are that store's. At 0 none is chosen, and products aren't looked up.", 0, 0, 9999) with { Group = Shopping };

    public static readonly Setting<int> ShelfResults = Homes(Setting.Number("mise.shelf_results", "Mise:ShelfResults", "Search results beside the plan", "On a wide screen, under “Add to the week”.", 12, 4, 50)) with { Group = Planning };

    public static readonly Setting<int> ShelfGarden = Homes(Setting.Number("mise.shelf_garden", "Mise:ShelfGarden", "Garden recipes beside the plan", "Those that use what's ready to pick.", 4, 4, 50)) with { Group = Planning };

    // Timers and cooking

    public static readonly Setting<IReadOnlyList<int>> TimerPresets = Own(Setting.Numbers("mise.timer_presets", "Mise:TimerPresets", "Quick timers", "Minutes, one button each. The first eight are shown.", [1, 3, 5, 8, 10, 12, 15, 20], 1, 180))
        with { Children = true, Measure = "minutes", Group = Timers, Everyday = true };

    public static readonly Setting<int> TimerMore = Homes(Setting.Number("mise.timer_more", "Mise:TimerMore", "A timer that's done can be given", "With one press, and as often as it takes.", 5, 1, 30)) with { Measure = "more minutes", Group = Timers };

    public static readonly Setting<int> TimerStartsAt = Homes(Setting.Number("mise.timer_starts_at", "Mise:TimerStartsAt", "A new timer starts at", "Unless the step you're on says how long.", 10, 1, 60)) with { Measure = "minutes", Group = Timers };

    public static readonly Setting<int> TimersListed = Homes(Setting.Number("mise.timers_listed", "Mise:TimersListed", "Keep a done timer listed for", "Unless somebody clears it first.", 12, 1, 72)) with { Measure = "hours", Group = Timers };

    public static readonly Setting<int> CooksListed = Homes(Setting.Number("mise.cooks_listed", "Mise:CooksListed", "Keep an unfinished cook listed for", "From when it was started. After that it still opens from its own link.", 24, 1, 72)) with { Measure = "hours", Group = Timers };

    public static readonly Setting<TimeOnly> EatAt = Homes(Setting.TimeOfDay("mise.eat_at", "Mise:EatAt", "Usual time to eat", "What “Eat at a set time” starts at, for a meal with no time of its own.", new(18, 30))) with { Group = Timers, Everyday = true };

    public static readonly Setting<int> OvenHeats = Homes(Setting.Number("mise.oven_heats", "Mise:OvenHeats", "The oven heats up in", "How long before it's needed a cook says to turn it on.", 20, 5, 45)) with { Measure = "minutes", Group = Timers };

    public static readonly Setting<int> AirFryerHeats = Homes(Setting.Number("mise.air_fryer_heats", "Mise:AirFryerHeats", "The air fryer heats up in", "How long before it's needed a cook says to turn it on. 0 when yours needs no heating.", 3, 0, 10)) with { Measure = "minutes", Group = Timers };

    /// <summary>One of what a guide offers, and only where it does. Nobody having chosen is a choice of its own, so medium rare that somebody did choose is never cooked less. What the probe should read for each is the guide's, and nobody's to set here.</summary>
    public static readonly Setting<string> Doneness = Own(Setting.Choice("mise.doneness", "Mise:Doneness", "Roasts cooked to", "Where the roast's guide offers it, or the next more done. As usual is medium rare, else medium. Poultry, pork and mince keep to what's safe for them.",
        "usual", [("usual", "As usual"), ("rare", "Rare"), ("medium_rare", "Medium rare"), ("medium", "Medium"), ("medium_well", "Medium well"), ("well_done", "Well done")])) with { Group = Timers };

    public static readonly Setting<int> KeptOffline = Homes(Setting.Number("mise.kept_offline", "Mise:KeptOffline", "Weeks kept for when you're offline", "This week and those after it: their plan, their shopping list and what's needed to cook them.", 2, 1, 4)) with { Measure = "weeks", Group = Planning };

    /// <summary>A timer that's done is always heard at least once: neither can be nothing.</summary>
    public static readonly Setting<TimeSpan> AlarmEvery = Everyones(Setting.Duration("mise.alarm_every", "Mise:AlarmEvery", "A done timer rings every", "Until somebody stops it, or it has rung for long enough.", TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(1)))
        with { Lowest = SettingLevel.Device, Cookie = "mise-alarm-every", Group = Timers };

    /// <summary>How long before a cook's time to eat Finish asks first. Read by <c>CookSessionModel.ReadyToFinish</c> and <c>js/offline-cook.js</c>.</summary>
    public static readonly Setting<int> FinishAsks = Homes(Setting.Number("mise.finish_asks", "Mise:FinishAsks", "Finish asks first", "When it's pressed at least this long before it's time to eat. 0 never asks.", 30, 0, 240)) with { Measure = "minutes", Group = Timers };

    public static readonly Setting<TimeSpan> AlarmFor = Everyones(Setting.Duration("mise.alarm_for", "Mise:AlarmFor", "A done timer rings for", "Then it only shows that it's done.", TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(10)))
        with { Lowest = SettingLevel.Device, Cookie = "mise-alarm-for", Group = Timers };

    /// <summary>There's no silent one: a timer nobody hears is a dinner burnt.</summary>
    public static readonly Setting<string> ChimeLoud = Everyones(Setting.Choice("mise.chime_loud", "Mise:ChimeLoud", "How loud cooking timers sound", "Each screen remembers its own.", "usual", [("quiet", "Quiet"), ("usual", "As usual"), ("loud", "Loud")]))
        with { Lowest = SettingLevel.Device, Cookie = "mise-chime", Group = Timers, Everyday = true };

    /// <summary>The sun at the top of cook mode is a screen's own (<c>js/cook-sound.js</c>).</summary>
    public static readonly Setting<bool> ScreenOn = Everyones(Setting.Flag("mise.screen_on", "Mise:ScreenOn", "Keep the screen on while cooking", "In cook mode, and while a cooking timer is running. Each screen remembers its own once somebody presses the sun there.", on: true))
        with { Lowest = SettingLevel.Device, Cookie = "mise-screen-on", Group = Timers };

    public static readonly Setting<string> CookTabTurns = Everyones(Setting.Choice("mise.cook_tab_turns", "Mise:CookTabTurns", "Change the Cook tab's picture", "A pot, a barbecue, an ice cream maker: another as you open a page, no more often than this.",
        "15", [("15", "Every 15 minutes"), ("30", "Every half hour"), ("60", "Every hour"), ("0", "Never: always the flame")])) with { Group = Timers };

    public static readonly Setting<int> StartByAhead = Own(Setting.Number("mise.start_by_ahead", "Mise:StartByAhead", "Say it's nearly time to start cooking", "This long before a planned meal with a time needs starting. You're told again when it does.", 15, 5, 60))
        with { Measure = "minutes", Takes = Takes.NextRound, Group = Timers, Everyday = true };

    public static readonly Setting<TimeOnly> EarlyStepsAt = Own(Setting.TimeOfDay("mise.early_steps_at", "Mise:EarlyStepsAt", "Early steps start at",
        "For what's done days ahead of a meal, such as pizza dough, where its wait allows it. A meal with one cook goes by theirs. You can change it for each meal on the plan.", new(18, 0))) with { Takes = Takes.NextRound, Group = Timers };

    public static readonly Setting<int> EarlyStepsAhead = Own(Setting.Number("mise.early_steps_ahead", "Mise:EarlyStepsAhead", "Say an early step is coming", "This long before it starts. 0 says it when it does.", 30, 0, 720))
        with { Measure = "minutes", Takes = Takes.NextRound, Group = Timers };

    // Asking Lumen while cooking (ADR-0012). Who may is a permission, given to each person at /people.

    public static readonly Setting<bool> CookHelp = Homes(Setting.Flag("mise.cook_help", "Mise:CookHelp", "Ask Lumen while cooking", "“Does this look right?” in cook mode, for those allowed to. Off, nobody can, and cooking is as it was.", on: true)) with { Group = Timers, Everyday = true };

    /// <summary>Goes for what's asked as well: the words say as much as the photo does.</summary>
    public static readonly Setting<string> CookPhotosKept = Homes(Setting.Choice("mise.cook_photos_kept", "Mise:CookPhotosKept", "Photos and questions from cooking are kept", "Only whoever asked can see theirs. A cook nobody finishes has its own removed after a week.",
        "cook", [("cook", "Until the cook is finished"), ("7", "For 7 days"), ("30", "For 30 days"), ("recipe", "Until the recipe is deleted")])) with { Group = Timers };

    public static readonly Setting<int> CookPhotoSide = Homes(Setting.Number("mise.cook_photo_side", "Mise:CookPhotoSide", "Longest side of a cooking photo", "It's made this size before it's kept or sent. Larger shows more, takes longer and costs more to send.", 1280, 640, 2048)) with { Measure = "pixels", Group = Timers };

    public static readonly Setting<int> CookQuestions = Homes(Setting.Number("mise.cook_questions", "Mise:CookQuestions", "Cooking questions each person may ask a day", "Then not until tomorrow.", 30, 1, 200)) with { Measure = "questions", Group = Timers };

    // Whoever runs Foyer's

    public static readonly Setting<int> CookPhotoFile = Runs(Setting.Size("mise.cook_photo_file", "Mise:CookPhotoFile", "Largest photo taken in", "Of a recipe, or while cooking: as it comes from the phone, before it's made smaller.", 15 << 20, 2 << 20, 20 << 20));

    public static readonly Setting<TimeSpan> StartByWorth = Runs(Setting.Duration("mise.start_by_worth", "Mise:StartByWorth", "“Time to start cooking” is still worth sending for", "One that's later than this isn't sent.", TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(20))) with { Takes = Takes.NextRound };

    public static readonly Setting<TimeSpan> EarlyStepsWorth = Runs(Setting.Duration("mise.early_steps_worth", "Mise:EarlyStepsWorth", "An early step is still worth sending for", "One that's later than this isn't sent.", TimeSpan.FromHours(2), TimeSpan.FromMinutes(30), TimeSpan.FromHours(6))) with { Takes = Takes.NextRound };

    public static readonly Setting<TimeSpan> TimersWorth = Runs(Setting.Duration("mise.timers_worth", "Mise:TimersWorth", "A done timer is still worth sending for", "And the oven's changes. One that's later than this isn't sent.", TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(150), TimeSpan.FromMinutes(10))) with { Takes = Takes.NextRound };

    public static readonly Setting<TimeSpan> ThawWorth = Runs(Setting.Duration("mise.thaw_worth", "Mise:ThawWorth", "“Thaw from the freezer” is still worth sending for", "One that's later than this isn't sent.", TimeSpan.FromHours(12), TimeSpan.FromHours(6), TimeSpan.FromHours(24))) with { Takes = Takes.NextRound };

    public static readonly Setting<TimeSpan> PlanNewsWorth = Runs(Setting.Duration("mise.plan_news_worth", "Mise:PlanNewsWorth", "News of the plan is still worth sending for", "Who suggested, voted for or picked a meal. What's later than this, as after a stop, isn't sent.", TimeSpan.FromHours(1), TimeSpan.FromMinutes(5), TimeSpan.FromHours(1))) with { Takes = Takes.NextRound };

    public static readonly Setting<TimeSpan> NoticesLook = Runs(Setting.Duration("mise.notices_look", "Mise:NoticesLook", "Look for notifications to send every", "More often tells people sooner, and works the server harder.", TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(120))) with { Takes = Takes.NextRound };

    public static readonly Setting<int> MostPacks = Runs(Setting.Number("mise.most_packs", "Mise:MostPacks", "Most of one product sent to Coles", "Asked for more, the trolley gets this many.", 99, 10, 99)) with { Measure = "packs" };

    public static readonly Setting<int> RecipesPage = Runs(Setting.Number("mise.recipes_page", "Mise:RecipesPage", "Recipes in one answer", "When whatever asks doesn't say how many.", 50, 10, 200)) with { Measure = "recipes" };

    public static readonly Setting<int> RecipesPageMost = Runs(Setting.Number("mise.recipes_page_most", "Mise:RecipesPageMost", "Most recipes in one answer", "However many are asked for.", 200, 10, 200)) with { Measure = "recipes" };

    public static readonly Setting<int> ImportSize = Runs(Setting.Size("mise.import_size", "Mise:ImportSize", "Largest page a recipe is brought in from", "A bigger one is refused.", 3 << 20, 1 << 20, 10 << 20));

    public static readonly Setting<int> ImportTags = Runs(Setting.Number("mise.import_tags", "Mise:ImportTags", "Most tags brought in with a recipe", "The first of them are kept.", 20, 0, 50)) with { Measure = "tags" };

    public static readonly Setting<TimeSpan> ImportWait = Runs(Setting.Duration("mise.import_wait", "Mise:ImportWait", "Wait for a recipe's page", "How long another site has to answer.", TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30)));

    public static readonly Setting<int> SearchPage = Runs(Setting.Number("mise.coles_search_page", "Mise:ColesSearchPage", "Products asked for at a time", "In each page of a product search.", 100, 20, 100)) with { Measure = "products" };

    public static readonly Setting<int> SearchPages = Runs(Setting.Number("mise.coles_search_pages", "Mise:ColesSearchPages", "Pages of a product search", "The most that are asked for.", 3, 1, 5)) with { Measure = "pages" };

    public static readonly Setting<int> SearchTries = Runs(Setting.Number("mise.coles_search_tries", "Mise:ColesSearchTries", "Times to try a failed product search again", "When the search fails for a moment.", 2, 0, 3)) with { Measure = "tries" };

    public static readonly Setting<TimeSpan> SearchWait = Runs(Setting.Duration("mise.coles_search_wait", "Mise:ColesSearchWait", "Wait for a product search", "How long it has to answer each time it's asked.", TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30)));

    public static readonly Setting<int> ProductsKept = Runs(Setting.Number("mise.products_kept", "Mise:ProductsKept", "Keep a product search for", "The same words are answered from what was found, without asking again.", 30, 1, 90)) with { Measure = "days" };

    public static readonly Setting<int> NothingKept = Runs(Setting.Number("mise.nothing_kept", "Mise:NothingKept", "Keep a search that found nothing for", "Then the same words are asked for again.", 1, 1, 90)) with { Measure = "days" };

    public static IReadOnlyList<Setting> All { get; } =
    [
        Coles, WeekStarts, PlanRange, DaysBack, DaysShown, WeeksToJump, WeeksAhead, SnacksAlways, SupperAlways, NewMealSlot, WhichDaysSlots, MostDaysAtOnce, FreeNightReach, ShelfResults, ShelfGarden,
        FridgeDays, LeftoversLatest, OfferCookOnce, FreezerStale, FreezerOnlyPortions, PizzaSize, PizzaCount, PizzaSizesIn, MealTicks, MealsFirst, PartWords, ServesWhenUnknown, NewRecipeServes, RecipePhotoSide, RecipePhotosEach, AskNextTime, SuggestChanges, RecipeNotesEach, ChildPortion, NewGuideOven, Measures, ShoppingView, ShopAhead, FreshShopKeepsHome, ProductsFirst, ColesStore,
        EatAt, OvenHeats, AirFryerHeats, Doneness, KeptOffline, StartByAhead, EarlyStepsAt, EarlyStepsAhead, TimerPresets, TimerStartsAt, TimerMore, TimersListed, CooksListed, ChimeLoud, AlarmEvery, AlarmFor, FinishAsks, ScreenOn, CookTabTurns, CookHelp, CookPhotosKept, CookPhotoSide, CookQuestions,
        MostPacks, RecipesPage, RecipesPageMost, ImportSize, ImportTags, ImportWait, SearchPage, SearchPages, SearchTries, SearchWait, ProductsKept, NothingKept,
        StartByWorth, EarlyStepsWorth, TimersWorth, ThawWorth, PlanNewsWorth, NoticesLook, CookPhotoFile,
    ];

    /// <summary>Whether the home says its pizza sizes in inches.</summary>
    public static bool Inches(this ISettings settings) => settings.Get(PizzaSizesIn) == "inches";

    /// <summary>What it is until somebody says otherwise.</summary>
    public static T Usually<T>(this Setting<T> setting) => setting.Of(setting.Usual);

    /// <summary>For whoever is asking on what they're asking with; the home's where nobody is.</summary>
    public static T Get<T>(this ISettings settings, Setting<T> setting, HttpContext? http) => settings.Get(setting, http is null ? Whom.Home : Whom.Asking(http));

    // The home's, by whoever plans the meals.
    private static Setting<T> Homes<T>(Setting<T> setting) => setting with { Needs = MisePolicies.Plan };
    // And an adult's own.
    private static Setting<T> Own<T>(Setting<T> setting) => setting with { Needs = MisePolicies.Plan, Lowest = SettingLevel.Person };
    // And a child's or a guest's.
    private static Setting<T> Everyones<T>(Setting<T> setting) => setting with { Needs = null, Lowest = SettingLevel.Person, Children = true, Guests = true };
    private static Setting<T> Runs<T>(Setting<T> setting) => setting with { Highest = SettingLevel.Platform, Lowest = SettingLevel.Platform, Group = Running };
}
