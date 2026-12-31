using System.Globalization;
using System.Text;
using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Models;
using Feeding.Models.Events;
using Feeding.Models.Measurements;
using Feeding.Models.Medications;
using Feeding.Models.Solids;
using Feeding.Services;
using Microsoft.EntityFrameworkCore;
using MealRow = Feeding.Models.Solids.Meal;
using MedicineRow = Feeding.Models.Medications.Medicine;
using EventCategory = Feeding.Models.Events.EventCategory;
using Severity = Feeding.Models.Solids.ReactionSeverity;

namespace Feeding.Module.Api;

/// <summary>The foods, meals and medicines there are, by name: a table has no more than that to know them by. One that was deleted is still itself, but comes after one that wasn't.</summary>
internal sealed class Names
{
    private Dictionary<int, SolidFood> foods = [];
    private Dictionary<int, MedicineRow> medicines = [];
    private Dictionary<string, SolidFood> foodsBy = [];
    private Dictionary<string, MealRow> mealsBy = [];
    private Dictionary<string, MedicineRow> medicinesBy = [];

    public static async Task<Names> ReadAsync(FeedingContext db, CancellationToken ct)
    {
        var foods = await db.SolidFoods.IgnoreQueryFilters([FeedingContext.Deleted]).OrderBy(f => f.IsDeleted).ThenBy(f => f.Id).ToListAsync(ct);
        var meals = await db.Meals.IgnoreQueryFilters([FeedingContext.Deleted]).OrderBy(m => m.IsDeleted).ThenBy(m => m.Id).ToListAsync(ct);
        var medicines = await db.Medicines.IgnoreQueryFilters([FeedingContext.Deleted]).OrderBy(m => m.IsDeleted).ThenBy(m => m.Id).ToListAsync(ct);
        return new()
        {
            foods = foods.ToDictionary(f => f.Id), medicines = medicines.ToDictionary(m => m.Id),
            foodsBy = First(foods, f => f.Name), mealsBy = First(meals, m => m.Name), medicinesBy = First(medicines, m => m.Name),
        };

        static Dictionary<string, T> First<T>(IEnumerable<T> all, Func<T, string> name) => all.GroupBy(x => MedicineNames.Key(name(x))).ToDictionary(g => g.Key, g => g.First());
    }

    public SolidFood? Food(string name) => foodsBy.GetValueOrDefault(MedicineNames.Key(name));
    public MealRow? Meal(string name) => mealsBy.GetValueOrDefault(MedicineNames.Key(name));
    public MedicineRow? Medicine(string name) => medicinesBy.GetValueOrDefault(MedicineNames.Key(name));
    public string FoodKey(int id) => MedicineNames.Key(foods[id].Name);
    public string MedicineKey(int id) => MedicineNames.Key(medicines[id].Name);

    /// <summary>"Egg, whole, Milk" as the foods it names, each the longest there is; null when some of it is none.</summary>
    public IReadOnlyList<SolidFood>? Foods(string listed)
    {
        var parts = listed.Split(',');
        List<SolidFood> found = [];
        for (var at = 0; at < parts.Length;)
        {
            var end = parts.Length;
            while (end > at && Food(string.Join(',', parts[at..end])) is null) end--;
            if (end == at) return null;
            found.Add(Food(string.Join(',', parts[at..end]))!);
            at = end;
        }

        return [.. found.Distinct()];
    }
}

/// <summary>
/// The records in a CSV file or a workbook, made here or by the application before this. A row that can't be right is a problem with its number and why, and doesn't stop the rest.
/// </summary>
internal sealed class TableFile(Names names, TimeZoneInfo home, DateTime now)
{
    public const int Most = 5 * 1024 * 1024, MostRows = 50_000;

