using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Xml;

namespace Prospera.Server.Imports.Parsing;

/// <summary>
/// Reads an OFX statement, in the older SGML form (where values have no closing tag) or XML. Both become the same series of
/// opened, valued and closed elements, so they give the same rows.
/// </summary>
public static class OfxParser
{
    private const int MaxTagLength = 64;
    private const int MaxDepth = 64;

    public static ParsedFile Parse(byte[] content)
    {
        var text = ImportText.Decode(content);
        var statement = new Statement();
        if (text.AsSpan().TrimStart().StartsWith("<?xml", StringComparison.OrdinalIgnoreCase)) ReadXml(text.TrimStart(), LinesBefore(text), statement);
        else ReadSgml(text, statement);
        return statement.Finish();
    }

    private static int LinesBefore(string text) => text.AsSpan(0, text.Length - text.AsSpan().TrimStart().Length).Count('\n');

    private static void ReadXml(string text, int linesBefore, Statement statement)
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
            var lines = (IXmlLineInfo)reader;
            var value = new StringBuilder();
            while (reader.Read())
            {
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                        if (reader.Depth > MaxDepth) throw ImportText.Unrecognised();
                        value.Clear();
                        statement.Open(reader.LocalName.ToUpperInvariant(), lines.LineNumber + linesBefore);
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
        var line = 1;
        var at = 0;
        string? open = null;
        var valueFrom = 0;
        while (at < text.Length)
        {
            if (text[at] == '\n') line++;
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
                statement.Open(open, line);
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

    private sealed class Statement
    {
        private readonly List<ParsedRow> rows = [];
        private readonly List<ProblemRow> problems = [];
        private readonly HashSet<string> accountsWithRows = new(StringComparer.Ordinal);
        private readonly List<(string Account, string? Amount, string? AsOf)> balances = [];
        private readonly Dictionary<string, string> fields = new(StringComparer.Ordinal);
        private string account = "";
        private string? section; // STMTTRN, LEDGERBAL or an account's details, while inside one
        private int sectionLine;
        private bool isOfx;

        public void Open(string tag, int line)
        {
            if (tag == "OFX") isOfx = true;
            if (tag is not ("STMTTRN" or "LEDGERBAL" or "AVAILBAL" or "BANKACCTFROM" or "CCACCTFROM")) return;
            EndSection();
            if (tag == "STMTTRN" && rows.Count + problems.Count >= ImportText.MaxRows) throw ImportText.TooManyRows();
            section = tag;
            sectionLine = line;
        }

        public void Value(string tag, string value)
        {
            // The first wins: a payee's or other account's details come nested after a transaction's own.
            if (section is not null && tag is "DTPOSTED" or "TRNAMT" or "FITID" or "NAME" or "MEMO" or "BALAMT" or "DTASOF" or "ACCTID") fields.TryAdd(tag, value);
        }

        public void Close(string tag)
        {
            if (tag == section || tag == "BANKTRANLIST") EndSection();
        }

        public ParsedFile Finish()
        {
            EndSection();
            if (!isOfx) throw ImportText.Unrecognised();
            if (rows.Count + problems.Count == 0) throw ImportText.NoRows();
            if (accountsWithRows.Count > 1) throw new ImportFileException("The file has more than one account. Export each account to its own file.");

            var own = balances.Where(b => accountsWithRows.Contains(b.Account)).Distinct().ToList();
            if (own.Count != 1 || own[0].Amount is not { } amount || MoneyText.Read(amount, out var closing) is not null) return new ParsedFile(rows, problems, null, null);
            return new ParsedFile(rows, problems, closing, Opening(closing, Date(own[0].AsOf)));
        }

        private long? Opening(long closing, DateOnly? asOf)
        {
            // Without every transaction, or with some from after the balance, the sum would be wrong.
            if (problems.Count > 0 || asOf < rows.Max(r => r.Date)) return null;
            var opening = rows.Aggregate((Int128)closing, (left, row) => left - row.AmountCents);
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
                    balances.Add((account, fields.GetValueOrDefault("BALAMT"), fields.GetValueOrDefault("DTASOF")));
                    break;
                case "BANKACCTFROM" or "CCACCTFROM":
                    account = fields.GetValueOrDefault("ACCTID")?.Trim() ?? "";
                    break;
            }

            section = null;
            fields.Clear();
        }

        private void AddTransaction()
        {
            accountsWithRows.Add(account);
            long cents = 0;
            string? description = null;
            var date = Date(fields.GetValueOrDefault("DTPOSTED"));
            var problem = date is null ? ImportText.DateProblem
                : !fields.TryGetValue("TRNAMT", out var amount) ? "There is no amount."
                : MoneyText.Read(amount, out cents);
            if (problem is null && (description = ImportText.Description(fields.GetValueOrDefault("NAME"), fields.GetValueOrDefault("MEMO"))) is null)
            {
                problem = ImportText.DescriptionProblem;
            }

            if (problem is not null) problems.Add(new ProblemRow(sectionLine, problem));
            else rows.Add(new ParsedRow(sectionLine, date!.Value, cents, description!, BankId(fields.GetValueOrDefault("FITID"))));
        }
    }
}
