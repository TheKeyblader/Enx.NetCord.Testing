using System.Text.Json;
using Enx.NetCord.Testing.State;
using Enx.NetCord.Testing.Tests.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Messages.MessagesTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary>
/// The components of a seeded message (M2-05E, amendment 04I of ADR 0004, UR-111): written by NetCord, judged like a REST request's, kept like the
/// ones a route sends, read back by <c>GET</c> and clicked through the interaction builders.
/// </summary>
public sealed class SeedMessageComponentsTests
{
    private static SeededMessageOptions Panel(params IMessageComponentProperties[] components) => new() { Components = components };

    private static ActionRowProperties ConfirmRow() => new([new ButtonProperties("confirm", "Confirm", ButtonStyle.Success)]);

    private static int MessageCount(FakeDiscord discord, ulong channelId) =>
        discord.State.ListMessages(StateCaller.Fixture, channelId, limit: 100).Value.Length;

    /// <summary>A component of a test whose <c>WriteTo</c> fails: NetCord cannot write it.</summary>
    private sealed class ThrowingComponent : IMessageComponentProperties
    {
        public ComponentType ComponentType => ComponentType.Button;

        public int? Id { get; set; }

        public void WriteTo(Utf8JsonWriter writer) => throw new InvalidOperationException("boom");
    }

    [Fact]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    [Parity("component:1")]
    [Parity("component:2")]
    public async Task Message_WithAButton_IsReadByGetMessageAndRawWithGeneratedIdsAndNoRequestRecorded()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");

        var id = general.Message("Ready?", discord.ApplicationId, options: Panel(ConfirmRow()));

