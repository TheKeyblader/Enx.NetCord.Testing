using System.Net;
using Enx.NetCord.Testing.Rest;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Interactions;

/// <summary>
/// The upload limits on the interaction routes (M2-19): the callback and the token routes read their body with the shared
/// <see cref="MessageFormReaders.TryReadBody"/>, so a file over 20 MiB or a body over 25 MiB is refused with <c>413</c> <c>40005</c> before
/// anything else of the request is judged (status, message and order are hypotheses, UR-106).
/// </summary>
public sealed class InteractionUploadLimitTests
{
    private const string CallbackRoute = "POST /interactions/{interaction_id}/{interaction_token}/callback";
    private const string ExecuteRoute = "POST /webhooks/{webhook_id}/{webhook_token}";
    private const string EditOriginalRoute = "PATCH /webhooks/{webhook_id}/{webhook_token}/messages/@original";
    private const string EditMessageRoute = "PATCH /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (FakeDiscord Discord, ulong Channel, ulong Alice) Seed()
    {
        var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        return (discord, general.Id, alice);
    }

    private static AttachmentProperties File(int size, string name = "big.bin") => new(name, new MemoryStream(new byte[size]));

    private static InteractionMessageProperties Upload(params int[] sizes) =>
        new() { Content = "files", Attachments = [.. sizes.Select((size, index) => File(size, $"f{index}.bin"))] };

    // Runs a slash command whose handler sends the initial response, and keeps the NetCord interaction for the token routes.
    private static async Task<(InteractionResult Result, Interaction Interaction)> RespondAsync(
        FakeDiscord discord,
        ulong user,
        ulong channel
    )
    {
        Interaction kept = null!;
        var result = await discord
            .Interactions.SlashCommand("ping", user, channel)
            .ExecuteAsync(
                i =>
                {
                    kept = i;
                    return i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
                },
                cancellationToken: Ct
            );
        return (result, kept);
    }

