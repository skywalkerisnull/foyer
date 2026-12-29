using System.Globalization;
using System.Text.RegularExpressions;
using Prospera.Server.Data;

namespace Prospera.Server.Loans;

/// <summary>
/// A list of rates as the change record keeps it, "6.25% from 3 Feb 2031, 6% from 9 Jun 2031", in one form whatever language or zone
/// is read in. It is read back (<see cref="LoanNotesGrpcService"/>), so what is written here has to stay readable: a new form needs
/// <see cref="Read"/> to know the old one too.
/// </summary>
internal static partial class RecordedRates
{
    /// <summary>The field with an account's own rates.</summary>
    public const string Field = "rates";
    /// <summary>The field with the rates its bank's notes gave when somebody accepted, undid or dismissed them.</summary>
    public const string BankField = "bank_rates";

    private const string Day = "d MMM yyyy";

    public static string Write(IEnumerable<EnteredRate> rates) => string.Join(", ", rates.OrderBy(r => r.From)
        .Select(r => $"{RecordedField.Percent("", r.RateBp).Value} from {r.From.ToString(Day, CultureInfo.InvariantCulture)}"));

    /// <summary>Null unless every bit of it is exactly as <see cref="Write"/> writes it.</summary>
    public static IReadOnlyList<EnteredRate>? Read(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var rates = new List<EnteredRate>();
        foreach (var part in text.Split(", "))
        {
            if (One().Match(part) is not { Success: true } found
                || !DateOnly.TryParseExact(found.Groups["day"].Value, Day, CultureInfo.InvariantCulture, DateTimeStyles.None, out var from)) return null;
            rates.Add(new(from, int.Parse(found.Groups["whole"].Value + found.Groups["part"].Value.PadRight(2, '0'), NumberStyles.None, CultureInfo.InvariantCulture)));
        }

        return Write(rates) == text ? rates : null;
    }

    [GeneratedRegex(@"^(?<whole>[0-9]{1,3})(?:\.(?<part>[0-9]{1,2}))?% from (?<day>[0-9]{1,2} [A-Za-z]{3} [0-9]{4})$", RegexOptions.CultureInvariant)]
    private static partial Regex One();
}
