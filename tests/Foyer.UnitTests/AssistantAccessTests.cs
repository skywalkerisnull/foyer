using Foyer.Host.Assistants;

namespace Foyer.UnitTests;

public sealed class AssistantAccessTests
{
    /// <summary>A new tool under an access someone has already given would widen it without asking them.</summary>
    [Fact]
    public void Notifications_let_an_assistant_see_notifications_and_nothing_else()
    {
        var tools = new ToolSet([]);
        Assert.Equal((AssistantProof.Weather, false), (tools.Find("weather")!.Part, tools.Find("weather")!.Free));
        Assert.All(typeof(ToolSet).Assembly.GetTypes().SelectMany(t => t.GetMethods()).SelectMany(m => m.GetCustomAttributes(typeof(ModelContextProtocol.Server.McpServerToolAttribute), false).Cast<ModelContextProtocol.Server.McpServerToolAttribute>()).Select(t => tools.Find(t.Name!)!).Where(t => t.Part == AssistantProof.Home && !t.Free),
            t => Assert.Equal(typeof(NotificationTools), t.Class));
        Assert.False(AssistantCalls.Allows(new Dictionary<string, bool> { [AssistantProof.Home] = true }, tools.Find("weather")!));
    }
}
