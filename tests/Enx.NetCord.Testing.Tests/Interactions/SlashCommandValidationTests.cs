using NetCord;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// Faults of the test, never Discord errors (ADR 0007, § 1, "Validation"): arguments are checked by the fluent call, the state at
/// execution, before anything is allocated or committed (ADR 0004, amendment 04B, § 4).
/// </summary>
public sealed class SlashCommandValidationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Fixture(FakeDiscord Discord, SeededGuild Guild, ulong General, ulong Alice);

    private static Fixture Seed()
    {
        var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        return new Fixture(discord, guild, guild.TextChannel("general").Id, guild.Member("alice"));
    }

    /// <summary>Runs a request that must be refused, and checks that nothing reached the handler, the state's flow or the journal.</summary>
    private static async Task<InvalidOperationException> RefusedAsync(
        FakeDiscord discord,
        Func<FakeDiscordInteractions, InteractionRequest> request
    )
    {
        var built = request(discord.Interactions);
        using var subscription = discord.State.SubscribeGateway();
        var calls = 0;

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            built.ExecuteAsync(
                _ =>
                {
                    calls++;
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            )
        );

        Assert.Equal(0, calls);
        Assert.Empty(Drain(subscription));
        Assert.Empty(discord.Recorded.Requests);
        return refused;
    }

    [Fact]
    [Parity("interaction:2/chat_input")]
    public async Task ExecuteAsync_ChannelOfAGuildWithoutTheBot_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        var channel = elsewhere.TextChannel("general");
        var carol = elsewhere.Member("carol");

        var refused = await RefusedAsync(discord, i => i.SlashCommand("ping", carol, channel.Id));

        Assert.Contains("where the application is not installed", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_BotJoinsTheGuildLater_IsAccepted()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        var channel = elsewhere.TextChannel("general");
        var carol = elsewhere.Member("carol");
        elsewhere.Member(discord.ApplicationId);

        var result = await discord
            .Interactions.SlashCommand("ping", carol, channel.Id)
            .ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct);

        Assert.NotEqual(0UL, result.InteractionId);
    }

    [Fact]
    public async Task ExecuteAsync_UnknownChannel_ThrowsInvalidOperationException()
    {
        var (discord, _, _, alice) = Seed();
        await using var lifetime = discord;

        await RefusedAsync(discord, i => i.SlashCommand("ping", alice, 123456789));
    }

    [Fact]
    public async Task ExecuteAsync_UnknownUser_ThrowsInvalidOperationException()
    {
        var (discord, _, general, _) = Seed();
        await using var lifetime = discord;

        await RefusedAsync(discord, i => i.SlashCommand("ping", 123456789, general));
    }

    [Fact]
    public async Task ExecuteAsync_UserNotMemberOfTheGuild_ThrowsInvalidOperationException()
    {
        var (discord, _, general, _) = Seed();
        await using var lifetime = discord;
        var carol = discord.Seed.User("carol");

        await RefusedAsync(discord, i => i.SlashCommand("ping", carol, general));
    }

    [Fact]
    public async Task ExecuteAsync_TheBotAsTheUser_ThrowsInvalidOperationException()
    {
        var (discord, _, general, _) = Seed();
        await using var lifetime = discord;

        await RefusedAsync(discord, i => i.SlashCommand("ping", discord.ApplicationId, general));
    }

    [Fact]
    public async Task ExecuteAsync_CategoryOrForumChannel_ThrowsInvalidOperationException()
    {
        var (discord, guild, _, alice) = Seed();
        await using var lifetime = discord;
        var lobby = guild.Category("Lobby");
        var forum = guild.ForumChannel("ideas");

        var refusals = new[]
        {
            await RefusedAsync(discord, i => i.SlashCommand("ping", alice, lobby.Id)),
            await RefusedAsync(discord, i => i.SlashCommand("ping", alice, forum.Id)),
            await RefusedAsync(discord, i => i.ModalSubmit("form", alice, lobby.Id)),
        };

        Assert.All(refusals, refusal =>
            Assert.Contains("an interaction can only happen where messages can be sent", refusal.Message, StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task ExecuteAsync_GroupDMOrDMOfAnotherUser_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");
        var group = discord.Seed.GroupDMChannel([alice, bob], "friends");
        var bobs = discord.Seed.DMChannel(bob);

        var groupRefusal = await RefusedAsync(discord, i => i.SlashCommand("ping", alice, group.Id));
        await RefusedAsync(discord, i => i.SlashCommand("ping", alice, bobs.Id));

        Assert.Contains("group DM", groupRefusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_OptionNamingUnknownEntities_ThrowsInvalidOperationException()
    {
        var (discord, _, general, alice) = Seed();
        await using var lifetime = discord;
        var other = discord.Seed.Guild("Other");
        var otherChannel = other.TextChannel("general");
        var otherRole = other.Role("mods");

        await RefusedAsync(discord, i => i.SlashCommand("x", alice, general).WithUser("user", 123456789));
        await RefusedAsync(discord, i => i.SlashCommand("x", alice, general).WithRole("role", otherRole));
        await RefusedAsync(discord, i => i.SlashCommand("x", alice, general).WithChannel("channel", otherChannel.Id));
        await RefusedAsync(discord, i => i.SlashCommand("x", alice, general).WithMentionable("who", otherRole));
    }

    [Fact]
    public async Task ExecuteAsync_RoleOptionInADM_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);
        var mods = discord.Seed.Guild("Test").Role("mods");

        await RefusedAsync(discord, i => i.SlashCommand("x", alice, dm.Id).WithRole("role", mods));
    }

    [Fact]
    public async Task ExecuteAsync_DuplicateOrTooManyOptions_ThrowsInvalidOperationException()
    {
        var (discord, _, general, alice) = Seed();
        await using var lifetime = discord;

        var duplicate = await RefusedAsync(discord, i => i.SlashCommand("x", alice, general).WithString("a", "1").WithInteger("a", 2));
        await RefusedAsync(discord, i =>
        {
            var request = i.SlashCommand("x", alice, general);
            for (var n = 0; n < 26; n++)
            {
                request.WithBoolean($"o{n}", true);
            }

            return request;
        });

        Assert.Contains("'a'", duplicate.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Ping")]
    [InlineData("ping!")]
    [InlineData("it's")]
    [InlineData("a b c d")]
    [InlineData("config  add")]
    [InlineData("abcdefghijklmnopqrstuvwxyzabcdefg")]
    public async Task SlashCommand_InvalidName_ThrowsArgumentException(string name)
    {
        var (discord, _, general, alice) = Seed();
        await using var lifetime = discord;

        Assert.ThrowsAny<ArgumentException>(() => discord.Interactions.SlashCommand(name, alice, general));
    }

    [Theory]
    [InlineData("ping")]
    [InlineData("config roles add")]
    [InlineData("ajouter-rôle_2")]
    [InlineData("नमस्ते")]
    [InlineData("สวัสดี")]
    [InlineData("日本語")]
    public async Task SlashCommand_ValidName_IsAccepted(string name)
    {
        var (discord, _, general, alice) = Seed();
        await using var lifetime = discord;

        await discord.Interactions.SlashCommand(name, alice, general).ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct);
    }

    [Fact]
    public async Task SlashCommand_ZeroIds_ThrowArgumentOutOfRangeException()
    {
        var (discord, _, general, alice) = Seed();
        await using var lifetime = discord;

        Assert.Throws<ArgumentOutOfRangeException>(() => discord.Interactions.SlashCommand("ping", 0, general));
        Assert.Throws<ArgumentOutOfRangeException>(() => discord.Interactions.SlashCommand("ping", alice, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => discord.Interactions.SlashCommand("ping", alice, general).WithUser("u", 0));
    }

    [Fact]
    public async Task WithOptions_ValuesOutsideDiscordRanges_ThrowArgumentException()
    {
        var (discord, _, general, alice) = Seed();
        await using var lifetime = discord;
        var request = discord.Interactions.SlashCommand("ping", alice, general);

        Assert.Throws<ArgumentOutOfRangeException>(() => request.WithInteger("n", 1L << 53));
        Assert.Throws<ArgumentOutOfRangeException>(() => request.WithInteger("n", -(1L << 53)));
        Assert.Throws<ArgumentOutOfRangeException>(() => request.WithNumber("n", double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => request.WithNumber("n", 1e16));
        Assert.Throws<ArgumentException>(() => request.WithString("s", new string('x', 6001)));
        Assert.Throws<ArgumentNullException>(() => request.WithString("s", null!));
        Assert.Throws<ArgumentException>(() => request.WithString("Bad Name", "x"));
        Assert.ThrowsAny<ArgumentException>(() => request.WithAttachment("file", " ", ReadOnlyMemory<byte>.Empty));
        Assert.Throws<ArgumentException>(() => request.WithLocale("fr-FR"));
        Assert.Throws<ArgumentNullException>(() => request.WithLocale(null!));

        request.WithString("s", new string('x', 6000)).WithInteger("max", (1L << 53) - 1).WithNumber("big", 9007199254740992d);
        SlashCommandInteraction? slash = null;
        await request.ExecuteAsync(
            i =>
            {
                slash = (SlashCommandInteraction)i;
                return Task.CompletedTask;
            },
            cancellationToken: Ct
        );
        Assert.Equal("9007199254740991", slash!.Data.Options[1].Value);
    }
}
