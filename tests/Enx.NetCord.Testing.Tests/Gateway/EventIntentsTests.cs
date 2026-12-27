using System.Globalization;
using Enx.NetCord.Testing.Gateway;
using NetCord.Gateway;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M3-04: the <see cref="EventIntents"/> table against the « List of Intents » of the pinned docs (<c>gateway.mdx</c>), transcribed below as is. The
/// filter itself is proved through the real NetCord client by the tests of each produced event; most of these events have no dispatch yet.
/// </summary>
public sealed class EventIntentsTests
{
    private const string ListOfIntents = """
        GUILDS (1 << 0)
          - GUILD_CREATE
          - GUILD_UPDATE
          - GUILD_DELETE
          - GUILD_ROLE_CREATE
          - GUILD_ROLE_UPDATE
          - GUILD_ROLE_DELETE
          - CHANNEL_CREATE
          - CHANNEL_UPDATE
          - CHANNEL_DELETE
          - CHANNEL_PINS_UPDATE
          - THREAD_CREATE
          - THREAD_UPDATE
          - THREAD_DELETE
          - THREAD_LIST_SYNC
          - THREAD_MEMBER_UPDATE
          - THREAD_MEMBERS_UPDATE *
          - STAGE_INSTANCE_CREATE
          - STAGE_INSTANCE_UPDATE
          - STAGE_INSTANCE_DELETE
          - VOICE_CHANNEL_STATUS_UPDATE
          - VOICE_CHANNEL_START_TIME_UPDATE

        GUILD_MEMBERS (1 << 1) **
          - GUILD_MEMBER_ADD
          - GUILD_MEMBER_UPDATE
          - GUILD_MEMBER_REMOVE
          - THREAD_MEMBERS_UPDATE *

        GUILD_MODERATION (1 << 2)
          - GUILD_AUDIT_LOG_ENTRY_CREATE
          - GUILD_BAN_ADD
          - GUILD_BAN_REMOVE

        GUILD_EXPRESSIONS (1 << 3)
          - GUILD_EMOJIS_UPDATE
          - GUILD_STICKERS_UPDATE
          - GUILD_SOUNDBOARD_SOUND_CREATE
          - GUILD_SOUNDBOARD_SOUND_UPDATE
          - GUILD_SOUNDBOARD_SOUND_DELETE
          - GUILD_SOUNDBOARD_SOUNDS_UPDATE

        GUILD_INTEGRATIONS (1 << 4)
          - GUILD_INTEGRATIONS_UPDATE
          - INTEGRATION_CREATE
          - INTEGRATION_UPDATE
          - INTEGRATION_DELETE

        GUILD_WEBHOOKS (1 << 5)
          - WEBHOOKS_UPDATE

        GUILD_INVITES (1 << 6)
          - INVITE_CREATE
          - INVITE_DELETE

        GUILD_VOICE_STATES (1 << 7)
          - VOICE_CHANNEL_EFFECT_SEND
          - VOICE_STATE_UPDATE

        GUILD_PRESENCES (1 << 8) **
          - PRESENCE_UPDATE

        GUILD_MESSAGES (1 << 9)
          - MESSAGE_CREATE
          - MESSAGE_UPDATE
          - MESSAGE_DELETE
          - MESSAGE_DELETE_BULK

        GUILD_MESSAGE_REACTIONS (1 << 10)
          - MESSAGE_REACTION_ADD
          - MESSAGE_REACTION_REMOVE
          - MESSAGE_REACTION_REMOVE_ALL
          - MESSAGE_REACTION_REMOVE_EMOJI

        GUILD_MESSAGE_TYPING (1 << 11)
          - TYPING_START

        DIRECT_MESSAGES (1 << 12)
          - MESSAGE_CREATE
          - MESSAGE_UPDATE
          - MESSAGE_DELETE
          - CHANNEL_PINS_UPDATE

        DIRECT_MESSAGE_REACTIONS (1 << 13)
          - MESSAGE_REACTION_ADD
          - MESSAGE_REACTION_REMOVE
          - MESSAGE_REACTION_REMOVE_ALL
          - MESSAGE_REACTION_REMOVE_EMOJI

        DIRECT_MESSAGE_TYPING (1 << 14)
          - TYPING_START

        MESSAGE_CONTENT (1 << 15) ***

        GUILD_SCHEDULED_EVENTS (1 << 16)
          - GUILD_SCHEDULED_EVENT_CREATE
          - GUILD_SCHEDULED_EVENT_UPDATE
          - GUILD_SCHEDULED_EVENT_DELETE
          - GUILD_SCHEDULED_EVENT_USER_ADD
          - GUILD_SCHEDULED_EVENT_USER_REMOVE

        AUTO_MODERATION_CONFIGURATION (1 << 20)
          - AUTO_MODERATION_RULE_CREATE
          - AUTO_MODERATION_RULE_UPDATE
          - AUTO_MODERATION_RULE_DELETE

        AUTO_MODERATION_EXECUTION (1 << 21)
          - AUTO_MODERATION_ACTION_EXECUTION

        GUILD_MESSAGE_POLLS (1 << 24)
          - MESSAGE_POLL_VOTE_ADD
          - MESSAGE_POLL_VOTE_REMOVE

        DIRECT_MESSAGE_POLLS (1 << 25)
          - MESSAGE_POLL_VOTE_ADD
          - MESSAGE_POLL_VOTE_REMOVE
        """;