    /// <summary>What was found, all of one kind, and how to tell whether each is there already: tables say times to the minute or the second, so that's how they're compared.</summary>
    public List<FeedingEntry> Visits { get; } = [];
    public List<FeedingEntry> Feeds { get; } = [];
    public List<FeedingEntry> Nappies { get; } = [];
    public List<BaseMeasurement> Measurements { get; } = [];
    public List<SleepSession> Sleeps { get; } = [];
    public List<BabyEvent> Events { get; } = [];
    public List<MedicationDose> Doses { get; } = [];
    public List<SolidFoodLog> Solids { get; } = [];
    public List<FoodReaction> Reactions { get; } = [];
    public List<ImportProblem> Problems { get; } = [];
    public List<string> LeftOut { get; } = [];
    public List<string> Warnings { get; } = [];

    /// <summary>Whose the rows say they are.</summary>
    public HashSet<string> Children { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool EveryRowSays { get; private set; } = true;

    /// <summary>An instant as this file could have said it.</summary>
    public Func<DateTime, DateTime> Told { get; private set; } = t => t;

    private sealed class NotRight(string why) : Exception(why);

    private enum Shape { None, Feeds, Nappies, Sleeps, Solids, Reactions, Doses, Measurements, Events, OldCsv, OldFeeds, OldTemperatures, OldWeights, OldLengths, OldGrowth }

    // Growth has both a weight and a length, so it's asked for first.
    private static readonly IReadOnlyList<(Shape Shape, string[] Needs)> Shapes =
    [
        (Shape.Feeds, ["When", "Breast", "Expressed", "Formula"]), (Shape.Nappies, ["When", "Wet", "Dirty"]), (Shape.Sleeps, ["Fell asleep", "Woke"]), (Shape.Solids, ["Day", "Logged", "Food"]),
        (Shape.Reactions, ["When", "What was seen", "How bad", "Foods"]), (Shape.Doses, ["When", "Medicine"]), (Shape.Measurements, ["When", "Weight kg", "Length cm", "Head cm", "Temperature °C"]), (Shape.Events, ["When", "Kind", "What"]),
        (Shape.OldCsv, ["DateTimeUtc", "IsBF", "IsEBM", "IsIF"]), (Shape.OldFeeds, [Utc, "Breastfed (BF)", "Expressed Milk (EBM)", "Formula (IF)"]), (Shape.OldTemperatures, [Utc, "Temperature (°C)"]),
        (Shape.OldGrowth, [Utc, "Weight (kg)", "Height/Length (cm)"]), (Shape.OldWeights, [Utc, "Weight (kg)"]), (Shape.OldLengths, [Utc, "Height/Length (cm)"]),
    ];

    private const string Utc = "Date & Time (UTC)";
    private readonly Dictionary<(DateOnly, DateTime, string, MealType?), MealLog> meals = [];

    /// <summary>False when it has no table of records in it.</summary>
    public bool Read(IReadOnlyList<Grid> sheets)
    {
        var (ours, old) = (false, false);
        foreach (var sheet in sheets)
        {
            var headings = sheet.Rows.Count > 0 ? sheet.Rows[0].Cells.Select(Heading).ToList() : [];
            var shape = Shapes.FirstOrDefault(s => s.Needs.All(n => headings.Contains(Heading(n)))).Shape;
            if (shape == Shape.None)
            {
                if (sheet.Rows.Count > 0 && sheet.Name is not (Excel.About or "Export Info")) LeftOut.Add($"the sheet “{sheet.Name}”");
                continue;
            }

            var (its, whose) = (shape < Shape.OldCsv, headings.IndexOf(Heading(Tables.Child)));
            (ours, old) = (ours || its, old || !its);
            // To the second in its workbook, and whole in its CSV file.
            if (shape > Shape.OldCsv) Told = t => new(t.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond);
            if (shape is Shape.OldCsv or Shape.OldFeeds) Warnings.Add("The old app's tables don't say when vitamin D was given. Its JSON file does.");
            var name = sheet.Name.Length > 0 ? sheet.Name : shape >= Shape.OldCsv ? "Feeds and nappies" : shape.ToString();
            foreach (var (number, cells) in sheet.Rows.Skip(1))
            {
                if (cells.All(string.IsNullOrWhiteSpace)) continue;
                if (whose >= 0 && whose < cells.Length && cells[whose]?.Trim() is { Length: > 0 } child) Children.Add(child);
                else EveryRowSays = false;
                try
                {
                    Add(shape, new(headings, cells, its, its ? home : TimeZoneInfo.Utc, now));
                }
                catch (NotRight e)
                {
                    Problems.Add(new() { Table = name, Row = number, Reason = e.Message });
                }
            }

            if (shape > Shape.OldFeeds && !Warnings.Contains(Undeleted) && sheet.Rows.Count > 1) Warnings.Add(Undeleted);
        }

        // By the clock at home, so that of an hour that came twice either is the same.
        if (ours) Told = t => new(LocalTimes.ToLocal(t, home).Ticks / TimeSpan.TicksPerMinute * TimeSpan.TicksPerMinute);
        return ours || old;
    }

    private const string NoSite = "This file doesn't say how a temperature was taken. Those come in as not said.";
    private const string Undeleted = "The old app's Excel file doesn't say which measurements were deleted there. Any that were come in too.";

    private static string Heading(string words) => words.Trim().ToLowerInvariant();

    private void Add(Shape shape, Line line)
    {
        switch (shape)
        {
            case Shape.Feeds:
                var feed = new FeedingEntry
                {
                    DateTime = line.Time("When"), IsBF = line.Yes("Breast"), IsEBM = line.Yes("Expressed"), IsIF = line.Yes("Formula"), VitaminDAdministered = line.Yes("Vitamin D"), BFDurationMinutes = line.Whole("Minutes", 0, 1440),
                    SuckingCode = line.Words("Attachment", 50), ClinicalComments = line.Words("Notes", 4000), CreatedAt = now,
                };
                if (line.Words("Other milk", 1000) is { } milk) (feed.OtherMilkFoodId, feed.OtherMilkMl) = (names.Food(milk)?.Id ?? throw new NotRight($"there's no food called {milk} here. Add it first"), line.Whole("Other milk mL", 1, 1000));
                if (!FeedGrpcService.IsFeed(feed)) throw new NotRight("it doesn't say breast, expressed milk, formula or another milk");
                (feed.AmountEBM, feed.AmountFormula) = (Amount("Expressed mL", feed.IsEBM), Amount("Formula mL", feed.IsIF));
                Feeds.Add(feed);
                break;
            case Shape.Nappies:
                var nappy = new FeedingEntry
                {
                    DateTime = line.Time("When"), WetNappies = line.Size("Wet"), DirtyNappies = line.Size("Dirty"), Bowels = line.Choice<BowelsType>("Bowels"),
                    NappiesColour = line.Words("Colour", 100), ClinicalComments = line.Words("Notes", 4000), CreatedAt = now,
                };
                if (!NappyGrpcService.IsNappy(nappy)) throw new NotRight("it's neither wet nor dirty");
                Nappies.Add(nappy);
                break;
            case Shape.OldCsv:
                if (line.Yes("IsDeleted")) return;
                Visits.Add(Visit("DateTimeUtc", "IsBF", "IsEBM", "IsIF", "AmountEBM", "AmountFormula", "BFDurationMinutes", "SuckingCode", "WetNappies", "DirtyNappies", "NappiesColour", "ClinicalComments"));
                break;
            case Shape.OldFeeds:
                if (line.Yes("Is Deleted")) return;
                Visits.Add(Visit(Utc, "Breastfed (BF)", "Expressed Milk (EBM)", "Formula (IF)", "EBM Amount (ml)", "Formula Amount (ml)", "", "Sucking Code", "Wet Nappies", "Dirty Nappies", "Nappies Colour", "Clinical Comments"));
                break;
            case Shape.Sleeps:
                var (start, end) = (line.Time("Fell asleep"), line.Has("Woke") ? line.Time("Woke") : throw new NotRight("it hasn't ended"));
                if (end <= start) throw new NotRight("it ends before it starts");
                Sleeps.Add(new() { StartTime = start, EndTime = end, DurationMinutes = (int)(end - start).TotalMinutes, CreatedAt = now });
                break;
            case Shape.Events:
                Events.Add(new()
                {
                    OccurredAt = line.Time("When"), Category = line.Choice<EventCategory>("Kind") ?? throw new NotRight("it has no kind"), Title = line.Words("What", 160) ?? throw new NotRight("it doesn't say what happened"),
                    Notes = line.Words("Notes", 2000), CreatedAt = now,
                });
                break;
            case Shape.Doses:
                var medicine = line.Words("Medicine", 1000) ?? throw new NotRight("it names no medicine");
                Doses.Add(new() { AdministeredAt = line.Time("When"), MedicineId = (names.Medicine(medicine) ?? throw new NotRight($"there's no medicine called {medicine} here. Add it first")).Id, Notes = line.Words("Notes", 500), CreatedAt = now });
                break;
            case Shape.Solids:
                Solid(line);
                break;
            case Shape.Reactions:
                var (seen, foods) = (line.Time("When"), line.Words("Foods", 20_000));
                Reactions.Add(new()
                {
                    ObservedAt = seen, ReactionDate = LocalTimes.DayOf(seen, home), Description = line.Words("What was seen", 1000) ?? throw new NotRight("it doesn't say what was seen"),
                    Severity = string.Equals(line["How bad"], "Severe", StringComparison.OrdinalIgnoreCase) ? Severity.Reaction : line.Choice<Severity>("How bad") ?? throw new NotRight("it doesn't say how bad it was"),
                    // Never without them: they're what mustn't be suggested again.
                    SuspectedFoods = foods is null ? [] : [.. names.Foods(foods) ?? throw new NotRight($"not all of its foods are here: {foods}. Add them first")],
                    SuspectedCause = line.Words("Suspected", 1000), Notes = line.Words("Notes", 1000), CreatedAt = now,
                });
                break;
            case Shape.Measurements:
                Measure(line);
                break;
            case Shape.OldTemperatures:
                var taken = line.Choice<TemperatureMethod>("Method");
                TemperatureMeasurement hot = new()
                {
                    TemperatureCelsius = Need("Temperature (°C)"), Method = taken ?? default, BodyLocation = line.Words("Body Location", 200), RoomTemperature = line.Figure("Room Temperature (°C)") is { } room and >= -50 and <= 60 ? room : null,
                    Clothing = line.Words("Clothing", 500),
                };
                Keep(taken is null ? Unsaid(hot) : hot, Utc);
                if (taken is null && !Warnings.Contains(NoSite)) Warnings.Add(NoSite);
                break;
            case Shape.OldWeights:
                Keep(new WeightMeasurement
                {
                    WeightGrams = Need("Weight (kg)") * 1000, IsClothed = line.Yes("Is Clothed"), ClothingDescription = line.Words("Clothing Description", 500), ClothingWeightGrams = line.Figure("Clothing Weight (g)"), ScaleType = line.Choice<WeightScaleType>("Scale Type") ?? default,
                }, Utc);
                break;
            case Shape.OldLengths:
                Keep(new HeightMeasurement
                {
                    HeightCentimetres = Need("Height/Length (cm)"), IsMeasuredLyingDown = Lying(), Method = line.Choice<HeightMeasureMethod>("Method") ?? default, WasCooperative = line.Yes("Was Cooperative"), NumberOfMeasurements = line.Whole("Number of Measurements", 0, 100) ?? 1,
                }, Utc);
                break;
            case Shape.OldGrowth:
                // It has the weight and not the clothes', only what's left without them: the two together say what they weighed.
                var (weighed, left) = (Need("Weight (kg)") * 1000, line.Figure("Net Weight (kg)") * 1000);
                Keep(new GrowthMeasurement
                {
                    WeightGrams = weighed, ClothingWeightGrams = line.Yes("Is Clothed") && left < weighed ? weighed - left : null, IsClothed = line.Yes("Is Clothed"), HeightCentimetres = Need("Height/Length (cm)"), HeadCircumferenceCm = line.Figure("Head Circumference (cm)"),
                    IsMeasuredLyingDown = Lying(), ScaleType = line.Choice<WeightScaleType>("Scale Type") ?? default, HeightMethod = line.Choice<HeightMeasureMethod>("Height Method") ?? default,
                }, Utc);
                break;
        }

        // Words, such as "a little", are kept as they are.
        string? Amount(string column, bool given) => !given ? null : line.Words(column, 200) is not { } said ? null : Everything.Can(said) ? said : throw new NotRight($"{said} mL can't be right");
        decimal Need(string column) => line.Figure(column) ?? throw new NotRight($"it has no {column}");
        // The first way there is to choose is the mouth. What nobody said isn't that, nor anything else.
        static TemperatureMeasurement Unsaid(TemperatureMeasurement of)
        {
            of.Method = TemperatureMethod.Axillary;
            of.Say(HowMeasured.NoSite, true);
            return of;
        }

        bool Lying() => line["Measured Lying Down"].StartsWith("Yes", StringComparison.OrdinalIgnoreCase);
        void Keep(BaseMeasurement row, string time)
        {
            (row.DateTime, row.Notes, row.CreatedAt) = (line.Time(time), line.Words("Notes", 4000), now);
            Measurements.Add(Everything.Can(row) ? row : throw new NotRight("a figure in it can't be right"));
        }

        void Measure(Line of)
        {
            var (kg, cm, head, heat) = (of.Figure("Weight kg"), of.Figure("Length cm"), of.Figure("Head cm"), of.Figure("Temperature °C"));
            BaseMeasurement row = (kg, cm, head, heat) switch
            {
                ({ } w, { } l, _, null) => new GrowthMeasurement { WeightGrams = w * 1000, HeightCentimetres = l, HeadCircumferenceCm = head },
                ({ } w, null, null, null) => new WeightMeasurement { WeightGrams = w * 1000 },
                (null, { } l, null, null) => new HeightMeasurement { HeightCentimetres = l },
                (null, null, { } h, null) => new HeadCircumferenceMeasurement { HeadCircumferenceCm = h },
                (null, null, null, { } t) => Unsaid(new() { TemperatureCelsius = t }),
                (null, null, null, null) => throw new NotRight("it has no figure"),
                _ => throw new NotRight("those figures aren't one measurement. Put each on a row of its own"),
            };
            // In the words the forms have. A file from before these were in it has none of them.
            var how = new Measurement();
            how.Scale = (ScaleKind)One("Scales", Web.Words.Scales, kg is not null, "a weight");
            how.LengthMethod = (LengthMethod)One("Length measured with", Web.Words.Methods, cm is not null, "a length");
            how.LengthPosture = (LengthPosture)One("Lying or standing", Web.Words.Postures, cm is not null, "a length");
            if (One("Taken", Web.Words.Sites, heat is not null, "a temperature") is > 0 and var site) how.TemperatureSite = (TemperatureSite)site;
            if (of.Figure("Room °C") is { } room)
            {
                if (heat is null) throw new NotRight("Room °C is only for a temperature");
                how.RoomTemperatureC = room is >= 0 and <= 50 ? (double)room : throw new NotRight("Room °C can't be right");
            }

            // The weight is without them, as it's shown, and kept with them.
            if (of.Figure("Clothes g") is { } worn)
            {
                if (kg is null) throw new NotRight("Clothes g is only for a weight");
                if (worn is < 0 or > 5000) throw new NotRight("Clothes g can't be right");
                if (row is WeightMeasurement clothed) (clothed.WeightGrams, clothed.IsClothed, clothed.ClothingWeightGrams) = (clothed.WeightGrams + worn, true, worn);
                if (row is GrowthMeasurement both) (both.WeightGrams, both.IsClothed, both.ClothingWeightGrams) = (both.WeightGrams + worn, true, worn);
            }

            MeasurementGrpcService.Say(row, how, new());
            if (row is TemperatureMeasurement warm && warm.Says(HowMeasured.NoSite) && !Warnings.Contains(NoSite)) Warnings.Add(NoSite);
            Keep(row, "When");

            int One(string column, IReadOnlyList<(string Value, string Name)> from, bool wanted, string what)
            {
                if (of[column] is not { Length: > 0 } said) return 0;
                if (from.FirstOrDefault(o => string.Equals(o.Name, said, StringComparison.OrdinalIgnoreCase)) is not { Value: { } value }) throw new NotRight($"{column} can't be {(said.Length > 40 ? said[..40] + "…" : said)}");
                return wanted || value == "0" ? int.Parse(value, CultureInfo.InvariantCulture) : throw new NotRight($"{column} is only for {what}");
            }
        }

        FeedingEntry Visit(string time, string bf, string ebm, string formula, string ebmMl, string formulaMl, string minutes, string sucking, string wet, string dirty, string colour, string notes)
        {
            var (breast, expressed, bottle) = (line.Yes(bf), line.Yes(ebm), line.Yes(formula));
            return new()
            {
                DateTime = line.Time(time), IsBF = breast, IsEBM = expressed, IsIF = bottle, AmountEBM = Amount(ebmMl, true), AmountFormula = Amount(formulaMl, true), BFDurationMinutes = line.Whole(minutes, 0, 1440), SuckingCode = line.Words(sucking, 50),
                WetNappies = line.Size(wet), DirtyNappies = line.Size(dirty), NappiesColour = line.Words(colour, 100), Bowels = line.Choice<BowelsType>("Bowels"), ClinicalComments = line.Words(notes, 4000), CreatedAt = now,
            };
        }
    }

    private void Solid(Line line)
    {
        var (day, at, called) = (line.Day("Day"), line.Time("Logged"), line.Words("Food", 1000) ?? throw new NotRight("it names no food"));
        var food = names.Food(called) ?? throw new NotRight($"there's no food called {called} here. Add it first");
        var log = new SolidFoodLog { LogDate = day, LoggedAt = at, FoodId = food.Id, MealType = line.Choice<MealType>("Meal of the day"), Notes = line.Words("Notes", 500), CreatedAt = now };
        if (line.Words("Meal", 1000) is { } whole)
        {
            var meal = names.Meal(whole) ?? throw new NotRight($"there's no meal called {whole} here. Add it first");
            var key = (day, at, MedicineNames.Key(whole), log.MealType);
            if (!meals.TryGetValue(key, out var eaten)) meals[key] = eaten = new() { MealId = meal.Id, LogDate = day, LoggedAt = at, MealType = log.MealType, CreatedAt = now };
            log.MealLog = eaten;
        }

        Solids.Add(log);
    }

    /// <summary>A row, by its headings. <paramref name="ours"/>: an apostrophe that keeps words from being a sum was put there on the way out.</summary>
    private sealed class Line(List<string> headings, string[] cells, bool ours, TimeZoneInfo zone, DateTime now)
    {
        private static readonly string[] Times = ["yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss", "d/M/yyyy H:mm", "d/M/yyyy H:mm:ss"], Days = ["yyyy-MM-dd", "d/M/yyyy", "yyyy-MM-dd HH:mm:ss"];

        public string this[string column] => column.Length > 0 && headings.IndexOf(Heading(column)) is >= 0 and var at && at < cells.Length ? cells[at].Trim() : "";
        public bool Has(string column) => this[column].Length > 0;

        public string? Words(string column, int most)
        {
            var words = this[column];
            if (ours && words.Length > 1 && words[0] == '\'' && words[1] is '=' or '+' or '-' or '@' or '\t' or '\r') words = words[1..];
            return words.Length > most ? throw new NotRight($"{column} is over {most} characters") : words.Length == 0 ? null : words;
        }

        public DateTime Time(string column)
        {
            var said = this[column];
            DateTime utc;
            // Today's app writes the whole instant.
            if (said.Contains('T') && DateTime.TryParse(said, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var whole)) utc = new(whole.Ticks / 10 * 10, DateTimeKind.Utc);
            else if (!Numbered(said, out var local) && !DateTime.TryParseExact(said, Times, CultureInfo.InvariantCulture, DateTimeStyles.None, out local)) throw new NotRight(said.Length == 0 ? $"it has no {column}" : $"{column} can't be read as a date and time");
            else if (!LocalTimes.TryToUtc(local, zone, null, out utc)) throw new NotRight($"the clocks went forward past {said}");
            return utc.Year < 2000 || utc > now.AddMinutes(5) ? throw new NotRight($"{column} can't be right") : utc;
        }

        public DateOnly Day(string column)
        {
            var said = this[column];
            var day = Numbered(said, out var at) ? DateOnly.FromDateTime(at) : DateOnly.TryParseExact(said, Days, CultureInfo.InvariantCulture, DateTimeStyles.None, out var read) ? read : throw new NotRight($"{column} can't be read as a date");
            return day.Year >= 2000 && day <= LocalTimes.DayOf(now, zone) ? day : throw new NotRight($"{column} can't be right");
        }

        /// <summary>As Excel keeps a time: the days since 1900, to a fraction. Only those of this century, so that no other number is taken for one.</summary>
        private static bool Numbered(string said, out DateTime at)
        {
            var one = double.TryParse(said, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var days) && days is >= 36_526 and < 73_051;
            at = one ? DateTime.FromOADate(days).AddMilliseconds(500) : default;
            at = new(at.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond);
            return one;
        }

        public bool Yes(string column) => this[column].ToLowerInvariant() switch
        {
            "yes" or "true" or "1" => true, "" or "no" or "false" or "0" => false, _ => throw new NotRight($"{column} is neither Yes nor No"),
        };

        public decimal? Figure(string column) => this[column] is not { Length: > 0 } said ? null : decimal.TryParse(said, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var n) && Math.Abs(n) < 1_000_000 ? n : throw new NotRight($"{column} isn't a number");
        public int? Whole(string column, int least, int most) => Figure(column) is not { } n ? null : n == decimal.Truncate(n) && n >= least && n <= most ? (int)n : throw new NotRight($"{column} can't be right");

        /// <summary>A size, or "Yes" for one nobody said the size of.</summary>
        public NappiesType? Size(string column) => string.Equals(this[column], "Yes", StringComparison.OrdinalIgnoreCase) ? NappySizes.NotSaid : Choice<NappiesType>(column);

        /// <summary>By name only: a number would be taken for one of them.</summary>
        public T? Choice<T>(string column) where T : struct, Enum => this[column] is not { Length: > 0 } said ? null : Enum.GetNames<T>().FirstOrDefault(n => string.Equals(n, said, StringComparison.OrdinalIgnoreCase)) is { } name ? Enum.Parse<T>(name) : throw new NotRight($"{column} can't be {(said.Length > 40 ? said[..40] + "…" : said)}");
    }

    /// <summary>A CSV file's rows; quotes may hold commas and new lines. Null when a quote is never closed or there are too many.</summary>
    public static Grid? Csv(byte[] file)
    {
        string text;
        try
        {
            text = new UTF8Encoding(false, true).GetString(file).TrimStart('\uFEFF');
        }
        catch (DecoderFallbackException)
        {
            // As Excel saves one unless it's asked for UTF-8.
            text = Encoding.Latin1.GetString(file);
        }

        var (rows, row, cell, quoted) = (new List<(int, string[])>(), new List<string>(), new StringBuilder(), false);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c != '"') cell.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"') cell.Append(text[++i]);
                else quoted = false;
            }
            else if (c == '"' && cell.Length == 0) quoted = true;
            else if (c == ',') Next();
            else if (c == '\n') End();
            else if (c != '\r' || i + 1 < text.Length && text[i + 1] != '\n') cell.Append(c);
            if (rows.Count > MostRows + 1) return null;
        }

        if (quoted) return null;
        if (cell.Length > 0 || row.Count > 0) End();
        return new("", rows);

        void Next()
        {
            if (row.Count < 64) row.Add(cell.ToString());
            cell.Clear();
        }

        void End()
        {
            Next();
            rows.Add((rows.Count + 1, [.. row]));
            row.Clear();
        }
    }
}
