using Feeding.Contracts.V1;
using Feeding.Data;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Module.Api;

/// <summary>
/// Which child a call is about, settled before its method runs. A request with <c>baby_id</c> is about one, and nothing in it can then read
/// or write another's. One without is about none, and fails if it tries.
/// </summary>
internal sealed class WhoseInterceptor(IDbContextFactory<FeedingContext> contexts) : Interceptor
{
    public const string Field = "baby_id";

    /// <summary>What's shared by every child, or is about the children themselves. Any other request must have the field: a test looks.</summary>
    public static readonly IReadOnlySet<MessageDescriptor> AboutNoChild = new HashSet<MessageDescriptor>
    {
        ListBabiesRequest.Descriptor, CreateBabyRequest.Descriptor, DeleteBabyRequest.Descriptor, RestoreBabyRequest.Descriptor,
        ListFoodKindsRequest.Descriptor, DeleteFoodRequest.Descriptor, DeleteMealRequest.Descriptor, DeleteMedicineRequest.Descriptor,
        GetRoomRequest.Descriptor, ListRoomTemperaturesRequest.Descriptor, GetLumenRequest.Descriptor,
    };

    public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(TRequest request, ServerCallContext context, UnaryServerMethod<TRequest, TResponse> continuation)
    {
        using var whose = request is IMessage message && message.Descriptor.FindFieldByName(Field) is { } field
            ? WhoseRecords.Of(await OneAsync((int)field.Accessor.GetValue(message), context.CancellationToken))
            : WhoseRecords.Nobody();
        return await continuation(request, context);
    }

    private async Task<int> OneAsync(int said, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (said != 0) return await db.Babies.AnyAsync(b => b.Id == said, ct) ? said : throw Problems.NotFound("Child");
        if (await db.Babies.Where(b => !b.PutAway).Select(b => b.Id).Take(2).ToListAsync(ct) is [var only]) return only;
        var problems = new Problems();
        problems.Add(Field, "Say which child.");
        problems.ThrowIfAny();
        return 0;
    }
}
