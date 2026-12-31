using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mise.Server.Auth;
using Mise.Server.Data;

namespace Mise.Server.Recipes;

/// <summary>What a photo's two files are called where files are kept (Foyer's ADR-0024), and which there should be.</summary>
internal sealed class RecipePhotoFiles(MiseDbContext db) : IFilesInUse
{
    public static string Large(Guid photo) => $"recipe-photos/{photo}/large.jpg";
    public static string Small(Guid photo) => $"recipe-photos/{photo}/small.jpg";
    public static string[] Both(Guid photo) => [Large(photo), Small(photo)];

    public string Part => MiseModule.Id;
    public DbContext Db => db;

    public async Task<IReadOnlySet<string>> NamesAsync(CancellationToken ct) => (await db.RecipePhotos.Select(p => p.Id).ToListAsync(ct)).SelectMany(Both).ToHashSet(StringComparer.Ordinal);
}

/// <summary>Whether adding a photo is offered: to whoever may change recipes, and only when there's somewhere to keep one.</summary>
public sealed class PhotosOffered([FromKeyedServices(MiseModule.Id)] IFiles files)
{
    public bool Anywhere => files.AreKept;
    public bool To(ClaimsPrincipal user) => files.AreKept && user.May(MisePolicies.Recipes);
}
