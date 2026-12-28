using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Interactions;

/// <summary>
/// The message components of the specification that NetCord does not have (PAR-INT-03): collapsible (24), overflow menu (25) and menu action item
/// (26), on the token-scoped routes, which read components with the same reader as the channel routes. Discord takes them where the specification
/// puts them; the fake, which does not model them, refuses them everywhere as a type out of its place, <c>50035</c> <c>UNION_TYPE_CHOICES</c>,
/// naming the types it does take there (hypothesis: UR-098). NetCord cannot write them: the requests are written by hand and sent by its
/// <c>RestClient</c>. The color picker (28) of a modal is in <see cref="ModalComponentTypesTests"/>.
/// </summary>
public sealed class ComponentsUnknownToNetCordTests
{
    private const string CallbackRoute = "POST /interactions/{interaction_id}/{interaction_token}/callback";
    private const string ExecuteRoute = "POST /webhooks/{webhook_id}/{webhook_token}";
    private const string EditOriginalRoute = "PATCH /webhooks/{webhook_id}/{webhook_token}/messages/@original";

    // Each one is valid for the specification and components/reference.mdx: only its type is refused.
    private const string Collapsible =
        """{"type":24,"id":7,"items":[{"label":"Fixes","expanded":true,"components":[{"type":10,"content":"- a bug"}]}]}""";

    private const string MenuActionItem = """{"type":26,"custom_id":"kick","label":"Kick","style":1}""";
    private const string OverflowMenu = """{"type":25,"groups":[{"label":"More","components":[""" + MenuActionItem + "]}]}";
    private const string Button = """{"type":2,"style":1,"custom_id":"mute","label":"Mute"}""";
    private const string InContainer = """{"type":17,"components":[""";
    private const string AsAccessory = """{"type":9,"components":[{"type":10,"content":"x"}],"accessory":""";
    private const string AsSectionText = """{"type":9,"components":[""";
    private const string SectionEnd = """],"accessory":""" + Button + "}";
    private const string AfterAButton = """{"type":1,"components":[""" + Button + ",";

    private const string V2Types = "(1, 9, 10, 12, 13, 14, 17)";
    private const string ContainerTypes = "(1, 9, 10, 12, 13, 14)";
    private const string AccessoryTypes = "(2, 11)";
    private const string RowTypes = "(2, 3, 5, 6, 7, 8)";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void AssertRefused(RestException exception, string path, string types)
    {
        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Equal(50035, exception.Error!.Code);
        var error = Assert.Single(FieldErrors(exception, path.Split('.')));
        Assert.Equal("UNION_TYPE_CHOICES", error.Code);
        Assert.Equal($"Value of field \"type\" must be one of {types}.", error.Message);
    }

