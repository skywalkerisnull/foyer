using Foyer.Host.Auth;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Grpc.AspNetCore.Server;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Microsoft.AspNetCore.WebUtilities;

namespace Foyer.Host.Home;

/// <summary>What's on (ADR-0012): the household's answers and each subject's, from the same configuration as its settings.</summary>
internal sealed class HouseholdFeatures(ModuleSet modules, IConfiguration configuration, LiveSettings live, HouseholdSettings settings) : IFeatures, IFeatureChoices
{
    public static string KeyOf(Feature feature, string subject) => $"{feature.Key}:{subject}";

    public bool On(string feature) => On(Find(feature));

    public bool On(string feature, string subject)
    {
        var found = Find(feature);
        if (!FeatureSubject.IsId(subject)) throw new ArgumentException("That isn't the id of anything a feature could be for.", nameof(subject));
        // Only what was chosen, not something the container was given: the settings page wouldn't know of it.
        return On(found) && !(found.ForEach && live.TryGet(KeyOf(found, subject), out var said) && said == "false");
    }

    /// <summary>The title of the first of what an address needs that's off, or null when it can be used.</summary>
    public string? Off(EndpointMetadataCollection? address) =>
        address?.GetOrderedMetadata<NeedsFeatureAttribute>().Select(n => Find(n.Feature)).FirstOrDefault(f => !On(f))?.Title;

    public static string Says(string title) => $"{title} is turned off in Foyer's settings.";

    public Task ForgetAsync(string module, string subject, CancellationToken ct) => settings.ForgetAsync(module, subject, ct);

    // Not said by its part yet, in a container of its own: what it's listed as.
    private bool On(Feature feature) => bool.TryParse(configuration[feature.Key], out var on) ? on : feature.On;

    private Feature Find(string id) => modules.Features.TryGetValue(id, out var found) ? found.Feature : throw new ArgumentException($"There's no feature called '{id}'.", nameof(id));
}

/// <summary>Refuses what needs a feature that's off, in the container the part runs in. By then they're known to be someone who could otherwise have it.</summary>
internal static class FeatureGate
{
    public static void UseFeatures(this WebApplication app) => app.Use(async (context, next) =>
    {
        var address = context.GetEndpoint()?.Metadata;
        // The API's own methods are FeatureInterceptor's.
        if (address?.GetMetadata<GrpcMethodMetadata>() is not null || context.RequestServices.GetRequiredService<HouseholdFeatures>().Off(address) is not { } title)
        {
            await next(context);
        }
        else if (await SentChanges.IsRepeatAsync(context))
        {
            // Saved while it was on, and the answer lost: "not sent" would have it logged twice.
            context.Response.StatusCode = StatusCodes.Status204NoContent;
        }
        else if (AuthSetup.IsApiRequest(context.Request))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(new { code = (int)StatusCode.FailedPrecondition, message = HouseholdFeatures.Says(title), details = Array.Empty<object>() }, context.RequestAborted);
        }
        else if (HttpMethods.IsPost(context.Request.Method) && context.Request.Headers.ContainsKey(SentChanges.Header))
        {
            // Logged on a phone before it knew: it stays in the phone's queue, saying why (js/offline.js).
            context.Response.Redirect(QueryHelpers.AddQueryString("/", new Dictionary<string, string?> { ["error"] = HouseholdFeatures.Says(title), ["keep"] = "1" }));
        }
        else
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
        }
    });

    /// <summary>A typing mistake stops the container starting, rather than failing whoever opens the page. (<see cref="ModuleSet"/> has seen to the tabs.)</summary>
    public static void CheckFeatures(this WebApplication app)
    {
        var modules = app.Services.GetRequiredService<ModuleSet>();
        foreach (var address in ((IEndpointRouteBuilder)app).DataSources.SelectMany(d => d.Endpoints))
        {
            if (address.Metadata.GetOrderedMetadata<NeedsFeatureAttribute>().FirstOrDefault(n => !modules.Features.ContainsKey(n.Feature)) is { } wrong) throw new InvalidOperationException($"{address.DisplayName} needs a feature called '{wrong.Feature}', and there's none.");
        }

        using var scope = app.Services.CreateScope();
        var subjects = scope.ServiceProvider.GetServices<IFeatureSubjects>().Select(s => s.Module).ToList();
        foreach (var part in modules.Here.Select(m => m.Info).Where(m => m.Switches?.Any(f => f.ForEach) == true))
        {
            if (subjects.Count(s => s == part.Id) != 1) throw new InvalidOperationException($"{part.Id} has features for each of something, so it registers one IFeatureSubjects.");
        }
    }
}

/// <summary>The same for the API's methods, however they're called.</summary>
internal sealed class FeatureInterceptor(HouseholdFeatures features) : Interceptor
{
    public override Task<TResponse> UnaryServerHandler<TRequest, TResponse>(TRequest request, ServerCallContext context, UnaryServerMethod<TRequest, TResponse> continuation) => continuation(request, Checked(context));
    public override Task<TResponse> ClientStreamingServerHandler<TRequest, TResponse>(IAsyncStreamReader<TRequest> requests, ServerCallContext context, ClientStreamingServerMethod<TRequest, TResponse> continuation) => continuation(requests, Checked(context));
    public override Task ServerStreamingServerHandler<TRequest, TResponse>(TRequest request, IServerStreamWriter<TResponse> responses, ServerCallContext context, ServerStreamingServerMethod<TRequest, TResponse> continuation) => continuation(request, responses, Checked(context));
    public override Task DuplexStreamingServerHandler<TRequest, TResponse>(IAsyncStreamReader<TRequest> requests, IServerStreamWriter<TResponse> responses, ServerCallContext context, DuplexStreamingServerMethod<TRequest, TResponse> continuation) => continuation(requests, responses, Checked(context));

    private ServerCallContext Checked(ServerCallContext context) =>
        features.Off(context.GetHttpContext().GetEndpoint()?.Metadata) is { } title ? throw RpcErrors.FailedPrecondition(HouseholdFeatures.Says(title)) : context;
}
