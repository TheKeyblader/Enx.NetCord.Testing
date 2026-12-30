using System.Buffers;
using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.Rest;
using Enx.NetCord.Testing.Rest.Routes.AutoModeration;
using Enx.NetCord.Testing.State;
using NetCord;

namespace Enx.NetCord.Testing;

/// <summary>
/// The auto moderation gestures of the seed (ADR 0022): a rule is read with the reader of the REST routes, so a seeded rule has the bounds of
/// a sent one, and a rule only triggers when the test says so. No REST request is recorded. NetCord writes a rule with its own serialization
/// context only, which is internal: the public properties are written here.
/// </summary>
internal static class SeedAutoModeration
{
    /// <summary>Creates a rule.</summary>
    public static ulong CreateRule(FakeDiscord fake, ulong guildId, AutoModerationRuleProperties rule, ulong? creatorId, ulong? id)
    {
        ArgumentNullException.ThrowIfNull(rule);
        SeedGuard.ValidateId(id);
        var input = Read(rule) with { CreatorId = creatorId, Id = id };
        fake.ThrowIfDisposed();

        var result = fake.State.CreateAutoModerationRule(StateCaller.Fixture, guildId, input);
        if (result.TryGetValue(out var created))
        {
            return created.Id;
        }

        var failure = result.Failure;
        throw failure.Kind switch
        {
            StateFailureKind.TooManyAutoModerationRules => new InvalidOperationException(
                $"Guild {guildId} already has {failure.Limit} auto moderation rules of trigger type {(AutoModerationRuleTriggerType)failure.Index!.Value}: the maximum is {failure.Limit}."
            ),
            StateFailureKind.InvalidAutoModerationAlertChannel => new InvalidOperationException(
                $"Channel {failure.ResourceId} is not a channel of guild {guildId} that holds messages: it cannot receive the alerts of a rule."
            ),
            _ => SeedGuard.Describe(failure),
        };
    }

    /// <summary>Makes a member write something that triggers a rule, and returns the ID of the message, if it is not blocked.</summary>
    public static ulong? Trigger(
        FakeDiscord fake,
        ulong channelId,
        ulong ruleId,
        string content,
        ulong authorId,
        string? matchedKeyword,
        string? matchedContent
    )
    {
        ArgumentException.ThrowIfNullOrEmpty(content);
        fake.ThrowIfDisposed();

        var trigger = new AutoModerationTrigger(ruleId, authorId, content, matchedKeyword, matchedContent);
        var result = fake.State.TriggerAutoModerationRule(StateCaller.Fixture, channelId, trigger);
        if (result.TryGetValue(out var messageId))
        {
            return messageId;
        }

        var failure = result.Failure;
        throw failure.Kind switch
        {
            StateFailureKind.UnknownAutoModerationRule => new InvalidOperationException(
                $"Guild {fake.State.FindChannel(channelId)?.GuildId} has no auto moderation rule {ruleId}."
            ),
            StateFailureKind.AutoModerationRuleDisabled => new InvalidOperationException(
                $"Auto moderation rule {ruleId} is disabled: enable it before triggering it."
            ),
            StateFailureKind.AutoModerationRuleNotForMessages => new InvalidOperationException(
                $"Auto moderation rule {ruleId} applies to member profiles, not to messages."
            ),
            StateFailureKind.AutoModerationAuthorIsBot => new InvalidOperationException(
                $"User {authorId} is a bot: only the message of a user triggers an auto moderation rule."
            ),
            StateFailureKind.AutoModerationExemptRole => new InvalidOperationException(
                $"Rule {ruleId} exempts role {failure.ResourceId} of user {authorId}."
            ),
            StateFailureKind.AutoModerationExemptChannel => new InvalidOperationException(
                $"Rule {ruleId} exempts channel {failure.ResourceId}."
            ),
            _ => SeedGuard.Describe(failure),
        };
    }

    // Every refusal of the form is an ArgumentException named `rule`; nothing is read from the state.
    private static AutoModerationRuleInput Read(AutoModerationRuleProperties rule)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            Write(writer, rule);
        }

        var reader = new Utf8JsonReader(buffer.WrittenSpan);
        var errors = new FormErrors();
        var fields = AutoModerationValidators.ReadRule(JsonElement.ParseValue(ref reader), create: true, errors);
        var refusals = errors.Flatten();
        if (refusals.Count > 0)
        {
            throw Refuse(
                "The auto moderation rule is not one Discord accepts: "
                    + string.Join("; ", refusals.Select(error => $"{error.Path}: {error.Code} ({error.Message})"))
            );
        }

        return AutoModerationValidators.ToInput(fields);
    }

    // The body of a rule creation, from the properties the caller reads once here.
    private static void Write(Utf8JsonWriter writer, AutoModerationRuleProperties rule)
    {
        writer.WriteStartObject();
        writer.WriteString("name", rule.Name);
        writer.WriteNumber("event_type", (int)rule.EventType);
        writer.WriteNumber("trigger_type", (int)rule.TriggerType);
        if (rule.TriggerMetadata is { } metadata)
        {
            writer.WriteStartObject("trigger_metadata");
            Write(writer, "keyword_filter", metadata.KeywordFilter);
            Write(writer, "regex_patterns", metadata.RegexPatterns);
            Write(writer, "allow_list", metadata.AllowList);
            if (metadata.Presets is { } presets)
            {
                writer.WriteStartArray("presets");
                foreach (var preset in presets)
                {
                    writer.WriteNumberValue((int)preset);
                }

                writer.WriteEndArray();
            }

            if (metadata.MentionTotalLimit is { } limit)
            {
                writer.WriteNumber("mention_total_limit", limit);
            }

            writer.WriteBoolean("mention_raid_protection_enabled", metadata.MentionRaidProtectionEnabled);
            writer.WriteEndObject();
        }

        writer.WriteStartArray("actions");
        foreach (var action in rule.Actions ?? throw Refuse("An auto moderation rule needs actions."))
        {
            writer.WriteStartObject();
            writer.WriteNumber("type", (int)(action ?? throw Refuse("The actions of a rule cannot contain null.")).Type);
            if (action.Metadata is { } values)
            {
                writer.WriteStartObject("metadata");
                if (values.ChannelId is { } channelId)
                {
                    writer.WriteString("channel_id", channelId.ToString(CultureInfo.InvariantCulture));
                }

                if (values.DurationSeconds is { } duration)
                {
                    writer.WriteNumber("duration_seconds", duration);
                }

                writer.WriteString("custom_message", values.CustomMessage);
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteBoolean("enabled", rule.Enabled);
        Write(writer, "exempt_roles", rule.ExemptRoles);
        Write(writer, "exempt_channels", rule.ExemptChannels);
        writer.WriteEndObject();
    }

    private static void Write(Utf8JsonWriter writer, string name, IEnumerable<string>? values)
    {
        if (values is null)
        {
            return;
        }

        writer.WriteStartArray(name);
        foreach (var value in values)
        {
            writer.WriteStringValue(value);
        }

        writer.WriteEndArray();
    }

    private static void Write(Utf8JsonWriter writer, string name, IEnumerable<ulong>? ids)
    {
        if (ids is null)
        {
            return;
        }

        writer.WriteStartArray(name);
        foreach (var id in ids)
        {
            writer.WriteStringValue(id.ToString(CultureInfo.InvariantCulture));
        }

        writer.WriteEndArray();
    }

    private static ArgumentException Refuse(string message) => new(message, "rule");
}
