using System.Globalization;
using Enx.NetCord.Testing.Rest.Routes.Users;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.AuditLog;

/// <summary>The wire form of the audit log.</summary>
internal static class AuditLogWire
{
    public static GuildAuditLogResponse ToAuditLog(AuditLogPage page) =>
        new() { Entries = [.. page.Entries.Select(ToEntry)], Users = [.. page.Users.Select(UserWire.ToUser)] };

    public static AuditLogEntryResponse ToEntry(AuditLogEntrySnapshot entry) =>
        new()
        {
            Id = entry.Id.ToString(CultureInfo.InvariantCulture),
            ActionType = entry.Action,
            UserId = entry.AuthorId.ToString(CultureInfo.InvariantCulture),
            TargetId = entry.TargetId?.ToString(CultureInfo.InvariantCulture),
            Reason = entry.Reason,
        };
}
