using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Foyer.Host.Data;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Home;

/// <summary>Reads <c>home</c> itself, in whichever container it's asked, so a part answers alike whole and split.</summary>
internal sealed class People(IServiceScopeFactory scopes) : IPeople
{
    private (HomePeople People, IReadOnlyDictionary<string, Guid> BySubject)? read;

    public async Task<HomePeople> AllAsync(CancellationToken ct = default) => (await ReadAsync(ct)).People;

    public async Task<HomePerson?> MeAsync(ClaimsPrincipal user, CancellationToken ct = default)
    {
        if (PeopleRules.Read(user) is not { } signIn) return null;
        var (people, bySubject) = await ReadAsync(ct);
        return bySubject.TryGetValue(signIn.Subject, out var id) ? people.Find(id) : null;
    }

    public async Task<IReadOnlyDictionary<string, Guid>> WhoseAsync(IReadOnlyCollection<string> subjects, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(subjects);
        var asked = subjects.Distinct(StringComparer.Ordinal).ToArray();
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
        var whose = await db.People.Where(p => asked.Contains(p.Subject)).ToDictionaryAsync(p => p.Subject!, p => p.Id, StringComparer.Ordinal, ct);
        // One they came by at first, where another has taken its place since. By way of the person, who is this home's.
        var before = await (from s in db.SignIns join p in db.People on s.PersonId equals p.Id where asked.Contains(s.Subject) select new { s.Subject, p.Id }).ToListAsync(ct);
        foreach (var s in before) whose.TryAdd(s.Subject, s.Id);
        return whose;
    }

    private async Task<(HomePeople People, IReadOnlyDictionary<string, Guid> BySubject)> ReadAsync(CancellationToken ct)
    {
        if (read is { } already) return already;
        var (everyone, bySubject) = (new List<HomePerson>(), new Dictionary<string, Guid>(StringComparer.Ordinal));
        // On a connection of its own: a page's pieces may each ask something at once.
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HomeDbContext>();
        // The version before may be adding people still, without a membership.
        var rows = await (from p in db.People
                          from m in db.Memberships.Where(m => m.PersonId == p.Id).DefaultIfEmpty()
                          orderby p.Role, p.CreatedAt, p.Id
                          select new { p.Id, p.Name, p.Colour, p.BirthYear, p.Subject, p.SignedInAsAdult, p.Role, Kind = (short?)m!.Kind }).ToListAsync(ct);
        foreach (var p in rows)
        {
            everyone.Add(new(p.Id, p.Name, p.Colour, (PersonKind)(p.Kind ?? p.SignedInAsAdult switch { true => MembershipEntity.Adult, false => MembershipEntity.Child, null => p.Role }), p.BirthYear, p.Subject is not null));
            if (p.Subject is not null) bySubject[p.Subject] = p.Id;
        }

        var all = (new HomePeople(everyone, VersionOf(everyone)), bySubject);
        read = all;
        return all;
    }

    /// <summary>Worked out from what was read, so every container has the same without keeping count.</summary>
    public static string VersionOf(IReadOnlyList<HomePerson> everyone)
    {
        var said = new StringBuilder();
        foreach (var p in everyone) said.Append(CultureInfo.InvariantCulture, $"{p.Id:N}|{p.Name.Length}|{p.Name}|{p.Colour}|{(int)p.Kind}|{p.BirthYear}|{(p.SignsIn ? 1 : 0)};");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(said.ToString())))[..16];
    }
}
