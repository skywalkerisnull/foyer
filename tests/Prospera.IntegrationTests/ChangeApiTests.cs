using Grpc.Core;
using Prospera.Contracts.V1;
using static Prospera.IntegrationTests.Household;

namespace Prospera.IntegrationTests;

[Collection(ProsperaCollection.Name)]
public class ChangeApiTests(ProsperaFixture fixture)
{
    private static (string, string?, string?)[] Fields(Change change) =>
        [.. change.Fields.Select(f => (f.Field, f.HasOldValue ? f.OldValue : null, f.HasNewValue ? f.NewValue : null))];

    [Fact]
    public async Task Update_records_old_and_new()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync(home.NewJointAccount(opening: 100));
        var edit = Edit(account);
        edit.Name = "Renamed";
        edit.OpeningBalanceCents = -200;
        (edit.Owners[0].BasisPoints, edit.Owners[1].BasisPoints) = (6667, 3333);

        await home.PutAsync<Account>($"/prospera/v1/accounts/{account.Id}", edit);

        var changes = await home.ChangesAsync(account.Id);
        Assert.Equal(["changed", "created"], changes.Select(c => c.Action));
        Assert.All(changes, c => Assert.Equal((home.Alex.Id, home.Alex.DisplayName, "account"), (c.PersonId, c.PersonName, c.RecordType)));
        Assert.True(changes[0].At >= changes[1].At);
        var (alex, sam) = (home.Alex.DisplayName, home.Sam.DisplayName);
        Assert.Equal(
        [
            ("name", "Test account", "Renamed"),
            ("opening_balance_cents", "100", "-200"),
            ("owners", $"{alex} 50%, {sam} 50%", $"{alex} 66.67%, {sam} 33.33%"),
        ], Fields(changes[0]));
        Assert.Contains(("opening_date", null, "2026-01-01"), Fields(changes[1]));
    }

    [Fact]
    public async Task Failed_update_records_nothing()
    {
        using var home = await CreateAsync(fixture);
        var account = await home.AddAsync(opening: 100);
        var stale = Edit(account);
        stale.Name = "Late";
        stale.Version--;
        var invalid = Edit(account);
        invalid.Name = "";

        await home.PutRawAsync($"/prospera/v1/accounts/{account.Id}", stale).AssertRefusedAsync(StatusCode.Aborted);
        await home.PutRawAsync($"/prospera/v1/accounts/{account.Id}", invalid).AssertRefusedAsync(StatusCode.InvalidArgument);
        await home.PostRawAsync($"/prospera/v1/accounts/{account.Id}:close", new CloseAccountRequest { Version = account.Version })
            .AssertRefusedAsync(StatusCode.FailedPrecondition);
        // Saving without a change isn't one either.
        await home.PutAsync<Account>($"/prospera/v1/accounts/{account.Id}", Edit(account));

        Assert.Equal("created", Assert.Single(await home.ChangesAsync(account.Id)).Action);
    }

    [Fact]
    public async Task Recorded_values_are_recorded_under_their_account()
    {
        using var home = await CreateAsync(fixture);
        var fund = await home.AddAsync(AccountKind.Super);
        await home.RecordAsync(fund, Day(2026, 3, 1), 100);
        await home.RecordAsync(fund, Day(2026, 3, 1), 200);
        await home.RecordAsync(fund, Day(2026, 3, 1), 200);
        await home.Client.CallAsync<DeleteValueResponse>(HttpMethod.Delete, $"/prospera/v1/accounts/{fund.Id}/values?date.year=2026&date.month=3&date.day=1");

        var changes = await home.ChangesAsync(fund.Id);

        Assert.Equal(["value_deleted", "value_recorded", "value_recorded", "created"], changes.Select(c => c.Action));
        Assert.Equal([("date", "2026-03-01", null), ("amount_cents", "200", null)], Fields(changes[0]));
        Assert.Equal([("date", "2026-03-01", "2026-03-01"), ("amount_cents", "100", "200")], Fields(changes[1]));
        Assert.Equal([("date", null, "2026-03-01"), ("amount_cents", null, "100")], Fields(changes[2]));
    }

    [Fact]
    public async Task Changes_to_people_are_recorded()
    {
        using var home = await CreateAsync(fixture);
        var renamed = await home.PostAsync<Person>($"/prospera/v1/people/{home.Sam.Id}:rename", new RenamePersonRequest { DisplayName = "Samuel", Version = home.Sam.Version });
        await home.Client.CallAsync<DeletePersonResponse>(HttpMethod.Delete, $"/prospera/v1/people/{renamed.Id}");
        await home.PostAsync<Person>($"/prospera/v1/people/{home.Alex.Id}:unlink", new UnlinkPersonRequest { Version = home.Alex.Version });

        var sam = await home.ChangesAsync(home.Sam.Id);
        var alex = await home.ChangesAsync(home.Alex.Id);

        Assert.Equal(["deleted", "changed", "created"], sam.Select(c => c.Action));
        Assert.Equal([("display_name", home.Sam.DisplayName, "Samuel")], Fields(sam[1]));
        Assert.Equal(["unlinked", "created"], alex.Select(c => c.Action));
        Assert.All([.. sam, .. alex], c => Assert.Equal((home.Alex.Id, home.Alex.DisplayName), (c.PersonId, c.PersonName)));
        // Which sign-in it was is nobody's business but the provider's.
        Assert.Equal([("sign_in", "linked", null)], Fields(alex[0]));
    }

    [Fact]
    public async Task Paging_neither_repeats_nor_skips()
    {
        using var home = await CreateAsync(fixture);
        var fund = await home.AddAsync(AccountKind.Super);
        for (var i = 1; i <= 60; i++) await home.RecordAsync(fund, Day(2026, 3, 1), i);

        var first = await home.GetAsync<ListChangesResponse>($"/prospera/v1/changes?record_id={fund.Id}");
        var second = await home.GetAsync<ListChangesResponse>($"/prospera/v1/changes?record_id={fund.Id}&page_token={Uri.EscapeDataString(first.NextPageToken)}");

        Assert.Equal((50, 11), (first.Changes.Count, second.Changes.Count));
        Assert.Equal(61, first.Changes.Concat(second.Changes).Select(c => c.Id).Distinct().Count());
        Assert.Empty(second.NextPageToken);
        await home.Client.CallRawAsync(HttpMethod.Get, "/prospera/v1/changes?page_token=nonsense").AssertRefusedAsync(StatusCode.InvalidArgument);
    }
}
