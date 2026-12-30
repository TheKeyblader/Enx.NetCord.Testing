using Enx.NetCord.Testing.Conformance.Contract;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Rest;

/// <summary>
/// Stage instances driven through the real NetCord <see cref="RestClient"/> (<c>developers/resources/stage-instance.mdx</c>), with every
/// response checked against the OpenAPI contract.
/// </summary>
[Trait("Category", "Conformance")]
public sealed class StageInstancesConformanceTests
{
    private const string Create = "POST /stage-instances";
    private const string Get = "GET /stage-instances/{channel_id}";
    private const string Modify = "PATCH /stage-instances/{channel_id}";
    private const string Delete = "DELETE /stage-instances/{channel_id}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [Parity(Create)]
    [Parity(Get)]
    [Parity(Modify)]
    [Parity(Delete)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StageLifecycle_WithAndWithoutAScheduledEvent_ConformsToTheContract(bool withEvent)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var stage = guild.StageChannel("stage");
        var alice = guild.Member("alice");
        ulong? eventId = withEvent ? stage.ScheduledEvent("Town hall", alice, DateTimeOffset.UnixEpoch.AddYears(100)) : null;
        using var rest = discord.CreateRestClient();

        await rest.CreateStageInstanceAsync(
            new StageInstanceProperties(stage.Id, "Town hall")
            {
                PrivacyLevel = StageInstancePrivacyLevel.GuildOnly,
                SendStartNotification = false,
                GuildScheduledEventId = eventId,
            },
            cancellationToken: Ct
        );
        await rest.ModifyStageInstanceAsync(stage.Id, options => options.Topic = "Questions", cancellationToken: Ct);
        var read = await rest.GetStageInstanceAsync(stage.Id, cancellationToken: Ct);
        await rest.DeleteStageInstanceAsync(stage.Id, cancellationToken: Ct);

        Assert.Equal("Questions", read.Topic);
        ContractAssert.Conforms(discord, Create, Get, Modify, Delete);
    }
}
