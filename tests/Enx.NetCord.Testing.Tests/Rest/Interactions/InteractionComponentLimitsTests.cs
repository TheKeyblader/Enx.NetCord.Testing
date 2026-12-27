using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Interactions;

/// <summary>
/// The limits of M2-06B (channel types of a channel select, default options of a string select, the 4000 characters of the text displays of a
/// Components V2 message) on the token-scoped routes that share the reader of the channel routes: callback 4, 7, the followups and <c>@original</c>.
/// The same refusals at the same paths, under <c>data</c> for a callback.
/// </summary>
public sealed class InteractionComponentLimitsTests
{
    private const string CallbackRoute = "POST /interactions/{interaction_id}/{interaction_token}/callback";
    private const string ExecuteRoute = "POST /webhooks/{webhook_id}/{webhook_token}";
    private const string EditOriginalRoute = "PATCH /webhooks/{webhook_id}/{webhook_token}/messages/@original";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    private static string Text(int length) => $$"""{"type":10,"content":"{{new string('a', length)}}"}""";

    private static void AssertRefused(RestException exception, string code, params string[] path)
    {
        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Equal(50035, exception.Error!.Code);
        Assert.Equal(code, Assert.Single(FieldErrors(exception, path)).Code);
    }

    private static (FakeDiscord Discord, ulong Channel, ulong Alice) Seed()
    {
        var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        return (discord, general.Id, guild.Member("alice"));
    }

