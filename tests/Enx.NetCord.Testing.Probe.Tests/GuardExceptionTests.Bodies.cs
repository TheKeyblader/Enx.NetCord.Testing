using System.Text;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>
/// The bodies that are not the JSON of a step (raw bytes, a form of named fields): no named exception takes one, and the guards of the
/// replies read what leaves or refuse it.
/// </summary>
public sealed partial class GuardExceptionTests
{
    // By name: the enum is internal to the tool.
    public static TheoryData<string> Exemptions => [.. Enum.GetNames<GuardExceptionKind>()];

    [Theory]
    [MemberData(nameof(Exemptions))]
    public void RawBytes_WithAnException_IsAPlanError(string kind)
    {
        var error = Assert.Throws<ScenarioException>(() =>
            GatewayFixture.Plan(s =>
            {
                var channel = s.Channel("CH1");
                Declare(s.Step("1", "raw").Rest(HttpMethod.Post, $"/channels/{channel}/messages").RawBytes("{}"u8.ToArray()), s, kind);
            })
        );

        Assert.Contains("raw bytes go alone", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Exemptions))]
    public void Form_WithAnException_IsAPlanError(string kind)
    {
        var error = Assert.Throws<ScenarioException>(() =>
            GatewayFixture.Plan(s =>
            {
                var guild = s.Guild("G1");
                var step = s.Step("1", "form")
                    .Rest(HttpMethod.Post, $"/guilds/{guild}/stickers")
                    .Form("file", ProbeFile.Text("a.txt", "a"), ("name", "probe_ur900_<run>"));
                Declare(step, s, kind);
            })
        );

        Assert.Contains("a form goes alone", error.Message, StringComparison.Ordinal);
    }

    private static void Declare(StepBuilder step, ScenarioBuilder scenario, string kind)
    {
        switch (Enum.Parse<GuardExceptionKind>(kind))
        {
            case GuardExceptionKind.RealMentions:
                step.RealMentions(scenario.User("Operator"));
                break;
            case GuardExceptionKind.SelfDirectMessage:
                step.SelfDirectMessage();
                break;
            case GuardExceptionKind.SelfReply:
                step.SelfReply();
                break;
            default:
                throw new InvalidOperationException("An exception this test does not know: " + kind);
        }
    }

    // The builder declares neither on these routes: built by hand, so that the guard is seen reading the content that would leave.
    [Fact]
    public async Task Reply_EditedWithRawBytesOrAForm_IsJudgedOnWhatLeaves()
    {
        var rig = await AnsweredAsync("GET", "/channels/{c}/messages/{m}", ReplyToAnother);

        var live = await SendBytesAsync(rig, HttpMethod.Patch, Edit, PlainEdit);
        Assert.Equal(RestFailure.Refused, live.Failure);
        Assert.Contains("of a reply to someone else", live.FailureReason, StringComparison.Ordinal);

        var form = await rig.Transport.SendAsync(
            Request(HttpMethod.Patch, Edit) with
            {
                Form = new ProbeForm([KeyValuePair.Create("content", "x")], "file", ProbeFile.Text("a.txt", "a")),
            },
            TestContext.Current.CancellationToken
        );
        Assert.Equal(RestFailure.Refused, form.Failure);

        var inert = await SendBytesAsync(rig, HttpMethod.Patch, Edit, InertEdit);
        Assert.Equal(RestFailure.None, inert.Failure);
    }

    [Fact]
    public async Task Reply_SentAsRawBytes_NeedsAnInertAllowedMentions()
    {
        var rig = new Rig();

        var response = await SendBytesAsync(
            rig,
            HttpMethod.Post,
            $"/channels/{Temp}/messages",
            $$$"""{"content":"x","message_reference":{"message_id":"{{{Outsider}}}"}}"""
        );

        Assert.Equal(RestFailure.Refused, response.Failure);
        Assert.Contains("a reply needs", response.FailureReason, StringComparison.Ordinal);
        Assert.Empty(rig.Stub.Seen);
    }

    private static ProbeRestRequest Request(HttpMethod method, string path) => new(method, path, path, [], [], null, ProbeAuth.Bot, "1");

    private static Task<ProbeRestResponse> SendBytesAsync(Rig rig, HttpMethod method, string path, string body) =>
        rig.Transport.SendAsync(
            Request(method, path) with
            {
                RawBytes = new ProbeRawBytes(Encoding.UTF8.GetBytes(body), AsPayloadJson: false),
            },
            TestContext.Current.CancellationToken
        );
}
