using Foyer.Contracts.Home.V1;

namespace Foyer.Host.Home;

/// <summary>The API, for Foyer's own pages.</summary>
public sealed class HomeClient(HttpClient http) : ApiClient(http)
{
    public async Task<IReadOnlyList<Person>> PeopleAsync(CancellationToken ct = default) => (await SendAsync<ListPeopleResponse>(HttpMethod.Get, "v1/people", null, ct)).People;
    public Task<Person> PersonAsync(string id, CancellationToken ct = default) => SendAsync<Person>(HttpMethod.Get, "v1/people/" + Uri.EscapeDataString(id), null, ct);
    public Task<Person> SaveAsync(Person person, CancellationToken ct = default) => person.Id.Length == 0
        ? SendAsync<Person>(HttpMethod.Post, "v1/people", person, ct)
        : SendAsync<Person>(HttpMethod.Put, "v1/people/" + Uri.EscapeDataString(person.Id), person, ct);
    public Task RemoveAsync(string id, CancellationToken ct = default) => SendAsync<DeletePersonResponse>(HttpMethod.Delete, "v1/people/" + Uri.EscapeDataString(id), null, ct);
    public async Task<IReadOnlyList<Part>> PartsAsync(CancellationToken ct = default) => (await SendAsync<ListPartsResponse>(HttpMethod.Get, "v1/parts", null, ct)).Parts;
    public Task<Part> SetPartAsync(string id, bool on, bool? adultsOnly, CancellationToken ct = default)
    {
        var change = new UpdatePartRequest { On = on };
        if (adultsOnly is { } said) change.AdultsOnly = said;
        return SendAsync<Part>(HttpMethod.Put, "v1/parts/" + Uri.EscapeDataString(id), change, ct);
    }
}