    /// <summary>The intents of a private channel: the others are guild intents.</summary>
    private const GatewayIntents Direct =
        GatewayIntents.DirectMessages
        | GatewayIntents.DirectMessageReactions
        | GatewayIntents.DirectMessageTyping
        | GatewayIntents.DirectMessagePolls;

    private static readonly IReadOnlyDictionary<string, GatewayIntents> Documented = Parse();

    /// <summary>One row per event of the list, with every intent it is listed under.</summary>
    public static TheoryData<string, GatewayIntents> ListedEvents
    {
        get
        {
            var data = new TheoryData<string, GatewayIntents>();
            foreach (var (eventName, intents) in Documented)
            {
                data.Add(eventName, intents);
            }

            return data;
        }
    }

    private static Dictionary<string, GatewayIntents> Parse()
    {
        var events = new Dictionary<string, GatewayIntents>(StringComparer.Ordinal);
        var intent = default(GatewayIntents);
        foreach (var line in ListOfIntents.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith("- ", StringComparison.Ordinal))
            {
                var name = line[2..].TrimEnd(' ', '*');
                events[name] = events.GetValueOrDefault(name) | intent;
            }
            else
            {
                var shift = line[(line.IndexOf("<<", StringComparison.Ordinal) + 2)..line.IndexOf(')', StringComparison.Ordinal)];
                intent = (GatewayIntents)(1u << int.Parse(shift, CultureInfo.InvariantCulture));
            }
        }

        return events;
    }

    [Fact]
    public void ListOfIntents_Transcription_CoversEveryDocumentedBit()
    {
        var bits = Documented.Values.Aggregate(GatewayIntents.MessageContent, (all, intents) => all | intents);

        Assert.Equal(GatewayIntentRules.Documented, (ulong)bits);
        Assert.Equal(63, Documented.Count);
    }

    [Theory, Parity("intents-filter")]
    [MemberData(nameof(ListedEvents))]
    public void RequiredFor_ListedEvent_MatchesTheDocs(string eventName, GatewayIntents documented)
    {
        // Every intent the docs list the event under lets it through somewhere (guild, private channel, bot itself), and no other does.
        var guild = EventIntents.RequiredFor(eventName, inGuild: true);
        var direct = EventIntents.RequiredFor(eventName, inGuild: false);
        var self = EventIntents.RequiredFor(eventName, inGuild: true, concernsCurrentUser: true);

        Assert.NotNull(guild);
        Assert.NotNull(direct);
        Assert.Equal(documented, guild.Value | direct.Value | (self ?? default));

        // In a guild, never a DIRECT_* intent; without one, the DIRECT_* intent when the event has one.
        Assert.Equal(default, guild.Value & Direct);
        if ((documented & Direct) != 0)
        {
            Assert.Equal(documented & Direct, direct.Value);
        }
    }

    [Theory, Parity("intents-filter")]
    [InlineData("READY")]
    [InlineData("RESUMED")]
    [InlineData("RATE_LIMITED")]
    [InlineData("APPLICATION_COMMAND_PERMISSIONS_UPDATE")]
    [InlineData("CHANNEL_INFO")]
    [InlineData("ENTITLEMENT_CREATE")]
    [InlineData("ENTITLEMENT_UPDATE")]
    [InlineData("ENTITLEMENT_DELETE")]
    [InlineData("GUILD_MEMBERS_CHUNK")]
    [InlineData("SOUNDBOARD_SOUNDS")]
    [InlineData("INTERACTION_CREATE")]
    [InlineData("SUBSCRIPTION_CREATE")]
    [InlineData("SUBSCRIPTION_UPDATE")]
    [InlineData("SUBSCRIPTION_DELETE")]
    [InlineData("USER_UPDATE")]
    [InlineData("VOICE_SERVER_UPDATE")]
    public void Allows_EventNotListed_NeedsNoIntent(string eventName)
    {
        // « Any events not listed means it's not associated with an intent and will always be sent to your app. »
        Assert.DoesNotContain(eventName, Documented.Keys);
        Assert.True(EventIntents.Allows(eventName, inGuild: true, default));
        Assert.True(EventIntents.Allows(eventName, inGuild: false, default));
    }

    [Theory, Parity("intents-filter")]
    [InlineData(GatewayIntents.Guilds, false, false)]
    [InlineData(GatewayIntents.Guilds, true, true)]
    [InlineData(GatewayIntents.GuildUsers, false, true)]
    [InlineData(GatewayIntents.GuildUsers, true, true)]
    [InlineData(GatewayIntents.GuildMessages, true, false)]
    public void Allows_ThreadMembersUpdate_WithoutGuildMembersOnlyAboutTheBot(
        GatewayIntents intents,
        bool concernsCurrentUser,
        bool expected
    )
    {
        // gateway.mdx, « Caveats »; gateway-events.mdx, « Thread Members Update ».
        Assert.Equal(expected, EventIntents.Allows("THREAD_MEMBERS_UPDATE", inGuild: true, intents, concernsCurrentUser));
    }

    [Theory, Parity("intents-filter")]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void Allows_GuildMemberUpdateWithoutGuildMembers_OnlyAboutTheBot(bool concernsCurrentUser, bool expected) =>
        Assert.Equal(expected, EventIntents.Allows("GUILD_MEMBER_UPDATE", inGuild: true, GatewayIntents.Guilds, concernsCurrentUser));
}
