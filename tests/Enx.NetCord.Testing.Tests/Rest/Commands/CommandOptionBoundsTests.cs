using System.Text;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Commands;

/// <summary>
/// Option bounds that contradict themselves and channel types Discord does not know (M2-07B): <c>min_value</c> above <c>max_value</c>,
/// <c>min_length</c> above <c>max_length</c>, a <c>channel_types</c> entry outside the channel types. All are <c>50035</c> at the option's path;
/// the field codes of the first two are hypotheses (<c>docs/parity/errors.md</c>).
/// </summary>
public sealed class CommandOptionBoundsTests
{
    private const string CreateRoute = "POST /applications/{application_id}/commands";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // `optionJson` is the whole JSON object of one option.
    private static async Task<RestException> SendCreateFailsAsync(FakeDiscord discord, string optionJson)
    {
        using var rest = discord.CreateRestClient();
        return await Assert.ThrowsAsync<RestException>(async () =>
            await rest.SendRequestAsync(
                HttpMethod.Post,
                new StringContent(
                    "{\"name\":\"greet\",\"description\":\"d\",\"options\":[" + optionJson + "]}",
                    Encoding.UTF8,
                    "application/json"
                ),
                $"/applications/{discord.ApplicationId}/commands",
                cancellationToken: Ct
            )
        );
    }

