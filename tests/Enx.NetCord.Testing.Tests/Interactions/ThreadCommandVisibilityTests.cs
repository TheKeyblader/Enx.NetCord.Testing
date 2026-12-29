using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// Which commands the invoking user can use in a thread (ADR 0020, § 4): the overwrites, the age restriction and the command permissions of
/// the parent channel apply to it (<c>threads.mdx</c>; <c>application-commands.mdx</c>, « Permissions »), and <c>SEND_MESSAGES_IN_THREADS</c>
/// stands for <c>SEND_MESSAGES</c>.
/// </summary>
public sealed class ThreadCommandVisibilityTests
{
    private const Permissions Default = (Permissions)FakeDiscordState.DefaultEveryonePermissions;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Fixture(FakeDiscord Discord, SeededGuild Guild, SeededTextChannel Parent, ulong Thread, ulong Alice)
        : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Discord.DisposeAsync();

        public InteractionRequest Ping => Discord.Interactions.SlashCommand("ping", Alice, Thread);
    }

    private static Fixture Seed(bool nsfw = false)
    {
        var discord = FakeDiscord.Create();
        var bob = discord.Seed.User("bob");
        var guild = discord.Seed.Guild("Test", ownerId: bob);
        var parent = guild.TextChannel("general", options: new() { Nsfw = nsfw });
        return new Fixture(discord, guild, parent, parent.Thread("topic", bob).Id, guild.Member("alice"));
    }

    private static async Task<ulong> RegisterAsync(Fixture f, bool nsfw = false, Permissions? defaultMemberPermissions = null)
    {
        using var rest = f.Discord.CreateRestClient();
        var command = await rest.CreateGuildApplicationCommandAsync(
            f.Discord.ApplicationId,
            f.Guild.Id,
            new SlashCommandProperties("ping", "Ping") { Nsfw = nsfw, DefaultGuildPermissions = defaultMemberPermissions },
            cancellationToken: Ct
        );
        return command.Id;
    }

    // The message of the refusal, or null when the handler received the interaction.
    private static async Task<string?> InvokeAsync(InteractionRequest request)
    {
        var called = false;
        Func<Interaction, Task> handler = _ =>
        {
            called = true;
            return Task.CompletedTask;
        };
        try
        {
            await request.ExecuteAsync(handler, cancellationToken: Ct);
        }
        catch (InvalidOperationException refused)
        {
            Assert.False(called);
            return refused.Message;
        }

        Assert.True(called);
        return null;
    }

    [Theory]
    [Parity("interaction:2/chat_input")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_ParentOverwriteDeniesApplicationCommands_NamesTheParentAndTheRemedyWorks(bool registered)
    {
        await using var f = Seed();
        if (registered)
        {
            await RegisterAsync(f);
        }

        f.Parent.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.UseApplicationCommands);

        var message = await InvokeAsync(f.Ping);

        Assert.Contains(
            $"because the overwrite of @everyone in the parent channel {f.Parent.Id} denies UseApplicationCommands. "
                + $"Call RemovePermissionOverwrite({f.Guild.Id}) on the parent channel {f.Parent.Id}, or",
            message,
            StringComparison.Ordinal
        );
        f.Parent.RemovePermissionOverwrite(f.Guild.Id);
        Assert.Null(await InvokeAsync(f.Ping));
    }

    [Theory]
    [Parity("interaction:2/chat_input")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_SendMessagesWithoutSendMessagesInThreads_AsksForTheThreadPermission(bool registered)
    {
        await using var f = Seed();
        if (registered)
        {
            await RegisterAsync(f);
        }

        f.Guild.SetRolePermissions(f.Guild.Id, Default & ~Permissions.SendMessagesInThreads);

        var message = await InvokeAsync(f.Ping);

        Assert.Contains(
            "needs UseApplicationCommands and SendMessages (in a thread, SendMessagesInThreads stands for SendMessages), and the user "
                + "lacks SendMessagesInThreads there. Give them a role with SendMessagesInThreads, or",
            message,
            StringComparison.Ordinal
        );
        f.Guild.SetMemberRoles(f.Alice, [f.Guild.Role("talkers", options: new() { Permissions = Permissions.SendMessagesInThreads })]);
        Assert.Null(await InvokeAsync(f.Ping));
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_ParentOverwriteDeniesSendMessagesInThreads_TheRemedyWorks()
    {
        await using var f = Seed();
        f.Parent.SetPermissionOverwrite(f.Alice, deny: Permissions.SendMessagesInThreads);

        var message = await InvokeAsync(f.Ping);

        Assert.Contains(
            $"their own overwrite in the parent channel {f.Parent.Id} denies SendMessagesInThreads. "
                + $"Call RemovePermissionOverwrite({f.Alice}) on the parent channel {f.Parent.Id}",
            message,
            StringComparison.Ordinal
        );
        f.Parent.RemovePermissionOverwrite(f.Alice);
        Assert.Null(await InvokeAsync(f.Ping));
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_DefaultMemberPermissionImpliedBySending_NamesSendMessagesInThreads()
    {
        await using var f = Seed();
        await RegisterAsync(f, defaultMemberPermissions: Permissions.EmbedLinks);
        f.Guild.SetRolePermissions(f.Guild.Id, (Default | Permissions.EmbedLinks) & ~Permissions.SendMessagesInThreads);
        var talkers = f.Guild.Role("talkers", options: new() { Permissions = Permissions.SendMessagesInThreads });

        // What any command needs comes first.
        Assert.Contains("the user lacks SendMessagesInThreads there", await InvokeAsync(f.Ping), StringComparison.Ordinal);

        f.Guild.SetMemberRoles(f.Alice, [talkers]);
        Assert.Null(await InvokeAsync(f.Ping));
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_AgeRestrictedCommand_FollowsTheParentChannel()
    {
        await using var restricted = Seed(nsfw: true);
        await using var open = Seed();
        await RegisterAsync(restricted, nsfw: true);
        await RegisterAsync(open, nsfw: true);

        Assert.Null(await InvokeAsync(restricted.Ping));
        Assert.Contains(
            $"is age-restricted (nsfw) and the parent channel {open.Parent.Id} of the thread {open.Thread} is not",
            await InvokeAsync(open.Ping),
            StringComparison.Ordinal
        );
    }

    [Theory]
    [Parity("interaction:2/chat_input")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_CommandPermissionOfTheParentChannel_AppliesToItsThreads(bool wholeApplication)
    {
        await using var f = Seed();
        var command = await RegisterAsync(f);
        var target = wholeApplication ? f.Discord.ApplicationId : command;
        f.Guild.SetCommandPermissions(target, [new(f.Parent.Id, ApplicationCommandGuildPermissionType.Channel, false)]);

        var message = await InvokeAsync(f.Ping);

        Assert.Contains(
            $"deny the parent channel of the thread. Change them with guild.SetCommandPermissions({target}, …), or invoke it elsewhere.",
            message,
            StringComparison.Ordinal
        );
        f.Guild.SetCommandPermissions(target, []);
        Assert.Null(await InvokeAsync(f.Ping));
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_CommandPermissionDenyingAllChannels_AsksForTheParentAndTheRemedyWorks()
    {
        await using var f = Seed();
        var command = await RegisterAsync(f);
        ApplicationCommandGuildPermissionProperties all = new(f.Guild.Id - 1, ApplicationCommandGuildPermissionType.Channel, false);
        f.Guild.SetCommandPermissions(command, [all]);

        Assert.Contains(
            $"deny all channels. Change them with guild.SetCommandPermissions({command}, …), or allow its parent channel there.",
            await InvokeAsync(f.Ping),
            StringComparison.Ordinal
        );
        f.Guild.SetCommandPermissions(command, [all, new(f.Parent.Id, ApplicationCommandGuildPermissionType.Channel, true)]);
        Assert.Null(await InvokeAsync(f.Ping));
    }

    // threads.mdx, « Private Threads »: only its members and those who have MANAGE_THREADS view it (M4-REST-01H).
    [Theory]
    [Parity("interaction:2/chat_input")]
    [Parity("interaction:2/user")]
    [InlineData("ad hoc", false)]
    [InlineData("registered", false)]
    [InlineData("user", false)]
    [InlineData("user install", false)]
    [InlineData("ad hoc", true)]
    [InlineData("registered", true)]
    public async Task ExecuteAsync_PrivateThreadTheUserDoesNotSee_IsRefusedAndBothRemediesWork(string kind, bool moderator)
    {
        await using var discord = FakeDiscord.Create();
        var bob = discord.Seed.User("bob");
        var external = kind == "user install";
        var guild = discord.Seed.Guild("Test", ownerId: bob, withBot: !external);
        var alice = guild.Member("alice");
        var parent = guild.TextChannel("general");
        var thread = parent.PrivateThread("secret", bob);
        if (kind == "registered")
        {
            using var rest = discord.CreateRestClient();
            await rest.CreateGuildApplicationCommandAsync(
                discord.ApplicationId,
                guild.Id,
                new SlashCommandProperties("ping", "Ping"),
                cancellationToken: Ct
            );
        }

        InteractionRequest Request(ulong user) =>
            kind == "user" ? discord.Interactions.UserCommand("ping", user, thread.Id, bob)
            : external ? discord.Interactions.SlashCommand("ping", user, thread.Id).WithUserInstall()
            : discord.Interactions.SlashCommand("ping", user, thread.Id);

        var message = await InvokeAsync(Request(alice));

        Assert.Equal(
            $"The {(kind == "user" ? "user command 'ping'" : "slash command '/ping'")} cannot be invoked by the user {alice} in the private thread "
                + $"{thread.Id} of the guild {guild.Id}: they are not in it and lack ManageThreads in its parent channel {parent.Id}, so Discord does "
                + $"not show it to them. Add them with thread.AddMember({alice}), or give them a role with ManageThreads.",
            message
        );
        if (moderator)
        {
            guild.SetMemberRoles(alice, [guild.Role("moderators", options: new() { Permissions = Permissions.ManageThreads })]);
        }
        else
        {
            thread.AddMember(alice);
        }

        Assert.Null(await InvokeAsync(Request(alice)));

        // The owner sees every thread.
        Assert.Null(await InvokeAsync(Request(bob)));
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_PrivateThreadOfAParentTheUserDoesNotSee_ExplainsTheParentFirst()
    {
        await using var discord = FakeDiscord.Create();
        var bob = discord.Seed.User("bob");
        var guild = discord.Seed.Guild("Test", ownerId: bob);
        var alice = guild.Member("alice");
        var parent = guild.TextChannel("general");
        var thread = parent.PrivateThread("secret", bob);
        parent.SetPermissionOverwrite(alice, deny: Permissions.ViewChannel);
        var ping = () => InvokeAsync(discord.Interactions.SlashCommand("ping", alice, thread.Id));

        Assert.Contains($"denies ViewChannel. Call RemovePermissionOverwrite({alice})", await ping(), StringComparison.Ordinal);

        parent.RemovePermissionOverwrite(alice);
        Assert.Contains($"Add them with thread.AddMember({alice})", await ping(), StringComparison.Ordinal);
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task SetCommandPermissions_Thread_IsRefusedAndNamesTheParent()
    {
        // Hypothesis: command permissions name channels, whose threads follow them; the docs say nothing of an entry naming a thread.
        await using var f = Seed();
        var command = await RegisterAsync(f);

        var refused = Assert.Throws<InvalidOperationException>(() =>
            f.Guild.SetCommandPermissions(command, [new(f.Thread, ApplicationCommandGuildPermissionType.Channel, false)])
        );

        Assert.Equal(
            $"Channel {f.Thread} is a thread: a channel overwrite of command permissions names a channel, and applies to its threads. "
                + $"Name its parent channel {f.Parent.Id}.",
            refused.Message
        );
        Assert.Null(await InvokeAsync(f.Ping));
    }
}
