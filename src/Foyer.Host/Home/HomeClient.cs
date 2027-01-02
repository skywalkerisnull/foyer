using Foyer.Contracts.Home.V1;

namespace Foyer.Host.Home;

/// <summary>The API, for Foyer's own pages.</summary>
public sealed class HomeClient(HttpClient http) : ApiClient(http)
{
    public async Task<IReadOnlyList<Person>> PeopleAsync(CancellationToken ct = default) => (await SendAsync<ListPeopleResponse>(HttpMethod.Get, "v1/people", null, ct)).People;
    public Task<Person> PersonAsync(string id, CancellationToken ct = default) => SendAsync<Person>(HttpMethod.Get, "v1/people/" + Uri.EscapeDataString(id), null, ct);
    public Task<Person> SaveAsync(Person person, CancellationToken ct = default) => person.Id.Length == 0
        ? SendAsync<Person>(HttpMethod.Post, "v1/people", person, ct)
        : SendAsync<Person>(HttpMethod.Put, "v1/people/" + Uri.EscapeDataString(person.Id), person, ct);
    public Task RemoveAsync(string id, CancellationToken ct = default) => SendAsync<DeletePersonResponse>(HttpMethod.Delete, "v1/people/" + Uri.EscapeDataString(id), null, ct);
    public Task<GetSignInResponse> SignInAsync(CancellationToken ct = default) => SendAsync<GetSignInResponse>(HttpMethod.Get, "v1/people/me/sign-in", null, ct);
    public Task ChooseAsync(string id, CancellationToken ct = default) => SendAsync<Person>(HttpMethod.Post, "v1/people/me/sign-in:choose", new ChoosePersonRequest { PersonId = id }, ct);
    /// <summary>Every merge waiting that this person may know of: their own too, which isn't theirs to answer.</summary>
    public async Task<IReadOnlyList<Merge>> MergesAsync(CancellationToken ct = default) => (await SendAsync<ListMergesResponse>(HttpMethod.Get, "v1/merges", null, ct)).Merges;
    public async Task<IReadOnlyList<Merge>> MergesToAnswerAsync(CancellationToken ct = default) => [.. (await MergesAsync(ct)).Where(m => m.YoursToAnswer)];
    public Task ApproveMergeAsync(string id, CancellationToken ct = default) => SendAsync<Person>(HttpMethod.Post, $"v1/merges/{Uri.EscapeDataString(id)}:approve", new ApproveMergeRequest(), ct);
    public Task DropMergeAsync(string id, CancellationToken ct = default) => SendAsync<DropMergeResponse>(HttpMethod.Delete, "v1/merges/" + Uri.EscapeDataString(id), null, ct);
    public Task<MergePeopleResponse> MergeAsync(string keep, string other, CancellationToken ct = default) => SendAsync<MergePeopleResponse>(HttpMethod.Post, $"v1/people/{Uri.EscapeDataString(keep)}:merge", new MergePeopleRequest { OtherId = other }, ct);
    public Task<ListPeopleToLinkResponse> PeopleToLinkAsync(CancellationToken ct = default) => SendAsync<ListPeopleToLinkResponse>(HttpMethod.Get, "v1/people-to-link", null, ct);
    public Task LinkPersonAsync(string part, string id, string person, CancellationToken ct = default) =>
        SendAsync<LinkPersonResponse>(HttpMethod.Post, $"v1/people-to-link/{Uri.EscapeDataString(part)}/{Uri.EscapeDataString(id)}:link", new LinkPersonRequest { PersonId = person }, ct);
    public Task ConfirmSignInAsync(string id, CancellationToken ct = default) => SendAsync<Person>(HttpMethod.Post, $"v1/people/{Uri.EscapeDataString(id)}/sign-in:confirm", new ConfirmSignInRequest(), ct);
    public Task<Person> MoveSignInAsync(string id, string to, CancellationToken ct = default) => SendAsync<Person>(HttpMethod.Post, $"v1/people/{Uri.EscapeDataString(id)}/sign-in:move", new MoveSignInRequest { ToId = to }, ct);
    public Task<PersonAccess> AccessAsync(string id, CancellationToken ct = default) => SendAsync<PersonAccess>(HttpMethod.Get, $"v1/people/{Uri.EscapeDataString(id)}/access", null, ct);
    public Task<PersonAccess> SetAccessAsync(string id, IDictionary<string, bool> changes, CancellationToken ct = default) =>
        SendAsync<PersonAccess>(HttpMethod.Patch, $"v1/people/{Uri.EscapeDataString(id)}/access", new UpdatePersonAccessRequest { Changes = { changes } }, ct);
    public Task<GetSetupResponse> SetupAsync(CancellationToken ct = default) => SendAsync<GetSetupResponse>(HttpMethod.Get, "v1/setup", null, ct);
    public Task SaySetupStepAsync(string id, SetupState state, CancellationToken ct = default) =>
        SendAsync<Contracts.Home.V1.SetupStep>(HttpMethod.Put, "v1/setup/steps/" + Uri.EscapeDataString(id), new UpdateSetupStepRequest { State = state }, ct);
    public Task<GetHomeExportResponse> HomeExportAsync(CancellationToken ct = default) => SendAsync<GetHomeExportResponse>(HttpMethod.Get, "v1/home/export", null, ct);
    public Task StartHomeExportAsync(CancellationToken ct = default) => SendAsync<StartHomeExportResponse>(HttpMethod.Post, "v1/home/export", new StartHomeExportRequest(), ct);
    public Task DeleteHomeExportAsync(CancellationToken ct = default) => SendAsync<DeleteHomeExportResponse>(HttpMethod.Delete, "v1/home/export", null, ct);
    public async Task<Closing> ClosingAsync(CancellationToken ct = default) => (await SendAsync<GetClosingResponse>(HttpMethod.Get, "v1/home/closing", null, ct)).Closing;
    public Task CloseHomeAsync(bool sure, CancellationToken ct = default) => SendAsync<CloseHomeResponse>(HttpMethod.Post, "v1/home/closing", new CloseHomeRequest { Sure = sure }, ct);
    public Task OpenHomeAgainAsync(CancellationToken ct = default) => SendAsync<OpenHomeAgainResponse>(HttpMethod.Delete, "v1/home/closing", null, ct);
    public Task<GetMovingResponse> MovingAsync(CancellationToken ct = default) => SendAsync<GetMovingResponse>(HttpMethod.Get, "v1/moving", null, ct);
    public Task PlanMoveAsync(PlanMoveRequest plan, CancellationToken ct = default) => SendAsync<PlanMoveResponse>(HttpMethod.Put, "v1/moving/plan", plan, ct);
    public Task CancelMoveAsync(CancellationToken ct = default) => SendAsync<CancelMoveResponse>(HttpMethod.Delete, "v1/moving/plan", null, ct);
    public Task<PreviewMoveResponse> PreviewMoveAsync(CancellationToken ct = default) => SendAsync<PreviewMoveResponse>(HttpMethod.Get, "v1/moving/preview", null, ct);
    /// <param name="to">The home they were shown.</param>
    public Task SwitchMoveAsync(string id, string to, CancellationToken ct = default) => SendAsync<SwitchMoveResponse>(HttpMethod.Post, "v1/moving:switch", new SwitchMoveRequest { Id = id, To = to }, ct);
    public Task TakeBackMoveAsync(string id, CancellationToken ct = default) => SendAsync<TakeBackMoveResponse>(HttpMethod.Post, "v1/moving:takeBack", new TakeBackMoveRequest { Id = id }, ct);
    public Task<GetHomeLivedInResponse> HomeLivedInAsync(string id, CancellationToken ct = default) => SendAsync<GetHomeLivedInResponse>(HttpMethod.Get, $"v1/moving/homes/{Uri.EscapeDataString(id)}", null, ct);
    public Task<ListMovingThingsResponse> MovingThingsAsync(CancellationToken ct = default) => SendAsync<ListMovingThingsResponse>(HttpMethod.Get, "v1/moving/things", null, ct);
    public Task SayMovingThingsAsync(SayMovingThingsRequest said, CancellationToken ct = default) => SendAsync<SayMovingThingsResponse>(HttpMethod.Post, "v1/moving/things", said, ct);
    public Task<ListMovingJobsResponse> MovingJobsAsync(CancellationToken ct = default) => SendAsync<ListMovingJobsResponse>(HttpMethod.Get, "v1/moving/jobs", null, ct);
    public Task AddMovingStartersAsync(IEnumerable<string> keys, CancellationToken ct = default) => SendAsync<AddMovingStartersResponse>(HttpMethod.Post, "v1/moving/jobs:start", new AddMovingStartersRequest { Keys = { keys } }, ct);
    public Task SaveMovingJobAsync(MovingJob job, CancellationToken ct = default) => job.Id.Length == 0
        ? SendAsync<MovingJob>(HttpMethod.Post, "v1/moving/jobs", job, ct)
        : SendAsync<MovingJob>(HttpMethod.Put, "v1/moving/jobs/" + Uri.EscapeDataString(job.Id), job, ct);
    public Task FinishMovingJobAsync(string id, bool done, CancellationToken ct = default) => SendAsync<FinishMovingJobResponse>(HttpMethod.Post, $"v1/moving/jobs/{Uri.EscapeDataString(id)}:finish", new FinishMovingJobRequest { Id = id, Done = done }, ct);
    public Task DeleteMovingJobAsync(string id, CancellationToken ct = default) => SendAsync<DeleteMovingJobResponse>(HttpMethod.Delete, "v1/moving/jobs/" + Uri.EscapeDataString(id), null, ct);
    public Task<GetTimeZoneResponse> TimeZoneAsync(CancellationToken ct = default) => SendAsync<GetTimeZoneResponse>(HttpMethod.Get, "v1/time-zone", null, ct);
    public Task<UpdateTimeZoneResponse> SetTimeZoneAsync(UpdateTimeZoneRequest change, CancellationToken ct = default) => SendAsync<UpdateTimeZoneResponse>(HttpMethod.Patch, "v1/time-zone", change, ct);
    public Task<GetWeatherResponse> WeatherAsync(string from = "", string to = "", CancellationToken ct = default) =>
        SendAsync<GetWeatherResponse>(HttpMethod.Get, $"v1/weather?from={Uri.EscapeDataString(from)}&to={Uri.EscapeDataString(to)}", null, ct);
    public async Task<IReadOnlyList<Town>> TownsAsync(string starts, bool homeClockFirst = false, CancellationToken ct = default) => (await SendAsync<FindTownsResponse>(HttpMethod.Post, "v1/weather/towns:find", new FindTownsRequest { Starts = starts, HomeClockFirst = homeClockFirst }, ct)).Towns;
    public async Task<WeatherPlace?> WeatherPlaceAsync(CancellationToken ct = default) => (await SendAsync<GetWeatherPlaceResponse>(HttpMethod.Get, "v1/weather/place", null, ct)).Place;
    public Task SetWeatherPlaceAsync(SetWeatherPlaceRequest place, CancellationToken ct = default) => SendAsync<SetWeatherPlaceResponse>(HttpMethod.Put, "v1/weather/place", place, ct);
    public Task<GetHouseWeatherResponse> HouseWeatherAsync(CancellationToken ct = default) => SendAsync<GetHouseWeatherResponse>(HttpMethod.Get, "v1/weather/house", null, ct);
    public Task SetWeatherSourceAsync(WeatherSource source, CancellationToken ct = default) => SendAsync<SetWeatherSourceResponse>(HttpMethod.Put, "v1/weather/source", source, ct);
    public Task ClearWeatherPlaceAsync(CancellationToken ct = default) => SendAsync<ClearWeatherPlaceResponse>(HttpMethod.Delete, "v1/weather/place", null, ct);
    public async Task<IReadOnlyList<Part>> PartsAsync(CancellationToken ct = default) => (await SendAsync<ListPartsResponse>(HttpMethod.Get, "v1/parts", null, ct)).Parts;
    public Task<Part> SetPartAsync(string id, bool on, bool? adultsOnly, bool? letInOnly, CancellationToken ct = default)
    {
        var change = new UpdatePartRequest { On = on };
        if (adultsOnly is { } said) change.AdultsOnly = said;
        if (letInOnly is { } only) change.LetInOnly = only;
        return SendAsync<Part>(HttpMethod.Put, "v1/parts/" + Uri.EscapeDataString(id), change, ct);
    }

