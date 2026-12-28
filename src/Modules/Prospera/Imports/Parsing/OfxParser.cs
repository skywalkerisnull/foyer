using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using Prospera.Contracts.V1;

namespace Prospera.Server.Imports.Parsing;

/// <summary>
/// Reads an OFX statement, in the older SGML form (where values have no closing tag) or XML. Both become the same series of
/// opened, valued and closed elements, so they give the same rows.
/// </summary>
public static class OfxParser
{
    private const int MaxTagLength = 64;
    private const int MaxDepth = 64;

    /// <summary>The first account's rows.</summary>
    public static ParsedFile Parse(byte[] content) => ParseAll(content)[0];

    /// <summary>One file for each account with rows, in the order their first rows come.</summary>
    public static IReadOnlyList<ParsedFile> ParseAll(byte[] content, ImportLimits? limits = null)
    {
        limits ??= ImportLimits.Widest;
        var text = ImportText.Decode(content, limits);
        var statement = new Statement(limits);
        if (text.AsSpan().TrimStart().StartsWith("<?xml", StringComparison.OrdinalIgnoreCase)) ReadXml(text.TrimStart(), statement);
        else ReadSgml(text, statement);
        return statement.Finish();
    }

    private static void ReadXml(string text, Statement statement)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            IgnoreWhitespace = true,
        };
        try
        {
            using var reader = XmlReader.Create(new StringReader(text), settings);
            var value = new StringBuilder();
            while (reader.Read())
            {
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                        if (reader.Depth > MaxDepth) throw ImportText.Unrecognised();
                        value.Clear();
                        statement.Open(reader.LocalName.ToUpperInvariant());
                        if (reader.IsEmptyElement) statement.Close(reader.LocalName.ToUpperInvariant());
                        break;
                    case XmlNodeType.Text or XmlNodeType.CDATA:
                        value.Append(reader.Value);
                        break;
                    case XmlNodeType.EndElement:
                        var name = reader.LocalName.ToUpperInvariant();
                        if (value.Length > 0) statement.Value(name, value.ToString());
                        value.Clear();
                        statement.Close(name);
                        break;
                }
            }
        }
        catch (XmlException)
        {
            // Its message can quote the file, so it isn't passed on.
            throw new ImportFileException("The file isn't valid OFX.");
        }
    }

    private static void ReadSgml(string text, Statement statement)
    {
        var at = 0;
        string? open = null;
        var valueFrom = 0;
        while (at < text.Length)
        {
            if (text[at] != '<' || !TryReadTag(text, at, out var tag))
            {
                at++;
                continue;
            }

            EndValue(at);
            at += tag.Length + 2;
            if (tag[0] == '/')
            {
                open = null;
                statement.Close(tag[1..].ToUpperInvariant());
            }
            else
            {
                open = tag.ToUpperInvariant();
                valueFrom = at;
                statement.Open(open);
            }
        }

        EndValue(text.Length);

        void EndValue(int end)
        {
            if (open is null) return;
            var value = text.AsSpan(valueFrom, end - valueFrom).Trim();
            if (value.Length > 0) statement.Value(open, WebUtility.HtmlDecode(value.ToString()));
        }
    }

    /// <summary>The name between the brackets, with its slash. A stray "&lt;" in a description isn't a tag.</summary>
    private static bool TryReadTag(string text, int at, out string tag)
    {
        tag = "";
        var ahead = text.AsSpan(at + 1, Math.Min(MaxTagLength, text.Length - at - 1));
        var end = ahead.IndexOf('>');
        if (end < 1) return false;
        var name = ahead[..end];
        var letters = name[0] == '/' ? name[1..] : name;
        if (letters.Length == 0 || !char.IsAsciiLetter(letters[0])) return false;
        foreach (var c in letters)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-')) return false;
        }

        tag = name.ToString();
        return true;
    }

    /// <summary>The bank's id is only compared, never shown, so where it may hold an account number its hash does as well.</summary>
    private static string? BankId(string? id)
    {
        id = id?.Trim();
        if (string.IsNullOrEmpty(id)) return null;
        var plain = id.Length <= 255 && !id.Any(char.IsControl) && AccountNumberReducer.Reduce(id) == id;
        return plain ? id : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id)));
    }

    /// <summary>YYYYMMDD, then perhaps a time and zone. The date is taken as the bank wrote it.</summary>
    private static DateOnly? Date(string? text)
    {
        var value = text.AsSpan().Trim();
        return value.Length >= 8 && DateOnly.TryParseExact(value[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
    }

    /// <summary>One account's part of the statement.</summary>
    private sealed class Part(string key)
    {
        public string Key { get; } = key;
        public List<ParsedRow> Rows { get; } = [];
        public List<ProblemRow> Problems { get; } = [];
        public List<(string? Amount, string? AsOf)> Balances { get; } = [];
        public HashSet<string> PeriodEnds { get; } = new(StringComparer.Ordinal);
        public DateOnly? LastDate { get; set; } // of any transaction, also one that is a problem
        public string? Number { get; init; }
        public string? BankId { get; init; }
        public AccountKind? Kind { get; init; }
    }

    private sealed class Statement(ImportLimits limits)
    {
        private readonly List<Part> parts = [];
        private readonly Dictionary<string, string> fields = new(StringComparer.Ordinal);
        private Part current = new("|");
        private int count;
        private string? section; // STMTTRN, LEDGERBAL or an account's details, while inside one
        private string? bankName;
        private bool isOfx;
        private bool inTransactionList;
        private bool inAmountCurrency; // CURRENCY: what the amount is in, unlike ORIGCURRENCY, what it was before the bank converted it
        private string? currency; // the statement's own, when it isn't ours
        private bool hasRows;

        public void Open(string tag)
        {
            if (tag == "OFX") isOfx = true;
            if (tag == "BANKTRANLIST") inTransactionList = true;
            if (tag is "STMTRS" or "CCSTMTRS") (currency, hasRows) = (null, false);
            if (tag is "CURRENCY" or "ORIGCURRENCY") inAmountCurrency = tag == "CURRENCY";
            if (tag is not ("STMTTRN" or "LEDGERBAL" or "AVAILBAL" or "BANKACCTFROM" or "CCACCTFROM")) return;
            EndSection();
            if (tag == "STMTTRN" && count >= limits.Rows) throw ImportText.TooManyRows(limits);
            section = tag;
        }

        public void Value(string tag, string value)
        {
            if (section is null && inTransactionList && tag == "DTEND") current.PeriodEnds.Add(value);
            if (section is null && tag == "ORG") bankName ??= value;
            if (tag == "CURDEF")
            {
                currency ??= FileCurrency.Other(value);
                if (hasRows) RequireOurs();
            }

            if (section == "STMTTRN" && inAmountCurrency && tag == "CURSYM") fields.TryAdd(tag, value);
            // The first wins: a payee's or other account's details come nested after a transaction's own.
            if (section is not null && tag is "DTPOSTED" or "TRNAMT" or "FITID" or "NAME" or "MEMO" or "BALAMT" or "DTASOF" or "ACCTID" or "BANKID" or "ACCTTYPE")
            {
                fields.TryAdd(tag, value);
            }
        }

        public void Close(string tag)
        {
            if (tag == section || tag == "BANKTRANLIST") EndSection();
            if (tag == "BANKTRANLIST") inTransactionList = false;
            if (tag == "CURRENCY") inAmountCurrency = false;
        }

        public IReadOnlyList<ParsedFile> Finish()
        {
            EndSection();
            if (!isOfx) throw ImportText.Unrecognised();
            if (count == 0) throw ImportText.NoRows();
            return [.. parts.Where(p => p.Rows.Count + p.Problems.Count > 0).Select(File)];
        }

        private ParsedFile File(Part part)
        {
            var own = part.Balances.Distinct().ToList();
            long? closing = null;
            if (own.Count == 1 && IsForThisPeriod(part, Date(own[0].AsOf)) && own[0].Amount is { } amount && MoneyText.Read(amount, out var cents) is null) closing = cents;
            // In Australia the bank's id is the BSB. A longer or shorter one isn't, and is left aside.
            var account = FileAccount.Of(part.Number, part.BankId, bank: bankName, kind: part.Kind);
            return new ParsedFile(part.Rows, part.Problems, closing, closing is { } c ? Opening(part, c) : null) { Account = account };
        }

        /// <summary>
        /// Whether a balance on this date is the one after the account's last transaction. Banks may give today's balance on an
        /// older period, where what happened in between isn't in the file: past the period's end nobody can tell.
        /// </summary>
        private static bool IsForThisPeriod(Part part, DateOnly? asOf)
        {
            if (asOf is null || asOf < part.LastDate) return false;
            var end = part.PeriodEnds.Count == 0 ? null : part.PeriodEnds.Min(e => Date(e));
            return end is null ? asOf == part.LastDate : asOf <= end;
        }

        private static long? Opening(Part part, long closing)
        {
            // Without every transaction the sum would be wrong.
            if (part.Problems.Count > 0) return null;
            var opening = part.Rows.Aggregate((Int128)closing, (left, row) => left - row.AmountCents);
            return opening >= long.MinValue && opening <= long.MaxValue ? (long)opening : null;
        }

        private void EndSection()
        {
            switch (section)
            {
                case "STMTTRN":
                    AddTransaction();
                    break;
                case "LEDGERBAL":
                    current.Balances.Add((fields.GetValueOrDefault("BALAMT"), fields.GetValueOrDefault("DTASOF")));
                    break;
                case "BANKACCTFROM" or "CCACCTFROM":
                    Turn(section == "CCACCTFROM");
                    break;
            }

            section = null;
            inAmountCurrency = false;
            fields.Clear();
        }

        /// <summary>To the account named: its part, or a new one.</summary>
        private void Turn(bool isCard)
        {
            var number = fields.GetValueOrDefault("ACCTID")?.Trim() ?? "";
            var bankId = fields.GetValueOrDefault("BANKID")?.Trim();
            var key = $"{bankId}|{number}";
            if (parts.Find(p => p.Key == key) is { } known)
            {
                current = known;
                return;
            }

            current = new Part(key)
            {
                Number = number,
                BankId = bankId,
                Kind = isCard ? AccountKind.CreditCard : fields.GetValueOrDefault("ACCTTYPE")?.Trim().ToUpperInvariant() switch
                {
                    "CHECKING" => AccountKind.Transaction,
                    "SAVINGS" or "MONEYMRKT" => AccountKind.Savings,
                    "CREDITLINE" => AccountKind.OtherLoan,
                    _ => null,
                },
            };
        }

        /// <summary>Refuses the whole file: leaving an account's rows out would be easy to miss.</summary>
        private void RequireOurs()
        {
            if (currency is not null) throw FileCurrency.Refused(currency);
        }

        private void AddTransaction()
        {
            hasRows = true;
            RequireOurs();
            // An account is one of the file's once it has a row.
            if (current.Rows.Count + current.Problems.Count == 0)
            {
                if (parts.Count >= limits.Accounts) throw ImportText.TooManyAccounts(limits);
                parts.Add(current);
            }

            long cents = 0;
            string? description = null;
            var date = Date(fields.GetValueOrDefault("DTPOSTED"));
            if (current.LastDate is null || date > current.LastDate) current.LastDate = date;
            // A file can be one line long, so its place is what tells a transaction from the others.
            var number = ++count;
            var problem = date is null ? ImportText.DateProblem
                : !fields.TryGetValue("TRNAMT", out var amount) ? "There is no amount."
                : FileCurrency.Other(fields.GetValueOrDefault("CURSYM")) is { } other ? FileCurrency.Problem(other)
                : MoneyText.Read(amount, out cents);
            if (problem is null && (description = ImportText.Description(fields.GetValueOrDefault("NAME"), fields.GetValueOrDefault("MEMO"))) is null)
            {
                problem = ImportText.DescriptionProblem;
            }

            if (problem is not null) current.Problems.Add(new ProblemRow(number, problem));
            else current.Rows.Add(new ParsedRow(number, date!.Value, cents, description!, BankId(fields.GetValueOrDefault("FITID"))));
        }
    }
}
