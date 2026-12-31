using Prospera.Server.Assistant;
using Prospera.Server.Categories;
using Prospera.Server.Data;
using System.Globalization;
using Prospera.Contracts.V1;
using Prospera.Server.Loans;
using Prospera.Server.Savings;

namespace Prospera.Server.Web;

/// <summary>One changed field in words. <paramref name="Old"/> or <paramref name="New"/> is null when there was or is none.</summary>
internal sealed record ChangeLine(string Label, string? Old, string? New);

/// <summary>A change in plain words, to follow the name of who made it.</summary>
/// <param name="Text">"changed the name of Everyday from X to Y". It names whatever was changed.</param>
/// <param name="Lines">What the text leaves out.</param>
internal sealed record ChangeSentence(string Text, IReadOnlyList<ChangeLine> Lines);

/// <summary>
/// Says what the change record's codes mean. A type, action or field this doesn't know is still described in ordinary words,
/// never by its code.
/// </summary>
internal static class ChangeText
{
    /// <param name="change">The change.</param>
    /// <param name="names">What accounts and people are called, by id.</param>
    public static ChangeSentence Describe(Change change, IReadOnlyDictionary<string, string> names)
    {
        if (change.Fields.FirstOrDefault(f => f.Field == ChangeRecorder.AssistantField) is not { } by) return DescribeOwn(change, names);
        var own = change.Clone();
        own.Fields.Remove(by);
        var said = DescribeOwn(own, names);
        return said with { Text = $"{said.Text}, through the AI assistant {by.NewValue}" };
    }

    private static ChangeSentence DescribeOwn(Change change, IReadOnlyDictionary<string, string> names)
    {
        // A field may be there more than once: the first is the one meant.
        var fields = change.Fields.GroupBy(f => f.Field).ToDictionary(g => g.Key, g => g.First());
        return change.RecordType switch
        {
            "account" => Account(change, fields, names),
            "person" => Person(change, fields, names),
            "transaction" => Transaction(change, fields),
            "rule" => Rule(change, fields),
            "category" => change.Action == "created" ? new($"added the category {Value(fields, "name")}", Lines(change, "name")) : Changed(change, "a category"),
            // One that went straight through has the one account.
            "transfer" when fields.ContainsKey("account") => new(change.Action == "unlinked" ? Value(fields, "by") is not null ? "had Prospera count money again that it had zeroed out" : "said that money didn't go straight through an account after all"
                : Value(fields, "by") is null ? "zeroed out money that went straight through an account" : "had Prospera zero out money that went straight through an account", Lines(change, "by")),
            "transfer" => new(change.Action == "unlinked" ? "unlinked a transfer"
                : Value(fields, "by") is null ? "linked a transfer" : "had Prospera link a transfer", Lines(change, "by")),
            "import" or "share_report" => Import(change, fields),
            "recurring_item" => Recurring(change, fields, names),
            "scenario" => Scenario(change, fields),
            "goal" => Goal(change, fields),
            "bank_feed" => BankFeed(change, fields),
            "security" => Security(change, fields),
            "holding_entry" => HoldingEntry(change, fields),
            "budget" => Budget(change, fields),
            "envelope" => Envelope(change, fields),
            "envelope_move" => Move(change, fields),
            "assistant" => change.Action == "allowed"
                ? new("allowed AI assistants to read their figures and the joint ones" + (Value(fields, AssistantGrpcService.MayChange) is null ? "" : ", to add and rename categories, and to add rules")
                    + (Value(fields, "until_date") is { } until ? $" until {Show("until_date", until)}" : ""), [])
                : change.Action == "stopped_by_unlinking"
                    ? new($"stopped AI assistants from reading what is {Value(fields, "person") ?? "someone"}'s, by unlinking that sign-in", [])
                : new("stopped AI assistants from reading their figures", []),
            "assumptions" => change.Action == "reset" ? new("put the forecast's assumptions back to their defaults", Lines(change)) : Changed(change, "the forecast"),
            _ => new("made a change", Lines(change)),
        };
    }

