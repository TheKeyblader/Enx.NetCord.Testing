using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// <c>Interaction.Guild</c> on the direct path (M2-10): with the transport <see cref="InteractionTransport.Gateway"/>, the guild a Gateway client's
/// cache holds after its <c>GUILD_CREATE</c>, built from the state's projection at execution; <see langword="null"/> with the transport
/// <see cref="InteractionTransport.Http"/> (NetCord's HTTP interactions have no cache) and in a DM.
/// </summary>
public sealed class InteractionGuildTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<T> ReceiveAsync<T>(InteractionRequest request, InteractionTransport transport = InteractionTransport.Gateway)
        where T : Interaction
    {
        T? received = null;
        await request.ExecuteAsync(
            i =>
            {
                received = Assert.IsType<T>(i);
                return Task.CompletedTask;
            },
            new InteractionExecutionOptions { Transport = transport },
            Ct
        );
        return received!;
    }

    [Fact]
    [Parity("field:guild-context")]
    [Parity("interaction:2/chat_input")]
    [Parity("harness:direct-gateway-transport")]
    public async Task ExecuteAsync_SlashCommandInAGuild_GuildIsTheCachedGuildWithChannelsRolesAndTheBotOnly()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var general = guild.TextChannel("general");
        var voice = guild.VoiceChannel("lounge");
        var mods = guild.Role("mods");
        var alice = guild.Member("alice");
        guild.Member("bob");

        var received = await ReceiveAsync<SlashCommandInteraction>(discord.Interactions.SlashCommand("ping", alice, general.Id));

        var cached = Assert.IsType<Guild>(received.Guild);
        Assert.Equal(guild.Id, cached.Id);
        Assert.Equal("Test", cached.Name);
        Assert.False(cached.IsUnavailable);
        Assert.False(cached.IsOwner);
        Assert.Equal([general.Id, voice.Id], cached.Channels.Keys.Order());
        Assert.Equal("general", Assert.IsType<TextGuildChannel>(cached.Channels[general.Id]).Name);
        Assert.IsType<VoiceGuildChannel>(cached.Channels[voice.Id]);
        Assert.Equal([guild.Id, mods], cached.Roles.Keys.Order());
        Assert.Equal("mods", cached.Roles[mods].Name);

        // Without GUILD_PRESENCES (NetCord's default intents), GUILD_CREATE carries the bot and the members in voice, nobody here;
        // member_count counts everyone: the seeded owner, the bot, alice and bob.
        Assert.Equal(discord.ApplicationId, Assert.Single(cached.Users).Key);
        Assert.Equal(4, cached.UserCount);
        Assert.False(cached.IsLarge);
        Assert.Equal(cached.Users[discord.ApplicationId].JoinedAt, cached.JoinedAt);
        Assert.Empty(cached.VoiceStates);
        Assert.Empty(cached.Presences);
    }

    [Fact]
    [Parity("field:guild-context")]
    public async Task ExecuteAsync_GuildChangedBeforeExecution_GuildIsReadAtExecution()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var request = discord.Interactions.SlashCommand("ping", alice, general.Id);
        using var rest = discord.CreateRestClient();
        await rest.ModifyGuildAsync(guild.Id, g => g.Name = "Renamed", cancellationToken: Ct);
        var news = await rest.CreateGuildChannelAsync(guild.Id, new("news", ChannelType.TextGuildChannel), cancellationToken: Ct);

        var received = await ReceiveAsync<SlashCommandInteraction>(request);

        Assert.Equal("Renamed", received.Guild!.Name);
        Assert.Equal("news", Assert.IsType<TextGuildChannel>(received.Guild.Channels[news.Id]).Name);
    }

    [Fact]
    [Parity("field:guild-context")]
    [Parity("harness:direct-gateway-transport")]
    public async Task ExecuteAsync_GatewayClientReady_GuildMatchesTheGuildInTheClientCache()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        guild.Role("mods");
        var alice = guild.Member("alice");
        using var client = discord.CreateGatewayClient();
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        await discord.Gateway.FlushAsync(Ct);

        var received = await ReceiveAsync<SlashCommandInteraction>(discord.Interactions.SlashCommand("ping", alice, general.Id));

        var expected = client.Cache.Guilds[guild.Id];
        var actual = received.Guild!;
        Assert.Equal(expected.Name, actual.Name);
        Assert.Equal(expected.OwnerId, actual.OwnerId);
        Assert.Equal(expected.JoinedAt, actual.JoinedAt);
        Assert.Equal(expected.UserCount, actual.UserCount);
        Assert.Equal(expected.IsLarge, actual.IsLarge);
        Assert.Equal(expected.Channels.Keys.Order(), actual.Channels.Keys.Order());
        Assert.Equal(expected.Roles.Keys.Order(), actual.Roles.Keys.Order());
        Assert.Equal(expected.Users.Keys.Order(), actual.Users.Keys.Order());
        Assert.Equal(expected.PreferredLocale, actual.PreferredLocale);
    }

    [Fact]
    [Parity("field:guild-context")]
    [Parity("harness:direct-gateway-transport")]
    public async Task ExecuteAsync_BotInVoice_GuildListsItsVoiceStateUntilItLeaves()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var lounge = guild.VoiceChannel("lounge");
        var alice = guild.Member("alice");
        using var client = discord.CreateGatewayClient();
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        await client.UpdateVoiceStateAsync(new(guild.Id, lounge.Id) { SelfDeaf = true }, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var joined = await ReceiveAsync<SlashCommandInteraction>(discord.Interactions.SlashCommand("ping", alice, general.Id));
        await client.UpdateVoiceStateAsync(new(guild.Id, null), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        var left = await ReceiveAsync<SlashCommandInteraction>(discord.Interactions.SlashCommand("ping", alice, general.Id));

        var (userId, state) = Assert.Single(joined.Guild!.VoiceStates);
        Assert.Equal(discord.ApplicationId, userId);
        Assert.Equal((guild.Id, lounge.Id, true, false), (state.GuildId, state.ChannelId, state.IsSelfDeafened, state.IsSelfMuted));
        Assert.Equal(discord.ApplicationId, Assert.Single(joined.Guild.Users).Key); // in voice or not, the bot is listed once
        Assert.Empty(left.Guild!.VoiceStates);
    }

    [Fact]
    [Parity("field:guild-context")]
    [Parity("harness:direct-gateway-transport")]
    public async Task ExecuteAsync_ThirdPartyInVoice_GuildListsItInVoiceStatesAndUsers()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var lounge = guild.VoiceChannel("lounge");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");

        lounge.Join(bob, new() { SelfMute = true });

        var received = await ReceiveAsync<SlashCommandInteraction>(discord.Interactions.SlashCommand("ping", alice, general.Id));

        // GUILD_CREATE without GUILD_PRESENCES: the bot and the members in voice; alice, who invokes the command, is in neither list.
        var cached = received.Guild!;
        var (userId, state) = Assert.Single(cached.VoiceStates);
        Assert.Equal(bob, userId);
        Assert.Equal((bob, lounge.Id, true), (state.UserId, state.ChannelId, state.IsSelfMuted));
        Assert.Null(state.User); // an element of voice_states has no member (hypothesis, UR-144)
        Assert.Equal(new[] { discord.ApplicationId, bob }.Order(), cached.Users.Keys.Order());
        Assert.Equal("bob", cached.Users[bob].Username);
        Assert.Equal(4, cached.UserCount); // the seeded owner, the bot, alice and bob
    }

    [Fact]
    [Parity("field:guild-context")]
    [Parity("harness:direct-gateway-transport")]
    public async Task ExecuteAsync_ThirdPartiesWithAPresence_GuildListsOnlyThoseInVoiceWhoAreNotOffline()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var lounge = guild.VoiceChannel("lounge");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var carol = guild.Member("carol");
        discord.Seed.SetPresence(alice, UserStatusType.Online);
        discord.Seed.SetPresence(bob, UserStatusType.Idle);
        lounge.Join(bob);
        lounge.Join(carol);

        var received = await ReceiveAsync<SlashCommandInteraction>(discord.Interactions.SlashCommand("ping", alice, general.Id));

        // GUILD_CREATE without GUILD_PRESENCES: only the listed members have a presence. alice is online but not in voice; carol is in voice
        // but offline.
        var cached = received.Guild!;
        Assert.Equal(new[] { discord.ApplicationId, bob, carol }.Order(), cached.Users.Keys.Order());
        var (userId, presence) = Assert.Single(cached.Presences);
        Assert.Equal(bob, userId);
        Assert.Equal((bob, guild.Id, UserStatusType.Idle), (presence.User.Id, presence.GuildId, presence.Status));
    }

    [Fact]
    [Parity("field:guild-context")]
    [Parity("interaction:2/user")]
    [Parity("interaction:2/message")]
    public async Task ExecuteAsync_UserAndMessageCommands_GuildIsTheCachedGuild()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var message = general.Message("hello", bob);

        var user = await ReceiveAsync<UserCommandInteraction>(discord.Interactions.UserCommand("Inspect", alice, general.Id, bob));
        var quoted = await ReceiveAsync<MessageCommandInteraction>(discord.Interactions.MessageCommand("Quote", alice, message));

        Assert.Equal("Test", user.Guild!.Name);
        Assert.Equal(guild.Id, quoted.Guild!.Id);
        Assert.Contains(general.Id, quoted.Guild.Channels.Keys);
    }

    [Fact]
    [Parity("field:guild-context")]
    [Parity("interaction:3/button")]
    [Parity("interaction:3/string_select")]
    [Parity("interaction:5")]
    [Parity("interaction:4")]
    public async Task ExecuteAsync_ComponentsModalAndAutocomplete_GuildIsTheCachedGuild()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var panel = await ComponentInteractionTests.PanelAsync(
            discord,
            alice,
            general.Id,
            new ActionRowProperties([new ButtonProperties("feedback", "Feedback", ButtonStyle.Primary)]),
            new StringMenuProperties("colors", [new("Red", "red")])
        );
        Guild? clicked = null;

        var opened = await discord
            .Interactions.Button("feedback", alice, panel)
            .ExecuteAsync(
                i =>
                {
                    clicked = i.Guild;
                    return i.SendResponseAsync(
                        InteractionCallback.Modal(
                            new ModalProperties(
                                "form",
                                "Form",
                                [new LabelProperties("Comment", new TextInputProperties("comment", TextInputStyle.Short))]
                            )
                        ),
                        cancellationToken: Ct
                    );
                },
                cancellationToken: Ct
            );
        var chosen = await ReceiveAsync<StringMenuInteraction>(discord.Interactions.StringMenu("colors", alice, panel, "red"));
        var submitted = await ReceiveAsync<ModalInteraction>(discord.Interactions.ModalSubmit(opened).WithText("comment", "ok"));
        var autocomplete = await ReceiveAsync<AutocompleteInteraction>(
            discord.Interactions.SlashCommand("pick", alice, general.Id).Autocomplete("fruit", "ap")
        );

        Assert.Equal(guild.Id, clicked!.Id);
        Assert.Equal(guild.Id, chosen.Guild!.Id);
        Assert.Equal(guild.Id, submitted.Guild!.Id);
        Assert.Equal(guild.Id, autocomplete.Guild!.Id);
    }

    [Fact]
    [Parity("field:guild-context")]
    [Parity("harness:direct-http-transport")]
    public async Task ExecuteAsync_HttpTransport_GuildIsNullAsForAnHttpBot()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");

        var received = await ReceiveAsync<SlashCommandInteraction>(
            discord.Interactions.SlashCommand("ping", alice, general.Id),
            InteractionTransport.Http
        );

        Assert.Null(received.Guild);
        Assert.Equal(guild.Id, received.GuildId);
        Assert.Equal(guild.Id, received.GuildReference!.Id);
    }

    [Fact]
    [Parity("field:dm-context")]
    public async Task ExecuteAsync_DMWithTheBot_GuildIsNull()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);

        var received = await ReceiveAsync<SlashCommandInteraction>(discord.Interactions.SlashCommand("ping", alice, dm.Id));

        Assert.Null(received.Guild);
    }

    [Fact]
    [Parity("field:guild-context")]
    public async Task ProjectInteractionGuild_UnknownGuildOrGuildWithoutTheBot_ReturnsNull()
    {
        await using var discord = FakeDiscord.Create();
        var joined = discord.Seed.Guild("Joined");
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        var left = discord.Seed.Guild("Left");
        left.RemoveMember(discord.ApplicationId);
        var installed = discord.Seed.Guild("Installed", withBot: false);
        installed.InstallApplication();

        Assert.Equal(joined.Id, discord.State.ProjectInteractionGuild(joined.Id)!.Guild.Id);
        Assert.Null(discord.State.ProjectInteractionGuild(elsewhere.Id));
        Assert.Null(discord.State.ProjectInteractionGuild(installed.Id));
        Assert.Null(discord.State.ProjectInteractionGuild(left.Id));
        Assert.Null(discord.State.ProjectInteractionGuild(ulong.MaxValue));
    }

    [Fact]
    [Parity("field:guild-context")]
    public async Task ExecuteAsync_GuildOfTheCache_ActsOnTheFakeThroughTheInteractionClient()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        IReadOnlyList<IGuildChannel>? channels = null;

        await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(async i => channels = [.. await i.Guild!.GetChannelsAsync(cancellationToken: Ct)], cancellationToken: Ct);

        Assert.Equal(general.Id, Assert.Single(channels!).Id);
        Assert.Contains(discord.Recorded.Requests, r => r.RouteTemplate == "/guilds/{guild_id}/channels");
    }
}
