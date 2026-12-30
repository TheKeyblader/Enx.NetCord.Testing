using System.Text.Json;
using Enx.NetCord.Testing.State;
using NetCord;

namespace Enx.NetCord.Testing.Rest.Routes.StageInstances;

/// <summary>The validated body of <c>PATCH /stage-instances/{channel_id}</c> with the channel of the stage.</summary>
/// <param name="ChannelId">The stage channel.</param>
/// <param name="Topic">The new topic, or <see langword="null"/> to keep it.</param>
/// <param name="PrivacyLevel">The new privacy level, or <see langword="null"/> to keep it.</param>
internal sealed record StageInstancePatch(ulong ChannelId, string? Topic, StageInstancePrivacyLevel? PrivacyLevel);

/// <summary>
/// Structural validators of the stage instance routes (ADR 0005, step 3): no state is read. The routes have no scope, so the validator reads
/// the channel of the path, and reports it alone, before the body.
/// </summary>
internal static class StageInstanceValidators
{
    internal const int MaxTopicLength = 120;

    private static ReadOnlySpan<int> PrivacyLevels => [1, 2];

    /// <summary>Reads the channel ID of the path.</summary>
    /// <param name="request">The request.</param>
    /// <returns>The channel ID as payload, or <c>50035</c>.</returns>
    public static RestValidation ValidateChannelId(FakeRestRequest request)
    {
        var errors = new FormErrors();
        var channelId = FormValidation.ReadRouteSnowflake(request, "channel_id", errors);
        return errors.IsEmpty ? RestValidation.Valid(channelId) : DiscordError.InvalidFormBody(errors);
    }

    /// <summary>
    /// Validates <c>POST /stage-instances</c>: <c>channel_id</c> and <c>topic</c> are required. <c>send_start_notification</c> is read and
    /// has no effect.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="StageInstanceInput"/> payload, or <c>50109</c>/<c>50035</c>.</returns>
    public static RestValidation ValidateCreate(FakeRestRequest request)
    {
        if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
        {
            return error;
        }

        using (document)
        {
            var errors = new FormErrors();
            var root = document.RootElement;

            ulong channelId = 0;
            if (IsSent(root, "channel_id", out var channel))
            {
                FormValidation.TryReadSnowflake(channel, "channel_id", errors, out channelId);
            }
            else
            {
                FormValidation.AddRequired(errors, "channel_id");
            }

            string? topic = null;
            if (IsSent(root, "topic", out _))
            {
                topic = ReadTopic(root, errors);
            }
            else
            {
                FormValidation.AddRequired(errors, "topic");
            }

            var privacyLevel = FormValidation.ReadEnumeration(root, "privacy_level", PrivacyLevels, errors);
            ulong? eventId = null;
            if (
                IsSent(root, "guild_scheduled_event_id", out var sent)
                && FormValidation.TryReadSnowflake(sent, "guild_scheduled_event_id", errors, out var id)
            )
            {
                eventId = id;
            }

            FormValidation.ReadOptionalBoolean(root, "send_start_notification", errors);

            return errors.IsEmpty
                ? RestValidation.Valid(
                    new StageInstanceInput(channelId, topic!)
                    {
                        PrivacyLevel = (StageInstancePrivacyLevel?)privacyLevel ?? StageInstancePrivacyLevel.GuildOnly,
                        ScheduledEventId = eventId,
                    }
                )
                : DiscordError.InvalidFormBody(errors);
        }
    }

    /// <summary>Validates <c>PATCH /stage-instances/{channel_id}</c>: <c>topic</c> and <c>privacy_level</c> are optional.</summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="StageInstancePatch"/> payload, or <c>50109</c>/<c>50035</c>.</returns>
    public static RestValidation ValidateUpdate(FakeRestRequest request)
    {
        var errors = new FormErrors();
        var channelId = FormValidation.ReadRouteSnowflake(request, "channel_id", errors);
        if (!errors.IsEmpty)
        {
            return DiscordError.InvalidFormBody(errors);
        }

        if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
        {
            return error;
        }

        using (document)
        {
            var root = document.RootElement;
            var topic = root.TryGetProperty("topic", out _) ? ReadTopic(root, errors) : null;
            var privacyLevel = FormValidation.ReadEnumeration(root, "privacy_level", PrivacyLevels, errors);
            return errors.IsEmpty
                ? RestValidation.Valid(new StageInstancePatch(channelId, topic, (StageInstancePrivacyLevel?)privacyLevel))
                : DiscordError.InvalidFormBody(errors);
        }
    }

    private static bool IsSent(JsonElement root, string name, out JsonElement element) =>
        root.TryGetProperty(name, out element) && element.ValueKind != JsonValueKind.Null;

    // A topic that is sent: a string (null is a bad type) of 1 to 120 characters.
    private static string? ReadTopic(JsonElement root, FormErrors errors)
    {
        var topic = FormValidation.ReadOptionalString(root, "topic", errors);
        if (topic is not null)
        {
            FormValidation.CheckLength(topic, "topic", 1, MaxTopicLength, errors);
        }

        return topic;
    }
}
