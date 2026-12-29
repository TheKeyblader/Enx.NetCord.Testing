using Enx.NetCord.Testing;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

// Exactly the usings the guide gives, in a namespace that imports nothing else of the repository.
namespace DocGuides;

/// <summary>
/// The C# snippets of <c>docs/guides/03-gateway.md</c>, and the claims around them that no test of the library settles. This
/// project has no access to the internals of the libraries: what compiles here compiles for a reader.
/// </summary>
public sealed class GatewayGuideTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Introduction: a delay guard on a test that waits for the fake.
    [Fact(Timeout = 30_000)]
    public async Task WaitForReadyAsync_StartedClient_Completes()
    {
        var ct = TestContext.Current.CancellationToken; // not Ct: xUnit1069

        await using var discord = FakeDiscord.Create();
        using var client = discord.CreateGatewayClient();
        await client.StartAsync(cancellationToken: ct);
        await discord.Gateway.WaitForReadyAsync(client, ct);
    }

    // "Connecter un client et attendre qu'il soit prêt", then "Provoquer un event, puis FlushAsync".
    [Fact]
    public async Task FlushAsync_MessageSeededThenSentByRest_TheHandlerReceivedBoth()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var general = guild.TextChannel("general");

        using var client = discord.CreateGatewayClient(
            new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.MessageContent }
        );
        var received = new List<string>();
        client.MessageCreate += message =>
        {
            received.Add(message.Content);
            return default;
        };

        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        general.Message("seeded", alice);
        await discord.Gateway.FlushAsync(Ct);

        using var rest = discord.CreateRestClient();
        await rest.SendMessageAsync(general.Id, new MessageProperties { Content = "sent by REST" }, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(["seeded", "sent by REST"], received);
    }

    // "Répondre à un message", on the fake and the seed of the first section.
    [Fact]
    public async Task Message_SeededWithReplyTo_TheHandlerReceivesTheReplyAndTheMention()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var general = guild.TextChannel("general");

        var bob = guild.Member("bob");
        var question = general.Message("Anyone there?", alice);

        using var client = discord.CreateGatewayClient(
            new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.MessageContent }
        );
        Message? reply = null;
        client.MessageCreate += message =>
        {
            reply = message;
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        general.Message("Yes!", bob, options: new SeededMessageOptions { ReplyTo = question });
        await discord.Gateway.FlushAsync(Ct);

        Assert.NotNull(reply);
        Assert.Equal(MessageType.Reply, reply.Type);
        Assert.Equal("Anyone there?", reply.ReferencedMessage!.Content);
        Assert.Contains(reply.MentionedUsers, user => user.Id == alice);
    }

    // "Mettre un tiers en vocal", on the fake and the seed of the first section.
    [Fact]
    public async Task JoinThenLeave_ThirdPartyInVoice_TheCacheFollows()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");

        var lounge = guild.VoiceChannel("lounge");

        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildVoiceStates });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        lounge.Join(alice, new SeededVoiceStateOptions { SelfMute = true });
        guild.SetMemberDeaf(alice, true);
        await discord.Gateway.FlushAsync(Ct);

        var voice = client.Cache.Guilds[guild.Id].VoiceStates[alice];
        Assert.Equal(lounge.Id, voice.ChannelId);
        Assert.True(voice.IsSelfMuted);
        Assert.True(voice.IsDeafened);

        lounge.Leave(alice);
        await discord.Gateway.FlushAsync(Ct);

        Assert.False(client.Cache.Guilds[guild.Id].VoiceStates.ContainsKey(alice));
    }

    // "Donner une présence à un tiers", on the fake and the seed of the first section.
    [Fact]
    public async Task SetPresence_ThirdPartyPresence_TheCacheAndTheHandlerSeeIt()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");

        discord.Seed.SetPresence(alice, UserStatusType.Idle); // before the client starts: part of GUILD_CREATE

        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildPresences });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        Assert.Equal(UserStatusType.Idle, client.Cache.Guilds[guild.Id].Presences[alice].Status);

        Presence? updated = null;
        client.PresenceUpdate += presence =>
        {
            updated = presence;
            return default;
        };

        discord.Seed.SetPresence(
            alice,
            UserStatusType.Online,
            new SeededPresenceOptions { Activities = [new SeededActivity("Rocket League")], Platforms = [Platform.Mobile] }
        );
        await discord.Gateway.FlushAsync(Ct);

        Assert.NotNull(updated);
        Assert.Equal("Rocket League", updated.Activities[0].Name);
        Assert.Equal(UserStatusType.Online, updated.Platform[Platform.Mobile]);
    }

    // "Intents": NetCord's default intents.
    [Fact]
    public async Task MessageCreate_DefaultIntents_HidesTheContentUnlessTheBotIsMentioned()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var general = guild.TextChannel("general");

        using var client = discord.CreateGatewayClient(); // NetCord default: AllNonPrivileged
        var received = new List<string>();
        client.MessageCreate += message =>
        {
            received.Add(message.Content);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        general.Message("hidden", alice);
        general.Message($"<@{discord.ApplicationId}> visible", alice);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(["", $"<@{discord.ApplicationId}> visible"], received);
    }

    // "Intents": a privileged intent the application does not have.
    [Fact]
    public async Task WaitForReadyAsync_IntentNotEnabledForTheApplication_ThrowsWithTheCloseCode()
    {
        await using var discord = FakeDiscord.Create(new() { PrivilegedIntents = GatewayIntents.GuildUsers });
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.MessageContent });

        await client.StartAsync(cancellationToken: Ct);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => discord.Gateway.WaitForReadyAsync(client, Ct));

        Assert.Contains("4014", error.Message, StringComparison.Ordinal);
    }

    // "The three privileged intents are enabled by default."
    [Fact]
    public async Task WaitForReadyAsync_DefaultOptions_AcceptsTheThreePrivilegedIntents()
    {
        await using var discord = FakeDiscord.Create();
        using var client = discord.CreateGatewayClient(
            new() { Intents = GatewayIntents.GuildUsers | GatewayIntents.GuildPresences | GatewayIntents.MessageContent }
        );

        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        Assert.NotNull(client.SessionId);
    }

    // "Client shardé".
    [Fact]
    public async Task CreateShardedGatewayClient_TwoShards_TheShardOfTheGuildCachesIt()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");

        using var sharded = discord.CreateShardedGatewayClient(new() { TotalShardCount = 2, IntentsFactory = _ => GatewayIntents.Guilds });
        await sharded.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(sharded, Ct);

        guild.TextChannel("new");
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(2, sharded.Count);
        Assert.True(sharded.GetShardForGuild(guild.Id).Cache.Guilds.ContainsKey(guild.Id));
    }

    // "Coupures, reconnexion, session invalidée", on the setup of the first section.
    [Fact]
    public async Task Commands_DisconnectReconnectThenInvalidate_ResumeTwiceThenIdentify()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var general = guild.TextChannel("general");
        using var client = discord.CreateGatewayClient(
            new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.MessageContent }
        );
        var received = new List<string>();
        client.MessageCreate += message =>
        {
            received.Add(message.Content);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var resumed = 0;
        client.Resume += () =>
        {
            resumed++;
            return default;
        };
        var session = client.SessionId;

        // Lost connection: NetCord reconnects and resumes the same session.
        discord.Gateway.Disconnect(DiscordGatewayCloseCode.UnknownError);
        general.Message("while reconnecting", alice);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        Assert.Equal(session, client.SessionId);
        Assert.Equal(1, resumed);
        Assert.Equal(["while reconnecting"], received);

        // Reconnect (opcode 7): same outcome.
        discord.Gateway.RequestReconnect(client);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(session, client.SessionId);
        Assert.Equal(2, resumed);

        // Invalid Session (opcode 9): NetCord identifies again and gets a new session.
        discord.Gateway.InvalidateSession(client: client);
        await discord.Gateway.FlushAsync(Ct);

        Assert.NotEqual(session, client.SessionId);
        Assert.Equal(2, resumed);
    }

    // Table of the commands, InvalidateSession: "nothing is replayed".
    [Fact]
    public async Task InvalidateSession_MessageCreatedBeforeTheNewSession_IsNotReplayed()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var general = guild.TextChannel("general");
        using var client = discord.CreateGatewayClient(
            new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.MessageContent }
        );
        var received = new List<string>();
        client.MessageCreate += message =>
        {
            received.Add(message.Content);

            // NetCord reads nothing while its handler runs: the message below is created before it can identify again.
            if (message.Content == "trigger")
            {
                discord.Gateway.InvalidateSession(client: client);
                general.Message("lost", alice);
            }

            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        general.Message("trigger", alice);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        general.Message("after", alice);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(["trigger", "after"], received);
    }

    // "La règle : un FlushAsync entre deux commandes": without it, the second one may find no ready session.
    [Fact]
    public async Task Disconnect_TwiceWithoutABarrier_TheSecondFindsNoReadySession()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var general = guild.TextChannel("general");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages });
        Exception? second = null;
        client.MessageCreate += _ =>
        {
            // From a handler, so that NetCord cannot have reconnected between the two commands.
            discord.Gateway.Disconnect(DiscordGatewayCloseCode.UnknownError);
            second = Record.Exception(() => discord.Gateway.Disconnect(DiscordGatewayCloseCode.UnknownError));
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        general.Message("trigger", alice);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        Assert.IsType<InvalidOperationException>(second);
    }

    // "Recevoir une interaction : DispatchAsync".
    [Fact]
    public async Task DispatchAsync_HandlerAnswers_TheResultHoldsTheMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var general = guild.TextChannel("general");

        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        client.InteractionCreate += async interaction =>
            await interaction.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var result = await discord.Interactions.SlashCommand("ping", alice, general.Id).DispatchAsync(Ct);

        result.ShouldHaveRespondedWithMessage(m => m.Content == "pong");
    }

    // "Exception d'un handler", on the fake and the seed of the first section.
    [Fact]
    public async Task DispatchAsync_HandlerThrowsAfterItsResponse_RethrowsAndGetResultHoldsTheMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var general = guild.TextChannel("general");

        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        ulong interactionId = 0;
        client.InteractionCreate += async interaction =>
        {
            interactionId = interaction.Id;
            await interaction.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
            throw new InvalidOperationException("broken handler");
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord.Interactions.SlashCommand("ping", alice, general.Id).DispatchAsync(Ct)
        );

        Assert.Equal("broken handler", error.Message);
        discord.Interactions.GetResult(interactionId).ShouldHaveRespondedWithMessage(m => m.Content == "pong");
    }

    // "Envoyer un event à la main avec Dispatch".
    [Fact]
    public async Task Dispatch_GuildIntegrationsUpdate_TheHandlerReceivesIt()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");

        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildIntegrations });
        var updated = new List<ulong>();
        client.GuildIntegrationsUpdate += args =>
        {
            updated.Add(args.GuildId);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        discord.Gateway.Dispatch("GUILD_INTEGRATIONS_UPDATE", $$"""{"guild_id":"{{guild.Id}}"}""", guild.Id);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([guild.Id], updated);
    }

    // "Lire et affirmer les frames Gateway", on the fake and the seed of the first section.
    [Fact]
    public async Task GatewayFrames_MemberJoins_TheDispatchAndTheMembersRequestAreRecorded()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");

        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildUsers });
        client.GuildUserAdd += user => client.RequestGuildUsersAsync(new(user.GuildId) { Query = "" }, cancellationToken: Ct);
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var before = discord.Recorded.GatewayFrames.Count;

        var bob = guild.Member("bob");
        await discord.Gateway.FlushAsync(Ct);

        var frames = discord.Recorded.GatewayFrames.Skip(before).ToList();
        var added = frames.ShouldHaveDispatchedOnce("GUILD_MEMBER_ADD");
        var request = frames.ShouldHaveSentOnce(GatewayOpcode.RequestGuildUsers);
        frames.ShouldNotHaveDispatched("MESSAGE_CREATE");

        // The fake writes IDs as strings, like Discord; NetCord writes the IDs of its commands as numbers.
        Assert.Equal($"{bob}", added.Data!.Value.GetProperty("user").GetProperty("id").GetString());
        Assert.Equal(guild.Id, request.Data!.Value.GetProperty("guild_id").GetUInt64());
    }

    // "Ce que le bot voit".
    [Fact]
    public async Task SetPermissionOverwrite_ChannelHiddenFromTheBot_ItIsObfuscatedAndSilentUntilTheOverwriteIsRemoved()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var alice = guild.Member("alice");
        var general = guild.TextChannel("general");
        var staff = guild.TextChannel("staff");
        staff.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);

        using var client = discord.CreateGatewayClient(
            new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.MessageContent }
        );
        var received = new List<string>();
        client.MessageCreate += message =>
        {
            received.Add(message.Content);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        staff.Message("secret", alice);
        general.Message("hello", alice);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(["hello"], received);
        Assert.IsType<ObfuscatedGuildChannel>(client.Cache.Guilds[guild.Id].Channels[staff.Id]);

        staff.RemovePermissionOverwrite(guild.Id); // CHANNEL_UPDATE: the bot sees the channel again
        await discord.Gateway.FlushAsync(Ct);

        Assert.IsType<TextGuildChannel>(client.Cache.Guilds[guild.Id].Channels[staff.Id]);
    }

    // "Limites connues": the voice state of the bot.
    [Fact]
    public async Task UpdateVoiceStateAsync_VoiceChannel_TheCacheHoldsTheStateOfTheBot()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge"); // before the client starts

        // client: started with Guilds | GuildVoiceStates, and ready
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildVoiceStates });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        await client.UpdateVoiceStateAsync(new(guild.Id, lounge.Id), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(lounge.Id, client.Cache.Guilds[guild.Id].VoiceStates[discord.ApplicationId].ChannelId);
    }
}
