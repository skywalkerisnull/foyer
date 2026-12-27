using Foyer.Contracts.Home.V1;
using Foyer.Host.Notifications;

namespace Foyer.UnitTests.Notifications;

public class NotificationTextTests
{
    [Theory]
    [InlineData("test", 2, 0, "Sent to 2 devices. It should show in a moment.")]
    [InlineData("test", 1, 1, "Sent to 1 device; 1 device didn't take it.")]
    [InlineData("test", 0, 1, "It didn't reach any device. Turn notifications on again on the phone.")]
    [InlineData("on", null, null, "Notifications are on for this phone.")]
    [InlineData("whatever", null, null, null)]
    public void The_page_says_what_happened(string done, int? sent, int? failed, string? said) => Assert.Equal(said, NotificationText.Done(done, sent, failed));

    [Fact]
    public void A_device_line_says_its_service_and_when_it_was_added_and_last_reached()
    {
        var device = new PushDevice
        {
            PushService = "web.push.apple.com", Enabled = false,
            CreateTime = Google.Protobuf.WellKnownTypes.Timestamp.FromDateTimeOffset(new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero)),
            LastSentTime = Google.Protobuf.WellKnownTypes.Timestamp.FromDateTimeOffset(new DateTimeOffset(2026, 12, 22, 7, 10, 0, TimeSpan.Zero)),
        };

        Assert.Equal("web.push.apple.com · added 20 Dec · last sent 5:10 pm 22 Dec · turned off",
            NotificationText.DeviceLine(device, TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane")));
    }
}
