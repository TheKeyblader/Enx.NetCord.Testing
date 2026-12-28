using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// Interactions in a guild where the application is installed without its bot user (M2-13F; ADR 0004, amendment 04L, § 3): the guild
/// installation authorizes them as where the bot is a member, <c>app_permissions</c> are those of <c>@everyone</c> limited to a response's, and
/// a partial channel has none. What the docs do not give is a hypothesis (UR-135).
/// </summary>
public sealed class InstalledApplicationInteractionTests
{
    // VIEW_CHANNEL, SEND_MESSAGES, USE_APPLICATION_COMMANDS (what a command needs of alice, M2-11C) and EMBED_LINKS, the only bit of @everyone a
    // response uses.
    private const ulong EveryonePermissions = (1UL << 10) | (1UL << 11) | (1UL << 14) | (1UL << 31);
    private const ulong EveryoneResponseBits = 1UL << 14;
    private const ulong ResponseBits = 442368;
    private const ulong BotRolePermissions = 1UL << 13;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// A guild the bot left before the application was installed there alone. Bob owns it; alice has no role. The role <c>BotRole</c>
    /// (MANAGE_MESSAGES) is for the bot, when it comes back.
    /// </summary>
    private sealed record Fixture(FakeDiscord Discord, SeededGuild Guild, SeededTextChannel Lobby, ulong Alice, ulong Bob, ulong BotRole)
        : IAsyncDisposable
    {
        public ulong Bot => Discord.ApplicationId;

        public ValueTask DisposeAsync() => Discord.DisposeAsync();
    }

    private static Fixture SeedFixture(ulong everyone = EveryonePermissions)
    {
        var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");
        var guild = discord.Seed.Guild("Elsewhere", ownerId: bob);
        guild.Member(alice);
        var botRole = guild.Role("bot", options: new() { Permissions = (Permissions)BotRolePermissions });
        guild.SetRolePermissions(guild.Id, (Permissions)everyone);

        // In this order: the departure of the bot ends the installation.
        guild.RemoveMember(discord.ApplicationId);
        guild.InstallApplication();
        return new Fixture(discord, guild, guild.TextChannel("lobby"), alice, bob, botRole);
    }

