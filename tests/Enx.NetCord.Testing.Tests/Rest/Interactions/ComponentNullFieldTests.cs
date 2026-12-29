using System.Net;
using System.Text.Json;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Messages.MessagesTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Interactions;

/// <summary>
/// The optional fields of a component sent as <see langword="null"/> (PAR-INT-09): the request schemas take it, the <c>*ComponentResponse</c> schemas do
/// not, so the field is answered as if it had been left out (hypothesis: UR-098). NetCord never writes these nulls: the requests are raw.
/// </summary>
public sealed class ComponentNullFieldTests
{
    private const string CreateRoute = "POST /channels/{channel_id}/messages";
    private const string EditRoute = "PATCH /channels/{channel_id}/messages/{message_id}";
    private const string CallbackRoute = "POST /interactions/{interaction_id}/{interaction_token}/callback";

    private const string Panel = """
        "components":[
          {"type":1,"components":[
            {"type":2,"style":1,"custom_id":"go","label":null,"emoji":{"name":"👋"}},
            {"type":2,"style":5,"custom_id":null,"label":"Docs","url":"https://example.com","emoji":null}]},
          {"type":1,"components":[{"type":3,"custom_id":"pick","placeholder":null,"options":[
            {"label":"A","value":"a","description":null,"emoji":null}]}]},
          {"type":1,"components":[{"type":5,"custom_id":"who","placeholder":null,"default_values":null}]},
          {"type":1,"components":[{"type":8,"custom_id":"where","placeholder":null,"default_values":null,"channel_types":null}]}]
        """;

