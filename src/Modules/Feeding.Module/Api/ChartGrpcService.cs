using System.Globalization;
using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Models;
using Feeding.Services;
using Feeding.Services.Ui;
using Foyer;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Feeding.Module.Api;

[Authorize(Policy = Policies.Member)]
internal sealed class ChartGrpcService(Records records, BabyProfileService profile, IDbContextFactory<FeedingContext> contexts, IConfiguration configuration, IFeatures features, Ways ways, IWeeks weeks, Feeding.Services.Lumen.LumenForecastService forecasts, ZonedSession session) : ChartService.ChartServiceBase
{
    private const int MostDays = 366;
    private const string Iso = "yyyy-MM-dd";
    private static readonly TimeSpan TooLong = TimeSpan.FromDays(1);
    private static readonly int[] Percentiles = [3, 15, 50, 85, 97];
    /// <summary>How many standard deviations each of those is from the middle.</summary>
    private static readonly double[] Deviations = [-1.880794, -1.036433, 0, 1.036433, 1.880794];

    [AnyFeature(Switches.Feeds, Switches.Sleep)]
    public override async Task<GetForecastResponse> GetForecast(GetForecastRequest request, ServerCallContext context)
    {
        var problems = new Problems();
        session.Zone = Zone(request.TimeZone, problems);
        problems.ThrowIfAny();
        var used = features.Here();
        var answer = new GetForecastResponse();
        foreach (var kind in (string[])[.. used[Switches.Feeds] ? (string[])["next_feed"] : [], .. used[Switches.Sleep] ? (string[])["sleep_duration", "next_sleep", "bedtime"] : []])
        {
            answer.Forecasts.Add(ToContract(kind, System.Text.Json.JsonSerializer.SerializeToNode(await forecasts.ForecastAsync(kind))!));
        }

        return answer;
    }

    private static Forecast ToContract(string kind, System.Text.Json.Nodes.JsonNode of)
    {
        string Word(string name) => of[name]?.ToString() ?? "";
        int Count(System.Text.Json.Nodes.JsonNode? from, string name) => from?[name]?.GetValue<int>() ?? 0;
        // A length has minutes and a moment has times. Only the times are said as such.
        var window = of["window"] is System.Text.Json.Nodes.JsonArray { Count: 2 } two && two[0]!.GetValueKind() == System.Text.Json.JsonValueKind.String ? two : null;
        return new()
        {
            Kind = kind, Enough = of["insufficientData"] is null, Expected = Word("prediction") is { Length: > 0 } at ? at : Word("predictedWake"), Earliest = window?[0]!.ToString() ?? "", Latest = window?[1]!.ToString() ?? "",
            TypicalMinutes = ((string[])["typicalIntervalMinutes", "predictedDurationMinutes", "typicalWakeWindowMinutes"]).Sum(n => Count(of, n)), Status = Word("status"), Note = Word("note"), UsualForAge = Word("ageNorm"),
            Samples = Count(of["basis"], "samples") + Count(of, "samples"), Days = Count(of["basis"], "windowDays"),
        };
    }

