using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// Interactions of an application the user installed (M2-13B; ADR 0007, amendment 07D): the installations and the context of each place, what
/// authorizes a component or a displayed modal, and what is left once the bot leaves the guild. The values the docs do not give are hypotheses
/// (UR-125).
/// </summary>
public sealed class UserInstallInteractionTests
{
    private const ulong InvokerPermissions = (1UL << 10) | (1UL << 11) | (1UL << 14);
    private const ulong ResponseBits = 442368;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// A guild of the bot, one without it, the bot's DM and a group DM. In both guilds alice only holds VIEW_CHANNEL, SEND_MESSAGES and
    /// EMBED_LINKS, and bob is the owner: what derives from alice, from bob and from a bot with a role of its own differs.
    /// </summary>
    private sealed record Fixture(
        FakeDiscord Discord,
        SeededGuild Home,
        ulong HomeChannel,
        SeededGuild Elsewhere,
        ulong ElsewhereChannel,
        ulong Dm,
        ulong Group,
        ulong Alice,
        ulong Bob
    ) : IAsyncDisposable
    {
        public ulong Channel(string place) =>
            place switch
            {
                "home" => HomeChannel,
                "elsewhere" => ElsewhereChannel,
                "dm" => Dm,
                _ => Group,
            };

        public ValueTask DisposeAsync() => Discord.DisposeAsync();
    }

    private static async Task<Fixture> SeedAsync()
    {
        var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");
        using var rest = discord.CreateRestClient();
        var home = discord.Seed.Guild("Home", ownerId: bob);
        var elsewhere = discord.Seed.Guild("Elsewhere", ownerId: bob);
        foreach (var guild in new[] { home, elsewhere })
        {
            guild.Member(alice);
            await rest.ModifyGuildRoleAsync(
                guild.Id,
                guild.Id,
                role => role.Permissions = (Permissions)InvokerPermissions,
                cancellationToken: Ct
            );
        }

        elsewhere.RemoveMember(discord.ApplicationId);
        return new Fixture(
            discord,
            home,
            home.TextChannel("general").Id,
            elsewhere,
            elsewhere.TextChannel("lobby").Id,
            discord.Seed.DMChannel(alice).Id,
            discord.Seed.GroupDMChannel([alice, bob], "Raid").Id,
            alice,
            bob
        );
    }

