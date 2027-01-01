using System.Globalization;
using Tablinum.Contracts.Upkeep.V1;

namespace Tablinum.Web;

/// <summary>The form for a booking: with a new job, and on a job's page.</summary>
public sealed class BookingInput
{
    /// <summary>Which state of the job it was filled in from.</summary>
    public string? Revision { get; set; }
    public string? On { get; set; }
    public string? From { get; set; }
    public string? Until { get; set; }
    public string? Trade { get; set; }
    public string? Name { get; set; }
    public string? Phone { get; set; }
    public string? Note { get; set; }
    public string? Cost { get; set; }

    public bool IsEmpty => new[] { On, From, Until, Trade, Name, Phone, Note, Cost }.All(string.IsNullOrWhiteSpace);

    public static BookingInput Of(Job job) => job.Booking is not { } b ? new() { Revision = job.Revision } : new()
    {
        Revision = job.Revision, On = b.On, From = b.From, Until = b.Until, Trade = b.TradeId, Note = b.Note, Cost = b.CostCents > 0 ? (b.CostCents / 100m).ToString("0.##", CultureInfo.InvariantCulture) : "",
    };

    /// <summary>As the API takes it. A new name goes before one that's chosen.</summary>
    public Booking Read(bool costs) => new()
    {
        On = On ?? "", From = Time(From), Until = Time(Until), TradeId = string.IsNullOrWhiteSpace(Name) ? Trade ?? "" : "", TradeName = Name ?? "", TradePhone = Phone ?? "", Note = Note ?? "",
        CostCents = !costs ? 0 : Text.Cents(Cost) ?? throw new ApiValidationException("Check the cost.", new Dictionary<string, string> { ["booking.costCents"] = Text.NoCost }),
    };

    // Some browsers send the seconds too.
    private static string Time(string? typed) => typed is { Length: 8 } && typed[5] == ':' ? typed[..5] : typed ?? "";
}
