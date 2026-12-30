using System.Net.WebSockets;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Gateway.DispatchTestSupport;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M4-REST-05E (ADR 0019, § 7): what the Gateway tells a bot that does not see a channel, or lacks the permission an event is reserved to.
/// Obfuscation is documented (<c>channel.mdx</c>, "Obfuscated Channels"); a <c>CHANNEL_UPDATE</c> on the loss of the view, the silence of the
/// messages, reactions, poll votes, pins and typing, the values of the reduced fields and the order of the events are hypotheses.
/// </summary>
public sealed class ChannelVisibilityTests
{
    private const GatewayIntents Intents =
        GatewayIntents.Guilds
        | GatewayIntents.GuildUsers
        | GatewayIntents.GuildModeration
        | GatewayIntents.GuildInvites
        | GatewayIntents.GuildVoiceStates
        | GatewayIntents.GuildWebhooks
        | GatewayIntents.GuildScheduledEvents
        | GatewayIntents.AutoModerationConfiguration
        | GatewayIntents.AutoModerationExecution
        | GatewayIntents.GuildMessages
        | GatewayIntents.GuildMessageReactions
        | GatewayIntents.GuildMessagePolls
        | GatewayIntents.GuildMessageTyping;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<GatewayClient> StartAsync(FakeDiscord discord)
    {
        var client = discord.CreateGatewayClient(new() { Intents = Intents });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        return client;
    }

    /// <summary>
    /// Runs a gesture and returns the dispatches it brings, in order; a channel event tells its channel and its form, a thread list sync its
    /// channels.
    /// </summary>
    private static Task<string[]> DispatchesOfAsync(FakeDiscord discord, Action gesture) => DispatchesOfAsync(discord, () =>
        {
            gesture();
            return Task.CompletedTask;
        });

    private static async Task<string[]> DispatchesOfAsync(FakeDiscord discord, Func<Task> gesture)
    {
        await discord.Gateway.FlushAsync(Ct);
        var before = discord.Recorded.GatewayFrames.Count;
        await gesture();
        await discord.Gateway.FlushAsync(Ct);
        return [.. discord.Recorded.GatewayFrames.Skip(before).Where(frame => frame.EventName is not null).Select(Describe)];
    }

    private static string Describe(RecordedGatewayFrame frame) =>
        frame.EventName switch
        {
            "CHANNEL_CREATE" or "CHANNEL_UPDATE" or "CHANNEL_DELETE" =>
                $"{frame.EventName} {frame.Data!.Value.GetProperty("id").GetString()} "
                    + (IsObfuscated(frame.Data.Value) ? "hidden" : frame.Data.Value.GetProperty("name").GetString()),
            "THREAD_LIST_SYNC" => ListSync([
                .. frame.Data!.Value.GetProperty("channel_ids").EnumerateArray().Select(id => ulong.Parse(id.GetString()!)),
            ]),
            _ => frame.EventName!,
        };

    private static string ListSync(params ulong[] channelIds) => $"THREAD_LIST_SYNC {string.Join(',', channelIds)}";

    private static bool IsObfuscated(JsonElement channel) => (channel.GetProperty("flags").GetInt32() & (1 << 17)) != 0;

    private static IGuildChannel Cached(GatewayClient client, ulong guildId, ulong channelId) =>
        client.Cache.Guilds[guildId].Channels[channelId];

    // ----- Obfuscation ----------------------------------------------------------------------

