using System.Text.Json;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Messages.MessagesTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Interactions;

/// <summary>
/// The booleans of a component in the other spellings the reader takes (PAR-INT-08; observed for the booleans of a channel, UR-004, extrapolated
/// here: UR-098) and the nulls the response schemas do not allow: what is kept and answered is what the <c>*ComponentResponse</c> schemas say, the only
/// form NetCord reads. NetCord never writes them: the requests are raw.
/// </summary>
public sealed class ComponentBooleanSpellingTests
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
                    using var content = Json(body);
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

    // A button and a string select whose booleans are all written as value.
    private static string Panel(string value) => $$$"""
        {"components":[
          {"type":1,"components":[{"type":2,"style":1,"label":"Go","custom_id":"go","disabled":{{{value}}}}]},
          {"type":1,"components":[{"type":3,"custom_id":"pick","disabled":{{{value}}},"options":[
            {"label":"A","value":"a","default":{{{value}}}},{"label":"B","value":"b"}]}]},
          {"type":1,"components":[{"type":5,"custom_id":"who","disabled":{{{value}}}}]}]}
        """;

    private static void AssertPanel(IReadOnlyList<IMessageComponent> components, bool expected)
    {
        var button = Assert.IsType<Button>(Assert.Single(Assert.IsType<ActionRow>(components[0]).Components));
        var menu = Assert.IsType<StringMenu>(components[1]);
        Assert.Equal(expected, button.Disabled);
        Assert.Equal(expected, menu.Disabled);
        Assert.Equal([expected, false], menu.Options.Select(option => option.Default));
        Assert.Equal(expected, Assert.IsType<UserMenu>(components[2]).Disabled);
    }

    [Theory]
    [Parity(CallbackRoute)]
    [Parity("component:2")]
    [Parity("component:3")]
    [Parity("component:5")]
    [Parity("interaction:3/button")]
    [InlineData("\"true\"", true)]
    [InlineData("\"True\"", true)]
    [InlineData("\"1\"", true)]
    [InlineData("1", true)]
    [InlineData("true", true)]
    [InlineData("\"false\"", false)]
    [InlineData("\"0\"", false)]
    [InlineData("0", false)]
    public async Task SendRequest_BooleansOfAResponseInAnotherSpelling_AreReadByNetCordAndEnforced(string value, bool expected)
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var (result, alice, channel) = await RespondAsync(discord, rest, $$"""{"type":4,"data":{{Panel(value)}}}""");

        var message = result.Response!;
        AssertPanel(message.Components, expected);
        AssertPanel((await rest.GetMessageAsync(channel, message.Id, cancellationToken: Ct)).Components, expected);

        var click = discord.Interactions.Button("go", alice, message.Id).ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct);
        if (expected)
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => click);
            Assert.Contains("is disabled", refused.Message, StringComparison.Ordinal);
        }
        else
        {
            await click;
        }
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    [Parity("component:2")]
    [Parity("component:3")]
    [Parity("interaction:3/button")]
    public async Task SendRequest_BooleansOfAChannelMessageInAnotherSpelling_AreReadByNetCord()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var guild = discord.Seed.Guild("Test");
        var channel = guild.TextChannel("general").Id;
        var alice = guild.Member("alice");

        using var created = await SendRawAsync(rest, HttpMethod.Post, $"/channels/{channel}/messages", Panel("\"true\""));
        var message = Assert.Single(await rest.GetMessagesAsync(channel).ToListAsync(Ct));
        AssertPanel(message.Components, true);
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord.Interactions.Button("go", alice, message.Id).ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct)
        );
        Assert.Contains("is disabled", refused.Message, StringComparison.Ordinal);

        using var edited = await SendRawAsync(rest, HttpMethod.Patch, $"/channels/{channel}/messages/{message.Id}", Panel("0"));
        AssertPanel((await rest.GetMessageAsync(channel, message.Id, cancellationToken: Ct)).Components, false);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("component:2")]
    [Parity("component:3")]
    [Parity("component:5")]
    public async Task SendRequest_NullsTheResponseSchemaDoesNotAllow_AreTheFieldsLeftOut()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var (result, _, channel) = await RespondAsync(
            discord,
            rest,
            """
            {"type":4,"data":{"components":[
              {"type":1,"components":[{"type":2,"style":1,"label":"Go","custom_id":"go","disabled":null}]},
              {"type":1,"components":[{"type":3,"custom_id":"pick","min_values":null,"max_values":null,"disabled":null,"options":[
                {"label":"A","value":"a","default":null}]}]},
              {"type":1,"components":[{"type":5,"custom_id":"who","min_values":null,"max_values":3}]}]}}
            """
        );

        // min_values and max_values are required integers of the response, 1 by default; disabled and default are optional booleans.
        var message = result.Response!;
        using var raw = await GetRawAsync(rest, $"/channels/{channel}/messages/{message.Id}");
        var rows = raw.RootElement.GetProperty("components").EnumerateArray().Select(row => row.GetProperty("components")[0]).ToList();
        Assert.False(rows[0].TryGetProperty("disabled", out _));
        Assert.False(rows[1].TryGetProperty("disabled", out _));
        Assert.False(rows[1].GetProperty("options")[0].TryGetProperty("default", out _));
        Assert.Equal(("1", "1"), Bounds(rows[1]));
        Assert.Equal(("1", "3"), Bounds(rows[2]));

        var menu = Assert.IsType<StringMenu>(message.Components[1]);
        Assert.Equal((1, 1), (menu.MinValues, menu.MaxValues));
        Assert.False(Assert.Single(menu.Options).Default);

        static (string, string) Bounds(JsonElement menu) =>
            (menu.GetProperty("min_values").GetRawText(), menu.GetProperty("max_values").GetRawText());
    }

    [Theory]
    [Parity(CallbackRoute)]
    [Parity("component:5")]
    [Parity("component:6")]
    [Parity("component:7")]
    [Parity("component:8")]
    [InlineData(5, typeof(UserMenu))]
    [InlineData(6, typeof(RoleMenu))]
    [InlineData(7, typeof(MentionableMenu))]
    [InlineData(8, typeof(ChannelMenu))]
    public async Task SendRequest_NullBoundsOfAnEntitySelect_AreAnsweredAsOne(int type, Type expected)
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var (result, _, channel) = await RespondAsync(
            discord,
            rest,
            $$$"""
            {"type":4,"data":{"components":[
              {"type":1,"components":[{"type":{{{type}}},"custom_id":"who","min_values":null,"max_values":null}]}]}}
            """
        );

        AssertBounds(result.Response!.Components);
        AssertBounds((await rest.GetMessageAsync(channel, result.Response.Id, cancellationToken: Ct)).Components);

        void AssertBounds(IReadOnlyList<IMessageComponent> components)
        {
            var menu = Assert.IsType<Menu>(Assert.Single(components), exactMatch: false);
            Assert.IsType(expected, menu);
            Assert.Equal((1, 1), (menu.MinValues, menu.MaxValues));
        }
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("component:11")]
    [Parity("component:12")]
    [Parity("component:14")]
    [Parity("component:17")]
    public async Task SendRequest_BooleansOfV2ComponentsInAnotherSpelling_AreReadByNetCord()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var (result, _, channel) = await RespondAsync(
            discord,
            rest,
            """
            {"type":4,"data":{"flags":32768,"components":[
              {"type":17,"spoiler":"true","components":[
                {"type":14,"divider":"0"},
                {"type":14,"divider":null},
                {"type":12,"items":[{"media":{"url":"https://example.com/a.png"},"spoiler":1},{"media":{"url":"https://example.com/b.png"},"spoiler":null}]},
                {"type":9,"components":[{"type":10,"content":"Hi"}],
                 "accessory":{"type":11,"media":{"url":"https://example.com/c.png"},"spoiler":"True"}}]}]}}
            """
        );

        AssertContainer(result.Response!.Components);
        AssertContainer((await rest.GetMessageAsync(channel, result.Response.Id, cancellationToken: Ct)).Components);

        static void AssertContainer(IReadOnlyList<IMessageComponent> components)
        {
            var container = Assert.IsType<ComponentContainer>(Assert.Single(components));
            Assert.True(container.Spoiler);
            Assert.False(Assert.IsType<ComponentSeparator>(container.Components[0]).Divider);
            Assert.True(Assert.IsType<ComponentSeparator>(container.Components[1]).Divider);
            Assert.Equal([true, false], Assert.IsType<MediaGallery>(container.Components[2]).Items.Select(item => item.Spoiler));
            Assert.True(Assert.IsType<Thumbnail>(Assert.IsType<ComponentSection>(container.Components[3]).Accessory).Spoiler);
        }
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:9")]
    [Parity("component:4")]
    [Parity("component:21")]
    [Parity("component:23")]
    [Parity("interaction:5")]
    public async Task SendRequest_BooleansOfAModalInAnotherSpelling_ApplyToItsSubmission()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var (opened, _, _) = await RespondAsync(
            discord,
            rest,
            """
            {"type":9,"data":{"custom_id":"form","title":"Form","components":[
              {"type":18,"label":"Note","component":{"type":4,"custom_id":"note","style":1,"required":0}},
              {"type":18,"label":"Size","component":{"type":21,"custom_id":"size","options":[
                {"label":"S","value":"s","default":null},{"label":"M","value":"m","default":"true"}]}},
              {"type":18,"label":"Agree","component":{"type":23,"custom_id":"agree","default":"1"}}]}}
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

        var fields = received!.Data.Components.Select(component => Assert.IsType<Label>(component).Component).ToList();
        Assert.Equal(string.Empty, Assert.IsType<TextInput>(fields[0]).Value);
        Assert.Equal("m", Assert.IsType<RadioGroup>(fields[1]).SelectedValue);
        Assert.True(Assert.IsType<Checkbox>(fields[2]).Checked);
    }
}
