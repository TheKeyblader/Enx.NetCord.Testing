using System.Net;
using Enx.NetCord.Testing.State;
using Enx.NetCord.Testing.Tests.State;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Guilds.GuildsTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary><c>SetMemberRoles</c>, <c>SetMemberNickname</c> and <c>SetMemberTimeout</c> (M1-06D, amendment 04K of ADR 0004).</summary>
public sealed class SeedMemberGesturesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ulong AdministratorRole(FakeDiscord discord, ulong guildId) =>
        discord.State.CreateRole(StateCaller.Fixture, new CreateRoleInput(guildId, "Admins", Permissions: 1UL << 3)).Value.Id;

    [Theory]
    [InlineData("member")]
    [InlineData("bot")]
    [InlineData("owner")]
    public async Task SetMemberRolesAndNickname_AnyMember_ChangesItWithoutARestRequestNorAnId(string target)
    {
        var inner = new DefaultSnowflakeGenerator();
        var ids = new ScriptedGenerator(inner.Next);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { SnowflakeGenerator = ids });
        var guild = discord.Seed.Guild("Test");
        var mods = guild.Role("mods");
        var userId = target switch
        {
            "bot" => discord.ApplicationId,
            "owner" => guild.OwnerId,
            _ => guild.Member("alice"),
        };
        var calls = ids.Calls;

        guild.SetMemberRoles(userId, [mods, mods]);
        guild.SetMemberNickname(userId, "Renamed");

        Assert.Empty(discord.Recorded.Requests);
        Assert.Equal(calls, ids.Calls);
        using var rest = discord.CreateRestClient();
        var read = await rest.GetGuildUserAsync(guild.Id, userId, cancellationToken: Ct);
        Assert.Equal([mods], read.RoleIds);
        Assert.Equal("Renamed", read.Nickname);
    }

    [Fact]
    public async Task SetMemberRolesAndNickname_SameValues_PublishNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var first = guild.Role("first");
        var second = guild.Role("second");
        var alice = guild.Member("alice", options: new() { RoleIds = [first, second], Nickname = "Al" });
        var bob = guild.Member("bob");
        using var subscription = discord.State.SubscribeGateway();

        guild.SetMemberRoles(alice, [second, first]);
        guild.SetMemberNickname(alice, "Al");
        guild.SetMemberNickname(bob, null);
        guild.SetMemberNickname(bob, string.Empty);
        guild.SetMemberTimeout(bob, null);
        guild.SetMemberRoles(bob, []);

        Assert.Empty(Drain(subscription));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task SetMemberRolesAndNickname_EmptyValues_RemoveThem(string? nickname)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice", options: new() { RoleIds = [guild.Role("mods")], Nickname = "Al" });
        using var subscription = discord.State.SubscribeGateway();

        guild.SetMemberRoles(alice, []);
        guild.SetMemberNickname(alice, nickname);

        Assert.Equal(2, Drain(subscription).OfType<MemberUpdated>().Count());
        var member = discord.State.FindMember(guild.Id, alice)!;
        Assert.Empty(member.RoleIds);
        Assert.Null(member.Nick);
    }

    [Fact]
    public async Task SetMemberTimeout_CountsFromTheClockAndCanBeLifted()
    {
        var clock = new FakeTimeProvider(VirtualTimeProvider.DefaultNow);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        guild.SetMemberTimeout(alice, TimeSpan.FromHours(1));
        guild.SetMemberTimeout(alice, TimeSpan.FromHours(1));
        Assert.Single(Drain(subscription));
        clock.Advance(TimeSpan.FromHours(2));
        var passed = await rest.GetGuildUserAsync(guild.Id, alice, cancellationToken: Ct);
        Assert.Equal(VirtualTimeProvider.DefaultNow.AddHours(1), passed.TimeOutUntil);

        guild.SetMemberTimeout(alice, TimeSpan.FromHours(1));
        Assert.Single(Drain(subscription));
        Assert.Equal(
            VirtualTimeProvider.DefaultNow.AddHours(3),
            (await rest.GetGuildUserAsync(guild.Id, alice, cancellationToken: Ct)).TimeOutUntil
        );

        guild.SetMemberTimeout(alice, null);
        Assert.Single(Drain(subscription));
        Assert.Null((await rest.GetGuildUserAsync(guild.Id, alice, cancellationToken: Ct)).TimeOutUntil);
    }

    [Fact]
    public async Task SetMemberTimeout_TheBot_IsAcceptedByTheSeedWhileTheBotStillGets50013()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        guild.SetMemberTimeout(discord.ApplicationId, TimeSpan.FromMinutes(5));

        var read = await rest.GetGuildUserAsync(guild.Id, discord.ApplicationId, cancellationToken: Ct);
        Assert.Equal(VirtualTimeProvider.DefaultNow.AddMinutes(5), read.TimeOutUntil);
        var refused = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildUserAsync(
                guild.Id,
                discord.ApplicationId,
                options => options.TimeOutUntil = VirtualTimeProvider.DefaultNow.AddMinutes(10),
                cancellationToken: Ct
            )
        );
        AssertError(refused, HttpStatusCode.Forbidden, 50013);
    }

    [Theory]
    [InlineData("owner")]
    [InlineData("administrator role")]
    [InlineData("administrator everyone")]
    public async Task SetMemberTimeout_OwnerOrAdministrator_ThrowsWithItsMessageAndChangesNothing(string target)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        if (target == "administrator role")
        {
            guild.SetMemberRoles(alice, [AdministratorRole(discord, guild.Id)]);
        }
        else if (target == "administrator everyone")
        {
            await rest.ModifyGuildRoleAsync(
                guild.Id,
                guild.Id,
                options => options.Permissions = Permissions.Administrator,
                cancellationToken: Ct
            );
        }

        var userId = target == "owner" ? guild.OwnerId : alice;
        using var subscription = discord.State.SubscribeGateway();

        var refused = Assert.Throws<InvalidOperationException>(() => guild.SetMemberTimeout(userId, TimeSpan.FromHours(1)));
        guild.SetMemberTimeout(userId, null);

        Assert.Equal(
            target == "owner"
                ? $"User {userId} owns guild {guild.Id} and cannot be timed out."
                : $"User {userId} has the ADMINISTRATOR permission in guild {guild.Id} and cannot be timed out.",
            refused.Message
        );
        Assert.Empty(Drain(subscription));
        Assert.Null(discord.State.FindMember(guild.Id, userId)!.CommunicationDisabledUntil);
    }

    [Fact]
    public async Task Gestures_UnknownMemberUserRoleOrGuild_ThrowAndPublishNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var other = discord.Seed.Guild("Other");
        var foreign = other.Role("foreign");
        var alice = guild.Member("alice");
        var outsider = discord.Seed.User("outsider");
        var stale = new SeededGuild(discord, 424242, ownerId: 1);
        using var subscription = discord.State.SubscribeGateway();

        Assert.Throws<InvalidOperationException>(() => guild.SetMemberRoles(alice, [foreign]));
        Assert.Throws<InvalidOperationException>(() => guild.SetMemberRoles(outsider, []));
        Assert.Throws<InvalidOperationException>(() => guild.SetMemberNickname(outsider, "x"));
        Assert.Throws<InvalidOperationException>(() => guild.SetMemberTimeout(outsider, TimeSpan.FromHours(1)));
        Assert.Throws<InvalidOperationException>(() => guild.SetMemberNickname(424242, "x"));
        Assert.Throws<InvalidOperationException>(() => stale.SetMemberRoles(alice, []));
        Assert.Throws<InvalidOperationException>(() => stale.SetMemberNickname(alice, "x"));
        Assert.Throws<InvalidOperationException>(() => stale.SetMemberTimeout(alice, null));

        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public async Task Gestures_InvalidArguments_ThrowUnderTheNameOfTheArgument()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var subscription = discord.State.SubscribeGateway();

        Assert.Equal("roleIds", Assert.Throws<ArgumentNullException>(() => guild.SetMemberRoles(alice, null!)).ParamName);
        var everyone = Assert.Throws<ArgumentException>(() => guild.SetMemberRoles(alice, [guild.Id]));
        Assert.Equal("roleIds", everyone.ParamName);
        var nickname = Assert.Throws<ArgumentOutOfRangeException>(() => guild.SetMemberNickname(alice, new string('a', 33)));
        Assert.Equal("nickname", nickname.ParamName);
        Assert.Contains("A nickname is at most 32 characters long.", nickname.Message, StringComparison.Ordinal);
        TimeSpan[] durations = [TimeSpan.Zero, TimeSpan.FromMinutes(-1), TimeSpan.FromDays(29)];
        foreach (var duration in durations)
        {
            var refused = Assert.Throws<ArgumentOutOfRangeException>(() => guild.SetMemberTimeout(alice, duration));
            Assert.Equal("duration", refused.ParamName);
            Assert.Contains("A timeout lasts more than zero and at most 28 days.", refused.Message, StringComparison.Ordinal);
        }

        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public async Task Gestures_DisposedFake_ThrowObjectDisposedException()
    {
        var disposed = FakeDiscord.Create();
        var guild = disposed.Seed.Guild("Gone");
        var user = guild.Member("u");
        await disposed.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => guild.SetMemberRoles(user, []));
        Assert.Throws<ObjectDisposedException>(() => guild.SetMemberNickname(user, "n"));
        Assert.Throws<ObjectDisposedException>(() => guild.SetMemberTimeout(user, null));
    }

    [Fact]
    [Parity("field:app_permissions")]
    public async Task SetMemberRoles_AdministratorRoleGivenToTheBot_ChangesTheAppPermissionsOfTheNextInteraction()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var admins = AdministratorRole(discord, guild.Id);

        async Task<Permissions> AppPermissions()
        {
            Permissions permissions = default;
            await discord
                .Interactions.SlashCommand("ping", alice, general.Id)
                .ExecuteAsync(
                    i =>
                    {
                        permissions = i.AppPermissions;
                        return Task.CompletedTask;
                    },
                    cancellationToken: Ct
                );
            return permissions;
        }

        var before = await AppPermissions();
        guild.SetMemberRoles(discord.ApplicationId, [admins]);
        var after = await AppPermissions();

        Assert.False(before.HasFlag(Permissions.Administrator));
        Assert.Equal((Permissions)FakeDiscordState.AllPermissions, after);
    }

    [Fact]
    public async Task Gestures_GuildWithoutTheBot_AreAcceptedAndRestStillHidesTheGuild()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Elsewhere", withBot: false);
        var carol = guild.Member("carol");
        var mods = guild.Role("mods");

        guild.SetMemberRoles(carol, [mods]);
        guild.SetMemberNickname(carol, "C");
        guild.SetMemberTimeout(carol, TimeSpan.FromHours(1));

        var member = discord.State.FindMember(guild.Id, carol)!;
        Assert.Equal([mods], member.RoleIds.AsEnumerable());
        Assert.Equal("C", member.Nick);
        using var rest = discord.CreateRestClient();
        var hidden = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildUserAsync(guild.Id, carol, cancellationToken: Ct));
        AssertError(hidden, HttpStatusCode.NotFound, 10004);
    }
}
