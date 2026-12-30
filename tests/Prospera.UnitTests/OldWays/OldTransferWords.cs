using System.Text.RegularExpressions;

namespace Prospera.Server.Transactions;
internal sealed partial class OldTransferWords
{
    private const int Enough = 5, OfTen = 9;

    private sealed class Slot
    {
        public Dictionary<string, int> Times { get; } = [];
        public int All { get; set; }
        public bool IsReference(string number) => Times.GetValueOrDefault(number) <= 1 && All >= Enough && Times.Values.Count(t => t == 1) * 10 >= All * OfTen;
    }

    private readonly Dictionary<(Guid AccountId, bool MoneyIn, string Shape, int Place), Slot> slots = [];
    public OldTransferWords(IEnumerable<(Guid AccountId, bool MoneyIn, string Text, int Times)> descriptions)
    {
        foreach (var (account, moneyIn, text, times) in descriptions)
        {
            var (shape, numbers) = Read(text);
            for (var i = 0; i < numbers.Count; i++)
            {
                var key = (account, moneyIn, shape, i);
                if (!slots.TryGetValue(key, out var slot)) slots[key] = slot = new();
                slot.Times[numbers[i]] = slot.Times.GetValueOrDefault(numbers[i]) + times;
                slot.All += times;
            }
        }
    }
    public const char Reference = '#';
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
    [GeneratedRegex(@"(?<mask>(?:[Xx]{1,}|\*+|\.{2,}|#+)[\s-]*)?[0-9]+")]
    private static partial Regex Number();

    // 25/12/2026, 25-12-26, 25/12, 2026-12-25, 25 DEC 2026, 25DEC, 08:15, 8:15:02. Not "12 JANE", nor unit 3 of "3/14 SMITH ST".
    private const string Day = "(?:0?[1-9]|[12][0-9]|3[01])", Month = "(?:0?[1-9]|1[0-2])", Time = "(?:[01]?[0-9]|2[0-3]):[0-5][0-9](?::[0-5][0-9])?";
    private const string MonthName = "(?:JAN(?:UARY)?|FEB(?:RUARY)?|MAR(?:CH)?|APR(?:IL)?|MAY|JUNE?|JULY?|AUG(?:UST)?|SEPT?(?:EMBER)?|OCT(?:OBER)?|NOV(?:EMBER)?|DEC(?:EMBER)?)(?![A-Z])";

    [GeneratedRegex("(?<![0-9/])(?:[0-9]{4}-" + Month + "-" + Day + "|" + Day + "([/.-])" + Month + @"\1(?:[0-9]{4}|[0-9]{2})|" + Day + "/" + Month + "|" + Time + "|" + Day + "[ -]?" + MonthName + "(?:[ -]?(?:20)?[0-9]{2})?)(?![0-9/])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Moment();
}
