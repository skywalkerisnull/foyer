using Tablinum.Contracts.Upkeep.V1;

namespace Tablinum.Web;

/// <summary>The form for when, who, what it cost and a note: for a job done and for a repair.</summary>
public sealed class DoneInput
{
    public string? What { get; set; }
    /// <summary>The job's round when the page was shown, for a job.</summary>
    public string? Round { get; set; }
    /// <summary>A repair's own id, so one sent twice is recorded once.</summary>
    public string? Id { get; set; }
    public string? On { get; set; }
    /// <summary>"person:" or "trade:" and an id; empty is whoever is asking.</summary>
    public string? Who { get; set; }
    public string? Cost { get; set; }
    public string? Note { get; set; }

    /// <summary>What was booked, when somebody has been: the day, who and what it was to cost.</summary>
    public static DoneInput For(Job job, DateOnly today) => job.Booking is { } b && Text.Date(b.On) <= today
        ? new() { Round = job.Round, On = b.On, Who = b.TradeId.Length > 0 ? $"trade:{b.TradeId}" : "", Cost = BookingInput.Of(job).Cost }
        : new() { Round = job.Round };

    /// <summary>As the API takes it.</summary>
    public Work Read(bool costs)
    {
        var cents = costs ? Text.Cents(Cost) : 0;
        if (cents is null) throw new ApiValidationException("Check the cost.", new Dictionary<string, string> { ["costCents"] = Text.NoCost });
        return new Work { DoneOn = On ?? "", Note = Note ?? "", CostCents = cents.Value, PersonId = After("person:"), TradeId = After("trade:") };
    }

    private string After(string kind) => Who?.StartsWith(kind, StringComparison.Ordinal) == true ? Who[kind.Length..] : "";

    public static async Task<IReadOnlyList<(string, string)>> WhoAsync(TablinumClient api, CancellationToken ct)
    {
        var people = await api.PeopleAsync(ct);
        return
        [
            ("", "Me"), .. people.Where(p => !p.IsMe).Select(p => ($"person:{p.Id}", p.Name)),
            .. (await api.TradesAsync(ct)).Select(t => ($"trade:{t.Id}", t.Does.Length > 0 ? $"{t.Name} ({t.Does})" : t.Name)),
        ];
    }
}
