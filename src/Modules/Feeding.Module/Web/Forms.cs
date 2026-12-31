using System.Globalization;
using Feeding.Contracts.V1;
using Google.Protobuf.WellKnownTypes;

namespace Feeding.Module.Web;

/// <summary>Between records and the boxes of their forms, both ways.</summary>
public sealed class Forms(Household home)
{
    /// <summary>Changes only what the form has boxes for. What isn't shown, because it doesn't go with what's ticked, is left out.</summary>
    public void Fill(Feed feed, Posted p, Dictionary<string, string> errors)
    {
        // The basic form, and the milk line on the food form, have no boxes for these: what one has stays while it's still a breastfeed.
        var (had, attached) = (feed.HasBreastMinutes ? feed.BreastMinutes : (int?)null, feed.Attachment);
        (feed.Time, feed.Breast, feed.Ebm, feed.Formula) = (home.Instant(p, "date", "time", errors, feed.Time), p.Ticked("breast"), p.Ticked("ebm"), p.Ticked("formula"));
        (feed.Attachment, feed.VitaminD, feed.Notes) = (feed.Breast ? p["attachment"].Trim() : "", p.Ticked("vitamin_d"), p["notes"].Trim());
        feed.ClearBreastMinutes();
        feed.ClearEbmMl();
        feed.ClearFormulaMl();
        if (feed.Breast && p.Number("breast_minutes", errors) is { } minutes) feed.BreastMinutes = minutes;
        // "End feed": until now, unless the minutes were said.
        else if (feed.Breast && p.Ticked("ended") && feed.Time is { } began) feed.BreastMinutes = Math.Max(1, home.MinutesSince(began));
        if (feed.Ebm && p.Number("ebm_ml", errors) is { } ebm) feed.EbmMl = ebm;
        if (feed.Formula && p.Number("formula_ml", errors) is { } formula) feed.FormulaMl = formula;
        feed.ClearOtherMilkFoodId();
        feed.ClearOtherMilkMl();
        if (p.Ticked("other") && p.Number("other_milk_food_id", errors) is { } milk) feed.OtherMilkFoodId = milk;
        if (p.Ticked("other") && p.Number("other_milk_ml", errors) is { } poured) feed.OtherMilkMl = poured;
        if (p.Has("basic") && feed.Breast)
        {
            feed.Attachment = attached;
            if (had is { } minutes_) feed.BreastMinutes = minutes_;
        }
    }

    public void Fill(Nappy nappy, Posted p, Dictionary<string, string> errors)
    {
        (nappy.Time, nappy.Notes) = (home.Instant(p, "date", "time", errors, nappy.Time), p["notes"].Trim());
        // The basic form only ticks: what's ticked keeps the size it has. In the full one a box with nothing chosen is one with no size said, and stays.
        (nappy.Wet, nappy.Dirty) = p.Has("basic") ? (Had("had_wet", nappy.Wet), Had("had_dirty", nappy.Dirty)) : (Sized("wet", nappy.Wet), Sized("dirty", nappy.Dirty));
        if (nappy.Dirty == NappySize.Unspecified) (nappy.Bowels, nappy.Colour) = (Bowels.Unspecified, NappyColour.Unspecified);
        else
        {
            if (p.Has("bowels")) nappy.Bowels = (Bowels)p.Choice("bowels");
            if (p.Has("colour")) nappy.Colour = (NappyColour)p.Choice("colour");
        }

        NappySize Had(string box, NappySize was) => !p.Ticked(box) ? NappySize.Unspecified : was == NappySize.Unspecified ? NappySize.NotSaid : was;
        NappySize Sized(string box, NappySize was) => p.Has(box) ? (NappySize)p.Choice(box) : was;
    }

    public void Fill(Sleep sleep, Posted p, Dictionary<string, string> errors)
    {
        var underWay = sleep is { Id: > 0, EndTime: null } && p["end_date"].Length == 0 && p["end_time"].Length == 0;
        sleep.StartTime = home.Instant(p, "start_date", "start_time", errors, sleep.StartTime);
        sleep.EndTime = underWay ? null : home.Instant(p, "end_date", "end_time", errors, sleep.EndTime);
    }

    public void Fill(Dose dose, Posted p, Dictionary<string, string> errors) =>
        (dose.MedicineId, dose.Time, dose.Notes) = (p.Choice("medicine_id"), home.Instant(p, "date", "time", errors, dose.Time), p["notes"].Trim());

