using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Enx.NetCord.Testing.Rest;
using Enx.NetCord.Testing.State;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Rest;

public sealed class DiscordErrorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Json(DiscordError error) => Encoding.UTF8.GetString(error.ToJson());

    [Fact]
    [Parity("0")]
    public void ToJson_SimpleErrors_HaveMessageAndCodeAndNoErrorsProperty()
    {
        Assert.Equal("{\"message\":\"401: Unauthorized\",\"code\":0}", Json(DiscordError.Unauthorized()));
        Assert.Equal("{\"message\":\"404: Not Found\",\"code\":0}", Json(DiscordError.NotFound()));
        Assert.Equal("{\"message\":\"405: Method Not Allowed\",\"code\":0}", Json(DiscordError.MethodNotAllowed()));
        Assert.Equal("{\"message\":\"Unknown Channel\",\"code\":10003}", Json(DiscordError.UnknownChannel()));
        Assert.Equal("{\"message\":\"Unknown Message\",\"code\":10008}", Json(DiscordError.UnknownMessage()));
        Assert.Equal("{\"message\":\"Unknown User\",\"code\":10013}", Json(DiscordError.UnknownUser()));
        Assert.Equal("{\"message\":\"Unknown interaction\",\"code\":10062}", Json(DiscordError.UnknownInteraction()));
        Assert.Equal(
            "{\"message\":\"Interaction has already been acknowledged.\",\"code\":40060}",
            Json(DiscordError.InteractionAlreadyAcknowledged())
        );
        Assert.Equal("{\"message\":\"Invalid OAuth2 access token\",\"code\":50025}", Json(DiscordError.InvalidOAuth2AccessToken()));
        Assert.Equal("{\"message\":\"Missing Permissions\",\"code\":50013}", Json(DiscordError.MissingPermissions()));
        Assert.Equal("{\"message\":\"The request body contains invalid JSON.\",\"code\":50109}", Json(DiscordError.InvalidJson()));
    }

    [Fact]
    [Parity("50035")]
    public void ToJson_InvalidFormBody_BuildsObjectsPerPropertyOrIndexWithErrorsAtTheLeaves()
    {
        var errors = new FormErrors()
            .Add("content", "BASE_TYPE_MAX_LENGTH", "Must be 2000 or fewer in length.")
            .Add("embeds.0.title", "BASE_TYPE_REQUIRED", "This field is required")
            .Add("embeds.0.title", "BASE_TYPE_MAX_LENGTH", "Must be 256 or fewer in length.")
            .Add(string.Empty, "BASE_TYPE_REQUIRED", "Root problem");

        using var document = JsonDocument.Parse(DiscordError.InvalidFormBody(errors).ToJson());
        var root = document.RootElement;

        Assert.Equal(50035, root.GetProperty("code").GetInt32());
        Assert.Equal("Invalid Form Body", root.GetProperty("message").GetString());
        var tree = root.GetProperty("errors");
        Assert.Equal("BASE_TYPE_REQUIRED", tree.GetProperty("_errors")[0].GetProperty("code").GetString());
        var content = tree.GetProperty("content").GetProperty("_errors");
        Assert.Equal("BASE_TYPE_MAX_LENGTH", content[0].GetProperty("code").GetString());
        Assert.Equal("Must be 2000 or fewer in length.", content[0].GetProperty("message").GetString());
        var title = tree.GetProperty("embeds").GetProperty("0").GetProperty("title").GetProperty("_errors");
        Assert.Equal(2, title.GetArrayLength());
        Assert.False(tree.GetProperty("content").TryGetProperty("errors", out _));
    }

    [Fact]
    public void InvalidFormBody_WithoutDetails_IsRejected()
    {
        Assert.Throws<ArgumentException>(() => DiscordError.InvalidFormBody(new FormErrors()));
    }

    [Fact]
    public void FormErrors_EmptyCodeOrSegment_IsRejected()
    {
        Assert.Throws<ArgumentException>(() => new FormErrors().Add("a..b", "C", "m"));
        Assert.Throws<ArgumentException>(() => new FormErrors().Add("a", "", "m"));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, 0)]
    [InlineData(HttpStatusCode.Forbidden, 50013)]
    [InlineData(HttpStatusCode.NotFound, 0)]
    [InlineData(HttpStatusCode.NotFound, 10003)]
    [InlineData(HttpStatusCode.NotFound, 10004)]
    [InlineData(HttpStatusCode.Forbidden, 50001)]
    [InlineData(HttpStatusCode.NotFound, 10008)]
    [InlineData(HttpStatusCode.NotFound, 10013)]
    [InlineData(HttpStatusCode.Forbidden, 50025)]
    [InlineData(HttpStatusCode.Forbidden, 50003)]
    [InlineData(HttpStatusCode.Forbidden, 50005)]
    [InlineData(HttpStatusCode.BadRequest, 50006)]
    [InlineData(HttpStatusCode.BadRequest, 50024)]
    [InlineData(HttpStatusCode.BadRequest, 50034)]
    [InlineData(HttpStatusCode.BadRequest, 50008)]
    [InlineData(HttpStatusCode.BadRequest, 40033)]
    [InlineData(HttpStatusCode.BadRequest, 30003)]
    [InlineData(HttpStatusCode.BadRequest, 30033)]
    [InlineData(HttpStatusCode.BadRequest, 50083)]
    [InlineData(HttpStatusCode.Forbidden, 160005)]
    [InlineData(HttpStatusCode.BadRequest, 30005)]
    [InlineData(HttpStatusCode.BadRequest, 50021)]
    [InlineData(HttpStatusCode.Forbidden, 50021)]
    [InlineData(HttpStatusCode.BadRequest, 50080)]
    [InlineData(HttpStatusCode.BadRequest, 50081)]
    [InlineData(HttpStatusCode.Forbidden, 160014)]
    [InlineData(HttpStatusCode.NotFound, 10026)]
    [InlineData(HttpStatusCode.Forbidden, 40007)]
    [InlineData(HttpStatusCode.InternalServerError, 500000)]
    [InlineData(HttpStatusCode.InternalServerError, 0)]
    [InlineData(HttpStatusCode.BadGateway, 0)]
    [InlineData(HttpStatusCode.NotFound, 10062)]
    [InlineData(HttpStatusCode.BadRequest, 40060)]
    [InlineData(HttpStatusCode.NotFound, 10015)]
    [InlineData(HttpStatusCode.Unauthorized, 50027)]
    [InlineData(HttpStatusCode.BadRequest, 50109)]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, 40005)]
    [InlineData(HttpStatusCode.BadRequest, 40094)]
    [InlineData(HttpStatusCode.NotFound, 10009)]
    [InlineData(HttpStatusCode.BadRequest, 30060)]
    [InlineData(HttpStatusCode.NotFound, 10070)]
    [InlineData(HttpStatusCode.BadRequest, 30038)]
    [InlineData(HttpStatusCode.BadRequest, 180000)]
    [InlineData(HttpStatusCode.BadRequest, 200000)]
    [InlineData(HttpStatusCode.BadRequest, 200001)]
    [InlineData(HttpStatusCode.NotFound, 10067)]
    [InlineData(HttpStatusCode.BadRequest, 150006)]
    [InlineData(HttpStatusCode.BadRequest, 180002)]
    public void TryCreateSimple_CatalogPair_ReturnsMatchingError(HttpStatusCode status, int code)
    {
        Assert.True(DiscordError.TryCreateSimple(status, code, out var error));
        Assert.Equal(status, error.Status);
        Assert.Equal(code, error.Code);
    }

    // Names of simple factories that TryCreateSimple deliberately or knowingly does not rebuild. Keep empty unless justified.
    private static readonly HashSet<string> FactoriesAbsentFromTryCreateSimple =
    [
        // Permanent: a Discord 405 carries an `Allow` header (docs/technical/rest-pipeline.md, resolution table) that RestEffect.Error cannot
        // produce, so injecting it as a simple error would be unfaithful.
        nameof(DiscordError.MethodNotAllowed),
    ];

    // Simple (detail-free) factories: public static, parameterless, returning DiscordError, and not an Invalid Form Body (50035), which carries
    // field details. Excluding 50035 deliberately mirrors the refusal of RestEffect.Error (RestEffect.cs): such an error cannot be injected as a simple one.
    private static IEnumerable<MethodInfo> SimpleFactories() =>
        typeof(DiscordError)
            .GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(method => method.ReturnType == typeof(DiscordError) && method.GetParameters().Length == 0)
            .Where(method => ((DiscordError)method.Invoke(null, null)!).Code != 50035);

    [Fact]
    public void SimpleFactories_Discovery_FindsTheCatalog()
    {
        // Guards the reflection itself: a rename or a visibility change must not make the catalog guards vacuous.
        var names = SimpleFactories().Select(method => method.Name).ToArray();

        Assert.Contains(nameof(DiscordError.UnknownChannel), names);
        Assert.Contains(nameof(DiscordError.Unauthorized), names);
        Assert.DoesNotContain(nameof(DiscordError.CommandTooLarge), names);

        // Exact on purpose: a factory made internal (or a new one) changes the count and forces this number to be revisited.
        Assert.Equal(94, names.Length);
    }

    [Fact]
    [Parity("10014")]
    [Parity("30010")]
    public void ReactionErrors_Factories_ProduceTheCatalogStatusCodeAndMessage()
    {
        // UR-014: the 400 10014 of the reaction routes and 403 30010 are observed; the 404 of the emoji resources is not.
        AssertCatalogError(DiscordError.UnknownReactionEmoji(), HttpStatusCode.BadRequest, 10014, "Unknown Emoji");
        AssertCatalogError(DiscordError.UnknownEmoji(), HttpStatusCode.NotFound, 10014, "Unknown Emoji");
        AssertCatalogError(DiscordError.MaxReactionsReached(), HttpStatusCode.Forbidden, 30010, "Maximum number of reactions reached (20)");
        AssertCatalogError(
            DiscordError.FromStateFailure(new StateFailure(StateFailureKind.MaxReactions, 1)),
            HttpStatusCode.Forbidden,
            30010,
            "Maximum number of reactions reached (20)"
        );
    }

    [Fact]
    [Parity("160014")]
    public void FromStateFailure_CannotForwardUnreadableMessage_Maps160014WithTheDocumentedMessage()
    {
        var error = DiscordError.FromStateFailure(new StateFailure(StateFailureKind.CannotForwardUnreadableMessage, 1));

        // The code and message are documented; the 403 status is a hypothesis.
        AssertCatalogError(error, HttpStatusCode.Forbidden, 160014, "You cannot forward a message whose content you cannot read");
    }

    [Fact]
    [Parity("160002")]
    public void FromStateFailure_CannotReplyWithoutReadingHistory_Maps160002WithTheDocumentedMessage()
    {
        var error = DiscordError.FromStateFailure(new StateFailure(StateFailureKind.CannotReplyWithoutReadingHistory, 1));

        // The code and message are documented; the 403 status is a hypothesis.
        AssertCatalogError(error, HttpStatusCode.Forbidden, 160002, "Cannot reply without permission to read message history");
    }

    [Fact]
    [Parity("50173")]
    public void FromStateFailure_CannotSendVoiceMessages_Maps50173WithTheDocumentedMessage()
    {
        var error = DiscordError.FromStateFailure(new StateFailure(StateFailureKind.CannotSendVoiceMessages, 1));

        // The code and message are documented; that they answer this refusal, and the 403 status, are hypotheses.
        AssertCatalogError(error, HttpStatusCode.Forbidden, 50173, "You cannot send voice messages in this channel.");
    }

    [Fact]
    public void TryCreateSimple_EverySimpleFactory_RebuildsTheSameError()
    {
        var problems = new List<string>();
        foreach (var factory in SimpleFactories().Where(method => !FactoriesAbsentFromTryCreateSimple.Contains(method.Name)))
        {
            var expected = (DiscordError)factory.Invoke(null, null)!;
            if (!DiscordError.TryCreateSimple(expected.Status, expected.Code, out var actual))
            {
                problems.Add($"{factory.Name}: ({(int)expected.Status}, {expected.Code}) is not accepted by TryCreateSimple.");
            }
            else if (
                (actual.Status, actual.Code, actual.Message) != (expected.Status, expected.Code, expected.Message)
                || !actual.ToJson().AsSpan().SequenceEqual(expected.ToJson())
            )
            {
                problems.Add(
                    $"{factory.Name}: TryCreateSimple({(int)expected.Status}, {expected.Code}) rebuilds '{actual.Message}' ({Json(actual)}), expected '{expected.Message}' ({Json(expected)})."
                );
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void TryCreateSimple_ExceptionList_OnlyNamesFactoriesThatStillFail()
    {
        // A listed exception that now works (or no longer exists) must leave the list.
        var factories = SimpleFactories().ToDictionary(method => method.Name);
        foreach (var name in FactoriesAbsentFromTryCreateSimple)
        {
            Assert.True(
                factories.TryGetValue(name, out var factory),
                $"{name} is no longer a simple factory: remove it from the exception list."
            );
            var error = (DiscordError)factory.Invoke(null, null)!;
            Assert.False(
                DiscordError.TryCreateSimple(error.Status, error.Code, out _),
                $"{name} is now accepted by TryCreateSimple: remove it from the exception list."
            );
        }
    }

    [Fact]
    public void TryCreateSimple_EveryAcceptedPair_HasASimpleFactory()
    {
        // Discord error codes are below 100000, except 500000 (Failed to ban users); the scan covers both.
        var statuses = Enum.GetValues<HttpStatusCode>().Where(status => (int)status >= 400).Distinct().ToArray();
        var factoryPairs = SimpleFactories()
            .Select(method => (DiscordError)method.Invoke(null, null)!)
            .Select(error => (error.Status, error.Code))
            .ToHashSet();

        var deadPairs = new List<string>();
        foreach (var status in statuses)
        {
            foreach (var code in Enumerable.Range(0, 100_000).Append(500_000))
            {
                if (DiscordError.TryCreateSimple(status, code, out _) && !factoryPairs.Contains((status, code)))
                {
                    deadPairs.Add($"({(int)status}, {code})");
                }
            }
        }

        Assert.True(deadPairs.Count == 0, "TryCreateSimple accepts pairs no simple factory produces: " + string.Join(", ", deadPairs));
    }

    [Fact]
    [Parity("10015")]
    public void UnknownWebhook_Factory_ProducesTheCatalogStatusCodeAndMessage() =>
        AssertCatalogError(DiscordError.UnknownWebhook(), HttpStatusCode.NotFound, 10015, "Unknown Webhook");

    [Fact]
    [Parity("50027")]
    public void InvalidWebhookToken_Factory_ProducesTheCatalogStatusCodeAndMessage() =>
        AssertCatalogError(DiscordError.InvalidWebhookToken(), HttpStatusCode.Unauthorized, 50027, "Invalid Webhook Token");

    private static void AssertCatalogError(DiscordError error, HttpStatusCode status, int code, string message)
    {
        Assert.Equal((status, code, message), (error.Status, error.Code, error.Message));
        Assert.True(DiscordError.TryCreateSimple(status, code, out var simple));
        Assert.Equal((status, code, message), (simple.Status, simple.Code, simple.Message));
        using var json = JsonDocument.Parse(error.ToJson());
        Assert.Equal(code, json.RootElement.GetProperty("code").GetInt32());
        Assert.Equal(message, json.RootElement.GetProperty("message").GetString());
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, 0)]
    [InlineData(HttpStatusCode.BadRequest, 50035)]
    [InlineData(HttpStatusCode.TooManyRequests, 0)]
    [InlineData((HttpStatusCode)418, 0)]
    public void TryCreateSimple_UnknownPair_ReturnsFalse(HttpStatusCode status, int code)
    {
        Assert.False(DiscordError.TryCreateSimple(status, code, out _));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, 10004, "Unknown Guild")]
    [InlineData(HttpStatusCode.Forbidden, 50001, "Missing Access")]
    [Parity("10004")]
    [Parity("50001")]
    public void GuildAccessErrors_Factories_ProduceTheCatalogStatusCodeAndMessage(HttpStatusCode status, int code, string message)
    {
        var error = code == 10004 ? DiscordError.UnknownGuild() : DiscordError.MissingAccess();

        Assert.Equal((status, code, message), (error.Status, error.Code, error.Message));
        using var json = System.Text.Json.JsonDocument.Parse(error.ToJson());
        Assert.Equal(code, json.RootElement.GetProperty("code").GetInt32());
        Assert.Equal(message, json.RootElement.GetProperty("message").GetString());
    }

    [Theory]
    [InlineData((int)StateFailureKind.UnknownGuild, 10004)]
    [InlineData((int)StateFailureKind.MissingAccess, 50001)]
    [InlineData((int)StateFailureKind.UnknownChannel, 10003)]
    [InlineData((int)StateFailureKind.UnknownMessage, 10008)]
    [InlineData((int)StateFailureKind.UnknownUser, 10013)]
    public void FromStateFailure_KindWithACatalogError_MapsToIt(int kind, int code)
    {
        Assert.Equal(code, DiscordError.FromStateFailure(new StateFailure((StateFailureKind)kind, 1)).Code);
    }

    [Theory]
    [InlineData((int)StateFailureKind.InvalidChannelParent, "parent_id", "CHANNEL_PARENT_INVALID")]
    [InlineData((int)StateFailureKind.InvalidChannelName, "name", "BASE_TYPE_BAD_LENGTH")]
    [InlineData((int)StateFailureKind.ChannelParentNotCategory, "parent_id", "CHANNEL_PARENT_INVALID_TYPE")]
    [InlineData((int)StateFailureKind.ChannelCannotHaveParent, "parent_id", "CHANNEL_PARENT_INVALID_PARENT")] // Observed, UR-008.
    [InlineData((int)StateFailureKind.ChannelParentFull, "parent_id", "CHANNEL_PARENT_MAX_CHANNELS")]
    [InlineData((int)StateFailureKind.InvalidChannelTopic, "topic", "BASE_TYPE_MAX_LENGTH")]
    [InlineData((int)StateFailureKind.ChannelTopicNotAllowed, "topic", "CHANNEL_TOPIC_INVALID")]
    [InlineData((int)StateFailureKind.ChannelBitrateTooHigh, "bitrate", "NUMBER_TYPE_MAX")]
    [InlineData((int)StateFailureKind.InvalidChannelUserLimit, "user_limit", "NUMBER_TYPE_MAX")]
    public void FromStateFailure_ChannelFieldRefusal_MapsTo50035OnTheField(int kind, string field, string fieldCode)
    {
        var error = DiscordError.FromStateFailure(new StateFailure((StateFailureKind)kind, 1, 99));

        Assert.Equal((HttpStatusCode.BadRequest, 50035), (error.Status, error.Code));
        using var json = JsonDocument.Parse(error.ToJson());
        var first = json.RootElement.GetProperty("errors").GetProperty(field).GetProperty("_errors")[0];
        Assert.Equal(fieldCode, first.GetProperty("code").GetString());
    }

    [Theory]
    [Parity("50035")]
    [InlineData(new[] { 0, 5 }, "Value must be one of (0, 5).")]
    [InlineData(new[] { 0 }, "Value must be one of (0,).")]
    [InlineData(new[] { 2 }, "Value must be one of (2,).")]
    public void FromStateFailure_InvalidChannelType_IsBaseTypeChoicesWithTheListOfTheFailure(int[] choices, string message)
    {
        // UR-004 § 2 (observed 2026-12-03): BASE_TYPE_CHOICES in tuple form; CHANNEL_TYPE_INVALID is no longer in the catalog.
        var failure = new StateFailure(StateFailureKind.InvalidChannelType, 1, Choices: EquatableArray<int>.From(choices));

        var error = DiscordError.FromStateFailure(failure);

        Assert.Equal((HttpStatusCode.BadRequest, 50035), (error.Status, error.Code));
        using var json = JsonDocument.Parse(error.ToJson());
        var field = json.RootElement.GetProperty("errors").GetProperty("type").GetProperty("_errors").EnumerateArray().Single();
        Assert.Equal(("BASE_TYPE_CHOICES", message), (field.GetProperty("code").GetString(), field.GetProperty("message").GetString()));
    }

    [Fact]
    [Parity("50035")]
    [Parity("component:validation")]
    public void FromStateFailure_InvalidMessageComponents_CarriesTheRefusalOfTheTopLevel()
    {
        // M2-05D: the codes and messages are those of phase 1 (hypotheses, UR-098).
        var refusal = new ComponentsRefusal(6, 5, EquatableArray<int>.From([2]), IsV2: false);

        var error = DiscordError.FromStateFailure(new StateFailure(StateFailureKind.InvalidMessageComponents, 1, Components: refusal));

        Assert.Equal((HttpStatusCode.BadRequest, 50035), (error.Status, error.Code));
        using var json = JsonDocument.Parse(error.ToJson());
        var components = json.RootElement.GetProperty("errors").GetProperty("components");
        var count = components.GetProperty("_errors")[0];
        var type = components.GetProperty("2").GetProperty("type").GetProperty("_errors")[0];
        Assert.Equal(
            ("BASE_TYPE_MAX_LENGTH", "Must be 5 or fewer in length."),
            (count.GetProperty("code").GetString(), count.GetProperty("message").GetString())
        );
        Assert.Equal(
            ("UNION_TYPE_CHOICES", "Value of field \"type\" must be one of (1,)."),
            (type.GetProperty("code").GetString(), type.GetProperty("message").GetString())
        );
        Assert.Throws<InvalidOperationException>(() =>
            DiscordError.FromStateFailure(new StateFailure(StateFailureKind.InvalidMessageComponents, 1))
        );
    }

    [Fact]
    [Parity("50035")]
    public void FromStateFailure_ChannelTypeNotChangeable_IsChannelTypeChangeInvalidWithoutAFinalPeriod()
    {
        // UR-004, second run, 11.b (observed 2026-12-03, probe): 400 50035, type, CHANNEL_TYPE_CHANGE_INVALID.
        var error = DiscordError.FromStateFailure(new StateFailure(StateFailureKind.ChannelTypeNotChangeable, 1));

        Assert.Equal((HttpStatusCode.BadRequest, 50035), (error.Status, error.Code));
        using var json = JsonDocument.Parse(error.ToJson());
        var field = json.RootElement.GetProperty("errors").GetProperty("type").GetProperty("_errors").EnumerateArray().Single();
        Assert.Equal(
            ("CHANNEL_TYPE_CHANGE_INVALID", "This channel's type cannot be changed"),
            (field.GetProperty("code").GetString(), field.GetProperty("message").GetString())
        );
    }

    [Fact]
    [Parity("50035")]
    public void FromStateFailure_InvalidChannelName_HasTheTwoCodesOfAnEmptyName()
    {
        // UR-004 § 5 (observed 2026-12-03): BASE_TYPE_BAD_LENGTH then CHANNEL_NAME_INVALID.
        var error = DiscordError.FromStateFailure(new StateFailure(StateFailureKind.InvalidChannelName, 1));

        using var json = JsonDocument.Parse(error.ToJson());
        var codes = json
            .RootElement.GetProperty("errors")
            .GetProperty("name")
            .GetProperty("_errors")
            .EnumerateArray()
            .Select(entry => (entry.GetProperty("code").GetString(), entry.GetProperty("message").GetString()));
        Assert.Equal(
            [("BASE_TYPE_BAD_LENGTH", "Must be between 1 and 100 in length."), ("CHANNEL_NAME_INVALID", "Channel name cannot be \"\"")],
            codes
        );
    }

    [Theory]
    [InlineData((int)StateFailureKind.InvalidChannelParent, "Category does not exist")]
    [InlineData((int)StateFailureKind.ChannelParentNotCategory, "Not a category")]
    [InlineData((int)StateFailureKind.ChannelCannotHaveParent, "Categories cannot have subcategories")]
    [InlineData((int)StateFailureKind.ChannelParentFull, "Maximum number of channels in category reached (50)")]
    [InlineData((int)StateFailureKind.InvalidChannelUserLimit, "int value should be less than or equal to 99.")]
    [InlineData((int)StateFailureKind.InvalidChannelTopic, "Must be 99 or fewer in length.")]
    [InlineData((int)StateFailureKind.ChannelTopicNotAllowed, "Field contains at least one word that is not allowed.")]
    [InlineData((int)StateFailureKind.ChannelBitrateTooHigh, "int32 value should be less than or equal to 99.")]
    public void FromStateFailure_ChannelFieldRefusal_CarriesTheMessage(int kind, string message)
    {
        var error = DiscordError.FromStateFailure(new StateFailure((StateFailureKind)kind, 1, 99));

        using var json = JsonDocument.Parse(error.ToJson());
        var field = json.RootElement.GetProperty("errors").EnumerateObject().Single().Value.GetProperty("_errors")[0];
        Assert.Equal(message, field.GetProperty("message").GetString());
    }

    [Fact]
    [Parity("30052")]
    public void TryCreateSimple_30052_CarriesTheDocumentedMessage()
    {
        // No route produces it since UR-010 (a bitrate above the maximum is a 50035): a test can still inject it.
        Assert.True(DiscordError.TryCreateSimple(HttpStatusCode.BadRequest, 30052, out var error));

        Assert.Equal(
            (HttpStatusCode.BadRequest, 30052, "Bitrate is too high for channel of this type"),
            (error.Status, error.Code, error.Message)
        );
    }

    [Fact]
    [Parity("50007")]
    public void FromStateFailure_CannotMessageUser_Maps50007()
    {
        var error = DiscordError.FromStateFailure(new StateFailure(StateFailureKind.CannotMessageUser, 1));

        // 400 on the opening of a DM (observed, UR-003); 403 stays injectable for a message to a user who does not accept it.
        Assert.Equal((HttpStatusCode.BadRequest, 50007, "Cannot send messages to this user"), (error.Status, error.Code, error.Message));
        Assert.True(DiscordError.TryCreateSimple(HttpStatusCode.BadRequest, 50007, out var simple));
        Assert.Equal(HttpStatusCode.BadRequest, simple.Status);
        Assert.True(DiscordError.TryCreateSimple(HttpStatusCode.Forbidden, 50007, out var sending));
        Assert.Equal((HttpStatusCode.Forbidden, 50007), (sending.Status, sending.Code));
    }

    [Fact]
    [Parity("50033")]
    public void InvalidRecipients_IsInjectableWithTheObservedStatusAndMessage()
    {
        // Observed on POST /users/@me/channels (UR-003).
        Assert.Equal("{\"message\":\"Invalid Recipient(s)\",\"code\":50033}", Json(DiscordError.InvalidRecipients()));
        Assert.True(DiscordError.TryCreateSimple(HttpStatusCode.BadRequest, 50033, out var error));
        Assert.Equal((HttpStatusCode.BadRequest, 50033), (error.Status, error.Code));
    }

    [Fact]
    [Parity("50055")]
    public void FromStateFailure_CannotLeaveOwnedGuild_Maps50055()
    {
        var error = DiscordError.FromStateFailure(new StateFailure(StateFailureKind.CannotLeaveOwnedGuild, 1));

        Assert.Equal((HttpStatusCode.BadRequest, 50055, "Invalid Guild"), (error.Status, error.Code, error.Message));
        Assert.True(DiscordError.TryCreateSimple(HttpStatusCode.BadRequest, 50055, out var simple));
        Assert.Equal(50055, simple.Code);
    }

    [Fact]
    [Parity("50074")]
    public void FromStateFailure_ChannelRequiredForCommunity_Maps50074()
    {
        var error = DiscordError.FromStateFailure(new StateFailure(StateFailureKind.ChannelRequiredForCommunity, 1));

        Assert.Equal(
            (HttpStatusCode.BadRequest, 50074, "Cannot delete a channel required for Community guilds"),
            (error.Status, error.Code, error.Message)
        );
        Assert.True(DiscordError.TryCreateSimple(HttpStatusCode.BadRequest, 50074, out var simple));
        Assert.Equal(50074, simple.Code);
    }

    [Theory]
    [InlineData((int)StateFailureKind.MaxGroupDms)]
    [InlineData((int)StateFailureKind.NotChannelRecipient)]
    public void FromStateFailure_SeedOnlyPrivateChannelRefusals_HaveNoCatalogErrorYet(int kind)
    {
        // ADR 0014, § 2: unreachable by REST in v1, so no error code is invented for them.
        Assert.Throws<NotSupportedException>(() => DiscordError.FromStateFailure(new StateFailure((StateFailureKind)kind, 1)));
    }

    [Fact]
    public void FromStateFailure_SeedOnlyExpiredInvite_HasNoCatalogError()
    {
        // Amendment 04H of ADR 0004: no request sets the creation instant of an invite, so no error code is invented for it.
        Assert.Throws<NotSupportedException>(() =>
            DiscordError.FromStateFailure(new StateFailure(StateFailureKind.InviteAlreadyExpired, 1))
        );
    }

    [Fact]
    public void FromStateFailure_KindWithoutACatalogError_IsRejected()
    {
        Assert.Throws<NotSupportedException>(() =>
            DiscordError.FromStateFailure(new StateFailure(StateFailureKind.MemberAlreadyExists, 1))
        );
    }

    [Theory]
    [InlineData((int)StateFailureKind.UnknownMember, HttpStatusCode.NotFound, 10007, "Unknown Member")]
    [InlineData((int)StateFailureKind.UnknownRole, HttpStatusCode.NotFound, 10011, "Unknown Role")]
    [InlineData((int)StateFailureKind.InvalidRole, HttpStatusCode.BadRequest, 50028, "Invalid Role")]
    [InlineData((int)StateFailureKind.MissingPermissions, HttpStatusCode.Forbidden, 50013, "Missing Permissions")]
    [InlineData((int)StateFailureKind.RolePositionForbidden, HttpStatusCode.BadRequest, 50013, "Missing Permissions")]
    [Parity("10007")]
    [Parity("10011")]
    [Parity("50028")]
    [Parity("50013")]
    public void FromStateFailure_MemberAndRoleRefusals_MapToTheirCatalogError(int kind, HttpStatusCode status, int code, string message)
    {
        var error = DiscordError.FromStateFailure(new StateFailure((StateFailureKind)kind, 1));

        Assert.Equal((status, code, message), (error.Status, error.Code, error.Message));
        Assert.True(DiscordError.TryCreateSimple(status, code, out var simple));
        Assert.Equal(code, simple.Code);
    }

    [Theory]
    [InlineData((int)StateFailureKind.UnknownBan, HttpStatusCode.NotFound, 10026, "Unknown Ban")]
    [InlineData((int)StateFailureKind.UserBanned, HttpStatusCode.Forbidden, 40007, "The user is banned from this guild")]
    [InlineData((int)StateFailureKind.BanFailed, HttpStatusCode.InternalServerError, 500000, "Failed to ban users")]
    [Parity("10026")]
    [Parity("40007")]
    [Parity("500000")]
    public void FromStateFailure_BanRefusals_MapToTheirCatalogError(int kind, HttpStatusCode status, int code, string message)
    {
        var error = DiscordError.FromStateFailure(new StateFailure((StateFailureKind)kind, 1));

        Assert.Equal((status, code, message), (error.Status, error.Code, error.Message));
        Assert.True(DiscordError.TryCreateSimple(status, code, out var simple));
        Assert.Equal(code, simple.Code);
    }

    [Fact]
    [Parity("10006")]
    public void FromStateFailure_UnknownInvite_MapsTo10006()
    {
        var error = DiscordError.FromStateFailure(new StateFailure(StateFailureKind.UnknownInvite, 0));

        Assert.Equal((HttpStatusCode.NotFound, 10006, "Unknown Invite"), (error.Status, error.Code, error.Message));
        Assert.True(DiscordError.TryCreateSimple(HttpStatusCode.NotFound, 10006, out var simple));
        Assert.Equal(10006, simple.Code);
    }

    [Fact]
    [Parity("50035")]
    public void FromStateFailure_InvalidMemberTimeout_Maps50035OnCommunicationDisabledUntil()
    {
        var error = DiscordError.FromStateFailure(new StateFailure(StateFailureKind.InvalidMemberTimeout, 1));

        Assert.Equal((HttpStatusCode.BadRequest, 50035), (error.Status, error.Code));
        using var json = JsonDocument.Parse(error.ToJson());
        Assert.Equal(
            "INVALID_COMMUNICATION_DISABLED_TIMESTAMP",
            json.RootElement.GetProperty("errors")
                .GetProperty("communication_disabled_until")
                .GetProperty("_errors")[0]
                .GetProperty("code")
                .GetString()
        );
    }

    [Fact]
    [Parity("50035")]
    public void FromStateFailure_AnnouncementChannelRequiresNews_ListsTheOtherChannelTypesBetweenBraces()
    {
        var error = DiscordError.FromStateFailure(new StateFailure(StateFailureKind.AnnouncementChannelRequiresNews, 1));

        Assert.Equal((HttpStatusCode.BadRequest, 50035), (error.Status, error.Code));
        using var json = JsonDocument.Parse(error.ToJson());
        var field = json.RootElement.GetProperty("errors").GetProperty("type").GetProperty("_errors")[0];
        Assert.Equal(
            ("BASE_TYPE_CHOICES", "Value must be one of {0, 2, 4, 6, 13, 14, 15, 16, 21}."),
            (field.GetProperty("code").GetString(), field.GetProperty("message").GetString())
        );
    }

    [Fact]
    [Parity("40032")]
    public void FromStateFailure_UserNotConnectedToVoice_MapsTo40032()
    {
        var error = DiscordError.FromStateFailure(new StateFailure(StateFailureKind.UserNotConnectedToVoice, 1));

        Assert.Equal(
            (HttpStatusCode.BadRequest, 40032, "Target user is not connected to voice."),
            (error.Status, error.Code, error.Message)
        );
        Assert.True(DiscordError.TryCreateSimple(HttpStatusCode.BadRequest, 40032, out var simple));
        Assert.Equal(40032, simple.Code);
    }

    [Fact]
    [Parity("10008")]
    [Parity("http:404")]
    public async Task GetMessage_HandlerReturnsUnknownMessage_NetCordSees404With10008()
    {
        using var harness = new RestTestHarness();
        using var client = harness.CreateClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => client.GetMessageAsync(1, 2, cancellationToken: Ct));

        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
        Assert.Equal(10008, exception.Error!.Code);
        Assert.Equal("Unknown Message", exception.Error.Message);
    }

    [Fact]
    [Parity("50013")]
    [Parity("http:403")]
    public async Task ModifyChannel_HandlerReturnsMissingPermissions_NetCordSees403With50013()
    {
        using var harness = new RestTestHarness();
        using var client = harness.CreateClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            client.SendRequestAsync(
                HttpMethod.Patch,
                new StringContent("{}", Encoding.UTF8, "application/json"),
                $"/channels/{1UL}",
                cancellationToken: Ct
            )
        );

        Assert.Equal(HttpStatusCode.Forbidden, exception.StatusCode);
        Assert.Equal(50013, exception.Error!.Code);
    }

    [Fact]
    [Parity("50035")]
    [Parity("http:400")]
    public async Task SendMessage_ValidatorReportsAMissingField_NetCordSees400With50035AndTheErrorTree()
    {
        using var harness = new RestTestHarness();
        using var client = harness.CreateClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            client.SendRequestAsync(
                HttpMethod.Post,
                new StringContent("{}", Encoding.UTF8, "application/json"),
                $"/channels/{1UL}/messages",
                cancellationToken: Ct
            )
        );

        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Equal(50035, exception.Error!.Code);
        Assert.Equal("Invalid Form Body", exception.Error.Message);
        var group = Assert.IsType<RestErrorGroup>(exception.Error.Error);
        var content = Assert.IsType<RestErrorDetailGroup>(group.Errors["content"]);
        var detail = Assert.Single(content.Errors);
        Assert.Equal("BASE_TYPE_REQUIRED", detail.Code);
        Assert.Equal("This field is required", detail.Message);
    }

    [Fact]
    [Parity("50109")]
    [Parity("http:400")]
    public async Task SendMessage_MalformedJson_ReturnsInvalidJson50109()
    {
        using var harness = new RestTestHarness();
        using var client = harness.CreateClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            client.SendRequestAsync(
                HttpMethod.Post,
                new StringContent("{\"content\":", Encoding.UTF8, "application/json"),
                $"/channels/{1UL}/messages",
                cancellationToken: Ct
            )
        );

        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Equal(50109, exception.Error!.Code);
        Assert.Equal("The request body contains invalid JSON.", exception.Error.Message);
    }

    [Fact]
    public async Task SendMessage_ValidJson_ReachesTheHandlerWithTheValidatedPayloadAndTheBodyBytes()
    {
        using var harness = new RestTestHarness();
        using var client = harness.CreateClient();

        await using var stream = await client.SendRequestAsync(
            HttpMethod.Post,
            new StringContent("{\"content\":\"hi\"}", Encoding.UTF8, "application/json"),
            $"/channels/{1UL}/messages",
            cancellationToken: Ct
        );

        var attempt = Assert.Single(harness.Journal.Attempts);
        Assert.True(attempt.RequestBodyRead);
        Assert.Equal("{\"content\":\"hi\"}", Encoding.UTF8.GetString(attempt.RequestBody!));
        Assert.Equal("application/json", attempt.RequestContentType);
    }
}
