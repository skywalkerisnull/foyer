using Prospera.Contracts.V1;

namespace Prospera.DemoData;

internal static class DemoProgram
{
    private static async Task<int> Main(string[] args)
    {
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };

        try
        {
            var options = Options.Parse(args, TimeProvider.System);
            // A redirect could take a token, or a write, to somewhere that wasn't checked.
            using var provider = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
            using var server = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = options.Server, Timeout = TimeSpan.FromSeconds(60) };
            return await RunAsync(options, provider, server, Console.Out, stop.Token);
        }
        catch (RefusedException ex)
        {
            Console.Error.WriteLine(ex.Message);
            if (args.Length == 0 || ex.Message.StartsWith("Start with", StringComparison.Ordinal)) Console.Error.WriteLine($"\n{Options.Usage}");
            return 2;
        }
    }

    /// <summary>0 when done, 1 when it stopped or something didn't agree. Refusing is a <see cref="RefusedException"/>.</summary>
    public static async Task<int> RunAsync(Options options, HttpClient provider, HttpClient server, TextWriter output, CancellationToken ct)
    {
        if (options.Command == "plan")
        {
            var example = Build(options, options.As.Length > 0 ? options.As : "Alex", null);
            Report.Plan(example, output);
            return 0;
        }

        if (options.Command == "extend") return await ExtendAsync(options, provider, server, output, ct);
        if (options.Command == "catch-up") return await CatchUpAsync(options, provider, server, output, ct);

        Ready ready;
        try
        {
            ready = await Preflight.CheckAsync(options, provider, server, output, ct);
        }
        catch (ApiException ex)
        {
            throw new RefusedException($"{ex.Message} Nothing was added.");
        }
        catch (OperationCanceledException)
        {
            throw new RefusedException("Stopped before anything was added.");
        }

        var other = ready.People.FirstOrDefault(p => p.Id != ready.Me.Id);
        var household = Build(options, ready.Me.DisplayName, other?.DisplayName);
        var draftPath = WriteDraft(options, household);
        return await LoadAsync(options, ready, other, household, draftPath, output, ct);
    }

    private static async Task<int> LoadAsync(Options options, Ready ready, Person? other, Household household, string draftPath, TextWriter output, CancellationToken ct)
    {
        HistoryStage? history = null;
        var added = "";
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            if (other is null)
            {
                other = await ready.Api.PostAsync<Person>("/prospera/v1/people", new CreatePersonRequest { DisplayName = SecondName(ready.Me.DisplayName) }, ct);
                added = $"{other.DisplayName}, a second person";
                output.WriteLine($"  Added {added}");
            }

            history = new HistoryStage(ready, household, [ready.Me.Id, other.Id], output);
            await history.LoadAsync(ct);
            var problems = await history.CheckAsync(ct);
            if (problems.Count > 0)
            {
                output.WriteLine("Everything was loaded, but what Prospera shows isn't what was meant:");
                foreach (var problem in problems) output.WriteLine($"  {problem}");
                return 1;
            }
        }
        catch (Exception ex) when (ex is ApiException or OperationCanceledException)
        {
            output.WriteLine(ex is ApiException ? ex.Message : "You stopped it.");
            var done = (history?.Done ?? []).Prepend(added).Where(d => d.Length > 0).ToList();
            output.WriteLine($"The load stopped half-way, while {history?.Current ?? "adding a second person"}.");
            output.WriteLine($"Finished before that: {(done.Count == 0 ? "nothing" : string.Join(", ", done))}. Some of the step it stopped in may be there too.");
            output.WriteLine("It can't go on from here. To load the household, start Prospera with a fresh, empty database, sign in once, and run this again.");
            return 1;
        }

        output.WriteLine($"The history is loaded, in {clock.Elapsed.TotalSeconds:0} seconds, and every balance agrees.");
        Report.Balances(household, output);
        output.WriteLine($"A bank file for {household[AccountKey.Joint].Name} is waiting on the import page; it is also at {draftPath}.");

        try
        {
            return await AddStagesAsync(options, ready, output, ct);
        }
        catch (Exception ex) when (ex is RefusedException or ApiException or OperationCanceledException)
        {
            output.WriteLine($"The history is loaded, but not the budget or the forecast. {(ex is OperationCanceledException ? "You stopped it." : ex.Message)} Run extend to add them.");
            return 1;
        }
    }

    /// <summary>Adds the stages a household that was loaded earlier doesn't have yet.</summary>
    private static async Task<int> ExtendAsync(Options options, HttpClient provider, HttpClient server, TextWriter output, CancellationToken ct)
    {
        try
        {
            var ready = await Preflight.SignInAsync(options, provider, server, output, ct);
            // The budgets are asked for next, which makes them, so everything that can refuse without them comes first.
            await HouseholdAccounts.FindAsync(ready.Api, HouseholdAccounts.ForForecast, ct);
            Preflight.RequireYes(options);
            return await AddStagesAsync(options, ready, output, ct);
        }
        catch (Exception ex) when (ex is ApiException or OperationCanceledException)
        {
            // Once something was sent, RunStageAsync answers for it.
            throw new RefusedException($"{(ex is ApiException ? ex.Message : "You stopped it.")} Nothing was added.");
        }
    }

    /// <summary>Adds what the household would have done since each account's latest transaction.</summary>
    private static async Task<int> CatchUpAsync(Options options, HttpClient provider, HttpClient server, TextWriter output, CancellationToken ct)
    {
        CatchUpStage? stage = null;
        ProsperaApi? api = null;
        var writes = 0;
        try
        {
            var ready = await Preflight.SignInAsync(options, provider, server, output, ct);
            api = ready.Api;
            if (!await new BudgetStage(ready, output).IsOfferedAsync(ct)) throw new RefusedException("This Prospera has no recurring items yet, so nothing was added: update it first.");
            stage = new CatchUpStage(ready, output);
            await stage.PlanAsync(ct);
            Preflight.RequireYes(options);
            if (stage.Count == 0)
            {
                stage.Describe();
                output.WriteLine($"Nothing to add: every account is up to date for {ready.Today:yyyy-MM-dd}.");
                return 0;
            }

            var before = await ForecastStage.SafeAsync(api, ct);
            writes = api.WritesSent;
            var problems = await stage.AddAsync(ct);
            output.WriteLine($"Added {stage.Count} transactions, up to {ready.Today:yyyy-MM-dd}:");
            stage.Describe();
            Report.Safe(before, await ForecastStage.SafeAsync(api, ct), output);
            foreach (var problem in problems) output.WriteLine($"  Not as meant, or changed meanwhile: {problem}");
            return problems.Count == 0 ? 0 : 1;
        }
        catch (Exception ex) when (ex is ApiException or OperationCanceledException)
        {
            var why = ex is ApiException ? ex.Message : "You stopped it.";
            if (stage is null || api is null || api.WritesSent == writes) throw new RefusedException($"{why} Nothing was added.");
            output.WriteLine(why);
            output.WriteLine($"It stopped while {stage.Current}. Imported before that: {(stage.Done.Count == 0 ? "nothing" : string.Join("; ", stage.Done))}.");
            output.WriteLine($"Nothing that was there before was changed or removed. On the import page, undo the files whose names end in {stage.FilesEnd}, and discard any still waiting. Then run this again.");
            return 1;
        }
    }

    /// <summary>Each stage by itself: one that is there already is skipped, and one that fails keeps the next from starting.</summary>
    private static async Task<int> AddStagesAsync(Options options, Ready ready, TextWriter output, CancellationToken ct)
    {
        var budget = new BudgetStage(ready, output);
        var forecast = new ForecastStage(ready, output);
        var added = false;
        if (!await budget.IsOfferedAsync(ct))
        {
            output.WriteLine("Skipped the budget and the forecast: this Prospera doesn't have them. Run extend once it does.");
            return 0;
        }

        // Everything that could refuse comes before the first stage writes.
        var hasForecast = await forecast.IsOfferedAsync(ct);
        if (hasForecast) await forecast.CheckFirstAsync(ct);
        if (await budget.EnvelopesThereAsync(ct) is { Length: > 0 } there)
        {
            output.WriteLine($"Skipped the budget, and changed nothing in it: there are envelopes already. {there}.");
        }
        else
        {
            if (await RunStageAsync("budget", ready, () => budget.AddAsync(options, ct), () => (budget.Current, budget.Done),
                "If no envelope was added yet, run extend again and it adds the rest. Otherwise add the missing envelopes on the budget page.", output) is { } failed) return failed;
            output.WriteLine("The budget is added, and every envelope shows what was meant.");
            added = true;
        }

        try
        {
            if (!hasForecast)
            {
                output.WriteLine("Skipped the forecast: this Prospera doesn't have it. Run extend once it does.");
                return 0;
            }

            if (await RunStageAsync("forecast", ready, () => forecast.AddAsync(options, ct), () => (forecast.Current, forecast.Done), "Run extend again and it adds the rest.", output) is { } stopped) return stopped;
        }
        catch (Exception ex) when (added && (ex is RefusedException or ApiException or OperationCanceledException))
        {
            output.WriteLine($"The budget is added, but nothing for the forecast. {(ex is OperationCanceledException ? "You stopped it." : ex.Message)}");
            return 1;
        }

        output.WriteLine(forecast.Done.Count > 0 ? "The forecast has its details." : "The forecast had all of its details already, so nothing was changed.");
        return await AddScenariosAsync(options, ready, output, ct);
    }

    private static async Task<int> AddScenariosAsync(Options options, Ready ready, TextWriter output, CancellationToken ct)
    {
        var scenarios = new ScenarioStage(ready, output);
        try
        {
            if (!await scenarios.IsOfferedAsync(ct))
            {
                output.WriteLine("Skipped the what-ifs: this Prospera doesn't have them. Run extend once it does.");
                return 0;
            }

            if (await RunStageAsync("list of what-ifs", ready, () => scenarios.AddAsync(ct), () => (scenarios.Current, scenarios.Done), "Then run extend again and it adds the rest.", output) is { } failed) return failed;
        }
        catch (Exception ex) when (ex is RefusedException or ApiException or OperationCanceledException)
        {
            output.WriteLine($"The rest is there, but no what-if was added. {(ex is OperationCanceledException ? "You stopped it." : ex.Message)}");
            return 1;
        }

        output.WriteLine(scenarios.Done.Count > 0 ? "The what-ifs are added." : "The what-ifs were there already, so nothing was changed.");
        return await AddGoalsAsync(options, ready, output, ct);
    }

    private static async Task<int> AddGoalsAsync(Options options, Ready ready, TextWriter output, CancellationToken ct)
    {
        var goals = new GoalStage(ready, output);
        try
        {
            if (!await goals.IsOfferedAsync(ct))
            {
                output.WriteLine("Skipped the goals: this Prospera doesn't have them. Run extend once it does.");
                return 0;
            }

            if (await RunStageAsync("list of goals", ready, () => goals.AddAsync(ct), () => (goals.Current, goals.Done), "Then run extend again and it adds the rest.", output) is { } failed) return failed;
        }
        catch (Exception ex) when (ex is RefusedException or ApiException or OperationCanceledException)
        {
            output.WriteLine($"The rest is there, but no goal was added. {(ex is OperationCanceledException ? "You stopped it." : ex.Message)}");
            return 1;
        }

        output.WriteLine(goals.Done.Count > 0 ? "The goals are added." : "The goals were there already, so nothing was changed.");
        return await AddSharesAsync(options, ready, output, ct);
    }

    private static async Task<int> AddSharesAsync(Options options, Ready ready, TextWriter output, CancellationToken ct)
    {
        var shares = new ShareStage(ready, options.Seed, output);
        try
        {
            if (!await shares.IsOfferedAsync(ct))
            {
                output.WriteLine("Skipped the shares: this Prospera doesn't have them. Run extend once it does.");
                return 0;
            }

            if (await RunStageAsync("list of holdings", ready, () => shares.AddAsync(ct), () => (shares.Current, shares.Done),
                $"To have it whole, delete the entries of \"{AccountNames.Funds}\" on its page and run extend again.", output) is { } failed) return failed;
        }
        catch (Exception ex) when (ex is RefusedException or ApiException or OperationCanceledException)
        {
            output.WriteLine($"The rest is there, but not what \"{AccountNames.Funds}\" holds. {(ex is OperationCanceledException ? "You stopped it." : ex.Message)}");
            return 1;
        }

        output.WriteLine(shares.Done.Count > 0 ? "The shares are added." : "The shares were there already, so nothing was changed.");
        foreach (var loan in new OldLoanStage[] { new(ready, output, OldLoan.CarName, OldLoan.Car), new(ready, output, OldLoan.RenovationName, OldLoan.Renovation) })
        {
            if (await AddOldLoanAsync(loan, ready, output, ct) is not 0 and var failure) return failure;
        }

        var held = await AddHoldingAsync(ready, output, ct);
        if (held != 0) return held;
        var settled = await AddCardPaymentsAsync(ready, output, ct);
        return settled != 0 ? settled : await AddReconciliationsAsync(ready, output, ct);
    }

    private static async Task<int> AddCardPaymentsAsync(Ready ready, TextWriter output, CancellationToken ct)
    {
        var settle = new SettleStage(ready, output);
        try
        {
            if (await settle.WhyNotAsync(ct) is { } reason)
            {
                output.WriteLine($"Skipped the card payments to settle: {reason}");
                return 0;
            }

            if (await RunStageAsync("set of card payments", ready, () => settle.AddAsync(ct), () => (settle.Current, settle.Done),
                "To have them whole, delete the accounts \"Weekend card\" and \"Card money\" and run extend again.", output) is { } failed) return failed;
        }
        catch (Exception ex) when (ex is RefusedException or ApiException or OperationCanceledException)
        {
            output.WriteLine($"The rest is there, but not the card payments to settle. {(ex is OperationCanceledException ? "You stopped it." : ex.Message)}");
            return 1;
        }

        output.WriteLine(settle.Done.Count > 0 ? "The card payments to settle are added." : "The card payments to settle were there already, so nothing was changed.");
        return 0;
    }

    private static async Task<int> AddReconciliationsAsync(Ready ready, TextWriter output, CancellationToken ct)
    {
        var reconcile = new ReconcileStage(ready, output);
        try
        {
            if (!await reconcile.IsOfferedAsync(ct))
            {
                output.WriteLine("Skipped the reconciliations: this Prospera doesn't have them. Run extend once it does.");
                return 0;
            }

            if (await RunStageAsync("reconciliations", ready, () => reconcile.AddAsync(ct), () => (reconcile.Current, reconcile.Done),
                "Discard the one under way on the reconcile page if it isn't wanted.", output) is { } failed) return failed;
        }
        catch (Exception ex) when (ex is RefusedException or ApiException or OperationCanceledException)
        {
            output.WriteLine($"The rest is there, but nothing is reconciled. {(ex is OperationCanceledException ? "You stopped it." : ex.Message)}");
            return 1;
        }

        output.WriteLine(reconcile.Done.Count > 0 ? "The reconciliations are added." : "Something was reconciled already, so nothing was changed.");
        return 0;
    }

    private static async Task<int> AddOldLoanAsync(OldLoanStage loan, Ready ready, TextWriter output, CancellationToken ct)
    {
        try
        {
            if (!await loan.IsOfferedAsync(ct))
            {
                output.WriteLine($"Skipped \"{loan.Name}\": this Prospera doesn't check interest yet. Run extend once it does.");
                return 0;
            }

            if (await RunStageAsync($"\"{loan.Name}\"", ready, () => loan.AddAsync(ct), () => (loan.Current, loan.Done),
                "To have it whole, undo the import of its file if it is there, delete what was added for it, and run extend again.", output) is { } failed) return failed;
        }
        catch (Exception ex) when (ex is RefusedException or ApiException or OperationCanceledException)
        {
            output.WriteLine($"The rest is there, but not \"{loan.Name}\". {(ex is OperationCanceledException ? "You stopped it." : ex.Message)}");
            return 1;
        }

        output.WriteLine(loan.Done.Count > 0 ? $"\"{loan.Name}\" is added, for the interest check." : $"\"{loan.Name}\" was there already, so nothing was changed.");
        return 0;
    }

    private static async Task<int> AddHoldingAsync(Ready ready, TextWriter output, CancellationToken ct)
    {
        var holding = new HoldingStage(ready, output);
        try
        {
            if (!await holding.IsOfferedAsync(ct))
            {
                output.WriteLine("Skipped the holding accounts: this Prospera doesn't show money flow yet. Run extend once it does.");
                return 0;
            }

            if (await RunStageAsync("set of holding accounts", ready, () => holding.AddAsync(ct), () => (holding.Current, holding.Done),
                "To have them whole, undo the imports of the files whose names begin with van-, delete those accounts, and run extend again.", output) is { } failed) return failed;
        }
        catch (Exception ex) when (ex is RefusedException or ApiException or OperationCanceledException)
        {
            output.WriteLine($"The rest is there, but not the holding accounts. {(ex is OperationCanceledException ? "You stopped it." : ex.Message)}");
            return 1;
        }

        output.WriteLine(holding.Done.Count > 0 ? "The holding accounts are added, for the money flow." : "The holding accounts were there already, so nothing was changed.");
        return 0;
    }

    /// <summary>Null when a stage went well. When it stopped before it sent anything, that is thrown on.</summary>
    private static async Task<int?> RunStageAsync(string name, Ready ready, Func<Task<IReadOnlyList<string>>> addAsync, Func<(string Current, IReadOnlyList<string> Done)> progress, string next, TextWriter output)
    {
        var before = ready.Api.WritesSent;
        try
        {
            var problems = await addAsync();
            if (problems.Count == 0) return null;
            output.WriteLine($"The {name} was added, but what Prospera shows isn't what was meant (it may have been changed meanwhile):");
            foreach (var problem in problems) output.WriteLine($"  {problem}");
        }
        catch (Exception ex) when (ex is ApiException or OperationCanceledException && ready.Api.WritesSent > before)
        {
            var (current, done) = progress();
            output.WriteLine(ex is ApiException ? ex.Message : "You stopped it.");
            output.WriteLine($"The {name} stopped half-way, while {current}. Finished before that: {(done.Count == 0 ? "nothing" : string.Join("; ", done))}.");
            output.WriteLine($"Nothing that was there before was changed or removed. {next}");
        }

        return 1;
    }

    /// <summary>Builds the household and stops when its figures don't hold together, before anything is sent.</summary>
    private static Household Build(Options options, string first, string? second)
    {
        second ??= SecondName(first);
        var (one, two) = (FirstWord(first), FirstWord(second));
        // Accounts are named after their owners, so the two must differ.
        if (string.Equals(one, two, StringComparison.OrdinalIgnoreCase)) (one, two) = (Short(first), string.Equals(first, second, StringComparison.OrdinalIgnoreCase) ? $"{Short(second)} (2)" : Short(second));
        var household = HouseholdBuilder.Build(options.Seed, options.Today, one, two);
        var problems = HouseholdChecks.Problems(household);
        return problems.Count == 0
            ? household
            : throw new RefusedException($"The invented figures don't hold together for that seed and date, so nothing was added. Try another --seed.\n  {string.Join("\n  ", problems)}");
    }

    private static string SecondName(string first) => string.Equals(FirstWord(first), "Sam", StringComparison.OrdinalIgnoreCase) ? "Robin" : "Sam";

    private static string FirstWord(string name) => Short(name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? name);

    private static string Short(string name) => name.Length <= 60 ? name : name[..60];

    /// <summary>Writes the draft's file before anything is sent, so a full disk can't stop a load half-way. Never replaces another file.</summary>
    private static string WriteDraft(Options options, Household household)
    {
        var content = HistoryStage.DraftContent(household);
        var path = Path.GetFullPath(Path.Combine(options.Out, household.Draft.FileName));
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (!File.Exists(path)) File.WriteAllBytes(path, content);
            else if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(content)) throw new RefusedException($"{path} is already there with something else in it, so nothing was added. Give another folder with --out.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new RefusedException($"The bank file couldn't be written to {path}, so nothing was added.");
        }

        return path;
    }
}
