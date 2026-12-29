using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using static Enx.NetCord.Testing.Tests.Rest.Messages.MessagesTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Polls;

/// <summary>A guild with a text channel, two members and a fake clock, and the keys of the poll routes.</summary>
internal sealed class PollTestContext : IAsyncDisposable
{
    public const string VotersKey = "GET /channels/{channel_id}/polls/{message_id}/answers/{answer_id}";
    public const string ExpireKey = "POST /channels/{channel_id}/polls/{message_id}/expire";

    public const GatewayIntents Intents =
        GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.DirectMessages | GatewayIntents.MessageContent;

    public static readonly DateTimeOffset Start = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly List<GatewayClient> _clients = [];

    private PollTestContext(FakeDiscord discord, FakeTimeProvider clock, SeededGuild guild)
    {
        Discord = discord;
        Clock = clock;
        Guild = guild;
        General = guild.TextChannel("general");
        Alice = guild.Member("alice");
        Bob = guild.Member("bob");
        Rest = discord.CreateRestClient();
    }

    public FakeDiscord Discord { get; }

    public FakeTimeProvider Clock { get; }

    public SeededGuild Guild { get; }

    public SeededTextChannel General { get; }

    public ulong Alice { get; }

    public ulong Bob { get; }

    public ulong BotId => Discord.ApplicationId;

    public RestClient Rest { get; }

    /// <summary>Creates the context; <paramref name="botPermissions"/> limits the managed role of the bot, an administrator by default.</summary>
    public static PollTestContext Create(Permissions botPermissions = Permissions.Administrator)
    {
        var clock = new FakeTimeProvider(Start);
        var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        return new PollTestContext(discord, clock, discord.Seed.Guild("Test", botPermissions: botPermissions));
    }

    /// <summary>A poll of one hour with two answers, "A" and "B".</summary>
    public static MessagePollProperties Poll(bool multiselect = false, params string[] answers) =>
        new(
            new MessagePollMediaProperties { Text = "Best?" },
            (answers.Length > 0 ? answers : ["A", "B"]).Select(answer => new MessagePollAnswerProperties(
                new MessagePollMediaProperties { Text = answer }
            ))
        )
        {
            DurationInHours = 1,
            AllowMultiselect = multiselect,
        };

    /// <summary>Sends a poll of the bot through REST.</summary>
    public Task<RestMessage> SendPollAsync(ulong? channelId = null, bool multiselect = false) =>
        Rest.SendMessageAsync(channelId ?? General.Id, new MessageProperties { Poll = Poll(multiselect) }, cancellationToken: Ct);

    /// <summary>Makes every poll of the context due.</summary>
    public void Expire() => Clock.Advance(TimeSpan.FromHours(2));

    public Task<RestMessage> GetAsync(ulong messageId, ulong? channelId = null) =>
        Rest.GetMessageAsync(channelId ?? General.Id, messageId, cancellationToken: Ct);

    /// <summary>The messages of a channel, newest first.</summary>
    public async Task<List<RestMessage>> MessagesAsync(ulong? channelId = null)
    {
        var messages = new List<RestMessage>();
        await foreach (var message in Rest.GetMessagesAsync(channelId ?? General.Id).WithCancellation(Ct))
        {
            messages.Add(message);
        }

        return messages;
    }

    public async Task<List<ulong>> VotersAsync(ulong messageId, int answerId, ulong? channelId = null)
    {
        var voters = new List<ulong>();
        await foreach (var voter in Rest.GetMessagePollAnswerVotersAsync(channelId ?? General.Id, messageId, answerId).WithCancellation(Ct))
        {
            voters.Add(voter.Id);
        }

        return voters;
    }

    /// <summary>Connects a Gateway client and waits for it to be ready.</summary>
    public async Task<GatewayClient> ConnectAsync()
    {
        var client = Discord.CreateGatewayClient(new() { Intents = Intents });
        _clients.Add(client);
        await client.StartAsync(cancellationToken: Ct);
        await Discord.Gateway.WaitForReadyAsync(client, Ct);
        await Discord.Gateway.FlushAsync(Ct);
        return client;
    }

    /// <summary>The number of frames so far, to read the events of what follows.</summary>
    public int Mark() => Discord.Recorded.GatewayFrames.Count;

    /// <summary>The names of the dispatches after <paramref name="mark"/>, once the Gateway is idle.</summary>
    public async Task<List<string>> EventsSinceAsync(int mark)
    {
        await Discord.Gateway.FlushAsync(Ct);
        return [.. Discord.Recorded.GatewayFrames.Skip(mark).Select(frame => frame.EventName).OfType<string>()];
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var client in _clients)
        {
            client.Dispose();
        }

        Rest.Dispose();
        await Discord.DisposeAsync();
    }
}