    /// <summary>One already recorded has boxes only for what it is of.</summary>
    public void Fill(Measurement m, Posted p, Dictionary<string, string> errors)
    {
        (m.Time, m.Notes) = (home.Instant(p, "date", "time", errors, m.Time), p["notes"].Trim());
        m.ClearWeightKg();
        m.ClearLengthCm();
        m.ClearHeadCm();
        m.ClearTemperatureC();
        if (p.Figure("weight_kg", "kg", errors) is { } weight)
        {
            m.WeightKg = weight;
            if (p.Asked("scale")) m.Scale = (ScaleKind)p.Choice("scale");
            // The box is what the scales say.
            if (m.Id == 0 && p.Choice("clothing_grams") is > 0 and var worn) (m.WeightKg, m.ClothingGrams) = (Math.Round(weight - worn / 1000d, 4), worn);
        }

        if (p.Figure("length_cm", "cm", errors) is { } length)
        {
            m.LengthCm = length;
            if (p.Asked("length_method")) m.LengthMethod = (LengthMethod)p.Choice("length_method");
            if (p.Asked("length_posture")) m.LengthPosture = (LengthPosture)p.Choice("length_posture");
        }

        if (p.Figure("head_cm", "cm", errors) is { } head) m.HeadCm = head;
        if (p.Figure("temperature_c", "°C", errors) is { } heat) (m.TemperatureC, m.TemperatureSite) = (heat, (TemperatureSite)p.Choice("temperature_site"));
        if (!p.Asked("room_temperature_c")) return;
        var room = p.Figure("room_temperature_c", "°C", errors);
        if (room is not null && !m.HasTemperatureC) errors.TryAdd("temperature_c", "Enter the baby's temperature too, or clear the room's.");
        m.NoRoomTemperature = room is null && m.HasRoomTemperatureC;
        if (room is { } warm) m.RoomTemperatureC = warm;
        else m.ClearRoomTemperatureC();
    }

    public void Fill(Event e, Posted p, Dictionary<string, string> errors) =>
        (e.Time, e.Category, e.Title, e.Notes) = (home.Instant(p, "date", "time", errors, e.Time), (EventCategory)p.Choice("category"), p["title"].Trim(), p["notes"].Trim());

    public void Fill(Serving s, Posted p, Dictionary<string, string> errors) =>
        (s.Time, s.MealOfDay, s.Notes) = (home.Instant(p, s.Date, s.Time, errors), (MealOfDay)p.Choice("meal_of_day"), p["notes"].Trim());

    public void Fill(Reaction r, Posted p, Dictionary<string, string> errors)
    {
        (r.Time, r.Severity, r.Description, r.Notes) = (home.Instant(p, "date", "time", errors, r.Time), (ReactionSeverity)p.Choice("severity"), p["description"].Trim(), p["notes"].Trim());
        Set(r.FoodIds, p.Ids("food_ids"));
    }

    public static void Fill(Food f, Posted p, Dictionary<string, string> errors)
    {
        (f.Name, f.Tier, f.Allergen) = (p["name"].Trim(), (FoodTier)p.Choice("tier"), p.Ticked("allergen"));
        f.ClearEveryDays();
        if (p.Number("every_days", errors) is { } days) f.EveryDays = days;
        Set(f.KindIds, p.Ids("kind_ids"));
        Set(f.MadeFrom, p.Ids("food_ids"));
        Set(f.EvenIfReacted, p.Ids(Sure));
        Set(f.AlsoIfReacted, Partials.AlsoFor.Yes(p));
    }

    public static void Fill(Meal m, Posted p, Dictionary<string, string> errors)
    {
        (m.Name, m.Notes) = (p["name"].Trim(), p["notes"].Trim());
        var ids = p.Ids("food_ids");
        foreach (var gone in m.Foods.Where(f => !ids.Contains(f.FoodId)).ToList()) m.Foods.Remove(gone);
        foreach (var id in ids.Where(id => m.Foods.All(f => f.FoodId != id))) m.Foods.Add(new MealFood { FoodId = id });
        foreach (var food in m.Foods.Where(f => p.Has(Amount(f.FoodId)))) food.Amount = p[Amount(food.FoodId)].Trim();
        Set(m.EvenIfReacted, p.Ids(Sure));
        Set(m.AlsoIfReacted, Partials.AlsoFor.Yes(p));
    }

