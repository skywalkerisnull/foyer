using System.Xml.Linq;
using Feeding.Data;
using Feeding.Models.Persistence;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Services.Persistence;

/// <summary>
/// Stores the DataProtection key ring in Postgres (via <see cref="FeedingContext"/>)
/// so keys persist across container restarts/deploys. Hand-rolled over EF to
/// avoid the DataProtection.EntityFrameworkCore package (which fights the app's
/// EF Core 9 / .NET 10 version mix). The key ring is read once at startup and
/// written only when a new key is generated, so EF overhead is negligible.
/// </summary>
public sealed class PostgresXmlRepository : IXmlRepository
{
    private readonly IDbContextFactory<FeedingContext> _factory;

    public PostgresXmlRepository(IDbContextFactory<FeedingContext> factory) => _factory = factory;

    public IReadOnlyCollection<XElement> GetAllElements()
    {
        using var ctx = _factory.CreateDbContext();
        return ctx.DataProtectionKeys
            .AsNoTracking()
            .Select(k => k.Xml)
            .ToList()
            .Select(xml => XElement.Parse(xml))
            .ToList();
    }

    public void StoreElement(XElement element, string friendlyName)
    {
        using var ctx = _factory.CreateDbContext();
        ctx.DataProtectionKeys.Add(new DataProtectionKeyRecord
        {
            FriendlyName = friendlyName ?? string.Empty,
            Xml = element.ToString(SaveOptions.DisableFormatting),
        });
        ctx.SaveChanges();
    }
}
