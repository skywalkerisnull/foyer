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
        (feed.Time, feed.Breast, feed.Ebm, feed.Formula) = (home.Instant(p, "date", "time", errors, feed.Time), p.Ticked("breast"), p.Ticked("ebm"), p.Ticked("formula"));
        (feed.Attachment, feed.VitaminD, feed.Notes) = (feed.Breast ? p["attachment"].Trim() : "", p.Ticked("vitamin_d"), p["notes"].Trim());
        feed.ClearBreastMinutes();
        feed.ClearEbmMl();
        feed.ClearFormulaMl();
        if (feed.Breast && p.Number("breast_minutes", errors) is { } minutes) feed.BreastMinutes = minutes;
        if (feed.Ebm && p.Number("ebm_ml", errors) is { } ebm) feed.EbmMl = ebm;
        if (feed.Formula && p.Number("formula_ml", errors) is { } formula) feed.FormulaMl = formula;
    }

    public void Fill(Nappy nappy, Posted p, Dictionary<string, string> errors)
    {
        (nappy.Time, nappy.Wet, nappy.Dirty, nappy.Notes) = (home.Instant(p, "date", "time", errors, nappy.Time), (NappySize)p.Choice("wet"), (NappySize)p.Choice("dirty"), p["notes"].Trim());
        (nappy.Bowels, nappy.Colour) = nappy.Dirty == NappySize.Unspecified ? default : ((Bowels)p.Choice("bowels"), (NappyColour)p.Choice("colour"));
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
        if (p.Figure("weight_kg", "kg", errors) is { } weight) m.WeightKg = weight;
        if (p.Figure("length_cm", "cm", errors) is { } length) m.LengthCm = length;
        if (p.Figure("head_cm", "cm", errors) is { } head) m.HeadCm = head;
        if (p.Figure("temperature_c", "°C", errors) is { } heat) m.TemperatureC = heat;
    }

    public void Fill(Event e, Posted p, Dictionary<string, string> errors) =>
        (e.Time, e.Category, e.Title, e.Notes) = (home.Instant(p, "date", "time", errors, e.Time), (EventCategory)p.Choice("category"), p["title"].Trim(), p["notes"].Trim());

    public static void Fill(Medicine m, Posted p, Dictionary<string, string> errors)
    {
        (m.Name, m.Notes, m.Active, m.IntervalHours) = (p["name"].Trim(), p["notes"].Trim(), p.Ticked("active"), p.Number("interval_hours", errors) ?? 0);
        m.ClearMaxDoses();
        m.ClearPeriodHours();
        if (p.Number("max_doses", errors) is { } most) m.MaxDoses = most;
        if (p.Number("period_hours", errors) is { } hours) m.PeriodHours = hours;
    }

    public static FormulaSettings Settings(Posted p, Dictionary<string, string> errors) => new()
    {
        FeedsPerDay = p.Figure("feeds_per_day", "feeds", errors) ?? 0, AdjustmentPercent = p.Number("adjustment_percent", errors) ?? 0, RoundToMl = p.Choice("round_to_ml"), Suggest = p.Ticked("suggest"),
    };

    public static Posted Of(FormulaSettings s) => new(new Dictionary<string, string>
    {
        ["feeds_per_day"] = Words.Figure(Math.Round(s.FeedsPerDay, 1)), ["adjustment_percent"] = Text(s.AdjustmentPercent), ["round_to_ml"] = Text(s.RoundToMl), ["suggest"] = Tick(s.Suggest),
    });

    public Posted Of(Medicine m) => Read(m.UpdateTime, null, new()
    {
        ["name"] = m.Name, ["notes"] = m.Notes, ["active"] = Tick(m.Active), ["interval_hours"] = Text(m.IntervalHours), ["max_doses"] = m.HasMaxDoses ? Text(m.MaxDoses) : "", ["period_hours"] = m.HasPeriodHours ? Text(m.PeriodHours) : "",
    });

    public Posted Of(Measurement m) => Read(m.UpdateTime, m.Time, new()
    {
        ["weight_kg"] = m.HasWeightKg ? Words.Figure(m.WeightKg) : "", ["length_cm"] = m.HasLengthCm ? Words.Figure(m.LengthCm) : "", ["head_cm"] = m.HasHeadCm ? Words.Figure(m.HeadCm) : "",
        ["temperature_c"] = m.HasTemperatureC ? Words.Figure(m.TemperatureC) : "", ["notes"] = m.Notes, ["clothing"] = m.HasClothingGrams ? Words.Figure(m.ClothingGrams) : "",
        ["of"] = m.HasTemperatureC ? "temperature_c" : m is { HasWeightKg: true, HasLengthCm: true } ? "weight_kg length_cm head_cm" : m.HasWeightKg ? "weight_kg" : m.HasLengthCm ? "length_cm" : "head_cm",
    });

    public Posted Of(Event e) => Read(e.UpdateTime, e.Time, new() { ["category"] = Text((int)e.Category), ["title"] = e.Title, ["notes"] = e.Notes });

    public Posted Of(Feed f) => Read(f.UpdateTime, f.Time, new()
    {
        ["breast"] = Tick(f.Breast), ["ebm"] = Tick(f.Ebm), ["formula"] = Tick(f.Formula), ["vitamin_d"] = Tick(f.VitaminD), ["attachment"] = f.Attachment, ["notes"] = f.Notes,
        ["breast_minutes"] = f.HasBreastMinutes ? Text(f.BreastMinutes) : "", ["ebm_ml"] = f.HasEbmMl ? Text(f.EbmMl) : "", ["formula_ml"] = f.HasFormulaMl ? Text(f.FormulaMl) : "",
        ["ebm_note"] = f.EbmNote, ["formula_note"] = f.FormulaNote,
    });

    public Posted Of(Nappy n) => Read(n.UpdateTime, n.Time, new()
    {
        ["wet"] = Text((int)n.Wet), ["dirty"] = Text((int)n.Dirty), ["bowels"] = Text((int)n.Bowels), ["colour"] = Text((int)n.Colour), ["colour_note"] = n.ColourNote, ["notes"] = n.Notes,
    });

    public Posted Of(Sleep s) => Read(s.UpdateTime, null, new()
    {
        ["start_date"] = Date(s.StartTime), ["start_time"] = home.Time(s.StartTime), ["end_date"] = s.EndTime is null ? "" : Date(s.EndTime), ["end_time"] = s.EndTime is null ? "" : home.Time(s.EndTime),
    });

    public Posted Of(Dose d) => Read(d.UpdateTime, d.Time, new() { ["medicine_id"] = Text(d.MedicineId), ["was_medicine_id"] = Text(d.MedicineId), ["was_medicine"] = d.MedicineName, ["notes"] = d.Notes });

    private Posted Read(Timestamp seen, Timestamp? time, Dictionary<string, string> fields)
    {
        fields["seen"] = Seen(seen);
        if (time is not null) (fields["date"], fields["time"]) = (Date(time), home.Time(time));
        return new Posted(fields).Opened();
    }

    public static string Seen(Timestamp version) => version.ToDateTime().ToString("O", CultureInfo.InvariantCulture);
    public static Timestamp? Seen(string sent) => DateTime.TryParse(sent, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) && at.Kind == DateTimeKind.Utc ? Timestamp.FromDateTime(at) : null;

    private string Date(Timestamp at) => home.Local(at).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string Text(int n) => n.ToString(CultureInfo.InvariantCulture);
    private static string Tick(bool on) => on ? "true" : "";
}