    /// <summary>The box that says yes to foods that have been reacted to: those the question named (AskReacted).</summary>
    public const string Sure = "even_if_reacted_ids";

    /// <summary>The box for how much of a food is in a meal.</summary>
    public static string Amount(int food) => $"amount_{Text(food)}";

    /// <summary>Those that stay keep their places, so that the same ones are never a change.</summary>
    private static void Set<T>(Google.Protobuf.Collections.RepeatedField<T> has, IReadOnlyList<T> wants)
    {
        foreach (var gone in has.Except(wants).ToList()) has.Remove(gone);
        has.AddRange(wants.Except(has).ToList());
    }

    public static void Fill(Medicine m, Posted p, Dictionary<string, string> errors)
    {
        (m.Name, m.Notes, m.Active, m.IntervalHours) = (p["name"].Trim(), p["notes"].Trim(), p.Ticked("active"), p.Number("interval_hours", errors) ?? 0);
        m.ClearMaxDoses();
        m.ClearPeriodHours();
        if (p.Number("max_doses", errors) is { } most) m.MaxDoses = most;
        if (p.Number("period_hours", errors) is { } hours) m.PeriodHours = hours;
        // Only asked for when there are several children. Left alone otherwise, and by a form from before it was.
        if (!p.Ticked("asks_own")) return;
        m.ForBaby ??= new();
        m.ForBaby.ClearIntervalHours();
        m.ForBaby.ClearMaxDoses();
        m.ForBaby.ClearPeriodHours();
        m.ForBaby.Notes = p["own_notes"].Trim();
        if (p.Number("own_interval_hours", errors) is { } ownHours) m.ForBaby.IntervalHours = ownHours;
        if (p.Number("own_max_doses", errors) is { } ownMost) m.ForBaby.MaxDoses = ownMost;
        if (p.Number("own_period_hours", errors) is { } ownPeriod) m.ForBaby.PeriodHours = ownPeriod;
    }

    public static FormulaSettings Settings(Posted p, Dictionary<string, string> errors)
    {
        var settings = Rest(p, errors);
        if (p.Asked("adjust_expressed", "asks_expressed")) settings.AdjustExpressed = p.Ticked("adjust_expressed");
        if (p["schedule"] == "hours") settings.HoursBetweenFeeds = p.Figure("hours_between_feeds", "hours", errors) ?? 0;
        else settings.FeedsPerDay = p.Figure("feeds_per_day", "feeds", errors) ?? 0;
        return settings;
    }

    private static FormulaSettings Rest(Posted p, Dictionary<string, string> errors) => new()
    {
        AdjustmentPercent = p.Number("adjustment_percent", errors) ?? 0, RoundToMl = p.Choice("round_to_ml"), Suggest = p.Ticked("suggest"),
    };

    public static Posted Of(FormulaSettings s) => new(new Dictionary<string, string>
    {
        ["schedule"] = s.HasHoursBetweenFeeds ? "hours" : "feeds", ["feeds_per_day"] = Words.Figure(Math.Round(s.FeedsPerDay, 1)),
        ["hours_between_feeds"] = Words.Figure(s.HasHoursBetweenFeeds ? s.HoursBetweenFeeds : Math.Round(48 / s.FeedsPerDay) / 2), ["asks_expressed"] = "true", ["adjust_expressed"] = s.AdjustExpressed ? "true" : "", ["adjustment_percent"] = Text(s.AdjustmentPercent), ["round_to_ml"] = Text(s.RoundToMl), ["suggest"] = Tick(s.Suggest),
    });

    public Posted Of(Medicine m) => Read(m.UpdateTime, null, new()
    {
        ["name"] = m.Name, ["notes"] = m.Notes, ["active"] = Tick(m.Active), ["interval_hours"] = Text(m.IntervalHours), ["max_doses"] = m.HasMaxDoses ? Text(m.MaxDoses) : "", ["period_hours"] = m.HasPeriodHours ? Text(m.PeriodHours) : "",
        ["own_interval_hours"] = m.ForBaby.HasIntervalHours ? Text(m.ForBaby.IntervalHours) : "", ["own_max_doses"] = m.ForBaby.HasMaxDoses ? Text(m.ForBaby.MaxDoses) : "", ["own_period_hours"] = m.ForBaby.HasPeriodHours ? Text(m.ForBaby.PeriodHours) : "", ["own_notes"] = m.ForBaby.Notes,
    });

