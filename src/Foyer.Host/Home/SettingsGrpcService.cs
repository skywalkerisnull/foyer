using System.Globalization;
using Foyer.Contracts.Home.V1;
using Foyer.Host.Data;
using Foyer.Host.Infrastructure;
using Foyer.Host.Lumen;
using Foyer.Host.Parts;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Contract = Foyer.Contracts.Home.V1.Setting;

namespace Foyer.Host.Home;

[Authorize(Policy = Policies.Adult)]
internal sealed class SettingsGrpcService(HouseholdSettings settings, SettingsReader reader, ModuleSet modules, LettingIn letting, Models.ModelChoices choices, PartsStore parts, PartsGateway gateway, HouseholdFeatures features, HomeDbContext db, TimeProvider clock, IConfiguration configuration) : SettingsService.SettingsServiceBase
{
    /// <summary>The parts closed to whoever is asking, once <see cref="InstalledAsync"/> has looked.</summary>
    private IReadOnlySet<string> closed = new HashSet<string>();

    public override async Task<ListSettingsResponse> ListSettings(ListSettingsRequest request, ServerCallContext context)
    {
        var rows = await settings.RowsAsync(context.CancellationToken);
        var ((installed, hidden), who) = (features.Sort((await InstalledAsync(context)).Where(s => rows.GetValueOrDefault(s.Setting.Id)?.Usual is not null)), await WhoAsync(context));
        var each = await EachAsync(installed, context);
        var response = new ListSettingsResponse { Settings = { installed.Select(s => ToContract(s.Part, s.Setting, rows.GetValueOrDefault(s.Setting.Id), who, each)) }, Hidden = { hidden, HiddenOfEach(installed, each) } };
        // What a part keeps itself is what the part says it is.
        var own = installed.Where(s => s.Setting.Takes == Takes.Converts).ToDictionary(s => s.Setting.Id, s => s.Part, StringComparer.Ordinal);
        var kept = await gateway.KeptAsync(context.GetHttpContext().User, [.. own.Values.Distinct(StringComparer.Ordinal)], context.CancellationToken);
        foreach (var setting in response.Settings.Where(s => own.ContainsKey(s.Id)))
        {
            if (kept.GetValueOrDefault(setting.Id) is not { } now) setting.ValueUnavailable = true;
            else
            {
                (setting.Value, setting.OwnPage, setting.ChangedAt) = (now.Value, now.Path, now.ChangedAt?.ToTimestamp());
                if (now.Value != setting.UsualValue) (setting.Chosen, setting.Source) = (now.Value, SettingSource.Household);
            }
        }

        return response;
    }

    public override async Task<UpdateSettingResponse> UpdateSetting(UpdateSettingRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        if ((await InstalledAsync(context)).FirstOrDefault(s => s.Setting.Id == request.Id) is not { Setting: { } setting } found) throw RpcErrors.NotFound("Setting");
        if ((await settings.RowsAsync(ct)).GetValueOrDefault(setting.Id)?.Usual is null) throw RpcErrors.FailedPrecondition("The part it belongs to hasn't started with this version yet.");
        if (!request.HasValue) throw RpcErrors.Invalid("value", "Say what it should be.");
        if (SettingRules.Twice(setting, request.Value) is { } twice) throw RpcErrors.Invalid("value", twice);
        if (OrderSeen.Of(setting, closed).Read(request.Value) is not { } value) throw RpcErrors.Invalid("value", SettingRefusal.Of(OrderSeen.Of(setting, closed), request.Value, reader.Work(setting, Whom.Home).Bounds, request.HasSubject ? From.Subject : From.Household));
        value = OrderSeen.Kept(setting, closed, value, reader.Work(setting, Whom.Home).Value);
        if (request.HasSubject) await SubjectAsync(found.Part, setting, request.Subject, context);
        features.Check(setting, request.HasSubject ? request.Subject : null);
        var who = await WhoAsync(context);
        // Whether it's theirs to change is said first, and by what changes it.
        if (SettingRules.MaySet(setting, From.Household, who) && await DeletesAsync(setting, value, ct) is var goes && goes > request.Deletes) throw RpcErrors.FailedPrecondition(LumenKeeping.Warns(goes));
        var crossed = SettingRules.MaySet(setting, From.Household, who) ? Crossed(setting, value, request.HasSubject ? request.Subject : null) : null;
        if (crossed is not null) throw RpcErrors.Invalid("value", crossed);
        return new() { Setting = await ChangeAsync(found.Part, setting, ct => request.HasSubject ? settings.ChooseAsync(setting, request.Subject, value, who, ct) : settings.ChooseAsync(setting, value, who, ct), who, context) };
    }

