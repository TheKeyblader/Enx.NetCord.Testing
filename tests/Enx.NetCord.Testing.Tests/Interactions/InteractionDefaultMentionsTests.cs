using System.Collections.Concurrent;
using System.Text;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// PAR-INT-MENTIONS-01 (<c>message.mdx</c>, « Default Settings for Allowed Mentions »): without <c>allowed_mentions</c>, a message an
/// interaction created mentions users only, any other message mentions everything it names, and an edit applies the default of the message it
/// changes, whichever route makes it and whatever the creation allowed.
/// </summary>
public sealed class InteractionDefaultMentionsTests
{
    private const string EditOriginalRoute = "PATCH /webhooks/{webhook_id}/{webhook_token}/messages/@original";
    private const string EditMessageRoute = "PATCH /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}";
    private const string FollowupRoute = "POST /webhooks/{webhook_id}/{webhook_token}";
    private const string EditChannelMessageRoute = "PATCH /channels/{channel_id}/messages/{message_id}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(InteractionTransport.Gateway, false)]
    [InlineData(InteractionTransport.Gateway, true)]
    [InlineData(InteractionTransport.Http, false)]
    [Parity("callback:4")]
    [Parity("POST /interactions/{interaction_id}/{interaction_token}/callback")]
    public async Task SendResponse_WithoutAllowedMentions_MentionsUsersOnly(InteractionTransport transport, bool ephemeral)
    {
        await using var discord = FakeDiscord.Create();
        var world = new World(discord);

        var result = await discord
            .Interactions.SlashCommand("ping", world.Alice, world.Channel)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.Message(
                            new InteractionMessageProperties
                            {
                                Content = world.Content("hi"),
                                Flags = ephemeral ? MessageFlags.Ephemeral : null,
                            }
                        ),
                        cancellationToken: Ct
                    ),
                new InteractionExecutionOptions { Transport = transport },
                Ct
            );

        world.AssertUsersOnly(result.Response!, "hi");
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("interaction:5")]
    public async Task SendResponse_ToASubmittedModal_MentionsUsersOnly()
    {
        await using var discord = FakeDiscord.Create();
        var world = new World(discord);

        var result = await discord
            .Interactions.ModalSubmit("feedback", world.Alice, world.Channel)
            .ExecuteAsync(
                i => i.SendResponseAsync(InteractionCallback.Message(world.Content("thanks")), cancellationToken: Ct),
                cancellationToken: Ct
            );

        world.AssertUsersOnly(result.Response!, "thanks");
    }

    [Fact]
    [Parity("callback:4")]
    public async Task SendResponse_ToAButtonOfAnOrdinaryMessage_IsAMessageOfTheInteraction()
    {
        // The response to a component has type 0, like an ordinary message, and leaves the message of the button as it was.
        await using var discord = FakeDiscord.Create();
        var world = new World(discord);
        using var rest = discord.CreateRestClient();
        var panel = await rest.SendMessageAsync(world.Channel, Panel(world.Content("panel")), cancellationToken: Ct);

        var result = await discord
            .Interactions.Button("go", world.Alice, panel.Id)
            .ExecuteAsync(
                i => i.SendResponseAsync(InteractionCallback.Message(world.Content("hi")), cancellationToken: Ct),
                cancellationToken: Ct
            );

        Assert.Equal(MessageType.Default, result.Response!.Type);
        world.AssertUsersOnly(result.Response, "hi");
        world.AssertEverything(await rest.GetMessageAsync(world.Channel, panel.Id, cancellationToken: Ct), "panel");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Parity("callback:5")]
    [Parity("rule:followup-after-defer")]
    [Parity(EditOriginalRoute)]
    [Parity(FollowupRoute)]
    public async Task CompleteADeferredResponse_WithoutAllowedMentions_MentionsUsersOnly(bool byFollowup)
    {
        await using var discord = FakeDiscord.Create();
        var world = new World(discord);
        RestMessage completed = null!;

        var result = await discord
            .Interactions.SlashCommand("ping", world.Alice, world.Channel)
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(InteractionCallback.DeferredMessage(), cancellationToken: Ct);
                    completed = byFollowup
                        ? await i.SendFollowupMessageAsync(world.Content("done"), cancellationToken: Ct)
                        : await i.ModifyResponseAsync(m => m.Content = world.Content("done"), cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        Assert.Equal(result.Response!.Id, completed.Id);
        world.AssertUsersOnly(completed, "done");
        world.AssertUsersOnly(result.Response, "done");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Parity("rule:followups")]
    [Parity(FollowupRoute)]
    [Parity(EditMessageRoute)]
    public async Task SendThenModifyFollowup_WithoutAllowedMentions_MentionsUsersOnly(bool ephemeral)
    {
        await using var discord = FakeDiscord.Create();
        var world = new World(discord);
        var interaction = await world.RespondAsync(InteractionCallback.Message("pong"));

        var followup = await interaction.SendFollowupMessageAsync(
            new InteractionMessageProperties { Content = world.Content("more"), Flags = ephemeral ? MessageFlags.Ephemeral : null },
            cancellationToken: Ct
        );
        var edited = await interaction.ModifyFollowupMessageAsync(
            followup.Id,
            m => m.Content = world.Content("edited"),
            cancellationToken: Ct
        );

        world.AssertUsersOnly(followup, "more");
        world.AssertUsersOnly(edited, "edited");
    }

    // The message the callback 7 updates decides, not the callback: a panel posted by an interaction, or by the channel route.
    [Theory]
    [InlineData(InteractionTransport.Gateway, true)]
    [InlineData(InteractionTransport.Gateway, false)]
    [InlineData(InteractionTransport.Http, true)]
    [InlineData(InteractionTransport.Http, false)]
    [Parity("callback:7")]
    [Parity(EditOriginalRoute)]
    public async Task UpdateMessage_WithoutAllowedMentions_FollowsTheDefaultOfTheMessageItUpdates(
        InteractionTransport transport,
        bool postedByAnInteraction
    )
    {
        await using var discord = FakeDiscord.Create();
        var world = new World(discord);
        using var rest = discord.CreateRestClient();
        ulong panel;
        if (postedByAnInteraction)
        {
            var command = await world.RespondAsync(
                InteractionCallback.Message(new InteractionMessageProperties { Content = "panel", Components = [Row()] })
            );
            panel = discord.Interactions.GetResult(command.Id).Response!.Id;
        }
        else
        {
            panel = (await rest.SendMessageAsync(world.Channel, Panel("panel"), cancellationToken: Ct)).Id;
        }

        RestMessage updated = null!;
        RestMessage edited = null!;
        var result = await discord
            .Interactions.Button("go", world.Alice, panel)
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(
                        InteractionCallback.ModifyMessage(m => m.Content = world.Content("picked")),
                        cancellationToken: Ct
                    );
                    updated = await rest.GetMessageAsync(world.Channel, panel, cancellationToken: Ct);
                    edited = await i.ModifyResponseAsync(m => m.Content = world.Content("confirmed"), cancellationToken: Ct);
                },
                new InteractionExecutionOptions { Transport = transport },
                Ct
            );

        Assert.Equal(
            transport == InteractionTransport.Http ? InteractionCallbackEntry.Inline : InteractionCallbackEntry.Rest,
            result.Callback!.Entry
        );
        if (postedByAnInteraction)
        {
            world.AssertUsersOnly(updated, "picked");
            world.AssertUsersOnly(edited, "confirmed");
        }
        else
        {
            world.AssertEverything(updated, "picked");
            world.AssertEverything(edited, "confirmed");
        }
    }

    [Fact]
    [Parity("callback:7")]
    public async Task UpdateMessage_WithoutContent_KeepsTheMentionsTheCreationAllowed()
    {
        await using var discord = FakeDiscord.Create();
        var world = new World(discord);
        using var rest = discord.CreateRestClient();
        var command = await world.RespondAsync(
            InteractionCallback.Message(
                new InteractionMessageProperties
                {
                    Content = world.Content("panel"),
                    AllowedMentions = AllowedMentionsProperties.All,
                    Components = [Row()],
                }
            )
        );
        var panel = discord.Interactions.GetResult(command.Id).Response!.Id;

        await discord
            .Interactions.Button("go", world.Alice, panel)
            .ExecuteAsync(
                i => i.SendResponseAsync(InteractionCallback.ModifyMessage(m => m.Components = []), cancellationToken: Ct),
                cancellationToken: Ct
            );

        var read = await rest.GetMessageAsync(world.Channel, panel, cancellationToken: Ct);
        Assert.Empty(read.Components);
        world.AssertEverything(read, "panel");
    }

    // The allowances of the creation are not kept: every edit without allowed_mentions goes back to the default of the message.
    [Theory]
    [InlineData("original")]
    [InlineData("token")]
    [InlineData("channel")]
    [Parity("rule:original-response")]
    [Parity(EditOriginalRoute)]
    [Parity(EditMessageRoute)]
    [Parity(EditChannelMessageRoute)]
    public async Task EditOfAResponse_CreatedWithEverythingAllowed_GoesBackToUsersOnly(string route)
    {
        await using var discord = FakeDiscord.Create();
        var world = new World(discord);
        using var rest = discord.CreateRestClient();
        var interaction = await world.RespondAsync(
            InteractionCallback.Message(
                new InteractionMessageProperties { Content = world.Content("hi"), AllowedMentions = AllowedMentionsProperties.All }
            )
        );
        var created = discord.Interactions.GetResult(interaction.Id).Response!;

        var plain = await EditAsync("plain", null);
        var allowed = await EditAsync("allowed", AllowedMentionsProperties.All);
        var again = await EditAsync("again", null);

        world.AssertEverything(created, "hi");
        world.AssertUsersOnly(plain, "plain");
        world.AssertEverything(allowed, "allowed");
        world.AssertUsersOnly(again, "again");

        async Task<RestMessage> EditAsync(string text, AllowedMentionsProperties? mentions)
        {
            return route switch
            {
                "original" => await interaction.ModifyResponseAsync(Change, cancellationToken: Ct),
                "token" => await interaction.ModifyFollowupMessageAsync(created.Id, Change, cancellationToken: Ct),
                _ => await rest.ModifyMessageAsync(world.Channel, created.Id, Change, cancellationToken: Ct),
            };

            void Change(MessageOptions options)
            {
                options.Content = world.Content(text);
                options.AllowedMentions = mentions;
            }
        }
    }

    [Fact]
    [Parity("callback:4")]
    [Parity(FollowupRoute)]
    public async Task ExplicitAllowedMentions_OnAMessageOfAnInteraction_DecideAlone()
    {
        await using var discord = FakeDiscord.Create();
        var world = new World(discord);
        var interaction = await world.RespondAsync(
            InteractionCallback.Message(
                new InteractionMessageProperties
                {
                    Content = world.Content("role"),
                    AllowedMentions = new AllowedMentionsProperties
                    {
                        Everyone = false,
                        AllowedRoles = [world.Role],
                        AllowedUsers = [],
                    },
                }
            )
        );

        var silent = await interaction.SendFollowupMessageAsync(
            new InteractionMessageProperties { Content = world.Content("silent"), AllowedMentions = AllowedMentionsProperties.None },
            cancellationToken: Ct
        );

        var response = discord.Interactions.GetResult(interaction.Id).Response!;
        Assert.Empty(response.MentionedUsers);
        Assert.Equal([world.Role], response.MentionedRoleIds);
        Assert.False(response.MentionEveryone);
        World.AssertNothing(silent);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity(EditChannelMessageRoute)]
    public async Task OrdinaryMessage_WithoutAllowedMentions_MentionsEverything()
    {
        await using var discord = FakeDiscord.Create();
        var world = new World(discord);
        using var rest = discord.CreateRestClient();

        var sent = await rest.SendMessageAsync(world.Channel, world.Content("sent"), cancellationToken: Ct);
        var silent = await rest.ModifyMessageAsync(
            world.Channel,
            sent.Id,
            m =>
            {
                m.Content = world.Content("silent");
                m.AllowedMentions = AllowedMentionsProperties.None;
            },
            cancellationToken: Ct
        );
        var edited = await rest.ModifyMessageAsync(world.Channel, sent.Id, m => m.Content = world.Content("edited"), cancellationToken: Ct);

        world.AssertEverything(sent, "sent");
        World.AssertNothing(silent);
        world.AssertEverything(edited, "edited");
    }

    // NetCord never writes null nor an empty object: these bodies are sent by hand.
    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [Parity("callback:4")]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task RawAllowedMentions_NullIsTheDefaultAndAnEmptyObjectMentionsNothing(string allowedMentions)
    {
        await using var discord = FakeDiscord.Create();
        var world = new World(discord);
        using var rest = discord.CreateRestClient();
        var message = $$"""{"content":"{{world.Content("raw")}}","allowed_mentions":{{allowedMentions}}}""";

        await PostAsync($"/channels/{world.Channel}/messages", message);
        var ordinary = Assert.Single(await rest.GetMessagesAsync(world.Channel).ToListAsync(Ct));
        var result = await discord
            .Interactions.SlashCommand("ping", world.Alice, world.Channel)
            .ExecuteAsync(
                i => PostAsync($"/interactions/{i.Id}/{i.Token}/callback", $"{{\"type\":4,\"data\":{message}}}"),
                cancellationToken: Ct
            );

        if (allowedMentions == "null")
        {
            world.AssertEverything(ordinary, "raw");
            world.AssertUsersOnly(result.Response!, "raw");
        }
        else
        {
            Assert.All([ordinary, result.Response!], World.AssertNothing);
        }

        async Task PostAsync(FormattableString route, string json)
        {
            using var body = new StringContent(json, Encoding.UTF8, "application/json");
            await using var stream = await rest.SendRequestAsync(HttpMethod.Post, body, route, cancellationToken: Ct);
        }
    }

    [Fact]
    [Parity("MESSAGE_CREATE")]
    [Parity("MESSAGE_UPDATE")]
    public async Task Dispatches_OfAMessageOfAnInteraction_CarryTheDefaultMentions()
    {
        await using var discord = FakeDiscord.Create();
        var world = new World(discord);
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages });
        var created = new ConcurrentQueue<Message>();
        var updated = new ConcurrentQueue<Message>();
        client.MessageCreate += message =>
        {
            created.Enqueue(message);
            return default;
        };
        client.MessageUpdate += message =>
        {
            updated.Enqueue(message);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var interaction = await world.RespondAsync(InteractionCallback.Message(world.Content("hi")));
        await interaction.ModifyResponseAsync(m => m.Content = world.Content("edited"), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        world.AssertUsersOnly(Assert.Single(created), "hi");
        world.AssertUsersOnly(Assert.Single(updated), "edited");
    }

    private static ActionRowProperties Row() => new([new ButtonProperties("go", "Go", ButtonStyle.Primary)]);

    private static MessageProperties Panel(string content) => new() { Content = content, Components = [Row()] };

    /// <summary>A guild with a channel, Alice and a role, and a content that names Alice, the role and everyone.</summary>
    private sealed class World
    {
        private readonly FakeDiscord _discord;

        public World(FakeDiscord discord)
        {
            _discord = discord;
            var guild = discord.Seed.Guild("Test");
            Channel = guild.TextChannel("general").Id;
            Alice = guild.Member("alice");
            Role = guild.Role("Team");
        }

        public ulong Channel { get; }

        public ulong Alice { get; }

        public ulong Role { get; }

        public string Content(string text) => $"{text} <@{Alice}> <@&{Role}> @everyone";

        /// <summary>Runs a slash command answered with <paramref name="callback"/> and keeps its interaction for the token routes.</summary>
        public async Task<Interaction> RespondAsync(InteractionCallbackProperties callback)
        {
            Interaction kept = null!;
            await _discord
                .Interactions.SlashCommand("ping", Alice, Channel)
                .ExecuteAsync(
                    i =>
                    {
                        kept = i;
                        return i.SendResponseAsync(callback, cancellationToken: Ct);
                    },
                    cancellationToken: Ct
                );
            return kept;
        }

        public static void AssertNothing(RestMessage message)
        {
            Assert.Empty(message.MentionedUsers);
            Assert.Empty(message.MentionedRoleIds);
            Assert.False(message.MentionEveryone);
        }

        public void AssertUsersOnly(RestMessage message, string text)
        {
            Assert.Equal(Content(text), message.Content);
            Assert.Equal([Alice], message.MentionedUsers.Select(user => user.Id));
            Assert.Empty(message.MentionedRoleIds);
            Assert.False(message.MentionEveryone);
        }

        public void AssertEverything(RestMessage message, string text)
        {
            Assert.Equal(Content(text), message.Content);
            Assert.Equal([Alice], message.MentionedUsers.Select(user => user.Id));
            Assert.Equal([Role], message.MentionedRoleIds);
            Assert.True(message.MentionEveryone);
        }
    }
}
