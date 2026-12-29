namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>The scenarios the tool knows. Registered by hand: no discovery by reflection.</summary>
internal sealed class ScenarioCatalog
{
    private readonly IReadOnlyList<IProbeScenario> _scenarios;

    /// <summary>Creates a catalog of the given scenarios (tests pass their own).</summary>
    public ScenarioCatalog(IEnumerable<IProbeScenario> scenarios) => _scenarios = [.. scenarios.OrderBy(s => s.Id, StringComparer.Ordinal)];

    /// <summary>The scenarios of the repository.</summary>
    public static ScenarioCatalog Default { get; } =
        new([
            new Ur001GuildVisibility(),
            new Ur002BotGuild(),
            new Ur003Users(),
            new Ur004PatchChannel(),
            new Ur005InteractionRules(),
            new Ur008CategoryParent(),
            new Ur009Positions(),
            new Ur010ChannelBounds(),
            new Ur011Messages(),
            new Ur014Reactions(),
            new Ur016GuildSettings(),
            new Ur017Pins(),
            new Ur019Members(),
            new Ur023SystemMessageDelete(),
            new Ur024Roles(),
            new Ur025CurrentUserGuilds(),
            new Ur027Bans(),
            new Ur028MembersSearch(),
            new Ur030SelfTimeout(),
            new Ur033InteractionPayload(),
            new Ur048ApplicationCommands(),
            new Ur049CommandScope(),
            new Ur051CommandLimits(),
            new Ur052FollowupTypeAndTokenScope(),
            new Ur077CustomReactions(),
            new Ur078GuildEmojis(),
            new Ur079ApplicationEmojis(),
            new Ur080GuildStickers(),
            new Ur081ExpressionEvents(),
            new Ur039GatewaySession(),
            new Ur041InteractionCallback(),
            new Ur042InteractionMessageRules(),
            new Ur043DeletedChannelTokenRoutes(),
            new Ur044EphemeralDispatches(),
            new Ur088InviteBounds(),
            new Ur089OwnGestures(),
            new Ur092GuildUpdate(),
            new Ur125UserInstall(),
            new Ur135InstalledWithoutBot(),
            new Ur144GatewayCommands(),
            new Ur145VoiceByMemberPatch(),
            new Ur150Presences(),
            new Ur128MessageContent(),
            new Ur153Replies(),
            new Ur161ReplyPingAfterEdit(),
            new Ur162InvalidUnicode(),
            new Ur163ComponentsMentions(),
            new Ur176GuildFeatures(),
            new Ur192PermissionRefusals(),
            new Ur193ManagedRoleOverwrites(),
            new Ur194RenderedPermissions(),
            new Ur204ThreadCreation(),
            new Ur205ThreadMembers(),
            new Ur206ThreadArchiving(),
            new Ur207ThreadDeletionAndForums(),
            new Ur208ThreadWebhooks(),
            new Ur209OverwriteGrants(),
            new Ur210MentionsVoiceAndEvents(),
            new Ur212OverwriteEdgeCases(),
            new Ur213MessagePermissions(),
            new Ur214HiddenChannels(),
            new Ur215ThreadRefusals(),
            new Ur216InvitePermissions(),
            new Ur223ThreadArchivalEdgeCases(),
            new Ur225ForumEdgeCases(),
            new Ur226MissingFileComponent(),
            new Ur228ThreadListSync(),
            new Ur231ArchivedThreadTokens(),
            new Ur104PollBounds(),
            new Ur233Polls(),
            new Ur230DirectMessagesInvitesEmojis(),
        ]);

    /// <summary>Every scenario, by identifier.</summary>
    public IReadOnlyList<IProbeScenario> All => _scenarios;

    /// <summary>Finds a scenario by its exact identifier.</summary>
    public IProbeScenario? Find(string id) => _scenarios.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal));
}
