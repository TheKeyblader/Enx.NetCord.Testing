using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance;

/// <summary>
/// What the scheduled event, stage instance and auto moderation scenarios compare and share: every value NetCord exposes on the three
/// objects except <c>user_count</c>, asserted apart, and the content of <c>recurrence_rule</c>; the wire form of a response against the one
/// of another route or of the Gateway; the refusals and the dispatches of a gesture.
/// </summary>
internal static class GuildFeatureShapes
{
    // A guard, not a delay: a barrier of the fake that never completes fails the test instead of blocking it.
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(5);

    /// <summary>Runs a gesture and returns the dispatches it brings, in order.</summary>
    public static async Task<RecordedGatewayFrame[]> FramesOfAsync(FakeDiscord discord, Func<Task> gesture)
    {
        var ct = TestContext.Current.CancellationToken;
        await discord.Gateway.FlushAsync(ct).WaitAsync(Guard, ct);
        var before = discord.Recorded.GatewayFrames.Count;
        await gesture();
        await discord.Gateway.FlushAsync(ct).WaitAsync(Guard, ct);
        return [.. discord.Recorded.GatewayFrames.Skip(before).Where(static frame => frame.EventName is not null)];
    }

    public static Task<RecordedGatewayFrame[]> FramesOfAsync(FakeDiscord discord, Action gesture) => FramesOfAsync(discord, () =>
        {
            gesture();
            return Task.CompletedTask;
        });

    /// <summary>A Gateway handler that keeps what it received.</summary>
    public static ValueTask Enqueue<T>(ConcurrentQueue<T> queue, T item)
    {
        queue.Enqueue(item);
        return default;
    }

    /// <summary>Gets the schema of the spec for a scheduled event of an entity type.</summary>
    public static string SchemaOf(GuildScheduledEventEntityType type) =>
        type switch
        {
            GuildScheduledEventEntityType.External => "ExternalScheduledEventResponse",
            GuildScheduledEventEntityType.Voice => "VoiceScheduledEventResponse",
            _ => "StageScheduledEventResponse",
        };

    /// <summary>Gets the body of the last recorded request.</summary>
    public static JsonElement LastBody(FakeDiscord discord) => discord.Recorded.Requests[^1].ResponseBody!.Value;

    /// <summary>Requires two wire objects to be equal, whatever the order of their properties.</summary>
    public static void Same(JsonElement expected, JsonElement actual) =>
        Assert.True(JsonElement.DeepEquals(expected, actual), $"Expected {expected.GetRawText()}, got {actual.GetRawText()}.");

    /// <summary>
    /// Requires a request to be refused with a status and a Discord code, and returns the error body. The body is checked against the
    /// error schema of the spec by <c>ContractAssert.Conforms</c>, which every refusal scenario ends with.
    /// </summary>
    public static async Task<JsonElement> RefusedAsync(FakeDiscord discord, Func<Task> request, HttpStatusCode status, int code)
    {
        var exception = await Assert.ThrowsAnyAsync<RestException>(request);
        Assert.Equal((status, code), (exception.StatusCode, exception.Error!.Code));
        return LastBody(discord);
    }

    /// <summary>Gets the path of each field error of a <c>50035</c> body, such as <c>actions.0.metadata.channel_id</c>.</summary>
    public static string[] ErrorFields(JsonElement body) => [.. ErrorPaths(body.GetProperty("errors"), string.Empty)];

    private static IEnumerable<string> ErrorPaths(JsonElement node, string path)
    {
        foreach (var property in node.EnumerateObject())
        {
            if (property.Name == "_errors")
            {
                yield return path;
                continue;
            }

            foreach (var child in ErrorPaths(property.Value, path.Length == 0 ? property.Name : $"{path}.{property.Name}"))
            {
                yield return child;
            }
        }
    }

    public static EventValues Values(GuildScheduledEvent e) =>
        new(
            e.Id,
            e.GuildId,
            e.ChannelId,
            e.CreatorId,
            e.Creator?.Id,
            e.Creator?.Username,
            e.Name,
            e.Description,
            e.ScheduledStartTime,
            e.ScheduledEndTime,
            e.PrivacyLevel,
            e.Status,
            e.EntityType,
            e.EntityId,
            e.Location,
            e.CoverImageHash,
            e.RecurrenceRule is not null
        );

    public static StageValues Values(StageInstance stage) =>
        new(stage.Id, stage.GuildId, stage.ChannelId, stage.Topic, stage.PrivacyLevel, stage.DiscoverableDisabled);

    public static RuleValues Values(AutoModerationRule rule) =>
        new(
            rule.Id,
            rule.GuildId,
            rule.CreatorId,
            rule.Name,
            rule.EventType,
            rule.TriggerType,
            rule.Enabled,
            Join(rule.TriggerMetadata.KeywordFilter),
            Join(rule.TriggerMetadata.RegexPatterns),
            Join(rule.TriggerMetadata.AllowList),
            Join(rule.TriggerMetadata.Presets),
            rule.TriggerMetadata.MentionTotalLimit,
            rule.TriggerMetadata.MentionRaidProtectionEnabled,
            string.Join(" ", rule.Actions.Select(Value)),
            Join(rule.ExemptRoles)!,
            Join(rule.ExemptChannels)!
        );

    /// <summary>One action as a comparable text: its type and every metadata value NetCord exposes.</summary>
    public static string Value(AutoModerationAction action) =>
        $"{action.Type}({action.Metadata?.ChannelId}|{action.Metadata?.DurationSeconds}|{action.Metadata?.CustomMessage})";

    // A missing list and an empty one are told apart.
    private static string? Join<T>(IReadOnlyList<T>? values) => values is null ? null : $"[{string.Join(",", values)}]";

    internal sealed record EventValues(
        ulong Id,
        ulong GuildId,
        ulong? ChannelId,
        ulong? CreatorId,
        ulong? Creator,
        string? CreatorName,
        string Name,
        string? Description,
        DateTimeOffset Start,
        DateTimeOffset? End,
        GuildScheduledEventPrivacyLevel PrivacyLevel,
        GuildScheduledEventStatus Status,
        GuildScheduledEventEntityType EntityType,
        ulong? EntityId,
        string? Location,
        string? ImageHash,
        bool Recurs
    );

    internal sealed record StageValues(
        ulong Id,
        ulong GuildId,
        ulong ChannelId,
        string Topic,
        StageInstancePrivacyLevel PrivacyLevel,
        bool DiscoverableDisabled
    );

    internal sealed record RuleValues(
        ulong Id,
        ulong GuildId,
        ulong CreatorId,
        string Name,
        AutoModerationRuleEventType EventType,
        AutoModerationRuleTriggerType TriggerType,
        bool Enabled,
        string? KeywordFilter,
        string? RegexPatterns,
        string? AllowList,
        string? Presets,
        int? MentionTotalLimit,
        bool MentionRaidProtection,
        string Actions,
        string ExemptRoles,
        string ExemptChannels
    );
}
