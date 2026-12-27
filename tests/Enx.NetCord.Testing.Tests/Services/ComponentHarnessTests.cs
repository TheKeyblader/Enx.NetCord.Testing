using Enx.NetCord.Testing.Services;
using Enx.NetCord.Testing.Tests.Interactions;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using NetCord.Services;
using NetCord.Services.ApplicationCommands;
using NetCord.Services.ComponentInteractions;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Services;

/// <summary>
/// The NetCord.Services harness for component interactions and modals (M2-09, ADR 0008, § 5): <c>AddComponentInteractions</c> adds a NetCord
/// <see cref="ComponentInteractionService{TContext}"/>; <c>bot.ExecuteAsync</c> routes a click, a choice or a modal submission to the service whose
/// context takes it, which finds its handler by the custom ID.
/// </summary>
public sealed class ComponentHarnessTests
{
    private const string GlobalCommands = "PUT /applications/{application_id}/commands";
    private const string Callback = "POST /interactions/{interaction_id}/{interaction_token}/callback";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Disposing the fixture disposes its fake.
    private sealed record Fixture(FakeDiscord Discord, SeededGuild Guild, ulong General, ulong Alice) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Discord.DisposeAsync();
    }

    private static Fixture Seed()
    {
        var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        return new Fixture(discord, guild, guild.TextChannel("general").Id, guild.Member("alice"));
    }

    private static ActionRowProperties Row(params IActionRowComponentProperties[] components) => new(components);

    private static Task<ulong> ButtonsAsync(Fixture fixture, params string[] customIds) =>
        ComponentInteractionTests.PanelAsync(
            fixture.Discord,
            fixture.Alice,
            fixture.General,
            Row([.. customIds.Select(id => new ButtonProperties(id, id, ButtonStyle.Primary))])
        );

    private static ComponentInteractionService<TContext> Service<TContext, TModule>()
        where TContext : IComponentInteractionContext
        where TModule : ComponentInteractionModule<TContext>
    {
        var service = new ComponentInteractionService<TContext>();
        service.AddModule<TModule>();
        return service;
    }

    private static ComponentInteractionService<ButtonInteractionContext> Buttons() => Service<ButtonInteractionContext, ButtonModule>();

    private static ComponentInteractionService<ModalInteractionContext> Modals() => Service<ModalInteractionContext, ModalModule>();

    // One harness with a service per menu, a button service and a modal service: no two of them take the same interactions.
    private static Task<FakeDiscordServices> EveryComponentAsync(FakeDiscord discord) =>
        discord
            .Services()
            .AddComponentInteractions(Buttons())
            .AddComponentInteractions(Modals())
            .AddComponentInteractions(Service<StringMenuInteractionContext, StringMenuModule>())
            .AddComponentInteractions(Service<UserMenuInteractionContext, UserMenuModule>())
            .AddComponentInteractions(Service<RoleMenuInteractionContext, RoleMenuModule>())
            .AddComponentInteractions(Service<MentionableMenuInteractionContext, MentionableMenuModule>())
            .AddComponentInteractions(Service<ChannelMenuInteractionContext, ChannelMenuModule>())
            .BuildAsync(Ct);

    [Fact]
    [Parity("services:component-interactions")]
    [Parity("services:routing")]
    public async Task ExecuteAsync_ButtonOfAPanelTheHarnessSent_RunsTheButtonModuleThroughTheRestCallback()
    {
        await using var fixture = Seed();
        var (discord, general, alice) = (fixture.Discord, fixture.General, fixture.Alice);
        var commands = new ApplicationCommandService<SlashCommandContext>();
        commands.AddModule<PanelCommandModule>();
        await using var bot = await discord.Services().AddApplicationCommands(commands).AddComponentInteractions(Buttons()).BuildAsync(Ct);
        var panel = await bot.ExecuteAsync(discord.Interactions.SlashCommand("panel", alice, general), Ct);

        var result = await bot.ExecuteAsync(discord.Interactions.Button("confirm", alice, panel.Interaction.Response!.Id), Ct);

        Assert.IsNotAssignableFrom<IFailResult>(result.Execution);
        Assert.Equal($"confirmed by alice on {panel.Interaction.Response.Id}", result.Interaction.Response!.Content);
        Assert.Equal(InteractionCallbackType.Message, result.Interaction.Callback!.Type);
        Assert.Equal(InteractionCallbackEntry.Rest, result.Interaction.Callback.Entry);
        Assert.Equal([GlobalCommands, Callback, Callback], discord.Recorded.Requests.Select(r => $"{r.Method} {r.RouteTemplate}"));
    }

    [Fact]
    [Parity("services:modals")]
    [Parity("services:component-interactions")]
    public async Task ExecuteAsync_ButtonOpensAModal_ModalSubmitRunsTheModalModule()
    {
        await using var fixture = Seed();
        var discord = fixture.Discord;
        var panel = await ButtonsAsync(fixture, "feedback");
        await using var bot = await discord
            .Services()
            .AddComponentInteractions(Buttons())
            .AddComponentInteractions(Modals())
            .BuildAsync(Ct);

        var opened = await bot.ExecuteAsync(discord.Interactions.Button("feedback", fixture.Alice, panel), Ct);
        var submitted = await bot.ExecuteAsync(discord.Interactions.ModalSubmit(opened.Interaction).WithText("comment", "great bot"), Ct);

        Assert.Equal(InteractionCallbackType.Modal, opened.Interaction.Callback!.Type);
        Assert.Equal("feedback", opened.Interaction.Modal!.CustomId);
        Assert.IsNotAssignableFrom<IFailResult>(submitted.Execution);
        Assert.Equal("thanks alice: great bot", submitted.Interaction.Response!.Content);
    }

    [Fact]
    [Parity("services:modals")]
    public async Task ExecuteAsync_ModalNamedByTheRequest_RunsTheModalModule()
    {
        await using var fixture = Seed();
        var (discord, general, alice) = (fixture.Discord, fixture.General, fixture.Alice);
        await using var bot = await discord.Services().AddComponentInteractions(Modals()).BuildAsync(Ct);

        var result = await bot.ExecuteAsync(discord.Interactions.ModalSubmit("feedback", alice, general).WithText("comment", "ok"), Ct);

        Assert.Equal("thanks alice: ok", result.Interaction.Response!.Content);
    }

    [Fact]
    [Parity("services:component-interactions")]
    public async Task ExecuteAsync_CustomIdWithAParameter_PassesTheParsedParameterToTheModule()
    {
        await using var fixture = Seed();
        var panel = await ButtonsAsync(fixture, "vote:2");
        await using var bot = await fixture.Discord.Services().AddComponentInteractions(Buttons()).BuildAsync(Ct);

        var result = await bot.ExecuteAsync(fixture.Discord.Interactions.Button("vote:2", fixture.Alice, panel), Ct);

        Assert.Equal("vote 2", result.Interaction.Response!.Content);
    }

    [Fact]
    [Parity("services:execution-result")]
    public async Task ExecuteAsync_ParameterThatDoesNotParse_ReturnsTheFailResultAndSendsNothing()
    {
        await using var fixture = Seed();
        var panel = await ButtonsAsync(fixture, "vote:abc");
        await using var bot = await fixture.Discord.Services().AddComponentInteractions(Buttons()).BuildAsync(Ct);

        var result = await bot.ExecuteAsync(fixture.Discord.Interactions.Button("vote:abc", fixture.Alice, panel), Ct);

        Assert.IsAssignableFrom<IFailResult>(result.Execution);
        Assert.IsNotAssignableFrom<IExceptionResult>(result.Execution);
        Assert.Null(result.Interaction.Callback);
    }

    [Fact]
    [Parity("services:component-interactions")]
    public async Task ExecuteAsync_ButtonModuleUpdatesItsMessage_TheMessageIsEdited()
    {
        await using var fixture = Seed();
        var panel = await ButtonsAsync(fixture, "close");
        await using var bot = await fixture.Discord.Services().AddComponentInteractions(Buttons()).BuildAsync(Ct);

        var result = await bot.ExecuteAsync(fixture.Discord.Interactions.Button("close", fixture.Alice, panel), Ct);

        Assert.Equal(InteractionCallbackType.ModifyMessage, result.Interaction.Callback!.Type);
        Assert.Equal(panel, result.Interaction.Response!.Id);
        Assert.Equal("Closed", result.Interaction.Response.Content);
    }

    [Fact]
    [Parity("services:component-interactions")]
    public async Task ExecuteAsync_ButtonModuleUsesContextClientRest_ReachesTheFake()
    {
        await using var fixture = Seed();
        var panel = await ButtonsAsync(fixture, "channel");
        await using var bot = await fixture.Discord.Services().AddComponentInteractions(Buttons()).BuildAsync(Ct);

        var result = await bot.ExecuteAsync(fixture.Discord.Interactions.Button("channel", fixture.Alice, panel), Ct);

        Assert.Equal("#general", result.Interaction.Response!.Content);
        fixture.Discord.Recorded.ShouldHaveRequestedOnce("GET /channels/{channel_id}", r => r.Path == $"/channels/{fixture.General}");
    }

    [Fact]
    [Parity("services:component-interactions")]
    public async Task ExecuteAsync_StringMenu_RunsTheStringMenuModuleWithTheSelectedValues()
    {
        await using var fixture = Seed();
        var discord = fixture.Discord;
        var panel = await ComponentInteractionTests.PanelAsync(
            discord,
            fixture.Alice,
            fixture.General,
            new StringMenuProperties("colors", [new("Red", "red"), new("Blue", "blue")]) { MaxValues = 2 }
        );
        await using var bot = await EveryComponentAsync(discord);

        var result = await bot.ExecuteAsync(discord.Interactions.StringMenu("colors", fixture.Alice, panel, "red", "blue"), Ct);

        Assert.Equal("colors red,blue", result.Interaction.Response!.Content);
    }

    [Fact]
    [Parity("services:component-interactions")]
    public async Task ExecuteAsync_UserMenu_RunsTheUserMenuModuleWithTheSelectedUsers()
    {
        await using var fixture = Seed();
        var discord = fixture.Discord;
        var bob = fixture.Guild.Member("bob");
        var panel = await ComponentInteractionTests.PanelAsync(discord, fixture.Alice, fixture.General, new UserMenuProperties("who"));
        await using var bot = await EveryComponentAsync(discord);

        var result = await bot.ExecuteAsync(discord.Interactions.UserMenu("who", fixture.Alice, panel, bob), Ct);

        Assert.Equal("users bob", result.Interaction.Response!.Content);
    }

    [Fact]
    [Parity("services:component-interactions")]
    public async Task ExecuteAsync_RoleMenu_RunsTheRoleMenuModuleWithTheSelectedRoles()
    {
        await using var fixture = Seed();
        var discord = fixture.Discord;
        var mods = fixture.Guild.Role("mods");
        var panel = await ComponentInteractionTests.PanelAsync(discord, fixture.Alice, fixture.General, new RoleMenuProperties("roles"));
        await using var bot = await EveryComponentAsync(discord);

        var result = await bot.ExecuteAsync(discord.Interactions.RoleMenu("roles", fixture.Alice, panel, mods), Ct);

        Assert.Equal("roles mods", result.Interaction.Response!.Content);
    }

    [Fact]
    [Parity("services:component-interactions")]
    public async Task ExecuteAsync_MentionableMenu_RunsTheMentionableMenuModuleWithUsersAndRoles()
    {
        await using var fixture = Seed();
        var discord = fixture.Discord;
        var guild = fixture.Guild;
        var bob = guild.Member("bob");
        var mods = guild.Role("mods");
        var panel = await ComponentInteractionTests.PanelAsync(
            discord,
            fixture.Alice,
            fixture.General,
            new MentionableMenuProperties("ping") { MaxValues = 2 }
        );
        await using var bot = await EveryComponentAsync(discord);

        var result = await bot.ExecuteAsync(discord.Interactions.MentionableMenu("ping", fixture.Alice, panel, bob, mods), Ct);

        Assert.Equal("mentions @bob,&mods", result.Interaction.Response!.Content);
    }

    [Fact]
    [Parity("services:component-interactions")]
    public async Task ExecuteAsync_ChannelMenu_RunsTheChannelMenuModuleWithTheSelectedChannels()
    {
        await using var fixture = Seed();
        var discord = fixture.Discord;
        var news = fixture.Guild.TextChannel("news");
        var panel = await ComponentInteractionTests.PanelAsync(
            discord,
            fixture.Alice,
            fixture.General,
            new ChannelMenuProperties("where") { ChannelTypes = [ChannelType.TextGuildChannel] }
        );
        await using var bot = await EveryComponentAsync(discord);

        var result = await bot.ExecuteAsync(discord.Interactions.ChannelMenu("where", fixture.Alice, panel, news.Id), Ct);

        Assert.Equal($"channels {news.Id}", result.Interaction.Response!.Content);
    }

    [Fact]
    [Parity("services:routing")]
    public async Task ExecuteAsync_MessageComponentContext_ReceivesButtonsAndMenus()
    {
        await using var fixture = Seed();
        var discord = fixture.Discord;
        var panel = await ComponentInteractionTests.PanelAsync(
            discord,
            fixture.Alice,
            fixture.General,
            Row(new ButtonProperties("confirm", "Confirm", ButtonStyle.Success)),
            new StringMenuProperties("colors", [new("Red", "red")])
        );
        await using var bot = await discord
            .Services()
            .AddComponentInteractions(Service<MessageComponentInteractionContext, AnyComponentModule>())
            .BuildAsync(Ct);

        var button = await bot.ExecuteAsync(discord.Interactions.Button("confirm", fixture.Alice, panel), Ct);
        var menu = await bot.ExecuteAsync(discord.Interactions.StringMenu("colors", fixture.Alice, panel, "red"), Ct);

        Assert.Equal($"{nameof(ButtonInteraction)} confirm", button.Interaction.Response!.Content);
        Assert.Equal($"{nameof(StringMenuInteraction)} colors", menu.Interaction.Response!.Content);
    }

    [Fact]
    [Parity("services:execution-result")]
    public async Task ExecuteAsync_ButtonTheServiceDoesNotKnow_ReturnsNotFound()
    {
        await using var fixture = Seed();
        var panel = await ButtonsAsync(fixture, "mystery");
        await using var bot = await fixture.Discord.Services().AddComponentInteractions(Buttons()).BuildAsync(Ct);

        var result = await bot.ExecuteAsync(fixture.Discord.Interactions.Button("mystery", fixture.Alice, panel), Ct);

        Assert.IsType<NotFoundResult>(result.Execution);
        Assert.Null(result.Interaction.Callback);
    }

    [Fact]
    [Parity("services:execution-result")]
    [Parity("services:modals")]
    public async Task ExecuteAsync_ModalTheServiceDoesNotKnow_ReturnsNotFound()
    {
        await using var fixture = Seed();
        var (discord, general, alice) = (fixture.Discord, fixture.General, fixture.Alice);
        await using var bot = await discord.Services().AddComponentInteractions(Modals()).BuildAsync(Ct);

        var result = await bot.ExecuteAsync(discord.Interactions.ModalSubmit("unknown", alice, general).WithText("comment", "x"), Ct);

        Assert.IsType<NotFoundResult>(result.Execution);
        Assert.Null(result.Interaction.Callback);
    }

    [Fact]
    [Parity("services:execution-result")]
    public async Task ExecuteAsync_ButtonModuleThrows_RethrowsTheOriginalException()
    {
        await using var fixture = Seed();
        var panel = await ButtonsAsync(fixture, "boom");
        await using var bot = await fixture.Discord.Services().AddComponentInteractions(Buttons()).BuildAsync(Ct);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            bot.ExecuteAsync(fixture.Discord.Interactions.Button("boom", fixture.Alice, panel), Ct)
        );

        Assert.Equal(ButtonModule.ModuleFailure, exception.Message);
        Assert.Contains(nameof(ButtonModule.Boom), exception.StackTrace, StringComparison.Ordinal);
    }

    [Fact]
    [Parity("services:routing")]
    public async Task ExecuteAsync_NoComponentServiceTakesTheInteraction_ThrowsInvalidOperationException()
    {
        await using var fixture = Seed();
        var panel = await ButtonsAsync(fixture, "confirm");
        await using var bot = await fixture.Discord.Services().AddComponentInteractions(Modals()).BuildAsync(Ct);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            bot.ExecuteAsync(fixture.Discord.Interactions.Button("confirm", fixture.Alice, panel), Ct)
        );

        Assert.Contains(nameof(ButtonInteraction), exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity("services:component-interactions")]
    [Parity("harness:direct-http-transport")]
    public async Task ExecuteAsync_HttpButtonContext_RepliesInlineWithTheRestClientAsContextClient()
    {
        await using var fixture = Seed();
        var discord = fixture.Discord;
        var panel = await ButtonsAsync(fixture, "confirm", "channel");
        await using var bot = await discord
            .Services()
            .AddComponentInteractions(Service<HttpButtonInteractionContext, HttpButtonModule>())
            .BuildAsync(Ct);

        var confirm = await bot.ExecuteAsync(discord.Interactions.Button("confirm", fixture.Alice, panel), Ct);
        var channel = await bot.ExecuteAsync(discord.Interactions.Button("channel", fixture.Alice, panel), Ct);

        Assert.Equal(InteractionCallbackEntry.Inline, confirm.Interaction.Callback!.Entry);
        Assert.Equal("confirmed by alice", confirm.Interaction.Response!.Content);
        Assert.Equal("#general", channel.Interaction.Response!.Content);
        // The only callback request is the panel's, sent by the direct Gateway transport of ComponentInteractionTests.PanelAsync.
        discord.Recorded.ShouldHaveRequestedOnce(Callback);
    }

    [Fact]
    [Parity("services:custom-context")]
    [Parity("services:scoped-services")]
    public async Task ExecuteAsync_CustomGatewayButtonContext_IsBuiltByTheFactoryWithTheScopeProvider()
    {
        await using var fixture = Seed();
        var discord = fixture.Discord;
        var panel = await ButtonsAsync(fixture, "confirm");
        var services = new ScopingServiceProvider();
        GatewayClient? received = null;
        await using var bot = await discord
            .Services()
            .UseServices(services)
            .AddComponentInteractions(
                Service<PanelContext, PanelContextModule>(),
                (ButtonInteraction interaction, GatewayClient client, IServiceProvider? provider) =>
                {
                    received = client;
                    return new PanelContext(interaction, client, provider);
                }
            )
            .BuildAsync(Ct);

        var result = await bot.ExecuteAsync(discord.Interactions.Button("confirm", fixture.Alice, panel), Ct);

        var scope = Assert.Single(services.Scopes);
        Assert.True(scope.IsDisposed);
        Assert.Equal($"probe {scope.Probe.Id}", result.Interaction.Response!.Content);
        Assert.Equal(InteractionCallbackEntry.Rest, result.Interaction.Callback!.Entry);
        Assert.NotNull(received);
        var channel = await received.Rest.GetChannelAsync(fixture.General, cancellationToken: Ct);
        Assert.Equal(fixture.General, channel.Id);
    }

    [Fact]
    [Parity("services:custom-context")]
    [Parity("services:modals")]
    public async Task ExecuteAsync_CustomHttpModalContext_IsBuiltByTheFactoryAndRepliesInline()
    {
        await using var fixture = Seed();
        var (discord, general, alice) = (fixture.Discord, fixture.General, fixture.Alice);
        await using var bot = await discord
            .Services()
            .AddHttpComponentInteractions(
                Service<HttpFormContext, HttpFormModule>(),
                (ModalInteraction interaction, RestClient client, IServiceProvider? provider) => new HttpFormContext(interaction, client)
            )
            .BuildAsync(Ct);

        var result = await bot.ExecuteAsync(discord.Interactions.ModalSubmit("feedback", alice, general).WithText("comment", "ok"), Ct);

        Assert.Equal(InteractionCallbackEntry.Inline, result.Interaction.Callback!.Entry);
        Assert.Equal("thanks alice", result.Interaction.Response!.Content);
    }

    [Fact]
    [Parity("services:scoped-services")]
    public async Task ExecuteAsync_ComponentModuleWithAService_GetsANewScopeForEachExecution()
    {
        await using var fixture = Seed();
        var discord = fixture.Discord;
        var panel = await ButtonsAsync(fixture, "confirm");
        var services = new ScopingServiceProvider();
        await using var bot = await discord
            .Services()
            .UseServices(services)
            .AddComponentInteractions(Service<ButtonInteractionContext, ProbeButtonModule>())
            .BuildAsync(Ct);

        var first = await bot.ExecuteAsync(discord.Interactions.Button("confirm", fixture.Alice, panel), Ct);
        var second = await bot.ExecuteAsync(discord.Interactions.Button("confirm", fixture.Alice, panel), Ct);

        Assert.Equal(2, services.Scopes.Count);
        Assert.All(services.Scopes, s => Assert.True(s.IsDisposed));
        Assert.Equal($"probe {services.Scopes[0].Probe.Id}", first.Interaction.Response!.Content);
        Assert.Equal($"probe {services.Scopes[1].Probe.Id}", second.Interaction.Response!.Content);
    }

    [Fact]
    [Parity("services:custom-context")]
    public async Task AddComponentInteractions_ContextNetCordDoesNotProvide_ThrowsNotSupportedExceptionNamingTheFactoryOverloads()
    {
        await using var discord = FakeDiscord.Create();

        var exception = Assert.Throws<NotSupportedException>(() =>
            discord.Services().AddComponentInteractions(new ComponentInteractionService<PanelContext>())
        );

        Assert.Contains("AddComponentInteractions(service, createContext)", exception.Message, StringComparison.Ordinal);
        Assert.Contains("AddHttpComponentInteractions(service, createContext)", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity("services:routing")]
    public async Task AddComponentInteractions_OverlappingInteractionTypes_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();

        var all = Assert.Throws<InvalidOperationException>(() =>
            discord
                .Services()
                .AddComponentInteractions(new ComponentInteractionService<ComponentInteractionContext>())
                .AddComponentInteractions(new ComponentInteractionService<ModalInteractionContext>())
        );
        var menus = Assert.Throws<InvalidOperationException>(() =>
            discord
                .Services()
                .AddComponentInteractions(new ComponentInteractionService<UserMenuInteractionContext>())
                .AddComponentInteractions(new ComponentInteractionService<EntityMenuInteractionContext>())
        );

        Assert.Contains(nameof(ModalInteraction), all.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(ComponentInteraction), all.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(EntityMenuInteraction), menus.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity("services:routing")]
    public async Task AddComponentInteractions_BesideAnApplicationCommandService_IsAnotherFamily()
    {
        await using var fixture = Seed();
        var (discord, general, alice) = (fixture.Discord, fixture.General, fixture.Alice);
        var commands = new ApplicationCommandService<ApplicationCommandContext>();
        commands.AddModule<PingModule>();

        await using var bot = await discord
            .Services()
            .AddApplicationCommands(commands)
            .AddComponentInteractions(Service<ComponentInteractionContext, ComponentEverythingModule>())
            .BuildAsync(Ct);
        var ping = await bot.ExecuteAsync(discord.Interactions.SlashCommand("ping", alice, general), Ct);
        var modal = await bot.ExecuteAsync(discord.Interactions.ModalSubmit("feedback", alice, general).WithText("comment", "x"), Ct);

        Assert.Equal("Pong!", ping.Interaction.Response!.Content);
        Assert.Equal($"{nameof(ModalInteraction)} feedback", modal.Interaction.Response!.Content);
    }

    [Fact]
    [Parity("services:routing")]
    public async Task AddComponentInteractions_GatewayThenHttpContext_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();

        var sameFamily = Assert.Throws<InvalidOperationException>(() =>
            discord
                .Services()
                .AddComponentInteractions(new ComponentInteractionService<ButtonInteractionContext>())
                .AddComponentInteractions(new ComponentInteractionService<HttpModalInteractionContext>())
        );
        var acrossFamilies = Assert.Throws<InvalidOperationException>(() =>
            discord
                .Services()
                .AddApplicationCommands(new ApplicationCommandService<SlashCommandContext>())
                .AddHttpComponentInteractions(
                    new ComponentInteractionService<HttpFormContext>(),
                    (ModalInteraction i, RestClient c, IServiceProvider? provider) => new HttpFormContext(i, c)
                )
        );

        Assert.Contains("one harness per transport", sameFamily.Message, StringComparison.Ordinal);

        // The refusal is the transport's, not an overlap: the application command service and the component service are two families.
        Assert.Contains("one harness per transport", acrossFamilies.Message, StringComparison.Ordinal);
        Assert.Contains("ComponentInteractionService<HttpFormContext>", acrossFamilies.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("would receive the same interactions", acrossFamilies.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity("services:register-commands")]
    [Parity("services:component-interactions")]
    public async Task BuildAsync_ComponentServicesOnly_SendsNoRequestAndKeepsTheRegistry()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        await rest.BulkOverwriteGlobalApplicationCommandsAsync(
            discord.ApplicationId,
            [new SlashCommandProperties("keep", "Kept")],
            cancellationToken: Ct
        );

        await using var bot = await discord
            .Services()
            .AddComponentInteractions(Buttons())
            .AddComponentInteractions(Modals())
            .BuildAsync(Ct);

        discord.Recorded.ShouldHaveRequestedOnce(GlobalCommands);
        var registered = await rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId, cancellationToken: Ct);
        Assert.Equal("keep", Assert.Single(registered).Name);
    }

    [Fact]
    [Parity("services:lifecycle")]
    public async Task BuildAsync_NoService_NamesEveryFamilyInTheMessage()
    {
        await using var discord = FakeDiscord.Create();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => discord.Services().BuildAsync(Ct));

        Assert.Contains("AddApplicationCommands", exception.Message, StringComparison.Ordinal);
        Assert.Contains("AddComponentInteractions", exception.Message, StringComparison.Ordinal);
        Assert.Contains("AddCommands", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Builder_InvalidComponentArguments_Throw()
    {
        await using var discord = FakeDiscord.Create();
        var builder = discord.Services();

        Assert.Throws<ArgumentNullException>(() => builder.AddComponentInteractions<ButtonInteractionContext>(null!));
        Assert.Throws<ArgumentNullException>(() =>
            builder.AddComponentInteractions<ButtonInteraction, PanelContext>(null!, (i, c, s) => new PanelContext(i, c, s))
        );
        Assert.Throws<ArgumentNullException>(() =>
            builder.AddComponentInteractions<ButtonInteraction, PanelContext>(new ComponentInteractionService<PanelContext>(), null!)
        );
        Assert.Throws<ArgumentNullException>(() =>
            builder.AddHttpComponentInteractions<ModalInteraction, HttpFormContext>(
                new ComponentInteractionService<HttpFormContext>(),
                null!
            )
        );
    }

    [Fact]
    [Parity("services:lifecycle")]
    public async Task AddComponentInteractions_AfterBuildAsync_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();
        var builder = discord.Services().AddComponentInteractions(Buttons());
        await using var bot = await builder.BuildAsync(Ct);

        Assert.Throws<InvalidOperationException>(() => builder.AddComponentInteractions(Modals()));
    }
}