    private static ChangeSentence Account(Change change, Dictionary<string, ChangedField> fields, IReadOnlyDictionary<string, string> names)
    {
        var name = Value(fields, "name") ?? names.GetValueOrDefault(change.RecordId, "an account since deleted");
        switch (change.Action)
        {
            case "created" or "deleted":
                // An account that goes by its values has no opening balance, though the record keeps a zero.
                var kept = change.Fields.Where(f => f.Field != "name"
                    && (Value(fields, "source") is not (nameof(BalanceSource.Values) or nameof(BalanceSource.Holdings)) || f.Field is not ("opening_date" or "opening_balance_cents")));
                return new($"{(change.Action == "created" ? "added" : "deleted")} the account {name}", [.. kept.Select(Line)]);
            case "closed":
                return new(Value(fields, "closed_on") is { } day ? $"closed {name} on {Show("closed_on", day)}" : $"closed {name}", []);
            case "usual_for":
                return UsualFor(name, fields);
            case "reopened":
                // A loan that lost offset accounts while it was closed. There is a field for each loan that took some.
                var without = change.Fields.Where(f => f.Field == "without_offset").Select(f => f.NewValue).ToList();
                return new(without.Count == 0 ? $"reopened {name}" : $"reopened {name} without its offset account {string.Join(" and ", without)}", []);
            case "offset_moved" when Value(fields, "offset_accounts") is { } offset && Value(fields, "moved_to") is { } loan:
                return new($"moved the offset account {offset} from {name}, which is closed, to {loan}", []);
            case "offset_returned" when Value(fields, "offset_accounts") is { } offset && Value(fields, "moved_from") is { } loan:
                return new($"gave the offset account {offset} back to {name}, which is closed, from {loan}", []);
            case "value_recorded" when fields.TryGetValue("amount_cents", out var amount) && Value(fields, "date") is { } date:
                var (now, on) = (Show("amount_cents", amount.NewValue), Show("date", date));
                return new(amount.HasOldValue
                    ? $"changed the balance recorded for {name} on {on} from {Show("amount_cents", amount.OldValue)} to {now}"
                    : $"recorded a balance of {now} for {name} on {on}", []);
            case "value_deleted" when Value(fields, "amount_cents") is { } removed && Value(fields, "date") is { } date:
                return new($"removed the balance of {Show("amount_cents", removed)} recorded for {name} on {Show("date", date)}", []);
            case "reconcile_started" or "reconciled" or "reconcile_discarded" or "reconcile_undone" when Value(fields, "date") is { } statement:
                var closing = Show("date", statement);
                return new(change.Action switch
                {
                    "reconciled" => $"reconciled {name} to {closing}",
                    "reconcile_started" => $"started reconciling {name} to {closing}",
                    "reconcile_discarded" => $"discarded the reconciliation of {name} to {closing}",
                    _ => $"undid the reconciliation of {name} to {closing}",
                }, Lines(change, "date"));
            case "suggestion_dismissed":
                // A transfer's key is about the other account's id, which says nothing to a person.
                return new(Value(fields, "key") is { } key && !(key.Split(' ') is ["TRANSFER", var other, ..] && Guid.TryParse(other, out _))
                    ? $"said {key} in {name} isn't recurring" : $"said a transaction in {name} isn't recurring", []);
            case "terms_changed":
                return new($"changed the forecast terms of {name}", Lines(change));
            case LoanNotesGrpcService.Used:
                return new($"took what the bank's notes give for {name}", NotedLines(change));
            case LoanNotesGrpcService.Undone:
                return new($"put back the rates and offset accounts {name} had before the bank's notes were used", NotedLines(change));
            case LoanNotesGrpcService.Dismissed:
                return new($"chose not to be offered the rates in the bank's notes for {name}", []);
            case PaidRatesGrpcService.Used:
                return new($"took the rate {name} has paid for the forecast", PaidLines(change));
            case PaidRatesGrpcService.Undone:
                return new($"put back the rate the forecast had for {name}", PaidLines(change));
            case PaidRatesGrpcService.Dismissed when fields.ContainsKey(PaidRatesGrpcService.StillPaid):
                return new($"said that the interest {name} is still paid is right", []);
            case PaidRatesGrpcService.Dismissed:
                return new($"chose to keep the forecast's rate for {name} as it is", []);
            case "terms_removed":
                return new($"removed the forecast terms of {name}", Lines(change));
            case "rental_changed":
                return new($"changed the rental details of {name}", Lines(change));
            case "rental_removed":
                return new($"removed the rental details of {name}", Lines(change));
            case "changed" when fields.Count == 1 && fields.TryGetValue(PaidRatesGrpcService.NoInterest, out var none):
                return new(none.HasNewValue ? $"said that {name} is paid no interest" : $"said that {name} is paid interest", []);
            case "changed" when fields.Count == 1 && fields.TryGetValue("in_budget", out var inBudget):
                return new(inBudget.NewValue == "Yes" ? $"put {name} in its owners' budget" : $"took {name} out of the budgets", []);
            default:
                return fields.ContainsKey("name") && fields.Count == 1 ? Renamed(change.Fields[0], "an account's name") : Changed(change, name);
        }
    }

