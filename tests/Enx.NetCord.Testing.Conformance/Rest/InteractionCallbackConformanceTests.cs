using Enx.NetCord.Testing.Conformance.Contract;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Rest;

/// <summary>
/// <c>POST /interactions/{interaction_id}/{interaction_token}/callback</c> driven through the real NetCord <see cref="RestClient"/> by the
/// <c>Gateway</c> transport of an interaction (the response leaves as a REST call), with every request and response checked against the
/// OpenAPI contract. The scenarios live next to the REST ones: the implementer of the route has no permission on a
/// <c>Conformance/Interactions</c> folder (to move there when the owners decide).
/// </summary>
[Trait("Category", "Conformance")]
public sealed class InteractionCallbackConformanceTests
{
    private const string CallbackRoute = "POST /interactions/{interaction_id}/{interaction_token}/callback";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity(CallbackRoute)]
    public async Task SendResponseAsync_MessageCallback_ReturnsNoContentAndConformsToTheContract()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");

        var result = await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(
                async i => Assert.Null(await i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct)),
                cancellationToken: Ct
            );

        Assert.Equal("pong", result.Response!.Content);
        ContractAssert.Conforms(discord, CallbackRoute);
    }

    [Fact]
    [Parity(CallbackRoute)]
    public async Task SendResponseAsync_MessageCallbackWithResponse_ConformsToInteractionCallbackResponse()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        InteractionCallbackResponse? received = null;

        await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(
                async i =>
                    received = await i.SendResponseAsync(InteractionCallback.Message("pong"), withResponse: true, cancellationToken: Ct),
                cancellationToken: Ct
            );

        Assert.Equal("pong", received!.Resource!.Message!.Content);
        ContractAssert.Conforms(discord, CallbackRoute);
    }

    // M2-05: a component interaction answered with UPDATE_MESSAGE (7) and with_response; resource.message carries the stored components,
    // normalized as Discord answers them (ids, min_values/max_values of a select menu), checked in strict mode against the spec.
    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:7")]
    public async Task SendResponseAsync_UpdateMessageFromAButtonWithResponse_ConformsWithItsComponents()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var shown = await discord
            .Interactions.SlashCommand("panel", alice, general.Id)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.Message(
                            new InteractionMessageProperties
                            {
                                Content = "Panel",
                                Components =
                                [
                                    new ActionRowProperties([new ButtonProperties("confirm", "Confirm", ButtonStyle.Success)]),
                                    new StringMenuProperties("color", [new("Red", "red"), new("Blue", "blue")]),
                                ],
                            }
                        ),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );
        InteractionCallbackResponse? received = null;

        await discord
            .Interactions.Button("confirm", alice, shown.Response!.Id)
            .ExecuteAsync(
                async i =>
                    received = await i.SendResponseAsync(
                        InteractionCallback.ModifyMessage(m => m.Content = "Confirmed"),
                        withResponse: true,
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );

        Assert.Equal("Confirmed", received!.Resource!.Message!.Content);
        Assert.Equal(2, received.Resource.Message.Components.Count);
        ContractAssert.Conforms(discord, CallbackRoute);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("40060")]
    public async Task SendResponseAsync_SecondResponse_Returns40060WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");

        await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(InteractionCallback.Message("first"), cancellationToken: Ct);
                    var second = await Assert.ThrowsAsync<RestException>(() =>
                        i.SendResponseAsync(InteractionCallback.Message("second"), cancellationToken: Ct)
                    );
                    Assert.Equal(40060, second.Error!.Code);
                },
                cancellationToken: Ct
            );

        ContractAssert.Conforms(discord, CallbackRoute);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("10062")]
    public async Task SendInteractionResponseAsync_UnknownInteraction_Returns10062WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendInteractionResponseAsync(424242, "no-such-token", InteractionCallback.Message("hi"), cancellationToken: Ct)
        );

        Assert.Equal(10062, exception.Error!.Code);
        ContractAssert.Conforms(discord, CallbackRoute);
    }
}
