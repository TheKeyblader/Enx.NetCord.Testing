using System.Text.Json;
using Enx.NetCord.Testing.Rest.Routes.Guilds;
using Enx.NetCord.Testing.State;
using NetCord;

namespace Enx.NetCord.Testing.Rest.Routes.ScheduledEvents;

/// <summary>The query of the two reads of an event and of the list.</summary>
/// <param name="WithUserCount">Whether to write <c>user_count</c>.</param>
internal sealed record ScheduledEventCountQuery(bool WithUserCount);

/// <summary>The query of <c>GET …/scheduled-events/{guild_scheduled_event_id}/users</c>.</summary>
/// <param name="Limit">The page size, 1 to 100 (default 100).</param>
/// <param name="Before">Only users below this ID, or <see langword="null"/>; it wins over <paramref name="After"/>.</param>
/// <param name="After">Only users above this ID, or <see langword="null"/>.</param>
/// <param name="WithMember">Whether to write the membership of each user.</param>
internal sealed record ScheduledEventUsersQuery(int Limit, ulong? Before, ulong? After, bool WithMember);

/// <summary>The validated body of <c>PATCH …/scheduled-events/{guild_scheduled_event_id}</c> with the event it modifies.</summary>
/// <param name="EventId">The event ID.</param>
/// <param name="Update">The modification.</param>
internal sealed record ScheduledEventPatch(ulong EventId, ScheduledEventUpdate Update);

/// <summary>
/// Query readers and structural validators of the scheduled event routes (ADR 0005, steps 2 bis a and 3): no state is read. What depends on
/// the type of the event, on its status or on the clock is decided by the state. <c>recurrence_rule</c> is not read (ADR 0022, § 1).
/// </summary>
internal static class ScheduledEventValidators
{
    internal const int MaxNameLength = 100;
    internal const int MaxDescriptionLength = 1000;
    internal const int MaxLocationLength = 100;
    internal const int MaxUsersLimit = 100;

    private static ReadOnlySpan<int> PrivacyLevels => [2];

    private static ReadOnlySpan<int> EntityTypes => [1, 2, 3];

    private static ReadOnlySpan<int> Statuses => [1, 2, 3, 4];

    /// <summary>Reads <c>with_user_count</c>.</summary>
    /// <param name="request">The request.</param>
    /// <param name="errors">The collector of the query errors.</param>
    /// <returns>A <see cref="ScheduledEventCountQuery"/>.</returns>
    public static object ReadCountQuery(FakeRestRequest request, FormErrors errors) =>
        new ScheduledEventCountQuery(FormValidation.ReadQueryBoolean(request, "with_user_count", errors) ?? false);

    /// <summary>Reads <c>limit</c> (1-100, default 100), <c>before</c>, <c>after</c> and <c>with_member</c>.</summary>
    /// <param name="request">The request.</param>
    /// <param name="errors">The collector of the query errors.</param>
    /// <returns>A <see cref="ScheduledEventUsersQuery"/>.</returns>
    public static object ReadUsersQuery(FakeRestRequest request, FormErrors errors)
    {
        var limit = FormValidation.ReadQueryInteger(request, "limit", 1, MaxUsersLimit, errors);
        var before = FormValidation.ReadQuerySnowflake(request, "before", errors);
        var after = FormValidation.ReadQuerySnowflake(request, "after", errors);
        var withMember = FormValidation.ReadQueryBoolean(request, "with_member", errors);
        return new ScheduledEventUsersQuery(limit ?? MaxUsersLimit, before, after, withMember ?? false);
    }

    /// <summary>
    /// Validates <c>POST /guilds/{guild_id}/scheduled-events</c>: <c>name</c>, <c>scheduled_start_time</c>, <c>privacy_level</c> and
    /// <c>entity_type</c> are required.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="ScheduledEventInput"/> payload, or <c>50109</c>/<c>50035</c>.</returns>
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
            foreach (var required in (ReadOnlySpan<string>)["name", "scheduled_start_time", "privacy_level", "entity_type"])
            {
                if (!root.TryGetProperty(required, out var element) || element.ValueKind == JsonValueKind.Null)
                {
                    FormValidation.AddRequired(errors, required);
                }
            }

