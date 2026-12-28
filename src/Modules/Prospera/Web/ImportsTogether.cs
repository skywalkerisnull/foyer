using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Primitives;
using Prospera.Contracts.V1;
using Prospera.Server.Accounts;
using Prospera.Server.Imports;

namespace Prospera.Server.Web;

/// <summary>
/// The page for several drafts: it sends what the files don't say, which gives every draft its account at once, then confirms each draft by itself, as
/// its own page would. Whatever a person has to look at stays a draft.
/// </summary>
internal static class ImportsTogether
{
    public const string Address = "/prospera/import/together";
    /// <summary>In <c>into_…</c>: an account that isn't here yet.</summary>
    public const string New = "new";
    /// <summary>In <c>into_…</c>, before a draft's id: the same account as that one's.</summary>
    public const string SameAs = "same:";
    /// <summary>In <c>category_…</c>: leave its transactions unsorted.</summary>
    public const string Unsorted = "none";

    /// <summary>The page with these files only.</summary>
    public static string AddressOf(IEnumerable<string> files) => Address + QueryOf(files);

    private static QueryString QueryOf(IEnumerable<string> files) => QueryString.Create(files.Select(f => KeyValuePair.Create<string, string?>("files", f)));

    /// <summary>What an account's fields are called by: its first draft.</summary>
    public static string Key(ImportPlanAccount account) => ImportAnswers.Key(account);

    /// <summary>Whether the page asks which account this is: it isn't known, and something of it can be imported.</summary>
    public static bool Asks(ImportPlanAccount account) => ImportAnswers.IsAsked(account);

    /// <summary>
    /// The others that are asked about too, by their place, which this one could be the same account as: every one, but for two that both give a full
    /// number and not the same.
    /// </summary>
    public static IEnumerable<int> OthersThan(GetImportPlanResponse plan, int at) => plan.Accounts.Index()
        .Where(o => o.Index != at && Asks(o.Item) && (!(plan.Accounts[at].HasNumber && o.Item.HasNumber) || plan.Accounts[at].MayBe.Contains(o.Index))).Select(o => o.Index);

    /// <summary>
    /// Whether nothing here or on the page could be the same account, so that the page may take it for a new one by itself: a full number that nothing shares, and
    /// neither an account that could have it nor a file that doesn't say.
    /// </summary>
    /// <param name="plan">The plan.</param>
    /// <param name="at">The account's place in it.</param>
    /// <param name="open">The household's accounts that can take a file.</param>
    public static bool IsSurelyNew(GetImportPlanResponse plan, int at, IEnumerable<Account> open)
    {
        var account = plan.Accounts[at];
        return account.HasNumber && account.MostlyInAccountId.Length == 0 && account.MayBe.Count == 0 && !OthersThan(plan, at).Any()
            && open.All(a => a.LastFour.Length > 0 && a.LastFour != account.FileAccount.LastFour);
    }

    /// <summary>The kinds a file's account can be, whose balance comes from transactions.</summary>
    public static IEnumerable<AccountKind> Kinds => AccountText.Kinds.Where(k => k.Sources().Contains(BalanceSource.Transactions));

    /// <summary>What the file says, or what its latest balance suggests: a large debt is a home loan, a small one a card. The one rule for every new account from a file.</summary>
    public static AccountKind Guess(AccountKind said, long? balanceCents) =>
        said != AccountKind.Unspecified ? said : balanceCents is not < 0 ? AccountKind.Transaction : balanceCents <= -LargeDebtCents ? AccountKind.Mortgage : AccountKind.CreditCard;

    private const long LargeDebtCents = 5_000_000;

    public static void MapTogether(this IEndpointRouteBuilder app)
    {
        app.MapForm(Address + "/confirm", Address, ConfirmAsync);
        app.MapForm("/prospera/import/{id:guid}/undo-all", "/prospera/import/{id:guid}", UndoAsync);
    }

    /// <summary>Remembers what the form's words mean. One without an answer stays without.</summary>
    public static async Task RememberWordsAsync(IFormCollection form, ProsperaApiClient api, CancellationToken ct)
    {
        if (Words(form) is { Count: > 0 } words) await api.SetBankCategoriesAsync(new() { Choices = { words } }, ct);
    }

    private static List<BankCategoryChoice> Words(IFormCollection form)
    {
        var words = new List<BankCategoryChoice>();
        for (var i = 0; form.TryGetValue($"word_{i}", out var word); i++)
        {
            var chosen = form[$"category_{i}"].ToString();
            if (chosen.Length > 0) words.Add(new() { Name = word.ToString(), CategoryId = chosen == Unsorted ? "" : chosen });
        }

        return words;
    }

    /// <summary>What was chosen for a word on a form that comes back, wherever the word was on it; null when it wasn't there.</summary>
    public static string? ChosenFor(IFormCollection form, string word)
    {
        for (var i = 0; form.TryGetValue($"word_{i}", out var name); i++)
        {
            if (name == word) return form[$"category_{i}"].ToString();
        }

        return null;
    }

