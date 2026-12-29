using Foyer.Host.Home;
using Npgsql;

namespace Foyer.Host.Infrastructure;

/// <summary>
/// A form post sent from a phone's queue of changes made offline carries the change's id. When the answer to one is lost the
/// phone sends it again: the second is answered 204 without being done. One that failed is forgotten, so it can be tried again.
/// It's the container that does the work that remembers, not one that passes it on. Another person's id is nobody's: they hear nothing of it.
/// </summary>
internal sealed class SentChanges(RequestDelegate next, Parts.ModuleSet modules, ISettings settings, NpgsqlDataSource data)
{
    public const string Header = "X-Foyer-Change";

    public async Task InvokeAsync(HttpContext context)
    {
        if (IdOf(context.Request) is not { } id
            || (Parts.PartGate.PartOf(context.Request.Path, modules) is { } part && modules.Remote.ContainsKey(part)))
        {
            await next(context);
            return;
        }

        await using (var keep = Command(data, "WITH old AS (DELETE FROM home.sent_changes WHERE received_at < now() - make_interval(days => $3)) INSERT INTO home.sent_changes (id, received_at, sent_by) VALUES ($1, now(), $2) ON CONFLICT DO NOTHING", id, context))
        {
            keep.Parameters.Add(new() { Value = settings.Get(ServerSettings.SentChangesKept) });
            if (await keep.ExecuteNonQueryAsync(context.RequestAborted) == 0)
            {
                if (await IsTheirsAsync(id, context) == false) await next(context);
                else context.Response.StatusCode = StatusCodes.Status204NoContent;
                return;
            }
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
            if (!done)
            {
                await using var forget = data.CreateCommand("DELETE FROM home.sent_changes WHERE id = $1");
                forget.Parameters.Add(new() { Value = id });
                await forget.ExecuteNonQueryAsync(CancellationToken.None);
            }
        }
    }

    private static bool Refused(string to) => to.IndexOf('?') is >= 0 and var at && Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(to[at..].Split('#')[0]).ContainsKey("error");

    /// <summary>Whether this is a change the same person sent before and that was done, for what would refuse it before it gets here.</summary>
    public static async Task<bool> IsRepeatAsync(HttpContext context) => IdOf(context.Request) is { } id && await IsTheirsAsync(id, context) == true;

    private static Guid? IdOf(HttpRequest request) => HttpMethods.IsPost(request.Method) && Guid.TryParse(request.Headers[Header], out var id) ? id : null;

    // Null when there's no such change. One from before senders were kept is anybody's: calling it new could do it twice.
    private static async Task<bool?> IsTheirsAsync(Guid id, HttpContext context)
    {
        await using var command = Command(context.RequestServices.GetRequiredService<NpgsqlDataSource>(), "SELECT sent_by IS NULL OR sent_by IS NOT DISTINCT FROM $2 FROM home.sent_changes WHERE id = $1", id, context);
        return await command.ExecuteScalarAsync(context.RequestAborted) as bool?;
    }

    private static NpgsqlCommand Command(NpgsqlDataSource data, string sql, Guid id, HttpContext context)
    {
        var command = data.CreateCommand(sql);
        command.Parameters.Add(new() { Value = id });
        command.Parameters.Add(new() { Value = (object?)Home.PeopleRules.Read(context.User)?.Subject ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
        return command;
    }
}
