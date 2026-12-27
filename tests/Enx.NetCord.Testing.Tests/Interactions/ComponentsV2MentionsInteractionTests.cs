using System.Collections.Concurrent;
using Enx.NetCord.Testing.Tests.Rest.Messages;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// PAR-REST-MENTIONS-V2: the responses and followups of an interaction, and their edits, read the mentions of a Components V2 message from its
/// text displays, with the default of the message: users only for one the interaction created (<c>message.mdx</c>, « Default Settings »).
/// </summary>
public sealed class ComponentsV2MentionsInteractionTests
{
    private const string CallbackRoute = "POST /interactions/{interaction_id}/{interaction_token}/callback";
    private const string FollowupRoute = "POST /webhooks/{webhook_id}/{webhook_token}";
    private const string EditOriginalRoute = "PATCH /webhooks/{webhook_id}/{webhook_token}/messages/@original";
    private const string EditFollowupRoute = "PATCH /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(InteractionTransport.Gateway, false)]
    [InlineData(InteractionTransport.Gateway, true)]
    [InlineData(InteractionTransport.Http, false)]
    [Parity("callback:4")]
    [Parity(CallbackRoute)]
    public async Task SendResponse_ComponentsV2_MentionsTheUsersItsTextDisplaysName(InteractionTransport transport, bool ephemeral)
    {
        await using var discord = FakeDiscord.Create();
        var world = new ComponentsV2MentionWorld(discord);
        var flags = MessageFlags.IsComponentsV2 | (ephemeral ? MessageFlags.Ephemeral : default);

        var result = await discord
            .Interactions.SlashCommand("ping", world.Alice, world.Channel)
            .ExecuteAsync(
                i => i.SendResponseAsync(InteractionCallback.Message(V2(world.Layout(), flags)), cancellationToken: Ct),
                new InteractionExecutionOptions { Transport = transport },
                Ct
            );

        world.AssertUsersOnly(result.Response!);
    }

