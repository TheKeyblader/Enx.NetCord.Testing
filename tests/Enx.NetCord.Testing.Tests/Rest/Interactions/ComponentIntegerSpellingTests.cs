using System.Globalization;
using System.Text;
using System.Text.Json;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Messages.MessagesTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Interactions;

/// <summary>
/// The integers of a component written as strings (PAR-INT-06): the reader takes that spelling, as it does for the <c>type</c> of a channel (hypothesis:
/// UR-098), so what is kept and answered is the integer, the only spelling NetCord reads. NetCord never writes them: the requests are raw.
/// </summary>
public sealed class ComponentIntegerSpellingTests
{
    private const string CallbackRoute = "POST /interactions/{interaction_id}/{interaction_token}/callback";

    private static async Task<(InteractionResult Result, ulong User, ulong Channel)> RespondAsync(
        FakeDiscord discord,
        RestClient rest,
        string body
    )
    {
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var result = await discord
            .Interactions.SlashCommand("panel", alice, general.Id)
            .ExecuteAsync(
                async i =>
                {
                    using var content = new StringContent(body, Encoding.UTF8, "application/json");
                    await rest.SendRequestAsync(
                        HttpMethod.Post,
                        content,
                        $"/interactions/{i.Id}/{i.Token}/callback",
                        cancellationToken: Ct
                    );
                },
                cancellationToken: Ct
            );
        return (result, alice, general.Id);
    }