    public Task<ListSettingsResponse> SettingsAsync(CancellationToken ct = default) => SendAsync<ListSettingsResponse>(HttpMethod.Get, "v1/settings", null, ct);
    /// <param name="subject">One of what its part looks after, or null for the household.</param>
    /// <param name="deletes">How many things they were told it would delete.</param>
    public Task ChooseSettingAsync(string id, string value, string? subject = null, CancellationToken ct = default, int deletes = 0)
    {
        var change = new UpdateSettingRequest { Value = value, Deletes = deletes };
        if (subject is not null) change.Subject = subject;
        return SendAsync<Contracts.Home.V1.Setting>(HttpMethod.Put, "v1/settings/" + Uri.EscapeDataString(id), change, ct);
    }

    /// <summary>What a change would do that isn't plain from what it's called.</summary>
    /// <param name="value">What it would be, or null for putting it back.</param>
    public Task<GetSettingEffectResponse> SettingEffectAsync(string id, string? value, string? subject = null, CancellationToken ct = default) =>
        SendAsync<GetSettingEffectResponse>(HttpMethod.Get, $"v1/settings/{Uri.EscapeDataString(id)}/effect?" + (value is null ? "back=true" : "value=" + Uri.EscapeDataString(value)) + (subject is null ? "" : "&subject=" + Uri.EscapeDataString(subject)), null, ct);

