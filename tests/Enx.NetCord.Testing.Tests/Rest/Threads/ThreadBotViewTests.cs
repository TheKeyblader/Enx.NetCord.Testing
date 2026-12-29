using System.Collections.Concurrent;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Threads.ThreadTestContext;

namespace Enx.NetCord.Testing.Tests.Rest.Threads;

/// <summary>
/// What a real <see cref="GatewayClient"/> is told of a thread depends on what the bot sees of it (ADR 0019, § 7; ADR 0020, § 4): the parent,
/// and for a private thread being in it or <c>MANAGE_THREADS</c>. The silence itself is a hypothesis (UR-214). The <c>THREAD_*</c>
/// dispatches do not judge the view of the parent yet (M4-REST-01G).
/// </summary>
public sealed class ThreadBotViewTests
{
    private const GatewayIntents Intents =
        GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.GuildMessageReactions | GatewayIntents.GuildMessageTyping;

    private static async Task<GatewayClient> StartAsync(FakeDiscord discord)
    {
        var client = discord.CreateGatewayClient(new() { Intents = Intents });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        return client;
    }

    /// <summary>Runs a gesture and returns the dispatches it brings, in order.</summary>
    private static async Task<string[]> DispatchesOfAsync(FakeDiscord discord, Func<Task> gesture)
    {
        await discord.Gateway.FlushAsync(Ct);
        var before = discord.Recorded.GatewayFrames.Count;
        await gesture();
        await discord.Gateway.FlushAsync(Ct);
        return [.. discord.Recorded.GatewayFrames.Skip(before).Select(frame => frame.EventName).OfType<string>()];
    }

    private static Task<string[]> DispatchesOfAsync(FakeDiscord discord, Action gesture) => DispatchesOfAsync(discord, () =>
        {
            gesture();
            return Task.CompletedTask;
        });

    [Fact]
    [Parity("channel-visibility")]
    [Parity("MESSAGE_CREATE")]
    [Parity("MESSAGE_REACTION_ADD")]
    [Parity("TYPING_START")]
    [Parity("CHANNEL_PINS_UPDATE")]
    public async Task Content_OfAThread_FollowsTheViewOfItsParent()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var thread = general.Thread("topic", alice);
        using var client = await StartAsync(discord);
        var received = new ConcurrentQueue<Message>();
        client.MessageCreate += message =>
        {
            received.Enqueue(message);
            return default;
        };

        void Activity()
        {
            var id = thread.Message("hello", alice);
            thread.Reaction(id, "👍", alice);
            thread.Typing(alice);
            thread.Pin(id, alice);
            thread.EditMessage(id, "edited");
            thread.DeleteMessage(id);
        }

        string[] told =
        [
            "MESSAGE_CREATE",
            "MESSAGE_REACTION_ADD",
            "TYPING_START",
            "MESSAGE_UPDATE",
            "CHANNEL_PINS_UPDATE",
            "MESSAGE_CREATE",
            "MESSAGE_UPDATE",
            "MESSAGE_DELETE",
        ];
        Assert.Equal(told, await DispatchesOfAsync(discord, Activity));
        Assert.Equal([thread.Id, thread.Id], received.Select(message => message.ChannelId));