    private static ChangeSentence Person(Change change, Dictionary<string, ChangedField> fields, IReadOnlyDictionary<string, string> names)
    {
        var name = Value(fields, "display_name") ?? names.GetValueOrDefault(change.RecordId, "someone since deleted");
        var self = change.PersonId == change.RecordId;
        return change.Action switch
        {
            "created" => new(self ? "joined the household" : $"added {name} to the household", []),
            "deleted" => new($"deleted {name}", []),
            "linked" => new(self ? "signed in for the first time" : $"linked a sign-in to {name}", []),
            "unlinked" => new(self ? "unlinked their own sign-in" : $"unlinked {name}'s sign-in", []),
            _ => fields.ContainsKey("display_name") && fields.Count == 1 ? Renamed(change.Fields[0], "a person's name") : Changed(change, name),
        };
    }

    private static ChangeSentence Transaction(Change change, Dictionary<string, ChangedField> fields)
    {
        var account = Value(fields, "account");
        return change.Action switch
        {
            "created" => new(account is null ? "added a transaction" : $"added a transaction to {account}", Lines(change, "account")),
            "deleted" => new(account is null ? "deleted a transaction" : $"deleted a transaction from {account}", Lines(change, "account")),
            "marked" when Value(fields, "transfer_account") is { } other && Value(fields, "by") is not null =>
                new($"had Prospera mark a transaction as a transfer to or from {other}", Value(fields, "reason") is { } why ? [new("Why", null, why)] : []),
            "marked" when Value(fields, "transfer_account") is { } other => new($"marked a transaction as a transfer to or from {other}", []),
            "category_cleared" when fields.GetValueOrDefault("category")?.OldValue is { } was => new($"took the category {Sorted(was, fields.GetValueOrDefault(MoneyBackKinds.Field)?.OldValue)} off a transaction, which became a transfer", []),
            "category_restored" when Value(fields, "category") is { } back => new($"gave a transaction that is no longer a transfer its category {Sorted(back, Value(fields, MoneyBackKinds.Field))} back", []),
            "unlinked" when Value(fields, "transfer_account") is { } other => new($"said a transaction isn't a transfer to or from {other} after all", []),
            "settled" => new((Value(fields, "by") is null ? "said which " : "had Prospera find which ") + $"{Purchases(fields)} a card payment{Of(fields)} was for",
                Value(fields, "reason") is { } because ? [new("Why", null, because)] : []),
            "settled_none" => new($"said a card payment{Of(fields)} wasn't for particular purchases", []),
            "settling_undone" => new($"took back what a card payment{Of(fields)} was for", []),
            "for" => new(Value(fields, "for") is { } budget ? $"said a purchase was for {Whom(budget)}" : "let a purchase go by its category and account again", []),
            "answered" => new(Value(fields, "answer") switch
            {
                "one-off" => "said a payment was a one-off",
                { } again => $"said a payment {again}",
                null => "took back whether a payment will happen again",
            }, []),
            _ => Changed(change, "a transaction"),
        };

        static string Sorted(string category, string? back) => string.IsNullOrEmpty(back) ? category : $"{category}, a {back.ToLowerInvariant()},";
        static string Purchases(Dictionary<string, ChangedField> f) => Value(f, "count") is { } count ? count == "1" ? "purchase" : $"{count} purchases" : "purchases";
        static string Of(Dictionary<string, ChangedField> f) => f.TryGetValue("amount_cents", out var cents) ? $" of {Show("amount_cents", cents.NewValue)}" : "";
    }

    private static ChangeSentence UsualFor(string what, Dictionary<string, ChangedField> fields) =>
        new(Value(fields, "for") is { } budget ? $"said {what} is usually for {Whom(budget)}" : $"said {what} is for whoever owns the account", []);