    /// <summary>What the household chose, or what was chosen for one subject, taken back.</summary>
    /// <param name="chosen">What it was seen to be, so that a newer choice isn't taken back unseen.</param>
    public Task ResetSettingAsync(string id, string? chosen, string? subject = null, CancellationToken ct = default)
    {
        var back = new ResetSettingRequest();
        if (chosen is not null) back.Chosen = chosen;
        if (subject is not null) back.Subject = subject;
        return SendAsync<Contracts.Home.V1.Setting>(HttpMethod.Post, $"v1/settings/{Uri.EscapeDataString(id)}:reset", back, ct);
    }

    /// <param name="id">One's alone, or empty for them all.</param>
    public async Task<IReadOnlyList<Contracts.Home.V1.PastChange>> SettingChangesAsync(string id, CancellationToken ct = default) =>
        (await SendAsync<ListSettingChangesResponse>(HttpMethod.Get, "v1/setting-changes?id=" + Uri.EscapeDataString(id), null, ct)).Changes;

    /// <summary>What whoever runs Foyer decides, and what there is to decide.</summary>
    public Task<ListRunningSettingsResponse> RunningAsync(CancellationToken ct = default) => SendAsync<ListRunningSettingsResponse>(HttpMethod.Get, "v1/running/settings", null, ct);
    public Task SayRunningAsync(string id, RunningWord says, RunningWord seen, CancellationToken ct = default) =>
        SendAsync<RunningSetting>(HttpMethod.Put, "v1/running/settings/" + Uri.EscapeDataString(id), new UpdateRunningSettingRequest { Says = says, Seen = seen }, ct);
    public Task KeepRunningAsync(string id, string trial, CancellationToken ct = default) =>
        SendAsync<RunningSetting>(HttpMethod.Post, $"v1/running/settings/{Uri.EscapeDataString(id)}:keep", new KeepRunningSettingRequest { Trial = trial }, ct);
    public Task<GoogleClient> GoogleClientAsync(CancellationToken ct = default) => SendAsync<GoogleClient>(HttpMethod.Get, "v1/running/google-client", null, ct);
    public Task SaveGoogleClientAsync(string id, string secret, CancellationToken ct = default) =>
        SendAsync<GoogleClient>(HttpMethod.Put, "v1/running/google-client", new UpdateGoogleClientRequest { ClientId = id, ClientSecret = secret }, ct);
    public Task RemoveGoogleClientAsync(CancellationToken ct = default) => SendAsync<DeleteGoogleClientResponse>(HttpMethod.Delete, "v1/running/google-client", null, ct);
    public async Task<IReadOnlyList<OutsideService>> ServicesAsync(CancellationToken ct = default) => (await SendAsync<ListServicesResponse>(HttpMethod.Get, "v1/running/services", null, ct)).Services;
    public Task<OutsideService> ServiceAsync(string id, CancellationToken ct = default) => SendAsync<OutsideService>(HttpMethod.Get, ServicePath(id), null, ct);
    public Task SaveServiceAsync(UpdateServiceRequest given, CancellationToken ct = default) => SendAsync<OutsideService>(HttpMethod.Put, ServicePath(given.Id), given, ct);
    public Task RemoveServiceAsync(string id, CancellationToken ct = default) => SendAsync<DeleteServiceResponse>(HttpMethod.Delete, ServicePath(id), null, ct);
    public Task KeepServiceAsync(string id, CancellationToken ct = default) => SendAsync<OutsideService>(HttpMethod.Post, ServicePath(id) + ":keep", new KeepServiceFromFilesRequest(), ct);
    public Task<TryServiceResponse> TryServiceAsync(string id, CancellationToken ct = default) => SendAsync<TryServiceResponse>(HttpMethod.Post, ServicePath(id) + ":try", new TryServiceRequest(), ct);
    private static string ServicePath(string id) => "v1/running/services/" + Uri.EscapeDataString(id);

