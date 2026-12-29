using System.Collections.Concurrent;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// What an interaction may not write (PAR-PERM-04, ADR 0019, § 2): without <c>MENTION_EVERYONE</c> in the <c>app_permissions</c> it was sent
/// with, <c>@everyone</c>, <c>@here</c> and the roles that are not mentionable mention nobody; when whoever these permissions come from has no
/// <c>SEND_TTS_MESSAGES</c>, <c>tts</c> is false. The message is written all the same. Hypotheses: <c>interactions.md</c>, « Permissions
/// d'écriture », to confirm (UR-210, step 3, cases a to f).
/// </summary>
public sealed class InteractionWritePermissionTests
{
    private const string CallbackRoute = "POST /interactions/{interaction_id}/{interaction_token}/callback";
    private const string EditOriginalRoute = "PATCH /webhooks/{webhook_id}/{webhook_token}/messages/@original";
    private const string EditMessageRoute = "PATCH /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}";
    private const string FollowupRoute = "POST /webhooks/{webhook_id}/{webhook_token}";

    private const Permissions Filtered = Permissions.MentionEveryone | Permissions.SendTtsMessages;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [Parity("callback:4")]
    [Parity("field:app_permissions")]
    [Parity(CallbackRoute)]
    [InlineData(InteractionTransport.Gateway, false)]
    [InlineData(InteractionTransport.Gateway, true)]
    [InlineData(InteractionTransport.Http, false)]
    [InlineData(InteractionTransport.Http, true)]
    public async Task SendResponse_MentionsAndTts_FollowTheAppPermissions(InteractionTransport transport, bool allowed)
    {
        await using var w = new World(allowed ? Filtered : 0);

        var result = await w
            .Discord.Interactions.SlashCommand("ping", w.Alice, w.General.Id)
            .ExecuteAsync(
                i => i.SendResponseAsync(InteractionCallback.Message(w.Loud()), cancellationToken: Ct),
                new InteractionExecutionOptions { Transport = transport },
                Ct
            );
        var read = await w.Rest.GetMessageAsync(w.General.Id, result.Response!.Id, cancellationToken: Ct);

        Assert.Equal(
            transport == InteractionTransport.Http ? InteractionCallbackEntry.Inline : InteractionCallbackEntry.Rest,
            result.Callback!.Entry
        );
        Assert.Empty(result.RejectedCallbacks);
        Assert.All([result.Response, read], message =>
        {
            w.AssertMentions(message, allowed);
            Assert.Equal(allowed, message.IsTts);
        });
    }

    [Theory]
    [Parity("callback:4")]
    [InlineData(Permissions.MentionEveryone)]
    [InlineData(Permissions.SendTtsMessages)]
    public async Task SendResponse_EachPermission_IsJudgedOnItsOwn(Permissions held)
    {
        await using var w = new World(held);

        var result = await w.RespondAsync(InteractionCallback.Message(w.Loud()));

        w.AssertMentions(result.Response!, held == Permissions.MentionEveryone);
        Assert.Equal(held == Permissions.SendTtsMessages, result.Response!.IsTts);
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
        await using var w = new World(allowed ? Filtered : 0);
        RestMessage[] written = [];

        await w.RunAsync(async i =>
        {
            await i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
            var original = await i.ModifyResponseAsync(w.Rewrite, cancellationToken: Ct);
            var followup = await i.SendFollowupMessageAsync(w.Loud(), cancellationToken: Ct);
            Assert.Equal(allowed, followup.IsTts);
            var quiet = await i.SendFollowupMessageAsync("more", cancellationToken: Ct);
            var edited = await i.ModifyFollowupMessageAsync(quiet.Id, w.Rewrite, cancellationToken: Ct);
            written = [original, followup, edited];
        });

        Assert.Equal(3, written.Length);
        Assert.All(written, message => w.AssertMentions(message, allowed));
    }

