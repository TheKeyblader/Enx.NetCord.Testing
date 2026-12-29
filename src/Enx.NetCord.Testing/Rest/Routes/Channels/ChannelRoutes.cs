using Enx.NetCord.Testing.Rest.Routes.Users;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Channels;

/// <summary>
/// The handlers of the <c>/channels/{channel_id}</c> resource: read, modify and delete or close a channel, and write or remove one of its
/// permission overwrites.
/// </summary>
/// <remarks>
/// Every lookup goes through the access-controlled state operations with <see cref="StateCaller.Bot"/> (ADR 0004, amendment 04B):
/// an unknown channel is <c>10003</c>, a channel of a guild the bot is not a member of is <c>50001</c>. Modifying and deleting take
/// <c>MANAGE_CHANNELS</c> in the channel, the overwrite routes <c>MANAGE_ROLES</c> (ADR 0019); a private channel has no permission.
/// A thread is read, updated and deleted here too (ADR 0020): deleting it takes <c>MANAGE_THREADS</c>, and its update has its own body,
/// judged field by field (<c>FakeDiscordState.UpdateThread</c>).
/// </remarks>
internal static class ChannelRoutes
{
    /// <summary>Gets the bindings of this family, registered in <see cref="RestRoutes.Bindings"/>.</summary>
    public static IReadOnlyList<RouteBinding> Bindings { get; } =
    [
        RouteBinding.Of(
            "GET /channels/{channel_id}",
            GetChannel,
            ChannelValidators.ValidateChannelId,
            scope: RouteScope.Channel(permissions: RoutePermissions.None)
        ),
        RouteBinding.Of(
            "PATCH /channels/{channel_id}",
            ModifyChannel,
            ChannelValidators.ValidateChannelPatch,
            scope: RouteScope.Channel(permissions: RoutePermissions.ManageChannels, threadPermissions: RoutePermissions.None)
        ),
        RouteBinding.Of(
            "DELETE /channels/{channel_id}",
            DeleteChannel,
            ChannelValidators.ValidateChannelId,
            scope: RouteScope.Channel(permissions: RoutePermissions.ManageChannels, threadPermissions: RoutePermissions.ManageThreads)
        ),
        RouteBinding.Of(
            "PUT /channels/{channel_id}/permissions/{overwrite_id}",
            SetOverwrite,
            ChannelValidators.ValidateSetOverwrite,
            scope: RouteScope.Channel(permissions: RoutePermissions.ManageRoles)
        ),
        RouteBinding.Of(
            "DELETE /channels/{channel_id}/permissions/{overwrite_id}",
            DeleteOverwrite,
            ChannelValidators.ValidateOverwriteId,
            scope: RouteScope.Channel(permissions: RoutePermissions.ManageRoles)
        ),
    ];

    private static RestResult SetOverwrite(FakeRestRequest request) =>
        NoContent(request.State.SetChannelOverwrite(StateCaller.Bot, request.Scope.Id, request.GetPayload<PermissionOverwriteInput>()));

    private static RestResult DeleteOverwrite(FakeRestRequest request) =>
        NoContent(request.State.DeleteChannelOverwrite(StateCaller.Bot, request.Scope.Id, request.GetPayload<ulong>()));

    private static RestResult NoContent(StateResult<bool> result) =>
        result.IsSuccess ? RestResult.NoContent() : DiscordError.FromStateFailure(result.Failure);

    private static RestResult GetChannel(FakeRestRequest request)
    {
        var result = request.State.GetChannel(StateCaller.Bot, request.GetPayload<ulong>());
        return result.TryGetValue(out var channel) ? Render(request, channel) : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult ModifyChannel(FakeRestRequest request)
    {
        if (request.Scope.ChannelSchema == ChannelSchema.Thread)
        {
            var thread = request.State.UpdateThread(StateCaller.Bot, request.GetPayload<UpdateThreadInput>());
            return thread.TryGetValue(out var changed) ? Render(request, changed) : DiscordError.FromStateFailure(thread.Failure);
        }

        var patch = request.GetPayload<ChannelPatch>();

        // The scope step resolved the channel and the validator judged the form (phase 1). One state operation resolves the channel
        // again and applies phase 2: the rules that depend on the channel (type conversion, parent invariants, bounds of the type), then
        // commits, all under the state lock (ADR 0005, amendment 05C; ADR 0013); a field the channel's type has no use for is ignored.
        var updated = request.State.UpdateChannel(
            StateCaller.Bot,
            new UpdateChannelInput(
                patch.ChannelId,
                patch.Name,
                patch.ChangeTopic,
                patch.Topic,
                patch.Nsfw,
                patch.RateLimitPerUser,
                patch.Position,
                patch.Type,
                patch.ParentId,
                patch.ChangeParent,
                patch.Bitrate,
                patch.UserLimit,
                patch.ChangeRtcRegion,
                patch.RtcRegion,
                patch.VideoQualityMode,
                patch.DefaultAutoArchiveDuration,
                patch.DefaultThreadRateLimitPerUser,
                patch.ChangeDefaultSortOrder,
                patch.DefaultSortOrder,
                patch.DefaultForumLayout,
                patch.ChangeIcon,
                patch.IconHash,
                patch.Overwrites,
                patch.AvailableTags,
                patch.ChangeDefaultReactionEmoji,
                patch.DefaultReactionEmoji,
                patch.Flags
            )
        );
        return updated.TryGetValue(out var result) ? Render(request, result) : DiscordError.FromStateFailure(updated.Failure);
    }

    private static RestResult DeleteChannel(FakeRestRequest request)
    {
        var result = request.State.DeleteChannel(StateCaller.Bot, request.GetPayload<ulong>());
        return result.TryGetValue(out var channel) ? Render(request, channel) : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult Render(FakeRestRequest request, ChannelSnapshot channel)
    {
        // The closed union of GET, PATCH and DELETE /channels/{channel_id} (ADR 0014, § 6): the variant follows the kind, the type
        // discriminant of Discord, not "has no guild".
        if (channel.Traits.Family != ChannelFamily.Private)
        {
            return ChannelWire.RenderGuildChannel(channel);
        }

        var recipients = channel.RecipientIds.Select(request.State.FindUser).OfType<UserSnapshot>().ToList();
        return channel.Kind == ChannelKind.GroupDm
            ? RestResult.Ok(UserWire.ToGroupDmChannel(channel, recipients), FakeDiscordJsonContext.Default.PrivateGroupChannelResponse)
            : RestResult.Ok(UserWire.ToDmChannel(channel, recipients), FakeDiscordJsonContext.Default.PrivateChannelResponse);
    }
}
