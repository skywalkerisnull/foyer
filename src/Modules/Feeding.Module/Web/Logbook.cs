using System.Globalization;
using Feeding.Contracts.V1;
using Foyer;

namespace Feeding.Module.Web;

/// <summary>What became of a form: the words to say, or its mistakes by field. One that belongs to no field is under "".</summary>
public sealed record Outcome(string? Said, IReadOnlyDictionary<string, string> Errors);

/// <summary>Turns the logging forms into calls to the API, for the page and for the panel alike.</summary>
public sealed class Logbook(FeedingClient api, Household home, Forms forms)
{
    public static readonly IReadOnlySet<string> Kinds = new HashSet<string> { "feed", "nappy", "sleep", "dose", "measurement", "event" };
    public static readonly IReadOnlyDictionary<string, string> NoErrors = new Dictionary<string, string>();

    /// <summary>What a form starts with. The amounts are those today's app offers.</summary>
    public Posted Fresh()
    {
        var now = home.Now;
        var (date, time) = (now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), now.ToString("HH:mm", CultureInfo.InvariantCulture));
        return new(new Dictionary<string, string>
        {
            ["date"] = date, ["time"] = time, ["start_date"] = date, ["end_date"] = date, ["end_time"] = time,
            ["category"] = "1", ["breast"] = "true", ["ebm_ml"] = "60", ["formula_ml"] = "110",
            ["wet"] = "0", ["dirty"] = "0", ["bowels"] = "1", ["colour"] = ((int)NappyColour.Brown).ToString(CultureInfo.InvariantCulture),
        });
    }

    public async Task<Outcome> SaveAsync(Posted p, CancellationToken ct)
    {
        var errors = new Dictionary<string, string>();
        try
        {
            var said = p.Form switch
            {
                "log-feed" => await FeedAsync(p, errors, ct),
                "log-nappy" => await NappyAsync(p, errors, ct),
                "log-start" => await StartAsync(p, errors, ct),
                "log-end" => await EndAsync(p, errors, ct),
                "log-past" => await PastAsync(p, errors, ct),
                "log-dose" => await DoseAsync(p, errors, ct),
                "log-measurement" => await MeasureAsync(p, errors, ct),
                "log-event" => await EventAsync(p, errors, ct),
                _ => throw new ApiNotFoundException(),
            };
            return new(said, errors);
        }
        catch (ApiNotFoundException) when (p.Form == "log-end")
        {
            return new(null, new Dictionary<string, string> { [""] = "This sleep was deleted while you had it open." });
        }
        catch (ApiValidationException e)
        {
            return new(null, e.Fields.Count > 0 ? e.Fields : new Dictionary<string, string> { [""] = e.Message });
        }
    }

    private async Task<string?> FeedAsync(Posted p, Dictionary<string, string> errors, CancellationToken ct)
    {
        var feed = new Feed { ClientId = p["client_id"] };
        forms.Fill(feed, p, errors);
        return errors.Count > 0 ? null : $"Feed recorded, {home.When((await api.AddAsync(feed, ct)).Time)}";
    }

    private async Task<string?> NappyAsync(Posted p, Dictionary<string, string> errors, CancellationToken ct)
    {
        var nappy = new Nappy { ClientId = p["client_id"] };
        forms.Fill(nappy, p, errors);
        return errors.Count > 0 ? null : $"Nappy recorded, {home.When((await api.AddAsync(nappy, ct)).Time)}";
    }

    private async Task<string?> StartAsync(Posted p, Dictionary<string, string> errors, CancellationToken ct)
    {
        var start = new StartSleepRequest { ClientId = p["client_id"], StartTime = home.Instant(p, "date", "time", errors) };
        if (errors.Count > 0) return null;
        try
        {
            return $"Asleep since {home.When((await api.StartSleepAsync(start, ct)).StartTime)}";
        }
        catch (ApiValidationException e) when (e.Fields.TryGetValue("start_time", out var wrong))
        {
            // "start_time" is the other form's box here.
            errors["time"] = wrong;
            return null;
        }
    }

    private async Task<string?> EndAsync(Posted p, Dictionary<string, string> errors, CancellationToken ct)
    {
        var pressed = Forms.Seen(p["ended"]);
        var ended = (await api.EndSleepAsync(p.Choice("sleep_id"), pressed, ct)).EndTime;
        // Sent late, for a sleep someone else ended meanwhile: there may be another under way since, so this isn't quietly dropped.
        if (pressed is not null && (pressed.ToDateTime() - ended.ToDateTime()).Duration() > TimeSpan.FromMinutes(5))
        {
            errors[""] = $"That sleep had already ended at {home.When(ended)}.";
            return null;
        }

        return $"Awake at {home.Time(ended)}";
    }

    private async Task<string?> PastAsync(Posted p, Dictionary<string, string> errors, CancellationToken ct)
    {
        var sleep = new Sleep { ClientId = p["client_id"] };
        forms.Fill(sleep, p, errors);
        return errors.Count > 0 ? null : $"Sleep recorded, {Household.Span((await api.AddAsync(sleep, ct)).Minutes)}";
    }

    private async Task<string?> MeasureAsync(Posted p, Dictionary<string, string> errors, CancellationToken ct)
    {
        var measured = new Measurement { ClientId = p["client_id"] };
        forms.Fill(measured, p, errors);
        if (errors.Count > 0) return null;
        var made = await api.AddAsync(measured, ct);
        return $"{Words.Of(made)} recorded, {home.When(made.Time)}";
    }

    private async Task<string?> EventAsync(Posted p, Dictionary<string, string> errors, CancellationToken ct)
    {
        var happened = new Event { ClientId = p["client_id"] };
        forms.Fill(happened, p, errors);
        return errors.Count > 0 ? null : $"Event recorded, {home.When((await api.AddAsync(happened, ct)).Time)}";
    }

    private async Task<string?> DoseAsync(Posted p, Dictionary<string, string> errors, CancellationToken ct)
    {
        var dose = new Dose { ClientId = p["client_id"] };
        forms.Fill(dose, p, errors);
        if (errors.Count > 0) return null;
        var made = await api.AddAsync(dose, ct);
        return $"{made.MedicineName} recorded, {home.When(made.Time)}";
    }
}
