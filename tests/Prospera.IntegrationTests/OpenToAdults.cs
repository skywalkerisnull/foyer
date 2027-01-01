using Foyer.Host.Parts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Foyer.Tests;

/// <summary>
/// Prospera starts closed (<c>StartsClosed</c>). Most tests are about what's in it, so they have it open to adults, as Settings can. In the tests of who
/// gets in, it is as it starts.
/// </summary>
internal static class ProsperaOpen
{
    public static IServiceCollection OpenProsperaToAdults(this IServiceCollection services) => services.AddHostedService<Opener>();

    private sealed class Opener(NpgsqlDataSource data, PartsStore parts) : IHostedService
    {
        public async Task StartAsync(CancellationToken cancellationToken)
        {
            // Split, the front may not have written the row yet, and a server may have read the parts just before.
            while (true)
            {
                await using (var open = data.CreateCommand("UPDATE home.parts SET let_in_only = false WHERE id = 'prospera'")) await open.ExecuteNonQueryAsync(cancellationToken);
                parts.Forget();
                try
                {
                    if ((await parts.AllAsync(cancellationToken)).GetValueOrDefault("prospera") is { LetInOnly: false }) return;
                }
                catch (PartsUnknownException)
                {
                    // On a busy machine the database can take longer than a page would wait. It's asked again.
                }

                await Task.Delay(50, cancellationToken);
            }
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
