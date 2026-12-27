using Tablinum.Contracts.Upkeep.V1;

namespace Tablinum.Web;

/// <summary>The form for when, who, what it cost and a note: for a job done and for a repair.</summary>
public sealed class DoneInput
{
    public string? What { get; set; }
    /// <summary>The next due date the page showed, for a job.</summary>
    public string? Due { get; set; }
    public string? On { get; set; }
    /// <summary>"person:" or "trade:" and an id; empty is whoever is asking.</summary>
    public string? Who { get; set; }
    public string? Cost { get; set; }
    public string? Note { get; set; }

    /// <summary>As the API takes it.</summary>
    public Work Read(bool costs)
    {
        var cents = costs ? Text.Cents(Cost) : 0;
        if (cents is null) throw new ApiValidationException("Check the cost.", new Dictionary<string, string> { ["costCents"] = "Enter an amount, such as 240 or 38.50." });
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