    [Fact, Parity("channel-visibility"), Parity("GUILD_CREATE")]
    public async Task GuildCreate_ChannelsTheBotCannotSee_AreObfuscatedInTheCacheAndOmittedByRest()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var open = guild.TextChannel("open");
        var staff = guild.Category("staff");
        staff.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);
        var secret = staff.TextChannel("secret");
        var locked = guild.VoiceChannel("locked");
        locked.SetPermissionOverwrite(guild.Id, deny: Permissions.Connect);
        using var client = await StartAsync(discord);

        Assert.IsType<TextGuildChannel>(Cached(client, guild.Id, open.Id));
        Assert.IsType<VoiceGuildChannel>(Cached(client, guild.Id, locked.Id)); // seen, although the bot cannot reach it
        Assert.IsType<ObfuscatedGuildChannel>(Cached(client, guild.Id, staff.Id));
        var hidden = Assert.IsType<ObfuscatedGuildChannel>(Cached(client, guild.Id, secret.Id));
        Assert.Equal(("___hidden___", ChannelType.TextGuildChannel, staff.Id), (hidden.Name, hidden.Type, hidden.ParentId));
        var overwrite = Assert.Single(hidden.PermissionOverwrites).Value;
        Assert.Equal((guild.Id, PermissionOverwriteType.Role), (overwrite.Id, overwrite.Type));
        Assert.Equal((default, Permissions.ViewChannel), (overwrite.Allowed, overwrite.Denied));

        var listed = await client.Rest.GetGuildChannelsAsync(guild.Id, cancellationToken: Ct);
        Assert.Equal([open.Id, locked.Id], listed.Select(channel => channel.Id));
    }

    [Fact, Parity("channel-visibility"), Parity("GUILD_CREATE")]
    public async Task GuildCreate_RawObfuscatedChannel_KeepsOnlyWhatTheDocsKeep()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var category = guild.Category("category");
        var options = new SeededChannelOptions
        {
            Topic = "plans",
            Nsfw = true,
            Slowmode = 30,
            Position = 7,
        };
        var secret = category.TextChannel("secret", options: options);
        var alice = guild.Member("alice");
        secret.Pin(secret.Message("hello", alice), alice);
        secret.SetPermissionOverwrite(alice, allow: Permissions.ViewChannel);
        secret.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel | Permissions.SendMessages);
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.Guilds);

        var d = await ReceiveDispatchAsync(connection, "GUILD_CREATE");

        var channel = Assert.Single(d.GetProperty("channels").EnumerateArray(), c => c.GetProperty("id").GetString() == Id(secret.Id));
        Assert.Equal(1 << 17, channel.GetProperty("flags").GetInt32());
        Assert.Equal("___hidden___", channel.GetProperty("name").GetString());
        Assert.Equal((0, 7), (channel.GetProperty("type").GetInt32(), channel.GetProperty("position").GetInt32()));
        Assert.Equal(Id(category.Id), channel.GetProperty("parent_id").GetString());
        var overwrite = Assert.Single(channel.GetProperty("permission_overwrites").EnumerateArray());
        Assert.Equal(
            (Id(guild.Id), 0, "0", "1024"),
            (
                overwrite.GetProperty("id").GetString(),
                overwrite.GetProperty("type").GetInt32(),
                overwrite.GetProperty("allow").GetString(),
                overwrite.GetProperty("deny").GetString()
            )
        );

        // Hypothesis: « nulled or reduced » without a list.
        Assert.Equal(JsonValueKind.Null, channel.GetProperty("topic").ValueKind);
        Assert.Equal(JsonValueKind.Null, channel.GetProperty("last_message_id").ValueKind);
        Assert.False(channel.TryGetProperty("last_pin_timestamp", out _));
        Assert.False(channel.GetProperty("nsfw").GetBoolean());
        Assert.Equal(0, channel.GetProperty("rate_limit_per_user").GetInt32());
    }

    [Fact, Parity("GUILD_CREATE"), Parity("CHANNEL_UPDATE")]
    public async Task ObfuscatedChannel_EveryFamily_IsReadByNetCord()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        guild.SetRolePermissions(guild.Id, default);
        ulong[] ids =
        [
            guild.Category("category").Id,
            guild.TextChannel("text").Id,
            guild.AnnouncementChannel("news").Id,
            guild.VoiceChannel("voice").Id,
            guild.StageChannel("stage").Id,
            guild.ForumChannel("forum").Id,
            guild.MediaChannel("media").Id,
        ];
        using var client = await StartAsync(discord);

        Assert.All(ids, id => Assert.IsType<ObfuscatedGuildChannel>(Cached(client, guild.Id, id)));

        // The whole guild comes back at once: the channels by ascending ID, the category last, then the threads of those that can have some.
        var events = await DispatchesOfAsync(discord, () => guild.SetRolePermissions(guild.Id, Permissions.ViewChannel));
        Assert.Equal(
            [
                "GUILD_ROLE_UPDATE",
                $"CHANNEL_UPDATE {ids[1]} text",
                $"CHANNEL_UPDATE {ids[2]} news",
                $"CHANNEL_UPDATE {ids[3]} voice",
                $"CHANNEL_UPDATE {ids[4]} stage",
                $"CHANNEL_UPDATE {ids[5]} forum",
                $"CHANNEL_UPDATE {ids[6]} media",
                $"CHANNEL_UPDATE {ids[0]} category",
                ListSync(ids[1], ids[2], ids[5], ids[6]),
            ],
            events
        );
        Assert.All(ids, id => Assert.IsNotType<ObfuscatedGuildChannel>(Cached(client, guild.Id, id)));
    }

    [Fact, Parity("CHANNEL_CREATE"), Parity("CHANNEL_UPDATE"), Parity("CHANNEL_DELETE")]
    public async Task ChannelEvents_OfAnUnseenChannel_AreDispatchedObfuscated()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var staff = guild.Category("staff");
        staff.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);
        using var client = await StartAsync(discord);

        SeededTextChannel? secret = null;
        var created = await DispatchesOfAsync(discord, () => secret = staff.TextChannel("secret"));
        Assert.Equal([$"CHANNEL_CREATE {secret!.Id} hidden"], created);
        Assert.IsType<ObfuscatedGuildChannel>(Cached(client, guild.Id, secret.Id));

        var renamed = await DispatchesOfAsync(discord, () =>
            discord.State.UpdateChannel(StateCaller.Fixture, new UpdateChannelInput(secret.Id, Name: "renamed"))
        );
        Assert.Equal([$"CHANNEL_UPDATE {secret.Id} hidden"], renamed);

        var deleted = await DispatchesOfAsync(discord, () => discord.State.DeleteChannel(StateCaller.Fixture, secret.Id));
        Assert.Equal([$"CHANNEL_DELETE {secret.Id} hidden"], deleted);
        Assert.DoesNotContain(secret.Id, client.Cache.Guilds[guild.Id].Channels.Keys);
    }

    // ----- Loss and return of the view ------------------------------------------------------

    [Fact, Parity("channel-visibility"), Parity("CHANNEL_UPDATE")]
    public async Task Overwrite_HidesThenShowsAChannel_OneUpdateEach()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var general = guild.TextChannel("general");
        using var client = await StartAsync(discord);

        Assert.Equal(
            [$"CHANNEL_UPDATE {general.Id} hidden"],
            await DispatchesOfAsync(discord, () => general.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel))
        );
        Assert.IsType<ObfuscatedGuildChannel>(Cached(client, guild.Id, general.Id));

        Assert.Equal(
            [$"CHANNEL_UPDATE {general.Id} general", ListSync(general.Id)],
            await DispatchesOfAsync(discord, () => general.SetPermissionOverwrite(discord.ApplicationId, allow: Permissions.ViewChannel))
        );
        Assert.Equal("general", Assert.IsType<TextGuildChannel>(Cached(client, guild.Id, general.Id)).Name);
        Assert.Equal(2, Cached(client, guild.Id, general.Id).PermissionOverwrites.Count);

        Assert.Equal(
            [$"CHANNEL_UPDATE {general.Id} hidden"],
            await DispatchesOfAsync(discord, () => general.RemovePermissionOverwrite(discord.ApplicationId))
        );
    }

    [Fact, Parity("channel-visibility"), Parity("CHANNEL_UPDATE")]
    public async Task ChildOverwrite_ShowsAChannelOfAHiddenCategory_TheCategoryFollows()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var staff = guild.Category("staff");
        staff.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);
        var first = staff.TextChannel("first");
        var second = staff.TextChannel("second");
        using var client = await StartAsync(discord);

        // Documented: the parent category that was also obfuscated gets its own update.
        Assert.Equal(
            [$"CHANNEL_UPDATE {second.Id} second", $"CHANNEL_UPDATE {staff.Id} staff", ListSync(second.Id)],
            await DispatchesOfAsync(discord, () => second.SetPermissionOverwrite(guild.Id, allow: Permissions.ViewChannel))
        );
        Assert.IsType<CategoryGuildChannel>(Cached(client, guild.Id, staff.Id));
        Assert.IsType<ObfuscatedGuildChannel>(Cached(client, guild.Id, first.Id));

        // The category is already seen through the second channel: nothing more is told about it.
        Assert.Equal(
            [$"CHANNEL_UPDATE {first.Id} first", ListSync(first.Id)],
            await DispatchesOfAsync(discord, () => first.SetPermissionOverwrite(guild.Id, allow: Permissions.ViewChannel))
        );

        // It goes with the last channel seen in it, deleted or hidden.
        await DispatchesOfAsync(discord, () => first.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel));
        Assert.Equal(
            [$"CHANNEL_DELETE {second.Id} second", $"CHANNEL_UPDATE {staff.Id} hidden"],
            await DispatchesOfAsync(discord, () => discord.State.DeleteChannel(StateCaller.Fixture, second.Id))
        );
    }

    [Fact, Parity("CHANNEL_CREATE"), Parity("CHANNEL_UPDATE")]
    public async Task CreateChannel_SeenInAHiddenCategory_TheCategoryFollows()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var staff = guild.Category("staff");
        staff.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);
        using var client = await StartAsync(discord);

        ulong created = 0;
        var events = await DispatchesOfAsync(discord, () =>
            created = discord
                .State.CreateGuildChannel(
                    StateCaller.Fixture,
                    new CreateGuildChannelInput(guild.Id, ChannelKind.GuildText, "open") { ParentId = staff.Id, Overwrites = new([]) }
                )
                .Value.Id
        );

        Assert.Equal([$"CHANNEL_CREATE {created} open", $"CHANNEL_UPDATE {staff.Id} staff"], events);
    }

    [Fact, Parity("channel-visibility"), Parity("CHANNEL_UPDATE")]
    public async Task CategoryOverwrite_WithSynchronisedChannels_IsJudgedOnTheWholeCommit()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var staff = guild.Category("staff");
        var first = staff.TextChannel("first");
        var second = staff.VoiceChannel("second");
        using var client = await StartAsync(discord);

        // The category is told first, although its channels still had their old list when it was written: one event each, all hidden.
        Assert.Equal(
            [$"CHANNEL_UPDATE {staff.Id} hidden", $"CHANNEL_UPDATE {first.Id} hidden", $"CHANNEL_UPDATE {second.Id} hidden"],
            await DispatchesOfAsync(discord, () => staff.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel))
        );
        Assert.Equal(
            [
                $"CHANNEL_UPDATE {staff.Id} staff",
                $"CHANNEL_UPDATE {first.Id} first",
                $"CHANNEL_UPDATE {second.Id} second",
                ListSync(first.Id), // a voice channel has no thread
            ],
            await DispatchesOfAsync(discord, () => staff.RemovePermissionOverwrite(guild.Id))
        );

        // The deletion of the category frees its channels, which the bot still sees; the category is told as the bot last saw it.
        Assert.Equal(
            [$"CHANNEL_UPDATE {first.Id} first", $"CHANNEL_UPDATE {second.Id} second", $"CHANNEL_DELETE {staff.Id} staff"],
            await DispatchesOfAsync(discord, () => discord.State.DeleteChannel(StateCaller.Fixture, staff.Id))
        );
    }

    [Fact, Parity("channel-visibility"), Parity("CHANNEL_UPDATE")]
    public async Task ChannelPositions_ParentChangedWithAndWithoutLockPermissions_TheViewFollows()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var lobby = guild.Category("lobby");
        var staff = guild.Category("staff");
        staff.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);
        var plans = guild.TextChannel("plans");
        using var client = await StartAsync(discord);

        Task<string[]> MoveAsync(ulong? parentId, bool lockPermissions) =>
            DispatchesOfAsync(discord, () =>
                discord
                    .State.UpdateChannelPositions(
                        StateCaller.Fixture,
                        guild.Id,
                        [new ChannelPlacement(plans.Id, Position: null, Change<ulong?>.To(parentId), lockPermissions)]
                    )
                    .ValueOrThrow()
            );

        // Without lock_permissions the channel stays seen, and shows then hides the category it enters and leaves.
        Assert.Equal([$"CHANNEL_UPDATE {plans.Id} plans", $"CHANNEL_UPDATE {staff.Id} staff"], await MoveAsync(staff.Id, false));
        Assert.Equal([$"CHANNEL_UPDATE {plans.Id} plans", $"CHANNEL_UPDATE {staff.Id} hidden"], await MoveAsync(null, false));

        // With it, the channel takes the list of its new category: hidden in staff, which stays hidden, seen again in lobby.
        Assert.Equal([$"CHANNEL_UPDATE {plans.Id} hidden"], await MoveAsync(staff.Id, true));
        Assert.Equal(staff.Id, Assert.IsType<ObfuscatedGuildChannel>(Cached(client, guild.Id, plans.Id)).ParentId);
        Assert.Equal([$"CHANNEL_UPDATE {plans.Id} plans", ListSync(plans.Id)], await MoveAsync(lobby.Id, true));
        Assert.IsType<TextGuildChannel>(Cached(client, guild.Id, plans.Id));
    }

    [Fact, Parity("channel-visibility"), Parity("CHANNEL_UPDATE")]
    public async Task UpdateChannel_MovedBetweenHiddenCategories_EachCategoryIsToldOnce()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var former = guild.Category("former");
        var next = guild.Category("next");
        var plans = former.TextChannel("plans");
        plans.SetPermissionOverwrite(guild.Id, allow: Permissions.ViewChannel);
        former.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);
        next.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);
        using var client = await StartAsync(discord);
        Assert.IsType<CategoryGuildChannel>(Cached(client, guild.Id, former.Id)); // seen through its channel
        Assert.IsType<ObfuscatedGuildChannel>(Cached(client, guild.Id, next.Id));

        // The move itself tells the new category (UR-009), in clear: no second event for it. The former one is no longer seen.
        var move = new UpdateChannelInput(plans.Id, ParentId: next.Id, ChangeParent: true);
        Assert.Equal(
            [$"CHANNEL_UPDATE {plans.Id} plans", $"CHANNEL_UPDATE {next.Id} next", $"CHANNEL_UPDATE {former.Id} hidden"],
            await DispatchesOfAsync(discord, () => discord.State.UpdateChannel(StateCaller.Fixture, move).ValueOrThrow())
        );
        Assert.IsType<CategoryGuildChannel>(Cached(client, guild.Id, next.Id));
        Assert.IsType<ObfuscatedGuildChannel>(Cached(client, guild.Id, former.Id));
    }

    [Fact, Parity("channel-visibility"), Parity("CHANNEL_UPDATE"), Parity("VOICE_STATE_UPDATE")]
    public async Task UpdateGuildMember_MovesTheBotBetweenHiddenVoiceChannels_BothAreTold()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var first = guild.VoiceChannel("first");
        var second = guild.VoiceChannel("second");
        using var client = await StartAsync(discord);
        await client.UpdateVoiceStateAsync(new(guild.Id, first.Id), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        first.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);
        second.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);

        var move = new UpdateMemberInput(guild.Id, discord.ApplicationId, ChannelId: Change<ulong?>.To(second.Id));
        Assert.Equal(
            ["VOICE_STATE_UPDATE", $"CHANNEL_UPDATE {first.Id} hidden", $"CHANNEL_UPDATE {second.Id} second"],
            await DispatchesOfAsync(discord, () => discord.State.UpdateGuildMember(StateCaller.Fixture, move).ValueOrThrow())
        );
        Assert.IsType<ObfuscatedGuildChannel>(Cached(client, guild.Id, first.Id));
        Assert.IsType<VoiceGuildChannel>(Cached(client, guild.Id, second.Id));
    }

    [Fact, Parity("CHANNEL_UPDATE"), Parity("GUILD_MEMBER_UPDATE"), Parity("GUILD_ROLE_UPDATE"), Parity("GUILD_ROLE_DELETE")]
    public async Task Role_GivenTakenEditedOrDeleted_TheChannelFollowsTheRoleEvent()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        guild.SetRolePermissions(guild.Id, default);
        var general = guild.TextChannel("general");
        var reader = guild.Role("reader", options: new() { Permissions = Permissions.ViewChannel });
        var alice = guild.Member("alice");
        using var client = await StartAsync(discord);
        var bot = discord.ApplicationId;

        Assert.Equal(["GUILD_MEMBER_UPDATE"], await DispatchesOfAsync(discord, () => guild.SetMemberRoles(alice, [reader])));
        Assert.Equal(
            ["GUILD_MEMBER_UPDATE", $"CHANNEL_UPDATE {general.Id} general", ListSync(general.Id)],
            await DispatchesOfAsync(discord, () => guild.SetMemberRoles(bot, [reader]))
        );
        Assert.IsType<TextGuildChannel>(Cached(client, guild.Id, general.Id));
        Assert.Equal(
            ["GUILD_MEMBER_UPDATE", $"CHANNEL_UPDATE {general.Id} hidden"],
            await DispatchesOfAsync(discord, () => guild.SetMemberRoles(bot, []))
        );
        Assert.IsType<ObfuscatedGuildChannel>(Cached(client, guild.Id, general.Id));

        await DispatchesOfAsync(discord, () => discord.State.AddMemberRole(StateCaller.Fixture, guild.Id, bot, reader));
        Assert.Equal(
            ["GUILD_ROLE_UPDATE", $"CHANNEL_UPDATE {general.Id} hidden"],
            await DispatchesOfAsync(discord, () => guild.SetRolePermissions(reader, default))
        );
        await DispatchesOfAsync(discord, () => guild.SetRolePermissions(reader, Permissions.ViewChannel));

        // Both holders lose the role, then the role goes, then the channel is hidden.
        Assert.Equal(
            ["GUILD_MEMBER_UPDATE", "GUILD_MEMBER_UPDATE", "GUILD_ROLE_DELETE", $"CHANNEL_UPDATE {general.Id} hidden"],
            await DispatchesOfAsync(discord, () => discord.State.DeleteGuildRole(StateCaller.Fixture, guild.Id, reader))
        );
    }

    [Fact, Parity("CHANNEL_UPDATE"), Parity("VOICE_STATE_UPDATE")]
    public async Task VoiceChannel_TheBotIsPutIn_IsSeenUntilItLeaves()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var lounge = guild.VoiceChannel("lounge");
        lounge.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);
        var lobby = guild.VoiceChannel("lobby");
        using var client = await StartAsync(discord);
        await client.UpdateVoiceStateAsync(new(guild.Id, lobby.Id), cancellationToken: Ct);

        // Moved by a moderator. Documented: « the bot user joining a voice channel it previously couldn't see ».
        Assert.Equal(
            ["VOICE_STATE_UPDATE", $"CHANNEL_UPDATE {lounge.Id} lounge"],
            await DispatchesOfAsync(discord, () => lounge.Join(discord.ApplicationId))
        );
        Assert.IsType<VoiceGuildChannel>(Cached(client, guild.Id, lounge.Id));
        Assert.Equal(
            ["VOICE_STATE_UPDATE", $"CHANNEL_UPDATE {lounge.Id} hidden"],
            await DispatchesOfAsync(discord, () => lounge.Leave(discord.ApplicationId))
        );
    }

    [Fact, Parity("CHANNEL_UPDATE"), Parity("op 4")]
    public async Task VoiceChannel_HeldByASessionThatEnds_IsHiddenForTheOtherSession()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var lounge = guild.VoiceChannel("lounge");
        using var joining = await StartAsync(discord);
        await joining.UpdateVoiceStateAsync(new(guild.Id, lounge.Id), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        lounge.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);
        using var listening = await StartAsync(discord);
        Assert.IsType<VoiceGuildChannel>(Cached(listening, guild.Id, lounge.Id)); // still connected

        await joining.CloseAsync(WebSocketCloseStatus.NormalClosure, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.IsType<ObfuscatedGuildChannel>(Cached(listening, guild.Id, lounge.Id));
        Assert.Empty(listening.Cache.Guilds[guild.Id].VoiceStates);
    }

    [Fact, Parity("GUILD_CREATE"), Parity("GUILD_DELETE")]
    public async Task Bot_LeavesAndComesBack_IsToldTheGuildAsItSeesItThen()
    {
        // The departure drops the bot's managed role and its overwrites without a fact: nobody is left to be told, and the return brings a
        // whole new GUILD_CREATE.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: Permissions.SendMessages);
        guild.SetRolePermissions(guild.Id, default);
        var general = guild.TextChannel("general");
        var botRole = Assert.Single(discord.State.FindMember(guild.Id, discord.ApplicationId)!.RoleIds);
        general.SetPermissionOverwrite(botRole, allow: Permissions.ViewChannel);
        using var client = await StartAsync(discord);
        Assert.IsType<TextGuildChannel>(Cached(client, guild.Id, general.Id));

        Assert.Equal(
            ["GUILD_DELETE", "GUILD_MEMBER_REMOVE"],
            await DispatchesOfAsync(discord, () => guild.RemoveMember(discord.ApplicationId))
        );
        Assert.Empty(discord.State.FindChannel(general.Id)!.Overwrites);
        Assert.Equal(["GUILD_CREATE"], await DispatchesOfAsync(discord, () => guild.Member(discord.ApplicationId)));
        Assert.IsType<ObfuscatedGuildChannel>(Cached(client, guild.Id, general.Id));
    }

    [Fact, Parity("channel-visibility"), Parity("CHANNEL_UPDATE")]
    public async Task AdministratorBot_NothingIsHiddenFromIt()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var client = await StartAsync(discord);

        Assert.Equal([$"CHANNEL_UPDATE {general.Id} general", "MESSAGE_CREATE"], await DispatchesOfAsync(discord, () =>
            {
                general.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);
                general.Message("hello", alice);
            }));
    }

    [Fact, Parity("channel-visibility"), Parity("CHANNEL_UPDATE")]
    public async Task OwnerBot_WithoutAnyPermission_NothingIsHiddenFromIt()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", ownerId: discord.ApplicationId, botPermissions: 0);
        guild.SetRolePermissions(guild.Id, default);
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var client = await StartAsync(discord);
        Assert.IsType<TextGuildChannel>(Cached(client, guild.Id, general.Id));

        Assert.Equal(
            [$"CHANNEL_UPDATE {general.Id} general", "MESSAGE_CREATE", "GUILD_MEMBER_REMOVE", "GUILD_BAN_ADD"],
            await DispatchesOfAsync(discord, () =>
            {
                general.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);
                general.Message("hello", alice);
                guild.Ban(alice);
            })
        );
    }

    [Fact, Parity("channel-visibility"), Parity("CHANNEL_UPDATE")]
    public async Task AdministratorBot_LosesThenRegainsAdministrator_TheHiddenChannelFollows()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var open = guild.TextChannel("open");
        var secret = guild.TextChannel("secret");
        secret.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);
        using var client = await StartAsync(discord);
        Assert.IsType<TextGuildChannel>(Cached(client, guild.Id, secret.Id));

        Assert.Equal(
            ["GUILD_ROLE_UPDATE", $"CHANNEL_UPDATE {secret.Id} hidden"],
            await DispatchesOfAsync(discord, () => guild.SetRolePermissions(guild.BotRoleId!.Value, default))
        );
        Assert.IsType<TextGuildChannel>(Cached(client, guild.Id, open.Id));
        Assert.Equal(
            // The threads of the channel it never lost are listed again: the private ones are back in its view.
            ["GUILD_ROLE_UPDATE", $"CHANNEL_UPDATE {secret.Id} secret", ListSync(open.Id, secret.Id)],
            await DispatchesOfAsync(discord, () => guild.SetRolePermissions(guild.BotRoleId!.Value, Permissions.Administrator))
        );
    }

    [Fact, Parity("channel-visibility"), Parity("CHANNEL_UPDATE")]
    public async Task RefusedOperation_ThenASuccessfulOne_TellsTheSecondOnly()
    {
        // The refusal happens inside the tracked commit, which must close: a commit left open would hold every later fact.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var client = await StartAsync(discord);

        Assert.Empty(await DispatchesOfAsync(discord, () =>
            {
                var refused = discord.State.UpdateChannel(StateCaller.Bot, new UpdateChannelInput(general.Id, Name: "renamed"));
                Assert.False(refused.TryGetValue(out _));
                Assert.Equal(StateFailureKind.MissingPermissions, refused.Failure.Kind);
            }));
        Assert.Equal(["MESSAGE_CREATE"], await DispatchesOfAsync(discord, () => general.Message("hello", alice)));
        Assert.Equal(
            [$"CHANNEL_UPDATE {general.Id} hidden"],
            await DispatchesOfAsync(discord, () => general.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel))
        );
    }

    // ----- Silence --------------------------------------------------------------------------

    [Fact]
    [Parity("channel-visibility")]
    [Parity("MESSAGE_CREATE")]
    [Parity("MESSAGE_UPDATE")]
    [Parity("MESSAGE_DELETE")]
    [Parity("MESSAGE_DELETE_BULK")]
    [Parity("MESSAGE_REACTION_ADD")]
    [Parity("MESSAGE_REACTION_REMOVE")]
    [Parity("MESSAGE_REACTION_REMOVE_ALL")]
    [Parity("MESSAGE_REACTION_REMOVE_EMOJI")]
    [Parity("MESSAGE_POLL_VOTE_ADD")]
    [Parity("MESSAGE_POLL_VOTE_REMOVE")]
    [Parity("CHANNEL_PINS_UPDATE")]
    [Parity("TYPING_START")]
    public async Task Content_OfAnUnseenChannel_IsNotToldUntilTheViewComesBack()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var client = await StartAsync(discord);

        void Talk()
        {
            var first = general.Message("one", alice);
            general.EditMessage(first, "two");
            general.Reaction(first, "🔥", alice);
            general.RemoveReaction(first, "🔥", alice);
            general.Reaction(first, "🔥", alice);
            Assert.True(discord.State.ClearEmojiReactions(StateCaller.Fixture, general.Id, first, new ReactionEmoji("🔥", null)).IsSuccess);
            general.Reaction(first, "🔥", alice);
            Assert.True(discord.State.ClearReactions(StateCaller.Fixture, general.Id, first).IsSuccess);
            general.Pin(first, alice);
            general.Typing(alice);
            general.DeleteMessage(first);
            var poll = general.Message("", alice, options: new() { Poll = new(new() { Text = "Q" }, [new(new() { Text = "A" })]) });
            general.Vote(poll, 1, alice);
            general.RemoveVote(poll, 1, alice);
            ulong[] several = [general.Message("three", alice), general.Message("four", alice)];
            Assert.True(discord.State.BulkDeleteMessages(StateCaller.Fixture, general.Id, several).IsSuccess);
        }

        var seen = await DispatchesOfAsync(discord, Talk);
        Assert.Equal(
            [
                "CHANNEL_PINS_UPDATE",
                "MESSAGE_CREATE",
                "MESSAGE_DELETE",
                "MESSAGE_DELETE_BULK",
                "MESSAGE_POLL_VOTE_ADD",
                "MESSAGE_POLL_VOTE_REMOVE",
                "MESSAGE_REACTION_ADD",
                "MESSAGE_REACTION_REMOVE",
                "MESSAGE_REACTION_REMOVE_ALL",
                "MESSAGE_REACTION_REMOVE_EMOJI",
                "MESSAGE_UPDATE",
                "TYPING_START",
            ],
            seen.Distinct().Order(StringComparer.Ordinal)
        );

        general.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);
        Assert.Empty(await DispatchesOfAsync(discord, Talk));

        general.RemovePermissionOverwrite(guild.Id);
        Assert.Equal(seen, await DispatchesOfAsync(discord, Talk));
    }

    [Fact, Parity("MESSAGE_CREATE"), Parity("resume-replay"), Parity("RESUME")]
    public async Task ResumeAsync_ViewLostWhileDetached_ReplaysWhatWasQueuedInOrder()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var client = await StartAsync(discord);
        var (sessionId, sequence) = (client.SessionId!, client.SequenceNumber);

        await client.CloseAsync((WebSocketCloseStatus)4000, cancellationToken: Ct);
        var seen = general.Message("while seen", alice);
        general.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);
        general.Message("while hidden", alice);
        general.RemovePermissionOverwrite(guild.Id);
        await discord.Gateway.FlushAsync(Ct);
        var before = discord.Recorded.GatewayFrames.Count;

        await client.ResumeAsync(sessionId, sequence, Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        // Each fact was decided when it happened: the present view changes nothing to it.
        var replayed = discord.Recorded.GatewayFrames.Skip(before).Where(frame => frame.IsReplay).ToArray();
        Assert.Equal(
            ["MESSAGE_CREATE", $"CHANNEL_UPDATE {general.Id} hidden", $"CHANNEL_UPDATE {general.Id} general", ListSync(general.Id)],
            replayed.Select(Describe)
        );
        Assert.Equal(Id(seen), replayed[0].Data!.Value.GetProperty("id").GetString());
        Assert.IsType<TextGuildChannel>(Cached(client, guild.Id, general.Id));
    }

    [Fact, Parity("channel-visibility"), Parity("VOICE_STATE_UPDATE"), Parity("GUILD_CREATE")]
    public async Task VoiceState_InAnUnseenChannel_IsStillTold()
    {
        // The docs put no condition on VOICE_STATE_UPDATE nor on voice_states (hypothesis).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var lounge = guild.VoiceChannel("lounge");
        lounge.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);
        var (alice, bob) = (guild.Member("alice"), guild.Member("bob"));
        lounge.Join(alice);
        using var client = await StartAsync(discord);

        Assert.Equal(lounge.Id, client.Cache.Guilds[guild.Id].VoiceStates[alice].ChannelId);
        Assert.Equal(["VOICE_STATE_UPDATE"], await DispatchesOfAsync(discord, () => lounge.Join(bob)));
        Assert.IsType<ObfuscatedGuildChannel>(Cached(client, guild.Id, lounge.Id));
    }

    [Fact, Parity("channel-visibility"), Parity("WEBHOOKS_UPDATE")]
    public async Task Webhook_OfAnUnseenChannel_IsStillTold()
    {
        // The docs put no condition on WEBHOOKS_UPDATE (hypothesis, UR-214).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var general = guild.TextChannel("general");
        general.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);
        using var client = await StartAsync(discord);
        WebhooksUpdateEventArgs? received = null;
        client.WebhooksUpdate += args =>
        {
            received = args;
            return default;
        };

        var input = new CreateWebhookInput(general.Id, discord.ApplicationId, "hook", AvatarHash: null);
        Assert.Equal(
            ["WEBHOOKS_UPDATE"],
            await DispatchesOfAsync(discord, () => discord.State.CreateWebhook(StateCaller.Fixture, input).ValueOrThrow())
        );
        Assert.Equal((guild.Id, general.Id), (received!.GuildId, received.ChannelId));
    }

    [Fact]
    [Parity("channel-visibility")]
    [Parity("GUILD_CREATE")]
    [Parity("GUILD_SCHEDULED_EVENT_CREATE")]
    [Parity("GUILD_SCHEDULED_EVENT_UPDATE")]
    [Parity("GUILD_SCHEDULED_EVENT_DELETE")]
    [Parity("GUILD_SCHEDULED_EVENT_USER_ADD")]
    [Parity("GUILD_SCHEDULED_EVENT_USER_REMOVE")]
    [Parity("STAGE_INSTANCE_CREATE")]
    [Parity("STAGE_INSTANCE_UPDATE")]
    [Parity("STAGE_INSTANCE_DELETE")]
    public async Task ScheduledEvent_OfAnUnseenChannel_IsNotToldButItsStageIs()
    {
        // Hypotheses: the silence of the event (UR-239), the stage told like a voice state (UR-240). The two do not come in pairs.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var stage = guild.StageChannel("stage");
        var alice = guild.Member("alice");
        var start = DateTimeOffset.UnixEpoch.AddYears(100);

        void Hold()
        {
            var id = stage.ScheduledEvent("Town hall", alice, start);
            guild.SubscribeToScheduledEvent(id, alice);
            guild.UnsubscribeFromScheduledEvent(id, alice);
            guild.StartScheduledEvent(id);
            // The bot cannot modify the stage of a channel it does not see, and the seed has no gesture for it: another moderator does.
            discord.State.UpdateStageInstance(StateCaller.Fixture, stage.Id, "Questions", privacyLevel: null).ValueOrThrow();
            guild.EndScheduledEvent(id);
            guild.DeleteScheduledEvent(id);
        }

        using var client = await StartAsync(discord);
        var seen = await DispatchesOfAsync(discord, Hold);
        Assert.Equal(
            [
                "GUILD_SCHEDULED_EVENT_CREATE",
                "GUILD_SCHEDULED_EVENT_USER_ADD",
                "GUILD_SCHEDULED_EVENT_USER_REMOVE",
                "STAGE_INSTANCE_CREATE",
                "GUILD_SCHEDULED_EVENT_UPDATE",
                "STAGE_INSTANCE_UPDATE",
                "STAGE_INSTANCE_DELETE",
                "GUILD_SCHEDULED_EVENT_UPDATE",
                "GUILD_SCHEDULED_EVENT_DELETE",
            ],
            seen
        );

        stage.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);
        Assert.Equal(["STAGE_INSTANCE_CREATE", "STAGE_INSTANCE_UPDATE", "STAGE_INSTANCE_DELETE"], await DispatchesOfAsync(discord, Hold));

        // Nothing brings the events back with the view, unlike the threads: the next change is the first the bot hears of one.
        var missed = stage.ScheduledEvent("Missed", alice, start);
        Assert.Equal(
            [$"CHANNEL_UPDATE {stage.Id} stage"],
            await DispatchesOfAsync(discord, () => stage.RemovePermissionOverwrite(guild.Id))
        );
        Assert.Empty(client.Cache.Guilds[guild.Id].ScheduledEvents);
        Assert.Equal(["GUILD_SCHEDULED_EVENT_UPDATE"], await DispatchesOfAsync(discord, () => guild.CancelScheduledEvent(missed)));
        Assert.Equal([missed], client.Cache.Guilds[guild.Id].ScheduledEvents.Keys);
        stage.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);

        // GUILD_CREATE follows the same rule; an external event has no channel to see.
        var live = stage.ScheduledEvent("Live", alice, start);
        guild.StartScheduledEvent(live);
        var external = guild.ScheduledEvent("Picnic", alice, "Paris", start, start.AddHours(1));
        using var late = await StartAsync(discord);
        Assert.Equal([external], late.Cache.Guilds[guild.Id].ScheduledEvents.Keys);
        Assert.Equal(stage.Id, Assert.Single(late.Cache.Guilds[guild.Id].StageInstances).Value.ChannelId);
    }

    [Fact, Parity("channel-visibility"), Parity("INTERACTION_CREATE"), Parity("MESSAGE_CREATE")]
    public async Task Interaction_InAnUnseenChannel_IsReceivedWithTheChannelInClear()
    {
        // channel.mdx: « Interactions are built through a separate path that does not apply obfuscation ».
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice", options: new() { RoleIds = [guild.Role("reader")] });
        general.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);
        general.SetPermissionOverwrite(alice, allow: Permissions.ViewChannel);
        using var client = await StartAsync(discord);
        Interaction? received = null;
        client.InteractionCreate += interaction =>
        {
            received = interaction;
            return default;
        };
        await discord.Gateway.FlushAsync(Ct);
        var before = discord.Recorded.GatewayFrames.Count;

        await discord.Interactions.SlashCommand("ping", alice, general.Id).DispatchAsync(Ct);

        Assert.Equal("general", Assert.IsType<TextGuildChannel>(received!.Channel).Name);
        Assert.IsType<ObfuscatedGuildChannel>(received.Guild!.Channels[general.Id]); // the cache, filled by GUILD_CREATE

        // The answer is a message of that channel like any other; an ephemeral one is addressed to the interaction.
        await received.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
        await received.SendFollowupMessageAsync(new() { Content = "psst", Flags = MessageFlags.Ephemeral }, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal(["INTERACTION_CREATE"], discord.Recorded.GatewayFrames.Skip(before).Select(frame => frame.EventName).OfType<string>());
    }

    // ----- Reserved events ------------------------------------------------------------------

    [Theory, Parity("GUILD_BAN_ADD"), Parity("GUILD_BAN_REMOVE"), Parity("GUILD_MEMBER_REMOVE")]
    [InlineData(default(Permissions), false)]
    [InlineData(Permissions.KickUsers | Permissions.ManageGuild, false)]
    [InlineData(Permissions.BanUsers, true)]
    [InlineData(Permissions.ViewAuditLog, true)]
    [InlineData(Permissions.Administrator, true)]
    public async Task Bans_AreToldToABotWithBanMembersOrViewAuditLog(Permissions permissions, bool told)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: permissions);
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        general.Message("spam", alice);
        using var client = await StartAsync(discord);

        // The departure and the purge have no condition of their own.
        Assert.Equal(
            told ? ["GUILD_MEMBER_REMOVE", "GUILD_BAN_ADD", "MESSAGE_DELETE"] : ["GUILD_MEMBER_REMOVE", "MESSAGE_DELETE"],
            await DispatchesOfAsync(discord, () =>
                discord.State.BanGuildUser(StateCaller.Fixture, new BanUserInput(guild.Id, alice, null, 3600))
            )
        );
        Assert.Equal(
            told ? ["GUILD_BAN_REMOVE"] : [],
            await DispatchesOfAsync(discord, () => discord.State.UnbanGuildUser(StateCaller.Fixture, guild.Id, alice))
        );
    }

    [Fact, Parity("GUILD_BAN_ADD")]
    public async Task Bans_WhileTheBotIsTimedOut_AreNotTold()
    {
        // The condition is read on the applied permissions, which a timeout cuts to VIEW_CHANNEL and READ_MESSAGE_HISTORY (hypothesis).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: Permissions.BanUsers);
        guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var client = await StartAsync(discord);

        Assert.Equal(["GUILD_MEMBER_UPDATE", "GUILD_MEMBER_REMOVE"], await DispatchesOfAsync(discord, () =>
            {
                guild.SetMemberTimeout(discord.ApplicationId, TimeSpan.FromMinutes(5));
                guild.Ban(alice);
            }));
    }

    [Theory, Parity("GUILD_AUDIT_LOG_ENTRY_CREATE"), Parity("GUILD_BAN_ADD")]
    [InlineData(default(Permissions), false, false)]
    [InlineData(Permissions.BanUsers | Permissions.KickUsers | Permissions.ManageGuild, true, false)]
    [InlineData(Permissions.ViewAuditLog, true, true)]
    [InlineData(Permissions.Administrator, true, true)]
    public async Task AuditLogEntries_AreToldToABotWithViewAuditLog(Permissions permissions, bool banTold, bool entryTold)
    {
        // Documented: gateway-events.mdx, « Guild Audit Log Entry Create ». BAN_MEMBERS is enough for the ban, not for its entry.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: permissions);
        var (moderator, alice) = (guild.Member("moderator"), guild.Member("alice"));
        using var client = await StartAsync(discord);

        string[] expected =
        [
            "GUILD_MEMBER_REMOVE",
            .. banTold ? ["GUILD_BAN_ADD"] : Array.Empty<string>(),
            .. entryTold ? ["GUILD_AUDIT_LOG_ENTRY_CREATE"] : Array.Empty<string>(),
        ];
        Assert.Equal(expected, await DispatchesOfAsync(discord, () => guild.Ban(alice, "spam", moderator)));
    }

    [Fact, Parity("GUILD_AUDIT_LOG_ENTRY_CREATE")]
    public async Task AuditLogEntries_WhileTheBotIsTimedOut_AreNotTold()
    {
        // As for the bans: a timeout cuts VIEW_AUDIT_LOG, judged at the instant of the fact (hypothesis, UR-210).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: Permissions.ViewAuditLog);
        var (moderator, alice, bob) = (guild.Member("moderator"), guild.Member("alice"), guild.Member("bob"));
        using var client = await StartAsync(discord);

        Assert.Equal(
            ["GUILD_MEMBER_REMOVE", "GUILD_AUDIT_LOG_ENTRY_CREATE"],
            await DispatchesOfAsync(discord, () => guild.RemoveMember(alice, moderator))
        );
        Assert.Equal(["GUILD_MEMBER_UPDATE", "GUILD_MEMBER_REMOVE"], await DispatchesOfAsync(discord, () =>
            {
                guild.SetMemberTimeout(discord.ApplicationId, TimeSpan.FromMinutes(5));
                guild.RemoveMember(bob, moderator);
            }));
    }

    [Fact, Parity("GUILD_AUDIT_LOG_ENTRY_CREATE"), Parity("CHANNEL_UPDATE"), Parity("THREAD_LIST_SYNC")]
    public async Task AuditLogEntries_OfAnOverwriteThatChangesTheView_ComeBeforeTheEventsOfTheView()
    {
        // After the event of the gesture, before those the view adds: hypothesis, UR-245.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild(
            "Test",
            botPermissions: Permissions.ViewAuditLog | Permissions.ManageRoles | Permissions.ManageThreads
        );
        var staff = guild.Category("staff");
        staff.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);
        var secret = staff.TextChannel("secret");
        secret.SetPermissionOverwrite(discord.ApplicationId, allow: Permissions.ViewChannel);
        var general = guild.TextChannel("general");
        general.SetPermissionOverwrite(guild.Id, deny: Permissions.ManageThreads);
        using var client = await StartAsync(discord);

        // The bot takes its own view away: the category follows, after the entry.
        Assert.Equal(
            [$"CHANNEL_UPDATE {secret.Id} hidden", "GUILD_AUDIT_LOG_ENTRY_CREATE", $"CHANNEL_UPDATE {staff.Id} hidden"],
            await DispatchesOfAsync(discord, () =>
                client.Rest.DeleteGuildChannelPermissionAsync(secret.Id, discord.ApplicationId, cancellationToken: Ct)
            )
        );

        // The bot gets MANAGE_THREADS back in a channel it already sees.
        Assert.Equal(
            [$"CHANNEL_UPDATE {general.Id} general", "GUILD_AUDIT_LOG_ENTRY_CREATE", ListSync(general.Id)],
            await DispatchesOfAsync(discord, () =>
                client.Rest.DeleteGuildChannelPermissionAsync(general.Id, guild.Id, cancellationToken: Ct)
            )
        );
    }

    [Fact, Parity("GUILD_AUDIT_LOG_ENTRY_CREATE"), Parity("CHANNEL_UPDATE"), Parity("THREAD_LIST_SYNC"), Parity("GUILD_MEMBER_UPDATE")]
    public async Task AuditLogEntries_OfARoleThatChangesTheView_ComeBeforeTheEventsOfTheView()
    {
        // Same rank as for an overwrite: hypothesis, UR-245.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: Permissions.ViewAuditLog);
        guild.SetRolePermissions(guild.Id, default);
        var general = guild.TextChannel("general");
        var reader = guild.Role("reader", options: new() { Permissions = Permissions.ViewChannel });
        var moderator = guild.Member("moderator");
        using var client = await StartAsync(discord);

        Assert.Equal(
            ["GUILD_MEMBER_UPDATE", "GUILD_AUDIT_LOG_ENTRY_CREATE", $"CHANNEL_UPDATE {general.Id} general", ListSync(general.Id)],
            await DispatchesOfAsync(discord, () => guild.SetMemberRoles(discord.ApplicationId, [reader], moderator))
        );
        Assert.Equal(
            ["GUILD_MEMBER_UPDATE", "GUILD_AUDIT_LOG_ENTRY_CREATE", $"CHANNEL_UPDATE {general.Id} hidden"],
            await DispatchesOfAsync(discord, () => guild.SetMemberRoles(discord.ApplicationId, [], moderator))
        );
    }

    [Fact, Parity("GUILD_AUDIT_LOG_ENTRY_CREATE"), Parity("GUILD_ROLE_UPDATE")]
    public async Task AuditLogEntries_OfTheGestureThatTakesViewAuditLogAway_AreNotTold()
    {
        // Judged at the instant of the fact, which follows the gesture (hypothesis, UR-210).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: Permissions.ManageRoles);
        var auditor = guild.Role("auditor", options: new() { Permissions = Permissions.ViewAuditLog });
        guild.SetMemberRoles(discord.ApplicationId, [auditor]);
        using var client = await StartAsync(discord);

        // Told as long as the permission stays.
        Assert.Equal(
            ["GUILD_ROLE_UPDATE", "GUILD_AUDIT_LOG_ENTRY_CREATE"],
            await DispatchesOfAsync(discord, () =>
                client.Rest.ModifyGuildRoleAsync(guild.Id, auditor, o => o.Name = "inspector", cancellationToken: Ct)
            )
        );
        Assert.Equal(
            ["GUILD_ROLE_UPDATE"],
            await DispatchesOfAsync(discord, () =>
                client.Rest.ModifyGuildRoleAsync(guild.Id, auditor, o => o.Permissions = default(Permissions), cancellationToken: Ct)
            )
        );

        // The entry is written all the same.
        Assert.Equal([AuditLogAction.RoleUpdate, AuditLogAction.RoleUpdate], ActionsOf(discord, guild.Id));
    }

    [Fact, Parity("GUILD_AUDIT_LOG_ENTRY_CREATE"), Parity("GUILD_MEMBER_UPDATE")]
    public async Task AuditLogEntries_OfTheGestureThatGivesViewAuditLog_AreTold()
    {
        // Judged at the instant of the fact, which follows the gesture (hypothesis, UR-210).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var auditor = guild.Role("auditor", options: new() { Permissions = Permissions.ViewAuditLog });
        var (moderator, alice) = (guild.Member("moderator"), guild.Member("alice"));
        using var client = await StartAsync(discord);

        Assert.Equal(["GUILD_MEMBER_UPDATE"], await DispatchesOfAsync(discord, () => guild.SetMemberRoles(alice, [auditor], moderator)));
        Assert.Equal(
            ["GUILD_MEMBER_UPDATE", "GUILD_AUDIT_LOG_ENTRY_CREATE"],
            await DispatchesOfAsync(discord, () => guild.SetMemberRoles(discord.ApplicationId, [auditor], moderator))
        );
        Assert.Equal([AuditLogAction.MemberRoleUpdate, AuditLogAction.MemberRoleUpdate], ActionsOf(discord, guild.Id));
    }

    // The actions of the log of a guild, latest first, whatever the bot may read.
    private static IEnumerable<int> ActionsOf(FakeDiscord discord, ulong guildId) =>
        discord
            .State.ListAuditLog(
                StateCaller.Fixture,
                guildId,
                new(UserId: null, Action: null, TargetId: null, Before: null, After: null, 100)
            )
            .Value.Entries.Select(entry => entry.Action);

    [Fact, Parity("INVITE_CREATE"), Parity("INVITE_DELETE")]
    public async Task Invites_AreToldToABotWithManageChannelsInTheChannel()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var managed = guild.TextChannel("managed");
        managed.SetPermissionOverwrite(discord.ApplicationId, allow: Permissions.ManageChannels);
        var plain = guild.TextChannel("plain");
        var hidden = guild.TextChannel("hidden");
        hidden.SetPermissionOverwrite(discord.ApplicationId, allow: Permissions.ManageChannels, deny: Permissions.ViewChannel);
        var alice = guild.Member("alice");
        using var client = await StartAsync(discord);

        Task<string[]> InviteAsync(ulong channelId) =>
            DispatchesOfAsync(discord, () =>
                Assert.True(discord.State.CreateChannelInvite(StateCaller.Fixture, new CreateInviteInput(channelId, alice)).IsSuccess)
            );
        Task<string[]> DeleteAsync(ulong channelId) =>
            DispatchesOfAsync(discord, () => Assert.True(discord.State.DeleteChannel(StateCaller.Fixture, channelId).IsSuccess));

        Assert.Equal(["INVITE_CREATE"], await InviteAsync(managed.Id));
        Assert.Empty(await InviteAsync(plain.Id));
        Assert.Empty(await InviteAsync(hidden.Id)); // MANAGE_CHANNELS is worth nothing in a channel the bot does not see

        // Judged before the channel leaves the state.
        Assert.Equal(["INVITE_DELETE", $"CHANNEL_DELETE {managed.Id} managed"], await DeleteAsync(managed.Id));
        Assert.Equal([$"CHANNEL_DELETE {plain.Id} plain"], await DeleteAsync(plain.Id));
        Assert.Equal([$"CHANNEL_DELETE {hidden.Id} hidden"], await DeleteAsync(hidden.Id));
    }

    [Theory]
    [Parity("AUTO_MODERATION_RULE_CREATE")]
    [Parity("AUTO_MODERATION_RULE_UPDATE")]
    [Parity("AUTO_MODERATION_RULE_DELETE")]
    [Parity("AUTO_MODERATION_ACTION_EXECUTION")]
    [InlineData(default(Permissions), false)]
    [InlineData(Permissions.ModerateUsers | Permissions.ManageMessages, false)]
    [InlineData(Permissions.ManageGuild, true)]
    [InlineData(Permissions.Administrator, true)]
    public async Task AutoModeration_IsToldToABotWithManageGuild(Permissions permissions, bool told)
    {
        // Documented: auto-moderation.mdx and gateway-events.mdx, « Auto Moderation ».
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: permissions);
        var general = guild.TextChannel("general");
        var alerts = guild.TextChannel("mod-log");
        var secret = guild.TextChannel("secret");
        secret.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);
        var alice = guild.Member("alice");
        using var client = await StartAsync(discord);

        void Moderate(SeededTextChannel channel)
        {
            var rule = guild.AutoModerationRule(
                new(
                    "rule",
                    AutoModerationRuleEventType.MessageSend,
                    AutoModerationRuleTriggerType.Spam,
                    [new(AutoModerationActionType.SendAlertMessage) { Metadata = new() { ChannelId = alerts.Id } }]
                )
                {
                    Enabled = true,
                }
            );
            channel.TriggerAutoModeration(rule, "spam", alice);
            // Another moderator: the bot without the permission is refused, and the seed has no gesture for these.
            discord.State.UpdateAutoModerationRule(StateCaller.Fixture, guild.Id, rule, new() { Name = "Renamed" }).ValueOrThrow();
            discord.State.DeleteAutoModerationRule(StateCaller.Fixture, guild.Id, rule).ValueOrThrow();
        }

        // The message and its alert have no condition but the view of their channel.
        string[] all =
        [
            "AUTO_MODERATION_RULE_CREATE",
            "MESSAGE_CREATE",
            "MESSAGE_CREATE",
            "AUTO_MODERATION_ACTION_EXECUTION",
            "AUTO_MODERATION_RULE_UPDATE",
            "AUTO_MODERATION_RULE_DELETE",
        ];
        Assert.Equal(told ? all : ["MESSAGE_CREATE", "MESSAGE_CREATE"], await DispatchesOfAsync(discord, () => Moderate(general)));

        // The view of the channel is no condition of the execution: only the message is silent, unless the bot is an administrator.
        var sees = permissions == Permissions.Administrator;
        string[] ofSecret = told ? [all[0], .. sees ? all[1..2] : [], .. all[2..]] : ["MESSAGE_CREATE"];
        Assert.Equal(ofSecret, await DispatchesOfAsync(discord, () => Moderate(secret)));
    }

    // ----- Opcode 4 -------------------------------------------------------------------------

    [Theory, Parity("op 4"), Parity("VOICE_STATE_UPDATE")]
    [InlineData(Permissions.Connect)]
    [InlineData(Permissions.ViewChannel)]
    public async Task UpdateVoiceState_ChannelWithoutConnect_IsIgnoredAndTheBotStaysWhereItWas(Permissions denied)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var lounge = guild.VoiceChannel("lounge");
        var locked = guild.VoiceChannel("locked");
        locked.SetPermissionOverwrite(guild.Id, deny: denied);
        using var client = await StartAsync(discord);

        await client.UpdateVoiceStateAsync(new(guild.Id, locked.Id), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Empty(client.Cache.Guilds[guild.Id].VoiceStates);

        await client.UpdateVoiceStateAsync(new(guild.Id, lounge.Id), cancellationToken: Ct);
        await client.UpdateVoiceStateAsync(new(guild.Id, locked.Id) { SelfMute = true }, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        var state = client.Cache.Guilds[guild.Id].VoiceStates[discord.ApplicationId];
        Assert.Equal((lounge.Id, false), (state.ChannelId, state.IsSelfMuted));
        Assert.Equal(WebSocketStatus.Ready, client.Status);

        // Already inside, put there by a moderator: its own flags are not judged.
        locked.Join(discord.ApplicationId);
        await client.UpdateVoiceStateAsync(new(guild.Id, locked.Id) { SelfMute = true }, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        state = client.Cache.Guilds[guild.Id].VoiceStates[discord.ApplicationId];
        Assert.Equal((locked.Id, true), (state.ChannelId, state.IsSelfMuted));
    }

    [Theory, Parity("op 4"), Parity("VOICE_STATE_UPDATE")]
    [InlineData(default(Permissions), 1, false)]
    [InlineData(default(Permissions), 2, true)]
    [InlineData(default(Permissions), 0, true)]
    [InlineData(Permissions.MoveUsers, 1, true)]
    [InlineData(Permissions.Administrator, 1, true)]
    public async Task UpdateVoiceState_UserLimit_IsRespectedWithoutMoveMembers(Permissions permissions, int limit, bool enters)
    {
        // Documented: voice-connections.mdx, « Bot users respect the voice channel's user limit ».
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: permissions);
        var lounge = guild.VoiceChannel("lounge");
        discord.State.UpdateChannel(StateCaller.Fixture, new UpdateChannelInput(lounge.Id, UserLimit: limit)).ValueOrThrow();
        lounge.Join(guild.Member("alice"));
        using var client = await StartAsync(discord);

        await client.UpdateVoiceStateAsync(new(guild.Id, lounge.Id), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(enters, client.Cache.Guilds[guild.Id].VoiceStates.ContainsKey(discord.ApplicationId));

        // The bot counts too, and does not shut itself out: changing its flags inside a full channel is not an entry.
        if (enters)
        {
            await client.UpdateVoiceStateAsync(new(guild.Id, lounge.Id) { SelfDeaf = true }, cancellationToken: Ct);
            await discord.Gateway.FlushAsync(Ct);
            Assert.True(client.Cache.Guilds[guild.Id].VoiceStates[discord.ApplicationId].IsSelfDeafened);
        }
    }
}
