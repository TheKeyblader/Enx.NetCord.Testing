using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// User commands (<c>USER</c>, M2-04, ADR 0007, § 1): the target user is named by <c>data.target_id</c> and resolved from the state, and NetCord
/// reads it in <see cref="UserCommandInteractionData.TargetUser"/>.
/// </summary>
public sealed class UserCommandTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);

    private static async Task<UserCommandInteraction> ReceiveAsync(FakeDiscord discord, InteractionRequest request)
    {
        UserCommandInteraction? received = null;
        await request.ExecuteAsync(
            i =>
            {
                received = Assert.IsType<UserCommandInteraction>(i);
                return Task.CompletedTask;
            },
            cancellationToken: Ct
        );
        return received!;
    }

    private static JsonElement Materialize(FakeDiscord discord, InteractionRequest request)
    {
        var (_, payload) = discord.Interactions.Materialize(request, InteractionDelivery.Direct);
        using var document = JsonDocument.Parse(payload);
        return document.RootElement.Clone();
    }

    [Fact]
    [Parity("interaction:2/user")]
    [Parity("field:resolved")]
    [Parity("field:target_id")]
    public async Task ExecuteAsync_TargetMemberOfTheGuild_HandlerReceivesTheTargetAsAGuildUser()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");

        var received = await ReceiveAsync(discord, discord.Interactions.UserCommand("View Stats", alice, general.Id, bob));

        Assert.Equal("View Stats", received.Data.Name);
        Assert.Equal(ApplicationCommandType.User, received.Data.Type);
        Assert.NotEqual(0UL, received.Data.Id);
        var target = Assert.IsType<GuildUser>(received.Data.TargetUser);
        Assert.Equal(bob, target.Id);
        Assert.Equal("bob", target.Username);
        Assert.Equal(guild.Id, target.GuildId);
        Assert.Equal(guild.Id, received.GuildId);
        Assert.Equal(alice, received.User.Id);
        Assert.Equal(general.Id, received.Channel.Id);
    }

    // Any known user may be the target, even one with no tie to the channel: a decision of the fake, to review (UR-087).
    [Fact]
    [Parity("interaction:2/user")]
    [Parity("field:resolved")]
    public async Task ExecuteAsync_TargetNotMemberOfTheGuild_ResolvesTheUserOnly()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var stranger = discord.Seed.User("stranger");

        var received = await ReceiveAsync(discord, discord.Interactions.UserCommand("Inspect", alice, general.Id, stranger));

        Assert.IsNotType<GuildUser>(received.Data.TargetUser);
        Assert.Equal(stranger, received.Data.TargetUser.Id);
    }

    [Fact]
    [Parity("interaction:2/user")]
    [Parity("field:dm-context")]
    public async Task ExecuteAsync_DMWithTheBot_TargetsTheBotWithoutMembers()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);

        var received = await ReceiveAsync(discord, discord.Interactions.UserCommand("Inspect", alice, dm.Id, discord.ApplicationId));

        Assert.Null(received.GuildId);
        Assert.IsNotType<GuildUser>(received.Data.TargetUser);
        Assert.Equal(discord.ApplicationId, received.Data.TargetUser.Id);
        Assert.True(received.Data.TargetUser.IsBot);
    }

    [Fact]
    [Parity("interaction:2/user")]
    [Parity("field:resolved")]
    [Parity("field:target_id")]
    public async Task Materialize_UserCommand_WritesTargetIdResolvedUserAndPartialMemberWithoutOptions()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");

        var json = Materialize(discord, discord.Interactions.UserCommand("High Five", alice, general.Id, bob));

        Assert.Equal(2, json.GetProperty("type").GetInt32());
        var data = json.GetProperty("data");
        Assert.Equal(
            ["id", "name", "resolved", "target_id", "type"],
            data.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal)
        );
        Assert.Equal(2, data.GetProperty("type").GetInt32());
        Assert.Equal("High Five", data.GetProperty("name").GetString());
        Assert.Equal(Id(bob), data.GetProperty("target_id").GetString());
        var resolved = data.GetProperty("resolved");
        Assert.Equal(["members", "users"], resolved.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(Id(bob), resolved.GetProperty("users").GetProperty(Id(bob)).GetProperty("id").GetString());
        var member = resolved.GetProperty("members").GetProperty(Id(bob));
        Assert.False(member.TryGetProperty("user", out _));
        Assert.Equal(JsonValueKind.String, member.GetProperty("permissions").ValueKind);
    }

    [Fact]
    [Parity("interaction:2/user")]
    [Parity("callback:4")]
    public async Task ExecuteAsync_MessageResponse_IsAContextMenuCommandMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");

        var result = await discord
            .Interactions.UserCommand("High Five", alice, general.Id, bob)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.Message($"High five, <@{((UserCommandInteraction)i).Data.TargetUser.Id}>!"),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );

        Assert.Equal(InteractionCallbackType.Message, result.Callback!.Type);
        Assert.Equal(InteractionCallbackEntry.Rest, result.Callback.Entry);
        Assert.Equal($"High five, <@{bob}>!", result.Response!.Content);
        Assert.Equal(MessageType.ContextMenuCommand, result.Response.Type);
    }

    [Fact]
    [Parity("interaction:2/user")]
    public async Task ExecuteAsync_SameNameTwice_KeepsTheAdHocIdApartFromASlashCommandOfTheSameName()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        ulong slashId = 0;
        await discord
            .Interactions.SlashCommand("inspect", alice, general.Id)
            .ExecuteAsync(
                i =>
                {
                    slashId = ((SlashCommandInteraction)i).Data.Id;
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            );

        var first = await ReceiveAsync(discord, discord.Interactions.UserCommand("inspect", alice, general.Id, bob));
        var second = await ReceiveAsync(discord, discord.Interactions.UserCommand("inspect", alice, general.Id, alice));

        Assert.Equal(first.Data.Id, second.Data.Id);
        Assert.NotEqual(slashId, first.Data.Id);
    }

    [Fact]
    [Parity("interaction:2/user")]
    public async Task ExecuteAsync_RegisteredUserCommand_UsesItsIdAsDataId()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        var registered = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new UserCommandProperties("High Five"),
            cancellationToken: Ct
        );
        await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new MessageCommandProperties("High Five"),
            cancellationToken: Ct
        );

        var received = await ReceiveAsync(discord, discord.Interactions.UserCommand("High Five", alice, general.Id, alice));

        Assert.Equal(registered.Id, received.Data.Id);
    }

    [Fact]
    public async Task ExecuteAsync_UnknownTarget_ThrowsInvalidOperationExceptionAndCreatesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var subscription = discord.State.SubscribeGateway();
        var calls = 0;

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord
                .Interactions.UserCommand("Inspect", alice, general.Id, 123456789)
                .ExecuteAsync(
                    _ =>
                    {
                        calls++;
                        return Task.CompletedTask;
                    },
                    cancellationToken: Ct
                )
        );

        Assert.Contains("123456789", refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, calls);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public async Task ExecuteAsync_InvokerNotMemberOfTheGuild_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var bob = guild.Member("bob");
        var stranger = discord.Seed.User("stranger");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord
                .Interactions.UserCommand("Inspect", stranger, general.Id, bob)
                .ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct)
        );
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a name that is longer than 32 chars")]
    public async Task UserCommand_InvalidName_ThrowsArgumentException(string name)
    {
        await using var discord = FakeDiscord.Create();

        Assert.Throws<ArgumentException>(() => discord.Interactions.UserCommand(name, 1, 2, 3));
    }

    [Fact]
    public async Task UserCommand_ZeroTarget_ThrowsArgumentOutOfRangeException()
    {
        await using var discord = FakeDiscord.Create();

        Assert.Throws<ArgumentOutOfRangeException>(() => discord.Interactions.UserCommand("Inspect", 1, 2, 0));
    }
}
