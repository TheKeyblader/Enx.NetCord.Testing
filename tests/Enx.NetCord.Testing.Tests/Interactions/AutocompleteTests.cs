using System.Net;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// Autocompletion (<c>APPLICATION_COMMAND_AUTOCOMPLETE</c>, M2-04, ADR 0007, § 1 and 5): a slash command being typed, with one focused option;
/// the bot answers with choices (callback 8), read in <see cref="InteractionResult.AutocompleteChoices"/>, and with nothing else.
/// </summary>
public sealed class AutocompleteTests
{
    private static readonly InteractionExecutionOptions Http = new() { Transport = InteractionTransport.Http };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Fixture(FakeDiscord Discord, ulong Guild, ulong General, ulong Alice);

    private static Fixture Seed()
    {
        var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        return new Fixture(discord, guild.Id, guild.TextChannel("general").Id, guild.Member("alice"));
    }

    private static ApplicationCommandOptionChoiceProperties[] Choices(int count) =>
        [.. Enumerable.Range(0, count).Select(i => new ApplicationCommandOptionChoiceProperties($"choice {i}", $"v{i}"))];

    [Fact]
    [Parity("interaction:4")]
    [Parity("option:focused")]
    public async Task ExecuteAsync_FocusedOption_HandlerReceivesAnAutocompleteInteractionWithTheFilledOptions()
    {
        var (discord, guild, general, alice) = Seed();
        await using var _ = discord;
        AutocompleteInteraction? received = null;

        await discord
            .Interactions.SlashCommand("airhorn play", alice, general)
            .WithInteger("volume", 7)
            .Autocomplete("variant", "data a user is typ")
            .ExecuteAsync(
                i =>
                {
                    received = Assert.IsType<AutocompleteInteraction>(i);
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            );

        Assert.NotNull(received);
        Assert.Equal("airhorn", received.Data.Name);
        Assert.Equal(ApplicationCommandType.ChatInput, received.Data.Type);
        Assert.Equal(guild, received.GuildId);
        var sub = Assert.Single(received.Data.Options);
        Assert.Equal(("play", ApplicationCommandOptionType.SubCommand), (sub.Name, sub.Type));
        Assert.Collection(
            sub.Options!,
            volume => Assert.Equal(("volume", "7", false), (volume.Name, volume.Value, volume.Focused)),
            variant =>
                Assert.Equal(
                    ("variant", "data a user is typ", true, ApplicationCommandOptionType.String),
                    (variant.Name, variant.Value, variant.Focused, variant.Type)
                )
        );
    }

    // The focused value as a JSON string and the filled numeric options as JSON numbers: to confirm (UR-085).
    [Fact]
    [Parity("interaction:4")]
    [Parity("option:focused")]
    public async Task Materialize_Autocomplete_WritesType4AndOnlyTheFocusedOptionWithFocusedAsAString()
    {
        var (discord, _, general, alice) = Seed();
        await using var lifetime = discord;

        var (_, payload) = discord.Interactions.Materialize(
            discord
                .Interactions.SlashCommand("roll", alice, general)
                .WithBoolean("loud", true)
                .Autocomplete("sides", "12", ApplicationCommandOptionType.Integer),
            InteractionDelivery.Direct
        );
        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;

        Assert.Equal(4, root.GetProperty("type").GetInt32());
        var data = root.GetProperty("data");
        Assert.Equal(1, data.GetProperty("type").GetInt32());
        Assert.False(data.TryGetProperty("target_id", out _));
        var options = data.GetProperty("options").EnumerateArray().ToArray();
        Assert.False(options[0].TryGetProperty("focused", out _));
        Assert.Equal(JsonValueKind.True, options[0].GetProperty("value").ValueKind);
        Assert.Equal(4, options[1].GetProperty("type").GetInt32());
        Assert.True(options[1].GetProperty("focused").GetBoolean());
        Assert.Equal(JsonValueKind.String, options[1].GetProperty("value").ValueKind);
        Assert.Equal("12", options[1].GetProperty("value").GetString());
    }

    [Fact]
    [Parity("interaction:4")]
    [Parity("callback:8")]
    [Parity("rule:autocomplete")]
    public async Task ExecuteAsync_AutocompleteResult_IsReadInAutocompleteChoicesWithoutMessage()
    {
        var (discord, _, general, alice) = Seed();
        await using var _ = discord;

        var result = await discord
            .Interactions.SlashCommand("airhorn", alice, general)
            .Autocomplete("variant", "har")
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.Autocomplete([
                            new ApplicationCommandOptionChoiceProperties("Harp", "harp")
                            {
                                NameLocalizations = new Dictionary<string, string> { ["fr"] = "Harpe" },
                            },
                            new ApplicationCommandOptionChoiceProperties("Hard", 2),
                        ]),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );

        Assert.Equal(InteractionCallbackType.Autocomplete, result.Callback!.Type);
        Assert.Equal(InteractionCallbackEntry.Rest, result.Callback.Entry);
        Assert.Null(result.Response);
        Assert.Empty(result.Followups);
        Assert.Collection(
            result.AutocompleteChoices!,
            harp =>
            {
                Assert.Equal(("Harp", "harp"), (harp.Name, harp.ValueString));
                Assert.Equal("Harpe", harp.NameLocalizations!["fr"]);
            },
            hard => Assert.Equal(("Hard", (double?)2), (hard.Name, hard.ValueNumeric))
        );
        Assert.Empty(result.RejectedCallbacks);
    }