    public override async Task<GetSettingEffectResponse> GetSettingEffect(GetSettingEffectRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        if ((await InstalledAsync(context)).FirstOrDefault(s => s.Setting.Id == request.Id) is not { Setting: { } setting } found) throw RpcErrors.NotFound("Setting");
        var subject = request.HasSubject ? request.Subject : null;
        if (subject is not null) await SubjectAsync(found.Part, setting, subject, context);
        features.Check(setting, subject);
        var value = request.Back ? null : setting.Read(request.Value);
        if (value is null && !request.Back) throw RpcErrors.Invalid("value", SettingRefusal.Of(OrderSeen.Of(setting, closed), request.Value, reader.Work(setting, Whom.Home).Bounds, request.HasSubject ? From.Subject : From.Household));
        var goes = value is null ? 0 : await DeletesAsync(setting, value, ct);
        var effect = await SettingEffect.OfAsync(gateway, context.GetHttpContext().User, found.Part, setting, reader.Change(setting, value, subject), subject, ct);
        return new()
        {
            Deletes = goes, What = goes == 0 ? "" : LumenKeeping.What(goes), DeletesAt = goes == 0 ? null : Google.Protobuf.WellKnownTypes.Timestamp.FromDateTimeOffset(clock.GetUtcNow() + LumenKeeping.Grace),
            Says = effect.Says, Link = effect.Link, LinkTitle = effect.LinkTitle, Unchecked = effect.Unchecked,
        };
    }

    /// <summary>What's wrong with a change, or a putting back (null), that would leave a figure no more than the one it's to be more than (Setting.MoreThan).</summary>
    private string? Crossed(Foyer.Setting setting, string? value, string? subject)
    {
        var all = modules.Settings.Select(s => s.Setting).ToList();
        var upper = setting.MoreThan is null ? all.FirstOrDefault(s => s.MoreThan == setting.Id) : setting;
        if (upper is null) return null;
        var lower = all.First(s => s.Id == upper.MoreThan);
        var other = setting == upper ? lower : upper;
        var then = reader.Change(setting, value, subject).Then;

        // The home's change is also in force for whoever has their own of the other one and not of this.
        IEnumerable<string?> For() => subject is not null ? [subject] : reader.Kept.Rows.Where(r => r.Setting == other.Id && r.At == From.Subject && r.Says.Value is not null && reader.Kept.Says(setting.Id, From.Subject, null, r.Subject)?.Value is null).Select(r => (string?)r.Subject).Prepend(null);
        foreach (var one in For())
        {
            var others = reader.Work(other, one is null ? Whom.Home : Whom.For(one)).Value;
            var (more, less) = setting == upper ? (then, others) : (others, then);
            if (int.Parse(more, CultureInfo.InvariantCulture) > int.Parse(less, CultureInfo.InvariantCulture)) continue;
            return $"{upper.Title} has to be more than {lower.Title.ToLowerInvariant()}: {SettingWords.Of(upper, more)} isn't more than {SettingWords.Of(lower, less)}{(one is not null && subject is null ? ", which one of them has as their own" : "")}. Nothing was changed.";
        }

        return null;
    }

    private Task<int> DeletesAsync(Foyer.Setting setting, string value, CancellationToken ct) =>
        setting.Id == LumenSettings.TalksKept.Id ? LumenKeeping.WouldGoAsync(db, reader, value, clock.GetUtcNow(), ct) : Task.FromResult(0);

    public override async Task<ResetSettingResponse> ResetSetting(ResetSettingRequest request, ServerCallContext context)
    {
        if ((await InstalledAsync(context)).FirstOrDefault(s => s.Setting.Id == request.Id) is not { Setting: { } setting } found) throw RpcErrors.NotFound("Setting");
        if (request.HasSubject) await SubjectAsync(found.Part, setting, request.Subject, context);
        features.Check(setting, request.HasSubject ? request.Subject : null);
        var who = await WhoAsync(context);
        if (SettingRules.MaySet(setting, From.Household, who) && Crossed(setting, null, request.HasSubject ? request.Subject : null) is { } crossed) throw RpcErrors.Invalid("value", crossed);
        return new() { Setting = await ChangeAsync(found.Part, setting, ct => settings.PutBackAsync(OrderSeen.Of(setting, closed), request.HasChosen ? request.Chosen : null, who, ct, request.HasSubject ? request.Subject : null), who, context) };
    }

