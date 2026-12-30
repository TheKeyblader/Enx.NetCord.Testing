using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;
using Enx.NetCord.Testing.Gateway.Dispatch;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Gateway.DispatchTestSupport;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M4-REST-08C (ADR 0023, § 7): <c>GUILD_AUDIT_LOG_ENTRY_CREATE</c> translated from the audit log facts of the state, received by the real
/// NetCord <see cref="GatewayClient"/>. The entry, its <c>guild_id</c>, the intent and <c>VIEW_AUDIT_LOG</c> are documented; that the event
/// comes after those of the action is a hypothesis, to confirm with UR-245.
/// </summary>
public sealed class AuditLogDispatchTests
{
    private const GatewayIntents Intents =
        GatewayIntents.Guilds | GatewayIntents.GuildUsers | GatewayIntents.GuildMessages | GatewayIntents.GuildModeration;

    private const string EntryCreate = "GUILD_AUDIT_LOG_ENTRY_CREATE";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<GatewayClient> StartAsync(FakeDiscord discord, GatewayIntents intents = Intents)
    {
        var client = discord.CreateGatewayClient(new() { Intents = intents });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        return client;
    }

    private static ConcurrentQueue<AuditLogEntry> RecordEntries(GatewayClient client)
    {
        var entries = new ConcurrentQueue<AuditLogEntry>();
        client.GuildAuditLogEntryCreate += entry =>
        {
            entries.Enqueue(entry);
            return default;
        };
        return entries;
    }

    /// <summary>Runs a gesture and returns the dispatches it brings, in order.</summary>
    private static async Task<RecordedGatewayFrame[]> FramesOfAsync(FakeDiscord discord, Func<Task> gesture)
    {
        await discord.Gateway.FlushAsync(Ct);
        var before = discord.Recorded.GatewayFrames.Count;
        await gesture();
        await discord.Gateway.FlushAsync(Ct);
        return [.. discord.Recorded.GatewayFrames.Skip(before).Where(frame => frame.EventName is not null)];
    }

    private static Task<RecordedGatewayFrame[]> FramesOfAsync(FakeDiscord discord, Action gesture) => FramesOfAsync(discord, () =>
        {
            gesture();
            return Task.CompletedTask;
        });

    private static string[] Events(IEnumerable<RecordedGatewayFrame> frames) => [.. frames.Select(frame => frame.EventName!)];

    private static RestRequestProperties Because(string reason) => new() { AuditLogReason = reason };

    // ----- The actions of the bot -------------------------------------------------------------

    [Fact, Parity("GUILD_AUDIT_LOG_ENTRY_CREATE"), Parity("GUILD_BAN_ADD"), Parity("GUILD_MEMBER_REMOVE"), Parity("MESSAGE_DELETE")]
    public async Task BanByTheBot_WithAReason_TellsTheEntryAfterEveryEventOfTheBan()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        guild.TextChannel("general").Message("spam", alice);
        using var client = await StartAsync(discord);
        var entries = RecordEntries(client);

        var frames = await FramesOfAsync(discord, () =>
            client.Rest.BanGuildUserAsync(guild.Id, alice, 3600, Because("raid"), cancellationToken: Ct)
        );

