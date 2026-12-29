using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>What the tool keeps of invites (MP-UR088): those of the channels the run created, and their codes never in clear.</summary>
public sealed class InvitePrivacyTests
{
    private const string Own = "700000000000000001";
    private const string Theirs = "700000000000000002";

    private static TargetPolicy PolicyWithAChannelOfTheRun()
    {
        var policy = new TargetPolicy([Ids.G1], [], [], null, null, Ids.App);
        policy.Record(HttpMethod.Post, $"/guilds/{Ids.G1}/channels", GuardPayload.Of("{}"), null, $$"""{"id":"{{Own}}"}""");
        return policy;
    }

    [Theory]
    [InlineData("/guilds/" + Ids.G1 + "/invites")]
    [InlineData("/channels/" + Theirs + "/invites")]
    public void OwnInvites_AListOfInvites_KeepsThoseOfTheChannelsOfTheRunOnly(string path)
    {
        var own = """{"code":"ownCode12","channel":{"id":"700000000000000001"}}""";
        var theirs = """{"code":"theirCode1","channel":{"id":"700000000000000002"},"uses":3}""";

        var kept = PolicyWithAChannelOfTheRun().OwnInvites(HttpMethod.Get, path, $"[{theirs},{own}]");

        Assert.Equal($"[{own}]", kept);
    }

    [Theory]
    [InlineData("""{"code":"theirCode1"}""")]
    [InlineData("not JSON theirCode1")]
    public void OwnInvites_AnAnswerThatIsNotAList_IsNotKept(string answer) =>
        Assert.Equal("[]", PolicyWithAChannelOfTheRun().OwnInvites(HttpMethod.Get, $"/guilds/{Ids.G1}/invites", answer));

    [Theory]
    [InlineData("GET", "/invites/ownCode12")]
    [InlineData("POST", "/channels/" + Own + "/invites")]
    public void OwnInvites_AnotherRequest_IsLeftAsItIs(string method, string path) =>
        Assert.Null(PolicyWithAChannelOfTheRun().OwnInvites(new HttpMethod(method), path, "{}"));

    // The dispatch can come in before the response that creates the invite.
    [Theory]
    [InlineData("INVITE_CREATE")]
    [InlineData("INVITE_DELETE")]
    public void RegisterSecrets_AnInviteDispatch_MasksItsCode(string type)
    {
        var fixture = new GatewayFixture();

        fixture.Runtime.RegisterSecrets(GatewayFrame.Parse(Wire.Dispatch(type, 3, """{"code":"ownCode123"}""")));

        Assert.Equal("<redacted:invite#1>", fixture.Runtime.Secrets.Sweep("ownCode123"));
    }

    // Every invite of UR-088 and UR-216 is on a channel the run creates.
    [Theory]
    [InlineData("UR-088")]
    [InlineData("UR-216")]
    public void Plan_InvitePoint_CreatesInvitesOnChannelsOfTheRunOrItsDirectMessage(string id)
    {
        var plan = ScenarioPlans.Build(ScenarioCatalog.Default.Find(id)!);
        var created = plan
            .Steps.Where(step => step.Request is { } request && request.Route.Template.EndsWith("/channels", StringComparison.Ordinal))
            .SelectMany(step => step.Captures)
            .Select(capture => capture.Reference?.Label)
            .ToList();
        var invites = plan
            .Steps.Select(step => step.Request)
            .OfType<Model.ProbeRequestSpec>()
            .Where(request => request.Method == HttpMethod.Post && request.Route.Render().EndsWith("/invites", StringComparison.Ordinal))
            .ToList();

        Assert.NotEmpty(invites);
        Assert.All(invites, request => Assert.Contains(created, label => request.Route.Render() == $"/channels/{label}/invites"));
    }
}