    public async Task<IReadOnlyList<Contracts.Home.V1.PastChange>> RunningChangesAsync(string id, CancellationToken ct = default) =>
        (await SendAsync<ListRunningChangesResponse>(HttpMethod.Get, "v1/running/changes?id=" + Uri.EscapeDataString(id), null, ct)).Changes;

    /// <summary>What whoever is asking may choose for themselves.</summary>
    public Task<ListYourSettingsResponse> YourSettingsAsync(CancellationToken ct = default) => SendAsync<ListYourSettingsResponse>(HttpMethod.Get, "v1/people/me/settings", null, ct);
    /// <param name="value">Null to follow the household again.</param>
    public Task ChooseYourSettingAsync(string id, string? value, CancellationToken ct = default)
    {
        var change = new UpdateYourSettingRequest();
        if (value is not null) change.Value = value;
        return SendAsync<YourSetting>(HttpMethod.Put, "v1/people/me/settings/" + Uri.EscapeDataString(id), change, ct);
    }

    public Task<ListConnectionsResponse> ConnectionsAsync(CancellationToken ct = default) => SendAsync<ListConnectionsResponse>(HttpMethod.Get, "v1/connections", null, ct);
    public Task TestConnectionAsync(string id, CancellationToken ct = default) =>
        SendAsync<Connection>(HttpMethod.Post, $"v1/connections/{Uri.EscapeDataString(id)}/test", new TestConnectionRequest(), ct);
    public Task DisconnectAsync(string id, CancellationToken ct = default) => SendAsync<DisconnectResponse>(HttpMethod.Delete, "v1/connections/" + Uri.EscapeDataString(id), null, ct);
    public Task ConnectHomeAssistantAsync(string address, string token, CancellationToken ct = default) =>
        SendAsync<Connection>(HttpMethod.Put, "v1/connections/home-assistant", new ConnectHomeAssistantRequest { Address = address, Token = token }, ct);
    public Task<BeginMicrosoft365Response> BeginMicrosoft365Async(string returnTo, CancellationToken ct = default) =>
        SendAsync<BeginMicrosoft365Response>(HttpMethod.Post, "v1/connections/microsoft-365/begin", new BeginMicrosoft365Request { ReturnTo = returnTo }, ct);
    public Task FinishMicrosoft365Async(string handshake, string state, string code, CancellationToken ct = default) =>
        SendAsync<Connection>(HttpMethod.Post, "v1/connections/microsoft-365/finish", new FinishMicrosoft365Request { Handshake = handshake, State = state, Code = code }, ct);

