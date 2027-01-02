using System.Text.Json;

namespace Foyer.UnitTests;

public class TokenLibrariesTests
{
    /// <summary>Every home's tokens are checked by these, whoever its provider is. They're made to go together, and a mix of versions can refuse a good signature. OpenIddict asks for newer ones of some of them.</summary>
    [Fact]
    public void What_checks_tokens_is_all_of_one_version()
    {
        using var file = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Foyer.UnitTests.deps.json")));
        var found = file.RootElement.GetProperty("libraries").EnumerateObject().Select(l => l.Name.Split('/')).Where(l => l[0].StartsWith("Microsoft.IdentityModel.", StringComparison.Ordinal) || l[0].StartsWith("System.IdentityModel.", StringComparison.Ordinal)).ToList();
        Assert.Contains(found, l => l[0] == "Microsoft.IdentityModel.Protocols.OpenIdConnect");
        Assert.Contains(found, l => l[0] == "Microsoft.IdentityModel.Tokens");
        Assert.True(found.Select(l => l[1]).Distinct().Count() == 1, string.Join(", ", found.Select(l => l[0] + " " + l[1])));
    }
}
