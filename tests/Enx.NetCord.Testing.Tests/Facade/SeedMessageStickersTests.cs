using Enx.NetCord.Testing.State;
using Enx.NetCord.Testing.Tests.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary>
/// <see cref="SeededMessageOptions.StickerIds"/> (M1-06G, amendment 04Q of ADR 0004): the stickers of a seeded message, read back through the
/// real NetCord <see cref="RestClient"/>.
/// </summary>
public sealed class SeedMessageStickersTests
{
    private const string Route = "GET /channels/{channel_id}/messages/{message_id}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SeededMessageOptions Stickers(params ulong[] ids) => new() { StickerIds = ids };

    private static void AssertStickers(
        IReadOnlyList<MessageSticker> actual,
        params (ulong Id, string Name, StickerFormat Format)[] expected
    ) => Assert.Equal(expected, actual.Select(sticker => (sticker.Id, sticker.Name, sticker.Format)));

    private static int CountMessages(FakeDiscord discord, ulong channelId) =>
        discord.State.ListMessages(StateCaller.Fixture, channelId, limit: 100).Value.Length;

    private static string RefusedMessage(ulong sticker, ulong channel) =>
        $"Sticker {sticker} cannot be sent in channel {channel}: a message takes available stickers of this fake, and a message of the bot only those of the guild of its channel.";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Parity(Route)]
    public async Task Message_StickerOfTheGuildByAnotherUser_IsReadBackWithItsIdNameAndFormat(bool voice)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var sticker = guild.Sticker("wave", options: new() { Format = StickerFormat.Lottie });
        ulong channelId;
        ulong message;
        if (voice)
        {
            var channel = guild.VoiceChannel("lounge");
            (channelId, message) = (channel.Id, channel.Message("hi", alice, options: Stickers(sticker)));
        }
        else
        {
            var channel = guild.TextChannel("general");
            (channelId, message) = (channel.Id, channel.Message("hi", alice, options: Stickers(sticker)));
        }

        using var rest = discord.CreateRestClient();

        var read = await rest.GetMessageAsync(channelId, message, cancellationToken: Ct);

        Assert.Equal("hi", read.Content);
        AssertStickers(read.Stickers, (sticker, "wave", StickerFormat.Lottie));
    }

    [Fact]
    [Parity(Route)]
    public async Task Message_ThreeStickersAndNoContent_KeepsThemInTheOrderGiven()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var png = guild.Sticker("png");
        var lottie = guild.Sticker("lottie", options: new() { Format = StickerFormat.Lottie });
        var gif = guild.Sticker("gif", options: new() { Format = StickerFormat.Gif });
        var message = general.Message(string.Empty, guild.Member("alice"), options: Stickers(gif, png, lottie));
        using var rest = discord.CreateRestClient();

        var read = await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct);

        Assert.Empty(read.Content);
        AssertStickers(
            read.Stickers,
            (gif, "gif", StickerFormat.Gif),
            (png, "png", StickerFormat.Png),
            (lottie, "lottie", StickerFormat.Lottie)
        );
    }

    // UR-179: the rule of the operation, with no check of its own for the seed.
    [Fact]
    [Parity(Route)]
    public async Task Message_RepeatedStickerId_KeepsEachOccurrence()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var sticker = guild.Sticker("wave");
        var message = general.Message("hi", guild.Member("alice"), options: Stickers(sticker, sticker));
        using var rest = discord.CreateRestClient();

        var read = await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct);

        AssertStickers(read.Stickers, (sticker, "wave", StickerFormat.Png), (sticker, "wave", StickerFormat.Png));
    }

    // Hypothesis (UR-184): a user sends a sticker of any guild; the bot need not be in it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Parity(Route)]
    public async Task Message_StickerOfAnotherGuildByAnotherUser_IsAccepted(bool withBot)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var sticker = discord.Seed.Guild("Other", withBot: withBot).Sticker("away");
        var message = general.Message("hi", guild.Member("alice"), options: Stickers(sticker));
        using var rest = discord.CreateRestClient();

        var read = await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct);

        AssertStickers(read.Stickers, (sticker, "away", StickerFormat.Png));
    }

    // Hypothesis (UR-184): a private channel has no guild, a user still sends a guild sticker in it.
    [Theory]
    [InlineData("dm")]
    [InlineData("group-dm")]
    [InlineData("dm-without-bot")]
    [InlineData("group-dm-without-bot")]
    public async Task Message_StickerInAPrivateChannelByAnotherUser_IsStored(string kind)
    {
        await using var discord = FakeDiscord.Create();
        var sticker = discord.Seed.Guild("Test").Sticker("wave");
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");
        var channel = kind switch
        {
            "dm" => discord.Seed.DMChannel(alice),
            "group-dm" => discord.Seed.GroupDMChannel([alice, bob]),
            "dm-without-bot" => discord.Seed.DMChannelBetween(alice, bob),
            _ => discord.Seed.GroupDMChannel([alice, bob], withBot: false),
        };

        var message = channel.Message(string.Empty, alice, options: Stickers(sticker));

        var stored = discord.State.FindMessage(channel.Id, message)!;
        Assert.Equal([(sticker, "wave")], stored.Stickers.Select(item => (item.Id, item.Name)));
    }

    [Fact]
    [Parity(Route)]
    public async Task Message_StickerOfTheGuildByTheBot_IsAccepted()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var sticker = guild.Sticker("wave");
        var message = general.Message("hi", discord.ApplicationId, options: Stickers(sticker));
        using var rest = discord.CreateRestClient();

        var read = await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct);

        AssertStickers(read.Stickers, (sticker, "wave", StickerFormat.Png));
    }

    [Theory]
    [InlineData("other-guild")]
    [InlineData("dm")]
    [InlineData("group-dm")]
    public async Task Message_StickerTheBotCannotSend_ThrowsAndWritesNothing(string kind)
    {
        var generator = new ScriptedGenerator(new DefaultSnowflakeGenerator().Next);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { SnowflakeGenerator = generator });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var wave = guild.Sticker("wave");
        var other = discord.Seed.Guild("Other").Sticker("other");
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);
        var group = discord.Seed.GroupDMChannel([alice, discord.Seed.User("bob")]);
        var (channel, sticker, send) = kind switch
        {
            "other-guild" => (general.Id, other, (Action)(() => general.Message("hi", discord.ApplicationId, options: Stickers(other)))),
            "dm" => (dm.Id, wave, () => dm.Message("hi", discord.ApplicationId, options: Stickers(wave))),
            _ => (group.Id, wave, () => group.Message("hi", discord.ApplicationId, options: Stickers(wave))),
        };
        var (calls, change) = (generator.Calls, discord.State.TakeProjection().LastChangeNumber);

        var exception = Assert.Throws<InvalidOperationException>(send);

        Assert.Equal(RefusedMessage(sticker, channel), exception.Message);
        Assert.Equal((calls, change), (generator.Calls, discord.State.TakeProjection().LastChangeNumber));
        Assert.Equal(0, CountMessages(discord, channel));
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("zero")]
    [InlineData("deleted")]
    [InlineData("unavailable")]
    [InlineData("valid-then-unknown")]
    public async Task Message_StickerThatDoesNotExistOrIsNotAvailable_ThrowsAndWritesNothing(string kind)
    {
        var generator = new ScriptedGenerator(new DefaultSnowflakeGenerator().Next);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { SnowflakeGenerator = generator });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var wave = guild.Sticker("wave");
        ulong refused;
        switch (kind)
        {
            case "unknown":
            case "valid-then-unknown":
                refused = 4242;
                break;
            case "zero":
                refused = 0;
                break;
            case "deleted":
                refused = wave;
                using (var rest = discord.CreateRestClient())
                {
                    await rest.DeleteGuildStickerAsync(guild.Id, wave, cancellationToken: Ct);
                }

                break;
            default:
                refused = guild.Sticker("lost", options: new() { Available = false });
                break;
        }

        ulong[] ids = kind == "valid-then-unknown" ? [wave, refused] : [refused];
        var (calls, change) = (generator.Calls, discord.State.TakeProjection().LastChangeNumber);

        var exception = Assert.Throws<InvalidOperationException>(() => general.Message("hi", alice, options: Stickers(ids)));

        Assert.Equal(RefusedMessage(refused, general.Id), exception.Message);
        Assert.Equal((calls, change), (generator.Calls, discord.State.TakeProjection().LastChangeNumber));
        Assert.Equal(0, CountMessages(discord, general.Id));
    }

    // The arguments are judged before the state: the channel is deleted, and the refusal is still the argument's.
    [Theory]
    [InlineData(false, "A message has at most 3 stickers.")]
    [InlineData(true, "A Components V2 message shows only its components: it cannot have stickers.")]
    public async Task Message_FourStickersOrComponentsV2WithStickers_ThrowsArgumentExceptionBeforeTheState(
        bool componentsV2,
        string message
    )
    {
        var generator = new ScriptedGenerator(new DefaultSnowflakeGenerator().Next);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { SnowflakeGenerator = generator });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var sticker = guild.Sticker("wave");
        var options = componentsV2
            ? new SeededMessageOptions
            {
                StickerIds = [sticker],
                ComponentsV2 = true,
                Components = [new TextDisplayProperties("v2")],
            }
            : Stickers(sticker, sticker, sticker, sticker);
        using var rest = discord.CreateRestClient();
        await rest.DeleteChannelAsync(general.Id, cancellationToken: Ct);
        var (calls, change) = (generator.Calls, discord.State.TakeProjection().LastChangeNumber);

        var exception = Assert.Throws<ArgumentException>(() => general.Message(string.Empty, discord.ApplicationId, options: options));

        Assert.Equal("options", exception.ParamName);
        Assert.StartsWith(message, exception.Message, StringComparison.Ordinal);
        Assert.Equal((calls, change), (generator.Calls, discord.State.TakeProjection().LastChangeNumber));
    }

    [Fact]
    public async Task Message_UnknownReplyTargetAndRefusedSticker_ReportsTheTarget()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");

        var exception = Assert.Throws<InvalidOperationException>(() =>
            general.Message("hi", alice, options: new() { ReplyTo = 4242, StickerIds = [4243] })
        );

        Assert.StartsWith($"Message 4242 is not a message of channel {general.Id}", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Message_RefusedStickerPinnedInAFullChannel_ReportsTheStickerAndWritesNothing()
    {
        var generator = new ScriptedGenerator(new DefaultSnowflakeGenerator().Next);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { SnowflakeGenerator = generator });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        for (var i = 0; i < FakeDiscordState.MaxPinsPerChannel; i++)
        {
            general.Message($"pinned {i}", alice, options: new() { Pinned = true });
        }

        var (calls, change) = (generator.Calls, discord.State.TakeProjection().LastChangeNumber);

        var exception = Assert.Throws<InvalidOperationException>(() =>
            general.Message("one too many", alice, options: new() { Pinned = true, StickerIds = [4242] })
        );

        Assert.Equal(RefusedMessage(4242, general.Id), exception.Message);
        Assert.Equal((calls, change), (generator.Calls, discord.State.TakeProjection().LastChangeNumber));
    }

    [Fact]
    [Parity(Route)]
    public async Task Message_StickersWithPinnedReplyAndComponentsOfTheBot_KeepsAll()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var question = general.Message("question", guild.Member("alice"));
        var sticker = guild.Sticker("wave");
        var message = general.Message(
            "pick one",
            discord.ApplicationId,
            options: new()
            {
                StickerIds = [sticker],
                Pinned = true,
                ReplyTo = question,
                Components = [new ActionRowProperties([new ButtonProperties("go", "Go", ButtonStyle.Primary)])],
            }
        );
        using var rest = discord.CreateRestClient();

        var read = await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct);

        Assert.True(read.IsPinned);
        Assert.Equal((MessageType.Reply, question), (read.Type, read.ReferencedMessage!.Id));
        Assert.Single(read.Components);
        AssertStickers(read.Stickers, (sticker, "wave", StickerFormat.Png));
    }

    [Fact]
    [Parity(Route)]
    public async Task Message_StickerIds_AreReadOnceAndCopied()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var wave = guild.Sticker("wave");
        var smile = guild.Sticker("smile");
        var source = new List<ulong> { wave };
        var reads = 0;
        IEnumerable<ulong> Enumerate()
        {
            reads++;
            foreach (var id in source)
            {
                yield return id;
            }
        }

        var message = general.Message("hi", guild.Member("alice"), options: new() { StickerIds = Enumerate() });
        source[0] = smile;
        using var rest = discord.CreateRestClient();

        var read = await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct);

        Assert.Equal(1, reads);
        AssertStickers(read.Stickers, (wave, "wave", StickerFormat.Png));
    }

    // UR-180: the message keeps the values of the sticker as it was when it was seeded.
    [Fact]
    [Parity(Route)]
    public async Task Message_StickerRenamedThenDeleted_KeepsItsCopy()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var sticker = guild.Sticker("wave");
        var message = general.Message("hi", guild.Member("alice"), options: Stickers(sticker));
        using var rest = discord.CreateRestClient();

        await rest.ModifyGuildStickerAsync(guild.Id, sticker, o => o.Name = "renamed", cancellationToken: Ct);
        var renamed = await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct);
        await rest.DeleteGuildStickerAsync(guild.Id, sticker, cancellationToken: Ct);
        var deleted = await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct);

        AssertStickers(renamed.Stickers, (sticker, "wave", StickerFormat.Png));
        AssertStickers(deleted.Stickers, (sticker, "wave", StickerFormat.Png));
    }

    [Fact]
    [Parity(Route)]
    [Parity("message-content")]
    public async Task Message_StickersWithoutTheMessageContentIntent_StayReadableWhileTheContentIsEmptied()
    {
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { PrivilegedIntents = GatewayIntents.GuildUsers });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var sticker = guild.Sticker("wave");
        var message = general.Message("secret", guild.Member("alice"), options: Stickers(sticker));
        using var rest = discord.CreateRestClient();

        var read = await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct);

        Assert.Empty(read.Content);
        AssertStickers(read.Stickers, (sticker, "wave", StickerFormat.Png));
    }

    [Fact]
    [Parity(Route)]
    public async Task EditMessage_EmptyingTheContentOfAStickerMessage_IsAccepted()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var sticker = guild.Sticker("wave");
        var message = general.Message("hi", guild.Member("alice"), options: Stickers(sticker));

        general.EditMessage(message, string.Empty);
        using var rest = discord.CreateRestClient();
        var read = await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct);

        Assert.Empty(read.Content);
        AssertStickers(read.Stickers, (sticker, "wave", StickerFormat.Png));
    }

    [Fact]
    public async Task Message_WithStickers_RecordsNoRequest()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Elsewhere", withBot: false);
        var general = guild.TextChannel("general");
        var sticker = guild.Sticker("wave");

        var message = general.Message("hi", guild.Member("alice"), options: Stickers(sticker));

        Assert.Single(discord.State.FindMessage(general.Id, message)!.Stickers);
        Assert.Empty(discord.Recorded.Requests);
    }
}
