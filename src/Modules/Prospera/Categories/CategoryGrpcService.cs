using System.Globalization;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Budgets;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;
using Prospera.Server.Transactions;

namespace Prospera.Server.Categories;

/// <summary>Categories, and the rules that choose them.</summary>
[Authorize(Policy = ProsperaPolicies.Member)]
public sealed class CategoryGrpcService(ProsperaDbContext db, CurrentPerson current, ChangeRecorder changes, RuleQuestion question, AskedCounts asked) : CategoryService.CategoryServiceBase
{
    [AssistantMayRead]
    public override async Task<ListCategoriesResponse> ListCategories(ListCategoriesRequest request, ServerCallContext context)
    {
        var categories = await db.Categories.AsNoTracking().Where(c => request.IncludeArchived || !c.Archived)
            .Select(c => new { Category = c, InUse = db.Transactions.Any(t => t.CategoryId == c.Id) || db.CategoryRules.Any(r => r.CategoryId == c.Id)
                || db.TransactionSplits.Any(s => s.CategoryId == c.Id) || db.RecurringItems.Any(i => i.CategoryId == c.Id) || db.EnvelopeCategories.Any(e => e.CategoryId == c.Id) })
            .ToListAsync(context.CancellationToken);
        return new()
        {
            Categories =
            {
                categories.OrderBy(c => c.Category.Kind).ThenBy(c => c.Category.Group, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(c => c.Category.Name, StringComparer.OrdinalIgnoreCase).Select(c => ToMessage(c.Category, c.InUse)),
            },
        };
    }

    [Authorize(Policy = ProsperaPolicies.Change), AssistantMayChange]
    public override async Task<CreateCategoryResponse> CreateCategory(CreateCategoryRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var category = new CategoryEntity { Id = Guid.CreateVersion7(), Name = "", Group = "" };
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await ApplyAsync(category, request.Name, request.Group, request.Kind, ct);
        db.Categories.Add(category);
        RecordForAssistant(category, "created", []);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Category = ToMessage(category, inUse: false) };
    }

