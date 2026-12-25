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
                other = await ready.Api.PostAsync<Person>("/v1/people", new CreatePersonRequest { DisplayName = SecondName(ready.Me.DisplayName) }, ct);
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
            if (!await new BudgetStage(ready, output).IsOfferedAsync(ct))
            {
                output.WriteLine("Skipped the budget and the forecast: this Prospera doesn't have them. Run extend once it does.");
                return 0;
            }

            return await AddBudgetAsync(options, ready, output, ct);
        }
        catch (Exception ex) when (ex is RefusedException or ApiException or OperationCanceledException)
        {
            output.WriteLine($"The history is loaded, but not the budget. {(ex is OperationCanceledException ? "You stopped it." : ex.Message)} Run extend to add it.");
            return 1;
        }
    }

    /// <summary>Adds the stages a household that was loaded earlier doesn't have yet.</summary>
    private static async Task<int> ExtendAsync(Options options, HttpClient provider, HttpClient server, TextWriter output, CancellationToken ct)
    {
        Ready? ready = null;
        try
        {
            ready = await Preflight.SignInAsync(options, provider, server, output, ct);
            return await AddBudgetAsync(options, ready, output, ct);
        }
        catch (Exception ex) when (ex is ApiException or OperationCanceledException)
        {
            // Once something was sent, AddBudgetAsync answers for it.
            throw new RefusedException($"{(ex is ApiException ? ex.Message : "You stopped it.")} Nothing was added.");
        }
    }

    private static async Task<int> AddBudgetAsync(Options options, Ready ready, TextWriter output, CancellationToken ct)
    {
        var budget = new BudgetStage(ready, output);
        var before = ready.Api.WritesSent;
        try
        {
            var problems = await budget.AddAsync(options, ct);
            if (problems.Count > 0)
            {
                output.WriteLine("The budget was added, but what Prospera shows isn't what was meant (it may have been changed meanwhile):");
                foreach (var problem in problems) output.WriteLine($"  {problem}");
                return 1;
            }
        }
        catch (Exception ex) when (ex is ApiException or OperationCanceledException && ready.Api.WritesSent > before)
        {
            output.WriteLine(ex is ApiException ? ex.Message : "You stopped it.");
            output.WriteLine($"It stopped half-way, while {budget.Current}. Finished before that: {(budget.Done.Count == 0 ? "nothing" : string.Join("; ", budget.Done))}.");
            output.WriteLine("Nothing that was there before was changed or removed. If no envelope was added yet, run extend again and it adds the rest. Otherwise add the missing envelopes on the budget page.");
            return 1;
        }

        output.WriteLine("The budget is added, and every envelope shows what was meant.");
        output.WriteLine("Skipped the forecast: this version of the tool doesn't add it yet.");
        return 0;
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
