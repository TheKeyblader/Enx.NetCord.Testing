using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary>The moderator and the reason of <c>SeededGuild.Ban</c> and <c>SeededGuild.RemoveMember</c> (M4-REST-08A, ADR 0023).</summary>
public sealed class SeedAuditLogTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task BanAndRemoveMember_WithAModerator_WriteEntriesSignedByThem()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var moderator = guild.Member("moderator");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        using var rest = discord.CreateRestClient();

        guild.Ban(alice, "spam", moderator);
        guild.RemoveMember(bob, discord.ApplicationId);
        var entries = await rest.GetGuildAuditLogAsync(guild.Id).ToListAsync(Ct);

        Assert.Equal(
            [
                (AuditLogEvent.GuildUserKick, bob, discord.ApplicationId, (string?)null),
                (AuditLogEvent.GuildUserBanAdd, alice, moderator, "spam"),
            ],
            entries.Select(e => (e.ActionType, e.TargetId!.Value, e.UserId!.Value, e.Reason))
        );
        Assert.Equal("moderator", entries[1].User!.Username);
    }

    [Fact]
    public async Task BanAndRemoveMember_WithoutAModerator_WriteNoEntry()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        using var rest = discord.CreateRestClient();

        guild.Ban(alice, "spam");
        guild.RemoveMember(bob);

        Assert.Empty(await rest.GetGuildAuditLogAsync(guild.Id).ToListAsync(Ct));
        Assert.Equal("spam", (await rest.GetGuildBanAsync(guild.Id, alice, cancellationToken: Ct)).Reason);
    }

    [Fact]
    public async Task RemoveMember_ByThemself_WritesNoEntry()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        guild.RemoveMember(alice, alice, "bye");

        Assert.Empty(await rest.GetGuildAuditLogAsync(guild.Id).ToListAsync(Ct));
    }

    [Fact]
    public async Task Ban_ByThemself_WritesTheirEntry()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        guild.Ban(alice, moderatorId: alice);

        var entry = await rest.GetGuildAuditLogAsync(guild.Id).SingleAsync(Ct);
        Assert.Equal((AuditLogEvent.GuildUserBanAdd, alice, alice), (entry.ActionType, entry.TargetId!.Value, entry.UserId!.Value));
    }

    [Fact]
    public async Task Ban_AlreadyBannedUserWithAModerator_WritesNoEntry()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var moderator = guild.Member("moderator");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        guild.Ban(alice);

        guild.Ban(alice, "again", moderator);

        Assert.Empty(await rest.GetGuildAuditLogAsync(guild.Id).ToListAsync(Ct));
        Assert.Equal("again", (await rest.GetGuildBanAsync(guild.Id, alice, cancellationToken: Ct)).Reason);
    }

    [Fact]
    public async Task BanAndRemoveMember_ModeratorWhoIsNotAMember_ThrowAndWriteNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var stranger = discord.Seed.User("stranger");

        var ban = Assert.Throws<InvalidOperationException>(() => guild.Ban(alice, moderatorId: stranger));
        var kick = Assert.Throws<InvalidOperationException>(() => guild.RemoveMember(alice, stranger));

        Assert.Equal($"User {stranger} is not a member of guild {guild.Id} and cannot act as a moderator.", ban.Message);
        Assert.Equal(ban.Message, kick.Message);
        Assert.NotNull(discord.State.FindMember(guild.Id, alice));
        Assert.Null(discord.State.FindBan(guild.Id, alice));
    }

    [Fact]
    public async Task BanAndRemoveMember_InvalidReason_ThrowAndWriteNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var moderator = guild.Member("moderator");
        var alice = guild.Member("alice");
        var tooLong = new string('a', 513);

        Assert.Equal("reason", Assert.Throws<ArgumentException>(() => guild.Ban(alice, tooLong)).ParamName);
        Assert.Equal("reason", Assert.Throws<ArgumentException>(() => guild.RemoveMember(alice, moderator, tooLong)).ParamName);
        Assert.Equal("reason", Assert.Throws<ArgumentException>(() => guild.RemoveMember(alice, reason: "why")).ParamName);

        Assert.NotNull(discord.State.FindMember(guild.Id, alice));
        Assert.Null(discord.State.FindBan(guild.Id, alice));
    }

    [Fact]
    public async Task Ban_BlankReason_IsNoReason()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var moderator = guild.Member("moderator");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        guild.Ban(alice, "  ", moderator);

        Assert.Null((await rest.GetGuildAuditLogAsync(guild.Id).SingleAsync(Ct)).Reason);
        Assert.Null((await rest.GetGuildBanAsync(guild.Id, alice, cancellationToken: Ct)).Reason);
    }
}
