using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace Prospera.Server.Infrastructure;

/// <summary>Which build this is, in telemetry: different for every build, and a hash, so it says nothing else about it.</summary>
public static class AppVersion
{
    public static string Id { get; } = Of(typeof(AppVersion).Assembly);

    private static string Of(Assembly assembly) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
        $"{assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion}|{assembly.ManifestModule.ModuleVersionId}")))[..12];
}
