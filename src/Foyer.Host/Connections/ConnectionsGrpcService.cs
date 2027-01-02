using Foyer.Contracts.Home.V1;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Connections;

[Authorize(Policy = Policies.Member)]
internal sealed class ConnectionsGrpcService(ConnectionStore store, HomeAssistantLink house, IEnumerable<CalendarLink> links, AccessTokens tokens, HomeDbContext db, IConfiguration configuration, IAuthorizationService authorization) : ConnectionsService.ConnectionsServiceBase
{
    public override async Task<ListConnectionsResponse> ListConnections(ListConnectionsRequest request, ServerCallContext context)
    {
        var made = await store.OfAsync(await MeAsync(context), context.CancellationToken);
        var setUp = await OfferedAsync(context);
        // One made while it was set up can still be seen, and removed.
        var gone = links.Select(l => l.Service).Concat(await ManagesTheHouseAsync(context) ? [ConnectionStore.HomeAssistant] : []).Where(s => !setUp.Contains(s) && made.Any(c => c.Service == s)).ToList();
        return new()
        {
            Connections = { setUp.Select(id => ToContract(id, made.FirstOrDefault(c => c.Service == id))), gone.Select(id => { var c = ToContract(id, made.First(c => c.Service == id)); c.NotOffered = true; return c; }) },
            GoogleNotSetUp = !setUp.Contains(ConnectionStore.Google) && ServersOwn.Names(configuration, RunsFoyer.Key, context.GetHttpContext().User),
        };
    }

    public override async Task<TestConnectionResponse> TestConnection(TestConnectionRequest request, ServerCallContext context)
    {
        var (person, ct) = (await WhoseAsync(request.Id, context, made: true), context.CancellationToken);
        var connection = await store.FindAsync(request.Id, person, ct) ?? throw RpcErrors.NotFound("Connection");
        try
        {
            await (request.Id == ConnectionStore.HomeAssistant ? house.CheckAsync(connection, ct) : Link(request.Id).CheckAsync(connection, ct));
        }
        catch (ConnectionException)
        {
            // How it is now says it.
        }

        return new() { Connection = await NowAsync(request.Id, person, ct) };
    }

    [OnlyReads("Who may look is never kept from them.")]
    public override async Task<DisconnectResponse> Disconnect(DisconnectRequest request, ServerCallContext context)
    {
        var (person, ct) = (await WhoseAsync(request.Id, context, made: true), context.CancellationToken);
        if (await store.FindAsync(request.Id, person, ct) is { } connection) tokens.Forget(connection.Id);
        await store.RemoveAsync(request.Id, person);
        return new();
    }

    [Authorize(Policy = Policies.Adult)]
    public override async Task<ConnectHomeAssistantResponse> ConnectHomeAssistant(ConnectHomeAssistantRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        if (ManyHomes.Are(configuration)) throw RpcErrors.FailedPrecondition("Home Assistant can't be connected here: it's on a home's own network, and this Foyer isn't.");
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
        var (address, handshake) = await BeginAsync(ConnectionStore.Microsoft365, request.ReturnTo, context);
        return new() { Address = address, Handshake = handshake };
    }

    public override async Task<FinishMicrosoft365Response> FinishMicrosoft365(FinishMicrosoft365Request request, ServerCallContext context) =>
        new() { Connection = await FinishAsync(ConnectionStore.Microsoft365, request.Handshake, request.State, request.Code, context) };

    public override async Task<BeginGoogleResponse> BeginGoogle(BeginGoogleRequest request, ServerCallContext context)
    {
        var (address, handshake) = await BeginAsync(ConnectionStore.Google, request.ReturnTo, context);
        return new() { Address = address, Handshake = handshake };
    }

    public override async Task<FinishGoogleResponse> FinishGoogle(FinishGoogleRequest request, ServerCallContext context) =>
        new() { Connection = await FinishAsync(ConnectionStore.Google, request.Handshake, request.State, request.Code, context) };

