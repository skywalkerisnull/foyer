using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Feeding.Data;
using Feeding.Models;
using Feeding.Models.Events;
using Feeding.Models.Measurements;
using Feeding.Models.Medications;
using Feeding.Models.Solids;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Module.Api;

/// <summary>All the records in one file, and back. Its shape is the one today's app writes, with more in it.</summary>
internal static class Everything
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true, NumberHandling = JsonNumberHandling.AllowReadingFromString, Converters = { new JsonStringEnumConverter() } };

    public const string AnothersFile = "This file is about another child here. Choose that child first.";

    public static async Task<byte[]> WriteAsync(FeedingContext db, DateTime now, Span days, bool withCleared, CancellationToken ct)
    {
        // The household's: every child, and each record says whose it is.
        using var all = WhoseRecords.Everyone();
        // Things there are, such as foods and medicines, are in it whatever the days.
        var happened = new Happened(db, days, now, withDeleted: true);
        using var file = new MemoryStream();
        await using (var json = new Utf8JsonWriter(file, new() { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteString("exportedAtUtc", now);
            if (days != Span.All)
            {
                json.WriteStartObject("range");
                if (days.First != Span.All.First) json.WriteString("first", days.First.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                if (days.Last != Span.All.Last) json.WriteString("last", days.Last.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                json.WriteEndObject();
            }

            await PutAsync("babies", db.Set<Models.Baby>().IgnoreQueryFilters([FeedingContext.Deleted]));
            await PutAsync("feedingEntries", happened.Feeds);
            await PutAsync("temperatureMeasurements", happened.Measured<TemperatureMeasurement>());
            await PutAsync("weightMeasurements", happened.Measured<WeightMeasurement>());
            await PutAsync("heightMeasurements", happened.Measured<HeightMeasurement>());
            await PutAsync("growthMeasurements", happened.Measured<GrowthMeasurement>());
            await PutAsync("headCircumferenceMeasurements", happened.Measured<HeadCircumferenceMeasurement>());
            await PutAsync("sleepMeasurements", happened.Measured<SleepMeasurement>());
            await PutAsync("sleepSessions", happened.Sleeps);
            await PutAsync("events", happened.Events);
            await PutAsync("medicines", db.Set<Models.Medications.Medicine>().IgnoreQueryFilters([FeedingContext.Deleted]));
            await PutAsync("medicinesForBabies", db.MedicinesForBabies);
            await PutAsync("medicationDoses", happened.Doses);
            await PutAsync("foods", db.Set<SolidFood>().IgnoreQueryFilters([FeedingContext.Deleted]));
            await PutAsync("foodClassifications", db.Set<FoodClassification>().IgnoreQueryFilters([FeedingContext.Deleted]));
            await PutAsync("foodHierarchy", db.Set<SolidFoodHierarchy>().IgnoreQueryFilters([FeedingContext.Deleted]));
            await PutAsync("foodLogs", happened.Foods);
            await PutAsync("meals", db.Set<Models.Solids.Meal>().IgnoreQueryFilters([FeedingContext.Deleted]));
            await PutAsync("mealComponents", db.Set<MealComponent>().IgnoreQueryFilters([FeedingContext.Deleted]));
            await PutAsync("mealLogs", happened.Meals);
            await PutAsync("reactions", happened.Reactions);
            await PutAsync("plans", happened.Plans);
            await PutAsync("pumpSessions", happened.Pumping);
            await PutAsync("pumpSessionSegments", db.PumpSessionSegments.Where(s => happened.Pumping.Any(p => p.Id == s.PumpSessionId)));
            // Which kinds a food is of, and which foods are suspected: tables EF keeps for itself.
            var reactions = days == Span.All ? null : await happened.Reactions.Select(r => r.Id).ToHashSetAsync(ct);
            foreach (var between in db.Model.GetEntityTypes().Where(e => e.HasSharedClrType).OrderBy(e => e.Name, StringComparer.Ordinal))
            {
                Start(JsonNamingPolicy.CamelCase.ConvertName(between.GetTableName()!));
                foreach (var row in await db.Set<Dictionary<string, object>>(between.Name).AsNoTracking().ToListAsync(ct))
                    if (reactions is null || !row.TryGetValue("FoodReactionId", out var reaction) || reactions.Contains((int)reaction)) JsonSerializer.Serialize(json, row, Options);
                json.WriteEndArray();
            }

            // Who cleared records out is for those who may.
            await PutAsync("settings", db.Set<AppSetting>().IgnoreQueryFilters([FeedingContext.Deleted]).Where(s => withCleared || !s.Key.StartsWith(Kept.Noted)));
            json.WriteEndObject();

            async Task PutAsync<T>(string name, IQueryable<T> rows) where T : class
            {
                // What's stored, and not what it leads to.
                var stored = db.Model.FindEntityType(typeof(T))!.GetProperties().Select(p => p.PropertyInfo).OfType<PropertyInfo>().ToList();
                Start(name);
                foreach (var row in await rows.AsNoTracking().ToListAsync(ct))
                {
                    json.WriteStartObject();
                    foreach (var property in stored)
                    {
                        if (property.GetValue(row) is not { } value) continue;
                        json.WritePropertyName(property.Name);
                        JsonSerializer.Serialize(json, value, Options);
                    }

                    json.WriteEndObject();
                }

                json.WriteEndArray();
            }

            void Start(string name)
            {
                json.WritePropertyName(name);
                json.WriteStartArray();
            }
        }

        return file.ToArray();
    }

    private static readonly IReadOnlyDictionary<string, string> LeftOut = new Dictionary<string, string>
    {
        ["medicationDoses"] = "doses", ["medicines"] = "medicines", ["foodLogs"] = "solids given", ["foods"] = "foods", ["meals"] = "meals", ["reactions"] = "reactions", ["plans"] = "planned meals", ["pumpSessions"] = "pumping", ["settings"] = "settings",
    };

    /// <summary>What a file has, each with how to tell whether it's there already.</summary>
    public sealed record Contents(IReadOnlyList<FeedingEntry> Feeds, IReadOnlyList<BaseMeasurement> Measurements, IReadOnlyList<SleepSession> Sleeps, IReadOnlyList<BabyEvent> Events, IReadOnlyList<Had> Medicines, IReadOnlyList<string> LeftOut, string? Unsure);

    /// <summary>What's said of a medicine for the child, which is known here by its name: its number is the other household's.</summary>
    public sealed record Had(string Medicine, MedicineForBaby Row);

    /// <summary>The child the records are to be, by the number that says who they are in a file, and the others there are here.</summary>
    public sealed record Who(Guid? Child, IReadOnlyList<Guid> Others, IReadOnlyList<(int Id, string Name)> Names, int Id)
    {
        public string Name => Names.Single(n => n.Id == Id).Name;
        public bool Another(string name) => Names.Any(n => n.Id != Id && string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Only one child's records are read: the one chosen here, found in the file by their number. A file from before there were several, or of one child nobody here is, is all of it theirs.</summary>
    public static Contents Read(byte[] file, DateTime now, Who who)
    {
        var problems = new Problems();
        JsonDocument? json = null;
        try
        {
            json = JsonDocument.Parse(file.AsMemory(file.AsSpan().StartsWith("\uFEFF"u8) ? 3 : 0));
        }
        catch (JsonException)
        {
            NotOurs();
        }

        using var _ = json;
        var root = json!.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.EnumerateObject().Any(p => p.Name is "feedingEntries" or "sleepSessions" or "events" || p.Name.EndsWith("Measurements", StringComparison.Ordinal))) NotOurs();
        string? unsure = null;
        var theirs = Theirs();
        List<(string Name, string Why, int Number)> bad = [];
        var (others, alone) = (0, root.TryGetProperty("babies", out var said) && said.GetArrayLength() == 1);
        var feeds = Rows<FeedingEntry>("feedingEntries", e => e.DateTime, (e, t) => e.DateTime = t).ToList();
        var measurements = ((IEnumerable<BaseMeasurement>)[.. Rows<TemperatureMeasurement>("temperatureMeasurements"), .. Rows<WeightMeasurement>("weightMeasurements"), .. Rows<HeightMeasurement>("heightMeasurements"), .. Rows<GrowthMeasurement>("growthMeasurements"),
                .. Rows<HeadCircumferenceMeasurement>("headCircumferenceMeasurements"), .. Rows<SleepMeasurement>("sleepMeasurements")]).ToList();
        var sleeps = Rows<SleepSession>("sleepSessions", s => s.StartTime, (s, t) => s.StartTime = t, s =>
            {
                if (s.EndTime is not { } end) return null;
                (s.EndTime, s.DurationMinutes) = (Utc(end), (int)(Utc(end) - s.StartTime).TotalMinutes);
                return s.EndTime <= s.StartTime || s.EndTime > now.AddMinutes(5) ? "an end that can't be right" : null;
            }).ToList();
        var events = Rows<BabyEvent>("events", e => e.OccurredAt, (e, t) => e.OccurredAt = t, e => string.IsNullOrWhiteSpace(e.Title) ? "no title" : e.Title.Length > 160 || e.Notes?.Length > 2000 ? "too many words" : null).ToList();
        var medicines = Medicines();
        problems.ThrowIfAny();

        // What can't be right is left out and said, and doesn't stop the rest: this may be the family's only copy.
        var leftOut = LeftOut.Where(l => root.TryGetProperty(l.Key, out var rows) && rows.ValueKind == JsonValueKind.Array && rows.GetArrayLength() > 0).Select(l => l.Value).ToList();
        foreach (var same in bad.GroupBy(w => (w.Name, w.Why)))
        {
            var which = same.Select(w => w.Number).ToList();
            leftOut.Add($"{which.Count} of the {Called(same.Key.Name)}, with {same.Key.Why} ({(which.Count == 1 ? "number" : "numbers")} {Web.Words.And((string[])[.. which.Take(10).Select(w => $"{w}"), .. which.Count > 10 ? (string[])[$"{which.Count - 10} more"] : []])})");
        }

        if (others > 0) leftOut.Add($"{others} {(others == 1 ? "record" : "records")} of another child");
        if (sleeps.RemoveAll(s => s.EndTime is null) > 0) leftOut.Add("a sleep that hasn't ended");
        Without(feeds, e => Can(e.AmountEBM) && Can(e.AmountFormula) && e.BFDurationMinutes is null or (>= 0 and <= 1440), "feed with an amount that can't be right", "feeds with amounts that can't be right");
        Without(measurements, Can, "measurement that can't be right", "measurements that can't be right");
        // The room's is only beside the baby's, so that's all that goes.
        var rooms = measurements.OfType<TemperatureMeasurement>().Where(t => t.RoomTemperature is not null and not (>= -50 and <= 60)).ToList();
        foreach (var t in rooms) t.RoomTemperature = null;
        if (rooms.Count > 0) leftOut.Add($"{rooms.Count} room {(rooms.Count == 1 ? "temperature" : "temperatures")} that can't be right");
        Without(medicines, m => MedicineGrpcService.Can(m.Row), "medicine with limits that can't be right", "medicines with limits that can't be right");
        return new(feeds, measurements, sleeps, events, medicines, leftOut, unsure);

        // Null when it's all of one child.
        int? Theirs()
        {
            if (!root.TryGetProperty("babies", out var rows))
            {
                Unsaid();
                return null;
            }

            if (rows.ValueKind != JsonValueKind.Array) NotOurs();
            List<Models.Baby> babies = [];
            try
            {
                babies = [.. rows.Deserialize<List<Models.Baby>>(Options)!.Where(b => !b.IsDeleted)];
            }
            catch (JsonException)
            {
                NotOurs();
            }

            if (babies.FirstOrDefault(b => b.ClientId is not null && b.ClientId == who.Child) is { } one) return one.Id;
            if (babies.Any(b => b.ClientId is { } id && who.Others.Contains(id))) problems.Add("file", AnothersFile);
            else if (babies.Count > 1) problems.Add("file", "There's more than one child in this file, and none of them is this one.");
            // Not known here by their number: by what they're called, as the tables' files are.
            else if (babies is not [{ Name.Length: > 0 } only]) Unsaid();
            else if (!string.Equals(only.Name, who.Name, StringComparison.OrdinalIgnoreCase))
            {
                if (who.Another(only.Name)) problems.Add("file", AnothersFile);
                else unsure = $"This file is about {only.Name}, and nobody here is called that. It would be brought in for {who.Name}.";
            }

            problems.ThrowIfAny();
            return null;
        }

        void Unsaid()
        {
            if (who.Names.Count > 1) unsure = $"This file doesn't say whose records these are. They'd be brought in for {who.Name}.";
        }

        List<Had> Medicines()
        {
            if (!root.TryGetProperty("medicinesForBabies", out var rows)) return [];
            try
            {
                var names = root.GetProperty("medicines").Deserialize<List<Models.Medications.Medicine>>(Options)!.Where(m => !m.IsDeleted).ToDictionary(m => m.Id, m => m.Name);
                // One who was deleted had no records, but may have been said to have a medicine.
                var gone = root.TryGetProperty("babies", out var all) ? all.Deserialize<List<Models.Baby>>(Options)!.Where(b => b.IsDeleted).Select(b => b.Id).ToHashSet() : [];
                return [.. rows.Deserialize<List<MedicineForBaby>>(Options)!.Where(r => (theirs is { } id ? r.BabyId == id || alone && r.BabyId == 0 : !gone.Contains(r.BabyId)) && names.ContainsKey(r.MedicineId)).Select(r => new Had(names[r.MedicineId], r))];
            }
            catch (Exception e) when (e is JsonException or ArgumentException or KeyNotFoundException or InvalidOperationException)
            {
                problems.Add("file", "Nothing can be brought in: which medicines each child has can't be read.");
                return [];
            }
        }

        static JsonElement? Said(JsonElement row, string name) => row.EnumerateObject().Where(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).Select(p => (JsonElement?)p.Value).LastOrDefault();

        static string Called(string rows) => rows switch
        {
            "feedingEntries" => "feeds and nappies", "sleepSessions" => "sleeps", "events" => "events", _ => "measurements",
        };

        void Without<T>(List<T> rows, Predicate<T> can, string one, string many)
        {
            if (rows.RemoveAll(r => !can(r)) is > 0 and var n) leftOut.Add($"{n} {(n == 1 ? one : many)}");
        }

        void NotOurs()
        {
            problems.Add("file", "This isn't a file of records. Choose one that was taken out here or in the old app.");
            problems.ThrowIfAny();
        }

        IEnumerable<T> Rows<T>(string name, Func<T, DateTime>? time = null, Action<T, DateTime>? at = null, Func<T, string?>? wrong = null) where T : class, IMadeOnce, IOfABaby, new()
        {
            if (!root.TryGetProperty(name, out var rows)) yield break;
            if (rows.ValueKind != JsonValueKind.Array) NotOurs();
            var n = 0;
            foreach (var row in rows.EnumerateArray())
            {
                n++;
                T? one = null;
                try
                {
                    one = row.Deserialize<T>(Options);
                }
                catch (JsonException)
                {
                }

                // Whose it is, and whether it's there at all, may be readable when the rest isn't.
                if (one is null && row.ValueKind == JsonValueKind.Object)
                {
                    if (Said(row, "IsDeleted") is { ValueKind: JsonValueKind.True }) continue;
                    if (theirs is { } id && !(Said(row, "BabyId") is { ValueKind: JsonValueKind.Number } of && of.TryGetInt32(out var whose) ? whose == id || alone && whose == 0 : alone))
                    {
                        others++;
                        continue;
                    }
                }

                string? why = one is null ? "something that can't be read" : null;
                if (one is not null)
                {
                    if (one.IsDeleted) continue;
                    // One that doesn't say, in a file of one child, is theirs. In a file of several it's nobody's.
                    if (theirs is { } id && one.BabyId != id && !(alone && one.BabyId == 0))
                    {
                        others++;
                        continue;
                    }

                    // Whose it is here is settled as it's saved.
                    one.BabyId = 0;
                    // Its kind is the list it's in, whatever it says.
                    if (one is BaseMeasurement kind) kind.MeasurementType = new T() is BaseMeasurement usual ? usual.MeasurementType : "";
                    var when = Utc(one is BaseMeasurement m ? m.DateTime : time!(one));
                    if (one is BaseMeasurement measured) (measured.DateTime, measured.FeedingEntryId, measured.FeedingEntry) = (when, null, null);
                    else at!(one, when);
                    why = !Defined(one) ? "a choice there isn't" : when.Year < 2000 || when > now.AddMinutes(5) ? "a time that can't be right" : wrong?.Invoke(one);
                }

                if (why is not null)
                {
                    bad.Add((name, why, n));
                    continue;
                }

                yield return one!;
            }
        }
    }

    /// <summary>As what's typed on a page, but for clothes in a weight. Words have no figure to doubt.</summary>
    public static bool Can(BaseMeasurement m) => m switch
    {
        WeightMeasurement w => Weight(w.WeightGrams, w.ClothingWeightGrams),
        HeightMeasurement h => h.HeightCentimetres is >= 20 and <= 130,
        HeadCircumferenceMeasurement h => h.HeadCircumferenceCm is >= 15 and <= 65,
        TemperatureMeasurement t => t.TemperatureCelsius is >= 30 and <= 45,
        GrowthMeasurement g => Weight(g.WeightGrams, g.ClothingWeightGrams) && g.HeightCentimetres is >= 20 and <= 130 && g.HeadCircumferenceCm is null or (>= 15 and <= 65),
        SleepMeasurement s => s.DurationMinutes is >= 0 and <= 1440,
        _ => false,
    };

    private static bool Weight(decimal grams, decimal? clothes) => grams is >= 300 and <= 45_000 && clothes is null or (>= 0 and <= 5000);

    public static bool Can(string? amount) => Amounts.Read(amount).Ml is null or (>= 0 and <= 2000);

    private static bool Defined(object row) => row.GetType().GetProperties().All(p => (Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType) is not { IsEnum: true } choice || !p.CanWrite || p.GetValue(row) is not { } value || Enum.IsDefined(choice, value));

    /// <summary>As the database keeps it: to the microsecond.</summary>
    private static DateTime Utc(DateTime time)
    {
        var utc = time.Kind == DateTimeKind.Local ? time.ToUniversalTime() : DateTime.SpecifyKind(time, DateTimeKind.Utc);
        return new(utc.Ticks / 10 * 10, DateTimeKind.Utc);
    }
}
