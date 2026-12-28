using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Rest;
using NetCord.Rest;
using Xunit;
using Xunit.Sdk;

namespace Enx.NetCord.Testing.Conformance.Contract;

/// <summary>
/// Collection that runs after every other one (see <see cref="ExceptionsLastCollectionOrderer"/>), so the usage of the exceptions
/// has been recorded by all the scenarios before it judges them.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ContractExceptionsCollection
{
    /// <summary>The collection name.</summary>
    public const string Name = "Contract exceptions (after all scenarios)";
}

/// <summary>Guards the list of justified exceptions to the strict contract: sound entries, and no dead exception.</summary>
[Collection(ContractExceptionsCollection.Name)]
[Trait("Category", "Conformance")]
public sealed class ContractExceptionsTests
{
    private const string GetMe = "GET /users/{user_id}";
    private const string MessageTemplate = "/channels/{channel_id}/messages/{message_id}";
    private const string GetMessage = "GET " + MessageTemplate;
    private const string ChannelTemplate = "/channels/{channel_id}";
    private const string GetChannel = "GET " + ChannelTemplate;

    [Fact]
    public void Collection_DisplayName_IsTheOneTheOrdererPutsLast()
    {
        var audit = TestContext.Current.TestCase!.TestCollection;
        var other = new NamedCollection("another collection", audit.TestAssembly);

        var ordered = new ExceptionsLastCollectionOrderer().OrderTestCollections<ITestCollection>([audit, other]);
        var reversed = new ExceptionsLastCollectionOrderer().OrderTestCollections<ITestCollection>([other, audit]);

        Assert.Equal(ContractExceptionsCollection.Name, audit.TestCollectionDisplayName);
        Assert.Equal(
            [other.TestCollectionDisplayName, audit.TestCollectionDisplayName],
            ordered.Select(static c => c.TestCollectionDisplayName)
        );
        Assert.Equal(
            [other.TestCollectionDisplayName, audit.TestCollectionDisplayName],
            reversed.Select(static c => c.TestCollectionDisplayName)
        );
    }

    [Fact]
    public void Default_Exceptions_AreSoundAgainstThePinnedSpec()
    {
        var problems = ContractExceptions.Audit(ContractExceptions.Default, OpenApiContract.Current);

        Assert.True(problems.Count == 0, "Fix or remove: " + string.Join("; ", problems));
    }

    [Fact]
    public void Default_Exceptions_AreAllExercisedByAScenario()
    {
        // Judged only when a validated success response of the operation contained a value (object, number or string) evaluated
        // against the schema. A filtered `dotnet test` that never reaches that pair judges nothing, but one that reaches it
        // without playing the scenario that needs the exception fails here although the exception is alive.
        var dead = OpenApiContract.Current.FindDeadExceptions(ContractExceptions.Default);

        Assert.True(
            dead.Count == 0,
            "The fake no longer sends these properties or values; remove the exceptions: "
                + string.Join(", ", dead.Select(static e => e.Label))
                + ". If this run is filtered, run the whole conformance project first: the scenario that needs them may not have run."
        );
    }

    [Fact]
    public async Task Default_ForwardException_AcceptsTheForwardTypeOfARealResponseAndNoOtherValue()
    {
        var forward = await ReadMessageAsync(forward: true);
        var strict = OpenApiContract.Create([]);
        var excepted = OpenApiContract.Create(ContractExceptions.Default);
        var other = JsonNode.Parse(forward.ResponseBody!.Value.GetRawText())!;
        other["message_reference"]!["type"] = 2;

        var refused = strict.Validate(forward);
        var accepted = excepted.Validate(forward);
        var unknown = excepted.Validate(Attempt(other.ToJsonString(), template: MessageTemplate));

        Assert.Contains("$.message_reference.type: matches none of the oneOf branches", Assert.Single(refused), StringComparison.Ordinal);
        Assert.Empty(accepted);
        Assert.Contains("$.message_reference.type: matches none of the oneOf branches", Assert.Single(unknown), StringComparison.Ordinal);
    }

    [Fact]
    public async Task FindDeadExceptions_EnumValueNoResponseNeeded_IsReported()
    {
        var exception = RegisteredValue("MessageReferenceType", 1, GetMessage);
        var contract = OpenApiContract.Create([exception]);

        Assert.Empty(contract.Validate(await ReadMessageAsync(forward: false))); // a reply: the enumeration is evaluated with 0

        Assert.Equal([exception], contract.FindDeadExceptions([exception]));
    }