    private async Task SubjectAsync(string part, Foyer.Setting setting, string subject, ServerCallContext context)
    {
        if (setting.Lowest != SettingLevel.Subject) throw RpcErrors.Invalid("subject", $"{SettingRefusal.Named(setting)} is the same for everyone.");
        await gateway.SubjectAsync(context.GetHttpContext().User, part, subject, context.CancellationToken);
    }

    /// <summary>What each part looks after, asked of it as whoever is asking, and what was chosen for each.</summary>
    private sealed record Each(IReadOnlyDictionary<string, PartsGateway.Subjects?> Parts, IReadOnlyDictionary<(string Setting, string Subject), SubjectRow> Chosen)
    {
        public static readonly Each Unknown = new(new Dictionary<string, PartsGateway.Subjects?>(), new Dictionary<(string, string), SubjectRow>());
    }

    /// <summary>What isn't there for one of what a part looks after, when the feature is on for the rest.</summary>
    private IEnumerable<HiddenSettings> HiddenOfEach(IReadOnlyList<(string Part, Foyer.Setting Setting)> shown, Each each) =>
        from s in shown
        where s.Setting.Feature is not null && s.Setting.Lowest == SettingLevel.Subject
        from one in each.Parts.GetValueOrDefault(s.Part)?.Of ?? []
        let off = features.Hides(s.Setting, one.Id)
        where off is not null
        group s.Setting.Title by (s.Part, s.Setting.Feature, off, one.Id, one.Name) into g
        select new HiddenSettings { Part = g.Key.Part, Feature = g.Key.Feature, Title = g.Key.off, Subject = g.Key.Name, Settings = { g } };

    private async Task<Each> EachAsync(IReadOnlyList<(string Part, Foyer.Setting Setting)> which, ServerCallContext context)
    {
        var of = which.Where(s => s.Setting.Lowest == SettingLevel.Subject).Select(s => s.Part).Distinct(StringComparer.Ordinal).ToList();
        if (of.Count == 0) return Each.Unknown;
        var answers = await gateway.SubjectsAsync(context.GetHttpContext().User, context.CancellationToken, of.Count == 1 ? of[0] : null);
        return new(answers.ToDictionary(p => p.Part.Id, p => p.Answer), await settings.SubjectRowsAsync(context.CancellationToken));
    }

    private async Task<Contract> ChangeAsync(string part, Foyer.Setting setting, Func<CancellationToken, Task> act, Asker who, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        try
        {
            await act(ct);
        }
        catch (SettingNotTheirsException no)
        {
            throw RpcErrors.PermissionDenied(no.Message);
        }
        catch (SettingRefusedException no)
        {
            throw RpcErrors.Invalid("value", no.Message);
        }

        SettingRow? row = null;
        var each = Each.Unknown;
        try
        {
            each = await EachAsync([(part, setting)], context);
            row = (await settings.RowsAsync(ct)).GetValueOrDefault(setting.Id);
        }
        catch (Exception ex) when (ex is Npgsql.NpgsqlException or OperationCanceledException)
        {
            // It's saved, and in use here. Only who changed it, and whom else it could be for, can't be said.
        }

        return ToContract(part, setting, row, who, each);
    }

    public override async Task<ListSettingChangesResponse> ListSettingChanges(ListSettingChangesRequest request, ServerCallContext context)
    {
        var (user, ct) = (context.GetHttpContext().User, context.CancellationToken);
        closed = await letting.ClosedToAsync(user, ct);
        var changes = await SettingChanges.ReadAsync(db, modules, choices, SettingChanges.Theirs(modules, closed, Theirs(modules, closed, configuration)), request.Id, ct);
        // A child's name is its part's to say, and only to whom it's open.
        var names = changes.Any(c => c.Subject.Length > 0)
            ? (await gateway.SubjectsAsync(user, ct)).SelectMany(p => (p.Answer?.Of ?? []).Select(s => (Key: (p.Part.Id, s.Id), s.Name))).ToDictionary(s => s.Key, s => s.Name) : [];
        foreach (var change in changes.Where(c => c.Subject.Length > 0)) change.Subject = names.GetValueOrDefault((change.Part, change.Subject), "one of them");
        return new() { Changes = { changes } };
    }

