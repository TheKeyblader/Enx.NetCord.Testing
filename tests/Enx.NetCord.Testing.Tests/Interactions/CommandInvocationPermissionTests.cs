using System.Collections.Concurrent;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using NetCord.Services.ApplicationCommands;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// What any command needs of the invoking user, whatever its definition (M2-11C). Where the application is installed:
/// <c>USE_APPLICATION_COMMANDS</c> (<c>permissions.mdx</c>) and <c>SEND_MESSAGES</c> (<c>application-commands.mdx</c>, « User Commands »; slash and
/// message commands: a Discord maintainer in discord-api-docs discussion 5097; UR-211). Where only the user installed it, the commands stay
/// usable with ephemeral responses (<see cref="ForcedEphemeralTests"/>), except a user command without <c>SEND_MESSAGES</c>.
/// </summary>
public sealed class CommandInvocationPermissionTests
{
    private const Permissions Default = (Permissions)FakeDiscordState.DefaultEveryonePermissions;
    private const Permissions Both = Permissions.SendMessages | Permissions.UseApplicationCommands;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>alice is a plain member, bob owns the guild, carol is an administrator through her role.</summary>
    private sealed record Fixture(
        FakeDiscord Discord,
        SeededGuild Guild,
        ulong Channel,
        ulong Message,
        ulong Alice,
        ulong Bob,
        ulong Carol,
        bool Installed
    ) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Discord.DisposeAsync();

