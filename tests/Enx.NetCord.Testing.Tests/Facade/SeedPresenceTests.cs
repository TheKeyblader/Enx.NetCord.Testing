using Enx.NetCord.Testing.State;
using Enx.NetCord.Testing.Tests.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary>
/// <c>DiscordSeed.SetPresence</c> (M3-07C, amendment 04O of ADR 0004): its refusals, what it keeps, and the
/// <c>approximate_presence_count</c> of the REST routes (a hypothesis, UR-151). What a session receives is tested with the Gateway.
/// </summary>
public sealed class SeedPresenceTests
{
    private const string BotMessage = "The bot sets its own presence through the Gateway (IDENTIFY, opcode 3), not through the seed.";
    private const string InvisibleMessage = "An invisible user is seen offline by everyone else: use UserStatusType.Offline.";
    private const string ActivityMessage = "An activity has a name and a type Discord defines.";
    private const string PlatformMessage = "A platform is desktop, mobile or web, listed once.";
    private const string OfflineMessage = "An offline user has no activity and no active platform.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SetPresence_Bot_ThrowsBeforeAnythingElseIsRead()
    {
        await using var discord = FakeDiscord.Create();

        AssertRefused("userId", BotMessage, () => discord.Seed.SetPresence(discord.ApplicationId, UserStatusType.Invisible));
    }

    [Theory]
    [InlineData((int)UserStatusType.Invisible, InvisibleMessage)]
    [InlineData(42, "The status 42 is not a status Discord defines.")]
    public async Task SetPresence_StatusThatCannotBeSeen_Throws(int status, string message)
    {
        await using var discord = FakeDiscord.Create();

        // Before the activities, and before the unknown user.
        AssertRefused("status", message, () => discord.Seed.SetPresence(424242, (UserStatusType)status, new() { Activities = [null!] }));
    }

    [Fact]
    public async Task SetPresence_InvalidActivity_Throws()
    {
        await using var discord = FakeDiscord.Create();

        foreach (var activity in new[] { null!, new SeededActivity(string.Empty), new SeededActivity("chess", (UserActivityType)6) })
        {
            // Before the platforms, and before the unknown user.
            AssertRefused("options", ActivityMessage, () =>
                discord.Seed.SetPresence(424242, UserStatusType.Online, new() { Activities = [activity], Platforms = [(Platform)42] })
            );
        }
    }

    [Fact]
    public async Task SetPresence_UnknownOrRepeatedPlatform_Throws()
    {
        await using var discord = FakeDiscord.Create();

        foreach (var platforms in new Platform[][] { [(Platform)42], [Platform.Web, Platform.Desktop, Platform.Web] })
        {
            AssertRefused("options", PlatformMessage, () =>
                discord.Seed.SetPresence(424242, UserStatusType.Offline, new() { Platforms = platforms })
            );
        }
    }

    [Fact]
    public async Task SetPresence_OfflineWithActivitiesOrPlatforms_Throws()
    {
        await using var discord = FakeDiscord.Create();

        AssertRefused("options", OfflineMessage, () =>
            discord.Seed.SetPresence(424242, UserStatusType.Offline, new() { Activities = [new("chess")] })
        );
        AssertRefused("options", OfflineMessage, () =>
            discord.Seed.SetPresence(424242, UserStatusType.Offline, new() { Platforms = [Platform.Web] })
        );
    }

    [Fact]
    public async Task SetPresence_UnknownUser_Throws()
    {
        await using var discord = FakeDiscord.Create();

        var error = Assert.Throws<InvalidOperationException>(() => discord.Seed.SetPresence(424242, UserStatusType.Online));

        Assert.Equal("User 424242 does not exist in this fake.", error.Message);
    }

