using System.Globalization;
using System.Text;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// Command requests checked against the commands visible where they are invoked (M2-11, ADR 0007, § 1): the guild's commands and the usable
/// global ones; a known name gives <c>data.id</c> (and <c>data.guild_id</c> for a guild command) and checks the subcommand path and the options;
/// an unknown name is refused while any command is visible; without any visible command the command is ad hoc. Every refusal is a local
/// <see cref="InvalidOperationException"/>, raised before the handler runs and before anything is committed.
/// </summary>
public sealed class CommandRegistryValidationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Fixture(
        FakeDiscord Discord,
        RestClient Rest,
        SeededGuild Guild,
        ulong General,
        ulong Voice,
        ulong Alice,
        ulong Role
    ) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Rest.Dispose();
            await Discord.DisposeAsync();
        }
    }

    private static Fixture Seed()
    {
        var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0); // the bot with what @everyone grants
        var general = guild.TextChannel("general");
        var voice = guild.VoiceChannel("voice");
        return new Fixture(discord, discord.CreateRestClient(), guild, general.Id, voice.Id, guild.Member("alice"), guild.Role("mods"));
    }

    // A command that uses every rule of M2-11 on its leaf options.
    private static async Task<ApplicationCommand> RegisterRichCommandAsync(Fixture f) =>
        await f.Rest.CreateGuildApplicationCommandAsync(
            f.Discord.ApplicationId,
            f.Guild.Id,
            new SlashCommandProperties("settings", "Settings")
            {
                Options =
                [
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.String, "mode", "Mode")
                    {
                        Required = true,
                        Choices =
                        [
                            new ApplicationCommandOptionChoiceProperties("Fast", "fast"),
                            new ApplicationCommandOptionChoiceProperties("Slow", "slow"),
                        ],
                    },
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.Integer, "count", "Count")
                    {
                        MinValue = 1,
                        MaxValue = 10,
                    },
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.Integer, "level", "Level")
                    {
                        Choices =
                        [
                            new ApplicationCommandOptionChoiceProperties("One", 1),
                            new ApplicationCommandOptionChoiceProperties("Two", 2),
                        ],
                    },
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.Double, "ratio", "Ratio")
                    {
                        MinValue = 0,
                        MaxValue = 1,
                    },
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.Double, "scale", "Scale")
                    {
                        Choices =
                        [
                            new ApplicationCommandOptionChoiceProperties("Half", 0.5),
                            new ApplicationCommandOptionChoiceProperties("Double", 2),
                        ],
                    },
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.String, "note", "Note")
                    {
                        MinLength = 2,
                        MaxLength = 5,
                    },
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.Boolean, "loud", "Loud"),
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.User, "who", "Who"),
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.Channel, "where", "Where")
                    {
                        ChannelTypes = [ChannelType.TextGuildChannel],
                    },
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.Role, "role", "Role"),
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.Mentionable, "ping", "Ping"),
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.String, "query", "Query") { Autocomplete = true },
                ],
            },
            cancellationToken: Ct
        );

    private static async Task<ApplicationCommand> RegisterTreeCommandAsync(Fixture f) =>
        await f.Rest.CreateGuildApplicationCommandAsync(
            f.Discord.ApplicationId,
            f.Guild.Id,
            new SlashCommandProperties("config", "Config")
            {
                Options =
                [
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.SubCommand, "show", "Show"),
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.SubCommandGroup, "roles", "Roles")
                    {
                        Options =
                        [
                            new ApplicationCommandOptionProperties(ApplicationCommandOptionType.SubCommand, "add", "Add")
                            {
                                Options =
                                [
                                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.Role, "role", "Role")
                                    {
                                        Required = true,
                                    },
                                ],
                            },
                        ],
                    },
                ],
            },
            cancellationToken: Ct
        );

    private static async Task<Interaction> ReceiveAsync(InteractionRequest request)
    {
        Interaction? received = null;
        await request.ExecuteAsync(
            i =>
            {
                received = i;
                return Task.CompletedTask;
            },
            cancellationToken: Ct
        );
        return received!;
    }

    // The request is refused before the handler runs: the handler is never called.
    private static async Task<InvalidOperationException> RefusedAsync(InteractionRequest request)
    {
        var called = false;
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            request.ExecuteAsync(
                _ =>
                {
                    called = true;
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            )
        );
        Assert.False(called);
        return exception;
    }

    private static JsonElement Materialize(FakeDiscord discord, InteractionRequest request)
    {
        var (_, payload) = discord.Interactions.Materialize(request, InteractionDelivery.Direct);
        using var document = JsonDocument.Parse(payload);
        return document.RootElement.Clone();
    }

    private static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);

    // ----- names and visibility ---------------------------------------------------------------------------------------------

    [Fact]
    [Parity("interaction:2/chat_input")]
    [Parity("option:3")]
    [Parity("option:4")]
    [Parity("option:5")]
    [Parity("option:6")]
    [Parity("option:7")]
    [Parity("option:8")]
    [Parity("option:9")]
    [Parity("option:10")]
    public async Task ExecuteAsync_EveryOptionWithinItsDefinition_ReachesTheHandlerWithTheRegisteredId()
    {
        await using var f = Seed();
        var command = await RegisterRichCommandAsync(f);

        var received = (SlashCommandInteraction)
            await ReceiveAsync(
                f.Discord.Interactions.SlashCommand("settings", f.Alice, f.General)
                    .WithString("mode", "fast")
                    .WithInteger("count", 10)
                    .WithInteger("level", 2)
                    .WithNumber("ratio", 0)
                    .WithNumber("scale", 0.5)
                    .WithString("note", "abcde")
                    .WithBoolean("loud", true)
                    .WithUser("who", f.Alice)
                    .WithChannel("where", f.General)
                    .WithRole("role", f.Role)
                    .WithMentionable("ping", f.Role)
                    .WithString("query", "anything")
            );

        Assert.Equal(command.Id, received.Data.Id);
        Assert.Equal(12, received.Data.Options.Count);
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task Materialize_GuildCommand_WritesDataGuildId_GlobalCommandDoesNot()
    {
        await using var f = Seed();
        var local = await f.Rest.CreateGuildApplicationCommandAsync(
            f.Discord.ApplicationId,
            f.Guild.Id,
            new SlashCommandProperties("local", "Local"),
            cancellationToken: Ct
        );
        var global = await f.Rest.CreateGlobalApplicationCommandAsync(
            f.Discord.ApplicationId,
            new SlashCommandProperties("global", "Global"),
            cancellationToken: Ct
        );

        var localData = Materialize(f.Discord, f.Discord.Interactions.SlashCommand("local", f.Alice, f.General)).GetProperty("data");
        var globalData = Materialize(f.Discord, f.Discord.Interactions.SlashCommand("global", f.Alice, f.General)).GetProperty("data");

        Assert.Equal(Id(local.Id), localData.GetProperty("id").GetString());
        Assert.Equal(Id(f.Guild.Id), localData.GetProperty("guild_id").GetString());
        Assert.Equal(Id(global.Id), globalData.GetProperty("id").GetString());
        Assert.False(globalData.TryGetProperty("guild_id", out _));
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_UnknownNameWhileCommandsAreVisible_ThrowsListingTheVisibleCommands()
    {
        await using var f = Seed();
        var target = f.Discord.Seed.User("carol");
        await f.Rest.CreateGlobalApplicationCommandAsync(
            f.Discord.ApplicationId,
            new SlashCommandProperties("ping", "Ping"),
            cancellationToken: Ct
        );
        await f.Rest.CreateGuildApplicationCommandAsync(
            f.Discord.ApplicationId,
            f.Guild.Id,
            new UserCommandProperties("Inspect"),
            cancellationToken: Ct
        );

        var slash = await RefusedAsync(f.Discord.Interactions.SlashCommand("pign", f.Alice, f.General));
        var user = await RefusedAsync(f.Discord.Interactions.UserCommand("inspect", f.Alice, f.General, target));

        foreach (var exception in new[] { slash, user })
        {
            Assert.Contains("/ping", exception.Message, StringComparison.Ordinal);
            Assert.Contains("user command 'Inspect'", exception.Message, StringComparison.Ordinal);
        }

        Assert.Contains("slash command '/pign'", slash.Message, StringComparison.Ordinal);
        Assert.Contains("user command 'inspect'", user.Message, StringComparison.Ordinal);
    }

    // "Without a visible command" is read strictly: any visible command, of any type, makes an unknown name a fault (decision to review, UR-101).
    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_SameNameOfAnotherType_IsNotTheVisibleCommand()
    {
        await using var f = Seed();
        await f.Rest.CreateGlobalApplicationCommandAsync(
            f.Discord.ApplicationId,
            new UserCommandProperties("inspect"),
            cancellationToken: Ct
        );

        var exception = await RefusedAsync(f.Discord.Interactions.SlashCommand("inspect", f.Alice, f.General));

        Assert.Contains("user command 'inspect'", exception.Message, StringComparison.Ordinal);
    }

    // A command of guild A invoked in guild B, where nothing is visible, is ad hoc (decision to review, UR-101).
    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_OnlyAnotherGuildHasCommands_IsAdHocHere()
    {
        await using var f = Seed();
        var other = f.Discord.Seed.Guild("Other");
        var registered = await f.Rest.CreateGuildApplicationCommandAsync(
            f.Discord.ApplicationId,
            other.Id,
            new SlashCommandProperties("ping", "Ping"),
            cancellationToken: Ct
        );

        var first = (SlashCommandInteraction)
            await ReceiveAsync(f.Discord.Interactions.SlashCommand("ping", f.Alice, f.General).WithString("free", "x"));
        var second = (SlashCommandInteraction)await ReceiveAsync(f.Discord.Interactions.SlashCommand("ping", f.Alice, f.General));

        Assert.NotEqual(registered.Id, first.Data.Id);
        Assert.Equal(first.Data.Id, second.Data.Id);
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_DMWithOnlyGuildCommands_IsAdHoc()
    {
        await using var f = Seed();
        var dm = f.Discord.Seed.DMChannel(f.Alice);
        await f.Rest.CreateGuildApplicationCommandAsync(
            f.Discord.ApplicationId,
            f.Guild.Id,
            new SlashCommandProperties("ping", "Ping"),
            cancellationToken: Ct
        );

        var received = (SlashCommandInteraction)await ReceiveAsync(f.Discord.Interactions.SlashCommand("anything", f.Alice, dm.Id));

        Assert.Equal("anything", received.Data.Name);
    }

    // contexts and dm_permission are applied together; an unusable global command is refused explicitly (hypothesis, to confirm, UR-102).
    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_GlobalCommandWhoseContextsExcludeTheGuild_ThrowsNamingItsContexts()
    {
        await using var f = Seed();
        await f.Rest.CreateGlobalApplicationCommandAsync(
            f.Discord.ApplicationId,
            new SlashCommandProperties("dmonly", "DM only") { Contexts = [InteractionContextType.BotDMChannel] },
            cancellationToken: Ct
        );

        var exception = await RefusedAsync(f.Discord.Interactions.SlashCommand("dmonly", f.Alice, f.General));

        Assert.Contains("GUILD (0)", exception.Message, StringComparison.Ordinal);
    }

    // The guild's command hides the global one of the same type and name (UR-049), even when the global one is unusable here (UR-102).
    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_GuildCommandHidesAGlobalOneUnusableInTheGuild_UsesTheGuildCommandWithoutRefusal()
    {
        await using var f = Seed();
        await f.Rest.CreateGlobalApplicationCommandAsync(
            f.Discord.ApplicationId,
            new SlashCommandProperties("ping", "DM only") { Contexts = [InteractionContextType.BotDMChannel] },
            cancellationToken: Ct
        );
        var local = await f.Rest.CreateGuildApplicationCommandAsync(
            f.Discord.ApplicationId,
            f.Guild.Id,
            new SlashCommandProperties("ping", "Local"),
            cancellationToken: Ct
        );

        var received = (SlashCommandInteraction)await ReceiveAsync(f.Discord.Interactions.SlashCommand("ping", f.Alice, f.General));
        var data = Materialize(f.Discord, f.Discord.Interactions.SlashCommand("ping", f.Alice, f.General)).GetProperty("data");

        Assert.Equal(local.Id, received.Data.Id);
        Assert.Equal(Id(f.Guild.Id), data.GetProperty("guild_id").GetString());
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_GlobalCommandWhoseContextsExcludeTheBotDM_ThrowsInTheDM()
    {
        await using var f = Seed();
        var dm = f.Discord.Seed.DMChannel(f.Alice);
        var both = await f.Rest.CreateGlobalApplicationCommandAsync(
            f.Discord.ApplicationId,
            new SlashCommandProperties("both", "Both"),
            cancellationToken: Ct
        );
        await f.Rest.CreateGlobalApplicationCommandAsync(
            f.Discord.ApplicationId,
            new SlashCommandProperties("guildonly", "Guild only") { Contexts = [InteractionContextType.Guild] },
            cancellationToken: Ct
        );

        var exception = await RefusedAsync(f.Discord.Interactions.SlashCommand("guildonly", f.Alice, dm.Id));
        var received = (SlashCommandInteraction)await ReceiveAsync(f.Discord.Interactions.SlashCommand("both", f.Alice, dm.Id));

        Assert.Contains("BOT_DM (1)", exception.Message, StringComparison.Ordinal);
        Assert.Equal(both.Id, received.Data.Id);
    }

    // ----- installations (M2-13B, ADR 0007, amendment 07D) ---------------------------------------------------------------------

    private static async Task<ApplicationCommand> RegisterGlobalAsync(
        Fixture f,
        string name,
        ApplicationIntegrationType[]? types,
        InteractionContextType[]? contexts = null
    ) =>
        await f.Rest.CreateGlobalApplicationCommandAsync(
            f.Discord.ApplicationId,
            new SlashCommandProperties(name, "Global") { IntegrationTypes = types, Contexts = contexts },
            cancellationToken: Ct
        );

    private static string Owners(JsonElement payload) =>
        string.Join(' ', payload.GetProperty("authorizing_integration_owners").EnumerateObject().Select(p => p.Name));

    [Fact]
    [Parity("interaction:2/chat_input")]
    [Parity("field:authorizing_integration_owners")]
    public async Task ExecuteAsync_UserInstallOnlyCommandWithoutWithUserInstall_ThrowsNamingItsIntegrationTypes()
    {
        await using var f = Seed();
        var dm = f.Discord.Seed.DMChannel(f.Alice);
        await RegisterGlobalAsync(f, "mine", [ApplicationIntegrationType.UserInstall]);

        foreach (var channel in new[] { f.General, dm.Id })
        {
            Assert.Equal(
                "The global slash command '/mine' cannot be used without a user installation: its integration_types [1] do not include GUILD_INSTALL (0). "
                    + "Call WithUserInstall() on the request.",
                (await RefusedAsync(f.Discord.Interactions.SlashCommand("mine", f.Alice, channel))).Message
            );
        }
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    [Parity("field:authorizing_integration_owners")]
    [Parity("field:app_permissions")]
    public async Task Materialize_InAGuildOfTheBot_WritesTheInstallationsTheCommandAllows()
    {
        await using var f = Seed();
        // What a command needs of alice (M2-11C), and one bit a response uses.
        const Permissions everyone =
            Permissions.ViewChannel | Permissions.SendMessages | Permissions.UseApplicationCommands | Permissions.EmbedLinks;
        f.Guild.SetRolePermissions(f.Guild.Id, everyone);
        await RegisterGlobalAsync(f, "guild", [ApplicationIntegrationType.GuildInstall]);
        await RegisterGlobalAsync(f, "user", [ApplicationIntegrationType.UserInstall]);
        await RegisterGlobalAsync(f, "both", [ApplicationIntegrationType.GuildInstall, ApplicationIntegrationType.UserInstall]);
        await f.Rest.CreateGuildApplicationCommandAsync(
            f.Discord.ApplicationId,
            f.Guild.Id,
            new SlashCommandProperties("local", "Local"),
            cancellationToken: Ct
        );
        JsonElement Invoke(string name) =>
            Materialize(f.Discord, f.Discord.Interactions.SlashCommand(name, f.Alice, f.General).WithUserInstall());

        Assert.Equal("0", Owners(Invoke("guild")));
        Assert.Equal("1", Owners(Invoke("user")));
        Assert.Equal("0 1", Owners(Invoke("both")));

        // A guild command belongs to the guild installation, even for a user who installed the application (hypothesis, UR-125).
        Assert.Equal("0", Owners(Invoke("local")));

        // The key written decides whose permissions the application has: the bot's, or the invoking user's limited to a response's.
        Assert.Equal(Id((ulong)everyone), Invoke("both").GetProperty("app_permissions").GetString());
        Assert.Equal(Id((ulong)Permissions.EmbedLinks), Invoke("user").GetProperty("app_permissions").GetString());
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    [Parity("field:authorizing_integration_owners")]
    public async Task ExecuteAsync_GuildWithoutTheBot_OnlyUserInstallableGlobalCommandsAreUsable()
    {
        await using var f = Seed();
        var elsewhere = f.Discord.Seed.Guild("Elsewhere", withBot: false);
        var lobby = elsewhere.TextChannel("lobby");
        elsewhere.Member(f.Alice);
        await RegisterGlobalAsync(f, "unset", null);
        await RegisterGlobalAsync(f, "both", [ApplicationIntegrationType.GuildInstall, ApplicationIntegrationType.UserInstall]);

        // Without integration_types a command is only guild installable (the default [0] of the registry).
        Assert.Equal(
            $"The global slash command '/unset' cannot be used in the guild {elsewhere.Id}, where the application is not installed: its integration_types [0] do not include USER_INSTALL (1).",
            (await RefusedAsync(f.Discord.Interactions.SlashCommand("unset", f.Alice, lobby.Id).WithUserInstall())).Message
        );
        Assert.Equal("1", Owners(Materialize(f.Discord, f.Discord.Interactions.SlashCommand("both", f.Alice, lobby.Id).WithUserInstall())));

        // The unusable command is not one of the visible ones.
        var unknown = await RefusedAsync(f.Discord.Interactions.SlashCommand("nope", f.Alice, lobby.Id).WithUserInstall());
        Assert.Contains("'/both'", unknown.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("'/unset'", unknown.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    [Parity("field:dm-context")]
    public async Task ExecuteAsync_GroupDM_AppliesThePrivateChannelContextThenTheIntegrationTypes()
    {
        await using var f = Seed();
        var group = f.Discord.Seed.GroupDMChannel([f.Alice], "Raid");
        ApplicationIntegrationType[] both = [ApplicationIntegrationType.GuildInstall, ApplicationIntegrationType.UserInstall];
        await RegisterGlobalAsync(f, "nogroup", both, [InteractionContextType.Guild, InteractionContextType.BotDMChannel]);
        await RegisterGlobalAsync(f, "noinstall", [ApplicationIntegrationType.GuildInstall]);
        await RegisterGlobalAsync(f, "group", both, [InteractionContextType.DMChannel]);

        Assert.Equal(
            $"The global slash command '/nogroup' cannot be used in the group DM {group.Id}: its contexts [0, 1] do not include PRIVATE_CHANNEL (2).",
            (await RefusedAsync(f.Discord.Interactions.SlashCommand("nogroup", f.Alice, group.Id).WithUserInstall())).Message
        );
        Assert.Equal(
            $"The global slash command '/noinstall' cannot be used in the group DM {group.Id}: its integration_types [0] do not include USER_INSTALL (1).",
            (await RefusedAsync(f.Discord.Interactions.SlashCommand("noinstall", f.Alice, group.Id).WithUserInstall())).Message
        );
        Assert.Equal(
            "1",
            Owners(Materialize(f.Discord, f.Discord.Interactions.SlashCommand("group", f.Alice, group.Id).WithUserInstall()))
        );
    }

    [Theory]
    [Parity("interaction:2/chat_input")]
    [Parity("field:dm-context")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_PrivateChannelWithoutTheBot_AppliesThePrivateChannelContextThenTheIntegrationTypes(bool group)
    {
        // M2-13G (ADR 0014, amendment 14B): the DM between two users is not the DM with the bot.
        await using var f = Seed();
        var bob = f.Discord.Seed.User("bob");
        var channel = group
            ? f.Discord.Seed.GroupDMChannel([f.Alice, bob], withBot: false).Id
            : f.Discord.Seed.DMChannelBetween(f.Alice, bob).Id;
        var place = group ? $"the group DM {channel}" : $"the DM {channel} between two users";
        ApplicationIntegrationType[] both = [ApplicationIntegrationType.GuildInstall, ApplicationIntegrationType.UserInstall];
        await RegisterGlobalAsync(f, "botdm", both, [InteractionContextType.Guild, InteractionContextType.BotDMChannel]);
        await RegisterGlobalAsync(f, "noinstall", [ApplicationIntegrationType.GuildInstall]);
        await RegisterGlobalAsync(f, "private", both, [InteractionContextType.DMChannel]);

        Assert.Equal(
            $"The global slash command '/botdm' cannot be used in {place}: its contexts [0, 1] do not include PRIVATE_CHANNEL (2).",
            (await RefusedAsync(f.Discord.Interactions.SlashCommand("botdm", f.Alice, channel).WithUserInstall())).Message
        );
        Assert.Equal(
            $"The global slash command '/noinstall' cannot be used in {place}: its integration_types [0] do not include USER_INSTALL (1).",
            (await RefusedAsync(f.Discord.Interactions.SlashCommand("noinstall", f.Alice, channel).WithUserInstall())).Message
        );
        Assert.Equal(
            "1",
            Owners(Materialize(f.Discord, f.Discord.Interactions.SlashCommand("private", f.Alice, channel).WithUserInstall()))
        );
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_GuildCommandAfterTheBotLeft_IsNeitherResolvedNorVisible()
    {
        await using var f = Seed();
        var guild = f.Discord.Seed.Guild("Left");
        var lobby = guild.TextChannel("lobby");
        guild.Member(f.Alice);
        var local = await f.Rest.CreateGuildApplicationCommandAsync(
            f.Discord.ApplicationId,
            guild.Id,
            new SlashCommandProperties("local", "Local"),
            cancellationToken: Ct
        );
        guild.RemoveMember(f.Discord.ApplicationId);

        // Nothing is visible any more: the name is ad hoc, with an ID of its own.
        var received = (SlashCommandInteraction)
            await ReceiveAsync(f.Discord.Interactions.SlashCommand("local", f.Alice, lobby.Id).WithUserInstall());

        Assert.NotEqual(local.Id, received.Data.Id);
    }

    // ----- application installed without its bot user (M2-13F, ADR 0004, amendment 04L) ----------------------------------------

    private static SeededTextChannel SeedInstalledGuild(Fixture f, out SeededGuild guild)
    {
        guild = f.Discord.Seed.Guild("Installed", withBot: false);
        guild.InstallApplication();
        guild.Member(f.Alice);
        return guild.TextChannel("lobby");
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    [Parity("field:authorizing_integration_owners")]
    public async Task Materialize_GuildCommandWhereTheApplicationIsInstalledWithoutTheBot_HidesTheGlobalOneAndHasTheGuildKeyAlone()
    {
        await using var f = Seed();
        var lobby = SeedInstalledGuild(f, out var guild);
        await RegisterGlobalAsync(f, "ping", [ApplicationIntegrationType.GuildInstall, ApplicationIntegrationType.UserInstall]);
        var local = await f.Rest.CreateGuildApplicationCommandAsync(
            f.Discord.ApplicationId,
            guild.Id,
            new SlashCommandProperties("ping", "Local"),
            cancellationToken: Ct
        );

        foreach (
            var request in new[]
            {
                f.Discord.Interactions.SlashCommand("ping", f.Alice, lobby.Id),
                f.Discord.Interactions.SlashCommand("ping", f.Alice, lobby.Id).WithUserInstall(),
            }
        )
        {
            var payload = Materialize(f.Discord, request);
            Assert.Equal("0", Owners(payload));
            Assert.Equal(Id(local.Id), payload.GetProperty("data").GetProperty("id").GetString());
            Assert.Equal(Id(guild.Id), payload.GetProperty("data").GetProperty("guild_id").GetString());
        }

        Assert.Contains(
            "'/ping'",
            (await RefusedAsync(f.Discord.Interactions.SlashCommand("nope", f.Alice, lobby.Id))).Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    [Parity("field:authorizing_integration_owners")]
    public async Task Materialize_GlobalCommandsWhereTheApplicationIsInstalledWithoutTheBot_FollowTheirIntegrationTypes()
    {
        await using var f = Seed();
        var lobby = SeedInstalledGuild(f, out var guild);
        await RegisterGlobalAsync(f, "guild", [ApplicationIntegrationType.GuildInstall]);
        await RegisterGlobalAsync(f, "user", [ApplicationIntegrationType.UserInstall]);
        await RegisterGlobalAsync(f, "both", [ApplicationIntegrationType.GuildInstall, ApplicationIntegrationType.UserInstall]);
        SlashCommandRequest Request(string name) => f.Discord.Interactions.SlashCommand(name, f.Alice, lobby.Id);

        Assert.Equal("0", Owners(Materialize(f.Discord, Request("guild"))));
        Assert.Equal(
            "The global slash command '/user' cannot be used without a user installation: its integration_types [1] do not include GUILD_INSTALL (0). "
                + "Call WithUserInstall() on the request.",
            (await RefusedAsync(Request("user"))).Message
        );
        Assert.Equal("1", Owners(Materialize(f.Discord, Request("user").WithUserInstall())));

        var both = Materialize(f.Discord, Request("both").WithUserInstall()).GetProperty("authorizing_integration_owners");
        Assert.Equal((Id(guild.Id), Id(f.Alice)), (both.GetProperty("0").GetString(), both.GetProperty("1").GetString()));
    }

    // NetCord no longer sends the deprecated dm_permission: the command is created through a raw request, as an older client would. The
    // combination with contexts is a hypothesis (UR-102).
    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_GlobalCommandWithDmPermissionFalse_IsNotUsableInTheDM()
    {
        await using var f = Seed();
        var dm = f.Discord.Seed.DMChannel(f.Alice);
        using (
            var body = new StringContent(
                """{"name":"nodm","description":"No DM","dm_permission":false}""",
                Encoding.UTF8,
                "application/json"
            )
        )
        {
            await using var _ = await f.Rest.SendRequestAsync(
                HttpMethod.Post,
                body,
                $"/applications/{f.Discord.ApplicationId}/commands",
                cancellationToken: Ct
            );
        }

        var exception = await RefusedAsync(f.Discord.Interactions.SlashCommand("nodm", f.Alice, dm.Id));

        Assert.Contains("dm_permission", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_Refused_CommitsNoInteraction()
    {
        await using var f = Seed();
        await f.Rest.CreateGlobalApplicationCommandAsync(
            f.Discord.ApplicationId,
            new SlashCommandProperties("ping", "Ping"),
            cancellationToken: Ct
        );
        using var subscription = f.Discord.State.SubscribeGateway();
        var recorded = f.Discord.Recorded.Requests.Count;

        await RefusedAsync(f.Discord.Interactions.SlashCommand("ping", f.Alice, f.General).WithString("extra", "x"));

        Assert.Empty(Drain(subscription));
        Assert.Equal(recorded, f.Discord.Recorded.Requests.Count);
    }

    // ----- user and message commands ----------------------------------------------------------------------------------------

    [Fact]
    [Parity("interaction:2/user")]
    public async Task ExecuteAsync_RegisteredUserCommand_GivesItsIdAndGuild()
    {
        await using var f = Seed();
        var target = f.Discord.Seed.User("carol");
        var command = await f.Rest.CreateGuildApplicationCommandAsync(
            f.Discord.ApplicationId,
            f.Guild.Id,
            new UserCommandProperties("Inspect"),
            cancellationToken: Ct
        );

        var received = (UserCommandInteraction)
            await ReceiveAsync(f.Discord.Interactions.UserCommand("Inspect", f.Alice, f.General, target));
        var data = Materialize(f.Discord, f.Discord.Interactions.UserCommand("Inspect", f.Alice, f.General, target)).GetProperty("data");

        Assert.Equal(command.Id, received.Data.Id);
        Assert.Equal(Id(f.Guild.Id), data.GetProperty("guild_id").GetString());
        await RefusedAsync(f.Discord.Interactions.UserCommand("Inspekt", f.Alice, f.General, target));
    }

    [Fact]
    [Parity("interaction:2/message")]
    public async Task ExecuteAsync_RegisteredMessageCommand_GivesItsId_UnknownOneThrows()
    {
        await using var f = Seed();
        var command = await f.Rest.CreateGlobalApplicationCommandAsync(
            f.Discord.ApplicationId,
            new MessageCommandProperties("Quote"),
            cancellationToken: Ct
        );
        var posted = await f.Rest.SendMessageAsync(f.General, new MessageProperties { Content = "quote me" }, cancellationToken: Ct);

        var received = (MessageCommandInteraction)await ReceiveAsync(f.Discord.Interactions.MessageCommand("Quote", f.Alice, posted.Id));
        var exception = await RefusedAsync(f.Discord.Interactions.MessageCommand("Report", f.Alice, posted.Id));

        Assert.Equal(command.Id, received.Data.Id);
        Assert.Contains("message command 'Quote'", exception.Message, StringComparison.Ordinal);
    }

    // ----- subcommand path --------------------------------------------------------------------------------------------------

    [Fact]
    [Parity("option:1")]
    [Parity("option:2")]
    public async Task ExecuteAsync_ExistingSubcommandPaths_ReachTheHandler()
    {
        await using var f = Seed();
        var command = await RegisterTreeCommandAsync(f);

        var show = (SlashCommandInteraction)await ReceiveAsync(f.Discord.Interactions.SlashCommand("config show", f.Alice, f.General));
        var add = (SlashCommandInteraction)
            await ReceiveAsync(f.Discord.Interactions.SlashCommand("config roles add", f.Alice, f.General).WithRole("role", f.Role));

        Assert.Equal(command.Id, show.Data.Id);
        Assert.Equal("show", Assert.Single(show.Data.Options).Name);
        var group = Assert.Single(add.Data.Options);
        Assert.Equal("roles", group.Name);
        Assert.Equal("role", Assert.Single(Assert.Single(group.Options!).Options!).Name);
    }

    [Theory]
    [Parity("option:1")]
    [Parity("option:2")]
    [InlineData("config", "has subcommands")]
    [InlineData("config hide", "no subcommand 'hide'")]
    [InlineData("config roles", "is a subcommand group")]
    [InlineData("config show add", "no subcommand group 'show'")]
    [InlineData("config users add", "no subcommand group 'users'")]
    [InlineData("config roles remove", "no subcommand 'remove'")]
    public async Task ExecuteAsync_PathThatNamesNoLeaf_ThrowsListingThePaths(string path, string expected)
    {
        await using var f = Seed();
        await RegisterTreeCommandAsync(f);

        var exception = await RefusedAsync(f.Discord.Interactions.SlashCommand(path, f.Alice, f.General));

        Assert.Contains(expected, exception.Message, StringComparison.Ordinal);
        Assert.Contains("'config roles add'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity("option:1")]
    public async Task ExecuteAsync_SubcommandOfACommandWithoutSubcommands_Throws()
    {
        await using var f = Seed();
        await f.Rest.CreateGlobalApplicationCommandAsync(
            f.Discord.ApplicationId,
            new SlashCommandProperties("ping", "Ping"),
            cancellationToken: Ct
        );

        var exception = await RefusedAsync(f.Discord.Interactions.SlashCommand("ping now", f.Alice, f.General));

        Assert.Contains("has no subcommand", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity("option:8")]
    public async Task ExecuteAsync_LeafOfAGroupMissingItsRequiredOption_Throws()
    {
        await using var f = Seed();
        await RegisterTreeCommandAsync(f);

        var exception = await RefusedAsync(f.Discord.Interactions.SlashCommand("config roles add", f.Alice, f.General));

        Assert.Contains("(roles add) requires 'role' (a ROLE, required)", exception.Message, StringComparison.Ordinal);
    }

    // ----- options ----------------------------------------------------------------------------------------------------------

    [Fact]
    [Parity("option:3")]
    public async Task ExecuteAsync_UnknownOption_ThrowsListingTheOptions()
    {
        await using var f = Seed();
        await RegisterRichCommandAsync(f);

        var exception = await RefusedAsync(
            f.Discord.Interactions.SlashCommand("settings", f.Alice, f.General).WithString("mode", "fast").WithString("speed", "1")
        );

        Assert.Contains("no option 'speed'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("'mode' (a STRING, required)", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity("option:3")]
    public async Task ExecuteAsync_OptionOfACommandWithoutOptions_Throws()
    {
        await using var f = Seed();
        await f.Rest.CreateGlobalApplicationCommandAsync(
            f.Discord.ApplicationId,
            new SlashCommandProperties("ping", "Ping"),
            cancellationToken: Ct
        );

        var exception = await RefusedAsync(f.Discord.Interactions.SlashCommand("ping", f.Alice, f.General).WithBoolean("loud", true));

        Assert.Contains("has no option, but the request gives 'loud'", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [Parity("option:4")]
    [Parity("option:6")]
    [Parity("option:9")]
    [InlineData("count", "an INTEGER", "WithInteger")]
    [InlineData("ping", "a MENTIONABLE", "WithMentionable")]
    public async Task ExecuteAsync_OptionOfAnotherType_ThrowsNamingTheMethod(string option, string type, string method)
    {
        await using var f = Seed();
        await RegisterRichCommandAsync(f);

        var exception = await RefusedAsync(
            f.Discord.Interactions.SlashCommand("settings", f.Alice, f.General).WithString("mode", "fast").WithUser(option, f.Alice)
        );

        Assert.Contains($"is {type}, but the request gives a USER: fill it with {method}.", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity("option:3")]
    public async Task ExecuteAsync_RequiredOptionMissing_Throws()
    {
        await using var f = Seed();
        await RegisterRichCommandAsync(f);

        var exception = await RefusedAsync(f.Discord.Interactions.SlashCommand("settings", f.Alice, f.General).WithInteger("count", 3));

        Assert.Contains("requires 'mode' (a STRING, required)", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [Parity("option:3")]
    [Parity("option:4")]
    [Parity("option:10")]
    [InlineData("string", "\"medium\"", "\"fast\" (Fast), \"slow\" (Slow)")]
    [InlineData("integer", "3", "1 (One), 2 (Two)")]
    [InlineData("number", "1.5", "0.5 (Half), 2 (Double)")]
    public async Task ExecuteAsync_ValueThatIsNotAChoice_ThrowsListingTheChoices(string kind, string value, string choices)
    {
        await using var f = Seed();
        await RegisterRichCommandAsync(f);
        var request = f.Discord.Interactions.SlashCommand("settings", f.Alice, f.General);
        request = kind switch
        {
            "string" => request.WithString("mode", "medium"),
            "integer" => request.WithString("mode", "fast").WithInteger("level", 3),
            _ => request.WithString("mode", "fast").WithNumber("scale", 1.5),
        };

        var exception = await RefusedAsync(request);

        Assert.Contains($"The value {value} of the option", exception.Message, StringComparison.Ordinal);
        Assert.Contains($"is not one of its choices: {choices}.", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [Parity("option:4")]
    [Parity("option:10")]
    [InlineData("count", 0, "below its min_value 1")]
    [InlineData("count", 11, "above its max_value 10")]
    [InlineData("ratio", -0.5, "below its min_value 0")]
    [InlineData("ratio", 1.25, "above its max_value 1")]
    public async Task ExecuteAsync_ValueOutOfBounds_Throws(string option, double value, string expected)
    {
        await using var f = Seed();
        await RegisterRichCommandAsync(f);
        var request = f.Discord.Interactions.SlashCommand("settings", f.Alice, f.General).WithString("mode", "fast");
        request = option == "count" ? request.WithInteger(option, (long)value) : request.WithNumber(option, value);

        var exception = await RefusedAsync(request);

        Assert.Contains(expected, exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [Parity("option:3")]
    [InlineData("a", "1 characters, fewer than its min_length 2")]
    [InlineData("abcdef", "6 characters, more than its max_length 5")]
    public async Task ExecuteAsync_StringOutOfItsLengths_Throws(string note, string expected)
    {
        await using var f = Seed();
        await RegisterRichCommandAsync(f);

        var exception = await RefusedAsync(
            f.Discord.Interactions.SlashCommand("settings", f.Alice, f.General).WithString("mode", "fast").WithString("note", note)
        );

        Assert.Contains(expected, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Parity("option:7")]
    public async Task ExecuteAsync_ChannelOutsideItsChannelTypes_Throws()
    {
        await using var f = Seed();
        await RegisterRichCommandAsync(f);

        var exception = await RefusedAsync(
            f.Discord.Interactions.SlashCommand("settings", f.Alice, f.General).WithString("mode", "fast").WithChannel("where", f.Voice)
        );

        Assert.Contains($"The channel {f.Voice} of the option 'where'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("not one of its channel_types [0]", exception.Message, StringComparison.Ordinal);
    }

    // PAR-INT-11: the rule of a file upload in a modal (FileTypeFilter; ModalSubmitTests covers every group).
    [Theory]
    [Parity("option:11")]
    [InlineData("image .pdf", "REPORT.PDF")]
    [InlineData("image .pdf", "photo.png")]
    [InlineData("", "anything.exe")]
    [InlineData(null, "anything.exe")]
    public async Task ExecuteAsync_AttachmentOfAnAcceptedFileType_ReachesTheHandler(string? fileTypes, string fileName)
    {
        await using var f = Seed();
        await RegisterUploadCommandAsync(f, fileTypes);

        var received = (SlashCommandInteraction)
            await ReceiveAsync(
                f.Discord.Interactions.SlashCommand("upload", f.Alice, f.General).WithAttachment("file", fileName, new byte[] { 1 })
            );

        Assert.Equal(fileName, Assert.Single(received.Data.ResolvedData!.Attachments!).Value.FileName);
    }

    [Theory]
    [Parity("option:11")]
    [InlineData(
        ".pdf",
        "'.pdf'",
        ".pdf, whatever the case. Give WithAttachment such a file name, or add the extension to the file_types of the option."
    )]
    [InlineData(
        "video .pdf",
        "'video', '.pdf'",
        ".mp4, .mov, .qt, .webm, .pdf, whatever the case. Give WithAttachment such a file name, or add the extension to the file_types of the "
            + "option. The extensions of 'video' come from the Discord documentation the fake follows and may lag behind Discord."
    )]
    public async Task ExecuteAsync_AttachmentOfAnotherFileType_ThrowsNamingTheExtensions(string fileTypes, string declared, string end)
    {
        await using var f = Seed();
        await RegisterUploadCommandAsync(f, fileTypes);

        // The media type does not make up for the name.
        var exception = await RefusedAsync(
            f.Discord.Interactions.SlashCommand("upload", f.Alice, f.General)
                .WithAttachment("file", "notes.txt", new byte[] { 1 }, "application/pdf")
        );

        Assert.Equal(
            $"The option 'file' of the slash command '/upload' does not take the file 'notes.txt': its file_types ({declared}) accept only "
                + $"names ending with {end}",
            exception.Message
        );
    }

    [Fact]
    [Parity("option:1")]
    [Parity("option:11")]
    public async Task ExecuteAsync_SubcommandAttachments_AreCheckedAgainstTheirOwnFileTypes()
    {
        await using var f = Seed();
        await f.Rest.CreateGuildApplicationCommandAsync(
            f.Discord.ApplicationId,
            f.Guild.Id,
            new SlashCommandProperties("files", "Files")
            {
                Options =
                [
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.SubCommand, "send", "Send")
                    {
                        Options =
                        [
                            new ApplicationCommandOptionProperties(ApplicationCommandOptionType.Attachment, "report", "Report")
                            {
                                Required = true,
                                FileTypes = [".pdf"],
                            },
                            new ApplicationCommandOptionProperties(ApplicationCommandOptionType.Attachment, "cover", "Cover")
                            {
                                FileTypes = [".png"],
                            },
                        ],
                    },
                ],
            },
            cancellationToken: Ct
        );
        SlashCommandRequest Send(string report) =>
            f.Discord.Interactions.SlashCommand("files send", f.Alice, f.General).WithAttachment("report", report, new byte[] { 1 });

        var withoutCover = (SlashCommandInteraction)await ReceiveAsync(Send("a.pdf"));
        var withCover = (SlashCommandInteraction)await ReceiveAsync(Send("a.pdf").WithAttachment("cover", "b.png", new byte[] { 1 }));
        var wrongReport = await RefusedAsync(Send("a.png"));
        var wrongCover = await RefusedAsync(Send("a.pdf").WithAttachment("cover", "b.pdf", new byte[] { 1 }));

        Assert.Equal("a.pdf", Assert.Single(withoutCover.Data.ResolvedData!.Attachments!).Value.FileName);
        Assert.Equal(["a.pdf", "b.png"], withCover.Data.ResolvedData!.Attachments!.Values.Select(a => a.FileName).Order());
        Assert.StartsWith("The option 'report' of the ", wrongReport.Message, StringComparison.Ordinal);
        Assert.Contains("does not take the file 'a.png': its file_types ('.pdf') accept", wrongReport.Message, StringComparison.Ordinal);
        Assert.StartsWith("The option 'cover' of the ", wrongCover.Message, StringComparison.Ordinal);
        Assert.Contains("does not take the file 'b.pdf': its file_types ('.png') accept", wrongCover.Message, StringComparison.Ordinal);
    }

    // The file types are separated by spaces; null leaves them out.
    private static async Task RegisterUploadCommandAsync(Fixture f, string? fileTypes) =>
        await f.Rest.CreateGuildApplicationCommandAsync(
            f.Discord.ApplicationId,
            f.Guild.Id,
            new SlashCommandProperties("upload", "Upload")
            {
                Options =
                [
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.Attachment, "file", "File")
                    {
                        FileTypes = fileTypes?.Split(' ', StringSplitOptions.RemoveEmptyEntries),
                    },
                ],
            },
            cancellationToken: Ct
        );

    // ----- autocompletion ---------------------------------------------------------------------------------------------------

    [Fact]
    [Parity("interaction:4")]
    [Parity("option:focused")]
    public async Task ExecuteAsync_AutocompleteWithoutTheRequiredOptions_ReachesTheHandler()
    {
        await using var f = Seed();
        var command = await RegisterRichCommandAsync(f);

        var received = (AutocompleteInteraction)
            await ReceiveAsync(f.Discord.Interactions.SlashCommand("settings", f.Alice, f.General).Autocomplete("query", "ab"));

        Assert.Equal(command.Id, received.Data.Id);
        Assert.Equal("ab", Assert.Single(received.Data.Options).Value);
    }

    [Fact]
    [Parity("interaction:4")]
    public async Task ExecuteAsync_AutocompleteOfAnOptionWithoutAutocomplete_Throws()
    {
        await using var f = Seed();
        await RegisterRichCommandAsync(f);

        var exception = await RefusedAsync(f.Discord.Interactions.SlashCommand("settings", f.Alice, f.General).Autocomplete("note", "ab"));

        Assert.Contains(
            "The option 'note' of the slash command '/settings' does not enable autocomplete",
            exception.Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    [Parity("interaction:4")]
    public async Task ExecuteAsync_AutocompleteFocusedTypeDiffersFromTheDefinition_Throws()
    {
        await using var f = Seed();
        await RegisterRichCommandAsync(f);

        var exception = await RefusedAsync(
            f.Discord.Interactions.SlashCommand("settings", f.Alice, f.General)
                .Autocomplete("query", "1", ApplicationCommandOptionType.Integer)
        );

        Assert.Contains("is a STRING, but the request gives an INTEGER", exception.Message, StringComparison.Ordinal);
    }

    // The filled options of an autocompletion are judged as when sent: the client only sends input that passes its validation (hypothesis,
    // to confirm, UR-103).
    [Fact]
    [Parity("interaction:4")]
    public async Task ExecuteAsync_AutocompleteFilledOptionOutsideItsChoices_Throws()
    {
        await using var f = Seed();
        await RegisterRichCommandAsync(f);

        var exception = await RefusedAsync(
            f.Discord.Interactions.SlashCommand("settings", f.Alice, f.General).WithString("mode", "medium").Autocomplete("query", "a")
        );

        Assert.Contains("is not one of its choices", exception.Message, StringComparison.Ordinal);
    }
}
