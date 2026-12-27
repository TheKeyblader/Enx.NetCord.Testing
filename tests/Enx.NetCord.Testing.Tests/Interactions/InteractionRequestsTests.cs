using System.Globalization;
using System.Net;
using System.Text;
using Enx.NetCord.Testing.State;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// <see cref="InteractionResult.Requests"/> and the wake-up of <see cref="FakeDiscordInteractions.WaitForAsync"/> by the REST journal (M2-03B;
/// ADR 0007, § 4, amendments 07B and 07C; ADR 0012, "Identité"): the attempts of the callback and token routes are attached to their interaction,
/// refusals included, and listed as the very records of <see cref="DiscordRecording.Requests"/>.
/// </summary>
public sealed class InteractionRequestsTests
{
    private const string CallbackTemplate = "/interactions/{interaction_id}/{interaction_token}/callback";
    private const string ExecuteTemplate = "/webhooks/{webhook_id}/{webhook_token}";
    private const string OriginalTemplate = "/webhooks/{webhook_id}/{webhook_token}/messages/@original";

    // A guard for the waits only: they complete as soon as the attempt is recorded, never on a timer.
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(5);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (FakeDiscord Discord, SeededTextChannel Channel, ulong Alice) Seed(FakeDiscordOptions? options = null)
    {
        var discord = FakeDiscord.Create(options);
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        return (discord, general, alice);
    }

    // Runs a slash command whose handler sends the callback (or nothing), and keeps the NetCord interaction for the token routes.
    private static async Task<(InteractionResult Result, Interaction Interaction)> ExecuteAsync(
        FakeDiscord discord,
        ulong user,
        ulong channel,
        InteractionCallbackProperties? callback,
        InteractionTransport transport = InteractionTransport.Gateway
    )
    {
        Interaction kept = null!;
        var result = await discord
            .Interactions.SlashCommand("ping", user, channel)
            .ExecuteAsync(
                i =>
                {
                    kept = i;
                    return callback is null ? Task.CompletedTask : i.SendResponseAsync(callback, cancellationToken: Ct);
                },
                new InteractionExecutionOptions { Transport = transport },
                Ct
            );
        return (result, kept);
    }

    private static (string? Method, string? Template, HttpStatusCode? Status) Shape(RecordedRestRequest request) =>
        (request.Method, request.RouteTemplate, request.StatusCode);