    private static void AssertPanel(JsonElement message)
    {
        var rows = message.GetProperty("components").EnumerateArray().Select(row => row.GetProperty("components")).ToList();
        Assert.Equal(["custom_id", "emoji", "id", "style", "type"], Names(rows[0][0]));
        Assert.Equal(["id", "label", "style", "type", "url"], Names(rows[0][1]));
        Assert.Equal(["custom_id", "id", "max_values", "min_values", "options", "type"], Names(rows[1][0]));
        Assert.Equal(["label", "value"], Names(rows[1][0].GetProperty("options")[0]));
        Assert.Equal(["custom_id", "id", "max_values", "min_values", "type"], Names(rows[2][0]));
        Assert.Equal(["custom_id", "id", "max_values", "min_values", "type"], Names(rows[3][0]));

        static IEnumerable<string> Names(JsonElement component) =>
            component.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal);
    }

    [Theory]
    [Parity(CreateRoute)]
    [Parity("component:1")]
    [InlineData("label", """{"type":2,"style":1,"custom_id":"a","label":null,"emoji":{"name":"👋"}}""")]
    [InlineData("emoji", """{"type":2,"style":1,"custom_id":"a","label":"A","emoji":null}""")]
    [InlineData("custom_id", """{"type":2,"style":5,"custom_id":null,"label":"A","url":"https://example.com"}""")]
    [InlineData("placeholder", """{"type":3,"custom_id":"a","placeholder":null,"options":[{"label":"A","value":"a"}]}""")]
    [InlineData("description", """{"type":3,"custom_id":"a","options":[{"label":"A","value":"a","description":null}]}""")]
    [InlineData("emoji", """{"type":3,"custom_id":"a","options":[{"label":"A","value":"a","emoji":null}]}""")]
    [InlineData("placeholder", """{"type":5,"custom_id":"a","placeholder":null}""")]
    [InlineData("default_values", """{"type":5,"custom_id":"a","default_values":null}""")]
    [InlineData("default_values", """{"type":6,"custom_id":"a","default_values":null}""")]
    [InlineData("default_values", """{"type":7,"custom_id":"a","default_values":null}""")]
    [InlineData("default_values", """{"type":8,"custom_id":"a","default_values":null}""")]
    [InlineData("channel_types", """{"type":8,"custom_id":"a","channel_types":null}""")]
    public async Task SendRequest_NullField_IsAnsweredAsAbsent(string field, string component)
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        using var created = await SendRawAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            $$"""{"components":[{"type":1,"components":[{{component}}]}]}"""
        );

        Assert.DoesNotContain($"\"{field}\"", created.RootElement.GetProperty("components").GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity(EditRoute)]
    [Parity("component:2")]
    [Parity("component:3")]
    [Parity("component:5")]
    [Parity("component:8")]
    public async Task SendRequest_NullFieldsOfAChannelMessage_AreTheFieldsLeftOut()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        using var created = await SendRawAsync(rest, HttpMethod.Post, $"/channels/{general.Id}/messages", $$"""{{{Panel}}}""");
        AssertPanel(created.RootElement);

        var plain = await rest.SendMessageAsync(general.Id, "plain", cancellationToken: Ct);
        using var edited = await SendRawAsync(rest, HttpMethod.Patch, $"/channels/{general.Id}/messages/{plain.Id}", $$"""{{{Panel}}}""");
        AssertPanel(edited.RootElement);
        using var read = await GetRawAsync(rest, $"/channels/{general.Id}/messages/{plain.Id}");
        AssertPanel(read.RootElement);

        var components = (await rest.GetMessageAsync(general.Id, plain.Id, cancellationToken: Ct)).Components;
        Assert.Equal("Docs", Assert.IsType<LinkButton>(Assert.IsType<ActionRow>(components[0]).Components[1]).Label);
        Assert.Null(Assert.Single(Assert.IsType<StringMenu>(components[1]).Options).Description);
        Assert.Null(Assert.IsType<ChannelMenu>(components[3]).Placeholder);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:4")]
    [Parity("component:2")]
    [Parity("component:3")]
    [Parity("interaction:3/string_select")]
    public async Task SendRequest_NullFieldsOfAnInteractionResponse_AreTheFieldsLeftOut()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        var shown = await discord
            .Interactions.SlashCommand("panel", alice, general.Id)
            .ExecuteAsync(
                async i =>
                {
                    using var content = Json($$$"""{"type":4,"data":{{{{Panel}}}}}""");
                    await rest.SendRequestAsync(
                        HttpMethod.Post,
                        content,
                        $"/interactions/{i.Id}/{i.Token}/callback",
                        cancellationToken: Ct
                    );
                },
                cancellationToken: Ct
            );

        using var read = await GetRawAsync(rest, $"/channels/{general.Id}/messages/{shown.Response!.Id}");
        AssertPanel(read.RootElement);

        // The message is as usable as one without these fields.
        await discord
            .Interactions.StringMenu("pick", alice, shown.Response.Id, "a")
            .ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("component:11")]
    [Parity("component:12")]
    [Parity("component:17")]
    public async Task SendRequest_NullFieldsTheResponseSchemaAllows_AreAnsweredNull()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        using var created = await SendRawAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            """
            {"flags":32768,"components":[{"type":17,"accent_color":null,"components":[
              {"type":12,"items":[{"media":{"url":"https://example.com/a.png"},"description":null}]},
              {"type":9,"components":[{"type":10,"content":"Hi"}],
               "accessory":{"type":11,"media":{"url":"https://example.com/b.png"},"description":null}}]}]}
            """
        );

        var container = created.RootElement.GetProperty("components")[0];
        Assert.Equal(JsonValueKind.Null, container.GetProperty("accent_color").ValueKind);
        var nested = container.GetProperty("components");
        Assert.Equal(JsonValueKind.Null, nested[0].GetProperty("items")[0].GetProperty("description").ValueKind);
        Assert.Equal(JsonValueKind.Null, nested[1].GetProperty("accessory").GetProperty("description").ValueKind);
    }

    [Theory]
    [Parity(CreateRoute)]
    [Parity("component:validation")]
    [Parity("50035")]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public async Task SendRequest_MinValuesAboveANullMaxValues_Is50035(int type)
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var options =
            type == 3 ? ""","options":[{"label":"A","value":"a"},{"label":"B","value":"b"},{"label":"C","value":"c"}]""" : string.Empty;

        var exception = await SendRawFailingAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            $$"""{"components":[{"type":1,"components":[{"type":{{type}},"custom_id":"m","min_values":3,"max_values":null{{options}}}]}]}"""
        );

        AssertError(exception, HttpStatusCode.BadRequest, 50035);
        Assert.Equal(
            "SELECT_COMPONENT_MIN_VALUES_EXCEEDS_MAX_VALUES",
            Assert.Single(FieldErrors(exception, "components", "0", "components", "0", "min_values")).Code
        );
    }
}
