using System.Text.Json;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// Component interactions on a Components V2 message (M2-06C; ADR 0007, § 1; <c>components/reference.mdx</c>): a button that is the accessory of a
/// section, or a select menu in an action row of a container, is found by its <c>custom_id</c> at any depth, checked as in a classic message, and
/// delivered with the <c>id</c> the message gives the nested component. The messages are seeded (amendment 04I of ADR 0004), and every click
/// runs through the public API and a real NetCord interaction, except the payload test, which reads the materialized JSON.
/// </summary>
public sealed class ComponentsV2InteractionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A Components V2 panel: a title, a section whose accessory is the "confirm" button, and a container that holds a text, an action row with the
    // "colors" string select (NetCord wraps a menu in a row) and an action row with the disabled "off" button.
    private static SeededMessageOptions Panel() =>
        new()
        {
            ComponentsV2 = true,
            Components =
            [
                new TextDisplayProperties("# Settings"),
                new ComponentSectionProperties(
                    new ButtonProperties("confirm", "Confirm", ButtonStyle.Success),
                    [new TextDisplayProperties("Ready?")]
                ),
                new ComponentContainerProperties([
                    new TextDisplayProperties("Pick colors"),
                    new StringMenuProperties("colors", [new("Red", "red"), new("Blue", "blue"), new("Green", "green")]) { MaxValues = 2 },
                    new ActionRowProperties([new ButtonProperties("off", "Off", ButtonStyle.Secondary) { Disabled = true }]),
                ]),
            ],
        };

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

    private static (ulong Alice, ulong Channel, ulong Panel) SeedPanel(FakeDiscord discord)
    {
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var panel = general.Message(string.Empty, discord.ApplicationId, options: Panel());
        return (alice, general.Id, panel);
    }

    [Fact]
    [Parity("interaction:3/button")]
    [Parity("component:2")]
    [Parity("component:9")]
    [Parity("field:message")]
    public async Task Button_AccessoryOfASection_HandlerReceivesTheClickWithTheButtonId()
    {
        await using var discord = FakeDiscord.Create();
        var (alice, channel, panel) = SeedPanel(discord);

        var received = await ReceiveAsync<ButtonInteraction>(discord.Interactions.Button("confirm", alice, panel));

        var section = Assert.IsType<ComponentSection>(received.Message.Components[1]);
        var accessory = Assert.IsType<Button>(section.Accessory);
        Assert.Equal("confirm", received.Data.CustomId);
        Assert.Equal(ComponentType.Button, received.Data.ComponentType);
        Assert.Equal(accessory.Id, received.Data.Id);
        Assert.NotEqual(section.Id, received.Data.Id);
        Assert.Equal(panel, received.Message.Id);
        Assert.Equal(channel, received.Channel.Id);
        Assert.True(received.Message.Flags.HasFlag(MessageFlags.IsComponentsV2));
    }

    [Fact]
    [Parity("interaction:3/string_select")]
    [Parity("component:3")]
    [Parity("component:17")]
    [Parity("field:message")]
    public async Task StringMenu_InARowOfAContainer_HandlerReceivesTheChoiceWithTheMenuId()
    {
        await using var discord = FakeDiscord.Create();
        var (alice, _, panel) = SeedPanel(discord);

        var received = await ReceiveAsync<StringMenuInteraction>(discord.Interactions.StringMenu("colors", alice, panel, "red", "green"));

        // NetCord shows the action row of a menu as the menu itself (IComponentContainerComponent); the row is in the payload (test below).
        var container = Assert.IsType<ComponentContainer>(received.Message.Components[2]);
        var menu = Assert.IsType<StringMenu>(container.Components[1]);
        Assert.Equal("colors", received.Data.CustomId);
        Assert.Equal(["red", "green"], received.Data.SelectedValues);
        Assert.Equal(menu.Id, received.Data.Id);
        Assert.NotEqual(container.Id, received.Data.Id);
    }

    [Fact]
    [Parity("interaction:3/button")]
    [Parity("interaction:3/string_select")]
    [Parity("component:9")]
    [Parity("component:17")]
    public async Task Materialize_NestedComponents_DataIdIsTheIdOfTheNestedComponentInTheMessage()
    {
        await using var discord = FakeDiscord.Create();
        var (alice, _, panel) = SeedPanel(discord);

        var (_, button) = discord.Interactions.Materialize(
            discord.Interactions.Button("confirm", alice, panel),
            InteractionDelivery.Direct
        );
        var (_, menu) = discord.Interactions.Materialize(
            discord.Interactions.StringMenu("colors", alice, panel, "blue"),
            InteractionDelivery.Direct
        );
        using var buttonDocument = JsonDocument.Parse(button);
        using var menuDocument = JsonDocument.Parse(menu);

        // The IDs are generated in document order, a parent before its children: text 1, section 2 (its text 3, its accessory 4), container 5
        // (text 6, row 7 and its menu 8, row 9 and its button 10). The data.id of each interaction is the one the message shows for the component.
        // The exact values (4, 7, 8) rest on that generation order, a hypothesis to confirm against Discord (UR-091); the equalities do not.
        var buttonData = buttonDocument.RootElement.GetProperty("data");
        var shownSection = buttonDocument.RootElement.GetProperty("message").GetProperty("components")[1];
        Assert.Equal(JsonValueKind.Number, buttonData.GetProperty("id").ValueKind);
        Assert.Equal(shownSection.GetProperty("accessory").GetProperty("id").GetInt32(), buttonData.GetProperty("id").GetInt32());
        Assert.Equal(4, buttonData.GetProperty("id").GetInt32());
        var shownRow = menuDocument.RootElement.GetProperty("message").GetProperty("components")[2].GetProperty("components")[1];
        Assert.Equal((1, 7), (shownRow.GetProperty("type").GetInt32(), shownRow.GetProperty("id").GetInt32()));
        var menuData = menuDocument.RootElement.GetProperty("data");
        var shownMenu = shownRow.GetProperty("components")[0];
        Assert.Equal("colors", shownMenu.GetProperty("custom_id").GetString());
        Assert.Equal(shownMenu.GetProperty("id").GetInt32(), menuData.GetProperty("id").GetInt32());
        Assert.Equal(8, menuData.GetProperty("id").GetInt32());
        Assert.Equal(["blue"], menuData.GetProperty("values").EnumerateArray().Select(value => value.GetString()));
    }

    [Fact]
    [Parity("interaction:3/button")]
    [Parity("component:9")]
    [Parity("component:17")]
    public async Task Button_ChosenIdOnANestedButton_IsTheDataId()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var panel = general.Message(
            string.Empty,
            discord.ApplicationId,
            options: new SeededMessageOptions
            {
                ComponentsV2 = true,
                Components =
                [
                    new ComponentContainerProperties([
                        new ComponentSectionProperties(
                            new ButtonProperties("confirm", "Confirm", ButtonStyle.Success) { Id = 42 },
                            [new TextDisplayProperties("Ready?")]
                        ),
                    ]),
                ],
            }
        );

        var received = await ReceiveAsync<ButtonInteraction>(discord.Interactions.Button("confirm", alice, panel));

        Assert.Equal(42, received.Data.Id);
    }

    [Theory]
    [Parity("interaction:3/button")]
    [Parity("interaction:3/string_select")]
    [Parity("component:9")]
    [Parity("component:17")]
    [InlineData("unknown", "has no component with the custom ID 'anything'; its custom IDs are: 'confirm', 'colors', 'off'.")]
    [InlineData("disabled", "is disabled")]
    [InlineData("wrong-type", "is a string select, not a button")]
    [InlineData("unknown-option", "'purple' is not an option of the select menu 'colors'")]
    [InlineData("too-many-values", "takes 1 to 2 values; the request has 3")]
    public async Task Click_NestedComponentThatDoesNotMatch_IsRefusedAsInAClassicMessage(string scenario, string expected)
    {
        await using var discord = FakeDiscord.Create();
        var (alice, _, panel) = SeedPanel(discord);
        var request = scenario switch
        {
            "unknown" => discord.Interactions.Button("anything", alice, panel),
            "disabled" => discord.Interactions.Button("off", alice, panel),
            "wrong-type" => discord.Interactions.Button("colors", alice, panel),
            "unknown-option" => discord.Interactions.StringMenu("colors", alice, panel, "purple"),
            _ => discord.Interactions.StringMenu("colors", alice, panel, "red", "blue", "green"),
        };
        var handled = false;

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            request.ExecuteAsync(
                _ =>
                {
                    handled = true;
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            )
        );

        // Refused before anything is allocated: the handler never runs, and nothing reaches the journal.
        Assert.Contains(expected, refused.Message, StringComparison.Ordinal);
        Assert.False(handled);
        Assert.Empty(discord.Recorded.Requests);
    }
}
