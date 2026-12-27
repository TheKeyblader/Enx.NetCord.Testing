using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Interactions;

/// <summary>
/// The interaction callback and token routes of an application without the <c>MESSAGE_CONTENT</c> intent: the message is the bot's, so it is
/// readable, but the one it replies to may be a third party's. The message a message command ran on stays readable in the response to it
/// (hypothesis, UR-128).
/// </summary>
public sealed class InteractionMessageContentTests
{
    private const string CallbackRoute = "POST /interactions/{interaction_id}/{interaction_token}/callback";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FakeDiscord WithoutContentIntent() =>
        FakeDiscord.Create(new FakeDiscordOptions { PrivilegedIntents = GatewayIntents.GuildUsers });

    [Fact]
    [Parity("message-content")]
    [Parity(CallbackRoute)]
    [Parity("GET /webhooks/{webhook_id}/{webhook_token}/messages/@original")]
    [Parity("PATCH /webhooks/{webhook_id}/{webhook_token}/messages/@original")]
    public async Task ModifyMessageCallback_ReplyToAThirdPartyWithoutTheIntent_HidesTheReferencedMessage()
    {
        await using var discord = WithoutContentIntent();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var original = general.Message("secret", alice);
        using var rest = discord.CreateRestClient();
        var reply = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Content = "pick",
                Components = [new ActionRowProperties([new ButtonProperties("go", "Go", ButtonStyle.Primary)])],
                MessageReference = MessageReferenceProperties.Reply(original),
            },
            cancellationToken: Ct
        );

        InteractionCallbackResponse? callback = null;
        RestMessage? read = null;
        RestMessage? edited = null;
        await discord
            .Interactions.Button("go", alice, reply.Id)
            .ExecuteAsync(
                async i =>
                {
                    callback = await i.SendResponseAsync(
                        InteractionCallback.ModifyMessage(o => o.Content = "done"),
                        withResponse: true,
                        cancellationToken: Ct
                    );
                    read = await i.GetResponseAsync(cancellationToken: Ct);
                    edited = await i.ModifyResponseAsync(o => o.Content = "edited", cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        var answered = callback!.Resource!.Message!;
        foreach (var (message, content) in new[] { (answered, "done"), (read!, "done"), (edited!, "edited") })
        {
            Assert.Equal(content, message.Content);
            Assert.Single(message.Components);
            Assert.Equal(string.Empty, message.ReferencedMessage!.Content);
        }

        Assert.Equal("secret", discord.State.FindMessage(general.Id, original)!.Content);
    }

    [Fact]
    [Parity("message-content")]
    [Parity("GET /webhooks/{webhook_id}/{webhook_token}/messages/@original")]
    public async Task GetResponseAsync_MessageCommandResponseWithoutTheIntent_KeepsTheTargetReadable()
    {
        await using var discord = WithoutContentIntent();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var target = general.Message("target words", alice);
        using var rest = discord.CreateRestClient();

        RestMessage? read = null;
        await discord
            .Interactions.MessageCommand("Bookmark", alice, target)
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(InteractionCallback.Message("saved"), cancellationToken: Ct);
                    read = await i.GetResponseAsync(cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        Assert.Equal("target words", read!.ReferencedMessage!.Content);

        // Outside the response to the command, the same message is hidden (hypothesis, UR-128).
        Assert.Equal(string.Empty, (await rest.GetMessageAsync(general.Id, target, cancellationToken: Ct)).Content);
    }
}
