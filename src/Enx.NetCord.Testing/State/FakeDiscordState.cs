using System.Collections.Immutable;
using System.Globalization;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.State;

/// <summary>
/// The single source of truth of one fake (ADR 0003): mutable entities behind one synchronous lock.
/// Every read and write runs under that lock, nothing mutable escapes (callers get snapshots or IDs),
/// and each effective mutation commits one numbered <see cref="StateChange"/>. No await, I/O,
/// serialization, user callback or dispatch happens inside the critical section. Route families add
/// their operations as further partial files.
/// </summary>
internal sealed partial class FakeDiscordState
{
    /// <summary>
    /// Default <c>@everyone</c> permissions of a new guild: Discord's default bitfield, with <c>USE_EXTERNAL_APPS</c> (bit 50), which the
    /// docs say is enabled for servers by default.
    /// </summary>
    internal const ulong DefaultEveryonePermissions = 1071698660929UL | (1UL << 50);

    private readonly Lock _gate = new();
    private readonly TimeProvider _clock;
    private readonly ISnowflakeGenerator _ids;

    // Whether the application has the privileged MESSAGE_CONTENT intent (FakeDiscordOptions.PrivilegedIntents): what the REST side of the
    // bot reads of a message (AsReadByApplication) and may forward. A Gateway session is judged on its own intents.
    private readonly bool _messageContentIntent;

    private readonly Dictionary<ulong, UserEntity> _users = [];
    private readonly Dictionary<ulong, ApplicationEntity> _applications = [];
    private readonly Dictionary<ulong, GuildEntity> _guilds = [];
    private readonly Dictionary<ulong, ChannelEntity> _channels = [];
    private readonly Dictionary<ulong, RoleEntity> _roles = [];
    private readonly Dictionary<(ulong GuildId, ulong UserId), MemberEntity> _members = [];
    private readonly Dictionary<ulong, MessageEntity> _messages = [];

    // Every ID ever assigned in this fake (explicit or generated), including deleted entities.
    private readonly HashSet<ulong> _assigned = [];

    private readonly GuildAccess _access;

    private ulong? _botId;
    private ulong? _lastAllocated;
    private long _ordinal;
    private long _lastChangeNumber;
    private ChangeSubscription? _subscriber;

