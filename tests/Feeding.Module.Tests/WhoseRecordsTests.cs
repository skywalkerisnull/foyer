using System.Text.RegularExpressions;
using Feeding.Data;
using Feeding.Models;
using Feeding.Models.Chat;
using Feeding.Models.Environment;
using Feeding.Models.Events;
using Feeding.Models.Medications;
using Feeding.Models.Persistence;
using Feeding.Models.Solids;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Feeding.Module.Tests;

/// <summary>The database context can't be asked, or told, anything of a child's without knowing which.</summary>
public partial class WhoseRecordsTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private DbContextOptions<FeedingContext> options = null!;

    private FeedingContext Db() => new(options);

    /// <summary>Two children, with a feed each: 10 mL and 20 mL.</summary>
    private async Task TwoAsync()
    {
        options = new DbContextOptionsBuilder<FeedingContext>().UseNpgsql(Containers.Plainly(await containers.NewDatabaseAsync())).Options;
        await using var db = Db();
        db.Babies.Add(new() { Name = "Second" });
        await db.SaveChangesAsync(Ct);
        foreach (var baby in (int[])[1, 2]) using (WhoseRecords.Of(baby)) await AddAsync($"{baby}0");
    }

    private async Task<FeedingEntry> AddAsync(string ml, int baby = 0)
    {
        await using var db = Db();
        var feed = new FeedingEntry { BabyId = baby, DateTime = DateTime.UtcNow, IsEBM = true, AmountEBM = ml };
        db.FeedingEntries.Add(feed);
        await db.SaveChangesAsync(Ct);
        return feed;
    }

    /// <summary>The same query each time, as EF makes its SQL once and keeps it.</summary>
    private async Task<string> ReadAsync()
    {
        await using var db = Db();
        return string.Join(",", await db.FeedingEntries.OrderBy(e => e.Id).Select(e => e.AmountEBM).ToListAsync(Ct));
    }

    [Fact]
    public async Task The_same_query_is_each_childs_own_and_fails_for_nobody()
    {
        await TwoAsync();
        using (WhoseRecords.Of(1)) Assert.Equal("10", await ReadAsync());
        using (WhoseRecords.Of(2)) Assert.Equal("20", await ReadAsync());
        Assert.Contains("which child", (await Assert.ThrowsAnyAsync<InvalidOperationException>(ReadAsync)).ToString(), StringComparison.Ordinal);
        using (WhoseRecords.Everyone()) Assert.Equal("10,20", await ReadAsync());
        using (WhoseRecords.Of(1)) Assert.Equal("10", await ReadAsync());
        // Side by side, and each in work of its own.
        var all = await Task.WhenAll(Enumerable.Range(0, 60).Select(n => Task.Run(async () =>
        {
            if (n % 3 == 2) return await Record.ExceptionAsync(ReadAsync) is InvalidOperationException ? "refused" : "answered";
            using var whose = WhoseRecords.Of(n % 3 + 1);
            await Task.Yield();
            return await ReadAsync();
        })));
        Assert.All(all.Select((said, n) => (said, n)), a => Assert.Equal(((string[])["10", "20", "refused"])[a.n % 3], a.said));
    }

    [Fact]
    public async Task It_follows_the_work_and_ends_with_it()
    {
        Assert.Throws<InvalidOperationException>(() => WhoseRecords.Baby);
        using (WhoseRecords.Of(1))
        {
            Assert.Equal(1, await Task.Run(() => WhoseRecords.Baby, Ct));
            using (WhoseRecords.Of(2)) Assert.Equal(2, WhoseRecords.Baby);
            await SetInsideAsync();
            Assert.Equal(1, WhoseRecords.Baby);
            using (WhoseRecords.Nobody()) Assert.Throws<InvalidOperationException>(() => WhoseRecords.Baby);
            using (WhoseRecords.Everyone()) Assert.Throws<InvalidOperationException>(() => WhoseRecords.Baby);
            Task<int?> cut;
            using (ExecutionContext.SuppressFlow()) cut = Task.Run(() => WhoseRecords.BabyOrNull, Ct);
            Assert.Null(await cut);
        }

        Assert.Null(WhoseRecords.BabyOrNull);
        Assert.Throws<ArgumentOutOfRangeException>(() => WhoseRecords.Of(0));

        static async Task SetInsideAsync()
        {
            WhoseRecords.Of(3);
            await Task.Yield();
        }
    }

    [Fact]
    public async Task A_new_record_is_stamped_and_none_is_written_for_another()
    {
        await TwoAsync();
        using (WhoseRecords.Of(2)) Assert.Equal(2, (await AddAsync("21")).BabyId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => AddAsync("30"));
        using (WhoseRecords.Of(2)) await Assert.ThrowsAsync<InvalidOperationException>(() => AddAsync("30", baby: 1));
        using (WhoseRecords.Everyone())
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => AddAsync("30"));
            Assert.Equal(2, (await AddAsync("22", baby: 2)).BabyId);
        }

        FeedingEntry first;
        using (WhoseRecords.Of(1)) await using (var db = Db()) first = await db.FeedingEntries.AsNoTracking().SingleAsync(Ct);
        await using (var db = Db())
        {
            using var whose = WhoseRecords.Of(1);
            var row = await db.FeedingEntries.SingleAsync(Ct);
            row.BabyId = 2;
            Assert.Contains("another child", (await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(Ct))).Message, StringComparison.Ordinal);
        }

        // Read for one, and saved by work that's since about another.
        await using (var db = Db())
        {
            FeedingEntry row;
            using (WhoseRecords.Of(1)) row = await db.FeedingEntries.SingleAsync(Ct);
            row.AmountEBM = "99";
            using (WhoseRecords.Of(2)) await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(Ct));
            db.Remove(row);
            using (WhoseRecords.Of(2)) Assert.Throws<InvalidOperationException>(() => db.SaveChanges());
        }

        // A copy that never came from the database, claiming the record is this child's.
        await using (var db = Db())
        {
            using var whose = WhoseRecords.Of(2);
            db.Update(new FeedingEntry { Id = first.Id, BabyId = 2, DateTime = first.DateTime, AmountEBM = "99" });
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync(Ct));
        }

        using (WhoseRecords.Of(1)) Assert.Equal("10", await ReadAsync());
    }

    [Fact]
    public async Task What_a_record_leads_to_is_the_childs_too()
    {
        await TwoAsync();
        int medicine;
        await using (var db = Db())
        {
            var panadol = new Medicine { Name = "Invented", IntervalHours = 4 };
            db.Add(panadol);
            await db.SaveChangesAsync(Ct);
            medicine = panadol.Id;
        }

        foreach (var baby in (int[])[1, 2])
        {
            using var whose = WhoseRecords.Of(baby);
            await using var db = Db();
            for (var n = 0; n < baby; n++) db.MedicationDoses.Add(new() { MedicineId = medicine, AdministeredAt = DateTime.UtcNow });
            db.ChatMessages.Add(new() { Conversation = new() { Title = $"Of {baby}" }, Content = $"Said of {baby}" });
            await db.SaveChangesAsync(Ct);
        }

        using (WhoseRecords.Of(2)) await using (var db = Db())
        {
            Assert.Equal(2, (await db.Medicines.Include(m => m.Doses).SingleAsync(m => m.Id == medicine, Ct)).Doses.Count);
            Assert.Equal(2, await db.Medicines.IgnoreQueryFilters([FeedingContext.Deleted]).Where(m => m.Id == medicine).SelectMany(m => m.Doses).CountAsync(Ct));
            Assert.Equal("Said of 2", Assert.Single(await db.ChatMessages.IgnoreQueryFilters([FeedingContext.Deleted]).ToListAsync(Ct)).Content);
            Assert.Equal(1, await db.ChatMessages.ExecuteUpdateAsync(s => s.SetProperty(m => m.DraftOutcome, "x"), Ct));
            Assert.Equal(1, await db.FeedingEntries.IgnoreQueryFilters([FeedingContext.Deleted]).GroupBy(e => e.BabyId).CountAsync(Ct));
        }

        await using (var db = Db()) await Assert.ThrowsAnyAsync<InvalidOperationException>(() => db.ChatMessages.CountAsync(Ct));
        using (WhoseRecords.Everyone()) await using (var db = Db()) Assert.Equal(1, await db.ChatMessages.CountAsync(m => m.DraftOutcome == "x", Ct));
    }

    /// <summary>Every table is one child's, or is on this list of what's shared.</summary>
    [Fact]
    public void Every_table_is_one_childs_or_is_shared_on_purpose()
    {
        Type[] shared = [typeof(Baby), typeof(SolidFood), typeof(FoodClassification), typeof(SolidFoodHierarchy), typeof(Meal), typeof(MealComponent), typeof(Medicine), typeof(EnvironmentReading), typeof(PumpSession), typeof(PumpSessionSegment), typeof(SeedHistory), typeof(AppSetting), typeof(DataProtectionKeyRecord), typeof(DistributedCacheEntry)];
        using var db = new FeedingContext(new DbContextOptionsBuilder<FeedingContext>().UseNpgsql("Host=nowhere").Options);
        foreach (var table in db.Model.GetEntityTypes().Where(e => e.BaseType is null && !e.HasSharedClrType && !shared.Contains(e.ClrType)))
        {
            Assert.True(table.ClrType == typeof(ChatMessage) || table.ClrType.IsAssignableTo(typeof(IOfABaby)), $"{table.ClrType.Name} says neither whose it is nor that it's shared.");
            Assert.NotNull(table.FindDeclaredQueryFilter(FeedingContext.Whose));
        }

        Assert.All(shared, t => Assert.Null(db.Model.FindEntityType(t)!.FindDeclaredQueryFilter(FeedingContext.Whose)));
    }

    private static IEnumerable<(string File, string Text)> Sources()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "buf.yaml"))) root = Path.GetDirectoryName(root)!;
        return Directory.EnumerateFiles(Path.Combine(root, "src/Modules"), "*.cs", SearchOption.AllDirectories)
            .Where(f => (f.Contains("Feeding.Core", StringComparison.Ordinal) || f.Contains("Feeding.Module", StringComparison.Ordinal)) && !Skipped().IsMatch(f)).Select(f => (Path.GetFileName(f), File.ReadAllText(f)));
    }

    [Fact]
    public void Only_the_filter_for_whats_deleted_is_ever_taken_off() =>
        Assert.All(Sources(), s => Assert.All(TakenOff().Matches(s.Text), m => Assert.True(m.Groups[1].Value is "[FeedingContext.Deleted]" or "new[] { FeedingContext.Deleted }", $"{s.File} takes off a filter: {m.Value}")));

    /// <summary>SQL and bulk changes don't pass through what stamps and refuses. Those on a child's table say the child themselves.</summary>
    [Fact]
    public void Sql_and_bulk_changes_say_which_child()
    {
        var found = Sources().SelectMany(s => Bulk().Matches(s.Text).Select(m => (s.File, Text: s.Text[s.Text[..m.Index].LastIndexOf(';')..s.Text.IndexOf(';', m.Index)]))).ToList();
        // Locks and signals touch no table. The rows of what's shared are locked without a child, on the other branch of the same if.
        var ofRecords = found.Where(f => !f.Text.Contains("pg_advisory_xact_lock", StringComparison.Ordinal) && !f.Text.Contains("pg_notify", StringComparison.Ordinal)).ToList();
        Assert.Equal(["Clearing.cs", "Clearing.cs", "FeedingContext.cs", "Kept.cs", "LumenGrpcService.cs", "LumenGrpcService.cs", "LumenGrpcService.cs", "Records.cs", "Records.cs", "Sittings.cs", "Sittings.cs"], ofRecords.Select(f => f.File).Order(StringComparer.Ordinal));
        // How much room the tables take is no child's, and the context's own is told which child it looks for. What's cleared out is every child's, and FileGrpcService says so around it.
        Assert.All(ofRecords.Where(f => f.File is not ("Clearing.cs" or "Kept.cs" or "FeedingContext.cs") && !f.Text.TrimStart(';').TrimStart().StartsWith("else await", StringComparison.Ordinal)), f => Assert.True(f.Text.Contains("WhoseRecords.Baby", StringComparison.Ordinal), $"{f.File} doesn't say which child: {f.Text}"));
    }

    [GeneratedRegex(@"IgnoreQueryFilters\(((?:[^()]|\([^()]*\))*)\)")]
    private static partial Regex TakenOff();

    [GeneratedRegex(@"\b(FromSql\w*|ExecuteSql\w*|SqlQuery\w*|ExecuteUpdate\w*|ExecuteDelete\w*|CreateDbCommand|CreateCommand)(<[^<>()]*>)?\(")]
    private static partial Regex Bulk();

    [GeneratedRegex(@"[\\/](Migrations|obj|bin)[\\/]")]
    private static partial Regex Skipped();
}
