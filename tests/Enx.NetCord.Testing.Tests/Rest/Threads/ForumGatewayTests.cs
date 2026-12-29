using System.Text.Json;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Threads.ThreadTestContext;

namespace Enx.NetCord.Testing.Tests.Rest.Threads;

/// <summary>What the real <see cref="GatewayClient"/> receives for a forum: its tags, its posts and their changes.</summary>
public sealed class ForumGatewayTests
{
    private static async Task<GatewayClient> StartAsync(FakeDiscord discord)
    {
        var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        return client;
    }

    private static async Task<RecordedGatewayFrame[]> FramesOfAsync(FakeDiscord discord, Func<Task> gesture)
    {
        await discord.Gateway.FlushAsync(Ct);
        var before = discord.Recorded.GatewayFrames.Count;
        await gesture();
        await discord.Gateway.FlushAsync(Ct);
        return [.. discord.Recorded.GatewayFrames.Skip(before).Where(frame => frame.EventName is not null)];
    }

    private static string[] Ids(JsonElement data, string name) =>
        [.. data.GetProperty(name).EnumerateArray().Select(id => id.GetString()!)];

    [Fact, Parity("THREAD_CREATE"), Parity("THREAD_MEMBERS_UPDATE"), Parity("MESSAGE_CREATE")]
    public async Task CreatePost_IsReceivedWithItsTagsItsMemberThenItsFirstMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var forum = guild.ForumChannel("support");
        var tag = forum.Tag("bug");
        using var client = await StartAsync(discord);
        PublicGuildThread? created = null;
        Message? message = null;
        client.GuildThreadCreate += args =>
        {
            created = Assert.IsType<PublicGuildThread>(args.Thread);
            return default;
        };
        client.MessageCreate += received =>
        {
            message = received;
            return default;
        };

        ForumGuildThread post = null!;
        var frames = await FramesOfAsync(discord, async () =>
            post = await client.Rest.CreateForumGuildThreadAsync(
                forum.Id,
                new ForumGuildThreadProperties("title", new ForumGuildThreadMessageProperties { Content = "body" }) { AppliedTags = [tag] },
                cancellationToken: Ct
            )
        );

        // Hypothesis, UR-204 and UR-207: this order.
        Assert.Equal(["THREAD_CREATE", "THREAD_MEMBERS_UPDATE", "MESSAGE_CREATE"], frames.Select(frame => frame.EventName));
        var thread = frames[0].Data!.Value;
        Assert.True(thread.GetProperty("newly_created").GetBoolean());
        Assert.Equal([tag.ToString()], Ids(thread, "applied_tags"));
        Assert.False(thread.TryGetProperty("message", out _));
        Assert.Equal([tag], created!.AppliedTags!);
        Assert.Equal((post.Id, post.Id, "body"), (message!.Id, message.ChannelId, message.Content));
        Assert.Equal([tag], Assert.IsType<PublicGuildThread>(client.Cache.Guilds[guild.Id].ActiveThreads[post.Id]).AppliedTags!);
    }

    [Fact, Parity("THREAD_UPDATE")]
    public async Task ModifyPost_ItsTagsAndPin_AreReceivedInAThreadUpdate()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var forum = guild.ForumChannel("support");
        var tag = forum.Tag("bug");
        var post = forum.Post("title", "body", guild.Member("alice"));
        using var client = await StartAsync(discord);

        var frames = await FramesOfAsync(discord, () =>
            client.Rest.ModifyGuildChannelAsync(
                post.Id,
                options =>
                {
                    options.AppliedTags = [tag];
                    options.Flags = ChannelFlags.Pinned;
                },
                cancellationToken: Ct
            )
        );

        var frame = Assert.Single(frames);
        Assert.Equal("THREAD_UPDATE", frame.EventName);
        Assert.Equal([tag.ToString()], Ids(frame.Data!.Value, "applied_tags"));
        Assert.Equal((int)ChannelFlags.Pinned, frame.Data!.Value.GetProperty("flags").GetInt32());
    }

    [Fact, Parity("CHANNEL_UPDATE")]
    public async Task ForumTags_AreReceivedInAChannelUpdate()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var forum = guild.ForumChannel("support");
        using var client = await StartAsync(discord);
        ForumGuildChannel Cached() => Assert.IsType<ForumGuildChannel>(client.Cache.Guilds[guild.Id].Channels[forum.Id]);

        var seeded = await FramesOfAsync(discord, () =>
        {
            forum.Tag("bug");
            return Task.CompletedTask;
        });
        Assert.Equal("bug", Assert.Single(Cached().AvailableTags).Name);

        var patched = await FramesOfAsync(discord, () =>
            client.Rest.ModifyGuildChannelAsync(
                forum.Id,
                options => options.AvailableTags = [new ForumTagProperties("idea")],
                cancellationToken: Ct
            )
        );

        Assert.Equal("CHANNEL_UPDATE", Assert.Single(seeded).EventName);
        Assert.Equal("CHANNEL_UPDATE", Assert.Single(patched).EventName);
        Assert.Equal("idea", Assert.Single(Cached().AvailableTags).Name);
    }
}
