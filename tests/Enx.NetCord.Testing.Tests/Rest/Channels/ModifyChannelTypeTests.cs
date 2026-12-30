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

/// <summary><c>PATCH /channels/{channel_id}</c>: the text &lt;-&gt; announcement conversion (ADR 0013, § 5) and the fields and bounds that depend on the type (§ 1).</summary>
public sealed class ModifyChannelTypeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<JsonDocument> PatchAsync(RestClient rest, ulong channelId, string body) =>
        ReadJsonAsync(rest.SendRequestAsync(HttpMethod.Patch, Json(body), $"/channels/{channelId}", cancellationToken: Ct), Ct);

    private static Task<JsonDocument> GetAsync(RestClient rest, ulong channelId) =>
        ReadJsonAsync(rest.SendRequestAsync(HttpMethod.Get, $"/channels/{channelId}", cancellationToken: Ct), Ct);

    private static Task<RestException> RefusedAsync(RestClient rest, ulong channelId, string body) =>
        Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Patch, Json(body), $"/channels/{channelId}", cancellationToken: Ct)
        );

    // ---- conversion ----

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    public async Task ModifyGuildChannelAsync_TextToAnnouncement_IsRefusedAsInAGuildWithoutNewsAndKeepsTheChannelAndItsMessages()
    {
        // UR-004 § 2 and second run 2.a, 13.a (observed 2026-12-03): a text channel of a guild without NEWS does not become an announcement channel,
        // BASE_TYPE_CHOICES "(0,)", even for {"type":5}. A seeded guild has no feature unless the test gives it one.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lobby = guild.Category("Lobby");
        var general = lobby.TextChannel(
            "general",
            options: new()
            {
                Topic = "hi",
                Nsfw = true,
                Slowmode = 30,
                Position = 4,
            }
        );
        var message = general.Message("hello", discord.Seed.User("alice"));
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildChannelAsync(general.Id, o => o.ChannelType = ChannelType.AnnouncementGuildChannel, cancellationToken: Ct)
        );

        var error = Assert.Single(FieldErrors(exception, "type"));
        Assert.Equal(("BASE_TYPE_CHOICES", "Value must be one of (0,)."), (error.Code, error.Message));
        var text = Assert.IsType<TextGuildChannel>(await rest.GetChannelAsync(general.Id, cancellationToken: Ct));
        Assert.Equal(
            (general.Id, "general", lobby.Id, 4, "hi", true, 30),
            (text.Id, text.Name, text.ParentId, text.Position, text.Topic, text.Nsfw, text.Slowmode)
        );
        Assert.Equal("hello", (await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct)).Content);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyGuildChannelAsync_AnnouncementToText_KeepsTheChannel()
    {
        // The seed is not checked against NEWS: it is the way to get an announcement channel (revision M1-ADR-05G, § 5 of the decision).
        await using var discord = FakeDiscord.Create();
        var news = discord.Seed.Guild("Test").AnnouncementChannel("news", options: new() { Topic = "hi" });
        using var rest = discord.CreateRestClient();
        await rest.ModifyGuildChannelAsync(news.Id, o => o.Slowmode = 5, cancellationToken: Ct);

        var converted = await rest.ModifyGuildChannelAsync(
            news.Id,
            o => o.ChannelType = ChannelType.TextGuildChannel,
            cancellationToken: Ct
        );

        // The slowmode survives the return to text (observed, UR-010, step 1).
        var text = Assert.IsType<TextGuildChannel>(converted);
        Assert.Equal((news.Id, "news", "hi", 5), (text.Id, text.Name, text.Topic, text.Slowmode));
        Assert.IsType<TextGuildChannel>(await rest.GetChannelAsync(news.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    public async Task ModifyGuildChannelAsync_AnnouncementToTextThenBack_IsOneWay()
    {
        // The fake's choice (E18 of the amendment 05C, UR-067) for an announcement channel in a guild without NEWS, a shape only the seed
        // makes: 5 -> 0 is accepted, and the channel that became a text channel does not come back. Before the conversion the list holds
        // both types.
        await using var discord = FakeDiscord.Create();
        var news = discord.Seed.Guild("Test").AnnouncementChannel("news");
        using var rest = discord.CreateRestClient();

        var listed = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildChannelAsync(news.Id, o => o.ChannelType = ChannelType.VoiceGuildChannel, cancellationToken: Ct)
        );
        Assert.Equal("Value must be one of (0, 5).", Assert.Single(FieldErrors(listed, "type")).Message);

        Assert.IsType<TextGuildChannel>(
            await rest.ModifyGuildChannelAsync(news.Id, o => o.ChannelType = ChannelType.TextGuildChannel, cancellationToken: Ct)
        );

        var back = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildChannelAsync(news.Id, o => o.ChannelType = ChannelType.AnnouncementGuildChannel, cancellationToken: Ct)
        );
        Assert.Equal("Value must be one of (0,).", Assert.Single(FieldErrors(back, "type")).Message);
        Assert.IsType<TextGuildChannel>(await rest.GetChannelAsync(news.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyGuildChannelAsync_ConversionWithOtherFields_PublishesOneChannelUpdated()
    {
        await using var discord = FakeDiscord.Create();
        var news = discord.Seed.Guild("Test").AnnouncementChannel("news");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        await rest.ModifyGuildChannelAsync(
            news.Id,
            o =>
            {
                o.ChannelType = ChannelType.TextGuildChannel;
                o.Name = "general";
                o.Topic = "headlines";
            },
            cancellationToken: Ct
        );

        var change = Assert.IsType<ChannelUpdated>(Assert.Single(Drain(subscription).WithoutAuditEntry(AuditLogAction.ChannelUpdate)));
        Assert.Equal((ChannelKind.GuildText, "general", "headlines"), (change.Channel.Kind, change.Channel.Name, change.Channel.Topic));
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    public async Task ModifyGuildChannelAsync_TextToAnnouncementWithSlowmode_IsRefusedAndTheSlowmodeIsNotApplied()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general", options: new() { Slowmode = 10 });
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildChannelAsync(
                general.Id,
                o =>
                {
                    o.ChannelType = ChannelType.AnnouncementGuildChannel;
                    o.Slowmode = 30;
                },
                cancellationToken: Ct
            )
        );

        Assert.Equal("BASE_TYPE_CHOICES", Assert.Single(FieldErrors(exception, "type")).Code);
        Assert.Equal(
            (ChannelKind.GuildText, 10),
            (discord.State.FindChannel(general.Id)!.Kind, discord.State.FindChannel(general.Id)!.RateLimitPerUser)
        );
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyGuildChannelAsync_AnnouncementToTextWithSlowmode_AppliesTheSlowmodeToTheText()
    {
        await using var discord = FakeDiscord.Create();
        var news = discord.Seed.Guild("Test").AnnouncementChannel("news");
        using var rest = discord.CreateRestClient();

        var converted = await rest.ModifyGuildChannelAsync(
            news.Id,
            o =>
            {
                o.ChannelType = ChannelType.TextGuildChannel;
                o.Slowmode = 30;
            },
            cancellationToken: Ct
        );

        Assert.Equal(30, Assert.IsType<TextGuildChannel>(converted).Slowmode);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyGuildChannelAsync_ConversionToTheCurrentType_ChangesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        var news = discord.Seed.Guild("Other").AnnouncementChannel("news");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        await rest.ModifyGuildChannelAsync(general.Id, o => o.ChannelType = ChannelType.TextGuildChannel, cancellationToken: Ct);
        await rest.ModifyGuildChannelAsync(news.Id, o => o.ChannelType = ChannelType.AnnouncementGuildChannel, cancellationToken: Ct);

        // Every accepted PATCH is announced, a change or not (observed, UR-010).
        Assert.Equal(
            [(general.Id, ChannelKind.GuildText), (news.Id, ChannelKind.GuildAnnouncement)],
            Drain(subscription).Cast<ChannelUpdated>().Select(c => (c.Channel.Id, c.Channel.Kind))
        );
    }

    [Theory]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    [InlineData(0, 2)]
    [InlineData(0, 4)]
    [InlineData(0, 13)]
    [InlineData(0, 14)]
    [InlineData(0, 15)]
    [InlineData(0, 16)]
    [InlineData(0, 5)]
    [InlineData(0, 6)] // 6 and 21: in the enumeration and in the list, observed on Discord, 2026-12-06 (UR-004, third run, 7.f and 7.g).
    [InlineData(0, 21)]
    [InlineData(5, 2)]
    [InlineData(5, 15)]
    [InlineData(5, 6)]
    public async Task SendRequest_PatchTypeOfAChannelThatConvertsToAnotherTypeOfTheDocs_Returns50035BaseTypeChoicesAndChangesNothing(
        int from,
        int to
    )
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var channel = discord
            .State.CreateGuildChannel(StateCaller.Fixture, new CreateGuildChannelInput(guild.Id, (ChannelKind)from, "subject"))
            .Value;
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var exception = await RefusedAsync(rest, channel.Id, $$"""{"type":{{to}},"name":"renamed"}""");

        // UR-004 § 2 and second run 2.a, 13.a (observed 2026-12-03): the refusal is BASE_TYPE_CHOICES with what this channel may be, its own type
        // first among them; a text channel of a guild without NEWS lists (0,), {"type":5} included. The seeded guild has no feature, and the fake
        // lists (0, 5) for its announcement channel (the fake's choice, E18). Phase 2 judges it alone: the body is valid, so it is the only error.
        var error = Assert.Single(FieldErrors(exception, "type"));
        var expected = from == 0 ? "(0,)" : "(0, 5)";
        Assert.Equal(("BASE_TYPE_CHOICES", $"Value must be one of {expected}."), (error.Code, error.Message));
        var stored = discord.State.FindChannel(channel.Id)!;
        Assert.Equal(((ChannelKind)from, "subject"), (stored.Kind, stored.Name));
        Assert.Empty(Drain(subscription));
    }

    [Theory]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    [InlineData(2, 0)]
    [InlineData(2, 13)]
    [InlineData(2, 14)]
    [InlineData(2, 6)]
    [InlineData(13, 2)]
    [InlineData(4, 5)]
    [InlineData(4, 0)]
    [InlineData(15, 0)]
    [InlineData(15, 16)]
    [InlineData(16, 15)]
    public async Task SendRequest_PatchAnotherTypeOfAChannelThatNeverConverts_Returns50035ChannelTypeChangeInvalidAndChangesNothing(
        int from,
        int to
    )
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var channel = discord
            .State.CreateGuildChannel(StateCaller.Fixture, new CreateGuildChannelInput(guild.Id, (ChannelKind)from, "subject"))
            .Value;
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var exception = await RefusedAsync(rest, channel.Id, $$"""{"type":{{to}},"name":"renamed"}""");

        // UR-004, second run, 11.b (observed 2026-12-03 for a voice channel) and fourth run (observed 2026-12-27 for a stage channel, a category and a
        // forum; media: extrapolation): whatever the type asked for, CHANNEL_TYPE_CHANGE_INVALID without a final period, alone.
        var error = Assert.Single(FieldErrors(exception, "type"));
        Assert.Equal(("CHANNEL_TYPE_CHANGE_INVALID", "This channel's type cannot be changed"), (error.Code, error.Message));
        var stored = discord.State.FindChannel(channel.Id)!;
        Assert.Equal(((ChannelKind)from, "subject"), (stored.Kind, stored.Name));
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyGuildChannelAsync_TypeOfAVoiceChannelToTheSameType_IsNotAChange()
    {
        await using var discord = FakeDiscord.Create();
        var voice = discord.Seed.Guild("Test").VoiceChannel("lounge");
        using var rest = discord.CreateRestClient();

        var updated = await rest.ModifyGuildChannelAsync(
            voice.Id,
            o =>
            {
                o.ChannelType = ChannelType.VoiceGuildChannel;
                o.Name = "renamed";
            },
            cancellationToken: Ct
        );

        Assert.Equal("renamed", Assert.IsType<VoiceGuildChannel>(updated).Name);
    }

    [Theory]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    [InlineData("99", "99")] // Observed on Discord, 2026-12-03 (UR-004, second run, 7.a and 7.b).
    [InlineData("-1", "-1")] // Observed on Discord, 2026-12-27 (UR-004, fourth run), as 7, 22 and the values that are no integer below.
    [InlineData("7", "7")]
    [InlineData("22", "22")]
    [InlineData("\"99\"", "99")] // Extrapolated.
    [InlineData("[]", "[]")]
    [InlineData("{}", "{}")]
    [InlineData("99.0", "99")]
    [InlineData("1e3", "1000")]
    [InlineData("4294967296", "4294967296")]
    [InlineData("1.5", "1.5")] // Extrapolated, as the rows below.
    [InlineData("0.0", "0")]
    [InlineData("\"4294967296\"", "4294967296")]
    [InlineData("[1]", "[1]")]
    public async Task SendRequest_PatchWithAValueOutsideTheEnumeration_Returns50035EnumTypeCoerceAlone(string type, string shown)
    {
        // Phase 1, ENUM_TYPE_COERCE with the value quoted, alone in the tree: a conversion error cuts the constraints (UR-074), so the empty
        // name is not judged.
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await RefusedAsync(rest, general.Id, $$"""{"name":"","type":{{type}}}""");

        var error = Assert.Single(FieldErrors(exception, "type"));
        Assert.Equal(("ENUM_TYPE_COERCE", $"Value \"{shown}\" is not a valid enum value."), (error.Code, error.Message));
        Assert.False(HasFieldError(exception, "name"));
        Assert.Equal("general", discord.State.FindChannel(general.Id)!.Name);
    }

    [Theory]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    [InlineData("\"x\"", "x")] // Observed on Discord, 2026-12-06 (UR-004, third run, 7.c).
    [InlineData("\"\"", "")] // Observed on Discord, 2026-12-27 (UR-004, fourth run), as "0.0".
    [InlineData("\"0.0\"", "0.0")]
    [InlineData("\"0__0\"", "0__0")] // Extrapolated: underscores only between two digits.
    public async Task SendRequest_PatchWithAStringThatIsNotAnInt32_Returns50035NumberTypeCoerceAlone(string type, string shown)
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await RefusedAsync(rest, general.Id, $$"""{"name":"","type":{{type}}}""");

        var error = Assert.Single(FieldErrors(exception, "type"));
        Assert.Equal(("NUMBER_TYPE_COERCE", $"Value \"{shown}\" is not int32."), (error.Code, error.Message));
        Assert.False(HasFieldError(exception, "name"));
        Assert.Equal("general", discord.State.FindChannel(general.Id)!.Name);
    }

    [Theory]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    [InlineData("1")] // Observed on Discord, 2026-12-06 (UR-004, third run, 7.d and 7.e: 1 and 11).
    [InlineData("11")]
    [InlineData("3")] // Observed on Discord, 2026-12-27 (UR-004, fourth run), as 10 and 12.
    [InlineData("10")]
    [InlineData("12")]
    [InlineData("17")] // Observed to be in the enumeration (fourth run); the list of ten is extrapolated.
    [InlineData("20")]
    [InlineData("true")] // Observed: read as 1.
    public async Task SendRequest_PatchWithATypeOfTheEnumerationOutsideTheList_Returns50035BaseTypeChoicesWithTheTenValues(string type)
    {
        // The list is the one of the schema, checked in phase 1 whatever the channel, not the "what this channel may be" of phase 2.
        // On a voice channel (`lounge`), observed for 1 only (UR-004, fourth run).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var lounge = guild.VoiceChannel("lounge");
        using var rest = discord.CreateRestClient();

        foreach (var channel in new[] { general.Id, lounge.Id })
        {
            var exception = await RefusedAsync(rest, channel, $$"""{"type":{{type}}}""");

            var error = Assert.Single(FieldErrors(exception, "type"));
            Assert.Equal(("BASE_TYPE_CHOICES", "Value must be one of (0, 2, 4, 5, 6, 13, 14, 15, 16, 21)."), (error.Code, error.Message));
        }
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    public async Task SendRequest_PatchWithAnEmptyNameAndATypeOutsideTheList_ReportsBothInOneForm()
    {
        // The list of ten values is a constraint of the schema, gathered with the other constraints (observed, UR-004, fourth run).
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await RefusedAsync(rest, general.Id, """{"name":"","type":1}""");

        Assert.Equal(["BASE_TYPE_BAD_LENGTH", "CHANNEL_NAME_INVALID"], FieldErrors(exception, "name").Select(error => error.Code));
        Assert.Equal("BASE_TYPE_CHOICES", Assert.Single(FieldErrors(exception, "type")).Code);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    public async Task ModifyGuildChannelAsync_TypeOutsideTheEnumerationWithOtherConstraintsBroken_ReportsTheTypeAlone()
    {
        // UR-004, second run, 7.a: the other fields are not reported; a conversion error cuts the constraints (UR-074, observed for 6.j).
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildChannelAsync(
                general.Id,
                o =>
                {
                    o.Name = string.Empty;
                    o.Slowmode = -1;
                    o.ChannelType = (ChannelType)99;
                },
                cancellationToken: Ct
            )
        );

        var type = Assert.Single(FieldErrors(exception, "type"));
        Assert.Equal(("ENUM_TYPE_COERCE", "Value \"99\" is not a valid enum value."), (type.Code, type.Message));
        Assert.False(HasFieldError(exception, "name"));
        Assert.False(HasFieldError(exception, "rate_limit_per_user"));
    }

    [Theory]
    [Parity("PATCH /channels/{channel_id}")]
    [InlineData("0")]
    [InlineData("00")] // Observed on Discord, 2026-12-03 (UR-004, second run).
    [InlineData("+0")] // Observed on Discord, 2026-12-06 (UR-004, third run, 7.j and 7.k): the string is read tolerantly.
    [InlineData(" 0")]
    [InlineData(" 0 ")] // Observed on Discord, 2026-12-27 (UR-004, fourth run), as "-0" and "0_0".
    [InlineData("-0")]
    [InlineData("0_0")]
    public async Task SendRequest_PatchWithAStringTypeOfTheEnumeration_IsAcceptedLikeTheNumber(string text)
    {
        // "0" is the type of a text channel: a change of nothing.
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        using var json = await PatchAsync(rest, general.Id, $$"""{"type":"{{text}}","name":"renamed"}""");

        Assert.Equal(("renamed", 0), (json.RootElement.GetProperty("name").GetString(), json.RootElement.GetProperty("type").GetInt32()));
    }

    [Theory]
    [Parity("PATCH /channels/{channel_id}")]
    [InlineData("null")]
    [InlineData("0")]
    public async Task SendRequest_PatchWithANullOrCurrentType_ChangesNothing(string type)
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        using var json = await PatchAsync(rest, general.Id, $$"""{"type":{{type}}}""");

        Assert.Equal(0, json.RootElement.GetProperty("type").GetInt32());
        Assert.IsType<ChannelUpdated>(Assert.Single(Drain(subscription)));
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    public async Task ModifyGuildChannelAsync_TypeOutsideTheEnumeration_DoesNotConsumeAnInterceptedEffect()
    {
        // A request refused in phase 1 is not one the handler would have received: the rule waits for the next eligible attempt.
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        using var rule = discord.Rest.Intercept("PATCH /channels/{channel_id}", RestEffect.Error(HttpStatusCode.BadGateway));

        var refused = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildChannelAsync(general.Id, o => o.ChannelType = (ChannelType)99, cancellationToken: Ct)
        );
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        var intercepted = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildChannelAsync(general.Id, o => o.Name = "renamed", cancellationToken: Ct)
        );
        Assert.Equal(HttpStatusCode.BadGateway, intercepted.StatusCode);
    }

    [Theory]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    [InlineData(ChannelType.VoiceGuildChannel)]
    [InlineData(ChannelType.AnnouncementGuildChannel)]
    public async Task ModifyGuildChannelAsync_FormErrorsAndARefusedType_ReportOnlyTheFormInPhaseOne(ChannelType refusedType)
    {
        // Observed on Discord, 2026-12-03 (UR-004 § 5): {"name":"","rate_limit_per_user":-1,"type":2} on a text channel gives one 50035 with
        // name (two codes) and rate_limit_per_user, and no type: the type is judged in phase 2, only once the form is valid.
        // The same for type 5 (UR-004 second run 2.a/13.a, UR-065): the refusal of 0 -> 5 in a guild without NEWS is a phase 2 refusal too.
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildChannelAsync(
                general.Id,
                o =>
                {
                    o.Name = string.Empty;
                    o.Slowmode = -1;
                    o.ChannelType = refusedType;
                },
                cancellationToken: Ct
            )
        );

        Assert.Equal(["BASE_TYPE_BAD_LENGTH", "CHANNEL_NAME_INVALID"], FieldErrors(exception, "name").Select(error => error.Code));
        Assert.Equal(["NUMBER_TYPE_MIN"], FieldErrors(exception, "rate_limit_per_user").Select(error => error.Code));
        Assert.False(HasFieldError(exception, "type"));
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    public async Task ModifyGuildChannelAsync_ValidFormAfterTheRefusedType_IsAcceptedOnceTheTypeIsRemoved()
    {
        // The same request, with a valid form and without the type, goes through: the type was the only reason of the refusal in phase 2.
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildChannelAsync(
                general.Id,
                o =>
                {
                    o.Slowmode = 5;
                    o.ChannelType = ChannelType.VoiceGuildChannel;
                },
                cancellationToken: Ct
            )
        );
        Assert.Equal("BASE_TYPE_CHOICES", Assert.Single(FieldErrors(exception, "type")).Code);
        Assert.False(HasFieldError(exception, "rate_limit_per_user"));

        var updated = await rest.ModifyGuildChannelAsync(general.Id, o => o.Slowmode = 5, cancellationToken: Ct);

        Assert.Equal(5, Assert.IsType<TextGuildChannel>(updated).Slowmode);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    public async Task ModifyGuildChannelAsync_TypeAndUnknownParent_ReportsTheTypeAlone()
    {
        // UR-004 § 2 and ADR 0005 § 3: one refusal of phase 2, in the order of the operation (type first, then parent_id).
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildChannelAsync(
                general.Id,
                o =>
                {
                    o.ChannelType = ChannelType.VoiceGuildChannel;
                    o.ParentId = 999;
                },
                cancellationToken: Ct
            )
        );

        Assert.Equal("BASE_TYPE_CHOICES", Assert.Single(FieldErrors(exception, "type")).Code);
        Assert.False(HasFieldError(exception, "parent_id"));
    }

    // ---- topic ----

    [Theory]
    [Parity("PATCH /channels/{channel_id}")]
    [InlineData("text", 1024)]
    [InlineData("announcement", 1024)]
    [InlineData("forum", 4096)]
    public async Task SendRequest_PatchWithATopicAtTheBoundOfTheType_IsAccepted(string family, int length)
    {
        await using var discord = FakeDiscord.Create();
        var channelId = SeedFamily(discord, family);
        using var rest = discord.CreateRestClient();

        using var json = await PatchAsync(rest, channelId, $$"""{"topic":"{{new string('t', length)}}"}""");

        Assert.Equal(length, json.RootElement.GetProperty("topic").GetString()!.Length);
    }

    [Theory]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    [InlineData("text", 1025, "Must be 1024 or fewer in length.")]
    [InlineData("announcement", 1025, "Must be 1024 or fewer in length.")]
    [InlineData("voice", 1025, "Must be 1024 or fewer in length.")]
    [InlineData("forum", 4097, "Must be 4096 or fewer in length.")]
    public async Task SendRequest_PatchWithATopicAboveTheBoundOfTheType_Returns50035AndChangesNothing(
        string family,
        int length,
        string message
    )
    {
        // Observed on a text channel (UR-010); the voice channel and the 4096 of a forum are extrapolated.
        await using var discord = FakeDiscord.Create();
        var channelId = SeedFamily(discord, family);
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var exception = await RefusedAsync(rest, channelId, $$"""{"topic":"{{new string('t', length)}}","name":"renamed"}""");

        var error = Assert.Single(FieldErrors(exception, "topic"));
        Assert.Equal(("BASE_TYPE_MAX_LENGTH", message), (error.Code, error.Message));
        Assert.NotEqual("renamed", discord.State.FindChannel(channelId)!.Name);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    public async Task SendRequest_PatchWithATopicOnAVoiceChannel_Returns50035TopicInvalid()
    {
        // Observed on Discord, 2026-12-10, with one value (UR-010, step 6): that every text is refused is a hypothesis.
        await using var discord = FakeDiscord.Create();
        var voice = discord.Seed.Guild("Test").VoiceChannel("voice");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var exception = await RefusedAsync(rest, voice.Id, """{"topic":"x","name":"renamed"}""");

        var error = Assert.Single(FieldErrors(exception, "topic"));
        Assert.Equal(("CHANNEL_TOPIC_INVALID", "Field contains at least one word that is not allowed."), (error.Code, error.Message));
        Assert.Equal("voice", discord.State.FindChannel(voice.Id)!.Name);
        Assert.Empty(Drain(subscription));
    }

    [Theory]
    [Parity("PATCH /channels/{channel_id}")]
    [InlineData("""{"topic":""}""")]
    [InlineData("""{"topic":null}""")]
    public async Task SendRequest_PatchWithAnEmptyTopicOnAVoiceChannel_IsAccepted(string body)
    {
        await using var discord = FakeDiscord.Create();
        var voice = discord.Seed.Guild("Test").VoiceChannel("voice");
        using var rest = discord.CreateRestClient();

        using var json = await PatchAsync(rest, voice.Id, body);

        Assert.False(json.RootElement.TryGetProperty("topic", out _));
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task SendRequest_PatchConvertingAnAnnouncementToTextWithALongTopic_IsRefusedByTheTypeBound()
    {
        await using var discord = FakeDiscord.Create();
        var news = discord.Seed.Guild("Test").AnnouncementChannel("news");
        using var rest = discord.CreateRestClient();

        var exception = await RefusedAsync(rest, news.Id, $$"""{"type":0,"topic":"{{new string('t', 1025)}}"}""");

        Assert.Equal("BASE_TYPE_MAX_LENGTH", Assert.Single(FieldErrors(exception, "topic")).Code);
        Assert.Equal(ChannelKind.GuildAnnouncement, discord.State.FindChannel(news.Id)!.Kind); // nothing was written, the conversion included
    }

    // ---- voice ----

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyGuildChannelAsync_VoiceSettings_AreAppliedAndReadBack()
    {
        await using var discord = FakeDiscord.Create();
        var voice = discord.Seed.Guild("Test").VoiceChannel("voice");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var updated = await rest.ModifyGuildChannelAsync(
            voice.Id,
            o =>
            {
                o.Bitrate = 96000;
                o.UserLimit = 99;
                o.RtcRegion = "rotterdam";
                o.VideoQualityMode = VideoQualityMode.Full;
                o.Nsfw = true;
                o.Slowmode = 10;
            },
            cancellationToken: Ct
        );

        var read = Assert.IsType<VoiceGuildChannel>(await rest.GetChannelAsync(voice.Id, cancellationToken: Ct));
        Assert.Equal(
            (96000, 99, "rotterdam", VideoQualityMode.Full, true, 10),
            (read.Bitrate, read.UserLimit, read.RtcRegion, read.VideoQualityMode, read.Nsfw, read.Slowmode)
        );
        Assert.Equal(96000, Assert.IsType<VoiceGuildChannel>(updated).Bitrate);
        Assert.IsType<ChannelUpdated>(Assert.Single(Drain(subscription).WithoutAuditEntry(AuditLogAction.ChannelUpdate)));
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task SendRequest_PatchWithANullRtcRegion_ReturnsToAutomatic()
    {
        await using var discord = FakeDiscord.Create();
        var voice = discord.Seed.Guild("Test").VoiceChannel("voice");
        using var rest = discord.CreateRestClient();
        await rest.ModifyGuildChannelAsync(voice.Id, o => o.RtcRegion = "rotterdam", cancellationToken: Ct);

        using var json = await PatchAsync(rest, voice.Id, """{"rtc_region":null}""");

        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("rtc_region").ValueKind);
        Assert.Null(discord.State.FindChannel(voice.Id)!.Voice!.RtcRegion);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyGuildChannelAsync_StageSettings_AcceptTheStageBounds()
    {
        await using var discord = FakeDiscord.Create();
        var stage = discord.Seed.Guild("Test").StageChannel("stage");
        using var rest = discord.CreateRestClient();

        var updated = await rest.ModifyGuildChannelAsync(
            stage.Id,
            o =>
            {
                o.Bitrate = 64000;
                o.UserLimit = 10000;
            },
            cancellationToken: Ct
        );

        var read = Assert.IsType<StageGuildChannel>(updated);
        Assert.Equal((64000, 10000), (read.Bitrate, read.UserLimit));
    }

    [Theory]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    [InlineData("voice", 96001, "int32 value should be less than or equal to 96000.")]
    [InlineData("stage", 64001, "int32 value should be less than or equal to 64000.")]
    public async Task ModifyGuildChannelAsync_BitrateAboveTheTypeMaximum_Returns50035AndChangesNothing(
        string family,
        int bitrate,
        string message
    )
    {
        // Observed on a voice channel, 2026-12-10 (UR-010, step 3); the stage channel is extrapolated.
        await using var discord = FakeDiscord.Create();
        var channelId = SeedFamily(discord, family);
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildChannelAsync(
                channelId,
                o =>
                {
                    o.Bitrate = bitrate;
                    o.Name = "renamed";
                },
                cancellationToken: Ct
            )
        );

        var error = Assert.Single(FieldErrors(exception, "bitrate"));
        Assert.Equal(("NUMBER_TYPE_MAX", message), (error.Code, error.Message));
        Assert.NotEqual("renamed", discord.State.FindChannel(channelId)!.Name);
        Assert.Empty(Drain(subscription));
    }

    [Theory]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    [InlineData("voice", 100, 99)]
    [InlineData("stage", 10001, 10000)]
    public async Task ModifyGuildChannelAsync_UserLimitAboveTheTypeMaximum_Returns50035AndChangesNothing(
        string family,
        int limit,
        int maximum
    )
    {
        await using var discord = FakeDiscord.Create();
        var channelId = SeedFamily(discord, family);
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildChannelAsync(channelId, o => o.UserLimit = limit, cancellationToken: Ct)
        );

        var error = Assert.Single(FieldErrors(exception, "user_limit"));
        Assert.Equal(("NUMBER_TYPE_MAX", $"int value should be less than or equal to {maximum}."), (error.Code, error.Message));
        Assert.Equal(0, discord.State.FindChannel(channelId)!.Voice!.UserLimit);
        Assert.Empty(Drain(subscription));
    }

    [Theory]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    [InlineData("""{"bitrate":7999}""", "bitrate", "NUMBER_TYPE_MIN", "int value should be greater than or equal to 8000.")]
    [InlineData("""{"user_limit":-1}""", "user_limit", "NUMBER_TYPE_MIN", "int value should be greater than or equal to 0.")]
    [InlineData("""{"bitrate":"abc"}""", "bitrate", "NUMBER_TYPE_COERCE", "Value \"abc\" is not int.")]
    [InlineData("""{"rtc_region":5}""", "rtc_region", "BASE_TYPE_BAD_TYPE", "Value must be of type string.")]
    [InlineData("""{"video_quality_mode":99}""", "video_quality_mode", "ENUM_TYPE_COERCE", "Value \"99\" is not a valid enum value.")] // Observed on Discord, 2026-12-06 (UR-004, third run, 11.f).
    [InlineData("""{"video_quality_mode":"x"}""", "video_quality_mode", "NUMBER_TYPE_COERCE", "Value \"x\" is not int32.")] // Observed on Discord, 2026-12-27.
    [InlineData( // Observed on Discord for 99 on the three fields below, 2026-12-27 (UR-004, fourth run).
        """{"default_auto_archive_duration":99}""",
        "default_auto_archive_duration",
        "ENUM_TYPE_COERCE",
        "Value \"99\" is not a valid enum value."
    )]
    [InlineData(
        """{"default_thread_rate_limit_per_user":21601}""",
        "default_thread_rate_limit_per_user",
        "NUMBER_TYPE_MAX",
        "int value should be less than or equal to 21600."
    )]
    [InlineData("""{"default_sort_order":99}""", "default_sort_order", "ENUM_TYPE_COERCE", "Value \"99\" is not a valid enum value.")]
    [InlineData("""{"default_forum_layout":99}""", "default_forum_layout", "ENUM_TYPE_COERCE", "Value \"99\" is not a valid enum value.")]
    public async Task SendRequest_PatchWithAnInvalidTypedField_Returns50035OnAnyChannelType(
        string body,
        string field,
        string code,
        string message
    )
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await RefusedAsync(rest, general.Id, body);

        var error = Assert.Single(FieldErrors(exception, field));
        Assert.Equal((code, message), (error.Code, error.Message));
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task SendRequest_PatchWithVoiceFieldsOnATextChannel_IsAcceptedAndIgnored()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        // Even a value above any voice maximum: the text channel has no use for the field (UR-010).
        using var json = await PatchAsync(
            rest,
            general.Id,
            """{"bitrate":999999,"user_limit":500,"rtc_region":"x","video_quality_mode":2}"""
        );

        Assert.False(json.RootElement.TryGetProperty("bitrate", out _));
        Assert.Null(discord.State.FindChannel(general.Id)!.Voice);
        Assert.IsType<ChannelUpdated>(Assert.Single(Drain(subscription)));
    }

    // ---- thread defaults ----

    [Theory]
    [Parity("PATCH /channels/{channel_id}")]
    [InlineData("text")]
    [InlineData("announcement")]
    [InlineData("forum")]
    public async Task ModifyGuildChannelAsync_ThreadDefaults_AreAppliedAndReadBack(string family)
    {
        await using var discord = FakeDiscord.Create();
        var channelId = SeedFamily(discord, family);
        using var rest = discord.CreateRestClient();

        await rest.ModifyGuildChannelAsync(
            channelId,
            o =>
            {
                o.DefaultAutoArchiveDuration = ThreadArchiveDuration.OneDay;
                o.DefaultThreadSlowmode = 30;
            },
            cancellationToken: Ct
        );

        using var json = await GetAsync(rest, channelId);
        Assert.Equal(
            (1440, 30),
            (
                json.RootElement.GetProperty("default_auto_archive_duration").GetInt32(),
                json.RootElement.GetProperty("default_thread_rate_limit_per_user").GetInt32()
            )
        );
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task SendRequest_PatchWithThreadDefaultsOnAVoiceChannel_IsIgnored()
    {
        await using var discord = FakeDiscord.Create();
        var voice = discord.Seed.Guild("Test").VoiceChannel("voice");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        using var json = await PatchAsync(
            rest,
            voice.Id,
            """{"default_auto_archive_duration":1440,"default_thread_rate_limit_per_user":30}"""
        );

        Assert.False(json.RootElement.TryGetProperty("default_auto_archive_duration", out _));
        Assert.IsType<ChannelUpdated>(Assert.Single(Drain(subscription)));
    }

    // ---- forum ----

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyGuildChannelAsync_ForumSettings_AreAppliedAndReadBack()
    {
        await using var discord = FakeDiscord.Create();
        var forum = discord.Seed.Guild("Test").ForumChannel("ideas");
        using var rest = discord.CreateRestClient();

        await rest.ModifyGuildChannelAsync(
            forum.Id,
            o =>
            {
                o.DefaultSortOrder = SortOrderType.CreationDate;
                o.DefaultForumLayout = ForumLayoutType.GalleryView;
                o.Topic = "Post your ideas";
                o.Slowmode = 60;
            },
            cancellationToken: Ct
        );

        var read = Assert.IsType<ForumGuildChannel>(await rest.GetChannelAsync(forum.Id, cancellationToken: Ct));
        Assert.Equal(
            (SortOrderType.CreationDate, ForumLayoutType.GalleryView, "Post your ideas", 60),
            (read.DefaultSortOrder, read.DefaultForumLayout, read.Topic, read.Slowmode)
        );
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task SendRequest_PatchWithANullDefaultSortOrder_ClearsIt()
    {
        await using var discord = FakeDiscord.Create();
        var forum = discord.Seed.Guild("Test").ForumChannel("ideas");
        using var rest = discord.CreateRestClient();
        await rest.ModifyGuildChannelAsync(forum.Id, o => o.DefaultSortOrder = SortOrderType.CreationDate, cancellationToken: Ct);

        using var json = await PatchAsync(rest, forum.Id, """{"default_sort_order":null}""");

        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("default_sort_order").ValueKind);
        Assert.Null(discord.State.FindChannel(forum.Id)!.Forum!.DefaultSortOrder);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task SendRequest_PatchWithAForumLayoutOnAMediaChannel_IsIgnored()
    {
        // default_forum_layout is for GUILD_FORUM only (channel.mdx); a media channel has no such field.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var media = discord
            .State.CreateGuildChannel(StateCaller.Fixture, new CreateGuildChannelInput(guild.Id, ChannelKind.GuildMedia, "gallery"))
            .Value;
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        using var json = await PatchAsync(rest, media.Id, """{"default_forum_layout":2}""");

        Assert.False(json.RootElement.TryGetProperty("default_forum_layout", out _));
        Assert.Equal(0, discord.State.FindChannel(media.Id)!.Forum!.DefaultForumLayout);
        Assert.IsType<ChannelUpdated>(Assert.Single(Drain(subscription)));
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task SendRequest_PatchATextChannelWithForumSettings_IsValidatedThenIgnored()
    {
        await using var discord = FakeDiscord.Create();
        var text = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        using var json = await PatchAsync(
            rest,
            text.Id,
            """
            {"available_tags":[{"id":"5","name":"idea","emoji_id":"9"}],"default_reaction_emoji":{"emoji_name":"y"},
             "default_tag_setting":"match_all","flags":16}
            """
        );

        Assert.False(json.RootElement.TryGetProperty("available_tags", out _));
        Assert.Equal(0, json.RootElement.GetProperty("flags").GetInt32());
        Assert.IsType<ChannelUpdated>(Assert.Single(Drain(subscription)));
    }

    [Theory]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    [InlineData("""{"available_tags":[{"emoji_name":"x"}]}""", "available_tags.0.name", "BASE_TYPE_REQUIRED")]
    [InlineData("""{"available_tags":[{"name":"%LONG%"}]}""", "available_tags.0.name", "BASE_TYPE_BAD_LENGTH")]
    [InlineData("""{"available_tags":[{"name":"a","emoji_id":"9","emoji_name":"x"}]}""", "available_tags.0", "FORUM_EMOJI_EXCLUSIVE")]
    [InlineData("""{"default_reaction_emoji":{}}""", "default_reaction_emoji", "FORUM_EMOJI_EXCLUSIVE")]
    [InlineData("""{"default_reaction_emoji":{"emoji_id":"9","emoji_name":"x"}}""", "default_reaction_emoji", "FORUM_EMOJI_EXCLUSIVE")]
    [InlineData("""{"available_tags":[5]}""", "available_tags.0", "MODEL_TYPE_CONVERT")]
    [InlineData("""{"available_tags":"x"}""", "available_tags", "BASE_TYPE_BAD_TYPE")]
    [InlineData("""{"available_tags":[{"name":"a","emoji_id":"abc"}]}""", "available_tags.0.emoji_id", "NUMBER_TYPE_COERCE")]
    [InlineData("""{"default_reaction_emoji":{"emoji_id":"abc"}}""", "default_reaction_emoji.emoji_id", "NUMBER_TYPE_COERCE")]
    [InlineData("""{"default_reaction_emoji":5}""", "default_reaction_emoji", "MODEL_TYPE_CONVERT")]
    [InlineData("""{"default_tag_setting":"all"}""", "default_tag_setting", "ENUM_TYPE_COERCE")] // Observed, UR-010.
    [InlineData("""{"flags":"x"}""", "flags", "NUMBER_TYPE_COERCE")]
    public async Task SendRequest_PatchWithAnInvalidTagFlagOrEmoji_Returns50035(string body, string path, string code)
    {
        await using var discord = FakeDiscord.Create();
        var forum = discord.Seed.Guild("Test").ForumChannel("ideas");
        using var rest = discord.CreateRestClient();

        var exception = await RefusedAsync(rest, forum.Id, body.Replace("%LONG%", new string('n', 21), StringComparison.Ordinal));

        Assert.Equal(code, Assert.Single(FieldErrors(exception, path.Split('.'))).Code);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    public async Task SendRequest_PatchWithMoreThanTwentyTags_Returns50035MaxLength()
    {
        await using var discord = FakeDiscord.Create();
        var forum = discord.Seed.Guild("Test").ForumChannel("ideas");
        using var rest = discord.CreateRestClient();
        var tags = string.Join(",", Enumerable.Range(0, 21).Select(i => $$"""{"name":"t{{i}}"}"""));

        var exception = await RefusedAsync(rest, forum.Id, $$"""{"available_tags":[{{tags}}]}""");

        var error = Assert.Single(FieldErrors(exception, "available_tags"));
        Assert.Equal(("BASE_TYPE_MAX_LENGTH", "Must be 20 or fewer in length."), (error.Code, error.Message));
    }

    private static ulong SeedFamily(FakeDiscord discord, string family)
    {
        var guild = discord.Seed.Guild($"g-{family}");
        return family switch
        {
            "text" => guild.TextChannel("subject").Id,
            "announcement" => guild.AnnouncementChannel("subject").Id,
            "voice" => guild.VoiceChannel("subject").Id,
            "stage" => guild.StageChannel("subject").Id,
            "forum" => guild.ForumChannel("subject").Id,
            _ => throw new ArgumentOutOfRangeException(nameof(family), family, null),
        };
    }
}