        using var rest = discord.CreateRestClient();
        var read = await rest.GetMessageAsync(general.Id, id, cancellationToken: Ct);
        var row = Assert.IsType<ActionRow>(Assert.Single(read.Components));
        var button = Assert.IsType<Button>(Assert.Single(row.Components));
        Assert.Equal(("confirm", "Confirm"), (button.CustomId, button.Label));
        using var raw = await GetRawAsync(rest, $"/channels/{general.Id}/messages/{id}");
        var rawRow = raw.RootElement.GetProperty("components")[0];
        Assert.Equal(0, raw.RootElement.GetProperty("flags").GetInt32());
        Assert.Equal((1, 1), (rawRow.GetProperty("type").GetInt32(), rawRow.GetProperty("id").GetInt32()));
        Assert.Equal(
            (2, 2),
            (
                rawRow.GetProperty("components")[0].GetProperty("type").GetInt32(),
                rawRow.GetProperty("components")[0].GetProperty("id").GetInt32()
            )
        );
        Assert.Equal(["GET", "GET"], discord.Recorded.Requests.Select(request => request.Method));
    }

    [Fact]
    public async Task Message_WithChosenComponentIds_KeepsThemAndGeneratesTheOthersAroundThem()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        var row = new ActionRowProperties([
            new ButtonProperties("a", "A", ButtonStyle.Primary),
            new ButtonProperties("b", "B", ButtonStyle.Primary) { Id = 1 },
        ])
        {
            Id = 2,
        };

        var id = general.Message("ids", discord.ApplicationId, options: Panel(row));

        var rendered = discord.State.FindMessage(general.Id, id)!.Components[0];
        Assert.Equal(2, rendered.GetProperty("id").GetInt32());
        Assert.Equal([3, 1], rendered.GetProperty("components").EnumerateArray().Select(child => child.GetProperty("id").GetInt32()));
    }

    [Fact]
    [Parity("component:3")]
    public async Task Message_WithAMenuAtTheTopLevel_RendersItInItsRowWithDefaultValueBounds()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");

        var id = general.Message(
            "menu",
            discord.ApplicationId,
            options: Panel(new StringMenuProperties("colors", [new("Red", "red"), new("Blue", "blue")]))
        );

        var row = discord.State.FindMessage(general.Id, id)!.Components[0];
        var menu = Assert.Single(row.GetProperty("components").EnumerateArray());
        Assert.Equal((1, 3), (row.GetProperty("type").GetInt32(), menu.GetProperty("type").GetInt32()));
        Assert.Equal((1, 1), (menu.GetProperty("min_values").GetInt32(), menu.GetProperty("max_values").GetInt32()));
    }

    [Fact]
    [Parity("interaction:3/button")]
    [Parity("field:message")]
    public async Task Button_SeededButton_IsDeliveredWithItsComponentIdAndOnlyThatButtonIsClickable()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var panel = general.Message("Ready?", discord.ApplicationId, options: Panel(ConfirmRow()));

        ButtonInteraction? received = null;
        var result = await discord
            .Interactions.Button("confirm", alice, panel)
            .ExecuteAsync(
                i =>
                {
                    received = Assert.IsType<ButtonInteraction>(i);
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            );
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord.Interactions.Button("cancel", alice, panel).ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct)
        );

        Assert.NotNull(result);
        Assert.Equal("confirm", received!.Data.CustomId);
        var (_, payload) = discord.Interactions.Materialize(
            discord.Interactions.Button("confirm", alice, panel),
            InteractionDelivery.Direct
        );
        using var document = JsonDocument.Parse(payload);
        Assert.Equal(2, document.RootElement.GetProperty("data").GetProperty("id").GetInt32());
        Assert.Equal(panel, received.Message.Id);
        Assert.Contains("'cancel'", refused.Message, StringComparison.Ordinal);
        Assert.Contains("'confirm'", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity("interaction:3/button")]
    [Parity("interaction:3/string_select")]
    public async Task Click_SeededDisabledWrongTypeAndOutOfOptionsComponents_AreRefused()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var panel = general.Message(
            "controls",
            discord.ApplicationId,
            options: Panel(
                new ActionRowProperties([new ButtonProperties("off", "Off", ButtonStyle.Secondary) { Disabled = true }]),
                new StringMenuProperties("colors", [new("Red", "red"), new("Blue", "blue")])
            )
        );

        var disabled = Assert.Throws<InvalidOperationException>(() =>
            discord.Interactions.Materialize(discord.Interactions.Button("off", alice, panel), InteractionDelivery.Direct)
        );
        var wrongType = Assert.Throws<InvalidOperationException>(() =>
            discord.Interactions.Materialize(discord.Interactions.Button("colors", alice, panel), InteractionDelivery.Direct)
        );
        var unknownOption = Assert.Throws<InvalidOperationException>(() =>
            discord.Interactions.Materialize(discord.Interactions.StringMenu("colors", alice, panel, "green"), InteractionDelivery.Direct)
        );
        var (_, payload) = discord.Interactions.Materialize(
            discord.Interactions.StringMenu("colors", alice, panel, "red"),
            InteractionDelivery.Direct
        );

        Assert.Contains("disabled", disabled.Message, StringComparison.Ordinal);
        Assert.Contains("string select", wrongType.Message, StringComparison.Ordinal);
        Assert.Contains("'green'", unknownOption.Message, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(payload);
        Assert.Equal(
            ["red"],
            document.RootElement.GetProperty("data").GetProperty("values").EnumerateArray().Select(value => value.GetString())
        );
    }

    [Fact]
    [Parity("callback:7")]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    public async Task Click_SeededButton_CanBeAnsweredByAnUpdateAndTheBotCanEditTheMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var panel = general.Message("Ready?", discord.ApplicationId, options: Panel(ConfirmRow()));

        var result = await discord
            .Interactions.Button("confirm", alice, panel)
            .ExecuteAsync(
                i => i.SendResponseAsync(InteractionCallback.ModifyMessage(m => m.Content = "Confirmed"), cancellationToken: Ct),
                cancellationToken: Ct
            );
        using var rest = discord.CreateRestClient();
        await rest.ModifyMessageAsync(general.Id, panel, m => m.Content = "Edited", cancellationToken: Ct);
        var read = await rest.GetMessageAsync(general.Id, panel, cancellationToken: Ct);

        Assert.Equal("Confirmed", result.Response!.Content);
        Assert.Single(result.Response.Components);
        Assert.Equal("Edited", read.Content);
        Assert.Single(read.Components);
    }

    [Fact]
    [Parity("component:10")]
    [Parity("component:17")]
    public async Task Message_ComponentsV2WithATextAndAContainer_HasTheFlagAndIsReadByNetCord()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");

        var id = general.Message(
            string.Empty,
            discord.ApplicationId,
            options: new SeededMessageOptions
            {
                ComponentsV2 = true,
                Components =
                [
                    new TextDisplayProperties("# Title"),
                    new ComponentContainerProperties([new TextDisplayProperties("body"), ConfirmRow()]),
                ],
            }
        );

        using var rest = discord.CreateRestClient();
        var read = await rest.GetMessageAsync(general.Id, id, cancellationToken: Ct);
        using var raw = await GetRawAsync(rest, $"/channels/{general.Id}/messages/{id}");
        Assert.Equal(32768, raw.RootElement.GetProperty("flags").GetInt32());
        Assert.True(read.Flags.HasFlag(MessageFlags.IsComponentsV2));
        Assert.Equal(2, read.Components.Count);
        Assert.IsType<TextDisplay>(read.Components[0]);
        Assert.IsType<ComponentContainer>(read.Components[1]);
    }

    [Fact]
    public async Task Message_ComponentsV2_AnEditWithoutFlagsIsJudgedAsV2()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        var id = general.Message(
            string.Empty,
            discord.ApplicationId,
            options: new SeededMessageOptions { ComponentsV2 = true, Components = [new TextDisplayProperties("text")] }
        );
        using var rest = discord.CreateRestClient();

        // A text display is not a legacy component: only a V2 message takes it at the top level.
        await rest.ModifyMessageAsync(general.Id, id, m => m.Components = [new TextDisplayProperties("edited")], cancellationToken: Ct);

        var edited = discord.State.FindMessage(general.Id, id)!;
        Assert.Equal("edited", Assert.Single(edited.Components.EnumerateArray()).GetProperty("content").GetString());
        Assert.NotEqual(0, edited.Flags & MessageComponents.ComponentsV2Flag);
    }

    [Fact]
    [Parity("component:12")]
    public async Task Message_ComponentsV2WithMedia_GivesEachMediaAnIdAfterTheMessageIdInDocumentOrder()
    {
        var ids = new ScriptedGenerator(new DefaultSnowflakeGenerator().Next);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { SnowflakeGenerator = ids });
        var general = discord.Seed.Guild("Test").TextChannel("general");
        var calls = ids.Calls;

        var id = general.Message(
            string.Empty,
            discord.ApplicationId,
            options: new SeededMessageOptions
            {
                ComponentsV2 = true,
                Components = [new MediaGalleryProperties([new("https://example.com/a.png"), new("https://example.com/b.png")])],
            }
        );

        Assert.Equal(calls + 3, ids.Calls);
        var items = discord.State.FindMessage(general.Id, id)!.Components[0].GetProperty("items");
        var mediaIds = items
            .EnumerateArray()
            .Select(item =>
                ulong.Parse(item.GetProperty("media").GetProperty("id").GetString()!, System.Globalization.CultureInfo.InvariantCulture)
            )
            .ToArray();
        Assert.True(id < mediaIds[0] && mediaIds[0] < mediaIds[1]);
    }

    public static TheoryData<string> Refusals =>
        new()
        {
            "null-element",
            "v2-without-components",
            "v2-with-empty-components",
            "v2-with-content",
            "not-the-bot",
            "netcord-throws",
            "text-without-v2",
            "six-rows",
            "duplicate-custom-id",
            "empty-row",
            "null-custom-id",
        };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task Message_RefusedComponents_ThrowsArgumentExceptionAndCreatesNothing(string scenario)
    {
        var ids = new ScriptedGenerator(new DefaultSnowflakeGenerator().Next);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { SnowflakeGenerator = ids });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var before = general.Message("before", discord.ApplicationId);
        using var subscription = discord.State.SubscribeGateway();
        var calls = ids.Calls;
        var rows = Enumerable
            .Range(0, 6)
            .Select(index =>
                (IMessageComponentProperties)new ActionRowProperties([new ButtonProperties($"b{index}", "B", ButtonStyle.Primary)])
            )
            .ToArray();
        var (content, author, options, expected) = scenario switch
        {
            "null-element" => ("x", discord.ApplicationId, Panel(ConfirmRow(), null!), "cannot contain null"),
            "v2-without-components" => (
                string.Empty,
                discord.ApplicationId,
                new SeededMessageOptions { ComponentsV2 = true },
                "needs at least one component"
            ),
            "v2-with-empty-components" => (
                string.Empty,
                discord.ApplicationId,
                new SeededMessageOptions { ComponentsV2 = true, Components = [] },
                "needs at least one component"
            ),
            "v2-with-content" => (
                "text",
                discord.ApplicationId,
                new SeededMessageOptions { ComponentsV2 = true, Components = [new TextDisplayProperties("t")] },
                "has no content"
            ),
            "not-the-bot" => ("x", alice, Panel(ConfirmRow()), $"user {alice} cannot author"),
            "netcord-throws" => ("x", discord.ApplicationId, Panel(new ThrowingComponent()), "could not be written by NetCord: boom"),
            "text-without-v2" => (
                "x",
                discord.ApplicationId,
                Panel(new TextDisplayProperties("t")),
                "components.0.type: UNION_TYPE_CHOICES"
            ),
            "six-rows" => ("x", discord.ApplicationId, Panel(rows), "components: "),
            "duplicate-custom-id" => (
                "x",
                discord.ApplicationId,
                Panel(
                    new ActionRowProperties([
                        new ButtonProperties("same", "A", ButtonStyle.Primary),
                        new ButtonProperties("same", "B", ButtonStyle.Primary),
                    ])
                ),
                "custom_id"
            ),
            "empty-row" => ("x", discord.ApplicationId, Panel(new ActionRowProperties([])), "components.0.components"),
            "null-custom-id" => (
                "x",
                discord.ApplicationId,
                Panel(new ActionRowProperties([new ButtonProperties(null!, "A", ButtonStyle.Primary)])),
                "custom_id"
            ),
            _ => throw new InvalidOperationException(scenario),
        };

        var exception = Assert.Throws<ArgumentException>(() => general.Message(content, author, options: options));

        Assert.Equal("options", exception.ParamName);
        Assert.Contains(expected, exception.Message, StringComparison.Ordinal);
        Assert.Equal(1, MessageCount(discord, general.Id));
        Assert.Equal(before, discord.State.FindChannel(general.Id)!.LastMessageId);
        Assert.Empty(Drain(subscription));
        Assert.Equal(calls, ids.Calls);
        if (scenario == "netcord-throws")
        {
            Assert.IsType<InvalidOperationException>(exception.InnerException);
        }
    }

    [Fact]
    public async Task Message_RefusedComponentsInAnUnknownChannel_ThrowArgumentExceptionBeforeTheStateIsRead()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        guild.Member("alice");
        general.Message("seen", discord.ApplicationId);
        discord.State.DeleteChannel(StateCaller.Fixture, general.Id);

        Assert.Throws<ArgumentException>(() => general.Message("x", discord.ApplicationId, options: Panel(new TextDisplayProperties("t"))));
        Assert.Throws<InvalidOperationException>(() => general.Message("x", discord.ApplicationId, options: Panel(ConfirmRow())));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    public async Task Message_WithoutComponents_IsRenderedWithAnEmptyList(bool emptyOption)
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");

        var id = general.Message(
            "plain",
            discord.ApplicationId,
            options: emptyOption ? new SeededMessageOptions { Components = [] } : null
        );

        using var rest = discord.CreateRestClient();
        using var raw = await GetRawAsync(rest, $"/channels/{general.Id}/messages/{id}");
        Assert.Equal(JsonValueKind.Array, raw.RootElement.GetProperty("components").ValueKind);
        Assert.Equal(0, raw.RootElement.GetProperty("components").GetArrayLength());
        Assert.Equal(0, raw.RootElement.GetProperty("flags").GetInt32());
    }

    [Fact]
    public async Task Message_OnEveryHandle_TakesTheComponentsOfTheBotAndRefusesOtherAuthors()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var voice = guild.VoiceChannel("voice");
        var dm = discord.Seed.DMChannel(alice);
        var options = Panel(ConfirmRow());

        var inVoice = voice.Message("voice", discord.ApplicationId, options: options);
        var inDm = dm.Message("dm", discord.ApplicationId, options: options);

        Assert.Single(discord.State.FindMessage(voice.Id, inVoice)!.Components.EnumerateArray());
        Assert.Single(discord.State.FindMessage(dm.Id, inDm)!.Components.EnumerateArray());
        Assert.Throws<ArgumentException>(() => dm.Message("dm", alice, options: options));
        Assert.Throws<ArgumentException>(() => voice.Message("voice", alice, options: options));
    }

    [Fact]
    public async Task Message_PinnedWithComponents_PublishesMessageCreatedWithThemThenChannelPinsUpdated()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var subscription = discord.State.SubscribeGateway();

        var id = general.Message(
            "rules",
            discord.ApplicationId,
            options: new SeededMessageOptions { Pinned = true, Components = [ConfirmRow()] }
        );

        var changes = Drain(subscription);
        Assert.Equal(2, changes.Count);
        var created = Assert.IsType<MessageCreated>(changes[0]).Message;
        Assert.Equal((id, true, 1), (created.Id, created.Pinned, created.Components.GetArrayLength()));
        Assert.IsType<ChannelPinsUpdated>(changes[1]);
    }

    [Fact]
    public async Task Message_ComponentsAfterTheSeed_AreDetachedFromTheOptionsAndTheOptionsServeTwoMessages()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        var button = new ButtonProperties("confirm", "Confirm", ButtonStyle.Success);
        var options = Panel(new ActionRowProperties([button]));

        var first = general.Message("one", discord.ApplicationId, options: options);
        button.Label = "Changed";
        var second = general.Message("two", discord.ApplicationId, options: options);

        string Label(ulong id) =>
            discord.State.FindMessage(general.Id, id)!.Components[0].GetProperty("components")[0].GetProperty("label").GetString()!;
        Assert.Equal("Confirm", Label(first));
        Assert.Equal("Changed", Label(second));
    }
}
