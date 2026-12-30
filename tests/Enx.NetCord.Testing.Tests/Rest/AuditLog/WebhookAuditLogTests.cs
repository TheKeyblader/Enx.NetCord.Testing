using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.AuditLog.AuditLogTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Webhooks.WebhooksTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.AuditLog;

/// <summary>
/// The entries of the webhooks (M4-REST-08E): actions 50 to 52, the <c>webhooks</c> list of the read, which carries no token, and the
/// token routes, which write nothing.
/// </summary>
public sealed class WebhookAuditLogTests
{
    private const string Create = "POST /channels/{channel_id}/webhooks";
    private const string Modify = "PATCH /webhooks/{webhook_id}";
    private const string Delete = "DELETE /webhooks/{webhook_id}";
    private const string ModifyByToken = "PATCH /webhooks/{webhook_id}/{webhook_token}";
    private const string DeleteByToken = "DELETE /webhooks/{webhook_id}/{webhook_token}";
    private const string Log = "GET /guilds/{guild_id}/audit-logs";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity(Create)]
    [Parity(Modify)]
    [Parity(Delete)]
    public async Task CreateModifyDeleteWebhook_Bot_WritesEntriesAboutTheWebhook()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var other = guild.TextChannel("other");
        using var rest = discord.CreateRestClient();

        var webhook = await rest.CreateWebhookAsync(general.Id, new("hook") { Avatar = Png }, Reason("new"), Ct);
        var moved = await rest.ModifyWebhookAsync(
            webhook.Id,
            o =>
            {
                o.Name = "renamed";
                o.Avatar = ImageProperties.Empty;
                o.ChannelId = other.Id;
            },
            Reason("moved"),
            Ct
        );
        await rest.DeleteWebhookAsync(webhook.Id, Reason("gone"), Ct);

        var log = await ReadLogAsync(rest, guild.Id);
        Assert.Equal(
            [AuditLogEvent.WebhookCreate, AuditLogEvent.WebhookUpdate, AuditLogEvent.WebhookDelete],
            log.Select(entry => entry.ActionType)
        );
        Assert.All(log, entry => Assert.Equal((discord.ApplicationId, webhook.Id), (entry.UserId!.Value, entry.TargetId!.Value)));
        Assert.Equal(["new", "moved", "gone"], log.Select(entry => entry.Reason));
        var avatar = webhook.AvatarHash;
        Assert.Equal(
            [
                "name: none -> \"hook\"",
                $"channel_id: none -> \"{general.Id}\"",
                $"avatar_hash: none -> \"{avatar}\"",
                $"application_id: none -> \"{discord.ApplicationId}\"",
            ],
            ChangesOf(log[0])
        );
        Assert.Equal(
            ["name: \"hook\" -> \"renamed\"", $"channel_id: \"{general.Id}\" -> \"{other.Id}\"", $"avatar_hash: \"{avatar}\" -> none"],
            ChangesOf(log[1])
        );
        Assert.Equal(
            ["name: \"renamed\" -> none", $"channel_id: \"{other.Id}\" -> none", $"application_id: \"{discord.ApplicationId}\" -> none"],
            ChangesOf(log[2])
        );
        Assert.Equal(other.Id, moved.ChannelId);
    }

    [Fact]
    [Parity(Log)]
    public async Task GetAuditLog_WebhookStillThere_IsListedWithoutItsToken()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();
        var kept = await rest.CreateWebhookAsync(general.Id, new("kept"), cancellationToken: Ct);
        var removed = await rest.CreateWebhookAsync(general.Id, new("removed"), cancellationToken: Ct);
        await rest.DeleteWebhookAsync(removed.Id, cancellationToken: Ct);

        var log = await ReadLogAsync(rest, guild.Id);

        var listed = Assert.Single(log[0].Data.Webhooks.Values);
        Assert.Equal((kept.Id, "kept", discord.ApplicationId), (listed.Id, listed.Name, listed.Creator!.Id));
        var body = discord.Recorded.Requests[^1].ResponseBody!.Value;
        var raw = body.GetRawText();
        Assert.False(body.GetProperty("webhooks")[0].TryGetProperty("token", out _));
        Assert.DoesNotContain(kept.Token, raw, StringComparison.Ordinal);
        Assert.DoesNotContain(removed.Token, raw, StringComparison.Ordinal);
    }

    [Fact]
    [Parity(ModifyByToken)]
    [Parity(DeleteByToken)]
    [Parity(Modify)]
    // The bot token goes with a webhook token route too: the route still has no author (AL19, UR-245).
    public async Task WebhookChangedByItsToken_AuthenticatedClient_WritesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();
        var webhook = await rest.CreateWebhookAsync(general.Id, new("hook"), cancellationToken: Ct);

        await rest.ModifyWebhookWithTokenAsync(webhook.Id, webhook.Token, o => o.Name = "by token", Reason("ignored"), Ct);
        await rest.ExecuteWebhookAsync(webhook.Id, webhook.Token, new() { Content = "hello" }, cancellationToken: Ct);
        await rest.ModifyWebhookAsync(webhook.Id, o => o.Name = "by the bot", cancellationToken: Ct);
        await rest.DeleteWebhookWithTokenAsync(webhook.Id, webhook.Token, Reason("ignored"), Ct);

        Assert.All(discord.Recorded.Requests.Where(request => request.Path.Contains(webhook.Token, StringComparison.Ordinal)), request =>
            Assert.True(request.StatusCode is System.Net.HttpStatusCode.OK or System.Net.HttpStatusCode.NoContent)
        );
        var log = await ReadLogAsync(rest, guild.Id);
        Assert.Equal([AuditLogEvent.WebhookCreate, AuditLogEvent.WebhookUpdate], log.Select(entry => entry.ActionType));
        Assert.Equal(discord.ApplicationId, log[1].UserId!.Value);
        Assert.Equal(["name: \"by token\" -> \"by the bot\""], ChangesOf(log[1]));
    }

    [Fact]
    [Parity(Modify)]
    public async Task ModifyWebhook_NothingChanged_WritesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();
        var webhook = await rest.CreateWebhookAsync(general.Id, new("hook"), cancellationToken: Ct);

        await rest.ModifyWebhookAsync(webhook.Id, o => o.Name = "hook", cancellationToken: Ct);

        Assert.Single(await ReadLogAsync(rest, guild.Id));
    }
}
