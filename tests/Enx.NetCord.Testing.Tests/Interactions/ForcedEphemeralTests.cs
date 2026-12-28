using System.Collections.Concurrent;
using System.Net;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using NetCord.Services.ApplicationCommands;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// The responses of an application the user installed, in a guild where it is not installed (M2-13E; ADR 0007, amendment 07D): without
/// <c>USE_EXTERNAL_APPS</c> (<c>permissions.mdx</c>), <c>SEND_MESSAGES</c> (<c>application.mdx</c>, « User Context ») or
/// <c>USE_APPLICATION_COMMANDS</c> (M2-11C; Discord's help center only: hypothesis, to confirm), they are ephemeral whatever their flags say.
/// </summary>
public sealed class ForcedEphemeralTests
{
    private const Permissions Default = (Permissions)1126971605503553;
    private const Permissions WithoutExternalApps = Default & ~Permissions.UseExternalApplications;
    private const Permissions WithoutSendMessages = Default & ~Permissions.SendMessages;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A guild where <c>@everyone</c> has the given permissions, owned by bob; alice is a plain member.</summary>
    private static (FakeDiscord Discord, SeededGuild Guild, ulong Channel, ulong Alice, ulong Bob) Seed(
        Permissions everyone = WithoutExternalApps,
        bool withBot = false
    )
    {
        var discord = FakeDiscord.Create();
        var bob = discord.Seed.User("bob");
        var guild = discord.Seed.Guild("Elsewhere", ownerId: bob, withBot: withBot);
        guild.SetRolePermissions(guild.Id, everyone);
        return (discord, guild, guild.TextChannel("lobby").Id, guild.Member("alice"), bob);
    }

    private static InteractionMessageProperties Panel(MessageFlags? flags = null) =>
        new()
        {
            Content = "Panel",
            Flags = flags,
            Components = [new ActionRowProperties([new ButtonProperties("join", "Join", ButtonStyle.Primary)])],
        };

    private static Task<InteractionResult> AnswerAsync(InteractionRequest request, InteractionCallbackProperties? callback = null) =>
        request.ExecuteAsync(
            i => i.SendResponseAsync(callback ?? InteractionCallback.Message(Panel()), cancellationToken: Ct),
            cancellationToken: Ct
        );

    private static bool IsEphemeral(RestMessage message) => message.Flags.HasFlag(MessageFlags.Ephemeral);

    [Theory]
    [Parity("rule:ephemeral")]
    [Parity("callback:4")]
    [InlineData((ulong)Default, false)]
    [InlineData((ulong)WithoutExternalApps, true)]
    [InlineData((ulong)WithoutSendMessages, true)]
    [InlineData((ulong)(Default & ~Permissions.UseApplicationCommands), true)]
    [InlineData((ulong)(WithoutExternalApps & WithoutSendMessages), true)]
    public async Task ExecuteAsync_PublicResponseOfAnExternalApplication_NeedsThePermissions(ulong everyone, bool forced)
    {
        var (discord, _, channel, alice, bob) = Seed((Permissions)everyone);
        await using var _ = discord;

        var ofAlice = await AnswerAsync(discord.Interactions.SlashCommand("game", alice, channel).WithUserInstall());
        var ofTheOwner = await AnswerAsync(discord.Interactions.SlashCommand("game", bob, channel).WithUserInstall());

        Assert.Equal(forced, IsEphemeral(ofAlice.Response!));
        Assert.Equal(forced, ofAlice.Callback!.IsEphemeral);
        Assert.False(IsEphemeral(ofTheOwner.Response!));
        Assert.False(ofTheOwner.Callback!.IsEphemeral);

        // Kept apart from the channel, like any ephemeral response.
        Assert.Equal(forced, discord.State.FindMessage(channel, ofAlice.Response!.Id) is null);
    }

    [Fact]
    [Parity("rule:ephemeral")]
    public async Task ExecuteAsync_PermissionOfARole_IsEnough()
    {
        var (discord, guild, channel, alice, _) = Seed();
        await using var _ = discord;
        guild.SetMemberRoles(alice, [guild.Role("trusted", options: new() { Permissions = Permissions.UseExternalApplications })]);

        Assert.False(
            IsEphemeral((await AnswerAsync(discord.Interactions.SlashCommand("game", alice, channel).WithUserInstall())).Response!)
        );
    }

