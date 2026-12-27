using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using Enx.NetCord.Testing.Tests.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Guilds.GuildsTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary>
/// <c>SeededGuild.SetCommandPermissions</c> (M2-07D, amendment 04J of ADR 0004): the permission overwrites of a command set by the seed as an
/// administrator would (a bot cannot, <c>PUT …/permissions</c> answers 403 <c>20001</c>), read back through the real NetCord <see cref="RestClient"/>
/// and received as <c>APPLICATION_COMMAND_PERMISSIONS_UPDATE</c> by a real <see cref="GatewayClient"/>.
/// </summary>
public sealed class SeedCommandPermissionsTests
{
    private const string GetRoute = "GET /applications/{application_id}/guilds/{guild_id}/commands/{command_id}/permissions";
    private const string ListRoute = "GET /applications/{application_id}/guilds/{guild_id}/commands/permissions";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ApplicationCommandGuildPermissionProperties Role(ulong id, bool permission = true) =>
        new(id, ApplicationCommandGuildPermissionType.Role, permission);

    private static ApplicationCommandGuildPermissionProperties User(ulong id, bool permission = true) =>
        new(id, ApplicationCommandGuildPermissionType.User, permission);

    private static ApplicationCommandGuildPermissionProperties Channel(ulong id, bool permission = true) =>
        new(id, ApplicationCommandGuildPermissionType.Channel, permission);

    // Runs a refused call and proves it wrote nothing: the exception, no fact published, and (when the guild exists) no overwrite listed by the real client.
    private static async Task<TException> AssertRefusedAsync<TException>(FakeDiscord discord, SeededGuild guild, Action refused)
        where TException : Exception
    {
        using var subscription = discord.State.SubscribeGateway();

        var exception = Assert.Throws<TException>(refused);

        Assert.Empty(Drain(subscription));
        using var rest = discord.CreateRestClient();
        Assert.Empty(await rest.GetApplicationCommandsGuildPermissionsAsync(discord.ApplicationId, guild.Id, cancellationToken: Ct));
        return exception;
    }

