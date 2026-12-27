using System.Collections.Concurrent;
using System.Net;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Messages.MessagesTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Messages;

/// <summary>
/// The components of a message sent or edited through the channel routes (M2-05): stored normalized as for an interaction response, shown by
/// every path that shows the message, replaced by an edit, and the ones a component interaction is checked against.
/// </summary>
public sealed class MessageComponentsTests
{
    private static ActionRowProperties Row(params IActionRowComponentProperties[] components) => new(components);

    private static ButtonProperties Confirm() => new("confirm", "Confirm", ButtonStyle.Success);

    private static ButtonProperties Cancel() => new("cancel", "Cancel", ButtonStyle.Danger);

    private static Task ClickAsync(FakeDiscord discord, string customId, ulong user, ulong message) =>
        discord.Interactions.Button(customId, user, message).ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct);

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    public async Task SendMessageAsync_WithComponents_GetRendersThemNormalizedWithGeneratedIds()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "Panel", Components = [Row(Confirm()), new StringMenuProperties("menu", [new("A", "a")])] },
            cancellationToken: Ct
        );

        var read = await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct);
        Assert.Equal(2, sent.Components.Count);
        Assert.Equal(2, read.Components.Count);
        Assert.Equal("confirm", Assert.IsType<Button>(Assert.Single(Assert.IsType<ActionRow>(read.Components[0]).Components)).CustomId);
        using var raw = await GetRawAsync(rest, $"/channels/{general.Id}/messages/{sent.Id}");
        var components = raw.RootElement.GetProperty("components");

        // Document order: a row before its children, then the next row; a menu without limits gets min_values and max_values 1.
        Assert.Equal(1, components[0].GetProperty("id").GetInt32());
        Assert.Equal(2, components[0].GetProperty("components")[0].GetProperty("id").GetInt32());
        Assert.Equal(3, components[1].GetProperty("id").GetInt32());
        var menu = components[1].GetProperty("components")[0];
        Assert.Equal(4, menu.GetProperty("id").GetInt32());
        Assert.Equal(1, menu.GetProperty("min_values").GetInt32());
        Assert.Equal(1, menu.GetProperty("max_values").GetInt32());
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_OnlyComponents_IsNotAnEmptyMessage()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var sent = await rest.SendMessageAsync(general.Id, new MessageProperties { Components = [Row(Confirm())] }, cancellationToken: Ct);
        var empty = await SendRawFailingAsync(rest, HttpMethod.Post, $"/channels/{general.Id}/messages", """{"components":[]}""");

        Assert.Single(sent.Components);
        AssertError(empty, HttpStatusCode.BadRequest, 50006);
    }

    [Fact]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    public async Task GetMessageAsync_SentWithoutComponents_RendersAnEmptyList()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(general.Id, "plain", cancellationToken: Ct);
        var seeded = general.Message("seeded", discord.ApplicationId);

        using var raw = await GetRawAsync(rest, $"/channels/{general.Id}/messages/{sent.Id}");
        using var seededRaw = await GetRawAsync(rest, $"/channels/{general.Id}/messages/{seeded}");

        Assert.Equal(0, raw.RootElement.GetProperty("components").GetArrayLength());
        Assert.Equal(0, seededRaw.RootElement.GetProperty("components").GetArrayLength());
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("MESSAGE_CREATE")]
    public async Task SendMessageAsync_WithComponents_MessageCreateCarriesThem()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages });
        var created = new ConcurrentQueue<Message>();
        client.MessageCreate += message =>
        {
            created.Enqueue(message);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        await client.Rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "Panel", Components = [Row(Confirm())] },
            cancellationToken: Ct
        );
        await discord.Gateway.FlushAsync(Ct);

        var row = Assert.IsType<ActionRow>(Assert.Single(Assert.Single(created).Components));
        Assert.Equal("confirm", Assert.IsType<Button>(Assert.Single(row.Components)).CustomId);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendRequest_ComponentsNotAnArrayOrTooMany_Is50035()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var tooMany = "[" + string.Join(",", Enumerable.Repeat("""{"type":1,"components":[]}""", 41)) + "]";

        var notArray = await SendRawFailingAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            """{"content":"x","components":"nope"}"""
        );
        var many = await SendRawFailingAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            $$"""{"content":"x","components":{{tooMany}}}"""
        );

        AssertError(notArray, HttpStatusCode.BadRequest, 50035);
        Assert.Equal("BASE_TYPE_BAD_TYPE", Assert.Single(FieldErrors(notArray, "components")).Code);
        AssertError(many, HttpStatusCode.BadRequest, 50035);
        Assert.Equal("BASE_TYPE_MAX_LENGTH", Assert.Single(FieldErrors(many, "components")).Code);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    public async Task ModifyMessageAsync_NewComponents_ReplacesThemAndTheClickIsCheckedAgainstTheNewOnes()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "Panel", Components = [Row(Confirm())] },
            cancellationToken: Ct
        );

        var edited = await rest.ModifyMessageAsync(general.Id, sent.Id, o => o.Components = [Row(Cancel())], cancellationToken: Ct);

        var read = await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct);
        Assert.Equal(
            "cancel",
            Assert.IsType<Button>(Assert.Single(Assert.IsType<ActionRow>(Assert.Single(edited.Components)).Components)).CustomId
        );
        Assert.Equal(
            "cancel",
            Assert.IsType<Button>(Assert.Single(Assert.IsType<ActionRow>(Assert.Single(read.Components)).Components)).CustomId
        );
        Assert.Equal("Panel", read.Content);
        Assert.NotNull(read.EditedAt);
        await ClickAsync(discord, "cancel", alice, sent.Id);
        var removed = await Assert.ThrowsAsync<InvalidOperationException>(() => ClickAsync(discord, "confirm", alice, sent.Id));
        Assert.Contains("'confirm'", removed.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    public async Task ModifyMessageAsync_EmptyComponents_ClearsThemAndKeepsTheContent()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "Panel", Components = [Row(Confirm())] },
            cancellationToken: Ct
        );

        var edited = await rest.ModifyMessageAsync(general.Id, sent.Id, o => o.Components = [], cancellationToken: Ct);

        Assert.Empty(edited.Components);
        Assert.Empty((await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct)).Components);
        await Assert.ThrowsAsync<InvalidOperationException>(() => ClickAsync(discord, "confirm", alice, sent.Id));
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    public async Task SendRequest_PatchWithNullComponents_ClearsThemAndAnAbsentFieldKeepsThem()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "Panel", Components = [Row(Confirm())] },
            cancellationToken: Ct
        );

        using var unchanged = await SendRawAsync(
            rest,
            HttpMethod.Patch,
            $"/channels/{general.Id}/messages/{sent.Id}",
            """{"content":"v2"}"""
        );
        using var cleared = await SendRawAsync(
            rest,
            HttpMethod.Patch,
            $"/channels/{general.Id}/messages/{sent.Id}",
            """{"components":null}"""
        );

        Assert.Equal(1, unchanged.RootElement.GetProperty("components").GetArrayLength());
        Assert.Equal(0, cleared.RootElement.GetProperty("components").GetArrayLength());
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    [Parity("50006")]
    public async Task ModifyMessageAsync_EmptyContentOnAMessageWithComponents_IsNotAnEmptyMessage()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "Panel", Components = [Row(Confirm())] },
            cancellationToken: Ct
        );
        var plain = await rest.SendMessageAsync(general.Id, "plain", cancellationToken: Ct);

        var edited = await rest.ModifyMessageAsync(general.Id, sent.Id, o => o.Content = string.Empty, cancellationToken: Ct);
        var emptied = await SendRawFailingAsync(
            rest,
            HttpMethod.Patch,
            $"/channels/{general.Id}/messages/{plain.Id}",
            """{"content":""}"""
        );
        var cleared = await SendRawFailingAsync(
            rest,
            HttpMethod.Patch,
            $"/channels/{general.Id}/messages/{edited.Id}",
            """{"components":[]}"""
        );

        Assert.Equal(string.Empty, edited.Content);
        Assert.Single(edited.Components);
        AssertError(emptied, HttpStatusCode.BadRequest, 50006);
        AssertError(cleared, HttpStatusCode.BadRequest, 50006);
        Assert.Single((await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct)).Components);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    [Parity("MESSAGE_UPDATE")]
    public async Task ModifyMessageAsync_NewComponents_MessageUpdateCarriesThem()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages });
        var updated = new ConcurrentQueue<Message>();
        client.MessageUpdate += message =>
        {
            updated.Enqueue(message);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var sent = await client.Rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "Panel", Components = [Row(Confirm())] },
            cancellationToken: Ct
        );

        await client.Rest.ModifyMessageAsync(general.Id, sent.Id, o => o.Components = [Row(Cancel())], cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var row = Assert.IsType<ActionRow>(Assert.Single(Assert.Single(updated).Components));
        Assert.Equal("cancel", Assert.IsType<Button>(Assert.Single(row.Components)).CustomId);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    public async Task SendRequest_PatchComponentsOfAnotherAuthorsMessage_Is50005()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var theirs = general.Message("hers", alice);
        using var rest = discord.CreateRestClient();

        var exception = await SendRawFailingAsync(
            rest,
            HttpMethod.Patch,
            $"/channels/{general.Id}/messages/{theirs}",
            """{"components":[{"type":1,"components":[{"type":2,"style":1,"label":"x","custom_id":"x"}]}]}"""
        );

        AssertError(exception, HttpStatusCode.Forbidden, 50005);
    }
}