    private static string Whom(string budget) => budget == SharingText.Household ? "the household" : budget;

    private static ChangeSentence Import(Change change, Dictionary<string, ChangedField> fields)
    {
        var (file, account) = (Value(fields, "file_name") ?? "a file", Value(fields, "account") ?? "an account");
        if (change.Action == Transactions.PaymentLinker.EarlierChanged)
        {
            var count = Value(fields, "count") ?? "0";
            return new($"changed how {count} earlier {(count == "1" ? "transaction counts" : "transactions count")} with an import into {account}, from {Show("date", Value(fields, "date") ?? "")} on", []);
        }

        return new(change.Action switch
        {
            "confirmed" => $"imported {file} into {account}",
            "undone" => $"removed the import of {file} from {account}",
            _ => $"changed the import of {file} into {account}",
        }, [.. change.Fields.Where(f => f.Field is not ("file_name" or "account")).Select(Line)]);
    }

    private static ChangeSentence Rule(Change change, Dictionary<string, ChangedField> fields) => change.Action switch
    {
        "created" => new("added a rule", Lines(change)),
        "deleted" => new("deleted a rule", Lines(change)),
        "moved" when fields.TryGetValue("position", out var place) => new($"moved a rule from place {place.OldValue} to place {place.NewValue}", []),
        _ => Changed(change, "a rule"),
    };

    private static ChangeSentence Recurring(Change change, Dictionary<string, ChangedField> fields, IReadOnlyDictionary<string, string> names)
    {
        var name = Value(fields, "name") ?? names.GetValueOrDefault(change.RecordId, "a recurring item since deleted");
        var on = Value(fields, "due") is { } due ? $" due on {Show("due", due)}" : "";
        return change.Action switch
        {
            "created" => new($"added {name} to bills and income", Lines(change, "name")),
            "deleted" => new($"deleted {name} from bills and income", Lines(change, "name")),
            "skipped" => new($"skipped {name}{on}", []),
            "matched" => new($"chose the transaction that paid {name}{on}", []),
            "cleared" => new($"undid the choice made about {name}{on}", []),
            "pay_changed" => new($"changed the pay details of {name}", Lines(change)),
            "pay_removed" => new($"removed the pay details of {name}", Lines(change)),
            _ => fields.ContainsKey("name") && fields.Count == 1 ? Renamed(change.Fields[0], "a recurring item's name") : Changed(change, name),
        };
    }

    private static ChangeSentence Budget(Change change, Dictionary<string, ChangedField> fields)
    {
        switch (change.Action)
        {
            case "sharing" when fields.TryGetValue("shared_from", out var from):
                return new(from.NewValue is null || !from.HasNewValue ? "turned shared spending off" : from.HasOldValue ? $"changed when shared spending starts to {Show("start_week", from.NewValue)}" : $"turned shared spending on from {Show("start_week", from.NewValue)}", []);
            case "owed" when fields.TryGetValue("owed_opening_cents", out var owed):
                return new($"changed what {Value(fields, "by") ?? "the household"} owed {Value(fields, "name")} when shared spending started from {Show("amount_cents", owed.OldValue)} to {Show("amount_cents", owed.NewValue)}", []);
            case "week_starts" when fields.TryGetValue("week_starts", out var day):
                return new($"changed the day budget weeks start on from {day.OldValue} to {day.NewValue}", []);
            case "usual_for":
                return UsualFor(Value(fields, "name") ?? "a category", fields);
        }

        var what = BudgetText.Budget(Value(fields, "name"));
        return fields.TryGetValue("start_week", out var start)
            ? new($"changed when {what} starts from {Show("start_week", start.OldValue)} to {Show("start_week", start.NewValue)}", [])
            : new($"changed {what}", Lines(change, "name"));
    }

    private static ChangeSentence Goal(Change change, Dictionary<string, ChangedField> fields)
    {
        var name = $"the goal {Value(fields, "goal") ?? Value(fields, "name") ?? "since deleted"}";
        IReadOnlyList<ChangeLine> figures = [.. change.Fields.Where(f => f.Field is not "goal").Select(Line)];
        return change.Action switch
        {
            "created" => new($"added {name}", Lines(change, "name")),
            "deleted" => new($"deleted {name}", Lines(change, "name")),
            "moved" => new($"moved {name}", figures),
            _ => new($"changed {name}", figures),
        };
    }

