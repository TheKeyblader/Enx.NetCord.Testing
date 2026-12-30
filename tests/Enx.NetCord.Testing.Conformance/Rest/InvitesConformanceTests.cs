using System.Net;
using Enx.NetCord.Testing.Conformance.Contract;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Rest;

/// <summary>
/// Invite routes (M4-REST-03) driven through the real NetCord <see cref="RestClient"/>, with every response checked against the OpenAPI
/// contract in strict mode: the guild invite object (<c>GuildInviteResponse</c>) with and without metadata, its lists and the error envelope.
/// </summary>
[Trait("Category", "Conformance")]
public sealed class InvitesConformanceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("POST /channels/{channel_id}/invites")]
    public async Task CreateGuildChannelInviteAsync_Settings_CreatesTheInviteAndConformsToGuildInviteResponse()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var invite = await rest.CreateGuildChannelInviteAsync(
            general.Id,
            new InviteProperties
            {
                MaxAge = 3600,
                MaxUses = 5,
                Temporary = true,
            },
            cancellationToken: Ct
        );

        Assert.Equal((3600, 5, true, general.Id), (invite.MaxAge, invite.MaxUses, invite.Temporary, invite.Channel!.Id));
        ContractAssert.Conforms(discord, "POST /channels/{channel_id}/invites");
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/invites")]
    public async Task CreateGuildChannelInviteAsync_StreamTargetOnAVoiceChannel_ConformsToGuildInviteResponse()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var voice = guild.VoiceChannel("lounge");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        var invite = await rest.CreateGuildChannelInviteAsync(
            voice.Id,
            new InviteProperties { TargetType = InviteTargetType.Stream, TargetUserId = alice },
            cancellationToken: Ct
        );

        Assert.Equal(alice, invite.TargetUser!.Id);
        ContractAssert.Conforms(discord, "POST /channels/{channel_id}/invites");
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/invites")]
    [Parity("GET /invites/{code}")]
    public async Task CreateGuildChannelInviteAsync_RoleIds_ShowsThePartialRolesAndConformsToGuildInviteResponse()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var player = guild.Role("player");
        using var rest = discord.CreateRestClient();

        var invite = await rest.CreateGuildChannelInviteAsync(
            general.Id,
            new InviteProperties { RoleIds = [player] },
            cancellationToken: Ct
        );
        var read = await rest.GetInviteAsync(invite.Code, cancellationToken: Ct);

        Assert.Equal((player, "player"), (Assert.Single(invite.Roles!).Id, invite.Roles![0].Name));
        Assert.Equal(player, Assert.Single(read.Roles!).Id);
        ContractAssert.Conforms(discord, "POST /channels/{channel_id}/invites");
        ContractAssert.Conforms(discord, "GET /invites/{code}");
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/invites")]
    [Parity("50024")]
    public async Task CreateGuildChannelInviteAsync_Category_Returns50024WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var category = discord.Seed.Guild("Test").Category("Info");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildChannelInviteAsync(category.Id, cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.BadRequest, 50024), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, "POST /channels/{channel_id}/invites");
    }

    [Fact]
    [Parity("GET /channels/{channel_id}/invites")]
    public async Task GetGuildChannelInvitesAsync_SeveralInvites_ReturnsThemAndConformsToTheListOfGuildInviteResponse()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        await rest.CreateGuildChannelInviteAsync(general.Id, new InviteProperties { MaxUses = 1 }, cancellationToken: Ct);
        await rest.CreateGuildChannelInviteAsync(general.Id, new InviteProperties { MaxAge = 0 }, cancellationToken: Ct);

        var invites = await rest.GetGuildChannelInvitesAsync(general.Id, cancellationToken: Ct);

        Assert.Equal(2, invites.Count);
        ContractAssert.Conforms(discord, "GET /channels/{channel_id}/invites");
    }

    [Fact]
    [Parity("GET /channels/{channel_id}/invites")]
    [Parity("10003")]
    public async Task GetGuildChannelInvitesAsync_UnknownChannel_Returns10003WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildChannelInvitesAsync(424242, cancellationToken: Ct));

        Assert.Equal((HttpStatusCode.NotFound, 10003), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, "GET /channels/{channel_id}/invites");
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/invites")]
    public async Task GetGuildInvitesAsync_InvitesOfTwoChannels_ReturnsThemAndConformsToTheListOfGuildInviteResponse()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var lounge = guild.VoiceChannel("lounge");
        using var rest = discord.CreateRestClient();
        await rest.CreateGuildChannelInviteAsync(general.Id, cancellationToken: Ct);
        await rest.CreateGuildChannelInviteAsync(lounge.Id, cancellationToken: Ct);

        var invites = (await rest.GetGuildInvitesAsync(guild.Id, cancellationToken: Ct)).ToList();

        Assert.Equal(2, invites.Count);
        ContractAssert.Conforms(discord, "GET /guilds/{guild_id}/invites");
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/invites")]
    [Parity("50013")]
    public async Task GetGuildInvitesAsync_WithViewAuditLogOnlyThenNeither_ConformsWithoutMetadataAndWithTheErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var general = guild.TextChannel("general");
        guild.SetRolePermissions(guild.Id, Permissions.ViewChannel | Permissions.CreateInstantInvite | Permissions.ViewAuditLog);
        using var rest = discord.CreateRestClient();
        await rest.CreateGuildChannelInviteAsync(general.Id, cancellationToken: Ct);

        var invite = Assert.Single(await rest.GetGuildInvitesAsync(guild.Id, cancellationToken: Ct));
        guild.SetRolePermissions(guild.Id, Permissions.ViewChannel);
        var exception = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildInvitesAsync(guild.Id, cancellationToken: Ct));

        Assert.Null(invite.Uses);
        Assert.Equal((HttpStatusCode.Forbidden, 50013), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, "GET /guilds/{guild_id}/invites");
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/invites")]
    [Parity("10004")]
    public async Task GetGuildInvitesAsync_UnknownGuild_Returns10004WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildInvitesAsync(424242, cancellationToken: Ct));

        Assert.Equal((HttpStatusCode.NotFound, 10004), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, "GET /guilds/{guild_id}/invites");
    }

    [Fact]
    [Parity("GET /invites/{code}")]
    public async Task GetInviteAsync_WithCounts_ReturnsTheInviteAndConformsToGuildInviteResponse()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGuildChannelInviteAsync(general.Id, cancellationToken: Ct);

        var invite = await rest.GetInviteAsync(created.Code, withCounts: true, withExpiration: true, cancellationToken: Ct);

        Assert.Equal((created.Code, 2), (invite.Code, invite.ApproximateUserCount));
        ContractAssert.Conforms(discord, "GET /invites/{code}");
    }

    [Fact]
    [Parity("GET /invites/{code}")]
    [Parity("10006")]
    public async Task GetInviteAsync_UnknownCode_Returns10006WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.GetInviteAsync("nope", cancellationToken: Ct));

        Assert.Equal((HttpStatusCode.NotFound, 10006), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, "GET /invites/{code}");
    }

    [Fact]
    [Parity("DELETE /invites/{code}")]
    public async Task DeleteInviteAsync_Code_ReturnsTheInviteAndConformsToGuildInviteResponse()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGuildChannelInviteAsync(general.Id, new InviteProperties { MaxUses = 2 }, cancellationToken: Ct);

        var deleted = await rest.DeleteInviteAsync(created.Code, new RestRequestProperties { AuditLogReason = "cleanup" }, Ct);

        Assert.Equal((created.Code, 2), (deleted.Code, deleted.MaxUses));
        ContractAssert.Conforms(discord, "DELETE /invites/{code}");
    }

    [Fact]
    [Parity("DELETE /invites/{code}")]
    [Parity("10006")]
    public async Task DeleteInviteAsync_UnknownCode_Returns10006WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.DeleteInviteAsync("nope", cancellationToken: Ct));

        Assert.Equal((HttpStatusCode.NotFound, 10006), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, "DELETE /invites/{code}");
    }
}