    [Theory]
    [Parity("callback:5")]
    [Parity("rule:followup-after-defer")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task CompleteADeferredResponse_FollowsTheAppPermissions(bool byFollowup, bool allowed)
    {
        await using var w = new World(allowed ? Filtered : 0);
        RestMessage completed = null!;

        await w.RunAsync(async i =>
        {
            await i.SendResponseAsync(InteractionCallback.DeferredMessage(), cancellationToken: Ct);
            completed = byFollowup
                ? await i.SendFollowupMessageAsync(w.Loud(), cancellationToken: Ct)
                : await i.ModifyResponseAsync(w.Rewrite, cancellationToken: Ct);
        });

        w.AssertMentions(completed, allowed);
    }

    // The panel is an ordinary message of the bot: the interaction that writes decides, though it did not create the message.
    [Theory]
    [Parity("callback:7")]
    [Parity(EditOriginalRoute)]
    [InlineData(InteractionTransport.Gateway, false)]
    [InlineData(InteractionTransport.Gateway, true)]
    [InlineData(InteractionTransport.Http, false)]
    [InlineData(InteractionTransport.Http, true)]
    public async Task UpdateMessage_ThenEditOriginal_FollowTheClickNotTheCreation(InteractionTransport transport, bool allowed)
    {
        await using var w = new World(allowed ? 0 : Filtered);
        var panel = await w.PanelAsync();
        w.AssertMentions(panel, !allowed);
        w.Grant(allowed ? Filtered : 0);
        RestMessage updated = null!;
        RestMessage edited = null!;

        await w
            .Discord.Interactions.Button("go", w.Alice, panel.Id)
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(InteractionCallback.ModifyMessage(w.Rewrite), cancellationToken: Ct);
                    updated = await w.Rest.GetMessageAsync(w.General.Id, panel.Id, cancellationToken: Ct);
                    edited = await i.ModifyResponseAsync(w.Rewrite, cancellationToken: Ct);
                },
                new InteractionExecutionOptions { Transport = transport },
                Ct
            );

