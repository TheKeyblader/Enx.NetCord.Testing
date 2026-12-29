using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Rest.Threads;

/// <summary>A guild with a text channel, an announcement channel and a member, and the keys of the thread routes.</summary>
internal sealed class ThreadTestContext : IAsyncDisposable
{
    public const string CreateKey = "POST /channels/{channel_id}/threads";
    public const string CreateFromMessageKey = "POST /channels/{channel_id}/messages/{message_id}/threads";
    public const string GetKey = "GET /channels/{channel_id}";
    public const string DeleteKey = "DELETE /channels/{channel_id}";
    public const string SendKey = "POST /channels/{channel_id}/messages";

    public static readonly DateTimeOffset Start = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    /// <summary>What a bot without a managed role needs to open a public thread and write in it.</summary>
    public const Permissions PublicWriter =
        Permissions.ViewChannel | Permissions.ReadMessageHistory | Permissions.CreatePublicThreads | Permissions.SendMessagesInThreads;

    private ThreadTestContext(FakeDiscord discord, FakeTimeProvider clock, SeededGuild guild)
    {
        Discord = discord;
        Clock = clock;
        Guild = guild;
        General = guild.TextChannel("general");
        News = guild.AnnouncementChannel("news");
        Alice = guild.Member("alice");
        Rest = discord.CreateRestClient();
    }

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public FakeDiscord Discord { get; }

    public FakeTimeProvider Clock { get; }

    public SeededGuild Guild { get; }

    public SeededTextChannel General { get; }

    public SeededTextChannel News { get; }

    public ulong Alice { get; }

    public RestClient Rest { get; }

    public static ThreadTestContext Create()
    {
        var clock = new FakeTimeProvider(Start);
        var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        return new ThreadTestContext(discord, clock, discord.Seed.Guild("Test"));
    }

    /// <summary>The bot only has what <c>@everyone</c> grants: no managed role.</summary>
    public static ThreadTestContext CreatePlain(Permissions everyone)
    {
        var clock = new FakeTimeProvider(Start);
        var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        guild.SetRolePermissions(guild.Id, everyone);
        return new ThreadTestContext(discord, clock, guild);
    }

    /// <summary>Replaces what <c>@everyone</c> grants.</summary>
    public void Grant(Permissions everyone) => Guild.SetRolePermissions(Guild.Id, everyone);

    public Task<GuildThread> CreateThreadAsync(string name = "topic", ChannelType? type = ChannelType.PublicGuildThread) =>
        Rest.CreateGuildThreadAsync(General.Id, new GuildThreadProperties(name) { ChannelType = type }, cancellationToken: Ct);

    public Task<GuildThread> CreateThreadFromMessageAsync(ulong messageId, string name = "topic") =>
        Rest.CreateGuildThreadAsync(General.Id, messageId, new GuildThreadFromMessageProperties(name), cancellationToken: Ct);

    public Task<RestMessage> SendAsync(ulong channelId, string content = "hello") =>
        Rest.SendMessageAsync(channelId, new MessageProperties { Content = content }, cancellationToken: Ct);

    public async Task<GuildThread> GetThreadAsync(ulong threadId) =>
        Assert.IsAssignableFrom<GuildThread>(await Rest.GetChannelAsync(threadId, cancellationToken: Ct));

    public async Task<GuildThread> ModifyAsync(ulong threadId, Action<GuildChannelOptions> change) =>
        Assert.IsAssignableFrom<GuildThread>(await Rest.ModifyGuildChannelAsync(threadId, change, cancellationToken: Ct));

    public async Task<List<RestMessage>> MessagesAsync(ulong channelId)
    {
        var messages = new List<RestMessage>();
        await foreach (var message in Rest.GetMessagesAsync(channelId).WithCancellation(Ct))
        {
            messages.Add(message);
        }

        return messages;
    }

    /// <summary>The JSON of the response of the latest recorded request.</summary>
    public JsonElement LastResponse() => Discord.Recorded.Requests[^1].ResponseBody!.Value;

    public async ValueTask DisposeAsync()
    {
        Rest.Dispose();
        await Discord.DisposeAsync();
    }
}