    private static ChangeSentence BankFeed(Change change, Dictionary<string, ChangedField> fields)
    {
        var name = $"the bank feed {Value(fields, "name") ?? "since removed"}";
        var account = fields.GetValueOrDefault("account");
        return change.Action switch
        {
            "created" => new($"added {name}", Lines(change, "name")),
            "deleted" => new($"removed {name}", Lines(change, "name")),
            "key_changed" => new($"typed another key for {name}", []),
            "paused" => new($"paused {name}", []),
            "resumed" => new($"went on with {name}", []),
            "matched" => new($"had {account?.NewValue ?? "an account"} fetched through {name}", []),
            "left_out" => new(account?.OldValue is { } was ? $"stopped {was} being fetched through {name}" : $"left out an account of {name}", []),
            "restarted" => new($"had {account?.NewValue ?? "an account"} fetched through {name} again", []),
            "brought_back" => new($"brought back a payment that was left out of {account?.NewValue ?? "an account"}", []),
            _ => new($"changed {name}", Lines(change, "name")),
        };
    }

    private static ChangeSentence Security(Change change, Dictionary<string, ChangedField> fields)
    {
        var name = Value(fields, "security") ?? Value(fields, "code") ?? "a holding";
        var on = Value(fields, "date") is { } date ? $" on {Show("date", date)}" : "";
        IReadOnlyList<ChangeLine> figures = [.. change.Fields.Where(f => f.Field != "security").Select(Line)];
        return change.Action switch
        {
            "created" => new($"added {name} to what can be held", Lines(change, "code")),
            "deleted" => new($"deleted {name}", Lines(change, "code")),
            "price_recorded" when fields.TryGetValue("price", out var price) => new(price.HasOldValue
                ? $"changed the price of {name}{on} from {price.OldValue} to {price.NewValue}" : $"entered a price of {price.NewValue} for {name}{on}", []),
            "price_deleted" => new($"removed the price of {Value(fields, "price")} for {name}{on}", []),
            "split_recorded" => new($"entered a split of {name}{on}: {Value(fields, "split")}", []),
            "split_deleted" => new($"removed the split of {name}{on}: {Value(fields, "split")}", []),
            _ => new($"changed {name}", figures),
        };
    }

    private static ChangeSentence HoldingEntry(Change change, Dictionary<string, ChangedField> fields)
    {
        var (security, account) = (Value(fields, "security") ?? "a holding", Value(fields, "account") ?? "an account");
        var what = Enum.TryParse<HoldingEntryKind>(Value(fields, "entry_kind"), out var kind) ? ShareText.Noun(kind) : "an entry";
        // Which one it is stays the same, and is in the words.
        IReadOnlyList<ChangeLine> about = [.. change.Fields.Where(f => f.Field is not ("security" or "account" or "entry_kind")).Select(Line)];
        return new($"{change.Action switch { "created" => "added", "deleted" => "deleted", _ => "changed" }} {what} of {security} in {account}", about);
    }

    private static ChangeSentence Scenario(Change change, Dictionary<string, ChangedField> fields)
    {
        var name = $"the what-if {Value(fields, "scenario") ?? Value(fields, "name") ?? "since deleted"}";
        // The first two say which change it is. The rest are its figures.
        IReadOnlyList<ChangeLine> about = [.. change.Fields.Where(f => f.Field is not ("scenario" or "change" or "position")).Select(Line)];
        var what = Value(fields, "change") is { } summary ? $"\u201c{summary}\u201d" : "a change";
        return change.Action switch
        {
            "created" => new($"added {name}", Lines(change, "name")),
            "deleted" => new($"deleted {name}", Lines(change, "name")),
            "copied" => new($"copied the what-if {Value(fields, "copied_from")} as {Value(fields, "name")}", []),
            "change_added" => new($"added {what} to {name}", about),
            "change_changed" => new($"changed {what} in {name}", about),
            "change_removed" => new($"removed {what} from {name}", about),
            "change_moved" when fields.TryGetValue("position", out var place) => new($"moved {what} in {name} from place {place.OldValue} to place {place.NewValue}", []),
            _ => new($"changed {name}", about),
        };
    }