    [Fact]
    [Parity("harness:interaction-result")]
    public async Task Requests_CallbackFollowupAndEdit_ListsThemInOrderAsTheInstancesOfTheJournal()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        var (first, interaction) = await ExecuteAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));
        await interaction.SendFollowupMessageAsync("more", cancellationToken: Ct);
        await interaction.ModifyResponseAsync(m => m.Content = "edited", cancellationToken: Ct);

        var result = discord.Interactions.GetResult(first.InteractionId);

        Assert.Equal(
            [
                ("POST", CallbackTemplate, HttpStatusCode.NoContent),
                ("POST", ExecuteTemplate, HttpStatusCode.OK),
                ("PATCH", OriginalTemplate, HttpStatusCode.OK),
            ],
            result.Requests.Select(Shape)
        );
        Assert.All(result.Requests, request => Assert.Contains(discord.Recorded.Requests, recorded => ReferenceEquals(recorded, request)));

        // The token stays masked in the record, as in the whole journal.
        Assert.DoesNotContain(interaction.Token, result.Requests[1].Path, StringComparison.Ordinal);
        Assert.DoesNotContain(interaction.Token, result.Requests[1].RouteParameters["webhook_token"], StringComparison.Ordinal);
        Assert.DoesNotContain(interaction.Token, result.Requests[0].RouteParameters["interaction_token"], StringComparison.Ordinal);

        // A snapshot never changes: the one taken by ExecuteAsync holds the callback alone.
        Assert.Same(result.Requests[0], Assert.Single(first.Requests));
    }

    [Fact]
    [Parity("harness:interaction-result")]
    [Parity("rule:rejected-callbacks")]
    public async Task Requests_RefusedAttempts_AreListedWithTheirErrors()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var (silent, interaction) = await ExecuteAsync(discord, alice, channel.Id, callback: null);

        // Before the callback: 10015; a body the validation refuses: 50035 (kept by the pipeline); a wrong token: 10062 (kept by the state).
        await Assert.ThrowsAsync<RestException>(() => interaction.SendFollowupMessageAsync("too early", cancellationToken: Ct));
        using (
            var body = new StringContent(
                """{"type":4,"data":{"content":"hi","allowed_mentions":{"parse":["roles"],"roles":["ROLE"]}}}""".Replace(
                    "ROLE",
                    channel.Id.ToString(CultureInfo.InvariantCulture),
                    StringComparison.Ordinal
                ),
                Encoding.UTF8,
                "application/json"
            )
        )
        {
            await Assert.ThrowsAsync<RestException>(async () =>
            {
                await using var stream = await rest.SendRequestAsync(
                    HttpMethod.Post,
                    body,
                    $"/interactions/{interaction.Id}/{interaction.Token}/callback",
                    cancellationToken: Ct
                );
            });
        }

        await Assert.ThrowsAsync<RestException>(() =>
            rest.SendInteractionResponseAsync(interaction.Id, "wrong-token", InteractionCallback.Message("no"), cancellationToken: Ct)
        );
        await interaction.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
        await Assert.ThrowsAsync<RestException>(() =>
            interaction.SendResponseAsync(InteractionCallback.Message("again"), cancellationToken: Ct)
        );

        var result = discord.Interactions.GetResult(silent.InteractionId);

        Assert.Equal(
            [
                ("POST", ExecuteTemplate, HttpStatusCode.NotFound),
                ("POST", CallbackTemplate, HttpStatusCode.BadRequest),
                ("POST", CallbackTemplate, HttpStatusCode.NotFound),
                ("POST", CallbackTemplate, HttpStatusCode.NoContent),
                ("POST", CallbackTemplate, HttpStatusCode.BadRequest),
            ],
            result.Requests.Select(Shape)
        );
        Assert.Equal(
            [10015, 50035, 10062, 40060],
            result
                .Requests.Where(r => r.StatusCode != HttpStatusCode.NoContent)
                .Select(r => r.ResponseBody!.Value.GetProperty("code").GetInt32())
        );

        // Every refused callback of the journal is a refusal kept by the state, and the other way round.
        Assert.Equal([50035, 10062, 40060], result.RejectedCallbacks.Select(refusal => refusal.ErrorCode));
    }

    [Fact]
    [Parity("harness:interaction-result")]
    [Parity("rule:token-15min")]
    public async Task Requests_FollowupWithAnExpiredToken_IsStillAttached()
    {
        var clock = new FakeTimeProvider(VirtualTimeProvider.DefaultNow);
        var (discord, channel, alice) = Seed(new FakeDiscordOptions { TimeProvider = clock });
        await using var _ = discord;
        var (first, interaction) = await ExecuteAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));

        clock.Advance(TimeSpan.FromMinutes(15));
        await Assert.ThrowsAsync<RestException>(() => interaction.SendFollowupMessageAsync("too late", cancellationToken: Ct));

        var late = discord.Interactions.GetResult(first.InteractionId).Requests[^1];
        Assert.Equal(("POST", ExecuteTemplate, HttpStatusCode.Unauthorized), Shape(late));
        Assert.Equal(50027, late.ResponseBody!.Value.GetProperty("code").GetInt32());
    }

    [Fact]
    [Parity("harness:interaction-result")]
    public async Task Requests_OtherInteractionsAndChannelRoutes_AreNotListed()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var (first, one) = await ExecuteAsync(discord, alice, channel.Id, InteractionCallback.Message("one"));
        var (second, two) = await ExecuteAsync(discord, alice, channel.Id, InteractionCallback.Message("two"));
        await two.SendFollowupMessageAsync("two more", cancellationToken: Ct);

        // A channel route on the interaction's own message, a token never issued, and a token sent with another webhook ID: none is attached.
        await rest.ModifyMessageAsync(channel.Id, first.Response!.Id, m => m.Content = "edited", cancellationToken: Ct);
        await Assert.ThrowsAsync<RestException>(() =>
            rest.SendInteractionFollowupMessageAsync(discord.ApplicationId, "no-such-token", "hi", cancellationToken: Ct)
        );
        await Assert.ThrowsAsync<RestException>(() =>
            rest.SendInteractionFollowupMessageAsync(discord.ApplicationId + 1, one.Token, "hi", cancellationToken: Ct)
        );

        var firstRequests = discord.Interactions.GetResult(first.InteractionId).Requests;
        var secondRequests = discord.Interactions.GetResult(second.InteractionId).Requests;

        Assert.Equal(("POST", CallbackTemplate, HttpStatusCode.NoContent), Shape(Assert.Single(firstRequests)));
        Assert.Equal([CallbackTemplate, ExecuteTemplate], secondRequests.Select(request => request.RouteTemplate));
        Assert.Equal(
            [first.InteractionId.ToString(CultureInfo.InvariantCulture)],
            firstRequests.Select(request => request.RouteParameters["interaction_id"])
        );
        // Two callbacks, one followup, then the three attempts attached to nothing.
        Assert.Equal(6, discord.Recorded.Requests.Count);
    }

    [Fact]
    [Parity("harness:interaction-result")]
    [Parity("harness:direct-http-transport")]
    public async Task Requests_InlineResponseOfAnHttpInteraction_IsNotARestRequest()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        var (first, interaction) = await ExecuteAsync(
            discord,
            alice,
            channel.Id,
            InteractionCallback.Message("pong"),
            InteractionTransport.Http
        );

        Assert.Equal(InteractionCallbackEntry.Inline, first.Callback!.Entry);
        Assert.Empty(first.Requests);

        await interaction.SendFollowupMessageAsync("more", cancellationToken: Ct);
        Assert.Equal(ExecuteTemplate, Assert.Single(discord.Interactions.GetResult(first.InteractionId).Requests).RouteTemplate);
    }

    [Fact]
    [Parity("harness:interaction-result")]
    public async Task WaitForAsync_RefusedFollowupBeforeTheCallback_IsWokenByTheJournalAlone()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        var (silent, interaction) = await ExecuteAsync(discord, alice, channel.Id, callback: null);

        var waiting = discord.Interactions.WaitForAsync(silent.InteractionId, r => r.Requests.Count == 1, Ct);
        Assert.False(waiting.IsCompleted);

        // 10015: the state records nothing and raises no signal; only the journal entry attached to the interaction wakes the wait.
        await Assert.ThrowsAsync<RestException>(() => interaction.SendFollowupMessageAsync("too early", cancellationToken: Ct));

        var result = await waiting.WaitAsync(Guard, Ct);
        Assert.Equal(("POST", ExecuteTemplate, HttpStatusCode.NotFound), Shape(Assert.Single(result.Requests)));
        Assert.Null(result.Callback);
        Assert.Empty(result.RejectedCallbacks);
    }

    [Fact]
    [Parity("harness:interaction-result")]
    public async Task WaitForAsync_ResponseReadThroughItsToken_IsWokenByTheJournal()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        var (first, interaction) = await ExecuteAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));

        var waiting = discord.Interactions.WaitForAsync(first.InteractionId, r => r.Requests.Any(request => request.Method == "GET"), Ct);
        Assert.False(waiting.IsCompleted);

        // A read changes nothing in the state: the journal is the only source of this wake-up.
        await interaction.GetResponseAsync(cancellationToken: Ct);

        Assert.Equal(("GET", OriginalTemplate, HttpStatusCode.OK), Shape((await waiting.WaitAsync(Guard, Ct)).Requests[^1]));
    }

    [Fact]
    [Parity("harness:interaction-result")]
    public async Task WaitForAsync_FakeDisposedWhileWaitingForARequest_FailsWithObjectDisposedException()
    {
        var (discord, channel, alice) = Seed();
        var (silent, _) = await ExecuteAsync(discord, alice, channel.Id, callback: null);
        var waiting = discord.Interactions.WaitForAsync(silent.InteractionId, r => r.Requests.Count > 0, Ct);
        Assert.False(waiting.IsCompleted);

        // The journal's signal is never completed by the disposal: the fake's disposal token abandons the wait.
        await discord.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => waiting.WaitAsync(Guard, Ct));
    }
}
