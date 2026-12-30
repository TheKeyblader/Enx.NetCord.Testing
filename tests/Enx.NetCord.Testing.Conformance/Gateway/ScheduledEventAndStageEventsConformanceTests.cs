using NetCord.Gateway;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Gateway;

/// <summary>
/// The scheduled event and stage events received by the real NetCord <see cref="GatewayClient"/>: the objects checked against the schemas of
/// the REST resources, which <c>events/gateway-events.mdx</c> refers to, and the user events against their table of fields.
/// </summary>
[Trait("Category", "Conformance")]
public sealed class ScheduledEventAndStageEventsConformanceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A guard, not a delay: a barrier of the fake that never completes fails the test instead of blocking it.
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(5);

    [Fact]
    [Parity("GUILD_CREATE")]
    [Parity("GUILD_SCHEDULED_EVENT_CREATE")]
    [Parity("GUILD_SCHEDULED_EVENT_UPDATE")]
    [Parity("GUILD_SCHEDULED_EVENT_DELETE")]
    [Parity("GUILD_SCHEDULED_EVENT_USER_ADD")]
    [Parity("GUILD_SCHEDULED_EVENT_USER_REMOVE")]
    [Parity("STAGE_INSTANCE_CREATE")]
    [Parity("STAGE_INSTANCE_UPDATE")]
    [Parity("STAGE_INSTANCE_DELETE")]
    public async Task EventsAndStages_EveryDispatch_HasTheDocumentedShape()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var start = DateTimeOffset.UnixEpoch.AddYears(100);
        guild.ScheduledEvent("Picnic", alice, "Paris", start, start.AddHours(1));
        var open = guild.StageChannel("open");
        open.OpenStage("Questions");
        var stage = guild.StageChannel("stage");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildScheduledEvents });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct).WaitAsync(Guard, Ct);

        var id = stage.ScheduledEvent("Town hall", alice, start);
        guild.SubscribeToScheduledEvent(id, alice);
        guild.UnsubscribeFromScheduledEvent(id, alice);
        guild.StartScheduledEvent(id);
        await client.Rest.ModifyStageInstanceAsync(stage.Id, static options => options.Topic = "Answers", cancellationToken: Ct);
        guild.EndScheduledEvent(id);
        guild.DeleteScheduledEvent(id);
        await discord.Gateway.FlushAsync(Ct).WaitAsync(Guard, Ct);

        var frames = discord.Recorded.GatewayFrames.Where(static frame => frame.EventName is not (null or "READY")).ToArray();
        Assert.Equal(
            [
                "GUILD_CREATE",
                "GUILD_SCHEDULED_EVENT_CREATE",
                "GUILD_SCHEDULED_EVENT_USER_ADD",
                "GUILD_SCHEDULED_EVENT_USER_REMOVE",
                "STAGE_INSTANCE_CREATE",
                "GUILD_SCHEDULED_EVENT_UPDATE",
                "STAGE_INSTANCE_UPDATE",
                "STAGE_INSTANCE_DELETE",
                "GUILD_SCHEDULED_EVENT_UPDATE",
                "GUILD_SCHEDULED_EVENT_DELETE",
            ],
            frames.Select(static frame => frame.EventName)
        );

        var guildCreate = frames[0].Data!.Value;
        ThreadShape.Conforms(Assert.Single(guildCreate.GetProperty("stage_instances").EnumerateArray()), "StageInstanceResponse");
        ThreadShape.Conforms(
            Assert.Single(guildCreate.GetProperty("guild_scheduled_events").EnumerateArray()),
            "ExternalScheduledEventResponse"
        );
        foreach (var frame in frames[1..])
        {
            var data = frame.Data!.Value;
            switch (frame.EventName)
            {
                case "GUILD_SCHEDULED_EVENT_USER_ADD" or "GUILD_SCHEDULED_EVENT_USER_REMOVE":
                    Assert.Equal(["guild_scheduled_event_id", "user_id", "guild_id"], ThreadShape.Names(data));
                    break;
                case "STAGE_INSTANCE_CREATE" or "STAGE_INSTANCE_UPDATE" or "STAGE_INSTANCE_DELETE":
                    ThreadShape.Conforms(data, "StageInstanceResponse");
                    break;
                default:
                    ThreadShape.Conforms(data, "StageScheduledEventResponse");
                    break;
            }
        }
    }
}
