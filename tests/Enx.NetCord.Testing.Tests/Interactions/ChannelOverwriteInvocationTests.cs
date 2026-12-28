using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using NetCord.Services.ApplicationCommands;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// The permission overwrites of a channel (ADR 0019, § 5) in what an invoking user may do there (M2-11D): use a command
/// (<see cref="CommandInvocationPermissionTests"/>, <see cref="CommandVisibilityTests"/>) and get a public response from an application only
/// they installed (<see cref="ForcedEphemeralTests"/>). The other channels of the guild are untouched, and the message of a refusal names the
/// overwrite and the call that lifts it.
/// </summary>
public sealed partial class ChannelOverwriteInvocationTests
{
    private const Permissions Default = (Permissions)FakeDiscordState.DefaultEveryonePermissions;
    private const Permissions Both = Permissions.SendMessages | Permissions.UseApplicationCommands;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>alice has the roles mods, which may ban, and helpers; bob owns the guild; carol is an administrator through her role.</summary>
    private sealed record Fixture(
        FakeDiscord Discord,
        SeededGuild Guild,
        SeededTextChannel General,
        SeededTextChannel Random,
        ulong Alice,
        ulong Bob,
        ulong Carol,
        ulong Mods,
        ulong Helpers,
        bool Installed
    ) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Discord.DisposeAsync();

        public ulong Target(string name) =>
            name switch
            {
                "everyone" => Guild.Id,
                "mods" => Mods,
                "helpers" => Helpers,
                "alice" => Alice,
                _ => throw new ArgumentException($"Unknown target '{name}'.", nameof(name)),
            };

        public InteractionRequest Slash(ulong user, ulong channel, string name = "ping")
        {
            var request = Discord.Interactions.SlashCommand(name, user, channel);
            return Installed ? request : request.WithUserInstall();
        }

