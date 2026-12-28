using System.Collections.Concurrent;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// Whether the invoking user sees a registered command (M2-11B): the permission overwrites of the command and of the application, then
/// <c>default_member_permissions</c>, in the order of Discord's flowchart (<c>change-log.mdx</c>, 2022-11-17), and <c>nsfw</c>. A hidden command
/// is refused like any other mismatch with the registry: a local <see cref="InvalidOperationException"/> that names the cause and the fix.
/// </summary>
public sealed class CommandVisibilityTests
{
    private const Permissions Missing = Permissions.ManageGuild;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>alice has the roles mods and helpers, not guests; bob owns the guild; carol is an administrator through her role.</summary>
    private sealed record Fixture(
        FakeDiscord Discord,
        RestClient Rest,
        SeededGuild Guild,
        ulong General,
        ulong Random,
        ulong Alice,
        ulong Bob,
        ulong Carol,
        ulong Mods,
        ulong Helpers,
        ulong Guests
    ) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Rest.Dispose();
            await Discord.DisposeAsync();
        }

        /// <summary>Parses overwrites written as "user- mods+ all+".</summary>
        public IEnumerable<ApplicationCommandGuildPermissionProperties> Overwrites(string spec) =>
            spec.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(token =>
                {
                    var (id, type) = token[..^1] switch
                    {
                        "user" => (Alice, ApplicationCommandGuildPermissionType.User),
                        "bob" => (Bob, ApplicationCommandGuildPermissionType.User),
                        "mods" => (Mods, ApplicationCommandGuildPermissionType.Role),
                        "helpers" => (Helpers, ApplicationCommandGuildPermissionType.Role),
                        "guests" => (Guests, ApplicationCommandGuildPermissionType.Role),
                        "everyone" => (Guild.Id, ApplicationCommandGuildPermissionType.Role),
                        "channel" => (General, ApplicationCommandGuildPermissionType.Channel),
                        "random" => (Random, ApplicationCommandGuildPermissionType.Channel),
                        "all" => (Guild.Id - 1, ApplicationCommandGuildPermissionType.Channel),
                        var other => throw new ArgumentException($"Unknown overwrite '{other}'.", nameof(spec)),
                    };
                    return new ApplicationCommandGuildPermissionProperties(id, type, token[^1] == '+');
                });

        public InteractionRequest Ban(ulong user) => Discord.Interactions.SlashCommand("ban", user, General);
    }

    private static Fixture Seed()
    {
        var discord = FakeDiscord.Create();
        var bob = discord.Seed.User("bob");
        var guild = discord.Seed.Guild("Test", ownerId: bob);
        var general = guild.TextChannel("general");
        var random = guild.TextChannel("random");
        var mods = guild.Role("mods");
        var helpers = guild.Role("helpers");
        var guests = guild.Role("guests");
        var admins = guild.Role("admins", options: new() { Permissions = Permissions.Administrator });
        return new Fixture(
            discord,
            discord.CreateRestClient(),
            guild,
            general.Id,
            random.Id,
            guild.Member("alice", options: new() { RoleIds = [mods, helpers] }),
            bob,
            guild.Member("carol", options: new() { RoleIds = [admins] }),
            mods,
            helpers,
            guests
        );
    }

    private static async Task<ulong> RegisterAsync(Fixture f, Permissions? required = null, bool nsfw = false, bool global = false)
    {
        var command = new SlashCommandProperties("ban", "Ban")
        {
            DefaultGuildPermissions = required,
            Nsfw = nsfw,
            IntegrationTypes = global ? [ApplicationIntegrationType.GuildInstall, ApplicationIntegrationType.UserInstall] : null,
        };
        return global
            ? (await f.Rest.CreateGlobalApplicationCommandAsync(f.Discord.ApplicationId, command, cancellationToken: Ct)).Id
            : (await f.Rest.CreateGuildApplicationCommandAsync(f.Discord.ApplicationId, f.Guild.Id, command, cancellationToken: Ct)).Id;
    }

    // The message of the refusal, or null when the handler received the interaction.
    private static async Task<string?> InvokeAsync(InteractionRequest request)
    {
        var called = false;
        try
        {
            await request.ExecuteAsync(
                _ =>
                {
                    called = true;
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            );
            Assert.True(called);
            return null;
        }
        catch (InvalidOperationException refused)
        {
            Assert.False(called);
            return refused.Message;
        }
    }

    private static void AssertVisibility(string? denied, string? message)
    {
        if (denied is null)
        {
            Assert.Null(message);
            return;
        }

        Assert.NotNull(message);
        Assert.Contains(denied, message, StringComparison.Ordinal);
    }

    // ----- default_member_permissions -----------------------------------------------------------------------------------------------

    [Theory]
    [Parity("interaction:2/chat_input")]
    [InlineData(null, null)]
    [InlineData((ulong)Permissions.SendMessages, null)]
    [InlineData((ulong)Permissions.ManageGuild, "requires ManageGuild, and the user lacks ManageGuild there")]
    [InlineData((ulong)(Permissions.SendMessages | Permissions.ManageGuild), "and the user lacks ManageGuild there")]
    [InlineData(0UL, "its default_member_permissions is \"0\"")]
    public async Task ExecuteAsync_DefaultMemberPermissions_NeedsEveryBit(ulong? required, string? denied)
    {
        await using var f = Seed();
        await RegisterAsync(f, (Permissions?)required);

        AssertVisibility(denied, await InvokeAsync(f.Ban(f.Alice)));
    }

    [Theory]
    [Parity("interaction:2/chat_input")]
    [InlineData(0UL, "its default_member_permissions is \"0\"")]
    [InlineData((ulong)Permissions.Administrator, "and the user lacks Administrator there")]
    public async Task ExecuteAsync_ChannelOverwriteAllowingAdministrator_MakesNobodyAnAdministrator(ulong required, string denied)
    {
        // ADMINISTRATOR is a permission of the guild: the bit an overwrite of the channel allows shows no command.
        await using var f = Seed();
        await RegisterAsync(f, (Permissions)required);
        var lab = f.Guild.TextChannel("lab");
        lab.SetPermissionOverwrite(f.Alice, allow: Permissions.Administrator);

        AssertVisibility(denied, await InvokeAsync(f.Discord.Interactions.SlashCommand("ban", f.Alice, lab.Id)));
        Assert.Null(await InvokeAsync(f.Discord.Interactions.SlashCommand("ban", f.Carol, lab.Id)));
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_DefaultMemberPermissionsGrantedByTheSuggestedFixes_ReachesTheHandler()
    {
        await using var f = Seed();
        var command = await RegisterAsync(f, Missing);
        Assert.Equal(
            $"The slash command '/ban' is hidden from the user {f.Alice} in the channel {f.General} of the guild {f.Guild.Id}: its "
                + "default_member_permissions requires ManageGuild, and the user lacks ManageGuild there. Give them a role with ManageGuild, or allow them, one "
                + $"of their roles or @everyone with guild.SetCommandPermissions({command}, …).",
            await InvokeAsync(f.Ban(f.Alice))
        );

        f.Guild.SetCommandPermissions(command, f.Overwrites("user+"));
        Assert.Null(await InvokeAsync(f.Ban(f.Alice)));

        f.Guild.SetCommandPermissions(command, []);
        f.Guild.SetRolePermissions(f.Mods, Missing);
        Assert.Null(await InvokeAsync(f.Ban(f.Alice)));
    }

    // The three tests below invoke a command of an application the user installed, elsewhere than in a guild where it is installed: there, a
    // member who lost these permissions can invoke no command at all, whatever default_member_permissions requires (M2-11C).

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_MemberInTimeout_LosesThePermissionsTheCommandRequires()
    {
        // Hypothesis, to confirm (UR-198): the timeout is judged through default_member_permissions.
        await using var f = Seed();
        f.Guild.RemoveMember(f.Discord.ApplicationId);
        f.Guild.SetRolePermissions(f.Mods, Missing);
        await RegisterAsync(f, Missing, global: true);
        Assert.Null(await InvokeAsync(f.Ban(f.Alice).WithUserInstall()));

        f.Guild.SetMemberTimeout(f.Alice, TimeSpan.FromMinutes(5));

        AssertVisibility(
            "the user lacks ManageGuild there, because they are in timeout. "
                + $"End their timeout with guild.SetMemberTimeout({f.Alice}, null). The application is not installed",
            await InvokeAsync(f.Ban(f.Alice).WithUserInstall())
        );

        // The suggested fix is enough.
        f.Guild.SetMemberTimeout(f.Alice, null);
        Assert.Null(await InvokeAsync(f.Ban(f.Alice).WithUserInstall()));
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_MemberInTimeoutWithoutTheRole_NamesBothFixes()
    {
        await using var f = Seed();
        f.Guild.RemoveMember(f.Discord.ApplicationId);
        await RegisterAsync(f, Missing, global: true);
        f.Guild.SetMemberTimeout(f.Alice, TimeSpan.FromMinutes(5));

        AssertVisibility(
            $"End their timeout with guild.SetMemberTimeout({f.Alice}, null) and give them a role with ManageGuild.",
            await InvokeAsync(f.Ban(f.Alice).WithUserInstall())
        );
    }

    // The roles of alice grant what the command requires, but the absence of another permission takes it away (permissions.mdx, "Implicit
    // Permissions"): the message names that one, and giving it back is enough.
    [Theory]
    [Parity("interaction:2/chat_input")]
    [InlineData(Permissions.ViewChannel, Permissions.ManageGuild, false)]
    [InlineData(Permissions.Connect, Permissions.ManageGuild, true)]
    [InlineData(Permissions.SendMessages, Permissions.AttachFiles, false)]
    public async Task ExecuteAsync_PermissionIgnoredForWantOfAnother_NamesTheOneToGive(Permissions absent, Permissions required, bool voice)
    {
        await using var f = Seed();
        f.Guild.RemoveMember(f.Discord.ApplicationId);
        await RegisterAsync(f, required, global: true);
        var channel = voice ? f.Guild.VoiceChannel("voice").Id : f.General;
        var everyone = Permissions.ViewChannel | Permissions.Connect | Permissions.SendMessages;
        f.Guild.SetRolePermissions(f.Guild.Id, everyone & ~absent);
        f.Guild.SetRolePermissions(f.Mods, required);
        var request = f.Discord.Interactions.SlashCommand("ban", f.Alice, channel).WithUserInstall();

        AssertVisibility(
            $"the user lacks {required} there, because they do not have {absent}, without which Discord ignores it. Give them a role with {absent}.",
            await InvokeAsync(request)
        );

        f.Guild.SetRolePermissions(f.Guild.Id, everyone);
        Assert.Null(await InvokeAsync(request));
    }

    // ----- overwrites ---------------------------------------------------------------------------------------------------------------

    // Every branch of the flowchart. "own" are the overwrites of the command, "shared" those of the application.
    [Theory]
    [Parity("interaction:2/chat_input")]
    // 1. Channel: the command's own channel, its all channels, the application's channel, its all channels.
    [InlineData("channel-", "", false, "the permissions of the command deny this channel")]
    [InlineData("channel+", "", false, null)]
    [InlineData("all-", "", false, "the permissions of the command deny all channels")]
    [InlineData("all+", "", false, null)]
    [InlineData("all- channel+", "", false, null)]
    [InlineData("all+ channel-", "", false, "deny this channel")]
    [InlineData("random-", "", false, null)]
    [InlineData(
        "",
        "channel-",
        false,
        "the permissions of the application (every command without an overwrite of its own) deny this channel"
    )]
    [InlineData("", "channel+ all-", false, null)]
    [InlineData("", "all-", false, "deny all channels")]
    [InlineData("", "all+", false, null)]
    [InlineData("channel+", "channel-", false, null)]
    [InlineData("all+", "channel-", false, null)]
    [InlineData("random+", "channel-", false, "deny this channel")]
    [InlineData("channel-", "channel+", false, "deny this channel")]
    [InlineData("channel- user+", "", false, "deny this channel")]
    [InlineData("user+", "all-", false, "deny all channels")]
    [InlineData("channel+", "", true, "default_member_permissions")]
    // 2. The command's own user, role and @everyone overwrites: they decide alone.
    [InlineData("user-", "", false, "the permissions of the command deny this user")]
    [InlineData("user- mods+ everyone+", "", false, "deny this user")]
    [InlineData("user+ mods- everyone-", "", true, null)]
    [InlineData("mods-", "", false, "deny their role")]
    [InlineData("mods+", "", true, null)]
    [InlineData("mods- helpers+", "", true, null)]
    [InlineData("mods- helpers-", "", false, "deny their role")]
    [InlineData("mods- everyone+", "", false, "deny their role")]
    [InlineData("mods+ everyone-", "", true, null)]
    [InlineData("guests- bob-", "", false, null)]
    [InlineData("guests+ bob+", "", true, "default_member_permissions")]
    [InlineData("everyone-", "", false, "the permissions of the command deny @everyone")]
    [InlineData("everyone+", "", true, null)]
    // 2 bis. Those of the application: they can only deny, default_member_permissions still applies.
    [InlineData("", "user-", false, "the permissions of the application (every command without an overwrite of its own) deny this user")]
    [InlineData("", "user+ everyone-", false, null)]
    [InlineData("", "user+", true, "default_member_permissions")]
    [InlineData("", "mods-", false, "deny their role")]
    [InlineData("", "mods- helpers+", false, null)]
    [InlineData("", "mods+", true, "default_member_permissions")]
    [InlineData("", "everyone-", false, "deny @everyone")]
    [InlineData("", "everyone+", true, "default_member_permissions")]
    [InlineData("user+", "user- everyone-", true, null)]
    [InlineData("everyone+", "user-", true, null)]
    [InlineData("user-", "user+", false, "the permissions of the command deny this user")]
    [InlineData("guests+", "everyone-", false, "the permissions of the application")]
    public async Task ExecuteAsync_Overwrites_FollowTheOrderOfTheFlowchart(string own, string shared, bool lacksDefault, string? denied)
    {
        await using var f = Seed();
        var command = await RegisterAsync(f, lacksDefault ? Missing : null);
        f.Guild.SetCommandPermissions(command, f.Overwrites(own));
        f.Guild.SetCommandPermissions(f.Discord.ApplicationId, f.Overwrites(shared));

        AssertVisibility(denied, await InvokeAsync(f.Ban(f.Alice)));

        // Administrators and the owner always see it.
        Assert.Null(await InvokeAsync(f.Ban(f.Carol)));
        Assert.Null(await InvokeAsync(f.Ban(f.Bob)));
    }

    [Theory]
    [Parity("interaction:2/chat_input")]
    [InlineData("mods+", null)]
    [InlineData("channel-", "deny this channel")]
    public async Task ExecuteAsync_DefaultZero_OnlyPassesWithAnOverwriteOrAnAdministrator(string own, string? denied)
    {
        await using var f = Seed();
        var command = await RegisterAsync(f, (Permissions)0);
        f.Guild.SetCommandPermissions(command, f.Overwrites(own));

        AssertVisibility(denied, await InvokeAsync(f.Ban(f.Alice)));
        Assert.Null(await InvokeAsync(f.Ban(f.Carol)));
        Assert.Null(await InvokeAsync(f.Ban(f.Bob)));
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_DeniedByTheApplication_NamesTheApplicationInTheFix()
    {
        await using var f = Seed();
        await RegisterAsync(f);
        f.Guild.SetCommandPermissions(f.Discord.ApplicationId, f.Overwrites("everyone-"));

        Assert.Equal(
            $"The slash command '/ban' is hidden from the user {f.Alice} in the channel {f.General} of the guild {f.Guild.Id}: the permissions of "
                + "the application (every command without an overwrite of its own) deny @everyone. Change them with "
                + $"guild.SetCommandPermissions({f.Discord.ApplicationId}, …), or allow the user or one of their roles there, or invoke it as an administrator.",
            await InvokeAsync(f.Ban(f.Alice))
        );
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_OverwritesOfAnotherGuild_DoNotApply()
    {
        await using var f = Seed();
        var command = await RegisterAsync(f, global: true);
        var other = f.Discord.Seed.Guild("Other");
        other.SetCommandPermissions(command, [new(other.Id, ApplicationCommandGuildPermissionType.Role, false)]);

        Assert.Null(await InvokeAsync(f.Ban(f.Alice)));
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_GlobalCommandOutsideAGuild_IgnoresDefaultMemberPermissions()
    {
        await using var f = Seed();
        await RegisterAsync(f, (Permissions)0, global: true);
        var dm = f.Discord.Seed.DMChannel(f.Alice);

        Assert.Null(await InvokeAsync(f.Discord.Interactions.SlashCommand("ban", f.Alice, dm.Id)));
        AssertVisibility("is \"0\"", await InvokeAsync(f.Ban(f.Alice)));
    }

    // ----- external application -------------------------------------------------------------------------------------------------------

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_ApplicationNotInstalledInTheGuild_OnlyDefaultMemberPermissionsApply()
    {
        // The overwrites are those of a server-installed app; default_member_permissions on an external one: to confirm (UR-198).
        await using var f = Seed();
        var command = await RegisterAsync(f, global: true);
        f.Guild.SetCommandPermissions(command, f.Overwrites("everyone-"));
        AssertVisibility(
            "deny @everyone",
            await InvokeAsync(f.Discord.Interactions.SlashCommand("ban", f.Alice, f.General).WithUserInstall())
        );

        f.Guild.RemoveMember(f.Discord.ApplicationId);
        Assert.Null(await InvokeAsync(f.Discord.Interactions.SlashCommand("ban", f.Alice, f.General).WithUserInstall()));

        await f.Rest.ModifyGlobalApplicationCommandAsync(
            f.Discord.ApplicationId,
            command,
            o => o.DefaultGuildPermissions = Missing,
            cancellationToken: Ct
        );
        AssertVisibility(
            "Give them a role with ManageGuild. The application is not installed in the guild",
            await InvokeAsync(f.Discord.Interactions.SlashCommand("ban", f.Alice, f.General).WithUserInstall())
        );
    }

    // ----- nsfw -------------------------------------------------------------------------------------------------------------------------

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_AgeRestrictedCommand_NeedsAnAgeRestrictedChannelInAGuild()
    {
        await using var f = Seed();
        await RegisterAsync(f, nsfw: true, global: true);
        var adults = f.Guild.TextChannel("adults", options: new() { Nsfw = true });
        var voice = f.Guild.VoiceChannel("late", options: new() { Nsfw = true });
        var dm = f.Discord.Seed.DMChannel(f.Alice);

        Assert.Equal(
            $"The slash command '/ban' is age-restricted (nsfw) and the channel {f.General} is not: Discord does not show it there. Invoke it in an "
                + "age-restricted channel (SeededChannelOptions.Nsfw), or register the command without nsfw.",
            await InvokeAsync(f.Ban(f.Alice))
        );

        // Hypothesis, to confirm (UR-197): being an administrator does not lift the restriction of the channel.
        AssertVisibility("is age-restricted", await InvokeAsync(f.Ban(f.Carol)));
        foreach (var channel in new[] { adults.Id, voice.Id, dm.Id })
        {
            Assert.Null(await InvokeAsync(f.Discord.Interactions.SlashCommand("ban", f.Alice, channel)));
        }
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_AgeRestrictedChannel_StillAppliesThePermissions()
    {
        await using var f = Seed();
        await RegisterAsync(f, Missing, nsfw: true);
        var adults = f.Guild.TextChannel("adults", options: new() { Nsfw = true });

        AssertVisibility("the user lacks", await InvokeAsync(f.Discord.Interactions.SlashCommand("ban", f.Alice, adults.Id)));
    }

    // ----- a hidden command is registered ------------------------------------------------------------------------------------------------

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_UnknownNameWhileTheOnlyCommandIsHidden_IsRefusedAndMarksIt()
    {
        await using var f = Seed();
        await RegisterAsync(f, Missing);

        AssertVisibility(
            "slash command '/ban' (hidden here).",
            await InvokeAsync(f.Discord.Interactions.SlashCommand("bna", f.Alice, f.General))
        );
        AssertVisibility("slash command '/ban'.", await InvokeAsync(f.Discord.Interactions.SlashCommand("bna", f.Carol, f.General)));
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_HiddenGuildCommand_DoesNotFallBackToTheGlobalOne()
    {
        // Hypothesis, to confirm (UR-198): the guild's command replaces the global one for everyone, whoever sees it.
        await using var f = Seed();
        await RegisterAsync(f, global: true);
        Assert.Null(await InvokeAsync(f.Ban(f.Alice)));

        await RegisterAsync(f, Missing);

        AssertVisibility("the user lacks ManageGuild", await InvokeAsync(f.Ban(f.Alice)));
    }

    // ----- every kind of command, every path -----------------------------------------------------------------------------------------------

    [Fact]
    [Parity("interaction:2/user")]
    [Parity("interaction:2/message")]
    [Parity("interaction:4")]
    public async Task ExecuteAsync_OtherCommandInvocations_AreJudgedToo()
    {
        await using var f = Seed();
        var message = await f.Rest.SendMessageAsync(f.General, "hello", cancellationToken: Ct);
        await f.Rest.BulkOverwriteGuildApplicationCommandsAsync(
            f.Discord.ApplicationId,
            f.Guild.Id,
            [
                new UserCommandProperties("Inspect") { DefaultGuildPermissions = Missing },
                new MessageCommandProperties("Report") { DefaultGuildPermissions = Missing },
                new SlashCommandProperties("ban", "Ban")
                {
                    DefaultGuildPermissions = Missing,
                    Options =
                    [
                        new ApplicationCommandOptionProperties(ApplicationCommandOptionType.String, "who", "Who") { Autocomplete = true },
                    ],
                },
            ],
            cancellationToken: Ct
        );
        var interactions = f.Discord.Interactions;
        Func<ulong, InteractionRequest>[] requests =
        [
            user => interactions.UserCommand("Inspect", user, f.General, f.Bob),
            user => interactions.MessageCommand("Report", user, message.Id),
            user => interactions.SlashCommand("ban", user, f.General).Autocomplete("who", "a"),
        ];

        foreach (var request in requests)
        {
            AssertVisibility("the user lacks ManageGuild", await InvokeAsync(request(f.Alice)));
            Assert.Null(await InvokeAsync(request(f.Carol)));
        }
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    [Parity("harness:gateway-dispatch")]
    public async Task DispatchAsync_HiddenCommand_IsRefusedAndNothingIsDispatched()
    {
        await using var f = Seed();
        await RegisterAsync(f, Missing);
        using var client = f.Discord.CreateGatewayClient();
        var received = new ConcurrentQueue<ulong>();
        client.InteractionCreate += interaction =>
        {
            received.Enqueue(interaction.User.Id);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await f.Discord.Gateway.WaitForReadyAsync(client, Ct);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => f.Ban(f.Alice).DispatchAsync(Ct));
        await f.Ban(f.Carol).DispatchAsync(Ct);

        Assert.Contains("the user lacks ManageGuild", refused.Message, StringComparison.Ordinal);
        Assert.Equal([f.Carol], received);
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_ResponseComponent_IsNotJudgedByTheCommandThatShowedIt()
    {
        // A component names no command: alice may click the panel an administrator posted with a command she does not see.
        await using var f = Seed();
        await RegisterAsync(f, (Permissions)0);
        var panel = await f.Ban(f.Carol)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.Message(
                            new InteractionMessageProperties
                            {
                                Content = "Panel",
                                Components = [new ActionRowProperties([new ButtonProperties("ok", "Ok", ButtonStyle.Primary)])],
                            }
                        ),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );

        Assert.Null(await InvokeAsync(f.Discord.Interactions.Button("ok", f.Alice, panel.Response!.Id)));
    }
}