    [Authorize(Policy = ProsperaPolicies.Change), AssistantMayChange]
    public override async Task<UpdateCategoryResponse> UpdateCategory(UpdateCategoryRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var category = await FindAsync(request.Id, request.Version, ct);
        var before = Describe(category);
        await ApplyAsync(category, request.Name, request.Group, request.Kind, ct);
        RecordForAssistant(category, "changed", before);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Category = await ToMessageAsync(category, ct) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<ArchiveCategoryResponse> ArchiveCategory(ArchiveCategoryRequest request, ServerCallContext context) =>
        new() { Category = await SetArchivedAsync(request.Id, request.Version, true, context.CancellationToken) };

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<RestoreCategoryResponse> RestoreCategory(RestoreCategoryRequest request, ServerCallContext context) =>
        new() { Category = await SetArchivedAsync(request.Id, request.Version, false, context.CancellationToken) };

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<DeleteCategoryResponse> DeleteCategory(DeleteCategoryRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        await current.RequireAsync(ct);
        try
        {
            // The foreign keys say whether it is in use, whatever is being saved at the same time.
            if (await db.Categories.Where(c => c.Id == id).ExecuteDeleteAsync(ct) == 0) throw RpcErrors.NotFound("Category");
        }
        catch (Npgsql.PostgresException ex) when (ex.SqlState is Npgsql.PostgresErrorCodes.ForeignKeyViolation or Npgsql.PostgresErrorCodes.RestrictViolation)
        {
            throw RpcErrors.Precondition("This category is in use. Archive it instead.");
        }

        return new();
    }

    public override async Task<ListRulesResponse> ListRules(ListRulesRequest request, ServerCallContext context) =>
        new() { Rules = { (await OrderedRulesAsync(context.CancellationToken)).Select(ToMessage) } };

    [OnlyReads("Works it out, and keeps nothing.")]
    [OnlyForTheQuestion]
    public override async Task<CountRuleMatchesResponse> CountRuleMatches(CountRuleMatchesRequest request, ServerCallContext context)
    {
        var read = new Fields();
        var text = MatchText.From(read.Line("text", request.Text, CategoryRuleEntity.TextMax, "Enter the text to look for."));
        read.ThrowIfInvalid();
        if (!current.IsAssistant) return new() { Count = await CountAsync() };
        if (!question.IsAbout(context.GetHttpContext(), request.Text)) throw RpcErrors.PermissionDenied("Only the person is told this.");
        return new() { Count = await asked.GetAsync(db, current.SignIn, text, CountAsync, context.CancellationToken) };

        // As RuleMatcher finds it, and as ApplyRules leaves transfers out. On everyone's accounts, whoever has agreed to what: it is for the person, who sees them all here, and the rule is for all of them.
        Task<int> CountAsync() => db.Transactions.IgnoreQueryFilters([ProsperaDbContext.OfSight]).CountAsync(t => t.TransferId == null && t.TransferAccountId == null && t.MatchText.Contains(text), context.CancellationToken);
    }

    [Authorize(Policy = ProsperaPolicies.Change), AssistantMayChange]
    public override async Task<CreateRuleResponse> CreateRule(CreateRuleRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockRulesAsync(ct);
        var rule = new CategoryRuleEntity { Id = Guid.CreateVersion7(), Text = "", MatchText = "" };
        await ApplyAsync(rule, request.Text, request.AccountId, request.CategoryId, request.ForBudgetId, request.MoneyBack, ct);
        // After every rule there is, also those an assistant doesn't see: before one of them, it would sort somebody else's payments differently. No answer has the position.
        rule.Position = (await db.CategoryRules.IgnoreQueryFilters([ProsperaDbContext.OfSight]).MaxAsync(r => (int?)r.Position, ct) ?? 0) + 1;
        db.CategoryRules.Add(rule);
        changes.Record(RecordTypes.Rule, rule.Id, "created", FieldChange.Between([], Describe(rule, await db.BudgetNamesAsync(ct))));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Rule = ToMessage(rule) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<UpdateRuleResponse> UpdateRule(UpdateRuleRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockRulesAsync(ct);
        var rule = await FindRuleAsync(id, ct);
        if (rule.Version != request.Version) throw RpcErrors.Stale();
        var names = await db.BudgetNamesAsync(ct);
        var before = Describe(rule, names);
        await ApplyAsync(rule, request.Text, request.AccountId, request.CategoryId, request.HasForBudgetId ? request.ForBudgetId : null, request.HasMoneyBack ? request.MoneyBack : null, ct);
        var fields = FieldChange.Between(before, Describe(rule, names));
        if (fields.Count > 0) changes.Record(RecordTypes.Rule, id, "changed", fields);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Rule = ToMessage(rule) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<MoveRuleResponse> MoveRule(MoveRuleRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var id = read.Id("id", request.Id);
        var beforeId = read.OptionalId("before_rule_id", request.BeforeRuleId);
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockRulesAsync(ct);
        var rules = await OrderedRulesAsync(ct);
        var from = rules.FindIndex(r => r.Id == id);
        if (from < 0 || (beforeId is not null && rules.TrueForAll(r => r.Id != beforeId))) throw RpcErrors.NotFound("Rule");
        if (beforeId != id)
        {
            var rule = rules[from];
            rules.RemoveAt(from);
            var to = beforeId is null ? rules.Count : rules.FindIndex(r => r.Id == beforeId);
            rules.Insert(to, rule);
            for (var i = 0; i < rules.Count; i++) rules[i].Position = i + 1;
            if (from != to)
            {
                changes.Record(RecordTypes.Rule, rule.Id, "moved", [new("position", Number(from + 1), Number(to + 1))]);
                await db.SaveChangesAsync(ct);
            }
        }

        await transaction.CommitAsync(ct);
        return new() { Rules = { rules.Select(ToMessage) } };

        static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<DeleteRuleResponse> DeleteRule(DeleteRuleRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockRulesAsync(ct);
        var rule = await FindRuleAsync(id, ct);
        changes.Record(RecordTypes.Rule, rule.Id, "deleted", FieldChange.Between(Describe(rule, await db.BudgetNamesAsync(ct)), []));
        db.CategoryRules.Remove(rule);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new();
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<ApplyRulesResponse> ApplyRules(ApplyRulesRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // What the bank's word sorted, a rule sorts better.
        var uncategorised = db.Transactions.Where(t => (t.CategoryId == null || t.CategorisedBy == CategorySource.Bank) && t.TransferId == null && t.TransferAccountId == null && !t.IsSplit);
        var accountIds = await db.Accounts.Where(a => a.ClosedOn == null && uncategorised.Any(t => t.AccountId == a.Id)).Select(a => a.Id).ToListAsync(ct);
        var open = (await db.LockAccountsAsync(accountIds, ct)).Values.Where(a => a.ClosedOn is null).Select(a => a.Id).ToList();
        var rules = await db.ActiveRulesAsync(ct);
        var candidates = await uncategorised.Where(t => open.Contains(t.AccountId)).Select(t => new { t.Id, t.AccountId, t.MatchText, t.AmountCents }).ToListAsync(ct);

        var count = 0;
        foreach (var matched in candidates.ToLookup(t => RuleMatcher.First(t.MatchText, t.AccountId, t.AmountCents, rules), t => t.Id))
        {
            if (matched.Key is not { } rule) continue;
            var ids = matched.ToList();
            count += await db.Transactions.Where(t => ids.Contains(t.Id))
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.CategoryId, rule.CategoryId).SetProperty(t => t.CategorisedBy, CategorySource.Rule).SetProperty(t => t.MoneyBack, rule.MoneyBack), ct);
            // What a person said it is for stays.
            if (rule.ForBudgetId is { } budget)
            {
                await db.Transactions.Where(t => ids.Contains(t.Id) && t.ForChosenBy != ForSource.Person)
                    .ExecuteUpdateAsync(s => s.SetProperty(t => t.ForBudgetId, budget).SetProperty(t => t.ForChosenBy, ForSource.Rule), ct);
            }
        }

        await transaction.CommitAsync(ct);
        return new() { CategorisedCount = count };
    }

    private async Task<Category> SetArchivedAsync(string id, uint version, bool archived, CancellationToken ct)
    {
        await current.RequireAsync(ct);
        var category = await FindAsync(id, version, ct);
        category.Archived = archived;
        await db.SaveChangesAsync(ct);
        return await ToMessageAsync(category, ct);
    }

    private async Task<CategoryEntity> FindAsync(string idText, uint version, CancellationToken ct)
    {
        var id = RpcErrors.ParseId("id", idText);
        var category = await db.Categories.SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw RpcErrors.NotFound("Category");
        return category.Version == version ? category : throw RpcErrors.Stale();
    }

    private async Task ApplyAsync(CategoryEntity category, string name, string group, CategoryKind kind, CancellationToken ct)
    {
        var read = new Fields();
        name = read.Line("name", name, CategoryEntity.NameMax, "Enter a name.");
        group = read.Line("group", group, CategoryEntity.NameMax, "Enter a group.");
        if (kind is not (CategoryKind.Income or CategoryKind.Spending)) read.Wrong("kind", "Choose income or spending.");
        read.ThrowIfInvalid();

        // One at a time, so two people adding the same name at once don't both find it free.
        await db.TakeTurnAsync(StarterCategories.Turn, ct);
        if (await db.Categories.AnyAsync(c => c.Id != category.Id && c.Kind == kind && c.Group.ToUpper() == group.ToUpper() && c.Name.ToUpper() == name.ToUpper(), ct))
        {
            throw RpcErrors.Invalid("name", "This group already has a category with this name. It may be archived.");
        }

        if (category.Version != 0 && category.Kind != kind)
        {
            // Whatever is being saved with it finishes first, so that it is seen here.
            await db.Categories.Where(x => x.Id == category.Id).ForUpdate().Select(x => x.Id).ToListAsync(ct);
            if (await IsInUseAsync(category.Id, ct)) throw RpcErrors.Invalid("kind", "This category is in use, so its kind can't change. Make a new category instead.");
        }

        (category.Name, category.Group, category.Kind) = (name, group, kind);
    }

    /// <summary>One change to the rules' order at a time. Whatever adds, moves, changes or deletes one takes it first.</summary>
    private Task LockRulesAsync(CancellationToken ct) => db.TakeTurnAsync("prospera.rules", ct);

    private Task<List<CategoryRuleEntity>> OrderedRulesAsync(CancellationToken ct) => db.CategoryRules.OrderBy(r => r.Position).ThenBy(r => r.Id).ToListAsync(ct);

    private async Task<CategoryRuleEntity> FindRuleAsync(Guid id, CancellationToken ct) =>
        await db.CategoryRules.Include(r => r.Account).Include(r => r.Category).SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw RpcErrors.NotFound("Rule");

    private async Task ApplyAsync(CategoryRuleEntity rule, string text, string accountIdText, string categoryIdText, string? forIdText, MoneyBack? back, CancellationToken ct)
    {
        var read = new Fields();
        text = read.Line("text", text, CategoryRuleEntity.TextMax, "Enter the text to look for.");
        var accountId = read.OptionalId("account_id", accountIdText);
        var categoryId = read.Id("category_id", categoryIdText);
        var forId = forIdText is null ? rule.ForBudgetId : read.OptionalId("for_budget_id", forIdText);
        if (forIdText is not null && forId is not null && !await db.Budgets.AnyAsync(b => b.Id == forId, ct)) read.Wrong("for_budget_id", "Choose the household or a person.");
        var account = accountId is null ? null : await db.Accounts.SingleOrDefaultAsync(a => a.Id == accountId, ct);
        if (accountId is not null && account is null) read.Wrong("account_id", "This account doesn't exist.");
        var category = categoryId is null ? null : await db.Categories.SingleOrDefaultAsync(c => c.Id == categoryId, ct);
        if (category is null || (category.Archived && category.Id != rule.CategoryId)) read.Wrong("category_id", "Choose a category that isn't archived.");
        // Another category isn't what it was money back on.
        var kind = back is { } said ? MoneyBackKinds.Read(read, said) : categoryId == rule.CategoryId ? rule.MoneyBack : MoneyBackKind.None;
        if (kind != MoneyBackKind.None && category is not null and not { Kind: CategoryKind.Spending }) read.Wrong(MoneyBackKinds.Field, MoneyBackKinds.NeedsSpending);
        read.ThrowIfInvalid();

        (rule.Text, rule.MatchText, rule.ForBudgetId, rule.MoneyBack) = (text, MatchText.From(text), forId, kind);
        (rule.AccountId, rule.Account, rule.CategoryId, rule.Category) = (accountId, account, category!.Id, category);
    }

    /// <summary>
    /// Writes an assistant's change to a category in the change record, so that people can see it. What people themselves do to categories has never been kept there.
    /// </summary>
    private void RecordForAssistant(CategoryEntity category, string action, RecordedField[] before)
    {
        if (!current.IsAssistant) return;
        var fields = FieldChange.Between(before, Describe(category));
        if (fields.Count > 0) changes.Record(RecordTypes.Category, category.Id, action, fields);
    }

    private static RecordedField[] Describe(CategoryEntity category) => [new("name", category.Name), new("group", category.Group), new("kind", category.Kind.ToString())];

    /// <summary>What the change record keeps about a rule.</summary>
    private static RecordedField[] Describe(CategoryRuleEntity rule, Dictionary<Guid, string> budgets) =>
        [new("text", rule.Text), new("account", rule.Account?.Name), new("category", $"{rule.Category.Group}: {rule.Category.Name}"), new(MoneyBackKinds.Field, rule.MoneyBack.Recorded()),
            new("for", rule.ForBudgetId is { } id ? budgets.GetValueOrDefault(id) : null)];

    private async Task<Category> ToMessageAsync(CategoryEntity category, CancellationToken ct) =>
        ToMessage(category, await IsInUseAsync(category.Id, ct));

    private async Task<bool> IsInUseAsync(Guid id, CancellationToken ct) =>
        await db.Transactions.AnyAsync(t => t.CategoryId == id, ct) || await db.CategoryRules.AnyAsync(r => r.CategoryId == id, ct)
            || await db.TransactionSplits.AnyAsync(s => s.CategoryId == id, ct) || await db.RecurringItems.AnyAsync(i => i.CategoryId == id, ct) || await db.EnvelopeCategories.AnyAsync(e => e.CategoryId == id, ct);

    private static Category ToMessage(CategoryEntity category, bool inUse) => new()
    {
        Id = category.Id.ToString(),
        Name = category.Name,
        Group = category.Group,
        Kind = category.Kind,
        Archived = category.Archived,
        InUse = inUse,
        Version = category.Version,
    };

    private static CategoryRule ToMessage(CategoryRuleEntity rule) => new()
    {
        Id = rule.Id.ToString(),
        Text = rule.Text,
        AccountId = rule.AccountId?.ToString() ?? "",
        CategoryId = rule.CategoryId.ToString(),
        ForBudgetId = rule.ForBudgetId?.ToString() ?? "",
        MoneyBack = rule.MoneyBack.ToProto(),
        Version = rule.Version,
    };
}
