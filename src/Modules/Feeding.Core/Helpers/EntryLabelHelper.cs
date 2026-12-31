using System.Globalization;
using Feeding.Components.Shared.V4.Timeline;
using Feeding.Models;
using Feeding.Models.Events;
using Feeding.Models.Measurements;
using Feeding.Models.Medications;
using Feeding.Models.Solids;
using Feeding.Services;

namespace Feeding.Helpers;

/// <summary>
/// Ports the JS <c>entryLabel</c>, <c>entrySub</c>, and <c>entryTag</c> helpers
/// from <c>docs/claude-design-v4/feeding/project/helpers.jsx</c> to C#.
/// Produces the strings displayed in the v4 dashboard <c>TimelineRow</c> and
/// elsewhere where a polymorphic <see cref="TimelineEntry"/> needs a label.
/// </summary>
public static class EntryLabelHelper
{
    /// <summary>
    /// Short title rendered in the row body. Mirrors <c>H.entryLabel</c>.
    /// </summary>
    public static string Label(TimelineEntry entry) => entry.Type switch
    {
        TimelineEntryType.Feed when entry.Payload is FeedingEntry fe        => FeedLabel(fe),
        TimelineEntryType.Nappy when entry.Payload is FeedingEntry fe       => NappyLabel(fe),
        TimelineEntryType.Sleep when entry.Payload is SleepSession s        => SleepLabel(s),
        // Solids cluster — head + siblings may be a mix of MealLog and
        // SolidFoodLog. SolidsClusterLabel handles both kinds.
        TimelineEntryType.Solids                                            => SolidsClusterLabel(entry),
        TimelineEntryType.Meal when entry.Payload is MealLog ml             => ml.Meal?.Name ?? "Meal",
        TimelineEntryType.Med when entry.Payload is MedicationDose md       => md.Medicine?.Name ?? "Medication",
        TimelineEntryType.Measurement when entry.Payload is BaseMeasurement bm => MeasurementLabel(bm),
        TimelineEntryType.Reaction when entry.Payload is FoodReaction fr    => string.IsNullOrWhiteSpace(fr.Description) ? "Reaction" : $"Reaction · {fr.Description}",
        TimelineEntryType.Event when entry.Payload is BabyEvent ev          => string.IsNullOrWhiteSpace(ev.Title) ? ev.Category.ToString() : ev.Title,
        _ => entry.Type.ToString()
    };

    /// <summary>
    /// Secondary sub-line. May be empty.
    /// </summary>
    public static string Sub(TimelineEntry entry, ITimezoneSessionService? tz = null) => entry.Type switch
    {
        TimelineEntryType.Feed when entry.Payload is FeedingEntry fe   => FeedSub(fe),
        TimelineEntryType.Sleep when entry.Payload is SleepSession s   => SleepSub(s, tz),
        TimelineEntryType.Solids when entry.Payload is SolidFoodLog sl => SolidsSub(sl),
        TimelineEntryType.Meal when entry.Payload is MealLog ml        => MealSub(ml),
        TimelineEntryType.Event when entry.Payload is BabyEvent ev     => EventSub(ev),
        _ => string.Empty
    };

    /// <summary>
    /// Optional pill text + css class for the right-hand tag.
    /// Returns null when the row has no tag.
    /// </summary>
    public static (string Text, string Cls)? Tag(TimelineEntry entry)
    {
        switch (entry.Type)
        {
            case TimelineEntryType.Feed when entry.Payload is FeedingEntry fe:
            {
                var kinds = FeedKinds(fe);
                if (kinds.Count > 1) return (string.Join("+", kinds.Select(FeedKindShort)), "feed");
                var k = kinds.FirstOrDefault();
                if (k == "BF") return (fe.BFDurationMinutes is { } took ? $"BF {took}m" : "BF", "feed");
                if (k == "EBM") return (ParseMl(fe.AmountEBM) is > 0 and var had ? $"EBM {had}" : "EBM", "feed");
                if (k == "F") return (ParseMl(fe.AmountFormula) is > 0 and var given ? $"F {given}" : "F", "feed");
                if (k == "M") return (fe.OtherMilkMl is { } cup ? $"Milk {cup}" : "Milk", "feed");
                return null;
            }
            case TimelineEntryType.Nappy when entry.Payload is FeedingEntry fe:
                if (fe.DirtyNappies.HasValue) return ("Dirty", "nappy");
                if (fe.WetNappies.HasValue) return ($"Wet{Size(fe.WetNappies)}", "nappy");
                return null;
            case TimelineEntryType.Event when entry.Payload is BabyEvent ev:
                return (ev.Category.ToString(), "event");
        }
        return null;
    }

