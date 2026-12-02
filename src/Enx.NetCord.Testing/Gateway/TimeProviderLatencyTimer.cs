using NetCord.Gateway.LatencyTimers;

namespace Enx.NetCord.Testing.Gateway;

/// <summary>
/// A latency timer read on the fake's clock instead of a <c>Stopwatch</c> (ADR 0009, § 4): with the default frozen clock,
/// <c>GatewayClient.Latency</c> is zero.
/// </summary>
internal sealed class TimeProviderLatencyTimer : ILatencyTimer
{
    private readonly TimeProvider _clock;
    private long _start;

    /// <summary>Initializes a new instance of the <see cref="TimeProviderLatencyTimer"/> class.</summary>
    /// <param name="clock">The fake's clock.</param>
    public TimeProviderLatencyTimer(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
        _start = clock.GetTimestamp();
    }

    /// <summary>Gets the time elapsed on the fake's clock since the last <see cref="Start"/>.</summary>
    public TimeSpan Elapsed => _clock.GetElapsedTime(Interlocked.Read(ref _start));

    /// <summary>Restarts the measure.</summary>
    public void Start() => Interlocked.Exchange(ref _start, _clock.GetTimestamp());
}
