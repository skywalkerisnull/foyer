using Feeding.Data;
using Feeding.Models.Environment;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Services.Ambient;

/// <summary>Read access to captured ambient readings (latest + history).</summary>
public sealed class EnvironmentService
{
    private readonly IDbContextFactory<FeedingContext> _factory;
    public EnvironmentService(IDbContextFactory<FeedingContext> factory) => _factory = factory;

    /// <summary>The most recent reading for each channel (from the last 24h).</summary>
    public async Task<List<EnvironmentReading>> GetLatestPerChannelAsync()
    {
        using var ctx = _factory.CreateDbContext();
        var since = DateTime.UtcNow.AddDays(-1);
        var recent = await ctx.EnvironmentReadings.Where(r => r.RecordedAt >= since).ToListAsync();
        return recent
            .GroupBy(r => r.Channel)
            .Select(g => g.OrderByDescending(r => r.RecordedAt).First())
            .OrderBy(r => r.Channel)
            .ToList();
    }

    public async Task<List<EnvironmentReading>> GetReadingsInRangeAsync(DateTime fromUtc, DateTime toUtc, int? channel = null)
    {
        using var ctx = _factory.CreateDbContext();
        var q = ctx.EnvironmentReadings.Where(r => r.RecordedAt >= fromUtc && r.RecordedAt <= toUtc);
        if (channel is { } ch) q = q.Where(r => r.Channel == ch);
        return await q.OrderBy(r => r.RecordedAt).ToListAsync();
    }
}
