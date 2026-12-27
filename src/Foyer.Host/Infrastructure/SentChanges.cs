using Npgsql;

namespace Foyer.Host.Infrastructure;

/// <summary>
/// A form post sent from a phone's queue of changes made offline carries the change's id. When the answer to one is lost the
/// phone sends it again: the second is answered 204 without being done. One that failed is forgotten, so it can be tried again.
/// It's the container that does the work that remembers, not one that passes it on.
/// </summary>
internal sealed class SentChanges(RequestDelegate next, Parts.ModuleSet modules, NpgsqlDataSource data)
{
    public const string Header = "X-Foyer-Change";

    public async Task InvokeAsync(HttpContext context)
    {
        if (!HttpMethods.IsPost(context.Request.Method) || !Guid.TryParse(context.Request.Headers[Header], out var id)
            || (Parts.PartGate.PartOf(context.Request.Path, modules) is { } part && modules.Remote.ContainsKey(part)))
        {
            await next(context);
            return;
        }

        if (await RunAsync("WITH old AS (DELETE FROM home.sent_changes WHERE received_at < now() - interval '60 days') INSERT INTO home.sent_changes (id, received_at) VALUES ($1, now()) ON CONFLICT DO NOTHING", id, context.RequestAborted) == 0)
        {
            context.Response.StatusCode = StatusCodes.Status204NoContent;
            return;
        }

        var done = false;
        try
        {
            await next(context);
            // A form refused goes back to its page with error= in the address: not done either, and the phone has to hear why if this answer is lost.
            done = context.Response.StatusCode < 400 && !Refused(context.Response.Headers.Location.ToString());
        }
        finally
        {
            if (!done) await RunAsync("DELETE FROM home.sent_changes WHERE id = $1", id, CancellationToken.None);
        }
    }

    private static bool Refused(string to) => to.IndexOf('?') is >= 0 and var at && Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(to[at..].Split('#')[0]).ContainsKey("error");

    private async Task<int> RunAsync(string sql, Guid id, CancellationToken ct)
    {
        await using var command = data.CreateCommand(sql);
        command.Parameters.Add(new NpgsqlParameter { Value = id });
        return await command.ExecuteNonQueryAsync(ct);
    }
}
