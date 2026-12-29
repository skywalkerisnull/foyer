using System.Collections.Frozen;
using Foyer.Host.Auth;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Grpc.AspNetCore.Server;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Microsoft.AspNetCore.WebUtilities;

namespace Foyer.Host.Home;

/// <summary>What's on (ADR-0012): the household's answers and each subject's, which are settings like any other: a subject's can only narrow the household's (ADR-0019).</summary>
internal sealed class HouseholdFeatures(ModuleSet modules, SettingsReader settings, HouseholdSettings house) : IFeatures, IFeatureChoices
{
    /// <summary>As the settings were declared: they're asked for with every tab of every page.</summary>
    private readonly FrozenDictionary<string, Setting<bool>> all = modules.Settings.Where(s => modules.Features.ContainsKey(s.Setting.Id)).ToFrozenDictionary(s => s.Setting.Id, s => (Setting<bool>)s.Setting, StringComparer.Ordinal);

    /// <summary>A feature as a setting.</summary>
    public static Setting<bool> SettingOf(Feature feature) =>
        (Setting<bool>)(Setting.Flag(feature.Id, feature.Key, feature.Title, feature.Description, feature.On) with { Lowest = feature.ForEach ? SettingLevel.Subject : SettingLevel.Household, Narrowing = true, AsksFirst = feature.AsksFirst });

    public bool On(string feature) => settings.Get(Find(feature));

    public bool On(string feature, string subject)
    {
        var found = Find(feature);
        if (!FeatureSubject.IsId(subject)) throw new ArgumentException("That isn't the id of anything a feature could be for.", nameof(subject));
        return settings.Get(found, Whom.For(subject));
    }

    /// <summary>The title of the feature that keeps a setting away, or null when none does.</summary>
    /// <param name="subject">For one of what its part looks after.</param>
    public string? Hides(Setting setting, string? subject = null) => setting.Feature is { } its && !(subject is null ? On(its) : On(its, subject)) ? Find(its).Title : null;

    /// <summary>The settings that are of use, and what's said of those that aren't.</summary>
    public (IReadOnlyList<(string Part, Setting Setting)> Shown, IEnumerable<Contracts.Home.V1.HiddenSettings> Hidden) Sort(IEnumerable<(string Part, Setting Setting)> settings)
    {
        var of = settings.ToLookup(s => Hides(s.Setting) is not null);
        return ([.. of[false]], from s in of[true] group s.Setting.Title by (s.Part, s.Setting.Feature) into g
                                select new Contracts.Home.V1.HiddenSettings { Part = g.Key.Part, Feature = g.Key.Feature, Title = Find(g.Key.Feature!).Title, Settings = { g } });
    }

    /// <summary>Said instead of changing one that isn't listed: from a page opened before the feature was turned off.</summary>
    public void Check(Setting setting, string? subject = null)
    {
        if (Hides(setting, subject) is { } title) throw RpcErrors.FailedPrecondition(Says(title));
    }

    /// <summary>The title of the first of what an address needs that's off, or null when it can be used.</summary>
    public string? Off(EndpointMetadataCollection? address) =>
        address?.GetOrderedMetadata<NeedsFeatureAttribute>().Select(n => Find(n.Feature)).FirstOrDefault(f => !On(f.Id))?.Title;

    public static string Says(string title) => $"{title} is turned off in Foyer's settings.";

    public Task ForgetAsync(string module, string subject, CancellationToken ct) => house.ForgetAsync(module, subject, ct);

    private Setting<bool> Find(string id) => all.TryGetValue(id, out var found) ? found : throw new ArgumentException($"There's no feature called '{id}'.", nameof(id));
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
        var says = scope.ServiceProvider.GetServices<ISaysWhatChanges>().Select(s => s.Module).ToList();
        foreach (var part in modules.Here.Select(m => m.Info).Where(m => modules.Settings.Any(s => s.Part == m.Id && s.Setting.AsksFirst)))
        {
            if (says.Count(s => s == part.Id) != 1) throw new InvalidOperationException($"{part.Id} has settings that ask first, so it registers one ISaysWhatChanges.");
        }

        var subjects = scope.ServiceProvider.GetServices<IFeatureSubjects>().Select(s => s.Module).ToList();
        foreach (var part in modules.Here.Select(m => m.Info).Where(m => modules.HasSubjects(m.Id)))
        {
            if (subjects.Count(s => s == part.Id) != 1) throw new InvalidOperationException($"{part.Id} has settings for each of something, so it registers one IFeatureSubjects.");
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
