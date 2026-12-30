using System.Collections.Concurrent;
using System.Net;
using Enx.NetCord.Testing.Rest;
using Enx.NetCord.Testing.State;
using Enx.NetCord.Testing.Tests.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Guilds.GuildsTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.AuditLog;

/// <summary>Who signs an audit log entry, its reason and its place in the change flow (M4-REST-08A, ADR 0023, § 1).</summary>
public sealed class AuditLogOriginTests
{
    private const string Route = "GET /guilds/{guild_id}/audit-logs";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData((int)RestCallerKind.Bot, "DELETE", "/guilds/{guild_id}/members/{user_id}", true)]
    [InlineData((int)RestCallerKind.Bot, "PUT", "/guilds/{guild_id}/bans/{user_id}", true)]
    [InlineData((int)RestCallerKind.Bot, "POST", "/guilds/{guild_id}/bulk-ban", true)]
    [InlineData((int)RestCallerKind.Bot, "PATCH", "/webhooks/{webhook_id}", true)]
    [InlineData((int)RestCallerKind.Bot, "GET", "/guilds/{guild_id}/audit-logs", false)]
    [InlineData((int)RestCallerKind.Bot, "PATCH", "/webhooks/{webhook_id}/{webhook_token}", false)]
    [InlineData((int)RestCallerKind.Bot, "POST", "/interactions/{interaction_id}/{interaction_token}/callback", false)]
    [InlineData((int)RestCallerKind.Bot, "DELETE", "/webhooks/{application_id}/{interaction_token}/messages/{message_id}", false)]
    [InlineData((int)RestCallerKind.Anonymous, "POST", "/webhooks/{webhook_id}", false)]
    public void ReceivesAuditOrigin_CallerMethodAndTemplate_IsTrueForTheWritesOfTheBotWithoutAToken(
        int caller,
        string method,
        string template,
        bool expected
    ) => Assert.Equal(expected, RestPipeline.ReceivesAuditOrigin(new((RestCallerKind)caller, 1), method, template));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [Parity(Route)]
    public async Task KickGuildUserAsync_BlankReason_IsNoReason(string reason)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        await rest.KickGuildUserAsync(guild.Id, alice, Reason(reason), Ct);

        Assert.Null((await rest.GetGuildAuditLogAsync(guild.Id).SingleAsync(Ct)).Reason);
    }

    [Fact]
    [Parity(Route)]
    [Parity("PUT /guilds/{guild_id}/bans/{user_id}")]
    public async Task BanGuildUserAsync_ReasonOf512CodePoints_IsKeptWhole()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        var reason = string.Concat(Enumerable.Repeat("😀", 512));

        await rest.BanGuildUserAsync(guild.Id, alice, properties: Reason(reason), cancellationToken: Ct);

        Assert.Equal(reason, (await rest.GetGuildAuditLogAsync(guild.Id).SingleAsync(Ct)).Reason);
        Assert.Equal(reason, (await rest.GetGuildBanAsync(guild.Id, alice, cancellationToken: Ct)).Reason);
    }

    [Fact]
    [Parity("PUT /guilds/{guild_id}/bans/{user_id}")]
    [Parity("DELETE /guilds/{guild_id}/members/{user_id}")]
    [Parity("50035")]
    public async Task WritingCalls_ReasonOver512Characters_Return50035AndWriteNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();
        var reason = new string('a', 513);

        var kick = await Assert.ThrowsAsync<RestException>(() => rest.KickGuildUserAsync(guild.Id, alice, Reason(reason), Ct));
        var ban = await Assert.ThrowsAsync<RestException>(() =>
            rest.BanGuildUserAsync(guild.Id, alice, properties: Reason(reason), cancellationToken: Ct)
        );

        Assert.Equal("BASE_TYPE_MAX_LENGTH", Assert.Single(FieldErrors(kick, "reason")).Code);
        Assert.Equal("BASE_TYPE_MAX_LENGTH", Assert.Single(FieldErrors(ban, "reason")).Code);
        Assert.NotNull(discord.State.FindMember(guild.Id, alice));
        Assert.Null(discord.State.FindBan(guild.Id, alice));
        Assert.Empty(Drain(subscription));
        Assert.Empty(await rest.GetGuildAuditLogAsync(guild.Id).ToListAsync(Ct));
    }

    // Hypothesis (UR-243): the reason ranks after the access of a channel route and the validation of the body, before the access of a route
    // that judges its body first and before an interception.
    [Fact]
    [Parity("50035")]
    public async Task WritingCalls_ReasonOver512Characters_RankAfterTheBodyAndBeforeTheLateAccess()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        var properties = Reason(new string('a', 513));

        var body = await Assert.ThrowsAsync<RestException>(() =>
            rest.BanGuildUserAsync(guild.Id, alice, deleteMessageSeconds: -1, properties, Ct)
        );
        var lateAccess = await Assert.ThrowsAsync<RestException>(() =>
            rest.BanGuildUserAsync(424242, alice, properties: properties, cancellationToken: Ct)
        );
        var earlyAccess = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(424242, new() { Content = "hi" }, properties, Ct)
        );

        Assert.Equal("NUMBER_TYPE_MIN", Assert.Single(FieldErrors(body, "delete_message_seconds")).Code);
        Assert.Equal(["delete_message_seconds"], Assert.IsType<RestErrorGroup>(body.Error!.Error).Errors.Keys);
        Assert.Equal("BASE_TYPE_MAX_LENGTH", Assert.Single(FieldErrors(lateAccess, "reason")).Code);
        AssertError(earlyAccess, HttpStatusCode.NotFound, 10003);
    }

    [Fact]
    [Parity(Route)]
    public async Task ReadAndTokenRoutes_ReasonOver512Characters_IgnoreIt()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();
        var webhook = await rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        var properties = Reason(new string('a', 513));

        await rest.GetGuildAuditLogAsync(guild.Id, properties: properties).ToListAsync(Ct);
        await rest.ExecuteWebhookAsync(webhook.Id, webhook.Token, new() { Content = "hi" }, properties: properties, cancellationToken: Ct);

        Assert.All(discord.Recorded.Requests, request => Assert.True((int)request.StatusCode!.Value < 300));
    }

    [Fact]
    [Parity(Route)]
    public async Task KickGuildUserAsync_ConcurrentRequests_EachEntryKeepsTheReasonOfItsRequest()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        ulong[] members = [.. Enumerable.Range(0, 20).Select(i => guild.Member($"member{i}"))];
        using var rest = discord.CreateRestClient();

        await Task.WhenAll(members.Select(id => Task.Run(() => rest.KickGuildUserAsync(guild.Id, id, Reason(Raw(id)), Ct), Ct)));
        var entries = await rest.GetGuildAuditLogAsync(guild.Id).ToListAsync(Ct);

        Assert.Equal(members.Order(), entries.Select(e => e.TargetId!.Value).Order());
        Assert.All(entries, e => Assert.Equal(Raw(e.TargetId!.Value), e.Reason));
    }

    [Fact]
    [Parity(Route)]
    public async Task SeedGesture_WhileAHandlerOfTheBotWrites_EachEntryKeepsItsAuthor()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var moderator = guild.Member("moderator");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        using var rest = discord.CreateRestClient();
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildUsers });
        var handled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.GuildUserRemove += async user =>
        {
            if (user.User.Id == alice)
            {
                await rest.BanGuildUserAsync(guild.Id, bob, properties: Reason("by the bot"), cancellationToken: Ct);
                handled.SetResult();
            }
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        guild.RemoveMember(alice, moderator, "by the moderator");
        await handled.Task.WaitAsync(Ct);
        var entries = await rest.GetGuildAuditLogAsync(guild.Id).ToListAsync(Ct);

        Assert.Equal(
            [(bob, discord.ApplicationId, "by the bot"), (alice, moderator, "by the moderator")],
            entries.Select(e => (e.TargetId!.Value, e.UserId!.Value, e.Reason!))
        );
    }

    [Fact]
    [Parity(Route)]
    public async Task StateOperation_WithoutAnOrigin_WritesNoEntry()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        discord.State.RemoveGuildMember(StateCaller.Fixture, guild.Id, alice).ValueOrThrow();

        Assert.Empty(await rest.GetGuildAuditLogAsync(guild.Id).ToListAsync(Ct));
    }

    [Fact]
    public async Task ActAs_Disposed_RestoresThePreviousOrigin()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var carol = guild.Member("carol");
        using var rest = discord.CreateRestClient();

        using (discord.State.ActAs(new(carol, "outer")))
        {
            using (discord.State.ActAs(null))
            {
                discord.State.RemoveGuildMember(StateCaller.Fixture, guild.Id, alice).ValueOrThrow();
            }

            discord.State.RemoveGuildMember(StateCaller.Fixture, guild.Id, bob).ValueOrThrow();
        }

        var entry = await rest.GetGuildAuditLogAsync(guild.Id).SingleAsync(Ct);
        Assert.Equal((bob, carol, "outer"), (entry.TargetId!.Value, entry.UserId!.Value, entry.Reason));
    }

    [Fact]
    public async Task WritingOperations_IdGeneratorFailsOnTheEntry_WriteNothing()
    {
        var ids = new DefaultSnowflakeGenerator();
        var allowed = int.MaxValue;
        var generator = new ScriptedGenerator(at => allowed-- > 0 ? ids.Next(at) : throw new InvalidOperationException("No more IDs."));
        await using var discord = FakeDiscord.Create(new() { SnowflakeGenerator = generator });
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        using var rest = discord.CreateRestClient();
        var carol = guild.Member("carol");
        guild.Ban(carol);
        using var subscription = discord.State.SubscribeGateway();

        allowed = 0;
        Assert.Throws<InvalidOperationException>(() => guild.Ban(alice, "x", moderatorId: bob));
        Assert.Throws<InvalidOperationException>(() => guild.RemoveMember(alice, bob));
        var unban = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            rest.UnbanGuildUserAsync(guild.Id, carol, cancellationToken: Ct)
        );
        allowed = 1; // the first entry of the bulk ban is prepared, the second fails: nobody is banned
        var bulkBan = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            rest.BanGuildUsersAsync(guild.Id, [alice, bob], cancellationToken: Ct)
        );

        Assert.Equal(("No more IDs.", "No more IDs."), (unban.Message, bulkBan.Message));
        Assert.NotNull(discord.State.FindBan(guild.Id, carol));
        Assert.NotNull(discord.State.FindMember(guild.Id, alice));
        Assert.NotNull(discord.State.FindMember(guild.Id, bob));
        Assert.Null(discord.State.FindBan(guild.Id, alice));
        Assert.Null(discord.State.FindBan(guild.Id, bob));
        Assert.Empty(Drain(subscription));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Entry_Recorded_IsAFactOnlyWhenTheBotHasViewAuditLog(bool granted)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        guild.SetRolePermissions(guild.Id, granted ? Permissions.ViewAuditLog : 0);
        var moderator = guild.Member("moderator");
        var alice = guild.Member("alice");
        using var subscription = discord.State.SubscribeGateway();

        guild.RemoveMember(alice, moderator, "bye");

        var facts = Drain(subscription);
        Assert.IsType<MemberRemoved>(facts[0]);
        Assert.Equal(granted ? 2 : 1, facts.Count);
        if (granted)
        {
            var created = Assert.IsType<AuditLogEntryCreated>(facts[1]);
            Assert.Equal((guild.Id, alice, "bye"), (created.Entry.GuildId, created.Entry.TargetId!.Value, created.Entry.Reason));
        }
    }

    [Fact]
    public async Task KickGuildUserAsync_WithoutTheAccess_WritesNoEntry()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        guild.SetRolePermissions(guild.Id, Permissions.ViewAuditLog);
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.KickGuildUserAsync(guild.Id, alice, cancellationToken: Ct));

        Assert.Equal(HttpStatusCode.Forbidden, exception.StatusCode);
        Assert.Empty(await rest.GetGuildAuditLogAsync(guild.Id).ToListAsync(Ct));
    }

    private static RestRequestProperties Reason(string reason) => new() { AuditLogReason = reason };
}