    [Fact]
    [Parity("callback:8")]
    [Parity("rule:autocomplete")]
    [Parity("harness:direct-http-transport")]
    public async Task ExecuteAsync_AutocompleteResultInline_IsReadInAutocompleteChoices()
    {
        var (discord, _, general, alice) = Seed();
        await using var _ = discord;

        var result = await discord
            .Interactions.SlashCommand("airhorn", alice, general)
            .Autocomplete("variant", "")
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Autocomplete(Choices(25)), cancellationToken: Ct), Http, Ct);

        Assert.Equal(InteractionCallbackEntry.Inline, result.Callback!.Entry);
        Assert.Equal(25, result.AutocompleteChoices!.Count);
    }

    [Fact]
    [Parity("callback:8")]
    [Parity("rule:autocomplete")]
    public async Task ExecuteAsync_MoreThan25Choices_IsRefusedWith50035AndLeavesTheInteractionUnacknowledged()
    {
        var (discord, _, general, alice) = Seed();
        await using var _ = discord;

        var result = await discord
            .Interactions.SlashCommand("airhorn", alice, general)
            .Autocomplete("variant", "h")
            .ExecuteAsync(
                async i =>
                {
                    var exception = await Assert.ThrowsAsync<RestException>(() =>
                        i.SendResponseAsync(InteractionCallback.Autocomplete(Choices(26)), cancellationToken: Ct)
                    );
                    Assert.Equal((HttpStatusCode.BadRequest, 50035), (exception.StatusCode, exception.Error!.Code));
                },
                cancellationToken: Ct
            );

        Assert.Null(result.Callback);
        Assert.Null(result.AutocompleteChoices);
        var rejected = Assert.Single(result.RejectedCallbacks);
        Assert.Equal((InteractionCallbackType.Autocomplete, 50035), (rejected.Type, rejected.ErrorCode));
    }

    [Theory]
    [Parity("rule:autocomplete")]
    [Parity("rule:modal-origin")]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(9)]
    public async Task ExecuteAsync_CallbackOtherThanAutocompleteResult_IsRefusedWith50035(int type)
    {
        var (discord, _, general, alice) = Seed();
        await using var _ = discord;
        InteractionCallbackProperties callback = type switch
        {
            4 => InteractionCallback.Message("hi"),
            5 => InteractionCallback.DeferredMessage(),
            _ => InteractionCallback.Modal(
                new ModalProperties("form", "Form", [new LabelProperties("Name", new TextInputProperties("name", TextInputStyle.Short))])
            ),
        };

        var result = await discord
            .Interactions.SlashCommand("airhorn", alice, general)
            .Autocomplete("variant", "h")
            .ExecuteAsync(
                async i =>
                {
                    var exception = await Assert.ThrowsAsync<RestException>(() => i.SendResponseAsync(callback, cancellationToken: Ct));
                    Assert.Equal((HttpStatusCode.BadRequest, 50035), (exception.StatusCode, exception.Error!.Code));
                },
                cancellationToken: Ct
            );

        Assert.Null(result.Callback);
        Assert.Null(result.Response);
        Assert.Null(result.Modal);
        Assert.Equal((int?)type, (int?)Assert.Single(result.RejectedCallbacks).Type);
    }

    [Fact]
    [Parity("rule:autocomplete")]
    [Parity("harness:direct-http-transport")]
    public async Task ExecuteAsync_MessageCallbackInline_IsKeptInRejectedCallbacksWithoutException()
    {
        var (discord, _, general, alice) = Seed();
        await using var _ = discord;

        var result = await discord
            .Interactions.SlashCommand("airhorn", alice, general)
            .Autocomplete("variant", "h")
            .ExecuteAsync(
                async i => Assert.Null(await i.SendResponseAsync(InteractionCallback.Message("hi"), cancellationToken: Ct)),
                Http,
                Ct
            );

        Assert.Null(result.Callback);
        Assert.Null(result.Response);
        Assert.Null(result.AutocompleteChoices);
        var rejected = Assert.Single(result.RejectedCallbacks);
        Assert.Equal(
            (InteractionCallbackType.Message, HttpStatusCode.BadRequest, 50035, InteractionCallbackEntry.Inline),
            (rejected.Type, rejected.StatusCode, rejected.ErrorCode, rejected.Entry)
        );
    }

    [Fact]
    [Parity("rule:single-ack")]
    [Parity("rule:autocomplete")]
    public async Task ExecuteAsync_SecondAutocompleteResult_IsRefusedWith40060()
    {
        var (discord, _, general, alice) = Seed();
        await using var _ = discord;

        var result = await discord
            .Interactions.SlashCommand("airhorn", alice, general)
            .Autocomplete("variant", "h")
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(InteractionCallback.Autocomplete(Choices(1)), cancellationToken: Ct);
                    var exception = await Assert.ThrowsAsync<RestException>(() =>
                        i.SendResponseAsync(InteractionCallback.Autocomplete(Choices(2)), cancellationToken: Ct)
                    );
                    Assert.Equal(40060, exception.Error!.Code);
                },
                cancellationToken: Ct
            );

        Assert.Single(result.AutocompleteChoices!);
    }

    [Fact]
    [Parity("interaction:4")]
    public async Task ExecuteAsync_AutocompleteOfACommand_SharesTheDataIdOfTheCommand()
    {
        var (discord, _, general, alice) = Seed();
        await using var _ = discord;
        ulong commandId = 0;
        ulong autocompleteId = 0;

        await discord
            .Interactions.SlashCommand("airhorn", alice, general)
            .ExecuteAsync(
                i =>
                {
                    commandId = ((SlashCommandInteraction)i).Data.Id;
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            );
        await discord
            .Interactions.SlashCommand("airhorn", alice, general)
            .Autocomplete("variant", "h")
            .ExecuteAsync(
                i =>
                {
                    autocompleteId = ((AutocompleteInteraction)i).Data.Id;
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            );

        Assert.NotEqual(0UL, commandId);
        Assert.Equal(commandId, autocompleteId);
    }

    [Fact]
    public async Task Autocomplete_OptionsAddedAfterwards_DoNotChangeTheAutocompletion()
    {
        var (discord, _, general, alice) = Seed();
        await using var _ = discord;
        var command = discord.Interactions.SlashCommand("airhorn", alice, general).WithLocale("fr");
        var autocomplete = command.Autocomplete("variant", "h");
        command.WithString("other", "x");
        AutocompleteInteraction? received = null;

        await autocomplete.ExecuteAsync(
            i =>
            {
                received = (AutocompleteInteraction)i;
                return Task.CompletedTask;
            },
            cancellationToken: Ct
        );

        Assert.Equal("variant", Assert.Single(received!.Data.Options).Name);
        Assert.Equal("fr", received.UserLocale);
    }

    [Fact]
    public async Task ExecuteAsync_FocusedOptionAlsoFilled_ThrowsInvalidOperationException()
    {
        var (discord, _, general, alice) = Seed();
        await using var _ = discord;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord
                .Interactions.SlashCommand("airhorn", alice, general)
                .WithString("variant", "harp")
                .Autocomplete("variant", "h")
                .ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct)
        );
    }

    [Theory]
    [InlineData(ApplicationCommandOptionType.Boolean)]
    [InlineData(ApplicationCommandOptionType.User)]
    [InlineData(ApplicationCommandOptionType.Attachment)]
    public async Task Autocomplete_TypeWithoutAutocompletion_ThrowsArgumentOutOfRangeException(ApplicationCommandOptionType type)
    {
        var (discord, _, general, alice) = Seed();
        await using var _ = discord;

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            discord.Interactions.SlashCommand("airhorn", alice, general).Autocomplete("variant", "", type)
        );
    }

    [Theory]
    [InlineData(ApplicationCommandOptionType.Integer, "1.5")]
    [InlineData(ApplicationCommandOptionType.Integer, "abc")]
    [InlineData(ApplicationCommandOptionType.Integer, "9007199254740992")]
    [InlineData(ApplicationCommandOptionType.Double, "1e3x")]
    public async Task Autocomplete_InvalidNumberInput_ThrowsArgumentException(ApplicationCommandOptionType type, string input)
    {
        var (discord, _, general, alice) = Seed();
        await using var _ = discord;

        Assert.Throws<ArgumentException>(() => discord.Interactions.SlashCommand("airhorn", alice, general).Autocomplete("n", input, type));
    }

    // The input is sent as typed, a JSON string: to confirm (UR-085).
    [Theory]
    [InlineData(ApplicationCommandOptionType.Integer, "")]
    [InlineData(ApplicationCommandOptionType.Integer, "-12")]
    [InlineData(ApplicationCommandOptionType.Double, "2.5")]
    [InlineData(ApplicationCommandOptionType.Double, "1.")]
    public async Task Autocomplete_ValidNumberInput_IsSentAsTyped(ApplicationCommandOptionType type, string input)
    {
        var (discord, _, general, alice) = Seed();
        await using var _ = discord;
        AutocompleteInteraction? received = null;

        await discord
            .Interactions.SlashCommand("airhorn", alice, general)
            .Autocomplete("n", input, type)
            .ExecuteAsync(
                i =>
                {
                    received = (AutocompleteInteraction)i;
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            );

        var focused = Assert.Single(received!.Data.Options);
        Assert.Equal((input, type, true), (focused.Value, focused.Type, focused.Focused));
    }

    [Fact]
    public async Task Autocomplete_StringInputTooLong_ThrowsArgumentException()
    {
        var (discord, _, general, alice) = Seed();
        await using var _ = discord;

        Assert.Throws<ArgumentException>(() =>
            discord.Interactions.SlashCommand("airhorn", alice, general).Autocomplete("q", new string('x', 6001))
        );
    }
}
