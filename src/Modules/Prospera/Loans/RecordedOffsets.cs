using System.Globalization;
using System.Text.RegularExpressions;
using Prospera.Contracts.V1;

namespace Prospera.Server.Loans;

/// <summary>
/// A loan's offsets as the change record keeps them to be read back (<see cref="LoanNotesGrpcService"/>): accounts by their ids, since a
/// name can change, and dates in one form whatever language or zone it is read in. What people read is the field "offset_accounts". A
/// new form needs <see cref="Read"/>, <see cref="ReadKinds"/> and <see cref="ReadTaken"/> to know the old one too.
/// </summary>
internal static partial class RecordedOffsets
{
    /// <summary>The field with the loan's offsets before and after.</summary>
    public const string Field = "offset_times";
    /// <summary>The field with those its bank's notes gave when somebody accepted, undid or dismissed them.</summary>
    public const string BankField = "bank_offsets";
    /// <summary>The field with what the accounts were that became offset accounts by it.</summary>
    public const string KindsField = "offset_kinds";
    /// <summary>The field with the times that closed loans had them until then.</summary>
    public const string TakenField = "offsets_taken";

    /// <summary>Written for no offsets, so that a field that isn't there is never taken for none.</summary>
    private const string None = "none", Day = "yyyy-MM-dd";

    public static string Write(IEnumerable<OffsetNights> times) => Join(OffsetComparison.InOrder(times).Select(t =>
        $"{t.Account:D}{(t.From is { } from ? $" from {In(from)}" : "")}{(t.To is { } to ? $" to {In(to)}" : "")}"));

    /// <summary>Null unless every bit of it is exactly as <see cref="Write"/> writes it.</summary>
    public static IReadOnlyList<OffsetNights>? Read(string? text)
    {
        var times = new List<OffsetNights>();
        foreach (var part in Split(text))
        {
            if (Time().Match(part) is not { Success: true } found) return null;
            var (from, to) = (On(found.Groups["from"]), On(found.Groups["to"]));
            if (from is null == found.Groups["from"].Success || to is null == found.Groups["to"].Success) return null;
            times.Add(new(Guid.Parse(found.Groups["id"].Value), from, to));
        }

        return text is not null && Write(times) == text ? times : null;
    }

    public static string WriteKinds(IEnumerable<KeyValuePair<Guid, AccountKind>> kinds) => Join(kinds.OrderBy(k => k.Key).Select(k => $"{k.Key:D} was {k.Value}"));

    /// <summary>Null unless every bit of it is exactly as <see cref="WriteKinds"/> writes it.</summary>
    public static IReadOnlyDictionary<Guid, AccountKind>? ReadKinds(string? text)
    {
        var kinds = new Dictionary<Guid, AccountKind>();
        foreach (var part in Split(text))
        {
            if (Was().Match(part) is not { Success: true } found || !Enum.TryParse<AccountKind>(found.Groups["kind"].Value, out var kind) || !kinds.TryAdd(Guid.Parse(found.Groups["id"].Value), kind)) return null;
        }

        return text is not null && WriteKinds(kinds) == text ? kinds : null;
    }

    public static string WriteTaken(IEnumerable<HeldOffset> taken) => Join(taken.OrderBy(t => t.Loan).ThenBy(t => t.Time.Account).ThenBy(t => t.Time.From ?? DateOnly.MinValue).Select(t => $"{t.Loan:D} had {Write([t.Time])}"));

    /// <summary>Null unless every bit of it is exactly as <see cref="WriteTaken"/> writes it.</summary>
    public static IReadOnlyList<HeldOffset>? ReadTaken(string? text)
    {
        var taken = new List<HeldOffset>();
        foreach (var part in Split(text))
        {
            if (part.Split(" had ") is not [var loan, var time] || !Guid.TryParseExact(loan, "D", out var id) || Read(time) is not [var one]) return null;
            taken.Add(new(id, one));
        }

        return text is not null && WriteTaken(taken) == text ? taken : null;
    }

    private static string Join(IEnumerable<string> parts) => string.Join(", ", parts) is { Length: > 0 } text ? text : None;

    private static string[] Split(string? text) => text is null or None ? [] : text.Split(", ");

    private static string In(DateOnly day) => day.ToString(Day, CultureInfo.InvariantCulture);

    private static DateOnly? On(Group found) => found.Success && DateOnly.TryParseExact(found.Value, Day, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;

    private const string Id = "(?<id>[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12})", Date = "[0-9]{4}-[0-9]{2}-[0-9]{2}";

    [GeneratedRegex($"^{Id}(?: from (?<from>{Date}))?(?: to (?<to>{Date}))?$", RegexOptions.CultureInvariant)]
    private static partial Regex Time();

    [GeneratedRegex($"^{Id} was (?<kind>[A-Za-z]+)$", RegexOptions.CultureInvariant)]
    private static partial Regex Was();
}