    [Fact]
    [Parity("rule:ephemeral")]
    public async Task ExecuteAsync_MemberInTimeout_IsForcedEphemeral()
    {
        // A timeout leaves VIEW_CHANNEL and READ_MESSAGE_HISTORY alone (permissions.mdx, « Permissions For Timed Out Members »).
        var (discord, guild, channel, alice, _) = Seed(Default);
        await using var _ = discord;
        guild.SetMemberTimeout(alice, TimeSpan.FromMinutes(5));

        Assert.True(
            IsEphemeral((await AnswerAsync(discord.Interactions.SlashCommand("game", alice, channel).WithUserInstall())).Response!)
        );
    }

    [Theory]
    [Parity("rule:ephemeral")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_ApplicationInstalledInTheGuild_IsNotConcerned(bool withBot)
    {
        // "This only applies to apps not also installed to the server", whatever the installations the command allows.
        var (discord, guild, channel, alice, _) = Seed(withBot: withBot);
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        guild.InstallApplication();
        await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("mine", "Mine") { IntegrationTypes = [ApplicationIntegrationType.UserInstall] },
            cancellationToken: Ct
        );

        var result = await AnswerAsync(discord.Interactions.SlashCommand("mine", alice, channel).WithUserInstall());

        Assert.False(IsEphemeral(result.Response!));
    }

    [Fact]
    [Parity("rule:ephemeral")]
    public async Task ExecuteAsync_PrivateChannel_IsNotConcerned()
    {
        var (discord, _, _, alice, bob) = Seed();
        await using var _ = discord;
        ulong[] channels =
        [
            discord.Seed.DMChannel(alice).Id,
            discord.Seed.GroupDMChannel([alice, bob], "Raid").Id,
            discord.Seed.DMChannelBetween(alice, bob).Id,
        ];

        foreach (var channel in channels)
        {
            var result = await AnswerAsync(discord.Interactions.SlashCommand("game", alice, channel).WithUserInstall());
            Assert.False(IsEphemeral(result.Response!));
        }
    }

