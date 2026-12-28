using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace Foyer.Host.Home;

/// <summary>Reads <c>home</c> itself, in whichever container it's asked, so a part answers alike whole and split.</summary>
internal sealed class People(NpgsqlDataSource data) : IPeople
{
    private (HomePeople People, IReadOnlyDictionary<string, Guid> BySubject)? read;

    public async Task<HomePeople> AllAsync(CancellationToken ct = default) => (await ReadAsync(ct)).People;

    public async Task<HomePerson?> MeAsync(ClaimsPrincipal user, CancellationToken ct = default)
    {
        if (PeopleRules.Read(user) is not { } signIn) return null;
        var (people, bySubject) = await ReadAsync(ct);
        return bySubject.TryGetValue(signIn.Subject, out var id) ? people.Find(id) : null;
    }

    private async Task<(HomePeople People, IReadOnlyDictionary<string, Guid> BySubject)> ReadAsync(CancellationToken ct)
    {
        if (read is { } already) return already;
        var (everyone, bySubject) = (new List<HomePerson>(), new Dictionary<string, Guid>(StringComparer.Ordinal));
        // The version before may be adding people still, without a membership.
        await using var command = data.CreateCommand("""
            SELECT p.id, p.name, p.colour, coalesce(m.kind, CASE p.signed_in_as_adult WHEN true THEN 1 WHEN false THEN 2 ELSE p.role END)::int2, p.birth_year, p.subject
            FROM home.people p LEFT JOIN home.memberships m ON m.person_id = p.id ORDER BY p.role, p.created_at, p.id
            """);
        await using var rows = await command.ExecuteReaderAsync(ct);
        while (await rows.ReadAsync(ct))
        {
            var id = rows.GetGuid(0);
            var subject = rows.IsDBNull(5) ? null : rows.GetString(5);
            everyone.Add(new(id, rows.GetString(1), rows.GetInt16(2), (PersonKind)rows.GetInt16(3), rows.IsDBNull(4) ? null : rows.GetInt16(4), subject is not null));
            if (subject is not null) bySubject[subject] = id;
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