    public Task<BeginGoogleResponse> BeginGoogleAsync(string returnTo, CancellationToken ct = default) =>
        SendAsync<BeginGoogleResponse>(HttpMethod.Post, "v1/connections/google/begin", new BeginGoogleRequest { ReturnTo = returnTo }, ct);
    public Task FinishGoogleAsync(string handshake, string state, string code, CancellationToken ct = default) =>
        SendAsync<Connection>(HttpMethod.Post, "v1/connections/google/finish", new FinishGoogleRequest { Handshake = handshake, State = state, Code = code }, ct);

    /// <summary>Work about the home from every part. No days said is a week.</summary>
    public Task<ListAroundHouseResponse> AroundAsync(CancellationToken ct = default, int days = 0, bool mine = false) => SendAsync<ListAroundHouseResponse>(HttpMethod.Get, $"v1/around?days={days}&mine={(mine ? "true" : "false")}", null, ct);
    public Task<ListCalendarEntriesResponse> CalendarEntriesAsync(string first, string last, CancellationToken ct = default) =>
        SendAsync<ListCalendarEntriesResponse>(HttpMethod.Get, $"v1/calendar?first_day={Uri.EscapeDataString(first)}&last_day={Uri.EscapeDataString(last)}", null, ct);
    public Task<ListCalendarsResponse> CalendarsAsync(CancellationToken ct = default) => SendAsync<ListCalendarsResponse>(HttpMethod.Get, "v1/calendars", null, ct);
    public Task<Contracts.Home.V1.Calendar> AddCalendarAsync(string address, string name, CalendarSharing sharing, CancellationToken ct = default) =>
        SendAsync<Contracts.Home.V1.Calendar>(HttpMethod.Post, "v1/calendars", new CreateCalendarRequest { Address = address, Name = name, Sharing = sharing }, ct);
    public Task RemoveCalendarAsync(string id, CancellationToken ct = default) => SendAsync<DeleteCalendarResponse>(HttpMethod.Delete, "v1/calendars/" + Uri.EscapeDataString(id), null, ct);
    public Task ShareCalendarAsync(string id, CalendarSharing sharing, CancellationToken ct = default) =>
        SendAsync<Contracts.Home.V1.Calendar>(HttpMethod.Patch, "v1/calendars/" + Uri.EscapeDataString(id), new UpdateCalendarRequest { Sharing = sharing }, ct);