            var body = ReadBody(root, errors, skipNull: true);
            return errors.IsEmpty
                ? RestValidation.Valid(
                    new ScheduledEventInput(body.Name!, body.EntityType!.Value, body.StartsAt!.Value)
                    {
                        EndsAt = body.EndsAt.Value,
                        ChannelId = body.ChannelId.Value,
                        Location = body.Location.Value,
                        Description = body.Description.Value,
                        ImageHash = body.ImageHash.Value,
                    }
                )
                : DiscordError.InvalidFormBody(errors);
        }
    }

    /// <summary>Validates <c>PATCH …/scheduled-events/{guild_scheduled_event_id}</c>: every field is optional, <c>status</c> included.</summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="ScheduledEventPatch"/> payload, or <c>50109</c>/<c>50035</c>.</returns>
    public static RestValidation ValidateUpdate(FakeRestRequest request)
    {
        if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
        {
            return error;
        }

        using (document)
        {
            var errors = new FormErrors();
            var root = document.RootElement;
            var body = ReadBody(root, errors, skipNull: false);
            var status = FormValidation.ReadEnumeration(root, "status", Statuses, errors);
            return errors.IsEmpty
                ? RestValidation.Valid(
                    new ScheduledEventPatch(
                        request.GetRouteId("guild_scheduled_event_id"),
                        body with
                        {
                            Status = (GuildScheduledEventStatus?)status,
                        }
                    )
                )
                : DiscordError.InvalidFormBody(errors);
        }
    }

    // The fields both bodies take. `name` and `scheduled_start_time` are not nullable: a creation has already reported a null one as missing
    // (skipNull), a modification reports its type.
    private static ScheduledEventUpdate ReadBody(JsonElement root, FormErrors errors, bool skipNull)
    {
        var name = IsSent(root, "name", skipNull) ? FormValidation.ReadOptionalString(root, "name", errors) : null;
        if (name is not null)
        {
            FormValidation.CheckLength(name, "name", 1, MaxNameLength, errors);
        }

        var description = FormValidation.ReadNullableString(root, "description", errors, out var hasDescription);
        if (description is not null)
        {
            FormValidation.CheckLength(description, "description", 1, MaxDescriptionLength, errors);
        }

        var image = GuildValidators.ReadImage(root, "image", errors);
        var startsAt = IsSent(root, "scheduled_start_time", skipNull) ? ReadTime(root, "scheduled_start_time", errors) : null;
        var endsAt = default(Change<DateTimeOffset?>);
        if (root.TryGetProperty("scheduled_end_time", out var end))
        {
            endsAt = Change<DateTimeOffset?>.To(end.ValueKind == JsonValueKind.Null ? null : ReadTime(root, "scheduled_end_time", errors));
        }

        FormValidation.ReadEnumeration(root, "privacy_level", PrivacyLevels, errors);
        var entityType = FormValidation.ReadEnumeration(root, "entity_type", EntityTypes, errors);

        var channelId = default(Change<ulong?>);
        if (root.TryGetProperty("channel_id", out var channel))
        {
            if (channel.ValueKind == JsonValueKind.Null)
            {
                channelId = Change<ulong?>.To(null);
            }
            else if (FormValidation.TryReadSnowflake(channel, "channel_id", errors, out var id))
            {
                channelId = Change<ulong?>.To(id);
            }
        }

        return new ScheduledEventUpdate
        {
            Name = name,
            Description = hasDescription ? Change<string>.To(description) : default,
            ImageHash = image,
            StartsAt = startsAt,
            EndsAt = endsAt,
            EntityType = (GuildScheduledEventEntityType?)entityType,
            ChannelId = channelId,
            Location = ReadLocation(root, errors),
        };
    }

    // `entity_metadata` null clears the location, as `location` null does; an object without `location` leaves it.
    private static Change<string> ReadLocation(JsonElement root, FormErrors errors)
    {
        if (root.TryGetProperty("entity_metadata", out var sent) && sent.ValueKind == JsonValueKind.Null)
        {
            return Change<string>.To(null);
        }

        if (!FormValidation.TryReadObject(root, "entity_metadata", errors, out var metadata))
        {
            return default;
        }

        var scope = errors.Scope("entity_metadata");
        var location = FormValidation.ReadNullableString(metadata, "location", scope, out var present);
        if (location is not null)
        {
            FormValidation.CheckLength(location, "location", 1, MaxLocationLength, scope);
        }

        return present ? Change<string>.To(location) : default;
    }

    private static bool IsSent(JsonElement root, string name, bool skipNull) =>
        root.TryGetProperty(name, out var element) && !(skipNull && element.ValueKind == JsonValueKind.Null);

    private static DateTimeOffset? ReadTime(JsonElement root, string name, FormErrors errors)
    {
        var element = root.GetProperty(name);
        if (element.ValueKind != JsonValueKind.String)
        {
            FormValidation.AddBadType(errors, name, "string");
            return null;
        }

        return FormValidation.TryReadDateTime(element.GetString()!, name, errors, out var value) ? value : null;
    }
}