    [AnyFeature(Switches.Feeds, Switches.Sleep, Switches.Nappies)]
    public override async Task<ListDaysResponse> ListDays(ListDaysRequest request, ServerCallContext context)
    {
        var (zone, _, _, from, to) = Range(request.First, request.Last, request.TimeZone);
        var (ct, now) = (context.CancellationToken, records.Now);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var used = features.Here();
        var (feeds, nappies) = (used[Switches.Feeds], used[Switches.Nappies]);
        var entries = await db.FeedingEntries.AsNoTracking().Where(e => e.DateTime >= from && e.DateTime < to).OrderBy(e => e.DateTime).ThenBy(e => e.Id).ToListAsync(ct);
        var before = await db.FeedingEntries.Where(e => e.DateTime < from && e.DateTime >= from.AddDays(-1) && (e.IsBF || e.IsEBM || e.IsIF || e.OtherMilkFoodId != null)).MaxAsync(e => (DateTime?)e.DateTime, ct);
        var recent = now - SleepGrpcService.Longest;
        var slept = !used[Switches.Sleep] ? [] : await db.SleepSessions.AsNoTracking().Where(s => s.EndTime == null ? s.StartTime >= recent && s.StartTime < to : s.EndTime >= from && s.EndTime < to).ToListAsync(ct);

        var days = new SortedDictionary<DateOnly, ChartDay>();
        ChartDay Day(DateTime at)
        {
            var date = LocalTimes.DayOf(at, zone);
            return days.TryGetValue(date, out var day) ? day : days[date] = new() { Date = date.ToString(Iso, CultureInfo.InvariantCulture) };
        }

        var gaps = new Dictionary<DateOnly, List<double>>();
        foreach (var e in entries)
        {
            var (feed, nappy) = (feeds && FeedGrpcService.IsFeed(e), nappies && NappyGrpcService.IsNappy(e));
            if (!feed && !nappy) continue;
            var day = Day(e.DateTime);
            if (nappy) (day.Wet, day.Dirty) = (day.Wet + (e.WetNappies is null ? 0 : 1), day.Dirty + (e.DirtyNappies is null ? 0 : 1));
            if (!feed) continue;
            var ((ebm, odd), (formula, strange)) = (e.IsEBM ? Amounts.Read(e.AmountEBM) : (0, ""), e.IsIF ? Amounts.Read(e.AmountFormula) : (0, ""));
            day.Feeds++;
            day.EbmMl += ebm ?? 0;
            day.FormulaMl += formula ?? 0;
            if (e.OtherMilkFoodId != null) (day.OtherMilkFeeds, day.OtherMilkMl) = (day.OtherMilkFeeds + 1, day.OtherMilkMl + (e.OtherMilkMl ?? 0));
            if (odd.Length + strange.Length > 0) day.UnreadableFeeds++; else if (ebm is null || formula is null || e.OtherMilkFoodId != null && e.OtherMilkMl is null) day.UnmeasuredFeeds++;
            if (e.IsBF) day.BreastFeeds++;
            if (e.IsEBM) day.EbmFeeds++;
            if (e.IsIF) day.FormulaFeeds++;
            if (e.IsBF && e.BFDurationMinutes is > 0 and var minutes)
            {
                (day.ShortestBreastMinutes, day.LongestBreastMinutes) = (day.TimedBreastFeeds == 0 ? minutes : Math.Min(day.ShortestBreastMinutes, minutes), Math.Max(day.LongestBreastMinutes, minutes));
                (day.BreastMinutes, day.TimedBreastFeeds) = (day.BreastMinutes + minutes, day.TimedBreastFeeds + 1);
            }

            if (before is { } last)
            {
                var date = LocalTimes.DayOf(e.DateTime, zone);
                if (e.DateTime - last > TooLong)
                {
                    day.LongGaps++;
                }
                else
                {
                    if (!gaps.TryGetValue(date, out var its)) gaps[date] = its = [];
                    its.Add((e.DateTime - last).TotalMinutes);
                }
            }

            before = e.DateTime;
        }

        foreach (var (date, its) in gaps) days[date].UsualGapMinutes = (int)Math.Round(Middle(its), MidpointRounding.AwayFromZero);

        // Under way, but today isn't among the days asked for.
        var ended = slept.Select(s => (s.StartTime, End: s.EndTime ?? now)).Where(s => s.End >= from && s.End < to).ToList();
        var night = ways.Night(WhoseRecords.Baby);
        foreach (var (start, end) in ended)
        {
            var day = Day(end);
            if (end - start > TooLong)
            {
                day.OverlongSleeps++;
                continue;
            }

            // From its times: the length kept beside them has been wrong.
            var minutes = (int)Math.Max(0, (end - start).TotalMinutes);
            day.Sleeps++;
            if (night.Has(TimeOnly.FromDateTime(LocalTimes.ToLocal(start, zone)))) day.NightMinutes += minutes; else day.DayMinutes += minutes;
            day.LongestSleepMinutes = Math.Max(day.LongestSleepMinutes, minutes);
        }

        // Today isn't over, so its later hours would all count as awake.
        var today = LocalTimes.DayOf(now, zone);
        var usual = ended.Where(s => s.End - s.StartTime <= TooLong).ToLookup(s => LocalTimes.DayOf(s.End, zone));
        var over = usual.Where(d => d.Key != today).ToList() is { Count: > 0 } full ? full : [.. usual];
        var hours = new double[24];
        foreach (var (start, end) in over.SelectMany(d => d))
        {
            for (var at = start; at < end;)
            {
                var local = LocalTimes.ToLocal(at, zone);
                var next = at + (TimeSpan.FromHours(1) - TimeSpan.FromTicks(local.TimeOfDay.Ticks % TimeSpan.TicksPerHour));
                hours[local.Hour] += ((next < end ? next : end) - at).TotalHours;
                at = next;
            }
        }

        var answer = new ListDaysResponse { Days = { days.Values }, TurnedOff = { used.Off(Switches.Feeds, Switches.Sleep, Switches.Nappies) } };
        if (over.Count > 0) answer.AsleepByHour.Add(hours.Select(h => Math.Round(Math.Min(1, h / over.Count), 3)));
        return answer;
    }

