using System.Globalization;
using Prospera.Server.Auth;

namespace Prospera.Server.Data;

/// <summary>The kinds of record a change can be to.</summary>
internal static class RecordTypes
{
    public const string Person = "person";
    /// <summary>An account, including its recorded values and what the forecast needs to know about it.</summary>
    public const string Account = "account";
    /// <summary>A transaction added by hand.</summary>
    public const string Transaction = "transaction";
    public const string Rule = "rule";
    /// <summary>A category an assistant added or changed.</summary>
    public const string Category = "category";
    /// <summary>
    /// Two linked transactions, by the id they share. Marking one transaction as a transfer is a change to a "transaction".
    /// </summary>
    public const string Transfer = "transfer";
    public const string Import = "import";
    /// <summary>What the forecast assumes.</summary>
    public const string Assumptions = "assumptions";
    /// <summary>A recurring item, including the corrections to its dates.</summary>
    public const string Recurring = "recurring_item";
    /// <summary>A what-if scenario, including its changes.</summary>
    public const string Scenario = "scenario";
    public const string Budget = "budget";
    /// <summary>An envelope, including its weekly amounts.</summary>
    public const string Envelope = "envelope";
    /// <summary>Money moved between envelopes.</summary>
    public const string Move = "envelope_move";
    public const string Goal = "goal";
    /// <summary>A person's agreement to AI assistants, by the person's id.</summary>
    public const string Assistant = "assistant";
    /// <summary>A security, including the prices entered for it and its splits.</summary>
    public const string Security = "security";
    /// <summary>Something that happened to a holding.</summary>
    public const string HoldingEntry = "holding_entry";
    /// <summary>A broker's report brought in or taken out, for all that came with it.</summary>
    public const string ShareReport = "share_report";
    /// <summary>A connection that brings payments from banks, including which account is which there.</summary>
    public const string BankFeed = "bank_feed";
}

/// <summary>A field's value as the change record keeps it.</summary>
internal readonly record struct RecordedField(string Field, string? Value)
{
    public static RecordedField Cents(string field, long? value) => new(field, value?.ToString(CultureInfo.InvariantCulture));

    public static RecordedField Date(string field, DateOnly? value) => new(field, value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    /// <summary>Basis points as a percentage: 625 as 6.25%, -1500 as -15%.</summary>
    public static RecordedField Percent(string field, int? basisPoints) =>
        new(field, basisPoints is { } bp ? $"{(bp / 100m).ToString("0.##", CultureInfo.InvariantCulture)}%" : null);
}

/// <summary>
/// A field that changed. Values are whole cents when the field's name ends in <c>_cents</c>, yyyy-MM-dd for a date, otherwise
/// text to show; null when there is none.
/// </summary>
public sealed record FieldChange(string Field, string? Old, string? New)
{
    /// <summary>
    /// What differs between two descriptions of a record with the same fields in the same order. An empty one stands for a
    /// record that isn't there: before it is created, or after it is deleted.
    /// </summary>
    internal static IReadOnlyList<FieldChange> Between(IReadOnlyList<RecordedField> before, IReadOnlyList<RecordedField> after) =>
        [.. Enumerable.Range(0, Math.Max(before.Count, after.Count))
            .Select(i => new FieldChange(
                (i < after.Count ? after[i] : before[i]).Field,
                i < before.Count ? before[i].Value : null,
                i < after.Count ? after[i].Value : null))
            .Where(c => c.Old != c.New)];
}

/// <summary>
/// Writes the change record. A change is added to the request's <see cref="ProsperaDbContext"/>, so it is saved with what it
/// describes or not at all. The caller must be known first, from <see cref="CurrentPerson"/>. A change by someone's assistant is
/// that person's, and names the assistant in a last field of its own.
/// </summary>
public sealed class ChangeRecorder(ProsperaDbContext db, CurrentPerson current, TimeProvider clock, IConfiguration configuration)
{
    /// <summary>The field with the name people know the assistant by.</summary>
    public const string AssistantField = "assistant";

    public void Record(string recordType, Guid recordId, string action, IEnumerable<FieldChange> fields)
    {
        var (personId, name) = current.Author ?? throw new InvalidOperationException("Ask CurrentPerson who is calling before recording a change.");
        // Its name is Foyer's setting, the one people were shown when they let it in.
        if (current.Assistant is { } assistant) fields = [.. fields, new(AssistantField, null, configuration[$"Auth:Assistants:{assistant}"] ?? assistant)];
        db.Changes.Add(new ChangeEntity
        {
            At = clock.GetUtcNow(),
            PersonId = personId,
            PersonName = name,
            RecordType = recordType,
            RecordId = recordId,
            Action = action,
            Fields = [.. fields.Select((f, i) => new ChangedFieldEntity { Position = i, Field = f.Field, Old = f.Old, New = f.New })],
        });
    }
}