    private async Task<(string Address, string Handshake)> BeginAsync(string service, string returnTo, ServerCallContext context)
    {
        var person = await WhoseAsync(service, context);
        if (!Uri.TryCreate(returnTo, UriKind.Absolute, out _)) throw RpcErrors.Invalid("return_to", "Say where to come back to.");
        return await SayAsync(() => Link(service).BeginAsync(person!.Value, returnTo, context.CancellationToken));
    }

    private async Task<Connection> FinishAsync(string service, string handshake, string state, string code, ServerCallContext context)
    {
        var (person, ct) = (await WhoseAsync(service, context), context.CancellationToken);
        var link = Link(service);
        if (code.Length == 0) throw RpcErrors.Invalid("code", $"{(service == ConnectionStore.Google ? "Google" : "Microsoft")} didn't say yes.");
        await SayAsync(async () =>
        {
            await link.FinishAsync(person!.Value, PeopleRules.Read(context.GetHttpContext().User)!.Subject, handshake, state, code, ct);
            return true;
        });
        return await NowAsync(service, person, ct);
    }

    private CalendarLink Link(string service) => links.First(l => l.Service == service);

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
        var offered = (await links.OfferedAsync(context.CancellationToken)).Select(l => l.Service).ToList();
        // The house's, so for whoever manages the house.
        if (!ManyHomes.Are(configuration) && await ManagesTheHouseAsync(context)) offered.Add(ConnectionStore.HomeAssistant);
        return offered;
    }

    private async Task<bool> ManagesTheHouseAsync(ServerCallContext context) => (await authorization.AuthorizeAsync(context.GetHttpContext().User, Policies.Adult)).Succeeded;

    /// <summary>Whose a service is: null for the household's. One that isn't theirs to touch doesn't exist.</summary>
    /// <param name="made">One connected before its service stopped being set up can still be tried and taken away.</param>
    private async Task<Guid?> WhoseAsync(string service, ServerCallContext context, bool made = false)
    {
        var offered = (await OfferedAsync(context)).Contains(service);
        if (!offered && !(made && (links.Any(l => l.Service == service) || (service == ConnectionStore.HomeAssistant && await ManagesTheHouseAsync(context))))) throw RpcErrors.NotFound("Connection");
        if (service == ConnectionStore.HomeAssistant) return null;
        var me = await MeAsync(context) ?? throw RpcErrors.FailedPrecondition("Sign in to Foyer once first.");
        return offered || await store.FindAsync(service, me, context.CancellationToken) is not null ? me : throw RpcErrors.NotFound("Connection");
    }

    private async Task<Guid?> MeAsync(ServerCallContext context) => PeopleRules.Read(context.GetHttpContext().User) is { } signIn
        ? await db.People.Where(p => p.Subject == signIn.Subject).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(context.CancellationToken) : null;

    private async Task<Connection> NowAsync(string service, Guid? person, CancellationToken ct) => ToContract(service, await store.FindAsync(service, person, ct));

    private static Connection ToContract(string service, ConnectionEntity? c) => new()
    {
        Id = service, Shared = service == ConnectionStore.HomeAssistant,
        Name = service switch { ConnectionStore.HomeAssistant => "Home Assistant", ConnectionStore.Google => "Google Calendar", _ => "Microsoft 365" },
        About = service == ConnectionStore.HomeAssistant ? "For the whole house: how things around it are, and telling it what's happening in Foyer."
            : "Your own account. Foyer reads your calendars and never changes them. The family sees only when you're busy, until you share more.",
        State = c is null ? ConnectionState.NotConnected : c.State switch { ConnectionEntity.Working => ConnectionState.Working, ConnectionEntity.Failing => ConnectionState.NotAnswering, _ => ConnectionState.NeedsAgain },
        Account = c?.Account ?? "", Address = c?.Address ?? "", ConnectedAt = c?.ConnectedAt.ToTimestamp(), WorkedAt = c?.WorkedAt?.ToTimestamp(),
    };
}