    [NeedsFeature(Switches.Medicines)]
    public override async Task<ListDoseDaysResponse> ListDoseDays(ListDoseDaysRequest request, ServerCallContext context)
    {
        var (zone, _, _, from, to) = Range(request.First, request.Last, request.TimeZone);
        var ct = context.CancellationToken;
        await using var db = await contexts.CreateDbContextAsync(ct);
        var ids = await db.MedicationDoses.Where(d => d.AdministeredAt >= from && d.AdministeredAt < to).Select(d => d.MedicineId).Distinct().ToListAsync(ct);
        // One deleted since was still given.
        var medicines = await db.Medicines.IgnoreQueryFilters([FeedingContext.Deleted]).AsNoTracking().Where(m => ids.Contains(m.Id)).ToListAsync(ct);
        // By the child's own limits, where they have any.
        var theirs = await MedicationService.TheirsAsync(db, ct);
        var limits = medicines.ToDictionary(m => m.Id, m => Models.Medications.MedicineLimits.Of(m, theirs.GetValueOrDefault(m.Id)));
        var earliest = from.AddHours(-limits.Values.Select(Period).DefaultIfEmpty(0).Max());
        var doses = (await db.MedicationDoses.Where(d => ids.Contains(d.MedicineId) && d.AdministeredAt >= earliest && d.AdministeredAt < to).Select(d => new { d.MedicineId, d.AdministeredAt }).ToListAsync(ct)).ToLookup(d => d.MedicineId, d => d.AdministeredAt);
        var answer = new ListDoseDaysResponse();
        foreach (var m in medicines.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.Id))
        {
            var given = new MedicineDoses { MedicineId = m.Id, Name = m.Name, PeriodHours = Period(limits[m.Id]) };
            if (limits[m.Id] is { MaxDosesPerPeriod: { } most, PeriodHours: not null }) given.MaxDoses = most;
            var at = doses[m.Id].ToList();
            given.Days.Add(at.Where(d => d >= from).GroupBy(d => LocalTimes.DayOf(d, zone)).OrderBy(d => d.Key).Select(d => new DoseDay
            {
                // One exactly a period ago still counts, as it does when saying whether another may be given.
                Date = d.Key.ToString(Iso, CultureInfo.InvariantCulture), Doses = d.Count(), MostInPeriod = d.Max(end => at.Count(o => o <= end && o >= end.AddHours(-given.PeriodHours))),
            }));
            answer.Medicines.Add(given);
        }

