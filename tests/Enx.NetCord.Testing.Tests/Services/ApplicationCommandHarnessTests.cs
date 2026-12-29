using System.Net;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using NetCord.Services;
using NetCord.Services.ApplicationCommands;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Services;

/// <summary>
/// The NetCord.Services harness for application commands (M2-08, ADR 0008, § 1, 2 and 4): <c>discord.Services()</c>, a NetCord service passed as
/// an instance, <c>bot.ExecuteAsync(request)</c> returning NetCord's execution result and the <see cref="InteractionResult"/>.
/// </summary>
public sealed class ApplicationCommandHarnessTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Fixture(FakeDiscord Discord, ulong Guild, ulong General, ulong Alice);

    private static Fixture Seed()
    {
        var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        return new Fixture(discord, guild.Id, guild.TextChannel("general").Id, guild.Member("alice"));
    }

    private static ApplicationCommandService<SlashCommandContext> Slash()
    {
        var service = new ApplicationCommandService<SlashCommandContext>();
        service.AddModule<SlashModule>();
        return service;
    }

    [Fact]
    [Parity("services:application-commands")]
    public async Task ExecuteAsync_PingModule_RepliesPongThroughTheRestCallback()
    {
        var (discord, _, general, alice) = Seed();
        await using var _ = discord;
        var commands = new ApplicationCommandService<ApplicationCommandContext>();
        commands.AddModule<PingModule>();
        await using var bot = await discord.Services().AddApplicationCommands(commands).BuildAsync(Ct);

        var result = await bot.ExecuteAsync(discord.Interactions.SlashCommand("ping", alice, general), Ct);

        Assert.IsNotAssignableFrom<IFailResult>(result.Execution);
        Assert.Equal("Pong!", result.Interaction.Response!.Content);
        Assert.Equal(InteractionCallbackType.Message, result.Interaction.Callback!.Type);
        Assert.Equal(InteractionCallbackEntry.Rest, result.Interaction.Callback.Entry);
        discord.Recorded.ShouldHaveRequestedOnce("POST /interactions/{interaction_id}/{interaction_token}/callback");
    }

    [Fact]
    [Parity("services:application-commands")]
    public async Task ExecuteAsync_SlashCommandContext_ExposesTheUserTheChannelAndTheRegisteredCommandId()
    {
        var (discord, _, general, alice) = Seed();
        await using var _ = discord;
        await using var bot = await discord.Services().AddApplicationCommands(Slash()).BuildAsync(Ct);
        using var rest = discord.CreateRestClient();
        var registered = (await rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId, cancellationToken: Ct)).Single(c =>
            c.Name == "whoami"
        );

        var result = await bot.ExecuteAsync(discord.Interactions.SlashCommand("whoami", alice, general), Ct);

        Assert.Equal($"alice in {general}, command {registered.Id}", result.Interaction.Response!.Content);
    }

    [Fact]
    [Parity("services:application-commands")]
    public async Task ExecuteAsync_ModuleWithAnOption_ReceivesTheOptionValue()
    {
        var (discord, _, general, alice) = Seed();
        await using var _ = discord;
        await using var bot = await discord.Services().AddApplicationCommands(Slash()).BuildAsync(Ct);

        var result = await bot.ExecuteAsync(discord.Interactions.SlashCommand("echo", alice, general).WithString("text", "hello"), Ct);

        Assert.Equal("hello", result.Interaction.Response!.Content);
    }

    // PAR-PERM-04 (UR-210, step 3): the module's response follows the app_permissions of its interaction.
    [Theory]
    [Parity("services:application-commands")]
    [Parity("field:app_permissions")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_ModuleMentionsEveryone_FollowsThePermissionsOfTheBot(bool allowed)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild(
            "Test",
            botPermissions: allowed ? Permissions.MentionEveryone | Permissions.SendTtsMessages : Permissions.ManageMessages
        );
        guild.SetRolePermissions(guild.Id, Permissions.ViewChannel | Permissions.SendMessages | Permissions.UseApplicationCommands);
        var general = guild.TextChannel("general").Id;
        var alice = guild.Member("alice");
        var locked = guild.Role("Locked");
        await using var bot = await discord.Services().AddApplicationCommands(Slash()).BuildAsync(Ct);

        var result = await bot.ExecuteAsync(
            discord.Interactions.SlashCommand("announce", alice, general).WithString("text", $"@everyone <@&{locked}>"),
            Ct
        );

        ulong[] mentioned = allowed ? [locked] : [];
        var response = result.ShouldHaveSucceeded().Response!;
        Assert.Equal($"@everyone <@&{locked}>", response.Content);
        Assert.Equal(allowed, response.MentionEveryone);
        Assert.Equal(mentioned, response.MentionedRoleIds);
        Assert.Equal(allowed, response.IsTts);
    }

    // Hypothesis of services.md: a gateway client that was never started is enough for a Gateway context (empty cache, REST wired to the fake).
    [Fact]
    [Parity("services:application-commands")]
    public async Task ExecuteAsync_ModuleUsesContextClientRest_ReachesTheFakeWithoutStartingTheGateway()
    {
        var (discord, _, general, alice) = Seed();
        await using var _ = discord;
        await using var bot = await discord.Services().AddApplicationCommands(Slash()).BuildAsync(Ct);

        var result = await bot.ExecuteAsync(discord.Interactions.SlashCommand("channel", alice, general), Ct);

        Assert.Equal("#general", result.Interaction.Response!.Content);
        discord.Recorded.ShouldHaveRequestedOnce("GET /channels/{channel_id}", r => r.Path == $"/channels/{general}");
    }

    [Fact]
    [Parity("services:application-commands")]
    [Parity("harness:direct-http-transport")]
    public async Task ExecuteAsync_HttpSlashCommandContext_RepliesInlineWithTheRestClientAsContextClient()
    {
        var (discord, _, general, alice) = Seed();
        await using var _ = discord;
        var commands = new ApplicationCommandService<HttpSlashCommandContext>();
        commands.AddModule<HttpSlashModule>();
        await using var bot = await discord.Services().AddApplicationCommands(commands).BuildAsync(Ct);

        var ping = await bot.ExecuteAsync(discord.Interactions.SlashCommand("ping", alice, general), Ct);
        var channel = await bot.ExecuteAsync(discord.Interactions.SlashCommand("channel", alice, general), Ct);

        Assert.Equal(InteractionCallbackEntry.Inline, ping.Interaction.Callback!.Entry);
        Assert.Equal("Pong!", ping.Interaction.Response!.Content);
        Assert.Equal("#general", channel.Interaction.Response!.Content);
        discord.Recorded.ShouldNotHaveRequested("POST /interactions/{interaction_id}/{interaction_token}/callback");
    }

    [Fact]
    [Parity("services:application-commands")]
    [Parity("harness:direct-http-transport")]
    public async Task ExecuteAsync_HttpUserAndSlashCommandServices_EachRepliesInline()
    {
        var (discord, _, general, alice) = Seed();
        await using var _ = discord;
        var target = discord.Seed.User("carol");
        var users = new ApplicationCommandService<HttpUserCommandContext>();
        users.AddModule<HttpUserModule>();
        var slash = new ApplicationCommandService<HttpSlashCommandContext>();
        slash.AddModule<HttpSlashModule>();
        await using var bot = await discord.Services().AddApplicationCommands(users).AddApplicationCommands(slash).BuildAsync(Ct);

        var inspected = await bot.ExecuteAsync(discord.Interactions.UserCommand("Inspect", alice, general, target), Ct);
        var ping = await bot.ExecuteAsync(discord.Interactions.SlashCommand("ping", alice, general), Ct);

        Assert.IsNotAssignableFrom<IFailResult>(inspected.Execution);
        Assert.Equal(InteractionCallbackEntry.Inline, inspected.Interaction.Callback!.Entry);
        Assert.Equal("target carol", inspected.Interaction.Response!.Content);
        Assert.Equal("Pong!", ping.Interaction.Response!.Content);
        discord.Recorded.ShouldNotHaveRequested("POST /interactions/{interaction_id}/{interaction_token}/callback");
    }

    [Fact]
    [Parity("services:application-commands")]
    public async Task ExecuteAsync_UserAndMessageCommandServices_EachInteractionGoesToItsService()
    {
        var (discord, _, general, alice) = Seed();
        await using var _ = discord;
        var target = discord.Seed.User("carol");
        var users = new ApplicationCommandService<UserCommandContext>();
        users.AddModule<UserModule>();
        var messages = new ApplicationCommandService<MessageCommandContext>();
        messages.AddModule<MessageModule>();
        await using var bot = await discord
            .Services()
            .AddApplicationCommands(users)
            .AddApplicationCommands(messages)
            .AddApplicationCommands(Slash())
            .BuildAsync(Ct);

        var inspected = await bot.ExecuteAsync(discord.Interactions.UserCommand("Inspect", alice, general, target), Ct);
        using var rest = discord.CreateRestClient();
        var posted = await rest.SendMessageAsync(general, new MessageProperties { Content = "quote me" }, cancellationToken: Ct);
        var quote = await bot.ExecuteAsync(discord.Interactions.MessageCommand("Quote", alice, posted.Id), Ct);
        var ping = await bot.ExecuteAsync(discord.Interactions.SlashCommand("ping", alice, general), Ct);

        Assert.Equal("target carol", inspected.Interaction.Response!.Content);
        Assert.Equal("> quote me", quote.Interaction.Response!.Content);
        Assert.Equal("Pong!", ping.Interaction.Response!.Content);
    }

    [Fact]
    [Parity("services:application-commands")]
    public async Task ExecuteAsync_ModuleThatDoesNotAnswer_SucceedsWithoutCallback()
    {
        var (discord, _, general, alice) = Seed();
        await using var _ = discord;
        await using var bot = await discord.Services().AddApplicationCommands(Slash()).BuildAsync(Ct);

        var result = await bot.ExecuteAsync(discord.Interactions.SlashCommand("silent", alice, general), Ct);

        Assert.IsNotAssignableFrom<IFailResult>(result.Execution);
        Assert.Null(result.Interaction.Callback);
        Assert.Null(result.Interaction.Response);
    }

    [Fact]
    [Parity("services:execution-result")]
    public async Task ExecuteAsync_ModuleThrows_RethrowsTheOriginalExceptionWithItsStack()
    {
        var (discord, _, general, alice) = Seed();
        await using var _ = discord;
        await using var bot = await discord.Services().AddApplicationCommands(Slash()).BuildAsync(Ct);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            bot.ExecuteAsync(discord.Interactions.SlashCommand("boom", alice, general), Ct)
        );

        Assert.Equal(SlashModule.ModuleFailure, exception.Message);
        Assert.Contains(nameof(SlashModule.Boom), exception.StackTrace, StringComparison.Ordinal);
    }

    [Fact]
    [Parity("services:execution-result")]
    [Parity("40060")]
    public async Task ExecuteAsync_ModuleAnswersTwice_RethrowsTheRestExceptionOfTheSecondCallback()
    {
        var (discord, _, general, alice) = Seed();
        await using var _ = discord;
        await using var bot = await discord.Services().AddApplicationCommands(Slash()).BuildAsync(Ct);

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            bot.ExecuteAsync(discord.Interactions.SlashCommand("twice", alice, general), Ct)
        );

        Assert.Equal((HttpStatusCode.BadRequest, 40060), (exception.StatusCode, exception.Error!.Code));
    }

    [Fact]
    [Parity("services:execution-result")]
    public async Task ExecuteAsync_PreconditionThrows_RethrowsTheOriginalException()
    {
        var (discord, _, general, alice) = Seed();
        await using var _ = discord;
        await using var bot = await discord.Services().AddApplicationCommands(Slash()).BuildAsync(Ct);

        var exception = await Assert.ThrowsAsync<ArgumentException>(() =>
            bot.ExecuteAsync(discord.Interactions.SlashCommand("exploding", alice, general), Ct)
        );

        Assert.Equal(ThrowingPreconditionAttribute.Failure, exception.Message);
    }

    [Fact]
    [Parity("services:execution-result")]
    public async Task ExecuteAsync_PreconditionRefuses_ReturnsTheFailResultAndSendsNothing()
    {
        var (discord, _, general, alice) = Seed();
        await using var _ = discord;
        await using var bot = await discord.Services().AddApplicationCommands(Slash()).BuildAsync(Ct);

        var result = await bot.ExecuteAsync(discord.Interactions.SlashCommand("guarded", alice, general), Ct);

        var failure = Assert.IsAssignableFrom<IFailResult>(result.Execution);
        Assert.IsNotAssignableFrom<IExceptionResult>(failure);
        Assert.Equal(RefusingPreconditionAttribute.Reason, failure.Message);
        Assert.Null(result.Interaction.Callback);
        Assert.Empty(result.Interaction.RejectedCallbacks);
        discord.Recorded.ShouldNotHaveRequested("POST /interactions/{interaction_id}/{interaction_token}/callback");
    }

    // NetCord keeps the exception of a type reader in a fail result that is not an IExceptionResult: it is returned, not rethrown (ADR 0008, § 4).
    [Fact]
    [Parity("services:execution-result")]
    public async Task ExecuteAsync_TypeReaderThrows_ReturnsTheFailResultWithTheException()
    {
        var (discord, _, general, alice) = Seed();
        await using var _ = discord;
        await using var bot = await discord.Services().AddApplicationCommands(Slash()).BuildAsync(Ct);

        var result = await bot.ExecuteAsync(discord.Interactions.SlashCommand("parse", alice, general).WithString("value", "x"), Ct);

        var failure = Assert.IsType<SlashCommandTypeReaderExceptionResult>(result.Execution);
        Assert.IsType<FormatException>(failure.Exception);
        Assert.Equal(ThrowingTypeReader.Failure, failure.Message);
        Assert.Null(result.Interaction.Callback);
    }

    [Fact]
    [Parity("services:execution-result")]
    public async Task ExecuteAsync_CommandTheServiceDoesNotKnow_ReturnsNotFound()
    {
        var (discord, guild, general, alice) = Seed();
        await using var _ = discord;
        await using var bot = await discord.Services().AddApplicationCommands(Slash()).BuildAsync(Ct);

        // Registered on Discord (M2-11: an invocation names a visible command), but not by the service: a stale registry.
        using var rest = discord.CreateRestClient();
        await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild,
            new SlashCommandProperties("unknown", "Unknown"),
            cancellationToken: Ct
        );

        var result = await bot.ExecuteAsync(discord.Interactions.SlashCommand("unknown", alice, general), Ct);

        Assert.IsType<NotFoundResult>(result.Execution);
        Assert.Null(result.Interaction.Callback);
    }

    [Fact]
    [Parity("services:routing")]
    public async Task ExecuteAsync_NoServiceTakesTheInteraction_ThrowsInvalidOperationException()
    {
        var (discord, guild, general, alice) = Seed();
        await using var _ = discord;
        await using var bot = await discord.Services().AddApplicationCommands(Slash()).BuildAsync(Ct);
        var target = discord.Seed.User("carol");
        using var rest = discord.CreateRestClient();
        await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild,
            new UserCommandProperties("Inspect"),
            cancellationToken: Ct
        );

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            bot.ExecuteAsync(discord.Interactions.UserCommand("Inspect", alice, general, target), Ct)
        );

        Assert.Contains(nameof(UserCommandInteraction), exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity("services:routing")]
    public async Task ExecuteAsync_RequestThatDoesNotMatchTheState_ThrowsInvalidOperationExceptionBeforeTheService()
    {
        var (discord, _, general, _) = Seed();
        await using var _ = discord;
        await using var bot = await discord.Services().AddApplicationCommands(Slash()).BuildAsync(Ct);
        var stranger = discord.Seed.User("stranger");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            bot.ExecuteAsync(discord.Interactions.SlashCommand("ping", stranger, general), Ct)
        );

        discord.Recorded.ShouldNotHaveRequested("POST /interactions/{interaction_id}/{interaction_token}/callback");
    }

    // M2-11: the commands RegisterCommandsAsync sent are the visible ones; a request is checked against them before any service runs.
    [Fact]
    [Parity("services:application-commands")]
    public async Task ExecuteAsync_OptionTheRegisteredCommandDoesNotDefine_ThrowsBeforeTheService()
    {
        var (discord, _, general, alice) = Seed();
        await using var _ = discord;
        await using var bot = await discord.Services().AddApplicationCommands(Slash()).BuildAsync(Ct);

        var unknown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            bot.ExecuteAsync(discord.Interactions.SlashCommand("echo", alice, general).WithString("txt", "hello"), Ct)
        );
        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            bot.ExecuteAsync(discord.Interactions.SlashCommand("echo", alice, general), Ct)
        );
        var wrongType = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            bot.ExecuteAsync(discord.Interactions.SlashCommand("echo", alice, general).WithInteger("text", 1), Ct)
        );

        Assert.Contains("no option 'txt'", unknown.Message, StringComparison.Ordinal);
        Assert.Contains("requires 'text' (a STRING, required)", missing.Message, StringComparison.Ordinal);
        Assert.Contains("fill it with WithString", wrongType.Message, StringComparison.Ordinal);
        discord.Recorded.ShouldNotHaveRequested("POST /interactions/{interaction_id}/{interaction_token}/callback");
    }

    [Fact]
    [Parity("services:application-commands")]
    public async Task ExecuteAsync_NameTheServiceDidNotRegister_ThrowsListingTheRegisteredCommands()
    {
        var (discord, _, general, alice) = Seed();
        await using var _ = discord;
        await using var bot = await discord.Services().AddApplicationCommands(Slash()).BuildAsync(Ct);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            bot.ExecuteAsync(discord.Interactions.SlashCommand("pong", alice, general), Ct)
        );

        Assert.Contains("slash command '/pong'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("/ping", exception.Message, StringComparison.Ordinal);
        Assert.Contains("/echo", exception.Message, StringComparison.Ordinal);
    }

    // A command of guild A invoked in guild B, where nothing is visible, is ad hoc (decision to review, UR-101).
    [Fact]
    [Parity("services:application-commands")]
    public async Task ExecuteAsync_CommandsRegisteredInAGuild_AreAdHocInAnotherGuild()
    {
        var (discord, guild, general, alice) = Seed();
        await using var _ = discord;
        var other = discord.Seed.Guild("Other");
        var otherGeneral = other.TextChannel("general");
        var bob = other.Member("bob");
        await using var bot = await discord.Services().AddApplicationCommands(Slash()).RegisterCommandsInGuild(guild).BuildAsync(Ct);
        using var rest = discord.CreateRestClient();
        var registered = (await rest.GetGuildApplicationCommandsAsync(discord.ApplicationId, guild, cancellationToken: Ct)).Single(c =>
            c.Name == "whoami"
        );

        var here = await bot.ExecuteAsync(discord.Interactions.SlashCommand("whoami", alice, general), Ct);

        // Nothing is visible in the other guild: the command is ad hoc there (another data.id); NetCord's default storage finds it by name and type.
        var elsewhere = await bot.ExecuteAsync(discord.Interactions.SlashCommand("whoami", bob, otherGeneral.Id), Ct);

        Assert.Equal($"alice in {general}, command {registered.Id}", here.Interaction.Response!.Content);
        Assert.StartsWith($"bob in {otherGeneral.Id}, command ", elsewhere.Interaction.Response!.Content, StringComparison.Ordinal);
        Assert.NotEqual($"bob in {otherGeneral.Id}, command {registered.Id}", elsewhere.Interaction.Response.Content);
    }

    [Fact]
    [Parity("services:autocomplete")]
    public async Task ExecuteAsync_Autocomplete_RunsTheProviderOfTheSlashCommandService()
    {
        var (discord, _, general, alice) = Seed();
        await using var _ = discord;
        var commands = new ApplicationCommandService<SlashCommandContext, AutocompleteInteractionContext>();
        commands.AddModule<FruitModule>();
        await using var bot = await discord.Services().AddApplicationCommands(commands).BuildAsync(Ct);

        var result = await bot.ExecuteAsync(discord.Interactions.SlashCommand("pick", alice, general).Autocomplete("fruit", "ap"), Ct);

        Assert.IsNotAssignableFrom<IFailResult>(result.Execution);
        Assert.Equal(InteractionCallbackType.Autocomplete, result.Interaction.Callback!.Type);
        Assert.Equal(["apple", "apricot"], result.Interaction.AutocompleteChoices!.Select(c => c.Name));
    }

    [Fact]
    [Parity("services:autocomplete")]
    public async Task ExecuteAsync_AutocompleteOfAnHttpBot_RunsTheHttpProviderInline()
    {
        var (discord, _, general, alice) = Seed();
        await using var _ = discord;
        var commands = new ApplicationCommandService<HttpSlashCommandContext, HttpAutocompleteInteractionContext>();
        commands.AddModule<HttpFruitModule>();
        await using var bot = await discord.Services().AddApplicationCommands(commands).BuildAsync(Ct);

        var result = await bot.ExecuteAsync(discord.Interactions.SlashCommand("pick", alice, general).Autocomplete("fruit", "c"), Ct);

        Assert.Equal(InteractionCallbackEntry.Inline, result.Interaction.Callback!.Entry);
        Assert.Equal("cherry", Assert.Single(result.Interaction.AutocompleteChoices!).Name);
    }

    [Fact]
    [Parity("services:autocomplete")]
    public async Task ExecuteAsync_AutocompleteForAServiceWithoutAutocompleteContext_ThrowsInvalidOperationException()
    {
        var (discord, guild, general, alice) = Seed();
        await using var _ = discord;
        await using var bot = await discord.Services().AddApplicationCommands(Slash()).BuildAsync(Ct);

        // M2-11: only an option that enables autocomplete is autocompleted; this one is registered outside the service.
        using var rest = discord.CreateRestClient();
        await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild,
            new SlashCommandProperties("lookup", "Looks up")
            {
                Options =
                [
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.String, "query", "Query") { Autocomplete = true },
                ],
            },
            cancellationToken: Ct
        );

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            bot.ExecuteAsync(discord.Interactions.SlashCommand("lookup", alice, general).Autocomplete("query", "h"), Ct)
        );

        Assert.Contains(nameof(AutocompleteInteractionContext), exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity("services:autocomplete")]
    public async Task ExecuteAsync_AutocompleteWithoutSlashCommandService_ThrowsInvalidOperationException()
    {
        var (discord, _, general, alice) = Seed();
        await using var _ = discord;
        var users = new ApplicationCommandService<UserCommandContext>();
        users.AddModule<UserModule>();
        await using var bot = await discord.Services().AddApplicationCommands(users).BuildAsync(Ct);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            bot.ExecuteAsync(discord.Interactions.SlashCommand("pick", alice, general).Autocomplete("fruit", "a"), Ct)
        );
    }

    [Fact]
    [Parity("services:custom-context")]
    public async Task ExecuteAsync_CustomGatewayContext_IsBuiltByTheFactoryWithTheHarnessClient()
    {
        var (discord, _, general, alice) = Seed();
        await using var _ = discord;
        var services = new ScopingServiceProvider();
        var commands = new ApplicationCommandService<BotContext>();
        commands.AddModule<BotContextModule>();
        GatewayClient? received = null;
        await using var bot = await discord
            .Services()
            .UseServices(services)
            .AddApplicationCommands(commands, (SlashCommandInteraction interaction, GatewayClient client, IServiceProvider? provider) =>
            {
                received = client;
                return new BotContext(interaction, client, provider);
            })
            .BuildAsync(Ct);

        var result = await bot.ExecuteAsync(discord.Interactions.SlashCommand("probe", alice, general), Ct);

        var scope = Assert.Single(services.Scopes);
        Assert.Equal($"probe {scope.Probe.Id}", result.Interaction.Response!.Content);
        Assert.Equal(InteractionCallbackEntry.Rest, result.Interaction.Callback!.Entry);

        // The factory received the harness's gateway client: its REST client targets this fake, and its requests are recorded.
        Assert.NotNull(received);
        var channel = await received.Rest.GetChannelAsync(general, cancellationToken: Ct);
        Assert.Equal(general, channel.Id);
        discord.Recorded.ShouldHaveRequestedOnce("GET /channels/{channel_id}", r => r.Path == $"/channels/{general}");
    }

    [Fact]
    [Parity("services:custom-context")]
    public async Task ExecuteAsync_CustomHttpContext_IsBuiltByTheFactoryAndRepliesInline()
    {
        var (discord, _, general, alice) = Seed();
        await using var _ = discord;
        var commands = new ApplicationCommandService<HttpBotContext>();
        commands.AddModule<HttpBotContextModule>();
        await using var bot = await discord
            .Services()
            .AddHttpApplicationCommands(commands, (SlashCommandInteraction interaction, RestClient client, IServiceProvider? _) =>
                new HttpBotContext(interaction, client)
            )
            .BuildAsync(Ct);

        var result = await bot.ExecuteAsync(discord.Interactions.SlashCommand("ping", alice, general), Ct);

        Assert.Equal(InteractionCallbackEntry.Inline, result.Interaction.Callback!.Entry);
        Assert.Equal("Pong!", result.Interaction.Response!.Content);
    }

    [Fact]
    [Parity("services:custom-context")]
    public async Task AddApplicationCommands_ContextNetCordDoesNotProvide_ThrowsNotSupportedExceptionNamingTheFactoryOverloads()
    {
        await using var discord = FakeDiscord.Create();
        var commands = new ApplicationCommandService<BotContext>();

        var exception = Assert.Throws<NotSupportedException>(() => discord.Services().AddApplicationCommands(commands));

        Assert.Contains("AddApplicationCommands(service, createContext)", exception.Message, StringComparison.Ordinal);
        Assert.Contains("AddHttpApplicationCommands(service, createContext)", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity("services:routing")]
    public async Task AddApplicationCommands_OverlappingInteractionTypes_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();
        var all = new ApplicationCommandService<ApplicationCommandContext>();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            discord.Services().AddApplicationCommands(all).AddApplicationCommands(new ApplicationCommandService<SlashCommandContext>())
        );

        Assert.Contains(nameof(SlashCommandInteraction), exception.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(ApplicationCommandInteraction), exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity("services:routing")]
    public async Task AddApplicationCommands_SameServiceTwice_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();
        var commands = new ApplicationCommandService<SlashCommandContext>();

        Assert.Throws<InvalidOperationException>(() =>
            discord.Services().AddApplicationCommands(commands).AddApplicationCommands(commands)
        );
    }

    [Fact]
    [Parity("services:routing")]
    public async Task AddApplicationCommands_GatewayThenHttpContext_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            discord
                .Services()
                .AddApplicationCommands(new ApplicationCommandService<SlashCommandContext>())
                .AddApplicationCommands(new ApplicationCommandService<HttpUserCommandContext>())
        );

        Assert.Contains("one harness per transport", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity("services:routing")]
    public async Task AddHttpApplicationCommands_AfterAGatewayService_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();

        Assert.Throws<InvalidOperationException>(() =>
            discord
                .Services()
                .AddApplicationCommands(new ApplicationCommandService<UserCommandContext>())
                .AddHttpApplicationCommands(
                    new ApplicationCommandService<HttpBotContext>(),
                    (SlashCommandInteraction i, RestClient c, IServiceProvider? _) => new HttpBotContext(i, c)
                )
        );
    }

    [Theory]
    [Parity("services:application-commands")]
    [Parity("interaction:2/chat_input")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_CommandHiddenFromTheUser_IsRefusedBeforeTheService(bool connected)
    {
        // M2-11B: what the attributes of the module register decides who sees the command, with or without a connected client.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general").Id;
        var adults = guild.TextChannel("adults", options: new() { Nsfw = true }).Id;
        var moderators = guild.Role("moderators", options: new() { Permissions = Permissions.BanUsers });
        var alice = guild.Member("alice");
        var mona = guild.Member("mona", options: new() { RoleIds = [moderators] });
        var commands = new ApplicationCommandService<SlashCommandContext>();
        commands.AddModule<RestrictedSlashModule>();
        var builder = discord.Services().AddApplicationCommands(commands);
        await using var bot = await (connected ? builder.ConnectGateway() : builder).BuildAsync(Ct);

        var ban = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            bot.ExecuteAsync(discord.Interactions.SlashCommand("ban", alice, general), Ct)
        );
        var spicy = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            bot.ExecuteAsync(discord.Interactions.SlashCommand("spicy", alice, general), Ct)
        );

        Assert.Contains("the user lacks BanUsers", ban.Message, StringComparison.Ordinal);
        Assert.Contains("is age-restricted", spicy.Message, StringComparison.Ordinal);
        var banned = await bot.ExecuteAsync(discord.Interactions.SlashCommand("ban", mona, general), Ct);
        var spiced = await bot.ExecuteAsync(discord.Interactions.SlashCommand("spicy", alice, adults), Ct);
        Assert.Equal("banned", banned.Interaction.Response!.Content);
        Assert.Equal("spicy", spiced.Interaction.Response!.Content);
    }

    [Fact]
    public async Task Builder_InvalidArguments_Throw()
    {
        await using var discord = FakeDiscord.Create();
        var builder = discord.Services();

        Assert.Throws<ArgumentNullException>(() => builder.UseServices(null!));
        Assert.Throws<ArgumentNullException>(() => builder.AddApplicationCommands<SlashCommandContext>(null!));
        Assert.Throws<ArgumentNullException>(() =>
            builder.AddApplicationCommands<SlashCommandInteraction, BotContext>(new ApplicationCommandService<BotContext>(), null!)
        );
        Assert.Throws<ArgumentNullException>(() =>
            builder.AddHttpApplicationCommands<SlashCommandInteraction, HttpBotContext>(
                new ApplicationCommandService<HttpBotContext>(),
                null!
            )
        );
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.RegisterCommandsInGuild(0));
        Assert.Throws<ArgumentNullException>(() => FakeDiscordServicesExtensions.Services(null!));
    }
}
