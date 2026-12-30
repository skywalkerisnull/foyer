using System.Text.RegularExpressions;

namespace Prospera.Server.Transactions;

/// <summary>
/// What a description says, apart from the numbers that are different every time. "Transfer to xx3333" and "Transfer to xx8001" are two places, and "Transfer 482913"
/// and "Transfer 520044" are one with a reference on it. Only how often each number comes can tell those apart, so it takes all of an account's descriptions.
/// A number stays unless it is plainly a reference: leaving one in means asking a person once more, and taking one out can hide a payment.
/// </summary>
internal sealed partial class TransferWords
{
    /// <summary>How many there must be alike but for the number before it can be a reference, and how many of each ten must be the only one with theirs.</summary>
    private const int Enough = 5, OfTen = 9;

    private sealed class Slot
    {
        private Dictionary<string, int> Times { get; } = [];
        public int All { get; private set; }
        /// <summary>How many of the numbers came once. Counted as they are added, since every description asks.</summary>
        private int once;

        public void Add(string number, int times)
        {
            var before = Times.GetValueOrDefault(number);
            Times[number] = before + times;
            All += times;
            once += (before + times == 1 ? 1 : 0) - (before == 1 ? 1 : 0);
        }

        /// <summary>Whether a number here is there only to be different.</summary>
        public bool IsReference(string number) => Times.GetValueOrDefault(number) <= 1 && All >= Enough && once * 10 >= All * OfTen;
    }

    private readonly Dictionary<(Guid AccountId, bool MoneyIn, string Shape, int Place), Slot> slots = [];

    /// <param name="descriptions">Every description with a number in it, and how many transactions have it.</param>
    /// <param name="ct">Stops it: there can be a great many.</param>
    public TransferWords(IEnumerable<(Guid AccountId, bool MoneyIn, string Text, int Times)> descriptions, CancellationToken ct = default)
    {
        foreach (var (account, moneyIn, text, times) in descriptions)
        {
            ct.ThrowIfCancellationRequested();
            var (shape, numbers) = Read(text);
            for (var i = 0; i < numbers.Count; i++)
            {
                var key = (account, moneyIn, shape, i);
                if (!slots.TryGetValue(key, out var slot)) slots[key] = slot = new();
                slot.Add(numbers[i], times);
            }
        }
    }

    /// <summary>What stands where a reference was.</summary>
    public const char Reference = '#';

    /// <summary>The words, with every number that may say where the money went. Empty when there are only references.</summary>
    public string Of(Guid accountId, bool moneyIn, string text)
    {
        var (shape, numbers) = Read(text);
        if (numbers.Count == 0) return shape;
        var next = 0;
        var said = Hole().Replace(shape, _ =>
        {
            var at = next++;
            return slots.TryGetValue((accountId, moneyIn, shape, at), out var slot) && slot.IsReference(numbers[at]) ? $" {Reference} " : numbers[at];
        });
        return said.All(c => c == Reference || char.IsWhiteSpace(c)) ? "" : Tidy(said);
    }

    /// <summary>A description without dates and times, with a mark for each number that isn't a masked one's end.</summary>
    private static (string Shape, List<string> Numbers) Read(string text)
    {
        var numbers = new List<string>();
        var shape = Number().Replace(Moment().Replace(text.Replace(Mark, ' '), " "), found =>
        {
            if (found.Groups["mask"].Length > 0) return found.Value;
            numbers.Add(found.Value);
            return MarkText;
        });
        return (Tidy(shape), numbers);
    }

    private const char Mark = '\u0001';
    private const string MarkText = "\u0001";

    private static string Tidy(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    [GeneratedRegex("\u0001")]
    private static partial Regex Hole();

    /// <summary>
    /// A number, and what hides its start: "XX3333", "*3333", "...3333". A row of such marks is only read from its first, and never again shorter: a long one that no number follows would
    /// otherwise be read again from each of its marks.
    /// </summary>
    [GeneratedRegex(@"(?<mask>(?>(?:(?<![Xx])[Xx]+|(?<!\*)\*+|(?<!\.)\.{2,}|(?<!#)#+)[\s-]*))?[0-9]+")]
    private static partial Regex Number();

    // 25/12/2026, 25-12-26, 25/12, 2026-12-25, 25 DEC 2026, 25DEC, 08:15, 8:15:02. Not "12 JANE", nor unit 3 of "3/14 SMITH ST".
    private const string Day = "(?:0?[1-9]|[12][0-9]|3[01])", Month = "(?:0?[1-9]|1[0-2])", Time = "(?:[01]?[0-9]|2[0-3]):[0-5][0-9](?::[0-5][0-9])?";
    private const string MonthName = "(?:JAN(?:UARY)?|FEB(?:RUARY)?|MAR(?:CH)?|APR(?:IL)?|MAY|JUNE?|JULY?|AUG(?:UST)?|SEPT?(?:EMBER)?|OCT(?:OBER)?|NOV(?:EMBER)?|DEC(?:EMBER)?)(?![A-Z])";

    [GeneratedRegex("(?<![0-9/])(?:[0-9]{4}-" + Month + "-" + Day + "|" + Day + "([/.-])" + Month + @"\1(?:[0-9]{4}|[0-9]{2})|" + Day + "/" + Month + "|" + Time + "|" + Day + "[ -]?" + MonthName + "(?:[ -]?(?:20)?[0-9]{2})?)(?![0-9/])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Moment();
}