    [Theory]
    [Parity("rule:ephemeral")]
    [Parity("callback:5")]
    [Parity("rule:followups")]
    [Parity("rule:followup-after-defer")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendFollowupMessageAsync_ForcedInteraction_EveryMessageIsEphemeral(bool deferred)
    {
        var (discord, _, channel, alice, _) = Seed();
        await using var _ = discord;
        Interaction kept = null!;
        var executed = await discord
            .Interactions.SlashCommand("game", alice, channel)
            .WithUserInstall()
            .ExecuteAsync(
                async i =>
                {
                    kept = i;
                    await i.SendResponseAsync(
                        deferred ? InteractionCallback.DeferredMessage() : InteractionCallback.Message("one"),
                        cancellationToken: Ct
                    );
                },
                cancellationToken: Ct
            );
        Assert.True(executed.Callback!.IsEphemeral);

        // After a defer the first followup completes the response; the second is a new message.
        var first = await kept.SendFollowupMessageAsync("two", cancellationToken: Ct);
        var second = await kept.SendFollowupMessageAsync(
            new InteractionMessageProperties { Content = "three", Flags = MessageFlags.SuppressNotifications },
            cancellationToken: Ct
        );
        var original = await kept.GetResponseAsync(cancellationToken: Ct);

        Assert.Equal(deferred, first.Id == original.Id);
        Assert.All([original, first, second], message => Assert.True(IsEphemeral(message)));
        Assert.True(second.Flags.HasFlag(MessageFlags.SuppressNotifications));
        Assert.False(original.Flags.HasFlag(MessageFlags.Loading));
    }

    [Fact]
    [Parity("rule:ephemeral")]
    [Parity("interaction:3/button")]
    [Parity("callback:7")]
    public async Task ExecuteAsync_ClickOnAPublicResponse_IsJudgedByTheClicker()
    {
        // Hypothesis, to confirm (UR-199): as app_permissions, the rule reads who triggers this interaction, not who installed the application.
        var (discord, _, channel, alice, bob) = Seed();
        await using var _ = discord;
        var panel = await AnswerAsync(discord.Interactions.SlashCommand("game", bob, channel).WithUserInstall());

        var answered = await AnswerAsync(discord.Interactions.Button("join", alice, panel.Response!.Id));
        var byTheOwner = await AnswerAsync(discord.Interactions.Button("join", bob, panel.Response.Id));
        var updated = await AnswerAsync(
            discord.Interactions.Button("join", alice, panel.Response.Id),
            InteractionCallback.ModifyMessage(m => m.Content = "Updated")
        );

        Assert.True(IsEphemeral(answered.Response!));
        Assert.False(IsEphemeral(byTheOwner.Response!));

        // An update creates nothing: the message stays what it is.
        Assert.Equal((panel.Response.Id, "Updated"), (updated.Response!.Id, updated.Response.Content));
        Assert.False(IsEphemeral(updated.Response));
    }

    [Fact]
    [Parity("rule:ephemeral")]
    [Parity("interaction:5")]
    public async Task ExecuteAsync_ModalSubmission_IsForcedToo()
    {
        var (discord, _, channel, alice, _) = Seed();
        await using var _ = discord;

        var result = await AnswerAsync(
            discord.Interactions.ModalSubmit("form", alice, channel).WithUserInstall().WithText("name", "Alice")
        );

        Assert.True(IsEphemeral(result.Response!));
    }

    [Fact]
    [Parity("rule:ephemeral")]
    public async Task SendFollowupMessageAsync_PermissionGivenAfterTheCreation_StaysForced()
    {
        // Hypothesis, to confirm (UR-199): judged once, at the creation of the interaction, like app_permissions.
        var (discord, guild, channel, alice, _) = Seed();
        await using var _ = discord;
        Interaction kept = null!;
        await discord
            .Interactions.SlashCommand("game", alice, channel)
            .WithUserInstall()
            .ExecuteAsync(
                i =>
                {
                    kept = i;
                    return i.SendResponseAsync(InteractionCallback.Message("one"), cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        guild.SetRolePermissions(guild.Id, Default);

        Assert.True(IsEphemeral(await kept.SendFollowupMessageAsync("two", cancellationToken: Ct)));
        Assert.False(
            IsEphemeral((await AnswerAsync(discord.Interactions.SlashCommand("game", alice, channel).WithUserInstall())).Response!)
        );
    }

    [Fact]
    [Parity("rule:ephemeral")]
    [Parity("harness:gateway-dispatch")]
    [Parity("MESSAGE_CREATE")]
    public async Task DispatchAsync_ForcedResponse_IsDispatchedToTheBotAsAnEphemeralOne()
    {
        var (discord, _, channel, alice, _) = Seed();
        await using var _ = discord;
        using var client = discord.CreateGatewayClient(
            new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.DirectMessages }
        );
        var created = new ConcurrentQueue<Message>();
        client.InteractionCreate += async i => await i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
        client.MessageCreate += message =>
        {
            created.Enqueue(message);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var dispatched = await discord.Interactions.SlashCommand("ping", alice, channel).WithUserInstall().DispatchAsync(Ct);
        var result = await discord.Interactions.WaitForAsync(dispatched.InteractionId, r => r.Response is not null, Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.True(IsEphemeral(result.Response!));
        var message = Assert.Single(created);
        Assert.Equal(result.Response!.Id, message.Id);
        Assert.Null(message.GuildId);
        Assert.True(IsEphemeral(message));
    }

    [Fact]
    [Parity("rule:ephemeral")]
    [Parity("services:application-commands")]
    public async Task ExecuteAsync_ServicesHarness_ForcesTheAnswerOfTheModule()
    {
        var (discord, _, channel, alice, bob) = Seed();
        await using var _ = discord;
        var commands = new ApplicationCommandService<SlashCommandContext>();
        commands.AddModule<Services.UserInstallSlashModule>();
        await using var bot = await discord.Services().AddApplicationCommands(commands).BuildAsync(Ct);

        var ofAlice = await bot.ExecuteAsync(discord.Interactions.SlashCommand("whereami", alice, channel).WithUserInstall(), Ct);
        var ofTheOwner = await bot.ExecuteAsync(discord.Interactions.SlashCommand("whereami", bob, channel).WithUserInstall(), Ct);

        Assert.True(IsEphemeral(ofAlice.Interaction.Response!));
        Assert.False(IsEphemeral(ofTheOwner.Interaction.Response!));
    }

    [Fact]
    [Parity("rule:ephemeral")]
    [Parity("harness:direct-http-transport")]
    public async Task ExecuteAsync_InlineResponse_IsForcedToo()
    {
        var (discord, _, channel, alice, _) = Seed();
        await using var _ = discord;

        var result = await discord
            .Interactions.SlashCommand("game", alice, channel)
            .WithUserInstall()
            .ExecuteAsync(
                i => i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct),
                new InteractionExecutionOptions { Transport = InteractionTransport.Http },
                Ct
            );

        Assert.Equal(InteractionCallbackEntry.Inline, result.Callback!.Entry);
        Assert.True(result.Callback.IsEphemeral);
        Assert.DoesNotContain(result.Requests, r => r.StatusCode != HttpStatusCode.OK && r.StatusCode != HttpStatusCode.NoContent);
        Assert.True(IsEphemeral(result.Response!));
    }
}
