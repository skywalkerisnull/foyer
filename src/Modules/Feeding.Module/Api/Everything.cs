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
using Feeding.Services;
using Microsoft.EntityFrameworkCore;
using ImportProblem = Feeding.Contracts.V1.ImportProblem;

namespace Feeding.Module.Api;

/// <summary>All the records in one file, and back. Its shape is the one today's app writes, with more in it.</summary>
internal static class Everything
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true, NumberHandling = JsonNumberHandling.AllowReadingFromString, Converters = { new JsonStringEnumConverter() } };

    private const string Unread = "Something in it can't be read";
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
    public sealed record Contents(IReadOnlyList<FeedingEntry> Feeds, IReadOnlyList<BaseMeasurement> Measurements, IReadOnlyList<SleepSession> Sleeps, IReadOnlyList<BabyEvent> Events, IReadOnlyList<Had> Medicines, IReadOnlyList<string> LeftOut, IReadOnlyList<ImportProblem> Problems, IReadOnlyList<string> Warnings)
    {
        /// <summary>What the file calls the food of each other milk, by the file's own number for it.</summary>
        public IReadOnlyDictionary<int, string> Milks { get; init; } = new Dictionary<int, string>();
    }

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
        // What can't be right is left out and said, and doesn't stop the rest: this may be the family's only copy.
        List<ImportProblem> bad = [];
        var (others, alone) = (0, root.TryGetProperty("babies", out var said) && said.GetArrayLength() == 1);
        var feeds = Rows<FeedingEntry>("feedingEntries", "Feeds and nappies", e => e.DateTime, (e, t) => e.DateTime = t, e => !Can(e.AmountEBM) || !Can(e.AmountFormula) ? "Its amount can't be right" : e.BFDurationMinutes is null or (>= 0 and <= 1440) ? null : "Its minutes can't be right").ToList();
        // The room's is only beside the baby's, so that's all that goes.
        List<int> rooms = [];
        var measurements = ((IEnumerable<BaseMeasurement>)[.. Measured<TemperatureMeasurement>("temperatureMeasurements", "Temperatures", (t, n) =>
                {
                    if (t.RoomTemperature is null or (>= -50 and <= 60)) return;
                    t.RoomTemperature = null;
                    rooms.Add(n);
                }), .. Measured<WeightMeasurement>("weightMeasurements", "Weights"), .. Measured<HeightMeasurement>("heightMeasurements", "Lengths"), .. Measured<GrowthMeasurement>("growthMeasurements", "Weights with lengths"),
                .. Measured<HeadCircumferenceMeasurement>("headCircumferenceMeasurements", "Heads"), .. Measured<SleepMeasurement>("sleepMeasurements", "Sleep measurements")]).ToList();
        var sleeps = Rows<SleepSession>("sleepSessions", "Sleeps", s => s.StartTime, (s, t) => s.StartTime = t, s =>
            {
                if (s.EndTime is not { } end) return null;
                (s.EndTime, s.DurationMinutes) = (Utc(end), (int)(Utc(end) - s.StartTime).TotalMinutes);
                return s.EndTime <= s.StartTime || s.EndTime > now.AddMinutes(5) ? "Its end can't be right" : null;
            }).ToList();
        var events = Rows<BabyEvent>("events", "Events", e => e.OccurredAt, (e, t) => e.OccurredAt = t, e => string.IsNullOrWhiteSpace(e.Title) ? "It has no title" : e.Title.Length > 160 || e.Notes?.Length > 2000 ? "It has too many words" : null).ToList();
        var leftOut = LeftOut.Where(l => root.TryGetProperty(l.Key, out var rows) && rows.ValueKind == JsonValueKind.Array && rows.GetArrayLength() > 0).Select(l => l.Value).ToList();
        var medicines = Medicines();

        Dictionary<int, string> Milks() => !root.TryGetProperty("foods", out var all) || all.ValueKind != JsonValueKind.Array ? []
            : all.EnumerateArray().Where(f => f.ValueKind == JsonValueKind.Object).Select(f => (Id: Said(f, "id"), Name: Said(f, "name")))
                .Where(f => f.Id is { ValueKind: JsonValueKind.Number } && f.Name is { ValueKind: JsonValueKind.String }).GroupBy(f => f.Id!.Value.GetInt32()).ToDictionary(g => g.Key, g => g.First().Name!.Value.GetString()!);
        if (others > 0) leftOut.Add($"{others} {(others == 1 ? "record" : "records")} of another child");
        if (sleeps.RemoveAll(s => s.EndTime is null) is > 0 and var open) leftOut.Add(open == 1 ? "1 sleep that hasn't ended" : $"{open} sleeps that haven't ended");
        List<string> warnings = unsure is null ? [] : [unsure];
        if (rooms.Count > 0) warnings.Add($"The room can't have been as {(rooms.Count == 1 ? $"row {rooms[0]}" : $"rows {Web.Words.And([.. rooms.Select(n => $"{n}")])}")} of the temperatures {(rooms.Count == 1 ? "says" : "say")}. The baby's own is brought in without it, so put the room's right in the file first, or on the timeline afterwards.");
        return new(feeds, measurements, sleeps, events, medicines, leftOut, bad, warnings) { Milks = Milks() };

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
            if (rows.ValueKind != JsonValueKind.Array)
            {
                leftOut.Add("which medicines are given, as that can't be read");
                return [];
            }

            // By their numbers in the file. One that's there twice may be either.
            List<Models.Medications.Medicine> known = [];
            List<ImportProblem> unread = [];
            if (root.TryGetProperty("medicines", out var all) && all.ValueKind == JsonValueKind.Array)
            {
                foreach (var (row, n) in all.EnumerateArray().Select((r, i) => (r, i + 1)))
                    if (As<Models.Medications.Medicine>(row) is { Name: not null } one) known.Add(one);
                    else if (!IsDeleted(row)) unread.Add(new() { Table = "Medicines", Row = n, Reason = Unread });
            }

            // One who was deleted had no records, but may have been said to have a medicine.
            var gone = root.TryGetProperty("babies", out var babies) ? babies.Deserialize<List<Models.Baby>>(Options)!.Where(b => b.IsDeleted).Select(b => b.Id).ToHashSet() : [];
            List<Had> had = [];
            var untold = false;
            List<ImportProblem> wrong = [];
            foreach (var (row, n) in rows.EnumerateArray().Select((r, i) => (r, i + 1)))
            {
                var mine = Mine(row);
                if (mine is false) continue;
                var one = mine is null ? null : As<MedicineForBaby>(row);
                if (one is not null && theirs is null && gone.Contains(one.BabyId)) continue;
                var named = one is null ? [] : known.Where(m => m.Id == one.MedicineId).ToList();
                // Deleted there, so nobody is given it.
                if (named.Count > 0 && named.All(m => m.IsDeleted)) continue;
                var names = named.Where(m => !m.IsDeleted).DistinctBy(m => MedicineNames.Key(m.Name)).ToList();
                var why = one is null ? Unread : names.Count != 1 ? "Which medicine it is can't be told" : !MedicineGrpcService.Can(one) ? "Its limits can't be right" : null;
                untold |= one is not null && names.Count != 1;
                if (why is not null) wrong.Add(new() { Table = "Medicines given", Row = n, Reason = why });
                else had.Add(new(names[0].Name, one!));
            }

            // They don't come in themselves, so one that can't be read only matters if it may be one of these.
            if (untold) bad.AddRange(unread);
            bad.AddRange(wrong);
            return had;
        }

        static JsonElement? Said(JsonElement row, string name) => row.EnumerateObject().Where(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).Select(p => (JsonElement?)p.Value).LastOrDefault();
        static bool IsDeleted(JsonElement row) => row.ValueKind == JsonValueKind.Object && Said(row, "IsDeleted") is { ValueKind: JsonValueKind.True };

        // Whether it's the child's, which may be readable when the rest isn't. Null when it can't be told.
        bool? Mine(JsonElement row)
        {
            if (row.ValueKind != JsonValueKind.Object) return null;
            if (theirs is not { } id) return true;
            // One that doesn't say, in a file of one child, is theirs. In a file of several it's nobody's.
            if (Said(row, "BabyId") is not { } of) return alone;
            return (of.ValueKind == JsonValueKind.Number ? of.TryGetInt32(out var whose) : int.TryParse(of.ValueKind == JsonValueKind.String ? of.GetString() : null, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out whose))
                ? whose == id || alone && whose == 0 : null;
        }

        static T? As<T>(JsonElement row) where T : class
        {
            try
            {
                return row.Deserialize<T>(Options);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        void NotOurs()
        {
            problems.Add("file", "This isn't a file of records. Choose one that was taken out here or in the old app.");
            problems.ThrowIfAny();
        }

        IEnumerable<T> Measured<T>(string name, string called, Action<T, int>? also = null) where T : BaseMeasurement, new() =>
            Rows<T>(name, called, wrong: m => Can(m) ? null : "It can't be right", also: also);

        IEnumerable<T> Rows<T>(string name, string called, Func<T, DateTime>? time = null, Action<T, DateTime>? at = null, Func<T, string?>? wrong = null, Action<T, int>? also = null) where T : class, IMadeOnce, IOfABaby, new()
        {
            if (!root.TryGetProperty(name, out var rows)) yield break;
            if (rows.ValueKind != JsonValueKind.Array) NotOurs();
            var n = 0;
            foreach (var row in rows.EnumerateArray())
            {
                n++;
                if (IsDeleted(row)) continue;
                var mine = Mine(row);
                if (mine is false)
                {
                    others++;
                    continue;
                }

                var one = mine is null ? null : As<T>(row);
                var why = Unread;
                if (one is not null)
                {
                    // Whose it is here is settled as it's saved.
                    one.BabyId = 0;
                    // Its kind is the list it's in, whatever it says.
                    if (one is BaseMeasurement kind) kind.MeasurementType = new T() is BaseMeasurement usual ? usual.MeasurementType : "";
                    var when = Utc(one is BaseMeasurement m ? m.DateTime : time!(one));
                    if (one is BaseMeasurement measured) (measured.DateTime, measured.FeedingEntryId, measured.FeedingEntry) = (when, null, null);
                    else at!(one, when);
                    why = !Defined(one) ? "Something in it isn't one of the choices" : when.Year < 2000 || when > now.AddMinutes(5) ? "Its time can't be right" : wrong?.Invoke(one);
                }

                if (why is not null)
                {
                    bad.Add(new() { Table = called, Row = n, Reason = why });
                    continue;
                }

                also?.Invoke(one!, n);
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

    private static bool Defined(object row) => row.GetType().GetProperties().All(p => (Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType) is not { IsEnum: true } choice || !p.CanWrite || p.GetValue(row) is not { } value || Enum.IsDefined(choice, value) || value.Equals(NappySizes.NotSaid));

    /// <summary>As the database keeps it: to the microsecond.</summary>
    private static DateTime Utc(DateTime time)
    {
        var utc = time.Kind == DateTimeKind.Local ? time.ToUniversalTime() : DateTime.SpecifyKind(time, DateTimeKind.Utc);
        return new(utc.Ticks / 10 * 10, DateTimeKind.Utc);
    }
}
