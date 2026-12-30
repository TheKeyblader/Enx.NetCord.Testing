using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.AuditLog.AuditLogTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.AuditLog;

/// <summary>The entries of the invites (M4-REST-08E): actions 40 and 42, and what writes none.</summary>
public sealed class InviteAuditLogTests
{
    private const string Create = "POST /channels/{channel_id}/invites";
    private const string Delete = "DELETE /invites/{code}";
    private const string Log = "GET /guilds/{guild_id}/audit-logs";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity(Create)]
    [Parity(Delete)]
    [Parity(Log)]
    public async Task CreateThenDeleteInvite_Bot_WritesEntriesWithoutTargetCarryingTheInvite()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();

        var invite = await rest.CreateGuildChannelInviteAsync(
            general.Id,
            new InviteProperties { MaxAge = 3600, MaxUses = 5 },
            Reason("for the raid"),
            Ct
        );
        await rest.DeleteInviteAsync(invite.Code, Reason("over"), Ct);

        var log = await ReadLogAsync(rest, guild.Id);
        Assert.Equal([AuditLogEvent.InviteCreate, AuditLogEvent.InviteDelete], log.Select(entry => entry.ActionType));
        Assert.All(log, entry => Assert.Null(entry.TargetId));
        Assert.All(log, entry => Assert.Null(entry.Options));
        Assert.All(log, entry => Assert.Equal(discord.ApplicationId, entry.UserId!.Value));
        Assert.Equal(["for the raid", "over"], log.Select(entry => entry.Reason));
        string[] values =
        [
            $"code: \"{invite.Code}\"",
            $"channel_id: \"{general.Id}\"",
            $"inviter_id: \"{discord.ApplicationId}\"",
            "max_uses: 5",
            "uses: 0",
            "max_age: 3600",
            "temporary: false",
        ];
        Assert.Equal(values.Select(value => value.Replace(": ", ": none -> ", StringComparison.Ordinal)), ChangesOf(log[0]));
        Assert.Equal(values.Select(value => $"{value} -> none"), ChangesOf(log[1]));
    }

    [Fact]
    [Parity(Create)]
    public async Task CreateInvite_SimilarInviteReused_WritesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();
        var first = await rest.CreateGuildChannelInviteAsync(general.Id, cancellationToken: Ct);

        var second = await rest.CreateGuildChannelInviteAsync(general.Id, cancellationToken: Ct);

        Assert.Equal(first.Code, second.Code);
        Assert.Single(await ReadLogAsync(rest, guild.Id));
    }

    [Theory]
    [Parity(Create)]
    [InlineData(InviteTargetType.Stream, "target_user")]
    [InlineData(InviteTargetType.EmbeddedApplication, "target_application")]
    public async Task CreateThenDeleteInvite_WithTargetAndRoles_CarriesThemAsIds(InviteTargetType type, string key)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        var alice = guild.Member("alice");
        var role = guild.Role("Guests");
        using var rest = discord.CreateRestClient();
        var target = type == InviteTargetType.Stream ? alice : discord.ApplicationId;

        var invite = await rest.CreateGuildChannelInviteAsync(
            lounge.Id,
            new InviteProperties
            {
                TargetType = type,
                TargetUserId = type == InviteTargetType.Stream ? target : null,
                TargetApplicationId = type == InviteTargetType.EmbeddedApplication ? target : null,
                RoleIds = [role],
            },
            cancellationToken: Ct
        );
        await rest.DeleteInviteAsync(invite.Code, cancellationToken: Ct);

        var log = await ReadLogAsync(rest, guild.Id);
        string[] values = [$"target_type: {(int)type}", $"{key}: \"{target}\"", $"roles: [\"{role}\"]"];
        Assert.Equal(values.Select(value => value.Replace(": ", ": none -> ", StringComparison.Ordinal)), ChangesOf(log[0]).TakeLast(3));
        Assert.Equal(values.Select(value => $"{value} -> none"), ChangesOf(log[1]).TakeLast(3));
    }

    [Fact]
    [Parity(Create)]
    [Parity(Delete)]
    // The write of the bot that drops the expired invite signs what it does, not what the clock did.
    public async Task Invite_ExpiredWhenTheBotWrites_WritesNoDeletionEntry()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
        await using var discord = FakeDiscord.Create(new() { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();
        var expired = await rest.CreateGuildChannelInviteAsync(general.Id, new InviteProperties { MaxAge = 60 }, cancellationToken: Ct);
        clock.Advance(TimeSpan.FromMinutes(2));
        using var subscription = discord.State.SubscribeGateway();

        var next = await rest.CreateGuildChannelInviteAsync(general.Id, new InviteProperties { MaxAge = 60 }, cancellationToken: Ct);

        Assert.NotEqual(expired.Code, next.Code);
        Assert.Null(discord.State.FindInvite(expired.Code));
        var log = await ReadLogAsync(rest, guild.Id);
        Assert.Equal([AuditLogEvent.InviteCreate, AuditLogEvent.InviteCreate], log.Select(entry => entry.ActionType));
    }

    // Only a join uses an invite up, and only the seed joins through one: no write of the bot can.
    [Fact]
    [Parity(Delete)]
    public async Task Invite_UsedUpByAJoin_WritesNoDeletionEntry()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();
        var single = await rest.CreateGuildChannelInviteAsync(general.Id, new InviteProperties { MaxUses = 1 }, cancellationToken: Ct);

        guild.Member("bob", options: new() { InviteCode = single.Code });

        Assert.Empty(await rest.GetGuildChannelInvitesAsync(general.Id, cancellationToken: Ct));
        var log = await ReadLogAsync(rest, guild.Id);
        Assert.Equal([AuditLogEvent.InviteCreate], log.Select(entry => entry.ActionType));
    }

    [Fact]
    [Parity(Create)]
    public async Task SeedInvite_InviterWhoIsNoMember_SignsTheEntry()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var eve = discord.Seed.User("eve");
        using var rest = discord.CreateRestClient();

        var code = general.Invite(eve);

        var entry = Assert.Single(await ReadLogAsync(rest, guild.Id));
        Assert.Equal((AuditLogEvent.InviteCreate, eve), (entry.ActionType, entry.UserId!.Value));
        Assert.Equal("eve", entry.User!.Username);
        Assert.Null(entry.Reason);
        Assert.Contains($"code: none -> \"{code}\"", ChangesOf(entry));
        Assert.Contains($"inviter_id: none -> \"{eve}\"", ChangesOf(entry));
    }

    [Fact]
    [Parity(Delete)]
    public async Task SeedDeleteInvite_WithAndWithoutModerator_WritesAnEntryOnlyForTheModerator()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var moderator = guild.Member("moderator");
        var signed = general.Invite(moderator);
        var unsigned = general.Invite(moderator);
        using var rest = discord.CreateRestClient();

        guild.DeleteInvite(unsigned);
        guild.DeleteInvite(signed, moderator, "stale");

        var log = await ReadLogAsync(rest, guild.Id);
        Assert.Equal(
            [AuditLogEvent.InviteCreate, AuditLogEvent.InviteCreate, AuditLogEvent.InviteDelete],
            log.Select(entry => entry.ActionType)
        );
        Assert.Equal((moderator, "stale"), (log[^1].UserId!.Value, log[^1].Reason!));
        Assert.Contains($"code: \"{signed}\" -> none", ChangesOf(log[^1]));
    }

    [Fact]
    [Parity(Delete)]
    public async Task SeedDeleteInvite_InvalidModeratorOrReason_ThrowsAndDeletesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var moderator = guild.Member("moderator");
        var stranger = discord.Seed.User("stranger");
        var code = general.Invite(moderator);
        using var rest = discord.CreateRestClient();

        var tooLong = Assert.Throws<ArgumentException>(() => guild.DeleteInvite(code, moderator, new string('a', 513)));
        var unsigned = Assert.Throws<ArgumentException>(() => guild.DeleteInvite(code, reason: "stale"));
        var outsider = Assert.Throws<InvalidOperationException>(() => guild.DeleteInvite(code, stranger));

        Assert.StartsWith("The audit log reason is 513 characters long: the maximum is 512.", tooLong.Message);
        Assert.StartsWith("An audit log reason needs a moderator: pass moderatorId.", unsigned.Message);
        Assert.Equal($"User {stranger} is not a member of guild {guild.Id} and cannot act as a moderator.", outsider.Message);
        Assert.Equal(code, Assert.Single(await rest.GetGuildChannelInvitesAsync(general.Id, cancellationToken: Ct)).Code);
        Assert.Single(await ReadLogAsync(rest, guild.Id));
    }
}
