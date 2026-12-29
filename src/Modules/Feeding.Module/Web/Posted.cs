using System.Globalization;
using Microsoft.AspNetCore.Http;

namespace Feeding.Module.Web;

/// <summary>What a form holds, as text, so that a mistake is shown back exactly as it was typed.</summary>
public sealed class Posted(IReadOnlyDictionary<string, string> values)
{
    public static Posted From(IFormCollection form) => new(form.ToDictionary(f => f.Key, f => IsSet(f.Key) ? Text(Split(f.Value.ToString())) : f.Value.ToString().ReplaceLineEndings("\n")));

    /// <summary>Which form it was; empty for one not sent yet.</summary>
    public string Form => this["_handler"];
    public string this[string field] => values.TryGetValue(field, out var value) ? value : "";
    public Posted With(string field, string value) => new(new Dictionary<string, string>(values) { [field] = value });

    /// <summary>What the form was opened with goes along with it, so that what wasn't touched can be told from what was.</summary>
    public Posted Opened() => With("opened", System.Text.Json.JsonSerializer.Serialize(values));

    /// <summary>As it was opened. Nothing, if that didn't come back as it was sent.</summary>
    public Posted Before()
    {
        try
        {
            return new(System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(this["opened"] is { Length: > 0 } was ? was : "{}") ?? []);
        }
        catch (System.Text.Json.JsonException)
        {
            return new(new Dictionary<string, string>());
        }
    }

    /// <summary>The same changes, made to the record as it is now.</summary>
    public Posted Onto(Posted now)
    {
        var (before, fields) = (Before(), new Dictionary<string, string>(values));
        // A box that isn't ticked isn't sent, which is the same as one that wasn't when it was opened.
        foreach (var field in before.Fields.Where(f => this[f] == before[f])) fields[field] = now[field];
        // Of several, what was added here is added and what was taken away is taken away.
        foreach (var field in before.Fields.Concat(Fields).Where(IsSet).Distinct()) fields[field] = Text(now.Ids(field).Except(before.Ids(field).Except(Ids(field))).Concat(Ids(field).Except(before.Ids(field))));
        // A box there wasn't then, for something added since.
        foreach (var field in now.Fields.Where(f => !before.Has(f) && !Has(f))) fields[field] = now[field];
        (fields["seen"], fields["opened"]) = (now["seen"], now["opened"]);
        return new(fields);
    }

    /// <summary>From a page opened before a box was renamed and asked for something else: what was typed there, and what it was opened with, as the new one has it.</summary>
    public Posted Renamed(string was, string now, Func<string, string> as_)
    {
        if (!Has(was) || Has(now)) return this;
        var fields = new Dictionary<string, string>(values) { [now] = as_(this[was]) };
        fields.Remove(was);
        if (Before() is var before && before.Has(was)) fields["opened"] = System.Text.Json.JsonSerializer.Serialize(before.Renamed(was, now, as_).values);
        return new(fields);
    }

    private readonly IReadOnlyDictionary<string, string> values = values;
    private IEnumerable<string> Fields => values.Keys;

    /// <summary>All that was entered, as it's sent, but for what every form has (LogShell).</summary>
    public IEnumerable<(string Field, string Value)> Typed => values.Where(v => v.Key is not ("_handler" or "__RequestVerificationToken" or "seen" or "opened" or "client_id" or CurrentBaby.Field)).Select(v => (v.Key, v.Value));
    public bool Has(string field) => values.ContainsKey(field);

    /// <summary>
    /// Whether the page had this box at all. One opened before a deploy that added it hadn't, and that isn't a no: ask before a missing answer changes
    /// anything in a box that's newer than its form. A tick box that's empty isn't sent, so the form has a hidden field beside it to say that it was there.
    /// </summary>
    public bool Asked(string field, string? marker = null) => Has(field) || marker is not null && Has(marker);

    /// <summary>Boxes of one name, any number of them ticked. In order, so that the same ones are always the same words.</summary>
    public IReadOnlyList<int> Ids(string field) => Split(this[field]);
    public static string Text(IEnumerable<int> ids) => string.Join(',', ids.Distinct().Order().Select(id => id.ToString(CultureInfo.InvariantCulture)));
    private static bool IsSet(string field) => field.EndsWith("_ids", StringComparison.Ordinal);
    private static List<int> Split(string text) => [.. text.Split(',').Select(one => int.TryParse(one, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0).Where(id => id > 0)];

    /// <summary>The boxes for foods that aren't in the list, and whether each is an allergen.</summary>
    public static readonly IReadOnlyList<(string Food, string Allergen)> NewOnes = [("new_food", "new_allergen"), .. Enumerable.Range(2, 11).Select(n => ($"new_food_{n}", $"new_allergen_{n}"))];
    public IEnumerable<Feeding.Contracts.V1.NewFood> NewFoods() => NewOnes.Where(n => this[n.Food].Trim().Length > 0).Select(n => new Feeding.Contracts.V1.NewFood { Name = this[n.Food].Trim(), Allergen = Ticked(n.Allergen) });

    public bool Ticked(string field) => this[field] == "true";

    public int? Number(string field, Dictionary<string, string> errors)
    {
        var text = this[field].Trim();
        if (text.Length == 0) return null;
        if (int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)) return n;
        errors[field] = "Enter a whole number.";
        return null;
    }

    /// <summary>With a point or a comma, and its unit or not: "7.8", "7,8", "7.8 kg".</summary>
    public double? Figure(string field, string unit, Dictionary<string, string> errors)
    {
        var text = this[field].Trim();
        if (text.EndsWith(unit, StringComparison.OrdinalIgnoreCase)) text = text[..^unit.Length].TrimEnd();
        if (text.Length == 0) return null;
        if (double.TryParse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n)) return n;
        errors[field] = $"Enter a number of {unit}.";
        return null;
    }

    public int Choice(string field) => int.TryParse(this[field], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
}