    /// <summary>The imports confirmed together with this one, the first first; only itself when there were none.</summary>
    public static IReadOnlyList<Import> Batch(Import import, IReadOnlyList<Import> newestFirst) =>
        import.BatchId.Length == 0 ? [import] : [.. newestFirst.Where(i => i.BatchId == import.BatchId).Reverse()];

    private static async Task<IResult> ConfirmAsync([FromForm] string? plan, HttpContext context, IFormCollection form, ProsperaApiClient api, CancellationToken ct)
    {
        var files = form["files"].OfType<string>().Distinct().ToList();
        // Whatever comes of it, the page comes back with the files that are ticked now.
        context.Request.QueryString = QueryOf(files);
        if (files.Count == 0) throw Refuse("Tick at least one file.");
        if (!files.ToHashSet().SetEquals(form["planned"].OfType<string>())) throw Refuse("You changed which files to include, so these are the figures with the ones you chose. Nothing is saved yet: check them, then import.");

        var shown = await api.GetImportPlanAsync(files, ct);
        if (shown.PlanToken != plan) throw new ApiStaleException("The files, or their accounts, changed.");
        if (!CanImport(shown)) throw Refuse("Each of these files waits for you. Check them one at a time.");

        var request = new PrepareImportsRequest { ImportIds = { files }, PlanToken = plan, BankCategories = { Words(form) } };
        await ReadAnswersAsync(shown, form, request, api, ct);
        PrepareImportsResponse prepared;
        try
        {
            prepared = await api.PrepareImportsAsync(request, ct);
        }
        catch (ApiValidationException ex)
        {
            // Said beside the account's own fields.
            throw new ApiValidationException(ex.Message, ex.Fields.GroupBy(f => FieldOf(f.Key, request)).ToDictionary(f => f.Key, f => f.First().Value));
        }

        string? first = null;
        foreach (var account in prepared.Ready)
        {
            foreach (var file in account.Files.Where(f => f.Hold == ImportHold.Unspecified))
            {
                var saved = await SaveAsync(file, account.AccountId, api, ct);
                // The figures of those after it were worked out with it, so they wait too.
                if (saved is null) break;
                first ??= saved.Id;
            }
        }

        return Results.Redirect(first is null ? AddressOf(files) : $"/prospera/import/{first}");

        static ApiValidationException Refuse(string message) => new(message, new Dictionary<string, string>());
    }

    /// <summary>Whether any of it can be imported as it stands.</summary>
    public static bool CanImport(GetImportPlanResponse plan) => plan.Accounts.Any(a => a.Files.Any(f => f.Hold == ImportHold.Unspecified));

    /// <summary>The page's name for one of PrepareImports' fields: <c>answers[1].owners</c> is <c>owners_…</c> of the second answer's account.</summary>
    internal static string FieldOf(string field, PrepareImportsRequest request)
    {
        if (!field.StartsWith("answers[", StringComparison.Ordinal) || field.Split(['[', ']', '.'], StringSplitOptions.RemoveEmptyEntries) is not [_, var at, var name, ..]
            || !int.TryParse(at, NumberStyles.None, CultureInfo.InvariantCulture, out var index) || index >= request.Answers.Count) return field;
        return $"{name switch { "kind" or "owners" => name, "account_id" => "into", "latest_balance_cents" or "opening_balance_cents" => "latest", _ => "name" }}_{request.Answers[index].ImportId}";
    }

    /// <summary>What was answered for each account the page asks about. Everything that is missing is said at once.</summary>
    private static async Task ReadAnswersAsync(GetImportPlanResponse shown, IFormCollection form, PrepareImportsRequest request, ProsperaApiClient api, CancellationToken ct)
    {
        var errors = new Dictionary<string, string>();
        var people = await api.ListPeopleAsync(ct);
        foreach (var account in shown.Accounts.Where(Asks))
        {
            var key = Key(account);
            var into = form[$"into_{key}"].ToString();
            var answer = new ImportAccountAnswer { ImportId = key };
            if (into == New) answer.NewAccount = Read(account, form, people, errors);
            else if (into.StartsWith(SameAs, StringComparison.Ordinal)) answer.SameAs = into[SameAs.Length..];
            else if (Guid.TryParse(into, out _)) answer.AccountId = into;
            else errors[$"into_{key}"] = "Say which account this is.";
            request.Answers.Add(answer);
        }

        if (errors.Count > 0) throw new ApiValidationException(string.Join(' ', errors.Values), errors);
    }

