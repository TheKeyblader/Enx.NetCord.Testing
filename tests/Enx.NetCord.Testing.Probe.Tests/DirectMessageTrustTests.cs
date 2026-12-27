using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>A direct message the run opens with a configured account is not a third party's channel (MP-04-DM).</summary>
public sealed class DirectMessageTrustTests
{
    private static GatewayFrame Delete() =>
        GatewayFrame.Parse(Wire.Dispatch("MESSAGE_DELETE", 9, $$"""{"id":"1","channel_id":"{{Ids.Dm}}"}"""));

    private static ProbePlan Plan() =>
        GatewayFixture.Plan(s =>
        {
            var operatorUser = s.User("Operator");
            s.Step("1", "open the DM")
                .Rest(HttpMethod.Post, $"/users/@me/channels")
                .Json($$"""{"recipient_id":{{operatorUser}}}""")
                .Expect(Expect.Status(200));
        });

    [Theory]
    [InlineData(200, null)]
    [InlineData(403, "unknown-private-channel")]
    public async Task DirectMessage_OpenedByTheRun_ItsChannelIsKnownOnlyWhenDiscordAnsweredIt(int status, string? dropped)
    {
        var fixture = new GatewayFixture();

        await fixture.RunAsync(Plan(), _ => Replies.Json(status, $$"""{"id":"{{Ids.Dm}}","type":1}"""));

        Assert.Equal(dropped, fixture.Runtime.Privacy.DropReason(Delete()));
    }

    [Fact]
    public void DropReason_AFrameTheToolSends_TeachesNoChannel()
    {
        var privacy = new GatewayFramePrivacy(Ids.Configuration()) { BotId = Ids.Bot };
        var sent = GatewayFrame.Parse(
            Wire.Dispatch("TYPING_START", 1, $$"""{"channel_id":"{{Ids.Dm}}","user_id":"{{Ids.Operator}}"}""")
        );

        Assert.Null(privacy.DropReason(sent, inbound: false));

        Assert.Equal("unknown-private-channel", privacy.DropReason(Delete()));
    }
}
