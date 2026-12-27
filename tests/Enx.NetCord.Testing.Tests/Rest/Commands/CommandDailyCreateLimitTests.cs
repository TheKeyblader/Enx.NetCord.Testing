using System.Net;
using Enx.NetCord.Testing.Rest;
using Enx.NetCord.Testing.State;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Commands;

/// <summary>
/// The 200 command creates per day of a scope (M2-07B, <c>application-commands.mdx</c>, "Registering a Command"; <c>30034</c>). Only a create counts:
/// an edit, an unchanged command of a <c>PUT</c> and a delete do not. The window (a sliding 24 hours on the fake's clock) and the status 400 are
/// hypotheses, as is the scope (global, then each guild).
/// </summary>
public sealed class CommandDailyCreateLimitTests
{
    private const string CreateRoute = "POST /applications/{application_id}/commands";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FakeDiscord CreateWithClock(out FakeTimeProvider clock)
    {
        clock = new FakeTimeProvider(VirtualTimeProvider.DefaultNow);
        return FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
    }

    // Creates and deletes a command `count` times: each round is one create, and the scope holds none afterwards.
    private static async Task ChurnGlobalAsync(RestClient rest, FakeDiscord discord, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var created = await rest.CreateGlobalApplicationCommandAsync(
                discord.ApplicationId,
                new SlashCommandProperties("churn", "d"),
                cancellationToken: Ct
            );
            await rest.DeleteGlobalApplicationCommandAsync(discord.ApplicationId, created.Id, cancellationToken: Ct);
        }
    }

    private static async Task ChurnGuildAsync(RestClient rest, FakeDiscord discord, ulong guildId, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var created = await rest.CreateGuildApplicationCommandAsync(
                discord.ApplicationId,
                guildId,
                new SlashCommandProperties("churn", "d"),
                cancellationToken: Ct
            );
            await rest.DeleteGuildApplicationCommandAsync(discord.ApplicationId, guildId, created.Id, cancellationToken: Ct);
        }
    }

    private static void AssertDailyLimit(RestException exception)
    {
        Assert.Equal((HttpStatusCode.BadRequest, 30034), (exception.StatusCode, exception.Error!.Code));
        Assert.Equal("Maximum number of daily application command creates has been reached (200)", exception.Error.Message);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("30034")]
    public async Task CreateGlobalApplicationCommandAsync_TwoHundredAndFirstCreateOfTheDay_Returns30034AndCreatesNothing()
    {
        await using var discord = CreateWithClock(out _);
        using var rest = discord.CreateRestClient();
        await ChurnGlobalAsync(rest, discord, 200);

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGlobalApplicationCommandAsync(
                discord.ApplicationId,
                new SlashCommandProperties("one-more", "d"),
                cancellationToken: Ct
            )
        );

        AssertDailyLimit(exception);
        Assert.Empty(await rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId, cancellationToken: Ct));
    }

    [Fact]
    [Parity(CreateRoute)]
    public async Task CreateGlobalApplicationCommandAsync_TwoHundredCreatesOfTheDay_AreAllAccepted()
    {
        await using var discord = CreateWithClock(out _);
        using var rest = discord.CreateRestClient();

        await ChurnGlobalAsync(rest, discord, 199);
        var last = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("last", "d"),
            cancellationToken: Ct
        );

        Assert.Equal(HttpStatusCode.Created, discord.Recorded.Requests[^1].StatusCode);
        Assert.Equal("last", last.Name);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("30034")]
    public async Task CreateGlobalApplicationCommandAsync_EditOfAnExistingCommandOnceTheLimitIsReached_IsStillAccepted()
    {
        await using var discord = CreateWithClock(out _);
        using var rest = discord.CreateRestClient();
        await ChurnGlobalAsync(rest, discord, 199);
        await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("kept", "v1"),
            cancellationToken: Ct
        );

        var edited = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("kept", "v2"),
            cancellationToken: Ct
        );

        Assert.Equal(HttpStatusCode.OK, discord.Recorded.Requests[^1].StatusCode);
        Assert.Equal("v2", edited.Description);
        AssertDailyLimit(
            await Assert.ThrowsAsync<RestException>(() =>
                rest.CreateGlobalApplicationCommandAsync(
                    discord.ApplicationId,
                    new SlashCommandProperties("new", "d"),
                    cancellationToken: Ct
                )
            )
        );
    }

    [Fact]
    [Parity(CreateRoute)]
    public async Task CreateGlobalApplicationCommandAsync_ThreeHundredEditsAndUnchangedCommands_DoNotCountAsCreates()
    {
        await using var discord = CreateWithClock(out _);
        using var rest = discord.CreateRestClient();

        for (var i = 0; i < 300; i++)
        {
            await rest.CreateGlobalApplicationCommandAsync(
                discord.ApplicationId,
                new SlashCommandProperties("same", $"version {i % 7}"),
                cancellationToken: Ct
            );
        }

        // One create (the first); the 199 others of the day are still free.
        await ChurnGlobalAsync(rest, discord, 199);
        AssertDailyLimit(
            await Assert.ThrowsAsync<RestException>(() =>
                rest.CreateGlobalApplicationCommandAsync(
                    discord.ApplicationId,
                    new SlashCommandProperties("over", "d"),
                    cancellationToken: Ct
                )
            )
        );
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("30034")]
    public async Task CreateGlobalApplicationCommandAsync_DeleteAfterCreates_DoesNotGiveCreatesBack()
    {
        await using var discord = CreateWithClock(out _);
        using var rest = discord.CreateRestClient();
        await ChurnGlobalAsync(rest, discord, 200);
        Assert.Empty(await rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId, cancellationToken: Ct));

        AssertDailyLimit(
            await Assert.ThrowsAsync<RestException>(() =>
                rest.CreateGlobalApplicationCommandAsync(
                    discord.ApplicationId,
                    new SlashCommandProperties("again", "d"),
                    cancellationToken: Ct
                )
            )
        );
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("30034")]
    public async Task CreateGlobalApplicationCommandAsync_TwentyFourHoursAfterTheCreates_AcceptsCreatesAgain()
    {
        await using var discord = CreateWithClock(out var clock);
        using var rest = discord.CreateRestClient();
        await ChurnGlobalAsync(rest, discord, 200);

        clock.Advance(TimeSpan.FromHours(24) - TimeSpan.FromSeconds(1));
        AssertDailyLimit(
            await Assert.ThrowsAsync<RestException>(() =>
                rest.CreateGlobalApplicationCommandAsync(
                    discord.ApplicationId,
                    new SlashCommandProperties("early", "d"),
                    cancellationToken: Ct
                )
            )
        );

        clock.Advance(TimeSpan.FromSeconds(1));
        var created = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("later", "d"),
            cancellationToken: Ct
        );

        Assert.Equal("later", created.Name);
    }

    [Fact]
    [Parity(CreateRoute)]
    public async Task CreateGlobalApplicationCommandAsync_CreatesSpreadOverTheDay_FreeTheOldestFirst()
    {
        await using var discord = CreateWithClock(out var clock);
        using var rest = discord.CreateRestClient();
        await ChurnGlobalAsync(rest, discord, 100);
        clock.Advance(TimeSpan.FromHours(12));
        await ChurnGlobalAsync(rest, discord, 100);

        AssertDailyLimit(
            await Assert.ThrowsAsync<RestException>(() =>
                rest.CreateGlobalApplicationCommandAsync(
                    discord.ApplicationId,
                    new SlashCommandProperties("full", "d"),
                    cancellationToken: Ct
                )
            )
        );

        // 12 hours later the first hundred are a day old, the second hundred are not: a hundred creates are free again, not a hundred and one.
        clock.Advance(TimeSpan.FromHours(12));
        await ChurnGlobalAsync(rest, discord, 100);
        AssertDailyLimit(
            await Assert.ThrowsAsync<RestException>(() =>
                rest.CreateGlobalApplicationCommandAsync(
                    discord.ApplicationId,
                    new SlashCommandProperties("full-again", "d"),
                    cancellationToken: Ct
                )
            )
        );
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("30034")]
    public async Task CreateGlobalApplicationCommandAsync_GlobalScopeFull_LeavesTheGuildScopesFree()
    {
        await using var discord = CreateWithClock(out _);
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        await ChurnGlobalAsync(rest, discord, 200);

        var local = await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            new SlashCommandProperties("local", "d"),
            cancellationToken: Ct
        );

        Assert.Equal(guild.Id, local.GuildId);
        AssertDailyLimit(
            await Assert.ThrowsAsync<RestException>(() =>
                rest.CreateGlobalApplicationCommandAsync(
                    discord.ApplicationId,
                    new SlashCommandProperties("global", "d"),
                    cancellationToken: Ct
                )
            )
        );
    }

    [Fact]
    [Parity("POST /applications/{application_id}/guilds/{guild_id}/commands")]
    [Parity("30034")]
    public async Task CreateGuildApplicationCommandAsync_TwoHundredAndFirstCreateInAGuild_Returns30034ForThatGuildOnly()
    {
        await using var discord = CreateWithClock(out _);
        var full = discord.Seed.Guild("Full");
        var other = discord.Seed.Guild("Other");
        using var rest = discord.CreateRestClient();
        await ChurnGuildAsync(rest, discord, full.Id, 200);

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildApplicationCommandAsync(
                discord.ApplicationId,
                full.Id,
                new SlashCommandProperties("one-more", "d"),
                cancellationToken: Ct
            )
        );

        AssertDailyLimit(exception);
        var fine = await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            other.Id,
            new SlashCommandProperties("fine", "d"),
            cancellationToken: Ct
        );
        Assert.Equal(other.Id, fine.GuildId);
        Assert.Empty(await rest.GetGuildApplicationCommandsAsync(discord.ApplicationId, full.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity("PUT /applications/{application_id}/commands")]
    [Parity("30034")]
    public async Task BulkOverwriteGlobalApplicationCommandsAsync_NewCommandsThatCrossTheLimit_Returns30034AndWritesNothing()
    {
        await using var discord = CreateWithClock(out _);
        using var rest = discord.CreateRestClient();
        await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("existing", "d"),
            cancellationToken: Ct
        );
        await ChurnGlobalAsync(rest, discord, 194);

        // 195 creates so far: five more fit, six do not.
        var six = Enumerable
            .Range(0, 6)
            .Select(i => (ApplicationCommandProperties)new SlashCommandProperties($"new{i}", "d"))
            .Prepend(new SlashCommandProperties("existing", "d"))
            .ToArray();
        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.BulkOverwriteGlobalApplicationCommandsAsync(discord.ApplicationId, six, cancellationToken: Ct)
        );

        AssertDailyLimit(exception);
        Assert.Equal(
            ["existing"],
            (await rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId, cancellationToken: Ct)).Select(c => c.Name)
        );

        var existingAndFive = six.Take(6).ToArray();
        var accepted = await rest.BulkOverwriteGlobalApplicationCommandsAsync(
            discord.ApplicationId,
            existingAndFive,
            cancellationToken: Ct
        );
        Assert.Equal(6, accepted.Count);
    }

    [Fact]
    [Parity("PUT /applications/{application_id}/commands")]
    [Parity("30034")]
    public async Task BulkOverwriteGlobalApplicationCommandsAsync_RepeatedUnchangedOverwrites_CountOnlyTheirCreatesOnce()
    {
        await using var discord = CreateWithClock(out _);
        using var rest = discord.CreateRestClient();
        ApplicationCommandProperties[] three =
        [
            new SlashCommandProperties("a", "d"),
            new SlashCommandProperties("b", "d"),
            new SlashCommandProperties("c", "d"),
        ];
        for (var i = 0; i < 100; i++)
        {
            await rest.BulkOverwriteGlobalApplicationCommandsAsync(discord.ApplicationId, three, cancellationToken: Ct);
        }

        await ChurnGlobalAsync(rest, discord, 197);
        AssertDailyLimit(
            await Assert.ThrowsAsync<RestException>(() =>
                rest.CreateGlobalApplicationCommandAsync(
                    discord.ApplicationId,
                    new SlashCommandProperties("over", "d"),
                    cancellationToken: Ct
                )
            )
        );
    }

    [Fact]
    [Parity("PUT /applications/{application_id}/guilds/{guild_id}/commands")]
    [Parity("30034")]
    public async Task BulkOverwriteGuildApplicationCommandsAsync_RecreatingTheSameListOverAndOver_Returns30034OnceTheGuildIsOutOfCreates()
    {
        await using var discord = CreateWithClock(out _);
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        ApplicationCommandProperties[] two = [new SlashCommandProperties("a", "d"), new SlashCommandProperties("b", "d")];

        // Each round empties the list, then writes the two commands again: two creates, a hundred rounds.
        for (var i = 0; i < 100; i++)
        {
            await rest.BulkOverwriteGuildApplicationCommandsAsync(discord.ApplicationId, guild.Id, [], cancellationToken: Ct);
            await rest.BulkOverwriteGuildApplicationCommandsAsync(discord.ApplicationId, guild.Id, two, cancellationToken: Ct);
        }

        await rest.BulkOverwriteGuildApplicationCommandsAsync(discord.ApplicationId, guild.Id, [], cancellationToken: Ct);
        AssertDailyLimit(
            await Assert.ThrowsAsync<RestException>(() =>
                rest.BulkOverwriteGuildApplicationCommandsAsync(discord.ApplicationId, guild.Id, two, cancellationToken: Ct)
            )
        );
        Assert.Empty(await rest.GetGuildApplicationCommandsAsync(discord.ApplicationId, guild.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity("30034")]
    public void FromStateFailure_MaxDailyApplicationCommandCreates_IsTheDocumentedCodeAndMessage()
    {
        var error = DiscordError.FromStateFailure(new StateFailure(StateFailureKind.MaxDailyApplicationCommandCreates, 1));

        Assert.Equal(
            (HttpStatusCode.BadRequest, 30034, "Maximum number of daily application command creates has been reached (200)"),
            (error.Status, error.Code, error.Message)
        );
        Assert.True(DiscordError.TryCreateSimple(HttpStatusCode.BadRequest, 30034, out var simple));
        Assert.Equal(30034, simple.Code);
    }

    [Fact]
    [Parity("50035")]
    public void FromStateFailure_CommandTooLarge_Is50035WithTheTooLargeCodeAtTheRoot()
    {
        var error = DiscordError.FromStateFailure(new StateFailure(StateFailureKind.CommandTooLarge, 1));

        Assert.Equal((HttpStatusCode.BadRequest, 50035), (error.Status, error.Code));
        using var json = System.Text.Json.JsonDocument.Parse(error.ToJson());
        Assert.Equal(
            "APPLICATION_COMMAND_TOO_LARGE",
            json.RootElement.GetProperty("errors").GetProperty("_errors")[0].GetProperty("code").GetString()
        );
    }
}
