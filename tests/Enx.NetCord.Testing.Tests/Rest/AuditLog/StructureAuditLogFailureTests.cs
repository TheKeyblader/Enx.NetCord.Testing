using Enx.NetCord.Testing.State;
using Enx.NetCord.Testing.Tests.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.AuditLog.AuditLogTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.AuditLog;

/// <summary>
/// An operation on a guild, a channel or a role reserves the ID of each of its entries before its first write (M4-REST-08D): a
/// generator that fails leaves nothing written, whichever ID it fails on.
/// </summary>
public sealed class StructureAuditLogFailureTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Ids(ulong Guild, ulong Channel, ulong Role, ulong Other);

    // Each operation, with the number of IDs it takes.
    private static readonly Dictionary<string, (int Count, Func<RestClient, Ids, Task> Run)> Operations = new()
    {
        ["guild"] = (1, (rest, ids) => rest.ModifyGuildAsync(ids.Guild, o => o.Name = "Renamed", cancellationToken: Ct)),
        ["channel creation"] = (2, (rest, ids) =>
            rest.CreateGuildChannelAsync(ids.Guild, new("new", ChannelType.TextGuildChannel), cancellationToken: Ct)
        ),
        ["forum creation with a tag"] = (3, (rest, ids) =>
            rest.CreateGuildChannelAsync(
                ids.Guild,
                new("help", ChannelType.ForumGuildChannel) { AvailableTags = [new("bug")] },
                cancellationToken: Ct
            )
        ),
        ["channel update"] = (1, (rest, ids) => rest.ModifyGuildChannelAsync(ids.Channel, o => o.Name = "renamed", cancellationToken: Ct)),
        // The update, the overwrite that changes and the one that is added.
        ["channel update with overwrites"] = (3, (rest, ids) =>
            rest.ModifyGuildChannelAsync(
                ids.Channel,
                o =>
                {
                    o.Name = "renamed";
                    o.PermissionOverwrites =
                    [
                        new(ids.Role, PermissionOverwriteType.Role) { Denied = Permissions.AddReactions },
                        new(ids.Other, PermissionOverwriteType.Role) { Denied = Permissions.SendMessages },
                    ];
                },
                cancellationToken: Ct
            )
        ),
        ["channel deletion"] = (1, (rest, ids) => rest.DeleteChannelAsync(ids.Channel, cancellationToken: Ct)),
        ["overwrite write"] = (1, (rest, ids) =>
            rest.ModifyGuildChannelPermissionsAsync(
                ids.Channel,
                new(ids.Other, PermissionOverwriteType.Role) { Denied = Permissions.SendMessages },
                cancellationToken: Ct
            )
        ),
        ["overwrite removal"] = (1, (rest, ids) => rest.DeleteGuildChannelPermissionAsync(ids.Channel, ids.Role, cancellationToken: Ct)),
        ["channel positions"] = (1, (rest, ids) =>
            rest.ModifyGuildChannelPositionsAsync(ids.Guild, [new(ids.Channel) { Position = 8 }], cancellationToken: Ct)
        ),
        ["role creation"] = (2, (rest, ids) => rest.CreateGuildRoleAsync(ids.Guild, new(), cancellationToken: Ct)),
        ["role update"] = (1, (rest, ids) =>
            rest.ModifyGuildRoleAsync(ids.Guild, ids.Role, o => o.Name = "Renamed", cancellationToken: Ct)
        ),
        ["role deletion"] = (1, (rest, ids) => rest.DeleteGuildRoleAsync(ids.Guild, ids.Role, cancellationToken: Ct)),
        ["role positions"] = (1, (rest, ids) =>
            rest.ModifyGuildRolePositionsAsync(ids.Guild, [new(ids.Role) { Position = 9 }], cancellationToken: Ct)
        ),
    };

    public static TheoryData<string, int> Failures
    {
        get
        {
            var data = new TheoryData<string, int>();
            foreach (var (name, operation) in Operations)
            {
                for (var allowed = 0; allowed < operation.Count; allowed++)
                {
                    data.Add(name, allowed);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task Operation_IdGeneratorFails_WritesNothing(string name, int allowedIds)
    {
        var snowflakes = new DefaultSnowflakeGenerator();
        var allowed = int.MaxValue;
        var generator = new ScriptedGenerator(at =>
            allowed-- > 0 ? snowflakes.Next(at) : throw new InvalidOperationException("No more IDs.")
        );
        await using var discord = FakeDiscord.Create(new() { SnowflakeGenerator = generator });
        var guild = discord.Seed.Guild("Test");
        var role = guild.Role("Muted");
        var other = guild.Role("Other");
        var channel = guild.TextChannel("general");
        channel.SetPermissionOverwrite(role, deny: Permissions.SendMessages);
        var ids = new Ids(guild.Id, channel.Id, role, other);
        using var rest = discord.CreateRestClient();
        var before = await ReadStructureAsync(rest, guild.Id);
        using var subscription = discord.State.SubscribeGateway();

        allowed = allowedIds;
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => Operations[name].Run(rest, ids));

        Assert.Equal("No more IDs.", exception.Message);
        Assert.Empty(Drain(subscription));
        allowed = int.MaxValue;
        Assert.Equal(before, await ReadStructureAsync(rest, guild.Id));
        Assert.Empty(await ReadLogAsync(rest, guild.Id));
    }

    public static TheoryData<string> Names => new(Operations.Keys);

    // The count of the table is exact: with that many IDs the operation goes through, and the failures above cover each one.
    [Theory]
    [MemberData(nameof(Names))]
    public async Task Operation_IdGeneratorGivesEveryIdItTakes_WritesItsEntries(string name)
    {
        var snowflakes = new DefaultSnowflakeGenerator();
        var allowed = int.MaxValue;
        var generator = new ScriptedGenerator(at =>
            allowed-- > 0 ? snowflakes.Next(at) : throw new InvalidOperationException("No more IDs.")
        );
        await using var discord = FakeDiscord.Create(new() { SnowflakeGenerator = generator });
        var guild = discord.Seed.Guild("Test");
        var role = guild.Role("Muted");
        var other = guild.Role("Other");
        var channel = guild.TextChannel("general");
        channel.SetPermissionOverwrite(role, deny: Permissions.SendMessages);
        using var rest = discord.CreateRestClient();

        allowed = Operations[name].Count;
        await Operations[name].Run(rest, new(guild.Id, channel.Id, role, other));

        allowed = int.MaxValue;
        Assert.NotEmpty(await ReadLogAsync(rest, guild.Id));
    }

    private static async Task<string> ReadStructureAsync(RestClient rest, ulong guildId)
    {
        var structure = new System.Text.StringBuilder();
        foreach (var route in new[] { $"/guilds/{guildId}", $"/guilds/{guildId}/channels" })
        {
            await using var content = await rest.SendRequestAsync(HttpMethod.Get, $"{route}", cancellationToken: Ct);
            using var reader = new StreamReader(content);
            structure.AppendLine(await reader.ReadToEndAsync(Ct));
        }

        return structure.ToString();
    }
}
