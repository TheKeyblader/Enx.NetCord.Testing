using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.Conformance.Contract;
using NetCord;
using Xunit;

namespace Enx.NetCord.Testing.Conformance;

/// <summary>
/// The documented shape of a thread and of a thread member on the wire (<c>developers/resources/channel.mdx</c>), for what the pinned spec
/// leaves optional or does not describe at all (Gateway payloads).
/// </summary>
internal static class ThreadShape
{
    // channel.mdx, « Channel Structure » and « Thread Fields » of topics/threads.mdx.
    private static readonly string[] ThreadFields =
    [
        "id",
        "type",
        "guild_id",
        "parent_id",
        "owner_id",
        "name",
        "last_message_id",
        "rate_limit_per_user",
        "flags",
        "message_count",
        "member_count",
        "total_message_sent",
        "thread_metadata",
    ];

    public static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);

    public static string[] Names(JsonElement element) => [.. element.EnumerateObject().Select(static property => property.Name)];

    public static void Thread(JsonElement thread, ulong id, ChannelType type, ulong guildId, ulong parentId)
    {
        foreach (var field in ThreadFields)
        {
            Assert.True(thread.TryGetProperty(field, out _), $"A thread without '{field}': {thread.GetRawText()}");
        }

        Assert.Equal(Id(id), thread.GetProperty("id").GetString());
        Assert.Equal((int)type, thread.GetProperty("type").GetInt32());
        Assert.Equal(Id(guildId), thread.GetProperty("guild_id").GetString());
        Assert.Equal(Id(parentId), thread.GetProperty("parent_id").GetString());

        // channel.mdx, « Thread Metadata Structure »: invitable only on private threads; create_timestamp since 2022-01-09.
        var metadata = thread.GetProperty("thread_metadata");
        foreach (var field in new[] { "archived", "auto_archive_duration", "archive_timestamp", "locked", "create_timestamp" })
        {
            Assert.True(metadata.TryGetProperty(field, out _), $"A thread metadata without '{field}': {metadata.GetRawText()}");
        }

        Assert.Equal(type == ChannelType.PrivateGuildThread, metadata.TryGetProperty("invitable", out _));
        Assert.Contains(metadata.GetProperty("auto_archive_duration").GetInt32(), new[] { 60, 1440, 4320, 10080 });
    }

    /// <summary>A thread member with the four fields of « Thread Member Structure ».</summary>
    public static void Member(JsonElement member, ulong threadId, ulong userId)
    {
        Assert.Equal(Id(threadId), member.GetProperty("id").GetString());
        Assert.Equal(Id(userId), member.GetProperty("user_id").GetString());
        Assert.NotEqual(default, member.GetProperty("join_timestamp").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Number, member.GetProperty("flags").ValueKind);
    }

    /// <summary>Validates a value the OpenAPI contract cannot reach by itself against a component schema, in strict mode.</summary>
    public static void Conforms(JsonElement value, string schema)
    {
        var violations = OpenApiContract.Current.Validator.ValidateNamed(value, schema);
        Assert.True(violations.Count == 0, $"Not a {schema}: {string.Join("; ", violations)} in {value.GetRawText()}");
    }
}
