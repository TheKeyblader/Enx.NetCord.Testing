using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// Interactions in a private channel the bot is not part of: a DM between two users and a group DM without the bot (M2-13G; ADR 0014, amendment
/// 14B). Only an application the user installed receives them, in the context 2. The shape of the channel is a hypothesis (UR-139).
/// </summary>
public sealed class PrivateChannelWithoutBotInteractionTests
{
    private const string PrivateChannelPermissions = "180224";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A channel of alice and bob without the bot, carol outside of it, and the DM and the group DM the bot has with alice.</summary>
    private sealed record Fixture(
        FakeDiscord Discord,
        SeededDMChannel Channel,
        ulong Alice,
        ulong Bob,
        ulong Carol,
        ulong BotDm,
        ulong BotGroup
    ) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Discord.DisposeAsync();
    }

    private static Fixture Seed(bool group)
    {
        var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");
        var carol = discord.Seed.User("carol");

        // Bob comes first: the owner of the group is not the invoking user.
        var channel = group ? discord.Seed.GroupDMChannel([bob, alice], "Raid", withBot: false) : discord.Seed.DMChannelBetween(alice, bob);
        return new Fixture(
            discord,
            channel,
            alice,
            bob,
            carol,
            discord.Seed.DMChannel(alice).Id,
            discord.Seed.GroupDMChannel([alice, bob], "Guild").Id
        );
    }

    private static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);

    private static JsonElement Materialize(FakeDiscord discord, InteractionRequest request)
    {
        var (_, payload) = discord.Interactions.Materialize(request, InteractionDelivery.Direct);
        using var document = JsonDocument.Parse(payload);
        return document.RootElement.Clone();
    }

    private static async Task<T> ReceiveAsync<T>(InteractionRequest request, InteractionExecutionOptions? options = null)
        where T : Interaction
    {
        T? received = null;
        await request.ExecuteAsync(
            i =>
            {
                received = Assert.IsType<T>(i);
                return Task.CompletedTask;
            },
            options,
            Ct
        );
        return received!;
    }

    private static async Task<string> RefusedAsync(InteractionRequest request)
    {
        var called = false;
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            request.ExecuteAsync(
                _ =>
                {
                    called = true;
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            )
        );
        Assert.False(called);
        return refused.Message;
    }

    /// <summary>Checks the context 2, the key "1" alone and the user of the interaction, with nothing of a guild.</summary>
    private static void AssertPrivate(Interaction interaction, ulong installer, ulong user)
    {
        Assert.Equal(InteractionContextType.DMChannel, interaction.Context);
        Assert.Equal(
            new KeyValuePair<ApplicationIntegrationType, ulong>(ApplicationIntegrationType.UserInstall, installer),
            Assert.Single(interaction.AuthorizingIntegrationOwners)
        );
        Assert.Equal((Permissions)180224, interaction.AppPermissions);
        Assert.Equal(user, interaction.User.Id);
        Assert.IsNotType<GuildInteractionUser>(interaction.User);
        Assert.Null(interaction.GuildId);
        Assert.Null(interaction.Guild);
    }

    private static Task<InteractionResult> PanelAsync(Fixture f, MessageFlags? flags = null) =>
        f
            .Discord.Interactions.SlashCommand("panel", f.Alice, f.Channel.Id)
            .WithUserInstall()
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.Message(
                            new InteractionMessageProperties
                            {
                                Content = "Panel",
                                Components =
                                [
                                    new ActionRowProperties([new ButtonProperties("join", "Join", ButtonStyle.Primary)]),
                                    new ChannelMenuProperties("where"),
                                ],
                                Flags = flags,
                            }
                        ),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );

    // ----- place and payload ------------------------------------------------------------------------------------------------------

    [Theory]
    [Parity("interaction:2/chat_input")]
    [Parity("field:dm-context")]
    [Parity("field:authorizing_integration_owners")]
    [Parity("field:app_permissions")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Materialize_ChannelWithoutTheBot_HasTheContext2AndTheUserInstallationAlone(bool group)
    {
        await using var f = Seed(group);

        var payload = Materialize(f.Discord, f.Discord.Interactions.SlashCommand("game", f.Alice, f.Channel.Id).WithUserInstall());

        Assert.Equal(2, payload.GetProperty("context").GetInt32());
        var owner = Assert.Single(payload.GetProperty("authorizing_integration_owners").EnumerateObject());
        Assert.Equal(("1", Id(f.Alice)), (owner.Name, owner.Value.GetString()));
        Assert.Equal(PrivateChannelPermissions, payload.GetProperty("app_permissions").GetString());
        Assert.Equal(Id(f.Alice), payload.GetProperty("user").GetProperty("id").GetString());
        foreach (var absent in new[] { "member", "guild", "guild_id", "guild_locale" })
        {
            Assert.False(payload.TryGetProperty(absent, out _), absent);
        }
    }

    [Fact]
    [Parity("field:dm-context")]
    [Parity("field:authorizing_integration_owners")]
    [Parity("field:app_permissions")]
    public async Task Materialize_ChannelsOfTheBot_AreUnchanged()
    {
        await using var f = Seed(group: false);
        JsonElement Invoke(ulong channel) =>
            Materialize(f.Discord, f.Discord.Interactions.SlashCommand("game", f.Alice, channel).WithUserInstall());

        var dm = Invoke(f.BotDm);
        var group = Invoke(f.BotGroup);

        Assert.Equal((1, "442368"), (dm.GetProperty("context").GetInt32(), dm.GetProperty("app_permissions").GetString()));
        Assert.Equal("0", dm.GetProperty("authorizing_integration_owners").GetProperty("0").GetString());
        Assert.Equal(
            Id(f.Alice),
            Assert.Single(dm.GetProperty("channel").GetProperty("recipients").EnumerateArray()).GetProperty("id").GetString()
        );
        Assert.Equal(
            (2, PrivateChannelPermissions),
            (group.GetProperty("context").GetInt32(), group.GetProperty("app_permissions").GetString())
        );
        Assert.Equal(Id(f.Discord.ApplicationId), group.GetProperty("channel").GetProperty("owner_id").GetString());
        Assert.True(group.GetProperty("channel").GetProperty("managed").GetBoolean());

        // The DM with the bot still needs no user installation.
        Assert.Equal(
            1,
            Materialize(f.Discord, f.Discord.Interactions.SlashCommand("game", f.Alice, f.BotDm)).GetProperty("context").GetInt32()
        );
    }

    [Fact]
    [Parity("field:channel")]
    [Parity("field:resolved")]
    [Parity("option:7")]
    public async Task ExecuteAsync_DMBetweenTwoUsers_SendsAPartialDMWithBothRecipients()
    {
        // Hypothesis, to confirm (UR-139): the recipients list every participant, the invoking user included.
        await using var f = Seed(group: false);
        SlashCommandRequest Request() =>
            f.Discord.Interactions.SlashCommand("game", f.Alice, f.Channel.Id).WithChannel("where", f.Channel.Id).WithUserInstall();

        var payload = Materialize(f.Discord, Request());
        var received = await ReceiveAsync<SlashCommandInteraction>(Request());

        var channel = payload.GetProperty("channel");
        Assert.Equal(1, channel.GetProperty("type").GetInt32());
        Assert.Equal(
            [Id(f.Alice), Id(f.Bob)],
            channel.GetProperty("recipients").EnumerateArray().Select(r => r.GetProperty("id").GetString())
        );
        foreach (var absent in new[] { "name", "owner_id", "application_id", "managed", "permissions", "app_permissions" })
        {
            Assert.False(channel.TryGetProperty(absent, out _), absent);
        }

        var resolved = payload.GetProperty("data").GetProperty("resolved").GetProperty("channels").GetProperty(Id(f.Channel.Id));
        Assert.False(resolved.TryGetProperty("recipients", out _));

        AssertPrivate(received, f.Alice, f.Alice);
        Assert.Equal([f.Alice, f.Bob], Assert.IsType<DMChannel>(received.Channel).Users.Keys.Order());
    }

    [Fact]
    [Parity("field:channel")]
    public async Task ExecuteAsync_GroupDMWithoutTheBot_SendsAPartialGroupOwnedByItsFirstRecipient()
    {
        // Hypothesis, to confirm (UR-139): owner_id is the creator, application_id omitted, managed written.
        await using var f = Seed(group: true);
        SlashCommandRequest Request() => f.Discord.Interactions.SlashCommand("game", f.Alice, f.Channel.Id).WithUserInstall();

        var channel = Materialize(f.Discord, Request()).GetProperty("channel");
        var received = await ReceiveAsync<SlashCommandInteraction>(Request());

        Assert.Equal((3, "Raid"), (channel.GetProperty("type").GetInt32(), channel.GetProperty("name").GetString()));
        Assert.Equal(Id(f.Bob), channel.GetProperty("owner_id").GetString());
        Assert.False(channel.TryGetProperty("application_id", out _));
        Assert.False(channel.GetProperty("managed").GetBoolean());
        Assert.Equal(
            [Id(f.Bob), Id(f.Alice)],
            channel.GetProperty("recipients").EnumerateArray().Select(r => r.GetProperty("id").GetString())
        );

        AssertPrivate(received, f.Alice, f.Alice);
        var partial = Assert.IsType<GroupDMChannel>(received.Channel);
        Assert.Equal((f.Bob, "Raid"), (partial.OwnerId, partial.Name));
    }

    // ----- refusals ---------------------------------------------------------------------------------------------------------------

    [Theory]
    [Parity("interaction:2/chat_input")]
    [Parity("field:dm-context")]
    [InlineData(false, "a DM between two users, without the bot")]
    [InlineData(true, "a group DM")]
    public async Task ExecuteAsync_WithoutWithUserInstall_IsRefusedAndNamesTheChannel(bool group, string kind)
    {
        await using var f = Seed(group);
        var expected =
            $"The channel {f.Channel.Id} is {kind}: only an application the user installed receives interactions there. Call WithUserInstall() on the request.";

        Assert.Equal(expected, await RefusedAsync(f.Discord.Interactions.SlashCommand("game", f.Alice, f.Channel.Id)));
        Assert.Equal(expected, await RefusedAsync(f.Discord.Interactions.ModalSubmit("form", f.Alice, f.Channel.Id)));
        Assert.Equal(
            expected,
            await RefusedAsync(f.Discord.Interactions.MessageCommand("Quote", f.Alice, f.Channel.Message("hello", f.Bob)))
        );
    }

    [Theory]
    [Parity("field:dm-context")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_InvokerOutsideTheChannel_IsRefused(bool group)
    {
        await using var f = Seed(group);

        Assert.Equal(
            $"The user {f.Carol} is not a participant of the DM channel {f.Channel.Id}.",
            await RefusedAsync(f.Discord.Interactions.SlashCommand("game", f.Carol, f.Channel.Id).WithUserInstall())
        );
        Assert.StartsWith(
            "The bot cannot invoke an interaction",
            await RefusedAsync(f.Discord.Interactions.SlashCommand("game", f.Discord.ApplicationId, f.Channel.Id).WithUserInstall()),
            StringComparison.Ordinal
        );
    }

    // ----- the other requests -----------------------------------------------------------------------------------------------------

    [Theory]
    [Parity("interaction:2/user")]
    [Parity("interaction:2/message")]
    [Parity("interaction:4")]
    [Parity("interaction:5")]
    [Parity("field:dm-context")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_OtherRequests_AreReceivedInTheContext2(bool group)
    {
        await using var f = Seed(group);
        var interactions = f.Discord.Interactions;
        var hello = f.Channel.Message("hello", f.Bob);

        var user = await ReceiveAsync<UserCommandInteraction>(
            interactions.UserCommand("Inspect", f.Alice, f.Channel.Id, f.Bob).WithUserInstall()
        );
        var message = await ReceiveAsync<MessageCommandInteraction>(interactions.MessageCommand("Quote", f.Alice, hello).WithUserInstall());
        var autocomplete = await ReceiveAsync<AutocompleteInteraction>(
            interactions.SlashCommand("game", f.Alice, f.Channel.Id).WithUserInstall().Autocomplete("name", "ch")
        );
        var modal = await ReceiveAsync<ModalInteraction>(
            interactions.ModalSubmit("form", f.Alice, f.Channel.Id).WithUserInstall().WithText("name", "x")
        );

        Assert.All(new Interaction[] { user, message, autocomplete, modal }, i => AssertPrivate(i, f.Alice, f.Alice));
        Assert.Equal(f.Bob, user.Data.TargetUser.Id);
        Assert.Equal(
            (hello, "hello", f.Bob),
            (message.Data.TargetMessage.Id, message.Data.TargetMessage.Content, message.Data.TargetMessage.Author.Id)
        );
    }

    [Theory]
    [Parity("interaction:3/button")]
    [Parity("interaction:3/channel_select")]
    [Parity("field:authorizing_integration_owners")]
    [Parity("field:dm-context")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Component_UsedByTheOtherParticipant_KeepsTheInstallationOfItsMessage(bool group)
    {
        await using var f = Seed(group);
        var panel = (await PanelAsync(f)).Response!.Id;

        var button = await ReceiveAsync<ButtonInteraction>(f.Discord.Interactions.Button("join", f.Bob, panel));
        var menu = await ReceiveAsync<ChannelMenuInteraction>(f.Discord.Interactions.ChannelMenu("where", f.Bob, panel, f.Channel.Id));

        AssertPrivate(button, f.Alice, f.Bob);
        AssertPrivate(menu, f.Alice, f.Bob);
        Assert.Equal(panel, button.Message.Id);
        Assert.Equal(
            $"The user {f.Carol} is not a participant of the DM channel {f.Channel.Id}.",
            await RefusedAsync(f.Discord.Interactions.Button("join", f.Carol, panel))
        );
    }

    [Theory]
    [Parity("callback:7")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Component_UpdateMessage_EditsTheResponseInTheChannel(bool group)
    {
        await using var f = Seed(group);
        var panel = await PanelAsync(f);

        var clicked = await f
            .Discord.Interactions.Button("join", f.Bob, panel.Response!.Id)
            .ExecuteAsync(
                i => i.SendResponseAsync(InteractionCallback.ModifyMessage(m => m.Content = "Joined"), cancellationToken: Ct),
                cancellationToken: Ct
            );

        Assert.Equal((panel.Response.Id, "Joined"), (clicked.Response!.Id, clicked.Response.Content));
        Assert.Equal("Joined", f.Discord.Interactions.GetResult(panel.InteractionId).Response!.Content);
    }

    [Theory]
    [Parity("interaction:5")]
    [Parity("callback:9")]
    [Parity("field:authorizing_integration_owners")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ModalSubmit_DisplayedInTheChannel_IsAuthorizedLikeItsOpener(bool group)
    {
        await using var f = Seed(group);
        var opened = await f
            .Discord.Interactions.SlashCommand("form", f.Alice, f.Channel.Id)
            .WithUserInstall()
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.Modal(
                            new ModalProperties(
                                "form",
                                "Form",
                                [new LabelProperties("Name", new TextInputProperties("name", TextInputStyle.Short))]
                            )
                        ),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );

        AssertPrivate(
            await ReceiveAsync<ModalInteraction>(f.Discord.Interactions.ModalSubmit(opened).WithText("name", "Alice")),
            f.Alice,
            f.Alice
        );
    }

    [Theory]
    [Parity("interaction:3/button")]
    [Parity("rule:ephemeral")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Button_OnAnEphemeralResponse_IsReservedToItsUser(bool group)
    {
        await using var f = Seed(group);
        var panel = (await PanelAsync(f, MessageFlags.Ephemeral)).Response!.Id;

        AssertPrivate(await ReceiveAsync<ButtonInteraction>(f.Discord.Interactions.Button("join", f.Alice, panel)), f.Alice, f.Alice);
        Assert.Equal(
            $"The message {panel} is ephemeral: only the user {f.Alice} sees it and can use its components.",
            await RefusedAsync(f.Discord.Interactions.Button("join", f.Bob, panel))
        );
    }

    [Theory]
    [Parity("harness:direct-http-transport")]
    [Parity("field:dm-context")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_HttpTransport_ReceivesTheSameInteraction(bool group)
    {
        await using var f = Seed(group);

        var received = await ReceiveAsync<SlashCommandInteraction>(
            f.Discord.Interactions.SlashCommand("game", f.Alice, f.Channel.Id).WithUserInstall(),
            new InteractionExecutionOptions { Transport = InteractionTransport.Http }
        );

        AssertPrivate(received, f.Alice, f.Alice);
    }
}