    [Theory]
    [Parity(CreateRoute)]
    [Parity("50035")]
    [InlineData(ApplicationCommandOptionType.Integer, 10, 5)]
    [InlineData(ApplicationCommandOptionType.Integer, 1, 0)]
    [InlineData(ApplicationCommandOptionType.Double, 2.5, 1.5)]
    public async Task CreateGlobalApplicationCommandAsync_MinValueAboveMaxValue_Returns50035OnMaxValue(
        ApplicationCommandOptionType type,
        double min,
        double max
    )
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGlobalApplicationCommandAsync(
                discord.ApplicationId,
                new SlashCommandProperties("greet", "d")
                {
                    Options = [new ApplicationCommandOptionProperties(type, "n", "d") { MinValue = min, MaxValue = max }],
                },
                cancellationToken: Ct
            )
        );

        var error = Assert.Single(FieldErrors(exception, "options", "0", "max_value"));
        Assert.Equal("NUMBER_TYPE_MIN", error.Code);
        Assert.Empty(await rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId, cancellationToken: Ct));
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("50035")]
    public async Task CreateGlobalApplicationCommandAsync_LargeIntegerBounds_WritesTheBoundWithoutAnExponent()
    {
        await using var discord = FakeDiscord.Create();

        var exception = await SendCreateFailsAsync(
            discord,
            """{"type":4,"name":"n","description":"d","min_value":2000000000000000,"max_value":1000000000000000}"""
        );

        var error = Assert.Single(FieldErrors(exception, "options", "0", "max_value"));
        Assert.Equal("int value should be greater than or equal to 2000000000000000.", error.Message);
    }

    [Theory]
    [Parity(CreateRoute)]
    [InlineData(ApplicationCommandOptionType.Integer, 5, 5)]
    [InlineData(ApplicationCommandOptionType.Integer, -3, 7)]
    [InlineData(ApplicationCommandOptionType.Double, 0.5, 0.5)]
    public async Task CreateGlobalApplicationCommandAsync_MinValueNotAboveMaxValue_IsAccepted(
        ApplicationCommandOptionType type,
        double min,
        double max
    )
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var created = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("greet", "d")
            {
                Options = [new ApplicationCommandOptionProperties(type, "n", "d") { MinValue = min, MaxValue = max }],
            },
            cancellationToken: Ct
        );

        Assert.Equal((min, max), (created.Options[0].MinValue, created.Options[0].MaxValue));
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("50035")]
    public async Task CreateGlobalApplicationCommandAsync_OnlyOneBoundSent_IsNotCompared()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var created = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("greet", "d")
            {
                Options =
                [
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.Integer, "low", "d") { MinValue = 100 },
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.Integer, "high", "d") { MaxValue = -100 },
                ],
            },
            cancellationToken: Ct
        );

        Assert.Equal([100.0, null], [created.Options[0].MinValue, created.Options[0].MaxValue]);
        Assert.Equal([null, -100.0], [created.Options[1].MinValue, created.Options[1].MaxValue]);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("50035")]
    public async Task CreateGlobalApplicationCommandAsync_MinLengthAboveMaxLength_Returns50035OnMaxLength()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGlobalApplicationCommandAsync(
                discord.ApplicationId,
                new SlashCommandProperties("greet", "d")
                {
                    Options =
                    [
                        new ApplicationCommandOptionProperties(ApplicationCommandOptionType.String, "s", "d")
                        {
                            MinLength = 10,
                            MaxLength = 5,
                        },
                    ],
                },
                cancellationToken: Ct
            )
        );

        Assert.Equal("NUMBER_TYPE_MIN", Assert.Single(FieldErrors(exception, "options", "0", "max_length")).Code);
    }

    [Fact]
    [Parity(CreateRoute)]
    public async Task CreateGlobalApplicationCommandAsync_MinLengthEqualToMaxLength_IsAccepted()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var created = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("greet", "d")
            {
                Options =
                [
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.String, "s", "d") { MinLength = 5, MaxLength = 5 },
                ],
            },
            cancellationToken: Ct
        );

        Assert.Equal((5, 5), (created.Options[0].MinLength, created.Options[0].MaxLength));
    }

    [Fact]
    [Parity("PUT /applications/{application_id}/guilds/{guild_id}/commands")]
    [Parity("50035")]
    public async Task BulkOverwriteGuildApplicationCommandsAsync_BoundsThatContradictEachOther_Returns50035AtTheEntryAndOptionPath()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.BulkOverwriteGuildApplicationCommandsAsync(
                discord.ApplicationId,
                guild.Id,
                [
                    new SlashCommandProperties("fine", "d"),
                    new SlashCommandProperties("broken", "d")
                    {
                        Options =
                        [
                            new ApplicationCommandOptionProperties(ApplicationCommandOptionType.Integer, "n", "d")
                            {
                                MinValue = 3,
                                MaxValue = 2,
                            },
                        ],
                    },
                ],
                cancellationToken: Ct
            )
        );

        Assert.Equal("NUMBER_TYPE_MIN", Assert.Single(FieldErrors(exception, "1", "options", "0", "max_value")).Code);
    }

    [Fact]
    [Parity("PATCH /applications/{application_id}/commands/{command_id}")]
    [Parity("50035")]
    public async Task ModifyGlobalApplicationCommandAsync_OptionsWithContradictoryBounds_Returns50035AndKeepsTheCommand()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("greet", "d"),
            cancellationToken: Ct
        );

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGlobalApplicationCommandAsync(
                discord.ApplicationId,
                created.Id,
                options =>
                    options.Options = [
                        new ApplicationCommandOptionProperties(ApplicationCommandOptionType.Integer, "n", "d")
                        {
                            MinValue = 3,
                            MaxValue = 2,
                        },
                    ],
                cancellationToken: Ct
            )
        );

        Assert.Equal("NUMBER_TYPE_MIN", Assert.Single(FieldErrors(exception, "options", "0", "max_value")).Code);
        Assert.Empty((await rest.GetGlobalApplicationCommandAsync(discord.ApplicationId, created.Id, cancellationToken: Ct)).Options);
    }

    [Fact]
    [Parity(CreateRoute)]
    public async Task CreateGlobalApplicationCommandAsync_EveryKnownChannelType_IsAcceptedAndReadBack()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        ChannelType[] types =
        [
            ChannelType.TextGuildChannel,
            ChannelType.DMChannel,
            ChannelType.VoiceGuildChannel,
            ChannelType.GroupDMChannel,
            ChannelType.CategoryChannel,
            ChannelType.AnnouncementGuildChannel,
            ChannelType.AnnouncementGuildThread,
            ChannelType.PublicGuildThread,
            ChannelType.PrivateGuildThread,
            ChannelType.StageGuildChannel,
            ChannelType.DirectoryGuildChannel,
            ChannelType.ForumGuildChannel,
            ChannelType.MediaForumGuildChannel,
        ];

        var created = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("greet", "d")
            {
                Options =
                [
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.Channel, "where", "d") { ChannelTypes = types },
                ],
            },
            cancellationToken: Ct
        );

        Assert.Equal(types, created.Options[0].ChannelTypes);
    }

    [Theory]
    [Parity(CreateRoute)]
    [Parity("50035")]
    [InlineData(99)]
    [InlineData(-1)]
    [InlineData(6)]
    [InlineData(21)]
    public async Task CreateGlobalApplicationCommandAsync_UnknownChannelType_Returns50035OnThatEntry(int channelType)
    {
        await using var discord = FakeDiscord.Create();

        var exception = await SendCreateFailsAsync(
            discord,
            "{\"type\":7,\"name\":\"where\",\"description\":\"d\",\"channel_types\":[" + channelType + "]}"
        );

        var error = Assert.Single(FieldErrors(exception, "options", "0", "channel_types", "0"));
        Assert.Equal("BASE_TYPE_CHOICES", error.Code);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("50035")]
    public async Task CreateGlobalApplicationCommandAsync_RepeatedChannelType_Returns50035OnChannelTypes()
    {
        await using var discord = FakeDiscord.Create();

        var exception = await SendCreateFailsAsync(discord, """{"type":7,"name":"where","description":"d","channel_types":[0,0]}""");

        Assert.Equal("BASE_TYPE_ARRAY_UNIQUE", Assert.Single(FieldErrors(exception, "options", "0", "channel_types")).Code);
    }

    [Fact]
    [Parity("PUT /applications/{application_id}/commands")]
    [Parity("50035")]
    public async Task BulkOverwriteGlobalApplicationCommandsAsync_UnknownChannelType_Returns50035AtTheEntryOptionAndIndex()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(async () =>
            await rest.SendRequestAsync(
                HttpMethod.Put,
                new StringContent(
                    """[{"name":"greet","description":"d","options":[{"type":7,"name":"where","description":"d","channel_types":[0,42]}]}]""",
                    Encoding.UTF8,
                    "application/json"
                ),
                $"/applications/{discord.ApplicationId}/commands",
                cancellationToken: Ct
            )
        );

        Assert.Equal("BASE_TYPE_CHOICES", Assert.Single(FieldErrors(exception, "0", "options", "0", "channel_types", "1")).Code);
    }
}
