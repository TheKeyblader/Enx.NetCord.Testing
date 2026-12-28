using System.Collections.Concurrent;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary><c>SetPermissionOverwrite</c> and <c>RemovePermissionOverwrite</c> of the seeded channels (ADR 0019, § 6).</summary>
public sealed class SeedPermissionOverwriteTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SetAndRemovePermissionOverwrite_EveryKindOfChannel_WriteWithoutBeingJudgedNorRecorded()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var category = guild.Category("category");
        var text = guild.TextChannel("text");
        var voice = guild.VoiceChannel("voice");
        var forum = guild.ForumChannel("forum");
        var role = guild.Role("role");
        var writes = new (ulong Id, Action Set, Action Remove)[]
        {
            (
                category.Id,
                () => category.SetPermissionOverwrite(role, Permissions.Administrator),
                () => category.RemovePermissionOverwrite(role)
            ),
            (text.Id, () => text.SetPermissionOverwrite(role, Permissions.Administrator), () => text.RemovePermissionOverwrite(role)),
            (voice.Id, () => voice.SetPermissionOverwrite(role, Permissions.Administrator), () => voice.RemovePermissionOverwrite(role)),
            (forum.Id, () => forum.SetPermissionOverwrite(role, Permissions.Administrator), () => forum.RemovePermissionOverwrite(role)),
        };
        using var subscription = discord.State.SubscribeGateway();

        foreach (var (id, set, remove) in writes)
        {
            set();
            set(); // the same overwrite again changes nothing
            Assert.Equal((ulong)Permissions.Administrator, Assert.Single(discord.State.FindChannel(id)!.Overwrites).Allow);
            remove();
            Assert.Empty(discord.State.FindChannel(id)!.Overwrites);
        }

        Assert.Equal(
            writes.SelectMany(write => new[] { write.Id, write.Id }),
            Drain(subscription).Cast<ChannelUpdated>().Select(c => c.Channel.Id)
        );
        Assert.Empty(discord.Recorded.Requests);
    }

    [Fact]
    [Parity("CHANNEL_UPDATE")]
    public async Task SetPermissionOverwrite_ConnectedBot_ReceivesOneChannelUpdateWithTheOverwrites()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        var updates = new ConcurrentQueue<IGuildChannel>();
        client.GuildChannelUpdate += update =>
        {
            updates.Enqueue(update);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        general.SetPermissionOverwrite(guild.Id, deny: Permissions.SendMessages);
        await discord.Gateway.FlushAsync(Ct);

        var overwrite = Assert.Single(Assert.Single(updates).PermissionOverwrites).Value;
        Assert.Equal((guild.Id, Permissions.SendMessages), (overwrite.Id, overwrite.Denied));
        Assert.Equal(Permissions.SendMessages, client.Cache.Guilds[guild.Id].Channels[general.Id].PermissionOverwrites[guild.Id].Denied);
    }

    // A current limit, announced by docs/guides/03-gateway.md and 07-recipes.md: to reverse, with the guides, in M4-REST-05E.
    [Theory]
    [Parity("MESSAGE_CREATE")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MessageCreate_ChannelTheBotCannotSee_IsStillDispatched(bool byRole)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        if (byRole)
        {
            guild.SetRolePermissions(guild.Id, 0);
        }
        else
        {
            general.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);
        }

        using var rest = discord.CreateRestClient();
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages });
        var created = new ConcurrentQueue<ulong>();
        client.MessageCreate += message =>
        {
            created.Enqueue(message.Id);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var sent = general.Message("hello", alice);
        await discord.Gateway.FlushAsync(Ct);

        var unseen = await Assert.ThrowsAsync<RestException>(() => rest.GetChannelAsync(general.Id, cancellationToken: Ct));
        Assert.Equal(50001, unseen.Error!.Code);
        Assert.Equal([sent], created);
    }

    [Fact]
    public async Task PermissionOverwriteSeed_UnknownTargetOrAbsentOverwrite_ThrowsAndWritesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");

        var unknown = Assert.Throws<InvalidOperationException>(() => general.SetPermissionOverwrite(1));
        Assert.Contains("neither a role", unknown.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => general.RemovePermissionOverwrite(guild.Id));
        Assert.Empty(discord.State.FindChannel(general.Id)!.Overwrites);
    }

    [Fact]
    public async Task PermissionOverwriteSeed_DisposedFake_Throws()
    {
        var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        await discord.DisposeAsync().AsTask().WaitAsync(Ct);

        Assert.Throws<ObjectDisposedException>(() => general.SetPermissionOverwrite(guild.Id));
        Assert.Throws<ObjectDisposedException>(() => general.RemovePermissionOverwrite(guild.Id));
    }
}
