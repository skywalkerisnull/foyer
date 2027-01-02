using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Microsoft.EntityFrameworkCore;
using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;
using Npgsql;

namespace Mise.Server.Data;

/// <summary>
/// What a phone sends is done once, by Foyer (Infrastructure/SentChanges.cs there). But a container can stop after something was recorded and before that's said, and the next does it again.
/// So each call a page makes to Mise's own API has a number of its own, from the phone's id, and it's written down in the same transaction as what the call records.
/// </summary>
internal sealed class DoneOnceHandler(IHttpContextAccessor accessor) : DelegatingHandler
{
    public const string Header = "X-Mise-Once";
    private static readonly object Calls = new();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // A page does the same calls in the same order each time it's sent the same form.
        if (request.Method != HttpMethod.Get && accessor.HttpContext is { } context && Foyer.SentIds.Of(context.Request) is { } change)
        {
            var call = context.Items[Calls] as int? ?? 0;
            context.Items[Calls] = call + 1;
            request.Headers.Add(Header, new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{change}:{call}"))).AsSpan(0, 16)).ToString());
        }

        return base.SendAsync(request, cancellationToken);
    }
}

/// <summary>
/// Answers a call that was done before without doing it again. Only those that would record something twice: the others say the same thing again, or find it done.
/// What's answered then is empty, but for which meal was made: its dishes are added to it.
/// </summary>
internal sealed class DoneOnce(MiseDbContext db, TimeProvider clock) : Interceptor
{
    /// <summary>As long as a home may have Foyer remember what phones sent.</summary>
    private static readonly TimeSpan Kept = TimeSpan.FromDays(365);
    private static readonly HashSet<Type> Adds =
    [
        typeof(CreateMealEntryRequest), typeof(PlanSavedMealRequest), typeof(PlanMealAcrossDaysRequest), typeof(CreateFreezerBatchRequest), typeof(UpdateFreezerBatchRequest), typeof(AddRecipeNoteRequest),
    ];

    public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(TRequest request, ServerCallContext context, UnaryServerMethod<TRequest, TResponse> continuation)
    {
        if (!Adds.Contains(typeof(TRequest)) || !Guid.TryParse(context.GetHttpContext().Request.Headers[DoneOnceHandler.Header], out var id)) return await continuation(request, context);
        if (await db.SentChanges.AnyAsync(c => c.Id == id, context.CancellationToken)) return Before<TResponse>(id);
        var now = clock.GetUtcNow();
        var old = now - Kept;
        await db.SentChanges.Where(c => c.ReceivedAt < old).ExecuteDeleteAsync(context.CancellationToken);
        db.Once = new() { Id = id, ReceivedAt = now };
        try
        {
            return await continuation(request, context);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, TableName: "sent_changes" })
        {
            // Another did it in the meantime, and nothing of this one was kept.
            return Before<TResponse>(id);
        }
    }

    private static TResponse Before<TResponse>(Guid id)
    {
        var answer = Activator.CreateInstance<TResponse>();
        // Empty, and not missing: what's asked over HTTP is the one thing in it, and nothing at all can't be read.
        if (answer is IMessage all) foreach (var field in all.Descriptor.Fields.InFieldNumberOrder().Where(f => f is { FieldType: FieldType.Message, IsRepeated: false })) field.Accessor.SetValue(all, field.MessageType.Parser.ParseFrom(Array.Empty<byte>()));
        if (answer is CreateMealEntryResponse made) made.Entry = new() { Id = id.ToString() };
        return answer;
    }
}