    public Posted Of(Measurement m) => Read(m.UpdateTime, m.Time, new()
    {
        ["weight_kg"] = m.HasWeightKg ? Words.Figure(m.WeightKg) : "", ["length_cm"] = m.HasLengthCm ? Words.Figure(m.LengthCm) : "", ["head_cm"] = m.HasHeadCm ? Words.Figure(m.HeadCm) : "",
        ["temperature_c"] = m.HasTemperatureC ? Words.Figure(m.TemperatureC) : "", ["temperature_site"] = Text((int)m.TemperatureSite), ["room_temperature_c"] = m.HasRoomTemperatureC ? Words.Figure(m.RoomTemperatureC) : "",
        ["scale"] = Text((int)m.Scale), ["length_method"] = Text((int)m.LengthMethod), ["length_posture"] = Text((int)m.LengthPosture), ["notes"] = m.Notes, ["clothing"] = m.HasClothingGrams ? Words.Figure(m.ClothingGrams) : "",
        ["of"] = m.HasTemperatureC ? "temperature_c" : m is { HasWeightKg: true, HasLengthCm: true } ? "weight_kg length_cm head_cm" : m.HasWeightKg ? "weight_kg" : m.HasLengthCm ? "length_cm" : "head_cm",
    });

    public Posted Of(Event e) => Read(e.UpdateTime, e.Time, new() { ["category"] = Text((int)e.Category), ["title"] = e.Title, ["notes"] = e.Notes });

    public Posted Of(Serving s) => Read(s.UpdateTime, s.Time, new()
    {
        ["date"] = s.Date, ["meal_of_day"] = Text((int)s.MealOfDay), ["notes"] = s.Notes, ["what"] = s.HasMealId ? $"{s.Name}: {string.Join(", ", s.Foods.Select(f => f.Name))}" : s.Name,
    });

    public Posted Of(Reaction r) => Read(r.UpdateTime, r.Time, new() { ["severity"] = Text((int)r.Severity), ["description"] = r.Description, ["notes"] = r.Notes, ["food_ids"] = Posted.Text(r.FoodIds), ["cause"] = r.SuspectedCause });

    public Posted Of(Food f) => Read(f.UpdateTime, null, new()
    {
        ["name"] = f.Name, ["tier"] = Text((int)f.Tier), ["allergen"] = Tick(f.Allergen), ["every_days"] = f.HasEveryDays ? Text(f.EveryDays) : "", ["kind_ids"] = Posted.Text(f.KindIds), ["food_ids"] = Posted.Text(f.MadeFrom),
    });

    public Posted Of(Meal m)
    {
        var fields = new Dictionary<string, string> { ["name"] = m.Name, ["notes"] = m.Notes, ["food_ids"] = Posted.Text(m.Foods.Select(f => f.FoodId)) };
        foreach (var food in m.Foods) fields[Amount(food.FoodId)] = food.Amount;
        return Read(m.UpdateTime, null, fields);
    }

    /// <summary>A plan has a version of its own, and no time.</summary>
    public static Posted Of(PlannedMeal m) => new Posted(new Dictionary<string, string>
    {
        ["seen"] = m.Version, ["food_ids"] = Posted.Text(m.Items.Where(i => i.HasFoodId).Select(i => i.FoodId)), ["meal_ids"] = Posted.Text(m.Items.Where(i => i.HasMealId).Select(i => i.MealId)),
    }).Opened();

    public Posted Of(Feed f) => Read(f.UpdateTime, f.Time, new()
    {
        ["breast"] = Tick(f.Breast), ["ebm"] = Tick(f.Ebm), ["formula"] = Tick(f.Formula), ["vitamin_d"] = Tick(f.VitaminD), ["attachment"] = f.Attachment, ["notes"] = f.Notes,
        ["breast_minutes"] = f.HasBreastMinutes ? Text(f.BreastMinutes) : "", ["ebm_ml"] = f.HasEbmMl ? Text(f.EbmMl) : "", ["formula_ml"] = f.HasFormulaMl ? Text(f.FormulaMl) : "",
        ["ebm_note"] = f.EbmNote, ["formula_note"] = f.FormulaNote,
        ["other"] = Tick(f.HasOtherMilkFoodId), ["other_milk_food_id"] = f.HasOtherMilkFoodId ? Text(f.OtherMilkFoodId) : "", ["other_milk_ml"] = f.HasOtherMilkMl ? Text(f.OtherMilkMl) : "",
    });

