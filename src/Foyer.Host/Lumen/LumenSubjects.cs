using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Foyer.Contracts.Home.V1;
using Microsoft.AspNetCore.DataProtection;

namespace Foyer.Host.Lumen;

/// <summary>
/// What a question is about (ADR-0022). The words that go to the model are made here, once, from just what the card shows, and sealed: the form carries them back, so what's sent is what was
/// read, not a second look at records that have changed since. Nobody can write one, or send another's.
/// </summary>
internal sealed class LumenSubjects(IDataProtectionProvider keys, TimeProvider clock)
{
    public const int LongestCode = 200;
    private const int Longest = 12_000, Lines = 100, Line = 200, Note = 600, Few = 20, Word = 40;
    public static readonly TimeSpan Lasts = TimeSpan.FromHours(1);
    private readonly IDataProtector protector = keys.CreateProtector("foyer.lumen-subject.v1");

    /// <param name="Label">"Timeline, last 30 days".</param>
    public sealed record Sealed(Guid Person, string Part, string SentTo, string Label, string Text, DateTimeOffset Until);

    public LumenSubject Show(Guid person, string part, string sentTo, LumenSeen seen)
    {
        var shown = new LumenSubject
        {
            Part = part, Label = Plain(seen.Label, 80), Range = Plain(seen.Range, 80), Question = Plain(seen.Question, 300),
            Totals = { seen.Totals.Where(t => t.Amount != 0).Take(Few).Select(t => new LumenTotal { Name = Plain(t.Name, Word), Amount = t.Amount }) },
            Notes = { seen.Notes.Take(Few).Select(n => Plain(n, Note)) },
        };
        var room = Longest - TextOf(shown).Length;
        foreach (var line in seen.Lines.Take(Lines).Select(l => Plain(l, Line)))
        {
            if ((room -= line.Length + 1) < 0) break;
            shown.Lines.Add(line);
        }

        if (shown.Lines.Count < seen.Lines.Count) shown.Notes.Add($"Only the first {shown.Lines.Count} of {seen.Lines.Count} lines are here.");
        shown.Text = TextOf(shown);
        shown.Seal = protector.Protect(JsonSerializer.Serialize(new Sealed(person, part, sentTo, LabelOf(shown), shown.Text, clock.GetUtcNow() + Lasts)));
        return shown;
    }

    /// <summary>Null when it isn't one, isn't theirs, or is too old.</summary>
    public Sealed? Open(Guid person, string seal)
    {
        try
        {
            return JsonSerializer.Deserialize<Sealed>(protector.Unprotect(seal)) is { } said && said.Person == person && said.Until >= clock.GetUtcNow() ? said : null;
        }
        catch (Exception e) when (e is CryptographicException or JsonException or FormatException)
        {
            return null;
        }
    }

    public static string LabelOf(LumenSubject of) => of.Range.Length > 0 ? $"{of.Label}, {of.Range}" : of.Label;

    /// <summary>A question as the model has it. The rules it's given say what these are.</summary>
    public static string With(string question, string? seen) => seen is null ? question : $"{question}\n\nRecords shown with this question:\n{seen}";

    private static string TextOf(LumenSubject of) => string.Join('\n', ((string[])
    [
        LabelOf(of) + ".",
        of.Totals.Count == 0 ? "Nothing recorded." : $"Totals: {string.Join(", ", of.Totals.Select(t => $"{t.Amount.ToString(CultureInfo.InvariantCulture)} {t.Name}"))}.",
        .. of.Notes,
        .. of.Lines,
    ]));

    /// <summary>In one line, so nothing somebody typed can look like a line of Foyer's own.</summary>
    private static string Plain(string text, int most)
    {
        var line = string.Join(' ', LumenText.Clean(text).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length <= most ? line : LumenText.Cut(line, most - 1) + "…";
    }
}