        public InteractionRequest Request(string kind, ulong user, SeededTextChannel channel) =>
            kind switch
            {
                "slash" => Slash(user, channel.Id),
                "autocomplete" => Discord.Interactions.SlashCommand("ping", user, channel.Id).Autocomplete("who", "a"),
                "user" => Discord.Interactions.UserCommand("Inspect", user, channel.Id, Bob),
                "message" => Discord.Interactions.MessageCommand("Report", user, channel.Message("hello", Bob)),
                _ => throw new ArgumentException($"Unknown kind '{kind}'.", nameof(kind)),
            };
    }

    private static Fixture Seed(Permissions everyone = Default, bool installed = true)
    {
        var discord = FakeDiscord.Create();
        var bob = discord.Seed.User("bob");
        var guild = discord.Seed.Guild("Test", ownerId: bob, withBot: installed);
        guild.SetRolePermissions(guild.Id, everyone);
        var mods = guild.Role("mods", options: new() { Permissions = Permissions.BanUsers });
        var helpers = guild.Role("helpers", options: new() { Permissions = 0 });
        var admins = guild.Role("admins", options: new() { Permissions = Permissions.Administrator });
        return new Fixture(
            discord,
            guild,
            guild.TextChannel("general"),
            guild.TextChannel("random"),
            guild.Member("alice", options: new() { RoleIds = [mods, helpers] }),
            bob,
            guild.Member("carol", options: new() { RoleIds = [admins] }),
            mods,
            helpers,
            installed
        );
    }

    // The message of the refusal, or null when the handler received the interaction.
    private static async Task<string?> InvokeAsync(InteractionRequest request)
    {
        var called = false;
        Func<Interaction, Task> handler = _ =>
        {
            called = true;
            return Task.CompletedTask;
        };
        try
        {
            await request.ExecuteAsync(handler, cancellationToken: Ct);
        }
        catch (InvalidOperationException refused)
        {
            Assert.False(called);
            return refused.Message;
        }

        Assert.True(called);
        return null;
    }

    private static async Task<bool> AnswersInPrivateAsync(InteractionRequest request)
    {
        var result = await request.ExecuteAsync(
            i => i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct),
            cancellationToken: Ct
        );
        return result.Response!.Flags.HasFlag(MessageFlags.Ephemeral);
    }

    private static async Task RegisterBanAsync(Fixture f)
    {
        using var rest = f.Discord.CreateRestClient();
        await rest.CreateGuildApplicationCommandAsync(
            f.Discord.ApplicationId,
            f.Guild.Id,
            new SlashCommandProperties("ban", "Ban") { DefaultGuildPermissions = Permissions.BanUsers },
            cancellationToken: Ct
        );
    }

    // ----- What any command needs ---------------------------------------------------------------------------------------------------

    [Theory]
    [Parity("interaction:2/chat_input")]
    [Parity("interaction:2/user")]
    [Parity("interaction:2/message")]
    [Parity("interaction:4")]
    [InlineData("slash")]
    [InlineData("autocomplete")]
    [InlineData("user")]
    [InlineData("message")]
    public async Task ExecuteAsync_ChannelThatDeniesWhatACommandNeeds_RefusesItInThatChannelOnly(string kind)
    {
        await using var f = Seed();
        foreach (var denied in new[] { Permissions.UseApplicationCommands, Permissions.SendMessages, Permissions.ViewChannel })
        {
            foreach (var target in new[] { "everyone", "mods", "alice" })
            {
                f.General.SetPermissionOverwrite(f.Target(target), deny: denied);

                var message = await InvokeAsync(f.Request(kind, f.Alice, f.General));

                Assert.NotNull(message);
                Assert.Contains($"in the channel {f.General.Id} denies {denied}. Call ", message, StringComparison.Ordinal);
                Assert.Null(await InvokeAsync(f.Request(kind, f.Alice, f.Random)));

                // The owner and the administrators are under no overwrite.
                Assert.Null(await InvokeAsync(f.Request(kind, f.Bob, f.General)));
                Assert.Null(await InvokeAsync(f.Request(kind, f.Carol, f.General)));

                f.General.RemovePermissionOverwrite(f.Target(target));
                Assert.Null(await InvokeAsync(f.Request(kind, f.Alice, f.General)));
            }
        }
    }

    [Theory]
    [Parity("interaction:2/chat_input")]
    [InlineData(Permissions.UseApplicationCommands, "everyone")]
    [InlineData(Permissions.UseApplicationCommands, "alice")]
    [InlineData(Permissions.SendMessages, "mods")]
    [InlineData(Permissions.ViewChannel, "alice")]
    public async Task ExecuteAsync_ChannelThatAllowsWhatTheRolesLack_AdmitsTheCommandInThatChannelOnly(Permissions lacked, string target)
    {
        await using var f = Seed(Default & ~lacked);
        f.General.SetPermissionOverwrite(f.Target(target), allow: lacked);

        Assert.Null(await InvokeAsync(f.Slash(f.Alice, f.General.Id)));
        Assert.Contains($"Give them a role with {lacked}, or", await InvokeAsync(f.Slash(f.Alice, f.Random.Id)), StringComparison.Ordinal);
    }

    // ----- The overwrite at fault and the fix ---------------------------------------------------------------------------------------

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_Refusal_NamesTheOverwriteAndTheCallThatLiftsIt()
    {
        await using var f = Seed();
        var channel = f.General.Id;
        var start =
            $"The slash command '/ping' cannot be invoked by the user {f.Alice} in the channel {channel} of the guild {f.Guild.Id}: a command of an "
            + "application installed in the guild needs UseApplicationCommands and SendMessages, and the user lacks ";

        // Nothing else in the overwrite: it is removed.
        f.General.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.SendMessages);
        Assert.Equal(
            $"{start}SendMessages there, because the overwrite of @everyone in the channel {channel} denies SendMessages. Call "
                + $"RemovePermissionOverwrite({f.Guild.Id}) on the channel {channel}, or invoke it as an administrator.",
            await InvokeAsync(f.Slash(f.Alice, channel))
        );

        // A channel that hides itself: the implicit permission is the one denied, and the rest of the overwrite is kept.
        f.General.RemovePermissionOverwrite(f.Guild.Id);
        f.General.SetPermissionOverwrite(
            f.Mods,
            allow: Permissions.AddReactions | Permissions.AttachFiles,
            deny: Permissions.ViewChannel | Permissions.EmbedLinks
        );
        Assert.Equal(
            $"{start}{Both} there, because they do not have ViewChannel, without which Discord ignores them and the overwrite of their role {f.Mods} "
                + $"in the channel {channel} denies ViewChannel. Call SetPermissionOverwrite({f.Mods}, allow: Permissions.AddReactions | "
                + $"Permissions.AttachFiles, deny: Permissions.EmbedLinks) on the channel {channel}, or invoke it as an administrator.",
            await InvokeAsync(f.Slash(f.Alice, channel))
        );

        // One cause per overwrite at fault, a role for what nothing grants.
        f.General.RemovePermissionOverwrite(f.Mods);
        f.Guild.SetRolePermissions(f.Guild.Id, Default & ~Permissions.UseApplicationCommands);
        f.General.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.SendMessages);
        f.General.SetPermissionOverwrite(f.Alice, deny: Permissions.SendMessages);
        Assert.Equal(
            $"{start}{Both} there, because the overwrite of @everyone in the channel {channel} denies SendMessages and their own overwrite in the "
                + $"channel {channel} denies SendMessages. Give them a role with UseApplicationCommands and call RemovePermissionOverwrite({f.Guild.Id}) "
                + $"on the channel {channel} and call RemovePermissionOverwrite({f.Alice}) on the channel {channel}, or invoke it as an administrator.",
            await InvokeAsync(f.Slash(f.Alice, channel))
        );
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_VoiceChannelThatDeniesConnect_NamesTheImplicitPermission()
    {
        await using var f = Seed();
        var voice = f.Guild.VoiceChannel("voice");
        voice.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.Connect);

        Assert.Contains(
            "because they do not have Connect, without which Discord ignores them and the overwrite of @everyone in the channel "
                + $"{voice.Id} denies Connect. Call RemovePermissionOverwrite({f.Guild.Id}) on the channel {voice.Id}, or",
            await InvokeAsync(f.Slash(f.Alice, voice.Id)),
            StringComparison.Ordinal
        );

        voice.RemovePermissionOverwrite(f.Guild.Id);
        Assert.Null(await InvokeAsync(f.Slash(f.Alice, voice.Id)));
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_ChannelSyncedWithItsCategory_IsFixedOnTheChannel()
    {
        // A synced channel has its own copy of the list: the category is never read, and lifting the channel's copy is enough.
        await using var f = Seed();
        var category = f.Guild.Category("staff");
        var desk = category.TextChannel("desk");
        var lounge = category.TextChannel("lounge");
        category.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.SendMessages);

        Assert.Contains(
            $"Call RemovePermissionOverwrite({f.Guild.Id}) on the channel {desk.Id}, or",
            await InvokeAsync(f.Slash(f.Alice, desk.Id)),
            StringComparison.Ordinal
        );

        desk.RemovePermissionOverwrite(f.Guild.Id);
        Assert.Null(await InvokeAsync(f.Slash(f.Alice, desk.Id)));
        Assert.NotNull(await InvokeAsync(f.Slash(f.Alice, lounge.Id)));
    }

    [Theory]
    [Parity("interaction:2/chat_input")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_EveryCombinationOfOverwrites_IsFixedByFollowingTheMessage(bool timedOut)
    {
        // SEND_MESSAGES granted or not by @everyone, then allowed, denied or ignored by each of four overwrites. What they say of other
        // permissions gives the four forms of the call, and stays.
        (string Name, Permissions Allow, Permissions Deny)[] targets =
        [
            ("everyone", Permissions.AddReactions, Permissions.EmbedLinks),
            ("mods", Permissions.AddReactions, 0),
            ("helpers", 0, Permissions.EmbedLinks),
            ("alice", 0, 0),
        ];
        await using var f = Seed();
        var refusals = 0;
        var calls = new HashSet<(bool Allow, bool Deny)>();
        for (var combination = 0; combination < 2 * 81; combination++)
        {
            f.Guild.SetRolePermissions(f.Guild.Id, combination % 2 == 0 ? Default : Default & ~Permissions.SendMessages);
            f.Guild.SetMemberRoles(f.Alice, [f.Mods, f.Helpers]);
            f.Guild.SetMemberTimeout(f.Alice, timedOut ? TimeSpan.FromMinutes(5) : null);
            var channel = f.Guild.TextChannel($"channel-{combination}");
            var states = combination / 2;
            var kept = new Dictionary<ulong, (Permissions Allow, Permissions Deny)>();
            foreach (var (name, allow, deny) in targets)
            {
                if (states % 3 != 0)
                {
                    var allowed = states % 3 == 1 ? allow | Permissions.SendMessages : allow;
                    channel.SetPermissionOverwrite(f.Target(name), allowed, states % 3 == 2 ? deny | Permissions.SendMessages : deny);
                    kept.Add(f.Target(name), (allowed, deny));
                }

                states /= 3;
            }

            if (await InvokeAsync(f.Slash(f.Alice, channel.Id)) is not { } message)
            {
                continue;
            }

            refusals++;
            calls.UnionWith(Follow(message, f, channel));

            Assert.True(await InvokeAsync(f.Slash(f.Alice, channel.Id)) is null, $"Combination {combination}: {message}");
            foreach (var (target, expected) in kept)
            {
                var (allow, deny) = OverwriteOf(f, channel, target);
                Assert.Equal(expected, (allow, deny & ~Permissions.SendMessages));
            }
        }

        // A timeout refuses them all, whatever the overwrites allow.
        Assert.InRange(refusals, timedOut ? 162 : 1, timedOut ? 162 : 161);
        Assert.Equal([(false, false), (false, true), (true, false), (true, true)], calls.Order());
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_OverwriteWithAnUnnamedPermission_IsFixedByFollowingTheMessage()
    {
        // Discord defines no permission for the bit 47: the call writes the number, the only form that compiles.
        const Permissions Unnamed = (Permissions)(1UL << 47);
        await using var f = Seed();
        f.General.SetPermissionOverwrite(f.Mods, Unnamed | Permissions.AddReactions, Permissions.SendMessages);

        var message = await InvokeAsync(f.Slash(f.Alice, f.General.Id));

        Assert.NotNull(message);
        Assert.Contains(
            $"Call SetPermissionOverwrite({f.Mods}, allow: (Permissions){(1UL << 47) | (1UL << 6)}) on the channel {f.General.Id}, or",
            message,
            StringComparison.Ordinal
        );
        Follow(message, f, f.General);
        Assert.Null(await InvokeAsync(f.Slash(f.Alice, f.General.Id)));
        Assert.Equal((Unnamed | Permissions.AddReactions, (Permissions)0), OverwriteOf(f, f.General, f.Mods));
    }

    private static (Permissions Allow, Permissions Deny) OverwriteOf(Fixture f, SeededTextChannel channel, ulong target)
    {
        var overwrite = f.Discord.State.FindChannel(channel.Id)!.Overwrites.SingleOrDefault(overwrite => overwrite.TargetId == target);
        return overwrite is null ? (0, 0) : ((Permissions)overwrite.Allow, (Permissions)overwrite.Deny);
    }

    // Does what the message of a refusal says, and nothing else. Returns the forms of the calls on the overwrites: whether each one passes
    // what the overwrite allows and what it denies, neither for a removal.
    private static List<(bool Allow, bool Deny)> Follow(string message, Fixture f, SeededTextChannel channel)
    {
        List<(bool Allow, bool Deny)> calls = [];
        if (message.Contains($"guild.SetMemberTimeout({f.Alice}, null)", StringComparison.Ordinal))
        {
            f.Guild.SetMemberTimeout(f.Alice, null);
        }

        if (RoleFix().Match(message) is { Success: true } role)
        {
            var given = f.Guild.Role("fix", options: new() { Permissions = Enum.Parse<Permissions>(role.Groups[1].Value) });
            f.Guild.SetMemberRoles(f.Alice, [f.Mods, f.Helpers, given]);
        }

        foreach (Match removal in RemovalFix().Matches(message))
        {
            Assert.Equal(channel.Id, ulong.Parse(removal.Groups[2].Value, CultureInfo.InvariantCulture));
            channel.RemovePermissionOverwrite(ulong.Parse(removal.Groups[1].Value, CultureInfo.InvariantCulture));
            calls.Add((false, false));
        }

        foreach (Match replacement in ReplacementFix().Matches(message))
        {
            var (allow, deny) = (replacement.Groups[2], replacement.Groups[3]);
            Assert.Equal(channel.Id, ulong.Parse(replacement.Groups[4].Value, CultureInfo.InvariantCulture));
            channel.SetPermissionOverwrite(
                ulong.Parse(replacement.Groups[1].Value, CultureInfo.InvariantCulture),
                ParsePermissions(allow.Value),
                ParsePermissions(deny.Value)
            );
            calls.Add((allow.Success, deny.Success));
        }

        return calls;
    }

    // Reads "Permissions.A | Permissions.B", "(Permissions)3" or an absent argument.
    private static Permissions ParsePermissions(string expression) =>
        expression.Length == 0
            ? 0
            : Enum.Parse<Permissions>(
                expression
                    .Replace("(Permissions)", string.Empty, StringComparison.Ordinal)
                    .Replace("Permissions.", string.Empty, StringComparison.Ordinal)
                    .Replace('|', ',')
            );

    [GeneratedRegex(@"ive them a role with (\w+)")]
    private static partial Regex RoleFix();

    [GeneratedRegex(@"all RemovePermissionOverwrite\((\d+)\) on the channel (\d+)")]
    private static partial Regex RemovalFix();

    [GeneratedRegex(@"all SetPermissionOverwrite\((\d+)(?:, allow: ([^,]+?))?(?:, deny: ([^,]+?))?\) on the channel (\d+)")]
    private static partial Regex ReplacementFix();

    // ----- Timeout ------------------------------------------------------------------------------------------------------------------

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_TimeoutAndOverwrite_AreTwoCausesToLift()
    {
        await using var f = Seed();
        f.General.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.SendMessages);
        f.Guild.SetMemberTimeout(f.Alice, TimeSpan.FromMinutes(5));

        Assert.Contains(
            $"the user lacks {Both} there, because they are in timeout and the overwrite of @everyone in the channel {f.General.Id} denies SendMessages. "
                + $"End their timeout with guild.SetMemberTimeout({f.Alice}, null) and call RemovePermissionOverwrite({f.Guild.Id}) on the channel "
                + $"{f.General.Id}, or",
            await InvokeAsync(f.Slash(f.Alice, f.General.Id)),
            StringComparison.Ordinal
        );

        // Neither is enough alone.
        f.Guild.SetMemberTimeout(f.Alice, null);
        Assert.NotNull(await InvokeAsync(f.Slash(f.Alice, f.General.Id)));
        f.General.RemovePermissionOverwrite(f.Guild.Id);
        Assert.Null(await InvokeAsync(f.Slash(f.Alice, f.General.Id)));

        // The timeout cuts what an overwrite allows (permissions.mdx, « Permissions For Timed Out Members »).
        f.General.SetPermissionOverwrite(f.Alice, allow: Both);
        f.Guild.SetMemberTimeout(f.Alice, TimeSpan.FromMinutes(5));
        Assert.Contains("because they are in timeout. End", await InvokeAsync(f.Slash(f.Alice, f.General.Id)), StringComparison.Ordinal);
    }

    // ----- default_member_permissions -----------------------------------------------------------------------------------------------

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_DefaultMemberPermissions_AreReadInTheChannel()
    {
        await using var f = Seed();
        await RegisterBanAsync(f);
        var dave = f.Guild.Member("dave");
        f.General.SetPermissionOverwrite(f.Mods, deny: Permissions.BanUsers);
        f.General.SetPermissionOverwrite(dave, allow: Permissions.BanUsers);

        // Alice's role grants the permission and the channel takes it away; dave has it from the channel alone.
        Assert.Contains(
            $"requires BanUsers, and the user lacks BanUsers there, because the overwrite of their role {f.Mods} in the channel {f.General.Id} denies "
                + $"BanUsers. Call RemovePermissionOverwrite({f.Mods}) on the channel {f.General.Id}, or allow them, one of their roles or @everyone with "
                + "guild.SetCommandPermissions(",
            await InvokeAsync(f.Slash(f.Alice, f.General.Id, "ban")),
            StringComparison.Ordinal
        );
        Assert.Null(await InvokeAsync(f.Slash(f.Alice, f.Random.Id, "ban")));
        Assert.Null(await InvokeAsync(f.Slash(dave, f.General.Id, "ban")));
        Assert.Contains("Give them a role with BanUsers", await InvokeAsync(f.Slash(dave, f.Random.Id, "ban")), StringComparison.Ordinal);

        f.General.RemovePermissionOverwrite(f.Mods);
        Assert.Null(await InvokeAsync(f.Slash(f.Alice, f.General.Id, "ban")));
    }

    // ----- Gateway and Services -----------------------------------------------------------------------------------------------------

    [Fact]
    [Parity("harness:gateway-dispatch")]
    [Parity("interaction:2/chat_input")]
    public async Task DispatchAsync_ChannelThatDeniesWhatACommandNeeds_DispatchesNothingFromIt()
    {
        await using var f = Seed();
        f.General.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.UseApplicationCommands);
        using var client = f.Discord.CreateGatewayClient();
        var received = new ConcurrentQueue<ulong>();
        client.InteractionCreate += interaction =>
        {
            received.Enqueue(interaction.Channel.Id);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await f.Discord.Gateway.WaitForReadyAsync(client, Ct);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => f.Slash(f.Alice, f.General.Id).DispatchAsync(Ct));
        await f.Slash(f.Alice, f.Random.Id).DispatchAsync(Ct);

        Assert.Contains("the overwrite of @everyone", refused.Message, StringComparison.Ordinal);
        Assert.Equal([f.Random.Id], received);
    }

    [Theory]
    [Parity("services:application-commands")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_ServicesHarness_IsRefusedInThatChannelOnly(bool connected)
    {
        await using var f = Seed();
        f.General.SetPermissionOverwrite(f.Mods, deny: Permissions.BanUsers);
        var commands = new ApplicationCommandService<SlashCommandContext>();
        commands.AddModule<Services.RestrictedSlashModule>();
        var builder = f.Discord.Services().AddApplicationCommands(commands);
        await using var bot = await (connected ? builder.ConnectGateway() : builder).BuildAsync(Ct);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            bot.ExecuteAsync(f.Slash(f.Alice, f.General.Id, "ban"), Ct)
        );
        var passed = await bot.ExecuteAsync(f.Slash(f.Alice, f.Random.Id, "ban"), Ct);

        Assert.Contains($"the overwrite of their role {f.Mods}", refused.Message, StringComparison.Ordinal);
        Assert.Equal("banned", passed.Interaction.Response!.Content);
    }

    // ----- Forced ephemeral ---------------------------------------------------------------------------------------------------------

    [Theory]
    [Parity("rule:ephemeral")]
    [InlineData(Permissions.UseExternalApplications)]
    [InlineData(Permissions.SendMessages)]
    [InlineData(Permissions.UseApplicationCommands)]
    public async Task ExecuteAsync_ExternalApplication_AnswersInPrivateWhereAnOverwriteDeniesThePermission(Permissions denied)
    {
        await using var f = Seed(installed: false);
        foreach (var target in new[] { "everyone", "mods", "alice" })
        {
            f.General.SetPermissionOverwrite(f.Target(target), deny: denied);

            Assert.True(await AnswersInPrivateAsync(f.Slash(f.Alice, f.General.Id)));
            Assert.False(await AnswersInPrivateAsync(f.Slash(f.Alice, f.Random.Id)));
            Assert.False(await AnswersInPrivateAsync(f.Slash(f.Bob, f.General.Id)));
            Assert.False(await AnswersInPrivateAsync(f.Slash(f.Carol, f.General.Id))); // nor is an administrator

            f.General.RemovePermissionOverwrite(f.Target(target));
            Assert.False(await AnswersInPrivateAsync(f.Slash(f.Alice, f.General.Id)));
        }

        // The other way round: the channel allows what the roles lack.
        f.Guild.SetRolePermissions(f.Guild.Id, Default & ~denied);
        f.General.SetPermissionOverwrite(f.Alice, allow: denied);

        Assert.False(await AnswersInPrivateAsync(f.Slash(f.Alice, f.General.Id)));
        Assert.True(await AnswersInPrivateAsync(f.Slash(f.Alice, f.Random.Id)));

        // A timeout cuts what the overwrite allows.
        f.Guild.SetMemberTimeout(f.Alice, TimeSpan.FromMinutes(5));
        Assert.True(await AnswersInPrivateAsync(f.Slash(f.Alice, f.General.Id)));
    }

    [Fact]
    [Parity("rule:ephemeral")]
    [Parity("harness:gateway-dispatch")]
    public async Task DispatchAsync_ExternalApplication_AnswersInPrivateInThatChannelOnly()
    {
        await using var f = Seed(installed: false);
        f.General.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.UseExternalApplications);
        using var client = f.Discord.CreateGatewayClient();
        client.InteractionCreate += async i => await i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
        await client.StartAsync(cancellationToken: Ct);
        await f.Discord.Gateway.WaitForReadyAsync(client, Ct);

        foreach (var (channel, forced) in new[] { (f.General.Id, true), (f.Random.Id, false) })
        {
            var dispatched = await f.Slash(f.Alice, channel).DispatchAsync(Ct);
            var result = await f.Discord.Interactions.WaitForAsync(dispatched.InteractionId, r => r.Response is not null, Ct);
            Assert.Equal(forced, result.Response!.Flags.HasFlag(MessageFlags.Ephemeral));
        }
    }
}