    /// <summary>
    /// Short label used by <c>NowCard</c>'s "since last feed" sub-text.
    /// Mirrors <c>entryLabelShort</c> in dashboard.jsx.
    /// </summary>
    public static string FeedLabelShort(FeedingEntry fe)
    {
        var kinds = FeedKinds(fe);
        if (kinds.Count > 1) return string.Join("+", kinds.Select(FeedKindShort));
        var k = kinds.FirstOrDefault();
        return k switch
        {
            "BF"  => $"BF {fe.BFDurationMinutes ?? 0}m",
            "EBM" => $"EBM {ParseMl(fe.AmountEBM)}mL",
            "F"   => $"Formula {ParseMl(fe.AmountFormula)}mL",
            _      => "Feed"
        };
    }

    // ── internals ────────────────────────────────────────────────────────────

    private static string FeedLabel(FeedingEntry fe)
    {
        var kinds = FeedKinds(fe);
        if (kinds.Count > 1) return string.Join(" + ", kinds.Select(FeedKindLong));
        var k = kinds.FirstOrDefault();
        return k switch
        {
            "BF"  => "Breastfeed",
            "EBM" => "Expressed milk",
            "F"   => "Formula",
            "M"   => fe.MilkName ?? "Other milk",
            _      => "Feed"
        };
    }

    private static string Size(NappiesType? size) => size == NappySizes.NotSaid ? "" : $" {size}";

    private static string NappyLabel(FeedingEntry fe)
    {
        var parts = new List<string>();
        if (fe.DirtyNappies.HasValue)
        {
            var size = Size(fe.DirtyNappies);
            var colour = string.IsNullOrWhiteSpace(fe.NappiesColour) ? string.Empty : $" {fe.NappiesColour}";
            var bowels = fe.Bowels.HasValue ? $" ({fe.Bowels})" : string.Empty;
            parts.Add($"Dirty{size}{colour}{bowels}".Trim());
        }
        if (fe.WetNappies.HasValue) parts.Add($"Wet{Size(fe.WetNappies)}");
        return parts.Count > 0 ? string.Join(" · ", parts) : "Nappy";
    }

    private static string SleepLabel(SleepSession s)
    {
        var end = s.EndTime ?? DateTime.UtcNow;
        var mins = (int)Math.Round((end - s.StartTime).TotalMinutes);
        return $"Sleep · {FmtDuration(mins)}";
    }

    private static string SolidsClusterLabel(TimelineEntry entry)
    {
        // A cluster collapses everything logged at the same instant + meal slot
        // into one row. Head + siblings may be a mix of MealLog (named recipes)
        // and SolidFoodLog (standalone foods/ingredients). The label joins
        // every item's display name — meal first, then foods — separated by
        // commas. "Dinner · Salmon Smashies, Greek Yogurt, Pine nut".
        var payloads = new List<object> { entry.Payload };
        if (entry.SiblingPayloads is not null) payloads.AddRange(entry.SiblingPayloads);

        var names = payloads
            .Select(p => p switch
            {
                MealLog ml => ml.Meal?.Name ?? "Meal",
                SolidFoodLog sl => sl.Food?.Name ?? "Solids",
                _ => null
            })
            .Where(n => n is not null)
            .ToList();

        MealType? mealType = entry.Payload switch
        {
            MealLog ml => ml.MealType,
            SolidFoodLog sl => sl.MealType,
            _ => null
        };

        var joined = names.Count > 0 ? string.Join(", ", names) : "Solids";
        return mealType.HasValue ? $"{mealType} · {joined}" : joined;
    }

