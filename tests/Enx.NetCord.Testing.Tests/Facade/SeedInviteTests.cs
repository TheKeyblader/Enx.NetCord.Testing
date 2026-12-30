using System.Net;
using Enx.NetCord.Testing.State;
using Enx.NetCord.Testing.Tests.State;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Guilds.GuildsTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Invites.InvitesTestSupport;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary><c>channel.Invite</c> and <c>guild.DeleteInvite</c> (amendment 04H of ADR 0004), read back through the real NetCord <see cref="RestClient"/>.</summary>
public sealed class SeedInviteTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("GET /invites/{code}")]
    [Parity("GET /channels/{channel_id}/invites")]
    [Parity("GET /guilds/{guild_id}/invites")]
    [Parity("DELETE /invites/{code}")]
    public async Task Invite_WithoutOptions_IsReadListedAndDeletedByTheBot()
    {
        await using var discord = CreateWithClock(out _);
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var code = general.Invite(alice);
        using var rest = discord.CreateRestClient();

        var read = await rest.GetInviteAsync(code, cancellationToken: Ct);
        var ofChannel = Assert.Single(await rest.GetGuildChannelInvitesAsync(general.Id, cancellationToken: Ct));
        var ofGuild = Assert.Single(await rest.GetGuildInvitesAsync(guild.Id, cancellationToken: Ct));

        Assert.Equal((code, alice, general.Id), (read.Code, read.Inviter!.Id, read.Channel!.Id));
        Assert.Equal(VirtualTimeProvider.DefaultNow.AddDays(1), read.ExpiresAt);
        foreach (var invite in new[] { ofChannel, ofGuild })
        {
            Assert.Equal(
                (code, alice, 0, 86400, 0, false),
                (invite.Code, invite.Inviter!.Id, invite.Uses!.Value, invite.MaxAge!.Value, invite.MaxUses!.Value, invite.Temporary!.Value)
            );
            Assert.Equal(VirtualTimeProvider.DefaultNow, invite.CreatedAt);
        }

        var deleted = await rest.DeleteInviteAsync(code, cancellationToken: Ct);
        Assert.Equal(code, deleted.Code);
        var error = await Assert.ThrowsAsync<RestException>(() => rest.GetInviteAsync(code, cancellationToken: Ct));
        AssertError(error, HttpStatusCode.NotFound, 10006);
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/invites")]
    public async Task Invite_WithEveryOption_IsReadBackWithItsSettings()
    {
        await using var discord = CreateWithClock(out _);
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var createdAt = VirtualTimeProvider.DefaultNow.AddMinutes(-10).ToOffset(TimeSpan.FromHours(2));
        var code = general.Invite(
            guild.Member("alice"),
            new()
            {
                MaxAge = TimeSpan.FromHours(1),
                MaxUses = 5,
                Uses = 3,
                Temporary = true,
                CreatedAt = createdAt,
            }
        );
        using var rest = discord.CreateRestClient();

        var invite = Assert.Single(await rest.GetGuildInvitesAsync(guild.Id, cancellationToken: Ct));
        var read = await rest.GetInviteAsync(code, cancellationToken: Ct);

        Assert.Equal((3, 3600, 5, true), (invite.Uses!.Value, invite.MaxAge!.Value, invite.MaxUses!.Value, invite.Temporary!.Value));
        Assert.Equal((createdAt, TimeSpan.Zero), (invite.CreatedAt!.Value, invite.CreatedAt.Value.Offset));
        Assert.Equal(createdAt.AddHours(1), read.ExpiresAt);
    }

    [Theory]
    [InlineData(ChannelType.TextGuildChannel)]
    [InlineData(ChannelType.AnnouncementGuildChannel)]
    [InlineData(ChannelType.VoiceGuildChannel)]
    [InlineData(ChannelType.StageGuildChannel)]
    [InlineData(ChannelType.ForumGuildChannel)]
    [InlineData(ChannelType.MediaForumGuildChannel)]
    [Parity("GET /channels/{channel_id}/invites")]
    public async Task Invite_OnEveryInvitableChannelType_IsListedByItsChannel(ChannelType type)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var (channelId, code) = Create(guild, type, alice);
        using var rest = discord.CreateRestClient();

        var invite = Assert.Single(await rest.GetGuildChannelInvitesAsync(channelId, cancellationToken: Ct));

        Assert.Equal((code, channelId), (invite.Code, invite.Channel!.Id));
    }

    [Theory]
    [InlineData(-1.0, "An invite lasts a whole number of seconds, from 0 (it never expires) to 5184000.")]
    [InlineData(1.5, "An invite lasts a whole number of seconds, from 0 (it never expires) to 5184000.")]
    [InlineData(5184001.0, "An invite lasts a whole number of seconds, from 0 (it never expires) to 5184000.")]
    public async Task Invite_MaxAgeOutOfBounds_ThrowsArgumentOutOfRange(double seconds, string message)
    {
        await AssertRefusedOptionsAsync(new() { MaxAge = TimeSpan.FromSeconds(seconds) }, message);
    }

    [Theory]
    [InlineData(-1, 0, "An invite is limited to 100 uses at most; 0 means unlimited.")]
    [InlineData(101, 0, "An invite is limited to 100 uses at most; 0 means unlimited.")]
    [InlineData(0, -1, "An invite cannot have been used a negative number of times.")]
    public async Task Invite_UsesOutOfBounds_ThrowsArgumentOutOfRange(int maxUses, int uses, string message)
    {
        await AssertRefusedOptionsAsync(new() { MaxUses = maxUses, Uses = uses }, message);
    }

    [Fact]
    public async Task Invite_AtTheBounds_IsAccepted()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");

        general.Invite(
            alice,
            new()
            {
                MaxAge = TimeSpan.FromSeconds(5184000),
                MaxUses = 100,
                Uses = 99,
            }
        );
        general.Invite(alice, new() { MaxAge = TimeSpan.Zero, Uses = 1000 });
        using var rest = discord.CreateRestClient();

        var invites = await rest.GetGuildChannelInvitesAsync(general.Id, cancellationToken: Ct);

        Assert.Equal([99, 1000], invites.Select(invite => invite.Uses!.Value));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(5, 6)]
    public async Task Invite_BornUsedUp_ThrowsArgumentException(int maxUses, int uses)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");

        var exception = Assert.Throws<ArgumentException>(() =>
            general.Invite(discord.ApplicationId, new() { MaxUses = maxUses, Uses = uses })
        );

        Assert.Equal("options", exception.ParamName);
        Assert.StartsWith(
            $"An invite used {uses} times out of {maxUses} no longer exists: seed fewer uses, then let a member join through it.",
            exception.Message
        );
    }

    [Fact]
    public async Task Invite_BornExpired_ThrowsAndWritesNothing()
    {
        var ids = new ScriptedGenerator(new DefaultSnowflakeGenerator().Next);
        var clock = new FakeTimeProvider(VirtualTimeProvider.DefaultNow);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock, SnowflakeGenerator = ids });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var calls = ids.Calls;
        var createdAt = VirtualTimeProvider.DefaultNow.AddHours(-1);

        var exception = Assert.Throws<InvalidOperationException>(() =>
            general.Invite(discord.ApplicationId, new() { MaxAge = TimeSpan.FromHours(1), CreatedAt = createdAt })
        );

        Assert.Equal(
            string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"An invite created at {createdAt:O} that lasts 3600 seconds is already expired at the clock of this fake."
            ),
            exception.Message
        );
        Assert.Equal(calls, ids.Calls);
        using var rest = discord.CreateRestClient();
        Assert.Empty(await rest.GetGuildInvitesAsync(guild.Id, cancellationToken: Ct));

        // One second of life left.
        general.Invite(discord.ApplicationId, new() { MaxAge = TimeSpan.FromHours(1), CreatedAt = createdAt.AddSeconds(1) });
        Assert.Single(await rest.GetGuildInvitesAsync(guild.Id, cancellationToken: Ct));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Empty(await rest.GetGuildInvitesAsync(guild.Id, cancellationToken: Ct));
    }

    [Fact]
    public async Task Invite_ByAUserWhoIsNotAMember_IsAcceptedButAnUnknownUserIsRefused()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        var stranger = discord.Seed.User("stranger");

        var code = general.Invite(stranger);
        var exception = Assert.Throws<InvalidOperationException>(() => general.Invite(424242));

        Assert.Equal("User 424242 does not exist in this fake.", exception.Message);
        using var rest = discord.CreateRestClient();
        Assert.Equal(stranger, (await rest.GetInviteAsync(code, cancellationToken: Ct)).Inviter!.Id);
    }

    [Fact]
    public async Task Invite_DeletedChannel_ThrowsInvalidOperation()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        await rest.DeleteChannelAsync(general.Id, cancellationToken: Ct);

        var exception = Assert.Throws<InvalidOperationException>(() => general.Invite(discord.ApplicationId));

        Assert.Equal($"Channel {general.Id} does not exist in this fake.", exception.Message);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/invites")]
    // The criteria of a "similar" invite are a hypothesis (UR-088).
    public async Task Invite_OfTheBot_IsAlwaysNewForTheSeedButReusedByItsPost()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");

        var first = general.Invite(discord.ApplicationId);
        var second = general.Invite(discord.ApplicationId);
        using var rest = discord.CreateRestClient();
        var posted = await rest.CreateGuildChannelInviteAsync(general.Id, cancellationToken: Ct);

        Assert.NotEqual(first, second);
        Assert.Equal(first, posted.Code);
    }

    [Fact]
    public async Task Invite_AllocatesItsCodeAndEntryIdsAndRecordsNoRequest()
    {
        var ids = new ScriptedGenerator(new DefaultSnowflakeGenerator().Next);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { SnowflakeGenerator = ids });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var calls = ids.Calls;

        var code = general.Invite(discord.ApplicationId);
        guild.DeleteInvite(code);

        // One ID for the code, one for the audit log entry of the inviter; a deletion without a moderator takes none.
        Assert.Equal(calls + 2, ids.Calls);
        Assert.Matches("^[A-Za-z0-9]{8}$", code);
        Assert.Empty(discord.Recorded.Requests);
    }

    [Fact]
    [Parity("GET /invites/{code}")]
    public async Task Invite_GuildWithoutTheBot_IsCreatedAndReadByItsCodeOnly()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        var secret = elsewhere.TextChannel("secret");

        var code = secret.Invite(elsewhere.OwnerId);

        using var rest = discord.CreateRestClient();
        Assert.Equal(code, (await rest.GetInviteAsync(code, cancellationToken: Ct)).Code);
        var listed = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildInvitesAsync(elsewhere.Id, cancellationToken: Ct));
        AssertError(listed, HttpStatusCode.Forbidden, 50001);
        elsewhere.DeleteInvite(code);
        var error = await Assert.ThrowsAsync<RestException>(() => rest.GetInviteAsync(code, cancellationToken: Ct));
        AssertError(error, HttpStatusCode.NotFound, 10006);
    }

    [Fact]
    public async Task DeleteInvite_NotALiveInviteOfTheGuild_ThrowsInvalidOperation()
    {
        await using var discord = CreateWithClock(out var clock);
        var guild = discord.Seed.Guild("Test");
        var other = discord.Seed.Guild("Other");
        var general = guild.TextChannel("general");
        var deleted = general.Invite(discord.ApplicationId);
        var expired = general.Invite(discord.ApplicationId, new() { MaxAge = TimeSpan.FromSeconds(60) });
        var elsewhere = other.TextChannel("general").Invite(discord.ApplicationId);
        guild.DeleteInvite(deleted);
        clock.Advance(TimeSpan.FromSeconds(60));

        foreach (var code in new[] { "nosuchcode", "", deleted, expired, elsewhere })
        {
            var exception = Assert.Throws<InvalidOperationException>(() => guild.DeleteInvite(code));
            Assert.Equal(
                $"Invite '{code}' is not a live invite of guild {guild.Id}: it does not exist, belongs to another guild, has expired or was used up.",
                exception.Message
            );
        }

        using var rest = discord.CreateRestClient();
        Assert.Equal(elsewhere, (await rest.GetInviteAsync(elsewhere, cancellationToken: Ct)).Code);
    }

    [Fact]
    public async Task DeleteInvite_NullCodeOrDisposedFake_Throws()
    {
        var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");

        Assert.Throws<ArgumentNullException>(() => guild.DeleteInvite(null!));
        await discord.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => guild.DeleteInvite("code"));
        Assert.Throws<ObjectDisposedException>(() => general.Invite(discord.ApplicationId));
    }

    private static async Task AssertRefusedOptionsAsync(SeededInviteOptions options, string message)
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");

        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => general.Invite(discord.ApplicationId, options));

        Assert.Equal("options", exception.ParamName);
        Assert.StartsWith(message, exception.Message);
    }

    private static (ulong ChannelId, string Code) Create(SeededGuild guild, ChannelType type, ulong inviterId)
    {
        switch (type)
        {
            case ChannelType.TextGuildChannel:
            case ChannelType.AnnouncementGuildChannel:
                var text = type == ChannelType.TextGuildChannel ? guild.TextChannel("c") : guild.AnnouncementChannel("c");
                return (text.Id, text.Invite(inviterId));
            case ChannelType.VoiceGuildChannel:
            case ChannelType.StageGuildChannel:
                var voice = type == ChannelType.VoiceGuildChannel ? guild.VoiceChannel("c") : guild.StageChannel("c");
                return (voice.Id, voice.Invite(inviterId));
            default:
                var forum = type == ChannelType.ForumGuildChannel ? guild.ForumChannel("c") : guild.MediaChannel("c");
                return (forum.Id, forum.Invite(inviterId));
        }
    }
}
