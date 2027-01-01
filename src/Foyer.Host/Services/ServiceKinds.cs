using System.Globalization;
using System.Net;
using Foyer.Host.Lumen;
using Foyer.Host.Models;

namespace Foyer.Host.Services;

/// <summary>A model as whoever runs Foyer lists it: its name at the gateway, what it's called, and who receives what it's sent.</summary>
internal sealed record ModelLine(string Alias, string Title, string SentTo);

/// <summary>What's kept of a service: its values by name, secrets among them, and for the gateway its models.</summary>
internal sealed record ServiceValues(IReadOnlyDictionary<string, string> Fields, IReadOnlyList<ModelLine> Models)
{
    public static ServiceValues None { get; } = new(new Dictionary<string, string>(), []);
    public string this[string name] => Fields.GetValueOrDefault(name) ?? "";
}

/// <summary>Why what was given can't be kept, by the field it's about. It never says a secret back.</summary>
internal sealed record Wrong(string Field, string Says);

/// <summary>One of the services outside Foyer that whoever runs it sets up, on a page or in the server's files.</summary>
/// <param name="Part">Whose container uses it.</param>
internal abstract record ServiceKind(string Id, string Title, string Part)
{
    /// <summary>Never given back.</summary>
    public virtual IReadOnlyList<string> Secrets => [];
    /// <summary>The field a secret is sent to: when that changes, the secret has to be given again.</summary>
    public virtual string? Address => null;
    /// <summary>What says the files give it, and the name each goes by there.</summary>
    public abstract IReadOnlyList<(string Key, string Line)> Files { get; }
    public virtual bool InFiles(IConfiguration files) => Files.Any(f => !string.IsNullOrWhiteSpace(files[f.Key]));
    /// <summary>What the files say, as it would be kept.</summary>
    public abstract ServiceValues Read(IConfiguration files);
    /// <summary>Whether there's enough of it to be used.</summary>
    public abstract bool IsSet(ServiceValues values);
    public abstract Wrong? Check(ServiceValues values);
    /// <summary>As code that reads configuration is to find it.</summary>
    public virtual IEnumerable<(string Key, string Value)> Configuration(ServiceValues values) => [];
    /// <summary>What's left once it's removed, where something has to be told to stop.</summary>
    public virtual ServiceValues? Removed => null;

    /// <summary>What was given, before it's looked at: an address pasted with more in it than an address is taken apart.</summary>
    public virtual ServiceValues Taken(ServiceValues given) => given;

    /// <summary>Whether two addresses are the same one, to send a secret to or hold a yes for: all of it, not only the server.</summary>
    public static bool SamePlace(string one, string other) => Place(one) == Place(other);

    public static string Place(string address) => Uri.TryCreate(address, UriKind.Absolute, out var at) && at.Host.Length > 0
        ? $"{at.Scheme}://{at.UserInfo}@{at.IdnHost.ToLowerInvariant()}:{at.Port}{at.PathAndQuery.TrimEnd('/')}" : address;

