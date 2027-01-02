using System.Net;
using System.Text.RegularExpressions;
using Feeding.Contracts.V1;
using Foyer.Tests;
using Google.Api;
using Grpc.AspNetCore.Server;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Feeding.Module.Tests.Api;

public partial class BoundaryTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IReadOnlyList<Google.Protobuf.Reflection.ServiceDescriptor> Services =>
        [.. new[] { FeedsReflection.Descriptor, MeasurementsReflection.Descriptor, EventsReflection.Descriptor, NappiesReflection.Descriptor, SleepReflection.Descriptor, MedicinesReflection.Descriptor, TodayReflection.Descriptor, TimelineReflection.Descriptor, VitaminDReflection.Descriptor, FormulaReflection.Descriptor, ChartsReflection.Descriptor, FoodsReflection.Descriptor, MealsReflection.Descriptor, ServingsReflection.Descriptor, ReactionsReflection.Descriptor, PlansReflection.Descriptor, RoomReflection.Descriptor, LumenReflection.Descriptor, BabyReflection.Descriptor, FilesReflection.Descriptor }.SelectMany(f => f.Services)];

    [Fact]
    public async Task Every_route_comes_from_a_proto_and_every_method_has_one()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        var routes = app.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("/feeding/v1", StringComparison.Ordinal)).ToList();
        Assert.All(routes, r => Assert.True(r.Metadata.GetMetadata<GrpcMethodMetadata>() is not null, r.RoutePattern.RawText + " isn't from a proto."));
        var methods = Services.SelectMany(s => s.Methods).ToList();
        Assert.All(methods, m => Assert.True(m.GetOptions()?.GetExtension(AnnotationsExtensions.Http) is not null, m.FullName + " has no address."));
        Assert.Equal(methods.Select(m => m.FullName).Order(), routes.Select(r => r.Metadata.GetMetadata<GrpcMethodMetadata>()!.Method.FullName.Trim('/').Replace('/', '.')).Order());
    }

    /// <summary>What's sent twice, as a phone does when no answer came, is made once: so whatever makes something takes an id from whoever sends it.</summary>
    [Fact]
    public void Whatever_makes_something_takes_an_id_for_it()
    {
        var makes = Services.SelectMany(s => s.Methods).Where(m => m.Name.StartsWith("Create", StringComparison.Ordinal) || m.Name is "StartSleep" or "Ask").ToList();
        Assert.True(makes.Count >= 13);
        Assert.All(makes, m => Assert.True(m.InputType.FindFieldByName("client_id") is not null || m.InputType.Fields.InDeclarationOrder().Any(f => f.FieldType == Google.Protobuf.Reflection.FieldType.Message && !f.IsRepeated && f.MessageType.FindFieldByName("client_id") is not null),
            m.FullName + " takes no client_id."));
    }

    [Fact]
    public async Task Only_those_who_may_open_the_part_get_an_answer()
    {
        await using var app = await FeedingApp.StartAsync(containers);
        using var stranger = app.NewBrowser();
        using var child = await app.ApiAsync("child");
        using var nobody = await app.ApiAsync("nobody");
        foreach (var path in (string[])["feeds", "nappies", "sleeps", "medicines", "doses", "measurements", "events", "vitamin-d", "formula-guide", "today", "timeline", "charts/days", "charts/doses", "charts/growth", "charts/solids", "charts/room", "baby", "files/export?kind=1", "lumen", "lumen/preview", "lumen/conversations", "foods", "food-kinds", "allergens", "meals"])
        {
            Assert.Equal(HttpStatusCode.Unauthorized, await stranger.StatusAsync(HttpMethod.Get, path));
            Assert.Equal(HttpStatusCode.NotFound, await child.StatusAsync(HttpMethod.Get, path));
            Assert.Equal(HttpStatusCode.Forbidden, await nobody.StatusAsync(HttpMethod.Get, path));
        }
    }

    [Fact]
    public async Task The_same_services_answer_grpc_itself_under_the_same_rules()
    {
        // gRPC without TLS needs HTTP/2 alone on the port.
        await using var app = await FeedingApp.StartAsync(containers, null, "--Kestrel:EndpointDefaults:Protocols=Http2");
        FeedService.FeedServiceClient Client(HttpClient like) => new(GrpcChannel.ForAddress(app.Address, new()
        {
            HttpHandler = new UnderThePart(like.DefaultRequestHeaders.Authorization?.ToString()),
        }));
        using var adult = await app.ApiAsync();
        using var child = await app.ApiAsync("child");
        var made = (await Client(adult).CreateFeedAsync(new() { Feed = new() { Breast = true } }, cancellationToken: Ct)).Feed;
        Assert.Equal(made, Assert.Single((await Client(adult).ListFeedsAsync(new(), cancellationToken: Ct)).Feeds));
        var wrong = await Assert.ThrowsAsync<RpcException>(async () => await Client(adult).CreateFeedAsync(new() { Feed = new() }, cancellationToken: Ct));
        Assert.Equal(StatusCode.InvalidArgument, wrong.StatusCode);
        await Assert.ThrowsAsync<RpcException>(async () => await Client(child).ListFeedsAsync(new(), cancellationToken: Ct));
        // Nor is there a way round the part's gate.
        await Assert.ThrowsAsync<RpcException>(async () => await new FeedService.FeedServiceClient(GrpcChannel.ForAddress(app.Address)).ListFeedsAsync(new(), cancellationToken: Ct));
    }

    [Fact]
    public void Pages_have_no_way_round_the_api()
    {
        Assert.Empty(ApiOnly.Offenders(typeof(FeedingModule).Assembly));
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "buf.yaml"))) root = Path.GetDirectoryName(root)!;
        var web = Path.Combine(root, "src/Modules/Feeding.Module/Web");
        Assert.All(Directory.EnumerateFiles(web, "*", SearchOption.AllDirectories), f => Assert.False(Behind().IsMatch(File.ReadAllText(f)), f + " uses the data or a service itself."));
    }

    [GeneratedRegex(@"Feeding\.(Data|Services|Models|Helpers)\b|FeedingContext|GrpcService|DbContext|Npgsql")]
    private static partial Regex Behind();

    private sealed class UnderThePart(string? authorization) : DelegatingHandler(new SocketsHttpHandler())
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            request.RequestUri = new UriBuilder(request.RequestUri!) { Path = "/feeding" + request.RequestUri!.AbsolutePath }.Uri;
            if (authorization is not null) request.Headers.TryAddWithoutValidation("Authorization", authorization);
            return base.SendAsync(request, ct);
        }
    }
}
