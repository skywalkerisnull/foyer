using Feeding.Contracts.V1;
using Foyer;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;

namespace Feeding.Module.Web;

/// <summary>Someone else's change and this one, to compare: a line for each thing either changed, as it is now and as it would be with this one saved.</summary>
public sealed record Clash(IReadOnlyList<(string Name, string Now, string After)> Lines);

/// <summary>One record, open to be changed.</summary>
public sealed record Open(Posted Fields, DateOnly Day, string? GoesToo);

public sealed record Corrected(bool Saved, Posted Fields, IReadOnlyDictionary<string, string> Errors, Clash? Clash = null);

/// <summary>Changing what's already recorded, without undoing a change someone else made meanwhile.</summary>
public sealed class Corrections(FeedingClient api, Forms forms, Household home)
{
    public Task<Open> OpenAsync(string kind, int id, CancellationToken ct) => kind switch
    {
        "feed" => ReadAsync<Feed>(kind, id, f => new(forms.Of(f), Day(f.Time), f.WithNappy ? "The nappy recorded with it goes too." : null), ct),
        "nappy" => ReadAsync<Nappy>(kind, id, n => new(forms.Of(n), Day(n.Time), n.WithFeed ? "The feed recorded with it goes too." : null), ct),
        "sleep" => ReadAsync<Sleep>(kind, id, s => new(forms.Of(s), Day(s.EndTime ?? s.StartTime), null), ct),
        "dose" => ReadAsync<Dose>(kind, id, d => new(forms.Of(d), Day(d.Time), null), ct),
        "measurement" => ReadAsync<Measurement>(kind, id, m => new(forms.Of(m), Day(m.Time), null), ct),
        "medicine" => ReadAsync<Medicine>(kind, id, m => new(forms.Of(m), home.Today, "The doses given stay."), ct),
        "event" => ReadAsync<Event>(kind, id, e => new(forms.Of(e), Day(e.Time), null), ct),
        _ => throw new ApiNotFoundException(),
    };

    public Task<Corrected> SaveAsync(string kind, int id, Posted p, CancellationToken ct) => kind switch
    {
        "feed" => SaveAsync<Feed>(kind, id, p, forms.Of, forms.Fill, (f, v) => f.UpdateTime = v, Lines, ct),
        "nappy" => SaveAsync<Nappy>(kind, id, p, forms.Of, forms.Fill, (n, v) => n.UpdateTime = v, Lines, ct),
        "sleep" => SaveAsync<Sleep>(kind, id, p, forms.Of, forms.Fill, (s, v) => s.UpdateTime = v, Lines, ct),
        "dose" => SaveAsync<Dose>(kind, id, p, forms.Of, forms.Fill, (d, v) => d.UpdateTime = v, Lines, ct),
        "measurement" => SaveAsync<Measurement>(kind, id, p, forms.Of, forms.Fill, (m, v) => m.UpdateTime = v, Lines, ct),
        "medicine" => SaveAsync<Medicine>(kind, id, p, forms.Of, Forms.Fill, (m, v) => m.UpdateTime = v, Lines, ct),
        "event" => SaveAsync<Event>(kind, id, p, forms.Of, forms.Fill, (e, v) => e.UpdateTime = v, Lines, ct),
        _ => throw new ApiNotFoundException(),
    };

    public async Task<Corrected> AddMedicineAsync(Posted p, CancellationToken ct)
    {
        var (medicine, errors) = (new Medicine(), new Dictionary<string, string>());
        Forms.Fill(medicine, p, errors);
        if (errors.Count > 0) return new(false, p, errors);
        try
        {
            await api.AddAsync(medicine, ct);
            return new(true, p, Logbook.NoErrors);
        }
        catch (ApiValidationException e)
        {
            return new(false, p, e.Fields);
        }
    }

    private async Task<Open> ReadAsync<T>(string kind, int id, Func<T, Open> open, CancellationToken ct) where T : IMessage, new() => open(await api.GetAsync<T>(kind, id, ct));