    public Task<SearchResponse> SearchAsync(string words, CancellationToken ct = default, IEnumerable<string>? parts = null) => SendAsync<SearchResponse>(HttpMethod.Post, "v1/search", new SearchRequest { Q = words, Parts = { parts ?? [] } }, ct);
    public Task<ListAttentionResponse> AttentionAsync(CancellationToken ct = default, IEnumerable<string>? parts = null) => SendAsync<ListAttentionResponse>(HttpMethod.Get, "v1/attention" + (parts is null ? "" : "?" + string.Join('&', parts.Select(p => "parts=" + Uri.EscapeDataString(p)))), null, ct);

    public Task ClearAttentionAsync(IEnumerable<string> keys, bool all = false, CancellationToken ct = default) => SendAsync<ClearAttentionResponse>(HttpMethod.Post, "v1/attention:clear", new ClearAttentionRequest { Keys = { keys }, All = all }, ct);
    /// <summary>Where it is, or empty when it's no longer there.</summary>
    public async Task<string> OpenAttentionAsync(string key, CancellationToken ct = default) => (await SendAsync<OpenAttentionResponse>(HttpMethod.Post, "v1/attention:open", new OpenAttentionRequest { Key = key }, ct)).Path;
    public Task PutBackAttentionAsync(IEnumerable<string> keys, CancellationToken ct = default) => SendAsync<PutBackAttentionResponse>(HttpMethod.Post, "v1/attention:putBack", new PutBackAttentionRequest { Keys = { keys } }, ct);

