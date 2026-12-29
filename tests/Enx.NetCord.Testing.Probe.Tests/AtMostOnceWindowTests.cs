using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>A window that waits for a dispatch once, and takes a second one as a mismatch.</summary>
public sealed class AtMostOnceWindowTests
{
    private static readonly DispatchExpectation Window = new DispatchWindowBuilder()
        .InOrder(Dispatch.Named("THREAD_LIST_SYNC"))
        .AtMostOnce(Dispatch.Named("THREAD_LIST_SYNC"))
        .Build();

    [Theory]
    [InlineData("THREAD_LIST_SYNC", true)]
    [InlineData("CHANNEL_UPDATE,THREAD_LIST_SYNC", true)]
    [InlineData("THREAD_LIST_SYNC,THREAD_LIST_SYNC", false)]
    [InlineData("CHANNEL_UPDATE", false)]
    public void Evaluate_ADispatchReceivedTwice_IsAMismatch(string types, bool matches)
    {
        var frames = types
            .Split(',')
            .Select((type, i) => new CapturedFrame(0, 0, GatewayFrame.Parse(Wire.Dispatch(type, i + 1, "{}")), i + 1, Dropped: false))
            .ToList();

        var result = DispatchEvaluator.Evaluate(Window, frames, [], _ => null);

        Assert.Equal(matches ? Verdict.Match : Verdict.Mismatch, result.Verdict);
    }

    [Fact]
    public void Text_TheBound_IsWritten() =>
        Assert.Equal("in order THREAD_LIST_SYNC; at most once THREAD_LIST_SYNC", DispatchEvaluator.Text(Window));

    // Alone it would match a window that received nothing.
    [Fact]
    public void AtMostOnce_WithoutInOrder_IsAnError() =>
        Assert.Throws<ScenarioException>(() =>
            new DispatchWindowBuilder().Never("THREAD_CREATE").AtMostOnce(Dispatch.Named("THREAD_LIST_SYNC")).Build()
        );
}
