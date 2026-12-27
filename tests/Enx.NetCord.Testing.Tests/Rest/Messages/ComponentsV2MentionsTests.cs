using System.Collections.Concurrent;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Messages.MessagesTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Messages;

/// <summary>
/// PAR-REST-MENTIONS-V2 (<c>message.mdx</c>, « Allowed Mentions Object » and « Edit Message »): a Components V2 message has no content, so its
/// mentions are read from its text displays, at creation and at each edit that sends its components.
/// </summary>
public sealed class ComponentsV2MentionsTests
{
    private const string CreateRoute = "POST /channels/{channel_id}/messages";
    private const string EditRoute = "PATCH /channels/{channel_id}/messages/{message_id}";

    [Fact]
    [Parity(CreateRoute)]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    [Parity("component:10")]
    public async Task SendMessageAsync_ComponentsV2_MentionsWhatEveryTextDisplayNamesInDocumentOrder()
    {
        await using var discord = FakeDiscord.Create();
        var world = new ComponentsV2MentionWorld(discord);
        using var rest = discord.CreateRestClient();

        var sent = await rest.SendMessageAsync(world.Channel, V2(world.Layout()), cancellationToken: Ct);
        var read = await rest.GetMessageAsync(world.Channel, sent.Id, cancellationToken: Ct);

        world.AssertEverything(sent);
        world.AssertEverything(read);
    }

    [Fact]
    [Parity(CreateRoute)]
    public async Task SendMessageAsync_ComponentsV2WithRestrictiveAllowedMentions_MentionsOnlyWhatTheyLetThrough()
    {
        await using var discord = FakeDiscord.Create();
        var world = new ComponentsV2MentionWorld(discord);
        using var rest = discord.CreateRestClient();
        var message = V2(world.Layout());
        message.AllowedMentions = new AllowedMentionsProperties
        {
            Everyone = false,
            AllowedRoles = [],
            AllowedUsers = [world.Alice],
        };

        var sent = await rest.SendMessageAsync(world.Channel, message, cancellationToken: Ct);

        ComponentsV2MentionWorld.AssertOnly(sent, world.Alice);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity(EditRoute)]
    public async Task ModifyMessageAsync_ComponentsOfAClassicMessage_LeavesItsMentions()
    {
        await using var discord = FakeDiscord.Create();
        var world = new ComponentsV2MentionWorld(discord);
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(
            world.Channel,
            new MessageProperties
            {
                Content = $"<@{world.Alice}>",
                AllowedMentions = AllowedMentionsProperties.None,
                Components = [Row($"<@{world.Carol}>")],
            },
            cancellationToken: Ct
        );

        var edited = await rest.ModifyMessageAsync(
            world.Channel,
            sent.Id,
            m => m.Components = [Row($"<@{world.Bob}>")],
            cancellationToken: Ct
        );

        ComponentsV2MentionWorld.AssertOnly(sent);
        // A rebuild would mention Alice, whom the content names: the edit of the components rebuilds nothing.
        ComponentsV2MentionWorld.AssertOnly(edited);
    }

    [Fact]
    [Parity(EditRoute)]
    public async Task ModifyMessageAsync_ComponentsOfAComponentsV2Message_RebuildsTheMentionsWithTheDefaultOrTheAllowances()
    {
        await using var discord = FakeDiscord.Create();
        var world = new ComponentsV2MentionWorld(discord);
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(world.Channel, V2(ComponentsV2MentionWorld.Naming(world.Carol)), cancellationToken: Ct);

        var silent = await rest.ModifyMessageAsync(
            world.Channel,
            sent.Id,
            m =>
            {
                m.Components = world.Layout();
                m.AllowedMentions = AllowedMentionsProperties.None;
            },
            cancellationToken: Ct
        );
        var edited = await rest.ModifyMessageAsync(world.Channel, sent.Id, m => m.Components = world.Layout(), cancellationToken: Ct);

        ComponentsV2MentionWorld.AssertOnly(sent, world.Carol);
        ComponentsV2MentionWorld.AssertOnly(silent);
        world.AssertEverything(edited);
    }

    [Fact]
    [Parity(EditRoute)]
    public async Task ModifyMessageAsync_ComponentsV2WithoutContentNorComponents_KeepsTheMentions()
    {
        await using var discord = FakeDiscord.Create();
        var world = new ComponentsV2MentionWorld(discord);
        using var rest = discord.CreateRestClient();
        var message = V2(world.Layout());
        message.AllowedMentions = AllowedMentionsProperties.None;
        var sent = await rest.SendMessageAsync(world.Channel, message, cancellationToken: Ct);

        var edited = await rest.ModifyMessageAsync(
            world.Channel,
            sent.Id,
            m =>
            {
                m.Flags = MessageFlags.SuppressEmbeds;
                m.AllowedMentions = AllowedMentionsProperties.All;
            },
            cancellationToken: Ct
        );

        Assert.NotNull(edited.EditedAt);
        ComponentsV2MentionWorld.AssertOnly(edited);
    }