        return answer;
    }

    [NeedsFeature(Switches.Measurements)]
    public override async Task<GetGrowthResponse> GetGrowth(GetGrowthRequest request, ServerCallContext context)
    {
        var problems = new Problems();
        var zone = Zone(request.TimeZone, problems);
        problems.ThrowIfAny();
        var baby = await profile.GetAsync();
        bool? girl = baby.Sex?.Trim().ToLowerInvariant() switch { "female" => true, "male" => false, _ => null };
        var answer = new GetGrowthResponse { State = baby.DateOfBirth is null ? GrowthState.NoBirthDate : girl is null ? GrowthState.NoSex : GrowthState.Ready };

        await using var db = await contexts.CreateDbContextAsync(context.CancellationToken);
        var rows = await db.Measurements.AsNoTracking().Where(m => m.MeasurementType != "Temperature" && m.MeasurementType != "Sleep").OrderBy(m => m.DateTime).ThenBy(m => m.Id).ToListAsync(context.CancellationToken);
        foreach (var m in rows.Select(MeasurementGrpcService.ToContract))
        {
            double? age = baby.DateOfBirth is { } born ? Age(born, LocalTimes.DayOf(m.Time.ToDateTime(), zone)) : null;
            void Add(bool has, GrowthMeasure measure, GrowthStandard.Of what, double figure)
            {
                if (!has) return;
                var point = new GrowthPoint { Measure = measure, MeasurementId = m.Id, Time = m.Time, Figure = figure };
                if (age is { } months)
                {
                    point.AgeMonths = months;
                    if (girl is { } sex && months is >= 0 and <= GrowthStandard.LastMonth) point.Percentile = WhoGrowthChartService.ZToPercentile(GrowthStandard.Z(what, sex, months, figure));
                }

                answer.Points.Add(point);
            }

            Add(m.HasWeightKg, GrowthMeasure.Weight, GrowthStandard.Of.Weight, m.WeightKg);
            Add(m.HasLengthCm, GrowthMeasure.Length, GrowthStandard.Of.Length, m.LengthCm);
            Add(m.HasHeadCm, GrowthMeasure.Head, GrowthStandard.Of.Head, m.HeadCm);
        }

        if (answer.State != GrowthState.Ready) return answer;
        foreach (var (measure, what) in new[] { (GrowthMeasure.Weight, GrowthStandard.Of.Weight), (GrowthMeasure.Length, GrowthStandard.Of.Length), (GrowthMeasure.Head, GrowthStandard.Of.Head) })
            foreach (var (percentile, z) in Percentiles.Zip(Deviations))
                answer.Curves.Add(new GrowthCurve { Measure = measure, Percentile = percentile, AgesMonths = { GrowthStandard.AgesInMonths }, Figures = { GrowthStandard.AgesInMonths.Select(age => Math.Round(GrowthStandard.At(what, girl!.Value, age, z), 4)) } });
        return answer;
    }

    [NeedsFeature(Switches.Solids)]
    public override async Task<ListSolidsWeeksResponse> ListSolidsWeeks(ListSolidsWeeksRequest request, ServerCallContext context)
    {
        var (_, first, last, _, _) = Range(request.First, request.Last, "UTC");
        var starts = weeks.Home;
        DateOnly Week(DateOnly day) => IWeeks.StartOf(day, starts);
        (first, last) = (Week(first), Week(last).AddDays(6));
        var ct = context.CancellationToken;
        await using var db = await contexts.CreateDbContextAsync(ct);
        var given = await db.SolidFoodLogs.Where(l => l.LogDate >= first && l.LogDate <= last).Select(l => new { l.LogDate, l.FoodId }).Distinct().ToListAsync(ct);
        var allergens = await db.SolidFoods.IgnoreQueryFilters([FeedingContext.Deleted]).Where(f => f.Classifications.Any(c => c.Name == "Allergen")).Select(f => f.Id).ToHashSetAsync(ct);
        var reactions = (await db.FoodReactions.Where(r => r.ReactionDate >= first && r.ReactionDate <= last).Select(r => r.ReactionDate).ToListAsync(ct)).ToLookup(Week);
        var foods = given.ToLookup(l => Week(l.LogDate), l => l.FoodId);
        return new()
        {
            Weeks =
            {
                foods.Select(w => w.Key).Union(reactions.Select(w => w.Key)).Order().Select(week => new SolidsWeek
                {
                    Date = week.ToString(Iso, CultureInfo.InvariantCulture), Foods = foods[week].Distinct().Count(), Allergens = foods[week].Distinct().Count(allergens.Contains), Reactions = reactions[week].Count(),
                }),
            },
        };
    }

    [NeedsFeature(Switches.Room)]
    public override async Task<ListRoomTemperaturesResponse> ListRoomTemperatures(ListRoomTemperaturesRequest request, ServerCallContext context)
    {
        var (_, first, last, from, to) = Range(request.First, request.Last, request.TimeZone);
        var each = (last.DayNumber - first.DayNumber + 1) switch { <= 2 => 5, <= 7 => 15, <= 30 => 60, _ => 180 };
        var answer = new ListRoomTemperaturesResponse { MinutesEach = each };
        // As today's app is set: which of the house's sensors is the baby's.
        if (configuration.GetValue<int?>("Ecowitt:NurseryChannel") is not { } channel) return answer;
        await using var db = await contexts.CreateDbContextAsync(context.CancellationToken);
        var readings = await db.EnvironmentReadings.Where(r => r.Channel == channel && r.RecordedAt >= from && r.RecordedAt < to).OrderBy(r => r.RecordedAt).Select(r => new { r.RecordedAt, r.TemperatureCelsius }).ToListAsync(context.CancellationToken);
        // Asked for by itself: a year is a hundred thousand readings, each with the name.
        answer.Sensor = await db.EnvironmentReadings.Where(r => r.Channel == channel && r.RecordedAt >= from && r.RecordedAt < to).OrderByDescending(r => r.RecordedAt).Select(r => r.SensorName).FirstOrDefaultAsync(context.CancellationToken) ?? $"Channel {channel}";
        answer.Temperatures.Add(readings.GroupBy(r => (int)(r.RecordedAt - from).TotalMinutes / each)
            .Select(part => new RoomTemperature { Time = from.AddMinutes(part.Key * each).ToTimestamp(), TemperatureC = (double)Math.Round(part.Average(r => r.TemperatureCelsius), 1), Readings = part.Count(), LowestC = (double)part.Min(r => r.TemperatureCelsius), HighestC = (double)part.Max(r => r.TemperatureCelsius) }));
        return answer;
    }

    private static (TimeZoneInfo Zone, DateOnly First, DateOnly Last, DateTime From, DateTime To) Range(string first, string last, string timeZone)
    {
        var problems = new Problems();
        var zone = Zone(timeZone, problems);
        DateOnly Read(string sent, string field)
        {
            problems.Unless(DateOnly.TryParseExact(sent, Iso, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) && day.Year is >= 2000 and < 2100, field, "Send a date as YYYY-MM-DD.");
            return day;
        }

        var (from, to) = (Read(first, "first"), Read(last, "last"));
        problems.ThrowIfAny();
        problems.Unless(from <= to, "last", "End on or after the first day.");
        problems.Unless(to.DayNumber - from.DayNumber < MostDays, "last", $"Ask for {MostDays} days or fewer.");
        problems.ThrowIfAny();
        return (zone, from, to, LocalTimes.StartOf(from, zone), LocalTimes.StartOf(to.AddDays(1), zone));
    }

    private static TimeZoneInfo Zone(string sent, Problems problems)
    {
        problems.Unless(LocalTimes.TryZone(sent, out var zone), "time_zone", "Send a time zone, such as Australia/Sydney.");
        return zone;
    }

    private static int Period(Models.Medications.MedicineLimits l) => l.PeriodHours ?? 24;

    /// <summary>In months of the standard, which are a twelfth of a year.</summary>
    private static double Age(DateOnly born, DateOnly on) => (on.DayNumber - born.DayNumber) / 30.4375;

    private static double Middle(List<double> of)
    {
        of.Sort();
        return of.Count % 2 == 1 ? of[of.Count / 2] : (of[of.Count / 2 - 1] + of[of.Count / 2]) / 2;
    }
}
