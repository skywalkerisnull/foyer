namespace Foyer.Tests;

/// <summary>A folder that can't be got at for a while, as a disk that has gone away. Not for a test run by root, whom nothing stops.</summary>
internal static class Folders
{
#pragma warning disable CA1416 // The tests run on Linux, as Foyer does.
    public static void Shut(string folder) => File.SetUnixFileMode(folder, UnixFileMode.None);
    public static void Open(string folder) => File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
#pragma warning restore CA1416
}