    private static async Task<ApplicationCommand> CreateCommandAsync(
        FakeDiscord discord,
        RestClient rest,
        ulong guildId,
        string name = "greet"
    ) =>
        await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guildId,
            new SlashCommandProperties(name, "d"),
            cancellationToken: Ct
        );

    [Fact]
    [Parity(GetRoute)]
    public async Task SetCommandPermissions_RoleUserAndChannelOverwrites_AreReadBackByTheBotInTheGivenOrder()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var mods = guild.Role("mods");
        using var rest = discord.CreateRestClient();
        var command = await CreateCommandAsync(discord, rest, guild.Id);
        var recorded = discord.Recorded.Requests.Count;

        guild.SetCommandPermissions(command.Id, [User(alice, false), Role(mods), Channel(general.Id, false)]);

        Assert.Equal(recorded, discord.Recorded.Requests.Count);
        var permissions = await rest.GetApplicationCommandGuildPermissionsAsync(
            discord.ApplicationId,
            guild.Id,
            command.Id,
            cancellationToken: Ct
        );
        Assert.Equal(
            (command.Id, discord.ApplicationId, guild.Id),
            (permissions.CommandId, permissions.ApplicationId, permissions.GuildId)
        );
        Assert.Equal(3, permissions.Permissions.Count);
        Assert.Equal(
            (ApplicationCommandGuildPermissionType.User, false),
            (permissions.Permissions[alice].Type, permissions.Permissions[alice].Permission)
        );
        Assert.Equal(
            (ApplicationCommandGuildPermissionType.Role, true),
            (permissions.Permissions[mods].Type, permissions.Permissions[mods].Permission)
        );
        Assert.Equal(
            (ApplicationCommandGuildPermissionType.Channel, false),
            (permissions.Permissions[general.Id].Type, permissions.Permissions[general.Id].Permission)
        );

        // The order of the list is the order of the response.
        var order = discord
            .Recorded.Requests.Last()
            .ResponseBody!.Value.GetProperty("permissions")
            .EnumerateArray()
            .Select(p => p.GetProperty("id").GetString())
            .ToArray();
        Assert.Equal([alice.ToString(), mods.ToString(), general.Id.ToString()], order);
    }

    [Fact]
    [Parity(GetRoute)]
    [Parity(ListRoute)]
    public async Task SetCommandPermissions_EveryoneAndAllChannelsConstants_AreAccepted()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        var command = await CreateCommandAsync(discord, rest, guild.Id);

        guild.SetCommandPermissions(command.Id, [Role(guild.Id, false), Channel(guild.Id - 1)]);

        var permissions = await rest.GetApplicationCommandGuildPermissionsAsync(
            discord.ApplicationId,
            guild.Id,
            command.Id,
            cancellationToken: Ct
        );
        Assert.Equal(
            (ApplicationCommandGuildPermissionType.Role, false),
            (permissions.Permissions[guild.Id].Type, permissions.Permissions[guild.Id].Permission)
        );
        Assert.Equal(
            (ApplicationCommandGuildPermissionType.Channel, true),
            (permissions.Permissions[guild.Id - 1].Type, permissions.Permissions[guild.Id - 1].Permission)
        );
        var all = await rest.GetApplicationCommandsGuildPermissionsAsync(discord.ApplicationId, guild.Id, cancellationToken: Ct);
        Assert.Equal(command.Id, Assert.Single(all).CommandId);
    }

    [Fact]
    [Parity(GetRoute)]
    public async Task SetCommandPermissions_GlobalCommandAndTheApplicationId_AreAccepted()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        var global = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("greet", "d"),
            cancellationToken: Ct
        );

        guild.SetCommandPermissions(global.Id, [Role(guild.Id, false)]);
        guild.SetCommandPermissions(discord.ApplicationId, [Channel(guild.Id - 1, false)]);

        var forGlobal = await rest.GetApplicationCommandGuildPermissionsAsync(
            discord.ApplicationId,
            guild.Id,
            global.Id,
            cancellationToken: Ct
        );
        var forApplication = await rest.GetApplicationCommandGuildPermissionsAsync(
            discord.ApplicationId,
            guild.Id,
            discord.ApplicationId,
            cancellationToken: Ct
        );
        Assert.Equal(guild.Id, Assert.Single(forGlobal.Permissions).Key);
        Assert.Equal(guild.Id - 1, Assert.Single(forApplication.Permissions).Key);
    }

    [Fact]
    public async Task SetCommandPermissions_Overwrites_AllocateNoIdAndRecordNoRequest()
    {
        var inner = new DefaultSnowflakeGenerator();
        var ids = new ScriptedGenerator(inner.Next);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { SnowflakeGenerator = ids });
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        var command = await CreateCommandAsync(discord, rest, guild.Id);
        var calls = ids.Calls;
        var recorded = discord.Recorded.Requests.Count;

        guild.SetCommandPermissions(command.Id, [User(alice)]);

        Assert.Equal((calls, recorded), (ids.Calls, discord.Recorded.Requests.Count));
    }

    [Fact]
    [Parity(GetRoute)]
    public async Task SetCommandPermissions_SecondList_ReplacesTheFirst()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        using var rest = discord.CreateRestClient();
        var command = await CreateCommandAsync(discord, rest, guild.Id);
        guild.SetCommandPermissions(command.Id, [User(alice), User(bob)]);

        guild.SetCommandPermissions(command.Id, [User(bob, false)]);

        var permissions = await rest.GetApplicationCommandGuildPermissionsAsync(
            discord.ApplicationId,
            guild.Id,
            command.Id,
            cancellationToken: Ct
        );
        var only = Assert.Single(permissions.Permissions);
        Assert.Equal((bob, false), (only.Key, only.Value.Permission));
    }

    [Fact]
    [Parity(ListRoute)]
    public async Task SetCommandPermissions_EmptyList_RemovesTheOverwritesAndTheCommandLeavesTheGuildList()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        var command = await CreateCommandAsync(discord, rest, guild.Id);
        guild.SetCommandPermissions(command.Id, [User(alice)]);
        Assert.Single(await rest.GetApplicationCommandsGuildPermissionsAsync(discord.ApplicationId, guild.Id, cancellationToken: Ct));

        guild.SetCommandPermissions(command.Id, []);

        Assert.Empty(await rest.GetApplicationCommandsGuildPermissionsAsync(discord.ApplicationId, guild.Id, cancellationToken: Ct));
        Assert.Empty(
            (
                await rest.GetApplicationCommandGuildPermissionsAsync(discord.ApplicationId, guild.Id, command.Id, cancellationToken: Ct)
            ).Permissions
        );
    }

    [Fact]
    public async Task SetCommandPermissions_IdenticalThenReorderedList_PublishesOnlyOnChange()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        using var rest = discord.CreateRestClient();
        var command = await CreateCommandAsync(discord, rest, guild.Id);
        using var subscription = discord.State.SubscribeGateway();

        guild.SetCommandPermissions(command.Id, [User(alice), User(bob)]);
        guild.SetCommandPermissions(command.Id, [User(alice), User(bob)]);
        guild.SetCommandPermissions(command.Id, [User(bob), User(alice)]);
        guild.SetCommandPermissions(command.Id, []);
        guild.SetCommandPermissions(command.Id, []);

        var updates = Drain(subscription).OfType<CommandPermissionsUpdated>().ToList();
        Assert.Equal(
            [2, 2, 0],
            new[]
            {
                updates[0].Permissions.Permissions.Count,
                updates[1].Permissions.Permissions.Count,
                updates[2].Permissions.Permissions.Count,
            }
        );
        Assert.Equal(3, updates.Count);
    }

    [Fact]
    public async Task SetCommandPermissions_AfterTheCall_ChangingTheArgumentsChangesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        var command = await CreateCommandAsync(discord, rest, guild.Id);
        var overwrite = User(alice, true);
        var list = new List<ApplicationCommandGuildPermissionProperties> { overwrite };

        guild.SetCommandPermissions(command.Id, list);
        overwrite.Permission = false;
        overwrite.Id = 999;
        list.Clear();

        var permissions = await rest.GetApplicationCommandGuildPermissionsAsync(
            discord.ApplicationId,
            guild.Id,
            command.Id,
            cancellationToken: Ct
        );
        var only = Assert.Single(permissions.Permissions);
        Assert.Equal((alice, true), (only.Key, only.Value.Permission));
    }

    [Fact]
    public async Task SetCommandPermissions_LazySequence_IsEnumeratedOnce()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var enumerations = 0;
        IEnumerable<ApplicationCommandGuildPermissionProperties> Lazy()
        {
            enumerations++;
            yield return User(alice);
        }

        guild.SetCommandPermissions(discord.ApplicationId, Lazy());

        Assert.Equal(1, enumerations);
    }

    [Fact]
    public async Task SetCommandPermissions_MoreThanOneHundredOverwrites_Throws_AndOneHundredAreAccepted()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var users = Enumerable.Range(1, 101).Select(i => discord.Seed.User($"user{i}")).ToArray();

        guild.SetCommandPermissions(discord.ApplicationId, users.Take(100).Select(id => User(id)));
        using var subscription = discord.State.SubscribeGateway();
        var exception = Assert.Throws<ArgumentException>(() =>
            guild.SetCommandPermissions(discord.ApplicationId, users.Select(id => User(id)))
        );

        Assert.Equal("A command has at most 100 permission overwrites. (Parameter 'permissions')", exception.Message);
        Assert.Empty(Drain(subscription));
        using var rest = discord.CreateRestClient();
        Assert.Equal(
            100,
            (
                await rest.GetApplicationCommandGuildPermissionsAsync(
                    discord.ApplicationId,
                    guild.Id,
                    discord.ApplicationId,
                    cancellationToken: Ct
                )
            )
                .Permissions
                .Count
        );
    }

    [Fact]
    public async Task SetCommandPermissions_EndlessSequence_StopsAtTheHundredAndFirstElement()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var produced = 0;
        IEnumerable<ApplicationCommandGuildPermissionProperties> Endless()
        {
            while (true)
            {
                produced++;
                yield return User((ulong)produced + 10_000);
            }
        }

        await AssertRefusedAsync<ArgumentException>(discord, guild, () => guild.SetCommandPermissions(discord.ApplicationId, Endless()));

        Assert.Equal(101, produced);
    }

    [Fact]
    public async Task SetCommandPermissions_ArgumentErrors_ThrowAndWriteNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var mods = guild.Role("mods");
        using var rest = discord.CreateRestClient();
        var command = await CreateCommandAsync(discord, rest, guild.Id);
        guild.SetCommandPermissions(command.Id, [User(alice)]);
        using var subscription = discord.State.SubscribeGateway();

        Assert.Throws<ArgumentNullException>(() => guild.SetCommandPermissions(command.Id, null!));
        var nullElement = Assert.Throws<ArgumentException>(() => guild.SetCommandPermissions(command.Id, [Role(mods), null!]));
        Assert.StartsWith("The permission overwrites of a command cannot contain null.", nullElement.Message);
        var undefined = Assert.Throws<ArgumentException>(() =>
            guild.SetCommandPermissions(
                command.Id,
                [new ApplicationCommandGuildPermissionProperties(mods, (ApplicationCommandGuildPermissionType)9, true)]
            )
        );
        Assert.StartsWith($"Permission overwrite {mods} has the undefined type 9: use Role, User or Channel.", undefined.Message);
        var duplicate = Assert.Throws<ArgumentException>(() => guild.SetCommandPermissions(command.Id, [Role(mods), Role(mods, false)]));
        Assert.StartsWith(
            $"Permission overwrite Role {mods} is given twice: a command has one overwrite per role, user or channel.",
            duplicate.Message
        );

        Assert.Empty(Drain(subscription));
        var permissions = await rest.GetApplicationCommandGuildPermissionsAsync(
            discord.ApplicationId,
            guild.Id,
            command.Id,
            cancellationToken: Ct
        );
        Assert.Equal(alice, Assert.Single(permissions.Permissions).Key);
    }

    [Fact]
    public async Task SetCommandPermissions_ArgumentErrors_AreRaisedBeforeAnyStateRead()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");

        // The command and the target do not exist, yet the argument error wins.
        Assert.Throws<ArgumentException>(() => guild.SetCommandPermissions(424242, [Role(1), Role(1)]));
    }

    [Fact]
    public async Task SetCommandPermissions_SameIdUnderTwoTypes_IsAccepted()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", id: 5001);
        var user = discord.Seed.User("alice", id: guild.Id - 1);

        guild.SetCommandPermissions(discord.ApplicationId, [User(user, false), Channel(guild.Id - 1, true)]);

        Assert.Equal(
            2,
            discord
                .State.GetCommandPermissions(StateCaller.Fixture, discord.ApplicationId, guild.Id, discord.ApplicationId)
                .ValueOrThrow()
                .Permissions.Count
        );
    }

    [Fact]
    public async Task SetCommandPermissions_UnknownCommand_ThrowsAndWritesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");

        var exception = await AssertRefusedAsync<InvalidOperationException>(discord, guild, () =>
            guild.SetCommandPermissions(424242, [User(alice)])
        );

        Assert.Equal(
            $"Command 424242 is neither a command of guild {guild.Id}, nor a global command, nor the application ID ({discord.ApplicationId}).",
            exception.Message
        );
    }

    [Fact]
    public async Task SetCommandPermissions_UnknownGuild_ThrowsAndPublishesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var stale = new SeededGuild(discord, 424242, ownerId: 1);
        using var subscription = discord.State.SubscribeGateway();

        var exception = Assert.Throws<InvalidOperationException>(() => stale.SetCommandPermissions(discord.ApplicationId, [User(alice)]));

        Assert.Equal("Guild 424242 does not exist in this fake.", exception.Message);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public async Task SetCommandPermissions_CommandOfAnotherGuild_Throws()
    {
        await using var discord = FakeDiscord.Create();
        var first = discord.Seed.Guild("First");
        var second = discord.Seed.Guild("Second");
        var alice = first.Member("alice");
        using var rest = discord.CreateRestClient();
        var command = await CreateCommandAsync(discord, rest, first.Id);
        second.Member(alice);

        await AssertRefusedAsync<InvalidOperationException>(discord, second, () => second.SetCommandPermissions(command.Id, [User(alice)]));

        Assert.Empty(
            (
                await rest.GetApplicationCommandGuildPermissionsAsync(discord.ApplicationId, first.Id, command.Id, cancellationToken: Ct)
            ).Permissions
        );
    }

    [Fact]
    public async Task SetCommandPermissions_RoleOfAnotherGuild_ThrowsWithItsMessage()
    {
        await using var discord = FakeDiscord.Create();
        var first = discord.Seed.Guild("First");
        var second = discord.Seed.Guild("Second");
        var foreign = second.Role("mods");

        var exception = await AssertRefusedAsync<InvalidOperationException>(discord, first, () =>
            first.SetCommandPermissions(discord.ApplicationId, [Role(foreign)])
        );

        Assert.Equal(
            $"Role {foreign} is not a role of guild {first.Id}: a role overwrite names one of its roles, or {first.Id} for @everyone.",
            exception.Message
        );
    }

    [Fact]
    public async Task SetCommandPermissions_ChannelOfAnotherGuild_ThrowsWithItsMessage()
    {
        await using var discord = FakeDiscord.Create();
        var first = discord.Seed.Guild("First");
        var second = discord.Seed.Guild("Second");
        var foreign = second.TextChannel("general");

        var exception = await AssertRefusedAsync<InvalidOperationException>(discord, first, () =>
            first.SetCommandPermissions(discord.ApplicationId, [Channel(foreign.Id)])
        );

        Assert.Equal(
            $"Channel {foreign.Id} is not a channel of guild {first.Id}: a channel overwrite names one of its channels, or {first.Id - 1} for all channels.",
            exception.Message
        );
    }

    [Fact]
    public async Task SetCommandPermissions_UnknownUser_ThrowsWithTheGenericMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");

        var exception = await AssertRefusedAsync<InvalidOperationException>(discord, guild, () =>
            guild.SetCommandPermissions(discord.ApplicationId, [User(424242)])
        );

        Assert.Equal("User 424242 does not exist in this fake.", exception.Message);
    }

    [Fact]
    public async Task SetCommandPermissions_UserWhoIsNotAMemberOrIsTheBot_IsAccepted()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var stranger = discord.Seed.User("stranger");

        guild.SetCommandPermissions(discord.ApplicationId, [User(stranger), User(discord.ApplicationId, false)]);

        using var rest = discord.CreateRestClient();
        var permissions = await rest.GetApplicationCommandGuildPermissionsAsync(
            discord.ApplicationId,
            guild.Id,
            discord.ApplicationId,
            cancellationToken: Ct
        );
        Assert.Equal(2, permissions.Permissions.Count);
    }

    [Fact]
    public async Task SetCommandPermissions_RoleIdUsedAsUserAndConstantsUnderTheWrongType_AreRefused()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var mods = guild.Role("mods");

        await AssertRefusedAsync<InvalidOperationException>(discord, guild, () =>
            guild.SetCommandPermissions(discord.ApplicationId, [User(mods)])
        );
        await AssertRefusedAsync<InvalidOperationException>(discord, guild, () =>
            guild.SetCommandPermissions(discord.ApplicationId, [Channel(guild.Id)])
        );
        await AssertRefusedAsync<InvalidOperationException>(discord, guild, () =>
            guild.SetCommandPermissions(discord.ApplicationId, [Role(guild.Id - 1)])
        );
    }

    [Fact]
    public async Task SetCommandPermissions_FirstFailingOverwrite_AbortsTheWholeCall()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");

        await AssertRefusedAsync<InvalidOperationException>(discord, guild, () =>
            guild.SetCommandPermissions(discord.ApplicationId, [User(alice), Role(424242)])
        );

        using var rest = discord.CreateRestClient();
        Assert.Empty(
            (
                await rest.GetApplicationCommandGuildPermissionsAsync(
                    discord.ApplicationId,
                    guild.Id,
                    discord.ApplicationId,
                    cancellationToken: Ct
                )
            ).Permissions
        );
    }

    [Fact]
    public async Task SetCommandPermissions_ChannelOfEveryKind_IsAccepted()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var category = guild.Category("cat");
        var voice = guild.VoiceChannel("voice");

        guild.SetCommandPermissions(discord.ApplicationId, [Channel(category.Id), Channel(voice.Id)]);

        using var rest = discord.CreateRestClient();
        Assert.Equal(
            2,
            (
                await rest.GetApplicationCommandGuildPermissionsAsync(
                    discord.ApplicationId,
                    guild.Id,
                    discord.ApplicationId,
                    cancellationToken: Ct
                )
            )
                .Permissions
                .Count
        );
    }

    [Fact]
    public async Task SetCommandPermissions_DisposedFake_ThrowsObjectDisposedException()
    {
        var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        await discord.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => guild.SetCommandPermissions(discord.ApplicationId, []));
    }

    [Fact]
    [Parity(GetRoute)]
    [Parity("50001")]
    public async Task SetCommandPermissions_GuildWithoutTheBot_IsAcceptedAndReadableOnceTheBotJoins()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        var carol = elsewhere.Member("carol");
        using var rest = discord.CreateRestClient();

        elsewhere.SetCommandPermissions(discord.ApplicationId, [User(carol, false)]);

        var refused = await Assert.ThrowsAsync<RestException>(() =>
            rest.GetApplicationCommandGuildPermissionsAsync(
                discord.ApplicationId,
                elsewhere.Id,
                discord.ApplicationId,
                cancellationToken: Ct
            )
        );
        AssertError(refused, HttpStatusCode.Forbidden, 50001);
        elsewhere.Member(discord.ApplicationId);
        var permissions = await rest.GetApplicationCommandGuildPermissionsAsync(
            discord.ApplicationId,
            elsewhere.Id,
            discord.ApplicationId,
            cancellationToken: Ct
        );
        Assert.Equal(carol, Assert.Single(permissions.Permissions).Key);
    }

    [Fact]
    [Parity("APPLICATION_COMMAND_PERMISSIONS_UPDATE")]
    public async Task SetCommandPermissions_WithoutAnyIntent_ApplicationCommandPermissionsUpdateIsReceived()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var moderators = guild.Role("Moderators");
        using var client = discord.CreateGatewayClient(new() { Intents = (GatewayIntents)0 });
        var updates = new ConcurrentQueue<ApplicationCommandGuildPermissions>();
        client.ApplicationCommandPermissionsUpdate += permissions =>
        {
            updates.Enqueue(permissions);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var command = await CreateCommandAsync(discord, client.Rest, guild.Id);
        await discord.Gateway.FlushAsync(Ct);
        var before = client.SequenceNumber;

        guild.SetCommandPermissions(command.Id, [User(alice), Role(moderators, false)]);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(before + 1, client.SequenceNumber);
        var update = Assert.Single(updates);
        Assert.Equal((command.Id, discord.ApplicationId, guild.Id), (update.CommandId, update.ApplicationId, update.GuildId));
        Assert.Equal(
            [(moderators, ApplicationCommandGuildPermissionType.Role, false), (alice, ApplicationCommandGuildPermissionType.User, true)],
            update.Permissions.Values.Select(p => (p.Id, p.Type, p.Permission)).OrderBy(p => p.Type)
        );
    }

    [Fact]
    [Parity(GetRoute)]
    [Parity(ListRoute)]
    public async Task SetCommandPermissions_InstalledWithoutBot_AreReadBackByBothRoutes()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        elsewhere.InstallApplication();
        var carol = elsewhere.Member("carol");
        using var rest = discord.CreateRestClient();

        elsewhere.SetCommandPermissions(discord.ApplicationId, [User(carol, false)]);

        var one = await rest.GetApplicationCommandGuildPermissionsAsync(
            discord.ApplicationId,
            elsewhere.Id,
            discord.ApplicationId,
            cancellationToken: Ct
        );
        var all = await rest.GetApplicationCommandsGuildPermissionsAsync(discord.ApplicationId, elsewhere.Id, cancellationToken: Ct);
        Assert.Equal(carol, Assert.Single(one.Permissions).Key);
        Assert.Equal(discord.ApplicationId, Assert.Single(all).CommandId);
    }

    [Fact]
    [Parity("APPLICATION_COMMAND_PERMISSIONS_UPDATE")]
    public async Task SetCommandPermissions_InstalledWithoutBot_DispatchesNothingUnlikeAGuildOfTheBot()
    {
        await using var discord = FakeDiscord.Create();
        var home = discord.Seed.Guild("Test");
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        elsewhere.InstallApplication();
        using var client = discord.CreateGatewayClient(new() { Intents = (GatewayIntents)0 });
        var updates = new ConcurrentQueue<ApplicationCommandGuildPermissions>();
        client.ApplicationCommandPermissionsUpdate += permissions =>
        {
            updates.Enqueue(permissions);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        await discord.Gateway.FlushAsync(Ct);
        var before = client.SequenceNumber;

        // Hypothesis, to confirm (UR-135): the fact is one of the guild, which the bot is not a member of.
        elsewhere.SetCommandPermissions(discord.ApplicationId, [Role(elsewhere.Id, false)]);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal(before, client.SequenceNumber);
        Assert.Empty(updates);

        home.SetCommandPermissions(discord.ApplicationId, [Role(home.Id, false)]);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal(home.Id, Assert.Single(updates).GuildId);
    }

    [Fact]
    [Parity("APPLICATION_COMMAND_PERMISSIONS_UPDATE")]
    public async Task SetCommandPermissions_GuildWithoutTheBot_DispatchesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        var carol = elsewhere.Member("carol");
        using var client = discord.CreateGatewayClient(new() { Intents = (GatewayIntents)0 });
        var updates = new ConcurrentQueue<ApplicationCommandGuildPermissions>();
        client.ApplicationCommandPermissionsUpdate += permissions =>
        {
            updates.Enqueue(permissions);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var before = client.SequenceNumber;

        elsewhere.SetCommandPermissions(discord.ApplicationId, [User(carol)]);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(before, client.SequenceNumber);
        Assert.Empty(updates);
    }
}