        Assert.Equal(["GUILD_MEMBER_REMOVE", "GUILD_BAN_ADD", "MESSAGE_DELETE", EntryCreate], Events(frames));
        var entry = Assert.Single(entries);
        Assert.Equal((guild.Id, AuditLogEvent.GuildUserBanAdd), (entry.GuildId, entry.ActionType));
        Assert.Equal((discord.ApplicationId, alice), (entry.UserId, entry.TargetId));
        Assert.Equal("raid", entry.Reason);
        Assert.Empty(entry.Changes);
        Assert.Null(entry.Options);
    }

    [Fact, Parity("GUILD_AUDIT_LOG_ENTRY_CREATE"), Parity("GUILD_MEMBER_REMOVE"), Parity("GUILD_BAN_REMOVE")]
    public async Task KickAndUnbanByTheBot_TellTheirOwnAction()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var stranger = guild.Ban(discord.Seed.User("stranger"));
        using var client = await StartAsync(discord);
        var entries = RecordEntries(client);

        Assert.Equal(
            ["GUILD_MEMBER_REMOVE", EntryCreate],
            Events(await FramesOfAsync(discord, () => client.Rest.KickGuildUserAsync(guild.Id, alice, Because("rude"), Ct)))
        );
        Assert.Equal(
            ["GUILD_BAN_REMOVE", EntryCreate],
            Events(await FramesOfAsync(discord, () => client.Rest.UnbanGuildUserAsync(guild.Id, stranger, cancellationToken: Ct)))
        );

        Assert.Equal(
            [(AuditLogEvent.GuildUserKick, alice, "rude"), (AuditLogEvent.GuildUserBanRemove, stranger, null)],
            entries.Select(entry => (entry.ActionType, entry.TargetId!.Value, entry.Reason))
        );
    }

    [Fact, Parity("GUILD_AUDIT_LOG_ENTRY_CREATE"), Parity("GUILD_BAN_ADD")]
    public async Task BulkBan_TellsOneEntryPerBannedUserAfterAllTheBans()
    {
        // One entry per user: hypothesis, UR-244.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (alice, bob) = (guild.Member("alice"), guild.Member("bob"));
        using var client = await StartAsync(discord);
        var entries = RecordEntries(client);

        var frames = await FramesOfAsync(discord, () =>
            client.Rest.BanGuildUsersAsync(guild.Id, [alice, bob], properties: Because("raid"), cancellationToken: Ct)
        );

        Assert.Equal(
            ["GUILD_MEMBER_REMOVE", "GUILD_BAN_ADD", "GUILD_MEMBER_REMOVE", "GUILD_BAN_ADD", EntryCreate, EntryCreate],
            Events(frames)
        );
        Assert.Equal([(alice, "raid"), (bob, "raid")], entries.Select(entry => (entry.TargetId!.Value, entry.Reason!)));
    }

    [Fact, Parity("GUILD_AUDIT_LOG_ENTRY_CREATE"), Parity("GUILD_MEMBER_UPDATE"), Parity("VOICE_STATE_UPDATE")]
    public async Task ModifyGuildUserAsync_NicknameRolesAndVoice_TellsTheUpdatesThenOneEntryPerAction()
    {
        // One entry per action, in the order 24, 25, 26: hypothesis, UR-244. After the updates: hypothesis, UR-245.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (given, taken) = (guild.Role("Given"), guild.Role("Taken"));
        var alice = guild.Member("alice", options: new() { RoleIds = [taken] });
        var lounge = guild.VoiceChannel("lounge");
        guild.VoiceChannel("lobby").Join(alice);
        using var client = await StartAsync(discord, Intents | GatewayIntents.GuildVoiceStates);
        var entries = RecordEntries(client);

        var frames = await FramesOfAsync(discord, () =>
            client.Rest.ModifyGuildUserAsync(
                guild.Id,
                alice,
                o =>
                {
                    o.Nickname = "Ali";
                    o.RoleIds = [given];
                    o.ChannelId = lounge.Id;
                },
                Because("rules"),
                Ct
            )
        );

        Assert.Equal(["GUILD_MEMBER_UPDATE", "VOICE_STATE_UPDATE", EntryCreate, EntryCreate, EntryCreate], Events(frames));
        Assert.Equal(
            [
                (AuditLogEvent.GuildUserUpdate, (ulong?)alice, "rules"),
                (AuditLogEvent.GuildUserRoleUpdate, alice, "rules"),
                (AuditLogEvent.GuildUserMove, null, "rules"),
            ],
            entries.Select(entry => (entry.ActionType, entry.TargetId, entry.Reason!))
        );
        var (update, roles, move) = (entries.ElementAt(0), entries.ElementAt(1), entries.ElementAt(2));
        Assert.Equal(
            (null, "Ali"),
            (update.Changes["nick"].WithValues<string>().OldValue, update.Changes["nick"].WithValues<string>().NewValue)
        );
        Assert.Equal(["$add", "$remove"], roles.Changes.Keys.Order(StringComparer.Ordinal));
        Assert.Empty(move.Changes);
        Assert.Equal((lounge.Id, 1), (move.Options!.ChannelId, move.Options.Count));
    }

    [Fact, Parity("GUILD_AUDIT_LOG_ENTRY_CREATE"), Parity("MESSAGE_DELETE")]
    public async Task DeleteMessageAsync_TwiceInARow_TellsTheEntryOnceWithItsFirstCount()
    {
        // "subsequent updates currently do not fire a Gateway event" (audit-log.mdx); what merges and for how long: hypothesis, UR-244.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var (first, second) = (general.Message("one", alice), general.Message("two", alice));
        using var client = await StartAsync(discord);
        var entries = RecordEntries(client);

        Assert.Equal(
            ["MESSAGE_DELETE", EntryCreate],
            Events(await FramesOfAsync(discord, () => client.Rest.DeleteMessageAsync(general.Id, first, cancellationToken: Ct)))
        );
        Assert.Equal(
            ["MESSAGE_DELETE"],
            Events(await FramesOfAsync(discord, () => client.Rest.DeleteMessageAsync(general.Id, second, cancellationToken: Ct)))
        );

        var told = Assert.Single(entries);
        Assert.Equal((AuditLogEvent.MessageDelete, alice), (told.ActionType, told.TargetId!.Value));
        Assert.Equal((general.Id, 1), (told.Options!.ChannelId, told.Options.Count));

        // The entry the route returns did take the second deletion.
        var read = Assert.Single(await client.Rest.GetGuildAuditLogAsync(guild.Id).ToListAsync(Ct));
        Assert.Equal((told.Id, 2), (read.Id, read.Options!.Count));
    }

    [Fact, Parity("GUILD_AUDIT_LOG_ENTRY_CREATE"), Parity("GET /guilds/{guild_id}/audit-logs")]
    public async Task Kick_WhenItsEventsArrive_TheEntryIsAlreadyReadable()
    {
        // Discord may be late; the fake never is (ADR 0023, § 7).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var client = await StartAsync(discord);
        var read = new ConcurrentQueue<(string Event, ulong Entry)>();
        client.GuildUserRemove += _ => ReadAsync("removed");
        var entries = RecordEntries(client);
        client.GuildAuditLogEntryCreate += _ => ReadAsync("entry");

        async ValueTask ReadAsync(string name)
        {
            foreach (var entry in await client.Rest.GetGuildAuditLogAsync(guild.Id).ToListAsync(Ct))
            {
                read.Enqueue((name, entry.Id));
            }
        }

        await client.Rest.KickGuildUserAsync(guild.Id, alice, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var id = Assert.Single(entries).Id;
        Assert.Equal([("entry", id), ("removed", id)], read.Order());
    }

    // ----- The gestures of the seed -----------------------------------------------------------

    [Fact, Parity("GUILD_AUDIT_LOG_ENTRY_CREATE"), Parity("GUILD_BAN_ADD"), Parity("GUILD_MEMBER_REMOVE")]
    public async Task SeedGestures_TellAnEntryOnlyWhenTheyNameTheirModerator()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var moderator = guild.Member("moderator");
        var (alice, bob, carol, dave) = (guild.Member("alice"), guild.Member("bob"), guild.Member("carol"), guild.Member("dave"));
        using var client = await StartAsync(discord);
        var entries = RecordEntries(client);

        Assert.Equal(["GUILD_MEMBER_REMOVE", "GUILD_BAN_ADD"], Events(await FramesOfAsync(discord, () => guild.Ban(alice, "spam"))));
        Assert.Equal(["GUILD_MEMBER_REMOVE"], Events(await FramesOfAsync(discord, () => guild.RemoveMember(bob))));
        Assert.Empty(entries);

        Assert.Equal(
            ["GUILD_MEMBER_REMOVE", "GUILD_BAN_ADD", EntryCreate],
            Events(await FramesOfAsync(discord, () => guild.Ban(carol, "spam", moderator)))
        );
        Assert.Equal(["GUILD_MEMBER_REMOVE", EntryCreate], Events(await FramesOfAsync(discord, () => guild.RemoveMember(dave, moderator))));
        Assert.Equal(
            [(AuditLogEvent.GuildUserBanAdd, moderator, carol, "spam"), (AuditLogEvent.GuildUserKick, moderator, dave, null)],
            entries.Select(entry => (entry.ActionType, entry.UserId!.Value, entry.TargetId!.Value, entry.Reason))
        );
    }

    // ----- Invites, webhooks and threads ------------------------------------------------------

    [Fact, Parity("GUILD_AUDIT_LOG_ENTRY_CREATE")]
    public async Task InviteWebhookAndThread_ByTheBot_TellTheEntryLast()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var client = await StartAsync(discord, Intents | GatewayIntents.GuildInvites | GatewayIntents.GuildWebhooks);
        var rest = client.Rest;
        string code = null!;
        ulong webhook = 0;
        ulong thread = 0;
        (Func<Task> Gesture, string[] Events)[] gestures =
        [
            (async () => code = (await rest.CreateGuildChannelInviteAsync(general.Id, cancellationToken: Ct)).Code, ["INVITE_CREATE"]),
            (() => rest.DeleteInviteAsync(code, cancellationToken: Ct), ["INVITE_DELETE"]),
            (async () => webhook = (await rest.CreateWebhookAsync(general.Id, new("hook"), cancellationToken: Ct)).Id, ["WEBHOOKS_UPDATE"]),
            (() => rest.DeleteWebhookAsync(webhook, cancellationToken: Ct), ["WEBHOOKS_UPDATE"]),
            (
                async () =>
                    thread = (
                        await rest.CreateGuildThreadAsync(
                            general.Id,
                            new GuildThreadProperties("topic") { ChannelType = ChannelType.PublicGuildThread },
                            cancellationToken: Ct
                        )
                    ).Id,
                ["THREAD_CREATE", "THREAD_MEMBERS_UPDATE", "MESSAGE_CREATE"]
            ),
            (
                () => rest.ModifyGuildChannelAsync(thread, o => o.Name = "renamed", cancellationToken: Ct),
                ["THREAD_UPDATE", "MESSAGE_CREATE"]
            ),
            (() => rest.DeleteChannelAsync(thread, cancellationToken: Ct), ["THREAD_DELETE"]),
        ];

        foreach (var (gesture, events) in gestures)
        {
            var frames = await FramesOfAsync(discord, gesture);
            Assert.Equal([.. events, EntryCreate], Events(frames));
        }
    }

    [Fact, Parity("GUILD_AUDIT_LOG_ENTRY_CREATE"), Parity("INVITE_CREATE"), Parity("INVITE_DELETE")]
    public async Task SeedInvites_TellTheEntryOfTheInviterAndOfTheModeratorOnly()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var (alice, moderator) = (guild.Member("alice"), guild.Member("moderator"));
        using var client = await StartAsync(discord, GatewayIntents.GuildModeration | GatewayIntents.GuildInvites);
        var entries = RecordEntries(client);
        var (first, second) = ("", "");

        // An invite always names its inviter; its deletion names someone only when asked to.
        Assert.Equal(["INVITE_CREATE", EntryCreate], Events(await FramesOfAsync(discord, () =>
                {
                    first = general.Invite(alice);
                })));
        Assert.Equal(["INVITE_DELETE"], Events(await FramesOfAsync(discord, () => guild.DeleteInvite(first))));
        Assert.Equal(["INVITE_CREATE", EntryCreate], Events(await FramesOfAsync(discord, () =>
                {
                    second = general.Invite(alice);
                })));
        Assert.Equal(
            ["INVITE_DELETE", EntryCreate],
            Events(await FramesOfAsync(discord, () => guild.DeleteInvite(second, moderator, "stale")))
        );
        Assert.Equal(
            [
                (AuditLogEvent.InviteCreate, alice, null),
                (AuditLogEvent.InviteCreate, alice, null),
                (AuditLogEvent.InviteDelete, moderator, "stale"),
            ],
            entries.Select(entry => (entry.ActionType, entry.UserId!.Value, entry.Reason))
        );
    }

    [Fact, Parity("GUILD_AUDIT_LOG_ENTRY_CREATE")]
    public async Task WebhookEntries_NeverCarryItsToken()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var client = await StartAsync(discord, GatewayIntents.GuildModeration | GatewayIntents.GuildWebhooks);
        var entries = RecordEntries(client);

        var webhook = await client.Rest.CreateWebhookAsync(general.Id, new("hook"), cancellationToken: Ct);
        await client.Rest.ModifyWebhookAsync(webhook.Id, o => o.Name = "renamed", cancellationToken: Ct);
        await client.Rest.DeleteWebhookAsync(webhook.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        // The frames as sent, which nothing masks, then the public journal.
        Assert.Equal(
            [AuditLogEvent.WebhookCreate, AuditLogEvent.WebhookUpdate, AuditLogEvent.WebhookDelete],
            entries.Select(entry => entry.ActionType)
        );
        Assert.NotEmpty(webhook.Token);
        Assert.All(entries, entry => Assert.DoesNotContain("token", entry.Changes.Keys));
        Assert.All(discord.GatewayServer.Frames.Snapshot(), frame => AssertWithoutToken(frame.ReadPayload()));
        Assert.All(discord.Recorded.GatewayFrames, frame => AssertWithoutToken(frame.Data));

        void AssertWithoutToken(JsonElement? json) =>
            Assert.DoesNotContain(webhook.Token, json?.GetRawText() ?? "", StringComparison.Ordinal);
    }

    // ----- The shape --------------------------------------------------------------------------

    [Theory, Parity("GUILD_AUDIT_LOG_ENTRY_CREATE")]
    [InlineData("spam")]
    [InlineData(null)]
    public async Task Entry_RawShape_IsTheEntryOfTheRouteWithItsGuild(string? reason)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (moderator, alice) = (guild.Member("moderator"), guild.Member("alice"));
        using var client = await StartAsync(discord, GatewayIntents.GuildModeration);

        var frames = await FramesOfAsync(discord, () => guild.RemoveMember(alice, moderator, reason));
        await client.Rest.GetGuildAuditLogAsync(guild.Id).ToListAsync(Ct);

        // The entry alone: none of the objects the route links to it.
        var data = Assert.Single(frames).Data!.Value;
        var route = Assert.Single(discord.Recorded.Requests[^1].ResponseBody!.Value.GetProperty("audit_log_entries").EnumerateArray());
        string[] names = ["guild_id", "id", "action_type", "user_id", "target_id", .. reason is null ? Array.Empty<string>() : ["reason"]];
        Assert.Equal(names, Names(data));
        Assert.Equal(Id(guild.Id), data.GetProperty("guild_id").GetString());
        Assert.Equal(names[1..], Names(route));
        Assert.All(names[1..], name => Assert.True(JsonElement.DeepEquals(route.GetProperty(name), data.GetProperty(name))));
    }

    [Fact, Parity("GUILD_AUDIT_LOG_ENTRY_CREATE")]
    public async Task Entry_WithChangesOrOptions_CarriesThoseOfTheRoute()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var (moderator, alice, role) = (guild.Member("moderator"), guild.Member("alice"), guild.Role("VIPs"));
        var message = general.Message("spam", alice);
        using var client = await StartAsync(discord, GatewayIntents.GuildModeration);

        var frames = await FramesOfAsync(discord, () =>
        {
            guild.SetMemberNickname(alice, "Ali", moderator);
            guild.SetMemberRoles(alice, [role], moderator);
            general.DeleteMessage(message, moderator);
        });
        await client.Rest.GetGuildAuditLogAsync(guild.Id).ToListAsync(Ct);

        // The route returns the latest entry first.
        var route = discord.Recorded.Requests[^1].ResponseBody!.Value.GetProperty("audit_log_entries").EnumerateArray().Reverse().ToArray();
        string[] names = ["changes", "changes", "options"];
        Assert.Equal((names.Length, names.Length), (frames.Length, route.Length));
        Assert.All(names, (name, i) =>
        {
            var data = frames[i].Data!.Value;
            Assert.Equal(["guild_id", .. Names(route[i])], Names(data));
            Assert.True(JsonElement.DeepEquals(route[i].GetProperty(name), data.GetProperty(name)));
        });
        Assert.Equal("""[{"key":"nick","new_value":"Ali"}]""", frames[0].Data!.Value.GetProperty("changes").GetRawText());
    }

    [Fact, Parity("GUILD_AUDIT_LOG_ENTRY_CREATE")]
    public void CreateOf_EntryWithoutTarget_WritesANullTarget()
    {
        // target_id is nullable, not optional (audit-log.mdx, « Audit Log Entry Structure »).
        var dispatch = AuditLogDispatches.CreateOf(
            new(1, new(10, GuildId: 20, Action: 26, AuthorId: 30, null, null, DateTimeOffset.UnixEpoch))
        );

        using var document = JsonDocument.Parse(dispatch.Data);
        Assert.Equal((EntryCreate, (ulong?)20), (dispatch.EventName, dispatch.GuildId));
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("target_id").ValueKind);
    }

    // ----- Who receives it --------------------------------------------------------------------

    [Fact, Parity("GUILD_AUDIT_LOG_ENTRY_CREATE"), Parity("intents-filter")]
    public async Task Entry_IsToldUnderGuildModerationOnly()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (moderator, alice) = (guild.Member("moderator"), guild.Member("alice"));
        using var with = await StartAsync(discord, GatewayIntents.GuildModeration);
        using var without = await StartAsync(discord, GatewayIntents.All & ~GatewayIntents.GuildModeration);
        var (told, silent) = (RecordEntries(with), RecordEntries(without));

        guild.RemoveMember(alice, moderator);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Single(told);
        Assert.Empty(silent);
    }

    [Fact, Parity("GUILD_AUDIT_LOG_ENTRY_CREATE")]
    public async Task Entry_IsToldUnderTheDefaultIntentsOfNetCord()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (moderator, alice) = (guild.Member("moderator"), guild.Member("alice"));
        using var client = discord.CreateGatewayClient();
        var entries = RecordEntries(client);
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        guild.RemoveMember(alice, moderator);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Single(entries);
    }

    [Fact, Parity("GUILD_AUDIT_LOG_ENTRY_CREATE"), Parity("membership-filter")]
    public async Task Entry_GuildWithoutTheBot_IsNotTold()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        var moderator = guild.Member("moderator");
        elsewhere.Member(moderator);
        var alice = elsewhere.Member("alice");
        using var client = await StartAsync(discord);

        Assert.Empty(await FramesOfAsync(discord, () => elsewhere.Ban(alice, moderatorId: moderator)));

        // The kick of the bot itself: it has left when the entry is written.
        Assert.Equal(
            ["GUILD_DELETE", "GUILD_MEMBER_REMOVE"],
            Events(await FramesOfAsync(discord, () => guild.RemoveMember(discord.ApplicationId, moderator)))
        );
    }

    [Fact, Parity("GUILD_AUDIT_LOG_ENTRY_CREATE"), Parity("resume-replay"), Parity("RESUME")]
    public async Task ResumeAsync_KickWhileDetached_ReplaysTheEntry()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (moderator, alice) = (guild.Member("moderator"), guild.Member("alice"));
        using var client = await StartAsync(discord);
        var entries = RecordEntries(client);
        var (sessionId, sequence) = (client.SessionId!, client.SequenceNumber);

        await client.CloseAsync((WebSocketCloseStatus)4000, cancellationToken: Ct);
        guild.RemoveMember(alice, moderator, "rude");
        await client.ResumeAsync(sessionId, sequence, Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(["GUILD_MEMBER_REMOVE", EntryCreate], Events(discord.Recorded.GatewayFrames.Where(frame => frame.IsReplay)));
        Assert.Equal("rude", Assert.Single(entries).Reason);
    }
}