        /// <summary>A command of each type, and an autocompletion; by a user who installed the application where the guild did not.</summary>
        public InteractionRequest Request(string kind, ulong user)
        {
            var interactions = Discord.Interactions;
            InteractionRequest request = kind switch
            {
                "slash" => interactions.SlashCommand("ping", user, Channel),
                "autocomplete" => interactions.SlashCommand("ping", user, Channel).Autocomplete("who", "a"),
                "user" => interactions.UserCommand("Inspect", user, Channel, Bob),
                "message" => interactions.MessageCommand("Report", user, Message),
                _ => throw new ArgumentException($"Unknown kind '{kind}'.", nameof(kind)),
            };
            return Installed ? request : request.WithUserInstall();
        }
    }

    private static Fixture Seed(Permissions everyone = Default, bool installed = true)
    {
        var discord = FakeDiscord.Create();
        var bob = discord.Seed.User("bob");
        var guild = discord.Seed.Guild("Test", ownerId: bob, withBot: installed);
        guild.SetRolePermissions(guild.Id, everyone);
        var admins = guild.Role("admins", options: new() { Permissions = Permissions.Administrator });
        var channel = guild.TextChannel("general");
        return new Fixture(
            discord,
            guild,
            channel.Id,
            channel.Message("hello", bob),
            guild.Member("alice"),
            bob,
            guild.Member("carol", options: new() { RoleIds = [admins] }),
            installed
        );
    }

    private static async Task RegisterAsync(Fixture f)
    {
        using var rest = f.Discord.CreateRestClient();
        ApplicationIntegrationType[] types = [ApplicationIntegrationType.GuildInstall, ApplicationIntegrationType.UserInstall];
        await rest.BulkOverwriteGlobalApplicationCommandsAsync(
            f.Discord.ApplicationId,
            [
                new UserCommandProperties("Inspect") { IntegrationTypes = types },
                new MessageCommandProperties("Report") { IntegrationTypes = types },
                new SlashCommandProperties("ping", "Ping")
                {
                    IntegrationTypes = types,
                    Options =
                    [
                        new ApplicationCommandOptionProperties(ApplicationCommandOptionType.String, "who", "Who") { Autocomplete = true },
                    ],
                },
            ],
            cancellationToken: Ct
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

    [Fact]
    public void DefaultEveryonePermissions_HaveWhatACommandNeeds() => Assert.Equal(Both, Default & Both);

    [Theory]
    [Parity("interaction:2/chat_input")]
    [Parity("interaction:2/user")]
    [Parity("interaction:2/message")]
    [Parity("interaction:4")]
    [InlineData("slash", false)]
    [InlineData("slash", true)]
    [InlineData("autocomplete", false)]
    [InlineData("autocomplete", true)]
    [InlineData("user", false)]
    [InlineData("user", true)]
    [InlineData("message", false)]
    [InlineData("message", true)]
    public async Task ExecuteAsync_InstalledApplication_NeedsBothPermissions(string kind, bool registered)
    {
        await using var f = Seed();
        if (registered)
        {
            await RegisterAsync(f);
        }

        Assert.Null(await InvokeAsync(f.Request(kind, f.Alice)));
        foreach (var lacked in new[] { Permissions.UseApplicationCommands, Permissions.SendMessages, Both })
        {
            f.Guild.SetRolePermissions(f.Guild.Id, Default & ~lacked);

            var message = await InvokeAsync(f.Request(kind, f.Alice));

            Assert.NotNull(message);
            Assert.Contains($"and the user lacks {lacked} there. Give them a role with {lacked}, or", message, StringComparison.Ordinal);

            // "Permission Denied" is documented for a user command without SEND_MESSAGES only.
            Assert.Equal(
                kind == "user" && lacked.HasFlag(Permissions.SendMessages),
                message.Contains("Permission Denied", StringComparison.Ordinal)
            );

            // The owner and the administrators hold every permission.
            Assert.Null(await InvokeAsync(f.Request(kind, f.Bob)));
            Assert.Null(await InvokeAsync(f.Request(kind, f.Carol)));
        }
    }

    [Theory]
    [Parity("interaction:2/chat_input")]
    [Parity("interaction:2/user")]
    [Parity("interaction:2/message")]
    [Parity("interaction:4")]
    [Parity("rule:ephemeral")]
    [InlineData("slash", false)]
    [InlineData("autocomplete", false)]
    [InlineData("message", false)]
    [InlineData("user", true)]
    public async Task ExecuteAsync_ApplicationInstalledByTheUserOnly_OnlyAUserCommandNeedsSendMessages(string kind, bool refused)
    {
        // application-commands.mdx refuses the user command without exception, application.mdx suggests an ephemeral answer: to confirm (UR-211).
        await using var f = Seed(Default & ~Permissions.UseApplicationCommands, installed: false);
        Assert.Null(await InvokeAsync(f.Request(kind, f.Alice)));

        f.Guild.SetRolePermissions(f.Guild.Id, Default & ~Permissions.SendMessages);
        var message = await InvokeAsync(f.Request(kind, f.Alice));

        Assert.Equal(refused, message is not null);
        Assert.Null(await InvokeAsync(f.Request(kind, f.Bob)));
    }

    [Fact]
    [Parity("interaction:2/user")]
    public async Task ExecuteAsync_Refusal_NamesTheCauseAndTheFix()
    {
        await using var f = Seed(Default & ~Permissions.SendMessages);
        await using var external = Seed(Default & ~Permissions.SendMessages, installed: false);

        Assert.Equal(
            $"The user command 'Inspect' cannot be invoked by the user {f.Alice} in the channel {f.Channel} of the guild {f.Guild.Id} (Discord answers "
                + "them \"Permission Denied\"): a command of an application installed in the guild needs UseApplicationCommands and SendMessages, and "
                + "the user lacks SendMessages there. Give them a role with SendMessages, or invoke it as an administrator.",
            await InvokeAsync(f.Request("user", f.Alice))
        );
        Assert.Contains(
            "(Discord answers them \"Permission Denied\"): a user command needs SendMessages, and the user lacks SendMessages there.",
            await InvokeAsync(external.Request("user", external.Alice)),
            StringComparison.Ordinal
        );

        // The suggested fix is enough.
        f.Guild.SetMemberRoles(f.Alice, [f.Guild.Role("talkers", options: new() { Permissions = Permissions.SendMessages })]);
        Assert.Null(await InvokeAsync(f.Request("user", f.Alice)));
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_MemberInTimeout_InvokesNoCommand()
    {
        // "Timed out members will temporarily lose all permissions except VIEW_CHANNEL and READ_MESSAGE_HISTORY" (permissions.mdx).
        await using var f = Seed();
        f.Guild.SetMemberTimeout(f.Alice, TimeSpan.FromMinutes(5));

        Assert.Contains(
            $"the user lacks {Both} there, because they are in timeout. End their timeout with guild.SetMemberTimeout({f.Alice}, null), or",
            await InvokeAsync(f.Request("slash", f.Alice)),
            StringComparison.Ordinal
        );

        f.Guild.SetMemberTimeout(f.Alice, null);
        Assert.Null(await InvokeAsync(f.Request("slash", f.Alice)));
    }

    [Theory]
    [Parity("interaction:2/chat_input")]
    [InlineData(Permissions.ViewChannel, false)]
    [InlineData(Permissions.Connect, true)]
    public async Task ExecuteAsync_ChannelTheMemberCannotReach_NamesThePermissionToGive(Permissions absent, bool voice)
    {
        await using var f = Seed(Default & ~absent);
        var channel = voice ? f.Guild.VoiceChannel("voice").Id : f.Channel;
        var request = f.Discord.Interactions.SlashCommand("ping", f.Alice, channel);

        Assert.Contains(
            $"because they do not have {absent}, without which Discord ignores them. Give them a role with {absent}, or",
            await InvokeAsync(request),
            StringComparison.Ordinal
        );

        f.Guild.SetRolePermissions(f.Guild.Id, Default);
        Assert.Null(await InvokeAsync(request));
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_CommandPermissionForTheUser_DoesNotReplaceUseApplicationCommands()
    {
        // Hypothesis, to confirm (UR-211): an overwrite of the command only lifts its default_member_permissions.
        await using var f = Seed(Default & ~Permissions.UseApplicationCommands);
        using var rest = f.Discord.CreateRestClient();
        var command = await rest.CreateGuildApplicationCommandAsync(
            f.Discord.ApplicationId,
            f.Guild.Id,
            new SlashCommandProperties("ping", "Ping"),
            cancellationToken: Ct
        );
        f.Guild.SetCommandPermissions(command.Id, [new(f.Alice, ApplicationCommandGuildPermissionType.User, true)]);

        Assert.Contains("the user lacks UseApplicationCommands", await InvokeAsync(f.Request("slash", f.Alice)), StringComparison.Ordinal);
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_PrivateChannel_NeedsNoPermission()
    {
        await using var f = Seed(0);
        var dm = f.Discord.Seed.DMChannel(f.Alice).Id;

        Assert.Null(await InvokeAsync(f.Discord.Interactions.SlashCommand("ping", f.Alice, dm)));
        Assert.Null(await InvokeAsync(f.Discord.Interactions.UserCommand("Inspect", f.Alice, dm, f.Alice)));
    }

    [Fact]
    [Parity("interaction:3/button")]
    [Parity("interaction:5")]
    public async Task ExecuteAsync_ComponentAndModal_NeedNeitherPermission()
    {
        // "they can still interact with these components" (Discord maintainer, discord-api-docs discussion 5097); the answer stays public.
        await using var f = Seed(Default & ~Both);
        var panel = await f.Request("slash", f.Bob)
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

        var clicked = await f
            .Discord.Interactions.Button("ok", f.Alice, panel.Response!.Id)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("clicked"), cancellationToken: Ct), cancellationToken: Ct);

        Assert.False(clicked.Response!.Flags.HasFlag(MessageFlags.Ephemeral));
        Assert.Null(await InvokeAsync(f.Discord.Interactions.ModalSubmit("form", f.Alice, f.Channel).WithText("name", "Alice")));
    }

    [Theory]
    [Parity("harness:gateway-dispatch")]
    [Parity("interaction:2/chat_input")]
    [Parity("interaction:2/user")]
    [Parity("interaction:2/message")]
    [Parity("interaction:4")]
    [InlineData("slash")]
    [InlineData("autocomplete")]
    [InlineData("user")]
    [InlineData("message")]
    public async Task DispatchAsync_WithoutThePermissions_IsRefusedAndNothingIsDispatched(string kind)
    {
        await using var f = Seed(Default & ~Both);
        using var client = f.Discord.CreateGatewayClient();
        var received = new ConcurrentQueue<ulong>();
        client.InteractionCreate += interaction =>
        {
            received.Enqueue(interaction.User.Id);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await f.Discord.Gateway.WaitForReadyAsync(client, Ct);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => f.Request(kind, f.Alice).DispatchAsync(Ct));
        await f.Request(kind, f.Carol).DispatchAsync(Ct);

        Assert.Contains($"the user lacks {Both}", refused.Message, StringComparison.Ordinal);
        Assert.Equal([f.Carol], received);
    }

    [Theory]
    [Parity("services:application-commands")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_ServicesHarness_IsRefusedBeforeTheService(bool connected)
    {
        await using var f = Seed(Default & ~Permissions.UseApplicationCommands);
        var commands = new ApplicationCommandService<SlashCommandContext>();
        commands.AddModule<Services.UserInstallSlashModule>();
        var builder = f.Discord.Services().AddApplicationCommands(commands);
        await using var bot = await (connected ? builder.ConnectGateway() : builder).BuildAsync(Ct);
        InteractionRequest Whereami(ulong user) => f.Discord.Interactions.SlashCommand("whereami", user, f.Channel).WithUserInstall();

        // The application is installed in the guild: the user installation the command needs does not lift the refusal (hypothesis, UR-211).
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => bot.ExecuteAsync(Whereami(f.Alice), Ct));
        var passed = await bot.ExecuteAsync(Whereami(f.Carol), Ct);

        Assert.Contains("the user lacks UseApplicationCommands", refused.Message, StringComparison.Ordinal);
        Assert.NotNull(passed.Interaction.Response);
    }
}
