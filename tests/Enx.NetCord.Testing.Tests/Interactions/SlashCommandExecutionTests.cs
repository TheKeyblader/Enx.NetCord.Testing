using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>Direct execution of slash commands (ADR 0007, § 1 to 3): the handler receives the object NetCord reads from the fake's payload.</summary>
public sealed class SlashCommandExecutionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("interaction:2/chat_input")]
    [Parity("field:guild-context")]
    [Parity("field:channel")]
    [Parity("field:locale")]
    [Parity("field:entitlements")]
    [Parity("field:authorizing_integration_owners")]
    [Parity("field:attachment_size_limit")]
    public async Task ExecuteAsync_GuildTextChannel_HandlerReceivesASlashCommandInTheGuildContext()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        Interaction? received = null;

        var result = await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(
                i =>
                {
                    received = i;
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            );

        var slash = Assert.IsType<SlashCommandInteraction>(received);
        Assert.Equal(result.InteractionId, slash.Id);
        Assert.Equal(discord.ApplicationId, slash.ApplicationId);
        Assert.False(string.IsNullOrEmpty(slash.Token));
        Assert.Equal(1, slash.Version);
        Assert.Equal("ping", slash.Data.Name);
        Assert.Equal(ApplicationCommandType.ChatInput, slash.Data.Type);
        Assert.NotEqual(0UL, slash.Data.Id);
        Assert.Null(slash.Data.GuildId);
        Assert.Empty(slash.Data.Options);
        Assert.Null(slash.Data.ResolvedData);

        Assert.Equal(guild.Id, slash.GuildId);
        Assert.Equal(guild.Id, slash.GuildReference!.Id);
        Assert.Equal("en-US", slash.GuildReference.Locale);
        Assert.Equal(guild.Id, slash.Guild!.Id); // the guild of a Gateway cache (M2-10, InteractionGuildTests)
        var channel = Assert.IsType<TextGuildChannel>(slash.Channel);
        Assert.Equal(general.Id, channel.Id);
        Assert.Equal("general", channel.Name);
        var user = Assert.IsType<GuildInteractionUser>(slash.User);
        Assert.Equal(alice, user.Id);
        Assert.Equal("alice", user.Username);
        Assert.Equal(guild.Id, user.GuildId);
        Assert.Equal((Permissions)FakeDiscordState.DefaultEveryonePermissions, user.Permissions);
        Assert.Equal((Permissions)FakeDiscordState.DefaultEveryonePermissions, slash.AppPermissions);
        Assert.Equal("en-US", slash.UserLocale);
        Assert.Equal("en-US", slash.GuildLocale);
        Assert.Empty(slash.Entitlements);
        Assert.Equal(
            guild.Id,
            Assert.Single(slash.AuthorizingIntegrationOwners, o => o.Key == ApplicationIntegrationType.GuildInstall).Value
        );
        Assert.Equal(InteractionContextType.Guild, slash.Context);
        Assert.Equal(20 * 1024 * 1024, slash.AttachmentSizeLimit); // the per-file limit the fake enforces (reference.mdx, M2-19)
        Assert.Empty(discord.Recorded.Requests);
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    [Parity("field:dm-context")]
    [Parity("field:app_permissions")]
    public async Task ExecuteAsync_DMWithTheBot_HandlerReceivesTheUserAndTheBotDMContext()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);
        SlashCommandInteraction? received = null;

        await discord
            .Interactions.SlashCommand("ping", alice, dm.Id)
            .ExecuteAsync(
                i =>
                {
                    received = (SlashCommandInteraction)i;
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            );

        Assert.NotNull(received);
        Assert.Null(received.GuildId);
        Assert.Null(received.GuildReference);
        Assert.Null(received.GuildLocale);
        Assert.IsNotType<GuildInteractionUser>(received.User);
        Assert.Equal(alice, received.User.Id);
        var channel = Assert.IsType<DMChannel>(received.Channel);
        Assert.Equal(dm.Id, channel.Id);
        Assert.Equal(alice, Assert.Single(channel.Users).Key);
        Assert.Equal(InteractionContextType.BotDMChannel, received.Context);
        Assert.Equal(0UL, received.AuthorizingIntegrationOwners[ApplicationIntegrationType.GuildInstall]);
        Assert.Equal(
            Permissions.EmbedLinks | Permissions.AttachFiles | Permissions.MentionEveryone | Permissions.UseExternalEmojis,
            received.AppPermissions
        );
    }

    [Fact]
    [Parity("field:app_permissions")]
    public async Task ExecuteAsync_AdministratorRoleAndOwner_GetEveryPermissionWhileOthersGetTheirRoles()
    {
        await using var discord = FakeDiscord.Create();
        var owner = discord.Seed.User("owner");
        var ownedGuild = discord.Seed.Guild("Owned", ownerId: owner);
        var guildId = ownedGuild.Id;
        var general = ownedGuild.TextChannel("general");
        var admin = discord.State.CreateRole(StateCaller.Fixture, new CreateRoleInput(guildId, "admin", Permissions: 1UL << 3)).Value.Id;
        var helper = discord.State.CreateRole(StateCaller.Fixture, new CreateRoleInput(guildId, "helper", Permissions: 1UL << 13)).Value.Id;
        var dave = discord.Seed.User("dave");
        var erin = discord.Seed.User("erin");
        discord.State.AddMember(StateCaller.Fixture, new AddMemberInput(guildId, dave, RoleIds: [admin])).ValueOrThrow();
        discord.State.AddMember(StateCaller.Fixture, new AddMemberInput(guildId, erin, RoleIds: [helper])).ValueOrThrow();

        async Task<Permissions> PermissionsOf(ulong user)
        {
            Permissions permissions = default;
            await discord
                .Interactions.SlashCommand("whoami", user, general.Id)
                .ExecuteAsync(
                    i =>
                    {
                        permissions = ((GuildInteractionUser)i.User).Permissions;
                        return Task.CompletedTask;
                    },
                    cancellationToken: Ct
                );
            return permissions;
        }

        var all = (Permissions)FakeDiscordState.AllPermissions;
        Assert.Equal(all, await PermissionsOf(owner));
        Assert.Equal(all, await PermissionsOf(dave));
        Assert.Equal((Permissions)(FakeDiscordState.DefaultEveryonePermissions | (1UL << 13)), await PermissionsOf(erin));
        Assert.True(all.HasFlag(Permissions.Administrator | Permissions.UseApplicationCommands));
    }

    [Fact]
    [Parity("field:locale")]
    public async Task ExecuteAsync_WithLocale_SendsTheUserLocaleAndKeepsTheGuildLocale()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        Interaction? received = null;

        await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .WithLocale("fr")
            .ExecuteAsync(
                i =>
                {
                    received = i;
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            );

        Assert.Equal("fr", received!.UserLocale);
        Assert.Equal("en-US", received.GuildLocale);
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_SameCommandTwice_KeepsTheCommandIdAndCreatesTwoInteractions()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var request = discord.Interactions.SlashCommand("ping", alice, general.Id);
        var seen = new List<SlashCommandInteraction>();

        Task Record(Interaction i)
        {
            seen.Add((SlashCommandInteraction)i);
            return Task.CompletedTask;
        }

        var first = await request.ExecuteAsync(Record, cancellationToken: Ct);
        var second = await request.ExecuteAsync(Record, cancellationToken: Ct);
        await discord.Interactions.SlashCommand("pong", alice, general.Id).ExecuteAsync(Record, cancellationToken: Ct);

        Assert.NotEqual(first.InteractionId, second.InteractionId);
        Assert.Equal(seen[0].Data.Id, seen[1].Data.Id);
        Assert.NotEqual(seen[0].Data.Id, seen[2].Data.Id);
        Assert.NotEqual(seen[0].Token, seen[1].Token);
        Assert.Equal(3, seen.Select(i => i.Token).Distinct().Count());
        Assert.All(seen, i => Assert.Matches("^[A-Za-z0-9_-]+$", i.Token));
    }

    [Fact]
    public async Task ExecuteAsync_ValueTaskHandler_RunsTheMethodGroup()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var calls = 0;

        ValueTask Handler(Interaction interaction)
        {
            calls++;
            return ValueTask.CompletedTask;
        }

        await discord.Interactions.SlashCommand("ping", alice, general.Id).ExecuteAsync(Handler, cancellationToken: Ct);

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task ExecuteAsync_HandlerThrows_PropagatesTheExceptionAndKeepsTheInteraction()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        ulong id = 0;

        var thrown = await Assert.ThrowsAsync<FormatException>(() =>
            discord
                .Interactions.SlashCommand("ping", alice, general.Id)
                .ExecuteAsync(
                    async i =>
                    {
                        id = i.Id;
                        await Task.Yield();
                        throw new FormatException("bot bug");
                    },
                    cancellationToken: Ct
                )
        );

        Assert.Equal("bot bug", thrown.Message);
        Assert.NotNull(discord.State.FindInteraction(id));
    }

    [Fact]
    public async Task ExecuteAsync_HandlerReturnsANullTask_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord.Interactions.SlashCommand("ping", alice, general.Id).ExecuteAsync(_ => null!, cancellationToken: Ct)
        );

        Assert.Contains("null task", thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_Committed_PublishesOneInteractionCreatedFactIndexedByToken()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var subscription = discord.State.SubscribeGateway();
        string? token = null;

        var result = await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(
                i =>
                {
                    token = i.Token;
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            );

        var created = Assert.IsType<InteractionCreated>(Assert.Single(Drain(subscription)));
        Assert.Equal(result.InteractionId, created.Creation.Interaction.Id);
        Assert.Equal(InteractionDelivery.Direct, created.Creation.Interaction.Delivery);
        Assert.Equal(general.Id, created.Creation.Interaction.ChannelId);
        Assert.Equal(result.InteractionId, discord.State.FindInteractionByToken(token!)!.Id);
    }

    [Fact]
    [Parity("harness:direct-gateway-transport")]
    public async Task ExecuteAsync_GatewayTransport_SendsTheInitialResponseThroughTheRestCallbackRoute()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        InteractionCallbackResponse? response = null;

        var result = await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(
                async i =>
                {
                    response = await i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        Assert.Null(response);
        var request = discord.Recorded.ShouldHaveRequestedOnce("POST /interactions/{interaction_id}/{interaction_token}/callback");
        Assert.Equal(
            result.InteractionId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            request.RouteParameters["interaction_id"]
        );
        Assert.Equal(System.Net.HttpStatusCode.NoContent, request.StatusCode);
        Assert.Equal(InteractionCallbackEntry.Rest, result.Callback!.Entry);
        Assert.Equal("pong", result.Response!.Content);
        Assert.Empty(result.RejectedCallbacks);
    }

    [Fact]
    [Parity("harness:direct-http-transport")]
    public async Task ExecuteAsync_HttpTransport_RespondsInlineOnceWithoutRestRequest()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var http = new InteractionExecutionOptions { Transport = InteractionTransport.Http };
        InteractionCallbackResponse? response = null;
        InvalidOperationException? second = null;
        global::NetCord.Gateway.Guild? receivedGuild = null;

        var result = await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(
                async i =>
                {
                    receivedGuild = i.Guild;
                    response = await i.SendResponseAsync(InteractionCallback.Message("pong"), withResponse: true, cancellationToken: Ct);
                    second = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                        i.SendResponseAsync(InteractionCallback.Message("again"), cancellationToken: Ct)
                    );
                },
                http,
                Ct
            );

        Assert.Null(response);
        Assert.NotNull(second);
        Assert.Null(receivedGuild);
        Assert.Empty(discord.Recorded.Requests);
        Assert.Equal(InteractionCallbackEntry.Inline, result.Callback!.Entry);
        Assert.Equal("pong", result.Response!.Content);
        Assert.Empty(result.RejectedCallbacks);
    }

    [Fact]
    public async Task ExecuteAsync_ExplicitClient_GivesItToTheInteraction()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var client = discord.CreateRestClient();
        RestMessage? sent = null;

        await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(
                async i => sent = await i.Channel.SendMessageAsync("from the channel", cancellationToken: Ct),
                new InteractionExecutionOptions { Client = client },
                Ct
            );

        Assert.Equal("from the channel", sent!.Content);
        discord.Recorded.ShouldHaveRequestedOnce($"POST /channels/{general.Id}/messages");
    }

    [Fact]
    public async Task ExecuteAsync_CanceledBeforeExecution_CreatesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var subscription = discord.State.SubscribeGateway();
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();
        var calls = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            discord
                .Interactions.SlashCommand("ping", alice, general.Id)
                .ExecuteAsync(
                    _ =>
                    {
                        calls++;
                        return Task.CompletedTask;
                    },
                    cancellationToken: canceled.Token
                )
        );

        Assert.Equal(0, calls);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public async Task ExecuteAsync_CanceledWhileTheHandlerRuns_AbandonsTheWaitOnly()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource<ulong>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = new CancellationTokenSource();

        var execution = discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(
                async i =>
                {
                    started.SetResult(i.Id);
                    await release.Task;
                },
                cancellationToken: cancellation.Token
            );
        var id = await started.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution);
        release.SetResult();
        Assert.NotNull(discord.State.FindInteraction(id));
    }

    [Fact]
    public async Task SlashCommandAndExecuteAsync_DisposedFake_ThrowObjectDisposedException()
    {
        var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var request = discord.Interactions.SlashCommand("ping", alice, general.Id);
        await discord.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => discord.Interactions.SlashCommand("ping", alice, general.Id));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => request.ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct));
    }
}