    private static ChangeSentence Envelope(Change change, Dictionary<string, ChangedField> fields)
    {
        var name = Value(fields, "name") is { } known ? $"the envelope {known}" : "an envelope";
        // Where it sits among the others says nothing about a new one.
        IReadOnlyList<ChangeLine> about = [.. change.Fields.Where(f => f.Field is not ("name" or "budget" or "position")).Select(Line)];
        switch (change.Action)
        {
            case "created":
                return new($"added {name} to {BudgetText.Budget(Value(fields, "budget"))}", about);
            case "amount_set" when fields.TryGetValue("weekly_cents", out var weekly) && Value(fields, "from_week") is { } week:
                return new($"changed {name} from {Show("weekly_cents", weekly.OldValue)} to {Show("weekly_cents", weekly.NewValue)} a week, from {Show("from_week", week)}", []);
            case "archived":
                return new(Value(fields, "archived_from") is { } stop ? $"stopped {name} from {Show("archived_from", stop)}" : $"stopped {name}", []);
            case "restored":
                return new($"brought back {name}", []);
            default:
                // The name is there with nothing changed about it, to say which envelope it is.
                var changed = change.Fields.Where(f => f.OldValue != f.NewValue || f.HasOldValue != f.HasNewValue).ToList();
                return changed is [{ Field: "name" } renamed] ? Renamed(renamed, "an envelope's name") : new($"changed {name}", [.. changed.Select(Line)]);
        }
    }

    private static ChangeSentence Move(Change change, Dictionary<string, ChangedField> fields)
    {
        var amount = Value(fields, "amount_cents") is { } cents ? Show("amount_cents", cents) : "money";
        var from = Value(fields, "from_envelope") ?? "money not given a job";
        var to = Value(fields, "to_envelope") ?? "money not given a job";
        var move = $"{amount} from {from} to {to}, in {BudgetText.Budget(Value(fields, "budget"))}";
        return new(change.Action == "deleted" ? $"took back a move of {move}" : $"moved {move}",
            [.. change.Fields.Where(f => f.Field is "date" or "note").Select(Line)]);
    }

    private static ChangeSentence Renamed(ChangedField field, string what) => new($"changed {what} from {field.OldValue} to {field.NewValue}", []);

    private static ChangeSentence Changed(Change change, string what)
    {
        if (change.Fields.Count != 1) return new($"changed {what}", Lines(change));
        var (label, old, now) = Line(change.Fields[0]);
        label = char.ToLowerInvariant(label[0]) + label[1..];
        return new((old, now) switch
        {
            (null, _) => $"set the {label} of {what} to {now}",
            (_, null) => $"removed the {label} of {what}, which was {old}",
            _ => $"changed the {label} of {what} from {old} to {now}",
        }, []);
    }

    private static string? Value(Dictionary<string, ChangedField> fields, string name) =>
        !fields.TryGetValue(name, out var field) ? null : field.HasNewValue ? field.NewValue : field.HasOldValue ? field.OldValue : null;

    private static IReadOnlyList<ChangeLine> Lines(Change change, string? except = null) => [.. change.Fields.Where(f => f.Field != except).Select(Line)];

    /// <summary>Without what is only kept to be read back.</summary>
    private static IReadOnlyList<ChangeLine> NotedLines(Change change) =>
        [.. change.Fields.Where(f => f.Field is not (RecordedRates.BankField or RecordedOffsets.BankField or RecordedOffsets.Field or RecordedOffsets.KindsField or RecordedOffsets.TakenField)).Select(Line)];

    /// <summary>Without the rate that was shown, which is only kept to know what somebody has answered.</summary>
    private static IReadOnlyList<ChangeLine> PaidLines(Change change) => [.. change.Fields.Where(f => f.Field != PaidRatesGrpcService.Field).Select(Line)];

    private static ChangeLine Line(ChangedField field) =>
        new(Label(field.Field), field.HasOldValue ? Show(field.Field, field.OldValue) : null, field.HasNewValue ? Show(field.Field, field.NewValue) : null);