        w.AssertMentions(updated, allowed);
        w.AssertMentions(edited, allowed);
    }

    [Theory]
    [Parity("callback:6")]
    [Parity(EditOriginalRoute)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditOriginal_AfterADeferredUpdate_FollowsTheAppPermissions(bool allowed)
    {
        await using var w = new World(allowed ? Filtered : 0);
        var panel = await w.PanelAsync();
        RestMessage edited = null!;

        await w
            .Discord.Interactions.Button("go", w.Alice, panel.Id)
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(InteractionCallback.DeferredModifyMessage, cancellationToken: Ct);
                    edited = await i.ModifyResponseAsync(w.Rewrite, cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        Assert.Equal(panel.Id, edited.Id);
        w.AssertMentions(edited, allowed);
    }

    // The value sent with the interaction is kept: what the bot gains or loses afterwards changes nothing for this token.
    [Theory]
    [Parity("field:app_permissions")]
    [Parity(CallbackRoute)]
    [Parity(FollowupRoute)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PermissionsChangedAfterTheCreation_DoNotChangeWhatTheInteractionMayWrite(bool allowedAtCreation)
    {
        await using var w = new World(allowedAtCreation ? Filtered : 0);
        RestMessage followup = null!;

        var result = await w.RunAsync(async i =>
        {
            w.Grant(allowedAtCreation ? 0 : Filtered);
            Assert.Equal(allowedAtCreation, i.AppPermissions.HasFlag(Permissions.MentionEveryone));
            await i.SendResponseAsync(InteractionCallback.Message(w.Loud()), cancellationToken: Ct);
            followup = await i.SendFollowupMessageAsync(w.Loud(), cancellationToken: Ct);
        });

        Assert.All([result.Response!, followup], message =>
        {
            w.AssertMentions(message, allowedAtCreation);
            Assert.Equal(allowedAtCreation, message.IsTts);
        });
    }

    [Fact]
    [Parity("field:app_permissions")]
    [Parity(FollowupRoute)]
    public async Task BotGoneAfterTheCreation_TheTokenKeepsItsPermissions()
    {
        await using var w = new World(Filtered);
        RestMessage followup = null!;

        await w.RunAsync(async i =>
        {
            await i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
            w.Guild.RemoveMember(w.Discord.ApplicationId);
            followup = await i.SendFollowupMessageAsync(w.Loud(), cancellationToken: Ct);
        });

        w.AssertMentions(followup, everyone: true);
        Assert.True(followup.IsTts);
    }

    // UR-210, 3.d: the app_permissions of a private channel are fixed and hold MENTION_EVERYONE (documented). They never hold
    // SEND_TTS_MESSAGES, a permission of guild channels: that the tts is kept is a hypothesis.
    [Theory]
    [Parity("callback:4")]
    [Parity("field:dm-context")]
    [InlineData("dm")]
    [InlineData("group")]
    [InlineData("between")]
    public async Task SendResponse_InAPrivateChannel_KeepsEveryoneAndTts(string place)
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");
        var channel = place switch
        {
            "dm" => discord.Seed.DMChannel(alice),
            "group" => discord.Seed.GroupDMChannel([alice, bob]),
            _ => discord.Seed.DMChannelBetween(alice, bob),
        };
        InteractionRequest request = discord.Interactions.SlashCommand("ping", alice, channel.Id);
        if (place != "dm")
        {
            request = request.WithUserInstall();
        }

        var result = await request.ExecuteAsync(
            i => i.SendResponseAsync(InteractionCallback.Message(Loud("@everyone")), cancellationToken: Ct),
            cancellationToken: Ct
        );

        Assert.True(result.Response!.MentionEveryone);
        Assert.True(result.Response.IsTts);
    }

    // UR-210, 3.e and 3.f. Without the bot, app_permissions are cut to four bits that never hold SEND_TTS_MESSAGES: the tts follows the same
    // holder as the mentions, read before the cut. An installed application: @everyone (documented), the permissions of the invoking user
    // counting for nothing. A user installation: the invoking user (hypothesis).
    [Theory]
    [Parity("callback:4")]
    [Parity("rule:followups")]
    [Parity("field:authorizing_integration_owners")]
    [InlineData(true, (Permissions)0, false, false)]
    [InlineData(true, Permissions.MentionEveryone, true, false)]
    [InlineData(true, Permissions.SendTtsMessages, false, true)]
    [InlineData(true, Filtered, true, true)]
    [InlineData(false, (Permissions)0, false, false)]
    [InlineData(false, Permissions.MentionEveryone, true, false)]
    [InlineData(false, Permissions.SendTtsMessages, false, true)]
    [InlineData(false, Filtered, true, true)]
    public async Task Write_InAGuildWithoutTheBot_FollowsTheInvokerOrEveryone(bool userInstall, Permissions held, bool everyone, bool tts)
    {
        await using var w = new World(0, withBot: false);
        InteractionRequest request = w.Discord.Interactions.SlashCommand("ping", w.Alice, w.General.Id);
        if (userInstall)
        {
            // Only Alice holds them, not @everyone.
            w.General.SetPermissionOverwrite(w.Alice, allow: held);
            request = request.WithUserInstall();
        }
        else
        {
            // Alice holds the opposite.
            w.Guild.InstallApplication();
            w.General.SetPermissionOverwrite(w.Guild.Id, allow: held);
            w.General.SetPermissionOverwrite(w.Alice, allow: Filtered & ~held, deny: held);
        }

        RestMessage followup = null!;
        Permissions sent = default;
        var result = await request.ExecuteAsync(
            async i =>
            {
                sent = i.AppPermissions;
                await i.SendResponseAsync(InteractionCallback.Message(w.Loud()), cancellationToken: Ct);
                followup = await i.SendFollowupMessageAsync(w.Loud(), cancellationToken: Ct);
            },
            cancellationToken: Ct
        );

        Assert.Equal(everyone ? Permissions.MentionEveryone : 0, sent);
        Assert.All([result.Response!, followup], message =>
        {
            w.AssertMentions(message, everyone);
            Assert.Equal(tts, message.IsTts);
        });
    }

    // The bot is a member, but only the user installation authorizes: the bot's own permissions count for nothing (hypothesis).
    [Theory]
    [Parity("callback:4")]
    [Parity("field:authorizing_integration_owners")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendResponse_UserInstallCommandInAGuildOfTheBot_FollowsTheInvoker(bool invokerMay)
    {
        await using var w = new World(invokerMay ? 0 : Filtered);
        w.General.SetPermissionOverwrite(w.Alice, allow: invokerMay ? Filtered : 0);
        await w.Rest.CreateGlobalApplicationCommandAsync(
            w.Discord.ApplicationId,
            new SlashCommandProperties("mine", "Mine") { IntegrationTypes = [ApplicationIntegrationType.UserInstall] },
            cancellationToken: Ct
        );

        var result = await w
            .Discord.Interactions.SlashCommand("mine", w.Alice, w.General.Id)
            .WithUserInstall()
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message(w.Loud()), cancellationToken: Ct), cancellationToken: Ct);

        w.AssertMentions(result.Response!, invokerMay);
        Assert.Equal(invokerMay, result.Response!.IsTts);
    }

    [Theory]
    [Parity("rule:ephemeral")]
    [Parity("callback:4")]
    [Parity(FollowupRoute)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EphemeralMessages_AreFilteredLikeTheOthers(bool allowed)
    {
        await using var w = new World(allowed ? Filtered : 0);
        RestMessage followup = null!;

        var result = await w.RunAsync(async i =>
        {
            await i.SendResponseAsync(InteractionCallback.Message(Secret()), cancellationToken: Ct);
            followup = await i.SendFollowupMessageAsync(Secret(), cancellationToken: Ct);
        });

        Assert.All([result.Response!, followup], message =>
        {
            Assert.True(message.Flags.HasFlag(MessageFlags.Ephemeral));
            w.AssertMentions(message, allowed);
            Assert.Equal(allowed, message.IsTts);
        });

        InteractionMessageProperties Secret()
        {
            var message = w.Loud();
            message.Flags = MessageFlags.Ephemeral;
            return message;
        }
    }

    // An ordinary message defaults to every mention: the permission still filters them when the callback names no allowed_mentions.
    [Theory]
    [Parity("callback:7")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpdateMessage_WithoutAllowedMentionsOnAnOrdinaryMessage_IsFilteredToo(bool allowed)
    {
        await using var w = new World(allowed ? Filtered : 0);
        var panel = await w.PanelAsync("panel");

        var result = await w
            .Discord.Interactions.Button("go", w.Alice, panel.Id)
            .ExecuteAsync(
                i => i.SendResponseAsync(InteractionCallback.ModifyMessage(m => m.Content = w.Content), cancellationToken: Ct),
                cancellationToken: Ct
            );

        Assert.Equal(panel.Id, result.Response!.Id);
        w.AssertMentions(result.Response, allowed);
    }

    // A timeout leaves VIEW_CHANNEL and READ_MESSAGE_HISTORY only: the bot still answers, without what it may no longer do.
    [Fact]
    [Parity("callback:4")]
    [Parity("field:app_permissions")]
    public async Task SendResponse_BotInTimeout_LosesTheMentionsAndTheTts()
    {
        await using var w = new World(Filtered);
        w.Guild.SetMemberTimeout(w.Discord.ApplicationId, TimeSpan.FromMinutes(5));

        var result = await w.RespondAsync(InteractionCallback.Message(w.Loud()));

        w.AssertMentions(result.Response!, everyone: false);
        Assert.False(result.Response!.IsTts);
    }

    [Theory]
    [Parity("callback:4")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendResponse_HereAlone_FollowsMentionEveryone(bool allowed)
    {
        await using var w = new World(allowed ? Permissions.MentionEveryone : 0);

        var result = await w.RespondAsync(InteractionCallback.Message(Loud("@here")));

        Assert.Equal("@here", result.Response!.Content);
        Assert.Equal(allowed, result.Response.MentionEveryone);
    }

    [Theory]
    [Parity("harness:gateway-dispatch")]
    [Parity("MESSAGE_CREATE")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DispatchAsync_Response_FollowsTheAppPermissionsInTheStateAndTheDispatch(bool allowed)
    {
        await using var w = new World(allowed ? Filtered : 0);
        using var client = w.Discord.CreateGatewayClient(
            new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.MessageContent }
        );
        var created = new ConcurrentQueue<Message>();
        client.InteractionCreate += async i => await i.SendResponseAsync(InteractionCallback.Message(w.Loud()), cancellationToken: Ct);
        client.MessageCreate += message =>
        {
            created.Enqueue(message);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await w.Discord.Gateway.WaitForReadyAsync(client, Ct);

        var result = await w.Discord.Interactions.SlashCommand("ping", w.Alice, w.General.Id).DispatchAsync(Ct);
        await w.Discord.Gateway.FlushAsync(Ct);

        Assert.All([result.Response!, Assert.Single(created)], message =>
        {
            w.AssertMentions(message, allowed);
            Assert.Equal(allowed, message.IsTts);
        });
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("callback:7")]
    public async Task AdministratorBotOfASeededGuild_WritesEverything()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var locked = guild.Role("Locked");
        var content = $"@everyone <@&{locked}>";
        var loud = Loud(content);
        loud.Components = [Row()];

        var shown = await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message(loud), cancellationToken: Ct), cancellationToken: Ct);
        var clicked = await discord
            .Interactions.Button("go", alice, shown.Response!.Id)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.ModifyMessage(m =>
                        {
                            m.Content = content + " again";
                            m.AllowedMentions = AllowedMentionsProperties.All;
                        }),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );

        Assert.True(shown.Response.IsTts);
        Assert.All([shown.Response, clicked.Response!], message =>
        {
            Assert.True(message.MentionEveryone);
            Assert.Equal([locked], message.MentionedRoleIds);
        });
    }

    private static ActionRowProperties Row() => new([new ButtonProperties("go", "Go", ButtonStyle.Primary)]);

    private static InteractionMessageProperties Loud(string content) =>
        new()
        {
            Content = content,
            Tts = true,
            AllowedMentions = AllowedMentionsProperties.All,
        };

    /// <summary>
    /// A guild where the bot has the permissions of <c>@everyone</c>, none of the two judged here, plus those the test grants it by an
    /// overwrite; Alice, and a role that is mentionable next to one that is not.
    /// </summary>
    private sealed class World : IAsyncDisposable
    {
        private readonly ulong _locked;
        private readonly ulong _open;

        public World(Permissions bot, bool withBot = true)
        {
            Discord = FakeDiscord.Create();
            Rest = Discord.CreateRestClient();
            Guild = Discord.Seed.Guild("Test", withBot: withBot, botPermissions: 0);
            General = Guild.TextChannel("general");
            Alice = Guild.Member("alice");
            _locked = Guild.Role("Locked");
            _open = Guild.Role("Open", options: new() { Mentionable = true });
            Guild.SetRolePermissions(
                Guild.Id,
                Permissions.ViewChannel
                    | Permissions.SendMessages
                    | Permissions.ReadMessageHistory
                    | Permissions.UseApplicationCommands
                    | Permissions.UseExternalApplications
            );
            if (withBot)
            {
                Grant(bot);
            }
        }

        public FakeDiscord Discord { get; }

        public RestClient Rest { get; }

        public SeededGuild Guild { get; }

        public SeededTextChannel General { get; }

        public ulong Alice { get; }

        public string Content => $"@everyone @here <@{Alice}> <@&{_locked}> <@&{_open}>";

        /// <summary>Replaces what the bot has in the channel beyond <c>@everyone</c>.</summary>
        public void Grant(Permissions bot) => General.SetPermissionOverwrite(Discord.ApplicationId, allow: bot, deny: Filtered & ~bot);

        public InteractionMessageProperties Loud() => InteractionWritePermissionTests.Loud(Content);

        public void Rewrite(MessageOptions options)
        {
            options.Content = Content;
            options.AllowedMentions = AllowedMentionsProperties.All;
        }

        public Task<RestMessage> PanelAsync(string? content = null) =>
            Rest.SendMessageAsync(General.Id, new() { Content = content ?? Content, Components = [Row()] }, cancellationToken: Ct);

        public Task<InteractionResult> RunAsync(Func<Interaction, Task> handler) =>
            Discord.Interactions.SlashCommand("ping", Alice, General.Id).ExecuteAsync(handler, cancellationToken: Ct);

        public Task<InteractionResult> RespondAsync(InteractionCallbackProperties callback) =>
            RunAsync(i => i.SendResponseAsync(callback, cancellationToken: Ct));

        /// <summary>The content and the users never change; <c>@everyone</c> and the role that is not mentionable depend on the permission.</summary>
        public void AssertMentions(RestMessage message, bool everyone)
        {
            Assert.Equal(Content, message.Content);
            Assert.Equal([Alice], message.MentionedUsers.Select(user => user.Id));
            Assert.Equal(everyone, message.MentionEveryone);
            Assert.Equal(everyone ? [_locked, _open] : [_open], message.MentionedRoleIds);
        }

        public async ValueTask DisposeAsync()
        {
            Rest.Dispose();
            await Discord.DisposeAsync();
        }
    }
}
