using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary>
/// The stage gestures of the seed (M4-REST-07B, ADR 0022), read back by the real NetCord client. What the fixture is refused is a
/// hypothesis, to confirm with UR-240.
/// </summary>
public sealed class SeedStageInstanceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task OpenStageAndCloseStage_AreReadByTheBotAndRecordNoRequest()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var stage = guild.StageChannel("stage");

        var id = stage.OpenStage("Town hall", 42);

        Assert.Equal(42UL, id);
        Assert.Empty(discord.Recorded.Requests);
        using var rest = discord.CreateRestClient();
        var read = await rest.GetStageInstanceAsync(stage.Id, cancellationToken: Ct);
        Assert.Equal((id, "Town hall", StageInstancePrivacyLevel.GuildOnly), (read.Id, read.Topic, read.PrivacyLevel));
        Assert.Empty(await rest.GetMessagesAsync(stage.Id).ToListAsync(Ct));

        stage.CloseStage();
        var refused = await Assert.ThrowsAsync<RestException>(() => rest.GetStageInstanceAsync(stage.Id, cancellationToken: Ct));
        Assert.Equal(10067, refused.Error!.Code);
    }

    [Fact]
    public async Task OpenStageAndCloseStage_WhatTheStateRefuses_ThrowsAndWritesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var stage = guild.StageChannel("stage");
        var lounge = guild.VoiceChannel("lounge");

        Assert.Equal(
            $"Channel {lounge.Id} is not a stage channel.",
            Assert.Throws<InvalidOperationException>(() => lounge.OpenStage("Talk")).Message
        );
        Assert.Equal($"Channel {stage.Id} has no open stage.", Assert.Throws<InvalidOperationException>(stage.CloseStage).Message);
        Assert.Throws<InvalidOperationException>(() => stage.OpenStage("Talk", guild.Id));
        Assert.Throws<ArgumentNullException>(() => stage.OpenStage(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => stage.OpenStage(""));
        Assert.Throws<ArgumentOutOfRangeException>(() => stage.OpenStage(new string('a', 121)));
        Assert.Throws<ArgumentOutOfRangeException>(() => stage.OpenStage("Talk", 0));
        Assert.Throws<InvalidOperationException>(stage.CloseStage);

        stage.OpenStage(string.Concat(Enumerable.Repeat("😀", 120)));
        Assert.Equal(
            $"Channel {stage.Id} already has an open stage.",
            Assert.Throws<InvalidOperationException>(() => stage.OpenStage("Again")).Message
        );
    }

    [Fact]
    public async Task StageEvent_AndItsStage_EndTogetherByTheGesturesOfTheSeed()
    {
        var now = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = new FakeTimeProvider(now) });
        var guild = discord.Seed.Guild("Test");
        var stage = guild.StageChannel("stage");
        var alice = guild.Member("alice");
        var start = now.AddHours(1);
        var first = stage.ScheduledEvent("First", alice, start);
        var second = stage.ScheduledEvent("Second", alice, start);
        using var rest = discord.CreateRestClient();

        async Task<GuildScheduledEventStatus> Status(ulong id) =>
            (await rest.GetGuildScheduledEventAsync(guild.Id, id, cancellationToken: Ct)).Status;

        guild.StartScheduledEvent(first);
        Assert.Equal("First", (await rest.GetStageInstanceAsync(stage.Id, cancellationToken: Ct)).Topic);
        Assert.Equal(
            $"Channel {stage.Id} already has an open stage: close it before starting scheduled event {second}.",
            Assert.Throws<InvalidOperationException>(() => guild.StartScheduledEvent(second)).Message
        );
        Assert.Equal(GuildScheduledEventStatus.Scheduled, await Status(second));

        stage.CloseStage();
        Assert.Equal(GuildScheduledEventStatus.Completed, await Status(first));

        guild.StartScheduledEvent(second);
        guild.EndScheduledEvent(second);
        Assert.Throws<InvalidOperationException>(stage.CloseStage);
    }
}
