using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.Rest.Routes.Channels;
using Enx.NetCord.Testing.Rest.Routes.Roles;
using Enx.NetCord.Testing.Rest.Routes.Threads;
using Enx.NetCord.Testing.Rest.Routes.Users;
using Enx.NetCord.Testing.Rest.Routes.Webhooks;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.AuditLog;

/// <summary>The wire form of the audit log.</summary>
internal static class AuditLogWire
{
    public static GuildAuditLogResponse ToAuditLog(AuditLogPage page) =>
        new()
        {
            Entries = [.. page.Entries.Select(ToEntry)],
            Users = [.. page.Users.Select(UserWire.ToUser)],
            Webhooks = [.. page.Webhooks.Select(webhook => WebhookWire.ToWebhook(webhook, withUser: true, withToken: false))],
            Threads = [.. page.Threads.Select(ThreadWire.ToThread)],
        };

    public static AuditLogEntryResponse ToEntry(AuditLogEntrySnapshot entry) =>
        new()
        {
            Id = entry.Id.ToString(CultureInfo.InvariantCulture),
            ActionType = entry.Action,
            UserId = entry.AuthorId.ToString(CultureInfo.InvariantCulture),
            TargetId = entry.TargetId?.ToString(CultureInfo.InvariantCulture),
            Reason = entry.Reason,
            Changes = entry.Changes.IsEmpty ? null : [.. entry.Changes.Select(ToChange)],
            Options = entry.Options is { } options ? ToOptions(options) : null,
        };

    private static AuditLogChangeResponse ToChange(AuditChange change) =>
        new()
        {
            Key = change.Key,
            OldValue = change.Old is { } old ? ToJson(old) : null,
            NewValue = change.New is { } value ? ToJson(value) : null,
        };

    private static AuditLogOptionsResponse ToOptions(AuditOptions options) =>
        new()
        {
            ChannelId = options.ChannelId?.ToString(CultureInfo.InvariantCulture),
            Count = options.Count?.ToString(CultureInfo.InvariantCulture),
            MessageId = options.MessageId?.ToString(CultureInfo.InvariantCulture),
            Id = options.Id?.ToString(CultureInfo.InvariantCulture),
            Type = options.Type is { } type ? ((int)type).ToString(CultureInfo.InvariantCulture) : null,
            RoleName = options.RoleName,
        };

    // The JSON form of a typed value: that of the field of the object it comes from. An object or a list of objects is written with the
    // DTOs of the routes of that object.
    private static JsonElement ToJson(AuditValue value) =>
        value switch
        {
            AuditRoleColors colors => JsonSerializer.SerializeToElement(
                RoleWire.ToColors(colors.Primary, colors.Secondary, colors.Tertiary),
                FakeDiscordJsonContext.Default.GuildRoleColorsResponse
            ),
            AuditOverwrites overwrites => JsonSerializer.SerializeToElement(
                ChannelWire.ToOverwrites(overwrites.Items),
                FakeDiscordJsonContext.Default.ListPermissionOverwriteResponse
            ),
            AuditForumTags tags => JsonSerializer.SerializeToElement(
                ChannelWire.ToTags(tags.Items),
                FakeDiscordJsonContext.Default.ListForumTagResponse
            ),
            AuditForumReactionEmoji reaction => JsonSerializer.SerializeToElement(
                ChannelWire.ToReactionEmoji(reaction.Emoji),
                FakeDiscordJsonContext.Default.ForumReactionEmojiResponse
            ),
            _ => WriteJson(value),
        };

    private static JsonElement WriteJson(AuditValue value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            switch (value)
            {
                case AuditText text:
                    writer.WriteStringValue(text.Value);
                    break;
                case AuditBoolean boolean:
                    writer.WriteBooleanValue(boolean.Value);
                    break;
                case AuditInstant instant:
                    writer.WriteStringValue(instant.Value.ToString("O", CultureInfo.InvariantCulture));
                    break;
                case AuditInteger integer:
                    writer.WriteNumberValue(integer.Value);
                    break;
                case AuditUInt64 number:
                    writer.WriteStringValue(number.Value.ToString(CultureInfo.InvariantCulture));
                    break;
                case AuditTexts texts:
                    writer.WriteStartArray();
                    foreach (var item in texts.Items)
                    {
                        writer.WriteStringValue(item);
                    }

                    writer.WriteEndArray();
                    break;
                case AuditNamedObjects objects:
                    writer.WriteStartArray();
                    foreach (var item in objects.Items)
                    {
                        writer.WriteStartObject();
                        writer.WriteString("id", item.Id.ToString(CultureInfo.InvariantCulture));
                        writer.WriteString("name", item.Name);
                        writer.WriteEndObject();
                    }

                    writer.WriteEndArray();
                    break;
                default:
                    throw new UnreachableException($"Unknown audit log value {value.GetType().Name}.");
            }
        }

        var reader = new Utf8JsonReader(buffer.WrittenSpan);
        return JsonElement.ParseValue(ref reader);
    }
}
