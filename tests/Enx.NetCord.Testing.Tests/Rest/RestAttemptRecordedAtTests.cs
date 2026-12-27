using Enx.NetCord.Testing.State;
using Microsoft.Extensions.Time.Testing;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Rest;

/// <summary><c>RestAttempt.RecordedAt</c> (M2-02, ADR 0007, § 4): the instant of the recording, read once by the pipeline.</summary>
public sealed class RestAttemptRecordedAtTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SendAsync_AttemptRecorded_CarriesTheClockInstantOfTheRecording()
    {
        var clock = new FakeTimeProvider(VirtualTimeProvider.DefaultNow);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        using var rest = discord.CreateRestClient();

        clock.Advance(TimeSpan.FromSeconds(7));
        await rest.GetCurrentUserAsync(cancellationToken: Ct);
        clock.Advance(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAsync<RestException>(() => rest.GetChannelAsync(424242, cancellationToken: Ct));

        var attempts = discord.Journal.Snapshot();
        Assert.Equal(2, attempts.Count);
        Assert.Equal(VirtualTimeProvider.DefaultNow + TimeSpan.FromSeconds(7), attempts[0].RecordedAt);
        Assert.Equal(VirtualTimeProvider.DefaultNow + TimeSpan.FromSeconds(12), attempts[1].RecordedAt);
    }

    [Fact]
    public async Task SendAsync_ValidationRefusal_IsDatedAtTheRecordingNotAtItsFirstReading()
    {
        var clock = new FakeTimeProvider(VirtualTimeProvider.DefaultNow);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        using var rest = discord.CreateRestClient();
        using var body = new StringContent("{not json", System.Text.Encoding.UTF8, "application/json");

        // A refusal the state never sees: before this change nothing dated it but the first photograph of the journal.
        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Post, body, $"/interactions/1/token/callback", cancellationToken: Ct)
        );
        Assert.Equal(50109, exception.Error!.Code);
        var recordedAt = Assert.Single(discord.Journal.Snapshot()).RecordedAt;
        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(VirtualTimeProvider.DefaultNow, recordedAt);
        Assert.Equal(recordedAt, Assert.Single(discord.Journal.Snapshot()).RecordedAt);
    }

    [Fact]
    public async Task Snapshot_JournalAndPublicProjection_NeverReadTheClock()
    {
        var clock = new CountingTimeProvider(new FakeTimeProvider(VirtualTimeProvider.DefaultNow));
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        using var rest = discord.CreateRestClient();
        await rest.GetCurrentUserAsync(cancellationToken: Ct);
        var reads = clock.Reads;

        _ = discord.Journal.Snapshot();
        _ = discord.Journal.SnapshotFrom(0);
        _ = discord.Recorded.Requests;

        Assert.Equal(reads, clock.Reads);
    }

    [Fact]
    public async Task SendAsync_ClockAdvancingOnEveryRead_ReadsItOncePerAttemptAtTheRecordingStepAndKeepsTheValue()
    {
        var inner = new FakeTimeProvider(VirtualTimeProvider.DefaultNow) { AutoAdvanceAmount = TimeSpan.FromMilliseconds(1) };
        var clock = new CountingTimeProvider(inner);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        using var rest = discord.CreateRestClient();
        await rest.GetCurrentUserAsync(cancellationToken: Ct);
        var first = Assert.Single(discord.Journal.Snapshot()).RecordedAt;

        // Photographing the journal repeatedly neither moves the auto-advancing clock nor the recorded instant.
        var reads = clock.Reads;
        var now = inner.GetUtcNow();
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(first, Assert.Single(discord.Journal.Snapshot()).RecordedAt);
            _ = discord.Recorded.Requests;
        }

        Assert.Equal(reads, clock.Reads);
        Assert.Equal(now + TimeSpan.FromMilliseconds(1), inner.GetUtcNow());
    }

    private sealed class CountingTimeProvider(TimeProvider inner) : TimeProvider
    {
        private int _reads;

        public int Reads => Volatile.Read(ref _reads);

        public override DateTimeOffset GetUtcNow()
        {
            Interlocked.Increment(ref _reads);
            return inner.GetUtcNow();
        }

        public override long GetTimestamp() => inner.GetTimestamp();

        public override long TimestampFrequency => inner.TimestampFrequency;

        public override TimeZoneInfo LocalTimeZone => inner.LocalTimeZone;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            inner.CreateTimer(callback, state, dueTime, period);
    }
}
