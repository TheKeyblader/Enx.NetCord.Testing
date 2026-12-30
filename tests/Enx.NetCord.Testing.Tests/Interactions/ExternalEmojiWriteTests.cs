using System.Collections.Concurrent;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// The emoji of another guild written by an interaction (amendment 19B of ADR 0019, PAR-PERM-06B): without <c>USE_EXTERNAL_EMOJIS</c> in the
/// <c>app_permissions</c> the interaction was sent with, it becomes <c>:name:</c> and the message is written all the same. The permission is
/// documented for a response (<c>change-log.mdx</c>, 2022-06-29), its effect is a hypothesis (HE1 to HE6, UR-230).
/// </summary>
public sealed class ExternalEmojiWriteTests
{
    private const string CallbackRoute = "POST /interactions/{interaction_id}/{interaction_token}/callback";
    private const string EditOriginalRoute = "PATCH /webhooks/{webhook_id}/{webhook_token}/messages/@original";
    private const string EditMessageRoute = "PATCH /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}";
    private const string FollowupRoute = "POST /webhooks/{webhook_id}/{webhook_token}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [Parity("callback:4")]
    [Parity("field:app_permissions")]
    [Parity(CallbackRoute)]
    [InlineData(InteractionTransport.Gateway, false)]
    [InlineData(InteractionTransport.Gateway, true)]
    [InlineData(InteractionTransport.Http, false)]
    [InlineData(InteractionTransport.Http, true)]
    public async Task SendResponse_EmojisOfEveryOrigin_OnlyTheExternalOnesFollowTheAppPermissions(
        InteractionTransport transport,
        bool allowed
    )
    {
        await using var w = new World(allowed);

        var result = await w.Ping.ExecuteAsync(
            i => i.SendResponseAsync(InteractionCallback.Message(w.Emojis.Sent), cancellationToken: Ct),
            new InteractionExecutionOptions { Transport = transport },
            Ct
        );
        var read = await w.Rest.GetMessageAsync(w.General.Id, result.Response!.Id, cancellationToken: Ct);

        Assert.Empty(result.RejectedCallbacks);
        Assert.Equal((w.Expected(allowed), w.Expected(allowed)), (result.Response.Content, read.Content));
    }

    [Theory]
    [Parity("rule:followups")]
    [Parity("rule:original-response")]
    [Parity(FollowupRoute)]
    [Parity(EditOriginalRoute)]
    [Parity(EditMessageRoute)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TokenRoutes_FollowupAndEdits_FollowTheAppPermissions(bool allowed)
    {
        await using var w = new World(allowed);
        string[] written = [];

        await w.Ping.ExecuteAsync(
            async i =>
            {
                await i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
                var original = await i.ModifyResponseAsync(w.Rewrite, cancellationToken: Ct);
                var followup = await i.SendFollowupMessageAsync(w.Emojis.Sent, cancellationToken: Ct);
                var quiet = await i.SendFollowupMessageAsync("more", cancellationToken: Ct);
                var edited = await i.ModifyFollowupMessageAsync(quiet.Id, w.Rewrite, cancellationToken: Ct);
                written = [original.Content, followup.Content, edited.Content];
            },
            cancellationToken: Ct
        );

        Assert.Equal(Enumerable.Repeat(w.Expected(allowed), 3), written);
    }

    [Theory]
    [Parity("callback:5")]
    [Parity("rule:followup-after-defer")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompleteADeferredResponse_WithoutThePermission_IsReduced(bool byFollowup)
    {
        await using var w = new World(allowed: false);

        var result = await w.Ping.ExecuteAsync(
            async i =>
            {
                await i.SendResponseAsync(InteractionCallback.DeferredMessage(), cancellationToken: Ct);
                _ = byFollowup
                    ? await i.SendFollowupMessageAsync(w.Emojis.Sent, cancellationToken: Ct)
                    : await i.ModifyResponseAsync(w.Rewrite, cancellationToken: Ct);
            },
            cancellationToken: Ct
        );

        Assert.Equal(w.Emojis.Reduced, result.Response!.Content);
    }

    // The panel is an ordinary message of the bot, written with the opposite permission: the interaction that writes decides.
    [Theory]
    [Parity("callback:7")]
    [Parity(EditOriginalRoute)]
    [InlineData(InteractionTransport.Gateway, false)]
    [InlineData(InteractionTransport.Gateway, true)]
    [InlineData(InteractionTransport.Http, false)]
    public async Task UpdateMessage_ThenEditOriginal_FollowTheClickNotTheCreation(InteractionTransport transport, bool allowed)
    {
        await using var w = new World(!allowed);
        var panel = await w.PanelAsync(new() { Content = w.Emojis.Sent });
        Assert.Equal(w.Expected(!allowed), panel.Content);
        w.Grant(allowed);
        var (updated, edited) = (string.Empty, string.Empty);

        await w
            .Discord.Interactions.Button("go", w.Alice, panel.Id)
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(InteractionCallback.ModifyMessage(w.Rewrite), cancellationToken: Ct);
                    updated = (await w.Rest.GetMessageAsync(w.General.Id, panel.Id, cancellationToken: Ct)).Content;
                    edited = (await i.ModifyResponseAsync(w.Rewrite, cancellationToken: Ct)).Content;
                },
                new InteractionExecutionOptions { Transport = transport },
                Ct
            );

        Assert.Equal((w.Expected(allowed), w.Expected(allowed)), (updated, edited));
    }