    [Fact]
    [Parity("callback:4")]
    public async Task SendResponse_ComponentsV2WithEverythingAllowed_MentionsEverythingItsTextDisplaysName()
    {
        await using var discord = FakeDiscord.Create();
        var world = new ComponentsV2MentionWorld(discord);
        var message = V2(world.Layout());
        message.AllowedMentions = AllowedMentionsProperties.All;

        var result = await discord
            .Interactions.SlashCommand("ping", world.Alice, world.Channel)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message(message), cancellationToken: Ct), cancellationToken: Ct);

        world.AssertEverything(result.Response!);
    }

    // The message the callback 7 updates decides the default: a panel posted by an interaction, or by the channel route.
    [Theory]
    [InlineData(InteractionTransport.Gateway, true)]
    [InlineData(InteractionTransport.Gateway, false)]
    [InlineData(InteractionTransport.Http, false)]
    [Parity("callback:7")]
    [Parity(EditOriginalRoute)]
    public async Task UpdateMessage_OfAComponentsV2Message_RebuildsTheMentionsFromTheNewComponents(
        InteractionTransport transport,
        bool postedByAnInteraction
    )
    {
        await using var discord = FakeDiscord.Create();
        var world = new ComponentsV2MentionWorld(discord);
        using var rest = discord.CreateRestClient();
        IMessageComponentProperties[] panel = [new TextDisplayProperties($"<@{world.Carol}>"), Row()];
        ulong message;
        if (postedByAnInteraction)
        {
            var command = await RespondAsync(discord, world, InteractionCallback.Message(V2(panel)));
            message = discord.Interactions.GetResult(command.Id).Response!.Id;
        }
        else
        {
            message = (await rest.SendMessageAsync(world.Channel, Channel(panel), cancellationToken: Ct)).Id;
        }

        RestMessage updated = null!;
        RestMessage edited = null!;
        await discord
            .Interactions.Button("go", world.Alice, message)
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(InteractionCallback.ModifyMessage(m => m.Components = world.Layout()), cancellationToken: Ct);
                    updated = await rest.GetMessageAsync(world.Channel, message, cancellationToken: Ct);
                    edited = await i.ModifyResponseAsync(m => m.Components = world.Layout(), cancellationToken: Ct);
                },
                new InteractionExecutionOptions { Transport = transport },
                Ct
            );

        if (postedByAnInteraction)
        {
            world.AssertUsersOnly(updated);
            world.AssertUsersOnly(edited);
        }
        else
        {
            world.AssertEverything(updated);
            world.AssertEverything(edited);
        }
    }

    [Fact]
    [Parity("callback:7")]
    public async Task UpdateMessage_TurningAClassicMessageIntoComponentsV2_ReadsTheMentionsFromTheComponents()
    {
        await using var discord = FakeDiscord.Create();
        var world = new ComponentsV2MentionWorld(discord);
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(
            world.Channel,
            new MessageProperties { Content = $"<@{world.Carol}>", Components = [Row()] },
            cancellationToken: Ct
        );

        await discord
            .Interactions.Button("go", world.Alice, sent.Id)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.ModifyMessage(m =>
                        {
                            m.Content = string.Empty;
                            m.Flags = MessageFlags.IsComponentsV2;
                            m.Components = world.Layout();
                        }),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );

        world.AssertEverything(await rest.GetMessageAsync(world.Channel, sent.Id, cancellationToken: Ct));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Parity("callback:5")]
    [Parity(EditOriginalRoute)]
    [Parity(FollowupRoute)]
    public async Task CompleteADeferredResponse_WithComponentsV2_MentionsTheUsersItsTextDisplaysName(bool byFollowup)
    {
        await using var discord = FakeDiscord.Create();
        var world = new ComponentsV2MentionWorld(discord);
        RestMessage completed = null!;

        await discord
            .Interactions.SlashCommand("ping", world.Alice, world.Channel)
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(InteractionCallback.DeferredMessage(), cancellationToken: Ct);
                    completed = byFollowup
                        ? await i.SendFollowupMessageAsync(V2(world.Layout()), cancellationToken: Ct)
                        : await i.ModifyResponseAsync(
                            m =>
                            {
                                m.Flags = MessageFlags.IsComponentsV2;
                                m.Components = world.Layout();
                            },
                            cancellationToken: Ct
                        );
                },
                cancellationToken: Ct
            );

        world.AssertUsersOnly(completed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Parity("rule:followups")]
    [Parity(FollowupRoute)]
    [Parity(EditFollowupRoute)]
    public async Task SendThenModifyFollowup_ComponentsV2_RebuildsTheMentions(bool ephemeral)
    {
        await using var discord = FakeDiscord.Create();
        var world = new ComponentsV2MentionWorld(discord);
        var interaction = await RespondAsync(discord, world, InteractionCallback.Message("pong"));
        var flags = MessageFlags.IsComponentsV2 | (ephemeral ? MessageFlags.Ephemeral : default);
        var message = V2(world.Layout(), flags);
        message.AllowedMentions = AllowedMentionsProperties.All;

        var followup = await interaction.SendFollowupMessageAsync(message, cancellationToken: Ct);
        var edited = await interaction.ModifyFollowupMessageAsync(followup.Id, m => m.Components = world.Layout(), cancellationToken: Ct);
        var silent = await interaction.ModifyFollowupMessageAsync(
            followup.Id,
            m =>
            {
                m.Components = world.Layout();
                m.AllowedMentions = AllowedMentionsProperties.None;
            },
            cancellationToken: Ct
        );
        var untouched = await interaction.ModifyFollowupMessageAsync(
            followup.Id,
            m => m.AllowedMentions = AllowedMentionsProperties.All,
            cancellationToken: Ct
        );

        world.AssertEverything(followup);
        world.AssertUsersOnly(edited);
        ComponentsV2MentionWorld.AssertOnly(silent);
        ComponentsV2MentionWorld.AssertOnly(untouched);
    }

    [Fact]
    [Parity("MESSAGE_CREATE")]
    [Parity("MESSAGE_UPDATE")]
    public async Task Dispatches_OfAComponentsV2Response_CarryTheMentionsOfItsTextDisplays()
    {
        await using var discord = FakeDiscord.Create();
        var world = new ComponentsV2MentionWorld(discord);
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

        var interaction = await RespondAsync(discord, world, InteractionCallback.Message(V2(world.Layout())));
        await interaction.ModifyResponseAsync(m => m.Components = ComponentsV2MentionWorld.Naming(world.Carol), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        world.AssertUsersOnly(Assert.Single(created));
        ComponentsV2MentionWorld.AssertOnly(Assert.Single(updated), world.Carol);
    }

    private static InteractionMessageProperties V2(
        IMessageComponentProperties[] components,
        MessageFlags flags = MessageFlags.IsComponentsV2
    ) => new() { Flags = flags, Components = components };

    private static MessageProperties Channel(IMessageComponentProperties[] components) =>
        new() { Flags = MessageFlags.IsComponentsV2, Components = components };

    private static ActionRowProperties Row() => new([new ButtonProperties("go", "Go", ButtonStyle.Primary)]);

    /// <summary>Runs a slash command answered with <paramref name="callback"/> and keeps its interaction for the token routes.</summary>
    private static async Task<Interaction> RespondAsync(
        FakeDiscord discord,
        ComponentsV2MentionWorld world,
        InteractionCallbackProperties callback
    )
    {
        Interaction kept = null!;
        await discord
            .Interactions.SlashCommand("ping", world.Alice, world.Channel)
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
}