        general.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);
        Assert.Empty(await DispatchesOfAsync(discord, Activity));

        general.RemovePermissionOverwrite(guild.Id);
        Assert.Equal(told, await DispatchesOfAsync(discord, Activity));
        Assert.Equal(4, received.Count);
    }

    [Fact]
    [Parity("channel-visibility")]
    [Parity("MESSAGE_CREATE")]
    public async Task Content_OfAPrivateThread_TakesBeingInItOrManageThreads()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var general = guild.TextChannel("general");
        general.SetPermissionOverwrite(discord.ApplicationId, allow: Permissions.CreatePrivateThreads | Permissions.SendMessagesInThreads);
        var alice = guild.Member("alice");
        var theirs = general.PrivateThread("staff", alice);
        using var rest = discord.CreateRestClient();
        var mine = await rest.CreateGuildThreadAsync(
            general.Id,
            new GuildThreadProperties("mine") { ChannelType = ChannelType.PrivateGuildThread },
            cancellationToken: Ct
        );
        using var client = await StartAsync(discord);

        Assert.Empty(await DispatchesOfAsync(discord, () => theirs.Message("secret", alice)));
        Assert.Equal(
            ["MESSAGE_CREATE"],
            await DispatchesOfAsync(discord, () => rest.SendMessageAsync(mine.Id, "hello", cancellationToken: Ct))
        );

        general.SetPermissionOverwrite(discord.ApplicationId, allow: Permissions.ManageThreads);
        Assert.Equal(["MESSAGE_CREATE"], await DispatchesOfAsync(discord, () => theirs.Message("seen", alice)));
    }

    [Fact]
    [Parity("channel-visibility")]
    [Parity("MESSAGE_CREATE")]
    [Parity("PUT /channels/{channel_id}/thread-members/@me")]
    [Parity("DELETE /channels/{channel_id}/thread-members/@me")]
    public async Task Content_OfAPrivateThread_IsToldOnceTheBotEntersAndNoLongerOnceItLeaves()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var thread = general.PrivateThread("staff", alice);
        using var rest = discord.CreateRestClient();
        using var client = await StartAsync(discord);

        Assert.Empty(await DispatchesOfAsync(discord, () => thread.Message("before", alice)));
        Assert.Equal(
            ["THREAD_CREATE", "THREAD_MEMBERS_UPDATE"],
            await DispatchesOfAsync(discord, () => thread.AddMember(discord.ApplicationId))
        );
        Assert.Equal(["MESSAGE_CREATE"], await DispatchesOfAsync(discord, () => thread.Message("inside", alice)));

        await rest.LeaveGuildThreadAsync(thread.Id, cancellationToken: Ct);
        Assert.Empty(await DispatchesOfAsync(discord, () => thread.Message("after", alice)));

        // A seeded message of the bot brings it back in, and is told to it.
        Assert.Equal(
            ["THREAD_CREATE", "THREAD_MEMBERS_UPDATE", "MESSAGE_CREATE"],
            await DispatchesOfAsync(discord, () => thread.Message("back", discord.ApplicationId))
        );
        Assert.Equal(["MESSAGE_CREATE"], await DispatchesOfAsync(discord, () => thread.Message("still", alice)));
    }

    // The deletion of a channel opens a tracked commit of the view; a hidden channel elsewhere makes it compare what the bot sees.
    [Fact]
    [Parity("channel-visibility")]
    [Parity("CHANNEL_DELETE")]
    public async Task ThreadFacts_AreTranslatedAndLeaveTheViewOfChannelsAlone()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: Permissions.ManageChannels | Permissions.ManageThreads);
        var general = guild.TextChannel("general");
        var hidden = guild.TextChannel("hidden");
        hidden.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        using var client = await StartAsync(discord);
        SeededThread thread = null!;

        Assert.Equal(["THREAD_CREATE", "MESSAGE_CREATE"], await DispatchesOfAsync(discord, () => thread = general.Thread("topic", alice)));
        // Known gap, to be inverted by M4-REST-01G: Discord would tell nothing of a thread whose parent the bot does not see. The system
        // message of the parent is already withheld.
        Assert.Equal(["THREAD_CREATE"], await DispatchesOfAsync(discord, () => hidden.Thread("unseen", alice)));
        Assert.Equal(["THREAD_DELETE"], await DispatchesOfAsync(discord, () => rest.DeleteChannelAsync(thread.Id, cancellationToken: Ct)));
        general.Thread("other", alice);

        Assert.Equal(
            ["CHANNEL_DELETE"],
            await DispatchesOfAsync(discord, () => rest.DeleteChannelAsync(general.Id, cancellationToken: Ct))
        );
        Assert.DoesNotContain(general.Id, client.Cache.Guilds[guild.Id].Channels.Keys);
    }
}
