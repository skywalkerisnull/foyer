using Foyer.Contracts.Home.V1;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Connections;

[Authorize(Policy = Policies.Member)]
internal sealed class ConnectionsGrpcService(ConnectionStore store, HomeAssistantLink house, Microsoft365Link microsoft, AccessTokens tokens, HomeDbContext db, IAuthorizationService authorization) : ConnectionsService.ConnectionsServiceBase
{
    public override async Task<ListConnectionsResponse> ListConnections(ListConnectionsRequest request, ServerCallContext context)
    {
        var made = await store.OfAsync(await MeAsync(context), context.CancellationToken);
        return new() { Connections = { (await OfferedAsync(context)).Select(id => ToContract(id, made.FirstOrDefault(c => c.Service == id))) } };
    }

    public override async Task<TestConnectionResponse> TestConnection(TestConnectionRequest request, ServerCallContext context)
    {
        var (person, ct) = (await WhoseAsync(request.Id, context), context.CancellationToken);
        var connection = await store.FindAsync(request.Id, person, ct) ?? throw RpcErrors.NotFound("Connection");
        try
        {
            await (request.Id == ConnectionStore.HomeAssistant ? house.CheckAsync(connection, ct) : microsoft.CheckAsync(connection, ct));
        }
        catch (ConnectionException)
        {
            // How it is now says it.
        }

        return new() { Connection = await NowAsync(request.Id, person, ct) };
    }

    public override async Task<DisconnectResponse> Disconnect(DisconnectRequest request, ServerCallContext context)
    {
        var (person, ct) = (await WhoseAsync(request.Id, context), context.CancellationToken);
        if (await store.FindAsync(request.Id, person, ct) is { } connection) tokens.Forget(connection.Id);
        await store.RemoveAsync(request.Id, person);
        return new();
    }

    [Authorize(Policy = Policies.Adult)]
    public override async Task<ConnectHomeAssistantResponse> ConnectHomeAssistant(ConnectHomeAssistantRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        if (HomeAssistantLink.Read(request.Address) is not { } address) throw RpcErrors.Invalid("address", "Give its address, like http://192.168.1.20:8123.");
        var token = request.Token.Trim();
        if (token.Length is 0 or > 1000 || token.Any(c => c is <= ' ' or > '~')) throw RpcErrors.Invalid("token", "Paste the token from Home Assistant.");
        try
        {
            await store.SaveAsync(ConnectionStore.HomeAssistant, null, await house.TryAsync(address, token, ct), address, token, ct);
        }
        catch (ConnectionException ex)
        {
            throw RpcErrors.Invalid("address", ex.Message);
        }

        return new() { Connection = await NowAsync(ConnectionStore.HomeAssistant, null, ct) };
    }

    public override async Task<BeginMicrosoft365Response> BeginMicrosoft365(BeginMicrosoft365Request request, ServerCallContext context)
    {
        var person = await WhoseAsync(ConnectionStore.Microsoft365, context);
        if (!Uri.TryCreate(request.ReturnTo, UriKind.Absolute, out _)) throw RpcErrors.Invalid("return_to", "Say where to come back to.");
        var (address, handshake) = await SayAsync(() => microsoft.BeginAsync(person!.Value, request.ReturnTo, context.CancellationToken));
        return new() { Address = address, Handshake = handshake };
    }

    public override async Task<FinishMicrosoft365Response> FinishMicrosoft365(FinishMicrosoft365Request request, ServerCallContext context)
    {
        var (person, ct) = (await WhoseAsync(ConnectionStore.Microsoft365, context), context.CancellationToken);
        if (request.Code.Length == 0) throw RpcErrors.Invalid("code", "Microsoft didn't say yes.");
        await SayAsync(async () =>
        {
            await microsoft.FinishAsync(person!.Value, PeopleRules.Read(context.GetHttpContext().User)!.Subject, request.Handshake, request.State, request.Code, ct);
            return true;
        });
        return new() { Connection = await NowAsync(ConnectionStore.Microsoft365, person, ct) };
    }

    private static async Task<T> SayAsync<T>(Func<Task<T>> ask)
    {
        try
        {
            return await ask();
        }
        catch (ConnectionException ex)
        {
            throw RpcErrors.Invalid("connection", ex.Message);
        }
    }

    private async Task<List<string>> OfferedAsync(ServerCallContext context)
    {
        var offered = new List<string>();
        if (microsoft.IsOffered) offered.Add(ConnectionStore.Microsoft365);
        // The house's, so for whoever manages the house.
        if ((await authorization.AuthorizeAsync(context.GetHttpContext().User, Policies.Adult)).Succeeded) offered.Add(ConnectionStore.HomeAssistant);
        return offered;
    }

    /// <summary>Whose a service is: null for the household's. One that isn't theirs to touch doesn't exist.</summary>
    private async Task<Guid?> WhoseAsync(string service, ServerCallContext context)
    {
        if (!(await OfferedAsync(context)).Contains(service)) throw RpcErrors.NotFound("Connection");
        return service == ConnectionStore.HomeAssistant ? null : await MeAsync(context) ?? throw RpcErrors.FailedPrecondition("Sign in to Foyer once first.");
    }

    private async Task<Guid?> MeAsync(ServerCallContext context) => PeopleRules.Read(context.GetHttpContext().User) is { } signIn
        ? await db.People.Where(p => p.Subject == signIn.Subject).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(context.CancellationToken) : null;

    private async Task<Connection> NowAsync(string service, Guid? person, CancellationToken ct) => ToContract(service, await store.FindAsync(service, person, ct));

    private static Connection ToContract(string service, ConnectionEntity? c) => new()
    {
        Id = service, Shared = service == ConnectionStore.HomeAssistant,
        Name = service == ConnectionStore.HomeAssistant ? "Home Assistant" : "Microsoft 365",
        About = service == ConnectionStore.HomeAssistant ? "For the whole house: how things around it are, and telling it what's happening in Foyer."
            : "Your own account. Foyer reads your calendars and never changes them. The family sees only when you're busy, until you share more.",
        State = c is null ? ConnectionState.NotConnected : c.State switch { ConnectionEntity.Working => ConnectionState.Working, ConnectionEntity.Failing => ConnectionState.NotAnswering, _ => ConnectionState.NeedsAgain },
        Account = c?.Account ?? "", Address = c?.Address ?? "", ConnectedAt = c?.ConnectedAt.ToTimestamp(), WorkedAt = c?.WorkedAt?.ToTimestamp(),
    };
}
