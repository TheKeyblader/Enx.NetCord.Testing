using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.AuditLog.AuditLogTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.AuditLog;

/// <summary>The entry of a guild update, action 1 (M4-REST-08D, ADR 0023), read through the real NetCord <see cref="RestClient"/>.</summary>
public sealed class GuildAuditLogTests
{
    private const string Route = "GET /guilds/{guild_id}/audit-logs";
    private const string Patch = "PATCH /guilds/{guild_id}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity(Route)]
    [Parity(Patch)]
    public async Task ModifyGuildAsync_ChangedSettings_WritesAGuildUpdateWithTheOldAndNewValues()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var system = guild.TextChannel("system");
        using var rest = discord.CreateRestClient();

        await rest.ModifyGuildAsync(
            guild.Id,
            o =>
            {
                o.Name = "Renamed";
                o.VerificationLevel = VerificationLevel.High;
                o.SystemChannelId = system.Id;
            },
            Reason("rebrand"),
            Ct
        );
        // The channel the setting names goes: its guild update is taken with it and has no entry, the channel has its own.
        await rest.DeleteChannelAsync(system.Id, cancellationToken: Ct);

        var entries = await ReadLogAsync(rest, guild.Id);
        Assert.Equal([AuditLogEvent.GuildUpdate, AuditLogEvent.ChannelDelete], entries.Select(entry => entry.ActionType));
        var update = entries[0];
        Assert.Equal((discord.ApplicationId, guild.Id, "rebrand"), (update.UserId!.Value, update.TargetId!.Value, update.Reason!));
        Assert.Null(update.Options);
        Assert.Equal(
            ["name: \"Test\" -> \"Renamed\"", $"system_channel_id: none -> \"{system.Id}\"", "verification_level: 0 -> 3"],
            ChangesOf(update)
        );
    }

    [Fact]
    [Parity(Route)]
    [Parity(Patch)]
    public async Task ModifyGuildAsync_ClearedField_OmitsTheNewValue()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var system = guild.TextChannel("system");
        using var rest = discord.CreateRestClient();
        await rest.ModifyGuildAsync(guild.Id, o => o.SystemChannelId = system.Id, cancellationToken: Ct);

        // NetCord never sends null (every property of GuildOptions is WhenWritingNull): the request is built by hand.
        using var body = new StringContent("""{"system_channel_id":null}""", System.Text.Encoding.UTF8, "application/json");
        await using var response = await rest.SendRequestAsync(HttpMethod.Patch, body, $"/guilds/{guild.Id}", cancellationToken: Ct);

        var entries = await ReadLogAsync(rest, guild.Id);
        Assert.Equal([$"system_channel_id: \"{system.Id}\" -> none"], ChangesOf(entries[1]));
    }

    [Fact]
    [Parity(Route)]
    [Parity(Patch)]
    public async Task ModifyGuildAsync_EmptiedDescription_KeepsTheEmptyStringAsTheNewValue()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        await rest.ModifyGuildAsync(guild.Id, o => o.Description = "Old", cancellationToken: Ct);

        await rest.ModifyGuildAsync(guild.Id, o => o.Description = string.Empty, cancellationToken: Ct);

        var entries = await ReadLogAsync(rest, guild.Id);
        Assert.Equal(["description: none -> \"Old\""], ChangesOf(entries[0]));
        Assert.Equal(["description: \"Old\" -> \"\""], ChangesOf(entries[1]));
    }

    [Fact]
    [Parity(Route)]
    [Parity(Patch)]
    public async Task ModifyGuildAsync_SameValuesOrNothing_WritesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        await rest.ModifyGuildAsync(guild.Id, o => o.Name = "Test", cancellationToken: Ct);
        await rest.ModifyGuildAsync(guild.Id, _ => { }, cancellationToken: Ct);
        // A feature is changed by no request of the bot: the gesture of the seed has no author.
        guild.SetFeatures(["COMMUNITY"]);

        Assert.Empty(await ReadLogAsync(rest, guild.Id));
    }

    // No journaled operation changes the features yet: the comparison is judged on its own.
    [Fact]
    public async Task Guild_FeaturesThatDiffer_AreAChangeAndTheSameOnesAreNot()
    {
        await using var discord = FakeDiscord.Create();
        var id = discord.Seed.Guild("Test").Id;
        var plain = discord.State.FindGuild(id)!;
        var community = plain with { Features = EquatableArray<string>.From(["COMMUNITY"]) };

        var change = Assert.Single(AuditChanges.Guild(plain, community));

        Assert.Equal("features", change.Key);
        Assert.Equal(["COMMUNITY"], Assert.IsType<AuditTexts>(change.New).Items.ToArray());
        Assert.Empty(
            AuditChanges.Guild(community, community with { Features = EquatableArray<string>.From(["COMMUNITY"]) }).AsEnumerable()
        );
    }
}
