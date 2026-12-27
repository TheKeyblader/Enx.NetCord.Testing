using System.Globalization;
using Enx.NetCord.Testing.State;
using NetCord;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>Options, subcommands and <c>data.resolved</c> of slash commands, read by NetCord (ADR 0007, § 1 and 2).</summary>
public sealed class SlashCommandOptionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<SlashCommandInteraction> RunAsync(SlashCommandRequest request)
    {
        SlashCommandInteraction? received = null;
        await request.ExecuteAsync(
            i =>
            {
                received = (SlashCommandInteraction)i;
                return Task.CompletedTask;
            },
            cancellationToken: Ct
        );
        return received!;
    }

    private static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);

    [Fact]
    [Parity("option:3")]
    [Parity("option:4")]
    [Parity("option:5")]
    [Parity("option:10")]
    public async Task ExecuteAsync_ValueOptions_ArriveInOrderWithTheirTypesAndValues()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");

        var slash = await RunAsync(
            discord
                .Interactions.SlashCommand("roll", alice, general.Id)
                .WithString("label", "d20 ✨")
                .WithInteger("count", -9007199254740991)
                .WithNumber("bonus", 2.5)
                .WithBoolean("secret", true)
        );

        Assert.Collection(
            slash.Data.Options,
            o => Assert.Equal(("label", ApplicationCommandOptionType.String, "d20 ✨"), (o.Name, o.Type, o.Value)),
            o => Assert.Equal(("count", ApplicationCommandOptionType.Integer, "-9007199254740991"), (o.Name, o.Type, o.Value)),
            o => Assert.Equal(("bonus", ApplicationCommandOptionType.Double, "2.5"), (o.Name, o.Type, o.Value)),
            o => Assert.Equal(("secret", ApplicationCommandOptionType.Boolean, "true"), (o.Name, o.Type, o.Value))
        );
        Assert.Null(slash.Data.ResolvedData);
    }

    [Fact]
    [Parity("option:6")]
    [Parity("field:resolved")]
    public async Task ExecuteAsync_UserOptions_ResolveUsersAndTheMembersOfTheGuildOnly()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var carol = discord.Seed.User("carol"); // not a member of the guild

        var slash = await RunAsync(
            discord.Interactions.SlashCommand("greet", alice, general.Id).WithUser("member", bob).WithUser("stranger", carol)
        );

        Assert.Equal(Id(bob), slash.Data.Options[0].Value);
        Assert.Equal(ApplicationCommandOptionType.User, slash.Data.Options[0].Type);
        var users = slash.Data.ResolvedData!.Users!;
        Assert.Equal(2, users.Count);
        var member = Assert.IsType<GuildInteractionUser>(users[bob]);
        Assert.Equal("bob", member.Username);
        Assert.Equal(guild.Id, member.GuildId);
        Assert.Equal((Permissions)FakeDiscordState.DefaultEveryonePermissions, member.Permissions);
        Assert.IsNotType<GuildInteractionUser>(users[carol]);
        Assert.Equal("carol", users[carol].Username);
        Assert.Null(slash.Data.ResolvedData.Roles);
        Assert.Null(slash.Data.ResolvedData.Channels);
    }

    [Fact]
    [Parity("option:7")]
    [Parity("option:8")]
    [Parity("field:resolved")]
    public async Task ExecuteAsync_ChannelAndRoleOptions_ResolveThePartialChannelAndTheRole()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var lobby = guild.Category("Lobby");
        var voice = lobby.VoiceChannel("talk");
        var mods = guild.Role("mods");
        var alice = guild.Member("alice");

        var slash = await RunAsync(
            discord
                .Interactions.SlashCommand("move", alice, general.Id)
                .WithChannel("to", voice.Id)
                .WithChannel("category", lobby.Id)
                .WithRole("role", mods)
        );

        var resolved = slash.Data.ResolvedData!;
        Assert.Equal(Id(voice.Id), slash.Data.Options[0].Value);
        var talk = Assert.IsType<VoiceGuildChannel>(resolved.Channels![voice.Id]);
        Assert.Equal("talk", talk.Name);
        Assert.Equal(lobby.Id, talk.ParentId);
        Assert.IsType<CategoryGuildChannel>(resolved.Channels[lobby.Id]);
        Assert.Equal(ApplicationCommandOptionType.Role, slash.Data.Options[2].Type);
        Assert.Equal("mods", resolved.Roles![mods].Name);
        Assert.Null(resolved.Users);
    }

    [Fact]
    [Parity("option:9")]
    [Parity("field:resolved")]
    public async Task ExecuteAsync_MentionableOptions_ResolveAsAUserOrARole()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var mods = guild.Role("mods");

        var slash = await RunAsync(
            discord
                .Interactions.SlashCommand("ping-someone", alice, general.Id)
                .WithMentionable("who", bob)
                .WithMentionable("group", mods)
                .WithUser("again", bob)
        );

        Assert.All(slash.Data.Options.Take(2), o => Assert.Equal(ApplicationCommandOptionType.Mentionable, o.Type));
        var resolved = slash.Data.ResolvedData!;
        Assert.Equal(bob, Assert.Single(resolved.Users!).Key); // listed once, whatever the number of options naming it
        Assert.Equal(mods, Assert.Single(resolved.Roles!).Key);
    }

    [Fact]
    [Parity("option:11")]
    [Parity("field:resolved")]
    public async Task ExecuteAsync_AttachmentOption_ResolvesANewAttachmentPerExecution()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var request = discord
            .Interactions.SlashCommand("upload", alice, general.Id)
            .WithAttachment("file", "report v1.txt", "hello"u8.ToArray(), "text/plain");

        var first = await RunAsync(request);
        var second = await RunAsync(request);

        var attachment = Assert.Single(first.Data.ResolvedData!.Attachments!).Value;
        Assert.Equal(Id(attachment.Id), first.Data.Options[0].Value);
        Assert.Equal(ApplicationCommandOptionType.Attachment, first.Data.Options[0].Type);
        Assert.Equal("report v1.txt", attachment.FileName);
        Assert.Equal(5, attachment.Size);
        Assert.Equal("text/plain", attachment.ContentType);
        Assert.StartsWith("https://cdn.discordapp.com/ephemeral-attachments/", attachment.Url, StringComparison.Ordinal);
        Assert.EndsWith("/report%20v1.txt", attachment.Url, StringComparison.Ordinal);
        Assert.NotEqual(attachment.Id, Assert.Single(second.Data.ResolvedData!.Attachments!).Key);
    }

    [Fact]
    [Parity("option:1")]
    public async Task ExecuteAsync_Subcommand_NestsTheOptionsUnderIt()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");

        var slash = await RunAsync(discord.Interactions.SlashCommand("tag create", alice, general.Id).WithString("text", "hi"));

        Assert.Equal("tag", slash.Data.Name);
        var sub = Assert.Single(slash.Data.Options);
        Assert.Equal(("create", ApplicationCommandOptionType.SubCommand, (string?)null), (sub.Name, sub.Type, sub.Value));
        Assert.Equal(("text", "hi"), (Assert.Single(sub.Options!).Name, sub.Options![0].Value));
    }

    [Fact]
    [Parity("option:1")]
    [Parity("option:2")]
    [Parity("field:resolved")]
    public async Task ExecuteAsync_GroupAndSubcommand_NestTwoLevelsAndResolveTheLeafOptions()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var mods = guild.Role("mods");

        var slash = await RunAsync(discord.Interactions.SlashCommand("config roles add", alice, general.Id).WithRole("role", mods));

        Assert.Equal("config", slash.Data.Name);
        var group = Assert.Single(slash.Data.Options);
        Assert.Equal(("roles", ApplicationCommandOptionType.SubCommandGroup), (group.Name, group.Type));
        var sub = Assert.Single(group.Options!);
        Assert.Equal(("add", ApplicationCommandOptionType.SubCommand), (sub.Name, sub.Type));
        Assert.Equal(Id(mods), Assert.Single(sub.Options!).Value);
        Assert.Equal("mods", slash.Data.ResolvedData!.Roles![mods].Name);
    }

    [Fact]
    [Parity("option:1")]
    public async Task ExecuteAsync_SubcommandWithoutOptions_SendsAnEmptyList()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");

        var slash = await RunAsync(discord.Interactions.SlashCommand("tag list", alice, general.Id));

        Assert.Empty(Assert.Single(slash.Data.Options).Options!);
    }

    [Fact]
    [Parity("option:7")]
    public async Task ExecuteAsync_ChannelOptionInADM_ResolvesTheDMItself()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);

        var slash = await RunAsync(
            discord.Interactions.SlashCommand("here", alice, dm.Id).WithChannel("where", dm.Id).WithUser("me", alice)
        );

        Assert.IsType<DMChannel>(slash.Data.ResolvedData!.Channels![dm.Id]);
        Assert.IsNotType<GuildInteractionUser>(slash.Data.ResolvedData.Users![alice]);
    }
}