    public async Task<IReadOnlyList<Assistant>> AssistantsAsync(CancellationToken ct = default) => (await SendAsync<ListAssistantsResponse>(HttpMethod.Get, "v1/assistants", null, ct)).Assistants;
    public async Task<IReadOnlyList<AssistantAsk>> AssistantAsksAsync(CancellationToken ct = default) => (await SendAsync<ListAssistantAsksResponse>(HttpMethod.Get, "v1/assistant-asks", null, ct)).Asks;
    public Task<ListAssistantActivityResponse> AssistantActsAsync(bool looks, string? from, CancellationToken ct = default) =>
        SendAsync<ListAssistantActivityResponse>(HttpMethod.Get, $"v1/assistant-activity?looks={(looks ? "true" : "false")}&page_token={Uri.EscapeDataString(from ?? "")}", null, ct);
    public Task AnswerAssistantAsync(string id, bool yes, bool lookOnly, int hours, CancellationToken ct = default) =>
        SendAsync<AnswerAssistantAskResponse>(HttpMethod.Post, $"v1/assistant-asks/{Uri.EscapeDataString(id)}:answer", new AnswerAssistantAskRequest { Yes = yes, LookOnly = lookOnly, Hours = hours }, ct);
    public Task RemoveAssistantAsync(string assistant, string part, CancellationToken ct = default) =>
        SendAsync<RemoveAssistantAccessResponse>(HttpMethod.Post, $"v1/assistants/{Uri.EscapeDataString(assistant)}:remove", new RemoveAssistantAccessRequest { Part = part }, ct);

    public Task<ListModelsResponse> ModelsAsync(CancellationToken ct = default) => SendAsync<ListModelsResponse>(HttpMethod.Get, "v1/models", null, ct);
    public Task ChooseModelAsync(string of, string model, CancellationToken ct = default) => SendAsync<ChooseModelResponse>(HttpMethod.Put, "v1/models/choices/" + Uri.EscapeDataString(of), new ChooseModelRequest { Model = model }, ct);
    public Task AgreeToRecipientAsync(string part, string sentTo, bool agreed, IEnumerable<string> uses, CancellationToken ct = default) =>
        SendAsync<AgreeToRecipientResponse>(HttpMethod.Post, $"v1/model-parts/{Uri.EscapeDataString(part)}:agree", new AgreeToRecipientRequest { SentTo = sentTo, Agreed = agreed, Uses = { uses } }, ct);

    public Task<GetLumenResponse> LumenAsync(string? part = null, string? conversation = null, CancellationToken ct = default) =>
        SendAsync<GetLumenResponse>(HttpMethod.Get, $"v1/lumen?part={Uri.EscapeDataString(part ?? "")}&conversation_id={Uri.EscapeDataString(conversation ?? "")}", null, ct);
    public Task<LumenSubject> LumenSubjectAsync(string part, string about, CancellationToken ct = default) =>
        SendAsync<LumenSubject>(HttpMethod.Get, $"v1/lumen/subjects/{Uri.EscapeDataString(part)}?about={Uri.EscapeDataString(about)}", null, ct);
    public Task<ListLumenConversationsResponse> LumenConversationsAsync(string? from, CancellationToken ct = default) =>
        SendAsync<ListLumenConversationsResponse>(HttpMethod.Get, "v1/lumen/conversations?page_token=" + Uri.EscapeDataString(from ?? ""), null, ct);
    public Task<LumenConversation> LumenConversationAsync(string id, CancellationToken ct = default) => SendAsync<LumenConversation>(HttpMethod.Get, "v1/lumen/conversations/" + Uri.EscapeDataString(id), null, ct);
    public async Task<string> AskLumenAsync(AskLumenRequest question, CancellationToken ct = default) => (await SendAsync<AskLumenResponse>(HttpMethod.Post, "v1/lumen/questions", question, ct)).ConversationId;
    public Task DeleteLumenConversationAsync(string id, CancellationToken ct = default) => SendAsync<DeleteLumenConversationResponse>(HttpMethod.Delete, "v1/lumen/conversations/" + Uri.EscapeDataString(id), null, ct);
    /// <summary>Puts other words in one that waits. What takes its place is <see cref="LumenDraft.Instead"/>.</summary>
    public Task<LumenDraft> ChangeLumenDraftAsync(string id, IReadOnlyDictionary<string, string> changes, CancellationToken ct = default) =>
        SendAsync<LumenDraft>(HttpMethod.Post, $"v1/lumen/drafts/{Uri.EscapeDataString(id)}:answer", new AnswerLumenDraftRequest { Changes = { (IDictionary<string, string>)changes.ToDictionary() } }, ct);

