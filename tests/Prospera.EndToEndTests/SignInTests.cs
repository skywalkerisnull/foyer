namespace Prospera.EndToEndTests;

[Collection(E2eCollection.Name)]
public class SignInTests(E2eFixture fixture)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Signing_in_opens_the_first_page(bool javaScript)
    {
        var page = await fixture.SignInAsync($"alex-{Guid.NewGuid():N}", javaScript);

        Assert.Equal("Prospera", await page.TitleAsync());
        Assert.Equal("Prospera", await page.Locator("h1").InnerTextAsync());
        Assert.Contains("Signed in", await page.Locator("main").InnerTextAsync());
    }
}