    [Fact]
    public async Task FindDeadExceptions_EnumValueThatWasAccepted_IsNotReported()
    {
        var exception = RegisteredValue("MessageReferenceType", 1, GetMessage);
        var contract = OpenApiContract.Create([exception]);

        Assert.Empty(contract.Validate(await ReadMessageAsync(forward: false)));
        Assert.Empty(contract.Validate(await ReadMessageAsync(forward: true)));

        Assert.Empty(contract.FindDeadExceptions([exception]));
        Assert.Equal([exception], contract.UsedExceptions);
    }

    [Fact]
    public async Task FindDeadExceptions_EnumValueOfAnotherOperation_IsNotJudged()
    {
        var exception = RegisteredValue("MessageReferenceType", 1, "POST /channels/{channel_id}/messages");
        var contract = OpenApiContract.Create([exception]);

        Assert.Empty(contract.Validate(await ReadMessageAsync(forward: false)));

        Assert.Empty(contract.FindDeadExceptions([exception]));
    }

    [Fact]
    public void FindDeadExceptions_EnumerationNotEvaluatedInTheResponse_IsNotJudged()
    {
        var exception = RegisteredValue("MessageReferenceType", 1, GetMe);
        var contract = OpenApiContract.Create([exception]);

        Assert.Empty(contract.Validate(Attempt(UserJson)));

        Assert.Empty(contract.FindDeadExceptions([exception]));
    }

    [Fact]
    public void Audit_SoundEnumValueException_HasNoProblem()
    {
        Assert.Empty(
            ContractExceptions.Audit(
                [RegisteredValue("MessageReferenceType", 1, GetMessage), RegisteredValue("MessageReferenceType", 7, GetMessage)],
                OpenApiContract.Current
            )
        );
    }