    internal static NewImportAccount Read(ImportPlanAccount from, IFormCollection form, IReadOnlyList<Person> people, Dictionary<string, string> errors)
    {
        var key = Key(from);
        var account = new NewImportAccount { Name = form[$"name_{key}"].ToString().Trim() };
        if (account.Name.Length == 0) errors[$"name_{key}"] = "Give the account a name.";
        if (Enum.TryParse<AccountKind>(form[$"kind_{key}"], out var kind) && Kinds.Contains(kind)) account.Kind = kind;
        else errors[$"kind_{key}"] = "Choose what kind of account it is.";

        if (!from.OpeningKnown)
        {
            // Read as every other balance of an account is: what is owed, with or without a minus.
            var fields = new Dictionary<string, StringValues> { ["balance"] = form[$"latest_{key}"] };
            if (form.ContainsKey($"credit_{key}")) fields[AccountFormReader.InCredit] = "true";
            var typed = new AccountFormReader(new FormCollection(fields));
            if (typed.Balance("balance", account.Kind.IsDebt(), required: true) is { } latest) account.LatestBalanceCents = latest;
            try
            {
                typed.ThrowIfInvalid();
            }
            catch (ApiValidationException ex)
            {
                errors[$"latest_{key}"] = ex.Message;
            }
        }

        // Never filled in: whose an account is, no file says.
        var owners = form[$"owners_{key}"].ToString();
        if (owners == AccountFormReader.EqualShares && people.Count > 0) account.Owners.Add(people.Select(p => new AccountOwner { PersonId = p.Id, BasisPoints = OwnershipShares.Whole / people.Count }));
        else if (owners.Length > 0 && owners != AccountFormReader.EqualShares) account.Owners.Add(new AccountOwner { PersonId = owners, BasisPoints = OwnershipShares.Whole });
        else errors[$"owners_{key}"] = $"Say whose {(account.Name.Length == 0 ? "this account" : account.Name)} is.";
        return account;
    }

    /// <summary>Confirms one draft, if it would do exactly what the page said; otherwise it stays, and null is returned.</summary>
    private static async Task<Import?> SaveAsync(ImportPlanFile file, string accountId, ProsperaApiClient api, CancellationToken ct)
    {
        try
        {
            var preview = await api.GetImportPreviewAsync(file.Import.Id, ct);
            var opening = file.NewOpening is null ? (long?)null : (await api.GetAccountAsync(accountId, ct)).OpeningBalanceCents;
            if (preview.Import.AccountId != accountId || !Agrees(file, preview, opening)) return null;
            // One whose rows are all here already is confirmed as well: the account then knows that this file has them too.
            var request = new ConfirmImportRequest { Id = file.Import.Id, Version = preview.Import.Version, PlanToken = preview.PlanToken, NewOpening = file.NewOpening };
            if (file.Repeats == ImportRepeats.Separate) request.IncludeLines.Add(preview.Rows.Where(r => r.State == ImportRowState.PossibleDuplicate).Select(r => r.Line));
            return await api.ConfirmImportAsync(request, ct);
        }
        catch (Exception ex) when (ex is ApiValidationException or ApiPreconditionException or ApiStaleException or ApiNotFoundException)
        {
            // It is still a draft, and its own page says why.
            return null;
        }
    }

    /// <summary>Whether confirming a draft does what the plan says: the same rows, the same money in and out, and no change to later balances.</summary>
    /// <param name="openingCents">What the account opens with now, for a file that would move it.</param>
    internal static bool Agrees(ImportPlanFile file, ImportPreview preview, long? openingCents = null)
    {
        var saved = preview.Rows.Where(r => r.State == ImportRowState.New || (r.State == ImportRowState.PossibleDuplicate && file.Repeats == ImportRepeats.Separate)).ToList();
        if (preview.Mismatch.Length > 0 || preview.Counts.Problems > 0 || preview.Counts.PossibleDuplicates != file.PossibleDuplicates || saved.Count != file.NewRows
            || saved.Where(r => r.AmountCents > 0).Sum(r => r.AmountCents) != file.MoneyInCents || -saved.Where(r => r.AmountCents < 0).Sum(r => r.AmountCents) != file.MoneyOutCents) return false;
        if (saved.Count == 0) return true;
        // That the balance comes out is the plan's to say, from all the files together.
        if (file.NewOpening is null) return preview.RowsBeforeOpening == 0;
        // One that the file by itself suggests, or that with its rows comes to exactly what the account opens with now.
        return file.NewOpening.Equals(preview.SuggestedOpening) ? preview is not { HasSuggestedOpeningShiftCents: true, SuggestedOpeningShiftCents: not 0 }
            : openingCents is { } present && file.NewOpening.BalanceCents + saved.Sum(r => r.AmountCents) == present;
    }

    private static async Task<IResult> UndoAsync(Guid id, [FromForm] string? shown, HttpContext context, ProsperaApiClient api, CancellationToken ct)
    {
        var one = (await api.ListImportsAsync(ct: ct)).FirstOrDefault(i => i.Id == id.ToString()) ?? throw new ApiNotFoundException();
        if (one.BatchId.Length > 0) await api.UndoImportsAsync(new() { BatchId = one.BatchId, BatchToken = shown ?? "" }, ct);
        else if (ImportBatch.Token([one]) != shown) throw new ApiStaleException("What it holds changed.");
        // Imported by itself, so it is removed as its own page would.
        else await api.UndoImportAsync(one.Id, (await api.GetImportAsync(one.Id, ct)).PlanToken, ct: ct);
        context.Say("Files removed");
        // An account takes its removed files with it, so the page to go back to may be gone.
        return Results.Redirect((await api.ListImportsAsync(ct: ct)).Any(i => i.Id == one.Id) ? $"/prospera/import/{id}" : "/prospera/import");
    }
}
