using System.Collections.Concurrent;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Gateway.DispatchTestSupport;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// What a connected bot sees of its responses in a guild it is not a member of (M2-13B; ADR 0007, amendment 07D, § 4, and 07B, § 2; UR-127):
/// nothing of a public one, a fact of a guild it cannot see; an ephemeral one without guild, as everywhere.
/// </summary>
public sealed class UserInstallDispatchTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<InteractionResult> AnswerAsync(FakeDiscord discord, ulong user, ulong channel, string content, MessageFlags? flags)
        => discord.Interactions.SlashCommand("ping", user, channel).WithUserInstall().ExecuteAsync(
            i => i.SendResponseAsync(InteractionCallback.Message(new InteractionMessageProperties { Content = content, Flags = flags }), cancellationToken: Ct),
            cancellationToken: Ct);

    [Fact, Parity("MESSAGE_CREATE"), Parity("rule:ephemeral")]
    public async Task Response_InAGuildWithoutTheBot_OnlyTheEphemeralOneIsDispatched()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Elsewhere", withBot: false);
        var lobby = guild.TextChannel("lobby");
        var alice = guild.Member("alice");
        using var client = discord.CreateGatewayClient(new()
        {
            Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.DirectMessages | GatewayIntents.MessageContent,
        });
        var created = new ConcurrentQueue<Message>();
        client.MessageCreate += message =>
        {
            created.Enqueue(message);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        await AnswerAsync(discord, alice, lobby.Id, "public", null);
        var secret = await AnswerAsync(discord, alice, lobby.Id, "secret", MessageFlags.Ephemeral);
        await discord.Gateway.FlushAsync(Ct);

        var message = Assert.Single(created);
        Assert.Equal((secret.Response!.Id, "secret"), (message.Id, message.Content));
        Assert.Null(message.GuildId);
    }

    [Fact, Parity("MESSAGE_CREATE"), Parity("rule:ephemeral")]
    public async Task EphemeralResponse_InAGuildWithoutTheBot_HasNoGuildFieldOnTheWire()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Elsewhere", withBot: false);
        var lobby = guild.TextChannel("lobby");
        var alice = guild.Member("alice");
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.DirectMessages);

        await AnswerAsync(discord, alice, lobby.Id, "secret", MessageFlags.Ephemeral);
        var created = await ReceiveDispatchAsync(connection, "MESSAGE_CREATE");

        Assert.Equal(Id(lobby.Id), created.GetProperty("channel_id").GetString());
        Assert.False(created.TryGetProperty("guild_id", out _));
        Assert.False(created.TryGetProperty("member", out _));
    }
}