    [Theory]
    [InlineData("MessageReferenceType", 0, "the spec now declares this value")]
    [InlineData("UserResponse", 1, "is not an enumeration")]
    [InlineData("NoSuchSchema", 1, "the spec has no schema")]
    [InlineData(" ", 1, "schema and property are required")]
    public void Audit_EnumValueExceptionTheSpecDoesNotJustify_IsReported(string schema, long value, string expected)
    {
        var problems = ContractExceptions.Audit([RegisteredValue(schema, value, GetMessage)], OpenApiContract.Current);

        Assert.Contains(expected, Assert.Single(problems), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(" ", "developers/resources/message.mdx:348", GetMessage, "M1-T-06", "justification is required")]
    [InlineData("Forgotten.", "developers/resources/message.mdx", GetMessage, "M1-T-06", "discord-api-docs file and line")]
    [InlineData("Forgotten.", "developers/resources/message.mdx:348", "GET /nowhere", "M1-T-06", "not in the contract extract")]
    [InlineData("Forgotten.", "developers/resources/message.mdx:348", GetMessage, " ", "task or user-review point is required")]
    public void Audit_MalformedEnumValueEntry_IsReported(
        string justification,
        string reference,
        string operation,
        string task,
        string expected
    )
    {
        var entry = new ContractException("MessageReferenceType", null, justification, reference, operation, task, 1);

        var problems = ContractExceptions.Audit([entry], OpenApiContract.Current);

        Assert.Contains(expected, Assert.Single(problems), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Default_MediaChannelExceptions_AcceptType16OfARealResponseAndNoOtherValue()
    {
        var media = await ReadMediaChannelAsync();
        var strict = OpenApiContract.Create([]);
        var excepted = OpenApiContract.Create(ContractExceptions.Default);
        var other = JsonNode.Parse(media.ResponseBody!.Value.GetRawText())!;
        other["type"] = 17;

        var refused = strict.Validate(media);
        var accepted = excepted.Validate(media);
        var unknown = excepted.Validate(Attempt(other.ToJsonString(), template: ChannelTemplate));

        Assert.Contains("$.type: 16 is not one of [0,2,4,5,13,14,15]", Assert.Single(refused), StringComparison.Ordinal);
        Assert.Empty(accepted);
        Assert.Contains("$.type: 17 is not one of [0,2,4,5,13,14,15]", Assert.Single(unknown), StringComparison.Ordinal);
    }

    // The spec lists the channel types twice: waiving one of the two lists leaves the other to refuse the value.
    [Theory]
    [InlineData(null, "$.type: 16 is not one of")]
    [InlineData("type", "$.type: matches none of the oneOf branches")]
    public async Task Validate_MediaChannelWithOnlyOneOfTheTwoExceptions_IsStillRefused(string? property, string expected)
    {
        var entry = ContractExceptions.Default.Single(e => e.EnumValue == 16 && e.Property == property);
        var contract = OpenApiContract.Create([entry]);

        var violations = contract.Validate(await ReadMediaChannelAsync());

        Assert.Contains(expected, Assert.Single(violations), StringComparison.Ordinal);
    }

    [Fact]
    public async Task FindDeadExceptions_InlineEnumValueNoResponseNeeded_IsReported()
    {
        var exception = RegisteredInlineValue("GuildChannelResponse", "type", 16, GetChannel);
        var contract = OpenApiContract.Create([exception]);

        Assert.Empty(contract.Validate(await ReadChannelAsync(static guild => guild.TextChannel("general").Id)));

        Assert.Equal([exception], contract.FindDeadExceptions([exception]));
    }

    [Fact]
    public void Validate_InlineEnumValueException_DoesNotDeclareAnUndeclaredPropertyOfTheSameName()
    {
        var contract = OpenApiContract.Create([RegisteredInlineValue("UserResponse", "legacy_flag", 1, GetMe)]);

        var violations = contract.Validate(Attempt(UserJson.Replace("}", ""","legacy_flag":1}""", StringComparison.Ordinal)));

        Assert.Contains("undeclared property 'legacy_flag'", Assert.Single(violations), StringComparison.Ordinal);
    }

    [Fact]
    public void Audit_SoundInlineEnumValueException_HasNoProblem()
    {
        Assert.Empty(
            ContractExceptions.Audit([RegisteredInlineValue("GuildChannelResponse", "type", 16, GetChannel)], OpenApiContract.Current)
        );
    }

    [Theory]
    [InlineData("GuildChannelResponse", "type", 15, "the spec now declares this value")]
    [InlineData("GuildChannelResponse", "name", 16, "has no inline enumeration on property 'name'")]
    [InlineData("GuildChannelResponse", "legacy_flag", 16, "has no inline enumeration on property 'legacy_flag'")]
    [InlineData("MessageReferenceType", "type", 1, "has no inline enumeration on property 'type'")]
    [InlineData("NoSuchSchema", "type", 16, "the spec has no schema")]
    public void Audit_InlineEnumValueExceptionTheSpecDoesNotJustify_IsReported(string schema, string property, long value, string expected)
    {
        var problems = ContractExceptions.Audit([RegisteredInlineValue(schema, property, value, GetChannel)], OpenApiContract.Current);

        Assert.Contains(expected, Assert.Single(problems), StringComparison.Ordinal);
    }

    [Fact]
    public void Audit_DuplicateEnumValueEntry_IsReported()
    {
        var entry = RegisteredValue("MessageReferenceType", 1, GetMessage);

        var problems = ContractExceptions.Audit([entry, entry], OpenApiContract.Current);

        Assert.Equal("MessageReferenceType=1: registered more than once", Assert.Single(problems));
    }

    [Fact]
    public void FindDeadExceptions_ExceptionNoResponseNeeded_IsReported()
    {
        var exception = Registered("UserResponse", "legacy_flag");
        var contract = OpenApiContract.Create([exception]);

        Assert.Empty(contract.Validate(Attempt(UserJson)));

        Assert.Equal([exception], contract.FindDeadExceptions([exception]));
    }

    [Fact]
    public void FindDeadExceptions_ExceptionThatAcceptedAProperty_IsNotReported()
    {
        var exception = Registered("UserResponse", "legacy_flag");
        var contract = OpenApiContract.Create([exception]);

        Assert.Empty(contract.Validate(Attempt(UserJson.Replace("}", ""","legacy_flag":1}""", StringComparison.Ordinal))));

        Assert.Empty(contract.FindDeadExceptions([exception]));
        Assert.Equal([exception], contract.UsedExceptions);
    }

    [Fact]
    public void FindDeadExceptions_ResponseOfAnotherOperation_IsNotJudged()
    {
        var exception = Registered("UserResponse", "legacy_flag");
        var contract = OpenApiContract.Create([exception]);

        // The reactions route also returns UserResponse items, but the exception is registered for GET /users/{user_id}.
        Assert.Empty(
            contract.Validate(
                Attempt($"[{UserJson}]", HttpStatusCode.OK, "GET", "/channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}")
            )
        );

        Assert.Empty(contract.FindDeadExceptions([exception]));
    }

    [Fact]
    public void FindDeadExceptions_SchemaNotEvaluatedInTheResponse_IsNotJudged()
    {
        var exception = Registered("GuildChannelResponse", "legacy_flag");
        var contract = OpenApiContract.Create([exception]);

        Assert.Empty(contract.Validate(Attempt(UserJson)));

        Assert.Empty(contract.FindDeadExceptions([exception]));
    }

    [Fact]
    public void FindDeadExceptions_OperationNeverValidated_IsNotJudged()
    {
        var exception = Registered("UserResponse", "legacy_flag");
        var contract = OpenApiContract.Create([exception]);

        Assert.Empty(contract.FindDeadExceptions([exception]));
    }

    [Fact]
    public void FindDeadExceptions_ErrorResponseOfTheOperation_DoesNotCountAsExercise()
    {
        var exception = Registered("UserResponse", "legacy_flag");
        var contract = OpenApiContract.Create([exception]);

        _ = contract.Validate(Attempt("""{"code":10013,"message":"Unknown User"}""", HttpStatusCode.NotFound));

        Assert.Empty(contract.FindDeadExceptions([exception]));
    }

    [Fact]
    public void Audit_SoundException_HasNoProblem()
    {
        Assert.Empty(ContractExceptions.Audit([Registered("UserResponse", "legacy_flag")], OpenApiContract.Current));
    }

    [Fact]
    public void Audit_PropertyTheSpecDeclares_IsReported()
    {
        var problems = ContractExceptions.Audit([Registered("UserResponse", "username")], OpenApiContract.Current);

        Assert.Contains(problems, p => p.Contains("spec now declares this property", StringComparison.Ordinal));
    }

    [Fact]
    public void Audit_SchemaThatAcceptsAnyProperty_IsReportedAsSuch()
    {
        // No component of the pinned spec accepts any property at its root, so the case is built from a synthetic extract.
        using var schemas = JsonDocument.Parse(
            """{"Free":{"type":"object","additionalProperties":true},"Tags":{"type":"object","additionalProperties":{"type":"string"}},"Closed":{"type":"object","properties":{"a":{"type":"string"}}}}"""
        );
        var validator = new JsonSchemaValidator(
            schemas.RootElement.EnumerateObject().ToDictionary(static p => p.Name, static p => p.Value, StringComparer.Ordinal)
        );

        Assert.True(validator.Declares("Free", "anything"));
        Assert.True(validator.Declares("Tags", "anything"));
        Assert.False(validator.Declares("Closed", "anything"));
        Assert.True(validator.Declares("Closed", "a"));
        Assert.False(validator.AcceptsAnyProperty("Closed"));
        foreach (var schema in new[] { "Free", "Tags" })
        {
            var problems = ContractExceptions.Audit([Registered(schema, "anything")], validator, static _ => true);

            Assert.Contains(problems, p => p.Contains("the spec accepts any property", StringComparison.Ordinal));
        }

        Assert.Contains(ContractExceptions.Audit([Registered("Closed", "a")], validator, static _ => true), p =>
            p.Contains("the spec now declares this property", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void Audit_PropertyDeclaredThroughAComposedSchema_IsReported()
    {
        // GuildChannelResponse is a oneOf of channel schemas: a property of one branch is declared by the union.
        var problems = ContractExceptions.Audit([Registered("GuildChannelResponse", "topic")], OpenApiContract.Current);

        Assert.Contains(problems, p => p.Contains("spec now declares this property", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("NoSuchSchema", "x", "GET /users/{user_id}", "developers/resources/user.mdx:10", "Spec has no schema")]
    [InlineData("UserResponse", "x", "GET /nowhere", "developers/resources/user.mdx:10", "not in the contract extract")]
    [InlineData("UserResponse", "x", "GET /users/{user_id}", "", "discord-api-docs file and line")]
    [InlineData("UserResponse", "x", "GET /users/{user_id}", "developers/resources/user.mdx", "discord-api-docs file and line")]
    [InlineData("UserResponse", "x", "GET /users/{user_id}", "https://discord.com/developers/docs", "discord-api-docs file and line")]
    [InlineData("", "x", "GET /users/{user_id}", "developers/resources/user.mdx:10", "schema and property are required")]
    public void Audit_MalformedEntry_IsReported(string schema, string property, string operation, string reference, string expected)
    {
        var entry = new ContractException(schema, property, "The spec forgot it.", reference, operation, "PAR-SPEC-01");

        var problems = ContractExceptions.Audit([entry], OpenApiContract.Current);

        Assert.Contains(problems, p => p.Contains(expected, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Audit_MissingJustificationOrTask_IsReported()
    {
        var entry = new ContractException("UserResponse", "x", " ", "developers/resources/user.mdx:10", GetMe, "");

        var problems = ContractExceptions.Audit([entry], OpenApiContract.Current);

        Assert.Contains(problems, p => p.Contains("justification is required", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("task or user-review point is required", StringComparison.Ordinal));
    }

    [Fact]
    public void Audit_DuplicateEntry_IsReported()
    {
        var problems = ContractExceptions.Audit(
            [Registered("UserResponse", "x"), Registered("UserResponse", "x")],
            OpenApiContract.Current
        );

        Assert.Contains(problems, p => p.Contains("registered more than once", StringComparison.Ordinal));
    }

    private sealed class NamedCollection(string displayName, ITestAssembly assembly) : ITestCollection
    {
        public ITestAssembly TestAssembly { get; } = assembly;

        public string? TestCollectionClassName => null;

        public string TestCollectionDisplayName { get; } = displayName;

        public IReadOnlyDictionary<string, IReadOnlyCollection<string>> Traits { get; } =
            new Dictionary<string, IReadOnlyCollection<string>>();

        public string UniqueID { get; } = Guid.NewGuid().ToString("N");
    }

    private const string UserJson =
        """{"id":"1","username":"a","avatar":null,"discriminator":"0","public_flags":0,"flags":0,"global_name":null,"primary_guild":null}""";

    private static ContractException Registered(string schema, string property) =>
        new(schema, property, "The spec forgot it.", "developers/resources/user.mdx:10", GetMe, "PAR-SPEC-01");

    private static ContractException RegisteredValue(string enumeration, long value, string operation) =>
        new(enumeration, null, "The spec forgot it.", "developers/resources/message.mdx:348", operation, "M1-T-06", value);

    private static ContractException RegisteredInlineValue(string schema, string property, long value, string operation) =>
        new(schema, property, "The spec forgot it.", "developers/resources/channel.mdx:80", operation, "M1-T-07", value);

    private static Task<RecordedRestRequest> ReadMediaChannelAsync() => ReadChannelAsync(static guild => guild.MediaChannel("gallery").Id);

    // The GET of a seeded guild channel, as the fake really answers it.
    private static async Task<RecordedRestRequest> ReadChannelAsync(Func<SeededGuild, ulong> seed)
    {
        await using var discord = FakeDiscord.Create();
        var channelId = seed(discord.Seed.Guild("Test"));
        using var rest = discord.CreateRestClient();

        await rest.GetChannelAsync(channelId, cancellationToken: TestContext.Current.CancellationToken);

        return discord.Recorded.Requests[^1];
    }

    // The GET of a reply or of a forward, as the fake really answers it.
    private static async Task<RecordedRestRequest> ReadMessageAsync(bool forward)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var original = await rest.SendMessageAsync(general.Id, "original", cancellationToken: cancellationToken);
        var sent = await rest.SendMessageAsync(
            general.Id,
            forward
                ? new MessageProperties { MessageReference = MessageReferenceProperties.Forward(general.Id, original.Id) }
                : new MessageProperties { Content = "reply", MessageReference = MessageReferenceProperties.Reply(original.Id) },
            cancellationToken: cancellationToken
        );

        await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: cancellationToken);

        return discord.Recorded.Requests[^1];
    }

    private static RecordedRestRequest Attempt(
        string responseJson,
        HttpStatusCode status = HttpStatusCode.OK,
        string method = "GET",
        string template = "/users/{user_id}"
    ) =>
        RecordedRestRequest.From(
            new RestAttempt
            {
                Method = method,
                RouteTemplate = template,
                StatusCode = status,
                ResponseBody = System.Text.Encoding.UTF8.GetBytes(responseJson),
            }
        );
}