    public Posted Of(Nappy n) => Read(n.UpdateTime, n.Time, new()
    {
        ["wet"] = Text((int)n.Wet), ["dirty"] = Text((int)n.Dirty), ["had_wet"] = Tick(n.Wet != NappySize.Unspecified), ["had_dirty"] = Tick(n.Dirty != NappySize.Unspecified), ["bowels"] = Text((int)n.Bowels), ["colour"] = Text((int)n.Colour), ["colour_note"] = n.ColourNote, ["notes"] = n.Notes,
    });

    public Posted Of(Sleep s) => Read(s.UpdateTime, null, new()
    {
        ["start_date"] = Date(s.StartTime), ["start_time"] = home.Time(s.StartTime), ["end_date"] = s.EndTime is null ? "" : Date(s.EndTime), ["end_time"] = s.EndTime is null ? "" : home.Time(s.EndTime),
    });

    public Posted Of(Dose d) => Read(d.UpdateTime, d.Time, new() { ["medicine_id"] = Text(d.MedicineId), ["was_medicine_id"] = Text(d.MedicineId), ["was_medicine"] = d.MedicineName, ["notes"] = d.Notes });

    public static void Fill(Baby b, Posted p, Dictionary<string, string> errors)
    {
        (b.Name, b.BirthDate, b.Sex, b.Notes) = (p["name"].Trim(), p["birth_date"].Trim(), (BabySex)p.Choice("sex"), p["notes"].Trim());
        b.ClearColour();
        if (p.Has("colour")) b.Colour = p["colour"];
        b.ClearUsualMilkFoodId();
        if (p.Has("usual_milk_food_id")) b.UsualMilkFoodId = p.Choice("usual_milk_food_id");
        var born = b.HasBirthWeightKg ? b.BirthWeightKg : (double?)null;
        b.ClearBirthLengthCm();
        // In grams, as it's told.
        if (p.Asked("birth_weight_g"))
        {
            b.ClearBirthWeightKg();
            var weight = p.Figure("birth_weight_g", "g", errors) / 1000;
            if (weight is < 0.3 or > 8 && weight != born) errors.TryAdd("birth_weight_g", "Use 300 to 8000 g.");
            if (weight is { } kg) b.BirthWeightKg = Math.Round(kg, 4);
        }

        if (p.Figure("birth_length_cm", "cm", errors) is { } length) b.BirthLengthCm = length;
    }

    /// <summary>A page from before the weight at birth was asked for in grams has a box of its own, in kilograms.</summary>
    public static Posted InGrams(Posted p) => p.Renamed("birth_weight_kg", "birth_weight_g", text => new Posted(new Dictionary<string, string> { ["kg"] = text }).Figure("kg", "kg", []) is { } kg ? Words.Figure(Math.Round(kg * 1000, 1)) : text);

    public static Posted Of(Baby b) => new Posted(new Dictionary<string, string>
    {
        ["seen"] = b.UpdateTime is { } seen ? Seen(seen) : "", ["name"] = b.Name, ["birth_date"] = b.BirthDate, ["sex"] = Text((int)b.Sex), ["notes"] = b.Notes,
        ["colour"] = b.Colour,
        ["usual_milk_food_id"] = b.HasUsualMilkFoodId ? Text(b.UsualMilkFoodId) : "",
        ["birth_weight_g"] = b.HasBirthWeightKg ? Words.Figure(b.BirthWeightKg * 1000) : "", ["birth_length_cm"] = b.HasBirthLengthCm ? Words.Figure(b.BirthLengthCm) : "",
    }).Opened();

    private Posted Read(Timestamp seen, Timestamp? time, Dictionary<string, string> fields)
    {
        fields["seen"] = Seen(seen);
        if (time is not null) (fields["date"], fields["time"]) = (fields.GetValueOrDefault("date") ?? Date(time), home.Time(time));
        return new Posted(fields).Opened();
    }

    public static string Seen(Timestamp version) => version.ToDateTime().ToString("O", CultureInfo.InvariantCulture);
    public static Timestamp? Seen(string sent) => DateTime.TryParse(sent, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) && at.Kind == DateTimeKind.Utc ? Timestamp.FromDateTime(at) : null;

    private string Date(Timestamp at) => home.Local(at).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string Text(int n) => n.ToString(CultureInfo.InvariantCulture);
    private static string Tick(bool on) => on ? "true" : "";
}