    private static async Task<RestException> FailingAsync(RestClient rest, HttpMethod method, string route, string json)
    {
        using var body = Json(json);
        return await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(method, body, FormattableStringFactory.Create(route), cancellationToken: Ct)
        );
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:4")]
    [Parity("component:8")]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendResponseAsync_ChannelMenuWithAnUnknownChannelType_Is50035UnderDataAndTheInteractionStaysAnswerable()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        RestException? refused = null;

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                async i =>
                {
                    refused = await FailingAsync(
                        rest,
                        HttpMethod.Post,
                        $"/interactions/{i.Id}/{i.Token}/callback",
                        """{"type":4,"data":{"content":"x","components":[{"type":1,"components":[{"type":8,"custom_id":"c","channel_types":[0,99]}]}]}}"""
                    );
                    await i.SendResponseAsync(
                        InteractionCallback.Message(
                            new InteractionMessageProperties
                            {
                                Content = "ok",
                                Components = [new ChannelMenuProperties("c") { ChannelTypes = [ChannelType.TextGuildChannel] }],
                            }
                        ),
                        cancellationToken: Ct
                    );
                },
                cancellationToken: Ct
            );

        AssertRefused(refused!, "ENUM_TYPE_COERCE", "data", "components", "0", "components", "0", "channel_types", "1");
        Assert.Equal("ok", result.Response!.Content);
        Assert.Equal([ChannelType.TextGuildChannel], Assert.IsType<ChannelMenu>(Assert.Single(result.Response.Components)).ChannelTypes);
        Assert.Single(result.RejectedCallbacks);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:4")]
    [Parity("component:3")]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendResponseAsync_StringMenuWithTwoDefaultOptionsAndNoMaxValues_Is50035UnderData()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        RestException? refused = null;

        await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                async i =>
                {
                    refused = await Assert.ThrowsAsync<RestException>(() =>
                        i.SendResponseAsync(
                            InteractionCallback.Message(
                                new InteractionMessageProperties
                                {
                                    Content = "x",
                                    Components =
                                    [
                                        new StringMenuProperties(
                                            "menu",
                                            [new("A", "a") { Default = true }, new("B", "b") { Default = true }]
                                        ),
                                    ],
                                }
                            ),
                            cancellationToken: Ct
                        )
                    );
                    await i.SendResponseAsync(InteractionCallback.Message("ok"), cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        AssertRefused(refused!, "SELECT_COMPONENT_DEFAULT_VALUES_OUT_OF_RANGE", "data", "components", "0", "components", "0", "options");
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:4")]
    [Parity("component:10")]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendResponseAsync_ComponentsV2TextTotalingMoreThan4000Characters_Is50035UnderDataAndTheTotalOf4000IsAccepted()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        RestException? refused = null;

        var result = await discord
            .Interactions.SlashCommand("panel", alice, channel)
            .ExecuteAsync(
                async i =>
                {
                    refused = await Assert.ThrowsAsync<RestException>(() =>
                        i.SendResponseAsync(
                            InteractionCallback.Message(
                                new InteractionMessageProperties
                                {
                                    Flags = MessageFlags.IsComponentsV2,
                                    Components =
                                    [
                                        new TextDisplayProperties(new string('a', 2000)),
                                        new TextDisplayProperties(new string('b', 2001)),
                                    ],
                                }
                            ),
                            cancellationToken: Ct
                        )
                    );
                    await i.SendResponseAsync(
                        InteractionCallback.Message(
                            new InteractionMessageProperties
                            {
                                Flags = MessageFlags.IsComponentsV2,
                                Components =
                                [
                                    new TextDisplayProperties(new string('a', 2000)),
                                    new TextDisplayProperties(new string('b', 2000)),
                                ],
                            }
                        ),
                        cancellationToken: Ct
                    );
                },
                cancellationToken: Ct
            );

        AssertRefused(refused!, "BASE_TYPE_MAX_LENGTH", "data", "components");
        Assert.Equal(2, result.Response!.Components.Count);
        Assert.Single(result.RejectedCallbacks);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("component:10")]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendFollowupMessageAsync_ComponentsV2TextTotalingMoreThan4000Characters_Is50035AndNothingIsCreated()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        Interaction kept = null!;
        var first = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                i =>
                {
                    kept = i;
                    return i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            kept.SendFollowupMessageAsync(
                new InteractionMessageProperties
                {
                    Flags = MessageFlags.IsComponentsV2,
                    Components = [new TextDisplayProperties(new string('a', 4000)), new TextDisplayProperties("b")],
                },
                cancellationToken: Ct
            )
        );

        AssertRefused(exception, "BASE_TYPE_MAX_LENGTH", "components");
        Assert.Empty(discord.Interactions.GetResult(first.InteractionId).Followups);
    }

    [Fact]
    [Parity(EditOriginalRoute)]
    [Parity("component:10")]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendRequest_PatchOriginalWithoutFlagsOfAV2Message_JudgesTheTextTotalWithTheStoredFlag()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        Interaction kept = null!;
        var first = await discord
            .Interactions.SlashCommand("panel", alice, channel)
            .ExecuteAsync(
                i =>
                {
                    kept = i;
                    return i.SendResponseAsync(
                        InteractionCallback.Message(
                            new InteractionMessageProperties
                            {
                                Flags = MessageFlags.IsComponentsV2,
                                Components = [new TextDisplayProperties("first")],
                            }
                        ),
                        cancellationToken: Ct
                    );
                },
                cancellationToken: Ct
            );
        var original = $"/webhooks/{discord.ApplicationId}/{kept.Token}/messages/@original";

        var refused = await FailingAsync(rest, HttpMethod.Patch, original, $$"""{"components":[{{Text(2500)}},{{Text(2500)}}]}""");

        AssertRefused(refused, "BASE_TYPE_MAX_LENGTH", "components");
        var response = discord.Interactions.GetResult(first.InteractionId).Response!;
        Assert.Equal("first", Assert.IsType<TextDisplay>(Assert.Single(response.Components)).Content);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:7")]
    [Parity("component:10")]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendResponseAsync_UpdateMessageOfAV2MessageWithTooMuchText_Is50035UnderDataAndTheMessageIsUnchanged()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var panel = await rest.SendMessageAsync(
            channel,
            new MessageProperties
            {
                Flags = MessageFlags.IsComponentsV2,
                Components =
                [
                    new TextDisplayProperties("panel"),
                    new ActionRowProperties([new ButtonProperties("confirm", "Confirm", ButtonStyle.Success)]),
                ],
            },
            cancellationToken: Ct
        );
        RestException? refused = null;

        var result = await discord
            .Interactions.Button("confirm", alice, panel.Id)
            .ExecuteAsync(
                async i =>
                {
                    refused = await FailingAsync(
                        rest,
                        HttpMethod.Post,
                        $"/interactions/{i.Id}/{i.Token}/callback",
                        $$$"""{"type":7,"data":{"components":[{{{Text(3000)}}},{{{Text(1001)}}}]}}"""
                    );
                    await i.SendResponseAsync(InteractionCallback.DeferredModifyMessage, cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        AssertRefused(refused!, "BASE_TYPE_MAX_LENGTH", "data", "components");
        Assert.Single(result.RejectedCallbacks);
        var read = await rest.GetMessageAsync(channel, panel.Id, cancellationToken: Ct);
        Assert.Equal(2, read.Components.Count);
        Assert.Null(read.EditedAt);
    }
}
