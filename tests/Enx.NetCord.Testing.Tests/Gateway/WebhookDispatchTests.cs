using System.Collections.Concurrent;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Gateway.DispatchTestSupport;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M3-03G: <c>WEBHOOKS_UPDATE</c> translated from the <c>WebhooksUpdated</c> fact of the state, received by the real NetCord
/// <see cref="GatewayClient"/> under <c>GUILD_WEBHOOKS</c>. The two events of a move and the silence of a deleted channel (UR-187) are
/// hypotheses.
/// </summary>
public sealed class WebhookDispatchTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact, Parity("WEBHOOKS_UPDATE")]
    public async Task CreateModifyDeleteWebhook_EachSendsOneWebhooksUpdateOfItsChannel()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var client = await StartAsync(discord, GatewayIntents.GuildWebhooks);
        var events = Observe(client);
        var before = client.SequenceNumber;

        var webhook = await client.Rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal([(guild.Id, general.Id)], events);

        await client.Rest.ModifyWebhookAsync(webhook.Id, o => o.Name = "renamed", cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal(2, events.Count);

        await client.Rest.DeleteWebhookAsync(webhook.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal(Enumerable.Repeat((guild.Id, general.Id), 3), events);
        Assert.Equal(before + 3, client.SequenceNumber);
    }

    [Fact, Parity("WEBHOOKS_UPDATE")]
    public async Task ModifyWebhook_MovedToAnotherChannel_SendsTheChannelItLeftThenTheNewOne()
    {
        // Hypothesis: the docs only say « Sent when a guild channel's webhook is created, updated, or deleted ».
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var other = guild.TextChannel("other");
        using var client = await StartAsync(discord, GatewayIntents.GuildWebhooks);
        var webhook = await client.Rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        var events = Observe(client);

        await client.Rest.ModifyWebhookAsync(webhook.Id, o => o.ChannelId = other.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([(guild.Id, general.Id), (guild.Id, other.Id)], events);
    }

    [Fact, Parity("WEBHOOKS_UPDATE")]
    public async Task ModifyWebhook_SameName_StillSendsOneAndExecutingItSendsNone()
    {
        // Hypothesis for the unchanged webhook: webhook.mdx says that a modification « Fires a Webhooks Update », without a condition.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var client = await StartAsync(discord, GatewayIntents.GuildWebhooks);
        var webhook = await client.Rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        var events = Observe(client);

        await client.Rest.ExecuteWebhookAsync(
            webhook.Id,
            webhook.Token,
            new WebhookMessageProperties { Content = "hello" },
            cancellationToken: Ct
        );
        await discord.Gateway.FlushAsync(Ct);
        Assert.Empty(events);

        await client.Rest.ModifyWebhookAsync(webhook.Id, o => o.Name = "hook", cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal([(guild.Id, general.Id)], events);
    }

    [Fact, Parity("WEBHOOKS_UPDATE")]
    public async Task ModifyThenDeleteWebhook_ThroughItsToken_SendWebhooksUpdate()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var client = await StartAsync(discord, GatewayIntents.GuildWebhooks);
        var webhook = await client.Rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        var events = Observe(client);

        await client.Rest.ModifyWebhookWithTokenAsync(webhook.Id, webhook.Token, o => o.Name = "renamed", cancellationToken: Ct);
        await client.Rest.DeleteWebhookWithTokenAsync(webhook.Id, webhook.Token, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([(guild.Id, general.Id), (guild.Id, general.Id)], events);
    }

    [Fact, Parity("WEBHOOKS_UPDATE")]
    public async Task CreateWebhook_RawShape_IsTheOneOfTheDocs()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.GuildWebhooks);

        await rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        var d = await ReceiveDispatchAsync(connection, "WEBHOOKS_UPDATE");

        Assert.Equal(["guild_id", "channel_id"], Names(d));
        Assert.Equal((Id(guild.Id), Id(general.Id)), (d.GetProperty("guild_id").GetString(), d.GetProperty("channel_id").GetString()));
    }

    [Fact, Parity("WEBHOOKS_UPDATE"), Parity("intents-filter")]
    public async Task Webhooks_WithoutGuildWebhooksIntent_AreNotReceived()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var client = await StartAsync(discord, GatewayIntents.All & ~GatewayIntents.GuildWebhooks);
        var events = Observe(client);
        var entries = new ConcurrentQueue<AuditLogEvent>();
        client.GuildAuditLogEntryCreate += entry =>
        {
            entries.Enqueue(entry.ActionType);
            return default;
        };
        var before = client.SequenceNumber;

        var webhook = await client.Rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        await client.Rest.DeleteWebhookAsync(webhook.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        // The audit log entries, under GUILD_MODERATION, and nothing else.
        Assert.Empty(events);
        Assert.Equal([AuditLogEvent.WebhookCreate, AuditLogEvent.WebhookDelete], entries);
        Assert.Equal(before + 2, client.SequenceNumber);
    }

    [Fact, Parity("WEBHOOKS_UPDATE"), Parity("membership-filter")]
    public async Task Webhooks_OfAGuildTheBotLeft_AreNotReceived()
    {
        // The token of the webhook still changes it once the bot is gone: the state commits, the Gateway stays silent.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var client = await StartAsync(discord, GatewayIntents.Guilds | GatewayIntents.GuildWebhooks);
        var webhook = await client.Rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        await client.Rest.LeaveGuildAsync(guild.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        var events = Observe(client);
        var before = client.SequenceNumber;

        var renamed = await client.Rest.ModifyWebhookWithTokenAsync(
            webhook.Id,
            webhook.Token,
            o => o.Name = "renamed",
            cancellationToken: Ct
        );
        await client.Rest.DeleteWebhookWithTokenAsync(webhook.Id, webhook.Token, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal("renamed", renamed.Name);
        Assert.Empty(events);
        Assert.Equal(before, client.SequenceNumber);
    }

    [Fact, Parity("WEBHOOKS_UPDATE"), Parity("CHANNEL_DELETE")]
    public async Task DeleteChannel_WithAWebhook_SendsChannelDeleteAlone()
    {
        // Hypothesis, UR-187 (step 6): the docs do not say whether the webhooks that go with their channel are announced.
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var client = await StartAsync(discord, GatewayIntents.Guilds | GatewayIntents.GuildWebhooks);
        await client.Rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        var events = Observe(client);
        var before = client.SequenceNumber;

        await client.Rest.DeleteChannelAsync(general.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Empty(events);
        discord.Recorded.GatewayFrames.ShouldHaveDispatchedOnce("CHANNEL_DELETE");
        Assert.Equal(before + 1, client.SequenceNumber);
    }

    private static async Task<GatewayClient> StartAsync(FakeDiscord discord, GatewayIntents intents)
    {
        var client = discord.CreateGatewayClient(new() { Intents = intents });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        return client;
    }

    /// <summary>Records the guild and channel of each <c>WEBHOOKS_UPDATE</c> of a client, in order.</summary>
    private static ConcurrentQueue<(ulong GuildId, ulong ChannelId)> Observe(GatewayClient client)
    {
        var events = new ConcurrentQueue<(ulong GuildId, ulong ChannelId)>();
        client.WebhooksUpdate += args =>
        {
            events.Enqueue((args.GuildId, args.ChannelId));
            return default;
        };
        return events;
    }
}