    private static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);

    private static JsonElement Materialize(FakeDiscord discord, InteractionRequest request)
    {
        var (_, payload) = discord.Interactions.Materialize(request, InteractionDelivery.Direct);
        using var document = JsonDocument.Parse(payload);
        return document.RootElement.Clone();
    }

    private static async Task<T> ReceiveAsync<T>(InteractionRequest request)
        where T : Interaction
    {
        T? received = null;
        await request.ExecuteAsync(
            i =>
            {
                received = Assert.IsType<T>(i);
                return Task.CompletedTask;
            },
            cancellationToken: Ct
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

    private static void AssertOwners(Interaction interaction, ulong? guildInstall, ulong? userInstall) =>
        AssertOwners(interaction.AuthorizingIntegrationOwners, guildInstall, userInstall);

    private static void AssertOwners(MessageInteractionMetadata metadata, ulong? guildInstall, ulong? userInstall) =>
        AssertOwners(metadata.AuthorizingIntegrationOwners, guildInstall, userInstall);

    private static void AssertOwners(IReadOnlyDictionary<ApplicationIntegrationType, ulong> owners, ulong? guildInstall, ulong? userInstall)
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

        Assert.Equal(expected, owners.ToDictionary());
    }

    private static Task<InteractionResult> PanelAsync(Fixture f, ulong user, string place, bool userInstall, MessageFlags? flags = null)
    {
        var request = f.Discord.Interactions.SlashCommand("panel", user, f.Channel(place));
        if (userInstall)
        {
            request.WithUserInstall();
        }

        return request.ExecuteAsync(
            i =>
                i.SendResponseAsync(
                    InteractionCallback.Message(
                        new InteractionMessageProperties
                        {
                            Content = "Panel",
                            Components = [new ActionRowProperties([new ButtonProperties("join", "Join", ButtonStyle.Primary)])],
                            Flags = flags,
                        }
                    ),
                    cancellationToken: Ct
                ),
            cancellationToken: Ct
        );
    }

    private static Task<InteractionResult> OpenModalAsync(Fixture f, string place, bool userInstall)
    {
        var request = f.Discord.Interactions.SlashCommand("form", f.Alice, f.Channel(place));
        if (userInstall)
        {
            request.WithUserInstall();
        }

        return request.ExecuteAsync(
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
    }

    // ----- place ------------------------------------------------------------------------------------------------------------------

    [Theory]
    [Parity("interaction:2/chat_input")]
    [Parity("field:authorizing_integration_owners")]
    [Parity("field:dm-context")]
    [Parity("field:app_permissions")]
    [InlineData("home", false, 0, true, false, InvokerPermissions)]
    [InlineData("home", true, 0, true, true, InvokerPermissions)]
    [InlineData("elsewhere", true, 0, false, true, 1UL << 14)]
    [InlineData("dm", false, 1, true, false, 442368UL)]
    [InlineData("dm", true, 1, true, true, 442368UL)]
    [InlineData("group", true, 2, false, true, 180224UL)]
    public async Task ExecuteAsync_EachPlace_WritesItsContextOwnersAndPermissions(
        string place,
        bool userInstall,
        int context,
        bool guildKey,
        bool userKey,
        ulong appPermissions
    )
    {
        await using var f = await SeedAsync();
        SlashCommandRequest Request()
        {
            var request = f.Discord.Interactions.SlashCommand("game", f.Alice, f.Channel(place));
            return userInstall ? request.WithUserInstall() : request;
        }

        var payload = Materialize(f.Discord, Request());
        var received = await ReceiveAsync<SlashCommandInteraction>(Request());

        var expected = new Dictionary<string, string>();
        if (guildKey)
        {
            expected.Add("0", place == "home" ? Id(f.Home.Id) : "0");
        }

        if (userKey)
        {
            expected.Add("1", Id(f.Alice));
        }

        Assert.Equal(
            expected,
            payload.GetProperty("authorizing_integration_owners").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!)
        );
        Assert.Equal(context, payload.GetProperty("context").GetInt32());
        Assert.Equal(Id(appPermissions), payload.GetProperty("app_permissions").GetString());

        AssertOwners(received, guildKey ? (place == "home" ? f.Home.Id : 0) : null, userKey ? f.Alice : null);
        Assert.Equal((InteractionContextType)context, received.Context);
        Assert.Equal((Permissions)appPermissions, received.AppPermissions);
        Assert.Equal(f.Alice, received.User.Id);
        Assert.Equal(place == "home", received.Guild is not null);
        Assert.Equal(place is "home" or "elsewhere", received.User is GuildInteractionUser);
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    [Parity("field:guild-context")]
    [Parity("field:channel")]
    public async Task Materialize_GuildWithoutTheBot_WritesTheGuildFieldsAndTheMember()
    {
        await using var f = await SeedAsync();

        var payload = Materialize(f.Discord, f.Discord.Interactions.SlashCommand("game", f.Alice, f.ElsewhereChannel).WithUserInstall());

        Assert.Equal(Id(f.Elsewhere.Id), payload.GetProperty("guild_id").GetString());
        Assert.Equal(Id(f.Elsewhere.Id), payload.GetProperty("guild").GetProperty("id").GetString());
        Assert.Equal("en-US", payload.GetProperty("guild_locale").GetString());
        Assert.Equal(Id(f.Alice), payload.GetProperty("member").GetProperty("user").GetProperty("id").GetString());
        Assert.Equal(Id(InvokerPermissions), payload.GetProperty("member").GetProperty("permissions").GetString());
        Assert.False(payload.TryGetProperty("user", out _));
        AssertPartialChannelWithoutTheBot(payload.GetProperty("channel"));
    }

    // A partial channel has the bot user's permissions, so none where it is not a member (change-log.mdx, 2026-07-16).
    private static void AssertPartialChannelWithoutTheBot(JsonElement channel)
    {
        Assert.Equal(Id(InvokerPermissions), channel.GetProperty("permissions").GetString());
        Assert.False(channel.TryGetProperty("app_permissions", out _));
    }

    private static JsonElement ResolvedChannel(JsonElement payload, ulong channel) =>
        payload.GetProperty("data").GetProperty("resolved").GetProperty("channels").GetProperty(Id(channel));

    [Fact]
    [Parity("field:resolved")]
    [Parity("field:channel")]
    [Parity("option:7")]
    [Parity("interaction:3/channel_select")]
    [Parity("interaction:5")]
    public async Task Materialize_ChannelChosenInAGuildWithoutTheBot_HasNoAppPermissions()
    {
        await using var f = await SeedAsync();
        var interactions = f.Discord.Interactions;
        var panel = await interactions
            .SlashCommand("panel", f.Alice, f.ElsewhereChannel)
            .WithUserInstall()
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.Message(
                            new InteractionMessageProperties { Content = "Panel", Components = [new ChannelMenuProperties("where")] }
                        ),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );

        InteractionRequest[] requests =
        [
            interactions.SlashCommand("game", f.Alice, f.ElsewhereChannel).WithChannel("where", f.ElsewhereChannel).WithUserInstall(),
            interactions.ChannelMenu("where", f.Alice, panel.Response!.Id, f.ElsewhereChannel),
            interactions.ModalSubmit("form", f.Alice, f.ElsewhereChannel).WithUserInstall().WithChannels("where", f.ElsewhereChannel),
        ];

        foreach (var request in requests)
        {
            var payload = Materialize(f.Discord, request);
            AssertPartialChannelWithoutTheBot(ResolvedChannel(payload, f.ElsewhereChannel));
            AssertPartialChannelWithoutTheBot(payload.GetProperty("channel"));
            Assert.Equal(Id(1UL << 14), payload.GetProperty("app_permissions").GetString());
        }
    }

    [Fact]
    [Parity("field:resolved")]
    [Parity("field:channel")]
    [Parity("field:app_permissions")]
    public async Task Materialize_UserInstallOnlyCommandInAGuildOfTheBot_PartialChannelsHaveTheBotsPermissions()
    {
        // The root follows the installations, a partial channel the bot user: the literal reading of channel.mdx (hypothesis, UR-135).
        await using var f = await SeedAsync();
        using var rest = f.Discord.CreateRestClient();
        var badge = f.Home.Role("bot");
        await rest.ModifyGuildRoleAsync(f.Home.Id, badge, role => role.Permissions = Permissions.ManageMessages, cancellationToken: Ct);
        f.Home.SetMemberRoles(f.Discord.ApplicationId, [badge]);
        await rest.CreateGlobalApplicationCommandAsync(
            f.Discord.ApplicationId,
            new SlashCommandProperties("mine", "Mine")
            {
                IntegrationTypes = [ApplicationIntegrationType.UserInstall],
                Options = [new ApplicationCommandOptionProperties(ApplicationCommandOptionType.Channel, "where", "Where")],
            },
            cancellationToken: Ct
        );

        var payload = Materialize(
            f.Discord,
            f.Discord.Interactions.SlashCommand("mine", f.Alice, f.HomeChannel).WithChannel("where", f.HomeChannel).WithUserInstall()
        );

        Assert.Equal(Id(1UL << 14), payload.GetProperty("app_permissions").GetString());
        foreach (var channel in new[] { payload.GetProperty("channel"), ResolvedChannel(payload, f.HomeChannel) })
        {
            Assert.Equal(Id(InvokerPermissions), channel.GetProperty("permissions").GetString());
            Assert.Equal(Id(InvokerPermissions | (ulong)Permissions.ManageMessages), channel.GetProperty("app_permissions").GetString());
        }
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    [Parity("field:dm-context")]
    [Parity("field:channel")]
    [Parity("option:7")]
    public async Task ExecuteAsync_GroupDM_SendsTheUserAndThePartialGroupChannel()
    {
        await using var f = await SeedAsync();
        SlashCommandRequest Request() =>
            f.Discord.Interactions.SlashCommand("game", f.Alice, f.Group).WithChannel("where", f.Group).WithUserInstall();

        var payload = Materialize(f.Discord, Request());
        var received = await ReceiveAsync<SlashCommandInteraction>(Request());

        foreach (var absent in new[] { "member", "guild", "guild_id", "guild_locale" })
        {
            Assert.False(payload.TryGetProperty(absent, out _), absent);
        }

        Assert.Equal(Id(f.Alice), payload.GetProperty("user").GetProperty("id").GetString());
        var partial = payload.GetProperty("channel");
        Assert.Equal(3, partial.GetProperty("type").GetInt32());
        Assert.Equal(Id(f.Discord.ApplicationId), partial.GetProperty("owner_id").GetString());
        Assert.False(partial.TryGetProperty("permissions", out _));
        Assert.False(partial.TryGetProperty("app_permissions", out _));
        Assert.True(partial.TryGetProperty("managed", out _));

        // A resolved channel only has the fields the docs list (receiving-and-responding.mdx, « Resolved Data Structure », note **).
        var resolved = payload.GetProperty("data").GetProperty("resolved").GetProperty("channels").GetProperty(Id(f.Group));
        Assert.Equal("Raid", resolved.GetProperty("name").GetString());
        foreach (var absent in new[] { "recipients", "icon", "owner_id", "application_id", "managed" })
        {
            Assert.False(resolved.TryGetProperty(absent, out _), absent);
        }

        var channel = Assert.IsType<GroupDMChannel>(received.Channel);
        Assert.Equal("Raid", channel.Name);
        Assert.Equal(f.Discord.ApplicationId, channel.OwnerId);
        Assert.Equal([f.Alice, f.Bob], channel.Users.Keys.Order());
    }

    [Fact]
    [Parity("interaction:2/user")]
    [Parity("interaction:2/message")]
    [Parity("interaction:4")]
    [Parity("interaction:5")]
    [Parity("field:authorizing_integration_owners")]
    public async Task WithUserInstall_OtherRequests_AreAuthorizedByTheUserInAGuildWithoutTheBot()
    {
        await using var f = await SeedAsync();
        using var rest = f.Discord.CreateRestClient();
        f.Elsewhere.Member(f.Discord.ApplicationId);
        var target = await rest.SendMessageAsync(f.ElsewhereChannel, "hello", cancellationToken: Ct);
        f.Elsewhere.RemoveMember(f.Discord.ApplicationId);
        var interactions = f.Discord.Interactions;
        var slash = interactions.SlashCommand("game", f.Alice, f.ElsewhereChannel).WithUserInstall();

        AssertOwners(
            await ReceiveAsync<UserCommandInteraction>(
                interactions.UserCommand("Inspect", f.Alice, f.ElsewhereChannel, f.Bob).WithUserInstall()
            ),
            null,
            f.Alice
        );
        AssertOwners(
            await ReceiveAsync<MessageCommandInteraction>(interactions.MessageCommand("Quote", f.Alice, target.Id).WithUserInstall()),
            null,
            f.Alice
        );
        AssertOwners(await ReceiveAsync<AutocompleteInteraction>(slash.Autocomplete("name", "ch")), null, f.Alice);
        AssertOwners(
            await ReceiveAsync<ModalInteraction>(
                interactions.ModalSubmit("form", f.Alice, f.ElsewhereChannel).WithUserInstall().WithText("name", "x")
            ),
            null,
            f.Alice
        );

        // Set on the autocompletion itself, it does not change the command it was described from.
        var plain = interactions.SlashCommand("game", f.Alice, f.ElsewhereChannel);
        AssertOwners(await ReceiveAsync<AutocompleteInteraction>(plain.Autocomplete("name", "ch").WithUserInstall()), null, f.Alice);
        await RefusedAsync(plain);
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_PlaceWithoutInstallation_IsRefusedAndSaysHowToFixTheRequest()
    {
        await using var f = await SeedAsync();

        var guild = await RefusedAsync(f.Discord.Interactions.SlashCommand("game", f.Alice, f.ElsewhereChannel));
        var group = await RefusedAsync(f.Discord.Interactions.SlashCommand("game", f.Alice, f.Group));

        Assert.Equal(
            $"The channel {f.ElsewhereChannel} belongs to the guild {f.Elsewhere.Id}, where the application is not installed: Discord only delivers this interaction "
                + "to an application the user installed. Seed the guild with the bot, add it with guild.Member(discord.ApplicationId), install the application with "
                + "guild.InstallApplication(), or call WithUserInstall() on the request.",
            guild
        );
        Assert.Equal(
            $"The channel {f.Group} is a group DM: only an application the user installed receives interactions there. Call WithUserInstall() on the request.",
            group
        );
    }

    [Fact]
    [Parity("interaction:3/button")]
    [Parity("interaction:5")]
    public async Task WithUserInstall_ComponentOrDisplayedModal_ThrowsAtTheCall()
    {
        await using var f = await SeedAsync();
        var panel = await PanelAsync(f, f.Alice, "home", userInstall: false);
        var opened = await OpenModalAsync(f, "home", userInstall: false);

        var button = Assert.Throws<InvalidOperationException>(() =>
            f.Discord.Interactions.Button("join", f.Bob, panel.Response!.Id).WithUserInstall()
        );
        var modal = Assert.Throws<InvalidOperationException>(() => f.Discord.Interactions.ModalSubmit(opened).WithUserInstall());

        Assert.StartsWith(
            "A component interaction is authorized by the installation of its message",
            button.Message,
            StringComparison.Ordinal
        );
        Assert.StartsWith(
            "The submission of a displayed modal is authorized like the interaction that opened it",
            modal.Message,
            StringComparison.Ordinal
        );
    }

    // ----- components and modals --------------------------------------------------------------------------------------------------

    [Fact]
    [Parity("interaction:3/button")]
    [Parity("field:authorizing_integration_owners")]
    [Parity("field:app_permissions")]
    public async Task Button_ClickedByAnotherUserOnAUserInstalledResponse_KeepsTheOwnersAndTheClickersPermissions()
    {
        await using var f = await SeedAsync();
        var panel = await PanelAsync(f, f.Alice, "elsewhere", userInstall: true);

        var clicked = await ReceiveAsync<ButtonInteraction>(f.Discord.Interactions.Button("join", f.Bob, panel.Response!.Id));

        AssertOwners(clicked, null, f.Alice);
        Assert.Equal(f.Bob, clicked.User.Id);

        // The owner of the guild clicks: the four bits, where alice, who authorizes, only has EMBED_LINKS (hypothesis, UR-125).
        Assert.Equal((Permissions)ResponseBits, clicked.AppPermissions);
        Assert.Null(clicked.Guild);
    }

    [Theory]
    [Parity("interaction:3/button")]
    [Parity("field:authorizing_integration_owners")]
    [Parity("field:dm-context")]
    [InlineData("group", 2)]
    [InlineData("dm", 1)]
    public async Task Button_InAPrivateChannel_KeepsTheOwnersOfItsMessage(string place, int context)
    {
        await using var f = await SeedAsync();
        var panel = await PanelAsync(f, f.Alice, place, userInstall: true);

        var clicked = await ReceiveAsync<ButtonInteraction>(f.Discord.Interactions.Button("join", f.Alice, panel.Response!.Id));

        AssertOwners(clicked, place == "dm" ? 0 : null, f.Alice);
        Assert.Equal((InteractionContextType)context, clicked.Context);
    }

    [Fact]
    [Parity("interaction:3/button")]
    [Parity("rule:ephemeral")]
    public async Task Button_OnAnEphemeralUserInstalledResponse_IsStillReservedToItsUser()
    {
        await using var f = await SeedAsync();
        var panel = await PanelAsync(f, f.Alice, "elsewhere", userInstall: true, MessageFlags.Ephemeral);

        AssertOwners(
            await ReceiveAsync<ButtonInteraction>(f.Discord.Interactions.Button("join", f.Alice, panel.Response!.Id)),
            null,
            f.Alice
        );
        Assert.Contains(
            "ephemeral",
            await RefusedAsync(f.Discord.Interactions.Button("join", f.Bob, panel.Response!.Id)),
            StringComparison.Ordinal
        );
    }

    [Fact]
    [Parity("interaction:3/button")]
    [Parity("field:authorizing_integration_owners")]
    public async Task Button_OnAMessageNoInteractionCreated_HasTheGuildInstallationOfItsChannel()
    {
        await using var f = await SeedAsync();
        using var rest = f.Discord.CreateRestClient();
        var properties = new MessageProperties
        {
            Content = "Panel",
            Components = [new ActionRowProperties([new ButtonProperties("join", "Join", ButtonStyle.Primary)])],
        };
        var inGuild = await rest.SendMessageAsync(f.HomeChannel, properties, cancellationToken: Ct);
        var inDm = await rest.SendMessageAsync(f.Dm, properties, cancellationToken: Ct);
        var inGroup = await rest.SendMessageAsync(f.Group, properties, cancellationToken: Ct);

        AssertOwners(await ReceiveAsync<ButtonInteraction>(f.Discord.Interactions.Button("join", f.Alice, inGuild.Id)), f.Home.Id, null);
        AssertOwners(await ReceiveAsync<ButtonInteraction>(f.Discord.Interactions.Button("join", f.Alice, inDm.Id)), 0, null);
        Assert.Equal(
            $"The message {inGroup.Id} is in a group DM, and no user installation authorized it: Discord would not deliver this interaction.",
            await RefusedAsync(f.Discord.Interactions.Button("join", f.Alice, inGroup.Id))
        );
    }

    [Fact]
    [Parity("interaction:5")]
    [Parity("field:authorizing_integration_owners")]
    public async Task ModalSubmit_DisplayedInAGuildWithoutTheBot_IsAuthorizedLikeItsOpener()
    {
        await using var f = await SeedAsync();
        var opened = await OpenModalAsync(f, "elsewhere", userInstall: true);

        var submitted = await ReceiveAsync<ModalInteraction>(f.Discord.Interactions.ModalSubmit(opened).WithText("name", "Alice"));

        AssertOwners(submitted, null, f.Alice);
        Assert.Equal(InteractionContextType.Guild, submitted.Context);
        Assert.Equal((Permissions)(1UL << 14), submitted.AppPermissions);
        Assert.Null(submitted.Guild);
    }

    // ----- the bot leaves the guild between the two gestures ----------------------------------------------------------------------

    [Fact]
    [Parity("interaction:3/button")]
    [Parity("field:authorizing_integration_owners")]
    [Parity("field:app_permissions")]
    public async Task Button_AfterTheBotLeftTheGuild_KeepsTheUserInstallationAlone()
    {
        await using var f = await SeedAsync();
        var panel = await PanelAsync(f, f.Alice, "home", userInstall: true);
        AssertOwners(
            await ReceiveAsync<ButtonInteraction>(f.Discord.Interactions.Button("join", f.Bob, panel.Response!.Id)),
            f.Home.Id,
            f.Alice
        );

        f.Home.RemoveMember(f.Discord.ApplicationId);
        var clicked = await ReceiveAsync<ButtonInteraction>(f.Discord.Interactions.Button("join", f.Bob, panel.Response!.Id));

        AssertOwners(clicked, null, f.Alice);
        Assert.Equal((Permissions)ResponseBits, clicked.AppPermissions);
        Assert.Null(clicked.Guild);

        // The message keeps what its interaction had: the key comes back with the bot.
        f.Home.Member(f.Discord.ApplicationId);
        AssertOwners(
            await ReceiveAsync<ButtonInteraction>(f.Discord.Interactions.Button("join", f.Bob, panel.Response!.Id)),
            f.Home.Id,
            f.Alice
        );
    }

    [Fact]
    [Parity("interaction:3/button")]
    public async Task Button_GuildInstalledMessageAfterTheBotLeft_IsRefused()
    {
        await using var f = await SeedAsync();
        var panel = await PanelAsync(f, f.Alice, "home", userInstall: false);
        f.Home.RemoveMember(f.Discord.ApplicationId);

        Assert.Equal(
            $"The message {panel.Response!.Id} is in the guild {f.Home.Id}, where the application is not installed, and no user installation authorized it: "
                + "Discord would not deliver this interaction.",
            await RefusedAsync(f.Discord.Interactions.Button("join", f.Alice, panel.Response.Id))
        );
    }

    [Fact]
    [Parity("interaction:3/button")]
    [Parity("field:authorizing_integration_owners")]
    public async Task Button_BotJoinsAfterAUserInstalledResponse_DoesNotGainTheGuildKey()
    {
        // Hypothesis, to confirm (UR-125).
        await using var f = await SeedAsync();
        var panel = await PanelAsync(f, f.Alice, "elsewhere", userInstall: true);
        f.Elsewhere.Member(f.Discord.ApplicationId);

        AssertOwners(
            await ReceiveAsync<ButtonInteraction>(f.Discord.Interactions.Button("join", f.Bob, panel.Response!.Id)),
            null,
            f.Alice
        );
    }

    [Fact]
    [Parity("interaction:5")]
    [Parity("field:authorizing_integration_owners")]
    public async Task ModalSubmit_AfterTheBotLeftTheGuild_KeepsTheUserInstallationAlone()
    {
        await using var f = await SeedAsync();
        var opened = await OpenModalAsync(f, "home", userInstall: true);
        f.Home.RemoveMember(f.Discord.ApplicationId);

        var submitted = await ReceiveAsync<ModalInteraction>(f.Discord.Interactions.ModalSubmit(opened).WithText("name", "Alice"));

        AssertOwners(submitted, null, f.Alice);
        Assert.Null(submitted.Guild);
    }

    [Fact]
    [Parity("interaction:5")]
    public async Task ModalSubmit_GuildInstalledOpenerAfterTheBotLeft_IsRefused()
    {
        await using var f = await SeedAsync();
        var opened = await OpenModalAsync(f, "home", userInstall: false);
        f.Home.RemoveMember(f.Discord.ApplicationId);

        Assert.Equal(
            $"The modal was displayed in the guild {f.Home.Id}, where the application is no longer installed, and no user installation authorized the interaction "
                + "that opened it: Discord would not deliver this submission.",
            await RefusedAsync(f.Discord.Interactions.ModalSubmit(opened).WithText("name", "Alice"))
        );
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}")]
    [Parity("rule:ephemeral")]
    public async Task EphemeralResponse_InAGroupDMTheBotLeaves_IsRemovedWithTheGroup()
    {
        await using var f = await SeedAsync();
        using var rest = f.Discord.CreateRestClient();
        var secret = await PanelAsync(f, f.Alice, "group", userInstall: true, MessageFlags.Ephemeral);
        var elsewhere = await PanelAsync(f, f.Alice, "dm", userInstall: true, MessageFlags.Ephemeral);

        await rest.DeleteChannelAsync(f.Group, cancellationToken: Ct);

        Assert.NotNull(secret.Response);
        Assert.Null(f.Discord.Interactions.GetResult(secret.InteractionId).Response);
        Assert.NotNull(f.Discord.Interactions.GetResult(elsewhere.InteractionId).Response);
    }

    // ----- what the messages keep -------------------------------------------------------------------------------------------------

    [Fact]
    [Parity("field:authorizing_integration_owners")]
    public async Task Response_MessageOfAnInteraction_KeepsTheOwnersOfItsInteractionAndOfTheModalOpener()
    {
        await using var f = await SeedAsync();
        var panel = await PanelAsync(f, f.Alice, "elsewhere", userInstall: true);
        var opened = await OpenModalAsync(f, "home", userInstall: true);
        f.Home.RemoveMember(f.Discord.ApplicationId);
        var submitted = await f
            .Discord.Interactions.ModalSubmit(opened)
            .WithText("name", "Alice")
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("thanks"), cancellationToken: Ct), cancellationToken: Ct);

        var userOnly = f.Discord.State.GetInteractionOutcome(panel.InteractionId)!.Response!.Interaction!.Metadata;
        var narrowed = f.Discord.State.GetInteractionOutcome(submitted.InteractionId)!.Response!.Interaction!.Metadata;

        Assert.Equal(new InteractionOwners(null, f.Alice), userOnly.Owners);
        Assert.Equal(new InteractionOwners(null, f.Alice), narrowed.Owners);
        Assert.Equal(new InteractionOwners(f.Home.Id, f.Alice), narrowed.Triggering!.Owners);

        // The message shows the same keys, those of the opener included.
        var shown = submitted.Response!.InteractionMetadata!;
        AssertOwners(shown, null, f.Alice);
        AssertOwners(shown.TriggeringInteractionMetadata!, f.Home.Id, f.Alice);
    }

    [Theory]
    [Parity("field:authorizing_integration_owners")]
    [Parity("GET /webhooks/{webhook_id}/{webhook_token}/messages/@original")]
    [Parity("POST /webhooks/{webhook_id}/{webhook_token}")]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    [Parity("MESSAGE_CREATE")]
    [InlineData("home", false, true, false)]
    [InlineData("home", true, true, true)]
    [InlineData("dm", true, true, true)]
    [InlineData("group", true, false, true)]
    public async Task MessageOfAnInteraction_OnEveryPath_ShowsTheKeysOfItsInteraction(
        string place,
        bool userInstall,
        bool guildKey,
        bool userKey
    )
    {
        await using var f = await SeedAsync();
        using var rest = f.Discord.CreateRestClient();
        using var client = f.Discord.CreateGatewayClient(
            new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.DirectMessages }
        );
        var dispatched = new ConcurrentQueue<Message>();
        client.MessageCreate += message =>
        {
            dispatched.Enqueue(message);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await f.Discord.Gateway.WaitForReadyAsync(client, Ct);
        var request = f.Discord.Interactions.SlashCommand("game", f.Alice, f.Channel(place));
        if (userInstall)
        {
            request.WithUserInstall();
        }

        RestMessage? original = null;
        RestMessage? followup = null;
        await request.ExecuteAsync(
            async i =>
            {
                await i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
                original = await i.GetResponseAsync(cancellationToken: Ct);
                followup = await i.SendFollowupMessageAsync("again", cancellationToken: Ct);
            },
            cancellationToken: Ct
        );
        var read = await rest.GetMessageAsync(f.Channel(place), original!.Id, cancellationToken: Ct);
        await f.Discord.Gateway.FlushAsync(Ct);

        ulong? guildOwner = guildKey ? (place == "home" ? f.Home.Id : 0) : null;
        ulong? userOwner = userKey ? f.Alice : null;
        Assert.Equal([original.Id, followup!.Id], dispatched.Select(m => m.Id));
        foreach (var message in new[] { original, followup, read }.Concat(dispatched))
        {
            AssertOwners(message.InteractionMetadata!, guildOwner, userOwner);
        }
    }

    [Fact]
    [Parity("field:authorizing_integration_owners")]
    [Parity("GET /webhooks/{webhook_id}/{webhook_token}/messages/@original")]
    public async Task MessageOfAnInteraction_InAGuildWithoutTheBot_ShowsTheUserInstallationThroughTheToken()
    {
        await using var f = await SeedAsync();
        RestMessage? original = null;

        await f
            .Discord.Interactions.SlashCommand("game", f.Alice, f.ElsewhereChannel)
            .WithUserInstall()
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
                    original = await i.GetResponseAsync(cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        AssertOwners(original!.InteractionMetadata!, null, f.Alice);
    }
}
