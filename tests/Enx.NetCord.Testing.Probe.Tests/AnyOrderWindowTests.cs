using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>A window of dispatches holding a group that arrives in any order.</summary>
public sealed class AnyOrderWindowTests
{
    private static readonly DispatchExpectation Window = new DispatchWindowBuilder()
        .InOrder(Dispatch.Named("TYPING_START"))
        .AnyOrder(Dispatch.Named("MESSAGE_UPDATE"), Dispatch.Named("CHANNEL_PINS_UPDATE"))
        .InOrder(Dispatch.Named("MESSAGE_CREATE"))
        .Build();

    [Theory]
    [InlineData("TYPING_START,MESSAGE_UPDATE,CHANNEL_PINS_UPDATE,MESSAGE_CREATE", true)]
    [InlineData("TYPING_START,CHANNEL_PINS_UPDATE,MESSAGE_UPDATE,MESSAGE_CREATE", true)]
    [InlineData("MESSAGE_UPDATE,TYPING_START,CHANNEL_PINS_UPDATE,MESSAGE_CREATE", false)]
    [InlineData("TYPING_START,CHANNEL_PINS_UPDATE,MESSAGE_CREATE,MESSAGE_UPDATE", false)]
    [InlineData("TYPING_START,MESSAGE_UPDATE,MESSAGE_CREATE", false)]
    public void Evaluate_AGroup_ComesAfterWhatPrecedesItAndBeforeWhatFollows(string types, bool matches)
    {
        var frames = types
            .Split(',')
            .Select((type, i) => new CapturedFrame(0, 0, GatewayFrame.Parse(Wire.Dispatch(type, i + 1, "{}")), i + 1, Dropped: false))
            .ToList();

        var result = DispatchEvaluator.Evaluate(Window, frames, [], _ => null);

        Assert.Equal(matches ? Verdict.Match : Verdict.Mismatch, result.Verdict);
    }

    [Fact]
    public void Text_AGroup_IsWrittenAsSuch() =>
        Assert.Equal(
            "in order TYPING_START, (MESSAGE_UPDATE and CHANNEL_PINS_UPDATE, in any order), MESSAGE_CREATE",
            DispatchEvaluator.Text(Window)
        );

    [Fact]
    public void AnyOrder_OfOneEventTwice_IsAnError() =>
        Assert.Throws<ScenarioException>(() =>
            new DispatchWindowBuilder().AnyOrder(Dispatch.Named("CHANNEL_UPDATE"), Dispatch.Named("CHANNEL_UPDATE"))
        );
}
