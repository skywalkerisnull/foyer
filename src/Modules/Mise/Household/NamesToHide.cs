using Microsoft.EntityFrameworkCore;
using Mise.Server.Data;

namespace Mise.Server.Household;

/// <summary>Everybody's names, grown-ups' too, to keep from a model: a recipe, a timer, a question and a note can all have one in them.</summary>
public sealed class NamesToHide(MiseDbContext db, IPeople household)
{
    /// <summary>Null when they can't be had, and then nothing is sent.</summary>
    public async Task<Hidden?> AllAsync(CancellationToken ct)
    {
        try
        {
            var ours = await db.People.AsNoTracking().Select(p => new { p.Name, p.SubjectName }).ToListAsync(ct);
            var all = (await household.AllAsync(ct)).Everyone.Select(p => p.Name).Concat(ours.SelectMany(p => new[] { p.Name, p.SubjectName }));
            return new("person", [.. all.Where(n => n.Trim().Length > 0).SelectMany(n => new[] { n, n.Trim().Split(' ')[0] }).Distinct(StringComparer.Ordinal)]);
        }
#pragma warning disable CA1031 // Whatever the reason, without the names nothing goes.
        catch (Exception) when (!ct.IsCancellationRequested)
#pragma warning restore CA1031
        {
            return null;
        }
    }
}