    /// <summary>
    /// An address in its parts: what's before the last <c>@</c>, where it leads, and what follows that. Null when it can't be told for sure which is which, such as a password with a slash in it written as it is,
    /// and then none of it is to be shown.
    /// </summary>
    public static (string UserInfo, string Origin, string After)? Split(string said)
    {
        var start = said.IndexOf("://", StringComparison.Ordinal) + 3;
        if (start < 4) return null;
        var after = said[start..];
        var at = after.LastIndexOf('@');
        var who = at < 0 ? "" : after[..at];
        if (who.IndexOfAny(['/', '?', '#']) >= 0) return null;
        var there = after[(at + 1)..];
        var end = there.IndexOfAny(['/', '?', '#']);
        var origin = said[..start] + (end < 0 ? there : there[..end]);
        return Uri.TryCreate(origin, UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? (who, origin, end < 0 ? "" : there[end..]) : null;
    }

    protected static bool Plain(string text, int most) => text.Length <= most && text.All(c => c is > ' ' and <= '~');
    protected static bool Words(string text, int most) => text.Length <= most && !text.Any(char.IsControl);

    protected static Wrong? CheckAddress(string field, string address, params string[] schemes) =>
        Plain(address, 250) && Uri.TryCreate(address, UriKind.Absolute, out var at) && schemes.Contains(at.Scheme) && at.Host.Length > 0 && at.UserInfo.Length == 0 && at.Fragment.Length == 0 && (at.Query.Length == 0 || at.Scheme is not ("http" or "https"))
            ? null : new(field, $"Give its address, beginning {string.Join(" or ", schemes.Select(s => s + "://"))}, with no name or password in it{(schemes.Contains("http") ? ", or anything after a question mark" : "")}.");

    public static readonly ServiceKind Google = new GoogleKind(), Gateway = new GatewayKind(), Camera = new CameraKind(), Station = new StationKind(), Coles = new ColesKind();
    public static IReadOnlyList<ServiceKind> All { get; } = [Google, Gateway, Camera, Station, Coles];

    private sealed record GoogleKind() : ServiceKind("google", "Google Calendar", "home")
    {
        private const string Suffix = ".apps.googleusercontent.com";
        public override IReadOnlyList<string> Secrets => ["client_secret"];
        public override string Address => "client_id";
        public override IReadOnlyList<(string, string)> Files => [("Google:ClientId", "FOYER_GOOGLE_CLIENT_ID"), ("Google:ClientSecret", "FOYER_GOOGLE_CLIENT_SECRET")];
        public override ServiceValues Read(IConfiguration files) => new(new Dictionary<string, string> { ["client_id"] = files["Google:ClientId"]?.Trim() ?? "", ["client_secret"] = files["Google:ClientSecret"]?.Trim() ?? "" }, []);
        public override bool IsSet(ServiceValues v) => v["client_id"].Length > 0 && v["client_secret"].Length > 0;

        public override Wrong? Check(ServiceValues v) =>
            v["client_id"].Length <= Suffix.Length || !v["client_id"].EndsWith(Suffix, StringComparison.Ordinal) || !Plain(v["client_id"], 200) ? new("client_id", $"A client ID from Google ends in {Suffix} and has no spaces.")
            : v["client_secret"].Length == 0 ? new("client_secret", "Give this client ID's secret too.")
            : !Plain(v["client_secret"], 200) ? new("client_secret", "A client secret has no spaces in it. Copy it again from Google.") : null;
    }

    private sealed record GatewayKind() : ServiceKind("gateway", "AI gateway", "home")
    {
        public const int Most = 20;
        public override IReadOnlyList<string> Secrets => ["key"];
        public override string Address => "address";
        public override IReadOnlyList<(string, string)> Files =>
        [
            (LumenOptions.Section + ":BaseUrl", "Lumen__LiteLlm__BaseUrl"), (LumenOptions.Section + ":ApiKey", "Lumen__LiteLlm__ApiKey"), (LumenOptions.Section + ":DefaultModel", "Lumen__LiteLlm__DefaultModel"),
            (LumenOptions.SentToKey, "Lumen__SentTo"),
        ];

        public override bool InFiles(IConfiguration files) => base.InFiles(files) || files.GetSection(ModelList.Section).GetChildren().Any();

        public override ServiceValues Read(IConfiguration files)
        {
            var options = LumenOptions.Of(files);
            return new(new Dictionary<string, string> { ["address"] = options.BaseUrl.Trim(), ["key"] = options.ApiKey.Trim(), ["usual"] = options.DefaultModel.Trim() },
                [.. ModelList.Offered(files).Select(m => new ModelLine(m.Alias, m.Title, m.SentTo))]);
        }

        public override bool IsSet(ServiceValues v) => v["address"].Length > 0 && v.Models.Count > 0;

        public override Wrong? Check(ServiceValues v) =>
            CheckAddress("address", v["address"], "http", "https") is { } address ? address
            : !Plain(v["key"], 500) ? new("key", "A key has no spaces in it. Copy it again.")
            : v.Models.Count > Most ? new("models", $"There can be {Most} models at most.")
            : v.Models.FirstOrDefault(m => m.Alias.Length == 0 || !Plain(m.Alias, 100)) is not null ? new("models", "Each model needs its name at the gateway, with no spaces.")
            : v.Models.FirstOrDefault(m => m.SentTo.Length == 0 || !Words(m.SentTo, ModelList.Most) || !Words(m.Title, ModelList.Most)) is { } quiet ? new("models", $"Say who receives what's sent to {quiet.Alias}, such as \u201cA company, in a country\u201d.")
            : v.Models.Select(m => m.Alias).Distinct(StringComparer.Ordinal).Count() != v.Models.Count ? new("models", "Two models have the same name at the gateway.")
            : null;

        public override IEnumerable<(string, string)> Configuration(ServiceValues v)
        {
            yield return (LumenOptions.Section + ":BaseUrl", v["address"]);
            yield return (LumenOptions.Section + ":ApiKey", v["key"]);
            // Only while it's still the model it was when it was made the usual one.
            yield return (LumenOptions.Section + ":DefaultModel", v["usual"]);
            foreach (var (m, i) in v.Models.Select((m, i) => (m, i)))
            {
                yield return ($"{ModelList.Section}:{i}:Alias", m.Alias);
                if (m.Title.Length > 0) yield return ($"{ModelList.Section}:{i}:Title", m.Title);
                yield return ($"{ModelList.Section}:{i}:SentTo", m.SentTo);
            }
        }
    }

    private sealed record CameraKind() : ServiceKind("camera", "Nursery camera", "feeding")
    {
        public const string Key = "Camera:Source";
        /// <summary>No camera: a source that answers nobody, which mediamtx takes where it takes none.</summary>
        private const string Nothing = "rtsp://127.0.0.1:1/none";
        public override IReadOnlyList<string> Secrets => ["password"];
        public override string Address => "address";
        public override IReadOnlyList<(string, string)> Files => [(Key, "FEEDING_CAMERA_SOURCE")];
        public override bool InFiles(IConfiguration files) => files[Key]?.Trim() is { Length: > 0 } said && said != Nothing;

        public override ServiceValues Read(IConfiguration files)
        {
            var said = files[Key]?.Trim() is { } given && given != Nothing ? given : "";
            // Exactly as the files have it, which is what's used: the parts are for showing and for changing.
            var fields = new Dictionary<string, string> { ["source"] = said, ["address"] = "", ["user"] = "", ["password"] = "" };
            if (Split(said) is var (who, origin, rest))
            {
                (fields["user"], fields["password"]) = Who(who);
                fields["address"] = origin + rest;
            }

            return new(fields, []);
        }

        private static (string, string) Who(string userInfo)
        {
            var both = userInfo.Split(':', 2);
            return (Uri.UnescapeDataString(both[0]), both.Length > 1 ? Uri.UnescapeDataString(both[1]) : "");
        }

        /// <summary>Cameras' addresses are mostly passed about with the name and password in them, so one pasted that way is taken apart.</summary>
        public override ServiceValues Taken(ServiceValues given)
        {
            if (Split(given["address"].Trim()) is not var (who, origin, rest) || who.Length == 0) return given;
            var fields = given.Fields.ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);
            fields["address"] = origin + rest;
            (fields["user"], var password) = Who(who);
            if (password.Length > 0) fields["password"] = password;
            return given with { Fields = fields };
        }

        public override bool IsSet(ServiceValues v) => v["address"].Length > 0 || v["source"].Length > 0;

        public override Wrong? Check(ServiceValues v)
        {
            if (v["source"] is { Length: > 0 } source)
            {
                return source.Length <= 500 && !source.Any(c => char.IsControl(c) || c == ' ') && (source.StartsWith("rtsp://", StringComparison.Ordinal) || source.StartsWith("rtsps://", StringComparison.Ordinal))
                    ? null : new("address", "A camera's address begins rtsp:// or rtsps:// and has no spaces.");
            }

            if (Split(v["address"]) is not { UserInfo.Length: 0 }) return new("address", "Give the address by itself, and the camera's name and password in their own boxes.");
            return CheckAddress("address", v["address"], "rtsp", "rtsps") is { } address ? address
                : !Words(v["user"], 100) ? new("user", "That name can't be used.")
                : !Words(v["password"], 200) ? new("password", "That password can't be used.")
                : v["password"].Length > 0 && v["user"].Length == 0 ? new("user", "Give the name that goes with the password.") : null;
        }

        public override IEnumerable<(string, string)> Configuration(ServiceValues v)
        {
            if (v["source"].Length > 0)
            {
                yield return (Key, v["source"]);
                yield break;
            }

            if (v["address"].Length == 0)
            {
                yield return (Key, Nothing);
                yield break;
            }

            var start = v["address"].IndexOf("://", StringComparison.Ordinal) + 3;
            var who = v["user"].Length == 0 ? "" : $"{Uri.EscapeDataString(v["user"])}{(v["password"].Length > 0 ? ":" + Uri.EscapeDataString(v["password"]) : "")}@";
            yield return (Key, v["address"][..start] + who + v["address"][start..]);
        }

        public override ServiceValues? Removed => ServiceValues.None;
    }

    private sealed record StationKind() : ServiceKind("station", "Weather station", "feeding")
    {
        public override string Address => "address";
        public override IReadOnlyList<(string, string)> Files => [("Ecowitt:BaseUrl", "Ecowitt__BaseUrl"), ("Ecowitt:Enabled", "Ecowitt__Enabled"), ("Ecowitt:NurseryChannel", "Ecowitt__NurseryChannel")];

        public override ServiceValues Read(IConfiguration files) => new(new Dictionary<string, string>
        {
            ["address"] = files["Ecowitt:BaseUrl"]?.Trim() ?? "", ["channel"] = files["Ecowitt:NurseryChannel"]?.Trim() ?? "",
            // It's read only when that says so, and a copy has to say the same.
            ["off"] = bool.TryParse(files["Ecowitt:Enabled"], out var on) && on ? "" : "true",
        }, []);

        public override bool IsSet(ServiceValues v) => v["address"].Length > 0;

        public override Wrong? Check(ServiceValues v) =>
            CheckAddress("address", v["address"], "http", "https") is { } address ? address
            : v["channel"].Length > 0 && !(int.TryParse(v["channel"], NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is >= 0 and <= 8) ? new("channel", "A channel is a number from 0 to 8, where 0 is the station's own sensor.") : null;

        public override IEnumerable<(string, string)> Configuration(ServiceValues v)
        {
            yield return ("Ecowitt:Enabled", v["off"] == "true" ? "false" : "true");
            yield return ("Ecowitt:BaseUrl", v["address"]);
            if (v["channel"].Length > 0) yield return ("Ecowitt:NurseryChannel", v["channel"]);
        }
    }

    private sealed record ColesKind() : ServiceKind("coles", "Coles product search", "mise")
    {
        public override IReadOnlyList<(string, string)> Files => [("Coles:SearchPartner", "COLES_SEARCH_PARTNER")];
        public override ServiceValues Read(IConfiguration files) => new(new Dictionary<string, string> { ["partner"] = files["Coles:SearchPartner"]?.Trim() ?? "" }, []);
        public override bool IsSet(ServiceValues v) => v["partner"].Length > 0;
        public override Wrong? Check(ServiceValues v) => v["partner"].Length > 0 && Plain(v["partner"], 100) ? null : new("partner", "A partner's name has no spaces in it.");
        public override IEnumerable<(string, string)> Configuration(ServiceValues v) => [("Coles:SearchPartner", v["partner"])];
    }
}
