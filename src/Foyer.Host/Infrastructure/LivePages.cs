using System.Collections.Concurrent;
using Foyer.Host.Auth;
using Microsoft.AspNetCore.SignalR;

namespace Foyer.Host.Infrastructure;

/// <summary>One open connection of a live page.</summary>
/// <param name="Home">That of the sign-in it was opened with. It stays so, though another tab goes on to another home.</param>
/// <param name="Subject">Whose sign-in.</param>
/// <param name="Session">Which of their sessions in a browser; none for a program with a token, or a session that ends by itself.</param>
internal sealed record LivePage(Guid Home, string? Subject, Guid? Session);

/// <summary>
/// Every live page open in this container, of every part. Each hears of its own home's changes only (<see cref="LiveGroups"/>). A connection reads its sign-in once, as it's opened,
/// so when a session ends its connections have to be closed (<see cref="Close"/>), or it would go on hearing.
/// </summary>
internal sealed class LivePages : IHubFilter, ILivePages
{
    private readonly ConcurrentDictionary<string, (LivePage Page, HubCallerContext Connection)> open = new(StringComparer.Ordinal);

    public IReadOnlyCollection<Guid> Homes => open.Values.Select(o => o.Page.Home).ToHashSet();
    public IReadOnlyCollection<LivePage> Open => [.. open.Values.Select(o => o.Page)];

    public async Task OnConnectedAsync(HubLifetimeContext context, Func<HubLifetimeContext, Task> next)
    {
        // The one place where a connection gets its home. HomeGate said which, and nothing the page sent is asked. When pages say which home they were drawn for (step 15), it's compared here: another is refused, and so is one that doesn't say.
        var (home, connection) = (CurrentHome.Id, context.Context);
        open[connection.ConnectionId] = (new(home, connection.User?.FindFirst("sub")?.Value, KeptSignIns.SessionOf(connection.GetHttpContext())), connection);
        // Before the part's own, which says what it's at now: what changes after that is heard.
        await context.Hub.Groups.AddToGroupAsync(connection.ConnectionId, LiveGroups.Of(home), connection.ConnectionAborted);
        await next(context);
    }

    public async ValueTask<object?> InvokeMethodAsync(HubInvocationContext invocationContext, Func<HubInvocationContext, ValueTask<object?>> next)
    {
        if (!open.TryGetValue(invocationContext.Context.ConnectionId, out var here)) throw new HubException("This connection has ended.");
        using var _ = CurrentHome.Be(here.Page.Home);
        return await next(invocationContext);
    }

    public async Task OnDisconnectedAsync(HubLifetimeContext context, Exception? exception, Func<HubLifetimeContext, Exception?, Task> next)
    {
        open.TryRemove(context.Context.ConnectionId, out var was);
        using var _ = was.Page is { Home: var home } ? CurrentHome.Be(home) : CurrentHome.None();
        await next(context, exception);
    }

    /// <summary>Closes those in this container, and they hear nothing more. A page that's still open connects again by itself, with the sign-in its browser has by then.</summary>
    public void Close(Func<LivePage, bool> which)
    {
        foreach (var (id, (page, connection)) in open)
        {
            if (!which(page)) continue;
            open.TryRemove(id, out _);
            connection.Abort();
        }
    }
}