    private static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);

    private static JsonElement Materialize(FakeDiscord discord, InteractionRequest request)
    {
        var (_, payload) = discord.Interactions.Materialize(request, InteractionDelivery.Direct);
        using var document = JsonDocument.Parse(payload);
        return document.RootElement.Clone();
    }

    private static async Task<T> ReceiveAsync<T>(InteractionRequest request, InteractionTransport transport = InteractionTransport.Gateway)
        where T : Interaction
    {
        T? received = null;
        await request.ExecuteAsync(
            i =>
            {
                received = Assert.IsType<T>(i);
                return Task.CompletedTask;
            },
            new InteractionExecutionOptions { Transport = transport },
            Ct
        );
        return received!;
    }

    private static async Task<string> RefusedAsync(InteractionRequest request)
    {
        var called = false;
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            request.ExecuteAsync(
                _ =>
                {
                    called = true;
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            )
        );
        Assert.False(called);
        return refused.Message;
    }

    private static void AssertOwners(Interaction interaction, ulong? guildInstall, ulong? userInstall)
    {
        var expected = new Dictionary<ApplicationIntegrationType, ulong>();
        if (guildInstall is { } guild)
        {
            expected.Add(ApplicationIntegrationType.GuildInstall, guild);
        }

        if (userInstall is { } user)
        {
            expected.Add(ApplicationIntegrationType.UserInstall, user);
        }

        Assert.Equal(expected, interaction.AuthorizingIntegrationOwners.ToDictionary());
    }

    // The invoking user's permissions, and no app_permissions: the bot user is not in the guild (change-log.mdx, 2026-07-16).
    private static void AssertPartialChannel(JsonElement channel, ulong permissions)
    {
        Assert.Equal(Id(permissions), channel.GetProperty("permissions").GetString());
        Assert.False(channel.TryGetProperty("app_permissions", out _));
    }

    private static SlashCommandRequest Slash(Fixture f, string name, ulong user, bool userInstall)
    {
        var request = f.Discord.Interactions.SlashCommand(name, user, f.Lobby.Id);
        return userInstall ? request.WithUserInstall() : request;
    }

    private static Task<InteractionResult> PanelAsync(Fixture f, bool userInstall) =>
        Slash(f, "panel", f.Alice, userInstall)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.Message(new InteractionMessageProperties { Content = "Panel", Components = [JoinRow()] }),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );

    private static Task<InteractionResult> OpenModalAsync(Fixture f, bool userInstall) =>
        Slash(f, "form", f.Alice, userInstall)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.Modal(
                            new ModalProperties(
                                "form",
                                "Form",
                                [new LabelProperties("Name", new TextInputProperties("name", TextInputStyle.Short))]
                            )
                        ),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );

    private static ActionRowProperties JoinRow() => new([new ButtonProperties("join", "Join", ButtonStyle.Primary)]);

    private static InteractionRequest Click(Fixture f, ulong user, InteractionResult panel) =>
        f.Discord.Interactions.Button("join", user, panel.Response!.Id);

    // ----- payload ----------------------------------------------------------------------------------------------------------------

    [Theory]
    [Parity("interaction:2/chat_input")]
    [Parity("field:authorizing_integration_owners")]
    [Parity("field:guild-context")]
    [Parity("field:app_permissions")]
    [Parity("field:channel")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ExecuteAsync_InstalledWithoutTheBot_IsAuthorizedByTheGuildInstallation(bool byTheOwner, bool userInstall)
    {
        await using var f = SeedFixture();
        var user = byTheOwner ? f.Bob : f.Alice;
        var permissions = byTheOwner ? FakeDiscordState.AllPermissions : EveryonePermissions;

        var payload = Materialize(f.Discord, Slash(f, "game", user, userInstall));
        var received = await ReceiveAsync<SlashCommandInteraction>(Slash(f, "game", user, userInstall));

        var owners = new Dictionary<string, string> { ["0"] = Id(f.Guild.Id) };
        if (userInstall)
        {
            owners.Add("1", Id(user));
        }

        Assert.Equal(
            owners,
            payload.GetProperty("authorizing_integration_owners").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!)
        );
        Assert.Equal(0, payload.GetProperty("context").GetInt32());
        Assert.Equal(Id(f.Guild.Id), payload.GetProperty("guild_id").GetString());
        Assert.Equal(Id(f.Guild.Id), payload.GetProperty("guild").GetProperty("id").GetString());
        Assert.Equal(Id(user), payload.GetProperty("member").GetProperty("user").GetProperty("id").GetString());
        Assert.Equal(Id(permissions), payload.GetProperty("member").GetProperty("permissions").GetString());
        AssertPartialChannel(payload.GetProperty("channel"), permissions);

        // The application's are those of @everyone limited to a response's, whoever invokes; with the key "1" too: hypothesis (UR-135).
        Assert.Equal(Id(EveryoneResponseBits), payload.GetProperty("app_permissions").GetString());

        AssertOwners(received, f.Guild.Id, userInstall ? user : null);
        Assert.Equal(InteractionContextType.Guild, received.Context);
        Assert.Equal((Permissions)EveryoneResponseBits, received.AppPermissions);
    }

    [Fact]
    [Parity("field:app_permissions")]
    public async Task Materialize_ChannelOverwriteOfEveryone_IsPartOfTheApplicationPermissions()
    {
        // Hypothesis (M4-REST-05C): the overwrite of @everyone counts, that of a role the application's bot does not have does not.
        await using var f = SeedFixture();
        f.Lobby.SetPermissionOverwrite(f.Guild.Id, allow: Permissions.AttachFiles, deny: Permissions.EmbedLinks);
        f.Lobby.SetPermissionOverwrite(f.BotRole, allow: Permissions.MentionEveryone);

        var payload = Materialize(f.Discord, Slash(f, "game", f.Alice, userInstall: false));

        Assert.Equal(Id((ulong)Permissions.AttachFiles), payload.GetProperty("app_permissions").GetString());
    }

    [Fact]
    [Parity("field:app_permissions")]
    public async Task Materialize_EveryoneIsAdministrator_GivesTheFourBitsOfAResponse()
    {
        // Hypothesis, to confirm (UR-135).
        await using var f = SeedFixture(everyone: 1UL << 3);

        var payload = Materialize(f.Discord, Slash(f, "game", f.Alice, userInstall: false));

        Assert.Equal(Id(ResponseBits), payload.GetProperty("app_permissions").GetString());
    }

    [Fact]
    [Parity("field:resolved")]
    [Parity("field:channel")]
    [Parity("option:7")]
    public async Task Materialize_ChannelOption_ResolvedChannelHasNoAppPermissions()
    {
        await using var f = SeedFixture();

        var payload = Materialize(f.Discord, Slash(f, "game", f.Alice, userInstall: false).WithChannel("where", f.Lobby.Id));

        AssertPartialChannel(
            payload.GetProperty("data").GetProperty("resolved").GetProperty("channels").GetProperty(Id(f.Lobby.Id)),
            EveryonePermissions
        );
        AssertPartialChannel(payload.GetProperty("channel"), EveryonePermissions);
    }

    [Theory]
    [Parity("field:guild-context")]
    [Parity("harness:direct-gateway-transport")]
    [Parity("harness:direct-http-transport")]
    [InlineData(InteractionTransport.Gateway)]
    [InlineData(InteractionTransport.Http)]
    public async Task ExecuteAsync_InstalledWithoutTheBot_GuildIsNullButItsReferenceIsNot(InteractionTransport transport)
    {
        await using var f = SeedFixture();

        var received = await ReceiveAsync<SlashCommandInteraction>(Slash(f, "game", f.Alice, userInstall: false), transport);

        Assert.Null(received.Guild);
        Assert.Equal(f.Guild.Id, received.GuildId);
        Assert.Equal(f.Guild.Id, received.GuildReference!.Id);
        Assert.IsType<GuildInteractionUser>(received.User);
    }

    // ----- every other request ----------------------------------------------------------------------------------------------------

    [Fact]
    [Parity("interaction:2/user")]
    [Parity("interaction:2/message")]
    [Parity("interaction:4")]
    [Parity("interaction:5")]
    [Parity("field:authorizing_integration_owners")]
    [Parity("field:app_permissions")]
    public async Task ExecuteAsync_OtherRequests_AreAuthorizedByTheGuildInstallation()
    {
        await using var f = SeedFixture();
        var interactions = f.Discord.Interactions;
        var target = f.Lobby.Message("hello", f.Bob);

        Interaction[] received =
        [
            await ReceiveAsync<UserCommandInteraction>(interactions.UserCommand("Inspect", f.Alice, f.Lobby.Id, f.Bob)),
            await ReceiveAsync<MessageCommandInteraction>(interactions.MessageCommand("Quote", f.Alice, target)),
            await ReceiveAsync<AutocompleteInteraction>(interactions.SlashCommand("game", f.Alice, f.Lobby.Id).Autocomplete("name", "ch")),
            await ReceiveAsync<ModalInteraction>(interactions.ModalSubmit("form", f.Alice, f.Lobby.Id).WithText("name", "x")),
        ];

        foreach (var interaction in received)
        {
            AssertOwners(interaction, f.Guild.Id, null);
            Assert.Equal((Permissions)EveryoneResponseBits, interaction.AppPermissions);
        }
    }

    [Fact]
    [Parity("interaction:3/button")]
    [Parity("field:authorizing_integration_owners")]
    [Parity("field:app_permissions")]
    public async Task Button_ClickedByAnotherUser_KeepsTheOwnersOfItsMessage()
    {
        await using var f = SeedFixture();

        var clicked = await ReceiveAsync<ButtonInteraction>(Click(f, f.Bob, await PanelAsync(f, userInstall: true)));

        AssertOwners(clicked, f.Guild.Id, f.Alice);
        Assert.Equal(f.Bob, clicked.User.Id);

        // Bob owns the guild: the value does not come from the user who clicks.
        Assert.Equal((Permissions)EveryoneResponseBits, clicked.AppPermissions);
    }

    [Fact]
    [Parity("interaction:3/button")]
    [Parity("field:authorizing_integration_owners")]
    public async Task Button_OnAMessageNoInteractionCreated_HasTheGuildInstallation()
    {
        // Hypothesis, to confirm (UR-135).
        await using var f = SeedFixture();
        var panel = f.Lobby.Message("Panel", f.Bot, options: new SeededMessageOptions { Components = [JoinRow()] });

        AssertOwners(await ReceiveAsync<ButtonInteraction>(f.Discord.Interactions.Button("join", f.Alice, panel)), f.Guild.Id, null);
    }

    [Fact]
    [Parity("interaction:5")]
    [Parity("field:authorizing_integration_owners")]
    [Parity("field:app_permissions")]
    public async Task ModalSubmit_DisplayedInTheGuild_IsAuthorizedLikeItsOpener()
    {
        await using var f = SeedFixture();
        var opened = await OpenModalAsync(f, userInstall: false);

        var submitted = await ReceiveAsync<ModalInteraction>(f.Discord.Interactions.ModalSubmit(opened).WithText("name", "Alice"));

        AssertOwners(submitted, f.Guild.Id, null);
        Assert.Equal((Permissions)EveryoneResponseBits, submitted.AppPermissions);
    }

    // ----- the bot joins, leaves, and the application is installed again ------------------------------------------------------------

    [Fact]
    [Parity("interaction:3/button")]
    [Parity("field:authorizing_integration_owners")]
    [Parity("field:app_permissions")]
    [Parity("field:channel")]
    public async Task Interactions_WhenTheBotJoinsThenLeaves_FollowTheInstallation()
    {
        await using var f = SeedFixture();
        var guildOnly = await PanelAsync(f, userInstall: false);
        var both = await PanelAsync(f, userInstall: true);

        // The bot is a member: the permissions are its own, in the partial channel too.
        f.Guild.Member(f.Bot);
        f.Guild.SetMemberRoles(f.Bot, [f.BotRole]);
        var joined = Materialize(f.Discord, Slash(f, "game", f.Alice, userInstall: false));
        Assert.Equal(Id(EveryonePermissions | BotRolePermissions), joined.GetProperty("app_permissions").GetString());
        Assert.Equal(
            Id(EveryonePermissions | BotRolePermissions),
            joined.GetProperty("channel").GetProperty("app_permissions").GetString()
        );

        // Its departure ends the installation, although it preceded the bot (hypothesis, UR-135).
        f.Guild.RemoveMember(f.Bot);
        await RefusedAsync(Slash(f, "game", f.Alice, userInstall: false));
        await RefusedAsync(Click(f, f.Alice, guildOnly));
        AssertOwners(await ReceiveAsync<ButtonInteraction>(Click(f, f.Alice, both)), null, f.Alice);
        var userOnly = await PanelAsync(f, userInstall: true);

        // A new installation gives the key back to the messages that had it, never to one that had not.
        f.Guild.InstallApplication();
        AssertOwners(await ReceiveAsync<ButtonInteraction>(Click(f, f.Alice, guildOnly)), f.Guild.Id, null);
        AssertOwners(await ReceiveAsync<ButtonInteraction>(Click(f, f.Alice, both)), f.Guild.Id, f.Alice);
        AssertOwners(await ReceiveAsync<ButtonInteraction>(Click(f, f.Alice, userOnly)), null, f.Alice);
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    [Parity("interaction:3/button")]
    [Parity("interaction:5")]
    public async Task ExecuteAsync_ApplicationNoLongerInstalled_EachRefusalNamesTheInstallation()
    {
        await using var f = SeedFixture();
        var panel = await PanelAsync(f, userInstall: false);
        var opened = await OpenModalAsync(f, userInstall: false);
        f.Guild.Member(f.Bot);
        f.Guild.RemoveMember(f.Bot);

        Assert.Equal(
            $"The channel {f.Lobby.Id} belongs to the guild {f.Guild.Id}, where the application is not installed: Discord only delivers this interaction to an "
                + "application the user installed. Seed the guild with the bot, add it with guild.Member(discord.ApplicationId), install the application with "
                + "guild.InstallApplication(), or call WithUserInstall() on the request.",
            await RefusedAsync(Slash(f, "game", f.Alice, userInstall: false))
        );
        Assert.Equal(
            $"The message {panel.Response!.Id} is in the guild {f.Guild.Id}, where the application is not installed, and no user installation authorized it: "
                + "Discord would not deliver this interaction.",
            await RefusedAsync(Click(f, f.Alice, panel))
        );
        Assert.Equal(
            $"The modal was displayed in the guild {f.Guild.Id}, where the application is no longer installed, and no user installation authorized the interaction "
                + "that opened it: Discord would not deliver this submission.",
            await RefusedAsync(f.Discord.Interactions.ModalSubmit(opened).WithText("name", "Alice"))
        );

        using var rest = f.Discord.CreateRestClient();
        await rest.CreateGlobalApplicationCommandAsync(
            f.Bot,
            new SlashCommandProperties("guild", "Guild installations only"),
            cancellationToken: Ct
        );
        Assert.Equal(
            $"The global slash command '/guild' cannot be used in the guild {f.Guild.Id}, where the application is not installed: its integration_types [0] do not "
                + "include USER_INSTALL (1).",
            await RefusedAsync(Slash(f, "guild", f.Alice, userInstall: true))
        );
    }
}