    // Hypothesis, to confirm (UR-163): an empty content sent alone to a V2 message reads its stored components again.
    [Fact]
    [Parity(EditRoute)]
    public async Task ModifyMessageAsync_EmptyContentAloneOnAComponentsV2Message_ReadsTheStoredComponentsAgain()
    {
        await using var discord = FakeDiscord.Create();
        var world = new ComponentsV2MentionWorld(discord);
        using var rest = discord.CreateRestClient();
        var message = V2(world.Layout());
        message.AllowedMentions = AllowedMentionsProperties.None;
        var sent = await rest.SendMessageAsync(world.Channel, message, cancellationToken: Ct);

        var edited = await rest.ModifyMessageAsync(world.Channel, sent.Id, m => m.Content = string.Empty, cancellationToken: Ct);

        ComponentsV2MentionWorld.AssertOnly(sent);
        world.AssertEverything(edited);
    }

    [Fact]
    [Parity(EditRoute)]
    public async Task ModifyMessageAsync_TurningAMessageIntoComponentsV2_ReadsTheMentionsFromTheComponents()
    {
        await using var discord = FakeDiscord.Create();
        var world = new ComponentsV2MentionWorld(discord);
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(world.Channel, $"<@{world.Carol}>", cancellationToken: Ct);

        var edited = await rest.ModifyMessageAsync(
            world.Channel,
            sent.Id,
            m =>
            {
                m.Content = string.Empty;
                m.Flags = MessageFlags.IsComponentsV2;
                m.Components = world.Layout();
            },
            cancellationToken: Ct
        );

        ComponentsV2MentionWorld.AssertOnly(sent, world.Carol);
        Assert.Empty(edited.Content);
        world.AssertEverything(edited);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Parity(CreateRoute)]
    [Parity(EditRoute)]
    public async Task SendMessageAsync_ComponentsV2Reply_MentionsItsTextsThenTheAuthorItPings(bool ping)
    {
        await using var discord = FakeDiscord.Create();
        var world = new ComponentsV2MentionWorld(discord);
        using var rest = discord.CreateRestClient();
        var target = await rest.SendMessageAsync(world.Channel, "target", cancellationToken: Ct);
        var message = V2(ComponentsV2MentionWorld.Naming(world.Bob));
        message.MessageReference = MessageReferenceProperties.Reply(target.Id);
        message.AllowedMentions = new AllowedMentionsProperties { ReplyMention = ping };

        var reply = await rest.SendMessageAsync(world.Channel, message, cancellationToken: Ct);
        var edited = await rest.ModifyMessageAsync(
            world.Channel,
            reply.Id,
            m => m.Components = ComponentsV2MentionWorld.Naming(world.Alice),
            cancellationToken: Ct
        );

        ulong[] replied = ping ? [discord.ApplicationId] : [];
        ComponentsV2MentionWorld.AssertOnly(reply, [world.Bob, .. replied]);
        ComponentsV2MentionWorld.AssertOnly(edited, [world.Alice, .. replied]);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("component:10")]
    public async Task SeedMessage_ComponentsV2_MentionsWhatItsTextDisplaysName()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        var seeded = general.Message(
            string.Empty,
            discord.ApplicationId,
            options: new() { ComponentsV2 = true, Components = ComponentsV2MentionWorld.Naming(alice) }
        );

        ComponentsV2MentionWorld.AssertOnly(await rest.GetMessageAsync(general.Id, seeded, cancellationToken: Ct), alice);
    }

    [Fact]
    [Parity("MESSAGE_CREATE")]
    [Parity("MESSAGE_UPDATE")]
    public async Task Dispatches_OfAComponentsV2Message_CarryTheMentionsOfItsTextDisplays()
    {
        await using var discord = FakeDiscord.Create();
        var world = new ComponentsV2MentionWorld(discord);
        using var rest = discord.CreateRestClient();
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

        var sent = await rest.SendMessageAsync(world.Channel, V2(world.Layout()), cancellationToken: Ct);
        await rest.ModifyMessageAsync(
            world.Channel,
            sent.Id,
            m => m.Components = ComponentsV2MentionWorld.Naming(world.Carol),
            cancellationToken: Ct
        );
        await discord.Gateway.FlushAsync(Ct);

        world.AssertEverything(Assert.Single(created));
        ComponentsV2MentionWorld.AssertOnly(Assert.Single(updated), world.Carol);
    }

    private static MessageProperties V2(IMessageComponentProperties[] components) =>
        new() { Flags = MessageFlags.IsComponentsV2, Components = components };

    private static ActionRowProperties Row(string label) => new([new ButtonProperties("go", label, ButtonStyle.Primary)]);
}
