using System.Net;
using Enx.NetCord.Testing.State;
using Enx.NetCord.Testing.Tests.State;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Messages.MessagesTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary><c>SeededMemberOptions</c> (M1-06D, amendment 04K of ADR 0004): a member born with roles, a nickname, a timeout and a join date.</summary>
public sealed class SeedMemberOptionsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset Joined = new(2019, 6, 1, 12, 0, 0, TimeSpan.FromHours(2));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Member_WithEveryOption_IsBornWithThemWithoutARestRequest(bool existingUser)
    {
        var clock = new FakeTimeProvider(VirtualTimeProvider.DefaultNow);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test");
        var mods = guild.Role("mods");
        var helpers = guild.Role("helpers");
        var options = new SeededMemberOptions
        {
            RoleIds = [mods, helpers, mods],
            Nickname = "Al",
            TimedOutFor = TimeSpan.FromHours(1),
            JoinedAt = Joined,
        };

        var alice = existingUser ? guild.Member(discord.Seed.User("alice"), options) : guild.Member("alice", options: options);

        Assert.Empty(discord.Recorded.Requests);
        using var rest = discord.CreateRestClient();
        var read = await rest.GetGuildUserAsync(guild.Id, alice, cancellationToken: Ct);
        Assert.Equal([mods, helpers], read.RoleIds);
        Assert.Equal("Al", read.Nickname);
        Assert.Equal(VirtualTimeProvider.DefaultNow.AddHours(1), read.TimeOutUntil);
        Assert.Equal(Joined, read.JoinedAt);
        Assert.Equal(TimeSpan.Zero, read.JoinedAt!.Value.Offset);
        using var raw = await GetRawAsync(rest, $"/guilds/{guild.Id}/members/{alice}");
        Assert.EndsWith("+00:00", raw.RootElement.GetProperty("joined_at").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Member_EachOptionAlone_SetsOnlyThatSetting()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var mods = guild.Role("mods");

        var withRole = guild.Member("a", options: new() { RoleIds = [mods] });
        var withNick = guild.Member("b", options: new() { Nickname = "Bee" });
        var withTimeout = guild.Member("c", options: new() { TimedOutFor = TimeSpan.FromDays(28) });
        var withJoin = guild.Member("d", options: new() { JoinedAt = Joined });

        var role = discord.State.FindMember(guild.Id, withRole)!;
        var nick = discord.State.FindMember(guild.Id, withNick)!;
        var timeout = discord.State.FindMember(guild.Id, withTimeout)!;
        var join = discord.State.FindMember(guild.Id, withJoin)!;
        Assert.Equal([mods], role.RoleIds.AsEnumerable());
        Assert.Equal((null, null, VirtualTimeProvider.DefaultNow), (role.Nick, role.CommunicationDisabledUntil, role.JoinedAt));
        Assert.Equal("Bee", nick.Nick);
        Assert.Empty(nick.RoleIds);
        Assert.Equal(VirtualTimeProvider.DefaultNow.AddDays(28), timeout.CommunicationDisabledUntil);
        Assert.Null(timeout.Nick);
        Assert.Equal(Joined, join.JoinedAt);
        Assert.Null(join.CommunicationDisabledUntil);
    }

    [Fact]
    public async Task Member_NullOrEmptyOptions_GiveThePlainMember()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");

        var none = guild.Member("none", options: null);
        var empty = guild.Member("empty", options: new() { RoleIds = [], Nickname = string.Empty });
        var existing = guild.Member(discord.Seed.User("existing"), new SeededMemberOptions());

        foreach (var userId in new[] { none, empty, existing })
        {
            var member = discord.State.FindMember(guild.Id, userId)!;
            Assert.Empty(member.RoleIds);
            Assert.Equal((null, null, VirtualTimeProvider.DefaultNow), (member.Nick, member.CommunicationDisabledUntil, member.JoinedAt));
        }
    }

    [Fact]
    public async Task Member_ExplicitIdAndUserId_KeepWorkingWithoutOptions()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var other = discord.Seed.Guild("Other");

        var alice = guild.Member("alice", 424242);

        Assert.Equal(424242UL, alice);
        Assert.Equal(alice, other.Member(alice));
    }

    [Fact]
    public async Task Member_BotAddedWithARoleToAGuildWithoutIt_HasThatRole()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Elsewhere", withBot: false);
        var mods = guild.Role("mods");

        guild.Member(discord.ApplicationId, new SeededMemberOptions { RoleIds = [mods] });

        using var rest = discord.CreateRestClient();
        Assert.Equal([mods], (await rest.GetGuildUserAsync(guild.Id, discord.ApplicationId, cancellationToken: Ct)).RoleIds);
    }

    [Fact]
    public async Task Member_JoinedAtWithAnOffset_IsWrittenInUtcInAnInteractionMember()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice", options: new() { JoinedAt = Joined, Nickname = "Al" });
        GuildInteractionUser? user = null;

        await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(
                i =>
                {
                    user = (GuildInteractionUser)i.User;
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            );

        Assert.NotNull(user);
        Assert.Equal(("Al", Joined, TimeSpan.Zero), (user.Nickname, user.JoinedAt!.Value, user.JoinedAt.Value.Offset));
    }

    [Fact]
    public async Task Member_RoleIds_AreReadOnceAndCopied()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var mods = guild.Role("mods");
        var later = guild.Role("later");
        var reads = 0;

        IEnumerable<ulong> Roles()
        {
            reads++;
            yield return mods;
        }

        guild.Member("once", options: new() { RoleIds = Roles() });
        List<ulong> roleIds = [mods];
        var copied = guild.Member("copied", options: new() { RoleIds = roleIds });
        roleIds[0] = later;
        roleIds.Add(later);

        Assert.Equal(1, reads);
        Assert.Equal([mods], discord.State.FindMember(guild.Id, copied)!.RoleIds.AsEnumerable());
    }

    [Fact]
    public async Task Member_InvalidArguments_ThrowOnOptionsBeforeTheStateAndCreateNothing()
    {
        var inner = new DefaultSnowflakeGenerator();
        var ids = new ScriptedGenerator(inner.Next);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { SnowflakeGenerator = ids });
        var guild = discord.Seed.Guild("Test");
        var user = discord.Seed.User("user");
        using var subscription = discord.State.SubscribeGateway();
        var calls = ids.Calls;

        SeededMemberOptions[] outOfRange =
        [
            new() { Nickname = new string('a', 33) },
            new() { TimedOutFor = TimeSpan.Zero },
            new() { TimedOutFor = TimeSpan.FromSeconds(-1) },
            new() { TimedOutFor = TimeSpan.FromDays(28) + TimeSpan.FromTicks(1) },
        ];
        foreach (var options in outOfRange)
        {
            Assert.Equal("options", Assert.Throws<ArgumentOutOfRangeException>(() => guild.Member("alice", options: options)).ParamName);
            Assert.Equal("options", Assert.Throws<ArgumentOutOfRangeException>(() => guild.Member(user, options)).ParamName);
        }

        var everyone = new SeededMemberOptions { RoleIds = [guild.Id] };
        var refused = Assert.Throws<ArgumentException>(() => guild.Member("alice", options: everyone));
        Assert.Equal("options", refused.ParamName);
        Assert.Contains($"Role {guild.Id} is @everyone", refused.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => guild.Member(user, everyone));

        Assert.Empty(Drain(subscription));
        Assert.Equal(calls, ids.Calls);
        Assert.Null(discord.State.FindMember(guild.Id, user));
    }

    [Fact]
    public async Task Member_NicknameOf32CodePoints_IsAccepted()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var nickname = string.Concat(Enumerable.Repeat("😀", 32));

        var alice = guild.Member("alice", options: new() { Nickname = nickname });

        Assert.Equal(nickname, discord.State.FindMember(guild.Id, alice)!.Nick);
    }

    [Fact]
    public async Task Member_UnknownRoleOrTimedOutAdministrator_ThrowsAndCreatesNothing()
    {
        var inner = new DefaultSnowflakeGenerator();
        var ids = new ScriptedGenerator(inner.Next);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { SnowflakeGenerator = ids });
        var guild = discord.Seed.Guild("Test");
        var other = discord.Seed.Guild("Other");
        var foreign = other.Role("foreign");
        var admins = discord.State.CreateRole(StateCaller.Fixture, new CreateRoleInput(guild.Id, "Admins", Permissions: 1UL << 3)).Value.Id;
        var user = discord.Seed.User("user");
        using var subscription = discord.State.SubscribeGateway();
        var calls = ids.Calls;

        var unknown = Assert.Throws<InvalidOperationException>(() => guild.Member("alice", options: new() { RoleIds = [foreign] }));
        Assert.Contains($"Role {foreign} does not exist", unknown.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => guild.Member(user, new() { RoleIds = [424242] }));

        var options = new SeededMemberOptions { RoleIds = [admins], TimedOutFor = TimeSpan.FromHours(1) };
        const string Expected =
            "A member who has the ADMINISTRATOR permission cannot be timed out: drop TimedOutFor or the administrator role.";
        Assert.Equal(Expected, Assert.Throws<InvalidOperationException>(() => guild.Member("alice", options: options)).Message);
        Assert.Equal(Expected, Assert.Throws<InvalidOperationException>(() => guild.Member(user, options)).Message);

        Assert.Empty(Drain(subscription));
        Assert.Equal(calls, ids.Calls);
        Assert.Null(discord.State.FindMember(guild.Id, user));
    }

    [Fact]
    public async Task Member_AlreadyMemberOrBannedWithOptions_ThrowsAndChangesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var banned = guild.Ban(discord.Seed.User("banned"));
        var options = new SeededMemberOptions { Nickname = "new" };
        using var subscription = discord.State.SubscribeGateway();

        Assert.Throws<InvalidOperationException>(() => guild.Member(alice, options));
        Assert.Throws<InvalidOperationException>(() => guild.Member(banned, options));

        Assert.Empty(Drain(subscription));
        Assert.Null(discord.State.FindMember(guild.Id, alice)!.Nick);
    }

    [Fact]
    public async Task Member_DisposedFakeWithOptions_ThrowsObjectDisposedException()
    {
        var disposed = FakeDiscord.Create();
        var guild = disposed.Seed.Guild("Gone");
        await disposed.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => guild.Member("u", options: new() { Nickname = "n" }));
        Assert.Throws<ObjectDisposedException>(() => guild.Member(disposed.ApplicationId, new() { Nickname = "n" }));
    }

    [Fact]
    public async Task Member_GuildWithoutTheBotWithOptions_IsAcceptedAndRestStillHidesTheGuild()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Elsewhere", withBot: false);
        var carol = guild.Member("carol", options: new() { Nickname = "C", TimedOutFor = TimeSpan.FromMinutes(1) });
        using var rest = discord.CreateRestClient();

        var hidden = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildUserAsync(guild.Id, carol, cancellationToken: Ct));

        AssertError(hidden, HttpStatusCode.NotFound, 10004);
    }
}
