using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Prospera.Contracts.V1;
using Prospera.Server.Accounts;

namespace Prospera.Server.Web;

/// <summary>
/// The page for several drafts: it answers what the files don't say, then confirms each draft by itself, as its own page would. Whatever a
/// person has to look at stays a draft. Removing them is the ordinary removal of each.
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

    /// <summary>What an account's fields are called by: its first draft.</summary>
    public static string Key(ImportPlanAccount account) => account.Files[0].Import.Id;

    /// <summary>Whether the page asks which account this is: it isn't known, and something of it can be imported.</summary>
    public static bool Asks(ImportPlanAccount account) => account.AccountId.Length == 0 && account.TransactionCount > 0;

    /// <summary>The kinds a file's account can be, whose balance comes from transactions.</summary>
    public static IEnumerable<AccountKind> Kinds => AccountText.Kinds.Where(k => k.Sources().Contains(BalanceSource.Transactions));

    /// <summary>What the file says, or what its balance suggests: a large debt is a home loan, a small one a card.</summary>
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
        var request = new SetBankCategoriesRequest();
        for (var i = 0; form.TryGetValue($"word_{i}", out var word); i++)
        {
            var chosen = form[$"category_{i}"].ToString();
            if (chosen.Length > 0) request.Choices.Add(new BankCategoryChoice { Name = word.ToString(), CategoryId = chosen == Unsorted ? "" : chosen });
        }

        if (request.Choices.Count > 0) await api.SetBankCategoriesAsync(request, ct);
    }

    /// <summary>The imports confirmed together with this one, the first first; only itself when there were none.</summary>
    public static IReadOnlyList<Import> Batch(Import import, IReadOnlyList<Import> newestFirst) =>
        import.BatchId.Length == 0 ? [import] : [.. newestFirst.Where(i => i.BatchId == import.BatchId).Reverse()];

    /// <summary>Changes when removing them all would remove something else.</summary>
    public static string Shown(IEnumerable<Import> batch) => string.Join(';', batch.Where(i => i.State == ImportState.Confirmed)
        .Select(i => string.Create(CultureInfo.InvariantCulture, $"{i.Id}:{i.TransactionCount}:{i.CategorisedCount}:{i.LinkedCount}:{i.ReconciledCount}")));

    private static async Task<IResult> ConfirmAsync([FromForm] string? plan, IFormCollection form, ProsperaApiClient api, CancellationToken ct)
    {
        var shown = await api.GetImportPlanAsync(ct);
        if (shown.PlanToken != plan) throw new ApiStaleException("The files, or their accounts, changed.");

        var accounts = await AccountsAsync(shown, form, api, ct);
        await RememberWordsAsync(form, api, ct);
        var batch = Guid.CreateVersion7().ToString();
        string? first = null;
        foreach (var account in shown.Accounts.Where(a => a.TransactionCount > 0 || a.AccountId.Length > 0))
        {
            var (id, isNew, isShown) = accounts[Key(account)];
            // Its figures were worked out without knowing the account, so it is looked at once more.
            if (!isShown) continue;
            var opening = isNew ? null : account.Opening;
            foreach (var file in account.Files.Where(f => f.Hold == ImportHold.Unspecified))
            {
                var saved = await SaveAsync(file, id, opening, batch, isNew, api, ct);
                if (saved is null) continue;
                first ??= saved.Id;
                if (saved.MovedOpening) opening = null;
            }
        }

        return Results.Redirect(first is null ? Address : $"/prospera/import/{first}");
    }

    /// <summary>
    /// The account each group of drafts goes to, by its key, adding those that are new. All that was typed is read before any is added, and what was
    /// added is taken away when a later one is refused.
    /// </summary>
    private static async Task<Dictionary<string, (string Id, bool IsNew, bool IsShown)>> AccountsAsync(GetImportPlanResponse shown, IFormCollection form, ProsperaApiClient api, CancellationToken ct)
    {
        var found = new Dictionary<string, (string Id, bool IsNew, bool IsShown)>();
        var errors = new Dictionary<string, string>();
        var wanted = new List<(ImportPlanAccount Account, CreateAccountRequest Request)>();
        var people = await api.ListPeopleAsync(ct);
        var same = new List<(ImportPlanAccount Account, string As)>();
        foreach (var account in shown.Accounts)
        {
            var key = Key(account);
            if (!Asks(account))
            {
                found[key] = (account.AccountId, false, true);
                continue;
            }

            var into = form[$"into_{key}"].ToString();
            if (into == New) wanted.Add((account, Read(account, key, form, people, errors)));
            else if (into.StartsWith(SameAs, StringComparison.Ordinal)) same.Add((account, into[SameAs.Length..]));
            else if (Guid.TryParse(into, out _)) found[key] = (into, false, false);
            else errors[$"into_{key}"] = "Say which account this is.";
        }

        foreach (var (account, other) in same.Where(s => wanted.TrueForAll(w => Key(w.Account) != s.As) && !(found.TryGetValue(s.As, out var to) && to.Id.Length > 0)))
        {
            errors[$"into_{Key(account)}"] = "Choose one whose own account is a new one, or is here already.";
        }

        if (errors.Count > 0) throw new ApiValidationException(string.Join(' ', errors.Values), errors);

        var added = new List<string>();
        try
        {
            foreach (var (account, request) in wanted)
            {
                string id;
                try
                {
                    id = (await api.CreateAccountAsync(request, ct)).Id;
                }
                catch (ApiValidationException ex)
                {
                    // Said beside this account's own fields.
                    var key = Key(account);
                    throw new ApiValidationException(ex.Message, ex.Fields.ToDictionary(f => f.Key is "name" or "kind" or "owners" ? $"{f.Key}_{key}" : $"name_{key}", f => f.Value));
                }

                added.Add(id);
                found[Key(account)] = (id, true, true);
            }

            foreach (var (account, other) in same) found[Key(account)] = (found[other].Id, false, false);
            foreach (var account in shown.Accounts.Where(Asks))
            {
                foreach (var file in account.Files)
                {
                    await api.SetImportAccountAsync(new() { Id = file.Import.Id, Version = file.Import.Version, AccountId = found[Key(account)].Id, AcceptMismatch = found[Key(account)].IsNew }, ct);
                }
            }
        }
        catch (Exception ex) when (ex is ApiValidationException or ApiPreconditionException or ApiStaleException or ApiNotFoundException)
        {
            // An account takes its files with it, so one that has a file by now stays.
            var used = (await api.ListImportsAsync(ct: ct)).Select(i => i.AccountId).ToHashSet();
            foreach (var id in added.Where(a => !used.Contains(a))) await api.DeleteAccountAsync(id, ct);
            throw;
        }

        return found;
    }

    private static CreateAccountRequest Read(ImportPlanAccount account, string key, IFormCollection form, IReadOnlyList<Person> people, Dictionary<string, string> errors)
    {
        var request = new CreateAccountRequest
        {
            Name = form[$"name_{key}"].ToString().Trim(), Institution = account.FileAccount.Bank, LastFour = account.FileAccount.LastFour, Source = BalanceSource.Transactions,
            OpeningDate = account.Opening.Date, OpeningBalanceCents = account.Opening.BalanceCents,
        };
        if (request.Name.Length == 0) errors[$"name_{key}"] = "Give the account a name.";
        if (Enum.TryParse<AccountKind>(form[$"kind_{key}"], out var kind) && Kinds.Contains(kind)) request.Kind = kind;
        else errors[$"kind_{key}"] = "Choose what kind of account it is.";

        // Never filled in: whose an account is, no file says.
        var owners = form[$"owners_{key}"].ToString();
        if (owners == AccountFormReader.EqualShares && people.Count > 0) request.Owners.Add(people.Select(p => new AccountOwner { PersonId = p.Id, BasisPoints = OwnershipShares.Whole / people.Count }));
        else if (owners.Length > 0 && owners != AccountFormReader.EqualShares) request.Owners.Add(new AccountOwner { PersonId = owners, BasisPoints = OwnershipShares.Whole });
        else errors[$"owners_{key}"] = $"Say whose {(request.Name.Length == 0 ? "this account" : request.Name)} is.";
        return request;
    }

    /// <summary>Confirms one draft, if it would still do what the page said; otherwise it stays, and null is returned.</summary>
    private static async Task<Import?> SaveAsync(ImportPlanFile file, string accountId, OpeningBalance? opening, string batch, bool isNew, ProsperaApiClient api, CancellationToken ct)
    {
        var id = file.Import.Id;
        try
        {
            var preview = await api.GetImportPreviewAsync(id, ct);
            if (preview.Import.AccountId.Length == 0)
            {
                preview = await api.SetImportAccountAsync(new() { Id = id, Version = preview.Import.Version, AccountId = accountId }, ct);
            }

            var separate = file.Repeats == ImportRepeats.Separate;
            if (preview.Import.AccountId != accountId || preview.Mismatch.Length > 0 || preview.Counts.Problems > 0 || preview.Counts.PossibleDuplicates != file.PossibleDuplicates
                || preview.Counts.NewRows + (separate ? preview.Counts.PossibleDuplicates : 0) != file.NewRows) return null;
            if (file.NewRows == 0)
            {
                // All of it is here already, from the account or from a file before it. One with repeats left out keeps saying which.
                if (file.PossibleDuplicates == 0)
                {
                    await api.DiscardImportAsync(id, ct);
                    return null;
                }
            }

            var request = new ConfirmImportRequest { Id = id, Version = preview.Import.Version, PlanToken = preview.PlanToken, BatchId = batch, MadeAccount = isNew };
            if (separate) request.IncludeLines.Add(preview.Rows.Where(r => r.State == ImportRowState.PossibleDuplicate).Select(r => r.Line));
            if (opening is not null && (preview.FirstImport || new ImportSelection(preview, new ImportChoices(preview.Import.Version)).BeforeOpening > 0)) request.NewOpening = opening;
            return await api.ConfirmImportAsync(request, ct);
        }
        catch (Exception ex) when (ex is ApiValidationException or ApiPreconditionException or ApiStaleException or ApiNotFoundException)
        {
            // It is still a draft, and its own page says why.
            return null;
        }
    }

    private static async Task<IResult> UndoAsync(Guid id, [FromForm] string? shown, HttpContext context, ProsperaApiClient api, CancellationToken ct)
    {
        var all = await api.ListImportsAsync(ct: ct);
        var one = all.FirstOrDefault(i => i.Id == id.ToString()) ?? throw new ApiNotFoundException();
        var batch = Batch(one, all).Where(i => i.State == ImportState.Confirmed).Reverse().ToList();
        if (Shown(Batch(one, all)) != shown) throw new ApiStaleException("What they hold changed.");
        var made = batch.Where(i => i.MadeAccount).Select(i => i.AccountId).ToHashSet();
        var stayed = 0;
        // The last first: each leaves what an earlier one has too, which that one then takes.
        foreach (var import in batch)
        {
            try
            {
                var detail = await api.GetImportAsync(import.Id, ct);
                await api.UndoImportAsync(import.Id, detail.PlanToken, ct: ct);
            }
            catch (Exception ex) when (ex is ApiPreconditionException or ApiStaleException or ApiNotFoundException or ApiValidationException)
            {
                stayed++;
                made.Remove(import.AccountId);
            }
        }

        foreach (var account in made)
        {
            try
            {
                await api.DeleteAccountAsync(account, ct);
            }
            catch (Exception ex) when (ex is ApiPreconditionException or ApiStaleException or ApiNotFoundException)
            {
                // Something else is on it, so it stays. The page names it.
            }
        }

        context.Say(stayed == 0 ? "Files removed" : $"{ImportWords.Count(stayed, "file")} couldn't be removed");
        // An account takes its removed files with it, so the page to go back to may be gone.
        return Results.Redirect((await api.ListImportsAsync(ct: ct)).Any(i => i.Id == one.Id) ? $"/prospera/import/{id}" : "/prospera/import");
    }
}