    public Task<LumenDraft> AnswerLumenDraftAsync(string id, bool yes, CancellationToken ct = default) =>
        SendAsync<LumenDraft>(HttpMethod.Post, $"v1/lumen/drafts/{Uri.EscapeDataString(id)}:answer", new AnswerLumenDraftRequest { Yes = yes }, ct);

    public async Task<string> PushKeyAsync(CancellationToken ct = default) => (await SendAsync<GetVapidPublicKeyResponse>(HttpMethod.Get, "v1/push-config", null, ct)).PublicKey;
    public async Task<IReadOnlyList<PushDevice>> DevicesAsync(CancellationToken ct = default) => (await SendAsync<ListPushDevicesResponse>(HttpMethod.Get, "v1/push-devices", null, ct)).Devices;
    public Task AddDeviceAsync(PushDevice device, CancellationToken ct = default) => SendAsync<PushDevice>(HttpMethod.Post, "v1/push-devices", device, ct);
    public Task<PushDevice> ChangeDeviceAsync(string id, bool? on, string? label = null, CancellationToken ct = default)
    {
        var change = new UpdatePushDeviceRequest();
        if (on is { } said) change.Enabled = said;
        if (label is not null) change.Label = label;
        return SendAsync<PushDevice>(HttpMethod.Patch, "v1/push-devices/" + Uri.EscapeDataString(id), change, ct);
    }

    public Task RemoveDeviceAsync(string id, CancellationToken ct = default) => SendAsync<DeletePushDeviceResponse>(HttpMethod.Delete, "v1/push-devices/" + Uri.EscapeDataString(id), null, ct);
    public Task<SendTestNotificationResponse> TestAsync(CancellationToken ct = default) => SendAsync<SendTestNotificationResponse>(HttpMethod.Post, "v1/push-devices:test", new SendTestNotificationRequest(), ct);
    public Task<ListPageRecipientsResponse> PageRecipientsAsync(string path, CancellationToken ct = default) =>
        SendAsync<ListPageRecipientsResponse>(HttpMethod.Get, "v1/page-recipients?path=" + Uri.EscapeDataString(path), null, ct);
    /// <param name="devices">Which of their own; none for all that are on.</param>
    /// <param name="person">Another adult, or null for themselves.</param>
    public Task<SendPageResponse> SendPageAsync(string path, IEnumerable<string> devices, string? person, CancellationToken ct = default) =>
        SendAsync<SendPageResponse>(HttpMethod.Post, "v1/pages:send", new SendPageRequest { Path = path, DeviceIds = { devices }, PersonId = person ?? "" }, ct);
    public async Task<IReadOnlyList<NotificationKindSetting>> KindsAsync(CancellationToken ct = default) =>
        (await SendAsync<NotificationPreferences>(HttpMethod.Get, "v1/notification-preferences", null, ct)).Kinds;
    public Task ChooseAsync(IEnumerable<NotificationKindSetting> kinds, CancellationToken ct = default) =>
        SendAsync<NotificationPreferences>(HttpMethod.Post, "v1/notification-preferences", new UpdateNotificationPreferencesRequest { Kinds = { kinds } }, ct);
}