    [Fact]
    public async Task SetPresence_DisposedFake_Throws()
    {
        var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        await discord.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => discord.Seed.SetPresence(alice, UserStatusType.Online));
    }

    [Fact]
    public void SeededActivity_NullName_ThrowsAndTheTypeDefaultsToPlaying()
    {
        Assert.Throws<ArgumentNullException>("name", () => new SeededActivity(null!));
        Assert.Equal(UserActivityType.Playing, new SeededActivity("chess").Type);
    }

    [Theory]
    [InlineData((int)UserStatusType.Online, "Online")]
    [InlineData((int)UserStatusType.Idle, "Idle")]
    [InlineData((int)UserStatusType.DoNotDisturb, "DoNotDisturb")]
    public async Task SetPresence_StatusWithoutOptions_IsOnTheDesktopClientWithoutActivity(int status, string expected)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");

        discord.Seed.SetPresence(alice, (UserStatusType)status, new() { Platforms = [] });

        var presence = Read(discord, guild.Id, alice)!;
        Assert.Equal(expected, presence.Status.ToString());
        Assert.Empty(presence.Activities);
        Assert.Equal([PresencePlatform.Desktop], presence.Platforms);
    }

    [Fact]
    public async Task SetPresence_ActivitiesAndPlatforms_AreKeptInDisplayOrderAndReadOnce()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var activityReads = 0;
        var platformReads = 0;

        IEnumerable<SeededActivity> Activities()
        {
            activityReads++;
            yield return new SeededActivity("Rocket League");
            yield return new SeededActivity("Custom Status", UserActivityType.Custom)
            {
                State = "brb",
                Details = "d",
                Url = "u",
            };
        }

        IEnumerable<Platform> Platforms()
        {
            platformReads++;
            yield return Platform.Web;
            yield return Platform.Mobile;
            yield return Platform.Desktop;
        }

        discord.Seed.SetPresence(alice, UserStatusType.Online, new() { Activities = Activities(), Platforms = Platforms() });

        var presence = Read(discord, guild.Id, alice)!;
        Assert.Equal((1, 1), (activityReads, platformReads));
        Assert.Equal(
            [
                new ActivityValue("Rocket League", 0, null, null, null, VirtualTimeProvider.DefaultNow),
                new ActivityValue("Custom Status", 4, "brb", "d", "u", VirtualTimeProvider.DefaultNow),
            ],
            presence.Activities
        );
        Assert.Equal([PresencePlatform.Desktop, PresencePlatform.Mobile, PresencePlatform.Web], presence.Platforms);
    }

    [Fact]
    public async Task SetPresence_SamePlatformsInAnotherOrder_PublishesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.Guild("Test").Member("alice");
        discord.Seed.SetPresence(alice, UserStatusType.Online, new() { Platforms = [Platform.Web, Platform.Mobile] });
        using var subscription = discord.State.SubscribeGateway();

        discord.Seed.SetPresence(alice, UserStatusType.Online, new() { Platforms = [Platform.Mobile, Platform.Web] });

        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public async Task SetPresence_Again_ReplacesTheWholePresenceAndOfflineRemovesIt()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        discord.Seed.SetPresence(alice, UserStatusType.Online, new() { Activities = [new("chess")], Platforms = [Platform.Mobile] });

        discord.Seed.SetPresence(alice, UserStatusType.Idle);
        var replaced = Read(discord, guild.Id, alice)!;
        discord.Seed.SetPresence(alice, UserStatusType.Offline, new() { Activities = [], Platforms = [] });

        Assert.Empty(replaced.Activities);
        Assert.Equal([PresencePlatform.Desktop], replaced.Platforms);
        Assert.Null(Read(discord, guild.Id, alice));
    }

    [Fact]
    public async Task SetPresence_AllocatesNoIdAndIsNoRestRequest()
    {
        var inner = new DefaultSnowflakeGenerator();
        var ids = new ScriptedGenerator(inner.Next);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { SnowflakeGenerator = ids });
        var alice = discord.Seed.Guild("Test").Member("alice");
        var calls = ids.Calls;

        discord.Seed.SetPresence(alice, UserStatusType.Online, new() { Activities = [new("chess")] });

        Assert.Equal(calls, ids.Calls);
        Assert.Empty(discord.Recorded.Requests);
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}")]
    [Parity("GET /guilds/{guild_id}/preview")]
    // Counting the members who are not offline, the bot apart, is a hypothesis (UR-151).
    public async Task SetPresence_Members_AreCountedByTheGuildRoutes()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        guild.Member("carol");
        using var rest = discord.CreateRestClient();

        discord.Seed.SetPresence(alice, UserStatusType.DoNotDisturb);
        discord.Seed.SetPresence(bob, UserStatusType.Idle);
        discord.Seed.SetPresence(discord.Seed.User("stranger"), UserStatusType.Online);

        var read = await rest.GetGuildAsync(guild.Id, withCounts: true, cancellationToken: Ct);
        var preview = await rest.GetGuildPreviewAsync(guild.Id, cancellationToken: Ct);

        // The bot, the owner and three members.
        Assert.Equal((5, 2), (read.ApproximateUserCount, read.ApproximatePresenceCount));
        Assert.Equal(2, preview.ApproximatePresenceCount);

        discord.Seed.SetPresence(bob, UserStatusType.Offline);

        Assert.Equal(1, (await rest.GetGuildAsync(guild.Id, withCounts: true, cancellationToken: Ct)).ApproximatePresenceCount);
    }

    [Fact]
    [Parity("GET /users/@me/guilds")]
    // UR-151.
    public async Task SetPresence_Member_IsCountedByTheGuildsOfTheCurrentUser()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        discord.Seed.SetPresence(alice, UserStatusType.Online);

        var listed = Assert.Single(
            await rest.GetCurrentUserGuildsAsync(new GuildsPaginationProperties { WithCounts = true }).ToListAsync(Ct)
        );
        Assert.Equal(1, listed.ApproximatePresenceCount);
    }

    [Fact]
    [Parity("GET /invites/{code}")]
    // UR-151.
    public async Task SetPresence_Member_IsCountedByAnInviteOfTheGuild()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGuildChannelInviteAsync(general.Id, cancellationToken: Ct);

        discord.Seed.SetPresence(alice, UserStatusType.Online);

        var invite = await rest.GetInviteAsync(created.Code, withCounts: true, cancellationToken: Ct);
        Assert.Equal(1, invite.ApproximatePresenceCount);
    }

    private static PresenceValue? Read(FakeDiscord discord, ulong guildId, ulong userId) =>
        discord.State.FindGuildMembers(StateCaller.Fixture, guildId, [userId]).ValueOrThrow().Presences.SingleOrDefault()?.Presence;

    private static void AssertRefused(string parameter, string message, Action action)
    {
        var error = Assert.Throws<ArgumentException>(parameter, action);
        Assert.StartsWith(message, error.Message, StringComparison.Ordinal);
    }
}
