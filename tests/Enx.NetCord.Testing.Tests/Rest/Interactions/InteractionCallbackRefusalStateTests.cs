using System.Net;
using System.Text;
using Enx.NetCord.Testing.State;
using Microsoft.Extensions.Time.Testing;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Interactions;

/// <summary>
/// The refusals of an initial response kept with their interaction (M2-16, ADR 0007, amendment 07B, § 5): one entry per refused attempt,
/// written by whoever decided (a rule of the state, the structural validation, an interception), in order, never twice, with no change
/// published. These tests read the state's own list; <c>RejectedCallbacks</c>, its public copy (M2-17), is tested by
/// <c>Interactions/RejectedCallbacksTests</c>.
/// </summary>
public sealed class InteractionCallbackRefusalStateTests
{
    private const string CallbackRoute = "POST /interactions/{interaction_id}/{interaction_token}/callback";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (FakeDiscord Discord, FakeTimeProvider Clock, ulong Channel, ulong Alice) Seed()
    {
        var clock = new FakeTimeProvider(VirtualTimeProvider.DefaultNow);
        var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        return (discord, clock, general.Id, guild.Member("alice"));
    }

    private static IReadOnlyList<InteractionCallbackRefusalRecord> RefusedOf(FakeDiscord discord, ulong interactionId) =>
        discord.State.GetInteractionOutcome(interactionId)!.RefusedAttempts;

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("harness:direct-gateway-transport")]
    public async Task SendInteractionResponseAsync_RefusedByTheStructuralValidation_KeepsTheAttemptWithTheAnsweredStatusAndCode()
    {
        var (discord, clock, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                async i =>
                {
                    clock.Advance(TimeSpan.FromSeconds(1));
                    await Assert.ThrowsAsync<RestException>(() =>
                        rest.SendInteractionResponseAsync(
                            i.Id,
                            i.Token,
                            InteractionCallback.Message(new InteractionMessageProperties()),
                            cancellationToken: Ct
                        )
                    );
                },
                cancellationToken: Ct
            );

        var refused = Assert.Single(RefusedOf(discord, result.InteractionId));
        Assert.Equal((4, InteractionCallbackEntry.Rest, (InteractionCallbackRefusal?)null), (refused.Type, refused.Entry, refused.Reason));
        Assert.Equal((HttpStatusCode.BadRequest, 50006), (refused.Status, refused.Code));

        // The instant is the one read for the journal entry, on the fake's clock.
        Assert.Equal(TimeSpan.FromSeconds(1), refused.Elapsed);
        Assert.Single(discord.Recorded.Requests);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("harness:direct-gateway-transport")]
    public async Task SendInteractionResponseAsync_UnreadableType_KeepsTheAttemptWithoutAType()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                async i =>
                {
                    using var body = new StringContent("{not json", System.Text.Encoding.UTF8, "application/json");
                    await Assert.ThrowsAsync<RestException>(() =>
                        rest.SendRequestAsync(HttpMethod.Post, body, $"/interactions/{i.Id}/{i.Token}/callback", cancellationToken: Ct)
                    );
                },
                cancellationToken: Ct
            );

        var refused = Assert.Single(RefusedOf(discord, result.InteractionId));
        Assert.Null(refused.Type);
        Assert.Equal((HttpStatusCode.BadRequest, 50109), (refused.Status, refused.Code));
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("harness:direct-gateway-transport")]
    public async Task SendInteractionResponseAsync_MultipartRefusedByAMalformedNeighbourPart_KeepsTheTypeOfThePayload()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                async i =>
                {
                    // payload_json is readable; the second part has no header block, which the strict reader refuses (50109) and the lenient one skips.
                    const string multipart =
                        "--b\r\nContent-Disposition: form-data; name=\"payload_json\"\r\nContent-Type: application/json\r\n\r\n"
                        + "{\"type\":4,\"data\":{\"content\":\"hi\"}}\r\n--b\r\n\r\njunk\r\n--b--\r\n";
                    using var body = new ByteArrayContent(Encoding.UTF8.GetBytes(multipart));
                    body.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse("multipart/form-data; boundary=b");
                    var refused = await Assert.ThrowsAsync<RestException>(() =>
                        rest.SendRequestAsync(HttpMethod.Post, body, $"/interactions/{i.Id}/{i.Token}/callback", cancellationToken: Ct)
                    );
                    Assert.Equal(50109, refused.Error!.Code);
                },
                cancellationToken: Ct
            );

        var kept = Assert.Single(RefusedOf(discord, result.InteractionId));
        Assert.Equal((4, HttpStatusCode.BadRequest, 50109), (kept.Type, kept.Status, kept.Code));
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("harness:direct-gateway-transport")]
    public async Task SendInteractionResponseAsync_InterceptedWithAnError_KeepsTheAttemptOnceAndTheInterceptionIsSpent()
    {
        var (discord, clock, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        using var interception = discord.Rest.Intercept(CallbackRoute, RestEffect.Error(HttpStatusCode.Forbidden, 50001));

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                async i =>
                {
                    clock.Advance(TimeSpan.FromSeconds(2));
                    await Assert.ThrowsAsync<RestException>(() =>
                        rest.SendInteractionResponseAsync(i.Id, i.Token, InteractionCallback.Message("first"), cancellationToken: Ct)
                    );
                    await rest.SendInteractionResponseAsync(i.Id, i.Token, InteractionCallback.Message("second"), cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        var refused = Assert.Single(RefusedOf(discord, result.InteractionId));
        Assert.Equal(
            (4, (InteractionCallbackRefusal?)null, HttpStatusCode.Forbidden, 50001),
            (refused.Type, refused.Reason, refused.Status, refused.Code)
        );
        Assert.Equal(TimeSpan.FromSeconds(2), refused.Elapsed);
        Assert.Equal("second", result.Response!.Content);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("harness:direct-gateway-transport")]
    [Parity("http:429")]
    public async Task SendInteractionResponseAsync_InterceptedWithARateLimit_KeepsTheAttemptWithoutCode()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        using var interception = discord.Rest.Intercept(CallbackRoute, RestEffect.RateLimited(3));
        var once = new RestRequestProperties { RateLimitHandling = RestRateLimitHandling.NoRetry };

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                i =>
                    Assert.ThrowsAsync<RestRateLimitedException>(() =>
                        rest.SendInteractionResponseAsync(
                            i.Id,
                            i.Token,
                            InteractionCallback.DeferredMessage(),
                            properties: once,
                            cancellationToken: Ct
                        )
                    ),
                cancellationToken: Ct
            );

        var refused = Assert.Single(RefusedOf(discord, result.InteractionId));
        Assert.Equal((5, HttpStatusCode.TooManyRequests, 0), (refused.Type, refused.Status, refused.Code));
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("harness:direct-gateway-transport")]
    public async Task SendInteractionResponseAsync_AcceptedAttempt_KeepsNoRefusal()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("ok"), cancellationToken: Ct), cancellationToken: Ct);

        Assert.Empty(RefusedOf(discord, result.InteractionId));
        Assert.Equal("ok", result.Response!.Content);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("harness:direct-gateway-transport")]
    [Parity("40060")]
    public async Task SendInteractionResponseAsync_RefusedByARuleOfTheState_KeepsTheReasonAndTheComparedTimeOnce()
    {
        var (discord, clock, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                async i =>
                {
                    await rest.SendInteractionResponseAsync(i.Id, i.Token, InteractionCallback.Message("one"), cancellationToken: Ct);
                    clock.Advance(TimeSpan.FromSeconds(1));
                    await Assert.ThrowsAsync<RestException>(() =>
                        rest.SendInteractionResponseAsync(i.Id, i.Token, InteractionCallback.Message("two"), cancellationToken: Ct)
                    );
                },
                cancellationToken: Ct
            );

        // Written by the mutation, not again by the pipeline: the handler was called.
        var refused = Assert.Single(RefusedOf(discord, result.InteractionId));
        Assert.Equal(
            (4, InteractionCallbackEntry.Rest, (InteractionCallbackRefusal?)InteractionCallbackRefusal.AlreadyAcknowledged),
            (refused.Type, refused.Entry, refused.Reason)
        );
        Assert.Equal(TimeSpan.FromSeconds(1), refused.Elapsed);
        Assert.Equal(((HttpStatusCode)0, 0), (refused.Status, refused.Code));
        Assert.Single(result.RejectedCallbacks);
    }

    [Theory]
    [Parity(CallbackRoute)]
    [Parity("harness:direct-gateway-transport")]
    [Parity("rule:3s-deadline")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendInteractionResponseAsync_ExpiredOrForeignToken_KeepsTheReason(bool foreignToken)
    {
        var (discord, clock, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                async i =>
                {
                    if (!foreignToken)
                    {
                        clock.Advance(TimeSpan.FromSeconds(3));
                    }

                    await Assert.ThrowsAsync<RestException>(() =>
                        rest.SendInteractionResponseAsync(
                            i.Id,
                            foreignToken ? i.Token + "x" : i.Token,
                            InteractionCallback.Message("x"),
                            cancellationToken: Ct
                        )
                    );
                },
                cancellationToken: Ct
            );

        var refused = Assert.Single(RefusedOf(discord, result.InteractionId));
        Assert.Equal(foreignToken ? InteractionCallbackRefusal.UnknownInteraction : InteractionCallbackRefusal.Expired, refused.Reason);
        Assert.Equal(foreignToken ? TimeSpan.Zero : TimeSpan.FromSeconds(3), refused.Elapsed);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("harness:direct-gateway-transport")]
    public async Task SendInteractionResponseAsync_Refusals_AreKeptInTheOrderTheyHappened()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                async i =>
                {
                    // 1. Validation (before the state), 2. an interception (before the state), 3. the state (the interaction is acknowledged first).
                    await Assert.ThrowsAsync<RestException>(() =>
                        rest.SendInteractionResponseAsync(
                            i.Id,
                            i.Token,
                            InteractionCallback.Message(new InteractionMessageProperties()),
                            cancellationToken: Ct
                        )
                    );
                    using (discord.Rest.Intercept(CallbackRoute, RestEffect.Error(HttpStatusCode.BadGateway)))
                    {
                        await Assert.ThrowsAsync<RestException>(() =>
                            rest.SendInteractionResponseAsync(i.Id, i.Token, InteractionCallback.DeferredMessage(), cancellationToken: Ct)
                        );
                    }

                    await rest.SendInteractionResponseAsync(i.Id, i.Token, InteractionCallback.Message("ok"), cancellationToken: Ct);
                    await Assert.ThrowsAsync<RestException>(() =>
                        rest.SendInteractionResponseAsync(i.Id, i.Token, InteractionCallback.Message("again"), cancellationToken: Ct)
                    );
                },
                cancellationToken: Ct
            );

        var refused = RefusedOf(discord, result.InteractionId);
        Assert.Equal(new int?[] { 4, 5, 4 }, refused.Select(r => r.Type));
        Assert.Equal(
            new (HttpStatusCode, int, InteractionCallbackRefusal?)[]
            {
                (HttpStatusCode.BadRequest, 50006, null),
                (HttpStatusCode.BadGateway, 0, null),
                ((HttpStatusCode)0, 0, InteractionCallbackRefusal.AlreadyAcknowledged),
            },
            refused.Select(r => (r.Status, r.Code, r.Reason))
        );
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("harness:direct-gateway-transport")]
    public async Task SendInteractionResponseAsync_UnknownInteraction_KeepsNothingAndLeavesTheOthersAlone()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                async i =>
                {
                    // Refused by the state (10062) and by the validation (50006) for an interaction this fake never created.
                    await Assert.ThrowsAsync<RestException>(() =>
                        rest.SendInteractionResponseAsync(i.Id + 1000, "token", InteractionCallback.Message("x"), cancellationToken: Ct)
                    );
                    await Assert.ThrowsAsync<RestException>(() =>
                        rest.SendInteractionResponseAsync(
                            i.Id + 1000,
                            "token",
                            InteractionCallback.Message(new InteractionMessageProperties()),
                            cancellationToken: Ct
                        )
                    );
                },
                cancellationToken: Ct
            );

        Assert.Empty(RefusedOf(discord, result.InteractionId));
        Assert.Equal(2, discord.Recorded.Requests.Count);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("harness:direct-gateway-transport")]
    public async Task SendInteractionResponseAsync_RefusalsOfEitherSource_PublishNoChangeAndAreCountedOnceByTheCurrentResult()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                async i =>
                {
                    Drain(subscription);
                    await Assert.ThrowsAsync<RestException>(() =>
                        rest.SendInteractionResponseAsync(
                            i.Id,
                            i.Token,
                            InteractionCallback.Message(new InteractionMessageProperties()),
                            cancellationToken: Ct
                        )
                    );
                    await Assert.ThrowsAsync<RestException>(() =>
                        rest.SendInteractionResponseAsync(i.Id, i.Token + "x", InteractionCallback.Message("x"), cancellationToken: Ct)
                    );
                    Assert.Empty(Drain(subscription));
                },
                cancellationToken: Ct
            );

        // The state keeps both; the result, which copies the state's list, lists each attempt once.
        Assert.Equal(2, RefusedOf(discord, result.InteractionId).Count);
        Assert.Equal(2, result.RejectedCallbacks.Count);
    }
}
