using System.Globalization;
using Enx.NetCord.Testing.Rest.Routes.Members;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Threads;

/// <summary>Projects detached thread snapshots into the wire DTOs (ADR 0020, § 1).</summary>
internal static class ThreadWire
{
    /// <summary>The most members <c>member_count</c> counts (<c>channel.mdx</c>).</summary>
    private const int MemberCountCap = 50;

    /// <summary>Projects a thread, with the bot's membership when the snapshot has it.</summary>
    /// <param name="thread">A thread.</param>
    /// <returns>The DTO.</returns>
    /// <exception cref="ArgumentException">The channel is not a thread.</exception>
    public static ThreadResponse ToThread(ChannelSnapshot thread)
    {
        ArgumentNullException.ThrowIfNull(thread);
        if (thread.Thread is not { } block)
        {
            throw new ArgumentException($"The channel {thread.Id} is not a thread.", nameof(thread));
        }

        return new ThreadResponse
        {
            Id = Id(thread.Id),
            Type = (int)thread.Kind,
            LastMessageId = thread.LastMessageId is { } last ? Id(last) : null,
            Flags = thread.Flags,
            LastPinTimestamp = thread.LastPinTimestamp is { } pinned ? Instant(pinned) : null,
            GuildId = Id(thread.GuildId!.Value),
            Name = thread.Name ?? string.Empty,
            ParentId = Id(thread.ParentId!.Value),
            RateLimitPerUser = thread.RateLimitPerUser,
            OwnerId = Id(block.OwnerId),
            ThreadMetadata = new ThreadMetadataResponse
            {
                Archived = block.Archived,
                ArchiveTimestamp = Instant(block.ArchiveTimestamp),
                AutoArchiveDuration = block.AutoArchiveDuration,
                Locked = block.Locked,
                CreateTimestamp = Instant(block.CreateTimestamp),
                Invitable = thread.Kind == ChannelKind.PrivateThread ? block.Invitable : null,
            },
            MessageCount = block.MessageCount,
            MemberCount = Math.Min(block.MemberCount, MemberCountCap),
            TotalMessageSent = block.TotalMessageSent,
            Member = block.BotMember is { } member ? ToMember(member) : null,
            AppliedTags = block.AppliedTagIds is { } tags ? [.. tags.Select(Id)] : null,
        };
    }

    /// <summary>Projects a new post as the route answers it: its thread with its first message.</summary>
    /// <param name="thread">The thread of the post.</param>
    /// <param name="message">The first message.</param>
    /// <returns>The DTO.</returns>
    public static ThreadResponse ToPost(ChannelSnapshot thread, MessageResponse message) => ToThread(thread) with { Message = message };

    /// <summary>Projects a list of threads, with the bot's membership of those it is in.</summary>
    /// <param name="threads">The threads, in the order of the list.</param>
    /// <param name="hasMore">Whether older archived threads are left.</param>
    /// <returns>The DTO.</returns>
    public static ThreadsResponse ToThreads(IReadOnlyList<ChannelSnapshot> threads, bool hasMore) =>
        new()
        {
            Threads = [.. threads.Select(ToThread)],
            Members = [.. threads.Select(thread => thread.Thread!.BotMember).OfType<ThreadMemberSnapshot>().Select(m => ToMember(m))],
            HasMore = hasMore,
        };

    /// <summary>Projects the membership of a user in a thread.</summary>
    /// <param name="member">The membership.</param>
    /// <param name="guildMember">The membership of the guild to write as <c>member</c>, or <see langword="null"/>.</param>
    /// <returns>The DTO.</returns>
    public static ThreadMemberResponse ToMember(ThreadMemberSnapshot member, GuildMemberResponse? guildMember = null) =>
        new()
        {
            Id = Id(member.ThreadId),
            UserId = Id(member.UserId),
            JoinTimestamp = Instant(member.JoinedAt),
            Flags = member.Flags,
            Member = guildMember,
        };

    /// <summary>Projects a member as the member routes read it, with its membership of the guild under <c>with_member=true</c>.</summary>
    /// <param name="member">The member.</param>
    /// <param name="withMember">Whether to write <c>member</c>.</param>
    /// <returns>The DTO.</returns>
    public static ThreadMemberResponse ToMember(ThreadMemberDetails member, bool withMember)
    {
        ArgumentNullException.ThrowIfNull(member);
        return ToMember(member.Thread, withMember ? MemberWire.ToMember(member.Guild) : null);
    }

    private static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);

    private static string Instant(DateTimeOffset instant) => instant.ToString("O", CultureInfo.InvariantCulture);
}