    private async Task<Corrected> SaveAsync<T>(string kind, int id, Posted p, Func<T, Posted> of, Action<T, Posted, Dictionary<string, string>> fill, Action<T, Timestamp?> seen,
        Func<T, IEnumerable<(string, string)>> lines, CancellationToken ct) where T : IMessage<T>, new()
    {
        try
        {
            var now = await api.GetAsync<T>(kind, id, ct);
            var mine = now.Clone();
            var errors = new Dictionary<string, string>();
            fill(mine, p, errors);
            if (errors.Count > 0) return new(false, p, errors);
            if (mine is Dose dose && now is Dose { MedicineId: var was } && dose.MedicineId != was) dose.MedicineName = await NameAsync(dose.MedicineId, ct);
            seen(mine, Forms.Seen(p["seen"]));
            try
            {
                await api.ChangeAsync(kind, id, mine, ct);
                return new(true, p, Logbook.NoErrors);
            }
            catch (ApiChangedException)
            {
                // Saving again after seeing this means it, so the form is now of the record as it is.
                now = await api.GetAsync<T>(kind, id, ct);
                // What wasn't touched here is left as they made it.
                var opened = now.Clone();
                fill(opened, p.Before(), []);
                p = p.Onto(of(now));
                mine = now.Clone();
                fill(mine, p, errors);
                if (mine is Dose given && now is Dose { MedicineId: var before } && given.MedicineId != before) given.MedicineName = await NameAsync(given.MedicineId, ct);
                // Already as typed: Save was pressed twice, and the first did it.
                if (errors.Count == 0 && mine.Equals(now)) return new(true, p, Logbook.NoErrors);
                return new(false, p, errors, new([.. lines(now).Zip(lines(mine), lines(opened)).Where(l => l.First != l.Second || l.First != l.Third).Select(l => (l.First.Item1, l.First.Item2, l.Second.Item2))]));
            }
        }
        catch (ApiNotFoundException)
        {
            return new(false, p, new Dictionary<string, string> { [""] = $"This was deleted while you had it open. It can be restored from the {(kind == "medicine" ? "list of medicines" : "timeline")}." });
        }
        catch (ApiValidationException e)
        {
            return new(false, p, e.Fields.Count > 0 ? e.Fields : new Dictionary<string, string> { [""] = e.Message });
        }
    }

    private IEnumerable<(string, string)> Lines(Feed f) => [("What", Words.Of(f)), ("Attachment", Or(f.Attachment, "Not said")), ("Vitamin D", f.VitaminD ? "Given" : "Not given"), ("When", home.When(f.Time)), ("Notes", Or(f.Notes))];
    private IEnumerable<(string, string)> Lines(Nappy n) => [("What", Words.Of(n)), ("Bowels", Or(n.Bowels)), ("Colour", Or(n.Colour)), ("When", home.When(n.Time)), ("Notes", Or(n.Notes))];
    private IEnumerable<(string, string)> Lines(Sleep s) => [("Fell asleep", home.When(s.StartTime)), ("Woke", s.EndTime is null ? "Still asleep" : home.When(s.EndTime))];
    private IEnumerable<(string, string)> Lines(Dose d) => [("Medicine", d.MedicineName), ("When", home.When(d.Time)), ("Notes", Or(d.Notes))];

    private IEnumerable<(string, string)> Lines(Measurement m) => [("Measured", Or(Words.Of(m), "Nothing")), ("When", home.When(m.Time)), ("Notes", Or(m.Notes))];
    private static IEnumerable<(string, string)> Lines(Medicine m) => [("Name", m.Name), ("How often", Words.Rules(m)), ("Given now", m.Active ? "Yes" : "No"), ("Notes", Or(m.Notes))];
    private IEnumerable<(string, string)> Lines(Event e) => [("What", e.Title), ("Kind", Or(e.Category)), ("When", home.When(e.Time)), ("Notes", Or(e.Notes))];

    private async Task<string> NameAsync(int medicine, CancellationToken ct) => (await api.TodayAsync(home.Zone.Id, ct)).Medicines.FirstOrDefault(m => m.Id == medicine)?.Name ?? "Another medicine";

    private DateOnly Day(Timestamp at) => DateOnly.FromDateTime(home.Local(at));
    private static string Or(string words, string none = "None") => words.Length > 0 ? words : none;
    private static string Or<T>(T choice) where T : struct, System.Enum => Convert.ToInt32(choice, null) == 0 ? "Not said" : Words.Spaced(choice.ToString());
}