    private async Task<Asker> WhoAsync(ServerCallContext context)
    {
        var (user, ct) = (context.GetHttpContext().User, context.CancellationToken);
        var me = PeopleRules.Read(user) is { } signIn ? await db.People.Where(p => p.Subject == signIn.Subject).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct) : null;
        return await Asker.OfAsync(user, me, configuration, parts, ct);
    }

    // Where Lumen isn't set up there's nothing to decide about it.
    private async Task<IReadOnlyList<(string Part, Foyer.Setting Setting)>> InstalledAsync(ServerCallContext context)
    {
        closed = await letting.ClosedToAsync(context.GetHttpContext().User, context.CancellationToken);
        return Theirs(modules, closed, configuration);
    }

    /// <summary>What there is to set, as far as this adult is concerned. Of a part closed to them, nothing: it could be what the part asks a model for, or how often (ADR-0013).</summary>
    internal static IReadOnlyList<(string Part, Foyer.Setting Setting)> Theirs(ModuleSet modules, IReadOnlySet<string> closed, IConfiguration configuration) =>
        [.. modules.Settings.Where(s => s.Part == ModuleSet.Home || modules.IsInstalled(s.Part))
            // Each person's notifications have a page of their own, and what's Foyer's alone will have.
            .Where(s => SettingRules.Holds(s.Setting, From.Household) && Notifications.NotificationSettings.KindOf(s.Setting.Id) is null)
            .Where(s => !closed.Contains(s.Part) && OrderSeen.Offered(s.Setting, closed) && (!Lumen.LumenSettings.IsOne(s.Setting) || Lumen.LumenOptions.IsSet(configuration)))];

    private Contract ToContract(string part, Foyer.Setting setting, SettingRow? row, Asker who, Each each)
    {
        var (worked, next) = (reader.Work(setting, Whom.Home), reader.WorkNext(setting).Value);
        var contract = new Contract
        {
            Id = setting.Id, Part = part, Title = setting.Title, Description = SettingWords.About(setting, reader), Kind = (Contracts.Home.V1.SettingKind)((int)setting.Kind + 1),
            Value = Seen(worked.Value), UsualValue = Seen(reader.Work(setting, Whom.Platform).Value), Least = worked.Bounds.Least, Most = worked.Bounds.Most, ChangedBy = row?.ChangedBy ?? "", ChangedAt = row?.ChangedAt?.ToTimestamp(),
            Source = (SettingSource)((int)worked.Of + 1), Fixed = worked.Locked is < From.Household, Everyday = setting.Everyday, Group = setting.Group, ForEachPerson = setting.Lowest >= SettingLevel.Person,
            Feature = modules.Features.ContainsKey(setting.Id), ForEachSubject = setting.Lowest == SettingLevel.Subject, OnlyOff = reader.Ignoring, Measure = setting.Measure,
        };
        var may = SettingRules.MaySet(setting, From.Household, who);
        // Fixed on, the home may still have it off, as it may for one child. Fixed off, there's nothing left to choose.
        contract.YoursToChange = may && (!contract.Fixed || setting.Narrowing && contract.UsualValue == "true") && Offered(worked.Value);
        if (!may && setting.Needs is { } needs) contract.Needs = modules.Known.SelectMany(m => m.Permissions ?? []).First(p => p.Id == needs).Title;
        if (row?.Value is { } chosen) contract.Chosen = Seen(chosen);
        if (next != worked.Value) contract.AfterRestart = Seen(next);
        contract.Choices.AddRange((OrderSeen.Of(setting, closed).Choices ?? []).Where(c => worked.Bounds.Choices?.Contains(c.Value, StringComparer.Ordinal) != false).Select(c => new SettingChoice { Value = c.Value, Name = c.Name }));
        if (!contract.ForEachSubject) return contract;
        var all = each.Parts.GetValueOrDefault(part);
        (contract.Noun, contract.SubjectsUnavailable) = (all?.Noun ?? "", all is null);
        foreach (var s in all?.Of ?? [])
        {
            if (features.Hides(setting, s.Id) is not null) continue;
            var (choice, theirs) = (each.Chosen.GetValueOrDefault((setting.Id, s.Id)), reader.Work(setting, Whom.For(s.Id)));
            // Of what's fixed for everyone, what can be turned off still may be for one.
            var one = new SettingSubject { Id = s.Id, Name = s.Name, Value = theirs.Value, ChangedBy = choice?.ChangedBy ?? "", ChangedAt = choice?.ChangedAt?.ToTimestamp(), YoursToChange = may && (setting.Narrowing || theirs.Locked is null) && Offered(theirs.Value) };
            if (choice is not null) one.Chosen = choice.Value;
            contract.Subjects.Add(one);
        }

        return contract;

        string Seen(string value) => OrderSeen.Value(setting, closed, value);

        // Started without what's stored, there's only turning off, and what's off has nothing left to offer.
        bool Offered(string inForce) => !reader.Ignoring || (setting.Kind == Foyer.SettingKind.Flag || setting.NoneIsOff) && !SettingRules.IsOff(setting, inForce);
    }
}
