using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// Message component interactions (M2-05, ADR 0007, § 1): a click or a choice on a component of a message the application sent, checked against
/// the components the state recorded for it, delivered with the message and read by NetCord's component interaction types.
/// </summary>
public sealed class ComponentInteractionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);

    /// <summary>Sends a message with these components as the response of a slash command, and returns its ID.</summary>
    internal static async Task<ulong> PanelAsync(
        FakeDiscord discord,
        ulong user,
        ulong channel,
        params IMessageComponentProperties[] components
    )
    {
        var result = await discord
            .Interactions.SlashCommand("panel", user, channel)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.Message(new InteractionMessageProperties { Content = "Panel", Components = components }),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );
        return result.Response!.Id;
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

    private static ActionRowProperties Row(params IActionRowComponentProperties[] components) => new(components);

    [Fact]
    [Parity("interaction:3/button")]
    [Parity("component:1")]
    [Parity("component:2")]
    [Parity("field:message")]
    public async Task Button_KnownButton_HandlerReceivesTheClickWithItsMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var panel = await PanelAsync(discord, alice, general.Id, Row(new ButtonProperties("confirm", "Confirm", ButtonStyle.Success)));

        var received = await ReceiveAsync<ButtonInteraction>(discord.Interactions.Button("confirm", alice, panel));

        Assert.Equal("confirm", received.Data.CustomId);
        Assert.Equal(ComponentType.Button, received.Data.ComponentType);
        Assert.Equal(2, received.Data.Id);
        Assert.Equal(alice, received.User.Id);
        Assert.Equal(general.Id, received.Channel.Id);
        Assert.Equal(guild.Id, received.GuildId);
        Assert.Equal(panel, received.Message.Id);
        Assert.Equal("Panel", received.Message.Content);
        var row = Assert.IsType<ActionRow>(Assert.Single(received.Message.Components));
        var button = Assert.IsType<Button>(Assert.Single(row.Components));
        Assert.Equal("confirm", button.CustomId);
        Assert.Equal(1, row.Id);
    }

    [Fact]
    [Parity("interaction:3/button")]
    [Parity("field:message")]
    public async Task Materialize_Button_WritesTheComponentDataAndTheNormalizedMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var panel = await PanelAsync(discord, alice, general.Id, Row(new ButtonProperties("confirm", "Confirm", ButtonStyle.Success)));

        var (_, payload) = discord.Interactions.Materialize(
            discord.Interactions.Button("confirm", alice, panel),
            InteractionDelivery.Direct
        );
        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        var data = root.GetProperty("data");

        Assert.Equal(3, root.GetProperty("type").GetInt32());
        Assert.Equal(["component_type", "custom_id", "id"], data.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(2, data.GetProperty("component_type").GetInt32());
        Assert.Equal(JsonValueKind.Number, data.GetProperty("id").ValueKind);
        var message = root.GetProperty("message");
        Assert.Equal(Id(panel), message.GetProperty("id").GetString());
        var row = Assert.Single(message.GetProperty("components").EnumerateArray().ToList());
        Assert.Equal(1, row.GetProperty("id").GetInt32());
        var button = Assert.Single(row.GetProperty("components").EnumerateArray().ToList());
        Assert.Equal(2, button.GetProperty("id").GetInt32());
        Assert.Equal("confirm", button.GetProperty("custom_id").GetString());
    }

    [Fact]
    [Parity("interaction:3/button")]
    [Parity("component:2")]
    public async Task Button_IdsChosenByTheBot_AreKeptAndOthersSkipThem()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var panel = await PanelAsync(
            discord,
            alice,
            general.Id,
            Row(new ButtonProperties("a", "A", ButtonStyle.Primary) { Id = 1 }, new ButtonProperties("b", "B", ButtonStyle.Primary))
        );

        var received = await ReceiveAsync<ButtonInteraction>(discord.Interactions.Button("b", alice, panel));

        // The row takes 2 (1 is the bot's), then the second button 3.
        var row = Assert.IsType<ActionRow>(Assert.Single(received.Message.Components));
        Assert.Equal(2, row.Id);
        Assert.Equal(3, received.Data.Id);
    }

    [Fact]
    [Parity("interaction:3/string_select")]
    [Parity("component:3")]
    public async Task StringMenu_ChosenOptions_HandlerReadsTheSelectedValues()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var menu = new StringMenuProperties("colors", [new("Red", "red"), new("Green", "green"), new("Blue", "blue")]) { MaxValues = 2 };
        var panel = await PanelAsync(discord, alice, general.Id, menu);

        var received = await ReceiveAsync<StringMenuInteraction>(discord.Interactions.StringMenu("colors", alice, panel, "red", "blue"));

        Assert.Equal("colors", received.Data.CustomId);
        Assert.Equal(ComponentType.StringMenu, received.Data.ComponentType);
        Assert.Equal(["red", "blue"], received.Data.SelectedValues);
    }

    [Fact]
    [Parity("interaction:3/string_select")]
    public async Task StringMenu_ValueNotOffered_ThrowsInvalidOperationExceptionAndCreatesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var panel = await PanelAsync(discord, alice, general.Id, (new StringMenuProperties("colors", [new("Red", "red")])));
        using var subscription = discord.State.SubscribeGateway();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord.Interactions.StringMenu("colors", alice, panel, "purple").ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct)
        );

        Assert.Contains("'purple' is not an option", refused.Message, StringComparison.Ordinal);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("interaction:3/string_select")]
    public async Task StringMenu_MoreValuesThanMaxValues_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var panel = await PanelAsync(
            discord,
            alice,
            general.Id,
            (new StringMenuProperties("colors", [new("Red", "red"), new("Blue", "blue")]))
        );

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord
                .Interactions.StringMenu("colors", alice, panel, "red", "blue")
                .ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct)
        );

        Assert.Contains("takes 1 to 1 values", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity("interaction:3/user_select")]
    [Parity("component:5")]
    [Parity("field:resolved")]
    public async Task UserMenu_ChosenMember_ResolvesTheUserAndTheMember()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var panel = await PanelAsync(discord, alice, general.Id, (new UserMenuProperties("who")));

        var received = await ReceiveAsync<UserMenuInteraction>(discord.Interactions.UserMenu("who", alice, panel, bob));

        var user = Assert.Single(received.Data.SelectedValues);
        Assert.Equal(bob, user.Id);
        Assert.Equal(guild.Id, Assert.IsType<GuildInteractionUser>(user).GuildId);
    }

    [Fact]
    [Parity("interaction:3/role_select")]
    [Parity("component:6")]
    public async Task RoleMenu_ChosenRole_ResolvesTheRole()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var mods = guild.Role("mods");
        var panel = await PanelAsync(discord, alice, general.Id, (new RoleMenuProperties("roles")));

        var received = await ReceiveAsync<RoleMenuInteraction>(discord.Interactions.RoleMenu("roles", alice, panel, mods));

        var role = Assert.Single(received.Data.SelectedValues);
        Assert.Equal(mods, role.Id);
        Assert.Equal("mods", role.Name);
    }

    [Fact]
    [Parity("interaction:3/role_select")]
    public async Task RoleMenu_RoleOfAnotherGuild_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var other = discord.Seed.Guild("Other").Role("elsewhere");
        var panel = await PanelAsync(discord, alice, general.Id, (new RoleMenuProperties("roles")));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord.Interactions.RoleMenu("roles", alice, panel, other).ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct)
        );
    }

    [Fact]
    [Parity("interaction:3/mentionable_select")]
    [Parity("component:7")]
    public async Task MentionableMenu_UserAndRole_ResolvesBoth()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var mods = guild.Role("mods");
        var panel = await PanelAsync(discord, alice, general.Id, (new MentionableMenuProperties("ping") { MaxValues = 2 }));

        var received = await ReceiveAsync<MentionableMenuInteraction>(
            discord.Interactions.MentionableMenu("ping", alice, panel, bob, mods)
        );

        Assert.Collection(
            received.Data.SelectedValues,
            first => Assert.Equal(bob, Assert.IsType<Mentionable.User>(first).Id),
            second => Assert.Equal(mods, Assert.IsType<Mentionable.Role>(second).Id)
        );
    }

    [Fact]
    [Parity("interaction:3/channel_select")]
    [Parity("component:8")]
    public async Task ChannelMenu_ChosenChannel_ResolvesTheChannel()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var news = guild.TextChannel("news");
        var alice = guild.Member("alice");
        var panel = await PanelAsync(
            discord,
            alice,
            general.Id,
            (new ChannelMenuProperties("where") { ChannelTypes = [ChannelType.TextGuildChannel] })
        );

        var received = await ReceiveAsync<ChannelMenuInteraction>(discord.Interactions.ChannelMenu("where", alice, panel, news.Id));

        var channel = Assert.Single(received.Data.SelectedValues);
        Assert.Equal(news.Id, channel.Id);
    }

    [Fact]
    [Parity("interaction:3/channel_select")]
    public async Task ChannelMenu_ChannelTypeNotOffered_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var voice = guild.VoiceChannel("voice");
        var alice = guild.Member("alice");
        var panel = await PanelAsync(
            discord,
            alice,
            general.Id,
            (new ChannelMenuProperties("where") { ChannelTypes = [ChannelType.TextGuildChannel] })
        );

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord.Interactions.ChannelMenu("where", alice, panel, voice.Id).ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct)
        );

        Assert.Contains("channel_types", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity("interaction:3/button")]
    public async Task Button_DisabledButton_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var panel = await PanelAsync(
            discord,
            alice,
            general.Id,
            Row(new ButtonProperties("confirm", "Confirm", ButtonStyle.Success) { Disabled = true })
        );

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord.Interactions.Button("confirm", alice, panel).ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct)
        );

        Assert.Contains("disabled", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity("interaction:3/button")]
    public async Task Button_UnknownCustomId_ThrowsListingTheCustomIdsOfTheMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var panel = await PanelAsync(
            discord,
            alice,
            general.Id,
            Row(new ButtonProperties("yes", "Yes", ButtonStyle.Success), new ButtonProperties("no", "No", ButtonStyle.Danger))
        );

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord.Interactions.Button("maybe", alice, panel).ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct)
        );

        Assert.Contains("'yes', 'no'", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity("interaction:3/button")]
    public async Task Button_OnASelectMenu_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var panel = await PanelAsync(discord, alice, general.Id, (new StringMenuProperties("colors", [new("Red", "red")])));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord.Interactions.Button("colors", alice, panel).ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct)
        );

        Assert.Contains("is a string select, not a button", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity("interaction:3/button")]
    public async Task Button_MessageOfAUser_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message("hello", alice);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord.Interactions.Button("confirm", alice, message).ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct)
        );

        Assert.Contains("not by the application", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity("interaction:3/button")]
    public async Task Button_UnknownMessage_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        guild.TextChannel("general");
        var alice = guild.Member("alice");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord.Interactions.Button("confirm", alice, 123456789).ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct)
        );
    }

    [Fact]
    [Parity("interaction:3/button")]
    [Parity("rule:ephemeral")]
    public async Task Button_EphemeralMessage_OnlyItsRecipientCanClick()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var shown = await discord
            .Interactions.SlashCommand("panel", alice, general.Id)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.Message(
                            new InteractionMessageProperties
                            {
                                Content = "Only you",
                                Flags = MessageFlags.Ephemeral,
                                Components = [Row(new ButtonProperties("confirm", "Confirm", ButtonStyle.Success))],
                            }
                        ),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );
        var panel = shown.Response!.Id;

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord.Interactions.Button("confirm", bob, panel).ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct)
        );
        var received = await ReceiveAsync<ButtonInteraction>(discord.Interactions.Button("confirm", alice, panel));

        Assert.Contains("ephemeral", refused.Message, StringComparison.Ordinal);
        Assert.True(received.Message.Flags.HasFlag(MessageFlags.Ephemeral));
    }

    [Fact]
    [Parity("interaction:3/button")]
    [Parity("field:message")]
    public async Task Button_MessageSentThroughTheChannelRoutes_IsCheckedAgainstItsComponents()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Content = "Panel",
                Components = [Row(new ButtonProperties("confirm", "Confirm", ButtonStyle.Success))],
            },
            cancellationToken: Ct
        );

        var refused = Assert.Throws<InvalidOperationException>(() =>
            discord.Interactions.Materialize(discord.Interactions.Button("anything", alice, sent.Id), InteractionDelivery.Direct)
        );
        var (_, payload) = discord.Interactions.Materialize(
            discord.Interactions.Button("confirm", alice, sent.Id),
            InteractionDelivery.Direct
        );
        using var document = JsonDocument.Parse(payload);

        // The channel routes record the components as an interaction does: checked, and shown in the message with their generated IDs.
        Assert.Contains("'anything'", refused.Message, StringComparison.Ordinal);
        Assert.Equal(2, document.RootElement.GetProperty("data").GetProperty("id").GetInt32());
        Assert.Equal(1, document.RootElement.GetProperty("message").GetProperty("components").GetArrayLength());
    }

    [Fact]
    [Parity("interaction:3/button")]
    [Parity("field:message")]
    public async Task Button_SeededMessageWithTheButton_IsCheckedAndDeliveredWithItsComponentId()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var seeded = general.Message(
            "Panel",
            discord.ApplicationId,
            options: new SeededMessageOptions { Components = [Row(new ButtonProperties("confirm", "Confirm", ButtonStyle.Success))] }
        );

        var refused = Assert.Throws<InvalidOperationException>(() =>
            discord.Interactions.Materialize(discord.Interactions.Button("anything", alice, seeded), InteractionDelivery.Direct)
        );
        var (_, payload) = discord.Interactions.Materialize(
            discord.Interactions.Button("confirm", alice, seeded),
            InteractionDelivery.Direct
        );
        using var document = JsonDocument.Parse(payload);

        // A seeded message records its components like a sent one: checked, with their generated IDs, shown in the message.
        Assert.Contains("'anything'", refused.Message, StringComparison.Ordinal);
        Assert.Equal(2, document.RootElement.GetProperty("data").GetProperty("id").GetInt32());
        Assert.Equal(1, document.RootElement.GetProperty("message").GetProperty("components").GetArrayLength());
    }

    [Fact]
    [Parity("interaction:3/button")]
    [Parity("field:message")]
    public async Task Button_SeededMessageWithoutComponents_IsRefusedAsNoComponentExists()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var seeded = general.Message("Panel", discord.ApplicationId);

        var refused = Assert.Throws<InvalidOperationException>(() =>
            discord.Interactions.Materialize(discord.Interactions.Button("anything", alice, seeded), InteractionDelivery.Direct)
        );

        // Every message has a list of components, empty for a message that has none: a click on one it does not carry is refused.
        Assert.Contains("it has no component", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity("interaction:3/button")]
    [Parity("field:dm-context")]
    public async Task Button_DMMessage_UsesTheDMAsChannel()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);
        var panel = await PanelAsync(discord, alice, dm.Id, Row(new ButtonProperties("confirm", "Confirm", ButtonStyle.Success)));

        var received = await ReceiveAsync<ButtonInteraction>(discord.Interactions.Button("confirm", alice, panel));

        Assert.Null(received.GuildId);
        Assert.Equal(dm.Id, received.Channel.Id);
    }

    [Fact]
    public async Task Button_InvalidArguments_ThrowArgumentExceptions()
    {
        await using var discord = FakeDiscord.Create();

        Assert.Throws<ArgumentException>(() => discord.Interactions.Button(string.Empty, 1, 2));
        Assert.Throws<ArgumentException>(() => discord.Interactions.Button(new string('x', 101), 1, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => discord.Interactions.Button("ok", 1, 0));
        Assert.Throws<ArgumentException>(() => discord.Interactions.StringMenu("ok", 1, 2, "a", "a"));
        Assert.Throws<ArgumentOutOfRangeException>(() => discord.Interactions.UserMenu("ok", 1, 2, 0));
        Assert.Throws<ArgumentException>(() => discord.Interactions.RoleMenu("ok", 1, 2, 3, 3));
        Assert.Throws<ArgumentException>(() =>
            discord.Interactions.StringMenu("ok", 1, 2, [.. Enumerable.Range(0, 26).Select(i => i.ToString(CultureInfo.InvariantCulture))])
        );
    }
}