    internal FakeDiscordState(TimeProvider clock, ISnowflakeGenerator ids, bool messageContentIntent = true)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(ids);
        _clock = clock;
        _ids = ids;
        _messageContentIntent = messageContentIntent;
        _access = new GuildAccess(_guilds, _channels, _members, () => _botId, IsAccessibleToBotUnderLock);
    }

    /// <summary>Gets the clock this state reads (the single source of the fake's time).</summary>
    internal TimeProvider Clock => _clock;

    /// <summary>
    /// Creates a state from public options, applying the fixed virtual clock and default generator.
    /// This is the only place the defaults are chosen: callers read <see cref="Clock"/> back instead of re-deriving it.
    /// </summary>
    internal static FakeDiscordState Create(FakeDiscordOptions? options = null) =>
        new(
            options?.TimeProvider ?? new VirtualTimeProvider(),
            options?.SnowflakeGenerator ?? new DefaultSnowflakeGenerator(),
            options is null || (options.PrivilegedIntents & GatewayIntents.MessageContent) != 0
        );

    // ----- Change flow ---------------------------------------------------------------------

    /// <summary>
    /// Subscribes the Gateway: installs an unbounded FIFO channel under the lock and returns it with the
    /// projection taken under the same lock. Only one subscriber may exist at a time. The projection writes: the due polls end and the due
    /// threads of the bot's guilds are archived first.
    /// </summary>
    internal ChangeSubscription SubscribeGateway()
    {
        lock (_gate)
        {
            if (_subscriber is not null)
            {
                throw new InvalidOperationException("The state already has a Gateway subscriber.");
            }

            var subscription = new ChangeSubscription(this, ProjectUnderLock());
            _subscriber = subscription;
            return subscription;
        }
    }

    internal void Unsubscribe(ChangeSubscription subscription)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_subscriber, subscription))
            {
                return;
            }

            _subscriber = null;
            subscription.Complete();
        }
    }

    /// <summary>
    /// Takes a detached projection of the state and its last change number (for a new session). Not a pure read: the due polls end and the
    /// due threads of the bot's guilds are archived first.
    /// </summary>
    internal StateProjection TakeProjection()
    {
        lock (_gate)
        {
            return ProjectUnderLock();
        }
    }

    // The due polls end and the due threads of the bot's guilds are archived before the last change number is read: a new session is then not
    // told of what its projection already shows.
    private StateProjection ProjectUnderLock()
    {
        DateTimeOffset? now = null;
        RunDeadlinesUnderLock(guild: null, ref now);
        if (_botId is { } joined)
        {
            foreach (var guild in _guilds.Values.Where(g => _members.ContainsKey((g.Id, joined))).OrderBy(g => g.Ordinal))
            {
                RunDeadlinesUnderLock(guild, ref now);
            }
        }

        return new(
            _lastChangeNumber,
            _botId is { } botId ? new BotIdentitySnapshot(_users[botId].ToSnapshot(), _applications[botId].ToSnapshot()) : null,
            [.. _users.Values.OrderBy(x => x.Ordinal).Select(x => x.ToSnapshot())],
            [.. _guilds.Values.OrderBy(x => x.Ordinal).Select(SnapshotOf)],
            [.. _channels.Values.OrderBy(x => x.Ordinal).Select(x => x.ToSnapshot())],
            [.. _roles.Values.OrderBy(x => x.Ordinal).Select(x => x.ToSnapshot())],
            [.. _members.Values.OrderBy(x => x.Ordinal).Select(x => x.ToSnapshot())]
        )
        {
            BotGuilds = _botId is { } bot
                ?
                [
                    .. _guilds
                        .Values.Where(g => _members.ContainsKey((g.Id, bot)))
                        .OrderBy(g => g.Ordinal)
                        .Select(g => ProjectGuildUnderLock(g, bot)),
                ]
                : [],
        };
    }

    /// <summary>Allocates the next change number. Call only under the lock, once the mutation is applied.</summary>
    private long NextChangeNumber() => ++_lastChangeNumber;

    /// <summary>
    /// Queues a committed change if the Gateway is subscribed; otherwise nothing is retained. Every change, queued or not, first wakes the waits
    /// on the messages of a channel (<see cref="SignalFactUnderLock"/>). A change of a message of an interaction (its
    /// original response or a followup, whoever made it: a token route or a channel route, bulk deletes included) also wakes the waiters of the
    /// interactions (ADR 0007, § 4), under the lock of the commit and without running them (see <see cref="SignalInteractionsObservedUnderLock"/>).
    /// A fact the bot is not told about is not queued (<see cref="IsWithheldFromBotUnderLock"/>), although it is numbered.
    /// The queued fact is completed with what its dispatch needs (<see cref="WithGatewayContextUnderLock"/>). In an operation that may change
    /// what the bot sees, it is held until the end of the commit (<see cref="TrackBotViewUnderLock"/>).
    /// </summary>
    private void Publish(StateChange change)
    {
        // Before any early return: nobody is told of some facts, but a user sees their effect.
        SignalFactUnderLock();

        if (ConcernsInteractionMessageUnderLock(change))
        {
            SignalInteractionsObservedUnderLock();
        }

        if ((_subscriber is null && _botViewCommit is null) || IsWithheldFromBotUnderLock(change))
        {
            return;
        }

        var fact = WithGatewayContextUnderLock(change);
        if (_botViewCommit is { } commit)
        {
            commit.Hold(fact);
        }
        else
        {
            _subscriber?.Write(fact);
        }
    }

    // ----- IDs, time, ordinals (call only under the lock) -----------------------------------

    private DateTimeOffset ReadClock() => _clock.GetUtcNow().ToUniversalTime();

    private long NextOrdinal() => ++_ordinal;

    private static void ValidateExplicitId(ulong? id, string parameterName)
    {
        if (id == 0)
        {
            throw new ArgumentOutOfRangeException(parameterName, id, "An explicit snowflake must be nonzero.");
        }
    }

    /// <summary>
    /// Resolves the ID of a new entity without recording it: validates an explicit ID or allocates one under
    /// the generator contract, then checks that it was never assigned. Throws before any commit.
    /// </summary>
    private ulong ResolveNewId(ulong? explicitId, DateTimeOffset now)
    {
        ulong id;
        if (explicitId is { } given)
        {
            ValidateExplicitId(given, nameof(explicitId));
            id = given;
        }
        else
        {
            id = Allocate(now);
        }

        if (_assigned.Contains(id))
        {
            throw new InvalidOperationException($"The snowflake {id} was already assigned in this fake.");
        }

        return id;
    }

    private ulong Allocate(DateTimeOffset now)
    {
        // Reached by the first allocation, often in FakeDiscord.Create: new FakeTimeProvider() starts in 2000, so the message says what to change.
        var expectedMilliseconds = Snowflake.MillisecondsOf(now)
            ?? throw new InvalidOperationException(
                $"The TimeProvider of the fake reads {now.ToString("u", CultureInfo.InvariantCulture)}, which no snowflake can encode: "
                    + "snowflake IDs hold an instant from 2015-01-01 to 2154. Give the TimeProvider a recent start date, for example "
                    + "new FakeTimeProvider(new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero))."
            );

        var id = _ids.Next(now);
        if (id == 0)
        {
            throw new InvalidOperationException("The snowflake generator returned the zero ID.");
        }

        if (_lastAllocated is { } last && id <= last)
        {
            throw new InvalidOperationException($"The snowflake generator returned {id}, which does not strictly follow {last}.");
        }

        if ((long)(id >> Snowflake.CounterBits) != expectedMilliseconds)
        {
            throw new InvalidOperationException($"The snowflake generator returned {id}, which does not encode the requested millisecond.");
        }

        _lastAllocated = id;
        return id;
    }

    // ----- Bot identity, users --------------------------------------------------------------

    /// <summary>
    /// Creates the bot user and its application, which share one ID, in one commit. Throws
    /// <see cref="InvalidOperationException"/> if the identity already exists or the ID is unavailable.
    /// </summary>
    internal BotIdentitySnapshot CreateBotIdentity(CreateBotIdentityInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.Username);
        ValidateExplicitId(input.Id, nameof(input));

        lock (_gate)
        {
            if (_botId is not null)
            {
                throw new InvalidOperationException("The bot identity already exists.");
            }

            var now = ReadClock();
            var id = ResolveNewId(input.Id, now);
            _assigned.Add(id); // user and application share this one assignment
            _botId = id;

            var user = new UserEntity(id, input.Username, NextOrdinal()) { IsBot = true };
            var application = new ApplicationEntity(id, input.ApplicationName ?? input.Username, NextOrdinal())
            {
                Description = input.ApplicationDescription ?? string.Empty,
            };
            _users.Add(id, user);
            _applications.Add(id, application);

            var identity = new BotIdentitySnapshot(user.ToSnapshot(), application.ToSnapshot());
            Publish(new BotIdentityCreated(NextChangeNumber(), identity.User, identity.Application));
            return identity;
        }
    }

    internal BotIdentitySnapshot? FindBotIdentity()
    {
        lock (_gate)
        {
            return _botId is { } id ? new BotIdentitySnapshot(_users[id].ToSnapshot(), _applications[id].ToSnapshot()) : null;
        }
    }

    internal UserSnapshot CreateUser(CreateUserInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.Username);
        ValidateExplicitId(input.Id, nameof(input));

        lock (_gate)
        {
            return AddUserUnderLock(input, ReadClock()).ToSnapshot();
        }
    }

    /// <summary>Resolves the ID, stores the user and publishes <see cref="UserCreated"/>. Call only under the lock.</summary>
    private UserEntity AddUserUnderLock(CreateUserInput input, DateTimeOffset now)
    {
        var id = ResolveNewId(input.Id, now);
        _assigned.Add(id);
        return StoreUserUnderLock(id, input);
    }

    /// <summary>Stores a user whose ID was resolved and recorded, and publishes <see cref="UserCreated"/>. Call only under the lock.</summary>
    private UserEntity StoreUserUnderLock(ulong id, CreateUserInput input)
    {
        var user = new UserEntity(id, input.Username, NextOrdinal())
        {
            GlobalName = input.GlobalName,
            AvatarHash = input.AvatarHash,
            IsBot = input.IsBot,
        };
        _users.Add(id, user);

        Publish(new UserCreated(NextChangeNumber(), user.ToSnapshot()));
        return user;
    }

    /// <summary>
    /// Creates a user and its membership of an existing guild in one commit (two ordered changes,
    /// <see cref="UserCreated"/> then <see cref="MemberAdded"/>). The member is born with what <paramref name="fixture"/> says:
    /// no <see cref="MemberUpdated"/> follows. An unknown guild, a role that is not of the guild
    /// (<see cref="StateFailureKind.UnknownRole"/>), the managed role of the bot (<see cref="StateFailureKind.ManagedRole"/>), a timed out
    /// administrator (<see cref="StateFailureKind.MissingPermissions"/>) and an invite that is not live
    /// (<see cref="StateFailureKind.UnknownInvite"/>) fail before anything is allocated or written; an unavailable ID throws before any
    /// write. With <see cref="MemberFixture.InviteCode"/> the member also gets the roles of the invite, whose administrator role refuses a
    /// timeout too, and the invite is used in the same commit (<see cref="UseInviteUnderLock"/>), between the two changes.
    /// </summary>
    internal StateResult<MemberSnapshot> CreateUserAndMember(
        StateCaller caller,
        ulong guildId,
        CreateUserInput input,
        MemberFixture? fixture = null
    )
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.Username);
        ValidateExplicitId(input.Id, nameof(input));
        fixture ??= new MemberFixture();
        fixture = fixture with { RoleIds = fixture.RoleIds?.ToArray() }; // copy: the caller's list may change under us

        lock (_gate)
        {
            var access = ResolveOperationGuildUnderLock(caller, guildId, GuildAccessProfile.Denied);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            var checkedFixture = CheckMemberFixtureUnderLock(guild, fixture);
            if (!checkedFixture.TryGetValue(out var membership))
            {
                return checkedFixture.Failure;
            }

            var now = ReadClock();
            if (CheckJoinInviteUnderLock(guild, ref membership, now, out var invite) is { } refused)
            {
                return refused;
            }

            var user = AddUserUnderLock(input, now);
            UseInviteUnderLock(invite);
            var member = StoreMemberUnderLock(guild, user.Id, membership, now);

            var snapshot = member.ToSnapshot();
            Publish(new MemberAdded(NextChangeNumber(), snapshot, user.ToSnapshot()));
            return snapshot;
        }
    }

    internal UserSnapshot? FindUser(ulong userId)
    {
        lock (_gate)
        {
            return _users.TryGetValue(userId, out var user) ? user.ToSnapshot() : null;
        }
    }

    internal ApplicationSnapshot? FindApplication(ulong applicationId)
    {
        lock (_gate)
        {
            return _applications.TryGetValue(applicationId, out var app) ? app.ToSnapshot() : null;
        }
    }

    // ----- Guilds, roles, channels, members -------------------------------------------------

    /// <summary>
    /// Creates a guild, its <c>@everyone</c> role (same ID as the guild) and its owner's membership in one commit, so no reader or
    /// subscriber can see one without the others (ADR 0004, amendment 04D: every guild has an owner, who is one of its members).
    /// Without <see cref="CreateGuildInput.OwnerId"/> the owner is a new ordinary user named <c>owner</c>, whose ID is allocated
    /// after the guild's and whose <see cref="UserCreated"/> comes first; with it, the existing user joins and nothing more is
    /// allocated. With <see cref="CreateGuildInput.WithBot"/> the bot's membership joins the same commit (and the
    /// <see cref="GuildCreated"/> fact), and, when <see cref="CreateGuildInput.BotPermissions"/> is not zero, so does the bot's managed
    /// role (ADR 0019, § 3), whose ID is allocated after the owner's: the membership itself allocates none. Throws
    /// <see cref="InvalidOperationException"/> before any commit when the bot is requested but has no identity, and
    /// <see cref="ArgumentException"/> when the bot owns a guild it does not join.
    /// </summary>
    internal StateResult<GuildCreation> CreateGuild(CreateGuildInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.Name);
        ValidateExplicitId(input.Id, nameof(input));

        lock (_gate)
        {
            if (input.OwnerId is { } givenOwner && !_users.ContainsKey(givenOwner))
            {
                return new StateFailure(StateFailureKind.UnknownUser, givenOwner);
            }

            if (input.WithBot && _botId is null)
            {
                throw new InvalidOperationException("The bot cannot join the guild: the bot identity does not exist yet.");
            }

            if (input.OwnerId is { } botOwner && botOwner == _botId && !input.WithBot)
            {
                throw new ArgumentException("The bot owns the guild, so it must join it.", nameof(input));
            }

            var now = ReadClock();
            var id = ResolveNewId(input.Id, now);

            // The owner's ID comes after the guild's, at the same instant: both are resolved before anything is recorded or written.
            ulong? syntheticOwnerId = input.OwnerId is null ? ResolveNewId(null, now) : null;
            if (syntheticOwnerId == id)
            {
                throw new InvalidOperationException($"The snowflake {id} allocated for the owner collides with the guild's explicit ID.");
            }

            ulong? botRoleId = input.WithBot && input.BotPermissions != 0 ? ResolveNewId(null, now) : null;
            if (botRoleId == id)
            {
                throw new InvalidOperationException(
                    $"The snowflake {id} allocated for the bot's role collides with the guild's explicit ID."
                );
            }

            _assigned.Add(id);
            if (syntheticOwnerId is { } newOwnerId)
            {
                _assigned.Add(newOwnerId);
            }

            if (botRoleId is { } newRoleId)
            {
                _assigned.Add(newRoleId);
            }

            var ownerId = input.OwnerId ?? syntheticOwnerId!.Value;
            var guild = new GuildEntity(id, input.Name, ownerId, NextOrdinal())
            {
                IconHash = input.IconHash,
                Description = input.Description,
                Features = DistinctFeatures(input.Features),
            };
            var everyone = new RoleEntity(id, id, "@everyone", NextOrdinal())
            {
                Permissions = input.EveryonePermissions ?? DefaultEveryonePermissions,
                Position = 0,
            };
            _guilds.Add(id, guild);
            _roles.Add(id, everyone);
            guild.RoleIds.Add(id);
            var botRole = botRoleId is { } roleId ? AddBotRoleUnderLock(guild, roleId, input.BotPermissions) : null;

            // The synthetic owner is an ordinary user, published before the guild that already counts it as a member.
            if (syntheticOwnerId is { } createdOwnerId)
            {
                StoreUserUnderLock(createdOwnerId, new CreateUserInput("owner"));
            }

            // The bot and the owner join as ordinary members (@everyone implicit, the bot with its managed role), clock-dated, with no ID
            // allocation.
            MemberSnapshot? botMember = null;
            if (input.WithBot && _botId is { } botId)
            {
                botMember = AddFoundingMemberUnderLock(guild, botId, now, botRole?.Id);
            }

            var ownerMember = botMember is not null && ownerId == _botId ? botMember : AddFoundingMemberUnderLock(guild, ownerId, now);

            var creation = new GuildCreation(SnapshotOf(guild), everyone.ToSnapshot(), ownerMember, botMember)
            {
                BotRole = botRole?.ToSnapshot(),
            };
            Publish(
                new GuildCreated(NextChangeNumber(), creation.Guild, creation.Everyone, creation.OwnerMember, creation.BotMember)
                {
                    Projection = botMember is not null && _botId is { } joinedBot ? ProjectGuildUnderLock(guild, joinedBot) : null,
                }
            );
            return creation;
        }
    }

    /// <summary>Adds the membership of a user of a guild being created: an ordinary member, no ID allocated. Call only under the lock.</summary>
    private MemberSnapshot AddFoundingMemberUnderLock(GuildEntity guild, ulong userId, DateTimeOffset now, ulong? roleId = null)
    {
        var membership = new MemberEntity(guild.Id, userId, now, NextOrdinal());
        if (roleId is { } role)
        {
            membership.RoleIds.Add(role);
        }

        _members.Add((guild.Id, userId), membership);
        guild.MemberUserIds.Add(userId);
        return membership.ToSnapshot();
    }

    /// <summary>Looks a guild up without any access control: for tests, seed and inspection, never for a handler of <c>Rest/</c>.</summary>
    internal GuildSnapshot? FindGuild(ulong guildId)
    {
        lock (_gate)
        {
            return _guilds.TryGetValue(guildId, out var guild) ? SnapshotOf(guild) : null;
        }
    }

    /// <summary>
    /// Reads the guild itself (<c>/guilds/{guild_id}</c>) for a caller. Profile <see cref="GuildAccessProfile.Hidden"/>: a guild the
    /// bot is not a member of is indistinguishable from an unknown one (<see cref="StateFailureKind.UnknownGuild"/>).
    /// </summary>
    internal StateResult<GuildSnapshot> GetGuild(StateCaller caller, ulong guildId)
    {
        lock (_gate)
        {
            var access = ResolveOperationGuildUnderLock(caller, guildId, GuildAccessProfile.Hidden);
            return access.TryGetValue(out var guild) ? SnapshotOf(guild) : access.Failure;
        }
    }

    /// <summary>
    /// Reads a channel for a caller: <see cref="StateFailureKind.UnknownChannel"/> if it does not exist,
    /// <see cref="StateFailureKind.MissingAccess"/> if it belongs to a guild the bot is not a member of, is a channel of its guild that the
    /// bot cannot access (not viewed, or a voice or stage channel without <c>CONNECT</c>), or is a private channel the bot is not part of.
    /// </summary>
    internal StateResult<ChannelSnapshot> GetChannel(StateCaller caller, ulong channelId)
    {
        lock (_gate)
        {
            var access = ResolveOperationChannelUnderLock(caller, channelId);
            return access.TryGetValue(out var channel) ? SnapshotOfChannelUnderLock(channel) : access.Failure;
        }
    }

    internal StateResult<RoleSnapshot> CreateRole(StateCaller caller, CreateRoleInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.Name);
        ValidateExplicitId(input.Id, nameof(input));

        lock (_gate)
        {
            var access = ResolveOperationGuildUnderLock(caller, input.GuildId, GuildAccessProfile.Denied);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            if (CheckPermissionsUnderLock(caller, guild, channel: null, RoutePermissions.ManageRoles) is { } refusal)
            {
                return refusal;
            }

            // Inherited permissions are those of @everyone, which the bot holds: only the bits the request names are judged.
            if (
                caller == StateCaller.Bot
                && !input.InheritEveryonePermissions
                && CheckGrantedBits(caller, input.Permissions, GuildPermissionsUnderLock(guild, BotMemberUnderLock(guild)), guild.Id)
                    is { } grant
            )
            {
                return grant;
            }

            // The limit comes before any allocation: a refusal does not consume the generator (M1-REST-08).
            if (guild.RoleIds.Count >= MaxRolesPerGuild)
            {
                return new StateFailure(StateFailureKind.MaxGuildRoles, guild.Id);
            }

            var now = ReadClock();
            var id = ResolveNewId(input.Id, now);
            var audit = PrepareAuditUnderLock(guild, AuditLogAction.RoleCreate, id, now);
            _assigned.Add(id);

            // Default: Discord puts a created role at position 1, just above @everyone, and renumbers nothing (observed, UR-024). The seed
            // stacks each role on top instead, so that the order of declaration gives a test its hierarchy.
            var position = input.Position ?? (caller == StateCaller.Fixture ? SeededRolePositionUnderLock(guild, input.AboveBot) : 1);
            var role = new RoleEntity(id, guild.Id, input.Name, NextOrdinal())
            {
                // The REST route defaults to the permissions of @everyone (guild.mdx); the seed defaults to none.
                Permissions = input.InheritEveryonePermissions ? _roles[guild.Id].Permissions : input.Permissions,
                Color = input.Colors?.Primary ?? input.Color,
                SecondaryColor = input.Colors?.Secondary,
                TertiaryColor = input.Colors?.Tertiary,
                Hoist = input.Hoist,
                Mentionable = input.Mentionable,
                IconHash = input.IconHash,
                UnicodeEmoji = input.UnicodeEmoji,
                Position = position,
            };
            _roles.Add(id, role);
            guild.RoleIds.Add(id);

            var snapshot = role.ToSnapshot();
            Publish(new RoleCreated(NextChangeNumber(), snapshot));
            RecordAuditUnderLock(audit, AuditChanges.Role(null, snapshot));
            return snapshot;
        }
    }

    internal RoleSnapshot? FindRole(ulong roleId)
    {
        lock (_gate)
        {
            return _roles.TryGetValue(roleId, out var role) ? role.ToSnapshot() : null;
        }
    }

    /// <summary>
    /// Lists the roles of a guild (<c>GET /guilds/{guild_id}/roles</c>). Profile <see cref="GuildAccessProfile.Hidden"/>: a guild the bot is
    /// not in is an unknown guild (observed, UR-001).
    /// </summary>
    internal StateResult<ImmutableArray<RoleSnapshot>> ListGuildRoles(StateCaller caller, ulong guildId)
    {
        lock (_gate)
        {
            var access = ResolveOperationGuildUnderLock(caller, guildId, GuildAccessProfile.Hidden);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            return guild.RoleIds.Select(id => _roles[id].ToSnapshot()).ToImmutableArray();
        }
    }

    // CreateGuildChannel lives in FakeDiscordState.Channels.cs.

    /// <summary>
    /// Returns the bot's DM channel with a recipient, creating it if none exists, under one lock: a recipient can never
    /// end up with two DM channels with the bot. A DM between two users is not one of them. When the channel already exists nothing is allocated, committed or published,
    /// and an explicit <see cref="CreateDmChannelInput.Id"/> is ignored. The other party is implicitly the bot: a recipient that is a bot,
    /// the bot itself included, is refused (<see cref="StateFailureKind.CannotMessageUser"/>, after
    /// <see cref="StateFailureKind.UnknownUser"/>; ADR 0014, § 2; observed for another bot, UR-003).
    /// </summary>
    internal StateResult<(ChannelSnapshot Channel, bool Created)> GetOrCreateDmChannel(CreateDmChannelInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ValidateExplicitId(input.Id, nameof(input));

        lock (_gate)
        {
            if (!_users.TryGetValue(input.RecipientId, out var recipient))
            {
                return new StateFailure(StateFailureKind.UnknownUser, input.RecipientId);
            }

            // A bot, this one included, is a known user: this refusal excludes UnknownUser (ADR 0014, § 2, invariant 3).
            if (recipient.IsBot)
            {
                return new StateFailure(StateFailureKind.CannotMessageUser, input.RecipientId);
            }

            // The channel returned shows its last message: what is due happens first.
            DateTimeOffset? instant = null;
            RunDeadlinesUnderLock(guild: null, ref instant);
            var existing = FindDmChannelUnderLock(input.RecipientId);
            if (existing is not null)
            {
                return (existing.ToSnapshot(), false);
            }

            var now = instant ?? ReadClock();
            var id = ResolveNewId(input.Id, now);
            _assigned.Add(id);

            var channel = new ChannelEntity(id, ChannelKind.Dm, NextOrdinal());
            channel.RecipientIds.Add(input.RecipientId);
            _channels.Add(id, channel);

            var snapshot = channel.ToSnapshot();
            Publish(new ChannelCreated(NextChangeNumber(), snapshot));
            return (snapshot, true);
        }
    }

    private ChannelEntity? FindDmChannelUnderLock(ulong recipientId) =>
        _channels.Values.Where(c => IsBotDm(c) && c.RecipientIds.Contains(recipientId)).OrderBy(c => c.Ordinal).FirstOrDefault();

    /// <summary>Looks a channel up without any access control: for tests, seed and inspection, never for a handler of <c>Rest/</c>.</summary>
    internal ChannelSnapshot? FindChannel(ulong channelId)
    {
        lock (_gate)
        {
            return _channels.TryGetValue(channelId, out var channel) ? channel.ToSnapshot() : null;
        }
    }

    /// <summary>Finds the bot's DM channel with the given user, if any (oldest first).</summary>
    internal ChannelSnapshot? FindDmChannel(ulong recipientId)
    {
        lock (_gate)
        {
            return FindDmChannelUnderLock(recipientId)?.ToSnapshot();
        }
    }

    /// <summary>
    /// Lists the channels of a guild by ascending ID, the only tie-break Discord documents (ADR 0013, § 4); not by position. The
    /// <see cref="StateCaller.Bot"/> caller only gets the channels it sees (ADR 0019, § 5): a voice channel it cannot connect to stays listed.
    /// </summary>
    internal StateResult<ImmutableArray<ChannelSnapshot>> ListGuildChannels(StateCaller caller, ulong guildId)
    {
        lock (_gate)
        {
            var access = ResolveOperationGuildUnderLock(caller, guildId, GuildAccessProfile.Denied);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            var channels = guild.ChannelIds.Order().Select(id => _channels[id]);
            if (caller == StateCaller.Bot)
            {
                var bot = _members[(guild.Id, _botId!.Value)];
                channels = channels.Where(channel => IsViewedUnderLock(guild, channel, bot));
            }

            return channels.Select(channel => channel.ToSnapshot()).ToImmutableArray();
        }
    }

    /// <summary>
    /// Makes an existing user join a guild. Every refusal comes before the first write, in this order: the guild, the user, a ban,
    /// an existing membership, the first role that is not of the guild, the managed role of the bot
    /// (<see cref="StateFailureKind.ManagedRole"/>), a timeout of an administrator, then an invite that is not live
    /// (<see cref="StateFailureKind.UnknownInvite"/>) or whose roles make an administrator of a timed out member. A single
    /// <see cref="MemberAdded"/> carries the member, with the roles of its invite,
    /// as born (followed by <see cref="BotJoinedGuild"/> for the bot), after the <see cref="InviteDeleted"/> of an invite this arrival used up.
    /// </summary>
    internal StateResult<MemberSnapshot> AddMember(StateCaller caller, AddMemberInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var fixture = new MemberFixture(
            input.RoleIds?.ToArray(), // copy: the caller's list may change under us
            input.Nick,
            input.TimedOutFor,
            input.JoinedAt,
            input.InviteCode
        );

        lock (_gate)
        {
            var access = ResolveOperationGuildUnderLock(caller, input.GuildId, GuildAccessProfile.Denied);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            if (!_users.TryGetValue(input.UserId, out var user))
            {
                return new StateFailure(StateFailureKind.UnknownUser, input.UserId);
            }

            if (_bans.ContainsKey((guild.Id, user.Id)))
            {
                return new StateFailure(StateFailureKind.UserBanned, user.Id);
            }

            if (_members.ContainsKey((guild.Id, user.Id)))
            {
                return new StateFailure(StateFailureKind.MemberAlreadyExists, user.Id);
            }

            var checkedFixture = CheckMemberFixtureUnderLock(guild, fixture);
            if (!checkedFixture.TryGetValue(out var membership))
            {
                return checkedFixture.Failure;
            }

            var now = ReadClock();
            if (CheckJoinInviteUnderLock(guild, ref membership, now, out var invite) is { } refused)
            {
                return refused;
            }

            if (user.Id == _botId)
            {
                // Before the guild is one of the bot's: GUILD_CREATE then shows the due threads already archived, and no THREAD_UPDATE
                // precedes it.
                DateTimeOffset? instant = now;
                RunDeadlinesUnderLock(guild, ref instant);
            }

            UseInviteUnderLock(invite);
            var member = StoreMemberUnderLock(guild, user.Id, membership, now);

            var snapshot = member.ToSnapshot();
            Publish(new MemberAdded(NextChangeNumber(), snapshot, user.ToSnapshot()));

            // The bot joined: the complete guild follows in the same commit (ADR 0009, § 5), for GUILD_CREATE.
            if (user.Id == _botId)
            {
                Publish(new BotJoinedGuild(NextChangeNumber(), ProjectGuildUnderLock(guild, user.Id)));
            }

            return snapshot;
        }
    }

    /// <summary>Looks a member up without any access control: for tests, seed and inspection, never for a handler of <c>Rest/</c>.</summary>
    internal MemberSnapshot? FindMember(ulong guildId, ulong userId)
    {
        lock (_gate)
        {
            return _members.TryGetValue((guildId, userId), out var member) ? member.ToSnapshot() : null;
        }
    }

    internal StateResult<ImmutableArray<MemberSnapshot>> ListGuildMembers(StateCaller caller, ulong guildId)
    {
        lock (_gate)
        {
            var access = ResolveOperationGuildUnderLock(caller, guildId, GuildAccessProfile.Denied);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            return guild.MemberUserIds.Select(id => _members[(guildId, id)].ToSnapshot()).ToImmutableArray();
        }
    }

    // Messages live in FakeDiscordState.Messages.cs.
}
