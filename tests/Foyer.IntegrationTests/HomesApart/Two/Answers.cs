using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Foyer.IntegrationTests.HomesApart;

/// <param name="Text">All of it that can be read, with where it leads.</param>
public sealed record Answer(HttpStatusCode Code, string Text, string Kind)
{
    public bool IsFine => (int)Code is >= 200 and < 400;
}

/// <summary>Asks, and reads two answers against each other.</summary>
public static partial class Answers
{
    public static async Task<Answer> AskAsync(HttpClient client, HttpRequestMessage request, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        HttpResponseMessage sent;
        try
        {
            sent = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new(HttpStatusCode.GatewayTimeout, "It never answered.", "");
        }

        using var answer = sent;
        var kind = answer.Content.Headers.ContentType?.MediaType ?? "";
        string text;
        if (kind == "text/event-stream")
        {
            // It doesn't end by itself: what it says first is enough here, as what comes later is the hubs' (HubsTests).
            using var moment = CancellationTokenSource.CreateLinkedTokenSource(ct);
            moment.CancelAfter(TimeSpan.FromSeconds(request.RequestUri!.ToString().EndsWith("/mcp", StringComparison.Ordinal) ? 60 : 1));
            var said = new StringBuilder();
            try
            {
                using var reader = new StreamReader(await answer.Content.ReadAsStreamAsync(moment.Token));
                while (await reader.ReadLineAsync(moment.Token) is { } line) said.AppendLine(line);
            }
            catch (OperationCanceledException) { }

            text = said.ToString();
        }
        else text = Read(await answer.Content.ReadAsByteArrayAsync(limit.Token));

        return new(answer.StatusCode, text + "\n" + answer.Headers.Location + "\n" + answer.Content.Headers.ContentDisposition, kind);
    }

    /// <summary>A workbook or a copy to take along is packed: what's in it is taken out, or a word of theirs would go unseen.</summary>
    private static string Read(byte[] bytes)
    {
        if (bytes is not [(byte)'P', (byte)'K', ..]) return Encoding.UTF8.GetString(bytes);
        using var packed = new ZipArchive(new MemoryStream(bytes));
        var said = new StringBuilder();
        foreach (var entry in packed.Entries)
        {
            using var inside = entry.Open();
            using var copy = new MemoryStream();
            inside.CopyTo(copy);
            said.AppendLine(entry.FullName).AppendLine(Read(copy.ToArray()));
        }

        return said.ToString();
    }

    /// <summary>Without what's another each time it's asked: tokens, the moment, and how long it took.</summary>
    public static string Steady(string text) => Passing().Replace(text, "~");

    public static bool IsAlike(Answer one, Answer other) => one.Code == other.Code && Both(one, other) is var (a, b) && (a == b || InAnyOrder(a) == InAnyOrder(b));

    /// <summary>Two at the same minute come in whichever order the database has them, which is another in a copy.</summary>
    private static string InAnyOrder(string text) => string.Join('\n', Regex.Split(text, "[][<>,{}]|\\\\u0022").Order(StringComparer.Ordinal));

    /// <summary>What's left to compare. An id that only one of them has was made for the answer, as a form's is, or is in a row that the other hasn't: then there's more that differs than the id.</summary>
    private static (string One, string Other) Both(Answer one, Answer other)
    {
        var (a, b) = (Steady(Theirs.Alike(one.Text)), Steady(Theirs.Alike(other.Text)));
        var both = Theirs.Id().Matches(a).Select(m => m.Value).ToHashSet();
        both.IntersectWith(Theirs.Id().Matches(b).Select(m => m.Value));
        return (Theirs.Id().Replace(a, Only), Theirs.Id().Replace(b, Only));

        string Only(Match m) => both.Contains(m.Value) ? m.Value : "~";
    }

    /// <summary>Where two answers part.</summary>
    public static string Parting(Answer one, Answer other)
    {
        if (one.Code != other.Code) return $"{(int)one.Code} {Cut(one.Text, 0)} and {(int)other.Code} {Cut(other.Text, 0)}";
        var (a, b) = Both(one, other);
        var at = a.Zip(b).TakeWhile(c => c.First == c.Second).Count();
        return $"{(int)one.Code} …{Cut(a, at)}… and …{Cut(b, at)}…";
    }

    private static string Cut(string text, int at) => Regex.Replace(text[Math.Max(0, at - 60)..Math.Min(text.Length, at + 140)], "\\s+", " ");

    [GeneratedRegex("""CfDJ8[\w-]+|nonce-?[="'\w+/]+|[0-9a-f]{2}-[0-9a-f]{32}-[0-9a-f]{16}-[0-9a-f]{2}|\d{4}-\d\d-\d\dT\d\d:\d\d[\d:.]*(Z|\+\d\d:?\d\d)?|(?<=//(localhost|127\.0\.0\.1):)\d+|(?<=name="version" value=")\d+|(?<="version":"?)\d+|(?<="revision":")\d+|(?<=\\u0022revision\\u0022: ?\\u0022)\d+|(?<![\d.])(1[78]\d{11}(\d{3})?|6[34]\d{15,16})(?!\d)|(?<="publicKey":")[^"]+|(?<=data-(key|left)=")[^"]+|(?<="requestId":")[^"]+|(?<=ETag: )\S+""")]
    private static partial Regex Passing();
}
