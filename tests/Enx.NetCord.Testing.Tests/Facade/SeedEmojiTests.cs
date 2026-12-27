using Xunit;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary><see cref="SeededGuild.Emoji"/> and <see cref="DiscordSeed.ApplicationEmoji"/> (ADR 0017, § 5).</summary>
public sealed class SeedEmojiTests
{
    [Fact]
    public async Task Emoji_ExplicitAndAllocatedIds_AreReturnedAndRecordNoRequest()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");

        var explicitId = guild.Emoji("wave", id: 123456789012345678);
        var allocated = guild.Emoji("wave"); // names may repeat in a guild (hypothesis, UR-078)
        var application = discord.Seed.ApplicationEmoji("wave", id: 223456789012345678);

        Assert.Equal(123456789012345678UL, explicitId);
        Assert.Equal(223456789012345678UL, application);
        Assert.NotEqual(explicitId, allocated);
        Assert.Empty(discord.Recorded.Requests);
    }

    [Theory]
    [InlineData("a")]
    [InlineData("abcdefghijklmnopqrstuvwxyz1234567")] // 33 characters
    public async Task Emoji_NameOutOfBounds_ThrowsArgumentOutOfRange(string name)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");

        Assert.Equal("name", Assert.Throws<ArgumentOutOfRangeException>(() => guild.Emoji(name)).ParamName);
        Assert.Equal("name", Assert.Throws<ArgumentOutOfRangeException>(() => discord.Seed.ApplicationEmoji(name)).ParamName);
    }

    [Theory]
    [InlineData("wa ve")]
    [InlineData("wave!")]
    [InlineData(":wave:")]
    [InlineData("été")]
    public async Task Emoji_NameWithAnotherCharacter_ThrowsArgumentException(string name)
    {
        // The character set is a hypothesis (UR-078).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");

        Assert.Equal("name", Assert.Throws<ArgumentException>(() => guild.Emoji(name)).ParamName);
        Assert.Equal("name", Assert.Throws<ArgumentException>(() => discord.Seed.ApplicationEmoji(name)).ParamName);
    }

    [Fact]
    public async Task Emoji_BoundaryNames_AreAccepted()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");

        guild.Emoji("ab");
        guild.Emoji("Abcdefghijklmnopqrstuvwxyz_12345"); // 32 characters

        Assert.True(discord.State.ListGuildEmojis(Testing.State.StateCaller.Fixture, guild.Id).TryGetValue(out var emojis));
        Assert.Equal(2, emojis.Length);
    }

    [Fact]
    public async Task Emoji_NullNameOrZeroId_Throws()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");

        Assert.Throws<ArgumentNullException>(() => guild.Emoji(null!));
        Assert.Throws<ArgumentNullException>(() => discord.Seed.ApplicationEmoji(null!));
        Assert.Equal("id", Assert.Throws<ArgumentOutOfRangeException>(() => guild.Emoji("wave", id: 0)).ParamName);
        Assert.Equal("id", Assert.Throws<ArgumentOutOfRangeException>(() => discord.Seed.ApplicationEmoji("wave", id: 0)).ParamName);
    }

    [Fact]
    public async Task Emoji_UnknownRoleCreatorOrAssignedId_ThrowsInvalidOperation()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");

        Assert.Throws<InvalidOperationException>(() => guild.Emoji("wave", options: new() { Roles = [424242] }));
        Assert.Throws<InvalidOperationException>(() => guild.Emoji("wave", options: new() { CreatorId = 424242 }));
        Assert.Throws<InvalidOperationException>(() => guild.Emoji("wave", id: guild.Id));
        Assert.Throws<InvalidOperationException>(() => discord.Seed.ApplicationEmoji("wave", options: new() { CreatorId = 424242 }));
        Assert.Throws<InvalidOperationException>(() => discord.Seed.ApplicationEmoji("wave", id: guild.Id));
    }

    [Fact]
    public async Task ApplicationEmoji_RolesOrUnavailable_ThrowsArgumentExceptionAndEmptyRolesAreAccepted()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");

        var roles = Assert.Throws<ArgumentException>(() => discord.Seed.ApplicationEmoji("wave", options: new() { Roles = [guild.Id] }));
        var unavailable = Assert.Throws<ArgumentException>(() =>
            discord.Seed.ApplicationEmoji("wave", options: new() { Available = false })
        );
        discord.Seed.ApplicationEmoji("wave", options: new() { Roles = [] });

        Assert.Equal(("options", "options"), (roles.ParamName, unavailable.ParamName));
    }

    [Fact]
    public async Task ApplicationEmoji_NameAlreadyTaken_ThrowsInvalidOperation()
    {
        await using var discord = FakeDiscord.Create();
        discord.Seed.ApplicationEmoji("wave");

        Assert.Throws<InvalidOperationException>(() => discord.Seed.ApplicationEmoji("wave"));
        discord.Seed.ApplicationEmoji("Wave"); // compared case sensitively (hypothesis, UR-079)
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reaction_UnknownCustomEmoji_ThrowsInvalidOperationNamingTheSeedMethods(bool dm)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var general = guild.TextChannel("general");
        var channel = dm ? discord.Seed.DMChannel(alice) : null;
        var channelId = dm ? channel!.Id : general.Id;
        var message = dm ? channel!.Message("hello", alice) : general.Message("hello", alice);

        var exception = Assert.Throws<InvalidOperationException>(() =>
        {
            if (dm)
            {
                channel!.Reaction(message, "wave:424242", alice);
            }
            else
            {
                general.Reaction(message, "wave:424242", alice);
            }
        });

        Assert.Equal(
            "Custom emoji 424242 does not exist in this fake: seed it with SeededGuild.Emoji or DiscordSeed.ApplicationEmoji before reacting with it.",
            exception.Message
        );
        Assert.Empty(discord.State.FindMessage(channelId, message)!.Reactions);
    }

    [Fact]
    public async Task Emoji_DisposedFake_ThrowsObjectDisposed()
    {
        var discord = FakeDiscord.Create();
        var seed = discord.Seed;
        var guild = seed.Guild("Test");
        await discord.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => guild.Emoji("wave"));
        Assert.Throws<ObjectDisposedException>(() => seed.ApplicationEmoji("wave"));
    }
}