    private static string Panel(string button, string menu) =>
        $$$"""{"type":4,"data":{"components":[{"type":1,"id":"1","components":[{{{button}}}]},{"type":1,"components":[{{{menu}}}]}]}}""";

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("component:1")]
    [Parity("component:2")]
    [Parity("component:3")]
    [Parity("interaction:3/button")]
    public async Task SendRequest_IntegersOfMessageComponentsAsStrings_AreKeptAndAnsweredAsIntegers()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var (result, alice, channel) = await RespondAsync(
            discord,
            rest,
            Panel(
                """{"type":2,"id":"3","style":"2","label":"Go","custom_id":"go"}""",
                """{"type":3,"id":"0","custom_id":"pick","min_values":"0","max_values":"2","options":[{"label":"A","value":"a"},{"label":"B","value":"b"}]}"""
            )
        );

        var message = result.Response!;
        using var raw = await GetRawAsync(rest, $"/channels/{channel}/messages/{message.Id}");
        var components = raw.RootElement.GetProperty("components");
        Assert.Equal("1", components[0].GetProperty("id").GetRawText());
        var button = components[0].GetProperty("components")[0];
        Assert.Equal(("3", "2"), (button.GetProperty("id").GetRawText(), button.GetProperty("style").GetRawText()));

        // An id left out or "0" is generated, and skips "1" and "3", which were given as strings.
        Assert.Equal("2", components[1].GetProperty("id").GetRawText());
        var menu = components[1].GetProperty("components")[0];
        Assert.Equal("4", menu.GetProperty("id").GetRawText());
        Assert.Equal(("0", "2"), (menu.GetProperty("min_values").GetRawText(), menu.GetProperty("max_values").GetRawText()));

        // NetCord reads the message, and the interactions see the same values.
        var read = await rest.GetMessageAsync(channel, message.Id, cancellationToken: Ct);
        var readButton = Assert.IsType<Button>(Assert.Single(Assert.IsType<ActionRow>(read.Components[0]).Components));
        Assert.Equal((3, ButtonStyle.Secondary), (readButton.Id, readButton.Style));
        ButtonInteraction? clicked = null;
        await discord
            .Interactions.Button("go", alice, message.Id)
            .ExecuteAsync(
                i =>
                {
                    clicked = Assert.IsType<ButtonInteraction>(i);
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            );
        Assert.Equal(3, clicked!.Data.Id);
        await discord
            .Interactions.StringMenu("pick", alice, message.Id, "a", "b")
            .ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("component:2")]
    [Parity("component:9")]
    [Parity("component:10")]
    [Parity("component:17")]
    [Parity("interaction:3/button")]
    public async Task SendRequest_IdsOfNestedV2ComponentsAsStrings_AreKeptAndSkippedByTheGeneratedOnes()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var (result, alice, channel) = await RespondAsync(
            discord,
            rest,
            """
            {"type":4,"data":{"flags":32768,"components":[
              {"type":17,"id":"4","accent_color":"255","components":[
                {"type":9,"id":"1","components":[{"type":10,"content":"Ready?"}],
                 "accessory":{"type":2,"id":"2","style":"1","label":"Go","custom_id":"go"}},
                {"type":14,"spacing":"2"}]}]}}
            """
        );

        var message = result.Response!;
        using var raw = await GetRawAsync(rest, $"/channels/{channel}/messages/{message.Id}");
        var container = raw.RootElement.GetProperty("components")[0];
        var section = container.GetProperty("components")[0];
        var accessory = section.GetProperty("accessory");
        var separator = container.GetProperty("components")[1];
        Assert.Equal(("4", "255"), (container.GetProperty("id").GetRawText(), container.GetProperty("accent_color").GetRawText()));
        Assert.Equal("1", section.GetProperty("id").GetRawText());
        Assert.Equal(("2", "1"), (accessory.GetProperty("id").GetRawText(), accessory.GetProperty("style").GetRawText()));

        // The text and the separator have no id: 1, 2 and 4 are taken.
        Assert.Equal("3", section.GetProperty("components")[0].GetProperty("id").GetRawText());
        Assert.Equal(("5", "2"), (separator.GetProperty("id").GetRawText(), separator.GetProperty("spacing").GetRawText()));

        var read = await rest.GetMessageAsync(channel, message.Id, cancellationToken: Ct);
        Assert.Equal(4, Assert.IsType<ComponentContainer>(Assert.Single(read.Components)).Id);
        ButtonInteraction? clicked = null;
        await discord
            .Interactions.Button("go", alice, message.Id)
            .ExecuteAsync(
                i =>
                {
                    clicked = Assert.IsType<ButtonInteraction>(i);
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            );
        Assert.Equal(2, clicked!.Data.Id);
    }

    /// <summary>
    /// A boolean in another spelling has the same effect on the interactions as the JSON one. The message is sent and read as raw JSON: this boolean
    /// is answered as sent, a spelling NetCord does not read.
    /// </summary>
    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("component:2")]
    [Parity("interaction:3/button")]
    public async Task SendRequest_ButtonDisabledAsAString_CannotBeClicked()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var content = new StringContent(
            """{"components":[{"type":1,"components":[{"type":2,"style":1,"label":"Go","custom_id":"go","disabled":"true"}]}]}""",
            Encoding.UTF8,
            "application/json"
        );
        await using var response = await rest.SendRequestAsync(
            HttpMethod.Post,
            content,
            $"/channels/{general.Id}/messages",
            cancellationToken: Ct
        );
        using var created = await JsonDocument.ParseAsync(response, cancellationToken: Ct);
        var message = ulong.Parse(created.RootElement.GetProperty("id").GetString()!, CultureInfo.InvariantCulture);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord.Interactions.Button("go", alice, message).ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct)
        );
        Assert.Contains("is disabled", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:9")]
    [Parity("component:4")]
    [Parity("interaction:5")]
    public async Task SendRequest_ModalFieldRequiredAsZero_CanBeLeftEmpty()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var (opened, _, _) = await RespondAsync(
            discord,
            rest,
            """
            {"type":9,"data":{"custom_id":"form","title":"Form","components":[
              {"type":18,"label":"Note","component":{"type":4,"custom_id":"note","style":1,"required":0}}]}}
            """
        );

        ModalInteraction? received = null;
        await discord
            .Interactions.ModalSubmit(opened)
            .ExecuteAsync(
                i =>
                {
                    received = Assert.IsType<ModalInteraction>(i);
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            );

        var label = Assert.IsType<Label>(Assert.Single(received!.Data.Components));
        Assert.Equal(string.Empty, Assert.IsType<TextInput>(label.Component).Value);
    }

    /// <summary>An enumeration is read as Discord reads the <c>type</c> of a channel (UR-004), with more spellings than an integer.</summary>
    [Theory]
    [Parity(CallbackRoute)]
    [Parity("component:2")]
    [InlineData("\" 3 \"", 3)]
    [InlineData("\"\\u00a03\"", 3)]
    [InlineData("\"+3\"", 3)]
    [InlineData("\"0_3\"", 3)]
    [InlineData("true", 1)]
    public async Task SendRequest_ButtonStyleInAnotherSpelling_IsAnsweredAsAnInteger(string style, int expected)
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var (result, _, channel) = await RespondAsync(
            discord,
            rest,
            Panel("""{"type":2,"style":""" + style + ""","label":"Go","custom_id":"go"}""", """{"type":5,"custom_id":"who"}""")
        );

        using var raw = await GetRawAsync(rest, $"/channels/{channel}/messages/{result.Response!.Id}");
        var button = raw.RootElement.GetProperty("components")[0].GetProperty("components")[0];
        Assert.Equal(JsonValueKind.Number, button.GetProperty("style").ValueKind);
        Assert.Equal(expected, button.GetProperty("style").GetInt32());
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:9")]
    [Parity("component:4")]
    [Parity("component:22")]
    [Parity("interaction:5")]
    public async Task SendRequest_IntegersOfAModalAsStrings_BoundItsSubmission()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var (opened, _, _) = await RespondAsync(
            discord,
            rest,
            """
            {"type":9,"data":{"custom_id":"form","title":"Form","components":[
              {"type":18,"id":"8","label":"Code","component":{"type":4,"id":"9","custom_id":"code","style":"1","min_length":"3","max_length":"5"}},
              {"type":18,"label":"Days","component":{"type":22,"custom_id":"days","min_values":"0","max_values":"1","required":"False",
                "options":[{"label":"A","value":"a"},{"label":"B","value":"b"}]}}]}}
            """
        );

        ModalSubmitRequest Submit(string code) => discord.Interactions.ModalSubmit(opened).WithText("code", code);
        var tooShort = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Submit("ab").ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct)
        );
        var tooMany = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Submit("abc").WithCheckboxGroup("days", "a", "b").ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct)
        );
        ModalInteraction? received = null;
        await Submit("abc")
            .ExecuteAsync(
                i =>
                {
                    received = Assert.IsType<ModalInteraction>(i);
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            );

        Assert.Contains("takes 3 to 5 characters", tooShort.Message, StringComparison.Ordinal);
        Assert.Contains("takes 0 to 1 values", tooMany.Message, StringComparison.Ordinal);
        var label = Assert.IsType<Label>(received!.Data.Components[0]);
        Assert.Equal((8, 9), (label.Id, Assert.IsType<TextInput>(label.Component).Id));
        Assert.Empty(Assert.IsType<CheckboxGroup>(Assert.IsType<Label>(received.Data.Components[1]).Component).CheckedValues);
    }
}
