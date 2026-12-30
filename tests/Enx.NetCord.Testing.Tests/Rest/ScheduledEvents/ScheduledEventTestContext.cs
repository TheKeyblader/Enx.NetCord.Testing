using System.Net;
using System.Text;
using System.Text.Json;
using Enx.NetCord.Testing.Rest;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Rest.ScheduledEvents;

/// <summary>
/// A guild with a voice channel, a stage channel, a text channel and two members, a real NetCord <see cref="RestClient"/> and a clock the
/// test moves. The bot is an administrator unless <see cref="Create"/> is given what it may do.
/// </summary>
internal sealed record ScheduledEventTestContext(
    FakeDiscord Discord,
    RestClient Rest,
    FakeTimeProvider Clock,
    SeededGuild Guild,
    SeededTextChannel General,
    SeededVoiceChannel Voice,
    SeededVoiceChannel Stage,
    ulong Alice,
    ulong Bob
) : IAsyncDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Creates the context; with <paramref name="botPermissions"/>, the bot has no more than them.</summary>
    public static ScheduledEventTestContext Create(Permissions? botPermissions = null)
    {
        var clock = new FakeTimeProvider(Start);
        var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test", botPermissions: botPermissions ?? Permissions.Administrator);
        if (botPermissions is not null)
        {
            guild.SetRolePermissions(guild.Id, default);
        }

        return new ScheduledEventTestContext(
            discord,
            discord.CreateRestClient(),
            clock,
            guild,
            guild.TextChannel("general"),
            guild.VoiceChannel("lounge"),
            guild.StageChannel("stage"),
            guild.Member("alice"),
            guild.Member("bob")
        );
    }

    /// <summary>The body of an external event starting in one hour and lasting one.</summary>
    public static GuildScheduledEventProperties External(string name = "Meetup") =>
        new(name, GuildScheduledEventPrivacyLevel.GuildOnly, Start.AddHours(1), GuildScheduledEventEntityType.External)
        {
            Metadata = new GuildScheduledEventMetadataProperties("Paris"),
            ScheduledEndTime = Start.AddHours(2),
        };

    /// <summary>The body of an event in a voice or stage channel, starting in one hour.</summary>
    public static GuildScheduledEventProperties InChannel(
        ulong channelId,
        GuildScheduledEventEntityType type = GuildScheduledEventEntityType.Voice,
        string name = "Talk"
    ) => new(name, GuildScheduledEventPrivacyLevel.GuildOnly, Start.AddHours(1), type) { ChannelId = channelId };

    public Task<GuildScheduledEvent> CreateAsync(GuildScheduledEventProperties properties) =>
        Rest.CreateGuildScheduledEventAsync(Guild.Id, properties, cancellationToken: Ct);

    public Task<GuildScheduledEvent> GetAsync(ulong eventId) => Rest.GetGuildScheduledEventAsync(Guild.Id, eventId, cancellationToken: Ct);

    public Task<GuildScheduledEvent> ModifyAsync(ulong eventId, Action<GuildScheduledEventOptions> action) =>
        Rest.ModifyGuildScheduledEventAsync(Guild.Id, eventId, action, cancellationToken: Ct);

    public Task<IReadOnlyList<GuildScheduledEvent>> ListAsync(bool withUserCount = false) =>
        Rest.GetGuildScheduledEventsAsync(Guild.Id, withUserCount, cancellationToken: Ct);

    public Task DeleteAsync(ulong eventId) => Rest.DeleteGuildScheduledEventAsync(Guild.Id, eventId, cancellationToken: Ct);

    /// <summary>The JSON of the last response.</summary>
    public JsonElement LastResponse => Discord.Recorded.Requests[^1].ResponseBody!.Value;

    /// <summary>Sends a body NetCord cannot write, to the events of the guild or, with a <paramref name="suffix"/>, to one of them.</summary>
    public async Task<(HttpStatusCode Status, JsonElement Body)> SendRawAsync(HttpMethod method, string body, string suffix = "")
    {
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        try
        {
            await using var stream = await Rest.SendRequestAsync(
                method,
                content,
                $"/guilds/{Guild.Id}/scheduled-events{suffix}",
                cancellationToken: Ct
            );
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: Ct);
            return (HttpStatusCode.OK, document.RootElement.Clone());
        }
        catch (RestException exception)
        {
            return (exception.StatusCode, Discord.Recorded.Requests[^1].ResponseBody!.Value);
        }
    }

    public static async Task RefusedAsync(HttpStatusCode status, int code, Func<Task> call)
    {
        var exception = await Assert.ThrowsAsync<RestException>(call);
        Assert.Equal((status, code), (exception.StatusCode, exception.Error!.Code));
    }

    /// <summary>The field errors of a <c>50035</c>, as <c>path CODE</c>.</summary>
    public async Task<string[]> FieldErrorsAsync(Func<Task> call)
    {
        await RefusedAsync(HttpStatusCode.BadRequest, 50035, call);
        return FieldErrors(LastResponse);
    }

    /// <summary>The field errors of a raw <c>50035</c> body.</summary>
    public static string[] FieldErrors(JsonElement body)
    {
        Assert.Equal(50035, body.GetProperty("code").GetInt32());
        var errors = new List<string>();
        Walk(body.GetProperty("errors"), string.Empty, errors);
        return [.. errors.Order(StringComparer.Ordinal)];
    }

    private static void Walk(JsonElement node, string path, List<string> errors)
    {
        foreach (var property in node.EnumerateObject())
        {
            if (property.Name == "_errors")
            {
                errors.AddRange(property.Value.EnumerateArray().Select(error => $"{path} {error.GetProperty("code").GetString()}"));
            }
            else
            {
                Walk(property.Value, path.Length == 0 ? property.Name : $"{path}.{property.Name}", errors);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        Rest.Dispose();
        await Discord.DisposeAsync();
    }
}
