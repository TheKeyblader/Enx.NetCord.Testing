using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary>
/// The seed of the scheduled events (M4-REST-07A, ADR 0022), read back by the real NetCord client. What the fixture is refused is a
/// hypothesis, to confirm with UR-239.
/// </summary>
public sealed class SeedScheduledEventTests
{
    private static readonly DateTimeOffset Start = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FakeDiscord Create() => FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = new FakeTimeProvider(Start) });

    [Fact]
    public async Task ScheduledEvent_ExternalVoiceAndStage_AreReadBackAndNoRequestIsRecorded()
    {
        await using var discord = Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var voice = guild.VoiceChannel("lounge");
        var stage = guild.StageChannel("stage");

        var external = guild.ScheduledEvent("a", alice, "Paris", Start.AddHours(1), Start.AddHours(2), 42, "Bring snacks.");
        var inVoice = voice.ScheduledEvent("b", alice, Start.AddHours(1));
        var onStage = stage.ScheduledEvent("c", alice, Start.AddHours(1), Start.AddHours(2), description: "Live");

        Assert.Equal(42UL, external);
        Assert.Empty(discord.Recorded.Requests);
        using var rest = discord.CreateRestClient();
        var events = await rest.GetGuildScheduledEventsAsync(guild.Id, cancellationToken: Ct);
        Assert.Equal(
            [
                (external, "a", GuildScheduledEventEntityType.External, null),
                (inVoice, "b", GuildScheduledEventEntityType.Voice, voice.Id),
                (onStage, "c", GuildScheduledEventEntityType.StageInstance, (ulong?)stage.Id),
            ],
            events.Select(item => (item.Id, item.Name, item.EntityType, item.ChannelId))
        );
        Assert.All(events, item => Assert.Equal(alice, item.CreatorId));
        Assert.Equal(("Paris", "Bring snacks."), (events[0].Location, events[0].Description));
    }

    [Fact]
    public async Task StartEndCancelAndDelete_ChangeWhatTheBotReads()
    {
        await using var discord = Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var voice = guild.VoiceChannel("lounge");
        var run = voice.ScheduledEvent("run", alice, Start.AddHours(1));
        var dropped = voice.ScheduledEvent("dropped", alice, Start.AddHours(1));
        using var rest = discord.CreateRestClient();

        Task<GuildScheduledEvent> Read(ulong id) => rest.GetGuildScheduledEventAsync(guild.Id, id, cancellationToken: Ct);

        guild.StartScheduledEvent(run);
        Assert.Equal(GuildScheduledEventStatus.Active, (await Read(run)).Status);
        guild.EndScheduledEvent(run);
        Assert.Equal(GuildScheduledEventStatus.Completed, (await Read(run)).Status);
        guild.CancelScheduledEvent(dropped);
        Assert.Equal(GuildScheduledEventStatus.Canceled, (await Read(dropped)).Status);
        guild.DeleteScheduledEvent(run);
        guild.DeleteScheduledEvent(dropped);

        var refused = await Assert.ThrowsAsync<RestException>(() => Read(run));
        Assert.Equal(10070, refused.Error!.Code);
    }

    [Fact]
    public async Task SubscribeAndUnsubscribe_AnyEventOfTheGuild_ChangeTheCount()
    {
        await using var discord = Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        // An event the bot created through REST.
        var created = await rest.CreateGuildScheduledEventAsync(
            guild.Id,
            new GuildScheduledEventProperties(
                "bot",
                GuildScheduledEventPrivacyLevel.GuildOnly,
                Start.AddHours(1),
                GuildScheduledEventEntityType.External
            )
            {
                Metadata = new GuildScheduledEventMetadataProperties("Paris"),
                ScheduledEndTime = Start.AddHours(2),
            },
            cancellationToken: Ct
        );

        async Task<int?> Count() =>
            (await rest.GetGuildScheduledEventAsync(guild.Id, created.Id, withUserCount: true, cancellationToken: Ct)).UserCount;

        guild.SubscribeToScheduledEvent(created.Id, alice);
        Assert.Equal(1, await Count());
        guild.UnsubscribeFromScheduledEvent(created.Id, alice);
        Assert.Equal(0, await Count());
    }

    [Fact]
    public async Task ScheduledEvent_InvalidArguments_ThrowAndWriteNothing()
    {
        await using var discord = Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var voice = guild.VoiceChannel("lounge");
        var end = Start.AddHours(1);

        Assert.Throws<ArgumentNullException>(() => guild.ScheduledEvent(null!, alice, "p", Start, end));
        Assert.Throws<ArgumentNullException>(() => guild.ScheduledEvent("n", alice, null!, Start, end));
        Assert.Throws<ArgumentNullException>(() => voice.ScheduledEvent(null!, alice, Start));
        Assert.Throws<ArgumentOutOfRangeException>(() => guild.ScheduledEvent("", alice, "p", Start, end));
        Assert.Throws<ArgumentOutOfRangeException>(() => guild.ScheduledEvent(new string('x', 101), alice, "p", Start, end));
        Assert.Throws<ArgumentOutOfRangeException>(() => guild.ScheduledEvent("n", alice, "", Start, end));
        Assert.Throws<ArgumentOutOfRangeException>(() => guild.ScheduledEvent("n", alice, new string('x', 101), Start, end));
        Assert.Throws<ArgumentOutOfRangeException>(() => guild.ScheduledEvent("n", alice, "p", Start, end, description: ""));
        Assert.Throws<ArgumentOutOfRangeException>(() => voice.ScheduledEvent("n", alice, Start, description: new string('x', 1001)));
        Assert.Throws<ArgumentOutOfRangeException>(() => voice.ScheduledEvent("n", alice, Start, id: 0));
        Assert.Throws<ArgumentException>(() => guild.ScheduledEvent("n", alice, "p", Start, Start));
        Assert.Throws<ArgumentException>(() => voice.ScheduledEvent("n", alice, end, Start));

        using var rest = discord.CreateRestClient();
        Assert.Empty(await rest.GetGuildScheduledEventsAsync(guild.Id, cancellationToken: Ct));
    }

    [Fact]
    public async Task Gestures_RefusedByTheState_SayWhy()
    {
        await using var discord = Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var robot = discord.ApplicationId;
        var outsider = discord.Seed.User("outsider");
        var voice = guild.VoiceChannel("lounge");
        var id = voice.ScheduledEvent("n", alice, Start.AddHours(1), id: 7);

        static void Refused(Action gesture, string expected) =>
            Assert.Equal(expected, Assert.Throws<InvalidOperationException>(gesture).Message);

        Refused(() => guild.StartScheduledEvent(1), $"Guild {guild.Id} has no scheduled event 1.");
        Refused(() => guild.DeleteScheduledEvent(1), $"Guild {guild.Id} has no scheduled event 1.");
        Refused(() => guild.EndScheduledEvent(id), "Scheduled event 7 is scheduled: only an active event can end.");
        Refused(() => guild.UnsubscribeFromScheduledEvent(id, alice), $"User {alice} is not subscribed to scheduled event 7.");
        guild.SubscribeToScheduledEvent(id, alice);
        Refused(() => guild.SubscribeToScheduledEvent(id, alice), $"User {alice} is already subscribed to scheduled event 7.");
        Assert.Throws<InvalidOperationException>(() => guild.SubscribeToScheduledEvent(id, outsider));
        guild.StartScheduledEvent(id);
        Refused(() => guild.StartScheduledEvent(id), "Scheduled event 7 is active: only a scheduled event can start.");
        Refused(() => guild.CancelScheduledEvent(id), "Scheduled event 7 is active: only a scheduled event can be canceled.");
        guild.EndScheduledEvent(id);
        Refused(() => guild.EndScheduledEvent(id), "Scheduled event 7 is completed: only an active event can end.");
        Refused(() => guild.SubscribeToScheduledEvent(id, alice), "Scheduled event 7 is completed: its subscriptions no longer change.");
        Refused(
            () => guild.UnsubscribeFromScheduledEvent(id, alice),
            "Scheduled event 7 is completed: its subscriptions no longer change."
        );
        var next = voice.ScheduledEvent("m", alice, Start.AddHours(1), id: 8);
        Refused(() => guild.SubscribeToScheduledEvent(next, robot), $"User {robot} is a bot: apps cannot subscribe to scheduled events.");
        // An unknown user, a creator who is no member and a taken ID.
        Assert.Throws<InvalidOperationException>(() => voice.ScheduledEvent("n", 1, Start));
        Assert.Throws<InvalidOperationException>(() => voice.ScheduledEvent("n", outsider, Start));
        Assert.Throws<InvalidOperationException>(() => voice.ScheduledEvent("n", alice, Start, id: 8));
    }

    [Fact]
    public async Task ScheduledEvent_OverOneHundred_Throws()
    {
        await using var discord = Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var voice = guild.VoiceChannel("lounge");
        for (var i = 0; i < 100; i++)
        {
            voice.ScheduledEvent("n", alice, Start.AddHours(1));
        }

        var refused = Assert.Throws<InvalidOperationException>(() => voice.ScheduledEvent("n", alice, Start.AddHours(1)));

        Assert.Equal($"Guild {guild.Id} already has 100 scheduled events that are scheduled or active.", refused.Message);
    }

    [Fact]
    public async Task Gestures_GuildWithoutTheBot_AreAccepted()
    {
        await using var discord = Create();
        var guild = discord.Seed.Guild("Elsewhere", withBot: false);
        var alice = guild.Member("alice");
        var voice = guild.VoiceChannel("lounge");

        var id = voice.ScheduledEvent("n", alice, Start.AddHours(1));
        guild.SubscribeToScheduledEvent(id, alice);
        guild.StartScheduledEvent(id);
        guild.EndScheduledEvent(id);
        guild.DeleteScheduledEvent(id);

        Assert.Empty(discord.Recorded.Requests);
    }

    [Fact]
    public async Task Gestures_AfterDispose_Throw()
    {
        var discord = Create();
        var guild = discord.Seed.Guild("Test");
        var voice = guild.VoiceChannel("lounge");
        await discord.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => guild.ScheduledEvent("n", 1, "p", Start, Start.AddHours(1)));
        Assert.Throws<ObjectDisposedException>(() => voice.ScheduledEvent("n", 1, Start));
        Assert.Throws<ObjectDisposedException>(() => guild.SubscribeToScheduledEvent(1, 1));
        Assert.Throws<ObjectDisposedException>(() => guild.UnsubscribeFromScheduledEvent(1, 1));
        Assert.Throws<ObjectDisposedException>(() => guild.StartScheduledEvent(1));
        Assert.Throws<ObjectDisposedException>(() => guild.EndScheduledEvent(1));
        Assert.Throws<ObjectDisposedException>(() => guild.CancelScheduledEvent(1));
        Assert.Throws<ObjectDisposedException>(() => guild.DeleteScheduledEvent(1));
    }

    [Fact]
    public async Task Gestures_WithAConnectedBot_DispatchWhatTheyChange()
    {
        await using var discord = Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var voice = guild.VoiceChannel("lounge");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildScheduledEvents });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        await discord.Gateway.FlushAsync(Ct);
        var before = discord.Recorded.GatewayFrames.Count;

        var id = voice.ScheduledEvent("n", alice, Start.AddHours(1));
        guild.SubscribeToScheduledEvent(id, alice);
        guild.StartScheduledEvent(id);
        guild.DeleteScheduledEvent(id);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(
            [
                "GUILD_SCHEDULED_EVENT_CREATE",
                "GUILD_SCHEDULED_EVENT_USER_ADD",
                "GUILD_SCHEDULED_EVENT_UPDATE",
                "GUILD_SCHEDULED_EVENT_DELETE",
            ],
            discord.Recorded.GatewayFrames.Skip(before).Select(frame => frame.EventName)
        );
    }
}