    private static async Task<RestException> SendFailingAsync(RestClient rest, HttpMethod method, string route, string json)
    {
        using var body = new StringContent(json, Encoding.UTF8, "application/json");
        return await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(method, body, FormattableStringFactory.Create(route), cancellationToken: Ct)
        );
    }

    // Runs a slash command answered with a message, and gives its result and the token of its routes.
    private static async Task<(InteractionResult Result, string Token)> RespondAsync(
        FakeDiscord discord,
        InteractionMessageProperties message
    )
    {
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var token = string.Empty;
        var result = await discord
            .Interactions.SlashCommand("panel", guild.Member("alice"), general.Id)
            .ExecuteAsync(
                i =>
                {
                    token = i.Token;
                    return i.SendResponseAsync(InteractionCallback.Message(message), cancellationToken: Ct);
                },
                cancellationToken: Ct
            );
        return (result, token);
    }

    /// <summary>The reason these components are out of scope: when NetCord gets one, this fails and the component is to be modeled.</summary>
    [Theory]
    [InlineData(24)]
    [InlineData(25)]
    [InlineData(26)]
    [InlineData(28)]
    public void ComponentType_OfNetCord_DoesNotHaveTheComponent(int type) => Assert.False(Enum.IsDefined((ComponentType)type));

    [Theory]
    [Parity(CallbackRoute)]
    [Parity("callback:4")]
    [Parity("component:validation")]
    [Parity("component:9")]
    [Parity("component:17")]
    [Parity("component:24")]
    [Parity("component:25")]
    [Parity("component:26")]
    [Parity("50035")]
    [InlineData(Collapsible, "0.type", V2Types)]
    [InlineData(OverflowMenu, "0.type", V2Types)]
    [InlineData(MenuActionItem, "0.type", V2Types)]
    [InlineData(InContainer + Collapsible + "]}", "0.components.0.type", ContainerTypes)]
    [InlineData(InContainer + OverflowMenu + "]}", "0.components.0.type", ContainerTypes)]
    [InlineData(InContainer + MenuActionItem + "]}", "0.components.0.type", ContainerTypes)]
    [InlineData(AsAccessory + Collapsible + "}", "0.accessory.type", AccessoryTypes)]
    [InlineData(AsAccessory + OverflowMenu + "}", "0.accessory.type", AccessoryTypes)]
    [InlineData(AsAccessory + MenuActionItem + "}", "0.accessory.type", AccessoryTypes)]
    [InlineData(AsSectionText + Collapsible + SectionEnd, "0.components.0.type", "(10,)")]
    [InlineData(AsSectionText + OverflowMenu + SectionEnd, "0.components.0.type", "(10,)")]
    [InlineData(AsSectionText + MenuActionItem + SectionEnd, "0.components.0.type", "(10,)")]
    [InlineData(AfterAButton + Collapsible + "]}", "0.components.1.type", RowTypes)]
    [InlineData(AfterAButton + OverflowMenu + "]}", "0.components.1.type", RowTypes)]
    [InlineData(AfterAButton + MenuActionItem + "]}", "0.components.1.type", RowTypes)]
    public async Task SendRequest_ComponentsV2ResponseWithAComponentNetCordDoesNotHave_Is50035AtItsTypeAndNoMessageIsCreated(
        string component,
        string path,
        string types
    )
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();
        RestException? refused = null;

        var result = await discord
            .Interactions.SlashCommand("panel", guild.Member("alice"), general.Id)
            .ExecuteAsync(
                async i =>
                    refused = await SendFailingAsync(
                        rest,
                        HttpMethod.Post,
                        $"/interactions/{i.Id}/{i.Token}/callback",
                        """{"type":4,"data":{"flags":32768,"components":[""" + component + "]}}"
                    ),
                cancellationToken: Ct
            );

        AssertRefused(refused!, "data.components." + path, types);
        Assert.Null(result.Callback);
        Assert.Null(result.Response);
        Assert.Single(result.RejectedCallbacks);
        Assert.Empty(await rest.GetMessagesAsync(general.Id).ToListAsync(Ct));
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("component:validation")]
    [Parity("component:24")]
    [Parity("component:25")]
    [Parity("50035")]
    public async Task SendRequest_FollowupWithoutTheV2FlagWithACollapsibleOrAnOverflowMenu_Is50035AtItsType()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var (first, token) = await RespondAsync(discord, new InteractionMessageProperties { Content = "pong" });
        var route = $"/webhooks/{discord.ApplicationId}/{token}";

        var collapsible = await SendFailingAsync(rest, HttpMethod.Post, route, """{"content":"x","components":[""" + Collapsible + "]}");
        var overflow = await SendFailingAsync(
            rest,
            HttpMethod.Post,
            route,
            """{"content":"x","components":[""" + AfterAButton + OverflowMenu + "]}]}"
        );

        AssertRefused(collapsible, "components.0.type", "(1,)");
        AssertRefused(overflow, "components.0.components.1.type", RowTypes);
        Assert.Empty(discord.Interactions.GetResult(first.InteractionId).Followups);
    }

    [Fact]
    [Parity(EditOriginalRoute)]
    [Parity("component:validation")]
    [Parity("component:24")]
    [Parity("component:25")]
    [Parity("50035")]
    public async Task SendRequest_PatchWithoutFlagsOfAComponentsV2Response_Is50035AtTheTypeAndTheMessageIsUnchanged()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var (first, token) = await RespondAsync(
            discord,
            new InteractionMessageProperties { Flags = MessageFlags.IsComponentsV2, Components = [new TextDisplayProperties("title")] }
        );
        var route = $"/webhooks/{discord.ApplicationId}/{token}/messages/@original";

        // The state judges the top level (the stored flag decides its list), phase 1 what is nested: the same error either way.
        var top = await SendFailingAsync(rest, HttpMethod.Patch, route, """{"components":[""" + Collapsible + "]}");
        var nested = await SendFailingAsync(rest, HttpMethod.Patch, route, """{"components":[""" + AsAccessory + OverflowMenu + "}]}");

        AssertRefused(top, "components.0.type", V2Types);
        AssertRefused(nested, "components.0.accessory.type", AccessoryTypes);
        var response = discord.Interactions.GetResult(first.InteractionId).Response!;
        Assert.Equal("title", Assert.IsType<TextDisplay>(Assert.Single(response.Components)).Content);
        Assert.Null(response.EditedAt);
    }
}
