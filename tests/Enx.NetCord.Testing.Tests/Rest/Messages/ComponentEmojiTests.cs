using System.Net;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Messages.MessagesTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Messages;

/// <summary>
/// The custom emoji of a button or of an option named by its <c>id</c> alone, all <c>EmojiProperties.Custom(id)</c> writes (PAR-INT-10, UR-196):
/// accepted, stored and answered with the name the response schema requires (<c>ComponentEmojiResponse</c>).
/// </summary>
public sealed class ComponentEmojiTests
{
    private const string CreateRoute = "POST /channels/{channel_id}/messages";
    private const string EditRoute = "PATCH /channels/{channel_id}/messages/{message_id}";
    private const string GetRoute = "GET /channels/{channel_id}/messages/{message_id}";

    private static IMessageComponentProperties[] Panel(ulong emojiId) =>
        [
            new ActionRowProperties([new ButtonProperties("go", EmojiProperties.Custom(emojiId), ButtonStyle.Primary)]),
            new StringMenuProperties("pick", [new("A", "a") { Emoji = EmojiProperties.Custom(emojiId) }, new("B", "b")]),
        ];

    private static void AssertPanel(IReadOnlyList<IMessageComponent> components, ulong id, string name, bool animated)
    {
        var button = Assert.IsType<Button>(Assert.Single(Assert.IsType<ActionRow>(components[0]).Components));
        var menu = Assert.IsType<StringMenu>(components[1]);
        foreach (var emoji in new[] { button.Emoji, menu.Options[0].Emoji })
        {
            Assert.NotNull(emoji);
            Assert.Equal(id, emoji.Id);
            Assert.Equal(name, emoji.Name);
            Assert.Equal(animated, emoji.Animated);
        }

        Assert.Null(menu.Options[1].Emoji);
    }

    [Theory]
    [Parity(CreateRoute)]
    [Parity(GetRoute)]
    [Parity("component:2")]
    [Parity("component:3")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendMessageAsync_EmojiOfTheFakeNamedByItsId_IsAnsweredWithItsName(bool animated)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var wave = guild.Emoji("wave", options: new SeededEmojiOptions { Animated = animated });
        using var rest = discord.CreateRestClient();

        var sent = await rest.SendMessageAsync(general.Id, new MessageProperties { Components = Panel(wave) }, cancellationToken: Ct);
        var read = await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct);

        AssertPanel(sent.Components, wave, "wave", animated);
        AssertPanel(read.Components, wave, "wave", animated);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity(GetRoute)]
    [Parity("component:2")]
    [Parity("component:3")]
    public async Task SendMessageAsync_EmojiUnknownToTheFakeNamedByItsId_IsAcceptedWithAnEmptyName()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        const ulong unknown = 123456789012345678;

        var sent = await rest.SendMessageAsync(general.Id, new MessageProperties { Components = Panel(unknown) }, cancellationToken: Ct);
        var read = await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct);

        // Hypothesis (UR-196): no source says what Discord does with an ID it does not know.
        AssertPanel(read.Components, unknown, string.Empty, animated: false);
    }

    [Fact]
    [Parity(EditRoute)]
    [Parity("component:2")]
    [Parity("component:3")]
    public async Task ModifyMessageAsync_EmojiNamedByItsId_IsAnsweredWithItsName()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var wave = guild.Emoji("wave");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(general.Id, new MessageProperties { Content = "x" }, cancellationToken: Ct);

        var edited = await rest.ModifyMessageAsync(general.Id, sent.Id, o => o.Components = Panel(wave), cancellationToken: Ct);
        var read = await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct);

        AssertPanel(edited.Components, wave, "wave", animated: false);
        AssertPanel(read.Components, wave, "wave", animated: false);
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("POST /webhooks/{webhook_id}/{webhook_token}")]
    [Parity("component:2")]
    public async Task InteractionResponseFollowupAndWebhook_EmojiNamedByItsId_AreAnsweredWithItsName()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var wave = guild.Emoji("wave");
        using var rest = discord.CreateRestClient();
        RestMessage? response = null;
        RestMessage? followup = null;

        await discord
            .Interactions.SlashCommand("panel", alice, general.Id)
            .ExecuteAsync(
                async i =>
                {
                    await rest.SendInteractionResponseAsync(
                        i.Id,
                        i.Token,
                        InteractionCallback.Message(new InteractionMessageProperties { Components = Panel(wave) }),
                        cancellationToken: Ct
                    );
                    response = await rest.GetInteractionResponseAsync(i.ApplicationId, i.Token, cancellationToken: Ct);
                    followup = await rest.SendInteractionFollowupMessageAsync(
                        i.ApplicationId,
                        i.Token,
                        new InteractionMessageProperties { Components = Panel(wave) },
                        cancellationToken: Ct
                    );
                },
                cancellationToken: Ct
            );
        var webhook = await rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        var executed = await rest.ExecuteWebhookAsync(
            webhook.Id,
            Assert.IsType<IncomingWebhook>(webhook).Token,
            new WebhookMessageProperties { Components = Panel(wave) },
            wait: true,
            withComponents: true,
            cancellationToken: Ct
        );

        AssertPanel(response!.Components, wave, "wave", animated: false);
        AssertPanel(followup!.Components, wave, "wave", animated: false);
        AssertPanel(executed!.Components, wave, "wave", animated: false);
    }

    [Theory]
    [Parity(CreateRoute)]
    [Parity("component:validation")]
    [Parity("50035")]
    [InlineData("""{}""")]
    [InlineData("""{"id":null}""")]
    [InlineData("""{"id":null,"name":null}""")]
    public async Task SendRequest_EmojiWithNeitherIdNorName_Is50035(string emoji)
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await SendRawFailingAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            $$$"""{"components":[{"type":1,"components":[{"type":2,"style":1,"label":"x","custom_id":"a","emoji":{{{emoji}}}}]}]}"""
        );

        AssertError(exception, HttpStatusCode.BadRequest, 50035);
        Assert.Equal(
            "BASE_TYPE_REQUIRED",
            Assert.Single(FieldErrors(exception, "components", "0", "components", "0", "emoji", "name")).Code
        );
    }
}
