using System.Net;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Channels.ChannelsTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Channels;

public sealed class ModifyChannelTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyGuildChannelAsync_AllFields_ReturnsTheUpdatedChannelAndIsReadBack()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var updated = await rest.ModifyGuildChannelAsync(
            general.Id,
            o =>
            {
                o.Name = "announcements";
                o.Topic = "Read me";
                o.Nsfw = true;
                o.Slowmode = 30;
                o.Position = 3;
            },
            cancellationToken: Ct
        );

        var text = Assert.IsType<TextGuildChannel>(updated);
        Assert.Equal("announcements", text.Name);
        Assert.Equal("Read me", text.Topic);
        Assert.True(text.Nsfw);
        Assert.Equal(30, text.Slowmode);
        Assert.Equal(3, text.Position);
        var read = Assert.IsType<TextGuildChannel>(await rest.GetChannelAsync(general.Id, cancellationToken: Ct));
        Assert.Equal("announcements", read.Name);
        Assert.Equal("Read me", read.Topic);
        Assert.True(read.Nsfw);
        Assert.Equal(30, read.Slowmode);
        Assert.Equal(3, read.Position);
        var stored = discord.State.FindChannel(general.Id)!;
        Assert.Equal(
            ("announcements", "Read me", true, 30, 3),
            (stored.Name, stored.Topic, stored.Nsfw, stored.RateLimitPerUser, stored.Position)
        );
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyGuildChannelAsync_OneField_LeavesTheOthersUntouched()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        await rest.ModifyGuildChannelAsync(
            general.Id,
            o =>
            {
                o.Topic = "kept";
                o.Slowmode = 5;
            },
            cancellationToken: Ct
        );

        var updated = Assert.IsType<TextGuildChannel>(
            await rest.ModifyGuildChannelAsync(general.Id, o => o.Name = "renamed", cancellationToken: Ct)
        );

        Assert.Equal("renamed", updated.Name);
        Assert.Equal("kept", updated.Topic);
        Assert.Equal(5, updated.Slowmode);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyGuildChannelAsync_Update_PublishesOneChannelUpdatedWithTheNewState()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        await rest.ModifyGuildChannelAsync(general.Id, o => o.Name = "renamed", cancellationToken: Ct);

        var change = Assert.IsType<ChannelUpdated>(Assert.Single(Drain(subscription).WithoutAuditEntry(AuditLogAction.ChannelUpdate)));
        Assert.Equal(general.Id, change.Channel.Id);
        Assert.Equal("renamed", change.Channel.Name);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyGuildChannelAsync_ValuesAlreadySet_ChangesNothingAndStillAnnouncesEachPatch()
    {
        // Observed on Discord, 2026-12-10 (UR-010): every accepted PATCH produces a CHANNEL_UPDATE (14 out of 14).
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var unchanged = await rest.ModifyGuildChannelAsync(
            general.Id,
            o =>
            {
                o.Name = "general";
                o.Nsfw = false;
            },
            cancellationToken: Ct
        );
        var empty = await rest.ModifyGuildChannelAsync(general.Id, _ => { }, cancellationToken: Ct);

        Assert.Equal("general", Assert.IsType<TextGuildChannel>(unchanged).Name);
        Assert.Equal("general", Assert.IsType<TextGuildChannel>(empty).Name);
        Assert.Equal([general.Id, general.Id], Drain(subscription).Cast<ChannelUpdated>().Select(c => c.Channel.Id));
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task SendRequest_PatchWithANullTopic_ClearsTheTopic()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        await rest.ModifyGuildChannelAsync(general.Id, o => o.Topic = "temporary", cancellationToken: Ct);

        using var json = await ReadJsonAsync(
            rest.SendRequestAsync(HttpMethod.Patch, Json("""{"topic":null}"""), $"/channels/{general.Id}", cancellationToken: Ct),
            Ct
        );

        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("topic").ValueKind);
        Assert.Null(discord.State.FindChannel(general.Id)!.Topic);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task SendRequest_PatchWithTypeZeroAndFieldsOfOtherChannelKinds_IsAcceptedAndIgnored()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        using var json = await ReadJsonAsync(
            rest.SendRequestAsync(
                HttpMethod.Patch,
                Json("""{"type":0,"bitrate":64000,"user_limit":5,"parent_id":null,"rate_limit_per_user":"12","name":"kept"}"""),
                $"/channels/{general.Id}",
                cancellationToken: Ct
            ),
            Ct
        );

        Assert.Equal("kept", json.RootElement.GetProperty("name").GetString());
        Assert.Equal(12, json.RootElement.GetProperty("rate_limit_per_user").GetInt32()); // a numeric string is coerced, as Discord does
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyGuildChannelAsync_DmChannel_ReturnsItUnchanged()
    {
        await using var discord = FakeDiscord.Create();
        var aliceId = discord.Seed.User("alice");
        using var rest = discord.CreateRestClient();
        var dm = await rest.GetDMChannelAsync(aliceId, cancellationToken: Ct);
        using var subscription = discord.State.SubscribeGateway();

        var result = await rest.ModifyGuildChannelAsync(dm.Id, o => o.Name = "ignored", cancellationToken: Ct);

        Assert.Equal(dm.Id, Assert.IsType<DMChannel>(result).Id);
        Assert.Null(discord.State.FindChannel(dm.Id)!.Name);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task SendRequest_PatchWithAnEmptyOrNullNameOnADm_IsAcceptedAndLeavesTheDmUnchanged()
    {
        await using var discord = FakeDiscord.Create();
        var aliceId = discord.Seed.User("alice");
        using var rest = discord.CreateRestClient();
        var dm = await rest.GetDMChannelAsync(aliceId, cancellationToken: Ct); // UpdateDMRequestPartial: name is 0-100 and nullable

        using var empty = await ReadJsonAsync(
            rest.SendRequestAsync(HttpMethod.Patch, Json("""{"name":""}"""), $"/channels/{dm.Id}", cancellationToken: Ct),
            Ct
        );
        using var cleared = await ReadJsonAsync(
            rest.SendRequestAsync(HttpMethod.Patch, Json("""{"name":null}"""), $"/channels/{dm.Id}", cancellationToken: Ct),
            Ct
        );

        Assert.Equal(Raw(dm.Id), empty.RootElement.GetProperty("id").GetString());
        Assert.Equal(Raw(dm.Id), cleared.RootElement.GetProperty("id").GetString());
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task SendRequest_PatchWithANullName_LeavesTheGuildChannelName()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        using var json = await ReadJsonAsync(
            rest.SendRequestAsync(HttpMethod.Patch, Json("""{"name":null}"""), $"/channels/{general.Id}", cancellationToken: Ct),
            Ct
        );

        Assert.Equal("general", json.RootElement.GetProperty("name").GetString());
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("10003")]
    public async Task SendRequest_PatchWithAnInvalidBodyOnAnUnknownChannel_Returns404UnknownChannelBeforeTheBody()
    {
        // Observed on Discord, 2026-12-03 (UR-004 § 3): PATCH /channels/1 with {"rate_limit_per_user":-1} is 404 10003, not 50035;
        // the channel is resolved before the form of the body is read (ADR 0005, amendment 05C, § 1).
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Patch, Json("""{"rate_limit_per_user":-1}"""), $"/channels/1", cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.NotFound, 10003);
        Assert.Equal("Unknown Channel", exception.Error!.Message);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50001")]
    public async Task SendRequest_PatchWithAnInvalidBodyOnAChannelOfAGuildWithoutTheBot_Returns403MissingAccessBeforeTheBody()
    {
        // Observed on Discord, 2026-12-03 (UR-004 § 3): the same body on a channel of a guild without the bot is 403 50001, not 50035.
        await using var discord = FakeDiscord.Create();
        var hidden = discord.Seed.Guild("Elsewhere", withBot: false).TextChannel("secret");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Patch, Json("""{"rate_limit_per_user":-1}"""), $"/channels/{hidden.Id}", cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.Forbidden, 50001);
        Assert.Equal("secret", discord.State.FindChannel(hidden.Id)!.Name);
    }

    [Theory]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("10003")]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("""{"name":5,"type":99}""")]
    public async Task SendRequest_PatchWithAnyMalformedBodyOnAnUnknownChannel_Returns404BeforeTheBodyIsRead(string body)
    {
        // E4 of the amendment 05C of ADR 0005 (an extrapolation of UR-004 § 3, to confirm with MP-UR004B): 50109 and 50035 come after the scope.
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Patch, Json(body), $"/channels/1", cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.NotFound, 10003);
    }

    [Fact]
    [Parity("GET /channels/{channel_id}")]
    [Parity("10003")]
    public async Task GetChannelAsync_InterceptedRoute_UnknownChannelDoesNotConsumeTheRule()
    {
        // ADR 0005, amendment 05C, § 4 (UR-063): a request the scope refuses never reaches the handler, so it is not eligible for the effect.
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        using var rule = discord.Rest.Intercept("GET /channels/{channel_id}", RestEffect.Error(HttpStatusCode.BadGateway));

        var unknown = await Assert.ThrowsAsync<RestException>(() => rest.GetChannelAsync(1, cancellationToken: Ct));
        var intercepted = await Assert.ThrowsAsync<RestException>(() => rest.GetChannelAsync(general.Id, cancellationToken: Ct));
        var consumed = await rest.GetChannelAsync(general.Id, cancellationToken: Ct);

        AssertError(unknown, HttpStatusCode.NotFound, 10003); // the rule was not spent on it...
        Assert.Equal(HttpStatusCode.BadGateway, intercepted.StatusCode); // ...so the next valid request receives it...
        Assert.Equal(general.Id, consumed.Id); // ...once.
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    public async Task SendRequest_PatchWithAnInvalidBooleanOnAKnownChannel_Returns50035BooleanTypeConvert()
    {
        // Observed on Discord, 2026-12-03 (UR-004 § 1): the code and message of an invalid boolean of the body.
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Patch, Json("""{"nsfw":"x"}"""), $"/channels/{general.Id}", cancellationToken: Ct)
        );

        var error = Assert.Single(FieldErrors(exception, "nsfw"));
        Assert.Equal("BOOLEAN_TYPE_CONVERT", error.Code);
        Assert.Equal("Must be either true or false.", error.Message);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task SendRequest_PatchWithTheNumberOneAsABoolean_IsAcceptedAsTrue()
    {
        // Observed on Discord, 2026-12-03 (UR-004, second run, § 6.a): {"nsfw":1} answers 200 with nsfw true.
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        await using (
            await rest.SendRequestAsync(HttpMethod.Patch, Json("""{"nsfw":1}"""), $"/channels/{general.Id}", cancellationToken: Ct)
        ) { }

        var read = await rest.GetChannelAsync(general.Id, cancellationToken: Ct);
        Assert.True(((TextGuildChannel)read).Nsfw);
        Assert.True(discord.State.FindChannel(general.Id)!.Nsfw);
    }

    [Theory]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    [InlineData("""{"name":""}""")]
    [InlineData("""{"name":"","type":2}""")]
    public async Task SendRequest_PatchWithAnEmptyNameOnAGuildChannel_Returns50035WithTwoCodesOnName(string body)
    {
        // Observed on Discord, 2026-12-03 (UR-004 § 5): an empty name has BASE_TYPE_BAD_LENGTH and CHANNEL_NAME_INVALID, in this order; the
        // second row also shows that the refused type of the same request is not reported (it is phase 2).
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Patch, Json(body), $"/channels/{general.Id}", cancellationToken: Ct)
        );

        var errors = FieldErrors(exception, "name");
        Assert.Equal(
            [("BASE_TYPE_BAD_LENGTH", "Must be between 1 and 100 in length."), ("CHANNEL_NAME_INVALID", "Channel name cannot be \"\"")],
            errors.Select(error => (error.Code, error.Message))
        );
        Assert.False(HasFieldError(exception, "type"));
        Assert.Equal("general", discord.State.FindChannel(general.Id)!.Name);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    public async Task SendRequest_PatchWithAnEmptyNameAndAnInvalidSlowmodeAndAType_ReportsTheFormInOne50035WithoutTheType()
    {
        // Observed on Discord, 2026-12-03 (UR-004 § 5), word for word: {"name":"","rate_limit_per_user":-1,"type":2} on a text channel.
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(
                HttpMethod.Patch,
                Json("""{"name":"","rate_limit_per_user":-1,"type":2}"""),
                $"/channels/{general.Id}",
                cancellationToken: Ct
            )
        );

        Assert.Equal(["BASE_TYPE_BAD_LENGTH", "CHANNEL_NAME_INVALID"], FieldErrors(exception, "name").Select(error => error.Code));
        var slowmode = Assert.Single(FieldErrors(exception, "rate_limit_per_user"));
        Assert.Equal(("NUMBER_TYPE_MIN", "int value should be greater than or equal to 0."), (slowmode.Code, slowmode.Message));
        Assert.False(HasFieldError(exception, "type"));
    }

    [Theory]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    [InlineData("""{"name":"%NAME101%"}""", "name", "BASE_TYPE_BAD_LENGTH", "Must be between 1 and 100 in length.")]
    [InlineData("""{"name":5}""", "name", "BASE_TYPE_BAD_TYPE", "Value must be of type string.")]
    [InlineData("""{"topic":"%TOPIC1025%"}""", "topic", "BASE_TYPE_MAX_LENGTH", "Must be 1024 or fewer in length.")] // Observed, UR-010.
    [InlineData("""{"topic":5}""", "topic", "BASE_TYPE_BAD_TYPE", "Value must be of type string.")]
    [InlineData("""{"nsfw":"x"}""", "nsfw", "BOOLEAN_TYPE_CONVERT", "Must be either true or false.")] // Observed on Discord, 2026-12-03 (UR-004 § 1).
    [InlineData("""{"nsfw":"yes"}""", "nsfw", "BOOLEAN_TYPE_CONVERT", "Must be either true or false.")]
    [InlineData("""{"nsfw":2}""", "nsfw", "BOOLEAN_TYPE_CONVERT", "Must be either true or false.")] // Other numbers: hypothesis, to confirm (MP-UR004C).
    [InlineData(
        """{"rate_limit_per_user":21601}""",
        "rate_limit_per_user",
        "NUMBER_TYPE_MAX",
        "int value should be less than or equal to 21600."
    )]
    [InlineData(
        """{"rate_limit_per_user":-1}""",
        "rate_limit_per_user",
        "NUMBER_TYPE_MIN",
        "int value should be greater than or equal to 0."
    )]
    [InlineData("""{"rate_limit_per_user":1.5}""", "rate_limit_per_user", "NUMBER_TYPE_COERCE", "Value \"1.5\" is not int.")]
    [InlineData("""{"rate_limit_per_user":"abc"}""", "rate_limit_per_user", "NUMBER_TYPE_COERCE", "Value \"abc\" is not int.")]
    [InlineData("""{"rate_limit_per_user":true}""", "rate_limit_per_user", "NUMBER_TYPE_COERCE", "Value \"true\" is not int.")]
    [InlineData("""{"position":-1}""", "position", "NUMBER_TYPE_MIN", "int value should be greater than or equal to 0.")]
    [InlineData("""{"type":99}""", "type", "ENUM_TYPE_COERCE", "Value \"99\" is not a valid enum value.")] // Observed on Discord, 2026-12-03 (UR-004, second run, 7.a).
    [InlineData("""{"parent_id":"abc"}""", "parent_id", "NUMBER_TYPE_COERCE", "Value \"abc\" is not snowflake.")]
    public async Task SendRequest_PatchWithAnInvalidField_Returns50035AndChangesNothing(
        string body,
        string field,
        string code,
        string message
    )
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();
        body = body.Replace("%NAME101%", new string('n', 101), StringComparison.Ordinal)
            .Replace("%TOPIC1025%", new string('t', 1025), StringComparison.Ordinal);

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Patch, Json(body), $"/channels/{general.Id}", cancellationToken: Ct)
        );

        var error = Assert.Single(FieldErrors(exception, field));
        Assert.Equal(code, error.Code);
        Assert.Equal(message, error.Message);
        Assert.Equal("general", discord.State.FindChannel(general.Id)!.Name);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    public async Task SendRequest_PatchWithSeveralInvalidFields_ReportsTheConversionsAndLeavesOutTheConstraints()
    {
        // UR-074: a conversion error cuts the constraints (observed for {"name":"","rate_limit_per_user":"x"}, UR-004 third run, 6.j); several
        // conversions are reported together and `BOOLEAN_TYPE_CONVERT` cuts too (observed, fourth run); `BASE_TYPE_BAD_TYPE` is extrapolated.
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(
                HttpMethod.Patch,
                Json("""{"name":5,"nsfw":"x","rate_limit_per_user":-5}"""),
                $"/channels/{general.Id}",
                cancellationToken: Ct
            )
        );

        Assert.Equal("BASE_TYPE_BAD_TYPE", Assert.Single(FieldErrors(exception, "name")).Code);
        Assert.Equal("BOOLEAN_TYPE_CONVERT", Assert.Single(FieldErrors(exception, "nsfw")).Code);
        Assert.False(HasFieldError(exception, "rate_limit_per_user"));
    }

    [Theory]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    [InlineData("""{"name":"","rate_limit_per_user":"x"}""")] // Observed on Discord, 2026-12-06 (UR-004, third run, 6.j).
    [InlineData("""{"name":"","nsfw":"x"}""")] // Observed on Discord, 2026-12-27 (UR-004, fourth run).
    public async Task SendRequest_PatchWithAnEmptyNameAndAConversionError_ReportsTheConversionAlone(string body)
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Patch, Json(body), $"/channels/{general.Id}", cancellationToken: Ct)
        );

        Assert.False(HasFieldError(exception, "name"));
        Assert.True(HasFieldError(exception, body.Contains("nsfw", StringComparison.Ordinal) ? "nsfw" : "rate_limit_per_user"));
        Assert.Equal("general", discord.State.FindChannel(general.Id)!.Name);
    }

    [Theory]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    [InlineData("""{"nsfw":"true"}""", true)] // Observed on Discord, 2026-12-06 (UR-004, third run, 6.i).
    [InlineData("""{"nsfw":"false"}""", false)] // Observed on Discord, 2026-12-27 (UR-004, fourth run), as "True" and "1".
    [InlineData("""{"nsfw":"True"}""", true)]
    [InlineData("""{"nsfw":"1"}""", true)]
    public async Task SendRequest_PatchWithATextBoolean_IsAccepted(string body, bool expected)
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general", options: new() { Nsfw = !expected });
        using var rest = discord.CreateRestClient();

        using var json = await ReadJsonAsync(
            rest.SendRequestAsync(HttpMethod.Patch, Json(body), $"/channels/{general.Id}", cancellationToken: Ct),
            Ct
        );

        Assert.Equal(expected, json.RootElement.GetProperty("nsfw").GetBoolean());
    }

    [Theory]
    [Parity("PATCH /channels/{channel_id}")]
    [InlineData("""{"name":"a"}""", 1)]
    [InlineData("""{"name":"%NAME100%"}""", 100)]
    public async Task SendRequest_PatchWithANameAtTheBounds_IsAccepted(string body, int length)
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        using var json = await ReadJsonAsync(
            rest.SendRequestAsync(
                HttpMethod.Patch,
                Json(body.Replace("%NAME100%", new string('n', 100), StringComparison.Ordinal)),
                $"/channels/{general.Id}",
                cancellationToken: Ct
            ),
            Ct
        );

        Assert.Equal(length, json.RootElement.GetProperty("name").GetString()!.Length);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    public async Task ModifyGuildChannelAsync_ConversionToAnotherType_Returns50035OnType()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildChannelAsync(
                general.Id,
                o =>
                {
                    o.Name = "renamed";
                    o.ChannelType = ChannelType.VoiceGuildChannel;
                },
                cancellationToken: Ct
            )
        );

        // Observed on Discord, 2026-12-03 (UR-004 § 2): BASE_TYPE_CHOICES, alone, with what the channel may be, "(0,)" for a text channel of a
        // guild without NEWS, which a seeded guild is unless the test gives it the feature.
        var error = Assert.Single(FieldErrors(exception, "type"));
        Assert.Equal(("BASE_TYPE_CHOICES", "Value must be one of (0,)."), (error.Code, error.Message));
        var stored = discord.State.FindChannel(general.Id)!;
        Assert.Equal(ChannelKind.GuildText, stored.Kind);
        Assert.Equal("general", stored.Name); // the refusal is decided before any field is written
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    public async Task ModifyGuildChannelAsync_UnknownParentCategory_Returns50035OnParentId()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildChannelAsync(general.Id, o => o.ParentId = 999, cancellationToken: Ct)
        );

        // Observed on Discord, 2026-12-03 (UR-004 § 2): {"parent_id":"1"} alone is CHANNEL_PARENT_INVALID "Category does not exist".
        var error = Assert.Single(FieldErrors(exception, "parent_id"));
        Assert.Equal(("CHANNEL_PARENT_INVALID", "Category does not exist"), (error.Code, error.Message));
    }

    [Theory]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    [InlineData("[]")]
    [InlineData("\"text\"")]
    public async Task SendRequest_PatchWithANonObjectBody_Returns50035ModelTypeConvert(string body)
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Patch, Json(body), $"/channels/{general.Id}", cancellationToken: Ct)
        );

        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Equal(50035, exception.Error!.Code);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50109")]
    public async Task SendRequest_PatchWithMalformedJson_Returns50109()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Patch, Json("{"), $"/channels/{general.Id}", cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.BadRequest, 50109);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    public async Task SendRequest_PatchWithANonSnowflakeId_Returns50035OnChannelId()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Patch, Json("{}"), $"/channels/abc", cancellationToken: Ct)
        );

        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(exception, "channel_id")).Code);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("10003")]
    public async Task ModifyGuildChannelAsync_UnknownChannel_Returns404UnknownChannel()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildChannelAsync(123456789, o => o.Name = "x", cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.NotFound, 10003);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50001")]
    public async Task ModifyGuildChannelAsync_ChannelOfAGuildWithoutTheBot_Returns403AndChangesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var hidden = discord.Seed.Guild("Elsewhere", withBot: false).TextChannel("secret");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildChannelAsync(hidden.Id, o => o.Name = "renamed", cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.Forbidden, 50001);
        Assert.Equal("secret", discord.State.FindChannel(hidden.Id)!.Name);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyGuildChannelAsync_CategoryAndVoiceChannel_RenameAndKeepTheirType()
    {
        await using var discord = FakeDiscord.Create();
        var lobby = discord.Seed.Guild("Test").Category("Lobby");
        var voice = lobby.VoiceChannel("Voice");
        using var rest = discord.CreateRestClient();

        var renamedCategory = await rest.ModifyGuildChannelAsync(lobby.Id, o => o.Name = "Hall", cancellationToken: Ct);
        var renamedVoice = await rest.ModifyGuildChannelAsync(
            voice.Id,
            o =>
            {
                o.Name = "Talk";
                o.Position = 2;
            },
            cancellationToken: Ct
        );

        Assert.Equal("Hall", Assert.IsType<CategoryGuildChannel>(renamedCategory).Name);
        var read = Assert.IsType<VoiceGuildChannel>(renamedVoice);
        Assert.Equal(("Talk", 2, lobby.Id), (read.Name, read.Position, read.ParentId));
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task SendRequest_PatchWithType16OnAMediaChannel_IsAcceptedAndLeavesItUnchanged()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var media = discord
            .State.CreateGuildChannel(StateCaller.Fixture, new CreateGuildChannelInput(guild.Id, ChannelKind.GuildMedia, "gallery"))
            .Value;
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        using var json = await ReadJsonAsync(
            rest.SendRequestAsync(HttpMethod.Patch, Json("""{"type":16}"""), $"/channels/{media.Id}", cancellationToken: Ct),
            Ct
        );

        Assert.Equal(16, json.RootElement.GetProperty("type").GetInt32());
        Assert.Equal("gallery", json.RootElement.GetProperty("name").GetString());
        Assert.IsType<ChannelUpdated>(Assert.Single(Drain(subscription)));
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyGuildChannelAsync_TopicAndNsfwOnACategory_AreIgnoredAndStillAnnounced()
    {
        // Observed on Discord, 2026-12-10 (UR-010, step 6): `nsfw` on a category answers 200 and produces a CHANNEL_UPDATE.
        await using var discord = FakeDiscord.Create();
        var lobby = discord.Seed.Guild("Test").Category("Lobby");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        await rest.ModifyGuildChannelAsync(
            lobby.Id,
            o =>
            {
                o.Topic = "x";
                o.Nsfw = true;
                o.Slowmode = 5;
            },
            cancellationToken: Ct
        );

        Assert.IsType<ChannelUpdated>(Assert.Single(Drain(subscription)));
        var storedCategory = discord.State.FindChannel(lobby.Id)!;
        Assert.Equal((null, false, 0), (storedCategory.Topic, storedCategory.Nsfw, storedCategory.RateLimitPerUser));
    }
}