    // Neither the 7 nor the edit sends the content: the text stored with the permission is not judged again (HE6).
    [Fact]
    [Parity("callback:7")]
    [Parity(EditOriginalRoute)]
    public async Task UpdateMessage_WithoutContent_LeavesTheStoredText()
    {
        await using var w = new World(allowed: true);
        var panel = await w.PanelAsync(new() { Content = w.Emojis.Sent });
        w.Grant(false);

        var result = await w
            .Discord.Interactions.Button("go", w.Alice, panel.Id)
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(InteractionCallback.ModifyMessage(m => m.Components = [World.Row()]), cancellationToken: Ct);
                    await i.ModifyResponseAsync(m => m.Flags = MessageFlags.SuppressEmbeds, cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        Assert.Equal(w.Emojis.Sent, result.Response!.Content);
    }

    // The value sent with the interaction is kept: what the bot gains or loses afterwards changes nothing for this token.
    [Theory]
    [Parity("field:app_permissions")]
    [Parity(FollowupRoute)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PermissionChangedAfterTheCreation_DoesNotChangeWhatTheInteractionWrites(bool allowedAtCreation)
    {
        await using var w = new World(allowedAtCreation);

        var result = await w.Ping.ExecuteAsync(
            async i =>
            {
                w.Grant(!allowedAtCreation);
                await i.SendResponseAsync(InteractionCallback.Message(w.Emojis.Sent), cancellationToken: Ct);
                await i.SendFollowupMessageAsync(w.Emojis.Sent, cancellationToken: Ct);
            },
            cancellationToken: Ct
        );

        var expected = w.Expected(allowedAtCreation);
        Assert.Equal((expected, expected), (result.Response!.Content, Assert.Single(result.Followups).Content));
    }

    [Theory]
    [Parity("rule:ephemeral")]
    [Parity("callback:4")]
    [Parity(FollowupRoute)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EphemeralMessages_FollowTheAppPermissionsLikeTheOthers(bool allowed)
    {
        await using var w = new World(allowed);
        InteractionMessageProperties Secret() => new() { Content = w.Emojis.Sent, Flags = MessageFlags.Ephemeral };

        var result = await w.Ping.ExecuteAsync(
            async i =>
            {
                await i.SendResponseAsync(InteractionCallback.Message(Secret()), cancellationToken: Ct);
                await i.SendFollowupMessageAsync(Secret(), cancellationToken: Ct);
            },
            cancellationToken: Ct
        );

        Assert.All([result.Response!, Assert.Single(result.Followups)], message =>
        {
            Assert.True(message.Flags.HasFlag(MessageFlags.Ephemeral));
            Assert.Equal(w.Expected(allowed), message.Content);
        });
    }

    [Theory]
    [Parity("callback:4")]
    [Parity("callback:7")]
    [Parity("component:10")]
    [Parity(FollowupRoute)]
    [Parity(EditOriginalRoute)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ComponentsV2_TextDisplaysAtAnyDepth_FollowTheAppPermissions(bool allowed)
    {
        await using var w = new World(allowed);
        IMessageComponentProperties[] Layout() =>
            [
                new TextDisplayProperties(w.Emojis.Sent),
                new ComponentContainerProperties([new TextDisplayProperties(w.Emojis.Sent)]),
                World.Row(),
            ];
        InteractionMessageProperties V2() => new() { Flags = MessageFlags.IsComponentsV2, Components = Layout() };
        RestMessage[] written = [];

        var shown = await w.Ping.ExecuteAsync(
            async i =>
            {
                await i.SendResponseAsync(InteractionCallback.Message(V2()), cancellationToken: Ct);
                written = [await i.GetResponseAsync(cancellationToken: Ct), await i.SendFollowupMessageAsync(V2(), cancellationToken: Ct)];
            },
            cancellationToken: Ct
        );
        await w
            .Discord.Interactions.Button("go", w.Alice, shown.Response!.Id)
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(InteractionCallback.ModifyMessage(m => m.Components = Layout()), cancellationToken: Ct);
                    var updated = await i.GetResponseAsync(cancellationToken: Ct);
                    var edited = await i.ModifyResponseAsync(m => m.Components = Layout(), cancellationToken: Ct);
                    written = [.. written, updated, edited];
                },
                cancellationToken: Ct
            );

        Assert.Equal(4, written.Length);
        Assert.All(written, message =>
        {
            Assert.Equal(w.Expected(allowed), Assert.IsType<TextDisplay>(message.Components[0]).Content);
            var container = Assert.IsType<ComponentContainer>(message.Components[1]);
            Assert.Equal(w.Expected(allowed), Assert.IsType<TextDisplay>(Assert.Single(container.Components)).Content);
        });
    }

    // The thread has no overwrite: the permission of its parent channel decides.
    [Theory]
    [Parity("callback:4")]
    [Parity("rule:followups")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InAThread_FollowsThePermissionOnTheParent(bool allowed)
    {
        await using var w = new World(allowed);
        var thread = w.General.Thread("talk", w.Alice);

        var result = await w
            .Discord.Interactions.SlashCommand("ping", w.Alice, thread.Id)
            .ExecuteAsync(w.RespondAndFollowUpAsync, cancellationToken: Ct);

        Assert.Equal((w.Expected(allowed), w.Expected(allowed)), (result.Response!.Content, Assert.Single(result.Followups).Content));
    }

    // The app_permissions of a private channel are fixed (receiving-and-responding.mdx): only those of the DM with the bot hold
    // USE_EXTERNAL_EMOJIS. Elsewhere the emoji of any guild is external, that of the application never is (HE4).
    [Theory]
    [Parity("callback:4")]
    [Parity("rule:followups")]
    [Parity("field:dm-context")]
    [InlineData("dm")]
    [InlineData("group")]
    [InlineData("group without the bot")]
    [InlineData("between")]
    public async Task InAPrivateChannel_OnlyTheDirectMessageOfTheBotKeepsTheEmojisOfGuilds(string place)
    {
        await using var w = new World(allowed: true);
        var bob = w.Discord.Seed.User("bob");
        var channel = place switch
        {
            "dm" => w.Discord.Seed.DMChannel(w.Alice),
            "group" => w.Discord.Seed.GroupDMChannel([w.Alice, bob]),
            "group without the bot" => w.Discord.Seed.GroupDMChannel([w.Alice, bob], withBot: false),
            _ => w.Discord.Seed.DMChannelBetween(w.Alice, bob),
        };
        InteractionRequest request = w.Discord.Interactions.SlashCommand("ping", w.Alice, channel.Id);
        if (place != "dm")
        {
            request = request.WithUserInstall();
        }

        var result = await request.ExecuteAsync(w.RespondAndFollowUpAsync, cancellationToken: Ct);

        var expected =
            place == "dm" ? w.Emojis.Sent : w.Emojis.Reduced.Replace($"<:wave:{w.Emojis.Wave}>", ":wave:", StringComparison.Ordinal);
        Assert.Equal((expected, expected), (result.Response!.Content, Assert.Single(result.Followups).Content));
    }

    // Without the bot: @everyone for an installed application (documented), the invoking user for a user installation (hypothesis). In each
    // case the other one holds the opposite.
    [Theory]
    [Parity("callback:4")]
    [Parity("rule:followups")]
    [Parity("field:authorizing_integration_owners")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task InAGuildWithoutTheBot_FollowsTheInvokerOrEveryone(bool userInstall, bool allowed)
    {
        await using var w = new World(allowed: false, withBot: false);
        InteractionRequest request = w.Ping;
        if (userInstall)
        {
            request = request.WithUserInstall();
        }
        else
        {
            w.Guild.InstallApplication();
        }

        w.Grant(w.Guild.Id, allowed != userInstall);
        w.Grant(w.Alice, allowed == userInstall);

        var result = await request.ExecuteAsync(w.RespondAndFollowUpAsync, cancellationToken: Ct);

        Assert.Equal((w.Expected(allowed), w.Expected(allowed)), (result.Response!.Content, Assert.Single(result.Followups).Content));
    }

    // The bot is a member, but only the user installation authorizes: the bot's own permissions count for nothing (hypothesis).
    [Theory]
    [Parity("callback:4")]
    [Parity("field:authorizing_integration_owners")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UserInstallCommandInAGuildOfTheBot_FollowsTheInvoker(bool invokerMay)
    {
        await using var w = new World(allowed: !invokerMay);
        w.Grant(w.Alice, invokerMay);
        await w.Rest.CreateGlobalApplicationCommandAsync(
            w.Discord.ApplicationId,
            new SlashCommandProperties("mine", "Mine") { IntegrationTypes = [ApplicationIntegrationType.UserInstall] },
            cancellationToken: Ct
        );

        var result = await w
            .Discord.Interactions.SlashCommand("mine", w.Alice, w.General.Id)
            .WithUserInstall()
            .ExecuteAsync(w.RespondAndFollowUpAsync, cancellationToken: Ct);

        var expected = w.Expected(invokerMay);
        Assert.Equal((expected, expected), (result.Response!.Content, Assert.Single(result.Followups).Content));
    }

    [Fact]
    [Parity("harness:gateway-dispatch")]
    [Parity("MESSAGE_CREATE")]
    public async Task DispatchAsync_Reduced_MessageCreateCarriesTheReducedText()
    {
        await using var w = new World(allowed: false);
        using var client = w.Discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages });
        var received = new ConcurrentQueue<string>();
        client.InteractionCreate += async i => await w.RespondAndFollowUpAsync(i);
        client.MessageCreate += message =>
        {
            received.Enqueue(message.Content);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await w.Discord.Gateway.WaitForReadyAsync(client, Ct);

        var result = await w.Ping.DispatchAsync(Ct);
        await w.Discord.Gateway.FlushAsync(Ct);

        Assert.Equal(w.Emojis.Reduced, result.Response!.Content);
        Assert.Equal([w.Emojis.Reduced, w.Emojis.Reduced], received);
    }

    [Fact]
    [Parity("callback:4")]
    public async Task AdministratorBotOfASeededGuild_KeepsEveryEmoji()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var emojis = Emojis.Seed(discord, guild);

        var result = await discord
            .Interactions.SlashCommand("ping", guild.Member("alice"), guild.TextChannel("general").Id)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message(emojis.Sent), cancellationToken: Ct), cancellationToken: Ct);

        Assert.Equal(emojis.Sent, result.Response!.Content);
    }

    /// <summary>An emoji of each origin, and the text that writes them all.</summary>
    private sealed record Emojis(ulong Party, ulong Dance, ulong Wave, ulong App)
    {
        private const ulong Unknown = 123456789012345678;

        public static Emojis Seed(FakeDiscord discord, SeededGuild guild)
        {
            var other = discord.Seed.Guild("Emojis");
            return new(
                other.Emoji("party"),
                other.Emoji("dance", options: new() { Animated = true }),
                guild.Emoji("wave"),
                discord.Seed.ApplicationEmoji("app")
            );
        }

        public string Sent => $"<:party:{Party}> <a:dance:{Dance}> <:wave:{Wave}> <:app:{App}> <:ghost:{Unknown}>";

        public string Reduced => $":party: :dance: <:wave:{Wave}> <:app:{App}> <:ghost:{Unknown}>";
    }

    /// <summary>A guild whose <c>@everyone</c> lacks <c>USE_EXTERNAL_EMOJIS</c>, and whose bot has it only when the test says so.</summary>
    private sealed class World : IAsyncDisposable
    {
        public World(bool allowed, bool withBot = true)
        {
            Discord = FakeDiscord.Create();
            Rest = Discord.CreateRestClient();
            Guild = Discord.Seed.Guild("Test", withBot: withBot, botPermissions: 0);
            General = Guild.TextChannel("general");
            Alice = Guild.Member("alice");
            Emojis = Emojis.Seed(Discord, Guild);

            Guild.SetRolePermissions(
                Guild.Id,
                Permissions.ViewChannel
                    | Permissions.SendMessages
                    | Permissions.SendMessagesInThreads
                    | Permissions.ReadMessageHistory
                    | Permissions.UseApplicationCommands
                    | Permissions.UseExternalApplications
            );
            if (withBot)
            {
                Grant(allowed);
            }
        }

        public FakeDiscord Discord { get; }

        public RestClient Rest { get; }

        public SeededGuild Guild { get; }

        public SeededTextChannel General { get; }

        public ulong Alice { get; }

        public Emojis Emojis { get; }

        public InteractionRequest Ping => Discord.Interactions.SlashCommand("ping", Alice, General.Id);

        public static ActionRowProperties Row() => new([new ButtonProperties("go", "Go", ButtonStyle.Primary)]);

        public string Expected(bool allowed) => allowed ? Emojis.Sent : Emojis.Reduced;

        /// <summary>Gives or takes the permission of the bot in the channel.</summary>
        public void Grant(bool allowed) => Grant(Discord.ApplicationId, allowed);

        public void Grant(ulong target, bool allowed) =>
            General.SetPermissionOverwrite(
                target,
                allow: allowed ? Permissions.UseExternalEmojis : 0,
                deny: allowed ? 0 : Permissions.UseExternalEmojis
            );

        public void Rewrite(MessageOptions options) => options.Content = Emojis.Sent;

        public async Task RespondAndFollowUpAsync(Interaction interaction)
        {
            await interaction.SendResponseAsync(InteractionCallback.Message(Emojis.Sent), cancellationToken: Ct);
            await interaction.SendFollowupMessageAsync(Emojis.Sent, cancellationToken: Ct);
        }

        public Task<RestMessage> PanelAsync(MessageProperties message)
        {
            message.Components = [Row()];
            return Rest.SendMessageAsync(General.Id, message, cancellationToken: Ct);
        }

        public async ValueTask DisposeAsync()
        {
            Rest.Dispose();
            await Discord.DisposeAsync();
        }
    }
}