    private static void AssertTooLarge(RestException exception)
    {
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, exception.StatusCode);
        Assert.Equal(40005, exception.Error!.Code);
        Assert.Equal("Request entity too large. Try sending something smaller in size", exception.Error.Message);
    }

    // ----- Callback ---------------------------------------------------------------------------------------------------------------

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:4")]
    public async Task SendResponseAsync_FileOfExactlyTheLimit_IsAccepted()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                i => i.SendResponseAsync(InteractionCallback.Message(Upload(MessageFormReaders.MaxFileSize)), cancellationToken: Ct),
                cancellationToken: Ct
            );

        Assert.Equal(MessageFormReaders.MaxFileSize, Assert.Single(result.Response!.Attachments).Size);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("40005")]
    [Parity("rule:rejected-callbacks")]
    public async Task SendResponseAsync_FileOneByteOverTheLimit_Returns413AndLeavesTheInteractionUnacknowledged()
    {
        // UR-106: 20 MiB per file (reference.mdx, « Uploading Files »); 413 and the place of 40005 are hypotheses.
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        using var subscription = discord.State.SubscribeGateway();
        RestException? refused = null;

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                async i =>
                {
                    refused = await Assert.ThrowsAsync<RestException>(() =>
                        i.SendResponseAsync(InteractionCallback.Message(Upload(MessageFormReaders.MaxFileSize + 1)), cancellationToken: Ct)
                    );

                    // Only the interaction itself was published: the refused response created no message.
                    Assert.IsType<InteractionCreated>(Assert.Single(Drain(subscription)));

                    // Nothing was acknowledged: a response within the limits is still the initial one.
                    await i.SendResponseAsync(InteractionCallback.Message("small"), cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        AssertTooLarge(refused!);
        var rejected = Assert.Single(result.RejectedCallbacks);
        Assert.Equal(
            (
                (InteractionCallbackType?)InteractionCallbackType.Message,
                HttpStatusCode.RequestEntityTooLarge,
                40005,
                InteractionCallbackEntry.Rest
            ),
            (rejected.Type, rejected.StatusCode, rejected.ErrorCode, rejected.Entry)
        );
        Assert.Equal("small", result.Response!.Content);
        Assert.Equal(
            [HttpStatusCode.RequestEntityTooLarge, HttpStatusCode.NoContent],
            discord.Recorded.ShouldHaveRequested(CallbackRoute).Select(r => r.StatusCode!.Value)
        );
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("40005")]
    public async Task SendResponseAsync_FilesThatTogetherExceedTheRequestLimit_Returns413()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        const int Half = (MessageFormReaders.MaxRequestSize / 2) + 1024;
        RestException? refused = null;

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                async i =>
                    refused = await Assert.ThrowsAsync<RestException>(() =>
                        i.SendResponseAsync(InteractionCallback.Message(Upload(Half, Half)), cancellationToken: Ct)
                    ),
                cancellationToken: Ct
            );

        AssertTooLarge(refused!);
        Assert.Null(result.Callback);
        Assert.Null(result.Response);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("40005")]
    public async Task SendResponseAsync_OversizedFileWithInvalidContentAndAWrongToken_Returns413BeforeTheFormAndStateRefusals()
    {
        // The limit is read before the JSON (so before every 50035) and before the state (so before 10062), as on the message routes (UR-106).
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var created = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct);
        var properties = Upload(MessageFormReaders.MaxFileSize + 1);
        properties.Content = new string('x', 2001);

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendInteractionResponseAsync(
                created.InteractionId,
                "not-its-token",
                InteractionCallback.Message(properties),
                cancellationToken: Ct
            )
        );

        AssertTooLarge(exception);
    }

    [Fact]
    [Parity("harness:direct-http-transport")]
    [Parity("rule:rejected-callbacks")]
    [Parity("40005")]
    public async Task RespondInline_FileOverTheLimit_IsKeptAsARejectedCallbackWith413()
    {
        // The inline entry of an HTTP interaction uses the same reader: the refusal is kept with the status the route would have answered.
        var (discord, channel, alice) = Seed();
        await using var _ = discord;

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                i => i.SendResponseAsync(InteractionCallback.Message(Upload(MessageFormReaders.MaxFileSize + 1)), cancellationToken: Ct),
                new InteractionExecutionOptions { Transport = InteractionTransport.Http },
                Ct
            );

        var rejected = Assert.Single(result.RejectedCallbacks);
        Assert.Equal(
            (
                (InteractionCallbackType?)InteractionCallbackType.Message,
                HttpStatusCode.RequestEntityTooLarge,
                40005,
                InteractionCallbackEntry.Inline
            ),
            (rejected.Type, rejected.StatusCode, rejected.ErrorCode, rejected.Entry)
        );
        Assert.Null(result.Callback);
        Assert.Empty(discord.Recorded.Requests);
    }

    // ----- Token routes -----------------------------------------------------------------------------------------------------------

    [Fact]
    [Parity(ExecuteRoute)]
    public async Task SendFollowupMessageAsync_FileOfExactlyTheLimit_IsAccepted()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        var (_, interaction) = await RespondAsync(discord, alice, channel);

        var followup = await interaction.SendFollowupMessageAsync(Upload(MessageFormReaders.MaxFileSize), cancellationToken: Ct);

        Assert.Equal(MessageFormReaders.MaxFileSize, Assert.Single(followup.Attachments).Size);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("40005")]
    public async Task SendFollowupMessageAsync_FileOverTheLimit_Returns413AndCreatesNothing()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var (first, interaction) = await RespondAsync(discord, alice, channel);
        using var subscription = discord.State.SubscribeGateway();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            interaction.SendFollowupMessageAsync(Upload(MessageFormReaders.MaxFileSize + 1), cancellationToken: Ct)
        );

        AssertTooLarge(exception);
        var result = discord.Interactions.GetResult(first.InteractionId);
        Assert.Empty(result.Followups);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, result.Requests.ShouldHaveRequestedOnce(ExecuteRoute).StatusCode);
        Assert.Empty(Drain(subscription));
        Assert.Equal(["pong"], (await rest.GetMessagesAsync(channel).ToListAsync(Ct)).Select(m => m.Content));
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("40005")]
    public async Task SendInteractionFollowupMessageAsync_OversizedFileWithATokenNeverIssued_Returns413Before50027()
    {
        // The body is judged before the state resolves the token (UR-106 for the order).
        var (discord, _, _) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendInteractionFollowupMessageAsync(
                discord.ApplicationId,
                "no-such-token",
                Upload(MessageFormReaders.MaxFileSize + 1),
                cancellationToken: Ct
            )
        );

        AssertTooLarge(exception);
    }

    [Fact]
    [Parity(EditOriginalRoute)]
    [Parity("40005")]
    public async Task ModifyResponseAsync_FileOverTheLimit_Returns413AndKeepsTheResponse()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        var (first, interaction) = await RespondAsync(discord, alice, channel);

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            interaction.ModifyResponseAsync(
                m =>
                {
                    m.Content = "v2";
                    m.Attachments = [File(MessageFormReaders.MaxFileSize + 1)];
                },
                cancellationToken: Ct
            )
        );

        AssertTooLarge(exception);
        var response = discord.Interactions.GetResult(first.InteractionId).Response!;
        Assert.Equal("pong", response.Content);
        Assert.Empty(response.Attachments);
        Assert.Null(response.EditedAt);
    }

    [Fact]
    [Parity(EditMessageRoute)]
    [Parity("40005")]
    public async Task ModifyFollowupMessageAsync_FileOverTheLimit_Returns413AndKeepsTheFollowup()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        var (first, interaction) = await RespondAsync(discord, alice, channel);
        var followup = await interaction.SendFollowupMessageAsync("v1", cancellationToken: Ct);

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            interaction.ModifyFollowupMessageAsync(
                followup.Id,
                m =>
                {
                    m.Content = "v2";
                    m.Attachments = [File(MessageFormReaders.MaxFileSize + 1)];
                },
                cancellationToken: Ct
            )
        );

        AssertTooLarge(exception);
        Assert.Equal("v1", Assert.Single(discord.Interactions.GetResult(first.InteractionId).Followups).Content);
    }
}