    private static string Label(string field) => field switch
    {
        "display_name" => "Name",
        "institution" => "Bank or fund",
        "last_four" => "Last four digits",
        "source" => "Balance source",
        "opening_date" => "Opening date",
        "opening_balance_cents" => "Opening balance",
        PaidRatesGrpcService.NoInterest => "Paid no interest",
        "closed_on" => "Closing date",
        "sign_in" => "Sign-in",
        "amount_cents" => "Amount",
        "target_cents" => "Amount to reach",
        "target_date" => "Reach it by",
        "text" => "Text to look for",
        MoneyBackKinds.Field => "Money back",
        "saved_count" => "Transactions",
        "entry_count" => "Buys, sales and other entries",
        "price_count" => "Prices",
        "security_count" => "New shares or funds",
        "agreed_count" => "Brought in after a closer look",
        "agreed_price_count" => "Prices far from the last, said to be right",
        "agreed_account" => "Another nabtrade account, said to be for",
        "from_account" => "From",
        "to_account" => "To",
        "transfer_account" => "Other account",
        "reason" => "Why",
        "moved_from" => "Offset account taken from the closed loan",
        "term_ends" => "End of the term",
        "first_repayment" => "A repayment date",
        "set_repayment_cents" => "Chosen repayment",
        "set_payment_cents" => "Payment each month",
        "rates" => "Interest rates",
        "rate" => "Interest rate",
        "repayment_type" => "What repayments cover",
        "repayment_frequency" => "How often it is repaid",
        "bonus_paid" => "When the bonus is paid",
        "statement_day" => "Day the statement closes",
        "due_day" => "Day the payment is due",
        "yearly_growth" => "Change in value a year",
        "income_yield" => "Dividends a year",
        "income_paid_to" => "Dividends paid into",
        "inflation" => "Inflation a year",
        "wage_growth" => "Wage growth a year",
        "property_growth" => "Property growth a year",
        "shares_growth" => "Shares growth a year",
        "super_growth" => "Super growth a year",
        "vehicle_growth" => "Vehicle growth a year",
        "tax_settlement" => "When tax is settled",
        "losses_reduce_other_income" => "Losses reduce other income",
        "charge_day" => "Day interest is charged",
        "other_deductions_yearly_cents" => "Other deductions a year",
        "capital_works_yearly_cents" => "Capital works a year",
        "gross_yearly_cents" => "Pay before tax a year",
        "net_per_pay_cents" => "Each pay after tax",
        "sacrifice_per_pay_cents" => "Before-tax super each pay",
        "years" => "Years ahead",
        "frequency" => "How often",
        "varies" => "Amount varies",
        "amount_from" => "New amount from",
        "first_due" => "First due",
        "last_due" => "Last due",
        "match_text" => "Text on the statement",
        "time_zone" => "Time zone",
        "remind" => "Remind us",
        "opening_cents" => "Already set aside",
        "weekly_cents" => "A week",
        "start_week" => "First week",
        "accounts" => "Accounts outside the budgets",
        "position" => "Place in the list",
        "security_kind" => "What it is",
        "exchange" => "Where it trades",
        "no_longer_trades_from" => "Stopped trading on",
        "settles_on" => "Settlement date",
        "cost_cents" => "What they cost",
        "cost_basis" => "How well the cost is known",
        _ => InWords(field),
    };

    /// <summary>"rows_imported" as "Rows imported", for a field without a label of its own.</summary>
    private static string InWords(string field)
    {
        var words = (field.EndsWith("_cents", StringComparison.Ordinal) ? field[..^"_cents".Length] : field).Replace('_', ' ').Trim();
        return words.Length == 0 ? "Detail" : char.ToUpperInvariant(words[0]) + words[1..];
    }

    private static string Show(string field, string value)
    {
        if (field.EndsWith("_cents", StringComparison.Ordinal) && long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var cents)) return MoneyText.Format(cents);
        // Only these hold dates: a name may look like one.
        if ((field is "date" or "settles_on" or "no_longer_trades_from" or "due" or "first_due" or "last_due" or "closed_on" or "term_ends" or "first_repayment" or "interest_only_until" or "fixed_until" or "start_week" or "from_week" or "archived_from" or "amount_from" || field.EndsWith("_date", StringComparison.Ordinal))
            && DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) return DayText.Short(day);
        if (field == "kind" && Enum.TryParse<AccountKind>(value, out var kind)) return AccountText.Name(kind);
        if (field == "security_kind" && Enum.TryParse<SecurityKind>(value, out var what)) return ShareText.Name(what);
        if (field == "source" && Enum.TryParse<BalanceSource>(value, out var source)) return AccountText.Name(source);
        return value;
    }
}
