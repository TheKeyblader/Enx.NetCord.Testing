using System.Text;
using System.Text.Json;
using Enx.NetCord.Testing.Rest;
using Enx.NetCord.Testing.Rest.Routes.Interactions;
using Enx.NetCord.Testing.State;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// The state mutation of the initial response and its shared reader (ADR 0007, § 3 and 5), tested directly, below the REST callback route
/// (see <c>InteractionCallbackRouteTests</c>) and the inline entry that both reach them.
/// </summary>
public sealed class InteractionCallbackStateTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(FakeDiscord Discord, InteractionSnapshot Interaction)> CreateInteractionAsync()
    {
        var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var result = await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct);
        return (discord, discord.State.FindInteraction(result.InteractionId)!);
    }

    private static InteractionCallbackInput Read(string json, ulong interactionId, string? token)
    {
        Assert.True(
            InteractionCallbackValidators.TryRead(
                new RestRequestBody(Encoding.UTF8.GetBytes(json), "application/json"),
                interactionId,
                token,
                InteractionCallbackEntry.Rest,
                out var input,
                out var error
            ),
            error?.Message
        );
        return input;
    }

    private static DiscordError Refused(string json)
    {
        Assert.False(
            InteractionCallbackValidators.TryRead(
                new RestRequestBody(Encoding.UTF8.GetBytes(json), "application/json"),
                1,
                "t",
                InteractionCallbackEntry.Rest,
                out _,
                out var error
            )
        );
        return error;
    }

    [Fact]
    [Parity("rule:single-ack")]
    [Parity("40060")]
    public async Task RespondToInteraction_SecondResponse_IsRefusedAsAlreadyAcknowledged()
    {
        var (discord, interaction) = await CreateInteractionAsync();
        await using var _ = discord;

        var first = discord.State.RespondToInteraction(Read("""{"type":4,"data":{"content":"one"}}""", interaction.Id, interaction.Token));
        var second = discord.State.RespondToInteraction(Read("""{"type":4,"data":{"content":"two"}}""", interaction.Id, interaction.Token));

        Assert.Null(first.Refusal);
        Assert.Equal(InteractionCallbackRefusal.AlreadyAcknowledged, second.Refusal);
        Assert.Equal((System.Net.HttpStatusCode.BadRequest, 40060), InteractionCallbackRefusals.StatusOf(second.Refusal!.Value));
        var outcome = discord.State.GetInteractionOutcome(interaction.Id)!;
        Assert.Equal("one", outcome.Response!.Content);
        var refusal = Assert.Single(outcome.RefusedAttempts);
        Assert.Equal((4, InteractionCallbackEntry.Rest), (refusal.Type, refusal.Entry));
        Assert.Equal(InteractionCallbackRefusal.AlreadyAcknowledged, refusal.Reason);
    }

    [Fact]
    [Parity("10062")]
    public async Task RespondToInteraction_UnknownInteractionOrForeignToken_IsRefusedAsUnknownInteraction()
    {
        var (discord, interaction) = await CreateInteractionAsync();
        await using var _ = discord;

        var unknown = discord.State.RespondToInteraction(
            Read("""{"type":4,"data":{"content":"x"}}""", interaction.Id + 1, interaction.Token)
        );
        var foreign = discord.State.RespondToInteraction(Read("""{"type":4,"data":{"content":"x"}}""", interaction.Id, "not-the-token"));

        Assert.Equal(InteractionCallbackRefusal.UnknownInteraction, unknown.Refusal);
        Assert.Null(unknown.Interaction);
        Assert.Equal(InteractionCallbackRefusal.UnknownInteraction, foreign.Refusal);
        Assert.Equal((System.Net.HttpStatusCode.NotFound, 10062), InteractionCallbackRefusals.StatusOf(foreign.Refusal!.Value));
        Assert.Null(discord.State.GetInteractionOutcome(interaction.Id)!.Callback);
    }

    [Fact]
    [Parity("callback:12")]
    public async Task RespondToInteraction_LaunchActivity_HasADeterministicActivityInstance()
    {
        var (discord, interaction) = await CreateInteractionAsync();
        await using var _ = discord;

        var outcome = discord.State.RespondToInteraction(Read("""{"type":12}""", interaction.Id, interaction.Token));

        Assert.Equal(FakeDiscordState.ActivityInstanceIdOf(interaction.Id), outcome.ActivityInstanceId);
        Assert.Null(outcome.ResponseMessageId);
    }

    [Theory]
    [Parity("rule:modal-origin")]
    [Parity("rule:callback-type")]
    [InlineData(1, new[] { 1 })]
    [InlineData(2, new[] { 4, 5, 9, 12 })]
    [InlineData(3, new[] { 4, 5, 6, 7, 9, 12 })]
    [InlineData(4, new[] { 8 })]
    [InlineData(5, new[] { 4, 5, 6, 7, 12 })]
    public void AllowedCallbackTypes_ByInteractionType_FollowTheDocumentedMatrix(int interactionType, int[] expected) =>
        Assert.Equal(expected, FakeDiscordState.AllowedCallbackTypes(interactionType).AsEnumerable());

    [Fact]
    [Parity("callback:8")]
    public void TryRead_AutocompleteChoices_ReadsUpTo25Choices()
    {
        var input = Read(
            """{"type":8,"data":{"choices":[{"name":"One","value":"1"},{"name":"Two","value":2,"name_localizations":{"fr":"Deux"}}]}}""",
            1,
            "t"
        );

        var choices = input.Choices!.Value;
        Assert.Equal(2, choices.Length);
        Assert.Equal(("One", JsonValueKind.String), (choices[0].Name, choices[0].Value.ValueKind));
        Assert.Equal("Deux", choices[1].NameLocalizations!["fr"]);
    }

    [Fact]
    [Parity("callback:8")]
    [Parity("50035")]
    public void TryRead_MoreThan25Choices_IsRefusedWith50035()
    {
        var choices = string.Join(",", Enumerable.Range(0, 26).Select(i => $$"""{"name":"c{{i}}","value":"{{i}}"}"""));

        var error = Refused("""{"type":8,"data":{"choices":[CHOICES]}}""".Replace("CHOICES", choices, StringComparison.Ordinal));

        Assert.Equal(50035, error.Code);
    }

    [Theory]
    [Parity("50035")]
    [InlineData("""{"data":{}}""")]
    [InlineData("""{"type":3}""")]
    [InlineData("""{"type":"x"}""")]
    [InlineData("""{"type":9,"data":{"custom_id":"","title":"t","components":[{}]}}""")]
    [InlineData("""{"type":9,"data":{"custom_id":"m","title":"t","components":[]}}""")]
    [InlineData("""{"type":9}""")]
    [InlineData(
        """{"type":9,"data":{"custom_id":"m","title":"t","components":[{"type":18,"label":"l","component":{"type":28,"custom_id":"c"}}]}}"""
    )]
    [InlineData("""{"type":4,"data":"text"}""")]
    public void TryRead_MalformedResponse_IsRefusedWith50035(string json) => Assert.Equal(50035, Refused(json).Code);

    [Fact]
    [Parity("50109")]
    public void TryRead_InvalidJson_IsRefusedWith50109() => Assert.Equal(50109, Refused("{").Code);

    [Fact]
    public async Task RespondToInteraction_DeferredMessage_IgnoresItsContent()
    {
        var (discord, interaction) = await CreateInteractionAsync();
        await using var _ = discord;

        var outcome = discord.State.RespondToInteraction(
            Read("""{"type":5,"data":{"content":"ignored","flags":4}}""", interaction.Id, interaction.Token)
        );

        Assert.Equal(string.Empty, outcome.Message!.Content);
        Assert.Equal(128, outcome.Message.Flags);
        Assert.True(outcome.Callback!.IsDeferred);
        Assert.Equal((int)InteractionCallbackType.DeferredMessage, outcome.Callback.Type);
    }
}
