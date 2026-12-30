using Enx.NetCord.Testing.State;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary><c>Seed.SetAcceptsDirectMessages</c> (amendment 04S of ADR 0004).</summary>
public sealed class SeedDirectMessagesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SetAcceptsDirectMessages_TheBot_ThrowsArgumentException()
    {
        await using var discord = FakeDiscord.Create();

        var exception = Assert.Throws<ArgumentException>(() => discord.Seed.SetAcceptsDirectMessages(discord.ApplicationId, false));

        Assert.Equal("userId", exception.ParamName);
        Assert.StartsWith("The bot does not send direct messages to itself: pass another user.", exception.Message);
    }

    [Fact]
    public async Task SetAcceptsDirectMessages_UnknownUser_ThrowsInvalidOperation()
    {
        await using var discord = FakeDiscord.Create();

        var exception = Assert.Throws<InvalidOperationException>(() => discord.Seed.SetAcceptsDirectMessages(123456, false));

        Assert.Equal("User 123456 does not exist in this fake.", exception.Message);
    }

    [Fact]
    public async Task SetAcceptsDirectMessages_DisposedFake_ThrowsObjectDisposed()
    {
        var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        await discord.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => discord.Seed.SetAcceptsDirectMessages(alice, false));
    }

    [Fact]
    public async Task SetAcceptsDirectMessages_ChangedOrRepeated_CommitsNothingAndRecordsNoRequest()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.Guild("Test").Member("alice");
        using var subscription = discord.State.SubscribeGateway();
        Drain(subscription);
        var change = discord.State.TakeProjection().LastChangeNumber;

        discord.Seed.SetAcceptsDirectMessages(alice, false);
        discord.Seed.SetAcceptsDirectMessages(alice, false);
        discord.Seed.SetAcceptsDirectMessages(alice, true);

        Assert.Empty(Drain(subscription));
        Assert.Equal(change, discord.State.TakeProjection().LastChangeNumber);
        Assert.Empty(discord.Recorded.Requests);
    }

    [Fact]
    public async Task SetAcceptsDirectMessages_Refusing_DoesNotJudgeTheMessagesOfTheSeed()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        discord.Seed.SetAcceptsDirectMessages(alice, false);

        var dm = discord.Seed.DMChannel(alice);
        var fromUser = dm.Message("hi", alice);
        var fromBot = dm.Message("welcome", discord.ApplicationId);

        using var rest = discord.CreateRestClient();
        var messages = await rest.GetMessagesAsync(dm.Id).ToListAsync(Ct);
        Assert.Equal([fromBot, fromUser], messages.Select(message => message.Id));
    }
}