    private static string MeasurementLabel(BaseMeasurement bm)
    {
        // GetDisplayValue already includes the unit (e.g. "8.935kg", "36.8°C")
        // so appending GetUnit() doubles it — rendered "8.935kgkg" on the
        // timeline before this was caught.
        var kind = bm.MeasurementType ?? bm.GetType().Name.Replace("Measurement", string.Empty);
        return $"{kind} · {bm.GetDisplayValue()}";
    }

    private static string FeedSub(FeedingEntry fe)
    {
        var bits = new List<string>();
        if (fe.IsBF && fe.BFDurationMinutes is { } minutes) bits.Add($"{minutes}m");
        if (fe.IsEBM && ParseMl(fe.AmountEBM) is > 0 and var expressed) bits.Add($"{expressed} mL EBM");
        if (fe.IsIF && ParseMl(fe.AmountFormula) is > 0 and var formula) bits.Add($"{formula} mL F");
        if (fe.OtherMilkFoodId != null && fe.OtherMilkMl is { } poured) bits.Add($"{poured} mL {fe.MilkName ?? "other milk"}");
        if (fe.VitaminDAdministered) bits.Add("+Vit D");
        return string.Join(" · ", bits);
    }

    private static string SleepSub(SleepSession s, ITimezoneSessionService? tz)
    {
        // Convert via tz when available (the proper path used by TimelineRow);
        // fall back to ToLocalTime() only if no tz was passed — covers a few
        // legacy callers that don't yet know about the service.
        DateTime ToLocal(DateTime utc) =>
            tz is null ? utc.ToLocalTime() : tz.ConvertUtcToUserLocal(utc);

        var start = ToLocal(s.StartTime).ToString("HH:mm", CultureInfo.InvariantCulture);
        var end = ToLocal(s.EndTime ?? DateTime.UtcNow).ToString("HH:mm", CultureInfo.InvariantCulture);
        return $"{start} – {end}";
    }

    private static string SolidsSub(SolidFoodLog _) => string.Empty;

    private static string MealSub(MealLog ml)
    {
        var count = ml.ComponentLogs?.Count ?? 0;
        if (count == 0) return string.Empty;
        // Show the first 3 component food names so caregivers can tell a meal
        // apart at a glance without opening the detail. Avoid listing all when
        // there are many — the noise was the original "ingredient spam"
        // complaint that prompted this rollup.
        var names = ml.ComponentLogs!
            .Where(c => c.Food != null)
            .Take(3)
            .Select(c => c.Food!.Name)
            .ToList();
        var leading = count == 1 ? "1 food" : $"{count} foods";
        return names.Count > 0
            ? $"{leading} · {string.Join(", ", names)}{(count > names.Count ? "…" : string.Empty)}"
            : leading;
    }

    private static string EventSub(BabyEvent ev)
    {
        if (string.IsNullOrWhiteSpace(ev.Notes)) return string.Empty;
        var n = ev.Notes.Trim().ReplaceLineEndings(" ");
        return n.Length <= 80 ? n : n[..80].TrimEnd() + "…";
    }

    private static List<string> FeedKinds(FeedingEntry fe)
    {
        var ks = new List<string>();
        if (fe.IsBF) ks.Add("BF");
        if (fe.IsEBM) ks.Add("EBM");
        if (fe.IsIF) ks.Add("F");
        if (fe.OtherMilkFoodId != null) ks.Add("M");
        return ks;
    }

    private static string FeedKindShort(string k) => k switch
    {
        "BF" => "BF",
        "EBM" => "EBM",
        "M" => "Milk",
        _      => "F"
    };

    private static string FeedKindLong(string k) => k switch
    {
        "BF" => "BF",
        "EBM" => "EBM",
        "M" => "Other milk",
        _      => "Formula"
    };

    private static int ParseMl(string? amount)
    {
        if (string.IsNullOrWhiteSpace(amount)) return 0;
        var digits = new string(amount.TakeWhile(char.IsDigit).ToArray());
        return int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;
    }

    /// <summary>
    /// Mirrors <c>H.fmtDuration</c> from helpers.jsx.
    /// </summary>
    public static string FmtDuration(int mins)
    {
        if (mins < 0) mins = 0;
        var h = mins / 60;
        var m = mins % 60;
        if (h == 0) return $"{m}m";
        if (m == 0) return $"{h}h";
        return $"{h}h {m}m";
    }
}
