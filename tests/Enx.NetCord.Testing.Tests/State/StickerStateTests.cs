using Enx.NetCord.Testing.State;
using NetCord;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.State;

/// <summary>The sticker operations of the state and their seed (ADR 0017, M4-REST-04).</summary>
public sealed class StickerStateTests
{
    [Fact]
    public async Task CreateUpdateAndDeleteGuildSticker_PublishOneFactPerEffectiveChange()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var first = guild.Sticker("first");
        using var subscription = discord.State.SubscribeGateway();

        var second = guild.Sticker("second", options: new() { Format = StickerFormat.Lottie, Available = false });
        var created = Assert.IsType<GuildStickersUpdated>(Assert.Single(Drain(subscription)));
        Assert.Equal([first, second], created.Stickers.Select(sticker => sticker.Id));
        var added = created.Stickers.Last();
        Assert.Equal(("second", "", "second", 3, false), (added.Name, added.Description, added.Tags, added.Format, added.Available));
        Assert.Equal(guild.OwnerId, added.Creator.Id);

        var unchanged = discord.State.UpdateGuildSticker(
            StateCaller.Bot,
            new UpdateGuildStickerInput(guild.Id, second, "second", Change<string>.To(""), "second")
        );
        Assert.True(unchanged.IsSuccess);
        Assert.Empty(Drain(subscription));

        Assert.True(discord.State.UpdateGuildSticker(StateCaller.Bot, new(guild.Id, second, Tags: "other")).IsSuccess);
        Assert.IsType<GuildStickersUpdated>(Assert.Single(Drain(subscription)));

        Assert.True(discord.State.DeleteGuildSticker(StateCaller.Bot, guild.Id, second).IsSuccess);
        var deleted = Assert.IsType<GuildStickersUpdated>(Assert.Single(Drain(subscription)));
        Assert.Equal([first], deleted.Stickers.Select(sticker => sticker.Id));
    }

    [Fact]
    public async Task Sticker_InvalidArguments_ThrowAndWriteNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var taken = guild.Sticker("taken");
        using var subscription = discord.State.SubscribeGateway();

        Assert.Throws<ArgumentNullException>(() => guild.Sticker(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => guild.Sticker("a"));
        Assert.Throws<ArgumentOutOfRangeException>(() => guild.Sticker(new string('a', 31)));
        Assert.Throws<ArgumentOutOfRangeException>(() => guild.Sticker("wave", options: new() { Description = "a" }));
        Assert.Throws<ArgumentOutOfRangeException>(() => guild.Sticker("wave", options: new() { Tags = "" }));
        Assert.Throws<ArgumentOutOfRangeException>(() => guild.Sticker("wave", options: new() { Format = (StickerFormat)9 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => guild.Sticker("wave", id: 0));
        Assert.Throws<InvalidOperationException>(() => guild.Sticker("wave", id: taken));
        Assert.Throws<InvalidOperationException>(() => guild.Sticker("wave", options: new() { CreatorId = 424242 }));

        Assert.Empty(Drain(subscription));
    }
}
